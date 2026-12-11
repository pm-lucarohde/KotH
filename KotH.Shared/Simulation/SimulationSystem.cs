using System;
using System.Collections.Generic;
using KotH.Shared.Match;
using KotH.Shared.Mathematics;
using KotH.Shared.Net;
using KotH.Shared.Physics;
using KotH.Shared.Player;
using Stride.Core.Diagnostics;
using Stride.Core.Mathematics;

namespace KotH.Shared.Simulation
{
    /// <summary>The one place a simulation step is driven from. A collision between two
    /// bodies needs a moment where both states are valid side by side, so no body ticks
    /// itself. The game, the server and the probes all run this same loop; whoever owns
    /// it calls Tick at 40 Hz.</summary>
    public sealed class SimulationSystem
    {
        /// <summary>The fixed step, Unity's 3528000 / 141120000 s.</summary>
        public const float TickSeconds = 0.025f;

        static readonly Logger Log = GlobalLogger.GetLogger("KotH");

        // Per world, not static: a probe runs a host and its peers side by
        // side in one process, each with its own bodies and its own clock.
        readonly List<SimulationBody> bodies = new List<SimulationBody>();
        bool active;

        /// <summary>Bodies in tick order. The order carries no meaning - the determinism
        /// probe proves that by reversing it - but the inputs handed to Step line up with
        /// it.</summary>
        public IReadOnlyList<SimulationBody> Bodies => bodies;

        // Concrete list for hot simulation paths (avoids NativeAOT lazy interface dispatch cells).
        internal List<SimulationBody> BodyList => bodies;

        /// <summary>Ticks stepped so far. Part of what a snapshot records.</summary>
        public int CurrentTick { get; private set; }

        /// <summary>
        /// Contacts the last tick resolved. Diagnostics: without it a probe
        /// cannot tell a push apart from ordinary acceleration.
        /// </summary>
        public int LastContactCount { get; private set; }

        /// <summary>Normal and closing speed of the last contact resolved. A probe needs
        /// these to check a push against the model: reading velocities before and after
        /// is a tick too late once gravity is involved.</summary>
        public Vector3 LastNormal { get; private set; }
        public float LastApproach { get; private set; }

        /// <summary>Raised after the contacts are resolved and before any body moves. The
        /// only moment a push can be read apart from the movement that follows it; null
        /// in the game, used by probes.</summary>
        public Action AfterContacts;

        /// <summary>
        /// Raised once every body has simulated and none has published.
        /// Lets a probe check that the buffer holds; null in the game.
        /// </summary>
        public Action BeforePublish;

        /// <summary>
        /// Share of the approach both bodies leave the shared speed with.
        /// 0.5 is a fully elastic push, more would create energy on contact.
        /// </summary>
        public float Bounce = 1f / 6f;

        /// <summary>Slower approaches do not push.</summary>
        public float MinApproach = 0.5f;

        /// <summary>How close two bodies have to be to count as touching.</summary>
        public float ContactRange = 0.1f;

        /// <summary>How long ground control stays soft after a push.</summary>
        public float KnockbackLock = 0.2f;

        /// <summary>Teams: each chain link between neighbours, body centre to body centre (Luca: 5 m, first 3.5, then 4).</summary>
        public float ChainLength = 5f;

        /// <summary>One attack that struck a body this tick: who by and whom (cane, spore or dash).</summary>
        public struct HitReport
        {
            public SimulationBody By, Target;
        }

        // This tick's hits, filled by the attacks and read by the round in the same tick: no state.
        readonly List<HitReport> hits = new List<HitReport>(64);

        /// <summary>The hits of the tick being stepped, in the order the attacks struck (HillMatch sorts them).</summary>
        public IReadOnlyList<HitReport> Hits => hits;

        internal List<HitReport> HitList => hits;

        /// <summary>Called by an attack that struck a body; either may be null (a probe's bare motor).</summary>
        public void ReportHit(SimulationBody by, SimulationBody target)
        {
            if (by != null && target != null)
                hits.Add(new HitReport { By = by, Target = target });
        }

        // Reused across ticks so a step allocates nothing.
        readonly List<MoveInput> filtered = new List<MoveInput>(NetWorld.MaxPlayers + 4);
        readonly List<BodyContact.Body> states = new List<BodyContact.Body>();
        readonly List<Vector3> impulses = new List<Vector3>();
        readonly List<Vector3> shifts = new List<Vector3>();
        readonly List<MoveInput> inputs = new List<MoveInput>();

        public SimulationSystem(WorldQueries world)
        {
            World = world;
        }

        /// <summary>The physics questions every body asks.</summary>
        public WorldQueries World { get; }

        /// <summary>The round played for the zone, null for none. Set by whoever hosts a
        /// game; probes that only measure movement leave it off, so no round end can ever
        /// put their bodies back.</summary>
        public HillMatch Match { get; set; }

        /// <summary>The tutorial's course rules, ticked after the round; null elsewhere.</summary>
        public TutorialCourse Course { get; set; }

        /// <summary>Whether Tick steps. A probe that calls Step itself switches it off.</summary>
        public bool IsActive => active;

        public void Activate() => active = true;

        public void Deactivate() => active = false;

        public void Register(SimulationBody body)
        {
            if (!bodies.Contains(body))
                bodies.Add(body);
        }

        public void Unregister(SimulationBody body)
        {
            bodies.Remove(body);
        }

        /// <summary>Takes a body out of the tick but keeps its entity and its place in
        /// the query order, so a rollback to before it left can bring it back exactly.
        /// Netcode destroys it once no rollback can reach back.</summary>
        public void Leave(SimulationBody body)
        {
            Unregister(body);
            Park(body);
        }

        /// <summary>A parked body joins the tick again at the end of the list.</summary>
        public void Rejoin(SimulationBody body, in BodyState state)
        {
            body.IsParked = false;
            body.RestoreState(state);
            Register(body);
        }

        static void Park(SimulationBody body)
        {
            body.IsParked = true;
            body.Motor.ParkHull();
        }

        /// <summary>
        /// One fixed tick: gathers every body's input, then steps. Unity's
        /// FixedUpdate, called by whoever owns the clock.
        /// </summary>
        public void Tick()
        {
            if (!active)
                return;

            int count = bodies.Count;

            // Gathered up front, because reading consumes: ReadInput clears
            // the key presses it hands over, so asking a second time for the
            // combat pass would get an empty input. It also separates taking
            // orders from carrying them out, which is what a server needs.
            inputs.Clear();
            for (int i = 0; i < count; i++)
                inputs.Add(bodies[i].ReadInput());

            Step(inputs, TickSeconds);
        }

        /// <summary>One tick for every body, with inputs given in Bodies order. Reads
        /// nothing from devices and nothing from the clock, so the same inputs on the
        /// same snapshot always produce the same tick.</summary>
        public void Step(IReadOnlyList<MoveInput> tickInputs, float dt)
        {
            int count = bodies.Count;
            if (tickInputs.Count != count)
            {
                Log.Error($"Step with {tickInputs.Count} inputs for {count} bodies.");
                return;
            }

            // Before anything moves, so a new round puts a body back exactly
            // where it joined.
            hits.Clear();
            Match?.MarkNewcomers(bodies);

            // The mode's factors, from the round's state each tick: a rollback or a guest sees the same.
            MotorTuning tuning = ModeRules.For(Match?.Mode ?? MatchMode.Solo);
            if (Match != null)
                tuning = new MotorTuning(tuning.Speed, tuning.Jump, tuning.DoubleJump, tuning.Knock * Match.Knock);
            for (int i = 0; i < count; i++)
                bodies[i].Motor.Tuning = tuning;

            // 1, 2, 3, Free: while the wheel turns and in the head start some stand still (the view turns).
            if (Match is { IsFree: true } free)
            {
                filtered.Clear();
                for (int i = 0; i < count; i++)
                    filtered.Add(free.Filter(bodies[i], tickInputs[i]));
                tickInputs = filtered;
            }

            // Contacts first, so a push still takes effect in this tick
            // instead of 25 ms later. It reads what the last tick left
            // behind, the only state both bodies agree on.
            ResolveContacts();
            AfterContacts?.Invoke();

            // Two phases: every body computes its tick on its own pose, and
            // none becomes visible before all are done. Bodies are also left
            // out of every motor query; the buffer still holds if that ever
            // changes, so the list order stays out of the result either way.
            for (int i = 0; i < count; i++)
            {
                if (bodies[i].IsOut)
                    continue;   // out of a round of 1, 2, 3, Free: it stands
                bodies[i].Motor.Simulate(tickInputs[i], dt);
                bodies[i].Look(tickInputs[i].Pitch);
            }

            // After the moves, because that is when bodies can overlap, and
            // before combat, so a swing sees where everyone really stands.
            SeparateBodies();

            // The catcher's head start: kept away from the runners.
            Match?.Hold(bodies);

            // After the push apart, so chained neighbours never end up farther than the chain.
            TieTeams();

            BeforePublish?.Invoke();

            for (int i = 0; i < count; i++)
                bodies[i].Motor.Publish();

            // The swing asks the physics world, which otherwise knows the
            // hulls only where they were last put. A resimulation runs many
            // ticks in a row and would hit stale hulls.
            for (int i = 0; i < count; i++)
            {
                if (bodies[i].IsOut)
                    bodies[i].Motor.ParkHull();
                else
                    bodies[i].Motor.SyncHull();
            }

            // After every body has moved, so a swing sees where they all
            // ended up rather than where the ones ahead of it stood.
            for (int i = 0; i < count; i++)
                if (!bodies[i].IsOut)
                    bodies[i].TickCombat(tickInputs[i], dt);

            // Last, on the poses everyone ended up in, after any knock.
            Match?.Tick(bodies);
            Course?.Tick(bodies, CurrentTick);

            CurrentTick++;
        }

        /// <summary>Records every body and the round as this tick left them.</summary>
        public void Capture(WorldSnapshot into)
        {
            into.Clear();
            into.Tick = CurrentTick;
            into.Match = Match?.State ?? default;

            for (int i = 0; i < bodies.Count; i++)
            {
                into.bodies.Add(bodies[i]);
                into.states.Add(bodies[i].CaptureState());
            }
        }

        /// <summary>Puts the world back to the snapshot: who is in the tick, in which
        /// order, and in what state. Bodies the snapshot does not know, such as one that
        /// joined since, are parked; a rollback across a join or a leave thus lands where
        /// every peer that never rolled back is.</summary>
        public void Restore(WorldSnapshot from)
        {
            for (int i = 0; i < bodies.Count; i++)
                if (!from.Contains(bodies[i]))
                    Park(bodies[i]);

            // The list order goes back too: float sums over three or more
            // touching bodies depend on it, and peers must agree.
            bodies.Clear();
            for (int i = 0; i < from.Count; i++)
            {
                SimulationBody body = from.bodies[i];
                body.IsParked = false;
                body.RestoreState(from.states[i]);
                bodies.Add(body);
            }

            Match?.Restore(from.Match);
            CurrentTick = from.Tick;
        }

        /// <summary>Rolls back to a snapshot and steps forward again, one entry of ticks
        /// per tick, each in Bodies order. All the server will need for a late input:
        /// correct the input, resimulate from before it.</summary>
        public void Resimulate(WorldSnapshot from,
                               IReadOnlyList<MoveInput[]> ticks, float dt)
        {
            Restore(from);

            for (int t = 0; t < ticks.Count; t++)
                Step(ticks[t], dt);
        }

        /// <summary>Back to tick zero, for a probe that starts a fresh world.</summary>
        public void ResetTickCounter() => CurrentTick = 0;

        /// <summary>Pushes overlapping bodies out of each other, sideways only. No
        /// physics engine does it for kinematic capsules, so somebody has to. Shifts are
        /// collected before they are applied, so the result does not depend on the list
        /// order.</summary>
        void SeparateBodies()
        {
            int count = bodies.Count;
            if (count < 2)
                return;

            states.Clear();
            shifts.Clear();

            for (int i = 0; i < count; i++)
            {
                PlayerMotor motor = bodies[i].Motor;
                states.Add(new BodyContact.Body
                {
                    center = motor.BodyCenter,
                    velocity = motor.Velocity,
                    height = motor.Height,
                    radius = motor.Radius,
                });

                shifts.Add(Vector3.Zero);
            }

            bool any = false;

            for (int i = 0; i < count; i++)
            {
                for (int j = i + 1; j < count; j++)
                {
                    if (bodies[i].IsOut || bodies[j].IsOut)
                        continue;
                    if (!BodyContact.TryGetSideways(
                            states[i], states[j],
                            out Vector3 n, out float overlap))
                        continue;

                    // Half each: neither body owns the ground they share.
                    Vector3 push = UMath.Mul(n, overlap * 0.5f);
                    shifts[i] = UMath.Sub(shifts[i], push);
                    shifts[j] = UMath.Add(shifts[j], push);
                    any = true;
                }
            }

            if (!any)
                return;

            for (int i = 0; i < count; i++)
            {
                if (UMath.SqrMagnitude(shifts[i]) > 0f)
                    bodies[i].Motor.Nudge(shifts[i]);
            }
        }

        /// <summary>Teams: each chain link holds two neighbours at most ChainLength apart; past it each is pulled
        /// half the way and their speed apart goes, half from each, so whoever falls or is knocked drags the
        /// others (Luca). Links go by NetId, so the list's order stays out; a row goes over them back and
        /// forth (a pair once, a squad five times) so the pull passes along.</summary>
        void TieTeams()
        {
            if (Match is not { Teamed: true })
                return;
            linked.Clear();
            for (int i = 0; i < bodies.Count; i++)
                if (bodies[i].Team != 0)
                    linked.Add(bodies[i]);
            for (int i = 1; i < linked.Count; i++)
                for (int j = i; j > 0 && linked[j - 1].NetId > linked[j].NetId; j--)
                    (linked[j - 1], linked[j]) = (linked[j], linked[j - 1]);
            for (int pass = 0, passes = 2 * Match.TeamSize - 3; pass < passes; pass++)
                for (int k = 0; k < linked.Count; k++)
                    Tie(linked[pass % 2 == 0 ? k : linked.Count - 1 - k]);
        }

        // One link: b and the next up its chain.
        void Tie(SimulationBody b)
        {
            if (HillMatch.AheadOf(b, bodies) is not { } a)
                return;
            Vector3 d = UMath.Sub(b.Motor.BodyCenter, a.Motor.BodyCenter);
            float distance = UMath.Magnitude(d);
            float excess = distance - ChainLength;
            if (excess <= 0f)
                return;
            Vector3 n = UMath.Div(d, distance);
            float half = excess * 0.5f;
            float leftA = half - UMath.Dot(a.Motor.Tug(UMath.Mul(n, half)), n);
            float wantB = half + leftA;
            float leftB = wantB + UMath.Dot(b.Motor.Tug(UMath.Mul(n, -wantB)), n);
            if (leftB > 1e-4f)
                a.Motor.Tug(UMath.Mul(n, leftB));
            // Pulled up more than 30°: hanging on the chain, if not on the ground (the motor judges).
            if (n.Y > HangSine)
                a.Motor.HeldUp();
            else if (n.Y < -HangSine)
                b.Motor.HeldUp();

            float apart = UMath.Dot(UMath.Sub(b.Motor.Velocity, a.Motor.Velocity), n);
            if (apart <= 0f)
                return;
            Vector3 takenA = a.Motor.Pull(UMath.Mul(n, apart * 0.5f));
            Vector3 takenB = b.Motor.Pull(UMath.Mul(n, -apart * 0.5f));
            // A knock pulled back goes on in the neighbour: knocked away, it drags the other along.
            a.Motor.CarryKnock(UMath.Mul(takenB, -1f));
            b.Motor.CarryKnock(UMath.Mul(takenA, -1f));
        }

        const float HangSine = 0.5f;
        readonly List<SimulationBody> linked = new List<SimulationBody>();

        /// <summary>Pushes touching bodies apart. Impulses are collected first and
        /// applied afterwards, so no body sees a half resolved world and the outcome does
        /// not depend on the order of the list.</summary>
        void ResolveContacts()
        {
            LastContactCount = 0;

            int count = bodies.Count;
            if (count < 2)
                return;

            states.Clear();
            impulses.Clear();

            for (int i = 0; i < count; i++)
            {
                PlayerMotor motor = bodies[i].Motor;
                states.Add(new BodyContact.Body
                {
                    center = motor.BodyCenter,
                    velocity = motor.Velocity,
                    height = motor.Height,
                    radius = motor.Radius,
                });

                impulses.Add(Vector3.Zero);
            }

            bool any = false;

            for (int i = 0; i < count; i++)
            {
                for (int j = i + 1; j < count; j++)
                {
                    if (bodies[i].IsOut || bodies[j].IsOut)
                        continue;
                    BodyContact.Body a = states[i];
                    BodyContact.Body b = states[j];

                    if (!BodyContact.TryGetNormal(a, b, ContactRange, out Vector3 n))
                        continue;

                    // Positive means they are closing in. A pair already
                    // drifting apart must never be hit again, or pressing
                    // against someone would turn into a buzz.
                    float approach = UMath.Dot(UMath.Sub(a.velocity, b.velocity), n);
                    if (approach <= MinApproach)
                        continue;

                    // Both end up moving around the speed they share along
                    // the normal, not around zero. That conserves momentum:
                    // running into someone hands the motion over instead of
                    // stopping the runner dead and barely nudging the other.
                    float alongA = UMath.Dot(a.velocity, n);
                    float alongB = UMath.Dot(b.velocity, n);
                    float shared = (alongA + alongB) * 0.5f;
                    float separate = Bounce * approach;

                    impulses[i] = UMath.Add(impulses[i], UMath.Mul(n, shared - separate - alongA));
                    impulses[j] = UMath.Add(impulses[j], UMath.Mul(n, shared + separate - alongB));
                    LastContactCount++;
                    LastNormal = n;
                    LastApproach = approach;
                    any = true;
                }
            }

            if (!any)
                return;

            for (int i = 0; i < count; i++)
            {
                if (UMath.SqrMagnitude(impulses[i]) > 0f)
                    bodies[i].Motor.AddVelocity(impulses[i], KnockbackLock);
            }
        }
    }
}
