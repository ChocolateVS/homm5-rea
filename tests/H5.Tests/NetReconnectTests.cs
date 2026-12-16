using System.Net;
using System.Text.Json.Nodes;
using H5.Net;
using H5.Net.Transport;
using H5.TestSupport;

namespace H5.Tests;

/// <summary>NetClient reconnects that used to hang (found by the multiplayer soak, tests/H5.AdvNet.Tests/Soak).</summary>
public class NetReconnectTests
{
    sealed class TurnSession(TurnFactory f) : IGameSession
    {
        int _n;
        public IReadOnlyList<JsonNode> Start(IReadOnlyList<RoomPlayer> players, JsonObject? settings, ulong seed) =>
            players.Select((_, i) => (JsonNode)new JsonObject { ["side"] = i }).ToList();
        public SessionResult Apply(int side, JsonNode command)
        {
            // A long host-side step (computer turn) under the server lock: it holds the lock until the test releases it.
            if (command["hold"] != null) { f.Holding.Set(); f.Release.Wait(TimeSpan.FromMinutes(10)); }
            return new SessionResult.Accepted(new JsonObject { ["n"] = ++_n }, _n.ToString());
        }
        public GameEnded? OnSideLeft(int side) => new(1 - side, "opponent left");
    }

    sealed class TurnFactory : IGameSessionFactory
    {
        public readonly ManualResetEventSlim Holding = new(), Release = new();
        public string Mode => "turns";
        public int MinPlayers => 2;
        public int MaxPlayers => 2;
        public string? ValidatePlayerOptions(JsonObject? options) => null;
        public IGameSession Create() => new TurnSession(this);
    }

    /// <summary>A channel the test can break: <see cref="DropSends"/> loses everything sent, <see cref="Deaf"/> everything received.</summary>
    sealed class Breakable(IFrameChannel inner) : IFrameChannel
    {
        public volatile bool DropSends, Deaf;
        public string RemoteName => inner.RemoteName;
        public void Send(byte[] frame) { if (!DropSends) inner.Send(frame); }
        public event Action<byte[]>? FrameReceived;
        public event Action<Exception?>? Closed { add => inner.Closed += value; remove => inner.Closed -= value; }
        public void Start()
        {
            inner.FrameReceived += f => { if (!Deaf) FrameReceived?.Invoke(f); };
            inner.Start();
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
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

    static async Task Until(NetClient c, Func<bool> cond)
    {
        var deadline = DateTime.UtcNow + Patience.Wait;
        while (!cond())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not reached");
            c.Poll();
            await Task.Delay(5);
        }
    }

    /// <summary>Alice (through <paramref name="connector"/>) and Bob in a running game.</summary>
    static async Task<(NetClient A, List<Message> ALog, NetClient B, List<Message> BLog)> Game(LobbyServer server, Func<CancellationToken, Task<IFrameChannel>> connector)
    {
        var a = new NetClient { ConnectTimeout = Patience.Connect, IdleTimeout = Patience.NoIdleTimeout };
        var aLog = new List<Message>();
        a.MessageReceived += aLog.Add;
        await a.ConnectAsync(connector, "Alice", "");
        await WaitFor<Welcome>(a, aLog);
        var b = new NetClient { ConnectTimeout = Patience.Connect, IdleTimeout = Patience.NoIdleTimeout };
        var bLog = new List<Message>();
        b.MessageReceived += bLog.Add;
        await b.ConnectAsync("127.0.0.1", server.Port, "Bob", "");
        await WaitFor<Welcome>(b, bLog);
        a.Send(new CreateRoom("", "turns", 2, null, null));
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
    public async Task RedialThatDropsBeforeTheResumeIsRetried()
    {
        // Was: the redialled connection closing before Resumed left the client "reconnecting" for ever (the closed
        // handler ignored closes while reconnecting and the redial loop had already returned).
        await using var server = new LobbyServer(new[] { new TurnFactory() }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        int dials = 0;
        Breakable? first = null;
        var (a, aLog, b, _) = await Game(server, async ct =>
        {
            var ch = new Breakable(await TcpFrameChannel.ConnectAsync("127.0.0.1", server.Port, Patience.Connect, ct));
            int n = Interlocked.Increment(ref dials);
            if (n == 1) first = ch;
            if (n == 2)
            {
                // The second dial reaches the server but dies before its hello gets there.
                ch.DropSends = true;
                _ = Task.Run(async () => { await Task.Delay(100); await ch.DisposeAsync(); });
            }
            return ch;
        });
        await using var _a = a; await using var _b = b;
        a.SendCommand(new JsonObject());
        await WaitFor<GameUpdate>(a, aLog);

        await first!.DisposeAsync();
        await WaitFor<Resumed>(a, aLog);
        Assert.True(dials >= 3);
        Assert.True(a.Connected);
        a.SendCommand(new JsonObject());
        Assert.Equal(2, (await WaitFor<GameUpdate>(a, aLog)).Seq);
    }

    [Fact]
    public async Task LostSeatEndsTheReconnectInsteadOfHanging()
    {
        // Was: when the server no longer held the seat it answered a plain Welcome (a new player) and never Resumed,
        // and the client stayed "reconnecting" for ever.
        await using var server = new LobbyServer(new[] { new TurnFactory() }) { IdleTimeout = Patience.NoIdleTimeout, ReconnectGrace = TimeSpan.FromMilliseconds(200) };
        server.Start(0, IPAddress.Loopback);
        int dials = 0;
        Breakable? first = null;
        // The redial comes back only after the grace ran out: once Bob was told the game ended (the server releases the
        // seat and its token in the same step). A fixed delay raced the server's sweep on a loaded PC.
        var graceOver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (a, aLog, b, bLog) = await Game(server, async ct =>
        {
            if (Interlocked.Increment(ref dials) > 1) await graceOver.Task.WaitAsync(ct);
            var ch = new Breakable(await TcpFrameChannel.ConnectAsync("127.0.0.1", server.Port, Patience.Connect, ct));
            first ??= ch;
            return ch;
        });
        await using var _a = a; await using var _b = b;
        string? reason = null;
        a.Disconnected += r => reason = r;
        await first!.DisposeAsync();
        await WaitFor<GameEnded>(b, bLog);
        graceOver.SetResult();
        await Until(a, () => reason != null);
        Assert.False(a.Reconnecting);
        Assert.Contains("no longer holds", reason);
    }

    [Fact]
    public async Task SilentServerIsDetectedAndTheSeatResumed()
    {
        // Was: a connection that stopped delivering anything (server gone without closing the socket, NAT mapping lost)
        // was never noticed by the client: no idle check, so the game waited for ever.
        await using var server = new LobbyServer(new[] { new TurnFactory() }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        Breakable? first = null;
        var (a, aLog, b, _) = await Game(server, async ct =>
        {
            var ch = new Breakable(await TcpFrameChannel.ConnectAsync("127.0.0.1", server.Port, Patience.Connect, ct));
            first ??= ch;
            return ch;
        });
        await using var _a = a; await using var _b = b;
        a.IdleTimeout = TimeSpan.FromSeconds(1);
        bool lost = false;
        a.ConnectionLost += _ => lost = true;
        first!.Deaf = true;
        first.DropSends = true;
        await WaitFor<Resumed>(a, aLog);
        Assert.True(lost);
        a.SendCommand(new JsonObject());
        Assert.Equal(1, (await WaitFor<GameUpdate>(a, aLog)).Seq);
    }

    [Fact]
    public async Task PingsAreAnsweredWhileTheServerIsBusy()
    {
        // Was: pings were answered under the server lock, so a long host-side step (a computer turn) silenced every
        // connection and the clients' idle check would take a live server for a dead one.
        var factory = new TurnFactory();
        await using var server = new LobbyServer(new[] { factory }) { IdleTimeout = Patience.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var (a, aLog, b, bLog) = await Game(server, async ct => await TcpFrameChannel.ConnectAsync("127.0.0.1", server.Port, Patience.Connect, ct));
        await using var _a = a; await using var _b = b;
        // A third connection that only pings (NetClient keeps pongs to itself).
        var pongs = new System.Collections.Concurrent.ConcurrentQueue<Message>();
        await using var probe = await Connection.ConnectAsync("127.0.0.1", server.Port);
        probe.Received += (_, m) => pongs.Enqueue(m);
        probe.Start();
        probe.Send(new Hello(ProtocolInfo.Version, "Probe", "", null, null));
        await Patience.Until(() => pongs.OfType<Welcome>().Any(), pollMs: 10);
        a.SendCommand(new JsonObject { ["hold"] = true });
        try
        {
            // The command now holds the server lock, and keeps it until released below: the pong must come meanwhile.
            Assert.True(factory.Holding.Wait(Patience.Wait));
            probe.Send(new Ping(1));
            await Patience.Until(() => pongs.OfType<Pong>().Any(), what: () => "the pong waited for the busy server", pollMs: 5);
            a.Poll();
            Assert.Empty(aLog.OfType<GameUpdate>());
        }
        finally { factory.Release.Set(); }
        await WaitFor<GameUpdate>(a, aLog);
    }
}
