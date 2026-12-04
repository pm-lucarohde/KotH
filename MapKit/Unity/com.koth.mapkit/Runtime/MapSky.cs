using UnityEngine;

namespace KotH.MapKit
{
    /// <summary>The map's own sky, once per scene: an equirectangular panorama (twice as wide as high) behind the
    /// map and lighting it, exported as Unity's Skybox/Panoramic shows it (preview: a skybox material with that
    /// shader and this texture). On a directional light, the sun takes the light's direction and colour.</summary>
    [AddComponentMenu("KotH map/Map sky")]
    [DisallowMultipleComponent]
    public sealed class MapSky : MonoBehaviour
    {
        [Tooltip("The panorama (equirectangular, e.g. 4096 × 2048).")]
        public Texture2D panorama;
        [Tooltip("Brightness of the sky and of its light on the map; 1 shows the picture as it is.")]
        public float intensity = 1f;
        [Tooltip("On a directional light: the sun shines from where this light points, in its colour.")]
        public bool sunFromLight = true;
        [Tooltip("The sun's strength, 1 = the game's.")]
        public float sunIntensity = 1f;
        [Tooltip("The game's clouds over the map; off for night or space skies.")]
        public bool clouds = true;
        [Tooltip("Off: the fog takes the horizon's colour from the panorama.")]
        public bool ownFogColor;
        public Color fogColor = new Color(0.78f, 0.85f, 0.92f);
    }
}
