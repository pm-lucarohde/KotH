using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KotH.MapFormat;
using KotH.Probes.Harness;
using KotH.Shared.Hosting;
using KotH.Shared.Net;
using KotH.Shared.Player;
using KotH.Shared.Simulation;

namespace KotH.Probes.Probes
{
    /// <summary>The security audit's pentest (.work/security/AUDIT.md): a hostile guest against the host, a
    /// hostile host against a guest, the encrypted link and crafted map files. Every case prints ok or
    /// VULNERABLE with what it measured; the exit code is 0 only when none is vulnerable. It never changes
    /// game code; private fields are read with UnsafeAccessor.</summary>
    public sealed class HostileProbe : Probe
    {
        protected override string Tag => "hostile";

        readonly string fuzz;
        int vulnerable, errors;

        MemoryNetwork net;
        MemoryNetwork.Endpoint hostEnd;
        HostSession host;
        HeadlessWorld founderWorld;
        PeerSession founder;
        byte[] sampleState;

        public HostileProbe(string repo) => fuzz = Path.Combine(repo, ".work", "security", "fuzz");

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "peerHashes")]
        static extern ref Dictionary<(int, int), ulong> PeerHashes(HostSession host);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "asked")]
        static extern ref List<int> Asked(HostSession host);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "nonces")]
        static extern ref Dictionary<int, byte[]> Nonces(HostSession host);

        public override int Run(HeadlessWorld unused, int maxTicks)
        {
            var wall = Stopwatch.StartNew();
            HostileGuest();
            PrivateRound();
            Roster();
            HostileHost();
            Links();
            MapFiles();
            Log($"[hostile] {vulnerable} vulnerable, {errors} errors ({wall.Elapsed.TotalSeconds:F1} s)");
            return vulnerable == 0 && errors == 0 ? 0 : 1;
        }

        // ---- A hostile guest against the host (M1, M2 via the founder's codec) ----

        void HostileGuest()
        {
            Start(null);
            var guest = Join(out byte generation);
            if (guest == null)
            {
                Case("join", false, "the hostile guest was never welcomed", error: true);
                Stop();
                return;
            }
            Pump(4000.0, guest);
            state.Clear();
            if (founder.TryEncodeFinal(0, state, out _))
                sampleState = state.WrittenSpan.ToArray();

            Try("M1 inputs for far ticks", () =>
            {
                int size = InputSize();
                int perPacket = Math.Min(255, (NetProtocol.MaxDatagram - 19) / size);
                long before = GC.GetTotalMemory(true);
                int sent = 0, first = host.NextConfirm + 1_000_000;
                for (int p = 0; p < 1000; p++, first += perPacket)
                {
                    int from = first, count = perPacket;
                    sent += Send(guest, MsgType.Inputs, (ref Writer w) =>
                    {
                        w.Byte(generation);
                        w.Double(net.Now);
                        w.Int(-1);
                        w.Int(from);
                        w.Byte((byte)count);
                        for (int i = 0; i < count; i++)
                            NetProtocol.WriteInput(ref w, default);
                    });
                }
                Pump(200.0, guest);
                long kept = GC.GetTotalMemory(true) - before;
                return (kept > 2 << 20, $"{sent / 1024} KB of inputs for ticks a million ahead: the host keeps {kept >> 20} MB");
            });

            Try("M1 checksums for far ticks", () =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    int tick = host.NextConfirm + 100_000 + i * PeerSession.ChecksumEvery;
                    Send(guest, MsgType.Checksum, (ref Writer w) =>
                    {
                        w.Byte(generation);
                        w.Int(tick);
                        w.ULong(0);
                    });
                }
                Pump(2000.0, guest);
                int left = PeerHashes(host).Count;
                return (left >= 1000, $"1000 checksums for future ticks: {left} still kept after 2 s, scanned every frame");
            });

            Try("M1 repair amplification", () =>
            {
                int tick = (host.NextConfirm - 2 * PeerSession.ChecksumEvery) / PeerSession.ChecksumEvery * PeerSession.ChecksumEvery;
                int sent = 0, repairs = 0;
                long got = 0;
                for (int i = 0; i < 20; i++)
                {
                    sent += Send(guest, MsgType.Checksum, (ref Writer w) =>
                    {
                        w.Byte(generation);
                        w.Int(tick);
                        w.ULong(0xBAD);
                    });
                    Pump(40.0, guest, data =>
                    {
                        if ((MsgType)data[0] == MsgType.Repair)
                        {
                            repairs++;
                            got += data.Length;
                        }
                    });
                }
                return (repairs > 1, $"20 wrong checksums ({sent} B) for tick {tick}: {repairs} repairs, {got} B back ({(sent > 0 ? got / sent : 0)}x)");
            });

            Try("M2 state with NaN", () =>
            {
                if (sampleState == null || BinaryPrimitives.ReadInt32LittleEndian(sampleState.AsSpan(12)) == 0)
                    throw new InvalidOperationException("no body in the founder's state to poison: the case cannot run");
                byte[] bad = (byte[])sampleState.Clone();
                int at = StateCodec.HeadBytes + StateCodec.MatchBytes + 5;
                for (int i = 0; i < 12; i += 4)
                    BinaryPrimitives.WriteSingleLittleEndian(bad.AsSpan(at + i), float.NaN);
                bool read = StateCodec.Read(bad, founder.BodyOf, new WorldSnapshot());
                return (read, read ? "a state with NaN in a body's first floats is accepted" : "rejected");
            });

            Try("M2 state with NaN deep in the motor", () =>
            {
                byte[] bad = FirstBody(sampleState, (ref BodyState s) => s.Motor.CurrentHeight = float.NaN);
                if (bad == null)
                    throw new InvalidOperationException("no body in the founder's state to poison: the case cannot run");
                bool read = StateCodec.Read(bad, founder.BodyOf, new WorldSnapshot());
                return (read, read ? "a NaN body height is accepted" : "rejected");
            });

            Try("M2 state with a climber on a missing ladder", () =>
            {
                byte[] bad = FirstBody(sampleState, (ref BodyState s) => { s.Motor.Climbing = true; s.Motor.Ladder = 999; });
                if (bad == null)
                    throw new InvalidOperationException("no body in the founder's state to poison: the case cannot run");
                bool loaded = founder.LoadState(bad);
                return (loaded, loaded ? "ladder 999 is loaded: the next tick indexes past the ladders, a peer crash" : "rejected");
            });

            Try("M2 state with unknown enums", () =>
            {
                if (sampleState == null)
                    throw new InvalidOperationException("no state from the founder: the case cannot run");
                byte[] bad = (byte[])sampleState.Clone();
                bad[StateCodec.HeadBytes + 4] = 250;    // phase
                bad[StateCodec.HeadBytes + 26] = 250;   // mode
                var snapshot = new WorldSnapshot();
                bool read = StateCodec.Read(bad, founder.BodyOf, snapshot);
                return (read, read ? $"phase {(int)snapshot.Match.Phase} and mode {(int)snapshot.Match.Mode} are accepted" : "rejected");
            });

            Try("M2 state count overflow", () =>
            {
                if (sampleState == null)
                    throw new InvalidOperationException("no state from the founder: the case cannot run");
                (byte[] bad, int count) = Overflowing(sampleState);
                if (bad == null)
                    return (false, "no overflowing count for this BodyState size");
                try
                {
                    bool read = StateCodec.Read(bad, id => new NetBody { NetId = id }, new WorldSnapshot());
                    return (false, $"count {count}: returned {read}");
                }
                catch (Exception e)
                {
                    return (true, $"count {count} passes the length check (int overflow), then {e.GetType().Name}: a peer crash");
                }
            });

            Try("M1 asks during a restart", () =>
            {
                host.Restart(Maps.Test, host.Stage);
                var asker = net.CreateEndpoint();
                net.Connect(hostEnd, asker, 20.0, 0.0, 0.0);
                for (int i = 0; i < 1000; i++)
                    Send(asker, MsgType.Ask, (ref Writer w) => w.Bytes(NetProtocol.BuildId));
                Pump(200.0, asker);
                int queued = Asked(host).Count;
                return (queued > 1, $"one peer asked 1000 times: {queued} map answers queued for the restart's end");
            });

            Try("M2 state with a negative tick", () =>
            {
                if (sampleState == null)
                    throw new InvalidOperationException("no state from the founder: the case cannot run");
                byte[] bad = (byte[])sampleState.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(8), -7);
                try
                {
                    bool loaded = founder.LoadState(bad);
                    return (false, $"loaded {loaded}");
                }
                catch (Exception e)
                {
                    return (true, $"tick -7: {e.GetType().Name} (tick % ring is negative), a peer crash");
                }
            });
            Stop();
        }

        // ---- A private round (H1, M1) ----

        void PrivateRound()
        {
            const string Secret = "mushroom summit";
            PasswordKey key = PasswordKey.Make(Secret);
            Start(key);

            Try("H1 password key in the welcome", () => KeyInWelcome(key, Secret));

            Try("H1 password key beyond the heir", () =>
            {
                host.Invited = peer => true;
                var heir = net.CreateEndpoint();
                int heirPeer = net.Connect(hostEnd, heir, 20.0, 0.0, 0.0);
                var other = net.CreateEndpoint();
                net.Connect(hostEnd, other, 20.0, 0.0, 0.0);
                foreach (var end in new[] { heir, other })
                {
                    Send(end, MsgType.Ask, (ref Writer w) => w.Bytes(NetProtocol.BuildId));
                    Pump(100.0, end);
                    Hello(end, Array.Empty<byte>());
                }
                Pump(1500.0, heir);
                Pump(1500.0, other);
                host.Invited = null;
                bool handed = host.HandKey(heirPeer);
                int heirKeys = 0, otherKeys = 0;
                Pump(200.0, heir, data => heirKeys += (MsgType)data[0] == MsgType.Key && data.AsSpan().IndexOf(key.Key) > 0 ? 1 : 0);
                Pump(200.0, other, data => otherKeys += data.AsSpan().IndexOf(key.Key) >= 0 ? 1 : 0);
                return (otherKeys > 0 || !handed || heirKeys != 1, $"the heir got the key {heirKeys} time(s), another guest {otherKeys}");
            });

            Try("H1 password guessing on one connection", () =>
            {
                var end = net.CreateEndpoint();
                net.Connect(hostEnd, end, 20.0, 0.0, 0.0);
                (int checks, int cuts) = Guess(end, 20);
                return (checks > 10, $"20 wrong guesses on one connection: {checks} checked by the host, {cuts} disconnects");
            });
            Stop();
            Start(key);

            Try("H1 password guessing over new connections", () =>
            {
                int checks = 0;
                for (int i = 0; i < 50; i++)
                {
                    var end = net.CreateEndpoint();
                    net.Connect(hostEnd, end, 20.0, 0.0, 0.0);
                    checks += Guess(end, 1).Checks;
                }
                return (checks > 25, $"50 wrong guesses, each on a new connection, within {50 * 0.12:F0} s: {checks} checked by the host");
            });

            Stop();
            Start(key);

            Try("M1 nonces of gone askers", () =>
            {
                int before = Nonces(host).Count;
                for (int i = 0; i < 300; i++)
                {
                    var end = net.CreateEndpoint();
                    net.Connect(hostEnd, end, 20.0, 0.0, 0.0);
                    Send(end, MsgType.Ask, (ref Writer w) => w.Bytes(NetProtocol.BuildId));
                    Pump(30.0, end);
                    end.Disconnect(0);
                }
                Pump(200.0);
                int left = Nonces(host).Count - before;
                return (left >= 300, $"300 peers asked and left: {left} nonces still kept");
            });
            Stop();

            Start(null);
            Try("H2 a private round taken over without its key", () =>
            {
                host.Closed = true;   // what a new host without the key does (HostChange.Promote)
                MsgType stranger = Knock(invited: false), friend = Knock(invited: true);
                return (stranger == MsgType.Welcome || friend != MsgType.Welcome, $"a stranger: {stranger}, an invited friend: {friend}");
            });
            Stop();
        }

        // A guest without a password knocks on an open or closed round: the host's answer to its hello.
        MsgType Knock(bool invited)
        {
            host.Invited = invited ? peer => true : null;
            var end = net.CreateEndpoint();
            net.Connect(hostEnd, end, 20.0, 0.0, 0.0);
            Send(end, MsgType.Ask, (ref Writer w) => w.Bytes(NetProtocol.BuildId));
            Pump(100.0, end);
            Hello(end, Array.Empty<byte>());
            MsgType answer = 0;
            Pump(1500.0, end, data =>
            {
                if (answer == 0 && (MsgType)data[0] is MsgType.Welcome or MsgType.Reject)
                    answer = (MsgType)data[0];
            });
            host.Invited = null;
            return answer;
        }

        // ---- The lobby roster and the election (H2, H3, M6): what a member writes about itself counts for nothing ----

        void Roster()
        {
            const ulong A = 76561198000000001, B = 76561198000000002, C = 76561198000000003, Stranger = 76561198000000099;
            const ulong Lobby = 109775241000000042;
            var roster = new LobbyRoster { Lobby = Lobby };
            roster.Set(new List<LobbyRoster.Seat> { new(roster.Tag(A), 4, true), new(roster.Tag(B), 5, false), new(roster.Tag(C), 6, false) });

            Try("H3 roster from the host's text", () =>
            {
                var read = new LobbyRoster { Lobby = Lobby };
                bool ok = read.Read(roster.Text) && read.Count == 3 && read.NetIdOf(B) == 5 && read.Proven(A) && !read.Proven(B);
                return (!ok, $"\"{roster.Text}\" reads back as {read.Count} seats");
            });

            Try("L8 roster names no SteamID", () =>
            {
                bool named = false;
                foreach (ulong id in new[] { A, B, C })
                    named |= roster.Text.Contains(id.ToString()) || roster.Text.Contains(id.ToString("x"));
                var elsewhere = new LobbyRoster { Lobby = Lobby + 1 };
                elsewhere.Read(roster.Text);
                return (named || elsewhere.Has(A), $"{(named ? "SteamIDs readable in the public lobby data" : "tags only")}; " +
                        $"read for another lobby: {(elsewhere.Has(A) ? "the same players" : "nobody")}");
            });

            Try("H3 roster with forged or broken seats", () =>
            {
                var read = new LobbyRoster { Lobby = Lobby };
                string t = roster.Tag(A).ToString("x16");
                string[] bad = { "1:2:1", "x:4:1", $"{t}:4:1,{t}:5:0", $"{t}:4", $"{t}:4:yes", $"{t}:2:1", $"{A}:4:1",
                                 string.Join(",", new string[LobbyRoster.MaxSeats + 1]) };
                int taken = 0;
                foreach (string text in bad)
                    taken += read.Read(text) || read.Count > 0 ? 1 : 0;
                return (taken > 0, $"{taken} of {bad.Length} broken texts gave seats");
            });

            Try("M6 split talked by one member", () =>
            {
                ulong one = HostElection.Split(A, new List<(ulong, ulong)> { (B, B) }, roster);
                ulong outsider = HostElection.Split(A, new List<(ulong, ulong)> { (B, Stranger), (C, Stranger) }, roster);
                ulong unseated = HostElection.Split(A, new List<(ulong, ulong)> { (B, C), (Stranger, C) }, roster);
                ulong two = HostElection.Split(A, new List<(ulong, ulong)> { (B, C), (C, C), (Stranger, B) }, roster);
                return (one != 0 || outsider != 0 || unseated != 0 || two != C,
                        $"one voter: {one}, to a stranger: {outsider}, one seated voter: {unseated}, two seated voters: {(two == C ? "C" : two.ToString())}");
            });

            Try("M6 heir by a faked ping location", () =>
            {
                bool lie = HostElection.Plausible(5, 150.0), honest = HostElection.Plausible(60, 90.0), far = HostElection.Plausible(300, 90.0);
                return (lie || !honest || !far, $"5 ms claimed at 150 ms measured: {(lie ? "believed" : "ignored")}; 60 at 90: {honest}; 300 at 90: {far}");
            });
        }

        // An invited guest without the password: whether its welcome holds the key, and a tiny offline attack on it.
        (bool, string) KeyInWelcome(PasswordKey key, string secret)
        {
            host.Invited = peer => true;
            byte[] welcome = null;
            var end = net.CreateEndpoint();
            net.Connect(hostEnd, end, 20.0, 0.0, 0.0);
            Send(end, MsgType.Ask, (ref Writer w) => w.Bytes(NetProtocol.BuildId));
            Pump(100.0, end);
            Hello(end, Array.Empty<byte>());
            Pump(1500.0, end, data =>
            {
                if ((MsgType)data[0] == MsgType.Welcome)
                    welcome ??= data;
            });
            host.Invited = null;
            if (welcome == null)
                return (false, "the invited guest was not welcomed");
            int at = welcome.AsSpan().IndexOf(key.Key);
            if (at < 0)
                return (false, "an invited guest's welcome holds no key");
            byte[] salt = welcome.AsSpan(at - PasswordKey.SaltSize, PasswordKey.SaltSize).ToArray();
            string found = null;
            foreach (string guess in new[] { "password", "1234", "summit", "mushroom", secret })
                if (PasswordKey.Derive(guess, salt).AsSpan().SequenceEqual(key.Key))
                    found = guess;
            return (true, $"an invited guest without the password got salt + key; a 5-word list found \"{found}\" offline");
        }

        // Wrong guesses on one connection: how many the host checked (a challenge went out), and disconnects.
        (int Checks, int Cuts) Guess(MemoryNetwork.Endpoint end, int tries)
        {
            int checks = 0, cuts = 0;
            for (int i = 0; i < tries; i++)
            {
                (byte[] salt, byte[] nonce)? challenge = null;
                Send(end, MsgType.Ask, (ref Writer w) => w.Bytes(NetProtocol.BuildId));
                Pump(60.0, end, data => challenge ??= Challenge(data), () => cuts++);
                checks += challenge != null ? 1 : 0;
                byte[] proof = challenge != null ? PasswordKey.Proof(new byte[PasswordKey.KeySize], challenge.Value.nonce) : new byte[PasswordKey.ProofSize];
                Hello(end, proof);
                Pump(60.0, end, null, () => cuts++);
            }
            return (checks, cuts);
        }

        // ---- A hostile host against a guest (M2) ----

        void HostileHost()
        {
            Try("M2 roster count without end", () =>
            {
                using var victim = new Victim();
                int count = 1_000_000;
                long before = GC.GetAllocatedBytesForCurrentThread();
                Exception crash = victim.Take(MsgType.Repair, (ref Writer w) =>
                {
                    w.Int(0);
                    w.Int(count);
                });
                long mb = (GC.GetAllocatedBytesForCurrentThread() - before) >> 20;
                return (mb > 16 || crash != null, $"a 9-byte repair with count {count:N0}: the guest allocated {mb} MB" +
                        (crash != null ? $", then {crash.GetType().Name}" : "") + (mb > 16 ? "; int.MaxValue runs out of memory" : ""));
            });

            Try("M2 roster slot out of range", () =>
            {
                if (sampleState == null)
                    throw new InvalidOperationException("no state from the founder: the case cannot run");
                byte[] empty = sampleState.AsSpan(0, StateCodec.HeadBytes + StateCodec.MatchBytes).ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(empty.AsSpan(12), 0);
                using var victim = new Victim();
                Exception crash = victim.Take(MsgType.Repair, (ref Writer w) =>
                {
                    w.Int(empty.Length);
                    w.Bytes(empty);
                    w.Int(1);
                    NetProtocol.WriteEvent(ref w, new NetEvent { Join = true, NetId = 50, Slot = 200, Name = "x", Look = FigureLook.Default });
                });
                return (crash != null, crash != null ? $"a repair spawning slot 200: {crash.GetType().Name}, a guest crash" : "survived");
            });
        }

        /// <summary>A guest on the Test map whose host is the probe: what it sends arrives as from its host.</summary>
        sealed class Victim : IDisposable
        {
            readonly MemoryNetwork net = new MemoryNetwork(3);
            readonly MemoryNetwork.Endpoint evil, end;
            readonly HeadlessWorld world = new HeadlessWorld();
            readonly PeerSession peer;
            readonly int id;

            public Victim()
            {
                evil = net.CreateEndpoint();
                end = net.CreateEndpoint();
                id = net.Connect(evil, end, 5.0, 0.0, 0.0);
                world.LoadArena(Maps.Test);
                world.Simulation.Deactivate();
                peer = new PeerSession(new HeadlessNetWorld(world), end, () => default, "Victim", founder: false, net.Now);
            }

            // Sends one message from the host and runs the guest; what it threw, if anything.
            public Exception Take(MsgType type, Write body)
            {
                var buffer = new ArrayBufferWriter<byte>();
                var w = new Writer(buffer);
                w.Byte((byte)type);
                body(ref w);
                evil.Send(id, buffer.WrittenSpan, reliable: true);
                try
                {
                    for (int i = 0; i < 10; i++)
                    {
                        net.Now += 5.0;
                        peer.Update(net.Now);
                    }
                    return null;
                }
                catch (Exception e)
                {
                    return e;
                }
            }

            public void Dispose() => world.Dispose();
        }

        // ---- The encrypted link (M7, M4) and local files (L1), text (L5) ----

        void Links()
        {
            Try("L1 host key file", () =>
            {
                Directory.CreateDirectory(fuzz);
                string path = Path.Combine(fuzz, "host_key.pem");
                File.WriteAllText(path, "not a key");
                using HostKey made = HostKey.LoadOrCreate(path);
                bool aside = File.Exists(path + ".unreadable") && File.ReadAllText(path + ".unreadable") == "not a key";
                bool owner = OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & (UnixFileMode)0b111_111) == 0;
                using HostKey again = HostKey.LoadOrCreate(path);
                bool kept = again.Fingerprint == made.Fingerprint;
                File.Delete(path + ".unreadable");
                return (!aside || !owner || !kept, $"unreadable file {(aside ? "set aside" : "overwritten")}, " +
                        $"new one {(owner ? "readable by the user only" : "readable by others")}, {(kept ? "loaded again" : "lost")}");
            });
            Try("L5 invisible characters in names", () =>
            {
                string forged = "\u202Eadmin\u200B\u2066Luca\uFEFF\u00AD\U000E0041";
                string name = HostSession.CleanName(forged);
                var w = new System.Buffers.ArrayBufferWriter<byte>();
                var writer = new Writer(w);
                NetProtocol.WriteEvent(ref writer, new NetEvent { Join = true, NetId = NetWorld.FirstPlayerId, Name = forged, Look = FigureLook.Default });
                var r = new Reader(w.WrittenSpan);
                string read = NetProtocol.ReadEvent(ref r).Name;
                bool clean = name == "adminLuca" && read == "adminLuca";
                return (!clean, $"cleaned \"{Escaped(name)}\", as a peer reads it \"{Escaped(read)}\"");
            });
            Try("M7 one replay window for reliable and unreliable", () =>
            {
                using HostKey key = HostKey.Fresh();
                SecureLink peer = SecureLink.Peer(out byte[] hello);
                SecureLink hostLink = SecureLink.Host(key, hello, out byte[] reply);
                peer.TakeReply(reply, key.Fingerprint, out _);
                byte[] reliable = Sealed(peer, "welcome"u8, reliable: true);
                for (int i = 0; i < 70; i++)
                    Opened(hostLink, Sealed(peer, "input"u8));
                bool lost = Opened(hostLink, reliable) == null;
                peer.Dispose();
                hostLink.Dispose();
                return (lost, lost ? "a reliable message resent after 70 unreliable ones (~1.7 s at 40 Hz) is dropped for good" : "delivered");
            });

            Try("M4 join without a pinned key", () =>
            {
                string address = Invites.LocalAddress();
                if (!KnownHosts.Applies(address))
                    return (false, "no network address besides loopback: skipped");
                Directory.CreateDirectory(fuzz);
                KnownHosts.Path = Path.Combine(fuzz, "known_hosts.toml");
                File.Delete(KnownHosts.Path);
                using HostKey first = HostKey.Fresh(), other = HostKey.Fresh();
                (bool firstJoined, _) = Connect(first, address);
                (bool otherJoined, SecureLinkFailure why) = Connect(other, address);
                return (!firstJoined || otherJoined, $"first host key: {(firstJoined ? "taken and kept" : "refused")}; " +
                        $"another key at {NetLog.Id(address)} later: {(otherJoined ? "taken (a man in the middle passes)" : why.ToString())}");
            });
        }

        static string Escaped(string text)
        {
            var s = new System.Text.StringBuilder();
            foreach (char c in text ?? "")
                s.Append(c is >= ' ' and <= '~' ? c.ToString() : $"\\u{(int)c:X4}");
            return s.ToString();
        }

        // A host with this key on the address, a guest without an invite key: whether the handshake held, and why not.
        static (bool, SecureLinkFailure) Connect(HostKey key, string address)
        {
            const int Port = 47793;
            using LiteNetTransport hostLine = LiteNetTransport.Host(Port, key);
            using LiteNetTransport guestLine = LiteNetTransport.Join(address, Port);
            guestLine.Send(0, "hello"u8, reliable: true);
            var wall = Stopwatch.StartNew();
            while (wall.ElapsedMilliseconds < 3000 && guestLine.HostFingerprint == null && guestLine.KeyFailure == SecureLinkFailure.None)
            {
                while (hostLine.Poll(out _)) { }
                while (guestLine.Poll(out _)) { }
                System.Threading.Thread.Sleep(2);
            }
            return (guestLine.HostFingerprint == key.Fingerprint, guestLine.KeyFailure);
        }

        static byte[] Sealed(SecureLink link, ReadOnlySpan<byte> text, bool reliable = false)
        {
            byte[] into = new byte[text.Length + SecureLink.Overhead];
            link.Seal(text, into, reliable);
            return into;
        }

        static byte[] Opened(SecureLink link, byte[] packet)
        {
            byte[] into = new byte[Math.Max(0, packet.Length - SecureLink.Overhead)];
            return link.Open(packet, into) < 0 ? null : into;
        }

        // ---- Crafted map files (M3); written to .work/security/fuzz for replay ----

        void MapFiles()
        {
            Directory.CreateDirectory(fuzz);

            Try("M3 collision file without a memory budget", () =>
            {
                // Three small files that ask for much: vertices, chunks, triangles over many chunks.
                long most = 0;
                int refused = 0;
                foreach ((uint vertices, uint chunks, uint trisEach) in new (uint, uint, uint)[]
                         { (50_000_000, 0, 0), (3, 1_000_000, 0), (3, 1000, 100_000) })
                {
                    var raw = new MemoryStream();
                    var w = new BinaryWriter(raw);
                    w.Write(MapCollision.Magic);
                    w.Write(1u);
                    w.Write(vertices);
                    for (int i = 0; i < Math.Min(vertices, 3u) * 3; i++)
                        w.Write(0f);
                    w.Write(chunks);
                    for (int c = 0; c < Math.Min(chunks, 1000u); c++)
                    {
                        w.Write(c);
                        w.Write(0);
                        w.Write(trisEach);
                        for (int i = 0; i < Math.Min(trisEach, 4000u) * 3; i++)
                            w.Write(0u);
                    }
                    var file = new MemoryStream();
                    Zlib.Write(file, raw.GetBuffer(), (int)raw.Length);
                    byte[] packed = file.ToArray();
                    File.WriteAllBytes(Path.Combine(fuzz, "collision.bin"), packed);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    try
                    {
                        MapCollision.Read(new MemoryStream(packed));
                    }
                    catch (Exception e) when (e is InvalidDataException or IOException)
                    {
                        refused++;   // over a limit, or the end of a short file
                    }
                    most = Math.Max(most, GC.GetAllocatedBytesForCurrentThread() - before);
                }
                return (most > 100L << 20, $"{refused} of 3 refused, at most {most >> 20} MB allocated " +
                        $"(limits: {MapCollision.MaxVertices} vertices, {MapCollision.MaxTriangles} triangles, {MapCollision.MaxChunks} chunks)");
            });

            Try("M3 package with a broken collision", () =>
            {
                string folder = Path.Combine(fuzz, "broken_package");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, MapPackage.ManifestFile),
                                  "game = \"KotH\"\nformat = 1\nname = \"broken\"\n\n[zone]\nposition = [0, 0, 0]\n\n[[spawn]]\nposition = [0, 1, 0]\n");
                File.WriteAllBytes(Path.Combine(folder, MapPackage.CollisionFile), new byte[] { 0x78, 0xDA, 1, 2, 3 });
                try
                {
                    MapPackage.Open(folder);
                    return (true, "opened: a round on it would throw while loading");
                }
                catch (Exception e) when (e is InvalidDataException or IOException)
                {
                    return (false, "refused when opened: " + e.Message[(e.Message.LastIndexOf(':') + 1)..].Trim());
                }
            });

            Try("M3 map.toml with NaN and Infinity", () =>
            {
                const string Text = "game = \"KotH\"\nformat = 1\nname = \"nan_map\"\n\n[zone]\nposition = [NaN, Infinity, 0]\n" +
                                    "win_points = 1e30\n\n[[spawn]]\nposition = [0, -Infinity, 0]\n";
                File.WriteAllText(Path.Combine(fuzz, "map.toml"), Text);
                try
                {
                    MapManifest m = MapManifest.Parse(Text);
                    bool bad = !float.IsFinite(m.Zone.X) || !float.IsFinite(m.Spawns[0].Y);
                    return (bad, $"accepted: zone x {m.Zone.X}, y {m.Zone.Y}, spawn y {m.Spawns[0].Y}, win points {m.Zone.WinPoints}");
                }
                catch (FormatException e)
                {
                    return (false, "rejected: " + e.Message);
                }
            });
        }

        // ---- Host and founder, as in PasswordProbe ----

        readonly ArrayBufferWriter<byte> state = new ArrayBufferWriter<byte>();

        void Start(PasswordKey key)
        {
            net = new MemoryNetwork(11);
            hostEnd = net.CreateEndpoint();
            host = new HostSession(hostEnd, net.Now) { Password = key };
            founderWorld = new HeadlessWorld();
            founderWorld.LoadArena(Maps.Test);
            founderWorld.StartMatch();
            founderWorld.Simulation.Deactivate();
            founder = new PeerSession(new HeadlessNetWorld(founderWorld), host.LocalTransport, () => default, "Host", founder: true, net.Now);
            host.AttachFounder(founder);
            Pump(500.0);
        }

        void Stop() => founderWorld.Dispose();

        // A raw guest in an open round: asks, says hello, waits for its welcome.
        MemoryNetwork.Endpoint Join(out byte generation)
        {
            var end = net.CreateEndpoint();
            net.Connect(hostEnd, end, 20.0, 0.0, 0.0);
            Send(end, MsgType.Ask, (ref Writer w) => w.Bytes(NetProtocol.BuildId));
            Pump(100.0, end);
            Hello(end, Array.Empty<byte>());
            byte gen = 0;
            bool welcomed = false;
            Pump(3000.0, end, data =>
            {
                if ((MsgType)data[0] != MsgType.Welcome || welcomed)
                    return;
                var r = new Reader(data);
                r.Byte();
                r.Int();
                r.Int();
                r.Double();
                r.Text();
                gen = r.Byte();
                welcomed = !r.Failed;
            });
            generation = gen;
            return welcomed ? end : null;
        }

        void Hello(MemoryNetwork.Endpoint end, byte[] proof) => Send(end, MsgType.Hello, (ref Writer w) =>
        {
            w.Bytes(NetProtocol.BuildId);
            w.Double(net.Now);
            w.Text("Guest");
            FigureLook.Default.Write(ref w);
            w.Byte((byte)proof.Length);
            w.Bytes(proof);
            w.Int(0);
            w.Int(0);
        });

        static (byte[], byte[])? Challenge(byte[] data)
        {
            var r = new Reader(data);
            if ((MsgType)r.Byte() != MsgType.Map)
                return null;
            r.Text();
            if (r.Byte() != 1)
                return null;
            return (r.Bytes(PasswordKey.SaltSize).ToArray(), r.Bytes(PasswordKey.NonceSize).ToArray());
        }

        static int InputSize()
        {
            var buffer = new ArrayBufferWriter<byte>();
            var w = new Writer(buffer);
            NetProtocol.WriteInput(ref w, default);
            return buffer.WrittenCount;
        }

        // A state (head copied from a real one) claiming more bodies than it holds; count * size wraps to its length.
        static (byte[], int) Overflowing(byte[] real)
        {
            long size = 5 + 2 * StateCodec.BodyStateSize;
            for (long length = size; length < 2 * size; length++)
                for (long k = 1; k <= size; k++)
                {
                    long total = length + (k << 32);
                    if (total % size != 0 || total / size > int.MaxValue)
                        continue;
                    byte[] data = new byte[StateCodec.HeadBytes + StateCodec.MatchBytes + length];
                    real.AsSpan(0, 8).CopyTo(data);
                    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), (int)(total / size));
                    return (data, (int)(total / size));
                }
            return (null, 0);
        }

        delegate void Write(ref Writer w);

        // Sends one message from a raw guest; its size.
        static int Send(MemoryNetwork.Endpoint end, MsgType type, Write body)
        {
            var buffer = new ArrayBufferWriter<byte>();
            var w = new Writer(buffer);
            w.Byte((byte)type);
            body(ref w);
            end.Send(0, buffer.WrittenSpan, reliable: true);
            return buffer.WrittenCount;
        }

        // Runs host and founder; what reaches the raw guest goes to seen, its disconnects to cut.
        void Pump(double ms, MemoryNetwork.Endpoint end = null, Action<byte[]> seen = null, Action cut = null)
        {
            for (double until = net.Now + ms; net.Now < until; net.Now += 8.0)
            {
                host.Update(net.Now);
                founder.Update(net.Now);
                while (end != null && end.Poll(out TransportEvent e))
                    if (e.Kind == TransportEventKind.Data && e.Length > 0)
                        seen?.Invoke(e.Bytes.ToArray());
                    else if (e.Kind == TransportEventKind.Disconnected)
                        cut?.Invoke();
            }
        }

        delegate void Poison(ref BodyState s);

        // A copy of a state whose first body is changed: null without a body.
        static byte[] FirstBody(byte[] state, Poison poison)
        {
            if (state == null || BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(12)) == 0)
                return null;
            byte[] bad = (byte[])state.Clone();
            Span<byte> at = bad.AsSpan(StateCodec.HeadBytes + StateCodec.MatchBytes + 5);
            BodyState s = MemoryMarshal.Read<BodyState>(at);
            poison(ref s);
            MemoryMarshal.Write(at, in s);
            return bad;
        }

        void Try(string name, Func<(bool Vulnerable, string Detail)> test)
        {
            try
            {
                (bool bad, string detail) = test();
                Case(name, bad, detail);
            }
            catch (Exception e)
            {
                Case(name, false, $"{e.GetType().Name}: {e.Message}", error: true);
            }
        }

        void Case(string name, bool bad, string detail, bool error = false)
        {
            if (error)
                errors++;
            else if (bad)
                vulnerable++;
            Log($"[hostile] {name}: {(error ? "ERROR" : bad ? "VULNERABLE" : "ok")} ({detail})");
        }
    }
}
