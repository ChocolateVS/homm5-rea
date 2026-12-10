using Godot;
using H5.Adventure.Engine;
using H5.Combat;
using H5Reborn.Combat;

namespace H5Reborn.Adventure;

/// <summary>
/// Quick combat on the adventure map (option adventure_quick_combat, gate 00c1ef30 = <c>Adventure.QuickCombatAllowed</c>).
///
/// Exe: a fight whose quick flag survives the gate gets a CQuickCombat (008545b0 → 00c20200, vtable 00e89d48) instead of
/// the combat screen, and each side's player the log entry of type 0x37 (00856930), which the adventure screen answers
/// (005a5d90 case 0x35 → 00582740) with the combat results screen in its quick mode (00582470, screen +0x21c):
/// Ok disabled, Replay shown, "Combat in progress". Its tick (00584ca0) by state (+0x220): 0 = 00580600 waits for the
/// partial fade, hands the human's side the combat_ai_use_magic_for_human setting and goes to 1; 1 = 005848f0 has the
/// quick combat run 100 commands (DAT_00f33640; 00c1fc40, the combat AI for both sides) until it has a result, then
/// enables Ok, fills the results (005804a0 / 00581360 / 005836a0) and goes to 2. Messages (00581120): Replay =
/// 00c1f260 — the quick combat is dropped and the fight command stored with it, the same fight with the quick flag
/// cleared (00433990: 00854390 + 00448c50; 004338f0: 00434810 with 0), is executed, so the battle opens on the combat
/// screen; it works during the run and after it. Close = 00580940: nothing without a result; a result of 2 / 3
/// (retreat / surrender) for the viewer's own army opens the Flee / Surrender box (00571430), whose answers finish the
/// quick combat with 2 (00580a90) or 3 (00580b60); anything else finishes it (00c1f360: CFinishCombat) and closes.
/// </summary>
public sealed partial class QuickCombatScreen : Control
{
    /// <summary>Commands per tick (DAT_00f33640).</summary>
    public const int CommandsPerTick = 100;
    /// <summary>partial_fade_dark_value / partial_fade_duration defaults of the results screen (00581a70: 0.5, 0.1 s).</summary>
    const float FadeDark = 0.5f, FadeSeconds = 0.1f;

    readonly AdventureSession _session;
    readonly CombatResultsView _view = new();
    readonly ColorRect _fade;
    readonly int _side;
    readonly long _gold;
    readonly Action _replay;
    readonly Action _closed;
    IEnumerator<bool>? _steps;
    Battle? _battle;
    ResolveBattleCmd? _result;
    float _fadeT;
    bool _over;

    /// <summary>Screen +0x220: 0 fading in, 1 the combat runs, 2 the result is shown.</summary>
    public int State { get; private set; }

    /// <param name="side">The local human's side of the pending battle.</param>
    /// <param name="gold">His gold, for the Flee / Surrender box.</param>
    /// <param name="replay">Replay: the pending battle goes to the combat screen.</param>
    /// <param name="closed">The result was applied and the screen closed.</param>
    public QuickCombatScreen(AdventureSession session, int side, long gold, Action replay, Action closed)
    {
        Name = "QuickCombat";
        _session = session;
        _side = side;
        _gold = gold;
        _replay = replay;
        _closed = closed;
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
        _fade = new ColorRect { Name = "Fade", Color = new Color(0, 0, 0, 0), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_fade);
        AddChild(_view.Screen);
        _view.ShowInProgress();
        _view.Screen.Bus.On("Replay", Replay);
        _view.Screen.Bus.On("Close", Close);
    }

    public override void _Process(double delta)
    {
        if (_over) return;
        if (State == 0)
        {
            _fadeT = Math.Min(1f, _fadeT + (float)delta / FadeSeconds);
            _fade.Color = new Color(0, 0, 0, FadeDark * _fadeT);
            if (_fadeT < 1f) return;
            if (AdventureScreen.DevQuickPress == "hold") return;
            _steps = _session.QuickCombatSteps(b => _battle = b, c => _result = c).GetEnumerator();
            State = 1;
            return;
        }
        if (State != 1) return;
        // 100 commands a tick in the exe, which stalls its frame for them; ours also ends the tick after 12 ms.
        ulong until = Time.GetTicksMsec() + 12;
        for (int commands = 0; commands < CommandsPerTick && _result == null;)
        {
            if (!_steps!.MoveNext()) break;
            if (_steps.Current) commands++;
            if (Time.GetTicksMsec() >= until) break;
        }
        if (_result == null) return;
        _steps!.Dispose();
        _steps = null;
        var s = _battle!.State;
        _view.Fill(s, _side, s.Winner, s.EndReason ?? "", s.Winner is int w ? CombatSession.DefaultWinnerExperience(s, w) : -1);
        if (_view.Screen.Find("Ok") is { } ok) ok.Enabled = true;
        State = 2;
    }

    void Replay()
    {
        if (_over) return;
        _over = true;
        _steps?.Dispose();
        _steps = null;
        QueueFree();
        _replay();
    }

    void Close()
    {
        if (_over || State != 2 || _result == null) return;
        var s = _battle!.State;
        // 00580940: the viewer's own army left the battle — he picks between fleeing and the ransom.
        if (s.EndReason is "fled" or "surrender" && s.Winner == 1 - _side)
        {
            int? cost = s.Heroes[1 - _side].Present ? (int)Math.Min(int.MaxValue, _battle.SurrenderCost(_side)) : null;
            RetreatDialog.Open(this, cost, _gold, ransom => Finish(_result with { EndReason = ransom ? "surrender" : "fled" }));
            return;
        }
        Finish(_result);
    }

    void Finish(ResolveBattleCmd cmd)
    {
        if (_over) return;
        _over = true;
        QueueFree();
        _session.ApplyBattleResult(cmd);
        _closed();
    }

    /// <summary>Dev / tests: presses Ok (Close) or Replay.</summary>
    public void DevPress(string message) { if (message == "Replay") Replay(); else Close(); }
}
