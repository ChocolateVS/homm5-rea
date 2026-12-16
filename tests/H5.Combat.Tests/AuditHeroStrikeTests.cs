using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>Hero strike rules from H5_Game.exe FUN_008cf270 / FUN_00bc1b90 (docs/rules/audit/combat_heroes.md).</summary>
[Collection("game")]
public class AuditHeroStrikeTests(GameDataFixture f)
{
    (Battle b, BattleState s) Setup()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_IMP", 50) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        return (new Battle(f.Db, s), s);
    }

    // exe FUN_00bc1b90: Offender multiplies the strike by trunc(level x 0.05 + 1) (x87 truncation), applied after the
    // kills x health base and before the minimum of 1.
    [Fact]
    public void OffenderScalesTheStrikeByLevel()
    {
        var (b, s) = Setup();
        var h = s.Heroes[0];
        var imp = s.Units.First(u => u.CreatureId == "CREATURE_IMP");
        h.Specialization = "";
        int plain = b.HeroStrikeDamage(h, imp, 0);
        h.Specialization = "HERO_SPEC_OFFENDER";
        float per = (float)f.Db.Stats.Get("combat/HeroSpecializations/Barbarian/Offender_HeroAttackDamageBonusPerLevel", 0.05);
        Assert.Equal((int)(((float)h.Level * per + 1f) * plain), b.HeroStrikeDamage(h, imp, 0));
    }

    // exe 008cf406-008cf443: critical chance = CriticalStrike_ChanceToWork with Critical Strike, plus
    // PowerfullBlow_ChanceToCritical for Powerful Blow strikes, capped at 100. (The engine used 10% x 4 for Powerful Blow.)
    [StockFact]
    public void CriticalChanceComposesCriticalStrikeAndPowerfulBlow()
    {
        var (b, s) = Setup();
        var h = s.Heroes[0];
        h.Perks.Remove("HERO_SKILL_CRITICAL_STRIKE");
        Assert.Equal(0, b.HeroCritChance(h, powerfulBlow: false));
        Assert.Equal(10, b.HeroCritChance(h, powerfulBlow: true));
        h.Perks.Add("HERO_SKILL_CRITICAL_STRIKE");
        Assert.Equal(30, b.HeroCritChance(h, powerfulBlow: false));
        Assert.Equal(40, b.HeroCritChance(h, powerfulBlow: true));
    }

    // exe FUN_00bc1b90: Deadeye Shot raises the PLAIN strike's level by 3 (HeroStrikeDamage with levelBonus 3).
    [StockFact]
    public void DeadeyeShotAddsThreeLevelsToThePlainStrike()
    {
        var (b, s) = Setup();
        var h = s.Heroes[0];
        h.Perks.Remove("HERO_SKILL_CRITICAL_STRIKE");
        h.FavoriteEnemies.Clear();
        h.Perks.Add("HERO_SKILL_SNIPE_DEAD");
        var imp = s.Units.First(u => u.CreatureId == "CREATURE_IMP");
        int expected = b.HeroStrikeDamage(h, imp, 3);
        s.Units.RemoveAll(u => u.IsWarMachine);   // the hero's own blow is measured: no war machine may shoot in the same step (their place among the first actors follows Battle.CtorDraws)
        b.Begin();
        int before = imp.TotalHealth;
        // Advance to the hero's turn and strike.
        for (int i = 0; i < 50 && b.SideToAct is not null && !(b.State.Active == Actor.Hero(0)); i++)
        {
            var la = b.GetLegalActions();
            if (la == null) break;
            b.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b.SideToAct!.Value });
        }
        Assert.Equal(Actor.Hero(0), b.State.Active);
        before = imp.TotalHealth;
        Assert.True(b.Apply(new HeroAttackCmd(imp.Id) { Side = 0 }).Ok);
        Assert.Equal(expected, before - imp.TotalHealth);
    }

    // exe 00bc1c7d..00bc1d05: Deadeye Shot at a favoured enemy (plain strike only) makes the strike max(2·dmg, the target's
    // top-creature health vf 0x1d4) after the Might week and BEFORE Offender (00bc1d20); the critical roll (008cf3f8)
    // doubles that afterwards. The engine used max(2·dmg, full creature health) after the critical (fan manual p.138).
    [Fact]
    public void DeadeyeShotFavouredDoublingComesBeforeOffender()
    {
        var (b, s) = Setup();
        var h = s.Heroes[0];
        var imp = s.Units.First(u => u.CreatureId == "CREATURE_IMP");
        h.Specialization = "";
        h.Perks.Add("HERO_SKILL_SNIPE_DEAD");
        h.FavoriteEnemies.Clear();
        int baseDmg = b.HeroStrikeDamage(h, imp, 3);
        h.FavoriteEnemies.Add("CREATURE_IMP");
        Assert.Equal(baseDmg, b.HeroStrikeDamage(h, imp, 3));                       // not a plain strike: unchanged
        Assert.Equal(Math.Max(2 * baseDmg, imp.TopHealth), b.HeroStrikeDamage(h, imp, 3, plain: true));
        h.Specialization = "HERO_SPEC_OFFENDER";
        float per = (float)f.Db.Stats.Get("combat/HeroSpecializations/Barbarian/Offender_HeroAttackDamageBonusPerLevel", 0.05);
        Assert.Equal((int)(((float)h.Level * per + 1f) * Math.Max(2 * baseDmg, imp.TopHealth)),
            b.HeroStrikeDamage(h, imp, 3, plain: true));
        imp.TopHealth = 1;   // a wounded top creature: the doubled strike wins
        h.Specialization = "";
        Assert.Equal(2 * baseDmg, b.HeroStrikeDamage(h, imp, 3, plain: true));
    }

    // exe FUN_004bc470: +2 HP per equipped Ring of Life (2 x CountArtifact(21) via FUN_00ca6680) — was missing.
    [Fact]
    public void RingOfLifeAddsTwoHealthPerRing()
    {
        // The preset hero belongs to the database every test class shares: the rings go on a copy of it.
        var preset = f.Db.DuelPresets[0].Hero;
        BattleState Make(int rings)
        {
            var hero = new HeroInstance
            {
                Shared = preset.Shared, Level = preset.Level, Attack = preset.Attack, Defence = preset.Defence,
                SpellPower = preset.SpellPower, Knowledge = preset.Knowledge, Skills = preset.Skills.ToList(), Perks = preset.Perks.ToList(),
                Artifacts = preset.Artifacts.Where(a => a != "RING_OF_LIFE").Concat(Enumerable.Repeat("RING_OF_LIFE", rings)).ToList(),
            };
            return BattleSetup.Create(f.Db,
                new ArmySetup { Hero = hero, Army = new() { new ArmySlot("CREATURE_IMP", 10) } },
                new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_IMP", 10) } },
                7, skipTactics: true, arena: "Grass_Big_01");
        }
        int plain = Make(0).Units.First(u => u.Side == 0).BaseHealth;
        Assert.Equal(plain + 2, Make(1).Units.First(u => u.Side == 0).BaseHealth);
        Assert.Equal(plain + 4, Make(2).Units.First(u => u.Side == 0).BaseHealth);
    }

    // exe 00978670 / FUN_00977260: when the enemy hero's armed Counterspell negates a spell, a caster with Dark Renewal
    // (HERO_SKILL_PAYBACK) and a non-mass spell is set to ATB 0.2 + 0.1·Sorcery mastery (resolves the ATB-owner GAP).
    [Fact]
    public void CounteredCasterWithDarkRenewalKeepsPaybackAtb()
    {
        var (b, s) = Setup();
        var h = s.Heroes[0];
        var enemy = s.Heroes[1];
        h.Perks.Add("HERO_SKILL_PAYBACK");
        h.Skills.RemoveAll(x => x.SkillId == "HERO_SKILL_SORCERY");
        h.Skills.Add(new H5.Core.Data.SkillEntry("HERO_SKILL_SORCERY", H5.Core.Data.Mastery.Advanced));
        if (!h.Spells.Contains("SPELL_MAGIC_ARROW")) h.Spells.Add("SPELL_MAGIC_ARROW");
        h.Mana = 500;
        enemy.Mana = 500;
        enemy.Links["COUNTERSPELL"] = 1;
        b.Begin();
        for (int i = 0; i < 50 && b.State.Active != Actor.Hero(0); i++)
        {
            var la = b.GetLegalActions();
            if (la == null) break;
            b.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b.SideToAct!.Value });
        }
        Assert.Equal(Actor.Hero(0), b.State.Active);
        enemy.Links["COUNTERSPELL"] = 1;
        var imp = s.Units.First(u => u.CreatureId == "CREATURE_IMP" && u.Alive);
        var r = b.Apply(new CastSpellCmd(Actor.Hero(0), "SPELL_MAGIC_ARROW", imp.Id) { Side = 0 });
        Assert.True(r.Ok);
        Assert.False(enemy.Links.ContainsKey("COUNTERSPELL"));
        // The end-of-action reset (time then advances to the next actor).
        var reset = r.Events.OfType<AtbChanged>().First(e => e.Actor == Actor.Hero(0));
        Assert.Equal((double)(0.2f + 0.1f * 2), reset.Atb, 6);
    }
}
