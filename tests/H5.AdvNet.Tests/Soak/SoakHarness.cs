using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Combat;
using H5.Net;
using H5.Net.Transport;
using H5.Save;
using H5.TestSupport;
using GameEnded = H5.Net.GameEnded;
using Message = H5.Net.Message;

namespace H5.AdvNet.Tests.Soak;

/// <summary>
/// Wraps the real adventure factory so the soak can see the host's sessions. Every accepted result (command or
/// timer tick) is the next GameUpdate sequence number of the room (LobbyServer.Publish), so the wrapper records,
/// under the server lock, what each side's view must be after that update.
///
/// The session itself belongs to the server: its calls run on the server's threads under the server lock, and the
/// soak's own thread never looks into it (a list read while the server adds to it shows a slot that is not written
/// yet). Whatever the soak wants to know is copied by <see cref="RecordingSession"/> during those calls.
/// </summary>
sealed class RecordingFactory(AdventureSessionFactory inner) : IGameSessionFactory, IRoomSettingsValidator, IRoomSetupHandler, ISavedGames
{
    public JsonArray ListSaves(string playerName) => inner.ListSaves(playerName);
    public byte[]? ReadSave(string id) => inner.ReadSave(id);
    public string? DeleteSave(string id, string playerName) => inner.DeleteSave(id, playerName);
    public readonly ConcurrentQueue<RecordingSession> Sessions = new();
    public string Mode => inner.Mode;
    public int MinPlayers => inner.MinPlayers;
    public int MaxPlayers => inner.MaxPlayers;
    public string? ValidatePlayerOptions(JsonObject? options) => inner.ValidatePlayerOptions(options);
    public string? ValidateRoomSettings(JsonObject? settings) => inner.ValidateRoomSettings(settings);
    public IGameSession Create()
    {
        var s = new RecordingSession((AdventureNetSession)inner.Create());
        Sessions.Enqueue(s);
        return s;
    }
    public bool HasSetup(JsonObject? settings) => inner.HasSetup(settings);
    public JsonObject? Created(JsonObject? settings, int hostId, string hostName) => inner.Created(settings, hostId, hostName);
    public (JsonObject? Settings, ErrorMsg? Error) Joining(JsonObject? settings, int playerId, string name, IReadOnlyList<string> inRoom) => inner.Joining(settings, playerId, name, inRoom);
    public JsonObject? Left(JsonObject? settings, int playerId) => inner.Left(settings, playerId);
    public JsonObject? Ready(JsonObject? settings, int playerId, bool ready) => inner.Ready(settings, playerId, ready);
    public bool IsReady(JsonObject? settings, int playerId) => inner.IsReady(settings, playerId);
    public JsonObject? Request(JsonObject? settings, int playerId, int hostId, SetupRequest request) => inner.Request(settings, playerId, hostId, request);
    public string? CanStart(JsonObject? settings) => inner.CanStart(settings);
}

sealed class RecordingSession(AdventureNetSession inner) : IGameSession, ITickableSession, IPersistentSession, IDisposable
{
    public string? Persist(string reason) => inner.Persist(reason);
    public void Dispose() => inner.Dispose();
    int _seq;
    volatile IReadOnlyList<NetBattle> _battles = Array.Empty<NetBattle>();
    /// <summary>The interactive battles that ran after the session's last call: a copy, safe to read from any thread.</summary>
    public IReadOnlyList<NetBattle> Battles => _battles;
    /// <summary>The host's full state hash when the game started (for a resumed game: the loaded state).</summary>
    public string StartHash => Expected[0].State;
    /// <summary>Per update sequence number: each side's canonical view hash, the host's full state hash and its map (objects, blocked tiles).</summary>
    public readonly ConcurrentDictionary<int, (string[] Views, string State, string? Map)> Expected = new();
    public volatile bool DeepCheck = true;
    public volatile string? Failure;

    public IReadOnlyList<JsonNode> Start(IReadOnlyList<RoomPlayer> playersBySide, JsonObject? roomSettings, ulong seed)
    {
        var r = inner.Start(playersBySide, roomSettings, seed);
        _sides = playersBySide.Count;
        Record(0);
        return r;
    }

    int _sides;

    public SessionResult Apply(int side, JsonNode command)
    {
        SessionResult r;
        try { r = inner.Apply(side, command); }
        catch (Exception e) { Failure ??= $"Apply({side}, {command.ToJsonString()}) threw {e}"; throw; }
        if (r is not SessionResult.Rejected) Record(++_seq, mapToo: (string?)command["$t"] == "resync");
        return r;
    }

    public SessionResult? Tick(long nowMs)
    {
        SessionResult? r;
        try { r = inner.Tick(nowMs); }
        catch (Exception e) { Failure ??= $"Tick threw {e}"; throw; }
        if (r != null && r is not SessionResult.Rejected) Record(++_seq);
        return r;
    }

    public GameEnded? OnSideLeft(int side)
    {
        var ended = inner.OnSideLeft(side);
        _battles = inner.Battles;
        return ended;
    }

    int _mapDay = -1;

    /// <summary>
    /// The map (all objects serialised, blocked tiles) is compared at the start, on every new day, every tenth update
    /// and after a resync: comparing it after every update would serialise every object on each side each time.
    /// </summary>
    void Record(int seq, bool mapToo = false)
    {
        _battles = inner.Battles;
        bool map = DeepCheck && (mapToo || seq % 10 == 0 || inner.Game.S.Day != _mapDay);
        _mapDay = inner.Game.S.Day;
        var views = new string[_sides];
        if (DeepCheck)
            for (int s = 0; s < _sides; s++) views[s] = JsonDiff.CanonicalHash(inner.ViewFor(inner.MapPlayerOf(s)));
        Expected[seq] = (views, inner.Game.S.ComputeHash(), map ? MapSync.Fingerprint(inner.Map) : null);
    }
}

/// <summary>One networked player: a NetClient (TCP or WebSocket), its replica and a bot that plays it.</summary>
sealed class SoakClient : IAsyncDisposable
{
    public readonly string Name;
    public readonly int Index;
    public readonly NetClient Net = new() { IdleTimeout = Env.NoIdleTimeout, ConnectTimeout = Patience.Connect };
    public readonly ConcurrentQueue<Message> Log = new();
    public readonly List<Message> Inbox = new();
    public AdventureNetReplica? Replica;
    public SoakBot Bot;
    public IFrameChannel? Channel;
    public int Updates, Resumes, Rejections, LastSeq = -1;
    public long UpdateBytes;
    public readonly List<string> Problems = new();
    public readonly Dictionary<string, int> RejectReasons = new();
    public Func<RecordingSession?> Session = () => null;
    public GameEnded? Ended;
    /// <summary>Network save notices seen in this client's updates ({"ordered"}, {"saved","id"}, {"failed"}).</summary>
    public readonly List<JsonObject> SaveNotices = new();
    readonly bool _webSocket;
    readonly string _host, _fingerprint;
    readonly int _port;
    readonly Uri? _wsUri;

    /// <param name="wsUri">The WebSocket client's URL when it is not ws://host:port/ (e.g. the hosted server's wss:// route).</param>
    public SoakClient(int index, string name, string host, int port, string fingerprint, bool webSocket, int seed, Uri? wsUri = null)
    {
        _wsUri = wsUri;
        Index = index;
        Name = name;
        _host = host;
        _port = port;
        _fingerprint = fingerprint;
        _webSocket = webSocket;
        Bot = new SoakBot(seed);
        Net.MessageReceived += OnMessage;
    }

    public Task ConnectAsync() => Net.ConnectAsync(async ct => Channel = _webSocket
        ? await WebSocketFrameChannel.ConnectAsync(_wsUri ?? new Uri($"ws://{_host}:{_port}/"), Patience.Connect, ct)
        : await TcpFrameChannel.ConnectAsync(_host, _port, Patience.Connect, ct), Name, _fingerprint);

    void OnMessage(Message m)
    {
        switch (m)
        {
            case GameStarted gs:
                Replica = new AdventureNetReplica(Env.Maps, gs);
                Bot.Reset();
                LastSeq = 0;
                Ended = null;
                if (Replica.Desynced) Problems.Add("desync at game start");
                Check(0);
                Inbox.Add(m);
                break;
            case GameUpdate u:
                if (Replica == null) break; // the rest of a game this player left
                if (u.Seq != LastSeq + 1) Problems.Add($"update {u.Seq} after {LastSeq} (gap or repeat)");
                LastSeq = u.Seq;
                Updates++;
                UpdateBytes += u.Events.ToJsonString().Length;
                Replica.Apply(u);
                if (u.Events is JsonObject payload && payload["save"] is JsonArray notices)
                    foreach (var n in notices.OfType<JsonObject>()) SaveNotices.Add((JsonObject)n.DeepClone());
                if (ExpectDesync && Replica.Resyncs > _resyncsBefore) { ExpectDesync = false; Resynced++; }
                if (ExpectDesync) break; // corrupted on purpose: wait for the host's resync
                if (Replica.Desynced) Problems.Add($"replica desynced at update {u.Seq}");
                Check(u.Seq);
                break;
            case CommandRejected rej:
                Rejections++;
                var key = rej.Reason.Length > 60 ? rej.Reason[..60] : rej.Reason;
                RejectReasons[key] = RejectReasons.GetValueOrDefault(key) + 1;
                break;
            case ErrorMsg err when err.Code is "internal": Problems.Add($"server error: {err.Text}"); Inbox.Add(m); break;
            case Resumed: Resumes++; Inbox.Add(m); break;
            case GameEnded ge: Ended = ge; Inbox.Add(m); break;
            default: Inbox.Add(m); break;
        }
    }

    /// <summary>The replica's whole view must equal the host's view of this side at that update (not only the hash).</summary>
    void Check(int seq)
    {
        if (Session() is not { } s || Replica == null) return;
        if (!s.Expected.TryGetValue(seq, out var e) || e.Views[Replica.MySide] is not { } want) return;
        var got = JsonDiff.CanonicalHash(JsonNode.Parse(Replica.View.Serialize()));
        if (got != want) Problems.Add($"view of side {Replica.MySide} differs from the host after update {seq}");
        if (e.Map is { } map && MapSync.Fingerprint(Replica.Map.Map) != map && _mapProblems++ < 3)
            Problems.Add($"map objects / blocked tiles of side {Replica.MySide} differ from the host after update {seq}");
    }

    int _mapProblems, _resyncsBefore;
    /// <summary>The copy was corrupted on purpose and asked the host for a resync; checks wait for the answer.</summary>
    public bool ExpectDesync;
    public int Resynced;

    /// <summary>Corrupts this player's copy (view, a map object, a blocked tile) and asks the host for the whole state again.</summary>
    public void CorruptAndResync()
    {
        if (Replica == null) return;
        var map = Replica.Map.Map;
        var o = map.Objects[map.Objects.Count / 2];
        o.Pos = new Tile(o.Pos.X + 1, o.Pos.Y, o.Pos.Floor);
        o.Name += "-corrupt";
        if (map.Floor(0) is { Blocked.Length: > 0 } f) f.Blocked[f.Blocked.Length / 2] ^= true;
        foreach (var p in Replica.View.Players) p.Purse[H5.Adventure.State.Purse.Gold] += 777;
        Replica.MarkDesynced();
        ExpectDesync = true;
        _resyncsBefore = Replica.Resyncs;
        Net.SendCommand(AdvNetCommands.Resync());
    }

    public ValueTask DisposeAsync() => Net.DisposeAsync();
}

/// <summary>
/// A client-side bot that only uses its replica: fights its battles, answers choices and level-ups, builds and hires
/// in its towns, trades at the market, meets its own heroes and swaps troops and artifacts between them, wanders
/// (into monsters, mines, other players), then ends the turn.
/// </summary>
sealed class SoakBot(int seed)
{
    public readonly int Seed = seed;
    readonly Random _rnd = new(seed);
    readonly GreedyBattleAI _battleAi = new() { MaxCandidates = 6 };
    int _day = -1, _actions;
    public int MaxActionsPerDay = 14;
    public readonly Dictionary<string, int> Sent = new();

    public void Reset() { _day = -1; _actions = 0; }

    void Count(string what) => Sent[what] = Sent.GetValueOrDefault(what) + 1;

    public JsonNode? Decide(AdventureNetReplica r)
    {
        while (r.SimultaneousNotices.TryDequeue(out var n))
            if (n.Approve) { Count("approve"); return AdvNetCommands.SimultaneousApprove(); }
        if (r.Battle is { } b)
        {
            if (!b.IsMyTurn) return null;
            Count("battle");
            return AdvNetCommands.Battle(_battleAi.Decide(b.Battle, b.MySide) with { Side = b.MySide });
        }
        if (!r.IsMyTurn) return null;
        var v = r.View;
        if (v.Day != _day) { _day = v.Day; _actions = 0; }
        if (v.Choice != null) { Count("choice"); return Adv(new AnswerChoiceCmd(_rnd.Next(3) > 0, _rnd.Next(2))); }
        var mine = v.Heroes.Where(h => h.Owner == r.MyPlayer && h.Alive).ToList();
        foreach (var h in mine)
            if (h.PendingLevelUps.Count > 0) { Count("levelup"); return Adv(new ChooseLevelUpCmd(h.Id, _rnd.Next(2))); }
        if (_actions++ >= MaxActionsPerDay) { Count("end"); return Adv(new EndTurnCmd()); }

        var free = mine.Where(h => !h.Garrisoned).ToList();
        var me = v.Players.Find(p => p.Index == r.MyPlayer);
        if (free.Count < 2 && _rnd.Next(3) == 0 && me != null && me.Purse[6] >= 2500
            && v.Towns.Where(t => t.Owner == r.MyPlayer && !v.Heroes.Any(h => h.Alive && h.InTown == t.Object && !h.Garrisoned)).FirstOrDefault() is { } tavernTown)
        { Count("hirehero"); return Adv(new HireHeroCmd(tavernTown.Object, _rnd.Next(2))); }
        switch (_rnd.Next(10))
        {
            case 0 when me != null:
                foreach (var t in v.Towns.Where(t => t.Owner == r.MyPlayer).OrderBy(_ => _rnd.Next()))
                {
                    var b2 = t.MaxLevel.Keys.Where(k => r.Game.BuildCheck(t, k, me.Purse) == BuildDenial.CanBuild).OrderBy(_ => _rnd.Next()).FirstOrDefault();
                    if (b2 != null) { Count("build"); return Adv(new BuildCmd(t.Object, b2)); }
                }
                break;
            case 1:
                if (v.Towns.Where(t => t.Owner == r.MyPlayer).OrderBy(_ => _rnd.Next()).FirstOrDefault() is { } town)
                { Count("hireall"); return Adv(new HireAllCmd(town.Object)); }
                break;
            case 2 when me != null:
                { Count("market"); return Adv(new ExchangeResourcesCmd(_rnd.Next(7), _rnd.Next(7), 1 + _rnd.Next(3))); }
            case 3 or 4 when free.Count >= 2:
            {
                // Hero meeting: walk one hero to another; when they stand side by side, trade troops / artifacts.
                var a = free[_rnd.Next(free.Count)];
                var o = free.Where(x => x != a).OrderBy(x => Dist(a.Pos, x.Pos)).First();
                if (Dist(a.Pos, o.Pos) <= 1 && a.Pos.Floor == o.Pos.Floor)
                {
                    int from = Array.FindIndex(a.Army, s => s != null);
                    if (_rnd.Next(3) == 0 && a.Backpack.Count > 0)
                    { Count("trade-artifact"); return Adv(new MoveArtifactCmd(a.Id, a.Backpack[0], true, o.Id, true)); }
                    if (from >= 0 && a.Army.Count(s => s != null) > 1)
                    {
                        int to = _rnd.Next(7);
                        Count("trade-troops");
                        return _rnd.Next(2) == 0
                            ? Adv(new TransferStackCmd(a.Id, -1, from, o.Id, -1, to, Math.Max(1, a.Army[from]!.Count / 2)))
                            : Adv(new SwapStacksCmd(a.Id, -1, from, o.Id, -1, to));
                    }
                }
                if (a.MovePoints > 100 && r.Game.FindPath(a, o.Pos) is { Count: > 1 }) { Count("meet"); return Adv(new MoveHeroCmd(a.Id, o.Pos)); }
                break;
            }
        }
        if (_rnd.Next(4) == 0)
        {
            // Fight: walk into the nearest neutral stack the view shows.
            foreach (var h in free.Where(h => h.MovePoints > 300).OrderBy(_ => _rnd.Next()))
            {
                var target = r.Map.Map.Objects.Where(o => o.Kind == ObjectKind.Monster && o.Pos.Floor == h.Pos.Floor && Dist(o.Pos, h.Pos) <= 10
                        && !(v.Objects.TryGetValue(o.Index, out var os) && os.Removed))
                    .OrderBy(o => Dist(o.Pos, h.Pos)).FirstOrDefault();
                if (target != null && r.Game.FindPath(h, target.Pos) is { Count: > 1 }) { Count("attack"); return Adv(new MoveHeroCmd(h.Id, target.Pos)); }
            }
        }
        foreach (var h in free.Where(h => h.MovePoints > 150).OrderBy(_ => _rnd.Next()))
            for (int attempt = 0; attempt < 12; attempt++)
            {
                var t = new Tile(h.Pos.X + _rnd.Next(-7, 8), h.Pos.Y + _rnd.Next(-7, 8), h.Pos.Floor);
                var f = r.Map.Map.Floor(t.Floor);
                if (f == null || !f.InBounds(t.X, t.Y) || f.IsBlocked(t.X, t.Y) || t == h.Pos) continue;
                if (r.Game.FindPath(h, t) is { Count: > 0 }) { Count("move"); return Adv(new MoveHeroCmd(h.Id, t)); }
            }
        Count("end");
        _actions = MaxActionsPerDay + 1;
        return Adv(new EndTurnCmd());
    }

    static int Dist(Tile a, Tile b) => a.Floor != b.Floor ? 999 : Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    static JsonNode Adv(AdvCommand c) => AdvNetCommands.Adv(c);
}

/// <summary>What a soak run does.</summary>
sealed record SoakPlan(string Map, int Players, int Days)
{
    public bool Simultaneous { get; init; } = true;
    public bool Pest { get; init; } = true;
    public bool StartAdjacent { get; init; }
    public bool QuickCombat { get; init; }
    public bool Ghost { get; init; }
    /// <summary>MMH55_Utility's ScriptsOnEveryMap: the host runs the scripts on maps without a map script too.</summary>
    public bool Scripts { get; init; }
    public ulong Seed { get; init; } = 1;
    /// <summary>Day on which a client's connection is cut (it reconnects with its resume token), 0 = never.</summary>
    public int DisconnectDay { get; init; } = 2;
    /// <summary>Day on which the first client's copy is corrupted and repaired by an in-place resync. 0 = never.</summary>
    public int DesyncDay { get; init; } = 2;
    /// <summary>Day on which a save is ordered; when written, every player leaves and the game is reloaded from it. 0 = never.</summary>
    public int SaveDay { get; init; } = 3;
    /// <summary>
    /// The save is kept by the server (NetSaveStore: an in-process server gets one over a temporary folder; an external
    /// server must run with --save-dir): ordered through the protocol, fetched with GetSave, listed with ListSaves and
    /// resumed with CreateRoom {"load":id}.
    /// </summary>
    public bool ServerSaves { get; init; }
    /// <summary>
    /// With <see cref="ServerSaves"/>: after the save the server is restarted while the game runs (in-process: the
    /// shutdown snapshot, LobbyServer.PersistSessions, then a new LobbyServer over the same save folder; external: the
    /// command <see cref="RestartCommand"/>, e.g. docker restart, whose SIGTERM makes h5server save the running games);
    /// the players connect again and resume the game from its autosave instead of the ordered save.
    /// </summary>
    public bool Restart { get; init; }
    /// <summary>External server: the command that restarts it (program and arguments separated by spaces, e.g. "ssh server docker restart h5reborn-server").</summary>
    public string? RestartCommand { get; init; }
    /// <summary>Compare each replica's whole view with the host's after every update (slower).</summary>
    public bool DeepCheck { get; init; } = true;
    /// <summary>host:port of a running server (h5server) to play on instead of an in-process one; no saves there.</summary>
    public string? Server { get; init; }
    /// <summary>With <see cref="Server"/>: the WebSocket client (P1) connects to this URL instead (e.g. wss://…/play/ through a proxy).</summary>
    public string? ServerWs { get; init; }
    public override string ToString() => $"{Map} x{Players} {Days}d simul={Simultaneous} pest={Pest}{(Ghost ? " ghost" : "")}{(QuickCombat ? " quick" : "")}{(StartAdjacent ? " adjacent" : "")}{(Scripts ? " scripts" : "")}";
}

/// <summary>
/// Headless multiplayer soak: one LobbyServer on loopback (the dedicated server's code path), 2-4 clients (one over
/// WebSocket), bots playing several days with saves/reloads and a dropped connection; every update is checked against
/// the host. Problems are collected rather than thrown so a run reports all of them.
/// </summary>
sealed class SoakRun : IAsyncDisposable
{
    public readonly SoakPlan Plan;
    public readonly List<string> Problems = new();
    public readonly List<string> ServerLog = new();
    public readonly List<string> Notes = new();
    RecordingFactory _factory;
    LobbyServer? _server;
    readonly string? _saveDir;
    readonly string _host;
    int _port;
    readonly string _fingerprint = "";
    readonly List<SaveArchive> _saves = new();
    SoakClient[] _clients = Array.Empty<SoakClient>();
    RecordingSession? _session;
    public static readonly TimeSpan Stall = TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("H5_SOAK_STALL") is { } st ? int.Parse(st) : 120);
    public int Battles, MaxConcurrentBattles, Reloads, Reconnects, Resyncs;

    public SoakRun(SoakPlan plan)
    {
        Plan = plan;
        if (plan.ServerSaves && plan.Server == null)
            _saveDir = Path.Combine(Path.GetTempPath(), "h5soak-saves-" + Guid.NewGuid().ToString("N")[..8]);
        _factory = NewFactory();
        if (plan.Server is { } external)
        {
            // An already running server (h5server): only the replicas' own hash checks apply, and it cannot store saves.
            var colon = external.LastIndexOf(':');
            (_host, _port) = colon > 0 ? (external[..colon], int.Parse(external[(colon + 1)..])) : (external, ProtocolInfo.DefaultPort);
            _fingerprint = H5.Core.IO.GameInstall.Locate().DataFingerprint();
            return;
        }
        _server = NewServer(0);
        (_host, _port) = ("127.0.0.1", _server.Port);
    }

    /// <summary>This run's host save sink (set while it runs): its sessions get it from the factory.</summary>
    Func<SaveArchive, string?>? _sink;
    RecordingFactory NewFactory() => new(new AdventureSessionFactory(Env.Maps, _saveDir != null ? new NetSaveStore(_saveDir, "") : null) { SaveSink = () => _sink });

    LobbyServer NewServer(int port)
    {
        var server = new LobbyServer(new IGameSessionFactory[] { _factory }, "soak", log: s => { lock (ServerLog) ServerLog.Add(s); }) { IdleTimeout = Env.NoIdleTimeout };
        server.Start(port, IPAddress.Loopback);
        return server;
    }

    JsonObject Settings() => new AdvNetSettings
    {
        Map = Plan.Map, SimultaneousTurns = Plan.Simultaneous, Pest = Plan.Pest, DevStartAdjacent = Plan.StartAdjacent,
        QuickCombat = Plan.QuickCombat, GhostMode = Plan.Ghost, ScriptsOnEveryMap = Plan.Scripts,
    }.ToJson();

    async Task Pump(Func<bool> until, string what, Action? step = null, TimeSpan? limit = null)
    {
        var lastProgress = DateTime.UtcNow;
        var deadline = limit is { } l ? DateTime.UtcNow + l : DateTime.MaxValue;
        int seen = -1;
        while (!until())
        {
            foreach (var c in _clients) c.Net.Poll();
            step?.Invoke();
            int progress = _clients.Sum(c => c.Updates + c.Inbox.Count + c.Rejections);
            if (progress != seen) { seen = progress; lastProgress = DateTime.UtcNow; }
            if (_session?.Failure is { } f) throw new SoakFailure($"host session failed: {f}");
            if (DateTime.UtcNow - lastProgress > Stall || DateTime.UtcNow > deadline)
                throw new SoakFailure($"hang while waiting for {what} (day {_clients.FirstOrDefault()?.Replica?.View.Day}): " + Describe());
            await Task.Delay(1);
        }
    }

    string Describe() => string.Join(" | ", _clients.Select(c =>
        $"{c.Name}: pending={c.Net.PendingCommands} myTurn={c.Replica?.IsMyTurn} battle={(c.Replica?.Battle != null ? (c.Replica.Battle.IsMyTurn ? "mine" : "theirs") : "-")} waiting={c.Replica?.WaitingForPlayers} turn={c.Replica?.Turn?.ToJsonString()} last={string.Join(",", c.Inbox.TakeLast(3).Select(m => m is ErrorMsg e ? $"Error({e.Code}: {e.Text})" : m.GetType().Name))}"));

    public async Task RunAsync()
    {
        // The daily network autosaves go through the same sink; the soak reloads the ordered saves.
        _sink = a => { if (!a.Header.Name.StartsWith("Autosave")) lock (_saves) _saves.Add(a); return null; };
        try
        {
            _clients = Enumerable.Range(0, Plan.Players)
                .Select(i => new SoakClient(i, $"P{i}", _host, _port, _fingerprint, webSocket: i == 1, seed: (int)Plan.Seed * 31 + i,
                    wsUri: i == 1 && Plan.ServerWs != null ? new Uri(Plan.ServerWs) : null)).ToArray();
            await ConnectAll();
            await Pump(() => _clients.All(c => c.Net.Connected), "connections");
            await StartRoom(Settings());

            bool disconnected = false, saved = false, corrupted = false;
            int targetDay = Plan.Days + 1;
            while (Day() < targetDay)
            {
                await Pump(() => Day() >= targetDay || (!corrupted && Plan.DesyncDay > 0 && Day() >= Plan.DesyncDay) || (!disconnected && Plan.DisconnectDay > 0 && Day() >= Plan.DisconnectDay)
                    || (!saved && Plan.SaveDay > 0 && CanSave && Day() >= Plan.SaveDay) || _clients.Any(c => c.Ended != null), "play", Step);
                if (_clients.Any(c => c.Ended != null)) { Notes.Add($"game ended on day {Day()}: {_clients.First(c => c.Ended != null).Ended}"); break; }
                if (!corrupted && Plan.DesyncDay > 0 && Day() >= Plan.DesyncDay)
                {
                    corrupted = true;
                    await Resync(_clients[0]);
                }
                if (!disconnected && Plan.DisconnectDay > 0 && Day() >= Plan.DisconnectDay)
                {
                    disconnected = true;
                    await CutConnection(_clients[^1]);
                }
                if (!saved && Plan.SaveDay > 0 && CanSave && Day() >= Plan.SaveDay)
                {
                    saved = true;
                    if (Plan.ServerSaves) await ServerSaveAndReload();
                    else await SaveAndReload();
                }
            }
        }
        finally { _sink = null; }
        foreach (var c in _clients) Problems.AddRange(c.Problems.Select(p => $"{c.Name}: {p}"));
        lock (ServerLog)
            Problems.AddRange(ServerLog.Where(l => l.Contains("error handling") || l.Contains("tick failed") || l.Contains("failed to start")).Select(l => "server: " + l));
    }

    /// <summary>
    /// Connects every client, trying again for two minutes: a server that is restarting, or a connect attempt (8 s) that
    /// times out while the test process is busy starting the other test classes, is not a failure of the game.
    /// </summary>
    async Task ConnectAll()
    {
        var deadline = DateTime.UtcNow.AddSeconds(120);
        foreach (var c in _clients)
            while (true)
            {
                try { await c.ConnectAsync(); break; }
                catch (Exception) when (DateTime.UtcNow < deadline) { await Task.Delay(2000); }
            }
    }

    bool CanSave => Plan.ServerSaves || _server != null;

    int Day() => _clients.Where(c => c.Replica != null).Select(c => c.Replica!.View.Day).DefaultIfEmpty(0).Min();

    /// <summary>Every client whose turn it is (or whose battle move it is) sends one command if it has none in flight.</summary>
    void Step()
    {
        var running = _session?.Battles ?? Array.Empty<NetBattle>();
        if (running.Count > MaxConcurrentBattles) MaxConcurrentBattles = running.Count;
        foreach (var b in running) if (_seenBattles.Add(b)) Battles++;
        foreach (var c in _clients)
        {
            if (c.Replica == null || c.Net.PendingCommands > 0 || !c.Net.Connected) continue;
            if (c.Bot.Decide(c.Replica) is { } cmd) c.Net.SendCommand(cmd);
        }
    }

    int _room;
    readonly HashSet<NetBattle> _seenBattles = new(ReferenceEqualityComparer.Instance);

    async Task StartRoom(JsonObject settings)
    {
        foreach (var c in _clients) c.Inbox.Clear();
        var host = _clients[0];
        host.Net.Send(new CreateRoom("soak", "adventure", Plan.Players, null, settings));
        await Pump(() => host.Inbox.OfType<RoomState>().Any(r => r.RoomId > _room) || host.Inbox.OfType<ErrorMsg>().Any(), "room");
        if (host.Inbox.OfType<ErrorMsg>().FirstOrDefault() is { } err) throw new SoakFailure($"room refused: {err.Text}");
        int room = _room = host.Inbox.OfType<RoomState>().First(r => r.RoomId > _room).RoomId;
        foreach (var c in _clients.Skip(1)) { c.Net.Send(new JoinRoom(room, null)); c.Net.Send(new SetReady(true)); }
        await Pump(() => host.Inbox.OfType<RoomState>().Any(r => r.RoomId == room && r.Players.Count == Plan.Players && r.Players.Skip(1).All(p => p.Ready)), "players ready");
        int before = _factory.Sessions.Count;
        host.Net.Send(new StartGame());
        await Pump(() => _clients.All(c => c.Inbox.OfType<GameStarted>().Any()) || host.Inbox.OfType<ErrorMsg>().Any(), "game start");
        if (host.Inbox.OfType<ErrorMsg>().LastOrDefault() is { } err2 && !_clients.All(c => c.Inbox.OfType<GameStarted>().Any()))
            throw new SoakFailure($"start refused: {err2.Text}");
        _session = _factory.Sessions.Skip(before).LastOrDefault();
        if (_session != null) _session.DeepCheck = Plan.DeepCheck;
        foreach (var c in _clients) c.Session = () => _factory.Sessions.LastOrDefault();
    }

    /// <summary>Corrupts a client's copy; it asks the host for a resync and must match the host again afterwards.</summary>
    async Task Resync(SoakClient c)
    {
        // No bot steps meanwhile: they would keep a command in flight.
        await Pump(() => c.Net.PendingCommands == 0, $"{c.Name} idle before corrupting it");
        Notes.Add($"day {Day()}: corrupting {c.Name}'s copy at update {c.LastSeq}");
        c.CorruptAndResync();
        await Pump(() => !c.ExpectDesync, $"{c.Name}'s resync", Step, Stall);
        if (c.Replica!.Desynced) Problems.Add($"{c.Name}: still desynced after the resync");
        Resyncs++;
    }

    /// <summary>Cuts a client's transport mid-game; NetClient redials with its resume token and the host replays what it missed.</summary>
    async Task CutConnection(SoakClient c)
    {
        int resumes = c.Resumes;
        Notes.Add($"day {Day()}: cutting {c.Name}'s connection at update {c.LastSeq}");
        await c.Channel!.DisposeAsync();
        await Pump(() => c.Resumes > resumes && c.Net.Connected, $"{c.Name} to resume", Step);
        Reconnects++;
    }

    /// <summary>Orders a save, waits until it is written, makes every player leave and reloads the game from it.</summary>
    async Task SaveAndReload()
    {
        int count;
        lock (_saves) count = _saves.Count;
        int day = Day();
        await Pump(() => _clients[0].Net.PendingCommands == 0, "idle before saving");
        _clients[0].Net.SendCommand(new JsonObject { ["$t"] = "save", ["name"] = $"soak day {day}" });
        await Pump(() => { lock (_saves) return _saves.Count > count; }, "the ordered save", Step);
        SaveArchive archive;
        lock (_saves) archive = _saves[^1];
        var net = NetSave.FromArchive(SaveArchive.FromBytes(archive.ToBytes()));
        Notes.Add($"day {Day()}: saved '{archive.Header.Name}' (day {archive.Header.Day})");

        // Everybody leaves (the game ends when the last human goes), then the host creates a room from the save.
        foreach (var c in _clients) c.Net.Send(new LeaveRoom());
        await Pump(() => _clients.All(c => c.Inbox.OfType<RoomState>().Any() || c.Ended != null) , "leaving");
        foreach (var c in _clients) { c.Replica = null; c.Ended = null; }
        var id = NetSaveLoads.Register(net);
        try
        {
            await StartRoom(NetSaveLoads.RoomSettings(net, id));
            if (_session!.StartHash != archive.Header.StateHash)
                Problems.Add($"reloaded state differs from the save '{archive.Header.Name}'");
            Reloads++;
        }
        finally { NetSaveLoads.Forget(id); }
    }

    /// <summary>
    /// The dedicated server's saves (docs/MULTIPLAYER.md "Saving network games"): a player orders a save, the notice
    /// carries the server's id, another player fetches the file (GetSave), everybody leaves (the server keeps an
    /// autosave of the left game), the server optionally restarts, the players list the saves and the first one creates
    /// a room from the save; the resumed game must be the saved one (the setup's "loaded" hash = the file's).
    /// </summary>
    async Task ServerSaveAndReload()
    {
        int day = Day();
        await Pump(() => _clients[0].Net.PendingCommands == 0, "idle before saving");
        int before = _clients[0].SaveNotices.Count;
        _clients[0].Net.SendCommand(new JsonObject { ["$t"] = "save", ["name"] = $"soak day {day}" });
        JsonObject? notice = null;
        await Pump(() => (notice = _clients[0].SaveNotices.Skip(before).FirstOrDefault(n => n["saved"] != null || n["failed"] != null)) != null, "the ordered save", Step);
        if (notice!["failed"] != null) throw new SoakFailure($"the server could not save: {notice["error"]}");
        var id = (string?)notice["id"] ?? throw new SoakFailure("the saved notice has no server save id");
        if (!_clients.All(c => c.SaveNotices.Any(n => (string?)n["id"] == id))) Problems.Add("not every player heard of the save");

        // Every player may keep a copy (CMPSaveWorldCmd runs on every machine in the exe).
        var fetcher = _clients[^1];
        fetcher.Net.Send(new GetSave("adventure", id));
        await Pump(() => fetcher.Inbox.OfType<SaveData>().Any(d => d.Id == id), "the save file", Step);
        var data = fetcher.Inbox.OfType<SaveData>().First(d => d.Id == id);
        if (data.Data == null) throw new SoakFailure($"GetSave refused: {data.Error}");
        var archive = SaveArchive.FromBytes(Convert.FromBase64String(data.Data));
        var net = NetSave.FromArchive(archive);
        Notes.Add($"day {Day()}: server saved '{archive.Header.Name}' as {id} (day {archive.Header.Day}, {data.Data.Length * 3 / 4 / 1024} KB, humans {string.Join(",", net.Humans.Select(h => h.Name))})");

        if (!Plan.Restart)
        {
            foreach (var c in _clients) c.Net.Send(new LeaveRoom());
            await Pump(() => _clients.All(c => c.Inbox.OfType<RoomState>().Any() || c.Ended != null), "leaving");
        }
        foreach (var c in _clients) { c.Replica = null; c.Ended = null; }

        if (Plan.Restart)
        {
            foreach (var c in _clients) await c.DisposeAsync();
            if (_server != null)
            {
                Notes.Add($"shutdown snapshot: {_server.PersistSessions("server shutdown")} game(s)");
                await _server.DisposeAsync();
                _factory = NewFactory();   // a fresh store: the index is rebuilt from the folder, as at a server start
                // A free port again: the old one may have gone to a server of a test running next to this one.
                _server = NewServer(0);
                _port = _server.Port;
            }
            else if (Plan.RestartCommand != null) await RunRestart(Plan.RestartCommand);
            Notes.Add("server restarted");
            _clients = _clients.Select(c => new SoakClient(c.Index, c.Name, _host, _port, _fingerprint, webSocket: c.Index == 1, seed: (int)Plan.Seed * 31 + c.Index + 7,
                wsUri: c.Index == 1 && Plan.ServerWs != null ? new Uri(Plan.ServerWs) : null)).ToArray();
            await ConnectAll();
            await Pump(() => _clients.All(c => c.Net.Connected), "connections after the restart");
            _room = 0;
        }

        var host = _clients[0];
        host.Inbox.Clear();
        host.Net.Send(new ListSaves("adventure"));
        await Pump(() => host.Inbox.OfType<SaveList>().Any(), "the save list");
        var list = host.Inbox.OfType<SaveList>().First().Saves;
        var entry = list.OfType<JsonObject>().FirstOrDefault(e => (string?)e["id"] == id);
        if (entry == null) throw new SoakFailure($"the save {id} is not in the server's list ({list.Count} saves)");
        if ((bool?)entry["mine"] != true) Problems.Add("the save list does not mark the player's own save");
        if ((string?)entry["hash"] != archive.Header.StateHash) Problems.Add("the listed save's hash is not the file's");
        // The game's own autosave (left by everybody, or saved at the shutdown): at least as far as the ordered save.
        var auto = list.OfType<JsonObject>().FirstOrDefault(e => (string?)e["id"] == $"auto-{net.GameId}");
        if (auto == null || (int?)auto["day"] < archive.Header.Day) Problems.Add($"the server kept no autosave of the game ({auto?["day"]})");
        Notes.Add($"save list: {list.Count} saves, {list.OfType<JsonObject>().Count(e => (bool?)e["auto"] == true)} autosaves; this game's autosave day {auto?["day"]}");

        // After a restart the running game resumes from its autosave; else from the ordered save.
        var resume = Plan.Restart && auto != null ? auto : entry;
        var want = (string?)resume["hash"];
        await StartRoom(new JsonObject { ["load"] = (string?)resume["id"] });
        var started = _clients.Select(c => c.Inbox.OfType<GameStarted>().Last()).ToList();
        foreach (var gs in started)
            if ((string?)gs.Setup["loaded"]?["hash"] != want)
                Problems.Add($"side {gs.YourSide}: the resumed game ({gs.Setup["loaded"]?["hash"]}) is not the saved one ({want})");
        if (_session != null && _session.StartHash != want)
            Problems.Add($"reloaded state differs from the save {resume["id"]}");
        Notes.Add($"resumed {resume["id"]} (day {resume["day"]}) on day {Day()}, state {want}");
        Reloads++;
    }

    static async Task RunRestart(string command)
    {
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var psi = new System.Diagnostics.ProcessStartInfo(parts[0], parts.Skip(1)) { RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = System.Diagnostics.Process.Start(psi) ?? throw new SoakFailure("cannot run the restart command");
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new SoakFailure($"restart command failed ({p.ExitCode}): {await p.StandardError.ReadToEndAsync()}");
        await Task.Delay(3000);
    }

    public string Report()
    {
        var bots = _clients.Select(c => $"{c.Name}: {c.Updates} updates ({c.UpdateBytes / 1024} KB), {c.Rejections} rejected, sent {string.Join(" ", c.Bot.Sent.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}");
        return $"{Plan}: day {Day()}, battles {Battles} (max concurrent {MaxConcurrentBattles}), reloads {Reloads}, reconnects {Reconnects}, resyncs {Resyncs}\n  "
            + string.Join("\n  ", bots.Concat(Notes));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _clients) await c.DisposeAsync();
        if (_server != null) await _server.DisposeAsync();
        if (_saveDir != null) try { Directory.Delete(_saveDir, true); } catch (IOException) { }
    }
}

sealed class SoakFailure(string message) : Exception(message);
