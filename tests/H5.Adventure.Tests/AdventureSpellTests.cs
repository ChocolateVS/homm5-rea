using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

[Collection("adv")]
public class AdventureSpellTests(Fixture f)
{
    static (Engine.Adventure G, HeroState H) Setup(Fixture f, string spell)
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && x.Army.StackCount() >= 1);
        h.Spells.Add(spell);
        h.Mana = 100;
        h.MovePoints = h.MaxMovePoints;
        return (g, h);
    }

    [Fact]
    public void SpellCostsComeFromTheSpellData()
    {
        // TrainedCost: stock 15/20/0/4; MMH55-Index.pak DimensionDoor.xdb 25, Town_Portal.xdb 20, Summon_Boat.xdb 5.
        var g = f.NewGame();
        Assert.Equal(DataFixture.Pick(15, 25), g.AdventureSpellCost(Engine.Adventure.SpellDimensionDoor));
        Assert.Equal(20, g.AdventureSpellCost(Engine.Adventure.SpellTownPortal));
        Assert.Equal(0, g.AdventureSpellCost(Engine.Adventure.SpellSummonCreatures));
        Assert.Equal(DataFixture.Pick(4, 5), g.AdventureSpellCost(Engine.Adventure.SpellSummonBoat));
    }

    /// <summary>
    /// The adventure cast pays 00b4c430 → 008647d0 → 00a34740: the week (00bcddf0), a worn Ring of Magi / 2, then
    /// Arcane Training chop(min(cost · 0.8f, cost − 1)).
    /// </summary>
    [Fact]
    public void AdventureCastCostFollowsTheExeChain()
    {
        var g = f.NewGame();
        var h = new HeroState { Town = "TOWN_ACADEMY" };
        const string dd = Engine.Adventure.SpellDimensionDoor;
        int b = DataFixture.Pick(15, 25);
        g.S.MoonWeek = "WEEK_OF_NOTHING";
        Assert.Equal(b, g.AdventureSpellCost(h, dd));
        h.Perks.Add("HERO_SKILL_ARCANE_TRAINING");
        Assert.Equal((int)Math.Min(b * (double)0.8f, b - 1), g.AdventureSpellCost(h, dd));    // 12 / 20
        h.Artifacts.Add("RING_OF_MAGI");
        Assert.Equal((int)Math.Min(b / 2 * (double)0.8f, b / 2 - 1), g.AdventureSpellCost(h, dd));   // 7 → 5 / 12 → 9
        h.Perks.Clear();
        g.S.MoonWeek = "WEEK_OF_MAGIC";
        Assert.Equal(b / 2 / 2, g.AdventureSpellCost(h, dd));
        Assert.Equal(b, g.AdventureSpellCost(dd));   // the record's cost
    }

    /// <summary>The cast takes that cost from the hero's mana (008656e0 via 008647d0).</summary>
    [Fact]
    public void InstantTravelChargesTheModifiedCost()
    {
        var (g, h) = Setup(f, Engine.Adventure.SpellDimensionDoor);
        g.S.MoonWeek = "WEEK_OF_NOTHING";
        h.Artifacts.Add("RING_OF_MAGI");
        var floor = g.Map.Floor(h.Pos.Floor)!;
        Tile? target = null;
        for (int dy = -8; dy <= 8 && target == null; dy++)
            for (int dx = -8; dx <= 8 && target == null; dx++)
            {
                var t = new Tile(h.Pos.X + dx, h.Pos.Y + dy, h.Pos.Floor);
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) >= 2 && g.CanDimensionDoorTo(h, t)) target = t;
            }
        Assert.NotNull(target);
        int mana = h.Mana, cost = g.AdventureSpellCost(h, Engine.Adventure.SpellDimensionDoor);
        Assert.True(cost < g.AdventureSpellCost(Engine.Adventure.SpellDimensionDoor));
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellDimensionDoor, target) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(mana - cost, h.Mana);
    }

    [Fact]
    public void FlatCostMatchesSideAndDiagonalSteps()
    {
        Assert.Equal(800, Engine.Adventure.FlatMoveCost(new Tile(0, 0, 0), new Tile(8, 0, 0)));
        Assert.Equal(141 * 5 + 100, Engine.Adventure.FlatMoveCost(new Tile(0, 0, 0), new Tile(5, 6, 0)));
    }

    [StockFact]
    public void InstantTravelMovesWithinRangeAndCostsHalfTheDay()
    {
        var (g, h) = Setup(f, Engine.Adventure.SpellDimensionDoor);
        var p = g.S.Players.First(x => x.Index == h.Owner);
        var floor = g.Map.Floor(h.Pos.Floor)!;
        // Any explored free tile 3..8 steps away.
        Tile? target = null;
        for (int dy = -8; dy <= 8 && target == null; dy++)
            for (int dx = -8; dx <= 8 && target == null; dx++)
            {
                var t = new Tile(h.Pos.X + dx, h.Pos.Y + dy, h.Pos.Floor);
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) >= 3 && g.CanDimensionDoorTo(h, t)) target = t;
            }
        Assert.NotNull(target);
        int mana = h.Mana, move = h.MovePoints;
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellDimensionDoor, target) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(target, h.Pos);
        Assert.Equal(mana - 15, h.Mana);
        Assert.Equal(move - h.MaxMovePoints / 2, h.MovePoints);
        Assert.Contains(r.Events, e => e is AdventureSpellCast);
        Assert.True(p.Explored[target!.Value.Floor][target.Value.Y * floor.Width + target.Value.X]);
    }

    [Fact]
    public void InstantTravelRejectsOutOfRangeAndLeavesStateUnchanged()
    {
        var (g, h) = Setup(f, Engine.Adventure.SpellDimensionDoor);
        var far = new Tile(h.Pos.X + 9, h.Pos.Y, h.Pos.Floor);
        var before = g.S.ComputeHash();
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellDimensionDoor, far) { Player = g.Current.Index });
        Assert.False(r.Ok);
        Assert.Equal(before, g.S.ComputeHash());
    }

    [Fact]
    public void TownPortalGoesToTheNearestOwnTownAndSpendsAllMovement()
    {
        var (g, h) = Setup(f, Engine.Adventure.SpellTownPortal);
        var town = g.PortalTown(h)!;
        // Step away from the entrance so the portal has somewhere to go.
        var entrance = g.EntranceOf(town);
        if (h.Pos == entrance)
        {
            var f0 = g.Map.Floor(h.Pos.Floor)!;
            for (int d = 1; d < 6 && h.Pos == entrance; d++)
                foreach (var t in new[] { new Tile(entrance.X + d, entrance.Y, entrance.Floor), new Tile(entrance.X, entrance.Y - d, entrance.Floor) })
                    if (f0.InBounds(t.X, t.Y) && !f0.IsBlocked(t.X, t.Y) && !f0.IsWater(t.X, t.Y)) { h.Pos = t; break; }
        }
        Assert.NotEqual(entrance, h.Pos);
        h.InTown = -1;   // stepped out of the town by hand
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellTownPortal) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(entrance, h.Pos);
        Assert.Equal(0, h.MovePoints);
        Assert.Equal(80, h.Mana);
    }

    [Fact]
    public void TownPortalCannotBeCastFromATown()
    {
        // 008652f0 case 0x33: hero vf 0x1c (008e50e0, field −0x40 = CHero +0x17c, the town the hero stands in) must be 0.
        var (g, h) = Setup(f, Engine.Adventure.SpellTownPortal);
        var town = g.PortalTown(h)!;
        h.Pos = g.EntranceOf(town);
        h.InTown = town.Object;
        int mana = h.Mana, move = h.MovePoints;
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellTownPortal) { Player = g.Current.Index });
        Assert.False(r.Ok);
        Assert.Equal(mana, h.Mana);
        Assert.Equal(move, h.MovePoints);
    }

    [Fact]
    public void TownPortalPicksTheSmallestSquaredDistanceWithFloorDepth()
    {
        // 00ccf6e0: the owner's town list (player vf 0xc4), each town's entrance (town vf 0xc4) against the hero's cell.
        var (g, h) = Setup(f, Engine.Adventure.SpellTownPortal);
        foreach (var t in g.S.Towns) t.Owner = h.Owner;
        int depth = g.Db.Stats.Root.Element("adventure")!.Int("DepthBetweenFloors", 10);
        long D(TownState t)
        {
            var e = g.EntranceOf(t);
            long dx = e.X - h.Pos.X, dy = e.Y - h.Pos.Y, dz = (long)depth * (e.Floor - h.Pos.Floor);
            return dx * dx + dy * dy + dz * dz;
        }
        var list = g.TownsOf(h.Owner).ToList();
        long min = list.Min(D);
        Assert.Same(list.First(t => D(t) == min), g.PortalTown(h));
        // Standing at a town's entrance, that town is the one (its distance is 0), whatever its position.
        foreach (var t in list)
        {
            h.Pos = g.EntranceOf(t);
            Assert.Equal(0, D(g.PortalTown(h)!));
        }
    }

    /// <summary>The cast (008656e0 case 0xea) only opens the screen; each move (CSummonCreaturesCmd 0042afb0) costs a mana a
    /// creature (00864b30) and the first one also the move cost, 75% of the maximum (00864830).</summary>
    [Fact]
    public void SummonCreaturesOpensTheScreenAndEachMoveIsPaidOnItsOwn()
    {
        var (g, h) = Setup(f, Engine.Adventure.SpellSummonCreatures);
        var town = g.PortalTown(h)!;
        Array.Fill(town.Garrison, null);
        foreach (var x in g.S.Heroes.Where(x => x.Garrisoned && x.InTown == town.Object)) { x.Garrisoned = false; x.InTown = -1; }
        var creature = h.Army.Live().First().Creature;
        int dst = Array.FindIndex(h.Army, s => s is { Count: > 0 } && s.Creature == creature);
        var src = town.Garrison[2] = new Stack(creature, 7);
        int before = h.Army[dst]!.Count, mana = h.Mana, move = h.MovePoints;
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellSummonCreatures) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is SummonCreaturesScreen ss && ss.HeroId == h.Id && ss.TownObject == town.Object);
        Assert.Same(src, town.Garrison[2]);
        Assert.Equal(move, h.MovePoints);
        Assert.Equal(mana, h.Mana);   // the spell's TrainedCost is 0 in both data sets: the cast takes no mana
        // duration[0]: 0.75 in TotE 3.1, 0 in MMH 5.5 (no move cost there).
        int cost = (int)(h.MaxMovePoints * (float)g.Db.Core.Spell(Engine.Adventure.SpellSummonCreatures)!.Duration[0].Base);
        r = g.Apply(new SummonCreaturesCmd(h.Id, town.Object, 2, dst, 3, true) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(4, src.Count);
        Assert.Equal(before + 3, h.Army[dst]!.Count);
        Assert.Equal(mana - 3, h.Mana);
        Assert.Equal(move - cost, h.MovePoints);
        r = g.Apply(new SummonCreaturesCmd(h.Id, town.Object, 2, dst, 4, false) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Null(town.Garrison[2]);
        Assert.Equal(before + 7, h.Army[dst]!.Count);
        Assert.Equal(mana - 7, h.Mana);
        Assert.Equal(move - cost, h.MovePoints);
        h.Mana = 0;
        town.Garrison[0] = new Stack(creature, 2);
        Assert.False(g.Apply(new SummonCreaturesCmd(h.Id, town.Object, 0, dst, 1, false) { Player = g.Current.Index }).Ok);
    }

    [Fact]
    public void SummonCreaturesTakesChosenGarrisonStacksForOneManaEach()
    {
        var (g, h) = Setup(f, Engine.Adventure.SpellSummonCreatures);
        var town = g.S.Towns.First(t => t.Owner == h.Owner);
        Array.Fill(town.Garrison, null);
        var creature = h.Army.Live().First().Creature;
        town.Garrison[2] = new Stack(creature, 7);
        int before = h.Army.Live().Where(s => s.Creature == creature).Sum(s => s.Count);
        int move = h.MovePoints;
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellSummonCreatures, TownObject: town.Object, Stacks: new() { 2 }) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Null(town.Garrison[2]);
        Assert.Equal(before + 7, h.Army.Live().Where(s => s.Creature == creature).Sum(s => s.Count));
        Assert.Equal(100 - 7, h.Mana);
        Assert.Equal(move - h.MaxMovePoints * 3 / 4, h.MovePoints);
    }

    [Fact]
    public void SummonCreaturesMovesTheStackObjects()
    {
        var (g, h) = Setup(f, Engine.Adventure.SpellSummonCreatures);
        var town = g.S.Towns.First(t => t.Owner == h.Owner);
        Array.Fill(town.Garrison, null);
        var own = h.Army.Live().First();
        var other = g.Db.Core.Creatures.Keys.OrderBy(k => k, StringComparer.Ordinal).First(k => h.Army.Live().All(s => s.Creature != k));
        for (int i = 2; i < h.Army.Length; i++) if (!ReferenceEquals(h.Army[i], own)) h.Army[i] = null;
        var same = town.Garrison[1] = new Stack(own.Creature, 3);
        var moved = town.Garrison[4] = new Stack(other, 5);
        g.NumberNewStacks();
        int ownId = own.Id, movedId = moved.Id, ownCount = own.Count;
        Assert.NotEqual(0, movedId);
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellSummonCreatures, TownObject: town.Object, Stacks: new() { 1, 4 }) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        // CTransferCreaturesCmd 0042ae70: a whole stack is given to the hero's army as the object it is (vf 0xc); a stack
        // of that creature already there takes the creatures and stays (004bcad0).
        Assert.Contains(moved, h.Army);
        Assert.Equal(movedId, moved.Id);
        Assert.DoesNotContain(same, h.Army);
        Assert.Equal(ownCount + 3, own.Count);
        Assert.Equal(ownId, own.Id);
        Assert.All(town.Garrison, s => Assert.Null(s));
    }

    /// <summary>
    /// HERO_SKILL_DARK_RITUAL puts SPELL_ABILITY_DARK_RITUAL in the book (00b54770 case 0x47); the cast (008656e0 case
    /// 0x43) needs the whole day's movement and less than full mana, fills the mana (+ 2 · level for
    /// HERO_SPEC_DARK_ACOLYTE) and ends the hero's day.
    /// </summary>
    /// <summary>
    /// 00b54770: each single-entry perk puts its entry in the book with the perk as its source (vf 0xec(entry, perk));
    /// Power of Haste / Stone the mass versions (FUN_00a33eb0(0x18 / 0x19)).
    /// </summary>
    [SkippableTheory]
    [InlineData("HERO_SKILL_HOLY_CHARGE", "SPELL_HOLY_CHARGE")]
    [InlineData("HERO_SKILL_PRAYER", "SPELL_PRAYER")]
    [InlineData("HERO_SKILL_CONSUME_CORPSE", "SPELL_CONSUME_CORPSE")]
    [InlineData("HERO_SKILL_DEMONIC_STRIKE", "SPELL_DEMONIC_STRIKE")]
    [InlineData("HERO_SKILL_DEATH_SCREAM", "SPELL_DEATH_SCREAM")]
    [InlineData("HERO_SKILL_MULTISHOT", "SPELL_MULTISHOT")]
    [InlineData("HERO_SKILL_IMBUE_ARROW", "SPELL_IMBUE_ARROW")]
    [InlineData("HERO_SKILL_MAGIC_BOND", "SPELL_ABILITY_MAGIC_BOND")]
    [InlineData("HERO_SKILL_MELT_ARTIFACT", "SPELL_ABILITY_MELT_ARTIFACT")]
    [InlineData("HERO_SKILL_ENCOURAGE", "SPELL_ENCOURAGE")]
    [InlineData("HERO_SKILL_FIRE_AFFINITY", "SPELL_SUMMON_ELEMENTALS")]
    [InlineData("HERO_SKILL_SPIRIT_LINK", "SPELL_SPIRIT_LINK")]
    [InlineData("HERO_SKILL_COUNTERSPELL", "SPELL_ABILITY_COUNTERSPELL")]
    [InlineData("HERO_SKILL_UNSUMMON", "SPELL_ABILITY_UNSUMMON")]
    [InlineData("HERO_SKILL_TELEPORT_ASSAULT", "SPELL_TELEPORT")]
    [InlineData("HERO_SKILL_SHAKE_GROUND", "SPELL_EARTHQUAKE")]
    [InlineData("HERO_SKILL_REFRESH_RUNE", "SPELL_ABILITY_REFRESH_RUNE")]
    [InlineData("HERO_SKILL_RUNIC_ARMOR", "SPELL_CELESTIAL_SHIELD")]
    [InlineData("HERO_SKILL_POWERFULL_BLOW", "SPELL_EFFECT_POWERFULL_BLOW")]
    [InlineData("HERO_SKILL_POWER_OF_HASTE", "SPELL_MASS_HASTE")]
    [InlineData("HERO_SKILL_POWER_OF_STONE", "SPELL_MASS_STONESKIN")]
    public void SingleEntryPerkPutsItsEntryInTheBook(string perk, string spell)
    {
        var g = f.NewGame();
        Require.That(g.Core.Spell(spell) != null, $"{spell} in this data set");
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && x.Class != "HERO_CLASS_BARBARIAN");
        h.Perks.Remove(perk);
        h.Spells.Remove(spell);
        h.SpellSources.Remove(spell);
        g.ScriptLearnPerk(h, perk);
        Assert.Contains(spell, g.BookSpells(h));
        Assert.Contains(perk, h.SpellSources[spell]);
        Assert.Contains(g.BookEntries(h), e => e.Spell == spell && e.Sources.Contains(perk));
    }

    [Fact]
    public void DarkRitualFillsTheManaForTheDay()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        g.ScriptLearnPerk(h, "HERO_SKILL_DARK_RITUAL");
        Assert.Contains(Engine.Adventure.SpellAbilityDarkRitual, g.BookSpells(h));
        int max = g.MaxMana(h);
        h.Mana = max;
        h.MovePoints = h.MaxMovePoints;
        Assert.False(g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellAbilityDarkRitual) { Player = g.Current.Index }).Ok);
        h.Mana = 0;
        h.MovePoints = h.MaxMovePoints - 1;
        Assert.False(g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellAbilityDarkRitual) { Player = g.Current.Index }).Ok);
        h.MovePoints = h.MaxMovePoints;
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellAbilityDarkRitual) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(max, h.Mana);
        Assert.Equal(0, h.MovePoints);
        Assert.Contains(r.Events, e => e is Message m && m.Key == $"mana_gained:{h.Id}:{max}");
        h.Mana = 1;
        h.MovePoints = h.MaxMovePoints;
        h.Specialization = "HERO_SPEC_DARK_ACOLYTE";
        Assert.True(g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellAbilityDarkRitual) { Player = g.Current.Index }).Ok);
        Assert.Equal(max + 2 * h.Level, h.Mana);
    }

    [Fact]
    public void UnknownSpellIsRejected()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.Spells.Remove(Engine.Adventure.SpellTownPortal);
        var r = g.Apply(new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellTownPortal) { Player = g.Current.Index });
        Assert.False(r.Ok);
    }
}
