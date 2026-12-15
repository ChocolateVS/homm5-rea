using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.Data;
using H5.Adventure.State;
using H5.Core.IO;
using H5.Scripting.Lua;

namespace H5.Scripting.Runtime;

/// <summary>Trigger type ids (advmap-startup.lua).</summary>
public static class TriggerTypes
{
    public const int NewDay = 0, PlayerAddHero = 1, PlayerRemoveHero = 2, ObjectiveStateChange = 3, ObjectTouch = 4,
        ObjectCapture = 5, RegionEnterAndStop = 6, RegionEnterWithoutStop = 7, HeroLevelUp = 8, WarFogEnter = 9,
        TownHeroDeploy = 10, CombatResults = 11, CustomAbility = 12, RegionExit = 13, HeroAddSkill = 14,
        HeroRemoveSkill = 15, HeroTouch = 16;
}

/// <summary>
/// Runs an adventure map's scripts against the rules engine like the original: loads
/// scripts/advmap-startup.lua (constants, MessageBox/SyncCommand wrappers, aliases), then the
/// map script; fires Trigger() handlers from engine events; advances script threads per segment.
///
/// Usage: wrap every command with <see cref="Apply"/>, call <see cref="Tick"/> for elapsed script
/// segments, show <see cref="ScriptWorld.PendingUi"/> requests and answer them with
/// <see cref="AnswerUi"/>. Everything is deterministic given the same commands and ticks.
/// </summary>
public sealed partial class AdventureScripting : IAdventureScriptHooks
{
    public LuaState L { get; }
    public H5.Adventure.Engine.Adventure Game { get; }
    public MapScriptData Data { get; }
    public EnumTables Ids { get; }
    public ScriptWorld World { get; private set; } = new();
    public AdvState S => Game.S;
    public AdvMap Map => Game.Map;

    /// <summary>Presentation events (camera, sound, effects, UI) produced since the last drain.</summary>
    public readonly List<ScriptEvent> Events = new();
    /// <summary>Rule events produced by script commands (resources, objects, heroes…), for the client.</summary>
    public readonly List<AdvEvent> GameEvents = new();
    /// <summary>Console output (print, errors).</summary>
    public readonly List<string> Log = new();
    public readonly List<string> Errors = new();

    /// <summary>Headless mode: answer every UI request immediately with OK / yes.</summary>
    public bool AutoAnswerUi { get; set; }

    /// <summary>
    /// With <see cref="AutoAnswerUi"/>: the requests answered at once (null = all). A network host leaves the script
    /// dialogs (message / question / talk boxes) to the players they are for (AdvNet ScriptDialogRouter).
    /// </summary>
    public Func<UiRequest, bool>? AutoAnswerFilter { get; set; }

    readonly Func<string, byte[]?> _readFile;
    readonly SharedCatalog _catalog;
    readonly PakFileSystem _game;

    public AdventureScripting(H5.Adventure.Engine.Adventure game, MapScriptData data, EnumTables ids, Func<string, byte[]?> readFile,
        SharedCatalog catalog, PakFileSystem gameFiles)
    {
        Game = game;
        Data = data;
        Ids = ids;
        _readFile = readFile;
        _catalog = catalog;
        _game = gameFiles;
        L = new LuaState { ArgFormats = NativeFormats.Adventure };
        L.Output = s => { Log.Add(s); GameConsole.Print(s); };
        L.ErrorReported = (msg, label) => Errors.Add($"{label}: {msg}");
        game.ScriptHooks = this;
        game.CommandSink = Apply;
        NameUnnamedObjects();
    }

    /// <summary>
    /// World objects left unnamed in the editor get "floor-x-y-tag-id" at creation
    /// (H5_Game.exe FUN_00ce1020: "%i-%i-%i-%s-%i" with the cell, the class part of the object's
    /// DBID such as AdvMapMonster, and the world object id, here the map index). Scripts see
    /// every object by name (GetObjectNamesByType returns them).
    /// </summary>
    void NameUnnamedObjects()
    {
        foreach (var o in Map.Objects)
            if (o.Name.Length == 0 && o.Kind != ObjectKind.Hero) o.Name = AutoName(o, o.Tag);
    }

    static string AutoName(MapObject o, string dbClass) => $"{o.Pos.Floor}-{o.Pos.X}-{o.Pos.Y}-{dbClass}-{o.Index}";

    /// <summary>Creates the host for a map opened from the game data (or an .h5m).</summary>
    public static AdventureScripting Create(H5.Adventure.Engine.Adventure game, MapFiles files, EnumTables ids, SharedCatalog catalog)
    {
        var data = MapScriptData.Load(files);
        return new AdventureScripting(game, data, ids, path =>
        {
            var p = PakFileSystem.Normalize(path);
            return files.TryReadAllBytes(p, out var b) ? b : null;
        }, catalog, files.Game) { _mapFiles = files };
    }

    /// <summary>The map's own files (an .h5m's archive over the game data); null for a host made without them.</summary>
    MapFiles? _mapFiles;

    /// <summary>The files a database reference of a script is read through: the map's own archive first, then the game data.</summary>
    MapFiles RecordFiles(string xdbPath) => _mapFiles?.Sibling(xdbPath) ?? MapFiles.FromPak(_game, xdbPath);

    string? LoadScript(string path)
    {
        var b = _readFile(path);
        if (b == null) return null;
        var text = ScriptText.FromBytes(b);
        return SettingOverrides is { Count: > 0 } o && Mmh55Settings.IsScript(path) ? Mmh55Settings.Apply(text, o) : text;
    }

    /// <summary>
    /// The player's MMH55 options (H5Reborn options screen): appended to scripts/H55-Settings.lua when a script loads it,
    /// as if the file had been edited the way MMH55 does (<see cref="Mmh55Settings"/>). Null or empty: the file as mounted.
    /// </summary>
    public IReadOnlyDictionary<string, string>? SettingOverrides { get; set; }

    /// <summary>
    /// MMH55's DLL group RemoveMapScriptCheck (nop at 0x00992d2a) makes the world's script host run the
    /// startup script in multiplayer/hotseat games on maps without a map script. Not active on the stock
    /// engine (the default); single-player games run the startup on every map anyway (<see cref="StartupRuns"/>).
    /// </summary>
    public bool RunWithoutMapScript { get; set; }

    /// <summary>
    /// The game's multiplayer / hotseat flags (CWorld +0x88 / +0x89, read through world vf 0x14 = 0x0098c470;
    /// FUN_006b9de0 = "neither" is the single-player test, the one behind "Flyby`s are not allowed in
    /// multiplayer or hotseat" at 0x00549cd4). They decide which object hosts the adventure scripts.
    /// </summary>
    public bool Multiplayer { get; set; }
    /// <inheritdoc cref="Multiplayer"/>
    public bool Hotseat { get; set; }

    /// <summary>
    /// Whether advmap-startup.lua (and so MMH55, whose advmap-startup → advmap-common loads H55-Core) runs:
    /// <list type="bullet">
    /// <item>Single player (neither flag): the adventure controller hosts the scripts. CAdventureController's
    /// constructor FUN_006089a0 (0x00608ec9: FUN_006b9de0 true) creates the context, takes the MapScript
    /// resource's text when the map has one (map desc +0x1a0 via FUN_00441d00, 0x00608f95..0x00608fc1) and calls
    /// FUN_00603b20 (startup, aliases, one scheduler pass, the text if not empty) — on every map, with or
    /// without a map script. Triggers go to the same context (FUN_00607c20).</item>
    /// <item>Multiplayer or hotseat: the world hosts them. FUN_00992d00 (CWorld vf 0x200 = 0x009941a0, called
    /// from FUN_00c9fa80 with the resolved MapScript, 0x00ca01ba) returns when neither flag is set
    /// (0x00992d20) and when the map has no MapScript resource (0x00992d2a, the jump MMH55's DLL NOPs).</item>
    /// </list>
    /// A map has a MapScript resource when map.xdb's MapScript href names a Script that exists, even an empty
    /// one (MMH55's ARMG maps ship an empty MapScript.(Script).xdb); the stock RMG writes &lt;MapScript/&gt;.
    /// </summary>
    public static bool StartupRuns(bool hasMapScript, bool multiplayer, bool hotseat, bool noMapScriptCheck = false) =>
        !(multiplayer || hotseat) || hasMapScript || noMapScriptCheck;

    /// <summary>
    /// Player turn state 2 ("ghost", CPlayer +0x634, vf 0x44 = 0x00500c10) for IsPlayerInGhostMode, supplied by a
    /// networked host that runs Ghost Mode (engine player index). Null: never (single player: the setting +0x8a only
    /// comes from the unset global 0x00ffad3c, 0x0098f76e).
    /// </summary>
    public Func<int, bool>? PlayerInGhostMode { get; set; }

    /// <summary>
    /// Registers the API, then starts the scripts like FUN_00603b20 (single player) / FUN_00992d00
    /// (multiplayer, hotseat): when <see cref="StartupRuns"/> says so, DoString(scripts/advmap-startup.lua),
    /// DoString("createAdvmapAliases();"), one scheduler pass (engine vf8 = FUN_004c0720), then the map
    /// script text if it is not empty. <paramref name="mapScriptPath"/> is non-null when the map has a
    /// MapScript resource (<see cref="H5.Adventure.Map.AdvMap.ScriptPath"/>), whatever its text.
    /// </summary>
    public void Start(string? mapScriptPath, string? mapScriptSource)
    {
        BaseLibrary.Register(L, LoadScript, () => (uint)S.Rng.NextU64());
        RegisterAdventureApi();
        InitObjectives();
        SyncObjectives(fromScripts: false);
        if (!StartupRuns(mapScriptPath != null || mapScriptSource != null, Multiplayer, Hotseat, RunWithoutMapScript)) return;

        RunFile("scripts/advmap-startup.lua");
        L.DoString("createAdvmapAliases();", "DoString script");
        L.Step();
        if (!string.IsNullOrEmpty(mapScriptSource)) L.DoString(mapScriptSource, mapScriptPath ?? "MapScript");
        Pump();
    }

    /// <summary>
    /// Combat scripts for a battle started from this map, as the combat screen does (FUN_0054c2f0 →
    /// FUN_0053e810): combat-startup.lua, createCombatAliases(), the battle's combat script, DoPrepare().
    /// The game-variable table is the adventure map's own object, shared by reference (IAdventureMap vf8
    /// handed to CCreateCombatArenaScreen at 0x005a789b), so combat SetGameVar is seen by the map.
    /// </summary>
    public CombatScripting CreateCombatScripts(H5.Combat.Battle battle, string? scriptPath = null, string? scriptSource = null)
    {
        if (scriptPath == null && scriptSource == null && BattleScript() is { } xdb) (scriptPath, scriptSource) = ReadScriptResource(xdb);
        var cs = new CombatScripting(Game.Core, battle, Ids, _readFile, World.GameVars, _game);
        cs.Load(scriptPath, scriptSource);
        return cs;
    }

    /// <summary>
    /// The script the pending battle's combat carries (the combat's vf 0x28 = 00af1350): the defender side's script
    /// (side vf 0x84(1) → army vf 0x38), else the attacker side's (vf 0x84(0)). A side's script (army vf 0x38 = 004d9040):
    /// its monster's (vf 0x10 → vf 0x10), its town's (vf 0x14 → vf 0xcc), its vf 0x1c object's (vf 8) — StartCombat's
    /// ambush (CCreateAmbushForHeroCmd) and the virtual town record's Script are held as <see cref="ScriptWorld.PendingCombat"/> —,
    /// else its hero's (vf 0xc → vf 0 → hero vf 0x4c = 00b5ad90, the reference at hero +0x1d8, set by SetHeroCombatScript's
    /// command 0042bc70 through hero vf 0x50 = 00b4fe50). A hero's own script is the placed map object's CombatScript (the
    /// map-object record field written by 00a082d0) until a script sets or resets it. Army vf 0x38 first refuses a side
    /// whose player (army vf 4 = 004d8f00, army +0xc) is human (player vf 0x184) when the combat (army +8, the army
    /// constructor 004dcdb0's first argument: 00853e70 adds the army with combat vf 0x80) → vf 0 = 00af80e0 (combat +0x88,
    /// the object whose vf 0x28 / 0x2c / 0xac list the players and the current one in CCloseCombat 004e0f10) → vf 0x14
    /// names a non-empty string. GAP: what that string is (taken as a network game, as <see cref="CombatScripting.ScriptsAllowed"/>
    /// keeps scripts to single player), the town script (vf 0xcc), and where hero +0x1d8 (a counted reference with the
    /// flag +0x1dc, set only by vf 0x50 = 00b4fe50 and copied by the 0x220-byte clone 00a215b0 / 00a21580) is first
    /// filled from the placed hero's CombatScript (00a082d0 keeps it at +0x64 of the map-object record).
    /// </summary>
    public string? BattleScript()
    {
        var pb = S.Battle;
        if (pb == null) return null;
        string? side = null;
        if (World.PendingCombat is { CombatScript.Length: > 0 } pc) side = pc.CombatScript;
        else if (pb.DefenderHero >= 0 && S.Hero(pb.DefenderHero) is { } dh) side = HeroCombatScript(dh);
        else if (pb.DefenderObject >= 0 && pb.DefenderObject < Game.Map.Objects.Count && Game.Map.Objects[pb.DefenderObject] is { Kind: ObjectKind.Monster } mo)
            side = Data.CombatScripts.GetValueOrDefault(mo.Uid);
        if (string.IsNullOrEmpty(side) && S.Hero(pb.AttackerHero) is { } ah) side = HeroCombatScript(ah);
        return string.IsNullOrEmpty(side) ? null : side;
    }

    /// <summary>The hero's combat script reference (hero +0x1d8): SetHeroCombatScript's, "" after ResetHeroCombatScript, else the placed object's.</summary>
    string? HeroCombatScript(HeroState h)
    {
        if (World.Settings.TryGetValue($"combat_script:{h.Id}", out var set)) return set;
        var o = Game.Map.Objects.Find(x => x.Kind == ObjectKind.Hero && x.Hero?.Shared?.Id == h.DefId);
        return o != null ? Data.CombatScripts.GetValueOrDefault(o.Uid) : null;
    }

    /// <summary>A Script resource (FileName relative to its xdb, else ScriptText): the file's path and text; nulls when it does not load.</summary>
    (string? Path, string? Source) ReadScriptResource(string href)
    {
        var xdb = H5.Core.Xdb.XdbRef.Parse(href).Path;
        var b = _readFile(xdb);
        if (b == null) return (null, null);
        System.Xml.Linq.XElement? root;
        try { root = System.Xml.Linq.XDocument.Parse(ScriptText.FromBytes(b)).Root; } catch (System.Xml.XmlException) { return (null, null); }
        if (root == null) return (null, null);
        var file = (string?)root.Element("FileName")?.Attribute("href");
        if (!string.IsNullOrEmpty(file))
        {
            var lua = H5.Core.Xdb.XdbRef.Parse(file, xdb).Path;
            return (lua, LoadScript(lua));
        }
        var text = root.Element("ScriptText")?.Value;
        return string.IsNullOrEmpty(text) ? (null, null) : (xdb, text);
    }

    void RunFile(string path)
    {
        var src = LoadScript(path);
        if (src == null) { Log.Add("Can`t find script file: " + path); return; }
        L.DoString(src, path);
    }

    /// <summary>
    /// The script view of the engine's objectives (Adventure.Objectives), by name and player. A save made before the
    /// engine kept them (<paramref name="fromScripts"/>) gives the engine the states the scripts had set.
    /// </summary>
    void SyncObjectives(bool fromScripts)
    {
        foreach (var o in Game.Objectives)
        {
            if (o.Name.Length == 0) continue;
            var key = ScriptWorld.ObjectiveKey(o.Name, o.Player);
            if (fromScripts && World.Objectives.TryGetValue(key, out var old))
            {
                o.State = old.State;
                o.Visible = old.Visible && !o.Hidden;
                o.Data = old.State == ObjectiveStates.Active ? old.Progress : -1;
                continue;
            }
            if (!World.Objectives.TryGetValue(key, out var st)) World.Objectives[key] = st = new ObjectiveState();
            st.State = o.State;
            st.Visible = o.Visible;
        }
    }

    void InitObjectives()
    {
        foreach (var o in Data.Objectives)
        {
            if (o.Name.Length == 0) continue;
            var players = o.Player >= 0 ? new[] { o.Player } : S.Players.Select(p => p.Index).ToArray();
            foreach (var p in players)
            {
                World.Objectives[ScriptWorld.ObjectiveKey(o.Name, p)] = new ObjectiveState
                {
                    State = o.Kind == "OBJECTIVE_KIND_SCENARIO_INFO" ? ObjectiveStates.ScenarioInfo
                        : o.InitiallyActive ? ObjectiveStates.Active : ObjectiveStates.Unknown,
                    Visible = o.InitiallyVisible,
                };
            }
        }
    }

    // ---- driving ---------------------------------------------------------------------------

    /// <summary>Applies a player/AI command to the engine and fires the script triggers it causes.</summary>
    public AdvResult Apply(AdvCommand cmd)
    {
        // BlockGame stops the interface and the AI: nothing can be ordered until UnblockGame. The exe's BlockGame
        // (IAdventureMap vf 0x58 = CAdventureController 00607cf0) counts +0x70, on the first block stops every moving
        // hero (command vtable 00e0d70c, execute 00426e20 → hero vf 0x68) and tells the interface (+0x80 vf 0x2c); the
        // commands themselves are not checked. Answers to windows already open — the level-up, the join / flee choice,
        // the battle's result — are not new orders and go through: refusing them left a hero's level-up pending, which
        // refuses the script's own MoveHeroRealTime ("resolve the level-up first"), and the blocking script waited for
        // that walk for ever (A2C0M1: IsCyclopsGuardKilled, the guard killed in a battle that levels Quroq up).
        if (World.GameBlocked && cmd is not (ChooseLevelUpCmd or AnswerChoiceCmd or ResolveBattleCmd))
            return AdvResult.Reject("the game is blocked by a script");
        var heroesBefore = HeroSnapshot();
        var r = Game.Apply(cmd);
        if (r.Ok) Dispatch(r.Events, heroesBefore);
        Pump();
        // Not while a battle the command opened waits: the driver fights it first (a client's adventure scripts do not run
        // during the combat; A2C1M4's portal-guard touch handler sleeps 2 segments, then asks whether the guard still exists).
        if (SegmentsPerCommand > 0 && Game.S.Battle == null) Tick(SegmentsPerCommand);
        if (_turnSegments > 0)
        {
            int n = _turnSegments;
            _turnSegments = 0;
            Tick(n);
        }
        return r;
    }

    /// <summary>
    /// Script segments given to a computer player's turn as it starts. The exe's world (and with it
    /// the script scheduler, 200 ms per segment) keeps running while the AI plays its animated turn;
    /// our AI turn takes no time, so scripts that poll the current player (MMH55's
    /// H55_ContinuesActivator: GetDate, sleep(H55_CycleSpeed = 2), then IsPlayerCurrent) would never
    /// see a computer player's turn. This guarantees them at least this much script time.
    /// </summary>
    public int SegmentsPerComputerTurn { get; set; } = 5;
    int _turnSegments;

    /// <summary>Script segments to run after each command (headless drivers; a real client ticks by time).</summary>
    public int SegmentsPerCommand { get; set; }

    /// <summary>
    /// Headless drivers: no script time once the game has ended. A client leaves the map then; a driver that went on
    /// ticking logged the scripts' own Win() / Loose() after the engine's end ("No player!", 005d69d0 / 005d6ed0: no
    /// active human player is left) as if the mission had errors.
    /// </summary>
    public bool HaltWhenFinished { get; set; }

    /// <summary>Advances the script scheduler by the given number of game segments.</summary>
    public void Tick(int segments = 1)
    {
        for (int i = 0; i < segments; i++)
        {
            if (HaltWhenFinished && (Game.S.Finished || !Game.S.Players.Any(p => p.Human && p.Alive))) return;
            L.Step();
            Pump();
        }
    }

    /// <summary>
    /// Answers a UI request and runs its callback the way the exe does. A message / question box keeps its callback
    /// text in a holder (NUI::CScriptConfirmCallback 0060cd10, NUI::CScriptYesNoCallback 0060ce60) that runs the chunk
    /// sprintf("%s(%d,%d)", text, X, n): X is the id of the player whose screen showed the box (controller +0x3c, the
    /// player object, vf 0x2c = 00720e90 → player +0x78; 0 without one) and n is -1 for a question box. So a text that
    /// is a function name is called with (X, n), and a text that is itself a call — the stock
    /// <c>MakeSyncCommandCallback(7)</c> of advmap-startup.lua's SyncCommand, MMH55's
    /// <c>H55_PotionBuyAccept('hero','building')</c> — runs, and its result is called with (X, n): the former returns
    /// a function, the latter nil ("attempt to call a nil value", in the exe as here). <paramref name="player"/> is the
    /// answering player's number (1-based), 0 = the player at the screen.
    /// </summary>
    public bool AnswerUi(int id, bool yes = true, int player = 0)
    {
        var req = World.PendingUi.Find(r => r.Id == id);
        if (req == null) return false;
        World.PendingUi.Remove(req);
        RunUiCallback(req, yes, player);
        return true;
    }

    /// <summary>
    /// One player's answer to a request shown to several (CRunScriptCallbackCmd 0060d130: +0x10 text, +0x1c X, +0x20 n;
    /// execute 0042a7a0 → world vf 0x204 = 0098f320 → 0098dd80, the same "%s(%d,%d)": each answering player's client
    /// posts its own command, so the callback runs once per answer, with that player's id).
    /// <paramref name="last"/> removes the request as well.
    /// </summary>
    public bool AnswerUiOnce(int id, bool yes, bool last, int player = 0)
    {
        var req = World.PendingUi.Find(r => r.Id == id);
        if (req == null) return false;
        if (last) World.PendingUi.Remove(req);
        RunUiCallback(req, yes, player);
        return true;
    }

    void RunUiCallback(UiRequest req, bool yes, int player)
    {
        var cb = yes ? req.Callback : req.CallbackNo;
        if (string.IsNullOrEmpty(cb)) return;
        L.DoString(cb + UiCallbackArguments(req, player), $"callback {cb}");
    }

    /// <summary>
    /// The argument list the exe appends to a box's callback text. GAP: a message box's second number is the argument
    /// its dialog hands to the holder's vf 0 (0060ce10 / 0060ce20) — not traced, so only X is passed there; the other
    /// request kinds (scenes, adventure map dialogs, talk boxes) have holders of their own that are not traced either
    /// and keep the bare call.
    /// </summary>
    string UiCallbackArguments(UiRequest req, int player)
    {
        if (req.Kind != "question_box" && req.Kind != "message_box") return "()";
        int x = player;
        if (x <= 0)
        {
            // No answering player given (headless auto-answer, one local screen): the player at the screen, or — a box
            // for other players only (the ForPlayers forms) — the first player it was shown to.
            x = ScreenPlayer();
            if (req.Players.Count > 0 && !req.Players.Contains(x)) x = req.Players[0];
        }
        return req.Kind == "question_box" ? $"({x},-1)" : $"({x})";
    }

    /// <summary>The player at the screen (1-based): the player to move when human, else the first human still in the game; 0 without one.</summary>
    int ScreenPlayer()
    {
        var cur = Game.Player(Game.S.CurrentPlayer);
        if (cur != null && cur.Human && cur.Alive) return Game.S.CurrentPlayer + 1;
        var first = Game.S.Players.FirstOrDefault(p => p.Human && p.Alive);
        return first != null ? first.Index + 1 : 0;
    }

    /// <summary>Drops a request without running a callback (a dialog only computer players were to get: 004e6d30 ignores it).</summary>
    public bool DropUi(int id) => World.PendingUi.RemoveAll(r => r.Id == id) > 0;

    /// <summary>In headless mode, resolve UI requests as they appear.</summary>
    void Pump()
    {
        if (!AutoAnswerUi) return;
        for (int guard = 0; guard < 1000; guard++)
        {
            var req = World.PendingUi.Find(r => AutoAnswerFilter == null || AutoAnswerFilter(r));
            if (req == null) break;
            AnswerUi(req.Id, yes: true);
        }
    }

    internal void Emit(string kind, params (string Key, object? Value)[] data) =>
        Events.Add(new ScriptEvent(kind, data.ToDictionary(d => d.Key, d => Convert.ToString(d.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "")));

    internal UiRequest RequestUi(string kind, string resource, string callback = "", string callbackNo = "")
    {
        var req = new UiRequest { Id = World.NextUiId++, Kind = kind, Resource = resource, Callback = callback, CallbackNo = callbackNo };
        World.PendingUi.Add(req);
        Emit("ui_request", ("id", req.Id), ("kind", kind), ("resource", resource));
        return req;
    }

    /// <summary>Runs an engine change from a binding, collecting its rule events for the client.</summary>
    /// <param name="causePlayer">The player whose action the change is (see <see cref="CauseOf"/>), -1 for none.</param>
    internal void Change(Action a, int causePlayer = -1)
    {
        if (GameEvents.Count == 0) _eventCause.Clear();   // the list was taken or cleared by its reader
        var heroesBefore = HeroSnapshot();
        var evs = Game.RunScriptAction(a);
        GameEvents.AddRange(evs);
        if (causePlayer >= 0) foreach (var e in evs) _eventCause[e] = causePlayer;
        Dispatch(evs, heroesBefore);
    }

    readonly Dictionary<AdvEvent, int> _eventCause = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The player a script-made event is played for, -1 when it is nobody's action. Only MakeHeroInteractWithObject has
    /// one: the exe's command runs the hero's own interaction (hero vf 0x74, 0x005d2220), the same one a walk onto the
    /// object runs, so its windows, questions and messages open for the hero's owner (MMH55 re-enables the objects it
    /// took over and interacts this way: dwellings, Hill Forts, markets, mines…).
    /// </summary>
    public int CauseOf(AdvEvent e) => _eventCause.TryGetValue(e, out var p) ? p : -1;

    /// <summary>Takes the script-made events with their cause players (<see cref="CauseOf"/>) and clears both.</summary>
    public List<(AdvEvent Event, int Player)> TakeGameEvents()
    {
        var list = GameEvents.Select(e => (e, CauseOf(e))).ToList();
        GameEvents.Clear();
        _eventCause.Clear();
        return list;
    }

    // ---- triggers ----------------------------------------------------------------------------

    static string Key(int type, string filter = "") => $"{type}|{filter}";

    public void SetTrigger(int type, string filter, string? function)
    {
        var k = Key(type, filter);
        if (string.IsNullOrEmpty(function)) World.Triggers.Remove(k);
        else World.Triggers[k] = function;
    }

    /// <summary>Calls the handler registered for (type, filter), plus the editor-set function if any.</summary>
    internal void Fire(int type, string filter, string? editorFunction, params LuaValue[] args)
    {
        if (World.Triggers.TryGetValue(Key(type, filter), out var fn)) CallHandler(fn, args);
        if (!string.IsNullOrEmpty(editorFunction)) CallHandler(editorFunction, args);
    }

    void CallHandler(string fn, LuaValue[] args)
    {
        var f = L.GetGlobal(fn);
        if (!f.IsFunction)
        {
            Errors.Add($"trigger handler `{fn}' is not a function");
            L.Output?.Invoke($"Script error: attempt to call global `{fn}' (a {f.TypeName()} value)");
            return;
        }
        L.CallFunction(f, fn, args);
    }

    string? ObjectTrigger(int objIndex, string triggerElement)
    {
        if (objIndex < 0 || objIndex >= Map.Objects.Count) return null;
        return Data.ObjectTriggers.TryGetValue(Map.Objects[objIndex].Uid, out var m) && m.TryGetValue(triggerElement, out var f) ? f : null;
    }

    Dictionary<int, (int Owner, int Level, int SkillCount, int InTown)> HeroSnapshot() =>
        S.Heroes.Where(h => h.Alive).ToDictionary(h => h.Id, h => (h.Owner, h.Level, h.Skills.Count + h.Perks.Count, h.InTown));

    /// <summary>Translates engine events into the original's script triggers.</summary>
    void Dispatch(IEnumerable<AdvEvent> events, Dictionary<int, (int Owner, int Level, int SkillCount, int InTown)> before)
    {
        foreach (var e in events.ToList())
        {
            switch (e)
            {
                case DayStarted:
                    Fire(TriggerTypes.NewDay, "", Data.NewDayTrigger);
                    break;
                case ObjectiveChanged oc when oc.Name.Length > 0:
                {
                    // The engine's objective (Adventure.Objectives): its script view, then the objective's listeners —
                    // the ObjectiveStateChange trigger with the player's script id.
                    var key = ScriptWorld.ObjectiveKey(oc.Name, oc.Player);
                    if (!World.Objectives.TryGetValue(key, out var st)) World.Objectives[key] = st = new ObjectiveState();
                    st.State = oc.State;
                    if (Game.Objective(oc.Name, oc.Player) is { } eo) st.Visible = eo.Visible;
                    Emit("objective_state", ("name", oc.Name), ("state", oc.State), ("player", oc.Player + 1));
                    Fire(TriggerTypes.ObjectiveStateChange, $"{oc.Name}|{oc.Player + 1}", null, oc.Player + 1);
                    break;
                }
                case TurnStarted ts when Game.Player(ts.Player) is { Human: false }:
                    _turnSegments += SegmentsPerComputerTurn;
                    break;
                case HeroHired hh when S.Heroes.Find(x => x.Id == hh.HeroId) is { } h:
                    Fire(TriggerTypes.PlayerAddHero, (h.Owner + 1).ToString(), null, h.DefId);
                    break;
                case HeroRemoved hr:
                    {
                        var h = S.Heroes.Find(x => x.Id == hr.HeroId);
                        if (h == null) break;
                        LuaValue killer = LuaValue.Nil;
                        if (hr.Reason.StartsWith("defeated_by:") && int.TryParse(hr.Reason["defeated_by:".Length..], out var kid) && S.Heroes.Find(x => x.Id == kid) is { } k)
                            killer = k.DefId;
                        Fire(TriggerTypes.PlayerRemoveHero, (h.Owner + 1).ToString(), null, h.DefId, killer);
                        if (Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Hero && o.Hero?.Shared?.Id == h.DefId) is { } ho)
                            if (ObjectTrigger(ho.Index, "LossTrigger") is { } lf) CallHandler(lf, new LuaValue[] { h.DefId });
                        break;
                    }
                case ObjectVisited ov when ov.Object >= 0 && ov.HeroId >= 0:
                    {
                        var h = S.Heroes.Find(x => x.Id == ov.HeroId);
                        var o = Map.Objects[ov.Object];
                        if (h != null && o.Name.Length > 0) Fire(TriggerTypes.ObjectTouch, o.Name, null, h.DefId, o.Name);
                        break;
                    }
                case ObjectCaptured oc when oc.Object >= 0 && oc.Object < Map.Objects.Count:
                    {
                        var o = Map.Objects[oc.Object];
                        int oldOwner = _lastOwners.TryGetValue(oc.Object, out var oo) ? oo : o.Owner;
                        _lastOwners[oc.Object] = oc.Player;
                        var capturer = S.Heroes.Where(h => h.Alive && h.Owner == oc.Player).FirstOrDefault(h => o.ActiveTiles.Contains(h.Pos) || h.Pos == o.Pos);
                        LuaValue heroName = capturer != null ? capturer.DefId : LuaValue.Nil;
                        if (o.Name.Length > 0)
                            Fire(TriggerTypes.ObjectCapture, o.Name, ObjectTrigger(o.Index, "CaptureTrigger"),
                                oldOwner + 1, oc.Player + 1, heroName, o.Name);
                        break;
                    }
                case VirtualHeroJoined vj:
                    // The garrison hero of a SiegeTown record's town joins his owner for the battle (004fea50).
                    Fire(TriggerTypes.PlayerAddHero, (vj.Owner + 1).ToString(), null, vj.Hero);
                    break;
                case VirtualTownCaptured vc:
                    {
                        // The town's garrison hero fell with it: he leaves his owner's heroes like any defeated hero
                        // (004fe5b0 → 004fe000), before the town changes hands.
                        if (vc.GarrisonHero.Length > 0)
                            Fire(TriggerTypes.PlayerRemoveHero, (vc.OldOwner + 1).ToString(), null, vc.GarrisonHero,
                                S.Heroes.Find(x => x.Id == vc.HeroId) is { } killer ? killer.DefId : LuaValue.Nil);
                        // The town SiegeTown built from a database record (Adventure.ScriptSiegeVirtualTown): its
                        // CaptureTrigger is the record's (C6M5 Ur-Hekal.xdb "fight_heam", C6M3 Spes.xdb "theend"). The object
                        // has no name of ours (the exe's automatic one carries its world id): the last argument is empty.
                        string? fn = null;
                        try
                        {
                            var files = RecordFiles(vc.Record);
                            if (files.Exists(vc.Record))
                                fn = files.LoadXml(vc.Record).Root?.Element("CaptureTrigger")?.Element("Action")?.Element("FunctionName")?.Value.Trim();
                        }
                        catch (System.Xml.XmlException) { }
                        LuaValue heroName = S.Heroes.Find(x => x.Id == vc.HeroId) is { } vh ? vh.DefId : LuaValue.Nil;
                        if (!string.IsNullOrEmpty(fn)) CallHandler(fn, new LuaValue[] { vc.OldOwner + 1, vc.Player + 1, heroName, "" });
                        break;
                    }
                case HeroMoved hm:
                    OnHeroMoved(hm);
                    break;
                case CustomAbilityUsed cu when S.Hero(cu.HeroId) is { } ch:
                    Fire(TriggerTypes.CustomAbility, "", null, ch.DefId, cu.Ability);
                    break;
                case BattleResolved br:
                    RecordCombat(br);
                    if (World.PendingCombat is { } pc)
                    {
                        World.PendingCombat = null;
                        if (pc.FinishTrigger.Length > 0) CallHandler(pc.FinishTrigger, new LuaValue[] { pc.Hero, LuaValue.Bool(br.WinnerSide == 0) });
                    }
                    Fire(TriggerTypes.CombatResults, "", null, World.SavedCombats.Count > 0 ? World.SavedCombats[^1].Index : 0);
                    break;
                case SkillLearned sl when S.Heroes.Find(x => x.Id == sl.HeroId) is { } h:
                    Fire(TriggerTypes.HeroAddSkill, h.DefId, null, Ids.Skills.Id(sl.Skill));
                    break;
            }
        }

        // Level-ups and town departures are detected by comparing hero state.
        foreach (var h in S.Heroes.Where(h => h.Alive))
        {
            if (!before.TryGetValue(h.Id, out var b)) continue;
            if (h.Level > b.Level) Fire(TriggerTypes.HeroLevelUp, h.DefId, null);
            if (b.InTown >= 0 && h.InTown == -1)   // a town on no floor has no name (no names-table entry)
            {
                var town = Map.Objects[b.InTown];
                if (town.Name.Length > 0) Fire(TriggerTypes.TownHeroDeploy, town.Name, ObjectTrigger(town.Index, "HeroDeployTrigger"), h.DefId);
            }
        }
    }

    readonly Dictionary<int, int> _lastOwners = new();

    void OnHeroMoved(HeroMoved hm)
    {
        var h = S.Heroes.Find(x => x.Id == hm.HeroId);
        if (h == null) return;
        if (!World.HeroRegions.TryGetValue(h.Id, out var inside)) World.HeroRegions[h.Id] = inside = new List<string>();
        foreach (var tile in hm.Path.Skip(1))
        {
            var now = Data.Regions.Where(r => r.Contains(tile)).Select(r => r.Name).ToList();
            foreach (var left in inside.Except(now).ToList())
            {
                inside.Remove(left);
                Fire(TriggerTypes.RegionExit, left, Data.RegionByName.GetValueOrDefault(left)?.Exit, h.DefId);
            }
            foreach (var entered in now.Except(inside).ToList())
            {
                inside.Add(entered);
                var reg = Data.RegionByName.GetValueOrDefault(entered);
                Fire(TriggerTypes.RegionEnterWithoutStop, entered, reg?.EnterWithoutStop, h.DefId);
                if (tile == h.Pos) Fire(TriggerTypes.RegionEnterAndStop, entered, reg?.EnterAndStop, h.DefId);
            }
        }
    }

    void RecordCombat(BattleResolved br)
    {
        var sc = new SavedCombat { Index = World.SavedCombats.Count, Result = br.Result, Winner = br.WinnerSide };
        foreach (var side in br.Armies ?? Array.Empty<BattleSideRecord>())
            sc.Armies.Add(new SavedArmy
            {
                Player = side.Player, Hero = side.Hero,
                Stacks = side.Stacks.Select(s => new SavedStack { Creature = Ids.Creatures.Id(s.Creature), Count = s.Count, Died = s.Died }).ToList(),
            });
        World.SavedCombats.Add(sc);
    }

    // ---- IAdventureScriptHooks ---------------------------------------------------------------

    public bool IsTileBlocked(int player, Tile tile)
    {
        if (World.BlockedRegions.Count == 0) return false;
        foreach (var (name, players) in World.BlockedRegions)
        {
            if (!players.Contains(0) && !players.Contains(player + 1)) continue;
            if (Data.RegionByName.TryGetValue(name, out var r) && r.Contains(tile)) return true;
        }
        return false;
    }

    public bool InterceptVisit(HeroState hero, MapObject obj)
    {
        if (!World.DisabledObjects.ContainsKey(obj.Index)) return false;
        // Disabled objects are "touched" (OBJECT_TOUCH fires from the ObjectVisited event the engine
        // emits); heroes touching a disabled hero fire HERO_TOUCH. Nothing else happens: the
        // SetDisabledObjectMode mode only selects the cursor (CSetDisabledObjectModeCmd 0x0042a1d0).
        if (obj.Kind == ObjectKind.Hero && obj.Hero?.Shared?.Id is { } heroName)
            Fire(TriggerTypes.HeroTouch, heroName, null, hero.DefId, heroName);
        return true;
    }

    public int? DisabledObjectMode(MapObject obj) =>
        World.DisabledObjects.ContainsKey(obj.Index) ? World.DisabledModes.GetValueOrDefault(obj.Index) : null;

    public bool StopMovementAt(HeroState hero, Tile from, Tile to)
    {
        foreach (var r in Data.Regions)
        {
            if (!r.Contains(to) || r.Contains(from)) continue;
            if (r.EnterAndStop.Length > 0 || World.Triggers.ContainsKey(Key(TriggerTypes.RegionEnterAndStop, r.Name))) return true;
        }
        return false;
    }
}
