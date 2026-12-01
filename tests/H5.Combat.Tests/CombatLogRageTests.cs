using System.Reflection;
using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>
/// Blood Rage damage absorption (exe 00a61600 → 00a5b9d0 / 00a5b8b0, log entry 00c9b210 skill 0xac) and the Offender
/// specialization's start (combat hero ctor 00bc2010). See docs/rules/AUDIT_COMBAT_UI.md "Hero skill / specialization entries".
/// </summary>
[Collection("game")]
public class CombatLogRageTests(GameDataFixture f)
{
    static List<BattleEvent> Events(Battle b) =>
        (List<BattleEvent>)typeof(Battle).GetField("_ev", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(b)!;

    Battle RagedGoblins(Mastery m, int rp)
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_GOBLIN", 100);
        var h = b.State.Heroes[1];
        h.Present = true;
        h.Skills = new() { new SkillEntry(Sk.BloodRage, m) };
        b.AddRage(b.State.Units[1], rp);   // rage level and its health bonus with it
        return b;
    }

    (int Pct, int Coef) Data(Battle b) =>
        ((int)b.Db.Stats.Array("combat/Creatures/Stronghold/DemonRage/DamageAbsorbtionPerHeroSkill")[1],
         (int)b.Db.Stats.Get("combat/Creatures/Stronghold/DemonRage/HealthToRageTransferCoef"));

    /// <summary>
    /// 100 goblins, basic Demonic Rage, a 100-damage hit: absorbed = min(pct · 100 / 100, 300 · RP / coef) with the
    /// data's DamageAbsorbtionPerHeroSkill / HealthToRageTransferCoef; spent = coef · absorbed / 300; the entry carries both.
    /// </summary>
    [Fact]
    public void BloodRageAbsorbsAShareAndSpendsRage()
    {
        var b = RagedGoblins(Mastery.Basic, 900);
        var (pct, coef) = Data(b);
        var g = b.State.Units[1];
        int before = g.TotalHealth, hc = b.MaxHealthOf(g) * g.Count;
        int abs = Math.Min(pct, hc * 900 / coef), lvl = g.RageLevel;
        Assert.True(abs > 0);
        b.DealDamage(g, 100, b.State.Units[0].Id, AttackKind.Melee, null);
        Assert.Equal(before - (100 - abs), g.TotalHealth);
        int spent = coef * abs / hc;
        Assert.Equal(900 - spent, g.RagePoints);
        Assert.Equal(lvl, g.RageLevel);
        var e = Events(b).OfType<AbilityTriggered>().Single(x => x.Ability == Sk.BloodRage);
        Assert.Equal((Actor.Hero(1), g.Id, abs, spent), (e.UnitId, e.Target!.Value, e.Value, e.Dead));
        // the cap: few rage points absorb at most health · count · RP / coef
        int rp = coef / 300 + 1;   // below the first rage level
        b = RagedGoblins(Mastery.Basic, rp);
        g = b.State.Units[1];
        (before, hc) = (g.TotalHealth, b.MaxHealthOf(g) * g.Count);
        b.DealDamage(g, 100, b.State.Units[0].Id, AttackKind.Melee, null);
        Assert.Equal(before - (100 - Math.Min(pct, hc * rp / coef)), g.TotalHealth);
    }

    /// <summary>No rage points or no Demonic Rage mastery: nothing absorbed, nothing logged; the kills path spends only.</summary>
    [Fact]
    public void BloodRageNeedsRageAndTheSkill()
    {
        foreach (var (m, rp) in new[] { (Mastery.Basic, 0), (Mastery.None, 500) })
        {
            var b = RagedGoblins(m, rp);
            var g = b.State.Units[1];
            int before = g.TotalHealth;
            b.DealDamage(g, 100, b.State.Units[0].Id, AttackKind.Melee, null);
            Assert.Equal(before - 100, g.TotalHealth);
            Assert.DoesNotContain(Events(b).OfType<AbilityTriggered>(), x => x.Ability == Sk.BloodRage);
        }
        var k = RagedGoblins(Mastery.Basic, 900);
        var kg = k.State.Units[1];
        int kb = kg.TotalHealth;
        k.DealDamage(kg, 100, k.State.Units[0].Id, AttackKind.Ability, "ABILITY_HARM_TOUCH", RageAbsorb.SpendOnly);
        Assert.Equal(kb - 100, kg.TotalHealth);
        Assert.True(kg.RagePoints < 900);
        Assert.Equal(0, Events(k).OfType<AbilityTriggered>().Single(x => x.Ability == Sk.BloodRage).Value);
    }

    /// <summary>The attack prediction shows the absorbed blow (00a63020 → 00a5b8b0).</summary>
    [Fact]
    public void PredictionShowsTheAbsorbedBlow()
    {
        var plain = RagedGoblins(Mastery.Basic, 0);
        var raged = RagedGoblins(Mastery.Basic, 900);
        var p0 = plain.PredictAttack(plain.State.Units[0].Id, plain.State.Units[1].Id, null, false)!;
        var p1 = raged.PredictAttack(raged.State.Units[0].Id, raged.State.Units[1].Id, null, false)!;
        Assert.True(p0.MaxDamage >= 7);
        int pct = Data(raged).Pct;
        Assert.Equal(p0.MaxDamage - p0.MaxDamage * pct / 100, p1.MaxDamage);
        Assert.Equal(p0.MinDamage - p0.MinDamage * pct / 100, p1.MinDamage);
    }

    /// <summary>An Offender hero starts at ATB 0x3f7ff972 (00bc2010 → FUN_00a2d6a0), so it acts before stacks on a random start.</summary>
    [Fact]
    public void OffenderStartsReadyToAct()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_GOBLIN", 100);
        var h = b.State.Heroes[0];
        h.Present = true;
        h.Specialization = "HERO_SPEC_OFFENDER";
        b.Begin();
        Assert.Equal(Actor.Hero(0), b.State.Active);
    }
}
