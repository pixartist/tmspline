// conform.dll: the surface of a solid given as a field (negative inside), meshed by Delaunay refinement (CGAL Mesh_3,
// GPL-3.0-or-later) with straight pieces given as protected curves: each piece's two ends become vertices of the mesh,
// and no triangle crosses a piece. TmSpline.Core calls it for the land (ConformingTerrain): the field is the land's,
// the pieces are the roads' edges, so the land's border is made of the roads' own vertices.
//
// Built by deploy/build-conform.cmd. One mesh at a time per thread (the field is called back on the calling thread).
#define CGAL_MESH_3_NO_DEPRECATED_SURFACE_INDEX 1
#include <CGAL/Exact_predicates_inexact_constructions_kernel.h>
#include <CGAL/Mesh_triangulation_3.h>
#include <CGAL/Mesh_complex_3_in_triangulation_3.h>
#include <CGAL/Mesh_criteria_3.h>
#include <CGAL/Labeled_mesh_domain_3.h>
#include <CGAL/Mesh_domain_with_polyline_features_3.h>
#include <CGAL/make_mesh_3.h>

#include <array>
#include <exception>
#include <map>
#include <string>
#include <vector>

typedef CGAL::Exact_predicates_inexact_constructions_kernel K;
typedef K::FT FT;
typedef K::Point_3 Point;
typedef CGAL::Mesh_domain_with_polyline_features_3<CGAL::Labeled_mesh_domain_3<K>> Mesh_domain;
typedef CGAL::Mesh_triangulation_3<Mesh_domain, CGAL::Default, CGAL::Sequential_tag>::type Tr;
typedef CGAL::Mesh_complex_3_in_triangulation_3<Tr, Mesh_domain::Corner_index, Mesh_domain::Curve_index> C3t3;
typedef CGAL::Mesh_criteria_3<Tr> Mesh_criteria;
namespace params = CGAL::parameters;

extern "C"
{
    // The field at a point: negative inside the solid.
    typedef double(__cdecl* conform_field)(double x, double y, double z);
    // At a point: the longest a triangle may be there (the radius of its surface ball) and how far it may lie off the surface.
    typedef void(__cdecl* conform_sizes)(double x, double y, double z, double* size, double* distance);

    struct conform_options
    {
        double cx, cy, cz, radius;   // a ball round the whole solid
        double error;                // how exactly a point is put on the surface, metres
        double edge_size;            // the longest piece of a protected curve between two of the mesher's own points
        double facet_angle;          // triangles' smallest angle, degrees (30 at most)
        double facet_size, facet_distance;   // where sizes is null
        double facet_min_size;       // no triangle is split below this (0: no limit): refinement ends even where the field jumps
        int manifold;                // 1: no edge shared by more than two triangles
    };
}

namespace
{
    struct Result
    {
        std::vector<double> positions;
        std::vector<int> dimensions;   // 0: an end of a protected piece, 1: on a piece, 2: on the surface
        std::vector<int> triangles;
    };
    thread_local std::string lastError;
    thread_local conform_field theField = nullptr;
    thread_local conform_sizes theSizes = nullptr;

    FT implicit(const Point& p) { return theField(p.x(), p.y(), p.z()); }

    struct Size_field
    {
        typedef ::FT FT;
        typedef Point Point_3;
        typedef Mesh_domain::Index Index;
        bool distance;
        FT operator()(const Point_3& p, const int, const Index&) const
        {
            double size = 0, away = 0;
            theSizes(p.x(), p.y(), p.z(), &size, &away);
            return distance ? away : size;
        }
    };
}

extern "C"
{
    __declspec(dllexport) const char* __cdecl conform_last_error() { return lastError.c_str(); }

    // pieces: six numbers each (two ends). Returns a mesh to read with the calls below, or null (conform_last_error).
    __declspec(dllexport) void* __cdecl conform_mesh(conform_field field, conform_sizes sizes, const conform_options* o, const double* pieces, int pieceCount)
    {
        try
        {
            theField = field; theSizes = sizes;
            K::Sphere_3 bounds(Point(o->cx, o->cy, o->cz), o->radius * o->radius);
            Mesh_domain domain = Mesh_domain::create_implicit_mesh_domain(implicit, bounds, params::relative_error_bound(o->error / o->radius));
            std::vector<std::vector<Point>> features;
            features.reserve(pieceCount);
            for (int i = 0; i < pieceCount; i++)
            {
                const double* p = pieces + 6 * (size_t)i;
                features.push_back({ Point(p[0], p[1], p[2]), Point(p[3], p[4], p[5]) });
            }
            domain.add_features(features.begin(), features.end());

            C3t3 c3t3;
            auto run = [&](const Mesh_criteria& criteria)
            {
                c3t3 = o->manifold ? CGAL::make_mesh_3<C3t3>(domain, criteria, params::surface_only(), params::manifold())
                                   : CGAL::make_mesh_3<C3t3>(domain, criteria, params::surface_only());
            };
            if (sizes)
                run(Mesh_criteria(params::edge_size(o->edge_size).facet_angle(o->facet_angle).facet_size(Size_field{ false }).facet_distance(Size_field{ true }).facet_min_size(o->facet_min_size)
                    .cell_radius_edge_ratio(3).cell_size(o->radius)));
            else
                run(Mesh_criteria(params::edge_size(o->edge_size).facet_angle(o->facet_angle).facet_size(o->facet_size).facet_distance(o->facet_distance).facet_min_size(o->facet_min_size)
                    .cell_radius_edge_ratio(3).cell_size(o->radius)));

            auto result = new Result();
            const Tr& tr = c3t3.triangulation();
            std::map<Tr::Vertex_handle, int> index;
            for (auto fit = c3t3.facets_in_complex_begin(); fit != c3t3.facets_in_complex_end(); ++fit)
            {
                int t[3];
                for (int j = 0; j < 3; j++)
                {
                    auto vh = fit->first->vertex(Tr::vertex_triple_index(fit->second, j));
                    auto found = index.find(vh);
                    if (found == index.end())
                    {
                        auto wp = tr.point(vh);
                        found = index.emplace(vh, (int)result->dimensions.size()).first;
                        result->positions.push_back(CGAL::to_double(wp.x()));
                        result->positions.push_back(CGAL::to_double(wp.y()));
                        result->positions.push_back(CGAL::to_double(wp.z()));
                        result->dimensions.push_back(vh->in_dimension());
                    }
                    t[j] = found->second;
                }
                // Turned so that the triangle faces out of the solid: the field grows along its normal.
                const double* a = &result->positions[3 * (size_t)t[0]]; const double* b = &result->positions[3 * (size_t)t[1]]; const double* c = &result->positions[3 * (size_t)t[2]];
                double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2], vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx, l = std::sqrt(nx * nx + ny * ny + nz * nz);
                if (l > 0)
                {
                    double mx = (a[0] + b[0] + c[0]) / 3, my = (a[1] + b[1] + c[1]) / 3, mz = (a[2] + b[2] + c[2]) / 3, h = 0.05 / l;
                    if (field(mx + nx * h, my + ny * h, mz + nz * h) < field(mx - nx * h, my - ny * h, mz - nz * h)) std::swap(t[1], t[2]);
                }
                result->triangles.push_back(t[0]); result->triangles.push_back(t[1]); result->triangles.push_back(t[2]);
            }
            return (void*)result;
        }
        catch (const std::exception& e) { lastError = e.what(); return nullptr; }
        catch (...) { lastError = "unknown error in the mesher"; return nullptr; }
    }

    __declspec(dllexport) int __cdecl conform_vertex_count(void* mesh) { return (int)((Result*)mesh)->dimensions.size(); }
    __declspec(dllexport) int __cdecl conform_triangle_count(void* mesh) { return (int)(((Result*)mesh)->triangles.size() / 3); }
    __declspec(dllexport) void __cdecl conform_copy(void* mesh, double* positions, int* dimensions, int* triangles)
    {
        Result* r = (Result*)mesh;
        std::copy(r->positions.begin(), r->positions.end(), positions);
        std::copy(r->dimensions.begin(), r->dimensions.end(), dimensions);
        std::copy(r->triangles.begin(), r->triangles.end(), triangles);
    }
    __declspec(dllexport) void __cdecl conform_free(void* mesh) { delete (Result*)mesh; }
}
