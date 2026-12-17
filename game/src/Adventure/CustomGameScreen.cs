using H5.Core.Data;
using Godot;
using H5.AdvNet;
using H5.Adventure.Map;
using H5Reborn.Options;
using H5Reborn.Ui;

namespace H5Reborn.Adventure;

/// <summary>
/// Single Player → Custom Game: the stock UI/CustomGameCreate screen (CCustomGameCreateScreen, H5_Game.exe
/// 00774f80). Lists Maps/SingleMissions, plus Maps/Multiplayer with "Show Multiplayer Maps"
/// (custom_game_show_mp_maps) and generated maps with "Show RMG Maps" (custom_game_show_rmg_maps), in Name /
/// Goal / Players / Map Size columns with the stock sort (00705250: clicking the sort column again flips its
/// direction); Time Limit (1..45 min, else unlimited) and Difficulty bars; Create opens the player setup
/// (UI/CustomGameWait), Load the load screen, Generate Map the random map generator.
/// </summary>
public partial class CustomGameScreen : UiScreen
{
    public sealed record MapEntry(MapCatalog.MapRef? Ref, RmgSettings? Rmg, string Name, string Description, int Size,
        List<int> Teams, string GoalKey, string? CustomGoal, int Folder, bool Underground = false);

    /// <summary>What Create hands to the player setup screen.</summary>
    public sealed record Choice(MapEntry Map, int TimeLimitMinutes, int Difficulty);
    internal static Choice? Pending;

    readonly List<MapEntry> _all;
    readonly Control _list;
    readonly CustomMapList.SortState _sort = new();
    // 00774f80: the difficulty bar (+0x19c) gets SetRange(0, 100, 1), the difficulty count (008478d0) as special
    // positions and the current difficulty (00a33770) as index.
    readonly UiScrollerView _timeBar = new() { Range = (CustomGameOptions.TimeLimitMin, CustomGameOptions.TimeLimitMax + 1) }, _diffBar = new() { RangeHigh = 100 };
    readonly UiScrollableContainer? _maps, _info;
    List<MapEntry> _visible = new();
    readonly ThumbnailSlideshow _slides;
    MapEntry? _shownMap;
    int _selected;
    const int RowHeight = 21;

    // Dev/test hook for screenshots: H5_CUSTOM_FILTERS=mp,rmg shows those maps without touching the profile vars.
    static readonly string? DevFilters = System.Environment.GetEnvironmentVariable("H5_CUSTOM_FILTERS");
    static bool ShowMp => DevFilters?.Contains("mp") ?? OptionsStore.GetBool("custom_game_show_mp_maps");
    static bool ShowRmg => DevFilters?.Contains("rmg") ?? OptionsStore.GetBool("custom_game_show_rmg_maps");

    public CustomGameScreen() : base("UI/CustomGameCreate.(WindowScreen).xdb")
    {
        _all = LoadEntries();
        _all.AddRange(GeneratedMaps.All().Select(Generated));
        // The map preview: the stock slideshow over screenshoot1 / screenshoot2 (00707920).
        _slides = new ThumbnailSlideshow(Find("mapinfo/screenshoot1"), Find("mapinfo/screenshoot2"));
        AddChild(_slides);
        // The map info panel (007074b0 / 00707920): mapname, mapinfo (with its 'values'), mapdescheader and mapdesc
        // are taken out of the panel and added, in that order, as the items of the panel's scrollable container.
        _info = Find("mapinfo/container") as UiScrollableContainer;
        if (_info != null)
            foreach (var n in new[] { "mapinfo/mapname", "mapinfo/mapinfo", "mapinfo/mapdescheader", "mapinfo/mapdesc" })
                if (Find(n) is { } item) _info.AddItem(item);
        // The map rows scroll in the list container's content (its Border is the visible area below the headers).
        _maps = Find("maps/container") as UiScrollableContainer;
        _list = new Control { Name = "Rows", MouseFilter = MouseFilterEnum.Pass };
        if (_maps != null) _maps.Content.AddChild(_list); else Find("maps/container")?.AddChild(_list);
        _list.GuiInput += OnListInput;
        // TimeLimitBar SetRange(1, 47, 1) + SetPos(46) (unlimited), no special positions; DifficultyBar 4 positions at 1 (00774f80).
        Find("TimeLimitBar")?.AddChild(_timeBar);
        _timeBar.Setup(CustomGameOptions.TimeLimitMax - CustomGameOptions.TimeLimitMin + 1, CustomGameOptions.TimeLimitDefault - CustomGameOptions.TimeLimitMin);
        _timeBar.PositionChanged += _ => ShowOptions();
        Find("DifficultyBar")?.AddChild(_diffBar);
        _diffBar.Setup(CustomGameOptions.DifficultyCount, CustomGameOptions.DifficultyDefault);
        _diffBar.PositionChanged += _ => ShowOptions();
        Bus.On("back", () => UiNavigator.Goto("mainmenu"));
        Bus.On("create", Create);
        Bus.On("load", () => UiNavigator.Goto("customload"));
        Bus.On("rmg", () => UiNavigator.ShowOverlay(new AdvNet.RmgDialog(OnGenerated)));
        Bus.On("sortbyname", () => SortBy(0));
        Bus.On("sortbygoal", () => SortBy(1));
        Bus.On("sortbyplayers", () => SortBy(2));
        Bus.On("sortbymapsize", () => SortBy(3));
        // 00774de0 / 00774eb0: each check box flips its profile var and rebuilds the list.
        Bus.On("mp_filter_changed", () => { OptionsStore.Set("custom_game_show_mp_maps", ShowMp ? "0" : "1"); Rebuild(true); });
        Bus.On("rmg_filter_changed", () => { OptionsStore.Set("custom_game_show_rmg_maps", ShowRmg ? "0" : "1"); Rebuild(true); });
        Rebuild(true);
        ShowOptions();
    }

    public override void _Ready()
    {
        base._Ready();
        // Dev/test hooks for screenshots: H5_CUSTOM_SORT=N clicks sort column N; H5_CUSTOM_CREATE=1 presses Create.
        if (System.Environment.GetEnvironmentVariable("H5_CUSTOM_SORT") is { } sort && int.TryParse(sort, out var col))
            Callable.From(() => SortBy(col)).CallDeferred();
        // H5_CUSTOM_SELECT=N selects list row N (after the sort).
        if (System.Environment.GetEnvironmentVariable("H5_CUSTOM_SELECT") is { } row && int.TryParse(row, out var r))
            Callable.From(() => { _selected = r; Redraw(); }).CallDeferred();
        if (System.Environment.GetEnvironmentVariable("H5_CUSTOM_CREATE") == "1")
            ((SceneTree)Engine.GetMainLoop()).CreateTimer(2).Timeout += Create;
    }

    internal static MapEntry Generated(GeneratedMaps.Record r) =>
        new(null, r.Settings, r.Name, r.Settings.Template, RmgSizeTiles(r.Settings.Size), Enumerable.Range(0, r.Settings.Players).ToList(),
            CustomMapList.GoalKey(CustomMapList.Generated, null, false), null, CustomMapList.Generated, r.Settings.Underground);

    /// <summary>The preview images of a list entry (cached per entry).</summary>
    readonly Dictionary<MapEntry, List<Texture2D>> _thumbs = new();

    internal static List<Texture2D> Thumbnails(MapEntry m)
    {
        try
        {
            if (m.Rmg != null) return GeneratedMaps.Thumbnails(m.Rmg);
            using var files = m.Ref!.Open(Game.Instance.Fs);
            return MapThumbnails.FromMap(files);
        }
        catch (Exception e) { GD.PushWarning($"[H5] thumbnails {m.Name}: {e.Message}"); return new(); }
    }

    static int RmgSizeTiles(int s) => new[] { 72, 96, 136, 176, 216, 256, 320 }[Math.Clamp(s, 0, 6)];

    /// <summary>
    /// The list's maps as the exe builds them (00705de0 → 00705800 → 007c2ce0 with flags 0xffff0007, see
    /// <see cref="MapTagScan"/>): one entry per map-tag.xdb under Maps/Multiplayer, Maps/SingleMissions or Maps/RMG of
    /// the game data merged with the user maps (Maps\*.h5m); name, description, size, teams, underground and goal are
    /// the tag's. Campaign maps (Maps/Scenario) and maps without a tag are not listed.
    /// </summary>
    static List<MapEntry> LoadEntries()
    {
        var root = Game.Instance.Install.Root;
        var list = new List<MapEntry>();
        foreach (var t in MapTagScan.Scan(Game.Instance.Fs, MapTagScan.UserMapFiles(root), MapTagScan.CustomGameFlags))
            list.Add(FromTag(t));
        return list;
    }

    internal static MapEntry FromTag(MapTagScan.Entry t)
    {
        var dir = t.MapXdbPath.Contains('/') ? t.MapXdbPath[..t.MapXdbPath.LastIndexOf('/')] : t.MapXdbPath;
        var r = t.UserMapFile != null
            ? new MapCatalog.MapRef("user:" + System.IO.Path.GetFileNameWithoutExtension(t.UserMapFile), t.UserMapFile, true)
            : new MapCatalog.MapRef(dir, t.MapXdbPath, false);
        // The tag's teams are team sizes; the entry keeps one team id per player.
        var teams = new List<int>();
        for (int i = 0; i < t.TeamSizes.Count; i++)
            for (int k = 0; k < t.TeamSizes[i]; k++) teams.Add(i);
        return new MapEntry(r, null, t.Name, t.Description, t.TileX, teams, t.GoalKey, t.CustomGoal, t.Folder, t.HasUnderground);
    }

    /// <summary>A map's list entry from its descriptor (<paramref name="listedOnly"/>: null for maps outside the listed folders).</summary>
    internal static MapEntry? EntryOf(MapCatalog.MapRef r, bool listedOnly)
    {
        var fs = Game.Instance.Fs;
        using var files = r.Open(fs);
        int folder = CustomMapList.FolderOfPath(files.MapXdbPath);
        if (folder == 0 && listedOnly) return null;
        var root = files.LoadXml(files.MapXdbPath).Root!;
        string? Text(string element) =>
            (string?)root.Element(element)?.Attribute("href") is { Length: > 0 } href ? files.ReadText(href, files.MapXdbPath)?.Trim() : null;
        int size = root.Int("TileX", 0);
        // 00ca0240: without CustomTeams every active player is a team of its own.
        bool customTeams = (string?)root.Element("CustomTeams") == "true";
        var teams = new List<int>();
        foreach (var p in root.Element("players")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
            if ((string?)p.Element("ActivePlayer") == "true") teams.Add(customTeams ? p.Int("Team", teams.Count) : teams.Count);
        var custom = Text("CustomGoal");
        var kind = root.Element("Objectives")?.Element("Primary")?.Descendants("Kind").Select(k => k.Value.Trim()).FirstOrDefault();
        // No name text: an empty name (00704f00 returns its static empty string when the entry has no tag name).
        var name = Text("NameFileRef") ?? "";
        // The goal: the map's tag (map-tag.xdb next to map.xdb) as 00705800 reads it.
        var dir = Path.GetDirectoryName(files.MapXdbPath)?.Replace((char)92, '/') ?? "";
        var tagPath = (dir.Length > 0 ? dir + "/" : "") + "map-tag.xdb";
        string goalKey;
        if (files.Exists(tagPath) && files.LoadXml(tagPath).Root is { } tag)
        {
            var goal = (string?)tag.Element("MapGoal")?.Attribute("href") is { Length: > 0 } gh ? files.ReadText(gh, tagPath)?.Trim() : null;
            bool customFlag = (string?)tag.Element("CustomMapGoal") == "true";
            goalKey = CustomMapList.GoalKey(folder, goal, customFlag);
            custom = goalKey == "custom" ? goal : null;
        }
        else goalKey = CustomMapList.GoalKey(!string.IsNullOrEmpty(custom), kind);
        return new MapEntry(r, null, name, Text("DescriptionFileRef") ?? "", size, teams,
            goalKey, custom, folder, (string?)root.Element("HasUnderground") == "true");
    }

    /// <summary>The size text of the list column and info panel (00706380 / 00707920 → 007f6410, map_sizes "size%d").</summary>
    internal static string SizeName(int tiles) => MapDescriptionPanel.MapSizeText(tiles);

    internal static string GoalText(MapEntry m) => m.CustomGoal ?? Text($"UI/MPCreate/Maps/Goals/{m.GoalKey}.txt", m.GoalKey);

    internal static string PlayersText(MapEntry m) =>
        CustomMapList.PlayersText(CustomMapList.TeamSizes(m.Teams), Text("UI/Common/ffa_format.txt", "<value=count> (FFA)"), Text("UI/Common/players_separator.txt", "v"));

    static string Text(string path, string fallback) => UiResources.Instance.Text(path)?.Trim() is { Length: > 0 } t ? t : fallback;

    void SortBy(int column)
    {
        _sort.Click(column);
        Rebuild(false);
    }

    int Compare(MapEntry a, MapEntry b)
    {
        int c = _sort.Column switch
        {
            1 => string.CompareOrdinal(a.GoalKey, b.GoalKey),
            2 => CustomMapList.ComparePlayers(CustomMapList.TeamSizes(a.Teams), CustomMapList.TeamSizes(b.Teams)),
            3 => a.Size.CompareTo(b.Size),
            _ => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
        };
        return _sort.Descending ? -c : c;
    }

    void Rebuild(bool keepSelection)
    {
        var sel = _visible.ElementAtOrDefault(_selected);
        int mask = CustomMapList.Mask(ShowMp, ShowRmg);
        _visible = _all.Where(m => CustomMapList.Shown(mask, m.Folder)).ToList();
        _visible.Sort(Compare);
        _selected = Math.Max(0, sel != null ? _visible.IndexOf(sel) : 0);
        if (Find("MPFilterBtn") is { } mp) mp.SetState(ShowMp ? 1 : 0);
        if (Find("RMGFilterBtn") is { } rmg) rmg.SetState(ShowRmg ? 1 : 0);
        var bars = new[] { "selectionname", "selectiongoal", "selectionplayers", "selectionmapsize" };
        var butts = new[] { "buttname", "buttgoal", "buttplayers", "buttmapsize" };
        for (int i = 0; i < 4; i++)
        {
            SetVisible(bars[i], i == _sort.Column);
            Find(butts[i])?.SetState(_sort.IsDescending(i) ? 1 : 0);
        }
        Redraw();
        // 00705130 (the list refill: container cleared, an ID_SINGLE_MAP_ITEM per map passing the filter mask, relayout):
        // when the selected map (00704df0) is still listed it is selected again (slot 4) and scrolled into view (slot 7,
        // 00887910).
        if (sel != null && _visible.Contains(sel)) _maps?.EnsureVisible(RowRect(_selected));
    }

    void Redraw()
    {
        foreach (var c in _list.GetChildren()) c.QueueFree();
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _visible.Count - 1));
        // Every map is a row of the stock SingleMap template (563 x 21, columns name 0, goal 182, players 337,
        // size 461) in the container's content; the container scrolls them (008888e0 / 00887ba0).
        _list.Size = new Vector2(RowWidth, _visible.Count * RowHeight);
        for (int i = 0; i < _visible.Count; i++)
        {
            var m = _visible[i];
            float y = i * RowHeight;
            AddCell(m.Name, 0, y, 156);
            AddCell(GoalText(m), 182, y, 142);
            AddCell(PlayersText(m), 337, y, 112);
            AddCell(SizeName(m.Size), 461, y, 102);
        }
        _maps?.SetContentSize(_visible.Count * RowHeight);
        _maps?.Select(_visible.Count > 0 ? RowRect(_selected) : null);
        var sel = _visible.ElementAtOrDefault(_selected);
        // 00707920: mapname "value" = map name, the mapinfo 'values' players / size / goal, mapdesc "value" = description.
        Find("mapinfo/mapname")?.SetValue("value", sel != null ? Ui.Screens.ChatLogView.Escape(sel.Name) : "");
        Find("mapinfo/mapdesc")?.SetValue("value", sel != null ? Ui.Screens.ChatLogView.Escape(sel.Description) : "");
        // Only the mapinfo item's 'values' child gets the values (00707920 looks it up under mapinfo); the other
        // items share its Shared child and keep it empty.
        if (Find("mapinfo/mapinfo/values") is { } n)
        {
            n.SetValue("players", sel != null ? PlayersText(sel) : "");
            n.SetValue("size", sel != null ? SizeName(sel.Size) : "");
            n.SetValue("goal", sel != null ? GoalText(sel) : "");
            // 00707920: "underground" = the panel's related text underground_yes / underground_no (descriptor +0x48).
            n.SetValue("underground", sel != null ? UndergroundText(sel.Underground) : "");
        }
        if (!ReferenceEquals(sel, _shownMap))
        {
            // 00707920: a new selection restarts the slideshow with the map's thumbnails (3000 ms hold, 3000 ms fade);
            // no selection hides it.
            _shownMap = sel;
            if (sel != null && !_thumbs.ContainsKey(sel)) _thumbs[sel] = Thumbnails(sel);
            _slides.SetImages(sel != null ? _thumbs[sel] : new List<Texture2D>());
        }
        if (_info != null) _info.ScrollPosition = 0;
        // 007747a0: Create is enabled only with a map selected.
        if (Find("CreateBtn") is { } create) create.Enabled = sel != null;
    }

    string UndergroundText(bool yes) =>
        Find("mapinfo") is { } panel && panel.Window.RelatedTexts.TryGetValue(yes ? "underground_yes" : "underground_no", out var path)
            ? UiResources.Instance.Text(path)?.Trim() ?? "" : "";

    const int RowWidth = 563;
    static Rect2 RowRect(int i) => new(0, i * RowHeight, RowWidth, RowHeight);

    int TimeLimit => CustomGameOptions.Minutes(_timeBar.Position + CustomGameOptions.TimeLimitMin);

    void ShowOptions()
    {
        // 007747a0: below 46 the header shows the minutes (TimeLimitHeader "<value=time> min."), else T_UNLIMITED.
        if (Find("TimeLimitView") is { } tv)
        {
            if (TimeLimit > 0) { tv.SetText(null); tv.SetValue("time", TimeLimit.ToString()); }
            else tv.SetText(UiResources.Instance.Text("UI/CustomGameCreate/Unlimited.txt"));
        }
        Find("DifficultyView")?.SetValue("difficulty", DifficultyName(_diffBar.Position));
    }

    internal static string DifficultyName(int d)
    {
        var names = new[] { "Easy", "Normal", "Hard", "Heroic" };
        int i = Math.Clamp(d, 0, 3);
        return UiResources.Instance.Text($"GameMechanics/RefTables/UIDifficultyInfo/Difficulty{names[i]}Name.txt")?.Trim() ?? names[i];
    }

    void AddCell(string text, float x, float y, float w)
    {
        _list.AddChild(new BitmapText { Markup = $"<value_value>{text}", Position = new Vector2(x, y + 1), Size = new Vector2(w, RowHeight - 2), Wrap = false });
    }

    void OnListInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } mb:
            {
                int row = (int)(mb.Position.Y / RowHeight);
                if (row < 0 || row >= _visible.Count) break;
                _selected = row;
                Redraw();
                if (mb.DoubleClick) Create();
                _list.AcceptEvent();
                break;
            }
            case InputEventMouseMotion mm:
            {
                int row = (int)(mm.Position.Y / RowHeight);
                _maps?.Preselect(row >= 0 && row < _visible.Count && row != _selected ? RowRect(row) : null);
                break;
            }
        }
    }

    internal static void StartGeneratedForDev(RmgSettings rmg, string name) => StartGenerated(rmg, name);

    static void StartGenerated(RmgSettings rmg, string name)
    {
        var lm = AdvNet.AdvNetGame.Maps.Load(new AdvNetSettings { Rmg = rmg });
        var human = lm.Map.Players.Where(p => p.Active).OrderByDescending(p => p.CanBeHuman).First().Index;
        GD.Print($"[H5] generated map {name} ({lm.Map.TilesX}x{lm.Map.TilesY})");
        AdventureScreen.Open(AdventureSession.StartLocal(lm, new[] { human }, (ulong)rmg.Seed, 1, rmg));
    }

    /// <summary>The generator's map is kept (the exe writes Maps/RMG/*.h5m) and listed under "Show RMG Maps".</summary>
    void OnGenerated(RmgSettings rmg, string name)
    {
        var entry = Generated(GeneratedMaps.Add(name, rmg));
        _all.Add(entry);
        Rebuild(false);
        int i = _visible.IndexOf(entry);
        if (i >= 0) { _selected = i; Redraw(); }
    }

    void Create()
    {
        var sel = _visible.ElementAtOrDefault(_selected);
        if (sel == null) return;
        Pending = new Choice(sel, TimeLimit, _diffBar.Position);
        UiNavigator.Goto("customwait");
    }
}

/// <summary>
/// Generated maps kept for the custom-game list and for reopening saves: the stock game writes each generated
/// map to Maps/RMG/&lt;name&gt;.h5m; H5Reborn has no .h5m writer, so it keeps the generator options (the generator
/// is deterministic) in user://maps/rmg/*.json.
/// </summary>
public static class GeneratedMaps
{
    public sealed record Record(string Name, RmgSettings Settings);
    const string Dir = "user://maps/rmg";

    public static List<Record> All()
    {
        var list = new List<Record>();
        var dir = ProjectSettings.GlobalizePath(Dir);
        if (!Directory.Exists(dir)) return list;
        foreach (var f in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                var j = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(f))!.AsObject();
                var s = System.Text.Json.JsonSerializer.Deserialize<RmgSettings>(j["settings"]!.ToJsonString(), Json)!;
                list.Add(new Record((string?)j["name"] ?? Path.GetFileNameWithoutExtension(f), s));
            }
            catch (Exception e) { GD.PushWarning($"[H5] generated map {f}: {e.Message}"); }
        }
        return list;
    }

    static readonly System.Text.Json.JsonSerializerOptions Json = new() { IncludeFields = true };

    public static Record Add(string name, RmgSettings s)
    {
        var dir = ProjectSettings.GlobalizePath(Dir);
        Directory.CreateDirectory(dir);
        var j = new System.Text.Json.Nodes.JsonObject
        {
            ["name"] = name,
            ["settings"] = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(s, Json)),
        };
        File.WriteAllText(Path.Combine(dir, $"rmg_{s.Seed}.json"), j.ToJsonString());
        return new Record(name, s);
    }

    /// <summary>
    /// The generated map's preview, one minimap per floor (the exe saves minimap_floor_NN with the map, 00c1dad0):
    /// kept next to the options as rmg_&lt;seed&gt;_floorN.png, drawn from the regenerated map when missing.
    /// </summary>
    public static List<Texture2D> Thumbnails(RmgSettings s)
    {
        var dir = ProjectSettings.GlobalizePath(Dir);
        string PathOf(int f) => Path.Combine(dir, $"rmg_{s.Seed}_minimap{f}.png");
        var list = new List<Texture2D>();
        for (int f = 0; File.Exists(PathOf(f)); f++)
        {
            var img = Image.LoadFromFile(PathOf(f));
            if (img != null) list.Add(ImageTexture.CreateFromImage(img));
        }
        if (list.Count > 0) return list;
        var map = AdvNet.AdvNetGame.Maps.Load(new AdvNetSettings { Rmg = s }).Map;
        list = MapThumbnails.FromGenerated(map);
        Directory.CreateDirectory(dir);
        for (int f = 0; f < list.Count; f++) list[f].GetImage().SavePng(PathOf(f));
        return list;
    }
}

/// <summary>
/// Entry points into the adventure map. Dev args (after `--`): `--adventure=&lt;map&gt;`
/// (catalogue id, short name such as A2M1, or .h5m path), `--adventure-seed=N`,
/// `--adventure-autoplay` (the bot plays the human side too, battles are quick combat),
/// `--adventure-days=N` (autoplay length), `--adventure-quit-when-done`, `--adventure-trace-hash` (state hash per command),
/// `--adventure-script-clock=N` (map scripts get N segments per command instead of real time: reproducible runs),
/// `--adventure-floor=1` (view the underground), `--adventure-look=x,y` (camera target tile),
/// `--adventure-yaw=deg`, `--adventure-pitch=deg`, `--adventure-close-boxes`, `--adventure-click=x,y` (simulated click), `--adventure-fake-mouse=x,y`,
/// `--adventure-shots=DIR:COUNT:INTERVAL`, `--adventure-tour=DIR|x,y[,floor[,zoom[,yaw[,pitch]]]];…` (two screenshots per camera stop; negative x / y = percent of the map), `--adventure-test-attack`, `--adventure-verbose`,
/// `--adventure-no-point-lights` (the map without its objects' point lights, to compare).
/// </summary>
public static partial class AdventureLauncher
{
    static ulong? _seed;
    static bool _quitWhenDone;
    static (string Dir, int Count, double Interval)? _shots;
    static bool _testAttack, _testBoat;
    static Vector2? _click;
    static float? _yaw;
    static bool _go, _endTurn, _meetTest, _chatTest, _spellbook;
    static string? _announceTest, _objectiveTest;
    static string? _visitTest, _open;
    static bool _visitKeep;
    static string? _cast;
    static int? _floor;
    static Vector2I? _look;

    public static bool HandleArg(string arg)
    {
        if (arg.StartsWith("--adventure="))
        {
            var map = arg["--adventure=".Length..];
            Callable.From(() => Start(map, _seed ?? 1)).CallDeferred();
            return true;
        }
        if (arg.StartsWith("--adventure-seed=")) { _seed = ulong.Parse(arg["--adventure-seed=".Length..]); return true; }
        if (arg == "--adventure-autoplay") { AdventureScreen.Autoplay = true; return true; }
        if (arg.StartsWith("--adventure-script-clock=")) { Campaign.ScriptUiBridge.CommandClock = int.Parse(arg["--adventure-script-clock=".Length..]); return true; }
        if (arg == "--adventure-trace-hash") { AdventureSession.TraceHash = true; return true; }
        if (arg.StartsWith("--adventure-ai-slice=")) { AdventureScreen.AiSliceMs = double.Parse(arg["--adventure-ai-slice=".Length..], System.Globalization.CultureInfo.InvariantCulture); return true; }
        if (arg == "--adventure-real-combat") { AdventureScreen.AutoplayRealCombat = true; return true; }
        if (arg.StartsWith("--adventure-quick-press=")) { AdventureScreen.DevQuickPress = arg["--adventure-quick-press=".Length..]; Options.OptionsStore.Set("adventure_quick_combat", "1"); return true; }
        if (arg == "--adventure-test-attack") { _testAttack = true; return true; }
        // `--adventure-test-boat`: the selected hero boards the nearest ship, then attacks from it (dev; refills his moves).
        if (arg == "--adventure-test-boat") { _testBoat = true; return true; }
        if (arg == "--adventure-end-turn") { _endTurn = true; return true; }
        if (arg == "--adventure-meet-test") { _meetTest = true; return true; }
        // `--adventure-chat-test`: the network game's chat line on a local game; what is sent comes back as a line.
        if (arg == "--adventure-chat-test") { _chatTest = true; return true; }
        if (arg.StartsWith("--adventure-announce-test=")) { _announceTest = arg["--adventure-announce-test=".Length..]; return true; }
        if (arg.StartsWith("--adventure-objective-test=")) { _objectiveTest = arg["--adventure-objective-test=".Length..]; return true; }
        if (arg.StartsWith("--adventure-visit-test=")) { _visitTest = arg["--adventure-visit-test=".Length..]; AdventureScreen.DevAutoCloseBoxes = true; return true; }
        // `--adventure-visit-keep`: the visit's own boxes stay open (UI sweeps of visit dialogs). The visit waits 20 s,
        // so the map's start boxes and camera tour still close by themselves first.
        if (arg == "--adventure-visit-keep") { _visitKeep = true; return true; }
        if (arg.StartsWith("--adventure-sphinx-page=")) { SphinxScreen.DevPage = int.Parse(arg["--adventure-sphinx-page=".Length..]); return true; }
        if (arg.StartsWith("--adventure-open=")) { _open = arg["--adventure-open=".Length..]; return true; }
        if (arg == "--adventure-spellbook") { _spellbook = true; return true; }
        if (arg == "--adventure-rmg-test")
        {
            // Dev: generate a random map with the dialog's defaults and start it.
            // (after the intro movies, once the main menu hosts overlays)
            var tree = (SceneTree)Engine.GetMainLoop();
            tree.CreateTimer(15).Timeout += () =>
            {
                var dlg = UiNavigator.ShowOverlay(new AdvNet.RmgDialog(CustomGameScreen.StartGeneratedForDev));
                dlg.GenerateForTest();
                tree.CreateTimer(2).Timeout += () => dlg.Bus.Send("back"); // closing hands the generated map back
            };
            return true;
        }
        if (arg.StartsWith("--adventure-cast=")) { _cast = arg["--adventure-cast=".Length..]; return true; }
        if (arg == "--adventure-reveal") { AdvWorld.RevealAll = true; return true; }
        if (arg == "--adventure-no-point-lights") { AdvWorld.NoPointLights = true; return true; }
        if (arg.StartsWith("--adventure-shadow-splits=")) { AdvWorld.ShadowSplits = int.Parse(arg["--adventure-shadow-splits=".Length..]); return true; }
        if (arg == "--adventure-go") { _go = true; return true; }
        if (arg == "--adventure-verbose") { AdventureScreen.Verbose = true; return true; }
        if (arg.StartsWith("--adventure-hover=")) { AdventureScreen.DevHover = arg["--adventure-hover=".Length..]; return true; }
        if (arg.StartsWith("--adventure-fake-mouse="))
        {
            var p = arg["--adventure-fake-mouse=".Length..].Split(',');
            AdventureScreen.FakeMouse = new Vector2(float.Parse(p[0]), float.Parse(p[1]));
            return true;
        }
        if (arg.StartsWith("--adventure-click="))
        {
            var p = arg["--adventure-click=".Length..].Split(',');
            _click = new Vector2(float.Parse(p[0]), float.Parse(p[1]));
            return true;
        }
        if (arg.StartsWith("--adventure-shots="))
        {
            // --adventure-shots=DIR:COUNT:INTERVAL — a screenshot every INTERVAL seconds (after the map is up).
            var parts = arg["--adventure-shots=".Length..].Split('|');
            var spec = parts[0];
            int c1 = spec.LastIndexOf(':'), c0 = spec.LastIndexOf(':', c1 - 1);
            _shots = (spec[..c0], int.Parse(spec[(c0 + 1)..c1]), double.Parse(spec[(c1 + 1)..], System.Globalization.CultureInfo.InvariantCulture));
            return true;
        }
        if (arg.StartsWith("--adventure-walk-shots="))
        {
            // --adventure-walk-shots=DIR:COUNT:INTERVAL — once a hero starts walking (after his turn on the spot), a
            // screenshot every INTERVAL seconds (walk_NN.png); with --adventure-click + --adventure-go.
            var spec = arg["--adventure-walk-shots=".Length..];
            int c1 = spec.LastIndexOf(':'), c0 = spec.LastIndexOf(':', c1 - 1);
            var (dir, count, every) = (spec[..c0], int.Parse(spec[(c0 + 1)..c1]), double.Parse(spec[(c1 + 1)..], System.Globalization.CultureInfo.InvariantCulture));
            AdventureScreen.DevWalkFrame = () =>
            {
                AdventureScreen.DevWalkFrame = null;
                Directory.CreateDirectory(dir);
                var tree = (SceneTree)Engine.GetMainLoop();
                for (int i = 0; i < count; i++)
                {
                    int n = i;
                    void Shot()
                    {
                        var path = Path.Combine(dir, $"walk_{n:00}.png");
                        tree.Root.GetViewport().GetTexture().GetImage().SavePng(path);
                        GD.Print($"[H5] walk shot {path} t={Time.GetTicksMsec()}");
                        if (n == count - 1 && _quitWhenDone) tree.CreateTimer(0.5).Timeout += () => tree.Quit();
                    }
                    if (n == 0) Shot(); else tree.CreateTimer(every * n).Timeout += Shot;
                }
            };
            return true;
        }
        // `--adventure-time-limit=MINUTES`: the turn time limit of the custom game / hot-seat options (TurnTimerView).
        if (arg == "--adventure-auto-close") { AdventureScreen.DevAutoCloseBoxes = true; return true; }
        if (arg.StartsWith("--adventure-time-limit=")) { _timeLimit = int.Parse(arg["--adventure-time-limit=".Length..]); return true; }
        if (arg.StartsWith("--adventure-days=")) { AdventureScreen.AutoplayDays = int.Parse(arg["--adventure-days=".Length..]); return true; }
        if (arg == "--adventure-quit-when-done")
        {
            _quitWhenDone = true;
            AdventureScreen.AutoplayFinished += () => ((SceneTree)Engine.GetMainLoop()).CreateTimer(1.0).Timeout += () => ((SceneTree)Engine.GetMainLoop()).Quit();
            return true;
        }
        if (arg.StartsWith("--adventure-yaw=")) { _yaw = float.Parse(arg["--adventure-yaw=".Length..], System.Globalization.CultureInfo.InvariantCulture); return true; }
        if (arg.StartsWith("--adventure-floor=")) { _floor = int.Parse(arg["--adventure-floor=".Length..]); return true; }
        if (arg.StartsWith("--adventure-look="))
        {
            var p = arg["--adventure-look=".Length..].Split(',');
            _look = new Vector2I(int.Parse(p[0]), int.Parse(p[1]));
            return true;
        }
        // `--adventure-tour=DIR|x,y[,floor[,zoom[,yaw[,pitch]]]];x,y…`: the camera visits each stop and saves two
        // screenshots of it (stop_NN_a / stop_NN_b, 0.6 s apart: a difference between them is flicker), 2 s a stop.
        if (arg.StartsWith("--adventure-tour="))
        {
            var parts = arg["--adventure-tour=".Length..].Split('|');
            _tour = (parts[0], parts[1].Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(st => st.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray());
            return true;
        }
        if (arg.StartsWith("--adventure-pitch=")) { _pitch = float.Parse(arg["--adventure-pitch=".Length..], System.Globalization.CultureInfo.InvariantCulture); return true; }
        if (arg == "--adventure-close-boxes") { AdventureScreen.DevAutoCloseBoxes = true; return true; }
        if (arg.StartsWith("--adventure-zoom=")) { _zoom = float.Parse(arg["--adventure-zoom=".Length..], System.Globalization.CultureInfo.InvariantCulture); return true; }
        return false;
    }

    static float? _zoom, _pitch;
    static (string Dir, float[][] Stops)? _tour;
    static int _timeLimit;

    static void ScheduleTests(AdventureScreen screen)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        SceneTreeTimer After(double s) => tree.CreateTimer(s, processAlways: true, ignoreTimeScale: true);
        if (_floor != null || _look != null || _yaw != null)
        {
            if (_floor is int f) screen.World.SetFloor(f);
            if (_look is { } l) screen.World.Camera.CenterOn(new Tile(l.X, l.Y, screen.World.Floor));
            if (_yaw is float y) screen.World.Camera.SetYaw(y);
        }
        if (_zoom is float z) screen.World.Camera.SetDistance(z);
        if (_pitch is float pd) screen.World.Camera.SetPitch(pd);
        // `--click=` / `--wheel=` / `--press=` … run relative to the map being up (the main menu is skipped).
        H5Reborn.Ui.DevArgs.ScheduleInput(tree);
        if (_testAttack) After(0.5).Timeout += screen.TestAttackNearest;
        if (_testBoat) After(0.5).Timeout += screen.TestBoatAttack;
        if (_endTurn) After(0.5).Timeout += screen.EndTurn;
        if (_meetTest) After(0.5).Timeout += screen.MeetTest;
        if (_chatTest)
            screen.WhenLoaded(() =>
            {
                MapChat? chat = null;
                chat = new MapChat(text => chat!.Push("Tester", text), new[] { "Rival" }, screen.Hud.Screen.Bus);
                screen.AddChild(screen.Chat = chat);
                // A line from the other player, whose name button (PlayerBtn) picks him as the destination.
                chat.Push("Rival", "Hello");
            });
        // Several kinds separated by commas play 2.5 s apart (a box lasts 2 s).
        if (_announceTest is { } at)
        {
            var kinds = at.Split(',');
            for (int i = 0; i < kinds.Length; i++) { string kind = kinds[i]; After(1.0 + 2.5 * i).Timeout += () => screen.AnnounceTest(kind); }
        }
        if (_objectiveTest is { } ot) After(1.0).Timeout += () => screen.DevObjective(ot);
        if (_visitTest is { } visit) After(_visitKeep ? 20 : 0.5).Timeout += () => { if (_visitKeep) AdventureScreen.DevAutoCloseBoxes = false; screen.DevVisit(visit); };
        // `--adventure-open=objectives|kingdom|sign|heroes|puzzle[+N pieces open]|garrison|hero|spellbook|flee|join|joinpaid|message|warning|question|dig|forge|week|aiattack|owedlevel|capture`: opens that screen (screenshots).
        // A comma list `NAME@SECONDS,...` opens several in turn (one screenshot run for many screens; close each with `--key=Escape@s`).
        if (_open is { } opens) foreach (var item in opens.Split(','))
        {
            var tm = item.Split('@');
            string open = tm[0];
            After(tm.Length > 1 ? double.Parse(tm[1], System.Globalization.CultureInfo.InvariantCulture) : 0.5).Timeout += () =>
            {
                if (open.Split('+')[0] == "puzzle")
                {
                    if (open.Split('+') is [_, var n]) PuzzleMapScreen.DevOpen = int.Parse(n);
                    screen.ShowPuzzleMap();
                }
                else if (open == "spellbook") screen.DevSpellbook(null);
                else if (open == "garrison") screen.DevGarrison();
                else if (open == "sign") screen.DevScriptSign();
                else if (open.Split('+')[0] is "flee" or "join" or "joinpaid") screen.DevFleeBox(open);
                else if (open.Split('+')[0] == "selattr") screen.DevSelectAttribute(open);
                else if (open is "message" or "warning" or "question") screen.DevStandardBox(open);
                else if (open is "forge" or "week") screen.DevDigOrForge(open);
                else if (open == "aiattack") After(6).Timeout += screen.DevAiAttack;   // after the opening boxes closed (`--adventure-auto-close`)
                else if (open == "owedlevel") After(6).Timeout += screen.DevOweLevelUp;
                else if (open == "capture") After(6).Timeout += screen.DevCaptureTown;   // after the opening boxes closed
                else if (open is "netwon" or "netlost") After(6).Timeout += () => screen.DevNetworkEnd(open == "netwon");
                else if (open == "dig") After(8).Timeout += () => screen.DevDigOrForge(open);   // after a `--adventure-click … --adventure-go` walk
                else if (open == "hero") { if (screen.MyHeroes().FirstOrDefault() is { } h) Hero.HeroScreen.Open(screen, h); }
                else screen.ShowMissionBox(open.Split('+')[0] == "objectives" ? "TabObjectives" : "TabKingdom");
                if (open.Split('+')[0] == "heroes") screen.GetNode("MissionBox").Call("ShowHeroesForDev");
                // `kingdom+ally` / `heroes+machine` / `heroes+ally+machine`: click the first ally's flag, hold the right
                // button over the first hero view's first war machine (MissionBoxScreen.DevAct).
                if (open.Split('+')[0] is "kingdom" or "heroes" or "objectives" && open.Contains('+') && screen.GetNodeOrNull("MissionBox") is { } mb)
                    foreach (var act in open.Split('+').Skip(1)) mb.Call("DevAct", act);
            };
        }
        if (_spellbook) After(0.5).Timeout += () => screen.DevSpellbook(null);
        if (_cast is { } cast) After(0.5).Timeout += () => screen.DevSpellbook(cast);
        if (_click is { } click)
        {
            // The first click waits until the map takes input (opening boxes / camera flight).
            void Click()
            {
                if (screen.DevInputLocked) { After(0.2).Timeout += Click; return; }
                screen.SimulateClick(click);
                // A second click on the plotted destination sends the hero (`--adventure-go`).
                if (_go) After(1.0).Timeout += () => screen.SimulateClick(click);
            }
            After(0.3).Timeout += Click;
        }
        if (_tour is { } tour)
        {
            Directory.CreateDirectory(tour.Dir);
            for (int i = 0; i < tour.Stops.Length; i++)
            {
                int n = i;
                var st = tour.Stops[i];
                After(3.0 + 2.0 * i).Timeout += () =>
                {
                    int floor = st.Length > 2 ? (int)st[2] : screen.World.Floor;
                    if (floor != screen.World.Floor) screen.World.SetFloor(floor);
                    // A negative coordinate is a percentage of the map's size (-50,-50 = the middle).
                    int tx = st[0] < 0 ? (int)(-st[0] / 100f * screen.World.Map.Floors[0].Width) : (int)st[0];
                    int ty = st[1] < 0 ? (int)(-st[1] / 100f * screen.World.Map.Floors[0].Height) : (int)st[1];
                    screen.World.Camera.CenterOn(new Tile(tx, ty, floor));
                    if (st.Length > 3) screen.World.Camera.SetDistance(st[3]);
                    if (st.Length > 4) screen.World.Camera.SetYaw(st[4]);
                    if (st.Length > 5) screen.World.Camera.SetPitch(st[5]);
                };
                foreach (var (suffix, when) in new[] { ("a", 1.2), ("b", 1.8) })
                    After(3.0 + 2.0 * i + when).Timeout += () =>
                    {
                        tree.Root.GetViewport().GetTexture().GetImage().SavePng(Path.Combine(tour.Dir, $"stop_{n:00}_{suffix}.png"));
                        if (suffix == "b" && n == tour.Stops.Length - 1 && _quitWhenDone) tree.CreateTimer(0.5).Timeout += () => tree.Quit();
                    };
            }
        }
        if (_shots is { } shots)
        {
            Directory.CreateDirectory(shots.Dir);
            for (int i = 0; i < shots.Count; i++)
            {
                int n = i;
                After(1.0 + shots.Interval * i).Timeout += () =>
                {
                    var path = Path.Combine(shots.Dir, $"shot_{n:00}.png");
                    tree.Root.GetViewport().GetTexture().GetImage().SavePng(path);
                    GD.Print($"[H5] adventure shot {path}");
                    if (n == shots.Count - 1 && _quitWhenDone) tree.CreateTimer(0.5).Timeout += () => tree.Quit();
                };
            }
        }
    }

    /// <summary>Runs an action after the given number of rendered frames.</summary>
    sealed partial class AfterFrames(int frames, Action action) : Node
    {
        public override void _Process(double delta)
        {
            if (--frames > 0) return;
            action();
            QueueFree();
        }
    }

    public static void Start(string map, ulong seed)
    {
        try
        {
            var session = AdventureSession.Start(map, seed);
            session.TimeLimitMinutes = _timeLimit;
            var screen = AdventureScreen.Open(session);
            // The first frames after loading take seconds (GPU uploads); start test timers only
            // once rendering has settled so they fire in the intended order.
            screen.WhenLoaded(() => screen.AddChild(new AfterFrames(10, () => ScheduleTests(screen)) { Name = "TestScheduler" }));
        }
        catch (Exception e)
        {
            GD.PushError($"[H5] could not start adventure map '{map}': {e}");
            if (_quitWhenDone) ((SceneTree)Engine.GetMainLoop()).Quit(1);
        }
    }
}
