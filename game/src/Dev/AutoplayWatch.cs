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
/// for SECONDS (default 60) of wall time, and again every further SECONDS while stuck;
/// `--autoplay-spikes=MS` prints "[H5] spike: N ms" with the same state for every frame longer than MS (wall time between
/// two frames; loading frames included), and `--autoplay-stats=SECONDS` prints the engine's memory / object / node /
/// orphan-node / video-memory monitors every SECONDS ("[H5] stats: …"; growth over a long run is a leak);
/// `--autoplay-shots=DIR|SECONDS` saves a screenshot of whatever is on screen every SECONDS (DIR/auto_NNN.png).
/// </summary>
public partial class AutoplayWatch : Node
{
    public static int SaveLoadDays;
    static double _limit = 60;
    static double _spikeMs, _statsEvery;
    static bool _watch;
    static string _shotDir = "";
    static double _shotEvery;
    double _shotWait;
    int _shotCount;
    ulong _lastUs;
    double _statsWait;
    double _still, _poll;
    string _last = "";

    public static bool HandleArg(string arg)
    {
        if (arg.StartsWith("--autoplay-saveload=")) { SaveLoadDays = int.Parse(arg["--autoplay-saveload=".Length..]); return true; }
        bool spikes = arg.StartsWith("--autoplay-spikes="), stats = arg.StartsWith("--autoplay-stats="), shots = arg.StartsWith("--autoplay-shots=");
        if (arg == "--autoplay-watch" || arg.StartsWith("--autoplay-watch=") || spikes || stats || shots)
        {
            string text = arg.Contains('=') ? arg[(arg.IndexOf('=') + 1)..] : "60";
            if (shots) { _shotDir = text[..text.LastIndexOf('|')]; text = text[(text.LastIndexOf('|') + 1)..]; }
            double value = double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
            if (spikes) _spikeMs = value; else if (stats) _statsEvery = value; else if (shots) _shotEvery = value; else { _limit = value; _watch = true; }
            if (_added) return true;
            _added = true;
            Callable.From(() => ((SceneTree)Engine.GetMainLoop()).Root.AddChild(new AutoplayWatch { Name = "AutoplayWatch", ProcessMode = ProcessModeEnum.Always }))
                .CallDeferred();
            return true;
        }
        return false;
    }

    static bool _added;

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
        ulong now = Time.GetTicksUsec();
        if (_spikeMs > 0 && _lastUs != 0 && (now - _lastUs) / 1000.0 > _spikeMs)
        {
            Fingerprint(out var at);
            GD.Print($"[H5] spike: {(now - _lastUs) / 1000.0:0} ms at {at}");
        }
        _lastUs = now;
        if (_statsEvery > 0 && (_statsWait += delta) >= _statsEvery)
        {
            _statsWait = 0;
            double M(Performance.Monitor m) => Performance.GetMonitor(m);
            GD.Print($"[H5] stats: static {M(Performance.Monitor.MemoryStatic) / 1048576:0} MB, objects {M(Performance.Monitor.ObjectCount):0}, resources {M(Performance.Monitor.ObjectResourceCount):0}, "
                + $"nodes {M(Performance.Monitor.ObjectNodeCount):0}, orphans {M(Performance.Monitor.ObjectOrphanNodeCount):0}, video {M(Performance.Monitor.RenderVideoMemUsed) / 1048576:0} MB, "
                + $"textures {M(Performance.Monitor.RenderTextureMemUsed) / 1048576:0} MB, buffers {M(Performance.Monitor.RenderBufferMemUsed) / 1048576:0} MB, "
                + $"managed {System.GC.GetTotalMemory(false) / 1048576} MB, draw calls {M(Performance.Monitor.RenderTotalDrawCallsInFrame):0}, fps {M(Performance.Monitor.TimeFps):0}");
        }
        if (_shotEvery > 0 && (_shotWait += delta) >= _shotEvery)
        {
            _shotWait = 0;
            System.IO.Directory.CreateDirectory(_shotDir);
            if (GetTree().Root.GetTexture()?.GetImage() is { } img && !img.IsEmpty())
                img.SavePng(System.IO.Path.Combine(_shotDir, $"auto_{_shotCount++:000}.png"));
        }
        if (!_watch) return;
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
