using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>The player's hero list (player +0x34, vf 0xc0): appended on joining (004fea50), erased in place (004fe000).</summary>
[Collection("adv")]
public class HeroListOrderTests(Fixture f)
{
    [Fact]
    public void AHeroWhoRejoinsFromHisOldSlotGoesAfterTheHeroesWhoJoinedBeforeHim()
    {
        var g = f.NewGame("A2M1");
        int me = g.Current.Index;
        var mine = g.S.Heroes.First(h => h.Alive && h.Owner == me);
        var other = g.S.Heroes.First(h => h.Alive && h.Owner != me);
        Assert.True(g.S.Heroes.IndexOf(other) >= 0);

        // A hero of another player taken over (SetObjectOwner): last in the list whatever his state slot.
        g.ScriptSetHeroOwner(other, me);
        Assert.Equal(other, g.PlayerHeroList(me)[^1]);

        // A hero who leaves and comes back from his old slot goes behind him.
        mine.Alive = false;
        mine.Retreat = 2;
        var back = g.ScriptDeployHero(g.Core.Heroes[mine.DefId], me, new Tile(1, 1, 0));
        Assert.Same(mine, back);
        var list = g.PlayerHeroList(me);
        Assert.Equal(new[] { other, mine }, list.Skip(list.Count - 2));

        // A new hero joins behind both.
        var def = g.Core.Heroes.Values.First(d => d.Class.Length > 0 && d.Class != "HERO_CLASS_NONE" && !d.Id.StartsWith("TEST")
                                                   && g.S.Heroes.All(h => h.DefId != d.Id));
        var fresh = g.ScriptDeployHero(def, me, new Tile(2, 1, 0));
        Assert.Equal(fresh, g.PlayerHeroList(me)[^1]);
        Assert.Equal(mine, g.PlayerHeroList(me)[^2]);
    }
}
