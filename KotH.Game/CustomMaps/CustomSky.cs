using System;
using System.IO;
using KotH.Client.Rendering;
using KotH.MapFormat;
using Stride.Core.Diagnostics;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using Stride.Rendering.Voxels.VoxelGI;

namespace KotH.Client.CustomMaps
{
    /// <summary>A custom map's [sky] in place: MainScene's background and sun (both shared by every map, so
    /// Restore puts the game's back), the map's voxel light and its atmosphere (fresh with each map).
    /// Before the bake: the lightmap and the static sun map are drawn with this sky and sun.</summary>
    public sealed class CustomSky
    {
        static readonly Logger Log = GlobalLogger.GetLogger("KotH.Sky");

        // The game's sky in the PNG's terms: the background shows Sky.dds at 0.35, the voxel light takes 0.195.
        const float GameBackground = 0.35f, GameSkyLight = 0.195f;

        // The fog's colour over the horizon's mean, so the game's own sky as a PNG keeps its fog (SkyPanorama.cs).
        static readonly Vector3 FogPerHorizon = new Vector3(0.9432f, 0.8607f, 1.0492f);

        readonly BackgroundComponent backdrop;
        readonly LightComponent sun;
        readonly Texture gameBackground;
        readonly float gameBackgroundIntensity, gameSunIntensity;
        readonly Quaternion gameSunTurn;
        readonly Color3 gameSunColour;
        PanoramaSky shown;

        CustomSky(BackgroundComponent backdrop, LightComponent sun)
        {
            this.backdrop = backdrop;
            this.sun = sun;
            gameBackground = backdrop?.Texture;
            gameBackgroundIntensity = backdrop?.Intensity ?? 1f;
            gameSunTurn = sun?.Entity.Transform.Rotation ?? Quaternion.Identity;
            gameSunColour = (sun?.Type as LightDirectional)?.Color is ColorRgbProvider c ? c.Value : new Color3(1f);
            gameSunIntensity = sun?.Intensity ?? 1f;
        }

        /// <summary>The scene's background and directional light, as they are now (the game's).</summary>
        public static CustomSky Of(Scene scene)
        {
            BackgroundComponent backdrop = null;
            LightComponent sun = null;
            foreach (Entity e in scene.Entities)
            {
                backdrop ??= e.Get<BackgroundComponent>();
                if (sun == null && e.Get<LightComponent>() is { Type: LightDirectional } light)
                    sun = light;
            }
            return new CustomSky(backdrop, sun);
        }

        /// <summary>The package's sky on the map whose visual root is given; false (logged) when its picture is
        /// unreadable, the game's sky then stays.</summary>
        public bool Apply(MapPackage package, Entity root, GraphicsDevice device)
        {
            KotH.MapFormat.MapSky look = package.Manifest.Sky;
            if (look == null)
                return false;
            long at = StartLog.Now;
            try
            {
                shown = PanoramaSky.Build(device, File.ReadAllBytes(package.SkyPath));
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                Log.Error($"Map {package.Id}: sky {look.Texture} unreadable: {e.Message}");
                return false;
            }
            if (backdrop != null)
            {
                backdrop.Texture = shown.Background;
                backdrop.Intensity = look.Intensity;
            }
            foreach (TransformComponent child in root.Transform.Children)
                if (child.Entity.Get<LightComponent>()?.Type is LightVoxel voxel)
                {
                    if (Environment.GetEnvironmentVariable("KOTH_SKYCHECK") == "1")
                        Check(voxel.Sky);
                    voxel.Sky = shown.Light;
                    voxel.SkyIntensity = GameSkyLight / GameBackground * look.Intensity;
                }
            if (sun != null)
            {
                if (look.SunYaw.HasValue || look.SunHeight.HasValue)
                    sun.Entity.Transform.Rotation = SunTurn(look.SunYaw ?? GameSunYaw, look.SunHeight ?? GameSunHeight);
                if (look.SunColor != null && (sun.Type as LightDirectional)?.Color is ColorRgbProvider colour)
                    colour.Value = new Color3(look.SunColor[0], look.SunColor[1], look.SunColor[2]);
                sun.Intensity = gameSunIntensity * look.SunIntensity;
            }
            if (root.Get<Atmosphere>() is { } air)
            {
                Color3 h = shown.Horizon, gameFog = air.FogColor;
                air.FogColor = look.FogColor != null ? new Color3(look.FogColor[0], look.FogColor[1], look.FogColor[2])
                                                    : new Color3(h.R * FogPerHorizon.X, h.G * FogPerHorizon.Y, h.B * FogPerHorizon.Z);
                // The coast's haze and the clouds' shade follow the fog, their lit tops the sun: as tuned
                // for the game's sky they are near white, a bright seam over a sunset's horizon.
                Color3 shift = Ratio(air.FogColor, gameFog);
                air.CoastColor *= shift;
                air.CloudBottom *= shift;
                if (look.SunColor != null)
                    air.CloudTop *= Ratio(new Color3(look.SunColor[0], look.SunColor[1], look.SunColor[2]), gameSunColour);
                if (!look.Clouds)
                    air.CloudDensity = air.CloudShadow = 0f;
            }
            StartLog.Took($"custom sky {look.Texture} ({shown.Background.Width}² background)", at);
            return true;
        }

        // Test aid KOTH_SKYCHECK=1 with the game's sky as the PNG (Tools/maps/SkyPanorama.cs): the SH made here
        // over the game's built ones (1 = the same) and the horizon, from which FogPerHorizon is set.
        void Check(Stride.Rendering.Skyboxes.Skybox game)
        {
            Color3[] built = game?.DiffuseLightingParameters.GetValues(Stride.Rendering.Skyboxes.SphericalHarmonicsEnvironmentColorKeys.SphericalColors);
            if (built == null)
                return;
            var line = new System.Text.StringBuilder("[sky] check, SH here / built (each r g b):");
            for (int c = 0; c < built.Length && c < shown.Harmonics.Length; c++)
            {
                Color3 a = shown.Harmonics[c] * (1f / GameBackground), b = built[c];
                line.Append(System.FormattableString.Invariant($" {c}: {a.R / b.R:F3} {a.G / b.G:F3} {a.B / b.B:F3} ({b.R:F4} {b.G:F4} {b.B:F4});"));
            }
            Color3 h = shown.Horizon;
            line.Append(System.FormattableString.Invariant($" horizon {h.R:F4} {h.G:F4} {h.B:F4}"));
            Console.WriteLine(line.ToString());
        }

        static Color3 Ratio(Color3 a, Color3 b)
            => new Color3(a.R / MathF.Max(b.R, 1e-3f), a.G / MathF.Max(b.G, 1e-3f), a.B / MathF.Max(b.B, 1e-3f));

        /// <summary>The game's background and sun again; the map's own parts go with the map.</summary>
        public void Restore()
        {
            if (shown == null)
                return;
            if (backdrop != null)
            {
                backdrop.Texture = gameBackground;
                backdrop.Intensity = gameBackgroundIntensity;
            }
            if (sun != null)
            {
                sun.Entity.Transform.Rotation = gameSunTurn;
                if ((sun.Type as LightDirectional)?.Color is ColorRgbProvider colour)
                    colour.Value = gameSunColour;
                sun.Intensity = gameSunIntensity;
            }
            shown.Dispose();
            shown = null;
            Log.Info($"Game sky back: sun {sun?.Entity.Transform.Rotation}, background {backdrop?.Texture?.Name ?? backdrop?.Texture?.ToString()}");
        }

        /// <summary>The game's sun (MainScene): yaw -150 (towards +X+Z), 50 degrees up.</summary>
        public const float GameSunYaw = -150f, GameSunHeight = 50f;

        /// <summary>The light's turn for a sun at yaw (as a spawn's: 0 = -Z, 90 = -X) and height: it shines
        /// along its -Z, so it looks the other way, down by the height.</summary>
        public static Quaternion SunTurn(float yaw, float height)
            => Quaternion.RotationYawPitchRoll(MathUtil.DegreesToRadians(yaw + 180f), MathUtil.DegreesToRadians(-height), 0f);
    }
}
