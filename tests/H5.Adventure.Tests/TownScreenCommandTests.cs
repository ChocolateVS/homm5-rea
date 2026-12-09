using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

[Collection("adv")]
public class TownScreenCommandTests(Fixture f)
{
    static (Engine.Adventure G, HeroState H) HeroOfCurrent(Fixture f)
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && x.Army.StackCount() >= 1);
        return (g, h);
    }

    [Fact]
    public void SwapReordersAHerosSlots()
    {
        var (g, h) = HeroOfCurrent(f);
        int from = Array.FindIndex(h.Army, s => s is { Count: > 0 });
        int to = Array.FindIndex(h.Army, s => s == null);
        var stack = h.Army[from]!;
        var r = g.Apply(new SwapStacksCmd(h.Id, -1, from, h.Id, -1, to) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Null(h.Army[from]);
        Assert.Same(stack, h.Army[to]);
    }

    [Fact]
    public void SwapNeverStripsAHeroOfItsLastStack()
    {
        var (g, h) = HeroOfCurrent(f);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        h.Pos = g.EntranceOf(t);
        while (h.Army.StackCount() > 1) h.Army[Array.FindLastIndex(h.Army, s => s is { Count: > 0 })] = null;
        Array.Fill(t.Garrison, null);
        int slot = Array.FindIndex(h.Army, s => s is { Count: > 0 });
        var r = g.Apply(new SwapStacksCmd(h.Id, -1, slot, -1, t.Object, 0) { Player = g.Current.Index });
        Assert.False(r.Ok);
    }

    /// <summary>CSwapCreaturesCmd 00431d10 exchanges the slots even for the same creature (merging is the screens' other command).</summary>
    [Fact]
    public void SwapExchangesStacksOfTheSameCreature()
    {
        var (g, h) = HeroOfCurrent(f);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        h.Pos = g.EntranceOf(t);
        int slot = Array.FindIndex(h.Army, s => s is { Count: > 0 });
        var mine = h.Army[slot]!;
        Array.Fill(t.Garrison, null);
        var theirs = new Stack(mine.Creature, mine.Count + 5);
        t.Garrison[2] = theirs;
        var r = g.Apply(new SwapStacksCmd(h.Id, -1, slot, -1, t.Object, 2) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Same(theirs, h.Army[slot]);
        Assert.Same(mine, t.Garrison[2]);
    }

    [Fact]
    public void GarrisoningMergesTheTownGarrisonIntoTheHerosArmy()
    {
        var (g, h) = HeroOfCurrent(f);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        h.Pos = g.EntranceOf(t);
        h.InTown = t.Object;
        Array.Fill(t.Garrison, null);
        t.Garrison[0] = new Stack("CREATURE_PEASANT", 7);
        int before = h.Army.Live().Where(s => s.Creature == "CREATURE_PEASANT").Sum(s => s.Count);
        var r = g.Apply(new GarrisonHeroCmd(t.Object, h.Id, true) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.True(h.Garrisoned);
        Assert.Equal(0, t.Garrison.StackCount());
        Assert.Equal(before + 7, h.Army.Live().Where(s => s.Creature == "CREATURE_PEASANT").Sum(s => s.Count));
        Assert.True(g.Apply(new GarrisonHeroCmd(t.Object, h.Id, false) { Player = g.Current.Index }).Ok);
        Assert.False(h.Garrisoned);
    }

    /// <summary>004f4200: fit test 0045add0, then the hero's duplicate stacks combined (0045a900), then refused.</summary>
    [Fact]
    public void GarrisoningCombinesTheHerosDuplicatesBeforeRefusing()
    {
        var (g, h) = HeroOfCurrent(f);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        h.Pos = g.EntranceOf(t);
        h.InTown = t.Object;
        foreach (var x in g.S.Heroes.Where(x => x != h && x.InTown == t.Object)) x.InTown = -1;
        // Seven hero stacks, two of them peasants; the garrison brings two new creatures.
        string[] kinds = ["CREATURE_PEASANT", "CREATURE_ARCHER", "CREATURE_FOOTMAN", "CREATURE_GRIFFIN", "CREATURE_PRIEST", "CREATURE_CAVALIER", "CREATURE_PEASANT"];
        for (int i = 0; i < 7; i++) h.Army[i] = new Stack(kinds[i], 1 + i);
        Array.Fill(t.Garrison, null);
        t.Garrison[0] = new Stack("CREATURE_ANGEL", 2);
        t.Garrison[1] = new Stack("CREATURE_ARCHER", 3);
        Assert.True(g.Apply(new GarrisonHeroCmd(t.Object, h.Id, true) { Player = g.Current.Index }).Ok);
        Assert.Equal(1 + 7, h.Army[0]!.Count);
        Assert.Equal(2 + 3, h.Army[1]!.Count);
        Assert.Equal("CREATURE_ANGEL", h.Army[6]!.Creature);
        Assert.Equal(0, t.Garrison.StackCount());

        // Full again with no duplicates: refused, nothing moves.
        Assert.True(g.Apply(new GarrisonHeroCmd(t.Object, h.Id, false) { Player = g.Current.Index }).Ok);
        t.Garrison[0] = new Stack("CREATURE_BALLISTA_X", 1);
        var r = g.Apply(new GarrisonHeroCmd(t.Object, h.Id, true) { Player = g.Current.Index });
        Assert.False(r.Ok);
        Assert.False(h.Garrisoned);
        Assert.Equal(1, t.Garrison.StackCount());
    }

    /// <summary>
    /// 0045a2c0 → hero army vf 0xc (00b56fc0): a garrison stack with a creature artifact keeps it in a free slot; merged
    /// into a hero stack (004bcad0) it replaces that stack's artifact, whose old one goes to an Academy hero's bag.
    /// </summary>
    [Fact]
    public void GarrisoningKeepsTheGarrisonStacksCreatureArtifacts()
    {
        var (g, h) = HeroOfCurrent(f);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        h.Pos = g.EntranceOf(t);
        h.InTown = t.Object;
        foreach (var x in g.S.Heroes.Where(x => x != h && x.InTown == t.Object)) x.InTown = -1;
        h.Town = "TOWN_ACADEMY";
        h.MicroBag = HeroState.NewMicroBag();
        Array.Fill(h.Army, null);
        var own = new H5.Core.Data.MicroArtifact();
        own.Effects.Add(new H5.Core.Data.MicroArtifactEntry(H5.Core.Data.MicroEffect.Defence, 1));
        h.Army[0] = new Stack("CREATURE_GREMLIN", 5) { Artifact = own };
        var a1 = new H5.Core.Data.MicroArtifact();
        a1.Effects.Add(new H5.Core.Data.MicroArtifactEntry(H5.Core.Data.MicroEffect.Piercing, 1));
        var a2 = new H5.Core.Data.MicroArtifact();
        a2.Effects.Add(new H5.Core.Data.MicroArtifactEntry(H5.Core.Data.MicroEffect.Defence, 2));
        Array.Fill(t.Garrison, null);
        t.Garrison[0] = new Stack("CREATURE_GREMLIN", 3) { Artifact = a1 };
        t.Garrison[1] = new Stack("CREATURE_STONE_GARGOYLE", 2) { Artifact = a2 };
        Assert.True(g.Apply(new GarrisonHeroCmd(t.Object, h.Id, true) { Player = g.Current.Index }).Ok);
        Assert.Equal(8, h.Army[0]!.Count);
        Assert.Same(a1, h.Army[0]!.Artifact);
        Assert.Equal("CREATURE_STONE_GARGOYLE", h.Army[1]!.Creature);
        Assert.Same(a2, h.Army[1]!.Artifact);
        Assert.Contains(own, h.MicroBag.SelectMany(x => x));
    }

    /// <summary>004f58e0: the visiting hero goes into the garrison and the garrison hero comes out as the visitor.</summary>
    [Fact]
    public void GarrisoningSwapsWithTheGarrisonHero()
    {
        var g = f.NewGame();
        var mine = g.S.Heroes.Where(x => x.Alive && x.Owner == g.Current.Index).ToList();
        var a = mine[0];
        var b = mine.Count > 1 ? mine[1] : g.S.Heroes.First(x => x != a);
        b.Owner = a.Owner;
        b.Alive = true;
        var t = g.S.Towns.First(x => x.Owner == a.Owner);
        foreach (var x in g.S.Heroes.Where(x => x.InTown == t.Object)) x.InTown = -1;
        a.Pos = b.Pos = g.EntranceOf(t);
        a.InTown = b.InTown = t.Object;
        b.Garrisoned = true;
        Array.Fill(t.Garrison, null);
        Assert.True(g.Apply(new GarrisonHeroCmd(t.Object, a.Id, true) { Player = g.Current.Index }).Ok);
        Assert.True(a.Garrisoned);
        Assert.False(b.Garrisoned);
    }

    [Fact]
    public void ArtifactsMoveBetweenWornSlotsAndBackpackRespectingSlotCapacity()
    {
        var (g, h) = HeroOfCurrent(f);
        var rings = g.Core.Artifacts.Values.Where(a => a.Slot == "FINGER").Select(a => a.Id).Take(3).ToList();
        h.Artifacts.Clear();
        h.Bag = global::H5.Adventure.State.HeroState.NewBag();
        foreach (var __a in rings) global::H5.Adventure.Engine.Adventure.BagAdd(h, __a);
        int p = g.Current.Index;
        Assert.True(g.Apply(new MoveArtifactCmd(h.Id, rings[0], true, h.Id, false) { Player = p }).Ok);
        Assert.True(g.Apply(new MoveArtifactCmd(h.Id, rings[1], true, h.Id, false) { Player = p }).Ok);
        Assert.False(g.Apply(new MoveArtifactCmd(h.Id, rings[2], true, h.Id, false) { Player = p }).Ok);   // two rings max
        Assert.True(g.Apply(new MoveArtifactCmd(h.Id, rings[0], false, h.Id, true) { Player = p }).Ok);
        Assert.Equal(new[] { rings[1] }, h.Artifacts);
        Assert.Equal(2, h.Backpack.Count);
    }
}

[Collection("adv")]
public class StartRevealTests(Fixture f)
{
    /// <summary>Regression: the adventure client showed only fog because nothing was explored at the start.</summary>
    [Fact]
    public void PlayersStartWithTilesAroundTheirHeroesAndTownsExplored()
    {
        var g = Engine.Adventure.NewGame(f.Db, f.Map("A2M1"), GameSetup.AllPlayers(f.Map("A2M1"), 1, 1)).Game;
        foreach (var p in g.S.Players.Where(p => g.S.Heroes.Any(h => h.Alive && h.Owner == p.Index)))
            Assert.True(p.Explored.Sum(bits => bits.Count(b => b)) > 0, $"player {p.Index} has nothing explored");
    }
}

[Collection("adv")]
public class TavernPoolTests(Fixture f)
{
    /// <summary>Campaign-only heroes (ScenarioHero=true, e.g. GhostFSLord) are never offered in taverns on ordinary maps.</summary>
    [Fact]
    public void TavernPoolExcludesScenarioHeroes()
    {
        var g = f.NewGame();
        Assert.NotEmpty(g.S.HeroPool);
        Assert.DoesNotContain(g.S.HeroPool, id => f.Db.IsScenarioHero(f.Core.Heroes[id]));
        Assert.DoesNotContain("GhostFSLord", g.S.HeroPool);
    }
}
