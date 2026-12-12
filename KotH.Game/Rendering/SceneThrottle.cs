using System;
using System.Diagnostics;
using System.Linq;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Compositing;
using Stride.Rendering.Images;

namespace KotH.Client.Rendering
{
    /// <summary>Draws the scene at most once per <see cref="Interval"/> into its own picture that
    /// every frame draws over the back buffer; the HUD still draws every frame. The main menu runs
    /// so (Luca: map at 30 fps, buttons free); HudRenderer.Of wraps the compositor's scene. An overlay
    /// group (the menu figure) is drawn every frame on top, by its own camera pass.</summary>
    public sealed class SceneThrottle : SceneRendererBase
    {
        /// <summary>The scene renderer it wraps.</summary>
        public ISceneRenderer Child { get; set; }

        /// <summary>Seconds between two scene frames; 0 draws the scene every frame, straight into the back buffer.</summary>
        public double Interval { get; set; }

        /// <summary>How far the scene's picture is darkened (needs Interval &gt; 0): 0 not, 1 hidden, and then
        /// the scene is not drawn at all; the back buffer shows <see cref="Backdrop"/>, the overlay stays.</summary>
        public float BackdropBlack { get; set; }

        /// <summary>What a hidden scene leaves: black, or white for the tutorial's browser page.</summary>
        public Color4 Backdrop { get; set; } = new Color4(0f, 0f, 0f, 1f);

        /// <summary>Both at once: how far the scene is hidden, and behind what.</summary>
        public void SetBackdrop(float amount, Color4 backdrop)
        {
            BackdropBlack = amount;
            Backdrop = backdrop;
        }

        /// <summary>Blurs the scene's picture and the overlay over it (the first start's tutorial question; needs
        /// Interval &gt; 0): halved twice, Gaussian at a quarter of the size, stretched back.</summary>
        public bool Blurred { get; set; }

        bool Hidden => BackdropBlack >= 0.999f && Interval > 0.0;

        Texture color, depth, half, quarter, soft;
        GaussianBlur blur;
        long next;
        bool due;

        // The overlay: one more pass of the scene's camera over one render group only,
        // 4x MSAA into its own picture, blended over the scene's every frame.
        SceneCameraRenderer overlay;
        Texture overlayColor, overlayDepth;

        // Its own stages: sharing the scene's, the last pass collected (4x MSAA, no velocity)
        // set their output for both, and with DLSS the scene drew nothing (black menu).
        RenderStage overlayOpaque, overlayTransparent;
        RenderGroupMask overlayMask;
        bool stagesAdded;

        /// <summary>Draws group every frame by its own pass, and no longer with the scene.</summary>
        public void ShowOverlay(RenderGroup group)
        {
            SceneCameraRenderer main = FindView(Child);
            ForwardRenderer forward = FindForward(main?.Child);
            if (main == null || forward == null)
                return;
            var mask = (RenderGroupMask)(1u << (int)group);
            main.RenderMask &= ~mask;
            overlayMask = mask;
            overlayOpaque ??= new RenderStage("OverlayOpaque", "Main") { SortMode = new StateChangeSortMode() };
            overlayTransparent ??= new RenderStage("OverlayTransparent", "Main") { SortMode = new BackToFrontSortMode() };
            var pass = new ForwardRenderer
            {
                Clear = new ClearRenderer { Color = new Color4(0f, 0f, 0f, 0f) },
                OpaqueRenderStage = overlayOpaque,
                TransparentRenderStage = overlayTransparent,
                LightProbes = false,
                MSAALevel = MultisampleCount.X4,
            };
            pass.ShadowMapRenderStages.AddRange(forward.ShadowMapRenderStages);
            overlay = new SceneCameraRenderer { Camera = main.Camera, RenderMask = mask, Child = pass };
        }

        /// <summary>Ends the overlay pass; its group stays out of the scene's view.</summary>
        public void HideOverlay()
        {
            overlay?.Dispose();
            overlay = null;
            overlayColor?.Dispose();
            overlayDepth?.Dispose();
            overlayColor = overlayDepth = null;
        }

        /// <summary>The game's camera pass, also inside the collection, ResolutionScaler, SceneThrottle and DlssRenderer.</summary>
        public static SceneCameraRenderer FindView(ISceneRenderer renderer) => renderer switch
        {
            SceneCameraRenderer camera => camera,
            ResolutionScaler scaler => FindView(scaler.Child),
            SceneThrottle throttle => FindView(throttle.Child),
            Dlss.DlssRenderer dlss => FindView(dlss.Child),
            SceneRendererCollection collection => Find(collection, FindView),
            _ => null,
        };

        internal static ForwardRenderer FindForward(ISceneRenderer renderer) => renderer switch
        {
            ForwardRenderer forward => forward,
            SceneRendererCollection collection => Find(collection, FindForward),
            _ => null,
        };

        static T Find<T>(SceneRendererCollection collection, System.Func<ISceneRenderer, T> find) where T : class
        {
            foreach (ISceneRenderer child in collection.Children)
                if (find(child) is { } found)
                    return found;
            return null;
        }

        /// <summary>Frees the picture; the next limited frame draws the scene anew.</summary>
        public void Release()
        {
            color?.Dispose();
            depth?.Dispose();
            color = depth = null;
            ReleaseBlur();
        }

        void ReleaseBlur()
        {
            half?.Dispose();
            quarter?.Dispose();
            soft?.Dispose();
            half = quarter = soft = null;
        }

        protected override void CollectCore(RenderContext context)
        {
            // The entity processors are done (transforms, statics into Bepu): the ticks may run now.
            SimulationJob.Start();
            due = true;
            if (Interval > 0.0)
            {
                Viewport viewport = context.ViewportState.Viewport0;
                int width = (int)viewport.Width, height = (int)viewport.Height;
                if (color != null && (color.Width != width || color.Height != height))
                    Release();
                // Due on time or later; behind by more than a frame, it counts on from now.
                long now = Stopwatch.GetTimestamp(), step = (long)(Interval * Stopwatch.Frequency);
                due = color == null || now >= next;
                if (due)
                    next = now - next > step ? now + step : next + step;
            }
            // Hidden, the scene is left out as between two limited frames (the overlay still draws).
            if (Hidden && color != null)
                due = false;
            if (due)
                Child?.Collect(context);
            if (overlay != null)
            {
                AddStages(context.RenderSystem);
                overlay.Collect(context);
            }
        }

        // Once: the stages into the render system, the overlay's group's meshes into them.
        void AddStages(RenderSystem system)
        {
            if (stagesAdded || system.RenderFeatures.OfType<MeshRenderFeature>().FirstOrDefault() is not { } meshes)
                return;
            stagesAdded = true;
            system.RenderStages.Add(overlayOpaque);
            system.RenderStages.Add(overlayTransparent);
            meshes.RenderStageSelectors.Add(new MeshTransparentRenderStageSelector
            {
                RenderGroup = overlayMask,
                OpaqueRenderStage = overlayOpaque,
                TransparentRenderStage = overlayTransparent,
                EffectName = "StrideForwardShadingEffect",
            });
            meshes.PipelineProcessors.Add(new MeshPipelineProcessor { TransparentRenderStage = overlayTransparent });
        }

        protected override void DrawCore(RenderContext context, RenderDrawContext drawContext)
        {
            if (Interval <= 0.0)
            {
                Release();
                if (due)
                    Child?.Draw(drawContext);
                DrawOverlay(drawContext);
                return;
            }

            GraphicsPresenter presenter = drawContext.GraphicsDevice.Presenter;
            Texture back = drawContext.CommandList.RenderTarget ?? presenter.BackBuffer;
            Texture backDepth = drawContext.CommandList.RenderTarget != null ? drawContext.CommandList.DepthStencilBuffer : presenter.DepthStencilBuffer;
            if (color != null && (color.Width != back.Width || color.Height != back.Height || color.ViewFormat != back.ViewFormat))
                Release();
            if (color == null)
            {
                // Same formats as the target, so the compositor's render output still fits;
                // the depth readable like the presenter's, the atmosphere samples it.
                color = Texture.New2D(drawContext.GraphicsDevice, back.Width, back.Height, back.ViewFormat,
                                      TextureFlags.RenderTarget | TextureFlags.ShaderResource);
                if (backDepth != null)
                    depth = Texture.New2D(drawContext.GraphicsDevice, back.Width, back.Height, backDepth.ViewFormat,
                                          backDepth.Flags);
            }

            if (due && Child != null)
                using (drawContext.PushRenderTargetsAndRestore())
                {
                    drawContext.CommandList.SetRenderTargetAndViewport(depth, color);
                    Child.Draw(drawContext);
                }
            drawContext.CommandList.SetRenderTargetAndViewport(backDepth, back);
            if (!Blurred && quarter != null)
                ReleaseBlur();
            float shown = 1f - Math.Clamp(BackdropBlack, 0f, 1f);
            if (Hidden)
                drawContext.CommandList.Clear(back, Backdrop);
            else if (Blurred)
            {
                // Blurred again only when the scene or the figure over it changed.
                DrawBlurred(drawContext, back, backDepth, shown);
                return;
            }
            else
                drawContext.GraphicsContext.DrawTexture(color, new Color4(shown, shown, shown, 1f), BlendStates.Opaque);
            DrawOverlay(drawContext);
        }

        // The scene and the overlay into half the size, a quarter, blurred there and stretched over the back buffer.
        void DrawBlurred(RenderDrawContext drawContext, Texture back, Texture backDepth, float shown)
        {
            int w = Math.Max(1, back.Width / 4), h = Math.Max(1, back.Height / 4);
            if (quarter != null && (quarter.Width != w || quarter.Height != h))
                ReleaseBlur();
            bool fresh = due || overlay != null;
            if (quarter == null)
            {
                const TextureFlags Flags = TextureFlags.RenderTarget | TextureFlags.ShaderResource;
                half = Texture.New2D(drawContext.GraphicsDevice, w * 2, h * 2, back.ViewFormat, Flags);
                quarter = Texture.New2D(drawContext.GraphicsDevice, w, h, back.ViewFormat, Flags);
                soft = Texture.New2D(drawContext.GraphicsDevice, w, h, back.ViewFormat, Flags);
                fresh = true;
            }
            blur ??= ToLoadAndUnload(new GaussianBlur { Radius = 12 });

            CommandList list = drawContext.CommandList;
            if (fresh)
            {
                bool figure = RenderOverlay(drawContext);
                list.SetRenderTargetAndViewport(null, half);
                drawContext.GraphicsContext.DrawTexture(color, BlendStates.Opaque);
                if (figure)
                    drawContext.GraphicsContext.DrawTexture(overlayColor, BlendStates.AlphaBlend);
                list.SetRenderTargetAndViewport(null, quarter);
                drawContext.GraphicsContext.DrawTexture(half, BlendStates.Opaque);
                blur.SetInput(quarter);
                blur.SetOutput(soft);
                blur.Draw(drawContext);
            }
            list.SetRenderTargetAndViewport(backDepth, back);
            drawContext.GraphicsContext.DrawTexture(soft, new Color4(shown, shown, shown, 1f), BlendStates.Opaque);
        }

        // Cleared transparent and resolved, so the picture is premultiplied: edges blend soft.
        void DrawOverlay(RenderDrawContext drawContext)
        {
            if (RenderOverlay(drawContext))
                drawContext.GraphicsContext.DrawTexture(overlayColor, BlendStates.AlphaBlend);
        }

        // The overlay's pass into its own picture; the back buffer is the target again after. False without one.
        bool RenderOverlay(RenderDrawContext drawContext)
        {
            if (overlay == null)
                return false;
            GraphicsPresenter presenter = drawContext.GraphicsDevice.Presenter;
            Texture back = drawContext.CommandList.RenderTarget ?? presenter.BackBuffer;
            Texture backDepth = drawContext.CommandList.RenderTarget != null ? drawContext.CommandList.DepthStencilBuffer : presenter.DepthStencilBuffer;
            if (overlayColor != null && (overlayColor.Width != back.Width || overlayColor.Height != back.Height))
            {
                overlayColor.Dispose();
                overlayDepth?.Dispose();
                overlayColor = overlayDepth = null;
            }
            if (overlayColor == null)
            {
                overlayColor = Texture.New2D(drawContext.GraphicsDevice, back.Width, back.Height, back.ViewFormat,
                                             TextureFlags.RenderTarget | TextureFlags.ShaderResource);
                overlayDepth = Texture.New2D(drawContext.GraphicsDevice, back.Width, back.Height,
                                             PixelFormat.D24_UNorm_S8_UInt, TextureFlags.DepthStencil);
            }
            using (drawContext.PushRenderTargetsAndRestore())
            {
                drawContext.CommandList.SetRenderTargetAndViewport(overlayDepth, overlayColor);
                overlay.Draw(drawContext);
            }
            drawContext.CommandList.SetRenderTargetAndViewport(backDepth, back);
            return true;
        }

        protected override void Destroy()
        {
            Release();
            HideOverlay();
            base.Destroy();
        }
    }
}
