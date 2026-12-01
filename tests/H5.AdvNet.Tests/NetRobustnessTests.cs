using H5.Net;

namespace H5.AdvNet.Tests;

/// <summary>Network problems found by the multiplayer soak (tests/H5.AdvNet.Tests/Soak), each fixed at its root.</summary>
public class NetRobustnessTests
{
    [Fact]
    public void MapCheckUsesTheMapAsLoadedNotAfterRandomObjectsAreResolved()
    {
        // Was: the host hashed its map after the game start had resolved the random towns / dwellings, whose new
        // footprints change blocked tiles, so every client refused the map ("differs from the host's copy") on such maps.
        var fresh = MapHash.Of(Env.Maps.Load(new AdvNetSettings { Map = "A2M5" }).Map);
        var session = new AdventureNetSession(Env.Maps, Env.GhostData, () => 0);
        var setups = session.Start(new[] { Env.Player(0, "P0"), Env.Player(1, "P1") }, Env.Settings(s => s.Map = "A2M5"), 7);
        Assert.NotEqual(fresh, MapHash.Of(session.Map));   // the start did change the host's map
        Assert.All(setups, s => Assert.Equal(fresh, (string?)s["map"]!["hash"]));
        var replicas = setups.Select((s, i) => new AdventureNetReplica(Env.Maps, new GameStarted(i, s))).ToArray();
        Assert.All(replicas, r => Assert.False(r.Desynced));
        // The replicas resolve the same random objects from their views, so they path over the same blocked tiles.
        Assert.All(replicas, r => Assert.Equal(MapHash.Of(session.Map), MapHash.Of(r.Map.Map)));
    }

    [Fact]
    public void LoadedGameStartsTheTurnTimer20SecondsLate() // 00997f60: +0x104 / +0x108 += 20000 after 0098f7a0
    {
        var h = new Harness(2, s => s.TimeLimitMinutes = 1);
        var net = h.Session.Capture();
        var id = NetSaveLoads.Register(net);
        try
        {
            long now = 1000;
            var session = new AdventureNetSession(Env.Maps, Env.GhostData, () => now);
            session.Start(new[] { Env.Player(0, "P0"), Env.Player(1, "P1") }, NetSaveLoads.RoomSettings(net, id), 5);
            long MsLeft()
            {
                var r = (SessionResult.AcceptedPerSide)session.Apply(0, AdvNetCommands.Chat("hi"));
                return (long)r.EventsBySide[0]["turn"]!["msLeft"]!;
            }
            now += 15_000;
            Assert.Equal(60_000, MsLeft());
            now += 15_000;
            Assert.Equal(50_000, MsLeft());
        }
        finally { NetSaveLoads.Forget(id); }
    }

    [Fact]
    public void ReloadedGameRunsItsScriptsAsANetworkGame()
    {
        // Was: a reloaded network game rebuilt its map scripts as a single-player host (no multiplayer flag, no
        // IsPlayerInGhostMode answer, no MMH55 options) and dropped them altogether on a map whose script is empty.
        var h = new Harness(2, s => { s.Map = "Maps/Scenario/A2C0M0"; s.GhostMode = true; });
        Assert.NotNull(h.Session.Scripts);
        var net = h.Session.Capture();
        Assert.NotNull(net.Scripts);
        var id = NetSaveLoads.Register(net);
        try
        {
            var session = new AdventureNetSession(Env.Maps, Env.GhostData, () => 0);
            session.Start(new[] { Env.Player(0, "P0"), Env.Player(1, "P1") }, NetSaveLoads.RoomSettings(net, id), 5);
            var scripts = session.Scripts;
            Assert.NotNull(scripts);
            Assert.True(scripts!.Multiplayer);
            Assert.True(scripts.AutoAnswerUi);
            Assert.NotNull(scripts.PlayerInGhostMode);
        }
        finally { NetSaveLoads.Forget(id); }
    }

    [Fact]
    public void SequentialTurnsGoToTheHumansFirst() // 00998060 GiveTurnToNextPlayers, 0098f7a0 StartTurns
    {
        // Was: sequential network games used the map order, so computer players listed before the humans moved first.
        var session = new AdventureNetSession(Env.Maps, Env.GhostData, () => 0);
        var setups = session.Start(new[] { Env.Player(0, "P0", 2), Env.Player(1, "P1", 4) }, Env.Settings(), 3);
        var g = session.Game;
        Assert.Equal(2, g.Current.Index);
        // The clients are told the first human's turn, not the map's first player's.
        var opening = H5.Adventure.Engine.AdvJson.DeserializeEvents(setups[0]["events"]!.ToJsonString());
        Assert.Equal(2, Assert.Single(opening.OfType<H5.Adventure.Engine.TurnStarted>()).Player);
        Assert.IsType<SessionResult.AcceptedPerSide>(session.Apply(0, AdvNetCommands.Adv(new H5.Adventure.Engine.EndTurnCmd())));
        Assert.Equal(4, g.Current.Index);   // the other human, before the computer players 0, 1, 3 and 5
        Assert.Equal(1, g.S.Day);
        Assert.IsType<SessionResult.AcceptedPerSide>(session.Apply(1, AdvNetCommands.Adv(new H5.Adventure.Engine.EndTurnCmd())));
        Assert.Equal(2, g.S.Day);           // the computers moved, a new day began
        Assert.Equal(2, g.Current.Index);
    }
}
