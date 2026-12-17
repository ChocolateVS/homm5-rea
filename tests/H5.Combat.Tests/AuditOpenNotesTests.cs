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
}
