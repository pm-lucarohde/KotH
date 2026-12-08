using System;
using System.Collections.Generic;

namespace KotH.MapFormat
{
    /// <summary>A spawn: where a player starts and respawns. Without a yaw it faces the zone.</summary>
    public sealed class MapSpawn
    {
        public float X, Y, Z;
        public float? Yaw;   // degrees, Stride's: 0 looks along -Z, 90 along -X
    }

    /// <summary>The capture zone and the round's rules, as CaptureZone has them.</summary>
    public sealed class MapZone
    {
        public float X, Y = 2f, Z;
        public float SizeX = 12f, SizeY = 3.5f, SizeZ = 12f;

        /// <summary>box, cylinder (the ellipse in SizeX and SizeZ) or polygon (Corners, with SizeY).</summary>
        public string Shape = "box";
        /// <summary>Polygon corners as x, z pairs in metres from the zone's centre, in order.</summary>
        public float[] Corners = Array.Empty<float>();
        public float CaptureSeconds = 3f;
        public int WinPoints = 100;
        public float TimeLimitMinutes = 20f;
        public float WinPauseSeconds = 15f;
        public float CountdownSeconds = 60f;
        public float JoinSeconds = 60f;
        public float RespawnBelow = -5f;
        public float RingInner, RingOuter, RingSpacing = 6f;
    }

    /// <summary>A ladder on a wall: its foot on the wall's face, looking out of the wall (yaw as a spawn's).
    /// Model: the export adds the game's ladder (rails and rungs); off, the maker draws one.</summary>
    public sealed class MapLadder
    {
        public float X, Y, Z, Yaw;
        public float Width = 1f, Height = 3f;
        public bool Model = true;
    }

    /// <summary>A trampoline: the middle of its top. Model: the export adds the game's trampoline and its
    /// solid block down to Y less Height; off, the maker draws one and its solid top.</summary>
    public sealed class MapTrampoline
    {
        public float X, Y, Z;
        public float Diameter = 1.2f, Height = 0.6f, Bounce = 0.9f;
        public bool Model = true;
    }

    /// <summary>A lava pit: box or cylinder round its middle, the lava's surface at its top; hits in waves
    /// as Volcano's magma. The look is the maker's (template Lava, collision None).</summary>
    public sealed class MapLava
    {
        public float X, Y, Z, Yaw;
        public float SizeX = 4f, SizeY = 1f, SizeZ = 4f;
        public string Shape = "box";
        public float DamagePerWave = 5f, WaveSeconds = 0.5f, RespawnAbove = 100f;
    }

    /// <summary>The map's own sky: an equirectangular PNG in the package, shown as the background and lighting
    /// the map; the sun turned and tinted to match. Unset values keep the game's sky and sun.</summary>
    public sealed class MapSky
    {
        public string Texture = "sky.png";
        public float Intensity = 1f;
        /// <summary>Degrees as a spawn's yaw (where the sun stands seen from the map); null keeps the game's.</summary>
        public float? SunYaw, SunHeight;
        public float[] SunColor;   // linear r, g, b; null keeps the game's
        public float SunIntensity = 1f;
        public float[] FogColor;   // linear r, g, b; null takes the horizon's
        public bool Clouds = true;
    }

    /// <summary>map.toml: what the map is and how it plays. The geometry is in map.glb (seen) and
    /// collision.bin (solid); this file holds the rest.</summary>
    public sealed class MapManifest
    {
        public const string Game = "KotH";
        public const int Format = 1;

        /// <summary>Written by maps with ladders, trampolines or lava: older games refuse them instead of
        /// playing them without. This game reads both.</summary>
        public const int FormatObjects = 2;

        /// <summary>Folder name and local id: letters, digits, '-' and '_'.</summary>
        public string Name = "MyMap";
        public string Title = "My map";
        public string Author = "";
        public string Description = "";

        /// <summary>public, friends, unlisted or private (the default: a test upload stays hidden).</summary>
        public string Visibility = "private";

        /// <summary>The Steam Workshop item, 0 before the first upload.</summary>
        public ulong WorkshopId;

        public MapZone Zone = new MapZone();
        public readonly List<MapSpawn> Spawns = new List<MapSpawn>();

        /// <summary>Where the three training dummies stand, null: in front of the first spawn.</summary>
        public MapSpawn Dummies;

        /// <summary>BotSettings fields by name (as in Game Studio, e.g. JumpUp), only those changed.</summary>
        public readonly SortedDictionary<string, double> Bots = new SortedDictionary<string, double>(StringComparer.Ordinal);

        public readonly List<MapLadder> Ladders = new List<MapLadder>();
        public readonly List<MapTrampoline> Trampolines = new List<MapTrampoline>();
        public readonly List<MapLava> Lava = new List<MapLava>();

        /// <summary>The map's own sky, null for the game's.</summary>
        public MapSky Sky;

        bool HasObjects => Ladders.Count > 0 || Trampolines.Count > 0 || Lava.Count > 0;

        public static readonly string[] Visibilities = { "public", "friends", "unlisted", "private" };
        public static readonly string[] Shapes = { "box", "cylinder", "polygon" };

        public static MapManifest Parse(string text)
        {
            TomlTable t = TomlTable.Parse(text);
            if (t.String("game") != Game)
                throw new FormatException("not a KotH map (game = \"KotH\" missing)");
            int format = (int)Num(t, "format", 0);
            if (format != Format && format != FormatObjects)
                throw new FormatException($"map format {format}, this game reads {Format} and {FormatObjects}: update the game or the kit");
            var m = new MapManifest
            {
                Name = t.String("name"),
                Title = t.String("title"),
                Author = t.String("author"),
                Description = t.String("description"),
                Visibility = t.String("visibility", "private"),
            };
            string id = t.String("workshop_id", "0");
            ulong.TryParse(id, out m.WorkshopId);
            if (!ValidName(m.Name))
                throw new FormatException($"name \"{m.Name}\": only letters, digits, '-' and '_', 1 to 64");
            if (Array.IndexOf(Visibilities, m.Visibility) < 0)
                throw new FormatException($"visibility \"{m.Visibility}\": public, friends, unlisted or private");

            TomlTable z = t.Table("zone") ?? throw new FormatException("[zone] missing");
            double[] at = Nums(z, "position", 3) ?? throw new FormatException("zone position = [x, y, z] missing");
            double[] size = Nums(z, "size", 3) ?? new double[] { 12, 3.5, 12 };
            m.Zone = new MapZone
            {
                X = (float)at[0], Y = (float)at[1], Z = (float)at[2],
                SizeX = (float)size[0], SizeY = (float)size[1], SizeZ = (float)size[2],
                CaptureSeconds = (float)Num(z, "capture_seconds", 3),
                WinPoints = (int)Num(z, "win_points", 100),
                TimeLimitMinutes = (float)Num(z, "time_limit_minutes", 20),
                WinPauseSeconds = (float)Num(z, "win_pause_seconds", 15),
                CountdownSeconds = (float)Num(z, "countdown_seconds", 60),
                JoinSeconds = (float)Num(z, "join_seconds", 60),
                RespawnBelow = (float)Num(z, "respawn_below", -5),
                RingInner = (float)Num(z, "ring_inner", 0),
                RingOuter = (float)Num(z, "ring_outer", 0),
                RingSpacing = (float)Num(z, "ring_spacing", 6),
                Shape = z.String("shape", "box"),
            };
            if (Array.IndexOf(Shapes, m.Zone.Shape) < 0)
                throw new FormatException($"zone shape \"{m.Zone.Shape}\": box, cylinder or polygon");
            double[] corners = Nums(z, "corners") ?? Array.Empty<double>();
            if (m.Zone.Shape == "polygon" && (corners.Length < 6 || corners.Length % 2 != 0))
                throw new FormatException("zone corners = [x1, z1, x2, z2, x3, z3, ...]: at least 3 pairs");
            m.Zone.Corners = Array.ConvertAll(corners, c => (float)c);
            foreach (TomlTable s in t.Array("spawn"))
                m.Spawns.Add(Spawn(s, "spawn"));
            if (m.Spawns.Count == 0)
                throw new FormatException("no [[spawn]]: at least one spawn point");
            if (t.Table("dummies") is TomlTable d)
                m.Dummies = Spawn(d, "dummies");
            foreach (TomlTable l in t.Array("ladder"))
            {
                double[] p = Nums(l, "position", 3) ?? throw new FormatException("ladder position = [x, y, z] missing");
                m.Ladders.Add(new MapLadder
                {
                    X = (float)p[0], Y = (float)p[1], Z = (float)p[2], Yaw = (float)Num(l, "yaw", 0),
                    Width = (float)Num(l, "width", 1), Height = (float)Num(l, "height", 3), Model = l.Bool("model", true),
                });
            }
            foreach (TomlTable a in t.Array("trampoline"))
            {
                double[] p = Nums(a, "position", 3) ?? throw new FormatException("trampoline position = [x, y, z] missing");
                m.Trampolines.Add(new MapTrampoline
                {
                    X = (float)p[0], Y = (float)p[1], Z = (float)p[2], Diameter = (float)Num(a, "diameter", 1.2),
                    Height = (float)Num(a, "height", 0.6), Bounce = (float)Num(a, "bounce", 0.9), Model = a.Bool("model", true),
                });
            }
            foreach (TomlTable v in t.Array("lava"))
            {
                double[] p = Nums(v, "position", 3) ?? throw new FormatException("lava position = [x, y, z] missing");
                double[] extent = Nums(v, "size", 3) ?? new double[] { 4, 1, 4 };
                var lava = new MapLava
                {
                    X = (float)p[0], Y = (float)p[1], Z = (float)p[2], Yaw = (float)Num(v, "yaw", 0),
                    SizeX = (float)extent[0], SizeY = (float)extent[1], SizeZ = (float)extent[2], Shape = v.String("shape", "box"),
                    DamagePerWave = (float)Num(v, "damage_per_wave", 5), WaveSeconds = (float)Num(v, "wave_seconds", 0.5),
                    RespawnAbove = (float)Num(v, "respawn_above", 100),
                };
                if (lava.Shape != "box" && lava.Shape != "cylinder")
                    throw new FormatException($"lava shape \"{lava.Shape}\": box or cylinder");
                m.Lava.Add(lava);
            }
            if (t.Table("sky") is TomlTable k)
                m.Sky = ReadSky(k);
            if (t.Table("bots") is TomlTable b)
                foreach (KeyValuePair<string, object> kv in b.Values)
                    if (kv.Value is double v)
                        m.Bots[kv.Key] = Finite(v, "bots." + kv.Key);
            m.Check();
            return m;
        }

        static MapSky ReadSky(TomlTable k)
        {
            var sky = new MapSky
            {
                Texture = k.String("texture", "sky.png"),
                Intensity = (float)Num(k, "intensity", 1),
                SunYaw = k.Has("sun_yaw") ? (float)Num(k, "sun_yaw", 0) : (float?)null,
                SunHeight = k.Has("sun_height") ? (float)Num(k, "sun_height", 45) : (float?)null,
                SunColor = Colour(k, "sun_color"),
                SunIntensity = (float)Num(k, "sun_intensity", 1),
                FogColor = Colour(k, "fog_color"),
                Clouds = k.Bool("clouds", true),
            };
            if (!ValidSkyFile(sky.Texture))
                throw new FormatException($"sky texture \"{sky.Texture}\": a .png file name in the package folder (letters, digits, '-', '_')");
            if (sky.Intensity < 0 || sky.Intensity > 100 || sky.SunIntensity < 0 || sky.SunIntensity > 100)
                throw new FormatException("sky intensity and sun_intensity: 0 to 100");
            if (sky.SunHeight.HasValue && (sky.SunHeight.Value < 1 || sky.SunHeight.Value > 90))
                throw new FormatException("sky sun_height: 1 to 90 degrees above the horizon");
            return sky;
        }

        // A colour as [r, g, b], each 0 to 100 (linear, above 1 brighter than white).
        static float[] Colour(TomlTable t, string key)
        {
            double[] c = Nums(t, key, 3);
            if (c == null)
                return null;
            if (Array.Exists(c, v => v < 0 || v > 100))
                throw new FormatException($"sky {key} = [r, g, b]: each 0 to 100");
            return Array.ConvertAll(c, v => (float)v);
        }

        /// <summary>A plain file name: letters, digits, '-' and '_', ending in .png.</summary>
        public static bool ValidSkyFile(string name)
            => name != null && name.Length > 4 && name.EndsWith(".png", StringComparison.Ordinal) && ValidName(name.Substring(0, name.Length - 4));

        static MapSpawn Spawn(TomlTable s, string what)
        {
            double[] p = Nums(s, "position", 3) ?? throw new FormatException($"{what} position = [x, y, z] missing");
            return new MapSpawn { X = (float)p[0], Y = (float)p[1], Z = (float)p[2], Yaw = s.Has("yaw") ? (float)Num(s, "yaw", 0) : (float?)null };
        }

        // Every number a map gives is finite and within Far: NaN or a huge value would poison the physics.
        const double Far = 100_000;

        static double Finite(double v, string key)
            => double.IsFinite(v) && Math.Abs(v) <= Far ? v : throw new FormatException($"{key} = {v}: a number within ±{Far}");

        static double Num(TomlTable t, string key, double fallback) => Finite(t.Number(key, fallback), key);

        static double[] Nums(TomlTable t, string key, int length = -1)
        {
            double[] a = length < 0 ? t.Numbers(key) : t.Numbers(key, length);
            if (a != null)
                foreach (double v in a)
                    Finite(v, key);
            return a;
        }

        // How much a map may list and say: far above any real map, far below what hurts a guest.
        void Check()
        {
            if (Spawns.Count > 256 || Ladders.Count > 1024 || Trampolines.Count > 1024 || Lava.Count > 256 || Bots.Count > 64)
                throw new FormatException("at most 256 spawns, 1024 ladders, 1024 trampolines, 256 lava areas and 64 bot settings");
            if (Zone.Corners.Length > 512)
                throw new FormatException("zone corners: at most 256 pairs");
            if (Title.Length > 128 || Author.Length > 128 || Description.Length > 4000)
                throw new FormatException("title and author at most 128 characters, description at most 4000");
            if (Zone.WinPoints < 1 || Zone.CaptureSeconds < 0 || !(Zone.TimeLimitMinutes > 0f && Zone.TimeLimitMinutes <= 1440f))
                throw new FormatException("zone: win_points at least 1, capture_seconds not negative, time_limit_minutes above 0 (at most 1440)");

            // Sizes a map that fits the light's cube has: a huge zone, pad or bounce only stalls or flings the guests.
            MapZone z = Zone;
            if (!(Within(z.SizeX) && Within(z.SizeY) && Within(z.SizeZ)) || z.RingInner > Big || z.RingOuter > Big)
                throw new FormatException($"zone: size above 0 and at most {Big} m on every axis, rings at most {Big} m");
            double outline = 0;
            for (int i = 0; i + 1 < z.Corners.Length; i += 2)
            {
                int j = (i + 2) % z.Corners.Length;
                outline += Math.Sqrt(Math.Pow(z.Corners[j] - z.Corners[i], 2) + Math.Pow(z.Corners[j + 1] - z.Corners[i + 1], 2));
            }
            if (outline > 8 * Big)
                throw new FormatException($"zone corners: an outline at most {8 * Big} m long");
            foreach (MapLadder l in Ladders)
                if (!(l.Width > 0f && l.Width <= 64f && Within(l.Height)))
                    throw new FormatException($"ladder: width above 0 and at most 64 m, height at most {Big} m");
            foreach (MapTrampoline t in Trampolines)
                if (!(t.Diameter > 0f && t.Diameter <= 64f && t.Height > 0f && t.Height <= 16f && t.Bounce >= 0f && t.Bounce <= 4f))
                    throw new FormatException("trampoline: diameter at most 64 m, height at most 16 m, bounce 0 to 4");
            foreach (MapLava v in Lava)
                if (!(Within(v.SizeX) && Within(v.SizeY) && Within(v.SizeZ)))
                    throw new FormatException($"lava: size above 0 and at most {Big} m on every axis");
        }

        const float Big = 512f;

        static bool Within(float size) => size > 0f && size <= Big;

        public static bool ValidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64)
                return false;
            foreach (char c in name)
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-' || c == '_'))
                    return false;
            return true;
        }

        public override string ToString()
        {
            var w = new TomlWriter()
                .Comment("A KotH map, written by the map kit. Edit in the kit and export again.")
                .Key("game", Game).Key("format", HasObjects ? FormatObjects : Format)
                .Key("name", Name).Key("title", Title).Key("author", Author).Key("description", Description)
                .Key("visibility", Visibility).Key("workshop_id", WorkshopId.ToString());
            MapZone z = Zone;
            w.Table("zone").Key("position", z.X, z.Y, z.Z).Key("size", z.SizeX, z.SizeY, z.SizeZ)
             .Key("capture_seconds", z.CaptureSeconds).Key("win_points", z.WinPoints)
             .Key("time_limit_minutes", z.TimeLimitMinutes).Key("win_pause_seconds", z.WinPauseSeconds)
             .Key("countdown_seconds", z.CountdownSeconds).Key("join_seconds", z.JoinSeconds)
             .Key("respawn_below", z.RespawnBelow)
             .Key("ring_inner", z.RingInner).Key("ring_outer", z.RingOuter).Key("ring_spacing", z.RingSpacing);
            // A box writes neither, so box maps read the same in games before shapes.
            if (z.Shape != "box")
                w.Key("shape", z.Shape);
            if (z.Shape == "polygon")
                w.Key("corners", Array.ConvertAll(z.Corners, c => (double)c));
            if (Dummies != null)
                WriteSpawn(w.Table("dummies"), Dummies);
            if (Sky != null)
            {
                MapSky k = Sky;
                w.Table("sky").Key("texture", k.Texture).Key("intensity", k.Intensity);
                if (k.SunYaw.HasValue)
                    w.Key("sun_yaw", k.SunYaw.Value);
                if (k.SunHeight.HasValue)
                    w.Key("sun_height", k.SunHeight.Value);
                if (k.SunColor != null)
                    w.Key("sun_color", Array.ConvertAll(k.SunColor, c => (double)c));
                w.Key("sun_intensity", k.SunIntensity);
                if (k.FogColor != null)
                    w.Key("fog_color", Array.ConvertAll(k.FogColor, c => (double)c));
                w.Key("clouds", k.Clouds);
            }
            if (Bots.Count > 0)
            {
                w.Table("bots");
                foreach (KeyValuePair<string, double> kv in Bots)
                    w.Key(kv.Key, kv.Value);
            }
            foreach (MapSpawn s in Spawns)
                WriteSpawn(w.ArrayItem("spawn"), s);
            foreach (MapLadder l in Ladders)
                w.ArrayItem("ladder").Key("position", l.X, l.Y, l.Z).Key("yaw", l.Yaw).Key("width", l.Width)
                 .Key("height", l.Height).Key("model", l.Model);
            foreach (MapTrampoline a in Trampolines)
                w.ArrayItem("trampoline").Key("position", a.X, a.Y, a.Z).Key("diameter", a.Diameter)
                 .Key("height", a.Height).Key("bounce", a.Bounce).Key("model", a.Model);
            foreach (MapLava v in Lava)
                w.ArrayItem("lava").Key("shape", v.Shape).Key("position", v.X, v.Y, v.Z).Key("size", v.SizeX, v.SizeY, v.SizeZ)
                 .Key("yaw", v.Yaw).Key("damage_per_wave", v.DamagePerWave).Key("wave_seconds", v.WaveSeconds)
                 .Key("respawn_above", v.RespawnAbove);
            return w.ToString();
        }

        static void WriteSpawn(TomlWriter w, MapSpawn s)
        {
            w.Key("position", s.X, s.Y, s.Z);
            if (s.Yaw.HasValue)
                w.Key("yaw", s.Yaw.Value);
        }
    }
}
