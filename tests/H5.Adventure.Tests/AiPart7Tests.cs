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

    [SkippableFact]
    public void A_hunter_skips_the_danger_check_while_a_victim_plays()
    {
        // 00866bd0: Behaviour PB_HUNTER (4) for the player and PB_VICTIM (5) for a playing player.
        var g = f.NewGame();
        var ps = g.S.Players.Where(p => p.Alive).Take(2).ToList();
        Require.That(ps.Count == 2, "two playing players");
        var saved = ps.Select(p => g.Map.Players[p.Index].Behaviour).ToList();
        try
        {
            g.Map.Players[ps[0].Index].Behaviour = "PB_HUNTER";
            g.Map.Players[ps[1].Index].Behaviour = "PB_RANDOM";
            Assert.False(OriginalAdventureAI.HunterWithVictim(g, ps[0].Index));
            g.Map.Players[ps[1].Index].Behaviour = "PB_VICTIM";
            Assert.True(OriginalAdventureAI.HunterWithVictim(g, ps[0].Index));
            Assert.False(OriginalAdventureAI.HunterWithVictim(g, ps[1].Index));
        }
        finally
        {
            g.Map.Players[ps[0].Index].Behaviour = saved[0];
            g.Map.Players[ps[1].Index].Behaviour = saved[1];
        }
    }

    [Fact]
    public void A_refused_fight_with_a_priority_2_attractor_is_state_3_with_value_0()
    {
        // 00bc5740: the refused fight (004eee00 → 00bc3af0: (−1, 0)) then priority 2 sets state 3, the value stays 0.
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && !x.Garrisoned);
        var o = g.Map.Objects.First(x => x.Kind == H5.Adventure.Map.ObjectKind.Monster
                                         && g.S.Objects.TryGetValue(x.Index, out var s) && !s.Removed);
        var os = g.S.Obj(o.Index);
        os.Guards.Clear();
        os.Guards.Add(new Stack("CREATURE_PEASANT", 100000));
        string name = o.Name;
        if (o.Name.Length == 0) o.Name = "ai7_monster2";
        var ai = new OriginalAdventureAI();
        Assert.Equal((-1, 0L), ai.ValueForTest(g, h, o));
        AiAttractor.Set(h.AiAttractors, o.Name, 2);
        var after = ai.ValueForTest(g, h, o);
        o.Name = name;
        Assert.Equal((3, 0L), after);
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

    [Fact]
    public void Join_offer_is_kept_above_100_else_the_monster_is_removed()
    {
        // 00cdf1b0: Δ = hero estimate after the trial join − before > 100.0 keeps it; else CRefuseJoinMonsterCmd with
        // +0x34 = 1 removes the monster (no fight, nothing joins). A monster that does not fit: the weakest slot is
        // emptied first (00b4e980).
        var g = f.NewGame();
        var ai = new OriginalAdventureAI();
        int me = g.Current.Index;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        var mons = g.S.Objects.Keys.Where(k => g.Map.Objects[k].Kind == Map.ObjectKind.Monster).Take(3).ToList();
        Assert.Equal(3, mons.Count);
        PendingChoice Offer(string kind, int mon, int gold, params (string C, int N)[] st)
        {
            var c = new PendingChoice { Kind = kind, Hero = h.Id, Object = mon, Gold = gold, Creatures = st.Select(x => new Stack(x.C, x.N)).ToList() };
            g.S.Choice = c;
            return c;
        }

        // Strong free join: kept.
        AiPart7TestsArmy.Set(h, ("CREATURE_PEASANT", 10));
        ai.AnswerJoin(g, Offer("join_free", mons[0], 0, ("CREATURE_ANGEL", 20)));
        Assert.Null(g.S.Choice);
        Assert.Contains(h.Army, s => s is { Creature: "CREATURE_ANGEL", Count: 20 });
        Assert.True(g.S.Obj(mons[0]).Removed);

        // A paid join the purse cannot pay: the trial gains nothing → refused, the monster is removed, no battle.
        g.Current.Purse[Purse.Gold] = 0;
        var before = h.Army.Select(s => s?.Creature).ToArray();
        ai.AnswerJoin(g, Offer("join_paid", mons[1], 5000, ("CREATURE_ANGEL", 20)));
        Assert.Null(g.S.Choice);
        Assert.Null(g.S.Battle);
        Assert.Equal(before, h.Army.Select(s => s?.Creature).ToArray());
        Assert.True(g.S.Obj(mons[1]).Removed);

        // A full army: the weakest stack makes room.
        AiPart7TestsArmy.Set(h, ("CREATURE_PEASANT", 1), ("CREATURE_ARCHER", 50), ("CREATURE_FOOTMAN", 50), ("CREATURE_GRIFFIN", 50),
            ("CREATURE_PRIEST", 50), ("CREATURE_CAVALIER", 50), ("CREATURE_ANGEL", 50));
        ai.AnswerJoin(g, Offer("join_free", mons[2], 0, ("CREATURE_ARCHANGEL", 30)));
        Assert.DoesNotContain(h.Army, s => s?.Creature == "CREATURE_PEASANT");
        Assert.Contains(h.Army, s => s is { Creature: "CREATURE_ARCHANGEL", Count: 30 });
    }
}

static class AiPart7TestsArmy
{
    public static void Set(HeroState h, params (string Creature, int Count)[] stacks)
    {
        for (int i = 0; i < h.Army.Length; i++) h.Army[i] = null;
        for (int i = 0; i < stacks.Length; i++) h.Army[i] = new Stack(stacks[i].Creature, stacks[i].Count);
    }
}

[Collection("adv")]
public class AiGrailObjectiveTests(Fixture f)
{
    [Fact]
    public void Grail_value_starts_from_an_active_build_graal_objective()
    {
        // 00bc7340 0x00bc73a0..0x00bc7450: the player's first active BUILD_GRAAL objective: InstantVictory (vf 0x70) →
        // ValueOfGrailForInstantVictory at once; else ValueOfGrailByObjective replaces the minimum; no towns → 0.
        var g = f.NewGame("A2M1");
        int me = g.Current.Index;
        var st = AdventureAiStats.Load(g.Core);
        var diff = st.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)];
        var ai = new OriginalAdventureAI();
        double plain = ai.GrailValue(g, st, diff, me);
        var obj = new ObjectiveRt { Name = "grail", Player = me, Kind = Engine.Adventure.KindBuildGraal, State = Engine.Adventure.ObjFailed };
        g.S.Objectives.Add(obj);
        Assert.Equal(plain, ai.GrailValue(g, st, diff, me));   // not active: ignored
        obj.State = Engine.Adventure.ObjActive;
        Assert.Equal(Math.Max(st.ValueOfGrailByObjective, plain), ai.GrailValue(g, st, diff, me));
        Assert.True(st.ValueOfGrailByObjective > plain);
        obj.Instant = true;
        Assert.Equal(st.ValueOfGrailForInstantVictory, ai.GrailValue(g, st, diff, me));
        foreach (var t in g.S.Towns.Where(t => t.Owner == me)) t.Owner = -1;
        Assert.Equal(0.0, ai.GrailValue(g, st, diff, me));
    }
}
