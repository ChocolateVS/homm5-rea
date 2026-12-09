using System.Net.Sockets;
using System.Text.Json.Nodes;
using H5.Combat;
using H5.Core.Data;
using H5.Core.IO;
using H5.Duel;
using H5.Net;
using H5.Net.Transport;
using Xunit.Abstractions;

namespace H5.AdvNet.Tests.Soak;

/// <summary>
/// End-to-end checks of the hosted server (docs/MULTIPLAYER.md, "Online (hosted server)"): one client over the wss://
/// route through Caddy + nginx, the other over native TCP to the server's LAN port; each mode is played on the real
/// server and the clients' state hashes must agree. Opt-in, since they need the deployed server and the same game data:
///   H5_ONLINE=1 dotnet test tests/H5.AdvNet.Tests --filter FullyQualifiedName~OnlineServerTests --logger "console;verbosity=detailed"
/// H5_ONLINE_WSS (default wss://h5reborn.int.rowansserver.com/play/) and H5_ONLINE_TCP (default 192.168.178.124:27615)
/// pick the routes; H5_ONLINE_DAYS the adventure test's days (default 5). A server that cannot be reached is a skip
/// (the test passes with a note), not a failure.
/// </summary>
[Collection("netsave")]
public class OnlineServerTests(ITestOutputHelper output)
{
    static string Wss => Environment.GetEnvironmentVariable("H5_ONLINE_WSS") is { Length: > 0 } w ? w : "wss://h5reborn.int.rowansserver.com/play/";
    static string Tcp => Environment.GetEnvironmentVariable("H5_ONLINE_TCP") is { Length: > 0 } t ? t : "192.168.178.124:27615";
    static (string Host, int Port) TcpEndpoint()
    {
        var colon = Tcp.LastIndexOf(':');
        return colon > 0 ? (Tcp[..colon], int.Parse(Tcp[(colon + 1)..])) : (Tcp, ProtocolInfo.DefaultPort);
    }

    static readonly Lazy<(GameDatabase Db, string Fingerprint)> Data = new(() =>
    {
        var install = GameInstall.Locate();
        return (GameDatabase.Load(PakFileSystem.OpenInstall(install)), install.DataFingerprint());
    });

    /// <summary>False (with a note) when the test is not asked for or a route does not answer.</summary>
    bool Enabled()
    {
        if (Environment.GetEnvironmentVariable("H5_ONLINE") is not ("1" or "true")) { output.WriteLine("H5_ONLINE not set: skipped"); return false; }
        var wss = new Uri(Wss);
        var (host, port) = TcpEndpoint();
        foreach (var (h, p) in new[] { (wss.Host, wss.Port), (host, port) })
        {
            using var c = new TcpClient();
            try { if (!c.ConnectAsync(h, p).Wait(TimeSpan.FromSeconds(3)) || !c.Connected) throw new TimeoutException(); }
            catch (Exception)
            {
                output.WriteLine($"{h}:{p} does not answer: skipped");
                return false;
            }
        }
        return true;
    }

    sealed class Player(string name, bool webSocket)
    {
        public readonly NetClient Net = new();
        public readonly List<Message> Inbox = new();
        public readonly string Name = name;
        public readonly bool WebSocket = webSocket;
        public DuelReplica? Replica;
        public GameEnded? Ended;
        public int Rejections, Updates;
    }

    static async Task Pump(Player[] ps, Func<bool> until, string what, int timeoutMs = 30000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!until())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"waiting for {what}: " + string.Join(" | ", ps.Select(p =>
                    $"{p.Name}: {string.Join(",", p.Inbox.TakeLast(4).Select(m => m is ErrorMsg e ? $"Error({e.Code}: {e.Text})" : m.GetType().Name))}")));
            foreach (var p in ps) p.Net.Poll();
            await Task.Delay(2);
        }
    }

    async Task<Player[]> Connect(GameDatabase db, string fingerprint)
    {
        var (host, port) = TcpEndpoint();
        var players = new[] { new Player("Wss", true), new Player("Tcp", false) };
        foreach (var p in players)
        {
            p.Net.MessageReceived += m =>
            {
                switch (m)
                {
                    case GameStarted gs: if (gs.Setup["presets"] != null) p.Replica = new DuelReplica(db, gs); p.Inbox.Add(m); break;
                    case GameUpdate up: p.Replica?.Apply(up); p.Updates++; break;   // (no replica: an adventure game)
                    case GameEnded ge: p.Ended = ge; break;
                    case CommandRejected: p.Rejections++; break;
                    default: p.Inbox.Add(m); break;
                }
            };
            if (p.WebSocket)
                await p.Net.ConnectAsync(async ct => await WebSocketFrameChannel.ConnectAsync(new Uri(Wss), TimeSpan.FromSeconds(10), ct), p.Name, fingerprint);
            else
                await p.Net.ConnectAsync(host, port, p.Name, fingerprint);
        }
        await Pump(players, () => players.All(p => p.Net.Connected) || players.Any(p => p.Inbox.OfType<ErrorMsg>().Any()), "connections");
        foreach (var p in players)
            Assert.False(p.Inbox.OfType<ErrorMsg>().FirstOrDefault() is { } e, $"{p.Name} refused: {p.Inbox.OfType<ErrorMsg>().FirstOrDefault()?.Text}");
        output.WriteLine($"connected: {Wss} (ws) and {Tcp} (tcp), server '{players[0].Inbox.OfType<Welcome>().First().ServerName}'");
        return players;
    }

    /// <summary>Both clients decide with the AI on their own replicas until the battle ends; the hashes must agree.</summary>
    async Task PlayToTheEnd(Player[] players, TimeSpan limit)
    {
        var ai = new GreedyBattleAI { MaxCandidates = 10 };
        int sent = 0;
        var deadline = DateTime.UtcNow + limit;
        while (players.Any(p => p.Ended == null) && DateTime.UtcNow < deadline)
        {
            foreach (var p in players)
            {
                p.Net.Poll();
                var r = p.Replica!;
                if (p.Ended != null || r.Desynced) continue;
                if (r.Battle.State.Phase == BattlePhase.Tactics)
                {
                    // Every pair of a triple duel has its own tactics phase.
                    if (!r.Battle.State.TacticsDone[r.MySide] && p.Net.PendingCommands == 0)
                        p.Net.SendCommand(JsonNode.Parse(MessageJson.Serialize(new EndTacticsCmd { Side = r.MySide }))!);
                    continue;
                }
                if (r.Battle.State.Phase != BattlePhase.Combat || !r.IsMyTurn || p.Net.PendingCommands > 0) continue;
                p.Net.SendCommand(JsonNode.Parse(MessageJson.Serialize(ai.Decide(r.Battle, r.MySide)))!);
                sent++;
            }
            if (players.Any(p => p.Replica!.Desynced)) break;
            await Task.Delay(1);
        }
        // The last update may still be on its way to one of them.
        await Pump(players, () => players.All(p => p.Ended != null) && players[0].Updates == players[1].Updates, "the end", 15000);
        foreach (var p in players)
        {
            Assert.False(p.Replica!.Desynced, $"{p.Name} desynced");
            Assert.Equal(0, p.Rejections);
        }
        var hashes = players.Select(p => p.Replica!.Battle.State.ComputeHash()).ToArray();
        output.WriteLine($"{sent} commands, {players[0].Updates} updates, winner side {players[0].Ended!.WinnerSide} ({players[0].Ended!.Reason}), hashes {string.Join(" / ", hashes)}");
        Assert.Equal(hashes[0], hashes[1]);
        Assert.Equal(players[0].Ended!.WinnerSide, players[1].Ended!.WinnerSide);
        Assert.True(sent > 5);
    }

    async Task StartRoom(Player[] players, string mode, JsonObject optionsA, JsonObject optionsB)
    {
        var (a, b) = (players[0], players[1]);
        a.Net.Send(new CreateRoom($"online test {mode} {DateTime.Now:HHmmss}", mode, 2, "test", null));
        await Pump(players, () => a.Inbox.OfType<RoomState>().Any(), "room");
        var room = a.Inbox.OfType<RoomState>().First().RoomId;
        b.Net.Send(new JoinRoom(room, "test"));
        a.Net.Send(new SetPlayerOptions(optionsA));
        b.Net.Send(new SetPlayerOptions(optionsB));
        b.Net.Send(new SetReady(true));
        await Pump(players, () => a.Inbox.OfType<RoomState>().Any(r => r.Players.Count == 2 && r.Players[1].Ready && r.Players.All(x => x.Options != null)), "players ready");
        a.Net.Send(new StartGame());
        await Pump(players, () => players.All(p => p.Replica != null), "game start");
    }

    [Fact]
    public async Task DuelOnTheHostedServer()
    {
        if (!Enabled()) return;
        var (db, fp) = Data.Value;
        var players = await Connect(db, fp);
        try
        {
            await StartRoom(players, "duel", new JsonObject { ["preset"] = 0 }, new JsonObject { ["preset"] = 3 });
            await PlayToTheEnd(players, TimeSpan.FromMinutes(5));
        }
        finally { foreach (var p in players) await p.Net.DisposeAsync(); }
    }

    [Fact]
    public async Task TripleDuelOnTheHostedServer()
    {
        if (!Enabled()) return;
        var (db, fp) = Data.Value;
        var players = await Connect(db, fp);
        static JsonObject Page(params int[] presets) => new()
        {
            ["triple"] = new JsonArray(presets.Select(x => (JsonNode)new JsonObject { ["preset"] = x, ["random"] = false }).ToArray()),
        };
        try
        {
            await StartRoom(players, "triple", Page(0, 2, 4), Page(3, 1, 5));
            Assert.True(players[0].Replica!.Battle.IsTripleDuel);
            await PlayToTheEnd(players, TimeSpan.FromMinutes(8));
        }
        finally { foreach (var p in players) await p.Net.DisposeAsync(); }
    }

    /// <summary>A user map the server does not have: the creator sends it with the room, both players get the game start and build the map from it.</summary>
    [Fact]
    public async Task UploadedUserMapOnTheHostedServer()
    {
        if (!Enabled()) return;
        var (db, fp) = Data.Value;
        var players = await Connect(db, fp);
        var (a, b) = (players[0], players[1]);
        try
        {
            var settings = new AdvNetSettings { Map = "user:online-upload-test", UserMapData = Convert.ToBase64String(UserMapUploadTests.H5mOfTestMap()) }.ToJson();
            a.Net.Send(new CreateRoom($"online test upload {DateTime.Now:HHmmss}", "adventure", 2, "test", settings));
            await Pump(players, () => a.Inbox.OfType<RoomState>().Any() || a.Inbox.OfType<ErrorMsg>().Any(), "room");
            Assert.Empty(a.Inbox.OfType<ErrorMsg>().Select(e => e.Text));
            var room = a.Inbox.OfType<RoomState>().First();
            Assert.NotNull(room.Settings!["userMapHash"]);
            b.Net.Send(new JoinRoom(room.RoomId, "test"));
            b.Net.Send(new SetReady(true));
            await Pump(players, () => a.Inbox.OfType<RoomState>().Any(r => r.Players.Count == 2 && r.Players[1].Ready), "players ready");
            a.Net.Send(new StartGame());
            await Pump(players, () => players.All(p => p.Inbox.OfType<GameStarted>().Any()) || a.Inbox.OfType<ErrorMsg>().Any(), "game start", 120000);
            Assert.Empty(a.Inbox.OfType<ErrorMsg>().Select(e => e.Text));
            var replica = new AdventureNetReplica(Env.Maps, b.Inbox.OfType<GameStarted>().First());
            Assert.False(replica.Desynced);
            output.WriteLine($"uploaded map started, map {replica.Map.Map.Id}");
        }
        finally { foreach (var p in players) await p.Net.DisposeAsync(); }
    }

    /// <summary>
    /// A small adventure map for a few days (the soak harness against the external server: P0 creates the room over TCP,
    /// P1 joins over wss; every update's hash is checked by the replicas, a connection is cut and resumed, a copy is
    /// corrupted and resynced).
    /// </summary>
    [Fact]
    public async Task AdventureMapOnTheHostedServer()
    {
        if (!Enabled()) return;
        int days = int.TryParse(Environment.GetEnvironmentVariable("H5_ONLINE_DAYS"), out var d) ? d : 5;
        // The two humans start side by side, so their heroes also fight each other (an interactive battle on the server).
        var plan = new SoakPlan(Env.TestMap, 2, days) { Server = Tcp, ServerWs = Wss, StartAdjacent = true, DisconnectDay = 3, DesyncDay = 2, SaveDay = 0 };
        await using var run = new SoakRun(plan);
        try { await run.RunAsync(); }
        finally { output.WriteLine(run.Report()); }
        Assert.True(run.Problems.Count == 0, string.Join("\n", run.Problems.Take(40)));
    }

    /// <summary>
    /// Saving on the server (docs/MULTIPLAYER.md "Saving network games"): a save ordered on day 3 is kept by the server
    /// (its id comes with the notice, the file is fetched with GetSave), then the server container is restarted while
    /// the game runs (H5_ONLINE_RESTART, default "ssh server docker restart h5reborn-server"; "none" = the players leave
    /// instead), the players reconnect, find the save and the game's autosave in ListSaves and resume it; the resumed
    /// state's hash must be the saved one.
    /// </summary>
    [Fact]
    public async Task SaveRestartResumeOnTheHostedServer()
    {
        if (!Enabled()) return;
        var restart = Environment.GetEnvironmentVariable("H5_ONLINE_RESTART") is { Length: > 0 } r ? r : "ssh server docker restart h5reborn-server";
        var plan = new SoakPlan(Env.TestMap, 2, 4)
        {
            Server = Tcp, ServerWs = Wss, ServerSaves = true, SaveDay = 3, DisconnectDay = 0, DesyncDay = 0,
            Restart = restart != "none", RestartCommand = restart == "none" ? null : restart,
        };
        await using var run = new SoakRun(plan);
        try { await run.RunAsync(); }
        finally { output.WriteLine(run.Report()); }
        Assert.True(run.Problems.Count == 0, string.Join("\n", run.Problems.Take(40)));
        Assert.Equal(1, run.Reloads);
    }
}
