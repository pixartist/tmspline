using System.Globalization;
using GBX.NET;
using GBX.NET.Engines.GameData;
using GBX.NET.Engines.Plug;

// The lights of an imported item: one line each with where it is, which way it shines (its placement's +Z, as the
// game's spots) and its up (+Y), then its settings. Counterpart of ObjectCheck --lights.
// Usage: Inspect --lights <Item.Gbx>
static class ItemLights
{
    public static void Run(string path)
    {
        var item = Gbx.ParseNode<CGameItemModel>(path);
        var mesh = (item.EntityModel as CGameCommonItemEntityModel)?.StaticObject?.Mesh ?? throw new InvalidOperationException("no static mesh");
        foreach (var inst in mesh.LightInsts ?? [])
        {
            var t = mesh.Skel!.Sockets[inst.SocketIndex].LocalTransform;
            var k = mesh.LightUserModels![inst.ModelIndex];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{t.TX:0.000} {t.TY:0.000} {t.TZ:0.000}  {t.XZ:0.00000} {t.YZ:0.00000} {t.ZZ:0.00000}  {t.XY:0.00000} {t.YY:0.00000} {t.ZY:0.00000}  size {Math.Sqrt(t.XZ * t.XZ + t.YZ * t.YZ + t.ZZ * t.ZZ):0.###}"
                + $"  reach {k.Distance} cone {k.SpotInnerAngle}-{k.SpotOuterAngle} strength {k.Intensity} night only {k.NightOnly}"));
        }
    }
}
