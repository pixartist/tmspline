using System.Numerics;
using TmSpline.Core.Model;

namespace TmSpline.Core.Geometry;

/// <summary>
/// The land meshed to the roads instead of cut by them. The land with its roads is one field (negative in the solid).
/// Its surface is meshed by Delaunay refinement (ConformLib) with every road edge piece (ring vertex to ring vertex)
/// given as a protected curve, so the land's border along a road is made of the road's own vertices: no intersection
/// is computed and nothing has to be repaired afterwards.
/// <list type="bullet">
/// <item>The ground is shifted to pass through the roads' edges: at an edge by as much as the edge lies over or under
/// it, less with distance, none Shoulder metres away. That is the same for a road lying flat, banked, on its side or
/// curled into a pipe: the land comes to the edge the way the ground lies there. An edge high over the ground (a
/// bridge) or deep under it (a tunnel) does not shift it.</item>
/// <item>Close under a road the land is drawn up to just under the driving surface (into the road's slab, where it is
/// left out).</item>
/// <item>Free space: the road's own cross-section with a vault over the line from edge to edge, swept along the road
/// (a pipe: its inside). A road bent away from its driven side (a crown, a sausage, a tube driven on its outside) has
/// the driving surface itself pushed out along its normals for a vault, by nothing at its edges: all round a closed
/// tube. Rounded where the vault leaves the hillside, not at the road's edges.</item>
/// <item>A road curled up until its edges meet (a closed pipe, a closed tube) has one edge there, the line between
/// the two (Seam).</item>
/// <item>A road in a shallow cut lies open: beside each edge the land stays under a level verge and a slope rising
/// from it, however steep the ground was (else a blade of land was left standing between the vault and a hillside
/// falling away behind it). Where the cut gets deep the opening closes from above, down to the vault: a tunnel.
/// The cut starts at the road's sides as seen from above: its edges, or where a sausage bulges out over them.
/// What stands beside a road over its side's level in a strip thinner than Thin (a ridge the road runs along, a
/// tunnel's wall with the hillside falling away behind it) goes too.</item>
/// </list>
/// The cross-sections between two rings are taken in the planes between the rings' own (all through the line the two
/// planes meet in), so a point on an edge piece is exactly a corner of its cross-section.
/// </summary>
internal sealed class ConformingTerrain
{
    /// <summary>The land is built this way (TMSPLINE_TERRAIN=boolean: cut by the roads' solids, as before) where the library is there.</summary>
    public static bool Enabled => Environment.GetEnvironmentVariable("TMSPLINE_TERRAIN") != "boolean" && ConformLib.Available;

    private static bool Stats => Environment.GetEnvironmentVariable("TMSPLINE_VOXEL_STATS") == "on";
    private static double Setting(string name, double fallback) =>
        double.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

    // The design's numbers, metres.
    /// <summary>How far from a road's edge the ground is shifted towards it.</summary>
    private const double Shoulder = 12;
    /// <summary>Ground this far under an edge: a bridge (not drawn up), fading in between.</summary>
    private const double FillFrom = 6, FillTo = 10;
    /// <summary>Ground this far over an edge: a tunnel (not drawn down).</summary>
    private const double CutFrom = 6, CutTo = 10;
    /// <summary>Land this close under a road is drawn up to it, fading out to the second.</summary>
    private const double UnderFrom = 2, UnderTo = 4;
    /// <summary>The free space's height over the line from edge to edge: at least this over the driving surface, or half the road's width.</summary>
    private const double VaultLeast = 4.5;
    /// <summary>An open cut: the level verge beside an edge, the slope's rise per metre from there, and the height the opening is closed at when half way to a tunnel.</summary>
    private const double Verge = 0.75, CutSlope = 1.0, CutCeiling = 8;
    /// <summary>How far out the slope goes before it ends in an upright wall.</summary>
    private const double CutReach = 12;
    /// <summary>Land left standing beside an open cut, over the level of the road's edge, is kept where it is at least this thick (level, away from the road).</summary>
    private const double Thin = 5;
    /// <summary>An open road's free space is looked at this far beyond its end, so that the field runs on through the plane it ends at.</summary>
    private const double EndReach = 3;
    /// <summary>Rounding where the vault leaves the hillside.</summary>
    private const double Lip = 1.5;
    /// <summary>Under a road the land lies this far under the driving surface (in the road's slab, not in its face).</summary>
    private const double Dip = 0.25;
    /// <summary>The roads' slab under the driving surface: land in it is not seen and is left out.</summary>
    private const double Slab = 0.5;
    /// <summary>Plan squares the roads' pieces are looked up by.</summary>
    private const double Cell = 4;
    /// <summary>Points across a road's driving surface per ring: a flat one, a curled one; points of the vault.</summary>
    private const int DeckFlat = 9, DeckCurled = 25, VaultFlat = 12, VaultCurled = 24;
    /// <summary>A road curled up until its two edges are this close has one edge there, the line between them (a closed pipe, a closed tube): the land cannot pass between them.</summary>
    private const double Seam = 0.5;
    /// <summary>The land is meshed this far beyond the grid's edge and cut back to it.</summary>
    private const double Rim = 16;

    /// <summary>How far the land's triangles may lie off its surface near the roads and far from them, and the largest they get there (the radius of the ball round one), metres.</summary>
    private static readonly double NearDistance = Setting("TMSPLINE_CONFORM_NEAR", 0.3), FarDistance = Setting("TMSPLINE_CONFORM_FAR", 1.5);
    private static readonly double NearSize = Setting("TMSPLINE_CONFORM_NEAR_SIZE", 12), FarSize = Setting("TMSPLINE_CONFORM_FAR_SIZE", 40);
    /// <summary>How far the simplifier may move the surface afterwards, metres (0: not simplified).</summary>
    private static readonly double SimplifyError = Setting("TMSPLINE_CONFORM_SIMPLIFY", 0.25);

    /// <summary>Lines of a driving surface's cross-section up to this much further from a point than the nearest one have a say in where on the surface the point is, metres.</summary>
    private const double Soft = 0.5;

    private sealed class Run
    {
        public int Count, Deck, Vault;
        public bool Closed;
        /// <summary>Per ring: a point in its plane, the plane's normal (the way along), the ring's right, +1 or -1 so that cross(normal, right) times it is the ring's up.</summary>
        public Vec3d[] O = [], T = [], X = [];
        public double[] Sign = [];
        /// <summary>Per ring the free space's outline in its plane: the driving surface from the left contact to the right (lowered by Dip between them), then the vault back.
        /// The vault of a road that lies flat or bends towards its driven side (a gutter, a pipe) stands over the line from edge to edge. That of a road bent away from it (a
        /// crown, a sausage, a tube driven on its outside) is the driving surface itself pushed out along its own normals, by nothing at the edges: curled past half a turn
        /// such a road bulges out beyond its edges, and a vault over the line between them lay inside it.</summary>
        public Vec3d[][] Outline = [];
        /// <summary>Per ring pair and outline point: how far the next ring's point lies before this ring's plane, and this ring's behind the next's.</summary>
        public double[][] A = [], B = [];
        /// <summary>Per ring: how much the land is drawn to the left and the right edge there (a bridge, a tunnel: 0); how far along the road from its nearer end (a closed road: far).</summary>
        public double[] PullLeft = [], PullRight = [], FromEnd = [];
        /// <summary>Per ring: how open a cut is at the left and the right edge (1: open; 0: a tunnel, or a road not lying level enough for the question).</summary>
        public double[] OpenLeft = [], OpenRight = [];
        /// <summary>Per ring: how level the road lies across, driven on from above (1; 0: on its side, upside down).</summary>
        public double[] Level = [];
        /// <summary>The land's contacts with the road's two edges.</summary>
        public Vec3d[][] Contact = [[], []];
        /// <summary>An open road's driving surface across at its first and its last ring (as the road's mesh ends there, not lowered).</summary>
        public Vec3d[][] Ends = [];
        /// <summary>Per ring: how far along its track, and the driving surface's width. The track's holes as (along, across) boxes.</summary>
        public double[] Distance = [], Width = [];
        public List<(double D0, double D1, double S0, double S1)> Holes = [];
    }

    /// <summary>A straight piece the ground is shifted to: from A along AB (Inv: 1 / AB squared), the ground's field at its two ends.</summary>
    private struct Piece
    {
        public Vec3d A, AB;
        public double Inv, Length, Da, Db;
    }

    /// <summary>A ring pair of a run that may matter in a plan square, between two heights.</summary>
    private readonly record struct Ref(int Run, int K, double Lo, double Hi);

    /// <summary>A point seen in the cross-section of the road it lies in.</summary>
    private struct Section
    {
        /// <summary>Over (+) or under the (lowered) driving surface, to its nearest point; how far that is from the surface's nearer edge (0: it is an edge); where across (0 left to 1 right).</summary>
        public double Over, Inset, Across;
        /// <summary>In the free space's outline; how far from the vault; from the nearer edge; how far along between the two rings.</summary>
        public bool Inside;
        public double Vault, Edge, T;
        /// <summary>Over (+) the line land may not rise over in an open cut (the driving surface, a verge and a slope beside it), and the height over the higher edge; Open: whether those are there.</summary>
        public double Clear, Height;
        public bool Open;
        /// <summary>Beside the road (not over or under it): how far out from the nearer edge, level, and how far over that edge's level; the level way out.</summary>
        public bool Beside;
        public double Out, Rise;
        public Vec3d Outward;
        /// <summary>How far in from the plane an open road ends at (large: not in its first or last ring pair).</summary>
        public double End;
        /// <summary>How much the driving surface's back looks up at its nearest place (1: a roof, -1: a road's underside).</summary>
        public double BackUp;
    }

    private readonly List<Run> runs = [];
    private readonly List<Piece> pieces = [];
    private int[]?[] pieceCells = [];
    private Ref[]?[] slabCells = [];
    private int columns, rows;
    private double x0, z0, x1, z1, bottom;
    private readonly Func<Vector3, float> ground;
    private readonly double margin;

    private ConformingTerrain(Func<Vector3, float> ground, double margin) { this.ground = ground; this.margin = margin; }

    private static double Smooth(double a, double b, double x)
    {
        var t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private double Ground(in Vec3d p) => ground(new Vector3((float)p.X, (float)p.Y, (float)p.Z));

    /// <summary>How much the land is drawn to an edge the ground's field is d at (over it +, under it -).</summary>
    private static double Pull(double d) => d >= 0 ? 1 - Smooth(FillFrom, FillTo, d) : 1 - Smooth(CutFrom, CutTo, -d);

    // ------------------------------------------------------------------------------------------------- the roads

    private void AddRoads(TrackMap map, MeshQuality quality)
    {
        var offPlane = 0.0;
        foreach (var track in map.Tracks)
        {
            track.SyncSegments();
            var whole = TrackSampler.Sample(track, MeshQualities.Sampler(quality));
            if (whole.Count < 3 || track.Segments.Count == 0) continue;
            // (A curled driving surface takes more points across.)
            var curled = whole.Any(r => Math.Abs(r.Curve) > 0.05);
            var deck = curled ? DeckCurled : DeckFlat;
            var vault = curled ? VaultCurled : VaultFlat;
            var count = deck + vault;
            // A road is left out in its gaps: each stretch between them is a road of its own, with two open ends, and
            // the land under a gap is the ground as it lies. (A closed road's stretch after its last gap runs on into
            // the one before its first.)
            var holes = TrackObjects.Holes(track, whole, TrackSampler.SegmentStarts(track)).Select(h => (h.MinD, h.MaxD, h.MinS, h.MaxS)).ToList();
            var stretches = BooleanSeam.SplitAtGaps(track, whole, r => r.Distance);
            if (stretches.Count > 1 && track.Closed && (whole[0].Position - whole[^1].Position).Length < 1e-3
                && stretches[0][0].Distance == whole[0].Distance && stretches[^1][^1].Distance == whole[^1].Distance)
            {
                stretches[^1].AddRange(stretches[0].Skip(1));
                stretches.RemoveAt(0);
            }
            foreach (var rings in stretches)
            {
            var n = rings.Count;
            var run = new Run { Count = n, Deck = deck, Vault = vault, O = new Vec3d[n], T = new Vec3d[n], X = new Vec3d[n], Sign = new double[n], Outline = new Vec3d[n][],
                PullLeft = new double[n], PullRight = new double[n], FromEnd = new double[n], OpenLeft = new double[n], OpenRight = new double[n], Level = new double[n], Contact = [new Vec3d[n], new Vec3d[n]],
                Distance = new double[n], Width = new double[n], Holes = holes };
            var surface = new Vec3d[n][];
            double[] sx = new double[deck], sy = new double[deck];
            for (var k = 0; k < n; k++)
            {
                var r = rings[k];
                var segment = track.Segments[Math.Clamp(r.Segment, 0, track.Segments.Count - 1)];
                Vec3d World(double x, double y) => r.Right * x + r.Up * y;
                var normal = Vec3d.Cross(r.Right, r.Up).Normalized();
                run.Sign[k] = 1;
                if (Vec3d.Dot(normal, r.Tangent) < 0) { normal = -normal; }
                run.Sign[k] = Vec3d.Dot(Vec3d.Cross(normal, r.Right), r.Up) >= 0 ? 1 : -1;
                run.O[k] = r.Position;
                run.Distance[k] = r.Distance;
                run.Width[k] = r.Width;
                run.T[k] = normal;
                run.X[k] = r.Right;
                var left = RoadMeshBuilder.EdgeContact(r, segment, -1);
                var right = RoadMeshBuilder.EdgeContact(r, segment, 1);
                offPlane = Math.Max(offPlane, Math.Max(Math.Abs(Vec3d.Dot(left - r.Position, normal)), Math.Abs(Vec3d.Dot(right - r.Position, normal))));
                // (Into the ring's own plane, should a contact lie off it.)
                left -= normal * Vec3d.Dot(left - r.Position, normal);
                right -= normal * Vec3d.Dot(right - r.Position, normal);
                // (Curled up closed: one edge, between the two.)
                if ((right - left).Length < Seam) left = right = (left + right) * 0.5;
                run.Contact[0][k] = left;
                run.Contact[1][k] = right;
                var outline = run.Outline[k] = new Vec3d[count];
                var real = surface[k] = new Vec3d[deck];
                var normals = new Vec3d[deck];
                for (var d = 0; d < deck; d++)
                {
                    var q = RoadMeshBuilder.SurfaceSample(r, (d / (double)(deck - 1) - 0.5) * r.Width);
                    real[d] = r.Position + World(q.X, q.Y);
                    normals[d] = World(q.NX, q.NY);
                }
                // (The surface's ends are the contacts: the same points, so the fields agree there.)
                real[0] = left;
                real[deck - 1] = right;
                var along = new double[deck];
                for (var d = 1; d < deck; d++) along[d] = along[d - 1] + (real[d] - real[d - 1]).Length;
                for (var d = 0; d < deck; d++)
                    outline[d] = real[d] - normals[d] * (Dip * Smooth(0, 1, Math.Min(along[d], along[deck - 1] - along[d])));
                // The vault: over the line from edge to edge, on the side the surface is driven on.
                Vec3d chord = right - left, middle = (left + right) * 0.5;
                var length = chord.Length;
                var level = 0.0;
                var convex = r.Curve < -1e-6;
                var rise = 0.0;
                var c = default(Vec3d);
                var up = default(Vec3d);
                // (A road curled up closed has no line from edge to edge: its own right instead.)
                c = length >= Seam ? chord / length : r.Right;
                up = Vec3d.Cross(normal, c);
                if (Vec3d.Dot(up, normals[deck / 2]) < 0) up = -up;
                // (How level the road lies across, driven on from above: only then is there a cut to lie open.)
                level = Smooth(0.15, 0.35, Math.Sqrt(Math.Max(0, 1 - c.Y * c.Y))) * Smooth(0.15, 0.4, up.Y);
                for (var d = 0; d < deck; d++) rise = Math.Max(rise, Vec3d.Dot(real[d] - left, up));
                if (convex)
                {
                    // (As high over the surface as the other vault is over a flat road: the two are one shape there.)
                    var height = Math.Max(VaultLeast, length / 2 - rise);
                    for (var v = 0; v < vault; v++)
                    {
                        var cos = Math.Cos(Math.PI * (v + 1) / (vault + 1));
                        var at = (1 + cos) / 2 * (deck - 1);
                        var d = Math.Min((int)at, deck - 2);
                        var out_ = Vec3d.Lerp(normals[d], normals[d + 1], at - d).Normalized();
                        outline[deck + v] = Vec3d.Lerp(real[d], real[d + 1], at - d) + out_ * (height * Math.Sqrt(Math.Sqrt(1 - cos * cos * cos * cos)));
                    }
                }
                else if (length < Seam) { for (var v = 0; v < vault; v++) outline[deck + v] = middle; }   // a closed pipe: its inside
                else
                {
                    var height = Math.Max(VaultLeast + rise, length / 2);
                    for (var v = 0; v < vault; v++)
                    {
                        var angle = Math.PI * (v + 1) / (vault + 1);
                        double cos = Math.Cos(angle), sin = Math.Sin(angle);
                        outline[deck + v] = middle + c * (length / 2 * Math.Sign(cos) * Math.Sqrt(Math.Abs(cos))) + up * (height * Math.Sqrt(sin));
                    }
                }
                double groundLeft = Ground(left), groundRight = Ground(right);
                run.PullLeft[k] = Pull(groundLeft);
                run.PullRight[k] = Pull(groundRight);
                // (How deep the road lies in the ground: at its two sides as seen from above, see Widest.)
                double sideLeft = groundLeft, sideRight = groundRight;
                var sky = new Vec3d(Vec3d.Dot(c, new Vec3d(0, 1, 0)), Vec3d.Dot(up, new Vec3d(0, 1, 0)), 0);
                if (convex && sky.X * sky.X + sky.Y * sky.Y > 0.04)
                {
                    for (var d = 0; d < deck; d++) { sx[d] = Vec3d.Dot(real[d] - left, c); sy[d] = Vec3d.Dot(real[d] - left, up); }
                    var l = Math.Sqrt(sky.X * sky.X + sky.Y * sky.Y);
                    double hx = sky.Y / l, hy = -sky.X / l;
                    if (hx < 0) { hx = -hx; hy = -hy; }
                    var (wl, wlx, wly) = Widest(sx, sy, deck, -hx, -hy);
                    var (wr, wrx, wry) = Widest(sx, sy, deck, hx, hy);
                    if (wl > 0 && wr > wl) sideLeft = Ground(left + c * wlx + up * wly);
                    if (wr < deck - 1 && wr > wl) sideRight = Ground(left + c * wrx + up * wry);
                }
                run.Level[k] = level;
                run.OpenLeft[k] = level * (1 - Smooth(CutFrom, CutTo, -sideLeft));
                run.OpenRight[k] = level * (1 - Smooth(CutFrom, CutTo, -sideRight));
            }
            run.Closed = track.Closed && (run.O[0] - run.O[n - 1]).Length < 1e-3;
            var distance = new double[n];
            for (var k = 1; k < n; k++) distance[k] = distance[k - 1] + (run.O[k] - run.O[k - 1]).Length;
            for (var k = 0; k < n; k++) run.FromEnd[k] = run.Closed ? 1e9 : Math.Min(distance[k], distance[n - 1] - distance[k]);
            run.A = new double[n - 1][];
            run.B = new double[n - 1][];
            for (var k = 0; k + 1 < n; k++)
            {
                run.A[k] = new double[count];
                run.B[k] = new double[count];
                for (var j = 0; j < count; j++)
                {
                    var d = run.Outline[k + 1][j] - run.Outline[k][j];
                    run.A[k][j] = Vec3d.Dot(d, run.T[k]);
                    run.B[k][j] = Vec3d.Dot(d, run.T[k + 1]);
                }
            }
            // What the ground is shifted to: the two edges, and an open road's first and last cross-section.
            void Add(Vec3d a, Vec3d b)
            {
                var ab = b - a;
                if (ab.LengthSquared < 1e-8) return;
                pieces.Add(new Piece { A = a, AB = ab, Inv = 1 / ab.LengthSquared, Length = ab.Length, Da = Ground(a), Db = Ground(b) });
            }
            for (var side = 0; side < 2; side++)
                for (var k = 0; k + 1 < n; k++)
                    if (side == 0 || !OneEdge(run, k)) Add(run.Contact[side][k], run.Contact[side][k + 1]);
            if (!run.Closed)
            {
                foreach (var k in new[] { 0, n - 1 })
                    for (var d = 0; d + 1 < deck; d++) Add(surface[k][d], surface[k][d + 1]);
                run.Ends = [surface[0], surface[n - 1]];
            }
            runs.Add(run);
            }
        }
        if (Stats) Console.WriteLine($"  [conform] contacts off their ring's plane by at most {offPlane:0.######} m");
    }

    /// <summary>Whether a road's two edges are one line from ring k to the next (curled up closed there).</summary>
    private static bool OneEdge(Run run, int k) => run.Contact[0][k] == run.Contact[1][k] && run.Contact[0][k + 1] == run.Contact[1][k + 1];

    /// <summary>The pieces and the ring pairs by plan square: each square holds those that can matter in it.</summary>
    private void Index()
    {
        columns = Math.Max(1, (int)Math.Ceiling((x1 - x0) / Cell));
        rows = Math.Max(1, (int)Math.Ceiling((z1 - z0) / Cell));
        var byPiece = new List<int>?[columns * rows];
        var reach = Shoulder + Cell * 0.75;
        for (var i = 0; i < pieces.Count; i++)
        {
            var s = pieces[i];
            Vec3d a = s.A, b = s.A + s.AB;
            for (var cz = Math.Max(0, (int)Math.Floor((Math.Min(a.Z, b.Z) - reach - z0) / Cell)); cz <= Math.Min(rows - 1, (int)Math.Floor((Math.Max(a.Z, b.Z) + reach - z0) / Cell)); cz++)
                for (var cx = Math.Max(0, (int)Math.Floor((Math.Min(a.X, b.X) - reach - x0) / Cell)); cx <= Math.Min(columns - 1, (int)Math.Floor((Math.Max(a.X, b.X) + reach - x0) / Cell)); cx++)
                {
                    // (By the square's middle against the piece, in plan.)
                    double px = x0 + (cx + 0.5) * Cell - a.X, pz = z0 + (cz + 0.5) * Cell - a.Z, l2 = s.AB.X * s.AB.X + s.AB.Z * s.AB.Z;
                    var h = l2 > 1e-12 ? Math.Clamp((px * s.AB.X + pz * s.AB.Z) / l2, 0, 1) : 0;
                    double dx = px - h * s.AB.X, dz = pz - h * s.AB.Z;
                    if (dx * dx + dz * dz > reach * reach) continue;
                    (byPiece[cz * columns + cx] ??= []).Add(i);
                }
        }
        pieceCells = new int[]?[columns * rows];
        for (var i = 0; i < byPiece.Length; i++) pieceCells[i] = byPiece[i]?.ToArray();

        var bySlab = new List<Ref>?[columns * rows];
        // (As far as a ring pair matters: under the road, and out to where an open cut's slope ends.)
        var grow = Math.Max(UnderTo + margin, Verge + CutReach) + 1.5;
        for (var id = 0; id < runs.Count; id++)
        {
            var run = runs[id];
            for (var k = 0; k + 1 < run.Count; k++)
            {
                double lox = double.MaxValue, hix = double.MinValue, loy = double.MaxValue, hiy = double.MinValue, loz = double.MaxValue, hiz = double.MinValue;
                foreach (var outline in new[] { run.Outline[k], run.Outline[k + 1] })
                    foreach (var q in outline)
                    {
                        lox = Math.Min(lox, q.X); hix = Math.Max(hix, q.X);
                        loy = Math.Min(loy, q.Y); hiy = Math.Max(hiy, q.Y);
                        loz = Math.Min(loz, q.Z); hiz = Math.Max(hiz, q.Z);
                    }
                lox -= grow; hix += grow; loy -= grow; hiy += grow; loz -= grow; hiz += grow;
                var reference = new Ref(id, k, loy, hiy);
                for (var cz = Math.Max(0, (int)Math.Floor((loz - z0) / Cell)); cz <= Math.Min(rows - 1, (int)Math.Floor((hiz - z0) / Cell)); cz++)
                    for (var cx = Math.Max(0, (int)Math.Floor((lox - x0) / Cell)); cx <= Math.Min(columns - 1, (int)Math.Floor((hix - x0) / Cell)); cx++)
                    {
                        // The square's column against the two rings' planes: left out where it lies wholly before the
                        // first or wholly after the second.
                        double most0 = double.MinValue, least1 = double.MaxValue;
                        for (var corner = 0; corner < 8; corner++)
                        {
                            var p = new Vec3d(x0 + (cx + (corner & 1)) * Cell, (corner & 2) == 0 ? loy : hiy, z0 + (cz + ((corner >> 2) & 1)) * Cell);
                            most0 = Math.Max(most0, Vec3d.Dot(p - run.O[k], run.T[k]));
                            least1 = Math.Min(least1, Vec3d.Dot(p - run.O[k + 1], run.T[k + 1]));
                        }
                        if (most0 < (k == 0 && !run.Closed ? -EndReach : 0) || least1 > (k == run.Count - 2 && !run.Closed ? EndReach : 0)) continue;
                        (bySlab[cz * columns + cx] ??= []).Add(reference);
                    }
            }
        }
        slabCells = new Ref[]?[columns * rows];
        for (var i = 0; i < bySlab.Length; i++) slabCells[i] = bySlab[i]?.ToArray();
    }

    private int CellAt(double x, double z)
    {
        int cx = (int)Math.Floor((x - x0) / Cell), cz = (int)Math.Floor((z - z0) / Cell);
        return cx < 0 || cz < 0 || cx >= columns || cz >= rows ? -1 : cz * columns + cx;
    }

    // ------------------------------------------------------------------------------------------------- the field

    /// <summary>A point in the cross-section of a road between rings k and k + 1, if it lies between their planes.</summary>
    private static bool Cross(Run run, int k, in Vec3d p, out Section section)
    {
        section = default;
        double d0 = Vec3d.Dot(p - run.O[k], run.T[k]), d1 = Vec3d.Dot(p - run.O[k + 1], run.T[k + 1]);
        // (Just beyond an open road's end: its end's own cross-section, End metres behind the point.)
        bool before = false, after = false;
        if (d0 < 0) { if (run.Closed || k != 0 || d0 < -EndReach || d1 >= 0) return false; before = true; }
        else if (d1 >= 0) { if (run.Closed || k != run.Count - 2 || d1 > EndReach) return false; after = true; }
        var t = before ? 0 : after ? 1 : d0 / (d0 - d1);
        // The plane through the point between the two rings' planes, and right and up in it.
        var n = (run.T[k] * (1 - t) + run.T[k + 1] * t).Normalized();
        var right = Vec3d.Lerp(run.X[k], run.X[k + 1], t);
        right = (right - n * Vec3d.Dot(right, n)).Normalized();
        var up = Vec3d.Cross(n, right) * run.Sign[k];
        int deck = run.Deck, count = deck + run.Vault;
        Span<double> x = stackalloc double[count], y = stackalloc double[count];
        Vec3d[] from = run.Outline[k], to = run.Outline[k + 1];
        double[] a = run.A[k], b = run.B[k];
        for (var j = 0; j < count; j++)
        {
            // Where the line between the two rings' points passes through that plane.
            var den = a[j] * (1 - t) + b[j] * t;
            var s = den > 1e-12 ? t * b[j] / den : t;
            var q = from[j] + (to[j] - from[j]) * s - p;
            x[j] = Vec3d.Dot(q, right);
            y[j] = Vec3d.Dot(q, up);
        }
        double l = Math.Sqrt(x[0] * x[0] + y[0] * y[0]), r = Math.Sqrt(x[deck - 1] * x[deck - 1] + y[deck - 1] * y[deck - 1]);
        section.Edge = Math.Min(l, r);
        section.T = t;
        section.End = run.Closed ? double.MaxValue : Math.Min(k == 0 ? d0 : double.MaxValue, k == run.Count - 2 ? -d1 : double.MaxValue);   // (beyond the end: under 0)
        double best = double.MaxValue, side = 1;
        // The driving surface: the nearest point of it, and which side of it.
        Span<double> nearest = stackalloc double[deck - 1], along = stackalloc double[deck - 1];
        for (var j = 0; j + 1 < deck; j++)
        {
            double ex = x[j + 1] - x[j], ey = y[j + 1] - y[j], l2 = ex * ex + ey * ey;
            var h = l2 > 1e-18 ? Math.Clamp(-(x[j] * ex + y[j] * ey) / l2, 0, 1) : 0;
            double cx = x[j] + ex * h, cy = y[j] + ey * h, d2 = cx * cx + cy * cy;
            nearest[j] = d2;
            along[j] = h;
            if (d2 >= best) continue;
            best = d2;
            // (The driven side is to the left of the way from the left edge to the right.)
            side = ex * -y[j] - ey * -x[j] >= 0 ? 1 : -1;
        }
        var least = Math.Sqrt(best);
        section.Over = side * least;
        // Where on the surface that is, and which way its back looks there: not of the nearest line alone (behind a
        // surface that bends, the nearest point jumps from line to line, and whatever goes by it would jump with it:
        // flakes of land), but of all the lines about as near, each by how little further off it is.
        {
            double sum = 0, at = 0, inset = 0, backUp = 0;
            var limit = (least + Soft) * (least + Soft);
            for (var j = 0; j + 1 < deck; j++)
            {
                if (nearest[j] >= limit) continue;
                var w = 1 - (Math.Sqrt(nearest[j]) - least) / Soft;
                w *= w;
                double ex = x[j + 1] - x[j], ey = y[j + 1] - y[j], l2 = ex * ex + ey * ey, h = along[j];
                double cx = x[j] + ex * h, cy = y[j] + ey * h;
                sum += w;
                at += w * (j + h);
                if (j + h > 0 && j + h < deck - 1)
                    inset += w * Math.Min(Math.Sqrt((cx - x[0]) * (cx - x[0]) + (cy - y[0]) * (cy - y[0])),
                        Math.Sqrt((cx - x[deck - 1]) * (cx - x[deck - 1]) + (cy - y[deck - 1]) * (cy - y[deck - 1])));
                if (l2 > 1e-18) { var il = 1 / Math.Sqrt(l2); backUp += w * (ey * il * right.Y - ex * il * up.Y); } else backUp -= w * up.Y;
            }
            section.BackUp = backUp / sum;
            section.Across = at / sum / (deck - 1);
            section.Inset = inset / sum;
        }
        // The free space's outline: in it or not (by the crossings of a ray to the right), and how far from the vault.
        var inside = false;
        var vault = double.MaxValue;
        for (int j = 0, i = count - 1; j < count; i = j++)
        {
            if ((y[j] > 0) != (y[i] > 0) && x[j] + (x[i] - x[j]) * (0 - y[j]) / (y[i] - y[j]) > 0) inside = !inside;
            if (j < deck && j > 0) continue;   // the driving surface's own lines
            double ex = x[j] - x[i], ey = y[j] - y[i], l2 = ex * ex + ey * ey;
            var h = l2 > 1e-18 ? Math.Clamp(-(x[i] * ex + y[i] * ey) / l2, 0, 1) : 0;
            double cx = x[i] + ex * h, cy = y[i] + ey * h;
            vault = Math.Min(vault, cx * cx + cy * cy);
        }
        section.Inside = inside;
        section.Vault = Math.Sqrt(vault);
        // The line land may not rise over in an open cut: beside each edge a level verge, then a slope, against the
        // world's up as it lies in this plane.
        double ux = right.Y, uy = up.Y, ul = Math.Sqrt(ux * ux + uy * uy);
        if (ul > 0.2)
        {
            ux /= ul; uy /= ul;
            double hx = uy, hy = -ux;   // level, to the right
            var rightwards = hx * (x[deck - 1] - x[0]) + hy * (y[deck - 1] - y[0]);
            if (Math.Abs(rightwards) < 1e-9 ? hx < 0 : rightwards < 0) { hx = -hx; hy = -hy; }
            // The road's two sides as seen from above: its edges, or where it is widest (Widest).
            var (wl, wlx, wly) = Widest(x, y, deck, -hx, -hy);
            var (wr, wrx, wry) = Widest(x, y, deck, hx, hy);
            if (wr <= wl) { wl = 0; wlx = x[0]; wly = y[0]; wr = deck - 1; wrx = x[deck - 1]; wry = y[deck - 1]; }
            // (On each side: from far up the cut's wall down its slope, along its verge to the road's side and on to
            // the driving surface's next point. Between the two sides the driving surface itself.)
            const double far = 200;
            Span<double> lx = stackalloc double[5], ly = stackalloc double[5];
            lx[3] = wlx; ly[3] = wly; lx[4] = x[wl + 1]; ly[4] = y[wl + 1];
            lx[2] = wlx - hx * Verge; ly[2] = wly - hy * Verge;
            lx[1] = lx[2] - hx * CutReach + ux * CutReach * CutSlope; ly[1] = ly[2] - hy * CutReach + uy * CutReach * CutSlope;
            lx[0] = lx[1] + ux * far; ly[0] = ly[1] + uy * far;
            var leftSide = Signed(lx, ly);
            lx[0] = x[wr - 1]; ly[0] = y[wr - 1]; lx[1] = wrx; ly[1] = wry;
            lx[2] = lx[1] + hx * Verge; ly[2] = ly[1] + hy * Verge;
            lx[3] = lx[2] + hx * CutReach + ux * CutReach * CutSlope; ly[3] = ly[2] + hy * CutReach + uy * CutReach * CutSlope;
            lx[4] = lx[3] + ux * far; ly[4] = ly[3] + uy * far;
            var rightSide = Signed(lx, ly);
            var nearer = Math.Abs(leftSide) <= Math.Abs(rightSide) ? leftSide : rightSide;
            if (wl == 0 && wr == deck - 1) section.Clear = Math.Abs(nearer) <= Math.Abs(section.Over) + 1e-12 ? nearer : section.Over;
            else
            {
                // A road bulging out over its edges: the whole line as one, with only the part of the driving surface
                // between the two sides (what is tucked in under them is not seen from above, and all the land under it
                // would count as lying over the road).
                Span<double> wx = stackalloc double[deck + 8], wy = stackalloc double[deck + 8];
                var m = 0;
                wx[m] = wlx - hx * (Verge + CutReach) + ux * (CutReach * CutSlope + far); wy[m++] = wly - hy * (Verge + CutReach) + uy * (CutReach * CutSlope + far);
                wx[m] = wlx - hx * (Verge + CutReach) + ux * CutReach * CutSlope; wy[m++] = wly - hy * (Verge + CutReach) + uy * CutReach * CutSlope;
                wx[m] = wlx - hx * Verge; wy[m++] = wly - hy * Verge;
                wx[m] = wlx; wy[m++] = wly;
                for (var j = wl + 1; j < wr; j++) { wx[m] = x[j]; wy[m++] = y[j]; }
                wx[m] = wrx; wy[m++] = wry;
                wx[m] = wrx + hx * Verge; wy[m++] = wry + hy * Verge;
                wx[m] = wrx + hx * (Verge + CutReach) + ux * CutReach * CutSlope; wy[m++] = wry + hy * (Verge + CutReach) + uy * CutReach * CutSlope;
                wx[m] = wrx + hx * (Verge + CutReach) + ux * (CutReach * CutSlope + far); wy[m++] = wry + hy * (Verge + CutReach) + uy * (CutReach * CutSlope + far);
                section.Clear = Signed(wx[..m], wy[..m]);
            }
            section.Height = -Math.Max(ux * wlx + uy * wly, ux * wrx + uy * wry);
            section.Open = true;
            double outLeft = wlx * hx + wly * hy, outRight = -(wrx * hx + wry * hy);
            if (outLeft > 0) { section.Beside = true; section.Out = outLeft; section.Rise = -(ux * wlx + uy * wly); section.Outward = -(right * hx + up * hy); }
            else if (outRight > 0) { section.Beside = true; section.Out = outRight; section.Rise = -(ux * wrx + uy * wry); section.Outward = right * hx + up * hy; }
        }
        return true;
    }

    /// <summary>
    /// The side of a driving surface's cross-section (its points from the left edge to the right) that lies furthest
    /// out the level way (ox, oy): where the road ends as seen from above. That is its edge, except on a road bent away
    /// from its driven side and curled past upright (a sausage, a tube driven on its outside): such a road bulges out
    /// over its edges, and its side is the bulge's widest place. There it is the mean of the points about as far out
    /// (within Soft), so that it does not jump from point to point along the road; the index is the furthest one's.
    /// (A pipe's wall lies further out than its edges too, but is driven on from inside: its sides are its edges.)
    /// </summary>
    private static (int Index, double X, double Y) Widest(ReadOnlySpan<double> x, ReadOnlySpan<double> y, int deck, double ox, double oy)
    {
        var edge = ox * (x[0] - x[deck - 1]) + oy * (y[0] - y[deck - 1]) >= 0 ? 0 : deck - 1;
        var most = double.MinValue;
        var at = edge;
        for (var j = 0; j < deck; j++)
        {
            var o = x[j] * ox + y[j] * oy;
            if (o > most) { most = o; at = j; }
        }
        if (at == 0 || at == deck - 1) at = edge;
        else
        {
            // (The driven side is to the left of the way from the left edge to the right.)
            double ex = x[at + 1] - x[at - 1], ey = y[at + 1] - y[at - 1];
            if (-ey * ox + ex * oy <= 0) at = edge;
        }
        if (at == edge) return (edge, x[edge], y[edge]);
        double sum = 0, sx = 0, sy = 0;
        for (var j = 0; j < deck; j++)
        {
            var w = 1 - (most - (x[j] * ox + y[j] * oy)) / Soft;
            if (w <= 0) continue;
            w *= w;
            sum += w; sx += w * x[j]; sy += w * y[j];
        }
        return (at, sx / sum, sy / sum);
    }

    /// <summary>
    /// How far the origin is from a line of points, + to the left of the way along it. (Where the nearest point is a
    /// corner the two lines at it may disagree about the side: there it is the side the corner opens to.)
    /// </summary>
    private static double Signed(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        double best = double.MaxValue, at = 0;
        var segment = 0;
        for (var j = 0; j + 1 < x.Length; j++)
        {
            double ex = x[j + 1] - x[j], ey = y[j + 1] - y[j], l2 = ex * ex + ey * ey;
            var h = l2 > 1e-18 ? Math.Clamp(-(x[j] * ex + y[j] * ey) / l2, 0, 1) : 0;
            double cx = x[j] + ex * h, cy = y[j] + ey * h, d2 = cx * cx + cy * cy;
            if (d2 >= best) continue;
            best = d2; segment = j; at = h;
        }
        var left = (x[segment + 1] - x[segment]) * -y[segment] - (y[segment + 1] - y[segment]) * -x[segment] >= 0;
        var other = at <= 0 && segment > 0 ? segment - 1 : at >= 1 && segment + 2 < x.Length ? segment + 1 : -1;
        if (other >= 0 && ((x[other + 1] - x[other]) * -y[other] - (y[other + 1] - y[other]) * -x[other] >= 0) != left)
        {
            // At a corner: to the left where the line turns right there (the corner opens to the left), else to the right.
            int a = Math.Min(segment, other), b = a + 1;
            var turn = (x[a + 1] - x[a]) * (y[b + 1] - y[b]) - (y[a + 1] - y[a]) * (x[b + 1] - x[b]);
            left = turn < 0;
        }
        return (left ? 1 : -1) * Math.Sqrt(best);
    }

    /// <summary>What the field is made of at a point: the land with its roads (negative inside), and how far the point is in a road's free space (negative in it; large: in none).</summary>
    private readonly record struct Sample(double F, double Room);

    /// <summary>(Debug, for TMSPLINE_CONFORM_COLUMN: the last point's shift to the roads' edges: how much of it, the pieces' mean, the land's field after it.)</summary>
    private double dbgMost, dbgMean, dbgLand;
    private Sample At(in Vec3d p, double g)
    {
        var cell = CellAt(p.X, p.Z);
        if (cell < 0) return new Sample(g, double.MaxValue);
        var land = g;
        // The ground shifted to the roads' edges: by what the nearest pieces' ground is off them, as much as the
        // nearest one says.
        if (pieceCells[cell] is { } near)
        {
            double most = 0, sum = 0, sumShift = 0, exact = 0;
            var exacts = 0;
            var all = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pieces);
            foreach (var i in near)
            {
                ref readonly var s = ref all[i];
                double qx = p.X - s.A.X, qy = p.Y - s.A.Y, qz = p.Z - s.A.Z;
                var h = Math.Clamp((qx * s.AB.X + qy * s.AB.Y + qz * s.AB.Z) * s.Inv, 0, 1);
                double dx = qx - h * s.AB.X, dy = qy - h * s.AB.Y, dz = qz - h * s.AB.Z, d2 = dx * dx + dy * dy + dz * dz;
                if (d2 >= Shoulder * Shoulder) continue;
                var shift = s.Da + (s.Db - s.Da) * h;
                // (Right at a piece: the ground's field at the very point on it, so the land passes through the piece exactly.)
                if (d2 < 1) shift += (1 - Smooth(0.25, 1, d2)) * (Ground(new Vec3d(s.A.X + h * s.AB.X, s.A.Y + h * s.AB.Y, s.A.Z + h * s.AB.Z)) - shift);
                // (All of it at the piece, none Shoulder metres away, smoothly: by the distance's square, no root.)
                var fall = 1 - d2 * (1 / (Shoulder * Shoulder));
                var w = Pull(shift) * fall * fall * fall;
                if (w <= 0) continue;
                if (w > most) most = w;
                if (w >= 1 - 1e-9) { exact += shift; exacts++; continue; }
                var weight = s.Length * w / (1 - w);
                sum += weight;
                sumShift += weight * shift;
            }
            if (exacts > 0) land = g - exact / exacts;
            else if (sum > 0) land = g - most * sumShift / sum;
            dbgMost = most; dbgMean = sum > 0 ? sumShift / sum : 0; dbgLand = land;
        }
        double room = double.MaxValue, rawRoom = double.MaxValue, lip = 0, cut = double.MaxValue, thin = double.MinValue;
        var shifted = g - land;
        if (slabCells[cell] is { } slabs)
        {
            double under = 0, underValue = 0;
            foreach (ref readonly var f in slabs.AsSpan())
            {
                if (p.Y < f.Lo || p.Y > f.Hi) continue;
                var run = runs[f.Run];
                if (!Cross(run, f.K, p, out var c)) continue;
                if (c.Over < 0 && c.Inset > 0)
                {
                    // Behind the driving surface the land is drawn up to it: where the land's own surface comes close
                    // (an embankment, an abutment; not by how far the point is from the road, or land would hang
                    // under a bridge), and on a back that looks up (a pipe's roof in a hillside) a layer of it, so
                    // that the hill ends at the roof's edge and not somewhere on it.
                    var pull = (run.PullLeft[f.K] + (run.PullRight[f.K] - run.PullLeft[f.K]) * c.Across) * (1 - c.T) + (run.PullLeft[f.K + 1] + (run.PullRight[f.K + 1] - run.PullLeft[f.K + 1]) * c.Across) * c.T;
                    var fromEnd = run.FromEnd[f.K] + (run.FromEnd[f.K + 1] - run.FromEnd[f.K]) * c.T;
                    var close = 1 - Smooth(FillFrom, FillTo, Math.Max(land, 0) - c.Over);
                    var layer = pull * (1 - Smooth(UnderFrom, UnderTo, -c.Over));
                    var w = Smooth(0, 1, c.Inset) * Smooth(0, 1, fromEnd) * (close + Smooth(0, 0.3, c.BackUp) * (layer - close));
                    if (w > under) { under = w; underValue = c.Over; }
                }
                // The free space, its vault a little larger than needed (the land's triangles cut a hollow's corners by
                // as much as they may lie off it), not so at the road's edges.
                var more = margin * Smooth(0, 1, c.Edge);
                double surface = Math.Abs(c.Over), raw = c.Inside ? -Math.Min(surface, c.Vault) : Math.Min(surface, c.Vault);
                var grown = c.Inside ? -Math.Min(surface, c.Vault + more) : Math.Min(surface, c.Vault - more);
                // (An open road's free space ends at the plane the road ends at.)
                raw = Math.Max(raw, -c.End);
                grown = Math.Max(grown, -c.End);
                // (No rounding at the plane an open road ends at: the land beyond it ends on the road's last line across.)
                if (grown < room) { room = grown; lip = Math.Clamp(0.5 * Math.Min(c.Over, Math.Abs(c.End)), 0, Lip); }
                rawRoom = Math.Min(rawRoom, raw);
                // (Not what lies behind the driving surface: where the surface curls over its own verge, a pipe's roof,
                // the cut would take the land off the roof's back.)
                if (c.Open && !(c.Over < 0 && c.Inset > 0))
                {
                    // An open cut: all over that line, up to a height that comes down as the cut turns into a tunnel.
                    var open = (run.OpenLeft[f.K] + (run.OpenRight[f.K] - run.OpenLeft[f.K]) * c.Across) * (1 - c.T) + (run.OpenLeft[f.K + 1] + (run.OpenRight[f.K + 1] - run.OpenLeft[f.K + 1]) * c.Across) * c.T;
                    if (open > 1e-3)
                    {
                        var zone = -c.Clear;
                        var ceiling = open < 1 - 1e-6 ? CutCeiling * open / (1 - open) - c.Height : double.MaxValue;
                        zone = Math.Max(Math.Max(zone, -ceiling), -c.End);
                        cut = Math.Min(cut, zone);
                    }
                    if (c.Beside && c.Rise > 0)
                    {
                        // What stands beside the road over its side's level stays only as high as the land is behind
                        // it, Thin metres out from the verge (the same place for all heights: what stands on something
                        // taken away goes too). In a cut and beside a tunnel alike: a tunnel's wall that thin, with
                        // the hillside falling away behind it, is a blade of land in the air where its roof ends.
                        var level = run.Level[f.K] + (run.Level[f.K + 1] - run.Level[f.K]) * c.T;
                        var probe = Math.Clamp(Verge + Thin - c.Out, 0, Thin);
                        if (probe > 0 && level > 1e-3)
                        {
                            var most = level < 1 - 1e-6 ? CutCeiling * level / (1 - level) - c.Height : double.MaxValue;
                            thin = Math.Max(thin, Math.Min(Math.Min(Math.Min(c.Rise, most), c.End), Ground(p + c.Outward * probe) - shifted));
                        }
                    }
                }
            }
            land += under * (underValue - land);
        }
        if (room == double.MaxValue) return new Sample(land, double.MaxValue);
        // The land less the free space: the larger of the two, rounded over the lip's radius (none at the driving surface).
        double b = -room, m = Math.Max(land, b);
        if (lip > 1e-9) { var h = Math.Max(lip - Math.Abs(land - b), 0) / lip; m += h * h * lip * 0.25; }
        if (cut < double.MaxValue) m = Math.Max(m, -cut);
        if (thin > m) m = thin;
        return new Sample(m, rawRoom);
    }

    /// <summary>Whether a point lies under a road's driving surface in its slab: no more than `over` over the land's place there and `under` under it, at least `inset` in from the road's edges.</summary>
    private bool InSlab(in Vec3d p, double over, double under, double inset)
    {
        var cell = CellAt(p.X, p.Z);
        if (cell < 0 || slabCells[cell] is not { } slabs) return false;
        foreach (ref readonly var f in slabs.AsSpan())
        {
            if (p.Y < f.Lo || p.Y > f.Hi) continue;
            if (!Cross(runs[f.Run], f.K, p, out var c)) continue;
            // (Not beyond an open road's end: the land there is seen.)
            if (c.End > -0.03 && c.Over < over && c.Over > -under && (c.Inset > inset || (inset < 0 && c.Edge < -inset))) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a triangle under a road lies under one of the road's holes (or within `around` metres of it on the
    /// surface): by where its corners are along and across the road.
    /// </summary>
    private bool UnderHole(in Vec3d a, in Vec3d b, in Vec3d c, double around)
    {
        if (!runs.Any(r => r.Holes.Count > 0)) return false;
        Span<Vec3d> corners = [a, b, c];
        var first = true;
        var road = -1;
        double d0 = 0, d1 = 0, s0 = 0, s1 = 0;
        foreach (var p in corners)
        {
            var cell = CellAt(p.X, p.Z);
            if (cell < 0 || slabCells[cell] is not { } slabs) return false;
            double nearest = double.MaxValue, d = 0, s = 0;
            var on = -1;
            foreach (ref readonly var f in slabs.AsSpan())
            {
                if (p.Y < f.Lo || p.Y > f.Hi) continue;
                var run = runs[f.Run];
                if (run.Holes.Count == 0 || run.Distance[f.K + 1] < run.Distance[f.K]) continue;
                if (!Cross(run, f.K, p, out var section) || section.End < -0.03 || Math.Abs(section.Over) >= nearest) continue;
                nearest = Math.Abs(section.Over);
                on = f.Run;
                d = run.Distance[f.K] + (run.Distance[f.K + 1] - run.Distance[f.K]) * section.T;
                s = (section.Across - 0.5) * (run.Width[f.K] + (run.Width[f.K + 1] - run.Width[f.K]) * section.T);
            }
            if (on < 0 || (!first && on != road)) return false;
            road = on;
            if (first) { d0 = d1 = d; s0 = s1 = s; first = false; }
            else { d0 = Math.Min(d0, d); d1 = Math.Max(d1, d); s0 = Math.Min(s0, s); s1 = Math.Max(s1, s); }
        }
        foreach (var h in runs[road].Holes)
            if (d1 > h.D0 - around && d0 < h.D1 + around && s1 > h.S0 - around && s0 < h.S1 + around) return true;
        return false;
    }

    /// <summary>Whether a triangle in a road's slab is the land's face against the road from below: under or over the
    /// driving surface between its edges, and facing it. (The land's other face there, where the land under a road is thin,
    /// looks away from the road and is seen from outside.)</summary>
    private bool FacesDeck(in Vec3d middle, in Vec3d normal)
    {
        var cell = CellAt(middle.X, middle.Z);
        if (cell < 0 || slabCells[cell] is not { } slabs) return false;
        var ahead = middle + normal * 0.2;
        foreach (ref readonly var f in slabs.AsSpan())
        {
            if (middle.Y < f.Lo || middle.Y > f.Hi) continue;
            var run = runs[f.Run];
            if (!Cross(run, f.K, middle, out var c) || c.End <= 0 || c.Over >= 3.5 || c.Over <= -3.5 || c.Inset <= 0) continue;
            if (!Cross(run, f.K, ahead, out var d) || d.Over > c.Over + 0.04) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------------------------------------- the build

    /// <param name="ground">The land without its roads: negative under its surface, about metres over it above.</param>
    /// <param name="after">What is done to the land's field once the roads are in it (the dabs that come after them), or null.</param>
    /// <param name="away">How far a plan place is from the roads, metres.</param>
    /// <param name="keep">The land's outline over the plan: positive where there is land, zero on its line.</param>
    /// <param name="cut">Cuts a mesh along a plan field's zero, leaving out where it is negative.</param>
    public static AdaptiveMesh Build(TerrainGrid grid, TrackMap map, MeshQuality roadQuality, Func<Vector3, float> ground,
        Func<Func<Vector3, float>, Func<Vector3, float>>? after, Func<float, float, float> away, Func<Vector3, float> keep,
        Func<AdaptiveMesh, Func<Vector3, float>, AdaptiveMesh> cut, float lowest, float highest)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Time(string what) { if (Stats) Console.WriteLine($"  [conform] {what}: {clock.ElapsedMilliseconds} ms"); clock.Restart(); }
        var scale = grid.Quality switch { TerrainQuality.Fine => 0.6, TerrainQuality.Medium => 1.5, TerrainQuality.Low => 2.2, _ => 1.0 };
        double nearDistance = NearDistance * scale, farDistance = FarDistance * scale, nearSize = NearSize * Math.Sqrt(scale), farSize = FarSize * Math.Sqrt(scale);

        var terrain = new ConformingTerrain(ground, nearDistance);
        double gx0 = grid.X0, gz0 = grid.Z0, gx1 = grid.X0 + (grid.Columns - 1) * grid.Cell, gz1 = grid.Z0 + (grid.Rows - 1) * grid.Cell;
        // (Debug, TMSPLINE_CONFORM_BOX=x0,z0,x1,z1: only that part of the plan.)
        if (Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_BOX") is { Length: > 0 } box)
        {
            var b = box.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            (gx0, gz0, gx1, gz1) = (b[0], b[1], b[2], b[3]);
        }
        terrain.x0 = gx0 - Rim; terrain.z0 = gz0 - Rim; terrain.x1 = gx1 + Rim; terrain.z1 = gz1 + Rim;
        terrain.AddRoads(map, roadQuality);
        double low = lowest, high = highest;
        foreach (var run in terrain.runs)
            foreach (var side in run.Contact)
                foreach (var p in side)
                    if (p.X > terrain.x0 && p.X < terrain.x1 && p.Z > terrain.z0 && p.Z < terrain.z1) { low = Math.Min(low, p.Y); high = Math.Max(high, p.Y); }
        terrain.bottom = low - 24;
        terrain.Index();
        Time($"{terrain.runs.Count} roads, {terrain.runs.Sum(r => r.Count)} rings, {terrain.pieces.Count} pieces");

        // The field that is meshed: the land with its roads, what comes after them, in a block (its sides and floor are
        // left out afterwards).
        long calls = 0, ticks = 0, groundTicks = 0;
        var timed = Stats && Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_TIMED") == "on";
        Func<Vector3, float>? late = after?.Invoke(q => (float)terrain.At(new Vec3d(q.X, q.Y, q.Z), ground(q)).F);
        // (The mesher asks for the same point again and again: the last answers are kept.)
        const int kept0 = 1 << 21;
        var keys = new (double X, double Y, double Z)[kept0];
        var values = new double[kept0];
        Array.Fill(keys, (double.NaN, 0, 0));
        long hits = 0;
        double Solid(double x, double y, double z)
        {
            var slot = (int)((uint)HashCode.Combine(x, y, z) & (kept0 - 1));
            if (keys[slot].X == x && keys[slot].Y == y && keys[slot].Z == z) { hits++; return values[slot]; }
            var value = Fresh(x, y, z);
            keys[slot] = (x, y, z);
            values[slot] = value;
            return value;
        }
        double Fresh(double x, double y, double z)
        {
            calls++;
            if (Stats && calls % 2_000_000 == 0) Console.WriteLine($"  [conform] ... {calls / 1_000_000} million field values after {clock.ElapsedMilliseconds} ms");
            var p = new Vec3d(x, y, z);
            if (timed)
            {
                var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var g = terrain.Ground(p);
                var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                terrain.At(p, g);
                groundTicks += t1 - t0;
                ticks += System.Diagnostics.Stopwatch.GetTimestamp() - t1;
            }
            var f = late is null ? terrain.At(p, terrain.Ground(p)).F : late(new Vector3((float)x, (float)y, (float)z));
            var block = Math.Max(Math.Max(terrain.x0 - x, x - terrain.x1), Math.Max(Math.Max(terrain.z0 - z, z - terrain.z1), terrain.bottom - y));
            return Math.Max(f, block);
        }

        // The roads' edges as protected pieces: each straight piece between two ring vertices on its own (its ends become
        // vertices of the land), where the land really lies on it: the field changes sign round it.
        bool OnSurface(Vec3d a, Vec3d b, double t)
        {
            Vec3d p = Vec3d.Lerp(a, b, t), e = (b - a).Normalized();
            var across = Vec3d.Cross(e, Math.Abs(e.Y) < 0.9 ? new Vec3d(0, 1, 0) : new Vec3d(1, 0, 0)).Normalized();
            var third = Vec3d.Cross(e, across);
            int inside = 0, outside = 0;
            for (var k = 0; k < 12; k++)
            {
                var angle = k * Math.PI / 6;
                var q = p + (across * Math.Sin(angle) + third * Math.Cos(angle)) * 0.02;
                if (Solid(q.X, q.Y, q.Z) < 0) inside++; else outside++;
            }
            return inside > 0 && outside > 0;
        }
        // (Debug, TMSPLINE_CONFORM_PROBE="x,y,z": what the field is made of at a point.)
        if (Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_PROBE") is { Length: > 0 } probeAt)
        {
            var b = probeAt.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var p = new Vec3d(b[0], b[1], b[2]);
            var sample = terrain.At(p, terrain.Ground(p));
            Console.WriteLine($"  [probe] ground {terrain.Ground(p):0.###}, field {sample.F:0.###}, free space {sample.Room:0.###}");
            var cell = terrain.CellAt(p.X, p.Z);
            if (cell >= 0 && terrain.slabCells[cell] is { } slabs)
                foreach (var f in slabs)
                {
                    var run = terrain.runs[f.Run];
                    if (p.Y < f.Lo || p.Y > f.Hi) { continue; }
                    if (!Cross(run, f.K, p, out var c)) continue;
                    Console.WriteLine($"  [probe] road {f.Run} ring {f.K} t {c.T:0.##}: over {c.Over:0.###} inset {c.Inset:0.##} across {c.Across:0.##} inside {c.Inside} vault {c.Vault:0.##} edge {c.Edge:0.##} | open {c.Open} clear {c.Clear:0.###} height {c.Height:0.##} beside {c.Beside} out {c.Out:0.##} rise {c.Rise:0.##} | gates L {run.OpenLeft[f.K]:0.##} R {run.OpenRight[f.K]:0.##} pull L {run.PullLeft[f.K]:0.##} R {run.PullRight[f.K]:0.##}");
                }
        }
        // (Debug, TMSPLINE_CONFORM_COLUMN="x,z,y0,y1": the field up a plumb line, every 5 cm. The land's field must
        // grow with the height: where it falls again there is a flake of land in the air.)
        if (Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_COLUMN") is { Length: > 0 } column)
        {
            var b = column.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            for (var y = b[2]; y <= b[3]; y += 0.05)
            {
                var p = new Vec3d(b[0], y, b[1]);
                var g = terrain.Ground(p);
                var sample = terrain.At(p, g);
                Console.WriteLine(FormattableString.Invariant($"  [column] y {y:0.00} ground {g:0.000} most {terrain.dbgMost:0.0000} mean {terrain.dbgMean:0.000} land {terrain.dbgLand:0.000} F {sample.F:0.000}"));
            }
        }
        // (Debug, TMSPLINE_CONFORM_SLICE="x,y,z,dx,dz,half,h0,h1,file": the field in an upright plane through a point
        // along a plan direction, a byte per 0.1 m: 0 air, 1 land, 2 in a road's free space; 3 more where the ground as it lies is air.)
        if (Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_SLICE") is { Length: > 0 } slice)
        {
            var a = slice.Split(',');
            var b = a.Take(8).Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var l = Math.Sqrt(b[3] * b[3] + b[4] * b[4]);
            int w = (int)(2 * b[5] / 0.1), h = (int)((b[7] - b[6]) / 0.1);
            using var file = File.Create(a[8]);
            file.Write(System.Text.Encoding.ASCII.GetBytes($"P5 {w} {h} 255\n"));
            for (var j = h - 1; j >= 0; j--)
                for (var i = 0; i < w; i++)
                {
                    var p = new Vec3d(b[0] + b[3] / l * (-b[5] + i * 0.1), b[1] + b[6] + j * 0.1, b[2] + b[4] / l * (-b[5] + i * 0.1));
                    var sample = terrain.At(p, terrain.Ground(p));
                    file.WriteByte((byte)(sample.Room < 0 ? 2 : (Solid(p.X, p.Y, p.Z) < 0 ? 1 : 0) + (terrain.Ground(p) < 0 ? 0 : 3)));
                }
        }
        var pieces = new List<double>();
        var all = 0;
        // (Along the two edges, and across an open road's ends: the land beyond an end, or under a gap, ends on the
        // road's last line across.)
        foreach (var run in terrain.runs)
            foreach (var line in run.Contact.Concat(run.Ends))
                for (var i = 0; i + 1 < line.Length; i++)
                {
                    Vec3d a = line[i], b = line[i + 1];
                    if (line == run.Contact[1] && OneEdge(run, i)) continue;
                    // (Inside the grid's own edge: the land is cut back to it.)
                    if (Math.Min(a.X, b.X) < gx0 + 0.5 || Math.Max(a.X, b.X) > gx1 - 0.5 || Math.Min(a.Z, b.Z) < gz0 + 0.5 || Math.Max(a.Z, b.Z) > gz1 - 0.5) continue;
                    if ((b - a).Length < 1e-4) continue;
                    all++;
                    if (!OnSurface(a, b, 0) || !OnSurface(a, b, 0.5) || !OnSurface(a, b, 1)) continue;
                    pieces.AddRange([a.X, a.Y, a.Z, b.X, b.Y, b.Z]);
                }
        Time($"road edge pieces {all}, with land on them {pieces.Count / 6}");
        calls = 0;

        // Near the roads the triangles keep close to the surface; away from them they may be large and lie further off.
        double from = Setting("TMSPLINE_CONFORM_GRADE_FROM", 4), to = Setting("TMSPLINE_CONFORM_GRADE_TO", 40);
        void Sizes(double x, double y, double z, out double size, out double distance)
        {
            var far = away((float)x, (float)z);
            var t = Smooth(from, to, far);
            size = nearSize + (farSize - nearSize) * t;
            distance = nearDistance + (farDistance - nearDistance) * t;
        }
        double cx = (terrain.x0 + terrain.x1) / 2, cz = (terrain.z0 + terrain.z1) / 2, top = high + 40, cy = (terrain.bottom + top) / 2;
        var radius = 1.02 * Math.Sqrt(Math.Pow((terrain.x1 - terrain.x0) / 2, 2) + Math.Pow((terrain.z1 - terrain.z0) / 2, 2) + Math.Pow((top - terrain.bottom) / 2, 2)) + 4;
        var options = new ConformLib.Options { X = cx, Y = cy, Z = cz, Radius = radius, Error = Setting("TMSPLINE_CONFORM_ERROR", 0.01), EdgeSize = 4, FacetAngle = Setting("TMSPLINE_CONFORM_ANGLE", 20), FacetSize = farSize, FacetDistance = nearDistance, FacetMinSize = Setting("TMSPLINE_CONFORM_MIN_SIZE", 0.15), Manifold = Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_MANIFOLD") == "off" ? 0 : 1 };
        var (positions, dimensions, triangles) = ConformLib.Mesh(Solid, Sizes, options, pieces.ToArray());
        if (timed) Console.WriteLine($"  [conform] of that in the ground's field {groundTicks * 1000 / System.Diagnostics.Stopwatch.Frequency} ms, in the roads' {ticks * 1000 / System.Diagnostics.Stopwatch.Frequency} ms (measured by doing both twice)");
        Time($"meshed: {triangles.Length / 3} triangles, {calls} field values, {hits} more asked for again");

        var kept = terrain.Finish(positions, dimensions, triangles, pieces, nearDistance);
        Time($"sorted: {kept.Indices.Count / 3} triangles of land");

        // Cut back to the grid's own edge and to the land's outline.
        float Inside(Vector3 p) => MathF.Min(keep(p), MathF.Min(MathF.Min(p.X - (float)gx0, (float)gx1 - p.X), MathF.Min(p.Z - (float)gz0, (float)gz1 - p.Z)));
        {
            var pinned = new HashSet<Vector3>();
            for (var i = 0; i < kept.Positions.Count; i++) if (kept.Pinned[i]) pinned.Add(kept.Positions[i]);
            kept = cut(kept, Inside);
            for (var i = 0; i < kept.Positions.Count; i++) kept.Pinned[i] = pinned.Contains(kept.Positions[i]);
        }
        Time($"cut to the outline: {kept.Indices.Count / 3} triangles");

        if (SimplifyError > 0)
        {
            // Simplified (the roads' vertices and the borders stay); no triangle may reach into a road's free space.
            var limit = (float)(SimplifyError * scale);
            bool Clear(Vector3 a, Vector3 b, Vector3 c)
            {
                var mid = (a + b + c) / 3;
                if (away(mid.X, mid.Z) > 24) return true;
                Span<Vector3> probes = [mid, (a + b) / 2, (b + c) / 2, (c + a) / 2, (a + mid) / 2, (b + mid) / 2, (c + mid) / 2];
                foreach (var q in probes)
                {
                    var p = new Vec3d(q.X, q.Y, q.Z);
                    var s = terrain.At(p, 0);
                    if (s.Room < -0.05) return false;
                }
                return true;
            }
            var carry = new List<bool[]> { kept.Pinned.ToArray() };
            var simple = MeshSimplifier.Simplify(kept, 0, limit, carry: carry, faceAllowed: Clear, noFolds: true);
            for (var i = 0; i < simple.Positions.Count; i++) simple.Pinned[i] = carry[0][i];
            MeshSimplifier.ImproveByFlips(simple, 12);
            kept = simple;
            Time($"simplified to {limit} m: {kept.Indices.Count / 3} triangles");
        }
        if (Stats)
        {
            // How far the land's triangles reach into the roads' free space (their middles and the middles of their sides).
            int over5 = 0, over25 = 0;
            var worst = new List<(double Depth, Vector3 At)>();
            for (var t = 0; t < kept.Indices.Count; t += 3)
            {
                Vector3 a = kept.Positions[kept.Indices[t]], b = kept.Positions[kept.Indices[t + 1]], c = kept.Positions[kept.Indices[t + 2]];
                var deepest = 0.0;
                var at = a;
                foreach (var q in new[] { (a + b + c) / 3, (a + b) / 2, (b + c) / 2, (c + a) / 2 })
                {
                    var room = terrain.At(new Vec3d(q.X, q.Y, q.Z), 0).Room;
                    if (room < deepest) { deepest = room; at = q; }
                }
                if (deepest < -0.05) over5++;
                if (deepest < -0.25) { over25++; worst.Add((deepest, at)); }
            }
            worst.Sort((x, y) => x.Depth.CompareTo(y.Depth));
            Console.WriteLine($"  [conform] triangles reaching into a road's free space: {over5} by more than 5 cm, {over25} by more than 25 cm" +
                (worst.Count > 0 ? "; deepest " + string.Join(", ", worst.Take(6).Select(w => $"{-w.Depth:0.00} m at ({w.At.X:0.0}, {w.At.Y:0.0}, {w.At.Z:0.0})")) : ""));
        }
        return kept;
    }

    /// <summary>
    /// The mesher's surface made into the land: its extra points on the protected pieces slid onto the ring vertices,
    /// the block's floor and the land inside the roads' slabs left out.
    /// </summary>
    private AdaptiveMesh Finish(double[] positions, int[] dimensions, int[] triangles, List<double> pieces, double tolerance)
    {
        var n = dimensions.Length;
        Vec3d Position(int v) => new(positions[3 * v], positions[3 * v + 1], positions[3 * v + 2]);
        var dead = new bool[triangles.Length / 3];

        // Which way the triangles face. The library turns each one by the field on either side of its middle, and a few
        // come out wrong (the middle of a large triangle lies off the surface, where the field need not grow outwards).
        // The surface bounds a solid, so two triangles on an edge run along it in opposite ways: each connected part
        // is turned the way most of its area was.
        {
            var count = triangles.Length / 3;
            var across = new Dictionary<long, (int First, int Second, int Count)>(triangles.Length);
            static long Edge(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            for (var t = 0; t < count; t++)
                for (var k = 0; k < 3; k++)
                {
                    var key = Edge(triangles[3 * t + k], triangles[3 * t + (k + 1) % 3]);
                    across[key] = across.TryGetValue(key, out var e) ? (e.First, t, e.Count + 1) : (t, -1, 1);
                }
            var turn = new sbyte[count];   // 0: not reached yet, 1: as it is, -1: the other way round
            var stack = new Stack<int>();
            var part = new List<int>();
            var turned = 0;
            for (var seed = 0; seed < count; seed++)
            {
                if (turn[seed] != 0) continue;
                turn[seed] = 1;
                stack.Push(seed);
                part.Clear();
                double kept = 0, other = 0;
                while (stack.Count > 0)
                {
                    var t = stack.Pop();
                    part.Add(t);
                    Vec3d pa = Position(triangles[3 * t]), pb = Position(triangles[3 * t + 1]), pc = Position(triangles[3 * t + 2]);
                    var area = Vec3d.Cross(pb - pa, pc - pa).Length;
                    if (turn[t] > 0) kept += area; else other += area;
                    for (var k = 0; k < 3; k++)
                    {
                        int a = triangles[3 * t + k], b = triangles[3 * t + (k + 1) % 3];
                        var e = across[Edge(a, b)];
                        if (e.Count != 2) continue;
                        var u = e.First == t ? e.Second : e.First;
                        if (turn[u] != 0) continue;
                        // (The neighbour runs along the edge the other way if it agrees.)
                        var agrees = false;
                        for (var j = 0; j < 3; j++) if (triangles[3 * u + j] == b && triangles[3 * u + (j + 1) % 3] == a) agrees = true;
                        turn[u] = (sbyte)(agrees ? turn[t] : -turn[t]);
                        stack.Push(u);
                    }
                }
                var flip = other > kept ? 1 : -1;
                foreach (var t in part)
                    if (turn[t] == flip) { (triangles[3 * t + 1], triangles[3 * t + 2]) = (triangles[3 * t + 2], triangles[3 * t + 1]); turned++; }
            }
            if (Stats) Console.WriteLine($"  [conform] triangles the library had facing the wrong way, turned: {turned}");
        }

        // The mesher covers each protected piece with several small balls: besides the ring vertices at its ends it puts
        // a few points on the straight line between them. Those are taken out again: each slides along its own line
        // onto the nearer ring vertex (the land's border does not move at all), unless a triangle would turn over.
        {
            var cornerAt = new Dictionary<(long, long, long), int>();
            static (long, long, long) Key(Vec3d p) => ((long)Math.Round(p.X * 1e5), (long)Math.Round(p.Y * 1e5), (long)Math.Round(p.Z * 1e5));
            for (var v = 0; v < n; v++) if (dimensions[v] == 0) cornerAt[Key(Position(v))] = v;
            // The pieces by plan square, for the points on them.
            var piecesAt = new Dictionary<(int, int), List<int>>();
            for (var i = 0; i < pieces.Count / 6; i++)
            {
                double ax = pieces[6 * i], az = pieces[6 * i + 2], bx = pieces[6 * i + 3], bz = pieces[6 * i + 5];
                for (var gx = (int)Math.Floor((Math.Min(ax, bx) - 0.01) / Cell); gx <= (int)Math.Floor((Math.Max(ax, bx) + 0.01) / Cell); gx++)
                    for (var gz = (int)Math.Floor((Math.Min(az, bz) - 0.01) / Cell); gz <= (int)Math.Floor((Math.Max(az, bz) + 0.01) / Cell); gz++)
                    {
                        if (!piecesAt.TryGetValue((gx, gz), out var list)) piecesAt[(gx, gz)] = list = [];
                        list.Add(i);
                    }
            }
            var around = new List<int>[n];
            for (var t = 0; t < triangles.Length; t++) (around[triangles[t]] ??= []).Add(t / 3);
            var moves = new List<(int V, int To, int Other, double D)>();
            for (var v = 0; v < n; v++)
            {
                if (dimensions[v] != 1) continue;
                var p = Position(v);
                if (!piecesAt.TryGetValue(((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Z / Cell)), out var list)) continue;
                foreach (var i in list)
                {
                    Vec3d a = new(pieces[6 * i], pieces[6 * i + 1], pieces[6 * i + 2]), b = new(pieces[6 * i + 3], pieces[6 * i + 4], pieces[6 * i + 5]), ab = b - a;
                    var s = Vec3d.Dot(p - a, ab) / ab.LengthSquared;
                    if (s < 0 || s > 1 || (p - (a + ab * s)).Length > 1e-5) continue;
                    if (!cornerAt.TryGetValue(Key(a), out var ia) || !cornerAt.TryGetValue(Key(b), out var ib)) break;
                    moves.Add(s < 0.5 ? (v, ia, ib, s * ab.Length) : (v, ib, ia, (1 - s) * ab.Length));
                    break;
                }
            }
            moves.Sort((a, b) => a.D.CompareTo(b.D));
            bool TryMove(int v, int to)
            {
                if (around[v] is not { } faces) return true;
                var target = Position(to);
                // The surface stays a surface: the two have no neighbour in common but the corners across from the
                // edge between them (else the merge would press two sheets into one edge).
                {
                    var shared = new HashSet<int>();
                    var near = new HashSet<int>();
                    foreach (var t in faces)
                    {
                        if (dead[t]) continue;
                        int a = triangles[3 * t], b = triangles[3 * t + 1], c = triangles[3 * t + 2];
                        var both = a == to || b == to || c == to;
                        for (var k = 0; k < 3; k++)
                        {
                            var u = triangles[3 * t + k];
                            if (u == v || u == to) continue;
                            near.Add(u);
                            if (both) shared.Add(u);
                        }
                    }
                    if (shared.Count == 0) return false;   // not neighbours
                    if (around[to] is { } others)
                        foreach (var t in others)
                        {
                            if (dead[t]) continue;
                            for (var k = 0; k < 3; k++)
                            {
                                var u = triangles[3 * t + k];
                                if (u != v && u != to && near.Contains(u) && !shared.Contains(u)) return false;
                            }
                        }
                }
                foreach (var t in faces)
                {
                    if (dead[t]) continue;
                    int a = triangles[3 * t], b = triangles[3 * t + 1], c = triangles[3 * t + 2];
                    if (a == to || b == to || c == to) continue;   // it closes up
                    Vec3d pa = Position(a), pb = Position(b), pc = Position(c);
                    var before = Vec3d.Cross(pb - pa, pc - pa);
                    if (a == v) pa = target; else if (b == v) pb = target; else pc = target;
                    var now = Vec3d.Cross(pb - pa, pc - pa);
                    if (now.Length < 1e-9 || Vec3d.Dot(before.Normalized(), now.Normalized()) < 0.5) return false;
                }
                foreach (var t in faces)
                {
                    if (dead[t]) continue;
                    if (triangles[3 * t] == to || triangles[3 * t + 1] == to || triangles[3 * t + 2] == to) { dead[t] = true; continue; }
                    for (var k = 0; k < 3; k++) if (triangles[3 * t + k] == v) triangles[3 * t + k] = to;
                    (around[to] ??= []).Add(t);
                }
                around[v] = null!;
                return true;
            }
            int left = 0;
            foreach (var m in moves) if (!TryMove(m.V, m.To) && !TryMove(m.V, m.Other)) left++;
            if (Stats) Console.WriteLine($"  [conform] the mesher's own points on the pieces: {moves.Count}, left after sliding them onto the ring vertices: {left}");
        }

        var mesh = new AdaptiveMesh();
        var index = new int[n];
        Array.Fill(index, -1);
        var hidden = new bool[n];
        var slab = new sbyte[n];   // per vertex: in a road's slab (1), not (-1), not looked at yet (0)
        bool Slabbed(int v)
        {
            if (slab[v] == 0) slab[v] = InSlab(Position(v), 0.03 + Dip, Slab - Dip + 0.08, -0.03) ? (sbyte)1 : (sbyte)-1;
            return slab[v] > 0;
        }
        var keepTriangle = new bool[dead.Length];
        var seen = new bool[dead.Length];   // under a road, but seen through a hole in it
        for (var t = 0; t < dead.Length; t++)
        {
            if (dead[t]) continue;
            int a = triangles[3 * t], b = triangles[3 * t + 1], c = triangles[3 * t + 2];
            Vec3d pa = Position(a), pb = Position(b), pc = Position(c);
            // The block's floor.
            if (Math.Max(pa.Y, Math.Max(pb.Y, pc.Y)) < bottom + 0.1) continue;
            // The land's face against a road from below: its corners in the road's slab or on the road's edge, its
            // middle under or over the driving surface (not beside it; the triangles there are large and may lie
            // metres off), and looking at the road.
            var mid = (pa + pb + pc) / 3;
            var normal = Vec3d.Cross(pb - pa, pc - pa);
            // (Not under a hole in the road: there the land is seen through it.)
            if (normal.Length > 1e-12 && Slabbed(a) && Slabbed(b) && Slabbed(c) && FacesDeck(mid, normal.Normalized()))
            {
                if (!UnderHole(pa, pb, pc, 0.5)) { hidden[a] = hidden[b] = hidden[c] = true; continue; }
                seen[t] = true;
            }
            keepTriangle[t] = true;
        }
        // What is left of the land in a road's slab with nothing else on it (a few triangles that look away from the
        // road, between ones that went): parts all of whose corners lie in the slab go too, unless seen through a hole.
        {
            var part = new int[n];
            for (var v = 0; v < n; v++) part[v] = v;
            int Find(int v) { while (part[v] != v) v = part[v] = part[part[v]]; return v; }
            for (var t = 0; t < dead.Length; t++)
                if (keepTriangle[t]) { var r = Find(triangles[3 * t]); part[Find(triangles[3 * t + 1])] = r; part[Find(triangles[3 * t + 2])] = r; }
            var open = new bool[n];   // per part: has a corner outside the slabs
            for (var t = 0; t < dead.Length; t++)
                if (keepTriangle[t])
                    for (var k = 0; k < 3; k++) { var v = triangles[3 * t + k]; if (seen[t] || !Slabbed(v)) open[Find(v)] = true; }
            var dropped = 0;
            for (var t = 0; t < dead.Length; t++)
                if (keepTriangle[t] && !open[Find(triangles[3 * t])])
                {
                    keepTriangle[t] = false; dropped++;
                    for (var k = 0; k < 3; k++) hidden[triangles[3 * t + k]] = true;
                }
            if (Stats && dropped > 0) Console.WriteLine($"  [conform] left over in the roads' slabs, dropped: {dropped} triangles");
        }
        for (var t = 0; t < dead.Length; t++)
        {
            if (!keepTriangle[t]) continue;
            for (var k = 0; k < 3; k++)
            {
                var v = triangles[3 * t + k];
                if (index[v] < 0)
                {
                    index[v] = mesh.Positions.Count;
                    var p = Position(v);
                    mesh.Positions.Add(new Vector3((float)p.X, (float)p.Y, (float)p.Z));
                    // On a road's edge, or where the land goes on under the road: no skirt there.
                    mesh.Pinned.Add(dimensions[v] <= 1 || hidden[v]);
                }
                mesh.Indices.Add(index[v]);
            }
        }
        return mesh;
    }
}
