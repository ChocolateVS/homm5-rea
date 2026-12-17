using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>ABILITY_HOWL traced against H5_Game.exe (docs/rules/audit/combat_sweep_19b.md).</summary>
[Collection("game")]
public class AuditHowlTests(GameDataFixture f)
{
    static ApplyResult Attack(Battle b, Unit u, Unit t)
    {
        b.State.Active = u.Id;
        var r = b.Apply(new AttackCmd(u.Id, t.Id) { Side = u.Side });
        Assert.True(r.Ok, r.Error);
        return r;
    }

    // exe FUN_00a5cbc0 from the attack routine FUN_00a65260 @ 00a65653: on the wolves' attack, one charge (Wolf
    // SpellPoints1 = 1), a stack of the same creature with the wolves' count (vbase vf 0x1c(t) = 008a42c0, the count
    // history 008acdd0) at the free cell nearest to the target (FUN_00c558b0 → FUN_00b3e1e0), no charge of its own,
    // ATB = battle RNG [0, HowlMaxATBValueAtStart] (FUN_00a2d6a0). Not an activated ability.
    [Fact]
    public void HowlSummonsTheWolvesCountNextToTheTargetOnTheAttack()
    {
        var b = f.Duel("CREATURE_WOLF", 10, "CREATURE_PEASANT", 200, 1, new Cell(5, 5), new Cell(6, 5));
        b.Begin();
        var wolves = b.State.Units[0]; var peasants = b.State.Units[1];
        Assert.DoesNotContain(b.UnitAbilities(wolves), a => a.Id == Ab.Howl);
        var r = Attack(b, wolves, peasants);
        var s = Assert.Single(r.Events.OfType<UnitSummoned>(), e => e.By == Ab.Howl);
        Assert.Equal(("CREATURE_WOLF", 10, wolves.Side), (s.CreatureId, s.Count, s.Side));
        var w = b.State.Unit(s.UnitId)!;
        Assert.False(w.CopyFlag);   // 00a5cd4b: FUN_00c56750's copy-flag argument 0
        int dx = w.Pos.X - peasants.Pos.X, dy = w.Pos.Y - peasants.Pos.Y;
        Assert.Equal(1, dx * dx + dy * dy);
        Assert.InRange(r.Events.OfType<AtbChanged>().First(e => e.Actor == w.Id).Atb, 0, f.Db.Stats.Get("combat/Creatures/Neutral/HowlMaxATBValueAtStart", 0.5));

        // the charge is spent; the new stack has none
        r = Attack(b, wolves, peasants);
        Assert.DoesNotContain(r.Events.OfType<UnitSummoned>(), e => e.By == Ab.Howl);
        r = Attack(b, w, peasants);
        Assert.DoesNotContain(r.Events.OfType<UnitSummoned>(), e => e.By == Ab.Howl);
    }

    // FUN_00c558b0 flag 0 (00c558cb..00c5595d), called from 00a5cc90 with ECX = the wolves, EDX = their size (vf 0x44)
    // and the TARGET's vf 0x40 cell: FUN_00a744f0 builds the wolves'-size footprint at that anchor and every unit on it
    // loses Invisibility (vf 0x270(0x13d, t, 0)) before the placement search. A berserk wolf may attack its own
    // invisible stack (the only target that can stand there invisible): it becomes visible.
    [Fact]
    public void HowlTakesInvisibilityFromTheUnitsOnTheTargetFootprint()
    {
        var st = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_WOLF", 10), new ArmySlot("CREATURE_PEASANT", 20) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 30) } },
            1, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, st);
        var wolves = st.Units.First(u => u.CreatureId == "CREATURE_WOLF");
        var friend = st.Units.First(u => u.Side == 0 && u != wolves);
        st.Units.First(u => u.Side == 1).Pos = new Cell(12, 9);
        wolves.Pos = new Cell(1, 5); friend.Pos = new Cell(2, 5);
        b.Begin();
        b.AddEffect(wolves, new Effect { Id = "SPELL_BERSERK", Remaining = 3, SourceSide = 1 });
        b.AddEffect(friend, new Effect { Id = Fx.Invisible, Remaining = 3, Positive = true, Dispellable = false });
        var r = Attack(b, wolves, friend);
        Assert.Contains(r.Events.OfType<EffectRemoved>(), e => e.UnitId == friend.Id && e.Effect == Fx.Invisible);
        Assert.Contains(r.Events.OfType<UnitSummoned>(), e => e.By == Ab.Howl);
    }
}
