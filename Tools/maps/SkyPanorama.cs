#!/usr/bin/env -S dotnet run
// The game's sky (KotH.Game/Resources/Sky.dds) as a custom map's [sky] panorama: equirectangular, middle = -Z,
// right = +X, top = zenith; the background's light (Sky × 0.35) in sRGB. A map with it looks as the game's sky.
//   dotnet run Tools/maps/SkyPanorama.cs -- OUT.png [WIDTH=2048]
#:include ../Common/Png.cs
using System;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using KotH.Tools;

const float Background = 0.35f;   // MainScene's BackgroundComponent intensity
string root = Path.GetFullPath(Path.Combine(Here(), "../.."));
string outPath = args.Length > 0 ? args[0] : Path.Combine(root, ".work/sky/GameSky.png");
int width = args.Length > 1 ? int.Parse(args[1]) : 2048, height = width / 2;

// Sky.dds: DX10 header, a cube of n² RGBA half, one mip (Tools/maps/Sky.cs).
byte[] dds = File.ReadAllBytes(Path.Combine(root, "KotH.Game/Resources/Sky.dds"));
int n = BitConverter.ToInt32(dds, 12);
var cube = new Vector3[6 * n * n];
for (int i = 0; i < cube.Length; i++)
{
    int b = 148 + i * 8;
    cube[i] = new Vector3((float)BitConverter.ToHalf(dds, b), (float)BitConverter.ToHalf(dds, b + 2), (float)BitConverter.ToHalf(dds, b + 4));
}

var png = new Png(width, height, 3);
Parallel.For(0, height, y =>
{
    float elevation = MathF.PI * (0.5f - (y + 0.5f) / height);
    for (int x = 0; x < width; x++)
    {
        float azimuth = 2f * MathF.PI * ((x + 0.5f) / width - 0.5f);
        var world = new Vector3(MathF.Sin(azimuth) * MathF.Cos(elevation), MathF.Sin(elevation), -MathF.Cos(azimuth) * MathF.Cos(elevation));
        // Stride samples the cube at (x, y, -z) of the world direction.
        Vector3 c = Lookup(cube, n, new Vector3(world.X, world.Y, -world.Z)) * Background;
        int o = (y * width + x) * 3;
        png.Pixels[o] = Srgb(c.X);
        png.Pixels[o + 1] = Srgb(c.Y);
        png.Pixels[o + 2] = Srgb(c.Z);
    }
});
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
png.Write(outPath);
Console.WriteLine($"{outPath}: {width} × {height}");

static byte Srgb(float linear)
{
    float c = Math.Clamp(linear, 0f, 1f);
    float s = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
    return (byte)MathF.Round(s * 255f);
}

// Bilinear inside the face of cube direction d (clamped at its edges).
static Vector3 Lookup(Vector3[] cube, int n, Vector3 d)
{
    Vector3 a = Vector3.Abs(d);
    int f; float s, t;
    if (a.X >= a.Y && a.X >= a.Z) { f = d.X > 0 ? 0 : 1; s = (d.X > 0 ? -d.Z : d.Z) / a.X; t = -d.Y / a.X; }
    else if (a.Y >= a.Z) { f = d.Y > 0 ? 2 : 3; s = d.X / a.Y; t = (d.Y > 0 ? d.Z : -d.Z) / a.Y; }
    else { f = d.Z > 0 ? 4 : 5; s = (d.Z > 0 ? d.X : -d.X) / a.Z; t = -d.Y / a.Z; }
    float x = Math.Clamp((s + 1) / 2 * n - 0.5f, 0, n - 1), y = Math.Clamp((t + 1) / 2 * n - 0.5f, 0, n - 1);
    int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, n - 1), y1 = Math.Min(y0 + 1, n - 1);
    float fx = x - x0, fy = y - y0;
    Vector3 At(int i, int j) => cube[(f * n + j) * n + i];
    return Vector3.Lerp(Vector3.Lerp(At(x0, y0), At(x1, y0), fx), Vector3.Lerp(At(x0, y1), At(x1, y1), fx), fy);
}

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path);
