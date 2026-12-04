using System;

namespace KotH.Client.Settings
{
    /// <summary>The settings in force for this process: read once at the start, replaced by the
    /// Settings page's Apply (and saved). Scripts read <see cref="Applied"/> every frame, so a map
    /// change or a new figure needs nothing; <see cref="Version"/> counts the applies.</summary>
    public static class ClientSettings
    {
        static PlayerSettings applied;

        public static PlayerSettings Applied => applied ??= SettingsFile.Load();

        public static int Version { get; private set; }

        /// <summary>After every Apply, with the new settings.</summary>
        public static event Action<PlayerSettings> Changed;

        /// <summary>The chosen UI language: kept and saved immediately.</summary>
        public static void RememberLanguage(string code)
        {
            PlayerSettings s = Applied;
            if (s.Language == code)
                return;
            s.Language = code;
            SettingsFile.Save(s);
        }

        /// <summary>The tutorial was offered (either answer) or played: saved at once, the Settings page's draft untouched.</summary>
        public static void MarkTutorialSeen()
        {
            PlayerSettings s = Applied;
            if (s.TutorialSeen)
                return;
            s.TutorialSeen = true;
            SettingsFile.Save(s);
        }

        /// <summary>A parkour finish: kept and saved if it beats the best. True for a new best.</summary>
        public static bool RecordTutorialBest(float seconds)
        {
            PlayerSettings s = Applied;
            if (s.TutorialBest > 0f && s.TutorialBest <= seconds)
                return false;
            s.TutorialBest = seconds;
            SettingsFile.Save(s);
            return true;
        }

        /// <summary>The Host page's choices: kept and saved, nothing to apply.</summary>
        public static void RememberHost(PlayerSettings from)
        {
            PlayerSettings s = Applied;
            (s.HostName, s.HostPrivate, s.HostModded, s.HostMode, s.HostMaxPlayers) = (from.HostName, from.HostPrivate, from.HostModded, from.HostMode, from.HostMaxPlayers);
            s.HostLanguages = (string[])from.HostLanguages.Clone();
            s.HostRegions = (string[])from.HostRegions.Clone();
            SettingsFile.Save(s);
        }

        /// <summary>The host's next round (Esc menu, Round): its mode and values, saved at once.</summary>
        public static void RememberRound(PlayerSettings from)
        {
            PlayerSettings s = Applied;
            (s.HostMode, s.HostStartPercent, s.HostHit, s.HostKnock) = (from.HostMode, from.HostStartPercent, from.HostHit, from.HostKnock);
            (s.HostBots, s.HostBotCount, s.HostAutoStart, s.HostMaxPlayers) = (from.HostBots, from.HostBotCount, from.HostAutoStart, from.HostMaxPlayers);
            SettingsFile.Save(s);
        }

        public static void Apply(PlayerSettings settings)
        {
            // The page's draft may be older than the tutorial's marks: those stay as they are.
            PlayerSettings before = Applied;
            applied = settings.Clone();
            (applied.TutorialSeen, applied.TutorialBest) = (before.TutorialSeen, before.TutorialBest);
            Version++;
            SettingsFile.Save(applied);
            Changed?.Invoke(applied);
        }
    }
}
