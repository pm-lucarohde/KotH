using System;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Core.Serialization.Contents;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Media;
using Stride.Video;

namespace KotH.Client.Rendering
{
    /// <summary>The studio's intro, first at the start (Stride's splash follows): AstroSphere.mp4 (Tools/intro) over
    /// the whole screen on black, played by Stride.Video in the empty start scene into a texture of its own; Esc ends
    /// it with a short fade. Nothing loads under it; the load screen and the music wait (LoadScreen.Behind,
    /// MusicPlayer.Held).</summary>
    public sealed class StudioIntro
    {
        public const string Url = "Intro/AstroSphereIntro";
        // The size Tools/intro/build.sh encodes: the decoder writes its pictures into a texture of exactly this.
        const int Width = 2560, Height = 1440;
        // Seconds of the fade after Esc, and of waiting for a first picture before giving up.
        const double SkipSeconds = 0.3, FirstFrameSeconds = 3.0;

        readonly SceneSystem system;
        readonly Entity entity;
        readonly VideoComponent video;
        readonly Texture target;
        double age, skipAge = -1.0;
        bool playing;

        StudioIntro(SceneSystem system, Video source, Texture target)
        {
            this.system = system;
            this.target = target;
            video = new VideoComponent { Source = source, Target = target, PlayAudio = false };
            entity = new Entity("Studio intro") { video };
            system.SceneInstance.RootScene.Entities.Add(entity);
            video.Instance.Play();
        }

        /// <summary>Starts it in the scene the splash handed over; null (and nothing changes) without the video.</summary>
        public static StudioIntro Start(SceneSystem system)
        {
            var content = system.Services.GetSafeServiceAs<ContentManager>();
            if (system.SceneInstance?.RootScene == null || !content.Exists(Url))
                return null;
            var device = system.Services.GetSafeServiceAs<IGraphicsDeviceService>().GraphicsDevice;
            var target = Texture.New2D(device, Width, Height, PixelFormat.R8G8B8A8_UNorm_SRgb, TextureFlags.ShaderResource);
            return new StudioIntro(system, content.Load<Video>(Url), target);
        }

        public bool Done { get; private set; }

        /// <summary>Esc: a short fade, then done.</summary>
        public void Skip()
        {
            if (skipAge < 0.0)
                skipAge = age;
        }

        /// <summary>Once per frame before the scene: ends with the video, the fade after Esc, or without a picture.</summary>
        public void Update(double seconds, Action<string> mark)
        {
            age += seconds;
            PlayState state = video.Instance?.PlayState ?? PlayState.Stopped;
            playing |= state == PlayState.Playing && video.Instance.FramesPresented > 0;
            bool ended = playing && state == PlayState.Stopped;
            bool skipped = skipAge >= 0.0 && age - skipAge >= SkipSeconds;
            bool stuck = !playing && age >= FirstFrameSeconds;
            if (!ended && !skipped && !stuck)
                return;
            mark(skipped ? "intro skipped" : stuck ? "intro shows no picture, left out" : "intro ends");
            system.SceneInstance?.RootScene?.Entities.Remove(entity);
            target.Dispose();
            Done = true;
        }

        /// <summary>After the scene system's draw: black, the video fitted in, darker through the fade after Esc.</summary>
        public void Draw(Game game)
        {
            if (Done)
                return;
            CommandList list = game.GraphicsContext.CommandList;
            Texture back = list.RenderTarget;
            list.Clear(back, Color4.Black);
            if (!playing)
                return;
            float shown = skipAge < 0.0 ? 1f : 1f - MathUtil.SmoothStep((float)Math.Min(1.0, (age - skipAge) / SkipSeconds));
            float scale = Math.Min((float)back.Width / target.Width, (float)back.Height / target.Height);
            int width = (int)(target.Width * scale), height = (int)(target.Height * scale);
            Viewport before = list.Viewport;
            var fitted = new Viewport((back.Width - width) / 2, (back.Height - height) / 2, width, height);
            list.SetViewport(ref fitted);
            game.GraphicsContext.DrawTexture(target, new Color4(shown, shown, shown, 1f), BlendStates.Opaque);
            list.SetViewport(ref before);
        }
    }
}
