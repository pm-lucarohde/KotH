using System;
using KotH.Probes.Harness;
using KotH.Shared.Combat;
using KotH.Shared.Hosting;
using KotH.Shared.Match;
using KotH.Shared.Mathematics;
using KotH.Shared.Player;
using KotH.Shared.Simulation;
using Stride.Core.Mathematics;
using Stride.Engine;

namespace KotH.Probes.Probes
{
    /// <summary>The tutorial's course (map Tutorial, TutorialCourse): every station passes with its technique
    /// and not without it, falls go back to the checkpoint, the gates open on their tasks, and the parkour
    /// runs inside its 30 s to the zone and starts over on a fall. Scripted inputs through the whole simulation.</summary>
    public sealed class TutorialProbe : Probe
    {
        protected override string Tag => "tutorial";

        const float Forward = 0f;   // yaw 0 looks along -Z, the course's way

        HeadlessWorld world;
        TutorialCourse course;
        ScriptedBody input;
        PlayerMotor motor;
        SimulationBody body;
        Dash dash;
        Blaster blaster;
        int failures;
        float peak;

        public override int Run(HeadlessWorld world, int maxTicks)
        {
            this.world = world;
            world.LoadArena(Maps.Tutorial);
            course = new TutorialCourse(world.Builder);
            world.Simulation.Course = course;
            Entity spawn = world.Find("PlayerSpawn");
            input = new ScriptedBody();
            Entity player = world.SpawnBody(HeadlessWorld.PlayerBodyUrl, spawn.Transform.Position, spawn.Transform.Rotation,
                                            input, new DamagePercent());
            course.SpawnDummies();
            body = input;
            motor = player.Get<PlayerMotor>();
            dash = player.Get<Dash>();
            blaster = player.Get<Blaster>();
            Idle(60);
            Log($"[tutorial] start at {motor.Position}, station {course.Station}");

            Techniques();
            View();
            Jump();
            SporeJump();
            Crouch();
            Slide();
            Fall();
            Cane();
            BlasterTargets();
            DashDown();
            Parkour();

            Log(failures == 0 ? "[tutorial] ALL CASES PASSED" : $"[tutorial] ERROR: {failures} cases failed");
            return failures == 0 ? 0 : 1;
        }

        void Check(string name, bool ok, string detail)
        {
            Log($"[tutorial] {(ok ? "OK  " : "FAIL")} {name}: {detail}");
            if (!ok)
                failures++;
        }

        // One tick of the simulation, then the gates as the client syncs them between frames.
        void Step(MoveInput move)
        {
            input.Input = move;
            world.Simulation.Tick();
            course.SyncGates();
        }

        void Idle(int ticks)
        {
            for (int t = 0; t < ticks; t++)
                Step(new MoveInput { Yaw = Forward });
        }

        // To a checkpoint (as the course itself puts a body back), settled.
        void At(int station)
        {
            Vector3 at = world.Find("Checkpoint" + station).Transform.Position;
            body.PlaceAt(at, Forward);
            Idle(20);
        }

        static MoveInput Walk(bool sprint = false, bool crouch = false)
            => new MoveInput { Yaw = Forward, Move = new Vector2(0f, 1f), Sprint = sprint, Crouch = crouch };

        // Walks on (as the move says) for at most ticks, until the body passes z; true if it did.
        bool WalkTo(float z, int ticks, MoveInput move)
        {
            for (int t = 0; t < ticks; t++)
            {
                if (motor.Position.Z <= z)
                    return true;
                Step(move);
            }
            return motor.Position.Z <= z;
        }

        // A jump from where the body stands, held, walking on; the spore jump is a double tap in the air.
        void JumpOn(bool spore, int ticks)
        {
            peak = float.MinValue;
            MoveInput w = Walk();
            w.JumpPresses = 1;
            w.JumpHeld = true;
            Step(w);
            for (int t = 1; t < ticks; t++)
            {
                MoveInput m = Walk();
                m.JumpHeld = true;
                if (spore && (t == 10 || t == 13))
                    m.JumpPresses = 1;
                Step(m);
                peak = MathF.Max(peak, motor.Position.Y);
            }
        }

        // Each dummy and target takes only its station's technique (Luca): the dash's and the zone's
        // dummies a dash, the cane's and the parkour bridge's the cane, the targets a spore.
        void Techniques()
        {
            var wrong = new System.Text.StringBuilder();
            foreach (SimulationBody b in world.Simulation.Bodies)
                if (b != body)
                {
                    bool zone = b.Entity.Name is "Dummy 9.1" or "Dummy 9.2";
                    HitKind want = b.Entity.Name.StartsWith("Dummy 8.", StringComparison.Ordinal) || zone ? HitKind.Dash : HitKind.Melee;
                    if (b.Entity.Get<DamagePercent>().OnlyFrom != want)
                        wrong.Append($" {b.Entity.Name}: {b.Entity.Get<DamagePercent>().OnlyFrom}");
                }
            for (int i = 0; i < TutorialCourse.Stations; i++)
                foreach (DamagePercent t in course.Targets(i))
                    if (t.OnlyFrom != HitKind.Spore)
                        wrong.Append($" {t.Entity.Name}: {t.OnlyFrom}");
            Check("each dummy and target takes only its technique", wrong.Length == 0, wrong.Length == 0 ? "all" : wrong.ToString());
        }

        // The view's gate: shut until the client reports the third-person view.
        void View()
        {
            At(1);
            Vector3 gate = world.Find("Gate1").Transform.Position;
            bool shut = WalkTo(gate.Z - 1f, 300, Walk());
            Check("view: the gate stops", !shut && !course.IsOpen(TutorialCourse.ViewStation), $"z {motor.Position.Z:F2}");
            course.ViewSwitched();
            Idle(2);
            bool through = WalkTo(gate.Z - 1f, 300, Walk());
            Check("view: the third-person view opens the gate", course.IsOpen(TutorialCourse.ViewStation) && through, $"z {motor.Position.Z:F2}");
        }

        void Jump()
        {
            At(2);
            Vector3 block = world.Find("JumpBlock").Transform.Position;
            bool walked = WalkTo(block.Z - 1f, 200, Walk());
            Check("jump block: walking stops", !walked, $"z {motor.Position.Z:F2} before the block at {block.Z}");
            JumpOn(false, 40);
            bool over = WalkTo(block.Z - 2f, 120, Walk());
            Check("jump block: a jump goes over", over, $"z {motor.Position.Z:F2}");
            Check("station 2 reached", course.Station >= 2, $"station {course.Station}");
        }

        void SporeJump()
        {
            At(3);
            Vector3 wall = world.Find("SporeWall").Transform.Position;
            WalkTo(wall.Z - 2f, 200, Walk());
            JumpOn(false, 40);
            bool once = WalkTo(wall.Z - 2f, 60, Walk());
            Check("spore wall: one jump stops", !once, $"z {motor.Position.Z:F2}, feet {motor.Position.Y - 0.9f:F2}");
            JumpOn(true, 50);
            Log($"[tutorial] spore wall: feet up to {peak - 0.9f:F2} m against {wall.Y * 2f:F1} m");
            bool twice = WalkTo(wall.Z - 2f, 120, Walk());
            Check("spore wall: a spore jump goes over", twice, $"z {motor.Position.Z:F2}");
        }

        void Crouch()
        {
            At(4);
            Vector3 slab = world.Find("CrouchSlab").Transform.Position;
            bool standing = WalkTo(slab.Z - 2.5f, 300, Walk());
            Check("crouch slab: standing stops", !standing, $"z {motor.Position.Z:F2}");
            bool crouched = WalkTo(slab.Z - 2.5f, 400, Walk(crouch: true));
            Check("crouch slab: crouched goes under", crouched, $"z {motor.Position.Z:F2}");
            Idle(20);
        }

        void Slide()
        {
            Vector3 roof = world.Find("SlideRoof").Transform.Position;
            Vector3 deck = world.Find("SlideDeck").Transform.Position;
            float roofFront = roof.Z + 2.5f, deckFront = deck.Z + 2.05f;

            At(5);
            bool standing = WalkTo(roofFront - 1f, 300, Walk(sprint: true));
            Check("slide: standing stops at the roof", !standing, $"z {motor.Position.Z:F2}");

            At(5);
            bool crawled = WalkTo(deckFront - 0.5f, 600, Walk(crouch: true));
            Check("slide: crouch walking stops at the gap", !crawled && motor.Position.Y > -1f,
                  $"z {motor.Position.Z:F2}, y {motor.Position.Y:F2}");
            MoveInput hop = Walk(crouch: true);
            hop.JumpPresses = 1;
            hop.JumpHeld = true;
            Step(hop);
            bool hopped = WalkTo(deckFront - 0.5f, 60, Walk(crouch: true)) && motor.Position.Y > -1.5f;
            Check("slide: a crouched hop does not cross", !hopped, $"z {motor.Position.Z:F2}, y {motor.Position.Y:F2}");

            At(5);
            WalkTo(roofFront + 1f, 300, Walk(sprint: true));
            MoveInput press = Walk(sprint: true, crouch: true);
            press.CrouchPressed = true;
            Step(press);
            float fastest = 0f;
            bool slid = false;
            for (int t = 0; t < 200 && !slid; t++)
            {
                Step(Walk(sprint: true, crouch: true));
                fastest = MathF.Max(fastest, MathF.Abs(motor.Velocity.Z));
                slid = motor.Position.Z <= deckFront - 1f && motor.IsGrounded;
            }
            Check("slide: a slide crosses the gap", slid && motor.Position.Y > -1.5f,
                  $"z {motor.Position.Z:F2}, y {motor.Position.Y:F2}, up to {fastest:F2} m/s");
            Idle(20);
        }

        void Fall()
        {
            At(5);
            int before = course.Station;
            var aside = new MoveInput { Yaw = Forward, Move = new Vector2(1f, 0f) };
            bool back = false;
            for (int t = 0; t < 200 && !back; t++)
            {
                Step(aside);
                back = t > 5 && Vector3.Distance(motor.Position, world.Find("Checkpoint" + before).Transform.Position) < 0.6f
                       && course.Station == before;
            }
            Check("fall: back at the checkpoint", back, $"at {motor.Position}, station {course.Station}");
        }

        // Turns to a point: yaw and pitch along the course's convention (yaw 0 = -Z, positive left and up).
        static MoveInput Look(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float yaw = MathF.Atan2(-d.X, -d.Z) * 180f / MathF.PI;
            float pitch = MathF.Atan2(d.Y, MathF.Sqrt(d.X * d.X + d.Z * d.Z)) * 180f / MathF.PI;
            return new MoveInput { Yaw = yaw, Pitch = pitch };
        }

        void Cane()
        {
            At(6);
            Vector3 gate = world.Find("Gate6").Transform.Position;
            bool shut = WalkTo(gate.Z - 1f, 400, Walk());
            Check("cane: the gate stops", !shut && !course.IsOpen(TutorialCourse.CaneStation), $"z {motor.Position.Z:F2}");

            // A spore passes the cane's dummy by.
            At(6);
            SimulationBody dummy = Dummy(TutorialCourse.CaneStation);
            Shoot(dummy.Motor.BodyCenter);
            Check("cane: a spore does not count", dummy.Entity.Get<DamagePercent>().LastHitTick < 0 && !course.IsOpen(TutorialCourse.CaneStation),
                  $"hit tick {dummy.Entity.Get<DamagePercent>().LastHitTick}, {blaster.ShotCount} shots");

            At(6);
            for (int t = 0; t < 300 && Vector3.Distance(motor.Position, dummy.Motor.Position) > 2f; t++)
            {
                MoveInput m = Look(motor.EyePosition, dummy.Motor.Position);
                m.Move = new Vector2(0f, 1f);
                m.Pitch = 0f;
                Step(m);
            }
            MoveInput swing = Look(motor.EyePosition, dummy.Motor.Position + new Vector3(0f, 0.2f, 0f));
            swing.AttackPresses = 1;
            Step(swing);
            Idle(30);
            Check("cane: a hit opens the gate", course.IsOpen(TutorialCourse.CaneStation),
                  $"dummy at {dummy.Motor.Position}, hit tick {dummy.Entity.Get<DamagePercent>().LastHitTick}");
            bool through = WalkTo(gate.Z - 1f, 400, Walk());
            Check("cane: through the gate", through, $"z {motor.Position.Z:F2}");
        }

        SimulationBody Dummy(int station)
        {
            foreach (SimulationBody b in world.Simulation.Bodies)
                if (b != body && b.Entity.Name.StartsWith($"Dummy {station}.", StringComparison.Ordinal))
                    return b;
            throw new InvalidOperationException($"no dummy at station {station}");
        }

        void BlasterTargets()
        {
            At(7);
            WalkTo(world.Find("Checkpoint7").Transform.Position.Z - 2f, 100, Walk());
            Idle(10);
            var targets = course.Targets(TutorialCourse.BlasterStation);
            for (int i = 0; i < targets.Count; i++)
            {
                Vector3 at = targets[i].Entity.Transform.Position;
                float d = Vector3.Distance(motor.EyePosition, at);
                Shoot(at);
                Check($"blaster: target {i} hit", targets[i].LastHitTick >= 0, $"{d:F1} m, {blaster.State.Shots} shots left");
            }
            Check("blaster: the gate opens", course.IsOpen(TutorialCourse.BlasterStation), $"{course.TargetsHit(TutorialCourse.BlasterStation)} hit");
            var back = new MoveInput { Yaw = Forward };
            Step(back);
        }

        // A shot with the blaster drawn, aimed over the spore's drop.
        void Shoot(Vector3 at)
        {
            Vector3 eye = motor.EyePosition;
            float d = Vector3.Distance(eye, at), fly = d / blaster.Speed;
            MoveInput aim = Look(eye, at + new Vector3(0f, 0.5f * 9.81f * fly * fly, 0f));
            aim.Blaster = true;
            for (int t = 0; t < 30; t++)
                Step(aim);
            aim.AttackPresses = 1;
            Step(aim);
            aim.AttackPresses = 0;
            for (int t = 0; t < 30; t++)
                Step(aim);
        }

        void DashDown()
        {
            // The cane passes the dash's dummies by.
            SimulationBody target = Dummy(TutorialCourse.DashStation);
            Vector3 near = target.Motor.Position + new Vector3(0f, 0f, 1.5f);
            body.PlaceAt(near, Forward);
            Idle(20);
            MoveInput swing = Look(motor.EyePosition, target.Motor.BodyCenter);
            for (int t = 0; t < 30; t++)
                Step(swing);
            swing.AttackPresses = 1;
            Step(swing);
            Idle(20);
            Check("dash: the cane does not count", target.Entity.Get<DamagePercent>().LastHitTick < 0,
                  $"hit tick {target.Entity.Get<DamagePercent>().LastHitTick}, {Vector3.Distance(motor.Position, target.Motor.Position):F2} m");

            At(8);
            Vector3 ledge = world.Find("Ledge").Transform.Position;
            bool up = WalkTo(ledge.Z, 300, Walk());
            Check("dash: the stairs lead up", up && motor.Position.Y > 2.4f, $"y {motor.Position.Y:F2}");
            WalkTo(ledge.Z - 0.9f, 60, Walk());
            JumpOn(false, 1);
            bool pressed = false;
            for (int t = 0; t < 80; t++)
            {
                MoveInput m = Walk();
                m.JumpHeld = true;
                if (!pressed && motor.Velocity.Y < 0f && motor.Position.Z < ledge.Z - 2f)
                {
                    m.CrouchPressed = pressed = true;
                    m.Crouch = true;
                }
                Step(m);
            }
            Idle(40);
            Check("dash: hits a dummy and opens the gate", dash.HitCount > 0 && course.IsOpen(TutorialCourse.DashStation),
                  $"pressed {pressed}, {dash.SlamCount} dashes, {dash.HitCount} hits, at {motor.Position}");
        }

        void Parkour()
        {
            At(9);
            Vector3 jump = world.Find("ParkourJump").Transform.Position, wall = world.Find("ParkourWall").Transform.Position;
            Vector3 slab = world.Find("ParkourSlab").Transform.Position, roof = world.Find("ParkourRoof").Transform.Position;
            WalkTo(jump.Z - 1f, 100, Walk());
            Check("parkour: the clock runs from the arch", course.Running, $"{course.TicksLeft} ticks left at the jump block");
            JumpOn(false, 40);
            WalkTo(wall.Z - 1f, 200, Walk());
            JumpOn(true, 50);
            WalkTo(slab.Z + 2f, 200, Walk());
            WalkTo(slab.Z - 2.5f, 400, Walk(crouch: true));
            Idle(10);
            WalkTo(roof.Z + 3.5f, 400, Walk(sprint: true));
            MoveInput press = Walk(sprint: true, crouch: true);
            press.CrouchPressed = true;
            Step(press);
            WalkTo(roof.Z - 3f, 200, Walk(sprint: true, crouch: true));
            Idle(10);
            Check("parkour: over the slide gap", motor.Position.Y > -1.5f && motor.Position.Z < roof.Z - 2f, $"at {motor.Position}");

            // A fall starts the parkour over.
            int retries = course.Retries;
            var aside = new MoveInput { Yaw = Forward, Move = new Vector2(1f, 0f) };
            for (int t = 0; t < 200 && course.Retries == retries; t++)
                Step(aside);
            Idle(10);
            Check("parkour: a fall starts it over", course.Retries == retries + 1 && !course.Running,
                  $"retries {course.Retries}, at {motor.Position}");

            // The time running out does too.
            WalkTo(jump.Z + 1.3f, 300, Walk());
            for (int t = 0; t < TutorialCourse.ParkourTicks + 5 && course.Retries == retries + 1; t++)
                Step(new MoveInput { Yaw = Forward });
            Check("parkour: the end of the time starts it over", course.Retries == retries + 2, $"retries {course.Retries}");

            // Straight to the end: the zone stays locked until a dash has hit the dummies before it.
            Vector3 zone = world.Zone.Entity.Transform.Position;
            float edge = zone.Z + world.Zone.Size.Z * 0.5f;
            WalkTo(jump.Z + 1.3f, 300, Walk());
            body.PlaceAt(new Vector3(0f, 0.9f, edge - 1f), Forward);
            int left = course.TicksLeft;
            Idle(course.CaptureTicks + 10);
            Check("parkour: the zone wants the dummies dashed first", course.InZone && course.ZoneLocked && course.ZoneTicks == 0 && !course.Finished,
                  $"in {course.InZone}, locked {course.ZoneLocked}, {course.ZoneTicks} ticks");
            Check("parkour: the dummies stand in the zone", course.ZoneContested, $"contested {course.ZoneContested}");
            Vector3 ledge = world.Find("FinalLedge").Transform.Position;
            body.PlaceAt(new Vector3(0f, 3.3f, ledge.Z + 0.6f), Forward);
            Idle(10);
            int hits = dash.HitCount;
            WalkTo(ledge.Z - 0.6f, 60, Walk());
            JumpOn(false, 1);
            for (int t = 0, pressed = 0; t < 80; t++)
            {
                MoveInput m = Walk();
                m.JumpHeld = true;
                if (pressed == 0 && motor.Velocity.Y < 0f && motor.Position.Z < ledge.Z - 2f)
                    (m.CrouchPressed, m.Crouch, pressed) = (true, true, 1);
                Step(m);
            }
            Idle(40);
            Check("parkour: a dash into the dummies unlocks the zone", dash.HitCount > hits && !course.ZoneLocked,
                  $"{dash.HitCount - hits} hits, locked {course.ZoneLocked}, at {motor.Position}");
            Idle(120);
            Check("parkour: the dashed dummies stay out of the zone", !course.ZoneContested, $"contested {course.ZoneContested}");

            // Then the zone (the dash lands beyond it: back into it), taken alone in 3 s; out of it the count is lost.
            var back = new MoveInput { Yaw = Forward, Move = new Vector2(0f, -1f) };
            for (int t = 0; t < 200 && motor.Position.Z < zone.Z; t++)
                Step(back);
            Idle(40);
            Check("parkour: a second in the zone is not enough", course.InZone && course.ZoneTicks > 0 && !course.Finished,
                  $"in {course.InZone}, {course.ZoneTicks} of {course.CaptureTicks} ticks");
            for (int t = 0; t < 200 && course.InZone; t++)
                Step(back);
            Idle(5);
            Check("parkour: leaving the zone loses the count", !course.InZone && course.ZoneTicks == 0 && course.Running,
                  $"{course.ZoneTicks} ticks, at {motor.Position}");
            WalkTo(zone.Z, 200, Walk());
            Idle(course.CaptureTicks + 5);
            Check("parkour: the zone taken stops the clock", course.Finished && !course.Running && course.FinishTicks > 0,
                  $"{course.FinishTicks} ticks ({left} left at the jump)");
        }
    }
}
