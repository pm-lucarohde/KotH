using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Engine.Design;
using Stride.Graphics;

namespace KotH.MapKit
{
    /// <summary>The map's own sky, once per scene: an equirectangular panorama (twice as wide as high; its middle
    /// looks along -Z, its top is straight up) behind the map and lighting it. On the scene's directional light,
    /// the sun takes that light's direction and colour; elsewhere the game's sun stays.</summary>
    [DataContract("KotH.MapKit.MapSky")]
    [Display("Map sky")]
    [ComponentCategory("KotH map")]
    public sealed class MapSkyComponent : EntityComponent
    {
        /// <userdoc>The panorama (equirectangular, e.g. 4096 × 2048). Untick Stream in its texture asset.</userdoc>
        [DataMember(10)] public Texture Panorama { get; set; }
        /// <userdoc>Brightness of the sky and of its light on the map; 1 shows the picture as it is.</userdoc>
        [DataMember(20)] public float Intensity { get; set; } = 1f;
        /// <userdoc>On a directional light: the sun shines from where this light points, in its colour.</userdoc>
        [DataMember(30)] public bool SunFromLight { get; set; } = true;
        /// <userdoc>The sun's strength, 1 = the game's.</userdoc>
        [DataMember(40)] public float SunIntensity { get; set; } = 1f;
        /// <userdoc>The game's clouds over the map; off for night or space skies.</userdoc>
        [DataMember(50)] public bool Clouds { get; set; } = true;
        /// <userdoc>Off: the fog takes the horizon's colour from the panorama.</userdoc>
        [DataMember(60)] public bool OwnFogColor { get; set; }
        [DataMember(70)] public Color3 FogColor { get; set; } = new Color3(0.56f, 0.68f, 0.84f);
    }
}
