using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>combatN: moat spells (00c515c0 / 00c513e0 / 00bbe760) and the other combatN ports.</summary>
[Collection("game")]
public class CombatNGapTests(GameDataFixture f)
{
    (Battle b, BattleState s, Unit walker) Siege(string town)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 30) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30) } },
            3, skipTactics: true, siege: new SiegeSetup { Town = town, FortLevel = 2, TownLevel = 10, TownMaxLevel = 10 });
        var b = new Battle(f.Db, s);
        b.Begin();
        return (b, s, s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_FOOTMAN"));
    }

    [Fact]
    public void DungeonMoatPoisonCountsAssassinPoisonAndReplacesAnyPoison()
    {
        // 00c513e0: spell 0xb4 takes AssasinPoisonCounter (RPGStats +0x320, at least 1) as its mastery; 00bbe150 → vf 0x25c
        // (00a73d40 → 00a73ab0) replaces the poison already on the stack, however strong.
        var (b, s, walker) = Siege("TOWN_DUNGEON");
        var sp = f.Db.Moats["TOWN_DUNGEON"].Spells.Single();
        Assert.Equal("SPELL_ABILITY_POISONOUS_ATTACK", sp.Spell);
        walker.Effects.Add(new Effect { Id = H5.Combat.Fx.Poison, Value = 500, Value2 = 500, Actions = 9, SourceSide = 1 });
        b.MoatSpell(walker, sp);
        var e = walker.GetEffect(H5.Combat.Fx.Poison)!;
        Assert.Equal(sp.SpellPower, (int)e.Value);
        Assert.Equal((int)f.Db.Stats.Get("combat/Creatures/Dungeon/AssasinPoisonCounter", 3), e.Actions);
    }

    [Fact]
    public void PreserveMoatRootsLastThePowerInTurns()
    {
        // 004e57d0 case 0xac (EDX = the entry's power): round(turn · power); no Max(1) — power 0 is in force until the next tick.
        var (b, s, walker) = Siege("TOWN_PRESERVE");
        var sp = f.Db.Moats["TOWN_PRESERVE"].Spells.Single();
        var always = new MoatSpellDef { Spell = sp.Spell, Chance = 100, Mastery = sp.Mastery, SpellPower = sp.SpellPower };
        b.MoatSpell(walker, always);
        Assert.Equal(sp.SpellPower, walker.GetEffect(H5.Combat.Fx.MoatRoots)!.Remaining);
        walker.Effects.Clear();
        b.MoatSpell(walker, new MoatSpellDef { Spell = sp.Spell, Chance = 100, SpellPower = 0 });
        Assert.Equal(0, walker.GetEffect(H5.Combat.Fx.MoatRoots)!.Remaining);
    }

    [Fact]
    public void CrushingBlowOnAWarMachineIsCountTimesTheCoefficient()
    {
        // 00a5c790 (00a5c79e..00a5c7ff): HasAbility(0x7b) and target vf 0x84 ≠ 0 → trunc(chop(count · CrushigBlowCoef))
        // (RPGStats +0x508), the attack / defence, luck and range stages skipped.
        var preset = f.Db.DuelPresets[0].Hero;
        var hero = new HeroInstance { Shared = preset.Shared, Level = 1, Ballista = true };
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_CYCLOP_UNTAMED", 7) } },
            new ArmySetup { Hero = hero, Army = { new ArmySlot("CREATURE_PEASANT", 5) } },
            3, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, s);
        b.Begin();
        var cyclops = s.Units.First(u => u.CreatureId == "CREATURE_CYCLOP_UNTAMED");
        var ballista = s.Units.First(u => u.CreatureId == "WAR_MACHINE_BALLISTA");
        var peasant = s.Units.First(u => u.CreatureId == "CREATURE_PEASANT");
        Assert.True(cyclops.Has(Ab.CrushingBlow));
        int coef = (int)f.Db.Stats.Get("combat/Creatures/Stronghold/CrushigBlowCoef", 10);
        Assert.Equal(7 * coef, b.ComputeDamage(cyclops, ballista, new Battle.Hit(), ranged: false));
        Assert.Equal(7 * coef, b.ComputeDamage(cyclops, ballista, new Battle.Hit(), ranged: true));
        Assert.NotEqual(7 * coef, b.ComputeDamage(cyclops, peasant, new Battle.Hit { FixedRoll = 1 }, ranged: false));
    }

    [Fact]
    public void TheFloatRangeFollowsTheExesFormula()
    {
        // vf 8 = 008c04e0: min + chop(chop(chop(max − min) · r) · 2^-32), r the draw read unsigned; always in [min, max).
        var rng = new Rng(11);
        var copy = new Rng(11);
        for (int i = 0; i < 2000; i++)
        {
            float v = rng.RangeX87(2f, 7f);
            Assert.InRange(v, 2f, 7f);
            uint r = (uint)(copy.NextU64() >> 32);
            double u = r < 0x80000000u ? r : H5.Core.Numerics.X87.Chop((double)r);
            float want = H5.Core.Numerics.X87.Add(H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Mul(5f, u), 2.3283064365386963E-10), 2f);
            Assert.Equal(want, v);
        }
        Assert.Equal(3f, new Rng(5).RangeX87(3f, 3f));
    }
}
