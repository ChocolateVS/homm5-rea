using System.Xml.Linq;
using Godot;
using H5.AdvNet;
using H5.Core.Ui;
using H5.Core.Xdb;
using H5.Rmg;
using H5Reborn.Ui;
using H5Reborn.Ui.Screens;

namespace H5Reborn.AdvNet;

/// <summary>
/// UI/RMGScreen, "Random Map Generator", built as the exe builds it (screen 0x00799b60): one row per entry of the
/// UIGameRoot <c>InfoRMGScreen</c> control table, cloned from the screen's templates by control type (ECT_COMBO 1 →
/// ComboTemplate 0x0079e350, ECT_SLIDER 2 → SliderTemplate, ECT_DIVIDER 3 → DividerTemplate 0x0079e2f0, ECT_CHECKBOX
/// 4 → CheckBoxTemplate 0x0079e6f0) and added to OptionsContainer. A combo row's CheckBox fixes its value: unchecked,
/// the combo is disabled (vf 0x2c 0x0079dcf0) and the option is random. Create generates the map with the ported
/// generator (src/H5.Rmg) and shows its minimap; Close hands the options back. All peers regenerate the same map from
/// these options and the seed. "Save Map" writes the generated map to the install's Maps folder (RmgMapSave).
/// </summary>
public partial class RmgDialog : UiScreen
{
    /// <summary>EP_* values (0x00518630).</summary>
    static readonly string[] Params =
    {
        "EP_NONE", "EP_MAP_SIZE", "EP_AMOUNT_OF_WATER", "EP_MONSTER_LEVEL", "EP_NUMBER_OF_PLAYERS", "EP_NUMBER_OF_MAP_LEVELS",
        "EP_CUSTOM_TEMPLATE", "EP_GENERATE_MINIMAP", "EP_TRUE_RANDOM_TOWNS", "EP_RESOURCE_LEVEL", "EP_EXP_LEVEL", "EP_GRAAL_ON_MAP",
        "EP_RACE_PLAYER_1", "EP_RACE_PLAYER_2", "EP_RACE_PLAYER_3", "EP_RACE_PLAYER_4",
        "EP_RACE_PLAYER_5", "EP_RACE_PLAYER_6", "EP_RACE_PLAYER_7", "EP_RACE_PLAYER_8",
    };
    const int MapSize = 1, Water = 2, Monsters = 3, Players = 4, Levels = 5, Custom = 6, Minimap = 7, RandomTowns = 8,
        Resources = 9, Experience = 10, Grail = 11, Race1 = 12;
    const string RootPath = "UI/UIGameRoot.(UIGameRoot).xdb";
    const string TextsPath = "UI/RMGScreen/Texts.(WindowRelatedTexts).xdb";

    sealed class Option
    {
        public int Param, Type;
        public UiNode Row = null!;
        public UiNode? Check;
        public UiComboBox? Combo;
        public List<string> Items = new();
        public bool Checked => Check?.State > 0;          // 0x0079dca0 / 0x0079dd60: the button's state != 0
        public int Value => Combo?.Selected ?? 0;         // vf 0x28 0x0079dce0
        public bool Enabled = true;
    }

    readonly Action<RmgSettings, string> _done;
    readonly List<Option> _options = new();
    readonly H5Reborn.Adventure.ThumbnailSlideshow _minimap;
    List<RmgTemplate> _templates = new();
    RmgSettings? _generated;

    public RmgDialog(Action<RmgSettings, string> done) : base("UI/RMGScreen/RMGScreen.(WindowScreen).xdb")
    {
        _done = done;
        BuildOptions();
        // 0x00799b60: the four templates are hidden (vf 0x44(0)) once looked up; rows are their clones, the container's
        // items. Our container stacks every child of its border, so the templates leave the screen instead.
        foreach (var t in new[] { "SliderTemplate", "ComboTemplate", "DividerTemplate", "CheckBoxTemplate" })
            if (Find(t) is { } node) RemoveInstance(node);
        // The minimap object 0x0079d920 (built by 0x00799b60) runs the thumbnail slideshow 0x006f5520 over its two
        // windows; 0x0079d8b0 hands it the generated map's thumbnailImages with hold 6000 / fade 3000 ms.
        _minimap = new H5Reborn.Adventure.ThumbnailSlideshow(Find("Minimap"), Find("MinimapUnderground"));
        AddChild(_minimap);
        SetVisible("ProgressPanel", false);     // 0x00799b60 hides ProgressBarBox (vf 0x44(0)); the panel shows while generating
        SetVisible("ProgressBarBox", false);
        if (Find("SaveBtn") is { } save) save.Enabled = false;   // Save.(WindowMSButton).xdb: Enabled false until a map exists
        // MapNameEdit keeps its empty TextString: 0x00799b60 only looks it up (+0x1a4); Create fills an empty one with the
        // MapNamePattern name (RmgMapName), numbered past the Maps/RMG numbers 0x00798e40 scans here.
        _names = RmgMapName.Patterns.Load(Game.Instance.Xdb);
        try
        {
            _usedNumbers = RmgMapName.Scan(MapTagScan.Scan(Game.Instance.Fs, MapTagScan.UserMapFiles(Game.Instance.Install.Root), 0xffff0000u | CustomMapList.Generated)
                .Select(e => (e.Name, e.MapXdbPath)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _usedNumbers = new(); }
        Bus.On("create", Generate);
        Bus.On("back", Close);
        Bus.On("save", SaveMap);
        Update();
    }

    static string Text(string? href) =>
        string.IsNullOrEmpty(href) ? "" : AdvNetScreens.Text(XdbRef.Parse(href, RootPath).Path).Trim();

    void BuildOptions()
    {
        if (Find("OptionsContainer") is not UiScrollableContainer box) return;
        var table = Game.Instance.Xdb.Load(RootPath).Root?.Element("InfoRMGScreen")?.Element("Controls");
        if (table == null) return;
        var templates = new Dictionary<int, string> { [1] = "ComboTemplate", [2] = "SliderTemplate", [3] = "DividerTemplate", [4] = "CheckBoxTemplate" };
        int n = 0;
        foreach (var it in table.Elements("Item"))
        {
            int param = Array.IndexOf(Params, (string?)it.Element("Param") ?? "");
            int type = ((string?)it.Element("ControlType")) switch { "ECT_COMBO" => 1, "ECT_SLIDER" => 2, "ECT_DIVIDER" => 3, "ECT_CHECKBOX" => 4, _ => 0 };
            // 0x00799b60: an unknown type gets no row; ECT_SLIDER (0x0079b710) clones its template but no table entry uses it.
            if (type == 0 || type == 2 || !templates.TryGetValue(type, out var tname) || Find(tname) is not { } template) continue;
            var row = Instantiate(template.Window, box.Window, new Int2(0, 0), $"option{n++}");
            row.Visible = true;
            var o = new Option { Param = Math.Max(param, 0), Type = type, Row = row };
            string Href(string el) => (string?)it.Element(el)?.Attribute("href") ?? "";
            if (type != 3)
            {
                o.Check = Child(row, "CheckBox");
                o.Check?.SetTooltip(Text(Href("CheckBoxTooltipFileRef")));
                Child(row, type == 1 ? "ComboAndView" : "CheckBoxView")?.SetTooltip(Text(Href("MainTooltipFileRef")));
                Child(row, "NameView")?.SetValue("name", Text(Href("NameFileRef")));
                if (o.Check != null)
                {
                    var opt = o;
                    o.Check.Clicked += _ => CheckClicked(opt);
                }
            }
            if (type == 1)
            {
                o.Combo = Child(row, "Combo") as UiComboBox;
                o.Items = it.Element("Items")?.Elements("Item").Select(i => Text((string?)i.Element("TextFileRef")?.Attribute("href"))).ToList() ?? new();
                o.Combo?.SetItems(o.Items, o.Items.Count > 0 ? 0 : -1);
                if (o.Combo != null) o.Combo.SelectionChanged += _ => { _generated = null; Update(); };
            }
            box.AddItem(row);
            _options.Add(o);
        }
    }

    UiNode? Child(UiNode row, string name)
    {
        var w = row.Window.Descendants().FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        return w == null ? null : NodeOf(w);
    }

    Option? Get(int param) => _options.FirstOrDefault(o => o.Param == param);

    /// <summary>
    /// change_option_check (0x007995b0): the custom-template row, unchecked, first asks T_USE_CUSTOM_TEMPLATE_HEADER /
    /// _QUESTION (0x00679150); any other row toggles its check (vf 0x24). Then 0x00799500.
    /// </summary>
    void CheckClicked(Option o)
    {
        if (o.Check == null) return;
        // Our button may already have changed its own state on the click; the exe's handler sets it from the old one.
        bool wasChecked = o.Check.Window.AutoChangeState ? !o.Checked : o.Checked;
        if (o.Param == Custom && !wasChecked)
        {
            o.Check.SetState(0);
            string head = UiGameRoot.RelatedTextAt(TextsPath, "T_USE_CUSTOM_TEMPLATE_HEADER") ?? "";
            string q = UiGameRoot.RelatedTextAt(TextsPath, "T_USE_CUSTOM_TEMPLATE_QUESTION") ?? "";
            // The box carries the message 0x17377c02 (EDX at 0x0079970c); on Yes the screen's handler 0x00799ab0 checks the
            // type-6 row (vf 0x24(1)) and runs 0x00799500.
            H5Reborn.Adventure.AdvDialogs.YesNo(this, head, q, null, yes => { if (yes) { o.Check.SetState(1); Changed(); } });
            return;
        }
        o.Check.SetState(wasChecked ? 0 : 1);
        Changed();
    }

    void Changed() { _generated = null; Update(); }

    /// <summary>
    /// 0x00799500: the state is read back (0x00797520: the race rows are enabled only with a fixed number of players,
    /// True Random Towns off and the player index below that number, and unchecked when disabled); with the
    /// custom-template row checked its combo gets the templates 0x0090c880 lists for the options (0x00798160,
    /// combo vf 0x30 0x0079e900: same names keep the selection, else item 0); then every row's vf 0x2c.
    /// </summary>
    void Update()
    {
        var players = Get(Players);
        bool randomTowns = Get(RandomTowns)?.Checked == true;
        for (int i = 0; i < 8; i++)
            if (Get(Race1 + i) is { } race)
            {
                // vf 0x34 (0x0079dd20) enables the check box and the combo; a disabled row is unchecked (vf 0x24(0)).
                race.Enabled = players != null && players.Checked && !randomTowns && i < players.Value + 2;
                if (!race.Enabled) race.Check?.SetState(0);
                if (race.Check != null) race.Check.Enabled = race.Enabled;
            }
        if (Get(Custom) is { Checked: true } custom && custom.Combo != null)
        {
            var o = InitialParams();
            // One item per template file, showing its Name (0x00798160: SRMGTemplate +0x50).
            var list = Listed(o);
            if (!list.SequenceEqual(_templates))
            {
                _templates = list;
                custom.Combo.SetItems(list.Select(t => t.Name).ToList(), list.Count > 0 ? 0 : -1);
            }
        }
        foreach (var o in _options)
            if (o.Combo != null) o.Combo.Enabled = o.Checked && o.Enabled;    // 0x0079dcf0
    }

    /// <summary>
    /// 0x00799230: the screen state as the generator's InitialParams. Unchecked rows are random (size, underground,
    /// players, water, monsters); a value outside the list falls back to 1 (size, monsters), 0 (water: item 1 is 2),
    /// 2 (resources, experience); players = item + 2; PlayersInfo only with fixed players and True Random Towns off,
    /// race = the row's item + 2 whether or not it is checked (3..10, else 1 random).
    /// </summary>
    RmgOptions InitialParams()
    {
        int V(int p, int lo, int hi, int fallback) { int v = Get(p)?.Value ?? fallback; return v < lo || v > hi ? fallback : v; }
        bool Fixed(int p) => Get(p)?.Checked == true;
        int water = Get(Water)?.Value ?? 0;
        water = water == 1 ? 2 : water is < 0 or > 2 ? 0 : water;
        var o = new RmgOptions
        {
            Size = V(MapSize, 0, 6, 1), RandomSize = !Fixed(MapSize),
            Underground = (Get(Levels)?.Value ?? 0) > 0, RandomUnderground = !Fixed(Levels),
            Players = (Get(Players)?.Value ?? 0) + 2, RandomPlayers = !Fixed(Players),
            WaterAmount = water, RandomWater = !Fixed(Water),
            MonsterLevel = V(Monsters, 0, 4, 1), RandomMonsterLevel = !Fixed(Monsters),
            ResourceLevel = V(Resources, 0, 4, 2), ExpLevel = V(Experience, 0, 4, 2),
            Grail = Fixed(Grail), RandomTowns = Fixed(RandomTowns),
        };
        if (!o.RandomPlayers && !o.RandomTowns)
            for (int i = 0; i < o.Players; i++)
            {
                int race = (Get(Race1 + i)?.Value ?? 0) + 2;
                o.PlayerRaces.Add(race is < 3 or > 10 ? 1 : race);
            }
        return o;
    }

    /// <summary>
    /// 0x0090c880 for the screen's options: every template file whose limits admit them, in the resource listing order
    /// of RMG/Templates (<see cref="RmgDatabase.Listing"/>, IDb vf 0x24 = 0x00c6d200 over the combiner VFS).
    /// </summary>
    static List<RmgTemplate> Listed(RmgOptions o) => AdvNetGame.Maps.Rmg.Listing
        .Where(t => t.ListedFor(o.RandomSize ? null : o.Size, o.RandomUnderground ? null : o.Underground, o.WaterAmount != 0, o.RandomPlayers ? null : o.Players))
        .ToList();

    internal void GenerateForTest()
    {
        // Dev/test hook: H5_RMG_CHECKALL=1 checks every row (fixed values) before generating.
        if (System.Environment.GetEnvironmentVariable("H5_RMG_CHECKALL") == "1") CheckAllForTest();
        _sync = true;
        Generate();
        _sync = false;
    }

    internal void CheckAllForTest()
    {
        foreach (var o in _options) if (o.Check != null && o.Param != Custom) o.Check.SetState(1);
        Changed();
    }

    /// <summary>
    /// Create (0x007993a0): the template is the custom combo's item when that row is checked, else a random one of
    /// those 0x0090c880 lists for the options (FUN_00b25910() % n); the seed is time(); EP_GENERATE_MINIMAP decides
    /// whether the minimap is made (InitialParams +0x94 = not checked).
    /// </summary>
    void Generate()
    {
        var o = InitialParams();
        var listed = Listed(o);
        var custom = Get(Custom);
        var db = AdvNetGame.Maps.Rmg;
        o.Template = custom is { Checked: true, Combo: { Selected: >= 0 } c } && c.Selected < _templates.Count ? db.KeyOf(_templates[c.Selected])
            : listed.Count > 0 ? db.KeyOf(listed[(int)(GD.Randi() % (uint)listed.Count)]) : "";
        if (o.Template.Length == 0)
        {
            UiNavigator.ShowOverlay(new MessageNotice(AdvNetScreens.Text("UI/RMGScreen/NoTemplatesText.txt")));
            return;
        }
        o.Seed = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() & int.MaxValue) | 1;
        bool minimap = Get(Minimap)?.Checked == true;
        if (_busy) return;
        bool autoName = FillDefaultName();
        GenerationStarted();
        var fs = Game.Instance.Fs;
        bool sync = _sync;
        // The exe generates inside one frame (screen step 0x0079a760 state 1 → 0x00799780) and repaints the screen from
        // the progress callback (0x007977d0); Godot draws only between frames, so the generation runs on a worker and
        // the bar is set from the main loop. The screen takes no input meanwhile, as in the exe's single frame.
        (H5.Adventure.Map.AdvMap Map, List<uint[]> Minimaps, RmgResult Result) Work()
        {
            var gen = new RmgGenerator(AdvNetGame.Maps.Rmg, o) { Progress = sync ? null : p => Callable.From(() => OnProgress(p)).CallDeferred() };
            var xdb = new XdbLoader(fs);     // the worker's own loader (PakFileSystem reads are thread-safe)
            var result = gen.Generate();
            var map = result.ToAdvMap(new H5.Adventure.Map.SharedCatalog(xdb));
            // 0x0090a380: with EP_GENERATE_MINIMAP unchecked the map is saved without minimap textures.
            var src = new RmgMinimap.Sources(xdb);
            var images = minimap ? RmgMinimap.Floors(map).Select(f => RmgMinimap.Build(map, f, src)).ToList() : new List<uint[]>();
            // 0x0090e7e0 after 86 ("finished creating map"): the save 0x0090a980 (ours: the map and its minimaps above),
            // then 93 ("map saved"); the temp database destroyed (0x0092acf0, ours has none), then 99.
            gen.Progress?.Invoke(93);
            gen.Progress?.Invoke(99);
            return (map, images, result);
        }
        void Done((H5.Adventure.Map.AdvMap Map, List<uint[]> Minimaps, RmgResult Result)? r, Exception? e)
        {
            _busy = false;
            GenerationFinished();
            if (e != null)
            {
                // 0x00799a65: a failed generation clears the name the screen filled in (+0x3c4 still clear).
                if (autoName && Find("MapNameEdit") is UiEditLine edit) edit.Value = "";
                UiNavigator.ShowOverlay(new MessageNotice(e.Message));
                return;
            }
            // 0x0079d8b0: the minimap shows the saved map's thumbnailImages, hold 6000 / fade 3000 ms.
            _minimap.SetImages(r!.Value.Minimaps.Select(px => (Texture2D)ImageTexture.CreateFromImage(H5Reborn.Adventure.MapThumbnails.ToImage(px))).ToList(), 6000, 3000);
            _generated = RmgSettings.From(o);
            _result = r.Value.Result;
            _resultMinimap = minimap;
            _earlierSaves.Clear();
            _generatedAt = DateTime.Now;
            _guid = Guid.NewGuid().ToString().ToUpperInvariant();
            if (Find("SaveBtn") is { } save) save.Enabled = true;
        }
        if (_sync)
        {
            try { Done(Work(), null); } catch (Exception e) { Done(null, e); }
            return;
        }
        _busy = true;
        System.Threading.Tasks.Task.Run(() =>
        {
            try { var r = Work(); Callable.From(() => Done(r, null)).CallDeferred(); }
            catch (Exception e) { Callable.From(() => Done(null, e)).CallDeferred(); }
        });
    }

    bool _busy, _sync;
    readonly RmgMapName.Patterns _names;
    readonly HashSet<int> _usedNumbers;
    string _fallbackFile = "";   // +0x258, empty until Create names the map

    string MapNameText => (Find("MapNameEdit") as UiEditLine)?.Value ?? "";

    /// <summary>
    /// Create 0x00799780: with MapNameEdit empty, n = the first number ≥ 1 not used (0x00798110(0)), the edit gets the
    /// 0x00797b70 name (MaxLength 60, the edit's own cut 0x00c3ee80) and +0x258 the GoodMapFileNamePattern name of n.
    /// The edit's vf 8 runs its SequienceOnTextChanged (map_name_changed → 0x00798400 sets +0x3c4), so a later Create
    /// keeps the name; the numbers change only by a save. Returns whether the name was filled.
    /// </summary>
    bool FillDefaultName()
    {
        if (MapNameText.Length > 0 || Find("MapNameEdit") is not UiEditLine edit) return false;
        int n = RmgMapName.FirstFree(_usedNumbers);
        RmgMapName.Row R(int param, string ep) =>
            Get(param) is { Checked: true } o ? new(true, _names.Internal(ep, o.Value)) : new(false, "");
        var name = RmgMapName.MapName(_names.MapName, _names.CustomTemplate, Get(Custom)?.Checked == true,
            R(MapSize, "EP_MAP_SIZE"), R(Levels, "EP_NUMBER_OF_MAP_LEVELS"), R(Monsters, "EP_MONSTER_LEVEL"), R(Players, "EP_NUMBER_OF_PLAYERS"), n);
        edit.Value = name.Length > edit.MaxLength ? name[..edit.MaxLength] : name;
        _fallbackFile = RmgMapName.FileName(_names.GoodFileName, n);
        return true;
    }
    RmgResult? _result;
    bool _resultMinimap;
    readonly List<(string Name, DateTime Time)> _earlierSaves = new();
    DateTime _generatedAt;
    string _guid = "";

    /// <summary>
    /// Save Map (0x00798790 → 0x00798530 → 0x00908da0): the name in MapNameEdit; the .h5m goes to the install's Maps
    /// folder under RmgMapSave.FileName of the name, else the +0x258 name (".1", ".2" … while taken); with neither the
    /// exe saves nothing (+0x240 empty), and an empty map name takes the file name. After a save the trailing numbers of
    /// both join the used set (0x00798420). Each save of the same map
    /// adds its caption files (RmgSaveInfo.Saves; the earlier saves' keep their names and times). Below 10 MB free the save
    /// is refused (NotEnoughDiskSpace texts).
    /// </summary>
    void SaveMap()
    {
        if (_busy || _result == null) return;
        var name = MapNameText;
        var file = RmgMapSave.FileName(name) ?? _fallbackFile;
        if (file.Length == 0) return;
        if (name.Length == 0) name = file;
        try
        {
            var dir = H5.Core.IO.InstallPath.ResolveOrCombine(Game.Instance.Install.Root, "Maps");
            var now = DateTime.Now;
            var info = new RmgSaveInfo(name, _guid, _resultMinimap, _earlierSaves.Count + 1, _earlierSaves.ToList(), _generatedAt);
            var path = RmgMapSave.Save(_result, info, new XdbLoader(Game.Instance.Fs), dir, now, _fallbackFile);
            if (path == null) { UiNavigator.ShowOverlay(new MessageNotice(AdvNetScreens.Text("UI/RMGScreen/NotEnoughDiskSpaceText.txt"))); return; }
            RmgMapName.AddNumbers(_usedNumbers, file, name);
            _earlierSaves.Add((name, now));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UiNavigator.ShowOverlay(new MessageNotice(AdvNetScreens.Text("UI/RMGScreen/CantSaveMapText.txt")));
        }
    }
    float _progress;

    /// <summary>0x00796e20, before generating: the minimap windows hidden (0x0079d860(0)), ProgressPanel and ProgressBarBox shown, the bar at 0, the last reported value (+0x3d0) 0.</summary>
    void GenerationStarted()
    {
        SetVisible("Minimap", false);
        SetVisible("MinimapUnderground", false);
        SetVisible("ProgressPanel", true);
        SetVisible("ProgressBarBox", true);
        if (Find("ProgressBar") is { } bar) H5Reborn.Hero.HeroScreen.SetProgress(bar, 0);
        _progress = 0;
    }

    /// <summary>0x00796e80, after: the minimap windows shown again (0x0079d860(1)), the panel and the box hidden, +0x3d0 = 0.</summary>
    void GenerationFinished()
    {
        SetVisible("Minimap", true);
        SetVisible("MinimapUnderground", true);
        SetVisible("ProgressPanel", false);
        SetVisible("ProgressBarBox", false);
        _progress = 0;
    }

    /// <summary>
    /// The screen's progress callback 0x00797850: v = max(0, min(percent · 0.01f, 1)); only when v − last ≥ 0.002f the
    /// bar (+0x220, vf 0) is set to v, the value kept and the screen repainted.
    /// </summary>
    void OnProgress(int percent)
    {
        float v = Math.Max(0f, Math.Min((float)percent * 0.01f, 1f));
        if (v - _progress < 0.002f) return;
        if (Find("ProgressBar") is { } bar) H5Reborn.Hero.HeroScreen.SetProgress(bar, v);
        _progress = v;
    }

    void Close()
    {
        if (_busy) return;
        UiNavigator.CloseOverlay(this);
        if (_generated != null)
        {
            var name = MapNameText;
            _done(_generated, $"{name} ({_generated.Template})");
        }
    }
}
