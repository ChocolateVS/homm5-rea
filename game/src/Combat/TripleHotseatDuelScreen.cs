using Godot;
using H5.Combat;
using H5.Core.Data;
using H5.Core.Ui;
using H5.Core.Xdb;
using H5Reborn.Ui;
using H5Reborn.Ui.Net;
using H5Reborn.Ui.Screens;

namespace H5Reborn.Combat;

/// <summary>
/// Hot-seat triple duel ("Chess 3x3": Hot Seat → TripleDuelGame, reaction "triple_duel_mode_hotseat" → 006918d0 →
/// 00730e50(1) → CHSDMWaitScreen&lt;CTripleHeroesView&gt;, ctor 00734310, set-up 00733290). The stock window UI/MPDMWait as
/// for the duel (<see cref="HotseatDuelScreen"/>), two pages (players), each with a triple hero view (00747cc0: page 0
/// tripleView_host, page 1 tripleView_client; host_info / client_info hidden by vf 0x44(0); one icon triple_hero_%d per
/// slot). A page holds three slots (CTripleHeroesView::SState, 0xe8 bytes each: +0 set, +1 random, +0xe4 preset; the state
/// check 00748510 wants exactly three):
/// <list type="bullet">
/// <item>presets are dragged from the grid onto a slot of the current page (drop test 00747300: the random cell, or a preset
/// no fixed slot of the page holds; drop 00748290..007483ed: the random cell makes the slot random, a preset fixes it);</item>
/// <item>a slot dragged onto another slot swaps the two (each keeps fixed / random); a slot dragged off the slots becomes
/// random;</item>
/// <item>after every change (and when the page is built, 007483f0) every slot that is not fixed is rolled again
/// (00748050): the pool is the presets no fixed slot of the page holds, each random slot in order takes
/// FUN_00b25910() % pool and removes it (ours: Godot's generator, as the duel's random cell), a slot without a pool entry
/// is cleared (00747660).</item>
/// </list>
/// Start builds the battle of the three pairs (CDuelCombatCmd 00a77b10: pair i = slot i of both pages; H5.Combat
/// <see cref="TripleDuelSetup"/>). GAP: what a plain click on a grid cell does on this screen (the hero view's click pick
/// 00730ba0 is the CHeroInfoView instantiation) is not traced, so a click alone changes nothing.
/// </summary>
public partial class TripleHotseatDuelScreen : UiScreen
{
    readonly CombatTurnSpeedBlock _speed;
    const string ArenasTable = "DuelArenasTable.(DuelArenas).xdb";
    sealed record ArenaEntry(string? Scene, string Name, string? Pic, string TownType);
    struct Slot { public bool Set, Random; public int Preset; }

    readonly ChatLogView _log = new();
    readonly PresetGridView? _grid;
    readonly TextureRect _arenaPic = Picture(), _townPic = Picture();
    readonly List<ArenaEntry> _arenas = LoadArenas();
    readonly Slot[][] _slots = { new Slot[3], new Slot[3] };
    readonly TextureRect[][] _icons = { new TextureRect[3], new TextureRect[3] };
    readonly UiWindow?[] _views = new UiWindow?[2];
    readonly TextureRect _drag = new() { Size = new Vector2(64, 64), MouseFilter = MouseFilterEnum.Ignore, Visible = false, ZIndex = 100 };
    int _page;
    int _arena;
    int _resolvedArena = -1;
    /// <summary>The dragged item: a grid cell (preset index, count = random cell) or a slot of the current page (−1 − slot).</summary>
    int? _dragging;

    public TripleHotseatDuelScreen() : base("UI/MPDMWait.(WindowScreen).xdb")
    {
        foreach (var n in new[] { "host_info", "client_info", "time_pressing", "time_pressing_text", "ComboBoxPanel", "dndicon", "chatinput" })
            SetVisible(n, false);
        // 007447f0: the combat turn speed block; the start (00732f10 / 007317b0) takes its value (settings [5]) as
        // duel_realtime_default and into the start parameters (+0x6c), and the duel is timed like a network one.
        _speed = new CombatTurnSpeedBlock(this);
        if (Find("locked") is { } locked) locked.Enabled = false;
        _views[0] = Root.Find("tripleView_host");
        _views[1] = Root.Find("tripleView_client");
        if (Find("presets_grid") is { } gridNode && Root.Find("line_template") is { } template && Root.Find("presets_table_back") is { } back)
        {
            _grid = new PresetGridView(template, back.Rect.H, Find("table_slider") as UiScrollBar, _views[0]);
            _grid.Position = new Vector2(template.Rect.X - gridNode.Window.Rect.X, template.Rect.Y - gridNode.Window.Rect.Y);
            gridNode.AddChild(_grid);
            _grid.Picked += i => { _dragging = i; ShowDrag(); };
        }
        for (int p = 0; p < 2; p++)
            for (int i = 0; i < 3; i++)
            {
                var rect = new TextureRect
                {
                    AnchorRight = 1, AnchorBottom = 1,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    MouseFilter = MouseFilterEnum.Stop,
                };
                int page = p, slot = i;
                rect.GuiInput += e =>
                {
                    if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } && page == _page && _slots[page][slot].Set)
                    { _dragging = -1 - slot; ShowDrag(); rect.AcceptEvent(); }
                };
                _icons[p][i] = rect;
                Find($"{(p == 0 ? "tripleView_host" : "tripleView_client")}/triple_hero_{i}")?.AddChild(rect);
            }
        Find("MPCommonChatLog")?.AddChild(_log);
        Find("arena_pic")?.AddChild(_arenaPic);
        Find("town_pic")?.AddChild(_townPic);
        if (Find("arena_selector") is UiComboBox combo)
        {
            combo.SetItems(_arenas.Select(a => a.Name), 0);
            combo.SelectionChanged += SelectArena;
        }
        AddChild(_drag);
        Bus.On("start", Next);
        Bus.On("back", Back);
        // 007483f0 → 00748050 on each page: the empty slots start random.
        Reroll(0);
        Reroll(1);
    }

    static TextureRect Picture() => new()
    {
        AnchorRight = 1, AnchorBottom = 1,
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = MouseFilterEnum.Ignore,
    };

    static List<ArenaEntry> LoadArenas()
    {
        var list = new List<ArenaEntry>();
        if (!Game.Instance.Fs.Exists(ArenasTable) || Game.Instance.Xdb.Load(ArenasTable).Root is not { } root) return list;
        foreach (var item in root.Element("arenas")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
        {
            string? Href(string name) => (string?)item.Element(name)?.Attribute("href") is { Length: > 0 } h ? XdbRef.Parse(h, ArenasTable).Path : null;
            var scene = Href("CombatScene");
            var name = UiResources.Instance.Text(Href("ArenaName"))?.Trim() ?? "";
            list.Add(new ArenaEntry(scene != null ? System.IO.Path.GetFileNameWithoutExtension(scene) : null, name, Href("Pic"),
                (string?)item.Element("townType") ?? "TOWN_RANDOM_TYPE"));
        }
        return list;
    }

    public override void _Ready()
    {
        base._Ready();
        Find("game_name")?.SetValue("name", RelatedText("ID_HS_DUEL_GAME_NAME") ?? "");
        SelectArena(0);
        Refresh();
        // Dev/test hook: `--triple=a,b,c` fixes page 0's slots (a preset index, or the preset count for random).
        if (TripleArg is { } picks)
        {
            TripleArg = null;
            for (int i = 0; i < Math.Min(3, picks.Length); i++) { _dragging = picks[i]; Drop(0, i); }
        }
    }

    /// <summary>`--triple=a,b,c` (see _Ready).</summary>
    public static int[]? TripleArg = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--triple=")) is { } t
        ? t["--triple=".Length..].Split(',').Select(x => int.TryParse(x, out var v) ? v : 0).ToArray() : null;

    string? RelatedText(string id) =>
        Root.RelatedTexts.TryGetValue(id, out var p) ? UiResources.Instance.Text(p)?.Trim() : null;

    void SelectArena(int index)
    {
        if (index < 0 || index >= _arenas.Count) return;
        _arena = index;
        var a = _arenas[index];
        _arenaPic.Texture = UiResources.Instance.Texture(a.Pic);
        _townPic.Texture = Root.RelatedTextures.TryGetValue(a.TownType, out var t) ? UiResources.Instance.Texture(t) : null;
    }

    string? ResolveArena(ulong seed)
    {
        if (_arena >= _arenas.Count) return null;
        if (_arenas[_arena].Scene is { } s) return s;
        if (_resolvedArena < 0)
        {
            var withScene = Enumerable.Range(0, _arenas.Count).Where(i => _arenas[i].Scene != null).ToList();
            if (withScene.Count == 0) return null;
            _resolvedArena = withScene[(int)(seed % (ulong)withScene.Count)];
        }
        return _arenas[_resolvedArena].Scene;
    }

    // ---------------------------------------------------------------- slots

    static bool Fixed(Slot s) => s.Set && !s.Random;

    /// <summary>00748050: every slot not fixed takes a random preset no fixed slot of the page holds (distinct).</summary>
    void Reroll(int page)
    {
        var slots = _slots[page];
        var pool = Enumerable.Range(0, DuelPresetList.All.Count).Where(p => !slots.Any(s => Fixed(s) && s.Preset == p)).ToList();
        for (int i = 0; i < 3; i++)
        {
            if (Fixed(slots[i])) continue;
            if (pool.Count == 0) { slots[i] = default; continue; }   // 00747660
            int k = (int)(GD.Randi() % (uint)pool.Count);
            slots[i] = new Slot { Set = true, Random = true, Preset = pool[k] };
            pool.RemoveAt(k);
        }
    }

    /// <summary>00747300: may the dragged item go onto a slot of the current page?</summary>
    bool CanDrop(int item)
    {
        if (item < 0) return _slots[_page][-1 - item].Set;
        if (item >= DuelPresetList.All.Count) return true;   // the random cell
        return !_slots[_page].Any(s => Fixed(s) && s.Preset == item);
    }

    /// <summary>The drop (00748290..007483ed) of <see cref="_dragging"/> on slot <paramref name="target"/> (−1: off the slots).</summary>
    void Drop(int page, int target)
    {
        if (_dragging is not int item) return;
        _dragging = null;
        _drag.Visible = false;
        var slots = _slots[page];
        if (target < 0)
        {
            if (item >= 0) return;            // a grid cell dropped elsewhere: nothing
            slots[-1 - item] = new Slot { Set = true, Random = true };   // a slot dragged out becomes random
        }
        else if (!CanDrop(item)) return;
        else if (item < 0)
        {
            int from = -1 - item;
            if (from == target) return;
            (slots[from], slots[target]) = (slots[target], slots[from]);
        }
        else if (item >= DuelPresetList.All.Count) slots[target] = new Slot { Set = true, Random = true };
        else
        {
            slots[target] = new Slot { Set = true, Preset = item };
            var p = DuelPresetList.All[item];
            _log.AddSystem($"Player {page + 1}: {p.Name}" + (p.HeroName.Length > 0 ? $" ({p.HeroName}, level {p.Level})" : ""));
        }
        Reroll(page);
        Refresh();
    }

    void ShowDrag()
    {
        if (_dragging is not int item) return;
        Texture2D? tex = item < 0 ? SlotTexture(_slots[_page][-1 - item])
            : item >= DuelPresetList.All.Count ? Related("random") : Face(item);
        _drag.Texture = tex;
        _drag.Visible = tex != null;
        _drag.GlobalPosition = GetGlobalMousePosition() - _drag.Size / 2;
    }

    public override void _Input(InputEvent e)
    {
        if (_dragging == null) return;
        if (e is InputEventMouseMotion mm) _drag.GlobalPosition = mm.Position - _drag.Size / 2;
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } mb)
        {
            int target = -1;
            for (int i = 0; i < 3; i++)
                if (_icons[_page][i].GetGlobalRect().HasPoint(mb.Position)) target = i;
            Drop(_page, target);
        }
    }

    Texture2D? Related(string name) =>
        _views[0] != null && _views[0]!.RelatedTextures.TryGetValue(name, out var t) ? UiResources.Instance.Texture(t) : null;

    static Texture2D? Face(int preset) =>
        preset >= 0 && preset < DuelPresetList.All.Count ? UiResources.Instance.Texture(DuelPresetList.All[preset].RoundedFace ?? DuelPresetList.All[preset].LeftFace) : null;

    /// <summary>A fixed slot shows its preset's face; a random one the view's related texture "random"; an empty one nothing.</summary>
    Texture2D? SlotTexture(Slot s) => !s.Set ? null : s.Random ? Related("random") : Face(s.Preset);

    void Next()
    {
        if (_page == 0) { _page = 1; Refresh(); return; }
        Start();
    }

    void Back()
    {
        if (_page == 1) { _page = 0; Refresh(); return; }
        UiNavigator.Goto("mainmenu");
    }

    void Refresh()
    {
        for (int p = 0; p < 2; p++)
            for (int i = 0; i < 3; i++) _icons[p][i].Texture = SlotTexture(_slots[p][i]);
        SetVisible("host_highlight", _page == 0);
        SetVisible("client_highlight", _page == 1);
        if (_grid != null)
        {
            _grid.Mine = null;
            _grid.Theirs = null;
            _grid.Refresh();
        }
        if (Find("creategamebutton") is { } start)
        {
            start.SetText(RelatedText($"hs_dm_start_text_{_page}"));
            start.SetTooltip(RelatedText($"hs_dm_start_tooltip_{_page}"));
        }
        if (Find("back_button") is { } back)
        {
            back.SetText(RelatedText($"hs_dm_back_text_{_page}"));
            back.SetTooltip(RelatedText($"hs_dm_back_tooltip_{_page}"));
        }
    }

    void Start()
    {
        if (_slots.Any(page => page.Any(s => !s.Set))) { _log.AddSystem("Every player needs three heroes."); return; }
        var seed = (ulong)Time.GetTicksUsec();
        var arena = ResolveArena(seed);
        var a = _slots[0].Select(s => s.Preset).ToArray();
        var b = _slots[1].Select(s => s.Preset).ToArray();
        GD.Print($"[H5] hot-seat triple duel [{string.Join(",", a)}] vs [{string.Join(",", b)}], arena {arena ?? "(engine pick)"}, seed {seed}");
        CombatScreen.Open(LocalCombatSession.Triple(Game.Instance.Db, a, b, seed, new[] { 0, 1 }, arena).Timed(_speed.Speed));
    }
}
