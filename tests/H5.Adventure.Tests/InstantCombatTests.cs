using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Numerics;

namespace H5.Adventure.Tests;

/// <summary>
/// Fights nobody plays (exe 00b3ab50 → 00b3a4d0, <see cref="InstantCombat"/>): decided by the armies' AI power sums,
/// the winner's losses from the survival share, the loser wiped or in flight.
/// </summary>
[Collection("adv")]
public class InstantCombatTests(Fixture f)
{
    [Fact]
    public void A_power_gap_of_at_most_one_is_a_draw_else_the_stronger_wins()
    {
        // 00b3a5a1..00b3a5b6: |chop(A − D)| ≤ 1.0.
        Assert.Equal((0, true), InstantCombat.Decide(100, 100));
        Assert.Equal((0, true), InstantCombat.Decide(100, 101));
        Assert.Equal((0, true), InstantCombat.Decide(101, 100));
        Assert.Equal((0, false), InstantCombat.Decide(102, 100));
        Assert.Equal((1, false), InstantCombat.Decide(100, 102));
        // 00af2380: a draw's winner is the attacker, unless he alone is defeated (Guardian Angel keeps an army undefeated).
        Assert.Equal((1, true), InstantCombat.Decide(100, 100, attackerAngel: false, defenderAngel: true));
        Assert.Equal((0, true), InstantCombat.Decide(100, 100, attackerAngel: true, defenderAngel: true));
        Assert.Equal((0, true), InstantCombat.Decide(100, 100, attackerAngel: true, defenderAngel: false));
    }

    [Fact]
    public void Each_winner_stack_takes_the_loss_share_of_its_health()
    {
        // 00b39870: damage = trunc(chop(total health · loss)); 008a6e20: count = ceil(health left / health).
        Assert.Equal((8, 5), InstantCombat.AfterDamage(10, 10, 10, 0.25));     // 100 − 25 = 75
        Assert.Equal((10, 10), InstantCombat.AfterDamage(10, 10, 10, 0.0));
        Assert.Equal((1, 3), InstantCombat.AfterDamage(1, 4, 4, 0.25));        // one creature only loses health
        Assert.Equal((2, 3), InstantCombat.AfterDamage(3, 5, 5, 0.5));         // 15 − trunc(7.5) = 8
        Assert.Equal((0, 0), InstantCombat.AfterDamage(3, 5, 5, 1.0));
        Assert.Equal((0, 0), InstantCombat.AfterDamage(0, 5, 5, 0.5));
        // An already hurt top creature counts with the health it has: (4 − 1) · 10 + 3 = 33, − trunc(16.5) = 17.
        Assert.Equal((2, 7), InstantCombat.AfterDamage(4, 10, 3, 0.5));
        // The loss is 1 − share, chopped to 24 bits (00b3a982).
        float s = (float)OriginalAdventureAI.Survival(2, 1, false);
        Assert.Equal((double)X87.Sub(1f, s), InstantCombat.Loss(s));
        // 0.13397461 of 1000 · 7 health = 937.82 → 937 damage, 6063 left → 867 creatures, the last with 1 health.
        Assert.Equal((867, 1), InstantCombat.AfterDamage(1000, 7, 7, InstantCombat.Loss(s)));
    }

    [Fact]
    public void The_winning_hero_keeps_the_share_of_his_mana_when_his_book_has_a_spell()
    {
        // 00b397f0: trunc(chop(mana · share)), only when the spell list (vf 0x248) is not empty.
        Assert.Equal(75, InstantCombat.ManaLeft(100, 0.75, true));
        Assert.Equal(7, InstantCombat.ManaLeft(10, 0.75, true));
        Assert.Equal(100, InstantCombat.ManaLeft(100, 0.75, false));
        Assert.Equal(100, InstantCombat.ManaLeft(100, 1.0, true));
    }

    /// <summary>Two computer heroes of different players with armies of one creature each; the first attacks the second.</summary>
    (Engine.Adventure g, HeroState att, HeroState def) Heroes(int attCount, int defCount, bool human = false)
    {
        var g = f.NewGame("A2M11");
        var att = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var def = g.S.Heroes.First(x => x.Alive && x.Owner >= 0 && x.Owner != att.Owner);
        foreach (var p in g.S.Players) p.Human = human && p.Index == def.Owner;
        foreach (var h in new[] { att, def })
        {
            Array.Fill(h.Army, null);
            h.Perks.Remove("HERO_SKILL_GUARDIAN_ANGEL");
            h.Skills.RemoveAll(x => x.SkillId == "HERO_SKILL_NECROMANCY");   // no raised stacks in the way of the counts
            h.Artifacts.Remove("SHACKLES_OF_WAR");
            h.Level = 1;
        }
        // Stack objects with identities of their own (the engine numbers new ones after a command).
        att.Army[0] = new Stack("CREATURE_PEASANT", attCount) { Id = 900001 };
        att.Army[3] = new Stack("CREATURE_ARCHER", attCount) { Id = 900002 };
        def.Army[1] = new Stack("CREATURE_PEASANT", defCount) { Id = 900003 };
        g.ScriptStartBattle(att, def.Id, -1, def.Pos, def.Army.Live().Select(s => s.Snapshot()).ToList(), false);
        Assert.NotNull(g.S.Battle);
        return (g, att, def);
    }

    [Fact]
    public void The_stronger_army_wins_at_once_and_keeps_its_stack_objects()
    {
        var (g, att, def) = Heroes(1000, 1500);
        Assert.True(InstantCombat.Applies(g));
        var st = AdventureAiStats.Load(f.Core);
        var diff = st.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)];
        long a = OriginalAdventureAI.AiArmyPower(g, st, diff, att.Army.Live(), att);
        long d = OriginalAdventureAI.AiArmyPower(g, st, diff, def.Army.Live(), def);
        Assert.True(a > d + 1);
        int[] ids = { att.Army[0]!.Id, att.Army[3]!.Id };
        int mana = att.Mana = Math.Max(att.Mana, 20);
        bool spells = g.ManaBookSpells(att).Count > 0 || g.BookEntries(att).Count > 0;
        bool tavern = g.OwnsTavernTown(def.Owner);

        var defStacks = Enumerable.Range(0, 7).Select(i => def.Army[i]).Where(x => x != null && x.Count > 0).ToList();
        int defTotal = defStacks.Sum(x => x!.Count);
        string defLast = defStacks[^1]!.Creature;
        var cmd = InstantCombat.Resolve(g, 3, out var r);
        Assert.Equal((a, d, 0, false), (r.AttackerPower, r.DefenderPower, r.Winner, r.Draw));
        // No person in the game: nobody sees the defender's place, the attacker's loss is quartered (00b397b0).
        Assert.True(r.Unseen);
        Assert.Equal(OriginalAdventureAI.Survival(a, d, true), r.Share);
        Assert.Equal(tavern, r.LoserFlees);
        Assert.Equal(tavern ? "fled" : "army destroyed", cmd.EndReason);
        Assert.False(cmd.AttackerFled);
        Assert.Empty(cmd.DefenderSurvivors);

        double loss = InstantCombat.Loss(r.Share);
        int peasants = InstantCombat.AfterDamage(1000, f.Core.Creatures["CREATURE_PEASANT"].Health, f.Core.Creatures["CREATURE_PEASANT"].Health, loss).Count;
        int archers = InstantCombat.AfterDamage(1000, f.Core.Creatures["CREATURE_ARCHER"].Health, f.Core.Creatures["CREATURE_ARCHER"].Health, loss).Count;
        Assert.InRange(peasants, 1, 999);
        // combatP: the killed lists (army +0x44) the fake damage (00b39870 → 008a6e20) and the wipe (004d9710 → 00a61530)
        // leave, units taken in the army list's order — made from the last placement record to the first (004dc0d0).
        Assert.Equal(new[] { ("CREATURE_ARCHER", 1000 - archers), ("CREATURE_PEASANT", 1000 - peasants) }.Where(k => k.Item2 > 0),
            cmd.Kills![0].Select(k => (k.Creature, k.Count)));
        Assert.Equal(defTotal, cmd.Kills[1].Sum(k => k.Count));
        Assert.Equal(defLast, cmd.Kills[1][0].Creature);
        Assert.True(g.Apply(cmd).Ok);
        Assert.Null(g.S.Battle);
        Assert.True(att.Alive);
        // Written back stack object by stack object, in place.
        Assert.Equal((peasants, ids[0]), (att.Army[0]!.Count, att.Army[0]!.Id));
        Assert.Equal((archers, ids[1]), (att.Army[3]!.Count, att.Army[3]!.Id));
        Assert.Equal(InstantCombat.ManaLeft(mana, r.Share, spells), att.Mana);
        Assert.False(g.S.Heroes.Any(x => x.Id == def.Id && x.Alive && x.Owner == def.Owner && x.Pos == def.Pos && x.Army.StackCount() > 0));
    }

    [Fact]
    public void A_weaker_attacker_loses_everything_and_the_defender_takes_the_full_loss()
    {
        var (g, att, def) = Heroes(10, 200);
        int id = def.Army[1]!.Id;
        var cmd = InstantCombat.Resolve(g, 3, out var r);
        Assert.Equal((1, false, false), (r.Winner, r.Draw, r.Unseen));   // the survive cheat is the attacker's only
        Assert.Equal(OriginalAdventureAI.Survival(r.DefenderPower, r.AttackerPower, false), r.Share);
        Assert.Empty(cmd.AttackerSurvivors);
        Assert.Equal(r.LoserFlees, cmd.AttackerFled);
        Assert.True(g.Apply(cmd).Ok);
        int hp = f.Core.Creatures["CREATURE_PEASANT"].Health;
        Assert.Equal((InstantCombat.AfterDamage(200, hp, hp, InstantCombat.Loss(r.Share)).Count, id), (def.Army[1]!.Count, def.Army[1]!.Id));
        Assert.True(def.Alive);
        Assert.False(att.Alive && att.Army.StackCount() > 0);
    }

    /// <summary>
    /// The wipe (004d9710) kills the loser's war machines too, and the finish's write-back (004dc920) takes a dead one
    /// from the hero unless a skill keeps it: Ballista by Wildfire or Ballista, First Aid Tent by First Aid, Ammo Cart by
    /// Catapult. The winner's machines live on. A fleeing loser keeps only what his skills keep.
    /// </summary>
    [Fact]
    public void The_losers_war_machines_die_and_only_his_skills_keep_them()
    {
        var (g, att, def) = Heroes(10, 200);
        foreach (var h in new[] { att, def })
        {
            h.Ballista = h.FirstAidTent = h.AmmoCart = true;
            h.Perks.RemoveAll(p => p is "HERO_SKILL_WILDFIRE" or "HERO_SKILL_BALLISTA" or "HERO_SKILL_FIRST_AID" or "HERO_SKILL_CATAPULT");
        }
        att.Perks.Add("HERO_SKILL_FIRST_AID");
        g.ScriptStartBattle(att, def.Id, -1, def.Pos, def.Army.Live().Select(s => s.Snapshot()).ToList(), false);
        var cmd = InstantCombat.Resolve(g, 3, out var r);
        Assert.Equal(1, r.Winner);
        Assert.Equal(new[] { "WAR_MACHINE_AMMO_CART", "WAR_MACHINE_BALLISTA", "WAR_MACHINE_FIRST_AID_TENT" },
            cmd.AttackerOutcome!.LostMachines.OrderBy(m => m, StringComparer.Ordinal));
        Assert.Empty(cmd.DefenderOutcome!.LostMachines);
        Assert.True(g.Apply(cmd).Ok);
        Assert.Equal((false, true, false), (att.Ballista, att.FirstAidTent, att.AmmoCart));
        Assert.Equal((true, true, true), (def.Ballista, def.FirstAidTent, def.AmmoCart));
    }

    [Fact]
    public void Equal_armies_destroy_each_other()
    {
        var (g, att, def) = Heroes(50, 50);
        // Make the sums equal: the same single stack on both sides.
        att.Army[3] = null;
        g.S.Battle!.DefenderArmy = def.Army.Live().Select(s => s.Snapshot()).ToList();
        var cmd = InstantCombat.Resolve(g, 3, out var r);
        Assert.Equal(r.AttackerPower, r.DefenderPower);
        Assert.Equal((0, true, false), (r.Winner, r.Draw, r.LoserFlees));
        Assert.Empty(cmd.AttackerSurvivors);
        Assert.Empty(cmd.DefenderSurvivors);
        Assert.True(g.Apply(cmd).Ok);
        // The attacker "wins" with nothing left (00af2380); a hero without an army is gone.
        Assert.False(att.Alive && att.Army.StackCount() > 0);
        Assert.False(def.Alive && def.Owner >= 0 && def.Pos == att.Pos);
    }

    [Fact]
    public void A_person_on_a_side_keeps_the_battle_and_a_seen_place_gives_the_full_loss()
    {
        var (g, att, def) = Heroes(100, 60, human: true);
        Assert.False(InstantCombat.Applies(g));
        // A simulation resolves it by the formula all the same (00b3ab50 with the flag): the person's hero counts
        // CowardiceVersusHuman more (004ea72e), and his own place is seen, so no survive cheat.
        var p = g.Player(def.Owner)!;
        var floor = g.Map.Floor(def.Pos.Floor)!;
        while (p.Explored.Count <= def.Pos.Floor) p.Explored.Add(new bool[floor.Width * floor.Height]);
        p.Explored[def.Pos.Floor][def.Pos.Y * floor.Width + def.Pos.X] = true;
        var st = AdventureAiStats.Load(f.Core);
        var diff = st.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)];
        InstantCombat.Resolve(g, 3, out var r);
        Assert.Equal(OriginalAdventureAI.AiArmyPower(g, st, diff, def.Army.Live(), def), r.DefenderPower);
        Assert.Equal((0, false), (r.Winner, r.Unseen));
        Assert.Equal(OriginalAdventureAI.Survival(r.AttackerPower, r.DefenderPower, false), r.Share);
    }

    sealed class NoBattleAI : H5.Combat.IBattleAI
    {
        public H5.Combat.BattleCommand Decide(H5.Combat.Battle battle, int side) => throw new InvalidOperationException("a battle was played");
    }

    [Fact]
    public void The_computer_turn_plays_no_battle_against_another_computer()
    {
        var (g, att, _) = Heroes(100, 60);
        // The turn starts by settling the pending battle; the combat AI is never asked.
        new OriginalAdventureAI { BattleAI = new NoBattleAI() }.PlayTurn(g, 7);
        Assert.Null(g.S.Battle);
        Assert.True(att.Alive);

        // With a person on a side nothing but a played battle settles it (a whole turn has no screen to wait for).
        var (g2, _, _) = Heroes(100, 60, human: true);
        Assert.Throws<InvalidOperationException>(() => new OriginalAdventureAI { BattleAI = new NoBattleAI() }.PlayTurn(g2, 7));
    }
}
