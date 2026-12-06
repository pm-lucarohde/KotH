#!/usr/bin/env -S dotnet run
// Painted, tileable textures of Mount Destiny in the figures' style (Luca: "a touch softer and
// more like a comic"): grass, dirt, sand, snow, rock, bark, leaves, clumps, twig, relief maps, and
// Domus's blocks and Volcano's basalt, to KotH.Game/Resources/Textures/Terrain. Seeded, Pillow's algorithms (Common/Pil.cs).
//   dotnet run Tools/maps/Textures.cs [-- --preview]
#:include ../Common/Libm.cs
#:include ../Common/Py.cs
#:include ../Common/Png.cs
#:include ../Common/Pil.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using KotH.Tools;
using Pts = System.Collections.Generic.List<(double X, double Y)>;

const int Size = 2048;               // ground: 4 m per repeat (TerrainTriplanar), 512 px/m
const int Small = Size / 2;          // leaves and bark: 2 m per repeat (PaintedTriplanar)
const double K = Size / 1024.0;
const double Edge = 1.0 * K;         // blur of an edge: soft, but the shape stays clear
const int Seed = 22;
const double LeafFill = 0.94;        // a leaf's length in its quarter of the atlas (Mountain: LeafPx)
const double LeafWidth = 0.43;       // its width over its length (Mountain: LeafHalfPx)

string root = Path.GetFullPath(Path.Combine(Here(), "../.."));
string outDir = Path.Combine(root, "KotH.Game/Resources/Textures/Terrain");

// Grass and sand also give their relief (Luca: "not quite so flat"), written as NAMENormal.png.
var painters = new (string Name, Func<PyRandom, (PilImage Image, double[] Relief)> Paint)[]
{
    ("Grass", Grass), ("Dirt", Flat(Dirt)), ("Sand", Sand), ("Snow", Flat(Snow)), ("Rock", Flat(Rock)),
    ("Leaves", Flat(Leaves)), ("Bark", Flat(Bark)), ("LeafClump", Flat(Clump)),
    // Domus's blocks (Domus.cs), last so the ones above keep their seeds.
    ("StoneBricks", Flat(StoneBricks)), ("NetherBricks", Flat(NetherBricks)), ("SmoothStone", Flat(SmoothStone)),
    ("Quartz", Flat(Quartz)), ("Planks", Flat(Planks)), ("Cobble", Flat(Cobble)), ("Sandstone", Flat(Sandstone)),
    // Volcano's rock (Luca: grey-black like a real volcano), after them for the same reason.
    ("Basalt", Flat(Basalt)),
    // The Ladder's painted marble (Luca: "fewer squares, drawn by hand like Atrium", now Domus), last again.
    ("Marble", Flat(Marble)), ("Paving", Flat(Paving)), ("TrimStone", Flat(TrimStone)),
    // Roman Domus (Luca: light stone and concrete columns), last again.
    ("Travertine", Flat(Travertine)), ("Concrete", Flat(Concrete)), ("Flagstone", Flat(Flagstone)), ("RoofTiles", Flat(RoofTiles)),
    ("WhiteMarble", Flat(WhiteMarble)),
    // Maya Pyramid (Yucatan limestone, Puuc carved frieze, red stucco, basalt, flagstones, jade), last again.
    ("MayaLimestone", Flat(MayaLimestone)), ("MayaCarved", Flat(MayaCarved)), ("MayaStucco", Flat(MayaStucco)),
    ("MayaBasalt", Flat(MayaBasalt)), ("MayaFlagstone", Flat(MayaFlagstone)), ("MayaJade", Flat(MayaJade)),
    // Hamburg Speicherstadt (North German clinker brick, verdigris copper, sandstone, cobble, oak), last again.
    ("SpeicherBrick", Flat(SpeicherBrick)), ("SpeicherCopper", Flat(SpeicherCopper)), ("SpeicherStone", Flat(SpeicherStone)),
    ("SpeicherCobble", Flat(SpeicherCobble)), ("SpeicherTimber", Flat(SpeicherTimber)),
};
Directory.CreateDirectory(outDir);
var painted = new List<PilImage>();
for (int n = 0; n < painters.Length; n++)
{
    var (img, relief) = painters[n].Paint(new PyRandom(Seed * 100 + n));
    img.ToPng().Write(Path.Combine(outDir, painters[n].Name + ".png"));
    Console.WriteLine($"{painters[n].Name}.png: {img.Width} x {img.Height}");
    painted.Add(img);
    if (relief != null)
    {
        NormalMap(relief).ToPng().Write(Path.Combine(outDir, painters[n].Name + "Normal.png"));
        Console.WriteLine($"{painters[n].Name}Normal.png: relief {relief.Min() * 1000:F1} to {relief.Max() * 1000:F1} mm");
    }
}

static Func<PyRandom, (PilImage, double[])> Flat(Func<PyRandom, PilImage> paint) => rng => (paint(rng), null);
if (args.Contains("--preview"))
{
    // Every texture tiled 2 x 2, to look for seams.
    int rows = (painted.Count + 3) / 4;
    var sheet = new PilImage("RGB", 512 * 4, 512 * rows, 0, 0, 0);
    for (int k = 0; k < painted.Count; k++)
    {
        PilImage t = painted[k].Resize(256, 256, PilImage.Filter.Lanczos);
        for (int i = 0; i < 2; i++)
            for (int j = 0; j < 2; j++)
                sheet.Paste(t, (k % 4) * 512 + i * 256, (k / 4) * 512 + j * 256);
    }
    sheet.ToPng().Write(Path.Combine(root, ".work/maps/textures.png"));
}

static int[] Mix(int[] a, int[] b, double t) => [.. Enumerable.Range(0, 3).Select(i => Py.Round(a[i] + (b[i] - a[i]) * t))];

static int[] Shade(int[] c, double k) => [.. c.Select(v => Math.Max(0, Math.Min(255, Py.Round(v * k))))];

static byte[] Ink(int[] c, int alpha = -1) => [(byte)c[0], (byte)c[1], (byte)c[2], (byte)(alpha >= 0 ? alpha : c.Length > 3 ? c[3] : 255)];

// Draws a shape at (x, y) and again across every edge it reaches over, so the texture
// tiles without seams.
static void Wrap(Action<double, double> draw, int size, double x, double y, double reach)
{
    foreach (int dx in new[] { -size, 0, size })
        foreach (int dy in new[] { -size, 0, size })
            if (-reach <= x + dx && x + dx <= size + reach && -reach <= y + dy && y + dy <= size + reach)
                draw(x + dx, y + dy);
}

// A blur that wraps round the edges like the tiling; layers blur premultiplied, else
// every edge gets a dark fringe.
static PilImage Blur(PilImage img, double radius)
{
    string mode = img.Mode;
    if (mode == "RGBA")
        img = img.Convert("RGBa");
    return img.GaussianBlurTiled(radius).Convert(mode);
}

static (PilImage, PilDraw) Layer(int size)
{
    var img = new PilImage("RGBA", size, size, 0, 0, 0, 0);
    return (img, new PilDraw(img));
}

// Soft tileable value noise from low to high (an L image).
static PilImage Clouds(PyRandom rng, int size, int cells, int low, int high)
{
    var small = new PilImage("L", cells, cells);
    small.PutData([.. Enumerable.Range(0, cells * cells).Select(_ => (int)(255 * rng.Random()))]);
    var big = new PilImage("L", cells * 3, cells * 3);
    for (int i = 0; i < 3; i++)
        for (int j = 0; j < 3; j++)
            big.Paste(small, i * cells, j * cells);
    big = big.Resize(size * 3, size * 3, PilImage.Filter.Bicubic).Crop(size, size, 2 * size, 2 * size);
    big = Blur(big, (double)size / cells / 2);
    return big.Point(v => (int)(low + (double)((high - low) * v) / 255));
}

// A ground of base colour, lighter or darker by the noise.
static PilImage Tinted(int[] @base, int[] light, int[] dark, PilImage noise)
{
    PilImage Plain(int[] c) => new("RGB", noise.Width, noise.Height, (byte)c[0], (byte)c[1], (byte)c[2]);
    PilImage img = Plain(@base), lit = Plain(light), deep = Plain(dark);
    img = PilImage.Composite(lit, img, noise.Point(v => Math.Max(0, v - 128) * 2));
    return PilImage.Composite(deep, img, noise.Point(v => Math.Max(0, 128 - v) * 2)).Convert("RGBA");
}

static Pts Blob(double cx, double cy, double r, PyRandom rng, int corners = 9, double rough = 0.25, double squash = 1.0, double turn = 0.0)
{
    var pts = new Pts();
    for (int k = 0; k < corners; k++)
    {
        double a = 2 * Math.PI * k / corners + rng.Uniform(-0.2, 0.2);
        double d = r * (1 + rng.Uniform(-rough, rough));
        double x = Libm.cos(a) * d, y = Libm.sin(a) * d * squash;
        pts.Add((cx + x * Libm.cos(turn) - y * Libm.sin(turn), cy + x * Libm.sin(turn) + y * Libm.cos(turn)));
    }
    return pts;
}

// Draws (points relative to x, y, fill) shapes in order, wrapped.
static void Polys(PilDraw d, int size, double x, double y, double reach, IReadOnlyList<(Pts Points, byte[] Fill)> shapes)
{
    Wrap((sx, sy) =>
    {
        foreach (var (pts, fill) in shapes)
            d.Polygon([.. pts.Select(p => (sx + p.X, sy + p.Y))], fill);
    }, size, x, y, reach);
}

// A tapered brush stroke along +x, turned; bend curves it sideways.
static Pts Stroke(double length, double width, double turn, double bend = 0.0)
{
    var pts = new Pts();
    for (int k = 0; k < 9; k++)
    {
        double t = k / 8.0;
        pts.Add((t * length, width * 0.5 * Py.Pow(Libm.sin(Math.PI * t), 0.6) + bend * length * Libm.sin(Math.PI * t)));
    }
    for (int k = 8; k > -1; k--)
    {
        double t = k / 8.0;
        pts.Add((t * length, -width * 0.5 * Py.Pow(Libm.sin(Math.PI * t), 0.6) + bend * length * Libm.sin(Math.PI * t)));
    }
    double c = Libm.cos(turn), s = Libm.sin(turn);
    return [.. pts.Select(p => (p.X * c - p.Y * s, p.X * s + p.Y * c))];
}

// Visible brush strokes in close tones, like the painted figures.
// With relief, every stroke is drawn again into its mask, in the ink it gives for the colour (Up, Down).
static void Brush(PilImage img, PyRandom rng, int count, int[][] colours, (double, double) length, (double, double) width,
    double turn, double jitter, double bend = 0.1, (PilDraw Draw, Func<int[], byte[]> Ink) relief = default)
{
    int size = img.Width;
    var (lay, d) = Layer(size);
    for (int i = 0; i < count; i++)
    {
        double x = rng.Uniform(0, size), y = rng.Uniform(0, size);
        double ln = rng.Uniform(length.Item1, length.Item2) * K;
        double w = rng.Uniform(width.Item1, width.Item2) * K;
        double tn = turn + rng.Uniform(-jitter, jitter);
        Pts pts = Stroke(ln, w, tn, rng.Uniform(-bend, bend));
        int[] colour = rng.Choice(colours);
        Polys(d, size, x - ln / 2, y, ln * 1.2, [(pts, Ink(colour))]);
        if (relief.Draw != null)
            Polys(relief.Draw, size, x - ln / 2, y, ln * 1.2, [(pts, relief.Ink(colour))]);
    }
    img.AlphaComposite(Blur(lay, Edge));
}

// Painted stones (x, y, radius, colour, squash, corners): dark rim, body, a hard-edged
// light plane top left; drawn in order.
static void Stones(PilImage img, PyRandom rng, List<(double X, double Y, double R, int[] Colour, double Squash, int Corners)> specs,
    double rimDark = 0.6, int lightAlpha = 200)
{
    int size = img.Width;
    var (lay, d) = Layer(size);
    foreach (var (cx, cy, r, colour, squash, corners) in specs)
    {
        double turn = squash < 0.75 ? rng.Uniform(-0.3, 0.3) : rng.Uniform(0, Math.PI);
        Pts outline = Blob(0, 0, r, rng, corners, 0.22, squash, turn);
        Pts inner = [.. outline.Select(p => (p.X * 0.88 - r * 0.03, p.Y * 0.88 - r * 0.03))];
        Pts plane = [.. outline.Select(p => (p.X * 0.55 - r * 0.18, p.Y * 0.5 - r * 0.2 * squash))];
        Polys(d, size, cx, cy, r * 1.5, [(outline, Ink(Shade(colour, rimDark), 255)), (inner, Ink(colour, 255)),
            (plane, Ink(Shade(colour, 1.18), lightAlpha))]);
    }
    img.AlphaComposite(Blur(lay, Edge));
}

static void Specks(PilImage img, PyRandom rng, int count, int[][] colours, (double, double) radius,
    (PilDraw Draw, Func<int[], byte[]> Ink) relief = default)
{
    int size = img.Width;
    var (lay, d) = Layer(size);
    for (int i = 0; i < count; i++)
    {
        double x = rng.Uniform(0, size), y = rng.Uniform(0, size);
        double r = rng.Uniform(radius.Item1, radius.Item2) * K;
        int[] colour = rng.Choice(colours);
        byte[] c = Ink(colour);
        Wrap((sx, sy) => d.Ellipse(sx - r, sy - r, sx + r, sy + r, c), size, x, y, r + 2);
        if (relief.Draw != null)
        {
            byte[] bump = relief.Ink(colour);
            Wrap((sx, sy) => relief.Draw.Ellipse(sx - r, sy - r, sx + r, sy + r, bump), size, x, y, r + 2);
        }
    }
    img.AlphaComposite(Blur(lay, Edge));
}

// A slim curved blade of grass from (root, 0) upwards, tapering to a tip.
static Pts Blade(double length, double width, double lean, double bend, double root)
{
    Pts left = [], right = [];
    for (int k = 0; k < 9; k++)
    {
        double t = k / 8.0;
        double x = root + lean * length * t + bend * length * t * t;
        double y = -length * t;
        double w = width * 0.5 * Py.Pow(1 - t, 0.8);
        left.Add((x - w, y));
        right.Add((x + w, y));
    }
    right.Reverse();
    return [.. left, .. right];
}

static (PilImage, double[]) Grass(PyRandom rng)
{
    PilImage noise = Clouds(rng, Size, 6, 70, 190);
    PilImage img = Tinted([96, 168, 62], [124, 194, 76], [66, 132, 48], noise);
    // Relief from the very shapes of the colour: the clouds as gentle swells, every clump a soft
    // mound (the lighter ones higher), every painted blade a slim ridge, the flowers small buttons.
    double[] relief = Swells(noise, 130, 60, 0.008);
    var (bumps, bd) = Layer(Size);
    // Soft clumps, darker and lighter, so the meadow reads from afar.
    var (lay, d) = Layer(Size);
    for (int i = 0; i < 70; i++)
    {
        double r = rng.Uniform(40, 90) * K;
        int[] c = rng.Choice(new[] { new[] { 70, 138, 48, 120 }, [128, 192, 78, 110] });
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        double squash = rng.Uniform(0.6, 1.0), turn = rng.Uniform(0, Math.PI);
        Pts blob = Blob(0, 0, r, rng, 12, 0.3, squash, turn);
        Polys(d, Size, x, y, r * 1.4, [(blob, Ink(c))]);
        Polys(bd, Size, x, y, r * 1.4, [(blob, Up((c[0] == 70 ? 0.6 : 1.0) * Vary(i, 1, 0.65, 1.0)))]);
    }
    img.AlphaComposite(Blur(lay, 8 * K));
    AddRelief(relief, bumps, 0.014, 10 * K);
    (bumps, bd) = Layer(Size);
    int tuft = 0;
    // Tufts like in a comic: a few slim, curved blades from one root, close to the
    // ground's tone (a shade darker, or lighter towards the tips).
    foreach (var (count, colours) in new[] { (130, new[] { new[] { 80, 148, 52 }, [86, 154, 54] }), (130, [[132, 198, 80], [146, 208, 92]]) })
    {
        (lay, d) = Layer(Size);
        for (int i = 0; i < count; i++)
        {
            byte[] c = Ink(rng.Choice(colours), 255);
            var shapes = new List<(Pts, byte[])>();
            int blades = rng.RandInt(3, 5);
            for (int b = 0; b < blades; b++)
            {
                double length = rng.Uniform(26, 46) * K;
                double lean = rng.Uniform(-0.55, 0.55) + (b - 2) * 0.18;
                double width = rng.Uniform(3.0, 4.5) * K;
                shapes.Add((Blade(length, width, lean, rng.Uniform(-0.25, 0.25), (b - 2) * 3 * K), c));
            }
            double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
            Polys(d, Size, x, y, 50 * K, shapes);
            byte[] ridge = Up(Vary(tuft++, 2, 0.5, 1.0));
            Polys(bd, Size, x, y, 50 * K, [.. shapes.Select(s => (s.Item1, ridge))]);
        }
        img.AlphaComposite(Blur(lay, Edge));
    }
    AddRelief(relief, bumps, 0.004, 1.2 * K);
    (bumps, bd) = Layer(Size);
    // A few small flowers, white and yellow like the spots on the caps.
    (lay, d) = Layer(Size);
    for (int i = 0; i < 10; i++)
    {
        int[] petal = rng.Choice(new[] { new[] { 250, 248, 240 }, [255, 226, 92] });
        double r = rng.Uniform(3, 5) * K;
        void Draw(double fx, double fy)
        {
            for (int k = 0; k < 5; k++)
            {
                double a = 2 * Math.PI * k / 5;
                double px = fx + Libm.cos(a) * r, py = fy + Libm.sin(a) * r;
                d.Ellipse(px - r * 0.75, py - r * 0.75, px + r * 0.75, py + r * 0.75, Ink(Shade(petal, 0.8), 255));
                d.Ellipse(px - r * 0.55, py - r * 0.6, px + r * 0.5, py + r * 0.5, Ink(petal, 255));
            }
            d.Ellipse(fx - r * 0.5, fy - r * 0.5, fx + r * 0.5, fy + r * 0.5, [236, 160, 40, 255]);
            bd.Ellipse(fx - r * 1.4, fy - r * 1.4, fx + r * 1.4, fy + r * 1.4, Up(Vary(i, 3, 0.6, 1.0)));
        }
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        Wrap(Draw, Size, x, y, 12 * K);
    }
    img.AlphaComposite(Blur(lay, Edge));
    AddRelief(relief, bumps, 0.003, 1.5 * K);
    // Not only what is painted: a few soft lumps of their own, then all of it bent a little off the paint.
    for (int k = 0; k < 40; k++)
    {
        double s = Vary(k, 23, 20, 40) * K, h = Vary(k, 24, 0.003, 0.007);
        Stamp(relief, Vary(k, 25, 0, Size), Vary(k, 26, 0, Size), 3 * s, (dx, dy) => h * Math.Exp(-(dx * dx + dy * dy) / (2 * s * s)));
    }
    return (RootSpots(img.Convert("RGB")), Warp(relief, 4 * K, 31));
}

// The ground darker under every blade of grass (Luca): GrassBlade sets each root in its cell of
// 10 x 9.5 cm by RootHash, the same every 4 m, so a soft spot lies under each one here.
static PilImage RootSpots(PilImage img)
{
    const int cellsX = 20, cellsZ = 21;           // per 2 m patch, as GrassPatch
    const double depth = 0.125, sigma = 0.015 * Size / 4;
    var dark = new double[Size * Size];          // log of the light, spots multiply
    for (int cz = 0; cz < 2 * cellsZ; cz++)
        for (int cx = 0; cx < 2 * cellsX; cx++)
        {
            var (hx, hy) = RootHash(cx, cz);
            double x = (cx + hx) * 2.0 / cellsX * Size / 4, y = (cz + hy) * 2.0 / cellsZ * Size / 4;
            Stamp(dark, x, y, 3 * sigma, (dx, dy) => Math.Log(1 - depth * Math.Exp(-(dx * dx + dy * dy) / (2 * sigma * sigma))));
        }
    for (int i = 0; i < dark.Length; i++)
        for (int b = 0; b < 3; b++)
            img.Data[4 * i + b] = (byte)Math.Round(img.Data[4 * i + b] * Math.Exp(dark[i]));
    return img;
}

// GrassBlade's place of a root in its cell (x, z over two patches): CellHash.Hash3((x, z, 0), 5).xy.
static (double X, double Y) RootHash(int x, int z)
{
    uint vx = unchecked((uint)x * 1664525u + 1013904223u + 5u * 2654435761u);
    uint vy = unchecked((uint)z * 1664525u + 1013904223u + 5u * 2246822519u);
    uint vz = unchecked(1013904223u + 5u * 3266489917u);
    unchecked
    {
        vx += vy * vz; vy += vz * vx; vz += vx * vy;
        vx ^= vx >> 16; vy ^= vy >> 16; vz ^= vz >> 16;
        vx += vy * vz; vy += vz * vx;
    }
    return ((vx >> 8) / 16777216.0, (vy >> 8) / 16777216.0);
}

static PilImage Dirt(PyRandom rng)
{
    PilImage img = Tinted([132, 88, 52], [152, 104, 60], [104, 68, 40], Clouds(rng, Size, 5, 60, 200));
    // Clods with a dark lower rim and a light top, crisp like painted earth.
    var (lay, d) = Layer(Size);
    for (int i = 0; i < 160; i++)
    {
        double r = rng.Uniform(12, 40) * K;
        int[] c = rng.Choice(new[] { new[] { 158, 110, 64 }, [112, 72, 42], [144, 96, 56], [126, 84, 48] });
        double squash = rng.Uniform(0.55, 0.9), turn = rng.Uniform(-0.4, 0.4);
        Pts pts = Blob(0, 0, r, rng, 10, 0.3, squash, turn);
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        Polys(d, Size, x, y, r * 1.4,
            [([.. pts.Select(p => (p.X + r * 0.06, p.Y + r * 0.1))], Ink(Shade(c, 0.7), 230)),
             (pts, Ink(c, 240)),
             ([.. pts.Select(p => (p.X * 0.6 - r * 0.15, p.Y * 0.45 - r * 0.25))], Ink(Shade(c, 1.15), 200))]);
    }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 90, [[164, 116, 70, 100], [100, 64, 36, 100]], (30, 70), (8, 16), 0.0, 0.5);
    (lay, d) = Layer(Size);
    for (int i = 0; i < 7; i++)
    {
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        double a = rng.Uniform(0, 2 * Math.PI);
        var pts = new Pts();
        for (int k = 0; k < 12; k++)
        {
            pts.Add((x, y));
            a += rng.Uniform(-0.5, 0.5);
            (x, y) = (x + Libm.cos(a) * 9 * K, y + Libm.sin(a) * 9 * K);
        }
        var (ox, oy) = pts[0];
        Wrap((sx, sy) =>
        {
            d.Line([.. pts.Select(p => (sx - ox + p.X, sy - oy + p.Y + 2 * K))], [70, 42, 24, 240], (int)(5 * K));
            d.Line([.. pts.Select(p => (sx - ox + p.X, sy - oy + p.Y))], [124, 82, 50, 255], (int)(3 * K));
        }, Size, ox, oy, 120 * K);
    }
    img.AlphaComposite(Blur(lay, Edge));
    var specs = new List<(double, double, double, int[], double, int)>();
    for (int i = 0; i < 40; i++)
    {
        int[] c = rng.Choice(new[] { new[] { 150, 132, 112 }, [170, 150, 124], [128, 100, 76] });
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size), r = rng.Uniform(9, 20) * K;
        specs.Add((x, y, r, c, rng.Uniform(0.6, 0.9), 8));
    }
    Stones(img, rng, specs, 0.55);
    return img.Convert("RGB");
}

static (PilImage, double[]) Sand(PyRandom rng)
{
    PilImage noise = Clouds(rng, Size, 6, 80, 180);
    PilImage img = Tinted([238, 214, 148], [248, 230, 172], [218, 190, 124], noise);
    // Relief from the very shapes of the colour: the clouds as low swells, every ripple a crest
    // that falls off steeply to its trough (the shaded arc below the lit one), the light strokes
    // a little raised and the dark ones sunk, every grain a tiny bump, the shells small domes.
    double[] relief = Swells(noise, 130, 50, 0.005);
    // Ripples as a lit crest over a shaded trough, then grains and a few shells.
    var (lay, d) = Layer(Size);
    for (int i = 0; i < 60; i++)
    {
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        double w = rng.Uniform(40, 110) * K;
        Wrap((sx, sy) =>
        {
            d.Arc(sx - w, sy - w * 0.25 + 3 * K, sx + w, sy + w * 0.25 + 3 * K, 200, 340, [212, 182, 118, 150], (int)(4 * K));
            d.Arc(sx - w, sy - w * 0.25, sx + w, sy + w * 0.25, 205, 335, [255, 244, 200, 170], (int)(3 * K));
        }, Size, x, y, 120 * K);
        int ripple = i;
        Stamp(relief, x, y, w + 20 * K, (dx, dy) => Ripple(dx, dy, w, ripple));
    }
    img.AlphaComposite(Blur(lay, Edge));
    var (bumps, bd) = Layer(Size);
    int stroke = 0, grain = 0;
    Brush(img, rng, 70, [[250, 236, 186, 80], [222, 194, 130, 80]], (50, 110), (10, 22), 0.0, 0.3,
        relief: (bd, c => c[0] == 250 ? Up(Vary(stroke++, 4, 0.4, 1.0)) : Down(Vary(stroke++, 4, 0.4, 1.0))));
    AddRelief(relief, bumps, 0.002, 3 * K);
    (bumps, bd) = Layer(Size);
    Specks(img, rng, 1250, [[196, 160, 98, 200], [255, 248, 220, 200], [224, 192, 128, 200], [176, 140, 90, 180]], (1.4, 2.8), (bd, _ => Up(Vary(grain++, 5, 0.3, 1.0))));
    AddRelief(relief, bumps, 0.0012, 0.8 * K);
    var specs = new List<(double, double, double, int[], double, int)>();
    for (int i = 0; i < 6; i++)
    {
        int[] c = rng.Choice(new[] { new[] { 246, 214, 206 }, [236, 236, 228] });
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        specs.Add((x, y, rng.Uniform(5, 8) * K, c, 0.7, 6));
    }
    Stones(img, rng, specs, 0.7);
    for (int k = 0; k < specs.Count; k++)
    {
        var (x, y, r, _, squash, _) = specs[k];
        double dome = 0.003 * Vary(k, 6, 0.7, 1.3);
        Stamp(relief, x, y, r, (dx, dy) => dome * Math.Max(0, 1 - (dx * dx + dy * dy / (squash * squash)) / (r * r)));
    }
    // Not only what is painted: some fainter ripples of their own, then all of it bent a little off the paint.
    for (int k = 0; k < 30; k++)
    {
        double w = Vary(k, 20, 40, 110) * K;
        int ripple = 1000 + k;
        Stamp(relief, Vary(k, 21, 0, Size), Vary(k, 22, 0, Size), w + 20 * K, (dx, dy) => 0.5 * Ripple(dx, dy, w, ripple));
    }
    return (img.Convert("RGB"), Warp(relief, 5 * K, 30));
}

static PilImage Snow(PyRandom rng)
{
    // Calm, but painted: big drifts as crisp planes in close tones (pale blue shadow
    // below, white crest above), long soft strokes, a few sparkles.
    PilImage img = Tinted([222, 232, 246], [238, 244, 252], [204, 218, 240], Clouds(rng, Size, 4, 90, 170));
    var (lay, d) = Layer(Size);
    for (int i = 0; i < 16; i++)
    {
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        double w = rng.Uniform(140, 260) * K, h = rng.Uniform(50, 100) * K;
        Pts under = Blob(0, h * 0.25, w, rng, 14, 0.12, h / w, rng.Uniform(-0.15, 0.15));
        Pts crest = [.. under.Select(p => (p.X * 0.9, p.Y * 0.75 - h * 0.25))];
        Polys(d, Size, x, y, w * 1.3, [(under, [206, 222, 244, 150]), (crest, [246, 249, 255, 190])]);
    }
    img.AlphaComposite(Blur(lay, 1.5 * K));
    Brush(img, rng, 45, [[216, 230, 248, 90], [255, 255, 255, 110]], (120, 260), (16, 34), 0.0, 0.2, 0.05);
    Specks(img, rng, 150, [[255, 255, 255, 255], [198, 216, 244, 200]], (1.4, 2.6));
    return img.Convert("RGB");
}

// The rock painted again, grey and dark with a cool touch: its lightness at 42 %.
static PilImage Basalt(PyRandom rng)
{
    PilImage img = Rock(rng);
    for (int p = 0; p < img.Data.Length; p += 4)
    {
        double l = 0.299 * img.Data[p] + 0.587 * img.Data[p + 1] + 0.114 * img.Data[p + 2];
        img.Data[p] = (byte)Math.Clamp(Py.Round(l * 0.42 - 2), 0, 255);
        img.Data[p + 1] = (byte)Math.Clamp(Py.Round(l * 0.42 - 1), 0, 255);
        img.Data[p + 2] = (byte)Math.Clamp(Py.Round(l * 0.42 + 3), 0, 255);
    }
    return img;
}

static PilImage Rock(PyRandom rng)
{
    // The columns already make the blocks: the rock shows big painted planes (about 2 m)
    // in close tones, layers, a few long cracks with a lit lip, strokes, chips and lichen spots.
    PilImage img = Tinted([160, 148, 134], [180, 168, 152], [134, 122, 110], Clouds(rng, Size, 3, 60, 200));
    int[] from = [158, 146, 132], to = [176, 164, 148];
    var specs = new List<(double, double, double, int[], double, int)>();
    for (int j = 0; j < 2; j++)
        for (int i = 0; i < 2; i++)
        {
            double x = (i + 0.5 + (j % 2 != 0 ? 0.5 : 0)) * Size / 2 + rng.Uniform(-80, 80) * K;
            double y = (j + 0.5) * Size / 2 + rng.Uniform(-80, 80) * K;
            int[] mixed = Mix(from, to, rng.Random());
            int[] c = Shade(mixed, rng.Uniform(0.92, 1.06));
            double r = rng.Uniform(300, 380) * K;
            specs.Add((x, y, r, c, rng.Uniform(0.7, 0.9), 7));
        }
    for (int i = 0; i < 5; i++)
    {
        int[] mixed = Mix(from, to, rng.Random());
        int[] c = Shade(mixed, rng.Uniform(0.92, 1.06));
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size), r = rng.Uniform(100, 180) * K;
        specs.Add((x, y, r, c, rng.Uniform(0.6, 0.85), 6));
    }
    Stones(img, rng, specs, 0.86, 120);
    var (lay, d) = Layer(Size);
    double layerY = 0.0;
    while (layerY < Size)
    {
        double h = rng.Uniform(120, 280) * K;
        byte[] tone = Ink(rng.Choice(new[] { new[] { 186, 174, 158, 60 }, [128, 116, 104, 60], [170, 158, 142, 50] }));
        int step = (int)(128 * K);
        var pts = new Pts();
        for (int x = 0; x < Size + step; x += step)
            pts.Add((x, layerY + rng.Uniform(-16, 16) * K));
        for (int x = Size; x > -step; x -= step)
            pts.Add((x, layerY + h + rng.Uniform(-16, 16) * K));
        d.Polygon(pts, tone);
        Pts top = pts.GetRange(0, Size / step + 1);
        d.Line([.. top.Select(p => (p.X, p.Y + 3 * K))], [112, 100, 90, 110], (int)(3 * K));
        d.Line(top, [214, 204, 188, 140], (int)(3 * K));
        layerY += h;
    }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 110, [[184, 172, 156, 100], [138, 126, 114, 100], [170, 158, 142, 100]], (60, 150), (14, 28), -1.45, 0.35);
    (lay, d) = Layer(Size);
    for (int i = 0; i < 5; i++)
    {
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        double a = rng.Uniform(-1.9, -1.2);
        var pts = new Pts();
        int corners = rng.RandInt(5, 10);
        for (int k = 0; k < corners; k++)
        {
            pts.Add((x, y));
            a += rng.Uniform(-0.6, 0.6);
            (x, y) = (x + Libm.cos(a) * 30 * K, y + Libm.sin(a) * 30 * K);
        }
        var (ox, oy) = pts[0];
        Wrap((sx, sy) =>
        {
            d.Line([.. pts.Select(p => (sx - ox + p.X + 4 * K, sy - oy + p.Y + 3 * K))], [214, 204, 188, 190], (int)(6 * K));
            d.Line([.. pts.Select(p => (sx - ox + p.X, sy - oy + p.Y))], [84, 74, 66, 240], (int)(7 * K));
        }, Size, ox, oy, 320 * K);
    }
    img.AlphaComposite(Blur(lay, Edge));
    specs = [];
    for (int i = 0; i < 12; i++)
    {
        int[] c = rng.Choice(new[] { new[] { 132, 122, 110 }, [196, 186, 170], [170, 160, 146] });
        double x = rng.Uniform(0, Size), y = rng.Uniform(0, Size);
        specs.Add((x, y, rng.Uniform(8, 20) * K, c, 0.75, 7));
    }
    Stones(img, rng, specs, 0.62);
    // The lichen is laid on by TerrainTriplanar, so it never stretches.
    return img.Convert("RGB");
}

// Four single leaves in a 2 x 2 atlas, one per quarter, lying along x, for the crowns'
// single leaves (Mountain.cs): a quad takes one leaf, the material cuts out its outline.
static PilImage Leaves(PyRandom rng)
{
    int size = Small, quarter = size / 2;
    // The ground between is clear, its colour the dark rim's, so filtering leaves no bright fringe.
    var img = new PilImage("RGBA", size, size, 40, 96, 36, 0);
    var (lay, d) = Layer(size);
    double length = quarter * LeafFill, width = length * LeafWidth;
    var half = new Pts();
    for (int k = 0; k < 49; k++)
    {
        double t = k / 48.0;
        half.Add((t * length, width * 0.5 * Py.Pow(Libm.sin(Math.PI * t), 0.8)));
    }
    Pts outline = [.. half, .. Enumerable.Reverse(half).Select(p => (p.X, -p.Y))];
    // Like the leaves round the mushroom's collar: dark rim, body with a lit half, a dark
    // middle vein and side veins.
    for (int n = 0; n < 4; n++)
    {
        double ox = (n % 2) * quarter + (quarter - length) / 2;
        double oy = (n / 2) * quarter + quarter / 2.0;
        int[] body = Mix([58, 128, 46], [110, 178, 66], n / 3.0 * 0.8 + rng.Random() * 0.2);
        int[] vein = Shade(body, 0.62);
        (double, double) At(double px, double py) => (ox + px, oy + py);
        d.Polygon([.. outline.Select(p => At(p.X, p.Y))], Ink(Shade(body, 0.55), 255));
        d.Polygon([.. outline.Select(p => At(p.X * 0.94 + length * 0.03, p.Y * 0.82))], Ink(body, 255));
        d.Polygon([.. half.Select(p => At(p.X * 0.94 + length * 0.03, p.Y * 0.82)), At(length * 0.97, 0)], Ink(Shade(body, 1.18), 255));
        d.Line([At(length * 0.06, 0), At(length * 0.9, 0)], Ink(vein, 255), Math.Max(1, (int)(6 * K)));
        for (int k = 1; k < 4; k++)
        {
            double s = length * (0.12 + 0.2 * k);
            foreach (int side in new[] { 1, -1 })
                d.Line([At(s, 0), At(s + length * 0.1, side * width * 0.24)], Ink(vein, 220), Math.Max(1, (int)(4 * K)));
        }
    }
    img.AlphaComposite(Blur(lay, Edge * 3));
    return img;
}

// A twig with leaves for the cards that stand out of the crowns' clumps (Clump; Luca, after
// the "bushy leaves" resource packs): base at the bottom middle, tip at the top, leaves alternating
// and smaller to the tip; painted like Leaves().
static PilImage Sprig(PyRandom rng)
{
    int size = Small;
    var img = new PilImage("RGBA", size, size, 40, 96, 36, 0);
    var (lay, d) = Layer(size);
    Pts twig = [.. Enumerable.Range(0, 25).Select(k => k / 24.0).Select(t => (size * (0.5 + 0.06 * Libm.sin(3.0 * t)), size * (0.96 - 0.78 * t)))];
    for (int k = 0; k < 24; k++)
    {
        int w = Math.Max(2, (int)((16 - 10 * k / 24.0) * K));
        d.Line([twig[k], twig[k + 1]], [92, 64, 36, 255], w);
    }
    void Leaf(double x, double y, double angle, double length, int[] body)
    {
        double width = length * LeafWidth;
        Pts half = [.. Enumerable.Range(0, 33).Select(k => k / 32.0).Select(t => (t * length, width * 0.5 * Py.Pow(Libm.sin(Math.PI * t), 0.8)))];
        Pts outline = [.. half, .. Enumerable.Reverse(half).Select(p => (p.X, -p.Y))];
        double ca = Libm.cos(angle), sa = Libm.sin(angle);
        (double, double) At(double px, double py) => (x + px * ca - py * sa, y + px * sa + py * ca);
        d.Polygon([.. outline.Select(p => At(p.X, p.Y))], Ink(Shade(body, 0.55), 255));
        d.Polygon([.. outline.Select(p => At(p.X * 0.94 + length * 0.03, p.Y * 0.82))], Ink(body, 255));
        d.Polygon([.. half.Select(p => At(p.X * 0.94 + length * 0.03, p.Y * 0.82)), At(length * 0.97, 0)], Ink(Shade(body, 1.18), 255));
        d.Line([At(length * 0.06, 0), At(length * 0.9, 0)], Ink(Shade(body, 0.62), 255), Math.Max(1, (int)(5 * K)));
    }
    const int count = 9;
    for (int k = 0; k < count; k++)
    {
        double t = 0.18 + 0.78 * k / (count - 1);
        var (x, y) = twig[(int)(t * 24)];
        int side = k % 2 != 0 ? 1 : -1;
        // Up the twig and out to its side; smaller towards the tip.
        double angle = -Math.PI / 2 + side * rng.Uniform(0.55, 0.95);
        double length = size * (0.3 - 0.12 * t) * rng.Uniform(0.9, 1.1);
        int[] body = Mix([58, 128, 46], [110, 178, 66], rng.Random());
        Leaf(x, y, angle, length, body);
    }
    var (tx, ty) = twig[^1];
    double tipAngle = -Math.PI / 2 + rng.Uniform(-0.2, 0.2);
    Leaf(tx, ty + size * 0.02, tipAngle, size * 0.14, Mix([58, 128, 46], [110, 178, 66], rng.Random()));
    img.AlphaComposite(Blur(lay, Edge * 3));
    return img;
}

// Three clumps of leaves and a twig in a 2 x 2 atlas for the cards in the crowns' clumps
// (Mountain.cs): leaves all over the clump, pointing out from its middle, painted like
// the leaves of Leaves().
static PilImage Clump(PyRandom rng)
{
    int size = Small, quarter = size / 2;
    var img = new PilImage("RGBA", size, size, 40, 96, 36, 0);
    var (lay, d) = Layer(size);
    void Leaf(double x, double y, double angle, double length, int[] body)
    {
        double width = length * LeafWidth;
        Pts half = [.. Enumerable.Range(0, 33).Select(k => k / 32.0).Select(t => (t * length, width * 0.5 * Py.Pow(Libm.sin(Math.PI * t), 0.8)))];
        Pts outline = [.. half, .. Enumerable.Reverse(half).Select(p => (p.X, -p.Y))];
        double ca = Libm.cos(angle), sa = Libm.sin(angle);
        (double, double) At(double px, double py) => (x + px * ca - py * sa, y + px * sa + py * ca);
        d.Polygon([.. outline.Select(p => At(p.X, p.Y))], Ink(Shade(body, 0.55), 255));
        d.Polygon([.. outline.Select(p => At(p.X * 0.94 + length * 0.03, p.Y * 0.82))], Ink(body, 255));
        d.Polygon([.. half.Select(p => At(p.X * 0.94 + length * 0.03, p.Y * 0.82)), At(length * 0.97, 0)], Ink(Shade(body, 1.18), 255));
        d.Line([At(length * 0.06, 0), At(length * 0.9, 0)], Ink(Shade(body, 0.62), 255), Math.Max(1, (int)(5 * K)));
    }
    for (int n = 0; n < 3; n++)
    {
        double cx = (n % 2) * quarter + quarter / 2.0, cy = (n / 2) * quarter + quarter / 2.0;
        // Leaves all over the clump, each about its place, pointing out from the middle; the outer ones first.
        var leaves = new List<(double R, double A)>();
        for (int k = 0; k < 18; k++)
            leaves.Add((quarter * 0.24 * Math.Sqrt(rng.Random()), rng.Uniform(0, 2 * Math.PI)));
        foreach (var (r, a) in leaves.OrderByDescending(l => l.R))
        {
            double angle = a + rng.Uniform(-0.6, 0.6);
            double length = quarter * rng.Uniform(0.27, 0.34);
            // Kept inside the quarter: the tip at most 0.47 of it from the middle.
            double x = cx + r * Libm.cos(a) - 0.4 * length * Libm.cos(angle), y = cy + r * Libm.sin(a) - 0.4 * length * Libm.sin(angle);
            double over = Math.Sqrt(Math.Pow(x + length * Libm.cos(angle) - cx, 2) + Math.Pow(y + length * Libm.sin(angle) - cy, 2)) - quarter * 0.47;
            if (over > 0)
                length -= over;
            Leaf(x, y, angle, length, Mix([58, 128, 46], [110, 178, 66], rng.Random() * (1 - r / (quarter * 0.24)) * 0.6 + rng.Random() * 0.4));
        }
    }
    img.AlphaComposite(Blur(lay, Edge * 1.5));
    // The last quarter: the twig, painted at full size.
    img.Paste(Sprig(rng).Resize(quarter, quarter, PilImage.Filter.Lanczos), quarter, quarter);
    return img;
}

static PilImage Bark(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([122, 82, 48], [144, 98, 58], [96, 62, 38], Clouds(rng, size, 4, 70, 190));
    // Long vertical strokes and dark grooves with a lit lip, like the painted wood.
    var (lay, d) = Layer(size);
    for (int i = 0; i < 210; i++)
    {
        double x = rng.Uniform(0, size), y = rng.Uniform(0, size);
        double h = rng.Uniform(40, 140) * K, w = rng.Uniform(2, 6) * K;
        int[] c = rng.Choice(new[] { new[] { 160, 112, 68, 170 }, [100, 64, 38, 180], [176, 128, 80, 140] });
        double turn = Math.PI / 2 + rng.Uniform(-0.05, 0.05);
        Polys(d, size, x, y, h * 1.2, [(Stroke(h * 2, w * 2, turn, rng.Uniform(-0.03, 0.03)), Ink(c))]);
    }
    img.AlphaComposite(Blur(lay, Edge));
    (lay, d) = Layer(size);
    for (int i = 0; i < 30; i++)
    {
        double x = rng.Uniform(0, size), y = rng.Uniform(0, size);
        double h = rng.Uniform(60, 180) * K, w = rng.Uniform(2.5, 4.5) * K;
        double turn = Math.PI / 2 + rng.Uniform(-0.04, 0.04);
        Pts groove = Stroke(h, w, turn, rng.Uniform(-0.03, 0.03));
        Polys(d, size, x, y, h * 1.2, [([.. groove.Select(p => (p.X + w * 0.8, p.Y))], [170, 122, 76, 200]), (groove, [62, 38, 22, 240])]);
    }
    img.AlphaComposite(Blur(lay, Edge));
    (lay, d) = Layer(size);
    for (int i = 0; i < 2; i++)
    {
        double x = rng.Uniform(0, size), y = rng.Uniform(0, size);
        Wrap((sx, sy) =>
        {
            d.Ellipse(sx - 13 * K, sy - 19 * K, sx + 13 * K, sy + 19 * K, [62, 38, 22, 255]);
            d.Ellipse(sx - 8 * K, sy - 13 * K, sx + 8 * K, sy + 13 * K, [142, 98, 58, 255]);
            d.Ellipse(sx - 4 * K, sy - 7 * K, sx + 4 * K, sy + 7 * K, [96, 62, 36, 255]);
        }, size, x, y, 30 * K);
    }
    img.AlphaComposite(Blur(lay, Edge));
    return img.Convert("RGB");
}

// Domus's blocks for PaintedTriplanar: 2 m per repeat, so a texture holds 2 x 2 blocks and its
// joints fall on the block grid. Bricks as Minecraft lays them (rows, staggered), painted in the
// figures' style; per brick a lit top-left edge, a dark lower one, strokes and the odd crack.
static PilImage Masonry(PyRandom rng, int[] mortar, int[][] tones, int rows, int perRow, double stagger, double joint, double bevel)
{
    int size = Small;
    PilImage img = Tinted(mortar, Shade(mortar, 1.08), Shade(mortar, 0.9), Clouds(rng, size, 4, 80, 180));
    var (lay, d) = Layer(size);
    double h = (double)size / rows, w = (double)size / perRow;
    for (int row = 0; row < rows; row++)
        for (int k = 0; k <= perRow; k++)
        {
            double x0 = (k + (row % 2 == 1 ? stagger : 0)) * w, y0 = row * h;
            int[] c = Shade(rng.Choice(tones), rng.Uniform(0.94, 1.06));
            double j = joint / 2;
            Wrap((sx, sy) =>
            {
                d.Rectangle(sx + j, sy + j, sx + w - j, sy + h - j, Ink(Shade(c, 0.78)));
                d.Rectangle(sx + j, sy + j, sx + w - j - bevel, sy + h - j - bevel, Ink(Shade(c, 1.12)));
                d.Rectangle(sx + j + bevel, sy + j + bevel, sx + w - j - bevel, sy + h - j - bevel, Ink(c));
            }, size, x0, y0, w);
        }
    img.AlphaComposite(Blur(lay, Edge));
    return img;
}

static PilImage StoneBricks(PyRandom rng)
{
    PilImage img = Masonry(rng, [96, 96, 94], [[150, 150, 144], [140, 141, 136], [158, 157, 150]], 4, 2, 0.5, 14, 9);
    Brush(img, rng, 160, [[166, 165, 158, 90], [128, 128, 122, 90]], (40, 110), (10, 20), 0.0, 0.25);
    Cracks(img, rng, 4, [84, 84, 82, 230], [182, 180, 172, 170]);
    return img.Convert("RGB");
}

static PilImage NetherBricks(PyRandom rng)
{
    PilImage img = Masonry(rng, [40, 20, 24], [[88, 40, 44], [78, 34, 40], [98, 46, 50]], 8, 4, 0.5, 10, 6);
    Brush(img, rng, 120, [[110, 54, 58, 80], [62, 28, 32, 80]], (24, 60), (6, 12), 0.0, 0.25);
    return img.Convert("RGB");
}

// Smooth stone and quartz: one plain slab per block with a soft bevelled rim.
static PilImage SmoothStone(PyRandom rng)
{
    PilImage img = Masonry(rng, [138, 138, 134], [[176, 176, 172], [170, 171, 167]], 2, 2, 0.0, 8, 12);
    Brush(img, rng, 90, [[186, 186, 180, 60], [160, 160, 156, 60]], (60, 140), (14, 26), 0.0, 1.5);
    return img.Convert("RGB");
}

static PilImage Quartz(PyRandom rng)
{
    PilImage img = Masonry(rng, [198, 190, 178], [[236, 230, 220], [230, 224, 213]], 2, 2, 0.0, 6, 12);
    Brush(img, rng, 70, [[244, 240, 232, 60], [214, 206, 194, 60]], (60, 140), (14, 26), 1.57, 0.2);
    return img.Convert("RGB");
}

// Cut sandstone: warm slabs, two to a block, with fine level strata.
static PilImage Sandstone(PyRandom rng)
{
    PilImage img = Masonry(rng, [168, 140, 92], [[222, 196, 142], [216, 189, 134], [228, 204, 152]], 2, 2, 0.0, 6, 12);
    Brush(img, rng, 120, [[236, 214, 166, 70], [196, 168, 116, 60]], (120, 260), (4, 9), 0.0, 0.02);
    return img.Convert("RGB");
}

// Spruce boards a quarter block wide, their joints staggered from row to row, with grain.
static PilImage Planks(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([70, 48, 30], [80, 56, 34], [60, 40, 26], Clouds(rng, size, 4, 80, 180));
    var (lay, d) = Layer(size);
    double h = size / 8.0, w = size / 2.0;
    double[] shift = [0, 0.5, 0.25, 0.75];
    for (int row = 0; row < 8; row++)
        for (int k = 0; k <= 2; k++)
        {
            double x0 = (k + shift[row % 4]) * w, y0 = row * h;
            int[] c = Shade(rng.Choice(new[] { new[] { 118, 84, 52 }, [110, 78, 48], [126, 90, 56] }), rng.Uniform(0.93, 1.07));
            Wrap((sx, sy) =>
            {
                d.Rectangle(sx + 3, sy + 3, sx + w - 3, sy + h - 3, Ink(Shade(c, 0.8)));
                d.Rectangle(sx + 3, sy + 3, sx + w - 8, sy + h - 8, Ink(c));
                d.Rectangle(sx + 3, sy + 3, sx + w - 8, sy + 9, Ink(Shade(c, 1.12)));
            }, size, x0, y0, w);
        }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 260, [[138, 100, 62, 110], [92, 64, 38, 120]], (80, 200), (3, 6), 0.0, 0.03, 0.02);
    return img.Convert("RGB");
}

// Cobblestone: rounded stones packed on a jittered grid over dark mortar.
static PilImage Cobble(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([70, 70, 68], [80, 80, 78], [60, 60, 58], Clouds(rng, size, 4, 80, 180));
    var specs = new List<(double, double, double, int[], double, int)>();
    const int Grid = 7;
    double cell = (double)size / Grid;
    for (int j = 0; j < Grid; j++)
        for (int i = 0; i < Grid; i++)
        {
            int[] c = Shade(rng.Choice(new[] { new[] { 132, 132, 128 }, [118, 118, 114], [146, 145, 140], [108, 110, 106] }), rng.Uniform(0.92, 1.06));
            double x = (i + 0.5 + (j % 2 == 1 ? 0.5 : 0)) * cell + rng.Uniform(-0.12, 0.12) * cell;
            double y = (j + 0.5) * cell + rng.Uniform(-0.12, 0.12) * cell;
            specs.Add((x, y, cell * rng.Uniform(0.5, 0.58), c, rng.Uniform(0.72, 0.95), rng.RandInt(6, 9)));
        }
    Stones(img, rng, specs, 0.7, 150);
    Brush(img, rng, 90, [[152, 150, 144, 70], [96, 96, 92, 70]], (30, 70), (8, 14), 0.0, 1.5);
    return img.Convert("RGB");
}

// Cut stone in courses of mixed heights, each stone its own length, worn round at the corners:
// painted like Masonry (dark rim, lit top-left edge) but off any block grid. 2 m per repeat.
static PilImage Ashlar(PyRandom rng, int[] mortar, int[][] tones, double[] heights, (double, double) length, double joint, double bevel)
{
    int size = Small;
    PilImage img = Tinted(mortar, Shade(mortar, 1.08), Shade(mortar, 0.9), Clouds(rng, size, 4, 80, 180));
    var (lay, d) = Layer(size);
    var rows = new List<double>();
    while (rows.Sum() < size - heights.Min() * size)
        rows.Add(rng.Choice(heights) * size);
    double scaleY = size / rows.Sum(), y0 = 0;
    foreach (double rh in rows.Select(h => h * scaleY))
    {
        var widths = new List<double>();
        while (widths.Sum() < size)
            widths.Add(rng.Uniform(length.Item1, length.Item2) * size);
        double scaleX = size / widths.Sum(), x0 = rng.Uniform(0, size);
        foreach (double w in widths.Select(v => v * scaleX))
        {
            int[] c = Shade(rng.Choice(tones), rng.Uniform(0.95, 1.05));
            double j = joint / 2, r = Math.Min(w, rh) * rng.Uniform(0.08, 0.16);
            Pts Box(double inLeft, double inTop, double inRight, double inBottom) => Rounded(j + inLeft, j + inTop, w - j - inRight, rh - j - inBottom, r, rng);
            var shapes = new List<(Pts, byte[])> { (Box(0, 0, 0, 0), Ink(Shade(c, 0.8))), (Box(0, 0, bevel, bevel), Ink(Shade(c, 1.1))),
                                                   (Box(bevel, bevel, bevel, bevel), Ink(c)) };
            Polys(d, size, x0, y0, Math.Max(w, rh), shapes);
            x0 += w;
        }
        y0 += rh;
    }
    img.AlphaComposite(Blur(lay, Edge));
    return img;
}

// A rectangle from (x0, y0) to (x1, y1) with its corners cut round by about r, each a little off.
static Pts Rounded(double x0, double y0, double x1, double y1, double r, PyRandom rng)
{
    var pts = new Pts();
    foreach (var (sx, sy, a) in new[] { (-1, 1, -90.0), (-1, -1, 0.0), (1, -1, 90.0), (1, 1, 180.0) })
    {
        double k = r * rng.Uniform(0.7, 1.3);
        double cx = (sx < 0 ? x1 : x0) + sx * k, cy = (sy > 0 ? y0 : y1) + sy * k;
        for (int i = 0; i <= 3; i++)
        {
            double t = (a + 30 * i) * Math.PI / 180;
            pts.Add((cx + k * Libm.cos(t), cy + k * Libm.sin(t)));
        }
    }
    return pts;
}

// Veins: long, thin, bent strokes in a soft grey, as in marble.
static void Veins(PilImage img, PyRandom rng, int count, int[] colour)
    => Brush(img, rng, count, [colour, Shade(colour, 1.1)], (120, 300), (2, 4), rng.Uniform(0, Math.PI), Math.PI, 0.25);

static PilImage Marble(PyRandom rng)
{
    PilImage img = Ashlar(rng, [184, 176, 164], [[236, 231, 220], [228, 222, 210], [240, 236, 226], [222, 215, 203]],
                          [0.2, 0.28, 0.4], (0.3, 0.8), 7, 10);
    Brush(img, rng, 90, [[246, 243, 236, 70], [212, 204, 192, 60]], (40, 110), (10, 20), 0.0, 0.3);
    Veins(img, rng, 10, [168, 160, 150, 130]);
    Cracks(img, rng, 3, [150, 142, 132, 200], [248, 244, 236, 160]);
    return img.Convert("RGB");
}

static PilImage TrimStone(PyRandom rng)
{
    PilImage img = Ashlar(rng, [118, 112, 104], [[178, 172, 162], [168, 162, 152], [186, 180, 170]], [0.24, 0.32], (0.3, 0.7), 8, 10);
    Brush(img, rng, 120, [[192, 186, 176, 70], [146, 140, 132, 70]], (40, 110), (10, 20), 0.0, 0.3);
    Cracks(img, rng, 4, [104, 98, 92, 210], [204, 198, 188, 150]);
    return img.Convert("RGB");
}

// Flagstones: a jittered grid over the tile, cells now and then joined to long slabs, each stone
// an uneven four-sided slab with worn corners; pale marble over a warm grey joint.
static PilImage Paving(PyRandom rng)
{
    int size = Small, n = 5;
    PilImage img = Tinted([150, 142, 130], [162, 154, 142], [136, 128, 118], Clouds(rng, size, 4, 80, 180));
    var (lay, d) = Layer(size);
    double cell = (double)size / n;
    var jit = new (double X, double Y)[n, n];
    for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
            jit[i, j] = (rng.Uniform(-0.18, 0.18) * cell, rng.Uniform(-0.18, 0.18) * cell);
    (double, double) Corner(int i, int j) => (i * cell + jit[(i % n + n) % n, (j % n + n) % n].X, j * cell + jit[(i % n + n) % n, (j % n + n) % n].Y);
    int[][] tones = [[226, 219, 206], [218, 210, 196], [232, 226, 214], [210, 202, 189]];
    for (int j = 0; j < n; j++)
        for (int i = 0; i < n; )
        {
            int span = i < n - 1 && rng.Random() < 0.3 ? 2 : 1;
            var (ax, ay) = Corner(i, j); var (bx, by) = Corner(i + span, j); var (cx, cy) = Corner(i + span, j + 1); var (ex, ey) = Corner(i, j + 1);
            double mx = (ax + bx + cx + ex) / 4, my = (ay + by + cy + ey) / 4;
            Pts Quad(double k, double dx, double dy) => [.. new[] { (ax, ay), (bx, by), (cx, cy), (ex, ey) }
                .Select(p => (mx + (p.Item1 - mx) * k + dx - mx, my + (p.Item2 - my) * k + dy - my))];
            int[] c = Shade(rng.Choice(tones), rng.Uniform(0.95, 1.05));
            Polys(d, size, mx, my, cell * 2.5, [(Quad(0.94, 0, 0), Ink(Shade(c, 0.8))), (Quad(0.9, -3 * K, -3 * K), Ink(Shade(c, 1.08))),
                                                (Quad(0.88, 0, 0), Ink(c))]);
            i += span;
        }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 100, [[240, 236, 226, 70], [196, 188, 176, 60]], (40, 110), (10, 20), 0.0, 0.3);
    Veins(img, rng, 5, [168, 160, 148, 120]);
    Cracks(img, rng, 4, [140, 132, 122, 200], [244, 238, 228, 150]);
    return img.Convert("RGB");
}

// Travertine: warm cream ashlar in long Roman courses, its typical pores as short level dashes.
static PilImage Travertine(PyRandom rng)
{
    PilImage img = Ashlar(rng, [178, 164, 140], [[228, 216, 192], [220, 207, 182], [234, 223, 201], [214, 200, 175]],
                          [0.27, 0.31], (0.45, 0.75), 6, 9);
    Brush(img, rng, 110, [[238, 228, 206, 70], [204, 190, 164, 60]], (40, 110), (10, 20), 0.0, 0.3);
    Brush(img, rng, 420, [[178, 160, 130, 150], [192, 176, 148, 130]], (6, 22), (2, 4), 0.0, 0.08, 0.05);
    Cracks(img, rng, 2, [170, 154, 128, 190], [242, 234, 216, 150]);
    return img.Convert("RGB");
}

// Roman concrete: a calm light surface, faint level lines where each pour ended, fine aggregate.
static PilImage Concrete(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([206, 199, 186], [216, 210, 198], [190, 183, 170], Clouds(rng, size, 6, 70, 190));
    var (lay, d) = Layer(size);
    for (int k = 0; k < 4; k++)
    {
        double y = (k + 0.5) * size / 4 + rng.Uniform(-6, 6) * K;
        d.Rectangle(0, y, size, y + 2 * K, Ink([176, 168, 154, 120]));
        d.Rectangle(0, y + 2 * K, size, y + 4 * K, Ink([222, 216, 204, 90]));
    }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 140, [[220, 214, 202, 60], [184, 176, 162, 60]], (60, 160), (12, 24), 0.0, 0.25);
    Specks(img, rng, 500, [[170, 162, 148, 140], [226, 220, 208, 120], [152, 144, 132, 110]], (0.8, 2.0));
    return img.Convert("RGB");
}

// Floor slabs of travertine, about 0.7 m, now and then a long one; the pores run along them.
static PilImage Flagstone(PyRandom rng)
{
    int size = Small, n = 3;
    PilImage img = Tinted([160, 148, 128], [170, 158, 138], [148, 136, 118], Clouds(rng, size, 4, 80, 180));
    var (lay, d) = Layer(size);
    double cell = (double)size / n;
    int[][] tones = [[224, 211, 186], [216, 202, 176], [230, 218, 195], [208, 194, 168]];
    for (int j = 0; j < n; j++)
    {
        double shift = j % 2 == 1 ? 0.5 : 0;
        for (int i = 0; i < n; )
        {
            int span = i < n - 1 && rng.Random() < 0.25 ? 2 : 1;
            double x0 = (i + shift) * cell, y0 = j * cell, w = span * cell, j2 = 3 * K;
            int[] c = Shade(rng.Choice(tones), rng.Uniform(0.95, 1.05));
            double r = 10 * K;
            Polys(d, size, x0, y0, w + cell, [(Rounded(j2, j2, w - j2, cell - j2, r, rng), Ink(Shade(c, 0.82))),
                                               (Rounded(j2, j2, w - j2 - 4 * K, cell - j2 - 4 * K, r, rng), Ink(Shade(c, 1.07))),
                                               (Rounded(j2 + 3 * K, j2 + 3 * K, w - j2 - 4 * K, cell - j2 - 4 * K, r, rng), Ink(c))]);
            i += span;
        }
    }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 100, [[236, 226, 204, 70], [196, 182, 156, 60]], (40, 110), (10, 20), 0.0, 0.3);
    Brush(img, rng, 300, [[176, 158, 128, 140], [190, 174, 146, 120]], (6, 20), (2, 4), 0.0, 0.08, 0.05);
    Cracks(img, rng, 3, [160, 146, 122, 190], [240, 232, 214, 140]);
    return img.Convert("RGB");
}

// Terracotta: fired clay, mottled from tile to tile and sun-bleached in places (the tiles' shape is geometry).
static PilImage RoofTiles(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([172, 86, 52], [190, 104, 66], [150, 72, 44], Clouds(rng, size, 5, 60, 200));
    Specks(img, rng, 160, [[190, 102, 64, 70], [152, 72, 44, 70], [204, 136, 100, 50]], (8, 22));
    Specks(img, rng, 300, [[120, 56, 34, 120], [210, 150, 112, 100]], (0.8, 2.2));
    return img.Convert("RGB");
}

// Polished white marble without joints, for column shafts: soft clouds and long grey veins.
static PilImage WhiteMarble(PyRandom rng)
{
    PilImage img = Tinted([236, 232, 224], [244, 241, 235], [222, 217, 207], Clouds(rng, Small, 4, 70, 190));
    Brush(img, rng, 80, [[246, 243, 237, 60], [214, 208, 198, 50]], (60, 160), (14, 28), 0.0, 1.5);
    Veins(img, rng, 14, [176, 170, 162, 120]);
    return img.Convert("RGB");
}

// Yucatan Maya limestone ashlar: warm sun-bleached blocks with weathered mortar, pores and faint jungle moss.
static PilImage MayaLimestone(PyRandom rng)
{
    int[][] tones = [[214, 198, 168], [202, 186, 156], [222, 208, 180], [190, 174, 146], [198, 188, 162]];
    PilImage img = Ashlar(rng, [118, 108, 90], tones, [0.15, 0.19, 0.23], (0.24, 0.50), 6, 8);
    Brush(img, rng, 130, [[232, 218, 190, 65], [176, 160, 132, 65]], (40, 110), (10, 22), 0.0, 0.3);
    Brush(img, rng, 340, [[156, 140, 114, 130], [174, 158, 130, 110]], (6, 20), (2, 4), 0.0, 0.08, 0.05);
    Brush(img, rng, 75, [[118, 130, 88, 42], [102, 116, 76, 38]], (28, 76), (8, 18), 0.0, 0.5);
    Cracks(img, rng, 4, [126, 114, 94, 200], [234, 222, 196, 140]);
    return img.Convert("RGB");
}

// Puuc carved Maya frieze limestone: repeating stepped frets, woven diamonds and double moldings in 4 bands.
static PilImage MayaCarved(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([208, 192, 160], [222, 206, 174], [190, 174, 144], Clouds(rng, size, 5, 70, 190));
    var (lay, d) = Layer(size);
    double band = size / 4.0, step = size / 8.0;
    byte[] deep = Ink([126, 112, 88, 235]), mid = Ink([166, 150, 122, 210]);
    byte[] face = Ink([218, 203, 172, 245]), lit = Ink([238, 226, 198, 220]);
    for (int row = 0; row < 4; row++)
    {
        double y = row * band;
        d.Rectangle(0, y, size, y + 6 * K, deep);
        d.Rectangle(0, y + 6 * K, size, y + 11 * K, lit);
        d.Rectangle(0, y + band - 8 * K, size, y + band, deep);
        if (row % 2 == 0)
            for (int i = 0; i < 8; i++)
            {
                double x = i * step, u = step / 4.0, bh = band - 24 * K, by = y + 13 * K;
                d.Rectangle(x + 4 * K, by, x + step - 4 * K, by + bh, deep);
                d.Rectangle(x + 9 * K, by + 5 * K, x + step - 9 * K, by + bh - 5 * K, face);
                d.Rectangle(x + 9 * K, by + 5 * K, x + step - 9 * K, by + 10 * K, lit);
                d.Rectangle(x + u, by + bh * 0.34, x + step - u, by + bh - 5 * K, deep);
                d.Rectangle(x + u * 1.45, by + bh * 0.56, x + step - u * 1.45, by + bh - 5 * K, mid);
            }
        else
            for (int i = 0; i < 8; i++)
            {
                double cx = (i + 0.5) * step, cy = y + band * 0.5, rx = step * 0.42, ry = band * 0.34;
                Pts loz = [(cx, cy - ry), (cx + rx, cy), (cx, cy + ry), (cx - rx, cy)];
                Pts inner = [(cx, cy - ry * 0.56), (cx + rx * 0.56, cy), (cx, cy + ry * 0.56), (cx - rx * 0.56, cy)];
                d.Polygon(loz, deep);
                d.Polygon([(cx, cy - ry * 0.84), (cx + rx * 0.84, cy), (cx, cy + ry * 0.84), (cx - rx * 0.84, cy)], face);
                d.Polygon(inner, deep);
                d.Polygon([(cx, cy - ry * 0.3), (cx + rx * 0.3, cy), (cx, cy + ry * 0.3), (cx - rx * 0.3, cy)], lit);
            }
    }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 110, [[234, 222, 194, 55], [164, 148, 120, 55]], (35, 95), (8, 18), 0.0, 0.25);
    Brush(img, rng, 220, [[148, 132, 106, 110]], (5, 16), (2, 3), 0.0, 0.08, 0.05);
    Cracks(img, rng, 3, [120, 108, 86, 180], [238, 226, 200, 120]);
    return img.Convert("RGB");
}

// Weathered Maya cinnabar / terracotta stucco with worn limestone patches showing through.
static PilImage MayaStucco(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([162, 76, 54], [178, 88, 62], [136, 62, 46], Clouds(rng, size, 5, 65, 195));
    PilImage wear = Clouds(rng, size, 6, 0, 255);
    PilImage stone = Tinted([204, 188, 158], [216, 202, 172], [186, 170, 142], Clouds(rng, size, 4, 80, 180));
    for (int i = 0; i < size * size; i++)
    {
        double w = Math.Clamp((wear.Data[i] - 155) / 60.0, 0, 0.72);
        if (w <= 0)
            continue;
        int o = 4 * i;
        for (int c = 0; c < 3; c++)
            img.Data[o + c] = (byte)Py.Round(img.Data[o + c] * (1 - w) + stone.Data[o + c] * w);
    }
    Brush(img, rng, 160, [[188, 96, 68, 60], [122, 54, 40, 65], [208, 192, 162, 50]], (40, 130), (10, 24), 0.0, 0.35);
    Specks(img, rng, 360, [[106, 46, 34, 110], [214, 198, 168, 95]], (1.0, 3.0));
    Cracks(img, rng, 3, [98, 44, 34, 185], [208, 186, 156, 110]);
    return img.Convert("RGB");
}

// Dark carved volcanic basalt for ceremonial altars, zone borders and braziers.
static PilImage MayaBasalt(PyRandom rng)
{
    int[][] tones = [[70, 66, 62], [60, 57, 54], [78, 74, 69], [52, 50, 48]];
    PilImage img = Ashlar(rng, [36, 34, 32], tones, [0.24, 0.34], (0.35, 0.70), 7, 9);
    Brush(img, rng, 110, [[88, 84, 78, 60], [42, 40, 38, 65]], (35, 100), (8, 18), 0.0, 0.3);
    Specks(img, rng, 320, [[118, 114, 106, 100], [34, 32, 30, 120]], (0.8, 2.2));
    Cracks(img, rng, 3, [30, 28, 27, 210], [96, 92, 86, 120]);
    return img.Convert("RGB");
}

// Wide weathered limestone plaza flagstones with mossy earthy joints.
static PilImage MayaFlagstone(PyRandom rng)
{
    int size = Small, n = 3;
    PilImage img = Tinted([128, 118, 94], [140, 130, 104], [110, 104, 82], Clouds(rng, size, 4, 80, 180));
    var (lay, d) = Layer(size);
    double cell = (double)size / n;
    int[][] tones = [[210, 194, 164], [198, 182, 152], [218, 204, 176], [188, 172, 144]];
    for (int j = 0; j < n; j++)
    {
        double shift = j % 2 == 1 ? 0.5 : 0;
        for (int i = 0; i < n; )
        {
            int span = i < n - 1 && rng.Random() < 0.25 ? 2 : 1;
            double x0 = (i + shift) * cell, y0 = j * cell, w = span * cell, j2 = 3.5 * K;
            int[] c = Shade(rng.Choice(tones), rng.Uniform(0.95, 1.05));
            double r = 11 * K;
            Polys(d, size, x0, y0, w + cell, [(Rounded(j2, j2, w - j2, cell - j2, r, rng), Ink(Shade(c, 0.8))),
                                               (Rounded(j2, j2, w - j2 - 4 * K, cell - j2 - 4 * K, r, rng), Ink(Shade(c, 1.07))),
                                               (Rounded(j2 + 3 * K, j2 + 3 * K, w - j2 - 4 * K, cell - j2 - 4 * K, r, rng), Ink(c))]);
            i += span;
        }
    }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 100, [[228, 214, 186, 65], [174, 158, 132, 60]], (40, 110), (10, 20), 0.0, 0.3);
    Brush(img, rng, 260, [[156, 140, 114, 125]], (6, 18), (2, 4), 0.0, 0.08, 0.05);
    Brush(img, rng, 65, [[116, 128, 86, 40], [98, 112, 74, 36]], (24, 68), (8, 16), 0.0, 0.5);
    Cracks(img, rng, 3, [132, 120, 98, 190], [234, 222, 196, 130]);
    return img.Convert("RGB");
}

// Polished royal Mesoamerican jadeite with celadon veins for ceremonial inlays and serpent eyes.
static PilImage MayaJade(PyRandom rng)
{
    PilImage img = Tinted([44, 128, 94], [64, 156, 116], [28, 92, 68], Clouds(rng, Small, 4, 65, 195));
    Brush(img, rng, 90, [[82, 174, 132, 60], [22, 74, 54, 65]], (50, 140), (12, 26), 0.0, 1.5);
    Veins(img, rng, 14, [136, 206, 168, 115]);
    return img.Convert("RGB");
}

// Hamburg Speicherstadt clinker brick: deep red-brown bricks with dark-fired accents and pale lime mortar.
static PilImage SpeicherBrick(PyRandom rng)
{
    int[][] tones = [[158, 66, 48], [142, 58, 42], [168, 76, 54], [126, 52, 40], [150, 62, 46], [96, 46, 38]];
    PilImage img = Ashlar(rng, [182, 174, 160], tones, [0.105, 0.11, 0.115], (0.20, 0.34), 5, 6);
    Brush(img, rng, 140, [[178, 86, 62, 55], [96, 40, 32, 60]], (30, 90), (6, 14), 0.0, 0.2);
    Specks(img, rng, 280, [[74, 34, 28, 100], [198, 186, 170, 85]], (0.8, 2.2));
    Cracks(img, rng, 2, [68, 32, 26, 180], [194, 124, 96, 110]);
    return img.Convert("RGB");
}

// Patinated Hamburg verdigris standing-seam copper roof sheets with vertical seams and weathered streaks.
static PilImage SpeicherCopper(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([78, 146, 128], [104, 170, 150], [54, 112, 98], Clouds(rng, size, 5, 65, 195));
    var (lay, d) = Layer(size);
    double seam = size / 8.0;
    for (int i = 0; i < 8; i++)
    {
        double x = i * seam;
        d.Rectangle(x, 0, x + 5 * K, size, Ink([42, 86, 76, 220]));
        d.Rectangle(x + 5 * K, 0, x + 9 * K, size, Ink([126, 192, 172, 195]));
        d.Rectangle(x + 9 * K, 0, x + 12 * K, size, Ink([56, 106, 94, 160]));
    }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 130, [[118, 184, 164, 55], [46, 94, 82, 60]], (40, 140), (8, 20), Math.PI / 2, 0.15);
    Specks(img, rng, 220, [[146, 206, 186, 85], [38, 76, 66, 95]], (1.0, 2.8));
    return img.Convert("RGB");
}

// Pale North German sandstone & quay ashlar for cornices, gable copings, sills and plinths.
static PilImage SpeicherStone(PyRandom rng)
{
    int[][] tones = [[204, 198, 186], [194, 188, 176], [212, 206, 195], [184, 178, 166]];
    PilImage img = Ashlar(rng, [134, 128, 118], tones, [0.22, 0.28], (0.36, 0.68), 6, 8);
    Brush(img, rng, 110, [[220, 214, 204, 60], [164, 158, 148, 55]], (40, 110), (10, 20), 0.0, 0.25);
    Specks(img, rng, 260, [[142, 136, 126, 100], [226, 222, 212, 95]], (0.8, 2.0));
    Cracks(img, rng, 3, [120, 114, 106, 185], [226, 220, 210, 130]);
    return img.Convert("RGB");
}

// Blue-grey Hamburg harbour cobblestones in dense rows over dark mortar for quays and galleries.
static PilImage SpeicherCobble(PyRandom rng)
{
    int[][] tones = [[118, 122, 128], [104, 108, 114], [128, 132, 138], [94, 98, 104], [112, 114, 118]];
    PilImage img = Ashlar(rng, [56, 58, 62], tones, [0.11, 0.125], (0.12, 0.20), 5, 6);
    Brush(img, rng, 110, [[144, 148, 154, 55], [72, 76, 82, 60]], (25, 75), (8, 16), 0.0, 0.35);
    Specks(img, rng, 260, [[156, 160, 166, 85], [48, 50, 54, 105]], (0.8, 2.0));
    return img.Convert("RGB");
}

// Dark weathered warehouse oak planks for loading decks, timber beams and shutters.
static PilImage SpeicherTimber(PyRandom rng)
{
    int size = Small;
    PilImage img = Tinted([78, 54, 38], [94, 66, 46], [62, 42, 28], Clouds(rng, size, 4, 70, 190));
    var (lay, d) = Layer(size);
    double row = size / 6.0;
    int[][] tones = [[96, 68, 48], [84, 58, 40], [106, 76, 54], [74, 50, 34]];
    for (int j = 0; j < 6; j++)
    {
        double y = j * row;
        int[] c = Shade(rng.Choice(tones), rng.Uniform(0.95, 1.05));
        d.Rectangle(0, y + 3 * K, size, y + row - 3 * K, Ink(c));
        d.Rectangle(0, y + 3 * K, size, y + 7 * K, Ink(Shade(c, 1.12)));
        d.Rectangle(0, y + row - 4 * K, size, y + row, Ink([42, 28, 18, 235]));
        double x = rng.Uniform(0, size);
        d.Rectangle(x, y, x + 4 * K, y + row, Ink([42, 28, 18, 220]));
    }
    img.AlphaComposite(Blur(lay, Edge));
    Brush(img, rng, 240, [[118, 86, 60, 85], [52, 34, 22, 95]], (70, 190), (3, 7), 0.0, 0.04, 0.02);
    return img.Convert("RGB");
}

// A few long cracks with a lit lip, as on the rock.
static void Cracks(PilImage img, PyRandom rng, int count, byte[] dark, byte[] lip)
{
    int size = img.Width;
    var (lay, d) = Layer(size);
    for (int i = 0; i < count; i++)
    {
        double x = rng.Uniform(0, size), y = rng.Uniform(0, size), a = rng.Uniform(0, 2 * Math.PI);
        var pts = new Pts();
        for (int k = 0; k < rng.RandInt(4, 8); k++)
        {
            pts.Add((x, y));
            a += rng.Uniform(-0.6, 0.6);
            (x, y) = (x + Libm.cos(a) * 18 * K, y + Libm.sin(a) * 18 * K);
        }
        var (ox, oy) = pts[0];
        Wrap((sx, sy) =>
        {
            d.Line([.. pts.Select(p => (sx - ox + p.X + 3 * K, sy - oy + p.Y + 2 * K))], lip, (int)(3 * K));
            d.Line([.. pts.Select(p => (sx - ox + p.X, sy - oy + p.Y))], dark, (int)(4 * K));
        }, size, ox, oy, 200 * K);
    }
    img.AlphaComposite(Blur(lay, Edge));
}

// Relief of a ground texture: height in metres per pixel (Size px are 4 m), tiling.
// Shapes are stamped wrapped round the edges; NormalMap turns it into the normal map.
static void Stamp(double[] relief, double x, double y, double reach, Func<double, double, double> height)
{
    for (int py = (int)Math.Floor(y - reach); py <= (int)Math.Ceiling(y + reach); py++)
    {
        int row = (py % Size + Size) % Size * Size;
        for (int px = (int)Math.Floor(x - reach); px <= (int)Math.Ceiling(x + reach); px++)
            relief[row + (px % Size + Size) % Size] += height(px + 0.5 - x, py + 0.5 - y);
    }
}

// The cloud noise (an L image) as swells: middle is level, ±spread reaches ±metres.
static double[] Swells(PilImage noise, int middle, int spread, double metres)
{
    var relief = new double[Size * Size];
    for (int i = 0; i < relief.Length; i++)
        relief[i] = (noise.Data[i] - middle) / (double)spread * metres;
    return relief;
}

// Inks for a relief mask: red raises, green sinks, by the given share of the full height.
static byte[] Up(double share) => [(byte)Math.Round(255 * Math.Min(1, share)), 0, 0, 255];

static byte[] Down(double share) => [0, (byte)Math.Round(255 * Math.Min(1, share)), 0, 255];

// Adds a mask drawn with Up and Down (an RGBA layer) to the relief, softened by a
// Gaussian of sigma pixels that wraps round the edges like the tiling.
static void AddRelief(double[] relief, PilImage mask, double metres, double sigma)
{
    var share = new double[Size * Size];
    for (int i = 0; i < share.Length; i++)
        share[i] = (mask.Data[4 * i] - mask.Data[4 * i + 1]) / 255.0;
    int reach = (int)Math.Ceiling(3 * sigma);
    double[] kernel = [.. Enumerable.Range(-reach, 2 * reach + 1).Select(k => Math.Exp(-k * k / (2 * sigma * sigma)))];
    double sum = kernel.Sum();
    var across = new double[Size * Size];
    for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            double v = 0;
            for (int k = -reach; k <= reach; k++)
                v += kernel[k + reach] * share[y * Size + ((x + k) % Size + Size) % Size];
            across[y * Size + x] = v / sum;
        }
    for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            double v = 0;
            for (int k = -reach; k <= reach; k++)
                v += kernel[k + reach] * across[((y + k) % Size + Size) % Size * Size + x];
            relief[y * Size + x] += metres * v / sum;
        }
}

// A ripple along the lit arc of Sand (half axes w and w/4, its upper side): rising gently
// from above, falling steeply below into a shallow trough; fading out towards its ends.
// Every ripple k its own (Luca: "not so sterile"): height, slopes, a crest that wavers a little
// about the painted line, higher towards one end.
static double Ripple(double dx, double dy, double w, int k)
{
    double t = Math.Abs(dx) / w;
    if (t >= 0.9)
        return 0;
    double waver = Vary(k, 7, 0, 1.5 * K) * Math.Sin(dx / w * Vary(k, 8, 4, 9) + Vary(k, 9, 0, 2 * Math.PI));
    double crest = -0.25 * w * Math.Sqrt(1 - t * t) + waver;
    double d = dy - crest, fade = (1 - Math.Pow(t / 0.9, 4)) * (1 + Vary(k, 10, -0.3, 0.3) * dx / w);
    double windward = Vary(k, 11, 5, 9) * K, lee = Vary(k, 12, 2.2, 3.8) * K;
    double rise = d < 0 ? Math.Exp(-d * d / (2 * windward * windward)) : Math.Exp(-d * d / (2 * lee * lee));
    double trough = Math.Exp(-(d - 5 * K) * (d - 5 * K) / (2 * 3 * K * 3 * K));
    return fade * Vary(k, 13, 0.6, 1.4) * (0.008 * rise - 0.002 * trough);
}

// The relief bent by a soft displacement of up to about reach pixels (sines that fit the
// tile a whole number of times, so it still tiles): its shapes no longer sit exactly on the paint.
static double[] Warp(double[] relief, double reach, int salt)
{
    var waves = Enumerable.Range(0, 6).Select(k => (Fx: (int)Vary(k, salt, 2, 7), Fy: (int)Vary(k, salt + 1, -6, 7),
        Phase: Vary(k, salt + 2, 0, 2 * Math.PI), Size: reach / 3 * Vary(k, salt + 3, 0.6, 1.4))).ToArray();
    var bent = new double[Size * Size];
    for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            double sx = x, sy = y;
            for (int k = 0; k < waves.Length; k++)
            {
                double a = 2 * Math.PI * (waves[k].Fx * x + waves[k].Fy * y) / Size + waves[k].Phase;
                if (k % 2 == 0)
                    sx += waves[k].Size * Math.Sin(a);
                else
                    sy += waves[k].Size * Math.Sin(a);
            }
            int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
            double tx = sx - x0, ty = sy - y0;
            double At(int px, int py) => relief[(py % Size + Size) % Size * Size + (px % Size + Size) % Size];
            bent[y * Size + x] = (At(x0, y0) * (1 - tx) + At(x0 + 1, y0) * tx) * (1 - ty) + (At(x0, y0 + 1) * (1 - tx) + At(x0 + 1, y0 + 1) * tx) * ty;
        }
    return bent;
}

// A fixed draw in [low, high) for shape k and a purpose (salt): varies the relief shape by
// shape without touching the painter's random numbers, so the colour stays as it was.
static double Vary(int k, int salt, double low, double high)
{
    uint h = (uint)k * 2654435761u ^ (uint)salt * 2246822519u;
    h ^= h >> 15;
    h *= 0x2c1b3c6du;
    h ^= h >> 12;
    h *= 0x297a2d39u;
    h ^= h >> 15;
    return low + (high - low) * (h / 4294967296.0);
}

// The normal map of a relief: x along the texture's u, y along v (down the rows), z up; 0.5 is level.
// Written at half the size: the relief is soft, and the ground reads it on every pixel.
static PilImage NormalMap(double[] relief)
{
    var img = new PilImage("RGB", Size, Size, 128, 128, 255);
    double perPixel = Size / 4.0 / 2;   // metres per pixel inverted, over the two-pixel central difference
    for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            double gx = (relief[y * Size + (x + 1) % Size] - relief[y * Size + (x + Size - 1) % Size]) * perPixel;
            double gy = (relief[(y + 1) % Size * Size + x] - relief[(y + Size - 1) % Size * Size + x]) * perPixel;
            double n = Math.Sqrt(gx * gx + gy * gy + 1);
            int p = 4 * (y * Size + x);
            img.Data[p] = (byte)Math.Round((-gx / n * 0.5 + 0.5) * 255);
            img.Data[p + 1] = (byte)Math.Round((-gy / n * 0.5 + 0.5) * 255);
            img.Data[p + 2] = (byte)Math.Round((1 / n * 0.5 + 0.5) * 255);
        }
    return img.Resize(Size / 2, Size / 2, PilImage.Filter.Bicubic);
}

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path);
