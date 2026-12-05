#!/usr/bin/env -S dotnet run
// Map "Pyramid" after the KotH map koth_map_minecraftinfinity (used with its author's permission): a Mexican Maya
// step pyramid in a walled garden, keeping the source's layout (PyramidSource.txt, 1 m across, 0.8 m high) and
// old collision hulls. Writes Pyramid.glb, PyramidTerrain.bin and the far trees' TreeImpostors(Normal).png.
//   dotnet run Tools/maps/Pyramid.cs   then Tools/maps/MapUV --map Pyramid
#:project ../../KotH.MapFormat/KotH.MapFormat.csproj
#:include ArenaShapes.cs
#:include MountainTerrain.cs
#:include Impostors.cs
#:include ../Common/Py.cs
#:include ../Common/Libm.cs
#:include ../Common/Glb.cs
#:include ../Common/Png.cs
#:property ServerGarbageCollection=true
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using KotH.MapFormat;
using System.Globalization;
using KotH.Tools;
using KotH.Tools.Maps;

// The source text has decimal points, whatever the machine's language.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string root = Path.GetFullPath(Path.Combine(Here(), "../.."));
var arena = new Arena();
var chunky = Arena.Chamfered;

// ---- the grid: block (x, y, z) of the source spans x +- 0.5, z +- 0.5 and heights y * 0.8 to (y + 1) * 0.8;
// the ground layer is y -1, its top height 0. The beacon's column is x = z = 0 ----
const double Rise = 0.8;
double H(double y) => y * Rise;

string[] source = File.ReadAllLines(Path.Combine(Here(), "PyramidSource.txt"));
string[] Section(string name)
{
    int at = Array.FindIndex(source, l => l.StartsWith($"[{name}]"));
    return [.. source.Skip(at + 1).TakeWhile(l => !l.StartsWith('['))];
}

// A box from (x0, y0, z0) to (x1, y1, z1), its upright edges cut by c (c = 0: crisp 12-triangle box).
void Box(string material, double x0, double x1, double y0, double y1, double z0, double z1, bool solid = true, double c = 0,
         (double, double, double, double)? colour = null, double shade = 1.0)
{
    double dx = x1 - x0, dz = z1 - z0;
    (double U, double V)[] sec = c > 1e-6
        ? [.. chunky(dz, dx, c).Select(p => (p.U, p.V - dx / 2))]
        : [(-dz / 2, -dx / 2), (dz / 2, -dx / 2), (dz / 2, dx / 2), (-dz / 2, dx / 2)];
    arena.Bar(material, new V3((x0 + x1) / 2, y0, (z0 + z1) / 2), new V3((x0 + x1) / 2, y1, (z0 + z1) / 2),
              sec, solid, up: new V3(1, 0, 0), colour: colour, shade: shade);
}

// ---- the garden's ground: a height field over the block columns, grass, podzol, paths and cobbles as the
// terrain's weights (grass, sand, snow, cap; none is rock); round the pond a smooth hollow on a 25 cm grid ----
string[] ground = Section("ground");
const int GX = -48, GZ = -48;
char Cell(int x, int z)
{
    int r = z - GZ, c = x - GX;
    return r >= 0 && r < ground.Length && c >= 0 && c < ground[r].Length ? ground[r][c] : ' ';
}
bool Inside(int x, int z) => Math.Sqrt(x * x + z * z) < 48.6;
((double, double, double, double) Col, double Shade) Surface(char k) => k switch
{
    'g' or ' ' or 'S' or 'G' => (Arena.Grass, 1.0),
    'o' => (Arena.Grass, 0.8),
    'p' => ((0.45, 0.55, 0, 0), 0.85),
    'd' or '=' => ((0, 1, 0, 0), 0.8),
    'w' => ((0, 1, 0, 0), 0.6),
    _ => (Arena.Plain, 0.9),
};
var pond = new List<(int X, int Z)>();
for (int z = -48; z <= 48; z++)
    for (int x = -48; x <= 50; x++)
        if (Cell(x, z) == 'w')
            pond.Add((x, z));
// The hollow: the share of water columns round a point, each weighted down to 0 at 2 m (Luca: counted
// alike within 1.6 m the share jumped from cell to cell and the shore came out jagged), eased into a block's depth.
double Depth(double x, double z)
{
    const double Reach = 2.0;
    double all = 0, wet = 0;
    for (int cz = (int)Math.Floor(z - Reach); cz <= (int)Math.Ceiling(z + Reach); cz++)
        for (int cx = (int)Math.Floor(x - Reach); cx <= (int)Math.Ceiling(x + Reach); cx++)
        {
            double f = 1 - ((cx - x) * (cx - x) + (cz - z) * (cz - z)) / (Reach * Reach);
            if (f <= 0)
                continue;
            all += f * f;
            wet += Cell(cx, cz) == 'w' ? f * f : 0;
        }
    double t = Math.Clamp((wet / all - 0.15) / 0.45, 0, 1);
    return -Rise * t * t * (3 - 2 * t);
}
const double WaterLevel = -0.13;
// Round the pond (3 m clear of it, where the ground is flat again) each column in 4 x 4.
int px0 = pond.Min(p => p.X) - 3, px1 = pond.Max(p => p.X) + 3, pz0 = pond.Min(p => p.Z) - 3, pz1 = pond.Max(p => p.Z) + 3;
bool Fine(double x, double z) => x >= px0 - 0.5 && x <= px1 + 0.5 && z >= pz0 - 0.5 && z <= pz1 + 0.5;
var heights = new Dictionary<(int, int), double>();
{
    Piece terrain = arena.PieceOf("Terrain");
    var corner = new Dictionary<(int, int), int>();
    // A corner on the quarter-metre grid: weights and shade bilinear between the columns' middles round it.
    int Corner(int qx, int qz)
    {
        if (corner.TryGetValue((qx, qz), out int v))
            return v;
        double x = qx / 4.0, z = qz / 4.0, shade = 0, g = 0, s = 0, n = 0, cap = 0, weight = 0;
        int x0 = (int)Math.Floor(x), z0 = (int)Math.Floor(z);
        foreach (var (cx, cz) in new[] { (x0, z0), (x0 + 1, z0), (x0, z0 + 1), (x0 + 1, z0 + 1) })
        {
            double w = (1 - Math.Abs(x - cx)) * (1 - Math.Abs(z - cz));
            if (!Inside(cx, cz) || w <= 0)
                continue;
            var (col, sh) = Surface(Cell(cx, cz));
            shade += w * sh;
            (g, s, n, cap) = (g + w * col.Item1, s + w * col.Item2, n + w * col.Item3, cap + w * col.Item4);
            weight += w;
        }
        double y = Fine(x, z) ? Depth(x, z) : 0;
        heights[(qx, qz)] = y;
        return corner[(qx, qz)] = terrain.Add(new V3(x, y, z), new V3(0, 1, 0), (g / weight, s / weight, n / weight, cap / weight),
                                              (shade / weight, 0.0));
    }
    for (int z = -49; z <= 49; z++)
        for (int x = -49; x <= 49; x++)
            if (Inside(x, z))
            {
                // Where the fine grid meets the coarse one the ground is flat, so no crack opens.
                int k = Fine(x, z) ? 4 : 1, q = 4 / k;
                for (int j = 0; j < k; j++)
                    for (int i = 0; i < k; i++)
                    {
                        int qx = 4 * x - 2 + q * i, qz = 4 * z - 2 + q * j;
                        int a = Corner(qx, qz), b = Corner(qx + q, qz), c = Corner(qx + q, qz + q), d = Corner(qx, qz + q);
                        arena.Triangle(terrain, a, c, b, true);
                        arena.Triangle(terrain, a, d, c, true);
                    }
            }
    // Normals from the faces round each corner.
    var sum = new V3[terrain.Pos.Count];
    for (int t = 0; t < terrain.Idx.Count; t += 3)
    {
        V3 pa = terrain.Pos[terrain.Idx[t]], pb = terrain.Pos[terrain.Idx[t + 1]], pc = terrain.Pos[terrain.Idx[t + 2]];
        V3 fn = V3.Cross(V3.Sub(pb, pa), V3.Sub(pc, pa));
        for (int k = 0; k < 3; k++)
        {
            V3 o = sum[terrain.Idx[t + k]];
            sum[terrain.Idx[t + k]] = new V3(o.X + fn.X, o.Y + fn.Y, o.Z + fn.Z);
        }
    }
    for (int v = 0; v < sum.Length; v++)
        terrain.Nrm[v] = Mesh.Unit(sum[v]);
}
// The pond: one flat water face (waves from the sea's shader) over every quarter cell the hollow dips under it;
// its outer edges lie where the bank is above the water.
{
    Piece water = arena.PieceOf("Water");
    var up = new V3(0, 1, 0);
    foreach (var (qx, qz) in heights.Keys.Order())
    {
        (int, int)[] round = [(qx, qz), (qx + 1, qz), (qx, qz + 1), (qx + 1, qz + 1)];
        if (!round.All(heights.ContainsKey) || round.All(c => heights[c] >= WaterLevel))
            continue;
        double x = qx / 4.0, z = qz / 4.0;
        int a = water.Add(new V3(x, WaterLevel, z), up, Arena.Plain, (1.0, 0.0));
        water.Add(new V3(x + 0.25, WaterLevel, z), up, Arena.Plain, (1.0, 0.0));
        water.Add(new V3(x + 0.25, WaterLevel, z + 0.25), up, Arena.Plain, (1.0, 0.0));
        water.Add(new V3(x, WaterLevel, z + 0.25), up, Arena.Plain, (1.0, 0.0));
        arena.Triangle(water, a, a + 2, a + 1, false);
        arena.Triangle(water, a, a + 3, a + 2, false);
    }
}
// Maya architecture materials; Arena.Hull keeps the old collision wherever finer Maya shapes replace boxes.
const string Stone = "MayaLimestone", Carved = "MayaCarved", Stucco = "MayaStucco",
             Basalt = "MayaBasalt", Floor = "MayaFlagstone", Jade = "MayaJade", Gold = "MayaGold",
             Hull = Arena.Hull;

// The spawns' Maya sun medallions (carved stone rim, hammered gold disc, jade heart).
for (int z = -48; z <= 48; z++)
    for (int x = -48; x <= 50; x++)
        if (Cell(x, z) == 'G')
        {
            arena.Lathe(Carved, [(0.28, 0.0), (0.47, 0.0), (0.45, 0.02), (0.28, 0.02)], false, x, z, chord: 0.14, least: 12);
            arena.Lathe(Gold, [(0.11, 0.0), (0.28, 0.0), (0.28, 0.022), (0.11, 0.022)], false, x, z, chord: 0.14, least: 12);
            arena.Lathe(Jade, [(0, 0.0), (0.11, 0.0), (0.10, 0.025), (0, 0.025)], false, x, z, chord: 0.14, least: 8);
        }

// ---- the four faces, each the same: f its outward direction (x, z); a point d out along it, a across it, y up ----
(int X, int Z)[] faces = [(0, -1), (1, 0), (0, 1), (-1, 0)];
V3 At((int X, int Z) f, double d, double a, double y) => new(f.X * d - f.Z * a, y, f.Z * d + f.X * a);
void FaceBox((int X, int Z) f, string material, double d0, double d1, double a0, double a1, double y0, double y1,
             bool solid = true, double c = 0, double shade = 1.0)
{
    V3 p = At(f, d0, a0, 0), q = At(f, d1, a1, 0);
    Box(material, Math.Min(p.X, q.X), Math.Max(p.X, q.X), y0, y1, Math.Min(p.Z, q.Z), Math.Max(p.Z, q.Z), solid, c, shade: shade);
}
// A convex (d, y) profile swept along face f from a0 to a1 (a0 < a1); 12 tris for a 4-point talud slope.
void FaceProfile((int X, int Z) f, string material, (double D, double Y)[] sec, double a0, double a1,
                 bool solid = false, double shade = 1.0)
    => arena.Bar(material, At(f, 0, a0, 0), At(f, 0, a1, 0), sec, solid, shade: shade);
// What is left of a0..a1 across a face once the cuts are taken out.
List<(double A0, double A1)> Spans(double a0, double a1, (double Lo, double Hi)[] cuts)
{
    var left = new List<(double, double)>();
    double at = a0;
    foreach (var (lo, hi) in cuts.OrderBy(c => c.Lo))
    {
        if (lo > at)
            left.Add((at, Math.Min(lo, a1)));
        at = Math.Max(at, hi);
    }
    if (at < a1)
        left.Add((at, a1));
    return left;
}
// A square ring between half widths inner and outer: each face's strip takes the corner on its right, so none
// overlap; cut(f) leaves spans across a face open.
void Ring(string material, double inner, double outer, double y0, double y1, Func<(int X, int Z), (double, double)[]> cut = null,
          bool solid = true, double shade = 1.0)
{
    foreach (var f in faces)
        foreach (var (a0, a1) in Spans(-inner, outer, cut?.Invoke(f) ?? []))
            FaceBox(f, material, inner, outer, a0, a1, y0, y1, solid: solid, shade: shade);
}
void Square(string material, double half, double y0, double y1, bool solid = true, double shade = 1.0)
    => Box(material, -half, half, y0, y1, -half, half, solid: solid, shade: shade);

// Maya talud-tablero cladding on a 0.8 m tier at half width e: battered limestone base, recessed frieze
// (red stucco on accent tiers), overhanging carved apron cornice, and stepped corner pilasters. Visual only.
void MayaTier(double e, double top, bool accent, Func<(int X, int Z), (double, double)[]> cut = null)
{
    double y0 = top - Rise, yMid = y0 + 0.42, yTop = y0 + 0.60;
    foreach (var f in faces)
        foreach (var (a0, a1) in Spans(-e, e, cut?.Invoke(f) ?? []))
        {
            FaceProfile(f, Stone, [(e, y0), (e + 0.12, y0), (e + 0.05, yMid), (e, yMid)], a0, a1);
            FaceBox(f, accent ? Stucco : Stone, e, e + 0.05, a0, a1, yMid, yTop, solid: false, shade: accent ? 0.90 : 0.96);
            FaceProfile(f, Carved, [(e, yTop), (e + 0.06, yTop), (e + 0.14, top - 0.04), (e + 0.11, top), (e, top)], a0, a1);
        }
    foreach (int sx in new[] { -1, 1 })
        foreach (int sz in new[] { -1, 1 })
        {
            double x0 = sx > 0 ? e : -(e + 0.14), x1 = sx > 0 ? e + 0.14 : -e;
            double z0 = sz > 0 ? e : -(e + 0.14), z1 = sz > 0 ? e + 0.14 : -e;
            Box(Carved, x0, x1, y0, top, z0, z1, solid: false);
        }
}

// Square Maya temple pier at (x, z): stepped plinth, carved limestone shaft, red stucco necking band and
// stepped corbel capital; keeps an 8-sided collision hull matching the old round column.
void MayaPier(double x, double z, double bottom, double top, double r, bool stuccoNeck = true)
{
    arena.Lathe(Hull, [(r, bottom), (r, top)], true, x, z, chord: 0.3, least: 8);
    double w = r + 0.12, m = r + 0.06;
    Box(Carved, x - w, x + w, bottom, bottom + 0.22, z - w, z + w, solid: false);
    Box(Stone, x - r, x + r, bottom + 0.22, top - (stuccoNeck ? 0.44 : 0.30), z - r, z + r, solid: false);
    if (stuccoNeck)
        Box(Stucco, x - r + 0.02, x + r - 0.02, top - 0.44, top - 0.30, z - r + 0.02, z + r - 0.02, solid: false, shade: 0.90);
    Box(Carved, x - m, x + m, top - 0.30, top - 0.16, z - m, z + m, solid: false);
    Box(Carved, x - w, x + w, top - 0.16, top, z - w, z + w, solid: false);
}

// Ceremonial Maya stone brazier (low-poly 8-sided basalt bowl, hammered gold rim and glowing flame).
void Brazier(double x, double z, double y, double s = 1.0)
{
    arena.Lathe(Basalt, [(0, y), (0.28 * s, y), (0.22 * s, y + 0.18 * s), (0.34 * s, y + 0.40 * s),
                         (0.28 * s, y + 0.42 * s), (0.20 * s, y + 0.26 * s), (0, y + 0.26 * s)], false, x, z, chord: 0.25, least: 8);
    arena.Lathe(Gold, [(0.34 * s, y + 0.36 * s), (0.36 * s, y + 0.36 * s), (0.36 * s, y + 0.42 * s), (0.34 * s, y + 0.42 * s)],
                false, x, z, chord: 0.25, least: 8);
    arena.Lathe("Glow", [(0, y + 0.26 * s), (0.18 * s, y + 0.40 * s), (0.12 * s, y + 0.64 * s), (0, y + 0.80 * s)],
                false, x, z, chord: 0.25, least: 6);
}

// Sculpted Kukulcan feathered-serpent head at the foot of a staircase balustrade (visual only, clear of steps).
void SerpentHead((int X, int Z) f, double aMid)
{
    // Plumed ruff against balustrade (20.50..20.92), jaws/throat/snout strictly in front (20.92..22.25).
    FaceBox(f, Stone, 20.50, 22.25, aMid - 0.54, aMid + 0.54, 0.0, 0.24, solid: false);
    FaceBox(f, Carved, 20.50, 20.92, aMid - 0.60, aMid + 0.60, 0.24, 1.18, solid: false);
    FaceBox(f, Stucco, 20.50, 20.86, aMid - 0.48, aMid + 0.48, 1.18, 1.34, solid: false, shade: 0.90);
    FaceBox(f, Carved, 20.50, 20.96, aMid - 0.38, aMid + 0.38, 1.34, 1.48, solid: false);
    FaceBox(f, Carved, 20.92, 22.05, aMid - 0.44, aMid + 0.44, 0.24, 0.44, solid: false);
    FaceBox(f, Stucco, 20.92, 21.80, aMid - 0.32, aMid + 0.32, 0.44, 0.68, solid: false, shade: 0.72);
    FaceBox(f, Carved, 20.92, 22.15, aMid - 0.47, aMid + 0.47, 0.68, 1.02, solid: false);
    FaceBox(f, Carved, 22.15, 22.36, aMid - 0.18, aMid + 0.18, 0.84, 1.14, solid: false);
    foreach (int s in new[] { -1, 1 })
    {
        FaceBox(f, Gold, 21.82, 21.95, aMid + s * 0.22 - 0.06, aMid + s * 0.22 + 0.06, 0.44, 0.68, solid: false);
        FaceBox(f, Jade, 21.30, 21.62, aMid + s * 0.47, aMid + s * 0.53, 0.78, 0.98, solid: false);
        FaceBox(f, Carved, 21.22, 21.70, aMid + s * 0.47, aMid + s * 0.55, 0.98, 1.08, solid: false);
    }
}

// ---- the Maya ring wall: battered limestone base, red stucco tablero frieze, carved cornice and almenas ----
const double WallIn = 47.2, WallOut = 48.6, WallTop = 9 * Rise, ShrineHalf = 5.5;
{
    double half = Math.Atan2(ShrineHalf, Math.Sqrt(47.5 * 47.5 - ShrineHalf * ShrineHalf));
    double[] axes = [0, Math.PI / 2, Math.PI, 1.5 * Math.PI];
    for (int q = 0; q < 4; q++)
    {
        double a0 = axes[q] + half, a1 = (q + 1 < 4 ? axes[q + 1] : 2 * Math.PI) - half;
        // Exact old collision hull.
        arena.Lathe(Hull, [(WallIn, -0.4), (WallOut, -0.4), (WallOut, WallTop), (WallIn, WallTop), (WallIn, -0.4)], true,
                    a0: a0, a1: a1, chord: 1.0);
        // Visual Maya enclosure wall: battered limestone plinth + shaft, carved molding, red stucco frieze, cornice.
        arena.Lathe(Stone, [(WallIn - 0.24, -0.4), (WallOut, -0.4), (WallOut, 5.45), (WallIn, 5.45), (WallIn, 1.4), (WallIn - 0.24, -0.4)],
                    false, a0: a0, a1: a1, chord: 1.15);
        arena.Lathe(Carved, [(WallIn - 0.14, 5.45), (WallOut + 0.08, 5.45), (WallOut + 0.08, 5.72), (WallIn - 0.14, 5.72), (WallIn - 0.14, 5.45)],
                    false, a0: a0, a1: a1, chord: 1.15);
        arena.Lathe(Stucco, [(WallIn, 5.72), (WallOut, 5.72), (WallOut, 6.45), (WallIn, 6.45), (WallIn, 5.72)],
                    false, a0: a0, a1: a1, chord: 1.15, shade: 0.92);
        arena.Lathe(Carved, [(WallIn - 0.22, 6.45), (WallOut + 0.16, 6.45), (WallOut + 0.16, 7.12), (WallOut + 0.08, WallTop),
                             (WallIn - 0.14, WallTop), (WallIn - 0.22, 7.12), (WallIn - 0.22, 6.45)],
                    false, a0: a0, a1: a1, chord: 1.15);
    }
}
// Battered Maya limestone buttress pilasters (replacing timber posts) with stepped almenas on the rim above.
foreach (string line in Section("posts"))
{
    var v = line.Split(' ').Select(double.Parse).ToArray();
    double a = Math.Atan2(v[1], v[0]), ca = Math.Cos(a), sa = Math.Sin(a);
    V3 dir = new(ca, 0, sa);
    V3 P(double r, double y) => new(r * ca, y, r * sa);
    arena.Lathe(Hull, [(0, -0.35), (0.32, -0.35), (0.32, WallTop + 0.1), (0, WallTop + 0.1)], true, WallIn * ca, WallIn * sa,
                chord: 0.25, least: 8);
    // Plinth, battered shaft, carved capital (offset 3 cm from wall frieze planes) and crowning stepped almena.
    arena.Bar(Carved, P(WallIn - 0.44, -0.35), P(WallIn + 0.04, -0.35),
              [(-0.40, 0), (0.40, 0), (0.36, 1.45), (-0.36, 1.45)], false);
    arena.Bar(Stone, P(WallIn - 0.34, 1.45), P(WallIn + 0.04, 1.45),
              [(-0.32, 0), (0.32, 0), (0.28, 3.97), (-0.28, 3.97)], false);
    arena.Bar(Carved, P(WallIn - 0.40, 5.42), P(WallIn + 0.04, 5.42),
              [(-0.38, 0), (0.38, 0), (0.38, 1.06), (-0.38, 1.06)], false);
    // Stepped almena perched on the wall crest directly over each buttress.
    arena.Bar(Carved, P(WallIn + 0.22, WallTop), P(WallIn + 0.54, WallTop),
              [(-0.36, 0), (0.36, 0), (0.36, 0.24), (-0.36, 0.24)], false);
    arena.Bar(Carved, P(WallIn + 0.24, WallTop + 0.24), P(WallIn + 0.52, WallTop + 0.24),
              [(-0.22, 0), (0.22, 0), (0.22, 0.44), (-0.22, 0.44)], false);
    arena.Bar(Carved, P(WallIn + 0.26, WallTop + 0.44), P(WallIn + 0.50, WallTop + 0.44),
              [(-0.10, 0), (0.10, 0), (0.10, 0.64), (-0.10, 0.64)], false);
}

// ---- the four cardinal Maya portal shrines (spawns): Puuc flat stepped roofs, Chaac emblem & braziers ----
foreach (var f in faces)
{
    // Exact old collision hulls for back wall, side piers and roof deck.
    FaceBox(f, Hull, 47.5, 48.5, -ShrineHalf, ShrineHalf, -0.4, WallTop, solid: true);
    foreach (int s in new[] { -1, 1 })
        FaceBox(f, Hull, 44.5, 47.4, s > 0 ? 1.5 : -2.5, s > 0 ? 2.5 : -1.5, 0, 3 * Rise, solid: true);
    FaceBox(f, Hull, 44.2, 47.4, -2.7, 2.7, 3 * Rise, 3 * Rise + 1.4, solid: true);

    // Monumental Maya back facade stacked in clean non-overlapping vertical bands + Chaac sun glyph & roof comb.
    FaceBox(f, Stone, 47.5, 48.6, -ShrineHalf, ShrineHalf, -0.4, 5.45, solid: false);
    FaceBox(f, Carved, 47.38, 47.50, -4.3, 4.3, -0.4, 0.6, solid: false);
    FaceBox(f, Stucco, 47.38, 47.50, -4.3, 4.3, 0.6, 5.45, solid: false, shade: 0.90);
    foreach (int s in new[] { -1, 1 })
    {
        double p0 = s > 0 ? 4.3 : -ShrineHalf, p1 = s > 0 ? ShrineHalf : -4.3;
        FaceBox(f, Carved, 47.25, 47.50, p0, p1, -0.4, 5.45, solid: false);
        FaceBox(f, Carved, 47.25, 48.62, p0, p1, 5.75, 6.45, solid: false);
    }
    FaceBox(f, Carved, 47.18, 48.72, -ShrineHalf, ShrineHalf, 5.45, 5.75, solid: false);
    FaceBox(f, Stucco, 47.34, 48.60, -4.3, 4.3, 5.75, 6.45, solid: false, shade: 0.90);
    FaceBox(f, Carved, 47.12, 48.78, -ShrineHalf, ShrineHalf, 6.48, WallTop + 0.04, solid: false);
    // Carved geometric sun/Chaac emblem centered high on the portal back wall + cresteria crown above WallTop.
    FaceBox(f, Carved, 47.18, 47.38, -1.6, 1.6, 4.35, 5.45, solid: false);
    FaceBox(f, Jade, 47.10, 47.18, -0.95, 0.95, 4.55, 5.25, solid: false);
    FaceBox(f, Gold, 47.04, 47.10, -0.38, 0.38, 4.72, 5.08, solid: false);
    FaceBox(f, Carved, 47.55, 48.45, -3.6, 3.6, WallTop + 0.04, WallTop + 0.58, solid: false);
    FaceBox(f, Stucco, 47.65, 48.35, -2.5, 2.5, WallTop + 0.58, WallTop + 1.08, solid: false, shade: 0.92);
    FaceBox(f, Carved, 47.55, 48.45, -1.5, 1.5, WallTop + 1.08, WallTop + 1.48, solid: false);

    // Flanking portal piers with stepped plinths, stucco side recesses and corbelled inner doorway shoulders.
    foreach (int s in new[] { -1, 1 })
    {
        double aIn = s > 0 ? 1.5 : -2.5, aOut = s > 0 ? 2.5 : -1.5;
        FaceBox(f, Carved, 44.42, 47.50, aIn - 0.04, aOut + 0.04, 0, 0.36, solid: false);
        FaceBox(f, Stone, 44.50, 47.38, aIn, aOut, 0.36, 3 * Rise, solid: false);
        FaceBox(f, Stucco, 44.75, 47.20, s > 0 ? 2.50 : -2.56, s > 0 ? 2.56 : -2.50, 0.45, 3 * Rise - 0.15, solid: false, shade: 0.90);
        // Subtle inward corbelled shoulder above 2.06 m (keeps full doorway clearance).
        FaceBox(f, Carved, 44.50, 47.38, s > 0 ? 1.24 : -1.50, s > 0 ? 1.50 : -1.24, 2.06, 3 * Rise, solid: false);
        // Front corner ceremonial braziers on the shrine roof.
        V3 bPos = At(f, 44.55, s * 2.55, 0);
        Brazier(bPos.X, bPos.Z, 3 * Rise + 1.32, 0.72);
    }

    // Flat Puuc tripartite Maya shrine entablature (strictly CCW profiles) + stepped roof crest.
    FaceProfile(f, Carved, [(44.16, 3 * Rise), (47.38, 3 * Rise), (47.38, 3 * Rise + 0.36), (44.28, 3 * Rise + 0.36)], -2.84, 2.84);
    FaceBox(f, Stucco, 44.42, 47.38, -2.62, 2.62, 3 * Rise + 0.36, 3 * Rise + 0.96, solid: false, shade: 0.90);
    for (int k = -1; k <= 1; k++)
        FaceBox(f, Carved, 44.30, 44.42, k * 1.4 - 0.34, k * 1.4 + 0.34, 3 * Rise + 0.44, 3 * Rise + 0.88, solid: false);
    FaceProfile(f, Carved, [(44.24, 3 * Rise + 0.96), (47.38, 3 * Rise + 0.96), (47.38, 3 * Rise + 1.32), (44.06, 3 * Rise + 1.32)], -2.96, 2.96);
    FaceBox(f, Carved, 46.25, 47.15, -1.9, 1.9, 3 * Rise + 1.32, 3 * Rise + 1.72, solid: false);
    FaceBox(f, Carved, 46.35, 47.05, -0.95, 0.95, 3 * Rise + 1.72, 3 * Rise + 2.08, solid: false);
    FaceBox(f, Gold, 46.28, 46.35, -0.28, 0.28, 3 * Rise + 1.44, 3 * Rise + 1.94, solid: false);
}

// ---- the Maya step pyramid: layout & tier heights preserved (0.8 m high, stepping in 1 m from 19.5 m to 7.5 m),
// talud-tablero battered tiers, corbelled portals, carved piers, basalt altar, almenas, Kukulcan serpent heads ----
(double, double)[] flight = [(-2.5, 2.5)], doors = [(-6.5, -3.5), (3.5, 6.5)], portalCuts = [(-6.90, -3.10), (3.10, 6.90)];
(double, double)[] FlightCut((int X, int Z) f) => flight;

// Lower hall walls (H(0)..H(3)): solid limestone cores with Maya talud-tablero tier cladding & corbelled doorways.
for (int y = 0; y <= 2; y++)
{
    double e = 19.5 - y;
    foreach (var f in faces)
    {
        bool ns = f.X == 0;
        foreach (var (a0, a1) in Spans(ns ? -e : -15.5, ns ? e : 15.5, ns ? doors : []))
            FaceBox(f, y == 2 ? Floor : Stone, ns ? 15.5 : 10.5, e, a0, a1, H(y), H(y + 1));
    }
    MayaTier(e, H(y + 1), accent: y == 1, cut: f => f.X == 0 ? [.. flight, .. portalCuts] : flight);
}
// Monumental Maya corbelled portals framing all four north/south hall doorways (strictly outside wall faces).
foreach (var f in new[] { (0, -1), (0, 1) })
    foreach (double dMid in new[] { -5.0, 5.0 })
    {
        for (int y = 0; y <= 2; y++)
        {
            double e = 19.5 - y, topY = y == 2 ? 2.04 : H(y + 1);
            foreach (int s in new[] { -1, 1 })
                FaceBox(f, Carved, e, e + 0.20, dMid + s * 1.50, dMid + s * 1.90, H(y), topY, solid: false);
        }
        // Stepped corbelled shoulders inside top doorway corners (strictly inside -1.50..+1.50 & under H(3)).
        foreach (int s in new[] { -1, 1 })
            FaceBox(f, Carved, 15.52, 17.50, dMid + s * 1.18, dMid + s * 1.50, 2.04, H(3), solid: false);
        // Overhanging carved doorway lintel at 2.04..2.40 m (flush with corbels) + inset stucco & jade glyph.
        FaceBox(f, Carved, 17.50, 17.78, dMid - 1.90, dMid + 1.90, 2.04, H(3), solid: false);
        FaceBox(f, Stucco, 17.78, 17.83, dMid - 1.35, dMid + 1.35, 2.10, H(3) - 0.06, solid: false, shade: 0.90);
        FaceBox(f, Jade, 17.83, 17.88, dMid - 0.28, dMid + 0.28, 2.13, H(3) - 0.09, solid: false);
    }
// Interior hall Maya piers + warm wall-sconce braziers.
foreach (var (x, z) in new[] { (6, 0), (-6, 0), (0, 6), (0, -6), (5, 3), (5, -3), (-5, 3), (-5, -3), (3, 5), (3, -5), (-3, 5), (-3, -5) })
    MayaPier(x, z, 0, H(3), 0.32);
foreach (var (x, z) in new[] { (9.8, 0.0), (-9.8, 0.0), (0.0, 14.8), (0.0, -14.8) })
    Brazier(x, z, 0.0, 0.85);

Square(Floor, 16.5, H(3), H(4));
MayaTier(16.5, H(4), accent: true, cut: FlightCut);

// Fifth tier: sunken ceremonial court & carved basalt Maya altar with four corner braziers.
Ring(Floor, 7.5, 15.5, H(4), H(5));
Ring(Carved, 6.5, 7.5, H(4), H(4) + 0.4);
Ring(Carved, 7.0, 7.5, H(4) + 0.4, H(5));
MayaTier(15.5, H(5), accent: false, cut: FlightCut);
// Exact old collision hull for altar + sculpted Maya basalt altar with stucco/jade frieze & corner braziers.
Box(Hull, -1.5, 1.5, H(4), H(5), -1.5, 1.5, solid: true);
Box(Basalt, -1.5, 1.5, H(4), H(4) + 0.32, -1.5, 1.5, solid: false);
Box(Stucco, -1.36, 1.36, H(4) + 0.32, H(4) + 0.60, -1.36, 1.36, solid: false, shade: 0.88);
foreach (var f in faces)
    FaceBox(f, Jade, 1.36, 1.42, -0.55, 0.55, H(4) + 0.40, H(4) + 0.52, solid: false);
Box(Basalt, -1.56, 1.56, H(4) + 0.60, H(5), -1.56, 1.56, solid: false);
foreach (int s in new[] { -1, 1 })
{
    Box(Carved, -1.5, 1.5, H(5), H(5) + 0.4, s > 0 ? 0.5 : -1.5, s > 0 ? 1.5 : -0.5);
    Box(Basalt, -1.5, 1.5, H(4), H(4) + 0.4, s > 0 ? 1.5 : -2.5, s > 0 ? 2.5 : -1.5);
}
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
        Brazier(sx * 2.2, sz * 2.2, H(4), 0.72);

// Colonnade storey (H(5)..H(8)): kerb, Maya stepped almenas (old merlon hulls kept), Maya piers & carved architrave.
Ring(Stone, 13.5, 14.5, H(5), H(6), FlightCut);
Ring(Carved, 12.5, 13.5, H(5), H(5) + 0.4, FlightCut);
MayaTier(14.5, H(6), accent: false, cut: FlightCut);
foreach (var f in faces)
{
    for (int a = -12; a <= 14; a += 2)
        if (Math.Abs(a) > 2)
        {
            FaceBox(f, Hull, 13.6, 14.4, a - 0.4, a + 0.4, H(6), H(8), solid: true);
            FaceBox(f, Stone, 13.62, 14.38, a - 0.40, a + 0.40, H(6), H(6) + 0.88, solid: false);
            FaceBox(f, Stucco, 13.68, 14.32, a - 0.34, a + 0.34, H(6) + 0.88, H(6) + 1.12, solid: false, shade: 0.90);
            FaceBox(f, Carved, 13.60, 14.40, a - 0.44, a + 0.44, H(6) + 1.12, H(6) + 1.32, solid: false);
            // Stepped Maya T-almena crown up to H(8).
            FaceBox(f, Carved, 13.70, 14.30, a - 0.24, a + 0.24, H(6) + 1.32, H(8), solid: false);
        }
    for (int a = -9; a <= 11; a += 2)
        if (Math.Abs(a) > 2)
        {
            V3 c = At(f, 11, a, 0);
            MayaPier(c.X, c.Z, H(5), H(8), 0.30);
        }
}
// Carved Maya architrave beam recessed slightly inside pier capitals under H(8).
Ring(Carved, 10.68, 11.32, H(8) - 0.26, H(8), FlightCut, solid: false);

// Upper tiers (H(8)..H(12)) with glowing corbelled light well over the altar.
Ring(Floor, 1.4, 11.5, H(8), H(9));
Ring(Floor, 2.4, 10.5, H(9), H(10));
foreach (var f in faces)
    FaceBox(f, "Glow", 2.38, 2.4, -0.5, 0.5, H(9) + 0.1, H(10) - 0.1, solid: false);
Square(Floor, 9.5, H(10), H(11));
Square(Floor, 8.5, H(11), H(12));

// Capture zone floor (H(12)..H(13)): exact flat hull, flagstone terrace, basalt border & Mayan sun-jade mosaic.
Square(Hull, 7.5, H(12), H(13), solid: true);
Ring(Floor, 4.5, 7.5, H(12), H(13), solid: false);
Ring(Basalt, 3.5, 4.5, H(12), H(13), solid: false);
Square(Carved, 3.5, H(12), H(13), solid: false);
// Flush ceremonial sun-calendar & jade inlay on the capture zone floor (visual only).
arena.Lathe(Jade, [(2.55, H(13)), (2.92, H(13)), (2.92, H(13) + 0.008), (2.55, H(13) + 0.008)], false, chord: 0.5, least: 16);
arena.Lathe(Gold, [(1.65, H(13)), (1.88, H(13)), (1.88, H(13) + 0.010), (1.65, H(13) + 0.010)], false, chord: 0.4, least: 16);
arena.Lathe(Basalt, [(0.55, H(13)), (1.05, H(13)), (1.05, H(13) + 0.008), (0.55, H(13) + 0.008)], false, chord: 0.3, least: 12);
arena.Lathe(Gold, [(0.0, H(13)), (0.55, H(13)), (0.55, H(13) + 0.012), (0.0, H(13) + 0.012)], false, chord: 0.25, least: 12);
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
        Box(Gold, sx * 4.0 - 0.28, sx * 4.0 + 0.28, H(13), H(13) + 0.01, sz * 4.0 - 0.28, sz * 4.0 + 0.28, solid: false);

for (int y = 8; y <= 12; y++)
    MayaTier(19.5 - y, H(y + 1), accent: y is 8 or 10 or 12, cut: FlightCut);

// The four grand staircases: 30 Maya limestone steps, stepped alfarda balustrades, Kukulcan serpent heads & top braziers.
foreach (var f in faces)
{
    const int Steps = 30;
    for (int k = 0; k < Steps; k++)
    {
        double bottom = H(13) * k / Steps, top = H(13) * (k + 1) / Steps;
        FaceBox(f, k % 2 == 0 ? Floor : Stone, 19.5 - Math.Floor(top / Rise - 1e-9), 20.5 - 13.0 * k / Steps, -1.5, 1.5, bottom, top);
    }
    for (int y = 5; y <= 7; y++)
        FaceBox(f, Stone, 10.5, 19.5 - y, -1.6, 1.6, H(y), H(y + 1));
    foreach (var (a0, a1) in new[] { (-2.5, -1.5), (1.5, 2.5) })
    {
        // Exact cheek wall collision hull + visual limestone body with carved cap coping and outer red stucco trim.
        (double D, double Y)[] cheek = [(18.5, -0.1), (20.5, -0.1), (20.5, Rise), (8.5, H(13)), (7.5, H(13)), (7.5, 11 * Rise)];
        FaceProfile(f, Hull, cheek, a0, a1, solid: true);
        FaceProfile(f, Stone, cheek, a0, a1, solid: false);
        // Carved coping rail in two convex CCW bars sitting cleanly atop the sloped balustrade nose.
        FaceProfile(f, Carved, [(8.5, H(13)), (20.5, Rise), (20.5, Rise + 0.14), (8.5, H(13) + 0.14)], a0 - 0.05, a1 + 0.05);
        FaceBox(f, Carved, 7.5, 8.5, a0 - 0.05, a1 + 0.05, H(13), H(13) + 0.14, solid: false);
        double aMid = 0.5 * (a0 + a1);
        SerpentHead(f, aMid);
        V3 topB = At(f, 8.0, aMid, 0);
        Brazier(topB.X, topB.Z, H(13) + 0.14, 0.72);
    }
}

// ---- the Maya summit sanctuary over the zone: 8 carved piers, Puuc tripartite frieze, stepped roof & pierced cresteria ----
foreach (var (x, z) in new[] { (5, 5), (5, -5), (-5, 5), (-5, -5), (0, 5), (0, -5), (5, 0), (-5, 0) })
    MayaPier(x, z, H(13), H(16), 0.34);
// Short carved doorway lintel blocks bridging just the upper 0.35 m under H(16) (full sightlines & entry kept).
Ring(Carved, 4.66, 5.34, H(16) - 0.34, H(16), solid: false);

// Puuc tripartite entablature (H(16)..H(18)) with overhanging beveled cornices, stucco frieze, carved mask blocks & corner almenas.
Ring(Carved, 4.5, 5.5, H(16), H(17));
Ring(Stone, 1.5, 6.5, H(17), H(18));
foreach (var f in faces)
{
    FaceProfile(f, Carved, [(5.5, H(16)), (5.72, H(16)), (6.68, H(16) + 0.42), (5.5, H(16) + 0.42)], -5.5, 5.5);
    FaceBox(f, Stucco, 6.50, 6.62, -6.35, 6.35, H(17) + 0.06, H(18) - 0.24, solid: false, shade: 0.90);
    for (int a = -4; a <= 4; a += 2)
    {
        FaceBox(f, Carved, 6.62, 6.76, a - 0.48, a + 0.48, H(17) + 0.10, H(18) - 0.26, solid: false);
        if (a == 0)
            FaceBox(f, Jade, 6.76, 6.82, -0.22, 0.22, H(17) + 0.22, H(18) - 0.36, solid: false);
    }
    FaceProfile(f, Carved, [(6.5, H(18) - 0.24), (6.84, H(18) - 0.24), (6.74, H(18)), (6.5, H(18))], -6.5, 6.5);
}
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
    {
        Box(Carved, sx > 0 ? 6.5 : -6.84, sx > 0 ? 6.84 : -6.5, H(17) + 0.56, H(18), sz > 0 ? 6.5 : -6.84, sz > 0 ? 6.84 : -6.5, solid: false);
        Box(Carved, sx * 6.32 - 0.26, sx * 6.32 + 0.26, H(18), H(18) + 0.42, sz * 6.32 - 0.26, sz * 6.32 + 0.26, solid: false);
        Box(Carved, sx * 6.32 - 0.14, sx * 6.32 + 0.14, H(18) + 0.42, H(18) + 0.72, sz * 6.32 - 0.14, sz * 6.32 + 0.14, solid: false);
    }

// Stepped upper sanctuary roof tiers (H(18)..H(22)) with illuminated ceiling light well over the capture zone.
Ring(Stone, 2.5, 5.5, H(18), H(19));
foreach (var f in faces)
    FaceBox(f, "Glow", 2.48, 2.5, -0.5, 0.5, H(18) + 0.1, H(19) - 0.1, solid: false);
Square(Stone, 4.5, H(19), H(20));
Square(Stone, 3.5, H(20), H(21));
Ring(Stone, 1.5, 2.5, H(21), H(22));
Square(Carved, 1.5, H(21), H(22));
foreach (var (e, y) in new[] { (5.5, 18), (4.5, 19), (3.5, 20), (2.5, 21) })
    MayaTier(e, H(y + 1), accent: y is 19 or 21);

// Pierced Maya roof comb (cresteria) & golden solar flame crowning the summit (H(22)..H(24.8), replaces glass beacon).
Box(Basalt, -1.45, 1.45, H(22), H(22) + 0.34, -1.45, 1.45, solid: true);
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
        Box(Carved, sx * 1.15 - 0.26, sx * 1.15 + 0.26, H(22) + 0.34, H(23) + 0.55, sz * 1.15 - 0.26, sz * 1.15 + 0.26, solid: false);
Box(Carved, -1.55, 1.55, H(23) + 0.55, H(23) + 0.88, -1.55, 1.55, solid: false);
Box(Stucco, -1.25, 1.25, H(23) + 0.88, H(24) + 0.35, -1.25, 1.25, solid: false, shade: 0.90);
Box(Carved, -1.42, 1.42, H(24) + 0.35, H(24) + 0.62, -1.42, 1.42, solid: false);
Box(Carved, -0.78, 0.78, H(24) + 0.62, H(24) + 1.02, -0.78, 0.78, solid: false);
Box(Gold, -0.34, 0.34, H(24) + 1.02, H(24) + 1.48, -0.34, 0.34, solid: false);
foreach (var f in faces)
    FaceBox(f, Jade, 0.34, 0.40, -0.18, 0.18, H(24) + 1.14, H(24) + 1.36, solid: false);
// Central glowing solar flame inside the open cresteria shrine.
Brazier(0, 0, H(22) + 0.34, 1.25);

// ---- low bushes in the garden where the source's moss blocks stood ----
{
    var moss = new Mesh(null!);
    int seed = 2600;
    foreach (string[] f in Section("blocks").Select(l => l.Split(' ')).Where(f => f[4] == "O" && f[1] == "0"))
    {
        double x = double.Parse(f[0]), z = double.Parse(f[2]);
        if (Math.Abs(x) > 20.5 || Math.Abs(z) > 20.5)
            KotH.Tools.Maps.Trees.Leaves(moss, new PyRandom(seed++), [(new V3(x, 0.3, z), 0.5)]);
    }
    arena.Take(moss, new V3(0, 0, 0));
}

// ---- trees where the source's stood, a MountDestiny tree for each; the azaleas as bushes ----
// Its crowns are 3–4 m wide: of trees closer than 4 m only the tallest stands.
var standing = new List<string[]>();
foreach (string[] f in Section("trees").Select(l => l.Split(' ')).OrderByDescending(f => int.Parse(f[3])).ThenBy(f => f[0] + f[1]))
    if (standing.All(o => Math.Sqrt(Math.Pow(double.Parse(o[0]) - double.Parse(f[0]), 2) + Math.Pow(double.Parse(o[1]) - double.Parse(f[1]), 2)) >= 4))
        standing.Add(f);
Console.WriteLine($"{standing.Count} trees");
foreach (var (f, i) in standing.Select((f, i) => (f, i)))
{
    double x = double.Parse(f[0]), z = double.Parse(f[1]);
    int foot = int.Parse(f[2]), height = int.Parse(f[3]);
    int trunk = Math.Clamp((int)Math.Round(height * Rise * 0.45), 3, 6);
    var mesh = new Mesh(null!);
    KotH.Tools.Maps.Trees.Grow(mesh, new PyRandom(2100 + i), 0, 0, 0, trunk)();
    arena.Take(mesh, new V3(x - 0.5, H(foot), z - 0.5));
}
{
    var tubs = new Mesh(null!);
    int seed = 2500;
    foreach (string line in Section("bushes"))
    {
        var v = line.Split(' ').Select(double.Parse).ToArray();
        KotH.Tools.Maps.Trees.Leaves(tubs, new PyRandom(seed++), [(new V3(v[0], H(v[2]) + 0.45, v[1]), 0.6)]);
    }
    arena.Take(tubs, new V3(0, 0, 0));
}

// ---- outside the wall: wooded hills to 200 m (the contact map repeats beyond 208 m), seen only. They rise
// from the wall to a ridge of 14 to 30 m and fall behind it, so the edge stays out of sight; their own slot
// (Hills, the terrain's material) lets MapUV give them fewer lightmap texels ----
const double HillsFrom = 48.6, HillsTo = 200.0;
var hillRng = new PyRandom(4100);
var ridgeWaves = Enumerable.Range(2, 5).Select(k => (K: k, Phase: hillRng.Uniform(0, 2 * Math.PI), Amp: 9.0 / k)).ToArray();
var bumpPhases = Enumerable.Range(0, 6).Select(_ => hillRng.Uniform(0, 2 * Math.PI)).ToArray();
double Ease(double a, double b, double x)
{
    double t = Math.Clamp((x - a) / (b - a), 0, 1);
    return t * t * (3 - 2 * t);
}
double Hill(double x, double z)
{
    double r = Math.Sqrt(x * x + z * z), a = Libm.atan2(z, x);
    double ridge = 22 + ridgeWaves.Sum(w => w.Amp * Libm.cos(w.K * a + w.Phase));
    double bumps = 2.5 * Libm.sin(0.045 * x + bumpPhases[0]) * Libm.sin(0.05 * z + bumpPhases[1])
                 + 1.2 * Libm.sin(0.11 * x + 0.07 * z + bumpPhases[2]) + 0.6 * Libm.sin(0.23 * z - 0.17 * x + bumpPhases[3]);
    return (ridge * Ease(54, 150, r) + bumps * Ease(52, 70, r)) * (1 - 0.35 * Ease(165, HillsTo, r));
}
{
    Piece hills = arena.PieceOf("Hills");
    // Rings closer near the wall, 400 steps round; the first ring a little under the garden's edge.
    var radii = new List<double> { HillsFrom };
    while (radii[^1] < HillsTo)
        radii.Add(Math.Min(HillsTo, radii[^1] + 0.8 + 0.035 * (radii[^1] - 48)));
    const int Round = 400;
    var grid = new int[radii.Count, Round];
    for (int j = 0; j < radii.Count; j++)
        for (int i = 0; i < Round; i++)
        {
            double a = 2 * Math.PI * i / Round, x = radii[j] * Libm.cos(a), z = radii[j] * Libm.sin(a);
            double y = j == 0 ? -0.03 : Hill(x, z);
            const double E = 0.25;
            V3 n = Mesh.Unit(new V3(Hill(x - E, z) - Hill(x + E, z), 2 * E, Hill(x, z - E) - Hill(x, z + E)));
            // Grass, the steeper the more bare rock.
            double grass = Ease(0.78, 0.92, n.Y);
            grid[j, i] = hills.Add(new V3(x, y, z), n, (grass, 0, 0, 0), (1.0, 0.0));
        }
    for (int j = 0; j + 1 < radii.Count; j++)
        for (int i = 0; i < Round; i++)
        {
            int a = grid[j, i], b = grid[j, (i + 1) % Round], c = grid[j + 1, (i + 1) % Round], d = grid[j + 1, i];
            arena.Triangle(hills, a, b, c, false);
            arena.Triangle(hills, a, c, d, false);
        }
}
// The forest on them: a tree on a jittered 4.6 m grid (Luca: twice the trees of 6.5 m) where a slow noise allows (glades), fewer further out,
// each a flat stand-in from TreeImpostors.png that TreeBillboard turns to the camera about its upright.
// COLOR_0 as TreeImpostor reads it: shade, tint, then for TreeBillboard the reach and how far the tree stands out, / 10.
string terrainTextures = Path.Combine(root, "KotH.Game/Resources/Textures/Terrain");
var (tallest, bulge) = Impostors.Render(terrainTextures, Path.Combine(terrainTextures, "TreeImpostors.png"), Path.Combine(terrainTextures, "TreeImpostorsNormal.png"));
Console.WriteLine($"TreeImpostors.png, TreeImpostorsNormal.png: trees up to {Py.F(tallest, 1)} m");
{
    Piece far = arena.PieceOf("FarTrees");
    var rng = new PyRandom(4200);
    var stands = new List<(double R, double X, double Z, double W, double Bottom, double Top, double U0, double U1, double V0, double V1, double Tint, int Tile)>();
    const double Step = 4.6, Pixel = 1.0 / Impostors.AtlasPx;
    for (double gz = -HillsTo; gz <= HillsTo; gz += Step)
        for (double gx = -HillsTo; gx <= HillsTo; gx += Step)
        {
            double x = gx + rng.Uniform(-1.8, 1.8), z = gz + rng.Uniform(-1.8, 1.8), r = Math.Sqrt(x * x + z * z);
            int tile = rng.RandInt(0, Impostors.Tiles - 1);
            double scale = rng.Uniform(0.8, 1.2), tint = rng.Random(), keep = rng.Random();
            double glade = Libm.sin(0.06 * x + 1.3) * Libm.cos(0.05 * z - 0.4) + 0.5 * Libm.sin(0.13 * (x + z));
            if (r < 56 || r > 192 || glade < -0.6 || keep > 0.9 - 0.3 * Ease(60, 190, r))
                continue;
            double w = Impostors.Size * scale / 2, bottom = Hill(x, z) - Impostors.Ground * scale, top = bottom + 2 * w;
            double u0 = (tile % 2) * 0.5 + Pixel, u1 = (tile % 2) * 0.5 + 0.5 - Pixel, v0 = (tile / 2) * 0.5 + Pixel, v1 = (tile / 2) * 0.5 + 0.5 - Pixel;
            stands.Add((r, x, z, w, bottom, top, u0, u1, v0, v1, tint, tile));
        }
    // Nearest the wall first: the camera stays inside, so this is front to back and the depth prepass
    // rejects the cut-out cards behind early instead of sampling and discarding every row.
    var up = new V3(0, 1, 0);
    foreach (var (r, x, z, w, bottom, top, u0, u1, v0, v1, tint, t) in stands.OrderBy(s => s.R))
    {
        // A grid (Impostors' Cols x Rows), each point with its reach and how far the tree stands out there
        // towards the eye: TreeBillboard's depth follows that (Luca: whole crowns swapped in front at once).
        int first = far.Pos.Count;
        for (int j = 0; j < Impostors.Rows; j++)
            for (int i = 0; i < Impostors.Cols; i++)
            {
                double fx = (double)i / (Impostors.Cols - 1), fy = (double)j / (Impostors.Rows - 1), reach = (2 * fx - 1) * w;
                var col = (1.0, tint, Math.Abs(reach) / 10, bulge[t, j, i] * w / (Impostors.Size / 2) / 10);
                far.Add(new V3(x + reach, bottom + fy * 2 * w, z), up, col, (u0 + fx * (u1 - u0), v1 - fy * (v1 - v0)));
            }
        for (int j = 0; j + 1 < Impostors.Rows; j++)
            for (int i = 0; i + 1 < Impostors.Cols; i++)
            {
                int a = first + j * Impostors.Cols + i, b = a + 1, c = a + Impostors.Cols + 1, d = a + Impostors.Cols;
                far.Idx.AddRange([a, b, c, a, c, d]);
            }
    }
    Console.WriteLine($"{stands.Count} far trees");
}

// ---- checks: faces lying on each other the same way round flicker (z-fighting) ----
Piece[] drawn = [.. arena.Pieces.Values.Where(p => p.Name != Arena.Hull)];
int culled = Arena.CullContacts(drawn, name => name is not ("Glow" or "Leaves" or "LeafCards" or "FarTrees" or "Water"));
Console.WriteLine($"{culled} triangles against other faces left out");
{
    var planes = new Dictionary<(long, long, long, long), List<(string Name, V3 A, V3 B, V3 C)>>();
    foreach (Piece piece in drawn)
        for (int t = 0; t < piece.Idx.Count; t += 3)
        {
            V3 a = piece.Pos[piece.Idx[t]], b = piece.Pos[piece.Idx[t + 1]], c = piece.Pos[piece.Idx[t + 2]];
            V3 n = V3.Cross(V3.Sub(b, a), V3.Sub(c, a));
            double l = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            // Leaves cross anyway; the far trees turn each about its own foot when drawn.
            if (l < 1e-8 || piece.Name is "Leaves" or "LeafCards" or "FarTrees")
                continue;
            n = new V3(n.X / l, n.Y / l, n.Z / l);
            var key = ((long)Math.Round(n.X * 500), (long)Math.Round(n.Y * 500), (long)Math.Round(n.Z * 500),
                       (long)Math.Round((n.X * a.X + n.Y * a.Y + n.Z * a.Z) * 500));
            if (!planes.TryGetValue(key, out var list))
                planes[key] = list = new();
            list.Add((piece.Name, a, b, c));
        }
    int overlaps = 0;
    var where = new Dictionary<string, int>();
    foreach (var (key, list) in planes)
    {
        if (list.Count < 2)
            continue;
        double nx = Math.Abs(key.Item1), ny = Math.Abs(key.Item2), nz = Math.Abs(key.Item3);
        (double, double) P(V3 v) => nx >= ny && nx >= nz ? (v.Y, v.Z) : ny >= nz ? (v.X, v.Z) : (v.X, v.Y);
        var tris = list.Select(t =>
        {
            var pts = new[] { P(t.A), P(t.B), P(t.C) };
            double cx = pts.Average(p => p.Item1), cy = pts.Average(p => p.Item2);
            return (t.Name, Mid: t.A, Pts: pts.Select(p =>
            {
                double dx = p.Item1 - cx, dy = p.Item2 - cy, d = Math.Sqrt(dx * dx + dy * dy);
                return d < 0.004 ? (cx, cy) : (p.Item1 - 0.002 * dx / d, p.Item2 - 0.002 * dy / d);
            }).ToArray());
        }).ToList();
        static bool Apart((double, double)[] p, (double, double)[] q)
        {
            foreach (var s in new[] { p, q })
                for (int i = 0; i < 3; i++)
                {
                    double ex = s[(i + 1) % 3].Item1 - s[i].Item1, ey = s[(i + 1) % 3].Item2 - s[i].Item2;
                    double Proj((double, double) v) => -ey * v.Item1 + ex * v.Item2;
                    double p0 = p.Min(Proj), p1 = p.Max(Proj), q0 = q.Min(Proj), q1 = q.Max(Proj);
                    if (p1 <= q0 + 1e-9 || q1 <= p0 + 1e-9)
                        return true;
                }
            return false;
        }
        for (int i = 0; i < tris.Count; i++)
            for (int j = i + 1; j < tris.Count; j++)
                if (!Apart(tris[i].Pts, tris[j].Pts))
                {
                    overlaps++;
                    string at = $"{tris[i].Name}/{tris[j].Name} at ({Math.Round(tris[i].Mid.X)}, {Py.F(tris[i].Mid.Y, 2)}, {Math.Round(tris[i].Mid.Z)}) n {key.Item1},{key.Item2},{key.Item3} {Py.F(tris[j].Mid.X, 2)} {Py.F(tris[j].Mid.Y, 2)} {Py.F(tris[j].Mid.Z, 2)}";
                    where[at] = where.GetValueOrDefault(at) + 1;
                }
    }
    foreach (var (at, count) in where.OrderBy(w => w.Key).Take(400))
        Console.WriteLine($"overlap: {at} x{count}");
    Console.WriteLine($"{overlaps} overlapping face pairs in {where.Count} places");
}

// ---- output ----
string glb = Path.Combine(root, "KotH.Game/Resources/Models/Pyramid.glb");
Output.WriteGlb(glb, drawn.Select(p => p.ToPart()));
foreach (Piece p in drawn)
    Console.WriteLine($"  {p.Name,-14} {p.Idx.Count / 3,7} triangles");
// Stride gives the glb's materials the model asset's slots by position, not by name.
string sdm3d = Path.Combine(root, "KotH.Game/Assets/Models/Pyramid.sdm3d");
string[] slotNames = File.Exists(sdm3d) ? [.. File.ReadAllLines(sdm3d).Where(l => l.TrimStart().StartsWith("Name: ")).Select(l => l.Trim()[6..])] : [];
if (!slotNames.SequenceEqual(drawn.Select(p => p.Name)))
    Console.WriteLine($"warning: Pyramid.sdm3d's slots ({string.Join(", ", slotNames)}) are not the glb's materials in order " +
                      $"({string.Join(", ", drawn.Select(p => p.Name))}): fix the slots, else materials land on the wrong parts");
Console.WriteLine($"Pyramid.glb: {drawn.Sum(p => p.Idx.Count / 3)} triangles, {Py.F(new FileInfo(glb).Length / 1e6, 1)} MB");

string data = Path.Combine(root, "KotH.Shared/Resources/Maps/PyramidTerrain.bin");
MapCollision collision = MapCollision.FromTriangles(arena.SolidPos, arena.SolidIdx, MapCollision.ChunkSize);
using (var file = File.Create(data))
    collision.Write(file);
Console.WriteLine($"PyramidTerrain.bin: {collision.Chunks.Count} chunks, {collision.TriangleCount} triangles, " +
                  $"at most {collision.Chunks.Max(c => c.Triangles.Length / 3)} per chunk, {Py.F(new FileInfo(data).Length / 1e6, 2)} MB");
return 0;

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path);
