using H5.Adventure.Engine;
using Xunit;

namespace H5.Adventure.Tests;

/// <summary>The bot's stepped turn (the client's autoplay) plays the same game as the whole turn (the headless sweeps).</summary>
[Collection("adv")]
public class AutoPlayStepsTests(Fixture f)
{
    [Fact]
    public void SteppedTurnsPlayTheSameGameAsWholeTurns()
    {
        string Play(bool stepped)
        {
            var g = f.NewGame("A2M1", seed: 11, humans: 1);
            var bot = new SimpleAdventureBot();
            var ai = new AI.OriginalAdventureAI();
            for (int turns = 0; g.S.Day <= 4 && !g.S.Finished && turns < 64; turns++)
            {
                ulong seed = 500UL + (ulong)g.S.Day;
                if (!g.Current.Human) ai.PlayTurn(g, seed);
                else if (stepped) foreach (var _ in bot.PlayTurnSteps(g, seed, leaveBattles: false)) { }
                else bot.PlayTurn(g, seed);
            }
            Assert.True(g.S.Day > 4);
            return g.S.ComputeHash();
        }
        Assert.Equal(Play(false), Play(true));
    }
}
