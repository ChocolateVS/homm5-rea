using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The creature info screen's dismiss (007896a0 button 4, enabled by provider vf 0x1c = 0078b240 → army vf 0x18) and
/// CDismissCreatureCmd 00427c40: a hero keeps its last stack (00b4d830 / 0045a320), a town garrison does not (00458480).
/// </summary>
[Collection("adv")]
public class DismissCreatureTests(Fixture f)
{
    [Fact]
    public void AHeroKeepsItsLastStack()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        for (int i = 0; i < h.Army.Length; i++) h.Army[i] = null;
        h.Army[0] = new Stack("CREATURE_PEASANT", 10);
        h.Army[3] = new Stack("CREATURE_ARCHER", 5);
        Assert.True(g.CanDismissCreature(h.Id, -1, 3));
        var r = g.Apply(new DismissCreatureCmd(h.Id, -1, 3) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Null(h.Army[3]);
        Assert.False(g.CanDismissCreature(h.Id, -1, 0));
        Assert.False(g.Apply(new DismissCreatureCmd(h.Id, -1, 0) { Player = g.Current.Index }).Ok);
        Assert.Equal(10, h.Army[0]!.Count);
        Assert.False(g.CanDismissCreature(h.Id, -1, 1));            // an empty slot
    }

    [Fact]
    public void ATownGarrisonCanBeEmptied()
    {
        var g = f.NewGame();
        var t = g.S.Towns.First(x => x.Owner == g.Current.Index);
        for (int i = 0; i < t.Garrison.Length; i++) t.Garrison[i] = null;
        t.Garrison[2] = new Stack("CREATURE_PEASANT", 7);
        Assert.True(g.CanDismissCreature(-1, t.Object, 2));
        var r = g.Apply(new DismissCreatureCmd(-1, t.Object, 2) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(0, t.Garrison.StackCount());
    }

    [Fact]
    public void OnlyTheOwnerDismisses()
    {
        var g = f.NewGame();
        var other = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner != g.Current.Index);
        if (other == null) return;
        other.Army[5] = new Stack("CREATURE_PEASANT", 1);
        other.Army[6] = new Stack("CREATURE_PEASANT", 1);
        Assert.False(g.Apply(new DismissCreatureCmd(other.Id, -1, 5) { Player = g.Current.Index }).Ok);
    }
}
