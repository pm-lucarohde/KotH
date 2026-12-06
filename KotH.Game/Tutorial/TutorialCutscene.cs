using System;
using KotH.Client.Gamepad;
using KotH.Client.Hud;
using KotH.Client.Localization;
using KotH.Client.Menu;
using KotH.Client.Player;
using KotH.Client.Rendering;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Input;

namespace KotH.Client.Tutorial
{
    /// <summary>The tutorial's cutscene over the menu's Mount Destiny: the search page, Json on black with
    /// the red arrow and his story in bubbles, a flight past the summit, black again, then
    /// <see cref="Finished"/> (GameRoot loads the course). Esc, pad B or Skip end it at any point.</summary>
    [DataContract("KotH.TutorialCutscene")]
    public sealed class TutorialCutscene : SyncScript
    {
        /// <summary>The menu's flying camera, aimed by hand in the flight past the summit.</summary>
        [DataMemberIgnore] public MenuCamera Flight { get; set; }

        /// <summary>The menu's figure, dressed as Json; it hangs from the camera.</summary>
        [DataMemberIgnore] public Entity Figure { get; set; }

        [DataMemberIgnore] public PlayerVisualSystem Visuals { get; set; }

        /// <summary>The end, skipped or played out; called once.</summary>
        [DataMemberIgnore] public Action Finished { get; set; }

        enum Act { Dim, Doogle, Json, ToFlight, Flight, ToBlack, Closing, Done }

        // Json beside the bubble: his origin (about his waist) left of and below the camera's axis, so far ahead.
        static readonly Vector3 JsonAt = new Vector3(-0.95f, -0.3f, -3.3f);
        const float JsonTurn = -15f, FieldOfView = 50f;

        // Bubbles 1-7 on black, 8 in the flight, 9 and 10 on black again.
        const int Bubbles = 10, FlightBubble = 8;

        // The flight: round the summit (zone at 130.5 m) at this angular speed, closing in and sinking over
        // FlightSeconds, looking below it so the peak stands in the upper part of the picture.
        static readonly Vector3 Summit = new Vector3(0f, 100f, 0f);
        const float FlightFrom = -40.6f, FlightSpeed = 6f, FlightSeconds = 14f;
        const float RadiusFrom = 150f, RadiusTo = 115f, HeightFrom = 132f, HeightTo = 122f, FlightFov = 45f;

        const float DimSeconds = 0.4f, ToFlightSeconds = 0.8f, ToBlackSeconds = 0.9f, MinBubbleSeconds = 0.3f;

        HudRenderer hud;
        SceneThrottle throttle;
        TutorialSounds sounds;
        DoogleView doogle;
        CutsceneOverlayView talk;
        MenuOverlay page, pointerPart, arrow, bubble, skip;
        MenuOverlay[] overlays, pointed;
        readonly OverlayPointer pointer = new OverlayPointer();
        Act act;
        float clock, actClock, bubbleClock, flightClock;
        int line;
        bool finished, skipWanted, mouseWanted, padShown;
        Vector3 figureHome;
        Quaternion figureTurn;

        // The search page's script, in seconds from its start.
        string query, shownQuery = "";
        float[] keyAt;
        int typed, lastKey;
        float searchAt, resultsAt, videoAt;
        Vector2 pointerFrom, pointerTo;
        float glideFrom, glideSeconds;
        const float RestX = 1300f, RestY = 780f;
        readonly Random jitter = new Random(5);

        public override void Start()
        {
            hud = HudRenderer.Of(this);
            throttle = Services.GetService<SceneThrottle>();
            sounds = new TutorialSounds(Content);
            MenuOverlay.Start<MenuApp>();

            doogle = new DoogleView();
            var (pagePart, pointerShape) = doogle.TakeParts();
            page = new MenuOverlay(pagePart, MenuOverlay.Corner.TopCenter, 0f, 0f) { Visible = false };
            // The pointer's tip at the page's top left; Shift moves it in screen pixels.
            pointerPart = new MenuOverlay(pointerShape, MenuOverlay.Corner.TopCenter, -(1920f - 40f) / 2f, 0f) { Visible = false };

            talk = new CutsceneOverlayView();
            talk.Skipped += () => skipWanted = true;
            var (arrowPart, bubblePart, skipPart) = talk.TakeParts();
            float arrowX = JsonAt.X / (-JsonAt.Z * MathF.Tan(MathUtil.DegreesToRadians(FieldOfView) * 0.5f)) * 540f;
            // The tip short of the cap's upper left (Json's middle at arrowX, the cap's top about 350 down).
            arrow = new MenuOverlay(arrowPart, MenuOverlay.Corner.TopCenter, arrowX - 180f, 136f) { Visible = false };
            bubble = new MenuOverlay(bubblePart, MenuOverlay.Corner.TopCenter, 430f, 220f) { Visible = false };
            skip = new MenuOverlay(skipPart, MenuOverlay.Corner.BottomRight, 20f, 10f) { Visible = false };
            overlays = new[] { page, pointerPart, arrow, bubble, skip };
            pointed = new[] { skip };
            foreach (MenuOverlay overlay in overlays)
                hud.Add(overlay);

            if (Figure != null)
            {
                figureHome = Figure.Transform.Position;
                figureTurn = Figure.Transform.Rotation;
                ShowFigure(false);
            }
            if (throttle != null)
            {
                // Every frame through the throttle's picture, so it can be darkened.
                throttle.Interval = 1e-4;
                throttle.Backdrop = new Color4(0f, 0f, 0f, 1f);
            }
            Game.IsMouseVisible = false;
            query = Loc.T("tutorial.doogle.query");
            Loc.Changed += OnLanguageChanged;
            // Test aid: KOTH_SHOT_TUTORIAL=bubble:N starts at bubble N (8 in the flight).
            string shot = Environment.GetEnvironmentVariable("KOTH_SHOT_TUTORIAL");
            if (shot != null && shot.StartsWith("bubble:", StringComparison.Ordinal) && int.TryParse(shot[7..], out int n) && n is >= 1 and <= Bubbles)
            {
                Begin(n == FlightBubble ? Act.ToFlight : n < FlightBubble ? Act.Json : Act.Closing);
                if (n != FlightBubble)
                    Say(n);
                return;
            }
            Begin(Act.Dim);
        }

        void Begin(Act next)
        {
            act = next;
            actClock = 0f;
            switch (next)
            {
                case Act.Doogle:
                    throttle?.SetBackdrop(1f, new Color4(1f, 1f, 1f, 1f));
                    doogle.Reset();
                    page.Visible = pointerPart.Visible = true;
                    skip.Visible = true;
                    PlanTyping();
                    break;
                case Act.Json:
                case Act.Closing:
                    throttle?.SetBackdrop(1f, new Color4(0f, 0f, 0f, 1f));
                    page.Visible = pointerPart.Visible = false;
                    mouseWanted = true;
                    if (Flight != null)
                        Flight.Scripted = false;
                    ShowFigure(true);
                    Say(next == Act.Json ? 1 : FlightBubble + 1);
                    break;
                case Act.ToFlight:
                    ShowFigure(false);
                    arrow.Visible = bubble.Visible = false;
                    if (Flight != null)
                        Flight.Scripted = true;
                    flightClock = 0f;
                    AimFlight(0f);
                    break;
                case Act.Flight:
                    Say(FlightBubble);
                    break;
                case Act.ToBlack:
                    bubble.Visible = false;
                    break;
                case Act.Done:
                    End();
                    break;
            }
        }

        public override void Update()
        {
            if (finished)
                return;
            float dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
            clock += dt;
            actClock += dt;
            bubbleClock += dt;
            Vector2 screen = ResolutionScaler.ScreenSize(GraphicsDevice.Presenter.BackBuffer);
            foreach (MenuOverlay overlay in overlays)
                overlay.Place(screen);
            float scale = screen.Y / (float)MenuOverlay.DesignHeight;

            // With the pad in hand no pointer, and the hints name its buttons (Luca).
            if (Pad.Active != padShown)
            {
                padShown = Pad.Active;
                talk.ApplyLanguage(padShown);
            }
            if (Game.IsMouseVisible != (mouseWanted && !padShown))
            {
                Game.IsMouseVisible = mouseWanted && !padShown;
                pointer.Reset();
            }
            if (Game.IsMouseVisible)
                pointer.Update(Input, screen, pointed);
            bool overSkip = skip.Visible && Input.HasMouse && skip.Contains(Input.MousePosition * screen);
            if (skipWanted || KeyPresses.Pressed(Input, Keys.Escape) || Pad.Pressed(PadButton.B))
            {
                End();
                return;
            }
            bool next = KeyPresses.Pressed(Input, Keys.Space) || KeyPresses.Pressed(Input, Keys.Enter)
                        || Pad.Pressed(PadButton.A) || Input.IsMouseButtonPressed(MouseButton.Left) && !overSkip;

            switch (act)
            {
                case Act.Dim:
                    throttle?.SetBackdrop(Math.Min(1f, actClock / DimSeconds), new Color4(0f, 0f, 0f, 1f));
                    if (actClock >= DimSeconds)
                        Begin(Act.Doogle);
                    break;
                case Act.Doogle:
                    PlayDoogle(scale);
                    break;
                case Act.Json:
                case Act.Closing:
                    arrow.Zoom = 1f + 0.16f * MathF.Sin(clock * 5.2f);
                    if (next && bubbleClock >= MinBubbleSeconds)
                    {
                        if (act == Act.Json && line == FlightBubble - 1)
                            Begin(Act.ToFlight);
                        else if (act == Act.Closing && line == Bubbles)
                            Begin(Act.Done);
                        else
                            Say(line + 1);
                    }
                    break;
                case Act.ToFlight:
                    flightClock += dt;
                    AimFlight(flightClock);
                    throttle?.SetBackdrop(1f - Math.Min(1f, actClock / ToFlightSeconds), new Color4(0f, 0f, 0f, 1f));
                    if (actClock >= ToFlightSeconds)
                        Begin(Act.Flight);
                    break;
                case Act.Flight:
                    flightClock += dt;
                    AimFlight(flightClock);
                    if (next && bubbleClock >= MinBubbleSeconds)
                        Begin(Act.ToBlack);
                    break;
                case Act.ToBlack:
                    flightClock += dt;
                    AimFlight(flightClock);
                    throttle?.SetBackdrop(Math.Min(1f, actClock / ToBlackSeconds), new Color4(0f, 0f, 0f, 1f));
                    if (actClock >= ToBlackSeconds)
                        Begin(Act.Closing);
                    break;
            }

            MenuOverlay.Tick(Game.UpdateTime.FrameCount);
            foreach (MenuOverlay overlay in overlays)
                overlay.Upload(Game.GraphicsContext.CommandList);
        }

        // The bubble with line n: Json's (tail, beside him) or the narrator's in the flight (bottom middle).
        void Say(int n)
        {
            line = n;
            bubbleClock = 0f;
            bool json = n != FlightBubble;
            talk.Say(Loc.T("tutorial.bubble." + n), json);
            arrow.Visible = json;
            bubble.Visible = true;
            skip.Visible = true;
            float scale = Rendering.ResolutionScaler.ScreenSize(GraphicsDevice.Presenter.BackBuffer).Y / (float)MenuOverlay.DesignHeight;
            bubble.Shift = json ? Vector2.Zero : new Vector2(-430f - 30f, 1080f - 460f - 20f - 220f) * scale;
            sounds.Play(TutorialSounds.Cue.Pop);
        }

        // The search page: typing, the pointer to the search key and a click, the results,
        // the pointer to the video and a click, then black.
        void PlanTyping()
        {
            keyAt = new float[query.Length];
            float at = 0.9f;
            for (int i = 0; i < query.Length; i++)
            {
                at += 0.055f + 0.03f * (float)jitter.NextDouble() + (query[i] == ' ' ? 0.03f : 0f);
                keyAt[i] = at;
            }
            typed = 0;
            shownQuery = "";
            searchAt = at + 0.35f + 0.7f;
            resultsAt = searchAt + 0.45f;
            videoAt = resultsAt + 2.2f + 0.8f;
            Glide(new Vector2(RestX, RestY), new Vector2(RestX, RestY), 0f, 0f);
        }

        void PlayDoogle(float scale)
        {
            float t = actClock;
            while (typed < keyAt.Length && t >= keyAt[typed])
            {
                typed++;
                shownQuery = query[..typed];
                // Any of the six recorded keys but the last one, a little louder or softer each time
                lastKey = (lastKey + 1 + jitter.Next(TutorialSounds.KeyCount - 1)) % TutorialSounds.KeyCount;
                sounds.Play(TutorialSounds.Cue.Key1 + lastKey, 0.85f + 0.3f * (float)jitter.NextDouble());
            }
            bool typing = typed < keyAt.Length;
            doogle.Typed(shownQuery, typing || ((int)(t / 0.53f) & 1) == 0);

            float done = keyAt.Length > 0 ? keyAt[^1] : 0f;
            if (t >= done + 0.35f && glideSeconds == 0f && t < resultsAt)
                Glide(new Vector2(RestX, RestY), ToVector(doogle.SearchAt), t, 0.7f);
            bool atKey = t >= searchAt - 0.05f && t < resultsAt;
            doogle.Press(atKey, t >= searchAt && t < searchAt + 0.14f);
            if (Crossed(t, searchAt))
                sounds.Play(TutorialSounds.Cue.Click);
            if (Crossed(t, resultsAt))
                doogle.ShowResults();
            if (Crossed(t, videoAt - 0.8f))
                Glide(pointerTo, ToVector(doogle.VideoAt), t, 0.8f);
            doogle.HoverVideo(t >= videoAt - 0.05f);
            if (Crossed(t, videoAt + 0.35f))
                sounds.Play(TutorialSounds.Cue.Click);
            if (t >= videoAt + 0.6f)
            {
                Begin(Act.Json);
                return;
            }

            float k = glideSeconds > 0f ? Math.Clamp((t - glideFrom) / glideSeconds, 0f, 1f) : 1f;
            k = k * k * (3f - 2f * k);
            Vector2 at = Vector2.Lerp(pointerFrom, pointerTo, k);
            pointerPart.Shift = at * scale;
        }

        bool Crossed(float t, float mark) => t >= mark && t - (float)Game.UpdateTime.Elapsed.TotalSeconds < mark;

        void Glide(Vector2 from, Vector2 to, float at, float seconds)
            => (pointerFrom, pointerTo, glideFrom, glideSeconds) = (from, to, at, seconds);

        static Vector2 ToVector(Avalonia.Point p) => new Vector2((float)p.X, (float)p.Y);

        // Round the summit from FlightFrom, closing in and sinking over FlightSeconds, then on at the same pace.
        void AimFlight(float t)
        {
            if (Flight == null)
                return;
            float k = Math.Min(1f, t / FlightSeconds);
            float a = MathUtil.DegreesToRadians(FlightFrom + FlightSpeed * t);
            float r = MathUtil.Lerp(RadiusFrom, RadiusTo, k), h = MathUtil.Lerp(HeightFrom, HeightTo, k);
            Flight.Aim(new Vector3(r * MathF.Sin(a), h, r * MathF.Cos(a)), Summit, FlightFov);
        }

        void ShowFigure(bool shown)
        {
            if (Figure == null)
                return;
            if (shown)
            {
                Figure.Transform.Position = JsonAt;
                Visuals?.MoveShowcase(Figure, JsonAt);
                Figure.Transform.Rotation = Quaternion.RotationY(MathUtil.Pi - MathUtil.DegreesToRadians(JsonTurn));
            }
            foreach (ModelComponent model in Figure.GetAll<ModelComponent>())
                model.Enabled = shown;
            foreach (Entity child in Figure.GetChildren())
            {
                foreach (ModelComponent model in child.GetAll<ModelComponent>())
                    model.Enabled = shown;
                foreach (LightComponent light in child.GetAll<LightComponent>())
                    light.Enabled = shown;
            }
        }

        void End()
        {
            if (finished)
                return;
            finished = true;
            Finished?.Invoke();
        }

        void OnLanguageChanged()
        {
            doogle.ApplyLanguage();
            talk.ApplyLanguage(padShown);
        }

        public override void Cancel()
        {
            Loc.Changed -= OnLanguageChanged;
            if (Flight != null)
                Flight.Scripted = false;
            if (Figure != null)
            {
                ShowFigure(true);
                Figure.Transform.Rotation = figureTurn;
                Visuals?.MoveShowcase(Figure, figureHome);
            }
            if (throttle != null)
            {
                throttle.SetBackdrop(0f, new Color4(0f, 0f, 0f, 1f));
                throttle.Interval = 0.0;
                throttle.Release();
            }
            pointer.Reset();
            if (overlays != null)
                foreach (MenuOverlay overlay in overlays)
                {
                    hud.Remove(overlay);
                    overlay.Dispose();
                }
            overlays = null;
            sounds?.Dispose();
            sounds = null;
        }
    }
}
