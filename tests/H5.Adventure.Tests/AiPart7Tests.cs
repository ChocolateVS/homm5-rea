using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>Adventure AI part 7 (docs/rules/AUDIT_AI.md): the Avenger's Guild choice and the remaining GAP rows.</summary>
[Collection("adv")]
public class AiPart7Tests(Fixture f)
{
    static void SetArmy(HeroState h, params (string Creature, int Count)[] stacks)
    {
        for (int i = 0; i < h.Army.Length; i++) h.Army[i] = null;
        for (int i = 0; i < stacks.Length; i++) h.Army[i] = new Stack(stacks[i].Creature, stacks[i].Count);
    }

    [Fact]
    public void Avenger_guild_takes_the_most_valuable_enemy_creatures_then_number_order()
    {
        // 009c3930 / 009c36f0: table by creature number of Σ stack value × avenger coefficient over the other players'
        // heroes; sorted by value descending (stable), allowed creatures taken until the mastery's maximum.
        var g = f.NewGame();
        var st = AdventureAiStats.Load(f.Core);
        var diff = st.Difficulty[g.S.Difficulty];
        var me = g.Current.Index;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        var enemy = g.S.Heroes.First(x => x.Alive && x.Owner != me && x.Owner >= 0);
        var t = g.S.Towns.First();
        t.Type = "TOWN_PRESERVE";
        t.Built[Engine.Adventure.AvengersGuild] = 1;
        h.Town = "TOWN_PRESERVE";
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_AVENGER");
        h.Skills.Add(new SkillEntry("HERO_SKILL_AVENGER", Mastery.Advanced));   // two entries
        h.Kills.Clear();
        foreach (var c in new[] { "CREATURE_PEASANT", "CREATURE_FAMILIAR", "CREATURE_SKELETON", "CREATURE_GREMLIN" })
            h.Kills[c] = 1000;
        foreach (var x in g.S.Heroes.Where(x => x.Owner != me)) SetArmy(x);
        SetArmy(enemy, ("CREATURE_FAMILIAR", 10), ("CREATURE_SKELETON", 50));

        var table = OriginalAdventureAI.AvengerEnemyTable(g, st, diff, me);
        int imp = f.Core.Creatures["CREATURE_FAMILIAR"].Number, skel = f.Core.Creatures["CREATURE_SKELETON"].Number;
        Assert.True(table[imp] > 0 && table[skel] > table[imp]);
        Assert.Equal(0.0, table[f.Core.Creatures["CREATURE_PEASANT"].Number]);
        Assert.Equal(new[] { "CREATURE_SKELETON", "CREATURE_FAMILIAR" }, OriginalAdventureAI.AvengerChoice(g, st, diff, h, t));

        // With one enemy creature the rest is filled with allowed creatures in number order (value 0 entries count).
        SetArmy(enemy, ("CREATURE_SKELETON", 50));
        var fill = new[] { "CREATURE_PEASANT", "CREATURE_FAMILIAR", "CREATURE_GREMLIN" }.OrderBy(c => f.Core.Creatures[c].Number).First();
        Assert.Equal(new[] { "CREATURE_SKELETON", fill }, OriginalAdventureAI.AvengerChoice(g, st, diff, h, t));

        // No guild, another town type or a hero of another town type: nothing.
        h.Town = "TOWN_HEAVEN";
        Assert.Null(OriginalAdventureAI.AvengerChoice(g, st, diff, h, t));
        h.Town = "TOWN_PRESERVE";
        t.Built[Engine.Adventure.AvengersGuild] = 0;
        Assert.Null(OriginalAdventureAI.AvengerChoice(g, st, diff, h, t));
    }
}

[Collection("adv")]
public class AiPart7MoveHeroTests(Fixture f)
{
    [Fact]
    public void MoveHero_target_becomes_the_remembered_target_the_hero_walks_to()
    {
        // 005cef50 → 0042bb10: MoveHero writes the cell into the hero's AI record target (+4); the hero step walks to it
        // (0086b400 → 00868f70) instead of searching.
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && !x.Garrisoned);
        var costs = g.ReachableCosts(h, h.MovePoints);
        var t = costs.Where(kv => kv.Value > 0 && kv.Value <= h.MovePoints && g.ObjectAtTile(kv.Key) == null)
                     .OrderByDescending(kv => kv.Value).First().Key;
        var start = h.Pos;
        h.AiMoveTarget = t;
        var ai = new OriginalAdventureAI();
        var (target, walk) = ai.ScriptTargetForTest(g, h);
        Assert.Null(h.AiMoveTarget);
        Assert.Equal(t, target);
        Assert.NotNull(walk);
        Assert.Equal(t, walk!.Value.Tile);
        Assert.True(walk.Value.Today);
        Assert.Equal(start, h.Pos);   // setting the target does not move the hero
    }
}

[Collection("adv")]
public class AiPart7AttractorTests(Fixture f)
{
    [Fact]
    public void Priority_one_only_adds_the_positive_attractor_value()
    {
        // 00bc5740: priority 1 adds SearchPositiveAttractorValue (+0x218) to the 64-bit value and nothing else — no
        // "will not risk its heroes" test; a refused fight keeps its state.
        var g = f.NewGame();
        var st = AdventureAiStats.Load(f.Core);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && !x.Garrisoned);
        var o = g.Map.Objects.First(x => x.Kind == H5.Adventure.Map.ObjectKind.Monster
                                         && g.S.Objects.TryGetValue(x.Index, out var s) && !s.Removed);
        string name = o.Name;
        if (o.Name.Length == 0) o.Name = "ai7_monster";   // the map may be shared: restored below
        var ai = new OriginalAdventureAI();
        var before = ai.ValueForTest(g, h, o);
        AiAttractor.Set(h.AiAttractors, o.Name, 1);
        var after = ai.ValueForTest(g, h, o);
        o.Name = name;
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Value + st.SearchPositiveAttractorValue, after.Value);
    }
}

[Collection("adv")]
public class AiPart7LinkTownTests(Fixture f)
{
    [Fact]
    public void A_finished_commander_with_summon_creatures_links_its_nearest_town()
    {
        // 00868640 → 0042c330: role 1 only; SPELL_SUMMON_CREATURES known and castable → the 00ccf6e0 town, else none.
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && !x.Garrisoned);
        var ai = new OriginalAdventureAI();
        h.Spells.Remove(Engine.Adventure.SpellSummonCreatures);
        ai.UpdateLinkTown(g, h, HeroRole.Commander);
        Assert.Equal(-1, ai.LinkTown(h.Id));
        h.Spells.Add(Engine.Adventure.SpellSummonCreatures);
        h.Mana = 1000;
        ai.UpdateLinkTown(g, h, HeroRole.Freelancer);
        Assert.Equal(-1, ai.LinkTown(h.Id));
        ai.UpdateLinkTown(g, h, HeroRole.Commander);
        Assert.Equal(g.PortalTown(h)?.Object ?? -1, ai.LinkTown(h.Id));
        Assert.NotEqual(-1, ai.LinkTown(h.Id));
        // Forgetting the spell clears the link at the next finish.
        h.Spells.Remove(Engine.Adventure.SpellSummonCreatures);
        ai.UpdateLinkTown(g, h, HeroRole.Commander);
        Assert.Equal(-1, ai.LinkTown(h.Id));
    }
}
