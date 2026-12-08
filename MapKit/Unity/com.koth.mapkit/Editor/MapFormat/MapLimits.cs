namespace KotH.MapFormat
{
    /// <summary>What a package may hold, as the game reads it (MapGlbReader, MapCollision): the kits
    /// check the same numbers when they write, so a map that exports also loads.</summary>
    public static class MapLimits
    {
        /// <summary>Drawn: parts (glb nodes), textures, each at most MaxTextureSize on a side.</summary>
        public const int MaxNodes = 2048, MaxImages = 64, MaxTextureSize = 4096;

        /// <summary>Textures in all: pixels and PNG bytes.</summary>
        public const long MaxPixels = 3L * 4096 * 4096, MaxImageBytes = 64L * 1024 * 1024;

        // About ten times the largest built-in map (Volcano: 171k vertices, 269k triangles, 2912 chunks):
        // at most ~72 MB of collision however small the packed file. The drawn glb shares the vertex cap.
        public const int MaxVertices = 2_000_000, MaxTriangles = 4_000_000, MaxChunks = 65_536;
    }
}
