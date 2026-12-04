using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KotH.MapFormat
{
    /// <summary>A map package: a folder with map.toml, map.glb, collision.bin and preview.png. Its
    /// id names it for every peer: "ws:ITEM@HASH" once uploaded, else "local:NAME@HASH"; HASH is
    /// the first 16 bytes of a SHA-256 over toml, collision, glb and the sky's PNG if it names one,
    /// so the same id means the same map to the byte.</summary>
    public sealed class MapPackage
    {
        public const string ManifestFile = "map.toml";
        public const string ModelFile = "map.glb";
        public const string CollisionFile = "collision.bin";
        public const string PreviewFile = "preview.png";

        /// <summary>The files the hash covers, in hash order.</summary>
        public static readonly string[] Hashed = { ManifestFile, CollisionFile, ModelFile };

        public string Folder { get; private set; }
        public MapManifest Manifest { get; private set; }
        public string Hash { get; private set; }
        public string Id { get; private set; }

        /// <summary>The Steam Workshop item it is (or was uploaded as), 0 for none.</summary>
        public ulong WorkshopItem { get; private set; }

        public string ModelPath => Path.Combine(Folder, ModelFile);
        public string CollisionPath => Path.Combine(Folder, CollisionFile);
        public string PreviewPath => Path.Combine(Folder, PreviewFile);

        /// <summary>The sky's panorama, null for the game's sky.</summary>
        public string SkyPath => Manifest.Sky != null ? Path.Combine(Folder, Manifest.Sky.Texture) : null;

        /// <summary>The largest sky panorama: 8192 × 4096 (128 MB decoded).</summary>
        public const int MaxSkyWidth = 8192, MaxSkyHeight = 4096;
        const long MaxSkyBytes = 64L << 20;

        /// <summary>Reads map.toml and hashes the package; throws with a reason a map maker can act on.
        /// The item comes from Steam for an installed one, else from map.toml or the vdf beside it.</summary>
        public static MapPackage Open(string folder, ulong workshopItem = 0)
        {
            folder = Path.GetFullPath(folder);
            string manifest = Path.Combine(folder, ManifestFile);
            if (!File.Exists(manifest))
                throw new FileNotFoundException($"{folder}: no {ManifestFile}");
            if (!File.Exists(Path.Combine(folder, CollisionFile)))
                throw new FileNotFoundException($"{folder}: no {CollisionFile}");
            foreach ((string name, long most) in Limits)
                if (new FileInfo(Path.Combine(folder, name)) is { Exists: true } file && file.Length > most)
                    throw new InvalidDataException($"{folder}: {name} has {file.Length >> 20} MB, at most {most >> 20} MB");
            // A broken or too big collision makes the package unreadable here, never a crash when a round loads it.
            using (FileStream collision = File.OpenRead(Path.Combine(folder, CollisionFile)))
                MapCollision.Read(collision);
            MapManifest m;
            try
            {
                m = MapManifest.Parse(File.ReadAllText(manifest, Encoding.UTF8));
            }
            catch (FormatException e)
            {
                throw new FormatException($"{manifest}: {e.Message}");
            }
            if (m.Sky != null)
                CheckSky(Path.Combine(folder, m.Sky.Texture));
            string hash = HashOf(folder, m.Sky?.Texture);
            ulong item = workshopItem != 0 ? workshopItem : m.WorkshopId != 0 ? m.WorkshopId
                       : MapBuilder.ReadPublished(folder.TrimEnd(Path.DirectorySeparatorChar) + ".workshop.vdf");
            return new MapPackage
            {
                Folder = folder,
                Manifest = m,
                Hash = hash,
                WorkshopItem = item,
                Id = (item != 0 ? "ws:" + item : "local:" + m.Name) + "@" + hash,
            };
        }

        // The most each file may weigh: map.toml is text, the others ten times the largest made yet.
        static readonly (string, long)[] Limits =
        {
            (ManifestFile, 1L << 20), (CollisionFile, 64L << 20), (ModelFile, 512L << 20), (PreviewFile, 8L << 20),
        };

        // The sky's PNG: there, not too heavy, its size (IHDR) within the largest.
        static void CheckSky(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                throw new FileNotFoundException($"{path}: the sky's texture is missing");
            if (file.Length > MaxSkyBytes)
                throw new InvalidDataException($"{path}: {file.Length >> 20} MB, at most {MaxSkyBytes >> 20} MB");
            var head = new byte[24];
            using (FileStream f = file.OpenRead())
                if (f.Read(head, 0, head.Length) != head.Length || head[1] != 'P' || head[2] != 'N' || head[3] != 'G')
                    throw new InvalidDataException($"{path}: the sky's texture is not a PNG");
            long width = (long)head[16] << 24 | (long)head[17] << 16 | (long)head[18] << 8 | head[19];
            long height = (long)head[20] << 24 | (long)head[21] << 16 | (long)head[22] << 8 | head[23];
            if (width < 4 || height < 2 || width > MaxSkyWidth || height > MaxSkyHeight)
                throw new InvalidDataException($"{path}: {width} × {height} pixels, the sky takes 4 × 2 to {MaxSkyWidth} × {MaxSkyHeight}");
        }

        /// <summary>The package's hash; with a sky (its file named in map.toml) that file too, so maps
        /// without one keep the hash they had before skies.</summary>
        public static string HashOf(string folder, string skyFile = null)
        {
            using (SHA256 sha = SHA256.Create())
            {
                string[] names = skyFile == null ? Hashed : new[] { ManifestFile, CollisionFile, ModelFile, skyFile };
                foreach (string name in names)
                {
                    string path = Path.Combine(folder, name);
                    byte[] bytes = File.Exists(path) ? File.ReadAllBytes(path) : new byte[0];
                    byte[] head = Encoding.UTF8.GetBytes(name + "\n" + bytes.Length + "\n");
                    sha.TransformBlock(head, 0, head.Length, null, 0);
                    sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                var sb = new StringBuilder();
                for (int i = 0; i < 16; i++)   // 128 bits: a forged package with another's id costs ~2^64 tries
                    sb.Append(sha.Hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>Whether a map name is a package id rather than a built-in map.</summary>
        public static bool IsId(string map) => map != null && map.IndexOf(':') > 0 && map.IndexOf('@') > 0;

        /// <summary>The HASH of an id, null for a built-in name.</summary>
        public static string HashOfId(string id) => IsId(id) ? id.Substring(id.LastIndexOf('@') + 1) : null;

        /// <summary>The workshop item of a "ws:" id, 0 otherwise.</summary>
        public static ulong WorkshopOf(string id)
        {
            if (id == null || !id.StartsWith("ws:"))
                return 0;
            int at = id.IndexOf('@');
            ulong.TryParse(id.Substring(3, (at < 0 ? id.Length : at) - 3), out ulong item);
            return item;
        }

        /// <summary>Where the player's own maps live: ~/.local/share/KotH/maps, %LOCALAPPDATA%\KotH\maps.</summary>
        public static string UserFolder()
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(data, "KotH", "maps");
        }

        /// <summary>Every package folder right below a folder (sorted), broken ones included.</summary>
        public static List<string> FoldersIn(string root)
        {
            var list = new List<string>();
            if (!Directory.Exists(root))
                return list;
            foreach (string d in Directory.GetDirectories(root))
                if (File.Exists(Path.Combine(d, ManifestFile)))
                    list.Add(d);
            list.Sort(StringComparer.Ordinal);
            return list;
        }
    }
}
