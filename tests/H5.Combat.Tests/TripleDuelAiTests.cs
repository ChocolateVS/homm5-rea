using H5.Core.Data;
using H5.Combat.AI;

namespace H5.Combat.Tests;

/// <summary>
/// The combat AI in a triple duel (docs/rules/AUDIT_AI.md "Triple duel army switch"). In H5_Game.exe 3.1 the switch
/// command CSetCurDuelArmy (vtable 00e708e4, constructor 00a77920) is built only by the in-battle switcher
/// CTripleHeroesRotator (0057f110 / 0057ef80, the player's input) and by the combat step's forced switch 00af23f0; the
/// accept CAcceptCurDuelArmy (00a779c0) only by the switcher (0057ef80 / 0057f050) and the time-pressing timer 00af4ad0.
/// NWorld::CCombatAI builds neither, so a computer side never switches by choice: its army changes only when it is beaten.
/// </summary>
[Collection("game")]
public class TripleDuelAiTests(GameDataFixture f)
{
    sealed class Counting(IBattleAI inner) : IBattleAI
    {
        public int Switches;
        public BattleCommand Decide(Battle b, int side)
        {
            var c = inner.Decide(b, side);
            if (c is SetDuelArmyCmd or AcceptDuelArmyCmd) Switches++;
            return c;
        }
    }

    [Fact]
    public void The_original_AI_switches_armies_only_when_one_is_beaten()
    {
        HeroInstance H(int i) => f.Db.DuelPresets[i % f.Db.DuelPresets.Count].Hero;
        var s = TripleDuelSetup.Create(f.Db, new[] { H(0), H(1), H(2) }, new[] { H(3), H(4), H(5) }, 11);
        s.AiControlled[0] = s.AiControlled[1] = true;
        var b = new Battle(f.Db, s);
        var a0 = new Counting(BattleAiRegistry.Create(BattleAiRegistry.Original));
        var a1 = new Counting(BattleAiRegistry.Create(BattleAiRegistry.Original));
        var log = BattleRunner.RunToEnd(b, a0, a1);

        Assert.Equal(BattlePhase.Finished, s.Phase);
        Assert.Equal(0, a0.Switches + a1.Switches);
        var changes = log.OfType<DuelArmyChanged>().ToList();
        Assert.NotEmpty(changes);
        // Every switch is the forced one: the side's army before it was beaten.
        int loser = 1 - s.Winner!.Value;
        Assert.Contains(changes, c => c.Side == loser);
        Assert.DoesNotContain(Enumerable.Range(0, 3), i => b.DuelArmyAlive(loser, i));
    }

    /// <summary>
    /// CDuelArmy vf 0 (00862ef0) reads the army's capture list (+0x24, 00863640): a stack that joined the side later does
    /// not keep the army on the field alive once its captured creatures are dead.
    /// </summary>
    [Fact]
    public void A_stack_added_after_the_capture_does_not_keep_the_current_army_alive()
    {
        HeroInstance H(int i) => f.Db.DuelPresets[i % f.Db.DuelPresets.Count].Hero;
        var s = TripleDuelSetup.Create(f.Db, new[] { H(0), H(1), H(2) }, new[] { H(3), H(4), H(5) }, 3);
        var b = new Battle(f.Db, s);
        b.Begin();
        Assert.True(b.DuelArmyAlive(0, 0));
        var creature = s.Units.First(u => u.Side == 0 && u.Kind == UnitKind.Creature).CreatureId;
        foreach (var u in s.Units.Where(u => u.Side == 0 && u.Kind == UnitKind.Creature).ToList()) u.Count = 0;
        var late = BattleSetup.AddCreature(f.Db, s, 0, creature, 5, new Cell(1, 1), summoned: true);
        Assert.True(late.Count > 0);
        Assert.False(b.DuelArmyAlive(0, 0));
        Assert.True(b.DuelArmyAlive(0, 1));
    }

    // 00862ef0 needs unit vf 0x58 (008ae200, +0xd8) false; the Phantom copy is built with that flag set
    // (008609b0 → 00c56750 → 008ab890), so a captured copy never keeps the army alive.
    [Fact]
    public void A_captured_Phantom_copy_does_not_keep_the_army_alive()
    {
        HeroInstance H(int i) => f.Db.DuelPresets[i % f.Db.DuelPresets.Count].Hero;
        var s = TripleDuelSetup.Create(f.Db, new[] { H(0), H(1), H(2) }, new[] { H(3), H(4), H(5) }, 3);
        var b = new Battle(f.Db, s);
        b.Begin();
        var mine = s.Units.Where(u => u.Side == 0 && u.Kind == UnitKind.Creature).ToList();
        foreach (var u in mine.Skip(1)) u.Count = 0;
        Assert.True(b.DuelArmyAlive(0, 0));
        mine[0].IsClone = mine[0].CopyFlag = true;
        Assert.False(b.DuelArmyAlive(0, 0));
    }
}
