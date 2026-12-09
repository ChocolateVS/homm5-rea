using H5.AdvNet;
using H5.Adventure.Map;
using H5.Net;

namespace H5.AdvNet.Tests;

/// <summary>
/// Generated maps start their scripts like any map: their files are MapFiles.Generated, the exe's
/// RMGTemp/CurrentMap/map.xdb (0x0090cb00), so GetMapDataPath answers "/RMGTemp/CurrentMap/" (MMH55's H55_MapType = "RMG").
/// The generator writes an empty &lt;MapScript/&gt;, so a network game hosts the scripts only in the MMH55_Utility mode
/// (FUN_00992d00, 0x00992d2a; AdvNetSettings.ScriptsOnEveryMap), as on any map without a map script.
/// </summary>
public class GeneratedMapScriptsTests
{
    static Action<AdvNetSettings> Generated(bool everyMap) => s =>
    {
        s.Map = null;
        s.Rmg = new RmgSettings { Template = Env.Maps.Rmg.Templates.Values.First(t => !t.TestTemplate).Name, Size = 0, Players = 2, Seed = 4242 };
        s.ScriptsOnEveryMap = everyMap;
    };

    [Fact]
    public void GeneratedMapHasTheExesMapPathAndNoMapScript()
    {
        var lm = Env.Maps.Load(new AdvNetSettings { Rmg = new RmgSettings { Template = Env.Maps.Rmg.Templates.Values.First(t => !t.TestTemplate).Name, Size = 0, Players = 2, Seed = 4242 } });
        Assert.NotNull(lm.Files);
        Assert.True(lm.Files!.IsGenerated);
        Assert.Equal("RMGTemp/CurrentMap/map.xdb", lm.Files.MapXdbPath);
        Assert.Null(lm.Map.ScriptPath);
    }

    [Fact]
    public void NetworkGameOnAGeneratedMapRunsTheScriptsInTheUtilityModeAndStaysInStep()
    {
        Assert.False(new Harness(2, Generated(false)).Session.ScriptsRunning);

        var h = new Harness(2, Generated(true));
        var scripts = h.Session.Scripts;
        Assert.NotNull(scripts);
        Assert.True(scripts!.Multiplayer);
        scripts.L.DoString("H55T_P = GetMapDataPath()", "test");
        Assert.Equal("/RMGTemp/CurrentMap/", scripts.L.GetGlobal("H55T_P").Str);

        // A few days with the scripts running on the host: every client's view stays equal to the host's.
        var bots = h.Clients.Select((_, i) => new ClientBot(100 + i)).ToArray();
        for (int step = 0; step < 3000 && h.Session.Game.S.Day < 3 && !h.Session.Game.S.Finished; step++)
        {
            bool acted = false;
            for (int s = 0; s < h.Clients.Length; s++)
                if (bots[s].Decide(h.Clients[s]) is { } cmd) { h.Send(s, cmd); acted = true; break; }
            if (!acted) h.Tick(1000);
            Assert.All(h.Clients, c => Assert.False(c.Desynced));
        }
        Assert.True(h.Session.Game.S.Day >= 3 || h.Session.Game.S.Finished, $"day {h.Session.Game.S.Day}; {string.Join("; ", h.Rejections.Take(5))}");

        // A save of the game keeps the scripts, and the reloaded network game hosts them again.
        var net = h.Session.Capture();
        Assert.NotNull(net.Scripts);
        var id = NetSaveLoads.Register(net);
        try
        {
            var session = new AdventureNetSession(Env.Maps, Env.GhostData, () => 0);
            session.Start(new[] { Env.Player(0, "P0"), Env.Player(1, "P1") }, NetSaveLoads.RoomSettings(net, id), 5);
            Assert.NotNull(session.Scripts);
            Assert.True(session.Scripts!.Multiplayer);
            session.Scripts.L.DoString("H55T_P = GetMapDataPath()", "test");
            Assert.Equal("/RMGTemp/CurrentMap/", session.Scripts.L.GetGlobal("H55T_P").Str);
        }
        finally { NetSaveLoads.Forget(id); }
    }
}
