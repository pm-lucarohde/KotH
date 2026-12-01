using System;
using System.Collections.Generic;
using KotH.Client.Steam;
using KotH.Shared.Net;

namespace KotH.Client.Net
{
    /// <summary>Talk between the players of a Steam round, straight to each other (SteamMesh): the chat's
    /// lines and who is muted. Only players in the host's roster talk and hear: lines and voice from anyone
    /// else (a member the round refused, one not yet welcomed) are dropped, and nothing goes to them. A sender
    /// is named by the player the roster seats it as. Muted members' lines never show. Game thread only.</summary>
    public sealed class Comms
    {
        /// <summary>A chat line; Name null for a note of the game's own.</summary>
        public readonly record struct Line(string Name, string Text, double At, bool Own);

        public const int Kept = 50;

        readonly SteamLobby lobby;
        readonly LobbyRoster roster;
        readonly SteamMesh mesh;
        readonly Func<int, string> playerName;
        readonly List<Line> lines = new List<Line>();
        readonly HashSet<ulong> muted = new HashSet<ulong>();

        /// <param name="lobby">Null: lines stay local (the chat's own notes, shots).</param>
        /// <param name="playerName">The name of the player with a NetId, null when there is none.</param>
        /// <param name="roster">Who plays, as the host wrote it (NetClient.Roster); null with no lobby.</param>
        public Comms(SteamLobby lobby, Func<int, string> playerName, LobbyRoster roster = null)
        {
            this.lobby = lobby;
            this.roster = roster;
            this.playerName = playerName;
            mesh = lobby != null ? new SteamMesh(lobby) : null;
        }

        /// <summary>The newest lines, oldest first, at most Kept.</summary>
        public IReadOnlyList<Line> Lines => lines;

        /// <summary>Counts every change of Lines.</summary>
        public int Version { get; private set; }

        /// <summary>When the newest line came, NetClient's milliseconds; -inf before any.</summary>
        public double LastAt { get; private set; } = double.NegativeInfinity;

        public SteamMesh Mesh => mesh;

        /// <summary>Once per frame: takes in what the others sent.</summary>
        public void Update(double now)
        {
            polledAt = now;
            if (lobby != null && now - mappedAt >= MapEveryMs)
                Map(now);
            mesh?.Poll(now, heard ??= Heard, voiceIn ??= VoiceIn);
        }

        SteamMesh.VoiceHandler voiceIn;

        // A seated player talks while this one is seated too; everyone else's voice is dropped.
        bool Seated(ulong member) => roster != null && roster.Has(member) && roster.Has(SteamClient.SteamId);

        void VoiceIn(ulong from, ReadOnlySpan<byte> packet)
        {
            if (Seated(from))
                VoiceHeard?.Invoke(from, packet);
        }

        /// <summary>Gets every voice packet that came (VoiceChat's); null drops them.</summary>
        public SteamMesh.VoiceHandler VoiceHeard { get; set; }

        // The handlers are made once: a lambda per frame would allocate.
        Action<ulong, string> heard;
        double polledAt;

        void Heard(ulong from, string text)
        {
            if (Seated(from) && !muted.Contains(from))
                Add(new Line(NameOf(from), text, polledAt, false));
        }

        /// <summary>Sends a line to everyone and shows it; false when it was empty.</summary>
        public bool Say(string text, string ownName, double now)
        {
            text = SteamMesh.Clean(text);
            if (text.Length == 0 || mesh != null && !mesh.SendChat(text, members))
                return false;
            Add(new Line(ownName, text, now, true));
            return true;
        }

        /// <summary>Test aid: a line as if someone sent it.</summary>
        public void Pretend(string name, string text, double now) => Add(new Line(name, text, now, false));

        /// <summary>A note of the game's own in the chat.</summary>
        public void Note(string text, double now) => Add(new Line(null, text, now, false));

        void Add(in Line line)
        {
            lines.Add(line);
            if (lines.Count > Kept)
                lines.RemoveAt(0);
            Version++;
            LastAt = line.At;
        }

        /// <summary>The player the host's roster seats a member as; its Steam name when unknown.</summary>
        public string NameOf(ulong member)
            => roster?.NetIdOf(member) is int netId and not 0 && playerName(netId) is { } name ? name : SteamMesh.PersonaOf(member);

        /// <summary>The NetId a member plays, 0 when unknown (as of the last 2 s).</summary>
        public int NetIdOf(ulong member) => netIds.TryGetValue(member, out int id) ? id : 0;

        /// <summary>The other seated members as of the last 2 s (none while this one is not seated); read per
        /// frame without allocating.</summary>
        public IReadOnlyList<ulong> Members => members;

        // Steam's lobby is read as new lists: once in a while, not per frame.
        const double MapEveryMs = 2000.0;
        readonly Dictionary<ulong, int> netIds = new Dictionary<ulong, int>();
        readonly List<ulong> members = new List<ulong>();
        double mappedAt = double.NegativeInfinity;

        void Map(double now)
        {
            mappedAt = now;
            lobby.Members(members);
            members.Remove(SteamClient.SteamId);
            for (int i = members.Count - 1; i >= 0; i--)
                if (!Seated(members[i]))
                    members.RemoveAt(i);
            netIds.Clear();
            foreach (ulong member in members)
                netIds[member] = roster.NetIdOf(member);
        }

        public bool IsMuted(ulong member) => muted.Contains(member);

        public void SetMuted(ulong member, bool mute)
        {
            if (mute)
                muted.Add(member);
            else
                muted.Remove(member);
        }

        /// <summary>The other members of the lobby, for the Players page.</summary>
        public List<ulong> Others()
        {
            if (lobby == null)
                return new List<ulong>();
            List<ulong> all = lobby.Members();
            all.Remove(SteamClient.SteamId);
            return all;
        }
    }
}
