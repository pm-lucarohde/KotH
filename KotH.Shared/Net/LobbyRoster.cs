using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace KotH.Shared.Net
{
    /// <summary>Who plays in a Steam round, as its host writes it into the lobby data (only the lobby's owner
    /// can, and the host owns it): member, NetId, and whether it proved the password. Chat, voice, a host
    /// change's claims and the election read only this, never what a member writes about itself.
    /// Text: "tag:netid:proven" joined by commas, tag = Tag(member); anything else reads as empty.</summary>
    public sealed class LobbyRoster
    {
        public const string Key = "roster";
        public const int MaxSeats = 4 * NetWorld.MaxPlayers;

        /// <summary>A seat by its member's tag (never the SteamID itself, see Tag).</summary>
        public readonly record struct Seat(ulong Tag, int NetId, bool Proven);

        readonly Dictionary<ulong, Seat> seats = new Dictionary<ulong, Seat>();

        /// <summary>The lobby the tags are made for; set before Set or Read.</summary>
        public ulong Lobby { get; set; }

        /// <summary>The text last read or made; unchanged text needs no new parse.</summary>
        public string Text { get; private set; } = "";

        public int Count => seats.Count;
        public bool Has(ulong member) => member != 0 && seats.ContainsKey(Tag(member));
        public int NetIdOf(ulong member) => member != 0 && seats.TryGetValue(Tag(member), out Seat s) ? s.NetId : 0;
        public bool Proven(ulong member) => member != 0 && seats.TryGetValue(Tag(member), out Seat s) && s.Proven;
        public bool ProvenTag(ulong tag) => seats.TryGetValue(tag, out Seat s) && s.Proven;

        /// <summary>A member's mark in this lobby's roster: SHA-256 of lobby and SteamID, 64 bits. Members see each
        /// other's SteamIDs and can match it; a stranger browsing the public lobby list learns no player from it.</summary>
        public ulong Tag(ulong member)
        {
            Span<byte> both = stackalloc byte[16];
            Span<byte> hash = stackalloc byte[32];
            BinaryPrimitives.WriteUInt64LittleEndian(both, Lobby);
            BinaryPrimitives.WriteUInt64LittleEndian(both[8..], member);
            SHA256.HashData(both, hash);
            return Math.Max(1UL, BinaryPrimitives.ReadUInt64LittleEndian(hash));
        }

        /// <summary>The tag seated as this NetId, 0 for none.</summary>
        public ulong TagOf(int netId)
        {
            foreach (Seat s in seats.Values)
                if (s.NetId == netId)
                    return s.Tag;
            return 0;
        }

        /// <summary>Takes the host's seats as they are now; true when the text changed.</summary>
        public bool Set(List<Seat> now)
        {
            seats.Clear();
            var text = new StringBuilder();
            foreach (Seat s in now)
                if (s.Tag != 0 && s.NetId >= NetWorld.FirstPlayerId && seats.Count < MaxSeats && seats.TryAdd(s.Tag, s))
                    text.Append(text.Length > 0 ? "," : "").Append(s.Tag.ToString("x16", CultureInfo.InvariantCulture))
                        .Append(':').Append(s.NetId.ToString(CultureInfo.InvariantCulture)).Append(s.Proven ? ":1" : ":0");
            string made = text.ToString();
            bool changed = made != Text;
            Text = made;
            return changed;
        }

        /// <summary>Reads the host's text; false (and empty) for anything but well-formed seats.</summary>
        public bool Read(string text)
        {
            text ??= "";
            if (text == Text)
                return true;
            Text = text;
            seats.Clear();
            if (text.Length == 0)
                return true;
            string[] parts = text.Split(',');
            if (parts.Length > MaxSeats)
                return Fail();
            foreach (string part in parts)
            {
                string[] f = part.Split(':');
                if (f.Length != 3 || f[0].Length != 16 || !ulong.TryParse(f[0], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong tag) ||
                    tag == 0 || !int.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out int netId) || netId < NetWorld.FirstPlayerId ||
                    f[2] is not ("0" or "1") || !seats.TryAdd(tag, new Seat(tag, netId, f[2] == "1")))
                    return Fail();
            }
            return true;
        }

        bool Fail()
        {
            seats.Clear();
            return false;
        }
    }

    /// <summary>The host change's decisions that must not trust a single member: who the others went to
    /// (Split), and whether a member's reported ping location fits what the host measured (Plausible).</summary>
    public static class HostElection
    {
        /// <summary>The host every other seated member names, when at least two of them do and it is seated
        /// itself; else 0. Members outside the roster have no vote.</summary>
        public static ulong Split(ulong me, IReadOnlyList<(ulong Member, ulong Says)> votes, LobbyRoster roster)
        {
            ulong named = 0;
            int voters = 0;
            foreach ((ulong member, ulong says) in votes)
            {
                if (member == me || !roster.Has(member))
                    continue;
                if (says == 0 || says == me || named != 0 && says != named)
                    return 0;
                named = says;
                voters++;
            }
            return voters >= 2 && roster.Has(named) ? named : 0;
        }

        /// <summary>A location may say a member is farther than the round trip the host measured, never
        /// much nearer: that is a lie to be chosen as heir. Unknown values pass.</summary>
        public static bool Plausible(int estimatedMs, double measuredRttMs)
            => estimatedMs < 0 || !(measuredRttMs > 0.0) || estimatedMs >= measuredRttMs * 0.5 - 20.0;
    }
}
