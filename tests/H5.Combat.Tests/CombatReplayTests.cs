using H5.Combat.AI;

namespace H5.Combat.Tests;

/// <summary>Combat replays (docs/REPLAYS.md "Combat replays"): record a battle, save, load, play back to the same end.</summary>
[Collection("game")]
public class CombatReplayTests(GameDataFixture f)
{
    /// <summary>The original AI on both sides; after command <paramref name="poke"/> a change made outside a command (as a script's).</summary>
    (CombatReplay Replay, string EndHash, List<BattleEvent> Events) Record(int a, int b, ulong seed, int poke = -1)
    {
        var battle = new Battle(f.Db, BattleSetup.CreateDuel(f.Db, a, b, seed));
        battle.State.AiControlled = new[] { true, true };
        var opening = battle.Begin();
        var rec = new CombatReplayRecorder(battle, opening);
        var ai = new OriginalBattleAI();
        var events = new List<BattleEvent>();
        for (int i = 0; i < 3000 && battle.State.Phase != BattlePhase.Finished; i++)
        {
            if (i == poke)
                foreach (var u in battle.State.Units.Where(u => u.Alive && !u.IsWarMachine && u.Count > 1).Take(1)) u.Count--;
            int side = battle.State.Phase == BattlePhase.Tactics ? (battle.State.TacticsDone[0] ? 1 : 0) : battle.SideToAct ?? 0;
            var r = battle.Apply(ai.Decide(battle, side));
            if (!r.Ok) r = battle.Apply(new SurrenderCmd { Side = side });
            Assert.True(r.Ok, r.Error);
            events.AddRange(r.Events);
        }
        Assert.Equal(BattlePhase.Finished, battle.State.Phase);
        var replay = rec.Snapshot(battle);
        replay.Name = "A vs B";
        return (replay, battle.State.ComputeHash(), events);
    }

    [Fact]
    public void Saved_replay_plays_back_to_the_same_end_and_events()
    {
        var (replay, end, events) = Record(0, 3, 42);
        var loaded = CombatReplay.FromBytes(replay.ToBytes());
        Assert.Equal("A vs B", loaded.Name);
        var player = new CombatReplayPlayer(f.Db, loaded);
        var played = new List<BattleEvent>();
        while (player.Next() is { } step) played.AddRange(step.Events);
        Assert.Null(player.Divergence);
        Assert.True(player.AtEnd);
        Assert.Equal(end, player.Battle.State.ComputeHash());
        Assert.Equal(BattlePhase.Finished, player.Battle.State.Phase);
        Assert.Equal(MessageJson.Serialize(events), MessageJson.Serialize(played));
    }

    [Fact]
    public void Rewind_rebuilds_any_step_and_a_state_change_outside_commands_is_kept()
    {
        var (replay, end, _) = Record(2, 5, 7, poke: 4);
        Assert.Contains(replay.Steps, s => s.Cmd == null);
        var player = new CombatReplayPlayer(f.Db, CombatReplay.FromBytes(replay.ToBytes()));
        while (player.Next() != null) { }
        Assert.Null(player.Divergence);
        Assert.Equal(end, player.Battle.State.ComputeHash());
        foreach (int at in new[] { player.Count / 2, 1, 0, 5, player.Count })
        {
            player.Seek(at);
            Assert.Null(player.Divergence);
            Assert.Equal(at, player.Position);
            Assert.Equal(at == 0 ? replay.StartHash : replay.Steps[at - 1].Hash, player.Battle.State.ComputeHash());
        }
    }

    [Fact]
    public void A_changed_step_stops_the_playback()
    {
        var (replay, _, _) = Record(0, 3, 42);
        replay.Steps[3].Hash = "0000000000000000";
        var player = new CombatReplayPlayer(f.Db, replay);
        while (player.Next() != null) { }
        Assert.Equal(4, player.Position);
        Assert.NotNull(player.Divergence);
    }

    [Fact]
    public void File_names_take_the_first_free_id()
    {
        Assert.Equal("replay_1.sav", CombatReplay.FileName(CombatReplay.FirstFreeId(Array.Empty<string>())));
        Assert.Equal(2, CombatReplay.FirstFreeId(new[] { "replay_1.sav", "replay_3.sav", "save1.sav" }));
        Assert.Throws<InvalidDataException>(() => CombatReplay.FromBytes(new byte[] { 1, 2, 3, 4, 5 }));
    }
}
