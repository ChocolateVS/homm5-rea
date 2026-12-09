using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Combat;
using H5.Net;
using H5.Net.Transport;
using H5.Save;
using GameEnded = H5.Net.GameEnded;
using Message = H5.Net.Message;

namespace H5.AdvNet.Tests.Soak;

/// <summary>
/// Wraps the real adventure factory so the soak can see the host's sessions. Every accepted result (command or
/// timer tick) is the next GameUpdate sequence number of the room (LobbyServer.Publish), so the wrapper records,
/// under the server lock, what each side's view must be after that update.
/// </summary>
sealed class RecordingFactory(AdventureSessionFactory inner) : IGameSessionFactory, IRoomSettingsValidator, IRoomSetupHandler
{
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

sealed class RecordingSession(AdventureNetSession inner) : IGameSession, ITickableSession
{
    public AdventureNetSession Inner => inner;
    int _seq;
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

    public GameEnded? OnSideLeft(int side) => inner.OnSideLeft(side);

    int _mapDay = -1;

    /// <summary>
    /// The map (all objects serialised, blocked tiles) is compared at the start, on every new day, every tenth update
    /// and after a resync: comparing it after every update would serialise every object on each side each time.
    /// </summary>
    void Record(int seq, bool mapToo = false)
    {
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
    public readonly NetClient Net = new();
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
        ? await WebSocketFrameChannel.ConnectAsync(_wsUri ?? new Uri($"ws://{_host}:{_port}/"), TimeSpan.FromSeconds(8), ct)
        : await TcpFrameChannel.ConnectAsync(_host, _port, TimeSpan.FromSeconds(8), ct), Name, _fingerprint);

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
    readonly RecordingFactory _factory;
    readonly LobbyServer? _server;
    readonly string _host;
    readonly int _port;
    readonly string _fingerprint = "";
    readonly List<SaveArchive> _saves = new();
    SoakClient[] _clients = Array.Empty<SoakClient>();
    RecordingSession? _session;
    public static readonly TimeSpan Stall = TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("H5_SOAK_STALL") is { } st ? int.Parse(st) : 120);
    public int Battles, MaxConcurrentBattles, Reloads, Reconnects, Resyncs;

    public SoakRun(SoakPlan plan)
    {
        Plan = plan;
        _factory = new RecordingFactory(new AdventureSessionFactory(Env.Maps));
        if (plan.Server is { } external)
        {
            // An already running server (h5server): only the replicas' own hash checks apply, and it cannot store saves.
            var colon = external.LastIndexOf(':');
            (_host, _port) = colon > 0 ? (external[..colon], int.Parse(external[(colon + 1)..])) : (external, ProtocolInfo.DefaultPort);
            _fingerprint = H5.Core.IO.GameInstall.Locate().DataFingerprint();
            return;
        }
        _server = new LobbyServer(new IGameSessionFactory[] { _factory }, "soak", log: s => { lock (ServerLog) ServerLog.Add(s); });
        _server.Start(0, IPAddress.Loopback);
        (_host, _port) = ("127.0.0.1", _server.Port);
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
        AdventureNetSession.SaveSink = a => { lock (_saves) _saves.Add(a); return null; };
        try
        {
            _clients = Enumerable.Range(0, Plan.Players)
                .Select(i => new SoakClient(i, $"P{i}", _host, _port, _fingerprint, webSocket: i == 1, seed: (int)Plan.Seed * 31 + i,
                    wsUri: i == 1 && Plan.ServerWs != null ? new Uri(Plan.ServerWs) : null)).ToArray();
            foreach (var c in _clients) await c.ConnectAsync();
            await Pump(() => _clients.All(c => c.Net.Connected), "connections");
            await StartRoom(Settings());

            bool disconnected = false, saved = false, corrupted = false;
            int targetDay = Plan.Days + 1;
            while (Day() < targetDay)
            {
                await Pump(() => Day() >= targetDay || (!corrupted && Plan.DesyncDay > 0 && Day() >= Plan.DesyncDay) || (!disconnected && Plan.DisconnectDay > 0 && Day() >= Plan.DisconnectDay)
                    || (!saved && Plan.SaveDay > 0 && _server != null && Day() >= Plan.SaveDay) || _clients.Any(c => c.Ended != null), "play", Step);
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
                if (!saved && Plan.SaveDay > 0 && _server != null && Day() >= Plan.SaveDay)
                {
                    saved = true;
                    await SaveAndReload();
                }
            }
        }
        finally { AdventureNetSession.SaveSink = null; }
        foreach (var c in _clients) Problems.AddRange(c.Problems.Select(p => $"{c.Name}: {p}"));
        lock (ServerLog)
            Problems.AddRange(ServerLog.Where(l => l.Contains("error handling") || l.Contains("tick failed") || l.Contains("failed to start")).Select(l => "server: " + l));
    }

    int Day() => _clients.Where(c => c.Replica != null).Select(c => c.Replica!.View.Day).DefaultIfEmpty(0).Min();

    /// <summary>Every client whose turn it is (or whose battle move it is) sends one command if it has none in flight.</summary>
    void Step()
    {
        IReadOnlyList<NetBattle> running;
        try { running = _session?.Inner.Battles ?? new List<NetBattle>(); }
        catch (InvalidOperationException) { running = Array.Empty<NetBattle>(); } // changed by the server thread meanwhile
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
            if (_session!.Inner.Game.S.ComputeHash() != archive.Header.StateHash)
                Problems.Add($"reloaded state differs from the save '{archive.Header.Name}'");
            Reloads++;
        }
        finally { NetSaveLoads.Forget(id); }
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
    }
}

sealed class SoakFailure(string message) : Exception(message);
