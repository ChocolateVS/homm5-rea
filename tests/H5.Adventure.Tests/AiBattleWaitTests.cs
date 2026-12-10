using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// A computer player's fight with a human side is the game's to settle (exe 00432d30: interactive for the human, or his
/// quick combat 008545b0): the stepped computer turn waits for it (<see cref="OriginalAdventureAI.LeaveBattle"/>).
/// </summary>
[Collection("adv")]
public class AiBattleWaitTests(Fixture f)
{
    static (Engine.Adventure g, HeroState mine, HeroState other) Game(Fixture f)
    {
        var g = f.NewGame("A2M11");
        var mine = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var other = g.S.Heroes.First(x => x.Alive && x.Owner >= 0 && x.Owner != mine.Owner);
        foreach (var p in g.S.Players) p.Human = p.Index == mine.Owner;
        // The computer player's turn, with its attack on the human's hero pending.
        for (int guard = 0; guard < 16 && g.Current.Index != other.Owner; guard++)
        {
            if (g.Current.Human) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
            else new OriginalAdventureAI().PlayTurn(g, 5);
        }
        Assert.Equal(other.Owner, g.Current.Index);
        Assert.True(mine.Alive && other.Alive);
        g.ScriptStartBattle(other, mine.Id, -1, mine.Pos, mine.Army.Live().Select(s => s.Snapshot()).ToList(), false);
        Assert.NotNull(g.S.Battle);
        return (g, mine, other);
    }

    [Fact]
    public void TheSteppedTurnWaitsUntilTheGameSettledTheBattle()
    {
        var (g, _, _) = Game(f);
        int asked = 0;
        var ai = new OriginalAdventureAI { LeaveBattle = x => { asked++; return QuickCombat.HumanSides(x).Any(h => h); } };
        var turn = ai.BeginTurn(g, 7);
        Assert.False(turn.Pump(double.PositiveInfinity));
        Assert.True(turn.WaitingBattle);
        Assert.NotNull(g.S.Battle);
        Assert.Equal(1, asked);
        // Still waiting on the next calls; they end at once.
        Assert.False(turn.Pump(double.PositiveInfinity));
        Assert.True(turn.WaitingBattle);
        Assert.Equal(1, asked);
        // The game settles it (the combat screen's result or the quick combat's); the turn goes on to its end.
        Assert.True(g.Apply(QuickCombat.Resolve(g, 11)).Ok);
        Assert.Null(g.S.Battle);
        for (int guard = 0; guard < 100000 && !turn.Pump(double.PositiveInfinity); guard++) Assert.False(turn.WaitingBattle && g.S.Battle == null);
        Assert.True(turn.Done);
        Assert.False(turn.WaitingBattle);
    }

    [Fact]
    public void WithoutTheHookAndInAWholeTurnTheComputerResolvesItItself()
    {
        var (g, _, _) = Game(f);
        var turn = new OriginalAdventureAI().BeginTurn(g, 7);
        while (!turn.Pump(double.PositiveInfinity)) Assert.False(turn.WaitingBattle);
        Assert.Null(g.S.Battle);

        var (g2, _, _) = Game(f);
        var ai = new OriginalAdventureAI { LeaveBattle = _ => true };
        ai.PlayTurn(g2, 7);   // nothing can settle a battle inside a whole turn
        Assert.Null(g2.S.Battle);
        Assert.NotNull(ai.LeaveBattle);
    }

    [Fact]
    public void TheQuickCombatStepsHandOverTheFoughtBattleBeforeItsResult()
    {
        var (g, _, _) = Game(f);
        H5.Combat.Battle? fought = null;
        ResolveBattleCmd? cmd = null;
        int commands = 0;
        foreach (bool command in QuickCombat.ResolveSteps(g, 11, null, c => { Assert.NotNull(fought); cmd = c; }, b => fought = b))
            if (command) commands++;
        Assert.NotNull(cmd);
        Assert.True(commands > 0);
        Assert.Equal(H5.Combat.BattlePhase.Finished, fought!.State.Phase);
        Assert.Equal(fought.State.Winner ?? 1, cmd!.WinnerSide);
        // The same battle as the one-call form.
        var (g2, _, _) = Game(f);
        var whole = QuickCombat.Resolve(g2, 11);
        Assert.Equal(whole.WinnerSide, cmd.WinnerSide);
        Assert.Equal(whole.EndReason, cmd.EndReason);
    }
}
