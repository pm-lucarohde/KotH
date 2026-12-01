using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using KotH.MapFormat;

namespace KotH.Client.CustomMaps
{
    /// <summary>Reads map.glb as MapModel.Write lays it out (one node and mesh per object, float
    /// attributes, uint indices, PNG images in the binary chunk). JsonDocument keeps it free of
    /// reflection for AOT; anything malformed is an InvalidDataException naming what.</summary>
    public static class MapGlbReader
    {
        // Textures in all: 64 images, 3 × 4096² pixels (~200 MB decoded), far above a real map.
        const int MaxImages = 64;
        const long MaxPixels = 3L * 4096 * 4096;

        public static MapModel Read(string path)
        {
            byte[] file = File.ReadAllBytes(path);   // MapPackage.Open bounds its size
            if (file.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(file) != 0x46546C67)
                throw new InvalidDataException($"{path}: not a glb");
            int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12));
            if (jsonLength <= 0 || 20L + jsonLength > file.Length)
                throw new InvalidDataException($"{path}: broken JSON chunk");
            int at = 20 + jsonLength;
            ReadOnlyMemory<byte> bin = ReadOnlyMemory<byte>.Empty;
            if (at + 8L <= file.Length)
            {
                int binLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at));
                if (binLength < 0 || at + 8L + binLength > file.Length)
                    throw new InvalidDataException($"{path}: broken binary chunk");
                bin = file.AsMemory(at + 8, binLength);
            }
            try
            {
                using JsonDocument doc = JsonDocument.Parse(file.AsMemory(20, jsonLength));
                return Parse(doc.RootElement, bin);
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
                                      or IndexOutOfRangeException or FormatException or ArgumentException)
            {
                throw new InvalidDataException($"{path}: {e.Message}", e);   // a wrong kind, index or number in the JSON
            }
        }

        static MapModel Parse(JsonElement root, ReadOnlyMemory<byte> bin)
        {
            var model = new MapModel();
            JsonElement views = Get(root, "bufferViews"), accessors = Get(root, "accessors");

            ReadOnlySpan<byte> View(int index)
            {
                JsonElement v = views[index];
                int offset = v.TryGetProperty("byteOffset", out JsonElement o) ? o.GetInt32() : 0;
                int length = v.GetProperty("byteLength").GetInt32();
                if (offset < 0 || length < 0 || (long)offset + length > bin.Length)
                    throw new InvalidDataException("buffer view out of range");
                return bin.Span.Slice(offset, length);
            }

            long pixels = 0;
            if (root.TryGetProperty("images", out JsonElement images))
                foreach (JsonElement image in images.EnumerateArray())
                {
                    ReadOnlySpan<byte> png = View(image.GetProperty("bufferView").GetInt32());
                    // IHDR's width and height (bytes 16 to 24); MapTextures checks the rest when it decodes.
                    if (png.Length >= 24)
                        pixels += (long)BinaryPrimitives.ReadUInt32BigEndian(png[16..]) * BinaryPrimitives.ReadUInt32BigEndian(png[20..]);
                    if (model.Textures.Count >= MaxImages || pixels > MaxPixels)
                        throw new InvalidDataException($"textures: at most {MaxImages} images and {MaxPixels >> 20} M pixels in all");
                    model.Textures.Add(png.ToArray());
                }
            var textureImage = new List<int>();
            if (root.TryGetProperty("textures", out JsonElement textures))
                foreach (JsonElement t in textures.EnumerateArray())
                    textureImage.Add(t.GetProperty("source").GetInt32());
            int Texture(JsonElement holder, string name)
                => holder.TryGetProperty(name, out JsonElement t) ? textureImage[t.GetProperty("index").GetInt32()] : -1;

            foreach (JsonElement m in Get(root, "materials").EnumerateArray())
            {
                var mat = new MapMaterial { Name = m.TryGetProperty("name", out JsonElement n) ? n.GetString() : "Material" };
                if (m.TryGetProperty("pbrMetallicRoughness", out JsonElement pbr))
                {
                    if (pbr.TryGetProperty("baseColorFactor", out JsonElement c) && c.GetArrayLength() == 4)
                        for (int i = 0; i < 4; i++)
                            mat.Color[i] = c[i].GetSingle();
                    mat.ColorTexture = Texture(pbr, "baseColorTexture");
                    mat.Metalness = pbr.TryGetProperty("metallicFactor", out JsonElement mf) ? mf.GetSingle() : 1f;
                    mat.Roughness = pbr.TryGetProperty("roughnessFactor", out JsonElement rf) ? rf.GetSingle() : 1f;
                }
                mat.NormalTexture = Texture(m, "normalTexture");
                if (m.TryGetProperty("extras", out JsonElement extras))
                {
                    if (extras.TryGetProperty("template", out JsonElement t))
                        mat.Template = t.GetString();
                    if (extras.TryGetProperty("textureScale", out JsonElement s))
                        mat.TextureScale = s.GetSingle();
                }
                model.Materials.Add(mat);
            }

            float[] Floats(int accessor, int width)
            {
                JsonElement a = accessors[accessor];
                if (a.GetProperty("componentType").GetInt32() != 5126)
                    throw new InvalidDataException("attribute not float");
                int count = a.GetProperty("count").GetInt32();
                ReadOnlySpan<byte> bytes = View(a.GetProperty("bufferView").GetInt32());
                if (count < 0 || bytes.Length < (long)count * width * 4)
                    throw new InvalidDataException("attribute shorter than its count");
                return MemoryMarshal.Cast<byte, float>(bytes[..(count * width * 4)]).ToArray();
            }

            JsonElement meshes = Get(root, "meshes");
            foreach (JsonElement node in Get(root, "nodes").EnumerateArray())
            {
                JsonElement mesh = meshes[node.GetProperty("mesh").GetInt32()];
                JsonElement prim = mesh.GetProperty("primitives")[0];
                JsonElement attributes = prim.GetProperty("attributes");
                var m = new MapMesh
                {
                    Name = node.TryGetProperty("name", out JsonElement n) ? n.GetString() : "Mesh",
                    Material = prim.TryGetProperty("material", out JsonElement mat) ? mat.GetInt32() : 0,
                    Positions = Floats(attributes.GetProperty("POSITION").GetInt32(), 3),
                };
                if (attributes.TryGetProperty("NORMAL", out JsonElement nrm))
                    m.Normals = Floats(nrm.GetInt32(), 3);
                if (attributes.TryGetProperty("TEXCOORD_0", out JsonElement uv0))
                    m.Uv0 = Floats(uv0.GetInt32(), 2);
                if (attributes.TryGetProperty("TEXCOORD_1", out JsonElement uv1))
                    m.Uv1 = Floats(uv1.GetInt32(), 2);
                int vertices = m.VertexCount;
                if (m.Normals != null && m.Normals.Length != vertices * 3 || m.Uv0 != null && m.Uv0.Length != vertices * 2
                    || m.Uv1 != null && m.Uv1.Length != vertices * 2)
                    throw new InvalidDataException($"{m.Name}: attributes of different lengths");
                JsonElement ia = accessors[prim.GetProperty("indices").GetInt32()];
                if (ia.GetProperty("componentType").GetInt32() != 5125)
                    throw new InvalidDataException("indices not uint32");
                int count = ia.GetProperty("count").GetInt32();
                ReadOnlySpan<byte> ib = View(ia.GetProperty("bufferView").GetInt32());
                if (count < 0 || ib.Length < (long)count * 4)
                    throw new InvalidDataException("indices shorter than their count");
                m.Indices = MemoryMarshal.Cast<byte, int>(ib[..(count * 4)]).ToArray();
                foreach (int i in m.Indices)
                    if ((uint)i >= (uint)m.VertexCount)
                        throw new InvalidDataException($"{m.Name}: index out of range");
                if (m.Material < 0 || m.Material >= model.Materials.Count)
                    throw new InvalidDataException($"{m.Name}: no material");
                if (node.TryGetProperty("extras", out JsonElement extras))
                {
                    if (extras.TryGetProperty("shadows", out JsonElement s))
                        m.Shadows = s.GetString() switch { "live" => MapShadows.Live, "off" => MapShadows.Off, _ => MapShadows.Baked };
                    if (extras.TryGetProperty("collide", out JsonElement c))
                        m.Collide = c.GetString() switch { "none" => MapCollide.None, "only" => MapCollide.Only, _ => MapCollide.Mesh };
                }
                model.Meshes.Add(m);
            }
            return model;
        }

        static JsonElement Get(JsonElement root, string name)
            => root.TryGetProperty(name, out JsonElement e) ? e : throw new InvalidDataException($"glb without {name}");
    }
}
