using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TmSpline.Core.Model;

/// <summary>What the editor draws in an item's place (the game's item models are not converted): its rough shape.</summary>
public enum ItemStandIn
{
    Box,
    /// <summary>Round, upright (about the model's Y).</summary>
    Cylinder,
    /// <summary>Round, lying along the model's Z (tubes) or turning about it (rotors).</summary>
    Along,
    Sphere,
    /// <summary>The upper half of a sphere, standing on its flat side.</summary>
    HalfSphere,
    Cone,
    /// <summary>A quarter circle lying flat: from the origin heading along +X to (r, 0, r) heading along +Z.</summary>
    Arc,
}

/// <summary>An item's extent in its own space (X across, Y up, Z along; the item's origin is where the game places it).</summary>
public readonly record struct ItemBox(double MinX, double MaxX, double MinY, double MaxY, double MinZ, double MaxZ)
{
    /// <summary>A box round the origin in X and Z, from <paramref name="minY"/> up.</summary>
    public static ItemBox Of(double width, double height, double length, double minY = 0) =>
        new(-width / 2, width / 2, minY, minY + height, -length / 2, length / 2);

    /// <summary>A box with the origin in its middle.</summary>
    public static ItemBox Centred(double width, double height, double length) => Of(width, height, length, -height / 2);
}

/// <summary>
/// How the game snaps an item while it is placed: the steps of its snap grid (0: none) and its magnets, the places where
/// another item attaches (six numbers each: x, y, z in the item's own space, then yaw, pitch, roll in degrees of the way
/// the magnet faces, R = Ry(yaw)·Rz(roll)·Rx(pitch) applied to +Z, as the game's items are turned; none of the game's has a roll).
/// </summary>
public sealed record ItemSnap(double GridH, double GridV, double[] Magnets);

/// <summary>
/// One of the game's items a track object can be.
/// </summary>
/// <param name="Options">Its value on each of the kind's options (<see cref="ItemFamily.Axes"/>), as in its name ("" where the name has none).</param>
/// <param name="Box">Its extent: the game's model's, measured (PlaceableItemBoxes); a turning item's is what it sweeps.</param>
/// <param name="Ground">
/// The height in the item's own space that sits on the road: 0 for items made with a foot below their origin (pillars,
/// barriers, flags), the box's underside for items with the origin in their middle (light shapes, tubes).
/// </param>
/// <param name="Tint">The stand-in's colour while the item has the game's Default colour (hex RGB).</param>
public sealed record PlaceableItem(string Name, ItemFamily Family, IReadOnlyList<string> Options, ItemBox Box, double Ground, ItemStandIn Shape, string Tint)
{
    /// <summary>
    /// How the item stands on a road when the object's turn is 0: turned about the road's normal by this (degrees,
    /// positive towards the road's right), for items whose model does not face along its Z (a sign's face, an arch's span).
    /// </summary>
    public double Turn { get; init; }

    /// <summary>
    /// The object's place is the middle of the item's box (seen from above), not the item's origin: for items the game
    /// made with their origin at one end, which are placed by their middle (an arch over the road).
    /// </summary>
    public bool Centred { get; init; }

    /// <summary>The game's snapping of the item (grid, magnets), or null: the game has none for it.</summary>
    public ItemSnap? Snap { get; init; }

    /// <summary>
    /// What the item is to the race (the game's start, checkpoint, finish and multilap gates): the map's file says so
    /// on each such item, so the export writes it (MapExporter). None for every other item.
    /// </summary>
    public Waypoint Waypoint { get; init; }

    /// <summary>
    /// The item's model is mostly one of the game's see-through planes (a gate's effect or race plane under its beam):
    /// the editor draws that plane in the item's <see cref="Tint"/>, where it leaves such planes out on blocks.
    /// </summary>
    public bool Plane { get; init; }
}

/// <summary>An option of a kind (size, shape, motion, colour variant ...): what tells its items apart.</summary>
public sealed record ItemAxis(string Key, string Label, IReadOnlyList<(string Value, string Label)> Values);

/// <summary>
/// A kind of placeable item, as the editor's menu offers it: the game's items that are the same thing in other sizes,
/// shapes, motions or colours.
/// </summary>
public sealed class ItemFamily
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    /// <summary>The menu's heading it stands under.</summary>
    public required string Group { get; init; }
    /// <summary>
    /// How it sits across the road: obstacles stay inside the driving surface (and are not built in a gap); the others
    /// may also stand beside the road, on the surface carried on flat past its edge.
    /// </summary>
    public bool OnRoad { get; init; }
    public required IReadOnlyList<ItemAxis> Axes { get; init; }
    public List<PlaceableItem> Items { get; } = new();
}

/// <summary>
/// The catalogue of the game's items that can be placed on a road (TrackObjectKind.Item): which there are, what kind each
/// is and how it sits. The only list of them: the editor gets it from here (<see cref="Json"/>, through the preview core).
/// </summary>
public static partial class PlaceableItems
{
    /// <summary>The game's colours as the editor's stand-ins show them (as the editor's ITEM_TINTS).</summary>
    public static string? TintOf(ItemColor color) => color switch
    {
        ItemColor.White => "F2F2F2", ItemColor.Green => "3FC46E", ItemColor.Blue => "2E8FD6", ItemColor.Red => "E0393E", ItemColor.Black => "26272B",
        _ => null,
    };

    private const string Grey = "8C9096", Light = "FFF2B0", Inflatable = "E8B020", Metal = "5A6068", Barrier = "D8D8D8";

    /// <param name="Box">The extent by the sizes in the name: used while no measurement of the item is at hand.</param>
    /// <param name="Ground">The height that sits on the road, or <see cref="Underside"/>.</param>
    private readonly record struct Look(ItemBox Box, double Ground, ItemStandIn Shape = ItemStandIn.Box, string? Tint = null);

    /// <summary>For <see cref="Look.Ground"/>: the item sits on its underside (its origin is not at its foot).</summary>
    private const double Underside = double.NaN;

    /// <summary>
    /// A kind: the names it takes (the pattern's named groups are its options), its options in the order the editor shows
    /// them, and each item's stand-in from its options.
    /// </summary>
    /// <param name="Spin">
    /// The item's own axis its moving part turns about ('Y': flat on the road, 'Z': about the road's direction), or none:
    /// the item's extent is what the part sweeps, not the part at rest as measured.
    /// </param>
    /// <param name="Turn">See <see cref="PlaceableItem.Turn"/>.</param>
    /// <param name="Centred">See <see cref="PlaceableItem.Centred"/>.</param>
    /// <param name="Waypoint">See <see cref="PlaceableItem.Waypoint"/>.</param>
    private sealed record Rule(string Key, string Label, string Group, string Pattern, string[] Axes, Func<Func<string, string>, Look> Look,
        bool OnRoad = false, string Tint = Grey, Dictionary<string, string>? Labels = null, Dictionary<string, string[]>? Order = null, char Spin = ' ',
        double Turn = 0, bool Centred = false, Waypoint Waypoint = Waypoint.None, bool Plane = false);

    /// <summary>The heading of the game's gate items (beside the editor's own gates, which are fitted to the road).</summary>
    private const string Gates = "Gates (the game's)";

    /// <summary>
    /// A gate item's stand-in while it has no measurement. Measured: a beam 1 m high and 2 m deep hanging 8 m over the
    /// item's origin, as wide as the name says, with the see-through plane under it down to the origin's height (no
    /// posts: the game hangs them on show rigs and pillars by the magnets at the beam's ends).
    /// </summary>
    private static Look GateLook(double width, string? tint = null) => new(ItemBox.Of(width, 9, 2), 0, Tint: tint);

    /// <summary>
    /// The race gates' makes (seen on the models): "Center" is the beam alone, hanging; "Left" and "Right" stand on a post
    /// at that end, as seen driving through along the item's +Z (the item's +X is the driver's left). The finish without
    /// a make in its name ("GateFinish8m") has its post on the right.
    /// </summary>
    private static readonly Dictionary<string, string> GateShapes = new()
        { ["Shape:Center"] = "Hanging (no post)", ["Shape:Left"] = "Post on the left", ["Shape:Right"] = "Post on the right", ["Shape:"] = "Post on the right" };

    private static double N(string text) => double.Parse(Regex.Match(text, @"\d+").Value);
    /// <summary>"" 1, "X2" 2, "X4" 4.</summary>
    private static double Times(string text) => text.Length == 0 ? 1 : N(text);

    /// <summary>
    /// The kinds. Each item's extent is the game's model's (<see cref="Measured"/>); the boxes here, from the sizes in the
    /// names, stand in for an item without a measurement, and say how a kind sits and what its stand-in looks like.
    /// </summary>
    private static readonly Rule[] Rules =
    [
        // ---- Obstacles: on the driving surface.
        // Measured: round, the size across, 7 m above the origin and 1 m below it.
        new("Pillar", "Pillar (round)", "Obstacles", @"^ObstaclePillar(?<Size>\d+)m$", ["Size"],
            o => new(ItemBox.Of(N(o("Size")), 8, N(o("Size")), -1), 0, ItemStandIn.Cylinder), OnRoad: true),
        new("PillarRect", "Pillar (rectangular)", "Obstacles", @"^ObstaclePillarRectangular(?<Size>\d+)m$", ["Size"],
            o => new(ItemBox.Of(N(o("Size")), 8, N(o("Size")), -1), 0), OnRoad: true),
        new("Pusher", "Pusher", "Obstacles", @"^ObstaclePusher(?<Size>\d+)m(?<Motion>|Level|SharpLevel)(?<Speed>\d?)$", ["Size", "Motion", "Speed"],
            o => new(ItemBox.Of(4, 4, N(o("Size"))), 0), OnRoad: true,
            Labels: new() { ["Motion:Level"] = "Moving", ["Motion:SharpLevel"] = "Moving, sharp" }),
        new("Turnstile", "Turnstile", "Obstacles",
            @"^ObstacleTurnstile(?<Size>\d+)m(?<Arms>Simple|Double|Triple)(?<Motion>|LeftLevel|RightLevel|OscillateLevel)(?<Speed>\d?)$", ["Size", "Arms", "Motion", "Speed"],
            o => new(ItemBox.Of(2 * N(o("Size")), 4, 2 * N(o("Size"))), 0, ItemStandIn.Cylinder), OnRoad: true, Spin: 'Y',
            Labels: new() { ["Motion:LeftLevel"] = "Turning left", ["Motion:RightLevel"] = "Turning right", ["Motion:OscillateLevel"] = "Oscillating" },
            Order: new() { ["Arms"] = ["Simple", "Double", "Triple"], ["Motion"] = ["", "LeftLevel", "RightLevel", "OscillateLevel"] }),
        // A wheel turning about the road's direction, its hub 4 m above its rim's lowest point (the frames' pivots in the
        // demo map: 12 m for 16 m, 16 m for 24 m), so a rotor and its frame placed at one spot fit together.
        new("Rotor", "Rotor", "Obstacles",
            @"^ObstacleRotor(?<Size>\d+)m(?<Shape>HolesX4|Wing90X2|Wing90)(?<Motion>|Level|OscillateLevel)(?<Speed>\d?)$", ["Size", "Shape", "Motion", "Speed"],
            o => new(ItemBox.Centred(N(o("Size")), N(o("Size")), 2), -(N(o("Size")) / 2 + 4), ItemStandIn.Along), OnRoad: true, Spin: 'Z',
            Labels: new() { ["Shape:HolesX4"] = "Disc with 4 holes", ["Shape:Wing90"] = "Wing", ["Shape:Wing90X2"] = "Two wings", ["Motion:Level"] = "Rotating", ["Motion:OscillateLevel"] = "Oscillating" }),
        new("RotorFrame", "Rotor frame", "Obstacles", @"^ObstacleRotorFrame(?<Size>\d+)m$", ["Size"],
            o => new(new ItemBox(-N(o("Size")) / 2 - 2, N(o("Size")) / 2 + 2, -(N(o("Size")) / 2 + 4), N(o("Size")) / 2 + 2, -1, 1), -(N(o("Size")) / 2 + 4), Tint: Metal), OnRoad: true),
        // Measured (the static one's prefab has no mesh at hand; the inflatable tube it matches: 6 m across, 8 m long, origin on its axis).
        new("Tube", "Tube", "Obstacles", @"^ObstacleTube6m(?<Length>|X2)(?<Motion>|RotateLevel|OscillateLevel)(?<Speed>\d?)$", ["Length", "Motion", "Speed"],
            o => new(ItemBox.Centred(6, 6, 8 * Times(o("Length"))), Underside, ItemStandIn.Along), OnRoad: true,
            Labels: new() { ["Motion:RotateLevel"] = "Rotating", ["Motion:OscillateLevel"] = "Oscillating" },
            Order: new() { ["Motion"] = ["", "RotateLevel", "OscillateLevel"] }),
        new("Ramp", "Ramp", "Obstacles", @"^Ramp(?<Height>Low|Med|High)v2$", ["Height"],
            o => new(ItemBox.Of(8, o("Height") switch { "Low" => 1, "Med" => 2, _ => 4 }, 8), 0), OnRoad: true,
            Labels: new() { ["Height:Med"] = "Medium" }, Order: new() { ["Height"] = ["Low", "Med", "High"] }),

        // ---- Barriers. Measured (TrackBarrier4m): 4 m long across the item's X, 1 m above the origin, 0.5 m below.
        new("TrackBarrier", "Track barrier", "Barriers", @"^TrackBarrier4m(?<Color>|B|C)$", ["Color"],
            o => new(ItemBox.Of(4, 1.5, 0.93, -0.5), 0), Tint: Barrier,
            // Separate items of other colours; which colour each is has to be read off in game.
            Labels: new() { ["Color:"] = "A", ["Color:B"] = "B", ["Color:C"] = "C" }),
        new("Barrier", "Barrier (snow, rally, desert)", "Barriers", @"^(?<Style>SnowBarrier|RallyBarrier|RallyBarrierHigh|RallyBarrierStone|DesertBarrier)$", ["Style"],
            o => new(ItemBox.Of(4, o("Style") == "RallyBarrierHigh" ? 2.5 : 1.5, 0.93, -0.5), 0), Tint: Barrier,
            Labels: new() { ["Style:SnowBarrier"] = "Snow", ["Style:RallyBarrier"] = "Rally", ["Style:RallyBarrierHigh"] = "Rally, high", ["Style:RallyBarrierStone"] = "Rally, stone", ["Style:DesertBarrier"] = "Desert" },
            Order: new() { ["Style"] = ["SnowBarrier", "RallyBarrier", "RallyBarrierHigh", "RallyBarrierStone", "DesertBarrier"] }),

        // ---- Signs and decoration.
        // The curve signs are three items, one per colour (checked in game by the owner: red, yellow, green).
        // Measured: the panel (the same on both faces) lies along the item's Z, so the signs get a quarter turn to face along the road.
        new("CurveSign", "Curve sign", "Signs and decoration", @"^RoadSign(?<Color>|B|C)$", ["Color"],
            o => new(ItemBox.Of(0.2, 2.3, 2), 0, Tint: o("Color") switch { "B" => "F0C020", "C" => "3FC46E", _ => "E0393E" }),
            Labels: new() { ["Color:"] = "Red", ["Color:B"] = "Yellow", ["Color:C"] = "Green" }, Turn: 90),
        new("WrongWaySign", "Wrong way sign", "Signs and decoration", @"^RoadSignWrongWay$", [],
            o => new(ItemBox.Of(0.2, 2.3, 2), 0, Tint: "E0393E"), Turn: 90),
        // Measured (Flag16m's pole): 1 m below the origin.
        new("Flag", "Flag", "Signs and decoration", @"^Flag(?<Size>\d+)m$", ["Size"],
            o => new(ItemBox.Of(0.3, N(o("Size")), 0.3, -1), 0, ItemStandIn.Cylinder, "F2F2F2")),
        // Measured: a truss 1.13 m high and 0.37 m thick, its length across the item's X; the upright one 0.92 m square.
        new("ShowRig", "Show rig", "Signs and decoration", @"^ShowRig(?<Piece>Straight|Vertical)(?<Size>\d+)m$", ["Piece", "Size"],
            o => new(o("Piece") == "Vertical" ? ItemBox.Of(0.92, N(o("Size")), 0.92) : ItemBox.Of(N(o("Size")), 1.13, 0.37), 0, Tint: Metal),
            Labels: new() { ["Piece:Vertical"] = "Upright" }),
        // Measured: 32 m long along the item's Z from 2 m behind its origin, the size in the name is the height. Placed by
        // their middle with a quarter turn, so an arch at the road's middle spans the road.
        new("TunnelArch", "Tunnel support arch", "Signs and decoration", @"^TunnelSupportArch(?<Piece>8m|16m|Center)$", ["Piece"],
            o => new(o("Piece") switch { "16m" => new ItemBox(-1, 1, -2, 15.3, -2, 30), "8m" => new ItemBox(-1, 1, -2, 7.3, -2, 30), _ => new ItemBox(-1, 1, 0, 1.9, 0, 32) }, 0, Tint: Metal),
            Labels: new() { ["Piece:8m"] = "8 m", ["Piece:16m"] = "16 m", ["Piece:Center"] = "Centre piece" }, Order: new() { ["Piece"] = ["8m", "16m", "Center"] },
            Turn: 90, Centred: true),

        // ---- Lights.
        // Measured: straight tubes stand upright from the origin (0.28 m and 0.45 m thick); curves lie flat, a quarter
        // circle of the named radius from the origin.
        new("LightTube", "Light tube", "Lights", @"^LightTube(?<Thickness>Small|Big)(?<Size>\d+)m(?<Shape>|Curve)$", ["Thickness", "Shape", "Size"],
            o =>
            {
                var (size, r) = (N(o("Size")), o("Thickness") == "Big" ? 0.22 : 0.14);
                return o("Shape") == "Curve" ? new(new ItemBox(0, size + r, -r, r, -r, size), Underside, ItemStandIn.Arc)
                    : new(ItemBox.Of(2 * r, size, 2 * r), 0, ItemStandIn.Cylinder);
            }, Tint: Light, Labels: new() { ["Shape:"] = "Straight" }, Order: new() { ["Thickness"] = ["Small", "Big"] }),
        // Measured: the origin in the middle; X2 is twice as high.
        new("LightCube", "Light cube", "Lights", @"^LightCube(?<Shape>|Slope|SlopeCornerOut|SlopeDiag|Arch)(?<Size>\d+)m(?<Height>|X2)$", ["Shape", "Size", "Height"],
            o => new(ItemBox.Centred(N(o("Size")), N(o("Size")) * Times(o("Height")), N(o("Size"))), Underside), Tint: Light,
            Labels: new() { ["Shape:"] = "Cube", ["Shape:SlopeCornerOut"] = "Slope, outer corner", ["Shape:SlopeDiag"] = "Slope, diagonal" },
            Order: new() { ["Shape"] = ["", "Slope", "SlopeCornerOut", "SlopeDiag", "Arch"] }),
        new("LightCylinder", "Light cylinder", "Lights", @"^LightCylinder(?<Shape>|Quarter)(?<Size>\d+)m$", ["Shape", "Size"],
            o => new(ItemBox.Centred(N(o("Size")), N(o("Size")), N(o("Size"))), Underside, o("Shape").Length == 0 ? ItemStandIn.Cylinder : ItemStandIn.Box), Tint: Light,
            Labels: new() { ["Shape:"] = "Full" }),
        // Measured: the full and the quarter one have the origin in the sphere's middle, the half one stands on its flat side.
        new("LightSphere", "Light sphere", "Lights", @"^LightSphere(?<Shape>|Demi|Quarter)(?<Size>\d+)m$", ["Shape", "Size"],
            o => o("Shape") == "Demi" ? new(ItemBox.Of(N(o("Size")), N(o("Size")) / 2, N(o("Size"))), 0, ItemStandIn.HalfSphere)
                : new(ItemBox.Centred(N(o("Size")), N(o("Size")), N(o("Size"))), Underside, ItemStandIn.Sphere), Tint: Light,
            Labels: new() { ["Shape:"] = "Full", ["Shape:Demi"] = "Half" }),
        new("LightCone", "Light cone", "Lights", @"^LightCone(?<Size>\d+)mX2$", ["Size"],
            o => new(ItemBox.Centred(N(o("Size")), 2 * N(o("Size")), N(o("Size"))), Underside, ItemStandIn.Cone), Tint: Light),

        // ---- Inflatables. Measured: mats are 8 m squares from the origin's height up, tubes 6 m across with the origin on their axis.
        new("InflatableBorder", "Inflatable border", "Inflatables", @"^InflatableBorder1m(?<Piece>Straight\d+m|CornerIn|CornerOut|Curve\dOut|Curve\dIn)$", ["Piece"],
            o => new(o("Piece").StartsWith("Straight") ? ItemBox.Of(1, 1, N(o("Piece"))) : o("Piece").StartsWith("Corner") ? ItemBox.Of(4, 1, 4) : ItemBox.Of(8, 1, 8), 0), Tint: Inflatable,
            Order: new() { ["Piece"] = ["Straight1m", "Straight2m", "Straight4m", "Straight8m", "Straight16m", "CornerIn", "CornerOut", "Curve0Out", "Curve1Out", "Curve2Out", "Curve4In", "Curve5In"] }),
        new("InflatableMat", "Inflatable mat", "Inflatables", @"^InflatableMat(?<Height>\d)m(?<Piece>Straight1x1|Curve\d)$", ["Height", "Piece"],
            o => new(ItemBox.Of(8 * (o("Piece").StartsWith("Curve") ? N(o("Piece")) : 1), N(o("Height")), 8 * (o("Piece").StartsWith("Curve") ? N(o("Piece")) : 1)), 0), Tint: Inflatable,
            Labels: new() { ["Piece:Straight1x1"] = "Square" }, Order: new() { ["Piece"] = ["Straight1x1", "Curve1", "Curve2", "Curve3", "Curve4"] }),
        new("InflatableMatSlope", "Inflatable mat slope", "Inflatables", @"^InflatableMat(?<Height>0To\dm|1m)Slope(?<Piece>[A-Za-z0-9]+)$", ["Height", "Piece"],
            o => new(ItemBox.Of(8, o("Height") == "1m" ? 2 : N(o("Height")[3..]), 8), 0), Tint: Inflatable,
            Labels: new()
            {
                ["Height:0To1m"] = "0 to 1 m", ["Height:0To2m"] = "0 to 2 m", ["Height:0To4m"] = "0 to 4 m", ["Height:1m"] = "1 m mat, sloped",
                ["Piece:Base1x1"] = "Base", ["Piece:Straight1x1"] = "Straight", ["Piece:StraightDiagIn"] = "Diagonal, in", ["Piece:StraightDiagOutv2"] = "Diagonal, out",
                ["Piece:End1x1"] = "End", ["Piece:4Straight1x1"] = "Straight (slope 4)", ["Piece:8Straight1x1"] = "Straight (slope 8)",
                ["Piece:8Start1x1"] = "Start (slope 8)", ["Piece:8End1x1"] = "End (slope 8)",
            },
            Order: new() { ["Piece"] = ["Base1x1", "Straight1x1", "End1x1", "StraightDiagIn", "StraightDiagOutv2", "4Straight1x1", "8Start1x1", "8Straight1x1", "8End1x1"] }),
        // The mat's underside on the road (measured: 1 m below the origin with the tube in the mat's middle, 2 m where the tops are level).
        new("InflatableMatToTube", "Inflatable mat to tube", "Inflatables", @"^InflatableMat4mToTube6m(?<Piece>Center|Flat)(?<Length>|X2)$", ["Piece", "Length"],
            o => new(ItemBox.Of(8, 6, 8 * Times(o("Length")), o("Piece") == "Center" ? -1 : -2), Underside), Tint: Inflatable,
            Labels: new() { ["Piece:Center"] = "Tube in the middle", ["Piece:Flat"] = "Tops level" }),
        new("InflatableTube", "Inflatable tube", "Inflatables",
            @"^InflatableTube(?<Piece>Straight|Curve\d|Slope2Straight|Slope4Straight|SlopeBase|SlopeStart|SlopeEnd)(?<Length>|X2|X4)$", ["Piece", "Length"],
            o => o("Piece").StartsWith("Curve") ? new(ItemBox.Centred(8 * N(o("Piece")), 6, 8 * N(o("Piece"))), Underside)
                : new(ItemBox.Centred(6, 6, 8 * Times(o("Length"))), Underside, o("Piece") == "Straight" ? ItemStandIn.Along : ItemStandIn.Box), Tint: Inflatable,
            Labels: new() { ["Piece:Slope2Straight"] = "Slope 2, straight", ["Piece:Slope4Straight"] = "Slope 4, straight", ["Piece:SlopeBase"] = "Slope, base", ["Piece:SlopeStart"] = "Slope, start", ["Piece:SlopeEnd"] = "Slope, end" },
            Order: new() { ["Piece"] = ["Straight", "Curve1", "Curve2", "Curve3", "Curve4", "SlopeBase", "SlopeStart", "Slope2Straight", "Slope4Straight", "SlopeEnd"] }),

        // ---- Gates: the game's gate items (not its gate blocks, which the editor's own Gate objects can look like). They
        // work as in the game by being there: the effect and car gates by their own trigger, the race's gates by what the
        // map's file says of them (Waypoint). The size in the name is the width. Measured: a beam 8 m over the origin with
        // the see-through plane under it (the start has none); the three older car gates are big themed frames on the ground.
        new("EffectGate", "Effect gate", Gates, @"^GateSpecial(?<Size>\d+)m(?<Effect>[A-Za-z]+\d?)$", ["Effect", "Size"],
            // (The colours of the editor's own effect gates, Surfaces.EffectGate.)
            o => GateLook(N(o("Size")), o("Effect") switch
            {
                "Turbo" => "F0D020", "Turbo2" => "E03020", "TurboRoulette" => "F08020", "Boost" => "F0B030", "Boost2" => "E04030", "SlowMotion" => "40A0F0",
                "NoSteering" => "C050E0", "NoBrake" => "E06090", "NoEngine" => "808890", "Cruise" => "30C0C0", "Fragile" => "F07030", "Reset" => "40D060", _ => null,
            }), Tint: "E0E0E0", Plane: true,
            Labels: new()
            {
                ["Effect:Turbo2"] = "Turbo (red)", ["Effect:TurboRoulette"] = "Turbo roulette", ["Effect:Boost"] = "Reactor boost", ["Effect:Boost2"] = "Reactor boost (red)",
                ["Effect:SlowMotion"] = "Slow motion", ["Effect:NoSteering"] = "No steering", ["Effect:NoBrake"] = "No brakes", ["Effect:NoEngine"] = "No engine",
            },
            Order: new() { ["Effect"] = ["Turbo", "Turbo2", "TurboRoulette", "Boost", "Boost2", "SlowMotion", "NoSteering", "NoBrake", "NoEngine", "Cruise", "Fragile", "Reset"] }),
        // The sized gates, and the three the game had before them (one size each, named the other way round).
        new("CarGate", "Car gate", Gates, @"^(?:GateGameplay(?<Car>Stadium|Snow|Rally|Desert)(?<Size>\d+)m|(?<Car>Snow|Rally|Desert)GateGameplay(?<Size>))$", ["Car", "Size"],
            o => GateLook(o("Size").Length == 0 ? 32 : N(o("Size")), o("Car") switch { "Snow" => "A0D8FF", "Rally" => "C08040", "Desert" => "E0C060", _ => null }),
            Tint: "E0E0E0", Plane: true,
            Labels: new() { ["Size:"] = "Older gate" },
            Order: new() { ["Car"] = ["Stadium", "Snow", "Rally", "Desert"], ["Size"] = ["4", "8", "16", "24", "32", ""] }),
        new("StartGate", "Start gate", Gates, @"^GateStart(?<Shape>Center|Left|Right)(?<Size>\d+)m$", ["Shape", "Size"],
            o => GateLook(N(o("Size"))), Tint: "20D040", Labels: GateShapes, Order: new() { ["Shape"] = ["Center", "Left", "Right"] }, Waypoint: Waypoint.Start, Plane: true),
        new("CheckpointGate", "Checkpoint gate", Gates, @"^GateCheckpoint(?<Shape>Center|Left|Right)(?<Size>\d+)m(?:v2)?$", ["Shape", "Size"],
            o => GateLook(N(o("Size"))), Tint: "2080FF", Labels: GateShapes, Order: new() { ["Shape"] = ["Center", "Left", "Right"] }, Waypoint: Waypoint.Checkpoint, Plane: true),
        // Two makes of the finish: "GateFinishCenter8mv2" and "GateFinish8m".
        new("FinishGate", "Finish gate", Gates, @"^GateFinish(?<Shape>|Center)(?<Size>\d+)m(?:v2)?$", ["Shape", "Size"],
            o => GateLook(N(o("Size"))), Tint: "E02020", Labels: GateShapes, Order: new() { ["Shape"] = ["Center", ""] }, Waypoint: Waypoint.Finish, Plane: true),
        new("MultilapGate", "Start / finish gate (laps)", Gates, @"^GateMultilap(?<Shape>Center|Left|Right)(?<Size>\d+)m$", ["Shape", "Size"],
            o => GateLook(N(o("Size"))), Tint: "F0C020", Labels: GateShapes, Order: new() { ["Shape"] = ["Center", "Left", "Right"] }, Waypoint: Waypoint.StartFinish, Plane: true),
    ];

    private static readonly Lazy<(List<ItemFamily> Families, Dictionary<string, PlaceableItem> ByName)> Catalogue = new(Build);

    /// <summary>The kinds, in the menu's order.</summary>
    public static IReadOnlyList<ItemFamily> Families => Catalogue.Value.Families;

    /// <summary>The item of that name, or null when the catalogue has none.</summary>
    public static PlaceableItem? Find(string? name) => name is not null && Catalogue.Value.ByName.TryGetValue(name, out var item) ? item : null;

    /// <summary>Names of <see cref="Names"/> no kind takes (none, unless a name was added without a rule).</summary>
    public static IEnumerable<string> Unmatched => Names.Where(n => Find(n) is null);

    private static (List<ItemFamily>, Dictionary<string, PlaceableItem>) Build()
    {
        var families = new List<ItemFamily>();
        var byName = new Dictionary<string, PlaceableItem>(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            var pattern = new Regex(rule.Pattern, RegexOptions.CultureInvariant);
            var matches = Names.Where(n => !byName.ContainsKey(n)).Select(n => (Name: n, Match: pattern.Match(n))).Where(m => m.Match.Success)
                .Select(m => (m.Name, Options: rule.Axes.Select(a => m.Match.Groups[a].Value).ToArray())).ToList();
            if (matches.Count == 0) continue;
            // Each option's values in the order the editor lists them: as the rule says, else by size ("" first).
            var axes = rule.Axes.Select((key, i) =>
            {
                var values = matches.Select(m => m.Options[i]).Distinct().ToList();
                values.Sort((a, b) => Rank(rule, key, a, b));
                return new ItemAxis(key, key, values.Select(v => (v, ValueLabel(rule, key, v))).ToList());
            }).ToList();
            var family = new ItemFamily { Key = rule.Key, Label = rule.Label, Group = rule.Group, OnRoad = rule.OnRoad, Axes = axes };
            // Items in the order of their options: the first is the kind's default.
            int Index(int axis, string value) => axes[axis].Values.Select(v => v.Value).ToList().IndexOf(value);
            foreach (var m in matches.OrderBy(m => string.Concat(m.Options.Select((v, i) => (char)('A' + Index(i, v))))))
            {
                var look = rule.Look(key => m.Options[Array.IndexOf(rule.Axes, key)]);
                var box = Measured.TryGetValue(m.Name, out var measured) ? Swept(measured, rule.Spin) : look.Box;
                var item = new PlaceableItem(m.Name, family, m.Options, box, double.IsNaN(look.Ground) ? box.MinY : look.Ground, look.Shape, look.Tint ?? rule.Tint)
                    { Turn = rule.Turn, Centred = rule.Centred, Snap = Snaps.GetValueOrDefault(m.Name), Waypoint = rule.Waypoint, Plane = rule.Plane };
                family.Items.Add(item);
                byName[m.Name] = item;
            }
            families.Add(family);
        }
        return (families, byName);
    }

    /// <summary>What a part measured at rest sweeps when it turns about the item's Y or Z axis (through the origin).</summary>
    private static ItemBox Swept(ItemBox b, char spin)
    {
        double Reach(double min, double max) => Math.Max(Math.Abs(min), Math.Abs(max));
        if (spin == 'Y')
        {
            var r = Math.Max(Reach(b.MinX, b.MaxX), Reach(b.MinZ, b.MaxZ));
            return b with { MinX = -r, MaxX = r, MinZ = -r, MaxZ = r };
        }
        if (spin == 'Z')
        {
            var r = Math.Max(Reach(b.MinX, b.MaxX), Reach(b.MinY, b.MaxY));
            return b with { MinX = -r, MaxX = r, MinY = -r, MaxY = r };
        }
        return b;
    }

    private static int Rank(Rule rule, string axis, string a, string b)
    {
        if (rule.Order is { } order && order.TryGetValue(axis, out var list))
            return Array.IndexOf(list, a).CompareTo(Array.IndexOf(list, b));
        // Numbers by size, where both start with one or both have the same text before it; else by text.
        var (ma, mb) = (Regex.Match(a, @"^(\D*)(\d+)"), Regex.Match(b, @"^(\D*)(\d+)"));
        if (ma.Success && mb.Success && ma.Groups[1].Value == mb.Groups[1].Value && ma.Groups[2].Value != mb.Groups[2].Value)
            return int.Parse(ma.Groups[2].Value).CompareTo(int.Parse(mb.Groups[2].Value));
        return string.CompareOrdinal(a, b);
    }

    private static string ValueLabel(Rule rule, string axis, string value)
    {
        if (rule.Labels is { } labels && labels.TryGetValue($"{axis}:{value}", out var label)) return label;
        if (axis == "Speed") return value.Length == 0 ? "None" : $"Level {value}";
        if (value.Length == 0) return axis switch { "Motion" => "Static", "Height" or "Length" => "1x", _ => "Standard" };
        if (Regex.Match(value, @"^X(\d)$") is { Success: true } times) return $"{times.Groups[1].Value}x";
        if (Regex.IsMatch(value, @"^\d+$")) return $"{value} m";
        // "Straight16m" -> "Straight 16 m", "Curve0Out" -> "Curve 0 out", "CornerIn" -> "Corner in".
        var words = Regex.Replace(Regex.Replace(value, @"(\d+)m(?![a-z])", " $1 m "), @"(?<=[a-z])(?=[A-Z0-9])|(?<=[0-9])(?=[A-Z])", " ");
        words = Regex.Replace(words, @"\s+", " ").Trim();
        return words.Length == 0 ? value : char.ToUpperInvariant(words[0]) + words[1..].ToLowerInvariant();
    }

    /// <summary>
    /// The catalogue for the editor: { "families": [ { "key", "label", "group", "onRoad", "axes": [ { "key", "label",
    /// "values": [ { "value", "label" } ] } ], "items": [ { "name", "options": [ value per axis ] } ] } ] }.
    /// </summary>
    public static string Json()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("families");
            foreach (var family in Families)
            {
                w.WriteStartObject();
                w.WriteString("key", family.Key);
                w.WriteString("label", family.Label);
                w.WriteString("group", family.Group);
                w.WriteBoolean("onRoad", family.OnRoad);
                w.WriteStartArray("axes");
                foreach (var axis in family.Axes)
                {
                    w.WriteStartObject();
                    w.WriteString("key", axis.Key);
                    w.WriteString("label", axis.Label);
                    w.WriteStartArray("values");
                    foreach (var (value, label) in axis.Values)
                    {
                        w.WriteStartObject();
                        w.WriteString("value", value);
                        w.WriteString("label", label);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("items");
                foreach (var item in family.Items)
                {
                    w.WriteStartObject();
                    w.WriteString("name", item.Name);
                    w.WriteStartArray("options");
                    foreach (var option in item.Options) w.WriteStringValue(option);
                    w.WriteEndArray();
                    // How the item stands on a road (PlacedItems), for the editor's ghost while placing.
                    w.WriteStartArray("box");
                    foreach (var v in new[] { item.Box.MinX, item.Box.MaxX, item.Box.MinY, item.Box.MaxY, item.Box.MinZ, item.Box.MaxZ }) w.WriteNumberValue(v);
                    w.WriteEndArray();
                    w.WriteNumber("ground", item.Ground);
                    w.WriteString("tint", item.Tint);
                    if (item.Turn != 0) w.WriteNumber("turn", item.Turn);
                    if (item.Centred) w.WriteBoolean("centred", true);
                    if (item.Waypoint != Waypoint.None) w.WriteString("waypoint", item.Waypoint.ToString());
                    if (item.Plane) w.WriteBoolean("plane", true);
                    if (item.Shape is ItemStandIn.Cylinder or ItemStandIn.Sphere or ItemStandIn.HalfSphere or ItemStandIn.Cone) w.WriteBoolean("round", true);
                    // How it snaps to other items (the editor attaches items by it).
                    if (item.Snap is { } snap)
                    {
                        w.WriteStartArray("grid");
                        w.WriteNumberValue(snap.GridH);
                        w.WriteNumberValue(snap.GridV);
                        w.WriteEndArray();
                        if (snap.Magnets.Length > 0)
                        {
                            w.WriteStartArray("magnets");
                            foreach (var v in snap.Magnets) w.WriteNumberValue(v);
                            w.WriteEndArray();
                        }
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
