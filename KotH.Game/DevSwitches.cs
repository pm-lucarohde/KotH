using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;

namespace KotH.Client
{
    /// <summary>The KOTH_* test switches (shots, logs, fake input, open microphone, other app ids) work only
    /// in a development build: KOTH_DEV=1, or a koth.dev file beside the game (Tools/publish_aot.sh writes it,
    /// a shipped build has none). Elsewhere they are dropped before anything reads them, so a stranger's
    /// "set this launch option" does nothing; a few display and Steam fallbacks for players stay.</summary>
    public static class DevSwitches
    {
        public const string MarkerFile = "koth.dev";

        static readonly HashSet<string> ForPlayers = new HashSet<string>(StringComparer.Ordinal)
        {
            "KOTH_X11", "KOTH_MAILBOX", "KOTH_VSYNC", "KOTH_SWAPCHAIN_IMAGES", "KOTH_STEAM", "KOTH_PIPELINEWARM",
        };

        /// <summary>Whether the test switches are on in this process.</summary>
        public static bool On { get; private set; }

        /// <summary>First thing in Main: drops the test switches unless this is a development build.</summary>
        public static void Apply()
        {
            On = Environment.GetEnvironmentVariable("KOTH_DEV") == "1" || File.Exists(Path.Combine(AppContext.BaseDirectory, MarkerFile));
            if (On)
                return;
            var dropped = new List<string>();
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
                if (e.Key is string name && name.StartsWith("KOTH_", StringComparison.Ordinal) && !ForPlayers.Contains(name))
                    dropped.Add(name);
            foreach (string name in dropped)
                Environment.SetEnvironmentVariable(name, null);
            if (dropped.Count > 0)
                Console.WriteLine($"[start] {dropped.Count} test switch(es) ignored: not a development build (KOTH_DEV=1 or {MarkerFile})");
        }
    }
}
