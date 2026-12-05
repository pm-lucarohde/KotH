#!/usr/bin/env -S dotnet run
// Map "The Ladder" rebuilt with an original 5-act vertical layout (0 to 90 m) in North German brick and
// Hamburg Speicherstadt style (clinker brick, verdigris copper roofs, sandstone trims, riveted iron bridges
// and ladders, stepped gables, harbour lanterns and catch trampolines).
// Usage: dotnet run Tools/maps/Ladder.cs, then Tools/maps/MapUV --map TheLadder.
#:project ../../KotH.MapFormat/KotH.MapFormat.csproj
#:include ArenaShapes.cs
#:include MountainTerrain.cs
#:include ../Common/Py.cs
#:include ../Common/Libm.cs
#:include ../Common/Glb.cs
#:include ../Common/Png.cs
#:property ServerGarbageCollection=true
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using KotH.MapFormat;
using KotH.Tools;
using KotH.Tools.Maps;

string root = Path.GetFullPath(Path.Combine(Here(), "../.."));
var arena = new Arena();
double Rad(double degrees) => degrees * Math.PI / 180;
V3 Polar(double r, double degrees, double y) => new(r * Math.Cos(Rad(degrees)), y, r * Math.Sin(Rad(degrees)));
double[] arms = [0, 90, 180, 270];
double[] diags = [45, 135, 225, 315];
double[] Union(params double[][] sets) => [.. sets.SelectMany(a => a).Distinct().Order()];
V3 Arm(double deg, double along, double across, double y)
    => new(along * Math.Cos(Rad(deg)) - across * Math.Sin(Rad(deg)), y, along * Math.Sin(Rad(deg)) + across * Math.Cos(Rad(deg)));

const string Brick = "SpeicherBrick", Copper = "SpeicherCopper", Stone = "SpeicherStone",
             Cobble = "SpeicherCobble", Timber = "SpeicherTimber", Iron = "SpeicherIron",
             Glow = "Glow", Hull = Arena.Hull;
// Original sector tint colours for the classic trampoline rim (TintedTriplanar COLOR_0).
static (double, double, double, double) Tone(double r, double g, double b) => (r, g, b, 1);
(double, double, double, double)[] sides = [Tone(0.66, 0.29, 0.21), Tone(0.84, 0.62, 0.2), Tone(0.52, 0.52, 0.66), Tone(0.36, 0.29, 0.46),
                                            Tone(0.47, 0.56, 0.25), Tone(0.33, 0.4, 0.22), Tone(0.68, 0.4, 0.5), Tone(0.76, 0.4, 0.18)];
(double, double, double, double) SideOf(double x, double z) => sides[(((int)Math.Round(Math.Atan2(z, x) * 180 / Math.PI / 45)) % 8 + 8) % 8];

// Crisp 12-triangle axis-aligned box from (x0, y0, z0) to (x1, y1, z1).
void Box(string mat, double x0, double x1, double y0, double y1, double z0, double z1, bool solid = true, double shade = 1.0)
{
    double dx = x1 - x0, dz = z1 - z0;
    arena.Bar(mat, new V3((x0 + x1) / 2, y0, (z0 + z1) / 2), new V3((x0 + x1) / 2, y1, (z0 + z1) / 2),
              [(-dz / 2, -dx / 2), (dz / 2, -dx / 2), (dz / 2, dx / 2), (-dz / 2, dx / 2)], solid, up: new V3(1, 0, 0), shade: shade);
}
// Oriented rectangular shaft centered at (cx, cz), width w (across facing) and depth d (along facing).
void Shaft(string mat, double cx, double cz, double y0, double y1, double w, double d = 0, double facing = 0, bool solid = true, double shade = 1.0)
{
    d = d > 0 ? d : w;
    arena.Bar(mat, new V3(cx, y0, cz), new V3(cx, y1, cz),
              [(-w / 2, -d / 2), (w / 2, -d / 2), (w / 2, d / 2), (-w / 2, d / 2)], solid, up: Polar(1, facing, 0), shade: shade);
}
// Classic octagonal chamfered ladder shaft (1.0 x 1.0 m with 0.2 m cut corners), matching original Ladder geometry.
void ChamferShaft(string mat, double cx, double cz, double y0, double y1, double w = 1.0, double c = 0.2,
                  bool solid = true, double shade = 1.0, (double, double, double, double)? colour = null)
{
    arena.Bar(mat, new V3(cx, y0, cz), new V3(cx, y1, cz),
              [.. Arena.Chamfered(w, w, c).Select(p => (p.U, p.V - w / 2))], solid, up: new V3(1, 0, 0), colour: colour, shade: shade);
}
// Classic octagonal chamfered ladder shaft with one continuous solid collision hull (no internal seams).
void ChamferColumn(double cx, double cz, double y0, double y1, (string Mat, double Top)[] bands, double w = 1.0, double c = 0.2, double hullC = -1)
{
    ChamferShaft(Hull, cx, cz, y0, y1, w, hullC >= 0 ? hullC : c, solid: true);
    double cur = y0;
    foreach (var (mat, top) in bands)
    {
        ChamferShaft(mat, cx, cz, cur, top, w, c, solid: false);
        cur = top;
    }
}
// Classic tapered stone pendant cone hanging under floating ladder shafts and trampolines.
void Pendant(string mat, double x, double z, double y, double r, double depth, double shade = 0.85, bool solid = false)
    => arena.Lathe(mat, [(0, y - depth), (r * 0.25, y - depth * 0.8), (r * 0.6, y - depth * 0.4), (r, y - depth * 0.08), (r, y), (0, y)],
                   solid, x, z, chord: 0.12, least: 12, shade: shade);
// Four-way rotational symmetry about the origin (0, 90, 180, 270 degrees).
void Four(double x, double z, Action<double, double> act)
{
    foreach (var (a, b) in new[] { (x, z), (-z, x), (-x, -z), (z, -x) })
        act(a, b);
}
// Closed annular lathe profile helper.
(double R, double Y)[] RingProf(double rIn, double rOut, double y0, double y1)
    => [(rIn, y0), (rOut, y0), (rOut, y1), (rIn, y1), (rIn, y0)];

// Stepped brick & sandstone corbel pendant hanging under floating warehouse blocks (visual + solid core).
void Corbel(double x, double z, double topY, double w = 1.0, double depth = 0.9, bool solid = false)
{
    Box(Stone, x - w * 0.48, x + w * 0.48, topY - depth * 0.25, topY, z - w * 0.48, z + w * 0.48, solid: solid, shade: 0.92);
    Box(Brick, x - w * 0.36, x + w * 0.36, topY - depth * 0.65, topY - depth * 0.25, z - w * 0.36, z + w * 0.36, solid: solid, shade: 0.86);
    Box(Stone, x - w * 0.20, x + w * 0.20, topY - depth, topY - depth * 0.65, z - w * 0.20, z + w * 0.20, solid: solid, shade: 0.80);
}

// Warm Hamburg harbour lantern: stands on a floor/post or hangs by an iron chain from hangTopY.
void Lantern(double x, double z, double baseY, double s = 1.0, bool post = false, double hangTopY = double.NaN)
{
    if (post)
    {
        Box(Stone, x - 0.26 * s, x + 0.26 * s, baseY, baseY + 0.45 * s, z - 0.26 * s, z + 0.26 * s, solid: false);
        Box(Iron, x - 0.07 * s, x + 0.07 * s, baseY + 0.45 * s, baseY + 2.35 * s, z - 0.07 * s, z + 0.07 * s, solid: false);
        baseY += 2.35 * s;
    }
    Box(Iron, x - 0.24 * s, x + 0.24 * s, baseY, baseY + 0.10 * s, z - 0.24 * s, z + 0.24 * s, solid: false);
    Box(Glow, x - 0.18 * s, x + 0.18 * s, baseY + 0.10 * s, baseY + 0.52 * s, z - 0.18 * s, z + 0.18 * s, solid: false);
    Box(Iron, x - 0.26 * s, x + 0.26 * s, baseY + 0.52 * s, baseY + 0.60 * s, z - 0.26 * s, z + 0.26 * s, solid: false);
    arena.Lathe(Copper, [(0, baseY + 0.60 * s), (0.30 * s, baseY + 0.60 * s), (0.04 * s, baseY + 0.92 * s), (0, baseY + 0.92 * s)],
                false, x, z, chord: 0.4, least: 4);
    if (!double.IsNaN(hangTopY) && hangTopY > baseY + 0.92 * s)
    {
        double chainBot = baseY + 0.92 * s, rosetteBot = hangTopY - 0.05;
        Box(Iron, x - 0.14 * s, x + 0.14 * s, rosetteBot, hangTopY, z - 0.14 * s, z + 0.14 * s, solid: false);
        if (rosetteBot > chainBot + 0.01)
            Box(Iron, x - 0.024 * s, x + 0.024 * s, chainBot, rosetteBot, z - 0.024 * s, z + 0.024 * s, solid: false);
        for (double y = chainBot + 0.06; y < rosetteBot - 0.04; y += 0.10)
            Box(Iron, x - 0.045 * s, x + 0.045 * s, y, y + 0.035, z - 0.045 * s, z + 0.045 * s, solid: false);
    }
}

// North German stepped brick gable (Treppengiebel) oriented along deg, centered at (cx, cz), rising from baseY.
void SteppedGable(double cx, double cz, double deg, double baseY, double width, double thick, int steps, double stepH)
{
    for (int i = 0; i < steps; i++)
    {
        double w = width * (1.0 - (double)i / (steps + 0.4));
        double y0 = baseY + i * stepH, y1 = y0 + stepH - 0.08;
        Shaft(Brick, cx, cz, y0, y1, w, thick, facing: deg, solid: false);
        Shaft(Stone, cx, cz, y1, y0 + stepH, w + 0.08, thick + 0.06, facing: deg, solid: false);
    }
}

// Pitched verdigris copper roof spanning from a to b with width 2*halfW and peak rise (strictly CCW triangle).
void CopperRoof(V3 a, V3 b, double halfW, double rise, bool solid = false)
    => arena.Bar(Copper, a, b, [(-halfW, 0), (halfW, 0), (0, rise)], solid);

// Classic original Ladder trampoline model: round mat in coloured stone rim on 6 wooden legs over octagonal Trim base.
var padList = new List<(double X, double Z, double Top)>();
void Pad(double x, double z, double bottom, double top, bool hangs = true)
{
    ChamferShaft("Trim", x, z, bottom, bottom + 0.3, 1.0, 0.2, solid: false);
    if (hangs)
        Pendant("Trim", x, z, bottom, 0.42, 0.5, 0.8);
    double rim = top - 0.12;
    arena.Lathe("Tinted", [(0.36, rim), (0.48, rim), (0.5, rim + 0.04), (0.5, top - 0.03), (0.47, top), (0.36, top), (0.34, top - 0.04), (0.36, rim)],
                false, x, z, chord: 0.1, least: 20, colour: SideOf(x, z));
    arena.Lathe("Mat", [(0, top - 0.07), (0.36, top - 0.07), (0.36, top - 0.04), (0, top - 0.04)], false, x, z, chord: 0.1, least: 20);
    for (int k = 0; k < 6; k++)
    {
        V3 f = Polar(0.4, 30 + 60 * k, 0);
        arena.Bar("Planks", new V3(x + f.X, bottom + 0.3, z + f.Z), new V3(x + f.X, rim, z + f.Z),
                  [.. Arena.Chamfered(0.07, 0.07, 0.02).Select(p => (p.U, p.V - 0.035))], false, up: new V3(1, 0, 0));
    }
    Box(Hull, x - 0.5, x + 0.5, bottom, top, z - 0.5, z + 0.5, solid: true);
    padList.Add((x, z, top));
}

// Iron warehouse climbing ladders (12-triangle crisp rails & rungs every 0.32 m: ~4x fewer tris than chamfered).
var strips = new List<(double X, double Z, int Dx, int Dz, double Y0, double Y1)>();
void Strip(double cx, double cz, int dx, int dz, double y0, double y1, bool four = true)
{
    if (four)
    {
        foreach (var (a, b, da, db) in new[] { (cx, cz, dx, dz), (-cz, cx, -dz, dx), (-cx, -cz, -dx, -dz), (cz, -cx, dz, -dx) })
            strips.Add((a, b, da, db, y0, y1));
    }
    else
        strips.Add((cx, cz, dx, dz, y0, y1));
}

// Outward Speicherstadt warehouse window (sandstone sill + warm glowing pane + dark iron mullion, safe for +-dx/dz).
void Window(double cx, double cz, int dx, int dz, double y0, double y1, double halfW = 0.22)
{
    double xA = cx + dx * 0.50 - (dx == 0 ? halfW : 0.0), xB = cx + dx * 0.55 + (dx == 0 ? halfW : 0.0);
    double zA = cz + dz * 0.50 - (dz == 0 ? halfW : 0.0), zB = cz + dz * 0.55 + (dz == 0 ? halfW : 0.0);
    double x0 = Math.Min(xA, xB), x1 = Math.Max(xA, xB), z0 = Math.Min(zA, zB), z1 = Math.Max(zA, zB);
    Box(Glow, x0, x1, y0, y1, z0, z1, solid: false);
    // Pale sandstone windowsill & lintel + slim iron cross mullion.
    double sx0 = x0 - (dx == 0 ? 0.06 : 0.0), sx1 = x1 + (dx == 0 ? 0.06 : 0.0);
    double sz0 = z0 - (dz == 0 ? 0.06 : 0.0), sz1 = z1 + (dz == 0 ? 0.06 : 0.0);
    Box(Stone, sx0, sx1, y0 - 0.10, y0, sz0, sz1, solid: false);
    Box(Stone, sx0, sx1, y1, y1 + 0.10, sz0, sz1, solid: false);
    double mx = (x0 + x1) / 2, mz = (z0 + z1) / 2, my = (y0 + y1) / 2;
    double ox0 = dx > 0 ? x1 : dx < 0 ? x0 - 0.02 : mx - 0.025, ox1 = dx > 0 ? x1 + 0.02 : dx < 0 ? x0 : mx + 0.025;
    double oz0 = dz > 0 ? z1 : dz < 0 ? z0 - 0.02 : mz - 0.025, oz1 = dz > 0 ? z1 + 0.02 : dz < 0 ? z0 : mz + 0.025;
    Box(Iron, ox0, ox1, y0, y1, oz0, oz1, solid: false);
    double hx0 = dx > 0 ? x1 + 0.02 : dx < 0 ? x0 - 0.04 : x0, hx1 = dx > 0 ? x1 + 0.04 : dx < 0 ? x0 - 0.02 : x1;
    double hz0 = dz > 0 ? z1 + 0.02 : dz < 0 ? z0 - 0.04 : z0, hz1 = dz > 0 ? z1 + 0.04 : dz < 0 ? z0 - 0.02 : z1;
    Box(Iron, hx0, hx1, my - 0.025, my + 0.025, hz0, hz1, solid: false);
}

// ============================================================================================================
// ACT 0: FLOATING SPEICHERSTADT QUAY COURTYARD (Y = 0.0 m, radius 17.4 m, 12 spawns at r = 13.0 m)
// ============================================================================================================
const double QuayOut = 17.4;
// Walkable cobblestone quay with pale sandstone accent rings (disjoint radial bands -> 0 overlap).
arena.Lathe(Cobble, RingProf(0.0, 8.2, -0.35, 0.0), true, chord: 1.0, least: 16);
arena.Lathe(Stone, RingProf(8.2, 8.7, -0.35, 0.0), true, chord: 1.0, least: 16);
arena.Lathe(Cobble, RingProf(8.7, 16.4, -0.35, 0.0), true, chord: 1.0, least: 16);
arena.Lathe(Stone, RingProf(16.4, QuayOut, -0.45, 0.0), true, chord: 1.0, least: 16);
// Stepped brick & sandstone vaulted quay underbelly tapering down to Y = -11.5 m.
arena.Lathe(Brick, [(0, -11.5), (1.4, -10.5), (3.8, -8.2), (7.5, -5.8), (11.5, -3.5), (15.4, -1.6),
                    (16.8, -0.45), (16.4, -0.45), (16.4, -0.35), (0, -0.35)], true, chord: 1.2, least: 16, shade: 0.88);
// Eight heavy radial brick foundation ribs under the quay (echoing Speicherstadt canal piers).
for (int k = 0; k < 8; k++)
{
    double deg = k * 45;
    arena.Bar(Stone, Arm(deg, 2.0, 0, -9.2), Arm(deg, 16.4, 0, -1.2), [(-0.45, -0.35), (0.45, -0.35), (0.45, 0.35), (-0.45, 0.35)], false);
}
// Outer quay brick parapet & riveted iron harbour railing, open at the 4 diagonal brick portals.
foreach (double m in arms)
{
    double a0 = Rad(m - 34), a1 = Rad(m + 34);
    arena.Lathe(Brick, RingProf(16.5, 17.2, 0.0, 0.85), true, a0: a0, a1: a1, chord: 1.0);
    arena.Lathe(Stone, RingProf(16.42, 17.28, 0.85, 1.00), true, a0: a0, a1: a1, chord: 1.0);
    arena.Lathe(Iron, RingProf(16.78, 16.90, 1.38, 1.48), false, a0: a0, a1: a1, chord: 1.0);
    for (int k = -2; k <= 2; k++)
    {
        V3 p = Polar(16.84, m + k * 14, 0);
        if (k == 0)
            Lantern(p.X, p.Z, 1.00, 0.95, post: true);
        else
            Box(Iron, p.X - 0.06, p.X + 0.06, 1.00, 1.38, p.Z - 0.06, p.Z + 0.06, solid: false);
    }
}
// Four diagonal North German brick portal gates with stepped gables, green copper roofs and harbour lanterns.
foreach (double d in diags)
{
    foreach (int s in new[] { -1, 1 })
    {
        V3 p = Arm(d, 16.8, s * 2.1, 0);
        Shaft(Stone, p.X, p.Z, 0.0, 0.45, 1.25, 1.25, facing: d);
        Shaft(Brick, p.X, p.Z, 0.45, 3.30, 1.08, 1.08, facing: d);
        Shaft(Stone, p.X, p.Z, 3.30, 3.55, 1.25, 1.25, facing: d);
    }
    V3 mid = Arm(d, 16.8, 0, 0);
    Shaft(Brick, mid.X, mid.Z, 3.55, 4.35, 5.4, 1.12, facing: d);
    Shaft(Stone, mid.X, mid.Z, 4.35, 4.55, 5.6, 1.26, facing: d);
    SteppedGable(mid.X, mid.Z, d, 4.55, 4.8, 1.04, 4, 0.45);
    CopperRoof(Arm(d, 16.1, 0, 4.55), Arm(d, 17.5, 0, 4.55), 2.55, 1.65);
    // Hanging harbour lantern centered under the brick arch lintel (Y = 3.55 m) on an iron chain.
    Lantern(mid.X, mid.Z, 2.45, 0.72, hangTopY: 3.55);
}
// Four ground-level classic trampolines on the cardinal axes (r = 9.5 m, 0.8 m tall).
Four(9.5, 0, (x, z) => Pad(x, z, 0.0, 0.80, hangs: false));

// Central Wasserschloss open brick arch pavilion (Y = 0..15.6 m): walk-through courtyard under the 1st gallery.
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
    {
        double px = sx * 2.3, pz = sz * 2.3;
        Box(Stone, px - 0.50, px + 0.50, 0.0, 0.50, pz - 0.50, pz + 0.50);
        Box(Brick, px - 0.42, px + 0.42, 0.50, 15.20, pz - 0.42, pz + 0.42);
        Box(Stone, px - 0.48, px + 0.48, 4.40, 4.70, pz - 0.48, pz + 0.48, solid: false);
        Box(Stone, px - 0.48, px + 0.48, 10.20, 10.50, pz - 0.48, pz + 0.48, solid: false);
        Box(Stone, px - 0.50, px + 0.50, 15.20, 15.60, pz - 0.50, pz + 0.50);
    }
// High brick arches & warm warehouse windows on the central pavilion at Y = 4.7..5.6 and 10.5..11.4.
foreach (double yArch in new[] { 4.70, 10.50 })
    foreach (int s in new[] { -1, 1 })
    {
        Box(Brick, -1.88, 1.88, yArch, yArch + 0.85, s * 2.3 - 0.34, s * 2.3 + 0.34);
        Box(Brick, s * 2.3 - 0.34, s * 2.3 + 0.34, yArch, yArch + 0.85, -1.88, 1.88);
    }
// Central warm glowing chandelier lantern suspended on an iron chain from crossed tie-beams anchored in the arches.
Box(Iron, -1.96, 1.96, 5.10, 5.20, -0.05, 0.05, solid: false);
Box(Iron, -0.05, 0.05, 5.10, 5.20, -1.96, -0.05, solid: false);
Box(Iron, -0.05, 0.05, 5.10, 5.20, 0.05, 1.96, solid: false);
Lantern(0, 0, 3.55, 1.05, hangTopY: 5.10);

// ============================================================================================================
// ACT 1: FOUR CORNER BRICK BELFRIES (0 -> 8 m), IRON FLEET BRIDGES (8 m) & UPPER SHAFTS (8 -> 16 m)
// ============================================================================================================
// Lower corner belfries at (+-5.5, +-5.5), classic chamfered 1.0 x 1.0 m shafts climbing cleanly to Y = 8.0 m deck.
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
    {
        double cx = sx * 5.5, cz = sz * 5.5;
        ChamferColumn(cx, cz, 0.0, 8.00, [(Stone, 0.40), (Brick, 7.65), (Stone, 8.00)], hullC: 0.0);
        // Corner iron & timber landing deck at Y = 8.0 m bridging lower belfry (+-5.5) to upper shaft (+-4.5).
        Box(Timber, sx > 0 ? 3.8 : -5.0, sx > 0 ? 5.0 : -3.8, 7.65, 8.00, sz > 0 ? 3.8 : -5.0, sz > 0 ? 5.0 : -3.8);
        Box(Timber, sx > 0 ? 5.0 : -6.0, sx > 0 ? 6.0 : -5.0, 7.65, 8.00, sz > 0 ? 3.8 : -5.0, sz > 0 ? 5.0 : -3.8);
        Box(Timber, sx > 0 ? 3.8 : -5.0, sx > 0 ? 5.0 : -3.8, 7.65, 8.00, sz > 0 ? 5.0 : -6.0, sz > 0 ? 6.0 : -5.0);
        // Corner harbour lantern standing squarely on the Y = 8.0 m timber deck.
        Lantern(sx * 5.72, sz * 4.18, 8.00, 0.62);
        // Two outer ladders meeting at the outer corner of each 1.0 x 1.0 m lower belfry (0 -> 8.0 m).
        Strip(cx, cz, sx, 0, 0.0, 8.0, four: false);
        Strip(cx, cz, 0, sz, 0.0, 8.0, four: false);
    }
// Riveted Speicherstadt iron & oak sky-bridges at Y = 8.0 m linking adjacent corner decks (with 1.8 m mid jump gap).
foreach (int s in new[] { -1, 1 })
    foreach (int seg in new[] { -1, 1 })
    {
        double a0 = seg > 0 ? 0.90 : -3.80, a1 = seg > 0 ? 3.80 : -0.90;
        Box(Timber, a0, a1, 7.70, 8.00, s * 5.0 - 0.55, s * 5.0 + 0.55);
        Box(Iron, a0, a1, 7.56, 7.70, s * 5.0 - 0.62, s * 5.0 + 0.62, solid: false);
        Box(Timber, s * 5.0 - 0.55, s * 5.0 + 0.55, 7.70, 8.00, a0, a1);
        Box(Iron, s * 5.0 - 0.62, s * 5.0 + 0.62, 7.56, 7.70, a0, a1, solid: false);
        // Outer iron truss handrail & posts (Poggenmühlen-Brücke silhouette, strictly outside walkable deck).
        double oz = s * 5.58;
        Box(Iron, a0, a1, 8.58, 8.68, oz - 0.04, oz + 0.04, solid: false);
        Box(Iron, oz - 0.04, oz + 0.04, 8.58, 8.68, a0, a1, solid: false);
        for (int p = 0; p <= 2; p++)
        {
            double u = a0 + (a1 - a0) * p / 2.0;
            Box(Iron, u - 0.04, u + 0.04, 7.70, 8.58, oz - 0.04, oz + 0.04, solid: false);
            Box(Iron, oz - 0.04, oz + 0.04, 7.70, 8.58, u - 0.04, u + 0.04, solid: false);
        }
    }
// Upper corner brick shafts at (+-4.5, +-4.5), classic chamfered 1.0 x 1.0 m shafts rising from Y = 8.0 to 16.0 m.
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
    {
        double cx = sx * 4.5, cz = sz * 4.5;
        ChamferColumn(cx, cz, 8.0, 15.60, [(Brick, 15.60)], hullC: 0.0);
        // Two outer ladders meeting at the corner, flush with the +-5.0 m First Gallery edge (8.0 -> 16.0 m).
        Strip(cx, cz, sx, 0, 8.0, 16.0, four: false);
        Strip(cx, cz, 0, sz, 8.0, 16.0, four: false);
    }

// First Speicherstadt Sky Gallery (Y = 15.6..16.0 m): outer +-5.0 m, open central well +-2.2 m.
Box(Cobble, -5.0, 5.0, 15.60, 16.00, 2.2, 5.0);
Box(Cobble, -5.0, 5.0, 15.60, 16.00, -5.0, -2.2);
Box(Cobble, 2.2, 5.0, 15.60, 16.00, -2.2, 2.2);
Box(Cobble, -5.0, -2.2, 15.60, 16.00, -2.2, 2.2);
// Overhanging green verdigris copper eaves & small stepped gables strictly between the corner ladders (-3.6..+3.6).
foreach (double m in arms)
{
    V3 mid = Arm(m, 5.0, 0, 0);
    arena.Bar(Copper, Arm(m, 5.0, -3.6, 15.60), Arm(m, 5.0, 3.6, 15.60), [(0, -0.75), (0.85, -0.75), (0, 0)], false);
    SteppedGable(Arm(m, 5.25, 0, 0).X, Arm(m, 5.25, 0, 0).Z, m, 15.60, 2.4, 0.38, 3, 0.34);
    V3 win = Arm(m, 5.02, 0, 0);
    Shaft(Glow, win.X, win.Z, 15.80, 16.25, 0.45, 0.08, facing: m, solid: false);
}

// ============================================================================================================
// ACT 2: ROTATING TWIN KONTOR TOWERS (16.0 -> 36.8 m) & CANTILEVERED CRANE BOUNCE PADS
// ============================================================================================================
// Lower East/West Twin Brick Towers at (+-3.5, 0), classic chamfered 1.0 x 1.0 m shafts rising 16.0 -> 27.2 m.
foreach (int sx in new[] { -1, 1 })
{
    double cx = sx * 3.5;
    ChamferColumn(cx, 0, 16.0, 27.20, [(Brick, 26.85), (Stone, 27.20)]);
    // Ladders on all 4 faces (outer face has a mid-height break so players corner-strafe or use side faces).
    Strip(cx, 0, sx, 0, 16.0, 20.8, four: false);
    Strip(cx, 0, sx, 0, 22.8, 27.2, four: false);
    Strip(cx, 0, -sx, 0, 16.0, 27.2, four: false);
    Strip(cx, 0, 0, 1, 16.0, 27.2, four: false);
    Strip(cx, 0, 0, -1, 16.0, 27.2, four: false);
}
// Four diagonal timber transfer balconies at (+-2.2, +-2.2, Y = 26.4 m) rotating route 90 deg to N/S towers.
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
    {
        double bx = sx * 2.2, bz = sz * 2.2;
        Box(Timber, bx - 0.85, bx + 0.85, 26.05, 26.40, bz - 0.85, bz + 0.85);
        Box(Iron, bx - 0.90, bx + 0.90, 25.92, 26.05, bz - 0.90, bz + 0.90, solid: false);
        Corbel(bx, bz, 25.92, 1.3, 0.95);
        Lantern(bx + sx * 0.62, bz + sz * 0.62, 26.40, 0.58);
    }
// Upper North/South Twin Brick Towers at (0, +-3.5), classic chamfered 1.0 x 1.0 m shafts rising 26.4 -> 36.8 m.
foreach (int sz in new[] { -1, 1 })
{
    double cz = sz * 3.5;
    Pendant(Stone, 0, cz, 25.60, 0.45, 0.60, 0.80);
    ChamferColumn(0, cz, 25.60, 36.80, [(Stone, 26.00), (Brick, 36.45), (Stone, 36.80)]);
    // Entry landing ledge on the inner side (z = +-1.9..+-2.95) at Y = 26.4 m for walk-on ladder access.
    Box(Timber, -0.85, 0.85, 26.05, 26.40, sz > 0 ? 1.90 : -2.95, sz > 0 ? 2.95 : -1.90);
    Corbel(0, sz * 2.42, 26.05, 1.0, 0.70);
    // Ladders on all 4 faces (26.4 -> 36.8 m), completely clear of the Second Gallery at z = +-2.0 m.
    Strip(0, cz, 0, -sz, 26.4, 36.8, four: false);
    Strip(0, cz, 0, sz, 26.4, 31.2, four: false);
    Strip(0, cz, 0, sz, 32.8, 36.8, four: false);
    Strip(0, cz, 1, 0, 26.4, 36.8, four: false);
    Strip(0, cz, -1, 0, 26.4, 36.8, four: false);
}
// Four floating classic trampolines catching falls from the twin towers (0.8 m tall).
foreach (int s in new[] { -1, 1 })
{
    Pad(s * 6.0, 0, 18.10, 18.90, hangs: true);
    Pad(0, s * 6.0, 28.40, 29.20, hangs: true);
}

// ============================================================================================================
// ACT 3: SECOND SPEICHER GALLERY (36.8 m), CENTRAL KLINKER SPIRE & 4 BAY-TURRETS (36.8 -> 56.0 m)
// ============================================================================================================
// Second Speicher Gallery (Y = 36.4..36.8 m): E-W bridge hall [-3.8..3.8] x [-2.0..2.0], central well +-1.1 m.
Box(Cobble, -3.8, 3.8, 36.40, 36.80, 1.1, 2.0);
Box(Cobble, -3.8, 3.8, 36.40, 36.80, -2.0, -1.1);
Box(Cobble, 1.1, 3.8, 36.40, 36.80, -1.1, 1.1);
Box(Cobble, -3.8, -1.1, 36.40, 36.80, -1.1, 1.1);
// Four short timber bridges across the hoisting shaft leading straight to the Central Spire (0, 0) at Y = 36.8 m.
foreach (int s in new[] { -1, 1 })
{
    Box(Timber, s > 0 ? 0.50 : -1.10, s > 0 ? 1.10 : -0.50, 36.45, 36.80, -0.50, 0.50);
    Box(Timber, -0.50, 0.50, 36.45, 36.80, s > 0 ? 0.50 : -1.10, s > 0 ? 1.10 : -0.50);
}
// Steep North German stepped gables & verdigris copper roofs on East/West flanks of the 2nd gallery.
foreach (int sx in new[] { -1, 1 })
{
    double deg = sx > 0 ? 0 : 180;
    arena.Bar(Copper, Arm(deg, 3.8, -1.9, 36.40), Arm(deg, 3.8, 1.9, 36.40), [(0, -0.75), (0.85, -0.75), (0, 0)], false);
    SteppedGable(sx * 4.04, 0, deg, 36.40, 2.8, 0.38, 4, 0.40);
    Shaft(Glow, sx * 3.80, 0, 36.85, 37.55, 0.52, 0.08, facing: deg, solid: false);
}
// Central Brick Spire (0, 0), classic chamfered 1.0 x 1.0 m shaft rising 36.4 -> 62.4 m.
Pendant(Stone, 0, 0, 36.40, 0.45, 0.60, 0.80);
ChamferColumn(0, 0, 36.40, 62.40, [(Brick, 56.00), (Copper, 62.05), (Stone, 62.40)]);
// Asymmetric staggered ladder gaps on the 4 spire faces (each face has 1 clean 2.4 m break, full corner overlaps).
Strip(0, 0, 1, 0, 36.8, 41.6, four: false); Strip(0, 0, 1, 0, 44.0, 62.4, four: false);
Strip(0, 0, -1, 0, 36.8, 44.8, four: false); Strip(0, 0, -1, 0, 47.2, 62.4, four: false);
Strip(0, 0, 0, 1, 36.8, 48.0, four: false); Strip(0, 0, 0, 1, 50.4, 62.4, four: false);
Strip(0, 0, 0, -1, 36.8, 51.2, four: false); Strip(0, 0, 0, -1, 53.6, 62.4, four: false);

// Four diagonal floating Klinker Bay-Turrets (Erkertürmchen) at (+-3.2, +-3.2), 38.0 -> 54.8 m, topped with trampolines.
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
    {
        double x = sx * 3.2, z = sz * 3.2;
        Pendant(Stone, x, z, 38.00, 0.45, 0.60, 0.80);
        ChamferColumn(x, z, 38.00, 54.80, [(Brick, 53.95), (Copper, 54.45), (Stone, 54.80)]);
        // Warm framed Speicherstadt windows on both outer flat faces of each corner turret.
        Window(x, z, sx, 0, 45.4, 47.0, 0.20);
        Window(x, z, 0, sz, 45.4, 47.0, 0.20);
        // Classic catch trampoline standing squarely on top of each turret (54.8 -> 55.6 m).
        Pad(x, z, 54.80, 55.60, hangs: false);
    }
// Four high-altitude cardinal classic trampolines at (+-4.2, 0) & (0, +-4.2), Y = 44.8 -> 45.6 m.
Four(4.2, 0, (x, z) => Pad(x, z, 44.80, 45.60, hangs: true));

// Upper Copper Observation Crown at Y = 55.6..56.0 m: slotted ring around central spire ladders (free passage!).
double Fold(double a) { double f = ((a % (Math.PI / 2)) + Math.PI / 2) % (Math.PI / 2); return Math.Min(f, Math.PI / 2 - f); }
Func<double, double> crownSlot = a => { double f = Fold(a); return (f <= Math.Atan(1.0 / 3) ? 1.5 / Math.Cos(f) : 0.5 / Math.Sin(f)) - 0.02; };
double[] SlotCorners(double a0, double a1) => [.. Enumerable.Range(-1, 6).SelectMany(q => new[] { q * 90 - 18.435, q * 90 + 18.435, q * 90 + 45.0 })
                                               .Select(Rad).Where(a => a > a0 + 1e-9 && a < a1 - 1e-9)];
double[] crownAng = Union(Arena.Angles(0, 2 * Math.PI, 2.7, 3.0), SlotCorners(0, 2 * Math.PI));
arena.Band(Cobble, crownSlot, Arena.Octagon(2.7, 3.0), 55.60, 56.00, crownAng, true);
arena.Band(Copper, crownSlot, Arena.Octagon(2.9, 3.25), 55.10, 55.60, crownAng, false);
foreach (int sx in new[] { -1, 1 })
    foreach (int sz in new[] { -1, 1 })
        Lantern(sx * 1.85, sz * 1.85, 56.00, 0.65);

// ============================================================================================================
// ACT 4: COPPER SPIRE DORMER DETOUR (62.4 -> 64.8 m) & SUMMIT CROWN CAPTURE ZONE (90.0 m)
// ============================================================================================================
// Four cantilevered Copper Dormers (Kupfer-Gauben) at (+-2.2, 0) & (0, +-2.2), classic chamfered shafts 62.4 -> 64.8 m.
Four(2.2, 0, (x, z) =>
{
    int dx = Math.Sign(x), dz = Math.Sign(z);
    Pendant(Stone, x, z, 62.40, 0.42, 0.55, 0.80);
    ChamferColumn(x, z, 62.40, 64.80, [(Copper, 64.45), (Stone, 64.80)]);
    // Inner face ladder (62.4 -> 64.8 m) facing the 62.4 m central spire cap (1.2 m edge-to-ladder hop!).
    Strip(x, z, -dx, -dz, 62.4, 64.8, four: false);
    // Warm framed dormer window on outer face.
    Window(x, z, dx, dz, 63.0, 64.0, 0.18);
});
// Final Copper Spire rising 64.8 -> 90.0 m (25.2 m straight climb) to the summit perch (CaptureZone at Y = 91.25 m).
Pendant(Stone, 0, 0, 64.80, 0.45, 0.55, 0.80);
ChamferColumn(0, 0, 64.80, 90.00, [(Copper, 89.65), (Stone, 90.00)]);
// Final 4-sided climb straight to the 90.0 m summit crown!
Strip(0, 0, 1, 0, 64.8, 90.0, four: true);

// ============================================================================================================
// BUILD IRON LADDER GEOMETRY (crisp 12-tri rails & rungs, 5 cm off wall face, non-solid)
// ============================================================================================================
foreach (var (cx, cz, dx, dz, y0, y1) in strips)
{
    V3 Face(double across, double y) => new(cx + dx * 0.545 - dz * across, y, cz + dz * 0.545 + dx * across);
    var up = new V3(dx, 0, dz);
    (double U, double V)[] rail = [(-0.028, -0.028), (0.028, -0.028), (0.028, 0.028), (-0.028, 0.028)];
    (double U, double V)[] rung = [(-0.020, -0.020), (0.020, -0.020), (0.020, 0.020), (-0.020, 0.020)];
    foreach (int s in new[] { -1, 1 })
        arena.Bar(Iron, Face(s * 0.30, y0 + 0.02), Face(s * 0.30, y1 - 0.01), rail, false, up);
    for (double y = y0 + 0.16; y < y1 - 0.08; y += 0.32)
        arena.Bar(Iron, Face(-0.272, y), Face(0.272, y), rung, false);
}

// ============================================================================================================
// REWRITE LADDER_* AND PAD_* ENTITIES IN TheLadderCollision.sdprefab
// ============================================================================================================
{
    string prefab = Path.Combine(root, "KotH.Shared/Assets/Maps/TheLadder/TheLadderCollision.sdprefab");
    string Id(string name, string part) => new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"TheLadder/{name}/{part}")))
        .ToString().ToUpperInvariant();
    string Key(string name, string part) => Id(name, part).Replace("-", "").ToLowerInvariant();
    string F(double v) => Math.Round(v, 4).ToString("0.0###", CultureInfo.InvariantCulture);
    var made = new List<(string Name, string Text)>();
    void Entity(string name, double x, double y, double z, double yaw, string component)
    {
        double half = Rad(yaw) / 2;
        string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        string pos = "{X: " + F(x) + ", Y: " + F(y) + ", Z: " + F(z) + "}";
        string rot = "{X: 0.0, Y: " + R(Math.Sin(half)) + ", Z: 0.0, W: " + R(Math.Cos(half)) + "}";
        made.Add((name, $$"""
                    -   Entity:
                            Id: {{Id(name, "entity")}}
                            Name: {{name}}
                            Components:
                                {{Key(name, "transform")}}: !TransformComponent
                                    Id: {{Id(name, "transform")}}
                                    Position: {{pos}}
                                    Rotation: {{rot}}
                                    Scale: {X: 1.0, Y: 1.0, Z: 1.0}
                                    Children: {}
                                {{Key(name, "component")}}: {{component.Replace("@ID", Id(name, "component"))}}
            """));
    }
    for (int k = 0; k < strips.Count; k++)
    {
        var (cx, cz, dx, dz, y0, y1) = strips[k];
        Entity($"Ladder_{k}", cx + dx * 0.5, y0, cz + dz * 0.5, Math.Atan2(-dx, -dz) * 180 / Math.PI,
               $"!KotH.Ladder\n                        Id: @ID\n                        Width: 1.0\n                        Height: {F(y1 - y0)}");
    }
    for (int k = 0; k < padList.Count; k++)
    {
        var (px, pz, top) = padList[k];
        Entity($"Pad_{k}", px, top, pz, 0,
               "!KotH.BouncePad\n                        Id: @ID\n                        Size: {X: 1.0, Y: 1.0}\n                        Bounce: 0.9");
    }
    string text = File.ReadAllText(prefab);
    int parts = text.IndexOf("    Parts:\n");
    var blocks = text[(parts + "    Parts:\n".Length)..].Split("        -   Entity:\n").Skip(1)
        .Select(b => "        -   Entity:\n" + b).Where(b => !b.Contains("Name: Ladder_") && !b.Contains("Name: Pad_")).ToList();
    var kept = blocks.Select(b => b.Split('\n')[1].Trim()[4..]).ToHashSet();
    var refs = text[..parts].Split('\n').Where(l => !l.StartsWith("        - ref!! ") || kept.Contains(l[16..].Trim()));
    string head = string.Join("\n", refs).TrimEnd('\n') + "\n" + string.Concat(made.Select(m => $"        - ref!! {Id(m.Name, "entity")}\n"));
    File.WriteAllText(prefab, head + "    Parts:\n" + string.Concat(blocks) + string.Concat(made.Select(m => m.Text + "\n")));
    Console.WriteLine($"TheLadderCollision.sdprefab: {strips.Count} ladders, {padList.Count} pads");
}

// ============================================================================================================
// CULL UNSEEN CONTACT FACES, CHECK FOR Z-FIGHTING OVERLAPS & WRITE GLB + COLLISION
// ============================================================================================================
Piece[] drawn = [.. arena.Pieces.Values.Where(p => p.Name != Arena.Hull)];
int culled = Arena.CullContacts(drawn, name => name != Glow);
Console.WriteLine($"{culled} triangles against other faces left out");
{
    var faces = new Dictionary<(long, long, long, long), List<(string Name, V3 A, V3 B, V3 C)>>();
    foreach (Piece piece in drawn)
        for (int t = 0; t < piece.Idx.Count; t += 3)
        {
            V3 a = piece.Pos[piece.Idx[t]], b = piece.Pos[piece.Idx[t + 1]], c = piece.Pos[piece.Idx[t + 2]];
            V3 n = V3.Cross(V3.Sub(b, a), V3.Sub(c, a));
            double l = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            if (l < 1e-8)
                continue;
            n = new V3(n.X / l, n.Y / l, n.Z / l);
            var key = ((long)Math.Round(n.X * 500), (long)Math.Round(n.Y * 500), (long)Math.Round(n.Z * 500),
                       (long)Math.Round((n.X * a.X + n.Y * a.Y + n.Z * a.Z) * 500));
            if (!faces.TryGetValue(key, out var list))
                faces[key] = list = new();
            list.Add((piece.Name, a, b, c));
        }
    int overlaps = 0;
    var where = new Dictionary<string, int>();
    foreach (var (key, list) in faces)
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
                    string at = $"{tris[i].Name}/{tris[j].Name} at ({Math.Round(tris[i].Mid.X)}, {Py.F(tris[i].Mid.Y, 2)}, {Math.Round(tris[i].Mid.Z)})";
                    where[at] = where.GetValueOrDefault(at) + 1;
                }
    }
    foreach (var (at, count) in where.OrderBy(w => w.Key).Take(60))
        Console.WriteLine($"overlap: {at} x{count}");
    Console.WriteLine($"{overlaps} overlapping face pairs in {where.Count} places");
}

string glb = Path.Combine(root, "KotH.Game/Resources/Models/TheLadder.glb");
Output.WriteGlb(glb, drawn.Select(p => p.ToPart()));
foreach (Piece p in drawn)
    Console.WriteLine($"  {p.Name,-15} {p.Idx.Count / 3,7} triangles");
string sdm3d = Path.Combine(root, "KotH.Game/Assets/Models/TheLadder.sdm3d");
string[] slotNames = File.Exists(sdm3d) ? [.. File.ReadAllLines(sdm3d).Where(l => l.TrimStart().StartsWith("Name: ")).Select(l => l.Trim()[6..])] : [];
if (!slotNames.SequenceEqual(drawn.Select(p => p.Name)))
    Console.WriteLine($"warning: TheLadder.sdm3d's slots ({string.Join(", ", slotNames)}) are not the glb's materials in order " +
                      $"({string.Join(", ", drawn.Select(p => p.Name))}): fix the slots, else materials land on the wrong parts");
Console.WriteLine($"TheLadder.glb: {drawn.Sum(p => p.Idx.Count / 3)} triangles, {Py.F(new FileInfo(glb).Length / 1e6, 1)} MB");
Console.WriteLine($"{strips.Count} ladder strips, {strips.Sum(s => s.Y1 - s.Y0):F1} m total; {padList.Count} pads");

string data = Path.Combine(root, "KotH.Shared/Resources/Maps/TheLadderTerrain.bin");
MapCollision collision = MapCollision.FromTriangles(arena.SolidPos, arena.SolidIdx, MapCollision.ChunkSize);
using (var file = File.Create(data))
    collision.Write(file);
Console.WriteLine($"TheLadderTerrain.bin: {collision.Chunks.Count} chunks, {collision.TriangleCount} triangles, " +
                  $"at most {collision.Chunks.Max(c => c.Triangles.Length / 3)} per chunk, {Py.F(new FileInfo(data).Length / 1e6, 2)} MB");
return 0;

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path);
