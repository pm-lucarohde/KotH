using System;
using System.Collections.Generic;
using KotH.Client.Localization;
using KotH.Client.Menu;
using KotH.Client.Net;
using KotH.Client.Player;
using KotH.Client.Settings;
using KotH.Shared.Combat;
using KotH.Shared.Match;
using KotH.Shared.Net;
using KotH.Shared.Simulation;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Corner = KotH.Client.Menu.MenuOverlay.Corner;

namespace KotH.Client.Hud
{
    /// <summary>The round on screen (HudView): own points and time at the top, the zone with the
    /// warm-up bar below, the best four top right, own damage at the bottom, the winner in the
    /// middle; before a networked round it waits or counts down. Reads the match and the bodies,
    /// never writes.</summary>
    [DataContract("KotH.HillBoard")]
    public sealed partial class HillBoard : SyncScript
    {
        [Display("Free", "Colours")] public Color FreeColor = Color.White;
        [Display("Own zone", "Colours")] public Color OwnColor = new Color(30, 200, 230);
        [Display("Contested", "Colours")] public Color ContestedColor = new Color(255, 205, 60);
        [Display("Enemy", "Colours")] public Color EnemyColor = new Color(255, 85, 70);

        /// <userdoc>An enemy stands alone in the zone and is capturing it, so scores no points yet.</userdoc>
        [Display("Enemy capturing", "Colours")] public Color EnemyTakingColor = new Color(255, 140, 30);

        /// <userdoc>How many of the best the leaderboard top right shows (at most 4); the own row joins below them</userdoc>
        [Display("Leaderboard", "Display")] public int Leaders = 4;

        [DataMemberIgnore] public HillMatch Match { get; set; }
        [DataMemberIgnore] public SimulationSystem Simulation { get; set; }

        /// <summary>The body this screen belongs to, named "You" everywhere.</summary>
        [DataMemberIgnore] public SimulationBody Self { get; set; }

        /// <summary>Networked: the round as the host confirmed it, for the winner banner.</summary>
        [DataMemberIgnore] public Func<MatchState?> ConfirmedRound { get; set; }

        /// <summary>Networked: the own XP, for the round's card at its end (null offline: it gives none).</summary>
        [DataMemberIgnore] public ProgressKeeper Progress { get; set; }

        /// <summary>Networked: what to say while there is no game, such as connecting.</summary>
        [DataMemberIgnore] public Func<string> Notice { get; set; }

        /// <summary>Whether a menu or the chat has the keys: then the scoreboard key shows nothing.</summary>
        [DataMemberIgnore] public Func<bool> Blocked { get; set; }

        // Test aid for shots: KOTH_SHOT_HUD=banner shows the winner banner with a sample.
        static readonly bool PretendBanner = Environment.GetEnvironmentVariable("KOTH_SHOT_HUD") == "banner" || XpCard.Pretend;

        // Test aid for shots: KOTH_SHOT_HUD=board holds the scoreboard key.
        static readonly bool PretendHeld = Environment.GetEnvironmentVariable("KOTH_SHOT_HUD") == "board";

        // The whole HUD this much smaller than laid out in HudView (Luca).
        const float Size = 0.9f;

        // The banner pops in this many seconds, and fades in in these.
        const float PopSeconds = 0.35f, FadeSeconds = 0.2f;

        HudView view;
        HudRenderer hud;
        MenuOverlay top, points, status, track, fill, board, ranks, full, hurt, ammo, dashChip, banner, countdown, notice;
        MenuOverlay role, call, watch, wheel, pointer, wheelCaption;
        MenuOverlay[] overlays;
        XpCard xpCard;
        float scale;
        readonly List<SimulationBody> ranking = new List<SimulationBody>();

        // Rebuilt once per tick, not per frame: the values only change then.
        int builtTick = -1, builtLang = -1;
        string statusText = "", bannerText = "";
        float warmup, popped = -1f;

        // Texts made again only when their numbers, names or language change, so a tick allocates nothing.
        NumberText countText, clockText, winText;
        FormatText statusFmt, bannerFmt, waitFmt, startFmt, needsFmt, callFmt;
        readonly NumberText[] rankText = new NumberText[HudView.Rows], scoreText = new NumberText[HudView.Rows];
        readonly NumberText[] fullRankText = new NumberText[HudView.FullRows], fullScoreText = new NumberText[HudView.FullRows];
        bool fullHeld;   // the scoreboard key is held: everyone in the middle
        Comparison<SimulationBody> scoreOrder;

        // The own blaster's shots and progress as last shown.
        Blaster blaster;
        int shownShots = -1, shownNext = -1;
        uint shownSpores = uint.MaxValue;

        // The own dash and its progress as last shown.
        Dash dash;
        int shownDash = -1, shownDashNext = -1;

        // The own damage percent, its text rebuilt only when it changes.
        SimulationBody damageOf;
        DamagePercent damage;
        float shownDamage = float.NaN;

        public override void Start()
        {
            MenuOverlay.Start<MenuApp>();
            hud = HudRenderer.Of(this);
            view = new HudView();
            view.Own(ToAvalonia(OwnColor));
            view.TakeParts();

            // In units of a screen 1080 high; see HudView for the pieces' 24 of shadow room.
            // The own damage sits at the bottom middle (Luca).
            top = new MenuOverlay(view.TopPart, Corner.TopCenter, 0f, 8f, Size);
            points = new MenuOverlay(view.PointsPart, Corner.TopCenter, 0f, 8f, Size);
            status = new MenuOverlay(view.StatusPart, Corner.TopCenter, 0f, 72f, Size);
            track = new MenuOverlay(view.TrackPart, Corner.TopCenter, 0f, 124f, Size);
            fill = new MenuOverlay(view.FillPart, Corner.TopCenter, 0f, 152f, Size);
            board = new MenuOverlay(view.BoardPart, Corner.TopRight, 8f, 8f, Size);
            ranks = new MenuOverlay(view.RanksPart, Corner.TopRight, 8f, 8f, Size);
            // Everyone in the best list's place, while the scoreboard key is held.
            full = new MenuOverlay(view.FullPart, Corner.TopRight, 8f, 8f, Size);
            hurt = new MenuOverlay(view.DamagePart, Corner.BottomCenter, 0f, 16f, Size);
            // Dash in the bottom-right corner, the blaster's spores in the bottom-left while it is up.
            dashChip = new MenuOverlay(view.DashPart, Corner.BottomRight, 8f, 12f, Size);
            ammo = new MenuOverlay(view.AmmoPart, Corner.BottomLeft, 8f, 12f, Size);
            // The middle ones stay at a third of the height however small: 322 / Size.
            banner = new MenuOverlay(view.BannerPart, Corner.TopCenter, 0f, 358f, Size);
            countdown = new MenuOverlay(view.CountdownPart, Corner.TopCenter, 0f, 470f, Size);
            notice = new MenuOverlay(view.NoticePart, Corner.TopCenter, 0f, 358f, Size);
            // 1, 2, 3, Free: the role in the free corner, the count above the banner's place, the wheel's
            // pointer tip 10 into its rim (the wheel's 420 sit 24 into its part).
            role = new MenuOverlay(view.RolePart, Corner.BottomLeft, 8f, 12f, Size);
            call = new MenuOverlay(view.CallPart, Corner.TopCenter, 0f, 200f, Size);
            watch = new MenuOverlay(view.WatchPart, Corner.BottomCenter, 0f, 16f, Size);
            wheel = new MenuOverlay(view.WheelPart, Corner.TopCenter, 0f, 190f, Size);
            pointer = new MenuOverlay(view.PointerPart, Corner.TopCenter, 0f, 162f, Size);
            wheelCaption = new MenuOverlay(view.WheelCaptionPart, Corner.TopCenter, 0f, 652f, Size);
            xpCard = new XpCard(Size);
            overlays = new[] { top, points, status, track, fill, board, ranks, full, hurt, ammo, dashChip, banner, countdown, notice,
                               role, call, watch, wheel, pointer, wheelCaption };
            overlays = [.. overlays, .. xpCard.Overlays];
            foreach (MenuOverlay overlay in overlays)
            {
                overlay.Visible = false;
                hud.Add(overlay);
            }
        }

        public override void Cancel()
        {
            XpCard.Forget();
            if (overlays == null)
                return;
            foreach (MenuOverlay overlay in overlays)
            {
                hud.Remove(overlay);
                overlay.Dispose();
            }
            overlays = null;
        }

        /// <summary>What the zone means for this screen; the visual uses the same colours. In 1, 2, 3, Free:
        /// red with a catcher in it, own while the own count runs, else for the catcher orange with runners in.</summary>
        public static ZoneLook Look(HillMatch match, SimulationBody self)
        {
            MatchState m = match.State;
            int warmupTicks = match.WarmupTicks;
            if (match.IsFree)
            {
                if (m.Phase != MatchPhase.Running || m.Inside == 0 || self?.Simulation is not { } sim)
                    return ZoneLook.Free;
                if (match.CatcherIn(sim.Bodies))
                    return ZoneLook.Enemy;
                if (self.Role is FreeRole.Runner or FreeRole.Rescuing && self.RoleTicks > 0)
                    return ZoneLook.Own;
                return self.Role == FreeRole.Catcher ? ZoneLook.EnemyTaking : ZoneLook.Contested;
            }
            if (m.Over || m.Inside == 0)
                return ZoneLook.Free;
            if (m.Holder == null)
                return ZoneLook.Contested;
            if (HillMatch.SameTeam(m.Holder, self))
                return ZoneLook.Own;
            return m.Holder.AloneTicks > warmupTicks ? ZoneLook.Enemy : ZoneLook.EnemyTaking;
        }

        public Color ColorOf(ZoneLook look) => look switch
        {
            ZoneLook.Own => OwnColor,
            ZoneLook.Contested => ContestedColor,
            ZoneLook.Enemy => EnemyColor,
            ZoneLook.EnemyTaking => EnemyTakingColor,
            _ => FreeColor,
        };

        public override void Update()
        {
            if (overlays == null)
                return;
            Vector2 screen = Rendering.ResolutionScaler.ScreenSize(GraphicsDevice.Presenter.BackBuffer);
            scale = screen.Y / (float)MenuOverlay.DesignHeight * Size;
            foreach (MenuOverlay overlay in overlays)
                overlay.Place(screen);

            // Behind the load screen, which hides the rest of the HUD, every part
            // renders and uploads its sample texts once: Skia learns the type
            // and each texture exists before the game is seen.
            if (Services.GetService<LoadScreen>() is { Covers: true })
                foreach (MenuOverlay overlay in overlays)
                    overlay.Visible = true;
            else
                Show((float)Game.UpdateTime.Elapsed.TotalSeconds);

            MenuOverlay.Tick(Game.UpdateTime.FrameCount);
            foreach (MenuOverlay overlay in overlays)
                overlay.Upload(Game.GraphicsContext.CommandList);
        }

        /// <summary>Hands this frame's values to the view and picks the parts that show.</summary>
        void Show(float seconds)
        {
            if (builtLang != Loc.Version)
            {
                builtLang = Loc.Version;
                builtTick = -1;
                shownDamage = float.NaN;
                watchShown = null;
                captionShown = -1;
                roleText = "";
                teamNames.Clear();
                view.ApplyLanguage();
            }
            string says = Simulation != null ? Notice?.Invoke() : null;
            notice.Visible = says != null;
            if (says != null)
                view.Say(says);
            bool round = Simulation != null && Match != null;
            bool held = round && says == null && Blocked?.Invoke() != true && ScoreboardHeld();
            if (held != fullHeld)
                (fullHeld, builtTick) = (held, -1);   // the full list fills at once
            if (round)
                Rebuild();

            top.Visible = points.Visible = round;
            board.Visible = ranks.Visible = round && !held;
            full.Visible = held;
            status.Visible = round && statusText.Length > 0;
            track.Visible = fill.Visible = round && warmup > 0f;
            fill.Reveal = warmup;
            bool inRound = Self?.IsOut != true;
            hurt.Visible = round && inRound && ShowDamage();
            ammo.Visible = round && inRound && ShowShots();
            dashChip.Visible = round && inRound && ShowDash();
            ShowFree(round && says == null && !held);

            bool won = round && bannerText.Length > 0 && says == null && !held;
            banner.Visible = countdown.Visible = won;
            popped = won ? popped < 0f ? 0f : popped + seconds : -1f;
            if (won)
            {
                // The first frame stays clear: the new title may not be rendered yet.
                banner.Zoom = 0.85f + 0.15f * MainMenu.BackOut(Math.Min(1f, popped / PopSeconds));
                banner.Alpha = countdown.Alpha = Math.Min(1f, popped / FadeSeconds);
            }
            xpCard.Show(seconds, won, scale, Progress);
        }

        void Rebuild()
        {
            int tick = Simulation.CurrentTick;
            if (tick == builtTick)
                return;
            builtTick = tick;

            MatchState m = Match.State;
            if (Match.IsFree && m.Phase is MatchPhase.Running or MatchPhase.Over)
            {
                RebuildFree(m, Look(Match, Self));
                return;
            }
            int own = Self != null ? HillMatch.Points(Self.ScoreTicks) : 0;
            int win = Match.WinTicks / HillMatch.TicksPerPoint;
            int left = (Math.Max(0, Match.LimitTicks - m.RoundTicks) + HillMatch.TicksPerPoint - 1) / HillMatch.TicksPerPoint;
            string caption = Loc.T("hud.points"), count = null, time = null;

            ZoneLook look = Look(Match, Self);
            // In teams the team is meant: "you" for the own, all names for another team.
            bool team = Match.Teamed && Mate(Self) != null;
            statusText = look switch
            {
                ZoneLook.Own => Self.AloneTicks > Match.WarmupTicks ? Loc.T(team ? "hud.team_holds" : "hud.you_hold")
                                                                    : Loc.T(team ? "hud.team_capturing" : "hud.you_capturing"),
                ZoneLook.Contested => Loc.T("hud.contested"),
                ZoneLook.Enemy => statusFmt.Of(Mate(m.Holder) != null ? "hud.enemies_hold" : "hud.enemy_holds", TeamName(m.Holder)),
                ZoneLook.EnemyTaking => statusFmt.Of(Mate(m.Holder) != null ? "hud.enemies_capturing" : "hud.enemy_capturing", TeamName(m.Holder)),
                _ => Loc.T("hud.zone_free"),
            };

            warmup = look == ZoneLook.Own && Self.AloneTicks <= Match.WarmupTicks && Match.WarmupTicks > 0
                ? (float)Self.AloneTicks / Match.WarmupTicks : 0f;

            if (m.Phase == MatchPhase.Waiting)
            {
                // People and bots against the full lobby; the host starting by hand, or short of the mode's fewest.
                bool tooFew = HillMatch.CountPlayers(Simulation.Bodies) < HillMatch.FewestOf(m.Mode);
                caption = tooFew ? needsFmt.Of("hud.mode_needs", Loc.ModeName(m.Mode), Loc.Number(HillMatch.FewestOf(m.Mode)))
                        : m.ManualStart ? Loc.T("hud.host_starts")
                        : Match.Mode == MatchMode.Solo ? Loc.T("hud.waiting_players") : waitFmt.Of("hud.mode_waiting", Loc.ModeName(Match.Mode));
                count = m.ManualStart || tooFew ? "" : countText.Of(CountFormat, HillMatch.CountPlayers(Simulation.Bodies), m.MinPlayers, ltr: true);
                time = statusText = "";
            }
            else if (m.Phase == MatchPhase.Countdown)
            {
                caption = Match.Mode == MatchMode.Solo ? Loc.T("hud.match_starts_in") : startFmt.Of("hud.mode_starts_in", Loc.ModeName(Match.Mode));
                count = "";
                time = Clock((m.PhaseTicks + HillMatch.TicksPerPoint - 1) / HillMatch.TicksPerPoint);
                statusText = "";
            }
            count ??= countText.Of(CountFormat, own, win, ltr: true);
            time ??= Clock(left);
            view.Bar(caption, count, time);
            view.Zone(statusText, ToAvalonia(ColorOf(look)));

            // Networked, a win shows only once no rollback can take it back.
            MatchState final = ConfirmedRound != null ? ConfirmedRound() ?? default : m;
            if (final.Over || PretendBanner)
            {
                bool ownWin = HillMatch.SameTeam(final.Winner, Self) && Self != null;
                bannerText = PretendBanner ? Loc.T("hud.you_win")
                           : final.Winner == null ? Loc.T("hud.draw")
                           : ownWin ? Loc.T("hud.you_win")
                           : bannerFmt.Of(Mate(final.Winner) != null ? "hud.winner_team" : "hud.winner_single", TeamName(final.Winner));
                int seconds = PretendBanner ? 10 : (final.PhaseTicks + HillMatch.TicksPerPoint - 1) / HillMatch.TicksPerPoint;
                view.Win(bannerText, PretendBanner || ownWin,
                         winText.Of(Loc.T(Match.Stage == MatchStage.Round ? "hud.lobby_in" : "hud.new_round_in"), seconds));
            }
            else
                bannerText = "";

            // One row per team: its lead, named for all.
            ranking.Clear();
            IReadOnlyList<SimulationBody> bodies = Simulation.Bodies; // by index: foreach over the interface boxes
            for (int i = 0; i < bodies.Count; i++)
                if (HillMatch.LeadOf(bodies[i], bodies) == bodies[i])
                    ranking.Add(bodies[i]);
            ranking.Sort(scoreOrder ??= ByScore);
            ShowRanking(free: false);
        }

        bool ScoreboardHeld()
        {
            PlayerSettings s = ClientSettings.Applied;
            return PretendHeld || Input.IsKeyDown(s.Key(Binding.Scoreboard)) || Gamepad.Pad.Down(s.Button(PadAction.Scoreboard));
        }

        // The ranking to the lists: the best top right and the own row (its team's) apart below them when it is
        // not among them, with its real place; while the key is held every row there instead.
        void ShowRanking(bool free)
        {
            int best = Math.Min(Math.Min(Leaders, HudView.Rows - 1), ranking.Count), own = -1;
            for (int i = 0; i < ranking.Count && own < 0; i++)
                own = IsOwnRow(ranking[i], free) ? i : -1;
            bool apart = own >= best;
            view.Ranked(best + (apart ? 1 : 0), apart);
            for (int i = 0; i < best; i++)
                view.Rank(i, rankText[i].Of("{0}", i + 1, ltr: true), RowName(ranking[i], free), RowScore(ref scoreText[i], ranking[i], free), IsOwnRow(ranking[i], free));
            if (apart)
                view.Rank(best, rankText[best].Of("{0}", own + 1, ltr: true), RowName(ranking[own], free), RowScore(ref scoreText[best], ranking[own], free), true);
            if (!fullHeld)
                return;
            int all = Math.Min(HudView.FullRows, ranking.Count);
            view.FullRanked(all);
            for (int i = 0; i < all; i++)
                view.FullRank(i, fullRankText[i].Of("{0}", i + 1, ltr: true), RowName(ranking[i], free),
                              RowScore(ref fullScoreText[i], ranking[i], free), IsOwnRow(ranking[i], free));
        }

        // A row's player and its text: by team and points, in 1, 2, 3, Free by player and role.
        bool IsOwnRow(SimulationBody b, bool free) => free ? b == Self : HillMatch.SameTeam(b, Self);
        string RowName(SimulationBody b, bool free) => free ? NameOf(b) : TeamName(b);
        string RowScore(ref NumberText text, SimulationBody b, bool free)
            => free ? StatusOf(b) : text.Of("{0}", HillMatch.Points(b.ScoreTicks), ltr: true);

        // Ties keep the body list's order, so the list does not flicker.
        int ByScore(SimulationBody a, SimulationBody b)
        {
            int points = b.ScoreTicks.CompareTo(a.ScoreTicks);
            return points != 0 ? points : IndexOf(a).CompareTo(IndexOf(b));
        }

        /// <summary>The own damage percent to the view when it changed; false while there is none.</summary>
        bool ShowDamage()
        {
            if (Self != damageOf)
            {
                damageOf = Self;
                damage = Self?.Entity.Get<DamagePercent>();
                shownDamage = float.NaN;
            }
            if (damage == null)
                return false;
            if (damage.Percent != shownDamage)
            {
                shownDamage = damage.Percent;
                view.Hurt(Loc.Percent(shownDamage, "F1"));
            }
            return true;
        }

        /// <summary>The own blaster's shots to the view when they changed; false while it is not up.</summary>
        bool ShowShots()
        {
            if (Self != damageOf || blaster?.Entity != Self?.Entity)
                blaster = Self?.Entity.Get<Blaster>();
            if (blaster == null || !blaster.State.Selected)
                return false;
            // In the own spore colour (Luca), set again when it changed.
            uint spores = LaunchOptions.Current.Look[FigureLook.Spores];
            if (spores != shownSpores)
            {
                shownSpores = spores;
                var painted = new Color3(HudView.SporePainted.R / 255f, HudView.SporePainted.G / 255f, HudView.SporePainted.B / 255f);
                Color3 c = FigureColors.Spores(LaunchOptions.Current.Look, painted);
                view.Spores(ToAvalonia(new Color(c.R, c.G, c.B, 1f)));
            }
            BlasterState s = blaster.State;
            int per = blaster.PointsPerShot * HillMatch.TicksPerPoint;
            // In whole pixels of the bar, so a tick only redraws when it shows.
            int next = s.Shots >= blaster.MaxShots || per <= 0 ? 0 : s.Progress * 190 / per;
            if (s.Shots != shownShots || next != shownNext)
            {
                shownShots = s.Shots;
                shownNext = next;
                view.Shots(s.Shots, next / 190.0);
            }
            return true;
        }

        /// <summary>The own dash to the view when it changed; false for a body without one.</summary>
        bool ShowDash()
        {
            if (dash?.Entity != Self?.Entity)
                dash = Self?.Entity.Get<Dash>();
            if (dash == null)
                return false;
            DashState s = dash.State;
            int per = dash.PointsPerDash * HillMatch.TicksPerPoint;
            int next = s.Charges >= dash.MaxDashes || per <= 0 ? 0 : s.Progress * 136 / per;
            if (s.Charges != shownDash || next != shownDashNext)
            {
                shownDash = s.Charges;
                shownDashNext = next;
                view.Dash(s.Charges > 0, next / 136.0);
            }
            return true;
        }

        const string CountFormat = "{0} / {1}";

        string Clock(int seconds) => clockText.Of("{0}:{1:D2}", seconds / 60, seconds % 60, ltr: true);

        // A text from a format and up to two numbers, formatted again only when one of them or the language changes.
        struct NumberText
        {
            string format, text;
            int a, b, lang;

            public string Of(string format, int a, int b = 0, bool ltr = false)
            {
                if (text == null || a != this.a || b != this.b || format != this.format || lang != Loc.Version)
                {
                    string formatted = string.Format(Loc.Numbers, format, a, b);
                    (this.format, this.a, this.b, lang, text) = (format, a, b, Loc.Version, ltr ? Loc.Ltr(formatted) : formatted);
                }
                return text;
            }
        }

        // A localized template with one or two string arguments, rebuilt only when an argument or the language changes.
        struct FormatText
        {
            string key, a, b, text;
            int lang;

            public string Of(string key, string a, string b = null)
            {
                if (text == null || key != this.key || a != this.a || b != this.b || lang != Loc.Version)
                    (this.key, this.a, this.b, lang, text) = (key, a, b, Loc.Version, b == null ? Loc.F(key, a) : Loc.F(key, a, b));
                return text;
            }
        }

        static global::Avalonia.Media.Color ToAvalonia(Color c) => global::Avalonia.Media.Color.FromArgb(c.A, c.R, c.G, c.B);

        string NameOf(SimulationBody body) => body == Self ? Loc.T("common.you") : body.Entity.Name;

        // Any other of the body's team, null alone.
        SimulationBody Mate(SimulationBody body)
            => body == null ? null : HillMatch.AheadOf(body, Simulation.Bodies) ?? HillMatch.BehindOf(body, Simulation.Bodies);

        // A team's names, the own one first ("You, Bot 2 & Bot 3"); kept per lead while the team stays.
        readonly Dictionary<SimulationBody, (int Members, bool Own, string Name)> teamNames =
            new Dictionary<SimulationBody, (int, bool, string)>();
        readonly List<string> names = new List<string>();

        string TeamName(SimulationBody body)
        {
            IReadOnlyList<SimulationBody> bodies = Simulation.Bodies;
            SimulationBody lead = HillMatch.LeadOf(body, bodies);
            if (Mate(lead) == null)
                return NameOf(body);
            int members = 17;
            bool own = false;
            for (SimulationBody m = lead; m != null; m = HillMatch.BehindOf(m, bodies))
            {
                members = members * 31 + m.NetId;
                own |= m == Self;
            }
            if (teamNames.TryGetValue(body, out var known) && known.Members == members && known.Own == own)
                return known.Name;
            names.Clear();
            if (own)
                names.Add(NameOf(Self));
            for (SimulationBody m = lead; m != null; m = HillMatch.BehindOf(m, bodies))
                if (m != Self)
                    names.Add(NameOf(m));
            string name = Loc.JoinNames(names);
            teamNames[body] = (members, own, name);
            return name;
        }

        int IndexOf(SimulationBody body)
        {
            IReadOnlyList<SimulationBody> bodies = Simulation.Bodies;
            for (int i = 0; i < bodies.Count; i++)
                if (bodies[i] == body)
                    return i;
            return -1;
        }
    }

    /// <summary>How the zone looks from one body's point of view.</summary>
    public enum ZoneLook { Free, Own, Contested, Enemy, EnemyTaking }
}
