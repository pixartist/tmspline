using System.Security.Cryptography;
using System.Text;
using TmSpline.Core.Geometry;
using TmSpline.Core.Model;

// A fingerprint of every track's road mesh in a map (positions, normals, both texture layers, triangles, materials),
// to tell whether a change to the mesh builder leaves existing tracks exactly as they were.
// Usage: ObjectCheck --hash <track.json> ...
static class Hash
{
    public static void Run(string path)
    {
        var map = TrackJson.ParseMap(File.ReadAllText(path));
        var (text, gates, signs) = (new StringBuilder(), new StringBuilder(), new StringBuilder());
        var triangles = 0;
        foreach (var track in map.Tracks)
        {
            track.SyncSegments();
            var rings = TrackSampler.Sample(track, MeshQualities.Sampler(MeshQuality.High));
            foreach (var land in new[] { false, true })
                foreach (var chunk in RoadMeshBuilder.Build(track, rings, Vec3d.Zero, "Road", new RoadMeshSettings { LandSolids = land }))
                {
                    triangles += chunk.Triangles.Count;
                    text.Append(chunk.Name).Append('|').AppendJoin(',', chunk.Materials.Select(m => m.Name + ":" + m.Link)).Append('|')
                        .AppendJoin(';', chunk.Positions).Append('|').AppendJoin(';', chunk.Normals).Append('|')
                        .AppendJoin(';', chunk.Uv0).Append('|').AppendJoin(';', chunk.Uv1).Append('|').AppendJoin(';', chunk.Triangles).Append('\n');
                }
            foreach (var chunk in WaypointBuilder.Build(track, rings, Vec3d.Zero, new RoadMeshSettings()))
                gates.Append(chunk.Name).Append('|').AppendJoin(';', chunk.Positions).Append('\n');
            foreach (var sign in SignBuilder.Signs(track, rings, TrackSampler.SegmentStarts(track), new RoadMeshSettings()))
                signs.Append(sign).Append('\n');
        }
        string Print(StringBuilder b) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(b.ToString())))[..12];
        Console.WriteLine($"road {Print(text)}  gates {Print(gates)}  signs {Print(signs)}  {triangles} triangles  {Path.GetFileName(path)}");
    }
}
