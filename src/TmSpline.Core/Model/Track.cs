using TmSpline.Core.Geometry;

namespace TmSpline.Core.Model;

public enum Surface
{
    RoadTech,
    RoadDirt,
    RoadBump,
    RoadIce,
    PlatformTech,
    PlatformDirt,
    PlatformGrass,
    PlatformIce,
    PlatformPlastic,
    Wood,
    Snow,
    Sand,
    Grass,
    Magnet,
    MagnetAccel,
    SuperMagnet,
    /// <summary>The game's wooden road (its snow car's: the SnowRoad blocks' planks), with wood physics.</summary>
    RoadWood,
    /// <summary>
    /// The game's tarmac (a surface of its 2027 update: like the tech road, with weaker brakes and steering, and slow
    /// to pick up speed for a second after braking).
    /// </summary>
    Tarmac,
    /// <summary>
    /// The game's penalty grass (the slow grass of its stadium floor and hills). <see cref="Grass"/> is the synthetic
    /// grass of its grass platforms, which drives much faster.
    /// </summary>
    PenaltyGrass,
}

/// <summary>What the road borders (curbs) are made of.</summary>
public enum BorderMaterial
{
    /// <summary>Native track borders: rubber physics, slows the car on contact.</summary>
    Rubber,
    /// <summary>Plastic physics: can be grinded without losing speed, and the car bounces off.</summary>
    Plastic,
}

/// <summary>The shape of the road borders (curbs), where a point has them.</summary>
public enum BorderStyle
{
    /// <summary>A plain box on the road's edge.</summary>
    Simple,
    /// <summary>The curb of the game's road blocks (tech, dirt, bump, ice): its top reaches in over the road as a lip, the road runs on under it.</summary>
    Road,
    /// <summary>The stone kerb of the game's rally castle road: low, its top sloping away from the road.</summary>
    Castle,
    /// <summary>The flat trim strip along the game's open and rally roads: level with the road, nothing to hit.</summary>
    Trim,
    /// <summary>The wooden strip along the game's snow road (its SnowRoad blocks): 1 m wide, level with the road, wood to drive on.</summary>
    Wood,
}

/// <summary>What the road slab's underside and plain side walls are made of (its physics too, driven on upside down).</summary>
public enum UndersideMaterial
{
    /// <summary>Near-black matte concrete, like the native roads.</summary>
    Concrete,
    PlatformTech,
    PlatformDirt,
    PlatformGrass,
    PlatformIce,
    PlatformPlastic,
}

/// <summary>Gameplay effect of a segment's driving surface (NadeoImporter GameplayId).</summary>
/// <remarks>Names are the NadeoImporter GameplayId values.</remarks>
public enum Effect
{
    None,
    /// <summary>Yellow boost, pushes along its direction.</summary>
    Turbo,
    /// <summary>Red boost, pushes along its direction.</summary>
    Turbo2,
    /// <summary>Reactor flames pushing along its direction (up from the road by default) for a while.</summary>
    ReactorBoost,
    /// <summary>Stronger reactor boost.</summary>
    ReactorBoost2,
    SlowMotion,
    NoSteering,
    NoBrakes,
    /// <summary>Engine off (shown as "No engine").</summary>
    FreeWheeling,
    Cruise,
    Fragile,
    NoGrip,
    ForceAcceleration,
    /// <summary>Cancels all running effects.</summary>
    Reset,
    Bumper,
    Bumper2,
}

/// <summary>The game's color palette for blocks and items (the placed item's color, as in the map editor).</summary>
public enum ItemColor
{
    Default,
    White,
    Green,
    Blue,
    Red,
    Black,
}

/// <summary>Race waypoint placed at a spline point.</summary>
/// <summary>The game's environments (collections): Stadium, and the four with water.</summary>
public enum MapEnvironment { Stadium, BlueBay, GreenCoast, RedIsland, WhiteShore }

public enum Waypoint
{
    None,
    Start,
    Checkpoint,
    Finish,
    /// <summary>Start and finish of a multilap (closed) track.</summary>
    StartFinish,
}

/// <summary>A spline vertex. Handles are offsets relative to <see cref="Position"/>.</summary>
public sealed class TrackPoint
{
    public Vec3d Position { get; set; }
    public Vec3d HandleIn { get; set; }
    public Vec3d HandleOut { get; set; }

    /// <summary>Banking angle in degrees. Positive = right side of the road goes down.</summary>
    public double BankDegrees { get; set; }

    /// <summary>Road width at this point in meters (measured along the surface); blended smoothly towards the neighbouring points.</summary>
    public double Width { get; set; } = DefaultWidth;

    /// <summary>
    /// Cross-section bend in degrees: 0 = flat, negative = convex (sausage; -360 = a closed tube driven on its outside), positive = concave
    /// (90 = gutter, 180 = half-pipe, 360 = closed pipe). Blended smoothly towards the neighbouring points.
    /// </summary>
    public double Curve { get; set; }

    /// <summary>
    /// Share of the width (0..0.9) that stays flat in the middle; only the sides bend (by Curve/2 each).
    /// With Curve = 180 this makes a U profile. Blended smoothly towards the neighbouring points.
    /// </summary>
    public double Flat { get; set; }

    /// <summary>
    /// "Sausageness" (0..1): compresses the bend of each side towards its inner end, with the rest straight at the
    /// final angle. 0 = even round bend, 1 = triangle (straight slopes meeting in a sharp crown), in between a rounded
    /// triangle like Trackmania's sausage roads.
    /// </summary>
    public double Sausage { get; set; }

    /// <summary>
    /// "Keep edges" (0..1), blended between points: 0 = the bent cross-section keeps its middle on the spline (Width along
    /// the surface; pipes); 1 = it keeps its edges at the point's height and exactly Width apart, like the game's own
    /// pieces, with upright curbs. Above 0 the bend is limited to ±180° (<see cref="EffectiveCurve"/>).
    /// </summary>
    public double EdgeAnchor { get; set; }

    /// <summary>The bend that is built: limited to ±180° where the point keeps its edges (no pipes there).</summary>
    public double EffectiveCurve => EdgeAnchor > 0 ? Math.Clamp(Curve, -180, 180) : Curve;

    /// <summary>Height of the road borders (curbs) at this point in meters; blended smoothly towards the neighbouring points.</summary>
    public double BorderHeight { get; set; } = DefaultBorderHeight;

    /// <summary>
    /// Road borders (curbs) at this point: they blend from point to point (full here, gone at a point without, see
    /// TrackSampler.PointBorderScale), so a segment has them when either of its points does. Null on every point: the
    /// segments' own Borders settings (older tracks and code that sets them directly).
    /// </summary>
    public bool? Borders { get; set; }

    /// <summary>
    /// The shape of the borders at this point. A segment has one shape: that of its start point, or of its end point
    /// where only that one has borders (see Track.SyncSegments).
    /// </summary>
    public BorderStyle BorderStyle { get; set; }

    /// <summary>The height a border style has in the game, in meters (the plain box: as the road curbs).</summary>
    public static double NaturalBorderHeight(BorderStyle style) => style switch { BorderStyle.Castle => 0.75, BorderStyle.Trim or BorderStyle.Wood => 0, _ => DefaultBorderHeight };

    /// <summary>Race gate at this point (start, checkpoint, finish).</summary>
    public Waypoint Waypoint { get; set; }

    /// <summary>How high the gate at this point stands over the road, meters (its arch; the trigger reaches as high).</summary>
    public double GateHeight { get; set; } = DefaultGateHeight;
    /// <summary>A see-through plane in the gate, where its trigger is (checkpoints, finish): the game's checkpoint effect. On unless turned off.</summary>
    public bool GatePlane { get; set; } = true;
    /// <summary>
    /// Linked checkpoint group (Checkpoint waypoints only): checkpoints with the same number, on any track of the map,
    /// count as one, so passing any of them is enough (the game's LinkedCheckpoint with that order). 0: not linked.
    /// </summary>
    public int CheckpointGroup { get; set; }

    public const double DefaultGateHeight = 6;

    /// <summary>Border height of new points: as the game's road curbs (matched in game by the user).</summary>
    public const double DefaultBorderHeight = 1.0;

    /// <summary>Border height of points in files that stored none (the default before it matched the game's curbs).</summary>
    public const double LegacyBorderHeight = 0.8;

    /// <summary>Width of new roads: where the road texture matches the game's road blocks (user, checked in game).</summary>
    /// <summary>
    /// Road width of new points: the driving surface between the curbs of the game's road blocks (25.61 m; until file
    /// version 3 the width included 0.32 m under each curb, see <see cref="LegacyCurbInset"/>).
    /// </summary>
    public const double DefaultWidth = 25.61;

    /// <summary>
    /// Until file version 3 the curbs stood this far inside the width; such files' points with borders are read with
    /// their width less twice this, so the curbs and the road stay where they were.
    /// </summary>
    public const double LegacyCurbInset = 0.32;

    public TrackPoint(Vec3d position, Vec3d handleOut, double bankDegrees = 0, double width = DefaultWidth)
    {
        Position = position;
        HandleOut = handleOut;
        HandleIn = -handleOut;
        BankDegrees = bankDegrees;
        Width = width;
    }
}

/// <summary>Settings for the segment that starts at the point with the same index.</summary>
public sealed class TrackSegment
{
    public Surface Surface { get; set; } = Surface.RoadTech;
    public bool Borders { get; set; } = true;
    /// <summary>The borders' shape; with borders set on the points, that of the segment's points (see Track.SyncSegments).</summary>
    public BorderStyle BorderStyle { get; set; }
    public BorderMaterial BorderMaterial { get; set; } = BorderMaterial.Rubber;
    /// <summary>
    /// Whether the road slab is closed below (underside and side walls). Off saves about half the triangles where the
    /// road is never seen from below. (The land then is its floor: RoadMeshSettings.LandSolids.)
    /// </summary>
    public bool Underside { get; set; } = true;
    /// <summary>The material of the slab's underside, plain side walls and end caps.</summary>
    public UndersideMaterial UndersideMaterial { get; set; }
    /// <summary>
    /// The game's item color for this segment's pieces (works on our items, checked in game with tools/ColorLook).
    /// Default keeps each material's own look, e.g. the yellow plastic.
    /// </summary>
    public ItemColor Color { get; set; }
    public Effect Effect { get; set; } = Effect.None;
    /// <summary>Boost direction relative to the road, around the road normal, in degrees (0 = forward, 90 = right).</summary>
    public double EffectYaw { get; set; }
    /// <summary>Boost direction tilt out of the road plane, in degrees (positive = up from the road surface).</summary>
    public double EffectPitch { get; set; }

    /// <summary>Effects that push along the item's local Z axis, so their pieces are aimed (see RoadMeshBuilder).</summary>
    public bool IsDirectional => Effect is Effect.Turbo or Effect.Turbo2 or Effect.ReactorBoost or Effect.ReactorBoost2;

    /// <summary>Bumpiness of the driving surface (real geometry, so cars feel it); see RoadBumps.</summary>
    public BumpPattern Bumps { get; set; }
    /// <summary>Height of the bumps in meters (negative: dips).</summary>
    public double BumpHeight { get; set; } = 0.5;
    /// <summary>Wavelength (waves along, ridges across) or feature size (noise) in meters.</summary>
    public double BumpSize { get; set; } = 8;
    /// <summary>How finely the bumpy surface is cut, in meters between cross-sections and columns (smaller: more triangles).</summary>
    public double BumpDetail { get; set; } = 2;
    /// <summary>Variant of the noise pattern: 0 is the segment's own, any other number gives another one.</summary>
    public int BumpSeed { get; set; }

    /// <summary>The game's curve signs (chevrons) along this segment's borders; see SignBuilder.</summary>
    public RoadSignKind Signs { get; set; }
    public SignSide SignSide { get; set; } = SignSide.Both;
    /// <summary>Meters between signs along the segment.</summary>
    public double SignSpacing { get; set; } = 16;
    /// <summary>The sign items' colour.</summary>
    public ItemColor SignColor { get; set; }

    /// <summary>
    /// How own terrain that rises beside this segment is cut back: a slope from the edge, or straight up
    /// beside the road like a tunnel's walls. Blended over the joints between segments; see BooleanSeam.CutProfileAt.
    /// </summary>
    public CutProfile CutProfile { get; set; }

    /// <summary>
    /// How own terrain lower than this segment is filled up to it: an embankment where the ground is
    /// near (deeper: a bridge, its ends abutments), a dam down to the ground however deep, or nothing (a bridge).
    /// Blended over the joints between segments; see BooleanSeam.FillDepthAt.
    /// </summary>
    public FillProfile FillProfile { get; set; }
}

/// <summary>How own terrain lower than a road is filled up to it (TrackSegment.FillProfile).</summary>
public enum FillProfile
{
    /// <summary>An embankment where the ground is at most 10 m under the edge; deeper, a bridge (abutments at its ends).</summary>
    Embankment,
    /// <summary>An embankment down to the ground however deep (a dam).</summary>
    Dam,
    /// <summary>No embankment: a bridge (abutments where it meets the segments round it).</summary>
    None,
}

/// <summary>How own terrain rising beside a road is cut back (TrackSegment.CutProfile).</summary>
public enum CutProfile
{
    /// <summary>A cutting sloping up from the edge: a smooth transition into the land.</summary>
    Slope,
    /// <summary>No cutting: the land rises straight up beside the road (the free space's walls), as in a tunnel.</summary>
    Wall,
}

/// <summary>The game's road sign items (curve chevrons), by item name.</summary>
public enum RoadSignKind { None, RoadSign, RoadSignB, RoadSignC }

public enum SignSide { Left, Right, Both }

/// <summary>Bump patterns of a segment's driving surface.</summary>
public enum BumpPattern
{
    None,
    /// <summary>Rolling bumps across the full width, one every BumpSize along the road (washboard).</summary>
    Waves,
    /// <summary>Uneven ground: smooth random bumps about BumpSize across.</summary>
    Noise,
    /// <summary>Ridges running along the road, one every BumpSize across it (rumble lanes).</summary>
    Ridges,
}

/// <summary>Kinds of things the mapper places on the track.</summary>
public enum TrackObjectKind
{
    /// <summary>An obstacle standing on the driving surface.</summary>
    Pillar,
    /// <summary>A cut through the road slab (driving surface and underside), with walls round its edge.</summary>
    Hole,
    /// <summary>The whole road left out over a stretch, with closed ends (a jump).</summary>
    Gap,
    /// <summary>A smooth hump (or dip, with a negative height) in the driving surface.</summary>
    Bump,
    /// <summary>One of the game's own gates round the road: an effect (as the road's effects) or another car (GateObjects).</summary>
    Gate,
    /// <summary>
    /// One of the game's items standing on the road (<see cref="TrackObject.Item"/>, from the PlaceableItems catalogue):
    /// obstacles, barriers, lights, inflatables ... What <see cref="Pillar"/> grew into: a pillar is the item
    /// ObstaclePillar of its size (PlacedItems.ItemOf), so maps from before load and export as they did.
    /// </summary>
    Item,
}

/// <summary>How a gate object looks: our own gate, the game's flat gate block or the game's ring block.</summary>
public enum GateLook { Custom, Flat, Ring }

public enum ObjectShape
{
    Round,
    Rect,
}

/// <summary>
/// Something placed on the track. Anchored to a segment (arc-length fraction <see cref="At"/> of its center), so edits
/// elsewhere on the track do not move it.
/// </summary>
public sealed class TrackObject
{
    public TrackObjectKind Kind { get; set; }
    public int Segment { get; set; }
    /// <summary>Arc-length fraction (0..1) of the object's center within its segment.</summary>
    public double At { get; set; }
    /// <summary>Center across the driving surface in meters, measured along the surface (positive = right). Not used by gaps.</summary>
    public double Offset { get; set; }
    /// <summary>Outline of holes and pillars (gaps always span the whole road).</summary>
    public ObjectShape Shape { get; set; }
    /// <summary>Size along the road in meters.</summary>
    public double Length { get; set; } = 4;
    /// <summary>Size across the road in meters (holes, pillars).</summary>
    public double Width { get; set; } = 4;
    /// <summary>Pillars: how far they stand up from the road, in meters.</summary>
    public double Height { get; set; } = 4;
    /// <summary>Pillars and items: the game item's colour (the game's colour setting; Default: the item's own look).</summary>
    public ItemColor Color { get; set; }
    /// <summary>
    /// Items: which of the game's items, by the name the game saves it under (a name of the PlaceableItems catalogue).
    /// Items that differ only in size, motion or colour variant are one kind in the editor: its options pick the name.
    /// </summary>
    public string Item { get; set; } = "ObstaclePillar2m";
    /// <summary>Items: turned about the road's normal, in degrees (0: the item's +Z along the road; positive: to the right).</summary>
    public double Turn { get; set; }
    /// <summary>Items: lifted off the road along its normal, in meters (negative: sunk into it).</summary>
    public double Raise { get; set; }
    /// <summary>Items that others are attached to: a number of its own in the track (0: none), which <see cref="On"/> names.</summary>
    public int Id { get; set; }
    /// <summary>
    /// Items attached to another item: that item's <see cref="Id"/> (0: stands on the road). An attached item does not
    /// go by segment, offset, turn and raise: it is where the other item is, moved and turned in that item's own space
    /// (X across, Y up, Z along) by <see cref="LocalPosition"/> and <see cref="LocalTurn"/>.
    /// </summary>
    public int On { get; set; }
    /// <summary>
    /// Items on the road: built again along it, <see cref="RepeatCount"/> more times every <see cref="RepeatSpacing"/>
    /// meters of track (negative: back along the road), each as the item itself stands on the road there: same offset,
    /// turn and raise, and with the items attached to it. Copies stop at the end of an open track and before they come
    /// round to the item on a closed one; those over a gap are left out. See PlacedItems.Instances.
    /// </summary>
    public int RepeatCount { get; set; }
    public double RepeatSpacing { get; set; } = 8;
    /// <summary>The copies keep the item's distance to the road's edge on its side (where the road's width changes), not its offset from the middle.</summary>
    public bool RepeatEdge { get; set; }
    /// <summary>The item and each copy stand on the other side of the road as well, mirrored (offset and turn the other way).</summary>
    public bool RepeatMirror { get; set; }
    /// <summary>
    /// Items on the road: stacked, <see cref="StackCount"/> more of it above it, each <see cref="StackSpacing"/> meters
    /// further along the item's up (the road's normal where it stands; negative: below it). Every copy along the road
    /// and on the other side is stacked the same way, and the items attached to it are on each one of the stack.
    /// </summary>
    public int StackCount { get; set; }
    public double StackSpacing { get; set; } = 4;
    public Vec3d LocalPosition { get; set; }
    public System.Numerics.Quaternion LocalTurn { get; set; } = System.Numerics.Quaternion.Identity;
    /// <summary>
    /// Gates: which. An effect or a car (a key of GateObjects), or a race gate: Start, Checkpoint, Finish, StartFinish
    /// (WaypointBuilder; until 0.7.0 those stood on the spline's points, TrackPoint.Waypoint, which is still read).
    /// </summary>
    public string Gate { get; set; } = "Turbo";
    /// <summary>
    /// Gates: a gate of our own fitted to the road (the height is the gate's), or one of the game's blocks (the ring's
    /// height is how high in it the road runs). See GateObjects.
    /// </summary>
    public GateLook Look { get; set; }
    /// <summary>Race gates (Gate = Start, Checkpoint, Finish, StartFinish): the see-through plane in the gate.</summary>
    public bool Plane { get; set; } = true;
    /// <summary>
    /// Checkpoint gates, and the game's checkpoint gate items (an item whose PlaceableItem.Waypoint is Checkpoint): the
    /// group of linked checkpoints it belongs to (0: none), as TrackPoint.CheckpointGroup. An item's copies are in it too.
    /// </summary>
    public int CheckpointGroup { get; set; }
}

/// <summary>
/// A map: one or more tracks (separate splines, e.g. pieces of one route that the car jumps between). Start, checkpoints
/// and finish are only built where the mapper placed them (they can also be added in the game's editor later).
/// </summary>
public sealed class TrackMap
{
    public string Name { get; set; } = "Untitled";
    public List<Track> Tracks { get; } = new();
    /// <summary>Number of laps when the map has a start/finish (multilap).</summary>
    public int Laps { get; set; } = 3;

    /// <summary>Without the stadium around the map (the game's "Day (no stadium)" decoration).</summary>
    public bool NoStadium { get; set; }

    /// <summary>The game's environment the map is made for (the others are water all over when empty, 64 x 64 cells).</summary>
    public MapEnvironment Environment { get; set; }

    /// <summary>Vanilla game blocks placed on the map grid (written into the map by name, not as custom items).</summary>
    public List<VanillaBlock> Blocks { get; } = new();

    /// <summary>Vanilla game items (trees, ...), written into the map by name (the game has their models).</summary>
    public List<VanillaItem> Items { get; } = new();

    /// <summary>Own terrain round the tracks (exported as custom items), or null.</summary>
    public TerrainGrid? Terrain { get; set; }

    public static TrackMap Single(Track track, string name = "Untitled") => new() { Name = name, Tracks = { track } };
}

/// <summary>
/// A vanilla block on the map grid. X/Z count 32 m cells from the map center (cell 0 spans 0..32 m), Y counts 8 m
/// levels above the ground (0 = on the ground, which uses the block's ground variant). Dir is the game's block
/// direction (0 North, 1 East, 2 South, 3 West).
/// </summary>
/// <summary>
/// A vanilla item of the game's Stadium collection (e.g. "SpringTreeTall"), standing at <see cref="Position"/> (meters,
/// track coordinates; the item's base) turned by <see cref="Yaw"/> degrees about the vertical. Also the items placed by
/// hand off the roads (on game blocks): any item of the PlaceableItems catalogue, with tilt and colour.
/// </summary>
public sealed class VanillaItem
{
    public string Name { get; set; } = "";
    public Vec3d Position { get; set; }
    public double Yaw { get; set; }
    /// <summary>Tilt (degrees) for items standing upright on sloped or banked road: pitch about X, roll about Z.</summary>
    public double Pitch { get; set; }
    public double Roll { get; set; }
    /// <summary>The item's colour (Default: its own look).</summary>
    public ItemColor Color { get; set; }
    /// <summary>The game's checkpoint gate items: the group of linked checkpoints it belongs to (0: none), as TrackObject.CheckpointGroup.</summary>
    public int CheckpointGroup { get; set; }
}

public sealed class VanillaBlock
{
    public string Name { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
    public int Dir { get; set; }

    /// <summary>
    /// Free block (the game's free block mode): placed at <see cref="Position"/> (meters, track coordinates, the block's
    /// own origin corner) turned by yaw/pitch/roll in degrees, instead of the grid cell and direction.
    /// </summary>
    public bool Free { get; set; }
    public Vec3d Position { get; set; }
    public double Yaw { get; set; }
    public double Pitch { get; set; }
    public double Roll { get; set; }

    /// <summary>A pillar block (column piece under an air block), placed with the game's pillar flag.</summary>
    public bool Pillar { get; set; }

    /// <summary>The block's variant as the game numbers them (0: base, 1..: the additional ones).</summary>
    public int Variant { get; set; }

    /// <summary>The variant's sub-variant (e.g. 1 on the hill's outer corner, the one that meets its straights).</summary>
    public int SubVariant { get; set; }

    /// <summary>
    /// Extra block flag bits the game sets on some blocks (only <see cref="AllowedExtraFlags"/>; e.g. 0x400000 on ground hill
    /// slopes in maps it saved, meaning not yet known).
    /// </summary>
    public int ExtraFlags { get; set; }

    public const int AllowedExtraFlags = 0x200000 | 0x400000;

    /// <summary>The block's colour (Default: the game's own look, e.g. wooden road columns).</summary>
    public ItemColor Color { get; set; }

    /// <summary>
    /// The grid units the block takes up, as it is modelled (cells x, levels y, cells z from its origin corner), and its
    /// footprint in cells; null: not known (one unit), none: a column. From the block library (BlockShapes), not saved:
    /// the own terrain is kept out of them.
    /// </summary>
    public IReadOnlyList<(int X, int Y, int Z)>? Units { get; set; }
    public (int X, int Z) Footprint { get; set; } = (1, 1);
}

/// <summary>
/// Old per-track setting for what a bent cross-section keeps in place; read from files only (Edges = every point at
/// TrackPoint.EdgeAnchor 1).
/// </summary>
public enum ShapeAnchor
{
    /// <summary>The road's middle stays on the spline and the sides bend up or down; Width is measured along the surface.</summary>
    Center,
    /// <summary>
    /// The road's edges stay on the spline's height, Width apart (as the game's own pieces, so bent road lines up with
    /// blocks on the grid); the middle bows down (half-pipe) or up (sausage).
    /// </summary>
    Edges,
}

public sealed class Track
{
    public List<TrackPoint> Points { get; } = new();

    /// <summary>Segment i connects point i to point i+1 (or the last point to point 0 when closed).</summary>
    public List<TrackSegment> Segments { get; } = new();

    public List<TrackObject> Objects { get; } = new();

    public bool Closed { get; set; }

    public int SegmentCount => Closed ? Points.Count : Math.Max(0, Points.Count - 1);

    public TrackPoint SegmentStart(int segment) => Points[segment];
    public TrackPoint SegmentEnd(int segment) => Points[(segment + 1) % Points.Count];

    /// <summary>Makes sure there is exactly one <see cref="TrackSegment"/> per spline segment.</summary>
    public void SyncSegments()
    {
        while (Segments.Count < SegmentCount)
            Segments.Add(Segments.Count > 0 ? Clone(Segments[^1]) : new TrackSegment());
        while (Segments.Count > SegmentCount)
            Segments.RemoveAt(Segments.Count - 1);
        Objects.RemoveAll(o => o.Segment < 0 || o.Segment >= SegmentCount);
        // Borders set on the points: a segment has them when either end does.
        if (PointBorders)
            for (var s = 0; s < SegmentCount; s++)
            {
                var (a, b) = (SegmentStart(s), SegmentEnd(s));
                Segments[s].Borders = a.Borders == true || b.Borders == true;
                // One shape per segment: its start point's; its end point's where the borders only grow towards that.
                Segments[s].BorderStyle = a.Borders == true ? a.BorderStyle : b.BorderStyle;
            }
    }

    /// <summary>Whether the borders are set on the points (see TrackPoint.Borders) rather than on the segments.</summary>
    public bool PointBorders => Points.Any(p => p.Borders is not null);

    private static TrackSegment Clone(TrackSegment s) => new()
    {
        Surface = s.Surface, Borders = s.Borders, BorderStyle = s.BorderStyle, BorderMaterial = s.BorderMaterial, Underside = s.Underside, UndersideMaterial = s.UndersideMaterial, Color = s.Color,
        Effect = s.Effect, EffectYaw = s.EffectYaw, EffectPitch = s.EffectPitch,
        Bumps = s.Bumps, BumpHeight = s.BumpHeight, BumpSize = s.BumpSize, BumpDetail = s.BumpDetail, BumpSeed = s.BumpSeed,
        Signs = s.Signs, SignSide = s.SignSide, SignSpacing = s.SignSpacing, SignColor = s.SignColor,
    };
}
