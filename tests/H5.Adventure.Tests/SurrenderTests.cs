using H5.Adventure.Engine;

namespace H5.Adventure.Tests;

/// <summary>The hot-seat Surrender (0059f810 → execute 0042f460: player vf 0x80 = 004fb800, vf 0x7c(0) then +0x248 = 1).</summary>
[Collection("adv")]
public class SurrenderTests(Fixture f)
{
    [Fact]
    public void ASurrenderingPlayerIsEliminatedAndMarked()
    {
        var g = f.NewGame();
        var p = g.Current;
        var r = g.Apply(new SurrenderCmd { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.False(p.Alive);
        Assert.True(p.Surrendered);
        Assert.DoesNotContain(g.S.Heroes, h => h.Alive && h.Owner == p.Index);
        Assert.DoesNotContain(g.S.Towns, t => t.Owner == p.Index);
        Assert.Contains(r.Events, e => e is PlayerEliminated pe && pe.Player == p.Index);
        // Only the player whose turn it is can send it.
        var other = g.S.Players.First(o => o.Alive && o.Index != g.Current.Index);
        Assert.False(g.Apply(new SurrenderCmd { Player = other.Index }).Ok);
    }
}
