using System.Numerics;
using TmSpline.Core.Model;

namespace TmSpline.Core.Geometry;

public readonly record struct Triangle(int A, int B, int C, int Material, int Segment = 0);

/// <summary>
/// What a light of an item is like: the importer's settings for a spot light (the color as sRGB hex digits, the reach
/// in meters, the cone's angles in degrees: full strength inside the inner one, none outside the outer one).
/// </summary>
public sealed record LightKind(string Name, string Color, double Intensity, double Distance, double InnerAngle, double OuterAngle, bool NightOnly)
{
    /// <summary>
    /// The lamp under the road curb's lip, after the game's own (Light\RoadBorderSpot.Light.Gbx, read by hand: color,
    /// strength 1.1, radius 40, spot angles 140 and 170, at night only). The game's is one spot made of two sub-lights
    /// side by side (SubLightCountX 2), which show as two reflections below the lamp, some 0.46 m apart in a
    /// screenshot. The importer has no such setting (and a light's emitting size, as radius and length or as the
    /// spot's sizes, changes nothing in the game), so here a lamp is two lights. This is the one that reaches as far
    /// as the game's, and it carries most of the strength: the short one does not reach the road's middle, and with
    /// half the strength each the road looked darker than the game's (0.8 looked closer to it than 0.55).
    /// </summary>
    /// <remarks>
    /// Both cannot reach that far: the game leaves lights out where more than about sixteen of an item's reach a
    /// point, which shows as dark blades on the road (seen with two of 35 m per lamp: sixteen on most of the road,
    /// eighteen in the blades, each where the reach of two lamps 64 m apart met). One of 40 m per lamp makes ten at
    /// most on a road alone, the short one four more.
    /// </remarks>
    public static readonly LightKind CurbLamp = new("Lamp", "F1EDE2", 0.8, 40, 140, 170, NightOnly: true);

    /// <summary>
    /// The lamp's other light, for its second reflection and the road's edge: half the game's strength, with a short
    /// reach (16 m still shows as a reflection; 5 m did not).
    /// </summary>
    public static readonly LightKind CurbLampNear = CurbLamp with { Name = "LampNear", Intensity = 0.55, Distance = 16 };
}

/// <summary>
/// A spot light of an item: where it is, which way it shines and which way is up for it, in the item's own frame.
/// (The up is the game lamp's: its sideways axis along the road.)
/// </summary>
public sealed record MeshLight(Vector3 Position, Vector3 Direction, Vector3 Up, LightKind Kind);

/// <summary>
/// One exportable mesh (becomes one item). Positions are in the item's local frame: for normal chunks that is the
/// shared track origin without rotation (so seams between chunks are bit-identical); chunks with a directional
/// effect (boost) are rotated so their local +Z points along the effect direction.
/// </summary>
public sealed class MeshChunk
{
    public required string Name { get; init; }
    /// <summary>Item pivot relative to the track origin.</summary>
    public Vec3d ItemOffset { get; init; } = Vec3d.Zero;
    public ItemFrame Frame { get; init; } = ItemFrame.Identity;
    public Effect Effect { get; init; } = Effect.None;
    /// <summary>For directional effects: where (track space, chunk middle) and which way the effect pushes.</summary>
    public Vec3d EffectCenter { get; init; }
    public Vec3d EffectDirection { get; init; }
    /// <summary>The effect direction before its tilt, i.e. in the road plane (the preview draws boosts with it).</summary>
    public Vec3d EffectRoadDirection { get; init; }

    /// <summary>Race waypoint this item is (Item.xml Waypoint type), or None for road pieces.</summary>
    public Waypoint Waypoint { get; init; }
    /// <summary>
    /// For a gate of our own (GateObjects): the effect its trigger gives, by the game's name for it (a surface's
    /// gameplay id). The exported item is made such a gate after the import (ItemExporter.MakeEffectGate).
    /// </summary>
    public string? TriggerGameplay { get; init; }
    /// <summary>
    /// For a gate of our own with a directed effect (the reactor boosts): which way the effect points, in the item's
    /// own frame (the trigger surface's GameplayMainDir). Null: as the importer leaves it (the item's +Z).
    /// </summary>
    public Vector3? TriggerDirection { get; init; }
    /// <summary>
    /// The mesh is exported with vertex colours of this grey (0 black to 1 white): the game's effect planes
    /// (TriggerFX materials) take their opacity from them, white fully there, and show nothing without (black).
    /// </summary>
    public double? VertexShade { get; init; }
    /// <summary>Linked checkpoint group of a checkpoint gate (TrackPoint.CheckpointGroup), 0 when not linked.</summary>
    public int WaypointOrder { get; init; }
    /// <summary>Color of the placed item (the game's palette); what it tints depends on the materials.</summary>
    public ItemColor Color { get; set; }
    /// <summary>Invisible trigger meshes (exported as "_trigger_…" objects without materials).</summary>
    public List<MeshChunk> Triggers { get; } = new();
    /// <summary>Visible but non-collidable meshes (exported as "_notcollidable_…" objects, with their own materials).</summary>
    public List<MeshChunk> NotCollidable { get; } = new();

    /// <summary>All materials of this item: its own and those of its non-collidable parts (for the MeshParams).</summary>
    public IEnumerable<TmMaterial> AllMaterials => Materials.Concat(NotCollidable.SelectMany(c => c.Materials)).Distinct();
    /// <summary>Spawn points (exported as empty "_socket_start" objects): item-local position and rotation in degrees (FBX XYZ order).</summary>
    public List<(Vec3d Position, Vec3d RotationDegrees)> Sockets { get; } = new();
    /// <summary>Lights (exported as light objects, with their settings in the MeshParams).</summary>
    public List<MeshLight> Lights { get; } = new();
    public List<Vector3> Positions { get; } = new();
    public List<Vector3> Normals { get; } = new();
    public List<Vector2> Uv0 { get; } = new();
    public List<Vector2> Uv1 { get; } = new();
    /// <summary>
    /// Per vertex: (distance along the track, across) on the driving surface, or <see cref="NoSurface"/> elsewhere.
    /// Only for the editor (placing objects); builders may leave it empty.
    /// </summary>
    public List<Vector2> Surface { get; } = new();
    public List<Triangle> Triangles { get; } = new();

    public static readonly Vector2 NoSurface = new(float.NaN, float.NaN);

    /// <summary>Adds the triangle wound so that its front (counter-clockwise) side faces along <paramref name="normal"/>.</summary>
    public static void AddFacing(MeshChunk chunk, Triangle t, Vector3 normal)
    {
        var p = chunk.Positions;
        var face = Vector3.Cross(p[t.B] - p[t.A], p[t.C] - p[t.A]);
        chunk.Triangles.Add(Vector3.Dot(face, normal) >= 0 ? t : t with { B = t.C, C = t.B });
    }
    public List<TmMaterial> Materials { get; } = new();

    public int MaterialIndex(TmMaterial material)
    {
        var i = Materials.IndexOf(material);
        if (i >= 0) return i;
        Materials.Add(material);
        return Materials.Count - 1;
    }
}

public sealed class RoadMeshSettings
{
    /// <summary>
    /// The roads as the solids the land is cut by (BooleanSeam), not for the export: a segment without underside has no
    /// slab there, only its curbs (closed on their own; without borders nothing, as in a gap). The land under it is cut by
    /// the road's free space alone, a little under the driving surface, so the land is its floor. (Cut by a slab, the
    /// land's hollow round it showed where no underside covered it: on a curled edge's back.) Where it meets a segment
    /// with underside, that one's slab is capped.
    /// </summary>
    public bool LandSolids { get; init; }
    public double Thickness { get; set; } = 0.5;
    /// <summary>
    /// Curb width, from the road's edge outwards: as the game's RoadTech curbs, which reach from x = 1.5 in the cell to
    /// the edge of the driving surface at the matching road width of 25.61 m (both matched in game by the user).
    /// </summary>
    public double BorderThickness { get; set; } = 1.695;
    /// <summary>Approximate width of one column of the driving surface, in meters.</summary>
    public double ColumnWidth { get; set; } = 4.0;
    /// <summary>Maximum angle between two columns of a bent surface (pipes, sausages), in degrees.</summary>
    public double MaxColumnAngleDegrees { get; set; } = 7.5;
    /// <summary>Chunks are split at the first ring past this length. Use <see cref="double.PositiveInfinity"/> for a single item.</summary>
    public double MaxChunkLength { get; set; } = 128.0;
    /// <summary>Texture tiling for the base UV layer, in meters per UV unit.</summary>
    public double TextureScale { get; set; } = 8.0;
    /// <summary>Length of one road texture repeat along the track, in meters. Across the road the texture always spans the full width (see <see cref="RoadTextureEdge"/>).</summary>
    public double RoadTextureLength { get; set; } = 32.0;
    /// <summary>
    /// Share of the road texture (0..0.5) left out on each side, for the Road* materials. Their textures run on under the
    /// curbs, with dark bands at their edges; the texture is stretched across the road, so a fixed share hides them at
    /// any width. 9 % of a 26.25 m span was the best of the candidates on all four road surfaces in game
    /// (tools/RoadInset); the texture then still ran 0.32 m under each curb. Over the 25.61 m driving surface alone the
    /// same layout (meters per texture and where it is cut off) is 10 %.
    /// </summary>
    public double RoadTextureInset { get; set; } = 0.1;
    /// <summary>
    /// Share of the road texture, inside the inset on each side, that is the road's edge: the coloured band and the white
    /// line of the Road* textures (RoadTech: v 0.11 to 0.195, RoadBump the same, RoadIce's red line at 0.186). This part
    /// keeps its width in meters whatever the road's width (see <see cref="RoadTextureWidth"/>); only the texture's
    /// middle is stretched over the rest. 0: the whole texture is stretched across the road.
    /// </summary>
    public double RoadTextureEdge { get; set; } = 0.1;
    /// <summary>
    /// The road width at which the Road* textures lie at the game's own scale (the game's road, where the texture
    /// inside the insets is exactly as wide as the road). The edge part is as wide as it is there, at every width.
    /// </summary>
    public double RoadTextureWidth { get; set; } = TrackPoint.DefaultWidth;
    /// <summary>Directional effects (boost) are split into chunks of at most this length, each aimed separately.</summary>
    public double EffectChunkLength { get; set; } = 8.0;
    public RotationConvention Rotation { get; set; } = RotationConvention.Default;
    /// <summary>Keep every chunk in track space (no item offset or rotation), e.g. for the editor preview.</summary>
    public bool WorldSpace { get; set; }
    /// <summary>Material of the see-through plane inside checkpoint/finish gates (null = no plane).</summary>
    public TmMaterial? GateCurtain { get; set; } = Surfaces.GateCurtain;
}

public static class RoadMeshBuilder
{
    /// <summary>
    /// An edge of the cross-section in ring-local (right, up) coordinates: either a straight line from (X0, Y0) to
    /// (X1, Y1), or — when <see cref="Arc"/> is set — the bent road surface from surface coordinate S0 to S1,
    /// offset by Lift along its normal.
    /// </summary>
    /// <param name="DecalYaw">For the boost decal: texture rotation in radians (boost direction, positive = right).</param>
    /// <param name="DecalStart">For the boost decal: distance where the segment starts.</param>
    /// <param name="DecalPadLength">For the boost decal: length of one texture square, fitted so the segment holds whole pads.</param>
    private readonly record struct Edge(string Key, double X0, double Y0, double X1, double Y1, int Columns, TmMaterial Material,
        double DecalYaw = 0, double DecalStart = 0, double DecalPadLength = 1)
    {
        public SurfaceArc? Arc { get; init; }
        /// <summary>
        /// A straight edge that carries the road on past the driving surface's edge (under a curb's lip): the surface
        /// coordinate at its two ends, as if the surface went on there, so the road's texture runs on over it.
        /// </summary>
        public (double A, double B)? RoadAcross { get; init; }
        /// <summary>A straight edge of a curb textured as the game's: the texture's v at its two ends (u: once per <see cref="CurbTextureLength"/> along the road).</summary>
        public (double A, double B)? Tex { get; init; }
        /// <summary>
        /// With <see cref="Tex"/>: the texture lies the other way round, its u across (Tex is u at the two ends) and its
        /// v along the road, once per this many meters.
        /// </summary>
        public double? TexAlong { get; init; }
    }

    /// <summary>The game's curb textures repeat once per block along the road, meters.</summary>
    private const double CurbTextureLength = 32;

    /// <summary>
    /// A border style's cross-section as the game's blocks have it (measured on RoadTechStraight, RallyCastleRoadStraight
    /// and OpenTechRoadStraight), in the curb's frame at its natural height: the outline's corners from the road's edge
    /// to the top of the outer face, in meters out from the edge and up. Below that every curb is closed alike (outer
    /// face, bottom: see CurbBottom).
    /// </summary>
    /// <param name="Tag">Short name; the style's edges have keys of their own with it (see Profile).</param>
    /// <param name="Height">The outline's height as in the game; 0: flat, the border height does nothing.</param>
    /// <param name="Tex">Per edge of the outline the game's texture v at its two corners.</param>
    /// <param name="RoadEdges">How many of the first edges are road, not curb: the road's own material and texture.</param>
    /// <param name="OuterTex">The texture's v at the top of the outer face (it runs on down the face at the usual scale).</param>
    /// <param name="OuterIsBorder">Whether the outer face is curb (else a plain side, as the slab's).</param>
    private sealed record CurbStyle(string Tag, double Height, (double Out, double Up)[] Corners, (double A, double B)[] Tex, int RoadEdges,
        double OuterTex, bool OuterIsBorder)
    {
        public double Width => Corners[^1].Out;
        /// <summary>
        /// Not 0: the style's texture lies the other way round, <see cref="Tex"/> being its u at the corners, and its v
        /// runs along the road once per this many meters.
        /// </summary>
        public double Along { get; init; }
        /// <summary>
        /// A bar along the curb, apart from its outline (the road curb's, in front of the recess under its lip: it keeps
        /// wheels out of there): its corners, drawn as the outline's (on the left: each face's outside on the right of its
        /// direction), standing on the road (it stays where it is under a higher curb), and per face the texture's v.
        /// </summary>
        public (double Out, double Up)[] Bar { get; init; } = Array.Empty<(double, double)>();
        public (double A, double B)[] BarTex { get; init; } = Array.Empty<(double, double)>();
        /// <summary>The share of the curb's lightmap room its pieces (lamps, brackets) get; 0: it has none.</summary>
        public double PieceShare { get; init; }

        /// <summary>
        /// Per corner of the outline, then of the bar, the share of the curb's lightmap room up to it: by length, 0 at the
        /// road's edge, the outline first, then the bar, then the pieces' room up to 1.
        /// </summary>
        public (double[] Outline, double[] Bar) Shares()
        {
            static double[] Reach((double Out, double Up)[] corners)
            {
                var reach = new double[corners.Length];
                for (var i = 1; i < corners.Length; i++)
                    reach[i] = reach[i - 1] + Math.Sqrt(Math.Pow(corners[i].Out - corners[i - 1].Out, 2) + Math.Pow(corners[i].Up - corners[i - 1].Up, 2));
                return reach;
            }
            var (outline, bar) = (Reach(Corners), Reach(Bar));
            var total = Math.Max(1e-9, outline[^1] + (bar.Length > 0 ? bar[^1] : 0)) / (1 - PieceShare);
            return (outline.Select(r => r / total).ToArray(), bar.Select(r => (outline[^1] + r) / total).ToArray());
        }
    }

    /// <summary>
    /// A small part set along a curb at regular distances, as on the game's road blocks: triangles in the curb's frame
    /// (meters out from the road's edge, up, along the road from the part's place) with the game's texture coordinates,
    /// wound as the game has them on the left of its blocks.
    /// </summary>
    /// <param name="Every">Meters from one to the next along the road.</param>
    /// <param name="First">The first one's distance along the track.</param>
    /// <param name="OnLip">Hangs under the curb's lip (and goes up with it under a higher curb); else it stands on the road.</param>
    private sealed record CurbPiece(double Every, double First, bool OnLip, (TmMaterial Material, (double Out, double Up, double Along, double U, double V)[] Corners)[] Parts)
    {
        /// <summary>The lights the piece gives: where each is (in the curb's frame, as the corners) and which way it shines (out, up).</summary>
        public ((double Out, double Up, double Along) At, (double Out, double Up) Towards, LightKind Kind)[] Lights { get; init; } = [];
        public (double Out, double Up, double Along) Min { get; } = (Parts.SelectMany(p => p.Corners).Min(c => c.Out),
            Parts.SelectMany(p => p.Corners).Min(c => c.Up), Parts.SelectMany(p => p.Corners).Min(c => c.Along));
        public (double Out, double Up, double Along) Max { get; } = (Parts.SelectMany(p => p.Corners).Max(c => c.Out),
            Parts.SelectMany(p => p.Corners).Max(c => c.Up), Parts.SelectMany(p => p.Corners).Max(c => c.Along));
    }

    /// <summary>
    /// The brackets that hold the road curb's bar (the game's RoadTechStraight has one every 8 m, 4 m from the block's
    /// end): a thin fin from the inner face to the bar.
    /// </summary>
    private static readonly CurbPiece CurbBracket = new(8, 4, OnLip: false, new[]
    {
        (Surfaces.CurbBracket, new[]
        {
        (0.508, 0.064, 0.03, 0.019, 0.016), (0.075, 0.423, 0.00, 0.001, 0.016), (0.197, 0.423, 0.03, 0.006, 0.020),
        (0.075, 0.423, 0.00, 0.001, 0.016), (0.508, 0.064, -0.03, 0.019, 0.016), (0.197, 0.423, -0.03, 0.006, 0.020),
        (0.075, 0.423, 0.00, 0.001, 0.016), (0.508, 0.782, 0.03, 0.019, 0.016), (0.197, 0.423, 0.03, 0.006, 0.020),
        (0.197, 0.423, -0.03, 0.006, 0.020), (0.508, 0.782, -0.03, 0.019, 0.016), (0.075, 0.423, 0.00, 0.001, 0.016),
        }),
    });

    /// <summary>
    /// The lamps under the road curb's lip (the game's RoadTechStraight has one every 16 m, 8 m from the block's end): a
    /// lit panel that faces the road, in a housing. Of the game's housing only what can be seen from the road: without its
    /// top (it lies against the lip) and its back (it faces the curb's inner face). Its light as in the game's lamp
    /// (Prefab\TreeGen\RoadBorderSpot): in the panel's middle, just in front of it, towards the road and 11° down;
    /// its two sub-lights as two lights here, to both sides of that (see <see cref="LightKind.CurbLamp"/>).
    /// </summary>
    private static readonly CurbPiece CurbLamp = new(16, 8, OnLip: true, new[]
    {
        (Surfaces.CurbLampCase, new[]
        {
        (0.133, 0.549, -0.28, 0.269, 0.960), (0.133, 0.549, 0.28, 0.269, 0.960), (0.414, 0.640, 0.16, 0.276, 0.943),
        (0.133, 0.549, -0.28, 0.269, 0.960), (0.414, 0.640, 0.16, 0.276, 0.943), (0.414, 0.640, -0.16, 0.276, 0.943),
        (0.133, 0.549, -0.28, 0.268, 0.968), (0.088, 0.528, 0.00, 0.289, 0.969), (0.133, 0.549, 0.28, 0.268, 0.968),
        (0.133, 0.549, -0.28, 0.256, 0.924), (0.414, 0.640, -0.16, 0.276, 0.926), (0.378, 0.822, -0.16, 0.276, 0.942),
        (0.378, 0.822, -0.16, 0.276, 0.942), (0.083, 0.797, -0.28, 0.256, 0.944), (0.133, 0.549, -0.28, 0.256, 0.924),
        (0.083, 0.797, 0.28, 0.256, 0.944), (0.378, 0.822, 0.16, 0.276, 0.942), (0.414, 0.640, 0.16, 0.276, 0.926),
        (0.414, 0.640, 0.16, 0.276, 0.926), (0.133, 0.549, 0.28, 0.256, 0.924), (0.083, 0.797, 0.28, 0.256, 0.944),
        }),
        (Surfaces.CurbLamp, new[]
        {
        (0.088, 0.528, 0.00, -0.983, 0.977), (0.133, 0.549, -0.28, -1.967, 0.915), (0.083, 0.797, -0.28, -1.967, 0.085),
        (0.083, 0.797, -0.28, -1.967, 0.085), (0.034, 0.799, 0.00, -0.983, 0.023), (0.088, 0.528, 0.00, -0.983, 0.977),
        (0.088, 0.528, 0.00, -0.983, 0.977), (0.034, 0.799, 0.00, -0.983, 0.023), (0.083, 0.797, 0.28, 0.000, 0.085),
        (0.083, 0.797, 0.28, 0.000, 0.085), (0.133, 0.549, 0.28, -0.000, 0.915), (0.088, 0.528, 0.00, -0.983, 0.977),
        }),
    })
    {
        Lights =
        [
            ((0.058, 0.677, -0.23), (-0.981, -0.196), LightKind.CurbLamp),
            ((0.058, 0.677, 0.23), (-0.981, -0.196), LightKind.CurbLampNear),
        ],
    };

    private static readonly CurbPiece[] RoadCurbPieces = { CurbBracket, CurbLamp };
    /// <summary>Below this share of their size the curb's pieces are left out (where borders fade in or out).</summary>
    private const double MinPieceScale = 0.5;

    /// <summary>
    /// The game's road curb (the same on its tech, dirt, bump, ice and water roads): the road runs on 0.5 m under a lip,
    /// up an inner face of the road's own material; the lip's nose is on the road's edge, so the curb takes the same
    /// room as the plain box. The texture as on the game's TrackBorders. In front of the recess under the lip runs a
    /// white bar (its top and the face towards the road, as in the game), held by brackets, and under the lip hang lamps
    /// (see RoadCurbPieces).
    /// </summary>
    private static readonly CurbStyle RoadCurb = new("R", 1.0,
        new[] { (0.0, 0.0), (0.499, 0.0), (0.499, 0.8), (0.078, 0.8), (0.0, 0.882), (0.078, 0.965), (0.299, 1.0), (1.695, 1.0) },
        new[] { (0.0, 0.0), (0.0, 0.0), (1.0, 0.947), (0.947, 0.930), (0.930, 0.913), (0.913, 0.884), (0.884, 0.710) },
        RoadEdges: 2, OuterTex: 0.710, OuterIsBorder: true)
    {
        Bar = new[] { (0.007, 0.373), (0.007, 0.473), (0.160, 0.473) },
        BarTex = new[] { (0.019, 0.032), (0.032, 0.051) },
        PieceShare = 0.05,
    };

    /// <summary>The rally castle road's stone kerb: an upright inner face, a narrow flat top and a slope down and away from the road.</summary>
    private static readonly CurbStyle CastleCurb = new("C", 0.75,
        new[] { (0.0, 0.0), (0.0, 0.75), (0.262, 0.75), (0.83, 0.511), (1.5, 0.235) },
        new[] { (0.070, 0.163), (0.163, 0.186), (0.835, 0.910), (0.910, 0.999) },
        RoadEdges: 0, OuterTex: 0.123, OuterIsBorder: true);

    /// <summary>The trim strip along the game's open roads: 2 m wide, level with the road.</summary>
    private static readonly CurbStyle TrimCurb = new("T", 0,
        new[] { (0.0, 0.0), (2.0, 0.0) }, new[] { (0.0, 1.0) }, RoadEdges: 0, OuterTex: 0, OuterIsBorder: false);

    /// <summary>
    /// The wooden strip along the game's snow road (measured on SnowRoadStraight): 1 m wide, level with the road (the
    /// game's has a 7 cm bevel at its outer edge, left out). Its planks' texture is 2 m wide across the strip, from the
    /// road's edge out, and 16 m long along the road, as the road's own.
    /// </summary>
    private static readonly CurbStyle WoodCurb = new("W", 0,
        new[] { (0.0, 0.0), (1.0, 0.0) }, new[] { (0.0, 0.5) }, RoadEdges: 0, OuterTex: 0, OuterIsBorder: false) { Along = 16 };

    private static readonly CurbStyle[] CurbStyles = { RoadCurb, CastleCurb, TrimCurb, WoodCurb };

    /// <summary>
    /// The shape a segment's borders are built in. (As solids to cut the land by, the road curb is the plain box: it
    /// takes the same room, and what is under its lip is no matter there.)
    /// </summary>
    private static BorderStyle BuiltStyle(TrackSegment segment, RoadMeshSettings s) =>
        s.LandSolids && segment.BorderStyle == BorderStyle.Road ? BorderStyle.Simple : segment.BorderStyle;

    /// <summary>The style of a segment's borders; null: the plain box.</summary>
    private static CurbStyle? StyleOf(TrackSegment segment, RoadMeshSettings s) => BuiltStyle(segment, s) switch
    {
        BorderStyle.Road => RoadCurb,
        BorderStyle.Castle => CastleCurb,
        BorderStyle.Trim => TrimCurb,
        BorderStyle.Wood => WoodCurb,
        _ => null,
    };

    /// <summary>
    /// A curb's outline at a ring in the curb's frame (out from the road's edge, up): its corners from the edge to the top
    /// of the outer face, its whole width and its height.
    /// </summary>
    private readonly record struct CurbShape(double Width, double Top, (double U, double V)[] Corners)
    {
        /// <summary>The style's bar at this ring (see CurbStyle.Bar); none: empty.</summary>
        public (double U, double V)[] Bar { get; init; } = Array.Empty<(double, double)>();
        /// <summary>How much of its form in the game a style's outline has here (1: all of it).</summary>
        public double Form { get; init; } = 1;
        /// <summary>The style's height in the game (see <see cref="At"/>).</summary>
        public double Natural { get; init; }

        /// <summary>
        /// Where a point of the style's form in the game is in this outline: what stands on the road stays there, what
        /// hangs on the lip goes up with the top.
        /// </summary>
        public (double U, double V) At(double o, double up, bool onLip) => (o * Form, onLip ? Top - (Natural - up) * Form : up * Form);

        /// <summary>The height of the outer face's top: where land beside the road meets the curb.</summary>
        public double OuterTop => Corners[^1].V;
    }

    /// <summary>
    /// The bent road surface, per side: flat for |s| ≤ A (middle), then a circular arc with curvature K up to |s| = B,
    /// then straight again at the angle the arc reached. s is the distance across the surface from the center
    /// (positive = right). A = 0 and B = half width give a single round arc; a short arc makes a (rounded) triangle.
    /// </summary>
    /// <param name="NormalSign">+1: normal on the driving side (top), -1: the other side (underside).</param>
    /// <param name="ColumnWidth">Meters per column on flat/straight parts.</param>
    /// <param name="MaxColumnAngle">Radians per column on the arc.</param>
    private readonly record struct SurfaceArc(double K, double A, double B, double Half, double S0, double S1, double Lift, double NormalSign,
        double ColumnWidth, double MaxColumnAngle)
    {
        /// <summary>The arc never gets shorter than this share of a side, so a 100 % sausage keeps a hint of a crown.</summary>
        private const double MinArcShare = 0.01;

        /// <summary>
        /// For a surface over the full width with a pinned column (see <see cref="At"/>): how many columns it has, which
        /// one (counted in from either edge) is pinned, and where (distance from the center).
        /// </summary>
        public int Columns { get; init; }
        public int PinColumn { get; init; }
        public double PinAt { get; init; }
        /// <summary>The column (counted in from either edge) that lies on the texture's edge line, 0 without one.</summary>
        public int PinnedColumn => PinColumn > 0 && PinColumn * 2 < Columns && Half > 0 && PinAt > 0 && PinAt < Half ? PinColumn : 0;

        /// <summary>
        /// The full-width surface with its columns: one column on each side (<paramref name="layout"/>'s Pin, counted in
        /// from the edge) lies where the road texture's edge part ends, so the texture can change its scale there.
        /// </summary>
        public static SurfaceArc For(Ring ring, double s0, double s1, double lift, double normalSign, RoadMeshSettings settings, ColumnLayout layout) =>
            For(ring, s0, s1, lift, normalSign, settings) with
            {
                Columns = layout.Count, PinColumn = layout.Pin, PinAt = ring.Width / 2 - TextureEdge(ring.Width, settings),
            };

        public static SurfaceArc For(Ring ring, double s0, double s1, double lift, double normalSign, RoadMeshSettings settings)
        {
            var half = ring.Width / 2;
            var a = half * Math.Clamp(ring.Flat, 0, 0.9);
            var arcLength = (half - a) * Math.Max(MinArcShare, 1 - Math.Clamp(ring.Sausage, 0, 1));
            // Each side bends by Curve / 2 over its arc.
            var k = ring.Curve / 2 / Math.Max(1e-6, arcLength);
            return new SurfaceArc(k, a, a + arcLength, half, s0, s1, lift, normalSign,
                settings.ColumnWidth, settings.MaxColumnAngleDegrees * Math.PI / 180);
        }

        /// <summary>Bend angle at s (constant past the arc), and which side (sign of s).</summary>
        private (double Angle, double Side) Bend(double s) => (K * Math.Clamp(Math.Abs(s) - A, 0, B - A), s < 0 ? -1 : 1);

        public (double X, double Y) Point(double s)
        {
            var side = s < 0 ? -1 : 1;
            var d = Math.Clamp(Math.Abs(s) - A, 0, B - A);
            var a = K * d;
            // Offset from the start of the bend; series expansion keeps it exact as the curvature goes to zero.
            var (bx, by) = Math.Abs(a) < 1e-6 ? (d, K * d * d / 2) : (Math.Sin(a) / K, (1 - Math.Cos(a)) / K);
            // Past the arc the surface continues straight along the final tangent.
            var straight = Math.Max(0, Math.Abs(s) - B);
            bx += straight * Math.Cos(a);
            by += straight * Math.Sin(a);
            var x = side * (Math.Min(Math.Abs(s), A) + bx);
            var (nx, ny) = Normal(s);
            return (x + nx * Lift, by + ny * Lift);
        }

        public (double X, double Y) Normal(double s)
        {
            var (a, side) = Bend(s);
            return (-side * Math.Sin(a), Math.Cos(a));
        }

        public (double X, double Y) Tangent(double s)
        {
            var (a, side) = Bend(s);
            return (Math.Cos(a), side * Math.Sin(a));
        }

        /// <summary>
        /// How many columns each part of one side needs: its length in columns, and for the arc at least one column
        /// per <see cref="MaxColumnAngle"/> of bend. A pure round bend or a flat road gives an even distribution.
        /// </summary>
        public (double Flat, double Arc, double Straight) Weights() =>
        (
            A / ColumnWidth,
            Math.Max((B - A) / ColumnWidth, Math.Abs(K * (B - A)) / MaxColumnAngle),
            (Half - B) / ColumnWidth
        );

        /// <summary>The place of s in "column space": the columns a surface from the center to s needs (signed like s).</summary>
        private double ToT(double s)
        {
            var (wf, wa, ws) = Weights();
            var a = Math.Min(Math.Abs(s), Half);
            var t = a <= A ? (A > 0 ? a / A * wf : 0)
                : a <= B ? wf + (B > A ? (a - A) / (B - A) * wa : 0)
                : wf + wa + (Half > B ? (a - B) / (Half - B) * ws : 0);
            return s < 0 ? -t : t;
        }

        private double FromT(double t)
        {
            var (wf, wa, ws) = Weights();
            var a = Math.Abs(t);
            var s = a <= wf ? (wf > 0 ? a / wf * A : 0)
                : a <= wf + wa ? A + (wa > 0 ? (a - wf) / wa : 0) * (B - A)
                : B + (ws > 0 ? (a - wf - wa) / ws : 0) * (Half - B);
            return (t < 0 ? -1 : 1) * Math.Min(s, Half);
        }

        /// <summary>The share (0..1) of one side's columns, spread by need, that lie further out than |s|.</summary>
        public double ColumnShareBeyond(double s)
        {
            var (wf, wa, ws) = Weights();
            var all = wf + wa + ws;
            return all > 0 ? 1 - Math.Abs(ToT(s)) / all : 0;
        }

        /// <summary>
        /// Surface coordinate of column fraction f (0..1 from S0 to S1). Columns are spread by need, so a narrow,
        /// sharp crown gets enough of them while flat and straight parts get few. With a pinned column (the full-width
        /// surface, see <see cref="PinColumn"/>) that column lies exactly at <see cref="PinAt"/> on both sides; the
        /// others keep their spread, between the center and the pin and between the pin and the edge.
        /// </summary>
        public double At(double f)
        {
            var s = Spread(f);
            if (PinColumn <= 0 || PinColumn * 2 >= Columns || Half <= 0)
                return s;
            // Where the pinned column would lie by need alone (the same distance from the center on both sides).
            var own = Math.Abs(Spread((double)PinColumn / Columns));
            if (own <= 0 || own >= Half || PinAt <= 0 || PinAt >= Half)
                return s;
            var a = Math.Abs(s);
            var moved = a >= own ? PinAt + (a - own) / (Half - own) * (Half - PinAt) : a / own * PinAt;
            return s < 0 ? -moved : moved;
        }

        private double Spread(double f)
        {
            if (Half <= 0)
                return S0 + (S1 - S0) * f;
            // Spread by need in "column space" between the ends' own column coordinates, so the ends land exactly on S0
            // and S1 also when the surface stops short of the full width.
            if (f <= 0) return S0;
            if (f >= 1) return S1;
            var (t0, t1) = (ToT(S0), ToT(S1));
            return FromT(t0 + (t1 - t0) * f);
        }
    }

    /// <summary>
    /// The columns of the driving surface at a ring: how many, and which one, counted in from either edge, lies where
    /// the road texture's edge part ends (0: none).
    /// </summary>
    private readonly record struct ColumnLayout(int Count, int Pin);

    /// <summary>
    /// Width in meters of the road texture's edge part on each side of a road this wide: as on the game's road (see
    /// <see cref="RoadMeshSettings.RoadTextureEdge"/>), and never more than a quarter of the road, so on a narrow road
    /// the two edges shrink with it and half of it stays for the texture's middle.
    /// </summary>
    private static double TextureEdge(double width, RoadMeshSettings s)
    {
        var shown = 1 - 2 * s.RoadTextureInset;
        return shown <= 0 || s.RoadTextureEdge <= 0 ? 0 : Math.Min(s.RoadTextureEdge * s.RoadTextureWidth / shown, width / 4);
    }

    /// <summary>
    /// The Road* textures' v across the road, for a place <paramref name="fraction"/> of the way from the right edge to
    /// the left one (below 0 and above 1: on past the edge, under a curb's lip). The edge part on each side has its own
    /// width in meters (<see cref="TextureEdge"/>) at every road width; the texture's middle lies over the rest. At the
    /// game's road width this is the texture laid straight across.
    /// </summary>
    private static double RoadTextureAcross(double fraction, double width, RoadMeshSettings s)
    {
        var (inset, share, edge) = (s.RoadTextureInset, s.RoadTextureEdge, TextureEdge(width, s));
        if (edge <= 0 || width <= 0 || inset + share >= 0.5)
            return inset + fraction * (1 - 2 * inset);
        var left = fraction > 0.5;
        var d = (left ? 1 - fraction : fraction) * width;
        var v = d <= edge ? inset + d / edge * share : inset + share + (d - edge) / (width / 2 - edge) * (0.5 - inset - share);
        return left ? 1 - v : v;
    }

    /// <summary>
    /// Where the driving surface's right edge is in ring-local (right, up) coordinates, for the ring's width, flat share
    /// and sausageness bent by <paramref name="curve"/> (radians); see TrackSampler's edge anchoring.
    /// </summary>
    internal static (double X, double Y) SurfaceEdge(Ring ring, double curve)
    {
        var bent = ring.Clone();
        bent.Curve = curve;
        return SurfaceArc.For(bent, 0, 0, 0, 1, new RoadMeshSettings()).Point(ring.Width / 2);
    }

    /// <summary>
    /// Frame the curb on the side of surface coordinate s (the road's edge) is built in, in ring-local (right, up)
    /// coordinates: the road's edge, the direction of growing s (outward = times the side) and the curb's up. On the bent
    /// surface's edge, turned towards upright in the ring's frame by <see cref="Ring.EdgeAnchor"/> (fully: upright, and
    /// as the edge itself stays put then, so does the curb). The edge is where the road's bumps put it
    /// (<see cref="Bumped"/>): the curb, the road's side and whatever stands on them go with the driving surface.
    /// </summary>
    private static ((double X, double Y) E, (double X, double Y) T, (double X, double Y) N) CurbFrame(Ring ring, SurfaceArc arc, double s)
    {
        var (e, t, n) = (Bumped(ring, arc, s), arc.Tangent(s), arc.Normal(s));
        var k = Math.Clamp(ring.EdgeAnchor, 0, 1);
        if (k <= 0) return (e, t, n);
        var side = s < 0 ? -1 : 1;
        // The surface's bend angle at its end (see SurfaceArc.Tangent), turned back towards upright.
        var angle = Math.Atan2(t.Y * side, t.X) * (1 - k);
        return (e, (Math.Cos(angle), side * Math.Sin(angle)), (-side * Math.Sin(angle), Math.Cos(angle)));
    }

    /// <summary>
    /// The point of <paramref name="arc"/> (the driving surface, or a line that runs with it: the underside) at surface
    /// coordinate s, moved by the road's bumps there (<see cref="Ring.BumpAt"/>): along the driving surface's own normal,
    /// so the road's body keeps its shape and thickness.
    /// </summary>
    private static (double X, double Y) Bumped(Ring ring, SurfaceArc arc, double s)
    {
        var (p, bump) = (arc.Point(s), ring.BumpAt(s));
        if (bump == 0) return p;
        var n = arc.Normal(s);
        return (p.X + n.X * bump, p.Y + n.Y * bump);
    }

    /// <summary>
    /// A point on a curb in ring-local coordinates, with its up and outward directions: on side ±1, <paramref name="outward"/>
    /// meters out from the road's edge (its full width) and <paramref name="lift"/> up (signs, gate posts).
    /// </summary>
    internal static (double X, double Y, double NX, double NY, double TX, double TY) CurbPoint(Ring ring, int side, double outward, double lift)
    {
        var arc = SurfaceArc.For(ring, 0, 0, 0, 1, new RoadMeshSettings());
        var (e, t, n) = CurbFrame(ring, arc, side * ring.Width / 2);
        return (e.X + t.X * side * outward + n.X * lift, e.Y + t.Y * side * outward + n.Y * lift, n.X, n.Y, t.X, t.Y);
    }

    /// <summary>
    /// The curb's bottom corners on one side: the inner one on the slab's underside (so the slab stays closed), the outer
    /// one below the curb's outer face, in the curb's frame (turned curbs: never inside the inner one).
    /// </summary>
    private static ((double X, double Y) Inner, (double X, double Y) Outer) CurbBottom(Ring ring, SurfaceArc arc, double s, int side,
        double thickness, double h)
    {
        var (e, n0) = (Bumped(ring, arc, s), arc.Normal(s));
        var inner = (X: e.X - n0.X * h, Y: e.Y - n0.Y * h);
        var (c, t, n) = CurbFrame(ring, arc, s);
        // The inner corner in the curb's frame (outward, from the edge); the outer corner at least as far out, always the
        // slab's thickness below the edge, so the curb's outer face does not move with the shape (the bottom face slopes).
        var u = ((inner.X - c.X) * t.X + (inner.Y - c.Y) * t.Y) * side;
        var ou = Math.Max(thickness, u);
        return (inner, (c.X + t.X * side * ou - n.X * h, c.Y + t.Y * side * ou - n.Y * h));
    }

    /// <summary>
    /// Where land beside the road meets it on side ±1, in world space: the top of the curb's outer face where the segment has
    /// borders (as built in Profile), the driving surface's edge where it has none. The top is the world's: past upright walls
    /// (a road rolling up into a tube) the curb is upside down and the face's other end is the one that faces the land.
    /// </summary>
    public static Vec3d EdgeContact(Ring ring, TrackSegment segment, int side)
    {
        var s = new RoadMeshSettings();
        var arc = SurfaceArc.For(ring, 0, 0, 0, 1, s);
        var edge = side * ring.Width * 0.5;
        var (e, t, n) = CurbFrame(ring, arc, edge);
        var (bh, bt) = Outer(ring, segment, s);
        (double X, double Y) contact = (e.X + t.X * side * bt + n.X * bh, e.Y + t.Y * side * bt + n.Y * bh);
        // The curb's up in the world: a banked road's high side passes upright before its bend alone would.
        var worldUp = ring.Right.Y * n.X + ring.Up.Y * n.Y;
        if (segment.Borders && worldUp < 0)
        {
            // Along the outer face, so the line has no step where the curb passes upright.
            var (_, other) = CurbBottom(ring, arc, edge, side, bt, s.Thickness);
            var k = Math.Clamp(-worldUp / CurbTurnOver, 0, 1);
            contact = (contact.X + (other.X - contact.X) * k, contact.Y + (other.Y - contact.Y) * k);
        }
        return ring.Position + ring.Right * contact.X + ring.Up * contact.Y;
    }

    /// <summary>
    /// The foot of a road's edge on side ±1 in world space: under its edge contact, where the road's outline turns from
    /// its outer face to its underside (a curb's bottom outer corner; without curbs the slab's bottom at the edge). Land
    /// meeting the road from under it reaches its edge round this, not through the curb.
    /// </summary>
    public static Vec3d EdgeFoot(Ring ring, TrackSegment segment, int side)
    {
        var s = new RoadMeshSettings();
        var arc = SurfaceArc.For(ring, 0, 0, 0, 1, s);
        var edge = side * ring.Width * 0.5;
        (double X, double Y) foot;
        if (segment.Borders)
        {
            var (_, bt) = Outer(ring, segment, s);
            (_, foot) = CurbBottom(ring, arc, edge, side, bt, s.Thickness);
        }
        else
        {
            var (e, n) = (Bumped(ring, arc, edge), arc.Normal(edge));
            foot = (e.X - n.X * s.Thickness, e.Y - n.Y * s.Thickness);
        }
        return ring.Position + ring.Right * foot.X + ring.Up * foot.Y;
    }

    /// <summary>How far past upright (the curb's up, downwards) the land's contact has moved along the curb's outer face to its other end.</summary>
    private const double CurbTurnOver = 0.25;

    /// <summary>The direction the driving surface runs in at its edge on side ±1, outwards, in world space.</summary>
    public static Vec3d EdgeOutward(Ring ring, int side)
    {
        var arc = SurfaceArc.For(ring, 0, 0, 0, 1, new RoadMeshSettings());
        var s = side * ring.Width * 0.5;
        var (e, inner) = (arc.Point(s), arc.Point(s - side * 0.25));
        return (ring.Right * (e.X - inner.X) + ring.Up * (e.Y - inner.Y)).Normalized();
    }

    /// <summary>Height of the boost decal above the driving surface.</summary>
    private const double DecalLift = 0.02;
    /// <summary>Width of the white lines along the edges of the wooden road (the game's: 14 cm).</summary>
    private const double WoodLineWidth = 0.14;

    // Lightmap atlas: every edge key gets its own non-overlapping band in U.
    private static readonly (string Key, double Weight)[] LightmapBands =
    {
        ("top", 6), ("bottom_b", 1.5), ("bottom_n", 1.5),
        ("rb_out", 0.5), ("rb_top", 0.5), ("rb_in", 0.5),
        ("lb_in", 0.5), ("lb_top", 0.5), ("lb_out", 0.5),
        ("rs", 0.5), ("ls", 0.5), ("rb_bot", 0.25), ("lb_bot", 0.25), ("decal", 0.25), ("mark_r", 0.1), ("mark_l", 0.1),
        ("cap", 0.5), ("hole", 0.5),
    };
    /// <summary>
    /// Edges that share another's band: the curbs' inner faces under a road without underside (rb_shut, lb_shut) use the
    /// slab's sides' (rs, ls), which only a road with underside and without borders has, so the two never meet on a ring.
    /// (Bands of their own moved every road's lightmap, and Nadeo's importer crashed on some maps that exported before.)
    /// </summary>
    private static readonly (string Key, string Band)[] SharedBands = { ("rb_shut", "rs"), ("lb_shut", "ls") };

    public static List<MeshChunk> Build(Track track, IReadOnlyList<Ring> rings, Vec3d origin, string namePrefix, RoadMeshSettings? settings = null)
    {
        settings ??= new RoadMeshSettings();
        var chunks = new List<MeshChunk>();
        if (rings.Count < 2)
            return chunks;

        var segmentRanges = SegmentRanges(rings);
        var segmentStarts = TrackSampler.SegmentStarts(track);
        var roadBumps = new RoadBumps(track, segmentStarts);
        var bumps = roadBumps.Any ? roadBumps : null;
        var ringColumns = RingColumns(track, rings, settings, bumps);
        var bands = BuildBands();
        // Small integer ids for edge keys make the per-chunk vertex cache cheap to hash.
        var keyIds = bands.Keys.Select((key, i) => (key, i)).ToDictionary(x => x.key, x => x.i);

        var cutter = new HoleCutter(TrackObjects.Holes(track, rings, segmentStarts));
        var gaps = TrackObjects.GapRanges(track, segmentStarts);
        var intervals = rings.Count - 1;
        // (For the land: a segment without underside or borders is nothing, as a gap; with borders only its curbs.)
        bool Open(int k) => settings.LandSolids && !track.Segments[rings[k].Segment].Underside;
        var inGap = Enumerable.Range(0, intervals).Select(k =>
        {
            var mid = (rings[k].Distance + rings[k + 1].Distance) / 2;
            return gaps.Any(g => mid > g.Start && mid < g.End) || (Open(k) && !track.Segments[rings[k].Segment].Borders);
        }).ToArray();
        bool CurbsOnly(int k) => k >= 0 && k < intervals && !inGap[k] && Open(k);
        // The road ends (and gets a cap) before a gap and at an open track's own start and end.
        bool GapBefore(int k) => k > 0 ? inGap[k - 1] : !track.Closed || inGap[intervals - 1];
        bool GapAfter(int k) => k + 1 < intervals ? inGap[k + 1] : !track.Closed || inGap[0];
        // Where the borders' shape changes from one segment to the next, both curbs end with a face of their own (the two
        // outlines differ, and each strip's corners are its own).
        bool OtherCurb(int k, int other) => other >= 0 && !inGap[other]
            && track.Segments[rings[k].Segment] is { Borders: true } here && track.Segments[rings[other].Segment] is { Borders: true } there
            && BuiltStyle(here, settings) != BuiltStyle(there, settings);

        foreach (var (start, end) in SplitRanges(track, rings, settings))
        {
            var chunk = CreateChunk(track, rings, start, end, origin, $"{namePrefix}_{chunks.Count:D3}", settings);
            var itemOrigin = origin + chunk.ItemOffset;
            var vertexCache = new Dictionary<long, int>();
            var chunkStart = rings[start].Distance;
            var chunkLength = Math.Max(1e-6, rings[end].Distance - chunkStart);
            // Ends of the road at gaps and open track ends: (ring, segment, facing forward, only the curbs' end faces: where borders start or
            // end, grown down to a sliver).
            var caps = new List<(int Ring, TrackSegment Segment, bool Forward, bool CurbsOnly, bool SlabOnly)>();

            for (var k = start; k < end; k++)
            {
                if (inGap[k])
                    continue;
                var segment = track.Segments[rings[k].Segment];
                var curbsOnly = CurbsOnly(k);
                var (before, after) = (k > 0 ? k - 1 : track.Closed ? intervals - 1 : -1, k + 1 < intervals ? k + 1 : track.Closed ? 0 : -1);
                if (GapBefore(k)) caps.Add((k, segment, false, curbsOnly, false));
                else if (segment.Borders && rings[k].BorderScale <= 0) caps.Add((k, segment, false, true, false));
                else
                {
                    var (slab, curbs) = (!curbsOnly && CurbsOnly(before), OtherCurb(k, before));
                    if (slab || curbs) caps.Add((k, segment, false, curbs && !slab, slab && !curbs));
                }
                if (GapAfter(k)) caps.Add((k + 1, segment, true, curbsOnly, false));
                else if (segment.Borders && rings[k + 1].BorderScale <= 0) caps.Add((k + 1, segment, true, true, false));
                else
                {
                    var (slab, curbs) = (!curbsOnly && CurbsOnly(after), OtherCurb(k, after));
                    if (slab || curbs) caps.Add((k + 1, segment, true, curbs && !slab, slab && !curbs));
                }
                if (segment.Borders && StyleOf(segment, settings) == RoadCurb)
                {
                    // (A piece that reaches past this interval needs the same curb there.)
                    bool Runs(int other) => other >= 0 && !inGap[other] && rings[other].Segment == rings[k].Segment;
                    AddCurbPieces(chunk, rings[k], rings[k + 1], segment, RoadCurbPieces, Runs(before), Runs(after), itemOrigin,
                        (bands["rb_p@" + RoadCurb.Tag], bands["lb_p@" + RoadCurb.Tag]), chunkStart, chunkLength, settings);
                }
                var range = segmentRanges[rings[k].Segment];
                // Both rings of the interval use the interval's segment, so per-segment shape changes (borders) never
                // tear a strip mid-interval; with the same segment both profiles list the same edges in the same order.
                var edges = Profile(rings[k], segment, range, ringColumns[k], settings).ToArray();
                var edgesNext = Profile(rings[k + 1], segment, range, ringColumns[k + 1], settings).ToArray();
                for (var e = 0; e < edges.Length; e++)
                {
                    var edge = edges[e];
                    var edgeNext = edgesNext[e];
                    var material = chunk.MaterialIndex(edge.Material);
                    var band = bands[edge.Key];
                    var keyId = keyIds[edge.Key];
                    var role = edge.Key == "top" ? HoleCutter.Role.Top
                        : edge.Key.StartsWith("bottom") ? HoleCutter.Role.Bottom : HoleCutter.Role.CutOnly;
                    var cut = edge.Arc is not null && edgeNext.Arc is not null && cutter.Any;
                    var ringIndex = k;
                    // Corners are (ring offset 0 or 1, column).
                    var bumpSegment = rings[ringIndex].Segment;
                    int V((int R, int C) v) => v.R == 0
                        ? Vertex(chunk, vertexCache, rings[ringIndex], edge, keyId, ringIndex, v.C, itemOrigin, band, chunkStart, chunkLength, settings, bumps, bumpSegment)
                        : Vertex(chunk, vertexCache, rings[ringIndex + 1], edgeNext, keyId, ringIndex + 1, v.C, itemOrigin, band, chunkStart, chunkLength, settings, bumps, bumpSegment);
                    // Holes are cut in (distance, across) coordinates of the surface.
                    (double, double) P((int R, int C) v) => v.R == 0
                        ? (rings[ringIndex].Distance, edge.Arc!.Value.At((double)v.C / edge.Columns))
                        : (rings[ringIndex + 1].Distance, edgeNext.Arc!.Value.At((double)v.C / edgeNext.Columns));
                    void Tri((int, int) x, (int, int) y, (int, int) z)
                    {
                        var t = new Triangle(V(x), V(y), V(z), material, rings[ringIndex].Segment);
                        if (cut) cutter.Add(chunk, t, P(x), P(y), P(z), role);
                        else chunk.Triangles.Add(t);
                    }

                    var (m, n) = (edge.Columns, edgeNext.Columns);
                    var (pin, pinNext) = (edge.Arc?.PinnedColumn ?? 0, edgeNext.Arc?.PinnedColumn ?? 0);
                    if (m == n && pin == pinNext)
                        for (var c = 0; c < m; c++)
                        {
                            Tri((0, c), (1, c), (1, c + 1));
                            Tri((0, c), (1, c + 1), (0, c + 1));
                        }
                    else
                    {
                        // Where the columns change (first interval of a segment with another count or another pinned
                        // column): zip the two rows together, so both rings keep their exact vertices and nothing
                        // cracks. Part by part between the columns that mean the same on both rows (the edges, the
                        // texture's edge lines, the center line), so those lines run along the mesh's edges and no
                        // triangle reaches across one: the texture's edge would step sideways there.
                        var (stops, stopsNext) = ColumnStops(m, pin, n, pinNext);
                        for (var part = 0; part + 1 < stops.Length; part++)
                        {
                            var (a0, a1, b0, b1) = (stops[part], stops[part + 1], stopsNext[part], stopsNext[part + 1]);
                            int i = a0, j = b0;
                            while (i < a1 || j < b1)
                            {
                                if (i < a1 && (j == b1 || (double)(i + 1 - a0) / (a1 - a0) < (double)(j + 1 - b0) / (b1 - b0)))
                                    Tri((0, i), (1, j), (0, ++i));
                                else
                                    Tri((0, i), (1, j), (1, ++j));
                            }
                        }
                    }
                }
            }

            for (var i = 0; i < caps.Count; i++)
            {
                var band = bands["cap"];
                var slice = (band.U1 - band.U0) / caps.Count;
                AddCap(chunk, rings[caps[i].Ring], caps[i].Segment, caps[i].Forward, ringColumns[caps[i].Ring], itemOrigin,
                    (band.U0 + slice * i, band.U0 + slice * (i + 1)), settings, caps[i].CurbsOnly, caps[i].SlabOnly);
            }
            chunks.Add(chunk);
        }

        cutter.BuildWalls(Surfaces.Underside, bands["hole"], settings.TextureScale);
        // Chunks that lie completely inside a gap have nothing to export.
        chunks.RemoveAll(c => c.Triangles.Count == 0);
        return chunks;
    }

    /// <summary>
    /// The columns of two rows (of <paramref name="m"/> and <paramref name="n"/> columns) that mean the same on both, in
    /// order across and one to one: the two edges, the center line where both have a column there (even counts), and
    /// the columns on the texture's two edge lines where both rows have them (their pinned column, 0 without one).
    /// </summary>
    private static (int[] Row, int[] Next) ColumnStops(int m, int pin, int n, int pinNext) =>
        m % 2 != 0 || n % 2 != 0 ? (new[] { 0, m }, new[] { 0, n })
        : pin > 0 && pinNext > 0 ? (new[] { 0, pin, m / 2, m - pin, m }, new[] { 0, pinNext, n / 2, n - pinNext, n })
        : (new[] { 0, m / 2, m }, new[] { 0, n / 2, n });

    /// <summary>
    /// The curb's pieces (lamps, brackets) whose place along the track is between two rings, on both curbs: each corner
    /// where its point of the curb's cross-section is between the two rings (on a line: the pieces are small). Left out
    /// where the curb is under half its size, or where a piece would reach past the curb's own run.
    /// </summary>
    private static void AddCurbPieces(MeshChunk chunk, Ring a, Ring b, TrackSegment segment, CurbPiece[] pieces, bool runsBefore, bool runsAfter,
        Vec3d itemOrigin, ((double U0, double U1) Right, (double U0, double U1) Left) bands, double chunkStart, double chunkLength, RoadMeshSettings s)
    {
        var length = b.Distance - a.Distance;
        if (length < 1e-6) return;
        var (shapeA, shapeB) = (Shape(a, segment, s), Shape(b, segment, s));
        var (arcA, arcB) = (SurfaceArc.For(a, 0, 0, 0, 1, s), SurfaceArc.For(b, 0, 0, 0, 1, s));
        foreach (var piece in pieces)
        {
            for (var d = piece.First + Math.Ceiling((a.Distance - piece.First) / piece.Every - 1e-9) * piece.Every; d < b.Distance - 1e-9; d += piece.Every)
            {
                var at = (d - a.Distance) / length;
                var form = shapeA.Form + (shapeB.Form - shapeA.Form) * at;
                if (form < MinPieceScale) continue;
                if ((d + piece.Min.Along * form < a.Distance && !runsBefore) || (d + piece.Max.Along * form > b.Distance && !runsAfter)) continue;
                for (var side = -1; side <= 1; side += 2)
                {
                    var (frameA, frameB) = (CurbFrame(a, arcA, side * a.Width * 0.5), CurbFrame(b, arcB, side * b.Width * 0.5));
                    // A direction of the curb's frame in the world: out from the road, up, at a ring.
                    Vec3d Dir(Ring ring, (double X, double Y) v) => ring.Right * v.X + ring.Up * v.Y;
                    Vec3d On(Ring ring, CurbShape shape, ((double X, double Y) E, (double X, double Y) T, (double X, double Y) N) f, double o, double up)
                    {
                        var (u, v) = shape.At(o, up, piece.OnLip);
                        return ring.Position + Dir(ring, f.E) + Dir(ring, f.T) * (side * u) + Dir(ring, f.N) * v;
                    }
                    var outward = Vec3d.Lerp(Dir(a, frameA.T), Dir(b, frameB.T), at) * side;
                    var up = Vec3d.Lerp(Dir(a, frameA.N), Dir(b, frameB.N), at);
                    var along = Vec3d.Lerp(a.Tangent, b.Tangent, at);
                    var band = side > 0 ? bands.Right : bands.Left;
                    foreach (var (material, corners) in piece.Parts)
                    {
                        var m = chunk.MaterialIndex(material);
                        for (var i = 0; i + 2 < corners.Length; i += 3)
                        {
                            // The piece's own normal: flat faces, as the game's.
                            var (p0, p1, p2) = (corners[i], corners[i + 1], corners[i + 2]);
                            var (e1, e2) = ((p1.Out - p0.Out, p1.Up - p0.Up, p1.Along - p0.Along), (p2.Out - p0.Out, p2.Up - p0.Up, p2.Along - p0.Along));
                            // (The game's blocks: x across, to the left of its "out"; outside by the right-hand rule.)
                            var (nx, ny, nz) = (e1.Item2 * e2.Item3 - e1.Item3 * e2.Item2, e1.Item3 * (-e2.Item1) - (-e1.Item1) * e2.Item3,
                                (-e1.Item1) * e2.Item2 - e1.Item2 * (-e2.Item1));
                            var normal = chunk.Frame.ToLocal((outward * -nx + up * ny + along * nz).Normalized());
                            var first = chunk.Positions.Count;
                            for (var j = 0; j < 3; j++)
                            {
                                var c = corners[i + j];
                                var t = at + c.Along * form / length;
                                var world = Vec3d.Lerp(On(a, shapeA, frameA, c.Out, c.Up), On(b, shapeB, frameB, c.Out, c.Up), t);
                                var local = chunk.Frame.ToLocal(world - itemOrigin);
                                // The lightmap: the piece's box seen askew (so no face of it is seen edge-on), in its own room.
                                var (bx, by, bz) = ((c.Out - piece.Min.Out) / Math.Max(1e-6, piece.Max.Out - piece.Min.Out),
                                    (c.Up - piece.Min.Up) / Math.Max(1e-6, piece.Max.Up - piece.Min.Up),
                                    (c.Along - piece.Min.Along) / Math.Max(1e-6, piece.Max.Along - piece.Min.Along));
                                var pad = (band.U1 - band.U0) * 0.05;
                                var u1 = band.U0 + pad + (band.U1 - band.U0 - 2 * pad) * (by + 0.35 * bx) / 1.35;
                                var room = Math.Max(0.3, piece.Max.Along - piece.Min.Along);
                                var v1 = 0.01 + 0.98 * Math.Clamp((d + ((bz + 0.35 * bx) / 1.35 - 0.5) * room - chunkStart) / chunkLength, 0, 1);
                                chunk.Positions.Add(new Vector3((float)local.X, (float)local.Y, (float)local.Z));
                                chunk.Normals.Add(new Vector3((float)normal.X, (float)normal.Y, (float)normal.Z));
                                chunk.Uv0.Add(new Vector2((float)c.U, (float)c.V));
                                chunk.Uv1.Add(new Vector2((float)u1, (float)v1));
                                chunk.Surface.Add(MeshChunk.NoSurface);
                            }
                            // The road's own triangles are wound the other way round than the game's blocks' (see Build); the
                            // right curb is the left one mirrored.
                            chunk.Triangles.Add(side < 0 ? new Triangle(first, first + 2, first + 1, m, a.Segment) : new Triangle(first, first + 1, first + 2, m, a.Segment));
                        }
                    }
                    foreach (var light in piece.Lights)
                    {
                        var world = Vec3d.Lerp(On(a, shapeA, frameA, light.At.Out, light.At.Up), On(b, shapeB, frameB, light.At.Out, light.At.Up),
                            at + light.At.Along * form / length);
                        var (local, towards) = (chunk.Frame.ToLocal(world - itemOrigin), chunk.Frame.ToLocal((outward * light.Towards.Out + up * light.Towards.Up).Normalized()));
                        var above = chunk.Frame.ToLocal(up.Normalized());
                        chunk.Lights.Add(new MeshLight(new Vector3((float)local.X, (float)local.Y, (float)local.Z),
                            new Vector3((float)towards.X, (float)towards.Y, (float)towards.Z), new Vector3((float)above.X, (float)above.Y, (float)above.Z), light.Kind));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Columns across the driving surface at every ring. Each segment gets as many as its own cross-sections need (flat
    /// roads few, bent shapes more: at least one per <see cref="RoadMeshSettings.MaxColumnAngleDegrees"/> of bend), so a
    /// single pipe does not make the whole track heavy. A ring has one count, that of the segment arriving at it; the
    /// first interval of a segment with a different count or pinned column is zipped (see Build), so the mesh stays
    /// closed and the texture's edge lines stay on the mesh's edges.
    /// <para>
    /// One column on each side is pinned to where the road texture's edge part ends (see <see cref="TextureEdge"/>), on
    /// every surface with four columns or more, so the vertices at a ring do not depend on the segment's material (a
    /// surface without such a texture keeps its two columns on a narrow road). Which column: the one that
    /// by need lies nearest to that place over the segment as a whole, so the line it follows does not jump from one
    /// column to the next as the road's width changes along a segment.
    /// </para>
    /// </summary>
    private static ColumnLayout[] RingColumns(Track track, IReadOnlyList<Ring> rings, RoadMeshSettings settings, RoadBumps? bumps = null)
    {
        var pinned = settings.RoadTextureEdge > 0;
        int Needed(Ring r, int segment)
        {
            // With a flat middle the same bend happens over a shorter part of the width, so it needs more columns.
            var (flat, arc, straight) = SurfaceArc.For(r, 0, 0, 0, 1, settings).Weights();
            // Even, so there is always a column on the road's center line (the crown of a sausage).
            // (Where the texture has an edge part at least four: an edge strip and a half of the middle on each side.)
            var road = Surfaces.Road(track.Segments[segment].Surface, track.Segments[segment].Effect);
            var edged = pinned && road.Link.StartsWith("Road") && !road.Name.StartsWith("RoadWood", StringComparison.Ordinal);
            var columns = Math.Max(edged ? 4 : 2, Math.Max((int)Math.Ceiling(r.Width / settings.ColumnWidth - 1e-9), 2 * (int)Math.Ceiling(flat + arc + straight - 1e-9)));
            // Bumps across (noise, ridges, bump objects): a column every `detail` meters.
            if (bumps?.Detail(segment, alongOnly: false) is { } detail)
                columns = Math.Max(columns, (int)Math.Ceiling(r.Width / detail - 1e-9));
            return columns + columns % 2;
        }

        // The share of a side's columns that by need lie outside the texture's edge line at this ring.
        double EdgeShare(Ring r) =>
            SurfaceArc.For(r, 0, 0, 0, 1, settings).ColumnShareBeyond(r.Width / 2 - TextureEdge(r.Width, settings));

        var perSegment = new int[track.SegmentCount];
        var (edgeShare, edgeRings) = (new double[track.SegmentCount], new int[track.SegmentCount]);
        for (var k = 0; k + 1 < rings.Count; k++)
        {
            var s = rings[k].Segment;
            perSegment[s] = Math.Max(perSegment[s], Math.Max(Needed(rings[k], s), Needed(rings[k + 1], s)));
            edgeShare[s] += EdgeShare(rings[k]) + EdgeShare(rings[k + 1]);
            edgeRings[s] += 2;
        }
        ColumnLayout Layout(int s)
        {
            var side = perSegment[s] / 2;
            if (!pinned || side < 2 || edgeRings[s] == 0)
                return new ColumnLayout(perSegment[s], 0);
            return new ColumnLayout(perSegment[s], Math.Clamp((int)Math.Round(edgeShare[s] / edgeRings[s] * side), 1, side - 1));
        }
        var result = new ColumnLayout[rings.Count];
        for (var k = 1; k < rings.Count; k++)
            result[k] = Layout(rings[k - 1].Segment);
        // A closed track's first ring is its last one.
        result[0] = track.Closed ? result[^1] : Layout(rings[0].Segment);
        return result;
    }

    /// <summary>
    /// Closes the road slab where it ends at a gap: the strip between driving surface and underside, plus the curbs'
    /// cross-sections, all in the plane of the ring and facing out of the road. With <paramref name="curbsOnly"/> just the
    /// curbs' cross-sections (where borders start or end on running road).
    /// </summary>
    private static void AddCap(MeshChunk chunk, Ring ring, TrackSegment segment, bool forward, ColumnLayout columns, Vec3d itemOrigin,
        (double U0, double U1) band, RoadMeshSettings s, bool curbsOnly = false, bool slabOnly = false)
    {
        // As in Profile: the curbs stand on the road's edges, outside the width.
        var half = ring.Width * 0.5;
        var h = s.Thickness;
        var top = SurfaceArc.For(ring, half, -half, 0, 1, s, columns);
        var bottom = SurfaceArc.For(ring, -half, half, -h, -1, s);
        var topColumns = columns.Count;
        var points = new List<(double X, double Y)>();
        var triangles = new List<(int, int, int)>();
        for (var c = 0; c <= topColumns && !curbsOnly; c++)
        {
            var across = top.At((double)c / topColumns);
            points.Add(Bumped(ring, top, across));
            points.Add(Bumped(ring, bottom, across));
            if (c > 0)
            {
                var i = points.Count - 4;
                triangles.Add((i, i + 1, i + 3));
                triangles.Add((i, i + 3, i + 2));
            }
        }
        if (segment.Borders && !slabOnly)
        {
            // Cross-sections of the curbs (as built in Profile): the outline from the road's edge to the top of the outer
            // face, closed by the two bottom corners. The plain box's is a convex pentagon; the others are cut into ears.
            var arc = SurfaceArc.For(ring, 0, 0, 0, 1, s);
            var shape = Shape(ring, segment, s);
            var plain = StyleOf(segment, s) is null;
            foreach (var sign in new[] { 1, -1 })
            {
                var (e, t, n) = CurbFrame(ring, arc, sign * half);
                (double X, double Y) At(double along, double up) => (e.X + t.X * along * sign + n.X * up, e.Y + t.Y * along * sign + n.Y * up);
                var (innerBottom, outerBottom) = CurbBottom(ring, arc, sign * half, sign, shape.Width, h);
                var first = points.Count;
                points.AddRange(shape.Corners.Select(c => At(c.U, c.V)));
                points.Add(outerBottom);
                points.Add(innerBottom);
                if (plain)
                    for (var i = 1; i < 4; i++)
                        triangles.Add((first, first + i, first + i + 1));
                else
                    foreach (var (a, b, c) in EarClip(points.GetRange(first, points.Count - first)))
                        triangles.Add((first + a, first + b, first + c));
            }
        }

        var normal = chunk.Frame.ToLocal(forward ? ring.Tangent : -ring.Tangent);
        var normalF = new Vector3((float)normal.X, (float)normal.Y, (float)normal.Z);
        var (minX, maxX) = (points.Min(p => p.X), points.Max(p => p.X));
        var (minY, maxY) = (points.Min(p => p.Y), points.Max(p => p.Y));
        var m = chunk.MaterialIndex(Surfaces.UndersideOf(segment.UndersideMaterial));
        var baseIndex = chunk.Positions.Count;
        foreach (var (x, y) in points)
        {
            var local = chunk.Frame.ToLocal(ring.Position + ring.Right * x + ring.Up * y - itemOrigin);
            chunk.Positions.Add(new Vector3((float)local.X, (float)local.Y, (float)local.Z));
            chunk.Normals.Add(normalF);
            chunk.Uv0.Add(new Vector2((float)(x / s.TextureScale), (float)(y / s.TextureScale)));
            var fu = (x - minX) / Math.Max(1e-6, maxX - minX);
            var fv = (y - minY) / Math.Max(1e-6, maxY - minY);
            chunk.Uv1.Add(new Vector2((float)(band.U0 + (band.U1 - band.U0) * (0.05 + 0.9 * fu)), (float)(0.01 + 0.98 * fv)));
            chunk.Surface.Add(MeshChunk.NoSurface);
        }
        foreach (var (a, b, c) in triangles)
            MeshChunk.AddFacing(chunk, new Triangle(baseIndex + a, baseIndex + b, baseIndex + c, m, ring.Segment), normalF);
    }

    /// <summary>
    /// Splits ring indices into chunk ranges. Adjacent ranges share their boundary ring. Segments with a directional
    /// effect always start a new chunk and are cut into short pieces so every piece can be aimed along the road.
    /// </summary>
    private static IEnumerable<(int Start, int End)> SplitRanges(Track track, IReadOnlyList<Ring> rings, RoadMeshSettings settings)
    {
        bool Directional(int ring) => track.Segments[rings[ring].Segment].IsDirectional;

        var start = 0;
        for (var i = 1; i < rings.Count; i++)
        {
            var isLast = i == rings.Count - 1;
            var maxLength = Directional(start) ? settings.EffectChunkLength : settings.MaxChunkLength;
            // Directional pieces are aimed per segment; a color change needs a new item (the color is per placed item).
            var segmentChange = rings[i].Segment != rings[start].Segment && (Directional(start) || Directional(i)
                || track.Segments[rings[i].Segment].Color != track.Segments[rings[start].Segment].Color);
            if (isLast || segmentChange || rings[i].Distance - rings[start].Distance >= maxLength)
            {
                yield return (start, i);
                start = i;
            }
        }
    }

    private static MeshChunk CreateChunk(Track track, IReadOnlyList<Ring> rings, int start, int end, Vec3d origin, string name, RoadMeshSettings settings)
    {
        var segment = track.Segments[rings[start].Segment];
        // (A piece with wooden road has the white line decals, which need vertex colours to show.)
        double? shade = Enumerable.Range(start, end - start + 1).Any(i => track.Segments[rings[Math.Min(i, rings.Count - 1)].Segment].Surface == Model.Surface.RoadWood) ? 1 : null;
        if (!segment.IsDirectional || !Surfaces.SupportsEffects(segment.Surface))
            return new MeshChunk { Name = name, Color = segment.Color, VertexShade = shade };

        // Aim the piece with the road frame in its middle, turned by the effect yaw/pitch of the segment.
        var mid = rings[(start + end) / 2];
        var yaw = -segment.EffectYaw * Math.PI / 180;       // positive yaw = towards the right of the road
        var pitch = segment.EffectPitch * Math.PI / 180;    // positive pitch = up, away from the road surface
        var flat = Vec3d.Rotate(mid.Tangent, mid.Up, yaw).Normalized();
        var right = Vec3d.Rotate(mid.Right, mid.Up, yaw);
        var dir = Vec3d.Rotate(flat, right, pitch).Normalized();

        return new MeshChunk
        {
            Name = name,
            VertexShade = shade,
            ItemOffset = settings.WorldSpace ? Vec3d.Zero : rings[start].Position - origin,
            Frame = settings.WorldSpace ? ItemFrame.Identity : ItemFrame.Facing(dir, settings.Rotation),
            Effect = segment.Effect,
            Color = segment.Color,
            EffectCenter = mid.Position - origin,
            EffectDirection = dir,
            EffectRoadDirection = flat,
        };
    }

    /// <summary>Start and end distance and the average road width of every segment.</summary>
    private static Dictionary<int, (double Start, double End, double Width)> SegmentRanges(IReadOnlyList<Ring> rings)
    {
        var ranges = new Dictionary<int, (double Start, double End, double WidthArea)>();
        for (var k = 0; k + 1 < rings.Count; k++)
        {
            var s = rings[k].Segment;
            var area = (rings[k].Width + rings[k + 1].Width) * 0.5 * (rings[k + 1].Distance - rings[k].Distance);
            ranges[s] = ranges.TryGetValue(s, out var r)
                ? (Math.Min(r.Start, rings[k].Distance), Math.Max(r.End, rings[k + 1].Distance), r.WidthArea + area)
                : (rings[k].Distance, rings[k + 1].Distance, area);
        }
        return ranges.ToDictionary(kv => kv.Key, kv =>
            (kv.Value.Start, kv.Value.End, kv.Value.WidthArea / Math.Max(1e-6, kv.Value.End - kv.Value.Start)));
    }

    /// <summary>Bounding box of the driving surface at a ring, in ring-local (right, up) coordinates.</summary>
    public static (double MinX, double MaxX, double MinY, double MaxY) SurfaceExtents(Ring ring)
    {
        var arc = SurfaceArc.For(ring, 0, 0, 0, 1, new RoadMeshSettings());
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        for (var i = 0; i <= 64; i++)
        {
            var (x, y) = arc.Point(-ring.Width / 2 + ring.Width * i / 64);
            (minX, maxX, minY, maxY) = (Math.Min(minX, x), Math.Max(maxX, x), Math.Min(minY, y), Math.Max(maxY, y));
        }
        return (minX, maxX, minY, maxY);
    }

    /// <summary>
    /// A point on the driving surface at surface coordinate s (meters across from the center, positive = right), in
    /// ring-local (right, up) coordinates, with the surface normal and tangent (direction of increasing s) there,
    /// and the curvature (1/m, positive = concave) of the bend at that point. The point is on the surface as its bumps
    /// leave it (<see cref="Ring.BumpAt"/>); normal, tangent and curvature are the plain shape's.
    /// </summary>
    public static (double X, double Y, double NX, double NY, double TX, double TY, double Curvature) SurfaceSample(Ring ring, double s)
    {
        var arc = SurfaceArc.For(ring, 0, 0, 0, 1, new RoadMeshSettings());
        var (x, y) = Bumped(ring, arc, s);
        var (nx, ny) = arc.Normal(s);
        var (tx, ty) = arc.Tangent(s);
        return (x, y, nx, ny, tx, ty, arc.K);
    }

    /// <summary>
    /// Height and thickness (outside the road width) of the
    /// curbs at a ring: where borders start or end they grow out of the road's edge (see Ring.BorderScale), from a sliver
    /// (not zero: no degenerate triangles) to full size.
    /// </summary>
    private static CurbShape Shape(Ring ring, TrackSegment segment, RoadMeshSettings s)
    {
        var style = StyleOf(segment, s);
        var width = style?.Width ?? s.BorderThickness;
        // Where the cross-section closes (a road folding into a pipe), the two curbs face each other: they shrink with the
        // gap between the road's edges, so they never run into each other or the far wall (and a pipe's edges meet).
        var room = BorderRoom(ring, s, width);
        return Shape(ring, style, width, Math.Max(MinBorderScale, Math.Min(ring.BorderScale, room)));
    }

    /// <summary>A curb's outline at <paramref name="k"/> of its size (see Ring.BorderScale).</summary>
    private static CurbShape Shape(Ring ring, CurbStyle? style, double width, double k)
    {
        if (style is null)
        {
            var top = ring.BorderHeight * k;
            return new CurbShape(width * k, top, new[] { (0.0, 0.0), (0.0, top), (width * k, top) });
        }
        // A style's outline keeps its form: lower than in the game it shrinks as a whole; higher, what stands on the road
        // stays there and the rest goes up with the top (the road curb's inner face grows, its lip stays as it is).
        var height = style.Height > 0 ? ring.BorderHeight * k : 0;
        var form = style.Height > 0 ? Math.Min(k, height / style.Height) : k;
        var corners = new (double U, double V)[style.Corners.Length];
        for (var i = 0; i < corners.Length; i++)
        {
            var (o, up) = style.Corners[i];
            corners[i] = (o * (i == corners.Length - 1 ? k : form), up <= 0 ? 0 : height - (style.Height - up) * form);
        }
        return new CurbShape(width * k, height, corners)
        {
            Bar = style.Bar.Select(b => (b.Out * form, b.Up * form)).ToArray(), Form = form, Natural = style.Height,
        };
    }

    /// <summary>The top of a curb's outer face on a ring: its height over the road's edge and how far out it is; without borders the edge itself.</summary>
    private static (double Height, double Thickness) Outer(Ring ring, TrackSegment segment, RoadMeshSettings s)
    {
        if (!segment.Borders) return (0, 0);
        var shape = Shape(ring, segment, s);
        return (shape.OuterTop, shape.Width);
    }

    /// <summary>
    /// Where things stand on a curb (signs, gate posts): meters out from the road's edge and up, and the curb's whole
    /// width. On its top's middle; the castle kerb's top slopes, so there on its narrow flat part. Zeros without borders.
    /// </summary>
    internal static (double Outward, double Lift, double Width) CurbStand(Ring ring, TrackSegment segment, RoadMeshSettings s)
    {
        if (!segment.Borders) return (0, 0, 0);
        // (By the borders' own growth alone, as before there were styles: a gate on a plain curb stands where it stood.)
        var style = StyleOf(segment, s);
        var shape = Shape(ring, style, style?.Width ?? s.BorderThickness, ring.BorderScale);
        return ReferenceEquals(style, CastleCurb) ? (shape.Corners[2].U / 2, shape.Top, shape.Width) : (shape.Width / 2, shape.OuterTop, shape.Width);
    }

    /// <summary>
    /// Cuts a simple polygon (either winding) into triangles by clipping ears; indices into <paramref name="p"/>. What
    /// cannot be clipped (a degenerate rest) is closed as a fan.
    /// </summary>
    private static List<(int A, int B, int C)> EarClip(IReadOnlyList<(double X, double Y)> p)
    {
        double Cross(int a, int b, int c) => (p[b].X - p[a].X) * (p[c].Y - p[a].Y) - (p[b].Y - p[a].Y) * (p[c].X - p[a].X);
        var area = 0.0;
        for (var i = 0; i < p.Count; i++)
        {
            var j = (i + 1) % p.Count;
            area += p[i].X * p[j].Y - p[j].X * p[i].Y;
        }
        var sign = area >= 0 ? 1 : -1;
        var left = Enumerable.Range(0, p.Count).ToList();
        var result = new List<(int, int, int)>();
        var clipped = true;
        while (left.Count > 3 && clipped)
        {
            clipped = false;
            for (var i = 0; i < left.Count && !clipped; i++)
            {
                var (a, b, c) = (left[(i + left.Count - 1) % left.Count], left[i], left[(i + 1) % left.Count]);
                if (Cross(a, b, c) * sign <= 1e-12) continue;
                if (left.Any(q => q != a && q != b && q != c && Cross(a, b, q) * sign >= 0 && Cross(b, c, q) * sign >= 0 && Cross(c, a, q) * sign >= 0)) continue;
                result.Add((a, b, c));
                left.RemoveAt(i);
                clipped = true;
            }
        }
        for (var i = 1; i + 1 < left.Count; i++)
            result.Add((left[0], left[i], left[i + 1]));
        return result;
    }

    /// <summary>
    /// How much of the curbs fits (0..1): 1 while the road's edges are at least two curb thicknesses (plus a metre) apart
    /// or open away from each other (bends up to 180°), less as a closing cross-section brings them together.
    /// </summary>
    private static double BorderRoom(Ring ring, RoadMeshSettings s, double width)
    {
        if (Math.Abs(ring.Curve) <= Math.PI) return 1;
        var arc = SurfaceArc.For(ring, 0, 0, 0, 1, s);
        var half = ring.Width * 0.5;
        var (a, b) = (arc.Point(half), arc.Point(-half));
        var gap = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        return Math.Clamp(gap / (2 * width + 1), 0, 1);
    }

    private const double MinBorderScale = 0.02;

    /// <summary>Step of the finite differences that tilt the normals of a bumpy surface, meters.</summary>
    private const double BumpStep = 0.2;

    private static IEnumerable<Edge> Profile(Ring ring, TrackSegment segment, (double Start, double End, double Width) range, ColumnLayout columns, RoadMeshSettings s)
    {
        var width = ring.Width * 0.5;
        var h = s.Thickness;
        var road = Surfaces.Road(segment.Surface, segment.Effect);
        // The curbs stand on the road's edges, outside the width.
        var shape = segment.Borders ? Shape(ring, segment, s) : default;
        var (bh, bt) = segment.Borders ? (shape.Top, shape.Width) : (0, 0);
        var half = width;
        // The driving surface goes right to left; its normal is explicit (see SurfaceArc).
        Edge Surface(string key, double lift, double sign, TmMaterial material, double s0, double s1) =>
            new(key, 0, 0, 0, 0, columns.Count, material) { Arc = SurfaceArc.For(ring, s0, s1, lift, sign, s, columns) };

        var curbsOnly = s.LandSolids && !segment.Underside;
        if (!curbsOnly)
            yield return Surface("top", 0, 1, road, half, -half);
        if (!curbsOnly && road.GameplayId is not null && Surfaces.Decal(segment.Effect) is { } decal)
        {
            // Whole pads per segment: about one road width each, stretched slightly to fit exactly.
            var length = Math.Max(1e-6, range.End - range.Start);
            var pads = Math.Max(1, Math.Round(length / range.Width));
            yield return Surface("decal", DecalLift, 1, decal, half, -half) with
            {
                DecalYaw = segment.EffectYaw * Math.PI / 180, DecalStart = range.Start, DecalPadLength = length / pads,
            };
        }
        if (!curbsOnly && segment.Surface == Model.Surface.RoadWood && half > 2 * WoodLineWidth)
        {
            // The wooden road's white lines: a strip of the game's line decal along each edge (as on its SnowRoad blocks).
            yield return new Edge("mark_r", 0, 0, 0, 0, 1, Surfaces.RoadWoodLine) { Arc = SurfaceArc.For(ring, half, half - WoodLineWidth, DecalLift, 1, s) };
            yield return new Edge("mark_l", 0, 0, 0, 0, 1, Surfaces.RoadWoodLine) { Arc = SurfaceArc.For(ring, -half + WoodLineWidth, -half, DecalLift, 1, s) };
        }
        var under = Surfaces.UndersideOf(segment.UndersideMaterial);
        var closed = segment.Underside;
        if (closed)
            yield return Surface(segment.Borders ? "bottom_b" : "bottom_n", -h, -1, under, -half, half);

        // Curbs and sides are built in the local frame of each surface end: outward along the tangent,
        // up along the normal. Straight edges are ordered so that the outward normal is (dy, -dx).
        var arc = SurfaceArc.For(ring, 0, 0, 0, 1, s);
        var (er, tr, nr) = CurbFrame(ring, arc, half);
        var (el, tl, nl) = CurbFrame(ring, arc, -half);
        (double X, double Y) At((double X, double Y) e, (double X, double Y) t, double along, (double X, double Y) n, double up) =>
            (e.X + t.X * along + n.X * up, e.Y + t.Y * along + n.Y * up);
        Edge Line(string key, (double X, double Y) a, (double X, double Y) b, TmMaterial m) => new(key, a.X, a.Y, b.X, b.Y, 1, m);

        if (segment.Borders && StyleOf(segment, s) is { } style)
        {
            // A border style of the game's: its outline's edges from the top of the outer face in to the road's edge on
            // the right, the other way round on the left (so every edge's outward normal is as for the lines below).
            // Their keys are the style's own, so no strip shares corners with another shape's at a segment's end.
            var border = Surfaces.BorderOf(segment.BorderMaterial, BuiltStyle(segment, s));
            var (rIn, rOut) = CurbBottom(ring, arc, half, 1, bt, h);
            var (lIn, lOut) = CurbBottom(ring, arc, -half, -1, bt, h);
            var c = shape.Corners;
            var last = c.Length - 1;
            var tag = "@" + style.Tag;
            (double X, double Y) Corner(int side, int i) => side > 0 ? At(er, tr, c[i].U, nr, c[i].V) : At(el, tl, -c[i].U, nl, c[i].V);
            // How far along the outline each corner is from the road's edge: the road's texture runs on by that.
            var reach = new double[c.Length];
            for (var i = 1; i < c.Length; i++)
                reach[i] = reach[i - 1] + Math.Sqrt((c[i].U - c[i - 1].U) * (c[i].U - c[i - 1].U) + (c[i].V - c[i - 1].V) * (c[i].V - c[i - 1].V));
            Edge Outline(int side, int i)
            {
                // The edge between corners i and i + 1, drawn outwards on the left and inwards on the right.
                var (a, b) = side < 0 ? (i, i + 1) : (i + 1, i);
                var driven = i < style.RoadEdges;
                var line = Line($"{(side > 0 ? "rb_i" : "lb_i")}{i}{tag}", Corner(side, a), Corner(side, b), driven ? road : border);
                return driven ? line with { RoadAcross = (side * (half + reach[a]), side * (half + reach[b])) }
                    : line with { Tex = side < 0 ? style.Tex[i] : (style.Tex[i].B, style.Tex[i].A), TexAlong = style.Along > 0 ? style.Along : null };
            }
            Edge OuterFace(string key, (double X, double Y) a, (double X, double Y) b, bool down)
            {
                var line = Line(key + tag, a, b, style.OuterIsBorder ? border : under);
                if (!style.OuterIsBorder) return line;
                var low = style.OuterTex - Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)) / s.TextureScale;
                return line with { Tex = down ? (style.OuterTex, low) : (low, style.OuterTex) };
            }
            // The bar: strips of its own, open behind and below (as in the game).
            var bar = shape.Bar;
            Edge BarFace(int side, int i)
            {
                (double X, double Y) P(int j) => side > 0 ? At(er, tr, bar[j].U, nr, bar[j].V) : At(el, tl, -bar[j].U, nl, bar[j].V);
                return side < 0 ? Line($"lb_x{i}{tag}", P(i), P(i + 1), border) with { Tex = style.BarTex[i] }
                    : Line($"rb_x{i}{tag}", P(i + 1), P(i), border) with { Tex = (style.BarTex[i].B, style.BarTex[i].A) };
            }
            yield return OuterFace("rb_out", rOut, Corner(1, last), down: false);
            for (var i = last - 1; i >= 0; i--)
                yield return Outline(1, i);
            for (var i = bar.Length - 2; i >= 0; i--)
                yield return BarFace(1, i);
            yield return Line("rb_bot" + tag, rIn, rOut, under);
            if (!closed)
                yield return Line("rb_shut" + tag, er, rIn, under);
            for (var i = 0; i < last; i++)
                yield return Outline(-1, i);
            for (var i = 0; i + 1 < bar.Length; i++)
                yield return BarFace(-1, i);
            yield return OuterFace("lb_out", Corner(-1, last), lOut, down: true);
            yield return Line("lb_bot" + tag, lOut, lIn, under);
            if (!closed)
                yield return Line("lb_shut" + tag, lIn, el, under);
        }
        else if (segment.Borders)
        {
            var border = Surfaces.BorderOf(segment.BorderMaterial);
            // Right end: outward = +tangent. Left end: outward = -tangent. The bottom corners: see CurbBottom.
            var (rIn, rOut) = CurbBottom(ring, arc, half, 1, bt, h);
            var (lIn, lOut) = CurbBottom(ring, arc, -half, -1, bt, h);
            yield return Line("rb_out", rOut, At(er, tr, bt, nr, bh), border);
            yield return Line("rb_top", At(er, tr, bt, nr, bh), At(er, tr, 0, nr, bh), border);
            yield return Line("rb_in", At(er, tr, 0, nr, bh), er, border);
            // (Closed underneath also without underside, along the slab's edge from the surface's edge down to its corner:
            // as the land is cut round them (the curbs alone, see curbsOnly), else the land showed a slit below them.)
            yield return Line("rb_bot", rIn, rOut, under);
            if (!closed)
                yield return Line("rb_shut", er, rIn, under);
            yield return Line("lb_in", el, At(el, tl, 0, nl, bh), border);
            yield return Line("lb_top", At(el, tl, 0, nl, bh), At(el, tl, -bt, nl, bh), border);
            yield return Line("lb_out", At(el, tl, -bt, nl, bh), lOut, border);
            yield return Line("lb_bot", lOut, lIn, under);
            if (!closed)
                yield return Line("lb_shut", lIn, el, under);
        }
        else if (closed)
        {
            // Plain sides close the slab along the surface's own normal, also with upright borders.
            yield return Line("rs", CurbBottom(ring, arc, half, 1, 0, h).Inner, er, under);
            yield return Line("ls", el, CurbBottom(ring, arc, -half, -1, 0, h).Inner, under);
        }
    }

    private static int Vertex(MeshChunk chunk, Dictionary<long, int> cache, Ring ring, Edge edge, int keyId, int ringIndex, int col,
        Vec3d itemOrigin, (double U0, double U1) band, double chunkStart, double chunkLength, RoadMeshSettings s,
        RoadBumps? bumps = null, int segment = -1)
    {
        var cacheKey = ((long)keyId << 48) | ((long)ringIndex << 16) | (uint)col;
        if (cache.TryGetValue(cacheKey, out var existing))
            return existing;

        var f = (double)col / edge.Columns;
        double x, y, nx, ny, across, len;
        Vec3d? bumpNormal = null;
        if (edge.Arc is { } arc)
        {
            var sAt = arc.At(f);
            (x, y) = arc.Point(sAt);
            (nx, ny) = arc.Normal(sAt);
            (nx, ny) = (nx * arc.NormalSign, ny * arc.NormalSign);
            across = sAt;
            len = Math.Abs(arc.S1 - arc.S0);
            // Bumps move the driving surface (and what lies on it: the boost decal, the wooden road's lines) along its
            // normal, and the underside with it (the slab keeps its thickness); the normal tilts with their slope
            // (finite differences along and across).
            if (bumps is not null && (edge.Key is "top" or "decal" or "mark_r" or "mark_l" || edge.Key.StartsWith("bottom", StringComparison.Ordinal)))
            {
                // (The whole road's half width, also for a strip of it: the bumps are the road's, see Ring.BumpAt.)
                var half = ring.Width * 0.5;
                double D(double d, double a) => bumps.At(segment, d, a, half);
                var lift = D(ring.Distance, sAt);
                if (lift != 0 || D(ring.Distance + BumpStep, sAt) != 0 || D(ring.Distance, sAt + BumpStep) != 0)
                {
                    var slopeAcross = (D(ring.Distance, sAt + BumpStep) - D(ring.Distance, sAt - BumpStep)) / (2 * BumpStep);
                    var slopeAlong = (D(ring.Distance + BumpStep, sAt) - D(ring.Distance - BumpStep, sAt)) / (2 * BumpStep);
                    var (tx, ty) = arc.Tangent(sAt);
                    // (The driving surface's own normal: the underside's looks the other way.)
                    var (ux, uy) = (nx * arc.NormalSign, ny * arc.NormalSign);
                    var n = ring.Right * ux + ring.Up * uy;
                    var acrossDir = ring.Right * tx + ring.Up * ty;
                    bumpNormal = (n - acrossDir * slopeAcross - ring.Tangent * slopeAlong).Normalized() * arc.NormalSign;
                    (x, y) = (x + ux * lift, y + uy * lift);
                }
            }
        }
        else
        {
            x = edge.X0 + (edge.X1 - edge.X0) * f;
            y = edge.Y0 + (edge.Y1 - edge.Y0) * f;
            var dx = edge.X1 - edge.X0;
            var dy = edge.Y1 - edge.Y0;
            len = Math.Max(1e-9, Math.Sqrt(dx * dx + dy * dy));
            (nx, ny) = (dy / len, -dx / len);
            across = x;
        }

        var world = ring.Position + ring.Right * x + ring.Up * y;
        var local = chunk.Frame.ToLocal(world - itemOrigin);
        var normal = chunk.Frame.ToLocal(bumpNormal ?? (ring.Right * nx + ring.Up * ny).Normalized());

        // Trackmania road textures run along U, so U follows the track and V goes across it.
        // Road textures are authored for exactly one road width (V 0..1).
        var isRoad = edge.Key == "top" || edge.RoadAcross is not null;
        var u0 = ring.Distance / (isRoad ? s.RoadTextureLength : edge.Tex is not null ? CurbTextureLength : s.TextureScale);
        // Road texture across: the position on the surface, not the column fraction (columns are spread by need).
        var (t0, t1) = edge.Arc is { } surface ? (surface.S0, surface.S1) : (0, 0);
        var acrossFraction = edge.Arc is not null && t1 != t0 ? (across - t0) / (t1 - t0) : f;
        if (edge.RoadAcross is { } past)
        {
            // The road under a curb's lip: as the driving surface (which goes from the right edge to the left), on past its edge.
            across = past.A + (past.B - past.A) * f;
            acrossFraction = (ring.Width * 0.5 - across) / Math.Max(1e-6, ring.Width);
        }
        var inset = edge.Material.Link.StartsWith("Road") ? s.RoadTextureInset : 0;
        // (The Road* textures: their edge part at its own width, see RoadTextureAcross; the others straight across.)
        var v0 = isRoad ? (inset > 0 ? RoadTextureAcross(acrossFraction, ring.Width, s) : acrossFraction)
            : edge.Tex is { } tex ? tex.A + (tex.B - tex.A) * f : len * f / s.TextureScale;
        if (isRoad && edge.Material.Name.StartsWith("RoadWood", StringComparison.Ordinal))
        {
            // The game's wooden road: its planks run along the road, the texture 16 m wide and long, its middle on the
            // road's middle (as on the game's SnowRoad blocks: u = 1 + across / 16, v along / 16).
            u0 = 1 + across / 16;
            v0 = -ring.Distance / 16;
        }
        if (edge.Tex is { } lying && edge.TexAlong is { } lyingLength)
        {
            u0 = lying.A + (lying.B - lying.A) * f;
            v0 = -ring.Distance / lyingLength;
        }
        if (isRoad && edge.Material.Link.Contains("DecoHill", StringComparison.Ordinal))
        {
            // The hill materials (the penalty surfaces): their own texture by position at the hill pieces' scale, 32 m
            // along, and across back and forth between v 0.3 and 0.7, so it never reaches the wooden strip at the
            // texture's edge (as the land does it: TerrainMeshBuilder.GroundUv). The rest of their look is laid by
            // world position by the game.
            u0 = ring.Distance / 32;
            var period = across / 32 / 0.8;
            period -= Math.Floor(period);
            v0 = 0.3 + 0.8 * (period < 0.5 ? period : 1 - period);
        }
        if (edge.Key is "mark_r" or "mark_l")
        {
            // The line decal as the game lays it: along the road once per 32 m, across from the texture's line (v 0.939
            // at the road's edge to 0.998 inside).
            u0 = -ring.Distance / 32;
            v0 = edge.Key == "mark_r" ? 0.939 + 0.059 * f : 0.998 - 0.059 * f;
        }
        if (edge.Key == "decal")
        {
            // Boost texture: one square per road width, chevrons along +V, U growing to the left of +V.
            // Rotated by the boost yaw so the chevrons point where the boost pushes.
            // Across: the actual road width at this ring, so the pad edges follow width changes.
            // Along: whole pads over the segment, so the chevrons never get squeezed or cut off.
            var acrossNorm = -across / ring.Width;
            var along = (ring.Distance - edge.DecalStart) / edge.DecalPadLength;
            double c = Math.Cos(edge.DecalYaw), sn = Math.Sin(edge.DecalYaw);
            u0 = acrossNorm * c + along * sn + 0.5;
            v0 = -acrossNorm * sn + along * c;
        }

        // Small padding inside each band keeps lightmap texels from bleeding between bands.
        var pad = (band.U1 - band.U0) * 0.05;
        var u1 = band.U0 + pad + (band.U1 - band.U0 - 2 * pad) * f;
        var v1 = 0.01 + 0.98 * (ring.Distance - chunkStart) / chunkLength;

        var index = chunk.Positions.Count;
        chunk.Positions.Add(new Vector3((float)local.X, (float)local.Y, (float)local.Z));
        chunk.Normals.Add(new Vector3((float)normal.X, (float)normal.Y, (float)normal.Z));
        chunk.Uv0.Add(new Vector2((float)u0, (float)v0));
        chunk.Uv1.Add(new Vector2((float)u1, (float)v1));
        chunk.Surface.Add(edge.Key is "top" or "decal" ? new Vector2((float)ring.Distance, (float)across) : MeshChunk.NoSurface);
        cache[cacheKey] = index;
        return index;
    }

    private static Dictionary<string, (double U0, double U1)> BuildBands()
    {
        var total = LightmapBands.Sum(b => b.Weight);
        var result = new Dictionary<string, (double, double)>();
        var u = 0.0;
        foreach (var (key, weight) in LightmapBands)
        {
            var w = weight / total;
            result[key] = (u, u + w);
            u += w;
        }
        foreach (var (key, band) in SharedBands)
            result[key] = result[band];
        // The other border styles' edges: no bands of their own (see SharedBands: the roads' lightmaps stay where they
        // are). Their outer faces and bottoms use the plain box's; the outline between the road's edge and the outer face
        // shares out the box's inner face and top, by length.
        foreach (var style in CurbStyles)
        {
            var tag = "@" + style.Tag;
            foreach (var key in new[] { "rb_out", "lb_out", "rb_bot", "lb_bot", "rb_shut", "lb_shut" })
                result[key + tag] = result[key];
            var (r0, r1) = (result["rb_top"].Item1, result["rb_in"].Item2);
            var (l0, l1) = (result["lb_in"].Item1, result["lb_top"].Item2);
            var (outline, bar) = style.Shares();
            void Share(string key, double from, double to)
            {
                // Right: drawn from the outer face inwards; left: from the road's edge outwards.
                result["rb_" + key + tag] = (r0 + (r1 - r0) * (1 - to), r0 + (r1 - r0) * (1 - from));
                result["lb_" + key + tag] = (l0 + (l1 - l0) * from, l0 + (l1 - l0) * to);
            }
            for (var i = 0; i + 1 < outline.Length; i++)
                Share($"i{i}", outline[i], outline[i + 1]);
            for (var i = 0; i + 1 < bar.Length; i++)
                Share($"x{i}", bar[i], bar[i + 1]);
            if (style.PieceShare > 0)
                Share("p", 1 - style.PieceShare, 1);
        }
        return result;
    }
}
