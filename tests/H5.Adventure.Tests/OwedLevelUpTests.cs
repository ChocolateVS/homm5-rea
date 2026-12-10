using H5.Adventure.Engine;

namespace H5.Adventure.Tests;

/// <summary>
/// A level gained outside the owner's turn (the hero wins a defence in another player's turn, a gift): the engine takes
/// no command of the owner then, so the choice is owed until his turn, and it holds his heroes' moves and his end of
/// turn. The client must open the box for it by itself (AdventureScreen.OwedLevelUp): the offer's event was played in
/// the other player's turn.
/// </summary>
[Collection("adv")]
public class OwedLevelUpTests(Fixture f)
{
    [Fact]
    public void ALevelGainedInAnotherPlayersTurnIsOwedUntilTheOwnersTurn()
    {
        var g = f.NewGame();
        int mover = g.Current.Index;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner >= 0 && x.Owner != mover);
        g.GainExperience(h, g.Core.Experience.For(h.Level + 1) - h.Experience, modifiersApplied: true);
        Assert.Single(h.PendingLevelUps);

        // Not the mover's hero: his answer is refused, the offer stays.
        var refused = g.Apply(new ChooseLevelUpCmd(h.Id, 0) { Player = mover });
        Assert.False(refused.Ok);
        Assert.Single(h.PendingLevelUps);

        // The owner's turn: nothing ends it before the choice.
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == h.Owner);
        var end = g.Apply(new EndTurnCmd { Player = h.Owner });
        Assert.False(end.Ok);
        Assert.Contains("pending level-up", end.Error);
        int level = h.Level;
        Assert.True(g.Apply(new ChooseLevelUpCmd(h.Id, 0) { Player = h.Owner }).Ok);
        Assert.Empty(h.PendingLevelUps);
        Assert.Equal(level + 1, h.Level);
    }
}
