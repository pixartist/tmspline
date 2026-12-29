using System.Runtime.InteropServices.JavaScript;
using TmSpline.Core.Geometry;
using TmSpline.Core.Model;

// Entry point is required by the WebAssembly SDK; the editor calls the exports below.
return;

namespace TmSpline.Wasm
{
    public static partial class Interop
    {
        /// <summary>Builds the preview mesh for a track JSON document. See <see cref="PreviewMesh"/> for the layout.</summary>
        /// <param name="quality">0 = coarse (while dragging), 1 = the export mesh at Low quality (finer qualities only add strips and columns).</param>
        [JSExport]
        public static byte[] BuildPreview(string trackJson, int quality) => PreviewMesh.Build(trackJson, quality);

        /// <summary>The catalogue of the game's items that can be placed on a road, as JSON (see <see cref="PlaceableItems.Json"/>).</summary>
        [JSExport]
        public static string ItemCatalog() => PlaceableItems.Json();

        /// <summary>An item's stand-in in its own space (see <see cref="PlacedItems.StandInMesh"/>).</summary>
        [JSExport]
        public static byte[] ItemStandIn(string name) => PlacedItems.StandInMesh(name);

        /// <summary>The map's own terrain as the export builds it. See <see cref="TerrainMeshBuilder.Preview"/> for the layout.</summary>
        [JSExport]
        public static byte[] BuildTerrain(string mapJson) => TerrainMeshBuilder.Preview(mapJson);
    }
}
