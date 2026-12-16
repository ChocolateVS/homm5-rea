using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>
/// The AI's town stay, the creature transformer (exe 00cdef70) and the Arcane Forge (exe 00bc4e80)
/// (docs/rules/AUDIT_AI.md, "Town stay: creature upgrades, dwelling for the hero, Blacksmith").
/// </summary>
[Collection("adv")]
public class AiTownSpecialTests(Fixture f)
{
    static (Engine.Adventure G, TownState T, HeroState H) HeroInOwnTown(Fixture f, string type)
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && !x.Garrisoned);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        t.Type = type;
        h.Pos = g.EntranceOf(t);
        h.InTown = t.Object;
        Array.Fill(h.Army, null);
        return (g, t, h);
    }

    [Fact]
    public void The_transformer_turns_the_stack_that_gains_and_the_army_is_arranged_after()
    {
        // 00cdef70 mode 3: a living stack whose turning raises the player value (004eb790) is turned for real, an undead
        // one cannot be; last 00cddfd0 puts the shooters on 0, 2, 4, … and the rest into the free slots.
        var (g, t, h) = HeroInOwnTown(f, "TOWN_NECROMANCY");
        t.Built[Engine.Adventure.ShrineOfTheNetherworld] = 1;
        t.Built["TB_DWELLING_1"] = 1;
        h.Army[0] = new Stack("CREATURE_PEASANT", 20);
        h.Army[4] = new Stack("CREATURE_SKELETON_ARCHER", 5);
        Assert.Equal("CREATURE_SKELETON", g.TransformQuote(t, h, 0).Target);
        new OriginalAdventureAI().TownCreatureTransformsForTest(g, h, t);
        Assert.Equal("CREATURE_SKELETON_ARCHER", h.Army[0]?.Creature);
        Assert.Equal(("CREATURE_SKELETON", 20), (h.Army[1]?.Creature, h.Army[1]?.Count));
        Assert.Equal(2, h.Army.Live().Count());
    }

    [Fact]
    public void Without_a_transformer_building_only_the_arrangement_runs()
    {
        var (g, t, h) = HeroInOwnTown(f, "TOWN_NECROMANCY");
        t.Built.Remove(Engine.Adventure.ShrineOfTheNetherworld);
        h.Army[0] = new Stack("CREATURE_PEASANT", 20);
        h.Army[4] = new Stack("CREATURE_SKELETON_ARCHER", 5);
        new OriginalAdventureAI().TownCreatureTransformsForTest(g, h, t);
        Assert.Equal("CREATURE_SKELETON_ARCHER", h.Army[0]?.Creature);
        Assert.Equal(("CREATURE_PEASANT", 20), (h.Army[1]?.Creature, h.Army[1]?.Count));
    }

    [Fact]
    public void The_forge_puts_one_free_effect_on_an_academy_stack_and_needs_the_forge_or_the_flag()
    {
        // 00bc4e80: Artificer + the forge (ability 0x16, or the flag); per Academy stack the best single effect is made
        // for real by 00bc40b0 — trade only (the purse covers it here, so it stays), no payment; others get none.
        var (g, t, h) = HeroInOwnTown(f, "TOWN_ACADEMY");
        h.Town = "TOWN_ACADEMY";
        h.Knowledge = 20;
        h.Skills.RemoveAll(s => s.SkillId == Engine.Adventure.ArtificerSkill);
        h.Skills.Add(new SkillEntry(Engine.Adventure.ArtificerSkill, Mastery.Expert));
        h.Army[0] = new Stack("CREATURE_GREMLIN", 20);
        h.Army[1] = new Stack("CREATURE_PEASANT", 10);
        g.Current.Purse = new Purse(new Resources(1000, 1000, 1000, 1000, 1000, 1000, 100000));
        var purse = (int[])g.Current.Purse.R.Clone();
        var ai = new OriginalAdventureAI();

        t.Built.Remove(Engine.Adventure.ArcaneForgeBuilding);
        ai.ForgeMicroArtifactsForTest(g, h, t, flag: false);
        Assert.Null(h.Army[0]!.Artifact);
        ai.ForgeMicroArtifactsForTest(g, h, t, flag: true);
        Assert.Equal(0, t.Level(Engine.Adventure.ArcaneForgeBuilding));   // the trial's purchase is rolled back
        Assert.Equal(purse, g.Current.Purse.R);
        h.Army[0]!.Artifact = null;

        t.Built[Engine.Adventure.ArcaneForgeBuilding] = 1;
        ai.ForgeMicroArtifactsForTest(g, h, t, flag: false);
        var a = h.Army[0]!.Artifact;
        Assert.NotNull(a);
        Assert.Single(a!.Effects);
        Assert.NotEqual(MicroEffect.Wounding, a.Effects[0].Effect);
        Assert.Null(h.Army[1]!.Artifact);
        Assert.Equal(purse, g.Current.Purse.R);
        // 0x00bc5039..0x00bc5209: shell = {1, 3, 4, 2}[(creature + count + order index) & 3]; the gremlins come first.
        int n = g.Core.Creatures["CREATURE_GREMLIN"].Number;
        Assert.Equal(new[] { 1, 3, 4, 2 }[(n + 20 + 0) & 3], a.Shell);

        h.Army[0]!.Artifact = null;
        h.Skills.RemoveAll(s => s.SkillId == Engine.Adventure.ArtificerSkill);
        ai.ForgeMicroArtifactsForTest(g, h, t, flag: true);
        Assert.Null(h.Army[0]!.Artifact);
    }
}
