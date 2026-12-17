using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>Read-only queries behind the special prediction formats and the Elemental Chains log entry.</summary>
[Collection("game")]
public class UiQueryTests(GameDataFixture f)
{
    /// <summary>exe 00977e60: total = D + trunc(D·m − D); the bonus is split off the reported total.</summary>
    [Fact]
    public void ElementalVisionBonusInvertsTheChop()
    {
        foreach (float m in new[] { 1.1f, 1.3f, 1.6f, 2.2f })
            for (int d = 1; d < 600; d += 7)
            {
                int extra = (int)((double)d * m - d);
                Assert.Equal(extra, Battle.ElementalVisionBonus(d + extra, m));
            }
        Assert.Equal(0, Battle.ElementalVisionBonus(100, 1f));
    }

    /// <summary>The log's multiplier is the engine's: splitting the folded total gives back ElementalChainExtra's bonus.</summary>
    [Fact]
    public void ElementalVisionMultiplierMatchesTheEngine()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_PEASANT", 10) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        foreach (var hh in s.Heroes) { hh.Specialization = ""; hh.Artifacts.Clear(); hh.Perks.Clear(); }
        var b = new Battle(f.Db, s);
        var h = s.Heroes[0];
        var t = s.Units.Single(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT");
        var bolt = f.Db.Spell("SPELL_LIGHTNING_BOLT")!;
        h.Class = "HERO_CLASS_WARLOCK";
        h.Perks.Add(Sk.ElementalVision);
        h.Skills.RemoveAll(x => x.SkillId == Sk.Invocation);
        h.Skills.Add(new SkillEntry(Sk.Invocation, Mastery.Expert));
        h.ElementalAltars = 1;
        foreach (bool chains in new[] { false, true })
        {
            if (chains) h.Perks.Add("HERO_SKILL_ABSOLUTE_CHAINS");
            for (int d = 5; d < 400; d += 13)
            {
                t.Element1 = Elements.Earth;
                int extra = b.ElementalChainExtra(h, bolt, t, d);
                Assert.Equal(extra, Battle.ElementalVisionBonus(d + extra, b.ElementalVisionMultiplier(0)));
            }
        }
    }

    /// <summary>exe 0097f610 case 0x148: Seduce shows the 009774a0 duration; mind-immune targets get no format.</summary>
    [Fact]
    public void SeducePredictionUsesTheEngineDuration()
    {
        var b = f.Duel("CREATURE_SUCCUBUS_SEDUCER", 20, "CREATURE_PEASANT", 30, posA: new Cell(4, 4), posB: new Cell(8, 4));
        var (a, t) = (b.State.Units[0], b.State.Units[1]);
        var p = b.PredictSeduce(a.Id, t.Id)!;
        Assert.Equal("DURATION", p.Kind);
        Assert.Equal((float)Battle.SeduceDuration(a.Count, a.Power, t.Count, t.Power), p.Turns, 3);
        var golem = f.Duel("CREATURE_SUCCUBUS_SEDUCER", 20, "CREATURE_IRON_GOLEM", 10, posA: new Cell(4, 4), posB: new Cell(8, 4));
        Assert.Null(golem.PredictSeduce(golem.State.Units[0].Id, golem.State.Units[1].Id));
    }

    /// <summary>The prediction runs on a copy: hovering a damage-over-time spell leaves the battle unchanged.</summary>
    [Fact]
    public void DotPredictionDoesNotChangeState()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_PEASANT", 30, posA: new Cell(4, 4), posB: new Cell(8, 4));
        string before = b.State.Serialize();
        b.PredictDotSpell(0, "SPELL_PLAGUE", b.State.Units[1].Id);
        b.PredictWarcry(0, "SPELL_WARCRY_FEAR_MY_ROAR", b.State.Units[1].Id);
        Assert.Equal(before, b.State.Serialize());
    }

    /// <summary>00982010: an area spell (IsAreaAttack, 00a34670) goes to 00981650 before the damage-over-time branch, so
    /// Firewall on a stack gets no COMBAT_PREDICTION_DOT_SPELL; Plague (not an area spell) does.</summary>
    [Fact]
    public void FirewallHasNoDotPrediction()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_PEASANT", 30) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        var b = new Battle(f.Db, s);
        int t = s.Units.Single(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT").Id;
        Assert.True(f.Db.Spell("SPELL_FIREWALL")!.IsAreaAttack);
        Assert.Null(b.PredictDotSpell(0, "SPELL_FIREWALL", t));
        Assert.Equal("DOT", b.PredictDotSpell(0, "SPELL_PLAGUE", t)?.Kind);
    }
    /// <summary>009be2a0 case 0x124 → 008cfbc0: Word of the Chief on an own stack predicts the hero's (not plain) strike
    /// on it, COMBAT_PREDICTION_DIRECT_DAMAGE_ABILITY with damage and kills 00a6bd90(target, d, 1).</summary>
    [Fact]
    public void WordOfTheChiefPredictsTheHeroStrike()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_PEASANT", 30) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        var b = new Battle(f.Db, s);
        var own = s.Units.Single(u => u.Side == 0 && u.CreatureId == "CREATURE_FOOTMAN");
        var p = b.PredictWarcry(0, "SPELL_WARCRY_WORD_OF_THE_CHIEF", own.Id);
        Assert.Equal("DIRECT_DAMAGE_ABILITY", p?.Kind);
        int d = b.HeroStrikeDamage(s.Heroes[0], own, 0);
        Assert.Equal(d, p!.Damage);
        Assert.Equal(Battle.KillsFor(d, own), p.Kills);
    }
    /// <summary>008cfde0 → 008cfbc0 kind 0: the hero-attack hover predicts the plain strike (00bc1b90 kind 0: Deadeye Shot
    /// adds 3 levels), kills 00a6bd90(target, d, 1).</summary>
    [Fact]
    public void HeroAttackPredictsThePlainStrike()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_PEASANT", 300) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        var b = new Battle(f.Db, s);
        var t = s.Units.Single(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT");
        var h = s.Heroes[0];
        int d = b.HeroStrikeDamage(h, t, 0, plain: true);
        Assert.Equal((d, Battle.KillsFor(d, t)), b.PredictHeroAttack(0, t.Id));
        h.Perks.Add(Sk.DeadeyeShot);
        int d3 = b.HeroStrikeDamage(h, t, 3, plain: true);
        Assert.Equal(d3, b.PredictHeroAttack(0, t.Id)?.Damage);
        Assert.True(d3 > d);
    }
    /// <summary>00982010 (009827e6..00982803): against Enchanted Obsidian the Plague box still comes, damage and kills 0.</summary>
    [SkippableFact]
    public void PlagueOnEnchantedObsidianPredictsNoDamage()
    {
        var gargoyle = Require.Found(f.Db.Creatures.Values.FirstOrDefault(c => c.Abilities.Contains("ABILITY_ENCHANTED_OBSIDIAN")), "a creature with Enchanted Obsidian");
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot(gargoyle.Id, 30) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        var b = new Battle(f.Db, s);
        int t = s.Units.Single(u => u.Side == 1 && u.CreatureId == gargoyle.Id).Id;
        var p = b.PredictDotSpell(0, "SPELL_PLAGUE", t);
        Assert.Equal("DOT", p?.Kind);
        Assert.Equal(0, p!.Damage);
        Assert.Equal(0, p.Kills);
    }
}
