using H5.Core.Data;
namespace H5.Combat.Tests;

/// <summary>Open notes of FIXED rows in docs/rules/AUDIT_COMBAT.md closed against H5_Game.exe (combat18).</summary>
[Collection("game")]
public class AuditOpenNotesTests(GameDataFixture f)
{
    // exe FUN_0085e550: |2·x + size − W| < 2·StoneRadius on both axes (the stack's arena point against the field centre,
    // CCombat vf 0x74 = 00af1680). On the 12×10 field that is the central 4×4; on an odd field it is 3 cells wide.
    [Fact]
    public void ArmageddonStonesFallAroundTheFieldCentre()
    {
        var b = f.Duel("CREATURE_PEASANT", 10, "CREATURE_GRIFFIN", 10);
        var p = b.State.Units[0]; var g = b.State.Units[1];
        Assert.Equal(2, g.Size);
        bool At(Unit u, int x, int y) { u.Pos = new Cell(x, y); return b.ArmageddonStoneHits(u); }
        Assert.True(At(p, 4, 3)); Assert.True(At(p, 7, 6));
        Assert.False(At(p, 3, 3)); Assert.False(At(p, 8, 6)); Assert.False(At(p, 4, 7)); Assert.False(At(p, 5, 2));
        Assert.True(At(g, 4, 3)); Assert.True(At(g, 6, 5));
        Assert.False(At(g, 7, 5)); Assert.False(At(g, 3, 4));
        b.State.Width = 7; b.State.Height = 7;
        Assert.True(At(p, 2, 2)); Assert.True(At(p, 4, 4));
        Assert.False(At(p, 1, 3)); Assert.False(At(p, 3, 5));   // the engine's W/2 − 2 square took column 1
    }

    // exe 0085f330: FUN_00af4450 lists the attacker's army then the defender's; FUN_00a6afd0(0) skips placement state 1;
    // the empowered record (id 0xe8 ≠ 10) also needs vf 0x6c — creature stacks, no war machines.
    [Fact]
    public void ArmageddonVictimsAreBothArmiesOnTheField()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10), new ArmySlot("CREATURE_ARCHER", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
            1, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, s);
        var late = s.Units.Single(u => u.CreatureId == "CREATURE_ARCHER");
        s.Units.Remove(late); s.Units.Add(late);   // a side-0 stack after the defender's in our list (a summon)
        var first = s.Units.First(u => u.Side == 0); var def = s.Units.Single(u => u.Side == 1);
        Assert.Equal([first.Id, late.Id, def.Id], b.ArmageddonVictims(true).Select(u => u.Id).ToArray());
        late.OffField = true;
        Assert.DoesNotContain(late, b.ArmageddonVictims(true));
        late.OffField = false;
        late.Kind = UnitKind.WarMachine;
        Assert.Contains(late, b.ArmageddonVictims(true));
        Assert.DoesNotContain(late, b.ArmageddonVictims(false));
    }

    // exe FUN_00a62030 → FUN_00a5c420 → FUN_00b3e720: the line keeps FUN_00af4450's order (attacker's army, then the
    // defender's), the main target at its own place — not first as the engine had it.
    [Fact]
    public void MagicAttackVictimsKeepTheArmyOrder()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_MAGI", 10), new ArmySlot("CREATURE_PEASANT", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10), new ArmySlot("CREATURE_ARCHER", 10) } },
            1, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, s);
        var mage = s.Units.Single(u => u.CreatureId == "CREATURE_MAGI");
        var ally = s.Units.Single(u => u.Side == 0 && u.CreatureId == "CREATURE_PEASANT");
        var behind = s.Units.Single(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT");
        var target = s.Units.Single(u => u.CreatureId == "CREATURE_ARCHER");
        mage.Pos = new Cell(1, 4); ally.Pos = new Cell(3, 4); target.Pos = new Cell(6, 4); behind.Pos = new Cell(9, 4);
        Assert.Equal([ally.Id, behind.Id, target.Id], b.MagicAttackTargets(mage, target).Select(x => x.U.Id).ToArray());
        ally.OffField = true;
        Assert.Equal([behind.Id, target.Id], b.MagicAttackTargets(mage, target).Select(x => x.U.Id).ToArray());
    }

    // exe FUN_008a3ef0 (unit vf 0x1d0, called by 00a673c0 with no target): Absolute Protection is the ENEMY army's hero
    // (vf 0x10 → vf 0xc), not the struck stack's — one roll for a Scatter Shot whatever it hits.
    [Fact]
    public void LuckRollTakesAbsoluteProtectionFromTheEnemyHero()
    {
        var b = f.Duel("CREATURE_ARCHER", 10, "CREATURE_PEASANT", 10);
        var a = b.State.Units[0];
        b.State.SideBonuses[0].Luck = 5;
        b.State.Heroes[0].Perks.Add("HERO_SKILL_ABSOLUTE_PROTECTION");   // the striker's own hero: no effect
        Assert.Contains(Enumerable.Range(0, 40).Select(_ => b.RollLuck(a)), m => m > 1);
        b.State.Heroes[0].Perks.Clear();
        b.State.Heroes[1].Perks.Add("HERO_SKILL_ABSOLUTE_PROTECTION");
        Assert.DoesNotContain(Enumerable.Range(0, 40).Select(_ => b.RollLuck(a)), m => m > 1);
    }

    // exe FUN_00983790 (00983ee3..00983f01): Bond of Light copies only a cast whose own record is aimed (+0xcc) and not an
    // area attack (+0xcd) — the Mass versions (not aimed) land the base effect but are never copied.
    [Fact]
    public void BondOfLightSkipsTheMassVersions()
    {
        var b = f.Duel("CREATURE_PEASANT", 10, "CREATURE_PEASANT", 10, 1, new Cell(1, 1), new Cell(10, 8));
        var unicorn = BattleSetup.AddCreature(b.Db, b.State, 0, "CREATURE_WHITE_UNICORN", 5, new Cell(1, 5), summoned: false);
        b.Begin();
        var t = b.State.Units[0];
        Effect Bless() => new() { Id = "SPELL_BLESS", Positive = true, Remaining = 3, School = "MAGIC_SCHOOL_LIGHT", SpellLevel = 1, Mastery = Mastery.Expert };
        b.CastSpellId = "SPELL_MASS_BLESS";
        b.AddEffect(t, Bless());
        Assert.False(unicorn.HasEffect("SPELL_BLESS"));
        b.CastSpellId = "SPELL_BLESS";
        b.AddEffect(t, Bless());
        Assert.True(unicorn.HasEffect("SPELL_BLESS"));
    }

    // exe FUN_00bbc310 → FUN_00bbcec0: the hive's candidates are the opposing army's units that the cast test FUN_00982010
    // accepts for Wasp Swarm — invisibility, and protection 100 from the immunity table (Anti-Magic, the undead …).
    [Fact]
    public void HiveTakesTheCastTestsCandidates()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_PEASANT", 10, 1, new Cell(1, 1), new Cell(10, 1));
        var shielded = BattleSetup.AddCreature(b.Db, b.State, 1, "CREATURE_ARCHER", 5, new Cell(10, 3), summoned: false);
        var hidden = BattleSetup.AddCreature(b.Db, b.State, 1, "CREATURE_PEASANT", 5, new Cell(10, 5), summoned: false);
        var undead = BattleSetup.AddCreature(b.Db, b.State, 1, "CREATURE_SKELETON", 5, new Cell(10, 7), summoned: false);
        b.Begin();
        var hive = b.State.Units[0]; var peasant = b.State.Units[1];
        var wasp = f.Db.Spell("SPELL_WASP_SWARM")!;
        b.AddEffect(shielded, new Effect { Id = "SPELL_ANTI_MAGIC", Positive = true, Remaining = 3, Value = 5 });
        b.AddEffect(hidden, new Effect { Id = H5.Combat.Fx.Invisible, Positive = true, Remaining = 3 });
        Assert.Equal([peasant.Id], b.HiveCandidates(hive, wasp, Mastery.Expert).Select(u => u.Id).ToArray());
        Assert.DoesNotContain(undead, b.HiveCandidates(hive, wasp, Mastery.Expert));
    }
}
