using Godot;
using H5.Combat;

namespace H5Reborn.Combat;

/// <summary>
/// The combat replay screen's battle (CReplayBattlePlayer, 007a9e60): the recorded event stream played on the replay
/// clock, nobody's input, no rules. Each frame moves the clock (<see cref="Frame"/>, 007ab040); when the screen is idle
/// and the clock has reached the next step's mark, the step's state is shown and its events are played. Opened playing
/// from the start (007b06b0: Play, vf 0x24); after the last mark it stops and stays (007a85d0), no results screen.
/// </summary>
public sealed class ReplayCombatSession : CombatSession
{
    public CombatReplayPlayer Player { get; }
    public string FileName { get; }
    readonly Queue<IReadOnlyList<BattleEvent>> _pending = new();

    /// <summary>Paused (+0x80); play_pause (007ada10) toggles it.</summary>
    public bool Paused { get => Player.Paused; set => Player.Paused = value; }
    /// <summary>Playback speed (+0x84): speed_up / speed_down ×2 / ×0.5 within [0.125, 8] (007ace10 / 007ace40, 007a82a0).</summary>
    public double Speed => Player.Speed;
    /// <summary>Asks the screen to be rebuilt at the player's position (a rewind, or a step that changes the state without events).</summary>
    public event Action? Rebuild;

    public ReplayCombatSession(CombatReplayPlayer player, string fileName, int position = 0)
    {
        Player = player;
        FileName = fileName;
        if (position != player.Position) player.Seek(position);
        player.Paused = false;
        Opening = player.Position == 0 ? player.OpeningEvents() : Array.Empty<BattleEvent>();
    }

    public override Battle Battle => Player.Battle;
    public override IReadOnlyCollection<int> LocalSides => Array.Empty<int>();
    public override int ViewSide => Player.Replay.ViewSide;
    public override IReadOnlyList<int> Presets => Player.Replay.Presets;
    public override ulong Seed => Player.Replay.Seed;
    public override bool Busy => false;
    public override bool IsDuelMode => Player.Replay.DuelMode;
    public bool AtEnd => Player.AtEnd;
    bool _finishedLogged;

    public override void Submit(BattleCommand cmd) { }

    public override bool TryDequeue(out IReadOnlyList<BattleEvent> events)
    {
        if (_pending.Count == 0) { events = Array.Empty<BattleEvent>(); return false; }
        events = _pending.Dequeue();
        return true;
    }

    /// <summary>A frame of <paramref name="realSeconds"/> (unscaled) moves the replay clock (007ab040).</summary>
    public void Frame(double realSeconds)
    {
        Player.Advance(realSeconds * 1000);
        if (Player.AtEnd && !_finishedLogged)
        {
            _finishedLogged = true;
            GD.Print($"[H5] combat replay finished: hash {Battle.State.ComputeHash()} clock {Player.Clock}");
        }
    }

    /// <summary>The screen is idle: the next step when its mark is reached.</summary>
    public override void Tick()
    {
        if (_pending.Count > 0 || !Player.Due) return;
        var step = Player.Replay.Steps[Player.Position];
        var events = Player.Next()!;
        if (events.Count == 0 && step.State != null) Rebuild?.Invoke();
        else _pending.Enqueue(events);
    }

    /// <summary>
    /// RewindBackward / RewindForward (007acc20 / 007acbf0, applied by 007ad8c0): a press goes one step back or forward
    /// (at most ATBBar_MaxScrollStep = 3 a frame), the pause state kept; the screen shows that step's state.
    /// </summary>
    public void Step(int delta)
    {
        if (delta == 0) return;
        SeekTo(Player.Position + delta);
    }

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
        _finishedLogged = false;
        Opening = Player.Position == 0 ? Player.OpeningEvents() : Array.Empty<BattleEvent>();
    }

    public void SetSpeed(double factor) => Player.SetSpeed((float)(Player.Speed * factor));

    /// <summary>The exe's rewind buttons' states (007adab0): forward and play off at the end, back on past the first step.</summary>
    public bool CanStepBack => Player.Position > 0;
    public bool CanStepForward => Player.Position < Player.Count;
}
