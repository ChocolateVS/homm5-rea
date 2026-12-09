using System.Text.Json.Nodes;
using H5.AdvNet;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Combat;

namespace H5.AdvNet.Tests;

/// <summary>
/// A defeated hero's artifacts (CFinishCombat 00af64b0 → 00af60c0) in a network game: the transfer is part of the
/// battle result the host applies (ResolveBattleCmd), so every client sees the same heroes without a desync.
/// </summary>
public class BattleLootNetTests
{
    [Fact]
    public void WinnerOfAHumanBattleTakesTheLosersArtifactsOnEveryClient()
    {
        var h = new Harness(2);
        var g = h.Session.Game;
        int p0 = h.Session.MapPlayerOf(0), p1 = h.Session.MapPlayerOf(1);
        var a = g.S.Heroes.First(x => x.Owner == p0 && x.Alive && !x.Garrisoned);
        var d = g.S.Heroes.First(x => x.Owner == p1 && x.Alive && !x.Garrisoned);
        var floor = g.Map.Floor(a.Pos.Floor)!;
        var spot = Enumerable.Range(-1, 3).SelectMany(dx => Enumerable.Range(-1, 3).Select(dy => a.Pos.Offset(dx, dy)))
            .First(t => t != a.Pos && floor.InBounds(t.X, t.Y) && !floor.IsBlocked(t.X, t.Y) && g.FindPath(a, t) is { Count: > 0 });
        d.Pos = spot;
        d.InTown = -1;
        a.Army = Army.Empty();
        a.Army[0] = new Stack("CREATURE_ARCHANGEL", 300);
        d.Army = Army.Empty();
        d.Army[0] = new Stack("CREATURE_PEASANT", 1);
        a.Artifacts.Clear(); a.Bag = H5.Adventure.State.HeroState.NewBag();
        d.Artifacts.Clear(); d.Bag = H5.Adventure.State.HeroState.NewBag();
        d.Artifacts.Add("SWORD_OF_RUINS");
        H5.Adventure.Engine.Adventure.BagAdd(d, "FOUR_LEAF_CLOVER");
        h.Tick(1000);

        Assert.True(h.Send(0, AdvNetCommands.Adv(new MoveHeroCmd(a.Id, spot))), string.Join("; ", h.Rejections));
        var ai = new GreedyBattleAI { MaxCandidates = 8 };
        for (int step = 0; step < 3000 && h.Session.ActiveBattle != null; step++)
        {
            bool acted = false;
            for (int s = 0; s < 2; s++)
                if (h.Clients[s].Battle is { IsMyTurn: true } b)
                {
                    Assert.True(h.Send(s, AdvNetCommands.Battle(ai.Decide(b.Battle, b.MySide) with { Side = b.MySide })), string.Join("; ", h.Rejections));
                    acted = true;
                    break;
                }
            Assert.True(acted, "nobody could act in the battle");
        }
        Assert.Null(h.Session.ActiveBattle);
        Assert.False(d.Alive);
        Assert.Equal(new[] { "SWORD_OF_RUINS", "FOUR_LEAF_CLOVER" }, a.Artifacts);
        h.Tick(1000);
        foreach (var c in h.Clients)
        {
            Assert.False(c.Desynced);
            Assert.Equal(JsonDiff.CanonicalHash(h.Session.ViewFor(c.MyPlayer)), JsonDiff.CanonicalHash(JsonNode.Parse(c.View.Serialize())));
        }
        Assert.Equal(new[] { "SWORD_OF_RUINS", "FOUR_LEAF_CLOVER" }, h.Clients[0].View.Hero(a.Id)!.Artifacts);
    }
}
