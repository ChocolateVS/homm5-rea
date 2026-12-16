using System.Text.Json.Nodes;
using H5.Combat;
using H5.Core.Data;
using H5.Core.IO;
using H5.Duel;
using H5.Net;

namespace H5.Tests;

/// <summary>
/// The combat screen's readings of the dynamic battle (<see cref="DynamicBattleView"/>): CCombat vf 0x150 (00af2280) and
/// 00543970's fade messages, and the TurnTime count-down of the large ATB icon (00562650 / 00562670).
/// </summary>
public class DynamicBattleViewTests
{
    static readonly Lazy<GameDatabase> Db = new(() => GameDatabase.Load(PakFileSystem.OpenInstall(GameInstall.Locate())));

    static RoomPlayer P(int id, int preset) => new(id, $"p{id}", id, true, id == 0, new JsonObject { ["preset"] = preset });

    static Battle Duel()
    {
        var s = new DuelSession(Db.Value, clock: () => 0);
        s.Start(new[] { P(0, 0), P(1, 3) }, new JsonObject(), 77);
        return s.Battle;
    }

    [Fact]
    public void TacticsFadeStatesFollowTheExesPlacingSidesAndTimedRecord()
    {
        var b = Duel();
        var s = b.State;
        s.Phase = BattlePhase.Tactics;
        s.TacticsDone[0] = false;
        s.TacticsDone[1] = true;
        // Untimed: 3 for any side and for the placing side, 0 for the side that is done.
        Assert.Equal(3, DynamicBattleView.FadeState(b, null, null));
        Assert.Equal(3, DynamicBattleView.FadeState(b, null, 0));
        Assert.Equal(0, DynamicBattleView.FadeState(b, null, 1));
        // Timed: 4, but 0 while the record has no state.
        var timer = new DynamicBattleTimer(2, hotseat: true);
        Assert.Equal(0, DynamicBattleView.FadeState(b, timer, null));
        timer.Refresh(b, 0);
        Assert.Equal(TimedState.Tactics, timer.Key.State);
        Assert.Equal(4, DynamicBattleView.FadeState(b, timer, 0));
        // 00543970: own and enemy states; the hot-seat world shows only the any-side state as its own.
        Assert.Equal((0, 4), DynamicBattleView.FadePair(b, timer, viewSide: 1, hotseat: false));
        Assert.Equal((4, 0), DynamicBattleView.FadePair(b, timer, viewSide: 1, hotseat: true));
        Assert.Equal("ID_WAIT_FOR_ENEMY_TACTICS_TIME_LIMIT", DynamicBattleView.FadeId(4, enemy: true));
        Assert.Equal("ID_TACTICS_FADEMESSAGE", DynamicBattleView.FadeId(3, enemy: false));
        Assert.Equal("", DynamicBattleView.FadeId(0, enemy: false));
        // Nobody placing: nothing.
        s.TacticsDone[0] = true;
        Assert.Equal(0, DynamicBattleView.FadeState(b, null, null));
    }

    [Fact]
    public void TimesAreShownInWholeSecondsAsTheExeRoundsThem()
    {
        // 00543970: (ms + 999) / 1000; 00562650: ms / 1000.
        Assert.Equal(0, DynamicBattleView.LimitSeconds(0));
        Assert.Equal(1, DynamicBattleView.LimitSeconds(1));
        Assert.Equal(60, DynamicBattleView.LimitSeconds(60_000));
        Assert.Equal(61, DynamicBattleView.LimitSeconds(60_001));
        Assert.Equal(0, DynamicBattleView.CountDownSeconds(999));
        Assert.Equal(14, DynamicBattleView.CountDownSeconds(14_999));
    }

    [Fact]
    public void TheCountDownIsShownOnlyOnTheCurrentActorWhileThisMachineCommandsATimedTurn()
    {
        var b = Duel();
        while (b.State.Phase == BattlePhase.Tactics) Assert.True(b.Apply(new EndTacticsCmd { Side = b.State.TacticsDone[0] ? 1 : 0 }).Ok);
        int actor = b.State.Active!.Value;
        var timer = new DynamicBattleTimer(3);
        Assert.False(DynamicBattleView.CountDownShown(b, timer, actor, commanding: true));   // no full time yet
        timer.Refresh(b, 0);
        Assert.True(timer.FullMs > 0);
        Assert.True(DynamicBattleView.CountDownShown(b, timer, actor, commanding: true));
        Assert.False(DynamicBattleView.CountDownShown(b, timer, actor, commanding: false));
        Assert.False(DynamicBattleView.CountDownShown(b, timer, actor + 1000, commanding: true));
        Assert.False(DynamicBattleView.CountDownShown(b, null, actor, commanding: true));
        Assert.Equal(timer.FullMs / 1000, DynamicBattleView.CountDownSeconds(timer.LeftMs(0)));
    }
}
