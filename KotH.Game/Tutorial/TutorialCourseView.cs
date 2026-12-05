using System;
using System.Collections.Generic;
using System.Globalization;
using KotH.Client.Gamepad;
using KotH.Client.Hud;
using KotH.Client.Localization;
using KotH.Client.Menu;
using KotH.Client.Player;
using KotH.Client.Rendering;
using KotH.Client.Settings;
using KotH.Shared.Combat;
using KotH.Shared.Match;
using KotH.Shared.Simulation;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Input;
using Stride.Rendering;

namespace KotH.Client.Tutorial
{
    /// <summary>What shows the tutorial's course (TutorialCourse in the simulation): the gates' colliders and
    /// looks, targets turning green, the banner, clock and result card, the sounds and the best time. Reads the
    /// course after the frame's ticks; nothing feeds back but SyncGates and Retry. Texts change only on a change.</summary>
    public sealed class TutorialCourseView : SyncScript
    {
        [DataMemberIgnore] public TutorialCourse Course { get; set; }
        [DataMemberIgnore] public SimulationBody Body { get; set; }
        [DataMemberIgnore] public Action ToMenu { get; set; }

        const string HitMaterialUrl = "Tutorial/Materials/TargetHit";

        readonly ModelComponent[] gateLooks = new ModelComponent[TutorialCourse.Stations];
        readonly List<(int Station, int Index, ModelComponent Face)> faces = new List<(int, int, ModelComponent)>();
        TutorialSounds sounds;
        Material hit;
        HudRenderer hud;
        PauseMenu pause;
        TutorialHudView view;
        MenuOverlay banner, timer, result;
        MenuOverlay[] overlays;
        int bannerStation = -1, bannerLanguage = -1, clockTenths = -1;
        long goalKey = -1;
        bool bannerPad, bannerHeld;
        Blaster blaster;
        PlayerSettings bannerKeys;
        float bannerAge;
        int checkpointSeen = -1, gateSeen = -1, targetSeen = -1, failSeen = -1, secondSeen = -1;
        bool finishedSeen;

        /// <summary>The last finish's seconds and whether it was a new best, for the result card.</summary>
        public float LastSeconds { get; private set; }
        public bool NewBest { get; private set; }

        public override void Start()
        {
            sounds = new TutorialSounds(Content);
            hit = Content.Exists(HitMaterialUrl) ? Content.Load<Material>(HitMaterialUrl) : null;
            foreach (Entity e in Entity.Scene.Entities)
            {
                Collect(e);
                pause ??= e.Get<PauseMenu>();
            }
            hud = HudRenderer.Of(this);
            MenuOverlay.Start<MenuApp>();
            view = new TutorialHudView();
            var (bannerPart, timerPart, resultPart) = view.TakeParts();
            banner = new MenuOverlay(bannerPart, MenuOverlay.Corner.TopCenter, 0f, 6f);
            // Under the banner's glass (its top at 6 + 20), moved down by its height as laid out.
            timer = new MenuOverlay(timerPart, MenuOverlay.Corner.TopCenter, 0f, 6f + 20f - 8f) { Visible = false };
            result = new MenuOverlay(resultPart, MenuOverlay.Corner.TopCenter, 0f, (1080f - 340f) / 2f) { Visible = false };
            overlays = new[] { banner, timer, result };
            foreach (MenuOverlay overlay in overlays)
                hud.Add(overlay);
        }

        // The gates' and the targets' visuals by name (Tools/maps/Tutorial.cs): Gate{i}Visual, Target{i}_{k}Disc{0,2}.
        void Collect(Entity e)
        {
            string name = e.Name;
            if (name != null && e.Get<ModelComponent>() is { } model)
            {
                if (name.StartsWith("Gate", StringComparison.Ordinal) && name.EndsWith("Visual", StringComparison.Ordinal)
                    && int.TryParse(name.AsSpan(4, name.Length - 10), out int gate) && gate < gateLooks.Length)
                    gateLooks[gate] = model;
                else if (name.StartsWith("Target", StringComparison.Ordinal) && (name.EndsWith("Disc0", StringComparison.Ordinal) || name.EndsWith("Disc2", StringComparison.Ordinal)))
                {
                    int bar = name.IndexOf('_'), disc = name.IndexOf("Disc", StringComparison.Ordinal);
                    if (bar > 6 && int.TryParse(name.AsSpan(6, bar - 6), out int station) && int.TryParse(name.AsSpan(bar + 1, disc - bar - 1), out int index))
                        faces.Add((station, index, model));
                }
            }
            foreach (TransformComponent child in e.Transform.Children)
                Collect(child.Entity);
        }

        public override void Update()
        {
            TutorialCourse course = Course;
            if (course == null)
                return;
            course.SyncGates();
            for (int i = 0; i < gateLooks.Length; i++)
                if (gateLooks[i] != null && gateLooks[i].Enabled == course.IsOpen(i))
                    gateLooks[i].Enabled = !course.IsOpen(i);
            foreach (var f in faces)
            {
                bool struck = f.Index < course.Targets(f.Station).Count && course.Targets(f.Station)[f.Index].LastHitTick >= 0;
                bool green = f.Face.Materials.Count > 0;
                if (struck != green && hit != null)
                {
                    if (struck)
                        f.Face.Materials[0] = hit;
                    else
                        f.Face.Materials.Clear();
                }
            }
            // The view's gate opens on the third-person view tried once (the camera is the client's).
            if (Body is PlayerInputReader { ThirdPerson: true })
                course.ViewSwitched();
            Sounds(course);
            Show(course);
        }

        void Show(TutorialCourse course)
        {
            float dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
            Vector2 screen = ResolutionScaler.ScreenSize(GraphicsDevice.Presenter.BackBuffer);
            foreach (MenuOverlay overlay in overlays)
                overlay.Place(screen);

            // The parkour's banner as soon as the dash's gate opens, well before the arch starts the clock.
            int station = course.Station == TutorialCourse.DashStation && course.IsOpen(TutorialCourse.DashStation)
                ? TutorialCourse.ParkourStation : course.Station;
            PlayerSettings keys = ClientSettings.Applied;
            bool held = Pad.Active && Held(station);
            if (station != bannerStation || Loc.Version != bannerLanguage || Pad.Active != bannerPad || keys != bannerKeys || held != bannerHeld)
            {
                bannerAge = station != bannerStation ? 0f : bannerAge;
                (bannerStation, bannerLanguage, bannerPad, bannerKeys, bannerHeld) = (station, Loc.Version, Pad.Active, keys, held);
                goalKey = -1;
                // The view's text names the pad's button; the mouse wheel has no binding.
                string text = held ? "held" : station == TutorialCourse.ViewStation && Pad.Active ? "pad" : "text";
                view.Banner(Loc.F("tutorial.step", station + 1, TutorialCourse.Stations), Loc.T($"tutorial.station.{station}.title"),
                            Loc.F($"tutorial.station.{station}.{text}", First(station, keys), Second(station, keys)));
                // The result card filled anew below with the times, its hints for the device in hand.
                result.Visible = false;
            }
            // A new station's banner grows in.
            bannerAge += dt;
            banner.Zoom = 1f + 0.08f * MathF.Max(0f, 1f - bannerAge / 0.25f);

            Goal(course, station);
            bool parkour = station == TutorialCourse.ParkourStation;
            timer.Visible = parkour && !course.Finished;
            timer.Shift = new Vector2(0f, view.BannerHeight * screen.Y / (float)MenuOverlay.DesignHeight);
            if (timer.Visible)
            {
                int tenths = (course.TicksLeft * 25 + 99) / 100;
                if (tenths != clockTenths)
                {
                    clockTenths = tenths;
                    float best = keys.TutorialBest;
                    view.Clock(Time(tenths / 10f), best > 0f ? Loc.F("tutorial.timer.best", Time(best)) : "", (tenths + 9) / 10);
                }
            }
            if (course.Finished && !result.Visible)
            {
                float best = keys.TutorialBest;
                view.Result(Loc.T("tutorial.result.title"), Loc.F("tutorial.result.time", Time(LastSeconds)),
                            NewBest ? Loc.T("tutorial.result.new_best") : Loc.F("tutorial.result.best", Time(best)),
                            Loc.F("tutorial.result.again", Pad.Active ? Loc.PadName(PadButton.Y, Pad.Style) : Loc.KeyName(Keys.Enter)),
                            Leave());
            }
            result.Visible = course.Finished;
            bool paused = pause?.Open == true;
            if (course.Finished && !paused && (KeyPresses.Pressed(Input, Keys.Enter) || Pad.Pressed(PadButton.Y)))
                course.Retry();

            MenuOverlay.Tick(Game.UpdateTime.FrameCount);
            foreach (MenuOverlay overlay in overlays)
                overlay.Upload(Game.GraphicsContext.CommandList);
        }

        // The line under the banner: what is left of the station's task, then the open gate; in the parkour where the
        // clock starts, then the tries.
        void Goal(TutorialCourse course, int station)
        {
            int hits = course.Targets(station).Count > 0 ? course.TargetsHit(station) : 0;
            // In the parkour's zone: the seconds still to stand in it, in tenths (or what holds the count: dummies owed a dash, one in it).
            bool zone = station == TutorialCourse.ParkourStation && course.Running && course.InZone;
            int zoneTenths = zone ? (course.ZoneLocked ? 998 : course.ZoneContested ? 999 : ((course.CaptureTicks - course.ZoneTicks) * 25 + 99) / 100) : 0;
            long key = station * 1000 + (course.IsOpen(station) ? 500 : 0) + (course.Running ? 100 : course.Finished ? 200 : 0) + hits * 10 + Math.Min(course.Retries, 9)
                       + ((long)Loc.Version << 16) + ((long)(zone ? zoneTenths + 1 : 0) << 40);
            if (key == goalKey)
                return;
            goalKey = key;
            string goal = station switch
            {
                TutorialCourse.ParkourStation when zone && course.ZoneLocked => Loc.T("tutorial.goal.zone_locked"),
                TutorialCourse.ParkourStation when zone && course.ZoneContested => Loc.T("tutorial.goal.zone_contested"),
                TutorialCourse.ParkourStation when zone => Loc.F("tutorial.goal.zone", (zoneTenths / 10f).ToString("0.0", Loc.Numbers)),
                TutorialCourse.ParkourStation when !course.Running && !course.Finished => Loc.T("tutorial.goal.arch"),
                TutorialCourse.ParkourStation => course.Retries > 0 ? Loc.F("tutorial.goal.retries", course.Retries) : "",
                _ when course.HasGate(station) && course.IsOpen(station) => Loc.T("tutorial.goal.open"),
                TutorialCourse.ViewStation => Loc.T("tutorial.goal.view"),
                TutorialCourse.CaneStation => Loc.T("tutorial.goal.dummy"),
                TutorialCourse.BlasterStation => Loc.F("tutorial.goal.targets", hits, course.Targets(station).Count),
                TutorialCourse.DashStation => Loc.T("tutorial.goal.dash"),
                _ => "",
            };
            view.Goal(goal);
        }

        // Whether the station's weapon is already in hand: the pad's button only toggles, so the text
        // must not ask for it then (Luca: Y at the cane station drew the blaster).
        bool Held(int station)
        {
            if (station != TutorialCourse.CaneStation && station != TutorialCourse.BlasterStation)
                return false;
            if (blaster?.Entity != Body?.Entity)
                blaster = Body?.Entity.Get<Blaster>();
            bool drawn = blaster != null && blaster.State.Selected;
            return (station == TutorialCourse.BlasterStation) == drawn;
        }

        // Start on the pad leaves (PauseMenu.EscapeLeaves), Escape on the keyboard.
        static string Leave() => Loc.F("tutorial.result.leave", Pad.Active ? Loc.PadName(PadButton.Start, Pad.Style) : Loc.T("common.esc"));

        // The keys as bound (keyboard) or the buttons (gamepad) the station's text names.
        static string First(int station, PlayerSettings keys) => station switch
        {
            0 => Pad.Active ? Loc.T("tutorial.control.left_stick")
                            : $"{Key(keys, Binding.Forward)} {Key(keys, Binding.Left)} {Key(keys, Binding.Back)} {Key(keys, Binding.Right)}",
            TutorialCourse.ViewStation => Pad.Active ? Button(keys, PadAction.View) : "",
            JumpStation or SporeStation => Pad.Active ? Button(keys, PadAction.Jump) : Key(keys, Binding.Jump),
            CrouchStation or TutorialCourse.DashStation => Pad.Active ? Button(keys, PadAction.Crouch) : Key(keys, Binding.Crouch),
            SlideStation => Pad.Active ? Button(keys, PadAction.Sprint) : Key(keys, Binding.Sprint),
            TutorialCourse.CaneStation => Pad.Active ? Button(keys, PadAction.Weapon) : Key(keys, Binding.Cane),
            TutorialCourse.BlasterStation => Pad.Active ? Button(keys, PadAction.Weapon) : Key(keys, Binding.Blaster),
            _ => "",
        };

        // The stations between the view's and the cane's, as the course orders them.
        const int JumpStation = 2, SporeStation = 3, CrouchStation = 4, SlideStation = 5;

        static string Second(int station, PlayerSettings keys) => station switch
        {
            0 => Loc.T(Pad.Active ? "tutorial.control.right_stick" : "tutorial.control.mouse"),
            SlideStation => Pad.Active ? Button(keys, PadAction.Crouch) : Key(keys, Binding.Crouch),
            TutorialCourse.CaneStation or TutorialCourse.BlasterStation => Pad.Active ? Button(keys, PadAction.Attack) : Loc.T("tutorial.control.click"),
            _ => "",
        };

        static string Key(PlayerSettings keys, Binding binding) => Loc.KeyName(keys.Key(binding));

        static string Button(PlayerSettings keys, PadAction action) => Loc.PadName(keys.Button(action), Pad.Style);

        static string Time(float seconds)
        {
            int tenths = (int)MathF.Round(seconds * 10f);
            return string.Create(CultureInfo.InvariantCulture, $"{tenths / 600}:{tenths / 10 % 60:00}.{tenths % 10}");
        }

        void Sounds(TutorialCourse course)
        {
            if (Changed(course.CheckpointTick, ref checkpointSeen))
                sounds.Play(TutorialSounds.Cue.Pop, 0.8f);
            if (Changed(course.TargetTick, ref targetSeen))
                sounds.Play(TutorialSounds.Cue.Ding);
            if (Changed(course.GateTick, ref gateSeen) && !course.Finished)
                sounds.Play(TutorialSounds.Cue.Gate);
            if (Changed(course.FailTick, ref failSeen))
                sounds.Play(TutorialSounds.Cue.Click);
            // The last five seconds tick.
            int second = course.Running ? (course.TicksLeft + 39) / 40 : -1;
            if (second != secondSeen)
            {
                secondSeen = second;
                if (second >= 1 && second <= 5)
                    sounds.Play(TutorialSounds.Cue.Tick);
            }
            if (course.Finished != finishedSeen)
            {
                finishedSeen = course.Finished;
                if (course.Finished)
                {
                    LastSeconds = course.FinishTicks * SimulationSystem.TickSeconds;
                    NewBest = ClientSettings.RecordTutorialBest(LastSeconds);
                    sounds.Play(TutorialSounds.Cue.Fanfare);
                }
            }
        }

        static bool Changed(int now, ref int seen)
        {
            if (now == seen)
                return false;
            seen = now;
            return true;
        }

        public override void Cancel()
        {
            if (overlays != null)
                foreach (MenuOverlay overlay in overlays)
                {
                    hud.Remove(overlay);
                    overlay.Dispose();
                }
            overlays = null;
            sounds?.Dispose();
            sounds = null;
            if (hit != null && Content.IsLoaded(HitMaterialUrl))
                Content.Unload(HitMaterialUrl);
            hit = null;
        }
    }
}
