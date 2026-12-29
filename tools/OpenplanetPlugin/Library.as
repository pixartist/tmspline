// Block library: extracts the game files TMSpline's editor needs to show vanilla blocks (meshes, materials, textures,
// icons) into OpenplanetNext/Extract and has the TMSpline app convert them into its block preview.
// One run does everything: the block definitions and prefabs the game knows by name first, then, round by round, the
// files the conversion still misses (the game finds any file by its path, even ones Openplanet has no name for).
// The game's items (pillars, turnstiles, lights ...) are not files of their own: the game's catalogue is asked which
// model file each of the items the app can place uses, and the app is told.
// LOCAL USE ONLY: the files are Nadeo's game data. They stay on this PC; never redistribute them.

/// Folders extracted as a whole before the first conversion (everything in them the game knows by name).
const array<string> LIBRARY_FOLDERS = { "GameData/Stadium/GameCtnBlockInfo", "GameData/Stadium/Media/Prefab" };
const int LIBRARY_MAX_ROUNDS = 10;

bool g_libRunning = false;
string g_libStatus = "";
string g_libError = "";
int g_libDone = 0;      // files handled in the current step (for the progress line)
int g_libTotal = 0;
int g_libExtracted = 0; // files extracted in this run

void BuildLibrary(bool again)
{
    if (g_libRunning) return;
    g_libRunning = true;
    g_libError = "";
    g_libExtracted = 0;
    BuildLibraryRun(again);
    g_libRunning = false;
}

void BuildLibraryAgain() { BuildLibrary(true); }
void BuildLibraryMissing() { BuildLibrary(false); }

void BuildLibraryRun(bool again)
{
    // The app must be running and able to build the library.
    g_libStatus = "Asking the TMSpline app";
    auto check = Net::HttpGet(S_Server + "/api/vanilla/build");
    while (!check.Finished()) yield();
    if (check.ResponseCode() != 200) {
        g_libError = check.ResponseCode() == 404
            ? "This TMSpline app cannot build the block library (update it)."
            : "The TMSpline app is not reachable at " + S_Server + ". Start it, then try again.";
        return;
    }

    // 1. What the game knows by name.
    for (uint i = 0; i < LIBRARY_FOLDERS.Length; i++) {
        g_libStatus = "Extracting " + LIBRARY_FOLDERS[i];
        auto folder = Fids::GetGameFolder(LIBRARY_FOLDERS[i]);
        if (folder is null) { warn("Game folder not found: " + LIBRARY_FOLDERS[i]); continue; }
        array<string> paths;
        CollectFiles(folder, LIBRARY_FOLDERS[i], paths);
        ExtractPaths(paths, again);
    }

    // 2. The items the app can place: which file each one's model is.
    ResolveItems(again);

    // 3. Convert; extract what the conversion misses; again until nothing more can be found.
    for (int round = 1; round <= LIBRARY_MAX_ROUNDS; round++) {
        g_libStatus = "Converting (round " + round + ", takes a while)";
        Json::Value@ result = RunConversion();
        if (result is null) return;
        array<string> missing;
        if (result.HasKey("missing") && result["missing"].GetType() == Json::Type::Array)
            for (uint i = 0; i < result["missing"].Length; i++) missing.InsertLast(string(result["missing"][i]));
        // Paths an item's model may be at, for the items the game's catalogue did not name (most are not in the game).
        array<string> guesses;
        if (result.HasKey("guesses") && result["guesses"].GetType() == Json::Type::Array)
            for (uint i = 0; i < result["guesses"].Length; i++) guesses.InsertLast(string(result["guesses"][i]));
        int blocks = result.HasKey("blocks") ? int(result["blocks"]) : 0;
        int items = result.HasKey("items") ? int(result["items"]) : 0;
        int before = g_libExtracted;
        if (missing.Length > 0) {
            g_libStatus = "Extracting " + missing.Length + " missing files (round " + round + ")";
            ExtractPaths(missing, true);
        }
        if (guesses.Length > 0) {
            g_libStatus = "Looking for item models (round " + round + ")";
            ExtractPaths(guesses, false, true);
        }
        if (g_libExtracted == before) {
            // Nothing new: the rest is not in the game (references to files it does not ship).
            g_libStatus = "Done: " + blocks + " blocks, " + items + " items, " + g_libExtracted + " files extracted"
                + (missing.Length > 0 ? " (" + missing.Length + " referenced files are not in the game)" : "") + ". Reload the TMSpline editor.";
            print(g_libStatus);
            UI::ShowNotification("TMSpline", g_libStatus);
            return;
        }
    }
    g_libStatus = "Stopped after " + LIBRARY_MAX_ROUNDS + " rounds; run it again to continue.";
}

/// Asks the game which file the model of each item is that the app can place, extracts those files and tells the app
/// (item name -> game path). The game's catalogue is asked, and with the map editor open its list of items as well.
/// Returns how many it found; 0 with an app from before items.
int ResolveItems(bool again)
{
    g_libStatus = "Asking the game for its items";
    auto req = Net::HttpGet(S_Server + "/api/vanilla/items");
    while (!req.Finished()) yield();
    if (req.ResponseCode() != 200) return 0;
    auto wanted = Json::Parse(req.String());
    if (wanted.GetType() != Json::Type::Array) return 0;
    g_itemWant.DeleteAll();
    g_itemFailed.DeleteAll();
    for (uint i = 0; i < wanted.Length; i++) g_itemWant.Set(string(wanted[i]), true);
    @g_itemFound = Json::Object();
    g_itemPlacement = "";
    g_itemCount = 0;
    g_itemNoFile = 0;
    g_itemAgain = again;
    g_libDone = 0;
    g_libTotal = wanted.Length;

    int articles = 0, chapters = 0;
    auto catalog = GetApp().GlobalCatalog;
    if (catalog !is null) {
        chapters = catalog.Chapters.Length;
        for (uint c = 0; c < catalog.Chapters.Length; c++) {
            auto chapter = catalog.Chapters[c];
            if (chapter is null) continue;
            for (uint a = 0; a < chapter.Articles.Length; a++) {
                auto article = chapter.Articles[a];
                if (article is null) continue;
                if (++articles % 500 == 0) yield();
                if (TakeItem(article, string(article.Name))) yield();   // loading an item takes the game a moment
            }
        }
    }
    int fromCatalog = g_itemCount;
    auto editor = cast<CGameCtnEditorFree>(GetApp().Editor);
    if (editor !is null && editor.PluginMapType !is null && editor.PluginMapType.Inventory !is null) {
        auto inventory = editor.PluginMapType.Inventory;
        for (uint i = 0; i < inventory.RootNodes.Length; i++) WalkInventory(inventory.RootNodes[i], 0);
    }
    g_libTotal = 0;
    trace("Items: " + g_itemCount + " of " + wanted.Length + " named by the game (" + fromCatalog + " by its catalogue of "
        + chapters + " chapters and " + articles + " articles, " + (g_itemCount - fromCatalog) + " by the map editor's list"
        + (editor is null ? ", which is not open" : "") + "; " + g_itemNoFile + " without a model file)");
    if (g_itemCount == 0) return 0;

    auto post = Net::HttpPost(S_Server + "/api/vanilla/items", Json::Write(g_itemFound), "application/json");
    while (!post.Finished()) yield();
    if (post.ResponseCode() != 200) warn("The app did not take the items' files (" + post.ResponseCode() + "): " + post.String());
    // How the game snaps each item while placing (an older app does not take it: no harm).
    auto snap = Net::HttpPost(S_Server + "/api/vanilla/item-placement", "{" + g_itemPlacement + "}", "application/json");
    while (!snap.Finished()) yield();
    if (snap.ResponseCode() != 200) trace("The app did not take the items' placement (" + snap.ResponseCode() + ")");
    return g_itemCount;
}

/// The items' placement as the body of a JSON object: "name":{...},"name":{...}
string g_itemPlacement;

string PlNum(float v) { return v > -1.0e30f && v < 1.0e30f ? Text::Format("%.4f", v) : "null"; }
string PlVec(vec3 v) { return "[" + PlNum(v.x) + "," + PlNum(v.y) + "," + PlNum(v.z) + "]"; }
string PlBool(bool b) { return b ? "true" : "false"; }
string PlText(const string &in s) { return "\"" + s.Replace("\\", "/").Replace("\"", "'") + "\""; }

/// How the game snaps an item while it is placed: its snap grid, its pivots (the points of it that can sit at the
/// cursor) and its magnets (where others of its kind attach, each a position and yaw, pitch, roll in degrees).
string PlacementOf(CGameItemModel@ model)
{
    string s = "{\"ground\":" + PlVec(model.GroundPoint);
    auto p = model.DefaultPlacementParam_Content;
    if (p is null) @p = model.DefaultPlacementParam_Head;
    if (p is null) return s + "}";
    s += ",\"gridH\":[" + PlNum(p.GridSnap_HStep) + "," + PlNum(p.GridSnap_HOffset) + "]";
    s += ",\"gridV\":[" + PlNum(p.GridSnap_VStep) + "," + PlNum(p.GridSnap_VOffset) + "]";
    s += ",\"fly\":[" + PlNum(p.FlyStep) + "," + PlNum(p.FlyOffset) + "]";
    s += ",\"pivotSnap\":" + PlNum(p.PivotSnap_Distance);
    s += ",\"cube\":[" + PlNum(p.Cube_Center.x) + "," + PlNum(p.Cube_Center.y) + "," + PlNum(p.Cube_Center.z) + "," + PlNum(p.Cube_Size) + "]";
    s += ",\"yawOnly\":" + PlBool(p.YawOnly) + ",\"notOnObject\":" + PlBool(p.NotOnObject) + ",\"autoRotation\":" + PlBool(p.AutoRotation);
    s += ",\"ghostMode\":" + PlBool(p.GhostMode) + ",\"switchPivotManually\":" + PlBool(p.SwitchPivotManually);
    s += ",\"freelyAnchorable\":" + PlBool(p.IsFreelyAnchorable);
    s += ",\"pivots\":[";
    for (uint i = 0; i < p.PivotPositions.Length; i++) s += (i > 0 ? "," : "") + PlVec(p.PivotPositions[i]);
    s += "],\"pivotRotations\":[";
    for (uint i = 0; i < p.PivotRotations.Length; i++) {
        quat q = p.PivotRotations[i];
        s += (i > 0 ? "," : "") + "[" + PlNum(q.x) + "," + PlNum(q.y) + "," + PlNum(q.z) + "," + PlNum(q.w) + "]";
    }
    s += "],\"magnets\":[";
    for (uint i = 0; i < p.m_MagnetLocs_Degrees.Length; i++) {
        GmTransYawPitchRollDeg@ m = p.m_MagnetLocs_Degrees[i];
        s += (i > 0 ? "," : "") + "[" + PlNum(m.Trans.x) + "," + PlNum(m.Trans.y) + "," + PlNum(m.Trans.z) + ","
            + PlNum(m.YawDeg) + "," + PlNum(m.PitchDeg) + "," + PlNum(m.RollDeg) + "]";
    }
    s += "]";
    auto c = p.PlacementClass;
    if (c !is null) {
        s += ",\"sizeGroup\":" + PlText(c.SizeGroup.GetName()) + ",\"alwaysUp\":" + PlBool(c.AlwaysUp)
            + ",\"alignToInterior\":" + PlBool(c.AlignToInterior) + ",\"groups\":[";
        for (uint i = 0; i < c.CompatibleIdGroups.Length; i++) s += (i > 0 ? "," : "") + PlText(c.CompatibleIdGroups[i].GetName());
        s += "]";
    }
    return s + "}";
}

dictionary g_itemWant;
dictionary g_itemFailed;
Json::Value@ g_itemFound = Json::Object();
int g_itemCount = 0;
int g_itemNoFile = 0;
bool g_itemAgain = false;

/// The map editor's list of things to place, folder by folder.
void WalkInventory(CGameCtnArticleNode@ node, int depth)
{
    if (node is null || depth > 12) return;
    auto dir = cast<CGameCtnArticleNodeDirectory>(node);
    if (dir !is null) {
        for (uint i = 0; i < dir.ChildNodes.Length; i++) WalkInventory(dir.ChildNodes[i], depth + 1);
        yield();
        return;
    }
    auto leaf = cast<CGameCtnArticleNodeArticle>(node);
    if (leaf is null || leaf.Article is null) return;
    if (TakeItem(leaf.Article, string(node.NodeName))) yield();
}

/// One thing of the game's: if it is an item the app wants and has no file for yet, its model's file is noted and
/// extracted. True when the game was asked to load it.
bool TakeItem(CGameCtnArticle@ article, const string &in rawName)
{
    // The name alone: without folders and the file ending.
    string name = rawName.Replace("\\", "/");
    int slash = name.LastIndexOf("/");
    if (slash >= 0) name = name.SubStr(slash + 1);
    int ending = name.IndexOf(".Item");
    if (ending > 0) name = name.SubStr(0, ending);
    if (!g_itemWant.Exists(name) || g_itemFound.HasKey(name) || g_itemFailed.Exists(name)) return false;

    if (article.LoadedNod is null) article.Preload();
    auto model = cast<CGameItemModel>(article.LoadedNod);
    if (model is null && article.CollectorFid !is null) @model = cast<CGameItemModel>(article.CollectorFid.Nod);
    if (model is null) return true;
    g_libDone++;
    g_itemPlacement += (g_itemPlacement.Length > 0 ? "," : "") + PlText(name) + ":" + PlacementOf(model);
    // The item's own file as well (it says the same, for looking at it outside the game).
    string own = GamePath(article.CollectorFid);
    if (own != "" && !IO::FileExists(IO::FromDataFolder("Extract/" + own))) ExtractTo(article.CollectorFid, own);
    auto fid = ModelFid(model.EntityModel, 0);
    // An item whose model the game holds without a file of its own: the item's own file, if it is one of the game's.
    if (fid is null && GamePath(article.CollectorFid) != "") @fid = article.CollectorFid;
    string path = GamePath(fid);
    if (g_itemCount + g_itemNoFile < 4)
        trace("Item " + name + ": its own " + DescribeFid(article.CollectorFid) + "; model " + DescribeModel(model.EntityModel, 0));
    if (path == "") {
        // Told apart in the log: an item whose model the game holds without a file cannot be converted.
        g_itemFailed.Set(name, true);
        if (g_itemNoFile++ < 12) trace("No model file for the item " + name + ": " + DescribeModel(model.EntityModel, 0));
        return true;
    }
    g_itemFound[name] = path;
    if (g_itemCount++ < 5) trace("Item " + name + ": " + path);
    if (g_itemAgain || !IO::FileExists(IO::FromDataFolder("Extract/" + path))) {
        if (ExtractTo(fid, path)) g_libExtracted++;
        else warn("Could not extract " + path);
    }
    return true;
}

/// The file a model was loaded from. A model without one (an item's list of variants, a model held inside another)
/// answers with the file of the first model inside it.
CSystemFidFile@ ModelFid(CMwNod@ nod, int depth)
{
    if (nod is null || depth > 4) return null;
    auto fid = cast<CSystemFidFile>(GetFidFromNod(nod));
    if (fid !is null && GamePath(fid) != "") return fid;
    auto variants = cast<NPlugItem_SVariantList>(nod);
    if (variants !is null) {
        if (variants.Variants.Length == 0) return null;
        auto byRef = variants.Variants[0].EntityModelFidForReload;
        if (byRef !is null && GamePath(byRef) != "") return byRef;
        return ModelFid(variants.Variants[0].EntityModel, depth + 1);
    }
    auto common = cast<CGameCommonItemEntityModel>(nod);
    if (common !is null) {
        auto fromStatic = ModelFid(common.StaticObject, depth + 1);
        if (fromStatic !is null) return fromStatic;
        auto fromVis = ModelFid(common.VisModel, depth + 1);
        return fromVis !is null ? fromVis : ModelFid(common.PhyModel, depth + 1);
    }
    auto still = cast<CPlugStaticObjectModel>(nod);
    if (still !is null) {
        if (still.MeshFidForReload !is null && GamePath(still.MeshFidForReload) != "") return still.MeshFidForReload;
        return ModelFid(still.Mesh, depth + 1);
    }
    // A prefab held inside the item, with one part: that part's file is the model.
    auto prefab = cast<CPlugPrefab>(nod);
    if (prefab !is null && prefab.Ents.Length == 1) {
        if (prefab.Ents[0].ModelFid !is null && GamePath(prefab.Ents[0].ModelFid) != "") return prefab.Ents[0].ModelFid;
        return ModelFid(prefab.Ents[0].Model, depth + 1);
    }
    return null;
}

/// A game file's path from "GameData/" on, as the Extract folder has it; "" for a file that is not one of the game's.
/// By its folders: a file inside one of the game's packs has no full name of its own.
string GamePath(CSystemFidFile@ fid)
{
    if (fid is null) return "";
    string path = string(fid.FileName);
    if (path == "") return "";
    auto folder = fid.ParentFolder;
    for (int i = 0; i < 32 && folder !is null; i++) {
        string dir = string(folder.DirName);
        path = dir + "/" + path;
        if (dir.ToLower() == "gamedata") return "GameData" + path.SubStr(dir.Length);
        @folder = folder.ParentFolder;
    }
    string full = string(fid.FullFileName).Replace("\\", "/");
    int at = full.IndexOf("GameData/");
    return at < 0 ? "" : full.SubStr(at);
}

/// What a file is to the game, for the log.
string DescribeFid(CSystemFidFile@ fid)
{
    if (fid is null) return "no file";
    return "file '" + string(fid.FileName) + "', full name '" + string(fid.FullFileName) + "', folder '"
        + (fid.ParentFolder is null ? "none" : string(fid.ParentFolder.FullDirName)) + "', " + fid.ByteSize + " bytes";
}

/// What a model is to the game, for the log: its kind, its file, and the same for what it is made of.
string DescribeModel(CMwNod@ nod, int depth)
{
    if (nod is null) return "nothing";
    string text = Reflection::TypeOf(nod).Name + " (" + DescribeFid(GetFidFromNod(nod)) + ")";
    if (depth > 3) return text;
    auto variants = cast<NPlugItem_SVariantList>(nod);
    if (variants !is null) {
        text += " with " + variants.Variants.Length + " variants";
        if (variants.Variants.Length > 0)
            text += "; the first: for reload " + DescribeFid(variants.Variants[0].EntityModelFidForReload)
                + ", model " + DescribeModel(variants.Variants[0].EntityModel, depth + 1);
    }
    auto common = cast<CGameCommonItemEntityModel>(nod);
    if (common !is null)
        text += "; static " + DescribeModel(common.StaticObject, depth + 1) + "; seen " + DescribeModel(common.VisModel, depth + 1)
            + "; physical " + DescribeModel(common.PhyModel, depth + 1);
    auto still = cast<CPlugStaticObjectModel>(nod);
    if (still !is null) text += "; mesh for reload " + DescribeFid(still.MeshFidForReload) + ", mesh " + DescribeModel(still.Mesh, depth + 1);
    auto prefab = cast<CPlugPrefab>(nod);
    if (prefab !is null) {
        text += " of " + prefab.Ents.Length + " parts";
        for (uint i = 0; i < prefab.Ents.Length && i < 3; i++)
            text += "; part " + i + ": " + DescribeFid(prefab.Ents[i].ModelFid) + ", model " + DescribeModel(prefab.Ents[i].Model, depth + 1);
    }
    return text;
}

/// All files below a game folder, as game paths ("GameData/...").
void CollectFiles(CSystemFidsFolder@ folder, const string &in path, array<string> &inout paths)
{
    for (uint i = 0; i < folder.Leaves.Length; i++)
        paths.InsertLast(path + "/" + folder.Leaves[i].FileName);
    for (uint i = 0; i < folder.Trees.Length; i++) {
        auto sub = folder.Trees[i];
        CollectFiles(sub, path + "/" + sub.DirName, paths);
        if (i % 20 == 0) yield();
    }
}

/// Extracts a game file to its path below OpenplanetNext/Extract. True when the file is there afterwards.
/// Openplanet writes a file it has no name for under its name twice, beside a folder named like the file ("X.Gbx"
/// becomes the folder "X.Gbx" and the file "X.GbxX.Gbx"), and leaves that file empty when the game has no such file:
/// such a file is put where it belongs, or removed.
bool ExtractTo(CSystemFidFile@ fid, const string &in path)
{
    Fids::Extract(fid);
    string target = IO::FromDataFolder("Extract/" + path);
    int slash = path.LastIndexOf("/");
    string twin = target + (slash < 0 ? path : path.SubStr(slash + 1));
    if (IO::FileExists(twin)) {
        bool real = IO::FileSize(twin) > 0;
        if (IO::FolderExists(target) && IO::IndexFolder(target, false).Length == 0) IO::DeleteFolder(target);
        if (real && !IO::FolderExists(target) && !IO::FileExists(target)) IO::Move(twin, target);
        else IO::Delete(twin);
    }
    return IO::FileExists(target) && IO::FileSize(target) > 0;
}

/// Guessed paths the game could not give in this session (the game names a file for any path, so only trying tells).
dictionary g_guessFailed;

/// Extracts game files by path into OpenplanetNext/Extract (files already there are kept unless `again`). `quiet`: the
/// paths are guesses, so one the game cannot give is no cause for a warning.
void ExtractPaths(const array<string> &in paths, bool again, bool quiet = false)
{
    g_libDone = 0;
    g_libTotal = paths.Length;
    int notFound = 0, failed = 0;
    for (uint i = 0; i < paths.Length; i++) {
        g_libDone = i + 1;
        if (i % 25 == 0) yield();
        if (!again && IO::FileExists(IO::FromDataFolder("Extract/" + paths[i]))) continue;
        if (quiet && g_guessFailed.Exists(paths[i])) continue;
        CSystemFidFile@ fid = Fids::GetGame(paths[i]);
        if (fid is null) { notFound++; continue; }
        if (ExtractTo(fid, paths[i])) g_libExtracted++;
        else if (quiet) { failed++; g_guessFailed.Set(paths[i], true); }
        else { failed++; warn("Could not extract " + paths[i]); }
    }
    trace("Extracted from " + paths.Length + " paths: " + notFound + " not in the game, " + failed + " failed (" + g_libExtracted + " in this run)");
    g_libTotal = 0;
}

/// Has the app convert the extracted files; its result (blocks, missing files), or null (g_libError says why).
Json::Value@ RunConversion()
{
    auto start = Net::HttpPost(S_Server + "/api/vanilla/build", "", "application/json");
    while (!start.Finished()) yield();
    if (start.ResponseCode() != 200 && start.ResponseCode() != 202) {
        g_libError = "The app could not start the conversion (" + start.ResponseCode() + "): " + start.String();
        return null;
    }
    while (true) {
        sleep(1000);
        auto req = Net::HttpGet(S_Server + "/api/vanilla/build");
        while (!req.Finished()) yield();
        if (req.ResponseCode() != 200) { g_libError = "Lost the app during the conversion (" + req.ResponseCode() + ")."; return null; }
        auto json = Json::Parse(req.String());
        if (json.GetType() != Json::Type::Object) continue;
        if (json.HasKey("running") && bool(json["running"])) {
            if (json.HasKey("progress") && json["progress"].GetType() == Json::Type::String)
                g_libStatus = "Converting: " + string(json["progress"]);
            continue;
        }
        if (json.HasKey("error") && json["error"].GetType() == Json::Type::String) {
            g_libError = "Conversion failed: " + string(json["error"]);
            return null;
        }
        return json;
    }
    return null;   // not reached; keeps the compiler sure every path returns
}

void RenderLibrary()
{
    if (!g_libRunning && g_libError == "") return;
    UI::SetNextWindowPos(20, 260, UI::Cond::FirstUseEver);
    if (UI::Begin("TMSpline block library", UI::WindowFlags::AlwaysAutoResize | UI::WindowFlags::NoCollapse)) {
        if (g_libError != "") {
            UI::Text("\\$f66" + g_libError);
            if (!g_libRunning && UI::Button("Close")) g_libError = "";
        } else {
            UI::Text(g_libStatus);
            if (g_libTotal > 0) UI::Text("\\$888" + g_libDone + " / " + g_libTotal + " files, " + g_libExtracted + " extracted");
        }
    }
    UI::End();
}

void RenderLibraryMenu()
{
    if (UI::MenuItem("Build block library", "", false, !g_libRunning)) startnew(BuildLibraryMissing);
    if (UI::MenuItem("Rebuild block library (extract everything again)", "", false, !g_libRunning)) startnew(BuildLibraryAgain);
    if (g_libStatus != "") UI::TextDisabled(g_libStatus);
}
