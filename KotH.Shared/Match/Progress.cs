using System;
using KotH.Shared.Hosting;
using KotH.Shared.Net;
using KotH.Shared.Simulation;

namespace KotH.Shared.Match
{
    /// <summary>Player levels from XP (Luca, 11.11.2026): level 2 at 200, level 10 at 2500, at most 100;
    /// each level costs about 19 XP more than the one before. Customize opens at 10, Volcano at 15,
    /// Pyramid at 35, Champignon at 50, The Ladder at 60, glow, sparkle trail and Test Map at 100.</summary>
    public static class Levels
    {
        public const int Max = 100;
        public const int CustomizeLevel = 10;
        public const int VolcanoLevel = 15;
        public const int PyramidLevel = 35;
        public const int ChampignonLevel = 50;
        public const int TheLadderLevel = 60;
        public const int GlowLevel = 100;
        public const int TestMapLevel = 100;

        /// <summary>The level required to choose a built-in map in the lobby (0 when open from the start).</summary>
        public static int MapLevel(string map) => map switch
        {
            Maps.Volcano => VolcanoLevel,
            Maps.Pyramid => PyramidLevel,
            Maps.TheLadder => TheLadderLevel,
            Maps.Test => TestMapLevel,
            _ => 0,
        };

        /// <summary>What reaching a level opens, for the round's XP card; null if nothing.</summary>
        public static string Unlocks(int level) => level switch
        {
            CustomizeLevel => "Customize unlocked: colour your mushroom",
            VolcanoLevel => "Volcano unlocked: new map",
            PyramidLevel => "Pyramid unlocked: new map",
            ChampignonLevel => "Toml unlocked: a good friend of Json",
            TheLadderLevel => "The Ladder unlocked: new map",
            GlowLevel => "Glow, sparkle trail and the Test map unlocked",
            _ => null,
        };

        /// <summary>XP needed in all for a level: (L - 1)(6500 + 350 L) / 36, to the nearest ten.</summary>
        public static int Total(int level)
        {
            if (level <= 1)
                return 0;
            long l = Math.Min(level, Max);
            long exact = (l - 1) * (6500 + 350 * l);
            return (int)((exact + 180) / 360 * 10);
        }

        public static int LevelOf(long xp)
        {
            int level = 1;
            while (level < Max && xp >= Total(level + 1))
                level++;
            return level;
        }

        /// <summary>The level, the XP into it and the XP it takes to the next (0 at the top), for a bar.</summary>
        public static (int Level, int Into, int Span) Into(long xp)
        {
            int level = LevelOf(xp);
            if (level >= Max)
                return (Max, 0, 0);
            int from = Total(level);
            return (level, (int)(xp - from), Total(level + 1) - from);
        }
    }

    /// <summary>The XP and wins one player earns, fed every confirmed tick (no rollback undoes those):
    /// 10 XP a minute of a running round, 1 per second the own team holds the zone, 100 and a win for
    /// winning. Only while online with another person; what is taken (Take) goes to Steam. Leaving a
    /// round that counts costs LeaveXp (Forfeit).</summary>
    public sealed class XpCounter
    {
        public const int TicksPerPlayXp = 6 * HillMatch.TicksPerPoint;
        public const int WinXp = 100;
        public const int LeaveXp = 200;

        int roundTicks, scoreTicks, playLeft, zoneLeft;
        bool over, seen;
        MatchPhase phase;
        RoundXp round;

        /// <summary>Earned and not yet taken.</summary>
        public int Xp { get; private set; }
        public int Wins { get; private set; }

        /// <summary>Whether the last tick was of a running round that counts: leaving it now costs LeaveXp.</summary>
        public bool AtStake { get; private set; }

        /// <summary>What the current round gave so far, or the last one after its end (the card shows it).</summary>
        public RoundXp Round => round;

        /// <summary>One confirmed tick: the round, the own body's score ticks, whether the own team won it.</summary>
        public void Step(in MatchState m, int ownScoreTicks, bool ownTeamWon, bool online)
        {
            // Running (or final Running -> Over tick): count deltas; a fresh round counts tick 1 without awarding mid-round join jumps.
            int played = 0, held = 0;
            bool finalRunningTick = m.Over && !over && phase == MatchPhase.Running;
            if (seen && (m.Phase == MatchPhase.Running || finalRunningTick))
            {
                if (phase == MatchPhase.Running)
                {
                    played = m.RoundTicks >= roundTicks ? m.RoundTicks - roundTicks : m.RoundTicks;
                    held = ownScoreTicks >= scoreTicks ? ownScoreTicks - scoreTicks : ownScoreTicks;
                }
                else if (m.RoundTicks <= 1)
                {
                    played = m.RoundTicks;
                    held = ownScoreTicks <= 1 ? ownScoreTicks : 0;
                }
            }
            bool won = seen && m.Over && !over && ownTeamWon;
            // A round begins with its first running tick, or anew where its clock went back.
            if (m.Phase == MatchPhase.Running && (!seen || phase != MatchPhase.Running || m.RoundTicks < roundTicks))
                round = default;
            (roundTicks, scoreTicks, over, seen, phase) = (m.RoundTicks, ownScoreTicks, m.Over, true, m.Phase);
            AtStake = online && m.Phase == MatchPhase.Running;
            round.Won |= won;
            if (!online)
                return;

            round.Counted |= played > 0 || won;
            round.PlayedTicks += played;
            round.ZoneTicks += held;
            playLeft += played;
            zoneLeft += held;
            int forPlay = playLeft / TicksPerPlayXp, forZone = zoneLeft / HillMatch.TicksPerPoint;
            Xp += forPlay + forZone;
            round.Played += forPlay;
            round.Zone += forZone;
            playLeft %= TicksPerPlayXp;
            zoneLeft %= HillMatch.TicksPerPoint;
            if (won)
            {
                Xp += WinXp;
                Wins++;
                round.Win += WinXp;
            }
        }

        /// <summary>A snapshot's tick for the body: its score, its team's win, and whether another person plays.</summary>
        public void Step(WorldSnapshot snapshot, SimulationBody self, bool connected)
        {
            int score = 0, selfTeam = 0, winnerTeam = 0;
            bool person = false;
            FreeRole role = FreeRole.None;
            MatchState m = snapshot.Match;
            for (int i = 0; i < snapshot.Count; i++)
            {
                SimulationBody body = snapshot.BodyAt(i);
                BodyState bs = snapshot.StateAt(i);
                if (body == self)
                    (score, role, selfTeam) = (bs.ScoreTicks, (FreeRole)bs.Role, bs.Team);
                else if (body.NetId >= NetWorld.FirstPlayerId && !body.Bot)
                    person = true;
                if (m.Winner != null && body == m.Winner)
                    winnerTeam = bs.Team;
            }
            bool sameTeam = m.Winner != null && (m.Winner == self || (selfTeam != 0 && selfTeam == winnerTeam));
            bool won = m.Mode == MatchMode.Free ? FreeWon(snapshot, self, role) : sameTeam;
            // A spectator (joined late) neither earns nor pays for leaving.
            Step(m, score, m.Over && won, connected && (person || Solo) && role != FreeRole.Waiting);
        }

        /// <summary>Re-anchors tick deltas after a stall skip without clearing earned XP or round card.</summary>
        public void Resync() => seen = false;

        /// <summary>Clears per-session tracking when leaving a game so the next session starts clean.</summary>
        public void Reset()
        {
            seen = over = AtStake = false;
            roundTicks = scoreTicks = 0;
            phase = default;
        }

        // HillMatch.Won on a snapshot's states: free, or a catcher with one of its catches still caught.
        static bool FreeWon(WorldSnapshot snapshot, SimulationBody self, FreeRole role)
        {
            if (role is FreeRole.Free or FreeRole.Rescuing)
                return true;
            if (role != FreeRole.Catcher)
                return false;
            for (int i = 0; i < snapshot.Count; i++)
                if ((FreeRole)snapshot.StateAt(i).Role == FreeRole.Caught && snapshot.StateAt(i).MarkedBy == self.NetId)
                    return true;
            return false;
        }

        /// <summary>Test aid (KOTH_XP_SOLO=1): a round without another person counts too.</summary>
        public bool Solo { get; set; }

        /// <summary>The player leaves: a round at stake costs LeaveXp (Luca, 11.11.2026).</summary>
        public void Forfeit()
        {
            if (AtStake)
                Xp -= LeaveXp;
            AtStake = false;
        }

        /// <summary>The XP and wins earned since the last take.</summary>
        public (int Xp, int Wins) Take()
        {
            (int, int) taken = (Xp, Wins);
            Xp = Wins = 0;
            return taken;
        }
    }

    /// <summary>One round's XP by source and the time behind it, for the card at its end. Counted:
    /// some of it was online with another person (else it gave nothing).</summary>
    public struct RoundXp
    {
        public int Played, Zone, Win, PlayedTicks, ZoneTicks;
        public bool Won, Counted;

        public readonly int Total => Played + Zone + Win;
    }
}
