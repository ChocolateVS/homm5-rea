namespace H5.Combat;

/// <summary>
/// What the combat screen shows of the dynamic battle (<see cref="DynamicBattle"/>): the timed record's getters
/// (CCombat vf 0x148 = 00af2260: +0x24 full ms; vf 0x14c = 00af2270: +0x20 left ms; vf 0x150 = 00af2280: the
/// tactics / preset fade message state) and the screen's readings of them (00543970 fade messages, 00562650 /
/// 00562670 the large ATB icon's TurnTime count-down).
/// </summary>
public static class DynamicBattleView
{
    /// <summary>
    /// CCombat vf 0x150 (00af2280) for <paramref name="side"/> (null = any side): 0 nothing; 1 / 2 a triple-duel side
    /// choosing its duel army (untimed / timed; 00af1220: side 1 first, then side 0, and only that side counts when
    /// <paramref name="side"/> is given); 3 / 4 a side placing its army (00af1290: any side placing, and the given side is
    /// one of them, its vf 0xbc). Timed = the dynamic battle is on (vf 0x13c); then a timed record with no state (+0x1c
    /// = 0) gives 0.
    /// </summary>
    public static int FadeState(Battle b, DynamicBattleTimer? timer, int? side)
    {
        bool timed = timer is { Speed: > 0 };
        if (timed && timer!.Key.State == TimedState.None) return 0;
        var s = b.State;
        if (s.Phase == BattlePhase.Finished) return 0;
        int? choosing = s.Triple == null ? null : b.DuelArmyPending(1) ? 1 : b.DuelArmyPending(0) ? 0 : null;
        if (choosing is int c && (side == null || side == c)) return timed ? 2 : 1;
        if (s.Phase != BattlePhase.Tactics || (s.TacticsDone[0] && s.TacticsDone[1])) return 0;
        if (side is int sd && s.TacticsDone[sd]) return 0;
        return timed ? 4 : 3;
    }

    /// <summary>0053df10: the UIGameRoot fadeParams ID of a <see cref="FadeState"/> — the player's own, or the
    /// "wait for the enemy" one; "" for anything else.</summary>
    public static string FadeId(int state, bool enemy) => (state, enemy) switch
    {
        (1, false) => "ID_CHOOSE_PRESET",
        (2, false) => "ID_CHOOSE_PRESET_TIME_LIMIT",
        (3, false) => "ID_TACTICS_FADEMESSAGE",
        (4, false) => "ID_TACTICS_TIME_LIMIT",
        (1, true) => "ID_WAIT_FOR_ENEMY_CHOOSE_PRESET",
        (2, true) => "ID_WAIT_FOR_ENEMY_CHOOSE_PRESET_TIME_LIMIT",
        (3, true) => "ID_WAIT_FOR_ENEMY_TACTICS_FADEMESSAGE",
        (4, true) => "ID_WAIT_FOR_ENEMY_TACTICS_TIME_LIMIT",
        _ => "",
    };

    /// <summary>
    /// 00543970's pair: in a hot-seat world (world vf 0x14 byte +1) only the any-side state, shown as the player's own;
    /// elsewhere the viewer's own state and the other side's. A changed pair closes the open message and opens the own
    /// one, else the enemy's (none when both are 0).
    /// </summary>
    public static (int Own, int Enemy) FadePair(Battle b, DynamicBattleTimer? timer, int viewSide, bool hotseat) =>
        hotseat ? (FadeState(b, timer, null), 0) : (FadeState(b, timer, viewSide), FadeState(b, timer, 1 - viewSide));

    /// <summary>00543970: the fade message's "limit" — the time left rounded up to seconds ((ms + 999) / 1000,
    /// unsigned); not written when 0.</summary>
    public static int LimitSeconds(int leftMs) => (int)(((uint)leftMs + 999u) / 1000u);

    /// <summary>00562650 (CCountDownValue vf 0): the TurnTime "time" — the time left in whole seconds, rounded down.</summary>
    public static int CountDownSeconds(int leftMs) => (int)((uint)leftMs / 1000u);

    /// <summary>
    /// 00562670 (CCountDownValue vf 4) via CActionCountDown 00564830: the large ATB icon's TurnTime window is shown while the
    /// screen waits for this machine's command (the ATB update 0055dda0 sets the value's flag from the screen mode,
    /// 0x188 = the unit / spell / ability command modes), the record has a full time (vf 0x148 ≠ 0) and the icon's actor
    /// is the combat's current one (vf 0xbc(0)).
    /// </summary>
    public static bool CountDownShown(Battle b, DynamicBattleTimer? timer, int iconActor, bool commanding) =>
        commanding && timer is { FullMs: not 0 } && b.State.Active == iconActor;
}
