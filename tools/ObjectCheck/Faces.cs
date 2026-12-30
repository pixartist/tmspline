using System.Numerics;
using TmSpline.Core.Geometry;
using TmSpline.Core.Model;

// Per material of a track's road mesh: how many triangles, which way they are wound against their normals (every
// triangle of a mesh must agree, or some faces show from the wrong side), and how many have no area in the lightmap.
// Usage: ObjectCheck --faces <track.json> [track index]
static class Faces
{
    public static void Run(string path, int trackIndex)
    {
        var map = TrackJson.ParseMap(File.ReadAllText(path));
        var track = map.Tracks[trackIndex];
        track.SyncSegments();
        var rings = TrackSampler.Sample(track, MeshQualities.Sampler(MeshQualities.Default));
        var rows = new SortedDictionary<string, (int Count, int Front, int Back, int Flat, double MinDot)>();
        foreach (var chunk in RoadMeshBuilder.Build(track, rings, Vec3d.Zero, "Road"))
            foreach (var t in chunk.Triangles)
            {
                var (a, b, c) = (chunk.Positions[t.A], chunk.Positions[t.B], chunk.Positions[t.C]);
                var cross = Vector3.Cross(b - a, c - a);
                var normal = Vector3.Normalize(chunk.Normals[t.A] + chunk.Normals[t.B] + chunk.Normals[t.C]);
                var dot = cross.Length() < 1e-9f ? 0 : Vector3.Dot(Vector3.Normalize(cross), normal);
                var (la, lb, lc) = (chunk.Uv1[t.A], chunk.Uv1[t.B], chunk.Uv1[t.C]);
                var area = Math.Abs((lb.X - la.X) * (lc.Y - la.Y) - (lb.Y - la.Y) * (lc.X - la.X)) / 2;
                var name = chunk.Materials[t.Material].Name;
                var row = rows.GetValueOrDefault(name, (0, 0, 0, 0, 1.0));
                rows[name] = (row.Item1 + 1, row.Item2 + (dot > 0 ? 1 : 0), row.Item3 + (dot < 0 ? 1 : 0), row.Item4 + (area < 1e-12 ? 1 : 0),
                    Math.Min(row.Item5, Math.Abs(dot)));
            }
        foreach (var (name, r) in rows)
            Console.WriteLine($"{name,-16} {r.Count,6} triangles  wound with the normal {r.Front,6}, against {r.Back,6}  least agreement {r.MinDot:0.00}  flat in the lightmap {r.Flat}");
    }
}
