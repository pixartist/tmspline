# ConformSpike: one patch of a map from start to end: export, mesh, simplify, and (with -Open) show it in Blender.
#
#   .\run.ps1 -Map ..\..\artifacts\chill-drive.track.json -Scan
#       lists each track's course (distance, position, bank, ground under it) to pick a box from.
#   .\run.ps1 -Map ..\..\artifacts\chill-drive.track.json -X0 60 -Z0 -100 -X1 170 -Z1 10 -Name loopfoot -Open
#       meshes the box (x0 z0 to x1 z1, in metres; about 100 m a side takes some seconds) into artifacts\conform\<Name>.
#
# -Simplify: how far the app's simplifier may move the surface afterwards, metres (0: leave the mesher's output).
# -Tolerance: how far the mesher's triangles may lie off the land's surface, metres.
param(
    [Parameter(Mandatory = $true)][string]$Map,
    [switch]$Scan,
    [double]$X0, [double]$Z0, [double]$X1, [double]$Z1,
    [string]$Name = 'try',
    [double]$Simplify = 0.25,
    [double]$Tolerance = 0.3,
    [switch]$Open
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$map = (Resolve-Path $Map).Path
$export = Join-Path $PSScriptRoot 'Export\bin\Release\net8.0\ConformExport.dll'
$mesher = Join-Path $PSScriptRoot 'mesher\build\conform.exe'

if (-not (Test-Path $export)) {
    dotnet build (Join-Path $PSScriptRoot 'Export') -c Release -v q | Out-Host
    if (-not (Test-Path $export)) { throw 'The exporter did not build.' }
}
if ($Scan) { dotnet $export --scan $map; return }

if ($X1 -le $X0 -or $Z1 -le $Z0) { throw 'Give the box: -X0 -Z0 -X1 -Z1 (x1 over x0, z1 over z0). -Scan lists where the tracks run.' }
if (-not (Test-Path $mesher)) {
    cmd /c "`"$(Join-Path $PSScriptRoot 'mesher\build.cmd')`"" | Out-Host
    if (-not (Test-Path $mesher)) { throw 'The mesher did not build (it needs the VS 2022 build tools and cgal-deps, see README.md).' }
}

$out = Join-Path $root "artifacts\conform\$Name"
New-Item -ItemType Directory -Force $out | Out-Null
$patch = Join-Path $out 'patch.txt'

dotnet $export --patch $map $X0 $Z0 $X1 $Z1 $patch
if ($LASTEXITCODE -ne 0) { throw 'The export failed.' }

$env:CONFORM_MANIFOLD = '1'
& $mesher $patch $out $Tolerance
if ($LASTEXITCODE -ne 0) { throw 'The mesher failed.' }

$land = Join-Path $out 'land.obj'
if ($Simplify -gt 0) {
    $simple = Join-Path $out 'land-simplified.obj'
    ''
    "== simplified with the app's MeshSimplifier (numbers 6 m in from the rim) =="
    dotnet $export --simplify $land $simple $Simplify ($X0 + 6) ($Z0 + 6) ($X1 - 6) ($Z1 - 6) 12
    if ($LASTEXITCODE -ne 0) { throw 'The simplifier failed.' }
    ''
    '== the simplified land against the free space =='
    & $mesher $patch $out check $simple | Select-Object -Last 1
    $land = $simple
}

''
"Files in $out"
"  $(Split-Path $land -Leaf)  the land        road.obj  the roads' driving surfaces"
'  land.obj  the land as meshed   hidden.obj  land inside the roads'' slab (left out)   walls.obj  the box''s own cut faces'

if ($Open) {
    $blender = Get-ChildItem 'C:\Program Files\Blender Foundation' -Filter blender.exe -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
    if (-not $blender) { 'Blender was not found: open the OBJ files in any 3D viewer.'; return }
    # (Blender turns the OBJ's y-up into its own z-up on import. Wireframe over the solid view, far clipping for a map's size.)
    $script = Join-Path $out 'open.py'
    @"
import bpy
for o in list(bpy.data.objects): bpy.data.objects.remove(o)
def add(path, name, color):
    bpy.ops.wm.obj_import(filepath=path)
    o = bpy.context.selected_objects[0]; o.name = name
    m = bpy.data.materials.new(name); m.diffuse_color = color; o.data.materials.clear(); o.data.materials.append(m)
    return o
add(r'$land', 'land', (0.35, 0.6, 0.25, 1))
add(r'$(Join-Path $out 'road.obj')', 'road', (0.5, 0.5, 0.55, 1))
def view():
    for w in bpy.context.window_manager.windows:
        for a in w.screen.areas:
            if a.type != 'VIEW_3D': continue
            s = a.spaces[0]; s.clip_end = 20000; s.overlay.show_wireframes = True; s.shading.color_type = 'MATERIAL'
            r = next(r for r in a.regions if r.type == 'WINDOW')
            with bpy.context.temp_override(window=w, area=a, region=r):
                bpy.ops.object.select_all(action='SELECT'); bpy.ops.view3d.view_selected()
    return None
bpy.app.timers.register(view, first_interval=0.5)
"@ | Set-Content -Encoding utf8 $script
    Start-Process $blender.FullName -ArgumentList '--python', "`"$script`""
}
