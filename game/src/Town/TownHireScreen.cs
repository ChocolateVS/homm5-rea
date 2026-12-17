using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5Reborn.Adventure;
using H5Reborn.Ui;
using H5.Core.Ui;

namespace H5Reborn.Town;

/// <summary>
/// The town's creature hire screen. enter_fort (0061b470 → 0061af30) and a dwelling double-click open the same
/// HIRE_CREATURES screen as a map dwelling (006db170 → 006dd290 / 006e23a0, UI/HireCreatures), not the H5 1.0
/// UI/FortScreen: one hire_window row (CHireItem) per built dwelling with the base / upgraded / alternative-upgrade
/// columns (creature, creature_upgraded, creature_alt_upgraded), the jog dial UI/Common/JogDial/EditJogDial
/// (00782b70; button_0 Exit, 1 Minus, 2 Buy, 3 Plus, 4 HireAll — screen handler 006e3050).
///   • Every row has its own column frame (creature_upgrade_selection, item +0x88, always shown), placed by 006d8cb0:
///     the requested column when it exists, else (and with no request, -1) alternative, upgrade, base; the request is
///     the column remembered for this town and row (<see cref="AdventureSession.HireColumns"/>, 006df350). Hire all
///     takes each row's frame column (006d9000: the column whose position the frame has).
///   • The screen selection (hire window +0x18, shown by the hire_window's creature_selection frame, 006de1e0) is empty
///     when the screen opens (006d9dc0 clears it; the model 006dc9e0 starts without one): count 0, Buy disabled.
///   • Clicking a column (CHireItem 006def90) moves its row's frame there and selects it (006de370); a new selection
///     sets the dial range 0..min(pool, affordable) and the count to that maximum (006dd9d0).
///   • Double-clicking (CHireItem IClickNotify slot 1 006d8a40: row flag +0x3c, 1 for the hire_window rows of 006df6d0)
///     presses the dial's Buy (vf 0x174(2)): CHireCreaturesCmd with the dial count. Only the three creature buttons
///     notify the row (006ddb60 → 00563e80); the first click of the pair selects a new column (count = maximum) or keeps
///     the selected column's count.
///   • HireAll (006e3050 case 4): the plan of FUN_009a52a0 (006dcfe0) with each row's selected column, its cost in the
///     buy_all_header / buy_all_text_format box, then CHireAllCreaturesCmd (<see cref="HireAllCmd"/>).
/// Creatures go to the garrison hero's army, else the town garrison (0061af30, <see cref="H5.Adventure.Engine.Adventure.TownRecruitArmy"/>).
/// </summary>
public sealed partial class TownHireScreen : TownSubScreen
{
    const string Item = "UI/HireCreatures/HireWindow/Item/";
    const string Jog = "UI/Common/JogDial/TownJogDial/";
    static readonly string[] Columns = { "creature", "creature_upgraded", "creature_alt_upgraded" };
    readonly UiScreen _jog;
    readonly List<int> _tiers = new();
    /// <summary>Each row's frame column per tier (CHireItem +0x88 frame; FUN_006d9000).</summary>
    readonly int[] _column = new int[7];
    int _row, _count;

    H5.Adventure.Engine.Adventure G => Owner.Session.Game;

    public TownHireScreen(TownScreen owner, int tier = 0) : base(owner, "UI/HireCreatures.(WindowScreen).xdb")
    {
        foreach (var w in new[] { "creature_info", "CreaturepediaButton" }) Ui.SetVisible(w, false);
        // The caravan tabs (TownHireScreen.Caravans.cs).
        InitCaravanTabs();
        Ui.Bus.On("dwellings", () => { HideCaravanWindow(0); _selTab = 0; Ui.SetVisible("hire_window", true); Ui.SetVisible("creature_info", false); SetCount(MaxCount()); });
        Ui.Bus.On("creature", () => { HideCaravanWindow(1); Ui.SetVisible("hire_window", false); Ui.SetVisible("creature_info", true); SetCount(MaxCount()); });
        for (int t = 1; t <= 7; t++) if (G.DwellingCreature(owner.Town, t, 0) != null) _tiers.Add(t);
        for (int i = 0; i < 7; i++)
            for (int c = 0; c < 3; c++)
            {
                int row = i, col = c;
                if (Ui.Find($"hire_window/item_{i}/{Columns[c]}") is not { } b) continue;
                b.Clicked += _ => Select(row, col);
                b.GuiInput += e =>
                {
                    if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true, DoubleClick: true })
                    {
                        Select(row, col);
                        Recruit(_count);
                    }
                };
            }

        _jog = new UiScreen("UI/Common/JogDial/EditJogDial.(WindowSimple).xdb", Ui.Bus);
        AddChild(_jog);
        SetJogButton("button_0", "Exit", "UI/Town/TTExit.txt");
        SetJogButton("button_1", "Minus", Jog + "MinusCreatures.txt");
        SetJogButton("button_2", "Buy", Jog + "BuyCreatures.txt");
        SetJogButton("button_3", "Plus", Jog + "PlusCreatures.txt");
        SetJogButton("button_4", "HireAll", Jog + "BuyAllCreatures.txt");
        Ui.Bus.On("jd_button_0_reaction", Close);
        Ui.Bus.On("jd_button_1_reaction", () => SetCount(_count - 1));
        Ui.Bus.On("jd_button_2_reaction", () => Recruit(_count));
        Ui.Bus.On("jd_button_3_reaction", () => SetCount(_count + 1));
        Ui.Bus.On("jd_button_4_reaction", AskHireAll);
        // input_a2.cfg hire_screen: jd_button_0 R, jd_button_2 Space, jd_button_4 A; add_creatures / remove_creatures
        // (num +/−, 006d8ae0 / 006d8b40: dial value ± 1).
        Ui.Bus.On("jd_button_0", Close);
        Ui.Bus.On("jd_button_2", () => Recruit(_count));
        Ui.Bus.On("jd_button_4", AskHireAll);
        if (_jog.Find("jd_editbox") is UiEditLine edit) edit.Changed += v => { if (int.TryParse(v, out var n)) SetCount(n, updateEdit: false); };
        // 006d9dc0: no screen selection on opening (the dwelling double-click's tier selects nothing either).
        _row = -1;
        foreach (var t in _tiers) _column[t - 1] = FrameColumn(t, RememberedColumn(t));
    }

    /// <summary>006d8cb0: the requested column when its creature exists, else alternative, upgrade, base.</summary>
    int FrameColumn(int tier, int requested)
    {
        if (requested is >= 0 and <= 2 && G.DwellingCreature(Owner.Town, tier, requested) != null) return requested;
        for (int c = 2; c >= 0; c--) if (G.DwellingCreature(Owner.Town, tier, c) != null) return c;
        return 0;
    }

    /// <summary>The row's first creature (column 0, else 1, else 2): the key of 006df350 / 006e1c70.</summary>
    string? RowKey(int tier)
    {
        for (int c = 0; c < 3; c++) if (G.DwellingCreature(Owner.Town, tier, c) is { } cr) return cr;
        return null;
    }

    int RememberedColumn(int tier) =>
        RowKey(tier) is { } k && Owner.Session.HireColumns.TryGetValue((Owner.Town.Object, k), out var c) ? c : -1;

    /// <summary>006e1f00 -> 006e1c70 (on closing): every row's frame column is remembered for this town.</summary>
    public override void _ExitTree()
    {
        foreach (var t in _tiers)
            if (RowKey(t) is { } k) Owner.Session.HireColumns[(Owner.Town.Object, k)] = _column[t - 1];
        base._ExitTree();
    }

    public override void _Ready()
    {
        base._Ready();
        Refresh();
        if (DevTab is { } tab) { DevTab = null; ShowCaravanTab(tab switch { "castles" => 2, "dwellings" => 3, _ => 4 }); }
        // Dev (screenshot checks): `--hire-dev-creature-tab` then opens the creature tab on the selection made so far.
        if (OS.GetCmdlineUserArgs().Contains("--hire-dev-creature-tab"))
        { HideCaravanWindow(1); Ui.SetVisible("hire_window", false); Ui.SetVisible("creature_info", true); SetCount(MaxCount()); }
        // Dev (screenshot checks): H5_HIRE_CREATURE=row,col[,WEEK_OF_…] selects that column (in that week) and opens the creature tab.
        if (OS.GetEnvironment("H5_HIRE_CREATURE") is { Length: > 0 } dev && dev.Split(',') is { Length: >= 2 } d
            && int.TryParse(d[0], out int dr) && int.TryParse(d[1], out int dc))
        {
            if (d.Length > 2) G.S.MoonWeek = d[2];
            Select(dr, dc);
            HideCaravanWindow(1); Ui.SetVisible("hire_window", false); Ui.SetVisible("creature_info", true); SetCount(MaxCount());
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false } k)
            foreach (var a in H5Reborn.Interaction.KeyBindings.Actions("hire_screen", k))
                if (a is "add_creatures" or "remove_creatures")
                {
                    SetCount(_count + (a == "add_creatures" ? 1 : -1));
                    GetViewport().SetInputAsHandled();
                    return;
                }
        base._UnhandledInput(e);
    }

    int TierOf(int row) => row >= 0 && row < _tiers.Count ? _tiers[row] : 1;
    string? CreatureAt(int row, int col) => row >= 0 && row < _tiers.Count ? G.DwellingCreature(Owner.Town, _tiers[row], col) : null;
    int Pool(int row) => row >= 0 && row < _tiers.Count ? Owner.Town.Available[_tiers[row] - 1] : 0;

    /// <summary>
    /// CHireItem click (006def90): the row's frame moves to the column (item +0x88 vf 0x54), then 006de370: a column
    /// other than the selected one becomes the selection and the dial is reset to its maximum (006de1e0 → 006dd9d0);
    /// clicking the selected column changes nothing, so the dial keeps the count the player set. The double click
    /// (006d8a40) then presses Buy with that count.
    /// </summary>
    void Select(int row, int col)
    {
        if (CreatureAt(row, col) == null) return;
        bool same = row == _row && col == _column[TierOf(row) - 1];
        _column[TierOf(row) - 1] = col;
        if (same) { Refresh(); return; }
        _row = row;
        SetCount(MaxCount());
    }

    void SetJogButton(string name, string preset, string tooltip)
    {
        if (_jog.Find(name) is not { } btn) return;
        var path = $"UI/Common/JogDial/Buttons/{preset}.(JogDialButton).xdb";
        if (Game.Instance.Fs.Exists(path)) UiDrawableHelper.Apply(btn, Game.Instance.Xdb.Load(path).Root!, path);
        btn.TooltipText = UiResources.StripMarkup(TownUi.Text(tooltip, preset));
    }

    /// <summary>006dd9d0: min(pool, purse / cost).</summary>
    int MaxCount()
    {
        if (_tab == 4) return 0;
        if (_selTab != 0) return CaravanMaxCount();
        if (CreatureAt(_row, _column[TierOf(_row) - 1]) is not { } c || !Game.Instance.Db.Creatures.TryGetValue(c, out var def)) return 0;
        return Math.Max(0, Math.Min(Pool(_row), H5.Adventure.Engine.Adventure.Affordable(Me.Purse, def.Cost)));
    }

    void SetCount(int n, bool updateEdit = true)
    {
        _count = Math.Clamp(n, 0, MaxCount());
        if (updateEdit && _jog.Find("jd_editbox") is UiEditLine edit) edit.Value = _count.ToString();
        Refresh();
    }

    void Recruit(int n)
    {
        if (InCaravanHire) { BuyToCaravan(n); return; }
        if (n <= 0 || _row < 0 || _row >= _tiers.Count) return;
        if (Apply(new RecruitCmd(Owner.Town.Object, TierOf(_row), n, _column[TierOf(_row) - 1]))) SetCount(MaxCount());
    }

    int[] Selection() => (int[])_column.Clone();

    void AskHireAll()
    {
        if (InCaravanHire) { BuyAllToCaravan(); return; }
        var plan = G.HireAllPlan(Owner.Town, Me.Purse, G.TownRecruitArmy(Owner.Town), Selection());
        if (plan.Count == 0) return;
        var total = new Purse();
        foreach (var (_, _, creature, n) in plan) total.Add(Game.Instance.Db.Creatures[creature].Cost, n);
        var cost = new H5.Core.Data.Resources(total[0], total[1], total[2], total[3], total[4], total[5], total[6]);
        // 006e3050 → 0077fcc0: the text, then the money strip of the total (007808c0); the strip is given the total as
        // both cost and purse (the same pointer twice, 006e31c3 / 006e31c6), so it is never red.
        var text = TownUi.Text("UI/HireCreatures/buy_all_text_format.txt", "");
        AdvDialogs.YesNo(this, TownUi.Text("UI/HireCreatures/buy_all_header.txt", ""), text, null, yes =>
        {
            if (yes && Apply(new HireAllCmd(Owner.Town.Object, Selection()))) SetCount(MaxCount());
        }, null, cost, new H5.Adventure.State.Purse(cost));
    }

    public override void Refresh()
    {
        base.Refresh();
        var db = Game.Instance.Db;
        Ui.Find("name_header")?.SetValue("name", Owner.Town.Name);
        for (int i = 0; i < 7; i++)
        {
            var item = $"hire_window/item_{i}";
            bool used = i < _tiers.Count;
            Ui.SetVisible(item, used);
            if (!used) continue;
            int tier = _tiers[i];
            TownUi.SetPicture(Ui.Find($"{item}/dwelling"), DwellingIcon(tier));
            for (int c = 0; c < 3; c++)
            {
                var cr = CreatureAt(i, c);
                var btn = Ui.Find($"{item}/{Columns[c]}");
                if (c > 0) Ui.SetVisible($"{item}/{(c == 1 ? "creature_upg_back" : "creature_alt_upg_back")}", cr != null);
                if (btn == null) continue;
                btn.Visible = cr != null;
                if (cr == null) continue;
                TownUi.SetPicture(btn, TownUi.CreatureIcon(cr));
                // 006db2e0 (at 006db649): the creature's window gets the record of a one-creature stack (004bd550 →
                // 004bd5d0 with no army / hero) as its clicking tooltip.
                string tipCreature = cr;
                ClickingTooltip.Set(btn, () => Combat.CreatureTooltip.BuildStack(tipCreature, 1));
                (btn.FindChild("text", false, false) as UiNode)?.SetValue("value", Pool(i).ToString());
            }
            PlaceFrame(Ui.Find($"{item}/creature_upgrade_selection"), Ui.Find($"{item}/{Columns[0]}"), Ui.Find($"{item}/{Columns[_column[tier - 1]]}"), ref _frameBase[i]);
            var def = Ui.Find($"{item}/definition");
            def?.SetText(UiResources.Instance.Text(Item + "definition.txt"));
            def?.SetValue("count", Pool(i).ToString());
            def?.SetValue("growth", G.WeeklyGrowthOf(Owner.Town, tier).ToString());
            if (def != null) GrowthClickingTooltip(def, () => GrowthTooltip(G.GrowthOf(Owner.Town, tier), 0));
            // Dev (screenshots): `--hire-dev-growth-tooltip` shows the first row's growth tooltip next to it.
            if (i == 0 && _devTip == null && def != null && OS.GetCmdlineUserArgs().Contains("--hire-dev-growth-tooltip"))
            {
                _devTip = StockTooltip.Build(GrowthTooltip(G.GrowthOf(Owner.Town, tier), 0), 1f);
                AddChild(_devTip);
                var at = def;
                Callable.From(() => _devTip.GlobalPosition = at.GlobalPosition + new Vector2(at.Size.X, 0)).CallDeferred();
            }
        }
        // The screen keeps ONE current creature item (+0x1a0), written by 006dd9d0 whenever a shown list places its
        // selection (006de1e0: the town rows and both caravan hire lists; the tab switch 006de3c0 runs it for the tab
        // shown, the creature tab and the caravans statistics leave it alone). The cost strip (006dc380) and the
        // creature page (006de3c0, tab 1 → 0078e870 on that item) both read it, so they follow a caravan row too.
        var sel = CurrentCreature();
        if (sel != null && db.Creatures.TryGetValue(sel, out var cd))
        {
            // 006de3c0 (creature tab) → 0078e870: the selected creature's SCreatureInfoTooltip (004bd5d0) without a
            // hero (its second argument is 0) fills creature_info as the creature info window does (0078d1a0).
            H5Reborn.Interaction.CreatureInfoWindow.Fill(Ui, "creature_info", cd, CurrentPool(), null, G.S.MoonWeek);
            int[] unit = { cd.Cost.Wood, cd.Cost.Ore, cd.Cost.Mercury, cd.Cost.Crystal, cd.Cost.Sulfur, cd.Cost.Gem, cd.Cost.Gold };
            TownUi.SetCostStrip(Ui.Find("CreatureCountHolder"), unit.Select(u => u * Math.Max(1, _count)).ToArray(), Me);
        }
        // 006de1e0: the hire_window's creature_selection frame sits on the selected column (shown only with a selection).
        ShowSelection(Ui, _row >= 0 && _row < _tiers.Count && !InCaravanHire ? Ui.Find($"hire_window/item_{_row}/{Columns[_column[TierOf(_row) - 1]]}") : null);
        int max = MaxCount();
        // 006de3c0: on the creature tab the dial's Buy and HireAll are disabled (dial vf 8(2, 0) / (4, 0)).
        if (_jog.Find("button_2") is { } buy) buy.Enabled = _count > 0 && _tab != 1;
        if (_jog.Find("button_4") is { } all) all.Enabled = _tab != 1 && (InCaravanHire ? _crow < CaravanRows.Count : G.HireAllPlan(Owner.Town, Me.Purse, G.TownRecruitArmy(Owner.Town), Selection()).Count > 0);
        if (_jog.Find("button_1") is { } minus) minus.Enabled = _count > 0;
        if (_jog.Find("button_3") is { } plus) plus.Enabled = _count < max;
    }

    readonly Vector2?[] _frameBase = new Vector2?[7];

    /// <summary>006de1e0: the hire_window's creature_selection frame is moved onto the selected column window and shown
    /// (vf 0x58 / 0x44); hidden with no selection.</summary>
    internal static void ShowSelection(UiScreen ui, UiNode? selected)
    {
        if (ui.Find("creature_selection") is not { } frame) return;
        frame.Visible = frame.Window.Visible = selected != null;
        if (selected == null) return;
        Callable.From(() =>
        {
            // Global to global: the interface scale sits in the parents' transforms (a difference of global
            // positions used as a local one put the frame off the creature at any scale but 1).
            if (IsInstanceValid(frame) && IsInstanceValid(selected)) frame.GlobalPosition = selected.GlobalPosition;
        }).CallDeferred();
    }

    /// <summary>
    /// Item frame vf 0x54 with the column window's position (vf 0x4c(..., 3)): the frame keeps its layout offset to the
    /// base column (UpgradeSelection 64,11 against Item 69,15) and moves with the column.
    /// </summary>
    void PlaceFrame(UiNode? frame, UiNode? baseCol, UiNode? col, ref Vector2? origin)
    {
        if (frame == null || baseCol == null || col == null) return;
        var f0 = frame.Window.Placement.Position.Value;
        origin ??= new Vector2(f0.X - baseCol.Window.Placement.Position.Value.X, f0.Y - baseCol.Window.Placement.Position.Value.Y);
        var c = col.Window.Placement.Position.Value;
        var want = new Int2(c.X + (int)origin.Value.X, c.Y + (int)origin.Value.Y);
        frame.Visible = frame.Window.Visible = true;
        if (want.X == f0.X && want.Y == f0.Y) return;
        frame.Window.Placement = frame.Window.Placement.MergedWith(new UiPlacement { Position = (want, true) });
        Ui.QueueRelayout();
    }

    /// <summary>
    /// The town rows' growth tooltip on the "definition" text (006db6b0 at 006dc193: with the item's town flag +0x3c an
    /// SHireCreatureGrowthTooltip holding the eight growth parts and the travel days is set on window +0x20 =
    /// "definition"; drawn by 006dc430 into SIMPLE_TEXT_TOOLTIP: name = T_GROWTH_HEADER, strings = the lines of the
    /// UIGameRoot "hire_creatures" texts (HireCreatures/RootText), each added by 006d9990 only when its count is above 0:
    /// weekly, castle, horde, dwelling, specialization, grail, sacrifice, then the moon week (POSITIVE with the part,
    /// NEGATIVE with −part), the total (T_GROWTH_TOTAL when it equals the weekly part, else _MODIFIED), and
    /// T_CARAVAN_DAYS_TRAVEL when the days are above 0.
    /// </summary>
    Control? _devTip;

    /// <summary>The growth record as the definition's clicking tooltip (006b7c80 → vf 0x74; no hover text in this branch).
    /// GAP: drawn in the hover tooltip's window (StockTooltip), not SIMPLE_TEXT_TOOLTIP (UI/Tooltips/SimpleTextTooltip).</summary>
    void GrowthClickingTooltip(UiNode def, Func<string> markup) =>
        ClickingTooltip.Set(def, () => StockTooltip.Build(markup(), Ui.UiScale), () => Ui.UiScale);

    static string GrowthTooltip(H5.Adventure.Engine.TownGrowth g, int days)
    {
        static string T(string key) => UiGameRoot.RelatedText("hire_creatures", key) ?? "";
        var sb = new System.Text.StringBuilder(T("T_GROWTH_HEADER"));
        void Line(string key, int count) { if (count > 0) sb.Append(T(key).Replace("<value=count>", count.ToString())); }
        Line("T_GROWTH_WEEKLY", g.Weekly);
        Line("T_GROWTH_CASTLE", g.Castle);
        Line("T_GROWTH_HORDE", g.Horde);
        Line("T_GROWTH_DWELLING", g.Dwelling);
        Line("T_GROWTH_SPECIALIZATION", g.Specialization);
        Line("T_GROWTH_GRAIL", g.Grail);
        Line("T_GROWTH_SACRIFICE", g.Sacrifice);
        if (g.MoonWeek >= 0) Line("T_GROWTH_MOONWEEK_POSITIVE", g.MoonWeek);
        else Line("T_GROWTH_MOONWEEK_NEGATIVE", -g.MoonWeek);
        Line(g.Total == g.Weekly ? "T_GROWTH_TOTAL" : "T_GROWTH_TOTAL_MODIFIED", g.Total);
        Line("T_CARAVAN_DAYS_TRAVEL", days);
        return sb.ToString();
    }

    /// <summary>The dwelling's building icon (TownBuildingSharedStats Icon of its built level).</summary>
    Texture2D? DwellingIcon(int tier)
    {
        var b = $"TB_DWELLING_{tier}";
        var def = Owner.Session.Db.Building(Owner.Town.Type, b, Math.Max(1, Owner.Town.Level(b)));
        return def != null && TownData.View(def).IconHref is { } href ? Game.Instance.LoadTexture(href) : null;
    }
}
