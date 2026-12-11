using System;
using KotH.Client.Settings;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Compositing;
using Stride.Rendering.ComputeEffect;
using Stride.Rendering.Lights;
using Stride.Rendering.Voxels.VoxelGI;

namespace KotH.Client.Rendering
{
    /// <summary>The static sun shadow map as the receivers read it.</summary>
    public sealed class StaticSunShadow
    {
        /// <summary>Depth from the sun over every static caster; null until drawn.</summary>
        public Texture Texture;
        /// <summary>16x16 dilated block (min, max) depth over Texture, for lossless PCSS early-out.</summary>
        public Texture MinMax;
        /// <summary>World to texture: uv in xy, depth in z.</summary>
        public Matrix WorldToUV;
        /// <summary>Every static caster's effect was compiled when it was drawn: it is complete.</summary>
        public bool Ready;
    }

    /// <summary>Draws the casters that never move (<see cref="SunShadowStageSelector"/>) once from
    /// the sun, orthographic, into one depth map; only what moves is left for the per-frame tiles
    /// (<see cref="SunShadowMapRenderer"/>). Redraws until every caster's effect is compiled.</summary>
    /// <userdoc>Draws the still casters (map) once from the sun into a large shadow map.</userdoc>
    [DataContract("StaticSunShadowRenderer")]
    [Display("Static sun shadow")]
    public sealed class StaticSunShadowRenderer : SceneRendererBase
    {
        public static readonly PropertyKey<StaticSunShadow> Key = new("StaticSunShadow", typeof(StaticSunShadowRenderer));

        /// <userdoc>Stage of the still casters (as in SunShadowStageSelector).</userdoc>
        [DataMember(10)]
        public RenderStage StaticRenderStage { get; set; }

        /// <userdoc>Edge length of the shadow map in texels (4096 is about 8 cm on the mountain).</userdoc>
        [DataMember(20)]
        public int Size { get; set; } = 4096;

        // The size drawn: the Shadows setting's share of Size (BakeVoxels draws it anew on a change).
        int Drawn => QualityLevels.StaticSunSize(Size);

        static readonly ObjectParameterKey<Texture> StaticShadowMapKey = ParameterKeys.NewObject<Texture>(null, "StaticShadowMinMaxCS.StaticShadowMap");
        static readonly ObjectParameterKey<Texture> MinMaxOutKey = ParameterKeys.NewObject<Texture>(null, "StaticShadowMinMaxCS.MinMaxOut");

        readonly StaticSunShadow shadow = new();
        RenderView view;
        Texture depth, minMax;
        ComputeEffectShader minMaxCS;
        bool collected;
        int casters;

        protected override void CollectCore(RenderContext context)
        {
            collected = false;
            context.Tags.Set(Key, shadow);
            if (shadow.Ready || StaticRenderStage == null || Drawn <= 0)
                return;
            RenderLight sun = null;
            foreach (RenderLight light in SceneInstance.GetCurrent(context)?.GetProcessor<LightProcessor>()?.Lights ?? [])
                if (light.Type is LightDirectional { Shadow.Enabled: true })
                    sun = light;
            casters = 0;
            var bounds = BoundingBox.Empty;
            foreach (RenderObject renderObject in context.VisibilityGroup.RenderObjects)
                if (renderObject is RenderMesh { IsShadowCaster: true, Enabled: true } mesh && SunShadowStageSelector.IsStatic(mesh))
                {
                    bounds = BoundingBox.Merge(bounds, (BoundingBox)mesh.BoundingBox);
                    casters++;
                }
            if (sun == null || casters == 0)
                return;

            // A square box round the casters in the sun's view, a metre to spare in depth.
            Vector3 direction = Vector3.Normalize(sun.Direction);
            Vector3 up = MathF.Abs(direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
            Vector3 centre = bounds.Center;
            Matrix lightView = Matrix.LookAtRH(centre - direction, centre, up);
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (Vector3 corner in bounds.GetCorners())
            {
                Vector3 p = Vector3.TransformCoordinate(corner, lightView);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
            float half = 0.5f * MathF.Max(max.X - min.X, max.Y - min.Y);
            float cx = 0.5f * (min.X + max.X), cy = 0.5f * (min.Y + max.Y);
            Matrix projection = Matrix.OrthoOffCenterRH(cx - half, cx + half, cy - half, cy + half, -max.Z - 1f, -min.Z + 1f);

            view ??= new RenderView { CullingMode = CameraCullingMode.None };
            view.View = lightView;
            view.Projection = projection;
            view.ViewProjection = lightView * projection;
            view.ViewSize = new Vector2(Drawn);
            view.NearClipPlane = -max.Z - 1f;
            view.FarClipPlane = -min.Z + 1f;
            // The view's stage copies the output, so it is set first.
            StaticRenderStage.Output = new RenderOutputDescription(PixelFormat.None, PixelFormat.D32_Float);
            view.RenderStages.Clear();
            view.RenderStages.Add(StaticRenderStage);
            shadow.WorldToUV = view.ViewProjection * Matrix.Scaling(0.5f, -0.5f, 1f) * Matrix.Translation(0.5f, 0.5f, 0f);
            context.RenderSystem.Views.Add(view);
            context.VisibilityGroup.TryCollect(view);
            collected = true;
        }

        protected override void DrawCore(RenderContext context, RenderDrawContext drawContext)
        {
            if (!collected)
                return;
            if (depth == null || depth.Width != Drawn)
            {
                depth?.Dispose();
                minMax?.Dispose();
                depth = Texture.New2D(context.GraphicsDevice, Drawn, Drawn, PixelFormat.D32_Float, TextureFlags.DepthStencil | TextureFlags.ShaderResource);
                int mm = Math.Max(1, Drawn / 16);
                minMax = Texture.New2D(context.GraphicsDevice, mm, mm, PixelFormat.R32G32_Float, TextureFlags.UnorderedAccess | TextureFlags.ShaderResource);
            }
            var commandList = drawContext.CommandList;
            using (drawContext.PushRenderTargetsAndRestore())
            {
                commandList.ResourceBarrierTransition(depth, BarrierLayout.DepthStencilWrite);
                commandList.Clear(depth, DepthStencilClearOptions.DepthBuffer, 1f, 0);
                commandList.SetRenderTargetAndViewport(depth, (Texture)null);
                context.RenderSystem.Draw(drawContext, view, StaticRenderStage);
            }
            commandList.ResourceBarrierTransition(depth, BarrierLayout.ShaderResource);
            // Build conservative 16x16 dilated (min, max) depth blocks once right after the static map renders.
            if (Drawn >= 16 && (Drawn & 15) == 0)
            {
                minMaxCS ??= new ComputeEffectShader(context) { ShaderSourceName = "StaticShadowMinMaxCS", ThreadNumbers = new Int3(16, 16, 1) };
                minMaxCS.Parameters.Set(StaticShadowMapKey, depth);
                minMaxCS.Parameters.Set(MinMaxOutKey, minMax);
                minMaxCS.ThreadGroupCounts = new Int3(Drawn / 16, Drawn / 16, 1);
                ((RendererBase)minMaxCS).Draw(drawContext);
                commandList.UnorderedAccessBarrier();
                shadow.MinMax = minMax;
            }
            shadow.Texture = depth;
            shadow.Ready = Compiled() == casters;
        }

        // Static casters drawn with a compiled effect this frame (the rest were skipped).
        int Compiled()
        {
            int compiled = 0;
            foreach (RenderViewStage stage in view.RenderStages)
                if (stage.Index == StaticRenderStage.Index && stage.SortedRenderNodes != null)
                    foreach (RenderNodeFeatureReference node in stage.SortedRenderNodes)
                        if (node.RootRenderFeature.GetRenderNode(node.RenderNode).RenderEffect is { State: RenderEffectState.Normal, Effect: not null })
                            compiled++;
            return compiled;
        }

        protected override void Destroy()
        {
            minMaxCS?.Dispose();
            minMaxCS = null;
            minMax?.Dispose();
            minMax = null;
            depth?.Dispose();
            depth = null;
            base.Destroy();
        }
    }
}
