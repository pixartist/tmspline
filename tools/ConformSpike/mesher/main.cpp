// ConformSpike mesher: the land of a map patch (tools/ConformSpike/Export) as ONE implicit solid, meshed by CGAL's
// Delaunay refinement (Mesh_3) with the roads' edges given as protected curves. No boolean, no seam matching: the
// land's surface is built round the road's own edge vertices.
//
//   conform <patch.txt> <out folder> [facet distance = 0.3] [facet size = 30] [edge size = 4] [raw]
//   conform <patch.txt> <out folder> slice x y z dx dz half h0 h1      (debug: the field in an upright plane)
//   conform <patch.txt> <out folder> check land.obj                    (a land mesh against the roads' free spaces)
//
// The land's field F (negative: land):
//   ground      G = y - H(x, z)                         the height map
//   road field  v = height over the road's surface carried on past its edge (a ruled surface through the edge line,
//               so v is exactly 0 on the straight line between two ring vertices), u = how far out from the edge
//   land        F = W v + (1 - W) G, W = 1 at the edge and under the road, fading to 0 over Shoulder metres out;
//               no W where the ground is too far under the road (a bridge) or over it (a tunnel)
//   free space  the room over the road (edge to edge, a vault over it) is taken out, softly rounded where its vault
//               leaves the hillside, sharp at the road's edges
#include <CGAL/Exact_predicates_inexact_constructions_kernel.h>
#include <CGAL/Mesh_triangulation_3.h>
#include <CGAL/Mesh_complex_3_in_triangulation_3.h>
#include <CGAL/Mesh_criteria_3.h>
#include <CGAL/Labeled_mesh_domain_3.h>
#include <CGAL/Mesh_domain_with_polyline_features_3.h>
#include <CGAL/make_mesh_3.h>

#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <fstream>
#include <iostream>
#include <map>
#include <sstream>
#include <string>
#include <unordered_map>
#include <vector>

typedef CGAL::Exact_predicates_inexact_constructions_kernel K;
typedef K::FT FT;
typedef K::Point_3 Point;
typedef CGAL::Mesh_domain_with_polyline_features_3<CGAL::Labeled_mesh_domain_3<K>> Mesh_domain;
typedef CGAL::Mesh_triangulation_3<Mesh_domain, CGAL::Default, CGAL::Sequential_tag>::type Tr;
typedef CGAL::Mesh_complex_3_in_triangulation_3<Tr, Mesh_domain::Corner_index, Mesh_domain::Curve_index> C3t3;
typedef CGAL::Mesh_criteria_3<Tr> Mesh_criteria;
namespace params = CGAL::parameters;

// ---------------------------------------------------------------------------------------------------------------
struct V3 { double x = 0, y = 0, z = 0; };
static V3 operator+(V3 a, V3 b) { return { a.x + b.x, a.y + b.y, a.z + b.z }; }
static V3 operator-(V3 a, V3 b) { return { a.x - b.x, a.y - b.y, a.z - b.z }; }
static V3 operator*(V3 a, double s) { return { a.x * s, a.y * s, a.z * s }; }
static double dot(V3 a, V3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
static V3 cross(V3 a, V3 b) { return { a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x }; }
static double len(V3 a) { return std::sqrt(dot(a, a)); }
static V3 norm(V3 a) { double l = len(a); return l > 1e-300 ? a * (1 / l) : V3{}; }
static V3 lerp(V3 a, V3 b, double t) { return a + (b - a) * t; }
static double smoothstep(double e0, double e1, double x) { double t = std::clamp((x - e0) / (e1 - e0), 0.0, 1.0); return t * t * (3 - 2 * t); }

// The design's numbers (metres).
static const double Shoulder = 10;      // how far out from a road's edge the land is drawn to the road's surface
static const double ShoulderFlat = 1;   // ... and how far it carries the surface on before it starts to let go
static const double Reach = 14;         // the road draws land up to this far over and under its surface, fading to 1.5 times
static const double FillFrom = 8, FillTo = 12;   // ground this far under an edge: a bridge (no land drawn up)
static const double CutFrom = 6, CutTo = 10;     // ground this far over an edge: a tunnel (no land drawn down)
static const double VaultLeast = 4.5;   // the free space's height over the deck: at least this, or half the width
static const double Lip = 1.5;          // rounding where the vault leaves the hillside

struct Side
{
    std::vector<V3> P, n, b, o;   // contacts, normals (square to b), bisector planes' normals, outward hints
    std::vector<V3> e;            // segments' directions
    std::vector<double> flip;     // per segment: +1 or -1 so that cross(e, N) points outward
    std::vector<double> wmax;     // per contact: how much the land is drawn to the road here (bridge and tunnel: 0)
};
struct Run
{
    int stations = 0, deck = 0;
    Side side[2];
    std::vector<V3> M, nM, T;          // deck's middle, its normal, the way along
    std::vector<double> width;
    std::vector<std::vector<V3>> D;    // deck points across, per station
};
struct Ref { int run, kind, i; V3 lo, hi; };   // kind 0, 1: a side's segment; 2: an interval between stations

static std::vector<Run> runs;
static std::vector<Ref> refs;
static std::unordered_map<long long, std::vector<int>> hashCells;
static const double HashCell = 8;
static double gx0, gz0, gcell; static int gcols, grows; static std::vector<double> gh;
static double bx0, bz0, bx1, bz1, bottomY, topY;

static double H(double x, double z)
{
    // Catmull-Rom over the height grid (no creases along its lines).
    double fx = (x - gx0) / gcell, fz = (z - gz0) / gcell;
    int c = (int)std::floor(fx), r = (int)std::floor(fz);
    double u = fx - c, w = fz - r;
    auto at = [](int cc, int rr) { cc = std::clamp(cc, 0, gcols - 1); rr = std::clamp(rr, 0, grows - 1); return gh[(size_t)rr * gcols + cc]; };
    auto cr = [](double p0, double p1, double p2, double p3, double t) { return 0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t * t + (-p0 + 3 * p1 - 3 * p2 + p3) * t * t * t); };
    double rows[4];
    for (int j = 0; j < 4; j++) rows[j] = cr(at(c - 1, r - 1 + j), at(c, r - 1 + j), at(c + 1, r - 1 + j), at(c + 2, r - 1 + j), u);
    return cr(rows[0], rows[1], rows[2], rows[3], w);
}

static long long cellKey(int cx, int cz) { return ((long long)cx << 32) ^ (unsigned int)cz; }

struct SideHit { bool ok = false; double u = 0, v = 0, t = 0, wmax = 0, d2 = 1e300; int i = -1; };
static void sideTry(const Side& s, int i, const V3& p, SideHit& best)
{
    double d0 = dot(p - s.P[i], s.b[i]), d1 = dot(p - s.P[i + 1], s.b[i + 1]);
    if (d0 < 0 || d1 > 0) return;
    double t = d0 - d1 > 1e-300 ? d0 / (d0 - d1) : 0;
    const V3& e = s.e[i];
    V3 n = lerp(s.n[i], s.n[i + 1], t);
    V3 N = norm(n - e * dot(n, e));
    V3 O = cross(e, N) * s.flip[i];
    V3 q = p - s.P[i];
    double u = dot(q, O), v = dot(q, N), d2 = u * u + v * v;
    if (d2 < best.d2) { best.ok = true; best.u = u; best.v = v; best.t = t; best.d2 = d2; best.i = i; best.wmax = s.wmax[i] + (s.wmax[i + 1] - s.wmax[i]) * t; }
}
struct DeckHit { bool ok = false; double v = 0, d = 1e300; };
static void deckTry(const Run& r, int k, const V3& p, DeckHit& best)
{
    double d0 = dot(p - r.M[k], r.T[k]), d1 = dot(p - r.M[k + 1], r.T[k + 1]);
    if (d0 < 0 || d1 > 0) return;
    double t = d0 - d1 > 1e-300 ? d0 / (d0 - d1) : 0;
    V3 T = norm(lerp(r.T[k], r.T[k + 1], t)), nM = lerp(r.nM[k], r.nM[k + 1], t);
    for (int j = 0; j + 1 < r.deck; j++)
    {
        V3 a = lerp(r.D[k][j], r.D[k + 1][j], t), b = lerp(r.D[k][j + 1], r.D[k + 1][j + 1], t), ab = b - a;
        double s = std::clamp(dot(p - a, ab) / std::max(dot(ab, ab), 1e-300), 0.0, 1.0);
        V3 d = p - (a + ab * s);
        d = d - T * dot(d, T);
        double dist = len(d);
        if (dist >= best.d) continue;
        V3 n = norm(cross(T, ab));
        if (dot(n, nM) < 0) n = n * -1;
        best.ok = true; best.d = dist; best.v = dot(d, n) >= 0 ? dist : -dist;
    }
}

struct Sample { double F, land, room, over; };   // over: the height over the deck, in a room
// The field at a point: F (negative: land left after the free spaces are taken out), the land alone, and the free
// space (negative: inside a road's room).
static Sample field(const V3& p)
{
    double G = p.y - H(p.x, p.z);
    // Each road's pull on this point.
    double sumW = 0, sumWV = 0, keep = 1, sumOne = 0; int ones = 0;
    double room = 1e300, lip = 0, over = 1e300;
    auto it = hashCells.find(cellKey((int)std::floor(p.x / HashCell), (int)std::floor(p.z / HashCell)));
    if (it != hashCells.end())
    {
        // (Per run: the best segment on each side, the best interval of its deck.)
        static thread_local std::vector<SideHit> hl, hr; static thread_local std::vector<DeckHit> hd;
        hl.assign(runs.size(), SideHit()); hr.assign(runs.size(), SideHit()); hd.assign(runs.size(), DeckHit());
        for (int id : it->second)
        {
            const Ref& f = refs[id];
            if (p.x < f.lo.x || p.x > f.hi.x || p.y < f.lo.y || p.y > f.hi.y || p.z < f.lo.z || p.z > f.hi.z) continue;
            if (f.kind == 0) sideTry(runs[f.run].side[0], f.i, p, hl[f.run]);
            else if (f.kind == 1) sideTry(runs[f.run].side[1], f.i, p, hr[f.run]);
            else deckTry(runs[f.run], f.i, p, hd[f.run]);
        }
        for (size_t r = 0; r < runs.size(); r++)
        {
            const SideHit& L = hl[r]; const SideHit& R = hr[r];
            if (!L.ok && !R.ok) continue;
            double w, v;
            if (L.ok && R.ok && L.u < 0 && R.u < 0)
            {
                // Under or over the road, between its edges: its own surface, each edge's field right at that edge.
                double a = smoothstep(0, 1, -L.u), c = smoothstep(0, 1, -R.u);
                double vd = hd[r].ok ? hd[r].v : 0.5 * (L.v + R.v);
                double wd = a * c, wl = 1 - a, wr = 1 - c;
                v = (wd * vd + wl * L.v + wr * R.v) / (wd + wl + wr);
                double x = -L.u / (-L.u - R.u);
                w = (L.wmax + (R.wmax - L.wmax) * x) * (1 - smoothstep(Reach, 1.5 * Reach, std::fabs(v)));
                // The free space: over the deck, under a vault from edge to edge.
                double width = -L.u - R.u, hmax = std::max(VaultLeast, width / 2), xi = 2 * x - 1, up = std::max(vd, 0.0) / hmax;
                double rho = std::pow(xi * xi * xi * xi + up * up * up * up, 0.25);
                double c0 = std::max(-v, (rho - 1) * std::min(width / 2, hmax));
                if (c0 < room) { room = c0; lip = std::clamp(0.5 * vd, 0.0, Lip); over = vd; }
            }
            else
            {
                const SideHit* h = nullptr;
                if (L.ok && L.u >= 0 && !(R.ok && R.u >= 0 && R.d2 < L.d2)) h = &L;
                else if (R.ok && R.u >= 0) h = &R;
                if (!h) continue;
                v = h->v;
                w = h->wmax * (1 - smoothstep(ShoulderFlat, Shoulder, h->u)) * (1 - smoothstep(Reach, 1.5 * Reach, std::fabs(v)));
                double c0 = std::max(h->u, -v);
                if (c0 < room) { room = c0; lip = std::clamp(0.5 * v, 0.0, Lip); }
            }
            if (w <= 0) continue;
            if (w >= 1 - 1e-12) { sumOne += v; ones++; keep = 0; continue; }
            double wt = w / (1 - w);
            sumW += wt; sumWV += wt * v; keep *= 1 - w;
        }
    }
    double W = 1 - keep;
    double road = ones > 0 ? sumOne / ones : sumW > 0 ? sumWV / sumW : 0;
    double land = W * road + (1 - W) * G;
    double F = land;
    if (room < 1e299)
    {
        // Land minus the free space: max(land, -room), rounded over the lip's radius (none at the road's edges).
        double a = land, b = -room, m = std::max(a, b);
        if (lip > 1e-9) { double h = std::max(lip - std::fabs(a - b), 0.0) / lip; m += h * h * lip * 0.25; }
        F = m;
    }
    // The patch: a box.
    double box = std::max({ bx0 - p.x, p.x - bx1, bz0 - p.z, p.z - bz1, bottomY - p.y });
    return { std::max(F, box), land, room, over };
}
static long long evals = 0;
static FT implicit(const Point& q) { evals++; return field({ q.x(), q.y(), q.z() }).F; }

// The roads' slab under the driving surface (RoadMeshSettings.Thickness): land in it is not seen.
static const double Slab = 0.5;
// Whether a point lies in a road's slab (between its edges, from Slab under the deck to tol over it): hidden land.
static bool onDeck(const V3& p, double tol, double edge = 0)
{
    auto it = hashCells.find(cellKey((int)std::floor(p.x / HashCell), (int)std::floor(p.z / HashCell)));
    if (it == hashCells.end()) return false;
    std::vector<SideHit> hl(runs.size()), hr(runs.size()); std::vector<DeckHit> hd(runs.size());
    for (int id : it->second)
    {
        const Ref& f = refs[id];
        if (p.x < f.lo.x || p.x > f.hi.x || p.y < f.lo.y || p.y > f.hi.y || p.z < f.lo.z || p.z > f.hi.z) continue;
        if (f.kind == 0) sideTry(runs[f.run].side[0], f.i, p, hl[f.run]);
        else if (f.kind == 1) sideTry(runs[f.run].side[1], f.i, p, hr[f.run]);
        else deckTry(runs[f.run], f.i, p, hd[f.run]);
    }
    for (size_t r = 0; r < runs.size(); r++)
    {
        if (!(hl[r].ok && hr[r].ok && hl[r].u < edge && hr[r].u < edge)) continue;
        double a = smoothstep(0, 1, -hl[r].u), c = smoothstep(0, 1, -hr[r].u);
        double vd = hd[r].ok ? hd[r].v : 0.5 * (hl[r].v + hr[r].v);
        double wd = a * c, wl = 1 - a, wr = 1 - c;
        double v = wd + wl + wr > 0 ? (wd * vd + wl * hl[r].v + wr * hr[r].v) / (wd + wl + wr) : 0;
        if (v < tol && v > -Slab - 0.05) return true;
    }
    return false;
}

// How far in from a road's edges a point lies, where it is between them and within tol of the deck's height (else -1).
static double deckInset(const V3& p, double tol)
{
    auto it = hashCells.find(cellKey((int)std::floor(p.x / HashCell), (int)std::floor(p.z / HashCell)));
    if (it == hashCells.end()) return -1;
    std::vector<SideHit> hl(runs.size()), hr(runs.size()); std::vector<DeckHit> hd(runs.size());
    for (int id : it->second)
    {
        const Ref& f = refs[id];
        if (p.x < f.lo.x || p.x > f.hi.x || p.y < f.lo.y || p.y > f.hi.y || p.z < f.lo.z || p.z > f.hi.z) continue;
        if (f.kind == 0) sideTry(runs[f.run].side[0], f.i, p, hl[f.run]);
        else if (f.kind == 1) sideTry(runs[f.run].side[1], f.i, p, hr[f.run]);
        else deckTry(runs[f.run], f.i, p, hd[f.run]);
    }
    double best = -1;
    for (size_t r = 0; r < runs.size(); r++)
    {
        if (!(hl[r].ok && hr[r].ok && hl[r].u < 0 && hr[r].u < 0)) continue;
        double vd = hd[r].ok ? hd[r].v : 0.5 * (hl[r].v + hr[r].v);
        if (std::fabs(vd) < tol) best = std::max(best, std::min(-hl[r].u, -hr[r].u));
    }
    return best;
}

// ---------------------------------------------------------------------------------------------------------------
static void addRef(int run, int kind, int i, V3 a, V3 b, double grow)
{
    Ref f{ run, kind, i,
        { std::min(a.x, b.x) - grow, std::min(a.y, b.y) - grow, std::min(a.z, b.z) - grow },
        { std::max(a.x, b.x) + grow, std::max(a.y, b.y) + grow, std::max(a.z, b.z) + grow } };
    int id = (int)refs.size();
    refs.push_back(f);
    for (int cx = (int)std::floor(f.lo.x / HashCell); cx <= (int)std::floor(f.hi.x / HashCell); cx++)
        for (int cz = (int)std::floor(f.lo.z / HashCell); cz <= (int)std::floor(f.hi.z / HashCell); cz++)
            hashCells[cellKey(cx, cz)].push_back(id);
}

static bool load(const std::string& path)
{
    std::ifstream in(path);
    if (!in) return false;
    std::string word;
    in >> word >> gx0 >> gz0 >> gcell >> gcols >> grows;
    gh.resize((size_t)gcols * grows);
    for (auto& h : gh) in >> h;
    in >> word >> bx0 >> bz0 >> bx1 >> bz1;
    while (in >> word)
    {
        Run r; int borders, underside;
        in >> r.stations >> borders >> underside >> r.deck;
        std::vector<V3> oL(r.stations), oR(r.stations), nL(r.stations), nR(r.stations);
        r.M.resize(r.stations); r.nM.resize(r.stations); r.width.resize(r.stations); r.D.resize(r.stations);
        r.side[0].P.resize(r.stations); r.side[1].P.resize(r.stations);
        auto rd = [&](V3& v) { in >> v.x >> v.y >> v.z; };
        for (int k = 0; k < r.stations; k++)
        {
            rd(r.side[0].P[k]); rd(r.side[1].P[k]); rd(oL[k]); rd(oR[k]); rd(nL[k]); rd(nR[k]); rd(r.M[k]); rd(r.nM[k]); in >> r.width[k];
            r.D[k].resize(r.deck);
            for (auto& d : r.D[k]) rd(d);
            // (The deck's ends are the contacts: the same points, so the fields agree there.)
            r.D[k].front() = r.side[0].P[k]; r.D[k].back() = r.side[1].P[k];
        }
        int n = r.stations;
        r.T.resize(n);
        for (int k = 0; k < n; k++) r.T[k] = norm(r.M[std::min(k + 1, n - 1)] - r.M[std::max(k - 1, 0)]);
        for (int s = 0; s < 2; s++)
        {
            Side& sd = r.side[s];
            const std::vector<V3>& nn = s == 0 ? nL : nR; const std::vector<V3>& oo = s == 0 ? oL : oR;
            sd.e.resize(n - 1); sd.b.resize(n); sd.n.resize(n); sd.o = oo; sd.flip.resize(n - 1); sd.wmax.resize(n);
            for (int i = 0; i + 1 < n; i++) sd.e[i] = norm(sd.P[i + 1] - sd.P[i]);
            for (int i = 0; i < n; i++)
            {
                sd.b[i] = i == 0 ? sd.e[0] : i == n - 1 ? sd.e[n - 2] : norm(sd.e[i - 1] + sd.e[i]);
                sd.n[i] = norm(nn[i] - sd.b[i] * dot(nn[i], sd.b[i]));
                // How far the ground lies under (+) or over (-) the edge: a bridge or a tunnel takes no shoulder.
                double c = sd.P[i].y - H(sd.P[i].x, sd.P[i].z);
                sd.wmax[i] = c >= 0 ? 1 - smoothstep(FillFrom, FillTo, c) : 1 - smoothstep(CutFrom, CutTo, -c);
            }
            for (int i = 0; i + 1 < n; i++)
            {
                V3 nm = lerp(sd.n[i], sd.n[i + 1], 0.5);
                V3 N = norm(nm - sd.e[i] * dot(nm, sd.e[i]));
                sd.flip[i] = dot(cross(sd.e[i], N), oo[i] + oo[i + 1]) >= 0 ? 1 : -1;
            }
        }
        int id = (int)runs.size();
        runs.push_back(std::move(r));
        const Run& q = runs.back();
        for (int i = 0; i + 1 < n; i++)
        {
            double grow = 1.6 * Reach + Shoulder;
            addRef(id, 0, i, q.side[0].P[i], q.side[0].P[i + 1], grow + q.width[i]);
            addRef(id, 1, i, q.side[1].P[i], q.side[1].P[i + 1], grow + q.width[i]);
            addRef(id, 2, i, q.M[i], q.M[i + 1], grow + q.width[i]);
        }
    }
    return true;
}

int main(int argc, char** argv)
{
    if (argc < 3) { std::cout << "usage: conform <patch.txt> <out folder> [facet distance] [facet size] [edge size]\n"; return 1; }
    std::string out = argv[2];
    bool slice = argc > 3 && (std::string(argv[3]) == "slice" || std::string(argv[3]) == "check");
    double facetDistance = argc > 3 && !slice ? atof(argv[3]) : 0.3, facetSize = argc > 4 && !slice ? atof(argv[4]) : 30, edgeSize = argc > 5 && !slice ? atof(argv[5]) : 4;
    bool collapse = !(argc > 6 && std::string(argv[6]) == "raw");
    if (!load(argv[1])) { std::cout << "cannot read " << argv[1] << "\n"; return 1; }

    // The patch's heights: under everything, over everything.
    double lo = 1e300, hi = -1e300;
    for (double h : gh) { lo = std::min(lo, h); hi = std::max(hi, h); }
    for (auto& r : runs) for (int s = 0; s < 2; s++) for (auto& p : r.side[s].P) { lo = std::min(lo, p.y); hi = std::max(hi, p.y); }
    bottomY = lo - 12; topY = hi + 30;
    std::cout << runs.size() << " runs, " << refs.size() << " segments; heights " << lo << " to " << hi << "\n";

    if (argc > 4 && std::string(argv[3]) == "check")
    {
        // A land mesh (OBJ) against the roads' free spaces: how deep its triangles reach into them (10 points each).
        std::ifstream in(argv[4]); std::string tag; std::vector<V3> vs; std::string line;
        int tris = 0, in5 = 0, in25 = 0, low = 0; double worst = 0, worstLow = 0; V3 worstAt;
        while (std::getline(in, line))
        {
            std::istringstream ls(line); ls >> tag;
            if (tag == "v") { V3 v; ls >> v.x >> v.y >> v.z; vs.push_back(v); }
            else if (tag == "f")
            {
                int a, b, c; ls >> a >> b >> c; tris++;
                double deep = 0, deepLow = 0; V3 at;
                for (int i = 0; i <= 3; i++) for (int j = 0; i + j <= 3; j++)
                {
                    double u = i / 3.0, v = j / 3.0;
                    V3 p = vs[a - 1] * (1 - u - v) + vs[b - 1] * u + vs[c - 1] * v;
                    Sample sm = field(p);
                    double room = sm.room;
                    if (-room > deep) { deep = -room; at = p; }
                    if (sm.over < 3 && -room > deepLow) deepLow = -room;
                }
                if (deep > 0.05) in5++;
                if (deep > 0.25) in25++;
                if (deep > worst) { worst = deep; worstAt = at; }
                if (deepLow > 0.05) low++;
                worstLow = std::max(worstLow, deepLow);
            }
        }
        std::cout << argv[4] << ": " << tris << " triangles; reaching into a road's free space by more than 5 cm: " << in5 << ", more than 25 cm: " << in25 << "; deepest " << worst << " m at (" << worstAt.x << ", " << worstAt.y << ", " << worstAt.z << "); within 3 m over a deck: " << low << " triangles by more than 5 cm, deepest " << worstLow << " m\n";
        return 0;
    }
    if (argc > 3 && std::string(argv[3]) == "slice")
    {
        // Debug: the field in an upright plane through a point, along a plan direction: slice x y z dx dz half h0 h1.
        // One byte per 0.1 m: 0 air, 1 land, 2 free space where land would be, 3 free space in the air.
        V3 o{ atof(argv[4]), atof(argv[5]), atof(argv[6]) }; V3 d = norm({ atof(argv[7]), 0, atof(argv[8]) });
        double half = atof(argv[9]), h0 = atof(argv[10]), h1 = atof(argv[11]);
        int w = (int)(2 * half / 0.1), h = (int)((h1 - h0) / 0.1);
        std::ofstream o2(out + "/slice.pgm", std::ios::binary);
        o2 << "P5 " << w << " " << h << " 255\n";
        for (int j = h - 1; j >= 0; j--)
            for (int i = 0; i < w; i++)
            {
                V3 p = o + d * (-half + i * 0.1); p.y = o.y + h0 + j * 0.1;
                Sample sm = field(p);
                o2.put((char)(sm.room < 0 ? (sm.land < 0 ? 2 : 3) : sm.F < 0 ? 1 : 0));
            }
        return 0;
    }
    // The roads' edges as protected curves: each straight piece between two ring vertices on its own (its ends become
    // corners: mesh vertices), where the land's surface runs through it and it lies inside the patch.
    const double inset = 0.75;
    auto inside = [&](const V3& p) { return p.x > bx0 + inset && p.x < bx1 - inset && p.z > bz0 + inset && p.z < bz1 - inset; };
    auto onSurface = [&](const Side& sd, int i, double t)
    {
        V3 p = lerp(sd.P[i], sd.P[i + 1], t), e = sd.e[i];
        V3 n = lerp(sd.n[i], sd.n[i + 1], t), N = norm(n - e * dot(n, e)), O = cross(e, N);
        int in = 0, outN = 0;
        for (int a = 0; a < 12; a++)
        {
            double ang = a * 6.283185307179586 / 12;
            (field(p + (N * std::sin(ang) + O * std::cos(ang)) * 0.02).F < 0 ? in : outN)++;
        }
        return in > 0 && outN > 0;
    };
    std::vector<std::vector<Point>> features;
    std::vector<V3> contacts;
    int piecesAll = 0;
    int byUp[2][4] = { { 0, 0, 0, 0 }, { 0, 0, 0, 0 } };   // by how the road stands there: upright, banked, on its side, upside down
    auto upClass = [](double y) { return y > 0.7 ? 0 : y > 0.3 ? 1 : y > -0.3 ? 2 : 3; };
    for (auto& r : runs)
        for (int s = 0; s < 2; s++)
        {
            const Side& sd = r.side[s];
            for (int i = 0; i + 1 < r.stations; i++)
            {
                if (!inside(sd.P[i]) || !inside(sd.P[i + 1])) continue;
                piecesAll++;
                int cls = upClass(0.5 * (sd.n[i].y + sd.n[i + 1].y));
                byUp[0][cls]++;
                if (!onSurface(sd, i, 0) || !onSurface(sd, i, 0.5) || !onSurface(sd, i, 1)) continue;
                features.push_back({ Point(sd.P[i].x, sd.P[i].y, sd.P[i].z), Point(sd.P[i + 1].x, sd.P[i + 1].y, sd.P[i + 1].z) });
                contacts.push_back(sd.P[i]); contacts.push_back(sd.P[i + 1]);
                byUp[1][cls]++;
            }
        }
    std::cout << "road edge pieces in the patch: " << piecesAll << ", with land on them (protected): " << features.size() << "\n";
    std::cout << "  by the road's up there (pieces / protected): upright " << byUp[0][0] << " / " << byUp[1][0] << ", banked (up.y 0.3-0.7) " << byUp[0][1] << " / " << byUp[1][1]
              << ", on its side (-0.3-0.3) " << byUp[0][2] << " / " << byUp[1][2] << ", upside down " << byUp[0][3] << " / " << byUp[1][3] << "\n";

    auto clock = std::chrono::steady_clock::now();
    K::Iso_cuboid_3 bounds(Point(bx0 - 2, bottomY - 2, bz0 - 2), Point(bx1 + 2, topY, bz1 + 2));
    Mesh_domain domain = Mesh_domain::create_implicit_mesh_domain(implicit, bounds, params::relative_error_bound(1e-8));
    domain.add_features(features.begin(), features.end());
    Mesh_criteria criteria(params::edge_size(edgeSize).facet_angle(25).facet_size(facetSize).facet_distance(facetDistance).cell_radius_edge_ratio(3).cell_size(60));
    // (CONFORM_MANIFOLD=1: the mesher also refines until no edge is shared by more than two facets.)
    bool manifold = std::getenv("CONFORM_MANIFOLD") && std::string(std::getenv("CONFORM_MANIFOLD")) == "1";
    C3t3 c3t3 = manifold ? CGAL::make_mesh_3<C3t3>(domain, criteria, params::surface_only(), params::manifold())
                         : CGAL::make_mesh_3<C3t3>(domain, criteria, params::surface_only());
    double seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - clock).count();
    std::cout << "meshed in " << seconds << " s: " << c3t3.number_of_facets_in_complex() << " surface triangles; " << evals << " field evaluations\n";

    // The surface's triangles, facing out of the land; sorted into the land one sees, the land hidden right under a
    // road's surface, and the patch's own walls and floor.
    const Tr& tr = c3t3.triangulation();
    std::map<Tr::Vertex_handle, int> index;
    std::vector<V3> pos; std::vector<int> dim;
    std::vector<std::array<int, 3>> all;
    for (auto fit = c3t3.facets_in_complex_begin(); fit != c3t3.facets_in_complex_end(); ++fit)
    {
        std::array<int, 3> t;
        for (int j = 0; j < 3; j++)
        {
            auto vh = fit->first->vertex(Tr::vertex_triple_index(fit->second, j));
            auto found = index.find(vh);
            if (found == index.end())
            {
                auto wp = tr.point(vh);
                found = index.emplace(vh, (int)pos.size()).first;
                pos.push_back({ CGAL::to_double(wp.x()), CGAL::to_double(wp.y()), CGAL::to_double(wp.z()) });
                dim.push_back(vh->in_dimension());
            }
            t[j] = found->second;
        }
        V3 a = pos[t[0]], b = pos[t[1]], c = pos[t[2]], mid = (a + b + c) * (1.0 / 3), n = norm(cross(b - a, c - a));
        if (field(mid + n * 0.05).F < field(mid - n * 0.05).F) std::swap(t[1], t[2]);
        all.push_back(t);
    }

    // The mesher covers each protected piece with several small balls: besides the ring vertices at its ends it puts
    // a few vertices on the straight line between them. Those are taken out again: each slides along its own line
    // onto the nearer ring vertex (the land's border does not move at all), unless a triangle would turn over.
    int extraBefore = 0, extraLeft = 0;
    if (collapse)
    {
        std::vector<std::vector<int>> trisOf(pos.size());
        for (int t = 0; t < (int)all.size(); t++) for (int j = 0; j < 3; j++) trisOf[all[t][j]].push_back(t);
        std::vector<char> dead(all.size(), 0);
        std::map<std::array<long long, 3>, int> cornerAt;
        auto key = [](const V3& p) { return std::array<long long, 3>{ (long long)std::llround(p.x * 1e6), (long long)std::llround(p.y * 1e6), (long long)std::llround(p.z * 1e6) }; };
        for (int v = 0; v < (int)pos.size(); v++) if (dim[v] == 0) cornerAt[key(pos[v])] = v;
        struct Move { int v, to, other; double d; };
        std::vector<Move> moves;
        for (int v = 0; v < (int)pos.size(); v++)
        {
            if (dim[v] != 1) continue;
            extraBefore++;
            for (auto& f : features)
            {
                V3 A{ f[0].x(), f[0].y(), f[0].z() }, B{ f[1].x(), f[1].y(), f[1].z() }, ab = B - A;
                double s = dot(pos[v] - A, ab) / dot(ab, ab);
                if (s < 0 || s > 1 || len(pos[v] - (A + ab * s)) > 1e-6) continue;
                auto ia = cornerAt.find(key(A)), ib = cornerAt.find(key(B));
                if (ia == cornerAt.end() || ib == cornerAt.end()) break;
                moves.push_back(s < 0.5 ? Move{ v, ia->second, ib->second, s * len(ab) } : Move{ v, ib->second, ia->second, (1 - s) * len(ab) });
                break;
            }
        }
        std::sort(moves.begin(), moves.end(), [](const Move& a, const Move& b) { return a.d < b.d; });
        auto tryMove = [&](int v, int to)
        {
            for (int t : trisOf[v])
            {
                if (dead[t]) continue;
                auto tri = all[t];
                if (tri[0] == to || tri[1] == to || tri[2] == to) continue;   // it closes up
                V3 n0 = cross(pos[tri[1]] - pos[tri[0]], pos[tri[2]] - pos[tri[0]]);
                for (int j = 0; j < 3; j++) if (tri[j] == v) tri[j] = to;
                V3 n1 = cross(pos[tri[1]] - pos[tri[0]], pos[tri[2]] - pos[tri[0]]);
                if (len(n1) < 1e-9 || dot(norm(n0), norm(n1)) < 0.5) return false;
            }
            for (int t : trisOf[v])
            {
                if (dead[t]) continue;
                auto& tri = all[t];
                if (tri[0] == to || tri[1] == to || tri[2] == to) { dead[t] = 1; continue; }
                for (int j = 0; j < 3; j++) if (tri[j] == v) tri[j] = to;
                trisOf[to].push_back(t);
            }
            trisOf[v].clear();
            return true;
        };
        for (auto& m : moves) if (!tryMove(m.v, m.to) && !tryMove(m.v, m.other)) extraLeft++;
        std::vector<std::array<int, 3>> kept;
        for (int t = 0; t < (int)all.size(); t++) if (!dead[t]) kept.push_back(all[t]);
        all.swap(kept);
    }

    // Sorted into the land one sees, the land hidden right under a road's surface, and the patch's own walls and floor.
    std::vector<std::array<int, 3>> landT, hiddenT, wallT;
    for (auto& t : all)
    {
        V3 a = pos[t[0]], b = pos[t[1]], c = pos[t[2]], mid = (a + b + c) * (1.0 / 3);
        double edge = std::min({ mid.x - bx0, bx1 - mid.x, mid.z - bz0, bz1 - mid.z, mid.y - bottomY });
        if (edge < 1e-3) wallT.push_back(t);
        // (Hidden: in a road's slab, between its edges: its middle no further over the deck than a facet may lie off
        // the surface, its corners in the slab or on the road's edge.)
        else if (onDeck(mid, facetDistance + 0.05) && onDeck(a, 0.03, 1e-6) && onDeck(b, 0.03, 1e-6) && onDeck(c, 0.03, 1e-6)) hiddenT.push_back(t);
        else landT.push_back(t);
    }
    if (collapse) std::cout << "vertices between ring vertices on the protected pieces: " << extraBefore << ", left after sliding them onto the ring vertices: " << extraLeft << "\n";

    {
        int d[4] = { 0, 0, 0, 0 };
        for (int x : dim) d[std::clamp(x, 0, 3)]++;
        std::cout << "surface vertices: " << pos.size() << " (" << d[0] << " corners, " << d[1] << " more on the protected curves, " << d[2] << " on the surface)\n";
    }
    auto writeObj = [&](const std::string& name, const std::vector<std::array<int, 3>>& tris)
    {
        std::ofstream o(out + "/" + name);
        o.precision(9);
        for (auto& p : pos) o << "v " << p.x << " " << p.y << " " << p.z << "\n";
        for (auto& t : tris) o << "f " << t[0] + 1 << " " << t[1] + 1 << " " << t[2] + 1 << "\n";
    };
    writeObj("land.obj", landT); writeObj("hidden.obj", hiddenT); writeObj("walls.obj", wallT);
    {
        // The roads' driving surfaces, for the picture.
        std::ofstream o(out + "/road.obj");
        o.precision(9);
        int base = 1;
        for (auto& r : runs)
        {
            for (int k = 0; k < r.stations; k++) for (auto& d : r.D[k]) o << "v " << d.x << " " << d.y << " " << d.z << "\n";
            for (int k = 0; k + 1 < r.stations; k++)
                for (int j = 0; j + 1 < r.deck; j++)
                {
                    int a = base + k * r.deck + j, b = a + 1, c = a + r.deck, d = c + 1;
                    o << "f " << a << " " << c << " " << b << "\nf " << b << " " << c << " " << d << "\n";
                }
            base += r.stations * r.deck;
        }
    }

    // ---- What the spike is for: the numbers. Only the patch's inside counts (its rim is cut by the box). ----
    const double rim = 6;
    auto counted = [&](const V3& p) { return p.x > bx0 + rim && p.x < bx1 - rim && p.z > bz0 + rim && p.z < bz1 - rim; };
    int tris = 0, sliver = 0, tiny = 0; int angle[4] = { 0, 0, 0, 0 };
    std::map<std::pair<int, int>, int> use;
    for (auto& t : landT)
    {
        V3 a = pos[t[0]], b = pos[t[1]], c = pos[t[2]];
        for (int j = 0; j < 3; j++) { int u = t[j], v = t[(j + 1) % 3]; use[{ std::min(u, v), std::max(u, v) }]++; }
        if (!counted((a + b + c) * (1.0 / 3))) continue;
        tris++;
        double area = len(cross(b - a, c - a)) / 2;
        double q = 4 * std::sqrt(3.0) * area / (dot(b - a, b - a) + dot(c - b, c - b) + dot(a - c, a - c));
        if (q < 0.1) sliver++;
        if (area < 0.05) tiny++;
        double least = 180;
        V3 pts[3] = { a, b, c };
        for (int j = 0; j < 3; j++)
        {
            V3 e1 = norm(pts[(j + 1) % 3] - pts[j]), e2 = norm(pts[(j + 2) % 3] - pts[j]);
            least = std::min(least, std::acos(std::clamp(dot(e1, e2), -1.0, 1.0)) * 180 / 3.141592653589793);
        }
        angle[least < 5 ? 0 : least < 15 ? 1 : least < 25 ? 2 : 3]++;
    }
    // The land's open edges: along a road's edge (both ends on a protected curve), or loose.
    auto nearContact = [&](const V3& p) { for (auto& c : contacts) if (len(p - c) < 1e-6) return true; return false; };
    int seamEdges = 0, looseEdges = 0, over = 0, underDeck = 0; double seamLength = 0, looseLength = 0, underDeckLength = 0;
    std::map<int, bool> seamVertex;
    for (auto& [key, n] : use)
    {
        V3 a = pos[key.first], b = pos[key.second];
        if (!counted((a + b) * 0.5)) continue;
        if (n > 2) { over++; std::cout << "  edge shared by " << n << ": (" << a.x << ", " << a.y << ", " << a.z << ") to (" << b.x << ", " << b.y << ", " << b.z << "), vertex kinds " << dim[key.first] << " " << dim[key.second] << "\n"; continue; }
        if (n != 1) continue;
        if (dim[key.first] <= 1 && dim[key.second] <= 1) { seamEdges++; seamLength += len(b - a); seamVertex[key.first] = true; seamVertex[key.second] = true; }
        else if (deckInset((a + b) * 0.5, 1.0) > 0.3) { underDeck++; underDeckLength += len(b - a); }
        else { looseEdges++; looseLength += len(b - a); std::cout << "  loose open edge: (" << a.x << ", " << a.y << ", " << a.z << ") to (" << b.x << ", " << b.y << ", " << b.z << ")\n"; }
    }
    int onRing = 0;
    for (auto& [v, _] : seamVertex) if (nearContact(pos[v])) onRing++;
    int featureInside = 0;
    for (auto& f : features) { V3 m{ (f[0].x() + f[1].x()) / 2, (f[0].y() + f[1].y()) / 2, (f[0].z() + f[1].z()) / 2 }; if (counted(m)) featureInside++; }

    std::cout << "\n== inside the patch (" << rim << " m in from its rim) ==\n";
    std::cout << "land triangles: " << tris << " (hidden under the roads and left out: " << hiddenT.size() << ", patch walls: " << wallT.size() << ")\n";
    std::cout << "slivers (quality under 0.1): " << sliver << "; under 0.05 m2: " << tiny << "\n";
    std::cout << "smallest angle: under 5 deg " << angle[0] << ", 5-15 " << angle[1] << ", 15-25 " << angle[2] << ", over 25 " << angle[3] << "\n";
    std::cout << "open edges along the roads: " << seamEdges << " (" << seamLength << " m) for " << featureInside << " protected road edge pieces\n";
    std::cout << "their vertices: " << seamVertex.size() << ", of them exactly a road ring vertex: " << onRing << "\n";
    std::cout << "open edges under a road's deck (where the land sinks away under the road): " << underDeck << " (" << underDeckLength << " m)\n";
    std::cout << "open edges elsewhere (loose): " << looseEdges << " (" << looseLength << " m); edges shared by 3+: " << over << "\n";
    return 0;
}
