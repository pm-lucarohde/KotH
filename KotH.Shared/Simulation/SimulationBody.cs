using KotH.Shared.Combat;
using KotH.Shared.Match;
using KotH.Shared.Mathematics;
using KotH.Shared.Physics;
using KotH.Shared.Player;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Engine.Design;

namespace KotH.Shared.Simulation
{
    /// <summary>A body the simulation drives. Where the input comes from is the only
    /// difference between a local player, a dummy and, later, an entity fed from the
    /// network. Joining a scene puts it into the tick, leaving the scene takes it out
    /// again, which Unity's OnEnable and OnDisable did.</summary>
    [DataContract(Inherited = true)]
    [DefaultEntityComponentProcessor(typeof(SimulationBodyProcessor), ExecutionMode = ExecutionMode.Runtime)]
    public abstract class SimulationBody : EntityComponent
    {
        [DataMemberIgnore]
        public PlayerMotor Motor { get; private set; }

        /// <summary>The world that ticks this body, set when it joins.</summary>
        [DataMemberIgnore]
        public SimulationSystem Simulation { get; internal set; }

        // Optional: a body without fists does not have to say so.
        MeleeAttack attack;
        Blaster blaster;
        Dash dash;
        DamagePercent damage;

        /// <summary>The body's damage percent, null without one (HillMatch's magma).</summary>
        internal DamagePercent Damage => damage;

        // Where the body joined, for the next round of a HillMatch.
        BodyState spawn;

        /// <summary>Points earned in this round, in ticks; see HillMatch.Points.</summary>
        [DataMemberIgnore] public int ScoreTicks { get; internal set; }

        /// <summary>Ticks in a row this body has held the zone, alone while taking it.</summary>
        [DataMemberIgnore] public int AloneTicks { get; internal set; }

        /// <summary>Teams: the team's id (its first lead's NetId), 0 alone; HillMatch forms teams at the
        /// round's start (state). The chain runs through the team by NetId.</summary>
        [DataMemberIgnore] public int Team { get; internal set; }

        /// <summary>Teams: the NetId of the player this one came with, paired first; 0 for none (state).</summary>
        [DataMemberIgnore] public int Wish { get; set; }

        /// <summary>Driven by a bot, as its join said: pairs go to players first (state).</summary>
        [DataMemberIgnore] public bool Bot { get; set; }

        /// <summary>1, 2, 3, Free: the body's role (state); None in the other modes. See HillMatch.Free.</summary>
        [DataMemberIgnore] public FreeRole Role { get; set; }

        /// <summary>1, 2, 3, Free: ticks counted in the zone, the catcher's since its last mark (state).</summary>
        [DataMemberIgnore] public int RoleTicks { get; set; }

        /// <summary>1, 2, 3, Free: the order it was caught in, 1 first, 0 not caught (state).</summary>
        [DataMemberIgnore] public int CaughtOrder { get; set; }

        /// <summary>1, 2, 3, Free: the catcher's NetId that marked it, or caught it once caught; 0 none (state).</summary>
        [DataMemberIgnore] public int MarkedBy { get; set; }

        /// <summary>1, 2, 3, Free: the weight in the next round's draw, 255 certain, 0 for all alike (state; it
        /// outlives a new round and comes along with a networked join).</summary>
        [DataMemberIgnore] public byte Odds { get; set; }

        /// <summary>1, 2, 3, Free: out of the round (caught, free or waiting for the next): not ticked, hull parked.</summary>
        public bool IsOut => Role is FreeRole.Caught or FreeRole.Free or FreeRole.Waiting;

        [DataMemberIgnore] public bool HasSpawn { get; private set; }

        /// <summary>The tick a round last put this body somewhere new, and the yaw it
        /// faces there, for the view to turn to. Not state, like
        /// DamagePercent.LastHitTick: a resimulation sets them alike.</summary>
        [DataMemberIgnore] public int PlacedTick { get; private set; } = -1;
        [DataMemberIgnore] public float PlacedYaw { get; private set; }

        /// <summary>The tick the body was last set down elsewhere at all (PlaceAt,
        /// Respawn, ResetToSpawn), for the looks: no jump or landing from the jolt. Not
        /// state, like PlacedTick.</summary>
        [DataMemberIgnore] public int MovedTick { get; private set; } = -1;

        /// <summary>Puts the body down as it stood when it joined, but at a new place and facing yaw.</summary>
        public void PlaceAt(Vector3 position, float yaw)
        {
            MotorState s = spawn.Motor;
            Vector3 shift = UMath.Sub(position, s.Position);
            s.Position = position;
            s.EyePosition = UMath.Add(s.EyePosition, shift);
            s.PreviousEyePosition = UMath.Add(s.PreviousEyePosition, shift);
            s.BodyCenter = UMath.Add(s.BodyCenter, shift);
            s.PreviousBodyCenter = UMath.Add(s.PreviousBodyCenter, shift);
            s.Rotation = UMath.EulerYaw(yaw);
            Motor.RestoreState(s);
            Motor.Teleport(position);
            PlacedTick = MovedTick = Simulation?.CurrentTick ?? 0;
            PlacedYaw = yaw;
        }

        /// <summary>Where a new round puts this body; see MarkSpawn.</summary>
        [DataMemberIgnore] public BodyState SpawnState => spawn;

        /// <summary>
        /// The body's name on the network, the same on every peer. Inputs and
        /// snapshots go by it, never by list position. Zero offline.
        /// </summary>
        [DataMemberIgnore] public int NetId { get; set; }

        /// <summary>
        /// The view's pitch in the last two ticks, for the figure's head only.
        /// Not part of the state: a resimulation writes it again.
        /// </summary>
        [DataMemberIgnore] public float LookPitch { get; private set; }
        [DataMemberIgnore] public float PreviousLookPitch { get; private set; }

        internal void Look(float pitch)
        {
            PreviousLookPitch = LookPitch;
            LookPitch = pitch;
        }

        /// <summary>Out of the tick for now, hull out of reach; see SimulationSystem.Leave.</summary>
        [DataMemberIgnore] public bool IsParked { get; internal set; }

        /// <summary>
        /// Input for the tick about to run. Called exactly once per tick by
        /// SimulationSystem, so per-frame state may be consumed here.
        /// </summary>
        public abstract MoveInput ReadInput();

        /// <summary>
        /// Wires the body to its siblings and the motor to the world. Runs
        /// when the body joins, which is where Unity's Awake ran.
        /// </summary>
        protected internal virtual void Attach(WorldQueries world)
        {
            Motor = Wire(Entity, world);
            attack = Entity.Get<MeleeAttack>();
            blaster = Entity.Get<Blaster>();
            dash = Entity.Get<Dash>();
            damage = Entity.Get<DamagePercent>();
        }

        /// <summary>Binds a body's motor, fists and hull to the world. Also for a body
        /// that is ticked by hand instead of by the system, as the probes do with the
        /// player, whose input reader Unity switched off.</summary>
        public static PlayerMotor Wire(Entity entity, WorldQueries world)
        {
            PlayerMotor motor = entity.Get<PlayerMotor>();
            motor.Initialize(world);
            entity.Get<MeleeAttack>()?.Initialize(motor);
            entity.Get<Blaster>()?.Initialize(motor);
            entity.Get<Dash>()?.Initialize(motor);
            entity.Get<Hittable>()?.Check(motor.Hull);
            return motor;
        }

        /// <summary>This body's state as the last tick left it.</summary>
        public BodyState CaptureState()
        {
            return new BodyState
            {
                Motor = Motor.CaptureState(),
                AttackCooldown = attack != null ? attack.TicksUntilReady : 0,
                DamagePercent = damage != null ? damage.Percent : 0f,
                ScoreTicks = ScoreTicks,
                AloneTicks = AloneTicks,
                Blaster = blaster != null ? blaster.State : default,
                Dash = dash != null ? dash.State : default,
                Team = Team,
                Wish = Wish,
                Bot = Bot ? (byte)1 : (byte)0,
                Role = (byte)Role,
                RoleTicks = RoleTicks,
                CaughtOrder = CaughtOrder,
                MarkedBy = MarkedBy,
                Odds = Odds,
            };
        }

        /// <summary>Takes the present state as where a new round starts this body.</summary>
        public void MarkSpawn()
        {
            spawn = CaptureState();
            spawn.ScoreTicks = 0;
            spawn.AloneTicks = 0;
            spawn.Team = 0;
            spawn.Role = 0;
            spawn.RoleTicks = 0;
            spawn.CaughtOrder = 0;
            spawn.MarkedBy = 0;
            spawn.Blaster.ScoreSeen = 0;
            spawn.Dash.ScoreSeen = 0;
            HasSpawn = true;
        }

        /// <summary>Takes a spawn state another peer recorded, for a body built from a transfer.</summary>
        public void SetSpawn(in BodyState state)
        {
            spawn = state;
            HasSpawn = true;
        }

        /// <summary>
        /// Back to where it joined after falling out of the arena: the motor
        /// only, so percent, points, shots and the swing's cooldown carry on.
        /// </summary>
        public void Respawn()
        {
            if (!HasSpawn)
                return;
            Motor.RestoreState(spawn.Motor);
            MovedTick = Simulation?.CurrentTick ?? 0;
        }

        /// <summary>Back to where it joined, with no points: a new round. The draw's weight stays (Odds).</summary>
        public void ResetToSpawn()
        {
            if (!HasSpawn)
                return;
            byte odds = Odds;
            RestoreState(spawn);
            Odds = odds;
            MovedTick = Simulation?.CurrentTick ?? 0;
        }

        /// <summary>Puts this body back to a captured tick.</summary>
        public void RestoreState(in BodyState state)
        {
            Motor.RestoreState(state.Motor);

            if (attack != null)
                attack.TicksUntilReady = state.AttackCooldown;

            blaster?.Restore(state.Blaster);
            dash?.Restore(state.Dash);

            if (damage != null)
                damage.Restore(state.DamagePercent);

            ScoreTicks = state.ScoreTicks;
            AloneTicks = state.AloneTicks;
            Team = state.Team;
            Wish = state.Wish;
            Bot = state.Bot != 0;
            Role = (FreeRole)state.Role;
            RoleTicks = state.RoleTicks;
            CaughtOrder = state.CaughtOrder;
            MarkedBy = state.MarkedBy;
            Odds = state.Odds;
        }

        /// <summary>1, 2, 3, Free: a catcher's hit on a runner brings a shot back, up to the most it holds.</summary>
        internal void RefundShot() => blaster?.Refund();

        /// <summary>Clears in-flight spores when a body leaves active play (Caught or Free).</summary>
        internal void ClearShots() => blaster?.ClearShots();

        /// <summary>Combat for this tick. Driven separately from movement so every swing
        /// sees where all bodies ended up, not where the ones ahead of it in the list
        /// happened to be.</summary>
        public void TickCombat(in MoveInput input, float dt)
        {
            // First: a landing strikes with the poses all bodies moved to.
            if (Simulation != null)
                dash?.Tick(input, ScoreTicks, Simulation.BodyList, Simulation.CurrentTick, dt);

            if (blaster == null)
            {
                attack?.Tick(input, dt);
                return;
            }

            // The blaster first, so a switch takes the cane out of hand in the same tick.
            blaster.Tick(input, ScoreTicks, Simulation?.CurrentTick ?? 0, dt);
            MoveInput swing = input;
            if (!blaster.CaneReady)
                swing.AttackPresses = 0;
            attack?.Tick(swing, dt);
        }
    }
}
