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

    /// <summary>The process's private bytes and working set (what the task manager shows; the engine counters above miss
    /// native allocations of the renderer, the .NET runtime and the drivers).</summary>
    static string ProcessMb()
    {
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        return $"private {p.PrivateMemorySize64 / 1048576} MB / working set {p.WorkingSet64 / 1048576} MB";
    }

    /// <summary>One stats line and the node census (`--autoplay-stats`, the UI script's `stats`).</summary>
    public static void PrintStats(SceneTree tree)
    {
        double M(Performance.Monitor m) => Performance.GetMonitor(m);
        GD.Print($"[H5] stats: static {M(Performance.Monitor.MemoryStatic) / 1048576:0} MB, objects {M(Performance.Monitor.ObjectCount):0}, resources {M(Performance.Monitor.ObjectResourceCount):0}, "
            + $"nodes {M(Performance.Monitor.ObjectNodeCount):0}, orphans {M(Performance.Monitor.ObjectOrphanNodeCount):0}, video {M(Performance.Monitor.RenderVideoMemUsed) / 1048576:0} MB, "
            + $"textures {M(Performance.Monitor.RenderTextureMemUsed) / 1048576:0} MB, buffers {M(Performance.Monitor.RenderBufferMemUsed) / 1048576:0} MB, "
            + $"managed {System.GC.GetTotalMemory(false) / 1048576} MB (committed {System.GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576} MB), process {ProcessMb()}, draw calls {M(Performance.Monitor.RenderTotalDrawCallsInFrame):0}, fps {M(Performance.Monitor.TimeFps):0}");

        // Node census: where the scene tree's nodes are (root children, then the biggest subtrees two levels down).
        static int Count(Node n) { int c = 1; foreach (var ch in n.GetChildren(true)) c += Count(ch); return c; }
        var parts = new List<string>();
        foreach (var top in tree.Root.GetChildren(true))
        {
            static string Kids(Node n, int depth) => string.Join(" ", n.GetChildren(true).Select(k => (K: k, N: Count(k))).OrderByDescending(k => k.N).Take(5).Where(k => k.N > 50)
                .Select(k => $"{k.K.Name}={k.N}" + (depth > 0 && k.N > 500 ? $"[{Kids(k.K, depth - 1)}]" : "")));
            parts.Add($"{top.Name}={Count(top)}[{Kids(top, 2)}]");
        }
        GD.Print($"[H5] stats nodes: {string.Join(", ", parts)}");
        // What kinds of nodes: the most common "type under parent type" pairs of the whole tree.
        var kinds = new Dictionary<string, int>();
        void Walk(Node n)
        {
            foreach (var ch in n.GetChildren(true))
            {
                string key = $"{ch.GetType().Name}<{n.GetType().Name}";
                kinds[key] = kinds.GetValueOrDefault(key) + 1;
                Walk(ch);
            }
        }
        Walk(tree.Root);
        // The children of the biggest Node3D parent, by name without its digits (which objects a map floor holds).
        Node? big = null; int bigN = 0;
        void Biggest(Node n) { foreach (var ch in n.GetChildren(true)) { if (ch is Node3D && ch.GetChildCount(true) > bigN) { big = ch; bigN = ch.GetChildCount(true); } Biggest(ch); } }
        Biggest(tree.Root);
        if (big != null)
            GD.Print($"[H5] stats children of {big.GetPath()}: " + string.Join(", ", big.GetChildren(true).GroupBy(c => System.Text.RegularExpressions.Regex.Replace(c.Name.ToString(), @"[\d@]+", "#"))
                .OrderByDescending(g => g.Count()).Take(12).Select(g => $"{g.Key}={g.Count()}({g.Sum(Count)})")));
        GD.Print($"[H5] stats kinds: {string.Join(", ", kinds.OrderByDescending(k => k.Value).Take(14).Select(k => $"{k.Key}={k.Value}"))}");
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
            PrintStats(GetTree());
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
