using Godot;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Ui;
using H5.Core.Xdb;
using H5Reborn.Ui;
using TownBuildState = H5.Adventure.Engine.Adventure.TownBuildState;

namespace H5Reborn.Adventure;

/// <summary>
/// The stock adventure HUD (UI/AdventureScreen-Heavy): resource bar, minimap, the
/// hero/town list (TownHeroPanel, 8 columns, hero over town), the jog dial with its
/// data-defined messages (JogDialButton = end turn, MB_Next_Hero, MB_Move_Hero,
/// flip_floor, EscMenu, information, SpellBookWindow, adv_dig) and the enemy-turn box.
/// </summary>
public partial class AdvHud : Control
{
    readonly AdventureScreen _screen;
    public UiScreen Screen { get; }

    const int Columns = 8;
    int _heroScroll, _townScroll;
    readonly List<TextureRect> _heroIcons = new(), _townIcons = new();
    readonly List<Control> _mpBars = new(), _manaBars = new();
    TextureRect? _minimap;
    /// <summary>The 172×172 icon layer (minimap +0x12c, cleared by 00c1c4f0 and filled by 005acd80) drawn over the terrain.</summary>
    TextureRect? _minimapIcons;
    /// <summary>The explored layer (minimap +0x130, 005acbb0), drawn over the icons.</summary>
    TextureRect? _minimapFog;
    MinimapOverlay? _minimapOverlay;
    Image? _minimapBase;
    int _minimapFloor = -1;

    static readonly string[] ResourceNames = { "Wood", "Ore", "Mercury", "Crystal", "Sulfur", "Gem", "Gold" };

    public AdvHud(AdventureScreen screen)
    {
        _screen = screen;
        Name = "Hud";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;

        Screen = new UiScreen("UI/AdventureScreen-Heavy.(WindowScreen).xdb");
        AddChild(Screen);
        foreach (var hidden in new[] { "EnemyTurnBox", "GhostGuard", "EOTNotify", "HotSeatBlackBg", "FlybyText", "OnJog-DigGrail" })
            Screen.SetVisible(hidden, false);

        var bus = Screen.Bus;
        bus.On("JogDialButton", _screen.JogDialButton);
        bus.On("MB_Next_Hero", _screen.NextHero);
        bus.On("MB_Move_Hero", _screen.MoveSelectedHero);
        bus.On("flip_floor", _screen.FlipFloor);
        bus.On("EscMenu", _screen.ShowEscMenu);
        bus.On("information", _screen.ShowScenarioInfo);
        bus.On("adv_dig", _screen.DigWithSelected);
        bus.On("input_adv_show_kingdom_overview", _screen.KingdomOverviewKey);
        bus.On("input_open_puzzle_map", _screen.PuzzleMapKey);
        bus.On("open_puzzle_map", _screen.ShowPuzzleMap);
        bus.On("SpellBookWindow", _screen.SpellBookButton);
        bus.On("show_minimap", () => Toggle("Minimap"));
        bus.On("show_res_bar", () => Toggle("resource-bar"));
        bus.On("show_list_bar", () => Toggle("TownHeroPanel"));
        bus.On("hero_click", (cmd, src) => { if (ColumnOf(src) is int c) _screen.SelectHeroAt(_heroScroll + c); });
        bus.On("town_click", (cmd, src) => { if (ColumnOf(src) is int c) _screen.SelectTownAt(_townScroll + c); });
        bus.On("left", () => { _heroScroll = Math.Max(0, _heroScroll - 1); _townScroll = Math.Max(0, _townScroll - 1); Refresh(); });
        bus.On("right", () => { _heroScroll++; _townScroll++; Refresh(); });

        BuildListDecorations();
        BuildMinimap();
    }

    static readonly string[] JogButtons = { "OnJog-Menu", "OnJog-MoveHero", "OnJog-NextHero", "OnJog-Scenario", "OnJog-Spellbook", "OnJog-Underground" };
    bool _ghostLook;
    bool _waitingLook;

    // 005921b0 runs from the screen's update (0059d857): re-apply when the local player's state changes.
    public override void _Process(double delta)
    {
        if (!_ghostLook && _waitingLook == _screen.Session.IsHumanTurn) ApplyButtonStates();
        UpdateNextHero();
        UpdateMoveHero();
    }

    /// <summary>Ghost Mode's part of 0058d9f0 (set by the ghost controller): whether the selected ghost has a route of one
    /// node or more (+0x544) and its movable vf 0x48 holds (+0x550); null outside Ghost Mode.</summary>
    public Func<bool>? GhostMoveHero { get; set; }

    /// <summary>
    /// 0058d9f0 (from the screen's update 00593eb0): IWindow vf 0x44 is Show (00a50040: the window's +0x70, read back by vf 0x48
    /// = 00a4ec70 with its parents), so OnJog-MoveHero (+0x6b4) and OnJog-DigGrail (+0x6d0) share one spot: DigGrail is shown and
    /// MoveHero hidden while 0058d970(1) holds — the selected hero (00603860) whose movable vf 0xc (008e42a0: +0xe4, the route
    /// ends at an object, cleared with the route by 008dc270) is false, no route shown (+0x544 clear), the player in state 0
    /// (00603550) and a puzzle map (world vf 0x108); then DigGrail is enabled by the dig check's byte 0 (world vf 0x110 =
    /// 0098ec30, <c>Adventure.CanDig</c>). Otherwise MoveHero is enabled when the player is in state 0 or 2, the selected movable
    /// (006038c0: hero, or ghost in state 2) has a route (005b0c10 fills the screen's route +0x528: +0x544 = nodes &gt; 0) and its
    /// vf 0x48 holds (+0x550; <see cref="CanMove"/>, the ghost's 00bc78d0 → 00bc7bd0).
    /// </summary>
    void UpdateMoveHero()
    {
        var session = _screen.Session;
        var hero = _screen.SelectedHeroId >= 0 ? session.S.Hero(_screen.SelectedHeroId) : null;
        bool route = hero?.WalkPath is { Count: > 1 } wp && wp[0] == hero.Pos;
        bool dig = !_ghostLook && !_waitingLook && hero is { Alive: true } && !route && session.S.Grail != null;
        Screen.SetVisible("OnJog-MoveHero", !dig);
        Screen.SetVisible("OnJog-DigGrail", dig);
        void Enable(string name, bool on) { if (Screen.Find(name) is { } w && w.Enabled != on) w.Enabled = on; }
        if (dig) Enable("OnJog-DigGrail", session.Game.CanDig(hero!));
        else Enable("OnJog-MoveHero", _ghostLook ? GhostMoveHero?.Invoke() ?? false
            : !_waitingLook && hero is { Alive: true } && route && CanMove(session.Game, hero));
    }

    /// <summary>Ghost Mode's part of 00608040: whether another of the local player's ghosts can be selected (set by the
    /// ghost controller); null outside Ghost Mode.</summary>
    public Func<bool>? GhostNextHero { get; set; }

    /// <summary>
    /// 00594990 (OnJog-NextHero, IWindow vf 0x3c) by the controller mode (+0x5f4 +0x3c vf 0x44): mode 0 — 006039f0: some hero
    /// of the player's list (player vf 0xc0, world vf 0x100) other than the player's selected one (+0x24 table, entry 0)
    /// whose map object's vf 0x48 (008dad60) holds; mode 2 — 00608040: the same over the player's ghosts (vf 0x178, world
    /// vf 0xd8; the table's entry +8 the selected ghost); any other mode — off.
    /// </summary>
    void UpdateNextHero()
    {
        bool on;
        if (_ghostLook) on = GhostNextHero?.Invoke() ?? false;
        else if (_waitingLook) on = false;
        else
        {
            var g = _screen.Session.Game;
            int sel = _screen.SelectedHeroId;
            on = _screen.Session.S.Heroes.Any(h => h.Alive && h.Owner == _screen.Session.Human.Index && !h.Garrisoned && h.Id != sel && CanMove(g, h));
        }
        if (Screen.Find("OnJog-NextHero") is { } w && w.Enabled != on) w.Enabled = on;
    }

    /// <summary>
    /// The map movable's vf 0x48 = 008e5120 → 008dad60: with a route (vf 0x1c), its affordable nodes (vf 0x38) + 1 must
    /// exceed 1 — the route's first step paid; without one vf 0x44 = 008e5150 → 008db210 (<c>OriginalAdventureAI.CanStep</c>).
    /// </summary>
    internal static bool CanMove(H5.Adventure.Engine.Adventure g, H5.Adventure.State.HeroState h) =>
        h.WalkPath is { Count: > 1 } wp && wp[0] == h.Pos
            ? g.StepCost(h, wp[0], wp[1], h.MovePoints) <= h.MovePoints
            : H5.Adventure.AI.OriginalAdventureAI.CanStep(g, h);
    string? _spellbookTip;

    /// <summary>
    /// The Ghost Mode look of the jog dial (00597d70 → 00595bb0 → 0058c1b0 whenever "the local player is a ghost" (00603560,
    /// controller vf 0x44 == 2) changes): the six OnJog buttons take button state 1 (their Ghost_Normal / Ghost_Pushed /
    /// GhostDisabled visuals), JogDialButton hides and GhostGuard (its spot, message JogDialButton with IntParam 1)
    /// shows; the spell book window's tooltip becomes ghost_dispell_tooltip (Texts.(WindowRelatedTexts)) and is restored
    /// after. OnJog-DigGrail is not touched.
    /// </summary>
    public void SetGhostLook(bool ghost)
    {
        if (ghost == _ghostLook) return;
        _ghostLook = ghost;
        ApplyButtonStates();
        foreach (var name in JogButtons)
            Screen.Find(name)?.SetState(ghost ? 1 : 0);
        Screen.SetVisible("JogDialButton", !ghost);
        Screen.SetVisible("GhostGuard", ghost);
        if (Screen.Find("OnJog-Spellbook") is { } book)
        {
            _spellbookTip ??= book.TooltipKey;
            book.SetTooltip(ghost ? UiGameRoot.RelatedTextAt("UI/AdventureScreen-heavy/Texts.(WindowRelatedTexts).xdb", "ghost_dispell_tooltip") ?? _spellbookTip : _spellbookTip);
        }
    }

    /// <summary>
    /// 005921b0 (the screen's buttons, IWindow vf 0x3c enable; screen +0x6b0.. = OnJog-Menu, -MoveHero, -NextHero,
    /// -Scenario, -Spellbook, -Underground, JogDialButton, GhostGuard, OnJog-DigGrail as bound by 0058feb0) by the
    /// controller mode (vf 0x44): 0 — Menu, JogDialButton on, GhostGuard off, the spell book on with a selected hero
    /// (00603860); 2 (ghost) — Menu, GhostGuard, the spell book on, JogDialButton and DigGrail off. Always: Scenario on,
    /// Underground on when the map has both floors (SAdvMapDesc +0x54 HasUnderground and +0x55 HasSurface, as the
    /// serializer 00a0b4b0 names them). Mode 1 — the player vf 0x44 state 1 that GiveTurnToNextPlayers 00998060 gives every
    /// player but the next one outside Ghost Mode (00998520: a finished simultaneous-turn player), i.e. the local human
    /// while another player (an AI, a remote human) moves — Menu on; JogDialButton, GhostGuard, Spellbook, NextHero,
    /// MoveHero and DigGrail off. NextHero and MoveHero / DigGrail have their own rules in every mode (00594990,
    /// <see cref="UpdateNextHero"/>; 0058d9f0, <see cref="UpdateMoveHero"/>).
    /// </summary>
    void ApplyButtonStates()
    {
        void Enable(string name, bool on) { if (Screen.Find(name) is { } w && w.Enabled != on) w.Enabled = on; }
        bool waiting = !_ghostLook && !_screen.Session.IsHumanTurn;
        _waitingLook = waiting;
        Enable("OnJog-Menu", true);
        Enable("JogDialButton", !_ghostLook && !waiting);
        Enable("GhostGuard", _ghostLook);
        Enable("OnJog-Spellbook", !waiting && (_ghostLook || _screen.SelectedHeroId >= 0 && _screen.Session.S.Hero(_screen.SelectedHeroId) is { Alive: true }));
        if (_ghostLook || waiting) Enable("OnJog-DigGrail", false);
        Enable("OnJog-Scenario", true);
        var map = _screen.Session.Map;
        Enable("OnJog-Underground", map.HasUnderground && map.HasSurface);
    }

    void Toggle(string window)
    {
        if (Screen.Find(window) is { } n) n.Visible = !n.Visible;
    }

    /// <summary>Column (0..7) of a TownHeroPanel button from its Item_NN ancestor.</summary>
    static int? ColumnOf(UiNode? node)
    {
        for (Node? n = node; n != null; n = n.GetParent())
            if (n is UiNode u && u.Window.Name.StartsWith("Item_", StringComparison.Ordinal) && int.TryParse(u.Window.Name[5..], out var i))
                return i - 1;
        return null;
    }

    UiNode? Column(int i) => Screen.Find($"TownHeroPanel/Item_{i + 1:00}");

    void BuildListDecorations()
    {
        var mpTex = Game.Instance.LoadTexture("UI/AdventureScreen-heavy/TownHeroPanel/HeroMP.(Texture).xdb");
        var manaTex = Game.Instance.LoadTexture("UI/AdventureScreen-heavy/TownHeroPanel/HeroMana.(Texture).xdb");
        for (int i = 0; i < Columns; i++)
        {
            var col = Column(i);
            var heroIcon = col?.FindChild("HeroIcon", true, false) as Control;
            var townIcon = col?.FindChild("TownIcon", true, false) as Control;
            var hi = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1, ShowBehindParent = true };
            var ti = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1, ShowBehindParent = true };
            heroIcon?.AddChild(hi);
            townIcon?.AddChild(ti);
            _heroIcons.Add(hi);
            _townIcons.Add(ti);
            // WindowProgressBar: the Forward texture cropped to the progress fraction.
            _mpBars.Add(Bar(col?.FindChild("MPPanel", true, false)?.FindChild("HeroMP", true, false) as Control, mpTex));
            _manaBars.Add(Bar(col?.FindChild("ManaPanel", true, false)?.FindChild("HeroMana", true, false) as Control, manaTex));
            foreach (var n in new[] { "GhostSelect", "GhostMP" })
                foreach (var g in col?.FindChildren(n, "", true, false) ?? new Godot.Collections.Array<Node>())
                    ((Control)g).Visible = false;
            // The duplicate MP bar under HeroIcon is drawn by MPPanel.
            if (heroIcon?.FindChild("HeroMP", true, false) is Control dup) dup.Visible = false;
        }
    }

    static Control Bar(Control? host, Texture2D? tex)
    {
        var clip = new Control { ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        var rect = new TextureRect { Texture = tex, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore };
        clip.AddChild(rect);
        if (host != null)
        {
            host.AddChild(clip);
            host.Resized += () => { rect.Size = host.Size; clip.Size = new Vector2(clip.Size.X, host.Size.Y); };
            rect.Size = host.Size;
            clip.Size = host.Size;
        }
        return clip;
    }

    static void SetBar(Control bar, float fraction)
    {
        if (bar.GetParent() is not Control host) return;
        // The fill keeps the host's full size and is cropped by the clip; hosts can still be
        // zero-sized when the bar is created, so size the fill on every update.
        if (bar.GetChildCount() > 0 && bar.GetChild(0) is TextureRect fill) fill.Size = host.Size;
        bar.Size = new Vector2(host.Size.X * Math.Clamp(fraction, 0, 1), host.Size.Y);
    }

    // ---------------------------------------------------------------- refresh

    public void Refresh()
    {
        var s = _screen.Session.S;
        var me = _screen.Session.Human;
        // 0058ccb0: JogDialButton and GhostGuard both show the day of the week (world vf 0xa8 % 7; GhostGuard_Normal_i / _Pushed_i).
        Screen.Find("JogDialButton")?.SetState(s.DayOfWeek - 1);
        Screen.Find("GhostGuard")?.SetState(s.DayOfWeek - 1);
        ApplyButtonStates();
        for (int i = 0; i < 7; i++)
            Screen.Find($"resource-bar/{ResourceNames[i]}")?.SetText($"<center>{me.Purse[i]}");

        var heroes = _screen.MyHeroes();
        var towns = _screen.MyTowns();
        _heroScroll = Math.Clamp(_heroScroll, 0, Math.Max(0, heroes.Count - Columns));
        _townScroll = Math.Clamp(_townScroll, 0, Math.Max(0, towns.Count - Columns));
        LayoutList(Math.Max(heroes.Count, towns.Count));
        var game = _screen.Session.Game;
        for (int i = 0; i < Columns; i++)
        {
            var col = Column(i);
            var hero = _heroScroll + i < heroes.Count ? heroes[_heroScroll + i] : null;
            var town = _townScroll + i < towns.Count ? towns[_townScroll + i] : null;
            _heroIcons[i].Texture = hero != null ? HeroFace(hero) : null;
            _townIcons[i].Texture = town != null ? TownIcon(town) : null;
            SetBar(_mpBars[i], hero != null && hero.MaxMovePoints > 0 ? (float)hero.MovePoints / hero.MaxMovePoints : 0);
            SetBar(_manaBars[i], hero != null ? (float)hero.Mana / Math.Max(1, hero.Knowledge * 10) : 0);
            Show(col, "HeroSelect", hero != null && hero.Id == _screen.SelectedHeroId);
            // Zzz marks a hero the player put to sleep; the engine has no sleep order yet, so it never
            // shows — and an empty slot shows nothing at all, like the original.
            Show(col, "HeroSleeping", false);
            Show(col, "MPPanel", hero != null);
            Show(col, "ManaPanel", hero != null);
            Show(col, "HeroBtn", hero != null);
            Show(col, "TownBtn", town != null);
            // Town marker (textures): yellow hammer NothingBuild = can build today, red house
            // BuildDone = built today, red hammer BuildNoResources = nothing affordable or allowed,
            // yellow house BuildAllComplete = everything built.
            var state = town != null ? game.BuildState(town) : (TownBuildState?)null;
            Show(col, "NothingBuild", state == TownBuildState.CanBuild);
            Show(col, "BuildDone", state == TownBuildState.BuiltToday);
            Show(col, "BuildNoResources", state == TownBuildState.NoResources);
            Show(col, "BuildAllComplete", state == TownBuildState.AllComplete);
        }
        UpdateMinimap();
        ApplyInputAuditToggles();
    }

    /// <summary>
    /// The list shows max(heroes, towns) columns — at least one, at most eight — and the end cap
    /// follows the last column: FUN_005eb570(count) is called with clamp(max(heroes, towns), 1, slots)
    /// (exe 005ee573..005ee5b0); it hides columns ≥ count, makes the panel count·61 + 13 + 14 wide
    /// (item width + Item_end width + Item_01's extra left edge) and puts Item_end at count·61 + 14.
    /// The scroll arrows start hidden (FUN_005ec980) and are shown here only when there are more
    /// than eight entries.
    /// </summary>
    void LayoutList(int entries)
    {
        int count = Math.Clamp(entries, 1, Columns);
        var panel = Screen.Find("TownHeroPanel");
        var first = Column(0);
        var second = Column(1);
        var end = Screen.Find("TownHeroPanel/Item_end");
        if (panel == null || first == null || second == null) return;
        float item = second.Size.X, firstExtra = first.Size.X - second.Size.X, endW = end?.Size.X ?? 0;
        for (int i = 0; i < Columns; i++)
            if (Column(i) is { } c) c.Visible = i < count;
        if (end != null) end.Position = new Vector2(first.Position.X + count * item + firstExtra, end.Position.Y);
        panel.Size = new Vector2(count * item + endW + firstExtra, panel.Size.Y);
        bool overflow = entries > Columns;
        if (Screen.Find("TownHeroPanel/LeftBtn") is { } left) left.Visible = overflow;
        if (Screen.Find("TownHeroPanel/RightBtn") is { } right)
        {
            right.Visible = overflow;
            right.Position = new Vector2(panel.Size.X - right.Size.X, right.Position.Y);
        }
    }

    static void Show(UiNode? col, string name, bool visible)
    {
        if (col?.FindChild(name, true, false) is Control c) c.Visible = visible;
    }

    static readonly Dictionary<string, Texture2D?> _faces = new();

    static Texture2D? HeroFace(HeroState h)
    {
        if (_faces.TryGetValue(h.DefId, out var t)) return t;
        t = null;
        if (Game.Instance.Heroes.TryGetValue(h.DefId, out var def) && Game.Instance.Fs.Exists(def.SourcePath))
        {
            var root = Game.Instance.Xdb.Load(def.SourcePath).Root!;
            var href = (string?)root.Element("FaceTextureSmall")?.Attribute("href") ?? (string?)root.Element("FaceTexture")?.Attribute("href");
            if (!string.IsNullOrEmpty(href)) t = Game.Instance.LoadTexture(XdbRef.Parse(href, def.SourcePath).Path);
        }
        return _faces[h.DefId] = t;
    }

    internal static Texture2D? TownIcon(TownState t)
    {
        const string table = "GameMechanics/RefTables/TownTypesInfo.xdb";
        var item = Game.Instance.Xdb.Load(table).Root!.Element("objects")!.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == t.Type);
        var icons = item?.Element("obj")?.Element("kingdomTownIcons")?.Element("textures")?.Elements("Item").ToList();
        if (icons is not { Count: > 0 }) return null;
        int level = Math.Clamp(t.Level("TB_FORT"), 0, icons.Count - 1);
        var href = (string?)icons[level].Attribute("href");
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(XdbRef.Parse(href, table).Path);
    }

    // ---------------------------------------------------------------- enemy turn

    public void ShowEnemyTurn(int playerIndex)
    {
        var box = Screen.Find("EnemyTurnBox");
        if (box == null) return;
        box.Visible = playerIndex >= 0;
        // Simultaneous turns: a human who ended its turn waits for the others (T_WAIT_FOR_PLAYERS).
        bool waiting = Ui.Net.LobbyService.Instance?.Adventure?.Replica.WaitingForPlayers == true;
        Screen.Find("EnemyTurnBox/Text")?.SetText(waiting ? UiResources.Instance.Text("UI/AdventureScreen/EnemyTurnBox/WaitForPlayers.txt") : null);
        if (playerIndex >= 0 && !waiting)
        {
            // EnemyTurn.txt: "Player <value=PlayerID> turn", filled with the colour name from the
            // box's related texts color_1..color_8 (Red, Blue, … in ColourModels order).
            var colour = _screen.Session.S.Players.Find(p => p.Index == playerIndex)?.Colour ?? "";
            int ci = AdvColors.ColourModelIndex(colour);
            var name = UiResources.Instance.Text($"UI/AdventureScreen/EnemyTurnBox/color_{Math.Max(1, ci)}.txt") ?? $"{playerIndex + 1}";
            Screen.Find("EnemyTurnBox/Text")?.SetValue("PlayerID", UiResources.StripMarkup(name).Trim());
        }
    }

    // ---------------------------------------------------------------- simultaneous turns

    public override void _EnterTree()
    {
        if (Ui.Net.LobbyService.Instance?.Adventure is not { } net) return;
        net.SimultaneousTurnsFinished += ShowSimultaneousFinished;
        if (net.SimultaneousMessagePending) { net.SimultaneousMessagePending = false; Callable.From(ShowSimultaneousFinished).CallDeferred(); }
    }

    public override void _ExitTree()
    {
        if (Ui.Net.LobbyService.Instance?.Adventure is { } net) net.SimultaneousTurnsFinished -= ShowSimultaneousFinished;
    }

    /// <summary>FUN_00679150 with T_SIMULTANEOUS_TURNS_FINISHED_HEADER / _TEXT (005a5d90 case 0x21).</summary>
    void ShowSimultaneousFinished()
    {
        if (!IsInsideTree()) return;
        var header = UiResources.Instance.Text("UI/AdventureScreen/EnemyTurnBox/SimultaneousTurnsFinishedHeader.txt") ?? "";
        var text = UiResources.Instance.Text("UI/AdventureScreen/EnemyTurnBox/SimultaneousTurnsFinishedText.txt") ?? "";
        Options.MessageBoxes.Message(_screen, header, text);
    }

    // ---------------------------------------------------------------- minimap

    void BuildMinimap()
    {
        var frame = Screen.Find("Minimap");
        if (frame == null) return;
        // The compose step 005ad400 draws every layer into the same 172 × 172 square, 25 px (00e239c8) in from the
        // window's corner.
        var inner = new Rect2(25, 25, IconLayerSize, IconLayerSize);
        _minimap = new TextureRect
        {
            Name = "MinimapImage", Position = inner.Position, Size = inner.Size,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = TextureFilterEnum.Linear, MouseFilter = MouseFilterEnum.Stop, ShowBehindParent = true,
            ClipContents = true,
        };
        frame.AddChild(_minimap);
        _minimapIcons = new TextureRect
        {
            Name = "Icons", AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale, TextureFilter = TextureFilterEnum.Nearest, MouseFilter = MouseFilterEnum.Ignore,
        };
        _minimap.AddChild(_minimapIcons);
        _minimapFog = new TextureRect
        {
            Name = "Fog", AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale, TextureFilter = TextureFilterEnum.Linear, MouseFilter = MouseFilterEnum.Ignore,
        };
        _minimap.AddChild(_minimapFog);
        _minimapOverlay = new MinimapOverlay(this)
        {
            Name = "View", AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale, TextureFilter = TextureFilterEnum.Linear, MouseFilter = MouseFilterEnum.Ignore,
        };
        _minimap.AddChild(_minimapOverlay);
        _minimap.GuiInput += e =>
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } mb) JumpTo(mb.Position);
            else if (e is InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } mm) JumpTo(mm.Position);
        };
    }

    void JumpTo(Vector2 local)
    {
        if (_minimap == null) return;
        var map = _screen.Session.Map;
        int b = map.BorderSize;
        float mx = b + local.X / _minimap.Size.X * (map.TilesX - 2 * b);
        float my = b + (1f - local.Y / _minimap.Size.Y) * (map.TilesY - 2 * b);
        _screen.World.Camera.CenterOn(new Tile((int)mx, (int)my, _screen.World.Floor));
    }

    /// <summary>
    /// The minimap (window class of ctor 005ad810; compose 005ad400). Four square buffers, each drawn stretched over the
    /// same 172 × 172 square, in this order:
    /// <list type="number">
    /// <item>the terrain (+0x110, one pixel per tile of the map without its border: world +0x4c − 2·border +0x1dc),
    /// painted by 005acd00 → 00c1c520 when the floor changes (005addf0) or on a refresh (005ad7f0);</item>
    /// <item>the icons (+0x12c, 172 × 172, 005acd80): UI/AdventureScreen-FPP-2/MinimapTextures icons, 00c1cae0 centres
    /// each on its point and overwrites the pixels whose alpha is not 0; points by 005ac8d0: x' = (x − border)·172 /
    /// (width − 2·border), y' = 172 − (y − border)·172 / (height − 2·border);</item>
    /// <item>the explored layer (+0x130, the terrain's size, 005acbb0, repainted when the viewing player's fog map
    /// (world vf 0x19c of the floor) changes its version +0x2c): opaque black 0xff000000 where the tile's byte is 0,
    /// transparent elsewhere — so it hides the terrain and the icons of unexplored ground alike;</item>
    /// <item>the view frame (+0x114, 215 × 215, 005ac480).</item>
    /// </list>
    /// </summary>
    public void UpdateMinimap()
    {
        if (_minimap == null) return;
        var session = _screen.Session;
        var map = session.Map;
        int f = _screen.World.Floor;
        int b = map.BorderSize;
        int iw = Math.Max(1, map.TilesX - 2 * b), ih = Math.Max(1, map.TilesY - 2 * b);
        if (_minimapFloor != f || _minimapBase == null)
        {
            _minimapFloor = f;
            var floor = map.Floor(f);
            var s = session.S;
            var img = floor?.Data != null
                ? AdvTerrain.MinimapImage(floor, map.Objects
                    .Where(o => o.Pos.Floor == f && !(s.Objects.TryGetValue(o.Index, out var os) && os.Removed))
                    .SelectMany(o => o.BlockedTiles).Select(t => (t.X, t.Y)))
                : Image.CreateEmpty(map.TilesX, map.TilesY, false, Image.Format.Rgba8);
            if (img.GetWidth() >= b + iw && img.GetHeight() >= b + ih)
            {
                var whole = img;
                img = img.GetRegion(new Rect2I(b, b, iw, ih));
                whole.Dispose();
            }
            img.FlipY();   // row (size − 1 − y), 00c1c520
            _minimapBase?.Dispose();
            _minimapBase = img;
            SetImage(_minimap, ref _minimapTex, img, keepImage: true);
        }
        // world vf 0x19c of the floor = 004fbf80: the ghost layer (+0xc8) while the player is a ghost (state 2), else +0xbc.
        var bits = AdvWorld.RevealAll ? null : _screen.World.FogBits(f);
        if (_minimapFog != null)
        {
            var fog = new byte[iw * ih * 4];
            if (bits != null)
                for (int y = 0; y < ih; y++)
                for (int x = 0; x < iw; x++)
                {
                    int tx = b + x, ty = b + y;
                    bool explored = tx < map.TilesX && ty < map.TilesY && bits[ty * map.TilesX + tx];
                    if (!explored) fog[((ih - 1 - y) * iw + x) * 4 + 3] = 0xff;
                }
            SetImage(_minimapFog, ref _minimapFogTex, Image.CreateFromData(iw, ih, false, Image.Format.Rgba8, fog));
        }
        if (_minimapIcons != null)
            SetImage(_minimapIcons, ref _minimapIconsTex, MinimapIconLayer(f, b, iw, ih));
    }

    // The minimap's three textures, rewritten in place on every update (ImageTexture.Update) instead of a new texture per
    // update: the dropped ones were only freed by the .NET finalizer thread, which frees their RIDs off the render thread
    // ("free_rid can only be called from the render thread", networked games' exit crash).
    ImageTexture? _minimapTex, _minimapFogTex, _minimapIconsTex;

    static void SetImage(TextureRect rect, ref ImageTexture? tex, Image img, bool keepImage = false)
    {
        if (tex != null && tex.GetWidth() == img.GetWidth() && tex.GetHeight() == img.GetHeight() && tex.GetFormat() == img.GetFormat())
            tex.Update(img);
        else
        {
            var old = tex;
            rect.Texture = tex = ImageTexture.CreateFromImage(img);
            old?.Dispose();
        }
        if (!keepImage) img.Dispose();
    }

    const int IconLayerSize = 172;

    /// <summary>
    /// The icon layer as 005acd80 fills it for a player (the branch where the viewing player's vf 0x44 ≠ 2), in its order:
    /// underground gates (list +0x140: objects whose building part is BUILDING_SUBTERRA_GATE, 00c1d2c0) as
    /// UnderworldExitEnter (00c1cf80); the citadels BUILDING_BIARA_CITADEL / BUILDING_DEMON_SOVEREIGN_CITADEL (list +0x14c)
    /// as Town_1 (00c1d090); flagged objects (list +0x134: neutral or owned by a player, 00c1d2c0) through 00c1cd70 —
    /// a town Town_%d, a mine or abandoned mine (type ids 0x16130cc3 / 0x16130cc5 = AdvMapMineShared / AdvMapAbanMineShared)
    /// Mine_%d, anything else Object_%d, %d being the owner's colour (0 neutral); the viewing player's caravans
    /// (Caravan_%d / Caravan_stopped_%d); the empty ships (Object_%d by their owner's colour); the heroes on the floor
    /// (Hero_%d, owner's colour, at their tile, 005ac2e0).
    /// Objects are placed at their footprint centre (00c1c720: tile + the mean of the object's cell offsets).
    /// </summary>
    Image MinimapIconLayer(int floor, int border, int iw, int ih)
    {
        var layer = Image.CreateEmpty(IconLayerSize, IconLayerSize, false, Image.Format.Rgba8);
        var session = _screen.Session;
        var s = session.S;
        var map = session.Map;
        // 005ac8d0 (x87, the point truncated by the blit's FISTP): the save's transform with the HUD's size.
        Vector2I At(Vector2 p)
        {
            var (x, y) = H5.Rmg.RmgMinimap.ToLayer(p.X, p.Y, border, iw + 2 * border, ih + 2 * border, IconLayerSize);
            return new Vector2I(x, y);
        }
        int Colour(int player) => player < 0 ? 0 : AdvColors.ColourModelIndex(s.Players.Find(p => p.Index == player)?.Colour ?? "");
        var live = map.Objects.Where(o => o.Pos.Floor == floor && !(s.Objects.TryGetValue(o.Index, out var os) && os.Removed)).ToList();

        foreach (var o in live.Where(o => o.Kind == ObjectKind.Building && o.Shared.Type == "BUILDING_SUBTERRA_GATE" && !IsFlagged(o)))
            Blit(layer, "UnderworldExitEnter", At(Centre(o)));
        foreach (var o in live.Where(o => o.Shared.Type is "BUILDING_BIARA_CITADEL" or "BUILDING_DEMON_SOVEREIGN_CITADEL"))
            Blit(layer, "Town_1", At(Centre(o)));
        foreach (var o in live.Where(IsFlagged))
        {
            s.Objects.TryGetValue(o.Index, out var os);
            int owner = s.Town(o.Index)?.Owner ?? (os != null && os.Owner >= 0 ? os.Owner : o.Owner);
            string kind = o.Kind == ObjectKind.Town ? "Town_" : o.Kind is ObjectKind.Mine or ObjectKind.AbandonedMine ? "Mine_" : "Object_";
            Blit(layer, kind + Colour(owner), At(Centre(o)));
        }
        int me = session.Human.Index;
        foreach (var cv in s.Caravans)
            if (cv.Owner == me && cv.Pos.Floor == floor)
                Blit(layer, (cv.Stopped ? "Caravan_stopped_" : "Caravan_") + Colour(me), At(new Vector2(cv.Pos.X, cv.Pos.Y)));
        // The ships (world vf 0x84, the list 00865230 also reads): one without a hero aboard (vf 0 = 0) on this floor
        // (vf 0xac) as Object_%d, %d its IAdvMapFlagged colour (vf 0xc = 00cbca20: +0x20), at 00c1c720 — a ship has no
        // passable or blocked cells, so its tile.
        foreach (var b in s.Boats)
            if (b.HeroId < 0 && b.Pos.Floor == floor)
                Blit(layer, "Object_" + Colour(b.Owner ?? -1), At(new Vector2(b.Pos.X, b.Pos.Y)));
        foreach (var h in s.Heroes)
            if (h.Alive && !h.Garrisoned && h.Pos.Floor == floor)
                Blit(layer, "Hero_" + Colour(h.Owner), At(new Vector2(h.Pos.X, h.Pos.Y)));
        return layer;
    }

    /// <summary>
    /// Flagged map objects: the classes deriving from NWorld::IAdvMapFlagged (RTTI class hierarchies) — CAdvMapTown,
    /// CAdvMapMine, CAdvMapAbanMine, CAdvMapDwarvenWarren, CAdvMapGarrison, CAdvMapDwelling (CAdvMapArmyHolder /
    /// CAdvMapMineBase bases), CAdvMapBuildingFlagged — which the map loader 0041d360 makes only for the building types
    /// 0x1a BUILDING_LIGHTHOUSE and 0x26 BUILDING_DEN_OF_THIEVES (ctor 00bca960) — and CAdvMapShip (our boats are not map
    /// objects: <see cref="H5.Adventure.State.BoatState.Owner"/>, drawn by the boat layer and the minimap's ship pass). CAdvMapShipyard is not flagged.
    /// </summary>
    internal static bool IsFlagged(MapObject o) => o.Kind is ObjectKind.Town or ObjectKind.Mine or ObjectKind.AbandonedMine
        or ObjectKind.DwarvenWarren or ObjectKind.Garrison or ObjectKind.Dwelling
        || o.Kind == ObjectKind.Building && o.Shared.Type is "BUILDING_LIGHTHOUSE" or H5.Adventure.Engine.Adventure.DenOfThieves;

    /// <summary>00c1c720: the object's tile plus the mean of its blocked and active cell offsets (shared with the RMG save's minimap).</summary>
    static Vector2 Centre(MapObject o)
    {
        var (x, y) = H5.Rmg.RmgMinimap.Centre(o);
        return new Vector2(x, y);
    }

    /// <summary>00c1cae0: the icon centred on the point (top-left at point − size/2), pixels with alpha 0 skipped.</summary>
    static void Blit(Image layer, string icon, Vector2I at)
    {
        if (MinimapIconImage(icon) is not { } src) return;
        int w = src.GetWidth(), h = src.GetHeight();
        int x0 = at.X - w / 2, y0 = at.Y - h / 2;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int px = x0 + x, py = y0 + y;
            if (px < 0 || py < 0 || px >= IconLayerSize || py >= IconLayerSize) continue;
            var c = src.GetPixel(x, y);
            if (c.A8 != 0) layer.SetPixel(px, py, c);
        }
    }

    static Dictionary<string, string>? _iconPaths;
    static readonly Dictionary<string, Image?> _iconImages = new();

    static Image? MinimapIconImage(string name)
    {
        if (_iconImages.TryGetValue(name, out var cached)) return cached;
        if (_iconPaths == null)
        {
            _iconPaths = new();
            const string list = "UI/AdventureScreen-FPP-2/MinimapTextures.(WindowRelatedTextures).xdb";
            try
            {
                if (Game.Instance.Fs.Exists(list))
                    foreach (var item in Game.Instance.Xdb.Load(list).Root?.Element("textures")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
                        if ((string?)item.Element("TextureName") is { } n && (string?)item.Element("Texture")?.Attribute("href") is { Length: > 0 } h)
                            _iconPaths[n] = XdbRef.Parse(h, list).Path;
            }
            catch { /* no data: no icons */ }
        }
        Image? img = null;
        if (_iconPaths.TryGetValue(name, out var path) && Ui.UiResources.Instance.Texture(path)?.GetImage() is { } i)
        {
            img = (Image)i.Duplicate();
            if (img.IsCompressed()) img.Decompress();
            if (img.GetFormat() != Image.Format.Rgba8) img.Convert(Image.Format.Rgba8);
        }
        _iconImages[name] = img;
        return img;
    }

    /// <summary>
    /// The view frame (005ac480), redrawn when the camera changes: the screen's four corners (0, 0), (1024, 0),
    /// (1024, 768), (0, 768) are cast onto the plane of height 0, turned into minimap points (005ac8d0) and scaled by
    /// 1.25 (00e239bc) into a 215 × 215 buffer; 005ae010 joins each to the next and the last to the first with a line
    /// of 2 × 2 pixel dots ((x, y), (x − 1, y), (x − 1, y − 1), (x, y − 1), 005adfa0) in the colour 0xfffff5a2
    /// (00f349f4). Dots outside the buffer are left out, nothing follows the buffer's edge.
    /// </summary>
    sealed partial class MinimapOverlay(AdvHud hud) : TextureRect
    {
        const int Size215 = 0xd7;
        readonly int[] _last = new int[8];
        ImageTexture? _tex;

        public override void _Process(double delta)
        {
            var world = hud._screen.World;
            var cam = world.Camera;
            var map = hud._screen.Session.Map;
            var vp = GetViewport().GetVisibleRect().Size;
            var corners = new[] { Vector2.Zero, new Vector2(vp.X, 0), vp, new Vector2(0, vp.Y) };
            var pts = new int[8];
            int b = map.BorderSize;
            for (int i = 0; i < 4; i++)
            {
                var o = cam.ProjectRayOrigin(corners[i]);
                var d = cam.ProjectRayNormal(corners[i]);
                // A ray that does not come down to the plane: the exe takes a camera distance (camera record +0x18,
                // not traced); ours stops at the far plane.
                float t = Math.Abs(d.Y) < 1e-6f ? cam.Far : -o.Y / d.Y;
                if (t < 0 || t > cam.Far) t = cam.Far;
                var p = AdvWorld.WorldToMap(o + d * t);
                float mx = (p.X - b) * IconLayerSize / (map.TilesX - 2 * b);
                float my = IconLayerSize - (p.Y - b) * IconLayerSize / (map.TilesY - 2 * b);
                pts[i * 2] = (int)MathF.Round(mx * 1.25f, MidpointRounding.ToEven);
                pts[i * 2 + 1] = (int)MathF.Round(my * 1.25f, MidpointRounding.ToEven);
            }
            if (_tex != null && pts.AsSpan().SequenceEqual(_last)) return;
            pts.CopyTo(_last, 0);
            var px = new byte[Size215 * Size215 * 4];
            for (int i = 0; i < 4; i++)
            {
                int n = (i + 1) % 4;
                Line(px, pts[i * 2], pts[i * 2 + 1], pts[n * 2], pts[n * 2 + 1]);
            }
            var img = Image.CreateFromData(Size215, Size215, false, Image.Format.Rgba8, px);
            if (_tex == null) Texture = _tex = ImageTexture.CreateFromImage(img);
            else _tex.Update(img);
        }

        /// <summary>005ae010 with the stepper 005ac0b0: n = max(|dx|, |dy|) + 1; each step adds |dx| + 1 and |dy| + 1 to two sums and moves one pixel on an axis whose sum reaches n.</summary>
        static void Line(byte[] px, int x0, int y0, int x1, int y1)
        {
            int ax = Math.Abs(x1 - x0) + 1, ay = Math.Abs(y1 - y0) + 1, n = Math.Max(ax, ay);
            int sx = Math.Sign(x1 - x0), sy = Math.Sign(y1 - y0), ex = 0, ey = 0, x = x0, y = y0;
            Dot(px, x, y);
            while (x != x1 || y != y1)
            {
                ex += ax; if (n <= ex) { x += sx; ex -= n; }
                ey += ay; if (n <= ey) { y += sy; ey -= n; }
                Dot(px, x, y);
            }
        }

        static void Dot(byte[] px, int x, int y)
        {
            if (x < 0 || x >= Size215 || y < 0 || y >= Size215) return;
            Set(px, x, y);
            if (x > 0) Set(px, x - 1, y);
            if (x > 0 && y > 0) Set(px, x - 1, y - 1);
            if (y > 0) Set(px, x, y - 1);
        }

        static void Set(byte[] px, int x, int y)
        {
            int i = (y * Size215 + x) * 4;
            px[i] = 0xff; px[i + 1] = 0xf5; px[i + 2] = 0xa2; px[i + 3] = 0xff;
        }
    }
}
