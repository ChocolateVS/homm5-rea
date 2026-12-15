using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>Battle-end experience per H5_Game.exe (docs/rules/audit/combat_heroes_skills_h.md).</summary>
[Collection("adv")]
public class AuditBattleExpTests(Fixture f)
{
    // exe FUN_00b4bbb0 (CHero vcall 0x19c): exp + (5·Enlightenment + 10·Turban + 20·Chain Mail [+ Educational set])·exp/100
    // in integers — the engine's double multiplier lost a point (100 · 1.15 = 114.999… → 114).
    [Fact]
    public void ExperienceModifierIsIntegerPercent()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Owner == g.Current.Index);
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_LEARNING");
        h.Skills.Add(new SkillEntry("HERO_SKILL_LEARNING", Mastery.Basic));
        h.Artifacts.Add("HELM_OF_ENLIGHTMENT");
        Assert.Equal(115, g.ExperienceModifiers(h, 100));
    }

    // exe FUN_00af3430: +500 for a lost enemy hero first, Talented Warrior ×(0.02·level + 1), then the hero modifier,
    // and the week (Folly / 2, Honor × 2) on the final amount — the engine halved before the +500 and before Enlightenment.
    [Fact]
    public void BattleExperienceAppliesTheWeekLast()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Owner == g.Current.Index);
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_LEARNING");
        h.Artifacts.Clear();
        h.Specialization = "";
        g.S.MoonWeek = "WEEK_OF_FOLLY";
        Assert.Equal((1001 + 500) / 2, g.BattleExperience(h, 1001, opponentHeroLost: true, 1));
        g.S.MoonWeek = "WEEK_OF_HONOR";
        Assert.Equal(1001 * 2, g.BattleExperience(h, 1001, opponentHeroLost: false, 1));
        g.S.MoonWeek = "WEEK_OF_NOTHING";
        h.Specialization = "HERO_SPEC_TALENTED_WARRIOR"; h.Level = 10;
        // x87 _PC_24 | _RC_CHOP: 10 · 0.02 chops to 0.19999999, + 1 to 1.1999999, · 1500 to 1799.9999 → 1799 (double: 1800).
        Assert.Equal(1799, g.BattleExperience(h, 1000, opponentHeroLost: true, 1));
    }

    // exe 00af34d9..00af34e4: a second +500 when the opponent army holds a town (side vf 0x14 = +0x38, set only by
    // 004db470 from the town battle loader 00855d70) — before Talented Warrior and the week, like the hero's +500.
    [Fact]
    public void BeatingATownsArmyAddsTheSecondFiveHundred()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Owner == g.Current.Index);
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_LEARNING");
        h.Artifacts.Clear();
        h.Specialization = "";
        g.S.MoonWeek = "WEEK_OF_FOLLY";
        Assert.Equal((1001 + 1000) / 2, g.BattleExperience(h, 1001, opponentHeroLost: true, 1, opponentTown: true));
        Assert.Equal((1001 + 500) / 2, g.BattleExperience(h, 1001, opponentHeroLost: false, 1, opponentTown: true));
    }

    // exe FUN_00bbf610: the hero's cast subtracts from the CHero's own mana field — the combat hero is the adventure
    // hero, so a battle starts with the hero's current spell points and the spent points stay spent. The engine
    // refilled the hero for every battle and never took the spent mana off.
    [Fact]
    public void HeroManaCarriesIntoAndOutOfBattle()
    {
        var g = f.NewGame();
        var town = g.S.Towns.First(t => t.Owner >= 0);
        var attacker = g.S.Heroes.First(h => h.Alive && h.Owner != town.Owner);
        Array.Fill(town.Garrison, null);
        town.Garrison[0] = new State.Stack("CREATURE_PEASANT", 1);
        g.S.Battle = new State.PendingBattle
        {
            AttackerHero = attacker.Id, DefenderObject = town.Object, Where = town.Pos,
            DefenderArmy = new() { new State.Stack("CREATURE_PEASANT", 1) }, Siege = true,
        };
        attacker.Mana = 3;
        var state = g.CreatePendingBattle(5);
        Assert.Equal(3, state.Heroes[0].Mana);
        var r = g.Apply(new Engine.ResolveBattleCmd(0, attacker.Army.Live().Select(st => new ArmySlot(st.Creature, st.Count)).ToList(), new()) { Player = g.Current.Index, HeroMana = new[] { 1, 0 } });
        Assert.Equal(1, attacker.Mana);
    }

    // exe FUN_00419f00 / FUN_00419ad0: runes are paid from the owner's adventure resources — the battle starts with the
    // player's purse and the resources spent on runes (H5.Combat HeroState.ResourcesSpent) are taken off afterwards.
    [Fact]
    public void RuneResourcesCarryIntoAndOutOfBattle()
    {
        var g = f.NewGame();
        var town = g.S.Towns.First(t => t.Owner >= 0);
        var attacker = g.S.Heroes.First(h => h.Alive && h.Owner != town.Owner);
        Array.Fill(town.Garrison, null);
        town.Garrison[0] = new State.Stack("CREATURE_PEASANT", 1);
        g.S.Battle = new State.PendingBattle
        {
            AttackerHero = attacker.Id, DefenderObject = town.Object, Where = town.Pos,
            DefenderArmy = new() { new State.Stack("CREATURE_PEASANT", 1) }, Siege = true,
        };
        var purse = g.S.Players[attacker.Owner].Purse;
        purse[Purse.Wood] = 7; purse[Purse.Gem] = 2;
        var state = g.CreatePendingBattle(5);
        Assert.Equal(7, state.Heroes[0].Resources![Purse.Wood]);
        var spent = new int[14];
        spent[Purse.Wood] = 3; spent[Purse.Gem] = 1;
        g.Apply(new Engine.ResolveBattleCmd(0, attacker.Army.Live().Select(st => new ArmySlot(st.Creature, st.Count)).ToList(), new())
            { Player = g.Current.Index, ResourcesSpent = spent });
        Assert.Equal(4, purse[Purse.Wood]);
        Assert.Equal(1, purse[Purse.Gem]);
    }

    // exe FUN_00af4010 (winner's rewards 00af5b80): HERO_SKILL_SPOILS_OF_WAR (0x81) or the Courtier specialisation
    // (0x3b); money = trunc(float(0.5, 1) · Σ count · gold cost · 0.02f); one resource among those the killed creatures
    // cost (all six when none): Random(money / unit + 1) of it, unit 125 for wood / ore and 250 for the rest; the
    // remaining money as gold. Copies count (no flag test).
    [Fact]
    public void SpoilsOfWarGivesAShareOfTheKilledCreaturesGoldCost()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Owner == g.Current.Index);
        var p = g.S.Players.First(x => x.Index == h.Owner);
        var costly = g.Core.Creatures.Values.First(c => c.Cost.Gold >= 1000 && c.Cost.Wood == 0 && c.Cost.Ore == 0
            && new[] { c.Cost.Mercury, c.Cost.Crystal, c.Cost.Sulfur, c.Cost.Gem }.Count(v => v > 0) == 1);
        int res = Array.FindIndex(new[] { 0, 0, costly.Cost.Mercury, costly.Cost.Crystal, costly.Cost.Sulfur, costly.Cost.Gem }, v => v > 0);
        var killed = new List<H5.Combat.KillRecord>
        {
            new() { Creature = costly.Id, Count = 6 }, new() { Creature = costly.Id, Count = 4, Copy = true },
        };
        h.Perks.Remove("HERO_SKILL_SPOILS_OF_WAR"); h.Specialization = "";
        var rng = g.S.Rng.S0;
        Assert.Null(g.SpoilsOfWar(h, killed));
        Assert.Equal(rng, g.S.Rng.S0);

        int total = 10 * costly.Cost.Gold;
        foreach (bool courtier in new[] { false, true })
            for (ulong seed = 1; seed <= 40; seed++)
            {
                if (courtier) { h.Perks.Remove("HERO_SKILL_SPOILS_OF_WAR"); h.Specialization = "HERO_SPEC_COURTIER"; }
                else { h.Perks.Add("HERO_SKILL_SPOILS_OF_WAR"); h.Specialization = ""; }
                g.S.Rng = new H5.Combat.Rng(seed);
                var before = p.Purse.R.ToArray();
                var gain = g.SpoilsOfWar(h, killed)!;
                int money = gain[6] + gain[res] * 250;
                Assert.InRange(money, total / 100 - 1, total / 50);   // 0.5 .. 1.0 of 2 %
                Assert.InRange(gain[res], 0, money / 250);
                Assert.All(Enumerable.Range(0, 6).Where(r => r != res), r => Assert.Equal(0, gain[r]));
                Assert.Equal(before.Zip(gain, (a, b) => a + b), p.Purse.R);
            }

        // No resource cost among the killed: any of the six, wood and ore at 125 each.
        h.Perks.Add("HERO_SKILL_SPOILS_OF_WAR");
        var plain = g.Core.Creatures.Values.First(c => c.Cost.Gold >= 100 && c.Cost.Wood + c.Cost.Ore + c.Cost.Mercury + c.Cost.Crystal + c.Cost.Sulfur + c.Cost.Gem == 0);
        var seen = new HashSet<int>();
        for (ulong seed = 1; seed <= 200; seed++)
        {
            g.S.Rng = new H5.Combat.Rng(seed);
            var gain = g.SpoilsOfWar(h, new() { new() { Creature = plain.Id, Count = 5000 } })!;
            int r = Array.FindIndex(gain, 0, 6, v => v > 0);
            if (r < 0) continue;
            seen.Add(r);
            int money = gain[6] + gain[r] * (r < 2 ? 125 : 250);
            Assert.InRange(money, 5000 * plain.Cost.Gold / 100 - 1, 5000 * plain.Cost.Gold / 50);
        }
        Assert.Equal(6, seen.Count);
    }

    // exe 00cd1010 (the town's hero visit, flagged vtable 00e959c0 +0x3c): no defenders and no ally → the owner changes
    // at once (004530e0 / 004522a0), no combat — and the experience routine 00af3430 is CCombat vf 0xf8 only. The
    // engine gave the manual's +500 for the unguarded capture too.
    [Fact]
    public void AnUnguardedTownIsTakenWithoutExperience()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var town = g.S.Towns.FirstOrDefault(t => t.Owner != h.Owner) ?? g.S.Towns.First();
        if (town.Owner == h.Owner) town.Owner = -1;
        foreach (var x in g.S.Heroes.Where(x => x.InTown == town.Object)) { x.InTown = -1; x.Garrisoned = false; }
        Array.Fill(town.Garrison, null);
        var exp = h.Experience;
        h.Pos = town.Pos;
        var r = g.Apply(new H5.Adventure.Engine.MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Null(g.S.Battle);
        Assert.Equal(h.Owner, town.Owner);
        Assert.Equal(exp, h.Experience);
    }
}
