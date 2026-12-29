using System.Runtime.InteropServices;

namespace TmSpline.Core.Geometry;

/// <summary>
/// The conforming surface mesher (conform.dll, built by deploy/build-conform.cmd on CGAL's Mesh_3, GPL-3.0-or-later):
/// the surface of a solid given as a field (negative inside), meshed by Delaunay refinement, with straight pieces
/// given as protected curves. Each piece's two ends become vertices of the mesh and no triangle crosses a piece.
/// </summary>
internal static class ConformLib
{
    private const string Lib = "conform";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate double Field(double x, double y, double z);

    /// <summary>At a point: the largest a triangle may be there (the radius of the ball round it, metres) and how far it may lie off the surface.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void Sizes(double x, double y, double z, out double size, out double distance);

    [StructLayout(LayoutKind.Sequential)]
    public struct Options
    {
        /// <summary>A ball round the whole solid.</summary>
        public double X, Y, Z, Radius;
        /// <summary>How exactly a point is put on the surface, metres.</summary>
        public double Error;
        /// <summary>The longest stretch of a protected piece between two of the mesher's own points, metres.</summary>
        public double EdgeSize;
        /// <summary>The triangles' smallest angle, degrees (30 at most).</summary>
        public double FacetAngle;
        /// <summary>Used where no Sizes are given.</summary>
        public double FacetSize, FacetDistance;
        /// <summary>No triangle is split below this size, metres (0: no limit): the refinement ends even where the field jumps.</summary>
        public double FacetMinSize;
        /// <summary>1: no edge shared by more than two triangles.</summary>
        public int Manifold;
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr conform_last_error();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr conform_mesh(IntPtr field, IntPtr sizes, ref Options options, double[] pieces, int pieceCount);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int conform_vertex_count(IntPtr mesh);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int conform_triangle_count(IntPtr mesh);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void conform_copy(IntPtr mesh, double[] positions, int[] dimensions, int[] triangles);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void conform_free(IntPtr mesh);

    private static readonly Lazy<bool> available = new(() =>
    {
        try { conform_last_error(); return true; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
    });

    /// <summary>Whether the library is there (Windows builds; elsewhere the land is built the other way).</summary>
    public static bool Available => available.Value;

    /// <param name="pieces">Six numbers each: a protected piece's two ends.</param>
    /// <returns>Positions (three numbers each), per vertex 0 (an end of a piece), 1 (on a piece) or 2 (on the surface), and the triangles, facing out of the solid.</returns>
    public static (double[] Positions, int[] Dimensions, int[] Triangles) Mesh(Field field, Sizes? sizes, Options options, double[] pieces)
    {
        var mesh = conform_mesh(Marshal.GetFunctionPointerForDelegate(field), sizes is null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(sizes), ref options, pieces, pieces.Length / 6);
        GC.KeepAlive(field);
        GC.KeepAlive(sizes);
        if (mesh == IntPtr.Zero) throw new InvalidOperationException("The conforming mesher failed: " + Marshal.PtrToStringAnsi(conform_last_error()));
        try
        {
            var positions = new double[conform_vertex_count(mesh) * 3];
            var dimensions = new int[positions.Length / 3];
            var triangles = new int[conform_triangle_count(mesh) * 3];
            conform_copy(mesh, positions, dimensions, triangles);
            return (positions, dimensions, triangles);
        }
        finally { conform_free(mesh); }
    }
}
