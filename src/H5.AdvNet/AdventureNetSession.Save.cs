using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Net;
using H5.Save;
using H5.Scripting.Runtime;

namespace H5.AdvNet;

/// <summary>A human slot of a network save: the map player and the name of whoever played it.</summary>
public sealed class NetSaveSlot
{
    public int MapPlayer { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>
/// Host-side save of a network adventure game (the exe's CSaveScreen&lt;SLanSaveHeaderInfo&gt; / CICSave): the full
/// rules state, the map scripts, the room settings, the human slots and the simultaneous-turns state. Every
/// player's view is derived from the full state (fog and ownership live in AdvState), so no per-client data is kept.
/// </summary>
public sealed class NetSave
{
    public const string Part = "netgame.json";
    /// <summary>The .h5m of a user map game, so a server that got the map with the room can resume it after a restart.</summary>
    public const string UserMapPart = "usermap.h5m";

    /// <summary>The game this save continues (the server's autosave slot follows it across reloads).</summary>
    public string? GameId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public byte[]? UserMap { get; set; }

    public JsonObject Settings { get; set; } = new();
    public string State { get; set; } = "";
    public string? Scripts { get; set; }
    public ulong Seed { get; set; }
    public ulong BattleSeq { get; set; }
    public List<NetSaveSlot> Humans { get; set; } = new();
    public JsonObject? Simul { get; set; }
    /// <summary>The Ghost Mode state (<see cref="GhostMode.Snapshot"/>; the exe saves its ghosts with the world).</summary>
    public JsonObject? Ghosts { get; set; }

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    internal static JsonSerializerOptions JsonOptions => Json;

    public SaveArchive ToArchive(string name, H5.Adventure.Engine.Adventure game, string mapDisplayName, string fingerprint)
    {
        var s = game.S;
        var set = AdvNetSettings.From(Settings);
        var save = new SaveArchive
        {
            Header = new SaveHeader
            {
                Name = name, Kind = SaveKind.Multiplayer, SavedUtc = DateTime.UtcNow, DataFingerprint = fingerprint,
                Map = set.Rmg != null
                    ? new MapSpec { Kind = "rmg", Id = game.Map.Id, Generator = new AdvNetSettings { Rmg = set.Rmg }.ToJson() }
                    : new MapSpec { Kind = "file", Id = set.Map ?? game.Map.Id, Source = game.Map.Source, IsUserMap = (set.Map ?? "").StartsWith("user:") },
                MapName = mapDisplayName, MapDescription = game.Map.Description, MapSize = AdventureSave.MapSizeClass(game.Map),
                Players = s.Players.Count, Difficulty = s.Difficulty, Day = s.Day, StateHash = s.ComputeHash(),
            },
        };
        save.SetText(AdventureSave.AdventurePart, State);
        save.SetText(Part, JsonSerializer.Serialize(this, Json));
        if (UserMap != null) save.Parts[UserMapPart] = UserMap;
        return save;
    }

    public static NetSave FromArchive(SaveArchive save)
    {
        var json = save.GetText(Part) ?? throw new SaveCorruptException("not a network game save");
        var n = JsonSerializer.Deserialize<NetSave>(json, Json) ?? throw new SaveCorruptException("damaged network game save");
        n.State = save.GetText(AdventureSave.AdventurePart) ?? throw new SaveCorruptException("save holds no adventure state");
        n.UserMap = save.Parts.GetValueOrDefault(UserMapPart);
        AdventureSave.ReadState(save.Header, n.State);
        return n;
    }
}

/// <summary>Network saves the host has chosen to reload, by the id carried in the room settings (AdvNetSettings.Load).</summary>
public static class NetSaveLoads
{
    static readonly ConcurrentDictionary<string, NetSave> _loads = new();

    public static string Register(NetSave save)
    {
        var id = Guid.NewGuid().ToString("N");
        _loads[id] = save;
        return id;
    }

    /// <summary>
    /// Saves a dedicated server keeps (<see cref="NetSaveStore"/>) are not registered: a room's <c>load</c> is
    /// "server:&lt;save id&gt;" and the save is read from the store when the game starts.
    /// </summary>
    public const string ServerPrefix = "server:";

    public static NetSave? Get(string id) => _loads.TryGetValue(id, out var s) ? s : null;
    public static void Forget(string id) => _loads.TryRemove(id, out _);

    /// <summary>
    /// The room settings for reloading a save: its own settings plus the load id and the saved human slots
    /// (CMultiplayerHostLoadLogic 00754350: saved humans wait for players, computers and closed slots stay).
    /// </summary>
    public static JsonObject RoomSettings(NetSave save, string id)
    {
        var s = AdvNetSettings.From(save.Settings);
        s.Load = id;
        // A reload fills the wait screen from the saved slots (00754350), not from new setup rows.
        s.NetSetup = false;
        s.Setup = null;
        s.LoadSlots = save.Humans.Select(h => new NetSaveSlot { MapPlayer = h.MapPlayer, Name = h.Name }).ToList();
        return s.ToJson();
    }
}

public sealed partial class AdventureNetSession
{
    /// <summary>
    /// Where the host stores this game's network saves (its profile's save folder; the factory hands it over).
    /// Returns an error or null. A dedicated server without one refuses save orders.
    /// </summary>
    public Func<SaveArchive, string?>? SaveSink { get; init; }
    /// <summary>The data fingerprint written into network saves (set by the game).</summary>
    public static string Fingerprint = "";

    /// <summary>
    /// A dedicated server's save store (set by the factory): ordered saves go there (their id is in the "saved" notice,
    /// so the players can fetch a copy with GetSave), and the game keeps a rolling autosave in it for restarts.
    /// </summary>
    public NetSaveStore? Store { get; set; }
    /// <summary>This game across save / reload (the store's autosave slot).</summary>
    string _gameId = "";
    /// <summary>Map players that were human when the game (or its reload) started: an autosave keeps their seats for them.</summary>
    HashSet<int> _startHumans = new();
    int _autosavedDay = -1;
    string? _fingerprint;

    (string Name, int Side, int Day)? _saveOrder;
    readonly List<JsonObject> _saveNotices = new();

    /// <summary>
    /// {"$t":"save","name":…}: a player orders a save. Everybody is told at once (CAnnounceSaveGameOrderedCmd 00429300 →
    /// ID_SAVEGAMEORDERED_EVENTMESSAGE "Save was ordered and will be done when every player will end the turn."); the
    /// save is written when the turn has passed (<see cref="RunOrderedSave"/>).
    /// </summary>
    string? OrderSave(int side, string? name)
    {
        if (SaveSink == null && Store == null) return "this host cannot store saves";
        if (string.IsNullOrWhiteSpace(name)) return "no save name";
        if (_saveOrder != null) return "a save is already ordered";
        _saveOrder = (name.Trim().Length > 64 ? name.Trim()[..64] : name.Trim(), side, _g.S.Day);
        _saveNotices.Add(new JsonObject { ["ordered"] = _saveOrder.Value.Name, ["by"] = _sideName[side] });
        _dirty = true;
        return null;
    }

    /// <summary>
    /// Writes an ordered save once every player has ended the turn: the day has advanced, the computer players are
    /// done and no battle or choice is open. The exact point inside the exe's turn change is not traced.
    /// </summary>
    void RunOrderedSave()
    {
        if (_saveOrder is not { } order || _g.S.Day <= order.Day || !Quiescent(IsHuman)) return;
        _saveOrder = null;
        string? error = null, id = null;
        try
        {
            var archive = Capture().ToArchive(order.Name, _g, _lm.Map.Name, SaveFingerprint);
            if (Store != null) id = Store.Save(archive);
            else error = SaveSink?.Invoke(archive);
        }
        catch (Exception e) { error = e.Message; }
        var notice = error == null ? new JsonObject { ["saved"] = order.Name } : new JsonObject { ["failed"] = order.Name, ["error"] = error };
        if (id != null) notice["id"] = id;
        _saveNotices.Add(notice);
    }

    string SaveFingerprint => Store != null ? _fingerprint ??= Store.Fingerprint : Fingerprint;

    /// <summary>No battle, choice or computer turn is under way and one of <paramref name="human"/>'s players is to move.</summary>
    bool Quiescent(Func<int, bool> human) =>
        _runner == null && _battles.Count == 0 && _g.S.Battle == null && _g.S.Choice == null && _choices.Count == 0
        && human(_g.Current.Index) && !_g.S.Finished;

    /// <summary>The name of the network autosave number 1..3 (the game sets UI/Common/autosavename.txt "Autosave &lt;value=id&gt;").</summary>
    public static Func<int, string> AutosaveName = n => $"Autosave {n}";
    /// <summary>The network autosaves of this game so far (the rotating number is 1 + count % 3).</summary>
    int _autosaves;

    /// <summary>
    /// The daily autosave, once per day at the first quiet moment (no battle / choice / computer turn).
    /// Exe: the network branch of CSavesCreator vf 0x1c (007f9e10) picks the rotating name "Autosave 1..3" (a free one,
    /// else the oldest) and sends a CMPSaveWorldCmd with the autosave flag (008236d0 with DL = 1, 007fa0e2) through the
    /// command queue: no CAnnounceSaveGameOrderedCmd ("save was ordered") as for a player's save, and every machine
    /// writes it under exactly that name (008249b0 with the flag: no "_N"), i.e. overwriting its older autosave of
    /// that name; 008256a0 then shows ID_SAVE_COMPLETE as for any save. Here the host issues it (the players' clients
    /// do not order autosaves): with the room's autosave option the players get {"saved":name,"auto":n} (+ "id" on a
    /// dedicated server, to fetch their copy) and a player's own host writes it through <see cref="SaveSink"/>.
    /// A dedicated server also keeps its rolling recovery slot (auto-&lt;gameId&gt;) whatever the option.
    /// </summary>
    void RunAutosave()
    {
        if ((Store == null && (SaveSink == null || !_set.Autosave)) || _g.S.Day <= _autosavedDay || !Quiescent(IsHuman)) return;
        _autosavedDay = _g.S.Day;
        int n = _autosaves++ % 3 + 1;
        var name = AutosaveName(n);
        string? id = null, error = null;
        if (Store != null) { id = WriteAutosave(name); if (id == null) error = "the server could not write the autosave"; }
        else
        {
            try { error = SaveSink!.Invoke(Capture().ToArchive(name, _g, _lm.Map.Name, SaveFingerprint)); }
            catch (Exception e) { error = e.Message; }
        }
        if (!_set.Autosave) return;
        var notice = error == null ? new JsonObject { ["saved"] = name, ["auto"] = n } : new JsonObject { ["failed"] = name, ["auto"] = n, ["error"] = error };
        if (id != null && error == null) notice["id"] = id;
        _saveNotices.Add(notice);
    }

    string? WriteAutosave(string name = "Autosave")
    {
        try { return Store!.Autosave(_gameId, Capture(_startHumans).ToArchive(name, _g, _lm.Map.Name, SaveFingerprint)); }
        catch (Exception e) { _events.Add((new H5.Adventure.Engine.Message("save_failed", $"Autosave failed: {e.Message}"), -1)); return null; }
    }

    /// <summary>Server shutdown (LobbyServer.PersistSessions): the autosave is brought up to the current moment if it can be resumed from here.</summary>
    public string? Persist(string reason)
    {
        if (Store == null || _g == null || _g.S.Finished || !Quiescent(_startHumans.Contains)) return null;
        return WriteAutosave() is { } id ? $"{reason}: game saved as {id} (day {_g.S.Day})" : null;
    }

    /// <summary>The game is over: the server's autosave of it goes.</summary>
    void ForgetAutosave()
    {
        if (Store != null && _gameId.Length > 0) Store.Forget(_gameId);
    }

    /// <summary>The host's snapshot of the running game.</summary>
    public NetSave Capture() => Capture(_humanPlayers);

    NetSave Capture(IEnumerable<int> humans) => new()
    {
        Settings = _set.ToJson(),
        State = _g.S.Serialize(),
        Scripts = _scripts?.Save(),
        Seed = _seed,
        BattleSeq = _battleSeq,
        Humans = humans.OrderBy(x => x)
            .Select(mp => new NetSaveSlot { MapPlayer = mp, Name = Array.IndexOf(_sideMapPlayer, mp) is var s and >= 0 ? _sideName[s] : "" }).ToList(),
        Simul = _simul?.Snapshot(),
        Ghosts = _ghosts?.Snapshot(_clock()),
        GameId = _gameId,
        UserMap = _lm.UserMapBytes != null && (_set.Map ?? "").StartsWith("user:", StringComparison.OrdinalIgnoreCase) ? _lm.UserMapBytes : null,
    };

    /// <summary>
    /// Resumes a saved game (CMultiplayerHostLoadLogic): every saved human slot must be taken by a player of the room
    /// (00754770); a player keeps the slot chosen in the wait screen if it is a saved human slot, else takes the slot
    /// saved under its name, else the first free one. Computer players stay computers.
    /// </summary>
    IReadOnlyList<JsonNode> StartLoaded(IReadOnlyList<RoomPlayer> playersBySide, ulong seed)
    {
        NetSave? save;
        if (_set.Load!.StartsWith(NetSaveLoads.ServerPrefix, StringComparison.Ordinal))
        {
            try { save = Store?.Load(_set.Load[NetSaveLoads.ServerPrefix.Length..]); }
            catch (SaveCorruptException e) { throw new InvalidOperationException($"The saved game is damaged: {e.Message}"); }
        }
        else save = NetSaveLoads.Get(_set.Load);
        if (save == null) throw new InvalidOperationException("The saved game is no longer available on the host.");
        var saved = save.Humans.Select(h => h.MapPlayer).ToList();
        if (playersBySide.Count != saved.Count)
            throw new InvalidOperationException($"This saved game needs {saved.Count} players (one for each saved human player).");
        _set = AdvNetSettings.From(save.Settings);
        // A user map game: the map travels in the save (a dedicated server may have been restarted since).
        if (save.UserMap != null && (_set.Map ?? "").StartsWith("user:", StringComparison.OrdinalIgnoreCase))
            _set.UserMapHash = _src.AddUpload(save.UserMap);
        _seed = save.Seed;
        _battleSeq = save.BattleSeq;
        _lm = _src.Load(_set);
        _mapHash = MapHash.Of(_lm.Map);
        _mapSync = new MapSyncSender(_lm.Map);
        var state = AdvStateCompat.Read(save.State, null);
        _g = new H5.Adventure.Engine.Adventure(_lm.Db, _lm.Map, state) { GhostMode = _set.GhostMode };

        _sideMapPlayer = Enumerable.Repeat(-1, playersBySide.Count).ToArray();
        _sideName = playersBySide.Select(p => p.Name).ToArray();
        var free = saved.ToList();
        var opts = playersBySide.Select(p => AdvPlayerOptions.From(p.Options)).ToList();
        for (int s = 0; s < playersBySide.Count; s++)
            if (free.Remove(opts[s].MapPlayer)) _sideMapPlayer[s] = opts[s].MapPlayer;
        for (int s = 0; s < playersBySide.Count; s++)
            if (_sideMapPlayer[s] < 0 && save.Humans.FirstOrDefault(h => free.Contains(h.MapPlayer) && h.Name.Equals(_sideName[s], StringComparison.OrdinalIgnoreCase)) is { } byName)
            { _sideMapPlayer[s] = byName.MapPlayer; free.Remove(byName.MapPlayer); }
        for (int s = 0; s < playersBySide.Count; s++)
            if (_sideMapPlayer[s] < 0) { _sideMapPlayer[s] = free[0]; free.RemoveAt(0); }
        foreach (var mp in saved) _humanPlayers.Add(mp);
        foreach (var p in _g.S.Players) p.Human = _humanPlayers.Contains(p.Index);

        // The saved game ran map scripts: the same host comes back (configured as in a new network game: multiplayer,
        // ghost-mode query, the host's MMH55 options), restored instead of started.
        if (_lm.Files != null && save.Scripts != null)
        {
            try
            {
                _scripts = CreateScripts();
                _scripts.Load(save.Scripts);
            }
            catch (Exception) { _scripts = null; }
        }
        return Begin(Array.Empty<AdvEvent>(), save);
    }
}
