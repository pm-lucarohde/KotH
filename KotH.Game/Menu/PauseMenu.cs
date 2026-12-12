using System;
using System.Collections.Generic;
using KotH.Client.Audio;
using KotH.Client.Gamepad;
using KotH.Client.Hud;
using KotH.Client.Localization;
using KotH.Client.Net;
using KotH.Client.Player;
using KotH.Client.Steam;
using KotH.Shared.Hosting;
using KotH.Shared.Match;
using KotH.Shared.Net;
using KotH.Shared.Simulation;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Input;

namespace KotH.Client.Menu
{
    /// <summary>What Escape opens in a game (Luca): Resume, Settings, To desktop and Main menu on a board over a veil,
    /// in front of the load screen too; Invite friends in a Steam round, Map for the host in the lobby (opens by itself).
    /// The own figure lets go of every key (SimulationDriver.Paused). An accepted Steam invite goes to the main menu,
    /// which joins it. Leaving a running online round asks first, naming the XP it costs where XP counts.</summary>
    [DataContract("KotH.PauseMenu")]
    public sealed class PauseMenu : SyncScript, IHudElement
    {
        // The pop on opening, in seconds; the veil's darkness, blended in
        // linear light (0.6 leaves about two thirds of the brightness seen).
        const float PopSeconds = 0.16f;
        const float Veil = 0.6f;

        /// <summary>Main menu: GameRoot takes the game down.</summary>
        [DataMemberIgnore] public Action ToMainMenu { get; set; }

        /// <summary>Whether the tutorial's course runs: Main menu then reads Leave tutorial.</summary>
        [DataMemberIgnore] public Func<bool> InTutorial { get; set; }

        /// <summary>Whether Escape leaves straight to the main menu (the tutorial's zone taken, Luca).</summary>
        [DataMemberIgnore] public Func<bool> EscapeLeaves { get; set; }

        /// <summary>The driver it pauses the own input with; it stays shut while the main menu is open.</summary>
        [DataMemberIgnore] public SimulationDriver Driver { get; set; }

        /// <summary>The XP keeper: whether leaving costs XP, and the penalty.</summary>
        [DataMemberIgnore] public ProgressKeeper Progress { get; set; }

        /// <summary>The custom maps the host may choose besides the built-in ones.</summary>
        [DataMemberIgnore] public MapLibrary Library { get; set; }

        /// <summary>Whether it is open.</summary>
        [DataMemberIgnore] public bool Open { get; private set; }

        PauseMenuView view;
        HudRenderer hud;
        MenuOverlay board, page, confirm;
        MenuOverlay[] overlays;
        readonly OverlayPointer pointer = new OverlayPointer();
        readonly PadMenuNav nav = new PadMenuNav();
        Action<int> stepTab;
        bool padActive;
        bool resumeWanted, menuWanted, quitWanted, leaveWanted, confirming, toDesktop;
        float since;
        int appliedLang = -1;

        // The lobby session the map choice opened by itself for: once per landing.
        PeerSession landed;

        // Test aid for shots: KOTH_SHOT_PAUSE=open, settings, menu, players, maps, round or leave (Main menu once a round runs), once per process.
        static string pretend = Environment.GetEnvironmentVariable("KOTH_SHOT_PAUSE") is { Length: > 0 } p ? p : null;

        public override void Start()
        {
            MenuOverlay.Start<MenuApp>();
            hud = HudRenderer.Of(this);
            view = new PauseMenuView();
            view.ResumeRequested += () => resumeWanted = true;
            view.MenuRequested += () => menuWanted = true;
            view.QuitRequested += () => quitWanted = true;
            view.InviteOpened += ListFriends;
            view.MapsOpened += ListMaps;
            view.PlayersOpened += ListPlayers;
            view.RoundOpened += () => view.RoundView.Open(LaunchOptions.Current.Mode);
            view.RoundChanged += ChangeRound;
            view.Starting = () => LobbyHost?.Starting == true;
            view.RoundView.Count = () => LobbyHost?.Session.Simulation.Bodies is { } bodies
                                         ? (HillMatch.CountPeople(bodies), HillMatch.CountPlayers(bodies)) : (1, 1);
            view.Confirmed += leave =>
            {
                if (leave)
                    leaveWanted = true;
                else
                    confirming = false;
            };
            (Avalonia.Controls.Control Board, Avalonia.Controls.Control Page, Avalonia.Controls.Control Confirm) parts = view.TakeParts();
            // In the middle of a screen 1080 high.
            board = new MenuOverlay(parts.Board, MenuOverlay.Corner.TopCenter, 0f, (1080f - 730f) / 2f) { Visible = false };
            page = new MenuOverlay(parts.Page, MenuOverlay.Corner.TopCenter, 0f, (1080f - 770f) / 2f) { Visible = false };
            confirm = new MenuOverlay(parts.Confirm, MenuOverlay.Corner.TopCenter, 0f, (1080f - 330f) / 2f) { Visible = false };
            overlays = new[] { board, page, confirm };
            stepTab = view.StepTab;
            hud.AddFront(this);
            hud.AddFront(board);
            hud.AddFront(page);
            hud.AddFront(confirm);
            appliedLang = Loc.Version;
            Loc.Changed += OnLanguageChanged;
        }

        public override void Cancel()
        {
            Loc.Changed -= OnLanguageChanged;
        }

        void OnLanguageChanged()
        {
            if (view == null)
                return;
            appliedLang = Loc.Version;
            view.ApplyLanguage();
            if (!Open)
                return;
            if (view.MapsShown)
                ListMaps();
            else if (view.PlayersShown)
                ListPlayers();
            else if (view.InviteShown)
                ListFriends();
        }

        public override void Update()
        {
            if (view == null || Driver == null)
                return;
            // A running online round holds the window open; closing it asks first.
            WindowCloseGuard.Blocking = !Driver.InMenu && RoundRunning();
            if (WindowCloseGuard.TakeRequest())
            {
                if (!WindowCloseGuard.Blocking)
                    ((GameBase)Game).Exit();
                else
                {
                    if (!Open)
                        Show(true);
                    Ask(desktop: true);
                }
            }
            if (Driver.InMenu)
            {
                if (Open)
                    Show(false);
                return;
            }
            // An accepted invite, a refused password or a host key not the invite's: back to the main menu.
            bool refused = Services.GetService<NetClient>() is { } net && (net.Session.Rejected == RejectReason.Password || net.KeyRefused != null);
            if (SteamClient.HasInvite && Pregame() || refused)
            {
                if (Open)
                    Show(false);
                ToMainMenu?.Invoke();
                return;
            }
            // The lobby ends (restart to the round's map): the map choice goes with it.
            if (Open && (view.MapsShown || view.RoundShown) && LobbyHost == null)
                Show(false);
            if (LobbyHost is { } host && host.Session != landed && Services.GetService<LoadScreen>() is not { Covers: true })
            {
                landed = host.Session;
                if (!Open)
                    Show(true);
                view.OpenMaps();
            }
            bool settings = Open && view.PageOpen && view.SettingsView.Capture(Input);
            if (settings)
            {
            }
            // The pad: Start opens and closes like Escape, B steps back once the menu is open.
            else if (!Hud.ChatBox.Busy && (KeyPresses.Pressed(Input, Keys.Escape) || Pad.Pressed(PadButton.Start)
                                           || (Open || confirming) && Pad.Pressed(PadButton.B)))
            {
                if (confirming)
                    confirming = false;
                else if (!Open && Hud.XpCard.Showing)
                    Hud.XpCard.CloseAsked = true;
                else if (!Open && EscapeLeaves?.Invoke() == true)
                    ToMainMenu?.Invoke();
                else if (!Open)
                    Show(true);
                else if (view.PageOpen)
                    view.PageOpen = false;
                else
                    Show(false);
            }
            Pretend();
            if (!Open)
                return;

            Vector2 screen = Rendering.ResolutionScaler.ScreenSize(GraphicsDevice.Presenter.BackBuffer);
            foreach (MenuOverlay overlay in overlays)
                overlay.Place(screen);
            if (Pad.Active)
            {
                if (!padActive)
                {
                    pointer.Reset();
                    Game.IsMouseVisible = false;
                    padActive = true;
                }
                Avalonia.Controls.Control scope = confirming ? confirm.Content : view.PageOpen ? page.Content : board.Content;
                nav.Update(scope, (float)Game.UpdateTime.Elapsed.TotalSeconds, !settings && !view.SettingsView.Listening,
                           view.PageOpen ? stepTab : null);
            }
            else
            {
                if (padActive)
                {
                    nav.Clear();
                    Game.IsMouseVisible = true;
                    padActive = false;
                }
                pointer.Update(Input, screen, overlays);
            }
            MenuOverlay.Tick(Game.UpdateTime.FrameCount);
            if (confirming)
                view.Ask(Penalty);
            if (view.PlayersShown && Game.UpdateTime.Total.TotalSeconds - listedAt > 0.5)
                ListPlayers(onlyIfChanged: true);
            view.FollowRound();
            board.Visible = !view.PageOpen && !confirming;
            page.Visible = view.PageOpen && !confirming;
            confirm.Visible = confirming;
            Pop((float)Game.UpdateTime.Elapsed.TotalSeconds);
            foreach (MenuOverlay overlay in overlays)
                overlay.Upload(Game.GraphicsContext.CommandList);

            // Out of Avalonia's dispatcher: the main menu removes the game.
            if (resumeWanted)
                Show(false);
            if ((menuWanted || quitWanted) && RoundRunning())
            {
                Ask(desktop: quitWanted);
                menuWanted = quitWanted = false;
            }
            if (leaveWanted)
            {
                if (Penalty)
                    Progress.Forfeit();
                (menuWanted, quitWanted) = (!toDesktop, toDesktop);
            }
            if (menuWanted)
            {
                Show(false);
                ToMainMenu?.Invoke();
            }
            if (quitWanted)
                ((GameBase)Game).Exit();
            quitWanted = leaveWanted = false;
        }

        // "Leave the round?" before the main menu or the desktop.
        void Ask(bool desktop)
        {
            confirming = true;
            toDesktop = desktop;
            view.Ask(Penalty);
        }

        // Leaving now costs XP: a running online round that counts for the own XP.
        bool Penalty => RoundRunning() && Progress is { AtStake: true };

        void Show(bool open)
        {
            Open = open;
            Driver.Paused = open;
            padActive = false;   // Paused showed the system's pointer or grabbed it
            resumeWanted = menuWanted = leaveWanted = confirming = false;
            view.PageOpen = false;
            if (open)
            {
                if (appliedLang != Loc.Version)
                {
                    appliedLang = Loc.Version;
                    view.ApplyLanguage();
                }
                Offer();
            }
            since = 0f;
            if (!open)
            {
                pointer.Reset();
                nav.Clear();
                board.Visible = page.Visible = confirm.Visible = false;
            }
        }

        void Offer()
        {
            view.Offer(invite: Lobby != null || InviteCode != null, players: Talk != null, maps: LobbyHost != null);
            view.Tutorial(InTutorial?.Invoke() == true);
        }

        // The Steam round's chat and voice, for the Players page.
        Comms Talk => Lobby != null ? Services.GetService<NetClient>()?.Comms : null;

        // Teams: whether the player with this NetId is in the own body's team.
        bool IsTeammate(int netId)
        {
            NetClient net = Services.GetService<NetClient>();
            return netId != 0 && net?.Session?.BodyOf(net.Session.LocalNetId) is { } self
                   && net.Session.BodyOf(netId) is { } other && other != self && HillMatch.SameTeam(self, other);
        }

        // Everyone else in the lobby, muted or not; the list keeps up with who speaks.
        string playersSig;

        void ListPlayers() => ListPlayers(false);

        void ListPlayers(bool onlyIfChanged)
        {
            listedAt = Game.UpdateTime.Total.TotalSeconds;
            var rows = new List<RowList.Row>();
            var sig = new System.Text.StringBuilder();
            if (Talk is { } talk)
                foreach (ulong member in talk.Others())
                {
                    bool muted = talk.IsMuted(member);
                    int netId = talk.NetIdOf(member);
                    string name = talk.NameOf(member);
                    string detail = muted ? Loc.T("pause.player.muted") : VoiceChat.IsSpeaking(netId) ? Loc.T("pause.player.speaking") : "";
                    if (IsTeammate(netId))
                        detail = detail.Length > 0 ? Loc.F("pause.player.team_detail", detail) : Loc.T("pause.player.team");
                    string action = Loc.T(muted ? "pause.player.unmute" : "pause.player.mute");
                    sig.Append(member).Append('|').Append(name).Append('|').Append(detail).Append('|').Append(action).Append('\n');
                    rows.Add(new RowList.Row(name, detail, action, () =>
                    {
                        talk.SetMuted(member, !muted);
                        ListPlayers();
                    }));
                }
            string nowSig = sig.ToString();
            if (onlyIfChanged && nowSig == playersSig)
                return;
            playersSig = nowSig;
            view.ShowList(rows, Loc.T("pause.player.empty"), Loc.T("pause.player.hint"));
        }

        double listedAt;

        // An online round on its map (stage Round, its win pause included): no leaving until the lobby.
        bool RoundRunning() => Services.GetService<NetClient>() is { Stage: MatchStage.Round };

        // Waiting for players or counting down, or still connecting: an invite may end it.
        bool Pregame()
        {
            if (Services.GetService<NetClient>() is { Session.Joined: false })
                return true;
            return Services.GetService<SimulationSystem>()?.Match?.State.Phase is MatchPhase.Waiting or MatchPhase.Countdown;
        }

        // The client while it hosts a lobby with its own peer in it: the host chooses the round's map.
        NetClient LobbyHost => Services.GetService<NetClient>() is { Host: not null, Restarting: false, Stage: MatchStage.Lobby } c
                               && c.Session.Joined ? c : null;

        void ListMaps()
        {
            if (LobbyHost is not { } client)
                return;
            var rows = new List<RowList.Row>();
            string chosen = client.NextMap ?? Maps.Default;
            var maps = new List<(string Id, string Title, string Kind)>();
            foreach (string map in Maps.All)
                maps.Add((map, Loc.MapTitle(map), ""));
            // Custom maps: guests without one download it from the workshop (a local one only they lack).
            if (Library != null)
                foreach (KotH.MapFormat.MapPackage p in Library.All())
                    maps.Add((p.Id, p.Manifest.Title, Loc.T(p.WorkshopItem != 0 || p.Manifest.WorkshopId != 0 ? "pause.map.workshop" : "pause.map.local")));
            foreach ((string id, string title, string kind) in maps)
            {
                string pick = id;
                // Locked maps open at their unlock level (the host's own level; --map <id> stays open).
                int need = Levels.MapLevel(id);
                if (need > 0 && id != chosen && PlayerProgress.Level < need)
                {
                    rows.Add(new RowList.Row(title, Loc.F("common.level_n", Loc.Number(need)), Loc.T("pause.map.locked"), null, BlurName: id == Maps.Test));
                    continue;
                }
                // Choosing closes the menu, as Resume does (out of Avalonia's dispatcher).
                rows.Add(new RowList.Row(title, id == chosen ? Loc.T("pause.map.chosen") : kind, Loc.T("pause.map.choose"), () =>
                {
                    client.Host.NextMap = pick;
                    ListMaps();
                    resumeWanted = true;
                }));
            }
            view.ShowList(rows, "", "");
        }

        // Round: the host's remembered choices become the lobby's (mode, bots, start) and the next round's values;
        // pressing Start round again during the countdown cancels it.
        void ChangeRound(bool start)
        {
            if (LobbyHost is not { } client)
                return;
            LaunchOptions options = LaunchOptions.Current;
            if (start && client.Starting)
            {
                // If a full lobby with Auto start is counting down, turn Auto start off so the cancel holds.
                if (Settings.ClientSettings.Applied.HostAutoStart
                    && HillMatch.CountPlayers(client.Session.Simulation.Bodies) >= options.StartAt)
                {
                    Settings.PlayerSettings updated = Settings.ClientSettings.Applied.Clone();
                    updated.HostAutoStart = false;
                    Settings.ClientSettings.RememberRound(updated);
                    GameRoot.TakeHostRound(options, Settings.ClientSettings.Applied);
                    view.RoundView.Open(options.Mode);
                }
                client.ApplyLobby(start: false, cancel: true);
                return;
            }
            options.Mode = Settings.ClientSettings.Applied.HostMode;
            GameRoot.TakeHostRound(options, Settings.ClientSettings.Applied);
            client.ApplyLobby(start);
            // Start closes the menu, as Resume does (out of Avalonia's dispatcher).
            if (start)
                resumeWanted = true;
        }

        // The lobby of the round, if it runs over Steam.
        SteamLobby Lobby => Services.GetService<NetClient>()?.Lobby is { Id: not 0 } lobby && SteamClient.Ready ? lobby : null;

        // A direct-IP host's invite code, for Invite friends without Steam.
        string InviteCode => Lobby == null ? Services.GetService<NetClient>()?.Invite : null;

        void ListFriends()
        {
            var rows = new List<RowList.Row>();
            if (InviteCode is { } code)
            {
                rows.Add(new RowList.Row(code, "", Loc.T("pause.invite.copy"), () =>
                {
                    MenuTextBox.Copy(code);
                    view.Say(Loc.T("pause.invite.copied"));
                }));
                view.ShowList(rows, "", Loc.T("pause.invite.code_hint"));
                return;
            }
            string inviteLabel = Loc.T("party.invite");
            foreach ((ulong id, string name) in SteamClient.OnlineFriends())
            {
                string friend = name;
                rows.Add(new RowList.Row(name, "", inviteLabel, () =>
                    view.Say(Lobby?.Invite(id) == true ? Loc.F("pause.invite.sent", friend) : Loc.F("pause.invite.failed", friend))));
            }
            view.ShowList(rows, Loc.T("party.no_friends"), rows.Count == 0 ? "" : Loc.T("pause.invite.chat_hint"));
        }

        /// <summary>The board grows in from a little smaller and fades in, as finished pictures.</summary>
        void Pop(float seconds)
        {
            since += seconds;
            float t = Math.Min(1f, since / PopSeconds);
            foreach (MenuOverlay overlay in overlays)
            {
                overlay.Zoom = 0.94f + 0.06f * MainMenu.BackOut(t);
                overlay.Alpha = t;
            }
        }

        void Pretend()
        {
            if (pretend == null || Services.GetService<LoadScreen>() is { Covers: true } || pretend == "leave" && !RoundRunning())
                return;
            string what = pretend;
            pretend = null;
            if (!Open)
                Show(true);
            if (what == "settings")
            {
                view.Pretend(1);
                view.SettingsView.Choose(Environment.GetEnvironmentVariable("KOTH_SHOT_SETTINGS") ?? "sound");
            }
            else if (what is "menu" or "leave")
                view.Pretend(2);
            else if (what == "players")
                view.Pretend(4);
            else if (what == "maps")
                view.Pretend(5);
            else if (what == "round")
            {
                view.Pretend(6);
                if (int.TryParse(Environment.GetEnvironmentVariable("KOTH_SHOT_BOTS"), out int bots))
                {
                    view.RoundView.PretendBots(bots);   // KOTH_SHOT_BOTS=n: the bots switched on (Luca's stall)
                    ChangeRound(start: false);
                }
                // KOTH_SHOT_ROUND=free: that mode chosen, then Start round (use KOTH_SETTINGS: it is remembered).
                if (HillMatch.ParseMode(Environment.GetEnvironmentVariable("KOTH_SHOT_ROUND")) is { } mode)
                {
                    view.RoundView.Pretend(mode);
                    ChangeRound(start: true);
                }
            }
        }

        /// <summary>The veil under the board.</summary>
        public void Draw(SpriteBatch batch, Vector2 screen)
        {
            if (Open)
                batch.Draw(hud.White, new RectangleF(0f, 0f, screen.X, screen.Y), Color.Black * (Veil * Math.Min(1f, since / PopSeconds)));
        }
    }
}
