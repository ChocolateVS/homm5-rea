using H5.Adventure.Engine;

namespace H5.Adventure.Tests;

/// <summary>
/// The start hero of a player without one (0041bf80 pass 1): pool vf 0x34 = 00ce7f50(tracker draw, player, race =
/// player vf 0x34 = player +0x198) keeps the pool heroes of the PLAYER's race (hero vf 0x254 = +0x84), whatever the
/// type of the town he starts in.
/// </summary>
[Collection("adv")]
public class StartHeroRaceTests(Fixture f)
{
    [Fact]
    public void TheStartHeroIsOfThePlayersRaceNotTheTowns()
    {
        var map = f.Map("A2M1");
        var setup = GameSetup.AllPlayers(map, 2, 11);
        var g0 = Engine.Adventure.NewGame(f.Db, f.Map("A2M1"), setup).Game;
        var p0 = g0.S.Players.First(p => g0.S.Heroes.Any(h => h.Owner == p.Index && h.InTown >= 0));
        string townType = g0.S.Town(g0.S.Heroes.First(h => h.Owner == p0.Index && h.InTown >= 0).InTown)!.Type;
        string other = new[] { "TOWN_ACADEMY", "TOWN_DUNGEON", "TOWN_HEAVEN" }.First(r => r != townType);
        setup.Players.First(p => p.MapPlayer == p0.Index).Race = other;
        var g = Engine.Adventure.NewGame(f.Db, f.Map("A2M1"), setup).Game;
        var h = g.S.Heroes.First(x => x.Owner == p0.Index && x.InTown >= 0);
        Assert.Equal(townType, g.S.Town(h.InTown)!.Type);
        Assert.Equal(other, g.S.Players.First(p => p.Index == p0.Index).Race);
        Assert.Equal(other, g.Heroes[h.DefId].Town);
    }
}
