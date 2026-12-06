using System;
using System.Collections.Generic;
using KotH.Shared.Combat;
using KotH.Shared.Mathematics;
using KotH.Shared.Net;
using KotH.Shared.Physics;
using KotH.Shared.Player;
using KotH.Shared.Simulation;
using Stride.Animations;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Core.Threading;
using Stride.Engine;
using Stride.Particles.Components;
using Stride.Rendering;

namespace KotH.Client.Player
{
    /// <summary>Interpolates every player body in one update spread across worker threads; each
    /// visual is its own root entity, so the 40 Hz snap never shows. Plays the figure's clips by
    /// weight, swings the leaves, the cane's leaf and the mouth on springs, and the cane on every
    /// swing (ArmSwing); the blaster in PlayerVisualSystem.Blaster.cs.</summary>
    [DataContract("KotH.PlayerVisualSystem")]
    public sealed partial class PlayerVisualSystem : SyncScript
    {
        readonly List<Entity> visuals = new List<Entity>();

        /// <summary>The figures' root entities, centred on their bodies.</summary>
        public IReadOnlyList<Entity> Figures => visuals;

        /// <summary>The look figure i (as in Figures) was registered with.</summary>
        public FigureLook LookOf(int i) => figures[i].Colors;

        /// <summary>Up to into.Length shown figures nearest to a point, nearest first, as indices into Figures;
        /// caught and free ones (hidden) not among them. For what takes only so many (grass, light capsules).</summary>
        public int Nearest(Vector3 from, int[] into)
        {
            if (nearDistance.Length < into.Length)
                nearDistance = new float[into.Length];
            int n = 0;
            for (int i = 0; i < visuals.Count; i++)
            {
                if (figures[i].Body is { IsOut: true })
                    continue;
                float d = Vector3.DistanceSquared(visuals[i].Transform.Position, from);
                int k = n;
                if (k == into.Length)
                {
                    if (into.Length == 0 || d >= nearDistance[k - 1])
                        continue;
                    k--;
                }
                else
                    n++;
                for (; k > 0 && nearDistance[k - 1] > d; k--)
                    (into[k], nearDistance[k]) = (into[k - 1], nearDistance[k - 1]);
                (into[k], nearDistance[k]) = (i, d);
            }
            return n;
        }

        float[] nearDistance = new float[16];
        readonly List<PlayerMotor> motors = new List<PlayerMotor>();

        // The rotations of the last two ticks per body: the motor keeps only
        // the latest, and a figure turning in third person would show the
        // 40 Hz steps. Presentation only, nothing goes back to the motor.
        readonly List<Quaternion> fromRotations = new List<Quaternion>();
        readonly List<Quaternion> toRotations = new List<Quaternion>();
        int seenTick = -1;

        /// <userdoc>Shortest pause in seconds between two blinks of a figure; each pause is random between shortest and longest.</userdoc>
        [Display("Blink pause min", "Animation")] public float BlinkMin = 2f;

        /// <userdoc>Longest pause in seconds between two blinks of a figure.</userdoc>
        [Display("Blink pause max", "Animation")] public float BlinkMax = 10f;

        /// <userdoc>How long a blink takes, closed and open again.</userdoc>
        [Display("Blink duration", "Animation")] public float BlinkSeconds = 0.15f;

        /// <userdoc>Blend time between idle, walk, run, crouch, slide and rest pose.</userdoc>
        [Display("Blend", "Animation")] public float BlendSeconds = 0.25f;

        /// <userdoc>Steps per second at walk speed; the feet slip a little if this is lower than the speed asks for.</userdoc>
        [Display("Walk steps", "Animation")] public float WalkSteps = 3.5f;

        /// <userdoc>Steps per second at sprint speed.</userdoc>
        [Display("Run steps", "Animation")] public float RunSteps = 6f;

        /// <userdoc>Steps per second when crouch walking.</userdoc>
        [Display("Crouch steps", "Animation")] public float CrouchSteps = 3f;

        /// <userdoc>Height of the figure crouched and sliding, as a share of the pose (1 = unsquashed). Head and cap reach past the hull; hits there do not count.</userdoc>
        [Display("Crouch height", "Animation")] public float CrouchSquash = 0.75f;

        /// <userdoc>Width of the figure crouched and sliding (1 = as standing). Narrower makes the squashed figure look less flat.</userdoc>
        [Display("Crouch width", "Animation")] public float CrouchWidth = 0.9f;

        /// <userdoc>How far the mouth opens and closes with the breath (0.1 = by 10 % of its height).</userdoc>
        [Display("Mouth", "Animation")] public float MouthBreath = 0.12f;

        /// <userdoc>How long the figure squashes after landing, in seconds; every landing equally strong.</userdoc>
        [Display("Land squash", "Animation")] public float LandSeconds = 0.3f;

        /// <userdoc>How deep it squashes (1 = fully into the landing pose).</userdoc>
        [Display("Land strength", "Animation")] public float LandStrength = 1f;

        /// <userdoc>How long the kick into the air on the double jump takes, in seconds.</userdoc>
        [Display("Double jump kick", "Animation")] public float KickSeconds = 0.35f;

        /// <userdoc>How far the skirt leaves blow back at sprint speed, in degrees; slower accordingly less, standing not at all.</userdoc>
        [Display("Swing", "Leaves")] public float LeafSwing = 60f;

        /// <userdoc>Share the collar blows along with (1 = as strong as the skirt).</userdoc>
        [Display("Collar", "Leaves")] public float CollarShare = 0.45f;

        /// <userdoc>Flutter of the leaves at sprint speed, in degrees.</userdoc>
        [Display("Flutter", "Leaves")] public float LeafFlutter = 10f;

        /// <userdoc>How far the skirt lifts outwards when falling, in degrees.</userdoc>
        [Display("Fall lift", "Leaves")] public float LeafLift = 40f;

        /// <userdoc>How much turning drags the leaves: this many metres from the body the turn acts like headwind.</userdoc>
        [Display("Turn wind", "Leaves")] public float TurnRadius = 1f;

        /// <userdoc>Pace of the first person arms relative to the figure: 0.5 = half as many arm swings as steps, half as fast breathing.</userdoc>
        [Display("Arms pace", "First person arms")] public float ArmsPace = 0.5f;

        /// <userdoc>How far hands and cane sway at rest in first person, in centimetres (like the body standing).</userdoc>
        [Display("Arms sway", "First person arms")] public float ArmsSway = 0.6f;

        /// <userdoc>Seconds for one back and forth of the arms' sway.</userdoc>
        [Display("Sway period", "First person arms")] public float ArmsSwayPeriod = 4f;

        /// <userdoc>Particle effect starting at the figure's feet on the double jump.</userdoc>
        [Display("Double jump spores", "Effects")] public Prefab SporeBurst;

        /// <userdoc>Particle effect starting where the swing hits the figure, bursting away from the attacker.</userdoc>
        [Display("Hit particles", "Effects")] public Prefab HitSparkles;

        /// <userdoc>How far the head follows the view up and down (1 = fully).</userdoc>
        [Display("Head follows view", "Animation")] public float HeadFollow = 0.5f;

        /// <userdoc>Strongest head tilt in degrees.</userdoc>
        [Display("Max head tilt", "Animation")] public float HeadMaxDegrees = 40f;

        /// <userdoc>How far the torso tilts away from the swing when the figure is hit, in degrees. The direction follows the swing in eight steps: front to back, back to front, side to side and diagonally between.</userdoc>
        [Display("Torso", "Hit")] public float HitLeanDegrees = 12f;

        /// <userdoc>How far the head additionally tilts away from the swing on a hit, in degrees.</userdoc>
        [Display("Head", "Hit")] public float HitHeadDegrees = 10f;

        /// <userdoc>How fast the hit reaches full deflection, in seconds.</userdoc>
        [Display("Rise", "Hit")] public float HitRiseSeconds = 0.06f;

        /// <userdoc>How long it then takes back into the pose, in seconds.</userdoc>
        [Display("Settle", "Hit")] public float HitSettleSeconds = 0.4f;

        /// <userdoc>Share of swings that wind up top right and strike down left; the rest go from bottom left to top right.</userdoc>
        [Display("Share from above", "Swing")] public float SwingDownShare = 0.75f;

        /// <userdoc>How long the figure winds up, in seconds. The hit already counts on the click.</userdoc>
        [Display("Wind-up", "Swing")] public float SwingWindupSeconds = 0.08f;

        /// <userdoc>How long it strikes through with the cane, in seconds; it speeds up meanwhile.</userdoc>
        [Display("Strike", "Swing")] public float SwingStrikeSeconds = 0.14f;

        /// <userdoc>How long the arm stays at the end of the swing, in seconds.</userdoc>
        [Display("Follow-through", "Swing")] public float SwingFollowSeconds = 0.075f;

        /// <userdoc>How long it takes back into the pose, in seconds.</userdoc>
        [Display("Back", "Swing")] public float SwingBackSeconds = 0.335f;

        /// <userdoc>How different the swings are: wind-up point, end point, arc, pace and torso scatter (0 = all alike, 1 = normal).</userdoc>
        [Display("Variation", "Swing")] public float SwingVariation = 1f;

        /// <userdoc>How far the torso turns along when winding up and striking, in degrees; the head stays with the view.</userdoc>
        [Display("Torso", "Swing")] public float SwingTorsoDegrees = 5f;

        /// <userdoc>How far the torso bends forward when striking, in degrees.</userdoc>
        [Display("Bend", "Swing")] public float SwingBendDegrees = 2f;

        /// <userdoc>Share of the torso turn applied to the first person arms.</userdoc>
        [Display("Torso first person", "Swing")] public float SwingArmsTorsoShare = 0.5f;

        /// <userdoc>When the figure swings sideways (third person), torso and head turn smoothly up to this many degrees to the target, the legs stay; beyond it the whole body turns.</userdoc>
        [Display("Max turn to target", "Swing")] public float SwingTurnDegrees = 60f;

        /// <userdoc>The torso's share of this turn; the head turns the rest.</userdoc>
        [Display("Torso turn share", "Swing")] public float SwingTurnTorsoShare = 0.5f;

        /// <userdoc>How smoothly the figure turns to the target: about two thirds within this time (seconds).</userdoc>
        [Display("Turn in", "Swing")] public float SwingTurnSeconds = 0.06f;

        /// <userdoc>How long it turns back to the running direction after the swing, in seconds.</userdoc>
        [Display("Turn back", "Swing")] public float SwingTurnBackSeconds = 0.3f;

        /// <userdoc>Standing, only the head turns with the view, up to this many degrees aside; beyond it the body is pulled along.</userdoc>
        [Display("Max head turn", "Animation")] public float HeadTurnDegrees = 40f;

        /// <userdoc>Moving, the body turns after the view, about two thirds within this time (seconds).</userdoc>
        [Display("Body follows view", "Animation")] public float BodyFollowSeconds = 0.15f;

        /// <userdoc>How far the whole figure leans into speeding up, braking and curves, in degrees per m/s² (ground acceleration is 50). 0 = no lean.</userdoc>
        [Display("Lean", "Motion")] public float LeanPerAcceleration = 0.12f;

        /// <userdoc>Strongest lean in degrees.</userdoc>
        [Display("Max lean", "Motion")] public float LeanMaxDegrees = 8f;

        /// <userdoc>How far the head lags behind the body's speed changes and nods on landing, in degrees per m/s². 0 = no lag.</userdoc>
        [Display("Head lag", "Motion")] public float HeadLagPerAcceleration = 0.1f;

        /// <userdoc>Strongest head lag in degrees.</userdoc>
        [Display("Max head lag", "Motion")] public float HeadLagMaxDegrees = 10f;

        /// <summary>Clip names in every visual's AnimationComponent: idle, rest, walking
        /// and running forward, back, left and right, then crouched still, crouched
        /// walking, the slide, falling, the landing's give, rising after a jump and the
        /// kick of the double jump, the dash's wind-up and its blow, climbing a ladder.</summary>
        public static readonly string[] Clips =
            { "Idle", "Rest", "WalkF", "WalkB", "WalkL", "WalkR", "RunF", "RunB", "RunL", "RunR",
              "Crouch", "CrouchWalk", "Slide", "Fall", "Land", "Jump", "SkyWalk", "SlamRaise", "SlamSmash", "Climb" };
        const int IdleIndex = 0, RestIndex = 1, WalkIndex = 2, RunIndex = 6;
        const int CrouchIndex = 10, CrouchWalkIndex = 11, SlideIndex = 12, FallIndex = 13, LandIndex = 14;
        const int JumpIndex = 15, KickIndex = 16, RaiseIndex = 17, SmashIndex = 18, ClimbIndex = 19;

        /// <summary>Clip names of the first-person arms: still, walking, running, the dash's wind-up and
        /// blow, climbing a ladder.</summary>
        public static readonly string[] ArmClips = { "Idle", "Walk", "Run", "SlamRaise", "SlamSmash", "Climb" };
        const int ArmGaits = 3, ArmClimbIndex = 5;
        // Metres climbed per cycle of the Climb clips: each hand takes two rungs (0.3 m apart).
        const float ClimbCycleMetres = 1.2f;

        // How fast the body turns to a ladder's wall when it catches it.
        const float ClimbTurnSeconds = 0.08f;

        // A landing only counts after this long in the air: stepping down a
        // stair or snapping to the ground does not give at the knees.
        const float LandMinAir = 0.15f;
        const float LandAttack = 0.06f, KickAttack = 0.05f;
        // A jump in the air shows as a sudden climb; gravity alone only slows it.
        const float KickBoost = 3f;
        // Leaving the ground this fast upwards was a jump, not a step off an edge.
        const float JumpSpeed = 3f;

        // Lids open: shrunk to their pivot, as no triangle at all.
        const float Hidden = 1e-4f;
        static readonly string[] LidBones = { "Lid.L", "Lid.R" };
        const string LookBone = "Look";
        const string MouthBone = "Mouth";
        const string RecoilBone = "Recoil";
        const string LeanBone = "Lean";
        // Lean and head lag springs, a little under critical: a stop sways back once.
        const float LeanSpring = 80f, LeanDamping = 12f, HeadSpring = 120f, HeadDamping = 10f;

        // Leaf bones from .work/rig/rig.py, evenly round the body from the
        // front to the right: six on the skirt, four on the collar.
        const int SkirtLeaves = 6, CollarLeaves = 4;
        // A spring a little under critical: stopping swings the leaves past.
        const float LeafSpring = 150f, LeafDamping = 14f;
        // The leaf of the held cane and its tip, see .work/rig/bamboo.py.
        const string HeldLeafBone = "Leaf", HeldLeafTip = "LeafTip";

        readonly List<Figure> figures = new List<Figure>();

        /// <summary>A figure did something to be heard: what, whose body, where it is shown, and how much (FigureSound).</summary>
        public event Action<FigureSound, PlayerMotor, Vector3, float> Sounded;

        // The first-person arms of the own body, null without.
        AnimationComponent arms;
        PlayerMotor armsMotor;
        HeldLeaf armsLeaf;
        Gun armsGun;
        ModelComponent armsModel;
        MeleeAttack armsMelee;
        int armsNetId, forcedSwing;
        ArmSwing armsSwing = new ArmSwing();
        PlayingAnimation[] armPlays;
        readonly float[] armWeights = new float[ArmClips.Length];
        float armPhase, lastStepPhase, armSwayClock, armsGive;
        TransformComponent armsTransform;
        Vector3 armsRest;
        readonly Random random = new Random();

        sealed class Figure
        {
            public AnimationComponent Animation;
            public ModelComponent Model;
            public PlayingAnimation[] Plays;
            public readonly float[] Weights = new float[Clips.Length];
            public readonly float[] WeightRates = new float[Clips.Length];
            public SimulationBody Body;
            public PlayerMotor Motor;
            public TransformComponent Transform;
            public float Phase, BlinkClock, BlinkWait, ClimbPhase;
            public float AirTime, LandAge = float.MaxValue, KickAge = float.MaxValue, LastClimb, Peak;
            public int SwingsHeard, SeenPlaced = -1;
            public int[] Lids;
            public int Look = -2, Mouth = -2, Recoil = -2, Lean = -2;
            public DamagePercent Damage;
            public int SeenHit = int.MinValue;
            public float HitAge = float.MaxValue;
            public Vector3 HitAxis = Vector3.UnitX;
            public Quaternion HitHead = Quaternion.Identity;
            public int[] Leaves;
            public Vector2[] LeafBend, LeafRate;
            public float LeafClock, Yaw, Spin, MouthClock;
            public bool HasYaw, Kicked, HasBody, WasSliding, WasSlamming, Placed;
            // Lean and head lag: tilts as rotation vectors (radians, X right, Y back) on springs.
            public Vector2 LeanBend, LeanRate, HeadBend, HeadRate;
            public Vector3 LastVelocity;
            public float BodyYaw, HeadYaw;
            // The turn to a swing's aim: the shown view, the aim and the torso's
            // part of the head turn; a ramp from 0 to 1 while the swing lasts.
            public float View, TwistAim, TwistRamp, TorsoYaw, TwistAge = float.MaxValue;
            public int TwistSeen;
            public bool TwistWatching;
            public Vector3 ShownAt;
            public Entity Spores, Sparkles, Trail;
            public ParticleSystemComponent TrailParticles;
            public HeldLeaf Held;
            public Gun Gun;
            public MeleeAttack Melee;
            public Dash Dash;
            public float HeadPitch; // showcase figures only, radians
            public FigureLook Colors = FigureLook.Default;
            public int SeenSlam;
            public bool Slammed;   // a dash landed in this flight, its impact already sounded
            public float SeenJump; // the motor's SinceGroundJump last frame
            public bool SeenDoubled; // the motor's DoubleJumped last frame
            public Entity[] Shards;
            public Entity Ripples;
            public bool Wet;       // wading in water, as of the last frame (Wade)
            public float Splash;   // metres fallen into the water by a landing, for Wade's rings (0: none)
            public readonly ArmSwing Swing = new ArmSwing();
            public readonly SlamPose Slam = new SlamPose();
        }

        /// <summary>The leaf on a held object; its bend is a rotation vector.</summary>
        sealed class HeldLeaf
        {
            public ModelComponent Model;
            public int Node = -2;
            // Its place on the grip bone as attached, before a swing tips it.
            public Vector3 GripAt;
            public Quaternion GripTurn;
            public bool HasGrip;
            public Vector3 Along, Last, Velocity, Bend, Rate;
            public bool HasLast;
            public float Clock;
        }

        /// <summary>The object visual holds by this name (GameRoot.AttachHeld), null without.</summary>
        static HeldLeaf FindHeld(Entity visual, string name)
        {
            foreach (TransformComponent child in visual.Transform.Children)
                if (child.Entity.Name == name && child.Entity.Get<ModelNodeLinkComponent>() != null &&
                    child.Entity.Get<ModelComponent>() is { } model)
                    return new HeldLeaf { Model = model };
            return null;
        }

        public PlayerVisualSystem()
        {
            // After the driver, before nothing in particular.
            Priority = 500;
        }

        /// <summary>
        /// Shows motor through visual, a model in true size for a standing
        /// body, origin at the body centre, facing -Z, in the player's colours.
        /// </summary>
        public void Register(Entity visual, PlayerMotor motor, FigureLook look)
        {
            FigureColors.Apply(visual.Get<ModelComponent>(), look);
            visuals.Add(visual);
            motors.Add(motor);
            fromRotations.Add(motor.Rotation);
            toRotations.Add(motor.Rotation);
            var figure = new Figure
            {
                Animation = visual.Get<AnimationComponent>(),
                Model = visual.Get<ModelComponent>(),
                Body = motor.Entity.Get<SimulationBody>(),
                Motor = motor,
                Transform = visual.Transform,
                // Figures side by side never blink together.
                BlinkWait = BlinkPause(),
                MouthClock = (float)random.NextDouble() * 30f,
                Held = FindHeld(visual, CaneEntity),
                Gun = FindGun(visual, motor, look),
                Colors = look,
                Melee = motor.Entity.Get<MeleeAttack>(),
                Dash = motor.Entity.Get<Dash>(),
                SeenSlam = motor.Entity.Get<Dash>()?.LastSlamTick ?? 0,
                SeenJump = motor.SinceGroundJump,
                SeenDoubled = motor.DoubleJumped,
            };
            figures.Add(figure);
            MakeAsleep(figure);
        }

        /// <summary>The first-person arms play in step with motor's figure.</summary>
        public void RegisterArms(Entity visual, PlayerMotor motor, FigureLook look)
        {
            FigureColors.Apply(visual.Get<ModelComponent>(), look);
            arms = visual.Get<AnimationComponent>();
            armsTransform = visual.Transform;
            armsRest = visual.Transform.Position;
            armsMotor = motor;
            armsLeaf = FindHeld(visual, CaneEntity);
            armsGun = FindGun(visual, motor, look);
            armsModel = visual.Get<ModelComponent>();
            armsMelee = motor.Entity.Get<MeleeAttack>();
            armsBlaster = motor.Entity.Get<Blaster>();
            armsDash = motor.Entity.Get<Dash>();
            armsNetId = motor.Entity.Get<SimulationBody>()?.NetId ?? 0;
            armPlays = null;
            armsSwing = new ArmSwing();
            Array.Clear(armWeights);
        }

        public void UnregisterArms()
        {
            arms = null;
            armsTransform = null;
            armsMotor = null;
            armsLeaf = null;
            armsGun = null;
            armsModel = null;
            armsMelee = null;
            armsBlaster = null;
            armsDash = null;
        }

        /// <summary>
        /// Every figure takes a hit now, for KOTH_SHOT_HIT: from fromDegrees
        /// round its shown body, 0 the front, 90 the right, 180 behind.
        /// </summary>
        public void HitAll(float fromDegrees)
        {
            float a = MathUtil.DegreesToRadians(fromDegrees);
            foreach (Figure f in figures)
                if (f.Body?.Entity.Get<DamagePercent>() is { } damage)
                {
                    // The push points from the attacker through the body.
                    var away = new Vector3(-MathF.Sin(a), 0f, MathF.Cos(a));
                    damage.LastHitAway = Vector3.Transform(away, Quaternion.RotationY(f.BodyYaw));
                    // Struck at the cap's rim on that side.
                    damage.LastHitAt = new Vector3(0f, 0.4f * f.Motor.StandHeight, 0f) -
                                       Vector3.Normalize(damage.LastHitAway) * f.Motor.Radius;
                    damage.LastHitTick++;
                }
        }

        /// <summary>
        /// Every figure swings now, for KOTH_SHOT_STRIKE: only shown, the
        /// simulation knows nothing of it. Each call draws other swings.
        /// </summary>
        public void SwingAll()
        {
            forcedSwing++;
            SwingSettings settings = Swing();
            foreach (Figure f in figures)
                f.Swing.Force(f.Model?.Skeleton, f.Body?.NetId ?? 0, forcedSwing, settings, SwingPath.Figure);
            if (armsModel != null)
                armsSwing.Force(armsModel.Skeleton, armsNetId, forcedSwing, settings, SwingPath.Arms);
        }

        SwingSettings Swing() => new SwingSettings
        {
            Windup = SwingWindupSeconds, Strike = SwingStrikeSeconds, Follow = SwingFollowSeconds,
            Back = SwingBackSeconds, DownShare = SwingDownShare, Variation = SwingVariation,
            TorsoDegrees = SwingTorsoDegrees, BendDegrees = SwingBendDegrees,
        };

        /// <summary>Every figure blinks now, for KOTH_SHOT_BLINK.</summary>
        public void BlinkAll()
        {
            foreach (Figure f in figures)
                f.BlinkClock = f.BlinkWait;
        }

        public void Unregister(Entity visual)
        {
            int i = visuals.IndexOf(visual);
            if (i < 0)
                return;
            visuals.RemoveAt(i);
            motors.RemoveAt(i);
            fromRotations.RemoveAt(i);
            toRotations.RemoveAt(i);
            if (figures[i].Spores is { } spores)
                spores.Scene?.Entities.Remove(spores);
            if (figures[i].Sparkles is { } sparkles)
                sparkles.Scene?.Entities.Remove(sparkles);
            if (figures[i].Trail is { } trail)
                trail.Scene?.Entities.Remove(trail);
            DropGun(figures[i].Gun);
            DropShards(figures[i].Shards);
            DropRipples(figures[i].Ripples);
            figures.RemoveAt(i);
        }

        public override void Update()
        {
            if (showcases.Count > 0)
                Showcase((float)Game.UpdateTime.Elapsed.TotalSeconds);
            int count = visuals.Count;
            if (count == 0)
                return;

            float alpha = TickInterpolation.Alpha;

            // Several ticks in one frame start from the last shown rotation,
            // as near as this gets to the tick before without asking the motor.
            int tick = Services.GetService<SimulationSystem>()?.CurrentTick ?? 0;
            if (tick != seenTick)
            {
                seenTick = tick;
                for (int i = 0; i < count; i++)
                {
                    fromRotations[i] = toRotations[i];
                    toRotations[i] = motors[i].Rotation;
                }
            }

            // Every body writes only its own transform, so the bodies split
            // freely; nothing is read back from a transform.
            Dispatcher.For(0, count, i =>
            {
                PlayerMotor motor = motors[i];
                TransformComponent t = visuals[i].Transform;
                t.Position = UMath.Lerp(motor.PreviousBodyCenter, motor.BodyCenter, alpha);
                t.Rotation = Quaternion.Slerp(fromRotations[i], toRotations[i], alpha);
            });

            float dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
            for (int i = 0; i < count; i++)
                Animate(figures[i], motors[i], visuals[i].Transform, dt, alpha);
            if (armsLeaf != null && armsMotor != null)
                Sway(armsLeaf, armsMotor, dt);
            if (armsModel?.Skeleton is { } armsSkeleton)
            {
                // The own swing in front of the eye, with less of the torso; the arms
                // hang from the camera, so the view is straight ahead.
                if (armsGun != null)
                    HoldGun(armsGun, armsSwing, HoldPath.Arms, -Vector3.UnitZ, armsGive, dt);
                armsSwing.Update(armsSkeleton, armsMelee, armsNetId, Swing(), SwingPath.Arms, dt);
                if (armsGun != null)
                    ShowGun(armsGun, armsSwing, dt);
                if (armsSwing.RecoilNode >= 0)
                    armsSkeleton.NodeTransformations[armsSwing.RecoilNode].Transform.Rotation =
                        Quaternion.Slerp(Quaternion.Identity, armsSwing.Torso, SwingArmsTorsoShare);
            }
        }

        /// <summary>How far the feet go below the capsule: always its skin (the capsule floats by it), on
        /// a slope also the gap the sphere's flank leaves under the axis, radius * (1/cos a - 1), when a ray
        /// down the axis finds the ground there; an edge or step (nothing that near) keeps the skin.</summary>
        static float Sink(PlayerMotor motor, Vector3 center)
        {
            float skin = motor.SkinWidth;
            float angle = motor.GroundAngle;
            if (!motor.IsGrounded || angle < 1f)
                return skin;
            float flank = motor.Radius * (1f / MathF.Cos(MathUtil.DegreesToRadians(angle)) - 1f);
            float bottom = 0.5f * motor.Height;
            if (!motor.World.Raycast(center, -Vector3.UnitY, bottom + skin + flank + 0.01f, WorldQueries.WorldMask, out QueryHit hit))
                return skin;
            return MathF.Max(skin, hit.Distance - bottom);
        }

        void Animate(Figure f, PlayerMotor motor, TransformComponent t, float dt, float alpha)
        {
            Turn(f, motor, t, dt);
            Lean(f, motor, dt);
            if (f.Animation != null)
                Blend(f, motor, dt);
            // Crouched the figure is squashed a little and narrower, feet kept
            // on the collider's floor; head and cap stand above the collider
            // (Luca's choice, nicer proportions than fitting it).
            // In a dash it falls squashed, as fully crouched.
            float crouched = motor.IsSlamming ? 1f : Crouched(motor);
            float scale = 1f - (1f - CrouchSquash) * crouched;
            float width = 1f - (1f - CrouchWidth) * crouched;
            float sink = Sink(motor, t.Position);
            if (f.Kicked)
                Spores(f, t.Position - new Vector3(0f, 0.5f * motor.Height + sink, 0f));
            Slam(f);
            Wade(f, motor, t.Position);
            t.Scale = f.Body is { IsOut: true } ? new Vector3(Hidden) : new Vector3(width, scale, width);
            t.Position.Y += 0.5f * (motor.StandHeight * scale - motor.Height) - sink;
            Trail(f, t.Position);
            Blink(f, dt);
            Breathe(f, dt);
            if (f.Gun != null && f.Body != null)
            {
                // The view in the chest's frame: the head's turn less the torso's, and the pitch.
                float pitch = f.Body.PreviousLookPitch + (f.Body.LookPitch - f.Body.PreviousLookPitch) * alpha;
                Vector3 aim = Vector3.Transform(-Vector3.UnitZ, Quaternion.RotationYawPitchRoll(
                    f.HeadYaw - f.TorsoYaw, MathUtil.DegreesToRadians(pitch), 0f));
                bool watching = f.Gun.Watching;
                int kicks = f.Gun.SeenKick;
                HoldGun(f.Gun, f.Swing, HoldPath.Figure, aim, f.Slam.Raise + f.Slam.Smash, dt);
                if (watching && f.Gun.SeenKick != kicks)
                    Sound(f, FigureSound.Shot, 1f);
            }
            f.Swing.Update(f.Model?.Skeleton, f.Melee, f.Body?.NetId ?? 0, Swing(), SwingPath.Figure, dt);
            if (f.Swing.Started != f.SwingsHeard)
            {
                f.SwingsHeard = f.Swing.Started;
                Sound(f, FigureSound.Swing, 1f);
            }
            Hit(f, dt);
            LookUpDown(f, alpha);
            Leaves(f, motor, t, dt);
            if (f.Held != null)
            {
                Tip(f.Held, f.Swing.CaneTip);
                Sway(f.Held, motor, dt);
            }
            if (f.Gun != null)
            {
                ShowGun(f.Gun, f.Swing, dt);
                // The own shots leave the gun the eye sees: the arms' in first person.
                bool own = armsGun != null && armsMotor == motor &&
                           motor.Entity.Get<PlayerInputReader>() is { ThirdPerson: false };
                Flights(f.Gun, own ? armsGun : f.Gun, alpha);
            }
        }

        /// <summary>The double jump puffs spores from the feet: one effect entity per
        /// figure, made on the first kick and restarted at the feet on every one after.
        /// Its particles live in world space and stay behind.</summary>
        void Spores(Figure f, Vector3 feet)
        {
            f.Kicked = false;
            if (SporeBurst == null)
                return;
            if (f.Spores == null)
            {
                f.Spores = SporeBurst.Instantiate()[0];
                f.Spores.Transform.Position = feet;
                FigureColors.TintSpores(f.Spores, f.Colors);
                Entity.Scene.Entities.Add(f.Spores);
                return;
            }
            f.Spores.Transform.Position = feet;
            Wake(f.Spores);
        }

        /// <summary>Every leaf bone bends its tips with the wind of the motion: back
        /// leaves trail most, a fall lifts the skirt outwards, faster means a little
        /// flutter. Turning moves every leaf sideways as well: its own wind. Bends are
        /// tip offsets in radians, on springs.</summary>
        void Leaves(Figure f, PlayerMotor motor, TransformComponent t, float dt)
        {
            SkeletonUpdater skeleton = f.Model?.Skeleton;
            if (skeleton == null)
                return;
            if (f.Leaves == null)
            {
                f.Leaves = new int[SkirtLeaves + CollarLeaves];
                for (int k = 0; k < f.Leaves.Length; k++)
                {
                    string name = k < SkirtLeaves ? $"Leaf.S{k}" : $"Leaf.C{k - SkirtLeaves}";
                    f.Leaves[k] = Array.FindIndex(skeleton.Nodes, n => n.Name == name);
                }
                f.LeafBend = new Vector2[f.Leaves.Length];
                f.LeafRate = new Vector2[f.Leaves.Length];
                f.LeafClock = (float)random.NextDouble() * 10f;
            }

            // Air against the figure, in its own frame: X right, Z back.
            Vector3 local = Vector3.Transform(motor.Velocity, Quaternion.Invert(t.Rotation));
            var flat = new Vector2(local.X, local.Z);
            float lift = motor.IsOnFeet ? 0f : Math.Clamp(-local.Y / 12f, 0f, 1f);
            dt = MathF.Min(dt, 1f / 30f);
            f.LeafClock += dt;

            // Turn rate of the shown figure about +Y, a little smoothed.
            Vector3 facing = Vector3.Transform(-Vector3.UnitZ, t.Rotation);
            float yaw = MathF.Atan2(-facing.X, -facing.Z);
            float turn = 0f;
            if (f.HasYaw && dt > 0f)
            {
                float step = yaw - f.Yaw;
                step -= MathUtil.TwoPi * MathF.Round(step / MathUtil.TwoPi);
                turn = Math.Clamp(step / dt, -15f, 15f);
            }
            f.Yaw = yaw;
            f.HasYaw = true;
            f.Spin += (turn - f.Spin) * (1f - MathF.Exp(-dt / 0.05f));

            for (int k = 0; k < f.Leaves.Length; k++)
            {
                bool skirt = k < SkirtLeaves;
                int count = skirt ? SkirtLeaves : CollarLeaves;
                int i = skirt ? k : k - SkirtLeaves;
                float a = MathUtil.TwoPi * i / count;
                var outward = new Vector2(MathF.Sin(a), -MathF.Cos(a));
                float share = skirt ? 1f : CollarShare;
                // The leaf's own motion: the body's plus the turn's at its place.
                Vector2 moving = flat + f.Spin * TurnRadius * new Vector2(outward.Y, -outward.X);
                float speed = moving.Length();
                float pace = Math.Clamp(speed / motor.SprintSpeed, 0f, 1f);
                Vector2 heading = speed > 1e-3f ? moving / speed : Vector2.Zero;
                // Downwind leaves stream freely, upwind ones lie against the body.
                float trail = 0.5f + 0.5f * MathF.Max(0f, -Vector2.Dot(outward, heading));
                // Each leaf flutters at its own rate, so they never move as one.
                float w = f.LeafClock * (9f + 1.7f * k);
                float flutter = MathUtil.DegreesToRadians(LeafFlutter) * pace;
                Vector2 target = (-heading * MathUtil.DegreesToRadians(LeafSwing) * pace * trail
                                + outward * (MathUtil.DegreesToRadians(LeafLift) * lift + flutter * MathF.Sin(w))
                                + new Vector2(-outward.Y, outward.X) * flutter * 0.5f * MathF.Sin(1.3f * w + k)) * share;

                f.LeafRate[k] += (LeafSpring * (target - f.LeafBend[k]) - LeafDamping * f.LeafRate[k]) * dt;
                f.LeafBend[k] += f.LeafRate[k] * dt;
                int node = f.Leaves[k];
                if (node < 0)
                    continue;
                // A hanging tip moves along m when turned about down x m.
                Vector2 m = f.LeafBend[k];
                float angle = m.Length();
                Quaternion bend = angle > 1e-5f
                    ? Quaternion.RotationAxis(new Vector3(-m.Y / angle, 0f, m.X / angle), angle)
                    : Quaternion.Identity;
                skeleton.NodeTransformations[node].Transform.Rotation = bend * skeleton.Nodes[node].Transform.Rotation;
            }
        }

        /// <summary>Tips the held object about the grip bone's origin, the point in the fist.</summary>
        static void Tip(HeldLeaf h, Quaternion tip)
        {
            TransformComponent t = h.Model.Entity.Transform;
            if (!h.HasGrip)
            {
                h.GripAt = t.Position;
                h.GripTurn = t.Rotation;
                h.HasGrip = true;
            }
            t.Rotation = h.GripTurn * tip;
            t.Position = Vector3.Transform(h.GripAt, tip);
        }

        /// <summary>The leaf on the held cane swings like the figure's: its tip trails the wind of its
        /// own motion, measured where it grows, so walking, turning and the arm's swing all move it;
        /// faster means a little flutter and a twist. Same springs as the figure's leaves.</summary>
        void Sway(HeldLeaf h, PlayerMotor motor, float dt)
        {
            SkeletonUpdater skeleton = h.Model.Skeleton;
            if (skeleton == null || dt <= 0f)
                return;
            if (h.Node == -2)
            {
                h.Node = Array.FindIndex(skeleton.Nodes, n => n.Name == HeldLeafBone);
                int tip = Array.FindIndex(skeleton.Nodes, n => n.Name == HeldLeafTip);
                if (tip >= 0)
                    h.Along = Vector3.Normalize(skeleton.Nodes[tip].Transform.Position);
                h.Clock = (float)random.NextDouble() * 10f;
            }
            if (h.Node < 0 || h.Along == Vector3.Zero)
                return;
            dt = MathF.Min(dt, 1f / 30f);
            h.Clock += dt;

            // Leaf and cane bones rest unturned, so the model's frame is the
            // leaf's: where it grows, as drawn the frame before.
            ref ModelNodeDefinition rest = ref skeleton.Nodes[h.Node];
            Matrix world = h.Model.Entity.Transform.WorldMatrix;
            Vector3 at = Vector3.TransformCoordinate(rest.Transform.Position, world);
            if (h.HasLast)
            {
                // A respawn or a correction jumps: never faster than twice a sprint.
                Vector3 v = (at - h.Last) / dt;
                float limit = 2f * motor.SprintSpeed;
                if (v.Length() > limit)
                    v *= limit / v.Length();
                h.Velocity += (v - h.Velocity) * (1f - MathF.Exp(-dt / 0.05f));
            }
            h.Last = at;
            h.HasLast = true;

            world.Decompose(out _, out Quaternion turned, out _);
            Vector3 air = Vector3.Transform(-h.Velocity, Quaternion.Invert(turned));
            Vector3 across = air - h.Along * Vector3.Dot(air, h.Along);
            float speed = across.Length();
            float pace = Math.Clamp(speed / motor.SprintSpeed, 0f, 1f);
            // Turning about along x wind moves the tip downwind.
            Vector3 axis = speed > 1e-3f ? Vector3.Cross(h.Along, across / speed) : Vector3.Zero;
            float w = h.Clock * 9f;
            float flutter = MathUtil.DegreesToRadians(LeafFlutter) * pace;
            Vector3 target = axis * (MathUtil.DegreesToRadians(LeafSwing) * pace + flutter * MathF.Sin(w))
                           + h.Along * flutter * 0.8f * MathF.Sin(1.3f * w + 1f);

            h.Rate += (LeafSpring * (target - h.Bend) - LeafDamping * h.Rate) * dt;
            h.Bend += h.Rate * dt;
            float angle = h.Bend.Length();
            Quaternion bend = angle > 1e-5f ? Quaternion.RotationAxis(h.Bend / angle, angle) : Quaternion.Identity;
            skeleton.NodeTransformations[h.Node].Transform.Rotation = bend * rest.Transform.Rotation;
        }

        /// <summary>The mouth bone stretches the painted mouth: two slow waves that never
        /// line up, so it opens every two to four seconds, never quite alike. A little
        /// narrower while open. No clip touches it.</summary>
        void Breathe(Figure f, float dt)
        {
            SkeletonUpdater skeleton = f.Model?.Skeleton;
            if (skeleton == null)
                return;
            if (f.Mouth == -2)
                f.Mouth = Array.FindIndex(skeleton.Nodes, n => n.Name == MouthBone);
            if (f.Mouth < 0)
                return;
            f.MouthClock += dt;
            float t = f.MouthClock;
            float wave = 0.6f * MathF.Sin(MathUtil.TwoPi * t / 3.1f) + 0.4f * MathF.Sin(MathUtil.TwoPi * t / 4.7f + 1.3f);
            // The mouth bone points down: its own Y is the mouth's height.
            skeleton.NodeTransformations[f.Mouth].Transform.Scale =
                new Vector3(1f - 0.35f * MouthBreath * wave, 1f + MouthBreath * wave, 1f);
        }

        /// <summary>The body lags behind the view: standing still only the head turns, up
        /// to HeadTurnDegrees, beyond that the body is dragged along; moving, the body
        /// turns into the view. The motor keeps facing the view. A swing turns head and
        /// torso softly to its aim (Twist), the legs stay.</summary>
        void Turn(Figure f, PlayerMotor motor, TransformComponent t, float dt)
        {
            Vector3 facing = Vector3.Transform(-Vector3.UnitZ, t.Rotation);
            float view = MathF.Atan2(-facing.X, -facing.Z);
            // A teleport (a respawn) faces the view at once.
            bool jumped = Vector3.DistanceSquared(f.ShownAt, t.Position) > 4f;
            f.ShownAt = t.Position;
            float twist = Twist(f, motor, dt);
            f.Placed = !f.HasBody || jumped;
            if (f.Placed)
            {
                f.BodyYaw = view;
                f.View = view;
                f.HasBody = true;
            }
            else
            {
                // A swing in third person snaps the motor to the aim: the shown
                // view follows softly, held on the aim while the swing lasts.
                float target = view + twist * Wrap(f.TwistAim - view);
                float lag = SwingTurnSeconds * twist;
                f.View += Wrap(target - f.View) * (lag > 1e-4f ? 1f - MathF.Exp(-dt / lag) : 1f);
            }
            float off = Wrap(f.View - f.BodyYaw);
            Vector3 v = motor.Velocity;
            bool still = motor.IsOnFeet && v.X * v.X + v.Z * v.Z < 0.3f * 0.3f;
            // Swinging, the legs keep their way; head and torso turn further.
            if (!still)
                off *= MathF.Exp(-dt * (1f - twist) / MathF.Max(1e-3f, BodyFollowSeconds));
            float most = MathUtil.DegreesToRadians(MathUtil.Lerp(HeadTurnDegrees, SwingTurnDegrees, twist));
            off = Math.Clamp(off, -most, most);
            // On a ladder the body faces its wall, turning there quickly; the head keeps the view.
            Vector3 wall = motor.LadderOut;
            if (wall != Vector3.Zero)
            {
                float yaw = MathF.Atan2(wall.X, wall.Z);
                float body = f.BodyYaw;
                body += Wrap(yaw - body) * (1f - MathF.Exp(-dt / ClimbTurnSeconds));
                off = Math.Clamp(Wrap(f.View - body), -most, most);
            }
            f.BodyYaw = f.View - off;
            f.HeadYaw = off;
            // The blaster up, the chest turns with the view like in a swing.
            f.TorsoYaw = off * SwingTurnTorsoShare * MathF.Max(twist, f.Gun?.Raise ?? 0f);
            t.Rotation = Quaternion.RotationY(f.BodyYaw);
        }

        /// <summary>The body's change of speed, curves included, leans the figure about its soles
        /// (bone Lean) and lets the head lag behind and nod on landing (on Look, see LookUpDown).
        /// Both on springs fed by the velocity's steps, so any frame rate gives the same swing;
        /// in the air and while knocked back they settle to upright.</summary>
        void Lean(Figure f, PlayerMotor motor, float dt)
        {
            dt = MathF.Min(dt, 1f / 30f);
            Vector3 v = motor.Velocity;
            Vector3 dv = f.Placed ? Vector3.Zero : v - f.LastVelocity;
            f.LastVelocity = v;
            if (dt <= 0f)
                return;
            bool footing = motor.IsOnFeet && motor.KnockLeft <= 0f;
            // The step in the shown body's frame: X right, Z back.
            Vector3 a = footing ? Vector3.Transform(dv, Quaternion.Invert(Quaternion.RotationY(f.BodyYaw))) / dt : Vector3.Zero;
            var flat = new Vector2(a.X, a.Z);
            // The top leans with the push; the head stays behind it and dips when the fall stops.
            Vector2 lean = flat * MathUtil.DegreesToRadians(LeanPerAcceleration);
            Vector2 head = (-flat + new Vector2(0f, -MathF.Max(0f, a.Y))) * MathUtil.DegreesToRadians(HeadLagPerAcceleration);
            Spring(ref f.LeanBend, ref f.LeanRate, lean, LeanSpring, LeanDamping, LeanMaxDegrees, dt);
            Spring(ref f.HeadBend, ref f.HeadRate, head, HeadSpring, HeadDamping, HeadLagMaxDegrees, dt);

            SkeletonUpdater skeleton = f.Model?.Skeleton;
            if (skeleton == null)
                return;
            if (f.Lean == -2)
                f.Lean = Array.FindIndex(skeleton.Nodes, n => n.Name == LeanBone);
            if (f.Lean >= 0)
                skeleton.NodeTransformations[f.Lean].Transform.Rotation = Tilt(f.LeanBend) * skeleton.Nodes[f.Lean].Transform.Rotation;
        }

        static void Spring(ref Vector2 bend, ref Vector2 rate, Vector2 target, float k, float d, float maxDegrees, float dt)
        {
            rate += (k * (target - bend) - d * rate) * dt;
            bend += rate * dt;
            float most = MathUtil.DegreesToRadians(maxDegrees);
            if (bend.LengthSquared() > most * most)
                bend *= most / bend.Length();
        }

        /// <summary>Turns an upright bone's top along m (X right, Y back), by |m| radians. Bone frames
        /// here are the body's: up crossed with the tip is the axis.</summary>
        static Quaternion Tilt(Vector2 m)
        {
            float angle = m.Length();
            return angle > 1e-5f ? Quaternion.RotationAxis(new Vector3(m.Y / angle, 0f, -m.X / angle), angle) : Quaternion.Identity;
        }

        /// <summary>How far a figure is turned to its last swing's aim, 0 to 1: up while
        /// it winds up, held to the end of the follow-through, then back. Started by
        /// MeleeAttack.LastSwingTick; the aim is the motor's yaw then.</summary>
        float Twist(Figure f, PlayerMotor motor, float dt)
        {
            if (f.Melee == null)
                return 0f;
            int swung = f.Melee.LastSwingTick;
            if (!f.TwistWatching || swung != f.TwistSeen)
            {
                if (f.TwistWatching && swung > f.TwistSeen)
                {
                    Vector3 aim = Vector3.Transform(-Vector3.UnitZ, motor.Rotation);
                    f.TwistAim = MathF.Atan2(-aim.X, -aim.Z);
                    f.TwistAge = 0f;
                }
                f.TwistSeen = swung;
                f.TwistWatching = true;
            }
            else if (f.TwistAge < float.MaxValue)
                f.TwistAge += dt;

            bool holding = f.TwistAge < SwingWindupSeconds + SwingStrikeSeconds + SwingFollowSeconds;
            float step = dt / MathF.Max(1e-3f, holding ? SwingWindupSeconds : SwingTurnBackSeconds);
            f.TwistRamp = Math.Clamp(f.TwistRamp + (holding ? step : -step), 0f, 1f);
            return Smooth(f.TwistRamp);
        }

        static float Wrap(float angle) => angle - MathUtil.TwoPi * MathF.Round(angle / MathUtil.TwoPi);

        /// <summary>A hit tips the upper body away from the attacker on the Recoil bone
        /// and the head a little further on the neck: out fast, back slowly. Started by
        /// DamagePercent.LastHitTick, so a rollback never starts it twice; the direction
        /// is the one of LastHitAway, in eight steps.</summary>
        void Hit(Figure f, float dt)
        {
            SkeletonUpdater skeleton = f.Model?.Skeleton;
            if (skeleton == null || f.Body == null)
                return;
            if (f.Recoil == -2)
            {
                f.Recoil = Array.FindIndex(skeleton.Nodes, n => n.Name == RecoilBone);
                f.Damage = f.Body.Entity.Get<DamagePercent>();
            }
            if (f.Recoil < 0 || f.Damage == null)
                return;

            // The hit already there when the figure appears is not shown.
            int hit = f.Damage.LastHitTick;
            if (hit != f.SeenHit)
            {
                if (f.SeenHit != int.MinValue && hit > f.SeenHit)
                {
                    f.HitAge = 0f;
                    f.HitAxis = RecoilAxis(f, f.Damage.LastHitAway);
                    Sound(f, FigureSound.Hit, 1f);
                    Sparkle(f, f.Damage.LastHitAway, f.Damage.LastHitAt);
                    Rumble(f, hit);
                }
                f.SeenHit = hit;
            }
            else if (f.HitAge < float.MaxValue)
                f.HitAge += dt;

            float rise = MathF.Max(1e-3f, HitRiseSeconds);
            float amount = f.HitAge < rise ? Smooth(f.HitAge / rise)
                         : 1f - Smooth(Math.Clamp((f.HitAge - rise) / MathF.Max(1e-3f, HitSettleSeconds), 0f, 1f));
            f.HitHead = Quaternion.RotationAxis(f.HitAxis, MathUtil.DegreesToRadians(HitHeadDegrees * amount));
            // The swing turns the torso to its aim and a little with the arm;
            // the hit tips it on top.
            skeleton.NodeTransformations[f.Recoil].Transform.Rotation =
                Quaternion.RotationY(f.TorsoYaw) * f.Swing.Torso *
                Quaternion.RotationAxis(f.HitAxis, MathUtil.DegreesToRadians(HitLeanDegrees * amount));
        }

        /// <summary>A hit bursts sparkles where the blow struck, away from the attacker: one effect
        /// entity per figure like the spores, its -Z the push, in the figure's render group (the own
        /// ones only in third person).</summary>
        void Sparkle(Figure f, Vector3 away, Vector3 struck)
        {
            if (HitSparkles == null || f.Motor == null)
                return;
            // Unknown counts as from the front, as for the recoil.
            Vector3 push = away.X * away.X + away.Z * away.Z > 1e-8f
                ? Vector3.Normalize(new Vector3(away.X, 0f, away.Z))
                : Vector3.Transform(Vector3.UnitZ, Quaternion.RotationY(f.BodyYaw));
            Vector3 at = UMath.Lerp(f.Motor.PreviousBodyCenter, f.Motor.BodyCenter, TickInterpolation.Alpha) + struck;
            bool fresh = f.Sparkles == null;
            if (fresh)
            {
                f.Sparkles = HitSparkles.Instantiate()[0];
                if (f.Sparkles.Get<ParticleSystemComponent>() is { } made && f.Model != null)
                    made.RenderGroup = f.Model.RenderGroup;
            }
            f.Sparkles.Transform.Position = at;
            f.Sparkles.Transform.Rotation = Quaternion.RotationY(MathF.Atan2(-push.X, -push.Z));
            if (fresh)
                Entity.Scene.Entities.Add(f.Sparkles);
            else
            {
                if (f.Sparkles.Get<ParticleSystemComponent>() is { } made && f.Model != null)
                    made.RenderGroup = f.Model.RenderGroup;
                Wake(f.Sparkles);
            }
        }

        /// <summary>The axis the recoil turns about: the push in the shown body's frame,
        /// snapped to one of eight directions. Recoil and neck point up with X to the
        /// figure's right, so their frames are the body's: +Z is back.</summary>
        static Vector3 RecoilAxis(Figure f, Vector3 away)
        {
            Vector3 local = Vector3.Transform(away, Quaternion.Invert(Quaternion.RotationY(f.BodyYaw)));
            // Unknown counts as from the front: 0 tips back, pi/2 to the right.
            float angle = local.X * local.X + local.Z * local.Z > 1e-8f ? MathF.Atan2(local.X, local.Z) : 0f;
            angle = MathF.Round(angle / MathUtil.PiOverFour) * MathUtil.PiOverFour;
            // Up crossed with the tip (sin, 0, cos): turning about it moves the top that way.
            return new Vector3(MathF.Cos(angle), 0f, -MathF.Sin(angle));
        }

        static float Smooth(float x) => x * x * (3f - 2f * x);

        /// <summary>The neck bone tilts and turns with the view; no clip touches it.</summary>
        void LookUpDown(Figure f, float alpha)
        {
            SkeletonUpdater skeleton = f.Model?.Skeleton;
            if (skeleton == null || f.Body == null)
                return;
            if (f.Look == -2)
                f.Look = Array.FindIndex(skeleton.Nodes, n => n.Name == LookBone);
            if (f.Look < 0)
                return;
            float pitch = f.Body.PreviousLookPitch + (f.Body.LookPitch - f.Body.PreviousLookPitch) * alpha;
            float tilt = Math.Clamp(pitch * HeadFollow, -HeadMaxDegrees, HeadMaxDegrees);
            // The neck points up, its X is the figure's right: positive tips the head
            // back. The tilt comes first, then the turn about the neck, then the
            // recoil of a hit, in the body's frame; the swing's torso turns are
            // taken back out, so the head keeps to the view.
            skeleton.NodeTransformations[f.Look].Transform.Rotation =
                Quaternion.RotationYawPitchRoll(f.HeadYaw - f.TorsoYaw, MathUtil.DegreesToRadians(tilt), 0f) * f.HitHead
                * Tilt(f.HeadBend) * Quaternion.Invert(f.Swing.Torso);
        }

        /// <summary>Sets the clip weights.</summary>
        void Blend(Figure f, PlayerMotor motor, float dt)
        {
            if (f.Plays == null)
            {
                // Every clip plays from the start on; only the weights change.
                f.Plays = new PlayingAnimation[Clips.Length];
                for (int i = 0; i < Clips.Length; i++)
                    if (f.Animation.Animations.ContainsKey(Clips[i]))
                        f.Plays[i] = f.Animation.Add(f.Animation.Animations[Clips[i]], 0, AnimationBlendOperation.LinearBlend, 1f, 0f, AnimationRepeatMode.LoopInfinite);
                // Each figure breathes at its own point of the loop.
                foreach (int i in new[] { IdleIndex, CrouchIndex })
                    if (f.Plays[i] is { } breathing)
                        breathing.CurrentTime = TimeSpan.FromSeconds(random.NextDouble() * breathing.Clip.Duration.TotalSeconds);
            }

            Vector3 v = motor.Velocity;
            float speed = MathF.Sqrt(v.X * v.X + v.Z * v.Z);
            bool footing = motor.IsOnFeet && !motor.IsSliding && motor.KnockLeft <= 0f;
            float moving = footing ? Smooth(0.15f, 1.2f, speed) : 0f;
            bool still = footing && speed < 0.1f;
            float run = Math.Clamp((speed - motor.WalkSpeed) / (motor.SprintSpeed - motor.WalkSpeed), 0f, 1f);
            float crouched = Crouched(motor);
            float stand = 1f - crouched;
            float slide = motor.IsSliding ? 1f : 0f;
            // On a ladder only the climb shows, run by the height climbed; no flight, no landing.
            bool climbing = motor.IsClimbing;
            if (climbing)
            {
                // A hand grabs a rung at every half cycle, up or down.
                int hand = (int)(f.ClimbPhase * 2f);
                f.ClimbPhase = ((f.ClimbPhase + v.Y * dt / ClimbCycleMetres) % 1f + 1f) % 1f;
                if ((int)(f.ClimbPhase * 2f) != hand)
                    Sound(f, FigureSound.Climb, 1f);
            }
            // Rising shows the jump, falling the fall; at the top the rest pose.
            bool airborne = !motor.IsOnFeet && !climbing;
            float falling = airborne ? Smooth(0f, 3f, -v.Y) : 0f;
            float rising = airborne ? Smooth(0f, 3f, v.Y) : 0f;
            // Put down anew (respawn, new round): no kick, jump or fall from the jolt.
            if (f.Body != null && f.Body.MovedTick != f.SeenPlaced)
            {
                f.SeenPlaced = f.Body.MovedTick;
                f.LastClimb = v.Y;
                f.AirTime = 0f;
                f.Peak = motor.Position.Y;
            }
            // A ground jump the figure never saw the ground for (pressed on the landing tick) is a
            // landing and a take-off, not a double jump's kick.
            float sinceJump = motor.SinceGroundJump;
            bool hopped = sinceJump >= 0f && (f.SeenJump < 0f || sinceJump < f.SeenJump);
            f.SeenJump = sinceJump;
            // Off a trampoline it is a bounce, not a landing and a jump.
            bool bounced = hopped && f.AirTime > 0f && motor.OverPad;
            if (bounced)
                Sound(f, FigureSound.Bounce, 1f);
            if (hopped && f.AirTime > 0f)
            {
                Landed(f, motor, bounced);
                f.AirTime = 0f;
                f.LastClimb = v.Y;
            }
            // Rising, too: braking a fall on a rock face is no kick. A knock's rise is none either, but a
            // double jump while still flying from one is (the motor says so).
            bool doubled = motor.DoubleJumped && !f.SeenDoubled;
            f.SeenDoubled = motor.DoubleJumped;
            if (airborne && (doubled || f.AirTime > 0.05f && motor.KnockLeft <= 0f && v.Y - f.LastClimb > KickBoost && v.Y > JumpSpeed))
            {
                f.KickAge = 0f;
                f.Kicked = true;
                Sound(f, FigureSound.DoubleJump, 1f);
            }
            f.LastClimb = v.Y;
            if (motor.IsSliding && !f.WasSliding)
                Sound(f, FigureSound.Slide, 1f);
            f.WasSliding = motor.IsSliding;
            if (motor.IsSlamming && !f.WasSlamming)
                Sound(f, FigureSound.Dash, 1f);
            Slam(f.Slam, f.Dash, motor, f.WasSlamming, dt);
            f.WasSlamming = motor.IsSlamming;
            f.KickAge += dt;
            if (airborne)
            {
                if (f.AirTime == 0f)
                {
                    f.Peak = motor.Position.Y;
                    f.Slammed = false;
                    if (v.Y > JumpSpeed && motor.KnockLeft <= 0f && !bounced)
                        Sound(f, FigureSound.Jump, 1f);
                }
                f.Peak = MathF.Max(f.Peak, motor.Position.Y);
                f.AirTime += dt;
            }
            else
            {
                // Catching a ladder in a fall is no landing.
                if (!climbing)
                    Landed(f, motor);
                f.AirTime = 0f;
            }
            f.LandAge += dt;

            // Heading in the shown body's frame (it faces -Z): forward, back, left, right.
            Vector3 local = Vector3.Transform(v, Quaternion.Invert(Quaternion.RotationY(f.BodyYaw)));
            float forward = -local.Z, right = local.X;
            float sum = MathF.Max(1e-4f, MathF.Abs(forward) + MathF.Abs(right));
            Span<float> heading = stackalloc float[4];
            heading[0] = MathF.Max(0f, forward) / sum;
            heading[1] = MathF.Max(0f, -forward) / sum;
            heading[2] = MathF.Max(0f, -right) / sum;
            heading[3] = MathF.Max(0f, right) / sum;

            Span<float> target = stackalloc float[Clips.Length];
            target[IdleIndex] = stand * (1f - moving) * (still ? 1f : 0f);
            target[RestIndex] = stand * (1f - moving) * (still ? 0f : 1f) * (1f - falling - rising);
            target[FallIndex] = stand * (1f - moving) * (still ? 0f : 1f) * falling;
            target[JumpIndex] = stand * (1f - moving) * (still ? 0f : 1f) * rising;
            for (int d = 0; d < 4; d++)
            {
                target[WalkIndex + d] = stand * moving * (1f - run) * heading[d];
                target[RunIndex + d] = stand * moving * run * heading[d];
            }
            target[CrouchIndex] = crouched * (1f - slide) * (1f - moving);
            target[CrouchWalkIndex] = crouched * (1f - slide) * moving;
            target[SlideIndex] = crouched * slide;
            if (climbing)
            {
                target.Clear();
                target[ClimbIndex] = 1f;
            }

            // One phase for all gaits and headings: their feet touch down together.
            float stepsPerSecond = WalkSteps + (RunSteps - WalkSteps) * run;
            float cycleMetres = 2f * (motor.WalkSpeed + (motor.SprintSpeed - motor.WalkSpeed) * run) / stepsPerSecond;
            cycleMetres += (2f * motor.CrouchSpeed / CrouchSteps - cycleMetres) * crouched;
            float before = f.Phase;
            f.Phase = (f.Phase + speed / cycleMetres * dt) % 1f;
            // Phase 0 puts the left foot down, half the right (.work/rig/rig.py).
            if (footing && speed > 0.5f && (f.Phase < before || before < 0.5f && f.Phase >= 0.5f))
                Sound(f, f.Wet ? FigureSound.Wade : FigureSound.Step, crouched > 0.5f ? 0.5f : 0.75f + 0.25f * run);

            float follow = 1f - MathF.Exp(-3f * dt / MathF.Max(1e-3f, BlendSeconds));
            if (motor == armsMotor)
                Arms(f, moving, run, follow, dt);
            // The dash's poses lie over everything as the landing does; together never past full.
            float raise = f.Slam.Raise, smash = f.Slam.Smash;
            // The landing is a short pulse over everything else, not followed:
            // quickly in, eased out. Crouched or sliding it gives nothing.
            float land = f.LandAge < LandAttack ? f.LandAge / LandAttack
                       : 1f - Smooth(LandAttack, MathF.Max(LandAttack + 1e-3f, LandSeconds), f.LandAge);
            land *= LandStrength * stand * (1f - slide);
            float kick = f.KickAge < KickAttack ? f.KickAge / KickAttack
                       : 1f - Smooth(KickAttack, MathF.Max(KickAttack + 1e-3f, KickSeconds), f.KickAge);
            kick *= stand;
            float over = land + kick + raise + smash;
            if (over > 1f)
                (land, kick, raise, smash) = (land / over, kick / over, raise / over, smash / over);
            // The weights follow critically damped (Unity's SmoothDamp): a change starts as
            // softly as it ends, as Unreal's inertial blends do. Same pace as BlendSeconds.
            float omega = 3f * 2f / MathF.Max(1e-3f, BlendSeconds);
            float x = omega * dt;
            float decay = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
            for (int i = 0; i < Clips.Length; i++)
            {
                float change = f.Weights[i] - target[i];
                float push = (f.WeightRates[i] + omega * change) * dt;
                f.WeightRates[i] = (f.WeightRates[i] - omega * push) * decay;
                f.Weights[i] = target[i] + (change + push) * decay;
                if (f.Plays[i] is not { } play)
                    continue;
                float weight = i == LandIndex ? land : i == KickIndex ? kick : i == RaiseIndex ? raise : i == SmashIndex ? smash
                             : f.Weights[i] * MathF.Max(0f, 1f - land - kick - raise - smash);
                play.Weight = weight < 1e-3f ? 0f : weight;
                if (i >= WalkIndex && i < RunIndex + 4 || i == CrouchWalkIndex || i == ClimbIndex)
                {
                    play.TimeFactor = 0f;
                    float phase = i == ClimbIndex ? f.ClimbPhase : f.Phase;
                    play.CurrentTime = TimeSpan.FromTicks((long)(phase * play.Clip.Duration.Ticks));
                }
            }
        }

        // Back on the ground after a flight long enough to be heard.
        void Landed(Figure f, PlayerMotor motor, bool silent = false)
        {
            if (f.AirTime <= LandMinAir)
                return;
            f.LandAge = 0f;
            // A dash landing sounds its impact in Slam instead, before or after this.
            // Into water it splashes, whatever the height (the feet were above it a frame ago).
            bool wet = Surface != null && Surface.InWater(motor.BodyCenter - new Vector3(0f, 0.5f * motor.Height, 0f), out _);
            if (wet)
                f.Splash = MathF.Max(f.Peak - motor.Position.Y, 0.1f);
            if (!silent && !f.Slammed && (f.Dash == null || f.Dash.LastSlamTick == f.SeenSlam))
                Sound(f, wet ? FigureSound.Splash : FigureSound.Land, f.Peak - motor.Position.Y);
            f.Slammed = false;
        }

        void Sound(Figure f, FigureSound what, float amount) => Sounded?.Invoke(what, f.Motor, f.Transform.Position, amount);

        /// <summary>The first-person arms: still or in the air the idle breath, on the
        /// move walking and running in step with the figure, ArmsPace times as fast. At
        /// rest hands and stick sway a little as the standing body does.</summary>
        void Arms(Figure f, float moving, float run, float follow, float dt)
        {
            if (arms == null)
                return;
            if (armPlays == null)
            {
                armPlays = new PlayingAnimation[ArmClips.Length];
                for (int i = 0; i < ArmClips.Length; i++)
                    if (arms.Animations.ContainsKey(ArmClips[i]))
                        armPlays[i] = arms.Add(arms.Animations[ArmClips[i]], 0, AnimationBlendOperation.LinearBlend, 1f, 0f, AnimationRepeatMode.LoopInfinite);
            }
            float step = f.Phase - lastStepPhase;
            lastStepPhase = f.Phase;
            armPhase = (armPhase + ArmsPace * (step < 0f ? step + 1f : step)) % 1f;
            Span<float> target = stackalloc float[] { 1f - moving, moving * (1f - run), moving * run };
            // The dash's poses and the climb straight from the figure's, over the gaits.
            float raise = f.Slam.Raise, smash = f.Slam.Smash, climb = f.Weights[ClimbIndex];
            float gaits = MathF.Max(0f, 1f - raise - smash - climb);
            armsGive = raise + smash;
            for (int i = 0; i < ArmClips.Length; i++)
            {
                if (i < ArmGaits)
                    armWeights[i] += (target[i] - armWeights[i]) * follow;
                if (armPlays[i] is not { } play)
                    continue;
                float weight = i < ArmGaits ? armWeights[i] * gaits : i == ArmGaits ? raise : i == ArmClimbIndex ? climb : smash;
                play.Weight = weight < 1e-3f ? 0f : weight;
                if (i == ArmClimbIndex)
                {
                    play.TimeFactor = 0f;
                    play.CurrentTime = TimeSpan.FromTicks((long)(f.ClimbPhase * play.Clip.Duration.Ticks));
                }
                if (i >= ArmGaits)
                    continue;
                if (i > 0)
                {
                    play.TimeFactor = 0f;
                    play.CurrentTime = TimeSpan.FromTicks((long)(armPhase * play.Clip.Duration.Ticks));
                }
                else
                    play.TimeFactor = ArmsPace;
            }
            ArmsSwaying(dt);
        }

        // A slow figure eight under the camera: side to side once, up and down
        // twice per ArmsSwayPeriod, leaning with it; fades out on the move.
        void ArmsSwaying(float dt)
        {
            if (armsTransform == null)
                return;
            armSwayClock = (armSwayClock + dt) % MathF.Max(1e-3f, ArmsSwayPeriod);
            float a = MathUtil.TwoPi * armSwayClock / MathF.Max(1e-3f, ArmsSwayPeriod);
            float side = MathF.Sin(a) * armWeights[0], lift = 0.5f * MathF.Sin(2f * a + 0.7f) * armWeights[0];
            float metres = 0.01f * ArmsSway;
            armsTransform.Position = armsRest + new Vector3(side * metres, lift * metres, 0f);
            armsTransform.Rotation = Quaternion.RotationYawPitchRoll(
                MathUtil.DegreesToRadians(0.4f * side), MathUtil.DegreesToRadians(0.6f * lift), MathUtil.DegreesToRadians(-0.8f * side));
        }

        /// <summary>0 standing, 1 crouched; follows the collider's height, which glides between both.</summary>
        static float Crouched(PlayerMotor motor) =>
            Math.Clamp((motor.StandHeight - motor.Height) / MathF.Max(1e-3f, motor.StandHeight - motor.CrouchHeight), 0f, 1f);

        static float Smooth(float e0, float e1, float x)
        {
            float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        /// <summary>A random pause before the next blink, so no two figures keep time.</summary>
        float BlinkPause() => BlinkMin + (float)random.NextDouble() * MathF.Max(0f, BlinkMax - BlinkMin);

        void Blink(Figure f, float dt)
        {
            SkeletonUpdater skeleton = f.Model?.Skeleton;
            if (skeleton == null)
                return;
            if (f.Lids == null)
            {
                f.Lids = new int[LidBones.Length];
                for (int k = 0; k < LidBones.Length; k++)
                    f.Lids[k] = Array.FindIndex(skeleton.Nodes, n => n.Name == LidBones[k]);
            }

            // Down in the first third, held a moment, up in the last half;
            // then a new pause of its own length.
            f.BlinkClock += dt;
            if (f.BlinkClock >= f.BlinkWait + BlinkSeconds)
            {
                f.BlinkClock = 0f;
                f.BlinkWait = BlinkPause();
            }
            float t = (f.BlinkClock - f.BlinkWait) / BlinkSeconds;
            float closed = t <= 0f || t >= 1f ? 0f
                         : t < 0.33f ? t / 0.33f
                         : t < 0.5f ? 1f
                         : 1f - (t - 0.5f) / 0.5f;

            // The lid bones point down: their own Y is the lid's height.
            Vector3 scale = closed > 0f ? new Vector3(1f, closed, 1f) : new Vector3(Hidden);
            foreach (int lid in f.Lids)
                if (lid >= 0)
                    skeleton.NodeTransformations[lid].Transform.Scale = scale;
        }
    }
}
