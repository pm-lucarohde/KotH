namespace KotH.Shared.Hosting
{
    /// <summary>The maps by name: folder Maps/NAME with NAMECollision in KotH.Shared (colliders,
    /// markers, zone, bot settings; loads headless) and NAMEVisual in KotH.Game, both root assets.
    /// A generated map embeds its ground as Resources/Maps/NAMETerrain.bin in KotH.Shared.</summary>
    public static class Maps
    {
        /// <summary>The map without --map.</summary>
        public const string Default = "MountDestiny";

        /// <summary>The test ground the probes measure on, as it came from Unity.</summary>
        public const string Test = "Test";

        /// <summary>Shotbow's Smash map from Minecraft in Roman dress (Tools/maps/Domus.cs).</summary>
        public const string Domus = "Domus";

        /// <summary>The tower of "The Ultimate King of the Ladder" from Minecraft (Tools/maps/Ladder.cs).</summary>
        public const string TheLadder = "TheLadder";

        /// <summary>A Minecraft king-of-the-hill step pyramid in a walled garden (Tools/maps/Pyramid.cs).</summary>
        public const string Pyramid = "Pyramid";

        /// <summary>Mount Destiny's rounder first version of 22.10.2026 (Tools/maps/Mountain.cs --map Volcano).</summary>
        public const string Volcano = "Volcano";

        /// <summary>The tutorial's course (Tools/maps/Tutorial.cs): played alone after its cutscene, never hosted.</summary>
        public const string Tutorial = "Tutorial";

        /// <summary>Every map a host may choose, in unlock order; a new map is added here.</summary>
        public static readonly string[] All = { Default, Domus, Volcano, Pyramid, TheLadder, Test };

        /// <summary>A built-in map's name for people (the id where it reads well).</summary>
        public static string Title(string map) => map switch
        {
            Default => "Mount Destiny",
            TheLadder => "The Ladder",
            Test => "Test Map",
            Tutorial => "Tutorial",
            _ => map,
        };

        public static string CollisionUrl(string map) => $"/KotH.Shared/Maps/{map}/{map}Collision";

        /// <summary>Generated ground (Tools/maps), loaded after the collision prefab if the map has one.</summary>
        public static string TerrainResource(string map) => $"Maps/{map}Terrain.bin";

        /// <summary>The bots' learned jumps of a map, embedded as Resources/Maps/NAMEJumps.txt.</summary>
        public static string JumpsResource(string map) => $"Maps/{map}Jumps.txt";

        public static string VisualUrl(string map) => $"Maps/{map}/{map}Visual";
    }
}
