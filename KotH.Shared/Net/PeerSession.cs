using System;
using System.Buffers;
using System.Collections.Generic;
using KotH.Shared.Bots;
using KotH.Shared.Mathematics;
using KotH.Shared.Player;
using KotH.Shared.Simulation;
using Stride.Core.Mathematics;

namespace KotH.Shared.Net
{
    /// <summary>One peer's side of a rollback game, the host's player included: steps at once with
    /// its own inputs, the confirmed ones and a guess for everyone else, and goes back and steps
    /// again when a confirmed tick shows a wrong guess. Keeps its clock just far enough ahead of
    /// the host, and reports a checksum of every 40th final state.</summary>
    public sealed class PeerSession : IFinalStates
    {
        /// <summary>Ticks between sampling an input and stepping with it.</summary>
        public const int InputDelay = 1;

        /// <summary>How far past the last confirmed tick the peer may guess; then it waits.</summary>
        public const int MaxPredict = 15;

        /// <summary>Ticks the own input should reach the host before the host needs it.</summary>
        public const float LeadTarget = 2f;

        public const int ChecksumEvery = 40;

        const int Ring = 128;
        const int MaxTicksPerUpdate = 20;
        const int MaxInputsPerMessage = 32;

        struct Used
        {
            public int NetId;
            public MoveInput Input;
        }

        sealed class Record
        {
            public readonly List<Used> Inputs = new List<Used>();
            public readonly List<NetEvent> Events = new List<NetEvent>();
        }

        readonly INetWorld world;
        readonly SimulationSystem sim;
        readonly INetTransport transport;
        readonly Func<MoveInput> sampleLocal;
        readonly string name;
        readonly FigureLook look;

        readonly Dictionary<int, SimulationBody> bodies = new Dictionary<int, SimulationBody>();
        readonly Dictionary<int, BodyState> joinStates = new Dictionary<int, BodyState>();
        readonly Dictionary<int, NetEvent> roster = new Dictionary<int, NetEvent>();   // who each player is
        readonly Dictionary<int, int> leaveTicks = new Dictionary<int, int>();
        readonly Dictionary<int, Record> confirmed = new Dictionary<int, Record>();
        readonly Stack<Record> spareRecords = new Stack<Record>();
        int prunedTick = -1;        // records up to here are dropped: stepped and confirmed, no rollback reaches them
        readonly Dictionary<int, Known> lastConfirmed = new Dictionary<int, Known>();
        readonly List<(SimulationBody Body, Vector3 At, float Yaw)> guessed = new List<(SimulationBody, Vector3, float)>();

        /// <summary>A player's last two confirmed inputs, the base of every guess.</summary>
        struct Known
        {
            public MoveInput Last, Prev;
            public int Tick;
            public bool HasPrev;
        }

        readonly WorldSnapshot[] snaps = new WorldSnapshot[Ring];
        readonly int[] snapTicks = new int[Ring];
        readonly List<Used>[] used = new List<Used>[Ring];
        readonly int[] usedTicks = new int[Ring];
        readonly MoveInput[] local = new MoveInput[Ring];
        readonly int[] localTicks = new int[Ring];

        readonly List<MoveInput> row = new List<MoveInput>();
        readonly ArrayBufferWriter<byte> outgoing = new ArrayBufferWriter<byte>();
        readonly ArrayBufferWriter<byte> stateBuffer = new ArrayBufferWriter<byte>();
        readonly WorldSnapshot decoded = new WorldSnapshot();

        int confirmedTick = -1;     // every record up to here is known and applied
        int ackInputTick = -1;      // the host has our inputs up to here
        int firstLocalTick = int.MaxValue, newestLocalTick = -1;
        int checkedTick = -1;

        // The tick this peer should be at, as a line over local time.
        double syncTick, syncTime;
        double steadyFrom;
        double lastSent = double.MinValue;
        bool sendNow;

        /// <summary>A peer that joins: says hello and waits for the host's state. A
        /// founder is the host's own peer, whose world is the start of the game. With
        /// join false a guest only asks for the map first and joins with Join once it has
        /// loaded it, so it never stands in the game half ready. look: the own colours (default if null).</summary>
        public PeerSession(INetWorld world, INetTransport transport, Func<MoveInput> sampleLocal,
                           string name, bool founder, double now, bool join = true, FigureLook? look = null)
            : this(world, transport, sampleLocal, name, founder, now, look)
        {
            if (join)
            {
                Join(now);
                return;
            }
            var w = new Writer(outgoing);
            outgoing.Clear();
            w.Byte((byte)MsgType.Ask);
            w.Bytes(NetProtocol.BuildId);
            transport.Send(0, outgoing.WrittenSpan, reliable: true);
        }

        PeerSession(INetWorld world, INetTransport transport, Func<MoveInput> sampleLocal,
                    string name, bool founder, double now, FigureLook? look)
        {
            this.world = world;
            sim = world.Simulation;
            this.transport = transport;
            this.sampleLocal = sampleLocal;
            this.name = name;
            this.look = look ?? FigureLook.Default;

            for (int i = 0; i < Ring; i++)
            {
                snaps[i] = new WorldSnapshot();
                snapTicks[i] = usedTicks[i] = localTicks[i] = -1;
                used[i] = new List<Used>();
            }

            foreach (SimulationBody body in sim.Bodies)
                if (body.NetId != 0)
                    bodies[body.NetId] = body;

            if (founder)
            {
                Joined = true;
                syncTick = LeadTarget - InputDelay;
                syncTime = now;
            }
        }

        /// <summary>A host change: the same world and players, on to another host, who is told which
        /// player this one was (its Hello names the NetId). A founder (the new host's own peer) then
        /// loads the takeover's state itself; anyone else gets it with the Welcome.</summary>
        public PeerSession(PeerSession from, INetTransport transport, bool founder, double now)
            : this(from.world, transport, from.sampleLocal, from.name, founder, now, from.look)
        {
            foreach (KeyValuePair<int, SimulationBody> p in from.bodies)
                bodies[p.Key] = p.Value;
            foreach (KeyValuePair<int, BodyState> p in from.joinStates)
                joinStates[p.Key] = p.Value;
            foreach (KeyValuePair<int, NetEvent> p in from.roster)
                roster[p.Key] = p.Value;
            ResumeNetId = from.LocalNetId != 0 ? from.LocalNetId : from.ResumeNetId;
            HostPassword = from.HostPassword;
            Join(now);
        }

        /// <summary>The new host's own peer: starts from the takeover's state, without who is not in it.</summary>
        public bool StartFrom(Takeover from)
        {
            if (!LoadState(from.State))
                return false;
            DropStrangers(from.Roster);
            return true;
        }

        /// <summary>Duo: the NetId of the player this one came with (invite, friend, party), told in the Hello.</summary>
        public int Wish { get; set; }

        /// <summary>After a host change: the player this peer was, 0 for a fresh join; set before Join.</summary>
        public int ResumeNetId { get; set; }

        /// <summary>A private round's key, for the host's own peer and the heir (Key) only, null otherwise:
        /// what this peer checks passwords with should it become the host.</summary>
        public PasswordKey HostPassword { get; set; }

        /// <summary>When something last came from the host (local milliseconds); a long silence means it is gone.</summary>
        public double LastHeard { get; private set; }

        /// <summary>The game as a new host takes it over: the newest final state and who is in it.
        /// Null before there is one.</summary>
        public Takeover Takeover()
        {
            int tick = FinalTick;
            if (tick < 0 || snapTicks[tick % Ring] != tick)
                return null;
            WorldSnapshot snap = snaps[tick % Ring];
            var state = new ArrayBufferWriter<byte>();
            StateCodec.Write(snap, state);
            var players = new List<NetEvent>();
            foreach (KeyValuePair<int, NetEvent> p in roster)
                if (bodies.TryGetValue(p.Key, out SimulationBody body) && snap.Contains(body))
                    players.Add(p.Value);
            players.Sort((a, b) => a.NetId.CompareTo(b.NetId));
            return new Takeover
            {
                Tick = tick, State = state.WrittenSpan.ToArray(), Roster = players, FounderNetId = LocalNetId,
                Generation = (byte)(generation + 1), Stage = Stage, NextMap = NextMap, Password = HostPassword,
            };
        }

        /// <summary>Asks the host to let this peer in; once, at once unless asked not to.</summary>
        public void Join(double now)
        {
            if (joining)
                return;
            joining = true;
            helloAt = now;
            var w = new Writer(outgoing);
            outgoing.Clear();
            w.Byte((byte)MsgType.Hello);
            w.Bytes(NetProtocol.BuildId);
            w.Double(now);
            w.Text(name);
            look.Write(ref w);
            // A private round's proof: the password never travels, only its key's HMAC of the host's nonce.
            if (challenge != null && Password != null)
            {
                w.Byte(PasswordKey.ProofSize);
                w.Bytes(PasswordKey.Proof(PasswordKey.Derive(Password, challenge.Value.Salt), challenge.Value.Nonce));
            }
            else
                w.Byte(0);
            w.Int(ResumeNetId);
            w.Int(Wish);
            transport.Send(0, outgoing.WrittenSpan, reliable: true);
        }

        bool joining;
        double helloAt;
        (byte[] Salt, byte[] Nonce)? challenge;

        /// <summary>The password of a private round to answer the host's challenge with; null for none
        /// (an open round, or a friend the host invited).</summary>
        public string Password { get; set; }

        /// <summary>The host's round is private (its Map came with a challenge).</summary>
        public bool PrivateRound => challenge != null;

        /// <summary>The host has said which map, and it is loaded; see Join.</summary>
        public bool MapKnown { get; private set; }

        /// <summary>The host's map while this peer lacks it (a custom map not installed): the game
        /// fetches it and calls MapInstalled, or gives up; null once it is there.</summary>
        public string MissingMap { get; private set; }

        /// <summary>Loads the host's map once it is there; until then MissingMap names it.</summary>
        public void MapInstalled()
        {
            if (MissingMap == null || !world.HasMap(MissingMap))
                return;
            world.LoadMap(MissingMap);
            MissingMap = null;
            MapKnown = true;
        }

        /// <summary>The host restarted the game on this map and stage: this session is done, the
        /// client loads the map and joins again with a new one (NetClient).</summary>
        public (string Map, Match.MatchStage Stage)? RestartTo { get; private set; }

        /// <summary>The stage of the round, as the host's welcome says.</summary>
        public Match.MatchStage Stage { get; private set; }

        /// <summary>The map the lobby's round will be on, as the host says.</summary>
        public string NextMap { get; private set; }

        // The host's timeline this session belongs to: confirmed ticks of another are stale.
        byte generation;

        public SimulationSystem Simulation => sim;

        /// <summary>The world's map, which a host hands to everyone who joins.</summary>
        public string Map => world.Map;

        /// <summary>This peer's player, 0 until the host has said who it is.</summary>
        public int LocalNetId { get; private set; }
        public bool Joined { get; private set; }
        public RejectReason? Rejected { get; private set; }
        public int ConfirmedTick => confirmedTick;

        /// <summary>Last measured round trip in milliseconds.</summary>
        public double RoundTripMs { get; private set; }

        /// <summary>How many ticks ahead of need the host last saw our input.</summary>
        public float Lead { get; private set; }

        public int Rollbacks { get; private set; }
        public int RolledTicks { get; private set; }
        public int DeepestRollback { get; private set; }

        /// <summary>Ticks the most recent rollback went back.</summary>
        public int LastRollback { get; private set; }

        /// <summary>The host went away; the game is over for this peer.</summary>
        public bool HostLost { get; private set; }

        /// <summary>Metres the farthest other player moved per rollback, summed; see WorstCorrection.</summary>
        public double CorrectionSum { get; private set; }
        public float WorstCorrection { get; private set; }

        /// <summary>Degrees the facing of the farthest turned other player snapped per rollback, summed.</summary>
        public double TurnCorrectionSum { get; private set; }

        /// <summary>How many ticks a guess keeps turning; 0 holds the last view.</summary>
        public int TurnAhead { get; set; } = DefaultTurnAhead;
        public const int DefaultTurnAhead = 8;
        public int Stalls { get; private set; }
        public int Repairs { get; private set; }

        /// <summary>Raised for every checksum tick once its state is final.</summary>
        public event Action<int, ulong> Checksum;

        public SimulationBody BodyOf(int netId) => bodies.TryGetValue(netId, out SimulationBody b) ? b : null;

        /// <summary>
        /// Takes in what arrived, corrects any wrong guess, steps up to where
        /// the clock says, and sends this peer's inputs. Call once per frame.
        /// </summary>
        public void Update(double now)
        {
            Exchange(now);
            Step(now, 0.0);
            Settle();
        }

        /// <summary>Update's first half, which may change the scene: the last Step's checksums and
        /// leavers, then what arrived, spawning whoever joined. The client calls it on its game
        /// thread and Step on its simulation thread, strictly in turn (SimulationJob).</summary>
        public void Exchange(double now)
        {
            Settle();
            while (transport.Poll(out TransportEvent e))
            {
                if (e.Kind == TransportEventKind.Data && e.Length > 0)
                {
                    try
                    {
                        Receive(e.Bytes, now);
                    }
                    catch (Exception x)
                    {
                        // A message this build cannot take (a broken or hostile host): leave, never crash.
                        Console.WriteLine($"[net] broken message from the host ({x.GetType().Name}), leaving");
                        HostLost = true;
                        transport.Disconnect(0);
                        return;
                    }
                }
                else if (e.Kind == TransportEventKind.Disconnected)
                    HostLost = true;
            }
            // Back after a host change: the new host may not have listened yet, so say hello again.
            if (ResumeNetId != 0 && !Joined && joining && now - helloAt > 1000.0)
            {
                joining = false;
                Join(now);
            }

            if (!Joined || RestartTo != null)
                return;
            TakeConfirmed();
        }

        /// <summary>Update's second half, which only ticks: rolls back where a confirmed tick showed a
        /// wrong guess, steps to where the clock will be ahead milliseconds from now, sends the inputs.</summary>
        public void Step(double now, double ahead)
        {
            if (!Joined || RestartTo != null)
                return;
            RollBackWrongGuesses();
            Advance(now, ahead);
            SendInputs(now);
            settling = true;
        }

        // A Step's tail, which raises Checksum and despawns: Update ends with it, Exchange starts so.
        void Settle()
        {
            if (!settling)
                return;
            settling = false;
            ReportChecksums();
            DropLeavers();
        }

        bool settling;

        /// <summary>
        /// The newest state no rollback can change any more, as bytes, if it is
        /// at least the given tick. What the host sends a joining peer.
        /// </summary>
        public bool TryEncodeFinal(int atLeast, ArrayBufferWriter<byte> into, out int tick)
        {
            tick = FinalTick;
            int slot = tick % Ring;
            if (tick < atLeast || tick < 0 || snapTicks[slot] != tick)
                return false;
            StateCodec.Write(snaps[slot], into);
            return true;
        }

        // The newest tick whose starting state is in the ring and settled:
        // every tick before it confirmed, and stepped once, so recorded.
        // Between Exchange and Step a rollback may be due: from its tick on the ring is stale.
        int FinalTick => Math.Min(Math.Min(confirmedTick + 1, sim.CurrentTick - 1), rollFrom);

        /// <summary>Where the shared clock stands now, in ticks with a fraction.</summary>
        public double ClockTick(double now) => syncTick + (now - syncTime) / 1000.0 / SimulationSystem.TickSeconds;

        /// <summary>
        /// How far the shown frame lies between the last two stepped ticks,
        /// 0 to 1, for drawing between them.
        /// </summary>
        public float Alpha(double now) => (float)Math.Clamp(ClockTick(now) - (sim.CurrentTick - 1), 0.0, 1.0);

        /// <summary>
        /// The state a tick started from, once no rollback can change it any
        /// more and while it is still in the ring. What the host's bots see.
        /// </summary>
        public bool TryFinalState(int tick, out WorldSnapshot state)
        {
            // Before the first confirmed tick the newest is -1: no slot for it.
            state = snaps[Math.Max(tick, 0) % Ring];
            return tick >= 0 && tick <= FinalTick && snapTicks[tick % Ring] == tick;
        }

        public int NewestFinal => FinalTick;

        /// <summary>
        /// Inputs known before the host confirms them: on the host, its own
        /// bots. A guess for them would only be wrong where the answer is known.
        /// </summary>
        public IBotInputs KnownInputs { get; set; }

        /// <summary>1, 2, 3, Free: each body's weight in the next draw as the last confirmed tick left it, for the
        /// host to carry over a restart (HostSession.KeepOdds). False without a confirmed tick.</summary>
        public bool ConfirmedOdds(Action<int, byte> each)
        {
            int tick = FinalTick;
            if (tick < 0 || snapTicks[tick % Ring] != tick)
                return false;
            WorldSnapshot snap = snaps[tick % Ring];
            for (int i = 0; i < snap.Count; i++)
                each(snap.BodyAt(i).NetId, snap.StateAt(i).Odds);
            return true;
        }

        /// <summary>
        /// The round as no rollback can change it any more. What the HUD
        /// shows for a win, so a banner never flashes up and vanishes again.
        /// </summary>
        public bool TryConfirmedMatch(out Match.MatchState state)
        {
            int tick = FinalTick;
            if (tick >= 0 && snapTicks[tick % Ring] == tick)
            {
                state = snaps[tick % Ring].Match;
                return true;
            }
            state = default;
            return false;
        }

        void Receive(ReadOnlySpan<byte> data, double now)
        {
            var r = new Reader(data);
            LastHeard = now;
            switch ((MsgType)r.Byte())
            {
                case MsgType.Welcome: Welcome(ref r, now); break;
                case MsgType.Reject: Rejected = (RejectReason)r.Byte(); break;
                case MsgType.Map:
                    if (Joined)
                        break;
                    string map = r.Text();
                    byte[] cSalt = null, cNonce = null;
                    bool hasChallenge = r.Byte() == 1;
                    if (hasChallenge)
                    {
                        cSalt = r.Bytes(PasswordKey.SaltSize).ToArray();
                        cNonce = r.Bytes(PasswordKey.NonceSize).ToArray();
                    }
                    if (!r.Failed)
                    {
                        if (hasChallenge)
                            challenge = (cSalt, cNonce);
                        MissingMap = map;
                        MapInstalled();
                    }
                    break;
                case MsgType.Confirmed:
                    if (Joined && r.Byte() == generation)
                        Confirm(ref r, now);
                    break;
                case MsgType.Repair:
                    if (Joined)
                        Repair(ref r, now);
                    break;
                case MsgType.Restart:
                    string to = r.Text();
                    var stage = (Match.MatchStage)Math.Min(r.Byte(), (byte)Match.MatchStage.Round);
                    if (!r.Failed)
                        RestartTo = (to, stage);
                    break;
                case MsgType.Key:
                    byte[] salt = r.Bytes(PasswordKey.SaltSize).ToArray(), key = r.Bytes(PasswordKey.KeySize).ToArray();
                    if (!r.Failed)
                        HostPassword = new PasswordKey(salt, key);
                    break;
                case MsgType.NextMap:
                    string next = r.Text();
                    if (!r.Failed)
                        NextMap = next;
                    break;
            }
        }

        void Welcome(ref Reader r, double now)
        {
            // A founder starts with Joined = true and LocalNetId == 0 until its first Welcome arrives.
            if (Joined && LocalNetId != 0)
                return;
            int localId = r.Int();
            int hostTick = r.Int();
            double echo = r.Double();
            string map = r.Text();
            byte gen = r.Byte();
            var stage = (Match.MatchStage)Math.Min(r.Byte(), (byte)Match.MatchStage.Round);
            string next = r.Text();
            bool hasKey = r.Byte() == 1;
            byte[] kSalt = hasKey ? r.Bytes(PasswordKey.SaltSize).ToArray() : null;
            byte[] kKey = hasKey ? r.Bytes(PasswordKey.KeySize).ToArray() : null;
            int length = r.Int();
            if (r.Failed || !double.IsFinite(echo))
                return;

            LocalNetId = localId;
            RoundTripMs = Math.Max(0.0, now - echo);
            generation = gen;
            Stage = stage;
            NextMap = next;
            if (hasKey)
                HostPassword = new PasswordKey(kSalt, kKey);

            // A founder already has the world; anyone else builds the host's map and takes its state.
            if (length > 0)
            {
                if (!world.HasMap(map))
                {
                    MissingMap = map;   // a joiner that skipped the Map step; the game gives up
                    return;
                }
                world.LoadMap(map);
                if (sim.Match != null)
                    sim.Match.Stage = Stage;
                if (!TakeState(ref r, length))
                    return;
            }

            Joined = true;
            syncTick = hostTick + RoundTripMs / 1000.0 / SimulationSystem.TickSeconds + LeadTarget - InputDelay;
            syncTime = now;
        }

        void Repair(ref Reader r, double now)
        {
            int length = r.Int();
            if (TakeState(ref r, length))
                Repairs++;
        }

        // More players than any game holds, with room for leavers still in the host's roster.
        const int MaxRoster = 4 * NetWorld.MaxPlayers;

        /// <summary>Builds the world a transfer describes: spawns every player of the
        /// roster this peer lacks, in NetId order like everyone else did, and restores.
        /// Confirmed history before the state no longer matters.</summary>
        bool TakeState(ref Reader r, int length)
        {
            ReadOnlySpan<byte> state = r.Bytes(length);
            int count = r.Int();
            if (count < 0 || count > MaxRoster)
                return false;
            var players = new List<NetEvent>(count);
            for (int i = 0; i < count && !r.Failed; i++)
                players.Add(NetProtocol.ReadEvent(ref r));
            if (r.Failed)
                return false;

            players.Sort((a, b) => a.NetId.CompareTo(b.NetId));
            List<int> added = null;
            foreach (NetEvent p in players)
                if (!bodies.ContainsKey(p.NetId))
                {
                    Spawn(p);
                    (added ??= new List<int>()).Add(p.NetId);
                }

            if (!LoadState(state))
            {
                if (added != null)
                    foreach (int id in added)
                        if (bodies.Remove(id, out SimulationBody body))
                        {
                            world.Despawn(body);
                            joinStates.Remove(id);
                            roster.Remove(id);
                        }
                return false;
            }
            if (ResumeNetId != 0)
                DropStrangers(players);
            return true;
        }

        // After a host change: players the new host's state and roster both lack left before it
        // took over (or joined only at the old host); they go.
        void DropStrangers(List<NetEvent> players)
        {
            var gone = new List<int>();
            foreach (KeyValuePair<int, SimulationBody> p in bodies)
                if (p.Key >= NetWorld.FirstPlayerId && !decoded.Contains(p.Value) && !players.Exists(e => e.NetId == p.Key))
                    gone.Add(p.Key);
            foreach (int id in gone)
            {
                world.Despawn(bodies[id]);
                bodies.Remove(id);
                joinStates.Remove(id);
                roster.Remove(id);
                leaveTicks.Remove(id);
            }
        }

        /// <summary>
        /// Restores a final state as bytes and starts over from it; every body
        /// in it must exist here. Probes use it to damage a peer on purpose.
        /// </summary>
        public bool LoadState(ReadOnlySpan<byte> state)
        {
            if (!StateCodec.Read(state, BodyOf, decoded, sim.World.Ladders.Count))
                return false;
            sim.Restore(decoded);

            int tick = decoded.Tick;
            confirmedTick = prunedTick = tick - 1;
            rollFrom = int.MaxValue;
            foreach (Record old in confirmed.Values)
                spareRecords.Push(old);
            confirmed.Clear();
            for (int i = 0; i < Ring; i++)
                snapTicks[i] = usedTicks[i] = -1;
            checkedTick = tick - 1;
            Capture(tick);
            return true;
        }

        const int MaxFutureConfirmed = 256;

        void Confirm(ref Reader r, double now)
        {
            int hostTick = r.Int();
            double echo = r.Double();
            float lead = r.Float();
            int ackInputs = r.Int();
            int first = r.Int();
            int count = r.Byte();
            if (r.Failed)
                return;

            // The welcome's round trip includes any pause before either side
            // ran its next frame, such as loading. A far shorter one now
            // means the clock started wrong: set it again from this one.
            if (double.IsFinite(echo))
            {
                double sample = Math.Max(0.0, now - echo);
                if (sample * 2.0 < RoundTripMs && sample + 50.0 < RoundTripMs)
                {
                    RoundTripMs = sample;
                    syncTick = hostTick + sample / 1000.0 / SimulationSystem.TickSeconds + LeadTarget - InputDelay;
                    syncTime = now;
                    steadyFrom = now + sample + 600.0;
                }
                else
                    RoundTripMs = RoundTripMs * 0.9 + sample * 0.1;
            }
            ackInputTick = Math.Max(ackInputTick, ackInputs);

            // Steer the clock: our input should reach the host LeadTarget
            // ticks early. Slowly, the measurement is a round trip old. After
            // a jump the host's last samples still show the old lead: wait
            // for fresh ones, or every message would jump again.
            if (float.IsFinite(lead))
            {
                Lead = lead;
                double error = LeadTarget - lead;
                if (now >= steadyFrom && Math.Abs(error) > 12.0)
                {
                    syncTick += error;
                    steadyFrom = now + RoundTripMs + 600.0;
                }
                else if (now >= steadyFrom)
                    syncTick += Math.Clamp(error * 0.05, -0.5, 0.5);
            }

            for (int i = 0; i < count; i++)
            {
                int tick = first + i;
                Record rec = spareRecords.Count > 0 ? spareRecords.Pop() : new Record();
                rec.Inputs.Clear();
                rec.Events.Clear();
                int inputs = r.Byte();
                for (int k = 0; k < inputs; k++)
                {
                    int id = r.Int();
                    // Cleaned as the host cleans (a no-op for its clean inputs): a hostile host's NaN goes no further.
                    rec.Inputs.Add(new Used { NetId = id, Input = NetProtocol.Sanitize(NetProtocol.ReadInput(ref r)) });
                }
                int events = r.Byte();
                for (int k = 0; k < events; k++)
                    rec.Events.Add(NetProtocol.ReadEvent(ref r));
                if (r.Failed || tick <= confirmedTick || tick > confirmedTick + MaxFutureConfirmed || !confirmed.TryAdd(tick, rec))
                    spareRecords.Push(rec);
                if (r.Failed)
                    return;
            }
        }

        /// <summary>Takes every confirmed tick that follows on from the last one. Any
        /// already stepped with a different guess, or with a join or leave it did not
        /// know of, is where the world has to go back to (rollFrom, for Step).</summary>
        void TakeConfirmed()
        {
            int from = rollFrom;
            while (confirmed.TryGetValue(confirmedTick + 1, out Record rec))
            {
                int tick = confirmedTick + 1;
                foreach (NetEvent e in rec.Events)
                {
                    if (e.IsLobby)
                        continue;
                    if (e.Join && !bodies.ContainsKey(e.NetId))
                        Spawn(e);
                    else if (!e.Join)
                        leaveTicks[e.NetId] = tick;
                }

                if (tick < sim.CurrentTick && (rec.Events.Count > 0 || !SameAsUsed(tick, rec)))
                    from = Math.Min(from, tick);

                foreach (Used u in rec.Inputs)
                {
                    lastConfirmed.TryGetValue(u.NetId, out Known k);
                    bool follows = k.Tick == tick - 1 && lastConfirmed.ContainsKey(u.NetId);
                    lastConfirmed[u.NetId] = new Known { Last = u.Input, Prev = k.Last, Tick = tick, HasPrev = follows };
                }
                confirmedTick = tick;
            }
            rollFrom = from;
        }

        int rollFrom = int.MaxValue;

        void RollBackWrongGuesses()
        {
            if (rollFrom != int.MaxValue)
            {
                int from = rollFrom;
                rollFrom = int.MaxValue;
                Rollback(from);
            }

            // A rollback starts after the confirmed tick, so stepped confirmed records are never read again.
            int limit = Math.Min(confirmedTick, sim.CurrentTick - 1);
            while (prunedTick < limit)
                if (confirmed.Remove(++prunedTick, out Record old))
                    spareRecords.Push(old);
        }

        bool SameAsUsed(int tick, Record rec)
        {
            int slot = tick % Ring;
            if (usedTicks[slot] != tick)
                return false;
            List<Used> was = used[slot];
            if (was.Count < rec.Inputs.Count)
                return false;

            foreach (Used u in rec.Inputs)
            {
                bool found = false;
                foreach (Used v in was)
                    if (v.NetId == u.NetId)
                    {
                        if (!NetProtocol.Same(u.Input, v.Input))
                            return false;
                        found = true;
                        break;
                    }
                if (!found)
                    return false;
            }
            return true;
        }

        void Rollback(int from)
        {
            int slot = from % Ring;
            int until = sim.CurrentTick;
            if (snapTicks[slot] != from)
                throw new InvalidOperationException($"No snapshot for tick {from} to roll back to.");

            // Where the guess had the other players: the jump a correction shows.
            guessed.Clear();
            List<SimulationBody> order = sim.BodyList;
            for (int i = 0; i < order.Count; i++)
            {
                SimulationBody body = order[i];
                if (body.NetId >= NetWorld.FirstPlayerId && body.NetId != LocalNetId)
                    guessed.Add((body, body.Motor.Position, UMath.YawOf(body.Motor.Rotation)));
            }

            sim.Restore(snaps[slot]);
            for (int t = from; t < until; t++)
                StepTick(t);

            float jump = 0f, turn = 0f;
            foreach ((SimulationBody body, Vector3 at, float yaw) in guessed)
                if (!body.IsParked)
                {
                    jump = Math.Max(jump, Vector3.Distance(body.Motor.Position, at));
                    turn = Math.Max(turn, Math.Abs(UMath.DeltaAngle(yaw, UMath.YawOf(body.Motor.Rotation))));
                }
            CorrectionSum += jump;
            WorstCorrection = Math.Max(WorstCorrection, jump);
            TurnCorrectionSum += turn;

            Rollbacks++;
            LastRollback = until - from;
            RolledTicks += until - from;
            DeepestRollback = Math.Max(DeepestRollback, until - from);
        }

        /// <summary>Steps new ticks up to the clock ahead ms from now, never more than MaxPredict past the confirmed.</summary>
        void Advance(double now, double ahead)
        {
            double wanted = ClockTick(now + ahead);
            for (int n = 0; n < MaxTicksPerUpdate && sim.CurrentTick < wanted; n++)
            {
                int tick = sim.CurrentTick;
                if (tick - confirmedTick > MaxPredict)
                {
                    // Too far ahead: the clock holds here instead of running on,
                    // so the lead the host measures is the clock's own again.
                    Stalls++;
                    syncTick = tick;
                    syncTime = now + ahead;
                    break;
                }

                if (sampleLocal != null && LocalNetId != 0)
                {
                    int at = tick + InputDelay;
                    // Clamped as the host would, so a stray value never makes us roll back ourselves.
                    local[at % Ring] = NetProtocol.Sanitize(sampleLocal());
                    localTicks[at % Ring] = at;
                    firstLocalTick = Math.Min(firstLocalTick, at);
                    newestLocalTick = at;
                }

                StepTick(tick);
                sendNow = true;
            }
        }

        /// <summary>
        /// One tick: records the state it starts from, applies its confirmed
        /// joins and leaves, and steps with the best input there is per body.
        /// </summary>
        void StepTick(int tick)
        {
            Capture(tick);
            confirmed.TryGetValue(tick, out Record rec);

            if (rec != null)
                foreach (NetEvent e in rec.Events)
                {
                    if (e.IsLobby)
                    {
                        sim.Match?.Command(e.Lobby);
                        continue;
                    }
                    SimulationBody body = BodyOf(e.NetId);
                    if (body == null)
                        continue;
                    if (e.Join)
                        sim.Rejoin(body, joinStates[e.NetId]);
                    else
                        sim.Leave(body);
                }

            int slot = tick % Ring;
            List<Used> was = used[slot];
            was.Clear();
            usedTicks[slot] = tick;
            row.Clear();

            List<SimulationBody> order = sim.BodyList;
            for (int i = 0; i < order.Count; i++)
            {
                SimulationBody body = order[i];
                MoveInput input = InputOf(body, tick, rec);
                row.Add(input);
                if (body.NetId >= NetWorld.FirstPlayerId)
                    was.Add(new Used { NetId = body.NetId, Input = input });
            }

            sim.Step(row, SimulationSystem.TickSeconds);
        }

        MoveInput InputOf(SimulationBody body, int tick, Record rec)
        {
            int id = body.NetId;
            if (id < NetWorld.FirstPlayerId)
                return body.ReadInput();

            if (rec != null)
                foreach (Used u in rec.Inputs)
                    if (u.NetId == id)
                        return u.Input;

            if (id == LocalNetId && localTicks[tick % Ring] == tick)
                return local[tick % Ring];

            if (KnownInputs != null && KnownInputs.IsBot(id) && KnownInputs.TryInput(id, tick, out MoveInput thought))
                return thought;

            return lastConfirmed.TryGetValue(id, out Known known) ? Guess(known, tick) : default;
        }

        /// <summary>What another player does in a tick not yet confirmed: the last input
        /// without its presses, still turning as fast as between its last two inputs, for
        /// at most TurnAhead ticks.</summary>
        MoveInput Guess(in Known k, int tick)
        {
            MoveInput m = NetProtocol.Hold(k.Last);
            int ahead = Math.Min(tick - k.Tick, TurnAhead);
            if (k.HasPrev && ahead > 0)
            {
                m.Yaw = k.Last.Yaw + ahead * UMath.DeltaAngle(k.Prev.Yaw, k.Last.Yaw);
                m.Pitch = UMath.Clamp(k.Last.Pitch + ahead * (k.Last.Pitch - k.Prev.Pitch), -89f, 89f);
            }
            return m;
        }

        void Capture(int tick)
        {
            int slot = tick % Ring;
            sim.Capture(snaps[slot]);
            snapTicks[slot] = tick;
        }

        /// <summary>
        /// Own inputs the host has not acknowledged, at most once per tick
        /// stepped or every 25 ms; it also carries how far we have confirmed.
        /// </summary>
        void SendInputs(double now)
        {
            if (!sendNow && now - lastSent < 25.0)
                return;
            sendNow = false;
            lastSent = now;

            int from = Math.Max(Math.Max(ackInputTick + 1, firstLocalTick), newestLocalTick - MaxInputsPerMessage + 1);
            int count = newestLocalTick >= from ? newestLocalTick - from + 1 : 0;

            outgoing.Clear();
            var w = new Writer(outgoing);
            w.Byte((byte)MsgType.Inputs);
            w.Byte(generation);
            w.Double(now);
            w.Int(confirmedTick);
            w.Int(count > 0 ? from : 0);
            w.Byte((byte)count);
            for (int t = from; t < from + count; t++)
                NetProtocol.WriteInput(ref w, local[t % Ring]);
            transport.Send(0, outgoing.WrittenSpan, reliable: false);
        }

        /// <summary>Hashes every 40th state once nothing can change it, and tells the host.</summary>
        void ReportChecksums()
        {
            int final = FinalTick;
            for (int t = checkedTick + 1; t <= final; t++)
            {
                if (snapTicks[t % Ring] != t)
                    break;
                checkedTick = t;
                if (t % ChecksumEvery != 0)
                    continue;

                stateBuffer.Clear();
                StateCodec.Write(snaps[t % Ring], stateBuffer);
                ulong hash = StateCodec.Hash(stateBuffer.WrittenSpan);
                Checksum?.Invoke(t, hash);

                outgoing.Clear();
                var w = new Writer(outgoing);
                w.Byte((byte)MsgType.Checksum);
                w.Byte(generation);
                w.Int(t);
                w.ULong(hash);
                transport.Send(0, outgoing.WrittenSpan, reliable: true);
            }
        }

        /// <summary>A body that left before the confirmed tick and has already been stepped is out of rollback reach.</summary>
        void DropLeavers()
        {
            List<int> gone = null;
            foreach (KeyValuePair<int, int> leave in leaveTicks)
                if (leave.Value <= confirmedTick && leave.Value < sim.CurrentTick)
                    (gone ??= new List<int>()).Add(leave.Key);
            if (gone == null)
                return;

            foreach (int id in gone)
            {
                leaveTicks.Remove(id);
                if (bodies.Remove(id, out SimulationBody body))
                    world.Despawn(body);
                joinStates.Remove(id);
                roster.Remove(id);
                lastConfirmed.Remove(id);
            }
        }

        /// <summary>A player as a join announces it: fresh at its slot, parked until its tick.</summary>
        void Spawn(in NetEvent e)
        {
            SimulationBody body = world.SpawnPlayer(e.NetId, e.Slot, e.Name, e.Look);
            body.NetId = e.NetId;
            body.Wish = e.Wish;
            body.Odds = e.Odds;
            body.Bot = e.Bot;
            bodies[e.NetId] = body;
            roster[e.NetId] = e;
            joinStates[e.NetId] = body.CaptureState();
            sim.Leave(body);
        }
    }
}
