using System.Globalization;
using TmSpline.Core.Geometry;
using TmSpline.Core.Model;

// The lights of a track's road mesh (the lamps under the road curb's lip), built as one item: one line each with
// where it is, which way it shines and which way is up for it (across its direction), in the item's frame. To compare with what the importer made of them:
// Inspect --lights <Item.Gbx> prints the same of an imported item (export with --single).
// Usage: ObjectCheck --lights <track.json> [track index]
static class Lights
{
    public static void Run(string path, int trackIndex)
    {
        var map = TrackJson.ParseMap(File.ReadAllText(path));
        var track = map.Tracks[trackIndex];
        track.SyncSegments();
        foreach (var chunk in MeshQualities.BuildExport(track, MeshQualities.Default, double.PositiveInfinity).Meshes)
            foreach (var l in chunk.Lights)
            {
                var f = System.Numerics.Vector3.Normalize(l.Direction);
                var u = System.Numerics.Vector3.Normalize(l.Up - f * System.Numerics.Vector3.Dot(l.Up, f));
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{l.Position.X:0.000} {l.Position.Y:0.000} {l.Position.Z:0.000}  {f.X:0.00000} {f.Y:0.00000} {f.Z:0.00000}  {u.X:0.00000} {u.Y:0.00000} {u.Z:0.00000}"));
            }
    }
}
