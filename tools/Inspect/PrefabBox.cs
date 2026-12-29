using System.Numerics;
using GBX.NET;
using GBX.NET.Engines.Plug;

// Prints the bounding box of a prefab's meshes (its own space: the item's pivot is its origin), to size the editor's
// stand-ins for the game's items: --prefabbox <files or folders>. Parts in files that were not extracted are counted.
static class PrefabBox
{
    public static void Run(IEnumerable<string> paths)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var file in paths.SelectMany(a => Directory.Exists(a) ? Directory.EnumerateFiles(a, "*.Prefab.Gbx", SearchOption.AllDirectories).Order().ToArray() : new[] { a }))
        {
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue); var missing = 0; var parts = 0;
            void Add(object? embedded, string? refPath, string ownerPath, int ownerLevel, Matrix4x4 m, int depth)
            {
                if (depth > 10) return;
                var (model, path, level) = (embedded, ownerPath, ownerLevel);
                if (refPath is not null)
                {
                    if (!File.Exists(refPath)) { missing++; return; }
                    try { var gbx = Gbx.Parse(refPath); (model, path, level) = (gbx.Node, refPath, gbx.RefTable?.AncestorLevel ?? 0); }
                    catch { missing++; return; }
                }
                switch (model)
                {
                    case CPlugPrefab prefab:
                        foreach (var ent in prefab.Ents ?? [])
                        {
                            var q = new Quaternion(ent.Rotation.X, ent.Rotation.Y, ent.Rotation.Z, ent.Rotation.W);
                            var em = Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(ent.Position.X, ent.Position.Y, ent.Position.Z) * m;
                            var entRef = RefPath(ent, "Model", path, level);
                            if (ent.Model is null && entRef is null) continue;
                            Add(ent.Model, entRef, path, level, em, depth + 1);
                        }
                        break;
                    case CPlugStaticObjectModel s: Add(s.Mesh, RefPath(s, "Mesh", path, level), path, level, m, depth + 1); break;
                    case CPlugDynaObjectModel d: Add(d.Mesh, RefPath(d, "Mesh", path, level), path, level, m, depth + 1); break;
                    case CPlugSolid2Model solid:
                        foreach (var v in solid.Visuals?.OfType<CPlugVisualIndexedTriangles>() ?? [])
                            foreach (var p in v.VertexStreams?.FirstOrDefault(s => s.Positions is { Length: > 0 })?.Positions ?? [])
                            {
                                var w = Vector3.Transform(new Vector3(p.X, p.Y, p.Z), m);
                                (min, max) = (Vector3.Min(min, w), Vector3.Max(max, w));
                            }
                        parts++;
                        break;
                    case null: break;
                    default: Console.Write($"[{model.GetType().Name}] "); break;
                }
            }
            try
            {
                var root = Gbx.Parse(file);
                Add(root.Node, null, file, root.RefTable?.AncestorLevel ?? 0, Matrix4x4.Identity, 0);
                var name = Path.GetFileName(file).Replace(".Prefab.Gbx", "");
                Console.WriteLine(parts == 0 ? $"{name}\tno mesh ({missing} missing)"
                    : string.Create(inv, $"{name}\tx {min.X:0.##}..{max.X:0.##}\ty {min.Y:0.##}..{max.Y:0.##}\tz {min.Z:0.##}..{max.Z:0.##}\tsize {max.X - min.X:0.##} x {max.Y - min.Y:0.##} x {max.Z - min.Z:0.##}{(missing > 0 ? $"\t({missing} parts missing)" : "")}"));
            }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
    }

    private static string? RefPath(object owner, string property, string ownerPath, int level)
    {
        var refs = owner.GetType().GetProperty("References")?.GetValue(owner);
        var nodeRef = refs?.GetType().GetProperty(property)?.GetValue(refs);
        var file = nodeRef?.GetType().GetProperty("File")?.GetValue(nodeRef) as GBX.NET.Components.GbxRefTableFile;
        if (file?.FilePath is not { Length: > 0 } relative) return null;
        var dir = Path.GetDirectoryName(ownerPath)!;
        for (var i = 0; i < level; i++) dir = Path.GetDirectoryName(dir) ?? dir;
        return Path.GetFullPath(Path.Combine(dir, relative.Replace('\\', Path.DirectorySeparatorChar)));
    }
}
