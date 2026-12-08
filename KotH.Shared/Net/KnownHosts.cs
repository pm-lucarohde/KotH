using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using KotH.MapFormat;

namespace KotH.Shared.Net
{
    /// <summary>Trust on first use for direct IP without an invite key (--join ADDRESS): the host key first seen
    /// at an address is kept in known_hosts.toml, and a different one there later ends the connection, as SSH
    /// does. Loopback addresses are never kept (nobody sits between a PC and itself; tests swap keys).</summary>
    public static class KnownHosts
    {
        /// <summary>The file; probes point it elsewhere.</summary>
        public static string Path { get; set; } =
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KotH", "known_hosts.toml");

        /// <summary>Whether this address is one to remember at all.</summary>
        public static bool Applies(string address)
            => !(IPAddress.TryParse(address, out IPAddress ip) && IPAddress.IsLoopback(ip)) && address != "localhost";

        /// <summary>The fingerprint kept for "address:port", null when there is none.</summary>
        public static string Find(string address, int port)
            => Load().TryGetValue(Endpoint(address, port), out string key) ? key : null;

        /// <summary>Keeps the fingerprint seen at "address:port" (first use).</summary>
        public static void Remember(string address, int port, string fingerprint)
        {
            Dictionary<string, string> all = Load();
            all[Endpoint(address, port)] = fingerprint;
            var text = new StringBuilder("# Direct-IP hosts joined without an invite key, and the key each had (trust on first use).\n");
            foreach ((string at, string key) in all)
                text.Append("\n[[host]]\naddress = \"").Append(at).Append("\"\nkey = \"").Append(key).Append("\"\n");
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                string temp = Path + ".new";
                File.WriteAllText(temp, text.ToString());
                File.Move(temp, Path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[net] known hosts not saved: {e.Message}");
            }
        }

        static string Endpoint(string address, int port) => address.Trim().ToLowerInvariant() + ":" + port;

        static Dictionary<string, string> Load()
        {
            var all = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(Path))
                    return all;
                foreach (TomlTable h in TomlTable.Parse(File.ReadAllText(Path)).Array("host"))
                    if (h.String("address") is { Length: > 0 } at && h.String("key") is { Length: > 0 } key && !at.Contains('"') && !key.Contains('"'))
                        all[at] = key;
            }
            catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[net] known hosts unreadable: {e.Message}");
            }
            return all;
        }
    }
}
