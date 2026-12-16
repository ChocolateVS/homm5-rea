using System.Text.Json.Nodes;
using H5.Combat;
using H5.Core.Data;
using H5.Core.IO;
using H5.Duel;
using H5.Net;

namespace H5.Tests;

/// <summary>
/// The dynamic battle (combat turn speed, <see cref="DynamicBattle"/>): the exe's timed states (00af4860 / 00af4ad0 /
/// 00af2af0) run on the host's clock and their expiry reaches the replicas as a <see cref="TimeoutCmd"/>.
/// </summary>
public class DynamicBattleTests
{
    static readonly Lazy<GameDatabase> Db = new(() => GameDatabase.Load(PakFileSystem.OpenInstall(GameInstall.Locate())));

    static RoomPlayer P(int id, int preset) => new(id, $"p{id}", id, true, id == 0, new JsonObject { ["preset"] = preset });

    /// <summary>A started duel session on a fake clock; tactics are ended by both sides when the presets have them.</summary>
    static (DuelSession S, DuelReplica R, Func<long> Now, Action<long> Set) Start(int speed)
    {
        long now = 1000;
        var db = Db.Value;
        var s = new DuelSession(db, clock: () => now);
        var setups = s.Start(new[] { P(0, 0), P(1, 3) }, new JsonObject { ["turn_speed"] = speed }, 77);
        var r = new DuelReplica(db, new GameStarted(0, setups[0]));
        return (s, r, () => now, t => now = t);
    }

    static void Feed(DuelReplica r, SessionResult res)
    {
        var a = Assert.IsType<SessionResult.Accepted>(res);
        r.Apply(new GameUpdate(1, null, 0, a.Events, a.StateHash));
        Assert.False(r.Desynced);
    }

    [Fact]
    public void TurnTimeIsTheActorsTimeToCommandTimesTheSpeedCoefficientClampedAndInMilliseconds()
    {
        var db = Db.Value;
        var (s, _, _, _) = Start(1);
        var b = s.Battle;
        while (b.State.Phase == BattlePhase.Tactics) Assert.True(b.Apply(new EndTacticsCmd { Side = b.State.TacticsDone[0] ? 1 : 0 }).Ok);
        var coeffs = db.Stats.Array("combat/DynamicBattle_SpeedCoeffs");
        Assert.True(coeffs.Length >= 3);
        foreach (var u in b.State.Units.Where(u => u.Alive && !u.IsObject))
            for (int speed = 1; speed <= 4; speed++)
            {
                float t = u.IsWarMachine ? db.WarMachines[u.CreatureId].TimeToCommand : db.Creatures[u.CreatureId].TimeToCommand;
                Assert.True(t > 0);
                float c = (float)coeffs[Math.Min(coeffs.Length - 1, speed - 1)];
                int want = (int)Math.Round(Math.Clamp(t * c, 1f, 200f) * 1000f);
                Assert.Equal(want, DynamicBattle.LimitMs(b, new TimedKey(TimedState.Turn, u.Id, 1), speed));
            }
        double hero = db.Stats.Get("combat/DynamicBattle_HeroTimeToCommand");
        Assert.Equal((int)Math.Round(hero * coeffs[1] * 1000), DynamicBattle.LimitMs(b, new TimedKey(TimedState.Turn, Actor.Hero(0), 1), 2));
        // Tactics and the duel-army choice are not scaled (DynamicBattle_SpeedCoefAffectsTactics false in both data sets).
        Assert.False(db.Stats.Bool("combat/DynamicBattle_SpeedCoefAffectsTactics"));
        Assert.Equal((int)(db.Stats.Get("combat/DynamicBattle_TacticsTime") * 1000), DynamicBattle.LimitMs(b, new TimedKey(TimedState.Tactics, 1, 0), 1));
        Assert.Equal((int)(db.Stats.Get("combat/DynamicBattle_ChoosePresetTime") * 1000), DynamicBattle.LimitMs(b, new TimedKey(TimedState.DuelArmy, 0, 0), 3));
        Assert.Equal(TimedKey.None, DynamicBattle.Key(b, 0, false));
    }

    [Fact]
    public void AnExpiredTurnWaitsOnTheHostAndTheReplicaReplaysIt()
    {
        var (s, r, now, set) = Start(3);
        // End both placements if the presets give tactics (the host applies, the replica follows).
        while (s.Battle.State.Phase == BattlePhase.Tactics)
            Feed(r, s.Apply(s.Battle.State.TacticsDone[0] ? 1 : 0, JsonNode.Parse(MessageJson.Serialize((BattleCommand)new EndTacticsCmd()))!));
        var b = s.Battle;
        int actor = b.State.Active!.Value;
        int turn = b.State.TurnCounter;
        int limit = s.Timer!.FullMs;
        Assert.Equal(DynamicBattle.LimitMs(b, new TimedKey(TimedState.Turn, actor, turn), 3), limit);
        Assert.Equal(limit, r.Timer!.FullMs);

        Assert.Null(s.Tick(now() + limit - 1));
        set(now() + limit);
        var res = s.Tick(now());
        Assert.NotNull(res);
        Feed(r, res!);
        var a = (SessionResult.Accepted)res!;
        var cmd = Assert.IsType<TimeoutCmd>(MessageJson.DeserializeCommand(a.Events["command"]!.ToJsonString()));
        Assert.Equal((TimedState.Turn, actor, turn), (cmd.State, cmd.Who, cmd.Turn));
        Assert.Contains(MessageJson.DeserializeEvents(a.Events["events"]!.ToJsonString()), e => e is Waited w && w.Actor == actor);
        Assert.NotEqual(turn, b.State.TurnCounter);
        // The next turn has its own full time from the moment the timeout was applied.
        Assert.Equal(now() + s.Timer.FullMs, s.Timer.DeadlineMs);
        Assert.Null(s.Tick(now() + 1));
    }

    [Fact]
    public void PlayersCannotSendTimeoutsAndStaleOnesAreRefused()
    {
        var (s, _, _, _) = Start(2);
        var b = s.Battle;
        var key = DynamicBattle.Key(b, 2, false);
        var json = JsonNode.Parse(MessageJson.Serialize((BattleCommand)new TimeoutCmd(key.State, key.Who, key.Turn)))!;
        Assert.IsType<SessionResult.Rejected>(s.Apply(0, json));
        Assert.IsType<SessionResult.Rejected>(s.Apply(1, json));
        Assert.False(b.Apply(new TimeoutCmd(key.State, key.Who, key.Turn + 5)).Ok);
        Assert.False(b.Apply(new TimeoutCmd(TimedState.DuelArmy, 0, 0)).Ok);
    }

    [Fact]
    public void AnUntimedRoomNeverTimesOut()
    {
        var (s, r, now, _) = Start(0);
        Assert.Null(s.Timer);
        Assert.Null(r.Timer);
        Assert.Null(s.Tick(now() + 10_000_000));
        Assert.Null(s.NextDeadlineMs);
    }

    [Fact]
    public void TheServerIsToldWhenTheTimedStateRunsOut()
    {
        var (s, _, now, set) = Start(2);
        var t = Assert.IsType<DynamicBattleTimer>(s.Timer);
        Assert.NotEqual(TimedState.None, t.Key.State);
        Assert.Equal(now() + t.FullMs, s.NextDeadlineMs);
        set(now() + t.FullMs);
        Assert.NotNull(s.Tick(now()));
        Assert.NotNull(s.NextDeadlineMs);
        Assert.True(s.NextDeadlineMs > now());
    }
}
