using H5.Core.Data;
using Godot;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5Reborn.Adventure;
using H5Reborn.Town;
using H5Reborn.Ui;

namespace H5Reborn.Interaction;

/// <summary>
/// Adventure-map object tooltips (manual p.8: "tips appear as soon as you point the cursor at certain
/// objects … made up of one or two windows. You can cycle through the windows by clicking on the right
/// mouse button"). Timing from UI/Tooltips/Main.(TooltipContext): AppearDelay 300 ms, ToFullTooltipDelay
/// 2000 ms (short window → full window). A right click on an object shows the full window at once.
/// Windows: UIGameRoot ADV_OBJ_TOOLTIP_WND_ID (UI/Tooltips/CommonAdvObjTooltip/MainWnd) and
/// MONSTER_TOOLTIP_WND_ID (UI/Tooltips/MonsterTooltip/MainWnd) — their tiled background and text
/// templates (name/object_info/owned/hero_level/army/courage/danger) are used as shipped; the gathering
/// layout stacks the sections with the windows' own 13 px margins and 16 px line height.
/// Monster amounts use GameMechanics/roughAmounts.xdb (Few … Legion; 004bc930: the first item whose MaxAmount ≥ count, else
/// the last).
/// </summary>
public partial class AdvTooltip : Control
{
    const string Common = "UI/Tooltips/CommonAdvObjTooltip/";
    const string Monster = "UI/Tooltips/MonsterTooltip/";
    const float AppearDelay = 0.3f, FullDelay = 2.0f;

    readonly AdventureScreen _adv;
    Control? _frame;
    Control? _content;
    string? _key;
    double _hoverTime;
    bool _forcedFull, _shownFull, _empty;
    Vector2 _rightPress;

    public AdvTooltip(AdventureScreen adv)
    {
        _adv = adv;
        Name = "AdvTooltip";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        // Right click without dragging (dragging rotates the camera) shows the full window.
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right } rb)
        {
            if (rb.Pressed) _rightPress = rb.Position;
            else if ((rb.Position - _rightPress).Length() < 5 && _key != null) { _forcedFull = true; _hoverTime = FullDelay; }
        }
        else if (e is InputEventMouseButton { Pressed: true }) Hide();
    }

    public override void _Process(double delta)
    {
        // The dev/test fake mouse (`--adventure-hover`) drives the tooltip like the cursor (AdventureScreen._Process).
        var mouse = AdventureScreen.FakeMouse ?? GetViewport().GetMousePosition();
        string? key = null;
        Func<bool, Control?>? build = null;
        if (_adv.DialogLayer.GetChildCount() == 0 && (AdventureScreen.FakeMouse != null || GetViewport().GuiGetHoveredControl() is not { MouseFilter: MouseFilterEnum.Stop })
            && _adv.World.TileAtRay(_adv.World.Camera.ProjectRayOrigin(mouse), _adv.World.Camera.ProjectRayNormal(mouse)) is { } tile
            && _adv.World.IsExplored(tile))
        {
            var (po, ph) = _adv.PickFull(mouse, tile);
            (key, build) = Describe(tile, po, ph);
        }
        if (key != _key)
        {
            _key = key;
            _hoverTime = 0;
            _forcedFull = false;
            _shownFull = false;
            _empty = false;
            ClearWindow();
            if (key == null) return;
        }
        if (key == null || build == null) return;
        _hoverTime += delta;
        bool full = _forcedFull || _hoverTime >= FullDelay;
        if (!_empty && (_frame == null && _hoverTime >= AppearDelay || full && !_shownFull))
        {
            ClearWindow();
            _shownFull = full;
            Show(build(full), mouse);
        }
        else if (_frame != null) Place(mouse);
    }

    void ClearWindow()
    {
        _frame?.QueueFree();
        _frame = null;
        _content = null;
    }

    new void Hide() { ClearWindow(); _key = null; }

    void Show(Control? content, Vector2 mouse)
    {
        // A producer that returns no record (004ed5c0 without an artifact) shows nothing for this object.
        if (content == null) { _empty = true; return; }
        _frame = content is UiScreen ? content : Frame(Common + "MainWnd.(WindowGathering).xdb", content);
        _content = content;
        AddChild(_frame);
        Place(mouse);
    }

    /// <summary>A stock tooltip window (its tiled background) sized around <paramref name="content"/> with MainWnd's sMargins (13 on every side).</summary>
    public static UiNode Frame(string windowXdb, Control content)
    {
        var frame = new UiNode(UiResources.Instance.LoadWindow(windowXdb)) { MouseFilter = MouseFilterEnum.Ignore };
        frame.AddChild(content);
        frame.Size = content.CustomMinimumSize + new Vector2(26, 26);
        content.Position = new Vector2(13, 13);
        return frame;
    }

    /// <summary>
    /// An SObjCommonTooltip record drawn in the ADV_OBJ_TOOLTIP_WND_ID window outside the map (e.g. the blacksmith's
    /// choices, 006ee270 → 00585cb0): Name row, then the object-info block wrapped to the window's 197 px text width.
    /// </summary>
    public static Control CommonObjectWindow(string titleMarkup, string infoMarkup, float uiScale)
    {
        var l = new Lines();
        l.AddTitle(titleMarkup);
        if (infoMarkup.Length > 0) l.AddChild(Text(infoMarkup, 197));
        l.Finish();
        var frame = Frame(Common + "MainWnd.(WindowGathering).xdb", l);
        frame.Scale = new Vector2(uiScale, uiScale);
        var holder = new Control { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = frame.Size * uiScale };
        holder.AddChild(frame);
        return holder;
    }

    void Place(Vector2 mouse)
    {
        if (_frame == null) return;
        var vp = GetViewportRect().Size;
        var size = _frame is UiScreen ui ? new Vector2(ui.Root.Rect.W, ui.Root.Rect.H) * ui.UiScale : _frame.Size;
        var p = mouse + new Vector2(16, 20);
        if (p.X + size.X > vp.X) p.X = mouse.X - size.X - 4;
        if (p.Y + size.Y > vp.Y) p.Y = mouse.Y - size.Y - 4;
        _frame.Position = p;
    }

    // ---------------------------------------------------------------- content

    (string?, Func<bool, Control?>?) Describe(Tile tile, MapObject? picked, H5.Adventure.State.HeroState? pickedHero = null)
    {
        var s = _adv.Session.S;
        var game = _adv.Session.Game;
        if (pickedHero != null) return ($"h{pickedHero.Id}", full => HeroContent(pickedHero, full)); // a hero model under the mouse
        if (s.Heroes.FirstOrDefault(h => h.Alive && !h.Garrisoned && h.Pos == tile) is { } hero)
            return ($"h{hero.Id}", full => HeroContent(hero, full));
        // The tooltip follows the same pick as the cursor (model first, then the tile's object).
        if (picked != null && !(s.Objects.TryGetValue(picked.Index, out var ps) && ps.Removed))
        {
            if (picked.Kind == ObjectKind.Town && s.Town(picked.Index) is { } pt) return ($"t{pt.Object}", full => TownContent(pt, full));
            if (picked.Kind == ObjectKind.Monster) return ($"m{picked.Index}", full => MonsterContent(picked, full));
            if (Tooltiped(picked)) return ($"o{picked.Index}", full => ObjectContent(picked, full));
        }
        // A caravan standing on the tile (its ITooltiped producer 00ce5d80).
        if (s.Caravans.FirstOrDefault(c => c.Pos == tile) is { } caravan)
            return ($"c{caravan.Id}", full => CaravanContent(caravan, full));
        var townAt = game.TownAt(tile) ?? s.Towns.FirstOrDefault(tw => _adv.Session.Map.Objects.FirstOrDefault(o => o.Index == tw.Object) is { } to
            && (to.BlockedTiles.Contains(tile) || to.ActiveTiles.Contains(tile)));
        if (townAt is { } town)
            return ($"t{town.Object}", full => TownContent(town, full));
        if (game.GuardingMonster(tile) is { } mon && mon.Pos == tile)
            return ($"m{mon.Index}", full => MonsterContent(mon, full));
        var obj = _adv.Session.Map.Objects.FirstOrDefault(o => o.Kind != ObjectKind.Monster && (o.Pos == tile || o.ActiveTiles.Contains(tile) || o.BlockedTiles.Contains(tile))
            && !(s.Objects.TryGetValue(o.Index, out var st) && st.Removed) && Tooltiped(o));
        if (obj != null) return ($"o{obj.Index}", full => ObjectContent(obj, full));
        return (null, null);
    }

    /// <summary>A text block of the given width whose height is measured with the stock bitmap fonts.</summary>
    public static BitmapText Text(string markup, float width)
    {
        var size = BitmapTextLayout.Build(markup, null, new Rect2(0, 0, width, 4000)).Size;
        return new BitmapText { Markup = markup, CustomMinimumSize = new Vector2(width, Mathf.Ceil(size.Y) + 2), MouseFilter = MouseFilterEnum.Ignore };
    }

    static string T(string path) => UiResources.Instance.Text(path) ?? "";

    static string Fill(string template, params (string K, string V)[] values)
    {
        foreach (var (k, v) in values) template = template.Replace($"<value={k}>", v);
        return template;
    }

    static string Esc(string s) => s.Replace('<', '‹').Replace('>', '›');

    sealed partial class Lines : VBoxContainer
    {
        public Lines() { AddThemeConstantOverride("separation", 0); MouseFilter = MouseFilterEnum.Ignore; }
        public void Add(string markup, float height = 16)
        {
            var bt = new BitmapText { Markup = markup, CustomMinimumSize = new Vector2(197, height), MouseFilter = MouseFilterEnum.Ignore };
            AddChild(bt);
        }
        /// <summary>
        /// The Name window is 16 px in the data but its tooltip_title font is taller; keep a 20 px row. It has
        /// ResizeOnTextSet (CommonAdvObjTooltip/Name.(WindowTextView).xdb), so a title that wraps (a long artifact name)
        /// grows the row instead of running over the text below.
        /// </summary>
        public void AddTitle(string markup) =>
            Add(markup, Mathf.Max(20, Mathf.Ceil(BitmapTextLayout.Build(markup, null, new Rect2(0, 0, 197, 4000)).Size.Y)));
        public void Finish() => CustomMinimumSize = new Vector2(197, GetChildren().OfType<Control>().Sum(c => c.CustomMinimumSize.Y));
    }

    /// <summary>owned.txt with the player's colour (Text/Game/Player/Colors: &lt;c&gt;_color tag + name) and owned_by_player.txt (" Player").</summary>
    string OwnerName(int owner)
    {
        if (owner < 0) return "";
        // The game player's colour (00ca0240: the player number unless the map gives one), not the map record's NEUTRAL.
        var colour = _adv.Session.S.Players.Find(p => p.Index == owner)?.Colour ?? "";
        var n = AdvColors.TextName(colour);
        var who = T($"Text/Game/Player/Colors/{n}_color.txt").Trim() + T($"Text/Game/Player/Colors/{n}.txt").Trim();
        return Fill(T(Common + "owned.txt"), ("who", who)) + T(Common + "owned_by_player.txt");
    }

    // ---------------------------------------------------------------- stock windows (hero / town / monster)

    /// <summary>
    /// A tooltip window built from its own UI data (ADV_OBJ_TOOLTIP_WND_ID = CommonAdvObjTooltip/MainWnd,
    /// MONSTER_TOOLTIP_WND_ID = MonsterTooltip/MainWnd): the top-level windows are shown or hidden the way the exe's
    /// fillers do and the gathering stacks the shown ones (UiLayout.Gather).
    /// </summary>
    sealed class StockWindow
    {
        public readonly UiScreen Ui;
        public StockWindow(string xdb)
        {
            Ui = new UiScreen(xdb) { MouseFilter = MouseFilterEnum.Ignore };
            foreach (var c in Ui.Root.Children.ToList()) Show(c.Name, false);
        }
        public UiNode? Find(string path) => Ui.Find(path);
        public void Show(string path, bool v)
        {
            if (path.Length == 0 || Ui.Find(path) is not { } n) return;
            n.Window.Visible = v;
            n.Visible = v;
        }
        public void Value(string path, string key, string value) => Ui.Find(path)?.SetValue(key, value);
        public void Picture(string path, Texture2D? tex)
        {
            if (Ui.Find(path) is not { } n) return;
            n.Window.Visible = n.Visible = tex != null;
            TownUi.SetPicture(n, tex);
        }
        public Vector2 Size => new Vector2(Ui.Root.Rect.W, Ui.Root.Rect.H) * Ui.UiScale;
    }

    /// <summary>
    /// The MoreIcon (005f61d0, UIGameRoot TOOLTIP_MORE_WND_ID = CommonAdvObjTooltip/MoreIcon, 19×24 at the bottom right,
    /// position −5 / −5): 005f87c0 adds it after the arrange on either page when the record has attributes, an army, a
    /// favored enemy or ghosts (vf 0x24 / 0x38 / 0x48 / 0x4c), else removes it; the monster window (005fc420) always adds
    /// it. The window grows by the icon's Y position + height (19 px) and the icon is placed by its own alignment.
    /// </summary>
    static void MoreIcon(StockWindow w, bool show)
    {
        if (show && w.Ui.CreateRootWindow("TOOLTIP_MORE_WND_ID", w.Ui.Root) is { } icon) icon.Window.AppendedToGathering = true;
    }

    /// <summary>
    /// The army faces (ArmyWnd, 005f8050): every entry with an icon fills the next CreatureFace.N — CreatureIconPlace
    /// shows the creature icon, CreaturesNumber num_of_creatures = the count, or for an unknown count (−1) the entry's
    /// text (roughAmounts word) when it has one, else UNKNOWN_CREATURES_NUMBER; the remaining faces keep their frame
    /// with the icon hidden and an empty number.
    /// </summary>
    void FillArmy(StockWindow w, IEnumerable<Stack?> army, ArmyDetail detail) =>
        FillArmy(w, army.Where(x => x is { Count: > 0 }).Select(x => (x!.Creature, x.Count)), detail);

    void FillArmy(StockWindow w, IEnumerable<(string Creature, int Count)> army, ArmyDetail detail)
    {
        var stacks = army.Where(x => x.Count > 0).ToList();
        string? disguise = detail == ArmyDetail.Disguised ? _adv.Session.Game.DisguiseCreature(stacks.Select(x => (Stack?)new Stack(x.Creature, x.Count))) : null;
        int n = 0;
        foreach (var st in stacks)
        {
            var creature = disguise ?? st.Creature;
            if (TownUi.CreatureIcon(creature) is not { } icon) continue;
            n++;
            w.Picture($"ArmyWnd/CreatureFace.{n}/CreatureIconPlace", icon);
            string num = detail switch
            {
                ArmyDetail.Exact => st.Count.ToString(),
                ArmyDetail.Rough => Rough(st.Count),
                _ => UiGameRoot.Text("UNKNOWN_CREATURES_NUMBER") ?? "",
            };
            w.Value($"ArmyWnd/CreatureFace.{n}/CreaturesNumber", "num_of_creatures", num);
        }
        for (int i = n + 1; w.Find($"ArmyWnd/CreatureFace.{i}") != null; i++)
        {
            w.Picture($"ArmyWnd/CreatureFace.{i}/CreatureIconPlace", null);
            w.Value($"ArmyWnd/CreatureFace.{i}/CreaturesNumber", "num_of_creatures", "");
        }
    }

    /// <summary>
    /// The attribute rows (Attributes, 005f7d90 / 005f63c0): Attr.Name = attributes_name; Attr.N gets AttributeIcon, AttrName
    /// attr_name and AttrCount — count (count_green above the base, count_red below it), or the row's text when it has no
    /// value, plus separator (TOOLTIP_SEPARATOR_TEXT) and max_amount when it has a maximum; unused rows are hidden.
    /// </summary>
    static void FillAttributes(StockWindow w, string title, IReadOnlyList<(string Icon, string Name, int? Value, int? Base, int? Max, string Text)> rows)
    {
        w.Show("Attributes/Attr.Name", true);
        w.Value("Attributes/Attr.Name", "attributes_name", title);
        for (int i = 1; w.Find($"Attributes/Attr.{i}") != null; i++)
        {
            w.Show($"Attributes/Attr.{i}", i <= rows.Count);
            if (i > rows.Count) continue;
            var r = rows[i - 1];
            var path = $"Attributes/Attr.{i}";
            w.Picture(path + "/AttributeIcon", UiGameRoot.Texture(r.Icon) is { } tp ? UiResources.Instance.Texture(tp) : null);
            w.Value(path + "/AttrName", "attr_name", UiGameRoot.Text(r.Name) ?? "");
            string count = r.Value?.ToString() ?? r.Text;
            bool green = r.Value != null && r.Base != null && r.Base < r.Value, red = r.Value != null && r.Base != null && r.Base > r.Value;
            w.Value(path + "/AttrCount", "count", green || red ? "" : count);
            w.Value(path + "/AttrCount", "count_green", green ? count : "");
            w.Value(path + "/AttrCount", "count_red", red ? count : "");
            w.Value(path + "/AttrCount", "separator", r.Max != null ? UiGameRoot.Text("TOOLTIP_SEPARATOR_TEXT") ?? "" : "");
            w.Value(path + "/AttrCount", "max_amount", r.Max?.ToString() ?? "");
        }
    }

    static void FillDanger(StockWindow w, int? danger)
    {
        w.Show("danger", danger != null);
        if (danger is { } d) w.Value("danger", "danger", T(Monster + $"danger_level_{d}.txt").Trim());
    }

    bool _noSelection;

    HeroState? SelectedOwnHero() =>
        !_noSelection && _adv.Session.S.Hero(_adv.SelectedHeroId) is { } sh && sh.Owner == _adv.Session.Human.Index ? sh : null;

    /// <summary>
    /// The full hero or town window outside the map, framed: the mission results' HeroTownPanel gives its icons clicking
    /// tooltip creators (006b7d30) over sources (006b85e0 hero / 006b8630 town) whose record call (006b8540: hero vf 0x24,
    /// 006b8590: town tooltip vf 0) passes 0 and the viewing player — the map's CHeroTooltipInfo / CTownTooltipInfo with
    /// no selected hero.
    /// </summary>
    public static Control OwnObjectWindow(AdventureScreen adv, HeroState? hero, TownState? town, bool full = true)
    {
        var tip = new AdvTooltip(adv) { _noSelection = true };
        var content = hero != null ? tip.HeroContent(hero, full) : tip.TownContent(town!, full);
        tip.QueueFree();
        return content is UiScreen ? content : Frame(Common + "MainWnd.(WindowGathering).xdb", content);
    }

    /// <summary>
    /// The full monster window outside the map: the join and flee boxes give their face a clicking tooltip creator over the
    /// monster's own record (006ad750 → 00675d30 with monster vf 0x28 = 004efc30 for the visiting hero) when it has several stacks.
    /// </summary>
    public static Control MonsterWindow(AdventureScreen adv, MapObject m, bool full = true)
    {
        var tip = new AdvTooltip(adv);
        var content = tip.MonsterContent(m, full);
        tip.QueueFree();
        return content is UiScreen ? content : Frame(Common + "MainWnd.(WindowGathering).xdb", content);
    }

    /// <summary>
    /// The hero window (CHeroTooltipInfo over SAdvMapHeroTooltip, 00b58170 / 00b584f0; layout 005f87c0 / 005f6680): Info —
    /// Name (the hero's name), HeroFace (FaceTextureSmall, else FaceTexture: hero vf 0x294(2) = 00b53f50), ObjectInfo
    /// (object_info = the class name, 00b4d640 → HeroClass table 00ad5af0; for an ally TOOLTIP_HERO_LEVEL_TEXT is appended
    /// with hero_level, 005fb280) and OwnedBy; the full window adds for an ally the Attributes rows (attack, defence, spell
    /// power, knowledge, morale, luck against their bases, mana / max mana: 005fb6b0 / 005fb810, bases hero vf 0x23c =
    /// 00b4c190), the army faces and the threat level (<see cref="H5.Adventure.Engine.Adventure.HeroTooltipFacts"/>).
    /// The values are the hero getters of <see cref="H5.Adventure.Engine.Adventure.HeroAttack"/> etc. (the hero screen shows
    /// the same ones).
    /// </summary>
    Control HeroContent(HeroState h, bool full)
    {
        var g = _adv.Session.Game;
        var (ally, detail, danger) = g.HeroTooltipFacts(_adv.Session.Human.Index, h, SelectedOwnHero(), _adv.InGhostMode);
        var w = new StockWindow(Common + "MainWnd.(WindowGathering).xdb");
        w.Show("Info", true);
        w.Value("Info/Name", "name", Esc(h.Name));
        w.Show("Info/HeroFace", true);
        w.Picture("Info/HeroFace/MonsterFace/MonsterFaceHolder", TownUi.HeroFace(h, large: false));
        var info = w.Find("Info/ObjectInfo");
        if (ally) info?.SetText(T(Common + "object_info.txt") + T(Common + "hero_level.txt"));
        info?.SetValue("object_info", Hero.HeroScreen.ClassName(h.Class));
        info?.SetValue("hero_level", h.Level.ToString());
        bool owned = h.Owner >= 0;
        w.Show("Info/OwnedBy", owned);
        if (owned) w.Find("Info/OwnedBy")?.SetText(OwnerName(h.Owner));
        if (full)
        {
            if (ally)
            {
                w.Show("Attributes", true);
                var b = H5.Adventure.Engine.Adventure.HeroStatBases(h);
                FillAttributes(w, UiGameRoot.Text("TOOLTIP_HERO_ATTRIBUTES_NAME_TEXT") ?? "", new (string, string, int?, int?, int?, string)[]
                {
                    ("ICON_ATTRIBUTE_ATTACK", "TOOLTIP_ATTIRBUTE_ATTACK", g.HeroAttack(h), b.Attack, null, ""),
                    ("ICON_ATTRIBUTE_DEFENCE", "TOOLTIP_ATTIRBUTE_DEFENCE", g.HeroDefence(h), b.Defence, null, ""),
                    ("ICON_ATTRIBUTE_SPELLPOWER", "TOOLTIP_ATTIRBUTE_SPELLPOWER", g.HeroSpellPower(h), b.SpellPower, null, ""),
                    ("ICON_ATTRIBUTE_KNOWLEDGE", "TOOLTIP_ATTIRBUTE_KNOWLEDGE", g.HeroKnowledge(h), b.Knowledge, null, ""),
                    ("ICON_ATTRIBUTE_MORALE", "TOOLTIP_ATTIRBUTE_MORALE", g.HeroMoraleStat(h), b.Morale, null, ""),
                    ("ICON_ATTRIBUTE_LUCK", "TOOLTIP_ATTIRBUTE_LUCK", g.HeroLuckStat(h), b.Luck, null, ""),
                    ("ICON_ATTRIBUTE_MANA", "TOOLTIP_ATTIRBUTE_MANA", h.Mana, null, g.MaxMana(h), ""),
                });
            }
            w.Show("ArmyWnd", true);
            FillArmy(w, h.Army, detail);
            FillDanger(w, danger);
        }
        MoreIcon(w, true); // the hero record always has an army (vf 0x38)
        return w.Ui;
    }

    /// <summary>
    /// The town window (CTownTooltipInfo over SAdvMapTownTooltip, 00cd57f0; layout 005f87c0): Info — Name, ObjectInfo
    /// (object_info = the town type's textType, TownTypesInfo) and OwnedBy; the full window adds the Stats rows
    /// (STATS_ATTRIBUTES_NAME_TEXT; 005ff540 over the TEXT_TOWN_* / ICON_TOWN_* tables set up at 00dad8d0): town level and
    /// gold income, UKNOWN_ATTRIBUTE_VALUE when not known, and the fortification name (textFort / textCitadel / textCaste
    /// for fort levels 1 / 2 / 3, else NO_FORTIFICATIONS_TEXT); the army faces and the threat level
    /// (<see cref="H5.Adventure.Engine.Adventure.TownTooltipFacts"/>).
    /// </summary>
    Control TownContent(TownState t, bool full)
    {
        var g = _adv.Session.Game;
        var f = g.TownTooltipFacts(_adv.Session.Human.Index, t, SelectedOwnHero(), _adv.InGhostMode);
        var w = new StockWindow(Common + "MainWnd.(WindowGathering).xdb");
        w.Show("Info", true);
        w.Value("Info/Name", "name", Esc(MissionBoxScreen.TownName(t)));
        w.Show("Info/HeroFace", false);
        var typeInfo = TownTypeTexts(t.Type);
        w.Value("Info/ObjectInfo", "object_info", typeInfo.Type);
        bool owned = t.Owner >= 0;
        w.Show("Info/OwnedBy", owned);
        if (owned) w.Find("Info/OwnedBy")?.SetText(OwnerName(t.Owner));
        if (full)
        {
            w.Show("Attributes", true);
            string unknown = UiGameRoot.Text("UKNOWN_ATTRIBUTE_VALUE") ?? "";
            int fort = Math.Clamp(t.Level("TB_FORT"), 0, 3);
            string fortText = fort switch { 1 => typeInfo.Fort, 2 => typeInfo.Citadel, 3 => typeInfo.Castle, _ => "" };
            if (fortText.Length == 0) fortText = UiGameRoot.Text("NO_FORTIFICATIONS_TEXT") ?? "";
            FillAttributes(w, UiGameRoot.Text("STATS_ATTRIBUTES_NAME_TEXT") ?? "", new (string, string, int?, int?, int?, string)[]
            {
                ("ICON_TOWN_LEVEL", "TEXT_TOWN_LEVEL", f.Known ? t.DevLevel : null, null, null, unknown),
                ("ICON_TOWN_INCOME", "TEXT_TOWN_INCOME", f.Known ? g.TownIncome(t)[H5.Adventure.State.Purse.Gold] : null, null, null, unknown),
                ("ICON_TOWN_FORTIFICATIONS", "TEXT_TOWN_FORTIFICATIONS", null, null, null, fortText),
            });
            w.Show("ArmyWnd", true);
            FillArmy(w, f.Army, f.Detail);
            FillDanger(w, f.Danger);
        }
        MoreIcon(w, true); // the town record always has its Stats rows and army (vf 0x24 / 0x38)
        return w.Ui;
    }

    /// <summary>GameMechanics/RefTables/TownTypesInfo.xdb textType / textFort / textCaste / textCitadel of a town type.</summary>
    static (string Type, string Fort, string Castle, string Citadel) TownTypeTexts(string type)
    {
        const string table = "GameMechanics/RefTables/TownTypesInfo.xdb";
        var obj = Game.Instance.Fs.Exists(table)
            ? Game.Instance.Xdb.Load(table).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == type)?.Element("obj")
            : null;
        string Txt(string field) => (string?)obj?.Element(field)?.Attribute("href") is { Length: > 0 } href
            ? UiResources.Instance.Text(H5.Core.Xdb.XdbRef.Parse(href, table).Path)?.Trim() ?? "" : "";
        return (Txt("textType"), Txt("textFort"), Txt("textCaste"), Txt("textCitadel"));
    }

    /// <summary>
    /// The monster window (MONSTER_TOOLTIP_WND_ID = MonsterTooltip/MainWnd; builder 005fc420 over SAdvMapMonsterTooltip
    /// from 004efc30): Info = Name (004eea30: the creature's name for one live stack, RPGRoot MONSTERS_ARMY_NAME for
    /// several) and ObjectInfo (the PlayerColourSchemes text of colour 0, PCOLOR_NEUTRAL "Neutral"); only in the full
    /// window: one stack → MonsterFace (MonsterFaceHolder = the creature icon) + MonstersAmount (roughAmounts.xdb word of
    /// the largest stack, 004eed60; the exact count when a Scouting hero of the player is in reach, 004fcf90), several
    /// stacks → the ArmyWnd faces (rough or exact per stack, 00b496d0 / 005f8050); courage (Will join / Will fight /
    /// Unpredictable) only when a Disguise and Reckon hero is in reach; danger = the threat level for the selected hero
    /// (004ea7a0). There is no join / flee / fight prediction beyond the courage line.
    /// </summary>
    Control MonsterContent(MapObject m, bool full)
    {
        var g = _adv.Session.Game;
        var s = _adv.Session.S;
        var guards = (s.Objects.TryGetValue(m.Index, out var st) ? st.Guards : new List<Stack>()).Where(x => x is { Count: > 0 }).ToList();
        bool several = guards.Count > 1;
        var main = guards.OrderByDescending(x => (long)(Game.Instance.Db.Creatures.GetValueOrDefault(x.Creature)?.Power ?? 0) * x.Count).FirstOrDefault();
        var creature = main?.Creature ?? m.Creature ?? "";
        string CreatureName(string id) => Game.Instance.Db.Creatures.GetValueOrDefault(id)?.Name ?? id;
        var w = new StockWindow(Monster + "MainWnd.(WindowGathering).xdb");
        w.Show("Info", true);
        w.Value("Info/Name", "name", Esc(several ? AdvTexts.Rpg("MONSTERS_ARMY_NAME") : CreatureName(creature)));
        w.Value("Info/ObjectInfo", "object_info", T("Text/Game/Player/Colors/neutral.txt").Trim());
        if (full)
        {
            var (exact, courageKnown) = g.MonsterInsight(_adv.Session.Human.Index, m.Pos);
            if (!several)
            {
                w.Show("MonsterFace", true);
                w.Picture("MonsterFace/MonsterFace/MonsterFaceHolder", TownUi.CreatureIcon(creature));
                int count = main?.Count ?? 0;
                w.Show("MonstersAmount", true);
                w.Value("MonstersAmount", "monsters_amount", exact ? count.ToString() : Rough(count));
            }
            else
            {
                w.Show("ArmyWnd", true);
                FillArmy(w, guards, exact ? ArmyDetail.Exact : ArmyDetail.Rough);
            }
            if (courageKnown)
            {
                var courage = m.Courage switch
                {
                    "MONSTER_COURAGE_ALWAYS_JOIN" => T(Monster + "always_join.txt"),
                    "MONSTER_COURAGE_ALWAYS_FIGHT" => T(Monster + "always_fight.txt"),
                    _ => T(Monster + "unknown.txt"),
                };
                w.Show("courage", true);
                w.Value("courage", "courage", courage.Trim());
            }
            FillDanger(w, SelectedOwnHero() is { } sel ? g.MonsterDanger(sel, guards) : null);
        }
        MoreIcon(w, true); // 005fc420 ends with 005f61d0(add) whatever the record holds
        return w.Ui;
    }

    /// <summary>Objects with an ITooltiped producer handled by <see cref="ObjectContent"/> (towns, heroes and monsters have their own).</summary>
    bool Tooltiped(MapObject o) =>
        o.Kind is not (ObjectKind.Static or ObjectKind.Monster or ObjectKind.Town or ObjectKind.Hero or ObjectKind.Unknown)
        && (o.Shared.Messages.Count > 0 || o.Kind == ObjectKind.Artifact
            // a script's OverrideObjectTooltipNameAndDescription name (00ce1730 reads +0x94 first)
            || _adv.Session.S.Objects.TryGetValue(o.Index, out var os) && os.TooltipName is { Length: > 0 });

    /// <summary>
    /// The ADV_OBJ_TOOLTIP_WND_ID window for <see cref="H5.Adventure.Engine.Adventure.ObjectTooltip"/>'s record, filled the
    /// way the CCommonTooltipInfo layout 005f6680 does: Name (name.txt), ObjectInfo — for SObjCommonTooltip the template
    /// TOOLTIP_COMMON_OBJ_INFO_TEXT with object_info = the description and, when the marker is set, visited_text =
    /// TOOLTIP_VISITED_TEXT with visited = the marker (005f8ca0); for the flagged / mine / garrison records object_info.txt
    /// with the description (005f9380) — OwnedBy (owned.txt), additional_info = the owner's dwelling line
    /// TOOLTIP_DWELLING_CREATURES (005f9500); on the full page the army faces (00b496d0 exact / rough, 005f8050) and the
    /// threat level (MonsterTooltip/danger.txt).
    /// </summary>
    Control? ObjectContent(MapObject o, bool full)
    {
        var s = _adv.Session.S;
        var tt = _adv.Session.Game.ObjectTooltip(_adv.Session.Human.Index, s.Hero(_adv.SelectedHeroId), o, _adv.InGhostMode);
        return tt == null ? null : RecordContent(tt, full);
    }

    /// <summary>
    /// A caravan under the mouse (CAdvMapCaravan's producer 00ce5d80, an SAdvMineTooltip record): name, description,
    /// owner and the army, see <see cref="H5.Adventure.Engine.Adventure.CaravanTooltip"/>.
    /// </summary>
    Control CaravanContent(H5.Adventure.State.CaravanState c, bool full) =>
        RecordContent(_adv.Session.Game.CaravanTooltip(_adv.Session.Human.Index, _adv.Session.S.Hero(_adv.SelectedHeroId), c), full);

    Control RecordContent(H5.Adventure.Engine.ObjTooltip tt, bool full)
    {
        var db = Game.Instance.Db;
        string name, desc;
        if (tt.ArtifactId != null)
        {
            var a = db.Artifacts.GetValueOrDefault(tt.ArtifactId);
            name = a is { Name.Length: > 0 } ? a.Name : tt.ArtifactId;
            desc = a?.Description ?? "";
        }
        else
        {
            name = T(tt.NameRef);
            desc = tt.DescText ?? (tt.DescRpg != null ? AdvTexts.Rpg(tt.DescRpg) : tt.DescRef != null ? T(tt.DescRef) : "");
            // 00457a30: the warren's DescriptionCaptured values.
            if (tt.DescResource is int res) desc = Fill(desc, ("resource_type", AdvTexts.ResourceInfoName(res)), ("resource_count", "1"));
        }
        // 00b01470: the witch hut name gets L" (" + the skill's name + L")" (e7a584 / e7a580).
        if (tt.NameSkill != null)
            name += " (" + (db.Skills.TryGetValue(tt.NameSkill, out var sk) && sk.Name.Length > 0 ? sk.Name : tt.NameSkill) + ")";
        if (tt.Kind == H5.Adventure.Engine.ObjTooltipKind.Shrine) return ShrineContent(tt, name, desc, full);
        return RecordWindow(tt, name, desc, full);
    }

    /// <summary>The ADV_OBJ_TOOLTIP_WND_ID window of a tooltip record with its resolved name and description (see <see cref="ObjectContent"/>).</summary>
    Control RecordWindow(H5.Adventure.Engine.ObjTooltip tt, string name, string desc, bool full)
    {
        var w = new StockWindow(Common + "MainWnd.(WindowGathering).xdb");
        w.Show("Info", true);
        w.Value("Info/Name", "name", Esc(name));
        // 004ed5c0 → 00ca6f70: an artifact's name in its class colour (ARTIFACT_NAME_*), the description with the map
        // instance's spell (00ca6d90) and the set lines of the viewer's world set manager with an empty tracker.
        (string Title, string Info)? art = null;
        if (tt.ArtifactId != null)
        {
            H5.Adventure.State.ArtifactInstance? inst = null;
            if (tt.ArtifactSpell is { } sp)
            {
                inst = new H5.Adventure.State.ArtifactInstance { Artifact = tt.ArtifactId, Spell = sp };
                if (tt.ArtifactId == H5.Adventure.Engine.Adventure.WandArtifact)
                    inst.Charges = inst.MaxCharges = H5.Adventure.Engine.Adventure.WandCharges(sp);
            }
            art = ArtifactTooltip.Texts(tt.ArtifactId, inst, null, worldSets: true);
            w.Find("Info/Name")?.SetText(art.Value.Title);
        }
        w.Show("Info/HeroFace", false);
        string info;
        if (tt.Kind == H5.Adventure.Engine.ObjTooltipKind.Common)
        {
            var mark = tt.Mark != null ? AdvTexts.Rpg(tt.Mark) : "";
            var visited = mark.Length > 0 ? Fill(UiGameRoot.Text("TOOLTIP_VISITED_TEXT") ?? "", ("visited", mark)) : "";
            info = Fill(UiGameRoot.Text("TOOLTIP_COMMON_OBJ_INFO_TEXT") ?? "", ("object_info", desc), ("visited_text", visited));
            if (desc.Length == 0 && visited.Length == 0) info = "";
            if (art != null) info = art.Value.Info;
        }
        else info = desc.Length > 0 ? Fill(T(Common + "object_info.txt"), ("object_info", desc)) : "";
        w.Show("Info/ObjectInfo", info.Length > 0);
        w.Find("Info/ObjectInfo")?.SetText(info);
        w.Show("Info/OwnedBy", tt.Owner >= 0);
        if (tt.Owner >= 0) w.Find("Info/OwnedBy")?.SetText(OwnerName(tt.Owner));
        // 005f78c0 / vf 0x50 (005f9500 for dwellings): additional_info on both pages.
        w.Show("additional_info", tt.DwellingLine);
        if (tt.DwellingLine)
            w.Find("additional_info")?.SetText(Fill(UiGameRoot.Text("TOOLTIP_DWELLING_CREATURES") ?? "", ("count", tt.DwellingCount.ToString()), ("max_count", tt.DwellingMax.ToString())));
        if (full)
        {
            if (tt.Army is { Count: > 0 } army)
            {
                w.Show("ArmyWnd", true);
                FillArmy(w, army.Select(x => (x.Creature, x.Count)), tt.Detail);
            }
            FillDanger(w, tt.Danger);
        }
        MoreIcon(w, tt.Army is { Count: > 0 });
        return w.Ui;
    }

    /// <summary>
    /// The shrine window (SHRINE_TOOLTIP_WND_ID = UI/Tooltips/ShrineTooltip/MainWnd, looked up by 005fd350; filler 005fd400
    /// over SAdvMapShrineTooltip from 00a80a80): Info with Name (name) and SpellLevel — spell_level = the record's
    /// description when it has one (runic shrines), else the window's related text named by the spell's circle ("%d":
    /// first … sixth); SpellInfo only on the full page (page % 2 == 1) of a shrine the player has visited (record +0x31):
    /// SpellPicture (the spell's icon), SpellName (spell_name), AlreadyLearnt (+0x30), CantBeLearnt (+0x32) and
    /// AlreadyVisited (+0x40). The MoreIcon (005f61d0) is added for a visited shrine.
    /// </summary>
    Control ShrineContent(H5.Adventure.Engine.ObjTooltip tt, string name, string desc, bool full)
    {
        const string Shrine = "UI/Tooltips/ShrineTooltip/";
        var w = new StockWindow(Shrine + "MainWnd.(WindowGathering).xdb");
        bool spellPage = full && tt.ShrineVisited;
        w.Show("Info", true);
        w.Show("SpellInfo", spellPage);
        w.Show("Info/Name", true);
        w.Show("Info/SpellLevel", true);
        w.Value("Info/Name", "name", Esc(name));
        w.Value("Info/SpellLevel", "spell_level", desc.Length > 0 ? desc
            : UiGameRoot.RelatedTextAt(Shrine + "relatedTexts.(WindowRelatedTexts).xdb", tt.ShrineLevel.ToString())?.Trim() ?? "");
        if (spellPage)
        {
            var spell = tt.ShrineSpell != null ? Game.Instance.Db.Spell(tt.ShrineSpell) : null;
            w.Show("SpellInfo/SpellName", true);
            w.Show("SpellInfo/AlreadyLearnt", tt.ShrineLearnt);
            w.Show("SpellInfo/CantBeLearnt", tt.ShrineCantLearn);
            w.Show("SpellInfo/AlreadyVisited", tt.ShrineHeroVisited);
            Texture2D? icon = null;
            if (spell != null && (string?)Game.Instance.Xdb.Load(spell.SourcePath).Root?.Element("Texture")?.Attribute("href") is { Length: > 0 } href)
                icon = Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(href, spell.SourcePath).Path);
            w.Picture("SpellInfo/SpellPicture", icon);
            w.Value("SpellInfo/SpellName", "spell_name", spell is { Name.Length: > 0 } ? spell.Name : tt.ShrineSpell ?? "");
        }
        MoreIcon(w, tt.ShrineVisited);
        return w.Ui;
    }

    static List<(int Max, string Text)>? _rough;

    /// <summary>GameMechanics/roughAmounts.xdb: Few ≤4, Sev. ≤9, Pack ≤19 … Zounds ≤999, Legion above.</summary>
    static string Rough(int count)
    {
        _rough ??= LoadRough();
        foreach (var (max, text) in _rough)
            if (max == 0 || count <= max) return text;
        return count.ToString();
    }

    static List<(int, string)> LoadRough()
    {
        var list = new List<(int, string)>();
        const string path = "GameMechanics/roughAmounts.xdb";
        if (!Game.Instance.Fs.Exists(path)) return list;
        foreach (var item in Game.Instance.Xdb.Load(path).Root?.Element("amounts")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
        {
            int max = H5.Core.Data.XmlHelpers.Int(item, "MaxAmount");
            var href = (string?)item.Element("text")?.Attribute("href");
            list.Add((max, UiResources.Instance.Text(H5.Core.Xdb.XdbRef.Parse(href, path).Path)?.Trim() ?? ""));
        }
        return list;
    }
}
