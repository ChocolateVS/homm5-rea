using System.IO.Compression;
using H5.Combat.AI;

namespace H5.Combat.Tests;

/// <summary>Combat replays (docs/REPLAYS.md "Combat replays"): the screen's event stream recorded, saved, loaded and
/// played back on the replay clock without the rules.</summary>
[Collection("game")]
public class CombatReplayTests(GameDataFixture f)
{
    /// <summary>The original AI on both sides; each command's events are one action of 700 ms, 50 ms apart (as the
    /// screen would report them); after command <paramref name="poke"/> a change made outside a command (as a script's).</summary>
    (CombatReplay Replay, string EndHash, List<BattleEvent> Events) Record(int a, int b, ulong seed, int poke = -1)
    {
        var battle = new Battle(f.Db, BattleSetup.CreateDuel(f.Db, a, b, seed));
        battle.State.AiControlled = new[] { true, true };
        var opening = battle.Begin();
        var rec = new CombatReplayRecorder(battle.State, opening);
        var ai = new OriginalBattleAI();
        var events = new List<BattleEvent>();
        uint t = CombatReplay.StartMark + 2000;
        for (int i = 0; i < 3000 && battle.State.Phase != BattlePhase.Finished; i++)
        {
            if (i == poke)
                foreach (var u in battle.State.Units.Where(u => u.Alive && !u.IsWarMachine && u.Count > 1).Take(1)) u.Count--;
            int side = battle.State.Phase == BattlePhase.Tactics ? (battle.State.TacticsDone[0] ? 1 : 0) : battle.SideToAct ?? 0;
            var r = battle.Apply(ai.Decide(battle, side));
            if (!r.Ok) r = battle.Apply(new SurrenderCmd { Side = side });
            Assert.True(r.Ok, r.Error);
            events.AddRange(r.Events);
            rec.BeginAction(r.Events, battle.State, t);
            t += 700;
            rec.EndAction(t);
            t += 50;
        }
        Assert.Equal(BattlePhase.Finished, battle.State.Phase);
        var replay = rec.Snapshot(battle.State, t);
        replay.Name = "A vs B";
        return (replay, battle.State.ComputeHash(), events);
    }

    [Fact]
    public void Saved_replay_plays_back_on_its_clock_to_the_same_end_and_events()
    {
        var (replay, end, events) = Record(0, 3, 42);
        var bytes = replay.ToBytes();
        Assert.True(bytes.Length < 4 << 20, $"{bytes.Length} bytes");
        var loaded = CombatReplay.FromBytes(bytes);
        Assert.Equal("A vs B", loaded.Name);
        Assert.Equal(replay.Steps.Count, CombatReplay.FromBytes(bytes, headerOnly: true).StepCount);
        var player = new CombatReplayPlayer(f.Db, loaded) { Paused = false };
        var played = new List<BattleEvent>();
        int frames = 0;
        while (!player.AtEnd && frames++ < 1_000_000)
        {
            player.Advance(16);
            while (player.Due) played.AddRange(player.Next()!);
        }
        Assert.True(player.AtEnd);
        Assert.Equal(end, player.Battle.State.ComputeHash());
        Assert.Equal(BattlePhase.Finished, player.Battle.State.Phase);
        Assert.Equal(MessageJson.Serialize(events), MessageJson.Serialize(played));
        // 700 ms actions: the marks are the previous action's end (00c57420), 16 ms frames reach them in time.
        Assert.Equal(CombatReplay.StartMark + 800, loaded.Steps[0].Mark);
        Assert.Equal(loaded.Steps[0].Mark + 700, loaded.Steps[1].Mark);
        Assert.InRange(frames, (int)((player.LastMark - CombatReplay.StartMark) / 16), (int)((player.LastMark - CombatReplay.StartMark) / 16) + 2);
    }

    [Fact]
    public void BeginAction_marks_a_short_action_800_ms_on()
    {
        var battle = new Battle(f.Db, BattleSetup.CreateDuel(f.Db, 0, 3, 1));
        var rec = new CombatReplayRecorder(battle.State, battle.Begin());
        rec.BeginAction(Array.Empty<BattleEvent>(), battle.State, 20000);
        rec.EndAction(20200);       // 200 ms long: the next mark is within 300 ms of this one
        rec.BeginAction(Array.Empty<BattleEvent>(), battle.State, 30000);
        rec.EndAction(31000);
        rec.BeginAction(Array.Empty<BattleEvent>(), battle.State, 40000);
        var m = rec.Replay.Steps.Select(s => s.Mark).ToArray();
        Assert.Equal(new uint[] { 10800, 10800 + 200 + 800, 10800 + 200 + 800 + 1000 }, m);
    }

    [Fact]
    public void A_replay_plays_whatever_the_rules_say_now_and_seeks_any_step()
    {
        var (replay, end, _) = Record(2, 5, 7, poke: 4);
        // The rules no longer agree with the recording (here: a start every command of which is now illegal).
        var start = BattleState.Deserialize(replay.Start);
        foreach (var u in start.Units) u.Count = 0;
        replay.Start = start.Serialize();
        var player = new CombatReplayPlayer(f.Db, CombatReplay.FromBytes(replay.ToBytes())) { Paused = false };
        while (player.Next() != null) { }
        player.Advance(150);
        Assert.True(player.AtEnd);
        Assert.Equal(end, player.Battle.State.ComputeHash());
        foreach (int at in new[] { player.Count / 2, 1, 5, player.Count })
        {
            player.Seek(at);
            Assert.Equal(at, player.Position);
            Assert.Equal(replay.Steps[at - 1].Hash, player.Battle.State.ComputeHash());
            Assert.Equal(at < player.Count ? replay.Steps[at].Mark : player.LastMark + 1, player.Clock);
        }
        player.Seek(0);
        Assert.Equal(start.ComputeHash(), player.Battle.State.ComputeHash());
    }

    [Fact]
    public void A_version_1_file_lists_but_does_not_play()
    {
        using var ms = new MemoryStream();
        ms.Write("H5CR"u8);
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            gz.Write("{\"Version\":1,\"Name\":\"old\",\"Players\":[\"a\",\"b\"],\"Start\":\"{}\",\"Steps\":[{\"Cmd\":\"{}\",\"Hash\":\"x\"}]}"u8);
        var old = CombatReplay.FromBytes(ms.ToArray());
        Assert.Equal("old", old.Name);
        Assert.False(old.Playable);
        Assert.Throws<InvalidDataException>(() => new CombatReplayPlayer(f.Db, old));
    }

    [Fact]
    public void A_foreign_file_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => CombatReplay.FromBytes(new byte[] { 1, 2, 3, 4, 5 }));
    }
}
