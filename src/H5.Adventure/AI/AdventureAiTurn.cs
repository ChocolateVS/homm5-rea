using System.Diagnostics;

namespace H5.Adventure.AI;

/// <summary>The states of the exe's CPlayerAI turn machine (CPlayerAI +0x128) that 3.1 reaches.</summary>
public enum AiPhase
{
    /// <summary>0: SFLB_InitDay 00867440 + 0086d750 (money values, puzzle map, threats, town revisits).</summary>
    DayStart = 0,
    /// <summary>1: 0086b400, the next hero's step (00869770 picks the hero).</summary>
    HeroStep = 1,
    /// <summary>6: 0086d4e0, the towns (threat purchases, buildings).</summary>
    Towns = 6,
    /// <summary>7: 0086b0a0, hiring.</summary>
    Hire = 7,
    /// <summary>8: 00866700, a counter (+0x1c) that passes on to 9 on its second call.</summary>
    Wait = 8,
    /// <summary>9: 00868eb0, the end of turn.</summary>
    EndTurn = 9,
    /// <summary>10: 0086c570, the start of a hero's search (danger check).</summary>
    SearchStart = 10,
    /// <summary>11: 0086c010, one search attempt (wave spread and choice) and the step decision.</summary>
    Search = 11,
    /// <summary>12: 00869ad0, the role assignment.</summary>
    Roles = 12,
    /// <summary>13: 00868ca0, CAIArrangeTownHeroesCmd for every town with a garrison and a visiting hero.</summary>
    ArrangeTownHeroes = 13,
    /// <summary>14: 0086a350, caravans.</summary>
    Caravans = 14,
    /// <summary>
    /// Ours, not a state: a pause inside the phase call before it (after an expensive part, e.g. one destination's
    /// visit simulation), so a pump call can end there; the next call goes on with the same phase call. Not counted
    /// as a phase call.
    /// </summary>
    Within = -1,
    /// <summary>
    /// Ours, not a state: the phase call waits for a battle the game has to settle (<see cref="OriginalAdventureAI.LeaveBattle"/>:
    /// a computer player's fight against a human, which the exe's 00432d30 opens on the human's combat screen or quick
    /// combat results). The pump call ends at once; the next one goes on when the pending battle is gone.
    /// </summary>
    Battle = -2,
}

/// <summary>
/// One computer player's turn as the exe runs it: a pump (CPlayerAI vf, 0086dd40) called again and again, each call
/// working through the state machine's phases until DAT_00f440d4 = 30 ms (GetTickCount) have passed or a command was
/// queued, then returning so the game can draw and execute; the next call resumes in the same phase. At the start of
/// every call outside phase 0 the turn's age (GetTickCount − CPlayerAI +0x12c, set by SFLB_InitDay) is compared
/// with ai_time_limit (DAT_00f440d0, 180000 ms; console `setvar ai_time_limit`): past it the AI logs
/// "time limit (%d seconds)" and ends the turn at once (00868eb0).
///
/// Ours: commands execute inside the phase that sends them (the engine applies them synchronously), so a pump call
/// stops only on its time budget. The turn's age is either a real clock (<c>wallClock</c>, the game: the exe's
/// behaviour; a computer turn is decided on one machine — the network host — so peers cannot diverge) or counted
/// (no clock: every phase call counts as <see cref="SliceMs"/>, the limit is checked before each call). The counted
/// age makes tools, tests, replays and the determinism suite independent of the machine's speed; with the default
/// limit it allows 6000 phase calls, far beyond a normal turn, so it only cuts a runaway turn, reproducibly.
/// </summary>
public sealed class AdventureAiTurn
{
    /// <summary>DAT_00f440d4: the work of one pump call (ms).</summary>
    public const int SliceMs = 30;
    /// <summary>DAT_00f440d0: ai_time_limit's default (ms).</summary>
    public const uint DefaultTimeLimitMs = 180000;

    IEnumerator<AiPhase>? _phases;
    readonly Action _endTurn;
    readonly Func<long>? _clock;
    readonly uint _limit;
    long _start;

    internal AdventureAiTurn(IEnumerable<AiPhase> phases, Action endTurn, Func<long>? wallClock, uint timeLimitMs)
    {
        _phases = phases.GetEnumerator();
        _endTurn = endTurn;
        _clock = wallClock;
        _limit = timeLimitMs;
    }

    /// <summary>Measurements (tools): called after every phase call with the phase and its duration in ms.</summary>
    public static Action<AiPhase, double>? PhaseTimer;

    /// <summary>The phase the next dispatcher call runs.</summary>
    public AiPhase Phase { get; private set; } = AiPhase.DayStart;
    public bool Done { get; private set; }
    /// <summary>The turn ended on the time limit.</summary>
    public bool TimedOut { get; private set; }
    /// <summary>Pump calls so far (exe +0x10, "end turn: %i steps").</summary>
    public int PumpCalls { get; private set; }
    /// <summary>Phase calls so far.</summary>
    public int PhaseCalls { get; private set; }
    /// <summary>The turn's age in ms (real or counted).</summary>
    public long ElapsedMs => _clock != null ? _clock() - _start : (long)PhaseCalls * SliceMs;

    /// <summary>
    /// One pump call: phases run until <paramref name="budgetMs"/> of real time is used (at least one phase) or the turn
    /// is over. Returns <see cref="Done"/>. The result of the turn does not depend on the budget.
    /// </summary>
    public bool Pump(double budgetMs)
    {
        if (Done) return true;
        PumpCalls++;
        // 0086de76: outside phase 0 (and between phase calls: a pump call never starts inside one in the exe).
        if (!_within && Phase != AiPhase.DayStart && OverLimit()) return TimeOut();
        long until = double.IsPositiveInfinity(budgetMs) ? long.MaxValue
            : Stopwatch.GetTimestamp() + (long)(budgetMs * Stopwatch.Frequency / 1000.0);
        while (true)
        {
            if (!_within)
            {
                if (_clock == null && Phase != AiPhase.DayStart && OverLimit()) return TimeOut();
                if (Phase == AiPhase.DayStart && _clock != null) _start = _clock();
                PhaseCalls++;
            }
            var ran = Phase;
            long t0 = PhaseTimer != null ? Stopwatch.GetTimestamp() : 0;
            bool more = _phases!.MoveNext();
            PhaseTimer?.Invoke(ran, (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
            if (!more)
            {
                _phases.Dispose();
                _phases = null;
                return Done = true;
            }
            WaitingBattle = _phases.Current == AiPhase.Battle;
            _within = _phases.Current is AiPhase.Within or AiPhase.Battle;
            if (!_within) Phase = _phases.Current;
            if (WaitingBattle || Stopwatch.GetTimestamp() >= until) return false;
        }
    }

    /// <summary>The turn waits for a pending battle to be settled by the game (<see cref="AiPhase.Battle"/>).</summary>
    public bool WaitingBattle { get; private set; }

    /// <summary>The last phase call paused inside (<see cref="AiPhase.Within"/>).</summary>
    bool _within;

    bool OverLimit() => (ulong)Math.Max(0, ElapsedMs) > _limit;

    bool TimeOut()
    {
        _phases?.Dispose();
        _phases = null;
        TimedOut = true;
        Phase = AiPhase.EndTurn;
        _endTurn();
        return Done = true;
    }
}

/// <summary>A result slot an iterator fills.</summary>
sealed class Box<T>
{
    public T Value = default!;
}
