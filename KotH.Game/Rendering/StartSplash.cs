using System;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Core.Serialization.Contents;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Rendering.Compositing;

namespace KotH.Client.Rendering
{
    /// <summary>Stride's splash screen as SceneSystem 4.4.3 draws it, 25 % faster (Luca), after the studio intro and
    /// timed from its own start; the scene loads on the main thread while it is held (SceneSystem's workers race the
    /// first resize: vkDeviceWaitIdle without the queue lock) and runs at once, so the menu map loads behind the still
    /// logo, which goes once Ready (the map is in) or after 8 s. SceneSystem itself gets no splash.</summary>
    public sealed class StartSplash
    {
        // SceneSystem's constants (1 s, 4 s, 1 s) times 0.8: the colour alone before the logo, the least time on
        // screen, each fade.
        const double IntroSeconds = 0.8, LeastSeconds = 3.2;
        const float FadeSeconds = 0.8f;
        // The fade out after Esc; the longest the logo waits for Ready (a first start after a driver update bakes long).
        const float SkipFadeSeconds = 0.3f;
        const double LongestSeconds = 8.0;

        enum Stage { Intro, FadingIn, Showing, FadingOut, Done }

        readonly string logoUrl, sceneUrl, compositorUrl;
        readonly Color4 color;
        Texture logo;
        Stage stage;
        double fade, age;
        float outSeconds = FadeSeconds;
        bool held, loaded, skipped, doneMarked;

        StartSplash(string logoUrl, Color4 color, string sceneUrl, string compositorUrl)
        {
            this.logoUrl = logoUrl;
            this.color = color;
            this.sceneUrl = sceneUrl;
            this.compositorUrl = compositorUrl;
        }

        /// <summary>Before the scene system loads (PrepareContext): takes its first scene and compositor, which
        /// this loads instead. Null without a splash URL or a first scene, and nothing changes.</summary>
        public static StartSplash Take(SceneSystem system, string url)
        {
            if (url == null || system.InitialSceneUrl == null)
                return null;
            var splash = new StartSplash(url, system.SplashScreenColor, system.InitialSceneUrl, system.InitialGraphicsCompositorUrl);
            system.InitialSceneUrl = null;
            system.InitialGraphicsCompositorUrl = null;
            return splash;
        }

        public bool Done => stage == Stage.Done && loaded;

        /// <summary>Set before each Update: the menu map is loaded, so the logo may go.</summary>
        public bool Ready { get; set; }

        /// <summary>Esc: the scene loads at once and the logo goes in a short fade (straight on from the bare colour).</summary>
        public void Skip(Action<string> mark)
        {
            if (skipped || stage == Stage.Done)
                return;
            skipped = true;
            mark("splash skipped");
        }

        /// <summary>Before the frame: the logo first (straight on without one), then the scene, loaded and handed to
        /// the scene system once the logo has been on screen a frame.</summary>
        public void Update(SceneSystem system, Action<string> mark)
        {
            var content = system.Services.GetSafeServiceAs<ContentManager>();
            if (logo == null && stage != Stage.Done)
            {
                if (content.Exists(logoUrl))
                    logo = content.Load<Texture>(logoUrl, ContentManagerLoaderSettings.StreamingDisabled);
                else
                    stage = Stage.Done;
            }
            if (!loaded && (stage == Stage.Showing && held || stage == Stage.Done || skipped))
            {
                loaded = true;
                Scene scene = content.Load<Scene>(sceneUrl);
                if (compositorUrl != null && content.Exists(compositorUrl))
                    system.GraphicsCompositor = content.Load<GraphicsCompositor>(compositorUrl);
                SceneInstance empty = system.SceneInstance;
                system.SceneInstance = new SceneInstance(system.Services, scene);
                empty?.Dispose();
                mark("scene loaded");
            }
            if (Done && !doneMarked)
            {
                doneMarked = true;
                mark("splash done");
            }
        }

        /// <summary>After the scene system's draw, as SceneSystem.Draw ends with it.</summary>
        public void Draw(Game game, GameTime time)
        {
            CommandList list = game.GraphicsContext.CommandList;
            age += time.Elapsed.TotalSeconds;
            if (skipped && loaded && stage < Stage.FadingOut)
            {
                // From the logo as far as it has faded in.
                float shown = stage == Stage.FadingIn ? MathUtil.SmoothStep((float)fade / FadeSeconds) : 1f;
                stage = stage == Stage.Intro ? Stage.Done : Stage.FadingOut;
                outSeconds = SkipFadeSeconds;
                fade = (1f - shown) * outSeconds;
            }
            switch (stage)
            {
                case Stage.Intro:
                    list.Clear(list.RenderTarget, color);
                    if (age > IntroSeconds)
                    {
                        stage = Stage.FadingIn;
                        fade = 0.0;
                    }
                    break;
                case Stage.FadingIn:
                {
                    float shown = MathUtil.SmoothStep((float)fade / FadeSeconds);
                    if (shown >= 1f)
                        stage = Stage.Showing;
                    fade += time.Elapsed.TotalSeconds;
                    Render(game, Color4.White * shown, BlendStates.AlphaBlend);
                    break;
                }
                case Stage.Showing:
                    Render(game, Color4.White, BlendStates.Default);
                    held = true;
                    if (age > LeastSeconds && loaded && (Ready || age > LongestSeconds))
                    {
                        stage = Stage.FadingOut;
                        fade = 0.0;
                    }
                    break;
                case Stage.FadingOut:
                {
                    float shown = 1f - MathUtil.SmoothStep((float)fade / outSeconds);
                    if (shown <= 0f)
                        stage = Stage.Done;
                    fade += time.Elapsed.TotalSeconds;
                    Render(game, Color4.White * shown, BlendStates.AlphaBlend);
                    break;
                }
            }
        }

        // SceneSystem.RenderSplashScreen: the colour, then the logo in the middle square of the target.
        void Render(Game game, Color4 tint, BlendStateDescription blend)
        {
            CommandList list = game.GraphicsContext.CommandList;
            Texture target = list.RenderTarget;
            list.Clear(target, color);
            int width = target.Width, height = target.Height, side = Math.Min(width, height);
            Viewport before = list.Viewport;
            var square = new Viewport((width - side) / 2, (height - side) / 2, side, side);
            list.SetViewport(ref square);
            game.GraphicsContext.DrawTexture(logo, tint, blend);
            list.SetViewport(ref before);
        }
    }
}
