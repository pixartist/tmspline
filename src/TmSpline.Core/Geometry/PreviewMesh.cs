using System.Text;
using System.Text.Json.Nodes;
using TmSpline.Core.Model;

namespace TmSpline.Core.Geometry;

/// <summary>
/// Builds the exact road mesh that the export uses, as one chunk, packed into a little-endian buffer for the editor:
/// <code>
/// int32 vertexCount, int32 triangleCount, int32 materialCount, float32 trackLength
/// materialCount × (int32 byteLength, utf8 name)        — padded to 4 bytes
/// float32[vertexCount*3] positions, float32[vertexCount*3] normals, float32[vertexCount*2] uv0 (the export's base UVs)
/// float32[vertexCount*2] (distance, across) on the driving surface, NaN elsewhere (for placing objects)
/// int32[triangleCount*3] indices, int32[triangleCount] material, int32[triangleCount] segment
/// int32 pointCount, pointCount × float32[6] (tangent xyz, up xyz) — the exact road frame at each spline point
/// int32 effectCount, effectCount × (float32[9] center xyz + direction xyz + road direction xyz, int32 effect) — one per boost piece
/// int32 segmentCount, float32[segmentCount+1] distance where each segment starts (the last entry is the track length)
/// int32 objectCount, objectCount × (float32[11] position xyz + normal xyz + tangent xyz + distance + across, int32 placed)
/// </code>
/// </summary>
public static class PreviewMesh
{
    /// <summary>
    /// What of a track's preview does not depend on its items: the sampled road, its mesh with the race gates, the gates
    /// of our own and the signs, packed as the buffer wants them, and the buffer's parts about the road's frames, boosts
    /// and segments. Kept from one build to the next (see <see cref="RoadOf"/>), so that moving, turning or recolouring
    /// an item does not build the road again: on a long, wide road that is nearly all of a build's time.
    /// </summary>
    private sealed class Road
    {
        public required string Key { get; init; }
        public required bool Coarse { get; init; }
        public required List<Ring> Rings { get; init; }
        public required double[] SegmentStarts { get; init; }
        public required RoadMeshSettings Settings { get; init; }
        public required List<TmMaterial> Materials { get; init; }
        public required int Vertices { get; init; }
        public required int Triangles { get; init; }
        public required byte[] Positions { get; init; }
        public required byte[] Normals { get; init; }
        public required byte[] Uv0 { get; init; }
        public required byte[] Surface { get; init; }
        public required byte[] Indices { get; init; }
        public required byte[] TriangleMaterials { get; init; }
        public required byte[] TriangleSegments { get; init; }
        /// <summary>The point frames, the boost pieces and the segment starts, as they follow the mesh in the buffer.</summary>
        public required byte[] Tail { get; init; }
    }

    /// <summary>The roads built last, the latest first (a drag builds coarse ones, then the exact one; a map has several tracks).</summary>
    private static readonly List<Road> Roads = new();
    private const int RoadsKept = 6;

    /// <summary>
    /// The track without its items: of the objects only those that are not items, each with its number in the list (the
    /// mesh tells the objects apart by it). Two tracks with the same key have the same road, so placing, moving, changing
    /// or removing an item leaves the key as it is, unless removing it gives another object of the road a new number.
    /// </summary>
    private static string RoadKey(string trackJson)
    {
        var node = JsonNode.Parse(trackJson);
        if (node is JsonObject track && track["objects"] is JsonArray objects)
        {
            var others = new JsonArray();
            for (var i = 0; i < objects.Count; i++)
                if (!(objects[i] is JsonObject o && o["kind"] is JsonValue kind && kind.TryGetValue<string>(out var name) && name == "Item"))
                    others.Add((JsonNode)new JsonObject { ["number"] = i, ["object"] = objects[i]?.DeepClone() });
            track["objects"] = others;
        }
        return node?.ToJsonString() ?? trackJson;
    }

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        write(w);
        w.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// The track's road for the preview: the one kept when only items have changed since, else built now. Where a coarse
    /// road is asked for and only the exact one is kept, that one is given: it is there already, and the better one.
    /// </summary>
    private static Road RoadOf(string trackJson, Track track, bool coarse)
    {
        var key = RoadKey(trackJson);
        lock (Roads)
        {
            var at = Roads.FindIndex(r => r.Key == key && r.Coarse == coarse);
            if (at < 0 && coarse) at = Roads.FindIndex(r => r.Key == key);
            if (at >= 0)
            {
                var kept = Roads[at];
                Roads.RemoveAt(at);
                Roads.Insert(0, kept);
                return kept;
            }
        }
        var sampler = coarse ? new SamplerSettings { MaxStep = 8, MaxAngleDegrees = 8 } : MeshQualities.Sampler(MeshQuality.Low);
        var rings = TrackSampler.Sample(track, sampler);
        var settings = new RoadMeshSettings { MaxChunkLength = double.PositiveInfinity, WorldSpace = true, MaxColumnAngleDegrees = MeshQualities.ColumnAngleDegrees(MeshQuality.Low) };
        if (coarse)
        {
            settings.ColumnWidth = 8;
            settings.MaxColumnAngleDegrees = 22.5;
        }
        var chunks = rings.Count >= 2
            ? RoadMeshBuilder.Build(track, rings, Vec3d.Zero, "Preview", settings)
            : new List<MeshChunk>();
        // Race gates as they will be exported (their triggers are invisible and not part of the preview).
        var segmentStarts = TrackSampler.SegmentStarts(track);
        if (rings.Count >= 2)
        {
            chunks.AddRange(WaypointBuilder.Build(track, rings, Vec3d.Zero, settings));
            // Effect and car gates of our own (the game's gate blocks are shown by the editor).
            chunks.AddRange(GateObjects.Custom(track, rings, segmentStarts, Vec3d.Zero, settings, "EffectGate"));
            // Stand-ins for the game's curve signs the export places.
            if (SignBuilder.Preview(track, rings, segmentStarts, settings) is { } signs)
                chunks.Add(signs);
        }
        var mesh = Merge(chunks);
        var frames = PointFrames(track, rings);
        var effects = chunks.Where(c => c.Effect != Effect.None).ToList();
        var road = new Road
        {
            Key = key, Coarse = coarse, Rings = rings, SegmentStarts = segmentStarts, Settings = settings, Materials = mesh.Materials,
            Vertices = mesh.Positions.Count, Triangles = mesh.Triangles.Count,
            Positions = Bytes(w => { foreach (var p in mesh.Positions) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); } }),
            Normals = Bytes(w => { foreach (var n in mesh.Normals) { w.Write(n.X); w.Write(n.Y); w.Write(n.Z); } }),
            Uv0 = Bytes(w => { foreach (var uv in mesh.Uv0) { w.Write(uv.X); w.Write(uv.Y); } }),
            Surface = Bytes(w => { foreach (var sc in mesh.Surface) { w.Write(sc.X); w.Write(sc.Y); } }),
            Indices = Bytes(w => { foreach (var t in mesh.Triangles) { w.Write(t.A); w.Write(t.B); w.Write(t.C); } }),
            TriangleMaterials = Bytes(w => { foreach (var t in mesh.Triangles) w.Write(t.Material); }),
            TriangleSegments = Bytes(w => { foreach (var t in mesh.Triangles) w.Write(t.Segment); }),
            Tail = Bytes(w =>
            {
                w.Write(frames.Length);
                foreach (var r in frames)
                {
                    w.Write((float)r.Tangent.X); w.Write((float)r.Tangent.Y); w.Write((float)r.Tangent.Z);
                    w.Write((float)r.Up.X); w.Write((float)r.Up.Y); w.Write((float)r.Up.Z);
                }
                w.Write(effects.Count);
                foreach (var c in effects)
                {
                    w.Write((float)c.EffectCenter.X); w.Write((float)c.EffectCenter.Y); w.Write((float)c.EffectCenter.Z);
                    w.Write((float)c.EffectDirection.X); w.Write((float)c.EffectDirection.Y); w.Write((float)c.EffectDirection.Z);
                    w.Write((float)c.EffectRoadDirection.X); w.Write((float)c.EffectRoadDirection.Y); w.Write((float)c.EffectRoadDirection.Z);
                    w.Write((int)c.Effect);
                }
                w.Write(segmentStarts.Length - 1);
                foreach (var d in segmentStarts) w.Write((float)d);
            }),
        };
        lock (Roads)
        {
            Roads.Insert(0, road);
            if (Roads.Count > RoadsKept) Roads.RemoveRange(RoadsKept, Roads.Count - RoadsKept);
        }
        return road;
    }

    /// <param name="quality">0 = coarse (fast, for interactive edits), 1 = the export mesh at Low quality (finer qualities only add strips and columns).</param>
    public static byte[] Build(string trackJson, int quality = 1)
    {
        var track = TrackJson.Parse(trackJson);
        var road = RoadOf(trackJson, track, quality <= 0);
        var (rings, segmentStarts, settings) = (road.Rings, road.SegmentStarts, road.Settings);
        // Stand-ins for the game's items the export places (pillars and the other placed items): after the road's mesh.
        var items = rings.Count >= 2 && PlacedItems.Preview(track, rings, segmentStarts) is { } placed ? Merge(new List<MeshChunk> { placed }) : null;
        var materials = new List<TmMaterial>(road.Materials);
        var itemMaterials = new List<int>();
        foreach (var m in items?.Materials ?? new List<TmMaterial>())
        {
            var i = materials.IndexOf(m);
            if (i < 0)
            {
                materials.Add(m);
                i = materials.Count - 1;
            }
            itemMaterials.Add(i);
        }

        using var stream = new MemoryStream(64 + road.Positions.Length * 4 + road.Indices.Length * 2);
        using var w = new BinaryWriter(stream);
        w.Write(road.Vertices + (items?.Positions.Count ?? 0));
        w.Write(road.Triangles + (items?.Triangles.Count ?? 0));
        w.Write(materials.Count);
        w.Write((float)(rings.Count > 0 ? rings[^1].Distance : 0));
        foreach (var m in materials)
        {
            var bytes = Encoding.UTF8.GetBytes(m.Name);
            w.Write(bytes.Length);
            w.Write(bytes);
            w.Write(new byte[(4 - bytes.Length % 4) % 4]);
        }
        w.Write(road.Positions);
        foreach (var p in items?.Positions ?? new()) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        w.Write(road.Normals);
        foreach (var n in items?.Normals ?? new()) { w.Write(n.X); w.Write(n.Y); w.Write(n.Z); }
        w.Write(road.Uv0);
        foreach (var uv in items?.Uv0 ?? new()) { w.Write(uv.X); w.Write(uv.Y); }
        w.Write(road.Surface);
        foreach (var sc in items?.Surface ?? new()) { w.Write(sc.X); w.Write(sc.Y); }
        w.Write(road.Indices);
        foreach (var t in items?.Triangles ?? new()) { w.Write(t.A + road.Vertices); w.Write(t.B + road.Vertices); w.Write(t.C + road.Vertices); }
        w.Write(road.TriangleMaterials);
        foreach (var t in items?.Triangles ?? new()) w.Write(itemMaterials[t.Material]);
        w.Write(road.TriangleSegments);
        foreach (var t in items?.Triangles ?? new()) w.Write(t.Segment);
        w.Write(road.Tail);

        var placements = rings.Count >= 2 ? TrackObjects.Placements(track, rings, segmentStarts, settings) : new List<ObjectPlacement>();
        w.Write(placements.Count);
        foreach (var p in placements)
        {
            foreach (var v in new[] { p.Position, p.Normal, p.Tangent })
            {
                w.Write((float)v.X); w.Write((float)v.Y); w.Write((float)v.Z);
            }
            w.Write((float)p.Distance);
            w.Write((float)p.Across);
            w.Write(p.Placed ? 1 : 0);
        }
        // The game's items the export places: which object each is (and which copy of it, 0 the object itself), the item's
        // name, where its model stands (origin, its +Z along, its +Y up), so the editor can draw the game's own model in
        // the stand-in's place, and for items on the road the track distance, offset, turn and raise it stands at.
        var placedItems = rings.Count >= 2 ? PlacedItems.All(track, rings, segmentStarts).ToList() : new List<PlacedItems.Placed>();
        w.Write(placedItems.Count);
        foreach (var p in placedItems)
        {
            w.Write(track.Objects.IndexOf(p.Object));
            w.Write(p.Copy);
            w.Write((float)p.Distance); w.Write((float)p.Offset); w.Write((float)p.Turn); w.Write((float)p.Raise);
            var bytes = Encoding.UTF8.GetBytes(p.Item.Name);
            w.Write(bytes.Length);
            w.Write(bytes);
            w.Write(new byte[(4 - bytes.Length % 4) % 4]);
            foreach (var v in new[] { p.Origin, p.Forward, p.Up })
            {
                w.Write((float)v.X); w.Write((float)v.Y); w.Write((float)v.Z);
            }
        }
        w.Flush();
        return stream.ToArray();
    }

    /// <summary>Concatenates world-space chunks into one mesh (vertices at chunk seams are simply duplicated).</summary>
    private static MeshChunk Merge(List<MeshChunk> chunks)
    {
        var merged = new MeshChunk { Name = "Preview" };
        foreach (var c in chunks.SelectMany(c => c.NotCollidable.Prepend(c)))
        {
            var baseIndex = merged.Positions.Count;
            merged.Positions.AddRange(c.Positions);
            merged.Normals.AddRange(c.Normals);
            merged.Uv0.AddRange(c.Uv0);
            merged.Uv1.AddRange(c.Uv1);
            merged.Surface.AddRange(c.Surface.Count == c.Positions.Count ? c.Surface : Enumerable.Repeat(MeshChunk.NoSurface, c.Positions.Count));
            foreach (var t in c.Triangles)
                merged.Triangles.Add(new Triangle(t.A + baseIndex, t.B + baseIndex, t.C + baseIndex,
                    merged.MaterialIndex(c.Materials[t.Material]), t.Segment));
        }
        return merged;
    }

    /// <summary>The ring lying on each spline point (segment start rings, plus the final ring of an open track).</summary>
    private static Ring[] PointFrames(Track track, List<Ring> rings)
    {
        if (rings.Count == 0)
            return Array.Empty<Ring>();
        var result = new Ring[track.Points.Count];
        foreach (var ring in rings)
            if (ring.IsVertex && result[ring.Segment] is null)
                result[ring.Segment] = ring;
        if (!track.Closed)
            result[^1] = rings[^1];
        for (var i = 0; i < result.Length; i++)
            result[i] ??= rings[0];
        return result;
    }
}
