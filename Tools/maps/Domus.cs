#!/usr/bin/env -S dotnet run
// Map "Domus" (once "Atrium") after Shotbow's Smash map cp_atrium_2 (used with Shotbow's permission), built anew as a
// round arena in a Roman dress (Luca: light stone and concrete): its plan and measures (heights x 0.8) as
// lathed rings, columns and arches (ArenaShapes.cs), MountDestiny's trees. Writes Domus.glb and DomusTerrain.bin.
//   dotnet run Tools/maps/Domus.cs   then Tools/maps/MapUV --map Domus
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
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using KotH.MapFormat;
using KotH.Tools;
using KotH.Tools.Maps;

string root = Path.GetFullPath(Path.Combine(Here(), "../.."));
var arena = new Arena();
var chunky = Arena.Chamfered;
double Rad(double degrees) => degrees * Math.PI / 180;
V3 Polar(double r, double degrees, double y) => new(r * Math.Cos(Rad(degrees)), y, r * Math.Sin(Rad(degrees)));
double[] arms = [0, 90, 180, 270];
double[] Union(params double[][] sets) => [.. sets.SelectMany(a => a).Distinct().Order()];
// A point by an arm m: along it from the middle, across it (to the left looking out), at height y.
V3 Arm(double m, double along, double across, double y)
    => new(along * Math.Cos(Rad(m)) - across * Math.Sin(Rad(m)), y, along * Math.Sin(Rad(m)) + across * Math.Cos(Rad(m)));
// A chamfered box w x d (d along facing) standing at (x, z) from bottom to top.
void Box(string material, V3 at, double bottom, double top, double w, double d, bool solid, double facing = 0)
    => arena.Bar(material, new V3(at.X, bottom, at.Z), new V3(at.X, top, at.Z),
                 [.. chunky(w, d, Math.Min(0.05, Math.Min(w, d) / 6)).Select(p => (p.U, p.V - d / 2))], solid, up: Polar(1, facing, 0));

// Roman parts: travertine for trims, columns' feet and heads, arches; white marble for shafts; light concrete
// for walls, ceilings and the shaft; bronze for metal. Where a finer shape replaces an old one, the old one
// stays as the invisible hull (Arena.Hull), so the collision, the bots' jumps and the feel stay the same.
const string Trim = "Travertine", Pillar = "Marble", Cast = "Concrete", Floor = "Flagstone", Metal = "Bronze", Roof = "Tiles";
const string Hull = Arena.Hull;
// A turned part that is drawn only (no collision), with few sides.
void Turned(string material, (double R, double Y)[] profile, V3 at, int least = 8)
    => arena.Lathe(material, profile, false, at.X, at.Z, chord: 0.15, least: least);
// Where a leaf would show through a pot standing at (x, z) on base: below its rim, within its outside (r, y) profile.
Func<V3, bool> InPot(V3 at, double base_, (double R, double Y)[] outside) => v =>
{
    double y = v.Y - base_, r = Math.Sqrt((v.X - at.X) * (v.X - at.X) + (v.Z - at.Z) * (v.Z - at.Z));
    if (y > outside[^1].Y + 0.02)
        return false;
    for (int k = 1; k < outside.Length; k++)
        if (y <= outside[k].Y)
        {
            double t = Math.Clamp((y - outside[k - 1].Y) / Math.Max(outside[k].Y - outside[k - 1].Y, 1e-9), 0, 1);
            return r < outside[k - 1].R + (outside[k].R - outside[k - 1].R) * t + 0.03;
        }
    return r < outside[^1].R + 0.03;
};
// A baluster standing at (x, z) from bottom to top: a foot, a swelling belly, a neck under the rail.
void Baluster(V3 at, double bottom, double top, double r)
{
    double h = top - bottom;
    Turned(Trim, [(r * 1.1, bottom), (r * 0.7, bottom + h * 0.16), (r * 1.25, bottom + h * 0.42), (r * 0.55, bottom + h * 0.8),
                  (r * 1.0, bottom + h * 0.92), (r * 1.0, top)], at, 6);
}
// An arch in a wall facing normal: its opening 2 halfWidth wide, the intrados rising from spring by rise (a
// half circle at rise = halfWidth); a ring of voussoirs (the keystone proud), spandrels up to top. Drawn only.
void Arch(V3 mid, V3 normal, double halfWidth, double spring, double rise, double ring, double thick, double top)
{
    double R = (halfWidth * halfWidth + rise * rise) / (2 * rise), c = spring + rise - R, end = Math.Atan2(spring - c, halfWidth);
    V3 across = V3.Cross(new V3(0, 1, 0), normal);
    V3 At(V3 o, double along) => new(o.X + normal.X * along, 0, o.Z + normal.Z * along);
    void Piece(string material, (double U, double V)[] section, double depth)
    {
        double area = 0;
        for (int i = 0; i < section.Length; i++)
            area += section[i].U * section[(i + 1) % section.Length].V - section[(i + 1) % section.Length].U * section[i].V;
        arena.Bar(material, At(mid, -depth / 2), At(mid, depth / 2), area < 0 ? [.. section.Reverse()] : section, false);
    }
    (double U, double V) On(double radius, double phi) => (radius * Math.Cos(phi), c + radius * Math.Sin(phi));
    int n = Math.Max(5, (int)Math.Ceiling((Math.PI - 2 * end) * R / 0.32)) | 1;
    double ex = R + ring, from = halfWidth < ex ? Math.Acos(halfWidth / ex) : 0;
    for (int k = 0; k < n; k++)
    {
        double a0 = end + (Math.PI - 2 * end) * k / n, a1 = end + (Math.PI - 2 * end) * (k + 1) / n;
        bool key = k == n / 2;
        double outer = R + ring * (key ? 1.25 : 1.0);
        Piece(Trim, [On(R, a0), On(R, a1), On(outer, a1), On(outer, a0)], thick + (key ? 0.1 : 0.04));
        // The spandrels: from the opening's top corner to this voussoir's back (its part inside the opening),
        // on the same corners so no slit stays between them.
        double p0 = Math.Max(a0, from), p1 = Math.Min(a1, Math.PI - from);
        if (key)
        {
            // Beside the keystone: up to the crown's line on both sides.
            Piece(Cast, [(halfWidth, top), On(ex, a0), (0, top)], thick - 0.02);
            Piece(Cast, [(-halfWidth, top), (0, top), On(ex, a1)], thick - 0.02);
        }
        else if (p1 > p0 + 1e-9)
            Piece(Cast, [((p0 + p1) / 2 < Math.PI / 2 ? halfWidth : -halfWidth, top), On(ex, p0), On(ex, p1)], thick - 0.02);
    }
}

// ---- the plan (metres; the shaft's middle is the origin, the upper floor's top is 0; the map's heights x 0.8) ----
const double Shaft = 9.0, InnerOut = 20.5, OuterIn = 23.0, OuterOut = 32.0, ArmEnd = 36.0, ArmWidth = 5.0, Slab = 0.8;
const double Hall = -5.6, HallEdge = 20.0, ShaftFoot = -22.4;
const double GardenIn = 10.5, GardenOut = 20.1, GardenTop = 6.4, GardenUnder = 4.8, GardenRim = 7.2;
const double Facade = 24.2, FacadeTop = 4.8, Eave = 25.7, LogRing = 20.0, LogTop = 4.0;
const double CanalIn = 24.8, CanalOut = 25.6;
// The half angle of an arm's 1 m channel where it leaves the ring channel, and where its straight edge crosses.
double mouth = Math.Asin(0.5 / CanalOut), Mouth = CanalOut * Math.Cos(mouth);
// The way up from the hall: stones H, the lower platform, stones M, the upper floor, stones A, the zone, stones B, the garden.
const double ZoneTop = 3.2, LowerTop = -3.2, PlatformRadius = 3.5;

// ---- floors: the upper ones thin slabs, the outer ring on rock; the hall under the inner one ----
// The inner floor: a glass octagon round the shaft lights the hall below; cobble on both sides of it.
const double GlassSide = 10.0, GlassDiagonal = 11.31, Beyond = 12.5;
Func<double, double> glassIn = Arena.Octagon(GlassSide - 0.5, GlassDiagonal - 0.5), glassOut = Arena.Octagon(GlassSide + 0.5, GlassDiagonal + 0.5);
double[] glassAngles = Union(Arena.Angles(0, 2 * Math.PI, GlassSide - 0.5, GlassDiagonal - 0.5),
                             Arena.Angles(0, 2 * Math.PI, GlassSide + 0.5, GlassDiagonal + 0.5));
arena.Band(Floor, _ => Shaft, glassIn, -Slab, 0, glassAngles, true);
arena.Band("Glass", glassIn, glassOut, -0.08, 0, glassAngles, true);
arena.Band(Floor, glassOut, _ => Beyond, -Slab, 0, glassAngles, true);
// The hall's ceiling under the inner floor: concrete, a skin 1 cm under the slabs (drawn only).
arena.Band(Cast, _ => Shaft, glassIn, -Slab - 0.01, -Slab - 0.01, glassAngles, false);
arena.Band(Cast, glassOut, _ => Beyond, -Slab - 0.01, -Slab - 0.01, glassAngles, false);
arena.Lathe(Cast, [(Beyond, -Slab - 0.01), (InnerOut - 0.01, -Slab - 0.01)], false);
// The skylight's frame: a marble lip round both edges, bronze bars under the glass across it and at its corners.
arena.Band(Pillar, a => glassIn(a) - 0.15, a => glassIn(a) + 0.03, 0, 0.03, glassAngles, true);
arena.Band(Pillar, a => glassOut(a) - 0.03, a => glassOut(a) + 0.15, 0, 0.03, glassAngles, true);
void SkylightBar(V3 a, V3 b) => arena.Bar(Metal, a with { Y = -0.14 }, b with { Y = -0.14 }, chunky(0.09, 0.12, 0.02), false);
foreach (var (dist, reach) in new[] { (GlassSide, GlassDiagonal * Math.Sqrt(2) - GlassSide), (GlassDiagonal, (2 * GlassSide - GlassDiagonal * Math.Sqrt(2)) / Math.Sqrt(2)) })
    for (int q = 0; q < 4; q++)
    {
        double phi = (dist == GlassSide ? 0 : 45) + 90 * q;
        int bars = (int)Math.Round(2 * Math.Abs(reach) / 1.5);
        for (int i = 1; i < bars; i++)
        {
            double along = -Math.Abs(reach) + 2 * Math.Abs(reach) * i / bars;
            SkylightBar(Arm(phi, dist - 0.48, along, 0), Arm(phi, dist + 0.48, along, 0));
        }
    }
foreach (double m in arms)
    foreach (int side in new[] { -1, 1 })
    {
        // The corners where a side meets a diagonal, inner to outer.
        V3 Corner(double sd, double dg) => Arm(m, sd, side * (dg * Math.Sqrt(2) - sd), 0);
        SkylightBar(Corner(GlassSide - 0.5, GlassDiagonal - 0.5), Corner(GlassSide + 0.5, GlassDiagonal + 0.5));
    }
arena.Lathe(Floor, [(Beyond, -Slab), (InnerOut, -Slab), (InnerOut, -0.13), (InnerOut - 0.03, -0.04), (InnerOut - 0.12, 0), (Beyond, 0)], true);
arena.Lathe(Floor, [(24.8, 0), (OuterIn + 0.12, 0), (OuterIn + 0.03, -0.04), (OuterIn, -0.13), (OuterIn, -Slab)], true);
// The hall's floor, the shaft's concrete lining under it, three travertine courses round the shaft (drawn only).
arena.Lathe(Floor, [(HallEdge, Hall - 0.6), (HallEdge, Hall - 0.08), (HallEdge - 0.08, Hall), (Shaft + 0.08, Hall)], true);
arena.Lathe(Cast, [(Shaft + 0.08, Hall), (Shaft, Hall - 0.08), (Shaft, ShaftFoot), (Shaft + 0.5, ShaftFoot)], true);
foreach (double y in new[] { Hall - 0.5, -11.0, -16.0 })
    arena.Lathe(Trim, [(Shaft + 0.1, y - 0.35), (Shaft - 0.04, y - 0.35), (Shaft - 0.04, y), (Shaft + 0.1, y)], false);

// ---- rock: an earth cone under the hall round the shaft's lining, a flat stone ring under the outer floor ----
((double, double, double, double), double) RockPaint(V3 p, double low, double high)
    => (Arena.Plain, 0.72 + 0.28 * Math.Clamp((p.Y - low) / (high - low), 0, 1));
arena.Rock([(Shaft + 0.5, ShaftFoot), (11.5, -21), (14, -19.5), (16.8, -17), (18.7, -14), (19.9, -11), (20.3, -8.5), (HallEdge, Hall - 0.6)],
           11, 0.8, 4.0, true, colour: (p, n) => (Arena.Grass, 0.65 + 0.35 * Math.Clamp((p.Y + 22) / 16.0, 0, 1)));
arena.Rock([(OuterIn, -Slab), (23.0, -3), (23.3, -6.5), (25, -8.2), (28, -7.2), (30.6, -4.6), (32.1, -2.2), (OuterOut, -Slab)],
           12, 0.5, 4.0, true, colour: (p, n) => RockPaint(p, -8, -1));

// ---- the bridges over the open ring: low rails on ledges, a keel under the middle ----
var tubs = new Mesh(null!);
int seedTubs = 500;
foreach (double m in arms)
{
    // The deck: straight sides, its ends on the floors' circles where their bevelled rims begin, so no face lies on another.
    double from = InnerOut - 0.12, to = OuterIn + 0.12, w = ArmWidth / 2, a0 = Rad(m), side = Math.Asin(w / from);
    arena.Band(Floor, _ => from, a => Math.Min(to, w / Math.Max(Math.Abs(Math.Sin(a - a0)), 1e-9)), -1.65, 0,
               Union([a0 - side, a0 - Math.Asin(w / to), a0 + Math.Asin(w / to), a0 + side], Arena.Angles(a0 - side, a0 + side)), true);
    arena.Bar(Trim, Arm(m, InnerOut, 0, -2.4), Arm(m, OuterIn + 0.2, 0, -2.4), chunky(1.0, 0.8, 0.06), true);
    foreach (int s in new[] { -1, 1 })
    {
        arena.Bar(Trim, Arm(m, InnerOut, s * 3, -0.6), Arm(m, 22.85, s * 3, -0.6), chunky(1.0, 0.6, 0.05), true);
        // The rail: a balustrade (plinth, balusters, a coping) over the old rail's hull.
        arena.Bar(Hull, Arm(m, InnerOut + 0.1, s * 3, 0), Arm(m, OuterIn - 0.1, s * 3, 0), chunky(0.9, 0.4, 0.05), true);
        arena.Bar(Trim, Arm(m, InnerOut + 0.1, s * 3, 0), Arm(m, OuterIn - 0.1, s * 3, 0), chunky(0.8, 0.07, 0.02), false);
        arena.Bar(Trim, Arm(m, InnerOut + 0.1, s * 3, 0.31), Arm(m, OuterIn - 0.1, s * 3, 0.31), chunky(0.9, 0.09, 0.03), false);
        for (double along = InnerOut + 0.35; along < OuterIn - 0.3; along += 0.33)
            Baluster(Arm(m, along, s * 3, 0), 0.07, 0.31, 0.07);
    }
}

// ---- the outer floor: cobble with a glass channel out along each arm, a crenellated kerb, a grass strip, a low rim ----
const double Kerb = 30.0, GrassIn = 30.4, GrassOut = 31.4, ArmFloor = 35.5;
foreach (double m in arms)
{
    double a0 = Rad(m), a1 = Rad(m + 90), tip = Math.Asin(0.5 / GrassIn), full = Math.Asin(0.5 / 25.6);
    Func<double, double> slotted = a => Math.Min(GrassIn, Math.Max(25.6, Math.Max(0.5 / Math.Sin(a - a0), 0.5 / Math.Sin(a1 - a))));
    // Across an arm the floor ends on the straight line where the arm's floor begins (a circle left a dark wedge).
    double straight = Math.Atan(2.5 / GrassIn);
    Func<double, double> edge = a => Math.Min(a - a0, a1 - a) <= straight + 1e-9 ? GrassIn / Math.Cos(Math.Min(a - a0, a1 - a)) : GrassIn;
    arena.Band(Floor, slotted, edge, -Slab, 0, Union([a0 + tip, a0 + straight, a1 - straight, a1 - tip], Arena.Angles(a0 + full, a1 - full)), true);
    // Between the arms' parapets: a balustrade (over the old low wall's hull) with a coping, pedestals with caps
    // every 3 m; behind it the grass and the rim.
    double k = Math.Asin(2.5 / Kerb);
    arena.Lathe(Hull, [(Kerb + 0.3, 0), (Kerb + 0.3, 0.45), (Kerb - 0.3, 0.45), (Kerb - 0.3, 0)], true, a0: a0 + k, a1: a1 - k, chord: 0.5);
    arena.Lathe(Trim, [(Kerb + 0.25, 0), (Kerb + 0.25, 0.08), (Kerb - 0.25, 0.08), (Kerb - 0.25, 0), (Kerb + 0.25, 0)], false, a0: a0 + k, a1: a1 - k,
                chord: 0.5);
    arena.Lathe(Trim, [(Kerb + 0.38, 0.45), (Kerb + 0.38, 0.52), (Kerb + 0.33, 0.57), (Kerb - 0.33, 0.57), (Kerb - 0.38, 0.52), (Kerb - 0.38, 0.45),
                           (Kerb + 0.38, 0.45)], true, a0: a0 + k, a1: a1 - k, chord: 0.5);
    int piers = (int)Math.Round((a1 - a0 - 2 * k) * Kerb / 3.0);
    for (int i = 0; i <= piers; i++)
    {
        double a = m + (k + (a1 - a0 - 2 * k) * i / piers) * 180 / Math.PI;
        if (i == 0 || i == piers)
            continue;
        V3 c = Polar(Kerb, a, 0);
        Box(Trim, c, 0, 0.85, 0.7, 0.7, true, a);
        Box(Trim, c, 0.85, 0.97, 0.84, 0.84, true, a);
        Box(Trim, c, 0.97, 1.04, 0.6, 0.6, true, a);
    }
    // Balusters between the pedestals, about 0.36 m apart.
    for (int i = 0; i < piers; i++)
    {
        double p0 = a0 + k + (a1 - a0 - 2 * k) * i / piers, p1 = a0 + k + (a1 - a0 - 2 * k) * (i + 1) / piers;
        double gap0 = p0 + (i == 0 ? 0 : 0.42 / Kerb), gap1 = p1 - (i == piers - 1 ? 0 : 0.42 / Kerb);
        int count = (int)Math.Round((gap1 - gap0) * Kerb / 0.36);
        for (int j = 0; j < count; j++)
            Baluster(Polar(Kerb, (gap0 + (gap1 - gap0) * (j + 0.5) / count) * 180 / Math.PI, 0), 0.08, 0.45, 0.075);
    }
    double g = Math.Asin(2.5 / GrassIn);
    arena.Lathe("Terrain", [(GrassOut, 0), (GrassIn, 0)], true, a0: a0 + g, a1: a1 - g, colour: Arena.Grass);
    double e = Math.Asin(2.5 / OuterOut);
    arena.Lathe(Trim, [(OuterOut, -Slab), (OuterOut, 0.36), (OuterOut - 0.04, 0.4), (GrassOut + 0.04, 0.4), (GrassOut, 0.36), (GrassOut, 0)],
                true, a0: a0 + e, a1: a1 - e);
}

// ---- the arms: a balcony out from the rim on stepped corbels, concrete parapets with marble panels and a bronze
// brazier in a niche, the channel to its end ----
foreach (double m in arms)
{
    foreach (int s in new[] { -1, 1 })
    {
        arena.Bar(Floor, Arm(m, GrassIn, s * 1.5, -Slab), Arm(m, ArmFloor, s * 1.5, -Slab), chunky(2.0, Slab, 0.04), true);
        foreach (var (from, to) in new[] { (Kerb, 33.6), (34.4, ArmFloor + 1.0) })
        {
            arena.Bar(Cast, Arm(m, from, s * 2, 0), Arm(m, to, s * 2, 0), chunky(1.0, 0.8, 0.05), true);
            // The plinth reaches 3 cm past the wall's ends, so no two end faces lie on one another.
            arena.Bar(Trim, Arm(m, from - 0.03, s * 2, 0), Arm(m, to + 0.03, s * 2, 0), chunky(1.06, 0.12, 0.02), false);
            // Marble panels on both faces, one per metre.
            int panels = (int)Math.Floor(to - from);
            for (int i = 0; i < panels; i++)
                foreach (int f in new[] { -1, 1 })
                {
                    double along = from + (to - from) * (i + 0.5) / panels;
                    arena.Bar(Pillar, Arm(m, along - 0.36, s * 2 + f * 0.5, 0.24), Arm(m, along + 0.36, s * 2 + f * 0.5, 0.24),
                              chunky(0.04, 0.42, 0.01), false);
                }
        }
        arena.Bar(Trim, Arm(m, Kerb - 0.05, s * 2, 0.8), Arm(m, ArmFloor + 1.05, s * 2, 0.8), chunky(1.1, 0.4, 0.06), true);
        V3 fire = Arm(m, 34, s * 2, 0);
        arena.Lathe(Metal, [(0.3, 0), (0.36, 0.22), (0.3, 0.24), (0.26, 0.12), (0, 0.12)], true, fire.X, fire.Z, chord: 0.05, least: 12);
        // The brazier's three lion feet.
        for (int f = 0; f < 3; f++)
        {
            double a = Rad(120 * f + m);
            Turned(Metal, [(0, 0), (0.06, 0), (0.05, 0.08), (0.03, 0.14), (0, 0.14)], new V3(fire.X + 0.34 * Math.Cos(a), 0, fire.Z + 0.34 * Math.Sin(a)), 6);
        }
        arena.Lathe("Glow", [(0, 0.1), (0.22, 0.24), (0.16, 0.48), (0.05, 0.7), (0, 0.74)], false, fire.X, fire.Z, chord: 0.05, least: 10);
    }
    arena.Bar(Trim, Arm(m, 34.5, 0, -Slab), Arm(m, ArmFloor + 0.1, 0, -Slab), chunky(1.0, Slab, 0.04), true);
    // The channel: glass over water in a trough, from the facade's channel to the balcony's end.
    arena.Bar(Trim, Arm(m, Mouth, 0, -Slab), Arm(m, 34.5, 0, -Slab), chunky(1.0, 0.35, 0.0), false);
    // From just inside the ring channel's edge (its chords lie up to 5 mm in), so the two waters meet without a gap.
    arena.Bar("Water", Arm(m, Mouth, 0, -0.2), Arm(m, 34.5, 0, -0.2), chunky(1.0, 0.0, 0.0), false);
    arena.Bar("Glass", Arm(m, Mouth, 0, -0.01), Arm(m, 34.5, 0, -0.01), chunky(1.0, 0.0, 0.0), true);
    for (int i = 0; i < 4; i++)
    {
        double top = -Slab * (i + 1), nose = ArmFloor - 0.5 - i;
        arena.Bar(Trim, Arm(m, 0, -2.5, top - Slab), Arm(m, 0, 2.5, top - Slab), [(30.6, 0), (nose, 0), (nose, Slab), (30.6, Slab)], true);
        arena.Bar(Trim, Arm(m, 0, -2.5, top - 0.4), Arm(m, 0, 2.5, top - 0.4), [(nose, 0), (nose + 0.5, 0), (nose + 0.5, 0.4), (nose, 0.4)], true);
    }
    // Leaves hang over the balcony's end.
    foreach (var (across, y, r) in new[] { (-1.7, -0.6, 0.5), (-0.6, -1.0, 0.45), (0.5, -0.7, 0.5), (1.5, -1.3, 0.45), (-1.4, -1.6, 0.35), (1.0, -2.0, 0.35) })
        KotH.Tools.Maps.Trees.Leaves(tubs, new PyRandom(seedTubs++), [(Arm(m, ArmFloor + 0.25, across, y), r)]);
}

// A column on the floor at (x, z): travertine base and capital, the shaft of material.
void Column(double x, double z, double bottom, double top, double r, string shaft)
{
    double w = r + 0.12;
    arena.Lathe(Trim, [(w, bottom), (w, bottom + 0.2), (r + 0.06, bottom + 0.3), (r, bottom + 0.38)], true, x, z, chord: 0.2, least: 14);
    arena.Lathe(shaft, [(r, bottom + 0.38), (r, top - 0.38)], true, x, z, chord: 0.2, least: 14);
    arena.Lathe(Trim, [(r, top - 0.38), (r + 0.06, top - 0.3), (w, top - 0.2), (w, top), (0, top)], true, x, z, chord: 0.2, least: 14);
}

// ---- round the garden: 24 Tuscan columns inside, the arcade outside, the tiled roof from the garden's rim ----
// A square block at radius r and angle a (degrees) from bottom to top, its sides along and across the ring,
// centred on r (chunky's depth runs from 0: the blocks under the logs stood 0.4 m outward of them).
void Block(string material, double r, double a, double bottom, double top, double width, bool solid = true)
    => arena.Bar(material, Polar(r, a, bottom), Polar(r, a, top), [.. chunky(width, width, 0.05).Select(p => (p.U, p.V - width / 2))],
                 solid, up: Polar(1, a, 0));
// A carved panel on a face at radius r looking outward (out = 1) or inward (-1): a marble frame, a travertine middle.
void Panel(double r, double a, double y, double size, int out_)
{
    Plate(Pillar, r, a, y - size / 2, y + size / 2, size, 0.04, out_);
    Plate(Trim, r, a, y - size * 0.3, y + size * 0.3, size * 0.6, 0.08, out_);
}
// A thin plate on a face at radius r, standing out by depth towards out_ (1 outward, -1 inward).
void Plate(string material, double r, double a, double bottom, double top, double width, double depth, int out_)
    => arena.Bar(material, Polar(r - out_ * 0.02, a, bottom), Polar(r - out_ * 0.02, a, top), chunky(width, depth + 0.02, 0.012), false,
                 up: Polar(out_, a, 0));
foreach (double a in new[] { 8.5, 24.0, 36.9, 53.1, 66.0, 81.5 }.SelectMany(a => arms.Select(m => m + a)))
{
    // A pedestal, the marble shaft (the old log's hull), a torus at its foot, an echinus and abacus under the impost.
    Block(Trim, LogRing, a, 0, 0.8, 0.8);
    Block(Trim, LogRing, a, LogTop, GardenUnder, 0.8);
    foreach (int s in new[] { 1, -1 })
        Panel(LogRing + s * 0.4, a, 0.4, 0.56, s);
    V3 foot = Polar(LogRing, a, 0);
    arena.Lathe(Pillar, [(0.3, 0.8), (0.3, LogTop)], true, foot.X, foot.Z, chord: 0.15, least: 12);
    Turned(Trim, [(0.3, 0.8), (0.4, 0.8), (0.4, 0.86), (0.36, 0.94), (0.3, 0.98)], foot, 12);
    Turned(Trim, [(0.3, LogTop - 0.34), (0.33, LogTop - 0.3), (0.33, LogTop - 0.26), (0.3, LogTop - 0.22), (0.36, LogTop - 0.1), (0.4, LogTop - 0.02),
                  (0.4, LogTop), (0.3, LogTop)], foot, 12);
}
// The arcade per quarter, from an arm's opening to the quarter's middle and mirrored: piers with pilasters,
// arched windows with bronze grilles, arched openings, slender marble columns; spans (bottom, top) of wall in
// each, the openings between. Walls and sills are the old facade's, so is the hull of what is drawn finer
// (a sill's concrete ends under its coping: no two faces at one height).
(char Kind, double Bays)[] half = [('P', 1), ('W', 1), ('O', 1), ('S', 1), ('O', 1), ('W', 1), ('P', 1), ('W', 1), ('V', 2), ('W', 1),
                                   ('P', 1), ('W', 1), ('O', 1), ('S', 0.5)];
double opening = Math.Asin((ArmWidth / 2) / Facade) * 180 / Math.PI;
double bay = (45 - opening) / half.Sum(e => e.Bays);
void Wall(string material, double a0, double a1, double bottom, double top, double thick, double r = Facade, bool solid = true)
    => arena.Lathe(material, [(r + thick / 2, bottom), (r + thick / 2, top), (r - thick / 2, top), (r - thick / 2, bottom),
                              (r + thick / 2, bottom)], solid, a0: Rad(a0), a1: Rad(a1), least: 2);
// The opening's arch under the lintel at 4.0: a half circle, the voussoirs 0.18 deep, in a wall thick through.
const double Lintel = 4.0, ArchRing = 0.18;
double Spring(double lo, double hi) => Lintel - Facade * Math.Sin(Rad(hi - lo) / 2) - ArchRing;
void Arcade(double lo, double hi, double thick)
{
    double w = Facade * Math.Sin(Rad(hi - lo) / 2);
    Arch(Polar(Facade * Math.Cos(Rad(hi - lo) / 2), (lo + hi) / 2, 0), Polar(1, (lo + hi) / 2, 0), w, Lintel - w - ArchRing, w, ArchRing, thick, Lintel);
}
// Bronze bars across a window's opening: a post in the middle up to the arch, rails to the jambs below it.
void Bars(double lo, double hi, double bottom, double top)
{
    V3 mid = Polar(Facade, (lo + hi) / 2, 0);
    arena.Lathe(Hull, [(0.06, bottom), (0.06, top)], true, mid.X, mid.Z, chord: 0.05, least: 8);
    arena.Lathe(Metal, [(0.05, bottom), (0.05, top - ArchRing)], false, mid.X, mid.Z, chord: 0.05, least: 8);
    for (double y = bottom + 0.3; y < Spring(lo, hi) - 0.05; y += 0.4)
        arena.Bar(Metal, Polar(Facade, lo, y), Polar(Facade, hi, y), chunky(0.06, 0.06, 0.015), false, up: Polar(1, (lo + hi) / 2, 0));
}
// A pilaster on a pier's face (out 1 outward, -1 inward): base, a fluted-looking shaft of three strips, capital.
void Pilaster(double a, int out_, double half)
{
    double r = Facade + out_ * half;
    Plate(Trim, r, a, 1.15, 1.35, 0.78, 0.1, out_);
    foreach (double k in new[] { -0.2, 0.0, 0.2 })
        Plate(Trim, r, a + k / Facade * 180 / Math.PI, 1.35, 3.72, 0.16, 0.07, out_);
    Plate(Trim, r, a, 3.72, 4.0, 0.8, 0.12, out_);
}
foreach (double m in arms)
    foreach (int dir in new[] { 1, -1 })
    {
        double at = opening;
        foreach (var (kind, bays) in half)
        {
            double from = m + dir * at, to = m + dir * (at + bay * bays);
            (double lo, double hi) = (Math.Min(from, to), Math.Max(from, to));
            at += bay * bays;
            switch (kind)
            {
                case 'P':
                    // A pier: concrete, a travertine string course, pilasters on both faces, a frieze panel.
                    Wall(Cast, lo, hi, 0, FacadeTop, 1.2);
                    Wall(Trim, lo - 0.05, hi + 0.05, 0.8, 1.15, 1.32);
                    foreach (int s in new[] { 1, -1 })
                    {
                        Pilaster((lo + hi) / 2, s, 0.6);
                        Panel(Facade + s * 0.6, (lo + hi) / 2, 4.4, 0.6, s);
                    }
                    break;
                case 'W':
                    Wall(Trim, lo, hi, 0, 0.35, 1.1);
                    Wall(Hull, lo, hi, 0.35, 1.2, 1.0);
                    Wall(Cast, lo, hi, 0.35, 1.12, 1.0, solid: false);
                    Wall(Trim, lo, hi, 1.12, 1.2, 1.08, solid: false);
                    Bars(lo, hi, 1.2, Lintel);
                    Wall(Cast, lo, hi, Lintel, FacadeTop, 1.0);
                    Arcade(lo, hi, 1.0);
                    break;
                case 'O':
                    Wall(Trim, lo, hi, 0, 0.35, 1.1);
                    Wall(Hull, lo, hi, 0.35, 1.8, 1.0);
                    Wall(Cast, lo, hi, 0.35, 1.72, 1.0, solid: false);
                    Wall(Trim, lo, hi, 1.72, 1.8, 1.08, solid: false);
                    Wall(Cast, lo, hi, Lintel, FacadeTop, 1.0);
                    Arcade(lo, hi, 1.0);
                    break;
                case 'V':
                    Wall(Trim, lo, hi, 0, 0.35, 1.1);
                    Wall(Hull, lo, hi, 0.35, 1.0, 1.0);
                    Wall(Cast, lo, hi, 0.35, 0.92, 1.0, solid: false);
                    Wall(Trim, lo, hi, 0.92, 1.0, 1.08, solid: false);
                    Wall(Cast, lo, hi, Lintel, FacadeTop, 1.0);
                    Arcade(lo, hi, 1.0);
                    break;
                default:
                    // A slender marble column (over the old post's hull) on a pedestal, the wall over it; the one in
                    // the quarter's middle belongs to both halves and is drawn by the first only.
                    double c = dir > 0 ? hi : lo, w = bay * 0.2;
                    Wall(Trim, lo, hi, 0, 0.35, 1.1);
                    Wall(Cast, lo, hi, 0.35, 1.6, 1.0);
                    Wall(Cast, lo, hi, Lintel, FacadeTop, 1.0);
                    if (bays < 1 && dir < 0)
                        break;
                    Wall(Hull, c - w, c + w, 1.6, Lintel, 0.5);
                    V3 post = Polar(Facade, c, 0);
                    Turned(Trim, [(0, 1.6), (0.3, 1.6), (0.3, 1.7), (0.24, 1.78), (0.2, 1.84)], post, 12);
                    Turned(Pillar, [(0.2, 1.84), (0.2, 3.76)], post, 12);
                    Turned(Trim, [(0.2, 3.76), (0.24, 3.84), (0.32, 3.92), (0.32, Lintel), (0, Lintel)], post, 12);
                    foreach (int s in new[] { 1, -1 })
                        Panel(Facade + s * 0.5, c, 1.2, 0.5, s);
                    break;
            }
        }
    }
// The entablature over the arcade (architrave, frieze, a cornice drawn out on both sides).
arena.Lathe(Trim, [(Facade + 0.55, FacadeTop), (Facade + 0.55, 5.5), (Facade - 0.55, 5.5), (Facade - 0.55, FacadeTop),
                   (Facade + 0.55, FacadeTop)], true);
foreach (int s in new[] { 1, -1 })
    arena.Lathe(Trim, s > 0 ? [(Facade + 0.55, 5.3), (Facade + 0.66, 5.36), (Facade + 0.68, 5.5), (Facade + 0.55, 5.5)]
                            : [(Facade - 0.55, 5.5), (Facade - 0.68, 5.5), (Facade - 0.66, 5.36), (Facade - 0.55, 5.3)], false);
// The roof: rows of flat tiles from the eave up to the garden's rim, each with a small lip, a concrete underside;
// half-round cover tiles over the joints run down the slope (drawn only).
{
    const double Inner = GardenOut - 0.3, Rows = 10;
    double Top(double r) => 5.2 + (GardenRim - 5.2) * (Eave - r) / (Eave - Inner);
    arena.Lathe(Cast, [(Inner, GardenRim - 0.35), (Eave, 4.85)], true);
    var roof = new List<(double R, double Y)> { (Eave, 4.85), (Eave, 5.2) };
    for (int k = 1; k <= Rows; k++)
    {
        double r = Eave - (Eave - Inner) * k / Rows;
        roof.Add((r + 0.02, Top(r) - 0.06));
        roof.Add((r, Top(r)));
    }
    arena.Lathe(Roof, [.. roof], true);
    (double U, double V)[] cover = [(-0.08, -0.06), (0.08, -0.06), (0.08, 0), (0.06, 0.035), (0, 0.05), (-0.06, 0.035), (-0.08, 0)];
    for (int k = 0; k < 320; k++)
    {
        double a = 360.0 * (k + 0.5) / 320;
        arena.Bar(Roof, Polar(Eave + 0.03, a, Top(Eave + 0.03)), Polar(Inner + 0.15, a, Top(Inner + 0.15)), cover, false);
    }
}
// Over each arm's entrance a tiled gable, its ridge running out from the roof, a travertine pediment at its end
// (tympanum, raking and level cornices); bronze lamps hang under its eave.
foreach (double m in arms)
{
    (double U, double V)[] gable = [(-3.2, 0), (3.2, 0), (0.2, 1.35), (-0.2, 1.35)];
    arena.Bar(Roof, Polar(21.6, m, 5.1), Polar(26.3, m, 5.1), gable, true);
    arena.Bar(Trim, Polar(26.28, m, 5.1), Polar(26.34, m, 5.1), gable, false);
    arena.Bar(Cast, Polar(Eave, m, 5.09), Polar(26.28, m, 5.09), chunky(6.36, 0.005, 0.0), false);
    V3 tangent = Polar(1, m + 90, 0);
    V3 End(double u, double v) => new(Polar(26.36, m, 0).X + tangent.X * u, 5.1 + v, Polar(26.36, m, 0).Z + tangent.Z * u);
    foreach (int s in new[] { -1, 1 })
        arena.Bar(Trim, End(s * 3.32, -0.02), End(s * 0.12, 1.37), chunky(0.2, 0.14, 0.03), false);
    arena.Bar(Trim, End(-3.3, -0.1), End(3.3, -0.1), chunky(0.2, 0.16, 0.03), false);
    foreach (int s in new[] { -1, 1 })
    {
        V3 p = Polar(25.7, m + s * 5.4, 4.3);
        Lantern(p, 5.1);
    }
}
// A lamp: a glowing box in a bronze frame at p, hung on a bronze rod from the height hold.
void Lantern(V3 p, double hold)
{
    arena.Bar("Glow", new V3(p.X, p.Y - 0.2, p.Z), new V3(p.X, p.Y + 0.2, p.Z), chunky(0.3, 0.3, 0.04), false, up: new V3(1, 0, 0));
    foreach (double y in new[] { p.Y - 0.25, p.Y + 0.2 })
        arena.Bar(Metal, new V3(p.X, y, p.Z), new V3(p.X, y + 0.06, p.Z), chunky(0.38, 0.38, 0.03), false, up: new V3(1, 0, 0));
    arena.Lathe(Metal, [(0.03, p.Y + 0.26), (0.03, hold)], false, p.X, p.Z, chord: 0.05, least: 6);
}

// ---- the garden ring on the columns: grass in a travertine rim, an architrave inside, a coffered concrete ceiling ----
arena.Lathe(Cast, [(GardenIn, GardenUnder), (GardenOut, GardenUnder)], true);
arena.Lathe(Trim, [(GardenOut, GardenUnder), (GardenOut, GardenRim), (GardenOut - 0.6, GardenRim), (GardenOut - 0.6, GardenTop)], true);
arena.Lathe("Terrain", [(GardenOut - 0.6, GardenTop), (GardenIn + 0.4, GardenTop)], true, colour: Arena.Grass);
arena.Lathe(Trim, [(GardenIn + 0.4, GardenTop), (GardenIn + 0.04, GardenTop), (GardenIn, GardenTop - 0.04), (GardenIn, 5.6)], true);
arena.Lathe(Trim, [(GardenIn, 5.6), (GardenIn - 0.06, 5.55), (GardenIn - 0.06, GardenUnder + 0.05), (GardenIn, GardenUnder)], true);
// The architrave's fasciae and a cornice under the rim (drawn only).
arena.Lathe(Trim, [(GardenIn - 0.06, 5.2), (GardenIn - 0.1, 5.2), (GardenIn - 0.1, 5.24), (GardenIn - 0.06, 5.28)], false);
arena.Lathe(Trim, [(GardenIn, 6.0), (GardenIn - 0.12, 6.06), (GardenIn - 0.16, 6.2), (GardenIn, 6.2)], false);
foreach (double a in new[] { 8.5, 24.0, 36.9, 53.1, 66.0, 81.5 }.SelectMany(a => arms.Select(m => m + a)))
    Panel(GardenOut - 0.6, a, 6.8, 0.5, -1);
for (int k = 0; k < 24; k++)
{
    double a = 7.5 + 15 * k;
    arena.Bar(Trim, Polar(GardenIn + 0.3, a, GardenUnder - 0.4), Polar(GardenOut - 0.5, a, GardenUnder - 0.4), chunky(0.4, 0.4, 0.05), true);
}
// Ring ribs between the radial ones close the coffers.
foreach (double rib in new[] { 13.3, 16.4 })
    arena.Lathe(Trim, [(rib + 0.15, GardenUnder - 0.3), (rib + 0.15, GardenUnder), (rib - 0.15, GardenUnder), (rib - 0.15, GardenUnder - 0.3),
                       (rib + 0.15, GardenUnder - 0.3)], false);
for (int k = 0; k < 8; k++)
{
    double a = 26.6 + 90 * (k / 2) + (k % 2) * 36.8;
    Block(Metal, 11.2, a, GardenUnder - 0.4, GardenUnder, 0.8, false);
}

// ---- the lit glass channel round the facade's foot: water near the arms, light between; tubs at the entrances ----
arena.Lathe(Trim, [(CanalOut, -0.45), (CanalIn, -0.45), (CanalIn, 0)], true);
// Glass and water leave out each arm's mouth, filled by one straight-edged piece that meets the arm's channel exactly.
void MouthPiece(string material, double m, double y, bool solid)
    => arena.Band(material, _ => CanalIn, _ => CanalOut, y, y, [Rad(m) - mouth, Rad(m) + mouth], solid);
foreach (double m in arms)
{
    arena.Lathe("Glass", [(CanalOut, -0.01), (CanalIn, -0.01)], true, a0: Rad(m) + mouth, a1: Rad(m + 90) - mouth);
    MouthPiece("Glass", m, -0.01, true);
}foreach (double m in arms)
{
    foreach (var (lo, hi) in new[] { (Rad(m - 20), Rad(m) - mouth), (Rad(m) + mouth, Rad(m + 20)) })
        arena.Lathe("Water", [(CanalOut, -0.2), (CanalIn, -0.2)], false, a0: lo, a1: hi);
    MouthPiece("Water", m, -0.2, false);
    // Walls close the water's basin; between the basins lamp tiles lie under the glass.
    foreach (int s in new[] { -1, 1 })
        arena.Bar(Trim, Polar(CanalIn, m + s * 20, -0.45), Polar(CanalOut, m + s * 20, -0.45), chunky(0.1, 0.43, 0.01), false);
    const int Tiles = 18;
    for (int i = 0; i < Tiles; i++)
    {
        double c = m + 20 + 50 * (i + 0.5) / Tiles, span = 0.35 / ((CanalIn + CanalOut) / 2) * 180 / Math.PI;
        arena.Bar("Glow", Polar(25.2, c - span, -0.45), Polar(25.2, c + span, -0.45), chunky(0.6, 0.12, 0.03), false);
    }
    foreach (int s in new[] { -1, 1 })
    {
        V3 p = Polar(26.5, m + s * 7.4, 0);
        // A marble crater on a foot, over the old tub's hull.
        arena.Lathe(Hull, [(0.5, 0), (0.55, 0.6), (0.48, 0.62), (0.45, 0.5), (0, 0.5)], true, p.X, p.Z, chord: 0.15, least: 14);
        (double R, double Y)[] crater = [(0.34, 0), (0.34, 0.06), (0.2, 0.12), (0.16, 0.2), (0.3, 0.28), (0.52, 0.5), (0.58, 0.6), (0.56, 0.64)];
        Turned(Pillar, [(0, 0), .. crater, (0.5, 0.62), (0.46, 0.52), (0, 0.52)], p, 16);
        KotH.Tools.Maps.Trees.Leaves(tubs, new PyRandom(seedTubs++), [(new V3(p.X, 1.0, p.Z), 0.6), (new V3(p.X, 1.6, p.Z), 0.5)], InPot(p, 0, crater));
    }
}

// ---- the hall under the inner floor (octagonal like the glass): benches and a ceiling beam round its edge,
// arched doorways under the arms, eight small trees, lights in the floor and over the doorways, terracotta
// planters on pedestals ----
const double BenchSide = 18.0, BenchDiagonal = 17.68;
Func<double, double> Bench(double off) => Arena.Octagon(BenchSide + off, BenchDiagonal + off);
double[] BenchAngles(double a0, double a1) => Union(Arena.Angles(a0, a1, BenchSide - 1.5, BenchDiagonal - 1.5),
                                                    Arena.Angles(a0, a1, BenchSide + 0.5, BenchDiagonal + 0.5));
foreach (double m in arms)
{
    double[] between = BenchAngles(Rad(m + 7), Rad(m + 83));
    arena.Band(Trim, Bench(-1.5), Bench(-0.5), Hall, Hall + 0.4, between, true);
    arena.Band(Trim, Bench(-0.5), Bench(0.5), Hall, Hall + 0.8, between, true);
    arena.Band(Floor, Bench(0.5), _ => HallEdge, Hall, Hall + 0.8, between, true);
    // The doorway out under the arm, a flat arch under its lintel, a light hung over it.
    foreach (int s in new[] { -1, 1 })
        Box(Trim, Arm(m, 19, s * 2.2, 0), Hall, -3.2, 0.7, 0.7, true, m);
    arena.Bar(Trim, Arm(m, 19, -2.55, -3.2), Arm(m, 19, 2.55, -3.2), chunky(0.7, 0.8, 0.05), true);
    Arch(Arm(m, 19, 0, 0), Polar(1, m, 0), 1.85, -3.65, 0.3, 0.15, 0.7, -3.2);
    Box("Glow", Arm(m, 19, 0, 0), -2.4, -1.6, 0.6, 0.6, false, m);
    Box("Glow", Polar(15.6, m + 45, 0), Hall - 0.1, Hall + 0.015, 0.9, 0.9, false, m + 45);
    foreach (double a in new[] { m + 26.6, m + 63.4 })
    {
        V3 t = Polar(13.4, a, 0);
        Box(Pillar, t, Hall - 0.05, Hall + 0.02, 1.2, 1.2, false, a);
        Box(Trim, t, Hall - 0.05, Hall + 0.04, 0.7, 0.7, false, a);
        arena.Lathe("Bark", [(0.12, Hall), (0.08, Hall + 1.8), (0, Hall + 1.9)], true, t.X, t.Z, chord: 0.05, least: 8);
        KotH.Tools.Maps.Trees.Leaves(tubs, new PyRandom(seedTubs++), [(new V3(t.X, Hall + 1.3, t.Z), 0.6), (new V3(t.X, Hall + 1.9, t.Z), 0.5)]);
    }
    foreach (double a in new[] { m + 34.5, m + 55.5 })
    {
        V3 p = Polar(19.4, a, 0);
        Box(Trim, p, Hall, Hall + 1.6, 0.9, 0.9, true, a);
        Box(Trim, p, Hall + 1.5, Hall + 1.62, 1.0, 1.0, false, a);
        arena.Lathe(Hull, [(0.17, Hall + 1.6), (0.24, Hall + 1.92), (0.21, Hall + 1.95), (0.18, Hall + 1.85), (0, Hall + 1.85)], true, p.X, p.Z,
                    chord: 0.05, least: 10);
        (double R, double Y)[] planter = [(0.12, 1.6), (0.1, 1.66), (0.14, 1.72), (0.26, 1.88), (0.28, 1.96), (0.25, 1.97)];
        Turned(Roof, [(0, Hall + 1.6), .. planter.Select(q => (q.R, Hall + q.Y)), (0.22, Hall + 1.9), (0, Hall + 1.9)], p, 12);
        KotH.Tools.Maps.Trees.Leaves(tubs, new PyRandom(seedTubs++), [(new V3(p.X, Hall + 2.15, p.Z), 0.3)], InPot(p, Hall, planter));
    }
}
double[] round = BenchAngles(0, 2 * Math.PI);
arena.Band(Trim, Bench(-1.5), Bench(-0.5), -1.2, -Slab, round, true);
arena.Band(Trim, Bench(-0.5), Bench(0.5), -1.6, -Slab, round, true);
arena.Band(Cast, Bench(0.5), _ => InnerOut, -1.6, -Slab, round, true);
// Small columns by the skylight's corners.
foreach (double m in arms)
    foreach (int s in new[] { -1, 1 })
    {
        V3 c = Arm(m, GlassSide + 1.0, s * 5.3, 0);
        Column(c.X, c.Z, 0, 0.9, 0.14, Pillar);
    }

// ---- the zone and the lower platform in the shaft: a marble disc in a travertine podium on a smaller drum, four
// glowing rods under it ----
void Platform(double top)
{
    arena.Lathe(Trim, [(0, top - 1.3), (2.6, top - 1.3), (2.6, top - 0.5), (PlatformRadius, top - 0.5), (PlatformRadius, top - 0.06),
                           (PlatformRadius - 0.06, top), (PlatformRadius - 0.6, top)], true, chord: 0.3, least: 28);
    arena.Lathe(Pillar, [(PlatformRadius - 0.6, top), (0, top)], true, chord: 0.3, least: 28);
    arena.Lathe(Metal, [(0, top - 1.42), (0.6, top - 1.42), (0.62, top - 1.3)], true, chord: 0.1, least: 12);
    // The podium's mouldings: a cyma under its rim and a torus round the drum's foot (drawn only).
    arena.Lathe(Trim, [(PlatformRadius, top - 0.5), (PlatformRadius + 0.1, top - 0.44), (PlatformRadius + 0.1, top - 0.38), (PlatformRadius, top - 0.32)],
                false, chord: 0.3, least: 28);
    arena.Lathe(Trim, [(2.6, top - 1.3), (2.7, top - 1.24), (2.7, top - 1.14), (2.6, top - 1.08)], false, chord: 0.3, least: 28);
    for (int k = 0; k < 4; k++)
    {
        V3 p = Polar(1.41, 45 + 90 * k, 0);
        arena.Lathe("Glow", [(0, top - 2.05), (0.07, top - 2.0), (0.07, top - 1.3)], false, p.X, p.Z, chord: 0.05, least: 8);
    }
}
Platform(ZoneTop);
Platform(LowerTop);
// The stepping stones: floating travertine discs, each on a capital and a broken marble drum hanging under it.
void Stone(double r, double a, double radius, double top, int seed, double depth = 1.2)
{
    const double T = 0.4;
    V3 c = Polar(r, a, 0);
    // The disc: a flat underside rounded off into its rim (Luca: the chamfer there looked odd), a bevelled top edge.
    const double Round = 0.14;
    var disc = new List<(double R, double Y)> { (0, top - T) };
    for (int k = 0; k <= 4; k++)
    {
        double t = k * Math.PI / 8;
        disc.Add((radius - Round + Round * Math.Sin(t), top - T + Round - Round * Math.Cos(t)));
    }
    disc.AddRange([(radius, top - 0.08), (radius - 0.08, top), (0, top)]);
    arena.Lathe(Trim, [.. disc], false, c.X, c.Z, chord: 0.15, least: 32);
    arena.Lathe(Hull, [(0, top - T), (radius - 0.15, top - T), (radius, top - T + 0.12), (radius, top - 0.08), (radius - 0.08, top), (0, top)],
                true, c.X, c.Z, chord: 0.3, least: 20);
    // The drum reaches half as far down as the old rock did (Luca).
    double drum = radius * 0.55, neck = top - T - 0.32, bottom = neck - (depth - 0.32) / 2;
    arena.Lathe(Trim, [(drum, neck), (drum + 0.05, neck + 0.04), (radius * 0.72, neck + 0.16), (radius * 0.86, top - T)], true, c.X, c.Z, chord: 0.15,
                least: 24);
    // The drum's broken end: its rim tilted by the seed.
    double tilt = 0.08 + 0.05 * (seed % 3);
    arena.Lathe(Pillar, [(0, bottom - tilt), (drum * 0.6, bottom - tilt * 0.6), (drum, bottom), (drum, neck)], true, c.X, c.Z, chord: 0.15, least: 24);
}
// Nine stones: two per step, three to the zone (of the first sixteen, which wind round the shaft).
foreach (int k in new[] { 0, 2 })
{
    Stone(6.6, 22.5 + 90 * k, 1.2, -4.0, 30 + k);   // H: from the hall
    Stone(6.6, 67.5 + 90 * k, 1.2, -1.6, 34 + k);   // M: up to the upper floor
    Stone(7.0, 90 + 90 * k, 1.3, 4.8, 26 + k);      // B: to the garden
}
foreach (int k in new[] { 0, 1, 3 })
    Stone(6.2, 45 + 90 * k, 1.2, 1.6, 22 + k);      // A: to the zone
// Four outer stepping stones between the bridges (45, 135, 225, 315 deg): high enough to walk under, reachable from the pier to the roof.
for (int k = 0; k < 4; k++)
    Stone(28.0, 45 + 90 * k, 1.2, 3.25, 38 + k, depth: 0.9);


// ---- trees in the garden, where the map's eight stood ----
(int X, int Z)[] gardenTrees = [(-16, 1), (-12, 10), (-11, -10), (0, -15), (0, 16), (10, -12), (13, 9), (16, 0)];
var rng = new PyRandom(11);
for (int i = 0; i < gardenTrees.Length; i++)
    Tree(gardenTrees[i].X, gardenTrees[i].Z, GardenTop, rng.RandInt(4, 5), 1100 + i);

// A MountDestiny tree standing at (x, ground, z).
void Tree(double x, double z, double ground, int trunk, int seed)
{
    var mesh = new Mesh(null!);
    KotH.Tools.Maps.Trees.Grow(mesh, new PyRandom(seed), 0, 0, 0, trunk)();
    arena.Take(mesh, new V3(x - 0.5, ground, z - 0.5));
}

// ---- the five floating islands round the arena: rock with a grass top, a well at the waterfall's foot, a tholos
// (a stepped podium, ten columns, an entablature, a stepped concrete roof) under a grassy deck with a tree ----
// Round the arena high up (Luca: seen from the floor, not too evenly): angle (degrees), distance, the temple's floor.
(double Angle, double Distance, double Top)[] islands = [(24, 66, 41), (93, 84, 56), (148, 71, 47), (229, 88, 60), (304, 75, 50)];
for (int i = 0; i < islands.Length; i++)
{
    double x = islands[i].Distance * Math.Cos(Rad(islands[i].Angle)), z = islands[i].Distance * Math.Sin(Rad(islands[i].Angle));
    double top = islands[i].Top, y = top - 11.2, deck = top + 9.0;
    arena.Rock([(0, y), (3.5, y + 2.5), (6.5, y + 6.5), (7.6, y + 9.6), (7.3, y + 10.9), (6.6, top - 0.05), (0, top)], 50 + i, 0.9, 4.0, true, x, z,
               colour: (p, n) => (n.Y > 0.7 && p.Y > top - 0.9 ? Arena.Grass : Arena.Plain, 0.75 + 0.25 * Math.Clamp((p.Y - y) / 11.0, 0, 1)));
    // Seen from 66 m and more: coarse circles (32 corners at least, 3 cm off the circle at most).
    void Ring(string material, double inner, double outer, double bottom, double height)
        => arena.Lathe(material, [(outer, bottom), (outer, bottom + height), (inner, bottom + height), (inner, bottom), (outer, bottom)], true, x, z,
                       chord: 1.0, least: 32);
    V3 At(double r, double a) => new(x + r * Math.Cos(Rad(a)), 0, z + r * Math.Sin(Rad(a)));
    arena.Lathe(Trim, [(1.3, top - 0.1), (1.3, top + 0.4), (0.75, top + 0.4), (0.75, top + 0.05), (0, top + 0.05)], true, x, z, chord: 0.2, least: 14);
    Ring(Trim, 5.0, 7.3, top - 0.1, 0.15);
    Ring(Trim, 5.0, 7.0, top + 0.05, 0.15);
    Ring(Trim, 5.0, 6.7, top + 0.2, 0.2);
    for (int k = 0; k < 10; k++)
        Column(At(6.0, 18 + 36 * k).X, At(6.0, 18 + 36 * k).Z, top + 0.4, top + 6.4, 0.32, Pillar);
    Ring(Trim, 5.4, 6.55, top + 6.4, 0.5);
    Ring(Cast, 5.5, 6.45, top + 6.9, 0.5);
    Ring(Trim, 5.3, 6.8, top + 7.4, 0.25);
    arena.Lathe(Cast, [(0, top + 6.9), (5.45, top + 6.9), (5.45, top + 7.65), (6.2, top + 7.65), (6.2, top + 8.1), (5.95, top + 8.1), (5.95, top + 8.55),
                       (5.7, top + 8.55), (5.7, deck)], true, x, z, chord: 1.0, least: 32);
    arena.Lathe(Trim, [(5.7, deck), (5.7, deck + 0.4), (5.3, deck + 0.4), (5.3, deck)], true, x, z, chord: 1.0, least: 32);
    arena.Lathe("Terrain", [(5.3, deck), (0, deck)], true, x, z, colour: Arena.Grass);
    for (int k = 0; k < 4; k++)
        Box("Glow", At(2.9, 45 + 90 * k), top + 6.82, top + 6.9, 0.8, 0.8, false, 45 + 90 * k);
    // The water falls from a bronze spout in the ceiling into the well.
    arena.Lathe(Metal, [(0.45, top + 6.5), (0.6, top + 6.62), (0.6, top + 6.9)], false, x, z, chord: 0.1, least: 12);
    arena.Lathe("Water", [(0.45, top + 0.05), (0.45, top + 6.5)], false, x, z, chord: 0.2, least: 10);
    Tree(x, z, deck, 5, 1200 + i);
    var hang = new PyRandom(1300 + i);
    for (int k = 0; k < 7; k++)
    {
        double a = hang.Uniform(0, 360), h = hang.Choice(new[] { top + 6.35, top + 7.6, top + 8.9 });
        double at = h < top + 7 ? 6.7 : h < top + 8 ? 6.9 : 5.85;
        KotH.Tools.Maps.Trees.Leaves(tubs, new PyRandom(seedTubs++), [(At(at, a) with { Y = h }, hang.Uniform(0.35, 0.55))]);
    }
}

arena.Take(tubs, new V3(0, 0, 0));

// ---- output ----
string glb = Path.Combine(root, "KotH.Game/Resources/Models/Domus.glb");
// The hull is collision only.
Piece[] drawn = [.. arena.Pieces.Values.Where(p => p.Name != Arena.Hull)];
// Faces flat against others (feet on floors, plates on walls) are never seen (Luca: fewer triangles).
int culled = Arena.CullContacts(drawn, name => name is not ("Glass" or "Water" or "Glow" or "Leaves" or "LeafCards"));
Console.WriteLine($"{culled} triangles against other faces left out");
Output.WriteGlb(glb, drawn.Select(p => p.ToPart()));
foreach (Piece p in drawn)
    Console.WriteLine($"  {p.Name,-10} {p.Idx.Count / 3,7} triangles");
// Stride gives the glb's materials the model asset's slots by position, not by name.
string[] slots = [.. File.ReadAllLines(Path.Combine(root, "KotH.Game/Assets/Models/Domus.sdm3d"))
    .Where(l => l.TrimStart().StartsWith("Name: ")).Select(l => l.Trim()[6..])];
if (!slots.SequenceEqual(drawn.Select(p => p.Name)))
    Console.WriteLine($"warning: Domus.sdm3d's slots ({string.Join(", ", slots)}) are not the glb's materials in order " +
                      $"({string.Join(", ", drawn.Select(p => p.Name))}): fix the slots, else materials land on the wrong parts");
Console.WriteLine($"Domus.glb: {drawn.Sum(p => p.Idx.Count / 3)} triangles, {Py.F(new FileInfo(glb).Length / 1e6, 1)} MB");

string data = Path.Combine(root, "KotH.Shared/Resources/Maps/DomusTerrain.bin");
MapCollision collision = MapCollision.FromTriangles(arena.SolidPos, arena.SolidIdx);
using (var file = File.Create(data))
    collision.Write(file);
Console.WriteLine($"DomusTerrain.bin: {collision.Chunks.Count} chunks, {collision.TriangleCount} triangles, " +
                  $"at most {collision.Chunks.Max(c => c.Triangles.Length / 3)} per chunk, {Py.F(new FileInfo(data).Length / 1e6, 2)} MB");
return 0;

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path);
