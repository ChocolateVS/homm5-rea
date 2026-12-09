using Godot;
using H5Reborn.Ui;

namespace H5Reborn.Dev;

/// <summary>
/// Dev tool: "click every control" sweep (docs/UI_SWEEP.md, driver tools/ui-sweep/sweep.sh). Once the screen set up by
/// the other switches is up, it clicks every reachable button — a UI-data button (WindowMSButton) or a Godot
/// BaseButton that the mouse actually hits at its centre, i.e. not covered by a modal window — one after another,
/// exploring whatever each click opens, and writes one row per click to OUTDIR/sweep.tsv:
/// index, verdict, changed-pixel share, visible-node delta, unhandled UI commands, logged errors, key, label, and a
/// half-size screenshot OUTDIR/NNN.jpg of the result.
/// Verdicts: ERROR (an error or exception was logged), CHANGED (the visible UI or the picture changed), UNHANDLED
/// (nothing changed and a command of the button reached no handler), NOCHANGE (nothing visible happened: a dead control, or a toggle
/// already in that state).
/// Order: buttons in tree order, the ones that close / leave (Close, Cancel, Back, Exit, Quit, OK…) last, so a window's
/// other controls are tried before it is closed. When nothing unvisited is reachable it presses Escape, and stops when
/// that changes nothing. Visited keys are appended to OUTDIR/visited.txt before each click, so a run that ends (a Quit
/// button, a crash) can be rerun with the same OUTDIR and goes on with the remaining controls.
/// Switches: `--ui-sweep=OUTDIR`, `--ui-sweep-after=SECONDS` (start delay, default 10), `--ui-sweep-wait=SECONDS`
/// (after each click, default 1), `--ui-sweep-max=N` (clicks per run, default 150), `--ui-sweep-skip=REGEX`
/// (keys or labels never clicked, e.g. `Quit|Exit`), `--ui-sweep-only=REGEX` (only keys matching).
/// </summary>
public partial class UiSweep : Node
{
    static string? _out;
    static double _after = 10, _wait = 1;
    static int _max = 150;
    static bool Verbose;
    static System.Text.RegularExpressions.Regex? _skip, _only;

    public static bool Enabled => _out != null;

    public static bool HandleArg(string a)
    {
        string V(string p) => a[p.Length..];
        double D(string p) => double.Parse(V(p), System.Globalization.CultureInfo.InvariantCulture);
        if (a.StartsWith("--ui-sweep=")) _out = V("--ui-sweep=");
        else if (a.StartsWith("--ui-sweep-after=")) _after = D("--ui-sweep-after=");
        else if (a.StartsWith("--ui-sweep-wait=")) _wait = D("--ui-sweep-wait=");
        else if (a == "--ui-sweep-verbose") Verbose = true;
        else if (a.StartsWith("--ui-sweep-max=")) _max = int.Parse(V("--ui-sweep-max="));
        else if (a.StartsWith("--ui-sweep-skip=")) _skip = new(V("--ui-sweep-skip="), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        else if (a.StartsWith("--ui-sweep-only=")) _only = new(V("--ui-sweep-only="), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        else return false;
        return true;
    }

    static readonly System.Text.RegularExpressions.Regex Leaving = new(
        "close|cancel|back|exit|quit|leave|retreat|surrender|ok$|okbutton|done|accept|return|mainmenu|endturn|end_turn",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static readonly System.Text.RegularExpressions.Regex BackFirst = new("back|close|cancel|exit|leave|return",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    readonly List<string> _unhandled = new();
    static readonly List<string> Errors = new();

    sealed partial class ErrorLogger : Logger
    {
        public override void _LogError(string function, string file, int line, string code, string rationale, bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> scriptBacktraces)
        {
            if (errorType == 1) return; // warnings
            lock (Errors) Errors.Add($"{code} {rationale}".Trim().Replace('\t', ' ').Replace('\n', ' '));
        }
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        OS.AddLogger(new ErrorLogger());
        UiMessageBus.Unhandled += c => _unhandled.Add($"{c.Kind}:{c.Argument}");
        Run();
    }

    SignalAwaiter Wait(double s) => ToSignal(GetTree().CreateTimer(s, processAlways: true, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);

    async void Run()
    {
        Directory.CreateDirectory(_out!);
        var visitedPath = Path.Combine(_out!, "visited.txt");
        var visited = File.Exists(visitedPath) ? new HashSet<string>(File.ReadAllLines(visitedPath)) : new HashSet<string>();
        int n = visited.Count;
        await Wait(_after);
        GD.Print($"[SWEEP] start, {visited.Count} visited before");
        int clicks = 0;
        var backedOut = new HashSet<string>();
        int idle = 0;
        while (clicks < _max)
        {
            var candidates = Candidates();
            var target = candidates.FirstOrDefault(c => !visited.Contains(c.Key) && (_only == null || _only.IsMatch(c.Key)));
            if (target.Control == null && idle < 3)
            {
                // The screen may be busy (an animation, the computer's turn, a window opening): look again first.
                idle++;
                await Wait(_wait * 2);
                continue;
            }
            if (target.Control == null)
            {
                idle = 0;
                // Everything reachable was tried: leave the current window (Escape, else one of its close / back
                // buttons that was already tried, each once) and look again.
                // (Escape and each exit once per state, the state being the set of reachable buttons: Escape may
                // just toggle a menu, e.g. the battle's system menu; exits Back / Close / Cancel first)
                var state = string.Join('|', candidates.Select(c => c.Key)).GetHashCode();
                if (backedOut.Add($"{state}:Escape"))
                {
                    var before = Signature();
                    GD.Print("[SWEEP] nothing left here: Escape");
                    Key(Godot.Key.Escape);
                    await Wait(_wait);
                    if (!Signature().SetEquals(before)) continue;
                }
                var exit = candidates.Where(IsLeaving).OrderBy(c => BackFirst.IsMatch(c.Key.Split('/')[^1]) ? 0 : 1)
                    .FirstOrDefault(c => backedOut.Add($"{state}:{c.Key}"));
                if (exit.Control == null) break;
                GD.Print($"[SWEEP] back out with {exit.Key}");
                var at = exit.Control.GetGlobalRect().GetCenter();
                DevArgs.SendMouse("press", at);
                DevArgs.SendMouse("release", at);
                await Wait(_wait);
                continue;
            }
            idle = 0;
            visited.Add(target.Key);
            File.AppendAllLines(visitedPath, new[] { target.Key });
            var pos = target.Control.GetGlobalRect().GetCenter();
            DevArgs.SendMouse("move", pos);
            await Wait(0.35);
            // The pixel test compares the 2D UI only (3D off for those shots: animated backdrops, the map, units);
            // what still moves between the two shots before the click (animated UI) is masked.
            var img0 = await UiShot();
            await Wait(0.3);
            var sig0 = Signature();
            var img0b = await UiShot();
            _unhandled.Clear();
            lock (Errors) Errors.Clear();
            GD.Print($"[SWEEP] {n:000} click {target.Key} \"{target.Label}\" at {pos}");
            if (!IsInstanceValid(target.Control) || !target.Control.IsVisibleInTree()) continue;
            DevArgs.SendMouse("press", pos);
            DevArgs.SendMouse("release", pos);
            await Wait(_wait);
            var img1 = Shot();
            var sig1 = Signature();
            var ui1 = await UiShot();
            double share = img0 != null && img0b != null && ui1 != null ? Changed(img0, img0b, ui1) : -1;
            if (Verbose)
                foreach (var d in sig1.Except(sig0).Select(k => "+ " + k).Concat(sig0.Except(sig1).Select(k => "- " + k)).Take(12))
                    GD.Print($"[SWEEP]   {d}");
            if (share > 0.5) share = 0.5; // (only "how much": a whole new screen)
            int added = sig1.Except(sig0).Count(), removed = sig0.Except(sig1).Count();
            string errors;
            lock (Errors) errors = string.Join(" | ", Errors.Distinct().Take(3).Select(e => e.Length > 240 ? e[..240] + "…" : e));
            // (a command no bus handler takes is often fine: many buttons act through their Clicked event instead,
            // so UNHANDLED is only the verdict when nothing changed either; the column keeps the command)
            var changed = added + removed > 0 || share > 0.0005;   // (a selection frame on one icon is ~0.2 %; dead clicks stay below 0.03 %)
            var verdict = errors.Length > 0 ? "ERROR" : changed ? "CHANGED" : _unhandled.Count > 0 ? "UNHANDLED" : "NOCHANGE";
            img1?.Resize(img1.GetWidth() / 2, img1.GetHeight() / 2, Image.Interpolation.Bilinear);
            img1?.SaveJpg(Path.Combine(_out!, $"{n:000}.jpg"), 0.8f);
            var row = string.Join('\t', n.ToString("000"), verdict, share.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                $"+{added}/-{removed}", string.Join(' ', _unhandled.Distinct()), errors, target.Key, target.Label);
            File.AppendAllLines(Path.Combine(_out!, "sweep.tsv"), new[] { row });
            GD.Print($"[SWEEP] {row}");
            n++;
            clicks++;
        }
        GD.Print($"[SWEEP] done ({clicks} clicks)");
        // (a run that stopped at --ui-sweep-max leaves no done.txt: the driver starts another run for the rest)
        if (clicks < _max) File.WriteAllText(Path.Combine(_out!, "done.txt"), clicks.ToString());
        GetTree().Quit();
    }

    static void Key(Key k)
    {
        foreach (var pressed in new[] { true, false })
            Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, Pressed = pressed });
    }

    /// <summary>A screenshot with every viewport's 3D switched off for it (2 frames), then switched back.</summary>
    async Task<Image?> UiShot()
    {
        var views = new List<Viewport>();
        void Walk(Node n) { if (n is Viewport v && !v.Disable3D) views.Add(v); foreach (var c in n.GetChildren()) Walk(c); }
        Walk(GetTree().Root);
        foreach (var v in views) v.Disable3D = true;
        for (int i = 0; i < 2; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var img = Shot();
        foreach (var v in views) if (IsInstanceValid(v)) v.Disable3D = false;
        return img;
    }

    Image? Shot()
    {
        var img = GetViewport().GetTexture()?.GetImage();
        return img == null || img.IsEmpty() ? null : img;
    }

    /// <summary>Share of pixels that changed after the click, ignoring pixels that already moved between the two
    /// shots before it (animated backgrounds, 3D scenes), compared at a quarter of the size.</summary>
    static double Changed(Image a, Image b, Image c)
    {
        Image Small(Image i) { var s = (Image)i.Duplicate(); s.Resize(i.GetWidth() / 4, i.GetHeight() / 4, Image.Interpolation.Nearest); return s; }
        Image sa = Small(a), sb = Small(b), sc = Small(c);
        int w = Math.Min(sa.GetWidth(), sc.GetWidth()), h = Math.Min(sa.GetHeight(), sc.GetHeight()), changed = 0, total = 0;
        static float D(Color x, Color y) => Math.Abs(x.R - y.R) + Math.Abs(x.G - y.G) + Math.Abs(x.B - y.B);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var pa = sa.GetPixel(x, y);
                if (D(pa, sb.GetPixel(x, y)) > 0.1f) continue;
                total++;
                if (D(sb.GetPixel(x, y), sc.GetPixel(x, y)) > 0.1f) changed++;
            }
        return total == 0 ? 0 : (double)changed / total;
    }

    /// <summary>A key stable across runs: the node path with generated names (@Class@N) replaced by class#index.</summary>
    static string KeyOf(Node n)
    {
        var parts = new List<string>();
        for (var p = n; p != null && p != p.GetTree().Root; p = p.GetParent())
        {
            string name = p.Name;
            parts.Add(name.StartsWith('@') ? $"{p.GetClass()}#{p.GetIndex()}" : name);
        }
        parts.Reverse();
        return string.Join('/', parts);
    }

    static string LabelOf(Control c) => c switch
    {
        UiNode u => u.Window.Name ?? "",
        BaseButton { } b when b is Button bt => bt.Text,
        _ => c.Name,
    };

    /// <summary>Visible UI nodes and button states: what a click changed.</summary>
    HashSet<string> Signature()
    {
        var set = new HashSet<string>();
        void Walk(Node n)
        {
            if (n is CanvasItem ci && !ci.Visible || n is PopupPanel) return; // (hover tooltips)
            if (n is UiNode u) set.Add(KeyOf(u) + (u.IsButton ? "=" + u.State : ""));
            else if (n is BaseButton b) set.Add(KeyOf(b) + (b.ButtonPressed ? "=1" : "=0"));
            else if (n is Window w && n != GetTree().Root) set.Add(KeyOf(w));
            foreach (var ch in n.GetChildren()) Walk(ch);
        }
        Walk(GetTree().Root);
        return set;
    }

    static bool IsLeaving((Control Control, string Key, string Label) t) => Leaving.IsMatch(t.Label) || Leaving.IsMatch(t.Key.Split('/')[^1]);

    /// <summary>Buttons the mouse reaches at their centre, close / leave buttons last.</summary>
    List<(Control Control, string Key, string Label)> Candidates()
    {
        var list = new List<(Control, string, string)>();
        var root = GetTree().Root;
        var view = root.GetVisibleRect();
        void Walk(Node n)
        {
            if (n is CanvasItem ci && !ci.Visible) return;
            if (n is SubViewport) return;
            if (n is Control c && c.GetViewport() == root
                && (n is UiNode { IsButton: true } u && u.Window.Enabled || n is BaseButton { Disabled: false }))
            {
                var r = c.GetGlobalRect();
                if (r.Size.X >= 3 && r.Size.Y >= 3 && view.HasPoint(r.GetCenter()))
                {
                    var key = KeyOf(c);
                    var label = LabelOf(c);
                    // (--ui-sweep-only picks the targets; backing out of a window may use any close / back button)
                    if (_skip == null || !_skip.IsMatch(key) && !_skip.IsMatch(label))
                        list.Add((c, key, label));
                }
            }
            foreach (var ch in n.GetChildren()) Walk(ch);
        }
        Walk(root);
        var reachable = new List<(Control Control, string Key, string Label)>();
        foreach (var (c, key, label) in list)
        {
            var at = c.GetGlobalRect().GetCenter();
            DevArgs.SendMouse("move", at, quiet: true);
            var hit = root.GuiGetHoveredControl();
            if (hit == c || hit != null && c.IsAncestorOf(hit)) reachable.Add((c, key, label));
            else if (Verbose) GD.Print($"[SWEEP]   covered: {key} by {(hit == null ? "nothing" : KeyOf(hit))}");
        }
        return reachable.OrderBy(t => IsLeaving(t) ? 1 : 0).ToList();
    }
}
