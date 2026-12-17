using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Ui;
using H5Reborn.Town;
using H5Reborn.Ui;
using TownBuildState = H5.Adventure.Engine.Adventure.TownBuildState;

namespace H5Reborn.Adventure;

/// <summary>
/// The adventure "information" box (UI/MissionObjectives/Main): Mission Objectives, Mission Log and Kingdom
/// Overview tabs, the Puzzle Map button and Close. The kingdom tab lists the player's towns or heroes with the
/// stock townview1 / heroview1 templates (items of the scroll_area container, scrolled by the screen's
/// scroll_of_views bar: 005bba30 / 005baa00), the kingdom's resources with their daily income, the moon week and
/// the date.
/// </summary>
public sealed partial class MissionBoxScreen : Control
{
    const string Ko = "UI/MissionObjectives/KingdomOverview/";
    static readonly string[] ResKeys = { "wood", "ore", "mercury", "crystals", "sulfur", "gems", "gold" };

    readonly AdventureScreen _adv;
    readonly UiScreen _ui;
    readonly List<UiNode> _views = new();
    string _tab = "TabKingdom";
    /// <summary>
    /// The kingdom page's list (page +0x40: 1 towns, 0 heroes). 005baa00 stores it in the global DAT_00fd8a2c
    /// (= heroes) and 005bba30 starts a new page from it, so the choice outlives the box.
    /// </summary>
    static bool _heroesShown;
    bool _heroes { get => _heroesShown; set => _heroesShown = value; }
    readonly UiScrollableContainer? _area, _left, _right;
    // 005ba510: the kingdom list's scroll position per page (towns +4, heroes +0xc) is stored in a 9-entry array of
    // 0x1c-byte records indexed by the player (+0x48 ← +0x30), owned by the box's controller (005ba3a0, built by
    // 005bb180 with the adventure screen's handlers), so it outlives the box: kept per adventure screen and player.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AdventureScreen, Dictionary<int, float[]>> KingdomPos = new();
    float[] _kingdomPos => KingdomPos.GetOrCreateValue(_adv).TryGetValue(Shown.Index, out var p) ? p : KingdomPos.GetOrCreateValue(_adv)[Shown.Index] = new float[2];
    // 005b8510 / 005b4350: each hero view's mode (1 = inventory, 0 = abilities) comes from a per-player list of
    // (hero, mode) pairs in the same controller record (page[0x13] + 0x10 + player * 0x1c), default 1; the
    // show_hero_artifacts / show_hero_abilities handlers (005b4c10 / 005b4c80) switch it for the clicked view's hero.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AdventureScreen, Dictionary<(int, HeroState), bool>> HeroModes = new();
    bool HeroInventory(HeroState h) => !HeroModes.GetOrCreateValue(_adv).TryGetValue((Shown.Index, h), out var m) || m;
    readonly Dictionary<UiNode, HeroState> _viewHeroes = new();

    public MissionBoxScreen(AdventureScreen adv, string tab = "TabKingdom")
    {
        _adv = adv;
        _tab = tab;
        Name = "MissionBox";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
        _ui = new UiScreen("UI/MissionObjectives/Main.(WindowSimple).xdb");
        AddChild(_ui);
        // 005ba510 runs from 005baa00 (page rebuild) and 005bd890; ours stores the position when the box goes away too.
        TreeExiting += () => { if (_tab == "TabKingdom" && _views.Count > 0) SaveKingdomPos(); };
        var bus = _ui.Bus;
        bus.On("objectives_close", Close);
        bus.On("tab_objectives", () => ShowTab("TabObjectives"));
        bus.On("tab_log", () => ShowTab("TabLog"));
        bus.On("tab_kingdom", () => ShowTab("TabKingdom"));
        // 005bb050 / 005bb090: only on the kingdom tab and when the page has towns / heroes (box +0x1cc / +0x1cd).
        bus.On("kingdom_overview_towns", () => { if (_tab != "TabKingdom" || !ShownTowns().Any()) return; SaveKingdomPos(); _heroes = false; Refresh(); });
        bus.On("kingdom_overview_heroes", () => { if (_tab != "TabKingdom" || !ShownHeroes().Any()) return; SaveKingdomPos(); _heroes = true; Refresh(); });
        bus.On("puzzle", () => { Close(); _adv.ShowPuzzleMap(); });
        bus.On("spell_book", (_, source) => CastFrom(source));
        bus.On("show_hero_artifacts", (_, source) => SetHeroMode(source, true));
        bus.On("show_hero_abilities", (_, source) => SetHeroMode(source, false));
        foreach (var t in new[] { "townview1", "heroview1" }) _ui.SetVisible(t, false);
        // 005bba30: scroll_area takes the screen's scroll_of_views bar (container slot 14).
        _area = _ui.Find("scroll_area") as UiScrollableContainer;
        _area?.SetScrollBar(_ui.Find("scroll_of_views") as UiScrollBar);
        _left = _ui.Find("ScrollContaner1") as UiScrollableContainer;
        _right = _ui.Find("ScrollContaner2") as UiScrollableContainer;
    }

    /// <summary>005ba510: the slider value (vf 0x10) is kept as an int (FISTP under the exe's round-toward-zero mode).
    /// 005baa00 puts it back after focusing the kept view (vf 0x1c, index clamped to the list) on the page the global
    /// DAT_00fd8a2c names.</summary>
    void SaveKingdomPos() { if (_area != null) _kingdomPos[_heroes ? 1 : 0] = MathF.Truncate(_area.ScrollPosition); }

    PlayerState Me => _adv.Session.Human;

    /// <summary>
    /// The shown player (page +0x30): 005bba30 sets it to the viewer (+0x2c) whenever the page is built; a click on an
    /// ally's flag (005b3470) sets it to that player. 005baa00 builds the views of the shown player only (players of the
    /// viewer's team, 00a85030, equal to +0x30), and the resources / income (005b2e40) are the shown player's.
    /// </summary>
    int _shownIndex = -1;
    PlayerState Shown => _adv.Session.S.Players.Find(q => q.Index == _shownIndex) ?? Me;
    List<TownState> ShownTowns() => _adv.Session.Game.TownsOf(Shown.Index).ToList();
    List<HeroState> ShownHeroes() => _adv.Session.S.Heroes.Where(h => h.Alive && h.Owner == Shown.Index && !h.Garrisoned).ToList();

    /// <summary>
    /// 005baa00: the viewer's allies (players 1..8 of the viewer's team, 00a85030, other than the viewer) in player order,
    /// the list at page +0x34; 005b2070(i): i = 0 the viewer, i &gt; 0 the list's entry i − 1.
    /// </summary>
    List<PlayerState> FlagPlayers()
    {
        var me = Me;
        var list = new List<PlayerState> { me };
        list.AddRange(_adv.Session.S.Players.Where(q => q.Index != me.Index && _adv.Session.Game.SameTeam(q.Index, me.Index)).OrderBy(q => q.Index));
        return list;
    }

    /// <summary>Dev (`--adventure-open=heroes`): the kingdom tab's hero list.</summary>
    public void ShowHeroesForDev() { _heroes = true; Refresh(); }

    /// <summary>Dev (`--adventure-open=kingdom+ally|building|weekly|face|gold|goldcount|heroes+machine|item|objectives+questN`): "ally" left-clicks Flag2 of KO_Allies; "machine"
    /// presses the right button over the first shown war machine slot of the first hero view.</summary>
    public void DevAct(string act)
    {
        if (act == "ally" && _ui.Find("KO_Allies/Flag2") is { } flag)
            // A left release over its middle once the page is laid out (005bb970 acts on the release).
            GetTree().CreateTimer(1.0).Timeout += () => _Input(new InputEventMouseButton
                { ButtonIndex = MouseButton.Left, Pressed = false, Position = flag.GetGlobalTransformWithCanvas() * (flag.Size / 2) });
        else if (act is "building" or "weekly" or "face" or "item" && _views.Count > 0)
        {
            // `kingdom+building|weekly|face`: the right button held over the first town view's TownBuilding1 / first
            // weekly creature / town face.
            var w = act switch { "building" => F(_views[0], "TownBuilding1"), "item" => Enumerable.Range(2, 10).Select(i => F(_views[0], $"BlockA/Item{i}")).FirstOrDefault(n => n is { Visible: true }), "weekly" => F(F(_views[0], "WeeklyCreatures"), "Creature1"), _ => F(_views[0], "TownFace") };
            if (w != null) GetTree().CreateTimer(1.0).Timeout += () =>
            {
                GD.Print($"[H5] dev right hold {act}: {w.GetGlobalRect()}");
                w.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = w.Size / 2 });
            };
        }
        else if (act is "gold" or "goldcount" && _ui.Find(act == "gold" ? "KO_Resources/gold_income" : "KO_Resources/gold_count") is { } res)
            // `kingdom+gold|goldcount`: the right button held over gold_income / gold_count (the SResourseTooltip).
            GetTree().CreateTimer(1.0).Timeout += () =>
                res.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = res.Size / 2 });
        else if (act.StartsWith("quest") && int.TryParse(act[5..] is { Length: > 0 } q ? q : "0", out int qi))
            // `objectives+questN`: a left release over the N-th entry of ScrollContaner1 (005bb970 → 005b4e30).
            GetTree().CreateTimer(1.0).Timeout += () =>
            {
                if (_left?.Items is not { } items || qi >= items.Count || items[qi] is not { } item) return;
                GD.Print($"[H5] dev quest release {qi}: {item.GetGlobalRect()}");
                _Input(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = item.GetGlobalTransformWithCanvas() * (item.Size / 2) });
            };
        else if (act == "machine" && _views.Count > 0)
            for (int i = 1; i <= 4; i++)
                if (F(_views[0], $"WarMachines/Machine{i}") is { Visible: true } slot)
                {
                    slot.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = slot.Size / 2 });
                    break;
                }
    }

    public override void _Ready() => ShowTab(_tab);

    void ShowTab(string tab)
    {
        if (_tab == "TabKingdom" && _views.Count > 0) SaveKingdomPos();
        _tab = tab;
        _ui.ShowOnly(tab switch { "TabObjectives" => "Objectives", "TabLog" => "Log", _ => "KingdomOverview" }, "Objectives", "Log", "KingdomOverview");
        // The Puzzle Map button shares its place with the kingdom's Towns button.
        _ui.SetVisible("Puzzle", tab != "TabKingdom");
        // 005b2230: the tab buttons keep their data state; the shown tab's button is disabled (secondary vf 0x3c(tab != i)),
        // the others enabled.
        foreach (var t in new[] { "TabObjectives", "TabLog", "TabKingdom" })
            if (_ui.Find(t) is { } b) b.Enabled = t != tab;
        Refresh();
    }

    void Close() => QueueFree();

    /// <summary>The hero of each shown Cast button (005b3650 finds the hero of the clicked window).</summary>
    readonly Dictionary<UiNode, HeroState> _casters = new();

    /// <summary>
    /// spell_book (005b3d00, kingdom tab only): the hero of the clicked view is selected (when 006cbbf0 allows it; ours:
    /// the player's own hero), its adventure spell book opens (00688f90) and the box closes (00838c10).
    /// </summary>
    void CastFrom(UiNode? source)
    {
        if (_tab != "TabKingdom" || source == null || !_casters.TryGetValue(source, out var hero) || !hero.Alive) return;
        Close();
        if (hero.Owner == Me.Index) _adv.SelectForSpellbook(hero);
        _adv.OpenSpellbookFor(hero, _adv.DialogLayer);
    }

    /// <summary>
    /// show_hero_artifacts (005b4c10) / show_hero_abilities (005b4c80): kingdom tab only; the sender's view (005b1f60,
    /// -1 unless the hero list is shown) is refilled in the new mode (005b4350(1 / 0)) and the mode is kept for its hero.
    /// </summary>
    void SetHeroMode(UiNode? source, bool inventory)
    {
        if (_tab != "TabKingdom" || !_heroes) return;
        for (Node? n = source; n != null; n = n.GetParent())
        {
            if (n is not UiNode v || !_viewHeroes.TryGetValue(v, out var h)) continue;
            HeroModes.GetOrCreateValue(_adv)[(Shown.Index, h)] = inventory;
            FillHeroBlocks(v, h, inventory);
            return;
        }
    }

    /// <summary>
    /// The screen's button release 005bb970 (CMissionBox, secondary vtable 00e24584 slot 0x1c through the thunk 005beb90):
    /// for button 1 it asks 005b4e30, then 005b3470 with the release point, and always ends in the base release 00a51930
    /// (the captured window's own release). Button 1 is the left one: the command win_left_button_up (bound in 00489550)
    /// runs 00a4e310 = the root's vf 0x1c(point, 1), win_right_button_up 00a4e410 passes 2 (and the presses 00a4e2b0 /
    /// 00a4e3b0 vf 0x18 with 1 / 2; the screen keeps them as a mask, 004878d0 / 004878f0, and its drags follow bit 1).
    /// 005b3470 hit-tests the point against the page (vf 0x48 shown, vf 0x5c inside), KO_Allies and each flag, wherever the
    /// press was, so a flag acts on the left release over it.
    /// </summary>
    public override void _Input(InputEvent e)
    {
        if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } mb || !IsVisibleInTree()) return;
        if (ShowQuest(mb.Position)) return;
        if (_ui.Find("KO_Allies") is not { } allies || !allies.IsVisibleInTree()) return;
        foreach (var (flag, target) in _flagPlayer)
        {
            if (!GodotObject.IsInstanceValid(flag) || !flag.IsVisibleInTree() || target < 0) continue;
            var local = flag.GetGlobalTransformWithCanvas().AffineInverse() * mb.Position;
            if (!new Rect2(Vector2.Zero, flag.Size).HasPoint(local)) continue;
            if (target == Shown.Index) return;
            SaveKingdomPos();
            _shownIndex = target;
            Refresh();
            return;
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
    }

    void Refresh()
    {
        foreach (var v in _views) _ui.RemoveInstance(v);
        _views.Clear();
        _casters.Clear();
        _viewHeroes.Clear();
        foreach (var c in new[] { _area, _left, _right }) c?.ClearItems();
        if (_tab == "TabKingdom") RefreshKingdom();
        else if (_tab == "TabObjectives") RefreshObjectives();
    }

    // ---------------------------------------------------------------- objectives

    /// <summary>The entries of ScrollContaner1 (box +0xc: window, objective), filled by 005b5b30 (005bd090 / 0055af30).</summary>
    readonly List<(UiNode Window, string Caption, string Description)> _questEntries = new();

    /// <summary>The entry whose text ScrollContaner2 shows (−1: none; the box opens with it empty, 005bbd40 fills only
    /// ScrollContaner1). Kept across our tab refreshes as the exe keeps the container's items while the box is open.</summary>
    int _quest = -1;

    /// <summary>
    /// Left: "Scenario info", then "Primary objectives" and "Secondary objectives" (005b5e70 → 005b5de0 per group, the
    /// header only when the group lists one), each followed by QuestName buttons. 005b5b30 lists the player's objectives
    /// that are shown (vf 0x10 = +0x58): QuestDesc the caption (vf 0x20 = 00c5f5b0: the obscure caption while unknown),
    /// the Marker in state 3 / 0 / 1 / 2 for unknown / active / completed / failed (hidden for a scenario info). The
    /// right side stays empty until a left release over an entry (<see cref="ShowQuest"/>, 005b4e30).
    /// </summary>
    void RefreshObjectives()
    {
        var map = _adv.Session.Map;
        var mine = (_adv.Session.S.Objectives ?? new()).Where(o => o.Player == Me.Index && o.Visible && o.Kind != 0).ToList();
        (string Name, string Text, int Marker) Entry(H5.Adventure.State.ObjectiveRt o)
        {
            var d = o.Def >= 0 && o.Def < map.Objectives.Count ? map.Objectives[o.Def] : null;
            string caption = d == null
                ? (o.Name.Length > 0 ? AdvTexts.Rpg(o.Name) : "") is { Length: > 0 } t ? t : AdventureScreen.GoalText(H5.Adventure.Engine.Adventure.ObjectiveKindName(o.Kind))
                : o.State == 1 && d.ObscureCaption is { Length: > 0 } oc ? oc
                : d.Caption is { Length: > 0 } c ? c : AdventureScreen.GoalText(d.Kind);
            // vf 0x28 = 00c5f980: the description (+0x48), an empty text while the objective is unknown (state 1).
            string text = o.State == 1 ? ""
                : d == null ? (o.Name.EndsWith("_NAME") ? AdvTexts.Rpg(o.Name[..^5] + "_DESC") : "")
                : d.Description ?? "";
            return (caption, text, o.State switch { 0 => -1, 1 => 3, 2 => 0, 3 => 1, _ => 2 });
        }
        var entries = new List<(string Header, List<(string Name, string Text, int Marker)> Items)>
        {
            ("UI/MissionObjectives/scenarioinfo.(windowstatictext).xdb", new() { (map.Name, map.Description, -1) }),
            ("UI/MissionObjectives/MainQuests.(WindowStaticText).xdb", mine.Where(o => !o.Secondary).Select(Entry).ToList()),
            ("UI/MissionObjectives/SideQuests.(WindowStaticText).xdb", mine.Where(o => o.Secondary).Select(Entry).ToList()),
        };
        // 005b5e70: the headers (ID_SCENARIO_INFO / ID_MAIN_QUESTS / ID_SIDE_QUESTS clones) and the quest buttons
        // are items of ScrollContaner1; the clicked entry's text goes into ScrollContaner2.
        _questEntries.Clear();
        if (_left == null) return;
        var questTemplate = UiResources.Instance.LoadWindow("UI/MissionObjectives/QuestName.(WindowMSButton).xdb");
        foreach (var (header, items) in entries)
        {
            if (items.Count == 0) continue;
            var h = _ui.Instantiate(UiResources.Instance.LoadWindow(header), _left.Window, new Int2(0, 0));
            _views.Add(h);
            _left.AddItem(h);
            foreach (var (name, text, markerState) in items)
            {
                var q = _ui.Instantiate(questTemplate, _left.Window, new Int2(0, 0));
                F(q, "QuestDesc")?.SetText($"<body>{name}");
                if (F(q, "Marker") is { } marker)
                {
                    marker.Visible = markerState >= 0;
                    if (markerState >= 0) marker.SetState(markerState);
                }
                _questEntries.Add((q, name, text));
                _views.Add(q);
                _left.AddItem(q);
            }
        }
        if (_quest >= 0 && _quest < _questEntries.Count) FillQuestText(_questEntries[_quest]);
    }

    /// <summary>
    /// 005b4e30 (the box's left release, before the flags): when ScrollContaner1 is shown (vf 0x48) and holds the point
    /// (vf 0x5c), the entry whose window holds it (the list at +0xc) is shown in ScrollContaner2; no entry = not handled.
    /// </summary>
    bool ShowQuest(Vector2 point)
    {
        if (_tab != "TabObjectives" || _left == null || !_left.IsVisibleInTree() || !Holds(_left, point)) return false;
        for (int i = 0; i < _questEntries.Count; i++)
        {
            if (!GodotObject.IsInstanceValid(_questEntries[i].Window) || !Holds(_questEntries[i].Window, point)) continue;
            _quest = i;
            if (_right != null)
            {
                var old = _right.Items.ToList();
                _right.ClearItems();
                foreach (var w in old) { _views.Remove(w); _ui.RemoveInstance(w); }
            }
            FillQuestText(_questEntries[i]);
            return true;
        }
        return false;
    }

    static bool Holds(Control c, Vector2 point) =>
        new Rect2(Vector2.Zero, c.Size).HasPoint(c.GetGlobalTransformWithCanvas().AffineInverse() * point);

    /// <summary>
    /// 005b4e30's fill of ScrollContaner2 (cleared by vf 0x2c): an ID_SCENARIO_INFO clone (scenarioinfo) whose text
    /// (+0xf8, 007c5c60) is the caption (objective vf 0x20), a CDBID_OBJECTIVE_SEPARATOR (Separator) and a
    /// CDBID_WINDOWSTATICTEXT_BIO (Bio) with the description (vf 0x28), added in that order (vf 8). Then, for an
    /// active objective (vf 0x30 = 00c5fc30: +0xb0 in state 2, else none), one separator and a Bio per progress line —
    /// not ported (AUDIT_ADVENTURE "Objectives: the clicked entry's text").
    /// </summary>
    void FillQuestText((UiNode Window, string Caption, string Description) e)
    {
        if (_right == null) return;
        var title = _ui.Instantiate(UiResources.Instance.LoadWindow("UI/MissionObjectives/scenarioinfo.(windowstatictext).xdb"), _right.Window, new Int2(0, 0));
        title.SetText(e.Caption);
        var separator = _ui.Instantiate(UiResources.Instance.LoadWindow("UI/MissionObjectives/Separator.(WindowSimple).xdb"), _right.Window, new Int2(0, 0));
        var bio = _ui.Instantiate(UiResources.Instance.LoadWindow("UI/MissionObjectives/Bio.(WindowStaticText).xdb"), _right.Window, new Int2(0, 0));
        bio.SetText($"<body_bright>{e.Description}");
        foreach (var w in new[] { title, separator, bio })
        {
            _views.Add(w);
            _right.AddItem(w);
        }
    }

    // ---------------------------------------------------------------- kingdom

    static UiNode? F(Node? root, string path)
    {
        Node? cur = root;
        foreach (var part in path.Split('/'))
            cur = cur?.FindChild(part, true, false);
        return cur as UiNode;
    }

    static string T(string file, string fallback = "") => TownUi.Text(Ko + file, fallback);

    /// <summary>
    /// The resource tooltip, CTooltipConvertFun&lt;NUI::SResourseTooltip&gt; 00671fa0 (registered by 00db22a0): template
    /// SIMPLE_TEXT_TOOLTIP, whose "text" window reads UI/ResourceBar/tooltip.txt, with name = the resource's
    /// ResourcesInfo name (009d0920 → 00ad5aa0) and strings = the lines below in UIGameRoot RelatedTexts
    /// resource_tooltip (007c4b30). The creator's level (006b79b0: 1 after ToFullTooltipDelay) odd → first "stock"
    /// (stock = purse, record +0x3e4, always), then 00671e80 per source — a line income_string (source = the key's text,
    /// income = the value) only when the value is above 0 — the mines (00671a30: the key Wood / Ore / Mercury / Crystal /
    /// Sulfur / Gem / Gold; mine sets +0x8c − abandoned − warrens), abandoned_mines, dwarven_warrens, grail, townhalls,
    /// townbonuses, resourcesilos, capitol, peasants, tradeguilds, treasurecaves, artifacts, abilities; at every level
    /// total_income (heroes + towns + mines, 00672621).
    /// </summary>
    internal static string ResourceTooltip(int r, int stock, H5.Adventure.Engine.IncomeSources src, bool full)
    {
        static string Rt(string key) => UiGameRoot.RelatedText("resource_tooltip", key) ?? "";
        var sb = new System.Text.StringBuilder();
        void Line(string key, int value)
        {
            if (value > 0) sb.Append(Rt("income_string").Replace("<value=source>", Rt(key)).Replace("<value=income>", value.ToString()));
        }
        if (full)
        {
            sb.Append(Rt("stock").Replace("<value=stock>", stock.ToString()));
            Line(H5.Adventure.State.Purse.Names[r], src.Mines[r]);
            Line("abandoned_mines", src.AbandonedMines[r]);
            Line("dwarven_warrens", src.DwarvenWarrens[r]);
            Line("grail", src.Grail[r]);
            Line("townhalls", src.TownHalls[r]);
            Line("townbonuses", src.TownBonuses[r]);
            Line("resourcesilos", src.ResourceSilos[r]);
            Line("capitol", src.Capitol[r]);
            Line("peasants", src.Peasants[r]);
            Line("tradeguilds", src.TradeGuilds[r]);
            Line("treasurecaves", src.TreasureCaves[r]);
            Line("artifacts", src.Artifacts[r]);
            Line("abilities", src.Abilities[r]);
        }
        Line("total_income", src.Total[r]);
        string fmt = UiResources.Instance.Text("UI/ResourceBar/tooltip.txt") ?? "<value=name><value=strings>";
        return fmt.Replace("<value=name>", AdvTexts.ResourceInfoName(r)).Replace("<value=strings>", sb.ToString());
    }

    void RefreshKingdom()
    {
        var game = _adv.Session.Game;
        var s = _adv.Session.S;
        _ui.Find("KingdomHeader")?.SetText($"<h1>{T("Kingdom_Header.txt", "Kingdom Overview")}");
        // 005bb130 (on opening the page): with no towns but heroes the hero list is shown, and the other way round.
        if (_shownIndex < 0) _shownIndex = Me.Index;
        bool hasTowns = ShownTowns().Count > 0, hasHeroes = ShownHeroes().Count > 0;
        if (!_heroes && !hasTowns && hasHeroes) _heroes = true;
        else if (_heroes && !hasHeroes && hasTowns) _heroes = false;
        // 005b2230: KO_Towns (box +0x18c) / KO_Heroes (+0x190) shown on the kingdom tab; state 1 (no commands) on the list
        // shown when it has entries, else 0; enabled when the list has entries and is not the one shown.
        SetSwitch("KO_Towns", !_heroes, hasTowns);
        SetSwitch("KO_Heroes", _heroes, hasHeroes);
        // 005baa00: one clone of townview1 / heroview1 per town / hero, shown and added to scroll_area (slot 8).
        if (_area != null)
        {
            if (_heroes)
            {
                var heroes = ShownHeroes();
                for (int i = 0; i < heroes.Count; i++) AddView(HeroView(_area, heroes[i], i));
            }
            else
            {
                var towns = ShownTowns();
                for (int i = 0; i < towns.Count; i++) AddView(TownView(_area, towns[i], i));
            }
            _area.RestorePosition(_kingdomPos[_heroes ? 1 : 0]);
        }
        // Kingdom resources and their daily income.
        var shown = Shown;
        var income = game.ExpectedIncome(shown);
        var sources = game.ExpectedIncomeSources(shown);
        for (int r = 0; r < 7; r++)
        {
            var countW = _ui.Find($"KO_Resources/{ResKeys[r]}_count");
            var incomeW = _ui.Find($"KO_Resources/{ResKeys[r]}_income");
            countW?.SetValue("count", shown.Purse[r].ToString());
            incomeW?.SetValue("count", income[r].ToString());
            // 005b308a..005b30d5: one NUI::SResourseTooltip (00671920) set on both windows as their clicking tooltip
            // (006b7c80 → vf 0x74: right-hold); 005b2e40 sets no hover text, so %s_count keeps its data tooltip
            // (Text/Tooltips/ResourceBar/*.txt) and %s_income (empty TooltipFileRef) has none.
            int res = r, stock = shown.Purse[r];
            Control? Window()
            {
                StockTooltip.EnsureInit();
                return StockTooltip.Build(ResourceTooltip(res, stock, sources, full: false), _ui.UiScale);
            }
            if (countW != null) ClickingTooltip.Set(countW, Window);
            if (incomeW != null) ClickingTooltip.Set(incomeW, Window);
        }
        var week = _adv.Session.Db.MoonWeeks.FirstOrDefault(w => w.Id == s.MoonWeek)?.Name ?? "";
        var weekName = _ui.Find("KO_Resources/moon_week_name");
        weekName?.SetValue("text", week);
        // 005b2e40: the week's description (world +0xb0 → 00ad5ac0) is the name's tooltip.
        weekName?.SetTooltip(AdvTexts.WeekDescription(s.MoonWeek));
        var date = _ui.Find("KO_Resources/month_week_day");
        date?.SetValue("month", s.Month.ToString());
        date?.SetValue("week", s.WeekOfMonth.ToString());
        date?.SetValue("day", s.DayOfWeek.ToString());
        FillAllies();
    }

    /// <summary>
    /// 005b47c0: KO_Allies is hidden when the viewer has no ally (page +0x34 empty); else shown, and Flag1..8 take the
    /// players of 005b2070 (the viewer, then the allies): a flag without a player (or without its FlagIcon /
    /// FlagIconPushed / FlagBack) is hidden; else shown, its tooltip (vf 0x68) the player's name (vf 0x38), and when the
    /// player's race (vf 0x34) − 3 indexes the colour scheme's list (PlayerColourSchemes[colour (vf 0x30), 00a55b10]
    /// +0x28, 0x14-byte items) that item's TownFlag (006710a0) goes to the flag (vf 0xa4), FlagIcon (shown unless the
    /// player is the shown one) and FlagIconPushed (shown when he is) and FlagBack, FlagBack tinted (vf 0x11c(0x20,
    /// 0x20, 0x20, 100)). A left release on a flag (005b3470, see <see cref="_Input"/>) whose player is not the shown one
    /// shows that player.
    /// </summary>
    void FillAllies()
    {
        if (_ui.Find("KO_Allies") is not { } allies) return;
        var players = FlagPlayers();
        allies.Visible = players.Count > 1;
        if (players.Count <= 1) return;
        for (int i = 0; i < 8; i++)
        {
            if (F(allies, $"Flag{i + 1}") is not { } flag) continue;
            var p = i < players.Count ? players[i] : null;
            UiNode? icon = F(flag, "FlagIcon"), pushed = F(flag, "FlagIconPushed"), back = F(flag, "FlagBack");
            if (p == null || icon == null || pushed == null || back == null) { flag.Visible = false; continue; }
            flag.Visible = true;
            var name = _adv.PlayerNameOf?.Invoke(p.Index) ?? "";
            flag.SetTooltip(name.Length > 0 ? name : null);
            if (MailPage.SchemeTownFlag(p, fallback: false) is { } tex)
            {
                bool isShown = p.Index == Shown.Index;
                TownUi.SetPicture(flag, tex);
                icon.Visible = !isShown; TownUi.SetPicture(icon, tex);
                pushed.Visible = isShown; TownUi.SetPicture(pushed, tex);
                TownUi.SetPicture(back, tex);
                back.SelfModulate = new Color(0x20 / 255f, 0x20 / 255f, 0x20 / 255f, 100 / 255f);
            }
            flag.MouseFilter = Control.MouseFilterEnum.Stop;
        }
        for (int i = 0; i < 8; i++)
            if (F(allies, $"Flag{i + 1}") is { } f) _flagPlayer[f] = i < players.Count ? players[i].Index : -1;
    }
    readonly Dictionary<UiNode, int> _flagPlayer = new();

    void SetSwitch(string name, bool shown, bool has)
    {
        if (_ui.Find(name) is not { } b) return;
        if (b.Window.ButtonStates.Count > 1) b.SetState(shown && has ? 1 : 0);
        b.Enabled = has && !shown;
    }

    void AddView(UiNode v)
    {
        _views.Add(v);
        _area!.AddItem(v);
    }

    /// <summary>
    /// The kingdom overview's clicking tooltips (006b7c80 → window vf 0x74): every record these views build is a 0x48
    /// SObjCommonTooltip (00585cb0 + vtable 00e1564c, or 00585d40) — town face 005b6bcb, buildings 005b7199, the hero
    /// face 005b57c0, the weekly (005b73e4..) and available (005b5747) creature cells — drawn in ADV_OBJ_TOOLTIP_WND_ID
    /// while the right button is held (<see cref="ClickingTooltip"/>), not as a hover text. <paramref name="tip"/> is
    /// the record's name, a line break, then its description.
    /// </summary>
    static void Hold(UiNode? n, string? tip)
    {
        if (n == null) return;
        if (tip == null) { ClickingTooltip.Set(n, null, () => 1f); return; }
        int br = tip.IndexOf('\n');
        string name = br < 0 ? tip : tip[..br], desc = br < 0 ? "" : tip[(br + 1)..];
        ClickingTooltip.SetCommon(n, () => (name, desc, ""), () => n.Screen?.UiScale ?? 1f);
    }

    static void SetCreatures(Node? block, IReadOnlyList<(string? Creature, int Count)> slots, bool plus = false,
        bool showZero = false, IReadOnlyList<bool>? colour = null, Action<UiNode, int>? tip = null)
    {
        for (int i = 1; i <= 7; i++)
        {
            var cell = F(block, $"Creature{i}");
            if (cell == null) continue;
            var (creature, count) = i - 1 < slots.Count ? slots[i - 1] : (null, 0);
            bool show = creature != null && (count > 0 || showZero);
            TownUi.SetPicture(cell, show ? TownUi.CreatureIcon(creature!) : null);
            // 005b5330: each shown cell gets a clicking tooltip (006b7c80 → vf 0x74) of the entry's record (+0xc).
            if (show) tip?.Invoke(cell, i - 1);
            var num = F(cell, "CreatureNumber");
            if (num == null) continue;
            num.Visible = show;
            num.SetValue("colorprefix", plus && (colour == null || (i - 1 < colour.Count && colour[i - 1])) ? T("Common/CreatureNumber_positive.txt", "<color_positive>") : "");
            num.SetValue("prefix", plus ? "+" : "");
            num.SetValue("num_of_creatures", count.ToString());
        }
    }

    UiNode TownView(UiNode area, TownState t, int row)
    {
        var game = _adv.Session.Game;
        var v = _ui.Instantiate(_ui.Find("townview1")!.Window, area.Window, new Int2(0, 0), $"town{row}");
        var name = F(v, "TownName");
        name?.SetValue("TownName", TownTitle(t));
        name?.SetValue("TownLevel", t.DevLevel.ToString());
        // 005b66b9..005b6757: for a town of another player (an ally's: owner vf 0x2c != the viewer) TownOwnerPrefix is the
        // name window's related text OwnedBy and TownOwner 004fdb60(owner, 1), the colour tag and the player's name.
        bool other = t.Owner >= 0 && t.Owner != Me.Index;
        name?.SetValue("TownOwnerPrefix", other ? RtKeep(name, "OwnedBy") : "");
        name?.SetValue("TownOwner", other ? _adv.TeamPlayerName(t.Owner) : "");
        var face = F(v, "TownFace");
        TownUi.SetPicture(face, KingdomTownIcon(t));
        var state = game.BuildState(t);
        foreach (var (marker, st) in new[] { ("NothingBuild", TownBuildState.CanBuild), ("BuildDone", TownBuildState.BuiltToday),
                     ("BuildNoResources", TownBuildState.NoResources), ("BuildAllComplete", TownBuildState.AllComplete) })
            if (F(face, marker) is { } m) m.Visible = state == st;
        Hold(face, TownFaceTooltip(face, t));
        // 005b6cde: the town's whole daily income (vf 0x38 = 00cd43f0, one day): gold and the town type's silo resource
        // (vf 0x3c = 00cce840, the first positive one); silo_income's visibility is not touched.
        var inc = game.TownIncome(t);
        F(v, "TownIncome/gold_income")?.SetValue("count", inc[Purse.Gold].ToString());
        var silo = _adv.Session.Db.SiloIncome.GetValueOrDefault(t.Type);
        int[] sv = { silo.Wood, silo.Ore, silo.Mercury, silo.Crystal, silo.Sulfur, silo.Gem };
        int kind = Array.FindIndex(sv, x => x > 0);
        for (int r = 0; r < 6; r++)
            if (F(v, $"TownIncome/{ResKeys[r]}_icon") is { } icon) icon.Visible = r == kind;
        if (kind >= 0) F(v, "TownIncome/silo_income")?.SetValue("count", inc[kind].ToString());
        // 005b6f91: TownBuilding1 = building 1 (TB_FORT), TownBuilding2 = building 0 (TB_TOWN_HALL); hidden when the lookup fails.
        foreach (var (slot, type) in new[] { ("TownBuilding1", "TB_FORT"), ("TownBuilding2", "TB_TOWN_HALL") })
        {
            var b = F(v, slot);
            if (b != null) b.Visible = t.MaxLevel.ContainsKey(type) || t.Level(type) > 0;
            int level = t.Level(type), max = t.MaxLevel.GetValueOrDefault(type);
            var def = _adv.Session.Db.Building(t.Type, type, Math.Max(1, level));
            var view = def != null ? TownData.View(def) : null;
            TownUi.SetPicture(b, view?.IconHref is { } ih ? Game.Instance.LoadTexture(ih) : null);
            // 005b2cf0: name 00cd3fc0(1) and description 00cd4070(1) of the same built level as the icon (00cd4120(1));
            // 005b707d..005b71a1: an NWorld::STooltip (name, description, empty third) set as the clicking tooltip.
            Hold(b, view != null ? $"{view.Name}\n{view.Description}" : null);
            var lv = F(b, "BuildingLevels");
            lv?.SetValue("current", level.ToString());
            lv?.SetValue("max", max.ToString());
        }
        // 005b72a7 / 005b7e2a: both lists are packed (tiers without a creature leave no gap); available counts of 0 are
        // shown (005b5330 does not test the count); the weekly "plus" prefix always, its colour only when the total
        // differs from the base part.
        var weekly = new List<(string?, int)>();
        var weeklyColour = new List<bool>();
        var weeklyParts = new List<H5.Adventure.Engine.TownGrowth>();
        var avail = new List<(string?, int)>();
        for (int tier = 1; tier <= 7; tier++)
        {
            var c = game.DwellingCreature(t, tier, t.Level($"TB_DWELLING_{tier}") >= 2 ? 1 : 0);
            if (c == null) continue;
            int w = game.WeeklyGrowthOf(t, tier);
            weekly.Add((c, w));
            weeklyColour.Add(w != game.GrowthOf(t, tier).Weekly);
            weeklyParts.Add(game.GrowthOf(t, tier));
            avail.Add((c, t.Available[tier - 1]));
        }
        var weeklyBlock = F(v, "WeeklyCreatures");
        SetCreatures(weeklyBlock, weekly, plus: true, colour: weeklyColour,
            tip: (cell, i) => Hold(cell, WeeklyTooltip(weeklyBlock, weekly[i].Item1!, weeklyParts[i])));
        // 005b5330 without a record (the available list): a default STooltip of the creature's name (+0x44) and
        // description (+0x5c).
        SetCreatures(F(v, "AvailableCreatures"), avail, showZero: true,
            tip: (cell, i) => Hold(cell, Game.Instance.Db.Creatures.GetValueOrDefault(avail[i].Item1!) is { } cd ? $"{cd.Name}\n{cd.Description}" : null));
        // 005b841a: KO_TownInfo enabled by 0061a390 (the hero / player may enter the fort).
        if (F(v, "KO_TownInfo") is { } hire) { hire.Enabled = game.CanEnterFort(t); hire.Clicked += _ => OpenTown(t, "fort"); }
        if (F(v, "KO_TownPlan") is { } plan) plan.Clicked += _ => OpenTown(t, "hall");
        // Garrison (or the hero guarding the town) and the visiting hero.
        var s = _adv.Session.S;
        var guard = s.Heroes.FirstOrDefault(h => h.Alive && h.InTown == t.Object && h.Garrisoned);
        var visitor = s.Heroes.FirstOrDefault(h => h.Alive && h.InTown == t.Object && !h.Garrisoned);
        Slot(F(v, "TownSlotGarrison"), guard != null ? T("PanelTown/TownSlotHeader_GuardingHero.txt", "Guarding hero") : T("PanelTown/TownSlotHeader_Garrison.txt", "Garrison"),
            guard, guard?.Army ?? t.Garrison, t);
        Slot(F(v, "TownSlotVisiting"), T("PanelTown/TownSlotHeader_VisitingHero.txt", "Visiting hero"), visitor, visitor?.Army, t);
        if (guard != null && F(v, "TownSlotGarrison/Cast") is { } gc) _casters[gc] = guard;
        if (visitor != null && F(v, "TownSlotVisiting/Cast") is { } vc) _casters[vc] = visitor;
        return v;
    }

    void Slot(UiNode? slot, string header, HeroState? hero, Stack?[]? army, TownState t)
    {
        if (slot == null) return;
        F(slot, "TownSlotHeader")?.SetValue("SlotHeader", header);
        TownUi.SetPicture(F(slot, "TownSlotHero"), hero != null ? TownUi.HeroFace(hero, large: false) : null);
        // 005b81fe: TownSlotHero shown only with a hero; 005b82a5: Cast shown with a hero, enabled when he has spells (vf 0xcc).
        if (F(slot, "TownSlotHero") is { } face) { face.Visible = hero != null; Hold(face, hero != null ? BioSpecTooltip(hero) : null); }
        if (F(slot, "Cast") is { } cast) { cast.Visible = hero != null; cast.Enabled = hero != null && hero.Spells.Count > 0; }
        // BlockCreatures lays the seven stacks out with the first one beside the hero picture.
        SetCreatures(F(slot, "BlockCreatures"), army?.Select(st => (st?.Creature, st?.Count ?? 0)).ToList() ?? new List<(string?, int)>(),
            tip: army == null ? null : (cell, i) => StackTip(cell, army, i, hero, hero == null ? t : null));
    }

    /// <summary>
    /// 005b6300: an army's cells get the SCreatureInfoTooltip of their stack (004bd5d0(army, hero, week = army vf 0xb0))
    /// as the clicking tooltip — the creature tooltip window with the record's values, as the hire / army info screens.
    /// </summary>
    void StackTip(UiNode cell, Stack?[] army, int slot, HeroState? hero, TownState? town)
    {
        var game = _adv.Session.Game;
        H5Reborn.Ui.ClickingTooltip.Set(cell, () => slot < army.Length && army[slot] is { Count: > 0 } st
            ? H5Reborn.Combat.CreatureTooltip.BuildStack(st.Creature, st.Count, game.StackInfoValues(st, hero), game.StackInfoMoraleLuck(army, slot, hero, town))
            : null);
    }

    /// <summary>A related text as is (its spaces kept: OwnedBy is ", owned by "), only line ends dropped.</summary>
    static string RtKeep(UiNode? w, string name) =>
        w != null && w.Window.RelatedTexts.TryGetValue(name, out var path) ? (H5Reborn.Ui.UiResources.Instance.Text(path) ?? "").TrimEnd('\r', '\n') : "";

    /// <summary>A related text (window vf 0x10c) of a template window, "" when it has none.</summary>
    static string Rt(UiNode? w, string name) =>
        w != null && w.Window.RelatedTexts.TryGetValue(name, out var path) ? TownUi.Text(path) : "";

    /// <summary>
    /// The town face tooltip (005b6977..005b6bd3): the face window's TooltipFmt with bio = town vf 0xa4 (00cd2580: the
    /// town's own text +0x1bc — not loaded by us — else its STownSpecialization's BiographyFileRef +0x50, else
    /// L"Undefined") and biosuffix = the face's LineBreak when bio is not empty; spec = the specialization's
    /// BonusDescriptionFileRef (vf 0xa8 = 004a63b0, +0x60) and specsuffix = LineBreak when that is not empty; an
    /// NWorld::STooltip (0x48) under the town's name (vf 0x94 = 00cd9030) set as the clicking tooltip (006b7c80 → vf 0x74).
    /// </summary>
    static string TownFaceTooltip(UiNode? face, TownState t)
    {
        string SpecText(string field)
        {
            if (string.IsNullOrEmpty(t.Specialization) || !Game.Instance.Fs.Exists(t.Specialization)) return "";
            var root = Game.Instance.Xdb.Load(t.Specialization).Root;
            return Game.Instance.Xdb.ReadText((string?)root?.Element(field)?.Attribute("href"), t.Specialization)?.Trim() ?? "";
        }
        string bio = SpecText("BiographyFileRef");
        if (bio.Length == 0) bio = "Undefined";
        string spec = SpecText("BonusDescriptionFileRef");
        string brk = Rt(face, "LineBreak");
        string text = Rt(face, "TooltipFmt").Replace("<value=bio>", bio).Replace("<value=biosuffix>", brk)
            .Replace("<value=spec>", spec).Replace("<value=specsuffix>", spec.Length > 0 ? brk : "");
        text = System.Text.RegularExpressions.Regex.Replace(text, "<value=[^>]*>", "");
        return $"{TownName(t)}\n{text}";
    }

    /// <summary>
    /// The weekly growth tooltip of a WeeklyCreatures cell (005b73e4..005b7c80): the block's WeeklyTooltipDescFmt with
    /// total_grown = the sum of the eight parts (00bce140); then for each part above 0, in the order weekly, castle,
    /// horde, dwellings, specialization, grail, sacrifice, moon week, "tail" takes the block's WeeklyTooltipDescRowFmt
    /// with row_name = RowText_Weekly / _Castle / _Horde / _Dwellings / _SkillSpec / _Grail / _Sacrifice / _MoonWeek
    /// and row_value = the part; an NWorld::STooltip under the creature's name (+0x44) kept as the entry's record.
    /// </summary>
    static string WeeklyTooltip(UiNode? block, string creature, H5.Adventure.Engine.TownGrowth g)
    {
        string rowFmt = Rt(block, "WeeklyTooltipDescRowFmt");
        string text = Rt(block, "WeeklyTooltipDescFmt").Replace("<value=total_grown>", g.Total.ToString());
        foreach (var (key, value) in new[] { ("Weekly", g.Weekly), ("Castle", g.Castle), ("Horde", g.Horde), ("Dwellings", g.Dwelling),
                     ("SkillSpec", g.Specialization), ("Grail", g.Grail), ("Sacrifice", g.Sacrifice), ("MoonWeek", g.MoonWeek) })
        {
            if (value <= 0) continue;
            text = text.Replace("<value=tail>", rowFmt).Replace("<value=row_name>", Rt(block, "RowText_" + key))
                .Replace("<value=row_value>", value.ToString());
        }
        text = System.Text.RegularExpressions.Regex.Replace(text, "<value=[^>]*>", "");
        string name = Game.Instance.Db.Creatures.GetValueOrDefault(creature)?.Name ?? creature;
        return $"{name}\n{text}";
    }

    /// <summary>
    /// The hero face tooltip of both views (005b57c0, from 005b64c0 TownSlotHero and 005b8510 HeroFace):
    /// Common/BioSpec TooltipFmt with bio = hero vf 0x26c (+0x78, the biography) followed by biosuffix = LineBreak when it
    /// is not empty, spec = vf 0x27c (the shared's SpecializationDescFileRef, +0x118) — its suffix goes to
    /// specsuffix, which the stock format leaves out (specsuffix_disabled) — under the hero's name (vf 0x268, +0x6c).
    /// </summary>
    static string BioSpecTooltip(HeroState h)
    {
        string bio = "", spec = "";
        if (Game.Instance.Heroes.TryGetValue(h.DefId, out var hd))
        {
            spec = hd.SpecializationDescription ?? "";
            if (Game.Instance.Fs.Exists(hd.SourcePath))
                bio = Game.Instance.Xdb.ReadText((string?)Game.Instance.Xdb.Load(hd.SourcePath).Root?.Element("BiographyFileRef")?.Attribute("href"), hd.SourcePath) ?? "";
        }
        string brk = T("Common/BioSpec_LineBreak.txt", "<br><br>");
        string text = T("Common/BioSpec_TooltipFmt.txt", "<value=bio><value=biosuffix><value=spec><value=specsuffix_disabled>")
            .Replace("<value=bio>", bio).Replace("<value=biosuffix>", bio.Length > 0 ? brk : "")
            .Replace("<value=spec>", spec).Replace("<value=specsuffix>", spec.Length > 0 ? brk : "");
        text = System.Text.RegularExpressions.Regex.Replace(text, "<value=[^>]*>", "");
        return $"{h.Name}\n{text}";
    }

    UiNode HeroView(UiNode area, HeroState h, int row)
    {
        var v = _ui.Instantiate(_ui.Find("heroview1")!.Window, area.Window, new Int2(0, 0), $"hero{row}");
        var name = F(v, "HeroName");
        name?.SetValue("HeroName", h.Name);
        name?.SetValue("HeroClass", Game.Instance.Db.HeroClasses.TryGetValue(h.Class, out var cls) && cls.Name.Length > 0 ? cls.Name : h.Class);
        name?.SetValue("HeroLevel", h.Level.ToString());
        // 005b8730..005b87bf: the same for a hero of another player (HeroOwnerPrefix = OwnedBy, HeroOwner = 004fdb60).
        bool other = h.Owner >= 0 && h.Owner != Me.Index;
        name?.SetValue("HeroOwnerPrefix", other ? RtKeep(name, "OwnedBy") : "");
        name?.SetValue("HeroOwner", other ? _adv.TeamPlayerName(h.Owner) : "");
        TownUi.SetPicture(F(v, "HeroFace"), TownUi.HeroFace(h));
        Hold(F(v, "HeroFace"), BioSpecTooltip(h));
        // 005b8510: rows 1..4 the effective primaries (hero vf 0x10 / 0x14 / 0x18 / 0x1c), 5 / 6 morale vf 0x140 / luck
        // vf 0x13c (clamped to −5..5), each written by 005b2c50 as a plain number with the prefix Prefix_Positive /
        // Prefix_Negative against the bases of vf 0x23c (00b4c190), the icon by 005b2b40 (009c8b00(1 / 0 / 3 / 2),
        // ICON_MORALE / ICON_LUCK / ICON_MANA / ICON_EXP); row 7 current mana (vf 4) "Slash" max (vf 0x12c), no prefix.
        var game = _adv.Session.Game;
        var bases = H5.Adventure.Engine.Adventure.HeroStatBases(h);
        string pos = T("PanelHero/Attributes/ColorPositive.txt", "<color_positive>"), neg = T("PanelHero/Attributes/ColorNegative.txt", "<color_negative>");
        var attrs = new (string Icon, string Name, int Value, int? Base, string Second)[]
        {
            ("ICON_OFFENCE", AdvDialogs.AttributeName("ATTACK"), game.HeroAttack(h), bases.Attack, ""),
            ("ICON_DEFENCE", AdvDialogs.AttributeName("DEFENCE"), game.HeroDefence(h), bases.Defence, ""),
            ("ICON_POWER", AdvDialogs.AttributeName("SPELL_POWER"), game.HeroSpellPower(h), bases.SpellPower, ""),
            ("ICON_KNOWLEDGE", AdvDialogs.AttributeName("KNOWLEDGE"), game.HeroKnowledge(h), bases.Knowledge, ""),
            ("ICON_MORALE", T("PanelHero/Attributes/Attribute_Morale.txt", "Morale"), Math.Clamp(game.HeroMoraleStat(h), -5, 5), bases.Morale, ""),
            ("ICON_LUCK", T("PanelHero/Attributes/Attribute_Luck.txt", "Luck"), Math.Clamp(game.HeroLuckStat(h), -5, 5), bases.Luck, ""),
            ("ICON_MANA", T("PanelHero/Attributes/Attribute_Mana.txt", "Mana"), h.Mana, null, game.MaxMana(h).ToString()),
        };
        for (int i = 0; i < attrs.Length; i++)
        {
            var (icon, nm, value, bas, second) = attrs[i];
            SetAttributeIcon(F(v, $"Attribute{i + 1}/AttributeIcon"), icon);
            F(v, $"Attribute{i + 1}/AttributeName")?.SetValue("AttributeName", nm);
            var val = F(v, $"Attribute{i + 1}/AttributeValue");
            val?.SetValue("AttributeValuePrefix", bas is { } bv ? value > bv ? pos : value < bv ? neg : "" : "");
            val?.SetValue("AttributeValue", value.ToString());
            val?.SetValue("AttributeSecondValuePrefix", second.Length > 0 ? T("PanelHero/Attributes/Slash.txt", "/") : "");
            val?.SetValue("AttributeSecondValue", second);
        }
        SetAttributeIcon(F(v, "Attribute8/AttributeIcon"), "ICON_EXP");
        if (F(v, "Attribute8/Experience") is { } xp)
        {
            // 005b9845..005b98b9: n = level + 1 below the map's level cap (world vf 0x170), else level; the bar shows
            // (exp − E(n − 1)) / (E(n) − E(n − 1)) (00b4c6b0), the tooltip ExpTooltip with next = E(n).
            var db = Game.Instance.Db.Experience;
            int cap = _adv.Session.Map.HeroMaxLevel > 0 ? _adv.Session.Map.HeroMaxLevel : 40;
            int n = h.Level < cap ? h.Level + 1 : h.Level, prev = Math.Max(n - 1, 0);
            long eN = db.For(n), eP = db.For(prev);
            H5Reborn.Hero.HeroScreen.SetProgress(xp, eN != eP ? (float)(h.Experience - eP) / (eN - eP) : 0f);
            xp.SetTooltip(T("PanelHero/Attributes/TTHeroExperience.txt", "<smallbody><value=current>/<value=next>")
                .Replace("<value=current>", h.Experience.ToString()).Replace("<value=next>", eN.ToString()));
        }
        SetCreatures(F(v, "HeroArmy"), h.Army.Select(st => (st?.Creature, st?.Count ?? 0)).ToList(),
            tip: (cell, i) => StackTip(cell, h.Army, i, h, null));
        // 005b8921..005b8ab7: fixed slots — Machine1 the ballista, 2 the first aid tent, 3 the ammo cart, 4 the catapult
        // (every hero has one here); a slot without its machine is hidden.
        var machines = new[] { (h.Ballista, "WAR_MACHINE_BALLISTA"), (h.FirstAidTent, "WAR_MACHINE_FIRST_AID_TENT"), (h.AmmoCart, "WAR_MACHINE_AMMO_CART"), (true, "WAR_MACHINE_CATAPULT") };
        for (int i = 1; i <= 4; i++)
            if (F(v, $"WarMachines/Machine{i}") is { } slot)
            {
                var (has, id) = machines[i - 1];
                TownUi.SetPicture(slot, has ? TownUi.CreatureIcon(id) : null);
                slot.Visible = has;
                // 005b8a67..005b8a90: the machine's info record 004bd7b0(machine, hero, week) as the clicking tooltip.
                H5Reborn.Ui.ClickingTooltip.Set(slot, () => has ? H5Reborn.Combat.CreatureTooltip.BuildWarMachine(id, _adv.Session.Game.WarMachineInfoValues(h, id)) : null);
            }
        _viewHeroes[v] = h;
        if (F(v, "BlockA/Cast") is { } cast) _casters[cast] = h;
        FillHeroBlocks(v, h, HeroInventory(h));
        return v;
    }

    /// <summary>
    /// 005b4350(view, mode): BlockA's Cast button is shown in the inventory mode and enabled when the hero has spells
    /// (view +0x1c); ItemHolder1 (BlockA's first item, at Cast's place) is shown in the abilities mode only;
    /// 005b4200 fills BlockA's Item1..11 from list A and BlockB's Item1..15 from list B (an item past the list or
    /// without a picture is hidden); KO_HeroArtifacts is in state 1 in the inventory mode, KO_HeroAbilities in the
    /// abilities mode (both have commands in state 0 only).
    /// </summary>
    /// <summary>005b2b40: the row's AttributeIcon gets the named RPGRoot texture and is shown (a missing texture hides it).</summary>
    static void SetAttributeIcon(UiNode? icon, string id)
    {
        if (icon == null) return;
        var tex = AdvTexts.RpgIcon(id);   // 00bcb8b0: the RPGRoot Textures table
        TownUi.SetPicture(icon, tex);
        icon.Visible = tex != null;
    }

    void FillHeroBlocks(UiNode v, HeroState h, bool inventory)
    {
        if (F(v, "BlockA/Cast") is { } cast)
        {
            cast.Visible = cast.Window.Visible = inventory;
            cast.Enabled = inventory && h.Spells.Count > 0;
        }
        if (F(v, "BlockA/ItemHolder1") is { } holder) holder.Visible = holder.Window.Visible = !inventory;
        var a = new (Texture2D? Icon, Action<Control>? Tip)[11];
        var b = new (Texture2D? Icon, Action<Control>? Tip)[15];
        if (inventory) InventoryLists(h, a, b);
        else AbilityLists(h, a, b);
        for (int i = 1; i <= 11; i++) SetItem(F(v, i == 1 ? "BlockA/ItemHolder1/Item1" : $"BlockA/Item{i}"), a[i - 1]);
        for (int i = 1; i <= 15; i++) SetItem(F(v, $"BlockB/Item{i}"), b[i - 1]);
        if (F(v, "KO_HeroArtifacts") is { } art && art.Window.ButtonStates.Count > 1) art.SetState(inventory ? 1 : 0);
        if (F(v, "KO_HeroAbilities") is { } abl && abl.Window.ButtonStates.Count > 1) abl.SetState(inventory ? 0 : 1);
    }

    void SetItem(UiNode? item, (Texture2D? Icon, Action<Control>? Tip) e)
    {
        if (item == null) return;
        TownUi.SetPicture(item, e.Icon);
        item.Visible = e.Icon != null;
        item.SetTooltip(null);
        ClickingTooltip.Set(item, null, () => 1f);
        _skillTips.Remove(item);
        if (e.Icon != null) e.Tip?.Invoke(item);
    }

    /// <summary>The skill / perk under each abilities item, for its right-click tooltip (attached once per item).</summary>
    readonly Dictionary<Control, (string Id, int Level, HeroState Hero)> _skillTips = new();

    void SkillTip(Control c, string id, int level, HeroState h)
    {
        bool first = !c.HasMeta("h5_ko_skill_tip");
        _skillTips[c] = (id, level, h);
        if (!first) return;
        c.SetMeta("h5_ko_skill_tip", true);
        HeroSkillTooltip.Attach(c, () => _skillTips.TryGetValue(c, out var w) ? w : ("", 0, h));
    }

    /// <summary>
    /// 005b8510, inventory lists: the worn artifact of paper-doll position k (hero vf 0x1d) goes to list A element
    /// k + 1 (BlockA Item2..11; element 0 stays empty); the backpack (vf 0x1e, row by row, empty places skipped) fills
    /// list B in order, at most 15.
    /// </summary>
    void InventoryLists(HeroState h, (Texture2D?, Action<Control>?)[] a, (Texture2D?, Action<Control>?)[] b)
    {
        var game = _adv.Session.Game;
        for (int k = 0; k < 10; k++)
            if (game.DollAt(h, k) is { } art) a[k + 1] = ArtifactEntry(art);
        int n = 0;
        foreach (var art in h.Backpack)
            if (!string.IsNullOrEmpty(art) && n < b.Length) b[n++] = ArtifactEntry(art);
    }

    static (Texture2D?, Action<Control>?) ArtifactEntry(string art) =>
        (Hero.HeroScreen.ArtifactIcon(art), c => ClickingTooltip.Set(c, () =>
        {
            // 005b8510 → 00ca6f70 (an SObjCommonTooltip) handed to 005b4200's clicking tooltip creator (006b7c80).
            var (title, info) = ArtifactTooltip.Texts(art, null);
            return Interaction.AdvTooltip.CommonObjectWindow(title, info, (c as UiNode)?.Screen?.UiScale ?? 1f);
        }, () => (c as UiNode)?.Screen?.UiScale ?? 1f));

    /// <summary>
    /// 005b8510, abilities lists (hero skills vf 0x17c, perks of a skill vf 0x180, level vf 0x5d): list A element 3 is
    /// the specialization; element 4 the first skill; that skill's perks of level &gt; 0 by their SkillType (008753a0):
    /// CLASS_PERK at the running index 0..2 (a fourth is dropped), UINQUE_PERK at 7, any other at the running index
    /// without advancing it; skills 2..6 at elements 5, 6, 8, 9, 10 and the first three perks of skill k (k = 1..5) at
    /// list B (k − 1) + 5j.
    /// </summary>
    void AbilityLists(HeroState h, (Texture2D?, Action<Control>?)[] a, (Texture2D?, Action<Control>?)[] b)
    {
        var db = _adv.Session.Db;
        if (Hero.HeroScreen.SpecializationIcon(h) is { } spec)
            // 005b9d4a..005b9de2: an SObjCommonTooltip (hero vf 0x278 name, vf 0x27c description) as the item's clicking tooltip.
            a[3] = (spec, c => ClickingTooltip.SetCommon(c, () => Game.Instance.Heroes.TryGetValue(h.DefId, out var def)
                ? (def.SpecializationName, def.SpecializationDescription, "") : null, () => (c as UiNode)?.Screen?.UiScale ?? 1f));
        var skills = h.Skills.Where(s => (int)s.Mastery > 0).ToList();
        List<string> PerksOf(string skill) => h.Perks.Where(p => db.Perks.TryGetValue(p, out var d) && d.BasicSkill == skill).ToList();
        (Texture2D?, Action<Control>?) Skill(string id, int level) =>
            (AdvDialogs.SkillIcon(id, level), c => SkillTip(c, id, level, h));
        if (skills.Count == 0) return;
        a[4] = Skill(skills[0].SkillId, (int)skills[0].Mastery);
        int counter = 0;
        foreach (var p in PerksOf(skills[0].SkillId))
        {
            var type = db.Perks[p].Type;
            int at = counter;
            if (type == "SKILLTYPE_CLASS_PERK") { if (counter > 2) continue; counter++; }
            if (type == "SKILLTYPE_UINQUE_PERK") at = 7;
            a[at] = Skill(p, 1);
        }
        int[] slots = { 5, 6, 8, 9, 10 };
        for (int k = 1; k < skills.Count && k <= 5; k++)
        {
            a[slots[k - 1]] = Skill(skills[k].SkillId, (int)skills[k].Mastery);
            var perks = PerksOf(skills[k].SkillId);
            for (int j = 0; j < perks.Count && j < 3; j++) b[(k - 1) + 5 * j] = Skill(perks[j], 1);
        }
    }


    void OpenTown(TownState t, string sub)
    {
        Close();
        var town = TownScreen.Open(_adv, t);
        Callable.From(() => town.OpenSub(sub)).CallDeferred();
    }

    /// <summary>
    /// The town's name as the town tooltip record takes it (town vf 0x94 = 00cd9030 → 00cd2480): the town's own name
    /// text, else its STownSpecialization's text (004a63b0, +0x44), else L"Undefined".
    /// </summary>
    internal static string TownName(TownState t)
    {
        var title = TownTitle(t, typeFallback: false);
        return title.Length > 0 ? title : "Undefined";
    }

    internal static string TownTitle(TownState t) => TownTitle(t, typeFallback: true);

    static string TownTitle(TownState t, bool typeFallback)
    {
        if (t.Name.Length > 0) return t.Name;
        if (!string.IsNullOrEmpty(t.Specialization) && Game.Instance.Fs.Exists(t.Specialization))
        {
            var root = Game.Instance.Xdb.Load(t.Specialization).Root;
            var n = Game.Instance.Xdb.ReadText((string?)root?.Element("NameFileRef")?.Attribute("href"), t.Specialization)?.Trim();
            if (!string.IsNullOrEmpty(n)) return n;
        }
        if (!typeFallback) return "";
        return TownUi.Text($"Text/Game/Towns/Types/{t.Type.Replace("TOWN_", "").ToLowerInvariant()}.txt", t.Type);
    }

    static Texture2D? KingdomTownIcon(TownState t)
    {
        const string table = "GameMechanics/RefTables/TownTypesInfo.xdb";
        var item = Game.Instance.Xdb.Load(table).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == t.Type);
        var icons = item?.Element("obj")?.Element("kingdomTownIcons")?.Element("textures")?.Elements("Item").ToList();
        if (icons is not { Count: > 0 }) return null;
        // 005b67d4..005b6883: index 0 unless the fort is built, the sum of max levels (vf 0x7c) is positive and there are
        // two or more icons: then min((n − 1) · DevLevel / Σ max + 1, n − 1), at least 0.
        int n = icons.Count, maxSum = t.MaxLevel.Values.Sum();
        int idx = t.Level("TB_FORT") > 0 && maxSum > 0 && n > 1 ? Math.Max(0, Math.Min((n - 1) * t.DevLevel / maxSum + 1, n - 1)) : 0;
        var href = (string?)icons[idx].Attribute("href");
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(href, table).Path);
    }
}
