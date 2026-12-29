# ConformSpike

**The app has its own version of this now** (`src/TmSpline.Core/Geometry/ConformingTerrain.cs`, with the mesher as
`conform.dll` from `deploy/conform/conform.cpp`). Its land field is a later one than this spike's (the ground shifted
to pass through the road edges, the roads' free space swept from their cross-sections, open cuts); what
`mesher/main.cpp` and `Export --patch` compute here is the first version and is kept only for the record. Still of
use: `Export --scan` and `render.py` / `slice.py`.

A spike, not part of the app: land that is meshed *to* the roads' edges instead of being cut by them.
The land is one implicit field (ground heights, blended onto each road's own surface near it, the roads' free
space taken out). CGAL's Mesh_3 meshes its surface with every road edge piece (ring vertex to ring vertex)
as a protected curve, so the land's border is made of the road's own vertices. No boolean, no seam repair.

## Parts

- `Export/` (C#, uses TmSpline.Core): `--scan map.json` lists the tracks' course; `--patch map.json x0 z0 x1 z1 out.txt`
  writes the ground and the roads' stations of a box; `--simplify in.obj out.obj error x0 z0 x1 z1 [flip degrees]`
  runs the app's own MeshSimplifier on the result.
- `mesher/main.cpp` (C++17, CGAL 6.2.1): `conform patch.txt outfolder [facet distance] [facet size] [edge size] [raw]`
  writes `land.obj`, `hidden.obj` (land in the roads' slab), `walls.obj` (the box's own faces), `road.obj` and prints
  the numbers. `slice ...` draws the field in an upright plane, `check land.obj` measures how far a land mesh reaches
  into the roads' free space.
- `render.py`, `slice.py` (numpy only): pictures of OBJ files and of a slice.

## Build

`mesher/build.cmd` needs the VS 2022 build tools and, next to the repository's parent folder, `cgal-deps/` with
`CGAL-6.2.1/`, `boost_1_88_0/` (headers) and `eigen-3.4.0/`. CGAL's Mesh_3 is GPL-3.0-or-later.

## Try it

    .\run.ps1 -Map ..\..\artifacts\chill-drive.track.json -Scan
    .\run.ps1 -Map ..\..\artifacts\chill-drive.track.json -X0 60 -Z0 -100 -X1 170 -Z1 10 -Name loopfoot -Open

The first lists where the tracks run, the second meshes that box into `artifacts/conform/loopfoot` and opens the
land and the roads in Blender. See the head of `run.ps1` for `-Simplify` and `-Tolerance`.

## Run by hand (the patch the first numbers were taken on)

    dotnet run --project tools/ConformSpike/Export -c Release -- --patch artifacts/splice-bool.track.json -350 140 -240 250 artifacts/conform/patch.txt
    tools\ConformSpike\mesher\build\conform.exe artifacts/conform/patch.txt artifacts/conform
    dotnet run --project tools/ConformSpike/Export -c Release -- --simplify artifacts/conform/land.obj artifacts/conform/land-simplified.obj 0.25 -344 146 -246 244 12

`CONFORM_MANIFOLD=1` in the environment makes the mesher refine until no edge is shared by more than two facets
(it took out the two pinched edges of the wall ride patch at no cost in time; it should simply be on).

## Other patches tried (artifacts/chill-drive.track.json)

Loop foot (60 -100 170 10), wall ride through two hills with a road under it (-60 -80 70 20), a banked bridge
(395 -450 505 -340), a corkscrew's take-off (220 -230 330 -120), and the loop foot's patch with the ground raised
by 130 m so the whole loop runs in a tunnel. All: no slivers, one border edge per protected piece.

## What it leaves out

Curbs, the terrain's brush edits, pits, the fills' profiles of the app (the land's shape near a road is this
spike's own blend), the map's rim (the box is simply cut), more than one thread.
