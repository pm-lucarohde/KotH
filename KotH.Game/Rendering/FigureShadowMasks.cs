using System;
using System.Collections.Generic;
using System.Linq;
using Stride.Core.Diagnostics;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Compositing;
using Stride.Rendering.ComputeEffect;
using Stride.Rendering.Shadows;
using Buffer = Stride.Graphics.Buffer;

namespace KotH.Client.Rendering
{
    /// <summary>Draws the moving casters' sun shadow from their tiles (FigureShadowMaskCS.sdsl) into a mask
    /// per camera view via compute shaders at the start of the opaque stage after the depth prepass;
    /// CascadeShadowReceiver reads it per pixel. First a 2-dispatch compute pyramid over the sheet.</summary>
    public sealed class FigureShadowMasks : RootRenderFeature
    {
        static readonly Logger Log = GlobalLogger.GetLogger("FigureShadowMasks");
        static readonly ValueParameterKey<Int2> ScreenSize = ParameterKeys.NewValue<Int2>(default, "FigureShadowMaskCS.ScreenSize");
        static readonly ValueParameterKey<Int2> DepthSize = ParameterKeys.NewValue<Int2>(default, "FigureShadowMaskCS.DepthSize");
        static readonly ValueParameterKey<Vector2> InvDepthSize = ParameterKeys.NewValue<Vector2>(default, "FigureShadowMaskCS.InvDepthSize");
        static readonly ValueParameterKey<Int2> TilesSize = ParameterKeys.NewValue<Int2>(default, "FigureShadowMaskCS.TilesSize");
        static readonly ValueParameterKey<Matrix> ClipToRay = ParameterKeys.NewValue<Matrix>(default, "FigureShadowMaskCS.ClipToRay");
        static readonly ValueParameterKey<Matrix> WorldToClip = ParameterKeys.NewValue<Matrix>(default, "FigureShadowMaskCS.WorldToClip");
        static readonly ValueParameterKey<Vector2> NearFar = ParameterKeys.NewValue<Vector2>(default, "FigureShadowMaskCS.NearFar");
        static readonly ValueParameterKey<Vector3> Eye = ParameterKeys.NewValue<Vector3>(default, "FigureShadowMaskCS.Eye");
        static readonly ValueParameterKey<int> TileCount = ParameterKeys.NewValue<int>(0, "FigureShadowMaskCS.TileCount");
        static readonly ValueParameterKey<Matrix> WorldToTile = ParameterKeys.NewValue<Matrix>(default, "FigureShadowMaskCS.WorldToTile");
        static readonly ValueParameterKey<Vector4> TileRects = ParameterKeys.NewValue<Vector4>(default, "FigureShadowMaskCS.TileRects");
        static readonly ValueParameterKey<Vector4> TileScreens = ParameterKeys.NewValue<Vector4>(default, "FigureShadowMaskCS.TileScreens");
        static readonly ValueParameterKey<Vector4> TileScales = ParameterKeys.NewValue<Vector4>(default, "FigureShadowMaskCS.TileScales");
        static readonly ValueParameterKey<float> DepthBias = ParameterKeys.NewValue<float>(default, "FigureShadowMaskCS.DepthBias");
        static readonly ValueParameterKey<float> OffsetScale = ParameterKeys.NewValue<float>(default, "FigureShadowMaskCS.OffsetScale");
        static readonly ValueParameterKey<float> SunTangent = ParameterKeys.NewValue<float>(default, "FigureShadowMaskCS.SunTangent");
        static readonly ValueParameterKey<float> Throw = ParameterKeys.NewValue<float>(default, "FigureShadowMaskCS.Throw");
        static readonly ValueParameterKey<float> PixelScale = ParameterKeys.NewValue<float>(default, "FigureShadowMaskCS.PixelScale");
        static readonly ValueParameterKey<Vector2> ShadowMapSize = ParameterKeys.NewValue<Vector2>(default, "FigureShadowMaskCS.ShadowMapSize");
        static readonly ValueParameterKey<Vector2> ShadowMapTexelSize = ParameterKeys.NewValue<Vector2>(default, "FigureShadowMaskCS.ShadowMapTexelSize");
        static readonly ValueParameterKey<Vector2> SheetAt = ParameterKeys.NewValue<Vector2>(default, "FigureShadowMaskCS.SheetAt");
        static readonly ValueParameterKey<Vector4> PyramidLevels = ParameterKeys.NewValue<Vector4>(default, "FigureShadowMaskCS.PyramidLevels");
        static readonly ObjectParameterKey<Texture> DepthMap = ParameterKeys.NewObject<Texture>(null, "FigureShadowMaskCS.DepthMap");
        static readonly ObjectParameterKey<Texture> ShadowMap = ParameterKeys.NewObject<Texture>(null, "FigureShadowMaskCS.ShadowMap");
        static readonly ObjectParameterKey<Texture> PyramidEven = ParameterKeys.NewObject<Texture>(null, "FigureShadowMaskCS.PyramidEven");
        static readonly ObjectParameterKey<Texture> PyramidOdd = ParameterKeys.NewObject<Texture>(null, "FigureShadowMaskCS.PyramidOdd");
        static readonly ObjectParameterKey<Texture> MaskOut = ParameterKeys.NewObject<Texture>(null, "FigureShadowMaskCS.MaskOut");
        static readonly ObjectParameterKey<Buffer> TileActiveOut = ParameterKeys.NewObject<Buffer>(null, "FigureShadowMaskCS.TileActive");

        static readonly ValueParameterKey<Vector2> Pyr0SheetAt = ParameterKeys.NewValue<Vector2>(default, "FigureShadowPyramid0CS.SheetAt");
        static readonly ValueParameterKey<Vector2> Pyr0TexelSize = ParameterKeys.NewValue<Vector2>(default, "FigureShadowPyramid0CS.ShadowMapTexelSize");
        static readonly ValueParameterKey<Int4> Pyr0LevelInfo = ParameterKeys.NewValue<Int4>(default, "FigureShadowPyramid0CS.LevelInfo");
        static readonly ObjectParameterKey<Texture> Pyr0ShadowMap = ParameterKeys.NewObject<Texture>(null, "FigureShadowPyramid0CS.ShadowMap");
        static readonly ObjectParameterKey<Texture> Pyr0EvenOut = ParameterKeys.NewObject<Texture>(null, "FigureShadowPyramid0CS.EvenOut");
        static readonly ObjectParameterKey<Texture> Pyr0OddOut = ParameterKeys.NewObject<Texture>(null, "FigureShadowPyramid0CS.OddOut");
        static readonly ObjectParameterKey<Texture> Pyr0Level4Out = ParameterKeys.NewObject<Texture>(null, "FigureShadowPyramid0CS.Level4Out");

        static readonly ValueParameterKey<Int2> Pyr1Level4Used = ParameterKeys.NewValue<Int2>(default, "FigureShadowPyramid1CS.Level4Used");
        static readonly ValueParameterKey<Int4> Pyr1LevelInfo = ParameterKeys.NewValue<Int4>(default, "FigureShadowPyramid1CS.LevelInfo");
        static readonly ObjectParameterKey<Texture> Pyr1Level4In = ParameterKeys.NewObject<Texture>(null, "FigureShadowPyramid1CS.Level4In");
        static readonly ObjectParameterKey<Texture> Pyr1EvenOut = ParameterKeys.NewObject<Texture>(null, "FigureShadowPyramid1CS.EvenOut");
        static readonly ObjectParameterKey<Texture> Pyr1OddOut = ParameterKeys.NewObject<Texture>(null, "FigureShadowPyramid1CS.OddOut");

        static readonly ValueParameterKey<Int2> BlurScreenSize = ParameterKeys.NewValue<Int2>(default, "FigureShadowBlurCS.ScreenSize");
        static readonly ValueParameterKey<Int2> BlurDepthSize = ParameterKeys.NewValue<Int2>(default, "FigureShadowBlurCS.DepthSize");
        static readonly ValueParameterKey<Int2> BlurTilesSize = ParameterKeys.NewValue<Int2>(default, "FigureShadowBlurCS.TilesSize");
        static readonly ValueParameterKey<int> BlurAxis = ParameterKeys.NewValue<int>(0, "FigureShadowBlurCS.Axis");
        static readonly ValueParameterKey<Vector2> BlurNearFar = ParameterKeys.NewValue<Vector2>(default, "FigureShadowBlurCS.NearFar");
        static readonly ObjectParameterKey<Texture> BlurInputMask = ParameterKeys.NewObject<Texture>(null, "FigureShadowBlurCS.InputMask");
        static readonly ObjectParameterKey<Texture> BlurDepthMap = ParameterKeys.NewObject<Texture>(null, "FigureShadowBlurCS.DepthMap");
        static readonly ObjectParameterKey<Buffer> BlurTileActive = ParameterKeys.NewObject<Buffer>(null, "FigureShadowBlurCS.TileActive");
        static readonly ObjectParameterKey<Texture> BlurOutputMask = ParameterKeys.NewObject<Texture>(null, "FigureShadowBlurCS.OutputMask");

        static readonly Color4 Lit = new Color4(1f, 100f, 0f, 1f);
        static readonly Int3 GroupSize = new Int3(16, 16, 1);

        /// <summary>The pyramid's levels: level n holds blocks of 2^(n+1) texels, the last a whole tile of 1024.</summary>
        public const int Levels = 10;

        /// <summary>No render objects: it only draws once per opaque stage.</summary>
        sealed class Nothing : RenderObject { }

        /// <summary>A camera view's mask and what it is drawn from this frame.</summary>
        sealed class ViewMask
        {
            public Texture Texture;
            public Texture Scratch;
            public Buffer TileActive;
            public Size2 Wanted;   // the depth's size the last draw found (zero: the view's size)
            public SunShadowTiles Tiles;
            public float SunTangent;
            public int Frame;      // the frame it was last bound
        }

        public override Type SupportedRenderObjectType => typeof(Nothing);

        RenderStage opaque, prepass;
        ComputeEffectShader maskCS, pyramid0CS, pyramid1CS, blurCS;
        // The pyramid in two textures (even and odd levels) plus a tiny level-4 staging texture.
        Texture even, odd, level4;
        readonly Dictionary<RenderView, ViewMask> views = new Dictionary<RenderView, ViewMask>();
        readonly Vector4[] levels = new Vector4[Levels];
        readonly Int4[] pyr0Info = new Int4[5];
        readonly Int4[] pyr1Info = new Int4[5];
        int frame;

        /// <summary>Hooks it into the scene's compositor once and hands it to the sun's shadow renderer.</summary>
        public static void Install(SceneSystem scene)
        {
            GraphicsCompositor compositor = scene.GraphicsCompositor;
            if (compositor == null || compositor.RenderFeatures.OfType<FigureShadowMasks>().Any())
                return;
            var lighting = compositor.RenderFeatures.OfType<MeshRenderFeature>().FirstOrDefault()?.RenderFeatures
                .OfType<Stride.Rendering.Lights.ForwardLightingRenderFeature>().FirstOrDefault();
            var sun = (lighting?.ShadowMapRenderer as ShadowMapRenderer)?.Renderers.OfType<SunShadowMapRenderer>().FirstOrDefault();
            RenderStage opaque = compositor.RenderStages.FirstOrDefault(s => s.Name == "Opaque");
            RenderStage prepass = compositor.RenderStages.FirstOrDefault(s => s.Name == "GBuffer");
            if (sun == null || opaque == null || prepass == null)
            {
                Log.Warning("No sun shadow renderer, opaque or prepass stage: figures keep no sun shadow.");
                return;
            }
            var masks = new FigureShadowMasks { opaque = opaque, prepass = prepass };
            compositor.RenderFeatures.Add(masks);
            sun.Masks = masks;
        }

        protected override void InitializeCore()
        {
            base.InitializeCore();
            pyramid0CS = new ComputeEffectShader(Context) { Name = "FigureShadowPyramid0", ShaderSourceName = "FigureShadowPyramid0CS", ThreadNumbers = GroupSize };
            pyramid1CS = new ComputeEffectShader(Context) { Name = "FigureShadowPyramid1", ShaderSourceName = "FigureShadowPyramid1CS", ThreadNumbers = GroupSize };
            maskCS = new ComputeEffectShader(Context) { Name = "FigureShadowMask", ShaderSourceName = "FigureShadowMaskCS", ThreadNumbers = GroupSize };
            blurCS = new ComputeEffectShader(Context) { Name = "FigureShadowBlur", ShaderSourceName = "FigureShadowBlurCS", ThreadNumbers = GroupSize };
        }

        public override void Unload()
        {
            maskCS?.Dispose();
            pyramid0CS?.Dispose();
            pyramid1CS?.Dispose();
            blurCS?.Dispose();
            even?.Dispose();
            odd?.Dispose();
            level4?.Dispose();
            (maskCS, pyramid0CS, pyramid1CS, blurCS, even, odd, level4) = (null, null, null, null, null, null, null);
            foreach (ViewMask mask in views.Values)
            {
                mask.Texture?.Dispose();
                mask.Scratch?.Dispose();
                mask.TileActive?.Dispose();
            }
            views.Clear();
            base.Unload();
        }

        /// <summary>Whether the view gets a mask: it draws the opaque stage after a depth prepass.</summary>
        public bool Wants(RenderView view) => Has(view, opaque) && Has(view, prepass);

        /// <summary>The mask the view's materials read this frame, drawn from its tiles; null for a view without
        /// the depth prepass or without tiles. Called while the lighting prepares (perhaps several times a view).</summary>
        public Texture Bind(RenderView view, SunShadowTiles tiles, float sunTangent)
        {
            if (tiles.Count == 0 || !Wants(view))
                return null;
            lock (views)
            {
                if (!views.TryGetValue(view, out ViewMask mask))
                    views[view] = mask = new ViewMask();
                Size2 size = mask.Wanted.Width > 0 ? mask.Wanted : new Size2((int)view.ViewSize.X, (int)view.ViewSize.Y);
                if (size.Width <= 0 || size.Height <= 0)
                    return null;
                int maskW = Math.Max(1, (size.Width + 1) / 2);
                int maskH = Math.Max(1, (size.Height + 1) / 2);
                if (mask.Texture == null || mask.Texture.Width != maskW || mask.Texture.Height != maskH)
                {
                    mask.Texture?.Dispose();
                    mask.Scratch?.Dispose();
                    mask.TileActive?.Dispose();
                    var flags = TextureFlags.RenderTarget | TextureFlags.UnorderedAccess | TextureFlags.ShaderResource;
                    // Half-resolution R16G16_Float holds (shadow, signed linear depth) for bilateral upsampling.
                    mask.Texture = Texture.New2D(Context.GraphicsDevice, maskW, maskH, PixelFormat.R16G16_Float, flags);
                    mask.Scratch = Texture.New2D(Context.GraphicsDevice, maskW, maskH, PixelFormat.R16G16_Float, flags);
                    int tilesX = (maskW + 15) / 16, tilesY = (maskH + 15) / 16;
                    mask.TileActive = Buffer.Typed.New(Context.GraphicsDevice, Math.Max(1, tilesX * tilesY), PixelFormat.R32_UInt, true);
                }
                (mask.Tiles, mask.SunTangent, mask.Frame) = (tiles, sunTangent, frame);
                return mask.Texture;
            }
        }

        static bool Has(RenderView view, RenderStage stage)
        {
            foreach (RenderViewStage s in view.RenderStages)
                if (s.Index == stage.Index)
                    return true;
            return false;
        }

        public override void Flush(RenderDrawContext context)
        {
            base.Flush(context);
            frame++;
        }

        public override void Draw(RenderDrawContext context, RenderView renderView, RenderViewStage renderViewStage)
        {
            if (renderViewStage.Index != opaque.Index)
                return;
            ViewMask mask;
            lock (views)
                if (!views.TryGetValue(renderView, out mask) || mask.Frame != frame)
                    return;
            SunShadowTiles tiles = mask.Tiles;
            if (tiles?.Texture is not { } atlas)
                return;
            Texture depth = context.CommandList.DepthStencilBuffer;
            if (depth == null)
                return;
            int depthW = depth.Width, depthH = depth.Height;
            int maskW = Math.Max(1, (depthW + 1) / 2), maskH = Math.Max(1, (depthH + 1) / 2);
            if (maskW != mask.Texture.Width || maskH != mask.Texture.Height)
            {
                // Sized from the view before the first draw: right from the next frame on, lit until then.
                mask.Wanted = new Size2(depthW, depthH);
                context.CommandList.Clear(mask.Texture, Lit);
                return;
            }

            int tilesX = (maskW + 15) / 16, tilesY = (maskH + 15) / 16;
            Int2 screenSize = new Int2(maskW, maskH);
            Int2 depthSize = new Int2(depthW, depthH);
            Int2 tilesSize = new Int2(tilesX, tilesY);
            Vector2 nearFar = new Vector2(renderView.NearClipPlane, renderView.FarClipPlane);
            float m22 = MathF.Abs(renderView.Projection.M22);
            float pixelScale = m22 > 1e-6f ? 2f / (m22 * MathF.Max(depthH, 1f)) : 0f;

            using (context.PushRenderTargetsAndRestore())
            {
                context.CommandList.ResetTargets();
                DrawPyramid(context, tiles, atlas);

                var p = maskCS.Parameters;
                p.Set(ScreenSize, screenSize);
                p.Set(DepthSize, depthSize);
                p.Set(InvDepthSize, new Vector2(1f / depthW, 1f / depthH));
                p.Set(TilesSize, tilesSize);
                p.Set(ClipToRay, AtmosphereEffects.ClipToRayOf(renderView));
                p.Set(WorldToClip, renderView.ViewProjection);
                p.Set(NearFar, nearFar);
                p.Set(Eye, Matrix.Invert(renderView.View).TranslationVector);
                p.Set(TileCount, tiles.Count);
                p.Set(WorldToTile, SunShadowTiles.Most, ref tiles.WorldToUV[0]);
                p.Set(TileRects, SunShadowTiles.Most, ref tiles.Rects[0]);
                p.Set(TileScreens, SunShadowTiles.Most, ref tiles.Screens[0]);
                p.Set(TileScales, SunShadowTiles.Most, ref tiles.Scales[0]);
                p.Set(DepthBias, tiles.DepthBias);
                p.Set(OffsetScale, tiles.OffsetScale);
                p.Set(SunTangent, mask.SunTangent);
                p.Set(Throw, tiles.Throw);
                p.Set(PixelScale, pixelScale);
                p.Set(ShadowMapSize, new Vector2(atlas.Width, atlas.Height));
                p.Set(ShadowMapTexelSize, new Vector2(1f / atlas.Width, 1f / atlas.Height));
                p.Set(SheetAt, new Vector2(tiles.Sheet.X, tiles.Sheet.Y));
                p.Set(PyramidLevels, Levels, ref levels[0]);
                p.Set(DepthMap, depth);
                p.Set(ShadowMap, atlas);
                p.Set(PyramidEven, even);
                p.Set(PyramidOdd, odd);
                p.Set(MaskOut, mask.Texture);
                p.Set(TileActiveOut, mask.TileActive);
                maskCS.ThreadGroupCounts = new Int3(tilesX, tilesY, 1);
                ((RendererBase)maskCS).Draw(context);
                context.CommandList.UnorderedAccessBarrier();

                var bp = blurCS.Parameters;
                bp.Set(BlurScreenSize, screenSize);
                bp.Set(BlurDepthSize, depthSize);
                bp.Set(BlurTilesSize, tilesSize);
                bp.Set(BlurNearFar, nearFar);
                bp.Set(BlurDepthMap, depth);
                bp.Set(BlurTileActive, mask.TileActive);
                bp.Set(BlurAxis, 0);
                bp.Set(BlurInputMask, mask.Texture);
                bp.Set(BlurOutputMask, mask.Scratch);
                blurCS.ThreadGroupCounts = new Int3(tilesX, tilesY, 1);
                ((RendererBase)blurCS).Draw(context);
                context.CommandList.UnorderedAccessBarrier();

                bp.Set(BlurAxis, 1);
                bp.Set(BlurInputMask, mask.Scratch);
                bp.Set(BlurOutputMask, mask.Texture);
                ((RendererBase)blurCS).Draw(context);
                context.CommandList.UnorderedAccessBarrier();
            }
        }

        /// <summary>Builds all 10 pyramid levels in 2 compute dispatches via shared memory.</summary>
        void DrawPyramid(RenderDrawContext context, SunShadowTiles tiles, Texture atlas)
        {
            int sheet = tiles.Sheet.Width;
            if (even == null || even.Height != sheet / 2)
            {
                even?.Dispose();
                odd?.Dispose();
                level4?.Dispose();
                var flags = TextureFlags.UnorderedAccess | TextureFlags.ShaderResource;
                even = Texture.New2D(Context.GraphicsDevice, sheet / 2 + sheet / 8, sheet / 2, PixelFormat.R32G32B32A32_Float, flags);
                odd = Texture.New2D(Context.GraphicsDevice, sheet / 4 + sheet / 16, sheet / 4, PixelFormat.R32G32B32A32_Float, flags);
                int l4 = Math.Max(1, sheet / 32);
                level4 = Texture.New2D(Context.GraphicsDevice, l4, l4, PixelFormat.R32G32B32A32_Float, flags);
            }

            for (int level = 0; level < Levels; level++)
            {
                Texture target = (level & 1) == 0 ? even : odd;
                Int2 at = Corner(level, sheet);
                int block = 2 << level;
                int usedX = Math.Max(1, (tiles.Used.X + block - 1) / block);
                int usedY = Math.Max(1, (tiles.Used.Y + block - 1) / block);
                levels[level] = new Vector4(at.X, at.Y, 1f / target.Width, 1f / target.Height);
                if (level < 5)
                    pyr0Info[level] = new Int4(at.X, at.Y, usedX, usedY);
                else
                    pyr1Info[level - 5] = new Int4(at.X, at.Y, usedX, usedY);
            }

            var p0 = pyramid0CS.Parameters;
            p0.Set(Pyr0SheetAt, new Vector2(tiles.Sheet.X, tiles.Sheet.Y));
            p0.Set(Pyr0TexelSize, new Vector2(1f / atlas.Width, 1f / atlas.Height));
            p0.Set(Pyr0LevelInfo, 5, ref pyr0Info[0]);
            p0.Set(Pyr0ShadowMap, atlas);
            p0.Set(Pyr0EvenOut, even);
            p0.Set(Pyr0OddOut, odd);
            p0.Set(Pyr0Level4Out, level4);
            pyramid0CS.ThreadGroupCounts = new Int3((pyr0Info[0].Z + 31) / 32, (pyr0Info[0].W + 31) / 32, 1);
            ((RendererBase)pyramid0CS).Draw(context);
            context.CommandList.UnorderedAccessBarrier();

            var p1 = pyramid1CS.Parameters;
            p1.Set(Pyr1Level4Used, new Int2(pyr0Info[4].Z, pyr0Info[4].W));
            p1.Set(Pyr1LevelInfo, 5, ref pyr1Info[0]);
            p1.Set(Pyr1Level4In, level4);
            p1.Set(Pyr1EvenOut, even);
            p1.Set(Pyr1OddOut, odd);
            pyramid1CS.ThreadGroupCounts = new Int3((pyr1Info[0].Z + 31) / 32, (pyr1Info[0].W + 31) / 32, 1);
            ((RendererBase)pyramid1CS).Draw(context);
            context.CommandList.UnorderedAccessBarrier();
        }

        // Where a level lies in its texture: the first of each fills the left, the further ones stack beside it.
        static Int2 Corner(int level, int sheet)
        {
            if (level < 2)
                return Int2.Zero;
            int y = 0;
            for (int above = level - 2; above >= 2; above -= 2)
                y += sheet >> (above + 1);
            return new Int2(sheet >> (1 + (level & 1)), y);
        }
    }
}
