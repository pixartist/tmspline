using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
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
/// <item>A segment's profiles (TrackSegment.CutProfile, FillProfile; blended over the joints as BooleanSeam does):
/// Wall: the land is not drawn down to the road's edges, and the open cut has no verge and no slope: it is cleared
/// over the road only, so the land stands upright at the road's sides. Fill: how far under an edge the ground may lie and still be drawn up to it
/// (Embankment 10 m, None 0: a bridge at any height). Dam: a bank of its own under the road: whatever lies under a
/// slope falling from any place on the road's edges (DamSlope, all round: a cone under each place) is land, and what
/// lies under the driving surface between them. It ends where the profile does, half way through the joint, in the
/// slope falling from the road's line across there. No rule by cross-sections: far from a road in a curve those
/// cross one another.</item>
/// <item>The game's blocks: the land keeps out of the grid units they take up (not their columns'), a little more to
/// the sides and above, rounded. Under thin cover the land over a block goes too, with the roads' verge and slope
/// round it; under thick cover the block stays in a hollow of its own. No seam: the land does not meet a block's own
/// mesh anywhere, it only stays clear of it.</item>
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
    /// <summary>A dam (FillProfile.Dam): a bank under the road, falling from its edges by a metre in DamSlope metres out, down to the ground or this far under the edge.</summary>
    private const double DamMost = 100, DamSlope = 1.5;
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
    /// <summary>More points of the outline on each side of a road with borders: the land's contact on the curb and two points in the curb, before the driving surface's edge.</summary>
    private const int CurbPoints = 3;
    /// <summary>A bumpy road: how many places to each side of a deck point are looked at for the road's lowest (see AddRoads).</summary>
    private const int BumpLook = 4;
    /// <summary>How far apart a road's two contacts must be for the outline to go through its curbs at all (m); wholly so from twice that.</summary>
    private const double CurbGap = 3;
    /// <summary>A road curled up until its two edges are this close has one edge there, the line between them (a closed pipe, a closed tube): the land cannot pass between them.</summary>
    private const double Seam = 0.5;
    /// <summary>The land is meshed this far beyond the grid's edge and cut back to it.</summary>
    private const double Rim = 16;
    /// <summary>Game blocks: the land keeps this far from their grid units to the sides and above (rounded by as much), and lies this far under their floor.</summary>
    private const double BlockRound = 2, BlockDrop = 0.25;
    /// <summary>Land less than the first over a block's free space goes up to the sky (an open cut: a verge of BlockRound, then the roads' slope); with more than the second the block stays in a hollow of its own.</summary>
    private const double BlockOpenFrom = 3, BlockOpenTo = 7;
    /// <summary>How far from a block's units its free space may reach, level.</summary>
    private const double BoxReach = BlockRound + CutReach + Lip + 1;
    /// <summary>Places across a block's box, each way, where the cover over it is looked at.</summary>
    private const int Lattice = 5;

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
        /// <summary>The outlines again, a coordinate at a time, each row filled up with zeros to a whole number of fours (Cross takes four points at once).</summary>
        public double[][] Px = [], Py = [], Pz = [];
        /// <summary>Per ring pair and outline point: how far the next ring's point lies before this ring's plane, and this ring's behind the next's.</summary>
        public double[][] A = [], B = [];
        /// <summary>Per ring: how much the land is drawn to the left and the right edge there (a bridge, a tunnel: 0); how far along the road from its nearer end (a closed road: far).</summary>
        public double[] PullLeft = [], PullRight = [], FromEnd = [];
        /// <summary>Per ring, by the segments' profiles: how much of a wall the cut is (0: a slope, 1: upright as a tunnel's), how far under an edge the ground may lie and still be drawn up to it (0 to FillTo), and how much of a dam is under the road (0 to 1).</summary>
        public double[] Wall = [], Fill = [], Dam = [];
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
        /// <summary>How many of the outline's points on each side lie between the land's contact and the driving surface's own points: CurbPoints, or 0 on a road without borders.</summary>
        public int Curb;
        public List<(double D0, double D1, double S0, double S1)> Holes = [];
    }

    /// <summary>A straight piece the ground is shifted to: from A along AB (Inv: 1 / AB squared), the ground's field at its two ends; the road's wall and fill
    /// profiles there (Run.Wall, Run.Fill).</summary>
    private struct Piece
    {
        public Vec3d A, AB;
        public double Inv, Length, Da, Db, Wa, Wb, Fa, Fb;
    }

    /// <summary>A straight piece of a dammed road's edge (or of its line across where the dam ends) that a bank falls from: its two ends.</summary>
    private readonly record struct Bank(Vec3d A, Vec3d B);

    /// <summary>A ring pair of a run that may matter in a plan square, between two heights.</summary>
    private readonly record struct Ref(int Run, int K, double Lo, double Hi, int Pair);

    /// <summary>
    /// A ring pair's two planes, all pairs in one row: most of the pairs in a square's list are not the one a point
    /// lies between, and that is settled here, without going to the road's own lists.
    /// </summary>
    private struct Planes
    {
        public Vec3d O0, T0, O1, T1;
        /// <summary>The first or last pair of an open road: its cross-section goes on a little beyond the end.</summary>
        public bool First, Last;
    }
    private Planes[] planes = [];

    /// <summary>A point seen in the cross-section of the road it lies in.</summary>
    private struct Section
    {
        /// <summary>Over (+) or under the (lowered) driving surface, to its nearest point; how far that is from the surface's nearer edge (0: it is an edge); where across (0 left to 1 right).</summary>
        public double Over, Inset, Across;
        /// <summary>How far over the free space's own outline (under it -): the driving surface's, and with borders the lines through the curbs. What the free space, and what is hidden in the road's body, go by.</summary>
        public double Free;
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

    /// <summary>
    /// A box the land is kept out of (grid units of a game block, one over the other): its middle, its three ways (Y: its
    /// up) and half its size along each. Open: how open the land over it is (1: cut open to the sky, 0: a hollow) at
    /// Lattice x Lattice places across it; null: a block not standing upright, a hollow.
    /// </summary>
    private sealed class Box
    {
        public Vec3d C, X, Y, Z;
        public double Hx, Hy, Hz;
        public double[]? Open;
    }

    private readonly List<Run> runs = [];
    private readonly List<Piece> pieces = [];
    private readonly List<Box> boxes = [];
    private readonly List<Bank> banks = [];
    private int[]?[] bankCells = [];
    private int[]?[] pieceCells = [];
    private int[]?[] boxCells = [];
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

    /// <summary>How much the land is drawn to an edge the ground's field is d at (over it +: filled up to it, under it -: cut down to it), by the road's profiles there (Run.Wall, Run.Fill).</summary>
    private static double Pull(double d, double wall, double fill) => d >= 0 ? Filled(d, fill) : (1 - wall) * (1 - Smooth(CutFrom, CutTo, -d));

    /// <summary>How much land `depth` under a road is drawn up to it where fills may be `fill` deep (Run.Fill): all of it, fading out over the last 4 tenths (an embankment's 10: from FillFrom to FillTo).</summary>
    private static double Filled(double depth, double fill) => fill < 1e-3 ? 0 : 1 - Smooth(fill * (FillFrom / FillTo), fill, depth);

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
            // Between the land's two contacts the free space's outline may nowhere leave the road's own body: what
            // lies between it and the road's real faces counts as not the road's, and land there is land on the road.
            // And where the outline has a hollow corner, the body must reach well beyond it: the land's triangles
            // cut such a corner, by about as much as they may lie off the land's surface.
            // With borders the contact is the curb's outer top corner, not the driving surface's edge. The outline
            // goes from it along the curb's top half way in, down through the middle of the curb to the driving
            // surface's level, under the curb's inner face to the driving surface's edge, and across (all lowered into
            // the road as the rest is, see Dip): three more points on each side. So the land may fill the curb's outer
            // half, and the hollow corner lies in the middle of the curb, under the deck's level.
            // (A line from the contact straight to the driving surface's next point passes over the deck: the land
            // under it showed beside the curb. One round the curb's top and inner face has its hollow corner at the
            // face's foot, where the land's triangles cut it and show over the deck.)
            // Those points say where the free space ends and no more. Where the road's back is, how far in from its
            // edge a point lies and where an open cut begins all go by the driving surface alone, contact to contact
            // (Cross): a curb's lines look out of the road's side, and the land beside a road is not behind it.
            var across = curled ? DeckCurled : DeckFlat;
            var curb = track.Segments.Any(s => s.Borders) ? CurbPoints : 0;
            var deck = across + 2 * curb;
            var vault = curled ? VaultCurled : VaultFlat;
            var count = deck + vault;
            // A road is left out in its gaps: each stretch between them is a road of its own, with two open ends, and
            // the land under a gap is the ground as it lies. (A closed road's stretch after its last gap runs on into
            // the one before its first.)
            var starts = TrackSampler.SegmentStarts(track);
            var holes = TrackObjects.Holes(track, whole, starts).Select(h => (h.MinD, h.MaxD, h.MinS, h.MaxS)).ToList();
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
            var run = new Run { Count = n, Deck = deck, Vault = vault, Curb = curb, O = new Vec3d[n], T = new Vec3d[n], X = new Vec3d[n], Sign = new double[n], Outline = new Vec3d[n][],
                PullLeft = new double[n], PullRight = new double[n], FromEnd = new double[n], OpenLeft = new double[n], OpenRight = new double[n], Level = new double[n], Wall = new double[n], Fill = new double[n], Dam = new double[n], Contact = [new Vec3d[n], new Vec3d[n]],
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
                var gap = (right - left).Length;
                if (gap < Seam) left = right = (left + right) * 0.5;
                run.Contact[0][k] = left;
                run.Contact[1][k] = right;
                var outline = run.Outline[k] = new Vec3d[count];
                var real = surface[k] = new Vec3d[deck];
                var normals = new Vec3d[deck];
                void Surface(int d, double part)
                {
                    var s = (part - 0.5) * r.Width;
                    var q = RoadMeshBuilder.SurfaceSample(r, s);
                    real[d] = r.Position + World(q.X, q.Y);
                    normals[d] = World(q.NX, q.NY);
                    // A bumpy road (Ring.BumpAt): the few points taken here are joined by straight lines, and the road
                    // between two of them may lie under their line, with land on it then. So each point is as low as
                    // the road gets half way to its neighbours (a line under the surface: the land under a road is
                    // hidden by it). Not the edges: the land meets the road there, at its contacts.
                    if (r.Bumps is null || part <= 0 || part >= 1) return;
                    var (reach, here, lowest) = (0.5 * r.Width / (across - 1), r.BumpAt(s), double.MaxValue);
                    for (var i = -BumpLook; i <= BumpLook; i++)
                        lowest = Math.Min(lowest, r.BumpAt(Math.Clamp(s + reach * i / BumpLook, -0.5 * r.Width, 0.5 * r.Width)));
                    real[d] -= normals[d] * (here - lowest);
                }
                for (var d = 0; d < across; d++) Surface(curb + d, d / (double)(across - 1));
                for (var side = 0; side < 2 && curb > 0; side++)
                {
                    // (From the outside in: the contact, the point on the curb's top half way in, the point under it
                    // at the driving surface's edge level, then that edge, which is there already. Where there is no
                    // curb, or a sliver of one, the contact is that edge: the points lie on the driving surface then,
                    // a quarter of the way to its next point apart, in order.)
                    int d0 = side == 0 ? 0 : deck - 1, step = side == 0 ? 1 : -1, sign = side == 0 ? -1 : 1;
                    Surface(d0, side);
                    var contact = side == 0 ? left : right;
                    var frame = RoadMeshBuilder.CurbPoint(r, sign, 0, 0);
                    Vec3d foot = r.Position + World(frame.X, frame.Y), outward = World(frame.TX, frame.TY) * sign, above = World(frame.NX, frame.NY);
                    var thickness = Vec3d.Dot(contact - foot, outward);
                    // (The driving surface's edge point too, which is the last of them: it moves in.)
                    var quarter = 1.0 / ((CurbPoints + 1) * (across - 1));
                    for (var i = 1; i <= CurbPoints; i++) Surface(d0 + i * step, side == 0 ? i * quarter : 1 - i * quarter);
                    // (Not where a road curls up closed and its two curbs face one another: the land between them
                    // would be a blade. The points go from the one place to the other as the road opens.)
                    var open = Smooth(CurbGap, 2 * CurbGap, gap);
                    if (thickness >= 0.05 && open > 0)
                    {
                        // (A curb past upright has its contact lower on its outer face: the top point no lower than a little over the one under it.)
                        var core = foot + outward * (0.5 * thickness);
                        void To(int d, Vec3d place, Vec3d normal)
                        {
                            real[d] += (place - real[d]) * open;
                            normals[d] = (normals[d] + (normal - normals[d]) * open).Normalized();
                        }
                        // (real[d0] is the driving surface's edge still: the contact goes there below.)
                        To(d0 + step, core + above * Math.Max(Vec3d.Dot(contact - foot, above), 0.1), above);
                        To(d0 + 2 * step, core, above);
                        To(d0 + 3 * step, real[d0], normals[d0]);
                    }
                }
                // (The outline's ends are the contacts: the same points, so the fields agree there.)
                real[0] = left;
                real[deck - 1] = right;
                // (The driving surface alone, contact to contact, as Cross has it: point i of `across`.)
                int Own(int i) => i == 0 ? 0 : i == across - 1 ? deck - 1 : curb + i;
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
                if (Vec3d.Dot(up, normals[Own(across / 2)]) < 0) up = -up;
                // (How level the road lies across, driven on from above: only then is there a cut to lie open.)
                level = Smooth(0.15, 0.35, Math.Sqrt(Math.Max(0, 1 - c.Y * c.Y))) * Smooth(0.15, 0.4, up.Y);
                for (var i = 0; i < across; i++) rise = Math.Max(rise, Vec3d.Dot(real[Own(i)] - left, up));
                if (convex)
                {
                    // (As high over the surface as the other vault is over a flat road: the two are one shape there.)
                    var height = Math.Max(VaultLeast, length / 2 - rise);
                    for (var v = 0; v < vault; v++)
                    {
                        var cos = Math.Cos(Math.PI * (v + 1) / (vault + 1));
                        var at = (1 + cos) / 2 * (across - 1);
                        var i = Math.Min((int)at, across - 2);
                        var out_ = Vec3d.Lerp(normals[Own(i)], normals[Own(i + 1)], at - i).Normalized();
                        outline[deck + v] = Vec3d.Lerp(real[Own(i)], real[Own(i + 1)], at - i) + out_ * (height * Math.Sqrt(Math.Sqrt(1 - cos * cos * cos * cos)));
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
                // (The fill profile as BooleanSeam has it: how deep a fill may reach, None 0, Embankment MaxFill, Dam MaxDam.)
                double wall = run.Wall[k] = BooleanSeam.CutProfileAt(track, starts, r.Distance), deep = BooleanSeam.FillDepthAt(track, starts, r.Distance);
                var fill = run.Fill[k] = Math.Min(deep, BooleanSeam.MaxFill) * (FillTo / BooleanSeam.MaxFill);
                run.Dam[k] = Math.Clamp((deep - BooleanSeam.MaxFill) / (BooleanSeam.MaxDam - BooleanSeam.MaxFill), 0, 1);
                run.PullLeft[k] = Pull(groundLeft, wall, fill);
                run.PullRight[k] = Pull(groundRight, wall, fill);
                // (How deep the road lies in the ground: at its two sides as seen from above, see Widest.)
                double sideLeft = groundLeft, sideRight = groundRight;
                var sky = new Vec3d(Vec3d.Dot(c, new Vec3d(0, 1, 0)), Vec3d.Dot(up, new Vec3d(0, 1, 0)), 0);
                if (convex && sky.X * sky.X + sky.Y * sky.Y > 0.04)
                {
                    for (var i = 0; i < across; i++) { sx[i] = Vec3d.Dot(real[Own(i)] - left, c); sy[i] = Vec3d.Dot(real[Own(i)] - left, up); }
                    var l = Math.Sqrt(sky.X * sky.X + sky.Y * sky.Y);
                    double hx = sky.Y / l, hy = -sky.X / l;
                    if (hx < 0) { hx = -hx; hy = -hy; }
                    var (wl, wlx, wly) = Widest(sx, sy, across, -hx, -hy);
                    var (wr, wrx, wry) = Widest(sx, sy, across, hx, hy);
                    if (wl > 0 && wr > wl) sideLeft = Ground(left + c * wlx + up * wly);
                    if (wr < across - 1 && wr > wl) sideRight = Ground(left + c * wrx + up * wry);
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
            var fours = (count + 3) & ~3;
            run.Px = new double[n][]; run.Py = new double[n][]; run.Pz = new double[n][];
            for (var k = 0; k < n; k++)
            {
                run.Px[k] = new double[fours]; run.Py[k] = new double[fours]; run.Pz[k] = new double[fours];
                for (var j = 0; j < count; j++) { var q = run.Outline[k][j]; run.Px[k][j] = q.X; run.Py[k][j] = q.Y; run.Pz[k][j] = q.Z; }
            }
            for (var k = 0; k + 1 < n; k++)
            {
                run.A[k] = new double[fours];
                run.B[k] = new double[fours];
                for (var j = 0; j < count; j++)
                {
                    var d = run.Outline[k + 1][j] - run.Outline[k][j];
                    run.A[k][j] = Vec3d.Dot(d, run.T[k]);
                    run.B[k][j] = Vec3d.Dot(d, run.T[k + 1]);
                }
            }
            // What the ground is shifted to: the two edges, and an open road's first and last cross-section.
            void Add(Vec3d a, Vec3d b, int ka, int kb)
            {
                var ab = b - a;
                if (ab.LengthSquared < 1e-8) return;
                pieces.Add(new Piece { A = a, AB = ab, Inv = 1 / ab.LengthSquared, Length = ab.Length, Da = Ground(a), Db = Ground(b), Wa = run.Wall[ka], Wb = run.Wall[kb], Fa = run.Fill[ka], Fb = run.Fill[kb] });
            }
            for (var side = 0; side < 2; side++)
                for (var k = 0; k + 1 < n; k++)
                    if (side == 0 || !OneEdge(run, k)) Add(run.Contact[side][k], run.Contact[side][k + 1], k, k + 1);
            if (!run.Closed)
            {
                foreach (var k in new[] { 0, n - 1 })
                    for (var d = 0; d + 1 < deck; d++) Add(surface[k][d], surface[k][d + 1], k, k);
                run.Ends = [surface[0], surface[n - 1]];
            }
            // A dam's banks fall from the edges of the rings that have more of the dam profile than not, and from the
            // road's line across where those begin and end.
            bool Dammed(int k) => run.Dam[run.Closed ? (k % (n - 1) + n - 1) % (n - 1) : k] >= 0.5;
            for (var side = 0; side < 2; side++)
                for (var k = 0; k + 1 < n; k++)
                    if (Dammed(k) && Dammed(k + 1) && (side == 0 || !OneEdge(run, k))) banks.Add(new Bank(run.Contact[side][k], run.Contact[side][k + 1]));
            for (var k = 0; k < n; k++)
                if (Dammed(k) && ((run.Closed || k > 0) && !Dammed(k - 1) || (run.Closed || k < n - 1) && !Dammed(k + 1) || !run.Closed && (k == 0 || k == n - 1)))
                    for (var d = 0; d + 1 < deck; d++) banks.Add(new Bank(surface[k][d], surface[k][d + 1]));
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
        var allPlanes = new List<Planes>();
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
                var reference = new Ref(id, k, loy, hiy, allPlanes.Count);
                allPlanes.Add(new Planes { O0 = run.O[k], T0 = run.T[k], O1 = run.O[k + 1], T1 = run.T[k + 1], First = !run.Closed && k == 0, Last = !run.Closed && k == run.Count - 2 });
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
        planes = allPlanes.ToArray();
        slabCells = new Ref[]?[columns * rows];
        for (var i = 0; i < bySlab.Length; i++) slabCells[i] = bySlab[i]?.ToArray();

        // The dams' banks: in each square those that can be the highest somewhere over it, where they are over the
        // ground at all.
        bankCells = new int[]?[columns * rows];
        if (banks.Count > 0)
        {
            var half = Cell * Math.Sqrt(0.5);
            var byBank = new List<(int Bank, double Hi, double Lo)>?[columns * rows];
            var floor = new double[columns * rows];
            for (var cz = 0; cz < rows; cz++)
                for (var cx = 0; cx < columns; cx++)
                    floor[cz * columns + cx] = -Ground(new Vec3d(x0 + (cx + 0.5) * Cell, 0, z0 + (cz + 0.5) * Cell));
            var lowest = floor.Min();
            for (var i = 0; i < banks.Count; i++)
            {
                var (a, b) = banks[i];
                double top = Math.Max(a.Y, b.Y), least = Math.Min(a.Y, b.Y), length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
                var far = Math.Min(DamMost, top - lowest) * DamSlope + half;
                if (far <= 0) continue;
                for (var cz = Math.Max(0, (int)Math.Floor((Math.Min(a.Z, b.Z) - far - z0) / Cell)); cz <= Math.Min(rows - 1, (int)Math.Floor((Math.Max(a.Z, b.Z) + far - z0) / Cell)); cz++)
                    for (var cx = Math.Max(0, (int)Math.Floor((Math.Min(a.X, b.X) - far - x0) / Cell)); cx <= Math.Min(columns - 1, (int)Math.Floor((Math.Max(a.X, b.X) + far - x0) / Cell)); cx++)
                    {
                        double px = x0 + (cx + 0.5) * Cell - a.X, pz = z0 + (cz + 0.5) * Cell - a.Z, l2 = length * length;
                        var h = l2 > 1e-12 ? Math.Clamp((px * (b.X - a.X) + pz * (b.Z - a.Z)) / l2, 0, 1) : 0;
                        double dx = px - h * (b.X - a.X), dz = pz - h * (b.Z - a.Z), away = Math.Sqrt(dx * dx + dz * dz);
                        // (The bank's height over the square at most and at least; 8 m: the ground may lie that much lower somewhere in the square than at its middle.)
                        double hi = top - Math.Max(0, away - half) / DamSlope, lo = least - (away + half + length) / DamSlope;
                        if (hi < floor[cz * columns + cx] - 8 || away - half > DamMost * DamSlope) continue;
                        (byBank[cz * columns + cx] ??= []).Add((i, hi, lo));
                    }
            }
            for (var i = 0; i < byBank.Length; i++)
                if (byBank[i] is { } list)
                {
                    var need = list.Max(e => e.Lo);
                    bankCells[i] = list.Where(e => e.Hi >= need).Select(e => e.Bank).ToArray();
                }
        }

        var byBox = new List<int>?[columns * rows];
        for (var i = 0; i < boxes.Count; i++)
        {
            var b = boxes[i];
            double lox = double.MaxValue, hix = double.MinValue, loz = double.MaxValue, hiz = double.MinValue;
            for (var corner = 0; corner < 8; corner++)
            {
                var q = b.C + b.X * ((corner & 1) == 0 ? -b.Hx : b.Hx) + b.Y * ((corner & 2) == 0 ? -b.Hy : b.Hy) + b.Z * ((corner & 4) == 0 ? -b.Hz : b.Hz);
                lox = Math.Min(lox, q.X); hix = Math.Max(hix, q.X); loz = Math.Min(loz, q.Z); hiz = Math.Max(hiz, q.Z);
            }
            for (var cz = Math.Max(0, (int)Math.Floor((loz - BoxReach - z0) / Cell)); cz <= Math.Min(rows - 1, (int)Math.Floor((hiz + BoxReach - z0) / Cell)); cz++)
                for (var cx = Math.Max(0, (int)Math.Floor((lox - BoxReach - x0) / Cell)); cx <= Math.Min(columns - 1, (int)Math.Floor((hix + BoxReach - x0) / Cell)); cx++)
                    (byBox[cz * columns + cx] ??= []).Add(i);
        }
        boxCells = new int[]?[columns * rows];
        for (var i = 0; i < byBox.Length; i++) boxCells[i] = byBox[i]?.ToArray();
    }

    /// <summary>
    /// The game blocks' boxes: each block's grid units (VanillaBlock.Units; one unit where they are not known), those
    /// over one another as one box. Not the columns under blocks.
    /// </summary>
    private void AddBlocks(TrackMap map)
    {
        const double cell = 32, level = 8;
        // (Roll about Z, then pitch about X, then yaw about Y: the editor's and the game's order for free blocks.)
        static Vec3d Turn(Vec3d v, double yaw, double pitch, double roll)
        {
            double c = Math.Cos(roll), s = Math.Sin(roll);
            v = new Vec3d(c * v.X - s * v.Y, s * v.X + c * v.Y, v.Z);
            c = Math.Cos(pitch); s = Math.Sin(pitch);
            v = new Vec3d(v.X, c * v.Y - s * v.Z, s * v.Y + c * v.Z);
            c = Math.Cos(yaw); s = Math.Sin(yaw);
            return new Vec3d(Math.Round(c * v.X + s * v.Z, 12), Math.Round(v.Y, 12), Math.Round(-s * v.X + c * v.Z, 12));
        }
        foreach (var b in map.Blocks)
        {
            if (b.Pillar || b.Units is { Count: 0 }) continue;
            double yaw, pitch = 0, roll = 0;
            Vec3d origin;
            if (b.Free)
            {
                (yaw, pitch, roll) = (b.Yaw * Math.PI / 180, b.Pitch * Math.PI / 180, b.Roll * Math.PI / 180);
                origin = b.Position;
            }
            else
            {
                // (Each direction step turns the block a quarter clockwise seen from above; its cell is the least
                // corner of the turned footprint. As the editor places them, checked against the game.)
                yaw = -b.Dir * Math.PI / 2;
                double minX = 0, minZ = 0;
                foreach (var (fx, fz) in new[] { (b.Footprint.X, 0), (0, b.Footprint.Z), (b.Footprint.X, b.Footprint.Z) })
                {
                    var corner = Turn(new Vec3d(fx * cell, 0, fz * cell), yaw, 0, 0);
                    minX = Math.Min(minX, corner.X);
                    minZ = Math.Min(minZ, corner.Z);
                }
                origin = new Vec3d(b.X * cell - minX, b.Y * level, b.Z * cell - minZ);
            }
            Vec3d x = Turn(Vec3d.UnitX, yaw, pitch, roll), y = Turn(Vec3d.UnitY, yaw, pitch, roll), z = Turn(Vec3d.UnitZ, yaw, pitch, roll);
            IEnumerable<(int X, int Y, int Z)> units = b.Units ?? [(0, 0, 0)];
            foreach (var column in units.GroupBy(u => (u.X, u.Z)))
            {
                var levels = column.Select(u => u.Y).Distinct().Order().ToList();
                for (var i = 0; i < levels.Count;)
                {
                    var j = i;
                    while (j + 1 < levels.Count && levels[j + 1] == levels[j] + 1) j++;
                    var count = j - i + 1;
                    var box = new Box
                    {
                        C = origin + x * ((column.Key.X + 0.5) * cell) + y * ((levels[i] + count * 0.5) * level) + z * ((column.Key.Z + 0.5) * cell),
                        X = x, Y = y, Z = z, Hx = cell / 2, Hy = count * level / 2, Hz = cell / 2,
                    };
                    i = j + 1;
                    if (box.C.X < x0 - 2 * cell || box.C.X > x1 + 2 * cell || box.C.Z < z0 - 2 * cell || box.C.Z > z1 + 2 * cell) continue;
                    if (y.Y > 0.9)
                    {
                        // How much land lies over the box's free space, across it.
                        box.Open = new double[Lattice * Lattice];
                        for (var r = 0; r < Lattice; r++)
                            for (var c = 0; c < Lattice; c++)
                            {
                                var top = box.C + x * (box.Hx * (2.0 * c / (Lattice - 1) - 1)) + y * (box.Hy + BlockRound) + z * (box.Hz * (2.0 * r / (Lattice - 1) - 1));
                                box.Open[r * Lattice + c] = 1 - Smooth(BlockOpenFrom, BlockOpenTo, -Ground(top));
                            }
                    }
                    boxes.Add(box);
                }
            }
        }
    }

    /// <summary>How far a point is from the nearest block's box in plan (0: over or under one; large: none near).</summary>
    private double BoxAway(double x, double z)
    {
        var cell = CellAt(x, z);
        if (cell < 0 || boxCells[cell] is not { } near) return double.MaxValue;
        var least = double.MaxValue;
        foreach (var i in near)
        {
            var b = boxes[i];
            double dx = x - b.C.X, dz = z - b.C.Z;
            double ox = Math.Max(Math.Abs(dx * b.X.X + dz * b.X.Z) - b.Hx, 0), oz = Math.Max(Math.Abs(dx * b.Z.X + dz * b.Z.Z) - b.Hz, 0);
            least = Math.Min(least, Math.Sqrt(ox * ox + oz * oz));
        }
        return least;
    }

    /// <summary>How far a point is outside a box, given how far it is outside each pair of its faces (negative: inside, to the nearest face).</summary>
    private static double Outside(double ox, double oy, double oz)
    {
        double px = Math.Max(ox, 0), py = Math.Max(oy, 0), pz = Math.Max(oz, 0);
        return Math.Sqrt(px * px + py * py + pz * pz) + Math.Min(Math.Max(ox, Math.Max(oy, oz)), 0);
    }

    /// <summary>
    /// The blocks' free space at a point (negative in it; large: none near), and their grid units as they are. The free
    /// space of a box: the box grown by BlockRound to the sides and above, rounded all round, its floor BlockDrop under
    /// the units'. Where the land over it is thin, also all over its floor, beside it over a level verge and a slope
    /// rising from it, up to a height that comes down to the floor as the cover gets thick (as an open cut of a road).
    /// </summary>
    private (double Room, double Raw) Blocks(in Vec3d p, int[] near)
    {
        const double lift = (BlockRound - BlockDrop) / 2;
        double room = double.MaxValue, raw = double.MaxValue;
        foreach (var i in near)
        {
            var b = boxes[i];
            double dx = p.X - b.C.X, dy = p.Y - b.C.Y, dz = p.Z - b.C.Z;
            double qx = dx * b.X.X + dy * b.X.Y + dz * b.X.Z, qy = dx * b.Y.X + dy * b.Y.Y + dz * b.Y.Z, qz = dx * b.Z.X + dy * b.Z.Y + dz * b.Z.Z;
            double ox = Math.Abs(qx) - b.Hx, oz = Math.Abs(qz) - b.Hz;
            if (ox > BoxReach || oz > BoxReach || qy < -b.Hy - BoxReach) continue;
            raw = Math.Min(raw, Outside(ox, Math.Abs(qy) - b.Hy, oz));
            // (A box whose floor lies BlockRound less BlockDrop over the units', and all within BlockRound of it.)
            var space = Outside(ox, Math.Abs(qy - lift) - (b.Hy - lift), oz) - BlockRound;
            if (b.Open is { } lattice)
            {
                double u = Math.Clamp((qx + b.Hx) / (2 * b.Hx), 0, 1) * (Lattice - 1), v = Math.Clamp((qz + b.Hz) / (2 * b.Hz), 0, 1) * (Lattice - 1);
                int iu = Math.Min((int)u, Lattice - 2), iv = Math.Min((int)v, Lattice - 2);
                double fu = u - iu, fv = v - iv;
                var open = (lattice[iv * Lattice + iu] * (1 - fu) + lattice[iv * Lattice + iu + 1] * fu) * (1 - fv)
                    + (lattice[(iv + 1) * Lattice + iu] * (1 - fu) + lattice[(iv + 1) * Lattice + iu + 1] * fu) * fv;
                if (open > 1e-3)
                {
                    // Over the floor, the verge and the slope; within the slope's reach; under the height the opening is closed at.
                    double px = Math.Max(ox, 0), pz = Math.Max(oz, 0);
                    double h = qy + b.Hy + BlockDrop, beside = Math.Sqrt(px * px + pz * pz) + Math.Min(Math.Max(ox, oz), 0) - BlockRound;
                    var ceiling = open < 1 - 1e-6 ? (2 * b.Hy + BlockDrop + BlockRound) * open / (1 - open) : double.MaxValue;
                    var cut = Math.Max(Math.Max(-h, (beside * CutSlope - h) / Math.Sqrt(1 + CutSlope * CutSlope)), Math.Max(beside - CutReach, h - ceiling));
                    space = Math.Min(space, cut);
                }
            }
            room = Math.Min(room, space);
        }
        return (room, raw);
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
        double d0 = Vec3d.Dot(p - run.O[k], run.T[k]), d1 = Vec3d.Dot(p - run.O[k + 1], run.T[k + 1]);
        if (!Between(d0, d1, !run.Closed && k == 0, !run.Closed && k == run.Count - 2)) { section = default; return false; }
        Cross(run, k, p, d0, d1, out section);
        return true;
    }

    /// <summary>
    /// Whether a point lies between a ring pair's planes, given how far it is beyond each (d0, d1): or, at an open
    /// road's first or last pair, no more than EndReach beyond the end.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool Between(double d0, double d1, bool first, bool last)
    {
        if (d0 < 0) return first && !(d0 < -EndReach) && !(d1 >= 0);
        if (d1 >= 0) return last && !(d1 > EndReach);
        return true;
    }

    /// <summary>The cross-section at a point that lies between the pair's planes (Between), d0 and d1 beyond them.</summary>
    private static void Cross(Run run, int k, in Vec3d p, double d0, double d1, out Section section)
    {
        section = default;
        // (Just beyond an open road's end: its end's own cross-section, End metres behind the point.)
        bool before = d0 < 0, after = !before && d1 >= 0;
        var t = before ? 0 : after ? 1 : d0 / (d0 - d1);
        // The plane through the point between the two rings' planes, and right and up in it.
        var n = (run.T[k] * (1 - t) + run.T[k + 1] * t).Normalized();
        var right = Vec3d.Lerp(run.X[k], run.X[k + 1], t);
        right = (right - n * Vec3d.Dot(right, n)).Normalized();
        var up = Vec3d.Cross(n, right) * run.Sign[k];
        int deck = run.Deck, count = deck + run.Vault, fours = (count + 3) & ~3;
        Span<double> x = stackalloc double[fours], y = stackalloc double[fours];
        double[] fromX = run.Px[k], fromY = run.Py[k], fromZ = run.Pz[k], toX = run.Px[k + 1], toY = run.Py[k + 1], toZ = run.Pz[k + 1];
        double[] a = run.A[k], b = run.B[k];
        // Where the line between the two rings' points passes through that plane. (Four points at a time where the
        // machine can: the same sums in the same order as one at a time, so the same numbers to the last bit.)
        if (Vector256.IsHardwareAccelerated && fromX.Length >= fours && toX.Length >= fours && a.Length >= fours)
        {
            Vector256<double> tt4 = Vector256.Create(t), rest4 = Vector256.Create(1 - t), least4 = Vector256.Create(1e-12);
            Vector256<double> px4 = Vector256.Create(p.X), py4 = Vector256.Create(p.Y), pz4 = Vector256.Create(p.Z);
            Vector256<double> rx4 = Vector256.Create(right.X), ry4 = Vector256.Create(right.Y), rz4 = Vector256.Create(right.Z);
            Vector256<double> ux4 = Vector256.Create(up.X), uy4 = Vector256.Create(up.Y), uz4 = Vector256.Create(up.Z);
            ref double a0 = ref MemoryMarshal.GetArrayDataReference(a), b0 = ref MemoryMarshal.GetArrayDataReference(b);
            ref double fx0 = ref MemoryMarshal.GetArrayDataReference(fromX), fy0 = ref MemoryMarshal.GetArrayDataReference(fromY), fz0 = ref MemoryMarshal.GetArrayDataReference(fromZ);
            ref double tx0 = ref MemoryMarshal.GetArrayDataReference(toX), ty0 = ref MemoryMarshal.GetArrayDataReference(toY), tz0 = ref MemoryMarshal.GetArrayDataReference(toZ);
            ref double x0 = ref MemoryMarshal.GetReference(x), y0 = ref MemoryMarshal.GetReference(y);
            for (nuint j = 0; j < (nuint)fours; j += 4)
            {
                Vector256<double> a4 = Vector256.LoadUnsafe(ref a0, j), b4 = Vector256.LoadUnsafe(ref b0, j);
                var den4 = a4 * rest4 + b4 * tt4;
                var s4 = Vector256.ConditionalSelect(Vector256.GreaterThan(den4, least4), tt4 * b4 / den4, tt4);
                Vector256<double> fx4 = Vector256.LoadUnsafe(ref fx0, j), fy4 = Vector256.LoadUnsafe(ref fy0, j), fz4 = Vector256.LoadUnsafe(ref fz0, j);
                var qx4 = fx4 + (Vector256.LoadUnsafe(ref tx0, j) - fx4) * s4 - px4;
                var qy4 = fy4 + (Vector256.LoadUnsafe(ref ty0, j) - fy4) * s4 - py4;
                var qz4 = fz4 + (Vector256.LoadUnsafe(ref tz0, j) - fz4) * s4 - pz4;
                (qx4 * rx4 + qy4 * ry4 + qz4 * rz4).StoreUnsafe(ref x0, j);
                (qx4 * ux4 + qy4 * uy4 + qz4 * uz4).StoreUnsafe(ref y0, j);
            }
        }
        else
            for (var j = 0; j < count; j++)
            {
                var den = a[j] * (1 - t) + b[j] * t;
                var s = den > 1e-12 ? t * b[j] / den : t;
                double qx = fromX[j] + (toX[j] - fromX[j]) * s - p.X, qy = fromY[j] + (toY[j] - fromY[j]) * s - p.Y, qz = fromZ[j] + (toZ[j] - fromZ[j]) * s - p.Z;
                x[j] = qx * right.X + qy * right.Y + qz * right.Z;
                y[j] = qx * up.X + qy * up.Y + qz * up.Z;
            }
        double l = Math.Sqrt(x[0] * x[0] + y[0] * y[0]), r = Math.Sqrt(x[deck - 1] * x[deck - 1] + y[deck - 1] * y[deck - 1]);
        section.Edge = Math.Min(l, r);
        section.T = t;
        section.End = run.Closed ? double.MaxValue : Math.Min(k == 0 ? d0 : double.MaxValue, k == run.Count - 2 ? -d1 : double.MaxValue);   // (beyond the end: under 0)
        double best = double.MaxValue, side = 1;
        // The driving surface: the nearest point of it, and which side of it.
        Span<double> nearest = stackalloc double[deck - 1], along = stackalloc double[deck - 1];
        Lines(x, y, 0, deck - 1, nearest, along);
        for (var j = 0; j + 1 < deck; j++)
        {
            if (nearest[j] >= best) continue;
            best = nearest[j];
            // (The driven side is to the left of the way from the left edge to the right.)
            double ex = x[j + 1] - x[j], ey = y[j + 1] - y[j];
            side = ex * -y[j] - ey * -x[j] >= 0 ? 1 : -1;
        }
        section.Free = side * Math.Sqrt(best);
        // All else goes by the driving surface alone, from contact to contact as on a road without curbs (`flat`
        // points): the outline's lines through a curb say where the free space ends, not where the road's back is
        // (their backs look out of the road's side), nor which way the road lies.
        int curb = run.Curb, flat = deck - 2 * curb;
        Span<double> fx = stackalloc double[flat + 4], fy = stackalloc double[flat + 4];
        fx[0] = x[0]; fy[0] = y[0]; fx[flat - 1] = x[deck - 1]; fy[flat - 1] = y[deck - 1];
        for (var i = 1; i + 1 < flat; i++) { fx[i] = x[curb + i]; fy[i] = y[curb + i]; }
        // Where on the surface the point is, and which way its back looks there: not of the nearest line alone (behind a
        // surface that bends, the nearest point jumps from line to line, and whatever goes by it would jump with it:
        // flakes of land), but of all the lines about as near, each by how little further off it is.
        {
            Span<double> near = stackalloc double[flat - 1], where = stackalloc double[flat - 1];
            if (curb > 0) Lines(fx, fy, 0, flat - 1, near, where);
            else { nearest.CopyTo(near); along.CopyTo(where); }
            double least = double.MaxValue, back = 1;
            for (var j = 0; j + 1 < flat; j++)
            {
                if (near[j] >= least) continue;
                least = near[j];
                double ex = fx[j + 1] - fx[j], ey = fy[j + 1] - fy[j];
                back = ex * -fy[j] - ey * -fx[j] >= 0 ? 1 : -1;
            }
            least = Math.Sqrt(least);
            section.Over = back * least;
            double sum = 0, at = 0, inset = 0, backUp = 0;
            var limit = (least + Soft) * (least + Soft);
            for (var j = 0; j + 1 < flat; j++)
            {
                if (near[j] >= limit) continue;
                var w = 1 - (Math.Sqrt(near[j]) - least) / Soft;
                w *= w;
                double ex = fx[j + 1] - fx[j], ey = fy[j + 1] - fy[j], l2 = ex * ex + ey * ey, h = where[j];
                double cx = fx[j] + ex * h, cy = fy[j] + ey * h;
                sum += w;
                at += w * (j + h);
                if (j + h > 0 && j + h < flat - 1)
                    inset += w * Math.Min(Math.Sqrt((cx - fx[0]) * (cx - fx[0]) + (cy - fy[0]) * (cy - fy[0])),
                        Math.Sqrt((cx - fx[flat - 1]) * (cx - fx[flat - 1]) + (cy - fy[flat - 1]) * (cy - fy[flat - 1])));
                if (l2 > 1e-18) { var il = 1 / Math.Sqrt(l2); backUp += w * (ey * il * right.Y - ex * il * up.Y); } else backUp -= w * up.Y;
            }
            section.BackUp = backUp / sum;
            section.Across = at / sum / (flat - 1);
            section.Inset = inset / sum;
        }
        // The free space's outline: in it or not (by the crossings of a ray to the right), and how far from the vault.
        var inside = false;
        {
            // (Four lines at a time: which of them pass the level of the point at all; few do.)
            var j = 1;
            if (y[0] > 0 != y[count - 1] > 0 && x[0] + (x[count - 1] - x[0]) * (0 - y[0]) / (y[count - 1] - y[0]) > 0) inside = !inside;
            if (Vector256.IsHardwareAccelerated)
            {
                ref var y0 = ref MemoryMarshal.GetReference(y);
                for (; j + 4 <= count; j += 4)
                {
                    var passing = Vector256.Xor(Vector256.GreaterThan(Vector256.LoadUnsafe(ref y0, (nuint)j), Vector256<double>.Zero), Vector256.GreaterThan(Vector256.LoadUnsafe(ref y0, (nuint)j - 1), Vector256<double>.Zero)).ExtractMostSignificantBits();
                    for (; passing != 0; passing &= passing - 1)
                    {
                        var m = j + System.Numerics.BitOperations.TrailingZeroCount(passing);
                        if (x[m] + (x[m - 1] - x[m]) * (0 - y[m]) / (y[m - 1] - y[m]) > 0) inside = !inside;
                    }
                }
            }
            for (; j < count; j++)
                if (y[j] > 0 != y[j - 1] > 0 && x[j] + (x[j - 1] - x[j]) * (0 - y[j]) / (y[j - 1] - y[j]) > 0) inside = !inside;
        }
        // (The vault's lines, not the driving surface's own: from the right edge round to the last point, and the
        // one from there back to the left edge.)
        double vault;
        {
            int last = count - 1, lines = count - deck;
            double ex = x[0] - x[last], ey = y[0] - y[last], l2 = ex * ex + ey * ey;
            var h = l2 > 1e-18 ? Math.Clamp(-(x[last] * ex + y[last] * ey) / l2, 0, 1) : 0;
            double cx = x[last] + ex * h, cy = y[last] + ey * h;
            vault = Math.Min(double.MaxValue, cx * cx + cy * cy);
            Span<double> far = stackalloc double[lines], where = stackalloc double[lines];
            Lines(x, y, deck - 1, lines, far, where);
            foreach (var d2 in far) vault = Math.Min(vault, d2);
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
            var rightwards = hx * (fx[flat - 1] - fx[0]) + hy * (fy[flat - 1] - fy[0]);
            if (Math.Abs(rightwards) < 1e-9 ? hx < 0 : rightwards < 0) { hx = -hx; hy = -hy; }
            // The road's two sides as seen from above: its edges, or where it is widest (Widest).
            var (wl, wlx, wly) = Widest(fx, fy, flat, -hx, -hy);
            var (wr, wrx, wry) = Widest(fx, fy, flat, hx, hy);
            if (wr <= wl) { wl = 0; wlx = fx[0]; wly = fy[0]; wr = flat - 1; wrx = fx[flat - 1]; wry = fy[flat - 1]; }
            // (On each side: from far up the cut's wall down its slope, along its verge to the road's side and on to
            // the driving surface's next point. Between the two sides the driving surface itself.)
            const double far = 200;
            // (The wall profile: no slope and next to no verge, the cut's side stands upright at the road's. A
            // centimetre of verge is left: a line with two points in one place has no side to be on there.)
            var slope = 1 - (run.Wall[k] + (run.Wall[k + 1] - run.Wall[k]) * t);
            double verge = Math.Max(Verge * slope, 0.01), reach = CutReach * slope;
            Span<double> lx = stackalloc double[5], ly = stackalloc double[5];
            lx[3] = wlx; ly[3] = wly; lx[4] = fx[wl + 1]; ly[4] = fy[wl + 1];
            lx[2] = wlx - hx * verge; ly[2] = wly - hy * verge;
            lx[1] = lx[2] - hx * reach + ux * CutReach * CutSlope; ly[1] = ly[2] - hy * reach + uy * CutReach * CutSlope;
            lx[0] = lx[1] + ux * far; ly[0] = ly[1] + uy * far;
            var leftSide = Signed(lx, ly);
            lx[0] = fx[wr - 1]; ly[0] = fy[wr - 1]; lx[1] = wrx; ly[1] = wry;
            lx[2] = lx[1] + hx * verge; ly[2] = ly[1] + hy * verge;
            lx[3] = lx[2] + hx * reach + ux * CutReach * CutSlope; ly[3] = ly[2] + hy * reach + uy * CutReach * CutSlope;
            lx[4] = lx[3] + ux * far; ly[4] = ly[3] + uy * far;
            var rightSide = Signed(lx, ly);
            var nearer = Math.Abs(leftSide) <= Math.Abs(rightSide) ? leftSide : rightSide;
            if (wl == 0 && wr == flat - 1) section.Clear = Math.Abs(nearer) <= Math.Abs(section.Over) + 1e-12 ? nearer : section.Over;
            else
            {
                // A road bulging out over its edges: the whole line as one, with only the part of the driving surface
                // between the two sides (what is tucked in under them is not seen from above, and all the land under it
                // would count as lying over the road).
                Span<double> wx = stackalloc double[flat + 8], wy = stackalloc double[flat + 8];
                var m = 0;
                wx[m] = wlx - hx * (verge + reach) + ux * (CutReach * CutSlope + far); wy[m++] = wly - hy * (verge + reach) + uy * (CutReach * CutSlope + far);
                wx[m] = wlx - hx * (verge + reach) + ux * CutReach * CutSlope; wy[m++] = wly - hy * (verge + reach) + uy * CutReach * CutSlope;
                wx[m] = wlx - hx * verge; wy[m++] = wly - hy * verge;
                wx[m] = wlx; wy[m++] = wly;
                for (var j = wl + 1; j < wr; j++) { wx[m] = fx[j]; wy[m++] = fy[j]; }
                wx[m] = wrx; wy[m++] = wry;
                wx[m] = wrx + hx * verge; wy[m++] = wry + hy * verge;
                wx[m] = wrx + hx * (verge + reach) + ux * CutReach * CutSlope; wy[m++] = wry + hy * (verge + reach) + uy * CutReach * CutSlope;
                wx[m] = wrx + hx * (verge + reach) + ux * (CutReach * CutSlope + far); wy[m++] = wry + hy * (verge + reach) + uy * (CutReach * CutSlope + far);
                section.Clear = Signed(wx[..m], wy[..m]);
            }
            section.Height = -Math.Max(ux * wlx + uy * wly, ux * wrx + uy * wry);
            section.Open = true;
            double outLeft = wlx * hx + wly * hy, outRight = -(wrx * hx + wry * hy);
            if (outLeft > 0) { section.Beside = true; section.Out = outLeft; section.Rise = -(ux * wlx + uy * wly); section.Outward = -(right * hx + up * hy); }
            else if (outRight > 0) { section.Beside = true; section.Out = outRight; section.Rise = -(ux * wrx + uy * wry); section.Outward = right * hx + up * hy; }
        }
    }

    /// <summary>
    /// Of each line from one point to the next (`lines` of them, from point `first`): how near it comes to the origin
    /// (the distance's square) and where along it that is (0 at its first point, 1 at its second). Four lines at a
    /// time where the machine can: the same sums in the same order as one at a time, the same numbers to the last bit.
    /// </summary>
    private static void Lines(ReadOnlySpan<double> x, ReadOnlySpan<double> y, int first, int lines, Span<double> nearest, Span<double> along)
    {
        var j = 0;
        if (Vector256.IsHardwareAccelerated && x.Length > first + lines && y.Length > first + lines && nearest.Length >= lines && along.Length >= lines)
        {
            ref double x0 = ref System.Runtime.CompilerServices.Unsafe.Add(ref MemoryMarshal.GetReference(x), first), y0 = ref System.Runtime.CompilerServices.Unsafe.Add(ref MemoryMarshal.GetReference(y), first);
            ref double n0 = ref MemoryMarshal.GetReference(nearest), h0 = ref MemoryMarshal.GetReference(along);
            Vector256<double> tiny = Vector256.Create(1e-18), one = Vector256.Create(1.0), zero = Vector256<double>.Zero, minus = Vector256.Create(-0.0);
            for (; j + 4 <= lines; j += 4)
            {
                Vector256<double> xa = Vector256.LoadUnsafe(ref x0, (nuint)j), ya = Vector256.LoadUnsafe(ref y0, (nuint)j);
                Vector256<double> ex = Vector256.LoadUnsafe(ref x0, (nuint)j + 1) - xa, ey = Vector256.LoadUnsafe(ref y0, (nuint)j + 1) - ya, l2 = ex * ex + ey * ey;
                // (The sign turned by its bit, as a number's own minus does. Kept within 0 and 1 as Math.Clamp does.)
                var h = Vector256.Xor(xa * ex + ya * ey, minus) / l2;
                h = Vector256.ConditionalSelect(Vector256.LessThan(h, zero), zero, Vector256.ConditionalSelect(Vector256.GreaterThan(h, one), one, h));
                h = Vector256.ConditionalSelect(Vector256.GreaterThan(l2, tiny), h, zero);
                Vector256<double> cx = xa + ex * h, cy = ya + ey * h;
                (cx * cx + cy * cy).StoreUnsafe(ref n0, (nuint)j);
                h.StoreUnsafe(ref h0, (nuint)j);
            }
        }
        for (; j < lines; j++)
        {
            var i = first + j;
            double ex = x[i + 1] - x[i], ey = y[i + 1] - y[i], l2 = ex * ex + ey * ey;
            var h = l2 > 1e-18 ? Math.Clamp(-(x[i] * ex + y[i] * ey) / l2, 0, 1) : 0;
            double cx = x[i] + ex * h, cy = y[i] + ey * h;
            nearest[j] = cx * cx + cy * cy;
            along[j] = h;
        }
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
        Span<double> nearest = stackalloc double[x.Length - 1], along = stackalloc double[x.Length - 1];
        Lines(x, y, 0, x.Length - 1, nearest, along);
        for (var j = 0; j + 1 < x.Length; j++)
        {
            if (nearest[j] >= best) continue;
            best = nearest[j]; segment = j; at = along[j];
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

    /// <summary>What the field is made of at a point: the land with its roads and blocks (negative inside), and how far the point is in a road's free space or a block (negative in it; large: in none).</summary>
    private readonly record struct Sample(double F, double Room);
    // (Room: the roads' free space and the blocks' grid units alike.)

    /// <summary>(Debug, for TMSPLINE_CONFORM_COLUMN: the last point's shift to the roads' edges: how much of it, the pieces' mean, the land's field after it.)</summary>
    private double dbgMost, dbgMean, dbgLand, dbgBank, dbgCut, dbgThin, dbgRoom;
    private Sample At(in Vec3d p, double g)
    {
        var cell = CellAt(p.X, p.Z);
        if (cell < 0) return new Sample(g, double.MaxValue);
        var sample = Roads(p, g, cell, out var edge2);
        if (boxCells[cell] is not { } near) return sample;
        var (room, raw) = Blocks(p, near);
        if (room == double.MaxValue) return sample;
        // The land with its roads less the blocks' free space, rounded where that leaves the hillside. No rounding at
        // a road's edge (the rounding takes a little land away on both sides of the line it rounds, and with a block's
        // free space close by the land no longer lay on the road's edge): its radius is no more than the way there.
        double b = -room, m = Math.Max(sample.F, b);
        var lip = edge2 < Lip * Lip ? Math.Sqrt(edge2) : Lip;
        if (lip < 1e-9) return new Sample(m, Math.Min(sample.Room, raw));
        var h = Math.Max(lip - Math.Abs(sample.F - b), 0) / lip;
        return new Sample(m + h * h * lip * 0.25, Math.Min(sample.Room, raw));
    }

    /// <summary>The land with its roads at a point of a plan square.</summary>
    /// <param name="edge2">How far the point is from the nearest piece the ground is shifted to (a road's edge, an open road's last line across), squared; large from Shoulder on.</param>
    private Sample Roads(in Vec3d p, double g, int cell, out double edge2)
    {
        var land = g;
        edge2 = double.MaxValue;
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
                if (d2 < edge2) edge2 = d2;
                var shift = s.Da + (s.Db - s.Da) * h;
                // (Right at a piece: the ground's field at the very point on it, so the land passes through the piece exactly.)
                if (d2 < 1) shift += (1 - Smooth(0.25, 1, d2)) * (Ground(new Vec3d(s.A.X + h * s.AB.X, s.A.Y + h * s.AB.Y, s.A.Z + h * s.AB.Z)) - shift);
                // (All of it at the piece, none Shoulder metres away, smoothly: by the distance's square, no root.)
                var fall = 1 - d2 * (1 / (Shoulder * Shoulder));
                var w = Pull(shift, s.Wa + (s.Wb - s.Wa) * h, s.Fa + (s.Fb - s.Fa) * h) * fall * fall * fall;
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
        double room = double.MaxValue, rawRoom = double.MaxValue, lip = 0, cut = double.MaxValue, thin = double.MinValue, bank = double.MaxValue;
        var shifted = g - land;
        if (slabCells[cell] is { } slabs)
        {
            double under = 0, underValue = 0;
            foreach (ref readonly var f in slabs.AsSpan())
            {
                if (p.Y < f.Lo || p.Y > f.Hi) continue;
                ref readonly var e = ref planes[f.Pair];
                double d0 = (p.X - e.O0.X) * e.T0.X + (p.Y - e.O0.Y) * e.T0.Y + (p.Z - e.O0.Z) * e.T0.Z, d1 = (p.X - e.O1.X) * e.T1.X + (p.Y - e.O1.Y) * e.T1.Y + (p.Z - e.O1.Z) * e.T1.Z;
                if (!Between(d0, d1, e.First, e.Last)) continue;
                var run = runs[f.Run];
                Cross(run, f.K, p, d0, d1, out var c);
                // (A dam: what lies under the driving surface, between the banks falling from its two edges: behind it
                // where its back looks down, and not out beyond the road's sides.)
                if (c.Over < 0 && c.Inset > 0 && c.End >= 0 && c.Open && !c.Beside && c.BackUp < -0.2 && run.Dam[f.K] + (run.Dam[f.K + 1] - run.Dam[f.K]) * c.T >= 0.5) bank = Math.Min(bank, c.Over);
                if (c.Over < 0 && c.Inset > 0)
                {
                    // Behind the driving surface the land is drawn up to it: where the land's own surface comes close
                    // (an embankment, an abutment; not by how far the point is from the road, or land would hang
                    // under a bridge), and on a back that looks up (a pipe's roof in a hillside) a layer of it, so
                    // that the hill ends at the roof's edge and not somewhere on it.
                    var pull = (run.PullLeft[f.K] + (run.PullRight[f.K] - run.PullLeft[f.K]) * c.Across) * (1 - c.T) + (run.PullLeft[f.K + 1] + (run.PullRight[f.K + 1] - run.PullLeft[f.K + 1]) * c.Across) * c.T;
                    var fromEnd = run.FromEnd[f.K] + (run.FromEnd[f.K + 1] - run.FromEnd[f.K]) * c.T;
                    var close = Filled(Math.Max(land, 0) - c.Over, run.Fill[f.K] + (run.Fill[f.K + 1] - run.Fill[f.K]) * c.T);
                    var layer = pull * (1 - Smooth(UnderFrom, UnderTo, -c.Over));
                    var w = Smooth(0, 1, c.Inset) * Smooth(0, 1, fromEnd) * (close + Smooth(0, 0.3, c.BackUp) * (layer - close));
                    if (w > under) { under = w; underValue = c.Over; }
                }
                // The free space, its vault a little larger than needed (the land's triangles cut a hollow's corners by
                // as much as they may lie off it), not so at the road's edges.
                var more = margin * Smooth(0, 1, c.Edge);
                double surface = Math.Abs(c.Free), raw = c.Inside ? -Math.Min(surface, c.Vault) : Math.Min(surface, c.Vault);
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
        // The dams' banks: under a slope falling from any place on a dammed road's edge. (Of each piece the place
        // nearest in plan and its two ends: on a steep road the highest slope over a point comes from further up.)
        if (bankCells[cell] is { } dams)
        {
            const double fall = 1 / DamSlope;
            var norm = 1 / Math.Sqrt(1 + fall * fall);
            foreach (var i in dams)
            {
                var (ea, eb) = banks[i];
                double ex = eb.X - ea.X, ez = eb.Z - ea.Z, qx = p.X - ea.X, qz = p.Z - ea.Z, l2 = ex * ex + ez * ez;
                var h = l2 > 1e-12 ? Math.Clamp((qx * ex + qz * ez) / l2, 0, 1) : 0;
                double dx = qx - h * ex, dz = qz - h * ez;
                double at = ea.Y + (eb.Y - ea.Y) * h, slope = at - Math.Sqrt(dx * dx + dz * dz) * fall;
                slope = Math.Max(slope, Math.Max(ea.Y - Math.Sqrt(qx * qx + qz * qz) * fall, eb.Y - Math.Sqrt((qx - ex) * (qx - ex) + (qz - ez) * (qz - ez)) * fall));
                // (No deeper than DamMost under the piece.)
                bank = Math.Min(bank, Math.Max((p.Y - slope) * norm, Math.Min(ea.Y, eb.Y) - DamMost - p.Y));
            }
        }
        if (bank < land) land = bank;
        dbgBank = bank; dbgCut = cut; dbgThin = thin; dbgRoom = room;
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
            if (c.End > -0.03 && c.Free < over && c.Free > -under && (c.Inset > inset || (inset < 0 && c.Edge < -inset))) return true;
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
            // (Its middle in the free space, with its corners in the slab: it spans a hollow corner of the outline,
            // which lies in the road's body (the one in a curb). Which way it looks says nothing there.)
            if (c.Inside && c.Free > 0.04) return true;
            if (!Cross(run, f.K, ahead, out var d) || d.Free > c.Free + 0.04) return true;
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
        terrain.AddBlocks(map);
        double low = lowest, high = highest;
        foreach (var run in terrain.runs)
            foreach (var side in run.Contact)
                foreach (var p in side)
                    if (p.X > terrain.x0 && p.X < terrain.x1 && p.Z > terrain.z0 && p.Z < terrain.z1) { low = Math.Min(low, p.Y); high = Math.Max(high, p.Y); }
        terrain.bottom = low - 24;
        terrain.Index();
        Time($"{terrain.runs.Count} roads, {terrain.runs.Sum(r => r.Count)} rings, {terrain.pieces.Count} pieces, {terrain.boxes.Count} boxes of blocks");
        // (Near a block as near a road: the triangles keep as close to the surface.)
        var roadsAway = away;
        away = (x, z) => MathF.Min(roadsAway(x, z), (float)Math.Min(terrain.BoxAway(x, z), 1e6));

        // The field that is meshed: the land with its roads, what comes after them, in a block (its sides and floor are
        // left out afterwards).
        long calls = 0, ticks = 0, groundTicks = 0;
        // (Asked once: the field is called millions of times, and asking the environment each time took a tenth of the whole build.)
        var stats = Stats;
        var timed = stats && Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_TIMED") == "on";
        Func<Vector3, float>? late = after?.Invoke(q => (float)terrain.At(new Vec3d(q.X, q.Y, q.Z), ground(q)).F);
        // (The mesher asks for the same point again and again, mostly soon after: the last answers are kept, few
        // enough of them to be at hand. A larger store finds a few more, and takes longer to look in than it saves.)
        const int kept0 = 1 << 14;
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
            if (stats && calls % 2_000_000 == 0) Console.WriteLine($"  [conform] ... {calls / 1_000_000} million field values after {clock.ElapsedMilliseconds} ms");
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
            Console.WriteLine($"  [probe] land after the shift {terrain.dbgLand:0.###}, bank {terrain.dbgBank:0.###}, room {terrain.dbgRoom:0.###}, cut {terrain.dbgCut:0.###}, thin {terrain.dbgThin:0.###}");
            var cell = terrain.CellAt(p.X, p.Z);
            if (cell >= 0 && terrain.bankCells[cell] is { } dams)
                foreach (var i in dams)
                    Console.WriteLine($"  [probe] bank {i}: ({terrain.banks[i].A.X:0.#}, {terrain.banks[i].A.Y:0.#}, {terrain.banks[i].A.Z:0.#}) to ({terrain.banks[i].B.X:0.#}, {terrain.banks[i].B.Y:0.#}, {terrain.banks[i].B.Z:0.#})");
            if (cell >= 0 && terrain.slabCells[cell] is { } slabs)
                foreach (var f in slabs)
                {
                    var run = terrain.runs[f.Run];
                    if (p.Y < f.Lo || p.Y > f.Hi) { continue; }
                    if (!Cross(run, f.K, p, out var c)) continue;
                    Console.WriteLine($"  [probe] road {f.Run} ring {f.K} t {c.T:0.##}: over {c.Over:0.###} free {c.Free:0.###} inset {c.Inset:0.##} across {c.Across:0.##} inside {c.Inside} vault {c.Vault:0.##} edge {c.Edge:0.##} | open {c.Open} clear {c.Clear:0.###} height {c.Height:0.##} beside {c.Beside} out {c.Out:0.##} rise {c.Rise:0.##} | gates L {run.OpenLeft[f.K]:0.##} R {run.OpenRight[f.K]:0.##} pull L {run.PullLeft[f.K]:0.##} R {run.PullRight[f.K]:0.##}");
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
        foreach (var slice in (Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_SLICE") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))   // (several: with ; between them)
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
                // (TMSPLINE_CONFORM_DEEP=on lists them all: the free space includes the roads' own bodies, where the land is out of sight, so which of them show is for a check against the roads' meshes.)
                if (deepest < -0.05 && Environment.GetEnvironmentVariable("TMSPLINE_CONFORM_DEEP") == "on")
                    Console.WriteLine(FormattableString.Invariant($"  [deep] {-deepest:0.000} {at.X:0.000} {at.Y:0.000} {at.Z:0.000}"));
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
            // (EdgeKeyComparer: two vertex numbers side by side in a long make a poor hash as they are, and this
            // table took a second.)
            var across = new Dictionary<long, (int First, int Second, int Count)>(triangles.Length, EdgeKeyComparer.Instance);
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
