using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Godot;
using H5.Core.Ui;
using H5Reborn.Options;
using H5Reborn.Ui;

namespace H5Reborn.Profiles;

/// <summary>
/// Hall of Fame data from UI/UIGameRoot → HallOfFame: the default results shown before
/// any game is won (Single/CampaignDefaultResults), the creature icon earned by a score
/// (Ranks, by SingleMinPointCount/CampaignMinPointCount), and the score factors for map
/// size and difficulty (MapSizes/uiDifficulties PointFactor). Results are kept per
/// profile in user://profiles/&lt;name&gt;/halloffame.json (the original's HallOfFame.sav).
/// </summary>
public sealed class HallOfFame
{
    public const string RootPath = "UI/UIGameRoot.(UIGameRoot).xdb";
    public const int MaxEntries = 10;

    public sealed class Entry
    {
        public string Name { get; set; } = "";
        public int Days { get; set; }
        public int Points { get; set; }
        public bool Campaign { get; set; }
        /// <summary>Scenario/campaign shown in the filter combo ("&lt;size&gt; - &lt;name&gt;").</summary>
        public string Scenario { get; set; } = "";
        public string Info { get; set; } = "";
        public bool Default { get; set; }
    }

    public List<(string Name, int Points)> SingleDefaults = new(), CampaignDefaults = new();
    public List<(string Creature, int Single, int Campaign)> Ranks = new();
    public Dictionary<string, (string Short, float Factor)> MapSizes = new();
    public float[] DifficultyFactors = { 0.8f, 1f, 1.2f, 1.4f };
    /// <summary>uiDifficulties PointFactor by UIDifficulty (UI_GAME_DIFFICULTY_EASY = 0 … HEROIC = 3, types.xml order).</summary>
    public Dictionary<int, float> DifficultyFactorById = new();
    /// <summary>UIGameRoot MapSizeTable rows (Size enum E_MAP_TINY_SIZE = 0 …, MaxSize) in table order (007c4ef0).</summary>
    public List<(int Size, int MaxSize)> SizeTable = new();
    /// <summary>CampaignPrefixFileRef / UserCampaignPrefixFileRef (HallOfFame +0x40 / +0x4c, 0068d670): "C" / "U".</summary>
    public string CampaignPrefix = "", UserCampaignPrefix = "";

    public static readonly string[] SizeEnums =
        { "E_MAP_TINY_SIZE", "E_MAP_SMALL_SIZE", "E_MAP_MEDIUM_SIZE", "E_MAP_LARGE_SIZE", "E_MAP_EXTRALARGE_SIZE", "E_MAP_HUGE_SIZE", "E_MAP_IMPOSSIBLE_SIZE" };
    static readonly string[] UiDifficultyIds = { "UI_GAME_DIFFICULTY_EASY", "UI_GAME_DIFFICULTY_NORMAL", "UI_GAME_DIFFICULTY_HARD", "UI_GAME_DIFFICULTY_HEROIC" };

    static HallOfFame? _data;
    public static HallOfFame Data => _data ??= Load();

    static HallOfFame Load()
    {
        var h = new HallOfFame();
        var xdb = Game.Instance.Xdb;
        var root = xdb.Load(RootPath).Root?.Element("HallOfFame");
        if (root == null) return h;
        string Text(XElement? e) => xdb.ReadText((string?)e?.Attribute("href"), RootPath)?.Trim() ?? "";
        static int I(XElement? e) => int.TryParse(e?.Value, out var v) ? v : 0;
        static float F(XElement? e) => float.TryParse(e?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 1;
        foreach (var it in root.Element("SingleDefaultResults")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            h.SingleDefaults.Add((Text(it.Element("NameFileRef")), I(it.Element("PointCount"))));
        foreach (var it in root.Element("CampaignDefaultResults")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            h.CampaignDefaults.Add((Text(it.Element("NameFileRef")), I(it.Element("PointCount"))));
        foreach (var it in root.Element("Ranks")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            h.Ranks.Add(((string?)it.Element("CreatureType") ?? "", I(it.Element("SingleMinPointCount")), I(it.Element("CampaignMinPointCount"))));
        foreach (var it in root.Element("MapSizes")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            h.MapSizes[(string?)it.Element("Size") ?? ""] = (Text(it.Element("ShortNameFileRef")), F(it.Element("PointFactor")));
        var diffs = root.Element("uiDifficulties")?.Elements("Item").Select(e => F(e.Element("PointFactor"))).ToArray();
        if (diffs is { Length: 4 }) h.DifficultyFactors = diffs;
        foreach (var it in root.Element("uiDifficulties")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            if (Array.IndexOf(UiDifficultyIds, (string?)it.Element("UIDifficulty")) is var id and >= 0)
                h.DifficultyFactorById.TryAdd(id, F(it.Element("PointFactor")));
        foreach (var it in xdb.Load(RootPath).Root?.Element("MapSizeTable")?.Element("Items")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            if (Array.IndexOf(SizeEnums, (string?)it.Element("Size")) is var sz and >= 0)
                h.SizeTable.Add((sz, I(it.Element("MaxSize"))));
        h.CampaignPrefix = Text(root.Element("CampaignPrefixFileRef"));
        h.UserCampaignPrefix = Text(root.Element("UserCampaignPrefixFileRef"));
        return h;
    }

    /// <summary>The creature whose icon a score earns (highest rank whose minimum is reached).</summary>
    public string CreatureFor(int points, bool campaign) =>
        Ranks.LastOrDefault(r => points >= (campaign ? r.Campaign : r.Single)).Creature is { Length: > 0 } c ? c : "CREATURE_PEASANT";

    /// <summary>
    /// A win's points (0068d3e0, <see cref="H5.Adventure.Engine.HallOfFameScore"/>): <paramref name="days"/> is the
    /// world's 0-based day counter, the factors the data's MapSizes (by Size enum) and uiDifficulties (by UIDifficulty);
    /// 1 for an id the data does not list (0068d360 / 0068d3a0).
    /// </summary>
    public int Points(int days, int sizeEnum, int uiDifficulty) =>
        H5.Adventure.Engine.HallOfFameScore.Points(days,
            sizeEnum >= 0 && sizeEnum < SizeEnums.Length && MapSizes.TryGetValue(SizeEnums[sizeEnum], out var s) ? s.Factor : 1f,
            DifficultyFactorById.TryGetValue(uiDifficulty, out var d) ? d : 1f);

    /// <summary>The map size enum of a map's tiles (007c4ef0).</summary>
    public int SizeOf(int tileX, int tileY) => H5.Adventure.Engine.HallOfFameScore.MapSize(tileX, tileY, SizeTable);

    /// <summary>The size's ShortNameFileRef ("S", "M" …: the single-scenario entry prefix, 0068d4a0).</summary>
    public string SizeShort(int sizeEnum) =>
        sizeEnum >= 0 && sizeEnum < SizeEnums.Length && MapSizes.TryGetValue(SizeEnums[sizeEnum], out var s) ? s.Short : "";

    /// <summary>
    /// A result kept by <see cref="Record"/> that the Hall of Fame opens on next (CCreateHallOfFameScreen queued by
    /// 0068a200 from 007760e0 / 00693370; 0068b210 picks the Single / Campaign bookmark by the result's kind and
    /// 0068a7c0 shows the result's scenario entry, scrolled to the result's rank).
    /// </summary>
    public static (bool Campaign, string Label, int Rank)? Pending;

    public static string LabelOf(Entry e) => e.Info.Length > 0 ? $"{e.Info} - {e.Scenario}" : e.Scenario;

    // ---------------------------------------------------------------- per-profile results

    static string FilePath => $"{ProfileManager.CurrentDir}/halloffame.json";

    public static List<Entry> Results()
    {
        var list = new List<Entry>();
        if (Godot.FileAccess.FileExists(FilePath))
        {
            try { list = JsonSerializer.Deserialize<List<Entry>>(Godot.FileAccess.GetFileAsString(FilePath)) ?? new(); }
            catch (JsonException e) { GD.PushWarning($"[H5] hall of fame: {e.Message}"); }
        }
        if (!list.Any(e => !e.Campaign)) list.AddRange(Data.SingleDefaults.Select(d => new Entry { Name = d.Name, Points = d.Points, Default = true }));
        if (!list.Any(e => e.Campaign)) list.AddRange(Data.CampaignDefaults.Select(d => new Entry { Name = d.Name, Points = d.Points, Campaign = true, Default = true }));
        return list;
    }

    /// <summary>
    /// Adds a result to its scenario entry (0068d9e0: one entry per map / campaign, keyed by kind, prefix and name;
    /// appended, sorted by points (00690180) and cut to ten (0068d8e0)). Returns the result's 0-based rank in its
    /// entry, or -1 when it did not stay. The sort (00690180, a merge sort with 0068fa30's order) puts more points first
    /// and, for equal points, the lower insertion number (+0x3c, the Hall of Fame's counter +0x10 at 0068d9e0) first: a
    /// new result goes after the ones with the same points; ranks +0 are renumbered 1.. (0068d8e0).
    /// </summary>
    /// <remarks>
    /// An entry starts with its default results (0068dc10, run when the entry is made and by Clear through 0068e180 /
    /// 0068e240): <paramref name="defaults"/> from <see cref="DefaultResults"/>, seeded here when the entry holds no
    /// result yet, ahead of the new one (equal points keep the defaults first).
    /// </remarks>
    public static int Record(Entry entry, IEnumerable<Entry>? defaults = null)
    {
        var list = Results().Where(e => !e.Default).ToList();
        bool Same(Entry e) => e.Campaign == entry.Campaign && LabelOf(e) == LabelOf(entry);
        var seeded = list.Any(Same) ? Enumerable.Empty<Entry>() : defaults ?? Enumerable.Empty<Entry>();
        var group = list.Where(Same).Concat(seeded).Append(entry).OrderByDescending(e => e.Points).Take(MaxEntries).ToList();
        Save(list.Where(e => !Same(e)).Concat(group).ToList());
        return group.IndexOf(entry);
    }

    /// <summary>
    /// An entry's default results (0068dc10): per item of <paramref name="items"/> (UIGameRoot Single / CampaignDefaultResults,
    /// or a campaign's CustomHallOfFameResults — 0068d810), named by its NameFileRef, points = PointCount · maps, days =
    /// the sum over the entry's maps of <see cref="H5.Adventure.Engine.HallOfFameScore.DefaultDays"/> with the map size's
    /// PointFactor (UIGameRoot MapSizes, 1 when missing).
    /// </summary>
    public IEnumerable<Entry> DefaultResults(IReadOnlyList<(string Name, int Points)> items, IReadOnlyList<int> sizes, bool campaign, string info, string scenario) =>
        items.Select(d => new Entry
        {
            Name = d.Name, Campaign = campaign, Info = info, Scenario = scenario,
            Points = d.Points * sizes.Count,
            Days = sizes.Sum(sz => H5.Adventure.Engine.HallOfFameScore.DefaultDays(d.Points,
                sz >= 0 && sz < SizeEnums.Length && MapSizes.TryGetValue(SizeEnums[sz], out var f) ? f.Factor : 1f)),
        }).ToList();

    public static void Clear() => Save(new List<Entry>());

    static void Save(List<Entry> list)
    {
        DirAccess.MakeDirRecursiveAbsolute(ProfileManager.CurrentDir);
        using var f = Godot.FileAccess.Open(FilePath, Godot.FileAccess.ModeFlags.Write);
        f?.StoreString(JsonSerializer.Serialize(list.Where(e => !e.Default).ToList(), new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// UI/HallOfFame: Single Scenario / Campaign bookmarks, the ranked table, the scenario filter combo, Clear
/// (UI/MainMenu2/HallOfFame/MsgBoxClear*) and Close. The table (0068a7c0) is the PlayersCont scrollable container with
/// one copy of its PlayersItem template per result (container vf 8): RankItemView / NameItemView / DaysItemView /
/// PointsItemView value = the result's rank (+0, "%d"), name (+4), days (+0x10, "%d") and points (+0x14, "%d"), PictureItem
/// the rank creature's icon (+0x40) with its name as `creature` (+0x48, TTPictureItem). Then the container scrolls
/// (00887910): to the given rank's row at the top as far as the range allows (vf 0x20 = 00887b10, after a kept result),
/// else just enough to show the first row whose name is the current profile's (vf 0x1c = 00887ab0, 0068aea0).
/// </summary>
public partial class HallOfFameScreen : UiScreen
{
    const string Dir = "UI/MainMenu2/HallOfFame/";
    readonly Action _close;
    bool _campaign;
    string? _filter;
    int _rank = -1;

    public HallOfFameScreen(Action close) : base("UI/HallOfFame.(WindowScreen).xdb")
    {
        _close = close;
        if (Find("PlayersItem") is { } tpl) tpl.Visible = tpl.Window.Visible = false;
        Bus.On("close", () => _close());
        // H5_Game.exe 0068b8da: bookmark01 → 0068b2d0 (list 0, the campaigns: 0068e180 clears it with the campaign
        // defaults), bookmark02 → 0068b320 (list 1, single scenarios). The clicked tab goes to state 0 (Active, no
        // command) and the other to state 1 (Passive, which carries its command). These were swapped, so each tab sat
        // in the state with no command for the list it stood for and neither tab did anything.
        Bus.On("bookmark01", () => Show(true));
        Bus.On("bookmark02", () => Show(false));
        Bus.On("clear", () => MessageBoxes.YesNo(this, T("MsgBoxClearHeader.txt", "Clear All Results"),
            T("MsgBoxClearText.txt", "Clear All Results. Are You sure?"), yes => { if (yes) { HallOfFame.Clear(); Show(_campaign); } }));
        if (Find("ScenarioListComboBox") is UiComboBox combo)
            combo.SelectionChanged += i => { _filter = i <= 0 ? null : combo.Items[i]; Refresh(); };
        if (HallOfFame.Pending is { } p)
        {
            HallOfFame.Pending = null;
            Show(p.Campaign);
            if (Find("ScenarioListComboBox") is UiComboBox c && c.Items.IndexOf(p.Label) is var i and > 0)
            {
                c.SetItems(c.Items.ToList(), i);
                _filter = p.Label;
                _rank = p.Rank;
                Refresh();
                _rank = -1;
            }
        }
        else Show(false);
    }

    static string T(string file, string fallback) => UiResources.Instance.Text(Dir + file)?.Trim() is { Length: > 0 } t ? t : fallback;

    void Show(bool campaign)
    {
        _campaign = campaign;
        _filter = null;
        if (Find("Bookmark01Btn") is { } b1) b1.SetState(campaign ? 0 : 1);
        if (Find("Bookmark02Btn") is { } b2) b2.SetState(campaign ? 1 : 0);
        var entries = HallOfFame.Results().Where(e => e.Campaign == campaign).ToList();
        if (Find("ScenarioListComboBox") is UiComboBox combo)
        {
            var names = new List<string> { campaign ? T("CategoryCampaign.txt", "Campaign") : T("CategorySingle.txt", "Single Scenario") };
            names.AddRange(entries.Where(e => e.Scenario.Length > 0).Select(e => e.Info.Length > 0 ? $"{e.Info} - {e.Scenario}" : e.Scenario).Distinct());
            combo.SetItems(names, 0);
        }
        Refresh();
    }

    readonly List<UiNode> _rows = new();

    void Refresh()
    {
        var entries = HallOfFame.Results().Where(e => e.Campaign == _campaign)
            .Where(e => _filter == null || (e.Info.Length > 0 ? $"{e.Info} - {e.Scenario}" : e.Scenario) == _filter)
            .OrderByDescending(e => e.Points).Take(HallOfFame.MaxEntries).ToList();
        if (Find("PlayersCont") is not UiScrollableContainer list || Find("PlayersItem") is not { } tpl) return;
        list.ClearItems();
        foreach (var r in _rows) RemoveInstance(r);
        _rows.Clear();
        var tip = UiResources.Instance.Text(Dir + "TTPictureItem.txt");
        UiNode? mine = null;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var row = Instantiate(tpl.Window, list.Window, Int2.Zero);
            _rows.Add(row);
            void Value(string name, string value) { if (row.Window.Find(name) is { } w && NodeOf(w) is { } n) n.SetValue("value", value); }
            Value("RankItemView", (i + 1).ToString());
            Value("NameItemView", e.Name.Replace('<', '‹').Replace('>', '›'));
            Value("DaysItemView", e.Default ? "" : e.Days.ToString());
            Value("PointsItemView", e.Points.ToString());
            if (row.Window.Find("PictureItem") is { } pw && NodeOf(pw) is { } pic)
            {
                var creature = HallOfFame.Data.CreatureFor(e.Points, _campaign);
                if (Icon(creature) is { } tex)
                    pic.AddChild(new TextureRect
                    {
                        Texture = tex, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore,
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                    });
                var name = Game.Instance.Db.Creatures.TryGetValue(creature, out var cd) && cd.Name.Length > 0 ? cd.Name : creature;
                if (tip is { Length: > 0 }) pic.SetTooltip(tip.Replace("<value=creature>", name));
            }
            list.AddItem(row);
            if (mine == null && !e.Default && e.Name == ProfileManager.CurrentName) mine = row;
        }
        var target = _rank >= 0 && _rank < _rows.Count ? _rows[_rank] : mine;
        if (target != null) ScrollTo(list, _rows.IndexOf(target), toTop: _rank >= 0);
    }

    /// <summary>
    /// 00887910 with mode 1 (vf 0x20): the row's top becomes the scroll position, clamped to the range; mode 0 (vf 0x1c):
    /// unchanged while the row is fully visible, else the least scroll that shows it.
    /// </summary>
    void ScrollTo(UiScrollableContainer list, int index, bool toTop)
    {
        Callable.From(() =>
        {
            if (!IsInstanceValid(list) || list.Border == null || index < 0 || index >= list.Items.Count) return;
            float top = 0;
            for (int k = 0; k < index; k++) top += list.Items[k].Window.Rect.H;
            float h = list.Items[index].Window.Rect.H, view = list.Border.Window.Rect.H, total = top;
            for (int k = index; k < list.Items.Count; k++) total += list.Items[k].Window.Rect.H;
            float pos = list.ScrollPosition, max = Math.Max(0, total - view);
            if (toTop) pos = Math.Min(top, max);
            else if (top < pos) pos = top;
            else if (top + h > pos + view) pos = top + h - view;
            list.ScrollPosition = pos;
        }).CallDeferred();
    }

    static readonly Dictionary<string, Texture2D?> _icons = new();

    static Texture2D? Icon(string creature)
    {
        if (_icons.TryGetValue(creature, out var t)) return t;
        t = Combat.CombatIcons.Creature(creature, large: false) is { } icon ? UiResources.Instance.Texture(icon) : null;
        _icons[creature] = t;
        return t;
    }
}
