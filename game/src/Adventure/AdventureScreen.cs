using Godot;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using BattleState = H5.Combat.BattleState;
using H5Reborn.Combat;
using H5Reborn.Render;
using H5Reborn.Ui;
using HeroState = H5.Adventure.State.HeroState;

namespace H5Reborn.Adventure;

/// <summary>
/// The adventure map screen: 3D map (<see cref="AdvWorld"/>), original HUD
/// (<see cref="AdvHud"/>), the stock mouse behaviour (hover plots a path with the
/// original markers and day-count cursors; clicking a plotted destination again, or
/// Space, sends the hero), sequential playback of engine events (hero walks, pickups,
/// captures, level-ups, choices, battles on the combat screen) and the turn cycle
/// against computer players.
/// </summary>
public partial class AdventureScreen : Control
{
    public AdventureSession Session { get; }
    public AdvWorld World { get; private set; } = null!;
    public AdvHud Hud { get; private set; } = null!;
    public int SelectedHeroId { get; private set; } = -1;

    Tile? _plotted;               // destination of the currently shown path
    /// <summary>
    /// Each hero's route (the exe keeps it on the hero: MB_Move_Hero 00599bd0 → 006049d0 moves the selected hero along
    /// hero vf 0x1c, its stored path). Kept after a move that ends short of the destination, shown again when the hero is
    /// selected, so Space continues it on later turns. Stored as the destination and re-pathed (see AUDIT_INPUT).
    /// </summary>
    bool _routeDirty;             // re-show the selected hero's kept route once the move has played
    Tile? _hover;
    bool _playing;                // an event is being animated
    int _modal;                   // open dialogs
    /// <summary>Dev scripts (UiScript `soak`): a box or dialog is open over the map.</summary>
    internal bool DevModal => _modal > 0;
    /// <summary>Dev scripts: nothing plays and no box is open (a player's input would be taken now).</summary>
    /// <summary>Dev scripts: an event's play waits on a window of its own in place of the HUD (a dwelling's hire window, a market).</summary>
    internal bool DevWindowOpen => IsLoaded && _playing && _modal == 0 && Session.PendingEvents == 0 && !Hud.Visible;
    internal string DevState => $"loaded={IsLoaded} playing={_playing} modal={_modal} pending={Session.PendingEvents} choice={Session.S.Choice?.Kind ?? "none"}";
    internal bool DevIdle => IsLoaded && !_playing && _modal == 0 && Session.PendingEvents == 0;
    Control _dialogLayer = null!;
    /// <summary>Layer for modal screens (town, hero); anything in it locks map input.</summary>
    public Control DialogLayer => _dialogLayer;
    Control _flyLayer = null!;
    readonly FlyoffClock _flyoffClock = new();

    /// <summary>Dev/test: the local player's turns are played by the bot (`--adventure-autoplay`).</summary>
    public static bool Autoplay;
    /// <summary>Dev runs that script a visit (`--adventure-visit-test`): message boxes close by themselves like in autoplay
    /// (the first day's start-of-week notice would otherwise hold the visit).</summary>
    public static bool DevAutoCloseBoxes;
    /// <summary>Dev/test: stop after this many days (`--adventure-days=N`).</summary>
    public static int AutoplayDays = 3;

    public AdventureScreen(AdventureSession session)
    {
        Session = session;
        // A computer player's fight against the human waits for this screen (combat screen or quick combat results).
        if (!session.IsRemote) session.ScreenSettlesBattles = true;
        Name = "AdventureScreen";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public static AdventureScreen Open(AdventureSession session)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        tree.CurrentScene?.QueueFree();
        var screen = new AdventureScreen(session);
        tree.Root.AddChild(screen);
        tree.CurrentScene = screen;
        return screen;
    }

    bool _built;

    public override void _Ready()
    {
        // Like the other original screens, the HUD is laid out in real pixels.
        H5Reborn.Settings.VideoSettings.ApplyScaling();
        if (_built) return;
        _built = true;

        // The map is built over several frames behind the stock loading picture (00595565 → 0066c070: UIGameRoot
        // CDBID_TEXTURE_PWL drawn over the whole screen), so the window (the page, in the browser) keeps drawing.
        Dev.LoadTrace.Mark("screen start");
        ShowLoadingPicture();
        World = new AdvWorld(Session) { Staged = true, Visible = false };
        AddChild(World);
        _buildSteps = World.BuildSteps;
        _build = World.Build().GetEnumerator();
    }

    IEnumerator<int>? _build;
    int _buildSteps, _builtSteps, _buildFrames;
    Control? _loadingPicture;
    int _loadingFrames;
    readonly List<Action> _whenLoaded = new();

    /// <summary>The map is built and the HUD is up (see <see cref="WhenLoaded"/>).</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>Share of the map built so far (0..1).</summary>
    public float LoadProgress => IsLoaded ? 1f
        : _warmUp != null ? 0.85f + 0.15f * _warmUpShown / Math.Max(1, _warmUp.Count)
        : _buildSteps > 0 ? 0.85f * Math.Min(1f, _builtSteps / (float)_buildSteps) : 0f;

    /// <summary>Runs an action once the map is built (at once if it is).</summary>
    public void WhenLoaded(Action action)
    {
        if (IsLoaded) action();
        else _whenLoaded.Add(action);
    }

    /// <summary>Time per frame given to building the map (the rest of the frame draws the loading picture).</summary>
    static readonly double BuildBudgetMs = OperatingSystem.IsBrowser() ? 40 : 50;

    /// <summary>Advances the map build; true while it is still running.</summary>
    bool StepBuild()
    {
        if (_warmUp != null) return StepWarmUp();
        if (_build == null) return false;
        if (_buildFrames == 0)
        {
            // The previous screen is freed by now: let go of what only it used before this map loads its own.
            int released = Game.Instance.ReleaseUnused();
            Dev.LoadTrace.Mark($"released {released} unused textures");
        }
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _buildFrames++;
        while (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < BuildBudgetMs)
        {
            if (!_build.MoveNext())
            {
                _build.Dispose();
                _build = null;
                Dev.LoadTrace.Mark($"world ({_builtSteps} steps over {_buildFrames} frames)");
                World.Visible = true;
                _warmUp = World.WarmUpPieces();
                _warmUpLastMs = Time.GetTicksMsec();
                foreach (var n in _warmUp) n.Visible = false;
                return true;
            }
            _builtSteps++;
        }
        return true;
    }

    List<Node3D>? _warmUp;
    int _warmUpShown, _warmUpBatch = 1;
    ulong _warmUpLastMs;

    /// <summary>
    /// After the build: the map's pieces come back into view a few per frame behind the loading picture (see
    /// <see cref="AdvWorld.WarmUpPieces"/>); the batch grows while frames stay short and shrinks after a long one.
    /// </summary>
    bool StepWarmUp()
    {
        ulong now = Time.GetTicksMsec();
        if (_warmUpLastMs > 0 && now - _warmUpLastMs > 1000 && Dev.LoadTrace.Enabled)
            GD.Print($"[H5] load: warm-up frame {now - _warmUpLastMs} ms after showing {(_warmUpShown == 0 ? "the empty map" : string.Join(", ", _warmUp!.Skip(_warmUpShown - _warmUpBatch).Take(_warmUpBatch).Select(n => n.Name.ToString()).Take(8)))}");
        if (_warmUpShown > 0) _warmUpBatch = now - _warmUpLastMs > 250 ? Math.Max(1, _warmUpBatch / 2) : Math.Min(256, _warmUpBatch * 2);
        _warmUpLastMs = now;
        if (_warmUpShown >= _warmUp!.Count)
        {
            Dev.LoadTrace.Mark($"warm-up ({_warmUp.Count} pieces)");
            _warmUp = null;
            FinishBuild();
            return false;
        }
        for (int i = 0; i < _warmUpBatch && _warmUpShown < _warmUp.Count; i++) _warmUp[_warmUpShown++].Visible = true;
        return true;
    }

    void ShowLoadingPicture()
    {
        var picture = new Control { Name = "LoadingPicture", AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Stop, ZIndex = 100 };
        picture.AddChild(new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });
        if (Ui.UiGameRoot.Texture("CDBID_TEXTURE_PWL") is { } path && Game.Instance.LoadTexture(path) is { } tex)
            picture.AddChild(new TextureRect
            {
                Texture = tex, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            });
        AddChild(picture);
        _loadingPicture = picture;
    }

    void FinishBuild()
    {
        Audio.AdventureAudio.Attach(this);
        // Flying signs are drawn by the screen's scene pass (0066ca80 → 006702b0, inside the UI visitor's push 00838290 /
        // pop vf 0x34), before the screen's windows: every HUD window lies over them (as the combat plaques / signs).
        _flyLayer = new Control { Name = "FlyTexts", AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_flyLayer);
        Hud = new AdvHud(this);
        AddChild(Hud);
        Dev.LoadTrace.Mark("hud");
        Announcements = new AnnouncementBoxes();
        AddChild(Announcements);
        _dialogLayer = new Control { Name = "Dialogs", AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_dialogLayer);
        _dialogLayer.ChildEnteredTree += _ => _modal++;
        _dialogLayer.ChildExitingTree += _ => _modal--;

        var first = MyHeroes().FirstOrDefault();
        if (first != null) Select(first);
        else if (MyTowns().FirstOrDefault() is { } town) World.Camera.CenterOn(town.Pos);
        Hud.Refresh();
        // Map scripts and their UI (messages, dialog scenes, objectives); idempotent, campaigns attach too.
        // Map scripts run where the game is simulated: never on a network client (the host runs them).
        if (!Session.IsRemote) Campaign.ScriptUiBridge.Attach(this);
        // The developer console's adventure / cheat commands act on this screen (AdventureScreen.Console.cs).
        AttachConsole();
        // Quicksave/quickload, save/load keys and autosave (game/src/Save).
        Save.SaveHotkeys.Attach(this);
        // 00598f90 → 0060ecf0: the turn timer view exists only when the world has a time limit (local games).
        if (!Session.IsRemote && Session.TimeLimitMinutes > 0)
        {
            _turnTimer = new TurnTimerView(Session.TimeLimitMinutes);
            AddChild(_turnTimer);
            MoveChild(_turnTimer, _dialogLayer.GetIndex());
            if (Session.IsHumanTurn) _turnTimer.NewTurn();
            // 008dce20: a human's arrival does nothing with less than 1000 ms of the turn left (CWorld vf 0x1c4).
            var timer = _turnTimer;
            Session.Game.ArrivalRefused = h => Session.S.Players.Find(p => p.Index == h.Owner) is { Human: true } && timer.TimeLeftMs < 1000;
        }
        // Registered in _EnterTree once the HUD exists (deferred); the HUD is made only now.
        RegisterAdvInput();
        // The loading picture stays over the first frame of the map (its shaders and uploads).
        if (_loadingPicture != null) MoveChild(_loadingPicture, GetChildCount() - 1);
        // What of the previous screen was still referenced on the first build frame (a flow of it that was still running:
        // the dialog chain or autoplay loop that asked for the load) is unreachable by now. Collect it behind the loading
        // picture: left to a later full collection, the old map's meshes and textures stayed for the next minutes
        // (A1SM4 autoplay: +190 MB engine memory after each quickload, released one load late).
        Game.CollectFreed();
        IsLoaded = true;
        Dev.LoadTrace.Mark("screen ready");
        Dev.LoadTrace.Summary("adventure");
        if (Dev.LoadTrace.Enabled) TraceFirstFrames();
        var pending = _whenLoaded.ToArray();
        _whenLoaded.Clear();
        foreach (var a in pending) a();
    }

    /// <summary>Removes the loading picture once the map has been drawn.</summary>
    void StepLoadingPicture()
    {
        if (_loadingPicture == null || ++_loadingFrames < 3) return;
        _loadingPicture.QueueFree();
        _loadingPicture = null;
    }

    async void TraceFirstFrames()
    {
        for (int i = 1; i <= 3; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Dev.LoadTrace.Mark($"frame {i}");
        }
    }

    TurnTimerView? _turnTimer;
    /// <summary>The chat line of a network game (null otherwise).</summary>
    public MapChat? Chat;

    /// <summary>
    /// CFreezeTurnTimerForUICmd: the screen freezes the turn timer while a dialog scene is open (005f15d0 / 005f1620);
    /// local games only (0098c550 ignores it in network games, where no timer view exists here).
    /// </summary>
    public void FreezeTurnTimer(bool frozen)
    {
        if (_turnTimer != null) _turnTimer.Timer.Frozen = frozen;
    }
    ulong _battleStartMs;

    // ---------------------------------------------------------------- state helpers

    public List<HeroState> MyHeroes() =>
        Session.S.Heroes.Where(h => h.Alive && h.Owner == Session.Human.Index && !h.Garrisoned).ToList();

    /// <summary>The player's town list (player vf 0xc4, read by index by the interface's 006044d0): his map towns, then
    /// the towns he owns on no floor (AdvState.UnplacedTowns).</summary>
    public List<TownState> MyTowns() => Session.Game.TownsOf(Session.Human.Index).ToList();

    HeroState? Selected => SelectedHeroId >= 0 ? Session.S.Hero(SelectedHeroId) : null;

    /// <summary>The interface's selected town per player (record +4 of the per-player 0x1c records at interface +0x24,
    /// indexed by the player, vf 0x2c), as the town's object key; absent = empty.</summary>
    readonly Dictionary<int, int> _selectedTown = new();

    /// <summary>
    /// The interface's selected town (00603880). 00594990: a town that is gone or no longer the player's (town vf 0xbc
    /// against vf 0x2c, 00603580) is replaced by index 0 of the player's town list (006044d0(0)); 00606cc0: an empty
    /// slot takes the player's main town (player vf 4) when it is his, else the first of the list (vf 0xc4).
    /// </summary>
    public TownState? SelectedTown()
    {
        int me = Session.Human.Index;
        var towns = MyTowns();
        TownState? t;
        if (_selectedTown.TryGetValue(me, out int key)) t = towns.Find(x => x.Object == key) ?? towns.FirstOrDefault();
        else t = Session.Game.MainTownOf(me) is { } main && main.Owner == me ? main : towns.FirstOrDefault();
        if (t != null) _selectedTown[me] = t.Object; else _selectedTown.Remove(me);
        return t;
    }

    /// <summary>00604470 / 006044d0: the town becomes the interface's selected town.</summary>
    void SetSelectedTown(TownState t) => _selectedTown[Session.Human.Index] = t.Object;

    /// <summary>Dev: whether the map refuses input now (`--adventure-click` waits for it).</summary>
    public bool DevInputLocked => InputLocked;
    bool InputLocked => !IsLoaded || _playing || _modal > 0 || !Session.IsHumanTurn || Session.PendingEvents > 0 || Autoplay || Session.ComputerTurnsRunning;

    void Select(HeroState h)
    {
        SelectedHeroId = h.Id;
        _plotted = null;
        World.ClearPath();
        if (h.Pos.Floor != World.Floor) World.SetFloor(h.Pos.Floor);
        World.Camera.CenterOn(h.Pos);
        World.ShowSelection(h);
        ShowKeptRoute(h);
        Hud.Refresh();
    }

    /// <summary>
    /// Shows the hero's stored walk path again (selection, start of turn, after a move that stopped short): the path
    /// itself (<see cref="HeroState.WalkPath"/>, kept by the hero and saved with the game), not a new search.
    /// </summary>
    void ShowKeptRoute(HeroState h)
    {
        if (h.WalkPath is not { Count: > 1 } wp || wp[0] != h.Pos || !h.Alive || h.Owner != Session.Human.Index) return;
        if (wp[^1].Floor != World.Floor) return;
        ShowRoute(h, wp);
        _plotted = wp[^1];
    }


    /// <summary>The kingdom overview's Cast (MissionBoxScreen.CastFrom, 005b3d00): selects the hero before its book opens.</summary>
    public void SelectForSpellbook(HeroState h) => Select(h);

    public void SelectHeroAt(int i)
    {
        var heroes = MyHeroes();
        if (i >= 0 && i < heroes.Count) Select(heroes[i]);
    }

    /// <summary>
    /// 00606b50: the interface's selected hero is set (or cleared) without moving the camera; the town screen hands its
    /// visiting hero over with it (TownScreen.HandOverVisitor).
    /// </summary>
    public void TownHandsOverHero(HeroState? h)
    {
        if ((h?.Id ?? -1) == SelectedHeroId) return;
        SelectedHeroId = h?.Id ?? -1;
        _plotted = null;
        World.ClearPath();
        World.ShowSelection(h);
        if (h != null) ShowKeptRoute(h);
        Hud.Refresh();
    }

    /// <summary>
    /// The adventure interface's "exit_town" observer 00599b80 (the town screen's exit 006161f0 sends the message with
    /// the town's index in the player's town list, 00613940): the selection is checked (00607d30 → 00606cc0: with no
    /// hero selected — or one who holds a garrison, 00603910 / 00b4c270 — the first hero of the player's list who holds none is taken), the town becomes the selected
    /// town (006044d0) and the camera goes to the selected hero, or to the town when no hero is selected (00595360:
    /// the object's floor, vf 0xac, then its position, vf 0xa0). The candidates are Adventure.SelectionCandidate's.
    /// </summary>
    public void TownExited(TownState town)
    {
        // 00603910: no selected hero, or one that holds a town's garrison (00b4c270) → cleared, then 00606cc0's candidates.
        if (Selected is not { Alive: true, Garrisoned: false }) TownHandsOverHero(Session.Game.SelectionCandidate(Session.Human.Index));
        if (town.Owner == Session.Human.Index) SetSelectedTown(town);   // 006044d0(the town's index in the list)
        var at = Selected is { Alive: true } h ? h.Pos : town.Pos;
        if (at.Floor != World.Floor) World.SetFloor(at.Floor);
        World.Camera.CenterOn(at);
    }

    public void SelectTownAt(int i)
    {
        var towns = MyTowns();
        if (i < 0 || i >= towns.Count) return;
        var t = towns[i];
        SetSelectedTown(t);   // the town button / input_select_town_NN: 0058c360 → 006044d0(index)
        if (t.Pos.Floor != World.Floor) World.SetFloor(t.Pos.Floor);
        World.Camera.CenterOn(t.Pos);
    }

    // ---------------------------------------------------------------- jog dial actions

    public void NextHero()
    {
        if (InputLocked) return;
        var heroes = MyHeroes();
        if (heroes.Count == 0) return;
        int i = heroes.FindIndex(h => h.Id == SelectedHeroId);
        // Next hero that can still move, like the original's MB_Next_Hero.
        for (int k = 1; k <= heroes.Count; k++)
        {
            var h = heroes[(i + k + heroes.Count) % heroes.Count];
            if (h.MovePoints > 0 || k == heroes.Count) { Select(h); return; }
        }
    }

    /// <summary>
    /// MB_Move_Hero (Space / the HUD button, 00599bd0): wakes the selected hero if it sleeps (hero list vf 0x3c / 0x38(hero, 0)),
    /// then moves it along its route (006049d0) — the one shown, or the one kept from an earlier turn.
    /// </summary>
    /// <summary>MB_Move_Hero in ghost mode (state 2: 006049d0 takes the selected ghost); true = handled.</summary>
    public Func<bool>? GhostGo { get; set; }

    public void MoveSelectedHero()
    {
        if (GhostGo?.Invoke() == true) return;
        if (InputLocked || Selected is not { } h) return;
        if (_sleepingHeroes.Remove(h.Id)) Hud.Refresh();
        Tile? dest = _plotted ?? (h.WalkPath is { Count: > 1 } wp ? wp[^1] : null);
        if (dest is not { } d) return;
        SendMove(h, d);
    }

    public void FlipFloor()
    {
        if (_modal > 0 || !Session.Map.HasUnderground) return;
        World.SetFloor(1 - World.Floor);
        World.ClearPath();
        _plotted = null;
        Hud.Refresh();
    }

    public void EndTurn()
    {
        if (InputLocked) return;
        EndTurnNow();
    }

    void EndTurnNow()
    {
        World.ClearPath();
        _plotted = null;
        var r = Session.Apply(new EndTurnCmd());
        if (!r.Ok) return;
        RunComputerTurns();
    }

    void RunComputerTurns()
    {
        if (Session.S.Finished || Session.IsHumanTurn || Session.ComputerTurnsRunning) return;
        Hud.ShowEnemyTurn(Session.Game.Current.Index);
        // The computer turns are pumped from _Process, AiSliceMs per frame (the exe's AI pump, 0086dd40), on the desktop
        // and in the browser alike, so the picture keeps moving. Nothing else runs in between (no event playback, no
        // map input); their events then play back in order.
        Session.StartComputerTurns(MaxComputerTurnsAtOnce);
        _aiPlayer = Session.S.CurrentPlayer;
    }

    const int MaxComputerTurnsAtOnce = 16;
    /// <summary>
    /// The AI's work per frame (ms): DAT_00f440d4, the exe's pump slice. Dev (`--adventure-ai-slice=MS`) for
    /// measurements: 0 = every computer turn of the batch in one frame (the desktop before the pump), −1 = one whole
    /// computer turn per frame (the browser before the pump).
    /// </summary>
    public static double AiSliceMs = H5.Adventure.AI.AdventureAiTurn.SliceMs;
    int _aiPlayer = -1;

    /// <summary>Pumps the running computer turns for one frame; true while they run.</summary>
    bool StepComputerTurns()
    {
        if (!Session.ComputerTurnsRunning) return false;
        // A computer player's fight against the human is the screen's to settle (StartBattle from the idle path).
        if (Session.AiWaitingBattle) return false;
        ulong t0 = Time.GetTicksUsec();
        bool running = Session.PumpComputerTurns(AiSliceMs > 0 ? AiSliceMs : double.PositiveInfinity, stopAfterTurn: AiSliceMs < 0);
        AiFrameStats.Pumped((Time.GetTicksUsec() - t0) / 1000.0);
        if (running && Session.S.CurrentPlayer != _aiPlayer)
        {
            _aiPlayer = Session.S.CurrentPlayer;
            Hud.ShowEnemyTurn(_aiPlayer);
        }
        if (!running) AiFrameStats.Report();
        return true;
    }

    public void ShowEscMenu()
    {
        if (_modal > 0) return;
        // The stock in-game menu (UI/EscMenu) with Save/Load (game/src/Save).
        Save.InGameMenu.Show(this, ReturnToMainMenu);
    }

    /// <summary>The information box (UI/MissionObjectives) on its objectives page.</summary>
    public void ShowScenarioInfo() => ShowMissionBox("TabObjectives");

    /// <summary>Opens UI/MissionObjectives on a tab (TabObjectives, TabLog or TabKingdom).</summary>
    public void ShowMissionBox(string tab)
    {
        if (_modal > 0 || GetNodeOrNull("MissionBox") != null) return;
        AddChild(new MissionBoxScreen(this, tab));
    }

    /// <summary>The puzzle map of the Tear of Asha (UI/PuzzleMap).</summary>
    public void ShowPuzzleMap()
    {
        if (_modal > 0 || GetNodeOrNull("PuzzleMap") != null) return;
        AddChild(new PuzzleMapScreen(this));
    }

    /// <summary>The local player is in ghost mode (exe: player +0x3c vf 0x44 == 2, tested by 00603560 / 005b21d0).</summary>
    internal bool InGhostMode => GetNodeOrNull<AdvNet.GhostController>("GhostController")?.IsActive == true;

    AdvNet.GhostController? Ghosts => GetNodeOrNull<AdvNet.GhostController>("GhostController");

    /// <summary>
    /// The JogDialButton message (0058fa20; GhostGuard sends it too, IntParam 1): in ghost mode the ghost guard (005a56a0:
    /// targeting spell 0xF3 SPELL_GHOST_GUARD with the active ghost), else the end of the turn.
    /// </summary>
    public void JogDialButton()
    {
        if (InGhostMode) { Ghosts!.BeginCast(AdvNet.GhostController.SpellGuard); return; }
        // 0058fa20: with the movement_reminder option (user_a2.cfg, registered by 005a00a0 at 00f33bc7) and a hero of
        // the player still able to move (0058dff0), 005a46e0 asks T_EOT_CONFIRMATION_TITLE / _TEXT (the screen's related
        // texts, box 00679150(1, 0, …)) instead; yes (vtable 00e23024 → 005a5ab0) ends the turn (00604e80), no
        // (00e23028 → 005a47c0) selects that hero (00606b50) and centres on it.
        if (!InputLocked && Options.OptionsStore.GetBool("movement_reminder") && ReminderHero() is { } idle)
        {
            const string texts = "UI/AdventureScreen-heavy/Texts.(WindowRelatedTexts).xdb";
            AdvDialogs.YesNo(_dialogLayer, UiGameRoot.RelatedTextAt(texts, "T_EOT_CONFIRMATION_TITLE") ?? "",
                UiGameRoot.RelatedTextAt(texts, "T_EOT_CONFIRMATION_TEXT") ?? "", null, yes =>
                {
                    // (the box is still counted in _modal until its node leaves the tree: InputLocked without that)
                    if (yes && IsLoaded && !_playing && Session.IsHumanTurn && Session.PendingEvents == 0 && !Autoplay && !Session.ComputerTurnsRunning) EndTurnNow();
                    else if (MyHeroes().Any(h => h.Id == idle.Id)) Select(idle);
                });
            return;
        }
        EndTurn();
    }

    /// <summary>
    /// 0058dff0: the first of the player's heroes (player vf 0xc0, world vf 0x100 → the CAdvMapHero) that is still a live
    /// object (0058e04d: the top bit of the first virtual base's +4 word, taken as the Nival CObjectBase ref word's "destroyed" bit
    /// — ours: living heroes only), whose movable (third virtual base, vtable 00e54274) vf 0x48 = 008e5120 →
    /// 008dad60 holds (<see cref="AdvHud.CanMove"/>, as Next Hero) and that is not asleep (+0x5f0 vf 0x3c, the
    /// sleep_wake_hero set of 0058c3a0).
    /// </summary>
    HeroState? ReminderHero() => MyHeroes().FirstOrDefault(h => AdvHud.CanMove(Session.Game, h) && !_sleepingHeroes.Contains(h.Id));

    /// <summary>The SpellBookWindow message (00597990): in ghost mode the dispel (00604e20 cancels, 00604f80 aims 0xF2), else the book.</summary>
    public void SpellBookButton()
    {
        if (InGhostMode) { Ghosts!.CancelCast(); Ghosts.BeginCast(AdvNet.GhostController.SpellDispel); return; }
        OpenAdventureSpellbook();
    }

    /// <summary>input_adv_show_kingdom_overview (K, 0058c810): as "information" (0058c710) but not in ghost mode (005b21d0); tab 2.</summary>
    public void KingdomOverviewKey()
    {
        if (InGhostMode) return;
        ShowMissionBox("TabKingdom");
    }

    /// <summary>
    /// input_open_puzzle_map (P, 0058c8a0): only when the screen is idle (00603360: +0x44 == 0) and the world has a
    /// puzzle map (world vf 0x108 = 0098cf90 → +0x124, set by 009960e0 only when the map holds a Tear of Asha).
    /// </summary>
    public void PuzzleMapKey()
    {
        if (Session.S.Grail == null) return;
        ShowPuzzleMap();
    }

    /// <summary>adv_dig (005a4860): only when the dig check (0098ec30 byte 0) passes, asks (stock dig_graal texts) and digs
    /// with the selected hero; otherwise nothing happens.</summary>
    public void DigWithSelected()
    {
        if (_modal > 0 || Selected is not { } hero || !Session.IsHumanTurn || !Session.Game.CanDig(hero)) return;
        string T(string file, string fallback) => AdvTexts.Get($"UI/AdventureScreen-heavy/{file}") is { Length: > 0 } t ? t : fallback;
        AdvDialogs.YesNo(_dialogLayer, T("dig_graal_header.txt", "Dig for the Tear of Asha"), T("dig_graal_confirmation.txt", "Do you want to dig?"), null, yes =>
        {
            if (!yes) return;
            var r = Session.Apply(new DigCmd(hero.Id) { Player = Session.Human.Index });
            // Refusals carry the exe's RPGRoot text id (GRAAL_TRY_ON_CLEAR, GRAAL_NOT_ENOUGH_MOVEMENT).
            if (!r.Ok) Message(T("dig_graal_header.txt", "Dig for the Tear of Asha"), AdvTexts.Rpg(r.Error ?? "") is { Length: > 0 } why ? why : r.Error ?? "");
            Hud.Refresh();
        });
    }

    internal static string GoalText(string kind) => kind switch
    {
        "OBJECTIVE_KIND_DEFEAT_ALL" => "Defeat all enemies",
        _ => kind.Replace("OBJECTIVE_KIND_", "").Replace('_', ' ').ToLowerInvariant(),
    };

    public void Message(string title, string text, Texture2D? face = null, Action? onClose = null) =>
        AdvDialogs.Message(_dialogLayer, title, text, face, onClose);

    void ReturnToMainMenu()
    {
        AdvCursors.Reset();
        if (Session.IsRemote) Ui.Net.LobbyService.Instance.LeaveGame();
        if (Profiles.HallOfFame.Pending != null) MainMenu.ReturnScreen = "halloffame";
        GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
    }

    // ---------------------------------------------------------------- mouse

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsLoaded) return;
        // Audited input (game/src/Input/AdventureScreen.Input.cs): input_a2.cfg keys, manual click table.
        if (HandleAdvInput(e)) return;
        if (e is InputEventKey { Pressed: true, Echo: false } k)
        {
            switch (k.Keycode)
            {
                case Key.Space: MoveSelectedHero(); break;
                case Key.N or Key.Tab: NextHero(); break;
                case Key.U or Key.T when !k.CtrlPressed: FlipFloor(); break;
                case Key.Enter or Key.KpEnter or Key.E when _modal == 0: EndTurn(); break;
                case Key.Escape or Key.F10 when _modal == 0: ShowEscMenu(); break;
                case >= Key.Key1 and <= Key.Key8 when !k.CtrlPressed: SelectHeroAt((int)(k.Keycode - Key.Key1)); break;
                case >= Key.Key1 and <= Key.Key8 when k.CtrlPressed: SelectTownAt((int)(k.Keycode - Key.Key1)); break;
            }
            return;
        }
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } mb && !mb.CtrlPressed)
        {
            if (TileAt(mb.Position) is { } tile) Click(tile, mb.DoubleClick);
        }
    }

    Tile? TileAt(Vector2 screen) =>
        World.TileAtRay(World.Camera.ProjectRayOrigin(screen), World.Camera.ProjectRayNormal(screen));

    AdvNet.HotSeatController? _hotSeat;

    /// <summary>
    /// A single-player win enters the Hall of Fame (007760e0 → 0068a740 → 0068ed10, not for campaign missions, network or
    /// hot-seat games here): points from the world's 0-based day counter, the map's size (007c4ef0 of its tiles) and the
    /// UI difficulty (00a33780 of world +0x4c) by 0068d3e0; the entry is the map (size short name, map name); the result
    /// keeps the day counter. A result that stays opens the Hall of Fame after the game (0068a200 → CCreateHallOfFameScreen).
    /// </summary>
    void RecordHallOfFame()
    {
        if (Session.IsRemote || Session.IsHotSeat || Campaign.CampaignFlow.Active != null) return;
        var hof = Profiles.HallOfFame.Data;
        int size = hof.SizeOf(Session.Map.TilesX, Session.Map.TilesY);
        var entry = new Profiles.HallOfFame.Entry
        {
            Name = Profiles.ProfileManager.CurrentName,
            Days = Session.S.Day - 1,
            Points = hof.Points(Session.S.Day - 1, size, Session.S.Difficulty),
            Info = hof.SizeShort(size),
            Scenario = Session.Map.Name,
        };
        // A new map entry starts with UIGameRoot's SingleDefaultResults on its one map (0068dc10).
        var defaults = hof.DefaultResults(hof.SingleDefaults, new[] { size }, false, entry.Info, entry.Scenario);
        if (Profiles.HallOfFame.Record(entry, defaults) is var rank and >= 0) Profiles.HallOfFame.Pending = (false, Profiles.HallOfFame.LabelOf(entry), rank);
    }

    /// <summary>An aimed adventure spell waiting for its target tile (Instant Travel), with its caster.</summary>
    (int Hero, string Spell)? _pendingSpell;

    /// <summary>
    /// The adventure HUD's spellbook button (00597ab2 → 00688f90 with flags 1 / 1 / 0) for the selected hero; see
    /// <see cref="OpenSpellbookFor"/>.
    /// </summary>
    public void OpenAdventureSpellbook()
    {
        if (InputLocked || Selected is not { } h) return;
        OpenSpellbookFor(h, _dialogLayer);
    }

    /// <summary>
    /// 00688f90(hero, …, s3, s4, s5): a hero of class 8 (vf 0x258, Barbarian) gets the warcry book CCreateOrcsSpellBook
    /// (0067b950 → 0067fcf0 → 006815b0 → 0067e940 with s4, s3), any other the spell book CCreateSpellBook (00683280 →
    /// 00687e60 → 006883e0 → 006867c0 with s3, s4, s5). s3 = "opened on the map" (request +0x1c → book param 6: the
    /// Adventure tab +0x19c = 1, else a saved Adventure tab becomes the Combat tab; the orc book's +0x190 = !s3);
    /// s4 = "keep the page" (+0x244: on close 00683040 sends CSetHeroPageCmd with +0x19c / +0x190 to the hero);
    /// s5 = +0x245, which drops spells of kind 5 (00a345b0) from the lists (00684830). The adventure HUD (00597ab2),
    /// the town screen (0061976a) and the hero screen (006c1ec3) all pass 1 / 1 / 0; combat passes 0 / 1 (00541c8a,
    /// 00541d2c, 00545603). The book itself casts nothing per caller: its MB_CastSpell pick (00684ae0, castable by
    /// 00682e80: the hero's vf 0x154) goes to the adventure screen's cast handling (00600e70 / 00601cc0 / 00604f80 →
    /// CCastAdvSpellCmd 00601790), so the same spells cast from every caller.
    /// </summary>
    public Combat.SpellBook3D OpenSpellbookFor(HeroState h, Control host)
    {
        var g = Session.Game;
        var spells = g.BookSpells(h);
        var options = spells
            .Where(sp => Game.Instance.Db.Spell(sp)?.School == "MAGIC_SCHOOL_ADVENTURE" && h.Mana >= g.AdventureSpellCost(h, sp))
            .Select(sp => new H5.Combat.SpellOption { Spell = sp, ManaCost = g.AdventureSpellCost(h, sp) }).ToList();
        var book = new Combat.SpellBook3D(spells, options, h.Mana, g.MaxMana(h), warcries: h.Class == "HERO_CLASS_BARBARIAN", adventure: true,
            heroPage: (h.SpellBookmark, h.SpellBookFirst ?? new List<int>()));
        // 00683040: closing sends the page to the hero (CSetHeroPageCmd); the map, town and hero screens all keep it.
        int heroId = h.Id;
        book.PageSaved += (bm, first) => Session.Apply(new H5.Adventure.Engine.SetHeroPageCmd(heroId, bm, first));
        book.Chosen += opt =>
        {
            if (opt.Spell == H5.Adventure.Engine.Adventure.SpellDimensionDoor) { _pendingSpell = (h.Id, opt.Spell); return; }
            CastAdventureSpell(h, opt.Spell, null);
        };
        book.Closed += () => book.QueueFree();
        host.AddChild(book);
        return book;
    }

    void CastAdventureSpell(HeroState h, string spell, Tile? target)
    {
        var r = Session.Apply(new CastAdventureSpellCmd(h.Id, spell, target) { Player = Session.Human.Index });
        // The summon screen opens from the event queue (SummonCreaturesScreen), in turn with the other dialog log entries.
        if (!r.Ok)
        {
            var cant = spell switch
            {
                H5.Adventure.Engine.Adventure.SpellSummonCreatures => AdvTexts.Get("Text/Game/Spells/Adventure/Summon_Creatures/cant_cast.txt"),
                H5.Adventure.Engine.Adventure.SpellSummonBoat => AdvTexts.Get("Text/Game/Spells/Adventure/Summon_Boat/cant_cast.txt"),
                _ => "",
            };
            if (cant.Length > 0) Message("", cant);
            if (Verbose) GD.Print($"[H5] adventure spell {spell} rejected: {r.Error}");
        }
    }

    void Click(Tile tile, bool doubleClick)
    {
        if (InputLocked) return;
        var s = Session.S;
        if (_pendingSpell is { } aimed)
        {
            _pendingSpell = null;
            if (s.Hero(aimed.Hero) is { Alive: true } caster) CastAdventureSpell(caster, aimed.Spell, tile);
            return;
        }
        // Own hero: select it.
        if (s.Heroes.FirstOrDefault(h => h.Alive && !h.Garrisoned && h.Pos == tile && h.Owner == Session.Human.Index) is { } mine)
        {
            if (mine.Id != SelectedHeroId) { Select(mine); return; }
            if (doubleClick) Hero.HeroScreen.Open(this, mine);
            return;
        }
        // Own town without the hero standing at its entrance: show the town (screen not ported yet).
        if (Session.Game.TownAt(tile) is { } town && town.Owner == Session.Human.Index && Selected?.Pos != tile && _plotted != tile)
        {
            if (doubleClick || Selected == null) { Town.TownScreen.Open(this, town); return; }
        }
        if (Selected is not { } hero) return;
        if (_plotted == tile) { SendMove(hero, tile); return; }
        Plot(hero, tile);
    }

    /// <summary>
    /// Plots the route to a tile: the hero's stored path is set (CSetWalkPathCmd, 004308f0, sent by the click handlers
    /// 00600060 / 006007f0 / 00600e70) and shown. No route clears the stored one.
    /// </summary>
    void Plot(HeroState hero, Tile dest)
    {
        var path = Session.Game.FindPath(hero, dest, fog: true);   // path mode 0: not through unexplored cells
        if (Verbose) GD.Print($"[H5] plot hero {hero.Id} at {hero.Pos} → {dest}: {(path == null ? "no path" : $"{path.Count} steps")}");
        if (path == null || path.Count == 0) { World.ClearPath(); _plotted = null; ClearWalkPath(hero); return; }
        _plotted = dest;
        if (Session.IsHumanTurn) Session.Apply(new SetWalkPathCmd(hero.Id, dest));
        ShowRoute(hero, path);
    }

    /// <summary>A click with no route: the stored path goes (CSetWalkPathCmd with an empty search result).</summary>
    void ClearWalkPath(HeroState hero)
    {
        if (hero.WalkPath != null && Session.IsHumanTurn) Session.Apply(new SetWalkPathCmd(hero.Id, hero.Pos));
    }

    void ShowRoute(HeroState hero, List<Tile> path)
    {
        // 005b0c10 / 005b08e0: Gray from today's end, Contested from the first guarded cell, else Available.
        var kinds = Session.Game.RouteMarkers(hero, path);
        var tiles = path.Where(t => t != hero.Pos).ToList();
        var steps = new List<(Tile, AdvWorld.Marker)>();
        for (int i = 0; i < tiles.Count; i++)
            steps.Add((tiles[i], kinds[i] switch { RouteMarker.Contested => AdvWorld.Marker.Contested, RouteMarker.Gray => AdvWorld.Marker.Gray, _ => AdvWorld.Marker.Available }));
        World.ShowPath(hero.Town is { Length: > 0 } town ? town : HeroTown(hero), steps);
    }

    static string HeroTown(HeroState h) =>
        Game.Instance.Heroes.TryGetValue(h.DefId, out var def) && def.Town is { Length: > 0 } t ? t : "TOWN_HEAVEN";

    /// <summary>Number of days (1 = today) the hero needs to reach a tile, for the cursor variants.</summary>
    int DaysTo(HeroState hero, List<Tile> path)
    {
        int days = 1, mp = hero.MovePoints, prev = 0;
        var from = hero.Pos;
        foreach (var t in path)
        {
            if (t == hero.Pos) continue;
            int cost = Session.Game.StepCost(hero, from, t);
            if (cost > mp) { days++; mp = Math.Max(hero.MaxMovePoints, 1); }
            mp -= cost;
            from = t;
            prev++;
        }
        return days;
    }

    const string NoMovePointsError = "not enough movement points";

    /// <summary>
    /// The engine refused a move of this player's hero: with "not enough movement points" the sign HERO_NO_MOVEPOINTS
    /// rises over the hero. In a network game the host's refusal arrives here too (<see cref="AdvNet.AdvNetGame.CommandRefused"/>):
    /// in the exe the sign is a world message (009c90b0 → 009c8ef0 → NWorld::CMessage 00c20990, posted through 00a7d650),
    /// so it reaches the player's screen whichever machine ran the move.
    /// </summary>
    internal void OnMoveRefused(int heroId, string? error)
    {
        if (error != NoMovePointsError || Session.S.Heroes.FirstOrDefault(h => h.Id == heroId) is not { } hero) return;
        FlyTextAt(World.TileCenter(hero.Pos), AdvTexts.Rpg("HERO_NO_MOVEPOINTS"), reserveMs: 0);
    }

    void SendMove(HeroState hero, Tile dest)
    {
        // The markers stay while the hero walks and vanish as he reaches them (AnimateMove → PassPath, 005b08e0).
        _plotted = null;
        // 006049d0: the move walks the hero's stored path (vf 0x1c) when it leads to this target.
        var route = hero.WalkPath is { Count: > 1 } wp && wp[0] == hero.Pos && wp[^1] == dest ? wp.ToList() : null;
        var moved = Session.Apply(new MoveHeroCmd(hero.Id, dest) { Route = route });
        // 008dffd0: a route of two nodes or more whose first step the hero cannot pay (vf 0x48 = 008dad60: the affordable
        // nodes, vf 0x38 = 008d9c70, + 1 must exceed 1) raises the movable's vf 0x48 = 008db000 instead of moving:
        // HERO_NO_MOVEPOINTS over the hero, started at the world time itself (world vf 0x9c, off the sign clock).
        if (!moved.Ok) OnMoveRefused(hero.Id, moved.Error);
        // The rest of the route stays with the hero (the engine keeps it; shown again once the move has played).
        _routeDirty = true;
    }

    void UpdateHover()
    {
        if (_modal > 0) { AdvCursors.Set(AdvCursor.Default); return; }
        var edge = World.Camera.EdgeScroll;
        if (edge != Vector2I.Zero)
        {
            AdvCursors.Set((edge.X, edge.Y) switch
            {
                (-1, -1) => AdvCursor.ScrollLeftUp, (1, -1) => AdvCursor.ScrollRightUp,
                (-1, 1) => AdvCursor.ScrollLeftDown, (1, 1) => AdvCursor.ScrollRightDown,
                (-1, _) => AdvCursor.ScrollLeft, (1, _) => AdvCursor.ScrollRight,
                (_, -1) => AdvCursor.ScrollUp, _ => AdvCursor.ScrollDown,
            });
            return;
        }
        var mouse = FakeMouse ?? GetViewport().GetMousePosition();
        // Over the HUD the default cursor applies.
        if (FakeMouse == null && GetViewport().GuiGetHoveredControl() is { } hovered && hovered != this && hovered.MouseFilter == MouseFilterEnum.Stop)
        {
            AdvCursors.Set(AdvCursor.Default);
            return;
        }
        var tile = TileAt(mouse);
        _hover = tile;
        // 0059e1f0: input locked → CURSOR_WAIT (actions 1/2), spell aiming → CURSOR_CAST (action 9),
        // no pick (outside the map) → CURSOR_CANT_CAST.
        if (InGhostMode) { Ghosts!.UpdateCursor(mouse, tile); return; }
        if (InputLocked) { AdvCursors.Set(AdvCursor.Wait); return; }
        if (_pendingSpell != null) { AdvCursors.Set(AdvCursor.Cast); return; }
        if (tile is not { } t || HiddenCell(mouse, t)) { AdvCursors.Set(AdvCursor.CantGo); return; }
        var target = HoverTarget(mouse, t);
        bool lands = target.Path is { Count: > 0 } p && !Session.Game.IsWaterTile(p[^1]);
        AdvCursors.Set(CursorFor(CursorAction(target.Action, Selected?.InBoat == true, lands)), target.Days + 1);
    }

    // ---------------------------------------------------------------- frame loop / playback

    /// <summary>Dev/test (`--adventure-fake-mouse=x,y`): hover as if the mouse were there and draw the cursor in-frame.</summary>
    public static Vector2? FakeMouse;
    /// <summary>Dev (`--adventure-verbose`): logs plotting and clicks.</summary>
    public static bool Verbose;
    TextureRect? _fakeCursor;

    /// <summary>Test helper: a left click at a screen position (plots, then a second call moves).</summary>
    public void SimulateClick(Vector2 screen)
    {
        var tile = TileAt(screen);
        if (Verbose) GD.Print($"[H5] click {screen} → tile {tile?.ToString() ?? "none"}, selected hero {SelectedHeroId}, locked {InputLocked}");
        if (tile is { } t) AdvClick(t, false, screen);
    }

    void DrawFakeCursor()
    {
        if (FakeMouse is not { } p) { if (_fakeCursor != null) _fakeCursor.Visible = false; return; }
        _fakeCursor ??= new TextureRect { Name = "FakeCursor", MouseFilter = MouseFilterEnum.Ignore, ZIndex = 100 };
        if (_fakeCursor.GetParent() == null) AddChild(_fakeCursor);
        var (c, days, red) = AdvCursors.Current;
        if (AdvCursors.Texture(c, days, red) is { } cur)
        {
            _fakeCursor.Texture = cur.Tex;
            _fakeCursor.Size = cur.Tex.GetSize();
            _fakeCursor.Position = p - cur.Hot;
            _fakeCursor.Visible = true;
        }
    }

    public override void _Process(double delta)
    {
        if (!IsLoaded) { StepBuild(); return; }
        StepLoadingPicture();
        DevHoverStep();
        UpdateHover();
        DrawFakeCursor();
        _turnTimer?.Update(Session.IsHumanTurn);
        AiFrameStats.Frame();
        if (StepComputerTurns()) return;
        if (Autoplay && _modal > 0) DevAutoDismiss(delta); else _dismissWait = 0;
        if (_playing || _modal > 0) return;
        if (Session.TryDequeue(out var ev, out var player))
        {
            Play(ev, player);
            return;
        }
        if (_routeDirty && !InputLocked)
        {
            _routeDirty = false;
            if (_plotted == null) World.ClearPath();
            if (Selected is { } rh && _plotted == null) ShowKeptRoute(rh);
        }
        // Idle: drive whoever is to move.
        if (Session.S.Finished) return;
        if (Session.S.Battle != null && (Session.Game.Current.Human || Session.AiWaitingBattle) && !Session.IsRemote) { StartBattle(); return; }
        if (Session.AiWaitingBattle) return;
        // Network game: a level gained in another player's turn (the hero won its defence) has its box opened at once, as
        // in the exe (00597d70 -> 006aa110 for the local player's heroes, whoever is on turn); the host takes the answer.
        if (Session.IsRemote && !Session.IsHumanTurn && OwedLevelUp() is { } owedNow) { AnswerOwedLevelUp(owedNow); return; }
        if (!Session.IsHumanTurn) { if (!Session.IsRemote) RunComputerTurns(); return; }
        // 00998520: a current human whose time left (0098e4e0) is 0 has the turn ended (CWorld slot 52).
        if (_turnTimer is { Expired: true } && Session.PendingEvents == 0) { EndTurn(); return; }
        Hud.ShowEnemyTurn(-1);
        if (Autoplay) { AutoplayStep(); return; }
        if (OwedLevelUp() is { } owed) AnswerOwedLevelUp(owed);
    }

    /// <summary>
    /// A hero of this player who still owes a level-up choice: the level was gained outside the owner's turn (the hero
    /// defended, an ally's or a script's gift). The exe's adventure screen update (00597d70) opens the box (006aa110) for
    /// each of the local player's heroes with a level pending, whoever is on turn. A network game does the same (the
    /// host takes the owner's answer out of turn); a local game (single player, hot seat) still asks at the owner's next
    /// idle moment of its own turn. Without it the hero could not move and the turn could not end ("a hero has a pending
    /// level-up").
    /// </summary>
    HeroState? OwedLevelUp()
    {
        if (Session.PendingEvents > 0 || Session.S.Battle != null) return null;
        if (Session.IsRemote)
        {
            // out of turn too (the host takes the owner's answer at any time); not while an answer is on its way
            if (Session.Remote!.Net.Busy || Session.Remote.Net.Replica.Battle != null || (Session.IsHumanTurn && Session.S.Choice != null)) return null;
            // a refusal (e.g. while another player's battle runs) is asked again once the turn has moved on
            var turnKey = (Session.S.Day, Session.S.CurrentPlayer);
            if (turnKey != _levelUpRefusedTurn) { _levelUpRefusedTurn = turnKey; _levelUpRefused.Clear(); }
        }
        else if (!Session.IsHumanTurn || Session.S.Choice != null) return null;
        int me = Session.IsRemote ? Session.Human.Index : Session.Game.Current.Index;
        return Session.S.Heroes.FirstOrDefault(h => h.Alive && h.Owner == me && h.PendingLevelUps.Count > 0 && !_levelUpRefused.Contains(h.Id));
    }

    /// <summary>Heroes whose owed level-up choice the engine refused (not asked again every frame).</summary>
    readonly HashSet<int> _levelUpRefused = new();
    (int Day, int Player) _levelUpRefusedTurn = (-1, -1);

    /// <summary>The host refused this client's level-up choice for the hero (network game): not asked again every frame.</summary>
    internal void OnLevelUpRefused(int heroId) => _levelUpRefused.Add(heroId);

    async void AnswerOwedLevelUp(HeroState h)
    {
        _playing = true;
        try
        {
            await LevelUp(h);
            // Network game: the host's refusal comes later (OnLevelUpRefused); the copy here is replaced by its answer.
            if (!Session.IsRemote && h.PendingLevelUps.Count > 0) _levelUpRefused.Add(h.Id);
        }
        catch (Exception e) { GD.PushError($"[H5] adventure level-up {h.Id}: {e}"); }
        _playing = false;
    }

    async void Play(AdvEvent ev, int player)
    {
        _playing = true;
        try { await PlayEvent(ev, player); }
        catch (Exception e) { GD.PushError($"[H5] adventure playback {ev.GetType().Name}: {e}"); }
        _playing = false;
    }

    bool HumanCaused(int player) => player == Session.Human.Index;

    /// <summary>Dev (`--adventure-announce-test=artifact|won|lost|defeated|give|skill|ability|seer-artifact|seer-spell|witch`, several with commas): plays a team event as if an ally's hero had caused it
    /// (defeated: another player's elimination, state unchanged).</summary>
    public void AnnounceTest(string what)
    {
        if (what == "defeated" && Session.S.Players.FirstOrDefault(p => p.Index != Session.Human.Index) is { } foe)
        {
            Play(new PlayerEliminated(foe.Index), foe.Index);
            return;
        }
        if (what == "give" && MyHeroes().FirstOrDefault() is { } taker)
        {
            // The kind-2 box of a map artifact / GiveArtefact (004eca90, 00431fe0).
            _ = PlayEvent(new ArtifactGained(taker.Id, "SWORD_OF_RUINS") { Announce = true }, taker.Owner);
            return;
        }
        if (what is "seer-artifact" or "seer-spell" or "witch" && MyHeroes().FirstOrDefault() is { } awarded)
        {
            // The Seer Hut's artifact / spell award boxes (00a7e498, 00a7e536) and the Witch Hut's (00b050c8).
            _ = PlayEvent(what == "seer-artifact" ? new ArtifactGained(awarded.Id, "SWORD_OF_RUINS") { Announce = true, Found = true }
                : what == "seer-spell" ? new SpellAwarded(awarded.Id, "SPELL_MAGIC_ARROW")
                : new SkillLearned(awarded.Id, "HERO_SKILL_LUCK", H5.Core.Data.Mastery.Basic) { AnnounceKind = 0 }, awarded.Owner);
            return;
        }
        if (what is "skill" or "ability" && MyHeroes().FirstOrDefault() is { } learner)
        {
            // The level-up's kind-3 box (00b575d0) for a skill / a perk.
            _ = PlayEvent(what == "skill" ? new SkillLearned(learner.Id, "HERO_SKILL_LUCK", H5.Core.Data.Mastery.Advanced) { AnnounceKind = 3 }
                : new SkillLearned(learner.Id, "HERO_SKILL_DIVINE_GUIDANCE", H5.Core.Data.Mastery.Basic) { AnnounceKind = 3 }, learner.Owner);
            return;
        }
        if (MyHeroes().FirstOrDefault() is not { } me || Session.S.Heroes.FirstOrDefault(h => h.Id != me.Id) is not { } other) return;
        AdvEvent ev = what == "artifact"
            ? new TeamArtifactReceived(me.Id, other.Id, me.Artifacts.FirstOrDefault() ?? "SWORD_OF_RUINS")
            : new TeamCombatResult(Session.Human.Index, me.Id, other.Id, what == "won");
        _ = PlayEvent(ev, other.Owner);
    }

    /// <summary>
    /// Dev (`--adventure-objective-test=grail|capture|artifact|fail[+tab]`): makes the change that meets the human's map objective
    /// through the engine's own event (TB_GRAIL built in a town of the human; the CAPTURE_OBJECT's objects captured; the
    /// OBTAIN_ARTIFACT's artifact given to a hero placed in its region; fail: a MANUAL primary failed as a script would)
    /// and plays the events. Days pass by ending turns (`--adventure-end-turn` or the button).
    /// </summary>
    public void DevObjective(string what)
    {
        // TEST+tab: the objectives tab opens afterwards.
        bool tab = what.EndsWith("+tab");
        if (tab) what = what[..^4];
        var g = Session.Game;
        var me = Session.Human;
        var mine = (Session.S.Objectives ?? new()).Where(o => o.Player == me.Index && o.Def >= 0 && o.State == 2).ToList();
        var events = g.RunScriptAction(() =>
        {
            switch (what)
            {
                case "grail":
                    if (Session.S.Towns.FirstOrDefault(t => t.Owner == me.Index) is { } town) g.ScriptUpgradeBuilding(town, "TB_GRAIL");
                    break;
                case "capture":
                    foreach (var o in mine.Where(o => o.Kind == H5.Adventure.Engine.Adventure.KindCaptureObject))
                        foreach (var name in o.Params.Where(n => n.Length > 0))
                            if (g.ObjectByName(name) is { } mo && Session.S.Town(mo.Index) is { } t) g.ScriptCaptureTown(null, t, me.Index);
                    break;
                case "artifact":
                    if (mine.FirstOrDefault(o => o.Kind == H5.Adventure.Engine.Adventure.KindObtainArtifact) is { } oa
                        && MyHeroes().FirstOrDefault() is { } hero && Session.Db.EnumName("ArtifactEffect", int.Parse(oa.Params[0])) is { } art)
                    {
                        if (oa.Params.Count > 1 && Session.Map.Regions.TryGetValue(oa.Params[1], out var r))
                            g.ScriptTeleportHero(hero, new Tile(r.X1 + (r.X2 - r.X1) / 2, r.Y1 + (r.Y2 - r.Y1) / 2, r.Floor));
                        g.ScriptGiveArtifact(hero, art);
                    }
                    break;
                case "fail":
                    if (mine.FirstOrDefault(o => o.Kind == H5.Adventure.Engine.Adventure.KindManual && !o.Secondary) is { } om)
                        g.ScriptSetObjectiveState(om.Name, me.Index, H5.Adventure.Engine.Adventure.ObjFailed);
                    break;
            }
        });
        GD.Print($"[H5] objective test {what}: {string.Join(", ", events.OfType<ObjectiveChanged>().Select(e => $"{e.Name}={e.State}"))} finished={Session.S.Finished}");
        Session.EnqueueScripted(events.Select(e => (e, me.Index)));
        if (tab) OpenTabWhenFree(20);
        void OpenTabWhenFree(int tries)
        {
            GetTree().CreateTimer(1.0).Timeout += () =>
            {
                if (_playing || _modal > 0) { if (tries > 0) OpenTabWhenFree(tries - 1); return; }
                ShowMissionBox("TabObjectives");
            };
        }
    }

    /// <summary>The announcement boxes (CAnnouncement, see <see cref="AnnouncementBoxes"/>).</summary>
    public AnnouncementBoxes Announcements { get; private set; } = null!;

    /// <summary>A kind 7 (team) announcement: RPGRoot text <paramref name="key"/> with its values, tooltip key + "_TT".</summary>
    void PostTeamAnnouncement(string key, Texture2D? icon, params (string Name, object Value)[] values)
    {
        var text = AdvTexts.Rpg(key);
        foreach (var (n, v) in values) text = text.Replace($"<value={n}>", Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture));
        Announcements.Post(text, AdvTexts.Rpg(key + "_TT"), icon, AnnouncementBoxes.TeamKind);
    }

    /// <summary>The name a player joined a network game with (lobby), by map player; null outside network games.</summary>
    public Func<int, string?>? PlayerNameOf;

    /// <summary>
    /// 004fdb60(player, 1): the colour tag of the player's colour (vf 0x30 → 00a55b10, the flag's 004c7430 text:
    /// Text/Game/Player/Colors/&lt;colour&gt;_color.txt), then the player's name (vf 0x38) when it is not empty, else the
    /// colour's name text (004c7430: &lt;colour&gt;.txt). The name: the lobby name in a network game (<see cref="PlayerNameOf"/>);
    /// GAP: whether a local game's players have one (the player ctor 004ff2a0's caller) is not traced — ours none.
    /// </summary>
    internal string TeamPlayerName(int owner)
    {
        var colour = Session.S.Players.Find(p => p.Index == owner)?.Colour ?? "";
        var n = AdvColors.TextName(colour);
        var name = PlayerNameOf?.Invoke(owner);
        return AdvTexts.Get($"Text/Game/Player/Colors/{n}_color.txt").Trim()
            + (string.IsNullOrEmpty(name) ? AdvTexts.Get($"Text/Game/Player/Colors/{n}.txt").Trim() : name);
    }

    async Task PlayEvent(AdvEvent ev, int player)
    {
        Audio.AdventureEventAudio.OnEvent(this, ev, player);
        var s = Session.S;
        if (ev is ObjectVisited { Object: -1 } dug && dug.What.StartsWith("dig:")) World.SyncHoles();   // anyone's dig leaves its hole
        switch (ev)
        {
            case ScriptResync:
                // After script-made changes have played: bring every model in line with the state
                // (covers objects the script created or moved without a dedicated event).
                foreach (var h in s.Heroes) World.SyncHero(h);
                // The objects the build gives a node of their own (AdvWorld.Build): scenery is drawn by the per-model
                // batches (BuildStatics) and heroes by SyncHero. Syncing every object gave each static object a second,
                // separate model on the first script resync (A1SM4: 3 113 → 9 890 nodes, twice the draw calls).
                foreach (var o in Session.Map.Objects)
                    if (o.Kind != H5.Adventure.Map.ObjectKind.Static && o.Kind != H5.Adventure.Map.ObjectKind.Hero) World.SyncObject(o.Index);
                Hud.Refresh();
                Hud.UpdateMinimap();
                break;
            case ObjectVisited { What: "sanctuary:enter" or "sanctuary:leave" } sv:
                // 00b49ee0 / 00b4a070: the held hero is hidden (vf 0x8c(…(0))) and shown again on leaving.
                if (s.Heroes.Find(h => h.Id == sv.HeroId) is { } heldHero) World.SyncHero(heldHero);
                Hud.Refresh();
                Hud.UpdateMinimap();
                break;
            case ObjectVisited { What: "border_guard_closed" } bc when HumanCaused(player) && !Autoplay:
            {
                // BorderguardBox without the key (006ab6f0): box type 2 (00676290 → N_BOX0P_WINDOW_ID), ID_TITLE_TEXT_n /
                // ID_DESCRIPTION_NEG_n, the face BORDERGUARD_FACE1_TEXTURE and the header ID_HEADER_TEXT as with the key.
                int col = Session.Map.Objects[bc.Object].Shared.Color;
                await Dialog(done => AdvDialogs.Message(_dialogLayer, BorderGuardText($"ID_TITLE_TEXT_{col}"), BorderGuardText($"ID_DESCRIPTION_NEG_{col}"),
                    Game.Instance.LoadTexture("Textures/Interface/Borderguard/Face_Texture.xdb"), done, header: BorderGuardText("ID_HEADER_TEXT")));
                break;
            }
            case ObjectVisited fv when fv.What.StartsWith("fly:") && int.TryParse(fv.What[4..], out int flyMsg) && HumanCaused(player) && !Autoplay && s.Hero(fv.HeroId) is { } flier:
                // A visit text that flies over the hero instead of a box (00ce14d0(n) → 009c90e0).
                FlyTextAt(World.TileCenter(flier.Pos), ObjectMessage(fv.Object, flyMsg));
                break;
            case ObjectVisited hauntVisit when hauntVisit.What.StartsWith("haunt:") && HumanCaused(player) && !Autoplay && s.Hero(hauntVisit.HeroId) is { } haunter:
                // Haunt Mine (00afa9c0): ADVENTURE_HAUNT_MINE with the count flies over the hero.
                FlyTextAt(World.TileCenter(haunter.Pos), AdvTexts.Rpg("ADVENTURE_HAUNT_MINE").Replace("<value=number>", hauntVisit.What["haunt:".Length..]));
                break;
            case ObjectVisited { What: "prison:noexit" } pn when HumanCaused(player) && !Autoplay && s.Hero(pn.HeroId) is { } jailer:
                FlyTextAt(World.TileCenter(jailer.Pos), AdvTexts.Rpg("ADVENTURE_HERO_CANT_EXIT_BUILDING"));
                break;
            case ObjectVisited mt when mt.What.StartsWith("magi_tour:") && HumanCaused(player) && !Autoplay:
                await MagiTour(mt.What["magi_tour:".Length..]);
                break;
            case ObjectVisited { What: "BUILDING_SIGN" } sv when HumanCaused(player) && !Autoplay && s.Hero(sv.HeroId) is { } reader:
                // CAdvMapSign visit 00b4af00: the sign's text (SAdvMapSign 00b4b2b0, 004c7430) flies over the hero (player
                // vf 0x8c → 009c90e0 type 1), no box.
                FlyTextAt(World.TileCenter(reader.Pos), Session.Map.Objects[sv.Object].MessageText ?? "");
                break;
            case ObjectVisited { What: "artifact_found" } af when HumanCaused(player) && !Autoplay && s.Hero(af.HeroId) is { } finder:
                // CAdvMapArtifact visit 004eca90: RPGRoot TT_ARTIFACT_FOUND flies over the hero (009c90e0 type 2) before the
                // artifact's box (009c8990).
                FlyTextAt(World.TileCenter(finder.Pos), AdvTexts.Rpg("TT_ARTIFACT_FOUND"));
                break;
            case ObjectVisited { What: "shrine:visited" } sv2 when HumanCaused(player) && !Autoplay && s.Hero(sv2.HeroId) is { } barbarian:
                // CAdvMapShrine visit 00a80ed0: a barbarian's second visit flies RPGRoot FLYOFF_ALREADY_VISITED over the
                // hero (player vf 0x8c → 009c90e0 type 1), no box.
                FlyTextAt(World.TileCenter(barbarian.Pos), AdvTexts.Rpg("FLYOFF_ALREADY_VISITED"));
                break;
            case ObjectVisited { What: "shrine:known" } sk3 when HumanCaused(player) && !Autoplay && s.Hero(sk3.HeroId) is { } knower:
                // 00a80ed0: a spell the hero knows flies messagesFileRef[3] (the FLYOFF_Common AlreadyLearned text; a rune:
                // RPGRoot RUNE_ALREADY) over him (009c90e0 type 1), no box.
                FlyTextAt(World.TileCenter(knower.Pos), ShrineRune(sk3.Object) ? AdvTexts.Rpg("RUNE_ALREADY") : ObjectMessage(sk3.Object, 3));
                break;
            case ObjectVisited ob when ob.What.StartsWith("obelisk:") && int.TryParse(ob.What["obelisk:".Length..], out int opened) && HumanCaused(player) && !Autoplay:
                // CObeliskLogEntry (005a5d90 → 005a8114): the puzzle map opens with the pieces this visit opened fading out.
                if (GetNodeOrNull("PuzzleMap") == null) await Dialog(done => AddChild(new PuzzleMapScreen(this, opened, done)));
                break;
            case ObjectVisited ov when HumanCaused(player) && !Autoplay && VisitMessage(ov) is { Length: > 0 } visitText:
                await Dialog(done => Message("", visitText, null, done));
                break;
            case ObjectVisited mv when mv.What.StartsWith("mana:") && HumanCaused(player) && !Autoplay && s.Hero(mv.HeroId) is { } drinker:
                // Eldritch Well / Spring (00b02740 cases 0x1c / 0x14): an ICON_MANA flyoff of the gain over the hero, no box.
                FlyTextAt(World.TileCenter(drinker.Pos), "+" + mv.What["mana:".Length..], AdvTexts.RpgIcon("ICON_MANA"));
                Hud.Refresh();
                break;
            case ObjectVisited bb when bb.What.StartsWith("battlebonus:") && HumanCaused(player) && !Autoplay && s.Hero(bb.HeroId) is { } blessed:
            {
                // Next-battle bonus buildings (00af9a10 & co.): one flyoff per changed field over the hero (009c9120 with
                // ICON_LUCK / ICON_MORALE / ICON_OFFENCE / ICON_DEFENCE / ICON_HITPOINTS / ICON_INITIATIVE / ICON_SPEED);
                // hit points use RPGRoot APPLY_HIT_POINTS_EFFECT_FORMAT. A repeat visit flies messagesFileRef[3].
                var at = World.TileCenter(blessed.Pos);
                if (bb.What == "battlebonus:again") { FlyTextAt(at, ObjectMessage(bb.Object, 3)); break; }
                foreach (var part in bb.What["battlebonus:".Length..].Split(','))
                {
                    var kv = part.Split('=');
                    int field = int.Parse(kv[0]), amount = int.Parse(kv[1]);
                    // The field's icon: 00af9a10 ICON_MORALE / ICON_LUCK, 00af9ba0 ICON_OFFENCE / ICON_DEFENCE, 00af9d30
                    // ICON_HITPOINTS, 00af9e80 ICON_INITIATIVE / ICON_SPEED (009c9120 type 2).
                    string? iconKey = field switch
                    {
                        0 => "ICON_LUCK", 1 => "ICON_MORALE", 2 => "ICON_OFFENCE", 3 => "ICON_DEFENCE",
                        4 => "ICON_HITPOINTS", 5 => "ICON_INITIATIVE", 6 => "ICON_SPEED", _ => null,
                    };
                    FlyTextAt(at, field == 4 ? AdvTexts.Get(AdvTexts.RpgPath("APPLY_HIT_POINTS_EFFECT_FORMAT"), ("hit_points", amount)) : $"+{amount}",
                        iconKey == null ? null : AdvTexts.RpgIcon(iconKey));
                }
                Hud.Refresh();
                break;
            }
            case ObjectVisited { What: "BUILDING_TRADING_POST" } tp when HumanCaused(player) && !Autoplay && s.Hero(tp.HeroId) is { } trader:
            {
                // Trading Post: the marketplace screen at the 3-marketplace rates while the hero stands on it.
                Hud.Visible = false;
                var post = new Town.TradingPostScreen(this, trader.Owner, tp.Object, trader.Id);
                AddChild(post);
                await ToSignal(post, Node.SignalName.TreeExited);
                Hud.Visible = true;
                Hud.Refresh();
                break;
            }
            case ObjectVisited { What: "BUILDING_HILL_FORT" or "BUILDING_WARMACHINE_FACTORY" or "BUILDING_BLACK_MARKET" or H5.Adventure.Engine.Adventure.SacrificialAltar or H5.Adventure.Engine.Adventure.SpellShop or H5.Adventure.Engine.Adventure.AstrologerTower } bv when HumanCaused(player) && !Autoplay && s.Hero(bv.HeroId) is { } visitor:
            {
                // Hill Fort / War Machine Factory / Artifact Merchant: their stock windows while the hero stands at the object.
                Hud.Visible = false;
                Control screen = bv.What switch
                {
                    "BUILDING_HILL_FORT" => new HillFortScreen(this, visitor.Id, bv.Object),
                    "BUILDING_BLACK_MARKET" => new BlackMarketScreen(this, visitor.Id, bv.Object),
                    // 005a5d90: a hero of an evil race (0045a0e0 group 2) sacrifices creatures, any other artifacts (0062d770).
                    H5.Adventure.Engine.Adventure.SacrificialAltar => H5.Adventure.Engine.Adventure.AltarTakesCreatures(visitor)
                        ? new SacrificeAltarScreen(this, visitor.Id, bv.Object)
                        : new Town.TradingPostScreen(this, visitor.Owner, -1, visitor.Id, bv.Object),
                    H5.Adventure.Engine.Adventure.SpellShop => new SpellShopScreen(this, visitor.Id, bv.Object),
                    H5.Adventure.Engine.Adventure.AstrologerTower => new AstrologerScreen(this, visitor.Id, bv.Object),
                    _ => new WarMachineFactoryScreen(this, visitor.Id, bv.Object),
                };
                AddChild(screen);
                await ToSignal(screen, Node.SignalName.TreeExited);
                Hud.Visible = true;
                Hud.Refresh();
                break;
            }
            case ObjectVisited { What: H5.Adventure.Engine.Adventure.MapTavern or H5.Adventure.Engine.Adventure.DenOfThieves or H5.Adventure.Engine.Adventure.DenOfThieves + ":captured" } tv when HumanCaused(player) && !Autoplay && s.Hero(tv.HeroId) is { } guest:
            {
                // Map tavern / den of thieves: the tavern screen (00639580 map mode / 00639740 thieves mode); a den
                // changing owner first shows messagesFileRef[2] (00bca4f0).
                bool den = tv.What != H5.Adventure.Engine.Adventure.MapTavern;
                if (tv.What.EndsWith(":captured") && ObjectMessage(tv.Object, 2) is { Length: > 0 } capturedText)
                    await Dialog(done => Message(ObjectTitle(tv.Object), capturedText, null, done));
                Hud.Visible = false;
                var tavern = new MapTavernScreen(this, guest.Id, tv.Object, den);
                AddChild(tavern);
                await ToSignal(tavern, Node.SignalName.TreeExited);
                Hud.Visible = true;
                Hud.Refresh();
                break;
            }
            case ObjectVisited { What: H5.Adventure.Engine.Adventure.MemoryMentor } mv when HumanCaused(player) && !Autoplay && s.Hero(mv.HeroId) is { } pupil:
            {
                // Memory Mentor: the hero screen in its unlearn mode (006c4460); forgotten points are then spent on
                // relearn offers (CRelearnHeroSkillCmd) in the level-up box's relearn mode (006a8f50 with level −1).
                var mentor = Hero.HeroScreen.OpenMentor(this, pupil);
                await ToSignal(mentor, Node.SignalName.TreeExited);
                while (pupil.UnlearnedPoints > 0 && pupil.RelearnOffer is { } offer)
                {
                    int pick = 0;
                    await Dialog(done => AdvDialogs.LevelUp(_dialogLayer, pupil, offer, p => { pick = p; done(); }, relearn: true));
                    if (!Session.Apply(new H5.Adventure.Engine.RelearnHeroSkillCmd(pupil.Id, pick) { Player = pupil.Owner }).Ok) break;
                }
                Hud.Refresh();
                break;
            }
            case ObjectVisited { What: "garrison" } gv when HumanCaused(player) && !Autoplay && s.Hero(gv.HeroId) is { } keeper:
            {
                // Own garrison / mine: leave or take troops (exe 005a5d90 case 0x1c).
                Hud.Visible = false;
                var garrison = new GarrisonScreen(this, keeper.Id, gv.Object);
                AddChild(garrison);
                await ToSignal(garrison, Node.SignalName.TreeExited);
                Hud.Visible = true;
                Hud.Refresh();
                break;
            }
            case ObjectVisited { What: "dwelling" } dv when HumanCaused(player) && !Autoplay && s.Hero(dv.HeroId) is { } recruiter:
            {
                // Map dwelling: the hire screen while the hero stands at it (exe 005a5d90 case 3).
                Hud.Visible = false;
                var hire = new DwellingHireScreen(this, recruiter.Id, dv.Object);
                AddChild(hire);
                await ToSignal(hire, Node.SignalName.TreeExited);
                Hud.Visible = true;
                Hud.Refresh();
                break;
            }
            case ObjectVisited wv when wv.What.StartsWith("BUILDING_WITCH_HUT:") && HumanCaused(player) && !Autoplay:
            {
                // BUILDING_WITCH_HUT:<learned|known|full>:<skill>, told with the hut's stock texts.
                var parts = wv.What.Split(':');
                var msgs = Session.Map.Objects[wv.Object].Shared.Messages;
                string Msg(int i, string fallback) => i < msgs.Count && UiResources.Instance.Text(msgs[i]) is { Length: > 0 } t ? t.Trim() : fallback;
                var skill = parts.Length > 2 ? parts[2] : "";
                var mastery = s.Hero(wv.HeroId)?.MasteryOf(skill) ?? H5.Core.Data.Mastery.None;
                var text = parts[1] switch
                {
                    "learned" => Msg(2, "The witch teaches you %s.").Replace("%s", AdvDialogs.SkillName(skill, (int)mastery)),
                    "full" => Msg(4, "You cannot learn any more skills."),
                    _ => Msg(3, "The Skill is already known"),
                };
                // 005a5d90 case 0x11 (CWitchHutDialogLogEntry): the text (the skill name put into %s) in the plain box
                // 00679150 — no picture — titled T_WITCH_HUT_TITLE (UI/AdventureScreen-heavy Texts: WitchHutTitle.txt).
                var hutTitle = AdvTexts.Get("UI/AdventureScreen-heavy/WitchHutTitle.txt") is { Length: > 0 } wt ? wt.Trim() : ObjectName(wv.Object);
                await Dialog(done => AdvDialogs.Message(_dialogLayer, hutTitle, text, null, done));
                Hud.Refresh();
                break;
            }
            case ObjectVisited tk when tk.What.StartsWith("BUILDING_TREE_OF_KNOWLEDGE") && HumanCaused(player) && !Autoplay && s.Hero(tk.HeroId) is { } learner:
            {
                string T(string file) => AdvTexts.Get($"Text/Interface/TreeOfKnowledge/{file}");
                var title = T("Title_Text.txt") is { Length: > 0 } tt ? tt : ObjectName(tk.Object);
                if (tk.What.EndsWith(":visited"))
                {
                    var msgs = Session.Map.Objects[tk.Object].Shared.Messages;
                    var already = msgs.Count > 3 && UiResources.Instance.Text(msgs[3]) is { Length: > 0 } av ? av.Trim() : "Already visited.";
                    await Dialog(done => AdvDialogs.Message(_dialogLayer, title, already, null, done));
                    break;
                }
                var price = Session.Game.TreeOfKnowledgePrice(tk.Object);
                var me = Session.Human;
                bool afford = me.Purse.CanAfford(price);
                int maxLevel = Session.Map.HeroMaxLevel > 0 ? Session.Map.HeroMaxLevel : 40;
                // CTreeOfKnowledgeBox 006ac530 (two-choice box: ButtonLeft +0x10c accept, ButtonRight +0x110 decline):
                // ID_DESC_FREE / GOLD / GEMS, ID_TITLE_TEXT, ID_HEADER_TEXT; both choices are enabled only when the
                // hero can learn; the decline caption is ID_DECLINE_TEXT then, else LEVEL_CAP_REACHED at the level cap,
                // else ID_NOGOLD / ID_NOGEMS; ButtonOk (+0x114, 00675760) starts enabled unless the hero can learn a
                // paid level. Tooltips: title_tooltip; a free tree has no button tooltips; else levelup_button_tooltip /
                // refuse_button_tooltip when he can learn, otherwise only the decline button's level_cap_tooltip /
                // no_resources_tooltip.
                bool free = price.Gold <= 0 && price.Gem <= 0;
                bool capped = learner.Level >= maxLevel;
                bool can = afford && !capped;
                var desc = T(free ? "desc_free_text.txt" : price.Gem > 0 ? "desc_gems_text.txt" : "desc_gold_text.txt");
                var decline = can ? T("Decline_Text.txt") : capped ? T("level-cap-reached.txt") : T(price.Gem > 0 ? "NoGems_Text.txt" : "NoGold_Text.txt");
                const string tips = "UI/TreeOfKnowledge/Texts.(WindowRelatedTexts).xdb";
                string? Tip(string key) => UiGameRoot.RelatedTextAt(tips, key);
                var tooltips = (Tip("title_tooltip"), free || !can ? null : Tip("levelup_button_tooltip"),
                    free ? null : can ? Tip("refuse_button_tooltip") : Tip(capped ? "level_cap_tooltip" : "no_resources_tooltip"));
                Texture2D? Tex(string path) => Game.Instance.LoadTexture(path);
                int pick = 1;
                await Dialog(done => AdvDialogs.Choose2(_dialogLayer, title, desc, null,
                    (Tex("Textures/Interface/TreeOfKnowledge/exp_texture.xdb"), T("Accept_Text.txt")),
                    (Tex("Textures/Interface/TreeOfKnowledge/Decline_Texture.xdb"), decline),
                    c => { pick = c; done(); }, T("Header_Text.txt"), choicesEnabled: can, okEnabled: !can || free, tooltips: tooltips));
                if (pick != 0 || !can) break;
                Session.Apply(new UseTreeOfKnowledgeCmd(learner.Id, tk.Object) { Player = me.Index });
                Hud.Refresh();
                break;
            }
            case ObjectVisited { Object: -1 } dg when dg.What.StartsWith("dig:") && HumanCaused(player) && !Autoplay:
            {
                // 009920a0: GRAAL_NAME / GRAAL_CONGRATULATIONS when found, else GRAAL_HAS_HOLE, a GRAAL_HINT_* or GRAAL_NOTHING_HERE.
                var title = AdvTexts.Get("UI/AdventureScreen-heavy/dig_graal_header.txt") is { Length: > 0 } dt ? dt : "";
                bool found = dg.What == "dig:grail";
                if (found && AdvTexts.Rpg("GRAAL_NAME") is { Length: > 0 } gn) title = gn;
                var text = AdvTexts.Rpg(found ? "GRAAL_CONGRATULATIONS" : dg.What[4..]);
                var face = found ? ArtifactIcon(H5.Adventure.Engine.Adventure.GrailArtifact) : null;
                await Dialog(done => AdvDialogs.Message(_dialogLayer, title, text, face, done));
                Hud.Refresh();
                break;
            }
            // The cast's dialog log entry (00866260) → the owner's interface (005a5d90 case 0x31 → 00784ff0 posts
            // CSummonCreatureScreenCommand 00785530). The interface's dialog log loop (0059db0d) handles entries one at a
            // time and stops at one that opens a modal window, so the screen comes after any box queued before it.
            case H5.Adventure.Engine.SummonCreaturesScreen sum when HumanCaused(player) && !Autoplay && s.Hero(sum.HeroId) is { Alive: true }:
            {
                // A screen, not a box: the dev runs' box closer leaves it open (as the town screen).
                var closed = new TaskCompletionSource();
                var scr = new SummonCreatureScreen(this, sum.HeroId, sum.TownObject);
                scr.TreeExiting += () => closed.TrySetResult();
                _dialogLayer.AddChild(scr);
                await closed.Task;
                Hud.Refresh();
                break;
            }
            // A finished quest opens no box (exe 005a5d90 case 0x1d: only quest states 1 and 2 open one).
            case ObjectVisited { What: "seerhut" or "seerhut:offer" } sh when HumanCaused(player) && !Autoplay && s.Hero(sh.HeroId) is { } seeker:
                await Dialog(done => SeerHutBox.Open(this, _dialogLayer, seeker, sh.Object, sh.What == "seerhut:offer", done));
                break;
            case SphinxRiddlePosed sp when HumanCaused(player) && !Autoplay && s.Obj(sp.Object).Riddle is { } riddle:
            {
                // Sphinx (009cb070 → UI/Sphinx): pose, riddle and reward pages while the hero stands at it.
                Hud.Visible = false;
                var screen = new SphinxScreen(this, sp.HeroId, sp.Object, riddle);
                AddChild(screen);
                await ToSignal(screen, Node.SignalName.TreeExited);
                Hud.Visible = true;
                Hud.Refresh();
                break;
            }
            case ObjectVisited { What: "sphinx:refuse" } sr when HumanCaused(player) && !Autoplay:
            {
                // A used Sphinx (or one without a riddle) says its messagesFileRef[3] text.
                var msgs = Session.Map.Objects[sr.Object].Shared.Messages;
                var text = msgs.Count > 3 ? UiResources.Instance.Text(msgs[3])?.Trim() : null;
                if (!string.IsNullOrEmpty(text)) await Dialog(done => AdvDialogs.Message(_dialogLayer, ObjectName(sr.Object), text, null, done));
                break;
            }
            case ObjectVisited { What: "BUILDING_CARTOGRAPHER" } cv when HumanCaused(player) && !Autoplay && s.Hero(cv.HeroId) is { } buyer:
            {
                var me = Session.Human;
                var msgs = Session.Map.Objects[cv.Object].Shared.Messages;
                string Msg(int i, string fallback) => i < msgs.Count && UiResources.Instance.Text(msgs[i]) is { Length: > 0 } t ? t.Trim() : fallback;
                if (Session.Game.CartographerBought(me, cv.Object))
                {
                    // CAdvMapCartographer visit 004b9c80: an already bought map flies [3] (00ce14d0(3) → 009c90e0).
                    FlyTextAt(World.TileCenter(buyer.Pos), Msg(3, ""));
                    break;
                }
                int cost = Session.Game.CartographerCost(cv.Object);
                // The stock offer text names the default price.
                var offer = Msg(2, $"Would you like to buy a map for {cost} gold?").Replace("1000", cost.ToString());
                bool yes = false;
                await Dialog(done => AdvDialogs.YesNo(_dialogLayer, ObjectName(cv.Object), offer, null, y => { yes = y; done(); }));
                if (!yes) break;
                var r = Session.Apply(new BuyCartographerMapCmd(buyer.Id, cv.Object) { Player = me.Index });
                if (!r.Ok) await Dialog(done => AdvDialogs.Message(_dialogLayer, ObjectName(cv.Object), AdvTexts.Get("Text/Game/BuildingsCommon/NotEnoughGold.txt") is { Length: > 0 } ng ? ng : "Not enough gold.", null, done));
                World.RefreshShroud();
                Hud.Refresh();
                Hud.UpdateMinimap();
                break;
            }
            case ObjectVisited { Object: -1 } mv when HumanCaused(player) && !Autoplay && mv.What.StartsWith("meet:")
                                                    && int.TryParse(mv.What[5..], out var metId)
                                                    && s.Hero(mv.HeroId) is { } visitor && s.Hero(metId) is { } met
                                                    && (met.Owner == visitor.Owner || Session.Game.ArePlayersAllied(met.Owner, visitor.Owner)):
                // Two of the player's heroes meet, or one of them meets an allied player's hero (CMeetHeroCmd 004307a0 for
                // a same-team hero, 008e2a90): the stock side-by-side hero screen (army/artifact exchange) for the mover.
                var meeting = Hero.HeroScreen.OpenMeeting(this, visitor, met);
                await ToSignal(meeting, Node.SignalName.TreeExited);
                foreach (var h in s.Heroes) World.SyncHero(h);
                Hud.Refresh();
                break;
            case HeroMoved m:
                await AnimateMove(m, player);
                if (s.Hero(m.HeroId) is { } hm) World.SyncHero(hm);
                World.Boats?.Sync();
                Hud.Refresh();
                break;
            case HeroEmbarked he:
                // The boarding step: walk onto the ship, then the ship takes the hero aboard.
                await AnimateMove(new HeroMoved(he.HeroId, new[] { he.From, he.To }, he.MovePointsLeft), player);
                if (s.Hero(he.HeroId) is { } hb) World.SyncHero(hb);
                World.Boats?.Sync();
                Hud.Refresh();
                break;
            case HeroDisembarked hd:
                World.Boats?.Sync();
                await AnimateMove(new HeroMoved(hd.HeroId, new[] { hd.From, hd.To }, hd.MovePointsLeft), player);
                if (s.Hero(hd.HeroId) is { } hl) World.SyncHero(hl);
                World.Boats?.Sync();
                Hud.Refresh();
                break;
            case BoatCreated or BoatMoved:
                World.Boats?.Sync();
                Hud.UpdateMinimap();
                break;
            case CaravanMoved cm when World.Caravans != null && cm.Path.Any(World.IsExplored) && !Autoplay:
            {
                // 00ce4de0: the day's walk is played on the caravan's view.
                bool own = Session.S.Caravans.Find(c => c.Id == cm.CaravanId)?.Owner == Session.Human.Index;
                float mult = Math.Max(H5Reborn.Options.OptionsStore.GetFloat(own ? "adventure_speed_human" : "adventure_speed_ai", own ? 1 : 2), 0.25f);
                await World.Caravans.Walk(cm, mult);
                Hud.UpdateMinimap();
                break;
            }
            case CaravanCreated or CaravanMoved or CaravanRemoved or CaravanChanged:
                World.Caravans?.Sync();
                Hud.UpdateMinimap();
                break;
            case ObjectVisited cv when cv.What.StartsWith("caravan:") && int.TryParse(cv.What["caravan:".Length..], out int carId)
                                       && HumanCaused(player) && !Autoplay && s.Hero(cv.HeroId) is { } meeter:
            {
                // CMeetCaravanCmd 0042f870 → CCreateCaravanMeetScreen 0043cdb0: the caravan exchange screen.
                Hud.Visible = false;
                var meet = new CaravanMeetScreen(this, meeter.Id, carId);
                AddChild(meet);
                await ToSignal(meet, Node.SignalName.TreeExited);
                Hud.Visible = true;
                World.Caravans?.Sync();
                Hud.Refresh();
                break;
            }
            case TilesRevealed tr when tr.Player == Session.Human.Index:
                World.RefreshShroud();
                Hud.UpdateMinimap();
                break;
            case ObjectRemoved or_:
                World.SyncObject(or_.Object);
                Hud.UpdateMinimap();
                break;
            case MonstersSpawned ms:
                foreach (int i in ms.Objects) World.SyncObject(i);
                Hud.UpdateMinimap();
                break;
            case ObjectCaptured oc:
                World.SyncObject(oc.Object);
                Hud.UpdateMinimap();
                // Mines, Dwarven Warrens and abandoned mines carry their capture flyoff (messagesFileRef[2]: FLYOFF_Captured;
                // the abandoned mine's FirstVisit, 008b5a80 → 00ce14d0(2) → 009c90e0 at every capture).
                if (HumanCaused(player) && Session.Map.Objects[oc.Object].Kind is ObjectKind.Mine or ObjectKind.DwarvenWarren or ObjectKind.AbandonedMine
                    && ObjectMessage(oc.Object, 2) is { Length: > 0 } flyoff)
                    FlyText(oc.Object, flyoff);
                break;
            case ResourcesChanged rc when rc.Player == Session.Human.Index:
                Hud.Refresh();
                if (HumanCaused(player) && Selected is { } sel)
                    for (int i = 0; i < 7; i++)
                        if (rc.Delta[i] > 0) FlyTextAt(World.TileCenter(sel.Pos), $"+{rc.Delta[i]} {AdvTexts.ResourceName(i)}", reserveMs: FlyoffClock.ResourceSignMs);   // 009c91c0: 300 ms each
                break;
            case BuildingBuilt bb:
                World.SyncObject(bb.TownObject);
                Hud.Refresh();
                break;
            case HeroHired or ArmyChanged or HeroStatChanged or ExperienceGained:
                foreach (var h in s.Heroes) World.SyncHero(h);
                Hud.Refresh();
                break;
            case HeroRemoved hr:
                if (s.Heroes.Find(h => h.Id == hr.HeroId) is { } dead) World.SyncHero(dead);
                World.Boats?.Sync();   // a sailing hero's ship leaves with him (00994040)
                if (hr.HeroId == SelectedHeroId) { SelectedHeroId = -1; World.ShowSelection(null); if (MyHeroes().FirstOrDefault() is { } nh) Select(nh); }
                Hud.Refresh();
                break;
            case TeamArtifactReceived ta when s.Hero(ta.HeroId) is { } rh && rh.Owner == Session.Human.Index && s.Hero(ta.FromHero) is { } gh:
                // 00431060: RPGRoot TEAM_RECEIVE_ARTIFACT (hero, artifact, meet_hero, player) with the artifact's icon (00ca6a20).
                PostTeamAnnouncement("TEAM_RECEIVE_ARTIFACT", ArtifactIcon(ta.Artifact), ("hero", rh.Name), ("artifact", ArtifactName(ta.Artifact)),
                    ("meet_hero", gh.Name), ("player", TeamPlayerName(gh.Owner)));
                break;
            case TeamCreaturesReceived tcr when s.Hero(tcr.HeroId) is { } crh && crh.Owner == Session.Human.Index && s.Hero(tcr.FromHero) is { } cgh:
                // 00431ab0: RPGRoot TEAM_RECEIVE_CREATURES (creature, amount, hero, meet_hero, player) with the creature's icon (004bcca0).
                // 00430d10 (a war machine, Count 0) sets no amount value.
                if (tcr.Count > 0)
                    PostTeamAnnouncement("TEAM_RECEIVE_CREATURES", H5Reborn.Town.TownUi.CreatureIcon(tcr.Creature), ("creature", CreatureName(tcr.Creature)),
                        ("amount", tcr.Count), ("hero", crh.Name), ("meet_hero", cgh.Name), ("player", TeamPlayerName(cgh.Owner)));
                else
                    PostTeamAnnouncement("TEAM_RECEIVE_CREATURES", H5Reborn.Town.TownUi.CreatureIcon(tcr.Creature), ("creature", CreatureName(tcr.Creature)),
                        ("hero", crh.Name), ("meet_hero", cgh.Name), ("player", TeamPlayerName(cgh.Owner)));
                break;
            case TeamResourceReceived tr when tr.Player == Session.Human.Index:
                // 00430a40: RPGRoot TEAM_RECEIVE_RESOURCE (amount, resource, player = the sender), per resource sent.
                PostTeamAnnouncement("TEAM_RECEIVE_RESOURCE", Town.MarketController.BigIcon(tr.Resource), ("amount", tr.Amount),
                    ("resource", Town.MarketController.ResName(Town.MarketController.Ids[tr.Resource])), ("player", TeamPlayerName(tr.FromPlayer)));
                break;
            case TeamCombatResult tc when tc.Player == Session.Human.Index && s.Hero(tc.HeroId) is { } ch && s.Hero(tc.WithHeroId) is { } wh:
                // 00af5dd0: RPGRoot TEAM_COMBAT_WON / _LOST with the RPGRoot icon COMBAT_WON / COMBAT_LOST (00bcb8b0).
                PostTeamAnnouncement(tc.Won ? "TEAM_COMBAT_WON" : "TEAM_COMBAT_LOST", AdvTexts.RpgIcon(tc.Won ? "COMBAT_WON" : "COMBAT_LOST"),
                    ("hero", ch.Name), ("player", TeamPlayerName(ch.Owner)), ("with_hero", wh.Name), ("with_player", TeamPlayerName(wh.Owner)));
                break;
            case ArtifactGained { FromHero: >= 0 } la:
                // 00af60c0: a defeated hero's artifact, to a human winner: 009c8990 → 00a7d560, an announcement (kind 2)
                // with the artifact's name, its description as the tooltip and its icon; no box.
                if (la.Announce && s.Hero(la.HeroId) is { } lw && lw.Owner == Session.Human.Index)
                    Announcements.Post(ArtifactName(la.Artifact),
                        Game.Instance.Db.Artifacts.TryGetValue(la.Artifact, out var ldef) ? ldef.Description : "", ArtifactIcon(la.Artifact), 2);
                break;
            case ArtifactGained { Announce: true } an:
                // 004eca90 (a map artifact) / 00431fe0 (CGiveArtefactCmd): 009c8990 posts the owner an announcement (kind 2)
                // with the artifact's name (entry +4, 00ca65e0), its description (+0x10, 00ca6630) as the tooltip and its
                // icon (00ca6a20); no message box.
                // The Seer Hut's award (00a7e498 → 009c9350): the text is RPGRoot TT_ARTIFACT_FOUND instead of the name.
                if (s.Hero(an.HeroId) is { } ah && ah.Owner == Session.Human.Index)
                    Announcements.Post(an.Found ? AdvTexts.Rpg("TT_ARTIFACT_FOUND") : ArtifactName(an.Artifact),
                        Game.Instance.Db.Artifacts.TryGetValue(an.Artifact, out var andef) ? andef.Description : "", ArtifactIcon(an.Artifact), 2);
                break;
            case SkillLearned { AnnounceKind: >= 0 } sk when s.Hero(sk.HeroId) is { } skh && skh.Owner == Session.Human.Index:
                // 00b575d0 / 00a7e776 (kind 3), 00b050c8 (Witch Hut, kind 0): RPGRoot NEW_SKILL (NEW_ABILITY for a perk,
                // skill entry +0x48), the tooltip the skill's name at its mastery (entry +0x30) and its icon at that
                // mastery (entry +4[mastery]).
                {
                    bool perk = Game.Instance.Db.Skills.TryGetValue(sk.Skill, out var skd) && skd.IsPerk;
                    // The tooltip: the level-up and the seer award take names[mastery − 1] when 1 ≤ mastery ≤ count
                    // (00b5771c..00b57745), else an empty text; the Witch Hut takes names[mastery] when mastery < count
                    // (00b04f90..00b04fc1: LEA [names + mastery·12], no −12), else the empty string 00e49148 — so its box
                    // names the next mastery (Basic learned → the Advanced name) and nothing at Expert.
                    Announcements.Post(AdvTexts.Rpg(perk ? "NEW_ABILITY" : "NEW_SKILL"),
                        AdvDialogs.SkillNameAt(sk.Skill, sk.AnnounceKind == 0 ? (int)sk.Mastery : (int)sk.Mastery - 1),
                        AdvDialogs.SkillIcon(sk.Skill, (int)sk.Mastery), sk.AnnounceKind);
                }
                break;
            case SpellAwarded sa when s.Hero(sa.HeroId) is { } sah && sah.Owner == Session.Human.Index && Game.Instance.Db.Spell(sa.Spell) is { } sad:
                // The Seer Hut's spell award (00a7e536 → 009c9350): kind 1, the spell's name (00a34d00), its long description
                // (00a34d30) as the tooltip, its icon (00a351a0).
                // The Arcane Library (00429b41) and the shrines (00a811d1) fly an RPGRoot text over the hero first.
                if (sa.Fly != null) FlyTextAt(World.TileCenter(sah.Pos), AdvTexts.Rpg(sa.Fly));
                if (sa.Bank) Announcements.Post(AdvTexts.Rpg("TT_SPELL_LEARNED"), sad.Name, AdvDialogs.SpellIcon(sad), 1);
                else Announcements.Post(sad.Name, sad.Description, AdvDialogs.SpellIcon(sad), 1);
                break;
            case EnemyArtifactsTaken et when s.Hero(et.HeroId) is { } taker && (taker.Owner == Session.Human.Index || HumanCaused(player)):
                // Hero vf 0x1a0 (00b4d290): RPGRoot HERO_GOT_ENEMY_ARTIFACT flies over the winner with ICON_OFFENCE (009c9120 type 2).
                FlyTextAt(World.TileCenter(taker.Pos), AdvTexts.Rpg("HERO_GOT_ENEMY_ARTIFACT"), AdvTexts.RpgIcon("ICON_OFFENCE"));
                break;
            case ArtifactGained ag when HumanCaused(player):
                // The artifact's own name and description (Artifacts.xdb) with its icon, instead of an invented sentence.
                await Dialog(done => Message(ArtifactName(ag.Artifact),
                    Game.Instance.Db.Artifacts.TryGetValue(ag.Artifact, out var adef) ? adef.Description : "", ArtifactIcon(ag.Artifact), done));
                break;
            case SpellLearned { Silent: false } sl when HumanCaused(player):
                // Over the hero who learned it (a sign flies over its object, 009c8ef0: the object's position vf 0xa0);
                // the selected hero only stands in when that hero is not on the map.
                if ((s.Hero(sl.HeroId) is { Alive: true } learnt ? learnt : Selected) is { } hs)
                    FlyTextAt(World.TileCenter(hs.Pos), Game.Instance.Db.Spell(sl.Spell)?.Name ?? sl.Spell);
                break;
            // The box is the hero's owner's (hero gain 00b4c6b0 → the owning player's interface): a level another
            // player's hero gains in this player's turn (the defender wins, a scripted attack) is not answered here.
            case LevelUpOffered lu when HumanCaused(player) && s.Hero(lu.HeroId) is { } lh && lh.Owner == player && lh.PendingLevelUps.Count > 0:
                await LevelUp(lh);
                break;
            case ChoiceOffered co when HumanCaused(player) && s.Choice != null:
                await AnswerChoice(co);
                break;
            case Message cg when cg.Key.StartsWith("creatures_gained:") && HumanCaused(player):
            {
                // Forest Guard Emblem (00b54bcb..00b54c1d) and Defend Us All (00b558d6..00b55928): "+n" (009c8920) with the creature's icon over the hero (009c9120 type 2).
                var part = cg.Key.Split(':');
                if (!Autoplay && int.TryParse(part[1], out int gid) && s.Hero(gid) is { } gainer)
                    FlyTextAt(World.TileCenter(gainer.Pos), "+" + part[3], H5Reborn.Town.TownUi.CreatureIcon(part[2]));
                break;
            }
            case Message mg when mg.Key.StartsWith("mana_gained:") && HumanCaused(player):
            {
                // Dark Ritual (008656e0, 00865ca9..00865ce6): "+gain" (009c8920) with ICON_MANA over the hero (009c9120 type 2).
                var part = mg.Key.Split(':');
                if (!Autoplay && int.TryParse(part[1], out int rid) && s.Hero(rid) is { } ritualist)
                    FlyTextAt(World.TileCenter(ritualist.Pos), "+" + part[2], AdvTexts.RpgIcon("ICON_MANA"));
                Hud.Refresh();
                break;
            }
            case Message { Key: "already_visited" or "already_visited_week" } av when HumanCaused(player):
                // Stock wording (Text/Game/BuildingsCommon) instead of the engine's placeholder.
                await Dialog(done => Message("", AdvTexts.Get(av.Key == "already_visited" ? "Text/Game/BuildingsCommon/AlreadyVisited.txt" : AdvTexts.AlreadyVisited), null, done));
                break;
            case Message { Key: "MICROARTIFACTS_UPGRADED" } mu when HumanCaused(player):
                // CMicroartifactsUpgradedDialog (interface command 00cd7e90 from 00cd2310) → 0077ec90 → 0077eb70: a
                // message box (00676290(2)) with UIGameRoot's MICROARTIFACT_UPGRADED_ICON, _TITLE and _TEXT, and the
                // MICROARTIFACT_UPGRADED_SOUND played as it is built.
                Audio.AudioSystem.PlayNamed("MICROARTIFACT_UPGRADED_SOUND");
                await Dialog(done => Message(UiGameRoot.Text("MICROARTIFACT_UPGRADED_TITLE")?.Trim() ?? "",
                    UiGameRoot.Text("MICROARTIFACT_UPGRADED_TEXT")?.Trim() is { Length: > 0 } ut ? ut : mu.Text,
                    RootTex("MICROARTIFACT_UPGRADED_ICON"), done));
                break;
            case Message msg when HumanCaused(player) && !string.IsNullOrWhiteSpace(msg.Text):
                await Dialog(done => Message("", msg.Text, null, done));
                break;
            case H5.Adventure.Engine.TurnStarted ts:
                if (s.Players.FirstOrDefault(p => p.Index == ts.Player) is { Human: true }) _turnTimer?.NewTurn();
                if (Session.IsHotSeat)
                {
                    // Hot-seat hand-over (AdvNet.HotSeatController): between two humans the stock
                    // HotSeatBlackBg panel covers the map until the next player confirms.
                    _hotSeat ??= new AdvNet.HotSeatController(s.Players.Where(p => p.Human).Select(p => p.Index).ToHashSet());
                    if (_hotSeat.OnTurn(ts.Player))
                    {
                        var cover = AdvNet.HotSeatHandOver.Cover();
                        _dialogLayer.AddChild(cover);
                        _dialogLayer.MoveChild(cover, 0);
                        var next = s.Players.First(p => p.Index == ts.Player);
                        await Dialog(done => Message(AdvNet.HotSeatHandOver.Header, AdvNet.HotSeatHandOver.Text(next), null, done));
                        _hotSeat.Confirm();
                        cover.QueueFree();
                    }
                    World.RefreshShroud();
                    Hud.UpdateMinimap();
                }
                Hud.ShowEnemyTurn(ts.Player == Session.Human.Index ? -1 : ts.Player);
                if (ts.Player == Session.Human.Index)
                {
                    foreach (var h in s.Heroes) World.SyncHero(h);
                    // Routes kept from the last turn: shown again with today's move points.
                    if (Selected is { } h2) { World.Camera.CenterOn(h2.Pos); _plotted = null; World.ClearPath(); ShowKeptRoute(h2); }
                    else if (MyHeroes().FirstOrDefault() is { } fh) Select(fh);
                    Hud.Refresh();
                }
                break;
            case WeekStarted ws when s.Players.Count > 0:
                if (Session.IsHumanTurn)
                {
                    // 009946e0: START_OF_WEEK with weektype = the week's name and its description; a creature week
                    // shows the creature's icon (00bcd640), any other week the RPGRoot texture TEXTURE_INFO
                    // (00bcb8b0: UI/MessageBox/Message).
                    var week = AdvTexts.WeekName(ws.MoonWeek);
                    int cw = H5.Adventure.Engine.MoonCalendar.CreatureOf(Session.Db.MoonWeekIndex(ws.MoonWeek));
                    var icon = cw != 0 && Session.Db.EnumName("CreatureType", cw) is { } cid ? H5Reborn.Town.TownUi.CreatureIcon(cid)
                        : AdvTexts.RpgIcon("TEXTURE_INFO");
                    await Dialog(done => Message(AdvTexts.Get(AdvTexts.StartOfWeek, ("weektype", week)), AdvTexts.WeekDescription(ws.MoonWeek), icon, done));
                }
                break;
            case PlayerEliminated pe:
                // The end check 009954e0 gives every player whose status (vf 0x6c) became 3 a CVictoryDialogLogEntry with
                // won = 0 in its own log (00a7d1d0 → 00a7d0e0 by the player's vf 0x9c): case 0xd shows the loser the
                // mission results with the _LOOSE texts, as a lost game. The other players still playing (status 1)
                // get an announcement of kind 5 (00c20bb0 → 00a7d560) when the loser's vf 0x78 (CPlayer +0x628, set only by the silent
                // defeat vf 0x7c(1) of CDefeatPlayerCmd 0042f460, which the rules never use) is clear:
                // icon RPGRoot DEFEAT_OTHER_PLAYERS_MESSAGE_ICON, tooltip DEFEAT_OTHER_PLAYERS_MESSAGE_TOOLTIP, and
                // 00667fd0 sets kind 5's text to WinLooseMessages player_defeated with PlayerName (004fdb60(loser, 1)).
                if (pe.Player == Session.Human.Index) { if (!IsCampaignMission) await MissionEnd(false, "eliminated (objective failed / no town or hero)"); }
                else if (Session.Human.Alive && !Session.S.Finished)
                    Announcements.Post((UiGameRoot.RelatedText("WinLooseMessages", "player_defeated") ?? "").Replace("<value=PlayerName>", TeamPlayerName(pe.Player)),
                        AdvTexts.Rpg("DEFEAT_OTHER_PLAYERS_MESSAGE_TOOLTIP"), AdvTexts.RpgIcon("DEFEAT_OTHER_PLAYERS_MESSAGE_ICON"), AnnouncementBoxes.DefeatKind);
                break;
            case ObjectiveChanged oc when oc.Player == Session.Human.Index && oc.Shown:
                // 00c5fec0: a shown objective's new state is announced to its player (009c96b0 → 00a7d560) with the
                // RPGRoot texts and icon of the state, and its sound plays.
                {
                    string key = oc.State switch { 2 => "NEW_OBJECTIVE", 3 => "OBJECTIVE_COMPLETED", _ => "OBJECTIVE_FAILED" };
                    Announcements.Post(AdvTexts.Rpg(key + "_TEXT"), AdvTexts.Rpg(key + "_TOOLTIP"), AdvTexts.RpgIcon(key + "_ICON"), AnnouncementBoxes.ObjectiveKind);
                    H5Reborn.Audio.AdventureEventAudio.ObjectiveState(oc.State);
                }
                break;
            case H5.Adventure.Engine.GameEnded ge:
                bool won = ge.WinnerTeam == Session.Human.Team;
                if (won) RecordHallOfFame();
                // A campaign mission's end is shown (and continued) by ScriptUiBridge.
                if (!IsCampaignMission) await MissionEnd(won, ge.Reason);
                break;
            case BattleRequested:
                // The battle starts once playback is idle (see _Process).
                break;
        }
    }

    bool IsCampaignMission => Campaign.CampaignFlow.Active is { } a && a.Session == Session;

    /// <summary>
    /// The mission-end window (005a5d90 case 0xd → UI/MissionResults); Close returns to the main menu. The message is the
    /// log entry's +0x14: the player's vf 0x84 text (player +0x170) for a winner, +0xc further (+0x17c) for a loser
    /// (009958bc / 00995948) — the map player's VictoryMessageRef / DefeatMessageRef, an empty one replaced at the game's
    /// start (00c9fa80) by RPGRoot DEFAULT_VICTORY_MESSAGE / DEFAULT_DEFEAT_MESSAGE.
    /// </summary>
    Task MissionEnd(bool won, string why = "")
    {
        if (Autoplay)
        {
            // Test runs end with the game: the results window would take the player back to the menu.
            Autoplay = false;
            GD.Print($"[H5] adventure autoplay: mission {(won ? "won" : "lost")} on day {Session.S.Day} ({why}), hash {Session.S.ComputeHash()}");
            var hs = Session.S;
            GD.Print("[H5] autoplay: end state: heroes " + string.Join(", ", hs.Heroes.Where(h => h.Owner == Session.Human.Index).Select(h => $"{h.Name} alive {h.Alive} at {h.Pos}"))
                + "; objectives " + string.Join(", ", (hs.Objectives ?? new()).Where(o => o.Player == Session.Human.Index).Select(o => $"{o.Name} state {o.State}")));
            AutoplayFinished?.Invoke();
        }
        return MissionEndWindow(won);
    }

    /// <summary>Dev (`--adventure-open=netwon|netlost`): the mission end window as a network game shows it (state marked networked).</summary>
    public void DevNetworkEnd(bool won)
    {
        Session.S.Networked = true;
        _ = MissionEndWindow(won);
    }

    Task MissionEndWindow(bool won) => Dialog(done => _dialogLayer.AddChild(new Campaign.MissionResultsScreen(won,
        EndMessage(won), () => { done(); ReturnToMainMenu(); }, Session.Game.Summary(Session.Human.Index)) { Adventure = this }));

    string EndMessage(bool won)
    {
        // 005a5d90 case 0xd in a network game (0058e2f0 +0x7c set; ours AdvState.Networked): the message is replaced by
        // WinLooseMessages MPPlayerWonMessage for a winner, else MPPLayerSurrenderedMessage when the player surrendered
        // (player vf 0x74 = +0x248, set by vf 0x80 = 004fb800, the hot-seat Surrender: `PlayerState.Surrendered`) or
        // MPPlayerDefeatedMessage, with PlayerName = 004fdb60(player, 1); 00b8f110 substitutes it.
        string mpKey = won ? "MPPlayerWonMessage" : Session.Human.Surrendered ? "MPPLayerSurrenderedMessage" : "MPPlayerDefeatedMessage";
        if (Session.S.Networked && UiGameRoot.RelatedText("WinLooseMessages", mpKey) is { } mpText)
            return mpText.Replace("<value=PlayerName>", TeamPlayerName(Session.Human.Index));
        var mp = Session.Game.Map.Players.ElementAtOrDefault(Session.Human.Index);
        return (won ? mp?.VictoryMessage : mp?.DefeatMessage) ?? AdvTexts.Get(won ? AdvTexts.Victory : AdvTexts.Defeat);
    }

    Task Dialog(Action<Action> open)
    {
        var tcs = new TaskCompletionSource();
        var before = new HashSet<Node>(_dialogLayer.GetChildren());
        open(() => tcs.TrySetResult());
        // Automated runs close boxes by themselves after a moment (so screenshots still catch them).
        // Only the boxes this dialog opened: screens opened meanwhile (a town via --town-open) share the layer.
        if (Autoplay || DevAutoCloseBoxes)
        {
            var mine = _dialogLayer.GetChildren().Where(c => !before.Contains(c)).ToList();
            GetTree().CreateTimer(0.6).Timeout += () =>
            {
                foreach (var c in mine) if (IsInstanceValid(c)) c.QueueFree();
                tcs.TrySetResult();
            };
        }
        return tcs.Task;
    }

    async Task AnimateMove(HeroMoved m, int player)
    {
        var hero = World.HeroNode(m.HeroId);
        if (hero == null || m.Path.Count == 0) return;
        bool visible = m.Path.Any(World.IsExplored) || HumanCaused(player);
        if (!visible) return;
        var h = Session.S.Hero(m.HeroId);
        if (h != null && m.Path[0].Floor != World.Floor && HumanCaused(player)) World.SetFloor(m.Path[0].Floor);
        bool human = HumanCaused(player);
        // adventure_speed_human / adventure_speed_ai (defaults 1 and 2) scale the walk; the exe reads
        // them per side as max(value, 0) (FUN_008da900; setvars registered in FUN_008e45c0).
        float mult = Math.Max(H5Reborn.Options.OptionsStore.GetFloat(human ? "adventure_speed_human" : "adventure_speed_ai", human ? 1 : 2), 0.25f);
        if (Autoplay) mult *= 4;
        // The walk as the exe plans it (hero vf 0x50 = 008db170 → 004b66f0 → 008b8a70, the "move" clip):
        // speed per ms = the clip's (SBasicSkelAnim) MovementSpeed · SpeedFactor · 0.001, or 0.003 when MovementSpeed ≤ 0
        // (008b85e0), times the hero animation's speed +0x40 (= the adventure_speed option, 008dffd0 → 004b66a0).
        // The clip's own forward drift is stripped at build time (CharacterBuilder.AddInPlaceTrack), so the node carries the travel.
        float msSpeed = (hero.GroundSpeeds.TryGetValue("move", out var gs) && gs > 0 ? gs : 3f) * 0.001f * mult;
        if (hero.Has("move"))
        {
            hero.Play("move", loop: true);
            hero.Player.SpeedScale = hero.SpeedFactor("move") * mult;
        }

        // The route's points: the hero's position, then each tile's stand point (3D, the heights included).
        var pts = new List<Vector3> { hero.Position };
        foreach (var t in m.Path)
        {
            var c = World.StandPoint(t);
            if (c.DistanceSquaredTo(pts[^1]) < 1e-6f) continue;
            pts.Add(c);
        }
        if (pts.Count < 2) { if (hero.Has("idle00")) hero.Play("idle00", loop: true); return; }
        float yaw = hero.Rotation.Y;

        // Map +y is Godot −Z; original models face local +Z (see ArenaGrid.FacingYaw).
        static float YawOf(Vector3 d) => Mathf.Atan2(d.X, d.Z);

        // 005b08e0: a route marker is dropped once the hero's arrival at its cell is less than 200 ms away (008e5080 →
        // 008e4510). The arrival times come from the move start 008dffd0 → 008de5a0(list, S, points, n): entry i =
        // S + 008b8680("move", route points 0..i) = round(3D polyline length / speed) ms, where S is also the start the
        // walk is planned from (vf 0x50 gets the same −0x7c): the turn on the spot below is not in the list, so the
        // clock starts with the turn and the markers go that much earlier than the hero reaches them.
        bool own = human && m.HeroId == SelectedHeroId;
        var reach = new List<(Tile Tile, float Ms)>();
        if (own)
        {
            var at = hero.Position;
            float len = 0;
            foreach (var t in m.Path)
            {
                var c = World.StandPoint(t);
                len += c.DistanceTo(at);
                at = c;
                reach.Add((t, Mathf.Round(len / msSpeed) - 200));
            }
        }
        int passed = 0;
        ulong walkStart = Time.GetTicksMsec();
        void Pass()
        {
            float now = Time.GetTicksMsec() - walkStart;
            while (passed < reach.Count && reach[passed].Ms <= now) World.PassPath(reach[passed++].Tile);
        }

        // 008b8a70 (its "no turn" flag clear, as 008db170 calls it): first a turn on the spot (008b88b0, event type 6)
        // from the current facing to the first leg's direction, by the shortest way, |Δ| = |fmod(Δ + π, 2π) ∓ π|; it
        // takes round(|Δ| / π / speed) ms (00a44030: π radians in the time the walk covers one unit), then the walk.
        // How the turn is eased between its ends (type-6 evaluation) is not traced: ours is linear.
        float wantYaw = YawOf(pts[1] - pts[0]);
        float turn = Mathf.Abs(Mathf.AngleDifference(yaw, wantYaw));
        float turnMs = Mathf.Round(turn / Mathf.Pi / msSpeed);
        if (turnMs > 0)
        {
            float from = yaw;
            while (true)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsInstanceValid(hero)) return;
                if (own) Pass();
                float f = Math.Min(1, (Time.GetTicksMsec() - walkStart) / turnMs);
                yaw = Mathf.LerpAngle(from, wantYaw, f);
                hero.Rotation = new Vector3(0, yaw, 0);
                if (f >= 1) break;
            }
        }

        // The walk (event type 4, evaluated by 008b7b70 → 00a449f0 → 00a44150): distance = elapsed ms · speed along a
        // Catmull-Rom curve through the points (tangent at point i = 0.5 · (P[i+1] − P[i−1]), the end points' own
        // neighbours repeated), each leg's parameter = the distance into it / its straight length; the hero faces the
        // curve's tangent (atan2 of its derivative), so he turns while he walks round a corner.
        var chord = new float[pts.Count - 1];
        float total = 0;
        for (int i = 0; i < chord.Length; i++) total += chord[i] = pts[i].DistanceTo(pts[i + 1]);
        ulong legStart = Time.GetTicksMsec();
        while (true)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!IsInstanceValid(hero)) return;
            if (own) Pass();
            float d = (Time.GetTicksMsec() - legStart) * msSpeed;
            if (d >= total) break;
            int leg = 0;
            while (leg < chord.Length - 1 && d >= chord[leg]) d -= chord[leg++];
            float u = d / chord[leg];
            Vector3 p0 = pts[leg], p1 = pts[leg + 1];
            Vector3 pm = pts[Math.Max(leg - 1, 0)], p2 = pts[Math.Min(leg + 2, pts.Count - 1)];
            Vector3 m0 = (p1 - pm) * 0.5f, m1 = (p2 - p0) * 0.5f, dd = p1 - p0;
            Vector3 ca = m0 + m1 - 2 * dd, cb = 3 * dd - 2 * m0 - m1;
            hero.Position = ((ca * u + cb) * u + m0) * u + p0;
            var tangent = (2 * cb + 3 * ca * u) * u + m0;
            if (tangent.X * tangent.X + tangent.Z * tangent.Z > 1e-8f)
            {
                yaw = YawOf(tangent);
                hero.Rotation = new Vector3(0, yaw, 0);
            }
            if (human) World.Camera.Follow(hero.Position);
            if (Verbose) GD.Print($"[H5] walk t={Time.GetTicksMsec()} leg={leg} u={u:F3} pos=({hero.Position.X:F3},{hero.Position.Y:F3},{hero.Position.Z:F3}) yaw={Mathf.RadToDeg(yaw):F1}");
            DevWalkFrame?.Invoke();
        }
        hero.Position = pts[^1];
        if (human) World.Camera.StopFollow();
        // 004b66f0 then turns the hero on the spot (008b8e40 type 6, clip "idle00") to the final facing 008df7e0: for a plain
        // walk atan2(stop − previous tile), the last leg — what the curve's end tangent above already gives. Its other cases
        // (face the next tile when stopping one short with the hero's vf 0x5c flag, a kind-3 object's angle, 0.0 on a floor
        // whose vf 0x5c is 0) are not ported (GAP).
        if (hero.Has("idle00")) hero.Play("idle00", loop: true);
    }

    /// <summary>Dev (`--adventure-open=sign`): a script sign (ShowFlyingSign, time 3 s) over the selected hero and a map
    /// sign three units east of him, for screenshots.</summary>
    internal void DevScriptSign()
    {
        if (Selected is not { } h) return;
        var at = World.TileCenter(h.Pos);
        FlyTextAt(at, "Script sign", reserveMs: 0, scriptTime: 3);
        FlyTextAt(at + new Vector3(3, 0, 0), "Map sign");
    }

    /// <summary>Dev (`--adventure-walk-shots`): called on every frame of a walk.</summary>
    public static Action? DevWalkFrame;

    async Task LevelUp(HeroState h)
    {
        while (h.PendingLevelUps.Count > 0)
        {
            var offer = h.PendingLevelUps[0];
            int pick = 0;
            if (Autoplay) pick = 0;
            else await Dialog(done => AdvDialogs.LevelUp(_dialogLayer, h, offer, p => { pick = p; done(); }));
            if (!Session.Apply(new ChooseLevelUpCmd(h.Id, pick)).Ok) break;
            // Network game: the host answers with an update that replaces the hero; a further level is asked then, on
            // the fresh copy (OwedLevelUp), not on this one whose list the answer has not reached yet.
            if (Session.IsRemote) break;
        }
    }

    async Task AnswerChoice(ChoiceOffered co)
    {
        var c = Session.S.Choice!;
        bool accept = true;
        int option = 0;
        if (!Autoplay)
        {
            switch (c.Kind)
            {
                case "chest":
                    await Dialog(done => AdvDialogs.Choose2(_dialogLayer, AdvTexts.Get(AdvTexts.ChestTitle), AdvTexts.Get(AdvTexts.ChestDesc), null,
                        (null, AdvTexts.Get(AdvTexts.ChestGold, ("gold", c.Gold))), (null, AdvTexts.Get(AdvTexts.ChestExp, ("exp", c.Experience))), p => { option = p; done(); }));
                    break;
                case "bank_search":
                    await Dialog(done => AdvDialogs.YesNo(_dialogLayer, ObjectName(c.Object), ObjectMessage(c.Object, 2), null, y => { accept = y; done(); }));
                    break;
                case "fight_guards":
                    // 005a5d90 type 6 (entry 009a7980, from the dwelling 009a5c30 and SearchDialog 2 banks 009ccce0): a
                    // question box titled with the object's name, text RPGRoot ADVENTURE_DO_YOU_WANT_TO_FIGHT_GUARDS.
                    await Dialog(done => AdvDialogs.YesNo(_dialogLayer, ObjectName(c.Object), AdvTexts.Rpg("ADVENTURE_DO_YOU_WANT_TO_FIGHT_GUARDS"), null, y => { accept = y; done(); }));
                    break;
                case "border_guard":
                {
                    // BorderguardBox (006ab6f0, 005a5d90 case 0x13): ID_BORDERGUARD texts by key colour, Accept / Refuse.
                    int col = Session.Map.Objects[c.Object].Shared.Color;
                    string Bg(string id) => BorderGuardText(id);
                    Texture2D? Tex(string name) => Game.Instance.LoadTexture($"Textures/Interface/Borderguard/{name}.xdb");
                    int pick = 1;
                    await Dialog(done => AdvDialogs.Choose2(_dialogLayer, Bg($"ID_TITLE_TEXT_{col}"), Bg($"ID_DESCRIPTION_POS_{col}"), Tex("Face_Texture"),
                        (Tex("Accept_Texture"), Bg("ID_ACCEPT_TEXT")), (Tex("Decline_Texture"), Bg("ID_DECLINE_TEXT")), p => { pick = p; done(); }, Bg("ID_HEADER_TEXT")));
                    accept = pick == 0;
                    break;
                }
                case "attack_or_defence_2" or "attack_or_defence_1" or "spellpower_or_knowledge_1" when SelectAttributeBox(c.Object) is { } sel:
                    // CSelectAttribBuildingLogEntry (005a5d90 case 0x15 → 006af7f0 / 006af4b0): DefaultStats
                    // SelectAttributeBuildings of the building type — title, choice header, description, the hero's
                    // face and the two variants' icons and texts.
                    await Dialog(done => SelectAttributeDialog(Session.S.Hero(c.Hero), sel, p => { option = p; done(); }));
                    break;
                case "monster_flee" when Session.S.Choice?.Creatures is { Count: > 0 } fleeing:
                {
                    int pick = -1;
                    await Dialog(done => FleeBox(c.Object, fleeing, p => { pick = p; done(); }));
                    if (pick < 0) option = -1;
                    else accept = pick == 0;
                    break;
                }
                case "sanctuary":
                    // CEnterSanctuaryDialogLogEntry (005a5d90): the adventure screen's related text T_ENTER_SANCTUARY_CONFIMRATION
                    // (UI/AdventureScreen-heavy/EnterSanctuary.txt) in a yes / no box with no header (00679150(1, 0, …)); 00679150 →
                    // 00677d80 gives a question box the UIGameRoot ID_CONFIRM_ICO picture (00675cf0).
                    await Dialog(done => AdvDialogs.YesNo(_dialogLayer, "", AdvTexts.Get("UI/AdventureScreen-heavy/EnterSanctuary.txt"),
                        UiResources.Instance.Texture(UiGameRoot.Texture("ID_CONFIRM_ICO")), y => { accept = y; done(); }));
                    break;
                case "join_free" or "join_paid":
                {
                    int pick = -1;
                    await Dialog(done => JoinBox(c, p => { pick = p; done(); }));
                    if (pick < 0) option = -1;
                    else accept = pick == 0;
                    break;
                }
                case "shipyard":
                    await Dialog(done => AdvDialogs.Shipyard(_dialogLayer, Session.S.Players.First(p => p.Index == Session.S.Hero(c.Hero)!.Owner), Session.Game.ShipyardStatus(c.Object), y => { accept = y; done(); }));
                    break;
                default:
                    await Dialog(done => AdvDialogs.YesNo(_dialogLayer, ObjectName(c.Object), c.Kind.Replace('_', ' '), null, y => { accept = y; done(); }));
                    break;
            }
        }
        Session.Apply(new AnswerChoiceCmd(accept, option));
    }

    /// <summary>
    /// The monster part of the join and flee boxes (006ad750 over the stack of monster vf 0x14 — 004eed60: the live stack with
    /// the largest Power × count, first on a tie): face = that creature's icon (004bcca0); one live stack (0045a320 ≤ 1) →
    /// name = its creature, count = its count; several → RPGRoot MONSTERS_ARMY_NAME and an empty count. The face gets a
    /// clicking tooltip creator (00675d30): one stack → the SCreatureInfoTooltip of that stack (004bd5d0, drawn by the
    /// creature tooltip 00575590 → 00575430), several → the monster's own map tooltip (vf 0x28 = 004efc30, the
    /// MONSTER_TOOLTIP_WND_ID window).
    /// </summary>
    (Stack Main, bool Several, Texture2D? Face, string Desc) MonsterPart(List<Stack> stacks, string text)
    {
        var live = stacks.Where(f => f.Count > 0).ToList();
        var main = live.OrderByDescending(f => (long)(Game.Instance.Db.Creatures.GetValueOrDefault(f.Creature)?.Power ?? 0) * f.Count)
            .FirstOrDefault() ?? stacks[0];
        bool several = live.Count > 1;
        string desc = text.Replace("<value=count>", several ? "" : main.Count.ToString())
            .Replace("<value=name>", several ? AdvTexts.Rpg("MONSTERS_ARMY_NAME") : CreatureName(main.Creature));
        return (main, several, H5Reborn.Town.TownUi.CreatureIcon(main.Creature), desc);
    }

    void AttachMonsterFaceInfo(UiScreen box, int monster, Stack main, bool several)
    {
        if (box.Find("Face") is not { } face) return;
        // 00675d62: 006b7c80 — the creator's level picks the monster window's page (short on the press, full after
        // ToFullTooltipDelay); whether the one-stack creature tooltip (SCreatureInfoTooltip) reads the level is not traced.
        H5Reborn.Ui.ClickingTooltip.SetPaged(face, full => several
            ? (monster >= 0 && monster < Session.Map.Objects.Count ? Interaction.AdvTooltip.MonsterWindow(this, Session.Map.Objects[monster], full) : null)
            : CreatureTooltip.BuildStack(main.Creature, main.Count));
    }

    static Texture2D? RootTex(string id) => UiResources.Instance.Texture(UiGameRoot.Texture(id));

    /// <summary>The Pursue! / Leave them box over the fleeing stacks: <paramref name="picked"/> 0 pursue, 1 leave, −1 cancel.</summary>
    UiScreen FleeBox(int monster, List<Stack> fleeing, Action<int> picked)
    {
        // CFleeFightNotify → 006aeec0 → 006ae0d0: Box2p (00676290(0)) with ID_MONSTER_FLEE_BOX's related texts —
        // title ID_FLEE_TITLE, header ID_HEADER_TEXT, title_tooltip; the description ID_FLEE_DESC through 006ad750
        // (MonsterPart). Choice +0x10c (left) = JOIN_PURSUE_TEXTURE / ID_PURSUE_TEXT / PURSUE_TOOLTIP, +0x110 (right) =
        // JOIN_LEAVE_TEXTURE / ID_LEAVE_TEXT / LEAVE_TOOLTIP, both enabled (vf 0x3c(1)), OK disabled (00675760(2, 0)) until
        // a side is picked; last the tutorial hint marker TUTORIAL_HINT_FLEE_UNIQUE_ID (vf 0x8c).
        // Slot 0 Pursue! → the fight, slot 1 Leave them → CMonsterFleeCmd; Escape → slot 2, the cancel (−1).
        string Fb(string id) => UiGameRoot.RelatedText("ID_MONSTER_FLEE_BOX", id) ?? "";
        var (main, several, face, desc) = MonsterPart(fleeing, Fb("ID_FLEE_DESC"));
        var box = AdvDialogs.Choose2(_dialogLayer, Fb("ID_FLEE_TITLE"), desc, face,
            (RootTex("JOIN_PURSUE_TEXTURE"), Fb("ID_PURSUE_TEXT")), (RootTex("JOIN_LEAVE_TEXTURE"), Fb("ID_LEAVE_TEXT")),
            picked, Fb("ID_HEADER_TEXT"),
            tooltips: (Fb("title_tooltip"), UiGameRoot.Text("PURSUE_TOOLTIP"), UiGameRoot.Text("LEAVE_TOOLTIP")),
            escape: () => picked(-1));
        AttachMonsterFaceInfo(box, monster, main, several);
        AdvDialogs.AddTutorialHintMarker(box, "TUTORIAL_HINT_FLEE_UNIQUE_ID");
        return box;
    }

    /// <summary>The join box, free or for money: <paramref name="picked"/> 0 join, 1 refuse, −1 cancel.</summary>
    UiScreen JoinBox(PendingChoice c, Action<int> picked)
    {
        // CFleeJoinNotify (005a5d90 case 7) → 006ad9e0: Box2p (00676290(0)) with ID_MONSTER_JOIN_BOX's related texts; the
        // tutorial hint marker TUTORIAL_HINT_JOIN_UNIQUE_ID (vf 0x8c) first; title = "title", header = "header"; the
        // description "description" = <value=jointext><value=undead>: jointext = free_join or money_join (009d04a0: the
        // free flag) with cost = the price (offer +0x18 of +0x1c); undead = convert_to_undead with undead_name and
        // undead_number when the offer names a converted creature (Herald of Death) — the stock text reads
        // <value=undead_count>, which the exe never sets, so that value stays empty. Then 006ad750 (MonsterPart) over
        // the monster's own stacks. Right choice (slot 1) enabled: JOIN_DECLINE_TEXTURE / ID_DECLINE_TEXT /
        // REFUSE_TOOLTIP; left (slot 0) enabled when the join is free or the player's gold covers the price:
        // JOIN_ACCEPT_TEXTURE / ID_ACCEPT_TEXT (ID_NOGOLD_TEXT when not) / JOIN_TOOLTIP; OK disabled; title_tooltip.
        string Jb(string id) => UiGameRoot.RelatedText("ID_MONSTER_JOIN_BOX", id) ?? "";
        bool free = c.Kind == "join_free";
        var own = Session.S.Obj(c.Object).Guards.Where(g => g != null).Select(g => g!).ToList();
        if (own.Count == 0) own = c.Creatures;
        string join = Jb(free ? "free_join" : "money_join").Replace("<value=cost>", c.Gold.ToString());
        var converted = c.Creatures.FirstOrDefault(o => own.All(g => g.Creature != o.Creature));
        string undead = converted == null ? "" : Jb("convert_to_undead").Replace("<value=undead_name>", CreatureName(converted.Creature))
            .Replace("<value=undead_number>", converted.Count.ToString());
        var (main, several, face, desc) = MonsterPart(own, Jb("description").Replace("<value=jointext>", join).Replace("<value=undead>", undead));
        int gold = Session.S.Hero(c.Hero) is { } h ? Session.S.Players.FirstOrDefault(p => p.Index == h.Owner)?.Purse[Purse.Gold] ?? 0 : 0;
        bool canPay = free || gold >= c.Gold;
        var box = AdvDialogs.Choose2(_dialogLayer, Jb("title"), desc, face,
            (RootTex("JOIN_ACCEPT_TEXTURE"), Jb(canPay ? "ID_ACCEPT_TEXT" : "ID_NOGOLD_TEXT")), (RootTex("JOIN_DECLINE_TEXTURE"), Jb("ID_DECLINE_TEXT")),
            picked, Jb("header"),
            tooltips: (Jb("title_tooltip"), UiGameRoot.Text("JOIN_TOOLTIP"), UiGameRoot.Text("REFUSE_TOOLTIP")),
            escape: () => picked(-1), leftEnabled: canPay);
        AdvDialogs.AddTutorialHintMarker(box, "TUTORIAL_HINT_JOIN_UNIQUE_ID");
        AttachMonsterFaceInfo(box, c.Object, main, several);
        return box;
    }

    /// <summary>Dev (`--adventure-open=message|warning|question`): a standard box with no picture of its own (default icon check).</summary>
    public void DevStandardBox(string kind)
    {
        string text = AdvTexts.Get("UI/AdventureScreen-heavy/EnterSanctuary.txt");
        if (kind == "question") AdvDialogs.YesNo(_dialogLayer, "", text, null, _ => { });
        else AdvDialogs.Message(_dialogLayer, "", text, null, null, warning: kind == "warning");
    }

    /// <summary>Dev (`--adventure-open=dig|forge|week`): the selected hero digs where he stands (no question) / the Arcane Forge's upgrade box / the start-of-week box.</summary>
    public void DevDigOrForge(string kind)
    {
        if (kind == "forge") _ = PlayEvent(new Message("MICROARTIFACTS_UPGRADED", ""), Session.Human.Index);
        else if (kind == "week") _ = PlayEvent(new WeekStarted(Session.S.Week, Session.S.MoonWeek), Session.Human.Index);
        else if (Selected is { } hero) GD.Print($"[H5] dev dig at {hero.Pos}: {Session.Apply(new DigCmd(hero.Id) { Player = Session.Human.Index }).Error ?? "ok"}");
    }

    /// <summary>
    /// Dev (`--adventure-open=garrison`): the garrison screen (005a5d90 case 0x1c) for the first own hero and the map's
    /// first garrison (else its first mine), made the human player's for the run with the hero put on its entrance; when the building holds nothing the
    /// hero's last stack is split into it, so both rows have a stack to drag.
    /// </summary>
    public void DevGarrison()
    {
        if ((Selected ?? MyHeroes().FirstOrDefault()) is not { } hero) return;
        var o = Session.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Garrison)
            ?? Session.Map.Objects.FirstOrDefault(o => o.Kind is ObjectKind.Mine or ObjectKind.AbandonedMine);
        if (o == null) { GD.Print("[H5] dev garrison: no garrison or mine on this map"); return; }
        var os = Session.S.Obj(o.Index);
        os.Owner = Session.Human.Index;
        // The hero stands at the building (the screen's moves need the two armies together).
        if (!o.ActiveTiles.Contains(hero.Pos)) { hero.Pos = o.FirstActiveTile; World.SyncHero(hero); }
        if (!os.Army.Any(st => st is { Count: > 0 }) && System.Array.FindLastIndex(hero.Army, st => st is { Count: > 1 }) is var i and >= 0)
        {
            int half = hero.Army[i]!.Count / 2;
            hero.Army[i]!.Count -= half;
            os.Army[0] = new Stack(hero.Army[i]!.Creature, half);
        }
        Hud.Visible = false;
        var garrison = new GarrisonScreen(this, hero.Id, o.Index);
        garrison.TreeExited += () => { Hud.Visible = true; Hud.Refresh(); };
        AddChild(garrison);
    }

    /// <summary>
    /// Dev (`--adventure-open=flee|join|joinpaid`, `+info` = with the face's right button held, `+army` = over the first
    /// monster with several stacks): the flee or join box over the first wandering monster, answered with nothing.
    /// </summary>
    public void DevFleeBox(string kind = "flee")
    {
        bool info = kind.EndsWith("+info"), army = kind.Contains("+army");
        kind = kind.Split('+')[0];
        var m = Session.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Monster && Session.S.Objects.TryGetValue(o.Index, out var st)
            && st.Guards.Count(g => g is { Count: > 0 }) is var n && (army ? n > 1 : n > 0))
            ?? Session.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Monster && Session.S.Objects.TryGetValue(o.Index, out var st) && st.Guards.Any(g => g is { Count: > 1 }));
        if (m == null) return;
        // `+army` on a map whose monsters all have one stack: the dev run splits the first one in two.
        if (army && Session.S.Objects[m.Index].Guards is { Count: 1 } one && one[0].Count > 1)
        {
            int half = one[0].Count / 2;
            one[0].Count -= half;
            one.Add(new Stack(one[0].Creature, half));
        }
        var stacks = Session.S.Objects[m.Index].Guards.Where(g => g != null).Select(g => g!).ToList();
        var box = kind == "flee" ? FleeBox(m.Index, stacks, _ => { })
            : JoinBox(new PendingChoice { Kind = kind == "join" ? "join_free" : "join_paid", Hero = MyHeroes().FirstOrDefault()?.Id ?? -1, Object = m.Index,
            Gold = kind == "join" ? 0 : stacks.Sum(g => (Game.Instance.Db.Creatures.GetValueOrDefault(g.Creature)?.Cost.Gold ?? 0) * g.Count) * 3, Creatures = stacks }, _ => { });
        if (info && box.Find("Face") is { } face)
            Callable.From(() => face.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true })).CallDeferred();
    }

    /// <summary>
    /// Dev (`--adventure-open=aiattack`): the first computer player's hero attacks the selected hero where he stands, as
    /// in that player's turn — the human defends on the combat screen (side 1), or gets his quick combat results.
    /// </summary>
    public void DevAiAttack()
    {
        if (Selected is not { } mine || Session.S.Battle != null) return;
        var foe = Session.S.Heroes.FirstOrDefault(h => h.Alive && h.Owner >= 0 && h.Owner != mine.Owner && Session.Game.Player(h.Owner) is { Human: false });
        if (foe == null) { GD.Print("[H5] ai attack: no computer hero"); return; }
        GD.Print($"[H5] ai attack: hero {foe.Id} attacks hero {mine.Id}");
        Session.Game.ScriptStartBattle(foe, mine.Id, -1, mine.Pos, mine.Army.Live().Select(s => s.Snapshot()).ToList(), false);
    }

    /// <summary>
    /// Dev (`--adventure-open=capture`): the first two towns in map order that the human does not own become his, the
    /// later one first, as a script's SetObjectOwner takes them (ScriptCaptureTown): the town list (vf 0xc4: starting
    /// towns in map order, then the joined ones in the order they joined) then shows them out of map order.
    /// </summary>
    public void DevCaptureTown()
    {
        var g = Session.Game;
        var me = Session.Human;
        var towns = Session.S.Towns.Where(t => t.Object >= 0 && t.Owner != me.Index).OrderBy(t => t.Object).Take(2).Reverse().ToList();
        var events = g.RunScriptAction(() => { foreach (var t in towns) g.ScriptCaptureTown(null, t, me.Index); });
        GD.Print($"[H5] dev capture towns {string.Join(", ", towns.Select(t => t.Object))}; list: {string.Join(", ", g.TownsOf(me.Index).Select(t => $"{t.Object} {t.Type}"))}");
        Session.EnqueueScripted(events.Select(e => (e, me.Index)));
    }

    /// <summary>
    /// Dev (`--adventure-open=owedlevel`): the selected hero gains his next level's experience outside any command, as
    /// when he wins a defence in a computer player's turn: no event reaches the screen and the level-up box is owed.
    /// </summary>
    public void DevOweLevelUp()
    {
        if (Selected is not { } h) return;
        Session.Game.GainExperience(h, Game.Instance.Db.Experience.For(h.Level + 1) - h.Experience, modifiersApplied: true);
        GD.Print($"[H5] owed level-up: hero {h.Id} level {h.Level} pending {h.PendingLevelUps.Count}");
    }

    // ---------------------------------------------------------------- battles

    /// <summary>
    /// The pending battle may be a quick combat (the fight commands' test 00c1ef30 with the local option
    /// adventure_quick_combat, DAT_010d6a84): see <see cref="QuickCombatScreen"/>. A script's StartCombat gives the
    /// fight's quick flag itself (its allowQuickCombat argument).
    /// </summary>
    bool QuickCombatWanted(PendingBattle pb)
    {
        if (GetNodeOrNull<Campaign.ScriptUiBridge>("ScriptUiBridge")?.Host?.World.PendingCombat is { AllowQuickCombat: false }) return false;
        return Session.Game.QuickCombatAllowed(pb, Options.OptionsStore.GetBool("adventure_quick_combat"));
    }

    /// <summary>Dev (`--adventure-quick-press=Close|Replay|none|hold`, turns the quick combat option on): the message the quick
    /// combat results get once the result is shown; none = the result stays up, hold = the combat never starts (in progress).</summary>
    public static string? DevQuickPress;

    void StartBattle(bool replay = false)
    {
        var pb = Session.S.Battle!;
        if (Autoplay && !AutoplayRealCombat)
        {
            Save.SaveManager.SaveBeforeCombat(this);
            string ObjArmy(int o) => Session.S.Objects.TryGetValue(o, out var os) ? $"{(o < Session.Map.Objects.Count ? Session.Map.Objects[o].Kind : default)} [{string.Join(" ", os.Army.Concat(os.Guards).Where(a => a is { Count: > 0 }).Select(a => $"{a!.Creature}x{a.Count}"))}]" : "?";
            string Army(int hero) => Session.S.Heroes.FirstOrDefault(h => h.Id == hero) is { } bh ? $"{bh.Name} [{string.Join(" ", bh.Army.Where(a => a is { Count: > 0 }).Select(a => $"{a!.Creature}x{a.Count}"))}]" : "-";
            GD.Print($"[H5] autoplay: battle day {Session.S.Day}: {Army(pb.AttackerHero)} vs {(pb.DefenderHero >= 0 ? Army(pb.DefenderHero) : $"object {pb.DefenderObject} {ObjArmy(pb.DefenderObject)}")} at {pb.Where}");
            Session.QuickCombat();
            return;
        }
        var sides = H5Reborn.AdvNet.HotSeatBattles.HumanSides(Session.S, pb);
        // The retreat box reads the side's player's gold (00570cf0: resources entry 6).
        long SideGold(int side) => Session.Game.BattleSideOwner(pb, side) is var o && o >= 0
            ? Session.S.Players.FirstOrDefault(p => p.Index == o)?.Purse[H5.Adventure.State.Purse.Gold] ?? 0 : 0;
        if (!replay && !(Autoplay && AutoplayRealCombat) && QuickCombatWanted(pb))
        {
            // 008545b0 → 005a5d90 case 0x35: the results screen in its quick mode instead of the combat screen (no
            // save_before_combat: that is the combat screen's case 0x28). Replay runs the same fight without the flag.
            var quick = new QuickCombatScreen(Session, sides[0], SideGold(sides[0]), () => StartBattle(replay: true), () =>
            {
                foreach (var h in Session.S.Heroes) World.SyncHero(h);
                Hud.Refresh();
            });
            _dialogLayer.AddChild(quick);
            GD.Print($"[H5] adventure quick combat: hero {pb.AttackerHero} vs {(pb.DefenderHero >= 0 ? $"hero {pb.DefenderHero}" : $"object {pb.DefenderObject}")} at {pb.Where}");
            if (DevQuickPress is { } press && press is "Close" or "Replay")
            {
                var timer = new Godot.Timer { WaitTime = 0.2, Autostart = true };
                timer.Timeout += () => { if (quick.State == 2) { timer.QueueFree(); GD.Print($"[H5] adventure quick combat: {press}"); quick.DevPress(press); } };
                quick.AddChild(timer);
            }
            return;
        }
        // save_before_combat (005a5d90): saved before the battle's seed is drawn, so loading replays the same battle.
        Save.SaveManager.SaveBeforeCombat(this);
        var state = Session.CreatePendingBattle(out var seed);
        _battleStartMs = Time.GetTicksMsec();
        // CCombatArenaScreen's ctor (FUN_0054c2f0, 0x0054ce2a) runs combat scripts only outside multiplayer and hotseat.
        var scriptHost = GetNodeOrNull<Campaign.ScriptUiBridge>("ScriptUiBridge")?.Host;
        Func<H5.Combat.Battle, H5.Scripting.Runtime.CombatScripting?>? scripts =
            scriptHost != null && H5.Scripting.Runtime.CombatScripting.ScriptsAllowed(Session.IsRemote, Session.IsHotSeat)
                ? battle => scriptHost.CreateCombatScripts(battle) : null;
        var combat = new AdventureCombatSession(state, seed, sides, Session.S.Difficulty, scripts, SideGold, H5.Adventure.Engine.QuickCombat.RuneMoneyValues(Session.Game),
            // The turn bar's icon backgrounds take the side's player colour (005638e0); a side without a player is neutral.
            side => Session.Game.BattleSideOwner(pb, side) is var o && o >= 0 ? Session.S.Players.FirstOrDefault(p => p.Index == o)?.Colour : "PCOLOR_NEUTRAL");
        // 00af4a3c: outside network games (AdvNetBattleSession) and hot-seat duels the battle's turn speed is the option
        // combat_turn_speed (an int console variable, 00af7750) — single player and adventure hot seat alike.
        combat.Timed(CombatLauncher.TurnSpeed > 0 ? CombatLauncher.TurnSpeed   // dev: `--turn-speed=N` overrides the option
            : (int)H5Reborn.Options.OptionsStore.GetFloat("combat_turn_speed"), Session.IsHotSeat);
        if (combat.Timer is { } dyn) GD.Print($"[H5] dynamic battle: turn speed {dyn.Speed}, hot seat {dyn.Hotseat}, {dyn.Key.State} {dyn.FullMs} ms");
        combat.OwnElements = side => Session.Game.BattleSideOwner(pb, side) is var o && (o < 0
            || Session.Game.TownsOf(o).Any(t => t.Type == H5.Combat.Towns.Dungeon && t.Level("TB_SPECIAL_1") >= 1));
        // Keep the adventure screen alive while the combat screen owns the scene.
        var tree = GetTree();
        var placeholder = new Node { Name = "AdventurePause" };
        tree.Root.AddChild(placeholder);
        tree.Root.RemoveChild(this);
        tree.CurrentScene = placeholder;
        AdvCursors.Reset();
        CombatScreen.ReturnHandler = finished => ReturnFromBattle((AdventureCombatSession)finished);
        CombatScreen.AdventureHost = this;
        CombatScreen.ParkedScene = this;
        GD.Print($"[H5] adventure battle: hero {pb.AttackerHero} vs {(pb.DefenderHero >= 0 ? $"hero {pb.DefenderHero}" : $"object {pb.DefenderObject}")} at {pb.Where}, seed {seed}");
        if (AutoplayRealCombat)
        {
            // Test mode: the combat AI plays both sides on the real combat screen, then hands back.
            CombatScreen.Autoplay = true;
            tree.Root.AddChild(new CombatCloser(combat) { Name = "CombatCloser" });
        }
        CombatScreen.Open(combat);
    }

    void ReturnFromBattle(AdventureCombatSession finished)
    {
        CombatScreen.AdventureHost = null;
        CombatScreen.ParkedScene = null;
        var tree = (SceneTree)Engine.GetMainLoop();
        tree.CurrentScene?.QueueFree();
        tree.Root.AddChild(this);
        tree.CurrentScene = this;
        // Either side may have fled or surrendered; the engine reads the end reason (CFinishCombat 00af64b0).
        Session.ResolveBattle(finished.Battle.State);
        // CCloseCombat (004e0f10): the combat's duration is credited to the player's turn timer.
        _turnTimer?.AddCombat((long)(Time.GetTicksMsec() - _battleStartMs));
        foreach (var h in Session.S.Heroes) World.SyncHero(h);
        // Ships follow their heroes' nodes: a sea battle's loser leaves his ship behind, the winner keeps his.
        World.Boats?.Sync();
        Hud.Refresh();
    }

    // ---------------------------------------------------------------- autoplay (tests)

    readonly SimpleAdventureBot _autoBot = new();
    // Static: a quickload during autoplay (--autoplay-saveload) opens a new screen that goes on counting the same days.
    static int _startDay = -1, _saveLoadDay = -1;
    static string? _savedHash;

    /// <summary>Dev (Dev.AutoplayWatch): the open dialog count, for the stall report.</summary>
    internal int DevModalInfo => _modal;

    double _dismissWait;
    string _dismissMissing = "";

    /// <summary>
    /// Dev (autoplay): a box over the map (a script's MessageBox / question / talk box, a dialog scene, a map dialog) is
    /// answered as a player would after a second on screen: a click on the top box's OK (or Skip) button, sent as mouse
    /// input. A box with no such button is logged once.
    /// </summary>
    void DevAutoDismiss(double delta)
    {
        if ((_dismissWait += delta) < 1.0) return;
        _dismissWait = 0;
        var view = GetViewport().GetVisibleRect();
        for (int i = _dialogLayer.GetChildCount() - 1; i >= 0; i--)
        {
            if (_dialogLayer.GetChild(i) is not Control top || !top.IsVisibleInTree()) continue;
            UiNode? best = null;
            int rank = int.MaxValue;
            void Walk(Node n)
            {
                foreach (var c in n.GetChildren())
                {
                    if (c is UiNode { IsButton: true } u && u.Window.Enabled && u.IsVisibleInTree() && view.HasPoint(u.GetGlobalRect().GetCenter()))
                    {
                        string name = u.Window.Name ?? "";
                        int r = name.Equals("ButtonOk", StringComparison.OrdinalIgnoreCase) ? 0
                            : System.Text.RegularExpressions.Regex.IsMatch(name, "^(ok|okbtn|buttonok|ok_btn)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? 1
                            : name.Contains("skip", StringComparison.OrdinalIgnoreCase) ? 2 : int.MaxValue;
                        if (r < rank) { rank = r; best = u; }
                    }
                    Walk(c);
                }
            }
            Walk(top);
            if (best == null)
            {
                if (_dismissMissing != top.Name) GD.Print($"[H5] autoplay: box {top.Name} has no OK / Skip button");
                _dismissMissing = top.Name;
                return;
            }
            var at = best.GetGlobalRect().GetCenter();
            GD.Print($"[H5] autoplay: dismiss {top.Name} with {best.Window.Name} \"{best.PlainText}\"");
            DevArgs.SendMouse("move", at, quiet: true);
            DevArgs.SendMouse("press", at, quiet: true);
            DevArgs.SendMouse("release", at, quiet: true);
            return;
        }
    }

    void AutoplayStep()
    {
        if (_startDay < 0) _startDay = _saveLoadDay = Session.S.Day;
        if (_savedHash != null)
        {
            GD.Print($"[H5] autoplay: save/load day {Session.S.Day} hash {_savedHash} -> {Session.S.ComputeHash()}");
            _savedHash = null;
        }
        if (Dev.AutoplayWatch.SaveLoadDays > 0 && Session.S.Day - _saveLoadDay >= Dev.AutoplayWatch.SaveLoadDays && Session.S.Day - _startDay < AutoplayDays)
        {
            _saveLoadDay = Session.S.Day;
            _savedHash = Session.S.ComputeHash();
            if (GetNodeOrNull<Campaign.ScriptUiBridge>("ScriptUiBridge")?.Host is { } sh) GD.Print($"[H5] autoplay: script hash before save {sh.ComputeHash()}");
            Save.SaveManager.QuickSave(this);
            if (Save.SaveManager.QuickLoad() is { } err) { GD.PushError($"[H5] autoplay: quickload failed: {err}"); _savedHash = null; }
            return;
        }
        if (Session.S.Day - _startDay >= AutoplayDays)
        {
            Autoplay = false;
            GD.Print($"[H5] adventure autoplay finished on day {Session.S.Day}, hash {Session.S.ComputeHash()}");
            AutoplayFinished?.Invoke();
            return;
        }
        // One bot action per idle frame (moves play out and the map scripts run between them, as with a player); with
        // --adventure-real-combat the bot leaves its battles pending, and the idle path above shows them (StartBattle).
        _autoTurn ??= _autoBot.PlayTurnSteps(Session.Game, Session.Seed ^ (ulong)Session.S.Day, leaveBattles: AutoplayRealCombat).GetEnumerator();
        if (!_autoTurn.MoveNext()) _autoTurn = null;
    }

    IEnumerator<bool>? _autoTurn;

    public static event Action? AutoplayFinished;

    /// <summary>Test mode (`--adventure-real-combat`): autoplay battles run on the combat screen instead of quick combat.</summary>
    public static bool AutoplayRealCombat;

    /// <summary>
    /// Test helper (`--adventure-test-attack`): sends the selected hero at the nearest monster it
    /// can reach today; the battle then plays on the combat screen (AI on both sides) and returns.
    /// </summary>
    /// <summary>Dev: hires a hero in the first own town (if needed) and opens the meeting screen for two own heroes.</summary>
    /// <summary>Dev: teaches the selected hero the adventure spells (full mana), then opens the book or casts <paramref name="spell"/>.</summary>
    public void DevSpellbook(string? spell)
    {
        if (Selected is not { } h && MyHeroes().FirstOrDefault() is { } first) Select(first);
        if (Selected is not { } hero) return;
        foreach (var sp in new[] { H5.Adventure.Engine.Adventure.SpellTownPortal, H5.Adventure.Engine.Adventure.SpellDimensionDoor, H5.Adventure.Engine.Adventure.SpellSummonCreatures, H5.Adventure.Engine.Adventure.SpellSummonBoat })
            if (!hero.Spells.Contains(sp)) hero.Spells.Add(sp);
        hero.Mana = Session.Game.MaxMana(hero) + 100;
        if (spell == null) OpenAdventureSpellbook();
        else
        {
            CastAdventureSpell(hero, spell, null);
            foreach (var h2 in Session.S.Heroes) World.SyncHero(h2);
            if (Selected is { } moved) World.Camera.CenterOn(moved.Pos);
            Hud.Refresh();
        }
    }

    /// <summary>
    /// Dev switch `--adventure-visit-test=TYPE`: puts the selected hero on the first object of that shared type
    /// (e.g. BUILDING_HILL_FORT) and plays its visit, for screenshots of the building windows.
    /// </summary>
    public void DevVisit(string type)
    {
        var s = Session.S;
        // TYPE:own — hand the object to the human player first, without guards (own-building visits: garrison screen).
        bool own = type.EndsWith(":own");
        if (own) type = type[..^4];
        var hero = Selected ?? MyHeroes().FirstOrDefault();
        if (type.StartsWith("perk:") && hero != null)
        {
            // `--adventure-visit-test=perk:HERO_SKILL_X`: the selected hero learns the perk through the skill cheat
            // (its basic skill first), for the on-learn flyoffs.
            string perk = type["perk:".Length..];
            World.Camera.CenterOn(hero.Pos);
            if (Session.Game.Db.Perks.TryGetValue(perk, out var pd) && !pd.IsSkill && hero.MasteryOf(pd.BasicSkill) == H5.Core.Data.Mastery.None)
                Session.Apply(new GiveSkillCmd(hero.Id, pd.BasicSkill) { Player = Session.Human.Index });
            var learned = Session.Apply(new GiveSkillCmd(hero.Id, perk) { Player = Session.Human.Index });
            GD.Print($"[H5] visit test: {perk} {(learned.Ok ? "learned" : learned.Error)}");
            return;
        }
        var o = Session.Map.Objects.FirstOrDefault(x => (x.Shared.Type == type || x.Kind.ToString() == type) && !(s.Objects.TryGetValue(x.Index, out var os) && os.Removed));
        if (hero == null || o == null) { GD.PushWarning($"[H5] visit test: no hero or no {type} on this map"); return; }
        // Dev: H5_DEV_VISIT_TOWN=TOWN_HEAVEN gives the visitor another race (altar artifact / creature page checks).
        if (OS.GetEnvironment("H5_DEV_VISIT_TOWN") is { Length: > 0 } race) hero.Town = race;
        if (own) { var os = s.Obj(o.Index); os.Owner = Session.Human.Index; os.Guards.Clear(); }
        var target = o.ActiveTiles.FirstOrDefault(o.Pos);
        // :own also clears wandering monsters guarding the object (dev screenshots).
        if (own)
            foreach (var m in Session.Map.Objects.Where(m => m.Kind == H5.Adventure.Map.ObjectKind.Monster && Math.Abs(m.Pos.X - target.X) <= 2 && Math.Abs(m.Pos.Y - target.Y) <= 2))
                s.Obj(m.Index).Removed = true;
        // A varied army so upgrade prices show for several tiers.
        var db = Game.Instance.Db;
        for (int tier = 1; tier <= 7; tier++)
            if (db.Creatures.Values.Where(c => c.Town == hero.Town && c.Tier == tier && !c.Upgrade && c.Upgrades.Count > 0).OrderBy(c => c.Id, StringComparer.Ordinal).FirstOrDefault() is { } cd)
                hero.Army[tier - 1] = new Stack(cd.Id, 8 - tier);
        Session.Game.NumberNewStacks();   // an army written straight into the state
        Session.Human.Purse = new Purse(new H5.Core.Data.Resources(50, 50, 50, 50, 50, 50, 60000));
        hero.Mana = 0;   // so wells and springs have something to refill
        // Step onto the object from a free neighbouring tile, so the engine runs the real visit.
        hero.MovePoints = 5000;
        foreach (var (dx, dy) in new[] { (0, -1), (0, 1), (-1, 0), (1, 0), (-1, -1), (1, -1), (-1, 1), (1, 1) })
        {
            var from = new Tile(target.X + dx, target.Y + dy, target.Floor);
            var floor = Session.Map.Floor(from.Floor);
            if (floor == null || from.X < 0 || from.Y < 0 || from.X >= floor.Width || from.Y >= floor.Height || floor.IsBlocked(from.X, from.Y)) continue;
            hero.Pos = from;
            World.SyncHero(hero);
            World.Camera.CenterOn(from);
            Hud.Refresh();
            Session.Apply(new MoveHeroCmd(hero.Id, target) { Player = Session.Human.Index });
            return;
        }
        GD.PushWarning($"[H5] visit test: no free tile next to {type}");
    }

    public void MeetTest()
    {
        var s = Session.S;
        if (MyHeroes().Count() < 2 && s.Towns.FirstOrDefault(t => t.Owner == Session.Human.Index) is { } town)
            Session.Apply(new HireHeroCmd(town.Object, 0));
        var mine = MyHeroes().Take(2).ToList();
        // Layout check when only one own hero exists: pair it with any other hero on the map.
        if (mine.Count == 1 && s.Heroes.FirstOrDefault(h => h.Alive && h.Id != mine[0].Id) is { } any) mine.Add(any);
        if (mine.Count == 2) Hero.HeroScreen.OpenMeeting(this, mine[0], mine[1]);
        else GD.PushWarning("[H5] meet test: need two heroes");
    }

    public void TestAttackNearest()
    {
        if (Selected is not { } hero) { GD.Print("[H5] test attack: no hero"); return; }
        AutoplayRealCombat = true;
        var g = Session.Game;
        Tile? best = null;
        int bestCost = int.MaxValue;
        foreach (var o in Session.Map.OfKind(ObjectKind.Monster))
        {
            if (o.Pos.Floor != hero.Pos.Floor || Session.S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
            if (Math.Max(Math.Abs(o.Pos.X - hero.Pos.X), Math.Abs(o.Pos.Y - hero.Pos.Y)) > 25) continue;
            var path = g.FindPath(hero, o.Pos);
            if (path == null) continue;
            int cost = 0;
            var prev = hero.Pos;
            foreach (var t in path) { if (t == hero.Pos) continue; cost += g.StepCost(hero, prev, t); prev = t; }
            if (cost <= hero.MovePoints && cost < bestCost) { bestCost = cost; best = o.Pos; }
        }
        if (best is not { } dest) { GD.Print("[H5] test attack: no monster in reach"); return; }
        GD.Print($"[H5] test attack: hero {hero.Id} → monster at {dest} (cost {bestCost}/{hero.MovePoints})");
        Plot(hero, dest);
        GetTree().CreateTimer(1.0).Timeout += () => SendMove(hero, dest);
    }

    /// <summary>
    /// Test helper (`--adventure-test-boat`): a battle fought from a ship. The selected hero sails: he walks to the nearest
    /// free ship on his floor (a real move, which boards it), then attacks the nearest monster or other player's hero he
    /// has a path to from the ship. Dev cheat: his movement points are refilled before each leg (boarding spends them).
    /// </summary>
    bool _testBoatBuilt;

    public void TestBoatAttack()
    {
        if (Selected is not { } hero) { GD.Print("[H5] test boat: no hero"); return; }
        AutoplayRealCombat = true;
        var g = Session.Game;
        int Steps(Tile to) => g.FindPath(hero, to) is { } p ? p.Count : int.MaxValue;
        if (!hero.InBoat)
        {
            hero.MovePoints = 1 << 20;
            var boat = Session.S.Boats.Where(b => b.HeroId < 0 && b.Pos.Floor == hero.Pos.Floor)
                .Select(b => (b, n: Steps(b.Pos))).Where(t => t.n != int.MaxValue).OrderBy(t => t.n).Select(t => t.b).FirstOrDefault();
            if (boat == null && !_testBoatBuilt)
            {
                // No free ship: one is built at the nearest working shipyard (map shipyard or the player's town with
                // TB_SHIPYARD; dev: a map shipyard is given to the player and the cost is put in his purse).
                var me = Session.S.Players.First(p => p.Index == hero.Owner);
                var yard = Session.Map.Objects.Where(o => o.Pos.Floor == hero.Pos.Floor && g.ShipyardStatus(o.Index) == "ok"
                        && (o.Kind == ObjectKind.Shipyard || o.Kind == ObjectKind.Town && Session.S.Town(o.Index) is { } t && t.Owner == me.Index && t.Level("TB_SHIPYARD") > 0))
                    .OrderBy(o => Math.Max(Math.Abs(o.Pos.X - hero.Pos.X), Math.Abs(o.Pos.Y - hero.Pos.Y))).FirstOrDefault();
                if (yard == null) { GD.Print("[H5] test boat: no ship and no working shipyard"); return; }
                if (yard.Kind == ObjectKind.Shipyard) Session.S.Obj(yard.Index).Owner = me.Index;
                me.Purse[Purse.Gold] += 1000;
                me.Purse[Purse.Wood] += 10;
                var built = Session.Apply(new BuildShipCmd(yard.Index, hero.Id));
                GD.Print($"[H5] test boat: ship built at {yard.Kind} {yard.Pos}: {(built.Ok ? "ok" : built.Error)}");
                _testBoatBuilt = true;
                GetTree().CreateTimer(1.0).Timeout += TestBoatAttack;
                return;
            }
            if (boat == null) { GD.Print("[H5] test boat: no ship in reach"); return; }
            GD.Print($"[H5] test boat: hero {hero.Id} boards the ship at {boat.Pos}");
            Plot(hero, boat.Pos);
            GetTree().CreateTimer(1.0).Timeout += () => SendMove(hero, boat.Pos);
            GetTree().CreateTimer(8.0).Timeout += () => { if (hero.InBoat) TestBoatAttack(); else GD.Print("[H5] test boat: not aboard"); };
            return;
        }
        hero.MovePoints = 1 << 20;
        var targets = Session.Map.OfKind(ObjectKind.Monster)
            .Where(o => o.Pos.Floor == hero.Pos.Floor && !(Session.S.Objects.TryGetValue(o.Index, out var os) && os.Removed)).Select(o => o.Pos)
            .Concat(Session.S.Heroes.Where(h => h.Owner != hero.Owner && h.Owner >= 0 && h.Pos.Floor == hero.Pos.Floor && h.InTown < 0).Select(h => h.Pos))
            .Where(t => Math.Max(Math.Abs(t.X - hero.Pos.X), Math.Abs(t.Y - hero.Pos.Y)) <= 40)
            .Select(t => (t, n: Steps(t))).Where(t => t.n != int.MaxValue).OrderBy(t => t.n).ToList();
        if (targets.Count == 0 && Session.S.Heroes.Where(h => h.Owner != hero.Owner && h.Owner >= 0 && h.InTown < 0 && !h.InBoat)
                .OrderBy(h => Math.Abs(h.Pos.X - hero.Pos.X) + Math.Abs(h.Pos.Y - hero.Pos.Y)).FirstOrDefault() is { } foe)
        {
            // Nothing to fight from the ship (a ship meets only ships): dev, the nearest other player's hero is put aboard
            // a ship on a free water tile near ours, so the battle is a sea battle (both sides on water).
            var map = Session.Map.Floor(hero.Pos.Floor)!;
            var spot = Enumerable.Range(-4, 9).SelectMany(dy => Enumerable.Range(-4, 9).Select(dx => new Tile(hero.Pos.X + dx, hero.Pos.Y + dy, hero.Pos.Floor)))
                .Where(t => t != hero.Pos && map.InBounds(t.X, t.Y) && map.IsWater(t.X, t.Y)
                    && !Session.S.Boats.Any(b => b.Pos == t) && !Session.S.Heroes.Any(h => h.Pos == t))
                .Select(t => (t, n: Steps(t))).Where(t => t.n != int.MaxValue && t.n >= 2).OrderBy(t => t.n).Select(t => (Tile?)t.t).FirstOrDefault();
            if (spot is { } at)
            {
                var ship = new BoatState { Id = Session.S.NextBoatId++, Pos = at, HeroId = foe.Id };
                Session.S.Boats.Add(ship);
                foe.InBoat = true;
                foe.BoatId = ship.Id;
                g.ScriptTeleportHero(foe, at);
                World.SyncHero(foe);
                World.Boats?.Sync();
                GD.Print($"[H5] test boat: hero {foe.Id} (player {foe.Owner}) put aboard a ship at {at}");
                targets.Add((at, Steps(at)));
            }
        }
        if (targets.Count == 0) { GD.Print("[H5] test boat: no target in reach from the ship"); return; }
        var dest = targets[0].t;
        GD.Print($"[H5] test boat: hero {hero.Id} at {hero.Pos} (aboard) → {dest} ({targets[0].n} steps)");
        Plot(hero, dest);
        GetTree().CreateTimer(1.0).Timeout += () => SendMove(hero, dest);
    }

    /// <summary>Test helper: once the battle has ended and its results are up, leaves the combat screen.</summary>
    sealed partial class CombatCloser(CombatSession session) : Node
    {
        double _after = -1;
        public override void _Process(double delta)
        {
            // Close once the playback has caught up and the results window shows (the last blows and the win line
            // play out first), then after a short look.
            if (!session.Ended || GetTree().CurrentScene is CombatScreen { ResultsShown: false }) return;
            if (_after < 0) _after = 2.5;
            _after -= delta;
            if (_after > 0) return;
            if (GetTree().CurrentScene is CombatScreen cs) cs.ReturnToMenu();
            QueueFree();
        }
    }

    // ---------------------------------------------------------------- texts

    /// <summary>The object's stock name (first messagesFileRef entry), for building windows.</summary>
    public string ObjectTitle(int index) => ObjectName(index);

    string ObjectName(int index)
    {
        if (index < 0 || index >= Session.Map.Objects.Count) return "";
        var o = Session.Map.Objects[index];
        if (o.Kind == ObjectKind.Town && Session.S.Town(index) is { } t && t.Name.Length > 0) return t.Name;
        var first = o.Shared.Raw?.Element("messagesFileRef")?.Elements("Item").FirstOrDefault();
        if ((string?)first?.Attribute("href") is { Length: > 0 } href && UiResources.Instance.Text(href) is { Length: > 0 } name)
            return UiResources.StripMarkup(name).Trim();
        return o.Shared.Type.Replace("BUILDING_", "").Replace('_', ' ');
    }

    /// <summary>DefaultStats SelectAttributeBuildings entry of an object's building type (Arena, School of Magic, War Academy).</summary>
    /// <summary>
    /// The select-attribute box (006af4b0): its face window (+0x11c, the hero's portrait vf 0x294(3)) gets a clicking
    /// tooltip creator (006af71b) over the hero's own record (hero vf 0x24(0, hero vf 0(0))): the map's hero window with
    /// no selected hero.
    /// </summary>
    UiScreen SelectAttributeDialog(HeroState? hero,
        (string Title, string Header, string Desc, (Texture2D? Icon, string Text) V1, (Texture2D? Icon, string Text) V2) sel, Action<int> picked)
    {
        var box = AdvDialogs.Choose2(_dialogLayer, sel.Title, sel.Desc, hero != null ? AdvDialogs.HeroFace(hero) : null, sel.V1, sel.V2, picked, sel.Header);
        if (hero != null && box.Find("Face") is { } face)
            H5Reborn.Ui.ClickingTooltip.SetPaged(face, full => Interaction.AdvTooltip.OwnObjectWindow(this, hero, null, full));
        return box;
    }

    /// <summary>Dev (`--adventure-open=selattr`, `+info` = with the face's right button held): the select-attribute box of
    /// the first Arena / School of Magic / War Academy of the map for the first own hero, answered with nothing.</summary>
    public void DevSelectAttribute(string kind)
    {
        var hero = MyHeroes().FirstOrDefault();
        var sel = Session.Map.Objects.Select(o => SelectAttributeBox(o.Index)).FirstOrDefault(b => b != null);
        if (hero == null || sel is not { } box) { GD.Print("[H5] selattr: no hero or no select-attribute building on this map"); return; }
        var ui = SelectAttributeDialog(hero, box, _ => { });
        if (kind.EndsWith("+info") && ui.Find("Face") is { } face)
            Callable.From(() => face.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true })).CallDeferred();
    }

    (string Title, string Header, string Desc, (Texture2D? Icon, string Text) V1, (Texture2D? Icon, string Text) V2)? SelectAttributeBox(int obj)
    {
        const string stats = "GameMechanics/RPGStats/DefaultStats.xdb";
        var type = Session.Map.Objects[obj].Shared.Type;
        var item = Game.Instance.Xdb.Load(stats).Root?.Element("SelectAttributeBuildings")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("BuildingType") == type);
        if (item == null) return null;
        string T(System.Xml.Linq.XElement? e, string name) => (string?)e?.Element(name)?.Attribute("href") is { Length: > 0 } h ? UiResources.Instance.Text(H5.Core.Xdb.XdbRef.Parse(h, stats).Path) ?? "" : "";
        (Texture2D?, string) V(string name)
        {
            var v = item.Element(name);
            var icon = (string?)v?.Element("Icon64")?.Attribute("href");
            return (string.IsNullOrEmpty(icon) ? null : Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(icon, stats).Path), T(v, "TextFileRef"));
        }
        return (T(item, "TitleFileRef"), T(item, "ChoiceHeaderFileRef"), T(item, "DescFileRef"), V("Variant1"), V("Variant2"));
    }

    /// <summary>A text of UI/BorderGuard/Texts (UIGameRoot ID_BORDERGUARD) by its TextName.</summary>
    static string BorderGuardText(string name)
    {
        const string table = "UI/BorderGuard/Texts.(WindowRelatedTexts).xdb";
        var item = Game.Instance.Xdb.Load(table).Root?.Element("texts")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("TextName") == name);
        var href = (string?)item?.Element("text")?.Attribute("href");
        return string.IsNullOrEmpty(href) ? "" : UiResources.Instance.Text(H5.Core.Xdb.XdbRef.Parse(href, table).Path) ?? "";
    }

    static string ArtifactName(string id) => Game.Instance.Db.Artifacts.TryGetValue(id, out var a) && a.Name.Length > 0 ? a.Name : id;

    static Texture2D? ArtifactIcon(string id)
    {
        const string table = "GameMechanics/RefTables/Artifacts.xdb";
        var item = Game.Instance.Xdb.Load(table).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == id);
        var href = (string?)item?.Element("obj")?.Element("Icon")?.Attribute("href");
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(href, table).Path);
    }

    static string HeroSummary(HeroState h) =>
        $"Level {h.Level} {h.Class.Replace("HERO_CLASS_", "").ToLowerInvariant()}<br>Attack {h.Attack}  Defense {h.Defence}  Spell Power {h.SpellPower}  Knowledge {h.Knowledge}<br>" +
        string.Join("<br>", h.Army.Live().Select(st => $"{st.Count} {CreatureName(st.Creature)}"));

    string TownSummary(TownState t) =>
        $"{t.Type.Replace("TOWN_", "").ToLowerInvariant()} town, level {t.DevLevel}.<br>The town screen is not available yet.";

    static string CreatureName(string id) => Game.Instance.Db.Creatures.TryGetValue(id, out var c) && c.Name.Length > 0 ? c.Name : id;

    // ---------------------------------------------------------------- floating texts

    void FlyText(int objectIndex, string text)
    {
        var o = Session.Map.Objects[objectIndex];
        FlyTextAt(World.TileCenter(o.Pos), text);
    }

    /// <summary>
    /// The Hut of Magi tour (CEventShowMapAreas, 005a5d90 case 0x30): input locked, the camera glides to each eye
    /// (switching floors, 0060f7c0 → 00594440) and holds it for the stop's time; Esc skips (00593400); the saved
    /// pose and floor come back at the end (0060f940).
    /// </summary>
    async Task MagiTour(string spec)
    {
        var stops = new List<TourStop>();
        foreach (var part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var v = part.Split(',');
            var t = new Tile(int.Parse(v[0]), int.Parse(v[1]), int.Parse(v[2]));
            stops.Add(new TourStop((t.X + 0.5f) * AdvWorld.Unit, (t.Y + 0.5f) * AdvWorld.Unit, t.Floor));
        }
        int floor = World.Floor;
        World.RefreshShroud();
        Hud.UpdateMinimap();
        var tour = World.Camera.StartTour(stops);
        bool input = World.Camera.InputEnabled;
        World.Camera.InputEnabled = false;
        while (!tour.Done)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (Input.IsKeyPressed(Key.Escape) || Autoplay || DevAutoCloseBoxes && _tourFrames++ > 600) { tour.Skip(); break; }
            if (tour.Update((float)GetProcessDeltaTime()) is { } stop && stop.Floor != World.Floor) World.SetFloor(stop.Floor);
        }
        _tourFrames = 0;
        if (World.Floor != floor) World.SetFloor(floor);
        World.Camera.InputEnabled = input;
    }
    int _tourFrames;

    /// <summary>A rising caption over a map position (the original's "flyoff" messages).</summary>
    /// <remarks>
    /// The sign starts when the world's sign clock allows (world vf 0x168 = 0098c640, see <see cref="FlyoffClock"/>):
    /// signs raised in the same moment follow each other, <paramref name="reserveMs"/> apart. 0: a sign that does not
    /// ask the clock (a script's ShowFlyingSign, 005dc450 → CWorldScriptSystem 009932b0 → CAdventureController 00603ef0: no clock).
    /// </remarks>
    /// <param name="scriptTime">A script sign's time argument (ShowFlyingSign, seconds; 0 = a map sign). The controller
    /// (00603ef0) hands the sign layer (vf 0x10) the velocity (0, 0, −0.1 / time) (double 00e297d8 = −0.1) and the life
    /// time; the frame update 006702b0 moves the sign by velocity × viewport height × k × −0.005 per frame (k = age / life)
    /// and fades it as √(1 − k) — the model of the combat signs (<see cref="H5Reborn.Combat.FlyingSigns"/>), here with the
    /// speed scaled by 1 / time. The layer is CAdventureScreen (vf 0x10 = 005f24b0): it queues a
    /// CAddFlyingSignAdventureScriptAction on its script-action list (+0x410, 005f56f0), whose execute 005f2630 starts the
    /// sign at now + delay × 1000 ms (00e1fa58 = −1000.0; the delay is the 0.0 above) with the life time × 1000.0 ms
    /// (00e1fa60) → 00670cb0.</param>
    internal void FlyTextAt(Vector3 world, string text, Texture2D? icon = null, int reserveMs = FlyoffClock.SignMs, double scriptTime = 0)
    {
        long now = (long)Time.GetTicksMsec();
        double wait = reserveMs > 0 ? (_flyoffClock.Reserve(now, reserveMs) - now) / 1000.0 : 0;
        // Stock sign style: Text/Interface/FlyingSignFormat_Text.txt ("<flying_signs>").
        Control label;
        if (scriptTime > 0)
        {
            // A script's sign (CAdventureScreen vf 0x10 = 005f24b0 → CAddFlyingSignAdventureScriptAction → 005f2630): the
            // text element alone (00551dc0, no FlyingSignFormat prefix) plus the effect E_BLACK_OUTLINE (00570990), the
            // combat event signs' look (Textures/Interface/Glow/BlackGlow stamped under the glyphs).
            var layout = BitmapTextLayout.Build(text, null, new Rect2(0, 0, 400, 64), wrap: false);
            var (glow, glowAt) = H5Reborn.Combat.FlyingSigns.BuildOutline(layout, UiResources.Instance.Texture(H5Reborn.Combat.FlyingSigns.BlackGlow), false);
            var box = new Control { Size = new Vector2(240, 24), MouseFilter = MouseFilterEnum.Ignore };
            var shift = new Vector2(MathF.Round(120 - layout.Size.X / 2), 0);
            box.Draw += () =>
            {
                if (glow != null) box.DrawTexture(glow, shift + glowAt);
                foreach (var g in layout.Glyphs) box.DrawTextureRectRegion(g.Atlas, new Rect2(shift + g.Pos, g.Source.Size), g.Source, g.Color);
            };
            label = box;
        }
        else if (icon == null)
        {
            // One line whatever its length: the sign's text element is created without a size (00599e50 → 00890130(0, 2,
            // (0, 0)) → 00670cb0), so nothing wraps it ("Crystal Cavern captured" broke in two at 240 px).
            label = new BitmapText { Markup = $"<center>{AdvTexts.Get(AdvTexts.FlyingSignFormat)}{text}", Size = new Vector2(240, 24), Wrap = false };
        }
        else
        {
            // The sign's picture (009c9120: an RPGRoot icon, 0x20 px) then the text, centred together.
            var markup = $"{AdvTexts.Get(AdvTexts.FlyingSignFormat)}{text}";
            float w = BitmapTextLayout.Block(markup, null, 240, wrap: false).MaxLineWidth;
            float x0 = 120 - (34 + w) / 2;
            label = new Control { Size = new Vector2(240, 24), MouseFilter = MouseFilterEnum.Ignore };
            label.AddChild(new TextureRect
            {
                Texture = icon, Position = new Vector2(x0, -6), Size = new Vector2(32, 32), MouseFilter = MouseFilterEnum.Ignore,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            });
            label.AddChild(new BitmapText { Markup = markup, Position = new Vector2(x0 + 34, 0), Size = new Vector2(w + 8, 24) });
        }
        // 006702b0: the sign is drawn in the UI's virtual screen (00b29220 / 00b297a0), so it takes the interface scale.
        float ui = Settings.VideoSettings.UiScale;
        label.Scale = new Vector2(ui, ui);
        _flyLayer.AddChild(label);
        var start = world + new Vector3(0, 2.5f, 0);
        double t = 0;
        void Place()
        {
            var cam = World.Camera;
            label.Visible = !cam.IsPositionBehind(start);
            if (label.Visible) label.Position = cam.UnprojectPosition(start) - new Vector2(120, 24 + (float)t * 30) * ui;
        }
        Place();
        var tw = label.CreateTween();
        if (wait > 0)
        {
            label.Modulate = new Color(1, 1, 1, 0);
            tw.TweenInterval(wait);
        }
        if (scriptTime > 0)
        {
            // 006702b0 per frame (60 Hz): offset += (0.1 / time) / 0.1 × 0.0005 × H × k → rise(age) = 0.0005·H·60·age² / (2·time²).
            float h = GetViewport().GetVisibleRect().Size.Y;
            var placeAt = start;
            tw.TweenMethod(Callable.From<double>(k =>
            {
                double age = k * scriptTime;
                float rise = (float)(0.0005 * h * 60 * age * age / (2 * scriptTime * scriptTime));
                var cam = World.Camera;
                label.Visible = !cam.IsPositionBehind(placeAt);
                if (label.Visible) label.Position = cam.UnprojectPosition(placeAt) - new Vector2(120 * ui, 24 * ui + rise);
                label.Modulate = new Color(1, 1, 1, Mathf.Sqrt((float)Math.Clamp(1 - k, 0, 1)));
            }), 0.0, 1.0, scriptTime);
        }
        else
            tw.TweenMethod(Callable.From<double>(v => { t = v; Place(); label.Modulate = new Color(1, 1, 1, (float)Math.Min(1, 2 * (1 - v))); }), 0.0, 1.0, 1.6);
        tw.TweenCallback(Callable.From(label.QueueFree));
    }
}
