using System.Numerics;
using TmSpline.Core.Geometry;
using TmSpline.Core.Model;

// The road's cross-section at a distance along a track, as the mesh has it: per material the cut lines in the ring's
// own frame (meters to the right of the centre line, up from it) with the texture coordinates at their ends. To compare
// a border style with the game's block it is taken from, and to see what a shape change does to the outline.
// Usage: ObjectCheck --section <track.json> <distance> [left|right|all] [track index]
static class Section
{
    public static void Run(string[] args)
    {
        var map = TrackJson.ParseMap(File.ReadAllText(args[0]));
        var distance = double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
        var side = args.Length > 2 ? args[2] : "right";
        var track = map.Tracks[args.Length > 3 ? int.Parse(args[3]) : 0];
        track.SyncSegments();
        var rings = TrackSampler.Sample(track, MeshQualities.Sampler(MeshQuality.High));
        var chunks = RoadMeshBuilder.Build(track, rings, Vec3d.Zero, "Road", new RoadMeshSettings { WorldSpace = true });
        var ring = TrackObjects.RingAt(rings, distance);
        var half = ring.Width / 2;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Console.WriteLine(string.Create(inv, $"section at {distance:0.##} m: segment {ring.Segment}, width {ring.Width:0.###}, border {track.Segments[ring.Segment].BorderStyle} (borders {track.Segments[ring.Segment].Borders}, scale {ring.BorderScale:0.###}, height {ring.BorderHeight:0.###})"));
        Vec3d D(Vector3 v) => new(v.X, v.Y, v.Z);
        var lines = new SortedDictionary<string, List<string>>();
        foreach (var chunk in chunks)
            foreach (var t in chunk.Triangles)
            {
                var corners = new[] { t.A, t.B, t.C };
                var p = corners.Select(i => D(chunk.Positions[i]) - ring.Position).ToArray();
                if (p.All(v => v.Length > 200)) continue;
                var d = p.Select(v => Vec3d.Dot(v, ring.Tangent)).ToArray();
                var cut = new List<(double X, double Y, Vector2 Uv)>();
                for (var i = 0; i < 3; i++)
                {
                    var j = (i + 1) % 3;
                    if (d[i] < 0 == d[j] < 0) continue;
                    var k = d[i] / (d[i] - d[j]);
                    var q = p[i] + (p[j] - p[i]) * k;
                    cut.Add((Vec3d.Dot(q, ring.Right), Vec3d.Dot(q, ring.Up), Vector2.Lerp(chunk.Uv0[corners[i]], chunk.Uv0[corners[j]], (float)k)));
                }
                if (cut.Count != 2) continue;
                if (cut[0].X > cut[1].X || (cut[0].X == cut[1].X && cut[0].Y > cut[1].Y)) cut.Reverse();
                // In the curb's frame on a level road: out from the road's edge.
                var mid = (cut[0].X + cut[1].X) / 2;
                if (side == "right" && mid < half - 1 || side == "left" && mid > -half + 1) continue;
                string P((double X, double Y, Vector2 Uv) c) => string.Create(inv, $"({(side == "all" ? c.X : Math.Abs(c.X) - half),7:0.000}, {c.Y,7:0.000}) uv ({c.Uv.X,7:0.000}, {c.Uv.Y,6:0.000})");
                var name = chunk.Materials[t.Material].Name;
                if (!lines.TryGetValue(name, out var list)) lines[name] = list = new();
                list.Add($"   {P(cut[0])}  ->  {P(cut[1])}");
            }
        foreach (var (name, list) in lines)
        {
            Console.WriteLine($"== {name}: {list.Count} lines ({(side == "all" ? "right" : "out from the road's edge")}, up, u, v)");
            foreach (var line in list.Distinct().Order()) Console.WriteLine(line);
        }
    }
}
