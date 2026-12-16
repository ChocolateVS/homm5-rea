using H5.Adventure.State;
using MoonWeek = H5.Combat.MoonWeek;
using H5.Core.Numerics;

namespace H5.Adventure.Tests;

/// <summary>
/// Army power of H5_Game.exe: stack value 004e9b90, army sum 004eaaa0, hero / army ratio 004eabb0 and the join decision's
/// ratio (008e1d75, Courtier 008e1da7). Expected values follow the exe's x87 steps (24-bit chop, ftol) on stock data
/// (Peasant: Power 41, Skeleton: Power 54; AI/Adventure CreatureOverHealthCoef 0.1, OverDamageCoef 0.5, Good luck / morale
/// 0.0173, BadMoraleCoef 0.0833).
/// </summary>
[Collection("adv")]
public class ArmyPowerTests(Fixture f)
{
    static HeroState Hero() => new() { Level = 1, InTown = -1 };

    [StockFact]
    public void A_stack_without_bonuses_is_power_times_100_times_count()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        // 004e9bdc: ftol(max(41, 1) · 100.0) = 4100; every delta term is 0, every factor 1.0; × count 100.
        Assert.Equal(410000, g.StackPower(new Stack("CREATURE_PEASANT", 100), null));
        // 004e9bb6: no creature record → 1, not multiplied by the count.
        Assert.Equal(1, g.StackPower(new Stack("CREATURE_NO_SUCH", 100), null));
        // 004eaaa0: the sum skips empty stacks.
        Assert.Equal(410000 + 1, g.ArmyPowerSum(new Stack?[] { new("CREATURE_PEASANT", 100), null, new("CREATURE_NO_SUCH", 3), new("CREATURE_PEASANT", 0) }, null));
    }

    [StockFact]
    public void The_week_changes_luck_and_morale_but_undead_keep_morale_zero()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Hope;   // 00bcdc90: luck and morale +1
        // 004e9e1d: ftol(4100 · chop(1 + chop(0.0173f))) = 4170; 004e9ecd: ftol(4170 · 1.0173) = 4242; × 100.
        Assert.Equal(424200, g.StackPower(new Stack("CREATURE_PEASANT", 100), null));
        // 004ba9d0: ABILITY_UNDEAD → morale 0; luck +1: ftol(5400 · 1.0173) = 5493; × 30.
        Assert.Equal(164790, g.StackPower(new Stack("CREATURE_SKELETON", 30), null));
    }

    /// <summary>
    /// The hire page's creature (004bd5d0 with no stack and no hero): morale 004ba9d0 / luck 004ba970 on a base of 0.
    /// </summary>
    [Fact]
    public void A_creature_outside_an_army_takes_only_the_week_for_morale_and_luck()
    {
        var g = f.NewGame();
        var peasant = g.Core.Creatures["CREATURE_PEASANT"];
        var skeleton = g.Core.Creatures["CREATURE_SKELETON"];
        Assert.Equal(0, Engine.Adventure.CreatureMorale(peasant, MoonWeek.Nothing));
        Assert.Equal(0, Engine.Adventure.CreatureLuck(peasant, MoonWeek.Nothing));
        Assert.Equal(1, Engine.Adventure.CreatureMorale(peasant, MoonWeek.Hope));
        Assert.Equal(1, Engine.Adventure.CreatureLuck(peasant, MoonWeek.Hope));
        Assert.Equal(-2, Engine.Adventure.CreatureMorale(peasant, MoonWeek.Sorrow));   // group 1 (Haven)
        Assert.Equal(0, Engine.Adventure.CreatureMorale(peasant, MoonWeek.Light));     // group 2 only
        Assert.Equal(0, Engine.Adventure.CreatureMorale(skeleton, MoonWeek.Hope));     // ABILITY_UNDEAD
        Assert.Equal(1, Engine.Adventure.CreatureLuck(skeleton, MoonWeek.Hope));
        Assert.Equal(-2, Engine.Adventure.CreatureLuck(skeleton, MoonWeek.Light));
    }

    /// <summary>
    /// The upgrade choice box's tooltip record (00787490 → 004bd5d0 over a stack of one made outside any army,
    /// 004d89b0 → 004bd550: the constructor 004bd2f0 zeroes the morale / luck bases +0x28 / +0x24): 004ba9d0(hero, week)
    /// and 004ba970(week) on zero bases, not clamped; a mechanical creature without Artificial Glory has no morale.
    /// </summary>
    [Fact]
    public void An_upgrade_choice_stack_takes_the_week_on_zero_bases()
    {
        var g = f.NewGame();
        var footman = g.Core.Creatures["CREATURE_FOOTMAN"];
        var golem = g.Core.Creatures["CREATURE_IRON_GOLEM"];
        Assert.Equal((1, 1), Engine.Adventure.FreshStackMoraleLuck(footman, null, MoonWeek.Hope));
        Assert.Equal((-2, -2), Engine.Adventure.FreshStackMoraleLuck(footman, null, MoonWeek.Sorrow));
        Assert.Equal((0, 0), Engine.Adventure.FreshStackMoraleLuck(footman, null, MoonWeek.Nothing));
        Assert.Equal((0, 1), Engine.Adventure.FreshStackMoraleLuck(golem, null, MoonWeek.Hope));
    }

    [StockFact]
    public void Hero_bonuses_enter_through_the_hit_point_and_damage_getters_and_the_tavern_morale_cancels()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        var h = Hero();
        h.Perks.Add("HERO_SKILL_TOUGHNESS");   // 004bc470: +2 hit points → ftol(4100 + chop(2 · 0.1f)) = 4100
        h.Perks.Add("HERO_SKILL_FRENZY");      // 004bbfb0 / 004bc020: +1 min and max → ftol(4100 + 2 · 0.5f) = 4101
        Assert.Equal(410100, g.StackPower(new Stack("CREATURE_PEASANT", 100), h));
        // A stack in no army: 004ba9d0 / 004ba970 read the stack's bases (+0x28 / +0x24, 0 from the constructor) and the
        // week only, so the hero's morale does not count.
        h.Perks.Clear();
        h.NextBattleMorale = 3;
        h.ScriptMorale = 2;
        Assert.Equal(410000, g.StackPower(new Stack("CREATURE_PEASANT", 100), h));
        // 004e9dcb: the hero's town (vf 0x54) has a tavern (vf 0x34(4)) → morale −1; alone (base 0):
        // ftol(4100 · chop(1 − chop(0.0833f))) = 3758.
        var t = g.S.Towns.First();
        t.Built["TB_TAVERN"] = 1;
        h.InTown = t.Object;
        Assert.Equal(375800, g.StackPower(new Stack("CREATURE_PEASANT", 100), h));
        // In the hero's army the base (0045b7b0 → 0045b4d0) is the hero's morale vf 0xc (2) + 1 for the same tavern:
        // 3, − 1 → 2 → ftol(4100 · chop(1 + chop(2 · 0.0173f))) = 4241.
        h.Army = Army.Empty();
        h.Army[0] = new Stack("CREATURE_PEASANT", 100);
        Assert.Equal(424100, g.StackPower(h.Army[0]!, h));
        // With the hero's morale 0 the tavern's +1 and −1 cancel.
        h.ScriptMorale = 0;
        Assert.Equal(410000, g.StackPower(h.Army[0]!, h));
    }

    /// <summary>
    /// 0045b4d0's army terms in the value: a second race in the hero's army (n = 2) gives no term, a third (n ≥ 3) −1;
    /// a creature of the other group (0045a0e0) −2 against the hero's race and −1 for the army; one race in more than
    /// one slot +1.
    /// </summary>
    [StockFact]
    public void The_army_morale_base_enters_the_stack_value()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        var h = Hero();
        h.Army = Army.Empty();
        h.Army[0] = new Stack("CREATURE_PEASANT", 100);
        h.Army[1] = new Stack("CREATURE_PEASANT", 1);
        // n = 1 race in two occupied slots: +1 → ftol(4100 · chop(1 + 0.0173f)) = 4170.
        Assert.Equal(417000, g.StackPower(h.Army[0]!, h));
        // A Necropolis (other group) stack: n = 2 (no term), the peasants see the other group −1 → ftol(4100 · chop(1 − 0.0833f)) = 3758.
        h.Army[2] = new Stack("CREATURE_SKELETON", 1);
        Assert.Equal(375800, g.StackPower(h.Army[0]!, h));
        // A stack in no army keeps base 0.
        Assert.Equal(410000, g.StackPower(new Stack("CREATURE_PEASANT", 100), h));
    }

    /// <summary>
    /// A map monster's slot set (CAdvMapMonster army vf 0x10 = 004ef890, 0x004ef8fd) calls 0045b7a0(army, 0): the
    /// race-mix steps on base 0, so peasants split into two slots get +1, as an army holder's stacks do.
    /// </summary>
    [StockFact]
    public void A_map_monsters_stacks_take_the_race_mix_morale_base()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        int idx = g.S.Objects.Keys.First(k => g.Map.Objects[k].Kind == H5.Adventure.Map.ObjectKind.Monster);
        var os = g.S.Obj(idx);
        os.Guards.Clear();
        os.Guards.Add(new Stack("CREATURE_PEASANT", 100));
        Assert.Equal(410000, g.StackPower(os.Guards[0], null));
        os.Guards.Add(new Stack("CREATURE_PEASANT", 1));
        Assert.Equal(417000, g.StackPower(os.Guards[0], null));
    }

    /// <summary>
    /// A heroless garrison's base holds the tavern's +1 as it stood at the garrison's last slot change (00cd04c0 runs only
    /// from the slot set / add 00cd6270 / 00cd6310): a tavern built later is seen after the next change.
    /// </summary>
    [StockFact]
    public void A_tavern_built_after_the_garrisons_last_change_is_seen_at_the_next_one()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        var t = g.S.Towns[0];
        t.Built.Remove("TB_TAVERN");
        t.GarrisonAtTavernChange = null;
        t.Garrison = Army.Empty();
        t.Garrison[0] = new Stack("CREATURE_PEASANT", 100) { Id = 900001 };
        Assert.Equal(410000, g.StackPower(t.Garrison[0]!, null));
        g.ScriptUpgradeBuilding(t, "TB_TAVERN");
        Assert.False(g.GarrisonTavernMorale(t));
        Assert.Equal(410000, g.StackPower(t.Garrison[0]!, null));
        // a slot change (a count added) recomputes the base with the tavern: +1 → ftol(4100 · chop(1 + 0.0173f)) = 4170
        t.Garrison[0]!.Count = 101;
        Assert.True(g.GarrisonTavernMorale(t));
        Assert.Equal(417000 + 4170, g.StackPower(t.Garrison[0]!, null));
    }

    /// <summary>
    /// The battle's write-back (004dc920) takes casualties off the stack objects (004bad00) and removes dead stacks
    /// (army vf 0x14 = 00cd0250): no 00cd04c0, the garrison keeps its base; a stack it adds (vf 0xc = 00cd6310) is a change.
    /// </summary>
    [StockFact]
    public void A_battle_s_casualties_keep_the_garrisons_base_and_an_added_stack_renews_it()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        var t = g.S.Towns[0];
        t.Built.Remove("TB_TAVERN");
        t.GarrisonAtTavernChange = null;
        t.Garrison = Army.Empty();
        t.Garrison[0] = new Stack("CREATURE_PEASANT", 100) { Id = 900001 };
        t.Garrison[1] = new Stack("CREATURE_PEASANT", 10) { Id = 900002 };
        g.ScriptUpgradeBuilding(t, "TB_TAVERN");
        Assert.False(g.GarrisonTavernMorale(t));
        g.GarrisonBattleWriteBack(t, () => { t.Garrison[0]!.Count = 60; t.Garrison[1] = null; return 0; });
        Assert.False(g.GarrisonTavernMorale(t));
        g.GarrisonBattleWriteBack(t, () => { t.Garrison[2] = new Stack("CREATURE_PEASANT", 5) { Id = 900003 }; return 0; });
        Assert.True(g.GarrisonTavernMorale(t));
    }

    [StockFact]
    public void The_join_ratio_divides_the_sums_and_a_courtier_scales_it()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        var h = Hero();
        h.Army = Army.Empty();
        h.Army[0] = new Stack("CREATURE_PEASANT", 100);
        var guards = new List<Stack> { new("CREATURE_SKELETON", 30) };
        // 004eabb0: FILD 410000 / FILD 162000 (FDIVR), chopped.
        Assert.Equal(X87.Div(410000, 162000), g.ArmyPowerRatio(h, guards));
        Assert.Equal(2.530864f, g.StrengthRatio(h, guards));
        // 008e1da7: × chop(chop(5 · Courtier_DiplomacyBonusPerLevel 0.1f) + 1.0f).
        h.Specialization = "HERO_SPEC_COURTIER";
        h.Level = 5;
        Assert.Equal(3.7962959f, g.StrengthRatio(h, guards));
    }

    /// <summary>
    /// The info screen of an army stack (004bd5d0 with the stack and its hero): attack 004bb170, defence 004bb2a0, damage
    /// 004bbfb0 / 004bc020, hit points 004bc470 and initiative chop(004bc190 + 0.5f) with the hero and the week.
    /// </summary>
    [Fact]
    public void An_army_stack_shows_the_getter_values_with_its_hero()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        var c = g.Core.Creatures["CREATURE_PEASANT"];
        var s = new Stack("CREATURE_PEASANT", 10);
        Assert.Equal((c.Attack, c.Defence, c.MinDamage, c.MaxDamage, c.Health, (int)((float)c.Initiative + 0.5f), c.Speed), g.StackInfoValues(s, null));
        // The hero's attack (vf 0x10) and defence (vf 0x14).
        var hero = Hero();
        hero.Attack = 3; hero.Defence = 2;
        var v = g.StackInfoValues(s, hero);
        Assert.Equal((c.Attack + 3, c.Defence + 2, c.MinDamage, c.MaxDamage, c.Health), (v.Attack, v.Defence, v.MinDamage, v.MaxDamage, v.Health));
        // Speed 004bc0b0: Fast and Furious + 1, worn Boots of Swiftness + 1 each, worn Whispering Rings − 1 each, the
        // next-battle bonus, not below 0.
        Assert.Equal(c.Speed, v.Speed);
        hero.Perks.Add("HERO_SKILL_FAST_AND_FURIOUS");
        Assert.Equal(c.Speed + 1, g.StackInfoValues(s, hero).Speed);
        hero.NextBattleSpeed = -100;
        Assert.Equal(0, g.StackInfoValues(s, hero).Speed);
    }

    /// <summary>
    /// The info screen of an army stack (004bd5d0 with the stack): the bases 0045b7b0 → 0045b4d0 (morale, +0x28) and
    /// 00b51290 (luck, +0x24 = the hero's luck) under 004ba9d0 / 004ba970.
    /// </summary>
    [Fact]
    public void An_army_stack_takes_its_morale_base_from_the_hero_and_the_army_composition()
    {
        var g = f.NewGame();
        g.S.MoonWeek = MoonWeek.Nothing;
        var hero = new HeroState { Level = 1, InTown = -1, Town = "TOWN_HEAVEN" };
        Stack?[] A(params string[] c) => c.Select(x => (Stack?)new Stack(x, 10)).Concat(new Stack?[7 - c.Length]).ToArray();
        // The hero's race +1; one race and two stacks +1.
        Assert.Equal((2, 0), g.StackInfoMoraleLuck(A("CREATURE_PEASANT", "CREATURE_ARCHER"), 0, hero, null));
        // One stack: only the hero's race.
        Assert.Equal((1, 0), g.StackInfoMoraleLuck(A("CREATURE_PEASANT"), 0, hero, null));
        // Three races −1; the stack of another race of the same group gets no race term.
        var three = A("CREATURE_PEASANT", "CREATURE_PIXIE", "CREATURE_GREMLIN");
        Assert.Equal((0, 0), g.StackInfoMoraleLuck(three, 0, hero, null));
        Assert.Equal((-1, 0), g.StackInfoMoraleLuck(three, 1, hero, null));
        // The other group in the army −1; a stack of the group opposite to the hero's −2.
        var mixed = A("CREATURE_PEASANT", "CREATURE_IMP");
        Assert.Equal((0, 0), g.StackInfoMoraleLuck(mixed, 0, hero, null));
        Assert.Equal((-3, 0), g.StackInfoMoraleLuck(mixed, 1, hero, null));
        // No hero (0045b7a0: race 2, base 0): only the one-race term; ABILITY_UNDEAD keeps 0.
        Assert.Equal((1, 0), g.StackInfoMoraleLuck(A("CREATURE_PEASANT", "CREATURE_ARCHER"), 1, null, null));
        Assert.Equal((0, 0), g.StackInfoMoraleLuck(A("CREATURE_SKELETON", "CREATURE_WALKING_DEAD"), 0, null, null));
        // The hero's own morale (vf 0xc) and luck (vf 8) are the bases; the week comes on top (00bcdd00 / 00bcdcf0).
        hero.ScriptMorale = 2; hero.ScriptLuck = 3;
        g.S.MoonWeek = MoonWeek.Hope;
        Assert.Equal((4, 4), g.StackInfoMoraleLuck(A("CREATURE_PEASANT"), 0, hero, null));
    }
}
