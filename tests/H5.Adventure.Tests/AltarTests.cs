using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>Sacrificial Altar (exe 00b00e30 / 00b01120) and the experience modifier rule of the sacrifice buildings.</summary>
[Collection("adv")]
public class AltarTests(Fixture f)
{
    [Fact]
    public void AltarTurnsHitPointsTimesThreeAndArtifactGoldIntoModifiedExperience()
    {
        var g = f.NewGame("A2M13");
        var altar = g.Map.Objects.First(o => o.Shared.Type == Engine.Adventure.SacrificialAltar);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.Perks.Clear();
        h.Skills.Clear();
        h.Artifacts.Clear();
        h.Bag = global::H5.Adventure.State.HeroState.NewBag();
        h.Specialization = "";
        Array.Fill(h.Army, null);
        h.Army[0] = new Stack("CREATURE_PEASANT", 10);
        h.Army[1] = new Stack("CREATURE_ARCHER", 4);
        int hp = f.Core.Creatures["CREATURE_PEASANT"].Health;
        Assert.Equal(hp * 6 * 3, g.AltarCreatureExperience(h, "CREATURE_PEASANT", 6));
        // Basic Learning: +5 % through hero +0x19c (FUN_00b4bbb0), unlike the Inferno pit.
        h.Skills.Add(new SkillEntry("HERO_SKILL_LEARNING", Mastery.Basic));
        long before = h.Experience;
        int luck = h.NextBattleLuck;
        var r = g.Apply(new SacrificeCreatureOnAltarCmd(h.Id, altar.Index, 0, 6) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(4, h.Army[0]!.Count);
        // The altar's first sacrifice ever: 00af9a10 with morale 0, luck 2 (until the next battle), then +0xe8 set.
        Assert.Equal(luck + 2, h.NextBattleLuck);
        Assert.True(g.S.Obj(altar.Index).AltarBlessed);
        int exp = hp * 6 * 3;
        Assert.Equal(before + exp * 5 / 100 + exp, h.Experience);
        Assert.False(g.Apply(new SacrificeCreatureOnAltarCmd(h.Id, altar.Index, 1, 5) { Player = g.Current.Index }).Ok);
        // The whole stack goes; even the last one (no army check in 00b00e30).
        Assert.True(g.Apply(new SacrificeCreatureOnAltarCmd(h.Id, altar.Index, 1, 4) { Player = g.Current.Index }).Ok);
        Assert.True(g.Apply(new SacrificeCreatureOnAltarCmd(h.Id, altar.Index, 0, 4) { Player = g.Current.Index }).Ok);
        Assert.Equal(0, h.Army.StackCount());
        Assert.Equal(luck + 2, h.NextBattleLuck);   // later sacrifices give no luck
        // Artifact: trunc(gold cost × SacrificialAltar_ArtifactCostOfGoldToExpCoef): stock 0.5, MMH55 0.250001 (a float).
        var art = f.Core.Artifacts.Values.First(a => a.CostOfGold > 1000);
        global::H5.Adventure.Engine.Adventure.BagAdd(h, art.Id);
        Assert.Equal((int)(art.CostOfGold * (double)DataFixture.Pick(0.5f, 0.250001f)), g.AltarArtifactExperience(art.Id));
        Assert.False(g.Apply(new SacrificeArtifactOnAltarCmd(h.Id, altar.Index, Engine.Adventure.BagSlot(1, 0)) { Player = g.Current.Index }).Ok);
        Assert.True(g.Apply(new SacrificeArtifactOnAltarCmd(h.Id, altar.Index, Engine.Adventure.BagSlot(0, 0)) { Player = g.Current.Index }).Ok);
        Assert.Empty(h.Backpack);
        // Only at an altar.
        var other = g.Map.Objects.First(o => o.Shared.Type != Engine.Adventure.SacrificialAltar);
        h.Army[0] = new Stack("CREATURE_PEASANT", 1);
        Assert.False(g.Apply(new SacrificeCreatureOnAltarCmd(h.Id, other.Index, 0, 1) { Player = g.Current.Index }).Ok);
    }

    [Fact]
    public void AnAltarBlessesOnlyItsFirstSacrificeEvenForAnotherHero()
    {
        var g = f.NewGame("A2M13");
        var altar = g.Map.Objects.First(o => o.Shared.Type == Engine.Adventure.SacrificialAltar);
        var heroes = g.S.Heroes.Where(x => x.Alive && x.Owner == g.Current.Index).Take(2).ToList();
        if (heroes.Count < 2) heroes.Add(Fixture.SecondHero(g, heroes[0]));   // A2M13 starts with one hero a player
        foreach (var x in heroes) x.Army[0] = new Stack("CREATURE_PEASANT", 5);
        var a = heroes[0];
        a.VisitedSinceBattle.Add(altar.Index);   // already holds an effect of the altar's key: nothing added …
        int la = a.NextBattleLuck;
        Assert.True(g.Apply(new SacrificeCreatureOnAltarCmd(a.Id, altar.Index, 0, 1) { Player = g.Current.Index }).Ok);
        Assert.Equal(la, a.NextBattleLuck);
        Assert.True(g.S.Obj(altar.Index).AltarBlessed);   // … but the altar's flag is set all the same
        var b = heroes[1];
        int lb = b.NextBattleLuck;
        Assert.True(g.Apply(new SacrificeCreatureOnAltarCmd(b.Id, altar.Index, 0, 1) { Player = g.Current.Index }).Ok);
        Assert.Equal(lb, b.NextBattleLuck);
    }

    [Fact]
    public void AltarOffersCreaturesToEvilRacesAndArtifactsToTheOthers()
    {
        // 005a5d90: hero vf 0x254 in 0045a0e0's group 2 → creature screen 007b7050, else the artifact page (0062d770).
        foreach (var (town, creatures) in new[] { ("TOWN_HEAVEN", false), ("TOWN_PRESERVE", false), ("TOWN_ACADEMY", false), ("TOWN_FORTRESS", false),
                     ("TOWN_DUNGEON", true), ("TOWN_NECROMANCY", true), ("TOWN_INFERNO", true), ("TOWN_STRONGHOLD", true) })
        {
            var h = new HeroState { Town = town };
            Assert.Equal(creatures, Engine.Adventure.AltarTakesCreatures(h));
        }
    }
}
