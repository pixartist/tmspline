using TmSpline.Core.Geometry;
using TmSpline.Core.Model;

// The game's items a map's tracks place (PlacedItems), as the export writes them: name, position, yaw/pitch/roll, colour.
// With pillars from before items (kind Pillar), also checks them against the rule they were exported by until then.
// --catalogue: the catalogue itself (kinds, options, items) and any name no kind takes.
static class Items
{
    public static void Catalogue()
    {
        foreach (var family in PlaceableItems.Families)
        {
            Console.WriteLine($"{family.Group} / {family.Label} [{family.Key}] {(family.OnRoad ? "on the road" : "also beside the road")}, {family.Items.Count} items");
            foreach (var axis in family.Axes)
                Console.WriteLine($"    {axis.Label}: {string.Join(" | ", axis.Values.Select(v => v.Label))}");
            Console.WriteLine($"    {string.Join(" ", family.Items.Select(i => i.Name))}");
        }
        Console.WriteLine($"{PlaceableItems.Families.Count} kinds, {PlaceableItems.Families.Sum(f => f.Items.Count)} items, unmatched: [{string.Join(", ", PlaceableItems.Unmatched)}]");
    }

    public static int Run(string path)
    {
        var map = TrackJson.ParseMap(File.ReadAllText(path));
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var failures = 0;
        // The map's own items of the catalogue (placed by hand, on game blocks), as the export gets them.
        foreach (var i in map.Items.Where(i => PlaceableItems.Find(i.Name) is not null))
            Console.WriteLine(string.Create(inv, $"map item\t{i.Name}\t{i.Color}\t{i.Position.X:0.###} {i.Position.Y:0.###} {i.Position.Z:0.###}\typr {i.Yaw:0.##} {i.Pitch:0.##} {i.Roll:0.##}"));
        foreach (var track in map.Tracks)
        {
            track.SyncSegments();
            var rings = TrackSampler.Sample(track, MeshQualities.Sampler(MeshQuality.High));
            var starts = TrackSampler.SegmentStarts(track);
            var items = PlacedItems.GameItems(track, rings, starts).ToList();
            foreach (var i in items)
                Console.WriteLine(string.Create(inv, $"{i.Name}\t{i.Color}\t{i.Position.X:0.###} {i.Position.Y:0.###} {i.Position.Z:0.###}\typr {i.Yaw:0.##} {i.Pitch:0.##} {i.Roll:0.##}"));
            // Pillars as they were exported before items (PillarBuilder.GameItems until then).
            var gaps = TrackObjects.GapRanges(track, starts);
            var old = new List<VanillaItem>();
            foreach (var o in track.Objects.Where(o => o.Kind == TrackObjectKind.Pillar && o.Segment >= 0 && o.Segment < starts.Length - 1))
            {
                var distance = TrackObjects.CenterDistance(o, starts);
                if (gaps.Any(g => distance >= g.Start && distance <= g.End)) continue;
                var ring = TrackObjects.RingAt(rings, distance);
                var half = ring.Width / 2;
                var halfWidth = Math.Min(PillarBuilder.GameSize(o.Width) / 2, half);
                var across = Math.Clamp(o.Offset, -half + halfWidth, half - halfWidth);
                var (point, up) = TrackObjects.SurfacePoint(ring, across);
                var forward = (ring.Tangent - up * Vec3d.Dot(ring.Tangent, up)).Normalized();
                var (yaw, pitch, roll) = PillarBuilder.UprightAngles(forward, up);
                old.Add(new VanillaItem { Name = PillarBuilder.GameItemName(PillarBuilder.GameSize(o.Width)), Position = point, Yaw = yaw, Pitch = pitch, Roll = roll, Color = o.Color });
            }
            var now = items.Where(i => i.Name.StartsWith("ObstaclePillar") && !i.Name.Contains("Rect")).ToList();
            if (old.Count == 0) continue;
            var same = old.Count == now.Count && old.Zip(now).All(p => p.First.Name == p.Second.Name && p.First.Color == p.Second.Color
                && (p.First.Position - p.Second.Position).Length < 1e-9 && Math.Abs(p.First.Yaw - p.Second.Yaw) < 1e-9
                && Math.Abs(p.First.Pitch - p.Second.Pitch) < 1e-9 && Math.Abs(p.First.Roll - p.Second.Roll) < 1e-9);
            Console.WriteLine($"pillars from before items: {old.Count}, now {now.Count}: {(same ? "the same items" : "DIFFERENT")}");
            if (!same) failures++;
        }
        return failures;
    }
}
