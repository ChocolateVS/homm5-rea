using System.Text.Json.Nodes;
using H5.AdvNet;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.AdvNet.Tests;

/// <summary>
/// Objectives over the network: each client's view holds only its own player's objectives, an objective's state
/// change reaches only its player, and the replicas stay equal to the host's view of them.
/// </summary>
public class ObjectivesNetTests
{
    [Fact]
    public void EachClientSeesAndHearsOnlyItsOwnObjectives()
    {
        var h = new Harness(2);
        var full = h.Session.Game.S;
        int p0 = h.Session.MapPlayerOf(0), p1 = h.Session.MapPlayerOf(1);
        Assert.Contains(full.Objectives!, o => o.Player == p1);
        var v0 = AdvState.Deserialize(ViewFilter.ViewFor(full, h.Session.Map, p0).ToJsonString());
        Assert.NotEmpty(v0.Objectives!);
        Assert.All(v0.Objectives!, o => Assert.Equal(p0, o.Player));

        var events = new List<AdvEvent> { new ObjectiveChanged(p1, "x", 0, 1, 3, true), new ObjectiveChanged(p0, "y", 0, 1, 3, true) };
        var filtered = ViewFilter.EventsFor(events, full, h.Session.Map, p0, -1, new Dictionary<int, (int, H5.Adventure.Map.Tile)>());
        Assert.Equal(p0, ((ObjectiveChanged)Assert.Single(filtered)).Player);
    }

    [Fact]
    public void TheDayCheckIsReplicatedToItsPlayerOnly()
    {
        var h = new Harness(2);
        var g = h.Session.Game;
        int p0 = h.Session.MapPlayerOf(0), p1 = h.Session.MapPlayerOf(1);
        // A2M1 sets DieInWeekWithoutTowns: the day check of day 2 completes each player's implicit objective.
        Assert.Contains(g.S.Objectives!, o => o.Player == p0 && o.Name == H5.Adventure.Engine.Adventure.CaptureTownInWeekName);
        for (int guard = 0; guard < 8 && g.S.Day < 2; guard++)
        {
            var active = h.Clients.First(c => c.IsMyTurn);
            Assert.True(h.Send(active.MySide, AdvNetCommands.Adv(new EndTurnCmd())), string.Join("; ", h.Rejections));
        }
        Assert.Equal(2, g.S.Day);
        Assert.Equal(H5.Adventure.Engine.Adventure.ObjCompleted, g.Objective(H5.Adventure.Engine.Adventure.CaptureTownInWeekName, p0)!.State);
        IEnumerable<JsonNode> Objective(int side) => h.Received[side].SelectMany(u => u.Events["events"]!.AsArray())
            .Where(e => (string?)e!["$t"] == "objective")!;
        Assert.Contains(Objective(0), e => (int?)e["Player"] == p0);
        Assert.DoesNotContain(Objective(0), e => (int?)e["Player"] == p1);
        Assert.Contains(Objective(1), e => (int?)e["Player"] == p1);
        Assert.DoesNotContain(Objective(1), e => (int?)e["Player"] == p0);
        foreach (var c in h.Clients)
        {
            Assert.False(c.Desynced);
            Assert.Equal(JsonDiff.CanonicalHash(ViewFilter.ViewFor(g.S, h.Session.Map, c.MyPlayer)), JsonDiff.CanonicalHash(JsonNode.Parse(c.View.Serialize())));
            Assert.Equal(H5.Adventure.Engine.Adventure.ObjCompleted, c.View.Objectives!.Single(o => o.Name == H5.Adventure.Engine.Adventure.CaptureTownInWeekName).State);
        }
    }
}
