using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Skyboxes;
using Stride.Shaders;
using Half = System.Half;

namespace KotH.Client.CustomMaps
{
    /// <summary>A custom map's sky from its equirectangular PNG ([sky] in map.toml), made once on the CPU as the
    /// map loads: the background cube, the light as Stride's skybox build makes it (SH order 3 with the Lambert
    /// kernel, a GGX cube with roughness over its mips) and the horizon's colour for the fog. The picture's
    /// middle column looks along -Z (yaw 0), its right half towards +X; its top row is the zenith.</summary>
    public sealed class PanoramaSky : IDisposable
    {
        /// <summary>The cube drawn behind the map, sRGB as the PNG.</summary>
        public Texture Background { get; private set; }

        /// <summary>For LightVoxel.Sky: the diffuse SH and the specular cube.</summary>
        public Skybox Light { get; private set; }

        /// <summary>The mean linear colour 0 to 10 degrees above the horizon.</summary>
        public Color3 Horizon { get; private set; }

        /// <summary>The SH colours as the skybox holds them (for the check against the game's sky).</summary>
        public Color3[] Harmonics { get; private set; }

        Texture specular;

        // The light's cube: 128² as mip 0 (the game's sky has 256², the PNG's sky is smoother), down to 1².
        const int LightSize = 128, MaxBackground = 1024, MinBackground = 64, GgxSamples = 256;

        static readonly float[] Linear = SrgbTable();

        public static PanoramaSky Build(GraphicsDevice device, byte[] png)
        {
            byte[] rgba = MapTextures.Decode(png, out int width, out int height,
                                             KotH.MapFormat.MapPackage.MaxSkyWidth, KotH.MapFormat.MapPackage.MaxSkyHeight);
            var picture = new Panorama(rgba, width, height);
            var sky = new PanoramaSky();
            try
            {
                sky.Background = BackgroundCube(device, picture);
                float[][][] light = LightCube(picture);
                sky.Harmonics = Harmonics9(light[0]);
                sky.Horizon = HorizonColour(light[0]);
                sky.specular = SpecularCube(device, light);
                sky.Light = new Skybox();
                sky.Light.DiffuseLightingParameters.Set(SkyboxKeys.Shader, new ShaderClassSource("SphericalHarmonicsEnvironmentColor", 3));
                sky.Light.DiffuseLightingParameters.Set(SphericalHarmonicsEnvironmentColorKeys.SphericalColors, sky.Harmonics);
                sky.Light.SpecularLightingParameters.Set(SkyboxKeys.Shader, new ShaderClassSource("RoughnessCubeMapEnvironmentColor"));
                sky.Light.SpecularLightingParameters.Set(SkyboxKeys.CubeMap, sky.specular);
                return sky;
            }
            catch
            {
                sky.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Background?.Dispose();
            specular?.Dispose();
            Background = specular = null;
            Light = null;
        }

        // The panorama's pixels, sampled bilinearly in a world direction (wrapping round, clamped at the poles).
        sealed class Panorama
        {
            readonly byte[] rgba;
            readonly int width, height;

            public Panorama(byte[] rgba, int width, int height) => (this.rgba, this.width, this.height) = (rgba, width, height);

            public int Width => width;

            void Corners(Vector3 d, out int i0, out int i1, out int j0, out int j1, out float fx, out float fy)
            {
                float u = 0.5f + MathF.Atan2(d.X, -d.Z) / (2f * MathF.PI);
                float v = 0.5f - MathF.Asin(Math.Clamp(d.Y, -1f, 1f)) / MathF.PI;
                float x = u * width - 0.5f, y = v * height - 0.5f;
                int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
                fx = x - x0;
                fy = y - y0;
                i0 = ((x0 % width) + width) % width;
                i1 = (i0 + 1) % width;
                j0 = Math.Clamp(y0, 0, height - 1);
                j1 = Math.Clamp(y0 + 1, 0, height - 1);
            }

            /// <summary>Linear colour.</summary>
            public Vector3 Light(Vector3 d)
            {
                Corners(d, out int i0, out int i1, out int j0, out int j1, out float fx, out float fy);
                Vector3 top = Vector3.Lerp(Texel(j0 * width + i0), Texel(j0 * width + i1), fx);
                Vector3 bottom = Vector3.Lerp(Texel(j1 * width + i0), Texel(j1 * width + i1), fx);
                return Vector3.Lerp(top, bottom, fy);
            }

            /// <summary>sRGB colour 0 to 255, as the picture stores it.</summary>
            public Vector3 Shown(Vector3 d)
            {
                Corners(d, out int i0, out int i1, out int j0, out int j1, out float fx, out float fy);
                Vector3 top = Vector3.Lerp(Bytes(j0 * width + i0), Bytes(j0 * width + i1), fx);
                Vector3 bottom = Vector3.Lerp(Bytes(j1 * width + i0), Bytes(j1 * width + i1), fx);
                return Vector3.Lerp(top, bottom, fy);
            }

            Vector3 Texel(int p) => new Vector3(Linear[rgba[4 * p]], Linear[rgba[4 * p + 1]], Linear[rgba[4 * p + 2]]);

            Vector3 Bytes(int p) => new Vector3(rgba[4 * p], rgba[4 * p + 1], rgba[4 * p + 2]);
        }

        // Face f's texel centre (i, j) of n in cube space, as Tools/maps/Sky.cs and Stride's prefilters.
        static Vector3 CubeDirection(int f, float i, float j, int n)
        {
            float s = 2f * (i + 0.5f) / n - 1f, t = 2f * (j + 0.5f) / n - 1f;
            return f switch
            {
                0 => new Vector3(1, -t, -s), 1 => new Vector3(-1, -t, s), 2 => new Vector3(s, 1, t),
                3 => new Vector3(s, -1, -t), 4 => new Vector3(s, -t, 1), _ => new Vector3(-s, -t, -1),
            };
        }

        // Stride samples a cube at (x, y, -z) of the world direction: cube space to world.
        static Vector3 World(Vector3 cube) => Vector3.Normalize(new Vector3(cube.X, cube.Y, -cube.Z));

        // A quarter of the picture's width per face (a power of two, 64 to 1024), 2 × 2 samples when it is wider.
        static Texture BackgroundCube(GraphicsDevice device, Panorama picture)
        {
            int n = MinBackground;
            while (n * 2 <= Math.Min(MaxBackground, picture.Width / 4))
                n *= 2;
            int samples = picture.Width / 4 > n ? 2 : 1;
            var faces = new byte[6][];
            for (int f = 0; f < 6; f++)
                faces[f] = new byte[n * n * 4];
            Parallel.For(0, 6 * n, row =>
            {
                int f = row / n, j = row % n;
                byte[] face = faces[f];
                for (int i = 0; i < n; i++)
                {
                    Vector3 sum = Vector3.Zero;
                    for (int b = 0; b < samples; b++)
                        for (int a = 0; a < samples; a++)
                            sum += picture.Shown(World(CubeDirection(f, i + (a + 0.5f) / samples - 0.5f, j + (b + 0.5f) / samples - 0.5f, n)));
                    sum /= samples * samples;
                    int o = (j * n + i) * 4;
                    face[o] = (byte)Math.Clamp(sum.X + 0.5f, 0f, 255f);
                    face[o + 1] = (byte)Math.Clamp(sum.Y + 0.5f, 0f, 255f);
                    face[o + 2] = (byte)Math.Clamp(sum.Z + 0.5f, 0f, 255f);
                    face[o + 3] = 255;
                }
            });
            return Upload(device, n, 1, PixelFormat.R8G8B8A8_UNorm_SRgb, (f, m) => faces[f], 4);
        }

        // Linear RGB per face, mip 0 at LightSize with 4 × 4 samples per texel, then boxed down to 1².
        static float[][][] LightCube(Panorama picture)
        {
            int mips = MipCount(LightSize);
            var cube = new float[mips][][];
            cube[0] = new float[6][];
            for (int f = 0; f < 6; f++)
                cube[0][f] = new float[LightSize * LightSize * 3];
            Parallel.For(0, 6 * LightSize, row =>
            {
                int f = row / LightSize, j = row % LightSize;
                for (int i = 0; i < LightSize; i++)
                {
                    Vector3 sum = Vector3.Zero;
                    for (int b = 0; b < 4; b++)
                        for (int a = 0; a < 4; a++)
                            sum += picture.Light(World(CubeDirection(f, i + (a + 0.5f) / 4f - 0.5f, j + (b + 0.5f) / 4f - 0.5f, LightSize)));
                    Put(cube[0][f], j * LightSize + i, sum / 16f);
                }
            });
            for (int m = 1, n = LightSize / 2; m < mips; m++, n /= 2)
            {
                cube[m] = new float[6][];
                for (int f = 0; f < 6; f++)
                {
                    float[] src = cube[m - 1][f], dst = cube[m][f] = new float[n * n * 3];
                    for (int j = 0; j < n; j++)
                        for (int i = 0; i < n; i++)
                            for (int c = 0; c < 3; c++)
                            {
                                int w = 2 * n;
                                dst[(j * n + i) * 3 + c] = 0.25f * (src[(2 * j * w + 2 * i) * 3 + c] + src[(2 * j * w + 2 * i + 1) * 3 + c]
                                                                  + src[((2 * j + 1) * w + 2 * i) * 3 + c] + src[((2 * j + 1) * w + 2 * i + 1) * 3 + c]);
                            }
                }
            }
            return cube;
        }

        // Stride's LambertianPrefilteringSHNoCompute on the CPU: every texel weighted by its solid angle,
        // the cosine kernel per band, then SphericalHarmonics.BaseCoefficients as SkyboxGenerator does.
        static Color3[] Harmonics9(float[][] faces)
        {
            float[] kernel = { 1f, 2f / 3f, 2f / 3f, 2f / 3f, 0.25f, 0.25f, 0.25f, 0.25f, 0.25f };
            var sums = new double[6, 28];
            Parallel.For(0, 6, f =>
            {
                Span<float> basis = stackalloc float[9];
                for (int j = 0; j < LightSize; j++)
                    for (int i = 0; i < LightSize; i++)
                    {
                        float s = 2f * (i + 0.5f) / LightSize - 1f, t = 2f * (j + 0.5f) / LightSize - 1f;
                        float dist = 1f + s * s + t * t;
                        float weight = 4f / (MathF.Sqrt(dist) * dist);
                        Basis(Vector3.Normalize(CubeDirection(f, i, j, LightSize)), basis);
                        Vector3 radiance = Get(faces[f], j * LightSize + i);
                        for (int c = 0; c < 9; c++)
                        {
                            float k = kernel[c] * basis[c] * weight;
                            sums[f, 3 * c] += k * radiance.X;
                            sums[f, 3 * c + 1] += k * radiance.Y;
                            sums[f, 3 * c + 2] += k * radiance.Z;
                        }
                        sums[f, 27] += weight;
                    }
            });
            double total = 0;
            for (int f = 0; f < 6; f++)
                total += sums[f, 27];
            var colours = new Color3[9];
            for (int c = 0; c < 9; c++)
            {
                double r = 0, g = 0, b = 0;
                for (int f = 0; f < 6; f++)
                {
                    r += sums[f, 3 * c];
                    g += sums[f, 3 * c + 1];
                    b += sums[f, 3 * c + 2];
                }
                double scale = 4.0 * Math.PI / total * SphericalHarmonics.BaseCoefficients[c];
                colours[c] = new Color3((float)(r * scale), (float)(g * scale), (float)(b * scale));
            }
            return colours;
        }

        // SphericalHarmonicsBase<3>.EvaluateSHBases.
        static void Basis(Vector3 d, Span<float> y)
        {
            const float Pi4 = 4f * MathF.PI, Pi16 = 16f * MathF.PI;
            y[0] = 1f / (2f * MathF.Sqrt(MathF.PI));
            y[1] = -MathF.Sqrt(3f / Pi4) * d.Y;
            y[2] = MathF.Sqrt(3f / Pi4) * d.Z;
            y[3] = -MathF.Sqrt(3f / Pi4) * d.X;
            y[4] = MathF.Sqrt(15f / Pi4) * d.Y * d.X;
            y[5] = -MathF.Sqrt(15f / Pi4) * d.Y * d.Z;
            y[6] = MathF.Sqrt(5f / Pi16) * (3f * d.Z * d.Z - 1f);
            y[7] = -MathF.Sqrt(15f / Pi4) * d.X * d.Z;
            y[8] = MathF.Sqrt(15f / Pi16) * (d.X * d.X - d.Y * d.Y);
        }

        // The mean over the band 0 to 10 degrees up, each texel by its solid angle.
        static Color3 HorizonColour(float[][] faces)
        {
            float top = MathF.Sin(10f * MathF.PI / 180f);
            Vector3 sum = Vector3.Zero;
            float total = 0f;
            for (int f = 0; f < 6; f++)
                for (int j = 0; j < LightSize; j++)
                    for (int i = 0; i < LightSize; i++)
                    {
                        Vector3 c = CubeDirection(f, i, j, LightSize);
                        float up = World(c).Y;
                        if (up < 0f || up > top)
                            continue;
                        float dist = c.LengthSquared();
                        float weight = 1f / (dist * MathF.Sqrt(dist));
                        sum += Get(faces[f], j * LightSize + i) * weight;
                        total += weight;
                    }
            sum /= Math.Max(total, 1e-6f);
            return new Color3(sum.X, sum.Y, sum.Z);
        }

        // Stride's RadiancePrefilteringGGXNoCompute on the CPU: mip 0 as it is, then GGX with roughness rising
        // linearly to 1 at the last mip, each sample from the source mip its solid angle asks for.
        static Texture SpecularCube(GraphicsDevice device, float[][][] light)
        {
            int mips = light.Length;
            var levels = new Half[mips][][];
            levels[0] = new Half[6][];
            for (int f = 0; f < 6; f++)
                levels[0][f] = ToHalf(light[0][f]);
            float omegaP = 4f * MathF.PI / (6f * LightSize * LightSize);
            for (int m = 1; m < mips; m++)
            {
                int n = LightSize >> m;
                float roughness = (float)m / (mips - 1), alpha = roughness * roughness;
                var faces = levels[m] = new Half[6][];
                for (int f = 0; f < 6; f++)
                    faces[f] = new Half[n * n * 4];
                Parallel.For(0, 6 * n, row =>
                {
                    int f = row / n, j = row % n;
                    for (int i = 0; i < n; i++)
                    {
                        Vector3 r = Vector3.Normalize(CubeDirection(f, i, j, n));
                        Vector3 up = MathF.Abs(r.Z) < 0.999f ? Vector3.UnitZ : Vector3.UnitX;
                        Vector3 tx = Vector3.Normalize(Vector3.Cross(up, r)), ty = Vector3.Cross(r, tx);
                        Vector3 sum = Vector3.Zero;
                        float total = 0f;
                        for (int k = 0; k < GgxSamples; k++)
                        {
                            float xu = RadicalInverse(k), xv = (k + 0.5f) / GgxSamples;
                            float phi = 2f * MathF.PI * xu;
                            float cos = MathF.Sqrt((1f - xv) / (1f + (alpha * alpha - 1f) * xv)), sin = MathF.Sqrt(1f - cos * cos);
                            Vector3 h = tx * (sin * MathF.Cos(phi)) + ty * (sin * MathF.Sin(phi)) + r * cos;
                            Vector3 l = 2f * Vector3.Dot(r, h) * h - r;
                            float nol = Math.Clamp(Vector3.Dot(r, l), 0f, 1f);
                            if (nol <= 0f)
                                continue;
                            float a2 = alpha * alpha, d = MathF.Max(nol * nol * (a2 - 1f) + 1f, 1e-4f);
                            float pdf = a2 / (MathF.PI * d * d) / 4f;
                            float omegaS = 1f / (GgxSamples * pdf);
                            float level = Math.Clamp(0.5f * MathF.Log2(omegaS / omegaP), 0f, mips - 1);
                            sum += Sample(light, l, level) * nol;
                            total += nol;
                        }
                        sum /= MathF.Max(total, 1e-6f);
                        int o = (j * n + i) * 4;
                        faces[f][o] = (Half)sum.X;
                        faces[f][o + 1] = (Half)sum.Y;
                        faces[f][o + 2] = (Half)sum.Z;
                        faces[f][o + 3] = (Half)1f;
                    }
                });
            }
            return Upload(device, LightSize, mips, PixelFormat.R16G16B16A16_Float, (f, m) => levels[m][f], 8);
        }

        // Trilinear: bilinear in the two mips round level (clamped at the face's edges).
        static Vector3 Sample(float[][][] cube, Vector3 d, float level)
        {
            int m0 = (int)level, m1 = Math.Min(m0 + 1, cube.Length - 1);
            Vector3 a = SampleMip(cube[m0], LightSize >> m0, d);
            return m1 == m0 ? a : Vector3.Lerp(a, SampleMip(cube[m1], LightSize >> m1, d), level - m0);
        }

        static Vector3 SampleMip(float[][] faces, int n, Vector3 d)
        {
            Vector3 a = new Vector3(MathF.Abs(d.X), MathF.Abs(d.Y), MathF.Abs(d.Z));
            int f;
            float s, t;
            if (a.X >= a.Y && a.X >= a.Z) { f = d.X > 0 ? 0 : 1; s = (d.X > 0 ? -d.Z : d.Z) / a.X; t = -d.Y / a.X; }
            else if (a.Y >= a.Z) { f = d.Y > 0 ? 2 : 3; s = d.X / a.Y; t = (d.Y > 0 ? d.Z : -d.Z) / a.Y; }
            else { f = d.Z > 0 ? 4 : 5; s = (d.Z > 0 ? d.X : -d.X) / a.Z; t = -d.Y / a.Z; }
            float x = Math.Clamp((s + 1f) * 0.5f * n - 0.5f, 0f, n - 1), y = Math.Clamp((t + 1f) * 0.5f * n - 0.5f, 0f, n - 1);
            int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, n - 1), y1 = Math.Min(y0 + 1, n - 1);
            float fx = x - x0, fy = y - y0;
            float[] face = faces[f];
            Vector3 top = Vector3.Lerp(Get(face, y0 * n + x0), Get(face, y0 * n + x1), fx);
            Vector3 bottom = Vector3.Lerp(Get(face, y1 * n + x0), Get(face, y1 * n + x1), fx);
            return Vector3.Lerp(top, bottom, fy);
        }

        static float RadicalInverse(int k)
        {
            float u = 0f, p = 0.5f;
            for (int kk = k; kk > 0; p *= 0.5f, kk >>= 1)
                if ((kk & 1) != 0)
                    u += p;
            return u;
        }

        static Half[] ToHalf(float[] rgb)
        {
            var half = new Half[rgb.Length / 3 * 4];
            for (int p = 0; p < rgb.Length / 3; p++)
            {
                half[4 * p] = (Half)rgb[3 * p];
                half[4 * p + 1] = (Half)rgb[3 * p + 1];
                half[4 * p + 2] = (Half)rgb[3 * p + 2];
                half[4 * p + 3] = (Half)1f;
            }
            return half;
        }

        // A cube from face × mip arrays (subresource face * mips + mip), pinned while Stride copies them.
        static Texture Upload<T>(GraphicsDevice device, int size, int mips, PixelFormat format, Func<int, int, T[]> data, int texelBytes)
            where T : struct
        {
            var handles = new GCHandle[6 * mips];
            var boxes = new DataBox[6 * mips];
            try
            {
                for (int f = 0; f < 6; f++)
                    for (int m = 0; m < mips; m++)
                    {
                        int n = Math.Max(1, size >> m);
                        GCHandle h = handles[f * mips + m] = GCHandle.Alloc(data(f, m), GCHandleType.Pinned);
                        boxes[f * mips + m] = new DataBox(h.AddrOfPinnedObject(), n * texelBytes, n * n * texelBytes);
                    }
                var description = TextureDescription.NewCube(size, mips, format, TextureFlags.ShaderResource, GraphicsResourceUsage.Immutable);
                return Texture.New(device, description, boxes);
            }
            finally
            {
                foreach (GCHandle h in handles)
                    if (h.IsAllocated)
                        h.Free();
            }
        }

        static int MipCount(int size)
        {
            int count = 1;
            while (size > 1)
            {
                size >>= 1;
                count++;
            }
            return count;
        }

        static void Put(float[] rgb, int p, Vector3 c)
        {
            rgb[3 * p] = c.X;
            rgb[3 * p + 1] = c.Y;
            rgb[3 * p + 2] = c.Z;
        }

        static Vector3 Get(float[] rgb, int p) => new Vector3(rgb[3 * p], rgb[3 * p + 1], rgb[3 * p + 2]);

        static float[] SrgbTable()
        {
            var table = new float[256];
            for (int i = 0; i < 256; i++)
            {
                float c = i / 255f;
                table[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
            }
            return table;
        }
    }
}
