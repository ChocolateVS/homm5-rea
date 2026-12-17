using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat.Tests;

/// <summary>
/// The Blood Rage system against H5_Game.exe (docs/rules/AUDIT_COMBAT.md HERO_SKILL_DEMONIC_RAGE): the rage gain FUN_008a2c20
/// (hypnosis, no floor, Demon Hunter mark), the levels FUN_008a84e0, the event sites and their action flag, the absorbed
/// blow the perk extras see (FUN_00a5bbf0), Deadly Strike through the kills path (FUN_00a61530) and the prediction 00a63020.
/// </summary>
[Collection("game")]
public class BloodRageExeTests(GameDataFixture f)
{
    const string K = "combat/Creatures/Stronghold/DemonRage/";
    static readonly Cell L = new(5, 5), R = new(6, 5);

    /// <summary>Goblins on side <paramref name="side"/> with a Blood Rage hero of <paramref name="m"/> mastery.</summary>
    static Unit Rage(Battle b, int side, Mastery m = Mastery.Basic)
    {
        var h = b.State.Heroes[side];
        h.Present = true;
        h.Skills = new() { new SkillEntry(Sk.BloodRage, m) };
        var g = b.State.Units[side];
        if (!g.Abilities.Contains(Ab.DemonRaged)) { g.Abilities.Add(Ab.DemonRaged); g.Abilities.Sort(StringComparer.Ordinal); }
        return g;
    }

    double D(Battle b, string key) => b.Db.Stats.Get(K + key);

    /// <summary>008a2c20 → 008a16b0: no rage at all without an army hero that has HERO_SKILL_DEMONIC_RAGE (hero vf 0x290(0xac)),
    /// whatever the stack's abilities — MMH 5.5 duel preset 21 puts a Ranger (Hero3C, no Blood Rage) at the head of an orc army.</summary>
    [Fact]
    public void NoRageWithoutTheHerosBloodRageSkill()
    {
        var b = f.Duel("CREATURE_GOBLIN", 100, "CREATURE_FOOTMAN", 10);
        var g = Rage(b, 0);
        b.State.Heroes[0].Skills = new() { new SkillEntry("HERO_SKILL_OFFENCE", Mastery.Expert) };
        Assert.Equal(0, b.AddRage(g, 100, action: true));
        b.State.Heroes[0].Present = false;
        Assert.Equal(0, b.AddRage(g, 100));
        Assert.Equal(0, g.RagePoints);
        b.State.Heroes[0].Present = true;
        b.State.Heroes[0].Skills = new() { new SkillEntry(Sk.BloodRage, Mastery.Basic) };
        Assert.Equal(100, b.AddRage(g, 100));
    }

    /// <summary>008a2c6c..008a2cc8: under Hypnotize an own action gives ActionRPUnderHypnotize, other gains nothing, losses stay.</summary>
    [Fact]
    public void HypnosisReplacesActionsAndBlocksGains()
    {
        var b = f.Duel("CREATURE_GOBLIN", 100, "CREATURE_FOOTMAN", 10);
        var g = Rage(b, 0);
        b.AddEffect(g, new Effect { Id = "SPELL_HYPNOTIZE", SourceSide = 1 });
        int act = (int)D(b, "ActionRPUnderHypnotize");
        Assert.Equal(act, b.AddRage(g, 100, action: true));
        Assert.Equal(0, b.AddRage(g, 40));
        Assert.Equal(-20, b.AddRage(g, -20));
        Assert.Equal(act - 20, g.RagePoints);
    }

    /// <summary>008a2ce7..008a2cfa: under Forgetfulness every gain gets PerTrained · the cast's mastery (effect +0x20) + Base,
    /// after the hypnosis rule.</summary>
    [Fact]
    public void ForgetfulnessAddsItsTermByTheCastMastery()
    {
        var b = f.Duel("CREATURE_GOBLIN", 100, "CREATURE_FOOTMAN", 10);
        var g = Rage(b, 0);
        b.AddEffect(g, new Effect { Id = "SPELL_FORGETFULNESS", Mastery = Mastery.Advanced, Value = 0.5, SourceSide = 1 });
        int term = (int)D(b, "ForgetfullnessRPBonusPerTrained") * 2 + (int)D(b, "ForgetfullnessRPBonusBase");
        Assert.Equal(40 + term, b.AddRage(g, 40));
        b.AddEffect(g, new Effect { Id = "SPELL_HYPNOTIZE", SourceSide = 1 });
        Assert.Equal(term, b.AddRage(g, 40));   // the gain was zeroed first, the term still applies
    }

    /// <summary>008a8260 from 008a84e0: a level change keeps the count; a higher creature health adds the difference to the
    /// top creature, a lower one only cuts the top down to it.</summary>
    [Fact]
    public void LevelChangeAddsTheHealthDifferenceToTheTopCreature()
    {
        var b = f.Duel("CREATURE_GOBLIN", 100, "CREATURE_FOOTMAN", 10);
        var g = Rage(b, 0, Mastery.Expert);
        int hp0 = g.MaxHealthCache;
        g.TopHealth = 1;
        b.AddRage(g, (int)D(b, "RPForLevel1"));
        Assert.Equal(1, g.RageLevel);
        int hp1 = g.MaxHealthCache;
        Assert.True(hp1 > hp0);
        Assert.Equal(100, g.Count);
        Assert.Equal(1 + hp1 - hp0, g.TopHealth);
        g.TopHealth = hp1;
        b.AddRage(g, -10000);
        Assert.Equal(0, g.RageLevel);
        Assert.Equal(100, g.Count);
        Assert.Equal(hp0, g.TopHealth);
    }

    /// <summary>008a2e57: the points are added without a floor; below 0 there is no level and nothing is absorbed.</summary>
    [Fact]
    public void RageCanGoBelowZero()
    {
        var b = f.Duel("CREATURE_GOBLIN", 100, "CREATURE_FOOTMAN", 10);
        var g = Rage(b, 0);
        b.AddRage(g, -30);
        b.AddRage(g, -30);
        Assert.Equal(-60, g.RagePoints);
        Assert.Equal(0, g.RageLevel);
        Assert.Equal(0, b.BloodRageAbsorbed(g, 100));
        b.AddRage(g, (int)D(b, "RPForLevel1"));
        Assert.Equal(0, g.RageLevel);   // still 60 short of the first threshold
        Assert.Equal(0, b.AddRage(g, 0));
    }

    /// <summary>00c55450: the Demon Hunter mark comes from demons in the ENEMY army at the set-up, not from own demons.</summary>
    [Fact]
    public void DemonHunterNeedsDemonsInTheEnemyArmy()
    {
        foreach (var (enemy, marked) in new[] { ("CREATURE_IMP", true), ("CREATURE_FOOTMAN", false) })
        {
            var b = f.Duel("CREATURE_GOBLIN", 100, enemy, 10);
            var g = Rage(b, 0);
            var h = b.State.Heroes[0];
            h.Level = 11; h.Specialization = "HERO_SPEC_DEMON_HUNTER";
            b.Begin();
            int bonus = marked ? (11 - 1) / (int)D(b, "DemonHunter_RPBonusPerHeroLevel/LevelDivisor") * (int)D(b, "DemonHunter_RPBonusPerHeroLevel/PerDividedLevel")
                                 + (int)D(b, "DemonHunter_RPBonusPerHeroLevel/Base") : 0;
            Assert.Equal(20 + bonus, b.AddRage(g, 20));
        }
    }

    /// <summary>008a2b20: with Ultimate mastery a threshold is trunc(chop((1 − decrease) · RPForLevel)); the level stays ≤ 3.</summary>
    [Fact]
    public void UltimateThresholdsAreChopped()
    {
        var b = f.Duel("CREATURE_GOBLIN", 100, "CREATURE_FOOTMAN", 10);
        var g = Rage(b, 0, Mastery.Ultimate);
        int thr = (int)X87.Mul(X87.Sub(1f, (float)D(b, "UltimateBloodRage_RageForLevelDecrease")), (int)D(b, "RPForLevel3"));
        b.AddRage(g, thr - 1);
        Assert.Equal(2, g.RageLevel);
        b.AddRage(g, 1);
        Assert.Equal(3, g.RageLevel);
        b.AddRage(g, 10000);
        Assert.Equal(3, g.RageLevel);
    }

    /// <summary>00a5bbf0: the extras' basis is the blow less Arcane Armor's share and Blood Rage's absorption, Last Stand
    /// keeps one point, capped at the stack's health; nothing is spent.</summary>
    [Fact]
    public void PerkBasisIsTheAbsorbedBlow()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_GOBLIN", 100);
        var g = Rage(b, 1);
        b.AddRage(g, 900);
        int rp = g.RagePoints, abs = b.BloodRageAbsorbed(g, 100);
        Assert.True(abs > 0);
        Assert.Equal(100 - abs, b.PerkBasis(g, 100));
        Assert.Equal(rp, g.RagePoints);
        b.AddEffect(g, new Effect { Id = "SPELL_CELESTIAL_SHIELD", Value = 0.5, Value2 = 30 });
        Assert.Equal(70 - b.BloodRageAbsorbed(g, 70), b.PerkBasis(g, 100));
        var few = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_GOBLIN", 3);
        few.State.Heroes[1].Present = true;
        few.State.Heroes[1].Perks.Add(Sk.LastStand);
        var t = few.State.Units[1];
        Assert.Equal(t.TotalHealth - 1, few.PerkBasis(t, 1000));
        Assert.Equal(0, few.PerkBasis(t, 0));
    }

    /// <summary>A real strike: Cold Steel's cold hit is 10 % of the absorbed blow (00a5c000 → 00a5bbf0), not of the roll.</summary>
    [Fact]
    public void ColdSteelHitsWithTheAbsorbedBlow()
    {
        bool seen = false;
        for (ulong seed = 1; seed <= 10; seed++)
        {
            var b = f.Duel("CREATURE_FOOTMAN", 40, "CREATURE_GOBLIN", 200, seed, L, R);
            var g = Rage(b, 1);
            b.State.Heroes[0].Present = true;
            b.State.Heroes[0].Perks.Add(Sk.ColdSteel);
            b.Begin();
            b.AddRage(g, 900 - g.RagePoints);
            int hpBefore = g.TotalHealth;
            var a = b.State.Units[0];
            b.State.Active = a.Id;
            var r = b.Apply(new AttackCmd(a.Id, g.Id) { Side = 0 });
            Assert.True(r.Ok, r.Error);
            var dmg = r.Events.OfType<Damaged>().ToList();
            var blow = dmg.First(e => e.Target == g.Id && e.By == null);
            var cold = dmg.FirstOrDefault(e => e.Target == g.Id && e.By == "COLD_STEEL");
            var rage = r.Events.OfType<AbilityTriggered>().First(e => e.Ability == Sk.BloodRage && e.Target == g.Id);
            Assert.True(rage.Value > 0);
            int basis = Math.Min(blow.Damage, hpBefore);
            int expect = b.PerkElementalAmount(X87.Mul(basis, 0.1f), g, "SPELL_ICE_BOLT", simulate: true);
            // the cold hit goes through the damage pipeline itself (queue → 00a61600), so Blood Rage absorbs part of it too
            var coldRage = r.Events.OfType<AbilityTriggered>().Where(e => e.Ability == Sk.BloodRage && e.Target == g.Id).Skip(1).FirstOrDefault();
            Assert.Equal(expect, (cold?.Damage ?? 0) + (coldRage?.Value ?? 0));
            seen = true;
        }
        Assert.True(seen);
    }

    /// <summary>00a5bf60 / flush 008d7f40 → 00a61530: Deadly Strike's half-stack is a kill count — n creatures' health dealt
    /// whole through Blood Rage (rage spent, entry value 0), the top creature keeps its health.</summary>
    [StockFact]
    public void DeadlyStrikeIsAKillCountThroughRage()
    {
        bool seen = false;
        for (ulong seed = 1; seed <= 80 && !seen; seed++)
        {
            var b = f.Duel("CREATURE_DEATH_KNIGHT", 2, "CREATURE_GOBLIN", 300, seed, L, R);
            var g = Rage(b, 1);
            b.Begin();
            b.AddRage(g, 900 - g.RagePoints);
            g.TopHealth = Math.Max(1, g.TopHealth - 1);
            int top = g.TopHealth, count = g.Count, rp = g.RagePoints;
            var a = b.State.Units[0];
            b.State.Active = a.Id;
            var r = b.Apply(new AttackCmd(a.Id, g.Id) { Side = 0 });
            if (!r.Events.OfType<AbilityTriggered>().Any(e => e.Ability == Ab.DeadlyStrike)) continue;
            seen = true;
            var died = r.Events.OfType<Damaged>().First(e => e.Target == g.Id);
            Assert.Equal(count / 2, died.Killed);
            Assert.Equal(top, died.TopHealth);
            var e = r.Events.OfType<AbilityTriggered>().First(x => x.Ability == Sk.BloodRage && x.Target == g.Id);
            Assert.Equal(0, e.Value);
            Assert.True(e.Dead > 0);
        }
        Assert.True(seen);
    }

    /// <summary>00a61530: the kills path drains Arcane Armor's pool but deals the full amount, and skips Last Stand.</summary>
    [Fact]
    public void KillsPathIgnoresArmorAndLastStand()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_PEASANT", 3);
        var t = b.State.Units[1];
        b.State.Heroes[1].Present = true;
        b.State.Heroes[1].Perks.Add(Sk.LastStand);
        b.AddEffect(t, new Effect { Id = "SPELL_CELESTIAL_SHIELD", Value = 0.5, Value2 = 100 });
        b.DealDamage(t, t.TotalHealth, -1, AttackKind.Ability, "ABILITY_HARM_TOUCH", RageAbsorb.SpendOnly);
        Assert.False(t.Alive);
    }

    /// <summary>00a673c0 (00a67700): the striker's rage comes with every strike that is not a retaliation — two strikes, two
    /// gains; being retaliated against adds RecevieMeleeAttackRP only.</summary>
    [Fact]
    public void AttackRageIsPerStrike()
    {
        var b = f.Duel("CREATURE_GOBLIN", 300, "CREATURE_PEASANT", 60, 1, L, R);
        var g = Rage(b, 0);
        b.Begin();
        b.AddEffect(g, new Effect { Id = Fx.RuneBerserking, Positive = true, Dispellable = false });   // one more strike
        int rp = g.RagePoints;
        b.State.Active = g.Id;
        var r = b.Apply(new AttackCmd(g.Id, b.State.Units[1].Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        int strikes = r.Events.OfType<AttackStarted>().Count(e => e.Attacker == g.Id && e.Kind != AttackKind.Retaliation);
        int hitBack = r.Events.OfType<AttackStarted>().Count(e => e.Target == g.Id);
        Assert.True(strikes >= 1);
        int ran = r.Events.OfType<AbilityTriggered>().Count(e => e.UnitId == g.Id && e.Ability == Ab.Cowardice);   // goblins run
        Assert.Equal(rp + strikes * (int)D(b, "MeleeAtackRP") + hitBack * (int)D(b, "RecevieMeleeAttackRP") + ran * (int)D(b, "UseCowardiceRP")
            + (b.State.Units[1].Alive ? 0 : (int)D(b, "EnemyStackKilledRP"))
            - r.Events.OfType<AbilityTriggered>().Where(e => e.Ability == Sk.BloodRage && e.Target == g.Id).Sum(e => e.Dead), g.RagePoints);
    }

    /// <summary>009869e0: using a goblin gives the user UseGoblinRP; the goblin is removed whatever its rage.</summary>
    [Fact]
    public void GoblinUseGivesRageAndRemovesAGoblin()
    {
        var b = f.Duel("CREATURE_SHAMAN_WITCH", 10, "CREATURE_FOOTMAN", 10, 1, new Cell(3, 3), new Cell(10, 10));
        var shaman = Rage(b, 0);
        var gob = BattleSetup.AddCreature(b.Db, b.State, 0, "CREATURE_GOBLIN", 20, new Cell(4, 3), summoned: false);
        if (!gob.Abilities.Contains(Ab.DemonRaged)) { gob.Abilities.Add(Ab.DemonRaged); gob.Abilities.Sort(StringComparer.Ordinal); }
        b.Begin();
        b.AddRage(gob, 900 - gob.RagePoints);
        Assert.True(shaman.Has(Ab.SacrificeGoblin));
        int rp = shaman.RagePoints;
        b.State.Active = shaman.Id;
        var r = b.Apply(new UseAbilityCmd(shaman.Id, Ab.SacrificeGoblin, gob.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(19, gob.Count);
        Assert.Equal(rp + (int)D(b, "UseGoblinRP"), shaman.RagePoints);
    }

    /// <summary>00bbe150: Blind costs BlindedRPPerTurn once (not ReceiveCurseRP).</summary>
    [Fact]
    public void BlindCostsBlindedRp()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_GOBLIN", 100);
        var g = Rage(b, 1);
        b.AddRage(g, 500);
        int rp = g.RagePoints;
        var apply = typeof(Battle).GetMethod("ApplyEffectSpell", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var sp = b.Db.Spell("SPELL_BLIND")!;
        apply.Invoke(b, new object?[] { Actor.Hero(0), 0, sp, Mastery.Basic, 5.0, g, 1, null });
        Assert.True(g.HasEffect("SPELL_BLIND"));
        Assert.Equal(rp + (int)D(b, "BlindedRPPerTurn"), g.RagePoints);
    }

    /// <summary>00a63020: the prediction adds Cold Steel on the blow and Fiery Wrath on blow + cold before Blood Rage takes
    /// its share of the total.</summary>
    [Fact]
    public void PredictionAddsTheExtrasBeforeTheAbsorption()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_GOBLIN", 100);
        var g = Rage(b, 1);
        b.AddRage(g, 900);
        var h = b.State.Heroes[0];
        h.Present = true;
        h.Perks.AddRange(new[] { Sk.ColdSteel, Sk.FieryWrath });
        var a = b.State.Units[0];
        int blow = 200;
        int cold = b.PerkElementalAmount(X87.Mul(b.PerkBasis(g, blow), 0.1f), g, "SPELL_ICE_BOLT", simulate: true);
        int fire = b.PerkElementalAmount(X87.Mul(b.PerkBasis(g, blow + cold), 0.1f), g, "SPELL_FIREBALL", simulate: true);
        int total = blow + cold + fire;
        Assert.Equal(total - b.BloodRageAbsorbed(g, total), b.PredictedTargetDamage(a, g, blow, 1));
        Assert.True(cold > 0 && fire > 0);
    }

    /// <summary>
    /// exe 00a63020 (00a634fb..00a63540): Cold Steel is worked out on the blow without Axe of Slaughter's flat amount
    /// (target count × AxeOfSlaughterDamageHits), which is added after the perks.
    /// </summary>
    [Fact]
    public void PredictionAddsAxeOfSlaughterAfterColdSteel()
    {
        int Predict(bool axe, bool cold)
        {
            var b = f.Duel("CREATURE_FOOTMAN", 50, "CREATURE_PEASANT", 400);
            var a = b.State.Units[0];
            var t = b.State.Units.First(u => u.Side == 1);
            a.Pos = new Cell(4, 4); t.Pos = new Cell(5, 4);
            if (axe) a.Abilities.Add(Ab.AxeOfSlaughter);
            var h = b.State.Heroes[0];
            h.Present = true;
            if (cold) h.Perks.Add(Sk.ColdSteel);
            return b.PredictAttack(a.Id, t.Id, null, ranged: false)!.MinDamage;
        }
        int plain = Predict(false, false), axeOnly = Predict(true, false), coldOnly = Predict(false, true), both = Predict(true, true);
        int axeAmount = axeOnly - plain, coldAmount = coldOnly - plain;
        Assert.True(axeAmount >= 400 && coldAmount > 0);
        Assert.Equal(plain + coldAmount + axeAmount, both);
    }
}
