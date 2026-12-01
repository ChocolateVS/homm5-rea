using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>The hero screen's artifact moves: CSwapMoveArtifactCmd (00431060) and the bag container (00ca83f0 / 00ca84f0 / 00ca80d0).</summary>
[Collection("adv")]
public class HeroArtifactMoveTests(Fixture f)
{
    static (Engine.Adventure G, HeroState H) Hero(Fixture f)
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.Artifacts.Clear();
        h.Bag = HeroState.NewBag();
        h.ArtifactInstances.Clear();
        return (g, h);
    }

    static string Of(Engine.Adventure g, string slot, int skip = 0) =>
        g.Core.Artifacts.Values.Where(a => a.Slot == slot).Select(a => a.Id).Skip(skip).First();

    static int B(int row, int col) => Engine.Adventure.BagSlot(row, col);

    [Fact]
    public void BagKeepsTwoRowsOfFiveAndFillsTheEmptierRow()
    {
        var (g, h) = Hero(f);
        var arts = g.Core.Artifacts.Values.Where(a => a.Slot == "PRIMARY").Select(a => a.Id).Take(3).ToList();
        foreach (var a in arts) Engine.Adventure.BagAdd(h, a);
        // 00ca8360: the row with fewer artifacts (first of equals) gets the artifact at its first empty entry.
        Assert.Equal(new string?[] { arts[0], arts[2], null, null, null }, h.Bag[0]);
        Assert.Equal(new string?[] { arts[1], null, null, null, null }, h.Bag[1]);
        Assert.True(Engine.Adventure.BagRemove(h, arts[2]));
        Assert.Equal(new string?[] { arts[0], null, null, null, null }, h.Bag[0]);   // a minimum-length row keeps the hole
    }

    [Fact]
    public void BagPutShiftsTowardsTheNearestHole()
    {
        var (g, h) = Hero(f);
        var a = g.Core.Artifacts.Values.Where(x => x.Slot == "PRIMARY").Select(x => x.Id).Take(4).ToList();
        h.Bag[0] = new() { a[0], a[1], null, null, null };
        Engine.Adventure.BagPut(h, 0, 0, a[2]);
        // 00ca92b0 → 00ca8950 (right): a[0], a[1] step right into the hole.
        Assert.Equal(new string?[] { a[2], a[0], a[1], null, null }, h.Bag[0]);
    }

    [Fact]
    public void DoubleClickPathWearsFromBagAndSwapsBack()
    {
        var (g, h) = Hero(f);
        int p = g.Current.Index;
        var helm1 = Of(g, "HEAD");
        var helm2 = Of(g, "HEAD", 1);
        Engine.Adventure.BagAdd(h, helm1);
        // Bag → Helm (paper-doll 0), the screen's swap flag set for a paper-doll target.
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, B(0, 0), 0, true) { Player = p }).Ok);
        Assert.Equal(helm1, g.DollAt(h, 0));
        Assert.Empty(h.Backpack);
        Engine.Adventure.BagAdd(h, helm2);
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, B(0, 0), 0, true) { Player = p }).Ok);
        Assert.Equal(helm2, g.DollAt(h, 0));
        Assert.Equal(new[] { helm1 }, h.Backpack);
        // Unequip: paper doll → bag row 0, column 0 (006c6790 target 0x400), no swap.
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, 0, B(0, 0), false) { Player = p }).Ok);
        Assert.Null(g.DollAt(h, 0));
        Assert.Equal(2, h.Backpack.Count);
    }

    [Fact]
    public void WrongPaperDollPositionAndNonSwapToDollAreRefused()
    {
        var (g, h) = Hero(f);
        int p = g.Current.Index;
        var helm = Of(g, "HEAD");
        Engine.Adventure.BagAdd(h, helm);
        Assert.False(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, B(0, 0), 1, true) { Player = p }).Ok);   // Necklace position
        Assert.False(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, B(0, 0), 0, false) { Player = p }).Ok);  // no swap flag
        Assert.Equal(new[] { helm }, h.Backpack);
    }

    [Fact]
    public void RingsFillRing1ThenRing2()
    {
        var (g, h) = Hero(f);
        int p = g.Current.Index;
        var r1 = Of(g, "FINGER");
        var r2 = Of(g, "FINGER", 1);
        Engine.Adventure.BagAdd(h, r1);
        Engine.Adventure.BagAdd(h, r2);
        Assert.Equal(7, g.DollPositionFor(h, r1, false));
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, B(0, 0), 7, true) { Player = p }).Ok);
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, B(1, 0), 8, true) { Player = p }).Ok);
        Assert.Equal(r1, g.DollAt(h, 7));
        Assert.Equal(r2, g.DollAt(h, 8));
        Assert.Equal(-1, g.DollPositionFor(h, Of(g, "FINGER", 2), false));
        Assert.Equal(7, g.DollPositionFor(h, Of(g, "FINGER", 2), true));
        // Dropping a ring on Ring_1 swaps it with the ring there.
        var r3 = Of(g, "FINGER", 2);
        Engine.Adventure.BagAdd(h, r3);
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, B(0, 0), 7, true) { Player = p }).Ok);
        Assert.Equal(r3, g.DollAt(h, 7));
        Assert.Equal(r2, g.DollAt(h, 8));
        Assert.Equal(new[] { r1 }, h.Backpack);
        // Taking Ring_1 off leaves Ring_2's ring where it is (fixed worn positions); a ring then fills Ring_1.
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, 7, B(0, 0), false) { Player = p }).Ok);
        Assert.Null(g.DollAt(h, 7));
        Assert.Equal(r2, g.DollAt(h, 8));
        Assert.Equal(7, g.DollPositionFor(h, r1, false));
    }

    [Fact]
    public void BoundArtifactStaysWithItsHero()
    {
        var (g, h) = Hero(f);
        int p = g.Current.Index;
        var other = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Id != h.Id && x.Owner == p);
        if (other == null) return;
        other.Pos = h.Pos;
        var helm = Of(g, "HEAD");
        Engine.Adventure.BagAdd(h, helm);
        h.BoundArtifacts.Add(helm);
        var r = g.Apply(new SwapMoveArtifactCmd(h.Id, other.Id, B(0, 0), B(0, 0), false) { Player = p });
        Assert.False(r.Ok);
        h.BoundArtifacts.Clear();
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, other.Id, B(0, 0), B(0, 0), false) { Player = p }).Ok);
        Assert.Contains(helm, other.Backpack);
    }

    [Fact]
    public void OldSaveFlatBackpackLoadsIntoTheBagInAddOrder()
    {
        var (g, h) = Hero(f);
        var a = g.Core.Artifacts.Values.Where(x => x.Slot == "PRIMARY").Select(x => x.Id).Take(3).ToList();
        // The save format before the two-row bag: the hero object has a flat "Backpack" and no Bag / BoundArtifacts / RingOnSecond.
        var root = System.Text.Json.Nodes.JsonNode.Parse(g.S.Serialize())!;
        var hero = root["Heroes"]!.AsArray().First(x => (int)x!["Id"]! == h.Id)!.AsObject();
        foreach (var k in new[] { "Bag", "BoundArtifacts", "RingOnSecond" }) Assert.True(hero.Remove(k), k);
        hero["Backpack"] = new System.Text.Json.Nodes.JsonArray(a.Select(x => (System.Text.Json.Nodes.JsonNode?)x).ToArray());
        Assert.DoesNotContain("\"Bag\"", hero.ToJsonString());
        var loaded = AdvState.Deserialize(root.ToJsonString());
        var lh = loaded.Hero(h.Id)!;
        // FUN_00ca8360 in order: rows of fewest artifacts, first empty entry.
        Assert.Equal(new string?[] { a[0], a[2], null, null, null }, lh.Bag[0]);
        Assert.Equal(new string?[] { a[1], null, null, null, null }, lh.Bag[1]);
        Assert.Equal(new[] { a[0], a[2], a[1] }, lh.Backpack);
        // Written back in the new format only.
        Assert.DoesNotContain("\"Backpack\"", loaded.Serialize());
    }
}
