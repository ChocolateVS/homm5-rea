using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Xdb;
using H5.Rmg;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>
/// AUDIT_RMG "Player records vs start zones": a template with fewer start zones than players (MMH 5.5 4P-Diamond-XL-#,
/// 4 start zones) leaves the extra players active without town or hero (0x0090bd80). The map start's objectives check
/// (0041ecd0 → 0041af70, objectives system vf 0x18) fails their default STAY_UNDEFEATED (00afebd0), so they are out at
/// once and the game goes on (AUDIT_ADVENTURE "Objective records and the default objectives").
/// </summary>
public class RmgExtraPlayersTests(Mmh55Install m) : IClassFixture<Mmh55Install>
{
    [SkippableFact]
    public void PlayersWithoutAStartZoneAreOutAtTheMapStart()
    {
        Require.Mmh55("4P-Diamond-XL-# is an MMH 5.5 template");
        var rmg = RmgDatabase.Load(new XdbLoader(m.Fs!));
        var map = new RmgGenerator(rmg, new RmgOptions { Template = "4P-Diamond-XL-#", Size = 4, Players = 6, Seed = 5 }).Generate()
            .ToAdvMap(m.Loader!.Catalog);
        var g = Adventure.Engine.Adventure.NewGame(m.Db!, map, GameSetup.AllPlayers(map, humans: 1, seed: 7)).Game;
        Assert.Equal(6, g.S.Players.Count);
        foreach (var p in g.S.Players)
        {
            bool started = g.S.Towns.Any(t => t.Owner == p.Index) && g.S.Heroes.Any(h => h.Alive && h.Owner == p.Index);
            Assert.Equal(p.Index < 4, started);
            Assert.Equal(started, p.Alive);
        }
        Assert.False(g.S.Finished);
    }
}
