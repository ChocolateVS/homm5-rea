using H5.Core.Numerics;

namespace H5.Combat;

/// <summary>The combat's timed state (record combat +0x184, field +0x1c; picked by 00af4860).</summary>
public enum TimedState
{
    /// <summary>Nothing timed: the dynamic battle is off (combat +0x13c ≤ 0, vf 0x13c = 00af1740), or no one is to act.</summary>
    None = 0,
    /// <summary>A triple-duel side has chosen a duel army and not accepted it (00af1220).</summary>
    DuelArmy = 1,
    /// <summary>A side is placing its army (00af1290).</summary>
    Tactics = 2,
    /// <summary>A unit's or a hero's turn (combat vf 0xbc(0)).</summary>
    Turn = 3,
}

/// <summary>
/// What the timed state is about (00af4860 compares it with the record's +0x1c / +0x2c / +0x28 each tick and restarts
/// the time when it changed): the state, the side for <see cref="TimedState.DuelArmy"/> / <see cref="TimedState.Tactics"/>,
/// the actor and the turn number for <see cref="TimedState.Turn"/>.
/// </summary>
public readonly record struct TimedKey(TimedState State, int Who, int Turn)
{
    public static readonly TimedKey None = new(TimedState.None, 0, 0);
}

/// <summary>
/// The dynamic battle ("combat turn speed" of the network duel / game options; CCombat +0x13c, 0 = off, 1 slow,
/// 2 normal, 3 fast). The exe's combat update 00af5c20 runs 00af4ad0(dt) every combat tick while the speed is above 0:
/// 00af4860 picks the timed state and, when it changed, restarts the record's time (+0x20 left, +0x24 full) at 00af2af0's
/// limit; when the time left is 0 the state's expiry runs (state 1: the side's storage vf 0xc4 → CAcceptCurDuelArmy
/// 00a779c0 sent by 00b0f550; state 2: the placement ends, vf 0xd0; state 3: the turn queue is cleared (combat vf 0xfc
/// → 00a2db60) and the actor's vf 0x210 = 00a6b570 runs: the core of a Wait); then the tick is taken off the time.
/// <para>Determinism: the exe runs this inside the combat's own clock, which every peer advances alike. Here the host
/// keeps the clock (<see cref="DynamicBattleTimer"/>, fed with its wall-clock milliseconds) and, when a time runs out,
/// applies a <see cref="TimeoutCmd"/> that travels to every replica like a player's command — a replica never decides a
/// timeout by itself and replays the host's choice exactly. Clients show the time from the same limit
/// (<see cref="LimitMs"/>) counted on their own clock from the update that started the state (display only).</para>
/// </summary>
public static class DynamicBattle
{
    /// <summary>The timed state now (00af4860 → 00af1220 / 00af1290 / combat vf 0xbc(0)).</summary>
    /// <param name="hotseat">World vf 0x14 byte +1 (hot seat): the tactics state is the placing side, defender first; in
    /// any other game it is side 1's and its expiry ends every side's placement.</param>
    public static TimedKey Key(Battle b, int speed, bool hotseat)
    {
        var s = b.State;
        if (speed <= 0 || s.Phase == BattlePhase.Finished) return TimedKey.None;
        // 00af1220: a triple duel (vf 0x64) whose side 1, then side 0, has a pending choice (storage vf 0xc4 → vf 0x3c).
        if (s.Triple != null)
        {
            if (b.DuelArmyPending(1)) return new(TimedState.DuelArmy, 1, 0);
            if (b.DuelArmyPending(0)) return new(TimedState.DuelArmy, 0, 0);
        }
        // 00af1290: any side placing (vf 0xb8). Hot seat: side 1 while it places, else side 0; otherwise side 1.
        if (s.Phase == BattlePhase.Tactics && (!s.TacticsDone[0] || !s.TacticsDone[1]))
            return new(TimedState.Tactics, hotseat && s.TacticsDone[1] ? 0 : 1, 0);
        if (s.Phase == BattlePhase.Combat && s.Active is int a)
            return new(TimedState.Turn, a, s.TurnCounter);
        return TimedKey.None;
    }

    /// <summary>
    /// 00af2af0: the state's time in milliseconds — RPGStats DynamicBattle_ChoosePresetTime (+0x1e4) for state 1,
    /// _TacticsTime (+0x1e8) for state 2, for state 3 the actor's: a creature's TimeToCommand (vf 0x6c → 004bac50,
    /// record +0x88), a war machine's (vf 0x7c → 004baf50, record +0xa4), a hero's _HeroTimeToCommand (+0x1e0; vf 0x74),
    /// anything else 7; state 3 (or any state with _SpeedCoefAffectsTactics, +0x1f8) times
    /// _SpeedCoeffs[min(count − 1, speed − 1)] (negative → 0); clamped to [1, 200] s (00465610 / 00465640); × 1000.0
    /// (00e156d8) taken to an integer under the truncating control word.
    /// </summary>
    public static int LimitMs(Battle b, TimedKey k, int speed)
    {
        var st = b.Db.Stats;
        float t;
        switch (k.State)
        {
            case TimedState.DuelArmy: t = (float)st.Get("combat/DynamicBattle_ChoosePresetTime", 40); break;
            case TimedState.Tactics: t = (float)st.Get("combat/DynamicBattle_TacticsTime", 60); break;
            case TimedState.Turn: t = ActorTime(b, k.Who); break;
            default: return 0;
        }
        if (k.State == TimedState.Turn || st.Bool("combat/DynamicBattle_SpeedCoefAffectsTactics"))
        {
            var coeffs = st.Array("combat/DynamicBattle_SpeedCoeffs");
            if (coeffs.Length > 0)
            {
                int i = Math.Min(coeffs.Length - 1, speed - 1);
                if (i < 0) i = 0;
                t = X87.Mul(t, (float)coeffs[i]);
            }
        }
        t = Math.Max(1f, Math.Min(t, 200f));
        return (int)X87.Mul(t, 1000.0);
    }

    static float ActorTime(Battle b, int actor)
    {
        if (Actor.IsHero(actor)) return (float)b.Db.Stats.Get("combat/DynamicBattle_HeroTimeToCommand", 20);
        if (b.State.Unit(actor) is not { } u) return 7f;
        if (u.IsWarMachine) return b.Db.WarMachines.TryGetValue(u.CreatureId, out var wm) ? wm.TimeToCommand : 7f;
        if (u.IsObject) return 7f;
        return b.Db.Creatures.TryGetValue(u.CreatureId, out var c) ? c.TimeToCommand : 7f;
    }
}

/// <summary>
/// The host's side of 00af4860 / 00af4ad0 on the host's clock (milliseconds): <see cref="Refresh"/> after every applied
/// command starts a new state's time at once; <see cref="Tick"/> returns the <see cref="TimeoutCmd"/> to apply (through the
/// session, so that it reaches every replica) once the time ran out. The exe counts the time left down by each combat
/// tick (+0x20 −= dt, not below 0) and runs the expiry on the first tick that finds it at 0; a deadline on one clock is
/// the same count. Every new turn restarts the time (the exe restarts it when the actor object changes; ours gives every
/// turn a new <see cref="TimedKey.Turn"/> — see the ledger row on a stack's second turn in a row).
/// </summary>
public sealed class DynamicBattleTimer(int speed, bool hotseat = false)
{
    public int Speed { get; } = speed;
    public bool Hotseat { get; } = hotseat;
    public TimedKey Key { get; private set; } = TimedKey.None;
    /// <summary>Record +0x24: the state's full time (ms); 0 = nothing timed.</summary>
    public int FullMs { get; private set; }
    /// <summary>The host clock at which the state's time runs out.</summary>
    public long DeadlineMs { get; private set; }

    /// <summary>Record +0x20: the time left (ms) at <paramref name="nowMs"/>.</summary>
    public int LeftMs(long nowMs) => FullMs == 0 ? 0 : (int)Math.Clamp(DeadlineMs - nowMs, 0, FullMs);

    /// <summary>00af4860: re-reads the state; a new one gets its full time from <paramref name="nowMs"/>.</summary>
    public void Refresh(Battle b, long nowMs)
    {
        var k = DynamicBattle.Key(b, Speed, Hotseat);
        if (k == Key) return;
        Key = k;
        FullMs = DynamicBattle.LimitMs(b, k, Speed);
        DeadlineMs = nowMs + FullMs;
    }

    /// <summary>00af4ad0: the expiry when the state's time is used up, else null.</summary>
    public TimeoutCmd? Tick(Battle b, long nowMs)
    {
        Refresh(b, nowMs);
        if (Key.State == TimedState.None || FullMs == 0 || nowMs < DeadlineMs) return null;
        return new TimeoutCmd(Key.State, Key.Who, Key.Turn)
        {
            Side = Key.State == TimedState.Turn ? b.SideToAct ?? 0 : Key.Who,
            Hotseat = Hotseat,
        };
    }
}

public sealed partial class Battle
{
    /// <summary>The expiry of a timed state (00af4ad0 → 00af4b10..00af4be3).</summary>
    string? DoTimeout(TimeoutCmd c)
    {
        var now = DynamicBattle.Key(this, 1, c.Hotseat);
        if (now.State != c.State || now.Who != c.Who || now.Turn != c.Turn) return "no such timed state";
        switch (c.State)
        {
            case TimedState.DuelArmy:
                // storage vf 0xc4 of the side → CAcceptCurDuelArmy (00a779c0), sent through 00b0f550.
                return DoAcceptDuelArmy(new AcceptDuelArmyCmd { Side = c.Who });
            case TimedState.Tactics:
                // Hot seat: the timed side's placement ends (its vf 0xd0); otherwise every side still placing (vf 0xbc),
                // side 0 first (combat +0x8c, then +0x90). The end of a placement (004d9400) does not ask for a
                // placed creature.
                foreach (int side in c.Hotseat ? new[] { c.Who } : new[] { 0, 1 })
                    if (S.Phase == BattlePhase.Tactics && !S.TacticsDone[side]) EndTacticsOf(side);
                return null;
            case TimedState.Turn:
                // The turn queue cleared (combat vf 0xfc → 00a2db60: presentation), then the actor's vf 0x210 = 00a6b570
                // for creatures, war machines, buildings and heroes alike: the ATB set to 0.5 (vf 0x18c(0.5)) and the
                // wait's log entry. The Wait command's own steps (008a1990: Blood Rage WaitRP, the stack's +0x28 flag)
                // are not run.
                Emit(new Waited(c.Who));
                EndAction(c.Who, 0.5, allowMorale: false);
                return null;
        }
        return "no such timed state";
    }
}
