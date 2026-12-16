using H5.Adventure.Engine;
using H5.Adventure.Replay;
using Xunit;

namespace H5.Adventure.Tests;

/// <summary>The whole-game replay (docs/REPLAYS.md): a recorded game plays back to the same state.</summary>
[Collection("adv")]
public class GameReplayTests(Fixture f)
{
    /// <summary>
    /// A game of the bot (the human side) and the original AI, battles included, recorded from its start: played once for
    /// the class (the same seeds give the same game; each test reads it through its own copy, <see cref="GameReplay.FromBytes"/>).
    /// </summary>
    (GameReplay Replay, string Hash) Record() => Recorded.GetValue(f, fx => new(() => Play(fx))).Value;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Fixture, Lazy<(GameReplay, string)>> Recorded = new();

    static (GameReplay Replay, string Hash) Play(Fixture f)
    {
        var g = f.NewGame("A2M1", seed: 23, humans: 1);
        var rec = GameReplayRecorder.Start(g, "A2M1");
        var bot = new SimpleAdventureBot();
        var ai = new AI.OriginalAdventureAI();
        for (int turns = 0; g.S.Day <= 6 && !g.S.Finished && turns < 96; turns++)
        {
            ulong seed = 900UL + (ulong)g.S.Day;
            if (!g.Current.Human) ai.PlayTurn(g, seed);
            else bot.PlayTurn(g, seed);
        }
        return (rec.Replay, g.S.ComputeHash());
    }

    [Fact]
    public void ARecordedGamePlaysBackToTheSameState()
    {
        var (replay, hash) = Record();
        Assert.Contains(replay.Commands, e => e.Command.Contains("\"resolve_battle\""));
        Assert.Contains(replay.Commands, e => e.Command.Contains("\"end_turn\""));
        // Through the file: GUID record, snapshot record, one record per command.
        var back = GameReplay.FromBytes(replay.ToBytes());
        Assert.Equal(replay.Id, back.Id);
        Assert.Equal(replay.Commands, back.Commands);
        var p = new GameReplayPlayer(back, f.Db, f.Map(back.Map));
        Assert.Equal(GameReplayPlayer.Status.Finished, p.Run());
        Assert.Equal(replay.Commands.Count, p.Position);
        Assert.Equal(hash, p.Game.S.ComputeHash());
        Assert.Equal(GameReplayPlayer.FinishedMessage, p.Message);
    }

    [Fact]
    public void PlaybackStopsWhereTheGameLeavesTheReplay()
    {
        var (replay, _) = Record();
        var data = GameReplay.FromBytes(replay.ToBytes());
        int at = data.Commands.Count / 2;
        data.Commands[at] = data.Commands[at] with { Hash = "0" };
        var p = new GameReplayPlayer(data, f.Db, f.Map(data.Map));
        Assert.Equal(GameReplayPlayer.Status.Diverged, p.Run());
        Assert.Equal(at + 1, p.Position);
        Assert.Equal(GameReplayPlayer.DivergedMessage, p.Message);
    }

    [Fact]
    public void AFileCutShortKeepsItsWholeRecords()
    {
        var (replay, _) = Record();
        var bytes = replay.ToBytes();
        var cut = GameReplay.FromBytes(bytes[..^3]);
        Assert.Equal(replay.Commands.Count - 1, cut.Commands.Count);
    }
}
