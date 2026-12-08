using System;
using System.Collections.Generic;
using KotH.Shared.Combat;
using KotH.Shared.Match;
using KotH.Shared.Mathematics;
using KotH.Shared.Physics;
using KotH.Shared.Player;
using KotH.Shared.Simulation;
using Stride.Core.Mathematics;

namespace KotH.Shared.Bots
{
    /// <summary>What a bot wants right now; the utility AI picks one per think.</summary>
    public enum BotIntent : byte { Idle, Capture, Hold, Attack, Recover, Flee }

    /// <summary>One bot's mind. Sees only a final state ReactionTicks old, steps once per
    /// tick in tick order, and keeps everything else to itself: the intent, the path, the
    /// maneuver plan and its xorshift. Called with the same states it always answers the
    /// same, which is all the netcode needs.</summary>
    public sealed partial class BotBrain
    {
        const float Dt = SimulationSystem.TickSeconds;

        // Maneuver weights per intent, in Maneuver order:
        // walk, sprint, strafe l/r, feint, jump, double jump, slide, crouch, strike.
        static readonly float[][] Weights =
        {
            new[] { 0.5f, 0f, 0.3f, 0.3f, 6f, 0.1f, 0f, 0f, 0.2f, 0f },          // Idle
            new[] { 1f, 6f, 0.2f, 0.2f, 0.05f, 0.8f, 4f, 2f, 0f, 0f },           // Capture
            new[] { 3f, 0.5f, 1f, 1f, 2f, 0.3f, 0.1f, 0f, 0.3f, 0f },            // Hold
            new[] { 1f, 3f, 1.2f, 1.2f, 0.6f, 0.9f, 3f, 2.5f, 0.1f, 2.5f },       // Attack
            new[] { 1f, 2f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f },                    // Recover
            new[] { 1f, 6f, 0.2f, 0.2f, 0.05f, 0.8f, 4f, 2f, 0f, 0f },           // Flee (as Capture: away fast)
        };

        readonly int netId;
        readonly int route;          // the route variant this bot would like, before checking it
        readonly BotNavigation nav;
        readonly BotSettings settings;
        readonly HillMatch match;
        readonly PlayerMotor body;
        readonly MeleeAttack fists;
        readonly Blaster gun;
        readonly Dash dash;
        readonly ManeuverWfc wfc;
        readonly ushort[] allowed;
        readonly List<Corner> corners = new List<Corner>();
        readonly float[] scores = new float[32];
        readonly int[] targets = new int[32];
        readonly BotIntent[] intents = new BotIntent[32];
        uint rng;

        BotIntent intent = BotIntent.Idle;
        int target;                  // NetId of the body attacked, 0 for none
        Maneuver[] plan = Array.Empty<Maneuver>();
        int planStart;
        Maneuver running = Maneuver.Walk;
        int nextThink;
        bool started;
        Vector3 lastSeen;            // own position in the last view, to notice being put elsewhere
        Vector3 jamAt;               // where it hangs off the ground without moving, and how long
        int jamTicks;
        float yaw, pitch;
        float yawRate, pitchRate;    // the hand on the mouse is still moving
        float eyeAbove = 1.6f;       // eye over the feet, as last seen
        Vector2 walkKeys;            // the keys held while walking
        int jumpHeldUntil = -1, doubleJumpAt = -1, lastJump = -1000, lastStrike = -1000;
        bool holdBlaster;            // the blaster in hand, else the cane
        int switchedAt = -1000, lastShot = -1000;
        int shotsLeft;               // as seen, less those fired since
        int lastDash = -1000;
        bool seenFell;               // seen falling with no jump begun (walked or knocked off), the double tap kept back
        int stuckTicks;
        int slideTap = -1;
        bool landSlide;
        Vector3 spot;                // where in the zone this bot stands
        bool hasSpot;
        Vector3 goal;
        int variant = -1;            // the route variant it takes, chosen at its first way to the zone
        int team;                    // teams: the own team's id as the last view said, 0 alone
        bool hasMate;                // teams: a chain neighbour to catch up with is in this tick's view, at mateAt
        Vector3 mateAt;
        bool climbing;               // on the way up to the zone: the pilot steers
        bool farBelow;               // and still far below it: no fights
        LinkKind flight;             // the jump under way while climbing, None on the ground
        Vector3 landing;
        readonly JumpPilot pilot;
        JumpPilot.Hop hop;           // the jump being flown or prepared
        JumpPilot.Attempt attempt;
        bool hopping;
        int hopStart, hopSeen = int.MinValue / 2;
        int fromFloor, toFloor;      // the floors of that jump
        // Jumps flown and not yet judged: each once the bot sees the tick it should have come down in.
        struct Pending
        {
            public int At, From, To;
            public Vector3 Spot;
            public float Time;
            public bool Taut;
        }
        readonly Pending[] unjudged = new Pending[4];
        int unjudgedCount;
        readonly MoveInput[] past = new MoveInput[64];
        readonly int[] pastTick = new int[64];
        readonly ClimbGrid.Memory own = new ClimbGrid.Memory();
        ClimbGrid.Memory memory;     // own, or in a team the lead's (its lowest NetId)
        float bestTime = float.MaxValue;
        int bestTick;
        readonly List<int> ladderRoute = new List<int>();   // the ladders of the way being climbed, empty for none
        readonly List<int> rerouted = new List<int>();
        int ladderStage;             // the one of them climbed now
        LinkKind ladderKind;         // walked into or jumped at
        Vector3 ladderTakeoff, ladderExit;   // where the link starts and the floor it leads to
        int ladderFrom, ladderTo, ladderStart, ladderTicks;
        int ladderJumpAt = -1, ladderDoubleAt = -1, cornerStart = -1, cornerOut;
        bool ladderHeld;             // seen on the route since
        bool ladderUp;               // told to climb up last tick
        bool lined;                  // on the take-off floor, running at the ladder

        // The round's mode's factors: body is the template, never ticked, so it does not carry them.
        readonly MotorTuning tuning;

        public BotBrain(int netId, uint seed, int route, BotNavigation nav, BotSettings settings, HillMatch match,
                        PlayerMotor body, MeleeAttack fists, Blaster gun,
                        Dash dash)
        {
            this.netId = netId;
            this.route = (route % 1024 + 1024) % 1024;
            rng = seed;
            missRng = seed ^ 0x9E3779B9u | 1u;
            persona = Personality.From(seed);
            this.nav = nav;
            this.settings = settings;
            this.match = match;
            this.body = body;
            this.fists = fists;
            this.gun = gun;
            this.dash = dash;
            wfc = new ManeuverWfc(Math.Max(2, settings.SlotsPerPlan), Math.Max(1, settings.SlotTicks), fists.CooldownTicks);
            allowed = new ushort[wfc.Slots];
            tuning = ModeRules.For(match?.Mode ?? MatchMode.Solo);
            pilot = new JumpPilot(nav.Grid, body, tuning);
            memory = own;
            nav.Grid.Prepare(own);
        }

        /// <summary>The director's brains by NetId: a team's follower learns into its lead's memory.</summary>
        public Func<int, BotBrain> Peer;

        public int NetId => netId;
        public BotIntent Intent => intent;
        public long[] PilotWaits => pilot.Waits;
        public Action<int, int, bool> Judged;   // probes: a jump's floors and whether it missed
        public int Target => target;
        public Vector3 Goal => goal;
        public Maneuver Running => running;
        public int Variant => variant;
        public bool Climbing => climbing;
        /// <summary>Near a jump or in it, for probes.</summary>
        public bool Hopping => hopping || flight != LinkKind.None;
        public LinkKind Flight => flight;
        public Vector3 Landing => landing;
        public int Lessons => own.Lessons;

        /// <summary>Jumps climbing so far, those that landed where they should, and those given up before take-off; for probes.</summary>
        public int Hops, HopsLanded, HopsGivenUp;

        /// <summary>Told of every jump climbing and how it went; for probes.</summary>
        public Action<string> HopLog;

        /// <summary>Where the bot thought it was in the last tick it climbed; for probes.</summary>
        public JumpPilot.Body Predicted;
        public IReadOnlyList<Corner> Corners => corners;

        int Reaction => Math.Max(3, settings.ReactionTicks);

        /// <summary>
        /// The input for tick u from what the world looked like at u minus
        /// the reaction time; view is null before that tick existed.
        /// </summary>
        public MoveInput Step(int u, WorldSnapshot view)
        {
            int self = view != null ? IndexOf(view, netId) : -1;
            if (self < 0)
                return new MoveInput { Yaw = yaw, Pitch = pitch };

            BodyState me = view.StateAt(self);
            // Put somewhere new by the round (a respawn, the next round): start the way over.
            if (started && Flat(me.Motor.Position, lastSeen) > 5f)
            {
                started = false;
                variant = -1;
                corners.Clear();
                flight = LinkKind.None;
                hopping = false;
                unjudgedCount = 0;
                bestTime = float.MaxValue;
                ladderRoute.Clear();
            }
            lastSeen = me.Motor.Position;
            seenFell = me.Motor.FellOff;
            Drift(u);
            shotsLeft = ShotsLeft(u, me);
            if (!started)
            {
                started = true;
                yaw = lastWantYaw = UMath.YawOf(me.Motor.Rotation);
                yawRate = pitchRate = 0f;
                nextThink = u;
                bestTick = u;
            }

            // Everything seen is Reaction ticks old; carried forward on its speed.
            float ahead = Reaction * Dt;
            Vector3 at = Ahead(me.Motor.Position, me.Motor.Velocity, ahead);
            Vector3 feet = new Vector3(at.X, at.Y - body.StandHeight * 0.5f, at.Z);
            // A hit's knock, not the brief soft control after a bump.
            bool knocked = UMath.Magnitude(me.Motor.Knock) > 0.5f;
            if (UMath.Magnitude(me.Motor.Knock) > HeavyKnock)
                knockedAt = u;
            bool airborne = !me.Motor.Grounded || u - lastJump < 20;
            MatchPhase phase = match != null ? view.Match.Phase : MatchPhase.Running;

            // The round has just begun: stand a moment before setting off
            // (Luca's wish). What is seen is Reaction ticks old, the round is not.
            if (match != null && phase == MatchPhase.Running &&
                view.Match.RoundTicks + Reaction < (int)MathF.Round(settings.StartWait / Dt))
                return Remember(u, new MoveInput { Yaw = yaw, Pitch = pitch });

            // Teams: a follower learns into the lead's memory and takes its variant, so all plan one way
            // (the director steps the brains in a fixed order, so this stays deterministic).
            Neighbours(view, out int leadId, out int up, out int down);
            BotBrain lead = leadId != 0 ? Peer?.Invoke(leadId) : null;
            memory = lead != null ? lead.own : own;
            if (lead != null && lead.variant >= 0 && variant != lead.variant && match != null && !match.Contains(at))
            {
                variant = lead.variant;
                nextThink = u;
            }
            // The chain neighbours, up the chain first; the one to catch up with is picked in Behind.
            hasMate = up != 0 && Seen(view, up, ahead, out mateAt);
            hasMate2 = down != 0 && Seen(view, down, ahead, out mateAt2);
            hangUp = Hangs(view, up, me) ? hangUp + 1 : 0;
            hangDown = Hangs(view, down, me) ? hangDown + 1 : 0;
            if (u >= nextThink)
            {
                nextThink = u + Math.Max(1, settings.ThinkTicks);
                BotIntent was = intent;
                int wasTarget = target;
                thinkTick = u;
                Think(view, self, at, phase, knocked);
                if (target != wasTarget)
                    targetSince = u;
                FightPhase wasPhase = fightPhase;
                fightPhase = PhaseOf(u, view, self, at);
                // Up the hill along the own route; inside the zone to the own spot. A target in the zone is
                // climbed to the same way: straight at it the search ends on the floor nearest below it.
                int ti = intent == BotIntent.Attack ? IndexOf(view, target) : -1;
                bool upToTarget = ti >= 0 && match != null && match.Contains(view.StateAt(ti).Motor.Position);
                bool toZone = match != null && (intent != BotIntent.Attack || upToTarget) && intent != BotIntent.Idle && intent != BotIntent.Flee && !match.Contains(at);
                // Teams: all go the lead's way, chosen from where the lead stands (its route counts on with the NetId).
                if (toZone && variant < 0)
                    variant = leadId != 0 && Seen(view, leadId, ahead, out Vector3 leader)
                        ? nav.ChooseVariant(Feet(leader), route - (netId - leadId), settings.RouteDetour)
                        : nav.ChooseVariant(feet, route, settings.RouteDetour);
                if (toZone)
                    Progress(u, feet);
                // Teams: one behind goes to its neighbour first, not along its own way (which may part from it).
                Vector3 neighbour = default;
                bool chase = toZone && Catch(feet, out neighbour);
                if (!(chase ? nav.Plan(feet, neighbour, corners)
                      : toZone ? nav.PlanToZone(feet, variant, memory, corners) : nav.Plan(feet, goal, corners)))
                    corners.Clear();
                climbing = toZone;
                farBelow = toZone && match.Center.Y - match.HalfSize.Y - feet.Y > ClimbBelow;
                if (intent != was || target != wasTarget || fightPhase != wasPhase || u - planStart >= plan.Length * Slot
                    || (knocked && intent != BotIntent.Recover))
                    Replan(u, view, at, airborne);
            }
            if (u - planStart >= plan.Length * Slot)
                Replan(u, view, at, airborne);
            Arm(u, view, at, phase);

            if (climbing && me.Motor.Grounded && (hangUp > HangTicks || hangDown > HangTicks))
            {
                running = Maneuver.Sprint;
                return Remember(u, LetDown(u, me, Feet(hangUp > HangTicks ? mateAt : mateAt2)), !airborne);
            }
            // On a ladder the climb goes on whatever the bot wants: anything else would slide it off.
            if (climbing || ladderRoute.Count > 0)
            {
                running = Maneuver.Sprint;
                MoveInput climbed = Passing(u, view, self, me, phase, Climb(u, me));
                // Climbing, the pilot's own guess says whether the feet are down (the seen state is old).
                return Remember(u, climbed, ladderRoute.Count == 0 && Predicted.Grounded && u - lastJump > 3 && flight == LinkKind.None);
            }
            flight = LinkKind.None;
            hopping = false;

            int slot = (u - planStart) / Slot;
            Maneuver m = plan[Math.Min(slot, plan.Length - 1)];
            bool slotStart = (u - planStart) % Slot == 0;
            if (slotStart)
                running = m;
            // On a step-wide zone the stale view's guess overshoots: the own keys since say where it stands.
            if (TightHold(at))
            {
                JumpPilot.Body now = Predict(u, me.Motor);
                feet = new Vector3(now.X, now.Y, now.Z);
            }

            return Remember(u, Steer(u, view, me, at, feet, m, slotStart, airborne), !airborne);
        }

        int Slot => Math.Max(1, settings.SlotTicks);

        // How far from a target a bot likes to stand, inside the reach.
        const float Spacing = 2.3f;


        // A body's centre as seen, carried forward like the own; false when it is not in the view.
        static bool Seen(WorldSnapshot view, int id, float ahead, out Vector3 at)
        {
            int i = IndexOf(view, id);
            at = i < 0 ? default : Ahead(view.StateAt(i).Motor.Position, view.StateAt(i).Motor.Velocity, ahead);
            return i >= 0;
        }

        // Teams: a neighbour further than this and at least FollowMargin seconds further up the way is caught up with
        // first. Waiting rules all made it worse: one standing still anchors the chain and the other's jump falls short.
        // A row of three or four follows closer (measured at 4 m: squad 20 to 56 of 144 on top, trio median 494 to 328 s).
        const float FollowFar = 2f, RowFollowFar = 1.2f, FollowMargin = 0.3f;
        bool hasMate2;
        Vector3 mateAt2;
        int teamSize;                // teams: the members in the view, this bot too

        bool Behind(bool seen, Vector3 theirs, Vector3 feet)
            => seen && UMath.Magnitude(UMath.Sub(feet, theirs)) > (teamSize > 2 ? RowFollowFar : FollowFar)
               && nav.Grid.TimeToZone(theirs, variant) + FollowMargin < nav.Grid.TimeToZone(feet, variant);

        // A row of three or four: a jump that missed with a link near taut is the chain's fault, not the jump's
        // (the team's shared memory would learn the good way off); a pair keeps learning from every miss.
        const float TautAt = 4.6f;  // 0.4 m short of the 5 m link
        bool tautInFlight;
        Vector3 hopTo;               // the landing the hop was prepared for

        bool Taut(Vector3 feet)
            => teamSize > 2 && (hasMate && UMath.Magnitude(UMath.Sub(Feet(mateAt), feet)) > TautAt
                                || hasMate2 && UMath.Magnitude(UMath.Sub(Feet(mateAt2), feet)) > TautAt);

        // Teams: a neighbour hanging off the ground below on a taut link for 3 s is let down, the bot
        // walks towards it (else three can hang down a cliff from one for minutes). Measured, squad 5 m: 113 to 124 of
        // 144 on top; after 1 s worse (101), hauling (walking away) worse still (75); duo the same (mean 118 vs 120 s).
        const int HangTicks = 120;
        int hangUp, hangDown;

        bool Hangs(WorldSnapshot view, int id, in BodyState me)
        {
            int i = id != 0 ? IndexOf(view, id) : -1;
            if (i < 0)
                return false;
            MotorState s = view.StateAt(i).Motor;
            return !s.Grounded && s.Position.Y < me.Motor.Position.Y - 1f
                   && UMath.Magnitude(UMath.Sub(s.Position, me.Motor.Position)) > TautAt;
        }

        MoveInput LetDown(int u, in BodyState me, Vector3 to)
        {
            flight = LinkKind.None;
            hopping = false;
            Vector3 feet = Feet(me.Motor.Position);
            float moveYaw = UMath.Atan2(-(to.X - feet.X), -(to.Z - feet.Z)) * (180f / MathF.PI);
            LookAt(u, new JumpPilot.Body { X = feet.X, Y = feet.Y, Z = feet.Z }, to, moveYaw);
            walkKeys = JumpPilot.Keys(moveYaw - yaw, true, walkKeys);
            return new MoveInput { Yaw = yaw, Pitch = pitch, Move = walkKeys };
        }

        // The chain neighbour to catch up with: up the chain first, else down it.
        bool Catch(Vector3 feet, out Vector3 to)
        {
            to = Feet(hasMate ? mateAt : mateAt2);
            if (Behind(hasMate, to, feet))
                return true;
            to = Feet(mateAt2);
            return Behind(hasMate2, to, feet);
        }

        // From the view: the team's lead (lowest NetId, 0 for this bot or alone) and the chain neighbours.
        void Neighbours(WorldSnapshot view, out int lead, out int up, out int down)
        {
            lead = up = down = 0;
            teamSize = 1;
            if (team == 0)
                return;
            for (int i = 0; i < view.Count; i++)
            {
                int id = view.BodyAt(i).NetId;
                if (id == netId || view.StateAt(i).Team != team)
                    continue;
                teamSize++;
                if (id < netId && (lead == 0 || id < lead))
                    lead = id;
                if (id < netId && id > up)
                    up = id;
                if (id > netId && (down == 0 || id < down))
                    down = id;
            }
        }

        static int IndexOf(WorldSnapshot view, int id)
        {
            for (int i = 0; i < view.Count; i++)
                if (view.BodyAt(i).NetId == id)
                    return i;
            return -1;
        }

        static Vector3 Ahead(Vector3 p, Vector3 v, float seconds)
            => new Vector3(p.X + v.X * seconds, p.Y, p.Z + v.Z * seconds);

        static float Flat(Vector3 a, Vector3 b)
        {
            float dx = b.X - a.X, dz = b.Z - a.Z;
            return UMath.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>The utility AI: every intent and every target gets a score, the
        /// running one a bonus; among those close to the best the xorshift picks,
        /// weighted by score.</summary>
        void Think(WorldSnapshot view, int self, Vector3 at, MatchPhase phase, bool knocked)
        {
            offered = 0;

            void Offer(BotIntent i, int t, float score)
            {
                if (offered >= scores.Length || score <= 0f)
                    return;
                if (i == intent && t == target)
                    score += settings.Persistence;
                intents[offered] = i;
                targets[offered] = t;
                scores[offered++] = score;
            }

            bool live = phase == MatchPhase.Running;
            bool inZone = match != null && match.Contains(at);
            // Far below the zone a bot climbs and chases nobody (Luca's rule).
            bool below = match != null && !inZone && match.Center.Y - match.HalfSize.Y - Feet(at).Y > ClimbBelow;
            SimulationBody holder = view.Match.Holder;
            // Teams: the own team is never fought, and its hold is this bot's own (both from the view).
            team = view.StateAt(self).Team;
            int holderTeam = holder != null && IndexOf(view, holder.NetId) is var h and >= 0 ? view.StateAt(h).Team : 0;
            bool weHold = holder != null && (holder.NetId == netId || team != 0 && holderTeam == team);
            float reach = shotsLeft > 0 ? UMath.Max(settings.EngageRange, settings.BlasterRange * persona.Blaster) : settings.EngageRange;

            if (match != null && view.Match.Mode == MatchMode.Free)
                ThinkFree();
            else
                ThinkHill();
            Choose(view, at);

            // 1, 2, 3, Free (Luca): all race up first. Once a catcher was in the zone it must hunt until its
            // first catch while the runners keep away and wait it out; after that it keeps the zone (inside no
            // count runs, not even the rescue) and hits or shoots who comes, and the runners must go or shoot it off.
            void ThinkFree()
            {
                FreeRole role = (FreeRole)view.StateAt(self).Role;
                lurking = false;
                bool runner = role is FreeRole.Runner or FreeRole.Rescuing, catcher = role == FreeRole.Catcher;
                bool playing = live && view.Match.RoundTicks >= HillMatch.DrawTicks + HillMatch.HeadStartTicks;
                bool guarded = false, marks = false, rescue = false, anyCaught = false, ownCatch = false, catcherIn = false;
                for (int i = 0; i < view.Count; i++)
                {
                    BodyState s = view.StateAt(i);
                    FreeRole r = (FreeRole)s.Role;
                    guarded |= i != self && r == FreeRole.Catcher && NearHill(s.Motor.Position);
                    catcherIn |= r == FreeRole.Catcher && match.Contains(s.Motor.Position);
                    marks |= catcher && r == FreeRole.Runner && s.MarkedBy == netId;
                    rescue |= r == FreeRole.Rescuing;
                    anyCaught |= r == FreeRole.Caught;
                    ownCatch |= r == FreeRole.Caught && s.MarkedBy == netId;
                }
                // Whether a catcher stood in the zone this round yet, as this bot saw it (a new round starts over).
                if (view.Match.RoundTicks < seenRound)
                    catcherUp = false;
                seenRound = view.Match.RoundTicks;
                for (int i = 0; i < view.Count && !catcherUp; i++)
                    catcherUp = (FreeRole)view.StateAt(i).Role == FreeRole.Catcher && match.Contains(view.StateAt(i).Motor.Position);
                bool hunting = catcherUp && catcher && !ownCatch && !marks && !rescue;
                if (knocked)
                    Offer(BotIntent.Recover, 0, 2f);
                Offer(BotIntent.Idle, 0, live ? 0.1f : 1f);
                if (!live || !runner && !catcher)
                    return;
                // A runner counting in the zone stays while the count ends before a catcher can come in.
                bool finishing = runner && inZone && Finishes(view, self, at);
                if (runner)
                {
                    // A guarded zone is lurked at and gone for when the catcher is too far to come back in time
                    // or busy with another (Luca's plan: runners get the catcher off the zone).
                    // Far below the lurking ring it climbs on (the lurking place is only found from near by).
                    float opening = guarded ? Opening(view, self, at) : 0f;
                    bool below = guarded && Flat(at, match.Center) > LurkRing + 10f;
                    Offer(BotIntent.Capture, 0, inZone ? 0f : !catcherUp || !guarded ? 1.2f : below ? UMath.Max(0.5f, opening)
                        : anyCaught ? UMath.Max(0.2f, opening) : UMath.Max(0.05f, opening));
                    lurking = guarded && !inZone;
                    Offer(BotIntent.Idle, 0, lurking ? 0.4f : 0f);
                    Offer(BotIntent.Hold, 0, inZone ? finishing ? 2.6f : catcherIn ? 0.3f : 1.3f : 0f);
                }
                if (catcher)
                {
                    Offer(BotIntent.Capture, 0, inZone ? 0f : !catcherUp ? 2.2f : hunting ? 0.3f : 1.6f);
                    Offer(BotIntent.Hold, 0, inZone ? marks || rescue ? 2.2f : hunting ? 0.3f : 1f : 0f);
                }
                if (!playing)
                    return;
                for (int i = 0; i < view.Count; i++)
                {
                    BodyState s = view.StateAt(i);
                    FreeRole r = (FreeRole)s.Role;
                    if (i == self || (runner ? r != FreeRole.Catcher : r is not (FreeRole.Runner or FreeRole.Rescuing) || s.MarkedBy == netId))
                        continue;
                    Vector3 there = Ahead(s.Motor.Position, s.Motor.Velocity, Reaction * Dt);
                    float d = UMath.Magnitude(UMath.Sub(there, at));
                    bool theyIn = match.Contains(there), shoot = shotsLeft > 0 && d < settings.BlasterRange;
                    int id = view.BodyAt(i).NetId;
                    if (runner && !theyIn && d < (catcherUp ? FleeRange : RaceFlee) && !(inZone && role == FreeRole.Rescuing) && !finishing)
                        Offer(BotIntent.Flee, id, 0.6f + 1.4f * (1f - d / FleeRange));
                    else if (runner && theyIn && d < settings.EngageRange && (inZone || Engaged(view, i, self)))
                        Offer(BotIntent.Attack, id, 1.6f - d / settings.EngageRange);
                    else if (runner && theyIn && shoot && anyCaught)
                        Offer(BotIntent.Attack, id, 1.4f);
                    else if (catcher && theyIn)
                        Offer(BotIntent.Attack, id, 2f);
                    else if (catcher && !catcherUp)
                    {
                        // Up first; a runner met on the way is still tried for when close (Luca).
                        if (d < settings.EngageRange)
                            Offer(BotIntent.Attack, id, 1.4f + 1.4f * (1f - d / settings.EngageRange));
                    }
                    else if (hunting && d < HuntRange)
                        Offer(BotIntent.Attack, id, 0.8f + UMath.Max(0f, 1f - d / HuntRange) + Weakest * UMath.Min(1f, s.DamagePercent / 100f));
                    else if (catcher && !rescue && NearHill(there) && d < settings.EngageRange)
                        Offer(BotIntent.Attack, id, 1.3f);
                    else if (catcher && !rescue && shoot && inZone)
                        Offer(BotIntent.Attack, id, 1.1f - 0.3f * d / settings.BlasterRange);
                }
            }

            void ThinkHill()
            {
                if (knocked)
                    Offer(BotIntent.Recover, 0, 2f);
                float hold = 0f;
                if (live && match != null)
                {
                    Offer(BotIntent.Capture, 0, inZone ? 0f : 1.2f);
                    // Alone in the zone it is taken by staying; held, it is kept by staying, the more the warier.
                    // Shared with others and not held, staying scores nothing: they have to go first.
                    hold = view.Match.Inside <= 1 ? HoldAlone : weHold ? HoldKept + 0.2f * persona.Caution : HoldShared;
                    Offer(BotIntent.Hold, 0, inZone ? hold : 0f);
                }
                int ownDamage = (int)view.StateAt(self).DamagePercent, bestScore = 0;
                for (int i = 0; i < view.Count; i++)
                    bestScore = Math.Max(bestScore, view.StateAt(i).ScoreTicks);
                watchId = inZone && live ? Watch(view, at) : 0;
                Offer(BotIntent.Idle, 0, live ? 0.05f : phase == MatchPhase.Over ? 1f : 0.4f);

                for (int i = 0; i < view.Count; i++)
                {
                    SimulationBody other = view.BodyAt(i);
                    BodyState s = view.StateAt(i);
                    if (i == self || other.NetId == 0 || team != 0 && s.Team == team || (FreeRole)s.Role == FreeRole.Waiting)
                        continue;
                    Vector3 there = Ahead(s.Motor.Position, s.Motor.Velocity, Reaction * Dt);
                    float d = UMath.Magnitude(UMath.Sub(there, at));
                    // Only a running round is fought over: no hits in the lobby,
                    // the countdown or after a win. With shots left, from further.
                    if (d > reach || !live || below)
                        continue;

                    // Fights are about the hill: far from it they are worth little.
                    bool theyHold = match != null && match.Contains(there);
                    float score = 0.3f + 0.5f * UMath.Max(0f, 1f - d / settings.EngageRange)
                                + (theyHold ? 0.6f : 0f)
                                + (holder == other || holderTeam != 0 && s.Team == holderTeam ? 0.4f : 0f)
                                + 0.2f * UMath.Min(1f, s.DamagePercent / 100f);
                    if (nav.NearestEdge(Feet(there), 2.5f, out _, out _))
                        score += 0.2f;
                    if (live && match != null && !theyHold && !NearHill(at) && !NearHill(there))
                        score *= 0.4f;
                    if (inZone && !theyHold && d > 4f)
                        score *= 0.5f;
                    // Holding, only who comes for the zone is fought.
                    if (weHold && !theyHold && !NearHill(there))
                        score *= 0.3f;
                    if (inZone && !theyHold && Snipes(at, there, d))
                        score = UMath.Max(score, Snipe + SnipeNear * (1f - d / SnipeRange));
                    float worth = FightWorth(view, i, score, there, holder == other || theyHold, ownDamage, bestScore);
                    if (inZone && d < DefendRange && Threatens(there))
                        worth = UMath.Max(worth, hold + Defend);
                    Offer(BotIntent.Attack, other.NetId, worth);
                }
            }
        }

        int offered;

        // 1, 2, 3, Free: a runner flees a catcher closer than this; a catcher without a catch hunts this far (m).
        // While all race up, a runner only dodges a catcher right beside it.
        const float FleeRange = 12f, HuntRange = 60f, RaceFlee = 5f;
        bool catcherUp;
        int seenRound = int.MaxValue;

        // The intent among the offers (Think): the best ones by weighted chance.
        void Choose(WorldSnapshot view, Vector3 at)
        {
            if (offered == 0)
            {
                intent = BotIntent.Idle;
                target = 0;
                goal = Feet(at);
                return;
            }

            float best = 0f;
            for (int i = 0; i < offered; i++)
                best = UMath.Max(best, scores[i]);
            float floor = best * (1f - settings.Randomness), total = 0f;
            for (int i = 0; i < offered; i++)
                if (scores[i] >= floor)
                    total += scores[i];
            float roll = BotRandom.Unit(ref rng) * total;
            int pick = 0;
            for (int i = 0; i < offered; i++)
            {
                if (scores[i] < floor)
                    continue;
                pick = i;
                roll -= scores[i];
                if (roll < 0f)
                    break;
            }

            intent = intents[pick];
            target = targets[pick];
            goal = GoalOf(view, at);
        }

        // Within a few metres of the zone's box, sideways.
        bool NearHill(Vector3 p)
            => match != null && UMath.Abs(p.X - match.Center.X) < match.HalfSize.X + 4f &&
               UMath.Abs(p.Z - match.Center.Z) < match.HalfSize.Z + 4f;

        Vector3 Feet(Vector3 position) => new Vector3(position.X, position.Y - body.StandHeight * 0.5f, position.Z);

        Vector3 GoalOf(WorldSnapshot view, Vector3 at)
        {
            switch (intent)
            {
                case BotIntent.Capture:
                case BotIntent.Hold:
                case BotIntent.Recover:
                    // 1, 2, 3, Free: a count is kept in the middle, where no step or knock takes it out.
                    if (intent == BotIntent.Hold && view.Match.Mode == MatchMode.Free)
                        return Middle(at);
                    if (intent == BotIntent.Hold)
                        ShiftSpot(thinkTick);
                    else if (!hasSpot)
                        PickSpot();
                    return spot;

                case BotIntent.Attack:
                    int i = IndexOf(view, target);
                    if (i < 0)
                        return Feet(at);
                    BodyState s = view.StateAt(i);
                    Vector3 there = Feet(Ahead(s.Motor.Position, s.Motor.Velocity, Reaction * Dt + 0.2f));
                    // Shot from the zone when in sight: a holder at one coming up, in 1, 2, 3, Free a catcher at a
                    // runner outside; a runner shoots at the catcher in the zone from its lurking place.
                    if (Flat(at, there) > 4.5f && shotsLeft > 0 && match != null
                        && IndexOf(view, netId) is var me and >= 0
                        && (view.Match.Mode == MatchMode.Free ? Stands((FreeRole)view.StateAt(me).Role, at, s) : match.Contains(at) && !match.Contains(there))
                        && nav.InSight(UMath.Add(at, new Vector3(0f, 0.6f, 0f)), Ahead(s.Motor.BodyCenter, s.Motor.Velocity, Reaction * Dt)))
                        return view.Match.Mode == MatchMode.Free && !match.Contains(at) ? Lurk(at) : Feet(at);
                    if (Flat(at, there) > 4.5f)
                        return there;

                    // Close by: keep a step inside the reach instead of running
                    // into them, on the side away from the nearest edge, so the
                    // knock, which points away from us, goes over it.
                    Vector3 side = new Vector3(at.X - there.X, 0f, at.Z - there.Z);
                    if (nav.NearestEdge(there, 4f, out Vector3 edge, out _))
                        side = new Vector3(there.X - edge.X, 0f, there.Z - edge.Z);
                    if (UMath.SqrMagnitude(side) < 1e-4f)
                        return there;
                    Vector3 stand = UMath.Add(there, UMath.Mul(UMath.Normalized(side), Spacing));
                    return nav.Nearest(stand, out Vector3 onMesh) ? onMesh : there;

                case BotIntent.Flee:
                    // Away from the catcher, 10 m on, where the climbing grid has ground.
                    int fi = IndexOf(view, target);
                    if (fi < 0)
                        return Feet(at);
                    return Refuge(at, view.StateAt(fi).Motor.Position);

                default:
                    return lurking && intent == BotIntent.Idle ? Lurk(at) : Feet(at);
            }
        }

        bool Stands(FreeRole own, Vector3 at, in BodyState target)
        {
            bool theyIn = match.Contains(Ahead(target.Motor.Position, target.Motor.Velocity, Reaction * Dt));
            return own == FreeRole.Catcher ? match.Contains(at) && !theyIn
                 : own == FreeRole.Runner && (FreeRole)target.Role == FreeRole.Catcher && theyIn;
        }

        // A place on the hill of its own, so the bots do not all pile on its centre.
        void PickSpot()
        {
            if (match == null)
                return;
            float angle = BotRandom.Unit(ref rng) * MathF.PI * 2f;
            float reach = UMath.Min(match.HalfSize.X, match.HalfSize.Z), hole = match.Hole;
            // A ring (Volcano's crater rim): in it, a metre off both edges, never in the hole.
            float radius = hole > 0f ? hole + 1f + BotRandom.Unit(ref rng) * UMath.Max(0f, reach - hole - 2f)
                : 0.5f + BotRandom.Unit(ref rng) * reach * 0.45f;
            var p = new Vector3(match.Center.X + radius * UMath.Cos(angle), match.Center.Y - match.HalfSize.Y,
                                match.Center.Z + radius * UMath.Sin(angle));
            spot = nav.Nearest(p, out Vector3 onMesh) ? onMesh : p;
            hasSpot = true;
        }

        /// <summary>A fresh maneuver plan by wave function collapse. Attacking, the slot
        /// in which the target should come within reach must swing, mostly after a slide;
        /// in the air no jump may start.</summary>
        void Replan(int u, WorldSnapshot view, Vector3 at, bool airborne)
        {
            Array.Clear(allowed);
            if (airborne)
                allowed[0] = (ushort)(ManeuverWfc.All & ~(1 << (int)Maneuver.Jump));

            int i = intent == BotIntent.Attack && fightPhase != FightPhase.Disengage ? IndexOf(view, target) : -1;
            if (i >= 0)
            {
                float d = Flat(at, view.StateAt(i).Motor.Position);
                int k = (int)MathF.Floor(UMath.Max(0f, d - fists.Range + 0.3f) / (body.SprintSpeed * tuning.Speed * Slot * Dt));
                if (k < allowed.Length)
                    allowed[k] = (ushort)(1 << (int)Maneuver.Strike);

                // Mostly slide in: the attacker's speed adds to the knock; now and then jump in and swing in the air.
                float way = k >= 1 && k < allowed.Length ? BotRandom.Unit(ref rng) : 1f;
                if (way < 0.6f)
                {
                    allowed[k - 1] = (ushort)(1 << (int)Maneuver.Slide);
                    if (k >= 2)
                        allowed[k - 2] = (ushort)(1 << (int)Maneuver.Sprint);
                }
                else if (way < 0.8f)
                    allowed[k - 1] = (ushort)(1 << (int)Maneuver.Jump);
            }

            if (TightHold(at))
                for (int k = 0; k < allowed.Length; k++)
                {
                    ushort keep = (ushort)(allowed[k] & Standing);
                    allowed[k] = keep == 0 ? Standing : keep;
                }

            plan = wfc.Collapse(allowed, running, PlanWeights, ref rng);
            planStart = u;
        }

        // Seconds a failed jump adds to it, and that a floor without progress adds to its way.
        const float FailedJump = 3f;
        // Teams share one memory and both members judge the same miss, often one the chain caused:
        // a quarter each (Volcano duo: mean end height 37 -> 71 m; MountDestiny, Domus a little faster).
        // A hop given up or never flyable is no chain's fault: full, or the bot waits and plans it again.
        const float TeamMiss = 0.25f;
        float Missed => teamSize > 1 ? FailedJump * TeamMiss : FailedJump;
        const float NoProgress = 2f;
        const int ProgressTicks = 160;

        /// <summary>Learns on the way up, besides what each search teaches: a floor
        /// counts as further away when the time to the zone has not dropped for a
        /// while.</summary>
        void Progress(int u, Vector3 feet)
        {
            // A long ladder takes longer than the patience and gets nowhere nearer on the floors.
            if (ladderRoute.Count > 0)
            {
                bestTick = u;
                return;
            }
            float left = nav.Grid.TimeToZone(feet, variant);
            if (left < bestTime - 0.5f)
            {
                bestTime = left;
                bestTick = u;
            }
            else if (u - bestTick > ProgressTicks)
            {
                nav.Grid.Stuck(feet, NoProgress, memory);
                bestTime = left;
                bestTick = u;
            }
        }

        /// <summary>The keys of the last tick, for probes.</summary>
        public MoveInput LastInput { get; private set; }

        MoveInput Remember(int u, MoveInput input, bool ground = false)
        {
            input.Move = Thumb(u, input.Move, !ground || input.JumpPresses > 0);
            // A double tap planned for a jump that never left the ground (the body was falling already) would
            // fire the fall's double jump alone, too low for the jump's target: kept back.
            if (seenFell && input.JumpPresses >= 2)
                input.JumpPresses = 0;
            input.Blaster = holdBlaster;
            LastInput = input;
            past[u % past.Length] = input;
            pastTick[u % past.Length] = u;
            return input;
        }

        // Further below the zone than this, a bot climbing does not fight.
        const float ClimbBelow = 15f;

        // A hop is flown from this far before its take-off corner; given up after so many ticks on the ground.
        const float RunUp = 2f;
        const int HopPatience = 120, RePress = 1;   // one press more only: a second would complete a double tap

        /// <summary>Where the own body is now: the seen state carried forward over the
        /// reaction time with the bot's own keys since, in the pilot's model of the
        /// motor, as a body knows its own steps.</summary>
        JumpPilot.Body Predict(int u, in MotorState m)
        {
            JumpPilot.Body b = pilot.From(m, body.StandHeight);
            for (int k = u - Reaction; k < u; k++)
                if (k >= 0 && pastTick[k % past.Length] == k)
                    pilot.Step(ref b, past[k % past.Length]);
            return b;
        }

        // Where the own body is now on the floor it stands on, as Predict without the grid's walls.
        JumpPilot.Body Coast(int u, in MotorState m)
        {
            JumpPilot.Body b = pilot.From(m, body.StandHeight);
            for (int k = u - Reaction; k < u; k++)
                if (k >= 0 && pastTick[k % past.Length] == k)
                    pilot.Coast(ref b, past[k % past.Length]);
            return b;
        }

        /// <summary>Climbing: the way and nothing else. Walks from corner to corner; a
        /// jump on the way is the pilot's (JumpPilot): it takes off when its model lands
        /// the jump on the top and steers the flight there. A jump that does not end up
        /// there costs this bot more next time.</summary>
        MoveInput Climb(int u, in BodyState me)
        {
            if (Ladder(u, me, out MoveInput climbed))
                return climbed;
            // Jammed off the ground (a body can wedge between steep faces and
            // cannot jump there): wiggle, a quarter turn every half second.
            bool jammed = !me.Motor.Grounded && Flat(me.Motor.Position, jamAt) < 0.05f && UMath.Abs(me.Motor.Position.Y - jamAt.Y) < 0.05f;
            jamTicks = jammed ? jamTicks + 1 : 0;
            if (!jammed)
                jamAt = me.Motor.Position;
            if (jamTicks > 40)
            {
                flight = LinkKind.None;
                hopping = false;
                if (jamTicks == 41)
                    jamYaw = yaw;
                // The push turns at once, the view follows by hand: keys towards the wiggle's way, not the view's.
                float wiggle = (jamYaw + 90f * ((jamTicks - 40) / 20)) * (MathF.PI / 180f);
                Look(u, wiggle * (180f / MathF.PI), pitch, settings.TurnRate * 2f);
                return new MoveInput { Yaw = yaw, Pitch = pitch, Move = KeysFor(new Vector3(-UMath.Sin(wiggle), 0f, -UMath.Cos(wiggle)), yaw) };
            }
            JumpPilot.Body b = Predict(u, me.Motor);
            var feet = new Vector3(b.X, b.Y, b.Z);
            Predicted = b;
            eyeAbove = me.Motor.EyePosition.Y - Feet(me.Motor.Position).Y;
            while (unjudgedCount > 0 && u >= unjudged[0].At)
            {
                Verify(u, Feet(me.Motor.Position), unjudged[0]);
                Array.Copy(unjudged, 1, unjudged, 0, --unjudgedCount);
            }

            if (flight != LinkKind.None)
            {
                if (b.Grounded && u - lastJump > 3 || u - lastJump > 60)
                {
                    flight = LinkKind.None;
                    hopping = false;
                    if (unjudgedCount == unjudged.Length)
                        Array.Copy(unjudged, 1, unjudged, 0, --unjudgedCount);
                    unjudged[unjudgedCount++] = new Pending
                    {
                        At = u + Reaction + 3, From = fromFloor, To = toFloor, Spot = landing,
                        Time = nav.Grid.TimeToZone(landing, variant), Taut = tautInFlight,
                    };
                }
                else
                {
                    tautInFlight |= Taut(feet);
                    LookAt(u, b, landing, UMath.Atan2(-hop.DX, -hop.DZ) * (180f / MathF.PI));
                    MoveInput flying = pilot.Drive(hop, b, yaw, ref attempt);
                    flying.Pitch = pitch;
                    // On a rough flank the body is off the ground now and then, and a press there is lost: pressed
                    // again as a player would. After a take-off it is a double tap's first (Fly allows for it); after
                    // a lost one it fires the fall's double jump at once, the most height left (Volcano 80 -> 56 of 312).
                    if (u - lastJump <= RePress && flying.JumpPresses == 0)
                        flying.JumpPresses = 1;
                    return flying;
                }
            }

            for (int c = 1; c + 1 < corners.Count; c++)
            {
                Corner k = corners[c];
                if (k.Link == LinkKind.Ladder)
                    break;
                if (k.Link != LinkKind.Jump && k.Link != LinkKind.DoubleJump)
                    continue;
                if (Flat(feet, k.Position) > RunUp)
                    break;
                Corner land = corners[c + 1];
                if (!hopping || fromFloor != k.Floor || toFloor != land.Floor || teamSize > 2 && Flat(land.Position, hopTo) > 0.2f)
                {
                    fromFloor = k.Floor;
                    toFloor = land.Floor;
                    hopTo = land.Position;
                    Vector3 was = hop.From;
                    hopping = pilot.Prepare(k.Position, land.Position, out hop);
                    attempt = default;
                    // Swapping between take-offs side by side without a jump is
                    // the same try: its patience goes on, or it never runs out.
                    if (!(u - hopSeen <= 40 && lastJump < hopStart && Flat(was, k.Position) < 1f))
                        hopStart = u;
                    if (!hopping)
                    {
                        nav.Grid.Punish(fromFloor, toFloor, FailedJump * 3f, memory);
                        break;
                    }
                }
                if (u - hopStart > HopPatience)
                {
                    // No take-off that lands: let the way go round it.
                    HopsGivenUp++;
                    nav.Grid.Punish(fromFloor, toFloor, FailedJump, memory);
                    hopping = false;
                    hopStart = u;
                    break;
                }
                hopSeen = u;
                LookAt(u, b, land.Position, UMath.Atan2(-hop.DX, -hop.DZ) * (180f / MathF.PI));
                MoveInput input = pilot.Drive(hop, b, yaw, ref attempt);
                input.Pitch = pitch;
                if (input.JumpPresses == 1)
                {
                    lastJump = u;
                    Hops++;
                    HopLog?.Invoke(FormattableString.Invariant(
                        $"{u} Bot {netId}: jump {(attempt.Twice ? "double" : "single")} at {b.X:F2} {b.Y:F2} {b.Z:F2} v {b.VX:F1} {b.VZ:F1}, from {hop.From.X:F2} {hop.From.Y:F2} {hop.From.Z:F2} direction {hop.DX:F2} {hop.DZ:F2}, edge {hop.Edge:F1} lip {hop.Lip:F1} target {hop.Target:F1} end {hop.End:F1} rise {hop.Rise:F2} need {hop.Need:F2}"));
                    flight = k.Link;
                    landing = land.Position;
                    tautInFlight = Taut(feet);
                }
                return input;
            }
            return Walk(u, me, feet);
        }

        // Whether the last jump came down where it should; a miss costs it more next time.
        void Verify(int u, Vector3 seen, in Pending l)
        {
            // Down on the top, or anywhere at least as close to the zone; a chained jump on from it is seen rising.
            bool missed = seen.Y < l.Spot.Y - 0.3f ||
                          Flat(seen, l.Spot) > 0.8f && nav.Grid.TimeToZone(seen, variant) > l.Time + 0.5f;
            if (missed && !l.Taut)
                nav.Grid.Punish(l.From, l.To, Missed, memory);
            HopsLanded += missed ? 0 : 1;
            Judged?.Invoke(l.From, l.To, missed);
            HopLog?.Invoke(FormattableString.Invariant(
                $"{u} Bot {netId}: {(missed ? "MISSED" : "good")} sees {seen.X:F2} {seen.Y:F2} {seen.Z:F2}, target {l.Spot.X:F2} {l.Spot.Y:F2} {l.Spot.Z:F2}"));
        }

        /// <summary>Climbing far below the zone a bot swings only at whoever is right in
        /// front of it, within reach and at most 60° off its view: a flick for that one
        /// tick, its way and its view stay as they are.</summary>
        MoveInput Passing(int u, WorldSnapshot view, int self, in BodyState me, MatchPhase phase, MoveInput input)
        {
            if (!farBelow || ladderRoute.Count > 0 || phase != MatchPhase.Running || input.JumpPresses > 0 || u < lastStrike + fists.CooldownTicks ||
                !CaneReady(u) || Hopping && u >= glanceUntil)
                return input;
            Vector3 eye = Ahead(me.Motor.EyePosition, me.Motor.Velocity, Reaction * Dt);
            float best = fists.Range - 0.2f;
            int pick = -1, mine = me.Team;
            Vector3 aim = Vector3.Zero;
            bool freeMode = view.Match.Mode == MatchMode.Free;
            FreeRole myRole = (FreeRole)me.Role;
            for (int i = 0; i < view.Count; i++)
            {
                BodyState s = view.StateAt(i);
                FreeRole otherRole = (FreeRole)s.Role;
                if (i == self || view.BodyAt(i).NetId == 0 || mine != 0 && s.Team == mine
                    || otherRole is FreeRole.Waiting or FreeRole.Caught or FreeRole.Free)
                    continue;
                if (freeMode && (myRole == FreeRole.Catcher) == (otherRole == FreeRole.Catcher))
                    continue;
                Vector3 d = UMath.Sub(Ahead(s.Motor.BodyCenter, s.Motor.Velocity, Reaction * Dt), eye);
                float flat = UMath.Sqrt(d.X * d.X + d.Z * d.Z);
                float off = MathF.IEEERemainder(UMath.Atan2(-d.X, -d.Z) * (180f / MathF.PI) - yaw, 360f);
                if (flat < best && UMath.Abs(off) < 60f)
                {
                    best = flat;
                    pick = i;
                    aim = d;
                }
            }
            if (pick < 0)
                return input;
            // A glance: the hand turns there (Look), the swing once the view is on it, then back to the way.
            float flatAim = UMath.Sqrt(aim.X * aim.X + aim.Z * aim.Z);
            glanceYaw = UMath.Atan2(-aim.X, -aim.Z) * (180f / MathF.PI) + missYaw * settings.AimError * persona.Accuracy;
            glancePitch = UMath.Clamp(UMath.Atan2(aim.Y, flatAim) * (180f / MathF.PI) + missPitch * settings.AimError * persona.Accuracy, -60f, 60f);
            glanceUntil = u + 10;
            if (UMath.Magnitude(aim) < fists.Range - 0.2f && OnTarget(UMath.Atan2(-aim.X, -aim.Z) * (180f / MathF.PI),
                                                                  UMath.Atan2(aim.Y, flatAim) * (180f / MathF.PI), flatAim))
            {
                SwingEye = eye;
                SwingCentre = UMath.Add(eye, aim);
                SwingFrom = 2;
                input.AttackPresses = 1;
                lastStrike = u;
                glanceUntil = u + 4;
            }
            return input;
        }

        // A yaw to turn to, the eyes on a spot: up at a top, down at the way.
        void LookAt(int u, in JumpPilot.Body b, Vector3 spot, float wantYaw)
        {
            float dx = spot.X - b.X, dz = spot.Z - b.Z;
            float far = UMath.Max(UMath.Sqrt(dx * dx + dz * dz), 2f);
            float wantPitch = UMath.Atan2(spot.Y + 0.3f - (b.Y + eyeAbove), far) * (180f / MathF.PI);
            Look(u, wantYaw, UMath.Clamp(wantPitch, -35f, 35f), settings.TurnRate);
        }

        /// <summary>The view as a hand moves a mouse (BotBrain.Aim): speeds up into a turn, slows into the
        /// target, follows a moving one and never rests perfectly still (a slow wander of a degree or two, less
        /// while aiming). At most maxRate a tick; a glance at someone in passing goes first.</summary>
        void Look(int u, float wantYaw, float wantPitch, float maxRate, float wander = 1f)
        {
            if (u < glanceUntil && ladderRoute.Count == 0)
                (wantYaw, wantPitch, wander) = (glanceYaw, glancePitch, 0.3f);
            double t = u * Dt, phase = netId * 1.618;
            float wanderYaw = wander * (float)(1.2 * DetMath.Sin(t * 0.9 + phase) + 0.6 * DetMath.Sin(t * 2.3 + phase * 1.7));
            float wanderPitch = wander * (float)(1.0 * DetMath.Sin(t * 0.7 + phase * 2.1) + 0.5 * DetMath.Sin(t * 1.9 + phase * 0.6));
            float accel = HandAccel * persona.Hand * maxRate / UMath.Max(1f, settings.TurnRate);
            float follow = MathF.IEEERemainder(wantYaw - lastWantYaw, 360f);
            lastWantYaw = wantYaw;
            yawRate = Hand(yawRate, MathF.IEEERemainder(wantYaw + wanderYaw - yaw, 360f), follow, maxRate, accel);
            yaw = MathF.IEEERemainder(yaw + yawRate, 360f);
            float nodFollow = wantPitch - lastWantPitch;
            lastWantPitch = wantPitch;
            pitchRate = Hand(pitchRate, UMath.Clamp(wantPitch + wanderPitch, -60f, 60f) - pitch, nodFollow, maxRate, accel);
            pitch += pitchRate;
        }

        // How far ahead on the way a walking bot aims, metres.
        const float Pursuit = 1.8f;

        // Between jumps: towards a point a little ahead on the way, not from
        // corner to corner, sprinting where it is far.
        MoveInput Walk(int u, in BodyState me, Vector3 feet)
        {
            Vector3 toward = PursuitPoint(feet, out float open);
            var input = new MoveInput { Sprint = open > 2f };
            Vector3 way = new Vector3(toward.X - feet.X, 0f, toward.Z - feet.Z);
            float distance = UMath.Magnitude(way);
            float moveYaw = distance > 1e-3f ? UMath.Atan2(-way.X, -way.Z) * (180f / MathF.PI) : yaw;
            var b = new JumpPilot.Body { X = feet.X, Y = feet.Y, Z = feet.Z };
            LookAt(u, b, new Vector3(toward.X, toward.Y - 0.3f, toward.Z), moveYaw);
            input.Yaw = yaw;
            input.Pitch = pitch;
            walkKeys = JumpPilot.Keys(moveYaw - yaw, distance > 0.15f, walkKeys);

            // Stuck against something the grid does not know: hop.
            float speed = UMath.Magnitude(new Vector3(me.Motor.Velocity.X, 0f, me.Motor.Velocity.Z));
            stuckTicks = distance > 0.3f && speed < 0.5f ? stuckTicks + 1 : 0;
            if (stuckTicks > 30 && me.Motor.Grounded && u - lastJump >= 20)
            {
                Jump(u, ref input, me.Motor.Sliding);
                stuckTicks = 0;
            }
            if (Blocked(u, me, distance > 0.3f))
                walkKeys = JumpPilot.Keys(moveYaw + 90f * dodgeSide - yaw, true, walkKeys);
            if (u < jumpHeldUntil)
                input.JumpHeld = true;
            input.Move = walkKeys;
            return input;
        }

        // The point Pursuit metres on along the corners from the feet, never
        // past a corner where a jump starts; open is the way to that corner.
        Vector3 PursuitPoint(Vector3 feet, out float open)
        {
            open = 0f;
            Vector3 at = feet;
            for (int c = 1; c < corners.Count; c++)
            {
                open += Flat(at, corners[c].Position);
                at = corners[c].Position;
                if (Takeoff(corners[c].Link))
                    break;
            }
            at = feet;
            float left = Pursuit;
            for (int c = 1; c < corners.Count; c++)
            {
                Vector3 next = corners[c].Position;
                float d = Flat(at, next);
                if (d >= left)
                    return new Vector3(at.X + (next.X - at.X) * left / d, next.Y, at.Z + (next.Z - at.Z) * left / d);
                left -= d;
                at = next;
                if (Takeoff(corners[c].Link))
                    break;
            }
            return corners.Count > 1 ? at : goal;
        }

        // A link the pilot jumps or the bot climbs; a drop is walked off.
        static bool Takeoff(LinkKind link)
            => link == LinkKind.Jump || link == LinkKind.DoubleJump || link == LinkKind.Ladder || link == LinkKind.LadderJump;

        // Nearer a ladder's way in than this a bot takes it; nearer the line-up point it faces the wall.
        const float LadderNear = 2.5f, LadderLineUp = 0.6f;
        // Seconds a climb may take beyond its height at climbing speed before it is given up.
        const float LadderSpare = 10f;
        // A change round a corner: at most so many ticks in round it after going out past the edge.
        const int CornerIn = 30;
        // On a ladder: steering back to the middle per metre aside, and the least push that still climbs (0.3).
        const float SideGain = 1.2f, ClimbPush = 0.45f;

        /// <summary>A ladder on the way: walked into (facing the wall, forward) or jumped at from a floor
        /// further off, then climbed, round the pillar's corners to the next ladder where one ends under
        /// a wall, and off the top onto the floor the way goes on from. The view is Reaction ticks old,
        /// so the climb runs ahead of it on the motor's speeds. False when no ladder is at hand.</summary>
        bool Ladder(int u, in BodyState me, out MoveInput input)
        {
            input = default;
            Vector3 seen = Feet(me.Motor.Position);
            if (ladderRoute.Count == 0 && !(me.Motor.Climbing ? Adopt(u, me.Motor.Ladder, seen) : TakeLadder(u, seen, -1)))
                return false;

            int seenOn = me.Motor.Climbing ? ladderRoute.IndexOf(me.Motor.Ladder) : -1;
            // Caught another ladder on the way to this one: from there, to the same floor if it leads there.
            bool toppingOut = me.Motor.Climbing && seen.Y >= nav.Ladders[me.Motor.Ladder].Top - 0.3f;
            int bestExit = me.Motor.Climbing ? nav.Grid.BestExit(me.Motor.Ladder, variant) : -1;
            if (me.Motor.Climbing && seenOn < 0 && !toppingOut &&
                ((ladderTo >= 0 && nav.Grid.LadderRoute(me.Motor.Ladder, ladderTo, rerouted)) ||
                 (bestExit >= 0 && nav.Grid.LadderRoute(me.Motor.Ladder, bestExit, rerouted))))
            {
                int newExit = ExitOf(rerouted[^1]);
                if (newExit >= 0)
                {
                    ladderRoute.Clear();
                    ladderRoute.AddRange(rerouted);
                    ladderTo = newExit;
                    ladderExit = nav.Grid.FloorFeet(ladderTo);
                    HopLog?.Invoke(FormattableString.Invariant($"{u} Bot {netId}: ladder rerouted from {me.Motor.Ladder} by {string.Join(",", ladderRoute)}"));
                    ladderStage = 0;
                    cornerStart = -1;
                    seenOn = 0;
                }
            }
            if (seenOn > ladderStage)
            {
                ladderStage = seenOn;
                cornerStart = -1;
                HopLog?.Invoke(FormattableString.Invariant($"{u} Bot {netId}: ladder round the corner onto {me.Motor.Ladder} at {seen.Y:F1}"));
            }
            if (seenOn >= 0 && !ladderHeld)
                HopLog?.Invoke(FormattableString.Invariant($"{u} Bot {netId}: ladder caught {me.Motor.Ladder} at {seen.Y:F1}"));
            ladderHeld |= seenOn >= 0;
            LadderStrip s = nav.Ladders[ladderRoute[ladderStage]];
            bool up = !me.Motor.Climbing && seen.Y > ladderExit.Y - 0.3f && Flat(seen, ladderExit) < 1.5f;
            bool turning = cornerStart >= 0 && u - cornerStart <= cornerOut + CornerIn + Reaction;
            bool fell = ladderHeld && seenOn < 0 && !turning && !up;
            bool missed = ladderJumpAt >= 0 && !ladderHeld && u - ladderJumpAt > Reaction + 30 && me.Motor.Grounded;
            bool late = u - ladderStart > ladderTicks;
            bool far = !ladderHeld && ladderJumpAt < 0 && Flat(seen, ladderTakeoff) > LadderNear + 1f;
            // Still seen topping out of the last ladder: not a wrong one, the view is behind.
            if (up || fell || missed || late || far || me.Motor.Climbing && seenOn < 0 && !toppingOut)
            {
                // A way that never got there costs this bot more next time; a knock off does not.
                if (missed || late || fell && cornerStart >= 0)
                    nav.Grid.Punish(ladderFrom, ladderTo, FailedJump * 3f, memory);
                if (HopLog != null)
                {
                    Vector3 rel = new Vector3(me.Motor.Position.X - s.Foot.X, 0f, me.Motor.Position.Z - s.Foot.Z);
                    string why = up ? "UP" : fell ? "FELL" : missed ? "MISSED" : late ? "LATE" : far ? "FAR" : "WRONG";
                    HopLog(FormattableString.Invariant(
                        $"{u} Bot {netId}: ladder {why} at {seen.X:F1} {seen.Y:F1} {seen.Z:F1}, stage {ladderStage}/{ladderRoute.Count}, corner {cornerStart >= 0}, exit {ladderExit.Y:F1}, off {UMath.Dot(rel, s.Out):F2} side {UMath.Dot(rel, s.Along):F2} v {me.Motor.Velocity.X:F1} {me.Motor.Velocity.Y:F1} {me.Motor.Velocity.Z:F1} knock {UMath.Magnitude(me.Motor.Knock):F1} grounded {me.Motor.Grounded} yaw {UMath.YawOf(me.Motor.Rotation):F0} wall {WallYaw(s):F0}"));
                }
                ladderRoute.Clear();
                nextThink = u;
                return false;
            }

            float wall = WallYaw(s);
            if ((seenOn >= 0 || turning) && ladderStage + 1 < ladderRoute.Count)
                Round(u, s, seen, me.Motor.Position, ref input);
            else if (seenOn >= 0 || ladderHeld)
            {
                // The last ladder: over the top by now, on towards the exit at walking speed, then let go.
                float toTop = (s.Top - seen.Y) / (body.ClimbSpeed * Dt);
                float walked = UMath.Max(0f, Reaction - toTop) * Dt * body.WalkSpeed * tuning.Speed;
                var off = new Vector3(me.Motor.Position.X - s.Foot.X, 0f, me.Motor.Position.Z - s.Foot.Z);
                float need = UMath.Dot(off, s.Out) + UMath.Dot(new Vector3(s.Foot.X - ladderExit.X, 0f, s.Foot.Z - ladderExit.Z), s.Out);
                Look(u, wall, walked > 0f ? -10f : 25f, settings.TurnRate);
                input.Move = walked < need - 0.1f ? KeysFor(ToWall(s, me.Motor.Position, SideGain, ClimbPush), yaw) : Vector2.Zero;
            }
            else
                Approach(u, me, s, ref input);
            input.Yaw = yaw;
            input.Pitch = pitch;
            return true;
        }

        // The floor a ladder's top steps onto, as the grid knows it.
        int ExitOf(int ladder) => nav.Grid.ExitOf(ladder);

        // Seen on a ladder with no climb under way (knocked onto it, or the way changed): up it to the best top it reaches.
        bool Adopt(int u, int ladder, Vector3 seen)
        {
            if (seen.Y >= nav.Ladders[ladder].Top - 0.3f)
                return false;
            int exit = nav.Grid.BestExit(ladder, variant);
            if (exit < 0 || !nav.Grid.LadderRoute(ladder, exit, ladderRoute))
                return false;
            ladderKind = LinkKind.Ladder;
            ladderTakeoff = seen;
            ladderExit = nav.Grid.FloorFeet(exit);
            ladderFrom = -1;
            ladderTo = exit;
            ladderStart = u;
            ladderStage = 0;
            ladderHeld = true;
            ladderJumpAt = ladderDoubleAt = cornerStart = -1;
            lined = ladderUp = false;
            float metres = UMath.Abs(ladderExit.Y - seen.Y) + (ladderRoute.Count - 1) * ClimbGrid.CornerLoss;
            ladderTicks = (int)((metres / body.ClimbSpeed + LadderSpare) / Dt);
            HopLog?.Invoke(FormattableString.Invariant($"{u} Bot {netId}: ladder adopted {ladder} by {string.Join(",", ladderRoute)} to {ladderExit.Y:F1}"));
            return true;
        }

        // Takes the first link of the way when it is a ladder close by: its ladders and where it ends.
        bool TakeLadder(int u, Vector3 seen, int climbingNow)
        {
            for (int c = 1; c + 1 < corners.Count; c++)
            {
                Corner k = corners[c];
                if (k.Link != LinkKind.Ladder && k.Link != LinkKind.LadderJump)
                {
                    if (Takeoff(k.Link))
                        break;
                    continue;
                }
                if (k.Ladder < 0 || Flat(seen, k.Position) > LadderNear || UMath.Abs(seen.Y - k.Position.Y) > 1f ||
                    !nav.Grid.LadderRoute(k.Ladder, corners[c + 1].Floor, ladderRoute))
                    break;
                // Already on a ladder: on from that one where it leads there too.
                if (climbingNow >= 0 && climbingNow != k.Ladder && nav.Grid.LadderRoute(climbingNow, corners[c + 1].Floor, rerouted))
                {
                    ladderRoute.Clear();
                    ladderRoute.AddRange(rerouted);
                }
                ladderKind = k.Link;
                ladderTakeoff = k.Position;
                ladderExit = corners[c + 1].Position;
                ladderFrom = k.Floor;
                ladderTo = corners[c + 1].Floor;
                ladderStart = u;
                ladderStage = 0;
                ladderHeld = false;
                ladderJumpAt = -1;
                ladderDoubleAt = -1;
                cornerStart = -1;
                lined = false;
                ladderUp = false;
                float metres = UMath.Abs(ladderExit.Y - k.Position.Y) + (ladderRoute.Count - 1) * ClimbGrid.CornerLoss;
                ladderTicks = (int)((metres / body.ClimbSpeed + LadderSpare) / Dt);
                HopLog?.Invoke(FormattableString.Invariant(
                    $"{u} Bot {netId}: ladder {(k.Link == LinkKind.LadderJump ? "jump" : "walk")} from {k.Position.X:F1} {k.Position.Y:F1} {k.Position.Z:F1} by {string.Join(",", ladderRoute)} to {ladderExit.X:F1} {ladderExit.Y:F1} {ladderExit.Z:F1}"));
                return true;
            }
            return false;
        }

        // Towards a ladder's wall, steering back to its middle (gain per metre aside). Near an edge the push
        // into the wall slides the body round the pillar's corner: it pushes less (down to least) and steers more.
        static Vector3 ToWall(in LadderStrip s, Vector3 at, float gain, float least)
        {
            float side = UMath.Dot(new Vector3(at.X - s.Foot.X, 0f, at.Z - s.Foot.Z), s.Along);
            float steer = UMath.Clamp(-side * gain, -0.9f, 0.9f);
            return UMath.Add(UMath.Mul(s.Out, -UMath.Max(least, 1f - UMath.Abs(steer) * 0.6f)), UMath.Mul(s.Along, steer));
        }

        // The yaw that faces a ladder's wall.
        static float WallYaw(in LadderStrip s) => UMath.Atan2(s.Out.X, s.Out.Z) * (180f / MathF.PI);

        /// <summary>To the ladder: walked into at its foot, or a run and a jump at it from the take-off floor,
        /// a double jump when one does not reach its foot, pushing towards the wall till it catches.</summary>
        void Approach(int u, in BodyState me, in LadderStrip s, ref MoveInput input)
        {
            Vector3 seen = Feet(me.Motor.Position);
            float side = UMath.Clamp(UMath.Dot(new Vector3(seen.X - s.Foot.X, 0f, seen.Z - s.Foot.Z), s.Along),
                                     -UMath.Max(0f, s.HalfWidth - 0.2f), UMath.Max(0f, s.HalfWidth - 0.2f));
            Vector3 at = UMath.Add(s.Foot, UMath.Add(UMath.Mul(s.Out, body.BodyRadius + 0.15f), UMath.Mul(s.Along, side)));
            bool jumping = ladderKind == LinkKind.LadderJump;
            JumpPilot.Body b = jumping && ladderJumpAt < 0 && me.Motor.Grounded ? Coast(u, me.Motor) : Predict(u, me.Motor);
            // A jump: first onto the take-off floor, then straight at the ladder.
            Vector3 aim = jumping && ladderJumpAt < 0 && Flat(new Vector3(b.X, b.Y, b.Z), ladderTakeoff) > 0.8f &&
                          UMath.Abs(b.Y - ladderTakeoff.Y) < 0.5f && !lined ? ladderTakeoff : at;
            lined |= aim.X == at.X && aim.Z == at.Z;
            var way = new Vector3(aim.X - b.X, 0f, aim.Z - b.Z);
            float distance = UMath.Magnitude(way);
            float moveYaw = distance > 1e-3f ? UMath.Atan2(-way.X, -way.Z) * (180f / MathF.PI) : WallYaw(s);
            // Flown over a short ladder onto its exit: stop there, the view shows the landing late.
            if (ladderJumpAt >= 0 && b.Y > s.Top - 0.3f && Flat(new Vector3(b.X, b.Y, b.Z), ladderExit) < 1.5f)
            {
                var back = new Vector3(ladderExit.X - b.X, 0f, ladderExit.Z - b.Z);
                float left = UMath.Magnitude(back);
                input.Move = left > 0.25f ? KeysFor(UMath.Mul(back, 1f / left), yaw) : Vector2.Zero;
                return;
            }
            // A jump from a floor only just reached (off the last ladder): wait till the view shows it standing.
            if (jumping && ladderJumpAt < 0 && !me.Motor.Grounded && Flat(new Vector3(b.X, b.Y, b.Z), ladderTakeoff) < 1.5f)
            {
                Look(u, WallYaw(s), 0f, settings.TurnRate);
                input.Move = Vector2.Zero;
                return;
            }
            // Near the ladder only towards its wall, a little to its middle: a key aside slides a climber off,
            // and the view shows the catch only Reaction ticks late.
            var rel = new Vector3(b.X - s.Foot.X, 0f, b.Z - s.Foot.Z);
            bool before = UMath.Dot(rel, s.Out) < 1.2f && UMath.Abs(UMath.Dot(rel, s.Along)) < s.HalfWidth + 0.4f;
            if ((!jumping || ladderJumpAt >= 0) && (distance <= LadderLineUp || before))
            {
                Look(u, WallYaw(s), 25f, settings.TurnRate);
                input.Move = KeysFor(ToWall(s, new Vector3(b.X, b.Y, b.Z), 1f, 0.6f), yaw);
            }
            else
            {
                LookAt(u, b, new Vector3(aim.X, b.Y + eyeAbove - 0.3f, aim.Z), moveYaw);
                walkKeys = JumpPilot.Keys(moveYaw - yaw, true, walkKeys);
                input.Move = walkKeys;
            }
            if (!jumping)
                return;
            if (ladderJumpAt < 0 && aim.X == at.X && aim.Z == at.Z && me.Motor.Grounded && b.Grounded)
            {
                // Off at the edge of the own floor (looking as far ahead as two ticks run, small floors give
                // little run-up), or close under the ladder.
                float reach = 0.15f + UMath.Sqrt(b.VX * b.VX + b.VZ * b.VZ) * Dt * 2f;
                float ahead = nav.GroundBelow(new Vector3(b.X + way.X / UMath.Max(distance, 1e-3f) * reach, b.Y + 0.3f,
                                                          b.Z + way.Z / UMath.Max(distance, 1e-3f) * reach));
                if (ahead < b.Y - 0.5f || distance <= 0.9f)
                {
                    ladderJumpAt = u;
                    lastJump = u;
                    jumpHeldUntil = u + 10;
                    input.JumpPresses = 1;
                    // The foot over a single jump's reach (the mode's: Mighty jumps 1.5 times as high): the double jump.
                    if (s.Foot.Y - 0.9f + 0.2f - ladderTakeoff.Y > settings.JumpUp * tuning.Jump - 0.05f)
                        ladderDoubleAt = u + 9;
                }
            }
            if (u == ladderDoubleAt)
            {
                input.JumpPresses = 1;
                jumpHeldUntil = u + 10;
            }
            input.JumpHeld = u < jumpHeldUntil;
        }

        /// <summary>Round a corner to the next ladder of the route: climb to the height to change at,
        /// then out along this ladder past its edge, then in round the corner pushing at the next wall
        /// (LadderProbe "corners": 12-16 ticks out from the middle, then 0.7 towards the wall catches within 10 ticks).</summary>
        void Round(int u, in LadderStrip a, Vector3 seen, Vector3 seenAt, ref MoveInput input)
        {
            int ai = ladderRoute[ladderStage], bi = ladderRoute[ladderStage + 1];
            nav.Grid.CornerOf(ai, bi, out float side, out float height);
            LadderStrip next = nav.Ladders[bi];
            if (cornerStart < 0)
            {
                // Where the body is now, having climbed on since the view if it was told to.
                float now = seen.Y + (ladderUp ? body.ClimbSpeed * Reaction * Dt : 0f);
                ladderUp = now < height - 0.3f;
                Look(u, WallYaw(a), 25f, settings.TurnRate);
                input.Move = ladderUp ? KeysFor(ToWall(a, seenAt, SideGain, ClimbPush), yaw) : now > height + 0.6f ? KeysFor(a.Out, yaw) : Vector2.Zero;
                if (!ladderUp && now <= height + 0.6f)
                {
                    // Out till the body's middle is 0.72 m aside, past the strip's edge (0.6): from the middle 14 ticks.
                    float aside = UMath.Dot(new Vector3(seenAt.X - a.Foot.X, 0f, seenAt.Z - a.Foot.Z), a.Along) * side;
                    cornerStart = u;
                    cornerOut = Math.Clamp((int)MathF.Ceiling((0.72f - aside) / (body.ClimbSideSpeed * Dt)), 10, 16);
                }
                return;
            }
            int k = u - cornerStart;
            if (k < cornerOut)
            {
                Look(u, WallYaw(a), 15f, settings.TurnRate * 2f);
                input.Move = KeysFor(UMath.Mul(a.Along, side), yaw);
                return;
            }
            Vector3 wish = UMath.Add(UMath.Mul(next.Out, -0.7f), UMath.Mul(a.Out, -0.714f));
            Look(u, WallYaw(next), 15f, settings.TurnRate * 2f);
            input.Move = KeysFor(wish, yaw);
        }

        // Keys that move along a direction on the ground with the view at a yaw.
        static Vector2 KeysFor(Vector3 wish, float yawDegrees)
        {
            float r = yawDegrees * (MathF.PI / 180f);
            float sin = UMath.Sin(r), cos = UMath.Cos(r);
            return new Vector2(wish.X * cos - wish.Z * sin, -wish.X * sin - wish.Z * cos);
        }

        /// <summary>The maneuver of this tick as keys: where to go, where to look, what to press.</summary>
        MoveInput Steer(int u, WorldSnapshot view, in BodyState me, Vector3 at, Vector3 feet, Maneuver m,
                        bool slotStart, bool airborne)
        {
            var input = new MoveInput();

            // The next corner more than a step away; a link starts at its corner.
            Vector3 toward = goal;
            LinkKind link = LinkKind.None;
            float linkDistance = float.MaxValue;
            for (int c = 1; c < corners.Count; c++)
            {
                if (corners[c - 1].Link != LinkKind.None && Flat(feet, corners[c - 1].Position) < 1f)
                {
                    link = corners[c - 1].Link;
                    linkDistance = Flat(feet, corners[c - 1].Position);
                }
                if (Flat(feet, corners[c].Position) > 0.4f || c == corners.Count - 1)
                {
                    toward = corners[c].Position;
                    if (link == LinkKind.None && corners[c].Link != LinkKind.None)
                    {
                        link = corners[c].Link;
                        linkDistance = Flat(feet, corners[c].Position);
                    }
                    break;
                }
            }

            Vector3 way = new Vector3(toward.X - feet.X, 0f, toward.Z - feet.Z);
            float distance = UMath.Magnitude(way);
            // Holding, a bot that stands on its spot stays until it has drifted a metre (it stepped back and forth).
            bool settle = intent == BotIntent.Hold && settledAt == goal && !TightHold(at);
            bool arrived = distance < (settle ? SettleSlack : 0.4f) && Flat(feet, goal) < (settle ? SettleSlack : 0.6f);
            settledAt = arrived && intent == BotIntent.Hold ? goal : new Vector3(float.NaN);
            float moveYaw = distance > 1e-3f ? UMath.Atan2(-way.X, -way.Z) * (180f / MathF.PI) : yaw;

            // Facing: the target when it is close (with the blaster its lead), missed by the hand's own drift;
            // else the way, the eyes a little down on it.
            int ti = target != 0 ? IndexOf(view, target)
                   : intent == BotIntent.Hold && match != null && view.Match.Mode != MatchMode.Free ? Guarded(view, at) : -1;
            float faceYaw = moveYaw;
            float wantPitch = WalkPitch;
            float targetDistance = float.MaxValue;
            bool aiming = false;
            float bearYaw = 0f, bearPitch = 0f, reach3 = float.MaxValue;
            if (ti >= 0)
            {
                BodyState t = view.StateAt(ti);
                Vector3 centre = Ahead(t.Motor.BodyCenter, t.Motor.Velocity, Reaction * Dt);
                Vector3 eye = Ahead(me.Motor.EyePosition, me.Motor.Velocity, Reaction * Dt);
                Vector3 d = UMath.Sub(centre, eye);
                if (UMath.SqrMagnitude(d) < 64f)
                {
                    eye = EyeNow(u, me);
                    d = UMath.Sub(centre, eye);
                }
                targetDistance = UMath.Sqrt(d.X * d.X + d.Z * d.Z);
                reach3 = UMath.Magnitude(d);
                if (targetDistance < 6f || intent == BotIntent.Attack && (arrived || holdBlaster))
                {
                    Vector3 aim = holdBlaster ? Lead(eye, centre, t.Motor.Velocity) : d;
                    float miss = (holdBlaster ? settings.BlasterAimError : settings.AimError) * persona.Accuracy;
                    bearYaw = UMath.Atan2(-aim.X, -aim.Z) * (180f / MathF.PI);
                    bearPitch = UMath.Atan2(aim.Y, UMath.Sqrt(aim.X * aim.X + aim.Z * aim.Z)) * (180f / MathF.PI);
                    faceYaw = bearYaw + missYaw * miss;
                    wantPitch = bearPitch + missPitch * miss;
                    aiming = true;
                }
            }
            else if (intent == BotIntent.Hold && watchId != 0 && IndexOf(view, watchId) is var wi and >= 0)
            {
                // Holding: the view on the one coming up, where it will climb over the edge.
                Vector3 eye = me.Motor.EyePosition, to = UMath.Sub(EdgeToward(eye, view.StateAt(wi).Motor.BodyCenter), eye);
                faceYaw = UMath.Atan2(-to.X, -to.Z) * (180f / MathF.PI);
                wantPitch = UMath.Clamp(UMath.Atan2(to.Y, UMath.Sqrt(to.X * to.X + to.Z * to.Z)) * (180f / MathF.PI), -30f, 10f);
            }
            else if (intent == BotIntent.Hold && match != null && arrived)
            {
                faceYaw = Scan(u, at);
                wantPitch = -12f;
            }
            else if (arrived && intent == BotIntent.Idle)
                faceYaw = yaw;

            // Knocked about, a player keeps the view and works the keys against the flight; the view only
            // follows the way slowly (it spun round the spot with the sliding body).
            float turnRate = intent == BotIntent.Recover && !aiming ? RecoverTurn : settings.TurnRate;
            Look(u, faceYaw, wantPitch, turnRate, aiming ? 0.25f : 1f);
            input.Yaw = yaw;
            input.Pitch = pitch;

            // Where to go, in the frame of the facing: x right, y forward.
            Vector2 local = Vector2.Zero;
            if (!arrived)
            {
                float rel = (moveYaw - yaw) * (MathF.PI / 180f);
                local = new Vector2(-UMath.Sin(rel), UMath.Cos(rel));
            }

            switch (m)
            {
                case Maneuver.Feint:
                    local = Vector2.Zero;
                    break;
                case Maneuver.StrafeLeft:
                case Maneuver.StrafeRight:
                    float side = intent == BotIntent.Attack ? DuelSide(u) : m == Maneuver.StrafeLeft ? -1f : 1f;
                    local = UMath.ClampMagnitude(new Vector2(local.X + side, local.Y * 0.6f), 1f);
                    break;
                case Maneuver.Sprint:
                    input.Sprint = true;
                    break;
                case Maneuver.Slide:
                    // Tapped once the run is fast enough; in the air the held
                    // key does it, a sprint lands into a slide. Never a long
                    // crouch: a slide that did not start would only crawl.
                    input.Sprint = true;
                    if (slotStart)
                    {
                        slideTap = -1;
                        landSlide = airborne;
                    }
                    float run = UMath.Magnitude(new Vector3(me.Motor.Velocity.X, 0f, me.Motor.Velocity.Z));
                    if (airborne)
                        input.Crouch = true;
                    else if (slideTap < 0 && run > body.WalkSpeed * tuning.Speed + 0.3f)
                    {
                        input.CrouchPressed = input.Crouch = true;
                        slideTap = u;
                    }
                    input.Crouch |= slideTap >= 0 && u - slideTap < 3;
                    break;
                case Maneuver.Crouch:
                    input.Crouch = true;
                    break;
                case Maneuver.Jump:
                    input.Sprint = true;
                    if (slotStart && !airborne)
                        Jump(u, ref input, me.Motor.Sliding);
                    break;
                case Maneuver.DoubleJump:
                    if (doubleJumpAt < u && u - lastJump < 20)
                        doubleJumpAt = Math.Max(u, lastJump + 13);
                    break;
                case Maneuver.Strike:
                    break;
            }

            // Ready to swing and close: run at the target as a player does, the own speed goes into the knock.
            if (aiming && intent == BotIntent.Attack && fightPhase != FightPhase.Disengage && !holdBlaster && targetDistance < ChargeRange &&
                u + ChargeLead >= lastStrike + fists.CooldownTicks && CaneReady(u))
            {
                float rel = (bearYaw - yaw) * (MathF.PI / 180f);
                local = new Vector2(-UMath.Sin(rel), UMath.Cos(rel));
                input.Sprint = true;
                arrived = false;
            }

            // Fleeing with the catcher at its heels: up and away with a double jump, out of the swing's reach.
            if (intent == BotIntent.Flee && targetDistance < EscapeReach && !airborne && u - lastJump >= EscapeEvery)
            {
                Jump(u, ref input, me.Motor.Sliding);
                doubleJumpAt = u + 13;
            }

            // The path comes first: a ledge to jump onto is jumped whatever the plan says.
            if ((link == LinkKind.Jump || link == LinkKind.DoubleJump) && linkDistance < 0.9f && !airborne)
            {
                Jump(u, ref input, me.Motor.Sliding);
                if (link == LinkKind.DoubleJump)
                    doubleJumpAt = u + 13;
            }

            // Stuck against something the mesh does not know: hop.
            float speed = UMath.Magnitude(new Vector3(me.Motor.Velocity.X, 0f, me.Motor.Velocity.Z));
            stuckTicks = !arrived && UMath.SqrMagnitude(local) > 0.25f && speed < 0.5f ? stuckTicks + 1 : 0;
            if (stuckTicks > 30 && !airborne)
            {
                Jump(u, ref input, me.Motor.Sliding);
                stuckTicks = 0;
            }

            // A slide planned in the air waits for the landing with the key
            // held, unless a double jump is still due: crouched, it would not fire.
            if (landSlide && airborne && doubleJumpAt < u)
            {
                input.Crouch = true;
                input.Sprint = true;
            }
            else if (!airborne)
                landSlide = false;

            if (u == doubleJumpAt)
                input.JumpPresses = 2;
            if (u < jumpHeldUntil)
                input.JumpHeld = true;

            // A swing only on a strike slot, with the target in reach, while the
            // round runs (a plan from before the lobby may still hold one); a dash first.
            bool live = match == null || view.Match.Phase == MatchPhase.Running;
            bool slam = live && ti >= 0 && intent == BotIntent.Attack && Slam(u, view, me, ti, airborne, ref input);
            // Any slot: in reach, ready and on target a player swings, whatever the feet are doing.
            if (!slam && intent is BotIntent.Attack or BotIntent.Hold && live && ti >= 0 && reach3 < fists.Range - 0.2f &&
                u >= lastStrike + fists.CooldownTicks && CaneReady(u) && aiming && OnTarget(bearYaw, bearPitch, targetDistance))
            {
                SwingEye = EyeNow(u, me);
                SwingCentre = Ahead(view.StateAt(ti).Motor.BodyCenter, view.StateAt(ti).Motor.Velocity, Reaction * Dt);
                SwingFrom = 1;
                input.AttackPresses = 1;
                lastStrike = u;
            }
            else if (holdBlaster && live && ti >= 0)
                Shoot(u, view, me, ti, ref input);

            // Keys, not a stick: each axis pressed or not, as on WASD.
            input.Move = HeldKeys(u, new Vector2(Key(local.X), Key(local.Y)));
            return input;
        }

        // How close a target must be for the jump into a dash, and round the spot below for the dash.
        const float SlamJumpReach = 2.5f, SlamReach = 3f;

        /// <summary>The dash onto the target: a jump and a double jump when it is close, the
        /// crouch press once high enough over the ground with the target round the spot below.
        /// True in the tick it presses. The height carries the fall on: the view is old.</summary>
        bool Slam(int u, WorldSnapshot view, in BodyState me, int ti, bool airborne, ref MoveInput input)
        {
            if (u < lastDash + Reaction || me.Dash.Charges <= 0 || me.Motor.SlamSpeed > 0f)
                return false;
            BodyState t = view.StateAt(ti);
            float a = Reaction * Dt;
            Vector3 there = Ahead(t.Motor.Position, t.Motor.Velocity, a);
            Vector3 at = Ahead(me.Motor.Position, me.Motor.Velocity, a);
            if (!airborne)
            {
                if (Flat(at, there) <= SlamJumpReach && u - lastJump >= 20)
                {
                    Jump(u, ref input, me.Motor.Sliding);
                    doubleJumpAt = u + 13;
                }
                return false;
            }

            float feetY = me.Motor.Position.Y - body.StandHeight * 0.5f + me.Motor.Velocity.Y * a + 0.5f * body.Gravity * a * a;
            float ground = nav.GroundBelow(new Vector3(at.X, feetY, at.Z));
            if (ground <= float.MinValue * 0.5f || feetY - ground < dash.MinHeight + 0.1f || Flat(at, there) > SlamReach)
                return false;
            input.CrouchPressed = true;
            lastDash = u;
            return true;
        }

        // The cane in hand and drawn: a swing with the blaster up would fire it.
        bool CaneReady(int u) => !holdBlaster && u >= switchedAt + gun.DrawTicks;

        /// <summary>The own shots as seen, less those fired since: the view is Reaction
        /// ticks old. A press while drawing or cooling counts too, so never too many.</summary>
        int ShotsLeft(int u, in BodyState me)
        {
            int left = me.Blaster.Shots;
            for (int k = u - Reaction + 1; k < u; k++)
                if (k >= 0 && pastTick[k % past.Length] == k && past[k % past.Length].Blaster &&
                    past[k % past.Length].AttackPresses > 0)
                    left--;
            return left;
        }

        /// <summary>The blaster up while attacking with shots left, the cane once the target
        /// is near (Luca); between the two a margin, so it does not switch back and forth.</summary>
        void Arm(int u, WorldSnapshot view, Vector3 at, MatchPhase phase)
        {
            bool want = false;
            int ti = intent == BotIntent.Attack && phase == MatchPhase.Running && shotsLeft > 0 ? IndexOf(view, target) : -1;
            if (ti >= 0)
            {
                Vector3 there = Ahead(view.StateAt(ti).Motor.Position, view.StateAt(ti).Motor.Velocity, Reaction * Dt);
                want = Flat(at, there) > fists.Range + (holdBlaster ? 1.5f : 3f);
            }
            if (want != holdBlaster)
            {
                holdBlaster = want;
                switchedAt = u;
            }
        }

        /// <summary>A spore at the target once drawn, cooled down and with a shot left, in
        /// range and in sight, and the view nearly there; it leads the target, misses by up
        /// to BlasterAimError.</summary>
        void Shoot(int u, WorldSnapshot view, in BodyState me, int ti, ref MoveInput input)
        {
            if (u < switchedAt + gun.DrawTicks || u < lastShot + gun.CooldownTicks || shotsLeft <= 0)
                return;
            BodyState t = view.StateAt(ti);
            Vector3 eye = Ahead(me.Motor.EyePosition, me.Motor.Velocity, Reaction * Dt);
            Vector3 centre = Ahead(t.Motor.BodyCenter, t.Motor.Velocity, Reaction * Dt);
            Vector3 aim = Lead(eye, centre, t.Motor.Velocity);
            if (UMath.Magnitude(aim) > settings.BlasterRange * persona.Blaster || !nav.InSight(eye, centre))
                return;

            // Fired once the hand is on the lead and its drift (Steer aims there): the drift is the miss.
            float flat = UMath.Sqrt(aim.X * aim.X + aim.Z * aim.Z);
            float wantYaw = UMath.Atan2(-aim.X, -aim.Z) * (180f / MathF.PI) + missYaw * settings.BlasterAimError * persona.Accuracy;
            float wantPitch = UMath.Atan2(aim.Y, flat) * (180f / MathF.PI) + missPitch * settings.BlasterAimError * persona.Accuracy;
            if (UMath.Abs(MathF.IEEERemainder(wantYaw - yaw, 360f)) > ShotCone || UMath.Abs(wantPitch - pitch) > ShotCone)
                return;
            input.AttackPresses = 1;
            lastShot = u;
        }

        /// <summary>Where a spore from the eye meets a target running flat at v, raised by
        /// the spore's fall on the way (semi-implicit, a tick more than the parabola).</summary>
        Vector3 Lead(Vector3 eye, Vector3 centre, Vector3 v)
        {
            Vector3 d = UMath.Sub(centre, eye);
            for (int k = 0; k < 3; k++)
            {
                float t = UMath.Magnitude(d) / gun.Speed;
                d = new Vector3(centre.X + v.X * t - eye.X, centre.Y - eye.Y + 0.5f * gun.Gravity * t * (t + Dt),
                                centre.Z + v.Z * t - eye.Z);
            }
            return d;
        }

        static float Key(float axis) => axis > 0.38f ? 1f : axis < -0.38f ? -1f : 0f;

        // Out of a slide the first press only ends it; the second jumps.
        void Jump(int u, ref MoveInput input, bool sliding)
        {
            if (u - lastJump < 20)
                return;
            input.JumpPresses = (byte)(sliding ? 2 : 1);
            input.JumpHeld = true;
            jumpHeldUntil = u + 8;
            lastJump = u;
        }
    }
}
