using Godot;
using H5.Assets.Model;
using H5.Combat;
using H5Reborn.Arena;
using H5Reborn.Render;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The combat screen: an original arena with animated units, the stock combat HUD
/// (UI/CombatScreen-Heavy), mouse input with the original cursors and cell
/// highlights, and sequential playback of authoritative battle events. Works for
/// local vs-AI duels and networked duels through <see cref="CombatSession"/>.
/// </summary>
public partial class CombatScreen : Control
{
    /// <summary>Set before opening: when true, local AI also plays the local sides (automated tests).</summary>
    public static bool Autoplay;
    /// <summary>Optional: quit the application once the results are shown (automated tests).</summary>
    public static bool QuitWhenDone;

    public CombatSession Session { get; }
    public ArenaScene Arena { get; private set; } = null!;
    public CombatHud Hud { get; private set; } = null!;
    CombatCamera _camera = null!;
    CinematicCameras _cine = null!;
    SiegeView? _siege;

    readonly Dictionary<int, UnitView> _units = new();
    readonly Dictionary<int, Node3D> _heroes = new();
    /// <summary>Per hero side: town, HeroCharacterArenaMelee path, CombatVisual path (AdvMapHeroShared).</summary>
    readonly Dictionary<int, (string Town, string? MeleePath, string? VisualPath)> _heroInfo = new();
    readonly Dictionary<int, Character> _heroStrike = new();
    Control _plaqueLayer = null!;
    FlyingSigns _signs = null!;
    readonly Queue<BattleEvent> _queue = new();
    bool _playing;
    double _attackRemainderUntil;
    // The human side's auto-combat: the options-screen check box combat_ai_use_magic_for_human (GameCombatAutocombatMagic in
    // UI/uiconsts.(UIGameConstsH5).xdb, default 0) feeds the mana limit FUN_00a2f280 (exe: CSetArmyAutocombatOptions 00580600).
    readonly IBattleAI _autoAi = new H5.Combat.AI.OriginalBattleAI { UseMagicForHuman = H5Reborn.Options.OptionsStore.GetBool("combat_ai_use_magic_for_human") };
    InputMode _mode = InputMode.Normal;
    SpellOption? _pendingSpell;
    AbilityOption? _pendingAbility;
    /// <summary>Teleport's picked stack (screen +0x38c): set by the first click, the second aims the destination.</summary>
    int? _teleportUnit;
    int? _deploySelected;
    bool _resultsShown;
    /// <summary>The battle's playback has finished and the results window is up.</summary>
    internal bool ResultsShown => _resultsShown;

    enum InputMode { Normal, Spell, Ability }

    public CombatScreen(CombatSession session)
    {
        Session = session;
        Name = "CombatScreen";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public static void Open(CombatSession session)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        tree.CurrentScene?.QueueFree();
        // Combat init (00af6fe0 → 00c585d0): the battle's replay saver (not for a replay being watched).
        if (session is not ReplayCombatSession && !CombatReplays.HasReplay(session)) CombatReplays.Record(session);
        var screen = new CombatScreen(session);
        tree.Root.AddChild(screen);
        tree.CurrentScene = screen;
    }

    /// <summary>
    /// Browser build: the arena, the stacks, the heroes and the HUD are built over several frames (<see cref="BuildBudgetMs"/>
    /// of work per frame, one piece per step) behind a black cover instead of in one frame that held the page for seconds
    /// (no sound, no picture). Nothing of the battle runs until the screen is complete (input, playback, the session's
    /// ticks and the AI wait), so the battle is the same. The desktop builds it in one step as before.
    /// </summary>
    public static bool Staged => OperatingSystem.IsBrowser();
    const double BuildBudgetMs = 40;
    IEnumerator<int>? _build;
    CanvasLayer? _cover;
    int _coverFrames;

    /// <summary>True once the whole screen is built (at once in <see cref="_Ready"/> when not <see cref="Staged"/>).</summary>
    public bool IsBuilt => _build == null;

    public override void _Ready()
    {
        // Like the front end, the original HUD is laid out in real pixels.
        H5Reborn.Settings.VideoSettings.ApplyScaling();
        Audio.CombatAudio.Attach(this);
        _build = Build().GetEnumerator();
        if (!Staged) { StepBuild(double.PositiveInfinity); return; }
        _cover = new CanvasLayer { Name = "LoadingCover", Layer = 128 };
        _cover.AddChild(new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Stop });
        AddChild(_cover);
        Dev.LoadTrace.Begin("combat screen");
    }

    void StepBuild(double budgetMs)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (_build != null && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < budgetMs)
        {
            if (_build.MoveNext())
            {
                // 1: something with new materials was added; the frame ends so they are compiled with few others.
                if (_build.Current == 1 && Staged) break;
                continue;
            }
            _build.Dispose();
            _build = null;
        }
    }

    /// <summary>The build: yields 0 between pieces, 1 after a piece drawn with new materials (see <see cref="StepBuild"/>).</summary>
    IEnumerable<int> Build()
    {
        // The authoritative battle state names its arena (engine-picked, seeded); older states
        // without one fall back to the duel rule below.
        var stateArena = Session.Battle.State.Arena;
        var st = Session.Battle.State;
        ArenaDefinition definition;
        if (st.Siege is { } siege && Game.Instance.Db.SiegeLayout(siege.Town, siege.Arena) is { } layout)
            definition = ArenaDefinition.FromScenery(siege.Scenery ?? layout.Scenery!, layout.MountX, layout.MountY, st.Width, st.Height);
        else
            definition = CombatLauncher.ArenaOverride is { } devArena ? ArenaDefinition.Load(devArena) : !string.IsNullOrEmpty(stateArena) ? ArenaDefinition.Load(stateArena) : ArenaDefinition.Load(PickArena(Session.Seed));
        GD.Print($"[H5] combat arena: {definition.ScenePath} mount ({definition.MountX},{definition.MountY})");
        // Staged (browser): the pak entries of the stacks' and heroes' characters are read in the background while the
        // arena is built (H5.Core.IO.RandomAccessSources.ReadAhead; the bytes are the same either way).
        if (Staged && H5.Core.IO.RandomAccessSources.ReadAhead != null) HintCharacterReads();
        if (Staged)
        {
            // The lighting's global shader parameters exist before the first material is drawn (frames come while building).
            H5Lighting.EnsureRegistered();
            var (arena, steps) = ArenaScene.CreateStaged(definition);
            Arena = arena;
            AddChild(Arena);
            foreach (var step in steps) yield return step;
        }
        else
        {
            Arena = ArenaScene.Create(definition);
            AddChild(Arena);
        }
        Dev.LoadTrace.Mark("combat arena");
        yield return 0;
        PlaceObstacles();
        Dev.LoadTrace.Mark("combat obstacles");
        yield return 1;
        if (st.Siege != null) { _siege = new SiegeView(Arena, st); Arena.AddChild(_siege); }
        _camera = new CombatCamera(Arena);
        _cine = new CinematicCameras(_camera, definition.CamerasSet);
        ApplyPhaseCamera(st.Phase, instant: true);

        _plaqueLayer = new Control { Name = "Plaques", AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_plaqueLayer);
        _signs = new FlyingSigns();
        AddChild(_signs);
        _signs.Attach(Arena.Camera);

        foreach (var u in Session.Battle.State.Units)
            if (!u.IsObject && !IsTowerUnit(u) && (u.Alive || u.IsWarMachine))
            {
                var uv = AddUnitView(u);
                // A stack up in a dive (FX_DIVING) is off the field until it lands.
                if (u.HasEffect("FX_DIVING"))
                {
                    uv.Visible = false;
                    uv.UpdatePlaque();
                    foreach (var f in Session.Battle.State.Fields)
                        if (f.Kind is "BATTLE_DIVE" or "PACK_DIVE" && f.SourceUnit == u.Id) _diveFields[f.Id] = u.Id;
                }
                // A stack gating in (placement state 1) is off the field: only its gating mark shows.
                if (u.OffField) GatingIn(uv, u);
                yield return 1;
            }
        Dev.LoadTrace.Mark("combat stacks");
        for (int side = 0; side < 2; side++) { AddHeroView(side); yield return 1; }
        Dev.LoadTrace.Mark("combat heroes");

        if (Staged) H5.Core.IO.RandomAccessSources.ReadAheadDone?.Invoke();

        Hud = new CombatHud(this);
        Dev.LoadTrace.Mark("combat hud");
        AddChild(Hud);
        // Triple duel: one army switcher per side (TRIPLE_ROTATOR_LEFT / _RIGHT, 008272c0..0082738a).
        if (Session.Battle.IsTripleDuel)
            for (int side = 0; side < 2; side++) { var r = new TripleRotator(this, side); AddChild(r); _rotators.Add(r); }
        Hud.Log.AddLine(CombatLogText.StartCombat());

        foreach (var e in Session.Opening) _queue.Enqueue(e);
        RefreshAll();
        if (CombatLauncher.SkipTactics) CmdEndTactics();
        if (CombatLauncher.InfoUnit is int info && Session.Battle.State.Unit(info) is { } iu) Hud.ShowUnitInfo(iu);
        if (CombatLauncher.HudTooltip is { } ht)
            GetTree().CreateTimer(0.5).Timeout += () =>
            {
                if (Hud.Screen.Find(ht) is { } n && n.BuildTooltip() is { } tip)
                {
                    Hud.AddChild(tip);
                    tip.Position = n.GetGlobalRect().Position + new Vector2(0, -60);
                }
            };
        if (CombatLauncher.TacticsDemo is { } td) GetTree().CreateTimer(1.0).Timeout += () => RunTacticsDemo(td);
        if (CombatLauncher.RetreatDialogCost is { } rdc)
            GetTree().CreateTimer(1.0).Timeout += () => { _devRansom = rdc; RetreatDialog.Open(this, Hud); };
        if (CombatLauncher.TooltipUnit is { } tu && Session.Battle.State.Unit(tu.Unit) is { } tUnit)
            Callable.From(() =>
            {
                var at = Arena.Camera.UnprojectPosition(Arena.Grid.StackCenter(new Vector2I(tUnit.Pos.X, tUnit.Pos.Y), tUnit.Size));
                for (int i = 0; i < tu.Clicks; i++) ShowTooltip(tUnit, at);
            }).CallDeferred();
        if (CombatLauncher.FakeMouse != null)
        {
            _fakeCursor = new TextureRect { MouseFilter = MouseFilterEnum.Ignore, ZIndex = 100 };
            AddChild(_fakeCursor);
        }
        if (Staged) Dev.LoadTrace.Mark("combat screen built");
    }

    TextureRect? _fakeCursor;
    int _attackCount;

    /// <summary>Dev: scripted tactics army bar steps (--tactics-demo).</summary>
    void RunTacticsDemo(string steps)
    {
        int side = Hud.BarSide;
        Unit Stack(string n) => Session.Battle.TacticsStacks(side).ElementAt(int.Parse(n));
        foreach (var step in steps.Split(','))
        {
            var p = step.Split(':');
            switch (p[0])
            {
                case "reserve": Submit(new ReserveCmd(Stack(p[1]).Id) { Side = side }); break;
                case "split": Submit(new SplitStackCmd(Stack(p[1]).Id, int.Parse(p[2])) { Side = side }); break;
                case "dialog":
                    int slot = int.Parse(p[2]);
                    var tu = Hud.BarSlots[slot] is int t ? Session.Battle.State.Unit(t) : null;
                    TacticsSplitDialog.Open(this, Hud, Stack(p[1]), tu, side, slot);
                    break;
                case "start": CmdEndTactics(); break;
                case "auto": CmdAutoCombat(); break;   // press AutoCombat (in tactics: auto placement, then the end)
                case "pick":   // pick stack N up (as a click on it) to show the drag ghost under the (fake) mouse
                    _deploySelected = Stack(p[1]).Id;
                    _dragFrom = Stack(p[1]).Pos;
                    _lastHover = null;
                    break;
                case "remove":   // dev only: drop a stack from the army to free a bar slot
                    var gone = Stack(p[1]);
                    gone.Removed = true;
                    if (View(gone.Id) is { } gv) { gv.Visible = false; gv.UpdatePlaque(); }
                    Hud.FillPlacementBar();
                    break;
            }
        }
    }

    Vector2 MousePos => CombatLauncher.FakeMouse ?? GetViewport().GetMousePosition();

    void DrawFakeCursor(CombatCursor c)
    {
        if (_fakeCursor == null || CombatLauncher.FakeMouse is not { } p) return;
        if (CombatCursors.Texture(c) is { } cur)
        {
            _fakeCursor.Texture = cur.Tex;
            _fakeCursor.Position = p - cur.Hotspot;
            _fakeCursor.Size = cur.Tex.GetSize();
        }
    }

    /// <summary>
    /// Duel arenas: duels are fought on Maps/DuelMode/PresetMap, which is all grass, so the
    /// original draws from the grass entry of CombatArenaTypes (average size: Grass_Big_01,
    /// Grass_Big_02, Grass_Small_03). The choice is seeded so both network peers agree.
    /// </summary>
    static CombatArenaTable.Entry PickArena(ulong seed)
    {
        var all = CombatArenaTable.ForBattle(CombatArenaTable.TerrainGrass);
        return all[(int)(seed % (ulong)all.Count)];
    }

    // ---------------------------------------------------------------- scene setup

    void HintCharacterReads()
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? character)
        {
            if (character == null || !seen.Add(character) || !Game.Instance.Fs.Exists(character)) return;
            try { paths.AddRange(CharacterBuilder.CharacterReadAheadPaths(character)); }
            catch (Exception) { /* reported when built */ }
        }
        foreach (var u in Session.Battle.State.Units)
            if (!u.IsObject && !IsTowerUnit(u) && (u.Alive || u.IsWarMachine))
                try { Add(UnitView.CharacterPathOf(u.CreatureId, u.IsWarMachine)); } catch (Exception) { /* reported when built */ }
        for (int side = 0; side < 2; side++) Add(HeroCharacterPath(side));
        Game.Instance.Fs.HintReadAhead(paths);
    }

    string? HeroCharacterPath(int side)
    {
        var h = Session.Battle.State.Heroes[side];
        if (!h.Present || !Game.Instance.Heroes.TryGetValue(h.HeroId, out var def) || !Game.Instance.Fs.Exists(def.SourcePath)) return null;
        var r = H5.Core.Xdb.XdbRef.Parse((string?)Game.Instance.Xdb.Load(def.SourcePath).Root!.Element("HeroCharacterArena")?.Attribute("href"), def.SourcePath);
        return r.IsEmpty ? null : r.Path;
    }

    void PlaceObstacles()
    {
        var s = Session.Battle.State;
        var loader = new ModelLoader(Game.Instance.Xdb);
        // Through the arena's static-model cache: the CragTerrain ground copy under an obstacle's AM_OVERLAY mesh shows
        // the terrain (ArenaScene.GetMesh), not its own SubTerrain texture as an opaque square.
        MeshInstance3D? Instance(string modelPath)
        {
            if (!Game.Instance.Fs.Exists(modelPath) || Arena.GetMesh(loader, modelPath) is not { } e) return null;
            var mi = new MeshInstance3D { Mesh = e.Mesh };
            if (e.Crag != null)
                mi.AddChild(new MeshInstance3D { Name = "CragTerrain", Mesh = e.Crag, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
            return mi;
        }

        if (s.ObstaclePlacements.Count > 0)
        {
            // Original obstacle models placed by the engine's port of the stock generator: the
            // model origin sits on the anchor tile, turned by the placement's quarter turns.
            foreach (var p in s.ObstaclePlacements)
            {
                if (p.Model == null || Instance(p.Model) is not { } mi) continue;
                mi.Name = $"Obstacle_{p.Anchor.X}_{p.Anchor.Y}";
                mi.Position = Arena.Grid.CellCenter(new Vector2I(p.Anchor.X, p.Anchor.Y));
                mi.Rotation = new Vector3(0, p.Rotation * Mathf.Pi / 2, 0);
                Arena.AddChild(mi);
            }
            return;
        }

        // A siege's obstacle cells are its fortifications' blocked tiles (Siege.RebuildObstacles), drawn by SiegeView:
        // no rocks there (they piled up along the walls at every fortification level).
        if (s.Siege != null) return;
        // States without placements (fixed cell lists): show the original grass 1x1 rocks.
        var rocks = new[] { "Rock1x1_1", "Rock1x1_2", "Rock1x1_3", "Rock1x1_4" };
        foreach (var c in s.Obstacles)
        {
            var obstacle = $"ArenaObjects/_(ArenaObstacle)/GrassArena/{rocks[(c.X * 7 + c.Y * 13) % rocks.Length]}.xdb";
            if (!Game.Instance.Fs.Exists(obstacle)) continue;
            var r = H5.Core.Xdb.XdbRef.Parse((string?)Game.Instance.Xdb.Load(obstacle).Root!.Element("Model")?.Attribute("href"), obstacle);
            if (r.IsEmpty || Instance(r.Path) is not { } mi) continue;
            mi.Name = $"Obstacle_{c.X}_{c.Y}";
            mi.Position = Arena.Grid.CellCenter(new Vector2I(c.X, c.Y));
            mi.Rotation = new Vector3(0, (c.X * 3 + c.Y) * 0.7f, 0);
            Arena.AddChild(mi);
        }
    }

    /// <summary>Siege tower actors (CreatureId SIEGE_*) are drawn as the archer on their tower.</summary>
    static bool IsTowerUnit(Unit u) => u.CreatureId.StartsWith("SIEGE_", StringComparison.Ordinal);

    UnitView AddUnitView(Unit u)
    {
        var view = new UnitView(u);
        Arena.Units.AddChild(view);
        view.Build(Arena, _plaqueLayer);
        view.Idle();
        _units[u.Id] = view;
        return view;
    }

    void AddHeroView(int side)
    {
        var h = Session.Battle.State.Heroes[side];
        if (!h.Present) return;
        string? characterPath = null;
        if (Game.Instance.Heroes.TryGetValue(h.HeroId, out var def) && Game.Instance.Fs.Exists(def.SourcePath))
        {
            var root = Game.Instance.Xdb.Load(def.SourcePath).Root!;
            var r = H5.Core.Xdb.XdbRef.Parse((string?)root.Element("HeroCharacterArena")?.Attribute("href"), def.SourcePath);
            if (!r.IsEmpty) characterPath = r.Path;
            string? Ref(string el) => H5.Core.Xdb.XdbRef.Parse((string?)root.Element(el)?.Attribute("href"), def.SourcePath) is var x
                && !x.IsEmpty && Game.Instance.Fs.Exists(x.Path) ? x.Path : null;
            // Hero ctor 00bc2010: the strike's own visual (hero −0x64 of the 00bc1070 subobject) is built from the melee
            // character (hero vf 0x250) and, when that reference is empty (004f0dc0 == 0), from the arena character
            // (vf 0x248) — a second copy of the hero that is put on the strike point.
            _heroInfo[side] = (def.Town, Ref("HeroCharacterArenaMelee") ?? Ref("HeroCharacterArena"), Ref("CombatVisual"));
        }
        if (characterPath == null || !Game.Instance.Fs.Exists(characterPath)) return;
        try
        {
            var c = CharacterBuilder.Build(characterPath);
            c.Name = $"Hero{side}";
            // exe FUN_00c56b90: the hero stands at the mean of the world positions of two border cells (combat vf 0x6c)
            // behind its own army at the far rows — the attacker's at the left border, the defender's at the right
            // (BattleSetup.HeroCells), clear of the war machines (FUN_00c551f0). Both heroes are set up (FUN_00853e70).
            var (ca, cb) = BattleSetup.HeroCells(Session.Battle.State, side);
            var pos = (Arena.Grid.CellCenter(new Vector2I(ca.X, ca.Y)) + Arena.Grid.CellCenter(new Vector2I(cb.X, cb.Y))) * 0.5f;
            c.Position = pos;
            // The hero object is built with its side's facing (00c56b90: side vf 0x3c = 004ddf60, +π/2 for the side
            // whose vf 0xac is true, −π/2 for the other), the same angle the stacks start with — not turned to the field.
            c.Rotation = new Vector3(0, ArenaGrid.FacingYaw(side), 0);
            Arena.Units.AddChild(c);
            _heroes[side] = c;
            if (CharacterBuilder.AiGeometryOf(characterPath) is { } hull) _heroHulls[side] = hull; else _heroHulls.Remove(side);
            ReturnToIdleWhenDone(c);
        }
        catch (Exception e) { GD.PushWarning($"[H5] hero model {characterPath}: {e.Message}"); }
    }

    public UnitView? View(int id) => _units.GetValueOrDefault(id);

    /// <summary>
    /// A hero character goes back to its idle loop when a one-shot clip (rangeattack, cast, attack00, strike) ends, with
    /// the any→idle cross-fade of exe 0054d700 (combat_anim_blend). Without it the hero held the clip's last frame at its
    /// stand for the rest of the battle (user report 25); stacks get the same return from FinishAttack.
    /// </summary>
    static void ReturnToIdleWhenDone(Character c)
    {
        c.Player.AnimationFinished += _ =>
        {
            if (!IsInstanceValid(c) || !c.Has("idle00") || c.CurrentKind == "idle00") return;
            c.Play("idle00", true, UnitView.BlendSeconds(c.CurrentKind, "idle00"));
        };
    }

    // ---------------------------------------------------------------- frame loop

    /// <summary>Setvar combat_stir_animation_period (default 60000 ms, exe 00af7750).</summary>
    const double StirPeriod = 60.0;
    readonly Dictionary<int, double> _nextStir = new();

    /// <summary>Idle stacks occasionally play their "stir00" fidget, once per stir period each.</summary>
    void UpdateStirs()
    {
        double now = Now;
        foreach (var v in _units.Values)
        {
            if (!_nextStir.TryGetValue(v.UnitId, out var at))
            {
                // Stagger stacks deterministically over the period so they don't fidget in unison.
                _nextStir[v.UnitId] = now + StirPeriod * ((v.UnitId * 0.618034) % 1.0);
                continue;
            }
            if (now < at) continue;
            _nextStir[v.UnitId] = now + StirPeriod;
            if (!v.Dead && v.Has("stir00") && v.Character?.Player.CurrentAnimation.ToString().EndsWith("idle00") == true)
            {
                v.Play("stir00");
                v.Character.Player.AnimationFinished += OnStirDone;
                void OnStirDone(StringName _) { v.Character!.Player.AnimationFinished -= OnStirDone; v.Idle(); }
            }
        }
    }

    public override void _Process(double delta)
    {
        _gameTime += delta;
        if (_build != null) { StepBuild(BuildBudgetMs); return; }
        // The cover goes a few frames after the last piece, once the renderer has drawn the whole scene.
        if (_cover != null && ++_coverFrames >= 3) { _cover.QueueFree(); _cover = null; }
        AiThinking.Frame();
        _camera.Process(delta, GetViewport().GuiGetFocusOwner() is not LineEdit);
        _cine.Process(delta);
        foreach (var v in _units.Values) v.PositionPlaque(Arena.Camera);
        if (!_playing) UpdateStirs();
        if (_ghost != null || _deploySelected != null) UpdateDeployGhost();

        // The replay clock runs on real time (007ab040); the engine time scale is the replay speed.
        if (Session is ReplayCombatSession replay) replay.Frame(Engine.TimeScale > 0 ? delta / Engine.TimeScale : 0);
        if (!_playing)
        {
            if (_queue.Count > 0) { _ = RunPlayback(); return; }
            // The batch shown last is over: the replay saver's EndAction (00c56fc0).
            CombatReplays.Idle(Session);
            if (Session.TryDequeue(out var batch))
            {
                CombatReplays.Shown(Session, batch);
                foreach (var e in batch) _queue.Enqueue(e);
                _ = RunPlayback();
                return;
            }
            if (Session.Ended) { ShowResults(); return; }
            Session.Tick();
            if (Session.TryDequeue(out batch))
            {
                CombatReplays.Shown(Session, batch);
                foreach (var e in batch) _queue.Enqueue(e);
                _ = RunPlayback();
                return;
            }
            SyncAutoCombat();
            if (!Autoplay && CombatLauncher.AutoplayTurns == 0) _autoPlaced = null;
            if (Autoplay || CombatLauncher.AutoplayTurns > 0) AutoplayStep();
            else if (CombatLauncher.OpenSpellbook && !Session.Busy && MySideToAct() is int me)
            {
                if (Session.Battle.State.Phase == BattlePhase.Tactics) CmdEndTactics();
                else if (Session.Battle.GetLegalActions() is { IsHero: true }) { CombatLauncher.OpenSpellbook = false; Hud.ToggleSpellsPublic(); }
                else Session.Submit(_autoAi.Decide(Session.Battle, me) with { Side = me });
            }
            AimDevMouse();
            UpdateHover();
            Hud.UpdateCursorPrediction(MousePos);
        }
        Hud.SetDesync(Session.Desynced, Session.DesyncText);
    }

    /// <summary>
    /// Tells the battle when a local side's auto combat changes (exe FUN_0054b930: the screen's per-player byte that
    /// FUN_0053f400 reads), so the side's war machines and towers go to the combat AI while it is on.
    /// </summary>
    void SyncAutoCombat()
    {
        if (Session.Busy || Session.Ended) return;
        var st = Session.Battle.State;
        foreach (var side in Session.LocalSides)
            if (!st.AiControlled[side] && (st.AutoCombat?[side] ?? false) != Autoplay)
            {
                Session.Submit(new H5.Combat.AutoCombatCmd(Autoplay) { Side = side });
                return;
            }
    }

    void AutoplayStep()
    {
        var b = Session.Battle;
        if (Session.Busy || Session.Ended) return;
        if (b.State.Phase == BattlePhase.Tactics)
        {
            // Exe tactics update 00541620: for each local army whose player has auto combat on it sends
            // CAutoPlaceCreatures, whose execute (vf 0x1c = 004e0a00) re-runs the army's auto placement (army vf 0x44(0)
            // = 004d95b0 → 0085a190, as autoplace_army) and ends its tactics (vf 0xd0 = 004d9400), while the army is
            // still deploying (vf 0xbc, +0x64). Ours: the auto placement, then the end, one command each.
            foreach (var side in Session.TacticsSides)
            {
                if (b.State.TacticsDone[side]) continue;
                if (_autoPlaced != side) { _autoPlaced = side; Session.Submit(new AutoplaceCmd { Side = side }); return; }
                Session.Submit(new EndTacticsCmd { Side = side });
                return;
            }
            return;
        }
        if (b.SideToAct is int s && Session.LocalSides.Contains(s))
        {
            // Auto-combat hands the side to the AI controller (exe 0054b930 → 0054b650), whose command goes
            // through the normal command path once the previous one has played. The AI thinks on a copy off the
            // render thread, or in steps over several frames in the browser (AiThinking), so the animations around
            // the decision do not freeze and jump.
            if (CombatLauncher.ForceCast is { } force && _autoDecision is null && ForcedCast(b, s, force) is { } fc)
            {
                CombatLauncher.ForceCast = null;
                Session.Submit(fc);
                return;
            }
            if (AiThinking.Poll(ref _autoDecision, b, s, _autoAi, "auto-combat AI") is not { } cmd) return;
            Session.Submit(cmd);
            if (!Autoplay && CombatLauncher.AutoplayTurns > 0) CombatLauncher.AutoplayTurns--;
        }
    }

    /// <summary>`--force-cast`: the spell cast at its strongest legal target, when the side's hero may cast it now.</summary>
    static BattleCommand? ForcedCast(Battle b, int side, string spell)
    {
        if (b.GetLegalActions() is not { IsHero: true } la || la.Spells.FirstOrDefault(p => p.Spell == spell) is not { } sp) return null;
        var s = b.State;
        double value(Unit u) => (double)u.Count * u.Power;
        return sp.Targeting switch
        {
            Battle.SpellTargeting.None => new CastSpellCmd(la.Actor, sp.Spell) { Side = side, Wand = sp.Wand },
            Battle.SpellTargeting.Cell => s.Living.Where(u => b.Controller(u) != side && !u.IsObject).OrderByDescending(value).FirstOrDefault() is { } t
                ? new CastSpellCmd(la.Actor, sp.Spell, null, t.Pos) { Side = side, Wand = sp.Wand } : null,
            _ => sp.Targets.Select(s.Unit).Where(u => u!.Alive).OrderByDescending(u => value(u!)).FirstOrDefault() is { } t
                ? new CastSpellCmd(la.Actor, sp.Spell, t.Id) { Side = side, Wand = sp.Wand } : null,
        };
    }

    /// <summary>The side whose tactics auto combat last auto-placed (AutoplayStep), so its end follows next.</summary>
    int? _autoPlaced;

    /// <summary>The auto-combat decision being worked out, if any.</summary>
    PendingDecision? _autoDecision;

    /// <summary>Dev aid (`--hover-target`): aims the simulated mouse at a legal target on our turn.</summary>
    void AimDevMouse()
    {
        if (CombatLauncher.HoverTarget is not { } kind || MySideToAct() is null || CombatLauncher.AutoplayTurns > 0) return;
        if (kind == "wall")
        {
            // "wall": the mouse on the upper part of each standing siege building's collision hull; logs what is picked there.
            CombatLauncher.HoverTarget = null;
            if (_siege == null) return;
            foreach (var (building, wallHull, pos) in _siege.PickHulls())
            {
                var vs = wallHull.Parts.SelectMany(q => q.Vertices).ToList();
                if (vs.Count == 0 || building.Blocked.Count == 0) continue;
                float top = vs.Max(v => v.Z);
                var hi = vs.Where(v => v.Z > top - 0.3f).ToList();
                var m = Arena.Camera.UnprojectPosition(pos + new Vector3(hi.Average(v => v.X), top * 0.9f, -hi.Average(v => v.Y)));
                if (building.Type == "WALL" || CombatLauncher.FakeMouse == null) CombatLauncher.FakeMouse = m;
                GD.Print($"[H5] hover-wall {building.Type} {building.Id} cells {string.Join(" ", building.Blocked)} hull top {top:0.00}: pick cell {PickCell(m)}, terrain cell {Arena.CellAtScreen(m, bordered: true)}");
            }
            _lastHover = null;
            return;
        }
        var la = Session.Battle.GetLegalActions();
        if (la == null) return;
        int? id;
        if (kind.StartsWith("spellok:")) kind = "spell:" + kind[8..] + ":ok";
        if (kind.StartsWith("teleport:"))
        {
            // "teleport:pick|aim|cast[:DX,DY]": on the hero's turn arm Teleport and hover its first own stack (pick); aim also
            // picks it and hovers the cell DX, DY from its anchor; cast also clicks there after 1 s.
            if (!la.IsHero) { if (!Session.Busy && !_playing) Session.Submit(new DefendCmd(la.Actor) { Side = la.Side }); return; }
            var tp = kind.Split(':');
            CombatLauncher.HoverTarget = null;
            if (la.Spells.Find(o => o.Spell == "SPELL_TELEPORT") is not { } topt
                || topt.Targets.Select(t => Session.Battle.State.Unit(t)).FirstOrDefault(u => u is { IsWarMachine: false } && u.Side == la.Side) is not { } mine)
            {
                GD.Print($"[H5] hover-target: Teleport not castable; spells: {string.Join(", ", la.Spells.Select(o => o.Spell))}");
                return;
            }
            ChooseSpell(topt);
            if (_fakeCursor == null) { _fakeCursor = new TextureRect { MouseFilter = MouseFilterEnum.Ignore, ZIndex = 100 }; AddChild(_fakeCursor); }
            var anchor = new Vector2I(mine.Pos.X + mine.Size - 1, mine.Pos.Y + mine.Size - 1);
            if (tp[1] == "pick")
            {
                CombatLauncher.FakeMouse = Arena.Camera.UnprojectPosition(Arena.Grid.StackCenter(new Vector2I(mine.Pos.X, mine.Pos.Y), mine.Size));
                GD.Print($"[H5] teleport pick: unit {mine.Id} at {mine.Pos}");
                return;
            }
            _teleportUnit = mine.Id;
            var d = tp[2].Split(',').Select(int.Parse).ToArray();
            var to = new Vector2I(anchor.X + d[0], anchor.Y + d[1]);
            CombatLauncher.FakeMouse = Arena.Camera.UnprojectPosition(Arena.Grid.PickPlanePoint(to.X + 0.5f, to.Y + 0.5f));
            GetTree().CreateTimer(1.0).Timeout += () =>
            {
                var m = CombatLauncher.FakeMouse!.Value;
                var act = Resolve(PickCell(m), m, out var cur, out _);
                GD.Print($"[H5] teleport {tp[1]} unit {mine.Id} {mine.Pos} -> cell {to}: {act?.Command} cursor {cur}");
                if (tp[1] == "cast" && act != null) Submit(act.Command);
            };
            return;
        }
        if (kind.StartsWith("atb:") || kind.StartsWith("atbclick:") || kind.StartsWith("atbinfo:") || kind.StartsWith("atbhold:"))
        {
            // "atb[click|info|hold]:enemy|own|N": the mouse on the first strip icon of an enemy / own stack (or strip icon N) while a stack
            // of ours acts; atbclick also left-clicks there after 1 s, atbinfo right-clicks (logs the action), atbhold presses the right button and keeps it down.
            var ap = kind.Split(':');
            if (la.IsHero) { if (!Session.Busy && !_playing) Session.Submit(new DefendCmd(la.Actor) { Side = la.Side }); return; }
            if (Hud.AtbIconPoint(a => int.TryParse(ap[1], out _) || (!Actor.IsHero(a) && Session.Battle.State.Unit(a) is { } au && (au.Side != la.Side) == (ap[1] == "enemy")),
                    int.TryParse(ap[1], out int nth) ? nth : 0) is not { } pt) return;
            CombatLauncher.FakeMouse = pt;
            CombatLauncher.HoverTarget = null;
            if (_fakeCursor == null) { _fakeCursor = new TextureRect { MouseFilter = MouseFilterEnum.Ignore, ZIndex = 100 }; AddChild(_fakeCursor); }
            _lastHover = null;
            GetTree().CreateTimer(1.0).Timeout += () =>
            {
                var m = CombatLauncher.FakeMouse!.Value;
                var hp = HoverPick(m);
                var act = Resolve(hp?.Cell, m, out var cur, out _);
                GD.Print($"[H5] hover-atb {ap[1]} at {m}: actor {Hud.AtbActorAt(m)} cell {hp?.Cell} point {hp?.Point}: {act?.Command} cursor {cur}");
                if (ap[0] == "atbclick" || ap[0] == "atbinfo" || ap[0] == "atbhold")
                {
                    var btn = ap[0] == "atbclick" ? MouseButton.Left : MouseButton.Right;
                    // atbhold: the right button stays down (the icon's held clicking tooltip).
                    foreach (bool down in ap[0] == "atbhold" ? new[] { true } : new[] { true, false })
                        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = btn, Pressed = down, Position = m, GlobalPosition = m });
                    GD.Print($"[H5] hover-atb {ap[0]} sent");
                }
            };
            return;
        }
        if (kind.StartsWith("grid:") || kind.StartsWith("gridclick:"))
        {
            // "grid[click]:unit|unit2|target|abs:DX,DY": the mouse on the ground point (grid units) DX, DY from the low cell of the
            // acting stack, of its first melee target or of the grid (abs, once a melee is possible); gridclick also clicks there after 1 s (logs the action).
            var gp = kind.Split(':');
            var refUnit = gp[1] == "target" ? la.Melee.Keys.Select(k => Session.Battle.State.Unit(k)).FirstOrDefault() : Session.Battle.State.Unit(la.Actor);
            if (gp[1] == "abs" && la.Melee.Count == 0 && !la.IsHero) refUnit = null;   // abs: absolute grid point, once a melee is possible
            if (gp[1] == "unit2" && refUnit is not { Size: 2 }) refUnit = null;            // unit2: the first acting 2×2 stack of ours
            if (refUnit == null || la.IsHero)
            {
                // Pass turns (defend) until a stack of ours has a melee target / is acting.
                if (!Session.Busy && !_playing) Session.Submit(new DefendCmd(la.Actor) { Side = la.Side });
                return;
            }
            var dxy = gp[2].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var org = gp[1] == "abs" ? new Cell(0, 0) : refUnit.Pos;
            CombatLauncher.FakeMouse = Arena.Camera.UnprojectPosition(Arena.Grid.PickPlanePoint(org.X + dxy[0], org.Y + dxy[1]));
            CombatLauncher.HoverTarget = null;
            if (_fakeCursor == null) { _fakeCursor = new TextureRect { MouseFilter = MouseFilterEnum.Ignore, ZIndex = 100 }; AddChild(_fakeCursor); }
            _lastHover = null;
            var unitPos = org;
            GetTree().CreateTimer(1.0).Timeout += () =>
            {
                var m = CombatLauncher.FakeMouse!.Value;
                var act = Resolve(PickCell(m), m, out var cur, out _);
                GD.Print($"[H5] hover-grid {gp[1]} {unitPos} +({gp[2]}) -> cell {PickCell(m)}: {act?.Command} cursor {cur}");
                if (kind.StartsWith("gridclick:") && act != null) { if (act.Kind == TeleportPick) { _teleportUnit = act.Target; _lastHover = null; } else Submit(act.Command); }
            };
            return;
        }
        if (kind.StartsWith("spell:"))
        {
            // "spell:SPELL_ID[:ok]": with ":ok" the first enemy stack is hovered instead of a refused one.
            bool hoverEnemy = kind.EndsWith(":ok");
            if (hoverEnemy) kind = kind[..^3];
            // "spell:SPELL_ID": on the hero's turn, arm that spell and hover a stack it is refused on.
            if (!la.IsHero) { if (!Session.Busy && !_playing) Session.Submit(new DefendCmd(la.Actor) { Side = la.Side }); return; }
            if (la.Spells.Find(o => o.Spell == kind[6..]) is not { } opt)
            {
                GD.Print($"[H5] hover-target: {kind[6..]} not castable; spells: {string.Join(", ", la.Spells.Select(o => o.Spell))}");
                CombatLauncher.HoverTarget = null;
                return;
            }
            _mode = InputMode.Spell;
            _pendingSpell = opt;
            id = hoverEnemy
                ? Session.Battle.State.Living.Where(u => !u.IsWarMachine && !u.IsObject && u.Side != la.Side)
                    .OrderBy(u => Math.Abs(u.Pos.Y - Session.Battle.State.Height / 2)).Select(u => (int?)u.Id).FirstOrDefault()
                : Session.Battle.State.Living.Where(u => !u.IsWarMachine && Session.Battle.SpellTargetRefusalKey(la.Actor, la.Side, opt.Spell, opt.Mastery, u.Id) != null)
                .Select(u => (int?)u.Id).FirstOrDefault();
        }
        else if (kind.StartsWith("ability:"))
        {
            // "ability:ABILITY_ID": wait (defending) for a turn of a stack with that ability, arm it and hover its first target.
            var ak = kind[8..].Split(':');   // "ability:ID[:CREATURE_PART]" picks the first target whose creature id contains the part
            if (la.Abilities.Find(o => o.Ability == ak[0]) is not { } abo)
            {
                if (!Session.Busy && !_playing) Session.Submit(new DefendCmd(la.Actor) { Side = la.Side });
                return;
            }
            _mode = InputMode.Ability;
            _pendingAbility = abo;
            if (abo.Targeting == Battle.AbilityTargeting.Cell)
            {
                // A cell ability (Gating): hover the legal cell nearest the field's centre.
                var st = Session.Battle.State;
                var aim = Enumerable.Range(0, st.Width).SelectMany(x => Enumerable.Range(0, st.Height).Select(y => new Cell(x, y)))
                    .Where(c => abo.Ability != Ab.Gating || Session.Battle.CanGateAt(la.Actor, c))
                    .OrderBy(c => Math.Abs(c.X - st.Width / 2) + Math.Abs(c.Y - st.Height / 2)).Cast<Cell?>().FirstOrDefault();
                CombatLauncher.HoverTarget = null;
                if (aim is not Cell ac) return;
                CombatLauncher.FakeMouse = Arena.Camera.UnprojectPosition(Arena.Grid.PickPlanePoint(ac.X + 0.5f, ac.Y + 0.5f));
                GD.Print($"[H5] hover-target: cell {ac.X},{ac.Y} at {CombatLauncher.FakeMouse}");
                if (_fakeCursor == null) { _fakeCursor = new TextureRect { MouseFilter = MouseFilterEnum.Ignore, ZIndex = 100 }; AddChild(_fakeCursor); }
                _lastHover = null;
                return;
            }
            id = abo.Targets.Where(t => ak.Length < 2 || (Session.Battle.State.Unit(t)?.CreatureId.Contains(ak[1]) ?? false)).Cast<int?>().FirstOrDefault();
        }
        else if (kind.StartsWith("shootby:"))
        {
            // "shootby:CREATURE_PART": defend (the hero waits) until OUR shooter whose creature id contains the part acts, hover its first shot.
            if (la.IsHero || !(Session.Battle.State.Unit(la.Actor)?.CreatureId.Contains(kind[8..]) ?? false) || la.Shoot.Count == 0)
            {
                if (!Session.Busy && !_playing) Session.Submit(la.IsHero ? new WaitCmd(la.Actor) { Side = la.Side } : new DefendCmd(la.Actor) { Side = la.Side });
                return;
            }
            id = la.Shoot.OrderBy(t => Session.Battle.State.Unit(t)?.IsWarMachine ?? true).Cast<int?>().FirstOrDefault();
        }
        else if (kind.StartsWith("shoot:") || kind.StartsWith("melee:"))
        {
            // "shoot:CREATURE_PART" / "melee:CREATURE_PART": defend until a stack can shoot / strike a target whose creature id
            // contains the part (e.g. WAR_MACHINE), then hover it.
            var part = kind[6..];
            var ids = kind.StartsWith("shoot:") ? la.Shoot : la.Melee.Keys.ToList();
            id = ids.Where(t => Session.Battle.State.Unit(t)?.CreatureId.Contains(part) ?? false).Cast<int?>().FirstOrDefault();
            if (id == null)
            {
                if (!la.IsHero && !Session.Busy && !_playing) Session.Submit(new DefendCmd(la.Actor) { Side = la.Side });
                else if (la.IsHero && !Session.Busy && !_playing) Session.Submit(new WaitCmd(la.Actor) { Side = la.Side });
                return;
            }
        }
        else if (kind == "head")
        {
            // "head": defend until a stack of ours has a melee target, then put the mouse on the top of that target's
            // model (its collision hull, not its cells: the pick of FUN_0054dcd0) and log what is picked there.
            id = la.Melee.Keys.Cast<int?>().FirstOrDefault();
            if (id == null)
            {
                if (!Session.Busy && !_playing) Session.Submit(la.IsHero ? new WaitCmd(la.Actor) { Side = la.Side } : new DefendCmd(la.Actor) { Side = la.Side });
                return;
            }
        }
        else if (kind == "hero")
        {
            // "hero": defend until our hero acts, then hover its first hero-attack target (the strike prediction).
            if (!la.IsHero)
            {
                if (!Session.Busy && !_playing) Session.Submit(new DefendCmd(la.Actor) { Side = la.Side });
                return;
            }
            id = la.HeroAttack.Cast<int?>().FirstOrDefault();
        }
        else id = kind == "shoot" ? la.Shoot.Cast<int?>().FirstOrDefault() : la.Melee.Keys.Cast<int?>().FirstOrDefault();
        if (id is not int tid || Session.Battle.State.Unit(tid) is not { } t) return;
        var p = Arena.Camera.UnprojectPosition(Arena.Grid.StackCenter(new Vector2I(t.Pos.X, t.Pos.Y), t.Size) + new Vector3(0, 0.3f, 0));
        CombatLauncher.FakeMouse = p + new Vector2(-6, 4);
        if (kind == "head" && View(tid) is { Hull: { } hull } hv)
        {
            float top = hull.Parts.SelectMany(q => q.Vertices).Select(v => v.Z).DefaultIfEmpty(1.5f).Max();
            var m = Arena.Camera.UnprojectPosition(hv.Position + new Vector3(0, top * 0.85f, 0));
            CombatLauncher.FakeMouse = m;
            GD.Print($"[H5] hover-head unit {tid} {t.CreatureId} at {t.Pos} size {t.Size} hull top {top:0.00}: pick cell {PickCell(m)}, terrain cell {Arena.CellAtScreen(m, bordered: true)}, plane {Arena.Grid.PickHeight:0.000}");
        }
        CombatLauncher.HoverTarget = null;
        // `--tooltip-unit=-1[:CLICKS]` with --hover-target: right-click the hovered target (tooltip + prediction).
        if (CombatLauncher.TooltipUnit is { Unit: < 0 } htu)
            GetTree().CreateTimer(0.5).Timeout += () => { for (int i = 0; i < htu.Clicks; i++) ShowTooltip(t, p); };
        if (_fakeCursor == null) { _fakeCursor = new TextureRect { MouseFilter = MouseFilterEnum.Ignore, ZIndex = 100 }; AddChild(_fakeCursor); }
        _lastHover = null;
    }

    // ---------------------------------------------------------------- playback

    async Task RunPlayback()
    {
        _playing = true;
        _plan = null;
        _barRebuildPlanned = false;
        ClearHighlights();
        CombatCursors.Set(CombatCursor.Wait);
        try
        {
            while (_queue.Count > 0)
            {
                var e = _queue.Dequeue();
                DevEvent?.Invoke(e);
                try
                {
                    // The event starts at its planned time; its step's waits follow the plan's clock (_stepClock).
                    TracePlanStep(e);
                    if (_stepClock is double at) await Until(at);
                    await Play(e);
                }
                catch (Exception ex) { GD.PushError($"[H5] playback {e.GetType().Name}: {ex}"); }
            }
            await EndFight();
            _cine.EventEnded();
            _fight = null;
        }
        finally
        {
            _stepClock = null;
            _playing = false;
            _lastHover = null;
            SyncWithState();
            RefreshAll();
            CombatCursors.Set(CombatCursor.Default);
        }
    }

    /// <summary>
    /// The playback's time: the sum of the frames' process deltas, the clock the clips, tweens and timers run on (it
    /// differs from the wall clock: frame deltas are smoothed and scaled by --combat-speed). Seconds.
    /// </summary>
    double Now => _gameTime;
    double _gameTime;

    /// <summary>
    /// The plan's clock (PlaybackPlan): while the plan covers the event being played, the time (in <see cref="Now"/>'s
    /// units) its current step reached on the plan. Each event starts at its planned time and every wait of its step
    /// counts from this clock, not from when the frame happened to run, so the playback follows the plan's one timing
    /// model (each step a whole number of ms, as the exe's scheduler) and never drifts from it. Null: the plan does not
    /// reach this event (a step not traced, see AUDIT_COMBAT_UI "Action playback schedule"), waits count from now.
    /// </summary>
    double? _stepClock;
    double Clock => _stepClock ?? Now;
    bool Driven => _stepClock != null;
    /// <summary>A step's length as the exe's scheduler keeps it: whole ms (ROUND, 00a44140, to nearest even).</summary>
    internal static double Ms(double seconds) => Math.Round(seconds * 1000, MidpointRounding.ToEven) / 1000;

    async Task Delay(double seconds)
    {
        if (_stepClock is double c)
        {
            _stepClock = c + Ms(Math.Max(0, seconds));
            await Until(_stepClock.Value);
        }
        else if (seconds > 0) await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    }

    /// <summary>Waits for the given <see cref="Now"/> time (no wait when it has passed).</summary>
    async Task Until(double at)
    {
        if (at - Now > 0.0005) await ToSignal(GetTree().CreateTimer(at - Now), SceneTreeTimer.SignalName.Timeout);
        // The timer runs on the same deltas but fires before this screen's _Process adds the frame's: wait for it.
        while (Now < at - 0.0005) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    /// <summary>Waits for a missile: its predicted flight (capped) on the plan's clock, else until it lands (+0.2 s slack).</summary>
    async Task Arrival(Func<bool> arrived, double flight, double cap)
    {
        if (Driven) { await Delay(Math.Min(cap, flight)); return; }
        double deadline = Now + Math.Min(cap, flight + 0.2);
        while (!arrived() && Now < deadline) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    /// <summary>
    /// Turns stacks at once (each with the in-place turn, <see cref="UnitView.TurnTo"/>) and waits for the longest:
    /// on the plan's clock its length (<see cref="UnitView.TurnLength"/>, the plan's own), else the tweens.
    /// </summary>
    async Task TurnAll(params (UnitView V, float Yaw, bool Clip)[] turns)
    {
        double len = 0;
        var tasks = new List<Task>();
        foreach (var (v, yaw, clip) in turns)
        {
            len = Math.Max(len, v.TurnLength(yaw));
            tasks.Add(v.TurnTo(yaw, clip));
        }
        if (Driven)
        {
            await Delay(len);
            foreach (var (v, yaw, _) in turns) if (IsInstanceValid(v)) v.Rotation = new Vector3(0, yaw, 0);
        }
        else foreach (var t in tasks) await t;
    }

    /// <summary>
    /// The exe's end of a melee strike whose target survives (00a64830 / 00a646b0 → 00a64120): max(hit + 1000 ms, the
    /// damage flush = hit + the first key of the target's "hit" clip); whatever follows in the fight — the retaliation,
    /// a second strike, the turn back and the event's end — starts no earlier. 0: no such strike is pending.
    /// </summary>
    double _strikePauseUntil;
    /// <summary>The melee strike whose blow just landed: its target and the time of the hit.</summary>
    (int Target, double At)? _strikeHit;

    /// <summary>
    /// Waits for the last strike to be over. <paramref name="retaliation"/>: the retaliation starts at max(the strike's
    /// end, the retaliator's own busy time) (00a646cf..00a646db) — it does not wait for the attacker's clip to finish.
    /// </summary>
    async Task FinishAttack(bool retaliation = false)
    {
        var remaining = retaliation ? 0 : _attackRemainderUntil - Clock;
        if (!retaliation) _attackRemainderUntil = 0;
        if (_strikePauseUntil - Clock is var pause && pause > remaining) remaining = pause;
        _strikePauseUntil = 0;
        _strikeHit = null;
        if (remaining > 0) await Delay(remaining);
        // A cast's tail (00983790): the creature caster turns back to its side's angle (vf 0x110 with no target) from
        // max(the effect's end, its busy time).
        if (!retaliation && _spell is { Caster: { Dead: false, Visible: true } sc })
        {
            _spell = null;
            await TurnHome(sc, true);
        }
        if (!retaliation) _spell = null;
        foreach (var v in _units.Values) if (!v.Dead && v.Character?.Player.IsPlaying() == false) v.Idle();
    }

    /// <summary>The last spell cast (damage entries name its caster) and its not yet written cast entry.</summary>
    SpellCast? _lastCast;
    /// <summary>Engine marker for the favoured-enemy critical (exe FUN_00a5ae40) on the next strike.</summary>
    internal const string FavoredCritical = "FAVOURED_ENEMY_CRITICAL";
    bool _favoredHit, _criticalStrike;
    AbilityTriggered? _pendingPurge, _lastAbility;
    string? _pendingCastLine;
    /// <summary>First Aid Tent whose heal entry waits for the Healed event.</summary>
    int? _tentHealer;

    /// <summary>
    /// A spell that damages logs one CastSpellTargetedDamage (or its own text) per target instead of the plain cast
    /// entry (exe FUN_004e6600 / FUN_0097efd0 create the CCombatLogCastSpell with the damage flag); the plain entry is
    /// held until the next event shows the spell did no damage.
    /// </summary>
    void FlushCastLine(BattleEvent e)
    {
        if (_pendingCastLine == null || e is EffectAdded or EffectRemoved or ManaChanged or AtbChanged or SpellResisted or Missed) return;
        bool damagedBySpell = e is Damaged { Kind: AttackKind.Spell, By: { } by } && _lastCast != null && _lastCast.Spell.EndsWith(by);
        if (!damagedBySpell) Hud.Log.AddLine(_pendingCastLine);
        _pendingCastLine = null;
    }

    (int Hero, int Damage, int Dead)? _tremors;

    /// <summary>
    /// The second missile of a double shot (exe 00a673c0: ONE strike whose target is in the target list twice, entry i
    /// struck at missile i's arrival): what follows the first blow — the second arrow's luck and blow — waits for it.
    /// </summary>
    (int Attacker, int Target, Func<bool> Landed, double Deadline, bool FirstBlow)? _secondShot;

    async Task HoldForSecondShot(BattleEvent e)
    {
        if (_secondShot is not { } ss) return;
        bool blow = e is Damaged { By: null } d && d.Source == ss.Attacker && d.Target == ss.Target
                    || e is Missed mi && mi.Attacker == ss.Attacker && mi.Target == ss.Target;
        bool wait = ss.FirstBlow ? blow || e is LuckProc lp && lp.UnitId == ss.Attacker : false;
        if (!wait && e is not (TurnStarted or AttackStarted or Moved))
        {
            if (blow) _secondShot = ss with { FirstBlow = true };
            return;
        }
        _secondShot = null;
        await SecondLanding(ss.Landed, ss.Deadline);
    }

    bool _fightRanged;

    /// <summary>A double shot's second missile: on the plan's clock its planned landing, else until it lands.</summary>
    async Task SecondLanding(Func<bool> landed, double at)
    {
        if (_stepClock is double c) { _stepClock = Math.Max(c, at); await Until(_stepClock.Value); return; }
        while (!landed() && Now < at) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    /// <summary>
    /// The fight routine's tail (exe 00a65260, 00a658c0..00a65a09): after the last strike (and the walk back) the
    /// attacker, when alive, turns back to its side's angle (unit vf 0x110 = 00a6c010 with no target → side vf 0x3c),
    /// and so does a living target of a melee fight; the event ends with the longer turn (00a44030: 333 ms per 180°).
    /// </summary>
    async Task EndFight()
    {
        await FinishAttack();
        if (_secondShot is { } ss)
        {
            _secondShot = null;
            await SecondLanding(ss.Landed, ss.Deadline);
        }
        if (_fight is not { } fight) return;
        var turns = new List<(UnitView, float, bool)>();
        if (View(fight.Attacker) is { Dead: false, Visible: true } av) turns.Add((av, ArenaGrid.FacingYaw(av.Side), true));
        if (!_fightRanged && View(fight.Target) is { Dead: false, Visible: true } tv) turns.Add((tv, ArenaGrid.FacingYaw(tv.Side), false));
        turns.RemoveAll(q => Math.Abs(UnitView.YawDelta(q.Item1.Rotation.Y, q.Item2)) < 0.01f);
        if (turns.Count == 0) return;
        await TurnAll(turns.ToArray());
        foreach (var (v, _, _) in turns) if (IsInstanceValid(v) && !v.Dead) v.Idle();
    }

    /// <summary>Turns a stack to its side's angle (exe 00a6c010 with a null target) and lets it idle.</summary>
    async Task TurnHome(UnitView v, bool playMoveClip)
    {
        float yaw = ArenaGrid.FacingYaw(v.Side);
        if (Math.Abs(UnitView.YawDelta(v.Rotation.Y, yaw)) < 0.01f) return;
        await TurnAll((v, yaw, playMoveClip));
        if (IsInstanceValid(v) && !v.Dead) v.Idle();
    }

    async Task Play(BattleEvent e)
    {
        var s = Session.Battle.State;
        if (_tremors is { } tq && e is not Damaged { By: "TREMORS" })
        {
            if (CombatLogText.Tremors(this, tq.Hero, tq.Damage, tq.Dead) is { } tremorLine) Hud.Log.AddLine(tremorLine);
            _tremors = null;
        }
        CombatLogText.SetViewSide(Session.ViewSide);
        await HoldForSecondShot(e);
        FlushCastLine(e);
        // A dive's landing shows with the finishing strike (AnimateAttack); with no strike, at the next other event.
        if (_diveLanding is int landing && e is not (EffectAdded or EffectRemoved or Teleported or AttackStarted or AtbChanged)
            && !(e is AbilityTriggered lat && lat.UnitId == landing))
            await LandDiver(null);
        switch (e)
        {
            case TurnStarted t:
                await EndFight();
                _cine.EventEnded();
                _fight = null;
                Hud.OnTurnStarted(t.Actor);
                if (OffenderHero(t.Actor) && CombatLogText.Offender(this, t.Actor, null) is { } offStart) Hud.Log.AddLine(offStart);
                _lastAbility = _pendingPurge = null;
                _favoredHit = _criticalStrike = false;
                break;

            case PhaseChanged p:
                Hud.OnPhase(p.Phase);
                ApplyPhaseCamera(p.Phase, instant: false);
                break;

            case Deployed d:
                // A stack made by a tactics split gets its model when it is first placed.
                if ((View(d.UnitId) ?? (s.Unit(d.UnitId) is { } nu ? AddUnitView(nu) : null)) is { } dv)
                {
                    dv.Cell = d.Cell;
                    dv.Position = Arena.Grid.StackCenter(new Vector2I(d.Cell.X, d.Cell.Y), dv.Size);
                    dv.Count = s.Unit(d.UnitId)?.Count ?? dv.Count;
                    dv.Visible = true;
                    dv.UpdatePlaque();
                }
                if (s.Phase == BattlePhase.Tactics) Hud.FillPlacementBar();
                break;

            case Reserved rs:
                if (View(rs.UnitId) is { } rsv) { rsv.Visible = false; rsv.UpdatePlaque(); }
                Hud.FillPlacementBar();
                break;

            case StackChanged sch:
                if (View(sch.UnitId) is { } scv)
                {
                    scv.Count = sch.Count;
                    if (sch.Count == 0) scv.Visible = false;
                    scv.UpdatePlaque();
                }
                Hud.FillPlacementBar();
                break;

            case Moved m when View(m.UnitId) is { } mv:
                await FinishAttack();
                // The walk up to a melee target is part of the fight event (exe 00a65260 → 00a66050): the event, and
                // with it a track camera, opens before the walk.
                var approach = ApproachedAttack(m);
                if (approach != null) BeginFight(approach, mv, m);
                await AnimateMove(mv, m.Path, m.Flying);
                // The walk routine (exe 00a66050 @ 00a661f2) ends with the mover's turn (vf 0x110) to the target it was
                // given — the fight's, turned to by AnimateAttack — or, without one, back to its side's angle.
                if (approach == null && !mv.Dead) await TurnHome(mv, true);
                break;

            case Teleported tp when View(tp.UnitId) is { } tv:
                tv.Cell = tp.To;
                tv.Position = Arena.Grid.StackCenter(new Vector2I(tp.To.X, tp.To.Y), tv.Size);
                break;

            case AttackStarted a:
                _rainbowPlayed = false;
                await FinishAttack(retaliation: a.Kind == AttackKind.Retaliation && _fight == (a.Target, a.Attacker));
                await AnimateAttack(a);
                break;

            case Damaged d:
                // A Storm Strike victim's damage is queued at its link's time (00a608d0: victim i at the chain's time i).
                if (d.By == Ab.StormStrike && _stormTimes.TryDequeue(out var stormAt) && stormAt > Clock) await Delay(stormAt - Clock);
                else if (d.Kind == AttackKind.Melee) PlayRainbowChain(d);
                else if (d.Kind == AttackKind.Spell) await AwaitSpellHit(d.Target);
                OnDamaged(d);
                if (d.By == Ab.StormStrike && View(d.Target) is { } sv && d.CountLeft > 0)
                    _strikePauseUntil = Math.Max(_strikePauseUntil, Clock + (sv.Has("hit") ? sv.ActionTime("hit") : 0));   // the flush (008d7f40)
                break;

            case Missed mi when View(mi.Target) is { } missed:
                _signs.Event(missed, missed.SignAnchor, "Miss");
                break;

            case Healed h when View(h.Target) is { } hv:
                await AwaitSpellHit(h.Target);
                hv.Count = h.CountNow;
                hv.Dead = false;
                hv.Visible = true;
                hv.UpdatePlaque();
                if (h.Resurrected > 0) _signs.Casualty(hv, () => hv.GlobalPosition, h.Resurrected);
                if (_tentHealer is int tent && CombatLogText.TentHeal(this, tent, h) is { } healLine) Hud.Log.AddLine(healLine);
                else if (CombatLogText.Heal(this, h, _lastCast, _lastAbility) is { } spellHeal) Hud.Log.AddLine(spellHeal);
                _tentHealer = null;
                break;

            case UnitDied ud when View(ud.UnitId) is { } dead:
                // The damage routine's wrapper (exe 00a613c0) starts the death at max(the damage's time, the stack's busy
                // time) (unit vf 0x140 = 00a6a420 → vf 0x13c = 008a63c0) and hands back what that returns — the start +
                // the "death" clip's first action key, half the clip without one (00a6fa50 → 008b8e40 mode 2 → 008b8060)
                // — through 00a61310 to the damage queue's flush (008d7f40, the latest of its entries); the strike ends
                // at max(00a64120, flush) (00a64830 / 00a646b0), so a further strike, the walk back, the turn-backs and
                // the event's end wait for it. 00a64120 adds its 1000 ms only for a living target. Likewise after a kill by
                // Banish, Harm Touch or the Plague Tent (DeathHolds); not after a book spell's (0097d7b0 drops the result).
                if (_lastBlow is { } lb && lb.Target == ud.UnitId && dead.Has("death"))
                {
                    _strikePauseUntil = Math.Max(_strikePauseUntil, Clock + dead.ReactionTime("death"));
                    MaybeCapture(ref _deathCount, CombatLauncher.DeathScreenshot, dead.ReactionTime("death") * 0.9);
                    if (CinematicCameras.Trace || CombatLauncher.DeathScreenshot != null)
                        GD.Print($"[H5] death of unit {ud.UnitId}: the strike ends {dead.ReactionTime("death"):0.00} s after it (clip {dead.Length("death"):0.00} s, action keys {dead.ActionTimes("death").Count})");
                }
                // Death track cameras (stock sieges) only when no fight camera is already running.
                if (!_cine.Playing && Participant(dead) is { } dying) _cine.Begin(CinematicCameras.Action.Death, dying, null, null);
                dead.Dead = true;
                dead.Count = 0;
                dead.UpdatePlaque();
                // The body stays on the field after the death animation (corpses can be raised).
                if (dead.Has("death")) dead.PlayAction("death");
                else dead.Visible = false;
                break;

            case DuelArmyChanged dac:
                // Triple duel: the withdrawn army's stacks and hero leave the field, the new army's appear (SyncWithState).
                foreach (var id in dac.Withdrawn)
                    if (_units.Remove(id, out var gone)) gone.QueueFree();
                if (_heroes.Remove(dac.Side, out var oldHero)) oldHero.QueueFree();
                AddHeroView(dac.Side);
                SyncWithState();
                RefreshAll();
                break;

            case DuelArmyAccepted:
                RefreshAll();
                break;

            case UnitSummoned us:
                await AwaitSpellHit(us.UnitId);
                if (s.Unit(us.UnitId) is { } su && View(us.UnitId) == null)
                {
                    var v = AddUnitView(su);
                    v.Cell = us.Cell;
                    v.Count = us.Count;
                    v.Position = Arena.Grid.StackCenter(new Vector2I(us.Cell.X, us.Cell.Y), v.Size);
                    if (su.OffField) GatingIn(v, su);
                    else if (v.Has("birth")) v.PlayAction("birth");
                    v.UpdatePlaque();
                }
                // FUN_00861840 writes no log entry for a gating that places a stack.
                if (us.By != Ab.Gating && CombatLogText.Summoned(this, us, _lastCast) is { } summonLine) Hud.Log.AddLine(summonLine);
                break;

            case SpellCast sc:
                await FinishAttack();
                await AnimateSpell(sc);
                break;

            case SpellResisted sr:
                Hud.Log.AddLine(CombatLogText.Resisted(this, sr));
                if (View(sr.Target) is { } rv) _signs.Event(rv, rv.SignAnchor, "SpellResisted");
                break;

            case GhostPossession gp:
                if (CombatLogText.GhostPossession(this, gp) is { } gpl) Hud.Log.AddLine(gpl);
                break;

            case MoraleProc mp:
                Hud.Log.AddLine(CombatLogText.Morale(this, mp));
                if (View(mp.UnitId) is { } moraleView)
                    ProcVisual(moraleView, mp.Good ? "Effects/_(Effect)/Spells/MoraleGood.xdb" : "Effects/_(Effect)/Spells/MoraleBad.xdb",
                        mp.Good ? "Sounds/_(Sound)/Spells/GoodMoral.xdb" : "Sounds/_(Sound)/Spells/BadMoral.xdb");
                break;

            case LuckProc lp:
                if (View(lp.UnitId) is { } lv)
                    ProcVisual(lv, lp.Good ? "Effects/_(Effect)/Spells/LuckGood.xdb" : "Effects/_(Effect)/Spells/LuckBad.xdb",
                        lp.Good ? "Sounds/_(Sound)/Spells/LuckGood.xdb" : "Sounds/_(Sound)/Spells/LuckBad.xdb");
                Hud.PendingLuck = lp.Good ? 1 : -1;
                break;

            case Waited w:
                Hud.Log.AddLine(CombatLogText.Simple(this, "Wait", w.Actor));
                break;

            case Defended df:
                Hud.Log.AddLine(CombatLogText.Simple(this, "Defend", df.Actor));
                break;

            case TurnSkipped:
                // No CCombatLog class or spell text covers a turn lost to Blind, Sleep, Stun or diving: nothing is logged.
                break;

            case AbilityTriggered { Ability: "SPELL_ABILITY_GATING" } arrived when View(arrived.UnitId) is { } av:
                GatingArrived(av);
                break;

            case AbilityTriggered { Ability: Battle.GatingFailed }:
                break;

            case AbilityTriggered at:
                _lastAbility = at;
                if (at.Ability == Ab.StormStrike)
                {
                    _stormTimes.Clear();
                    var victims = QueuedStormVictims();
                    foreach (var dt in PlayChain("STORMSTRIKE", victims, View(at.UnitId), null)) _stormTimes.Enqueue(Clock + dt);
                    MaybeCapture(ref _stormCount, CombatLauncher.StormScreenshot, 0.25);
                }
                if (at.Ability == "FIRST_AID") _tentHealer = at.UnitId;
                else if (at.Ability == FavoredCritical) _favoredHit = true;
                else if (at.Ability == "HERO_SKILL_CRITICAL_STRIKE") _criticalStrike = true;
                else if (at.Ability == "ABILITY_PURGER") _pendingPurge = at;
                // Elemental Chains log their own bonus entry with the next hit on that stack (OnDamaged), no skill text.
                else if (at.Ability == "HERO_SKILL_ELEMENTAL_VISION") _elementalVision = at;
                // The moat's own entry is its damage line (CCombatLogMoatDamage, CombatLogText.Damage); no ability text.
                else if (at.Ability is "MOAT" or "MOAT_MINE") { }
                // Banish: the activation writes nothing, the cast's single entry follows its damage (00984a00 case 0x42).
                else if (at.Ability == "BANISH") { }
                else if (at.Ability == Battle.BanishDone) { if (CombatLogText.Unsummon(this, at) is { } banishLine) Hud.Log.AddLine(banishLine); }
                // The Arcane Crystal's explosion logs an attack entry per stack hit (00a60e20), no ability text.
                else if (at.Ability == "SPELL_ARCANE_CRYSTAL" && Session.Battle.State.Unit(at.UnitId) is { CreatureId: "ARCANE_CRYSTAL" }) { }
                // A catapult shot's entry is its hit on the building (00b3b7d0, BuildingDamaged below), with the shot's luck.
                else if (at.Ability == "CATAPULT_SHOT") { _catapultShot = (at.UnitId, Hud.PendingLuck); Hud.PendingLuck = 0; }
                else if (CombatLogText.Ability(this, at, _lastCast) is { } abilityLine) Hud.Log.AddLine(abilityLine);
                if (at.Ability == "ABILITY_DEADLY_STRIKE" && View(at.Target ?? at.UnitId) is { } dsv) _signs.Event(dsv, dsv.SignAnchor, "DeadlyStrike");
                if (at.Ability == "CATAPULT_SHOT" && View(at.UnitId) is { } cat) await AnimateCatapult(cat);
                break;

            case EffectAdded or EffectRemoved:
                if (e is EffectAdded ea && View(ea.UnitId) is { } eav) UpdateEffectState(eav);
                if (e is EffectRemoved er && View(er.UnitId) is { } erv) UpdateEffectState(erv);
                if (e is EffectRemoved pr && _pendingPurge is { } purge && purge.Target == pr.UnitId)
                {
                    if (CombatLogText.Purged(this, purge, pr.Effect) is { } purgeLine) Hud.Log.AddLine(purgeLine);
                    _pendingPurge = null;
                }
                break;

            case FieldChanged { Kind: "BATTLE_DIVE" or "PACK_DIVE" } fc:
                await DiveField(fc);
                break;

            case BuildingDamaged bd:
                await FinishAttack();
                if (bd.By == "CATAPULT" && _catapultShot is { } shot && CombatLogText.CatapultHit(this, shot.Unit, bd, shot.Luck) is { } catLine)
                    Hud.Log.AddLine(catLine);
                _catapultShot = null;
                // No wait follows (00b3bb50 → 00b3b7d0 → 00bfdec0 / 00bfd2a0): the building's reactions (hit effects, the
                // next model, its death clip) start at the hit time and raise only the building's own busy time.
                _siege?.OnDamaged(bd);
                break;

            case BattleEnded be:
                await FinishAttack();
                if (CombatLogText.Ended(this, be.Winner) is { } endLine) Hud.Log.AddLine(endLine);
                foreach (var v in _units.Values)
                    if (!v.Dead && v.Side == be.Winner && v.Has("happy")) v.PlayAction("happy");
                break;
        }
    }

    void UpdateEffectState(UnitView v)
    {
        if (Session.Battle.State.Unit(v.UnitId) is not { } u) return;
        bool pos = u.Effects.Any(x => x.Positive && x.SpellLevel > 0), neg = u.Effects.Any(x => !x.Positive && x.SpellLevel > 0);
        v.EffectState = pos && neg ? 3 : neg ? 1 : pos ? 2 : 0;
        v.UpdatePlaque();
    }

    async Task AnimateMove(UnitView v, IReadOnlyList<Cell> path, bool flying)
    {
        if (path.Count == 0) return;
        // Ground speed per exe 008b85e0 (move clip MovementSpeed × SpeedFactor, default 3 units/s);
        // the clip's own forward travel is extracted (CharacterBuilder.AddInPlaceTrack).
        float unitsPerSecond = v.LocomotionSpeed;
        if (v.Has("moveStart") && v.Has("moveEnd"))
        {
            // Teleporting movers (Devils, Vampire Lords): vanish with moveStart, appear at the
            // destination with moveEnd, as their arena anim sets are authored.
            var dest = Arena.Grid.StackCenter(new Vector2I(path[^1].X, path[^1].Y), v.Size);
            v.FaceTowards(dest);
            v.PlayAction("moveStart");
            await Delay(Math.Max(0.2f, v.Length("moveStart")));
            v.Position = dest;
            v.PlayAction("moveEnd");
            await Delay(Math.Max(0.2f, v.Length("moveEnd")));
            v.Cell = path[^1];
            v.Idle();
            return;
        }
        if (CombatLauncher.MoveFrames is { } mfl) GD.Print($"[H5] move {_moveCount + 1}: {(flying ? "fly" : "walk")} {string.Join(" ", path)}");
        // N = 0: the first approach walk whose fight event took a track camera.
        if (CombatLauncher.MoveFrames is { } mf && (mf.N == 0 ? _cine.Playing && _fight != null && !_approachFrames && (_approachFrames = true) : ++_moveCount == mf.N))
            for (int i = 0; i < mf.Count; i++)
            {
                int frame = i;
                GetTree().CreateTimer(mf.Interval * i).Timeout += () =>
                {
                    var file = $"{mf.Prefix}{frame:D2}.png";
                    GetViewport().GetTexture().GetImage().SavePng(file);
                    GD.Print($"[H5] move frame {file}");
                };
            }

        // The original moves every creature, walker or flyer, with one routine (exe 00a733a0 →
        // 008b8a70): turn in place to the first segment playing the move clip (008b88b0), follow
        // the path at constant speed, and keep facing along the last segment at the end. Flyers
        // fly the straight line to the destination at their normal height (their idle and move
        // clips are already airborne); there is no take-off arc.
        var points = MovePoints(v, path, flying);
        var lengths = new float[points.Count];
        for (int i = 1; i < points.Count; i++) lengths[i] = lengths[i - 1] + points[i - 1].DistanceTo(points[i]);
        float total = lengths[^1];
        if (total > 0.01f)
        {
            static float SegYaw(Vector3 a, Vector3 b) => Mathf.Atan2(b.X - a.X, b.Z - a.Z);
            if (CombatLauncher.MoveFrames != null)
                GD.Print($"[H5] move {v.UnitId}: turn {Ms(v.TurnLength(SegYaw(points[0], points[1]))):0.000} s, walk {Ms(total / unitsPerSecond):0.000} s ({total:0.00} / {unitsPerSecond:0.00}), clock {(Driven ? "plan" : "free")}");
            await TurnAll((v, SegYaw(points[0], points[1]), true));
            if (v.Has("move")) v.Play("move", loop: true);

            // The path is the exe's animation path (00b15dc0 → 00a44150, H5.Combat.ExePathSpline): a Catmull-Rom
            // curve through the cell points walked by chord length, the facing the curve's tangent (no turn rate).
            // GAP: the tangent's pitch (atan2(−tz, |txy|) unless record +0x48) and the fixed-yaw flag +0x49 depend on
            // the move builder's arguments, which are not traced: the stack stays upright and ends on the last segment.
            var sp = points.Select(q => (q.X, q.Y, q.Z)).ToList();
            var chord = ExePathSpline.Lengths(sp);
            var tw = CreateTween();
            tw.TweenMethod(Callable.From<float>(dist =>
            {
                var (pos, tan) = ExePathSpline.At(sp, chord, dist);
                v.Position = new Vector3(pos.X, pos.Y, pos.Z);
                if (tan.X * tan.X + tan.Z * tan.Z > 1e-8f) v.Rotation = new Vector3(0, Mathf.Atan2(tan.X, tan.Z), 0);
            }), 0f, total, total / unitsPerSecond);
            if (Driven)
            {
                // On the plan's clock the walk lasts ROUND(path length / speed) (00a6dba0); the curve's end is set then.
                await Delay(total / unitsPerSecond);
                tw.Kill();
                var (end, _) = ExePathSpline.At(sp, chord, total);
                v.Position = new Vector3(end.X, end.Y, end.Z);
            }
            else await ToSignal(tw, Tween.SignalName.Finished);
            v.Rotation = new Vector3(0, SegYaw(points[^2], points[^1]), 0);
        }
        v.Cell = path[^1];
        v.Idle();
    }

    /// <summary>A battlefield participant for the track-camera filters (CinematicCameras).</summary>
    CinematicCameras.Participant? Participant(Node3D? node, Cell? movesTo = null, float? storedFacing = null)
    {
        if (node == null) return null;
        var pos = CombatCamera.ToEngine(node.GlobalPosition);
        if (node is UnitView u)
        {
            var visual = Game.Instance.Db.Creatures.GetValueOrDefault(u.CreatureId)?.VisualPath;
            // A stack about to walk is matched where the walk ends: the exe's unit position is set to the last path
            // point at once (00a733a0 → 00a6d610), before the event is made.
            var cell = movesTo ?? u.Cell;
            if (movesTo is { } to && u.GetParent() is Node3D parent)
                pos = CombatCamera.ToEngine(parent.ToGlobal(Arena.Grid.StackCenter(new Vector2I(to.X, to.Y), u.Size)));
            return new CinematicCameras.Participant(u.IsWarMachine ? CinematicCameras.CharTypeKind.Machine : CinematicCameras.CharTypeKind.Creature,
                visual, u.Size, new Vector2I(cell.X + ArenaGrid.MarginX, cell.Y + ArenaGrid.MarginY), pos, storedFacing ?? u.Rotation.Y,
                // The camera's base is the unit's position (vf 0xa0): for a walker the walk's end from the start on.
                // Its angle (vf 0xa4 = 008ae2e0) is the stored facing beside it, see FightFacings.
                movesTo != null ? () => (pos, storedFacing ?? u.Rotation.Y) : () => (CombatCamera.ToEngine(u.GlobalPosition), storedFacing ?? u.Rotation.Y));
        }
        // A hero's SPECIFIC-visual filters name its CombatVisual (AdvMapHeroShared.CombatVisual).
        string? heroVisual = null;
        foreach (var (hs, hn) in _heroes)
            if (hn == node || _heroStrike.GetValueOrDefault(hs) == node) heroVisual = _heroInfo.GetValueOrDefault(hs).VisualPath;
        return new CinematicCameras.Participant(CinematicCameras.CharTypeKind.Hero, heroVisual, 1, new Vector2I(-1, -1), pos, node.Rotation.Y);
    }

    bool _approachFrames;
    /// <summary>The fight event that is open: (attacker, target) of its first strike.</summary>
    (int Attacker, int Target)? _fight;

    /// <summary>
    /// The melee attack a move is the approach walk of: the mover's next strike in the queued events, when nothing but
    /// side effects of the walk lies between.
    /// </summary>
    AttackStarted? ApproachedAttack(Moved m)
    {
        foreach (var e in _queue)
            switch (e)
            {
                case AttackStarted a: return a.Attacker == m.UnitId && a.Kind == AttackKind.Melee ? a : null;
                case Moved or Teleported or TurnStarted or PhaseChanged or SpellCast: return null;
            }
        return null;
    }

    /// <summary>
    /// Opens the fight event of a creature's attack (exe 00a65260) and its track camera. With an approach walk the
    /// strike's start is known only when the walk and the turn to face are over; their expected length is given first.
    /// Only a creature's fight stores the strike moments: a war machine's shots (00b3bb50 / 00b3bd40) have begin and end.
    /// </summary>
    /// <summary>
    /// The attack kinds of the fight routine that are driven by an ability (exe 00a65260, the kind tests around 00a65b94).
    /// The engine's strikes carry 0x9b (Battle Dive finish), 0x140 (Leap), 0x14b (Harpoon Strike) and 0x15b of them.
    /// </summary>
    static readonly HashSet<int> AbilityFightKinds = new() { 0x5e, 0x5f, 0x9b, 0x9e, 0xa9, 0xb8, 0x140, 0x14b, 0x159, 0x15b };

    /// <summary>
    /// The angles a fight's track camera reads for its two stacks (007d99d0: unit vf 0xa4 = 008ae2e0, the float stored
    /// behind the position). The fight routine 00a65260 schedules the whole action before any of it plays, and each
    /// step stores the unit's angle as it is scheduled: the walk the heading of its last path segment (00a6dba0 →
    /// 004b7590), the turn to face the angle towards the other stack's position (vf 0x110 = 00a6c010) and the turn
    /// back the side's angle (the same with no target) — so while the fight plays, the stored angle is already the one
    /// the stack ends the fight with: its side's angle when it is alive then (the attacker; a melee target), the angle
    /// towards the other stack when it dies in the fight; a shot's target is never turned. Null: the model's angle.
    /// </summary>
    (float? Actor, float? Target) FightFacings(AttackStarted a, UnitView? attacker, UnitView? target, Moved? walk)
    {
        if (attacker == null || target == null) return (null, null);
        // Dev: H5_CINE_FACING=model keeps the models' angles (to compare).
        if (System.Environment.GetEnvironmentVariable("H5_CINE_FACING") == "model") return (null, null);
        bool Dies(int unit)
        {
            foreach (var e in _queue)
                switch (e)
                {
                    case Damaged d when d.Target == unit && d.CountLeft == 0: return true;
                    case TurnStarted or PhaseChanged: return false;
                }
            return false;
        }
        var from = walk?.Path.Count > 0 && attacker.GetParent() is Node3D parent
            ? parent.ToGlobal(Arena.Grid.StackCenter(new Vector2I(walk.Path[^1].X, walk.Path[^1].Y), attacker.Size)) : attacker.GlobalPosition;
        float Towards(Vector3 a0, Vector3 b0) => Mathf.Atan2(b0.X - a0.X, b0.Z - a0.Z);
        // A war machine's turn to face is a turn to its side's angle (vf 0x110 = 00a76730), so that is what it stores.
        float actor = Dies(a.Attacker) && !attacker.IsWarMachine ? Towards(from, target.GlobalPosition) : ArenaGrid.FacingYaw(attacker.Side);
        float? tgt = a.Kind == AttackKind.Ranged ? null : Dies(a.Target) && !target.IsWarMachine ? Towards(target.GlobalPosition, from) : ArenaGrid.FacingYaw(target.Side);
        return (actor, tgt);
    }

    /// <summary>The open fight's moments came from the plan (<see cref="PlannedFight"/>).</summary>
    bool _fightPlanned;

    void BeginFight(AttackStarted a, UnitView? walker, Moved? walk)
    {
        _fightPlanned = false;
        _fight = (a.Attacker, a.Target);
        _fightRanged = a.Kind == AttackKind.Ranged;
        var target = View(a.Target);
        Node3D? attackerNode = Actor.IsHero(a.Attacker) ? _heroes.GetValueOrDefault(Actor.HeroSide(a.Attacker)) : View(a.Attacker);
        var (actorFacing, targetFacing) = FightFacings(a, attackerNode as UnitView, target, walk);
        if (Participant(attackerNode, walk?.Path.Count > 0 ? walk.Path[^1] : null, actorFacing) is not { } actor) return;
        bool creature = attackerNode is UnitView { IsWarMachine: false };
        // EVENT_END is stored only for attack kind 0 (00a65b94): the ability-driven kinds skip it.
        if (!_cine.Begin(a.Kind == AttackKind.Ranged ? CinematicCameras.Action.Ranged : CinematicCameras.Action.Melee, actor, Participant(target, null, targetFacing), null,
                fight: creature, noEventEnd: creature && AbilityFightKinds.Contains(a.Special))) return;
        // The exe has every moment of the fight when the event is made (00a65260): with the action planned they are all
        // stored now, each replaced by the real one as it plays.
        if (PlannedFight() is { } planned)
        {
            _fightPlanned = true;
            foreach (var (id, inSeconds) in planned) _cine.Mark(id, inSeconds, predicted: true);
        }
        else if (walker != null && walk != null && target != null)
            _cine.Mark(CinematicCameras.Moment.AttackStart, ApproachSeconds(walker, walk, target), predicted: true);
    }

    /// <summary>The time <see cref="AnimateMove"/> and the turn to face the target take for an approach walk.</summary>
    double ApproachSeconds(UnitView v, Moved m, UnitView target)
    {
        if (m.Path.Count == 0) return 0;
        var dest = Arena.Grid.StackCenter(new Vector2I(m.Path[^1].X, m.Path[^1].Y), v.Size);
        static float Yaw(Vector3 a, Vector3 b) => Mathf.Atan2(b.X - a.X, b.Z - a.Z);
        double Turn(float from, float to) => Math.Abs(UnitView.YawDelta(from, to)) < 0.01f ? 0 : Math.Max(0.016f, v.TurnSeconds(UnitView.YawDelta(from, to)));
        if (v.Has("moveStart") && v.Has("moveEnd"))
            return Math.Max(0.2f, v.Length("moveStart")) + Math.Max(0.2f, v.Length("moveEnd")) + Turn(Yaw(v.Position, dest), Yaw(dest, target.Position));
        var points = MovePoints(v, m.Path, m.Flying);
        float total = 0;
        for (int i = 1; i < points.Count; i++) total += points[i - 1].DistanceTo(points[i]);
        if (total <= 0.01f) return Turn(v.Rotation.Y, Yaw(dest, target.Position));
        return Turn(v.Rotation.Y, Yaw(points[0], points[1])) + total / v.LocomotionSpeed + Turn(Yaw(points[^2], points[^1]), Yaw(dest, target.Position));
    }

    /// <summary>The points a move goes through: the stack's place and the path's cells (a flyer: the destination only).</summary>
    List<Vector3> MovePoints(UnitView v, IReadOnlyList<Cell> path, bool flying, Vector3? from = null)
    {
        var points = new List<Vector3> { from ?? v.Position };
        var cells = flying ? new[] { path[^1] } : path;
        foreach (var c in cells)
        {
            var p = Arena.Grid.StackCenter(new Vector2I(c.X, c.Y), v.Size);
            if (p.DistanceTo(points[^1]) > 0.01f) points.Add(p);
        }
        return points;
    }

    /// <summary>
    /// The angle a stack turns to when it faces <paramref name="other"/> in a fight (unit vf 0x110 = 00a6c010): towards
    /// it, but a war machine's vf 0x110 (00a76730) passes no target, so it turns to its side's angle.
    /// </summary>
    static float FaceYaw(UnitView v, Vector3 other) => v.IsWarMachine ? ArenaGrid.FacingYaw(v.Side) : v.YawTowards(other);

    async Task AnimateAttack(AttackStarted a)
    {
        var target = View(a.Target);
        Node3D? attackerNode = Actor.IsHero(a.Attacker) ? _heroes.GetValueOrDefault(Actor.HeroSide(a.Attacker)) : View(a.Attacker);
        // A fight event may switch to a track camera. The event opens before the stacks turn to face (its EVENT_BEGIN is
        // the fight routine's entry time, 00a652d8) unless the approach walk opened it already; a second strike and the
        // retaliation belong to the same event.
        bool retaliation = a.Kind == AttackKind.Retaliation && _fight == (a.Target, a.Attacker);
        bool strike = retaliation || a.Kind is AttackKind.Melee or AttackKind.Ranged;
        if (a.Kind is AttackKind.Melee or AttackKind.Ranged && _fight != (a.Attacker, a.Target)) BeginFight(a, null, null);
        if (attackerNode is UnitView av && target != null)
        {
            // Both sides turn with the in-place turn routine (exe 008b88b0) rather than snapping;
            // the defender's turn runs while the attacker turns.
            // The strike starts when the longer of the two turns is over (00a65260: both vf 0x110 = 00a6c010, the later end).
            // A war machine's vf 0x110 (00a76730) calls 00a6c010 with no target: it turns to its side's angle, never to the other.
            double turnStart = Now;
            if (a.Kind != AttackKind.Ranged)
                await TurnAll((av, FaceYaw(av, target.GlobalPosition), true), (target, FaceYaw(target, av.GlobalPosition), false));
            else await TurnAll((av, FaceYaw(av, target.GlobalPosition), true));
            if (CinematicCameras.Trace) GD.Print($"[H5] turn to face: {Now - turnStart:0.000} s");
        }
        // The strike core (exe 00a673c0) stores the strike's start in the fight event: ATTACK_START, RETALIATE_START for
        // the retaliation; once per strike.
        if (strike) _cine.Mark(retaliation ? CinematicCameras.Moment.RetaliateStart : CinematicCameras.Moment.AttackStart);
        string kind = a.Kind switch
        {
            AttackKind.Ranged => "rangeattack",
            AttackKind.Hero => "attack00",
            _ => "attack00",
        };
        if (attackerNode is UnitView diver && _diveLanding == diver.UnitId)
        {
            // Battle Dive finish (exe 008a9220 case 0x9b): the griffins dive down at the landing cell with specability2
            // and strike; the hit lands at the clip's action moment.
            await LandDiver(target);
        }
        else if (attackerNode is UnitView u)
        {
            if (!u.Has(kind)) kind = u.Has("attack00") ? "attack00" : "attack";
            if (a.Kind is AttackKind.Melee or AttackKind.Retaliation && u.Has("attack01") && (Session.Battle.State.TurnCounter + a.Target) % 2 == 1)
                kind = "attack01";
            u.PlayAction(kind);
            float action = u.ActionTime(kind), length = u.Length(kind);
            // A double shot (exe 00a64980: ability 0x2c ELVES_DOUBLE_SHOT forces two missile records; 00a6fef0: record
            // i is launched at the "rangeattack" clip's i-th action key, at the clip's start when it has no such key).
            bool twoMissiles = a.Kind == AttackKind.Ranged && Session.Battle.State.Unit(a.Attacker) is { } shooter
                               && shooter.Has(H5.Combat.Ab.DoubleShot) && !shooter.Has(H5.Combat.Ab.ChainShot);
            // The strike's hit moment (00a66b60): a melee blow lands at the clip's first "action" key (008b8060; half
            // the clip without one), a shot when its first missile arrives.
            bool shoots = a.Kind == AttackKind.Ranged && target != null && CreatureModels.ShotFor(u.CreatureId) != null;
            var hitMoment = retaliation ? CinematicCameras.Moment.RetaliateHit : CinematicCameras.Moment.AttackHit;
            if (strike && !shoots) _cine.Mark(hitMoment, action);
            await Delay(Math.Max(0.15f, action));
            if (a.Kind is AttackKind.Melee or AttackKind.Retaliation && !u.IsWarMachine) _strikeHit = (a.Target, Clock);
            if (CombatLauncher.AttackScreenshot is { } shot && ++_attackCount == shot.N)
            {
                GetViewport().GetTexture().GetImage().SavePng(shot.Path);
                GD.Print($"[H5] attack screenshot {shot.Path} ({kind})");
            }
            _attackRemainderUntil = Clock + Math.Max(0, length - action);
            // Shooters release their original (Shot) at the action frame; the hit (damage event,
            // hit animation, casualty sign) waits for the missile to arrive.
            if (a.Kind == AttackKind.Ranged && target != null && CreatureModels.ShotFor(u.CreatureId) is { } shotXdb)
            {
                var arrived = false;
                var aim = target.HitPoint(u.GlobalPosition);
                // A siege shot across the wall takes the higher arc (00a6b710).
                float wallArc = Session.Battle.State.Unit(a.Attacker) is { } su && Session.Battle.State.Unit(a.Target) is { } tu
                                && Session.Battle.ShotArcsOverTheWall(su, tu) ? H5.Combat.Battle.WallShotArc : 0f;
                var p = Effects.ProjectilePlayer.Fire(shotXdb, Arena, u, aim, () => arrived = true, wallArc);
                double flight = p?.FlightTime ?? 0, lastArrival = flight;
                if (twoMissiles)
                {
                    var keys = u.ActionTimes(kind);
                    // The second record's launch, counted from now (the first key): its own key, else the clip's start.
                    double second = Math.Max(0, (keys.Count > 1 ? keys[1] : 0) - Math.Max(0.15f, action));
                    bool landed2 = false;
                    void Fire2() { if (IsInstanceValid(u) && IsInstanceValid(target)) Effects.ProjectilePlayer.Fire(shotXdb, Arena, u, aim, () => landed2 = true, wallArc); else landed2 = true; }
                    if (second > 0.01) GetTree().CreateTimer(second).Timeout += Fire2; else Fire2();
                    lastArrival = Math.Max(flight, second + flight);
                    _secondShot = (a.Attacker, a.Target, () => landed2, Clock + Ms(Math.Min(4.0, second + flight)) + (Driven ? 0 : 0.2), false);
                    if (CombatLauncher.MoveFrames != null || CombatLauncher.ShotScreenshot != null)
                        GD.Print($"[H5] double shot: keys [{string.Join(", ", keys.Select(k => k.ToString("0.###")))}] second missile in {second:0.###} s, flight {flight:0.###} s");
                }
                // Dev: `--shot-screenshot=0:PATH` captures the first double shot while both missiles fly.
                if (CombatLauncher.ShotScreenshot is { N: 0 })
                {
                    int first = -1;
                    if (twoMissiles && !_doubleShotCaptured && (_doubleShotCaptured = true))
                        MaybeCapture(ref first, CombatLauncher.ShotScreenshot, Math.Max(0.05, (lastArrival - flight + Math.Max(flight, lastArrival - flight)) * 0.5));
                }
                else MaybeCapture(ref _shotCount, CombatLauncher.ShotScreenshot, Math.Max(0.05, flight * 0.5));
                // The exe has the fight's EVENT_END when the event is made (00a65bb8: max(the last arrival, the shooter's
                // clip end) + its turn back); the playback knows it from the launch of the last shot on: the missile's
                // flight or the rest of the clip, whichever is longer. A track ending before it (EVENT_END − 2.7 s) needs it.
                if (strike && !_fightPlanned && !_queue.Any(q => q is AttackStarted { Kind: AttackKind.Ranged } nx && nx.Attacker == a.Attacker && nx.Target == a.Target))
                    _cine.Mark(CinematicCameras.Moment.EventEnd, Math.Max(lastArrival, Math.Max(0, length - action)), predicted: true);
                await Arrival(() => arrived, p?.FlightTime ?? 0, 3.0);
                if (strike) _cine.Mark(hitMoment);
            }
        }
        else if (_siege?.ShooterFor(a.Attacker) is { } archer && target != null)
        {
            // A tower shoots: its archer plays the ranged attack and fires the tower's (Shot).
            var shootKind = archer.Has("rangeattack") ? "rangeattack" : "attack00";
            archer.Play(shootKind);
            await Delay(0.5);
            if (_siege.ShotFor(a.Attacker) is { } towerShot)
            {
                var arrived = false;
                var p = Effects.ProjectilePlayer.Fire(towerShot, Arena, archer, (target.GlobalPosition + target.SignAnchor()) * 0.5f, () => arrived = true);
                await Arrival(() => arrived, p?.FlightTime ?? 0, 3.0);
            }
            if (archer.Has("idle00")) archer.Play("idle00", loop: true);
        }
        else if (attackerNode is Character hero && Actor.IsHero(a.Attacker))
            await AnimateHeroStrike(Actor.HeroSide(a.Attacker), hero, target);
        else await Delay(0.25);
    }

    /// <summary>
    /// The hero strike's character and kind (see <see cref="AnimateHeroStrike"/>): the HeroCharacterArenaMelee model
    /// (built once per side), melee or ranged (008ce820), and the CombatVisual's AnimShot.
    /// </summary>
    (Character? Strike, bool Melee, string? Shot) HeroStrikeSetup(int side, Character hero)
    {
        var info = _heroInfo.GetValueOrDefault(side);
        Character? strike = null;
        if (info.MeleePath != null && !_heroStrike.TryGetValue(side, out strike))
        {
            try
            {
                strike = CharacterBuilder.Build(info.MeleePath);
                strike.Name = $"HeroStrike{side}";
                strike.Visible = false;
                Arena.Units.AddChild(strike);
                _heroStrike[side] = strike;
            }
            catch (Exception e) { GD.PushWarning($"[H5] hero strike model {info.MeleePath}: {e.Message}"); strike = null; }
        }
        bool hasStrike = hero.Has("strike") || strike?.Has("strike") == true;
        bool melee = info.Town is "TOWN_HEAVEN" or "TOWN_DUNGEON" or "TOWN_FORTRESS" or "TOWN_STRONGHOLD" ? hasStrike : !hero.Has("rangeattack");
        if (melee && !hasStrike) melee = false;
        string? shot = null;
        if (info.VisualPath is { } vis)
        {
            var sr = H5.Core.Xdb.XdbRef.Parse((string?)Game.Instance.Xdb.Load(vis).Root?.Element("AnimShot")?.Attribute("href"), vis);
            if (!sr.IsEmpty && Game.Instance.Fs.Exists(sr.Path)) shot = sr.Path;
        }
        return (strike, melee, shot);
    }

    /// <summary>The hero strike's clip, its length and its hit moment (the clip's "action"/"hit" key).</summary>
    static (Character C, string Kind, float Length, float Hit) HeroStrikeClip(Character hero, Character? strike, bool melee)
    {
        if (melee)
        {
            Character c = strike != null && strike.Has("strike") ? strike : hero;
            return (c, "strike", (float)c.Player.GetAnimation(Character.Lib + "strike").Length / c.SpeedFactor("strike"), HeroActionTime(c, "strike", 0f));
        }
        var kind = hero.Has("rangeattack") ? "rangeattack" : hero.Has("cast") ? "cast" : "attack00";
        float clip = hero.Has(kind) ? (float)hero.Player.GetAnimation(Character.Lib + kind).Length / hero.SpeedFactor(kind) : 0.6f;
        return (hero, kind, clip, HeroActionTime(hero, kind, clip * 0.55f));
    }

    /// <summary>
    /// Hero strike (exe 008cf270 -> 008ced40, kind from 008ce820): towns Haven/Dungeon/Fortress/Stronghold strike in melee when
    /// the hero has a "strike" clip, Preserve/Academy/Necropolis/Inferno when it has no "rangeattack"; otherwise it shoots.
    /// Melee: the arena character is hidden and the HeroCharacterArenaMelee character plays "strike" (hero slot 0x128,
    /// 00bc1070), the hit at its action moment. Ranged: "rangeattack" and the CombatVisual AnimShot missile through the
    /// creature shooting routine (00a6fef0), the hit on arrival. Either way a track camera is requested with the hero as
    /// actor (007da950: MELEE or RANGED; anti-repeat CAMERA_REPEAT_HERO_ABILITY).
    /// </summary>
    async Task AnimateHeroStrike(int side, Character hero, UnitView? target)
    {
        MaybeCapture(ref _heroStrikeCount, CombatLauncher.HeroStrikeScreenshot, 0.5);
        MaybeCapture(ref _heroAfterCount, CombatLauncher.HeroAfterScreenshot, 4.0);
        var (strike, melee, shot) = HeroStrikeSetup(side, hero);
        // 008ceac0: a living target first turns back to its side's angle (vf 0x110 with no target, from its busy time);
        // the strike starts when that turn is over (and not before the hero's own busy time).
        if (target is { Dead: false, Visible: true }) await TurnHome(target, false);
        if (melee)
        {
            Character c = strike != null && strike.Has("strike") ? strike : hero;
            // exe 008ced40, melee branch: the strike is played at the target's position (vf 0xa0). On an arena whose
            // scene sets MeleeAttackPoints.Use (combat vf 0x24 record, byte +4) the TARGET is first put on a fixed
            // point (target vf 0x2cc): AttackerPoint (+8) when the hero's owner vf 0xac is true (taken as: the
            // attacker), else DefenderPoint (+0x10), truncated to a cell and made a world point by combat vf 0x6c
            // (taken as the cell's centre). 008ceac0 puts it back 200 ms after the hero's return.
            Vector3? targetHome = null;
            if (target != null && Arena.Definition.MeleeAttackPoints is { } points)
            {
                var pt = side == 0 ? points.Attacker : points.Defender;
                targetHome = target.GlobalPosition;
                target.GlobalPosition = Arena.Grid.CellCenter(ArenaGrid.FromInternal((int)pt.X, (int)pt.Y));
                GD.Print($"[H5] hero strike: target {target.UnitId} stands on the melee point ({(int)pt.X},{(int)pt.Y}) for the strike");
            }
            if (c == strike)
            {
                if (target != null)
                {
                    // 00bc1070: the melee character is put on the strike point with the hero's own angle (vf 0xa4).
                    strike.GlobalPosition = target.GlobalPosition;
                    strike.Rotation = hero.Rotation;
                }
                hero.Visible = false;
                strike.Visible = true;
            }
            // 008ceac0 → 008ce9d0 (melee only): every other object of both sides (side vf 0x68 lists: stacks, machines,
            // siege buildings) that is visible at the strike's start is hidden (vf 0xd4) until the hero's return. The
            // other hero is not in that vector (00c56b90 gives it to its side with vf 0x48 = 004db340: the side's
            // +0x10 only), so it stays.
            var concealed = new List<Node3D>();
            foreach (var v in _units.Values)
                if (v != target && v.Visible && !v.Concealed) { v.Concealed = true; concealed.Add(v); }
            var siegeView = _siege;
            if (siegeView != null) siegeView.BuildingsConcealed = true;
            // 007da950, CCombatEventHeroDefaultAttack (007dad32..007dada2): the camera's actor is the hero object itself
            // (event +0x28: its own stand and angle, not the melee character), the target unit is dropped (null) and the
            // point is the target's position taken when the event was built (008ceac0, target vf 0xa0 → event +0x34).
            if (Participant(hero) is { } actor) _cine.Begin(CinematicCameras.Action.Melee, actor, null, null, StrikePoint(target));
            c.Play("strike");
            var (_, _, length, hit) = HeroStrikeClip(hero, strike, true);
            HeroStrikeEffect(side, target, hit);
            await Delay(Math.Max(0.05f, hit));
            _attackRemainderUntil = Clock + Math.Max(0, length - hit);
            GetTree().CreateTimer(Math.Max(0.05, length - hit)).Timeout += () =>
            {
                if (siegeView != null && IsInstanceValid(siegeView)) siegeView.BuildingsConcealed = false;
                foreach (var n in concealed)
                {
                    if (!IsInstanceValid(n)) continue;
                    if (n is UnitView uv) uv.Concealed = false; else n.Visible = true;
                }
            };
            if (targetHome is { } home)
                GetTree().CreateTimer(Math.Max(0.05, length - hit) + 0.2).Timeout += () =>
                {
                    if (IsInstanceValid(target)) target!.GlobalPosition = home;
                };
            if (c == strike)
                GetTree().CreateTimer(Math.Max(0.05, length - hit)).Timeout += () =>
                {
                    if (!IsInstanceValid(strike) || !IsInstanceValid(hero)) return;
                    strike.Visible = false;
                    hero.Visible = true;
                    if (hero.Has("idle00")) hero.Play("idle00", loop: true);
                };
            return;
        }
        if (Participant(hero) is { } shooter) _cine.Begin(CinematicCameras.Action.Ranged, shooter, null, null, StrikePoint(target));
        var (_, kind, clip, action) = HeroStrikeClip(hero, strike, false);
        hero.Play(kind);
        await Delay(Math.Max(0.05f, action));
        _attackRemainderUntil = Clock + Math.Max(0, clip - action);
        if (shot != null && target != null)
        {
            var arrived = false;
            var p = Effects.ProjectilePlayer.Fire(shot, Arena, hero, (target.GlobalPosition + target.SignAnchor()) * 0.5f, () => arrived = true);
            await Arrival(() => arrived, p?.FlightTime ?? 0, 3.0);
        }
    }

    /// <summary>The hero attack event's point (event +0x34): the target's position, in camera (engine) coordinates.</summary>
    static Vector3? StrikePoint(UnitView? target) => target == null ? null : CombatCamera.ToEngine(target.GlobalPosition);

    /// <summary>
    /// The melee strike's effect (exe 008ced40, melee branch): RPGRoot SpellVisuals KNIGHT_MELEE_PLACEHOLDER for a hero
    /// of class 1 (hero class vf 0x258; HERO_CLASS_KNIGHT), DEMONLORD_MELEE_PLACEHOLDER for every other class (00bcb5d0
    /// by name; both are CatapultShot.(SpellVisual) in the stock data: the CatapultChargeExplosion effect, no sound),
    /// played at the target's position (vf 0xa0) so that its HitDelay (record +0x5c) ends at the hit.
    /// </summary>
    void HeroStrikeEffect(int side, UnitView? target, float hit)
    {
        if (target == null) return;
        string id = Session.Battle.State.Heroes[side].Class == "HERO_CLASS_KNIGHT" ? "KNIGHT_MELEE_PLACEHOLDER" : "DEMONLORD_MELEE_PLACEHOLDER";
        const string root = "GameMechanics/RPGStats/RPGRoot.xdb";
        var item = Game.Instance.Xdb.Load(root).Root?.Element("SpellVisuals")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == id);
        var path = H5.Core.Xdb.XdbRef.Parse((string?)item?.Element("Visual")?.Attribute("href"), root).Path;
        if (string.IsNullOrEmpty(path) || !Game.Instance.Fs.Exists(path)) return;
        float delay = hit - (Effects.EffectAssets.Loader.LoadSpellVisual(path)?.HitDelay ?? 0f);
        void Play() { if (IsInstanceValid(target)) Effects.SpellVisualPlayer.Play(path, Arena.Units, target.GlobalPosition); }
        if (delay > 0.01f) GetTree().CreateTimer(delay).Timeout += Play; else Play();
    }

    /// <summary>Real-time moment of a character clip's "action"/"hit" event, or the fallback.</summary>
    static float HeroActionTime(Character c, string kind, float fallback)
    {
        if (c.Events.TryGetValue(kind, out var evs))
            foreach (var (name, time) in evs)
                if (name.Contains("action", StringComparison.OrdinalIgnoreCase) || name.Contains("hit", StringComparison.OrdinalIgnoreCase))
                    return time / c.SpeedFactor(kind);
        return fallback;
    }

    /// <summary>
    /// The last damage whose death holds what follows: a strike, a shot or a retaliation, and the three cast routines of
    /// 00984a00 that keep the damage wrapper's result — Banish (case 0x42: the cast ends at the latest of its victims,
    /// 0098532d), Harm Touch (0xaa: the turn-backs start at it, 0098752a) and the Plague Tent (0xbd / 0x160, 00986f25).
    /// The book's damage spells go through 0097d7b0, which drops that result (0097e42b / 0097e639): no hold.
    /// </summary>
    (int Target, double At)? _lastBlow;
    static bool DeathHolds(Damaged d) =>
        d.Kind is AttackKind.Melee or AttackKind.Ranged or AttackKind.Retaliation || d.By is "BANISH" or Ab.HarmTouch or "PLAGUE_TENT"
        || d.By == Ab.StormStrike;   // queued in the strike (00a608d0 → the damage queue): its flush is the strike's end

    /// <summary>The playback times (Now-based seconds) of the queued Storm Strike victims' damage, in victim order.</summary>
    readonly Queue<double> _stormTimes = new();
    /// <summary>The strike whose Rainbow Breath chain has been played (one per strike).</summary>
    bool _rainbowPlayed;

    /// <summary>
    /// A named shot of RPGRoot's Shots list (exe 00bcb670 by name): STORMSTRIKE (Shot/Creatures/Dwarf/StormStrike) and
    /// RAINBOW_BREATH (Shot/Spells/ChainLightning) in both data sets.
    /// </summary>
    static string? NamedShot(string id)
    {
        const string root = "GameMechanics/RPGStats/RPGRoot.xdb";
        var item = Game.Instance.Xdb.Load(root).Root?.Element("Shots")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == id);
        var path = H5.Core.Xdb.XdbRef.Parse((string?)item?.Element("Shot")?.Attribute("href"), root).Path;
        return string.IsNullOrEmpty(path) || !Game.Instance.Fs.Exists(path) ? null : path;
    }

    /// <summary>
    /// A lightning chain over <paramref name="chain"/> (exe 00a5c8c0), returning each link's time in seconds from now.
    /// Link 0: with <paramref name="from"/> (Storm Strike, 009790c0 case 0xf7) the shot's line from the attacker's hit point
    /// (unit vf 0x144 = 00a71ad0) and then the strike visual at the first victim (vf 0x148 = 00a71e40: the shot's
    /// StrikeVisualEffect at the unit's hit point towards the other unit, returning time + StrikeDelay); without one
    /// (Rainbow Breath, 00a66b60 @ 00a6709a) the strike visual alone. Link i + 1: time + DelayBetweenChains (+0x9c,
    /// not divided by the animation speed), the line from victim i to victim i + 1, the strike visual there.
    /// </summary>
    List<double> PlayChain(string shotId, IReadOnlyList<UnitView> chain, UnitView? from, UnitView? facing, bool play = true)
    {
        var times = new List<double>();
        var path = NamedShot(shotId);
        var shot = path != null ? Effects.EffectAssets.Loader.LoadShot(path) : null;
        if (shot == null) { foreach (var _ in chain) times.Add(0); return times; }
        double strike = shot.StrikeDelayMs / 1000.0, t = 0;
        void At(double delay, Action fire) { if (!play) return; if (delay > 0.001) GetTree().CreateTimer(delay).Timeout += fire; else fire(); }
        for (int i = 0; i < chain.Count; i++)
        {
            var to = chain[i];
            var src = i == 0 ? from : chain[i - 1];
            if (i > 0) t += shot.DelayBetweenChainsMs / 1000.0;
            if (src != null)
            {
                Vector3 a = src.HitPoint(to.GlobalPosition), b = to.HitPoint(src.GlobalPosition);
                At(t, () => { if (IsInstanceValid(to)) Effects.ProjectilePlayer.Fire(path!, Arena.Units, a, b); });
                t += Effects.ProjectilePlayer.LineDuration(shot, a.DistanceTo(b)) + strike;
                t = Math.Floor(t * 1000 + 1e-6) / 1000;   // 00a71e40 truncates (FLDCW | 0xc00 at 00a7202f)
            }
            else
            {
                var b = to.HitPoint((facing ?? to).GlobalPosition);
                if (shot.StrikeVisualPath is { } sv) At(t, () => { if (IsInstanceValid(to)) Effects.SpellVisualPlayer.Play(sv, Arena.Units, b); });
                t += strike;
            }
            times.Add(t);
        }
        return times;
    }

    /// <summary>The victims of a Storm Strike whose AbilityTriggered is being played: its queued Damaged events, in order.</summary>
    List<UnitView> QueuedStormVictims(IEnumerable<BattleEvent>? events = null)
    {
        var list = new List<UnitView>();
        foreach (var e in events ?? _queue)
        {
            if (e is Damaged { By: Ab.StormStrike } sd) { if (View(sd.Target) is { } v) list.Add(v); }
            else if (e is AttackStarted or TurnStarted or Moved or SpellCast or AbilityTriggered { Ability: Ab.StormStrike }) break;
        }
        return list;
    }

    /// <summary>
    /// Rainbow Breath (exe 00a66b60 @ 00a6700b..00a670c3): every target of the strike is hit at the clip's hit time; the
    /// RAINBOW_BREATH shot only draws the chain from the first target on — its times are appended past the target
    /// list's end (00a5c8c0 after the n hit times of 00a6c1d0) and the first link's time is dropped, so nothing waits.
    /// </summary>
    void PlayRainbowChain(Damaged first)
    {
        if (_rainbowPlayed || first.Kind != AttackKind.Melee) return;
        if (Session.Battle.State.Unit(first.Source) is not { } atk || !atk.Has(Ab.RainbowBreath)) return;
        _rainbowPlayed = true;
        var chain = new List<UnitView>();
        if (View(first.Target) is { } t0) chain.Add(t0);
        foreach (var e in _queue)
        {
            if (e is Damaged { Kind: AttackKind.Melee } md && md.Source == first.Source) { if (View(md.Target) is { } v && !chain.Contains(v)) chain.Add(v); }
            else if (e is AttackStarted or TurnStarted or Moved or SpellCast) break;
        }
        if (chain.Count == 0) return;
        PlayChain("RAINBOW_BREATH", chain, null, View(first.Source));
        MaybeCapture(ref _stormCount, CombatLauncher.StormScreenshot, 0.25);
    }
    /// <summary>The top creature's health last seen for each stack (SyncWithState and the Damaged events played since).</summary>
    readonly Dictionary<int, int> _topHealthSeen = new();

    void OnDamaged(Damaged d)
    {
        _lastBlow = DeathHolds(d) ? (d.Target, Clock) : null;
        if (View(d.Target) is not { } v) return;
        v.Count = d.CountLeft;
        if (d.CountLeft > 0) v.PlayAction("hit");
        // With the playback's end known the turn bar drops the stack at its rebuild (PlanFrom), not at the hit.
        else if (!_barRebuildPlanned) Hud.OnStackGone(d.Target);
        // 00a64120: a melee strike whose target lives ends 1000 ms after its hit (or at the "hit" clip's first key, 008d7f40).
        if (_strikeHit is { } sh && sh.Target == d.Target && d.CountLeft > 0)
            _strikePauseUntil = sh.At + Math.Max(1.0, v.Has("hit") ? v.ActionTime("hit") : 0);
        v.UpdatePlaque();
        // Elemental Chains (00977e60) runs before the damage is dealt: its sign and entry come before the casualty sign.
        string? evLine = null;
        if (_elementalVision is { Target: int evt } ev && evt == d.Target)
        {
            _elementalVision = null;
            evLine = ElementalVisionLine(ev, d);
        }
        if (d.CountLeft > 0) _topHealthSeen[d.Target] = d.TopHealth;
        if (d.Killed > 0) _signs.Casualty(v, () => v.GlobalPosition, -d.Killed);   // exe: the stack's position (vf 0x3c)
        if (evLine != null) Hud.Log.AddLine(evLine);
        if (d.By == "TREMORS")
        {
            _tremors = (d.Source, (_tremors?.Damage ?? 0) + d.Damage, (_tremors?.Dead ?? 0) + d.Killed);
            return;
        }
        string? line = d.Kind == AttackKind.Hero && OffenderHero(d.Source) ? CombatLogText.Offender(this, d.Source, d)
            : _criticalStrike && d.Kind == AttackKind.Hero ? CombatLogText.CriticalStrike(this, d, _favoredHit) : null;
        if ((line ?? CombatLogText.Damage(this, d, Hud.PendingLuck, _lastCast, _favoredHit)) is { } damageLine) Hud.Log.AddLine(damageLine);
        Hud.PendingLuck = 0;
        _favoredHit = _criticalStrike = false;
    }

    AbilityTriggered? _elementalVision;

    /// <summary>The combat hero's Offender flag (+0x100, ctor 00bc2010: HasSpecialization 0x4a), kept for the whole battle.</summary>
    bool OffenderHero(int actor) =>
        Actor.IsHero(actor) && Session.Battle.State.Heroes[Actor.HeroSide(actor)] is { Present: true, Specialization: "HERO_SPEC_OFFENDER" };

    /// <summary>
    /// The Elemental Chains entry (exe 00977e60): the engine reports the spell damage with the bonus folded in, so the
    /// bonus is split off the total with the hero's multiplier (D + trunc(D·m − D) = total). Its dead count is 00a6bd90 on
    /// the stack before the hit: exact while the stack survives (its health before = after + damage); for a stack the hit
    /// destroys, the top creature's health is the one last seen for it (<see cref="_topHealthSeen"/>: the state after the
    /// batch before and the blows played since; a heal earlier in the same batch is not in it).
    /// </summary>
    string? ElementalVisionLine(AbilityTriggered ev, Damaged d)
    {
        var b = Session.Battle;
        if (!Actor.IsHero(ev.UnitId) || b.State.Unit(d.Target) is not { } u) return null;
        int bonus = Battle.ElementalVisionBonus(d.Damage, b.ElementalVisionMultiplier(Actor.HeroSide(ev.UnitId)));
        if (bonus <= 0) return null;
        int hp = Math.Max(1, u.MaxHealthCache > 0 ? u.MaxHealthCache : u.BaseHealth);
        int count = d.CountLeft + d.Killed;
        int top = d.CountLeft > 0 ? ((d.CountLeft - 1) * hp + d.TopHealth + d.Damage - 1) % hp + 1
            : Math.Clamp(_topHealthSeen.GetValueOrDefault(d.Target, hp), 1, hp);
        int dead = Math.Clamp(bonus / hp + (top <= bonus % hp ? 1 : 0), 0, count);
        string? spell = CombatLogText.SpellOf(d.By) ?? (d.Kind == AttackKind.Spell ? _lastCast?.Spell : null);
        // The flying sign over the target (00977f9c..: RPGRoot FLYING_SIGN_ELEMENTAL_DAMAGE with damage = the bonus,
        // element = the RPGRoot ELEMENT_* text (004b10c0) of the spell's element (00a342f0; an attacking stack's own
        // element, vf 0x58, when the source is a stack), kills), posted before the log entry.
        if (View(d.Target) is { } tv)
        {
            string element = spell != null && Game.Instance.Db.Spell(spell) is { } sd ? Adventure.AdvTexts.Rpg(sd.Element) : "";
            _signs.Event(tv, tv.SignAnchor, "ElementalDamage",
                new Dictionary<string, string> { ["damage"] = bonus.ToString(), ["element"] = element, ["kills"] = dead.ToString() });
        }
        return CombatLogText.BonusElemental(this, ev.UnitId, d.Target, spell, bonus, dead);
    }

    /// <summary>The catapult shot in flight: the catapult and the shot's luck (1 good, −1 bad), for its log entry.</summary>
    (int Unit, int Luck)? _catapultShot;

    bool _doubleShotCaptured;
    int _shotCount, _spellCount, _moveCount, _heroStrikeCount, _heroAfterCount, _deathCount, _stormCount;

    /// <summary>The gating marks of the stacks gating in, by unit.</summary>
    readonly Dictionary<int, Effects.EffectPlayer> _gatingMarks = new();

    /// <summary>
    /// A stack gating in (FUN_00861840): hidden while off the field, its gating mark (RPGRoot effect GATING_CIRCLE1x1 /
    /// GATING_CIRCLE2x2 by size, FUN_008a2ff0) at its cell until it arrives (FUN_00bbb390 removes it, vf 0x164 → vf 0x54).
    /// </summary>
    void GatingIn(UnitView v, Unit u)
    {
        v.Visible = false;
        v.UpdatePlaque();
        string href = u.Size == 1 ? "Effects/_(Effect)/Characters/Gating_mark_small.(Effect).xdb" : "Effects/_(Effect)/Characters/Gating_mark_big.(Effect).xdb";
        if (!Game.Instance.Fs.Exists(href)) return;
        var pos = Arena.Grid.StackCenter(new Vector2I(u.Pos.X, u.Pos.Y), u.Size);
        if (Effects.EffectPlayer.PlayAt(href, Arena.Units, pos) is { } fx) _gatingMarks[u.Id] = fx;
    }

    /// <summary>The arrival (FUN_00bbb390): the mark goes, the stack shows at its cell with the spell's visual reaction
    /// (vf 0x12c(…, 0x9f): Gating.(SpellVisual) — Effects/Characters/Gating, Devil Teleport_start).</summary>
    void GatingArrived(UnitView v)
    {
        if (_gatingMarks.Remove(v.UnitId, out var mark) && IsInstanceValid(mark)) mark.Stop();
        v.Visible = true;
        v.Position = Arena.Grid.StackCenter(new Vector2I(v.Cell.X, v.Cell.Y), v.Size);
        v.UpdatePlaque();
        ProcVisual(v, "Effects/_(Effect)/Characters/Gating.xdb", "Sounds/_(Sound)/Creatures/Inferno/Devil/Teleport_start.xdb");
    }

    /// <summary>The catapult hurls its boulder at the building hit next (the following BuildingDamaged event).</summary>
    /// <summary>Dive fields in play → the diving stack (the AbilityTriggered just before the field is added names it).</summary>
    readonly Dictionary<int, int> _diveFields = new();
    /// <summary>A stack whose dive just finished: shown again when it lands (<see cref="LandDiver"/>).</summary>
    int? _diveLanding;

    /// <summary>
    /// Battle Dive / Pack Dive take-off and finish (exe FUN_008a9220, the creature's visual reaction to its own spell:
    /// case 0x9a / 0x15a plays "specability1" — the griffins fly up off the field (vf 0xe8(1) takes them off it); case
    /// 0x9b plays "specability2" at the landing). The take-off clip runs, then the stack is hidden until it lands.
    /// </summary>
    async Task DiveField(FieldChanged fc)
    {
        if (!fc.Removed)
        {
            if (_lastAbility is not { } ab || ab.Ability is not ("ABILITY_BATTLE_DIVE" or "ABILITY_PACK_DIVE") || View(ab.UnitId) is not { } v) return;
            _diveFields[fc.FieldId] = ab.UnitId;
            await FinishAttack();
            // 00984a00 case 0x9a / 0x15a → unit vf 0x12c = 008a9220: the stack is given the angle towards the target cell
            // (004b5d40; no turn interval) and plays "specability1" from now; it leaves the field at the clip's end
            // (008b7f10: the clip's ms, 2000 without one), when the dive effect is added.
            if (fc.Cells.Count > 0)
                v.Rotation = new Vector3(0, v.YawTowards(Arena.Grid.CellCenter(new Vector2I(fc.Cells[0].X, fc.Cells[0].Y))), 0);
            if (v.Has("specability1")) v.PlayAction("specability1");
            await Delay(v.Has("specability1") ? v.Length("specability1") : 2.0);
            v.Visible = false;
            v.UpdatePlaque();
            return;
        }
        if (_diveFields.Remove(fc.FieldId, out var unit)) _diveLanding = unit;
    }

    /// <summary>The landing of a finished dive: the stack reappears at its (new) cell and plays "specability2".</summary>
    async Task LandDiver(UnitView? target)
    {
        if (_diveLanding is not int id) return;
        _diveLanding = null;
        if (View(id) is not { } v || v.Dead) return;
        await FinishAttack();
        if (target != null) v.FaceTowards(target.GlobalPosition);
        v.Visible = true;
        v.UpdatePlaque();
        const string kind = "specability2";
        if (!v.Has(kind)) { v.Idle(); return; }
        v.PlayAction(kind);
        // 00a66e0f: the finish strike's hit time is 008a9220 case 0x9b's return, the end of "specability2" (the strike's
        // hit vector is empty), not its action key.
        await Delay(v.Length(kind));
    }

    async Task AnimateCatapult(UnitView cat)
    {
        await FinishAttack();
        var kind = cat.Has("rangeattack") ? "rangeattack" : "attack00";
        cat.PlayAction(kind);
        await Delay(Math.Max(0.2f, cat.ActionTime(kind)));
        var next = _queue.OfType<BuildingDamaged>().FirstOrDefault();
        if (next != null && _siege != null && Session.Battle.State.Siege?.Building(next.Building) is { } b)
        {
            const string catapultVisual = "GameMechanics/CreatureVisual/WarMachines/Catapult.xdb";
            string? shot = null;
            if (Game.Instance.Fs.Exists(catapultVisual))
            {
                var r = H5.Core.Xdb.XdbRef.Parse((string?)Game.Instance.Xdb.Load(catapultVisual).Root?.Element("AnimShot")?.Attribute("href"), catapultVisual);
                if (!r.IsEmpty && Game.Instance.Fs.Exists(r.Path)) shot = r.Path;
            }
            if (shot != null)
            {
                var arrived = false;
                var p = Effects.ProjectilePlayer.Fire(shot, Arena, cat, _siege.Center(b) + new Vector3(0, 2f, 0), () => arrived = true);
                await Arrival(() => arrived, p?.FlightTime ?? 0, 4.0);
            }
        }
        _attackRemainderUntil = Clock + Math.Max(0, cat.Length(kind) - cat.ActionTime(kind));
    }

    /// <summary>Morale/luck proc: the stock Effects/_(Effect)/Spells/{Morale,Luck}{Good,Bad} effect and sound on the stack.</summary>
    void ProcVisual(UnitView v, string effect, string sound)
    {
        if (Game.Instance.Fs.Exists(effect) && v.Model is { } m) Effects.EffectPlayer.Play(effect, m);
        if (Game.Instance.Fs.Exists(sound)) Audio.SoundLibrary.Play(sound, v);
    }

    void MaybeCapture(ref int counter, (int N, string Path)? shot, double after)
    {
        if (shot is not { } s || ++counter != s.N) return;
        GetTree().CreateTimer(after).Timeout += () =>
        {
            GetViewport().GetTexture().GetImage().SavePng(s.Path);
            GD.Print($"[H5] capture {s.Path}");
        };
    }

    async Task AnimateSpell(SpellCast sc)
    {
        _lastCast = sc;
        _pendingCastLine = CombatLogText.Spell(this, sc);
        Node3D? casterNode = Actor.IsHero(sc.Caster) ? _heroes.GetValueOrDefault(Actor.HeroSide(sc.Caster)) : View(sc.Caster);
        if (Participant(casterNode) is { } caster)
        {
            Vector3? point = sc.Cell is { } sp0 ? CombatCamera.ToEngine(Arena.Grid.CellCenter(new Vector2I(sp0.X, sp0.Y))) : null;
            _cine.Begin(CinematicCameras.Action.SpellCast, caster, sc.Target is { } spellTarget ? Participant(View(spellTarget)) : null, sc.Spell, point);
        }
        // One schedule (SpellSchedule, 00983790): the clip with its angle at T, the missile at Th, the visuals from
        // Teff, each result at its hit time (the result events wait for it, AwaitSpellHit), the caster busy to the clip's end.
        var sp = ScheduleSpell(sc, casterNode, id => View(id)?.GlobalPosition);
        double t0 = Clock;
        _spell = (t0, sp, casterNode as UnitView);
        if (sp.Facing is float yaw && casterNode is UnitView cu) cu.Rotation = new Vector3(0, yaw, 0);
        if (casterNode is Character hero && sp.Clip != null)
        {
            MaybeCapture(ref _heroAfterCount, CombatLauncher.HeroAfterScreenshot, 4.0);
            hero.Play(sp.Clip);
        }
        else if (casterNode is UnitView cv && sp.Clip != null) cv.PlayAction(sp.Clip);
        void At(double when, Action play) { double d = t0 + when - Now; if (d > 0.001) GetTree().CreateTimer(d).Timeout += play; else play(); }
        if (sp.Missile is { } shot && casterNode != null)
            At(sp.Th, () => { if (IsInstanceValid(casterNode)) Effects.ProjectilePlayer.Fire(shot, Arena, casterNode, sp.MissileTo); });
        foreach (var (visual, at, start) in sp.Visuals)
            At(start, () => { if (IsInstanceValid(this)) Effects.SpellVisualPlayer.Play(visual, Arena, at); });
        foreach (var (lshot, lfrom, lto, lstart) in sp.Links)
            At(lstart, () =>
            {
                // 00a71ad0 / 00a71e40 as in PlayChain: the line between the two hit points, the strike visual at its end.
                if (View(lfrom) is { } fv && View(lto) is { } tv && IsInstanceValid(fv) && IsInstanceValid(tv))
                    Effects.ProjectilePlayer.Fire(lshot, Arena.Units, fv.HitPoint(tv.GlobalPosition), tv.HitPoint(fv.GlobalPosition));
            });
        if (sp.Visuals.Count > 0) MaybeCapture(ref _spellCount, CombatLauncher.SpellScreenshot, Math.Max(0, t0 + sp.Visuals[0].Start - Now) + 0.5);
        if (CinematicCameras.Trace || CombatLauncher.MoveFrames != null)
            GD.Print($"[H5] spell {sc.Spell}: clip {sp.Clip ?? "-"} Th {sp.Th:0.000} busy {sp.CasterEnd:0.000} Teff {sp.Teff:0.000} hit {sp.Hit:0.000} end {sp.End:0.000} s, {sp.Visuals.Count} visual(s)");
        // The caster's busy time (00a713c0 → 008b7f10) and the last result: what follows the cast waits for them.
        _attackRemainderUntil = Math.Max(_attackRemainderUntil, t0 + sp.End);
    }

    /// <summary>After a batch, snap views to the authoritative state (positions, counts, deaths).</summary>
    void SyncWithState()
    {
        var s = Session.Battle.State;
        foreach (var u in s.Units)
        {
            if (u.IsObject) continue;
            if (u.Alive) _topHealthSeen[u.Id] = u.TopHealth;
            if (IsTowerUnit(u)) continue;
            if (!_units.TryGetValue(u.Id, out var v))
            {
                if (u.Alive) AddUnitView(u);
                continue;
            }
            if (u.Alive)
            {
                if (v.Dead) { v.Dead = false; v.Visible = true; v.Idle(); }
                if (v.Cell != u.Pos)
                {
                    v.Cell = u.Pos;
                    v.Position = Arena.Grid.StackCenter(new Vector2I(u.Pos.X, u.Pos.Y), v.Size);
                }
                v.Count = u.Count;
            }
            else if (!v.Dead)
            {
                v.Dead = true;
                v.Count = 0;
                if (u.Removed) v.Visible = false; else v.PlayAction("death");
            }
            v.UpdatePlaque();
        }
    }

    readonly List<TripleRotator> _rotators = new();

    void RefreshAll()
    {
        Hud.Refresh();
        foreach (var r in _rotators) r.Refresh();
    }

    /// <summary>
    /// Phase changes only change army visibility: the exe sets the combat camera once at combat init
    /// and keeps it through tactics and combat (docs/rules/CAMERA.md).
    /// </summary>
    void ApplyPhaseCamera(BattlePhase phase, bool instant)
    {
        if (phase == BattlePhase.Tactics)
        {
            var s = Session.Battle.State;
            int side = Session.TacticsSides.FirstOrDefault(sd => !s.TacticsDone[sd], Session.LocalSides.FirstOrDefault(0));
            _camera.ShowTacticsView(side, instant);
            // "At this stage you cannot actually see the enemy army ... revealed when combat starts" (manual p.14).
            SetArmyVisibility(v => v.Side == side);
        }
        else if (phase == BattlePhase.Combat)
        {
            _camera.ShowBattleView(instant);
            SetArmyVisibility(_ => true);
        }
    }

    void SetArmyVisibility(Func<UnitView, bool> visible)
    {
        foreach (var v in _units.Values)
        {
            v.Visible = visible(v);
            v.UpdatePlaque();
        }
    }

    // ---------------------------------------------------------------- input

    int? MySideToAct()
    {
        var b = Session.Battle;
        if (Autoplay || CombatLauncher.AutoplayTurns > 0 || Session.Busy || Session.Ended) return null;
        if (b.State.Phase == BattlePhase.Tactics)
            return Session.TacticsSides.FirstOrDefault(sd => !b.State.TacticsDone[sd], -1) is var t && t >= 0 ? t : null;
        return b.SideToAct is int side && Session.LocalSides.Contains(side) ? side : null;
    }

    Vector2I? _lastHover;
    Vector2 _lastMouse;

    readonly Dictionary<int, H5.Assets.Geometry.AiGeometry> _heroHulls = new();

    /// <summary>
    /// The exe's hover pick (FUN_00544230 → FUN_0054dcd0). The ray's point on the flat pick plane gives the ground cell
    /// (005443aa) and the point the melee angle is measured from (00544530); the ray is also tested against every
    /// object's collision hull (NAI::CAIMap vf 0x24 = FUN_00467a70: the model's AIGeometry mesh placed by the object's
    /// position and its angle about Z, FUN_00a70650), and the nearest hull entered whose object FUN_00a6e140 accepts —
    /// alive, and a hidden stack only for its own side — selects that object: the cell becomes its own cell or the one
    /// of its cells strictly nearer (Manhattan) to the ground cell. Without a hull hit the ground cell's occupants
    /// decide (FUN_00b3db60), as <see cref="Resolve"/> does. Null: no point, or a cell off the bordered field.
    /// A large stack's own cell is its stored cell, the high corner (vf 0x40 = FUN_00a6a040), and its cells come in the
    /// order of vf 0xc4 (FUN_00a6d870 → FUN_00a744f0). A siege building's hull (FUN_00bfc930: its model's AIGeometry at its
    /// position, angle 0) is tested like a stack's — FUN_00a6e140 accepts every ICombatVisualBase that is not dead
    /// (vf 0x5c), is present at the combat's time (vf 0x50), is not of type 7 and not hidden (vf 0x4c: 1 never, 2 only
    /// for its own side, vf 0x18) — so a standing wall or tower takes the pick from what is behind it and gives one of
    /// its own cells (which the exe's vf 0x40 / 0xc4 are for a building is not traced: the blocked cells, nearest first).
    /// </summary>
    public (Vector2I Cell, Vector2 Point)? Pick(Vector2 screen)
    {
        var cam = Arena.Camera;
        Vector3 origin = cam.ProjectRayOrigin(screen), dir = cam.ProjectRayNormal(screen);
        if (Arena.Grid.PlaneAtRay(origin, dir) is not { } ground) return null;
        var cell = Arena.Grid.CellAtWorldUnbounded(ground);
        // Godot (x, y, z) = exe (x, z, −y): a turn about Godot +Y is the same turn about the exe's +Z.
        static System.Numerics.Vector3 Exe(Vector3 v) => new(v.X, -v.Z, v.Y);
        System.Numerics.Vector3 o = Exe(origin), d = Exe(dir);
        var b = Session.Battle;
        int viewer = MySideToAct() ?? Session.ViewSide;   // FUN_00540990: the side the screen acts for
        float best = float.PositiveInfinity;
        Cell[]? cells = null;
        foreach (var (id, view) in _units)
        {
            if (view.Hull == null || view.Dead || !view.Visible) continue;
            if (b.State.Unit(id) is not { Alive: true } u) continue;
            if (u.HasEffect(H5.Combat.Fx.Invisible) && b.Controller(u) != viewer) continue;
            if (view.Hull.Enter(o, d, Exe(view.Position), view.Rotation.Y) is not { } t || t >= best) continue;
            best = t;
            // Own cell (unit vf 0x40 = 00a6a040: the stored cell, the high corner) first, then the footprint in the order
            // of vf 0xc4 = 00a6d870 → 00a744f0: (x − dx, y − dy) from that corner, dx outer, dy inner.
            int hx = u.Pos.X + u.Size - 1, hy = u.Pos.Y + u.Size - 1;
            var list = new List<Cell> { new(hx, hy) };
            for (int dx = 0; dx < u.Size; dx++) for (int dy = 0; dy < u.Size; dy++) list.Add(new Cell(hx - dx, hy - dy));
            cells = list.ToArray();
        }
        foreach (var (side, node) in _heroes)
        {
            if (!_heroHulls.TryGetValue(side, out var hull) || !IsInstanceValid(node) || !node.Visible) continue;
            if (hull.Enter(o, d, Exe(node.Position), node.Rotation.Y) is not { } t || t >= best) continue;
            best = t;
            var (ca, cb) = BattleSetup.HeroCells(b.State, side);
            cells = new[] { ca, cb };
        }
        if (_siege != null)
            foreach (var (building, hull, pos) in _siege.PickHulls())
            {
                if (building.Blocked.Count == 0 || hull.Enter(o, d, Exe(pos), 0) is not { } t || t >= best) continue;
                best = t;
                cells = building.Blocked.OrderBy(c => Math.Abs(cell.X - c.X) + Math.Abs(cell.Y - c.Y)).ToArray();
            }
        if (cells != null)
        {
            var near = cells[0];
            int Dist(Cell c) => Math.Abs(cell.X - c.X) + Math.Abs(cell.Y - c.Y);
            foreach (var c in cells) if (Dist(c) < Dist(near)) near = c;
            cell = new Vector2I(near.X, near.Y);
        }
        if (cell.X < -ArenaGrid.MarginX || cell.Y < -ArenaGrid.MarginY
            || cell.X >= ArenaGrid.Width + ArenaGrid.MarginX || cell.Y >= ArenaGrid.Height + ArenaGrid.MarginY) return null;
        return (cell, Arena.Grid.GridPointAtWorld(ground));
    }

    /// <summary>The cell <see cref="Pick"/> gives for a screen point (border cells included), or null.</summary>
    public Vector2I? PickCell(Vector2 screen) => Pick(screen)?.Cell;

    /// <summary>
    /// The hover state of a screen point (H5_Game.exe 00544230): over a bar icon (0055dc40) the icon's unit is the hovered
    /// object, the cell is its own (vf 0x40) and the point is the acting unit's position (screen +0x2ac vf 0xa0), so the
    /// cursor, marks, prediction, tooltip and click are those of the stack itself; else the pick on the field.
    /// </summary>
    (Vector2I Cell, Vector2 Point)? HoverPick(Vector2 screen)
    {
        var s = Session.Battle.State;
        if (s.Phase != BattlePhase.Tactics && Hud.AtbActorAt(screen) is int actor)
        {
            Vector2I cell;
            if (Actor.IsHero(actor)) { var (hc, _) = BattleSetup.HeroCells(s, Actor.HeroSide(actor)); cell = new Vector2I(hc.X, hc.Y); }
            else if (s.Unit(actor) is { } u) cell = new Vector2I(u.Pos.X + u.Size - 1, u.Pos.Y + u.Size - 1);
            else return null;
            var point = s.Active is int act && s.Unit(act) is { } me
                ? new Vector2(me.Pos.X + me.Size * 0.5f, me.Pos.Y + me.Size * 0.5f) : new Vector2(cell.X + 0.5f, cell.Y + 0.5f);
            return (cell, point);
        }
        return Hud.IsOverHud(screen) ? null : Pick(screen);
    }

    /// <summary>The actor a hover cell stands for: the living stack there, or the hero whose stand it is.</summary>
    int? HoveredActor(Vector2I? cell)
    {
        if (cell is not { } c) return null;
        var s = Session.Battle.State;
        var at = new Cell(c.X, c.Y);
        if (s.At(at) is { Alive: true, IsObject: false } u) return u.Id;
        for (int side = 0; side < 2; side++)
        {
            if (!_heroes.ContainsKey(side)) continue;
            var (a, b2) = BattleSetup.HeroCells(s, side);
            if (a.Equals(at) || b2.Equals(at)) return Actor.Hero(side);
        }
        return null;
    }

    void UpdateHover()
    {
        var mouse = MousePos;
        if (Hud.AtbActorAt(mouse) == null && Hud.IsOverHud(mouse))
        {
            Hud.SetAtbHovered(null);
            _ghostDest = null;
            UpdateDeployGhost();
            CombatCursors.Set(CombatCursor.Default);
            ShowStaticHighlights(null);
            HighlightUnits(null);
            return;
        }
        // Border cells too: the war machines stand there (exe FUN_00c551f0), and the exe picks without a bounds test.
        var cell = HoverPick(mouse)?.Cell;
        Hud.SetAtbHovered(Session.Battle.State.Phase == BattlePhase.Tactics ? null : HoveredActor(cell));
        if (cell == _lastHover && mouse.DistanceTo(_lastMouse) < 2) return;
        _lastHover = cell;
        _lastMouse = mouse;
        _refusal = null;
        _ghostDest = null;
        var action = Resolve(cell, mouse, out var cursor, out var hl);
        UpdateDeployGhost();
        CombatCursors.Set(cursor);
        DrawFakeCursor(cursor);
        ShowStaticHighlights(hl);
        HighlightUnits(action);
        // Moves show no prediction in the original; attacks, shots, spells and abilities do; a refused
        // spell target shows the refusal reason instead.
        _hoverPrediction = action?.Pred ?? _refusal;
        Hud.SetPrediction(_hoverPrediction);
    }

    /// <summary>The hovered target's prediction; a right-click tooltip carries it underneath (exe FUN_00575430).</summary>
    CombatPredictions.Prediction? _hoverPrediction;

    /// <summary>Refusal text for the hovered target (set by Resolve when it returns no action).</summary>
    CombatPredictions.Prediction? _refusal;

    void ClearHighlights()
    {
        Arena.Overlay.ClearMarks();
        foreach (var v in _units.Values) v.SetHighlight(null);
    }

    static Color? _selectedCreature;

    /// <summary>CombatSelectionDesc SelectedCreature (desc +0xa0, read by 0055c6a0): (0.396, 0.220, 0).</summary>
    static Color SelectedCreatureColor => _selectedCreature ??= LoadSelectedCreature();

    static Color LoadSelectedCreature()
    {
        const string desc = "UI/CombatArena-Heavy/SelectionDesc.(CombatSelectionDesc).xdb";
        var e = Game.Instance.Fs.Exists(desc) ? Game.Instance.Xdb.Load(desc).Root?.Element("SelectedCreature") : null;
        float F(string n) => H5.Core.Data.XmlHelpers.FloatValue(e?.Element(n));
        return new Color(F("x"), F("y"), F("z"));
    }

    /// <summary>
    /// The stacks the hovered action affects glow in SelectedCreature (H5_Game.exe: the selection state's unit list +8,
    /// copied from the hover action's list +0x6c (005498c0 from screen +0x358) that the command builders fill — melee
    /// 00b3b6c0, shot 008cfde0, spell / ability 00982010 — is drawn each frame by 0055c6a0 through the closure 0054d520
    /// handed to the render 0066ca80). Ours: the units an attack / shot strikes (Battle.PredictionTargets), a hero
    /// attack's target, a unit-aimed spell or ability's target, the living stacks on a cell-aimed spell's area; nothing
    /// for moves. setvar combat_highlighting is read into 0055b7f0, an empty function in 3.1, so it gates nothing.
    /// </summary>
    void HighlightUnits(PlannedAction? action)
    {
        var b = Session.Battle;
        var s = b.State;
        var hit = new HashSet<int>();
        switch (action?.Command)
        {
            case AttackCmd ac when s.Unit(ac.UnitId) is { } a && s.Unit(ac.TargetId) is { } t:
                foreach (var (u, _) in b.PredictionTargets(a, t, ac.From, AttackKind.Melee, 0, false)) hit.Add(u.Id);
                break;
            case ShootCmd sc when s.Unit(sc.UnitId) is { } a && s.Unit(sc.TargetId) is { } t:
                foreach (var (u, _) in b.PredictionTargets(a, t, null, AttackKind.Ranged, 0, true)) hit.Add(u.Id);
                break;
            case HeroAttackCmd ha:
                hit.Add(ha.TargetId);
                break;
            case CastSpellCmd cs when cs.TargetId is int st:
                hit.Add(st);
                break;
            case CastSpellCmd cs when cs.Cell is { } cc:
                var area = Battle.AreaCells(cs.Spell, cc);
                if (area.Count == 0) area.Add(cc);
                foreach (var c in area) if (s.InBounds(c) && s.At(c) is { Alive: true } u) hit.Add(u.Id);
                break;
            case UseAbilityCmd ua when ua.TargetId is int at:
                hit.Add(at);
                break;
        }
        foreach (var (id, v) in _units) v.SetHighlight(hit.Contains(id) && !v.Dead ? SelectedCreatureColor : null);
    }

    /// <summary>
    /// Grid marks in the exe's layer order (0055c480): base layer (combat_show_grid), the acting stack's movement area as
    /// passable (combat_show_movement_shade, 0055ba00 kind 6), the hover marks (combat_show_target_shade: destination
    /// = target kind 2 with the stack's size, affected cells kind 4), then the acting stack's own footprint as select
    /// (kind 3, one double quad for size 2). Tactics: the deployment zone's free cells as affected (kind 4) and the cells
    /// under placed stacks as passable target (kind 7), obstacles left out (lists drawn by 0055b810), the carried /
    /// hovered footprint as select.
    /// </summary>
    void ShowStaticHighlights(List<(Cell Low, int Size, CellMark Kind)>? hover)
    {
        ClearHighlights();
        var b = Session.Battle;
        if (MySideToAct() is not int side) return;
        bool movementShade = H5Reborn.Options.OptionsStore.GetBool("combat_show_movement_shade", true);
        bool targetShade = H5Reborn.Options.OptionsStore.GetBool("combat_show_target_shade", true);
        if (b.State.Phase == BattlePhase.Tactics)
        {
            if (targetShade)
            {
                var (minX, maxX) = b.DeployZone(side);
                for (int x = minX; x <= maxX; x++)
                for (int y = 0; y < b.State.Height; y++)
                {
                    var c = new Cell(x, y);
                    if (b.State.Obstacles.Contains(c)) continue;
                    Arena.Overlay.SetMark(new Vector2I(x, y), b.State.At(c) != null ? CellMark.PassableTarget : CellMark.Affected);
                }
            }
            if (_deploySelected is int sel && b.State.Unit(sel) is { } su && su.Alive)
                Arena.Overlay.Mark(new Vector2I(su.Pos.X, su.Pos.Y), su.Size, CellMark.Select);
            if (hover != null) foreach (var (c, n, m) in hover) Arena.Overlay.Mark(new Vector2I(c.X, c.Y), n, m);
            return;
        }
        var la = b.GetLegalActions();
        bool normal = la != null && _mode == InputMode.Normal;
        if (normal && movementShade)
            foreach (var c in la!.Moves) foreach (var fc in Footprint(la.Actor, c)) Arena.Overlay.MarkArea(new Vector2I(fc.X, fc.Y), CellMark.Passable);
        // The selection state's second stack (005498c0: the action's target +0x324, else the stack under the cursor
        // +0x2f4) gets its movement area as passable target (kind 7) unless it is the acting stack or hidden from the
        // acting side (0055cb20 → 00a6af50).
        if (normal && movementShade && hover != null && _rangeStack is int rs && b.State.Unit(rs) is { Alive: true } ru && ru.Id != la!.Actor
            && (!ru.HasEffect(H5.Combat.Fx.Invisible) || b.Controller(ru) == side))
            foreach (var c in b.Reachable(ru).Keys) foreach (var fc in ru.CellsAt(c)) Arena.Overlay.MarkArea(new Vector2I(fc.X, fc.Y), CellMark.PassableTarget);
        if (hover != null && targetShade)
            foreach (var (c, n, m) in hover) if (m != CellMark.Select) Arena.Overlay.Mark(new Vector2I(c.X, c.Y), n, m);
        if (la != null && !la.IsHero && b.State.Unit(la.Actor) is { } au)
            Arena.Overlay.Mark(new Vector2I(au.Pos.X, au.Pos.Y), au.Size, CellMark.Select);
        if (hover != null) foreach (var (c, n, m) in hover) if (m == CellMark.Select) Arena.Overlay.Mark(new Vector2I(c.X, c.Y), n, m);
        // Aimable units last (0055c480, list +0x37c): a shooter's valid shot targets (00548270 → 00af4450 / 00b3b6c0),
        // or in spell targeting every valid target of the spell (00982a00), each with its own size.
        if (targetShade && la != null)
        {
            // Ability mode (00548895..00548962): only a First Aid Tent (war machine type 3) gets its castable entry's valid
            // targets (00982a00).
            IEnumerable<int> aim = _mode == InputMode.Spell && _pendingSpell is { Targeting: Battle.SpellTargeting.Unit or Battle.SpellTargeting.UnitAndCell } psp
                ? psp.Targets
                : _mode == InputMode.Ability && _pendingAbility is { Ability: "FIRST_AID" } tent && b.State.Unit(la.Actor) is { CreatureId: "WAR_MACHINE_FIRST_AID_TENT" }
                    ? tent.Targets
                : _mode == InputMode.Normal && !la.IsHero ? la.Shoot : Enumerable.Empty<int>();
            foreach (var id in aim)
                if (b.State.Unit(id) is { Alive: true } tu) Arena.Overlay.Mark(new Vector2I(tu.Pos.X, tu.Pos.Y), tu.Size, CellMark.Aimable);
        }
    }

    /// <summary>The second stack of the selection state (see ShowStaticHighlights), set by Resolve.</summary>
    int? _rangeStack;

    /// <summary>Deployment cell test (FUN_005762f0): inside the side's deployment rectangle and off obstacles.</summary>
    bool DeployCellValid(int side, Cell c)
    {
        var b = Session.Battle;
        var (minX, maxX) = b.DeployZone(side);
        return b.State.InBounds(c) && c.X >= minX && c.X <= maxX && !b.State.Obstacles.Contains(c);
    }

    /// <summary>
    /// FUN_00576740 → FUN_00576630: for a stack of size n the exe tries anchors cursor + (dx, dy), dx, dy in 0..n−1, the
    /// anchor being the footprint's far corner, and keeps the first whose cells are all valid. In top-left terms the
    /// candidate is cursor + (dx, dy) − (n − 1).
    /// </summary>
    Cell? SnapDeploy(int side, Unit u, Cell cursor)
    {
        int n = u.Size;
        for (int dx = 0; dx < n; dx++)
        for (int dy = 0; dy < n; dy++)
        {
            var tl = new Cell(cursor.X + dx - (n - 1), cursor.Y + dy - (n - 1));
            if (u.CellsAt(tl).All(c => DeployCellValid(side, c))) return tl;
        }
        return null;
    }

    // ---- tactics drag ghost (FUN_005779d0 / FUN_005767a0) ----------------------------------------

    UnitView? _ghost;
    Cell? _ghostDest;

    /// <summary>
    /// While a stack is carried: a translucent copy (alpha 0.5, set instantly) stands on the valid hovered footprint
    /// and is hidden over invalid cells; the carried stack's own model stays at alpha 0.7 (0x3f333333); placed stacks
    /// the drop would send back to the bar are hidden (alpha 0); every other stack is opaque.
    /// </summary>
    void UpdateDeployGhost()
    {
        var s = Session.Battle.State;
        Unit? carried = s.Phase == BattlePhase.Tactics && _deploySelected is int sel ? s.Unit(sel) : null;
        if (carried == null || (_ghost != null && _ghost.UnitId != carried.Id))
        {
            _ghost?.QueueFree();
            _ghost = null;
        }
        if (carried != null && _ghost == null)
        {
            _ghost = new UnitView(carried);
            _ghost.BuildGhost(Arena);
            Arena.AddChild(_ghost);
        }
        var footprint = carried != null && _ghostDest is { } gd ? carried.CellsAt(gd).ToHashSet() : null;
        if (_ghost != null)
        {
            if (footprint != null)
            {
                _ghost.Position = Arena.Grid.StackCenter(new Vector2I(_ghostDest!.Value.X, _ghostDest.Value.Y), carried!.Size);
                _ghost.SetAlpha(0.5f);
            }
            else _ghost.SetAlpha(0f);
        }
        foreach (var v in _units.Values)
        {
            if (v.Dead) continue;
            float a = 1f;
            if (carried != null && s.Unit(v.UnitId) is { } vu && vu.Side == carried.Side && (vu.Alive || vu.Id == carried.Id))
            {
                if (vu.Id == carried.Id) a = 0.7f;
                if (footprint != null && vu.Alive && vu.Cells().Any(footprint.Contains)) a = 0f;
            }
            v.SetAlpha(a);
        }
    }

    IEnumerable<Cell> Footprint(int actor, Cell topLeft)
    {
        int size = Session.Battle.State.Unit(actor)?.Size ?? 1;
        for (int dx = 0; dx < size; dx++) for (int dy = 0; dy < size; dy++) yield return new Cell(topLeft.X + dx, topLeft.Y + dy);
    }

    /// <summary>A command the player would issue by clicking, with a description for the prediction box.</summary>
    const string TeleportPick = "\u0001teleport-pick";

    sealed record PlannedAction(BattleCommand Command, string Kind, int? Target, CombatPredictions.Prediction? Pred = null);

    /// <summary>
    /// The corpse 00b3db60 reports for a cell (hover +8): a dead stack (vf 0x5c) that is no war machine (vf 0x84 = 0) and
    /// occupies the cell, the one with the largest vf 0x20 when several lie there. GAP: vf 0x20 of a dead stack is not
    /// decoded; the largest initial count · power stands in (as for Guardian Angel).
    /// </summary>
    static Unit? CorpseAt(BattleState s, Cell cell) => s.Units
        .Where(u => !u.Alive && !u.Removed && !u.OffField && !u.IsWarMachine && u.Kind == UnitKind.Creature && u.Occupies(cell))
        .OrderByDescending(u => u.DiedOrder).FirstOrDefault();   // 00b3db60: the largest vf 0x20 (Unit.DiedOrder), first on ties

    PlannedAction? Resolve(Vector2I? hoverCell, Vector2 mouse, out CombatCursor cursor, out List<(Cell Low, int Size, CellMark Kind)> hl)
    {
        cursor = CombatCursor.Default;
        hl = new();
        _rangeStack = null;
        if (MySideToAct() is not int side || hoverCell is not { } hc) return null;
        var b = Session.Battle;
        var s = b.State;
        var cell = new Cell(hc.X, hc.Y);
        var occupant = s.At(cell);
        // Off the playable grid only a unit standing there (a war machine) can be the target.
        if (!s.InBounds(cell) && (occupant == null || s.Phase == BattlePhase.Tactics)) return null;
        if (occupant is { Alive: true } && _mode == InputMode.Normal) _rangeStack = occupant.Id;

        if (s.Phase == BattlePhase.Tactics)
        {
            // The cursor stays CURSOR_DEFAULT over the field in tactics (FUN_00540ef0 returns early while tactics is active).
            cursor = CombatCursor.Default;
            // Carrying a stack (FUN_005767a0): the snapped footprint under the cursor, only when valid; the ghost goes
            // there, and stacks under it would go back to the bar on the drop (FUN_00576cd0).
            if (_deploySelected is int sel && s.Unit(sel) is { } su)
            {
                if (SnapDeploy(side, su, cell) is not { } dest) return null;
                _ghostDest = dest;
                hl.Add((dest, su.Size, CellMark.Select));
                return new PlannedAction(new DeployCmd(sel, dest) { Side = side }, "Deploy", null);
            }
            // Not carrying: the footprint of an own placed stack under the cursor, else the cell itself when valid.
            if (occupant != null && occupant.Side == side && !occupant.IsWarMachine && !occupant.IsObject)
                hl.Add((occupant.Pos, occupant.Size, CellMark.Select));
            else if (DeployCellValid(side, cell)) hl.Add((cell, 1, CellMark.Select));
            return null;
        }

        var la = b.GetLegalActions();
        if (la == null) return null;

        if (_mode == InputMode.Spell && _pendingSpell is { } sp)
        {
            // Teleport (00a34270, spell 0x20) is aimed twice (00548270): first the stack — hover kind 10, CURSOR_FINGER
            // (00540ef0: kinds 2 and 10 → cursor 0x31), no action yet — and, once the screen holds it (+0x38c, state
            // 0x100 by 005446c0), the destination: the cast test FUN_00982010 on that stack with the cursor cell, kind 7
            // (CURSOR_CAST), action position = the stack's, destination (+0x48) = the cursor cell, cell list +0x60 = the
            // cursor cell and the stack's own cells (00a77ee0, vf 0xc4 → 00a744f0). The click (00545490, the screen's
            // "win_left_button_up" handler) on kind 10 only stores the hovered stack (0054561c..00545632) — no sound, no
            // command, the spell stays armed; a right click, the options menu, another book pick, Defend / Wait / auto
            // combat and the end of the turn drop it with the armed spell (00542a30). 00540a80 (drop when the picked
            // stack has died) has no caller in the image.
            if (sp.Targeting == Battle.SpellTargeting.UnitAndCell && _teleportUnit is int tu)
            {
                if (s.Unit(tu) is not { Alive: true } moved) { CancelTargeting(); cursor = CombatCursor.Default; return null; }
                // The cursor cell is the stack's anchor, its footprint's maximum corner (00a744f0: anchor − (0..n−1)).
                var low = new Cell(cell.X - (moved.Size - 1), cell.Y - (moved.Size - 1));
                var castT = new CastSpellCmd(la.Actor, sp.Spell, moved.Id, low) { Side = side, Wand = sp.Wand };
                if (!s.InBounds(cell) || !s.InBounds(low) || low == moved.Pos || !CommandAccepted(b, castT)) { cursor = CombatCursor.CantCast; return null; }
                cursor = CombatCursor.Cast;
                // The list +0x60 is drawn cell by cell with mark kind 7 (005498c0 → 0055c480: 0055b810(list, 7); the area
                // list +0x54 gets kind 4).
                hl.Add((cell, 1, CellMark.PassableTarget));
                foreach (var own in moved.Cells()) hl.Add((own, 1, CellMark.PassableTarget));
                return new PlannedAction(castT, SpellName(sp.Spell), moved.Id,
                    CombatPredictions.Spell(b, castT, CombatLogText.Escape(SpellName(sp.Spell)), CombatLogText.Escape(CombatLogText.UnitName(this, moved.Id))));
            }
            switch (sp.Targeting)
            {
                case Battle.SpellTargeting.Unit:
                case Battle.SpellTargeting.UnitAndCell:
                    // The target is the hover state's stack (00544230 → 00b3db60: the living stack on the cell, hover +0);
                    // only when there is none and the spell may select the dead (record +0xce, FUN_00a34650) does
                    // 00548270 take hover +8, the corpse on the cell — 00b3db60 clears it whenever a living stack stands
                    // there, so a corpse under a living stack cannot be aimed at (the living stack is tested and refused).
                    if (occupant == null && Game.Instance.Db.Spell(sp.Spell) is { CanSelectDead: true }) occupant = CorpseAt(s, cell);
                    // A refused target shows the reason in the box with the can't-cast cursor (exe FUN_00982010),
                    // including immune stacks, which the original never lets you pick.
                    string? refusal = occupant == null ? null : b.SpellTargetRefusalKey(la.Actor, side, sp.Spell, sp.Mastery, occupant.Id);
                    if (refusal != null) { _refusal = new CombatPredictions.Prediction(CombatPredictions.Str(refusal), null); cursor = CombatCursor.CantCast; return null; }
                    if (occupant != null && sp.Targets.Contains(occupant.Id) && sp.Targeting == Battle.SpellTargeting.UnitAndCell)
                    {
                        // Kind 10: the pick, not a cast — the click stores the stack (HandleClick).
                        cursor = CombatCursor.Interact;
                        return new PlannedAction(new CastSpellCmd(la.Actor, sp.Spell, occupant.Id, occupant.Pos) { Side = side, Wand = sp.Wand }, TeleportPick, occupant.Id);
                    }
                    if (occupant != null && sp.Targets.Contains(occupant.Id))
                    {
                        // Kind 4 (CURSOR_SHOOT) for spell 0x3c = SPELL_SNIPE_DEAD (00a34250, its one caller 0054872f), 7 otherwise.
                        cursor = sp.Spell == "SPELL_SNIPE_DEAD" ? CombatCursor.Shoot : CombatCursor.Cast;
                        // No cell marks of its own: the target shows the aimable quad every valid target of the armed
                        // spell gets (list +0x37c, kind 5, one double quad for size 2 — 0055c480 / 0055bf10). The
                        // affected-cell list (kind 4, action +0x54) is filled only for area spells (00548270 →
                        // 0097a530 when 00a34670 / 00a33f60).
                        var castU = new CastSpellCmd(la.Actor, sp.Spell, occupant.Id, sp.Targeting == Battle.SpellTargeting.UnitAndCell ? occupant.Pos : null) { Side = side, Wand = sp.Wand };
                        return new PlannedAction(castU, SpellName(sp.Spell), occupant.Id,
                            CombatPredictions.Spell(b, castU, CombatLogText.Escape(SpellName(sp.Spell)), CombatLogText.Escape(CombatLogText.UnitName(this, occupant.Id))));
                    }
                    cursor = CombatCursor.CantCast;
                    return null;
                case Battle.SpellTargeting.Cell:
                    var castC = new CastSpellCmd(la.Actor, sp.Spell, null, cell) { Side = side, Wand = sp.Wand };
                    // The cast test (FUN_00548270 → FUN_00982010) refuses a cell the spell cannot take (an occupied cell
                    // for Arcane Crystal / Summon Hive …): can't-cast cursor, as for a refused stack.
                    if (!s.InBounds(cell) || !CommandAccepted(b, castC)) { cursor = CombatCursor.CantCast; return null; }
                    cursor = CombatCursor.Cast;
                    // Area spells mark the cells they will hit (the engine's area for the spell), others the aimed cell.
                    var area = Battle.AreaCells(sp.Spell, cell);
                    if (area.Count == 0) area.Add(cell);
                    foreach (var ac in area) if (s.InBounds(ac)) hl.Add((ac, 1, CellMark.Affected));
                    return new PlannedAction(castC, SpellName(sp.Spell), null, CombatPredictions.Spell(b, castC, CombatLogText.Escape(SpellName(sp.Spell)), null));
            }
        }
        if (_mode == InputMode.Ability && _pendingAbility is { } ab)
        {
            if (ab.Ability == "CATAPULT_SHOT")
            {
                // Manual catapult aiming (Catapult perk): only fortification cells are targets.
                if (s.Siege != null && b.CatapultTargets().Find(t => t.Blocked.Contains(cell)) is { } bt)
                {
                    cursor = CombatCursor.Ability;
                    foreach (var c in bt.Blocked) hl.Add((c, 1, CellMark.Affected));
                    return new PlannedAction(new UseAbilityCmd(la.Actor, ab.Ability, null, cell) { Side = side }, "Catapult", null);
                }
                cursor = CombatCursor.CantCast;
                return null;
            }
            if (ab.Ability == Ab.Gating)
            {
                // The cursor cell is the gated stack's anchor (its footprint's maximum corner); the cast test is the
                // exe's FUN_00860ce0 (through FUN_00548270 → FUN_00982010).
                if (s.Unit(la.Actor) is not { } gater || !b.CanGateAt(gater.Id, cell)) { cursor = CombatCursor.CantCast; return null; }
                cursor = CombatCursor.Ability;
                hl.Add((new Cell(cell.X - (gater.Size - 1), cell.Y - (gater.Size - 1)), gater.Size, CellMark.Affected));
                var useG = new UseAbilityCmd(la.Actor, ab.Ability, null, cell) { Side = side };
                return new PlannedAction(useG, AbilityName(ab.Ability), null, CombatPredictions.Ability(b, useG, CombatLogText.Escape(AbilityName(ab.Ability)), null));
            }
            if (ab.Targeting == Battle.AbilityTargeting.Cell)
            {
                var useC = new UseAbilityCmd(la.Actor, ab.Ability, null, cell) { Side = side };
                if (!s.InBounds(cell) || !CommandAccepted(b, useC)) { cursor = CombatCursor.CantCast; return null; }
                cursor = CombatCursor.Ability;
                hl.Add((cell, 1, CellMark.Affected));
                return new PlannedAction(useC, ab.Ability, null, CombatPredictions.Ability(b, useC, CombatLogText.Escape(AbilityName(ab.Ability)), null));
            }
            var targetId = occupant?.Id ?? (ab.Targeting == Battle.AbilityTargeting.DeadFriend
                ? s.Units.FirstOrDefault(u => !u.Alive && u.Pos == cell && ab.Targets.Contains(u.Id))?.Id : null);
            if (targetId is int tid && ab.Targets.Contains(tid) && new UseAbilityCmd(la.Actor, ab.Ability, tid) { Side = side } is var useT
                && CommandAccepted(b, useT))
            {
                cursor = CombatCursor.Ability;
                hl.Add((cell, 1, CellMark.Affected));
                return new PlannedAction(useT, ab.Ability, tid, CombatPredictions.Ability(b, useT, CombatLogText.Escape(AbilityName(ab.Ability)),
                    CombatLogText.Escape(CombatLogText.UnitName(this, tid))));
            }
            cursor = CombatCursor.CantCast;
            return null;
        }

        if (la.IsHero)
        {
            if (occupant != null && la.HeroAttack.Contains(occupant.Id))
            {
                cursor = CombatCursor.AttackRight;
                foreach (var c in occupant.Cells()) hl.Add((c, 1, CellMark.Affected));
                return new PlannedAction(new HeroAttackCmd(occupant.Id) { Side = side }, "Hero attack", occupant.Id,
                    CombatPredictions.HeroAttack(b, side, occupant.Id));
            }
            return null;
        }

        var me = s.Unit(la.Actor)!;
        // The catapult aims at a fortification piece with no arming: in the exe the pieces are combat objects, and the
        // hover builder 00548270 gives a stack that can shoot (vf 0x1e0) every object of FUN_00af4450 it may hit as an
        // aimable target (00b3b6c0), whose click is the shot (00b3bfc0 → the catapult's FUN_00b3bb50). Ours armed
        // CATAPULT_SHOT only through the dev hook, so a player could not aim the catapult (e2e G6).
        if (s.Siege != null && la.Abilities.Find(a => a.Ability == "CATAPULT_SHOT") is { } cat
            && b.CatapultTargets().Find(t => t.Blocked.Contains(cell)) is { } piece
            && new UseAbilityCmd(la.Actor, cat.Ability, null, cell) { Side = side } is var catCmd && CommandAccepted(b, catCmd))
        {
            cursor = CombatCursor.Shoot;
            foreach (var c in piece.Blocked) hl.Add((c, 1, CellMark.Affected));
            return new PlannedAction(catCmd, "Catapult", null);
        }
        if (occupant != null && occupant.Side != side && occupant.Alive)
        {
            if (la.Shoot.Contains(occupant.Id))
            {
                // Broken arrow: range penalty, or (sieges) the shot crosses the walls (Battle.WallsHalveShot).
                // Same test as the damage code (exe 00a5c5a0): nearest-cell squared distance > (width/2)^2.
                bool far = (Battle.NearestCellDistanceSq(me, occupant) > (s.Width / 2) * (s.Width / 2) && !me.IsWarMachine
                            && !me.Has("ABILITY_NO_RANGE_PENALTY") && !me.Has("ABILITY_RANGE_PENALTY"))
                           || (s.Siege != null && b.WallsHalveShot(me, occupant));
                cursor = far ? CombatCursor.ShootPenalty : CombatCursor.Shoot;
                // The shot target is marked by the aimable list (kind 5) only; the shot fills no affected cells.
                return new PlannedAction(new ShootCmd(me.Id, occupant.Id) { Side = side }, "Shoot", occupant.Id,
                    CombatPredictions.Attack(b, me.Id, occupant.Id, null, ranged: true));
            }
            // Goblin Thrower is the cyclops' shot (exe 008a4b70 → shot builder 00b3bfc0), no book entry: a hostile stack
            // it may hit shows the shoot cursor. Not next to an enemy: the cyclops' shots are its adjacent goblins
            // (008a4b70 → vf 0x1a4) and, like any shooter, it cannot shoot (vf 0x1e0 = 008a1020: false while flag 1 of
            // field −0x5c is set, vf 0x21c = 008a15b0) when 008a4b70 found an adjacent enemy — it strikes instead (MATCH).
            if (la.Abilities.Find(a => a.Ability == Ab.GoblinThrower) is { } gt && gt.Targets.Contains(occupant.Id)
                && !Battle.AreAdjacent(me, occupant)
                && new UseAbilityCmd(me.Id, Ab.GoblinThrower, occupant.Id) { Side = side } is var throwCmd && CommandAccepted(b, throwCmd))
            {
                cursor = CombatCursor.Shoot;
                return new PlannedAction(throwCmd, AbilityName(Ab.GoblinThrower), occupant.Id,
                    CombatPredictions.Ability(b, throwCmd, CombatLogText.Escape(AbilityName(Ab.GoblinThrower)), CombatLogText.Escape(CombatLogText.UnitName(this, occupant.Id))));
            }
            if (la.Melee.TryGetValue(occupant.Id, out var froms) && froms.Count > 0
                && PickAttackFrom(me, occupant, froms, mouse) is var (from, dir))
            {
                cursor = AttackCursor(dir);
                // The destination mark (kind 2, 0055c480) only where the stack has a path to: not its own cell.
                if (from != me.Pos) hl.Add((from, me.Size, CellMark.Target));
                return new PlannedAction(new AttackCmd(me.Id, occupant.Id, from == me.Pos ? null : from) { Side = side }, "Attack", occupant.Id,
                    CombatPredictions.Attack(b, me.Id, occupant.Id, from, ranged: false));
            }
            cursor = CombatCursor.Default;
            return null;
        }
        // Not a hostile stack (00548270: 004e5790 false — empty ground, the acting stack itself or a friend): the move
        // branch snaps the cursor cell to the first anchor the stack has a path to (FUN_00576630 → FUN_00c53160).
        // The exe takes the hovered stack's cell nearest to the picked point; ours is the cell under the ground point.
        if (occupant == null || occupant.Side == side || !occupant.Alive)
        {
            var moves = la.Moves.ToHashSet();
            if (CursorTargeting.SnapMove(cell, me.Size, moves.Contains) is Cell d)
            {
                cursor = me.Flying ? CombatCursor.Fly : CombatCursor.Move;
                hl.Add((d, me.Size, CellMark.Target));
                return new PlannedAction(new MoveCmd(me.Id, d) { Side = side }, "Move", null);
            }
        }
        return null;
    }

    static double Distance(Unit a, Unit b)
    {
        var (ax, ay) = a.Center; var (bx, by) = b.Center;
        return Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));
    }

    /// <summary>
    /// The attack position from the cursor (FUN_00547e50): the ring of positions round the target (00b3d010), the
    /// sector of the hover angle (00544230: cursor point − target centre) among them (0053e570), that entry when the
    /// attack from it is valid, else the nearest valid one round the ring; plus the action's direction (+0x3c).
    /// The cursor point is the ray's point on the flat pick plane (00544530 reads the ground point), see <see cref="Pick"/>.
    /// </summary>
    (Cell From, int Dir)? PickAttackFrom(Unit me, Unit target, List<Cell> froms, Vector2 mouse)
    {
        var ring = CursorTargeting.AttackRing(target.Pos, target.Size, me.Size);
        var p = HoverPick(mouse)?.Point ?? new Vector2(target.Pos.X + target.Size * 0.5f, target.Pos.Y + target.Size * 0.5f);
        int angle = CursorTargeting.HoverAngle(p.X - (target.Pos.X + target.Size * 0.5), p.Y - (target.Pos.Y + target.Size * 0.5));
        var valid = froms.ToHashSet();
        if (CursorTargeting.PickAttackIndex(angle, ring.Count, i => valid.Contains(ring[i])) is not int idx) return null;
        return (ring[idx], CursorTargeting.AttackDirection(idx, ring.Count));
    }

    /// <summary>The sword cursor for the attack direction (00540ef0 kind 3: sector of direction − camera yaw).</summary>
    CombatCursor AttackCursor(int dir) => CursorTargeting.AttackCursorSector(dir, _camera.Yaw) switch
    {
        0 => CombatCursor.AttackLeft,
        1 => CombatCursor.AttackLeftDown,
        2 => CombatCursor.AttackDown,
        3 => CombatCursor.AttackRightDown,
        4 => CombatCursor.AttackRight,
        5 => CombatCursor.AttackRightUp,
        6 => CombatCursor.AttackUp,
        _ => CombatCursor.AttackLeftUp,
    };

    /// <summary>Stock combat key bindings (input_a2.cfg sections combat_screen / combat_screen_tactic).</summary>
    bool HandleKey(InputEventKey k)
    {
        if (Session is ReplayCombatSession)
        {
            if (!k.Pressed || k.Echo) return false;
            if (Hud.EscMenuOpen && k.Keycode is Key.Escape or Key.E) { Hud.CloseEscMenu(); return true; }
            return !Hud.EscMenuOpen && Hud.ReplayKey(k);
        }
        if (!k.Pressed || k.Echo || k.CtrlPressed) return false;
        bool tactics = Session.Battle.State.Phase == BattlePhase.Tactics;
        // esc_menu section: close_menu 'ESC' / 'E' while the in-game menu is open.
        if (Hud.EscMenuOpen && k.Keycode is Key.Escape or Key.E) { Hud.CloseEscMenu(); return true; }
        switch (k.Keycode)
        {
            case Key.Escape or Key.F4 or Key.F10: Hud.ShowOptions(); return true;
            case Key.Tab when !tactics: Hud.ToggleLogPublic(); return true;
            case Key.Enter or Key.KpEnter or Key.Space when tactics: CmdEndTactics(); return true;
            case Key.A or Key.V when tactics: CmdAutoplace(); return true;   // input_autoplace_army
            case Key.Enter or Key.KpEnter or Key.Space or Key.D when !tactics: CmdDefend(); return true;
            case Key.W when !tactics: CmdWait(); return true;
            case Key.A or Key.V when !tactics: CmdAutoCombat(); return true;
            case Key.R when !tactics: CmdSurrender(); return true;
            case Key.C or Key.S when !tactics: Hud.ToggleSpellsPublic(); return true;
        }
        return false;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (_build != null) return;
        if (e is InputEventKey key && HandleKey(key)) { GetViewport().SetInputAsHandled(); return; }
        if (AtbHoldInput(e)) { GetViewport().SetInputAsHandled(); return; }
        // Camera mouse controls (wheel, right-drag rotate/pitch, middle or CTRL+right-drag pan): CombatCamera.
        if (_camera.HandleInput(e)) { GetViewport().SetInputAsHandled(); return; }
        if (e is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Right } rel)
        {
            // Right click (not a camera drag) shows the small creature tooltip next to the cursor
            // (exe 00575430); repeated right-clicks on the same stack cycle info → info → active
            // effects (click count mod 3; fan manual p.304).
            if (!_camera.RightDragged && !_playing && _mode == InputMode.Normal && HoverPick(rel.Position)?.Cell is { } rc
                && Session.Battle.State.At(new Cell(rc.X, rc.Y)) is { } info && !info.IsObject)
                ShowTooltip(info, rel.Position);
            return;
        }
        if (e is InputEventMouseMotion mm && _tooltip != null && CombatLauncher.TooltipUnit == null && mm.Position.DistanceTo(_tooltipAt) > 24) HideTooltip();
        if (e is not InputEventMouseButton { Pressed: true } mb) return;
        if (mb.ButtonIndex == MouseButton.Left) HideTooltip();
        if (_playing) return;
        var cell = HoverPick(mb.Position)?.Cell;
        if (mb.ButtonIndex == MouseButton.Right)
        {
            if (_mode != InputMode.Normal) CancelTargeting();
            return;
        }
        if (mb.ButtonIndex != MouseButton.Left) return;
        if (MySideToAct() is not int side) return;
        var s = Session.Battle.State;
        if (s.Phase == BattlePhase.Tactics)
        {
            var own = cell is { } tc && s.At(new Cell(tc.X, tc.Y)) is { } o && o.Side == side && !o.IsWarMachine ? o : null;
            // Double click on a placed stack sends it back to the army bar (exe win_left_button_dblclk -> FUN_005784c0).
            if (mb.DoubleClick && own != null)
            {
                _deploySelected = null;
                _dragFrom = null;
                Submit(new ReserveCmd(own.Id) { Side = side });
                GetViewport().SetInputAsHandled();
                return;
            }
            // win_left_button_down -> FUN_005779d0: pick a stack up, or drop the carried one.
            if (_deploySelected == null)
            {
                if (own == null) return;
                _deploySelected = own.Id;
                _dragFrom = own.Pos;
                _lastHover = null;
                ShowStaticHighlights(null);
                return;
            }
        }
        var action = Resolve(cell, mb.Position, out _, out _);
        if (action == null)
        {
            // A drop outside the deployment zone ends the drag (FUN_005779d0 resets the carried entry).
            if (s.Phase == BattlePhase.Tactics) { _deploySelected = null; _dragFrom = null; _lastHover = null; ShowStaticHighlights(null); }
            return;
        }
        if (action.Kind == TeleportPick)
        {
            _teleportUnit = action.Target;
            _lastHover = null;
            GetViewport().SetInputAsHandled();
            return;
        }
        Submit(action.Command);
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Display name of a creature/hero ability id (CombatAbilities texts), the id if unnamed.</summary>
    static string AbilityName(string id) =>
        Game.Instance.Db.Abilities.GetValueOrDefault(id)?.Name is { Length: > 0 } n ? n
        : Game.Instance.Db.Spells.GetValueOrDefault(id)?.Name is { Length: > 0 } sn ? sn
        // Gating has no CombatAbilities record: its name is the spell's (SPELL_ABILITY_GATING, exe 0x9f).
        : Game.Instance.Db.Spells.GetValueOrDefault("SPELL_ABILITY_" + id)?.Name is { Length: > 0 } an ? an : id;

    CreatureTooltip? _tooltip;
    int _tooltipUnit = -1, _tooltipClicks;
    Vector2 _tooltipAt;

    void ShowTooltip(Unit u, Vector2 at)
    {
        _tooltipClicks = u.Id == _tooltipUnit && _tooltip != null ? _tooltipClicks + 1 : 0;
        HideTooltip(keepCount: true);
        _tooltipUnit = u.Id;
        _tooltipAt = at;
        // FUN_00575430 → FUN_005751b0 / FUN_00573dd0: when a prediction text is current, a text tooltip with it is
        // stacked under the creature info in the TOOLTIPS_HOLDER.
        var pred = _hoverPrediction is { } hp && _lastHover is { } lh && Session.Battle.State.At(new Cell(lh.X, lh.Y))?.Id == u.Id ? hp.BoxMarkup : null;
        _tooltip = CreatureTooltip.Build(Session.Battle, u, _tooltipClicks % 3, pred);
        Hud.AddChild(_tooltip);
        // Placement: the tooltip manager's 00885cb0 with the anchor the combat hover source gives for a unit (00546f40):
        // the screen rect of the box of one cell around the unit's cell centre on the ground (006b9610 → 006b9390), its
        // extra raised by the window shower to the tallest of the three click variants (006b7880) — above that rect when
        // the tallest variant fits there, else left of it, else right. UNVERIFIED: which cell a large creature's position
        // (unit +0x14 / +0x18) is (ours: its lowest-index cell).
        float s = _tooltip.UiScale > 0 ? _tooltip.UiScale : 1f;
        float extra = _tooltip.Size.Y;
        for (int v = 0; v < 3; v++)
        {
            if (v == _tooltipClicks % 3) continue;
            var probe = CreatureTooltip.Build(Session.Battle, u, v, pred);
            Hud.AddChild(probe);        // _Ready lays it out
            extra = Math.Max(extra, probe.Size.Y);
            Hud.RemoveChild(probe);
            probe.QueueFree();
        }
        var view = GetViewportRect().Size / s;
        var centre = Arena.Grid.CellCenter(new Vector2I(u.Pos.X, u.Pos.Y));
        const float half = ArenaGrid.TileSize * 0.5f;       // the exe's (1, 1, 1) with its 2 world units per cell
        var pts = new List<(float X, float Y)>(8);
        for (int i = 0; i < 8; i++)
        {
            var corner = centre + new Vector3((i & 4) != 0 ? -half : half, (i & 2) != 0 ? -half : half, (i & 1) != 0 ? -half : half);
            if (Arena.Camera.IsPositionBehind(corner)) continue;
            var p = Arena.Camera.UnprojectPosition(corner) / s;
            pts.Add((p.X, p.Y));
        }
        var anchor = H5.Core.Ui.UiTooltipPlacement.Anchor.OfProjectedPoints(pts, view.X, view.Y, (int)(extra / s));
        var (x, y) = H5.Core.Ui.UiTooltipPlacement.Place((int)(_tooltip.Size.X / s), (int)(_tooltip.Size.Y / s), anchor, at.X / s, at.Y / s,
            view.X, view.Y, (int)view.Y, (int)(view.Y * 4 / 3));
        _tooltip.Position = new Vector2((int)(x * s), (int)(y * s));
    }

    Control? _atbHoldTip, _atbHoldIcon;

    /// <summary>
    /// The right button on an ATB strip icon. 005631a0 gives each strip icon window a NUI::CClickingATBTooltipCreator
    /// (006b7cb0 at 005631c9, vtable 00e34bb8) over the record of the icon's unit (unit vf 0x68 = 008ac990: an
    /// SCreatureInfoTooltip, 0xd4, 004be540) when it has one: as the CClickingTooltipCreator of <see cref="ClickingTooltip"/>
    /// the window takes the right button and the record's window (converter 00575590 → 00575430: the CommonInfo creature
    /// tooltip, with the current prediction under it) is shown while the button is held over the icon; its per-frame update
    /// 006b81c0 is 006b79b0 without the ToFullTooltipDelay step (vf 0x1c = 006b81b0: 0x7fffffff, vf 0x18 = 00412b40: 0),
    /// so the window never moves on to its next level while held. Placed by the window's rect like every clicking tooltip.
    /// Heroes: GAP (the hero's vf 0x68 record not traced; no window here).
    /// </summary>
    bool AtbHoldInput(InputEvent e)
    {
        if (_atbHoldTip != null)
        {
            bool leave = e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: false }
                || (e is InputEventMouseMotion mm && (_atbHoldIcon == null || !IsInstanceValid(_atbHoldIcon) || !_atbHoldIcon.IsVisibleInTree()
                    || !_atbHoldIcon.GetGlobalRect().HasPoint(mm.Position)));
            if (leave) HideAtbHold();
            return e is InputEventMouseButton { ButtonIndex: MouseButton.Right };
        }
        if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } rp
            || Session.Battle.State.Phase == BattlePhase.Tactics || Hud.AtbStripIconAt(rp.Position) is not { } hit
            || Actor.IsHero(hit.Actor) || Session.Battle.State.Unit(hit.Actor) is not { } u) return false;
        HideTooltip();
        var pred = _hoverPrediction is { } hp && HoveredActor(_lastHover) == u.Id ? hp.BoxMarkup : null;
        var tip = CreatureTooltip.Build(Session.Battle, u, 0, pred);
        Hud.AddChild(tip);   // _Ready lays it out
        tip.Position = TooltipManager.PlaceByWindow(hit.Window, tip.Size, rp.Position, tip.UiScale);
        _atbHoldTip = tip;
        _atbHoldIcon = hit.Window;
        GD.Print($"[H5] atb-tooltip hold actor {hit.Actor} at {tip.Position} size {tip.Size}");
        return true;
    }

    void HideAtbHold()
    {
        if (_atbHoldTip != null && IsInstanceValid(_atbHoldTip)) _atbHoldTip.QueueFree();
        _atbHoldTip = null;
        _atbHoldIcon = null;
    }

    void HideTooltip(bool keepCount = false)
    {
        if (_tooltip != null && IsInstanceValid(_tooltip)) _tooltip.QueueFree();
        _tooltip = null;
        if (!keepCount) _tooltipUnit = -1;
    }

    public void Submit(BattleCommand cmd)
    {
        _mode = InputMode.Normal;
        _pendingSpell = null;
        _pendingAbility = null;
        _teleportUnit = null;
        _lastHover = null;
        if (cmd is DeployCmd) { _deploySelected = null; _dragFrom = null; }
        DevSubmitted?.Invoke(cmd);
        Session.Submit(cmd);
        if (Session.LastRejection is { } why) Hud.Log.AddLine($"<body><color=FFFF6040>{CombatLogText.Escape(why)}");
    }

    /// <summary>
    /// An armed ability's (or cell spell's) target passes its own checks (reach, target kind, empty cell…): the exe's cursor runs the
    /// cast test FUN_00548270 → FUN_00982010 on the hovered target and shows the can't-cast cursor when it fails (as for
    /// Gating, 00860ce0); the engine's checks are those tests, so a target the engine would refuse is not offered.
    /// </summary>
    static bool CommandAccepted(Battle b, BattleCommand cmd)
    {
        try { return new Battle(b.Db, b.State.Clone()).Apply(cmd).Ok; }
        catch (Exception) { return false; }
    }

    void CancelTargeting()
    {
        _mode = InputMode.Normal;
        _pendingSpell = null;
        _pendingAbility = null;
        _teleportUnit = null;
        _lastHover = null;
    }

    // ---------------------------------------------------------------- HUD commands

    internal void CmdWait()
    {
        if (MySideToAct() is int side && Session.Battle.GetLegalActions() is { CanWait: true } la)
            Submit(new WaitCmd(la.Actor) { Side = side });
    }

    internal void CmdDefend()
    {
        if (MySideToAct() is int side && Session.Battle.GetLegalActions() is { } la)
        {
            if (la.CanDefend) Submit(new DefendCmd(la.Actor) { Side = side });
            else Submit(new WaitCmd(la.Actor) { Side = side });
        }
    }

    /// <summary>
    /// Tactics "Auto place creatures" (OnJog-StartCombat → autoplace_army, keys A/V; exe FUN_0053e510 →
    /// FUN_00578510 re-runs the start placement for the deploying side).
    /// </summary>
    internal void CmdAutoplace()
    {
        var s = Session.Battle.State;
        if (s.Phase != BattlePhase.Tactics) return;
        foreach (var side in Session.LocalSides)
        {
            if (s.TacticsDone[side]) continue;
            Session.Submit(new AutoplaceCmd { Side = side });
            break;
        }
        _deploySelected = null;
        _dragFrom = null;
        _lastHover = null;
    }

    /// <summary>Where the carried tactics stack was picked up (a field cell or an army bar slot), for drag-and-drop.</summary>
    object? _dragFrom;

    /// <summary>
    /// Tactics army bar clicks (exe FUN_005779d0 with the bar slot under the cursor, FUN_005764a0): pick a stack up, or
    /// drop the carried one on the slot. With the modifier key the split window opens; on a stack of the same creature
    /// the two merge; otherwise the carried stack leaves the field for that slot and swaps slots with its occupant.
    /// </summary>
    void TacticsBarClick(int slot, int side)
    {
        var s = Session.Battle.State;
        int? target = Hud.BarSlots[slot];
        if (_deploySelected is not int sel || s.Unit(sel) is not { } su)
        {
            if (target is int t && s.Unit(t) is { } tu0 && tu0.Side == side) { _deploySelected = t; _dragFrom = slot; _lastHover = null; ShowStaticHighlights(null); }
            return;
        }
        _deploySelected = null;
        _dragFrom = null;
        _lastHover = null;
        var tu = target is int tid ? s.Unit(tid) : null;
        if (Input.IsKeyPressed(Key.Shift))
        {
            if (tu?.Id != su.Id) TacticsSplitDialog.Open(this, Hud, su, tu, side, slot);
        }
        else if (tu != null && tu.Id != su.Id && tu.CreatureId == su.CreatureId)
            Submit(new SplitStackCmd(su.Id, su.Count, tu.Id) { Side = side });
        else
        {
            if (su.Alive) Submit(new ReserveCmd(su.Id) { Side = side });
            int from = Array.IndexOf(Hud.BarSlots, (int?)su.Id);
            if (from >= 0) Hud.BarSlots[from] = tu?.Id == su.Id ? null : tu?.Id;
            Hud.BarSlots[slot] = su.Id;
        }
        Hud.FillPlacementBar();
        ShowStaticHighlights(null);
    }

    public override void _Input(InputEvent e)
    {
        if (_build != null) return;
        if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Left } mb || _playing) return;
        if (Session.Battle.State.Phase != BattlePhase.Tactics || MySideToAct() is not int side) return;
        var slot = Hud.BarSlotAt(mb.Position);
        if (mb.Pressed)
        {
            if (slot is int si && !mb.DoubleClick) { TacticsBarClick(si, side); GetViewport().SetInputAsHandled(); }
            return;
        }
        // Releasing a carried stack somewhere else drops it there (win_left_button_up -> FUN_00577dc0 -> FUN_005779d0).
        if (_dragFrom == null || _deploySelected is not int carried) return;
        if (slot is int rs)
        {
            if (!Equals(_dragFrom, rs)) { TacticsBarClick(rs, side); GetViewport().SetInputAsHandled(); }
            return;
        }
        if (PickCell(mb.Position) is not { } rc || !ArenaGrid.InBounds(rc)) return;
        var at = new Cell(rc.X, rc.Y);
        if (Session.Battle.State.Unit(carried) is { Alive: true } cu && cu.Occupies(at)) return;   // released where it was picked up
        if (Resolve(rc, mb.Position, out _, out _) is { } drop)
        {
            Submit(drop.Command);
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>
    /// Confirm placement and start combat (OnJog-NextCreature → confirm_placement, keys Enter/Space; exe
    /// FUN_00545260). The exe first asks T_NOT_ALL_CREATURES_PLACED when a stack was left off the field;
    /// every stack is placed in this engine, so the confirmation never arises.
    /// </summary>
    internal void CmdEndTactics(bool confirmed = false)
    {
        var s = Session.Battle.State;
        foreach (var side in Session.LocalSides)
        {
            if (s.Phase != BattlePhase.Tactics || s.TacticsDone[side]) continue;
            var stacks = Session.Battle.TacticsStacks(side).ToList();
            // FUN_00541fa0 starts only with a stack on the field (FUN_00576130).
            if (stacks.Count > 0 && stacks.All(u => u.Reserve)) return;
            // FUN_00545260: a stack left in the bar asks T_NOT_ALL_CREATURES_PLACED (Yes/No box, FUN_00679150).
            if (!confirmed && stacks.Any(u => u.Reserve))
            {
                const string texts = "UI/CombatScreen-Heavy/Texts.(WindowRelatedTexts).xdb";
                Options.MessageBoxes.YesNo(Hud, UiGameRoot.RelatedTextAt(texts, "T_NOT_ALL_CREATURES_PLACED_HEADER") ?? "",
                    UiGameRoot.RelatedTextAt(texts, "T_NOT_ALL_CREATURES_PLACED_QUESTION") ?? "", yes => { if (yes) CmdEndTactics(confirmed: true); });
                return;
            }
            Submit(new EndTacticsCmd { Side = side });
            confirmed = false;
        }
    }

    (int Cost, int Gold)? _devRansom;
    /// <summary>Dev override of ransom/gold for the retreat box (--retreat-dialog).</summary>
    internal (int Cost, int Gold)? DevRansom => _devRansom;

    /// <summary>True while battle events are being animated (input locked).</summary>
    internal bool IsPlaying => _playing;
    /// <summary>The input mode's command states (+0x2e0 &amp; 0x188, exe 005446c0): a local side's actor waits and nothing plays.</summary>
    internal bool AwaitsCommand => !_playing && Session.Battle.State.Phase == BattlePhase.Combat && MySideToAct() != null;
    /// <summary>0053eaf0: one of the screen's animations (+0x4fc: only the triple-duel rotators) is busy — a pending army choice.</summary>
    internal bool RotatorBusy => _rotators.Any(r => r.Pending);

    /// <summary>
    /// The retreat button / R key (exe 00542220): opens the stock Flee/Surrender box when allowed (0053feb0 code 0);
    /// refused, it does nothing. MMH 5.5 names its button OnJog-Flee2, so the availability update (00540090 looks up
    /// "OnJog-Flee") misses it: it stays enabled with its data tooltip (RETREAT_NORMAL) and a refused click does nothing.
    /// </summary>
    internal void CmdSurrender()
    {
        if (Session.Ended || RetreatDialog.RefusalCode(this, _playing) != 0) return;
        RetreatDialog.Open(this, Hud);
    }

    internal void CmdAutoCombat()
    {
        // The stock game writes no log line for this (the jog button's own state shows it).
        Autoplay = !Autoplay;
    }

    /// <summary>Legal actions of the stack/hero the local player is acting with, or null.</summary>
    internal LegalActions? MyLegalActions() => MySideToAct() is null ? null : Session.Battle.GetLegalActions();

    internal IReadOnlyList<SpellOption> AvailableSpells()
    {
        if (MySideToAct() is null) return Array.Empty<SpellOption>();
        return (IReadOnlyList<SpellOption>?)Session.Battle.GetLegalActions()?.Spells ?? Array.Empty<SpellOption>();
    }

    internal void ChooseSpell(SpellOption sp)
    {
        if (MySideToAct() is not int side || Session.Battle.GetLegalActions() is not { } la) return;
        if (sp.Targeting == Battle.SpellTargeting.None) { Submit(new CastSpellCmd(la.Actor, sp.Spell) { Side = side, Wand = sp.Wand }); return; }
        _mode = InputMode.Spell;
        _pendingSpell = sp;
        _teleportUnit = null;
        _lastHover = null;
    }

    /// <summary>OnJog-Special: the lone ability (AbilityBook.ButtonFor shows the button only then).</summary>
    internal void CmdSpecial()
    {
        if (MySideToAct() is null || Session.Battle.GetLegalActions() is not { } la) return;
        if (la.Abilities.FirstOrDefault(a => AbilityBook.IsBookAbility(a.Ability)) is { } ab) ChooseAbility(ab);
    }

    /// <summary>Arms (or, untargeted, uses) an ability picked from the Special button or the book.</summary>
    internal void ChooseAbility(AbilityOption ab)
    {
        if (MySideToAct() is not int side || Session.Battle.GetLegalActions() is not { } la) return;
        if (ab.Targeting == Battle.AbilityTargeting.None) { Submit(new UseAbilityCmd(la.Actor, ab.Ability) { Side = side }); return; }
        _mode = InputMode.Ability;
        _pendingAbility = ab;
        _lastHover = null;
    }

    public string SpellName(string id) => Game.Instance.Db.Spell(id)?.Name is { Length: > 0 } n ? n : id;

    // ---------------------------------------------------------------- end

    void ShowResults()
    {
        if (_resultsShown) return;
        _resultsShown = true;
        ClearHighlights();
        CombatCursors.Reset();
        // The results screen replaces the battle input: the last hover's cursor prediction label and any
        // creature tooltip go away with it (no hover state survives into UI/CombatResults).
        HideTooltip();
        _hoverPrediction = null;
        _lastHover = null;
        Hud.SetPrediction(null);
        var (winner, reason) = Session.EndResult!.Value;
        AiThinking.Report();
        GD.Print($"[H5] combat finished: winner side {winner?.ToString() ?? "none"} ({reason}) hash {Session.Battle.State.ComputeHash()} desync={Session.Desynced}");
        Hud.ShowResults(winner, reason);
        if (CombatLauncher.ResultsScreenshot is { } shot)
            GetTree().CreateTimer(1.0, ignoreTimeScale: true).Timeout += () =>
            {
                GetViewport().GetTexture().GetImage().SavePng(shot);
                GD.Print($"[H5] results screenshot {shot}");
            };
        if (QuitWhenDone) GetTree().CreateTimer(2.0, ignoreTimeScale: true).Timeout += () => GetTree().Quit();
    }

    /// <summary>
    /// Set by whoever opened this combat to take over when the player leaves the results
    /// screen (the adventure map resumes instead of returning to the main menu). One-shot.
    /// </summary>
    public static Action<CombatSession>? ReturnHandler;

    /// <summary>
    /// Esc menu → Main menu → Yes (exe 0075aed0): the main menu opens and the whole game is dropped; the battle is
    /// not resolved and no adventure return handler runs. A networked duel goes back to its lobby room as before
    /// (the exe relabels the button "Back to Lobby" and defeats the leaving player, CDefeatPlayerCmd: GAP).
    /// </summary>
    /// <summary>The adventure screen whose battle this is: it waits outside the scene tree until the battle returns.</summary>
    public static Adventure.AdventureScreen? AdventureHost;

    /// <summary>The Esc menu's Load: a battle of a local (single-player or hot-seat) adventure game.</summary>
    internal bool CanLoadGame => AdventureHost is { } host && ReturnHandler != null && !host.Session.IsRemote && !Session.IsNetworked;

    /// <summary>
    /// Loads a save from the battle: the loaded game's adventure screen replaces this one, the battle is dropped
    /// unresolved and the waiting adventure screen of the old game is freed. Returns the error text when the save
    /// cannot be loaded (the battle goes on).
    /// </summary>
    internal string? LoadGame(string fileName)
    {
        if (!CanLoadGame) return null;
        var host = AdventureHost;
        if (Save.SaveManager.Load(fileName) is { } error) return error;
        ReturnHandler = null;
        AdventureHost = null;
        ParkedScene = null;
        Session.Leave();
        Autoplay = false;
        host?.QueueFree();
        return null;
    }

    internal void LeaveToMainMenu()
    {
        ReturnHandler = null;
        DropParkedScene();
        ReturnToMenu();
    }

    /// <summary>
    /// The scene that waits outside the tree for this battle to return (the adventure screen of a local or networked
    /// game). Nobody frees a node outside the tree: dropping the battle without its return handler (Main menu from the
    /// Esc menu, quitting the game) must free it, or the whole adventure world stays in memory for the rest of the run.
    /// </summary>
    public static Node? ParkedScene;

    /// <summary>Frees <see cref="ParkedScene"/> when it is still outside the tree (now: at exit; else queued).</summary>
    public static void DropParkedScene(bool now = false)
    {
        var parked = ParkedScene;
        ParkedScene = null;
        AdventureHost = null;
        if (parked == null || !IsInstanceValid(parked) || parked.IsInsideTree()) return;
        if (now) parked.Free(); else parked.QueueFree();
    }

    internal void ReturnToMenu()
    {
        if (ReturnHandler is { } handler)
        {
            ReturnHandler = null;
            Session.Leave();
            CombatCursors.Reset();
            Autoplay = false;
            handler(Session);
            return;
        }
        // A networked duel returns to its lobby room (the server keeps the room after the
        // game ends), like the original's MP flow; local games go back to the main menu.
        if (Session.IsNetworked && Ui.Net.LobbyService.Instance.Room is { } room) MainMenu.ReturnScreen = room.Mode == "triple" ? "triplewait" : "wait";
        Session.Leave();
        CombatCursors.Reset();
        Autoplay = false;
        GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
    }

    public override void _ExitTree()
    {
        CombatCursors.Reset();
        _build?.Dispose();
        _build = null;
    }
}
