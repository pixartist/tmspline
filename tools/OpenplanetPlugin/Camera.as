// Camera unlock: lets the map editor's camera leave the 48x48 grid and go higher than usual. TMSpline tracks may run
// up to 2 km outside the grid and 8 km high (the game keeps and drives them there), and the editor's camera would stop
// at the edge and at its own ceiling.
//
// The editor's orbital camera keeps its position limits right after its targeted position: the lowest and highest
// X/Z (two vec2) and the height range (a vec2). We widen them once per editor session. Approach and offsets from
// Editor++ by XertroV (https://github.com/XertroV/tm-editor-plus-plus, released under the Unlicense).

[Setting category="Editor camera" name="Unlock camera" description="Let the map editor's camera move outside the map grid and higher than usual, e.g. to tracks built outside the grid."]
bool S_UnlockCamera = true;

// Offsets from m_TargetedPosition (vec3) to the camera's limits.
const uint16 CAMERA_MIN_XZ = 0x18;
const uint16 CAMERA_MAX_XZ = 0x20;
const uint16 CAMERA_HEIGHT_RANGE = 0x28;
// How low and how high the camera's target may go, meters (TMSpline's roads go up to 8000 m; with room above).
const float CAMERA_BOTTOM = -100;
const float CAMERA_TOP = 100000;

void CameraLoop()
{
    // Where m_TargetedPosition sits in the camera, from Openplanet's reflection (so a game update moving it is followed).
    auto type = Reflection::GetType("CGameControlCameraEditorOrbital");
    if (type is null) { warn("Camera unlock not available: camera type not found"); return; }
    auto member = type.GetMember("m_TargetedPosition");
    if (member is null || member.Offset == 0xFFFF) { warn("Camera unlock not available: camera position not found"); return; }
    uint16 target = member.Offset;

    while (true) {
        if (S_UnlockCamera) UnlockEditorCamera(target);
        sleep(500);
    }
}

void UnlockEditorCamera(uint16 target)
{
    auto editor = cast<CGameCtnEditorFree>(GetApp().Editor);
    if (editor is null || editor.OrbitalCameraControl is null) return;
    auto camera = editor.OrbitalCameraControl;
    // Already widened in this editor session (the height too: an older version of the plugin stopped at 4000 m).
    if (Dev::GetOffsetVec2(camera, target + CAMERA_MIN_XZ).x <= -1000000
        && Dev::GetOffsetVec2(camera, target + CAMERA_HEIGHT_RANGE).y >= CAMERA_TOP) return;
    Dev::SetOffset(camera, target + CAMERA_MIN_XZ, vec2(-90000000));
    Dev::SetOffset(camera, target + CAMERA_MAX_XZ, vec2(90000000));
    Dev::SetOffset(camera, target + CAMERA_HEIGHT_RANGE, vec2(CAMERA_BOTTOM, CAMERA_TOP));
    trace("Editor camera unlocked");
}
