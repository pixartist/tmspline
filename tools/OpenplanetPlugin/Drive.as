// Drive line: sends the car's path to the TMSpline app while driving (a map, or testing one in the editor), so the
// TMSpline editor can show the line driven, with the car's orientation along it, live.
// About 20 samples a second (race time, position, forward and up vectors, speed), sent in small batches a few times a
// second to the app's local server (POST /api/game/drive). A new run starts with each start, restart and reset;
// respawning at a checkpoint continues the run.

[Setting category="Drive line" name="Send drive line" description="While driving, send the car's path to the TMSpline app, which shows it in its editor."]
bool S_DriveLine = true;

[Setting category="Drive line" name="Samples per second" min=5 max=60 description="How often the car's position and orientation are recorded."]
int S_DriveRate = 20;

// Changes each time the plugin starts, so the app tells our run numbers from the previous plugin session's.
string g_driveSession = "";
int g_driveRun = 0;
int g_driveStartTime = -1;          // the player's StartTime of the current run (changes with each start and reset)
uint64 g_driveRunStart = 0;         // Time::Now when the run started (the samples' times count from here)
uint64 g_driveLastSample = 0;
uint64 g_driveLastSeen = 0;         // when the car was last seen (gone for a while: the next one is a new run)
vec3 g_driveLastPos;
vec3 g_driveFramePos;              // the car's position in the previous frame
int g_driveSamples = 0;             // in the current run

string g_drivePending = "";         // samples not yet sent, as JSON numbers ("1,2,3,...")
int g_drivePendingRun = 0;
int g_drivePendingCount = 0;
string g_driveMap = "";
string g_driveMapSize = "";
bool g_driveServerDown = false;

const int DRIVE_MAX_PENDING = 6000; // samples kept while the app cannot be reached

void DriveLoop()
{
    g_driveSession = "" + Time::Stamp + "-" + Math::Rand(0, 1000000000);
    startnew(DriveSendLoop);
    while (true) {
        if (S_DriveLine) DriveSample();
        yield();
    }
}

void DriveSample()
{
    auto app = cast<CTrackMania>(GetApp());
    if (app.CurrentPlayground is null || app.RootMap is null) return;
    auto vis = VehicleState::ViewingPlayerState();
    if (vis is null) return;

    uint64 now = Time::Now;
    // A new run: the player's start time changed (start, restart, reset). Where the start time is not available, when
    // the car was gone for over a second or jumped over 50 m in a frame (back to the start, or a checkpoint).
    int startTime = PlayerStartTime(app);
    vec3 framePos = vis.Position;
    bool newRun = g_driveRun == 0 || (startTime >= 0 && startTime != g_driveStartTime)
        || (startTime < 0 && (now - g_driveLastSeen > 1000 || (framePos - g_driveFramePos).LengthSquared() > 2500));
    g_driveLastSeen = now;
    g_driveFramePos = framePos;
    if (newRun) {
        g_driveRun++;
        g_driveStartTime = startTime;
        g_driveRunStart = now;
        g_driveSamples = 0;
        g_driveLastSample = 0;
        // What the previous run had not sent yet is dropped (a fraction of a second).
        g_drivePending = "";
        g_drivePendingCount = 0;
        g_drivePendingRun = g_driveRun;
        g_driveMap = app.RootMap.MapInfo !is null ? string(app.RootMap.MapInfo.MapUid) : "";
        auto size = app.RootMap.Size;
        g_driveMapSize = "[" + size.x + "," + size.y + "," + size.z + "]";
    }

    int rate = Math::Clamp(S_DriveRate, 5, 60);
    if (g_driveSamples > 0 && now - g_driveLastSample < uint64(1000 / rate)) return;
    vec3 pos = vis.Position;
    // Standing still (countdown, waiting): one sample is enough.
    if (g_driveSamples > 0 && (pos - g_driveLastPos).LengthSquared() < 0.0025) return;
    if (g_drivePendingCount >= DRIVE_MAX_PENDING) return;
    g_driveLastSample = now;
    g_driveLastPos = pos;
    g_driveSamples++;

    vec3 dir = vis.Dir;
    vec3 up = vis.Up;
    float speed = vis.WorldVel.Length() * 3.6f;
    string s = "" + (now - g_driveRunStart)
        + "," + F2(pos.x) + "," + F2(pos.y) + "," + F2(pos.z)
        + "," + F3(dir.x) + "," + F3(dir.y) + "," + F3(dir.z)
        + "," + F3(up.x) + "," + F3(up.y) + "," + F3(up.z)
        + "," + F2(speed);
    g_drivePending += (g_drivePending == "" ? "" : ",") + s;
    g_drivePendingCount++;
}

string F2(float v) { return Text::Format("%.2f", v); }
string F3(float v) { return Text::Format("%.3f", v); }

/// The viewed player's start time (race time 0), or -1 when it is not available.
int PlayerStartTime(CTrackMania@ app)
{
    auto playground = cast<CSmArenaClient>(app.CurrentPlayground);
    if (playground is null || playground.GameTerminals.Length == 0) return -1;
    auto player = cast<CSmPlayer>(playground.GameTerminals[0].GUIPlayer);
    if (player is null) return -1;
    auto api = cast<CSmScriptPlayer>(player.ScriptAPI);
    if (api is null) return -1;
    return api.StartTime;
}

/// Sends what was recorded, a few times a second.
void DriveSendLoop()
{
    while (true) {
        sleep(g_driveServerDown ? 2000 : 150);
        if (g_drivePending == "") continue;
        string samples = g_drivePending;
        int count = g_drivePendingCount;
        int run = g_drivePendingRun;
        g_drivePending = "";
        g_drivePendingCount = 0;

        string body = '{"session":"' + g_driveSession + '","run":' + run + ',"map":' + Json::Write(Json::Value(g_driveMap))
            + ',"mapSize":' + g_driveMapSize + ',"samples":[' + samples + ']}';
        auto req = Net::HttpRequest();
        req.Method = Net::HttpMethod::Post;
        req.Url = S_Server + "/api/game/drive";
        req.Body = body;
        req.Headers["Content-Type"] = "application/json";
        req.Headers["X-TMSpline"] = "1";
        req.Start();
        while (!req.Finished()) yield();
        int code = req.ResponseCode();
        g_driveServerDown = code < 200 || code >= 300;
        // The app was not reachable: keep the samples for the next try (when still the same run).
        if (g_driveServerDown && run == g_drivePendingRun && count + g_drivePendingCount <= DRIVE_MAX_PENDING) {
            g_drivePending = samples + (g_drivePending == "" ? "" : "," + g_drivePending);
            g_drivePendingCount += count;
        }
    }
}

void RenderDriveMenu()
{
    string state = !S_DriveLine ? " \\$888(off)"
        : g_driveServerDown ? " \\$f66(TMSpline app not reachable)"
        : g_driveRun > 0 ? " \\$888(run " + g_driveRun + ", " + g_driveSamples + " samples)" : "";
    if (UI::MenuItem("Send drive line" + state, "", S_DriveLine)) S_DriveLine = !S_DriveLine;
}
