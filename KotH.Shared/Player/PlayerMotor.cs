using System.Collections.Generic;
using KotH.Shared.Mathematics;
using KotH.Shared.Physics;
using Stride.BepuPhysics;
using Stride.BepuPhysics.Definitions.Colliders;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;

namespace KotH.Shared.Player
{
    /// <summary>Moves the player. Reads no input and knows no camera - a dedicated server
    /// has neither. All mutable state lives in the private fields below and nowhere else,
    /// which is what lets a tick be replayed later. Collision goes through CapsuleSweep
    /// and plain physics queries.</summary>
    [DataContract("KotH.PlayerMotor")]
    [Display("Player Motor")]
    [ComponentCategory("KotH")]
    public sealed class PlayerMotor : EntityComponent
    {
        /// <userdoc>Walk speed in m/s.</userdoc>
        [Display("Walk", "Speed (m/s)")] public float WalkSpeed = 5.175f;
        [Display("Sprint", "Speed (m/s)")] public float SprintSpeed = 8.625f;
        [Display("Crouch", "Speed (m/s)")] public float CrouchSpeed = 2.1f;

        [Display("Ground acceleration", "Inertia (m/s²)")] public float GroundAcceleration = 50f;
        [Display("Ground deceleration", "Inertia (m/s²)")] public float GroundDeceleration = 35f;

        // 15% of ground acceleration: enough to correct mid-jump, not enough
        // to reverse direction within a normal flight time.
        [Display("Air acceleration", "Inertia (m/s²)")] public float AirAcceleration = 7.5f;

        // All three carry a pre-correction: integrating at 40 Hz loses
        // v*dt/2 of every jump, so a plain 1.5 would peak at 1.405 m. These
        // numbers are chosen so the REAL peaks come out at 1.50, 1.00 and
        // 1.00 m. Retuning one means measuring it again, see JumpHeightProbe.
        [Display("Jump height", "Jump and gravity")] public float JumpHeight = 1.6f;
        [Display("Double jump height", "Jump and gravity")] public float DoubleJumpHeight = 1.0822f;

        /// <userdoc>Jump height for the shortest tap</userdoc>
        [Display("Min jump height", "Jump and gravity")] public float MinJumpHeight = 1.0744f;

        /// <userdoc>Hold time up to which only the minimum height comes</userdoc>
        [Display("Min hold time", "Jump and gravity")] public float MinJumpHold = 0.032f;

        /// <userdoc>Hold time for the full jump height</userdoc>
        [Display("Full hold time", "Jump and gravity")] public float FullJumpHold = 0.2f;

        // Opens on the ground jump or into the air; 0 means open for the whole flight (Luca).
        [Display("Double jump window", "Jump and gravity")] public float DoubleJumpWindow = 0f;

        // Maximum gap between the two taps of the double tap.
        [Display("Double tap window", "Jump and gravity")] public float DoubleTapWindow = 0.25f;

        /// <userdoc>Hanging in the air on the team chain, the double tap jumps again after this many seconds</userdoc>
        [Display("Chain hang jump cooldown", "Jump and gravity")] public float HangJumpCooldown = 1f;

        // Deliberately about twice real gravity; at -9.81 a jump feels floaty.
        [Display("Gravity", "Jump and gravity")] public float Gravity = -20f;

        // Eyes sit 0.12 m below the crown in both poses, as on a real body.
        [Display("Radius", "Body (m)")] public float BodyRadius = 0.4f;
        [Display("Skin width", "Body (m)")] public float SkinWidth = 0.04f;
        [Display("Stand height", "Body (m)")] public float StandHeight = 1.8f;
        [Display("Crouch height", "Body (m)")] public float CrouchHeight = 0.9f;
        [Display("Stand eye height", "Body (m)")] public float StandEyeHeight = 1.68f;
        [Display("Crouch eye height", "Body (m)")] public float CrouchEyeHeight = 0.78f;

        // Drives collision height and eye together, in m/s of height: the
        // 0.90 m between the poses take 0.15 s. One rate, because two would
        // let the eye leave the body it belongs to.
        [Display("Pose change speed", "Body (m)")] public float PoseChangeSpeed = 6f;

        // Step height the body climbs. Crouched it is much lower, so
        // ducking becomes a real trade: you fit through gaps but lose reach.
        [Display("Step standing", "Body (m)")] public float StandStepOffset = 0.45f;
        [Display("Step crouched", "Body (m)")] public float CrouchStepOffset = 0.25f;

        // Crouching guards against falling: a step that would leave nothing
        // walkable this far below the feet is refused. As far as the ground snap
        // reaches, so a drop is caught or refused; 0.5 let a bump in a rock face
        // carry a crouched body far over the edge (Luca, 11.11.2026).
        [Display("Ledge guard", "Body (m)")] public float LedgeGuardDrop = 0.3f;
        [Display("Headroom mask", "Body (m)")] public CollisionMask HeadroomMask = CollisionMask.Everything;

        /// <userdoc>Steepest surface that is still walkable</userdoc>
        [Display("Slope limit (°)", "Slope")] public float SlopeLimit = 50f;
        [Display("Ground mask", "Slope")] public CollisionMask GroundMask = CollisionMask.Everything;

        // How far below the feet the probe still looks for ground.
        [Display("Ground probe extra", "Slope")] public float GroundProbeExtra = 0.1f;

        // How far the player is pulled back down onto ground it ran off.
        // Covers a sprint down the steepest walkable ramp; much more would
        // glue the player to the floor at a real ledge.
        [Display("Ground snap", "Slope")] public float GroundSnapDistance = 0.3f;

        // Speed the slide starts at, so stepping onto a steep face slides
        // at once instead of accelerating out of a standstill.
        [Display("Min slide speed", "Slope")] public float MinSlideSpeed = 3f;

        // A stair edge can report a steep normal for a tick or two. Sliding
        // only starts once the reading holds, so an edge cannot shove the
        // player back down the step.
        [Display("Slide confirm time", "Slope")] public float SlideConfirmTime = 0.075f;

        // Standing on a block's edge, the capsule's sphere rests on the corner and the contact tilts
        // out by asin(axis past the edge / radius): 30 degrees is the axis 0.2 m past. Further out,
        // with nothing under the axis, the body slips off (Luca, 11.11.2026).
        [Display("Edge slip angle (°)", "Slope")] public float EdgeSlipAngle = 30f;
        [Display("Edge slip speed", "Slope")] public float EdgeSlipSpeed = 2f;

        // How far past the blocking wall the ledge is measured.
        [Display("Step probe ahead", "Slope")] public float StepProbeAhead = 0.05f;

        /// <userdoc>Friction while sliding, much lower than when braking</userdoc>
        [Display("Slide friction", "Slide")] public float SlideDeceleration = 6f;

        /// <userdoc>Speed beyond which a slope does not drive the slide</userdoc>
        [Display("Max speed", "Slide")] public float MaxSlideSpeed = 15f;

        /// <userdoc>Time between two slides, counted from the start</userdoc>
        [Display("Cooldown", "Slide")] public float SlideCooldown = 0.5f;

        /// <userdoc>How much knockback into a wall bounces back; one's own running never bounces</userdoc>
        [Display("Wall bounce", "Knockback")] public float KnockWallBounce = 0.4f;

        /// <userdoc>Climbing a ladder up (pushing towards its wall) and down (pulling away), in m/s</userdoc>
        [Display("Climb speed", "Ladder")] public float ClimbSpeed = 3f;
        [Display("Side speed", "Ladder")] public float ClimbSideSpeed = 2f;

        /// <userdoc>Sliding down a ladder without a key, in m/s; crouching holds still</userdoc>
        [Display("Slide down speed", "Ladder")] public float ClimbSlideSpeed = 1f;

        /// <userdoc>Speed away from the wall when jumping off a ladder, in m/s</userdoc>
        [Display("Jump off speed", "Ladder")] public float ClimbJumpOff = 3f;

        /// <userdoc>A knock at least this far (m) throws a climber off its ladder</userdoc>
        [Display("Knock off distance", "Ladder")] public float KnockOffDistance = 0.5f;

        /// <userdoc>Landing on a bounce pad at least this fast (m/s) bounces</userdoc>
        [Display("Pad min speed", "Ladder")] public float PadMinSpeed = 3f;

        // --- wiring, set by Initialize ---
        WorldQueries world;
        StaticComponent hull;      // what a shot may hit, full height
        readonly List<HullPart> hullParts = new List<HullPart>();
        readonly CapsuleSweep sweep = new CapsuleSweep();

        // Bodies never block movement - BodyContact resolves them - so no
        // world query may see one. The body's own hull sits on that layer
        // too, so this skips it as well. An invariant, not a setting.
        CollisionMask WorldMask => GroundMask & ~WorldQueries.HittableMask;
        CollisionMask HeadroomWorldMask => HeadroomMask & ~WorldQueries.HittableMask;

        // Feet relative to the entity. The pose shrinks downward from the
        // standing centre, so this does not move when crouching.
        float FootOffset => -StandHeight * 0.5f;

        // Where the capsule's middle sits above the entity. The shape
        // shrinks downward so the feet stay put, which is also where
        // ApplyHeight puts the hull.
        float CenterY => (currentHeight - StandHeight) * 0.5f;

        // --- mutable state ---
        // The pose the simulation works on. The entity learns it only in
        // Publish, so no body can see another's half finished tick.
        Vector3 position;
        Quaternion rotation = Quaternion.Identity;
        Vector3 velocity;
        bool isCrouching;         // the INTENT, set by the key, not the shape
        bool sprinting;           // the STATE, started by the key, ended by speed
        bool sprintArmed;         // walk speed has been exceeded at least once
        bool sliding;             // crouch slide, the deliberate one
        float slideSpeed;         // what the slide rolls out at, not velocity
        float slideCooldownLeft;  // counted from the START of the last slide
        float lastStepSpeed;      // speed the last tick really made, in 3D
        bool touchingGround;      // any-steepness contact AFTER the move
        float currentHeight;      // the shape, which needs time to follow
        bool grounded;            // standing on WALKABLE ground
        bool onSteepGround;       // confirmed too steep, sliding
        Vector3 groundNormal = UMath.Up;
        float groundAngle;
        float steepTime;          // how long the ground has read too steep
        Vector3 contactNormal;    // most upright contact of the last Move
        bool hasContactNormal;
        float maxStepHeight;      // our own step limit, derived from the height
        bool steppedUp;           // climbed a ledge this tick
        int stepSettleTicks;      // ticks a step-up still counts as standing
        bool wedged;              // last move was refused by the world
        float knockbackTime;      // ground control stays soft this long
        Vector3 knock;            // horizontal knockback still to shed, part of velocity
        bool doubleJumpUsed;      // once per flight
        float chainHoldLeft;      // the team chain held the body up lately (HeldUp), seconds left
        float hangJumpWait;       // a jump hanging on the chain, seconds until the next
        bool jumpWindowOpen;      // window since the ground jump
        float timeSinceGroundJump;
        bool hasPendingAirPress;  // first air tap waiting for its partner
        bool fellOff;             // the window opened by leaving ground or ladder without a jump
        float timeSinceAirPress;
        bool jumpCutPending;      // ground jump running, not trimmed yet
        float jumpHeldTime;       // how long the key stayed down since take-off
        float jumpStartY;         // take-off height, the cut measures from it
        float slamSpeed;          // falling straight down in a dash, 0 when not
        bool slamLanded;          // a dash struck the ground in this tick
        bool climbing;            // on world.Ladders[ladder]
        int ladder;               // 0 when not climbing
        float climbWait;          // after jumping or being knocked off, no ladder catches yet

        // Unity kept this on a camera mount child. Derived from the height
        // like maxStepHeight, so it is not part of the snapshot.
        Vector3 eyeLocal;

        // --- read by the simulation too: contacts and the swing start here ---
        Vector3 eyePosition;
        Vector3 previousEyePosition;
        Vector3 bodyCenter;
        Vector3 previousBodyCenter;

        // Preallocated so the probes allocate nothing per tick.
        readonly CollidableComponent[] headroomHits = new CollidableComponent[8];
        readonly QueryHit[] groundHits = new QueryHit[8];
        float appliedHeight = float.NaN;

        public Vector3 EyePosition => eyePosition;
        public Vector3 PreviousEyePosition => previousEyePosition;
        public Vector3 BodyCenter => bodyCenter;
        public Vector3 PreviousBodyCenter => previousBodyCenter;
        public float Height => currentHeight;
        public float Radius => BodyRadius;
        public float MaxStepHeight => maxStepHeight;
        public bool IsGrounded => grounded;

        /// <summary>The round's mode's factors, set by SimulationSystem before every tick (not state).</summary>
        [DataMemberIgnore] public MotorTuning Tuning { get; set; } = MotorTuning.None;

        /// <summary>The speeds and heights with the mode's factors, as the motor uses them (and the bots' model).</summary>
        public float TunedWalk => WalkSpeed * Tuning.Speed;
        public float TunedSprint => SprintSpeed * Tuning.Speed;
        public float TunedCrouch => CrouchSpeed * Tuning.Speed;
        public float TunedJumpHeight => JumpHeight * Tuning.Jump;
        public float TunedMinJumpHeight => MinJumpHeight * Tuning.Jump;
        public float TunedDoubleJumpHeight => DoubleJumpHeight * Tuning.DoubleJump;

        /// <summary>Standing, or hovering a skin over a step just climbed (the looks: a run up a flight).</summary>
        public bool IsOnFeet => grounded || OnStep;

        // Settling after a step-up, not rising: a flight run fast meets every riser in these ticks.
        bool OnStep => stepSettleTicks > 0 && velocity.Y <= 0f && !climbing;

        /// <summary>Speed of the knock still to shed, m/s. Zero once a hit is spent.</summary>
        public float KnockLeft => UMath.Magnitude(knock);

        /// <summary>
        /// Ground of any steepness, walkable or not. IsGrounded is the
        /// walkable part of it; a probe asking about contact needs this one.
        /// </summary>
        public bool IsTouchingGround => touchingGround;
        public bool IsSlidingDownSteep => onSteepGround;
        public float GroundAngle => groundAngle;
        public bool IsCrouching => isCrouching;
        public bool IsSprinting => sprinting;
        public bool IsSliding => sliding;
        public Vector3 Velocity => velocity;

        /// <summary>Seconds since the last ground jump while its double-jump window is open, else -1.
        /// A jump on the very tick of a landing is never seen grounded; the looks find it here.</summary>
        public float SinceGroundJump => jumpWindowOpen && !fellOff ? timeSinceGroundJump : -1f;

        /// <summary>The double jump of this flight is spent; its rise is the looks' kick.</summary>
        public bool DoubleJumped => doubleJumpUsed;

        /// <summary>In a dash: straight down until the ground. SlamLanded is the tick it struck.</summary>
        public bool IsSlamming => slamSpeed > 0f;
        public bool SlamLanded => slamLanded;

        /// <summary>On a ladder (The Ladder): no gravity, the input climbs.</summary>
        public bool IsClimbing => climbing;

        /// <summary>Out of the wall of the ladder climbed (horizontal, unit), zero when not climbing.</summary>
        public Vector3 LadderOut => climbing ? world.Ladders[ladder].Out : Vector3.Zero;

        /// <summary>For the figure only: the feet are on or just above a bounce pad's top.</summary>
        public bool OverPad
        {
            get
            {
                float feet = position.Y + FootOffset;
                for (int i = 0; i < world.Pads.Count; i++)
                {
                    PadArea p = world.Pads[i];
                    if (UMath.Abs(position.X - p.Top.X) <= p.HalfX + 0.2f && UMath.Abs(position.Z - p.Top.Z) <= p.HalfZ + 0.2f
                        && feet - p.Top.Y > -0.1f && feet - p.Top.Y < 0.6f)
                        return true;
                }
                return false;
            }
        }

        /// <summary>A dash from the next tick on: straight down at speed, no steering or jumping,
        /// until the ground. A hit adds lateral knock without ending it; starting one clears any prior
        /// knock so an old push does not come back on landing.</summary>
        public void StartSlam(float speed)
        {
            slamSpeed = UMath.Max(0f, speed);
            if (slamSpeed > 0f)
                knock = Vector3.Zero;
        }

        /// <summary>A dash in the fall gets faster by add, up to top (Dash, after the motor's step); one
        /// already faster stays as it is.</summary>
        public void SpeedUpSlam(float add, float top)
        {
            if (slamSpeed > 0f && slamSpeed < top)
                slamSpeed = UMath.Min(top, slamSpeed + add);
        }

        /// <summary>The simulated pose, which the entity only learns in Publish.</summary>
        public Vector3 Position => position;
        public Quaternion Rotation => rotation;

        /// <summary>The hit hull, null on a body without one.</summary>
        public StaticComponent Hull => hull;

        public WorldQueries World => world;

        /// <summary>Binds the motor to the world and picks up where the entity was
        /// placed. Unity did this in Awake; here the simulation calls it when the body
        /// joins, once the entity sits in a scene.</summary>
        public void Initialize(WorldQueries queries)
        {
            world = queries;
            hull = Entity.Get<StaticComponent>();
            hullParts.Clear();

            // The standing shapes as authored; ApplyHeight scales from these
            if (hull?.Collider is CompoundCollider compound)
            {
                for (int i = 0; i < compound.Colliders.Count; i++)
                {
                    if (compound.Colliders[i] is CapsuleCollider capsule)
                        hullParts.Add(new HullPart(capsule, capsule.PositionLocal,
                                                   capsule.Length + 2f * capsule.Radius));
                    else if (compound.Colliders[i] is CylinderCollider cylinder)
                        hullParts.Add(new HullPart(cylinder, cylinder.PositionLocal, cylinder.Length));
                }
            }

            if (hullParts.Count == 0)
                Log.Warning($"No hit shape on body {Entity.Name}.");

            position = Entity.Transform.Position;
            rotation = Entity.Transform.Rotation;

            currentHeight = StandHeight;
            ApplyHeight(currentHeight);
            eyeLocal = EyeLocalPosition(StandEyeHeight);

            eyePosition = previousEyePosition = CurrentEyeWorldPosition();
            bodyCenter = previousBodyCenter = CurrentBodyCenter();

            if (hull != null)
                world.Register(hull);

            SyncHull();
        }

        /// <summary>One shape of the hit hull with its standing pose.</summary>
        readonly struct HullPart
        {
            public readonly ColliderBase Shape;
            public readonly Vector3 Position;
            public readonly float Height;   // full height, end caps included

            public HullPart(ColliderBase shape, Vector3 position, float height)
            {
                Shape = shape;
                Position = position;
                Height = height;
            }
        }

        static readonly Stride.Core.Diagnostics.Logger Log =
            Stride.Core.Diagnostics.GlobalLogger.GetLogger("KotH");

        /// <summary>Adds a push from outside the motor, for instance a body collision.
        /// Softening ground control afterwards is what makes a push visible at all: at 50
        /// m/s2 a 1.4 m/s push would be regulated away inside two ticks, leaving nothing
        /// to feel.</summary>
        public void AddVelocity(Vector3 delta, float maxSoftenTime)
        {
            velocity = UMath.Add(velocity, delta);

            // Only as long as the body really needs to come to rest again.
            // A flat cap left anyone in constant contact permanently limp,
            // because every nudge, however small, renewed the full time.
            float leaving = UMath.Abs(UMath.Dot(velocity, UMath.Normalized(delta)));

            knockbackTime = UMath.Max(knockbackTime,
                UMath.Min(maxSoftenTime, leaving / AirAcceleration));
        }

        /// <summary>Knocks the body away from a hit: on flat ground without input it travels distance
        /// and rises height; carry adds the attacker's run, absorb the share of the body's own running
        /// along away. The knock is its own share of the velocity, sheds at the air acceleration and
        /// never points back; running against it takes exactly that speed off.</summary>
        public void Knock(Vector3 away, float distance, float height, float carry, float absorb, float dt)
        {
            distance *= Tuning.Knock;
            if (distance <= 0f && height <= 0f)
                return;

            // Knocking climbers off is The Ladder's point; a graze leaves them on.
            if (climbing && distance >= KnockOffDistance)
            {
                climbing = false;
                ladder = 0;
                climbWait = KnockOffWait;
                OpenFallWindow();
            }

            // A hop alone, as at 0 %, leaves the horizontal untouched,
            // an older knock included.
            if (distance > 0f || carry != 0f || absorb > 0f)
                PushAway(away, distance, carry, absorb, dt);

            // A hit mid-dash pushes sideways (PushAway above) without ending the slam or lifting it (Luca).
            if (slamSpeed > 0f)
            {
                jumpCutPending = false;
                return;
            }

            // Upward the own climb or fall in the air keeps going, the hit
            // adds on top. On the ground it counts as nothing: there it is
            // only the settling speed. A jump in progress is no longer trimmed
            // on release, that would eat the rise of the hit.
            float rising = grounded || touchingGround ? 0f : velocity.Y;
            velocity.Y = rising + LaunchSpeed(UMath.Max(0f, height), -Gravity, dt);
            jumpCutPending = false;
        }

        /// <summary>The horizontal part of Knock; an older knock is replaced.</summary>
        void PushAway(Vector3 away, float distance, float carry, float absorb, float dt)
        {
            Vector3 flat = new Vector3(away.X, 0f, away.Z);
            flat = UMath.SqrMagnitude(flat) < 1e-8f ? Vector3.Zero : UMath.Normalized(flat);

            // The share of the own running along the line moves into the
            // knock; the rest and anything across it keep going.
            float taken = 0f;
            if (absorb > 0f)
            {
                Vector3 own = new Vector3(velocity.X - knock.X, 0f, velocity.Z - knock.Z);
                taken = UMath.Dot(own, flat) * absorb;
                velocity.X -= flat.X * taken;
                velocity.Z -= flat.Z * taken;
            }

            float speed = UMath.Max(0f, LaunchSpeed(UMath.Max(0f, distance), AirAcceleration, dt) + carry + taken);
            Vector3 fresh = UMath.Mul(flat, speed);
            velocity.X += fresh.X - knock.X;
            velocity.Z += fresh.Z - knock.Z;
            knock = fresh;
        }

        /// <summary>Speed a wall took comes out of the knock first: its part into the wall is gone,
        /// KnockWallBounce of it comes back, its part along the wall goes on. Merely shortened, an
        /// angled knock kept pointing into the wall and pulled the landed body back to it.</summary>
        void ClipKnock(Vector3 asked)
        {
            if (UMath.SqrMagnitude(knock) <= 0f)
                return;

            var taken = new Vector3(asked.X - velocity.X, 0f, asked.Z - velocity.Z);
            float depth = UMath.Magnitude(taken);
            if (depth <= 0f)
                return;

            // No more than the wall took: the rest of the knock's push into
            // it was already cancelled by the body's own running away.
            Vector3 into = UMath.Div(taken, depth);
            float hit = UMath.Min(UMath.Dot(knock, into), depth);
            if (hit <= 0f)
                return;

            float back = hit * KnockWallBounce;
            knock = UMath.Sub(knock, UMath.Mul(into, hit + back));
            velocity.X -= into.X * back;
            velocity.Z -= into.Z * back;
        }

        /// <summary>Start speed that covers distance while braking at decel. The motor
        /// brakes before it moves, so each tick loses decel*dt first; that costs half a
        /// tick of travel, added back here.</summary>
        public static float LaunchSpeed(float distance, float decel, float dt)
        {
            if (distance <= 0f)
                return 0f;
            float half = decel * dt * 0.5f;
            return half + UMath.Sqrt(half * half + 2f * decel * distance);
        }

        /// <summary>Puts the body somewhere. Deliberately moves nothing else: velocity
        /// survives, so a caller that wants a clean start has to say so. The probes rely
        /// on that - clearing it here moved their starting points and changed 84 measured
        /// cases out of 252.</summary>
        public void Teleport(Vector3 to)
        {
            position = to;
            Entity.Transform.Position = to;

            // The sweep queries against the hull in the same tick, so the
            // physics world has to know the new pose now.
            SyncHull();
        }

        /// <summary>The motor as this tick left it, for a later rollback.</summary>
        public MotorState CaptureState()
        {
            return new MotorState
            {
                Position = position,
                Rotation = rotation,
                Velocity = velocity,
                IsCrouching = isCrouching,
                Sprinting = sprinting,
                SprintArmed = sprintArmed,
                Sliding = sliding,
                SlideSpeed = slideSpeed,
                SlideCooldownLeft = slideCooldownLeft,
                LastStepSpeed = lastStepSpeed,
                TouchingGround = touchingGround,
                CurrentHeight = currentHeight,
                Grounded = grounded,
                OnSteepGround = onSteepGround,
                GroundNormal = groundNormal,
                GroundAngle = groundAngle,
                SteepTime = steepTime,
                ContactNormal = contactNormal,
                HasContactNormal = hasContactNormal,
                SteppedUp = steppedUp,
                StepSettleTicks = stepSettleTicks,
                Wedged = wedged,
                KnockbackTime = knockbackTime,
                Knock = knock,
                DoubleJumpUsed = doubleJumpUsed,
                ChainHoldLeft = chainHoldLeft,
                HangJumpWait = hangJumpWait,
                JumpWindowOpen = jumpWindowOpen,
                TimeSinceGroundJump = timeSinceGroundJump,
                HasPendingAirPress = hasPendingAirPress,
                FellOff = fellOff,
                TimeSinceAirPress = timeSinceAirPress,
                JumpCutPending = jumpCutPending,
                JumpHeldTime = jumpHeldTime,
                JumpStartY = jumpStartY,
                SlamSpeed = slamSpeed,
                SlamLanded = slamLanded,
                Climbing = climbing,
                Ladder = ladder,
                ClimbWait = climbWait,
                EyePosition = eyePosition,
                PreviousEyePosition = previousEyePosition,
                BodyCenter = bodyCenter,
                PreviousBodyCenter = previousBodyCenter,
            };
        }

        /// <summary>Puts the motor back to a captured tick. The shape and the eye follow
        /// the restored height, and the physics world learns the new hull pose at once: a
        /// swing in the very next tick already asks.</summary>
        public void RestoreState(in MotorState s)
        {
            position = s.Position;
            rotation = s.Rotation;
            velocity = s.Velocity;
            isCrouching = s.IsCrouching;
            sprinting = s.Sprinting;
            sprintArmed = s.SprintArmed;
            sliding = s.Sliding;
            slideSpeed = s.SlideSpeed;
            slideCooldownLeft = s.SlideCooldownLeft;
            lastStepSpeed = s.LastStepSpeed;
            touchingGround = s.TouchingGround;
            currentHeight = s.CurrentHeight;
            grounded = s.Grounded;
            onSteepGround = s.OnSteepGround;
            groundNormal = s.GroundNormal;
            groundAngle = s.GroundAngle;
            steepTime = s.SteepTime;
            contactNormal = s.ContactNormal;
            hasContactNormal = s.HasContactNormal;
            steppedUp = s.SteppedUp;
            stepSettleTicks = s.StepSettleTicks;
            wedged = s.Wedged;
            knockbackTime = s.KnockbackTime;
            knock = s.Knock;
            doubleJumpUsed = s.DoubleJumpUsed;
            chainHoldLeft = s.ChainHoldLeft;
            hangJumpWait = s.HangJumpWait;
            jumpWindowOpen = s.JumpWindowOpen;
            timeSinceGroundJump = s.TimeSinceGroundJump;
            hasPendingAirPress = s.HasPendingAirPress;
            fellOff = s.FellOff;
            timeSinceAirPress = s.TimeSinceAirPress;
            jumpCutPending = s.JumpCutPending;
            jumpHeldTime = s.JumpHeldTime;
            jumpStartY = s.JumpStartY;
            slamSpeed = s.SlamSpeed;
            slamLanded = s.SlamLanded;
            climbing = s.Climbing;
            ladder = s.Ladder;
            climbWait = s.ClimbWait;
            eyePosition = s.EyePosition;
            previousEyePosition = s.PreviousEyePosition;
            bodyCenter = s.BodyCenter;
            previousBodyCenter = s.PreviousBodyCenter;

            // maxStepHeight and the eye are derived from the height; Publish/SyncHull run before ApplyHeight.
            PlaceEye();
            Publish();
            SyncHull();
            ApplyHeight(currentHeight);
        }

        /// <summary>Shifts the body out of another one, never into the world: unchecked, a crowd
        /// squeezed bodies under a ramp's foot through the one-sided ground (deliberate change from
        /// Unity). Velocity stays: this is a correction; the push itself goes through AddVelocity.</summary>
        public void Nudge(Vector3 delta)
        {
            Vector3 free = sweep.Clear(world, position, FootOffset, currentHeight,
                                       BodyRadius, SkinWidth, delta, WorldMask);
            position = UMath.Add(position, free);
        }

        /// <summary>The team chain's pull on the position, swept and sliding along what it meets (Luca:
        /// one on top hauls a hanging one up the wall), never into it. Body centre and eye follow at once.
        /// Returns how far it really moved.</summary>
        public Vector3 Tug(Vector3 shift)
        {
            Vector3 start = position;
            position = UMath.Add(position, sweep.Slide(world, position, FootOffset, currentHeight,
                                                       BodyRadius, SkinWidth, shift, WorldMask));
            eyePosition = CurrentEyeWorldPosition();
            bodyCenter = CurrentBodyCenter();
            return UMath.Sub(position, start);
        }

        /// <summary>The chain's pull on the velocity, ground control left as it is (unlike AddVelocity):
        /// a body standing can hold its neighbour. A knock pulled against loses as much; that part is
        /// returned, for the neighbour to carry on as its own knock (CarryKnock).</summary>
        public Vector3 Pull(Vector3 delta)
        {
            velocity = UMath.Add(velocity, delta);
            var across = new Vector3(delta.X, 0f, delta.Z);
            float size = UMath.Magnitude(across);
            if (size <= 0f || UMath.SqrMagnitude(knock) <= 0f)
                return Vector3.Zero;
            Vector3 n = UMath.Div(across, size);
            float against = -UMath.Dot(knock, n);
            if (against <= 0f)
                return Vector3.Zero;
            Vector3 taken = UMath.Mul(n, UMath.Min(against, size));
            knock = UMath.Add(knock, taken);
            return taken;
        }

        // A few ticks of grace: a hanging chain goes slack for a tick now and then.
        const float ChainHoldGrace = 0.1f;

        /// <summary>The team chain pulls the body upwards this tick (SimulationSystem.Tie, after Simulate):
        /// hanging in the air, the double tap jumps again and again, HangJumpCooldown apart (Luca).</summary>
        public void HeldUp() => chainHoldLeft = ChainHoldGrace;

        /// <summary>Counts part of the velocity, horizontal, as knock from now on: the chain hands a
        /// knocked neighbour's flight on, which then sheds like a knock instead of under ground control.</summary>
        public void CarryKnock(Vector3 part)
        {
            if (part.X == 0f && part.Z == 0f)
                return;
            knock = new Vector3(knock.X + part.X, 0f, knock.Z + part.Z);
        }

        /// <summary>
        /// Hands the simulated pose to the entity. The physics world is left
        /// to the caller: SyncHull once all bodies have published.
        /// </summary>
        public void Publish()
        {
            Entity.Transform.Position = position;
            Entity.Transform.Rotation = rotation;
        }

        // Far below the arena, where no swing reaches.
        static readonly Vector3 ParkedHull = new Vector3(0f, -10000f, 0f);

        /// <summary>Takes the hit hull out of reach while the body is out of the tick,
        /// without unregistering it: its place in the stable query order has to survive a
        /// rollback that brings the body back.</summary>
        public void ParkHull()
        {
            hull?.Teleport(ParkedHull, Quaternion.Identity);
        }

        /// <summary>Moves the hit hull to the simulated pose, which Unity's
        /// Physics.SyncTransforms did. Statics only reach the broadphase when teleported,
        /// and nobody steps this physics world.</summary>
        public void SyncHull()
        {
            if (hull == null)
                return;

            // Teleport puts the shape at pose plus centre of mass, right, but
            // writes the entity back at pose MINUS it: a crouched body, whose
            // capsule sits off-centre, would be drawn up to 0.45 m too high.
            hull.Teleport(position, rotation);
            Publish();
        }

        /// <summary>Simulate and Publish in one, for a body ticked on its own.
        /// SimulationSystem calls the halves itself, so every body has computed its tick
        /// before the first one becomes visible.</summary>
        public void Tick(in MoveInput input, float dt)
        {
            Simulate(input, dt);
            Publish();

            // Unity's system synced every transform after each tick, this
            // body's too; a body ticked on its own has nobody else to do it.
            SyncHull();
        }

        /// <summary>One simulation step, called with a fixed dt (40 Hz) so that client
        /// and server can compute the same step. Reads and writes only the motor's own
        /// state; the entity stays as it was until Publish.</summary>
        public void Simulate(in MoveInput input, float dt)
        {
            previousEyePosition = eyePosition;
            previousBodyCenter = bodyCenter;

            // Yaw turns the body; pitch belongs to the camera alone, else the
            // player would tilt backwards when looking up.
            rotation = UMath.EulerYaw(input.Yaw);

            // isGrounded only says THAT there is ground, not how steep: too steep counts as not
            // grounded, so jumping, ground acceleration and the double jump reset fall into place. What
            // the last sweep touched is our own field, so a rollback restores it.
            bool touching = touchingGround;
            bool knownGround = false;
            bool wasGrounded = grounded;

            if (touching)
            {
                knownGround = ProbeGround();
            }
            else
            {
                groundNormal = UMath.Up;
                groundAngle = 0f;
            }

            // Unreadable ground is never flat: the capsule rests on something too steep to measure (as
            // flat, the player stood on a cliff face). A steep reading blocks jumping at once, sliding
            // waits until it holds - a stair edge reads steep for a tick or two.
            bool steepReading = touching
                && (!knownGround || groundAngle > SlopeLimit);
            steepTime = steepReading ? steepTime + dt : 0f;

            grounded = touching && !steepReading;
            onSteepGround = steepReading && steepTime >= SlideConfirmTime;

            // Ladders before anything reads grounded: a climber is not on the ground. Maps without
            // ladders never get here, so their ticks stay as they were.
            bool wasClimbing = climbing;
            if (world.Ladders.Count > 0 || climbing)
                UpdateClimb(input, dt);
            if (climbing)
            {
                grounded = false;
                onSteepGround = false;
            }

            if (grounded)
            {
                if (velocity.Y < 0f)
                    velocity.Y = -2f; // keeps the player pinned on slopes

                doubleJumpUsed = false;
                jumpWindowOpen = false;
                hasPendingAirPress = false;
                fellOff = false;
                jumpCutPending = false;
            }
            else
            {
                // In the air without a jump (walked off, knocked off, slid off a steep face): open the double
                // jump once per flight; DoubleJumpWindow 0 keeps it open for the whole time in the air (Luca).
                if (!climbing && !touching)
                    OpenFallWindow();

                if (jumpWindowOpen)
                {
                    timeSinceGroundJump += dt;
                    if (DoubleJumpWindow > 0f && timeSinceGroundJump > DoubleJumpWindow)
                    {
                        jumpWindowOpen = false;
                        hasPendingAirPress = false;
                    }
                }

                if (hasPendingAirPress)
                {
                    timeSinceAirPress += dt;
                    if (timeSinceAirPress > DoubleTapWindow)
                        hasPendingAirPress = false;
                }
            }

            // Before UpdateHorizontal, so it judges the speed this tick
            // started with and the result is used in the same tick.
            UpdateSprint(input.Sprint);

            // After UpdateSprint, which it asks, and before UpdateHorizontal,
            // which reads slideSpeed as its target.
            UpdateSlide(input, grounded && !wasGrounded, dt);

            // A slide crouches on its own, so a tapped one lowers the eyes
            // exactly like a held key does.
            UpdateCrouch(input.Crouch || sliding, dt);

            // A dash falls straight down: no steering, jumping or gravity.
            bool slam = slamSpeed > 0f;
            slamLanded = false;
            if (!slam && !climbing)
                UpdateHorizontal(input, dt);

            // Read before the countdown: the chain held it at the end of the last tick.
            bool hanging = chainHoldLeft > 0f && !grounded;
            if (chainHoldLeft > 0f)
                chainHoldLeft = UMath.Max(0f, chainHoldLeft - dt);
            if (hangJumpWait > 0f)
                hangJumpWait = UMath.Max(0f, hangJumpWait - dt);

            // A jump this tick wins over the slide: otherwise the redirect
            // would project the fresh upward speed straight back into the
            // slope and the double jump would be dead on arrival.
            bool jumped = !slam && (climbing ? JumpOffLadder(input.JumpPresses) : ProcessJumpPresses(input.JumpPresses, hanging));
            if (!slam)
                UpdateJumpCut(input.JumpHeld, dt);

            Vector3 risePush = Vector3.Zero;
            if (slam)
            {
                // Lateral knock from a hit mid-dash sheds at air acceleration while the slam keeps falling.
                float kLen = UMath.Magnitude(knock);
                if (kLen > 0f)
                {
                    float nextLen = UMath.Max(0f, kLen - AirAcceleration * dt);
                    knock = nextLen > 0f ? UMath.Mul(UMath.Div(knock, kLen), nextLen) : Vector3.Zero;
                }
                velocity = new Vector3(knock.X, -slamSpeed, knock.Z);
            }
            else if (climbing)
                Climb(input, dt);
            // A body still rising against a face too steep to stand on flies on; it slides from the
            // top on (Luca: the slide's downhill floor threw a jump back down mid-rise, deliberate change).
            else if (steepReading && knownGround && !jumped && velocity.Y > 0f
                     && !StairAhead(position, dt, groundNormal, out _))
                risePush = RiseAgainstSteep(dt);
            else if (onSteepGround && !jumped && velocity.Y <= 0f)
                SlideDownSteep(dt);
            else
                velocity.Y += Gravity * dt;

            // After the jump on purpose: a jump leaves the ledge and keeps its horizontal speed. Not
            // while sliding (a slide carries over the edge) nor while knocked away (it held crouched
            // bodies at every edge against any hit); the guard zeroes the velocity.
            if (isCrouching && !sliding && grounded && !jumped
                && UMath.SqrMagnitude(knock) <= 0f)
                GuardLedge(dt);

            // Cleared here so the contacts collected below belong to this
            // tick's movement, both the step-up lift and the main Move.
            hasContactNormal = false;
            steppedUp = false;

            Vector3 beforeMove = position;

            // A step-up leaves the body a skin above the ledge, and it takes
            // two ticks to count as grounded again. A sprint meets the next
            // riser inside those two ticks, so they may climb as well.
            bool settling = stepSettleTicks > 0;
            if (settling)
                stepSettleTicks--;

            TryStepUp(dt, settling);
            Vector3 delta = UMath.Mul(velocity, dt);
            if (touching && knownGround && !jumped && !slam && !isCrouching && !sliding && !settling && !climbing)
                delta = UMath.Add(delta, EdgeSlip(dt));
            // What the tick asked for before a face's push was taken out (RiseAgainstSteep, the redos
            // below): ClipKnock measures the wall's share against it, else a knock there never bounced.
            Vector3 asked = UMath.Add(velocity, risePush);
            CapsuleSweep.Result moved = MoveBody(delta, grounded);

            // The tick a rising body meets such a face (or touches it again) the sweep still laid the
            // push into it onto the face as height: once more from the start without that push.
            if (!grounded && !climbing && !slam && velocity.Y > 0f && moved.hasGround
                && moved.groundNormal.Y < UMath.Cos(SlopeLimit * UMath.Deg2Rad)
                && position.Y - beforeMove.Y > delta.Y + 1e-4f && !StairAhead(beforeMove, dt, moved.groundNormal, out _))
            {
                hasContactNormal = false;
                position = beforeMove;
                DropPushInto(moved.groundNormal);
                delta = UMath.Mul(velocity, dt);
                moved = MoveBody(delta, false);
            }
            // A falling body it must not lift either: at a face's foot the probe read the face every
            // other tick, the fall pushed into it and rose 6 cm up it, the next tick fell back (Luca).
            else if (!grounded && !steppedUp && !climbing && !slam && velocity.Y <= 0f && moved.hasContact
                     && position.Y - beforeMove.Y > 1e-4f && SteepContact(moved, out Vector3 under)
                     && !StairAhead(beforeMove, dt, under, out _))
            {
                // Only the horizontal push goes: counted in, the fall threw the body back off the face.
                float fall = velocity.Y;
                velocity.Y = 0f;
                DropPushInto(under);
                velocity.Y = fall;
                hasContactNormal = false;
                position = beforeMove;
                delta = UMath.Mul(velocity, dt);
                moved = MoveBody(delta, false);
            }
            // Walking into such a face it is a wall too (Luca): laid onto it, the body rose a few
            // millimetres a tick, lost the floor and slid back, over and over. Steps are TryStepUp's;
            // their edges also read steep to the capsule, but the ankle meets their upright riser.
            else if (grounded && !jumped && !steppedUp && !climbing && !slam && moved.hasContact
                     && moved.lastNormal.Y > 0f && moved.lastNormal.Y < UMath.Cos(SlopeLimit * UMath.Deg2Rad)
                     && position.Y - beforeMove.Y > 1e-4f && !StairAhead(beforeMove, dt, moved.lastNormal, out Vector3 face))
            {
                // Only the walk counts: the downward pin would read as a push into the face and shove back.
                float pin = velocity.Y;
                velocity.Y = 0f;
                DropPushInto(face);
                velocity.Y = pin;
                hasContactNormal = false;
                position = beforeMove;
                delta = UMath.Mul(velocity, dt);
                moved = MoveBody(delta, grounded);
            }
            touchingGround = moved.hasGround;
            if (slam && touchingGround)
            {
                slamSpeed = 0f;
                slamLanded = true;
            }

            // Before the speed is trimmed: UpdateWedged asks what the tick
            // wanted to cover, and a trimmed speed never shows a block.
            UpdateWedged(beforeMove, dt);

            // Speed a wall refused is gone, not carried. Kept, it fed a
            // sprint that never ends, a body push with invented momentum
            // and a lastStepSpeed that disagreed with velocity. A riser low
            // enough to climb keeps it, see CapsuleSweep.IsRiser.
            velocity = moved.velocity;
            ClipKnock(asked);
            if (world.Pads.Count > 0 && touchingGround && !climbing && !isCrouching && asked.Y < -PadMinSpeed)
                BounceOffPad(asked.Y);

            // Only ground that was walkable at the start of the tick is worth
            // keeping. A jump clears grounded itself, so it is never undone,
            // and a step just climbed must not be pulled back down either.
            if (grounded && !steppedUp)
                SnapToGround();

            // What the tick really covered, not what it asked for. Measured
            // in 3D, because uphill the horizontal part alone shrinks by cos
            // squared and would drop below walking speed past 39 degrees.
            Vector3 step = UMath.Sub(position, beforeMove);
            lastStepSpeed = UMath.Magnitude(step) / dt;

            if (Jammed() || CaughtFalling(step, dt))
                EscapeJam();

            eyePosition = CurrentEyeWorldPosition();
            bodyCenter = CurrentBodyCenter();

            // Counted down last, so the tick a push arrived in is softened
            // in full rather than by whatever is left of dt.
            if (knockbackTime > 0f)
                knockbackTime = UMath.Max(0f, knockbackTime - dt);
        }

        // How far past the radius from a ladder's wall the body still holds on; how far its feet
        // rise over the top; how long no ladder catches after a jump or a knock off one.
        const float ClimbReach = 0.3f, TopMargin = 0.05f, RegrabWait = 0.3f, KnockOffWait = 0.5f;
        // Pressing towards the wall at least this much (of a full key) catches; a climber keeps
        // pressed to the wall at least this fast, so the sweep holds it there.
        const float ClimbCatch = 0.5f, ClimbStick = 0.5f;

        /// <summary>Catches a ladder the body pushes towards, or lets go of the one it is on: when it
        /// is out of the strip, dashing, or standing on the ground without pushing towards it.</summary>
        void UpdateClimb(in MoveInput input, float dt)
        {
            if (climbWait > 0f)
                climbWait = UMath.Max(0f, climbWait - dt);
            Vector3 wish = Wish(input);
            if (climbing)
            {
                LadderStrip s = world.Ladders[ladder];
                if (slamSpeed > 0f || !OnStrip(s) || grounded && -UMath.Dot(wish, s.Out) < ClimbCatch)
                {
                    climbing = false;
                    ladder = 0;
                }
                return;
            }
            if (climbWait > 0f || slamSpeed > 0f)
                return;
            for (int i = 0; i < world.Ladders.Count; i++)
            {
                LadderStrip s = world.Ladders[i];
                if (-UMath.Dot(wish, s.Out) >= ClimbCatch && OnStrip(s))
                {
                    climbing = true;
                    ladder = i;
                    sliding = false;
                    // Holding on is footing, as a landing: leaving without a jump gets the double jump.
                    doubleJumpUsed = false;
                    jumpWindowOpen = false;
                    hasPendingAirPress = false;
                    fellOff = false;
                    return;
                }
            }
        }

        /// <summary>The body's axis in front of the strip's wall, close enough, its middle over the
        /// foot and its feet not over the top.</summary>
        bool OnStrip(in LadderStrip s)
        {
            var rel = new Vector3(position.X - s.Foot.X, 0f, position.Z - s.Foot.Z);
            float off = UMath.Dot(rel, s.Out), side = UMath.Dot(rel, s.Along);
            float feet = position.Y + FootOffset;
            return off >= 0f && off <= BodyRadius + ClimbReach && UMath.Abs(side) <= s.HalfWidth + 0.1f
                   && feet <= s.Top + 2f * TopMargin && feet + currentHeight * 0.5f >= s.Foot.Y;
        }

        /// <summary>A climber whose feet reached its ladder's top: it may step onto a ledge there, as a
        /// half slab over the ladder's last block, like walking onto a step.</summary>
        bool AtLadderTop() => climbing && position.Y + FootOffset >= world.Ladders[ladder].Top;

        /// <summary>The input's direction on the ground plane, as UpdateHorizontal reads it.</summary>
        Vector3 Wish(in MoveInput input)
        {
            Vector2 move = UMath.ClampMagnitude(input.Move, 1f);
            return UMath.Add(UMath.Mul(UMath.Rotate(rotation, UMath.Right), move.X),
                             UMath.Mul(UMath.Rotate(rotation, UMath.Forward), move.Y));
        }

        /// <summary>On a ladder, instead of gravity: towards the wall climbs, away climbs down, sideways
        /// moves along it, no key slides down slowly, crouching holds. A knock still sheds on top.</summary>
        void Climb(in MoveInput input, float dt)
        {
            LadderStrip s = world.Ladders[ladder];
            Vector3 wish = Wish(input);
            float push = -UMath.Dot(wish, s.Out), side = UMath.Dot(wish, s.Along);
            float up = isCrouching ? 0f
                     : UMath.Abs(push) > 0.3f ? ClimbSpeed * push
                     : -ClimbSlideSpeed;
            // The feet stop just over the top: walking on steps onto a ledge there, under a wall it holds.
            float room = s.Top + TopMargin - (position.Y + FootOffset);
            if (up * dt > room)
                up = UMath.Max(0f, room / dt);
            float into = UMath.Max(ClimbStick, push * ClimbSpeed);
            if (UMath.SqrMagnitude(knock) > 0f)
                knock = UMath.MoveTowards(knock, Vector3.Zero, AirAcceleration * dt);
            velocity = new Vector3(-s.Out.X * into + s.Along.X * side * ClimbSideSpeed + knock.X, up,
                                   -s.Out.Z * into + s.Along.Z * side * ClimbSideSpeed + knock.Z);
        }

        /// <summary>A jump press on a ladder leaps off it, away from the wall, as high as a ground jump
        /// and with the double jump free. Returns whether it did.</summary>
        bool JumpOffLadder(int presses)
        {
            if (presses == 0)
                return false;
            LadderStrip s = world.Ladders[ladder];
            climbing = false;
            ladder = 0;
            climbWait = RegrabWait;
            knock = Vector3.Zero;   // the leap sets the speed, as the dash does (StartSlam)
            velocity = new Vector3(s.Out.X * ClimbJumpOff, UMath.Sqrt(TunedJumpHeight * -2f * Gravity), s.Out.Z * ClimbJumpOff);
            doubleJumpUsed = false;
            jumpWindowOpen = true;
            timeSinceGroundJump = 0f;
            hasPendingAirPress = false;
            fellOff = false;
            jumpCutPending = true;
            jumpHeldTime = 0f;
            jumpStartY = position.Y;
            return true;
        }

        /// <summary>The double jump's window for a flight no jump began, if the double jump is still to use.</summary>
        void OpenFallWindow()
        {
            if (jumpWindowOpen || doubleJumpUsed)
                return;
            jumpWindowOpen = true;
            timeSinceGroundJump = 0f;
            hasPendingAirPress = false;
            fellOff = true;
        }

        /// <summary>Landing on a bounce pad gives the fall back upwards, by the pad's share; the
        /// double jump is free again, as after a ground jump.</summary>
        void BounceOffPad(float fall)
        {
            float feet = position.Y + FootOffset;
            for (int i = 0; i < world.Pads.Count; i++)
            {
                PadArea p = world.Pads[i];
                if (UMath.Abs(position.X - p.Top.X) > p.HalfX + 0.2f || UMath.Abs(position.Z - p.Top.Z) > p.HalfZ + 0.2f
                    || UMath.Abs(feet - p.Top.Y) > 0.1f)
                    continue;
                velocity.Y = -fall * p.Bounce;
                touchingGround = false;
                doubleJumpUsed = false;
                jumpWindowOpen = true;
                timeSinceGroundJump = 0f;
                hasPendingAirPress = false;
                fellOff = false;
                jumpCutPending = false;
                return;
            }
        }

        // The key starts the sprint, only speed ends it. Holding it rearms
        // every tick, so a held key never lapses; after a single tap the
        // limit takes over. Crouching and a push end it through that rule.
        void UpdateSprint(bool wantsSprint)
        {
            if (wantsSprint)
            {
                sprinting = true;
                sprintArmed = false;
            }

            if (!sprinting)
                return;

            // Measured, not wished for. It is last tick's value, so the
            // sprint ends one tick late, which at 25 ms nobody can feel.
            float flat = lastStepSpeed;

            // The limit may only bite once walk speed was reached: from a
            // standstill the speed starts below it, which would end the
            // sprint in the very tick it began.
            if (!sprintArmed)
                sprintArmed = flat > TunedWalk;
            else if (flat < TunedWalk)
                sprinting = false;
        }

        // The crouch slide: a sprint that keeps its momentum while ducking
        // instead of being pulled down to crouch speed. Only speed or the
        // key end it on flat ground; downhill only the key does.
        void UpdateSlide(in MoveInput input, bool landed, float dt)
        {
            // Counted down before the start below, so the tick a slide
            // begins in sets the full time rather than a shortened one.
            if (slideCooldownLeft > 0f)
                slideCooldownLeft = UMath.Max(0f, slideCooldownLeft - dt);

            if (sliding)
            {
                // Too slow, airborne, or on a face the steep slide owns.
                // Letting go of the key does NOT end it -- a tap is enough
                // to start, so there is nothing to release. The jump key
                // cancels it in ProcessJumpPresses, before any of this.
                if (!grounded || onSteepGround || slideSpeed < TunedWalk)
                {
                    sliding = false;
                    return;
                }

                // Friction always, gravity only along the slope: downhill it
                // adds, uphill it subtracts, on the flat it is zero. Same
                // projection SlideDownSteep uses, so both agree on downhill.
                Vector3 flat = new Vector3(velocity.X, 0f, velocity.Z);
                float push = 0f;
                if (UMath.SqrMagnitude(flat) > 0.0001f)
                {
                    Vector3 slope =
                        UMath.ProjectOnPlane(UMath.Mul(UMath.Up, Gravity), groundNormal);
                    push = UMath.Dot(slope, UMath.Normalized(flat));
                }

                slideSpeed = UMath.Min(MaxSlideSpeed,
                    slideSpeed + (push - SlideDeceleration) * dt);
                return;
            }

            // Out of a sprint only, while the body really moves that fast (lastStepSpeed, else a slide
            // out of the run-up ends at once). Cooldown from the start, so a full slide never waits.
            // Landing with the key held slides out of a sprint jump; there the flat speed counts.
            float flatSpeed = UMath.Magnitude(new Vector2(velocity.X, velocity.Z));
            bool tapped = input.CrouchPressed && lastStepSpeed > TunedWalk;
            bool landedCrouched = landed && input.Crouch && flatSpeed > TunedWalk;

            if ((tapped || landedCrouched) && sprinting && grounded && !onSteepGround
                && slideCooldownLeft <= 0f)
            {
                sliding = true;
                slideCooldownLeft = SlideCooldown;
                slideSpeed = flatSpeed;
            }
        }

        void UpdateHorizontal(in MoveInput input, float dt)
        {
            // Without clamping, moving diagonally would be 1.41x faster.
            Vector2 move = UMath.ClampMagnitude(input.Move, 1f);
            bool hasInput = UMath.SqrMagnitude(move) > 0.0001f;

            Vector3 wish = UMath.Add(
                UMath.Mul(UMath.Rotate(rotation, UMath.Right), move.X),
                UMath.Mul(UMath.Rotate(rotation, UMath.Forward), move.Y));

            // A slide rolls out along the direction it has, even with no key
            // down: the usual deceleration to zero would otherwise end it
            // the moment the key is released.
            if (sliding && !hasInput)
            {
                Vector3 rolling = new Vector3(velocity.X, 0f, velocity.Z);
                if (UMath.SqrMagnitude(rolling) > 0.0001f)
                {
                    wish = UMath.Normalized(rolling);
                    hasInput = true;
                }
            }

            // Crouching in the air out of a sprint keeps the sprint's speed:
            // it is the run-up to a slide on landing, not crouched walking.
            float speed = sliding ? slideSpeed
                        : isCrouching && (grounded || !sprinting) ? TunedCrouch
                        : sprinting ? TunedSprint
                        : TunedWalk;

            // No input in the air means rate 0, so momentum stays (anything else is a hidden air brake).
            // Right after a push air control holds on the ground too, else it is gone in a tick or two.
            // The ticks a step-up settles in steer as on the ground (Luca: a sprint met every riser in them
            // and flew up a whole flight in air control, keys let go or not).
            float rate = knockbackTime > 0f
                ? AirAcceleration
                : grounded || OnStep
                    ? (hasInput ? GroundAcceleration : GroundDeceleration)
                    : (hasInput ? AirAcceleration : 0f);

            // Steering against a knock spends the impulse directly instead of
            // building opposing own speed, so letting go never resumes sliding.
            // Untouched without one: adding a zero flips the sign of a -0.
            bool knocked = UMath.SqrMagnitude(knock) > 0f;
            Vector3 current = knocked
                ? new Vector3(velocity.X - knock.X, 0f, velocity.Z - knock.Z)
                : new Vector3(velocity.X, 0f, velocity.Z);
            Vector3 target = UMath.Mul(wish, speed);
            Vector3 next;
            if (!knocked)
            {
                next = UMath.MoveTowards(current, target, rate * dt);
            }
            else
            {
                float kLen = UMath.Magnitude(knock);
                Vector3 kDir = UMath.Div(knock, kLen);
                float curAlong = UMath.Dot(current, kDir);
                float tgtAlong = UMath.Dot(target, kDir);
                Vector3 curSide = UMath.Sub(current, UMath.Mul(kDir, curAlong));
                Vector3 tgtSide = UMath.Sub(target, UMath.Mul(kDir, tgtAlong));
                Vector3 nextSide = UMath.MoveTowards(curSide, tgtSide, rate * dt);

                kLen = UMath.Max(0f, kLen - AirAcceleration * dt);
                float nextAlong;
                if (tgtAlong < 0f && kLen > 0f)
                {
                    float cut = curAlong > 0f ? UMath.Min(curAlong, rate * dt) : 0f;
                    nextAlong = curAlong - cut;
                    float share = -tgtAlong / UMath.Max(0.001f, TunedWalk);
                    bool onGround = (grounded || OnStep) && knockbackTime <= 0f;
                    float brake = onGround ? 2f * AirAcceleration * share : AirAcceleration * UMath.Min(1f, share);
                    kLen = UMath.Max(0f, kLen - brake * dt);
                }
                else
                    nextAlong = UMath.MoveTowards(curAlong, tgtAlong, rate * dt);

                knock = kLen > 0f ? UMath.Mul(kDir, kLen) : Vector3.Zero;
                next = UMath.Add(nextSide, UMath.Mul(kDir, nextAlong + kLen));
            }

            velocity.X = next.X;
            velocity.Z = next.Z;
        }

        /// <summary>Rising against a face too steep to stand on: the vertical flies as in free air and only
        /// the horizontal push into the face goes. Kept, the sweep laid it onto the face as height (a
        /// sprint jump rose 0.25 m higher than on flat ground; Luca: no higher than there). Returns the
        /// speed taken, for ClipKnock.</summary>
        Vector3 RiseAgainstSteep(float dt)
        {
            velocity.Y += Gravity * dt;
            Vector3 before = velocity;
            DropPushInto(groundNormal);
            return UMath.Sub(before, velocity);
        }

        /// <summary>Whether the ankle meets a stair's upright riser (or nothing at all). Else the face to
        /// walk along: the steep face the ankle ray met, or the one the capsule touched.</summary>
        bool StairAhead(Vector3 from, float dt, Vector3 touched, out Vector3 face)
        {
            face = touched;
            Vector3 step = UMath.Mul(new Vector3(velocity.X, 0f, velocity.Z), dt);
            float travel = UMath.Magnitude(step);
            if (travel < 0.0001f)
                return false;
            Vector3 feet = UMath.Sub(UMath.Add(from, UMath.Mul(UMath.Up, CenterY)),
                                     UMath.Mul(UMath.Up, currentHeight * 0.5f));
            Vector3 ankle = UMath.Add(feet, UMath.Mul(UMath.Up, 0.01f));
            // Along the ground (level in the air): uphill the ray met the slope before the face above it.
            Vector3 floor = grounded ? groundNormal : UMath.Up;
            Vector3 along = UMath.Sub(step, UMath.Mul(floor, UMath.Dot(step, floor)));
            float alongLength = UMath.Magnitude(along);
            if (alongLength < 1e-6f)
                return false;
            float reach = travel + SkinWidth + StepProbeAhead + BodyRadius;
            if (!world.Raycast(ankle, UMath.Div(along, alongLength), reach, WorldMask, out QueryHit hit))
            {
                // Nothing ahead: look towards what the capsule touched. Nothing there either is a
                // corner beside the ankle, as at a stair's end.
                var toward = new Vector3(-touched.X, 0f, -touched.Z);
                float towardLength = UMath.Magnitude(toward);
                if (towardLength < 1e-4f
                    || !world.Raycast(ankle, UMath.Div(toward, towardLength), reach, WorldMask, out hit))
                    return true;
            }
            if (hit.Normal.Y <= UprightRiser)
                return true;
            if (hit.Normal.Y < UMath.Cos(SlopeLimit * UMath.Deg2Rad))
                face = hit.Normal;
            return false;
        }

        /// <summary>The face too steep to stand on a move touched: the last one, else the most upright.</summary>
        bool SteepContact(in CapsuleSweep.Result moved, out Vector3 normal)
        {
            float walkable = UMath.Cos(SlopeLimit * UMath.Deg2Rad);
            normal = moved.lastNormal.Y > 0f && moved.lastNormal.Y < walkable ? moved.lastNormal : moved.groundNormal;
            return moved.hasGround && normal.Y > 0f && normal.Y < walkable;
        }

        /// <summary>Takes from the horizontal speed what pushes into a face, so the body runs along it
        /// or away; the vertical stays.</summary>
        void DropPushInto(Vector3 normal)
        {
            float into = UMath.Dot(velocity, normal);
            float flat = normal.X * normal.X + normal.Z * normal.Z;
            if (into < 0f && flat > 1e-6f)
            {
                float k = -into / flat;
                velocity.X += k * normal.X;
                velocity.Z += k * normal.Z;
            }
        }

        /// <summary>Slides down a face that is too steep to stand on, against the
        /// player's will. Called instead of plain gravity, never on top of it. Not to be
        /// confused with UpdateSlide, the crouch slide.</summary>
        void SlideDownSteep(float dt)
        {
            // Landing redirects momentum along the slope instead of dropping
            // it. Without this the slide restarts from zero on every contact
            // and velocity.y drifts into nonsense while the slope blocks it.
            velocity = UMath.ProjectOnPlane(velocity, groundNormal);

            Vector3 downhill = UMath.ProjectOnPlane(UMath.Down, groundNormal);

            // No usable slope direction, so there is nothing to redirect
            // along. Normalizing a zero vector here would poison velocity
            // with NaN and freeze the player for the rest of the session.
            if (UMath.SqrMagnitude(downhill) < 0.0001f)
            {
                velocity.Y += Gravity * dt;
                return;
            }

            downhill = UMath.Normalized(downhill);

            // Floor the downhill speed, so there is no dead time at all.
            float speed = UMath.Dot(velocity, downhill);
            if (speed < MinSlideSpeed)
                velocity = UMath.Add(velocity, UMath.Mul(downhill, MinSlideSpeed - speed));

            // The slope cancels the part of gravity pressing into it; what
            // is left accelerates the player on downhill.
            velocity = UMath.Add(velocity, UMath.Mul(
                UMath.ProjectOnPlane(UMath.Mul(UMath.Up, Gravity), groundNormal), dt));
        }

        /// <summary>Ground jump and double jump. The counter can exceed 1 when the key
        /// was pressed more than once inside a single 25 ms tick. Returns whether a jump
        /// actually fired this tick.</summary>
        bool ProcessJumpPresses(int presses, bool hanging)
        {
            bool jumped = false;

            for (int i = 0; i < presses; i++)
            {
                bool hangReady = hanging && hangJumpWait <= 0f;

                // The first press out of a slide only cancels it, and is
                // used up doing so. A following press jumps as usual, even
                // within this same tick. The clamp keeps a slope's lent
                // speed on the ground instead of carrying it into flight.
                if (sliding)
                {
                    sliding = false;
                    ClampToSprintSpeed();
                    continue;
                }

                // Jumping while crouched is allowed; the player stays crouched
                // and keeps the slower crouch speed.
                if (grounded)
                {
                    velocity.Y = UMath.Sqrt(TunedJumpHeight * -2f * Gravity);
                    grounded = false;
                    doubleJumpUsed = false;
                    jumped = true;

                    // Opens the window in which a double tap counts.
                    jumpWindowOpen = true;
                    timeSinceGroundJump = 0f;
                    fellOff = false;

                    // The cut needs the take-off height, since it trims what
                    // is left to climb rather than the speed itself.
                    jumpCutPending = true;
                    jumpHeldTime = 0f;
                    jumpStartY = position.Y;

                    // The take-off press does NOT count as the first tap.
                    hasPendingAirPress = false;

                    continue;
                }

                // Window closed: taps expire without effect, unless the chain holds it in the air.
                if (!jumpWindowOpen && !hangReady)
                    continue;

                if (!hasPendingAirPress)
                {
                    // Press 2 of 3: first tap of the double tap, remember it.
                    hasPendingAirPress = true;
                    timeSinceAirPress = 0f;
                    continue;
                }

                // Press 3 of 3: the only place the double jump fires. Both
                // timers are tracked in Simulate, so an expired one never
                // gets here. Crouch is checked at trigger time, not take-off.
                if ((hangReady || !doubleJumpUsed) && !isCrouching)
                {
                    velocity.Y = UMath.Sqrt(TunedDoubleJumpHeight * -2f * Gravity);
                    doubleJumpUsed = true;
                    jumpWindowOpen = false;
                    jumped = true;
                    if (hanging)
                        hangJumpWait = HangJumpCooldown;
                }

                hasPendingAirPress = false;
            }

            return jumped;
        }

        void ClampToSprintSpeed()
        {
            Vector3 flat = new Vector3(velocity.X, 0f, velocity.Z);
            if (UMath.Magnitude(flat) <= TunedSprint)
                return;

            flat = UMath.Mul(UMath.Normalized(flat), TunedSprint);
            velocity.X = flat.X;
            velocity.Z = flat.Z;
        }

        // Called right after the presses, so a tap shorter than a single
        // tick is already trimmed in the tick it took off in.
        void UpdateJumpCut(bool held, float dt)
        {
            if (!jumpCutPending)
                return;

            if (held)
            {
                jumpHeldTime += dt;
                if (jumpHeldTime >= FullJumpHold)
                    jumpCutPending = false;   // full height earned
                return;
            }

            // Trims what is LEFT to climb, not the speed, so the total comes
            // out at the earned height whichever tick this runs in. Min, not
            // assignment: anyone already slower keeps his speed.
            float t = UMath.InverseLerp(MinJumpHold, FullJumpHold, jumpHeldTime);
            float target = UMath.Lerp(TunedMinJumpHeight, TunedJumpHeight, t);
            float risen = position.Y - jumpStartY;
            float rest = UMath.Sqrt(UMath.Max(0f, (target - risen) * -2f * Gravity));

            velocity.Y = UMath.Min(velocity.Y, rest);
            jumpCutPending = false;
        }

        void UpdateCrouch(bool wantsCrouch, float dt)
        {
            // Intent switches instantly, so movement speed and the double
            // jump react to the key rather than to the ongoing animation.
            if (wantsCrouch)
                isCrouching = true;
            else if (currentHeight < StandHeight)
                // Re-asked on every tick of the 0.15 s rise instead of once
                // on release: a ceiling arriving midway has to push the pose
                // back down rather than let the body grow into it.
                isCrouching = !HasHeadroom();

            float wanted = isCrouching ? CrouchHeight : StandHeight;
            if (currentHeight != wanted)
            {
                currentHeight =
                    UMath.MoveTowards(currentHeight, wanted, PoseChangeSpeed * dt);
                ApplyHeight(currentHeight);
            }

            PlaceEye();
        }

        /// <summary>
        /// Puts the eye at the height the current pose implies. The eye is
        /// simulation state as much as presentation: the swing starts there.
        /// </summary>
        void PlaceEye()
        {
            // The eye comes out of the body's own progress instead of running
            // its own timer. That makes lockstep a property of the shape, not
            // an agreement between two speeds that can drift apart.
            float t = UMath.InverseLerp(CrouchHeight, StandHeight, currentHeight);
            eyeLocal = EyeLocalPosition(UMath.Lerp(CrouchEyeHeight, StandEyeHeight, t));
        }

        /// <summary>The only place that reshapes the body. Shifts the hull's centre so
        /// the feet stay put, otherwise the player would sink when crouching. Called
        /// every tick while the pose changes, not once per keypress.</summary>
        void ApplyHeight(float height)
        {
            // The standing budget only once fully upright: anywhere in
            // between, the crouched one holds, or tapping crouch would grant
            // the tall reach for a few ticks at crouch collision height.
            maxStepHeight = height >= StandHeight ? StandStepOffset : CrouchStepOffset;
            if (height == appliedHeight)
                return;
            appliedHeight = height;

            // The hit hull follows the pose: crouching has to make the body
            // a smaller target, or ducking would be free cover. Every shape
            // squashes toward the feet like the model does. Bepu's capsule
            // length is the segment between the end spheres.
            float scale = height / StandHeight;
            for (int i = 0; i < hullParts.Count; i++)
            {
                HullPart part = hullParts[i];
                Vector3 local = part.Position;
                local.Y = FootOffset + (local.Y - FootOffset) * scale;
                float tall = part.Height * scale;

                if (part.Shape is CapsuleCollider capsule)
                {
                    float len = tall - 2f * capsule.Radius;
                    if (capsule.Length != len)
                        capsule.Length = len;
                    if (capsule.PositionLocal != local)
                        capsule.PositionLocal = local;
                }
                else if (part.Shape is CylinderCollider cylinder)
                {
                    if (cylinder.Length != tall)
                        cylinder.Length = tall;
                    if (cylinder.PositionLocal != local)
                        cylinder.PositionLocal = local;
                }
            }
        }

        /// <summary>Moves the body and keeps the most upright upward contact of the whole
        /// tick. onGround is for the tick's main move only: an edge too high to step onto
        /// is then a wall, see CapsuleSweep.Move.</summary>
        CapsuleSweep.Result MoveBody(Vector3 delta, bool onGround = false)
        {
            CapsuleSweep.Result r = sweep.Move(
                world, CenterY, position, FootOffset, currentHeight,
                BodyRadius, SkinWidth, UMath.Cos(SlopeLimit * UMath.Deg2Rad),
                maxStepHeight, delta, velocity, WorldMask, onGround);

            position = r.position;

            if (r.hasGround
                && (!hasContactNormal || r.groundNormal.Y > contactNormal.Y))
            {
                contactNormal = r.groundNormal;
                hasContactNormal = true;
            }

            return r;
        }

        /// <summary>How far a ledge in the ground's own plane (normals within 2.5°) must stand above it
        /// to count as a step. A step's edge tilts the ground normal, so other ledges always count.</summary>
        const float MinStepRise = 0.02f, SamePlane = 0.999f;
        /// <summary>Faces whose normal rises less than this are upright risers (stairs), not slopes.</summary>
        const float UprightRiser = 0.05f;

        /// <summary>
        /// Climbs a step, but only onto a ledge it has actually measured:
        /// blocked ahead, room one step higher, and a walkable surface there.
        /// </summary>
        void TryStepUp(float dt, bool settling)
        {
            if (maxStepHeight <= 0f)
                return;
            if (!grounded && !(settling && velocity.Y <= 0f) && !AtLadderTop())
                return;

            Vector3 step = UMath.Mul(new Vector3(velocity.X, 0f, velocity.Z), dt);
            float travel = UMath.Magnitude(step);
            if (travel < 0.0001f)
                return;

            float walkable = UMath.Cos(SlopeLimit * UMath.Deg2Rad);
            Vector3 forward = UMath.Div(step, travel);
            float reach = travel + SkinWidth + StepProbeAhead;
            float radius = BodyRadius;

            Vector3 feet = UMath.Sub(UMath.Add(position, UMath.Mul(UMath.Up, CenterY)),
                                     UMath.Mul(UMath.Up, currentHeight * 0.5f));
            Vector3 bottom = UMath.Add(feet, UMath.Mul(UMath.Up, radius));
            Vector3 top = UMath.Add(feet, UMath.Mul(UMath.Up, currentHeight - radius));

            // Classify the obstacle from ankle height. Asking the body
            // capsule is unreliable: its lower sphere rides over the edge of
            // a step and reports an almost flat normal, which made crouched
            // stepping fail while standing happened to work.
            Vector3 ankle = UMath.Add(feet, UMath.Mul(UMath.Up, 0.01f));

            // A walkable face is a ramp and the sweep handles those
            // itself -- unless it demonstrably did not. On the convex edge
            // where a slope meets its top the capsule jams, and the ankle
            // ray only ever sees the last centimetres of ramp.
            if (!FindRiser(ankle, forward, reach + radius, walkable, out QueryHit riser, out float riserDist)
                || riser.Normal.Y > walkable && !wedged)
            {
                // Met at an angle, the edge the capsule touches lies beside the ankle ray, which saw only
                // the slope before it (Luca, Domus roof into its rim): ask straight towards that edge.
                if (!SideRiser(bottom, top, ankle, reach, walkable, ref forward, out riser, out riserDist))
                    return;
            }

            // Room for the whole body one step higher? This is the check that
            // stops the corner exploit: a step that is too tall still blocks.
            Vector3 lift = UMath.Mul(UMath.Up, maxStepHeight);
            if (world.CapsuleCastAny(UMath.Add(bottom, lift), UMath.Add(top, lift), radius,
                    forward, reach, WorldMask))
                return;

            // Measure the ledge from above rather than trusting the wall hit.
            // The ankle ray starts at the body axis, so its distance already
            // includes the radius.
            Vector3 ahead = UMath.Add(UMath.Add(feet, lift),
                                      UMath.Mul(forward, riserDist + StepProbeAhead));

            if (!world.Raycast(ahead, UMath.Down, maxStepHeight, WorldMask, out QueryHit ledge))
                return;

            if (ledge.Normal.Y < walkable)
                return;

            // In a corner of steep faces the ray from above can land beside them, on the slope the
            // body stands on: no step, the same plane further up (Luca: lifted 8 cm, fell, again).
            if (grounded && groundNormal.Y >= walkable && UMath.Dot(ledge.Normal, groundNormal) > SamePlane
                && UMath.Dot(UMath.Sub(ledge.Point, bottom), groundNormal) + radius + SkinWidth < MinStepRise)
                return;

            float rise = maxStepHeight - ledge.Distance;
            if (rise <= 0.001f)
                return;

            // A lip before a sloped face too steep to stand on: verify 2 cm above the hit so a 90 deg
            // step edge (which reads steep to the capsule's sphere) is not mistaken for a steep slope.
            Vector3 onLip = UMath.Mul(UMath.Up, rise + SkinWidth);
            int faces = world.CapsuleCastForward(UMath.Add(bottom, onLip), UMath.Add(top, onLip), radius,
                                                  forward, reach, WorldMask, groundHits);
            for (int i = 0; i < faces; i++)
                if (groundHits[i].Normal.Y > UprightRiser && groundHits[i].Normal.Y < walkable
                    && UMath.Dot(groundHits[i].Normal, forward) < -1e-4f
                    && IsSlopedSteepFace(groundHits[i], walkable))
                    return;

            MoveBody(UMath.Mul(UMath.Up, rise + SkinWidth));

            // The body axis is still behind the ledge for a tick or two, so
            // the ground snap would find the step BELOW and undo this lift.
            // It only ever showed on flights shallower than the snap range.
            steppedUp = true;
            stepSettleTicks = 2;

            // The lift only clears the ledge by skinWidth, and the settling
            // speed of -2 m/s eats more than that in one tick. Without this
            // the player drops straight back onto the lip and sticks there.
            if (velocity.Y < 0f)
                velocity.Y = 0f;
        }

        /// <summary>The ankle ray along dir. A walkable slope it meets can hide a riser right behind it
        /// (Domus roof into its stone rim): followed up, that riser is the hit, else the slope stays.</summary>
        bool FindRiser(Vector3 ankle, Vector3 dir, float distance, float walkable, out QueryHit riser,
                       out float along)
        {
            along = 0f;
            if (!world.Raycast(ankle, dir, distance, WorldMask, out riser))
                return false;
            along = riser.Distance;
            if (riser.Normal.Y > walkable)
            {
                Vector3 probeOrigin = UMath.Add(riser.Point, UMath.Mul(riser.Normal, 0.01f));
                Vector3 slope = UMath.Sub(dir, UMath.Mul(riser.Normal, UMath.Dot(dir, riser.Normal)));
                float slopeLen = UMath.Magnitude(slope);
                float left = distance - riser.Distance;
                if (slopeLen > 1e-6f && left > 0.001f
                    && world.Raycast(probeOrigin, UMath.Div(slope, slopeLen), left, WorldMask, out QueryHit behind)
                    && behind.Normal.Y <= walkable)
                {
                    riser = behind;
                    along = UMath.Dot(UMath.Sub(behind.Point, ankle), dir);
                }
            }
            return true;
        }

        /// <summary>The nearest face too steep to stand on the capsule moves into along forward, and the
        /// riser the ankle meets straight towards it; forward then points there. False if none.</summary>
        bool SideRiser(Vector3 bottom, Vector3 top, Vector3 ankle, float reach, float walkable,
                       ref Vector3 forward, out QueryHit riser, out float along)
        {
            riser = default;
            along = 0f;
            int hits = world.CapsuleCastForward(bottom, top, BodyRadius, forward, reach, WorldMask, groundHits);
            int nearest = -1;
            for (int i = 0; i < hits; i++)
                if (groundHits[i].Normal.Y >= 0f && groundHits[i].Normal.Y < walkable
                    && UMath.Dot(groundHits[i].Normal, forward) < -1e-4f
                    && (nearest < 0 || groundHits[i].Distance < groundHits[nearest].Distance))
                    nearest = i;
            if (nearest < 0)
                return false;
            var toward = new Vector3(-groundHits[nearest].Normal.X, 0f, -groundHits[nearest].Normal.Z);
            float towardLength = UMath.Magnitude(toward);
            if (towardLength < 1e-4f)
                return false;
            toward = UMath.Div(toward, towardLength);
            if (!FindRiser(ankle, toward, reach + BodyRadius, walkable, out riser, out along)
                || riser.Normal.Y > walkable)
                return false;
            forward = toward;
            return true;
        }

        /// <summary>True when a steep capsule contact sits on a real sloped face rather than a 90 deg
        /// step corner: 2 cm above a corner is air, above a steep slope the face continues inward.</summary>
        bool IsSlopedSteepFace(in QueryHit hit, float walkable)
        {
            var into = new Vector3(-hit.Normal.X, 0f, -hit.Normal.Z);
            float len = UMath.Magnitude(into);
            if (len < 1e-4f)
                return false;
            Vector3 dir = UMath.Div(into, len);
            Vector3 start = UMath.Sub(UMath.Add(hit.Point, UMath.Mul(UMath.Up, 0.02f)), UMath.Mul(dir, 0.05f));
            return world.Raycast(start, dir, 0.12f, WorldMask, out QueryHit check)
                   && check.Normal.Y > UprightRiser && check.Normal.Y < walkable;
        }

        /// <summary>Keeps a crouching player from walking off a ledge. The step is tried
        /// axis by axis, so running ALONG an edge still works and only the part pointing
        /// over it is dropped. In an inside corner neither axis survives and the player
        /// stops, still fully steerable.</summary>
        void GuardLedge(float dt)
        {
            Vector3 step = UMath.Mul(new Vector3(velocity.X, 0f, velocity.Z), dt);
            if (UMath.SqrMagnitude(step) < 0.0000001f || HasFooting(step, LedgeGuardDrop))
                return;

            if (step.X != 0f && HasFooting(new Vector3(step.X, 0f, 0f), LedgeGuardDrop))
            {
                velocity.Z = 0f;
                return;
            }

            if (step.Z != 0f && HasFooting(new Vector3(0f, 0f, step.Z), LedgeGuardDrop))
            {
                velocity.X = 0f;
                return;
            }

            velocity.X = 0f;
            velocity.Z = 0f;
        }

        /// <summary>The push off a block's edge this tick: out along a walkable contact tilted past
        /// EdgeSlipAngle while no ground lies under the axis within the snap's reach (a real slope or
        /// a stair tread has it); steeper, the slide takes over. Grounded stays: a jump still goes.</summary>
        Vector3 EdgeSlip(float dt)
        {
            if (groundAngle <= EdgeSlipAngle || groundAngle > SlopeLimit
                || HasFooting(Vector3.Zero, GroundSnapDistance))
                return Vector3.Zero;
            Vector3 outward = new Vector3(groundNormal.X, 0f, groundNormal.Z);
            float size = UMath.Magnitude(outward);
            return size > 0f ? UMath.Mul(outward, EdgeSlipSpeed * dt / size) : Vector3.Zero;
        }

        /// <summary>Is there walkable ground under the player after this horizontal step, within
        /// drop below the feet? Thin probe down the body axis, so the player may stand with half
        /// the capsule over the edge - that is what it should feel like.</summary>
        bool HasFooting(Vector3 step, float drop)
        {
            float probeRadius = BodyRadius * 0.25f;
            float toFeet = currentHeight * 0.5f - probeRadius;
            Vector3 origin = UMath.Add(UMath.Add(position, UMath.Mul(UMath.Up, CenterY)), step);

            int count = world.SphereCastAll(
                origin, probeRadius, UMath.Down, toFeet + drop,
                WorldMask, groundHits);

            float walkable = UMath.Cos(SlopeLimit * UMath.Deg2Rad);

            for (int i = 0; i < count; i++)
            {
                // A steep face below is a slide, not footing.
                if (groundHits[i].Normal.Y >= walkable)
                    return true;
            }

            return false;
        }

        /// <summary>Pulls the player back onto walkable ground it just ran off. Downhill
        /// the surface drops faster than the -2 m/s settling speed follows, so grounded
        /// flickered: no jump, air acceleration instead of ground acceleration, and
        /// visible hopping.</summary>
        void SnapToGround()
        {
            // Nothing was lost, or the player is on the way up anyway.
            if (touchingGround || velocity.Y > 0f)
                return;

            float probeRadius = BodyRadius * 0.25f;
            float toFeet = currentHeight * 0.5f - probeRadius;
            Vector3 origin = UMath.Add(position, UMath.Mul(UMath.Up, CenterY));

            int count = world.SphereCastAll(
                origin, probeRadius, UMath.Down, toFeet + GroundSnapDistance,
                WorldMask, groundHits);

            float walkable = UMath.Cos(SlopeLimit * UMath.Deg2Rad);
            float nearest = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                // Steep faces are not worth sticking to; that is the slide's
                // job, and gluing to one would kill it.
                if (groundHits[i].Normal.Y < walkable)
                    continue;

                if (groundHits[i].Distance < nearest)
                    nearest = groundHits[i].Distance;
            }

            if (nearest == float.MaxValue)
                return;

            // On a slope the capsule rests on the SIDE of its lower sphere,
            // so this reads too deep. That is the safe direction: the sweep
            // stops at the first contact, it never pushes through a surface.
            float gap = nearest - toFeet;
            if (gap > 0f)
                MoveBody(UMath.Mul(UMath.Down, gap));

            touchingGround = true;
        }

        /// <summary>Remembers a move the world refused, so the next TryStepUp may measure
        /// a ledge it would otherwise have waved through. Compares what was asked for
        /// against what the sweep actually did.</summary>
        void UpdateWedged(Vector3 before, float dt)
        {
            Vector3 wanted = UMath.Mul(new Vector3(velocity.X, 0f, velocity.Z), dt);
            float asked = UMath.Magnitude(wanted);
            if (asked < 0.0001f)
            {
                wedged = false;
                return;
            }

            Vector3 moved = UMath.Sub(position, before);
            moved.Y = 0f;

            // A quarter of what was asked: sliding along a wall still makes
            // progress, a capsule stuck on an edge makes almost none.
            wedged = UMath.Magnitude(moved) < asked * 0.25f;
        }

        // A capsule caught in a shaft narrower than itself on steep ground
        // reads steep forever, slides nowhere and no key frees it. Only that:
        // steep for a quarter second, refused, and still this tick.
        const float JamSteepTime = 0.25f;
        const float JamSpeed = 0.4f;
        const float JamLiftStep = 0.1f;
        const int JamLifts = 8;

        // Downhill first, then turning away from it to either side in turn.
        static readonly Vector2[] JamTurns =
        {
            new Vector2(1f, 0f), new Vector2(0.70710677f, 0.70710677f), new Vector2(0.70710677f, -0.70710677f),
            new Vector2(0f, 1f), new Vector2(0f, -1f),
            new Vector2(-0.70710677f, 0.70710677f), new Vector2(-0.70710677f, -0.70710677f), new Vector2(-1f, 0f),
        };

        bool Jammed() => onSteepGround && !grounded && wedged
                      && steepTime >= JamSteepTime && lastStepSpeed < JamSpeed;

        // Caught on an edge of a hollow shell (Volcano) without touching ground: the fall speed grows while the
        // body sinks a few centimetres a tick, until it slips through (a chain then holds it inside). A fall of
        // over 5 m/s that covers less than a quarter of its way down is never a real one.
        const float JamFall = 5f;

        bool CaughtFalling(Vector3 step, float dt)
            => !grounded && !touchingGround && velocity.Y < -JamFall && step.Y > velocity.Y * dt * 0.25f;

        /// <summary>Lifts the jammed capsule to the nearest pose where it fits whole: 0,1
        /// to 0,8 m up and 0,3 or 0,6 m aside, in eight directions, downhill first. Never
        /// straight up: the body would fall back into the same groove. Speed goes, the
        /// fall from there is an ordinary one. Nothing fits, nothing moves.</summary>
        void EscapeJam()
        {
            Vector3 n = new Vector3(groundNormal.X, 0f, groundNormal.Z);
            float nl = UMath.Magnitude(n);
            n = nl > 0.01f ? UMath.Mul(n, 1f / nl) : UMath.Rotate(rotation, UMath.Forward);
            var p = new Vector3(-n.Z, 0f, n.X);

            for (int lift = 1; lift <= JamLifts; lift++)
            {
                float up = lift * JamLiftStep;
                for (int reach = 1; reach <= 2; reach++)
                {
                    float side = reach * 0.3f;
                    for (int d = 0; d < JamTurns.Length; d++)
                    {
                        Vector3 dir = UMath.Add(UMath.Mul(n, JamTurns[d].X), UMath.Mul(p, JamTurns[d].Y));
                        Vector3 to = UMath.Add(position, UMath.Add(UMath.Mul(dir, side), UMath.Mul(UMath.Up, up)));
                        if (!Fits(to) || !Reaches(to))
                            continue;
                        position = to;
                        velocity = Vector3.Zero;
                        knock = Vector3.Zero;
                        return;
                    }
                }
            }
        }

        /// <summary>Is the way from the body's centre to the same point at <paramref name="at"/>
        /// open? Fits alone passed a pose inside the mountain, whose collision is a hollow triangle
        /// shell (Luca fell through there); the ray crosses that shell.</summary>
        bool Reaches(Vector3 at)
        {
            Vector3 from = UMath.Add(position, UMath.Mul(UMath.Up, CenterY));
            Vector3 way = UMath.Sub(at, position);
            float length = UMath.Magnitude(way);
            return !world.Raycast(from, UMath.Mul(way, 1f / length), length, WorldMask, out _);
        }

        /// <summary>Does the current shape fit whole, at full radius, at this position?</summary>
        bool Fits(Vector3 at)
        {
            float radius = BodyRadius;
            Vector3 feet = UMath.Add(at, UMath.Mul(UMath.Up, CenterY - currentHeight * 0.5f));
            Vector3 bottom = UMath.Add(feet, UMath.Mul(UMath.Up, radius));
            Vector3 top = UMath.Add(feet, UMath.Mul(UMath.Up, currentHeight - radius));
            return world.OverlapCapsule(bottom, top, radius, WorldMask, headroomHits) == 0;
        }

        /// <summary>
        /// Does the standing capsule fit at the current position? The body's
        /// own hull sits on a masked-out layer, so it never shows up here.
        /// </summary>
        bool HasHeadroom()
        {
            float radius = BodyRadius;
            Vector3 feet = UMath.Add(position,
                UMath.Mul(UMath.Up, CenterY - currentHeight * 0.5f));

            Vector3 bottom = UMath.Add(feet, UMath.Mul(UMath.Up, radius));
            Vector3 top = UMath.Add(feet, UMath.Mul(UMath.Up, StandHeight - radius));

            // Slightly smaller radius, otherwise the check grazes walls the
            // player is currently running along.
            int count = world.OverlapCapsule(bottom, top, radius * 0.95f,
                                             HeadroomWorldMask, headroomHits);

            return count == 0;
        }

        /// <summary>Reads the surface under the feet into groundNormal and groundAngle.
        /// Returns false when nothing was found, which the caller must not confuse with
        /// flat ground. Thin on purpose: a sphere as wide as the body would catch the
        /// riser of the stair in front of the player.</summary>
        bool ProbeGround()
        {
            // What the last sweep actually touched comes first. On a slope
            // the capsule rests on the SIDE of its lower sphere, so the
            // surface sits radius * (1/cos a - 1) below the body axis - 0.30 m
            // at 55 degrees - where no cast from the axis reaches.
            if (hasContactNormal)
            {
                groundNormal = contactNormal;
                groundAngle = UMath.Angle(groundNormal, UMath.Up);
                return true;
            }

            // A quarter of the body radius stays well clear of anything the
            // player is standing against, and the cast length follows it so
            // the sphere still reaches below the feet.
            float probeRadius = BodyRadius * 0.25f;
            Vector3 origin = UMath.Add(position, UMath.Mul(UMath.Up, CenterY));

            float distance = currentHeight * 0.5f - probeRadius
                           + SkinWidth + GroundProbeExtra;

            int count = world.SphereCastAll(
                origin, probeRadius, UMath.Down, distance, WorldMask, groundHits);

            groundNormal = UMath.Up;
            groundAngle = 0f;
            float nearest = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                // Walls and overhangs are not ground. Without this a vertical
                // face reads as 90 degrees and triggers the slide.
                if (groundHits[i].Normal.Y <= 0f)
                    continue;

                if (groundHits[i].Distance >= nearest)
                    continue;

                nearest = groundHits[i].Distance;
                groundNormal = groundHits[i].Normal;
            }

            if (nearest == float.MaxValue)
                return false;

            groundAngle = UMath.Angle(groundNormal, UMath.Up);
            return true;
        }

        Vector3 EyeLocalPosition(float eyeHeightAboveFeet)
            => new Vector3(0f, eyeHeightAboveFeet - StandHeight * 0.5f, 0f);

        Vector3 CurrentEyeWorldPosition()
            => UMath.Add(position, UMath.Rotate(rotation, eyeLocal));

        Vector3 CurrentBodyCenter()
            => UMath.Add(position, UMath.Mul(UMath.Up, CenterY));
    }
}
