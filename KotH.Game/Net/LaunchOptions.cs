using System;
using System.Globalization;
using KotH.Client.Menu;
using KotH.Client.Steam;
using KotH.Shared.Hosting;
using KotH.Shared.Match;
using KotH.Shared.Net;

namespace KotH.Client.Net
{
    /// <summary>What the client was started with; without --host, --join or --offline the main menu. Options:
    /// --host [--port N] [--min-players N], --join ADDRESS[:PORT] [--key FP] or "koth://join?…", --offline, --name NAME, --display N
    /// (monitor, 0 first), --bots N, --bot-seed N, --map NAME (to play on; joiners take the host's), --fps N (cap; these two
    /// over settings.toml), --password TEXT (a private round, hosting or joining), --dlss off|dlaa|quality|balanced|performance|ultra (or KOTH_DLSS), +connect_lobby ID (Steam's invite).</summary>
    public sealed class LaunchOptions
    {
        public bool Host;
        public string JoinAddress;

        /// <summary>Joining by direct IP: the host key's fingerprint the host must have (an invite code's, --key).</summary>
        public string JoinKey;
        public bool Offline;
        public int Port = LiteNetTransport.DefaultPort;
        public string Name;
        /// <summary>--min-players: start at this many, people and bots; 0 (the default) at a full lobby (StartAt).</summary>
        public int MinPlayers;

        /// <summary>Solo or teams (--mode duo|trio|squad, the Host server page); a guest plays the host's.</summary>
        public MatchMode Mode;

        /// <summary>The host's lobby (Esc menu, Round): start only by hand, no bots; the next round's values.</summary>
        public bool ManualStart, BotsOff;
        public RoundRules Rules;

        /// <summary>The most on the host's server (Host page, Round), 0 for the mode's most.</summary>
        public int MaxPlayers;

        /// <summary>The room the host gives its mode: MaxPlayers, cut to what the mode takes.</summary>
        public int Room => MaxPlayers > 0 ? Math.Min(MaxPlayers, HillMatch.MaxPlayers(Mode)) : HillMatch.MaxPlayers(Mode);

        /// <summary>How many the lobby starts with by itself: --min-players, else a full lobby (Luca).</summary>
        public int StartAt => MinPlayers > 0 ? MinPlayers : Room;
        public int? Display;
        public int Bots = 3;
        public int BotSeed = 1;
        public string Map = Maps.Default;

        /// <summary>--map-file DIR: a custom map package, played instead of --map (alone) and known as a guest.</summary>
        public string MapFile;
        public int? Fps;
        /// <summary>--dlss or KOTH_DLSS, over the settings; null when neither is given.</summary>
        public KotH.Client.Rendering.Dlss.DlssMode? Dlss;

        /// <summary>The own figure's colours as shown and sent: look.toml (LookFile) from level 10, the painted
        /// ones below (PlayerProgress); for shots KOTH_SHOT_LOOK ("cap,skin,leaves,gloves,spores" as hex, empty keeps one).</summary>
        public FigureLook Look;

        /// <summary>The colours in look.toml, what Customize changes; Look once the level allows.</summary>
        public FigureLook SavedLook;

        /// <summary>Hosting or joining through a Steam lobby (the main menu), not direct IP.</summary>
        public bool Steam;

        /// <summary>Hosting: the password of a private round (Host server page, --password), null for none.
        /// Joining: the password to answer the host's challenge with.</summary>
        public string Password;

        public bool Networked => Host || JoinAddress != null || Steam;

        /// <summary>Joins someone else's game, so the map comes from that host.</summary>
        public bool Joining => !Host && JoinAddress != null;

        /// <summary>Starts in the main menu: not told to host, join or play alone. Shots
        /// and headless runs (KOTH_SHOT, KOTH_HEADLESS) play alone as before, unless
        /// KOTH_SHOT_MENU asks for the menu.</summary>
        public bool ShowsMenu;

        /// <summary>A shot or headless test run (KOTH_SHOT, KOTH_HEADLESS): nothing waits for an answer.</summary>
        public bool Test;

        /// <summary>--tutorial: straight into the tutorial's course, no menu.</summary>
        public bool Tutorial;

        static LaunchOptions current;

        /// <summary>The options of this process, read once from its command line.</summary>
        public static LaunchOptions Current => current ??= Parse(Environment.GetCommandLineArgs());

        public static LaunchOptions Parse(string[] args)
        {
            var o = new LaunchOptions { Host = Array.IndexOf(args, "--host") >= 0, Offline = Array.IndexOf(args, "--offline") >= 0 };

            if (Text(args, "--join") is { } invite && Invites.TryParse(invite, out string at, out int atPort, out string key))
            {
                o.JoinAddress = at;
                o.Port = atPort;
                o.JoinKey = key;
            }
            else if (Text(args, "--join") is { } join)
            {
                // "host:port", but an IPv6 address has colons of its own.
                int colon = join.LastIndexOf(':');
                if (colon > 0 && join.IndexOf(':') == colon && int.TryParse(join[(colon + 1)..], out int port))
                {
                    o.JoinAddress = join[..colon];
                    o.Port = port;
                }
                else
                    o.JoinAddress = join;
            }

            // An invite's port is the host's; --port only for hosting or a bare address.
            if (Number(args, "--port") is { } p && o.JoinKey == null)
                o.Port = p;
            o.JoinKey = Text(args, "--key") ?? o.JoinKey;
            if (Number(args, "--min-players") is { } min)
                o.MinPlayers = Math.Clamp(min, 1, NetWorld.MaxPlayers);
            if (Text(args, "--mode") is { } mode)
                o.Mode = HillMatch.ParseMode(mode) ?? MatchMode.Solo;
            o.Display = Number(args, "--display");
            if (Number(args, "--bots") is { } bots)
                o.Bots = Math.Clamp(bots, 0, NetWorld.MaxPlayers - 1);
            else if (o.Host)
                o.Bots = 0;   // a server starts without bots unless asked (Luca)
            if (Number(args, "--bot-seed") is { } seed)
                o.BotSeed = seed;
            o.Map = Text(args, "--map") ?? o.Map;
            o.MapFile = Text(args, "--map-file");
            o.Password = Text(args, "--password");
            o.Fps = Number(args, "--fps");
            if ((Text(args, "--dlss") ?? Environment.GetEnvironmentVariable("KOTH_DLSS")) is { } dlss)
                o.Dlss = KotH.Client.Rendering.Dlss.Dlss.ParseMode(dlss);
            o.Name = HostSession.CleanName(Text(args, "--name") ?? SteamClient.PersonaName);
            if (ulong.TryParse(Text(args, "+connect_lobby"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong lobby))
                SteamClient.Invite(lobby);
            o.SavedLook = LookFile.Load();
            o.Look = PlayerProgress.Shown(o.SavedLook);
            if (Environment.GetEnvironmentVariable("KOTH_SHOT_LOOK") is { } shot)
            {
                // Colours in order (cap ... trail), then words: champignon, glow, sparks|stars|spores.
                string[] parts = shot.Split(',');
                for (int i = 0; i < parts.Length; i++)
                    if (i < FigureLook.Colors && LookFile.ParseHex(parts[i]) is { } rgb)
                        o.Look[i] = o.SavedLook[i] = rgb;
                    else if (parts[i] == "champignon")
                    {
                        o.Look.Become(FigureLook.Champignon);
                        o.SavedLook.Become(FigureLook.Champignon);
                    }
                    else if (parts[i] == "glow")
                        o.Look.Glows = o.SavedLook.Glows = true;
                    else if (Array.IndexOf(new[] { "sparks", "stars", "spores" }, parts[i]) is >= 0 and var shape)
                        o.Look.TrailShape = o.SavedLook.TrailShape = (byte)(shape + 1);
            }
            bool test = Environment.GetEnvironmentVariable("KOTH_SHOT") != null || Environment.GetEnvironmentVariable("KOTH_HEADLESS") == "1";
            o.Test = test;
            o.Tutorial = Array.IndexOf(args, "--tutorial") >= 0 && !o.Networked;
            o.ShowsMenu = !o.Networked && !o.Offline && !o.Tutorial && (!test || Environment.GetEnvironmentVariable("KOTH_SHOT_MENU") == "1");
            return o;
        }

        static string Text(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        static int? Number(string[] args, string name)
            => int.TryParse(Text(args, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
    }
}
