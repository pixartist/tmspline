using System.Text.Json;

namespace TmSpline.Core.Model;

/// <summary>
/// Which grid units the game's blocks take up, from the block library's index (tools/VanillaLib: the user's own game
/// files converted, the same file the editor shows the blocks from). The own terrain is kept out of them.
/// </summary>
public sealed class BlockShapes
{
    private readonly record struct Shape((int X, int Y, int Z)[] Units, (int X, int Z) Footprint);
    private readonly Dictionary<string, (Shape? Ground, Shape? Air, bool Pillar)> blocks = new();

    private static readonly object Gate = new();
    private static (string Path, DateTime Written, BlockShapes? Shapes) last;

    public int Count => blocks.Count;

    /// <summary>The shapes in a library's index.json (read once, and again when the file has changed); null: no such file, or not a library's.</summary>
    public static BlockShapes? Load(string indexJson)
    {
        lock (Gate)
        {
            var file = new FileInfo(indexJson);
            if (!file.Exists) return null;
            if (last.Path == file.FullName && last.Written == file.LastWriteTimeUtc) return last.Shapes;
            BlockShapes? shapes;
            try { shapes = Read(File.ReadAllBytes(file.FullName)); }
            catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or KeyNotFoundException) { shapes = null; }
            last = (file.FullName, file.LastWriteTimeUtc, shapes);
            return shapes;
        }
    }

    /// <summary>Only the blocks' sizes and units are read: the index is mostly meshes and materials (tens of megabytes), which are skipped.</summary>
    private static BlockShapes Read(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        var shapes = new BlockShapes();
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException("not an object");
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isBlocks = reader.ValueTextEquals("blocks");
            reader.Read();
            if (!isBlocks || reader.TokenType != JsonTokenType.StartObject) { reader.Skip(); continue; }
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString()!;
                reader.Read();
                using var block = JsonDocument.ParseValue(ref reader);
                var e = block.RootElement;
                if (e.ValueKind != JsonValueKind.Object) continue;
                shapes.blocks[name] = (Variant(e, "ground"), Variant(e, "air"), e.TryGetProperty("pillar", out var pillar) && pillar.ValueKind == JsonValueKind.True);
            }
        }
        return shapes;
    }

    private static Shape? Variant(JsonElement block, string name)
    {
        if (!block.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Object) return null;
        if (!v.TryGetProperty("size", out var size) || size.GetArrayLength() != 3 || !v.TryGetProperty("units", out var units)) return null;
        var list = new List<(int, int, int)>();
        foreach (var u in units.EnumerateArray())
            if (u.GetArrayLength() == 3) list.Add((u[0].GetInt32(), u[1].GetInt32(), u[2].GetInt32()));
        return new Shape([.. list], (Math.Max(1, size[0].GetInt32()), Math.Max(1, size[2].GetInt32())));
    }

    /// <summary>Gives each of the map's blocks its units (VanillaBlock.Units); blocks the library does not know keep none (one unit is assumed).</summary>
    public void Apply(TrackMap map)
    {
        foreach (var b in map.Blocks)
        {
            if (!blocks.TryGetValue(b.Name, out var entry)) continue;
            if (entry.Pillar) { b.Units = []; continue; }
            // (Grid blocks on level 0 are the ground variant, free blocks always the air one, as in the game.)
            var shape = !b.Free && b.Y == 0 ? entry.Ground ?? entry.Air : entry.Air ?? entry.Ground;
            if (shape is not { } s) continue;
            b.Units = s.Units;
            b.Footprint = s.Footprint;
        }
    }
}
