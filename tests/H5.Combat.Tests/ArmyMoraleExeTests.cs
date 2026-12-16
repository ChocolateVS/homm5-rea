using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>
/// The army composition terms of a stack's morale base (exe 0045b4d0, set by the combat army 004dc0d0 through 0045b7b0 /
/// 0045b7a0): hero's race +1, else the other group −2; one race with more than one stack +1, three or more races −1;
/// a stack of the other group in the army −1.
/// </summary>
[Collection("game")]
public class ArmyMoraleExeTests(GameDataFixture f)
{
    (Battle b, BattleState s) Setup(bool hero, params string[] army)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = hero ? f.Db.DuelPresets[0].Hero : null, Army = army.Select(a => new ArmySlot(a, 10)).ToList() },
            new ArmySetup { Hero = null, Army = { new ArmySlot("CREATURE_IMP", 10) } },
            7, skipTactics: true, arena: "Grass_Big_01", week: MoonWeek.Nothing);
        foreach (var h in s.Heroes) { h.Perks.Clear(); h.Skills.Clear(); h.Artifacts.Clear(); h.Specialization = ""; h.Morale = 0; }
        s.SideBonuses[0].Morale = 0;
        return (new Battle(f.Db, s), s);
    }

    int Morale(bool hero, string of, params string[] army)
    {
        var (b, s) = Setup(hero, army);
        return b.MoraleOf(s.Units.First(u => u.Side == 0 && u.CreatureId == of));
    }

    const string Foot = "CREATURE_FOOTMAN", Archer = "CREATURE_ARCHER", Imp = "CREATURE_IMP", Gremlin = "CREATURE_GREMLIN",
        Blade = "CREATURE_BLADE_JUGGLER", Fire = "CREATURE_FIRE_ELEMENTAL", Familiar = "CREATURE_FAMILIAR";

    [Fact]
    public void TheDataIsAsTheCasesAssume()
    {
        Assert.Equal(Towns.Haven, f.Db.DuelPresets[0].Hero.Town);
        Assert.Equal(Towns.Haven, f.Db.Creature(Foot).Town);
        Assert.Equal(Towns.Haven, f.Db.Creature(Archer).Town);
        Assert.Equal(Towns.Academy, f.Db.Creature(Gremlin).Town);
        Assert.Equal(Towns.Sylvan, f.Db.Creature(Blade).Town);
        Assert.Equal(2, MoonWeek.Group(f.Db.Creature(Imp).Town));
        Assert.Equal(f.Db.Creature(Imp).Town, f.Db.Creature(Familiar).Town);
        Assert.Equal(0, MoonWeek.Group(f.Db.Creature(Fire).Town));
    }

    [Fact]
    public void HeroRaceAndOneRace()
    {
        Assert.Equal(1, Morale(true, Foot, Foot));                 // hero's race; a single stack gets no one-race bonus
        Assert.Equal(2, Morale(true, Foot, Foot, Archer));         // + one race, two stacks
        Assert.Equal(1, Morale(false, Imp, Imp, Familiar));        // no hero (race 2): only the one-race bonus
        Assert.Equal(0, Morale(false, Imp, Imp));
    }

    [Fact]
    public void OtherGroupAndThreeRaces()
    {
        Assert.Equal(0, Morale(true, Foot, Foot, Imp));            // +1 hero's race, −1 a stack of the other group
        Assert.Equal(-3, Morale(true, Imp, Foot, Imp));            // −2 against the hero's group, −1 the other group
        Assert.Equal(0, Morale(true, Foot, Foot, Gremlin, Blade)); // +1, three races −1
        Assert.Equal(-1, Morale(true, Gremlin, Foot, Gremlin, Blade));
        Assert.Equal(-1, Morale(true, Foot, Foot, Gremlin, Imp));  // +1, three races −1, other group −1
        Assert.Equal(-4, Morale(true, Imp, Foot, Gremlin, Imp));   // −2, −1, −1
    }

    [Fact]
    public void NeutralRacesCountAsRacesButHaveNoGroup()
    {
        Assert.Equal(1, Morale(true, Foot, Foot, Fire));           // two races: no one-race bonus, no penalty
        Assert.Equal(0, Morale(true, Fire, Foot, Fire));           // not the hero's race, no group
        Assert.Equal(0, Morale(true, Foot, Foot, Gremlin, Fire));  // the neutral race is the third: −1
        Assert.Equal(-1, Morale(true, Fire, Foot, Gremlin, Fire));
        Assert.Equal(-1, Morale(true, Fire, Foot, Imp, Fire));     // three races −1; the neutral stack has no group: no −1 more
        Assert.Equal(1, Morale(false, Fire, Fire, Fire));          // two stacks of one neutral race
    }

    [Fact]
    public void ReserveAndSummonedStacksAreOutside()
    {
        var (b, s) = Setup(true, Foot, Archer, Imp);
        var foot = s.Units.First(u => u.Side == 0 && u.CreatureId == Foot);
        var imp = s.Units.First(u => u.Side == 0 && u.CreatureId == Imp);
        Assert.Equal(0, b.MoraleOf(foot));                         // +1, two races, −1 other group
        imp.Reserve = true;                                        // left in the tactics bar: not deployed (004dc0d0)
        Assert.Equal(2, b.MoraleOf(foot));
        imp.Reserve = false;
        imp.Summoned = true;                                       // made in the battle (008abad0): the hero's morale alone
        Assert.Equal(2, b.MoraleOf(foot));
        Assert.Equal(0, b.MoraleOf(imp));
        s.Heroes[0].Morale = 3;
        Assert.Equal(3, b.MoraleOf(imp));
    }

    [Fact]
    public void SummonedStacksTakeTheHerosWeekAdjustedMoraleWithoutTheTavern()
    {
        // 00bbffc0 (combat hero vf 0x1b8): hero morale (vf 0xc) through the week for the hero's race (vf 0x254), stored as
        // the summoned stack's base; the stack's getter 004ba9d0 applies the week again for the creature's own race.
        var (b, s) = Setup(true, Foot, Fire);
        var fire = s.Units.First(u => u.Side == 0 && u.CreatureId == Fire);
        fire.Summoned = true;
        s.Heroes[0].Morale = 3;
        s.SideBonuses[0].Morale = 1;                               // a tavern: only in the deployed stacks' base (0045b7b0)
        s.SideBonuses[0].Tavern = 1;
        Assert.Equal(3, b.MoraleOf(fire));
        s.SideBonuses[0].Morale = 2;                               // + SPELL_TOWN_PLUS_MORALE (0x90): 00c565e0 → 00c561a0 → 00c54880
        Assert.Equal(4, b.MoraleOf(fire));
        s.SideBonuses[0].Morale = 1;
        s.Week = MoonWeek.Sorrow;                                  // Haven hero: group 1 −2; the elemental has no group
        Assert.Equal(1, b.MoraleOf(fire));
        s.Week = MoonWeek.Hope;                                    // +1 for the hero, +1 again in the getter
        Assert.Equal(5, b.MoraleOf(fire));
        var imp = s.Units.First(u => u.Side == 1);
        imp.Summoned = true;                                       // no hero: base 0, then the getter's week
        Assert.Equal(1, b.MoraleOf(imp));
    }

    [Fact]
    public void SummonedStacksTakeTheHerosLuckLessTheInfernalLoomAndTheSiegeEffects()
    {
        // 00bbff00 (combat hero vf 0x1b4): hero luck (vf 8) − clamp(Inferno_InfernalLoomEnemyLuckPenalty, −5, 5) when the hero
        // has SPELL_TOWN_INFERNAL_LOOM, then the week; the siege effects come on top (00c565e0 → 00c561a0 → 00c54a80: 0x99 again, the specialisation).
        var (b, s) = Setup(true, Foot, Fire);
        var foot = s.Units.First(u => u.Side == 0 && u.CreatureId == Foot);
        var fire = s.Units.First(u => u.Side == 0 && u.CreatureId == Fire);
        fire.Summoned = true;
        s.Heroes[0].Luck = 3;
        s.SideBonuses[0].Luck = -2 + 1;                            // the loom's −2 and +1 of a specialisation
        s.SideBonuses[0].InfernalLoom = 2;
        Assert.Equal(2, b.LuckOf(foot));
        Assert.Equal(0, b.LuckOf(fire));                           // 3 − 2 (vf 0x1b4) − 2 + 1 (effects)
        s.SideBonuses[0].InfernalLoom = 9;                         // the base's penalty is clamped to 5
        Assert.Equal(-3, b.LuckOf(fire));
        var imp = s.Units.First(u => u.Side == 1);
        imp.Summoned = true;                                       // no hero: base 0, then the effects
        s.SideBonuses[1].Luck = 1;
        Assert.Equal(1, b.LuckOf(imp));
    }
}
