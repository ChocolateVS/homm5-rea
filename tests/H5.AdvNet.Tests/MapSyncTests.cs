using H5.Adventure.Map;
using H5.Net;
using Xunit;

namespace H5.AdvNet.Tests;

/// <summary>
/// MapSync: the clients' map objects and blocked tiles follow the host's (random objects at the start, script edits,
/// spawns), and an in-place resync (AdvNetCommands.Resync) rebuilds a corrupted copy from the host.
/// </summary>
[Collection("netsave")]
public class MapSyncTests
{
    static void AssertMapsMatch(Harness h)
    {
        var want = MapSync.Fingerprint(h.Session.Map);
        foreach (var c in h.Clients) Assert.Equal(want, MapSync.Fingerprint(c.Map.Map));
    }

    [Fact]
    public void ClientsStartWithTheHostsMap() => AssertMapsMatch(new Harness(2));

    [Fact]
    public void HostMapEditsReachTheClients()
    {
        var h = new Harness(2);
        var g = h.Session.Game;
        // The engine calls the map scripts make: move an object, remove one (its tiles unblock), create one.
        int moved = h.Session.Map.Objects.FindIndex(o => o.Kind == ObjectKind.Static && o.Shared.Blocked.Count > 1);
        int removed = h.Session.Map.Objects.FindIndex(o => o.Kind == ObjectKind.Static && o.Shared.Blocked.Count > 1 && o.Index != moved);
        var from = h.Session.Map.Objects[moved].Pos;
        g.ScriptMoveObject(moved, new Tile(from.X + 1, from.Y + 1, from.Floor));
        g.ScriptRemoveObjectAndUnblock(removed);
        var proto = h.Session.Map.Objects[moved];
        g.ScriptAddObject(new MapObject { Kind = ObjectKind.Static, Tag = "AdvMapStatic", Pos = new Tile(from.X + 3, from.Y, from.Floor), Name = "made", SharedPath = proto.SharedPath, Shared = proto.Shared });
        Assert.True(h.Send(0, AdvNetCommands.Chat("map edited")));
        AssertMapsMatch(h);
        Assert.All(h.Clients, c => Assert.Equal("made", c.Map.Map.Objects[^1].Name));
    }

    [Fact]
    public void ResyncRebuildsACorruptedCopy()
    {
        var h = new Harness(2);
        var c = h.Clients[1];
        var o = c.Map.Map.Objects[c.Map.Map.Objects.Count / 2];
        o.Pos = new Tile(o.Pos.X + 2, o.Pos.Y, o.Pos.Floor);
        c.Map.Map.Objects.Add(new MapObject { Name = "stray" });
        c.Map.Map.Floor(0)!.Blocked[5] ^= true;
        c.View.Players[0].Purse[H5.Adventure.State.Purse.Gold] += 999;
        c.MarkDesynced();
        Assert.True(h.Send(1, AdvNetCommands.Resync()));
        Assert.False(c.Desynced);
        Assert.Equal(1, c.Resyncs);
        AssertMapsMatch(h);
        Assert.Equal(H5.AdvNet.JsonDiff.CanonicalHash(h.Session.ViewFor(c.MyPlayer)),
            H5.AdvNet.JsonDiff.CanonicalHash(System.Text.Json.Nodes.JsonNode.Parse(c.View.Serialize())));
        Assert.Equal(0, h.Clients[0].Resyncs);
    }
}
