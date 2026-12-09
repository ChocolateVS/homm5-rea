using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>The marketplace's Mail page command (exe vtable 00e0dafc, execute 00430a40).</summary>
[Collection("adv")]
public class MailTests(Fixture f)
{
    [Fact]
    public void SendingMovesTheAmountsAndAnnouncesEachResource()
    {
        var g = f.NewGame();
        var p = g.Current;
        var other = g.S.Players.First(q => q.Index != p.Index && q.Alive);
        p.Purse = new Purse(new Resources(10, 10, 5, 5, 5, 5, 3000));
        other.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 100));
        Assert.Contains(other.Index, g.MailRecipients(p.Index));
        Assert.DoesNotContain(p.Index, g.MailRecipients(p.Index));
        var r = g.Apply(new SendResourcesCmd(other.Index, new[] { 4, 0, 0, 0, 0, 0, 1000 }) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(6, p.Purse[Purse.Wood]);
        Assert.Equal(2000, p.Purse[Purse.Gold]);
        Assert.Equal(4, other.Purse[Purse.Wood]);
        Assert.Equal(1100, other.Purse[Purse.Gold]);
        var ann = r.Events.OfType<TeamResourceReceived>().ToList();
        Assert.Equal(2, ann.Count);
        Assert.All(ann, a => { Assert.Equal(other.Index, a.Player); Assert.Equal(p.Index, a.FromPlayer); });
    }

    [Fact]
    public void MoreThanTheTreasuryOrToOneselfOrOutOfTheGameIsRefused()
    {
        var g = f.NewGame();
        var p = g.Current;
        var other = g.S.Players.First(q => q.Index != p.Index && q.Alive);
        p.Purse = new Purse(new Resources(1, 0, 0, 0, 0, 0, 500));
        Assert.False(g.Apply(new SendResourcesCmd(other.Index, new[] { 0, 0, 0, 0, 0, 0, 501 }) { Player = p.Index }).Ok);
        Assert.False(g.Apply(new SendResourcesCmd(p.Index, new[] { 0, 0, 0, 0, 0, 0, 1 }) { Player = p.Index }).Ok);
        Assert.False(g.Apply(new SendResourcesCmd(other.Index, new[] { -1, 0, 0, 0, 0, 0, 1 }) { Player = p.Index }).Ok);
        other.Alive = false;
        Assert.False(g.Apply(new SendResourcesCmd(other.Index, new[] { 0, 0, 0, 0, 0, 0, 1 }) { Player = p.Index }).Ok);
        Assert.DoesNotContain(other.Index, g.MailRecipients(p.Index));
        Assert.Equal(500, p.Purse[Purse.Gold]);
    }
}
