using System.Numerics;
using TmSpline.Core.Model;

namespace TmSpline.Core.Geometry;

/// <summary>
/// The game's items placed on a road (TrackObjectKind.Item, and Pillar: the round obstacle pillar of its size). One rule
/// for all of them: the item's origin on the driving surface at the object's place, lifted so that the item's ground
/// height (PlaceableItem.Ground) is on the surface, plus the object's raise; upright to the surface there (so it stays
/// upright on banked and bent road, in pipes and loops), its +Z along the road turned by the object's turn plus the
/// item's own (PlaceableItem.Turn); items placed by their middle (PlaceableItem.Centred) have the middle of their box
/// there instead of their origin. An item attached to another one (TrackObject.On) is where that item is, moved and
/// turned in that item's own space. The export writes them into the map by name; the editor shows the game's model, or
/// a stand-in of the item's size.
/// </summary>
public static class PlacedItems
{
    /// <summary>How far beside the road's edge an item may stand that need not be on the driving surface, meters.</summary>
    public const double Beside = 64;

    /// <summary>One placed item: its origin and its axes in track space (X = up × forward, as the game turns items).</summary>
    /// <summary>
    /// An item as it is built. <paramref name="Copy"/>: 0 the object itself, 1.. its copies: those stacked on it
    /// (TrackObject.StackCount), then those along the road and on the other side (see <see cref="Instances"/>), each
    /// with its stack; an attached item has the copy number of the one it is on. For items on the road also where: the
    /// track distance, the offset from the middle, the turn (degrees) and the raise (meters off the road, along its
    /// normal: the object's own and what the stack adds) it stands at.
    /// </summary>
    public readonly record struct Placed(TrackObject Object, PlaceableItem Item, Vec3d Origin, Vec3d Forward, Vec3d Up,
        int Copy = 0, double Distance = 0, double Offset = 0, double Turn = 0, double Raise = 0);

    /// <summary>The catalogue's item an object is, or null: not an item, or a name the catalogue does not have.</summary>
    public static PlaceableItem? ItemOf(TrackObject o) => o.Kind switch
    {
        TrackObjectKind.Item => PlaceableItems.Find(o.Item),
        // Pillars from before items: the game's round pillar nearest to their width.
        TrackObjectKind.Pillar => PlaceableItems.Find(PillarBuilder.GameItemName(PillarBuilder.GameSize(o.Width))),
        _ => null,
    };

    /// <summary>Half of what the item takes of the road's width, turned as the object is.</summary>
    private static double HalfWidth(PlaceableItem item, double turnDegrees)
    {
        var a = (turnDegrees + item.Turn) * Math.PI / 180;
        var b = item.Box;
        var (x, z) = item.Centred ? ((b.MaxX - b.MinX) / 2, (b.MaxZ - b.MinZ) / 2)
            : (Math.Max(Math.Abs(b.MinX), Math.Abs(b.MaxX)), Math.Max(Math.Abs(b.MinZ), Math.Abs(b.MaxZ)));
        // (Round shapes are as wide whichever way they face.)
        return item.Shape is ItemStandIn.Cylinder or ItemStandIn.Sphere or ItemStandIn.HalfSphere or ItemStandIn.Cone ? x
            : Math.Abs(Math.Cos(a)) * x + Math.Abs(Math.Sin(a)) * z;
    }

    /// <summary>
    /// Where an item stands across the road and whether it is built: obstacles inside the driving surface and not in a
    /// gap; the others anywhere up to <see cref="Beside"/> past the road's edges.
    /// </summary>
    internal static (double Across, bool Placed) Footing(TrackObject o, IReadOnlyList<Ring> rings, double distance, List<(double Start, double End)> gaps) =>
        ItemOf(o) is { } item ? Footing(item, o.Offset, o.Turn, rings, distance, gaps) : (o.Offset, false);

    private static (double Across, bool Placed) Footing(PlaceableItem item, double offset, double turn, IReadOnlyList<Ring> rings, double distance,
        List<(double Start, double End)> gaps)
    {
        var half = TrackObjects.RingAt(rings, distance).Width / 2;
        if (!item.Family.OnRoad) return (Math.Clamp(offset, -half - Beside, half + Beside), true);
        var halfWidth = Math.Min(HalfWidth(item, turn), half);
        return (Math.Clamp(offset, -half + halfWidth, half - halfWidth), !gaps.Any(g => distance >= g.Start && distance <= g.End));
    }

    /// <summary>
    /// Where an item on the road is built: itself (first), and its copies along the road and on the other side
    /// (TrackObject.RepeatCount, RepeatSpacing, RepeatEdge, RepeatMirror), each with the track distance, the offset from
    /// the middle and the turn it stands at. Copies run on over segment borders, stop at the end of an open track and
    /// before they come round to the item on a closed one, and are left out over gaps.
    /// </summary>
    internal static IEnumerable<(double Distance, double Offset, double Turn)> Instances(TrackObject o, IReadOnlyList<Ring> rings, double distance,
        bool closed, List<(double Start, double End)> gaps)
    {
        var item = o.Kind == TrackObjectKind.Item && o.On <= 0;
        var mirror = item && o.RepeatMirror && o.Offset != 0;
        yield return (distance, o.Offset, o.Turn);
        if (mirror) yield return (distance, -o.Offset, -o.Turn);
        if (!item || o.RepeatCount <= 0 || o.RepeatSpacing == 0) yield break;
        var total = rings[^1].Distance;
        // How far inside the road's edge the item stands (negative: beyond it).
        var inside = TrackObjects.RingAt(rings, distance).Width / 2 - Math.Abs(o.Offset);
        for (var k = 1; k <= o.RepeatCount; k++)
        {
            var d = distance + k * o.RepeatSpacing;
            if (closed)
            {
                if (Math.Abs(k * o.RepeatSpacing) > total - Math.Abs(o.RepeatSpacing) / 2) yield break;
                d = (d % total + total) % total;
            }
            else if (d < 0 || d > total) yield break;
            if (gaps.Any(g => d >= g.Start && d <= g.End)) continue;
            var offset = o.RepeatEdge && o.Offset != 0 ? Math.Sign(o.Offset) * (TrackObjects.RingAt(rings, d).Width / 2 - inside) : o.Offset;
            yield return (d, offset, o.Turn);
            if (mirror) yield return (d, -offset, -o.Turn);
        }
    }

    /// <summary>The track's items that are built, where they stand.</summary>
    public static IEnumerable<Placed> All(Track track, IReadOnlyList<Ring> rings, double[] segmentStarts)
    {
        var gaps = TrackObjects.GapRanges(track, segmentStarts);
        var attached = track.Objects.Any(o => o.On > 0);
        // (By the item's number: the item as it is built, itself and each of its copies.)
        var built = attached ? new Dictionary<int, List<Placed>>() : null;
        foreach (var o in track.Objects)
        {
            if (o.On > 0 || o.Segment < 0 || o.Segment >= segmentStarts.Length - 1 || ItemOf(o) is not { } item) continue;
            var copy = 0;
            List<Placed>? all = null;
            // (Each one that stands on the road, and those stacked on it: further along its up.)
            var stacked = o.Kind == TrackObjectKind.Item ? Math.Max(0, o.StackCount) : 0;
            foreach (var (distance, offset, degrees) in Instances(o, rings, TrackObjects.CenterDistance(o, segmentStarts), track.Closed, gaps))
            {
                var first = copy;
                copy += 1 + stacked;
                var (across, placed) = Footing(item, offset, degrees, rings, distance, gaps);
                if (!placed) continue;
                var ring = TrackObjects.RingAt(rings, distance);
                var (point, up) = TrackObjects.SurfacePointBeyond(ring, across);
                var along = (ring.Tangent - up * Vec3d.Dot(ring.Tangent, up)).Normalized();
                // Turned about the normal: positive towards the road's right.
                var turn = (degrees + item.Turn) * Math.PI / 180;
                var forward = turn == 0 ? along : (along * Math.Cos(turn) + Vec3d.Cross(along, up).Normalized() * Math.Sin(turn)).Normalized();
                var origin = point + up * (o.Raise - item.Ground);
                if (item.Centred)
                    origin -= Vec3d.Cross(up, forward).Normalized() * ((item.Box.MinX + item.Box.MaxX) / 2) + forward * ((item.Box.MinZ + item.Box.MaxZ) / 2);
                for (var level = 0; level <= stacked; level++)
                {
                    var lift = level * o.StackSpacing;
                    var onRoad = new Placed(o, item, origin + up * lift, forward, up, first + level, distance, offset, degrees, o.Raise + lift);
                    if (o.Id > 0 && built is not null) (all ??= new()).Add(onRoad);
                    yield return onRoad;
                }
            }
            if (all is not null) built!.TryAdd(o.Id, all);
        }
        if (built is null) yield break;
        // The attached ones, once the item they are attached to is built (an item attached to nothing built is not built).
        var waiting = track.Objects.Where(o => o.On > 0 && ItemOf(o) is not null).ToList();
        for (var found = true; found && waiting.Count > 0;)
        {
            found = false;
            for (var i = waiting.Count - 1; i >= 0; i--)
            {
                var o = waiting[i];
                if (!built.TryGetValue(o.On, out var parents)) continue;
                waiting.RemoveAt(i);
                found = true;
                // On the item it is attached to, and on each copy of that one.
                var all = new List<Placed>(parents.Count);
                foreach (var parent in parents)
                {
                    var side = Vec3d.Cross(parent.Up, parent.Forward).Normalized();
                    Vec3d Out(Vector3 v) => side * v.X + parent.Up * v.Y + parent.Forward * v.Z;
                    var p = o.LocalPosition;
                    var placed = new Placed(o, ItemOf(o)!, parent.Origin + side * p.X + parent.Up * p.Y + parent.Forward * p.Z,
                        Out(Vector3.Transform(Vector3.UnitZ, o.LocalTurn)).Normalized(), Out(Vector3.Transform(Vector3.UnitY, o.LocalTurn)).Normalized(), parent.Copy);
                    all.Add(placed);
                    yield return placed;
                }
                if (o.Id > 0) built.TryAdd(o.Id, all);
            }
        }
    }

    /// <summary>
    /// The items as the game's: at their origin, turned as (yaw, pitch, roll) degrees for the anchored-object convention
    /// (PillarBuilder.UprightAngles), with their colour.
    /// </summary>
    public static IEnumerable<VanillaItem> GameItems(Track track, IReadOnlyList<Ring> rings, double[] segmentStarts)
    {
        foreach (var p in All(track, rings, segmentStarts))
        {
            var (yaw, pitch, roll) = PillarBuilder.UprightAngles(p.Forward, p.Up);
            yield return new VanillaItem
            {
                Name = p.Item.Name, Position = p.Origin, Yaw = yaw, Pitch = pitch, Roll = roll, Color = p.Object.Color,
                CheckpointGroup = p.Item.Waypoint == Waypoint.Checkpoint ? p.Object.CheckpointGroup : 0,
            };
        }
    }

    /// <summary>
    /// Stand-ins for the editor: each item's rough shape and size where the export places it, in its colour (the game's
    /// colour when it has one, else the catalogue's tint). Materials are named "Item_RRGGBB"; the triangles carry their
    /// object instead of a segment, as -1 - its index in the track's objects (so the editor can pick the item by its shape).
    /// </summary>
    public static MeshChunk? Preview(Track track, IReadOnlyList<Ring> rings, double[] segmentStarts)
    {
        MeshChunk? chunk = null;
        foreach (var p in All(track, rings, segmentStarts))
        {
            chunk ??= new MeshChunk { Name = "Items" };
            var firstTriangle = chunk.Triangles.Count;
            var tint = PlaceableItems.TintOf(p.Object.Color) ?? p.Item.Tint;
            var material = chunk.MaterialIndex(new TmMaterial($"Item_{tint}", "CustomConcrete", Color: tint));
            var frame = new Frame(p.Origin, Vec3d.Cross(p.Up, p.Forward).Normalized(), p.Up, p.Forward);
            StandIn(chunk, material, frame, p.Item);
            var tag = -1 - track.Objects.IndexOf(p.Object);
            for (var t = firstTriangle; t < chunk.Triangles.Count; t++) chunk.Triangles[t] = chunk.Triangles[t] with { Segment = tag };
        }
        return chunk;
    }

    /// <summary>An item's stand-in in a frame of the item's own space (the frame's origin is the item's).</summary>
    private static void StandIn(MeshChunk chunk, int material, Frame frame, PlaceableItem item)
    {
        var b = item.Box;
        switch (item.Shape)
        {
            case ItemStandIn.Cylinder: Round(chunk, material, frame, b, [(0, 1), (1, 1)]); break;
            case ItemStandIn.Cone: Round(chunk, material, frame, b, [(0, 1), (1, 0)]); break;
            case ItemStandIn.Sphere: Round(chunk, material, frame, b, Enumerable.Range(0, 9).Select(i => ((1 - Math.Cos(Math.PI * i / 8)) / 2, Math.Sin(Math.PI * i / 8))).ToArray()); break;
            case ItemStandIn.HalfSphere: Round(chunk, material, frame, b, Enumerable.Range(0, 6).Select(i => (Math.Sin(Math.PI * i / 10), Math.Cos(Math.PI * i / 10))).ToArray()); break;
            // Round about Z: the same shape in a frame with Y and Z swapped.
            case ItemStandIn.Along:
                Round(chunk, material, frame with { Y = frame.Z, Z = frame.Y }, new ItemBox(b.MinX, b.MaxX, b.MinZ, b.MaxZ, b.MinY, b.MaxY), [(0, 1), (1, 1)]);
                break;
            case ItemStandIn.Arc:
            {
                // A quarter circle of radius r from the origin (heading +X) to (r, 0, r), as short straight pieces.
                var (r, thick) = (b.MaxZ, b.MaxY);
                const int pieces = 8;
                for (var i = 0; i < pieces; i++)
                {
                    var (a0, a1) = (Math.PI / 2 * i / pieces, Math.PI / 2 * (i + 1) / pieces);
                    var (p0, p1) = (frame.At(r * Math.Sin(a0), 0, r * (1 - Math.Cos(a0))), frame.At(r * Math.Sin(a1), 0, r * (1 - Math.Cos(a1))));
                    var dir = (p1 - p0).Normalized();
                    Box(chunk, material, (p0 + p1) * 0.5, Vec3d.Cross(frame.Y, dir).Normalized() * thick, frame.Y * thick, (p1 - p0) * 0.5);
                }
                break;
            }
            default:
                Box(chunk, material, frame.At((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2, (b.MinZ + b.MaxZ) / 2),
                    frame.X * ((b.MaxX - b.MinX) / 2), frame.Y * ((b.MaxY - b.MinY) / 2), frame.Z * ((b.MaxZ - b.MinZ) / 2));
                break;
        }
    }

    /// <summary>
    /// An item's stand-in in the item's own space, for the editor's ghost while placing: vertex count, index count
    /// (Int32), positions and normals (Float32 xyz each), indices (UInt32). Empty for a name the catalogue does not have.
    /// </summary>
    public static byte[] StandInMesh(string name)
    {
        if (PlaceableItems.Find(name) is not { } item) return [];
        var chunk = new MeshChunk { Name = "Item" };
        StandIn(chunk, 0, new Frame(Vec3d.Zero, new Vec3d(1, 0, 0), new Vec3d(0, 1, 0), new Vec3d(0, 0, 1)), item);
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream))
        {
            w.Write(chunk.Positions.Count);
            w.Write(chunk.Triangles.Count * 3);
            foreach (var v in chunk.Positions) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
            foreach (var v in chunk.Normals) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
            foreach (var t in chunk.Triangles) { w.Write((uint)t.A); w.Write((uint)t.B); w.Write((uint)t.C); }
        }
        return stream.ToArray();
    }

    private readonly record struct Frame(Vec3d Origin, Vec3d X, Vec3d Y, Vec3d Z)
    {
        public Vec3d At(double x, double y, double z) => Origin + X * x + Y * y + Z * z;
    }

    private static Vector3 F(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static int Vertex(MeshChunk chunk, Vec3d position, Vec3d normal)
    {
        chunk.Positions.Add(F(position));
        chunk.Normals.Add(F(normal.Normalized()));
        chunk.Uv0.Add(new Vector2(0.5f, 0.5f));
        chunk.Uv1.Add(new Vector2(0.5f, 0.5f));
        chunk.Surface.Add(MeshChunk.NoSurface);
        return chunk.Positions.Count - 1;
    }

    /// <summary>A box round `center` with half extents along three axes.</summary>
    private static void Box(MeshChunk chunk, int material, Vec3d center, Vec3d ax, Vec3d ay, Vec3d az)
    {
        foreach (var (n, u, v) in new[] { (az, ax, ay), (-az, -ax, ay), (ax, -az, ay), (-ax, az, ay), (ay, ax, -az), (-ay, ax, az) })
        {
            var normal = F(n.Normalized());
            var first = chunk.Positions.Count;
            foreach (var (a, b) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                Vertex(chunk, center + n + u * a + v * b, n);
            MeshChunk.AddFacing(chunk, new Triangle(first, first + 1, first + 2, material), normal);
            MeshChunk.AddFacing(chunk, new Triangle(first, first + 2, first + 3, material), normal);
        }
    }

    /// <summary>
    /// A shape round the frame's Y through the box's middle: rings from the box's underside to its top, each at a share of
    /// the height with a share of the box's half width and length as its radii; flat ends where a ring there is not a point.
    /// </summary>
    private static void Round(MeshChunk chunk, int material, Frame frame, ItemBox b, (double Height, double Radius)[] rings)
    {
        const int sides = 20;
        var (cx, cz, rx, rz, h) = ((b.MinX + b.MaxX) / 2, (b.MinZ + b.MaxZ) / 2, (b.MaxX - b.MinX) / 2, (b.MaxZ - b.MinZ) / 2, b.MaxY - b.MinY);
        Vec3d Point(int ring, int side)
        {
            var a = 2 * Math.PI * side / sides;
            return frame.At(cx + Math.Cos(a) * rx * rings[ring].Radius, b.MinY + h * rings[ring].Height, cz + Math.Sin(a) * rz * rings[ring].Radius);
        }
        var axis = frame.At(cx, (b.MinY + b.MaxY) / 2, cz);
        for (var r = 0; r + 1 < rings.Length; r++)
            for (var s = 0; s < sides; s++)
            {
                var corners = new[] { Point(r, s), Point(r, s + 1), Point(r + 1, s + 1), Point(r + 1, s) };
                var middle = (corners[0] + corners[1] + corners[2] + corners[3]) * 0.25;
                // Facing away from the shape's middle; each corner shaded by its own direction from the axis.
                var first = chunk.Positions.Count;
                foreach (var c in corners)
                {
                    var out_ = c - axis;
                    Vertex(chunk, c, rings.Length == 2 ? out_ - frame.Y * Vec3d.Dot(out_, frame.Y) + frame.Y * (rings[0].Radius - rings[1].Radius) * Math.Max(rx, rz) * 0.5 : out_);
                }
                var facing = F((middle - axis).Normalized());
                MeshChunk.AddFacing(chunk, new Triangle(first, first + 1, first + 2, material), facing);
                MeshChunk.AddFacing(chunk, new Triangle(first, first + 2, first + 3, material), facing);
            }
        foreach (var (ring, direction) in new[] { (0, -1.0), (rings.Length - 1, 1.0) })
        {
            if (rings[ring].Radius <= 1e-6) continue;
            var normal = frame.Y * direction;
            var center = Vertex(chunk, frame.At(cx, b.MinY + h * rings[ring].Height, cz), normal);
            var rim = Enumerable.Range(0, sides).Select(s => Vertex(chunk, Point(ring, s), normal)).ToArray();
            for (var s = 0; s < sides; s++)
                MeshChunk.AddFacing(chunk, new Triangle(center, rim[s], rim[(s + 1) % sides], material), F(normal));
        }
    }
}
