using System.Text.Json;
using System.Text.Json.Serialization;
using TmSpline.Core.Geometry;

namespace TmSpline.Core.Model;

/// <summary>
/// The track file format shared by the web editor, the CLI and the server.
/// Coordinates are meters relative to the map center at ground level (map Y = 8), Y up.
/// Version 2 holds a map: name, laps and a list of tracks (each with closed, points, segments, objects). Version 1 files
/// (and single tracks, as the editor sends them for its preview) have one track's fields at the top level.
/// </summary>
public static class TrackJson
{
    /// <summary>3: point widths no longer include the curbs' inset (see TrackPoint.LegacyCurbInset).</summary>
    public const int CurrentVersion = 3;

    public sealed class TrackDto
    {
        public int Version { get; set; } = CurrentVersion;
        public string Name { get; set; } = "Untitled";
        public bool Closed { get; set; }
        /// <summary>Old per-track "keep edges" (see ShapeAnchor); read only.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ShapeAnchor? ShapeAnchor { get; set; }
        public int Laps { get; set; } = 3;
        /// <summary>Map without the stadium (see TrackMap.NoStadium); missing = with.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? NoStadium { get; set; }
        /// <summary>The environment (see TrackMap.Environment); missing = Stadium.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Environment { get; set; }
        public List<PointDto> Points { get; set; } = new();
        public List<SegmentDto> Segments { get; set; } = new();
        public List<ObjectDto> Objects { get; set; } = new();
        /// <summary>Version 2 maps: the tracks (each uses Closed, Points, Segments, Objects). Null for a single track.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<TrackDto>? Tracks { get; set; }
        /// <summary>Vanilla blocks of the map (version 2 maps only).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<BlockDto>? Blocks { get; set; }
        /// <summary>Vanilla items of the map (trees, ...; version 2 maps only).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ItemDto>? Items { get; set; }
        /// <summary>Own terrain round the tracks (version 2 maps only; see TerrainGrid).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TerrainDto? Terrain { get; set; }
        /// <summary>The editor's scenery settings; read for the own terrain's noise only.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SceneryDto? SceneryOptions { get; set; }
    }

    /// <summary>See TerrainGrid; Heights null where there is no terrain.</summary>
    public sealed class SceneryDto
    {
        public OwnTerrainDto? OwnTerrain { get; set; }
    }

    public sealed class OwnTerrainDto
    {
        public double? Noise { get; set; }
        public double? NoiseSize { get; set; }
    }

    public sealed class TerrainDto
    {
        public TerrainSurface Surface { get; set; }
        public double Cell { get; set; } = 16;
        public double X0 { get; set; }
        public double Z0 { get; set; }
        public int Columns { get; set; }
        public int Rows { get; set; }
        public double?[] Heights { get; set; } = [];
        public double Skirt { get; set; } = 16;
        /// <summary>Missing: no rock (90°).</summary>
        public double? RockAngle { get; set; }
        /// <summary>The mesh's fineness (TerrainQuality); missing: High.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Quality { get; set; }
        /// <summary>The 3D brush's dabs: x, y, z, radius, amount (metres of land added, negative: removed) each.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double[]? Edits { get; set; }
        /// <summary>The same, for dabs the roads do not cut through.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double[]? EditsOver { get; set; }
        /// <summary>The smoothing brush's dabs (five numbers each, as Edits), cut by the roads and not.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double[]? Smooths { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double[]? SmoothsOver { get; set; }
    }

    public sealed class ItemDto
    {
        public string Name { get; set; } = "";
        public double[]? Position { get; set; }
        public double Yaw { get; set; }
        /// <summary>Items placed by hand (on blocks): tilt, and the game's colour for the item (see VanillaItem).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double Pitch { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double Roll { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ItemColor Color { get; set; }
        /// <summary>The game's checkpoint gate items: the linked group (see VanillaItem.CheckpointGroup); missing = not linked.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CheckpointGroup { get; set; }
    }

    public sealed class BlockDto
    {
        public string Name { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public int Z { get; set; }
        public int Dir { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Free { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double[]? Position { get; set; }
        public double Yaw { get; set; }
        public double Pitch { get; set; }
        public double Roll { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Pillar { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ItemColor Color { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Variant { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int SubVariant { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int ExtraFlags { get; set; }
    }

    /// <summary>The most copies one item is repeated in (TrackObject.RepeatCount).</summary>
    public const int MaxRepeat = 1000;
    /// <summary>The most an item is stacked (TrackObject.StackCount).</summary>
    public const int MaxStack = 100;

    public sealed class ObjectDto
    {
        public TrackObjectKind Kind { get; set; }
        public int Segment { get; set; }
        public double At { get; set; }
        public double Offset { get; set; }
        public ObjectShape Shape { get; set; }
        public double Length { get; set; } = 4;
        public double Width { get; set; } = 4;
        public double Height { get; set; } = 4;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ItemColor Color { get; set; }
        /// <summary>Items: the game's item (see TrackObject.Item); missing on other objects.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Item { get; set; }
        /// <summary>Items: turn and raise (see TrackObject.Turn, Raise); missing = 0.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double Turn { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double Raise { get; set; }
        /// <summary>Items attached to one another (see TrackObject.Id, On): the item's number, the one it is attached to,
        /// and where it is in that item's space: pos [x, y, z] in meters, rot a quaternion [x, y, z, w].</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Id { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int On { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double[]? Pos { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double[]? Rot { get; set; }
        /// <summary>Items on the road built again along it (see TrackObject.RepeatCount); missing: just the item.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RepeatDto? Repeat { get; set; }
        /// <summary>Items on the road stacked (see TrackObject.StackCount); missing: just the item.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StackDto? Stack { get; set; }
        /// <summary>Gates: which (see TrackObject.Gate).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Gate { get; set; }
        /// <summary>Gates: "flat" or "ring" for the game's blocks; missing: a gate of our own (see TrackObject.Look).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Look { get; set; }
        /// <summary>Race gates: the see-through plane; missing = there, false = none.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Plane { get; set; }
        /// <summary>Checkpoint gates: the linked group; missing = not linked.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CheckpointGroup { get; set; }
    }

    public sealed class StackDto
    {
        /// <summary>How many more of the item above it.</summary>
        public int Count { get; set; }
        /// <summary>Meters from one to the next along the item's up (negative: downwards).</summary>
        public double Spacing { get; set; } = 4;
    }

    public sealed class RepeatDto
    {
        /// <summary>Copies beyond the item itself.</summary>
        public int Count { get; set; }
        /// <summary>Meters of track between them (negative: back along the road).</summary>
        public double Spacing { get; set; } = 8;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Edge { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Mirror { get; set; }
    }

    public sealed class PointDto
    {
        public double[] Position { get; set; } = new double[3];
        public double[] HandleIn { get; set; } = new double[3];
        public double[] HandleOut { get; set; } = new double[3];
        public double Bank { get; set; }
        /// <summary>Road width in meters. Missing in files written before widths moved from segments to points.</summary>
        public double? Width { get; set; }
        /// <summary>Cross-section bend in degrees (see TrackPoint.Curve).</summary>
        public double Curve { get; set; }
        /// <summary>Flat middle share of the width (see TrackPoint.Flat).</summary>
        public double Flat { get; set; }
        /// <summary>Sausageness 0..1 (see TrackPoint.Sausage).</summary>
        public double Sausage { get; set; }
        /// <summary>Keep edges 0..1 (see TrackPoint.EdgeAnchor); missing = 0.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? EdgeAnchor { get; set; }
        /// <summary>Border height in meters. Missing in files from before border heights were adjustable.</summary>
        public double? BorderHeight { get; set; }
        /// <summary>Borders at this point (see TrackPoint.Borders). Missing in files from before borders moved to points.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Borders { get; set; }
        /// <summary>The borders' shape (see TrackPoint.BorderStyle); missing = the plain box.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BorderStyle? BorderStyle { get; set; }
        public Waypoint Waypoint { get; set; }
        /// <summary>Gate height in meters (see TrackPoint.GateHeight); missing = the default.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? GateHeight { get; set; }
        /// <summary>The gate's see-through plane (see TrackPoint.GatePlane); missing = there, false = none.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? GatePlane { get; set; }
        /// <summary>Linked checkpoint group (see TrackPoint.CheckpointGroup); missing = not linked.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CheckpointGroup { get; set; }
    }

    public sealed class SegmentDto
    {
        public Surface Surface { get; set; } = Surface.RoadTech;
        /// <summary>Legacy (segment widths): only read, to migrate old files to point widths.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? Width { get; set; }
        public bool Borders { get; set; } = true;
        public BorderMaterial BorderMaterial { get; set; } = BorderMaterial.Rubber;
        public bool Underside { get; set; } = true;
        public UndersideMaterial UndersideMaterial { get; set; }
        public ItemColor Color { get; set; }
        public Effect Effect { get; set; } = Effect.None;
        public double EffectYaw { get; set; }
        public double EffectPitch { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public BumpPattern Bumps { get; set; }
        public double BumpHeight { get; set; } = 0.5;
        public double BumpSize { get; set; } = 8;
        public double BumpDetail { get; set; } = 2;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int BumpSeed { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public RoadSignKind Signs { get; set; }
        public SignSide SignSide { get; set; } = SignSide.Both;
        public double SignSpacing { get; set; } = 16;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ItemColor SignColor { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public CutProfile CutProfile { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public FillProfile FillProfile { get; set; }
    }

    public static TrackDto ParseDto(string json) =>
        JsonSerializer.Deserialize(json, TrackJsonContext.Default.TrackDto) ?? throw new JsonException("Empty track");

    /// <summary>One track (the first one of a map file).</summary>
    public static Track Parse(string json) => ToMap(ParseDto(json)).Tracks[0];

    public static TrackMap ParseMap(string json) => ToMap(ParseDto(json));

    /// <summary>The tracks of a map file, or the file itself as the only track (version 1, single tracks).</summary>
    public static IReadOnlyList<TrackDto> Parts(TrackDto dto) => dto.Tracks is { Count: > 0 } tracks ? tracks : new[] { dto };

    public static TrackMap ToMap(TrackDto dto)
    {
        if (dto.Version > CurrentVersion)
            throw new JsonException($"Track version {dto.Version} is newer than supported ({CurrentVersion})");
        var map = new TrackMap { Name = dto.Name, Laps = Math.Clamp(dto.Laps, 1, 99), NoStadium = dto.NoStadium == true,
            Environment = Enum.TryParse<MapEnvironment>(dto.Environment, true, out var environment) && Enum.IsDefined(environment) ? environment : MapEnvironment.Stadium };
        map.Tracks.AddRange(Parts(dto).Select(ToTrack));
        if (dto.Version < 3)
            foreach (var track in map.Tracks)
                RemoveCurbInset(track);
        foreach (var b in dto.Blocks ?? new())
            if (!string.IsNullOrWhiteSpace(b.Name))
                map.Blocks.Add(new VanillaBlock
                {
                    Name = b.Name, X = b.X, Y = Math.Max(0, b.Y), Z = b.Z, Dir = ((b.Dir % 4) + 4) % 4,
                    Free = b.Free && b.Position is { Length: 3 }, Position = b.Position is { Length: 3 } p ? V(p) : default,
                    Yaw = b.Yaw, Pitch = b.Pitch, Roll = b.Roll, Pillar = b.Pillar && !b.Free, Color = b.Color, Variant = Math.Clamp(b.Variant, 0, 15), SubVariant = Math.Clamp(b.SubVariant, 0, 15), ExtraFlags = b.ExtraFlags & VanillaBlock.AllowedExtraFlags,
                });
        foreach (var i in dto.Items ?? new())
            if (!string.IsNullOrWhiteSpace(i.Name) && i.Position is { Length: 3 } p)
                map.Items.Add(new VanillaItem
                {
                    Name = i.Name, Position = V(p), Yaw = i.Yaw, Pitch = double.IsFinite(i.Pitch) ? i.Pitch : 0, Roll = double.IsFinite(i.Roll) ? i.Roll : 0,
                    Color = Enum.IsDefined(i.Color) ? i.Color : ItemColor.Default,
                    CheckpointGroup = Math.Clamp(i.CheckpointGroup ?? 0, 0, 9999),
                });
        if (dto.Terrain is { Columns: > 1, Rows: > 1 } t && t.Heights.Length == t.Columns * t.Rows && t.Cell > 0)
            map.Terrain = new TerrainGrid
            {
                Surface = t.Surface, Cell = t.Cell, X0 = t.X0, Z0 = t.Z0, Columns = t.Columns, Rows = t.Rows, Skirt = Math.Max(0, t.Skirt),
                RockAngle = t.RockAngle is { } angle && double.IsFinite(angle) ? Math.Clamp(angle, 0, 90) : 90,
                Quality = Enum.TryParse<TerrainQuality>(t.Quality, true, out var quality) && Enum.IsDefined(quality) ? quality : TerrainQuality.High,
                // (Older maps name a mesher, "mesher": voxel, seamless, loops or boolean. There is only the boolean one
                // now: the field is ignored.)
                Heights = t.Heights.Select(h => h is { } v && double.IsFinite(v) ? v : double.NaN).ToArray(),
                Edits = t.Edits is { } edits && edits.Length % 5 == 0 && edits.All(double.IsFinite) ? edits : [],
                EditsOver = t.EditsOver is { } over && over.Length % 5 == 0 && over.All(double.IsFinite) ? over : [],
                Smooths = t.Smooths is { } smooths && smooths.Length % 5 == 0 && smooths.All(double.IsFinite) ? smooths : [],
                SmoothsOver = t.SmoothsOver is { } smoothsOver && smoothsOver.Length % 5 == 0 && smoothsOver.All(double.IsFinite) ? smoothsOver : [],
                NoiseHeight = dto.SceneryOptions?.OwnTerrain?.Noise is { } nh && double.IsFinite(nh) ? Math.Clamp(nh, 0, 256) : null,
                NoiseSize = dto.SceneryOptions?.OwnTerrain?.NoiseSize is { } ns && double.IsFinite(ns) ? Math.Clamp(ns, 16, 512) : null,
            };
        return map;
    }

    public static string Serialize(Track track, string name = "Untitled") =>
        JsonSerializer.Serialize(FromTrack(track, name), TrackJsonContext.Default.TrackDto);

    /// <summary>
    /// Files before version 3: the width of points with borders included the curbs' inset; without it the curbs and the
    /// driving surface stay where they were. Points without borders had none.
    /// </summary>
    private static void RemoveCurbInset(Track track)
    {
        track.SyncSegments();
        var n = track.Points.Count;
        for (var i = 0; i < n; i++)
        {
            var p = track.Points[i];
            // Borders on the segments (older files): the point had curbs when a segment it joins had them.
            var curbs = track.PointBorders ? p.Borders == true
                : (i < track.SegmentCount && track.Segments[i].Borders) || ((i > 0 || track.Closed) && track.Segments[(i - 1 + n) % n].Borders);
            if (curbs) p.Width = Math.Max(1, p.Width - 2 * TrackPoint.LegacyCurbInset);
        }
    }

    public static Track ToTrack(TrackDto dto)
    {
        var track = new Track { Closed = dto.Closed };
        var legacyAnchor = dto.ShapeAnchor == ShapeAnchor.Edges ? 1.0 : 0.0;
        for (var i = 0; i < dto.Points.Count; i++)
        {
            var p = dto.Points[i];
            var width = p.Width ?? LegacyPointWidth(dto, i);
            track.Points.Add(new TrackPoint(V(p.Position), V(p.HandleOut), p.Bank, width) { HandleIn = V(p.HandleIn), Curve = p.Curve, Flat = Math.Clamp(p.Flat, 0, 0.9),
                Sausage = Math.Clamp(p.Sausage, 0, 1), EdgeAnchor = Math.Clamp(p.EdgeAnchor ?? legacyAnchor, 0, 1),
                BorderHeight = p.BorderHeight ?? TrackPoint.LegacyBorderHeight, Borders = p.Borders,
                BorderStyle = p.BorderStyle is { } style && Enum.IsDefined(style) ? style : BorderStyle.Simple, Waypoint = p.Waypoint,
                GateHeight = Math.Clamp(p.GateHeight ?? TrackPoint.DefaultGateHeight, 1, 100), GatePlane = p.GatePlane != false,
                CheckpointGroup = Math.Clamp(p.CheckpointGroup ?? 0, 0, 9999) });
        }
        foreach (var s in dto.Segments)
            track.Segments.Add(new TrackSegment
            {
                Surface = s.Surface, Borders = s.Borders, BorderMaterial = s.BorderMaterial, Underside = s.Underside, UndersideMaterial = s.UndersideMaterial, Color = s.Color,
                Effect = s.Effect, EffectYaw = s.EffectYaw, EffectPitch = s.EffectPitch,
                Bumps = s.Bumps, BumpHeight = Math.Clamp(s.BumpHeight, -20, 20), BumpSize = Math.Clamp(s.BumpSize, 0.5, 512),
                BumpDetail = Math.Clamp(s.BumpDetail, 0.25, 16), BumpSeed = s.BumpSeed,
                Signs = s.Signs, SignSide = s.SignSide, SignSpacing = Math.Clamp(s.SignSpacing, 2, 256), SignColor = s.SignColor,
                CutProfile = s.CutProfile, FillProfile = s.FillProfile,
            });
        foreach (var o in dto.Objects ?? new())
            track.Objects.Add(new TrackObject
            {
                Kind = o.Kind, Segment = o.Segment, At = Math.Clamp(o.At, 0, 1), Offset = o.Offset, Shape = o.Shape,
                Gate = o.Gate is { } gate && (Geometry.GateObjects.Known(gate) || Geometry.WaypointBuilder.RaceGate(gate) != Waypoint.None) ? gate : "Turbo",
                Plane = o.Plane != false, CheckpointGroup = Math.Clamp(o.CheckpointGroup ?? 0, 0, 9999),
                Look = Enum.TryParse<GateLook>(o.Look, true, out var look) && Enum.IsDefined(look) ? look : GateLook.Custom,
                Length = Math.Max(0.1, o.Length), Width = Math.Max(0.1, o.Width),
                // Bumps may be dips (negative height).
                Height = o.Kind == TrackObjectKind.Bump ? Math.Clamp(o.Height, -20, 20) : Math.Max(0.1, o.Height), Color = o.Color,
                // (A name the catalogue does not have stays: the object is then not built, and says so in the editor.)
                Item = o.Item is { Length: > 0 and <= 80 } item ? item : "ObstaclePillar2m",
                Turn = double.IsFinite(o.Turn) ? Math.Clamp(o.Turn, -360, 360) : 0,
                Raise = double.IsFinite(o.Raise) ? Math.Clamp(o.Raise, -8000, 8000) : 0,
                Id = Math.Max(0, o.Id), On = o.Kind == TrackObjectKind.Item ? Math.Max(0, o.On) : 0,
                LocalPosition = o.Pos is { Length: 3 } pos && pos.All(double.IsFinite) ? new Vec3d(Math.Clamp(pos[0], -512, 512), Math.Clamp(pos[1], -512, 512), Math.Clamp(pos[2], -512, 512)) : Vec3d.Zero,
                LocalTurn = o.Rot is { Length: 4 } rot && rot.All(double.IsFinite) && rot.Sum(v => v * v) > 1e-9
                    ? System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion((float)rot[0], (float)rot[1], (float)rot[2], (float)rot[3]))
                    : System.Numerics.Quaternion.Identity,
                // (Only items standing on the road repeat; attached ones go with the item they are on.)
                RepeatCount = o is { Kind: TrackObjectKind.Item, On: <= 0, Repeat: { } r } ? Math.Clamp(r.Count, 0, MaxRepeat) : 0,
                RepeatSpacing = o.Repeat is { } rs && double.IsFinite(rs.Spacing) && rs.Spacing != 0
                    ? Math.CopySign(Math.Clamp(Math.Abs(rs.Spacing), 0.5, 2000), rs.Spacing) : 8,
                RepeatEdge = o is { Kind: TrackObjectKind.Item, On: <= 0, Repeat.Edge: true },
                RepeatMirror = o is { Kind: TrackObjectKind.Item, On: <= 0, Repeat.Mirror: true },
                StackCount = o is { Kind: TrackObjectKind.Item, On: <= 0, Stack: { } st } ? Math.Clamp(st.Count, 0, MaxStack) : 0,
                StackSpacing = o.Stack is { } ss && double.IsFinite(ss.Spacing) && ss.Spacing != 0
                    ? Math.CopySign(Math.Clamp(Math.Abs(ss.Spacing), 0.05, 1000), ss.Spacing) : 4,
            });
        track.SyncSegments();
        return track;
    }

    public static TrackDto FromTrack(Track track, string name) => new()
    {
        Name = name,
        Closed = track.Closed,
        Points = track.Points.Select(p => new PointDto
        {
            Position = A(p.Position), HandleIn = A(p.HandleIn), HandleOut = A(p.HandleOut), Bank = p.BankDegrees, Width = p.Width, Curve = p.Curve, Flat = p.Flat, Sausage = p.Sausage, EdgeAnchor = p.EdgeAnchor > 0 ? p.EdgeAnchor : null, BorderHeight = p.BorderHeight, Borders = p.Borders,
            BorderStyle = p.BorderStyle == BorderStyle.Simple ? null : p.BorderStyle, Waypoint = p.Waypoint,
            GateHeight = p.GateHeight == TrackPoint.DefaultGateHeight ? null : p.GateHeight,
            GatePlane = p.GatePlane ? null : false,
            CheckpointGroup = p.CheckpointGroup > 0 ? p.CheckpointGroup : null,
        }).ToList(),
        Segments = track.Segments.Select(s => new SegmentDto
        {
            Surface = s.Surface, Borders = s.Borders, BorderMaterial = s.BorderMaterial, Underside = s.Underside, UndersideMaterial = s.UndersideMaterial, Color = s.Color,
            Effect = s.Effect, EffectYaw = s.EffectYaw, EffectPitch = s.EffectPitch,
            Bumps = s.Bumps, BumpHeight = s.BumpHeight, BumpSize = s.BumpSize, BumpDetail = s.BumpDetail, BumpSeed = s.BumpSeed,
            Signs = s.Signs, SignSide = s.SignSide, SignSpacing = s.SignSpacing, SignColor = s.SignColor,
            CutProfile = s.CutProfile, FillProfile = s.FillProfile,
        }).ToList(),
        Objects = track.Objects.Select(o => new ObjectDto
        {
            Kind = o.Kind, Segment = o.Segment, At = o.At, Offset = o.Offset, Shape = o.Shape, Length = o.Length, Width = o.Width, Height = o.Height, Color = o.Color,
            Gate = o.Kind == TrackObjectKind.Gate ? o.Gate : null,
            Item = o.Kind == TrackObjectKind.Item ? o.Item : null, Turn = o.Kind == TrackObjectKind.Item ? o.Turn : 0, Raise = o.Kind == TrackObjectKind.Item ? o.Raise : 0,
            Id = o.Id, On = o.On, Pos = o.On > 0 ? A(o.LocalPosition) : null,
            Rot = o.On > 0 ? [o.LocalTurn.X, o.LocalTurn.Y, o.LocalTurn.Z, o.LocalTurn.W] : null,
            Repeat = o.RepeatCount > 0 || o.RepeatMirror
                ? new RepeatDto { Count = o.RepeatCount, Spacing = o.RepeatSpacing, Edge = o.RepeatEdge, Mirror = o.RepeatMirror } : null,
            Stack = o.StackCount > 0 ? new StackDto { Count = o.StackCount, Spacing = o.StackSpacing } : null,
            Plane = o.Plane ? null : false, CheckpointGroup = o.CheckpointGroup > 0 ? o.CheckpointGroup : null,
            Look = o.Kind == TrackObjectKind.Gate && o.Look != GateLook.Custom ? o.Look.ToString().ToLowerInvariant() : null,
        }).ToList(),
    };

    /// <summary>Old files stored widths per segment: a point gets the average of its incoming and outgoing segment.</summary>
    private static double LegacyPointWidth(TrackDto dto, int point)
    {
        var count = dto.Segments.Count;
        var widths = new List<double>();
        var incoming = point > 0 ? point - 1 : dto.Closed ? count - 1 : -1;
        if (incoming >= 0 && incoming < count && dto.Segments[incoming].Width is { } a) widths.Add(a);
        if (point < count && dto.Segments[point].Width is { } b) widths.Add(b);
        return widths.Count > 0 ? widths.Average() : 16;
    }

    private static Vec3d V(double[] a) => a.Length == 3 ? new Vec3d(a[0], a[1], a[2]) : throw new JsonException("Expected [x, y, z]");
    private static double[] A(Vec3d v) => new[] { v.X, v.Y, v.Z };
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(TrackJson.TrackDto))]
internal partial class TrackJsonContext : JsonSerializerContext;
