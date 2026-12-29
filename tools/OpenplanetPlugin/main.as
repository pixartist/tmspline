// TMSpline: the game side of the TMSpline track builder (https://github.com/pixartist/tmspline).
// It talks to the TMSpline desktop app running on the same PC.
//
// - Live update (Live.as): when TMSpline exports a map to the game, offers to reload it in the map editor. The open
//   map is saved first, and the app merges the new export into it, so what was built in the game's editor stays.
// - Block library (Library.as): copies the game's block definitions, meshes and textures to OpenplanetNext/Extract,
//   where the app converts them into its block preview; the same for the models of the game's items the app can place.
//   On request only (TMSpline menu), and nothing leaves the PC.
// - Camera unlock (Camera.as): lets the map editor's camera leave the grid, for tracks built outside it.
// - Drive line (Drive.as): while driving, sends the car's path (position, orientation, speed) to the app, whose editor
//   shows it live.
//
// What the plugin touches:
// - Network: only the address in the setting below (the app's local server, http://localhost:5080 by default).
// - Game state read: the viewed car's position, orientation and speed while driving (drive line; setting "Send drive line");
//   the game's catalogue of items (which model file an item uses and how the game snaps it while placing: grid, pivots,
//   magnets; block library only, which loads those items).
// - Files read: maps in Maps/TMSpline (opened in the editor); game files by path (block library only).
// - Files written: the map open in the editor (saved before a live update); OpenplanetNext/Extract (block library).
// - Game memory: the editor camera's position limits are widened (Camera.as; setting "Unlock camera", on by default).

[Setting name="TMSpline server" description="Address of the TMSpline desktop app's local server (http://localhost:5080 unless you changed its port)."]
string S_Server = "http://localhost:5080";

void Main()
{
    startnew(CameraLoop);
    startnew(DriveLoop);
    LiveLoop();
}

void Render()
{
    RenderLive();
    RenderLibrary();
}

void RenderMenu()
{
    if (UI::BeginMenu("TMSpline")) {
        RenderLiveMenu();
        UI::Separator();
        RenderLibraryMenu();
        UI::Separator();
        RenderDriveMenu();
        UI::EndMenu();
    }
}
