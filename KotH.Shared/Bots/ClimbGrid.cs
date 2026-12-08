using System;
using System.Collections.Generic;
using KotH.Shared.Match;
using KotH.Shared.Mathematics;
using KotH.Shared.Physics;
using KotH.Shared.Player;
using Stride.Core.Mathematics;

namespace KotH.Shared.Bots
{
    /// <summary>The bots' map of the arena: columns of CellSize with the floors a body can stand
    /// on and the moves between them (walk, drop, jump, double jump, gap), cut from the arena's
    /// triangles once per world. For the hill it keeps the seconds to the zone from every floor,
    /// plain and per route variant; all a pure function of the arena.</summary>
    public sealed class ClimbGrid
    {
        /// <summary>What one bot has learnt on its way (real-time adaptive A*): moves
        /// that failed cost it more, and floors its searches saw or it got stuck on count
        /// as further from the zone. Its own, so the bots learn apart.</summary>
        public sealed class Memory
        {
            internal float[] Extra;          // by floor, 0 for none; sized on first use
            internal int Extras;
            // Sized up front: growing it mid-round allocates (lookups only, so order is no matter).
            internal readonly Dictionary<long, float> Penalty = new Dictionary<long, float>(PenaltyRoom);
            internal bool[] Punished;        // floors with a penalty on a move out of them
            public int Lessons => Extras + Penalty.Count;
            const int PenaltyRoom = 8192;

            internal void Learn(int f, float extra)
            {
                if (Extra[f] == 0f)
                    Extras++;
                Extra[f] = extra;
            }
        }

        /// <summary>A triangle of the arena, wound so its normal points out of the solid.</summary>
        public struct Triangle
        {
            public Vector3 A, B, C;
        }

        const float WalkDown = 0.6f;       // lower than this is a drop, not a step
        const float JumpReach = 2.5f;      // metres a jump up carries across with no hole before it
        const float GapDown = 6f;          // the deepest landing across a hole
        const float MinRun = 0.75f;        // a jump from closer to the step than this pays for the lack of run-up
        const float Run = 6f;              // m/s for costs, about what the motor makes uphill
        const float NoiseScale = 15f;      // metres per wave of a variant's cost noise
        const float NoiseAmp = 0.3f;       // the noise adds up to this share to a variant's cost
        const float Spread = 40f;          // degrees round the zone the variants' sides span, each way
        const float SideWidth = 20f;       // degrees off its side at which a variant pays double
        const float SideAmp = 1f;

        static readonly int[] DX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        static readonly int[] DZ = { 0, 0, 1, -1, 1, -1, 1, -1 };
        static readonly float[] UX = new float[16], UZ = new float[16];

        static ClimbGrid()
        {
            for (int d = 0; d < 16; d++)
            {
                double a = d * Math.PI / 8.0;
                UX[d] = (float)DetMath.Cos(a);
                UZ[d] = (float)DetMath.Sin(a);
            }
        }

        readonly float x0, z0, cell;
        readonly int nx, nz;
        readonly float stepUp, jumpUp, doubleUp, gapMax, standHeight, radius, walk, jumpSpeed, gravity, climbSpeed;
        readonly int maxFloors;

        // Surfaces per column, top down; facing 1 floor-flat up, 0 steep up, -1 down.
        int[] surfStart;
        float[] surfY;
        sbyte[] surfFacing;

        // Floors per column, top down.
        int[] floorStart;
        float[] floorY;
        int[] floorCol;
        float[] headroom;
        byte[] edges;                       // bit per side (+x, -x, +z, -z): a fall of over a metre

        // Walks by floor and direction (f * 8 + d), worked out once: the floor
        // reached, -1 for none, and its cost.
        int[] walkTo;
        float[] walkCost;

        // Moves other than walking, by floor, and the same reversed.
        int[] linkStart, linkFrom, linkTo, revStart, revLink, linkLadder;
        LinkKind[] linkKind;
        float[] linkCost;

        float[][] time;                     // seconds to the zone; [0] plain, then the variants
        float[][] factor;                   // each variant's cost factor by floor (none for the plain one)
        int[][] nextFloor;                  // the plain field's next floor by variant, filled as asked; -2 unknown
        float[][] nextCost;
        uint[] noiseSeed;
        float[] side;                       // each variant's favourite bearing round the zone, radians
        Vector3 hub;                        // the zone's middle

        // Search state, shared by all bots of a world (they think one after another).
        float[] gScore;
        int[] parent, stamp, shut;
        readonly List<int> closed = new List<int>();
        int generation;
        readonly Heap heap = new Heap();
        readonly List<int> chain = new List<int>();
        readonly List<LinkKind> chainKind = new List<LinkKind>();
        readonly List<int> chainLadder = new List<int>();

        public int FloorCount => floorY.Length;
        public int LinkCount => linkTo.Length;

        /// <summary>A move other than walking, by index: where it starts and lands, for probes.</summary>
        public LinkKind LinkAt(int i, out Vector3 from, out Vector3 to)
        {
            from = FeetOn(linkFrom[i]);
            to = FeetOn(linkTo[i]);
            return linkKind[i];
        }
        /// <summary>The moves leaving a floor as link indices from first to before end, and one's cost; for probes.</summary>
        public void LinksOf(int floor, out int first, out int end)
        {
            first = floor < 0 ? 0 : linkStart[floor];
            end = floor < 0 ? 0 : linkStart[floor + 1];
        }
        public float LinkCost(int i) => linkCost[i];
        public Vector3 FloorFeet(int floor) => FeetOn(floor);

        /// <summary>The highest surface under a height at a point, MinValue for none; for probes.</summary>
        public float SurfaceAt(float x, float z, float under)
        {
            int col = ColumnAt(x, z);
            return col < 0 ? float.MinValue : Highest(col, under);
        }

        public int Variants => time.Length - 1;
        public int Drops { get; private set; }
        public int Jumps { get; private set; }
        public int DoubleJumps { get; private set; }
        public int Gaps { get; private set; }
        public int LadderLinks { get; private set; }

        ClimbGrid(float x0, float z0, float cell, int nx, int nz, PlayerMotor motor, BotSettings s)
        {
            this.x0 = x0;
            this.z0 = z0;
            this.cell = cell;
            this.nx = nx;
            this.nz = nz;
            stepUp = motor.StandStepOffset;
            standHeight = motor.StandHeight;
            radius = motor.BodyRadius;
            jumpUp = s.JumpUp;
            doubleUp = s.DoubleJumpUp;
            gapMax = s.GapMax;
            maxFloors = Math.Clamp(s.FloorsPerColumn, 1, 16);
            walk = motor.WalkSpeed;
            gravity = motor.Gravity;
            jumpSpeed = UMath.Sqrt(motor.JumpHeight * -2f * gravity);
            climbSpeed = UMath.Max(0.5f, motor.ClimbSpeed);
        }

        // Whether one jump at walking speed carries this far (from a floor's middle) and
        // comes down this high, with a margin; else it takes the double jump.
        bool SingleReaches(float across, float rise)
        {
            float under = jumpSpeed * jumpSpeed + 2f * gravity * rise;
            return rise <= jumpUp && under >= 0f &&
                   across <= 0.25f + 0.85f * walk * (jumpSpeed + UMath.Sqrt(under)) / -gravity;
        }

        /// <summary>
        /// Cuts the grid from the arena's triangles and, with a zone, lays the
        /// plain field and the route variants, their noise seeded from seed.
        /// </summary>
        public static ClimbGrid Build(List<Triangle> tris, IReadOnlyList<LadderStrip> ladders, PlayerMotor motor, BotSettings s,
                                      HillMatch zone, int seed, Vector3 start, IReadOnlyList<Jumped> jumps = null)
        {
            const long MaxColumns = 2_000_000;
            float cell = UMath.Max(0.25f, s.CellSize);
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            bool any = false;
            foreach (Triangle t in tris)
                foreach (Vector3 p in new[] { t.A, t.B, t.C })
                {
                    if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
                        continue;
                    any = true;
                    minX = UMath.Min(minX, p.X);
                    minZ = UMath.Min(minZ, p.Z);
                    maxX = UMath.Max(maxX, p.X);
                    maxZ = UMath.Max(maxZ, p.Z);
                }
            if (!any)
                minX = minZ = maxX = maxZ = 0f;
            double spanX = Math.Max(0.0, (double)maxX - minX);
            double spanZ = Math.Max(0.0, (double)maxZ - minZ);
            // Coarsen cell if a giant custom map would overflow nx * nz or exceed the column budget.
            double est = Math.Ceiling(spanX / cell) * Math.Ceiling(spanZ / cell);
            if (est > MaxColumns)
                cell = (float)Math.Ceiling(cell * Math.Sqrt(est / MaxColumns) * 4.0) / 4f;
            int nx = (int)Math.Clamp(Math.Ceiling(spanX / cell), 1.0, MaxColumns);
            int nz = (int)Math.Clamp(Math.Ceiling(spanZ / cell), 1.0, Math.Max(1L, MaxColumns / nx));
            var grid = new ClimbGrid(minX, minZ, cell, nx, nz, motor, s);
            grid.Rasterize(tris, DetMath.CosF(motor.SlopeLimit * (MathF.PI / 180f)));
            grid.FindFloors(zone);
            grid.FindWalks();
            grid.FindLinks(ladders);
            grid.Learn(jumps);
            grid.Fields(zone, Math.Max(0, s.RouteVariants), seed, start);
            grid.EnsureSearch();
            for (int v = 0; v < grid.nextFloor.Length; v++)
                grid.EnsureNext(v);
            return grid;
        }

        // ---------- the columns ----------

        int Columns => nx * nz;

        float CentreX(int col) => x0 + (col % nx + 0.5f) * cell;
        float CentreZ(int col) => z0 + (col / nx + 0.5f) * cell;

        int ColumnAt(float x, float z)
        {
            int ix = (int)MathF.Floor((x - x0) / cell), iz = (int)MathF.Floor((z - z0) / cell);
            return ix < 0 || iz < 0 || ix >= nx || iz >= nz ? -1 : iz * nx + ix;
        }

        struct Hit : IComparable<Hit>
        {
            public int Col;
            public float Y, Ny;

            public int CompareTo(Hit o)
                => Col != o.Col ? Col.CompareTo(o.Col) : Y != o.Y ? o.Y.CompareTo(Y) : o.Ny.CompareTo(Ny);
        }

        // Every triangle drawn into the columns whose centre it covers, seen from above. A budget of cells
        // visited bounds a hostile collision (huge overlapping triangles) to a coarse grid instead of
        // gigabytes; it cuts off in triangle order, so host and heir still agree.
        void Rasterize(List<Triangle> tris, float flat)
        {
            var hits = new List<Hit>();
            long budget = 16L * Columns + 4_000_000;
            foreach (Triangle t in tris)
            {
                if (budget <= 0)
                    break;
                Vector3 n = UMath.Cross(UMath.Sub(t.B, t.A), UMath.Sub(t.C, t.A));
                float length = UMath.Magnitude(n);
                if (length < 1e-9f || UMath.Abs(n.Y) < 0.02f * length)
                    continue;
                float ny = n.Y / length;
                float d = (t.B.Z - t.C.Z) * (t.A.X - t.C.X) + (t.C.X - t.B.X) * (t.A.Z - t.C.Z);
                int ix0 = Math.Max(0, (int)MathF.Ceiling((UMath.Min(t.A.X, UMath.Min(t.B.X, t.C.X)) - x0) / cell - 0.5f));
                int ix1 = Math.Min(nx - 1, (int)MathF.Floor((UMath.Max(t.A.X, UMath.Max(t.B.X, t.C.X)) - x0) / cell - 0.5f));
                int iz0 = Math.Max(0, (int)MathF.Ceiling((UMath.Min(t.A.Z, UMath.Min(t.B.Z, t.C.Z)) - z0) / cell - 0.5f));
                int iz1 = Math.Min(nz - 1, (int)MathF.Floor((UMath.Max(t.A.Z, UMath.Max(t.B.Z, t.C.Z)) - z0) / cell - 0.5f));
                budget -= (long)Math.Max(0, iz1 - iz0 + 1) * Math.Max(0, ix1 - ix0 + 1);
                if (budget < 0)
                    break;
                for (int iz = iz0; iz <= iz1; iz++)
                    for (int ix = ix0; ix <= ix1; ix++)
                    {
                        float px = x0 + (ix + 0.5f) * cell, pz = z0 + (iz + 0.5f) * cell;
                        float l1 = ((t.B.Z - t.C.Z) * (px - t.C.X) + (t.C.X - t.B.X) * (pz - t.C.Z)) / d;
                        float l2 = ((t.C.Z - t.A.Z) * (px - t.C.X) + (t.A.X - t.C.X) * (pz - t.C.Z)) / d;
                        float l3 = 1f - l1 - l2;
                        if (l1 < -1e-5f || l2 < -1e-5f || l3 < -1e-5f)
                            continue;
                        hits.Add(new Hit { Col = iz * nx + ix, Y = l1 * t.A.Y + l2 * t.B.Y + l3 * t.C.Y, Ny = ny });
                    }
            }
            hits.Sort();

            // Seams give a point twice: one surface, the flatter facing wins.
            surfStart = new int[Columns + 1];
            var ys = new List<float>(hits.Count);
            var facing = new List<sbyte>(hits.Count);
            int col = 0;
            for (int i = 0; i < hits.Count; i++)
            {
                Hit h = hits[i];
                while (col < h.Col)
                    surfStart[++col] = ys.Count;
                sbyte f = h.Ny >= flat ? (sbyte)1 : h.Ny > 0f ? (sbyte)0 : (sbyte)-1;
                int last = ys.Count - 1;
                if (last >= surfStart[col] && ys[last] - h.Y < 0.01f && (facing[last] < 0) == (f < 0))
                {
                    facing[last] = (sbyte)Math.Max(facing[last], f);
                    continue;
                }
                ys.Add(h.Y);
                facing.Add(f);
            }
            while (col < Columns)
                surfStart[++col] = ys.Count;
            surfY = ys.ToArray();
            surfFacing = facing.ToArray();
        }

        // A floor is a flat surface with free room above it: under the sky,
        // or under a face looking down, at least a body's height away.
        void FindFloors(HillMatch zone)
        {
            floorStart = new int[Columns + 1];
            var ys = new List<float>();
            var cols = new List<int>();
            var room = new List<float>();
            for (int c = 0; c < Columns; c++)
            {
                floorStart[c] = ys.Count;
                int found = 0;
                for (int i = surfStart[c]; i < surfStart[c + 1] && found < maxFloors; i++)
                {
                    if (surfFacing[i] != 1)
                        continue;
                    bool open = i == surfStart[c] || surfFacing[i - 1] < 0;
                    float above = i == surfStart[c] ? float.MaxValue : surfY[i - 1] - surfY[i];
                    if (!open || above < standHeight - 0.05f)
                        continue;
                    // A floor in lava, or a body and half a cell from it, is none: the bots keep off.
                    if (zone != null && zone.InLava(new Vector3(CentreX(c), surfY[i], CentreZ(c)), radius + 0.5f * cell))
                        continue;
                    ys.Add(surfY[i]);
                    cols.Add(c);
                    room.Add(above);
                    found++;
                }
            }
            floorStart[Columns] = ys.Count;
            floorY = ys.ToArray();
            floorCol = cols.ToArray();
            headroom = room.ToArray();

            edges = new byte[floorY.Length];
            for (int f = 0; f < floorY.Length; f++)
                for (int d = 0; d < 4; d++)
                {
                    int n = Neighbour(floorCol[f], d);
                    float y = floorY[f];
                    if (n >= 0 && FloorIn(n, y, stepUp, 1f) >= 0)
                        continue;
                    if (n < 0 || Highest(n, y + 0.5f) < y - 1f)
                        edges[f] |= (byte)(1 << d);
                }
        }

        /// <summary>One jump of the climbs a map's experience was learned from: the floors it went between
        /// (column centre and height) and how often it came down where it should.</summary>
        public struct Jumped
        {
            public Vector3 From, To;
            public int Good, Missed;
        }

        // A jump missing more often than one in four (the climbs' mean on Volcano) costs this many seconds
        // more per unit of the odds above it (tried on half the seeds, measured on the rest).
        const float MissLoss = 5f, MeanOdds = 1f / 3f;

        /// <summary>Makes jumps that bots miss more often than most dearer, from the climbs' record
        /// (Volcano, seeds not learned from: 31 -> 0-2 of 312 bots not on top, mean 175 -> 152-156 s).</summary>
        void Learn(IReadOnlyList<Jumped> jumps)
        {
            if (jumps == null)
                return;
            foreach (Jumped j in jumps)
            {
                int a = FloorNear(j.From), b = FloorNear(j.To);
                if (a < 0 || b < 0)
                    continue;
                float miss = (j.Missed + 1.25f) / (j.Good + j.Missed + 5f);
                float extra = UMath.Max(0f, miss / (1f - miss) - MeanOdds);
                for (int l = linkStart[a]; l < linkStart[a + 1]; l++)
                    if (linkTo[l] == b)
                        linkCost[l] += MissLoss * extra;
            }
        }

        int FloorNear(Vector3 spot)
        {
            int col = ColumnAt(spot.X, spot.Z);
            return col >= 0 ? FloorIn(col, spot.Y, 0.05f, 0.05f) : -1;
        }

        /// <summary>A floor's column centre at its height, the key of its jumps in a map's experience.</summary>
        public Vector3 FloorSpot(int f) => new Vector3(CentreX(floorCol[f]), floorY[f], CentreZ(floorCol[f]));

        /// <summary>A map's experience as the probe writes it: per line from x y z, to x y z, good, missed.</summary>
        public static List<Jumped> ReadJumps(System.IO.Stream stream)
        {
            var list = new List<Jumped>();
            using var reader = new System.IO.StreamReader(stream);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            for (string line; (line = reader.ReadLine()) != null;)
            {
                string[] p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length != 8)
                    continue;
                list.Add(new Jumped
                {
                    From = new Vector3(float.Parse(p[0], inv), float.Parse(p[1], inv), float.Parse(p[2], inv)),
                    To = new Vector3(float.Parse(p[3], inv), float.Parse(p[4], inv), float.Parse(p[5], inv)),
                    Good = int.Parse(p[6], inv), Missed = int.Parse(p[7], inv),
                });
            }
            return list;
        }

        int Neighbour(int col, int d)
        {
            int ix = col % nx + DX[d], iz = col / nx + DZ[d];
            return ix < 0 || iz < 0 || ix >= nx || iz >= nz ? -1 : iz * nx + ix;
        }

        // The floor of a column nearest to y, from down below to up above it; -1 for none.
        int FloorIn(int col, float y, float up, float down)
        {
            int best = -1;
            float gap = float.MaxValue;
            for (int f = floorStart[col]; f < floorStart[col + 1]; f++)
            {
                float d = floorY[f] - y;
                if (d > up || d < -down)
                    continue;
                if (UMath.Abs(d) < gap)
                {
                    gap = UMath.Abs(d);
                    best = f;
                }
            }
            return best;
        }

        // The highest surface of a column under a height; MinValue for none.
        float Highest(int col, float under)
        {
            for (int i = surfStart[col]; i < surfStart[col + 1]; i++)
                if (surfY[i] < under)
                    return surfY[i];
            return float.MinValue;
        }

        /// <summary>Whether nothing solid lies between two points, sampled every half cell;
        /// outside the grid is open. Coarse: only what the columns' surfaces show.</summary>
        public bool InSight(Vector3 a, Vector3 b)
        {
            Vector3 d = UMath.Sub(b, a);
            int n = (int)MathF.Ceiling(UMath.Magnitude(d) / (cell * 0.5f));
            for (int i = 1; i < n; i++)
            {
                float t = i / (float)n;
                int col = ColumnAt(a.X + d.X * t, a.Z + d.Z * t);
                if (col >= 0 && Inside(col, a.Y + d.Y * t))
                    return false;
            }
            return true;
        }

        // Inside a solid: the next surface down faces down, or there is none
        // below but some above.
        bool Inside(int col, float y)
        {
            bool above = false;
            for (int i = surfStart[col]; i < surfStart[col + 1]; i++)
            {
                if (surfY[i] > y)
                {
                    above = true;
                    continue;
                }
                return surfFacing[i] < 0;
            }
            return above;
        }

        // Whether a column holds anything solid between two heights: a top inside, or only
        // surfaces above whose lowest looks up (a shell without a bottom: a pillar shows its top
        // alone). An underside lowest (a floating island) or ground below is open air.
        bool Solid(int col, float low, float high)
        {
            bool above = false;
            for (int i = surfStart[col]; i < surfStart[col + 1]; i++)
            {
                if (surfY[i] > high)
                {
                    above = surfFacing[i] >= 0;
                    continue;
                }
                return surfY[i] > low;
            }
            return above;
        }

        // ---------- the moves ----------

        int Walk(int f, int d)
        {
            int col = floorCol[f];
            int n = Neighbour(col, d);
            if (n < 0)
                return -1;
            float y = floorY[f];
            int g = FloorIn(n, y, stepUp, WalkDown);
            if (g < 0 || d < 4)
                return g;
            // Diagonally only past two open sides, no corner cut.
            int a = Neighbour(col, DX[d] > 0 ? 0 : 1), b = Neighbour(col, DZ[d] > 0 ? 2 : 3);
            return a >= 0 && b >= 0 && FloorIn(a, y, stepUp, WalkDown) >= 0 && FloorIn(b, y, stepUp, WalkDown) >= 0 ? g : -1;
        }

        float WalkCost(int f, int g, int d)
        {
            float flat = d < 4 ? cell : cell * 1.41421356f;
            float up = floorY[g] - floorY[f];
            return UMath.Sqrt(flat * flat + up * up) / Run;
        }

        // Every walk of every floor, so the searches only look them up.
        void FindWalks()
        {
            walkTo = new int[floorY.Length * 8];
            walkCost = new float[floorY.Length * 8];
            for (int f = 0; f < floorY.Length; f++)
                for (int d = 0; d < 8; d++)
                {
                    int g = Walk(f, d);
                    walkTo[f * 8 + d] = g;
                    walkCost[f * 8 + d] = g >= 0 ? WalkCost(f, g, d) : 0f;
                }
        }

        /// <summary>Looks out from every floor in 16 directions, a quarter metre at a time. Where the own
        /// level ends: the first lower column is a drop, a floor higher within reach a jump or double
        /// jump. After a hole, within the gap's reach, a floor higher, level or lower (a ledge over the
        /// hole's bottom) is a gap jump. Anything in the flight is a wall.</summary>

        void FindLinks(IReadOnlyList<LadderStrip> ladders)
        {
            var from = new List<int>();
            var to = new List<int>();
            var kinds = new List<LinkKind>();
            var costs = new List<float>();
            var rungs = new List<int>();
            FindLadders(ladders);
            var climbs = LadderClimbs();
            linkStart = new int[floorY.Length + 1];
            float reach = UMath.Max(JumpReach, gapMax);
            int steps = (int)(reach / 0.25f);
            for (int f = 0; f < floorY.Length; f++)
            {
                linkStart[f] = to.Count;
                if (climbs.TryGetValue(f, out var climbsOf))
                    foreach (var (top, l, kind, cost) in climbsOf)
                        Add(f, top, kind, cost, LinkLadder, l);
                float y = floorY[f], fx = CentreX(floorCol[f]), fz = CentreZ(floorCol[f]);
                for (int d = 0; d < 16; d++)
                {
                    int last = floorCol[f];
                    bool dropped = false;
                    float obstacle = float.MinValue, hole = float.MaxValue;
                    for (int k = 1; k <= steps; k++)
                    {
                        float out_ = k * 0.25f;
                        int col = ColumnAt(fx + UX[d] * out_, fz + UZ[d] * out_);
                        if (col < 0)
                            break;
                        if (col == last)
                            continue;
                        last = col;

                        int level = FloorIn(col, y, stepUp, WalkDown);
                        float top = Highest(col, y + doubleUp + standHeight);
                        if (level >= 0)
                        {
                            if (dropped)
                            {
                                if (out_ >= 1f && obstacle <= y + 0.3f)
                                    Add(f, level, LinkKind.Jump, 0.4f + out_ / Run, LinkGap);
                                break;
                            }
                            // Still the own level: a run-up to a step further on.
                            obstacle = UMath.Max(obstacle, top);
                            continue;
                        }

                        int up = Lowest(col, y + stepUp, y + doubleUp);
                        if (up >= 0 && out_ <= (dropped ? gapMax : JumpReach) && obstacle <= floorY[up] + 0.1f)
                        {
                            // Land half a metre past the lip where the top goes on.
                            int beyond = ColumnAt(fx + UX[d] * (out_ + 0.5f), fz + UZ[d] * (out_ + 0.5f));
                            int further = beyond >= 0 && beyond != col ? FloorIn(beyond, floorY[up], 0.3f, 0.3f) : -1;
                            if (further >= 0 && floorY[further] - y <= doubleUp &&
                                Highest(beyond, floorY[further] + standHeight) <= floorY[further] + 0.05f)
                                up = further;
                            float rise = floorY[up] - y;
                            if (headroom[f] >= rise + 1.9f && Corridor(fx, fz, d, out_ + 0.25f, floorY[up] + 0.1f))
                            {
                                bool single = SingleReaches(out_, rise);
                                float cost = (single ? 0.65f : 1f) + UMath.Max(0f, out_ - 1f) / Run + (out_ < MinRun ? 0.4f : 0f);
                                Add(f, up, single ? LinkKind.Jump : LinkKind.DoubleJump, cost, single ? LinkJump : LinkDouble);
                            }
                            break;
                        }

                        if (top > y + stepUp)
                            break;  // a wall too high to get onto
                        // Across a hole a ledge lower down, a metre above the hole's bottom: jumped to, not fallen.
                        int below = HighestFloor(col, y - WalkDown);
                        if (dropped && below >= 0 && floorY[below] > hole + 1f && y - floorY[below] <= GapDown &&
                            out_ >= 1f && out_ <= gapMax && obstacle <= y + 0.3f && Corridor(fx, fz, d, out_, y + stepUp))
                        {
                            Add(f, below, LinkKind.Jump, 0.4f + out_ / Run + UMath.Sqrt(2f * (y - floorY[below]) / 20f), LinkGap);
                            break;
                        }
                        hole = UMath.Min(hole, below >= 0 ? floorY[below] : float.MinValue);
                        if (!dropped)
                        {
                            dropped = true;
                            int low = HighestFloor(col, y - WalkDown);
                            if (low >= 0 && Corridor(fx, fz, d, out_, y + stepUp))
                                Add(f, low, LinkKind.Drop, out_ / Run + UMath.Sqrt(2f * (y - floorY[low]) / 20f) + 0.15f, LinkDrop);
                        }
                        obstacle = UMath.Max(obstacle, top);
                    }
                }
            }
            linkStart[floorY.Length] = to.Count;
            linkFrom = from.ToArray();
            linkTo = to.ToArray();
            linkKind = kinds.ToArray();
            linkCost = costs.ToArray();
            linkLadder = rungs.ToArray();

            // Reversed, for the fields: by target floor, in order of the forward list.
            revStart = new int[floorY.Length + 1];
            foreach (int g in linkTo)
                revStart[g + 1]++;
            for (int i = 0; i < floorY.Length; i++)
                revStart[i + 1] += revStart[i];
            revLink = new int[linkTo.Length];
            var fill = (int[])revStart.Clone();
            for (int l = 0; l < linkTo.Length; l++)
                revLink[fill[linkTo[l]]++] = l;

            // The body is wider than the line: beside it, as far as the
            // landing, nothing may stand above the top it lands on.
            bool Corridor(float x, float z, int d, float length, float limit)
            {
                float side = radius - 0.05f;
                for (float t = 0.25f; t <= length + 1e-3f; t += 0.25f)
                    for (int sgn = -1; sgn <= 1; sgn += 2)
                    {
                        int col = ColumnAt(x + UX[d] * t - UZ[d] * side * sgn, z + UZ[d] * t + UX[d] * side * sgn);
                        if (col >= 0 && Solid(col, limit, limit + standHeight))
                            return false;
                    }
                return true;
            }

            void Add(int a, int b, LinkKind kind, float cost, int counter, int ladder = -1)
            {
                // Two directions often find the same floor: the cheaper stays.
                for (int i = linkStart[a]; i < to.Count; i++)
                    if (to[i] == b)
                    {
                        if (cost < costs[i])
                        {
                            costs[i] = cost;
                            kinds[i] = kind;
                            rungs[i] = ladder;
                        }
                        return;
                    }
                from.Add(a);
                to.Add(b);
                kinds.Add(kind);
                costs.Add(cost);
                rungs.Add(ladder);
                if (counter == LinkDrop) Drops++;
                else if (counter == LinkJump) Jumps++;
                else if (counter == LinkDouble) DoubleJumps++;
                else if (counter == LinkLadder) LadderLinks++;
                else Gaps++;
            }
        }

        const int LinkDrop = 0, LinkJump = 1, LinkDouble = 2, LinkGap = 3, LinkLadder = 4;

        // ---------- the ladders ----------

        LadderStrip[] strips = Array.Empty<LadderStrip>();
        int[] stripExit;                    // the floor a ladder's top steps onto, -1 for none
        int[][] stripNext;                  // the ladders it meets at a corner of its pillar, with room to change
        // The ladder searches' scratch, made once: only the director's worker searches, bot after bot.
        int[] ladderBack = Array.Empty<int>();
        readonly Queue<int> ladderQueue = new Queue<int>();

        /// <summary>Metres a change round a pillar's corner from one ladder to the next costs (the
        /// climber falls while it goes round; LadderProbe "corners" measures 1.05-1.2).</summary>
        public const float CornerLoss = 1.3f;

        /// <summary>Each ladder's top floor and its neighbours round the pillar's corners: two ladders
        /// at right angles sharing an edge, over a stretch of height long enough to change.</summary>
        void FindLadders(IReadOnlyList<LadderStrip> ladders)
        {
            strips = new LadderStrip[ladders.Count];
            stripExit = new int[ladders.Count];
            stripNext = new int[ladders.Count][];
            ladderBack = new int[ladders.Count];
            ladderQueue.EnsureCapacity(ladders.Count);
            var next = new List<int>();
            for (int l = 0; l < strips.Length; l++)
            {
                LadderStrip s = strips[l] = ladders[l];
                stripExit[l] = -1;
                for (float inside = 0.25f; inside <= 1.01f && stripExit[l] < 0; inside += 0.25f)
                    for (int k = 0; k < 3 && stripExit[l] < 0; k++)
                    {
                        float side = k == 0 ? 0f : k == 1 ? -0.25f : 0.25f;
                        int col = ColumnAt(s.Foot.X - s.Out.X * inside + s.Along.X * side, s.Foot.Z - s.Out.Z * inside + s.Along.Z * side);
                        stripExit[l] = col >= 0 ? Lowest(col, s.Top - 0.3f, s.Top + 0.5f) : -1;
                    }
            }
            for (int a = 0; a < strips.Length; a++)
            {
                next.Clear();
                for (int b = 0; b < strips.Length; b++)
                    if (b != a && CornerOf(a, b, out _, out _))
                        next.Add(b);
                stripNext[a] = next.ToArray();
            }
        }

        /// <summary>The floor a ladder's top steps onto, -1 for none.</summary>
        public int ExitOf(int ladder) => ladder >= 0 && ladder < strips.Length ? stripExit[ladder] : -1;

        /// <summary>Whether a climber on ladder a can change round a corner to ladder b: which way along
        /// a it leaves (+1 or -1) and the feet's height to leave at, high in their shared stretch.</summary>
        public bool CornerOf(int a, int b, out float side, out float height)
        {
            LadderStrip A = strips[a], B = strips[b];
            side = 0f;
            height = 0f;
            if (UMath.Abs(UMath.Dot(A.Out, B.Out)) > 0.1f)
                return false;
            float low = UMath.Max(A.Foot.Y, B.Foot.Y) + CornerLoss, high = UMath.Min(A.Top, B.Top) - 0.8f;
            if (high < low)
                return false;
            for (int i = 0; i < 4; i++)
            {
                float sa = (i & 1) == 0 ? -1f : 1f, sb = (i & 2) == 0 ? -1f : 1f;
                float ex = A.Foot.X + A.Along.X * A.HalfWidth * sa - B.Foot.X - B.Along.X * B.HalfWidth * sb;
                float ez = A.Foot.Z + A.Along.Z * A.HalfWidth * sa - B.Foot.Z - B.Along.Z * B.HalfWidth * sb;
                if (UMath.Abs(ex) < 0.1f && UMath.Abs(ez) < 0.1f)
                {
                    side = sa;
                    height = high;
                    return true;
                }
            }
            return false;
        }

        /// <summary>The ladders from one round the corners to the one whose top steps onto the exit
        /// floor, fewest changes first, the start included; false when none leads there.</summary>
        public bool LadderRoute(int from, int exit, List<int> route)
        {
            route.Clear();
            if (from < 0 || from >= strips.Length || exit < 0)
                return false;
            int[] back = ladderBack;
            Array.Fill(back, -2);
            back[from] = -1;
            Queue<int> queue = ladderQueue;
            queue.Clear();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                int l = queue.Dequeue();
                if (stripExit[l] == exit)
                {
                    for (int k = l; k >= 0; k = back[k])
                        route.Add(k);
                    route.Reverse();
                    return true;
                }
                foreach (int n in stripNext[l])
                    if (back[n] == -2)
                    {
                        back[n] = l;
                        queue.Enqueue(n);
                    }
            }
            return false;
        }

        /// <summary>The top floor nearest the zone along a variant that a climber on a ladder reaches
        /// round the corners, -1 for none.</summary>
        public int BestExit(int from, int variant)
        {
            if (from < 0 || from >= strips.Length)
                return -1;
            float[] t = time[Math.Clamp(variant, 0, Variants)];
            int[] seen = ladderBack;    // -2 unseen, as in LadderRoute
            Array.Fill(seen, -2);
            Queue<int> queue = ladderQueue;
            queue.Clear();
            seen[from] = -1;
            queue.Enqueue(from);
            int best = -1;
            while (queue.Count > 0)
            {
                int l = queue.Dequeue();
                int e = stripExit[l];
                if (e >= 0 && t[e] < float.MaxValue && (best < 0 || t[e] < t[best]))
                    best = e;
                foreach (int n in stripNext[l])
                    if (seen[n] == -2)
                    {
                        seen[n] = l;
                        queue.Enqueue(n);
                    }
            }
            return best;
        }

        /// <summary>The ladder climbs by the floor they start from: in front of a ladder with the body's
        /// middle over its foot (walked into), or a jump away with the wall ahead (caught in the air);
        /// each to every top floor its ladders reach round the corners, at their height in climbing time.</summary>
        Dictionary<int, List<(int Top, int Ladder, LinkKind Kind, float Cost)>> LadderClimbs()
        {
            var climbs = new Dictionary<int, List<(int Top, int Ladder, LinkKind Kind, float Cost)>>();
            var changes = new int[strips.Length];
            var queue = new Queue<int>();
            var entries = new List<(int Floor, LinkKind Kind, float Cost)>();
            for (int l = 0; l < strips.Length; l++)
            {
                LadderStrip s = strips[l];
                entries.Clear();
                // In front: the feet at most a little under the foot, so the body's middle is over it.
                float reach = Math.Clamp(s.HalfWidth - 0.25f, 0.25f, 16f);
                for (float before = 0.3f; before <= 0.91f; before += 0.3f)
                    for (float side = -reach; side <= reach + 1e-3f; side += 0.25f)
                    {
                        int col = ColumnAt(s.Foot.X + s.Out.X * before + s.Along.X * side, s.Foot.Z + s.Out.Z * before + s.Along.Z * side);
                        int f = col >= 0 ? HighestFloor(col, s.Foot.Y + 0.35f) : -1;
                        if (f >= 0 && floorY[f] >= s.Foot.Y - 0.85f && !entries.Exists(e => e.Floor == f))
                            entries.Add((f, LinkKind.Ladder, 0.5f));
                    }
                CatchFloors(s, entries);

                // Round the corners: the fewest changes to every ladder of the pillar.
                Array.Fill(changes, -1);
                changes[l] = 0;
                queue.Enqueue(l);
                while (queue.Count > 0)
                {
                    int a = queue.Dequeue();
                    foreach (int n in stripNext[a])
                        if (changes[n] < 0)
                        {
                            changes[n] = changes[a] + 1;
                            queue.Enqueue(n);
                        }
                }
                foreach (var (f, kind, entry) in entries)
                {
                    float start = UMath.Clamp(floorY[f] + 0.5f, s.Foot.Y, s.Top);
                    for (int e = 0; e < strips.Length; e++)
                    {
                        int top = changes[e] >= 0 ? stripExit[e] : -1;
                        // Short ladders lead from one block onto the next: any rise is a way, from the foot a step's more.
                        if (top < 0 || floorY[top] - floorY[f] < (kind == LinkKind.LadderJump ? 0.2f : 0.5f))
                            continue;
                        float metres = UMath.Abs(floorY[top] - start) + changes[e] * CornerLoss;
                        float cost = entry + metres / climbSpeed + changes[e] * 0.6f;
                        if (!climbs.TryGetValue(f, out var list))
                            climbs[f] = list = new List<(int Top, int Ladder, LinkKind Kind, float Cost)>();
                        int at = list.FindIndex(c => c.Top == top);
                        if (at < 0)
                            list.Add((top, l, kind, cost));
                        else if (cost < list[at].Cost)
                            list[at] = (top, l, kind, cost);
                    }
                }
            }
            return climbs;
        }

        /// <summary>Floors a jump away from a ladder's face (0.75 to 3.5 m, the wall at most 53° off
        /// straight ahead, nothing solid on the way) whose jump or double jump meets the ladder.</summary>
        void CatchFloors(in LadderStrip s, List<(int Floor, LinkKind Kind, float Cost)> entries)
        {
            float qx = s.Foot.X + s.Out.X * (radius + 0.05f), qz = s.Foot.Z + s.Out.Z * (radius + 0.05f);
            int r = (int)MathF.Ceiling(3.5f / cell);
            int cx = (int)MathF.Floor((qx - x0) / cell), cz = (int)MathF.Floor((qz - z0) / cell);
            for (int iz = cz - r; iz <= cz + r; iz++)
                for (int ix = cx - r; ix <= cx + r; ix++)
                {
                    if (ix < 0 || iz < 0 || ix >= nx || iz >= nz)
                        continue;
                    int c = iz * nx + ix;
                    float dx = qx - CentreX(c), dz = qz - CentreZ(c);
                    float d = UMath.Sqrt(dx * dx + dz * dz);
                    if (d < 0.75f || d > 3.5f || -(dx * s.Out.X + dz * s.Out.Z) / d < 0.6f)
                        continue;
                    for (int f = floorStart[c]; f < floorStart[c + 1]; f++)
                    {
                        float y = floorY[f];
                        // The feet must come up to where the body's middle is over the foot, and not
                        // sail over the top; jumping down onto it is fine.
                        float need = s.Foot.Y - 0.9f + 0.2f - y;
                        if (need > doubleUp - 0.2f || y > s.Top + 0.7f || entries.Exists(e => e.Floor == f))
                            continue;
                        bool clear = true;
                        for (float t = 0.25f; t < d - 0.4f && clear; t += 0.25f)
                        {
                            int col = ColumnAt(CentreX(c) + dx / d * t, CentreZ(c) + dz / d * t);
                            clear = col < 0 || !Solid(col, y + 0.2f, y + standHeight + UMath.Max(0f, need));
                        }
                        if (clear)
                            entries.Add((f, LinkKind.LadderJump, 0.6f + d / Run + (need > jumpUp - 0.3f ? 0.4f : 0f)));
                    }
                }
        }

        // The lowest floor of a column between two heights; -1 for none.
        int Lowest(int col, float above, float upTo)
        {
            for (int f = floorStart[col + 1] - 1; f >= floorStart[col]; f--)
                if (floorY[f] > above && floorY[f] <= upTo)
                    return f;
            return -1;
        }

        int HighestFloor(int col, float under)
        {
            for (int f = floorStart[col]; f < floorStart[col + 1]; f++)
                if (floorY[f] < under)
                    return f;
            return -1;
        }

        // ---------- the fields ----------

        // A variant's cost: dearer the further a floor lies round the zone
        // from the variant's side (not near the zone, where all ways meet),
        // and a little noise for lines of its own.
        float Factor(int v, int f) => v == 0 ? 1f : factor[v][f];

        float FactorOf(int v, int f)
        {
            float px = CentreX(floorCol[f]), pz = CentreZ(floorCol[f]);
            float dx = px - hub.X, dz = pz - hub.Z;
            float r = UMath.Sqrt(dx * dx + dz * dz);
            float off = MathF.IEEERemainder((float)DetMath.Atan2(dz, dx) - side[v], 2f * MathF.PI) * (180f / MathF.PI) / SideWidth;
            float near = UMath.Clamp((r - 10f) / 20f, 0f, 1f);
            float away = SideAmp * UMath.Min(1f, off * off) * near * near * (3f - 2f * near);

            float x = px / NoiseScale, z = pz / NoiseScale;
            int ix = (int)MathF.Floor(x), iz = (int)MathF.Floor(z);
            float u = x - ix, w = z - iz;
            u = u * u * (3f - 2f * u);
            w = w * w * (3f - 2f * w);
            uint s = noiseSeed[v];
            float a = UMath.Lerp(Lattice(s, ix, iz), Lattice(s, ix + 1, iz), u);
            float b = UMath.Lerp(Lattice(s, ix, iz + 1), Lattice(s, ix + 1, iz + 1), u);
            return 1f + away + NoiseAmp * UMath.Lerp(a, b, w);
        }

        static float Lattice(uint seed, int x, int z)
            => (Mix(seed ^ (uint)x * 73856093u ^ (uint)z * 19349663u) >> 8) * (1f / 16777216f);

        static uint Mix(uint h)
        {
            h ^= h >> 16;
            h *= 0x7feb352du;
            h ^= h >> 15;
            h *= 0x846ca68bu;
            h ^= h >> 16;
            return h;
        }

        // Dijkstra backwards from every floor in the zone. The variants'
        // sides fan out from the start's bearing, turned a little by the seed.
        void Fields(HillMatch zone, int variants, int seed, Vector3 start)
        {
            time = new float[variants + 1][];
            factor = new float[variants + 1][];
            nextFloor = new int[variants + 1][];
            nextCost = new float[variants + 1][];
            noiseSeed = new uint[variants + 1];
            side = new float[variants + 1];
            hub = zone?.Center ?? Vector3.Zero;
            float bearing = (float)DetMath.Atan2(start.Z - hub.Z, start.X - hub.X);
            for (int v = 0; v <= variants; v++)
            {
                noiseSeed[v] = Mix((uint)seed * 2654435761u + (uint)v * 40503u + 1u);
                float fan = variants > 1 ? (v - 1) / (float)(variants - 1) * 2f - 1f : 0f;
                float jitter = ((Mix(noiseSeed[v]) >> 8) * (1f / 16777216f) - 0.5f) * 0.3f;
                side[v] = bearing + (fan * Spread * (MathF.PI / 180f)) + jitter;
                if (v > 0)
                {
                    float[] k = factor[v] = new float[floorY.Length];
                    for (int f = 0; f < floorY.Length; f++)
                        k[f] = FactorOf(v, f);
                }
                float[] t = time[v] = new float[floorY.Length];
                Array.Fill(t, float.MaxValue);
                if (zone == null)
                    continue;
                heap.Clear();
                // Only floors a bot still stands inside on when it stops short of the middle (BotBrain arrives
                // within 0.4 m); else, for a zone too thin for that, every floor whose middle is in it.
                for (int pass = 0; pass < 2 && heap.Count == 0; pass++)
                    for (int f = 0; f < floorY.Length; f++)
                        if (pass == 0 ? Deep(zone, Centre(f)) : zone.Contains(Centre(f)))
                        {
                            t[f] = 0f;
                            heap.Push(0f, f);
                        }
                while (heap.Count > 0)
                {
                    heap.Pop(out float at, out int g);
                    if (at > t[g])
                        continue;
                    int col = floorCol[g];
                    for (int d = 0; d < 8; d++)
                    {
                        int back = Neighbour(col, d ^ 1);
                        if (back < 0)
                            continue;
                        for (int p = floorStart[back]; p < floorStart[back + 1]; p++)
                            if (walkTo[p * 8 + d] == g)
                                Relax(t, p, at + walkCost[p * 8 + d] * Factor(v, p));
                    }
                    for (int r = revStart[g]; r < revStart[g + 1]; r++)
                    {
                        int l = revLink[r];
                        Relax(t, linkFrom[l], at + linkCost[l] * Factor(v, linkFrom[l]));
                    }
                }
            }
        }

        void Relax(float[] t, int p, float value)
        {
            if (value < t[p])
            {
                t[p] = value;
                heap.Push(value, p);
            }
        }

        /// <summary>Where a body stands on the floor, its centre half a body above.</summary>
        Vector3 Centre(int f) => new Vector3(CentreX(floorCol[f]), floorY[f] + standHeight * 0.5f, CentreZ(floorCol[f]));

        const float ZoneMargin = 0.45f;

        static bool Deep(HillMatch zone, Vector3 c)
            => zone.Contains(c) && zone.Contains(new Vector3(c.X + ZoneMargin, c.Y, c.Z)) && zone.Contains(new Vector3(c.X - ZoneMargin, c.Y, c.Z)) &&
               zone.Contains(new Vector3(c.X, c.Y, c.Z + ZoneMargin)) && zone.Contains(new Vector3(c.X, c.Y, c.Z - ZoneMargin));

        Vector3 FeetOn(int f) => new Vector3(CentreX(floorCol[f]), floorY[f], CentreZ(floorCol[f]));

        // ---------- queries ----------

        /// <summary>The floor under the feet, else the nearest within 1,5 m aside and 3 m
        /// up or down. Feet level with a floor the body reaches over win: a body on the
        /// lip of a step stands on the step, even with its centre already over the column
        /// below.</summary>
        public int FloorAt(Vector3 feet)
        {
            int col = ColumnAt(feet.X, feet.Z);
            int level = col >= 0 ? FloorIn(col, feet.Y, Level, Level) : -1;
            if (level >= 0)
                return level;
            level = LevelBeside(feet);
            if (level >= 0)
                return level;
            if (col >= 0)
            {
                int f = FloorIn(col, feet.Y, 0.8f, 1.2f);
                if (f >= 0)
                    return f;
            }
            int best = -1;
            float bestD = float.MaxValue;
            int r = (int)MathF.Ceiling(1.5f / cell);
            int cx = (int)MathF.Floor((feet.X - x0) / cell), cz = (int)MathF.Floor((feet.Z - z0) / cell);
            for (int iz = cz - r; iz <= cz + r; iz++)
                for (int ix = cx - r; ix <= cx + r; ix++)
                {
                    if (ix < 0 || iz < 0 || ix >= nx || iz >= nz)
                        continue;
                    int c = iz * nx + ix;
                    for (int f = floorStart[c]; f < floorStart[c + 1]; f++)
                    {
                        float dy = floorY[f] - feet.Y;
                        if (dy > 3f || dy < -3f)
                            continue;
                        float dx = CentreX(c) - feet.X, dz = CentreZ(c) - feet.Z;
                        float dd = dx * dx + dz * dz + dy * dy * 0.25f;
                        if (dd < bestD && dx * dx + dz * dz <= 2.25f)
                        {
                            bestD = dd;
                            best = f;
                        }
                    }
                }
            return best;
        }

        // Feet this close to a floor's height stand on it.
        const float Level = 0.25f;

        // A floor at the feet's height in a neighbouring column that the body
        // reaches over, the closest aside; -1 for none.
        int LevelBeside(Vector3 feet)
        {
            int best = -1;
            float bestD = float.MaxValue;
            float reach = radius + cell * 0.5f;
            int cx = (int)MathF.Floor((feet.X - x0) / cell), cz = (int)MathF.Floor((feet.Z - z0) / cell);
            for (int iz = cz - 1; iz <= cz + 1; iz++)
                for (int ix = cx - 1; ix <= cx + 1; ix++)
                {
                    if (ix < 0 || iz < 0 || ix >= nx || iz >= nz)
                        continue;
                    int c = iz * nx + ix;
                    int f = FloorIn(c, feet.Y, Level, Level);
                    if (f < 0)
                        continue;
                    float dx = UMath.Max(UMath.Abs(CentreX(c) - feet.X) - cell * 0.5f, 0f);
                    float dz = UMath.Max(UMath.Abs(CentreZ(c) - feet.Z) - cell * 0.5f, 0f);
                    float d = dx * dx + dz * dz;
                    if (d < bestD && d <= (reach - cell * 0.5f) * (reach - cell * 0.5f))
                    {
                        bestD = d;
                        best = f;
                    }
                }
            return best;
        }

        public bool Nearest(Vector3 feet, out Vector3 onGrid)
        {
            int f = FloorAt(feet);
            onGrid = f >= 0 ? FeetOn(f) : feet;
            return f >= 0;
        }

        /// <summary>The seconds to the zone along a variant, MaxValue where it cannot be reached.</summary>
        public float TimeToZone(Vector3 feet, int variant)
        {
            int f = FloorAt(feet);
            return f < 0 ? float.MaxValue : time[Math.Clamp(variant, 0, Variants)][f];
        }

        /// <summary>The plain seconds to the zone from a floor index; MaxValue where it cannot be reached.</summary>
        public float TimeOf(int floor) => floor < 0 ? float.MaxValue : time[0][floor];

        /// <summary>Where a fall of over a metre is nearest, level only; false when none within the radius.</summary>
        public bool NearestEdge(Vector3 feet, float radius, out Vector3 edge, out float distance)
        {
            edge = Vector3.Zero;
            distance = radius;
            bool found = false;
            int r = (int)MathF.Ceiling(radius / cell);
            int cx = (int)MathF.Floor((feet.X - x0) / cell), cz = (int)MathF.Floor((feet.Z - z0) / cell);
            for (int iz = cz - r; iz <= cz + r; iz++)
                for (int ix = cx - r; ix <= cx + r; ix++)
                {
                    if (ix < 0 || iz < 0 || ix >= nx || iz >= nz)
                        continue;
                    int c = iz * nx + ix;
                    int f = FloorIn(c, feet.Y, 0.6f, 0.6f);
                    if (f < 0 || edges[f] == 0)
                        continue;
                    for (int d = 0; d < 4; d++)
                    {
                        if ((edges[f] & (1 << d)) == 0)
                            continue;
                        float ex = CentreX(c) + DX[d] * cell * 0.5f, ez = CentreZ(c) + DZ[d] * cell * 0.5f;
                        float dx = ex - feet.X, dz = ez - feet.Z;
                        float dist = UMath.Sqrt(dx * dx + dz * dz);
                        if (dist < distance)
                        {
                            distance = dist;
                            edge = new Vector3(ex, floorY[f], ez);
                            found = true;
                        }
                    }
                }
            return found;
        }

        // Every move out of a floor: walks first (as directions 0-7), then links.
        int MoveCount(int f) => 8 + linkStart[f + 1] - linkStart[f];

        int Move(int f, int i, out float cost, out LinkKind kind)
        {
            if (i < 8)
            {
                kind = LinkKind.None;
                cost = walkCost[f * 8 + i];
                return walkTo[f * 8 + i];
            }
            int l = linkStart[f] + i - 8;
            kind = linkKind[l];
            cost = linkCost[l];
            return linkTo[l];
        }

        // The ladder of a floor's move, -1 for a walk or any other link.
        int LadderOf(int f, int i) => i < 8 ? -1 : linkLadder[linkStart[f] + i - 8];

        static float ExtraOf(Memory m, int f) => m != null ? m.Extra[f] : 0f;

        static float PenaltyOf(Memory m, int f, int g)
            => m != null && m.Punished[f] && m.Penalty.TryGetValue((long)f << 32 | (uint)g, out float p) ? p : 0f;

        // A variant's next floors, none known yet (-2). Build makes them all, so a round never allocates.
        void EnsureNext(int v)
        {
            if (nextFloor[v] != null)
                return;
            nextFloor[v] = new int[floorY.Length];
            nextCost[v] = new float[floorY.Length];
            Array.Fill(nextFloor[v], -2);
        }

        /// <summary>Gives a bot's memory its tables now, at load, instead of the first time it plans.</summary>
        public void Prepare(Memory m) => Size(m);

        // A bot's memory gets its tables the first time this grid uses it.
        void Size(Memory m)
        {
            m.Extra ??= new float[floorY.Length];
            m.Punished ??= new bool[floorY.Length];
        }

        // The next floor down a variant's plain field: the cheapest move plus
        // the time left from there, always strictly closer.
        int Next(int f, int v, out float plain)
        {
            float[] t = time[v];
            int best = -1;
            float bestScore = float.MaxValue;
            plain = 0f;
            float factor = Factor(v, f);
            for (int i = 0, n = MoveCount(f); i < n; i++)
            {
                int g = Move(f, i, out float cost, out _);
                if (g < 0 || t[g] >= t[f])
                    continue;
                float score = cost * factor + t[g];
                if (score < bestScore)
                {
                    bestScore = score;
                    best = g;
                    plain = cost;
                }
            }
            return best;
        }

        /// <summary>A move that went wrong costs this bot that much more from now on, and
        /// so does every move like it: from a floor beside its start to one beside its
        /// end. Cells are finer than a body, and a jump that does not fit fails from the
        /// next cell just the same.</summary>
        public void Punish(int f, int g, float seconds, Memory m)
        {
            if (f < 0 || g < 0)
                return;
            Size(m);
            int col = floorCol[f], cx = col % nx, cz = col / nx;
            float gx = CentreX(floorCol[g]), gz = CentreZ(floorCol[g]);
            for (int iz = cz - 1; iz <= cz + 1; iz++)
                for (int ix = cx - 1; ix <= cx + 1; ix++)
                {
                    if (ix < 0 || iz < 0 || ix >= nx || iz >= nz)
                        continue;
                    int c = iz * nx + ix;
                    for (int f2 = floorStart[c]; f2 < floorStart[c + 1]; f2++)
                    {
                        if (UMath.Abs(floorY[f2] - floorY[f]) > Alike)
                            continue;
                        for (int i = 0, n = MoveCount(f2); i < n; i++)
                        {
                            int g2 = Move(f2, i, out _, out _);
                            if (g2 < 0 || UMath.Abs(floorY[g2] - floorY[g]) > Alike)
                                continue;
                            float dx = CentreX(floorCol[g2]) - gx, dz = CentreZ(floorCol[g2]) - gz;
                            if (dx * dx + dz * dz > AlikeReach * AlikeReach)
                                continue;
                            long key = (long)f2 << 32 | (uint)g2;
                            m.Penalty[key] = PenaltyOf(m, f2, g2) + seconds;
                            m.Punished[f2] = true;
                        }
                    }
                }
        }

        // How close a move's ends must be to count as the same move.
        const float Alike = 0.5f;
        const float AlikeReach = 0.75f;

        /// <summary>A floor where the bot got nowhere counts as that much further from the zone.</summary>
        public void Stuck(Vector3 feet, float seconds, Memory m)
        {
            int f = FloorAt(feet);
            Size(m);
            if (f >= 0)
                m.Learn(f, ExtraOf(m, f) + seconds);
        }

        public bool SameFloor(Vector3 feet, int floor) => floor >= 0 && FloorAt(feet) == floor;

        /// <summary>The seconds a route variant really takes from the feet to the zone,
        /// in plain costs, against the best there is; false when no way leads
        /// up.</summary>
        public bool RouteTime(Vector3 feet, int variant, out float seconds, out float best)
        {
            seconds = best = float.MaxValue;
            int f = FloorAt(feet);
            if (f < 0 || time[0][f] == float.MaxValue)
                return false;
            best = time[0][f];
            int v = Math.Clamp(variant, 0, Variants);
            float sum = 0f;
            EnsureNext(v);
            int[] next = nextFloor[v];
            float[] nextPlain = nextCost[v];
            for (int k = 0; k < 100000 && time[v][f] > 0f; k++)
            {
                if (next[f] == -2)
                    next[f] = Next(f, v, out nextPlain[f]);
                float plain = nextPlain[f];
                f = next[f];
                if (f < 0)
                    return false;
                sum += plain;
            }
            seconds = sum;
            return true;
        }

        /// <summary>The way from the feet towards the zone by real-time adaptive A* (RTAA*): A* over
        /// at most budget floors, estimate = the variant's field plus the bot's lessons, its penalties
        /// on the moves. It leads to the best floor reached; every floor looked at learns its real
        /// distance.</summary>
        public bool PlanToZone(Vector3 feet, int variant, Memory memory, int budget, List<Corner> corners)
        {
            corners.Clear();
            int start = FloorAt(feet);
            int v = Math.Clamp(variant, 0, Variants);
            float[] t = time[v];
            if (start < 0 || t[start] == float.MaxValue)
                return false;
            EnsureSearch();
            if (memory != null)
                Size(memory);
            generation++;
            float H(int f) => t[f] + ExtraOf(memory, f);

            heap.Clear();
            closed.Clear();
            gScore[start] = 0f;
            parent[start] = -1;
            stamp[start] = generation;
            heap.Push(H(start), start);
            int best = start;
            float bestF = H(start);
            while (heap.Count > 0)
            {
                heap.Pop(out float key, out int f);
                if (shut[f] == generation || key > gScore[f] + H(f) + 1e-4f)
                    continue;
                best = f;
                bestF = key;
                if (t[f] == 0f || closed.Count >= budget)
                    break;
                shut[f] = generation;
                closed.Add(f);
                float factor = Factor(v, f);
                for (int i = 0, n = MoveCount(f); i < n; i++)
                {
                    int g = Move(f, i, out float cost, out _);
                    if (g < 0 || t[g] == float.MaxValue || shut[g] == generation)
                        continue;
                    float score = gScore[f] + cost * factor + PenaltyOf(memory, f, g);
                    if (stamp[g] == generation && score >= gScore[g])
                        continue;
                    stamp[g] = generation;
                    gScore[g] = score;
                    parent[g] = f;
                    heap.Push(score + H(g), g);
                }
            }

            // RTAA*: what the search saw lifts its floors to the best estimate it found.
            if (memory != null)
                foreach (int f in closed)
                {
                    float lifted = bestF - gScore[f];
                    if (lifted > H(f) + 0.01f)
                        memory.Learn(f, lifted - t[f]);
                }

            chain.Clear();
            for (int f = best; f >= 0; f = parent[f])
                chain.Add(f);
            chain.Reverse();
            KindsOfChain();
            ToCorners(feet, null, corners);
            return true;
        }

        void EnsureSearch()
        {
            if (gScore != null)
                return;
            gScore = new float[floorY.Length];
            parent = new int[floorY.Length];
            stamp = new int[floorY.Length];
            shut = new int[floorY.Length];
        }

        /// <summary>
        /// A* from the feet to the goal over at most maxNodes floors; a goal
        /// out of reach gives the way to the floor closest to it.
        /// </summary>
        public bool Plan(Vector3 feet, Vector3 goal, int maxNodes, List<Corner> corners)
        {
            corners.Clear();
            int start = FloorAt(feet), end = FloorAt(goal);
            if (start < 0 || end < 0)
                return false;
            EnsureSearch();
            generation++;
            Vector3 target = FeetOn(end);
            // Level distance at the cost speed: no move is cheaper, so A* stays exact.
            float H(int f)
            {
                float dx = CentreX(floorCol[f]) - target.X, dz = CentreZ(floorCol[f]) - target.Z;
                return UMath.Sqrt(dx * dx + dz * dz) / Run;
            }

            heap.Clear();
            gScore[start] = 0f;
            parent[start] = -1;
            stamp[start] = generation;
            heap.Push(H(start), start);
            int closest = start, expanded = 0;
            float closestH = H(start);
            while (heap.Count > 0 && expanded < maxNodes)
            {
                heap.Pop(out float key, out int f);
                if (key - H(f) > gScore[f] + 1e-4f)
                    continue;
                expanded++;
                float h = H(f);
                if (h < closestH)
                {
                    closestH = h;
                    closest = f;
                }
                if (f == end)
                    break;
                for (int i = 0, n = MoveCount(f); i < n; i++)
                {
                    int g = Move(f, i, out float cost, out _);
                    if (g < 0)
                        continue;
                    float score = gScore[f] + cost;
                    if (stamp[g] == generation && score >= gScore[g])
                        continue;
                    stamp[g] = generation;
                    gScore[g] = score;
                    parent[g] = f;
                    heap.Push(score + H(g), g);
                }
            }

            int last = stamp[end] == generation ? end : closest;
            chain.Clear();
            for (int f = last; f >= 0; f = parent[f])
                chain.Add(f);
            chain.Reverse();
            KindsOfChain();
            ToCorners(feet, last == end ? goal : null, corners);
            return true;
        }

        void KindsOfChain()
        {
            chainKind.Clear();
            chainLadder.Clear();
            for (int i = 0; i + 1 < chain.Count; i++)
            {
                chainKind.Add(KindBetween(chain[i], chain[i + 1], out int ladder));
                chainLadder.Add(ladder);
            }
            chainKind.Add(LinkKind.None);
            chainLadder.Add(-1);
        }

        LinkKind KindBetween(int f, int g, out int ladder)
        {
            LinkKind best = LinkKind.None;
            float bestCost = float.MaxValue;
            ladder = -1;
            for (int i = 0, n = MoveCount(f); i < n; i++)
                if (Move(f, i, out float cost, out LinkKind k) == g && cost < bestCost)
                {
                    bestCost = cost;
                    best = k;
                    ladder = LadderOf(f, i);
                }
            return best;
        }

        // The chain as corners: straight walks merged, each link starting at its
        // own corner and landing on one; a goal on the last floor ends there.
        void ToCorners(Vector3 feet, Vector3? goal, List<Corner> corners)
        {
            corners.Add(new Corner { Position = feet, Floor = -1 });
            for (int i = 0; i < chain.Count; i++)
            {
                int f = chain[i];
                Vector3 p = FeetOn(f);
                if (i + 1 == chain.Count && goal.HasValue && ColumnAt(goal.Value.X, goal.Value.Z) == floorCol[f])
                    p = new Vector3(goal.Value.X, floorY[f], goal.Value.Z);

                // The corner before goes when a walk passes straight through it.
                bool through = i >= 1 && i + 1 < chain.Count && chainKind[i - 1] == LinkKind.None &&
                               chainKind[i] == LinkKind.None && (i == 1 || chainKind[i - 2] == LinkKind.None) &&
                               Step(chain[i - 1], f) == Step(f, chain[i + 1]);
                if (through && corners.Count > 1)
                    corners[^1] = new Corner { Position = p, Floor = f };
                else
                    corners.Add(new Corner { Position = p, Link = chainKind[i], Floor = f, Ladder = chainLadder[i] });
            }
        }

        int Step(int f, int g)
            => (floorCol[g] % nx - floorCol[f] % nx) * 4096 + floorCol[g] / nx - floorCol[f] / nx;

        /// <summary>A binary heap of floors by key, ties by floor index, so all runs pop alike.</summary>
        sealed class Heap
        {
            float[] keys = new float[1024];
            int[] ids = new int[1024];

            public int Count { get; private set; }

            public void Clear() => Count = 0;

            bool Less(int a, int b) => keys[a] < keys[b] || keys[a] == keys[b] && ids[a] < ids[b];

            void Swap(int a, int b)
            {
                (keys[a], keys[b]) = (keys[b], keys[a]);
                (ids[a], ids[b]) = (ids[b], ids[a]);
            }

            public void Push(float key, int id)
            {
                if (Count == keys.Length)
                {
                    Array.Resize(ref keys, Count * 2);
                    Array.Resize(ref ids, Count * 2);
                }
                int i = Count++;
                keys[i] = key;
                ids[i] = id;
                while (i > 0)
                {
                    int up = (i - 1) / 2;
                    if (!Less(i, up))
                        break;
                    Swap(i, up);
                    i = up;
                }
            }

            public void Pop(out float key, out int id)
            {
                key = keys[0];
                id = ids[0];
                Count--;
                keys[0] = keys[Count];
                ids[0] = ids[Count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < Count && Less(l, m))
                        m = l;
                    if (r < Count && Less(r, m))
                        m = r;
                    if (m == i)
                        break;
                    Swap(i, m);
                    i = m;
                }
            }
        }
    }
}
