using System;

namespace KotH.Shared.Net
{
    /// <summary>Personal data in console lines (SteamIDs, addresses, invites): in full only with KOTH_NETLOG=1,
    /// else cut to its last four characters, which still tells peers apart in a log.</summary>
    public static class NetLog
    {
        public static readonly bool Full = Environment.GetEnvironmentVariable("KOTH_NETLOG") == "1";

        public static string Id(object value)
        {
            string s = value?.ToString() ?? "";
            return Full || s.Length <= 4 ? s : "…" + s[^4..];
        }
    }
}
