using System.Text.Json.Nodes;
using Godot;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.AdvNet;
using H5Reborn.Adventure;
using H5Reborn.Render;
using H5Reborn.Ui;

namespace H5Reborn.AdvNet;

/// <summary>
/// Ghost Mode on a networked adventure map (client side). While another player takes their turn,
/// this player's ghosts (one from the start, more from soulstones) are drawn on the map with the ghost
/// class character, moved by clicking a tile, and walk to and touch an object or hero clicked at any distance: the
/// target decides the enchantment (hero → curse, neutral stack → possess, anything else → haunt);
/// the HUD's ghost buttons aim the ghost spells — the spell book dispels, GhostGuard (the jog dial's spot) guards —
/// and a click on a valid target walks the ghost there in that mode. The host's signs (GHOST_CURSE,
/// GHOST_CANT_HAUNT, GHOST_NOT_ENOUGH_ENERGY, …) fly over the target. The
/// stock GhostInfo screen (UI/GhostInfo) shows energy and skills; EnergyUP invests energy in a
/// skill, clicking a skill makes it the default upgrade. Tab selects the next ghost, G opens the
/// GhostInfo screen. The host validates and applies everything (src/H5.AdvNet GhostMode).
/// </summary>
public partial class GhostController : Node
{
    const string InfoScreen = "UI/GhostInfo.(WindowScreen).xdb";
    const string GenericCharacter = "Characters/Heroes/Ghost.(Character).xdb";

    readonly AdvNetGame _net;
    readonly Adventure.AdventureScreen _screen;
    readonly Dictionary<int, Character> _views = new();
    readonly GhostData _data;
    int _selected = -1;
    UiScreen? _info;
    JsonObject? _shown;

    public GhostController(AdvNetGame net, Adventure.AdventureScreen screen)
    {
        _net = net;
        _screen = screen;
        _data = GhostData.Load(Game.Instance.Fs, Game.Instance.Db.Stats);
        Name = "GhostController";
    }

    int Me => _net.Replica.MyPlayer;
    bool _minimapGhost;
    int _minimapRev = -1;

    /// <summary>The ghost movable's vf 0x48 = 00bc78d0 → its vf 0x44 = 00bc7bd0 (no route test, unlike a hero's 008dad60): not
    /// attacking (IGhost vf 0x48, +0x25) and energy left (IGhost vf 0x14 = 00ca12d0, +0xc, which vf 0x50 spends).</summary>
    static bool CanMove(JsonObject g) => !((bool?)g["attacking"] ?? false) && ((int?)g["energy"] ?? 0) > 0;
    JsonObject? Ghosts => _net.Replica.Ghosts;
    bool Active => Ghosts is { } g && (int?)g["activeFor"] is { } a && a >= 0 && a != Me && MyGhosts().Any();

    IEnumerable<JsonObject> AllGhosts() => Ghosts?["ghosts"]?.AsArray().Select(n => n!.AsObject()) ?? Enumerable.Empty<JsonObject>();
    IEnumerable<JsonObject> MyGhosts() => AllGhosts().Where(g => (int)g["owner"]! == Me);
    JsonObject? Selected => MyGhosts().FirstOrDefault(g => (int)g["ghost"]! == _selected) ?? MyGhosts().FirstOrDefault();

    public override void _Process(double delta)
    {
        if (!ReferenceEquals(_shown, Ghosts)) { _shown = Ghosts; Sync(); }
        _screen.Hud.SetGhostLook(Active);
        // 00608040: another own ghost than the selected one whose map object's vf 0x48 holds.
        _screen.Hud.GhostNextHero ??= () => Selected is { } sel && MyGhosts().Any(g => (int)g["ghost"]! != (int)sel["ghost"]! && CanMove(g));
        // 0058d9f0 in state 2: the selected ghost's route (+0x544) and vf 0x48. Ours: a ghost walks at the click, it keeps no
        // route, so MoveHero stays off (GAP: the ghost's route display).
        _screen.Hud.GhostMoveHero ??= () => false;
        // 004fbf80: in ghost mode (state 2) the screen's fog is the ghost layer (+0xc8), else the explored tiles (+0xbc).
        bool ghostFog = (bool?)Ghosts?["inGhostMode"] ?? false;
        if (ghostFog != (_screen.World.FogLayer != null))
            _screen.World.FogLayer = ghostFog ? f => _net.Replica.GhostFog is { } l && f < l.Count ? l[f] : null : null;
        // The minimap's explored layer is repainted when the shown fog map changes (005acbb0, its version +0x2c).
        int fogRev = (int?)Ghosts?["fogRev"] ?? 0;
        if (ghostFog != _minimapGhost || ghostFog && fogRev != _minimapRev)
        {
            _minimapGhost = ghostFog;
            _minimapRev = fogRev;
            _screen.Hud.UpdateMinimap();
        }
        if (!Active) _cast = 0;
        UpdateBanner();
    }

    // ---------------------------------------------------------------- EOTNotify banners (006082f0)

    const string BannerTexts = "UI/GhostInfo/EndOfTurnNotify.(WindowRelatedTexts).xdb";
    JsonObject? _countdownFrom;
    ulong _countdownEnd, _bannerAt;
    int _lastPhase;
    bool _beginShown;

    /// <summary>
    /// The HUD's EOTNotify window (UI/GhostInfo/EndOfTurnNotify), every frame from 006082f0 with the Ghost Mode option on.
    /// With the end-of-turn countdown running, 0060dcf0(remaining, ghost, phase, total): ENEMY_GHOST_TURN for the player not in
    /// ghost mode, MY_GHOST_TURN for a ghost with fewer than 2 phases, else GHOST_TURN_END_PHASE. Without it, phase / total
    /// (world vf 0x1d0 = 0098e690): a new phase (≠ +0xd8) shows GHOST_TURN_BEGIN (total &lt; 2) or GHOST_TURN_BEGIN_PHASE
    /// (0060dde0, phase &gt; 0 only), the same phase hides it after 5000 ms (0060de90), and 0060ddb0 hides any other banner.
    /// </summary>
    void UpdateBanner()
    {
        if (_screen.Hud.Screen.Find("EOTNotify") is not { } win || Ghosts is not { } gs) return;
        ulong now = Time.GetTicksMsec();
        if (!ReferenceEquals(_countdownFrom, gs))
        {
            _countdownFrom = gs;
            int left = (int?)gs["countdownMs"] ?? 0;
            _countdownEnd = left > 0 ? now + (ulong)left : 0;
        }
        int phase = (int?)gs["phase"] ?? 0, phases = (int?)gs["phases"] ?? 0;
        if (_countdownEnd > now)
        {
            string key = phases == 0 ? "ENEMY_GHOST_TURN" : phases < 2 ? "MY_GHOST_TURN" : "GHOST_TURN_END_PHASE";
            ShowBanner(win, key, phase, phases, (int)(_countdownEnd - now));
            _beginShown = false;
            return;
        }
        if (phase != _lastPhase)
        {
            _lastPhase = phase;
            if (phase > 0)
            {
                if (phases < 2) ShowBanner(win, "GHOST_TURN_BEGIN", 1, 1, 0);
                else ShowBanner(win, "GHOST_TURN_BEGIN_PHASE", phase, phases, 0);
                _beginShown = true;
                _bannerAt = now;
                return;
            }
        }
        if (_beginShown && now - _bannerAt < 5000) return;
        _beginShown = false;
        win.Visible = false;
    }

    static void ShowBanner(UiNode win, string key, int phase, int phases, int ms)
    {
        win.SetText(UiGameRoot.RelatedTextAt(BannerTexts, key) ?? key);
        win.SetValue("current_phase", phase.ToString());
        win.SetValue("total_phases", phases.ToString());
        win.SetValue("time", BannerSeconds(ms).ToString());
        win.Visible = true;
    }

    /// <summary>The &lt;value=time&gt; of the remaining milliseconds (0060dbb0: ms / 1000, unsigned, truncated).</summary>
    static int BannerSeconds(int ms) => ms / 1000;

    /// <summary>Places ghost characters for every visible ghost and refreshes the info screen.</summary>
    void Sync()
    {
        var seen = new HashSet<int>();
        foreach (var g in AllGhosts())
        {
            int id = (int)g["ghost"]!;
            seen.Add(id);
            if (!_views.TryGetValue(id, out var view))
            {
                view = BuildGhost((string?)g["class"]);
                _screen.World.AddChild(view);
                _views[id] = view;
            }
            var tile = new Tile((int)g["x"]!, (int)g["y"]!, (int)g["floor"]!);
            var target = _screen.World.TileCenter(tile);
            if (view.Position.DistanceTo(target) > 0.01f && view.Has("move"))
            {
                view.LookAt(new Vector3(target.X, view.Position.Y, target.Z), Vector3.Up, useModelFront: true);
                view.Play("move", loop: true);
                var tw = view.CreateTween();
                tw.TweenProperty(view, "position", target, Math.Clamp(view.Position.DistanceTo(target) / 8f, 0.15f, 2f));
                tw.TweenCallback(Callable.From(() => view.Play("idle00", loop: true)));
            }
            else view.Position = target;
            view.Visible = Active || (int)g["owner"]! != Me;
        }
        foreach (var gone in _views.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _views[gone].QueueFree();
            _views.Remove(gone);
        }
        if (_info != null) FillInfo();
        FlySigns();
    }

    int _signSeen;

    /// <summary>The host's flying signs for this player (009c90b0 from 0044ed60 / 00a82c40), each once.</summary>
    void FlySigns()
    {
        foreach (var n in Ghosts?["signs"]?.AsArray() ?? new JsonArray())
        {
            if (n is not JsonObject s || (int)s["seq"]! <= _signSeen) continue;
            _signSeen = (int)s["seq"]!;
            var tile = new Tile((int)s["x"]!, (int)s["y"]!, (int)s["floor"]!);
            _screen.FlyTextAt(_screen.World.TileCenter(tile), Adventure.AdvTexts.Rpg((string)s["key"]!), reserveMs: 0);
        }
    }

    Character BuildGhost(string? classId)
    {
        var path = _data.Classes.Find(c => c.Id == classId)?.Character;
        Character view;
        try { view = CharacterBuilder.Build(string.IsNullOrEmpty(path) ? GenericCharacter : path, adventureMap: true); }
        catch (Exception) { view = CharacterBuilder.Build(GenericCharacter, adventureMap: true); }
        DrawOverGroundLayers(view);
        return view;
    }

    /// <summary>
    /// The ghost's only material (Characters/Heroes/Ghost-lambert2: AM_TRANSPARENT, L_SELFILLUM) blends without writing
    /// depth, so the ground's overlay layers (AM_OVERLAY, render priority 1: roads, decals, the summon circle) were drawn
    /// over it and only its parts above bare terrain showed. Its blended surfaces go after those layers.
    /// </summary>
    static void DrawOverGroundLayers(Node n)
    {
        if (n is MeshInstance3D mi && mi.Mesh != null)
            for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++)
                if ((mi.GetSurfaceOverrideMaterial(i) ?? mi.Mesh.SurfaceGetMaterial(i)) is { } m && m.RenderPriority < 2)
                {
                    var copy = (Material)m.Duplicate();
                    copy.RenderPriority = 2;
                    mi.SetSurfaceOverrideMaterial(i, copy);
                }
        foreach (var c in n.GetChildren()) DrawOverGroundLayers(c);
    }

    public const int SpellDispel = 0xF2, SpellGuard = 0xF3;
    /// <summary>The aimed ghost spell (screen +0x5c / +0x60, state 5), 0 when not targeting; one click uses it up (00604c90).</summary>
    int _cast;
    public int Casting => _cast;
    /// <summary>00603980: the end-of-turn countdown (world vf 0x1c8) blocks both ghost buttons.</summary>
    bool Blocked => ((int?)Ghosts?["countdownMs"] ?? 0) > 0;

    /// <summary>00604f80 {target 0, spell}: the active ghost aims SPELL_GHOST_DISPELL (0xF2) or SPELL_GHOST_GUARD (0xF3).</summary>
    public void BeginCast(int spell)
    {
        if (!Active || Blocked || Selected == null) return;
        _cast = spell;
    }

    /// <summary>00604e20: the targeting ends.</summary>
    public void CancelCast() => _cast = 0;

    public override void _UnhandledInput(InputEvent e)
    {
        if (!Active) { _cast = 0; return; }
        switch (e)
        {
            case InputEventKey { Pressed: true, Keycode: Key.Tab }:
                CycleGhost();
                GetViewport().SetInputAsHandled();
                break;
            case InputEventKey { Pressed: true, Keycode: Key.G }:
                ToggleInfo();
                GetViewport().SetInputAsHandled();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mb when _info == null:
                if (_screen.World.TileAtRay(_screen.World.Camera.ProjectRayOrigin(mb.Position), _screen.World.Camera.ProjectRayNormal(mb.Position)) is { } tile)
                {
                    Click(mb.Position, tile);
                    GetViewport().SetInputAsHandled();
                }
                break;
        }
    }

    /// <summary>The hero or object picked under the mouse (the hero pick 005913b0), or null.</summary>
    (bool Hero, int Id)? TargetAt(Vector2 mouse, Tile tile)
    {
        var (obj, hero) = _screen.PickFull(mouse, tile);
        if (hero is { Alive: true }) return (true, hero.Id);
        if (obj != null) return (false, obj.Index);
        return null;
    }

    JsonObject? Effect((bool Hero, int Id) t) =>
        Ghosts?["effects"]?.AsArray().Select(n => n!.AsObject()).FirstOrDefault(e => (int?)e[t.Hero ? "hero" : "object"] == t.Id);

    /// <summary>0044d4a0: 0xF2 needs an enemy active enchanter on the target (vf 0x10), 0xF3 the ghost not guarding it yet (vf 0xc).</summary>
    bool CastValid(int spell, (bool Hero, int Id) t, int ghost)
    {
        var e = Effect(t);
        return spell == SpellDispel ? ((int?)e?["enemyEnchanters"] ?? 0) > 0
            : !(e?["guards"]?.AsArray().Any(n => (int)n! == ghost) ?? false);
    }

    /// <summary>
    /// The cursor in ghost mode. Aiming (state 5, 00600e70): CURSOR_CAST on a valid target (action 9), else CURSOR_CANT_CAST
    /// (action 8). Otherwise 005ffe90: action 7 (ATTACK_RED family) on a target whose enchant interface vf 8 (0044d890: an enemy
    /// active guard) holds for the ghost's owner, else 5 (the USE family); 4 (CANT_CAST) outside the map.
    /// </summary>
    public void UpdateCursor(Vector2 mouse, Tile? tile)
    {
        if (tile is not { } t) { AdvCursors.Set(AdvCursor.CantGo); return; }
        var target = TargetAt(mouse, t);
        if (_cast != 0)
        {
            AdvCursors.Set(target is { } c && Selected is { } g && CastValid(_cast, c, (int)g["ghost"]!) ? AdvCursor.Cast : AdvCursor.CantGo);
            return;
        }
        bool guarded = target is { } tg && ((int?)Effect(tg)?["enemyGuards"] ?? 0) > 0;
        AdvCursors.Set(guarded ? AdvCursor.Attack : AdvCursor.Use, 1, red: guarded);
    }

    /// <summary>
    /// A click: aiming → on a valid target CGhostCastSpell (00601820; execute 004282e0 sets the ghost's mode and walks it
    /// there), an invalid one does nothing and the aim stays; otherwise a picked hero / object at any distance is walked to and
    /// touched on arrival (the hero walk commands from 006007f0), any other tile is walked to.
    /// </summary>
    void Click(Vector2 mouse, Tile tile)
    {
        if (Selected is not { } g) return;
        int id = (int)g["ghost"]!;
        var target = TargetAt(mouse, tile);
        if (_cast != 0)
        {
            if (target is not { } c || !CastValid(_cast, c, id)) return;
            _net.Ghost(AdvNetCommands.GhostTouch(id, _cast == SpellDispel ? "dispel" : "guard", c.Id, c.Hero));
            _cast = 0;
            return;
        }
        if (target is { } t) _net.Ghost(AdvNetCommands.GhostTouch(id, "touch", t.Id, t.Hero));
        else _net.Ghost(AdvNetCommands.GhostMove(id, tile.X, tile.Y, tile.Floor));
    }

    /// <summary>Test hook: moves the selected ghost by an offset (a move command, never a touch).</summary>
    public void DevMove(int dx, int dy)
    {
        if (Selected is { } g) _net.Ghost(AdvNetCommands.GhostMove((int)g["ghost"]!, (int)g["x"]! + dx, (int)g["y"]! + dy, (int)g["floor"]!));
    }

    /// <summary>Test hook: the selected ghost touches an adjacent hero of this player (refused by the host: own team).</summary>
    public void DevTouchOwnHero()
    {
        if (Selected is not { } g) return;
        var at = new Tile((int)g["x"]!, (int)g["y"]!, (int)g["floor"]!);
        if (_net.Replica.View.Heroes.FirstOrDefault(h => h.Alive && h.Owner == Me && h.Pos.Floor == at.Floor
                && Math.Abs(h.Pos.X - at.X) <= 1 && Math.Abs(h.Pos.Y - at.Y) <= 1 && h.Pos != at) is { } hero)
            ClickTile(hero.Pos);
    }

    H5.Adventure.State.HeroState? EnemyHero() => _net.Replica.View.Heroes.FirstOrDefault(h => h.Alive && h.Owner != Me && !h.Garrisoned);

    /// <summary>
    /// Test hook's target: a visible enemy hero, else the nearest explored non-static object 3+ cells from the selected ghost
    /// (a monster or a mine / dwelling: possess / haunt), as (hero, id, tile).
    /// </summary>
    (bool Hero, int Id, Tile Pos)? DevTarget()
    {
        if (EnemyHero() is { } h && _screen.World.IsExplored(h.Pos)) return (true, h.Id, h.Pos);
        if (Selected is not { } g) return null;
        var at = new Tile((int)g["x"]!, (int)g["y"]!, (int)g["floor"]!);
        int Dist(Tile t) => Math.Max(Math.Abs(t.X - at.X), Math.Abs(t.Y - at.Y));
        var objs = _screen.Session.Map.Objects;
        var best = Enumerable.Range(0, objs.Count)
            .Where(i => objs[i] is { } o && o.Pos.Floor == at.Floor && o.Kind is ObjectKind.Monster or ObjectKind.Mine or ObjectKind.Dwelling
                && _screen.World.IsExplored(o.Pos) && Dist(o.Pos) >= 3)
            .OrderBy(i => Dist(objs[i].Pos)).ThenBy(i => i).Select(i => (int?)i).FirstOrDefault();
        return best is { } b ? (false, b, objs[b].Pos) : null;
    }

    /// <summary>Test hook: centres the camera on the test target.</summary>
    public void DevCenterOnTarget() { if (DevTarget() is { } t) _screen.World.Camera.CenterOn(t.Pos); }

    /// <summary>Test hook: centres the camera on the selected ghost.</summary>
    public void DevCenterOnGhost() { if (Selected is { } g) _screen.World.Camera.CenterOn(new Tile((int)g["x"]!, (int)g["y"]!, (int)g["floor"]!)); }

    /// <summary>Test hook: the screen position of the test target's tile.</summary>
    public Vector2? DevTargetScreenPos() => DevTarget() is { } t ? _screen.World.Camera.UnprojectPosition(_screen.World.TileCenter(t.Pos)) : null;

    /// <summary>Test hook: a plain click's touch on the test target at any distance (walk + touch on arrival).</summary>
    public string DevFarTouch()
    {
        if (Selected is not { } g || DevTarget() is not { } t) return "no target";
        _net.Ghost(AdvNetCommands.GhostTouch((int)g["ghost"]!, "touch", t.Id, t.Hero));
        return $"{(t.Hero ? "hero" : "object")} {t.Id} at {t.Pos}";
    }

    /// <summary>Test hook: opens/closes the GhostInfo screen.</summary>
    public void DevToggleInfo() => ToggleInfo();

    public bool IsActive => Active;

    void CycleGhost()
    {
        var mine = MyGhosts().Select(g => (int)g["ghost"]!).ToList();
        if (mine.Count == 0) return;
        int i = mine.IndexOf(_selected);
        _selected = mine[(i + 1) % mine.Count];
        if (Selected is { } g) _screen.World.Camera.CenterOn(new Tile((int)g["x"]!, (int)g["y"]!, (int)g["floor"]!));
    }

    void ClickTile(Tile tile)
    {
        if (Selected is not { } g) return;
        int id = (int)g["ghost"]!;
        if (_net.Replica.View.Heroes.FirstOrDefault(h => h.Alive && h.Pos == tile) is { } h) _net.Ghost(AdvNetCommands.GhostTouch(id, "touch", h.Id, hero: true));
        else _net.Ghost(AdvNetCommands.GhostMove(id, tile.X, tile.Y, tile.Floor));
    }

    // ---------------------------------------------------------------- GhostInfo screen

    void ToggleInfo()
    {
        if (_info != null) { _info.QueueFree(); _info = null; return; }
        _info = new UiScreen(InfoScreen);
        _screen.DialogLayer.AddChild(_info);
        for (int i = 0; i < GhostSkills.All.Length; i++)
        {
            var skill = GhostSkills.All[i];
            var block = _info.Find($"Info/Skill_{i / 2 + 1}_{i % 2}");
            if (block == null) continue;
            if (block.FindChild("EnergyUP", true, false) is UiNode up)
                up.Clicked += _ => Upgrade(skill);
            if (block.FindChild("desc_win", true, false) is Control desc)
                desc.GuiInput += ev =>
                {
                    if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && Selected is { } g)
                        _net.Ghost(new JsonObject { ["$t"] = "ghost", ["action"] = "default", ["ghost"] = (int)g["ghost"]!, ["skill"] = skill });
                };
        }
        _info.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }) ToggleInfo();
        };
        FillInfo();
    }

    /// <summary>Shows a scaling-texture bar filled to <paramref name="f"/> (horizontal scale from the left edge).</summary>
    static void SetFill(Control bar, float f)
    {
        bar.PivotOffset = Vector2.Zero;
        bar.Scale = new Vector2(Math.Max(0.001f, f), 1);
    }

    void Upgrade(string skill)
    {
        if (Selected is not { } g) return;
        _net.Ghost(AdvNetCommands.GhostUpgrade((int)g["ghost"]!, skill));
    }

    void FillInfo()
    {
        if (_info == null || Selected is not { } g) return;
        var cls = _data.Classes.Find(c => c.Id == (string?)g["class"]);
        int energy = (int?)g["energy"] ?? 0;
        int max = (int?)Ghosts?["maxLevel"] ?? _data.MaxSkillLevel;
        _info.Find("Info/HeroHeader")?.SetValue("HeroName", cls?.Name ?? "");
        _info.Find("Info/HeroStats")?.SetValue("", energy.ToString());
        if (_info.Find("Info/Energy") is { } bar)
            SetFill(bar, Math.Clamp(energy / (float)Math.Max(1, (int?)g["revived"] ?? 1), 0f, 1f));   // 00ca1790: the bar maximum +0x2c = the revive amount
        string def = (string?)g["default"] ?? "";
        for (int i = 0; i < GhostSkills.All.Length; i++)
        {
            var skill = GhostSkills.All[i];
            var block = _info.Find($"Info/Skill_{i / 2 + 1}_{i % 2}");
            if (block == null) continue;
            int level = (int?)g["levels"]?[skill] ?? 1, exp = (int?)g["experience"]?[skill] ?? 0;
            int lo = GhostRules.ExperienceFor(_data, level), hi = GhostRules.ExperienceFor(_data, Math.Min(max, level + 1));
            var name = _data.Skills.Find(sd => sd.Id == skill)?.Name ?? skill;
            if (block.FindChild("Desc", true, false) is UiNode desc) { desc.SetValue("Desc", name); desc.SetValue("Level", level.ToString()); }
            if (block.FindChild("Bar", true, false) is UiNode b) SetFill(b, hi > lo ? Math.Clamp((exp - lo) / (float)(hi - lo), 0f, 1f) : 1f);
            if (block.FindChild("selection", true, false) is Control sel) sel.Visible = skill == def;
            if (block.FindChild("EnergyDOWN", true, false) is Control down) down.Visible = false;
        }
    }
}
