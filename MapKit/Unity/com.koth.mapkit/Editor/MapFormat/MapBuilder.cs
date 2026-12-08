using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KotH.MapFormat
{
    /// <summary>Turns a kit's scene (manifest + meshes in world space) into a package folder: checks
    /// what would make the map unplayable, writes map.glb, collision.bin, map.toml, preview.png
    /// and, beside the folder, NAME.workshop.vdf for SteamCMD. Shared by every kit.</summary>
    public static class MapBuilder
    {
        /// <summary>The light's voxel cube: a map fits in this many metres on every axis.</summary>
        public const float MaxExtent = 256f;

        /// <summary>Above this many solid triangles loading and the bots' grid get slow.</summary>
        public const int CollisionWarn = 2_000_000;

        /// <summary>The app the workshop items belong to (Steam's test app until KotH has its own).</summary>
        public static uint AppId = 480;

        /// <summary>Turns a folder into the path SteamCMD sees (the Stride kit under Wine: Z:\x to /x).</summary>
        public static Func<string, string> HostPath = p => p;

        public sealed class Result
        {
            public readonly List<string> Errors = new List<string>();
            public readonly List<string> Warnings = new List<string>();
            public MapPackage Package;
            public string Vdf;
            public bool Ok => Errors.Count == 0;
        }

        /// <summary>Lays out the lightmap UVs (Uv1) of the baked meshes in one atlas; the kit's own
        /// unwrapper (Stride kit: Prowl.Unwrapper, Unity: its own). Null: baked meshes need Uv1.</summary>
        public delegate void Unwrap(List<MapMesh> baked);

        public static Result Write(string folder, MapManifest manifest, MapModel model, byte[] previewPng, Unwrap unwrap,
                                   string changeNote = "", byte[] skyPng = null)
        {
            var r = new Result();
            if (manifest.Sky != null)
                CheckSky(manifest.Sky, skyPng, r);
            if (!MapManifest.ValidName(manifest.Name))
                r.Errors.Add($"Map name \"{manifest.Name}\": only letters, digits, '-' and '_' (1 to 64).");
            if (manifest.Spawns.Count == 0)
                r.Errors.Add("No spawn point: place at least one.");
            MapZone z = manifest.Zone;
            if (z.SizeX <= 0 || z.SizeY <= 0 || z.SizeZ <= 0)
                r.Errors.Add("The zone needs a size above 0 on every axis.");
            if (z.Shape == "polygon" && z.Corners.Length < 6)
                r.Errors.Add("A polygon zone needs at least 3 corners.");

            foreach (MapLadder l in manifest.Ladders)
                if (!(l.Width > 0 && l.Height > 0))
                    r.Errors.Add($"Ladder at ({l.X:F1}, {l.Y:F1}, {l.Z:F1}): width and height above 0.");
            foreach (MapTrampoline t in manifest.Trampolines)
                if (!(t.Diameter > 0 && t.Height > 0 && t.Bounce >= 0))
                    r.Errors.Add($"Trampoline at ({t.X:F1}, {t.Y:F1}, {t.Z:F1}): diameter and height above 0.");
            foreach (MapLava v in manifest.Lava)
                if (!(v.SizeX > 0 && v.SizeY > 0 && v.SizeZ > 0 && v.WaveSeconds > 0))
                    r.Errors.Add($"Lava at ({v.X:F1}, {v.Y:F1}, {v.Z:F1}): a size above 0 on every axis and a wave time.");
            foreach (MapMaterial mat in model.Materials)
                if (Array.IndexOf(MapMaterial.Templates, mat.Template) < 0)
                    r.Errors.Add($"Material {mat.Name}: unknown template {mat.Template} (Surface, Terrain, Leaves, Water, Lava).");
            foreach (MapMesh m in model.Meshes)
            {
                if (m.Indices.Length % 3 != 0 || m.Positions.Length % 3 != 0)
                    r.Errors.Add($"{m.Name}: broken triangles.");
                if (m.Material < 0 || m.Material >= model.Materials.Count)
                    r.Errors.Add($"{m.Name}: no material.");
                int verts = m.Positions.Length / 3;
                for (int i = 0; i < m.Positions.Length; i++)
                    if (!float.IsFinite(m.Positions[i]) || Math.Abs(m.Positions[i]) > MapCollision.MaxCoord)
                    {
                        r.Errors.Add($"{m.Name}: non-finite or out-of-range vertex.");
                        break;
                    }
                for (int i = 0; i < m.Indices.Length; i++)
                    if ((uint)m.Indices[i] >= (uint)verts)
                    {
                        r.Errors.Add($"{m.Name}: index out of range.");
                        break;
                    }
            }
            if (r.Ok)
                try
                {
                    MapManifest.Parse(manifest.ToString());   // the game's own ranges (MapManifest.Check)
                }
                catch (FormatException e)
                {
                    r.Errors.Add("map.toml: " + e.Message);
                }
            if (!r.Ok)
                return r;
            model = MapProps.With(model, manifest);
            foreach (MapMesh m in model.Meshes)
                if (m.Collide == MapCollide.Mesh && m.Material >= 0 && m.Material < model.Materials.Count &&
                    model.Materials[m.Material].Template is "Water" or "Lava")
                    r.Warnings.Add($"{m.Name}: players stand on its {model.Materials[m.Material].Template.ToLowerInvariant()} " +
                                   "instead of wading in; set its collision to None.");

            // The solid: every mesh but the decoration, in one soup.
            var positions = new List<float>();
            var triangles = new List<int>();
            foreach (MapMesh m in model.Meshes)
            {
                if (m.Collide == MapCollide.None)
                    continue;
                int first = positions.Count / 3;
                positions.AddRange(m.Positions);
                foreach (int i in m.Indices)
                    triangles.Add(first + i);
            }
            MapCollision collision = MapCollision.FromTriangles(positions, triangles);
            int solid = collision.TriangleCount;
            if (solid == 0)
                r.Errors.Add("Nothing is solid: the players would fall forever.");
            else if (solid > MapLimits.MaxTriangles || collision.Vertices.Length / 3 > MapLimits.MaxVertices ||
                     collision.Chunks.Count > MapLimits.MaxChunks)
                r.Errors.Add($"{solid:N0} solid triangles on {collision.Vertices.Length / 3:N0} points in {collision.Chunks.Count:N0} chunks: " +
                             $"the game loads at most {MapLimits.MaxTriangles:N0}, {MapLimits.MaxVertices:N0} and {MapLimits.MaxChunks:N0}; " +
                             "simplify or mark decoration Collision None.");
            else if (solid > CollisionWarn)
                r.Warnings.Add($"{solid:N0} solid triangles: loading and the bots get slow; simplify or mark decoration Collision None.");

            for (int i = 0; i < manifest.Spawns.Count; i++)
            {
                MapSpawn s = manifest.Spawns[i];
                float? below = GroundBelow(collision, s.X, s.Y + 0.5f, s.Z);
                if (below == null || s.Y - below.Value > 3f)
                    r.Errors.Add($"Spawn {i + 1} at ({s.X:F1}, {s.Y:F1}, {s.Z:F1}) has no ground within 3 m below.");
            }
            if (solid > 0 && GroundBelow(collision, z.X, z.Y + z.SizeY / 2, z.Z) == null)
                r.Warnings.Add("Nothing solid below the zone's centre: is it floating?");
            if (z.RespawnBelow > z.Y - z.SizeY / 2)
                r.Warnings.Add($"Respawn height {z.RespawnBelow} m is above the zone's floor: standing in it respawns.");

            // Every axis within the light's cube.
            float[] min = { float.MaxValue, float.MaxValue, float.MaxValue }, max = { float.MinValue, float.MinValue, float.MinValue };
            foreach (MapMesh m in model.Meshes)
                for (int i = 0; i < m.Positions.Length; i++)
                {
                    min[i % 3] = Math.Min(min[i % 3], m.Positions[i]);
                    max[i % 3] = Math.Max(max[i % 3], m.Positions[i]);
                }
            for (int k = 0; k < 3 && model.Meshes.Count > 0; k++)
                if (max[k] - min[k] > MaxExtent)
                    r.Errors.Add($"The map is {max[k] - min[k]:F0} m along {"XYZ"[k]}; at most {MaxExtent:F0} m fit the light.");
            if (!r.Ok)
                return r;

            // The lightmap atlas for the baked meshes that are drawn.
            var baked = new List<MapMesh>();
            foreach (MapMesh m in model.Meshes)
                if (m.Collide != MapCollide.Only && m.Shadows == MapShadows.Baked)
                    baked.Add(m);
            bool missing = baked.Exists(m => m.Uv1 == null);
            if (missing && unwrap != null)
                unwrap(baked);
            else if (missing)
                foreach (MapMesh m in baked)
                    if (m.Uv1 == null)
                    {
                        m.Shadows = MapShadows.Live;
                        r.Warnings.Add($"{m.Name}: no lightmap UVs, its shadow is live.");
                    }

            var drawn = new MapModel();
            drawn.Materials.AddRange(model.Materials);
            drawn.Textures.AddRange(model.Textures);
            foreach (MapMesh m in model.Meshes)
                if (m.Collide != MapCollide.Only)
                    drawn.Meshes.Add(m);
            CheckDrawn(drawn, r);
            if (!r.Ok)
                return r;

            Directory.CreateDirectory(folder);
            using (FileStream f = File.Create(Path.Combine(folder, MapPackage.ModelFile)))
                drawn.Write(f);
            using (FileStream f = File.Create(Path.Combine(folder, MapPackage.CollisionFile)))
                collision.Write(f);
            File.WriteAllText(Path.Combine(folder, MapPackage.ManifestFile), manifest.ToString(), new UTF8Encoding(false));
            string preview = Path.Combine(folder, MapPackage.PreviewFile);
            if (previewPng != null)
                File.WriteAllBytes(preview, previewPng);
            if (manifest.Sky != null)
                File.WriteAllBytes(Path.Combine(folder, manifest.Sky.Texture), skyPng);
            r.Package = MapPackage.Open(folder);
            r.Vdf = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + ".workshop.vdf";
            File.WriteAllText(r.Vdf, Vdf(r.Package, changeNote, ReadPublished(r.Vdf)), new UTF8Encoding(false));
            return r;
        }

        // What the game's glb reader refuses: too many parts, points or indices, textures too big or too many.
        static void CheckDrawn(MapModel drawn, Result r)
        {
            if (drawn.Meshes.Count > MapLimits.MaxNodes)
                r.Errors.Add($"{drawn.Meshes.Count} drawn parts (props included); the game loads at most {MapLimits.MaxNodes}: join meshes.");
            long vertices = 0, indices = 0;
            foreach (MapMesh m in drawn.Meshes)
            {
                vertices += m.VertexCount;
                indices += m.Indices.Length;
            }
            if (vertices > MapLimits.MaxVertices || indices > 3L * MapLimits.MaxTriangles)
                r.Errors.Add($"{vertices:N0} drawn points and {indices / 3:N0} triangles; the game loads at most " +
                             $"{MapLimits.MaxVertices:N0} and {MapLimits.MaxTriangles:N0}.");
            long pixels = 0, bytes = 0;
            for (int i = 0; i < drawn.Textures.Count; i++)
            {
                byte[] png = drawn.Textures[i];
                int width = png.Length >= 24 ? png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19] : 0;
                int height = png.Length >= 24 ? png[20] << 24 | png[21] << 16 | png[22] << 8 | png[23] : 0;
                if (width <= 0 || height <= 0 || width > MapLimits.MaxTextureSize || height > MapLimits.MaxTextureSize)
                    r.Errors.Add($"Texture {i + 1} is {width} × {height}; at most {MapLimits.MaxTextureSize} on a side.");
                pixels += (long)width * height;
                bytes += png.Length;
            }
            if (drawn.Textures.Count > MapLimits.MaxImages || pixels > MapLimits.MaxPixels || bytes > MapLimits.MaxImageBytes)
                r.Errors.Add($"{drawn.Textures.Count} textures, {pixels >> 20} M pixels, {bytes >> 20} MB; the game loads at most " +
                             $"{MapLimits.MaxImages}, {MapLimits.MaxPixels >> 20} M pixels and {MapLimits.MaxImageBytes >> 20} MB.");
        }

        // The sky's panorama: a PNG within the game's limits, ideally twice as wide as high (equirectangular).
        static void CheckSky(MapSky sky, byte[] png, Result r)
        {
            if (!MapManifest.ValidSkyFile(sky.Texture))
                r.Errors.Add($"Sky texture \"{sky.Texture}\": a .png name of letters, digits, '-' and '_'.");
            if (png == null || png.Length < 24 || png[1] != 'P' || png[2] != 'N' || png[3] != 'G')
            {
                r.Errors.Add("Map sky: its panorama is missing or not a PNG.");
                return;
            }
            int width = png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19];
            int height = png[20] << 24 | png[21] << 16 | png[22] << 8 | png[23];
            if (width < 4 || height < 2 || width > MapPackage.MaxSkyWidth || height > MapPackage.MaxSkyHeight)
                r.Errors.Add($"Map sky: the panorama is {width} × {height}, at most {MapPackage.MaxSkyWidth} × {MapPackage.MaxSkyHeight}.");
            else if (width != 2 * height)
                r.Warnings.Add($"Map sky: the panorama is {width} × {height}; an equirectangular one is twice as wide as high.");
        }

        /// <summary>The height of the highest solid triangle straight below a point, null if none.</summary>
        public static float? GroundBelow(MapCollision c, float x, float y, float z)
        {
            float? best = null;
            float[] v = c.Vertices;
            foreach (MapCollision.Chunk chunk in c.Chunks)
            {
                int[] t = chunk.Triangles;
                for (int i = 0; i < t.Length; i += 3)
                {
                    int a = 3 * t[i], b = 3 * t[i + 1], d = 3 * t[i + 2];
                    // Barycentric in the XZ plane, then the height on the triangle.
                    double x1 = v[b] - v[a], z1 = v[b + 2] - v[a + 2], x2 = v[d] - v[a], z2 = v[d + 2] - v[a + 2];
                    double det = x1 * z2 - x2 * z1;
                    if (Math.Abs(det) < 1e-12)
                        continue;
                    double px = x - v[a], pz = z - v[a + 2];
                    double u = (px * z2 - x2 * pz) / det, w = (x1 * pz - px * z1) / det;
                    if (u < 0 || w < 0 || u + w > 1)
                        continue;
                    float h = (float)(v[a + 1] + u * (v[b + 1] - v[a + 1]) + w * (v[d + 1] - v[a + 1]));
                    if (h <= y && (best == null || h > best.Value))
                        best = h;
                }
            }
            return best;
        }

        /// <summary>The SteamCMD item file: `workshop_build_item PATH` uploads the folder.</summary>
        public static string Vdf(MapPackage p, string changeNote, ulong published)
        {
            MapManifest m = p.Manifest;
            ulong item = m.WorkshopId != 0 ? m.WorkshopId : published;
            int visibility = m.Visibility == "public" ? 0 : m.Visibility == "friends" ? 1 : m.Visibility == "unlisted" ? 3 : 2;
            var sb = new StringBuilder();
            sb.Append("\"workshopitem\"\n{\n");
            void Key(string k, string v) => sb.Append("\t\"").Append(k).Append("\"\t\t\"").Append(Escape(v)).Append("\"\n");
            Key("appid", AppId.ToString(CultureInfo.InvariantCulture));
            Key("publishedfileid", item.ToString(CultureInfo.InvariantCulture));
            Key("contentfolder", HostPath(p.Folder));
            if (File.Exists(p.PreviewPath))
                Key("previewfile", HostPath(p.PreviewPath));
            Key("visibility", visibility.ToString(CultureInfo.InvariantCulture));
            Key("title", m.Title);
            Key("description", m.Description);
            Key("changenote", changeNote ?? "");
            sb.Append("}\n");
            return sb.ToString();
        }

        /// <summary>The item id SteamCMD wrote back into an existing vdf after its first upload, else 0.</summary>
        public static ulong ReadPublished(string vdf)
        {
            if (!File.Exists(vdf))
                return 0;
            foreach (string line in File.ReadAllLines(vdf))
            {
                string[] parts = line.Split('"');
                if (parts.Length >= 4 && parts[1] == "publishedfileid" && ulong.TryParse(parts[3], out ulong id))
                    return id;
            }
            return 0;
        }

        static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
    }
}
