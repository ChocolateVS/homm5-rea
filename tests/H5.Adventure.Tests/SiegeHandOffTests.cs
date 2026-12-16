using H5.Adventure.State;
using H5.Combat;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Tests;

[Collection("adv")]
public class SiegeHandOffTests(Fixture f)
{
    /// <summary>
    /// Fan manual p.309 "Town Max Level" column. Stronghold is the exception: the manual says 34, the game
    /// data defines 39 building levels. TODO(exe): confirm the town level ratio (town vcall +0x74, see
    /// docs/rules/EXE_FINDINGS.md) for Stronghold; the data count is used until then.
    /// </summary>
    [Theory]
    [InlineData("TOWN_HEAVEN", 36)]
    [InlineData("TOWN_ACADEMY", 36)]
    [InlineData("TOWN_PRESERVE", 38)]
    [InlineData("TOWN_DUNGEON", 37)]
    [InlineData("TOWN_INFERNO", 36)]
    [InlineData("TOWN_NECROMANCY", 36)]
    [InlineData("TOWN_FORTRESS", 39)]
    [InlineData("TOWN_STRONGHOLD", 39)]
    public void TownMaxLevelIsEveryDefinedLevel(string town, int expected) =>
        Assert.Equal(expected, f.NewGame().TownMaxLevel(town));

    [Fact]
    public void TownLevelFactorIsAChoppedQuotient()
    {
        // 00cd21c0: min(built, max) / max as an FDIV chopped to 24 bits; 0.0 (DAT_00e0be10) without records.
        Assert.Equal(MathF.BitDecrement((float)(1.0 / 3)), SiegeBuilder.TownLevelFactor(1, 3));   // nearest rounds 1/3 up
        Assert.Equal(1f, SiegeBuilder.TownLevelFactor(40, 36));
        Assert.Equal(0f, SiegeBuilder.TownLevelFactor(0, 36));
        Assert.Equal(0f, SiegeBuilder.TownLevelFactor(5, 0));
    }

    static (Engine.Adventure G, TownState Town, HeroState Attacker) Assault(Fixture f)
    {
        var g = f.NewGame();
        var town = g.S.Towns.First(t => t.Owner >= 0);
        var attacker = g.S.Heroes.First(h => h.Alive && h.Owner != town.Owner);
        town.Specialization = null;
        Array.Fill(town.Garrison, null);
        town.Garrison[0] = new Stack("CREATURE_PEASANT", 10);
        g.S.Battle = new PendingBattle
        {
            AttackerHero = attacker.Id, DefenderObject = town.Object, Where = town.Pos,
            DefenderArmy = town.Garrison.Live().Select(s => new Stack(s.Creature, s.Count)).ToList(), Siege = true,
        };
        return (g, town, attacker);
    }

    [Fact]
    public void TownAssaultBuildsSiegeWithFortifications()
    {
        var (g, town, _) = Assault(f);
        town.Built["TB_FORT"] = 2;
        var state = g.CreatePendingBattle(11);
        Assert.NotNull(state.Siege);
        Assert.Contains(state.Siege!.Buildings, b => b.Type == "GATE");
        var setup = g.SiegeFor(town);
        Assert.Equal(2, setup.FortLevel);
        Assert.Equal(town.Type, setup.Town);
        Assert.Equal(g.TownMaxLevel(town.Type), setup.TownMaxLevel);
    }

    [Fact]
    public void FieldBattlesHaveNoSiegeOrTownBonuses()
    {
        var g = f.NewGame();
        var a = g.S.Heroes.First(h => h.Alive);
        g.S.Battle = new PendingBattle { AttackerHero = a.Id, DefenderArmy = { new Stack(g.Core.Creatures.Keys.First(), 5) } };
        var state = g.CreatePendingBattle(3);
        Assert.Null(state.Siege);
        Assert.All(state.SideBonuses, b => Assert.Equal((0, 0, 0, 0), (b.Attack, b.Defence, b.Morale, b.Luck)));
    }

    [Fact]
    public void TavernGivesGarrisonMoraleWithoutAHero()
    {
        var (g, town, _) = Assault(f);
        town.Built.Remove("TB_TAVERN");
        var without = g.CreatePendingBattle(5);
        Assert.Equal(0, without.SideBonuses[1].Morale);

        var (g2, town2, _) = Assault(f);
        town2.Built["TB_TAVERN"] = 1;
        var state = g2.CreatePendingBattle(5);
        Assert.Equal(1, state.SideBonuses[1].Morale);
        // The engine applies it to garrison creatures even though no hero defends the town.
        var battle = new Battle(g2.Core, state);
        var garrison = state.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT");
        Assert.Equal(1, battle.MoraleOf(garrison));
    }

    /// <summary>
    /// A tavern built after the heroless garrison's last slot change: the adventure side keeps the stored base without it
    /// (00cd04c0 runs only on a slot set / add), but the combat army's deploy step recomputes the base from the town as it
    /// is (004dc0d0 at 004dc4a8: town param_1[6] vf 0x34(4) → 0045b7a0), so the battle counts the tavern once — not twice
    /// (stored base + side) and not zero (stale base).
    /// </summary>
    [Fact]
    public void GarrisonBattleAfterATavernBuildCountsTheTavernOnce()
    {
        var (g, town, _) = Assault(f);
        g.S.MoonWeek = MoonWeek.Nothing;
        town.Built.Remove("TB_TAVERN");
        town.GarrisonAtTavernChange = null;
        g.ScriptUpgradeBuilding(town, "TB_TAVERN");
        Assert.False(g.GarrisonTavernMorale(town));
        var state = g.CreatePendingBattle(5);
        Assert.Equal((1, 1), (state.SideBonuses[1].Morale, state.SideBonuses[1].Tavern));
        var battle = new Battle(g.Core, state);
        var garrison = state.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT");
        Assert.Equal(1, battle.MoraleOf(garrison));
    }

    /// <summary>
    /// Academy grail (00c55450 at 00c55547..00c55592): clamp(Academy_GrailDefenderKnowledgeBonus, 0, 1000) in the knowledge slot
    /// of the stat record given to the defending combat hero (vf 0x38), then the current mana rises by the maximum's increase.
    /// </summary>
    [Fact]
    public void AcademyGrailRaisesTheDefendersKnowledgeAndCurrentMana()
    {
        var (g, town, _) = Assault(f);
        town.Type = "TOWN_ACADEMY";
        town.Built["TB_GRAIL"] = 1;
        int k = Math.Clamp((int)g.Core.Stats.Get("adventure/TownBuildingBonuses/Academy_GrailDefenderKnowledgeBonus", 10), 0, 1000);
        Assert.Equal(k, g.TownBonuses(town).Defenders.HeroKnowledge);
        var def = g.S.Heroes.First(h => h.Alive && h.Owner == town.Owner);
        def.Mana = 3;
        g.S.Battle!.DefenderHero = def.Id;
        int raise = g.MaxMana(def, k) - g.MaxMana(def);
        Assert.True(raise > 0);
        var state = g.CreatePendingBattle(5);
        Assert.Equal(3 + raise, state.Heroes[1].Mana);
    }

    [StockFact]
    public void FactionBuildingsAndSpecialisationsMapToSides()
    {
        var g = f.NewGame();
        var t = new TownState { Type = "TOWN_INFERNO", Owner = 0 };
        t.Built["TB_SPECIAL_1"] = 1;          // Infernal Loom
        t.Built["TB_GRAIL"] = 1;              // Deity of Fire
        var (d, a) = g.TownBonuses(t);
        Assert.Equal(-2, a.Luck);
        Assert.Equal(10, d.HeroSpellPower);

        t = new TownState { Type = "TOWN_PRESERVE", Owner = 0 };
        t.Built["TB_SPECIAL_2"] = 2;          // Sparkling Fountain
        (d, _) = g.TownBonuses(t);
        Assert.Equal(2, d.Luck);

        t = new TownState { Type = "TOWN_NECROMANCY", Owner = 0 };
        t.Built["TB_SPECIAL_2"] = 1;          // Unholy Temple
        (_, a) = g.TownBonuses(t);
        Assert.Equal(-2, a.Morale);

        t = new TownState { Type = "TOWN_FORTRESS", Owner = 0 };
        t.Built["TB_GRAIL"] = 1;              // Blazing Anvil
        t.Built["TB_SPECIAL_4"] = 1;          // Stoneworks
        t.Built["TB_SPECIAL_3"] = 1;          // Guard Post
        (d, _) = g.TownBonuses(t);
        // 00c54880 0x121 on the units (defence + RPGStats +0x180), 00c55450 on the hero (defence and spell power, clamped).
        Assert.Equal((6, 6, 6, true), (d.Defence, d.HeroSpellPower, d.HeroDefence, d.BlazingAnvil));
        var siege = g.SiegeFor(t);
        Assert.True(siege.Stoneworks);
        Assert.Equal(5 * t.DevLevel * g.S.Month, siege.GuardPostDefenders);
    }

    /// <summary>
    /// Town specialisation (town vf 0xdc, types.xml TownBonus) → SPELL_TOWN_* effects of 00c54880 (defending units) /
    /// 00c54a80 (assailing units) → the getters' fixed values (attack 0098a430, defence 00989790, luck 00989c40, morale 00989fd0).
    /// </summary>
    [Theory]
    [InlineData("TOWN_BONUS_PLUS_OFFENCE", 1, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData("TOWN_BONUS_PLUS_OFFENCE_2", 2, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData("TOWN_BONUS_PLUS_DEFENCE", 0, 1, 0, 0, 0, 0, 0, 0)]
    [InlineData("TOWN_BONUS_PLUS_DEFENCE_OFFENCE_2", 2, 2, 0, 0, 0, 0, 0, 0)]
    [InlineData("TOWN_BONUS_PLUS_MORALE", 0, 0, 1, 0, 0, 0, 0, 0)]
    [InlineData("TOWN_BONUS_PLUS_LUCK", 0, 0, 0, 1, 0, 0, 0, 0)]
    [InlineData("TOWN_BONUS_ELVEN_CAPITAL", 0, 0, 2, 2, 0, 0, 0, 0)]
    [InlineData("TOWN_BONUS_MINUS_OFFENCE", 0, 0, 0, 0, -1, 0, 0, 0)]
    [InlineData("TOWN_BONUS_MINUS_DEFENCE", 0, 0, 0, 0, 0, -1, 0, 0)]
    [InlineData("TOWN_BONUS_MINUS_DEFENCE_2", 0, 0, 0, 0, 0, -2, 0, 0)]
    [InlineData("TOWN_BONUS_MINUS_DEFENCE_OFFENCE", 0, 0, 0, 0, -1, -1, 0, 0)]
    [InlineData("TOWN_BONUS_MINUS_MORALE", 0, 0, 0, 0, 0, 0, -1, 0)]
    [InlineData("TOWN_BONUS_MINUS_LUCK", 0, 0, 0, 0, 0, 0, 0, -1)]
    [InlineData("TOWN_BONUS_MARKETPLACE", 0, 0, 0, 0, 0, 0, 0, 0)]
    public void SpecialisationsMapAsTheSiegeEffects(string bonus, int dA, int dD, int dM, int dL, int aA, int aD, int aM, int aL)
    {
        var d = new Engine.Adventure.TownCombatBonus();
        var a = new Engine.Adventure.TownCombatBonus();
        Engine.Adventure.ApplySpecialization(bonus, d, a);
        Assert.Equal((dA, dD, dM, dL, aA, aD, aM, aL), (d.Attack, d.Defence, d.Morale, d.Luck, a.Attack, a.Defence, a.Morale, a.Luck));
    }

    /// <summary>
    /// FUN_00cd0a30: BaseCreatureToPlace becomes its first Upgrades entry (record +0x104) when a dwelling creature list of the
    /// town (pool list +0x148, filled by 00cd46c0 from every built level) holds it; 00853f90 places that creature.
    /// </summary>
    [Fact]
    public void GuardPostPlacesTheFirstUpgradeWhenTheTownOffersIt()
    {
        var g = f.NewGame();
        var t = new TownState { Type = "TOWN_FORTRESS", Owner = 0 };
        t.Built["TB_SPECIAL_3"] = 1;
        string baseC = g.Core.Stats.Str("adventure/TownBuildingBonuses/Fortress_GuardPostStats/BaseCreatureToPlace", "");
        var up = g.Core.Creatures[baseC].Upgrades[0];
        int tier = Enumerable.Range(1, 7).First(i => g.Db.Building(t.Type, $"TB_DWELLING_{i}", 2)?.Creature == up);
        t.Built[$"TB_DWELLING_{tier}"] = 1;
        Assert.Equal(baseC, g.GuardPostCreature(t));
        t.Built[$"TB_DWELLING_{tier}"] = 2;
        Assert.Equal(up, g.GuardPostCreature(t));
        Assert.Equal(up, g.SiegeFor(t).GuardPostCreature);
    }

    /// <summary>Player +0x1c8 (recount 004fcd80 / 004fce0c): +1 per owned town with ability 0x2c (Stronghold TB_SPECIAL_4).</summary>
    [Fact]
    public void PileOfSkullsCountsThePlayersTowns()
    {
        var g = f.NewGame();
        g.S.Towns.RemoveAll(t => t.Owner == 0);
        Assert.Equal(0, g.PileOfSkullsTowns(0));
        g.S.Towns.Add(new TownState { Type = "TOWN_STRONGHOLD", Owner = 0, Built = { ["TB_SPECIAL_4"] = 1 } });
        g.S.Towns.Add(new TownState { Type = "TOWN_STRONGHOLD", Owner = 0, Built = { ["TB_SPECIAL_4"] = 1 } });
        g.S.Towns.Add(new TownState { Type = "TOWN_STRONGHOLD", Owner = 0, Built = { ["TB_SPECIAL_3"] = 1 } });
        g.S.Towns.Add(new TownState { Type = "TOWN_FORTRESS", Owner = 0, Built = { ["TB_SPECIAL_4"] = 1 } });
        g.S.Towns.Add(new TownState { Type = "TOWN_STRONGHOLD", Owner = 1, Built = { ["TB_SPECIAL_4"] = 1 } });
        Assert.Equal(2, g.PileOfSkullsTowns(0));
    }

    /// <summary>Player +0x19c (recount 004fcc70 at 004fcd2c): +1 per owned town with ability 0x1b (Dungeon TB_SPECIAL_1 level 2).</summary>
    [Fact]
    public void PrimalChaosAltarsCountThePlayersTowns()
    {
        var g = f.NewGame();
        g.S.Towns.RemoveAll(t => t.Owner == 0);
        g.S.Towns.Add(new TownState { Type = H5.Combat.Towns.Dungeon, Owner = 0, Built = { ["TB_SPECIAL_1"] = 2 } });
        g.S.Towns.Add(new TownState { Type = H5.Combat.Towns.Dungeon, Owner = 0, Built = { ["TB_SPECIAL_1"] = 2 } });
        g.S.Towns.Add(new TownState { Type = H5.Combat.Towns.Dungeon, Owner = 0, Built = { ["TB_SPECIAL_1"] = 1 } });
        g.S.Towns.Add(new TownState { Type = H5.Combat.Towns.Academy, Owner = 0, Built = { ["TB_SPECIAL_1"] = 2 } });
        g.S.Towns.Add(new TownState { Type = H5.Combat.Towns.Dungeon, Owner = 1, Built = { ["TB_SPECIAL_1"] = 2 } });
        Assert.Equal(2, g.PrimalChaosAltars(0));
    }

    /// <summary>
    /// FUN_00cd0a30: town vf 0x78 (sum of building levels) × CreaturesPerTownLevelPerMonth (5) × (day counter / 28 + 1),
    /// the day counter being 0-based (day 28 is still month 1, day 29 month 2).
    /// </summary>
    [Fact]
    public void GuardPostCountFollowsTownLevelAndMonth()
    {
        var g = f.NewGame();
        var t = new TownState { Type = "TOWN_FORTRESS", Owner = 0 };
        Assert.Equal(0, g.GuardPostCount(t));
        t.Built["TB_FORT"] = 2;
        t.Built["TB_SPECIAL_3"] = 1;
        t.Built["TB_DWELLING_1"] = 2;          // town level 5
        int per = DataFixture.Pick(5, 4);      // CreaturesPerTownLevelPerMonth: stock 5, MMH55 4
        g.S.Day = 28;
        Assert.Equal(5 * per * 1, g.GuardPostCount(t));
        g.S.Day = 29;
        Assert.Equal(5 * per * 2, g.GuardPostCount(t));
        g.S.Day = 85;
        Assert.Equal(5 * per * 4, g.GuardPostCount(t));
        Assert.Equal(0, g.GuardPostCount(new TownState { Type = "TOWN_HEAVEN", Owner = 0, Built = { ["TB_SPECIAL_3"] = 1 } }));
    }

    [SkippableFact]
    public void GrailsBoostTheOwnersHeroesEverywhere()
    {
        // The grail terms of hero vf 0x10 = 00b4cc50 / vf 8 = 00b4ca10 (player record flags of 004fcc70).
        var g = f.NewGame();
        var town = g.S.Towns.First(t => t.Owner >= 0);
        var hero = new HeroState { Owner = town.Owner };
        Assert.Equal((0, 0), (g.GrailAttackTerm(hero), g.GrailLuckTerm(hero)));
        town.Built["TB_GRAIL"] = 1;
        // Every case, not only the first town's race on the test map.
        foreach (var type in new[] { town.Type, "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_STRONGHOLD", "TOWN_ACADEMY", "TOWN_INFERNO" })
        {
            town.Type = type;
            var (atk, luck) = (g.GrailAttackTerm(hero), g.GrailLuckTerm(hero));
            switch (type)
            {
                case "TOWN_HEAVEN" or "TOWN_PRESERVE": Assert.Equal((0, 2), (atk, luck)); break;
                case "TOWN_STRONGHOLD": Assert.Equal((4, 0), (atk, luck)); break;
                default: Assert.Equal((0, 0), (atk, luck)); break;
            }
        }
        // Flags, not counts: a second Haven grail town adds nothing; a hero without an owner gets none.
        town.Type = "TOWN_HEAVEN";
        var second = g.S.Towns.FirstOrDefault(t => t != town);
        Require.That(second != null, "a second town on the test map");
        second!.Owner = town.Owner; second.Type = "TOWN_HEAVEN"; second.Built["TB_GRAIL"] = 1;
        Assert.Equal(2, g.GrailLuckTerm(hero));
        Assert.Equal(0, g.GrailLuckTerm(new HeroState { Owner = -1 }));
    }

    [Fact]
    public void WarpathAddsTheRpgStatsMovement()
    {
        // 00af3670 @ 00af382f: vf 0x100(vf 0xf4 + RPGStats +0x700 PathOfWar_MovePointsBonus), not the manual's 350.
        var g = f.NewGame();
        var h = new HeroState { Owner = 0, MovePoints = 100 };
        g.WarpathMovement(h);
        Assert.Equal(100, h.MovePoints);
        h.Perks.Add("HERO_SKILL_PATH_OF_WAR");
        g.WarpathMovement(h);
        Assert.Equal(100 + DataFixture.Pick(250, 150), h.MovePoints);
    }
}
