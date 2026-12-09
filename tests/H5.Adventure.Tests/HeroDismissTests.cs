using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The hero screen's dismiss: CRemoveObjectCmd (0042d080) → the owner's hero death 004fe5b0 without a killer → hero
/// vf 0x1d4 (the flee handler's one-creature army), 004fe000, and the pool takes the same hero object back.
/// </summary>
[Collection("adv")]
public class HeroDismissTests(Fixture f)
{
    [Fact]
    public void ADismissedHeroKeepsHimselfForARehireWithOneCreature()
    {
        var g = f.NewGame();
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index && g.CanDismiss(x));
        h.Artifacts.Add("SWORD_OF_RUINS");
        h.Level = 7;
        var r = g.Apply(new DismissHeroCmd(h.Id) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.False(h.Alive);
        Assert.Contains(r.Events, e => e is HeroRemoved { Reason: "dismissed" } hr && hr.HeroId == h.Id);
        Assert.Single(h.Army.Live());
        Assert.Contains(h.DefId, g.S.HeroPool);
        // The rehire is the same object: level and artifacts kept (004fec50).
        var back = g.TavernHeroPreview(h.DefId, p.Index, h.Pos);
        Assert.Same(h, back);
        Assert.Equal(7, back.Level);
        Assert.Contains("SWORD_OF_RUINS", back.Artifacts);
    }

    // 006c5380: the dismiss is enabled by the pool's vf 0x3c alone — even the last hero of a player without a town.
    [Fact]
    public void TheLastHeroOfAPlayerWithoutATownCanBeDismissed()
    {
        var g = f.NewGame();
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index && g.CanDismiss(x));
        foreach (var o in g.S.Heroes.Where(x => x.Alive && x.Owner == p.Index && x != h)) o.Alive = false;
        foreach (var t in g.S.Towns.Where(t => t.Owner == p.Index)) t.Owner = -1;
        Assert.True(g.CanDismiss(h));
    }
}
