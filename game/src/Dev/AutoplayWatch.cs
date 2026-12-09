using System.Linq;
using Godot;
using H5Reborn.Adventure;
using H5Reborn.Combat;

namespace H5Reborn.Dev
{

/// <summary>
/// Long-game test aids for `--adventure-autoplay` runs (off-screen soak tests):
/// `--autoplay-saveload=N` quicksaves and quickloads every N days of autoplay and prints the state hash before and after
/// ("[H5] autoplay: save/load day D hash A -> B"; a difference is a save round-trip bug);
/// `--autoplay-watch[=SECONDS]` prints "[H5] autoplay: STALL" with the adventure / combat state when nothing has moved
/// for SECONDS (default 60) of wall time, and again every further SECONDS while stuck.
/// </summary>
public partial class AutoplayWatch : Node
{
    public static int SaveLoadDays;
    static double _limit = 60;
    double _still, _poll;
    string _last = "";

    public static bool HandleArg(string arg)
    {
        if (arg.StartsWith("--autoplay-saveload=")) { SaveLoadDays = int.Parse(arg["--autoplay-saveload=".Length..]); return true; }
        if (arg == "--autoplay-watch" || arg.StartsWith("--autoplay-watch="))
        {
            if (arg.Contains('=')) _limit = double.Parse(arg[(arg.IndexOf('=') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            Callable.From(() => ((SceneTree)Engine.GetMainLoop()).Root.AddChild(new AutoplayWatch { Name = "AutoplayWatch", ProcessMode = ProcessModeEnum.Always }))
                .CallDeferred();
            return true;
        }
        return false;
    }

    static T? FindNode<T>(Node n) where T : class
    {
        if (n is T t) return t;
        foreach (var c in n.GetChildren())
            if (FindNode<T>(c) is { } f) return f;
        return null;
    }

    string Fingerprint(out string where)
    {
        var root = GetTree().Root;
        if (FindNode<CombatScreen>(root) is { } cs && cs.IsInsideTree())
        {
            var st = cs.Session.Battle.State;
            where = $"combat phase {st.Phase} units {string.Join(" ", st.Units.Select(u => $"{u.CreatureId}x{u.Count}"))} busy {cs.Session.Busy} ended {cs.Session.Ended}";
            return $"c{st.Rng.S0:x}{st.Rng.S1:x}{st.Phase}{st.Units.Sum(u => u.Count)}";
        }
        if (FindNode<AdventureScreen>(root) is { } adv && adv.IsInsideTree() && adv.IsLoaded)
        {
            var s = adv.Session;
            where = $"adventure day {s.S.Day} player {s.S.CurrentPlayer} human {s.IsHumanTurn} pending {s.PendingEvents} computers {s.ComputerTurnsRunning}"
                    + $" battle {s.S.Battle != null} finished {s.S.Finished} modal {adv.DevModalInfo}";
            return $"a{s.S.Day}/{s.S.CurrentPlayer}/{s.PendingEvents}/" + string.Join(",", s.S.Heroes.Select(h => $"{h.Pos}.{h.MovePoints}"));
        }
        where = "scene " + (GetTree().CurrentScene?.Name ?? "-") + " " + string.Join(",", root.GetChildren().Select(c => c.Name.ToString()));
        return where;
    }

    public override void _Process(double delta)
    {
        _poll += delta;
        if (_poll < 1) return;
        _still += _poll;
        _poll = 0;
        var fp = Fingerprint(out var where);
        if (fp != _last) { _last = fp; _still = 0; return; }
        if (_still >= _limit)
        {
            GD.PushError($"[H5] autoplay: STALL for {_still:0} s: {where}");
            _still = 0;
        }
    }
}

}
