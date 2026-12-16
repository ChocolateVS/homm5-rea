using Godot;
using H5.Combat;

namespace H5Reborn.Combat;

/// <summary>
/// The combat replay screen's battle (CReplayBattlePlayer, 007a9e60): the recorded commands applied in turn while
/// playing, nobody's input. The exe plays its event log on a clock in steps (the action marks, BeginAction 00c57420);
/// here a step is one recorded command, whose events the screen animates as in the battle. Opened playing from the
/// start (007b06b0: Play, vf 0x24); at the last step it stops and stays (007a85d0), no results screen.
/// </summary>
public sealed class ReplayCombatSession : CombatSession
{
    public CombatReplayPlayer Player { get; }
    public string FileName { get; }
    readonly Queue<IReadOnlyList<BattleEvent>> _pending = new();

    /// <summary>Paused (+0x80); play_pause (007ada10) toggles it.</summary>
    public bool Paused { get; set; }
    /// <summary>Playback speed (+0x84): speed_up / speed_down ×2 / ×0.5 within [0.125, 8] (007ace10 / 007ace40, 007a82a0).</summary>
    public double Speed { get; private set; } = 1;
    /// <summary>Asks the screen to be rebuilt at the player's position (a rewind, or a whole-state step).</summary>
    public event Action? Rebuild;

    public ReplayCombatSession(CombatReplayPlayer player, string fileName, int position = 0)
    {
        Player = player;
        FileName = fileName;
        if (position != player.Position) player.Seek(position);
        Opening = player.Position == 0 ? player.OpeningEvents() : Array.Empty<BattleEvent>();
    }

    public override Battle Battle => Player.Battle;
    public override IReadOnlyCollection<int> LocalSides => Array.Empty<int>();
    public override int ViewSide => Player.Replay.ViewSide;
    public override IReadOnlyList<int> Presets => Player.Replay.Presets;
    public override ulong Seed => Player.Replay.Seed;
    public override bool Busy => false;
    public override bool IsDuelMode => Player.Replay.DuelMode;
    public bool AtEnd => Player.AtEnd || Player.Divergence != null;

    public override void Submit(BattleCommand cmd) { }

    public override bool TryDequeue(out IReadOnlyList<BattleEvent> events)
    {
        if (_pending.Count == 0) { events = Array.Empty<BattleEvent>(); return false; }
        events = _pending.Dequeue();
        return true;
    }

    public override void Tick()
    {
        if (Paused || _pending.Count > 0 || AtEnd) return;
        StepForward();
    }

    void StepForward()
    {
        if (Player.Next() is not { } step)
        {
            if (Player.Divergence != null) GD.PushWarning($"[H5] combat replay diverges: {Player.Divergence}");
            return;
        }
        // A replay recorded by another build of the rules can differ: the playback stops at that step (the step's
        // events are still shown), as the whole-game replay does.
        if (Player.Divergence != null) GD.PushWarning($"[H5] combat replay diverges: {Player.Divergence}");
        if (step.Replaced) Rebuild?.Invoke();
        else _pending.Enqueue(step.Events);
        if (Player.AtEnd) GD.Print($"[H5] combat replay finished: hash {Battle.State.ComputeHash()}");
    }

    /// <summary>
    /// RewindBackward / RewindForward (007acc20 / 007acbf0, applied by 007ad8c0): a press steps one step back or
    /// forward (at most ATBBar_MaxScrollStep = 3 a frame), the pause state kept. Back rebuilds the state (007a8550).
    /// </summary>
    public void Step(int delta)
    {
        if (delta == 0) return;
        if (delta > 0)
        {
            for (int i = 0; i < delta && !AtEnd; i++) StepForwardSilently();
            Rebuild?.Invoke();
            return;
        }
        Player.Seek(Player.Position + delta);
        Rebuild?.Invoke();
    }

    void StepForwardSilently() => Player.Next();

    /// <summary>step_to_start / step_to_end (007acde0 / 007ad810).</summary>
    public void SeekTo(int position)
    {
        Player.Seek(position);
        Rebuild?.Invoke();
    }

    /// <summary>Before the screen is rebuilt at the player's position: nothing of the old screen's playback is left.</summary>
    public void ClearForRebuild()
    {
        _pending.Clear();
        Opening = Player.Position == 0 ? Player.OpeningEvents() : Array.Empty<BattleEvent>();
    }

    public void SetSpeed(double factor) => Speed = Math.Clamp(Speed * factor, 0.125, 8);

    /// <summary>The exe's rewind buttons' states (007adab0): forward and play off at the last step, back on past the first.</summary>
    public bool CanStepBack => Player.Position > 0;
    public bool CanStepForward => !AtEnd;
}
