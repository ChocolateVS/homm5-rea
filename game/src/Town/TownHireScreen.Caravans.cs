using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Ui;
using H5Reborn.Ui;

namespace H5Reborn.Town;

/// <summary>
/// The hire screen's caravan tabs (TotE; 006e23a0 builds them, 006e0b70 / 006e0f70 the tab bar):
///   • hire_from_castles / hire_from_dwellings: the sources of 00ce6110 split into towns and dwellings, one
///     caravan_hire_item_template row per source dwelling level (town: base / upgrade / alternative columns, as the
///     town's own rows; dwelling: one creature), definition caravan_hire_definition (count, +growth, Days: the source's
///     days, 006db6b0); the dial buys into a caravan to this town (CPurchaseCreaturesToCaravan 00428f20, HireAll =
///     CPurchaseAllCreaturesToCaravan 0042cb30 over the selected row's source);
///   • caravans_info: the owner's caravans heading here, caravan_info_item_template rows, definition
///     caravan_info_definition with days_text + days_travel or caravan_cant_move (days −1, 006db6b0).
/// Header T_CARAVANS_FROM_CASTLES / _FROM_DWELLINGS / _INFO (Header.(WindowRelatedTexts)); a tab with no rows is disabled
/// with hire_towns_disabled_status / hire_dwellings_disable_status / caravans_info_disable_status (006d9a60).
/// Rows (006e1360 → 006dfe30 / 006dfff0 → 006de820): the hire tabs keep one row per source level (flags +0x74 = 1,
/// +0x75 = 0; 006dc880 drops a level with no creatures); the caravans statistics flatten (+0x75 = 1): a caravan's
/// descriptor (006dca70) has one entry per stack of its army (vf 8, empty slots skipped), packed three to a row in
/// slot order, so a caravan of more than three stacks fills several rows, each with the caravan's picture and days.
/// </summary>
public sealed partial class TownHireScreen
{
    const string Hire = "UI/HireCreatures/";
    const string CaravanWindow = "hire_to_caravan_window";

    sealed record CaravanRow(int Source, bool IsTown, int Tier, string?[] Creatures, int Days);

    /// <summary>0 town rows, 1 creature info, 2 hire in castles, 3 hire in dwellings, 4 caravans statistics.</summary>
    int _tab;
    readonly List<CaravanRow> _castles = new(), _dwellings = new();
    readonly List<CaravanState> _caravans = new();
    /// <summary>The caravans statistics rows: (caravan, index of its first stack on the row) — 006de820's flat mode.</summary>
    readonly List<(CaravanState Caravan, int First)> _infoRows = new();
    readonly List<UiNode> _rowNodes = new();
    int _crow, _ccol;

    /// <summary>Dev only (TownLauncher `--town-caravans=`): the caravan tab opened with the screen.</summary>
    public static string? DevTab;

    /// <summary>The list whose selection is the screen's current creature (+0x1a0, 006dd9d0): 0 the town rows, 2 / 3 a
    /// caravan hire list. The creature tab and the caravans statistics keep the one before them.</summary>
    int _selTab;

    bool InCaravanHire => _tab is 2 or 3;
    List<CaravanRow> CaravanRows => (InCaravanHire ? _tab : _selTab) == 2 ? _castles : _dwellings;

    string? CurrentCreature() => _selTab == 0 ? CreatureAt(_row, _column[TierOf(_row) - 1])
        : _crow < CaravanRows.Count ? CaravanRows[_crow].Creatures[_ccol] : null;
    int CurrentPool() => _selTab == 0 ? Pool(_row) : _crow < CaravanRows.Count ? CaravanPoolCount(CaravanRows[_crow]) : 0;

    void InitCaravanTabs()
    {
        foreach (var w in new[] { "tabs/hire_from_castles", "tabs/hire_from_dwellings", "tabs/caravans_info" }) Ui.SetVisible(w, true);
        Ui.SetVisible(CaravanWindow, false);
        foreach (var t in new[] { "caravan_hire_item_template", "caravan_info_item_template" }) Ui.SetVisible($"{CaravanWindow}/{t}", false);
        Ui.Bus.On("hire_from_castles", () => ShowCaravanTab(2));
        Ui.Bus.On("hire_from_dwellings", () => ShowCaravanTab(3));
        Ui.Bus.On("caravans_info", () => ShowCaravanTab(4));
        BuildCaravanLists();
        SetTabStatus("tabs/hire_from_castles", _castles.Count > 0, "hire_towns_disabled_status");
        SetTabStatus("tabs/hire_from_dwellings", _dwellings.Count > 0, "hire_dwellings_disable_status");
        SetTabStatus("tabs/caravans_info", _caravans.Count > 0, "caravans_info_disable_status");
        SetTabStates(Ui, 0);
    }

    static string HireText(string key) => UiGameRoot.RelatedTextAt(Hire + "Texts.(WindowRelatedTexts).xdb", key) ?? "";
    static string HeaderText(string key) => UiGameRoot.RelatedTextAt(Hire + "Header.(WindowRelatedTexts).xdb", key) ?? "";

    void SetTabStatus(string tab, bool enabled, string status)
    {
        if (Ui.Find(tab) is not { } b) return;
        b.Enabled = enabled;
        if (!enabled) b.SetTooltip(HireText(status));
    }

    /// <summary>00ce6110 → 006e08f0 / 006e0a10: the sources by kind, and the owner's caravans to this town.</summary>
    void BuildCaravanLists()
    {
        _castles.Clear(); _dwellings.Clear(); _caravans.Clear();
        var town = Owner.Town;
        foreach (var s in G.CaravanSources(town))
        {
            if (s.IsTown && G.S.Town(s.Object) is { } src)
            {
                for (int tier = 1; tier <= 7; tier++)
                {
                    var cs = new string?[3];
                    for (int v = 0; v < 3; v++) cs[v] = G.DwellingCreature(src, tier, v);
                    if (cs.Any(c => c != null)) _castles.Add(new CaravanRow(s.Object, true, tier, cs, s.Days));
                }
            }
            else if (!s.IsTown)
            {
                var list = G.Map.Objects[s.Object].Shared.DwellingCreatures;
                foreach (int row in G.DwellingRows(s.Object))
                    if (row < list.Count) _dwellings.Add(new CaravanRow(s.Object, false, row + 1, new string?[] { list[row], null, null }, s.Days));
            }
        }
        var at = G.EntranceOf(town);
        _caravans.AddRange(G.S.Caravans.Where(c => c.Owner == town.Owner && c.Dest == at));
        _infoRows.Clear();
        foreach (var c in _caravans)
            for (int k = 0, n = c.Army.Live().Count(); k < n; k += 3) _infoRows.Add((c, k));
    }

    /// <summary>The tab bar (006e0b70 collects "tabs/" dwellings, creature, hire_from_castles, hire_from_dwellings, caravans_info).</summary>
    internal static readonly string[] TabNames = { "dwellings", "creature", "hire_from_castles", "hire_from_dwellings", "caravans_info" };

    /// <summary>
    /// 006dee30 (the tab messages 006def40..006def80 → tab 0..4) and the screen set-up 006e0b70 (tab 0): every shown tab
    /// gets state 0 when it is the selected one, else state 1 (vf 0xc(i != selected)). The tab buttons' data agrees: state 0
    /// is the selected picture with no commands, state 1 sends the tab's message; AutoChangeState is false.
    /// </summary>
    internal static void SetTabStates(UiScreen ui, int selected)
    {
        for (int i = 0; i < TabNames.Length; i++)
            if (ui.Find($"tabs/{TabNames[i]}") is { Visible: true } b && b.Window.ButtonStates.Count > 1) b.SetState(i == selected ? 0 : 1);
    }

    void ShowCaravanTab(int tab)
    {
        _tab = tab;
        if (tab is 2 or 3) _selTab = tab;
        SetTabStates(Ui, tab);
        Ui.SetVisible("hire_window", false);
        Ui.SetVisible("creature_info", false);
        Ui.SetVisible(CaravanWindow, true);
        if (tab is 2 or 3) { _crow = 0; _ccol = FirstColumn(0); }
        FillCaravanRows();
        SetCount(MaxCount());
    }

    void HideCaravanWindow(int tab)
    {
        _tab = tab;
        SetTabStates(Ui, tab);
        Ui.SetVisible(CaravanWindow, false);
    }

    int FirstColumn(int row) => row < CaravanRows.Count ? Math.Max(0, Array.FindIndex(CaravanRows[row].Creatures, c => c != null)) : 0;

    int[]? CaravanPool(CaravanRow r) => r.IsTown ? G.S.Town(r.Source)?.Available : G.S.Objects.TryGetValue(r.Source, out var os) ? os.Available : null;
    int CaravanPoolCount(CaravanRow r) => CaravanPool(r) is { } p && r.Tier - 1 < p.Length ? p[r.Tier - 1] : 0;
    string? CaravanCreature() => InCaravanHire && _crow < CaravanRows.Count ? CaravanRows[_crow].Creatures[_ccol] : null;

    void FillCaravanRows()
    {
        foreach (var n in _rowNodes) Ui.RemoveInstance(n);
        _rowNodes.Clear();
        Ui.Find($"{CaravanWindow}/header")?.SetText(HeaderText(_tab switch { 2 => "T_CARAVANS_FROM_CASTLES", 3 => "T_CARAVANS_FROM_DWELLINGS", _ => "T_CARAVANS_INFO" }));
        if (Ui.Find($"{CaravanWindow}/elements_container_template") is not UiScrollableContainer box) return;
        box.ClearItems();
        if (Ui.Find($"{CaravanWindow}/{(_tab == 4 ? "caravan_info_item_template" : "caravan_hire_item_template")}") is not { } template) return;
        int count = _tab == 4 ? _infoRows.Count : CaravanRows.Count;
        for (int i = 0; i < count; i++)
        {
            var node = Ui.Instantiate(template.Window, box.Window, new Int2(0, 0), $"caravan_row{i}");
            node.Window.Placement = template.Window.Placement;
            node.Visible = true;
            _rowNodes.Add(node);
            if (_tab == 4) FillInfoRow(node, _infoRows[i].Caravan, _infoRows[i].First); else FillHireRow(node, i);
            box.AddItem(node);
        }
        UpdateCaravanSelection();
    }

    /// <summary>The selected row's creature_upgrade_selection frame (as on the town rows: shown on the selected row).</summary>
    void SelectCaravan(int row, int col)
    {
        if (row == _crow && col == _ccol) return;
        _crow = row; _ccol = col;
        UpdateCaravanSelection();
        SetCount(MaxCount());
    }

    void UpdateCaravanSelection()
    {
        for (int i = 0; i < _rowNodes.Count; i++)
            if (Child(_rowNodes[i], "creature_upgrade_selection") is { } sel) sel.Visible = InCaravanHire && i == _crow;
    }

    static UiNode? Child(UiNode row, string name) => row.FindChild(name, true, false) as UiNode;

    void FillHireRow(UiNode node, int i)
    {
        var r = CaravanRows[i];
        TownUi.SetPicture(Child(node, "dwelling"), SourceIcon(r));
        int pool = CaravanPoolCount(r);
        for (int c = 0; c < 3; c++)
        {
            var btn = Child(node, Columns[c]);
            var cr = r.Creatures[c];
            if (c > 0 && Child(node, c == 1 ? "creature_upg_back" : "creature_alt_upg_back") is { } back) back.Visible = cr != null;
            if (btn == null) continue;
            btn.Visible = cr != null;
            if (cr == null) continue;
            TownUi.SetPicture(btn, TownUi.CreatureIcon(cr));
            // 006db6b0 → 006db2e0 (at 006db649): the one-creature record (004bd550 → 004bd5d0) as the clicking tooltip.
            string tipCreature = cr;
            ClickingTooltip.Set(btn, () => Combat.CreatureTooltip.BuildStack(tipCreature, 1));
            (btn.FindChild("text", false, false) as UiNode)?.SetValue("value", pool.ToString());
            int row = i, col = c;
            // 006def90 → 006de370: only a different column resets the dial to its maximum; the double click (006d8a40)
            // presses Buy with the dial's count.
            btn.Clicked += _ => SelectCaravan(row, col);
            btn.GuiInput += e =>
            {
                if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true, DoubleClick: true })
                { SelectCaravan(row, col); BuyToCaravan(_count); }
            };
        }
        var def = Child(node, "definition");
        def?.SetText(UiResources.Instance.Text(Item + "caravan_hire_definition.txt"));
        def?.SetValue("count", pool.ToString());
        def?.SetValue("growth", (r.IsTown && G.S.Town(r.Source) is { } st ? G.WeeklyGrowthOf(st, r.Tier)
            : r.Creatures[0] is { } c0 && Game.Instance.Db.Creatures.TryGetValue(c0, out var cd) ? cd.WeeklyGrowth : 0).ToString());
        def?.SetValue("days_travel", r.Days.ToString());
        node.SetTooltip(TownUi.Text(Hire + "CaravanDaysTravel.txt", "").Replace("<value=count>", r.Days.ToString()));
        // 006e23a0 passes the tab's town flag (006e1360 arg 12 → +0x68: 1 for Hire in Castles / Hire in Dwellings, 0
        // for Caravans Statistics) on to each row's item (006ddb60 arg 4 → +0x3c), so 006db6b0 sets the growth tooltip
        // on these rows too, with the travel days. A town source's parts are its own rows' (GrowthOf). A map dwelling
        // source (006dfe30 / 006dfff0: entry kind +0x10 = 1 asks the source's generator, vf 0 the creatures, vf 0x10
        // the 0x2c-byte growth records; 006e46e0 only copies a kept list) gives the records of 009a64c0: per creature
        // the weekly part = creature +0xa8 and the seven other parts 0 — Weekly, Total, Days.
        string? tip = r.IsTown && G.S.Town(r.Source) is { } src ? GrowthTooltip(G.GrowthOf(src, r.Tier), r.Days)
            : !r.IsTown && r.Creatures[0] is { } dc && Game.Instance.Db.Creatures.TryGetValue(dc, out var dcd)
                ? GrowthTooltip(new H5.Adventure.Engine.TownGrowth(dcd.WeeklyGrowth, 0, 0, 0, 0, 0, 0, 0), r.Days) : null;
        if (tip != null && def != null) GrowthClickingTooltip(def, () => tip);
        // Dev (screenshots): `--hire-dev-growth-tooltip` shows the first caravan row's growth tooltip next to it.
        if (i == 0 && def != null && tip != null && OS.GetCmdlineUserArgs().Contains("--hire-dev-growth-tooltip"))
        {
            _devTip?.QueueFree();   // the town row's, or an earlier fill's
            _devTip = StockTooltip.Build(tip, 1f);
            AddChild(_devTip);
            var at = def;
            Callable.From(() => _devTip.GlobalPosition = at.GlobalPosition + new Vector2(at.Size.X, 0)).CallDeferred();
        }
    }

    void FillInfoRow(UiNode node, CaravanState c, int first)
    {
        TownUi.SetPicture(Child(node, "dwelling"), c.Source >= 0 ? SourceIcon(new CaravanRow(c.Source, G.S.Town(c.Source) != null, 1, Array.Empty<string?>(), 0)) : null);
        var stacks = c.Army.Live().Skip(first).Take(3).ToList();
        for (int k = 0; k < 3; k++)
        {
            var btn = Child(node, Columns[k]);
            if (k > 0 && Child(node, k == 1 ? "creature_upg_back" : "creature_alt_upg_back") is { } back) back.Visible = k < stacks.Count;
            if (btn == null) continue;
            btn.Visible = k < stacks.Count;
            if (k >= stacks.Count) continue;
            TownUi.SetPicture(btn, TownUi.CreatureIcon(stacks[k].Creature));
            (btn.FindChild("text", false, false) as UiNode)?.SetValue("value", stacks[k].Count.ToString());
        }
        var def = Child(node, "definition");
        def?.SetText(UiResources.Instance.Text(Item + "caravan_info_definition.txt"));
        if (c.DaysLeft == -1) { def?.SetValue("text", HireText("caravan_cant_move")); def?.SetValue("days_travel", ""); }
        else { def?.SetValue("text", HireText("days_text")); def?.SetValue("days_travel", c.DaysLeft.ToString()); }
    }

    /// <summary>The source's picture: the town's dwelling icon of that level, the map dwelling's Icon128.</summary>
    Texture2D? SourceIcon(CaravanRow r)
    {
        if (r.IsTown && G.S.Town(r.Source) is { } t)
        {
            var b = $"TB_DWELLING_{r.Tier}";
            var def = Owner.Session.Db.Building(t.Type, b, Math.Max(1, t.Level(b)));
            return def != null && TownData.View(def).IconHref is { } href ? Game.Instance.LoadTexture(href) : null;
        }
        var shared = G.Map.Objects[r.Source].Shared;
        var ih = (string?)shared.Raw?.Element("Icon128")?.Attribute("href");
        return string.IsNullOrEmpty(ih) ? null : Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(ih, shared.Path).Path);
    }

    int CaravanMaxCount()
    {
        if (CurrentCreature() is not { } c || !Game.Instance.Db.Creatures.TryGetValue(c, out var def)) return 0;
        return Math.Max(0, Math.Min(CaravanPoolCount(CaravanRows[_crow]), H5.Adventure.Engine.Adventure.Affordable(Me.Purse, def.Cost)));
    }

    void BuyToCaravan(int n)
    {
        if (n <= 0 || CaravanCreature() is not { } c) return;
        if (Apply(new BuyToCaravanCmd(CaravanRows[_crow].Source, Owner.Town.Object, c, n))) AfterCaravanChange();
    }

    void BuyAllToCaravan()
    {
        if (!InCaravanHire || _crow >= CaravanRows.Count) return;
        if (Apply(new BuyAllToCaravanCmd(CaravanRows[_crow].Source, Owner.Town.Object))) AfterCaravanChange();
    }

    void AfterCaravanChange()
    {
        BuildCaravanLists();
        SetTabStatus("tabs/caravans_info", _caravans.Count > 0, "caravans_info_disable_status");
        if (_crow >= CaravanRows.Count) _crow = 0;
        FillCaravanRows();
        SetCount(MaxCount());
    }
}
