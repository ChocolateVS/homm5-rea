using System.Text.Json;
using System.Text.Json.Nodes;
using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using H5.Combat.AI;
using H5.Net;
using H5.Scripting.Runtime;
using AdvGameEnded = H5.Adventure.Engine.GameEnded;
using NetGameEnded = H5.Net.GameEnded;

namespace H5.AdvNet;

/// <summary>Lobby mode "adventure": networked adventure-map games (stock, user and random maps).</summary>
public sealed partial class AdventureSessionFactory(AdvMapSource maps, NetSaveStore? saves = null) : IGameSessionFactory, IRoomSettingsValidator, ISavedGames
{
    /// <summary>A dedicated server's saved games (h5server --save-dir); null on a player's own host.</summary>
    public NetSaveStore? Saves => saves;
    public string Mode => "adventure";
    public int MinPlayers => 1;
    public int MaxPlayers => 8;
    public AdvMapSource Maps => maps;
    GhostData? _ghosts;

    public string? ValidatePlayerOptions(JsonObject? options)
    {
        var o = AdvPlayerOptions.From(options);
        if (o.MapPlayer is < -1 or > 7) return "Invalid player slot.";
        if (o.Race != null && !o.Race.StartsWith("TOWN_")) return "Invalid race.";
        return null;
    }

    public string? ValidateRoomSettings(JsonObject? settings)
    {
        var s = AdvNetSettings.From(settings);
        if (s.Load != null && s.Map == null && s.Rmg == null && settings != null) return ExpandServerLoad(settings, s.Load);
        if (s.Validate() is { } err) return err;
        if (s.UserMapData != null && settings != null)
        {
            // The creator's copy of a user map (a dedicated server has only its own): kept by the map source, and the
            // settings the room stores and broadcasts carry its hash instead of the bytes.
            if (s.Map == null || !s.Map.StartsWith("user:", StringComparison.OrdinalIgnoreCase)) return "Only a user map can be sent with the room.";
            byte[] bytes;
            try { bytes = Convert.FromBase64String(s.UserMapData); }
            catch (FormatException) { return "The map file is damaged."; }
            if (bytes.Length > AdvMapSource.MaxUploadBytes) return "The map file is too large.";
            var hash = maps.AddUpload(bytes);
            foreach (var k in settings.Select(kv => kv.Key).Where(k => k.Equals("userMapData", StringComparison.OrdinalIgnoreCase) || k.Equals("userMapHash", StringComparison.OrdinalIgnoreCase)).ToList())
                settings.Remove(k);
            settings["userMapHash"] = hash;
            return null;
        }
        if (s.Map != null && s.Map.StartsWith("user:", StringComparison.OrdinalIgnoreCase) && maps.Upload(s.UserMapHash) == null
            && MapCatalog.Find(maps.Fs, maps.Install, s.Map) == null)
            return $"The host does not have the map '{s.Map["user:".Length..]}'; send it with the room (userMapData).";
        // the settings carry RmgData.KeyOf (a template's Name, its path only when names clash): Find resolves both
        if (s.Rmg != null && maps.Rmg.Find(s.Rmg.Template) == null) return $"Unknown random map template '{s.Rmg.Template}'.";
        if (s.Map != null && MapCatalog.Find(maps.Fs, null, s.Map) == null && !s.Map.StartsWith("user:")) return $"Map '{s.Map}' is not installed on the host.";
        return null;
    }

    /// <summary>
    /// A player's own host: where its sessions write network saves (<see cref="AdventureNetSession.SaveSink"/>), asked
    /// when a game starts. Null (a dedicated server, or a host without a save folder yet): none.
    /// </summary>
    public Func<Func<H5.Save.SaveArchive, string?>?>? SaveSink { get; init; }

    public IGameSession Create() => new AdventureNetSession(maps, _ghosts ??= GhostData.Load(maps.Fs, maps.Db.Core.Stats)) { Store = saves, SaveSink = SaveSink?.Invoke() };

    /// <summary>
    /// A room that resumes one of the server's saves: the creator sends only <c>{"load":"&lt;save id&gt;"}</c> (an id
    /// from SaveList); the settings become the save's own, with its human slots (as a host's own reload,
    /// <see cref="NetSaveLoads.RoomSettings"/>) and <c>load</c> = "server:&lt;id&gt;" (read again when the game starts).
    /// </summary>
    string? ExpandServerLoad(JsonObject settings, string load)
    {
        if (saves == null) return "This host keeps no saved games.";
        var id = load.StartsWith(NetSaveLoads.ServerPrefix, StringComparison.Ordinal) ? load[NetSaveLoads.ServerPrefix.Length..] : load;
        NetSave? save;
        try { save = saves.Load(id); }
        catch (Exception e) when (e is H5.Save.SaveCorruptException or System.Text.Json.JsonException) { return $"The saved game is damaged: {e.Message}"; }
        if (save == null) return "There is no such saved game on this server.";
        var full = NetSaveLoads.RoomSettings(save, NetSaveLoads.ServerPrefix + id);
        if (save.UserMap != null) full["userMapHash"] = maps.AddUpload(save.UserMap);
        settings.Clear();
        foreach (var (k, v) in full.ToList()) settings[k] = v?.DeepClone();
        return null;
    }

    public JsonArray ListSaves(string playerName) => saves?.List(playerName) ?? new JsonArray();
    public byte[]? ReadSave(string id) => saves?.Read(id);
    public string? DeleteSave(string id, string playerName) => saves == null ? "This host keeps no saved games." : saves.Delete(id, playerName);
}

/// <summary>
/// Authoritative host side of a networked adventure game. Owns the full rules engine (plus the
/// map script host), plays computer players with the ported original AI, runs battles that involve
/// humans interactively (<see cref="NetBattle"/>), and sends each side only its redacted view
/// (<see cref="ViewFilter"/>) as a JSON patch plus the events it may see.
///
/// Commands (GameCommand.Command):
///   {"$t":"adv","cmd":AdvCommand}        adventure command for your map player (on your turn)
///   {"$t":"battle","cmd":BattleCommand}   command in a battle you take part in
///   {"$t":"ghost", …}                     ghost-mode action while another player moves
///   {"$t":"chat","text":"…"}              in-game chat; "/a" all, "/t" team, "/r" same race, "/&lt;name&gt; " private (UI/MPChatInGame)
/// Update payload per side: {"events":[AdvEvent], "view":segment patch (ViewSegments), "battle":[…], "chat":[…], "ghosts":{…}, "turn":{…},
/// "mapEdits":{…} (MapSyncSender)}.
/// </summary>
public sealed partial class AdventureNetSession : IGameSession, ITickableSession, IDeadlineSession, IPersistentSession, IDisposable
{
    readonly AdvMapSource _src;
    readonly GhostData _ghostData;
    readonly Func<long> _clock;
    readonly OriginalAdventureAI _ai = new();
    readonly IBattleAI _battleAi = BattleAiRegistry.Create("original");

    AdvNetSettings _set = new();
    LoadedMap _lm = null!;
    /// <summary>
    /// The map as loaded, before the game start resolves random objects (their new footprints change the blocked tiles):
    /// the clients check their own fresh load against it (AdventureNetReplica).
    /// </summary>
    string _mapHash = "";
    H5.Adventure.Engine.Adventure _g = null!;
    AdventureScripting? _scripts;
    /// <summary>Script message / question boxes waiting for the players they are for (see <see cref="ScriptDialogRouter"/>).</summary>
    readonly ScriptDialogRouter _dialogs = new();
    /// <summary>Sends the clients what changed on the host's map (script edits, random objects, spawns).</summary>
    MapSyncSender? _mapSync;
    GhostMode? _ghosts;
    /// <summary>The host's Ghost Mode rules (null when the option is off).</summary>
    public GhostMode? Ghosts => _ghosts;
    /// <summary>
    /// Running interactive battles. Every player holds its own combat (CPlayer vf +0x8c; both side owners get it
    /// when it starts, 008545b0), so during the simultaneous phase several run at once while the other humans
    /// keep moving. The engine's single pending-battle slot is parked here while a battle runs and put back
    /// to apply the result.
    /// </summary>
    readonly List<RunningBattle> _battles = new();
    /// <summary>Simultaneous phase: each human's pending adventure choice (the offer goes to that player only, 00a7d0e0).</summary>
    readonly SortedDictionary<int, PendingChoice> _choices = new();
    /// <summary>Per map player: combat time credited to its turn timer (CPlayer vf +0x5c/+0x60, CCloseCombat 004e0f10).</summary>
    readonly Dictionary<int, long> _combatCredit = new();
    int _turnStamp;
    AiRunner? _runner;
    SimultaneousTurns? _simul;
    int _phaseDay = -1;
    bool _wasInPhase;
    int[] _shownCurrent = Array.Empty<int>();
    int _shownDay = -1;
    ulong _seed, _battleSeq;
    int[] _sideMapPlayer = Array.Empty<int>();
    string[] _sideName = Array.Empty<string>();
    readonly HashSet<int> _humanPlayers = new();   // map players controlled by a connected human
    ViewDocBuilder[] _viewBuilders = Array.Empty<ViewDocBuilder>();
    ViewSender[] _viewSenders = Array.Empty<ViewSender>();
    int _lastTurnPlayer = -1;
    long _turnStartMs, _lastTickMs;
    double _scriptCarryMs;

    // Output accumulated since the last result.
    readonly List<(AdvEvent Event, int Actor)> _events = new();
    readonly Dictionary<int, (int Owner, Tile Pos)> _heroPos = new();
    readonly Dictionary<int, List<JsonObject>> _battleOut = new();
    readonly List<(int From, string Scope, int? To, string Text)> _chat = new();
    bool _dirty;

    public AdventureNetSession(AdvMapSource src, GhostData ghostData, Func<long>? clock = null)
    {
        _src = src;
        _ghostData = ghostData;
        _clock = clock ?? (() => Environment.TickCount64);
    }

    // For tests and tools. A session belongs to its host (IGameSession: "called under the server lock, never
    // concurrently"), and so do these: they read, and ViewFor briefly rewrites, the live game. Only the thread that
    // holds the host's lock may use them; another thread works from copies taken under that lock.
    public H5.Adventure.Engine.Adventure Game => _g;
    public AdvMap Map => _lm.Map;
    public NetBattle? ActiveBattle => _battles.Count > 0 ? _battles[0].Net : null;
    public IReadOnlyList<NetBattle> Battles => _battles.Select(b => b.Net).ToList();

    /// <summary>The earliest moment a running battle's timed state runs out (dynamic battles; the server ticks then).</summary>
    public long? NextDeadlineMs
    {
        get
        {
            if (_set.DynamicBattles <= 0) return null;
            long? first = null;
            foreach (var rb in _battles)
                if (!rb.Net.Finished && rb.Net.Timer is { FullMs: > 0 } t && t.Key.State != TimedState.None && (first == null || t.DeadlineMs < first))
                    first = t.DeadlineMs;
            return first;
        }
    }
    /// <summary>The battle map player <paramref name="mapPlayer"/> takes part in (it "holds a combat"), if any.</summary>
    public NetBattle? BattleOf(int mapPlayer) => Running(mapPlayer)?.Net;
    /// <summary>What <paramref name="mapPlayer"/>'s client sees (its own pending battle and choice included).</summary>
    public JsonNode ViewFor(int mapPlayer) => WithOwnSlots(mapPlayer, () => ViewFilter.ViewFor(_g.S, _lm.Map, mapPlayer, _simul?.ViewCurrentFor(mapPlayer)));

    sealed record RunningBattle(NetBattle Net, PendingBattle Pending, int AtkOwner, int DefOwner, int Stamp, bool ForAi);

    RunningBattle? Running(int mapPlayer) => mapPlayer < 0 ? null : _battles.Find(b => b.AtkOwner == mapPlayer || b.DefOwner == mapPlayer);

    /// <summary>Runs <paramref name="f"/> with <paramref name="mapPlayer"/>'s own battle and choice in the engine's slots.</summary>
    T WithOwnSlots<T>(int mapPlayer, Func<T> f)
    {
        var (battle, choice) = (_g.S.Battle, _g.S.Choice);
        if (Running(mapPlayer) is { } rb) _g.S.Battle = rb.Pending;
        if (_choices.TryGetValue(mapPlayer, out var c)) _g.S.Choice = c;
        try { return ViewFilter.WithGhostLayer(mapPlayer, _ghosts != null && InGhostMode(mapPlayer) ? fl => _ghosts.FogOf(mapPlayer, fl) : null, f); }
        finally { (_g.S.Battle, _g.S.Choice) = (battle, choice); }
    }

    /// <summary>Puts the player's parked choice back into the engine before it acts.</summary>
    void Unpark(int mapPlayer)
    {
        if (_g.S.Choice == null && _choices.Remove(mapPlayer, out var c)) _g.S.Choice = c;
    }

    /// <summary>Simultaneous phase: the player's pending choice moves to its own slot, so the others keep playing.</summary>
    void Park(int mapPlayer)
    {
        if (_simul is not { InPhase: true } || _g.S.Choice is not { } c) return;
        if (_g.S.Hero(c.Hero) is { } h && h.Owner != mapPlayer) return;
        _choices[mapPlayer] = c;
        _g.S.Choice = null;
    }

    int OwnerOfTarget(int defenderHero, int defenderObject)
    {
        if (defenderHero >= 0) return _g.S.Heroes.Find(h => h.Id == defenderHero)?.Owner ?? -1;
        if (defenderObject < 0) return -1;
        if (_g.S.Town(defenderObject) is { } t) return t.Owner;
        return _g.S.Objects.TryGetValue(defenderObject, out var o) ? o.Owner : -1;
    }

    /// <summary>
    /// 00426b30 (simultaneous turns only): the target's owner holds a combat (CPlayer vf +0x8c / +0x90), or the
    /// target is the defending army (CCombat+0x90, vf +0x84(false)) of a running combat.
    /// </summary>
    bool AttackRefused(int defenderHero, int defenderObject)
    {
        if (_simul is not { Active: true }) return false;
        if (Running(OwnerOfTarget(defenderHero, defenderObject)) != null) return true;
        return _battles.Any(b => (defenderHero >= 0 && b.Pending.DefenderHero == defenderHero)
            || (defenderObject >= 0 && b.Pending.DefenderObject == defenderObject));
    }
    public SimultaneousTurns? Simultaneous => _simul;
    public int MapPlayerOf(int side) => _sideMapPlayer[side];

    public IReadOnlyList<JsonNode> Start(IReadOnlyList<RoomPlayer> playersBySide, JsonObject? roomSettings, ulong seed)
    {
        _set = AdvNetSettings.From(roomSettings);
        // A room made from a network save (CMultiplayerHostLoadLogic): the game continues from the saved state.
        if (_set.Load != null) return StartLoaded(playersBySide, seed);
        _seed = seed;
        if (_set.Rmg is { Seed: 0 } r) r.Seed = (int)(seed % int.MaxValue) | 1;
        _lm = _src.Load(_set);
        _mapHash = MapHash.Of(_lm.Map);
        _mapSync = new MapSyncSender(_lm.Map);
        var map = _lm.Map;
        if (_set.NetSetup && _set.Setup != null)
        {
            // UI/MPWait rows: each side plays the row it holds, with the rows' faction / hero / bonus (00c9fa80).
            var rows = NetGameSetup.FromRows(map, _lm.Db, _set.Setup);
            _sideName = playersBySide.Select(p => p.Name).ToArray();
            _sideMapPlayer = playersBySide.Select(p => rows.RowOf(p.PlayerId)?.MapPlayer ?? -1).ToArray();
            if (_sideMapPlayer.Any(mp => mp < 0)) throw new InvalidOperationException("A player has no slot.");
            var rowSetup = rows.ToGameSetup(seed, _set.Difficulty);
            rowSetup.Networked = true;   // CWorld +0x88: a network game
            rowSetup.GhostMode = _set.GhostMode;
            foreach (var p in rowSetup.Players.Where(p => p.Human)) _humanPlayers.Add(p.MapPlayer);
            var (rowGame, rowOpening) = H5.Adventure.Engine.Adventure.NewGame(_lm.Db, map, rowSetup);
            _g = rowGame;
            StartScripts();
            return Begin(rowOpening, null);
        }

        // Seats: each side takes its chosen map player if free and human-capable, else the next free one.
        var free = map.Players.Where(p => p.Active && p.CanBeHuman).Select(p => p.Index).ToList();
        if (free.Count < playersBySide.Count) throw new InvalidOperationException($"This map has room for {free.Count} human players.");
        _sideMapPlayer = new int[playersBySide.Count];
        _sideName = playersBySide.Select(p => p.Name).ToArray();
        var opts = playersBySide.Select(p => AdvPlayerOptions.From(p.Options)).ToList();
        for (int s = 0; s < playersBySide.Count; s++)
            if (free.Contains(opts[s].MapPlayer)) { _sideMapPlayer[s] = opts[s].MapPlayer; free.Remove(opts[s].MapPlayer); }
            else _sideMapPlayer[s] = -1;
        for (int s = 0; s < playersBySide.Count; s++)
            if (_sideMapPlayer[s] < 0) { _sideMapPlayer[s] = free[0]; free.RemoveAt(0); }

        var setup = new GameSetup { Seed = seed, Difficulty = _set.Difficulty, Networked = true, GhostMode = _set.GhostMode };   // CWorld +0x88
        foreach (var p in map.Players.Where(p => p.Active))
        {
            int side = Array.IndexOf(_sideMapPlayer, p.Index);
            // The network setup has no bonus arrows yet: each slot keeps the setup model's default (00ca0240).
            setup.Players.Add(new PlayerSetup { MapPlayer = p.Index, Human = side >= 0, Race = side >= 0 ? opts[side].Race : null, Bonus = H5.Adventure.Engine.Adventure.DefaultStartBonus(map, p) });
            if (side >= 0) _humanPlayers.Add(p.Index);
        }
        var (game, opening) = H5.Adventure.Engine.Adventure.NewGame(_lm.Db, map, setup);
        _g = game;
        StartScripts();
        return Begin(opening, null);
    }

    /// <summary>Hooks the engine up, starts the turn flow and builds each side's GameStarted payload.</summary>
    IReadOnlyList<JsonNode> Begin(IEnumerable<AdvEvent> opening, NetSave? loaded)
    {
        var map = _lm.Map;
        var inner = _g.CommandSink;
        _g.CommandSink = cmd => Intercept(cmd) ?? (inner != null ? inner(cmd) : _g.Apply(cmd));
        _g.Observer = (cmd, res) =>
        {
            if (!res.Ok) return;
            foreach (var e in res.Events) _events.Add((e, cmd.Player));
            _simul?.OnCommand(cmd, res.Events);
        };
        _g.AttackRefused = (_, dh, dobj) => AttackRefused(dh, dobj);
        // 008dce20: with a turn time limit (vf 0x1bc), a human's arrival does nothing with less than 1000 ms left (vf 0x1c4).
        _g.ArrivalRefused = h => _set.TimeLimitMinutes > 0 && IsHuman(h.Owner) && TimeLeft(h.Owner) < 1000;
        // Humans first, then the computer players, then a new day (00998060), in sequential turns too; the turns
        // start with the first human (0098f7a0).
        _g.TurnOrder = i => _g.HumansFirstOrder(i, IsHuman);
        if (loaded == null && _g.HumansFirstOrder(-1, IsHuman) is var firstHuman and >= 0 && firstHuman != _g.S.CurrentPlayer)
        {
            _g.S.CurrentPlayer = firstHuman;
            opening = opening.Where(e => e is not (H5.Adventure.Engine.TurnStarted or WeekStarted)).ToList();
            var withTurn = opening.ToList();
            withTurn.Add(new H5.Adventure.Engine.TurnStarted(_g.Current.Index, _g.S.Day));
            if (_g.S.DayOfWeek == _g.S.WeekNoticeDay) withTurn.Add(new WeekStarted(_g.S.Week, _g.S.MoonWeek));
            opening = withTurn;
        }
        if (_set.SimultaneousTurns)
        {
            // All humans move at once until their areas meet.
            _simul = new SimultaneousTurns(_g, IsHuman, _set.Pest ? new PestSimultaneousPolicy() : new OriginalSimultaneousPolicy());
            if (loaded?.Simul is { } snap) _simul.Restore(snap);
        }
        if (_set.GhostMode)
        {
            _ghosts = new GhostMode(_ghostData, _g);
            if (loaded?.Ghosts is { } saved) _ghosts.Restore(saved, _clock());
        }
        if (_set.DevStartAdjacent && loaded == null) PlaceSecondHumanNextToFirst();
        _gameId = loaded?.GameId ?? Guid.NewGuid().ToString("N")[..16];
        _startHumans = new HashSet<int>(_humanPlayers);
        _autosavedDay = loaded != null ? _g.S.Day : -1;

        CaptureHeroes();
        foreach (var e in opening) _events.Add((e, -1));
        _lastTickMs = _clock();
        Continue();
        // Loading a network save restarts the turns (00997f60 -> 0098f7a0) and then moves both turn start times
        // (CWorld +0x104 / +0x108) 20000 ms later in a network game: the time limit only starts to run 20 s after the load.
        if (loaded != null) _turnStartMs += 20_000;

        // Setup payload: the map to load, the initial view and whatever happened already.
        var mapInfo = new JsonObject
        {
            ["id"] = map.Id,
            ["name"] = map.Name,
            ["hash"] = _mapHash,
        };
        if (_lm.UserMapBytes is { Length: <= 16 * 1024 * 1024 } bytes) mapInfo["userMap"] = Convert.ToBase64String(bytes);
        var players = new JsonArray();
        for (int s = 0; s < _sideMapPlayer.Length; s++)
            players.Add(new JsonObject { ["side"] = s, ["mapPlayer"] = _sideMapPlayer[s], ["name"] = _sideName[s] });

        _viewBuilders = _sideMapPlayer.Select(_ => new ViewDocBuilder()).ToArray();
        _viewSenders = _sideMapPlayer.Select(_ => new ViewSender()).ToArray();
        var loadedHash = loaded != null ? _g.S.ComputeHash() : null;
        var first = (SessionResult.AcceptedPerSide)BuildResult(-1);
        var setups = new List<JsonNode>();
        for (int s = 0; s < _sideMapPlayer.Length; s++)
        {
            var payload = first.EventsBySide[s].AsObject();
            setups.Add(new JsonObject
            {
                ["mode"] = "adventure",
                ["side"] = s,
                ["mapPlayer"] = _sideMapPlayer[s],
                ["settings"] = _set.ToJson(),
                ["map"] = mapInfo.DeepClone(),
                ["players"] = players.DeepClone(),
                ["view"] = _viewSenders[s].Snapshot(),
                ["hash"] = first.HashBySide[s],
                ["events"] = payload["events"]?.DeepClone(),
                ["battle"] = payload["battle"]?.DeepClone(),
                ["ghosts"] = payload["ghosts"]?.DeepClone(),
                ["turn"] = payload["turn"]?.DeepClone(),
                ["simul"] = payload["simul"]?.DeepClone(),
                ["mapEdits"] = payload["mapEdits"]?.DeepClone(),
            });
            // A resumed save: the state it continues from (a client can check it against the save's StateHash).
            if (loaded != null) ((JsonObject)setups[^1])["loaded"] = new JsonObject { ["hash"] = loadedHash, ["gameId"] = _gameId };
        }
        return setups;
    }

    /// <summary>
    /// CPlayer turn state 2 (ghost). GiveTurnToNextPlayers (00998060): with Ghost Mode on in a network game and
    /// simultaneous turns off, every alive human other than the next player gets state 2 when that player is human
    /// (state 1 when it is a computer). Simultaneous phase: humans that ended their turn move to state 2 (tick 00998520).
    /// </summary>
    public bool InGhostMode(int mapPlayer)
    {
        if (_ghosts == null || _g.Player(mapPlayer) is not { Alive: true } || !_humanPlayers.Contains(mapPlayer)) return false;
        if (_simul is { Active: true, InPhase: true }) return _simul.Ended.Contains(mapPlayer);
        return _humanPlayers.Contains(_g.Current.Index) && _g.Current.Index != mapPlayer;
    }

    /// <summary>
    /// World vf 0x1d0 = 0098e690 for the UI banners: for a human, active player in ghost mode, total = the active humans − 1
    /// and phase = (index of the player not in ghost mode − own index + count) % count over the active humans; 0 / 0 otherwise.
    /// (World +0x90 set → 1 / 1: not decoded, never taken here.)
    /// </summary>
    (int Phase, int Phases) GhostPhase(int mapPlayer)
    {
        if (!InGhostMode(mapPlayer)) return (0, 0);
        var humans = _g.S.Players.Where(p => p.Alive && _humanPlayers.Contains(p.Index)).Select(p => p.Index).OrderBy(i => i).ToList();
        int n = humans.Count, me = humans.IndexOf(mapPlayer), active = humans.FindIndex(p => !InGhostMode(p));
        if (n < 2 || me < 0 || active < 0) return (0, 0);
        return ((active - me + n) % n, n - 1);
    }

    /// <summary>Whether the host runs the map's scripts (StartScripts: the MapScript rule, or ScriptsOnEveryMap).</summary>
    public bool ScriptsRunning => _scripts != null;

    void StartScripts()
    {
        // Multiplayer: the world hosts the scripts only on maps with a MapScript resource, even an empty one
        // (FUN_00992d00, 0x00992d2a; AdventureScripting.StartupRuns).
        // The optional MMH55_Utility mode (AdvNetSettings.ScriptsOnEveryMap) drops that check.
        if (_lm.Files == null || !AdventureScripting.StartupRuns(_lm.Map.ScriptPath != null, multiplayer: true, hotseat: false, _set.ScriptsOnEveryMap)) return;
        try
        {
            _scripts = CreateScripts();
            _scripts.Start(_lm.Map.ScriptPath, _lm.Map.ScriptSource);
        }
        catch (Exception) { _scripts = null; }
    }

    /// <summary>The map's script host as a network game runs it, for a new game and a reloaded one alike.</summary>
    AdventureScripting CreateScripts()
    {
        var fs = _src.Fs;
        var scripts = AdventureScripting.Create(_g, _lm.Files!, new EnumTables(fs), new SharedCatalog(new H5.Core.Xdb.XdbLoader(fs)));
        // Message / question / talk boxes go to the players they are for (ScriptDialogRouter, as the exe's
        // dialog log 00a7d2c0); the other requests (scenes, map dialogs) are answered on the host.
        scripts.AutoAnswerUi = true;
        scripts.AutoAnswerFilter = r => !ScriptDialogRouter.Routed(r);
        scripts.Multiplayer = true;
        scripts.RunWithoutMapScript = _set.ScriptsOnEveryMap;
        scripts.PlayerInGhostMode = InGhostMode;
        scripts.SettingOverrides = _set.ScriptSettings;
        return scripts;
    }

    /// <summary>The map's script host (null when the map runs none). For tests and tools.</summary>
    public AdventureScripting? Scripts => _scripts;

    // ------------------------------------------------------------------ commands

    public SessionResult Apply(int side, JsonNode command)
    {
        if (side < 0 || side >= _sideMapPlayer.Length) return new SessionResult.Rejected("not a player");
        int me = _sideMapPlayer[side];
        if (command is not JsonObject c) return new SessionResult.Rejected("malformed command");
        CaptureHeroes();
        string? err = (string?)c["$t"] switch
        {
            "adv" => DoAdv(me, c["cmd"]),
            "battle" => DoBattle(side, c["cmd"]),
            "ghost" => _ghosts == null ? "ghost mode is off" : GhostCommand(me, c),
            "chat" => DoChat(side, (string?)c["text"]),
            "simul" => DoSimul(me, (string?)c["action"]),
            "save" => OrderSave(side, (string?)c["name"]),
            "scriptui" => _scripts == null ? "no scripts" : MarkDirty(_dialogs.Answer(me, (int?)c["id"] ?? -1, (bool?)c["yes"] ?? true, _scripts)),
            "resync" => MarkDirty(Resync(side)),
            _ => "unknown command",
        };
        if (err != null) return new SessionResult.Rejected(err);
        return BuildResult(me);
    }

    string? MarkDirty(string? err) { if (err == null) _dirty = true; return err; }

    /// <summary>A ghost command: a refused touch still sends its flying sign (GHOST_CANT_*), so the views go out either way.</summary>
    string? GhostCommand(int me, JsonObject c)
    {
        if (GhostCountdown) return "the turn is ending";   // 00603980 / 006045f0: the screen is in state 8 meanwhile
        int signs = _ghosts!.Signs.Count == 0 ? 0 : _ghosts.Signs[^1].Seq;
        var err = _ghosts.Command(me, c);
        if (err == null || (_ghosts.Signs.Count > 0 && _ghosts.Signs[^1].Seq != signs)) _dirty = true;
        return err;
    }

    /// <summary>
    /// A client whose copy desynced asks for the whole state again (AdvNetCommands.Resync). The exe has no such path:
    /// with the console checks mp_check_crc / mp_check_object_crc on (both off by default, 007cb230) a mismatch only logs
    /// "Multiplayer get out of sync" and writes one async_N_M.sav (007c9410). Here the host is authoritative, so its next
    /// update for that player carries the full view, the map against the map as loaded and the running battle's state.
    /// </summary>
    string? Resync(int side) { _resync.Add(side); return null; }
    readonly HashSet<int> _resync = new();

    string? DoAdv(int me, JsonNode? cmdNode)
    {
        if (_g.S.Finished) return "the game is over";
        // A player in a battle is on its combat screen; in sequential turns nobody else moves meanwhile.
        if (Running(me) != null || (_simul is not { InPhase: true } && _battles.Count > 0)) return "a battle is in progress";
        AdvCommand cmd;
        try { cmd = AdvJson.DeserializeCommand(cmdNode!.ToJsonString()); }
        catch (Exception e) when (e is JsonException or NotSupportedException or NullReferenceException) { return "malformed command"; }
        if (cmd is ResolveBattleCmd) return "battles are resolved by the host";
        // A level-up gained outside the owner's turn (its hero won a defence, an ally's or a script's gift): the exe opens
        // the box on the owner's machine at once (00597d70 -> 006aa110), whoever is on turn, and the engine takes the
        // owner's answer at any time (Adventure.Apply).
        if (cmd is ChooseLevelUpCmd && _g.Current.Index != me)
        {
            var lr = Send(cmd with { Player = me });
            if (!lr.Ok) return lr.Error ?? "rejected";
            Continue();
            return null;
        }
        if (_simul is { InPhase: true } sim)
        {
            if (!sim.Playing(me)) return IsHuman(me) ? "wait for other players" : "not your turn";
            if (cmd is EndTurnCmd)
            {
                if (_choices.ContainsKey(me)) return "a choice must be answered first";
                if (_g.S.Heroes.Any(h => h.Owner == me && h.Alive && h.PendingLevelUps.Count > 0)) return "a hero has a pending level-up";
                sim.EndTurn(me);
                Continue();
                return null;
            }
            sim.Enter(me);
        }
        else if (_g.Current.Index != me || !_humanPlayers.Contains(me)) return "not your turn";
        if (GhostCountdown) return "the turn is ending";
        if (cmd is EndTurnCmd && GhostEndApplies)
        {
            if (_g.S.Choice != null || _choices.ContainsKey(me)) return "a choice must be answered first";
            if (_g.S.Heroes.Any(h => h.Owner == me && h.Alive && h.PendingLevelUps.Count > 0)) return "a hero has a pending level-up";
            StartGhostEnd();
            return null;
        }
        Unpark(me);
        var r = Send(cmd with { Player = me });
        if (_g.S.Battle == null) Park(me);
        if (!r.Ok) return r.Error ?? "rejected";
        Continue();
        return null;
    }

    string? DoBattle(int side, JsonNode? cmdNode)
    {
        if (_battles.Find(b => b.Net.BattleSideOf(side) != null) is not { } rb) return "no battle in progress";
        BattleCommand cmd;
        try { cmd = MessageJson.DeserializeCommand(cmdNode!.ToJsonString()); }
        catch (Exception e) when (e is JsonException or NotSupportedException or NullReferenceException) { return "malformed command"; }
        var updates = new List<JsonObject>();
        var err = rb.Net.ApplyHuman(side, cmd, updates, _clock());
        if (err != null) return err;
        PublishBattle(rb, updates);
        if (rb.Net.Finished) FinishBattle(rb);
        Continue();
        return null;
    }

    /// <summary>{"$t":"simul","action":"approve"}: CApproveSimultaneousConflict (004289a0), sent by clients automatically.</summary>
    string? DoSimul(int me, string? action)
    {
        if (_simul == null) return "simultaneous turns are off";
        if (action != "approve") return "unknown action";
        var err = _simul.Approve(me);
        if (err != null) return err;
        Continue();
        _dirty = true;
        return null;
    }

    string? DoChat(int side, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "empty message";
        text = text.Length > 500 ? text[..500] : text;
        string scope = "all";
        int? to = null;
        if (text.StartsWith("/a ")) text = text[3..];
        else if (text.StartsWith("/t ")) { scope = "team"; text = text[3..]; }
        else if (text.StartsWith("/r ")) { scope = "race"; text = text[3..]; }
        else if (text.StartsWith('/'))
        {
            var space = text.IndexOf(' ');
            var name = space > 1 ? text[1..space] : "";
            int target = Array.FindIndex(_sideName, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (target < 0) return $"no player called {name}";
            scope = "private";
            to = target;
            text = text[(space + 1)..];
        }
        _chat.Add((side, scope, to, text));
        _dirty = true;
        return null;
    }

    AdvResult Send(AdvCommand cmd) => _g.CommandSink?.Invoke(cmd) ?? _g.Apply(cmd);

    // ------------------------------------------------------------------ flow

    bool IsHuman(int mapPlayer) => mapPlayer >= 0 && _humanPlayers.Contains(mapPlayer);

    /// <summary>The room's quick combat option and the fight's own test (00c1ef30): the heroes', town's, monster's or
    /// garrison's AllowQuickCombat, and exactly one human side — two humans always fight it out.</summary>
    bool QuickAllowed(PendingBattle pb) => _g.QuickCombatAllowed(pb, _set.QuickCombat, IsHuman);

    int SideOf(int mapPlayer) => IsHuman(mapPlayer) ? Array.IndexOf(_sideMapPlayer, mapPlayer) : -1;

    /// <summary>Runs everything that needs no human: battles to set up, computer turns, turn bookkeeping.</summary>
    void Continue()
    {
        for (int guard = 0; guard < 1000; guard++)
        {
            if (_simul != null && _runner == null && _simul.Step(combatRunning: _battles.Count > 0) is var last and >= 0)
            {
                // Every human ended the simultaneous phase: the turn passes on (computer players, new day).
                Send(new EndTurnCmd { Player = last });
                continue;
            }
            OnTurnMaybeChanged();
            if (_g.S.Finished) return;
            if (_runner is { WaitingBattle: true }) return;
            if (_g.S.Battle != null && IsHuman(_g.Current.Index))
            {
                // The human's own move started a battle.
                var (quick, rb) = StartBattle();
                if (quick != null) Send(quick);
                else if (rb!.Net.Finished) FinishBattle(rb);
                continue;
            }
            if (!IsHuman(_g.Current.Index))
            {
                if (_battles.Count > 0) return;
                _runner ??= new AiRunner(this);
                _runner.RunUntilHumanOrBattle();
                if (_runner.Error is { } e) { _runner = null; ForceEndAiTurn(e); }
                else if (!_runner.WaitingBattle) _runner = null;
                continue;
            }
            return;
        }
    }

    void ForceEndAiTurn(Exception e)
    {
        _events.Add((new H5.Adventure.Engine.Message("ai_error", $"Computer player error: {e.Message}"), -1));
        if (_g.S.Battle != null) Send(InstantCombat.ResolveUnattended(_g, NextSeed(), _battleAi));
        if (!_g.S.Finished && !IsHuman(_g.Current.Index)) Send(new EndTurnCmd { Player = _g.Current.Index });
    }

    void OnTurnMaybeChanged()
    {
        if (_simul is { InPhase: true })
        {
            // One turn start for the whole humans' phase (CWorld+0x104, 00998520); ghosts stay idle (GAP).
            if (_phaseDay != _g.S.Day) { _phaseDay = _g.S.Day; NewTurnClock(); }
            _lastTurnPlayer = _g.S.CurrentPlayer;
            _wasInPhase = true;
            return;
        }
        if (_wasInPhase) { _wasInPhase = false; _lastTurnPlayer = -1; }
        if (_g.S.CurrentPlayer == _lastTurnPlayer) return;
        _lastTurnPlayer = _g.S.CurrentPlayer;
        NewTurnClock();
        _ghosts?.BeginTurn(_g.Current.Index, _humanPlayers, _turnStartMs);
    }

    void NewTurnClock()
    {
        _turnStartMs = _clock();
        _combatCredit.Clear();
        _turnStamp++;
    }

    /// <summary>
    /// Turn time left for a player (CWorld vf +0x1c4, 0098e4e0): limit − max(0, time since the turn start − its
    /// combat credit). A player that is not current: 0 in sequential turns, else the largest credit of the alive humans.
    /// </summary>
    long TimeLeft(int mapPlayer)
    {
        long limit = _set.TimeLimitMinutes * 60_000L;
        bool current = _simul is { InPhase: true } sim ? sim.Playing(mapPlayer) : _g.Current.Index == mapPlayer;
        long credit = _combatCredit.GetValueOrDefault(mapPlayer);
        if (!current)
        {
            if (_simul is not { Active: true } s2) return 0;
            credit = s2.Humans.Select(h => _combatCredit.GetValueOrDefault(h)).DefaultIfEmpty(0).Max();
        }
        long used = Math.Max(0, _clock() - _turnStartMs - credit);
        return Math.Max(0, limit - used);
    }

    /// <summary>
    /// Test setup (<see cref="AdvNetSettings.DevStartAdjacent"/>): moves side 1's first hero next to
    /// side 0's first hero (and reveals the map around it for its owner), so a human-versus-human battle starts with one move.
    /// </summary>
    void PlaceSecondHumanNextToFirst()
    {
        if (_sideMapPlayer.Length < 2) return;
        var a = _g.S.Heroes.FirstOrDefault(x => x.Owner == _sideMapPlayer[0] && x.Alive && !x.Garrisoned);
        var d = _g.S.Heroes.FirstOrDefault(x => x.Owner == _sideMapPlayer[1] && x.Alive && !x.Garrisoned);
        if (a == null || d == null) return;
        var floor = _g.Map.Floor(a.Pos.Floor)!;
        foreach (var t in Enumerable.Range(-1, 3).SelectMany(dx => Enumerable.Range(-1, 3).Select(dy => a.Pos.Offset(dx, dy))))
        {
            if (t == a.Pos || !floor.InBounds(t.X, t.Y) || floor.IsBlocked(t.X, t.Y) || _g.FindPath(a, t) is not { Count: > 0 }) continue;
            d.Pos = t;
            d.InTown = -1;
            // the moved hero sees around its new tile (as after a step), so each side knows the other's hero from the start
            _g.ScriptReveal(d.Owner, t, _g.LookRange(d));
            return;
        }
    }

    ulong NextSeed() => _seed ^ (0x9E3779B97F4A7C15UL * ++_battleSeq);

    /// <summary>
    /// The pending adventure battle: interactive when a human takes part (unless Quick Combat is on), otherwise
    /// resolved at once (the resolve command is returned). An interactive battle is parked in <see cref="_battles"/>:
    /// both side owners now hold it (008545b0) and each participant gets its combat screen.
    /// </summary>
    (ResolveBattleCmd? Quick, RunningBattle? Running) StartBattle(bool forAi = false)
    {
        var pb = _g.S.Battle!;
        int atk = _g.S.Heroes.Find(h => h.Id == pb.AttackerHero)?.Owner ?? -1;
        int def = pb.DefenderCaravan >= 0 ? pb.DefenderCaravanOwner : OwnerOfTarget(pb.DefenderHero, pb.DefenderObject);
        // No person on either side: the fight is not played (exe 00b3ab50, InstantCombat).
        if (!IsHuman(atk) && !IsHuman(def)) return (InstantCombat.Resolve(_g, NextSeed()), null);
        if (QuickAllowed(pb))
            return (QuickCombat.Resolve(_g, NextSeed(), _battleAi), null);

        var now = _clock();
        var state = _g.CreatePendingBattle(NextSeed());
        // The combat AI's row follows the game difficulty and which sides are human (as QuickCombat.Resolve does).
        var ai = _battleAi is OriginalBattleAI o ? o.For(_g.S.Difficulty, new[] { IsHuman(atk), IsHuman(def) }, QuickCombat.RuneMoneyValues(_g)) : _battleAi;
        var net = new NetBattle(_g.Core, state, new[] { SideOf(atk), SideOf(def) }, atk, ai, now);
        var rb = new RunningBattle(net, pb, atk, def, _turnStamp, forAi);
        _battles.Add(rb);
        _g.S.Battle = null;
        foreach (var (side, start) in net.Start())
        {
            // The two sides' owners (-1: no player), for the turn bar's icon backgrounds (005630e0: the army's player's colour).
            ((JsonObject)start["start"]!)["owners"] = new JsonArray(atk, def);
            Out(side).Add(start);
        }
        var updates = new List<JsonObject>();
        net.RunAi(updates, now);
        PublishBattle(rb, updates);
        return (null, rb);
    }

    /// <summary>
    /// The battle is over: the participants get the end record, the engine's slot gets the battle back and the
    /// result command is built (CFinishCombat → CCombat slot 55). CCloseCombat (004e0f10) then clears each owner's
    /// combat and, for a battle begun in this turn, credits its turn timer with the duration minus its own acting time.
    /// </summary>
    ResolveBattleCmd CloseBattle(RunningBattle rb)
    {
        var b = rb.Net;
        var now = _clock();
        b.CountActingTime(now);
        var cmd = new ResolveBattleCmd(b.Battle.State.Winner ?? 1, b.Survivors(0), b.Survivors(1), b.AttackerFled)
        { Player = rb.AtkOwner, HeroMana = b.Battle.State.Heroes.Select(h => h.Mana).ToArray(), ResourcesSpent = b.Battle.State.Heroes.SelectMany(h => h.ResourcesSpent).ToArray(), WandCharges = b.Battle.State.Heroes.Select(h => h.Wands.Select(w => w.Charges).ToArray()).ToArray(), EndReason = b.Battle.State.EndReason ?? "",
          AttackerOutcome = TacticsArrangement.Outcome(b.Battle.State, 0), DefenderOutcome = TacticsArrangement.Outcome(b.Battle.State, 1), Kills = b.Battle.State.Kills, WinnerDefeated = b.Battle.State.WinnerDefeated };
        foreach (var side in b.Participants) Out(side).Add(new JsonObject { ["end"] = new JsonObject { ["winner"] = b.Battle.State.Winner } });
        if (rb.Stamp == _turnStamp)
            foreach (var (owner, bs) in new[] { (rb.AtkOwner, 0), (rb.DefOwner, 1) })
                if (owner >= 0) _combatCredit[owner] = _combatCredit.GetValueOrDefault(owner) + (now - b.StartedMs - b.ActingMs[bs]);
        _battles.Remove(rb);
        _g.S.Battle = rb.Pending;
        return cmd;
    }

    void FinishBattle(RunningBattle rb)
    {
        var resolve = CloseBattle(rb);
        if (rb.ForAi && _runner is { WaitingBattle: true } runner)
        {
            runner.ResumeWith(resolve);
            if (runner.Error is { } e) { _runner = null; ForceEndAiTurn(e); }
            else if (!runner.WaitingBattle) _runner = null;
            return;
        }
        // Applied for the attacker, whatever player the engine has current meanwhile.
        int saved = _g.S.CurrentPlayer;
        int idx = _g.S.Players.FindIndex(p => p.Index == rb.AtkOwner);
        if (idx >= 0) _g.S.CurrentPlayer = idx;
        Send(resolve);
        if (_g.S.Battle == null) { Park(rb.AtkOwner); _g.S.CurrentPlayer = saved; }
    }

    void PublishBattle(RunningBattle rb, List<JsonObject> updates)
    {
        if (updates.Count == 0) return;
        foreach (var side in rb.Net.Participants)
            foreach (var u in updates) Out(side).Add((JsonObject)u.DeepClone());
    }

    List<JsonObject> Out(int side)
    {
        if (!_battleOut.TryGetValue(side, out var l)) _battleOut[side] = l = new List<JsonObject>();
        return l;
    }

    /// <summary>Sink wrapper: a computer player's battle against a human becomes interactive.</summary>
    AdvResult? Intercept(AdvCommand cmd)
    {
        if (cmd is not ResolveBattleCmd || _runner == null || !_runner.OnWorker || _g.S.Battle == null) return null;
        var pb = _g.S.Battle;
        if (QuickAllowed(pb) || (!IsHuman(_g.S.Hero(pb.AttackerHero)?.Owner ?? -1) && !IsHuman(pb.DefenderCaravan >= 0 ? pb.DefenderCaravanOwner : OwnerOfTarget(pb.DefenderHero, pb.DefenderObject)))) return null;
        var (quick, rb) = StartBattle(forAi: true);
        if (quick != null) return null; // nobody human involved: let the AI's own result through
        if (rb!.Net.Finished) { CloseBattle(rb); return null; }
        return _runner.WaitForBattle();
    }

    // ------------------------------------------------------------------ timers

    public SessionResult? Tick(long nowMs)
    {
        if (_g == null || _g.S.Finished) return null;
        bool changed = _dirty;
        CaptureHeroes();

        if (_scripts != null)
        {
            _scriptCarryMs += nowMs - _lastTickMs;
            int segs = (int)(_scriptCarryMs / 200);
            if (segs > 0)
            {
                _scriptCarryMs -= segs * 200;
                int before = _scripts.GameEvents.Count, uiBefore = _scripts.World.NextUiId;
                _scripts.Tick(Math.Min(segs, 50));
                if (_scripts.GameEvents.Count > before || _scripts.World.NextUiId != uiBefore) changed = true;
            }
        }
        _lastTickMs = nowMs;
        if (StepGhostEnd()) changed = true;

        if (_set.DynamicBattles > 0)
            foreach (var rb in _battles.ToList())
            {
                if (!_battles.Contains(rb)) continue;
                var updates = new List<JsonObject>();
                if (rb.Net.TimeoutIfDue(_set.DynamicBattles, updates, nowMs))
                {
                    PublishBattle(rb, updates);
                    if (rb.Net.Finished) FinishBattle(rb);
                    Continue();
                    changed = true;
                }
            }

        if (_set.TimeLimitMinutes > 0 && _runner == null && !GhostCountdown)
        {
            if (_simul is { InPhase: true } sim)
            {
                // Each current human runs out on its own time (00998520: vf +0x1c4 == 0 → end turn); one that
                // holds a combat never does (its end flag is cleared instead).
                var due = sim.Humans.Where(p => sim.Playing(p) && Running(p) == null && TimeLeft(p) == 0).ToList();
                if (due.Count > 0) { TimeOutPhase(due); changed = true; }
            }
            else if (IsHuman(_g.Current.Index) && _battles.Count == 0 && TimeLeft(_g.Current.Index) == 0)
            {
                TimeOutTurn();
                changed = true;
            }
        }

        if (!changed) return null;
        return BuildResult(-1);
    }

    /// <summary>The current human ran out of time: pending decisions get defaults, then the turn ends.</summary>
    void TimeOutTurn()
    {
        int me = _g.Current.Index;
        _events.Add((new H5.Adventure.Engine.Message("turn_time_out", "Time is up."), -1));
        AnswerDefaults(me);
        if (GhostEndApplies) { StartGhostEnd(); return; }
        Send(new EndTurnCmd { Player = me });
        Continue();
    }

    // ------------------------------------------------------------------ Ghost Mode end-of-turn countdown

    /// <summary>World +0x180 (the countdown's start, vf 0x9c time) while +0x184 is set; -1 = no countdown.</summary>
    long _ghostEndAt = -1;
    /// <summary>The countdown's length: vf 0x1cc (0098c4d0) returns 5000 − elapsed ms, or 0.</summary>
    public const int GhostEndMs = 5000;
    /// <summary>World vf 0x1c8 (0098c4c0): +0x184, the countdown runs.</summary>
    public bool GhostCountdown => _ghostEndAt >= 0;
    /// <summary>World vf 0x1cc (0098c4d0): the countdown's remaining milliseconds.</summary>
    public int GhostCountdownLeft => GhostCountdown ? (int)Math.Max(0, GhostEndMs - (_clock() - _ghostEndAt)) : 0;
    /// <summary>0098d5c0 at the end of a turn (00998520), taken as: some other player is in ghost mode (state 2).</summary>
    bool GhostEndApplies => _ghosts != null && _simul is not { InPhase: true } && _humanPlayers.Any(p => p != _g.Current.Index && InGhostMode(p));

    /// <summary>0098c510: +0x180 = now, +0x184 = 1. The handover waits for the countdown; ghosts keep their energy meanwhile.</summary>
    void StartGhostEnd()
    {
        _ghostEndAt = _clock();
        _dirty = true;
    }

    /// <summary>00998520 with the countdown running: vf 0x1cc == 0 → +0x184 = 0, then GiveTurnToNextPlayers (00998060).</summary>
    bool StepGhostEnd()
    {
        if (!GhostCountdown || GhostCountdownLeft > 0) return false;
        _ghostEndAt = -1;
        int me = _g.Current.Index;
        Unpark(me);
        Send(new EndTurnCmd { Player = me });
        Continue();
        return true;
    }

    /// <summary>Humans of the simultaneous phase whose time ran out end their turns.</summary>
    void TimeOutPhase(List<int> players)
    {
        var sim = _simul!;
        foreach (var mp in players)
        {
            _events.Add((new H5.Adventure.Engine.Message("turn_time_out", "Time is up."), mp));
            sim.Enter(mp);
            AnswerDefaults(mp);
            sim.EndTurn(mp);
        }
        Continue();
    }

    void AnswerDefaults(int me)
    {
        Unpark(me);
        for (int guard = 0; guard < 20 && _g.S.Choice != null; guard++)
            if (!Send(new AnswerChoiceCmd(false) { Player = me }).Ok) break;
        Park(me);
        foreach (var h in _g.S.Heroes.Where(h => h.Owner == me && h.Alive))
            for (int guard = 0; guard < 40 && h.PendingLevelUps.Count > 0; guard++)
                if (!Send(new ChooseLevelUpCmd(h.Id, 0) { Player = me }).Ok) break;
    }

    // ------------------------------------------------------------------ players leaving

    public NetGameEnded? OnSideLeft(int side)
    {
        if (side < 0 || side >= _sideMapPlayer.Length || _g == null) return null;
        int mp = _sideMapPlayer[side];
        if (!_humanPlayers.Remove(mp)) return null;
        _simul?.Left(mp);
        _events.Add((new H5.Adventure.Engine.Message("player_left", $"{_sideName[side]} left the game; the computer takes over."), -1));
        if (_humanPlayers.Count == 0)
        {
            // Everybody left: a server keeps the game where they stopped, to be resumed later.
            Persist("all players left");
            return new NetGameEnded(null, "all players left");
        }
        // The computer takes over the leaver's side (also in a running battle).
        if (_battles.Find(b => b.Net.BattleSideOf(side) != null) is { } rb)
        {
            var updates = new List<JsonObject>();
            rb.Net.ReleaseSide(side, updates, _clock());
            PublishBattle(rb, updates);
            if (rb.Net.Finished) FinishBattle(rb);
        }
        // A choice it left open is declined, so it does not hold up the engine.
        if (_choices.ContainsKey(mp))
        {
            int saved = _g.S.CurrentPlayer;
            _simul?.Enter(mp);
            AnswerDefaults(mp);
            _choices.Remove(mp);
            _g.S.CurrentPlayer = saved;
        }
        Continue();
        _dirty = true;
        return null;
    }

    // ------------------------------------------------------------------ results

    void CaptureHeroes()
    {
        _heroPos.Clear();
        foreach (var h in _g?.S.Heroes ?? new()) _heroPos[h.Id] = (h.Owner, h.Pos);
    }

    SessionResult BuildResult(int actor)
    {
        RunOrderedSave();
        RunAutosave();
        if (_scripts != null)
        {
            _events.AddRange(_scripts.TakeGameEvents());
            _dialogs.Update(_scripts, _g.S, IsHuman);
            foreach (var se in _scripts.Events.Where(e => e.Kind == "ui_request" && !(e.Data.GetValueOrDefault("kind") is "message_box" or "question_box" or "talk_box")))
                if (se.Data.TryGetValue("resource", out var res) && res.Length > 0)
                    _events.Add((new H5.Adventure.Engine.Message("script_ui", _lm.Files?.ReadText(res) ?? res), -1));
            _scripts.Events.Clear();
        }

        int n = _sideMapPlayer.Length;
        var payloads = new JsonNode[n];
        var hashes = new string[n];
        if (_shownCurrent.Length != n) _shownCurrent = Enumerable.Repeat(-1, n).ToArray();
        var objectTexts = new ViewDocBuilder.ObjectTexts(_g.S);
        var mapEdits = _mapSync?.Delta();
        for (int s = 0; s < n; s++)
        {
            int mp = _sideMapPlayer[s];
            int? viewCurrent = _simul?.ViewCurrentFor(mp);
            var segments = WithOwnSlots(mp, () => _viewBuilders[s].Build(_g.S, _lm.Map, mp, viewCurrent, objectTexts));
            var patch = _viewSenders[s].Update(segments);
            bool resync = _resync.Contains(s);
            if (resync) patch = _viewSenders[s].Snapshot();
            hashes[s] = _viewSenders[s].Hash;

            var evs = new List<AdvEvent>();
            int i = 0;
            while (i < _events.Count)
            {
                int a = _events[i].Actor, j = i;
                while (j < _events.Count && _events[j].Actor == a) j++;
                int from = i, count = j - i;
                evs.AddRange(WithOwnSlots(mp, () => ViewFilter.EventsFor(_events.Skip(from).Take(count).Select(x => x.Event), _g.S, _lm.Map, mp, a, _heroPos)));
                i = j;
            }
            if (_simul != null)
            {
                // Each side is told whose turn it sees: its own while it plays the simultaneous phase.
                int shown = viewCurrent ?? _g.S.CurrentPlayer;
                evs.RemoveAll(e => e is H5.Adventure.Engine.TurnStarted);
                if (shown != _shownCurrent[s] || _g.S.Day != _shownDay)
                    evs.Add(new H5.Adventure.Engine.TurnStarted(_g.S.Players[shown].Index, _g.S.Day));
                _shownCurrent[s] = shown;
            }

            var payload = new JsonObject
            {
                ["events"] = JsonNode.Parse(AdvJson.Serialize(evs)),
                ["view"] = patch,
                ["turn"] = TurnInfo(mp),
            };
            var battle = _battleOut.TryGetValue(s, out var bl) ? bl.Select(x => (JsonNode)x.DeepClone()).ToList() : new List<JsonNode>();
            if (resync && Running(mp) is { } rb && !rb.Net.Finished && rb.Net.BattleSideOf(s) is { } bs)
                battle.Add(new JsonObject
                {
                    ["resync"] = new JsonObject
                    {
                        ["state"] = JsonNode.Parse(rb.Net.Battle.State.Serialize()), ["hash"] = rb.Net.Battle.State.ComputeHash(), ["mySide"] = bs,
                        ["owners"] = new JsonArray(rb.AtkOwner, rb.DefOwner),
                    },
                });
            if (battle.Count > 0) payload["battle"] = new JsonArray(battle.ToArray());
            var chat = new JsonArray();
            foreach (var (from, scope, to, text) in _chat)
            {
                bool deliver = scope switch
                {
                    "team" => _g.S.Players.Find(p => p.Index == _sideMapPlayer[from])?.Team == _g.S.Players.Find(p => p.Index == mp)?.Team,
                    "race" => _g.S.Players.Find(p => p.Index == _sideMapPlayer[from])?.Race == _g.S.Players.Find(p => p.Index == mp)?.Race,
                    "private" => to == s || from == s,
                    _ => true,
                };
                if (deliver) chat.Add(new JsonObject { ["from"] = from, ["name"] = _sideName[from], ["scope"] = scope, ["text"] = text });
            }
            if (chat.Count > 0) payload["chat"] = chat;
            if (_saveNotices.Count > 0) payload["save"] = new JsonArray(_saveNotices.Select(x => (JsonNode)x.DeepClone()).ToArray());
            if (_ghosts != null)
            {
                var gv = _ghosts.ViewFor(mp, _lm.Map, resync);
                // 004fbf80's layer choice: the player's state (vf 0x44) == 2.
                gv["inGhostMode"] = InGhostMode(mp);
                if (GhostCountdown) gv["countdownMs"] = GhostCountdownLeft;
                var (phase, phases) = GhostPhase(mp);
                gv["phase"] = phase;
                gv["phases"] = phases;
                payload["ghosts"] = gv;
            }
            if (_scripts != null && _dialogs.For(mp, _scripts, r => _lm.Files?.ReadText(r)) is { } dialogs) payload["scriptUi"] = dialogs;
            if (resync && _mapSync != null) payload["mapEdits"] = _mapSync.Full();
            else if (mapEdits != null) payload["mapEdits"] = mapEdits.DeepClone();
            if (resync) payload["resync"] = true;
            if (_simul != null && _simul.Notices.Any(x => x.MapPlayer == mp))
                payload["simul"] = new JsonArray(_simul.Notices.Where(x => x.MapPlayer == mp)
                    .Select(x => (JsonNode)new JsonObject { ["approve"] = x.Approve, ["message"] = x.Message }).ToArray());
            payloads[s] = payload;
        }
        _shownDay = _g.S.Day;
        _simul?.Notices.Clear();
        _events.Clear();
        _battleOut.Clear();
        _chat.Clear();
        _saveNotices.Clear();
        _resync.Clear();
        _dirty = false;

        NetGameEnded? ended = null;
        if (_g.S.Finished)
        {
            int? winnerSide = null;
            if (_g.S.WinnerTeam is { } team)
                for (int s = 0; s < n && winnerSide == null; s++)
                    if (_g.S.Players.Find(p => p.Index == _sideMapPlayer[s])?.Team == team) winnerSide = s;
            ended = new NetGameEnded(winnerSide, winnerSide != null ? "victory" : "defeat");
            ForgetAutosave();
        }
        return new SessionResult.AcceptedPerSide(payloads, hashes, ended);
    }

    JsonObject TurnInfo(int mapPlayer)
    {
        var o = new JsonObject { ["player"] = _g.Current.Index, ["day"] = _g.S.Day, ["battle"] = Running(mapPlayer) != null || (_simul is not { InPhase: true } && _battles.Count > 0) };
        if (_simul != null)
            o["simul"] = new JsonObject
            {
                ["active"] = _simul.Active,
                ["phase"] = _simul.InPhase,
                ["waiting"] = new JsonArray(_simul.InPhase ? _simul.Humans.Where(h => !_simul.Playing(h)).Select(h => (JsonNode)h).ToArray() : Array.Empty<JsonNode>()),
                ["pending"] = new JsonArray(_simul.Pending.Select(h => (JsonNode)h).ToArray()),
            };
        if (_set.TimeLimitMinutes > 0 && IsHuman(_g.Current.Index))
            o["msLeft"] = TimeLeft(_simul is { InPhase: true } ? mapPlayer : _g.Current.Index);
        return o;
    }

    /// <summary>
    /// The host drops the game (it ended, or the host shuts down): a computer turn that waits for a battle result
    /// (<see cref="AiRunner"/>) is given up, so its worker thread ends instead of holding the game for good.
    /// </summary>
    public void Dispose()
    {
        _runner?.Abandon();
        _runner = null;
    }

    /// <summary>The worker of a computer turn that is paused for an interactive battle, if any (tests).</summary>
    internal Thread? ParkedAiWorker => _runner is { WaitingBattle: true } r ? r.Worker : null;

    // ------------------------------------------------------------------ computer turns

    /// <summary>
    /// Runs computer players' turns on a worker thread so a turn can pause mid-way when the AI
    /// attacks a human (the human fights the battle; the AI's turn then continues with the real
    /// result). Only one of host thread / worker runs at any time, so execution stays sequential.
    /// </summary>
    sealed class AiRunner(AdventureNetSession s)
    {
        readonly SemaphoreSlim _toMain = new(0), _toWorker = new(0);
        Thread? _thread;
        ResolveBattleCmd? _result;
        public bool WaitingBattle { get; private set; }
        public Exception? Error { get; private set; }
        public bool OnWorker => Thread.CurrentThread == _thread;
        public Thread? Worker => _thread;
        bool _abandoned;

        public void RunUntilHumanOrBattle()
        {
            if (OperatingSystem.IsBrowser())
            {
                // Single-threaded browser build: no worker can pause mid-turn, so the turns run here, on the host
                // thread (OnWorker stays false: a computer player's battle against a human is resolved the way the
                // AI's own command resolves it instead of being fought interactively; GAP in docs/WEB_BUILD.md).
                Work();
                return;
            }
            _thread = new Thread(Work) { IsBackground = true, Name = "H5 adventure AI" };
            _thread.Start();
            _toMain.Wait();
        }

        void Work()
        {
            try
            {
                var g = s._g;
                for (int guard = 0; guard < 64 && !g.S.Finished && !s.IsHuman(g.Current.Index); guard++)
                {
                    int player = g.S.CurrentPlayer, day = g.S.Day;
                    s._ai.PlayTurn(g, s._seed ^ (ulong)(day * 977 + player * 31) ^ ++s._battleSeq);
                    // Make sure the turn passes even if the AI stopped early.
                    if (!g.S.Finished && g.S.CurrentPlayer == player && g.S.Day == day && !s.IsHuman(g.Current.Index))
                    {
                        if (g.S.Battle != null) s.Send(InstantCombat.ResolveUnattended(g, s.NextSeed(), s._battleAi));
                        s.Send(new EndTurnCmd { Player = g.Current.Index });
                    }
                }
            }
            catch (Exception e) { Error = e; }
            WaitingBattle = false;
            if (_thread != null) _toMain.Release();
        }

        /// <summary>Called on the worker from the command sink: blocks until the host finishes the battle.</summary>
        public AdvResult WaitForBattle()
        {
            if (_abandoned) throw new OperationCanceledException("the game was dropped");
            WaitingBattle = true;
            _toMain.Release();
            _toWorker.Wait();
            if (_abandoned) throw new OperationCanceledException("the game was dropped");
            var cmd = _result!;
            _result = null;
            var inner = s._g.ScriptHooks is AdventureScripting sc ? sc.Apply(cmd) : s._g.Apply(cmd);
            return inner;
        }

        /// <summary>Host thread: hands the battle result back to the AI and waits until it pauses again or ends.</summary>
        public void ResumeWith(ResolveBattleCmd result)
        {
            _result = result;
            WaitingBattle = false;
            _toWorker.Release();
            _toMain.Wait();
        }

        /// <summary>
        /// Host thread: the game is dropped while the turn waits for a battle. The worker unwinds out of the AI's turn
        /// (as an error, nothing more is applied) while the host waits, so the two still never run together.
        /// </summary>
        public void Abandon()
        {
            if (_thread == null || !WaitingBattle) return;
            _abandoned = true;
            WaitingBattle = false;
            _toWorker.Release();
            _toMain.Wait();
            _thread.Join();
        }
    }
}
