using System;
using System.Collections.Generic;
using System.IO;
using KotH.Client.Audio;
using KotH.Client.CustomMaps;
using KotH.Client.Hud;
using KotH.Client.Localization;
using KotH.Client.Match;
using KotH.Client.Menu;
using KotH.Client.Net;
using KotH.Client.Player;
using KotH.Client.Rendering;
using KotH.Client.Settings;
using KotH.Client.Steam;
using KotH.Client.Tutorial;
using KotH.MapFormat;
using KotH.Shared.Bots;
using KotH.Shared.Combat;
using KotH.Shared.Hosting;
using KotH.Shared.Match;
using KotH.Shared.Net;
using KotH.Shared.Physics;
using KotH.Shared.Player;
using KotH.Shared.Simulation;
using Stride.Animations;
using Stride.BepuPhysics;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Lights;

namespace KotH.Client
{
    /// <summary>Builds the playable world: the map (--map, see Maps) with collision and visuals,
    /// the player and the bots (--bots, 3 by default). With --host or --join the players arrive
    /// through the network session, the host's bots among them (BotDirector); a joiner builds the
    /// host's map once welcomed. The scene itself only carries what every map shares.</summary>
    [DataContract("KotH.GameRoot")]
    public sealed class GameRoot : StartupScript, INetWorld
    {
        [Display("Body model", "Visuals")] public Model BodyModel;

        /// <userdoc>The champignon (from level 50): the same rig and clips as the body model, its own cap.</userdoc>
        [Display("Champignon model", "Visuals")] public Model ChampignonModel;
        [Display("Damage label font", "Visuals")] public SpriteFont LabelFont;

        /// <userdoc>Breathing and slight swaying while a figure stands still.</userdoc>
        [Display("Idle", "Animation")] public AnimationClip IdleAnimation;

        /// <userdoc>Base pose in the air and when sliding down a steep slope.</userdoc>
        [Display("Rest", "Animation")] public AnimationClip RestAnimation;

        [Display("Walk forward", "Animation")] public AnimationClip WalkForward;
        [Display("Walk back", "Animation")] public AnimationClip WalkBack;
        [Display("Walk left", "Animation")] public AnimationClip WalkLeft;
        [Display("Walk right", "Animation")] public AnimationClip WalkRight;
        [Display("Run forward", "Animation")] public AnimationClip RunForward;
        [Display("Run back", "Animation")] public AnimationClip RunBack;
        [Display("Run left", "Animation")] public AnimationClip RunLeft;
        [Display("Run right", "Animation")] public AnimationClip RunRight;

        /// <userdoc>Crouch with breathing, crouched standing and in the air.</userdoc>
        [Display("Crouch", "Animation")] public AnimationClip CrouchAnimation;

        /// <userdoc>Crouched sneaking steps, one clip for all directions.</userdoc>
        [Display("Crouch walk", "Animation")] public AnimationClip CrouchWalk;

        /// <userdoc>Slide out of the sprint: one leg stretched flat forward.</userdoc>
        [Display("Slide", "Animation")] public AnimationClip SlideAnimation;

        /// <userdoc>Falling pose: arms out to the side and forward, slight balancing.</userdoc>
        [Display("Fall", "Animation")] public AnimationClip FallAnimation;

        /// <userdoc>Lowest point of the landing squash; the game blends it in briefly.</userdoc>
        [Display("Land", "Animation")] public AnimationClip LandAnimation;

        /// <userdoc>Pose rising after take-off (after Sanji): one leg stretched, the other knee up.</userdoc>
        [Display("Jump", "Animation")] public AnimationClip JumpAnimation;

        /// <userdoc>Kick into the air on the double jump (Sanji's Sky Walk); the game blends it in briefly.</userdoc>
        [Display("Double jump", "Animation")] public AnimationClip SkyWalkAnimation;

        /// <userdoc>The dash's wind-up: fists thrown up before the cap; the game blends it in as the fall starts.</userdoc>
        [Display("Dash raise", "Animation")] public AnimationClip SlamRaiseAnimation;

        /// <userdoc>The dash's blow: fists driven down, trunk hunched; reached on landing, then let go.</userdoc>
        [Display("Dash smash", "Animation")] public AnimationClip SlamSmashAnimation;

        /// <userdoc>Climbing a ladder: hands reach up in turn, knees come up; the game runs it by the height climbed.</userdoc>
        [Display("Climb", "Animation")] public AnimationClip ClimbAnimation;

        /// <userdoc>Only the mushroom figure's arms; in first person they hang in front of the camera.</userdoc>
        [Display("First person arms", "Visuals")] public Model ArmsModel;

        /// <userdoc>First person arms standing and in the air: calm breathing.</userdoc>
        [Display("Arms idle", "First person arms")] public AnimationClip ArmsIdle;

        /// <userdoc>First person arms walking, in step.</userdoc>
        [Display("Arms walk", "First person arms")] public AnimationClip ArmsWalk;

        /// <userdoc>First person arms running, in step.</userdoc>
        [Display("Arms run", "First person arms")] public AnimationClip ArmsRun;

        /// <userdoc>First person arms in the dash: fists thrown up into the view.</userdoc>
        [Display("Arms dash raise", "First person arms")] public AnimationClip ArmsSlamRaise;

        /// <userdoc>First person arms in the dash: fists driven down out of the view.</userdoc>
        [Display("Arms dash smash", "First person arms")] public AnimationClip ArmsSlamSmash;

        /// <userdoc>First person arms on a ladder: the gloves reach up into the view in turn.</userdoc>
        [Display("Arms climb", "First person arms")] public AnimationClip ArmsClimb;

        /// <userdoc>What each figure holds in its right hand (the bamboo cane), also on the first person arms. Modelled in the figure's rest pose; a bone "Leaf" sways like the figure's leaves.</userdoc>
        [Display("Held object", "Visuals")] public Model HeldModel;

        /// <userdoc>Bone of the figure the held object follows: Grip.R is the centre of the right fist; in first person the arm clip turns it so the cane points up and right.</userdoc>
        [Display("Held object bone", "Visuals")] public string HeldBone = "Grip.R";

        /// <userdoc>The mushroom blaster, held instead of the cane on key 2; modelled in the rest pose like the cane (.work/rig/blaster.py), bones Breech and Muzzle give its barrel.</userdoc>
        [Display("Blaster", "Visuals")] public Model BlasterModel;

        /// <userdoc>One link of the team chain between neighbours (Tools/figure/ChainLink.cs); ChainView strings 44 per 5 m.</userdoc>
        [Display("Chain link", "Visuals")] public Model ChainModel;

        /// <userdoc>The figure in the main menu: its centre in the menu camera's frame (x right, y up, -z ahead), in metres.</userdoc>
        [Display("Figure place", "Main menu")] public Vector3 MenuFigureAt = new Vector3(0.46f, -0.82f, -2.0f);

        /// <userdoc>How far the menu figure turns away from facing the camera, degrees (positive: towards the buttons).</userdoc>
        [Display("Figure turn", "Main menu")] public float MenuFigureTurn = 15f;

        /// <userdoc>Where the menu figure stands while the Customize page is open, right of it, in the camera's frame.</userdoc>
        [Display("Figure place customizing", "Main menu")] public Vector3 MenuFigureCustomizeAt = new Vector3(0.95f, -0.82f, -2.0f);

        /// <userdoc>The menu figure's own light, a point light only it is close enough to: place in the figure's frame (x right, -z its front), in metres.</userdoc>
        [Display("Light place", "Main menu")] public Vector3 MenuLightAt = new Vector3(-0.8f, 1.2f, -1.6f);

        /// <userdoc>Strength of the menu figure's light.</userdoc>
        [Display("Light strength", "Main menu")] public float MenuLightIntensity = 6f;

        /// <summary>Render group of the own figure, see PlayerCamera.</summary>
        const RenderGroup OwnFigureGroup = RenderGroup.Group1;

        /// <summary>Render group of the main menu's figure, its own pass in SceneThrottle.</summary>
        const RenderGroup MenuFigureGroup = RenderGroup.Group7;

        /// <summary>Render group of the first-person arms, see PlayerCamera.</summary>
        const RenderGroup ArmsGroup = RenderGroup.Group2;

        // The eye of the arms model over its origin (.work/rig/fp_arms.py): the
        // arms hang this far under the camera.
        const float ArmsEye = 0.78f;

        public override void Start()
        {
            StartLog.Mark("game root starts");
            Loc.EnsureInitialized();
            // Test aid: KOTH_SHOT_TO_MENU=S leaves the round for the main menu S seconds after the start.
            if (float.TryParse(Environment.GetEnvironmentVariable("KOTH_SHOT_TO_MENU"), System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out float toMenu))
                Script.AddTask(async () =>
                {
                    while (Game.UpdateTime.Total.TotalSeconds < toMenu)
                        await Script.NextFrame();
                    ReturnToMenu();
                });
            Stride.Rendering.Voxels.VoxelStorageSparse.Report = StartLog.Mark;
            ClientSettings.Changed += ApplyTextures;
            FigureShadowMasks.Install(SceneSystem);
            OpaqueDepthRead.Install(SceneSystem);
            BepuSimulation physics = PhysicsWorld();
            var queries = new WorldQueries(physics);
            var system = new SimulationSystem(queries);
            system.Activate();

            // Before any body joins: their processor looks the system up.
            Services.AddService(system);

            builder = new WorldBuilder(Entity.Scene, Content, queries);
            if (SteamClient.Ready)
                builder.Library.Installed = SteamUgc.Installed;
            simulation = system;
            visuals = Entity.Get<PlayerVisualSystem>();

            LaunchOptions options = LaunchOptions.Current;
            CoverWhileLoading();
            var pause = new PauseMenu { Driver = Entity.Get<SimulationDriver>(), ToMainMenu = ReturnToMenu, Library = builder.Library, Progress = Keeper(),
                                        InTutorial = () => simulation.Course != null,
                                        EscapeLeaves = () => simulation.Course?.Finished == true };
            Entity.Scene.Entities.Add(new Entity("PauseMenu") { pause });
            Entity.Scene.Entities.Add(new Entity("Chat") { new ChatBox { Driver = pause.Driver, Pause = pause } });
            foreach (Entity e in Entity.Scene.Entities)
                if (e.Get<HillBoard>() is { } hud)
                    hud.Blocked = () => pause.Open || pause.Driver?.InMenu != false || ChatBox.Busy;
            Entity.Scene.Entities.Add(new Entity("Voice") { new VoiceChat { Driver = pause.Driver } });
            Entity.Scene.Entities.Add(new Entity("Chains")
            {
                new ChainView { Simulation = system, Builder = builder, Link = ChainModel, VisualOf = b => shown.TryGetValue(b, out var v) ? v.Visual : null },
            });
            if (options.MapFile != null)
            {
                try
                {
                    options.Map = builder.Library.AddFolder(options.MapFile).Id;
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is FormatException || e is UnauthorizedAccessException)
                {
                    Log.Error($"Map package {options.MapFile}: {e.Message}");
                }
            }
            if (!options.Joining)
            {
                // The main menu and a host's lobby are on Mount Destiny (Luca); --map is the round's map.
                string map = options.ShowsMenu || options.Host ? Maps.Default : options.Tutorial ? Maps.Tutorial : options.Map;
                if (!builder.HasMap(map))
                {
                    Log.Error($"Unknown map {map}, loading {Maps.Default}");
                    map = Maps.Default;
                }
                LoadMap(map);
            }
            if (options.ShowsMenu)
            {
                ShowMenu();
                return;
            }
            if (options.Host)
            {
                // The game opens once the host has loaded, unless it went back to the menu first;
                // only the first map's Loaded, a round's map change fires it again.
                Action open = null;
                open = () =>
                {
                    cover.Loaded -= open;
                    if (games == 0)
                        StartNetworked(options);
                };
                cover.Loaded += open;
                return;
            }
            if (options.Networked)
            {
                // A guest asks for the map, loads it and only then joins.
                StartNetworked(options);
                NetClient guest = net;
                Action join = null;
                join = () =>
                {
                    cover.Loaded -= join;
                    if (net == guest)
                        guest.Session.Join(guest.Now);
                };
                cover.Loaded += join;
                cover.Hold = () => !guest.Joined;
                return;
            }

            // Spawn after the map's lightmap bake finishes, like a hosted round, so figures never block it.
            Action start = null;
            start = () =>
            {
                cover.Loaded -= start;
                if (games == 0 && options.Tutorial)
                    PlayCourse();
                else if (games == 0)
                    StartAlone(options.Bots);
            };
            cover.Loaded += start;
        }

        /// <summary>A round alone on the loaded map (--offline): the player
        /// and the bots on the player slots.</summary>
        void StartAlone(int botsWanted)
        {
            LaunchOptions options = LaunchOptions.Current;
            var reader = new PlayerInputReader { NetId = NetWorld.FirstPlayerId };
            Entity player = Spawn(builder, WorldBuilder.PlayerBodyUrl, "PlayerSpawn", Loc.T("common.player"), reader, new DamagePercent());

            // The bots on the player slots, numbered on from the player like
            // joiners, so they think exactly as they would on a host.
            // Teams (Luca): bots fill the last team, so nobody plays short.
            int size = HillMatch.Size(options.Mode), short_ = (size - (1 + botsWanted) % size) % size;
            // 1, 2, 3, Free needs five: bots make up the rest.
            if (options.Mode == MatchMode.Free)
                botsWanted = Math.Max(botsWanted, HillMatch.FreeMinPlayers - 1);
            int botCount = Math.Min(botsWanted + short_, HillMatch.MaxPlayers(options.Mode) - 1);
            var states = new LocalFinalStates(simulation);
            BotDirector director = botCount > 0 ? BotDirector.Create(builder, simulation, states, options.BotSeed) : null;
            WorkAhead(director);
            string[] shotNames = Environment.GetEnvironmentVariable("KOTH_SHOT_BOT_NAMES")?.Split('|');
            var bots = new List<Entity>();
            for (int i = 0; i < botCount; i++)
            {
                var bot = new BotBody(director, states, NetWorld.FirstPlayerId + 1 + i);
                Entity marker = NetWorld.SlotMarker(builder, NetWorld.BotSlots[i]);
                Entity e = builder.SpawnBody(WorldBuilder.PlayerBodyUrl, marker.Transform.Position, marker.Transform.Rotation,
                                             bot, new DamagePercent());
                string overrideName = shotNames != null && i < shotNames.Length && shotNames[i].Length > 0 ? HostSession.CleanName(shotNames[i]) : "";
                e.Name = overrideName.Length > 0 ? overrideName : Loc.F("common.bot_n", i + 1);
                bots.Add(e);
            }

            // The own figure has a render group of its own: the eyes sit in
            // its cap, so the camera skips it unless it stands back far
            // enough. Shadow views keep their own mask, the shadow stays.
            shown[reader] = (AddVisual(player, LaunchOptions.Current.Look, OwnFigureGroup), null);
            foreach (Entity bot in bots)
                shown[bot.Get<BotBody>()] = (AddVisual(bot, OthersLook(FigureLook.Default)), AddLabel(bot, bot.Name));
            BindLocal(player, reader);
        }

        /// <summary>The main menu over the flight round the map, with its music; no body
        /// yet and nothing ticks. Both start behind the load screen, which stays until
        /// the menu's first frames and the flight's first views are done (no stutter in
        /// sight). Host server opens a lobby on Mount Destiny.</summary>
        void ShowMenu()
        {
            var script = new MainMenu
            {
                StartHost = HostFromMenu, StartJoin = JoinFromMenu, StartInvite = JoinByInvite, StartTutorial = PlayTutorial,
                Note = menuNote,
                PlayerName = LaunchOptions.Current.Name, Cover = cover, Look = LaunchOptions.Current.SavedLook,
                LookChanged = LookChanged,
                CustomizeShown = open => visuals.MoveShowcase(menuFigure, open ? MenuFigureCustomizeAt : MenuFigureAt),
            };
            menuNote = null;
            menu = new Entity("Menu") { script };
            Entity.Scene.Entities.Add(menu);
            cover.Hold = () => !script.Ready;
            SetMenuOpen(true);
        }

        /// <summary>The tutorial from the menu (the first start's question or Settings): the menu goes, its flight
        /// and figure stay for the cutscene (the figure dressed as Json), then the course.</summary>
        void PlayTutorial()
        {
            if (menu == null || cutscene != null)
                return;
            Entity.Scene.Entities.Remove(menu);
            menu = null;
            MenuCamera flight = null;
            foreach (Entity e in Entity.Scene.Entities)
                flight ??= e.Get<MenuCamera>();
            if (menuFigure?.Get<ModelComponent>() is { } model && model.Model != BodyModel)
            {
                model.Materials.Clear();
                model.Model = BodyModel;
            }
            FigureColors.Apply(menuFigure?.Get<ModelComponent>(), FigureLook.Default);
            var script = new TutorialCutscene { Flight = flight, Figure = menuFigure, Visuals = visuals };
            script.Finished = () => Script.AddTask(async () =>
            {
                // Not inside the cutscene's own update: it goes now.
                await Script.NextFrame();
                EndCutscene();
                StartTutorialCourse();
            });
            cutscene = new Entity("TutorialCutscene") { script };
            Entity.Scene.Entities.Add(cutscene);
            Log.Info("Tutorial: cutscene");
        }

        void EndCutscene()
        {
            if (cutscene == null)
                return;
            Entity.Scene.Entities.Remove(cutscene);
            cutscene = null;
        }

        /// <summary>The tutorial's course after the cutscene: the menu's flight and figure go, the course's map
        /// loads behind the load screen, then the player and the dummies come (as for --tutorial).</summary>
        void StartTutorialCourse()
        {
            inCourse = true;
            SetMenuOpen(false);
            games++;
            WhenCovered(() =>
            {
                UnloadMap();
                LoadMap(Maps.Tutorial);
                AfterLoad(PlayCourse);
            });
        }

        // Once the map's light is baked, like a round alone; cancels if games changed while loading.
        void AfterLoad(Action work)
        {
            int expected = games;
            Action start = null;
            start = () =>
            {
                cover.Loaded -= start;
                if (games == expected)
                    work();
            };
            cover.Loaded += start;
        }

        /// <summary>The course alone: its rules in the simulation, the player at the start, the dummies, and
        /// what shows the course (gates, targets, the instructions, the timer).</summary>
        void PlayCourse()
        {
            inCourse = true;
            HushInTutorial();
            var course = new TutorialCourse(builder);
            simulation.Course = course;
            var reader = new PlayerInputReader { NetId = NetWorld.FirstPlayerId };
            // Shots: KOTH_SHOT_TUTORIAL=station:N starts at station N's checkpoint, finish on the ledge before the zone.
            string shot = Environment.GetEnvironmentVariable("KOTH_SHOT_TUTORIAL");
            string from = shot?.StartsWith("station:", StringComparison.Ordinal) == true ? "Checkpoint" + shot.Substring(8) : "PlayerSpawn";
            Entity marker = builder.Find(from) ?? builder.Find("PlayerSpawn");
            Vector3 at = shot == "finish" && builder.Zone is { } end ? end.Entity.Transform.Position + new Vector3(0f, 1.8f, 4.5f)
                                                                              : marker.Transform.Position;
            Entity player = builder.SpawnBody(WorldBuilder.PlayerBodyUrl, at, marker.Transform.Rotation, reader, new DamagePercent());
            player.Name = Loc.T("common.player");
            course.SpawnDummies();
            if (shot == "finish")
                course.DashedForShot();
            FigureLook dummyLook = FigureLook.Default;
            dummyLook.Become(FigureLook.Champignon);
            foreach (SimulationBody body in simulation.Bodies)
                if (body is KotH.Shared.Dummy.TrainingDummy)
                    shown[body] = (AddVisual(body.Entity, dummyLook), AddLabel(body.Entity, Loc.T("tutorial.dummy")));
            shown[reader] = (AddVisual(player, LaunchOptions.Current.Look, OwnFigureGroup), null);
            BindLocal(player, reader);
            courseView = new Entity("TutorialCourse") { new TutorialCourseView { Course = course, Body = reader, ToMenu = ReturnToMenu } };
            // The parkour's zone drawn as a round's: free, contested by a dummy, or the player's while taking it.
            HillBoard board = null;
            foreach (Entity e in Entity.Scene.Entities)
                board ??= e.Get<HillBoard>();
            foreach (Entity e in Entity.Scene.Entities)
                if (e.Get<ZoneVisual>() is { } zone)
                {
                    zone.Zone = builder.Zone;
                    zone.Board = board;
                    zone.LookOf = () => course.ZoneContested || course.InZone && course.ZoneLocked ? ZoneLook.Contested : course.InZone && course.Running ? ZoneLook.Own : ZoneLook.Free;
                }
            Entity.Scene.Entities.Add(courseView);
            Log.Info("Tutorial: course");
        }

        void EndCourse()
        {
            inCourse = false;
            simulation.Course = null;
            if (courseView != null)
                Entity.Scene.Entities.Remove(courseView);
            courseView = null;
        }

        /// <summary>Host server: as if started with --host, the lobby on Mount Destiny (behind the menu
        /// already), through a listed Steam lobby with the page's flags when Steam is there (direct IP
        /// otherwise); a private round takes only who knows the password.</summary>
        void HostFromMenu(LobbyFlags flags, string password)
        {
            if (!LeaveMenu())
                return;
            LaunchOptions options = LaunchOptions.Current;
            options.Host = true;
            options.Steam = SteamClient.Ready;
            options.Password = password;
            options.Mode = flags.Mode;
            ClientSettings.Applied.HostBots = false;   // a new server starts without bots (Luca)
            TakeHostRound(options, ClientSettings.Applied);
            StartNetworked(options, options.Steam ? SteamLobby.Open(builder.Map, flags) : null);
        }

        /// <summary>A round from the lobby list or an invite, its lobby entered. On another map the
        /// loaded one goes; the host names its map, which loads, and the guest joins once it is baked.</summary>
        void JoinFromMenu(SteamLobby lobby, string password)
        {
            if (!LeaveMenu())
            {
                lobby.Dispose();
                return;
            }
            LaunchOptions options = LaunchOptions.Current;
            options.Host = false;
            options.Steam = true;
            options.Password = password;
            if (lobby.Map != builder.Map)
                WhenCovered(UnloadMap);
            StartNetworked(options, lobby);
            NetClient guest = net;
            guest.JoinWhenReady(() => cover.IsLoaded);
            cover.Hold = () => !guest.Joined;
        }

        /// <summary>A direct-IP host by its invite code: encrypted, and only with the host key the code names.
        /// The host names its map, which loads, and the guest joins once it is baked.</summary>
        void JoinByInvite(string code)
        {
            if (!Invites.TryParse(code, out string address, out int port, out string key) || !LeaveMenu())
                return;
            LaunchOptions options = LaunchOptions.Current;
            options.Host = options.Steam = false;
            options.JoinAddress = address;
            options.Port = port;
            options.JoinKey = key;
            options.Password = null;
            StartNetworked(options);
            NetClient guest = net;
            guest.JoinWhenReady(() => cover.IsLoaded);
            cover.Hold = () => !guest.Joined;
        }

        /// <summary>The host's remembered lobby (Esc menu, Round) into the options: room, bots, the start, the round's values.</summary>
        public static void TakeHostRound(LaunchOptions options, PlayerSettings s)
        {
            options.MaxPlayers = s.MaxPlayersOf;
            options.Bots = Math.Min(s.BotCountOf, options.Room - 1);
            options.BotsOff = !s.HostBots;
            options.ManualStart = !s.HostAutoStart;
            options.MinPlayers = 0;   // the auto start: a full lobby, people and bots (Luca)
            options.Rules = s.RulesOf;
        }

        /// <summary>The host restarted the game on a map and stage (lobby to round and back): the
        /// world is taken down as for the main menu, the map changes if it differs, a fresh round
        /// waits; NetClient joins again once the map is baked. Covered until joined.</summary>
        void RestartOn(string map, MatchStage stage)
        {
            DropBots();
            foreach (SimulationBody body in new List<SimulationBody>(shown.Keys))
                ((INetWorld)this).Despawn(body);
            foreach (SimulationBody body in new List<SimulationBody>(simulation.Bodies))
                ((INetWorld)this).Despawn(body);
            Unbind();
            simulation.ResetTickCounter();
            if (builder.Map != map && !builder.HasMap(map))
            {
                // Defer ReturnToMenu to the next frame so NetClient.Update() does not keep running on a disposed client.
                leaveNote = Loc.F("net.map_missing", MapTitle(map));
                Log.Warning($"Network: restart on {map}, which is not here; back to the menu");
                Script.AddTask(async () =>
                {
                    await Script.NextFrame();
                    ReturnToMenu();
                });
                return;
            }
            NetClient client = net;
            if (builder.Map != map)
                WhenCovered(() =>
                {
                    UnloadMap();
                    LoadMap(map);
                    Begin();
                });
            else
                Begin();

            void Begin()
            {
                if (builder.Zone != null)
                {
                    // The host's own round; a guest takes the host's state when it joins.
                    simulation.Match = new HillMatch(builder.Zone) { Seed = (uint)Random.Shared.Next(), Stage = stage, Mode = LaunchOptions.Current.Mode };
                    if (stage == MatchStage.Lobby)
                    {
                        simulation.Match.MinPlayers = LaunchOptions.Current.StartAt;
                        simulation.Match.Command(NetClient.LobbyOf(LaunchOptions.Current, start: false));
                    }
                    else if (stage == MatchStage.Round && client?.Host != null)
                        simulation.Match.Rules = LaunchOptions.Current.Rules;
                }
                BindWorld(null);
                cover.Hold = () => net == client && (client.Restarting || !client.Joined);
                Log.Info($"Network: restart on {map} ({stage})");
            }
        }

        /// <summary>Runs work (a map going or coming) once the load screen has been on screen two frames,
        /// so neither is ever seen; it covers from the call on. A later wait or leaving drops this one.</summary>
        void WhenCovered(Action work)
        {
            cover.Raised = true;
            int wait = ++coverWaits;
            Script.AddTask(async () =>
            {
                while (cover.CoveredFrames < 2 && wait == coverWaits)
                    await Script.NextFrame();
                if (wait != coverWaits)
                    return;
                work();
                cover.Raised = false;
            });
        }

        void DropCoverWait()
        {
            coverWaits++;
            cover.Raised = false;
        }

        bool LeaveMenu()
        {
            if (menu == null)
                return false;
            Entity.Scene.Entities.Remove(menu);
            menu = null;
            cover.Hold = null;
            SetMenuOpen(false);
            return true;
        }

        /// <summary>Main menu in the pause menu: the game is taken down - connection,
        /// bots, bodies and what shows them - and the main menu flies over Mount Destiny
        /// again, which stays loaded or loads anew after a round on another map.</summary>
        void ReturnToMenu()
        {
            if (menu != null || leaving)
                return;
            DropCoverWait();
            // A private round's door stayed shut: Find server says why.
            menuNote = leaveNote ?? (net?.Session.Rejected == RejectReason.Password ? Loc.T("net.wrong_password") : net?.KeyRefused);
            leaveNote = null;
            fetchNote = null;
            SimulationJob.Drop();
            games++;
            EndCourse();
            keeper?.Unbind();
            if (net != null)
            {
                Services.RemoveService<NetClient>();
                net.Dispose();
                net = null;
            }
            DropBots();
            foreach (SimulationBody body in new List<SimulationBody>(shown.Keys))
                ((INetWorld)this).Despawn(body);
            foreach (SimulationBody body in new List<SimulationBody>(simulation.Bodies))
                ((INetWorld)this).Despawn(body);
            Unbind();

            LaunchOptions options = LaunchOptions.Current;
            options.Host = false;
            options.JoinAddress = null;
            options.Steam = false;
            cover.Hold = null;
            simulation.ResetTickCounter();
            if (builder.Map != Maps.Default)
            {
                // The menu flies round Mount Destiny: another map goes, a guest without one loads it.
                leaving = true;
                WhenCovered(() =>
                {
                    leaving = false;
                    UnloadMap();
                    LoadMap(Maps.Default);
                    Arrive();
                });
                return;
            }
            if (builder.Zone != null)
                simulation.Match = new HillMatch(builder.Zone) { Seed = (uint)Random.Shared.Next() };
            Arrive();

            void Arrive()
            {
                // The game's garbage goes now, not as a stutter in the menu.
                GC.Collect();
                ShowMenu();
                Log.Info("Back in the main menu");
            }
        }

        /// <summary>Camera, arms and displays let go of the game, as before the first one.</summary>
        void Unbind()
        {
            Entity.Get<SimulationDriver>().LocalInput = null;
            localReader = null;
            if (arms != null)
            {
                visuals.UnregisterArms();
                arms.Transform.Parent = null;
                arms = null;
            }
            foreach (Entity e in Entity.Scene.Entities)
            {
                if (e.Get<PlayerCamera>() is { } camera)
                {
                    camera.Motor = null;
                    camera.Reader = null;
                    camera.Melee = null;
                }
                if (e.Get<HillBoard>() is { } board)
                {
                    board.Match = null;
                    board.Simulation = null;
                    board.Self = null;
                    DamageLabel.Self = null;
                    board.Notice = null;
                    board.ConfirmedRound = null;
                    board.Progress = null;
                }
                if (e.Get<ZoneVisual>() is { } zone)
                {
                    zone.Zone = null;
                    zone.Match = null;
                    zone.LookOf = null;
                    zone.Self = null;
                    zone.Board = null;
                }
                if (e.Get<MusicPlayer>() is { } music)
                {
                    music.Match = null;
                    music.ConfirmedRound = null;
                }
                if (e.Get<PerformanceOverlay>() is { } overlay)
                    overlay.Network = null;
            }
        }

        void SetMenuOpen(bool open)
        {
            HushInTutorial();
            Entity.Get<SimulationDriver>().InMenu = open;
            foreach (Entity e in Entity.Scene.Entities)
            {
                if (e.Get<MusicPlayer>() is { } music)
                    music.InMenu = open;
                if (e.Get<MenuCamera>() is { } flight)
                {
                    flight.Active = open;
                    ShowMenuFigure(e, open);
                }
                if (e.Get<Crosshair>() is { } crosshair)
                    crosshair.Hidden = open;
            }
        }

        void StartNetworked(LaunchOptions options, SteamLobby lobby = null)
        {
            BindWorld(null);

            // The local player's input waits for its body; until then the session samples nothing.
            net = new NetClient(options, this, () => localReader?.ReadInput() ?? default, simulation.Match, lobby)
            {
                ChangeMap = RestartOn,
                MapReady = () => cover.IsLoaded,
                FetchMap = lobby != null ? FetchMap : null,   // workshop downloads only for a Steam lobby's host, never over direct IP
                TitleOf = MapTitle,
                PrefetchMap = lobby != null ? (Action<string>)(map => SteamUgc.Fetch(MapPackage.WorkshopOf(map), StartLog.Now / 1000.0, out _, ahead: true)) : null,
                MapUnavailable = map =>
                {
                    // Not inside the client's own update: the next frame takes the game down.
                    leaveNote = Loc.F("net.map_missing", MapTitle(map));
                    Log.Warning($"Network: the host's map {map} is not here; back to the menu");
                    Script.AddTask(async () =>
                    {
                        await Script.NextFrame();
                        ReturnToMenu();
                    });
                },
                MakeBots = (states, since) =>
                {
                    DropBots();
                    long at = StartLog.Now;
                    BotDirector made = BotDirector.Create(builder, simulation, states, options.BotSeed, ReadyNavigation(options.BotSeed));
                    made.Since = since;
                    StartLog.Took("bot director", at);
                    WorkAhead(made);
                    return made;
                },
                DropBots = DropBots,
            };
            net.BotsReady = () => NavigationReady(options.BotSeed);
            Services.AddService(net);
            if (options.Host && options.Bots > 0 && !options.BotsOff)
            {
                // Built here once (the lobby's first frame) and kept, so a restart on this map does not build it again.
                BotNavigation nav = ReadyNavigation(options.BotSeed) ?? BotDirector.PrepareNavigation(builder, simulation, options.BotSeed)();
                if (navTask == null && builder.Map != null)
                    (navFor, navReady) = ((builder.Map, options.BotSeed), nav);
                BotDirector director = BotDirector.Create(builder, simulation, net.Session, options.BotSeed, nav);
                options.Bots = Math.Min(options.Bots, options.Room - 1);   // the host's own player keeps a seat
                net.AddBots(director, options.Bots);
                WorkAhead(director);
                Log.Info($"Network: {options.Bots} bots, seed {options.BotSeed}");
            }
            Log.Info($"Network: {(options.Host ? "host" : "guest")}{(lobby != null ? " over Steam" : "")}, build {NetProtocol.BuildText}");
        }

        /// <summary>The map's collision, its round and what is drawn of it; one at a time,
        /// another needs UnloadMap first.</summary>
        void LoadMap(string map)
        {
            if (builder.Map == map)
                return;
            long loadAt = StartLog.Now;
            cover?.Begin();
            builder.LoadArena(map);
            // The tutorial's zone belongs to its course, not to a round.
            if (builder.Zone != null && map != Maps.Tutorial)
                simulation.Match = new HillMatch(builder.Zone) { Seed = (uint)Random.Shared.Next(), Mode = LaunchOptions.Current.Mode };  // a guest takes the host's
            string url = VisualUrl(map);
            GroundSurface water = null;
            if (Content.Exists(url))
            {
                List<Entity> loaded = Content.Load<Prefab>(url).Instantiate();
                if (builder.Package != null)
                    water = BuildCustom(builder.Package, loaded[0]);
                long cullAt = StartLog.Now;
                StartLog.Took($"map meshes sorted into {MapCulling.Split(loaded, Services, GraphicsDevice)} clusters", cullAt);
                foreach (Entity e in loaded)
                {
                    Entity.Scene.Entities.Add(e);
                    mapVisuals.Add(e);
                }
                LeafRenderFeature.Install(SceneSystem);
                TreeBillboardFeature.Install(SceneSystem, Content, mapVisuals);
                MapCulling.InstallFeature(SceneSystem);
                QualityLevels.ApplyTextures(mapVisuals);
            }
            else
                Log.Warning($"Map {map} has no visuals ({url})");
            if (visuals != null)
                visuals.Surface = GroundSurface.Load(map) ?? water;
            Log.Info($"Map {map} loaded");
            StartLog.Took($"map {map} loaded", loadAt);
        }

        /// <summary>The prefab of what a map shows: its own, or for every custom map the shared one
        /// (light, atmosphere, material templates) that CustomMapVisual fills from the package.</summary>
        static string VisualUrl(string map) => MapPackage.IsId(map) ? CustomVisualUrl : Maps.VisualUrl(map);

        const string CustomVisualUrl = "Maps/Custom/CustomVisual";

        /// <summary>The package's models under the shared prefab, the light's cube centred on them;
        /// a broken map.glb leaves the map unseen but playable (logged). Returns its water for wading.</summary>
        GroundSurface BuildCustom(MapPackage package, Entity root)
        {
            long at = StartLog.Now;
            CustomMapVisual look = root.Get<CustomMapVisual>();
            try
            {
                look.Build(package, GraphicsDevice);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is FormatException || e is System.Text.Json.JsonException
                                      || e is KeyNotFoundException || e is InvalidOperationException || e is IndexOutOfRangeException)
            {
                Log.Error($"Map {package.Id}: {MapPackage.ModelFile} unreadable: {e.Message}");
                return null;
            }
            foreach (TransformComponent child in root.Transform.Children)
                if (child.Entity.Name == "GI" && look.Bounds.Minimum.X <= look.Bounds.Maximum.X)
                    child.Position = look.Bounds.Center;
            // Before the bake: the lightmap and the static sun map see the map's own sky and sun.
            sky ??= CustomSky.Of(Entity.Scene);
            sky.Apply(package, root, GraphicsDevice);
            var (objects, models, triangles) = look.Counts;
            StartLog.Took($"custom map {package.Manifest.Title}: {objects} objects in {models} models, {triangles} triangles", at);
            return look.Wading;
        }

        /// <summary>Takes the loaded map down for another, with no body left: what is drawn of it
        /// (its scripts and the voxel light free their GPU memory), its colliders and its round.
        /// The load screen covers until the next map is loaded and baked.</summary>
        void UnloadMap()
        {
            string map = builder.Map;
            if (map == null)
                return;
            foreach (Entity e in mapVisuals)
            {
                e.Get<CustomMapVisual>()?.Release();
                Entity.Scene.Entities.Remove(e);
            }
            mapVisuals.Clear();
            MapCulling.Clear();
            TreeBillboardFeature.Clear();
            if (Content.IsLoaded(VisualUrl(map)))
                Content.Unload(VisualUrl(map));
            sky?.Restore();
            builder.UnloadArena();
            simulation.Match = null;
            simulation.Course = null;
            if (visuals != null)
                visuals.Surface = null;
            // The new map's casters go into the static sun shadow, drawn anew before its bake;
            // the old lightmap and its sun map are forgotten.
            var tags = RenderContext.GetShared(Services).Tags;
            if (tags.Get(StaticSunShadowRenderer.Key) is { } sun)
                sun.Ready = false;
            tags.Set(Stride.Rendering.Voxels.ForwardRendererVoxels.ForgetLightmapKey, true);
            cover.Restart();
            GC.Collect();
            Log.Info($"Map {map} unloaded, load screen up {cover.CoveredFrames} frames");
        }

        // The Texture setting on the map's materials, again after every Apply.
        void ApplyTextures(PlayerSettings settings) => QualityLevels.ApplyTextures(mapVisuals);

        string INetWorld.Map => builder.Map;

        bool INetWorld.HasMap(string map) => builder.HasMap(map);

        // Before the state: the own body arrives with it and binds the displays. A guest from
        // the menu on another map than the host's (only before it has joined) changes maps.
        void INetWorld.LoadMap(string map)
        {
            if (builder.Map == map)
                return;
            // Joining from the menu, the cover is up already (Hold); a waiting unload is done here.
            DropCoverWait();
            if (builder.Map != null)
                UnloadMap();
            LoadMap(map);
        }

        public override void Cancel()
        {
            ClientSettings.Changed -= ApplyTextures;
            SimulationJob.Drop();
            net?.Dispose();
            botDirector?.Dispose();
        }

        /// <summary>
        /// Black until the map's lighting is baked: the first seconds stutter
        /// (shaders, the bake). Before a map it says what the connection says.
        /// </summary>
        void CoverWhileLoading()
        {
            HudRenderer hud = HudRenderer.Of(this);
            cover = new LoadScreen(hud) { Text = () => fetchNote ?? net?.Notice };
            hud.Cover = cover;
            Services.AddService(cover);
        }

        // The bot director goes (a restart, the main menu, a host change that ends this side's hosting).
        // The bots' map navigation, built on a worker while the host's lobby has none (NetClient.BotsReady):
        // a pure function of the map and the seed, kept for that pair; the one before is kept too (lobby and
        // round map alternate, ~15 MB each).
        System.Threading.Tasks.Task<BotNavigation> navTask;
        BotNavigation navReady, navKept;
        (string Map, int Seed) navFor, keptFor;

        bool NavigationReady(int seed)
        {
            if (builder.Map == null || builder.Zone == null)
                return true;
            (string, int) key = (builder.Map, seed);
            if (navFor != key)
            {
                ((string, int) oldFor, BotNavigation old) = (navFor, navTask == null ? navReady : null);
                if (keptFor == key && navKept != null)
                    (navReady, navTask, navKept) = (navKept, null, null);
                else
                    (navReady, navTask) = (null, System.Threading.Tasks.Task.Run(BotDirector.PrepareNavigation(builder, simulation, seed)));
                navFor = key;
                if (old != null)
                    (keptFor, navKept) = (oldFor, old);
            }
            if (navTask is { IsCompleted: true } done)
                (navReady, navTask) = (done.IsCompletedSuccessfully ? done.Result : null, null);
            return navTask == null;
        }

        BotNavigation ReadyNavigation(int seed) => navFor == (builder.Map, seed) ? navReady : null;

        void DropBots()
        {
            if (botDirector == null)
                return;
            Services.RemoveService<BotDirector>();
            botDirector.Dispose();
            botDirector = null;
        }

        /// <summary>The bots' inputs worked out ahead of their ticks, off the frame: on a
        /// thread of their own, with KOTH_BOT_THREAD=0 a little each frame instead.
        /// SimulationDriver pumps the director it finds here.</summary>
        void WorkAhead(BotDirector director)
        {
            DropBots();
            if (director == null)
                return;
            botDirector = director;
            Services.AddService(director);
            if (Environment.GetEnvironmentVariable("KOTH_BOT_THREAD") != "0")
                director.StartWorker();
        }

        /// <summary>The camera, the HUD and the input on the local player's body.</summary>
        void BindLocal(Entity player, PlayerInputReader reader)
        {
            localReader = reader;
            Entity.Get<SimulationDriver>().LocalInput = reader;
            BindWorld(reader);

            foreach (Entity e in Entity.Scene.Entities)
            {
                var camera = e.Get<PlayerCamera>();
                if (camera == null)
                    continue;
                camera.Motor = player.Get<PlayerMotor>();
                camera.Reader = reader;
                camera.Melee = player.Get<MeleeAttack>();
                camera.World = simulation.World;
                camera.OwnFigureGroup = OwnFigureGroup;
                camera.ArmsGroup = ArmsGroup;
                AddArms(e, player);
            }
        }

        /// <summary>
        /// The own arms as a child of the camera, so they turn and shake with
        /// the view; PlayerVisualSystem plays them in step with the figure.
        /// </summary>
        void AddArms(Entity camera, Entity player)
        {
            if (ArmsModel == null)
                return;
            if (arms != null)
            {
                visuals.UnregisterArms();
                arms.Transform.Parent = null;
            }
            ArmsInFront.Install(SceneSystem, ArmsGroup);
            var model = new ModelComponent(ArmsModel) { RenderGroup = ArmsGroup, IsShadowCaster = false };
            var animation = new AnimationComponent();
            AnimationClip[] clips = { ArmsIdle, ArmsWalk, ArmsRun, ArmsSlamRaise, ArmsSlamSmash, ArmsClimb };
            for (int i = 0; i < clips.Length; i++)
                if (clips[i] != null)
                    animation.Animations[PlayerVisualSystem.ArmClips[i]] = clips[i];
            arms = new Entity("Arms") { model, animation };
            arms.Transform.Position = new Vector3(0f, -ArmsEye, 0f);
            camera.AddChild(arms);
            AttachHeld(arms, ArmsGroup, false, HeldModel, PlayerVisualSystem.CaneEntity);
            AttachHeld(arms, ArmsGroup, false, BlasterModel, PlayerVisualSystem.BlasterEntity);
            visuals.RegisterArms(arms, player.Get<PlayerMotor>(), LaunchOptions.Current.Look);
        }

        /// <summary>Hands the round, the zone and the own body (null for none yet) to their displays and the XP keeper.</summary>
        void BindWorld(SimulationBody self)
        {
            if (net != null)
                Keeper().Bind(net.Session, self);
            HillBoard board = null;
            foreach (Entity e in Entity.Scene.Entities)
                if (e.Get<HillBoard>() is { } found)
                {
                    board = found;
                    board.Match = simulation.Match;
                    board.Simulation = simulation;
                    board.Self = self;
                    DamageLabel.Self = self;
                    if (net != null)
                    {
                        NetClient client = net;
                        board.Notice = () => client.Notice;
                        board.ConfirmedRound = () => client.Session.TryConfirmedMatch(out MatchState m) ? m : null;
                        board.Progress = Keeper();
                    }
                }
            foreach (Entity e in Entity.Scene.Entities)
                if (e.Get<ZoneVisual>() is { } zone)
                {
                    zone.Zone = builder.Zone;
                    zone.Match = simulation.Match;
                    zone.Self = self;
                    zone.Board = board;
                }
            foreach (Entity e in Entity.Scene.Entities)
                if (e.Get<MusicPlayer>() is { } music)
                {
                    music.Match = simulation.Match;
                    // Bound before the client exists too: read it late, so connecting counts as the lobby.
                    if (LaunchOptions.Current.Networked)
                        music.ConfirmedRound = () => net != null && net.Session.TryConfirmedMatch(out MatchState m) ? m : null;
                }
            foreach (Entity e in Entity.Scene.Entities)
                if (e.Get<PerformanceOverlay>() is { } overlay && net != null)
                {
                    NetClient client = net;
                    overlay.Network = client.Readout;
                }
        }

        TransformComponent View()
        {
            foreach (Entity e in Entity.Scene.Entities)
                if (e.Get<PlayerCamera>() != null)
                    return e.Transform;
            return null;
        }

        SimulationSystem INetWorld.Simulation => simulation;

        /// <summary>A player the session announces: the own one with the keyboard and the
        /// camera, everyone else steered by the network and named above the head. At its
        /// slot, already in the tick; the session parks it.</summary>
        SimulationBody INetWorld.SpawnPlayer(int netId, int slot, string name, FigureLook look)
        {
            bool own = net != null && netId == net.Session.LocalNetId;
            SimulationBody body = own ? new PlayerInputReader() : new NetBody();
            body.NetId = netId;
            Entity marker = NetWorld.SlotMarker(builder, slot);
            Entity e = builder.SpawnBody(WorldBuilder.PlayerBodyUrl, marker.Transform.Position,
                                         marker.Transform.Rotation, body, new DamagePercent());
            e.Name = name;

            Entity visual = own ? AddVisual(e, look, OwnFigureGroup) : AddVisual(e, OthersLook(look));
            Entity label = null;
            if (own)
            {
                BindLocal(e, (PlayerInputReader)body);
            }
            else
            {
                label = AddLabel(e, name);
                label.Get<DamageLabel>().NetId = netId;
            }
            shown[body] = (visual, label);
            return body;
        }

        void INetWorld.Despawn(SimulationBody body)
        {
            simulation.Unregister(body);
            if (shown.Remove(body, out (Entity Visual, Entity Label) drawn))
            {
                visuals.Unregister(drawn.Visual);
                Entity.Scene.Entities.Remove(drawn.Visual);
                if (drawn.Label != null)
                    Entity.Scene.Entities.Remove(drawn.Label);
            }
            Entity.Scene.Entities.Remove(body.Entity);
        }

        /// <summary>
        /// The scene's physics world. Stride creates it with the first
        /// collider; the arena is not loaded yet, so it may not exist.
        /// </summary>
        BepuSimulation PhysicsWorld()
        {
            var config = Services.GetService<BepuConfiguration>();
            if (config == null)
            {
                config = new BepuConfiguration { BepuSimulations = { new BepuSimulation() } };
                Services.AddService(config);
            }

            return config.BepuSimulations[0];
        }

        static Entity Spawn(WorldBuilder builder, string url, string spawn, string name,
                            params EntityComponent[] extra)
        {
            Entity marker = builder.Find(spawn);
            Entity body = builder.SpawnBody(url, marker.Transform.Position, marker.Transform.Rotation, extra);
            body.Name = name;
            return body;
        }

        Entity AddLabel(Entity body, string name)
        {
            var label = new DamageLabel
            {
                Font = LabelFont,
                Target = body.Get<DamagePercent>(),
                Motor = body.Get<PlayerMotor>(),
                Camera = View(),
                Name = name,
            };
            var entity = new Entity(body.Name + "Label") { label };
            Entity.Scene.Entities.Add(entity);
            return entity;
        }

        // Measuring aid: KOTH_SHOT_LOOK_ALL=1 dresses every figure in the own look (KOTH_SHOT_LOOK: glow, trail).
        static FigureLook OthersLook(FigureLook look)
            => Environment.GetEnvironmentVariable("KOTH_SHOT_LOOK_ALL") == "1" ? LaunchOptions.Current.Look : look;

        Entity AddVisual(Entity body, FigureLook look, RenderGroup group = RenderGroup.Group0)
        {
            var visual = new Entity(body.Name + "Visual") { new ModelComponent(FigureModel(look)) { RenderGroup = group } };
            // In the order of PlayerVisualSystem.Clips; a missing clip just never plays.
            AnimationClip[] clips = { IdleAnimation, RestAnimation, WalkForward, WalkBack, WalkLeft, WalkRight,
                                      RunForward, RunBack, RunLeft, RunRight,
                                      CrouchAnimation, CrouchWalk, SlideAnimation, FallAnimation, LandAnimation,
                                      JumpAnimation, SkyWalkAnimation, SlamRaiseAnimation, SlamSmashAnimation, ClimbAnimation };
            if (RestAnimation != null)
            {
                var animation = new AnimationComponent();
                for (int i = 0; i < clips.Length; i++)
                    if (clips[i] != null)
                        animation.Animations[PlayerVisualSystem.Clips[i]] = clips[i];
                visual.Add(animation);
            }
            AttachHeld(visual, group, true, HeldModel, PlayerVisualSystem.CaneEntity);
            AttachHeld(visual, group, true, BlasterModel, PlayerVisualSystem.BlasterEntity);
            Entity.Scene.Entities.Add(visual);
            visuals.Register(visual, body.Get<PlayerMotor>(), look);
            return visual;
        }

        /// <summary>The figure's model for a look: the champignon or the fly agaric (also without a champignon).</summary>
        Model FigureModel(FigureLook look) => look.Kind == FigureLook.Champignon && ChampignonModel != null ? ChampignonModel : BodyModel;

        /// <summary>The figure beside the main menu, upper body and head in the free space right of the
        /// buttons: hung from the flying camera, lit by its own short point light, no shadow, drawn
        /// at the full frame rate.</summary>
        void ShowMenuFigure(Entity camera, bool open)
        {
            if (!open)
            {
                if (menuFigure != null)
                {
                    Services.GetService<SceneThrottle>()?.HideOverlay();
                    visuals.UnregisterShowcase(menuFigure);
                    camera.RemoveChild(menuFigure);
                    menuFigure = null;
                }
                return;
            }
            if (menuFigure != null || BodyModel == null)
                return;

            // Its own group, drawn every frame over the map's 30 fps picture (SceneThrottle).
            var figure = new Entity("MenuFigure")
            {
                new ModelComponent(FigureModel(LaunchOptions.Current.Look)) { RenderGroup = MenuFigureGroup, IsShadowCaster = false },
            };
            if (IdleAnimation != null)
                figure.Add(new AnimationComponent { Animations = { [PlayerVisualSystem.Clips[0]] = IdleAnimation } });
            AttachHeld(figure, MenuFigureGroup, false, HeldModel, PlayerVisualSystem.CaneEntity);
            FigureColors.Apply(figure.Get<ModelComponent>(), LaunchOptions.Current.Look);
            HudRenderer.Of(this);
            Services.GetService<SceneThrottle>()?.ShowOverlay(MenuFigureGroup);
            figure.Transform.Position = MenuFigureAt;
            figure.Transform.Rotation = Quaternion.RotationY(MathUtil.Pi - MathUtil.DegreesToRadians(MenuFigureTurn));
            var light = new Entity("MenuFigureLight")
            {
                new LightComponent { Type = new LightPoint { Radius = 3f }, Intensity = MenuLightIntensity },
            };
            light.Transform.Position = MenuLightAt;
            figure.AddChild(light);
            camera.AddChild(figure);
            visuals.RegisterShowcase(figure);
            menuFigure = figure;
        }

        /// <summary>The customize page changed the own colours, or the level changed what may show: they show on
        /// the menu figure at once (the painted ones below level 10).</summary>
        void LookChanged(FigureLook look)
        {
            LaunchOptions.Current.SavedLook = look;
            LaunchOptions.Current.Look = PlayerProgress.Shown(look);
            if (menuFigure?.Get<ModelComponent>() is { } shown && FigureModel(LaunchOptions.Current.Look) is { } model && shown.Model != model)
            {
                // The other figure: its own materials, so the copies of the last one go.
                shown.Materials.Clear();
                shown.Model = model;
            }
            FigureColors.Apply(menuFigure?.Get<ModelComponent>(), LaunchOptions.Current.Look);
        }

        /// <summary>Hangs model on HeldBone of figure's model, as a child named name so it goes
        /// with it. The object is modelled in the figure's rest pose
        /// (.work/rig/bamboo.py): its local transform undoes the bone's rest, so at rest
        /// it sits as modelled and then follows the bone.</summary>
        void AttachHeld(Entity figure, RenderGroup group, bool shadow, Model model, string name)
        {
            var target = figure.Get<ModelComponent>();
            Skeleton skeleton = target?.Model?.Skeleton;
            int bone = skeleton == null ? -1 : Array.FindIndex(skeleton.Nodes, n => n.Name == HeldBone);
            if (model == null || bone < 0)
                return;
            // The bone's rest in model space, child first (row vectors).
            Matrix rest = Matrix.Identity;
            for (int i = bone; i >= 0; i = skeleton.Nodes[i].ParentIndex)
            {
                TransformTRS node = skeleton.Nodes[i].Transform;
                rest *= Matrix.Scaling(node.Scale) * Matrix.RotationQuaternion(node.Rotation) * Matrix.Translation(node.Position);
            }
            rest.Invert();
            var held = new Entity(name)
            {
                new ModelComponent(model) { RenderGroup = group, IsShadowCaster = shadow },
                new ModelNodeLinkComponent { Target = target, NodeName = HeldBone },
            };
            rest.Decompose(out Vector3 scale, out Quaternion rotation, out Vector3 position);
            held.Transform.Position = position;
            held.Transform.Rotation = rotation;
            held.Transform.Scale = scale;
            figure.AddChild(held);
        }

        WorldBuilder builder;
        SimulationSystem simulation;
        PlayerVisualSystem visuals;
        NetClient net;

        // Counts the own XP and wins of a networked game for Steam.
        ProgressKeeper keeper;

        ProgressKeeper Keeper()
        {
            if (keeper == null)
                Entity.Add(keeper = new ProgressKeeper());
            return keeper;
        }
        BotDirector botDirector;
        LoadScreen cover;
        readonly List<Entity> mapVisuals = new List<Entity>();
        CustomSky sky;
        Entity menu;
        Entity menuFigure;
        Entity cutscene, courseView;
        bool inCourse;

        /// <summary>The tutorial plays (cutscene, loading its course, the course): no music, no ambience (Luca).</summary>
        bool InTutorial() => cutscene != null || inCourse;

        // Music and ambience ask InTutorial each frame; bound once (the menu, or --tutorial's course).
        void HushInTutorial()
        {
            foreach (Entity e in Entity.Scene.Entities)
            {
                if (e.Get<MusicPlayer>() is { } music)
                    music.Silenced ??= InTutorial;
                if (e.Get<SoundEffects>() is { } effects)
                    effects.Silenced ??= InTutorial;
            }
        }
        int games;

        // Bumped by each map change that waits for the load screen, and by what drops one (WhenCovered).
        int coverWaits;

        // Back to the menu, waiting for the load screen to change the map.
        bool leaving;
        string menuNote;

        // Why the game ends on its own (a missing map), shown in the menu after it.
        string leaveNote;

        // The load screen's line while a workshop map downloads.
        string fetchNote;

        /// <summary>A workshop map the host plays and this side lacks: downloads it (true while that
        /// runs); false when it cannot, or when the installed version is another one than the host's.</summary>
        bool FetchMap(string map)
        {
            ulong item = MapPackage.WorkshopOf(map);
            SteamUgc.Fetched state = SteamUgc.Fetch(item, StartLog.Now / 1000.0, out float progress);
            fetchNote = state == SteamUgc.Fetched.Downloading ? Loc.F("net.downloading", MapTitle(map), Loc.Decimal(progress * 100f, "F0")) : null;
            if (state == SteamUgc.Fetched.Installed && !builder.HasMap(map))
                Log.Warning($"Network: workshop item {item} is installed, but not as {map} (another version)");
            return state == SteamUgc.Fetched.Downloading || state == SteamUgc.Fetched.Installed && builder.HasMap(map);
        }

        /// <summary>A map's name for people: a package's title, else the localized built-in title.</summary>
        string MapTitle(string map)
            => builder.Library.Find(map)?.Manifest.Title ?? (MapPackage.IsId(map) ? map.Substring(0, map.IndexOf('@')) : Loc.MapTitle(map));
        PlayerInputReader localReader;
        Entity arms;
        readonly Dictionary<SimulationBody, (Entity Visual, Entity Label)> shown =
            new Dictionary<SimulationBody, (Entity, Entity)>();
    }
}
