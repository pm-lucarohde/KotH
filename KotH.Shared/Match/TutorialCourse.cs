using System;
using System.Collections.Generic;
using KotH.Shared.Combat;
using KotH.Shared.Hosting;
using KotH.Shared.Mathematics;
using KotH.Shared.Simulation;
using Stride.Core.Mathematics;
using Stride.Engine;

namespace KotH.Shared.Match
{
    /// <summary>The tutorial's course (map Tutorial), ticked by the simulation after the round: the station reached,
    /// back to its checkpoint after a fall, gates opened by their tasks, shots and dashes refilled, dummies put back,
    /// the parkour's countdown and its zone (the map's CaptureZone, taken alone, no HillMatch). Places from the map's
    /// markers by name; one player, offline, nothing in a snapshot; gates change in SyncGates, on the game thread.</summary>
    public sealed class TutorialCourse
    {
        /// <summary>Walk, view, jump, spore jump, crouch, slide, cane, blaster, dash, parkour.</summary>
        public const int Stations = 10;
        public const int ViewStation = 1, CaneStation = 6, BlasterStation = 7, DashStation = 8, ParkourStation = 9;

        /// <summary>The parkour's time, in ticks (30 s, Luca), the zone's capture included.</summary>
        public const int ParkourTicks = 30 * 40;

        /// <summary>Below this the body goes back to its checkpoint.</summary>
        public const float FallBelow = -6f;

        /// <summary>What the dummies start with: a cane swing sends them far.</summary>
        public const float DummyPercent = 60f;

        // A dummy resting farther from its place goes back, once the player is this far from it.
        const float StrayDistance = 4f, ClearDistance = 3f;

        // Shots and dashes come back this often in the stations that need them.
        const int RefillTicks = 16;

        readonly WorldBuilder builder;
        readonly Vector3[] checkpoints = new Vector3[Stations];
        readonly Entity[] gates = new Entity[Stations];
        readonly bool[] open = new bool[Stations];
        readonly List<DamagePercent>[] targets = new List<DamagePercent>[Stations];
        readonly List<(int Station, Vector3 At, Quaternion Facing, SimulationBody Body)> dummies =
            new List<(int, Vector3, Quaternion, SimulationBody)>();
        readonly float parkourZ;
        readonly BoundingBox zone;
        readonly int captureTicks;
        SimulationBody player;
        int dashHitsAtEntry, dashHitsSeen, retries;
        bool retryWanted, viewSwitched;
        // Per dummy: one after the parkour's gate (before the zone), and whether a dash has hit it this run.
        bool[] beforeZone = Array.Empty<bool>(), dashed = Array.Empty<bool>();

        /// <summary>The furthest station reached (the one being learned).</summary>
        public int Station { get; private set; }

        /// <summary>Whether station i's gate is open (stations without a gate: always).</summary>
        public bool IsOpen(int station) => gates[station] == null || open[station];

        public bool HasGate(int station) => gates[station] != null;

        /// <summary>The gates' colliders as IsOpen says: on the game thread between the frame's ticks (the
        /// client's Update after SimulationJob.Join, the probe after each tick), never inside a tick.</summary>
        public void SyncGates()
        {
            for (int i = 0; i < Stations; i++)
                if (gates[i] != null)
                    builder.SetActive(gates[i], !open[i]);
        }

        /// <summary>Station i's targets, for their looks and the count.</summary>
        public IReadOnlyList<DamagePercent> Targets(int station) => targets[station];

        public int TargetsHit(int station)
        {
            int hit = 0;
            foreach (DamagePercent t in targets[station])
                if (t.LastHitTick >= 0)
                    hit++;
            return hit;
        }

        /// <summary>The parkour's countdown runs; ticks left of it.</summary>
        public bool Running { get; private set; }
        public int TicksLeft { get; private set; } = ParkourTicks;

        /// <summary>Ticks the player has stood in the zone alone (it is taken at CaptureTicks); a dummy in it
        /// (ZoneContested, also with the player outside): the count stops; leaving it starts the count over.</summary>
        public int ZoneTicks { get; private set; }
        public int CaptureTicks => captureTicks;
        public bool InZone { get; private set; }
        public bool ZoneContested { get; private set; }

        /// <summary>The zone counts only once a dash has hit every dummy before it (Luca): not yet.</summary>
        public bool ZoneLocked { get; private set; }

        /// <summary>The parkour was finished, in so many ticks (until a retry).</summary>
        public bool Finished { get; private set; }
        public int FinishTicks { get; private set; }

        /// <summary>Ticks of the last checkpoint reached, gate opened, target hit and parkour failed: the looks
        /// play a sound when one changes.</summary>
        public int CheckpointTick { get; private set; } = -1;
        public int GateTick { get; private set; } = -1;
        public int TargetTick { get; private set; } = -1;
        public int FailTick { get; private set; } = -1;

        public TutorialCourse(WorldBuilder builder)
        {
            this.builder = builder;
            for (int i = 0; i < Stations; i++)
            {
                checkpoints[i] = builder.Find("Checkpoint" + i)?.Transform.Position ?? Vector3.Zero;
                gates[i] = builder.Find("Gate" + i);
                targets[i] = new List<DamagePercent>();
                for (int k = 0; builder.Find($"Target{i}_{k}") is { } target; k++)
                {
                    targets[i].Add(target.Get<DamagePercent>());
                    target.Get<DamagePercent>().OnlyFrom = HitKind.Spore;
                }
            }
            parkourZ = builder.Find("ParkourStart")?.Transform.Position.Z ?? float.NegativeInfinity;
            // An unturned box, as the generator writes it.
            if (builder.Zone is { } capture)
            {
                Vector3 half = UMath.Mul(capture.Size, 0.5f), at = capture.Entity.Transform.Position;
                zone = new BoundingBox(UMath.Sub(at, half), UMath.Add(at, half));
                captureTicks = (int)(capture.WarmupSeconds * 40f);
            }
        }

        /// <summary>The dummies at their markers (Dummy{station}_{n}), charged to DummyPercent; each takes only its
        /// station's technique (Luca): the dash's and the zone's a dash, the others the cane.</summary>
        public void SpawnDummies()
        {
            for (int i = 0; i < Stations; i++)
                for (int k = 0; builder.Find($"Dummy{i}_{k}") is { } marker; k++)
                {
                    Entity body = builder.SpawnBody(WorldBuilder.DummyBodyUrl, marker.Transform.Position, marker.Transform.Rotation);
                    body.Name = $"Dummy {i}.{k}";
                    body.Get<DamagePercent>().Restore(DummyPercent);
                    dummies.Add((i, marker.Transform.Position, marker.Transform.Rotation, body.Get<SimulationBody>()));
                }
            beforeZone = new bool[dummies.Count];
            dashed = new bool[dummies.Count];
            Entity last = gates[ParkourStation];
            for (int i = 0; i < dummies.Count; i++)
            {
                beforeZone[i] = dummies[i].Station == ParkourStation && last != null && dummies[i].At.Z < last.Transform.Position.Z;
                dummies[i].Body.Entity.Get<DamagePercent>().OnlyFrom =
                    dummies[i].Station == DashStation || beforeZone[i] ? HitKind.Dash : HitKind.Melee;
            }
        }

        /// <summary>The player switched to the third-person view (the client's camera): opens the view's gate.
        /// On the game thread between ticks, like SyncGates.</summary>
        public void ViewSwitched() => viewSwitched = true;

        /// <summary>The parkour again from its start (the result card's button); done in the next tick.</summary>
        public void Retry() => retryWanted = true;

        /// <summary>Retries so far, for the looks.</summary>
        public int Retries => retries;

        public void Tick(IReadOnlyList<SimulationBody> bodies, int tick)
        {
            for (int i = 0; i < bodies.Count; i++)
            {
                if (!bodies[i].HasSpawn)
                    bodies[i].MarkSpawn();
                if (player == null && bodies[i] is not Dummy.TrainingDummy)
                    player = bodies[i];
            }
            if (player == null)
                return;

            // Fallen dummies back to their places, and those come to rest away from them (a dash throws
            // them onto the next station's path), charged as before, a hit still counted; not onto the
            // player standing there, unless one has fallen far. The zone's stay out once dashed, till a retry.
            Vector3 at = player.Motor.Position;
            for (int i = 0; i < dummies.Count; i++)
            {
                var d = dummies[i];
                if (dashed[i] && (Running || Finished))
                    continue;
                Vector3 p = d.Body.Motor.Position;
                bool away = Flat(p, d.At) > StrayDistance * StrayDistance && d.Body.Motor.IsGrounded;
                bool clear = Flat(at, d.At) > ClearDistance * ClearDistance || p.Y < FallBelow * 16f;
                if ((p.Y < FallBelow || away) && clear)
                    Reset(d.Body, d.At, d.Facing, keepHit: true);
            }

            if (retryWanted || at.Y < FallBelow)
            {
                retryWanted = false;
                Back(tick);
                return;
            }

            int here = 0;
            for (int i = Stations - 1; i > 0; i--)
                if (at.Z <= checkpoints[i].Z + 0.5f)
                {
                    here = i;
                    break;
                }
            if (here > Station)
            {
                Station = here;
                CheckpointTick = tick;
                if (here == DashStation)
                    dashHitsAtEntry = player.Entity.Get<Combat.Dash>()?.HitCount ?? 0;
            }

            Open(tick);
            Refill(tick);
            Time(at, tick);
        }

        // Station tasks: the third-person view tried, the cane's dummy hit, every target hit, a dash that hit.
        void Open(int tick)
        {
            if (viewSwitched)
                Unlock(ViewStation, tick);
            foreach (var d in dummies)
                if (d.Station == CaneStation && d.Body.Entity.Get<DamagePercent>().LastHitTick >= 0)
                    Unlock(CaneStation, tick);
            for (int i = 0; i < Stations; i++)
            {
                int before = targetsSeen[i];
                targetsSeen[i] = TargetsHit(i);
                if (targetsSeen[i] > before)
                    TargetTick = tick;
                if (targets[i].Count > 0 && targetsSeen[i] == targets[i].Count)
                    Unlock(i, tick);
            }
            if (Station >= DashStation && (player.Entity.Get<Combat.Dash>()?.HitCount ?? 0) > dashHitsAtEntry)
                Unlock(DashStation, tick);
        }

        readonly int[] targetsSeen = new int[Stations];

        void Unlock(int station, int tick)
        {
            if (gates[station] == null || open[station])
                return;
            open[station] = true;
            GateTick = tick;
        }

        // Shots in the blaster's station and the parkour, a dash in the dash's and the parkour, on the ground.
        void Refill(int tick)
        {
            if (tick % RefillTicks != 0)
                return;
            if (Station == BlasterStation || Station == ParkourStation)
                player.Entity.Get<Combat.Blaster>()?.Refund();
            if ((Station == DashStation || Station == ParkourStation) && player.Motor.IsGrounded)
                player.Entity.Get<Combat.Dash>()?.Refund();
        }

        /// <summary>Test aid (KOTH_SHOT_TUTORIAL=finish): the dummies before the zone count as dashed away.</summary>
        public void DashedForShot() => Array.Fill(dashed, true);

        // The countdown from the arch on; the zone taken stops it, the end of the time starts the parkour over.
        void Time(Vector3 at, int tick)
        {
            if (Station == ParkourStation && !Running && !Finished && at.Z < parkourZ)
            {
                Running = true;
                TicksLeft = ParkourTicks;
            }
            if (!Running)
                return;
            TicksLeft--;
            // A dash that hit this tick: the dummies before the zone hit now.
            int hits = player.Entity.Get<Combat.Dash>()?.HitCount ?? 0;
            ZoneLocked = false;
            for (int i = 0; i < dummies.Count; i++)
            {
                dashed[i] |= beforeZone[i] && hits > dashHitsSeen && dummies[i].Body.Entity.Get<DamagePercent>().LastHitTick == tick;
                ZoneLocked |= beforeZone[i] && !dashed[i];
            }
            dashHitsSeen = hits;
            InZone = Inside(zone, at);
            // The zone's dummies stand in it (Luca): it counts only once they are dashed out.
            ZoneContested = false;
            foreach (var d in dummies)
                ZoneContested |= Inside(zone, d.Body.Motor.Position);
            ZoneTicks = InZone && !ZoneContested && !ZoneLocked ? ZoneTicks + 1 : InZone ? ZoneTicks : 0;
            if (ZoneTicks >= captureTicks)
            {
                Running = false;
                Finished = true;
                FinishTicks = ParkourTicks - TicksLeft;
                GateTick = tick;
            }
            else if (TicksLeft <= 0)
                Back(tick);
        }

        // After a fall, out of time or on Retry: to the checkpoint; in the parkour the whole parkour anew.
        void Back(int tick)
        {
            if (Station == ParkourStation)
            {
                if (Running || Finished)
                    retries++;
                Running = Finished = InZone = ZoneContested = ZoneLocked = false;
                Array.Clear(dashed);
                TicksLeft = ParkourTicks;
                ZoneTicks = 0;
                FailTick = tick;
                foreach (DamagePercent t in targets[ParkourStation])
                    t.LastHitTick = -1;
                targetsSeen[ParkourStation] = 0;
                open[ParkourStation] = false;
                foreach (var d in dummies)
                    if (d.Station == ParkourStation)
                        Reset(d.Body, d.At, d.Facing, keepHit: false);
            }
            // Facing on along the course (-Z is yaw 0).
            player.PlaceAt(checkpoints[Station], 0f);
        }

        static float Flat(Vector3 a, Vector3 b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);

        static bool Inside(in BoundingBox box, Vector3 p)
            => p.X >= box.Minimum.X && p.X <= box.Maximum.X && p.Y >= box.Minimum.Y && p.Y <= box.Maximum.Y
               && p.Z >= box.Minimum.Z && p.Z <= box.Maximum.Z;

        void Reset(SimulationBody body, Vector3 at, Quaternion facing, bool keepHit)
        {
            DamagePercent damage = body.Entity.Get<DamagePercent>();
            int hit = damage.LastHitTick;
            body.PlaceAt(at, UMath.YawOf(facing));
            damage.Restore(DummyPercent);
            damage.LastHitTick = keepHit ? hit : -1;
        }
    }
}
