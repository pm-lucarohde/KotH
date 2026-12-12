using System;
using System.Collections.Generic;
using System.Globalization;
using KotH.Client.Steam;
using KotH.Shared.Bots;
using KotH.Shared.Match;
using KotH.Shared.Net;

namespace KotH.Client.Net
{
    /// <summary>Host changes over Steam. The host (lobby owner) writes who hosts ("host"), who would next ("next":
    /// a seated player with the least estimated ping to the others) and who plays (LobbyRoster). It hands over on
    /// a bad line (median round trip over 90 ms for 10 s, the heir 25 ms better) and when it leaves; gone without
    /// a word (3 s silence), everyone turns to "next". The new host goes on from its final state.</summary>
    public sealed partial class NetClient
    {
        const double SilenceMs = 3000.0, ReconnectMs = 10000.0, BadLineMs = 10000.0, CooldownMs = 60000.0;
        const double BadRtt = 90.0, Better = 25.0;

        readonly HashSet<ulong> deadHosts = new HashSet<ulong>();
        Takeover resumeFrom;              // the newest final state while reconnecting
        double resumedAt, badSince = double.NaN, changedAt = double.NegativeInfinity, nextHeir, nextHand, splitSince = double.NaN;
        string hostAtStart;               // the lobby's "host" when this side began hosting
        bool gaveUp;
        double rosterAt = double.NegativeInfinity;
        ulong keyedHeir;                  // the heir the password's key went to
        readonly List<(int Peer, int NetId, bool Proven, bool Awaiting)> seats = new List<(int, int, bool, bool)>();
        readonly List<LobbyRoster.Seat> seated = new List<LobbyRoster.Seat>();
        readonly List<(ulong Member, ulong Says)> votes = new List<(ulong, ulong)>();

        /// <summary>The players of the Steam round as its host wrote them (this side's own while it hosts):
        /// chat, voice and claims trust only this.</summary>
        public LobbyRoster Roster { get; } = new LobbyRoster();

        SteamTransport Steam => transport as SteamTransport;

        HostSession NewHost(double now)
        {
            var host = new HostSession(transport, now)
            {
                Invited = peer => Steam?.Invited(peer) ?? false,
                Identity = peer => Steam?.SteamIdOf(peer) ?? (transport as LiteNetTransport)?.IdentityOf(peer) ?? 0,
                Claims = Claims,
            };
            host.Began += Founded;
            // A host change keeps the room the lobby says (the old host's choice), else the mode's most.
            int most = HillMatch.MaxPlayers(world.Simulation.Match?.Mode ?? MatchMode.Solo);
            host.Capacity = Lobby?.Max is > 0 and var max ? Math.Min(max, most) : most;
            hostAtStart = Text(SteamClient.SteamId);
            return host;
        }

        // A peer that says it was this player: the old host's roster has to say the same.
        bool Claims(int peer, int netId)
            => Steam is not { } steam || netId != 0 && Roster.NetIdOf(steam.SteamIdOf(peer)) == netId;

        static string Text(ulong id) => id.ToString(CultureInfo.InvariantCulture);

        static ulong Id(string text) => ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) ? id : 0;

        void FollowHost(double now)
        {
            if (Steam is not { } steam || Lobby is not { Id: not 0 } lobby || gaveUp || Restarting || Session.RestartTo != null)
                return;
            ulong me = SteamClient.SteamId, owner = lobby.Owner;
            if (Session.LocalNetId != 0)
                lobby.SetMemberData("netid", Session.LocalNetId.ToString(CultureInfo.InvariantCulture));
            lobby.SetMemberData("host", Text(Host != null ? me : steam.HostId));
            if (Host != null)
                Hosting(lobby, me, owner, now);
            else
                Guesting(lobby, steam, me, owner, now);
        }

        void Hosting(SteamLobby lobby, ulong me, ulong owner, double now)
        {
            // Handed on (a bad line, or Steam's owner gave it to the one everyone went to): a guest now.
            ulong named = Id(lobby.Data("host"));
            if (owner != me && named != 0 && named != me && Text(named) != hostAtStart && lobby.Has(named))
            {
                Demote(named, now);
                return;
            }
            if (owner != me)
                return;
            lobby.SetData("host", Text(me));
            WriteRoster(lobby, me, now);
            if (now >= nextHeir)
            {
                nextHeir = now + 5000.0;
                ulong heir = Heir();
                lobby.Heir = heir;
                lobby.SetData("next", heir != 0 ? Text(heir) : "");
                // A private round's key goes to the heir alone, and only if it typed the password itself.
                if (heir != 0 && heir != keyedHeir && Roster.Proven(heir) && Steam.TryPeerOf(heir, out int peer) && Host.HandKey(peer))
                    keyedHeir = heir;
            }
            WatchLine(lobby, me, now);
            Split(lobby, me, now);
        }

        // A bad line for 10 s, and an heir clearly nearer the others: the game goes to the heir.
        void WatchLine(SteamLobby lobby, ulong me, double now)
        {
            if (!(Host.MedianRtt > BadRtt))
            {
                badSince = double.NaN;
                return;
            }
            if (double.IsNaN(badSince))
                badSince = now;
            if (now - badSince < BadLineMs || now - changedAt < CooldownMs)
                return;
            ulong heir = Heir();
            if (heir == 0 || !(MeanPing(heir, me) + Better < MeanPing(me, me)))
                return;
            Console.WriteLine($"[net] bad line ({Host.MedianRtt:F0} ms): the game goes to {NetLog.Id(heir)}");
            HandTo(lobby, heir, now);
        }

        // The host's players into the lobby, once a second when they changed: member tag, NetId, password proven.
        // An awaited player keeps the tag the old roster gave its NetId.
        void WriteRoster(SteamLobby lobby, ulong me, double now)
        {
            if (now - rosterAt < 1000.0)
                return;
            rosterAt = now;
            FlushRoster(lobby, me);
        }

        void FlushRoster(SteamLobby lobby, ulong me)
        {
            if (lobby == null || Host == null)
                return;
            Roster.Lobby = lobby.Id;
            Host.Seats(seats);
            seated.Clear();
            foreach ((int peer, int netId, bool proven, bool awaiting) in seats)
            {
                ulong member = peer == HostSession.LocalPeer ? me : awaiting ? 0 : Steam.SteamIdOf(peer);
                ulong tag = member != 0 ? Roster.Tag(member) : awaiting ? Roster.TagOf(netId) : 0;
                if (tag != 0)
                    seated.Add(new LobbyRoster.Seat(tag, netId, proven || Roster.ProvenTag(tag)));
            }
            if (Roster.Set(seated))
                lobby.SetData(LobbyRoster.Key, Roster.Text);
        }

        // Everyone else went to another host (they thought this one gone): this one follows them. Only seated
        // members vote, and it takes two of them: one member alone cannot talk the host away.
        void Split(SteamLobby lobby, ulong me, double now)
        {
            votes.Clear();
            foreach (ulong m in lobby.Members())
                if (m != me)
                    votes.Add((m, Id(lobby.MemberData(m, "host"))));
            ulong other = HostElection.Split(me, votes, Roster);
            if (other == 0 || !lobby.Has(other))
            {
                splitSince = double.NaN;
                return;
            }
            if (double.IsNaN(splitSince))
                splitSince = now;
            if (now - splitSince > 3000.0)
                HandTo(lobby, other, now);
        }

        void HandTo(SteamLobby lobby, ulong to, double now)
        {
            FlushRoster(lobby, SteamClient.SteamId);
            changedAt = now;
            lobby.SetData("next", Text(to));
            lobby.SetData("host", Text(to));
            lobby.SetOwner(to);
        }

        void Guesting(SteamLobby lobby, SteamTransport steam, ulong me, ulong owner, double now)
        {
            if (Session.Joined)
                resumeFrom = null;
            ulong host = steam.HostId;
            // The roster counts only as the host wrote it: while it owns the lobby. After it is gone the last one stays.
            if (host != 0 && owner == host && now - rosterAt >= 1000.0)
            {
                rosterAt = now;
                Roster.Lobby = lobby.Id;
                Roster.Read(lobby.Data(LobbyRoster.Key));
                trustedNext = Id(lobby.Data("next"));
            }
            bool lost = Session.HostLost || host != 0 && !lobby.Has(host)
                     || Session.Joined && now - Session.LastHeard > SilenceMs
                     || !Session.Joined && Session.ResumeNetId != 0 && now - resumedAt > ReconnectMs;
            if (lost && host != 0)
                deadHosts.Add(host);
            ulong named = Id(lobby.Data("host"));
            if (named != host && !Seated(named))
                named = 0;   // whoever owns the lobby now can write anything; only a seated player may be named
            ulong want = !lost && named != 0 && !deadHosts.Contains(named) ? named : lost ? Successor() : host;

            // Steam's own choice of owner (after a crash) hands the lobby to the one we all went to.
            if (owner == me && want != me && host != 0 && !lost && now >= nextHand)
            {
                nextHand = now + 2000.0;
                lobby.SetData("host", Text(host));
                if (lobby.Has(host))
                    lobby.SetOwner(host);
            }
            if (want == me)
                Promote(now);
            else if (want != 0 && want != host)
                Retarget(want, now);
        }

        // Who hosts once the host is gone: "next" as the host last named it (read while it owned the lobby),
        // else the owner, else the smallest SteamID; never a host already lost, only a seated player.
        ulong Successor()
        {
            SteamLobby lobby = Lobby;
            ulong next = trustedNext;
            if (next != 0 && !deadHosts.Contains(next) && lobby.Has(next) && Seated(next))
                return next;
            ulong owner = lobby.Owner;
            if (owner != 0 && !deadHosts.Contains(owner) && Seated(owner))
                return owner;
            ulong least = 0;
            foreach (ulong m in lobby.Members())
                if (!deadHosts.Contains(m) && Seated(m) && (least == 0 || m < least))
                    least = m;
            return least;
        }

        ulong trustedNext;   // the host's "next" as read while it owned the lobby

        // In the roster, or no roster yet (a game that never had one).
        bool Seated(ulong member) => member != 0 && (Roster.Count == 0 || Roster.Has(member));

        /// <summary>The member the game would go to: a seated player, in a private round one that typed the
        /// password first, then one whose reported location fits the round trip this host measured, then the
        /// least mean estimated ping to the others (this host left out), ties to the smaller SteamID; 0 when alone.</summary>
        ulong Heir()
        {
            if (Lobby == null)
                return 0;
            ulong me = SteamClient.SteamId, best = 0;
            int bestRank = int.MaxValue;
            double bestMean = double.MaxValue;
            bool keyed = Host?.Password != null;
            foreach (ulong m in Lobby.Members())
            {
                if (m == me || deadHosts.Contains(m) || !Roster.Has(m))
                    continue;
                int rank = (keyed && !Roster.Proven(m) ? 2 : 0) + (Plausible(m) ? 0 : 1);
                double mean = MeanPing(m, me);
                if (best == 0 || rank < bestRank || rank == bestRank && (mean < bestMean || mean == bestMean && m < best))
                {
                    best = m;
                    bestRank = rank;
                    bestMean = mean;
                }
            }
            return best;
        }

        // Whether a member's reported location fits the round trip this host measures to it.
        bool Plausible(ulong member)
        {
            if (Host == null || Steam is not { } steam || !steam.TryPeerOf(member, out int peer) || Location(member) is not { } at)
                return true;
            return HostElection.Plausible(SteamClient.EstimatePing(at), Host.RttOf(peer));
        }

        // A member's mean estimated ping to the others but one; MaxValue when nothing is known.
        double MeanPing(ulong member, ulong without)
        {
            string from = Location(member);
            double sum = 0.0;
            int n = 0;
            foreach (ulong other in Lobby.Members())
            {
                if (other == member || other == without || from == null || Location(other) is not { } to)
                    continue;
                int ms = SteamClient.EstimatePing(to, from);
                if (ms < 0)
                    continue;
                sum += ms;
                n++;
            }
            return n > 0 ? sum / n : double.MaxValue;
        }

        string Location(ulong member) => member == SteamClient.SteamId ? SteamClient.PingLocation() : Lobby.MemberData(member, "ping");

        // This side takes the game over from its newest final state, bots included.
        void Promote(double now)
        {
            Takeover from = Session.Joined ? Session.Takeover() : resumeFrom;
            if (from == null)
            {
                gaveUp = true;
                return;
            }
            if (Lobby != null)
            {
                Roster.Lobby = Lobby.Id;
                Roster.Read(Lobby.Data(LobbyRoster.Key));
            }
            Console.WriteLine($"[net] taking the game over at tick {from.Tick}, {from.Roster.Count} in it");
            Steam.HostNow();
            HostSession nextHost = NewHost(now);
            nextHost.Resume(from, now);
            // A private round whose key this side never got: closed to newcomers, open to who returns or is invited.
            nextHost.Closed = Lobby?.Private == true && from.Password == null;
            PeerSession old = Session;
            PeerSession nextSession = new PeerSession(old, nextHost.LocalTransport, founder: true, now);
            if (!nextSession.StartFrom(from))
            {
                gaveUp = true;
                return;
            }
            Host = nextHost;
            Session = nextSession;
            resumeFrom = null;
            hostAtStart = Lobby.Data("host");
            Host.AttachFounder(Session);
            changedAt = now;
            var bots = new List<int>();
            foreach (NetEvent e in from.Roster)
                if (e.Bot)
                    bots.Add(e.NetId);
            if (bots.Count == 0 || MakeBots == null)
                return;
            BotDirector director = MakeBots(Session, from.Tick);
            Host.Bots = director;
            Session.KnownInputs = director;
            foreach (int id in bots)
                director.Add(id);
        }

        // This host hands over: it says hello to the new one as its player.
        void Demote(ulong to, double now)
        {
            Console.WriteLine($"[net] the game goes on with host {NetLog.Id(to)}");
            resumeFrom = Session.Takeover();
            Host = null;
            DropBots?.Invoke();
            changedAt = now;
            Retarget(to, now);
        }

        // To another host as who this player was; the new host sends the state.
        void Retarget(ulong to, double now)
        {
            if (Session.Joined)
                resumeFrom = Session.Takeover() ?? resumeFrom;
            Console.WriteLine($"[net] reconnecting to host {NetLog.Id(to)}");
            Steam.JoinNow(to);
            PeerSession old = Session;
            Session = new PeerSession(old, transport, founder: false, now);
            resumedAt = now;
        }
    }
}
