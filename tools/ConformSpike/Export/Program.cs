// ConformSpike export: a patch of a map for the conforming mesher spike (tools/ConformSpike/mesher).
//   ConformExport --scan map.json                       each track's course: height over the ground, banking, bend
//   ConformExport --patch map.json x0 z0 x1 z1 out.txt  the patch: the ground's heights and the roads' stations in it
//   ConformExport --simplify in.obj out.obj error x0 z0 x1 z1 [flip degrees = 12]
//    the app's own simplifier (MeshSimplifier, borders kept)
//                                                       on the mesher's land, and the result's numbers in the box
// The patch file (text, invariant numbers):
//   ground x0 z0 cell columns rows, then rows*columns heights (holes filled from their neighbours)
//   box x0 z0 x1 z1
//   run <stations> <borders 0/1> <underside 0/1>      (a stretch of one track inside the patch and its margin)
//   per station: left contact (3), right contact (3), outward at the left (3), outward at the right (3),
//                normal at the left (3), normal at the right (3), middle of the deck (3), its normal (3), width,
//                then Deck points across the driving surface, left to right (3 each)
using System.Globalization;
using TmSpline.Core.Geometry;
using TmSpline.Core.Model;

var inv = CultureInfo.InvariantCulture;
if (args[0] == "--simplify")
{
    var mesh = new AdaptiveMesh();
    var raw = new List<System.Numerics.Vector3>(); var remap = new Dictionary<int, int>();
    foreach (var line in File.ReadLines(args[1]))
    {
        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length < 4) continue;
        if (p[0] == "v") raw.Add(new((float)double.Parse(p[1], inv), (float)double.Parse(p[2], inv), (float)double.Parse(p[3], inv)));
        else if (p[0] == "f")
            for (var k = 1; k <= 3; k++)
            {
                var i = int.Parse(p[k], inv) - 1;
                if (!remap.TryGetValue(i, out var j)) { j = mesh.Positions.Count; mesh.Positions.Add(raw[i]); mesh.Pinned.Add(false); remap[i] = j; }
                mesh.Indices.Add(j);
            }
    }
    var error = float.Parse(args[3], inv);
    float sx0 = float.Parse(args[4], inv), sz0 = float.Parse(args[5], inv), sx1 = float.Parse(args[6], inv), sz1 = float.Parse(args[7], inv);
    void Report(string what, AdaptiveMesh m)
    {
        int tris = 0, sliver = 0, tiny = 0, open = 0; var angles = new int[4];
        var use = new Dictionary<(int, int), int>();
        for (var t = 0; t + 2 < m.Indices.Count; t += 3)
        {
            System.Numerics.Vector3 a = m.Positions[m.Indices[t]], b = m.Positions[m.Indices[t + 1]], c = m.Positions[m.Indices[t + 2]];
            var mid = (a + b + c) / 3;
            if (!(mid.X > sx0 && mid.X < sx1 && mid.Z > sz0 && mid.Z < sz1)) continue;
            tris++;
            for (var k = 0; k < 3; k++) { int u = m.Indices[t + k], v = m.Indices[t + (k + 1) % 3]; var key = u < v ? (u, v) : (v, u); use[key] = use.GetValueOrDefault(key) + 1; }
            var area = System.Numerics.Vector3.Cross(b - a, c - a).Length() / 2;
            var q = 4 * MathF.Sqrt(3) * area / ((b - a).LengthSquared() + (c - b).LengthSquared() + (a - c).LengthSquared() + 1e-20f);
            if (q < 0.1f) sliver++;
            if (area < 0.05f) tiny++;
            var least = 180f;
            var pts = new[] { a, b, c };
            for (var k = 0; k < 3; k++)
            {
                var e1 = System.Numerics.Vector3.Normalize(pts[(k + 1) % 3] - pts[k]); var e2 = System.Numerics.Vector3.Normalize(pts[(k + 2) % 3] - pts[k]);
                least = MathF.Min(least, MathF.Acos(Math.Clamp(System.Numerics.Vector3.Dot(e1, e2), -1, 1)) * 180 / MathF.PI);
            }
            angles[least < 5 ? 0 : least < 15 ? 1 : least < 25 ? 2 : 3]++;
        }
        open = use.Count(e => e.Value == 1);
        Console.WriteLine($"{what}: {tris} triangles in the box; slivers {sliver}, under 0.05 m2 {tiny}; smallest angle under 5 deg {angles[0]}, 5-15 {angles[1]}, 15-25 {angles[2]}, over 25 {angles[3]}; open edges {open}");
    }
    Report("before", mesh);
    var simple = MeshSimplifier.Simplify(mesh, 0, error);
    Report($"simplified to {error} m", simple);
    // (Flips over a bend of up to this many degrees; 0: none.)
    var flat = args.Length > 8 ? float.Parse(args[8], inv) : 12;
    if (flat > 0) { MeshSimplifier.ImproveByFlips(simple, flat); Report($"after flips (up to {flat} deg)", simple); }
    using var o = new StreamWriter(args[2]);
    foreach (var p in simple.Positions) o.WriteLine(string.Create(inv, $"v {p.X} {p.Y} {p.Z}"));
    for (var t = 0; t + 2 < simple.Indices.Count; t += 3) o.WriteLine($"f {simple.Indices[t] + 1} {simple.Indices[t + 1] + 1} {simple.Indices[t + 2] + 1}");
    return;
}
var map = TrackJson.ParseMap(File.ReadAllText(args[1]));
var grid = map.Terrain!;

// The ground's heights, holes filled from their neighbours (as VoxelTerrain does).
var heights = (double[])grid.Heights.Clone();
{
    var queue = new Queue<int>();
    for (var i = 0; i < heights.Length; i++) if (!double.IsNaN(heights[i])) queue.Enqueue(i);
    while (queue.Count > 0)
    {
        var i = queue.Dequeue();
        int c = i % grid.Columns, r = i / grid.Columns;
        foreach (var (dc, dr) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            int cc = c + dc, rr = r + dr;
            if (cc < 0 || rr < 0 || cc >= grid.Columns || rr >= grid.Rows) continue;
            var j = rr * grid.Columns + cc;
            if (!double.IsNaN(heights[j])) continue;
            heights[j] = heights[i];
            queue.Enqueue(j);
        }
    }
}
double Ground(double x, double z)
{
    double fx = Math.Clamp((x - grid.X0) / grid.Cell, 0, grid.Columns - 1.001), fz = Math.Clamp((z - grid.Z0) / grid.Cell, 0, grid.Rows - 1.001);
    int c = (int)fx, r = (int)fz;
    double u = fx - c, w = fz - r;
    var i = r * grid.Columns + c;
    return heights[i] * (1 - u) * (1 - w) + heights[i + 1] * u * (1 - w) + heights[i + grid.Columns] * (1 - u) * w + heights[i + grid.Columns + 1] * u * w;
}

if (args[0] == "--scan")
{
    Console.WriteLine($"ground: cell {grid.Cell}, {grid.Columns} x {grid.Rows} from ({grid.X0}, {grid.Z0}), edits {grid.Edits.Length / 5}, smooths {grid.Smooths.Length / 5}");
    for (var ti = 0; ti < map.Tracks.Count; ti++)
    {
        var track = map.Tracks[ti];
        track.SyncSegments();
        var rings = TrackSampler.Sample(track, MeshQualities.Sampler(MeshQuality.Low));
        Console.WriteLine($"track {ti}: {rings.Count} rings, {rings[^1].Distance:0} m, closed {track.Closed}");
        double next = 0;
        foreach (var r in rings)
        {
            if (r.Distance < next) continue;
            next = r.Distance + 20;
            var seg = track.Segments[Math.Clamp(r.Segment, 0, track.Segments.Count - 1)];
            var l = RoadMeshBuilder.EdgeContact(r, seg, -1);
            var rr = RoadMeshBuilder.EdgeContact(r, seg, 1);
            Console.WriteLine(string.Create(inv, $"  {r.Distance,6:0} m  at ({r.Position.X,7:0.0}, {r.Position.Y,6:0.0}, {r.Position.Z,7:0.0})  bank {Math.Asin(Math.Clamp(r.Right.Y, -1, 1)) * 180 / Math.PI,5:0}  up.y {r.Up.Y,5:0.00}  curve {r.Curve * 180 / Math.PI,4:0}  width {r.Width,5:0.0}  ground over L {Ground(l.X, l.Z) - l.Y,6:0.0}  C {Ground(r.Position.X, r.Position.Z) - r.Position.Y,6:0.0}  R {Ground(rr.X, rr.Z) - rr.Y,6:0.0}  {(seg.Borders ? "curbs" : "")} {(seg.Underside ? "" : "no underside")}"));
        }
    }
    return;
}

if (args[0] == "--patch")
{
    double x0 = double.Parse(args[2], inv), z0 = double.Parse(args[3], inv), x1 = double.Parse(args[4], inv), z1 = double.Parse(args[5], inv);
    const double margin = 40;
    const int Deck = 9;
    using var w = new StreamWriter(args[6]);
    string F(double v) => v.ToString("R", inv);
    string V(Vec3d v) => $"{F(v.X)} {F(v.Y)} {F(v.Z)}";
    // The ground: the grid's part under the patch and its margin.
    int c0 = Math.Max(0, (int)Math.Floor((x0 - margin - grid.X0) / grid.Cell) - 2), c1 = Math.Min(grid.Columns - 1, (int)Math.Ceiling((x1 + margin - grid.X0) / grid.Cell) + 2);
    int r0 = Math.Max(0, (int)Math.Floor((z0 - margin - grid.Z0) / grid.Cell) - 2), r1 = Math.Min(grid.Rows - 1, (int)Math.Ceiling((z1 + margin - grid.Z0) / grid.Cell) + 2);
    w.WriteLine($"ground {F(grid.X0 + c0 * grid.Cell)} {F(grid.Z0 + r0 * grid.Cell)} {F(grid.Cell)} {c1 - c0 + 1} {r1 - r0 + 1}");
    for (var r = r0; r <= r1; r++)
        w.WriteLine(string.Join(' ', Enumerable.Range(c0, c1 - c0 + 1).Select(c => F(heights[r * grid.Columns + c]))));
    w.WriteLine($"box {F(x0)} {F(z0)} {F(x1)} {F(z1)}");
    var runs = 0; var stations = 0;
    foreach (var track in map.Tracks)
    {
        track.SyncSegments();
        var rings = TrackSampler.Sample(track, MeshQualities.Sampler(MeshQuality.Low));
        bool In(Ring r) => r.Position.X > x0 - margin && r.Position.X < x1 + margin && r.Position.Z > z0 - margin && r.Position.Z < z1 + margin;
        for (var i = 0; i < rings.Count;)
        {
            if (!In(rings[i])) { i++; continue; }
            var j = i;
            var seg0 = track.Segments[Math.Clamp(rings[i].Segment, 0, track.Segments.Count - 1)];
            while (j + 1 < rings.Count && In(rings[j + 1])) j++;
            if (j - i >= 2)
            {
                w.WriteLine($"run {j - i + 1} {(seg0.Borders ? 1 : 0)} {(seg0.Underside ? 1 : 0)} {Deck}");
                for (var k = i; k <= j; k++)
                {
                    var r = rings[k];
                    var seg = track.Segments[Math.Clamp(r.Segment, 0, track.Segments.Count - 1)];
                    Vec3d World(double x, double y) => r.Right * x + r.Up * y;
                    var sl = RoadMeshBuilder.SurfaceSample(r, -r.Width / 2);
                    var sr = RoadMeshBuilder.SurfaceSample(r, r.Width / 2);
                    var sm = RoadMeshBuilder.SurfaceSample(r, 0);
                    w.WriteLine(string.Join(' ', V(RoadMeshBuilder.EdgeContact(r, seg, -1)), V(RoadMeshBuilder.EdgeContact(r, seg, 1)),
                        V(World(-sl.TX, -sl.TY)), V(World(sr.TX, sr.TY)), V(World(sl.NX, sl.NY)), V(World(sr.NX, sr.NY)),
                        V(r.Position + World(sm.X, sm.Y)), V(World(sm.NX, sm.NY)), F(r.Width),
                        string.Join(' ', Enumerable.Range(0, Deck).Select(d => { var q = RoadMeshBuilder.SurfaceSample(r, (d / (double)(Deck - 1) - 0.5) * r.Width); return V(r.Position + World(q.X, q.Y)); }))));
                    stations++;
                }
                runs++;
            }
            i = j + 1;
        }
    }
    Console.WriteLine($"patch ({x0}, {z0}) to ({x1}, {z1}): ground {c1 - c0 + 1} x {r1 - r0 + 1}, {runs} runs, {stations} stations -> {args[6]}");
}
