using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>Rules that cited the fan manual, re-traced in H5_Game.exe (docs/rules/audit/combat_sweep_21.md).</summary>
[Collection("game")]
public class AuditManualSweepTests(GameDataFixture f)
{
    BattleState Make(string a, string d, ulong seed = 5, ArenaGround? ground = null, bool hero = true) =>
        BattleSetup.Create(f.Db,
            new ArmySetup { Hero = hero ? f.Db.DuelPresets[0].Hero : null, Army = { new ArmySlot(a, 20) } },
            new ArmySetup { Army = { new ArmySlot(d, 20) } }, seed, skipTactics: true, ground: ground);

    // exe 009bb340: N(t) = [BaseCreature set] + tier + max(1, count / growth), N(g) = the snare's power, table {25 x 4}
    // through FUN_00c506f0; the result 1..4 is the outcome + 1.
    [Fact]
    public void SnareRollUsesTheExeTerms()
    {
        var s1 = Make("CREATURE_FOOTMAN", "CREATURE_SWORDSMAN");
        var s2 = Make("CREATURE_FOOTMAN", "CREATURE_SWORDSMAN");
        var b1 = new Battle(f.Db, s1);
        var b2 = new Battle(f.Db, s2);
        var v1 = s1.Units.First(u => u.CreatureId == "CREATURE_SWORDSMAN");
        var c = f.Db.Creatures["CREATURE_SWORDSMAN"];
        int nt = 1 + c.Tier + Math.Max(1, v1.Count / Math.Max(1, v1.WeeklyGrowth));
        for (int power = 1; power <= 12; power++)
            Assert.Equal(b2.ShiftedRoll(nt, power, new[] { 25, 25, 25, 25 }) - 1,
                b1.SnareOutcome(v1, new FieldObject { Kind = "SNARE", Power = power }));
    }

    // exe 004bc710 / 004bc780: only the Ballista multiplies its factor by Attack + Knowledge.
    [Fact]
    public void OnlyTheBallistaScalesItsDamageWithTheHero()
    {
        var s = Make("CREATURE_FOOTMAN", "CREATURE_IMP");
        var h = s.Heroes[0];
        int m = (int)h.SkillLevel("HERO_SKILL_WAR_MACHINES");
        foreach (var id in new[] { "WAR_MACHINE_BALLISTA", "WAR_MACHINE_FIRST_AID_TENT" })
        {
            var wm = f.Db.WarMachines[id];
            if (wm.MinDamageFactor.Length == 0) continue;
            int mult = id == "WAR_MACHINE_BALLISTA" ? h.Attack + h.Knowledge : 1;
            var u = BattleSetup.AddWarMachine(f.Db, s, 0, id);
            Assert.Equal((int)wm.MinDamageFactor[Math.Min(m, wm.MinDamageFactor.Length - 1)] * mult, u.BaseMinDamage);
            Assert.Equal((int)wm.MaxDamageFactor[Math.Min(m, wm.MaxDamageFactor.Length - 1)] * mult, u.BaseMaxDamage);
        }
    }

    // exe 00af1380: the battle's ground type decides; roads (TT 6..8), TT_NONE and small water are Necropolis ground,
    // big water (0xb) nobody's, taiga / wasteland Stronghold's.
    [Theory]
    [InlineData(6, "CREATURE_SKELETON", 1)]
    [InlineData(8, "CREATURE_SKELETON", 1)]
    [InlineData(8, "CREATURE_GOBLIN", 0)]
    [InlineData(0xd, "CREATURE_GOBLIN", 1)]
    [InlineData(1, "CREATURE_FOOTMAN", 1)]
    [InlineData(0xc, "CREATURE_DEFENDER", 1)]
    public void NativeTerrainFollowsTheGroundType(int ground, string creature, int bonus)
    {
        var s = Make(creature, "CREATURE_IMP", ground: new ArenaGround(ground, 0));
        var b = new Battle(f.Db, s);
        Assert.Equal((int?)ground, s.GroundType);
        var u = s.Units.First(x => x.CreatureId == creature);
        Assert.Equal(s.Arena == null ? 0 : bonus, b.NativeTerrainBonus(u));
    }
}
