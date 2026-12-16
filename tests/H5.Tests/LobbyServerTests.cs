using System.Net;
using System.Text.Json.Nodes;
using H5.Net;
using H5.Net.Transport;
using H5.TestSupport;

namespace H5.Tests;

public class LobbyServerTests
{
    /// <summary>Toy game: sides alternate adding numbers; first to reach 10 wins.</summary>
    sealed class CountingSession : IGameSession
    {
        int _total, _turn;
        public IReadOnlyList<JsonNode> Start(IReadOnlyList<RoomPlayer> players, JsonObject? settings, ulong seed) =>
            players.Select((_, i) => (JsonNode)new JsonObject { ["side"] = i }).ToList();

        public SessionResult Apply(int side, JsonNode command)
        {
            if (side != _turn) return new SessionResult.Rejected("not your turn");
            var add = command["add"]!.GetValue<int>();
            if (add is < 1 or > 3) return new SessionResult.Rejected("add 1..3");
            _total += add;
            _turn = 1 - _turn;
            var ended = _total >= 10 ? new GameEnded(side, "reached 10") : null;
            return new SessionResult.Accepted(new JsonObject { ["total"] = _total }, _total.ToString(), ended);
        }

        public GameEnded? OnSideLeft(int side) => new(1 - side, "opponent left");
    }

    sealed class CountingFactory : IGameSessionFactory
    {
        public string Mode => "count";
        public int MinPlayers => 2;
        public int MaxPlayers => 2;
        public string? ValidatePlayerOptions(JsonObject? options) => null;
        public IGameSession Create() => new CountingSession();
    }

    static async Task<T> WaitFor<T>(NetClient c, List<Message> log, Func<T, bool>? pred = null) where T : Message
    {
        var deadline = DateTime.UtcNow + Patience.Wait;
        while (DateTime.UtcNow < deadline)
        {
            c.Poll();
            var hit = log.OfType<T>().FirstOrDefault(m => pred?.Invoke(m) ?? true);
            if (hit != null) { log.Remove(hit); return hit; }
            await Task.Delay(5);
        }
        throw new TimeoutException($"no {typeof(T).Name}; got: {string.Join(", ", log.Select(m => m.GetType().Name))}");
    }

    static async Task<(NetClient, List<Message>)> Join(int port, string name, string fp = "FP")
    {
        var c = new NetClient { ConnectTimeout = Patience.Connect, IdleTimeout = Patience.NoIdleTimeout };
        var log = new List<Message>();
        c.MessageReceived += log.Add;
        await c.ConnectAsync("127.0.0.1", port, name, fp);
        await WaitFor<Welcome>(c, log);
        return (c, log);
    }

    /// <summary>A session that holds something (the adventure session: a paused computer turn's thread) until its host drops it.</summary>
    sealed class HeldSession(HeldFactory f) : IGameSession, ITickableSession, IDisposable
    {
        public IReadOnlyList<JsonNode> Start(IReadOnlyList<RoomPlayer> players, JsonObject? settings, ulong seed) =>
            players.Select((_, i) => (JsonNode)new JsonObject { ["side"] = i }).ToList();
        public SessionResult Apply(int side, JsonNode command)
        {
            if (command["boom"] != null) throw new InvalidOperationException("boom");
            if (command["hold"] != null) { f.Holding.Set(); f.Release.Wait(TimeSpan.FromMinutes(10)); }   // longer than any wait of the test
            return new SessionResult.Accepted(new JsonObject(), "");
        }
        public SessionResult? Tick(long nowMs) => f.TickThrows ? throw new InvalidOperationException("tick boom") : null;
        public GameEnded? OnSideLeft(int side) => f.LeaveThrows ? throw new InvalidOperationException("leave boom") : new(1 - side, "opponent left");
        public void Dispose() { lock (f.Log) f.Log.Add("disposed"); }
    }

    /// <summary>Its sessions fail on demand: a {"boom"} command throws, a {"hold"} command keeps the server lock until released.</summary>
    sealed class HeldFactory(List<string> log) : IGameSessionFactory
    {
        public readonly List<string> Log = log;
        public volatile bool TickThrows, LeaveThrows;
        public readonly ManualResetEventSlim Holding = new(), Release = new();
        public string Mode => "count";
        public int MinPlayers => 2;
        public int MaxPlayers => 2;
        public string? ValidatePlayerOptions(JsonObject? options) => null;
        public IGameSession Create() => new HeldSession(this);
    }

    [Fact]
    public async Task StatsDoNotWaitForABusyServer()
    {
        // A long computer turn holds the server lock; LAN beacon replies and master heartbeats (GameHost) ask for the
        // counts meanwhile and must get them at once.
        var f = new HeldFactory(new List<string>());
        await using var server = new LobbyServer(new[] { f }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var (a, _, b, _) = await StartedGame(server);
        await using var _a = a; await using var _b = b;
        Assert.Equal((2, 0, 1), server.Stats());
        a.SendCommand(new JsonObject { ["hold"] = true });
        try
        {
            Assert.True(f.Holding.Wait(Patience.Wait));
            // Stats waiting for the lock would wait for the release, which only comes after this check.
            var stats = await Task.Run(server.Stats).WaitAsync(Patience.Wait);
            Assert.Equal((2, 0, 1), stats);
        }
        finally { f.Release.Set(); }
    }

    [Fact]
    public async Task FailedCommandIsRefusedAndRepeatedFailuresStopTheGame()
    {
        var log = new List<string>();
        var f = new HeldFactory(log);
        await using var server = new LobbyServer(new[] { f }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var (a, aLog, b, bLog) = await StartedGame(server);
        await using var _a = a; await using var _b = b;

        // One failure: the sender's command is answered (it does not wait for it for good) and the game goes on.
        int seq = a.SendCommand(new JsonObject { ["boom"] = true });
        Assert.Equal(seq, (await WaitFor<CommandRejected>(a, aLog)).ClientSeq);
        Assert.Equal(0, a.PendingCommands);
        a.SendCommand(new JsonObject { ["ok"] = true });
        Assert.Equal(1, (await WaitFor<GameUpdate>(a, aLog)).Seq);
        await WaitFor<GameUpdate>(b, bLog);

        // The good command cleared the count; LobbyServer.MaxSessionFaults failures in a row stop the game.
        for (int i = 0; i < LobbyServer.MaxSessionFaults; i++)
        {
            seq = b.SendCommand(new JsonObject { ["boom"] = true });
            Assert.Equal(seq, (await WaitFor<CommandRejected>(b, bLog)).ClientSeq);
            if (i < LobbyServer.MaxSessionFaults - 1) lock (log) Assert.Empty(log);
        }
        foreach (var (c, l) in new[] { (a, aLog), (b, bLog) })
        {
            Assert.Equal("game_error", (await WaitFor<ErrorMsg>(c, l)).Code);
            var ended = await WaitFor<GameEnded>(c, l);
            Assert.Null(ended.WinnerSide);
            Assert.Equal("server error", ended.Reason);
            await WaitFor<RoomState>(c, l, r => !r.InProgress);
        }
        lock (log) Assert.Equal(new[] { "disposed" }, log);
    }

    [Fact]
    public async Task FailingTicksStopTheGameInsteadOfFailingForGood()
    {
        var serverLog = new List<string>();
        var f = new HeldFactory(new List<string>());
        await using var server = new LobbyServer(new[] { f }, log: l => { lock (serverLog) serverLog.Add(l); }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var (a, aLog, b, bLog) = await StartedGame(server);
        await using var _a = a; await using var _b = b;
        f.TickThrows = true;
        Assert.Equal("server error", (await WaitFor<GameEnded>(a, aLog)).Reason);
        Assert.Equal("server error", (await WaitFor<GameEnded>(b, bLog)).Reason);
        lock (serverLog) Assert.Equal(LobbyServer.MaxSessionFaults, serverLog.Count(l => l.Contains("tick failed")));
        // The server itself is fine: the room is open again and a new game starts.
        f.TickThrows = false;
        await WaitFor<RoomState>(b, bLog, r => !r.InProgress);
        b.Send(new SetReady(true));
        await WaitFor<RoomState>(a, aLog, r => !r.InProgress && r.Players.Count == 2 && r.Players[1].Ready);
        a.Send(new StartGame());
        await WaitFor<GameStarted>(a, aLog);
    }

    [Fact]
    public async Task SessionThatCannotTakeOverALeaverIsStopped()
    {
        var f = new HeldFactory(new List<string>()) { LeaveThrows = true };
        await using var server = new LobbyServer(new[] { f }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var (a, aLog, b, _) = await StartedGame(server);
        await using var _a = a;
        // Bob's connection goes and his seat's grace runs out in the sweep loop, which must survive the failure.
        server.ReconnectGrace = TimeSpan.Zero;
        await b.DisposeAsync();
        Assert.Equal("server error", (await WaitFor<GameEnded>(a, aLog)).Reason);
        lock (f.Log) Assert.Equal(new[] { "disposed" }, f.Log);
        await WaitFor<RoomState>(a, aLog, r => !r.InProgress && r.Players.Count == 1);
        Assert.Equal((1, 1, 1), server.Stats());
    }

    [Fact]
    public async Task PlayerListAnswersTheChannelsPlayers()
    {
        // The lobby's Player List (NUI::NLobbyPlayers): the server says it answers, lists the lobby members of the asked
        // channel and the players in rooms of that mode; a null channel lists everyone.
        await using var server = new LobbyServer(new IGameSessionFactory[] { new CountingFactory() })
        { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var a = new NetClient { ConnectTimeout = Patience.Connect, IdleTimeout = Patience.NoIdleTimeout };
        var aLog = new List<Message>(); a.MessageReceived += aLog.Add;
        await a.ConnectAsync("127.0.0.1", server.Port, "Alice", "");
        Assert.True((await WaitFor<Welcome>(a, aLog)).PlayerList);
        var (b, bLog) = await Join(server.Port, "Bob", "");
        var (c, cLog) = await Join(server.Port, "Carol", "");
        await using var _a = a; await using var _b = b; await using var _c = c;
        b.Send(new ListPlayers("other"));
        await WaitFor<PlayerList>(b, bLog);
        a.Send(new CreateRoom("", "count", 2, null, null));
        var room = await WaitFor<RoomState>(a, aLog);
        c.Send(new ListPlayers("count"));
        var count = await WaitFor<PlayerList>(c, cLog);
        Assert.Equal(new[] { "Alice", "Carol" }, count.Players.Select(p => p.Name));
        Assert.Equal(room.RoomId, count.Players[0].RoomId);
        Assert.Null(count.Players[1].RoomId);
        c.Send(new ListPlayers(null));
        Assert.Equal(new[] { "Alice", "Bob", "Carol" }, (await WaitFor<PlayerList>(c, cLog)).Players.Select(p => p.Name));
        c.Send(new ListPlayers("count"));
        await WaitFor<PlayerList>(c, cLog);
        b.Send(new ListPlayers("other"));
        Assert.Equal(new[] { "Bob" }, (await WaitFor<PlayerList>(b, bLog)).Players.Select(p => p.Name));
    }

    async Task<(NetClient A, List<Message> ALog, NetClient B, List<Message> BLog)> StartedGame(LobbyServer server)
    {
        var (a, aLog) = await Join(server.Port, "Alice", "");
        var (b, bLog) = await Join(server.Port, "Bob", "");
        a.Send(new CreateRoom("", "count", 2, null, null));
        var room = await WaitFor<RoomState>(a, aLog);
        b.Send(new JoinRoom(room.RoomId, null));
        b.Send(new SetReady(true));
        await WaitFor<RoomState>(a, aLog, r => r.Players.Count == 2 && r.Players[1].Ready);
        a.Send(new StartGame());
        await WaitFor<GameStarted>(a, aLog);
        await WaitFor<GameStarted>(b, bLog);
        return (a, aLog, b, bLog);
    }

    [Fact]
    public async Task EndedGameIsDroppedOnce()
    {
        var log = new List<string>();
        await using var server = new LobbyServer(new[] { new HeldFactory(log) }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var (a, aLog, b, bLog) = await StartedGame(server);
        await using var _a = a; await using var _b = b;
        b.Send(new LeaveRoom());
        await WaitFor<GameEnded>(a, aLog);
        // The session was dropped before the end was announced (both under the server lock).
        lock (log) Assert.Equal(new[] { "disposed" }, log);
    }

    [Fact]
    public async Task ServerShutdownDropsRunningGames()
    {
        var log = new List<string>();
        var server = new LobbyServer(new[] { new HeldFactory(log) }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var (a, _, b, _) = await StartedGame(server);
        await using var _a = a; await using var _b = b;
        lock (log) Assert.Empty(log);
        await server.DisposeAsync();
        lock (log) Assert.Equal(new[] { "disposed" }, log);
    }

    [Fact]
    public async Task FullLobbyAndGameFlow()
    {
        await using var server = new LobbyServer(new[] { new CountingFactory() }, requiredFingerprint: "FP") { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);

        var (a, aLog) = await Join(server.Port, "Alice");
        var (b, bLog) = await Join(server.Port, "Bob");
        await using var _a = a; await using var _b = b;

        a.Send(new CreateRoom("duel", "count", 2, null, null));
        var room = await WaitFor<RoomState>(a, aLog);
        b.Send(new JoinRoom(room.RoomId, null));
        await WaitFor<RoomState>(b, bLog, r => r.Players.Count == 2);

        a.Send(new StartGame());
        await WaitFor<ErrorMsg>(a, aLog, e => e.Code == "start"); // Bob not ready yet
        b.Send(new SetReady(true));
        await WaitFor<RoomState>(a, aLog, r => r.Players.All(p => p.Ready || p.IsHost));
        a.Send(new StartGame());
        Assert.Equal(0, (await WaitFor<GameStarted>(a, aLog)).YourSide);
        Assert.Equal(1, (await WaitFor<GameStarted>(b, bLog)).YourSide);

        var badSeq = b.SendCommand(new JsonObject { ["add"] = 1 });
        Assert.Equal(badSeq, (await WaitFor<CommandRejected>(b, bLog)).ClientSeq);

        int total = 0;
        for (int turn = 0; total < 10; turn++)
        {
            var (mover, log) = turn % 2 == 0 ? (a, aLog) : (b, bLog);
            mover.SendCommand(new JsonObject { ["add"] = 3 });
            var upd = await WaitFor<GameUpdate>(mover, log);
            total = upd.Events["total"]!.GetValue<int>();
            var other = turn % 2 == 0 ? (b, bLog) : (a, aLog);
            Assert.Equal(upd.StateHash, (await WaitFor<GameUpdate>(other.Item1, other.Item2)).StateHash);
        }
        // Moves go Alice 3, Bob 6, Alice 9, Bob 12, so Bob (side 1) crosses 10 first.
        Assert.Equal(1, (await WaitFor<GameEnded>(a, aLog)).WinnerSide);
    }

    /// <summary>A game whose every command takes <see cref="DelayMs"/> of server time (a long computer turn).</summary>
    sealed class SlowFactory : IGameSessionFactory
    {
        public const int DelayMs = 8000;
        public string Mode => "slow";
        public int MinPlayers => 2;
        public int MaxPlayers => 2;
        public string? ValidatePlayerOptions(JsonObject? options) => null;
        public IGameSession Create() => new SlowSession();
        sealed class SlowSession : IGameSession
        {
            public IReadOnlyList<JsonNode> Start(IReadOnlyList<RoomPlayer> players, JsonObject? settings, ulong seed) =>
                players.Select((_, i) => (JsonNode)new JsonObject { ["side"] = i }).ToList();
            public SessionResult Apply(int side, JsonNode command)
            {
                Thread.Sleep(DelayMs);
                return new SessionResult.Accepted(new JsonObject(), "h");
            }
            public GameEnded? OnSideLeft(int side) => new(1 - side, "left");
        }
    }

    [Fact]
    public async Task BusyServerDoesNotDropLiveClientsAsIdle()
    {
        // The command holds the server lock longer than the idle timeout: the pings queued meanwhile, and the
        // commanding client's own silence while its command runs, are not idleness.
        var log = new List<string>();
        await using var server = new LobbyServer(new[] { new SlowFactory() }, log: l => { lock (log) log.Add(l); })
        { IdleTimeout = TimeSpan.FromSeconds(5) };
        server.Start(0, IPAddress.Loopback);
        var (a, aLog) = await Join(server.Port, "Alice", "");
        var (b, bLog) = await Join(server.Port, "Bob", "");
        await using var _a = a; await using var _b = b;
        // Both clients are polled (and so ping) from a thread of their own, not from this test's loop: the runner's
        // worker threads are shared with the other test classes and may not come back to it within the 5 s idle limit,
        // and the clients' silence would then be real. Alice stays silent from her command until its update is out.
        bool aliceQuiet = false, stop = false;
        var poller = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                lock (bLog) b.Poll();
                lock (aLog) if (!aliceQuiet) a.Poll();
                Thread.Sleep(20);
            }
        }) { IsBackground = true, Name = "client poller" };
        poller.Start();
        Task Seen<T>(List<Message> l, Func<T, bool>? pred = null) where T : Message =>
            Patience.Until(() => { lock (l) return l.OfType<T>().Any(m => pred?.Invoke(m) ?? true); }, pollMs: 20);
        try
        {
            a.Send(new CreateRoom("", "slow", 2, null, null));
            await Seen<RoomState>(aLog);
            int roomId; lock (aLog) roomId = aLog.OfType<RoomState>().First().RoomId;
            b.Send(new JoinRoom(roomId, null));
            b.Send(new SetReady(true));
            await Seen<RoomState>(aLog, r => r.Players.Count == 2 && r.Players[1].Ready);
            a.Send(new StartGame());
            await Seen<GameStarted>(aLog);
            await Seen<GameStarted>(bLog);

            lock (aLog) { aliceQuiet = true; a.SendCommand(new JsonObject()); }
            await Seen<GameUpdate>(bLog);
            lock (aLog) aliceQuiet = false;
            // A few sweeps after the busy stretch.
            var until = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < until) await Task.Delay(20);
        }
        finally { Volatile.Write(ref stop, true); poller.Join(); }
        lock (log) Assert.DoesNotContain(log, l => l.Contains(" closed"));
    }

    [Fact]
    public async Task RejectsMismatchedGameData()
    {
        await using var server = new LobbyServer(new[] { new CountingFactory() }, requiredFingerprint: "FP") { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var c = new NetClient { ConnectTimeout = Patience.Connect, IdleTimeout = Patience.NoIdleTimeout };
        var log = new List<Message>();
        c.MessageReceived += log.Add;
        await c.ConnectAsync("127.0.0.1", server.Port, "Mallory", "OTHER");
        Assert.Equal("data_mismatch", (await WaitFor<ErrorMsg>(c, log)).Code);
        await c.DisposeAsync();
    }

    [Fact]
    public async Task DisconnectForfeitsRunningGameAfterGrace()
    {
        await using var server = new LobbyServer(new[] { new CountingFactory() }) { IdleTimeout = Patience.NoIdleTimeout, ReconnectGrace = TimeSpan.FromMilliseconds(300) };
        server.Start(0, IPAddress.Loopback);
        var (a, aLog) = await Join(server.Port, "Alice");
        var (b, bLog) = await Join(server.Port, "Bob");
        await using var _a = a;
        a.Send(new CreateRoom("", "count", 2, null, null));
        var room = await WaitFor<RoomState>(a, aLog);
        b.Send(new JoinRoom(room.RoomId, null));
        b.Send(new SetReady(true));
        await WaitFor<RoomState>(a, aLog, r => r.Players.Count == 2 && r.Players[1].Ready);
        a.Send(new StartGame());
        await WaitFor<GameStarted>(a, aLog);
        await b.DisposeAsync();
        Assert.Equal(0, (await WaitFor<GameEnded>(a, aLog)).WinnerSide);
    }

    /// <summary>Counts game updates after they were handed on, i.e. once the client has queued them.</summary>
    sealed class CountingChannel(IFrameChannel inner) : IFrameChannel
    {
        public int Updates, Resumes;
        public string RemoteName => inner.RemoteName;
        public void Send(byte[] frame) => inner.Send(frame);
        public event Action<byte[]>? FrameReceived;
        public event Action<Exception?>? Closed { add => inner.Closed += value; remove => inner.Closed -= value; }
        public void Start()
        {
            inner.FrameReceived += f =>
            {
                FrameReceived?.Invoke(f);
                var m = MessageCodec.Decode(f);
                if (m is GameUpdate) Interlocked.Increment(ref Updates);
                if (m is Resumed) Interlocked.Increment(ref Resumes);
            };
            inner.Start();
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task ResumeDeliversEachUpdateOnce()
    {
        // An update that arrived but was not polled yet when the connection dropped is replayed again after the resume
        // (the client asks from the last update it polled); the client must still hand it to the game only once.
        await using var server = new LobbyServer(new[] { new CountingFactory() }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        CountingChannel? first = null, second = null;
        var a = new NetClient { ConnectTimeout = Patience.Connect, IdleTimeout = Patience.NoIdleTimeout };
        var aLog = new List<Message>();
        a.MessageReceived += aLog.Add;
        await a.ConnectAsync(async ct =>
        {
            var ch = new CountingChannel(await TcpFrameChannel.ConnectAsync("127.0.0.1", server.Port, Patience.Connect, ct));
            if (first == null) first = ch; else second = ch;
            return ch;
        }, "Alice", "");
        await using var _a = a;
        await WaitFor<Welcome>(a, aLog);
        var (b, bLog) = await Join(server.Port, "Bob", "");
        await using var _b = b;
        a.Send(new CreateRoom("", "count", 2, null, null));
        var room = await WaitFor<RoomState>(a, aLog);
        b.Send(new JoinRoom(room.RoomId, null));
        b.Send(new SetReady(true));
        await WaitFor<RoomState>(a, aLog, r => r.Players.Count == 2 && r.Players[1].Ready);
        a.Send(new StartGame());
        await WaitFor<GameStarted>(a, aLog);
        await WaitFor<GameStarted>(b, bLog);
        a.SendCommand(new JsonObject { ["add"] = 1 });
        Assert.Equal(1, (await WaitFor<GameUpdate>(a, aLog)).Seq);
        await WaitFor<GameUpdate>(b, bLog);

        // Bob moves; Alice receives the update but does not poll before her connection drops and is resumed.
        b.SendCommand(new JsonObject { ["add"] = 1 });
        Assert.Equal(2, (await WaitFor<GameUpdate>(b, bLog)).Seq);
        var deadline = DateTime.UtcNow + Patience.Wait;
        while (Volatile.Read(ref first!.Updates) < 2 && DateTime.UtcNow < deadline) await Task.Delay(5);
        Assert.Equal(2, Volatile.Read(ref first.Updates));
        await first.DisposeAsync();

        // The client redials on its own; still without polling, wait for the resumed connection's replay.
        deadline = DateTime.UtcNow + Patience.Wait;
        while ((second == null || Volatile.Read(ref second.Resumes) == 0) && DateTime.UtcNow < deadline) await Task.Delay(5);
        Assert.Equal(1, second?.Resumes);
        await WaitFor<Resumed>(a, aLog);
        Assert.Equal(new[] { 2 }, aLog.OfType<GameUpdate>().Select(u => u.Seq).ToArray());
    }
}
