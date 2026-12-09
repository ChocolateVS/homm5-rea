using Godot;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5Reborn.Town;
using H5Reborn.Ui;

namespace H5Reborn.Adventure;

/// <summary>
/// Map dwelling visit (exe 005a5d90 case 3, CHeroVisitDwellingDialogLogEntry → deferred 006db170 → 006e7e50 → 006dd290 /
/// 006e23a0): the HIRE_CREATURES screen (UI/HireCreatures) over the terrain's dwelling flyby scene. One hire_window row
/// (item_N, filled by 006ddb60) per creature of the dwelling: dwelling icon, the creature button with the available count,
/// definition "count / +growth" (UI/HireCreatures/HireWindow/Item/definition.txt); name_header = the dwelling's name; the
/// creature tab shows creature_info. The jog dial (00782b70 → 007826c0 → 007824a0) is UI/Common/JogDial/EditJogDial with
/// jd_editbox: button_0 Exit, button_1 Minus, button_2 Buy, button_3 Plus, button_4 HireAll, tooltips from
/// UI/Common/JogDial/TownJogDial (Plus/Minus/Buy/BuyAllCreatures). Recruits go into the visiting hero (RecruitCmd on the dwelling).
/// Rows: one per creature the dwelling offers, in the shared's order (<see cref="H5.Adventure.Engine.Adventure.DwellingRows"/>:
/// 006df9a0 / 006de820 over the dwelling's +0x11c list; 006ddb60 hides every item, 006db6b0 shows the filled ones); with no
/// selection the first row is selected (006df9a0 tail: items[0]'s creature).
/// The rows are the same CHireItem as the town's hire screen (<see cref="H5Reborn.Town.TownHireScreen"/>):
///   • clicking another creature (006def90 → 006de370 → 006dd9d0) selects the row and sets the count to
///     min(pool, affordable); clicking the selected one keeps the dial's count;
///   • double-clicking (006d8a40, row flag +0x3c = 1 from 006df6d0 → 006ddb60) presses Buy with that count;
///   • HireAll (006e3050 case 4 → 006da5c0 → CHireAllCreaturesCmd 0042b870 → FUN_009a52a0) hires every row, last row
///     first, with the free-slot rule (<see cref="H5.Adventure.Engine.Adventure.DwellingHireAllPlan"/>), after the
///     buy_all_header / buy_all_text_format box with the total cost.
/// </summary>
public sealed partial class DwellingHireScreen : MapBuildingScreen
{
    const string Item = "UI/HireCreatures/HireWindow/Item/";
    const string Jog = "UI/Common/JogDial/TownJogDial/";
    readonly UiScreen _jog;
    int _row, _count;
    /// <summary>The creature tab is shown (006dee30 tab 1).</summary>
    bool _infoTab;

    public DwellingHireScreen(AdventureScreen adv, int heroId, int dwelling) : base(adv, "UI/HireCreatures.(WindowScreen).xdb", heroId, dwelling)
    {
        // Caravans (TotE hire from castles / dwellings, caravan info) are not modelled: their tabs and window stay hidden.
        foreach (var w in new[] { "tabs/hire_from_castles", "tabs/hire_from_dwellings", "tabs/caravans_info", "hire_to_caravan_window", "creature_info", "CreaturepediaButton" })
            Ui.SetVisible(w, false);
        // The tab bar's states as the town screen's (006e0b70 / 006dee30): the selected tab state 0, the others state 1.
        Town.TownHireScreen.SetTabStates(Ui, 0);
        Ui.Bus.On("dwellings", () => { _infoTab = false; Town.TownHireScreen.SetTabStates(Ui, 0); Ui.SetVisible("hire_window", true); Ui.SetVisible("creature_info", false); Refresh(); });
        Ui.Bus.On("creature", () => { _infoTab = true; Town.TownHireScreen.SetTabStates(Ui, 1); Ui.SetVisible("hire_window", false); Ui.SetVisible("creature_info", true); Refresh(); });
        for (int i = 0; i < 7; i++)
        {
            int row = i;
            if (Ui.Find($"hire_window/item_{i}/creature") is not { } b) continue;
            b.Clicked += _ => Select(row);
            b.GuiInput += e =>
            {
                if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true, DoubleClick: true })
                {
                    Select(row);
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
        // input_a2.cfg hire_screen: jd_button_0 R, jd_button_2 Space, jd_button_4 A; add_creatures / remove_creatures ± 1.
        Ui.Bus.On("jd_button_0", Close);
        Ui.Bus.On("jd_button_2", () => Recruit(_count));
        Ui.Bus.On("jd_button_4", AskHireAll);
        if (_jog.Find("jd_editbox") is UiEditLine edit) edit.Changed += v => { if (int.TryParse(v, out var n)) SetCount(n, updateEdit: false); };
    }

    MapObject Dwelling => Adv.Session.Map.Objects[Object];
    List<int>? _rows;
    /// <summary>The dwelling's creature slot shown in each row (only the offered creatures, 009a6040).</summary>
    List<int> Rows => _rows ??= Adv.Session.Game.DwellingRows(Object);
    int RowCount => Rows.Count;
    string RowCreature(int row) => Dwelling.Shared.DwellingCreatures[Rows[row]];
    int Available(int row) => row < RowCount && Adv.Session.S.Objects.TryGetValue(Object, out var os) && Rows[row] < os.Available.Length ? os.Available[Rows[row]] : 0;

    public override void _Ready()
    {
        _row = 0;
        base._Ready();
        Select(_row, force: true);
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

    /// <summary>006def90 → 006de370: only a different creature resets the dial to its maximum (TownHireScreen.Select).</summary>
    void Select(int row, bool force = false)
    {
        if (row >= RowCount || !force && row == _row) return;
        _row = row;
        SetCount(MaxAffordable());
    }

    void SetJogButton(string name, string preset, string tooltip)
    {
        if (_jog.Find(name) is not { } btn) return;
        var path = $"UI/Common/JogDial/Buttons/{preset}.(JogDialButton).xdb";
        if (Game.Instance.Fs.Exists(path)) UiDrawableHelper.Apply(btn, Game.Instance.Xdb.Load(path).Root!, path);
        btn.TooltipText = UiResources.StripMarkup(TownUi.Text(tooltip, preset));
    }

    /// <summary>006dd9d0: min(pool, purse / cost).</summary>
    int MaxAffordable()
    {
        if (_row >= RowCount || !Game.Instance.Db.Creatures.TryGetValue(RowCreature(_row), out var def)) return 0;
        return Math.Max(0, Math.Min(Available(_row), H5.Adventure.Engine.Adventure.Affordable(Me.Purse, def.Cost)));
    }

    void SetCount(int n, bool updateEdit = true)
    {
        _count = Math.Clamp(n, 0, MaxAffordable());
        if (updateEdit && _jog.Find("jd_editbox") is UiEditLine edit) edit.Value = _count.ToString();
        Refresh();
    }

    void Recruit(int n)
    {
        if (n <= 0 || _row >= RowCount) return;
        if (Apply(new RecruitCmd(Object, Rows[_row] + 1, n))) SetCount(MaxAffordable());
    }

    List<(int Row, string Creature, int Count)> HireAllPlan() =>
        Adv.Session.Game.DwellingVisitor(Object, Me.Index) is { } h ? Adv.Session.Game.DwellingHireAllPlan(Object, Me.Purse, h.Army) : new();

    void AskHireAll()
    {
        var plan = HireAllPlan();
        if (plan.Count == 0) return;
        var total = new H5.Adventure.State.Purse();
        foreach (var (_, creature, n) in plan) total.Add(Game.Instance.Db.Creatures[creature].Cost, n);
        var cost = new H5.Core.Data.Resources(total[0], total[1], total[2], total[3], total[4], total[5], total[6]);
        // 006e3050 → 0077fcc0: the text, then the money strip of the total (007808c0); the strip is given the total as
        // both cost and purse (the same pointer twice, 006e31c3 / 006e31c6), so it is never red.
        var text = TownUi.Text("UI/HireCreatures/buy_all_text_format.txt", "");
        AdvDialogs.YesNo(this, TownUi.Text("UI/HireCreatures/buy_all_header.txt", ""), text, null, yes =>
        {
            if (yes && Apply(new HireAllCmd(Object))) SetCount(MaxAffordable());
        }, null, cost, new H5.Adventure.State.Purse(cost));
    }

    public override void Refresh()
    {
        base.Refresh();
        var db = Game.Instance.Db;
        Ui.Find("name_header")?.SetValue("name", Adv.ObjectTitle(Object));
        var icon = DwellingIcon();
        for (int i = 0; i < 7; i++)
        {
            var item = $"hire_window/item_{i}";
            bool used = i < RowCount && db.Creatures.ContainsKey(RowCreature(i));
            Ui.SetVisible(item, used);
            if (!used) continue;
            // Map dwellings hold one creature per row: no upgrade columns.
            foreach (var w in new[] { "creature_upgraded", "creature_alt_upgraded", "creature_upg_back", "creature_alt_upg_back" })
                Ui.SetVisible($"{item}/{w}", false);
            // Every row's column frame stays shown (item +0x88, visible in the layout; one column here).
            Ui.SetVisible($"{item}/creature_upgrade_selection", true);
            TownUi.SetPicture(Ui.Find($"{item}/dwelling"), icon);
            var cr = Ui.Find($"{item}/creature");
            TownUi.SetPicture(cr, TownUi.CreatureIcon(RowCreature(i)));
            (cr?.FindChild("text", false, false) as UiNode)?.SetValue("value", Available(i).ToString());
            var def = Ui.Find($"{item}/definition");
            def?.SetText(UiResources.Instance.Text(Item + "definition.txt"));
            def?.SetValue("count", Available(i).ToString());
            def?.SetValue("growth", db.Creatures[RowCreature(i)].WeeklyGrowth.ToString());
        }
        if (_row < RowCount && db.Creatures.TryGetValue(RowCreature(_row), out var cd))
        {
            // 006de3c0 (creature tab) → 0078e870: the selected creature without a hero, as the creature info window.
            H5Reborn.Interaction.CreatureInfoWindow.Fill(Ui, "creature_info", cd, Available(_row), null, Adv.Session.S.MoonWeek);
            // Cost of the selected count (CreatureCountHolder: wood … gold, red when not affordable).
            int[] unit = { cd.Cost.Wood, cd.Cost.Ore, cd.Cost.Mercury, cd.Cost.Crystal, cd.Cost.Sulfur, cd.Cost.Gem, cd.Cost.Gold };
            TownUi.SetCostStrip(Ui.Find("CreatureCountHolder"), unit.Select(u => u * Math.Max(1, _count)).ToArray(), Me);
        }
        TownHireScreen.ShowSelection(Ui, _row < RowCount ? Ui.Find($"hire_window/item_{_row}/creature") : null);
        // 006de3c0: on the creature tab the dial's Buy and HireAll are disabled (dial vf 8(2, 0) / (4, 0)).
        if (_jog.Find("button_2") is { } buy) buy.Enabled = _count > 0 && !_infoTab;
        if (_jog.Find("button_4") is { } all) all.Enabled = !_infoTab && HireAllPlan().Count > 0;
        if (_jog.Find("button_1") is { } minus) minus.Enabled = _count > 0;
        if (_jog.Find("button_3") is { } plus) plus.Enabled = _count < MaxAffordable();
    }

    Texture2D? DwellingIcon()
    {
        var href = (string?)Dwelling.Shared.Raw?.Element("Icon128")?.Attribute("href");
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(href, Dwelling.Shared.Path).Path);
    }
}
