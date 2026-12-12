using System;
using System.Buffers;
using System.Collections.Generic;
using KotH.Shared.Bots;
using KotH.Shared.Match;
using KotH.Shared.Player;
using KotH.Shared.Simulation;

namespace KotH.Shared.Net
{
    /// <summary>The host's referee, simulating nothing: it takes the peers' inputs, decides each tick's final
    /// inputs, joins and leaves, and sends them to everyone, its own peer included. A tick is final once every
    /// input is in or a few ticks after it is due; a missing input becomes the last one without presses. A map
    /// change (Restart) starts the timeline over with the same players once each has loaded and said hello.</summary>
    public sealed class HostSession
    {
        /// <summary>Ticks past due the host waits for a late input before it decides without it.</summary>
        public const int ConfirmDelay = 3;

        const int MaxRecordsPerMessage = 24;
        const int SpareRecords = 8;     // newest plus spares per datagram, against loss
        const int KeepRecords = 600;
        const int LeadSamples = 20;
        const int InputWindow = 128;          // ticks ahead of the next final one a peer's input may be for
        const int KeptHashes = 50;            // the founder's checksums kept for comparing
        const double RepairEveryMs = 1000.0;  // least time between two repairs of one peer
        public const int LocalPeer = -1;

        enum Phase { Waiting, Playing, Left }

        sealed class Client
        {
            public int Peer;
            public bool IsBot;
            public int NetId;
            public int Slot;
            public string Name;
            public FigureLook Look;
            public int Wish;   // duo: the NetId of the player it came with
            public byte Odds;  // 1, 2, 3, Free: its weight in the next draw, kept over restarts (KeepOdds)
            public Phase Phase;
            public int JoinTick = -1;
            public int LeaveTick = int.MaxValue;
            public int FirstInputTick = int.MaxValue;
            public int NewestInput = -1;
            public int AckConfirmed = -1;
            public MoveInput Last;
            public readonly Dictionary<int, MoveInput> Inputs = new Dictionary<int, MoveInput>();
            public double EchoTime, EchoReceived;
            public readonly Queue<float> Leads = new Queue<float>();
            public double LastSent = double.MinValue;
            public int SentThrough = -1;
            public double LastResend;
            public double LastRepair = double.MinValue;
            public bool Proven;   // came in with the password's proof

            // Round trip as the host sees it: from a tick going final to its
            // acknowledgement, the least of the recent ones.
            public double Rtt = 300.0;
            public readonly Queue<double> RttSamples = new Queue<double>();
            public long BytesSent;

            // After a restart, until its hello on the new map.
            public bool Rejoining;

            // After a host change, until it says hello to this host as who it was (TakeBack).
            public bool Awaiting;

            // The newest tick it already has: -1, or the tick before a host change took over.
            public int AckFloor = -1;

            /// <summary>Back to before its join, for the timeline a restart begins.</summary>
            public void Rewind()
            {
                JoinTick = -1;
                LeaveTick = int.MaxValue;
                FirstInputTick = int.MaxValue;
                NewestInput = AckConfirmed = SentThrough = AckFloor = -1;
                Last = default;
                Inputs.Clear();
                Leads.Clear();
                LastSent = double.MinValue;
                LastResend = 0.0;
            }
        }

        sealed class Record
        {
            public readonly List<(int NetId, MoveInput Input)> Inputs = new List<(int, MoveInput)>();
            public readonly List<NetEvent> Events = new List<NetEvent>();
            public double At;   // when it became final
            byte[] encoded = Array.Empty<byte>();
            int length;

            public ReadOnlySpan<byte> Encoded => encoded.AsSpan(0, length);

            public void Encode(ReadOnlySpan<byte> bytes)
            {
                // Room to spare: grown to the exact size, a recycled record met a few bytes more every
                // few seconds (records vary with inputs and events) and allocated in the round.
                if (encoded.Length < bytes.Length)
                    encoded = new byte[(int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(bytes.Length, 512))];
                bytes.CopyTo(encoded);
                length = bytes.Length;
            }
        }

        readonly INetTransport transport;
        readonly LocalLink link = new LocalLink();

        readonly Dictionary<int, Client> clients = new Dictionary<int, Client>();
        readonly List<Client> leftClients = new List<Client>();
        readonly Dictionary<int, Record> records = new Dictionary<int, Record>();
        readonly Stack<Record> spareRecords = new Stack<Record>();   // dropped records, used again
        readonly List<Client> present = new List<Client>();
        readonly List<NetEvent> pending = new List<NetEvent>();
        readonly Dictionary<int, ulong> hostHashes = new Dictionary<int, ulong>();
        readonly Dictionary<(int Peer, int Tick), ulong> peerHashes = new Dictionary<(int, int), ulong>();
        readonly ArrayBufferWriter<byte> outgoing = new ArrayBufferWriter<byte>();
        readonly ArrayBufferWriter<byte> state = new ArrayBufferWriter<byte>();
        readonly List<int> asked = new List<int>();

        // Longest a restart waits for every player's hello before it begins without the late ones.
        const double RestartWaitMs = 20000.0;

        PeerSession founder;
        double start;
        bool founderReady;
        double restartedAt;
        string restartMap;
        byte generation;
        int nextConfirm;
        int nextNetId = NetWorld.FirstPlayerId;
        int nextBotPeer = LocalPeer - 1;
        double now;

        public HostSession(INetTransport transport, double now)
        {
            this.transport = transport;
            start = now;
            this.now = now;
        }

        /// <summary>What the host's own peer talks through: instant, never lost.</summary>
        public INetTransport LocalTransport => link.PeerSide;

        /// <summary>A private round: the password's key; peers prove they know it in their Hello.
        /// Null for an open round.</summary>
        public PasswordKey Password { get; set; }

        /// <summary>Whether a peer may enter a private round without the password (a friend the host invited).</summary>
        public Func<int, bool> Invited { get; set; }

        /// <summary>A private round taken over without its password's key (the heir never typed it): only
        /// returning players (Claims) and friends this host invites get in.</summary>
        public bool Closed { get; set; }

        /// <summary>Who is behind a peer (Steam id, IP address), 0 if unknown; wrong passwords count per identity,
        /// so reconnecting does not reset them. Unset or 0: per peer.</summary>
        public Func<int, ulong> Identity { get; set; }

        // Wrong proofs per identity (forgotten 10 minutes after the last) and everyone's in the last minute: past
        // either limit no new challenge goes out. The minute limit also bounds the entries (≤ 200 live ones).
        readonly Dictionary<ulong, (int Count, double Last)> wrongProofs = new Dictionary<ulong, (int Count, double Last)>();
        readonly Queue<double> recentWrong = new Queue<double>();
        readonly List<ulong> forgotten = new List<ulong>();
        const int WrongPerPeer = 5, WrongPerMinute = 20;
        const double ForgetWrongMs = 10 * 60000.0;

        // The nonce each asking peer got with the map, for its Hello's proof.
        readonly Dictionary<int, byte[]> nonces = new Dictionary<int, byte[]>();

        /// <summary>Where the host's bots get their inputs; needed once AddBot was called.</summary>
        public IBotInputs Bots { get; set; }

        /// <summary>A bot joins like a player, NetId and slot included, but nobody is on
        /// the other end: it plays at once, is never sent anything, and its inputs come
        /// from Bots in the tick they are confirmed.</summary>
        public int AddBot(string name)
        {
            var c = new Client
            {
                Peer = nextBotPeer--, IsBot = true, NetId = nextNetId++, Slot = FreeSlot(NetWorld.BotSlots),
                Name = UniqueName(name), Look = FigureLook.Default, Phase = Phase.Playing,
            };
            clients[c.Peer] = c;
            Players++;
            pending.Add(new NetEvent { Join = true, Bot = true, NetId = c.NetId, Slot = c.Slot, Name = c.Name, Look = c.Look });
            return c.NetId;
        }

        /// <summary>A bot leaves (the host turned bots down in the lobby); false if it is not one of them.</summary>
        public bool RemoveBot(int netId)
        {
            foreach (Client c in clients.Values)
                if (c.IsBot && c.NetId == netId && c.Phase != Phase.Left)
                {
                    Leave(c);
                    return true;
                }
            return false;
        }

        /// <summary>The host's lobby settings go into the next confirmed tick, for every peer alike.</summary>
        public void Command(in LobbyCommand lobby) => pending.Add(new NetEvent { IsLobby = true, Lobby = lobby });


        /// <summary>The stage of the game's round, sent with every welcome; Single never changes maps.</summary>
        public MatchStage Stage { get; private set; }

        /// <summary>The lobby's choice of map for the round; every peer hears of a change.</summary>
        public string NextMap
        {
            get => nextMap;
            set
            {
                if (value == nextMap)
                    return;
                nextMap = value;
                foreach (Client c in clients.Values)
                    if (c.Phase == Phase.Playing && !c.IsBot)
                    {
                        outgoing.Clear();
                        var w = new Writer(outgoing);
                        w.Byte((byte)MsgType.NextMap);
                        w.Text(nextMap ?? "");
                        Send(c.Peer, reliable: true);
                    }
            }
        }

        string nextMap;

        /// <summary>Most players the game takes (HillMatch.MaxPlayers of its mode).</summary>
        public int Capacity { get; set; } = HillMatch.NormalMaxPlayers;

        /// <summary>1, 2, 3, Free: a player's weight in the next draw, from the round just over; its joins
        /// after the restarts carry it (NetEvent.Odds).</summary>
        public void KeepOdds(int netId, byte odds)
        {
            foreach (Client c in clients.Values)
                if (c.NetId == netId)
                    c.Odds = odds;
        }

        /// <summary>Between Restart and its beginning: no tick goes final.</summary>
        public bool Restarting { get; private set; }

        /// <summary>The bots' NetIds, for a new director after a restart.</summary>
        public List<int> BotIds
        {
            get
            {
                var ids = new List<int>();
                foreach (Client c in clients.Values)
                    if (c.IsBot && c.Phase != Phase.Left)
                        ids.Add(c.NetId);
                ids.Sort();
                return ids;
            }
        }

        /// <summary>Raised when a restart begins: the founder's new session starts now (NetClient).</summary>
        public event Action Began;

        /// <summary>The game's first stage, before anyone joined.</summary>
        public void StartIn(MatchStage stage, string nextMap)
        {
            Stage = stage;
            this.nextMap = nextMap;
        }

        /// <summary>The game goes on on another map (or the same afresh) in another stage: every peer
        /// is told, the timeline stops, players keep NetId, slot, name and look. It begins again once
        /// the founder's map is loaded (FounderReady) and every player said hello, or after 20 s.</summary>
        public void Restart(string map, MatchStage stage)
        {
            Restarting = true;
            restartMap = map;
            restartedAt = now;
            founderReady = false;
            Stage = stage;
            generation++;
            var gone = new List<int>();
            foreach (Client c in clients.Values)
            {
                if (c.Phase == Phase.Left || c.Awaiting)
                {
                    if (c.Awaiting)
                        Players--;
                    gone.Add(c.Peer);
                    continue;
                }
                c.Rewind();
                if (c.IsBot)
                    continue;
                c.Phase = Phase.Waiting;
                c.Rejoining = true;
                outgoing.Clear();
                var w = new Writer(outgoing);
                w.Byte((byte)MsgType.Restart);
                w.Text(map);
                w.Byte((byte)stage);
                Send(c.Peer, reliable: true);
            }
            foreach (int peer in gone)
                clients.Remove(peer);
            leftClients.Clear();
            foreach (Record old in records.Values)
                spareRecords.Push(old);
            records.Clear();
            pending.Clear();
            hostHashes.Clear();
            peerHashes.Clear();
            nextConfirm = 0;
        }

        /// <summary>The founder has loaded the restart's map; it says hello once the timeline begins.</summary>
        public void FounderReady() => founderReady = true;

        /// <summary>A host change: this host goes on from the takeover's tick with everyone in its state.
        /// The founder is the own peer (which loaded the state), bots play on, the other players are
        /// awaited until they say hello as who they were (Claims) and get the state; after 20 s they leave.</summary>
        public void Resume(Takeover from, double time)
        {
            now = resumedAt = time;
            start = time - from.Tick * SimulationSystem.TickSeconds * 1000.0;
            nextConfirm = from.Tick;
            generation = from.Generation;
            Stage = from.Stage;
            nextMap = from.NextMap;
            Password ??= from.Password;
            int awaitingPeer = int.MinValue / 2;
            foreach (NetEvent e in from.Roster)
            {
                var c = new Client
                {
                    NetId = e.NetId, Slot = e.Slot, Name = e.Name, Look = e.Look, IsBot = e.Bot, Wish = e.Wish, Odds = e.Odds,
                    JoinTick = Math.Max(0, from.Tick - 1), AckFloor = from.Tick - 1,
                };
                if (e.Bot)
                {
                    c.Peer = nextBotPeer--;
                    c.Phase = Phase.Playing;
                }
                else
                {
                    c.Peer = e.NetId == from.FounderNetId ? LocalPeer : awaitingPeer++;
                    c.Phase = Phase.Waiting;
                    c.Awaiting = c.Peer != LocalPeer;
                }
                clients[c.Peer] = c;
                Players++;
                nextNetId = Math.Max(nextNetId, e.NetId + 1);
            }
        }

        double resumedAt = double.NaN;

        /// <summary>After a host change: whether a peer is the player it says it was (the lobby's member
        /// data); null believes everyone.</summary>
        public Func<int, int, bool> Claims { get; set; }

        /// <summary>Players of a host change who have not said hello to this host yet.</summary>
        public int Awaited
        {
            get
            {
                int n = 0;
                foreach (Client c in clients.Values)
                    n += c.Awaiting ? 1 : 0;
                return n;
            }
        }

        // An awaited player says hello as who it was: it goes on as that player and gets the state.
        bool TakeBack(int peer, int netId, double sent)
        {
            Client back = null;
            foreach (Client c in clients.Values)
                if (c.Awaiting && c.NetId == netId)
                    back = c;
            if (back == null || clients.ContainsKey(peer) || !(Claims?.Invoke(peer, netId) ?? true))
                return false;
            clients.Remove(back.Peer);
            back.Peer = peer;
            back.Awaiting = false;
            back.EchoTime = sent;
            back.EchoReceived = now;
            clients[peer] = back;
            return true;
        }

        // Awaited players still not back after the wait leave the game.
        void GiveUpAwaited()
        {
            if (double.IsNaN(resumedAt) || now - resumedAt <= RestartWaitMs)
                return;
            resumedAt = double.NaN;
            foreach (Client c in new List<Client>(clients.Values))
                if (c.Awaiting)
                {
                    c.Awaiting = false;
                    Leave(c);
                }
        }

        // Every remote player back (or the wait over) and the founder ready: tick 0 again, the bots
        // join at once, the players as their hellos are in; askers waiting for the map hear it now.
        void Begin()
        {
            Restarting = false;
            start = now;
            foreach (Client c in clients.Values)
                if (c.IsBot)
                    pending.Add(new NetEvent { Join = true, Bot = true, NetId = c.NetId, Slot = c.Slot, Name = c.Name, Look = c.Look, Odds = c.Odds });
            Began?.Invoke();
            // Process the founder's immediate Hello so the host joins at tick 0 alongside remote players and bots.
            while (link.HostSide.Poll(out TransportEvent e))
                Handle(e);
            foreach (int peer in asked)
                AnswerAsk(peer);
            asked.Clear();
        }

        bool AllBack()
        {
            if (!founderReady)
                return false;
            if (now - restartedAt > RestartWaitMs)
                return true;
            foreach (Client c in clients.Values)
                if (c.Rejoining && c.Peer != LocalPeer)
                    return false;
            return true;
        }

        public int NextConfirm => nextConfirm;
        public int Players { get; private set; }
        public int Desyncs { get; private set; }
        public int Substituted { get; private set; }

        readonly ArrayBufferWriter<byte> oneRecord = new ArrayBufferWriter<byte>();

        static void WriteRecord(ref Writer w, Record rec)
        {
            w.Byte((byte)rec.Inputs.Count);
            foreach ((int id, MoveInput input) in rec.Inputs)
            {
                w.Int(id);
                NetProtocol.WriteInput(ref w, input);
            }
            w.Byte((byte)rec.Events.Count);
            foreach (NetEvent e in rec.Events)
                NetProtocol.WriteEvent(ref w, e);
        }

        /// <summary>Inputs the host had to clamp before confirming them; honest peers send none.</summary>
        public int Sanitized { get; private set; }

        /// <summary>The median round trip to the remote players in milliseconds, NaN with none: how
        /// well this host serves them (a bad line hands the game to another, NetClient).</summary>
        public double MedianRtt
        {
            get
            {
                var rtts = new List<double>();
                foreach (Client c in clients.Values)
                    if (c.Phase == Phase.Playing && !c.IsBot && c.Peer != LocalPeer && c.RttSamples.Count > 0)
                        rtts.Add(c.Rtt);
                if (rtts.Count == 0)
                    return double.NaN;
                rtts.Sort();
                return rtts.Count % 2 == 1 ? rtts[rtts.Count / 2] : (rtts[rtts.Count / 2 - 1] + rtts[rtts.Count / 2]) * 0.5;
            }
        }

        /// <summary>Bytes of confirmed ticks sent to the peer with this NetId so far.</summary>
        public long BytesSentTo(int netId)
        {
            foreach (Client c in clients.Values)
                if (c.NetId == netId)
                    return c.BytesSent;
            return 0;
        }

        /// <summary>The host's own peer: its world is the game's, its states go to joiners.</summary>
        public void AttachFounder(PeerSession peer)
        {
            founder = peer;
            founder.Checksum += (tick, hash) =>
            {
                hostHashes[tick] = hash;
                hostHashes.Remove(tick - KeptHashes * PeerSession.ChecksumEvery);
            };
        }

        double HostTick => (now - start) / 1000.0 / SimulationSystem.TickSeconds;

        public void Update(double time)
        {
            now = time;
            while (link.HostSide.Poll(out TransportEvent e))
                Handle(e);
            while (transport.Poll(out TransportEvent e))
                Handle(e);
            if (Restarting)
            {
                if (!AllBack())
                    return;
                Begin();
            }

            GiveUpAwaited();
            ConfirmReady();
            Welcome();
            CompareChecksums();
            Broadcast();
        }

        void Handle(in TransportEvent e)
        {
            switch (e.Kind)
            {
                case TransportEventKind.Disconnected:
                    if (clients.TryGetValue(e.Peer, out Client gone))
                        Leave(gone);
                    nonces.Remove(e.Peer);
                    asked.Remove(e.Peer);
                    ForgetHashes(e.Peer);
                    break;
                case TransportEventKind.Data when e.Length > 0:
                    try
                    {
                        Receive(e.Peer, e.Bytes);
                    }
                    catch (Exception x) when (e.Peer != LocalPeer)
                    {
                        // A message this build cannot take (a broken or hostile peer): it goes, the game goes on.
                        Console.WriteLine($"[net] broken message from a peer ({x.GetType().Name}), disconnecting it");
                        if (clients.TryGetValue(e.Peer, out Client broken))
                            Leave(broken);
                        transport.Disconnect(e.Peer);
                    }
                    break;
            }
        }

        void Receive(int peer, ReadOnlySpan<byte> data)
        {
            var r = new Reader(data);
            var type = (MsgType)r.Byte();
            if (type == MsgType.Hello)
            {
                Hello(peer, ref r);
                return;
            }
            if (type == MsgType.Ask)
            {
                Ask(peer, ref r);
                return;
            }
            if (!clients.TryGetValue(peer, out Client c) || c.Phase == Phase.Left)
                return;
            // Sent before the last restart (its old timeline was still running): its ticks and
            // acknowledgement mean nothing now, an old "newest input" kept the new one unsent.
            if ((type == MsgType.Inputs || type == MsgType.Checksum) && r.Byte() != generation)
                return;

            if (type == MsgType.Inputs)
                Inputs(c, ref r);
            else if (type == MsgType.Checksum)
            {
                int tick = r.Int();
                ulong hash = r.ULong();
                // Only final ticks the founder's hashes still cover; anything else is never compared.
                if (!r.Failed && tick < nextConfirm && tick >= nextConfirm - KeptHashes * PeerSession.ChecksumEvery &&
                    tick % PeerSession.ChecksumEvery == 0)
                    peerHashes[(peer, tick)] = hash;
            }
        }

        // A peer about to join asks for the map first: it loads it before its Hello.
        void Ask(int peer, ref Reader r)
        {
            ReadOnlySpan<byte> build = r.Bytes(NetProtocol.BuildId.Length);
            if (r.Failed || clients.ContainsKey(peer) || Refused(peer, build))
                return;
            if (Restarting)
            {
                if (!asked.Contains(peer))
                    asked.Add(peer);   // the map is about to change
            }
            else
                AnswerAsk(peer);
        }

        void AnswerAsk(int peer)
        {
            if (Password != null && !(Invited?.Invoke(peer) ?? false) && Guessing(peer))
            {
                Reject(peer, RejectReason.Password);
                return;
            }
            outgoing.Clear();
            var w = new Writer(outgoing);
            w.Byte((byte)MsgType.Map);
            w.Text(founder?.Map ?? "");
            // A private round: salt and a fresh nonce, for the Hello's proof.
            w.Byte(Password != null ? (byte)1 : (byte)0);
            if (Password != null)
            {
                byte[] nonce = PasswordKey.Nonce();
                nonces[peer] = nonce;
                w.Bytes(Password.Salt);
                w.Bytes(nonce);
            }
            Send(peer, reliable: true);
        }

        // Rejects a peer of another build or into a full game (never the host's own player); true then.
        bool Refused(int peer, ReadOnlySpan<byte> build)
        {
            RejectReason? why = !build.SequenceEqual(NetProtocol.BuildId) ? RejectReason.Version
                              : Players >= Capacity && peer != LocalPeer ? RejectReason.Full
                              : null;
            if (why == null)
                return false;
            Reject(peer, why.Value);
            return true;
        }

        void Reject(int peer, RejectReason why)
        {
            outgoing.Clear();
            var w = new Writer(outgoing);
            w.Byte((byte)MsgType.Reject);
            w.Byte((byte)why);
            Send(peer, reliable: true);
        }

        // A private round lets in its host's own peer, an invited friend, or a peer that proves the password
        // on the nonce it was given (proven: it knows the password); a closed one only the first two.
        bool Admitted(int peer, ReadOnlySpan<byte> proof, out bool proven)
        {
            proven = peer == LocalPeer && Password != null;
            if (peer == LocalPeer || (Invited?.Invoke(peer) ?? false))
                return true;
            if (Password == null)
                return !Closed;
            if (!nonces.Remove(peer, out byte[] nonce))
                return false;
            if (Password.Check(nonce, proof))
                return proven = true;
            ulong who = Who(peer);
            int count = wrongProofs.TryGetValue(who, out (int Count, double Last) was) && now - was.Last < ForgetWrongMs ? was.Count : 0;
            wrongProofs[who] = (count + 1, now);
            recentWrong.Enqueue(now);
            return false;
        }

        /// <summary>A private round's key to the heir (a peer that proved the password; the caller decides), so
        /// it can check passwords once it hosts. False when there is no key or no such playing peer.</summary>
        public bool HandKey(int peer)
        {
            if (Password == null || peer == LocalPeer || !clients.TryGetValue(peer, out Client c) || c.IsBot || c.Phase != Phase.Playing)
                return false;
            outgoing.Clear();
            var w = new Writer(outgoing);
            w.Byte((byte)MsgType.Key);
            w.Bytes(Password.Salt);
            w.Bytes(Password.Key);
            Send(peer, reliable: true);
            return true;
        }

        /// <summary>The players in the game for the lobby's roster: peer (LocalPeer: the own), NetId, whether
        /// it proved the password, and whether it is still awaited after a host change (its peer means nothing).</summary>
        public void Seats(List<(int Peer, int NetId, bool Proven, bool Awaiting)> into)
        {
            into.Clear();
            foreach (Client c in clients.Values)
                if (!c.IsBot && c.Phase != Phase.Left)
                    into.Add((c.Peer, c.NetId, c.Proven || c.Peer == LocalPeer && Password != null, c.Awaiting));
        }

        /// <summary>The least recent round trip to a peer in milliseconds, NaN when unknown.</summary>
        public double RttOf(int peer) => clients.TryGetValue(peer, out Client c) && c.RttSamples.Count > 0 ? c.Rtt : double.NaN;

        // Too many wrong proofs from this identity in the last 10 minutes, or from everyone in the last minute.
        bool Guessing(int peer)
        {
            while (recentWrong.Count > 0 && now - recentWrong.Peek() > 60000.0)
                recentWrong.Dequeue();
            forgotten.Clear();
            foreach (KeyValuePair<ulong, (int Count, double Last)> w in wrongProofs)
                if (now - w.Value.Last >= ForgetWrongMs)
                    forgotten.Add(w.Key);
            foreach (ulong key in forgotten)
                wrongProofs.Remove(key);
            return recentWrong.Count >= WrongPerMinute || wrongProofs.TryGetValue(Who(peer), out (int Count, double Last) w2) && w2.Count >= WrongPerPeer;
        }

        // The peer's identity, or the peer itself (top bit set, apart from any Steam id or address) when unknown.
        ulong Who(int peer)
        {
            ulong id = Identity?.Invoke(peer) ?? 0;
            return id != 0 ? id : 1UL << 63 | (uint)peer;
        }

        void Hello(int peer, ref Reader r)
        {
            ReadOnlySpan<byte> build = r.Bytes(NetProtocol.BuildId.Length);
            double sent = r.Double();
            string name = r.Text();
            FigureLook look = FigureLook.Read(ref r);
            ReadOnlySpan<byte> proof = r.Bytes(r.Byte());
            int resume = r.Int();
            int wish = r.Int();
            if (!r.Failed && resume != 0 && build.SequenceEqual(NetProtocol.BuildId) && TakeBack(peer, resume, sent))
                return;
            if (!r.Failed && clients.TryGetValue(peer, out Client back))
            {
                // A player back after a restart: joins the new timeline as who it was.
                if (back.Rejoining && build.SequenceEqual(NetProtocol.BuildId))
                {
                    back.Rejoining = false;
                    back.EchoTime = sent;
                    back.EchoReceived = now;
                    pending.Add(new NetEvent { Join = true, NetId = back.NetId, Slot = back.Slot, Name = back.Name, Look = back.Look, Wish = back.Wish, Odds = back.Odds });
                }
                return;
            }
            if (r.Failed || Refused(peer, build))
                return;
            if (!Admitted(peer, proof, out bool proven))
            {
                Reject(peer, RejectReason.Password);
                return;
            }

            name = UniqueName(string.IsNullOrWhiteSpace(name) ? "Player" : name.Trim());
            var c = new Client
            {
                Peer = peer, NetId = nextNetId++, Slot = FreeSlot(), Name = name, Look = look, Wish = wish,
                Phase = Phase.Waiting, EchoTime = sent, EchoReceived = now, Proven = proven,
            };
            clients[peer] = c;
            Players++;
            pending.Add(new NetEvent { Join = true, NetId = c.NetId, Slot = c.Slot, Name = name, Look = look, Wish = c.Wish });
        }

        // A bot's slot: the first free one in the given order.
        int FreeSlot(ReadOnlySpan<int> order)
        {
            foreach (int slot in order)
            {
                bool taken = false;
                foreach (Client c in clients.Values)
                    if (c.Phase != Phase.Left && c.Slot == slot)
                        taken = true;
                if (!taken)
                    return slot;
            }
            return FreeSlot();
        }

        int FreeSlot()
        {
            for (int slot = 0; slot < NetWorld.MaxPlayers; slot++)
            {
                bool taken = false;
                foreach (Client c in clients.Values)
                    if (c.Phase != Phase.Left && c.Slot == slot)
                        taken = true;
                if (!taken)
                    return slot;
            }
            throw new InvalidOperationException($"No free player slot (at most {NetWorld.MaxPlayers})");
        }

        void Inputs(Client c, ref Reader r)
        {
            double sent = r.Double();
            int ack = r.Int();
            int first = r.Int();
            int count = r.Byte();

            c.EchoTime = sent;
            c.EchoReceived = now;
            if (ack > c.AckConfirmed && records.TryGetValue(ack, out Record acked))
            {
                c.RttSamples.Enqueue(now - acked.At);
                while (c.RttSamples.Count > LeadSamples)
                    c.RttSamples.Dequeue();
                c.Rtt = double.MaxValue;
                foreach (double sample in c.RttSamples)
                    c.Rtt = Math.Min(c.Rtt, sample);
            }
            // No peer holds a tick not yet confirmed; a hostile ack past it would wrap AckConfirmed + 1 in Broadcast.
            c.AckConfirmed = Math.Max(c.AckConfirmed, Math.Min(ack, nextConfirm - 1));

            // Inputs further ahead than any clock runs are no peer's: a hostile one would fill the host.
            if (first > nextConfirm + InputWindow)
                return;
            for (int i = 0; i < count; i++)
            {
                MoveInput input = NetProtocol.ReadInput(ref r);
                int tick = first + i;
                if (r.Failed)
                    return;
                if (tick >= nextConfirm && tick >= c.JoinTick && tick <= nextConfirm + InputWindow)
                {
                    MoveInput clean = NetProtocol.Sanitize(input);
                    if (!NetProtocol.Same(clean, input))
                        Sanitized++;
                    c.Inputs[tick] = clean;
                }
                c.FirstInputTick = Math.Min(c.FirstInputTick, tick);
                c.NewestInput = Math.Max(c.NewestInput, tick);
            }

            if (count > 0)
            {
                c.Leads.Enqueue((float)(first + count - 1 - HostTick));
                while (c.Leads.Count > LeadSamples)
                    c.Leads.Dequeue();
            }
        }

        /// <summary>Maximum Steam persona name length in Unicode scalar values.</summary>
        public const int MaxPlayerNameRunes = 32;

        /// <summary>Characters a name or chat line never shows: controls and invisible format characters
        /// (BiDi overrides and marks, zero-width spaces and joiners, tags), which could reorder or hide text.</summary>
        public static bool Hidden(System.Text.Rune r)
            => System.Text.Rune.IsControl(r) || System.Text.Rune.GetUnicodeCategory(r) == System.Globalization.UnicodeCategory.Format;

        /// <summary>Strips control and invisible format characters and clamps safely to 32 Unicode scalars.</summary>
        public static string CleanName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Player";
            var sb = new System.Text.StringBuilder(Math.Min(raw.Length, MaxPlayerNameRunes * 2));
            int runes = 0;
            foreach (System.Text.Rune r in raw.EnumerateRunes())
            {
                if (Hidden(r))
                    continue;
                if (runes == 0 && System.Text.Rune.IsWhiteSpace(r))
                    continue;
                if (runes >= MaxPlayerNameRunes)
                    break;
                sb.Append(r);
                runes++;
            }
            string cleaned = sb.ToString().TrimEnd();
            return cleaned.Length > 0 ? cleaned : "Player";
        }

        /// <summary>A name nobody in the game has, "Luca 2" for the second Luca.</summary>
        string UniqueName(string wanted)
        {
            wanted = CleanName(wanted);
            for (int n = 1; ; n++)
            {
                string name = n == 1 ? wanted : $"{wanted} {n}";
                bool taken = false;
                foreach (Client other in clients.Values)
                    taken |= other.Phase != Phase.Left && other.Name == name;
                if (!taken)
                    return name;
            }
        }

        void Leave(Client c)
        {
            if (c.Phase == Phase.Left)
                return;
            c.Phase = Phase.Left;
            clients.Remove(c.Peer);
            Players--;
            // Not in the timeline yet (a restart's or its first): its join goes, no leave needed.
            if (c.JoinTick < 0)
            {
                pending.RemoveAll(e => e.Join && e.NetId == c.NetId);
                c.LeaveTick = -1;
            }
            else
            {
                pending.Add(new NetEvent { Join = false, NetId = c.NetId });
                leftClients.Add(c);
            }
        }

        /// <summary>Finalises ticks in order: as soon as every player's input is in, at
        /// most LeadTarget ticks before they are due, or ConfirmDelay ticks after they
        /// were due with whatever is there.</summary>
        void ConfirmReady()
        {
            double hostTick = HostTick;
            while (true)
            {
                int t = nextConfirm;
                bool complete = true;
                foreach (Client c in clients.Values)
                    if (Present(c, t) && c.Phase == Phase.Playing && t >= c.FirstInputTick && !c.Inputs.ContainsKey(t))
                        complete = false;

                bool due = t + ConfirmDelay <= hostTick;
                if (!(complete && t < hostTick + PeerSession.LeadTarget) && !due)
                    return;

                // A bot's input needs a final state from before; never guessed.
                foreach (Client c in clients.Values)
                    if (c.IsBot && c.Phase != Phase.Left && t < c.LeaveTick && Bots != null && !Bots.TryInput(c.NetId, t, out _))
                        return;

                Finalise(t);
            }
        }

        static bool Present(Client c, int tick) => c.JoinTick >= 0 && c.JoinTick <= tick && tick < c.LeaveTick;

        void Finalise(int t)
        {
            Record rec = spareRecords.Count > 0 ? spareRecords.Pop() : new Record();
            rec.Events.Clear();
            rec.Inputs.Clear();

            // Joins and leaves decided since the last tick take effect here.
            foreach (NetEvent e in pending)
            {
                rec.Events.Add(e);
                foreach (Client c in clients.Values)
                    if (c.NetId == e.NetId)
                    {
                        if (e.Join)
                            c.JoinTick = t;
                        else
                            c.LeaveTick = t;
                    }
                if (!e.Join)
                    for (int i = 0; i < leftClients.Count; i++)
                        if (leftClients[i].NetId == e.NetId)
                            leftClients[i].LeaveTick = t;
            }
            pending.Clear();

            present.Clear();
            foreach (Client c in clients.Values)
                if (Present(c, t))
                    present.Add(c);
            present.Sort((a, b) => a.NetId.CompareTo(b.NetId));

            foreach (Client c in present)
            {
                if (c.IsBot)
                {
                    MoveInput thought = default;
                    Bots?.TryInput(c.NetId, t, out thought);
                    rec.Inputs.Add((c.NetId, thought));
                    continue;
                }
                if (c.Inputs.Remove(t, out MoveInput input))
                    c.Last = input;
                else
                {
                    input = NetProtocol.Hold(c.Last);
                    if (c.Phase == Phase.Playing && t >= c.FirstInputTick)
                        Substituted++;
                }
                rec.Inputs.Add((c.NetId, input));
            }

            rec.At = now;
            oneRecord.Clear();
            var rw = new Writer(oneRecord);
            WriteRecord(ref rw, rec);
            rec.Encode(oneRecord.WrittenSpan);
            records[t] = rec;
            if (records.Remove(t - KeepRecords, out Record dropped))
                spareRecords.Push(dropped);
            nextConfirm = t + 1;

            // Inputs for ticks now final arrived too late; forget them.
            foreach (Client c in clients.Values)
                c.Inputs.Remove(t);
        }

        /// <summary>A waiting player gets the world once a final state includes it: the
        /// founder's, at the first tick after its join or later. The founder itself
        /// already has the world and only learns its NetId.</summary>
        void Welcome()
        {
            foreach (Client c in clients.Values)
            {
                if (c.Phase != Phase.Waiting || c.JoinTick < 0 || c.Awaiting)
                    continue;

                state.Clear();
                int tick;
                bool isFounder = c.Peer == LocalPeer;
                if (!isFounder && (founder == null || !founder.TryEncodeFinal(c.JoinTick + 1, state, out tick)))
                    continue;
                if (isFounder)
                    tick = c.JoinTick;
                else
                    tick = ReadTick(state.WrittenSpan);

                outgoing.Clear();
                var w = new Writer(outgoing);
                w.Byte((byte)MsgType.Welcome);
                w.Int(c.NetId);
                w.Int((int)HostTick);
                w.Double(c.EchoTime + (now - c.EchoReceived));
                w.Text(founder?.Map ?? "");
                w.Byte(generation);
                w.Byte((byte)Stage);
                w.Text(nextMap ?? "");
                // The own peer keeps the key for a later host change; a guest gets it only as heir (HandKey).
                bool handKey = Password != null && isFounder;
                w.Byte(handKey ? (byte)1 : (byte)0);
                if (handKey)
                {
                    w.Bytes(Password.Salt);
                    w.Bytes(Password.Key);
                }
                WriteState(ref w, isFounder, tick);
                Send(c.Peer, reliable: true);

                c.Phase = Phase.Playing;
                c.AckConfirmed = isFounder ? c.AckFloor : tick - 1;
            }
        }

        void WriteState(ref Writer w, bool none, int snapTick)
        {
            if (none)
            {
                w.Int(0);
                w.Int(0);
                return;
            }

            w.Int(state.WrittenCount);
            w.Bytes(state.WrittenSpan);
            var roster = new List<Client>();
            foreach (Client c in clients.Values)
                if (c.Phase != Phase.Left && c.JoinTick >= 0)
                    roster.Add(c);
            // Include recently-left players whose bodies still exist in the snapshot at snapTick.
            foreach (Client c in leftClients)
                if (c.JoinTick >= 0 && c.LeaveTick >= snapTick)
                    roster.Add(c);
            w.Int(roster.Count);
            foreach (Client c in roster)
                NetProtocol.WriteEvent(ref w, new NetEvent { Join = true, Bot = c.IsBot, NetId = c.NetId, Slot = c.Slot, Name = c.Name, Look = c.Look, Wish = c.Wish, Odds = c.Odds });
        }

        // The tick sits after the codec's magic and version.
        static int ReadTick(ReadOnlySpan<byte> state) => System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(state[8..]);

        /// <summary>A peer whose checksum differs from the founder's gets the founder's state.</summary>
        void CompareChecksums()
        {
            List<(int, int)> done = checked_;
            done.Clear();
            foreach (KeyValuePair<(int Peer, int Tick), ulong> p in peerHashes)
            {
                if (!hostHashes.TryGetValue(p.Key.Tick, out ulong mine))
                {
                    if (p.Key.Tick < nextConfirm - KeptHashes * PeerSession.ChecksumEvery)
                        done.Add(p.Key);
                    continue;
                }
                done.Add(p.Key);
                if (mine == p.Value || !clients.TryGetValue(p.Key.Peer, out Client c) || c.Phase != Phase.Playing)
                    continue;

                Desyncs++;
                // A full state per second at most: a wrong checksum costs 14 bytes, a repair the whole world.
                if (now - c.LastRepair < RepairEveryMs)
                    continue;
                c.LastRepair = now;
                state.Clear();
                if (founder == null || !founder.TryEncodeFinal(0, state, out int tick))
                    continue;
                outgoing.Clear();
                var w = new Writer(outgoing);
                w.Byte((byte)MsgType.Repair);
                WriteState(ref w, false, tick);
                Send(c.Peer, reliable: true);
                c.AckConfirmed = c.SentThrough = tick - 1;   // as the stall repair: the records after it go out at once
            }

            foreach ((int, int) key in done)
                peerHashes.Remove(key);
        }

        readonly List<(int, int)> checked_ = new List<(int, int)>(); // CompareChecksums' reused list

        // A gone peer's checksums: UDP hands its number to the next one, who must not inherit them.
        void ForgetHashes(int peer)
        {
            checked_.Clear();
            foreach ((int Peer, int Tick) key in peerHashes.Keys)
                if (key.Peer == peer)
                    checked_.Add(key);
            foreach ((int, int) key in checked_)
                peerHashes.Remove(key);
            checked_.Clear();
        }

        /// <summary>Final ticks and the clock feedback to every peer: whenever new ticks
        /// are final, when an acknowledgement is overdue, else every 50 ms as a
        /// heartbeat. Each datagram stays within MaxDatagram.</summary>
        void Broadcast()
        {
            foreach (Client c in clients.Values)
            {
                if (c.Phase != Phase.Playing || c.IsBot)
                    continue;

                // The newest ticks go out at once, with as many older ones as
                // still fit, in case one got lost. From the oldest unacknowledged
                // only once its acknowledgement is overdue.
                int unacked = c.AckConfirmed + 1;
                int last = nextConfirm - 1;
                c.SentThrough = Math.Max(c.SentThrough, c.AckConfirmed);
                bool fresh = last > c.SentThrough;
                bool overdue = unacked <= c.SentThrough && records.TryGetValue(unacked, out Record oldest) &&
                               now - oldest.At > c.Rtt * 1.5 + 40.0 && now - c.LastResend > c.Rtt;
                if (!fresh && !overdue && now - c.LastSent < 50.0)
                    continue;
                if (unacked <= last && !records.ContainsKey(unacked))
                {
                    // Peer fell past KeepRecords: proactively repair it so it does not stall forever.
                    if (now - c.LastRepair >= RepairEveryMs && founder != null)
                    {
                        state.Clear();
                        if (founder.TryEncodeFinal(0, state, out int repairTick))
                        {
                            c.LastRepair = now;
                            outgoing.Clear();
                            var rw = new Writer(outgoing);
                            rw.Byte((byte)MsgType.Repair);
                            WriteState(ref rw, false, repairTick);
                            Send(c.Peer, reliable: true);
                            c.AckConfirmed = repairTick - 1;
                            c.SentThrough = repairTick - 1;
                        }
                    }
                    continue;
                }

                const int Head = 1 + 1 + 4 + 8 + 4 + 4 + 4 + 1;
                int first, fitting = 0, size = Head;
                if (c.Peer == LocalPeer && fresh)
                {
                    // The own peer's line loses nothing: everything new, in order,
                    // or after a load pause it would wait for resends, and the
                    // bots for the final states it then lacks.
                    for (first = c.SentThrough + 1; first <= last; first += fitting)
                    {
                        fitting = Math.Min(MaxRecordsPerMessage, last - first + 1);
                        SendRecords(c, first, fitting);
                    }
                    continue;
                }
                if (overdue)
                {
                    c.LastResend = now;
                    first = unacked;
                    while (first + fitting <= last && fitting < MaxRecordsPerMessage &&
                           (fitting == 0 || size + records[first + fitting].Encoded.Length <= NetProtocol.MaxDatagram))
                        size += records[first + fitting++].Encoded.Length;
                }
                else
                {
                    first = last + 1;
                    while (first - 1 >= unacked && fitting < SpareRecords &&
                           (fitting == 0 || size + records[first - 1].Encoded.Length <= NetProtocol.MaxDatagram))
                    {
                        size += records[--first].Encoded.Length;
                        fitting++;
                    }
                    if (fitting == 0)
                        first = unacked;
                }
                SendRecords(c, first, fitting);
            }

            // Gone players stay until every peer has their leave and no snapshot still holds them.
            for (int i = leftClients.Count - 1; i >= 0; i--)
                if (leftClients[i].LeaveTick >= 0 && leftClients[i].LeaveTick < nextConfirm - KeepRecords)
                    leftClients.RemoveAt(i);
        }

        /// <summary>Confirmed ticks from first on, with the clock feedback, to one peer.</summary>
        void SendRecords(Client c, int first, int fitting)
        {
            c.LastSent = now;
            outgoing.Clear();
            var w = new Writer(outgoing);
            w.Byte((byte)MsgType.Confirmed);
            w.Byte(generation);
            w.Int((int)HostTick);
            w.Double(c.EchoTime + (now - c.EchoReceived));
            w.Float(MinLead(c));
            w.Int(c.NewestInput);
            w.Int(first);
            w.Byte((byte)fitting);
            for (int t = first; t < first + fitting; t++)
                w.Bytes(records[t].Encoded);
            c.SentThrough = Math.Max(c.SentThrough, first + fitting - 1);
            c.BytesSent += outgoing.WrittenCount;
            Send(c.Peer, reliable: false);
        }

        // The worst recent lead: inputs must be early even when the network jitters.
        static float MinLead(Client c)
        {
            if (c.Leads.Count == 0)
                return float.NaN;
            float min = float.MaxValue;
            foreach (float l in c.Leads)
                min = Math.Min(min, l);
            return min;
        }

        void Send(int peer, bool reliable)
        {
            if (peer == LocalPeer)
                link.HostSide.Send(0, outgoing.WrittenSpan, reliable);
            else
                transport.Send(peer, outgoing.WrittenSpan, reliable);
        }

        /// <summary>
        /// The founder's line to the host, in the same process: instant and
        /// lossless both ways. The host sees the founder as LocalPeer.
        /// </summary>
        sealed class LocalLink
        {
            public readonly Side HostSide, PeerSide;

            public LocalLink()
            {
                HostSide = new Side(LocalPeer);
                PeerSide = new Side(0);
                HostSide.Other = PeerSide;
                PeerSide.Other = HostSide;
            }

            public sealed class Side : INetTransport
            {
                readonly Queue<TransportEvent> inbox = new Queue<TransportEvent>();
                readonly int seenAs;
                byte[] lent;
                public Side Other;

                public Side(int seenAs)
                {
                    this.seenAs = seenAs;
                }

                public void Send(int peer, ReadOnlySpan<byte> data, bool reliable)
                    => Other.inbox.Enqueue(PacketBuffer.Data(Other == null ? 0 : OtherName, data));

                // How the other side names this one.
                int OtherName => seenAs == LocalPeer ? 0 : LocalPeer;

                public bool Poll(out TransportEvent e) => PacketBuffer.Lend(ref lent, inbox.TryDequeue(out e), e);

                public void Disconnect(int peer) { }
            }
        }
    }
}
