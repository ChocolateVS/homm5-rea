using System.Text.RegularExpressions;
using Godot;
using H5Reborn.Ui;
using H5Reborn.Ui.Net;

namespace H5Reborn.Dev;

/// <summary>
/// Dev tool: drives the game through its screens like a player, from a script (`--ui-script=FILE`), for end-to-end
/// checks (two game instances against one server, docs/MULTIPLAYER.md "Online end-to-end checks"). Every action is real
/// synthetic mouse / keyboard input at the control's place (DevArgs.SendMouse), so a click only works where a player's
/// would; waits look at what is on screen. One command per line (`#` comments; REGEX is case-insensitive, T a timeout in
/// seconds, default 60):
/// <list type="bullet">
/// <item>`wait REGEX [T]` / `gone REGEX [T]`: until a visible text (button caption, text view, list cell, edit line) matches / none does.</item>
/// <item>`screen REGEX [T]`: until the current screen's (or the top overlay's) class name matches.</item>
/// <item>`click REGEX [T]`: clicks the first reachable button whose "node path=data name caption" matches.</item>
/// <item>`autocombat [T]`: on a network battle, ends the tactics phase (Enter) and turns auto combat on (A).</item>
/// <item>`ended [T]`: until the network game (battle or adventure map) has ended.</item>
/// <item>`row REGEX [T]` / `dblrow REGEX [T]`: clicks / double-clicks the first list row whose cells match.</item>
/// <item>`cell N|random`: clicks a cell of the duel presets grid.</item>
/// <item>`clicktext REGEX [T]`: clicks a visible text that matches; `at X,Y`: clicks game pixel X,Y.</item>
/// <item>`edit REGEX TEXT`: clicks the edit line whose node path matches, clears it and types TEXT; `key NAME` presses a key.</item>
/// <item>`log REGEX [T]`: until a printed log line (since the script started) matches.</item>
/// <item>Network adventure games: `myturn [T]` (until it is this player's turn), `day N [T]` (until day N), `mapclick
/// hero:mine|hero:enemy|tile:X,Y` (centres the camera on the place and clicks it on the map; twice plots and goes).</item>
/// <item>`sleep S`, `shot PATH`, `say TEXT`, `hash` (prints the running network game's state hash and desync flag),
/// `nodesync` (fails if the network game desynced), `quit`.</item>
/// </list>
/// In the browser build FILE is a URL relative to the page (fetched from the site).
/// A failed wait prints `[UISCRIPT] FAIL …`, saves `--ui-script-fail-shot` (default none) and quits with exit code 3;
/// the end of the script prints `[UISCRIPT] done` and quits with 0 (unless the script ends with `stay`).
/// </summary>
public partial class UiScript : Node
{
    static string? _path, _failShot;
    public static bool Enabled => _path != null;

    public static bool HandleArg(string a)
    {
        if (a.StartsWith("--ui-script=")) _path = a["--ui-script=".Length..];
        else if (a.StartsWith("--ui-script-fail-shot=")) _failShot = a["--ui-script-fail-shot=".Length..];
        else return false;
        return true;
    }

    static readonly List<string> LogLines = new();

    sealed partial class LineLogger : Logger
    {
        public override void _LogMessage(string message, bool error)
        {
            lock (LogLines) LogLines.Add(message);
        }
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        OS.AddLogger(new LineLogger());
        Run();
    }

    SignalAwaiter Wait(double s) => ToSignal(GetTree().CreateTimer(s, processAlways: true, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);

    static void Say(string s) => GD.Print($"[UISCRIPT] {s}");

    async void Run()
    {
        // The browser build reads the script from the page's site (a path relative to the page, synchronous XHR).
        var lines = OperatingSystem.IsBrowser()
            ? JavaScriptBridge.Eval($"(function(){{var x=new XMLHttpRequest();x.open('GET',{System.Text.Json.JsonSerializer.Serialize(_path)},false);x.send();return x.status==200?x.responseText:'';}})()", false).AsString().Split('\n')
            : File.ReadAllLines(_path!);
        await Wait(1);
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            Say($"{i + 1}: {line}");
            string ok;
            try { ok = await Step(line); }
            catch (Exception e) { ok = $"error {e.Message}"; }
            if (ok == "stay") { Say("staying"); return; }
            if (ok.Length > 0)
            {
                Say($"FAIL line {i + 1} ({line}): {ok}");
                Say($"visible: {string.Join(" | ", VisibleTexts().Select(t => t.Text).Where(t => t.Length > 0).Distinct().Take(60))}");
                Say($"buttons: {string.Join(" | ", Buttons().Select(b => b.Key.Split('/')[^1] + "=" + b.Label.Trim()).Take(80))}");
                if (_failShot != null) GetViewport().GetTexture()?.GetImage()?.SavePng(_failShot);
                GetTree().Quit(3);
                return;
            }
        }
        Say("done");
        GetTree().Quit(0);
    }

    async Task<string> Step(string line)
    {
        var sp = line.IndexOf(' ');
        var cmd = sp < 0 ? line : line[..sp];
        var rest = sp < 0 ? "" : line[(sp + 1)..].Trim();
        // "REGEX [T]": a trailing number is the timeout.
        (Regex Re, double T) Arg()
        {
            var m = Regex.Match(rest, @"^(.*?)\s+(\d+(?:\.\d+)?)$");
            var (pat, t) = m.Success ? (m.Groups[1].Value, double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)) : (rest, 60.0);
            return (new Regex(pat, RegexOptions.IgnoreCase), t);
        }
        (Regex Re, double T) Arg0() => rest.Length == 0 ? (new Regex(""), 60) : (new Regex(""), double.Parse(rest, System.Globalization.CultureInfo.InvariantCulture));
        switch (cmd)
        {
            case "sleep": await Wait(double.Parse(rest, System.Globalization.CultureInfo.InvariantCulture)); return "";
            case "say": Say(rest); return "";
            case "dump":
                Say($"screen: {ScreenName()}");
                Say($"visible: {string.Join(" | ", VisibleTexts().Select(t => t.Text).Where(t => t.Length > 0).Distinct().Take(80))}");
                Say($"buttons: {string.Join(" | ", Buttons().Select(b => b.Key + "=" + b.Label.Trim()).Take(80))}");
                return "";
            case "stay": return "stay";
            case "quit": GetTree().Quit(0); return "stay";
            case "shot":
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(rest))!);
                GetViewport().GetTexture()?.GetImage()?.SavePng(rest);
                Say($"shot {rest}");
                return "";
            case "key":
                foreach (var pressed in new[] { true, false })
                {
                    var code = OS.FindKeycodeFromString(rest);
                    Input.ParseInputEvent(new InputEventKey { Keycode = code, PhysicalKeycode = code, Pressed = pressed });
                }
                return "";
            case "at":
            {
                var xy = rest.Split(',');
                ClickAt(new Vector2(float.Parse(xy[0]), float.Parse(xy[1])));
                return "";
            }
            case "myturn":
            {
                var (_, t) = Arg0();
                return await Until(t, () => LobbyService.Instance.Adventure is { } a && a.Replica.IsMyTurn && !a.Busy) ? "" : $"timeout ({t}s)";
            }
            case "day":
            {
                var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int day = int.Parse(parts[0]);
                double t = parts.Length > 1 ? double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 60;
                return await Until(t, () => LobbyService.Instance.Adventure is { } a && a.Replica.View.Day >= day) ? "" : $"timeout ({t}s)";
            }
            case "mapclick":
            {
                if (All<Adventure.AdventureScreen>().FirstOrDefault() is not { } screen || LobbyService.Instance.Adventure is not { } game)
                    return "no network adventure map";
                var v = game.Replica.View;
                var me = game.Replica.MyPlayer;
                var mine = v.Heroes.FirstOrDefault(h => h.Alive && h.Owner == me && !h.Garrisoned);
                H5.Adventure.Map.Tile? tile = rest switch
                {
                    "hero:mine" => mine?.Pos,
                    "hero:enemy" => v.Heroes.Where(h => h.Alive && h.Owner != me && h.Owner >= 0 && !h.Garrisoned && (mine == null || h.Pos.Floor == mine.Pos.Floor))
                        .OrderBy(h => mine == null ? 0 : Math.Abs(h.Pos.X - mine.Pos.X) + Math.Abs(h.Pos.Y - mine.Pos.Y)).FirstOrDefault()?.Pos,
                    _ when rest.StartsWith("tile:") && rest[5..].Split(',') is var xy => new H5.Adventure.Map.Tile(int.Parse(xy[0]), int.Parse(xy[1]), xy.Length > 2 ? int.Parse(xy[2]) : mine?.Pos.Floor ?? 0),
                    _ => null,
                };
                if (tile is not { } tl) return $"no target {rest}";
                screen.World.Camera.CenterOn(tl);
                await Wait(0.6);
                var at = screen.World.Camera.UnprojectPosition(screen.World.TileCenter(tl));
                Say($"mapclick {rest} = {tl} at {at}");
                ClickAt(at);
                return "";
            }
            case "ended":
            {
                var (_, t) = Arg0();
                return await Until(t, () => LobbyService.Instance.Combat?.Ended == true || LobbyService.Instance.Adventure?.Replica.View.Finished == true)
                    ? "" : $"timeout ({t}s), {HashLine()}";
            }
            case "cell":
            {
                // a cell of the duel presets grid (preset index; "random" = the random cell)
                if (All<Ui.Screens.PresetGridView>().FirstOrDefault() is not { } grid) return "no presets grid";
                int index = rest == "random" ? Ui.Screens.PresetGridView.RandomIndex : int.Parse(rest);
                if (grid.CellCenter(index) is not { } c) return $"cell {rest} not shown";
                ClickAt(grid.GetGlobalTransform() * c);
                return "";
            }
            case "autocombat":
            {
                // As a player on the combat screen: ends the tactics phase (Enter) if it is on, then turns auto combat on
                // (A) once the battle proper runs.
                var (_, t) = Arg0();
                if (LobbyService.Instance.Combat is not { } c) return "no network battle";
                if (c.Battle.State.Phase == H5.Combat.BattlePhase.Tactics)
                {
                    PressKey(Key.Enter);
                    if (!await Until(t, () => c.Ended || c.Battle.State.Phase != H5.Combat.BattlePhase.Tactics)) return "the tactics phase did not end";
                    await Wait(1);
                }
                PressKey(Key.A);
                return "";
            }
            case "hash": Say($"hash {HashLine()}"); return "";
            case "nodesync": return Desynced() ? $"desynced ({HashLine()})" : "";
            case "wait":
            case "gone":
            {
                var (re, t) = Arg();
                bool want = cmd == "wait";
                return await Until(t, () => VisibleTexts().Any(x => re.IsMatch(x.Text)) == want) ? "" : $"timeout ({t}s)";
            }
            case "screen":
            {
                var (re, t) = Arg();
                return await Until(t, () => re.IsMatch(ScreenName())) ? "" : $"timeout ({t}s), screen {ScreenName()}";
            }
            case "log":
            {
                var (re, t) = Arg();
                return await Until(t, () => { lock (LogLines) return LogLines.Any(l => !l.StartsWith("[UISCRIPT]") && re.IsMatch(l)); }) ? "" : $"timeout ({t}s)";
            }
            case "click":
            {
                var (re, t) = Arg();
                Control? target = null;
                if (!await Until(t, () => (target = Buttons().FirstOrDefault(b => re.IsMatch($"{b.Key}={b.Label.Trim()}")).Control) != null))
                    return $"no such button ({t}s)";
                Say($"click {KeyOf(target!)}");
                ClickAt(target!.GetGlobalRect().GetCenter());
                return "";
            }
            case "clicktext":
            {
                var (re, t) = Arg();
                Vector2? at = null;
                if (!await Until(t, () => (at = VisibleTexts().Where(x => re.IsMatch(x.Text)).Select(x => (Vector2?)x.At).FirstOrDefault()) != null))
                    return $"no such text ({t}s)";
                ClickAt(at!.Value);
                return "";
            }
            case "row":
            case "dblrow":
            {
                var (re, t) = Arg();
                Vector2? at = null;
                if (!await Until(t, () => (at = Rows().Where(x => re.IsMatch(x.Text)).Select(x => (Vector2?)x.At).FirstOrDefault()) != null))
                    return $"no such row ({t}s)";
                if (cmd == "row") ClickAt(at!.Value);
                else DevArgs.SendMouse("dblclick", at!.Value);
                return "";
            }
            case "edit":
            {
                var sp2 = rest.IndexOf(' ');
                var re = new Regex(sp2 < 0 ? rest : rest[..sp2], RegexOptions.IgnoreCase);
                var text = sp2 < 0 ? "" : rest[(sp2 + 1)..];
                UiEditLine? edit = null;
                if (!await Until(10, () => (edit = All<UiEditLine>().FirstOrDefault(e => e.IsVisibleInTree() && re.IsMatch(KeyOf(e)))) != null))
                    return "no such edit line";
                ClickAt(edit!.GetGlobalRect().GetCenter());
                await Wait(0.1);
                for (int k = 0; k < 64; k++) Type(Key.Backspace);
                foreach (var ch in text) Type(Key.None, ch);
                await Wait(0.1);
                return edit.Value == text ? "" : $"edit line holds '{edit.Value}'";
            }
        }
        return $"unknown command {cmd}";
    }

    static void PressKey(Key k)
    {
        foreach (var pressed in new[] { true, false })
            Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, Pressed = pressed });
    }

    static void Type(Key k, char ch = '\0')
    {
        foreach (var pressed in new[] { true, false })
            Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, Unicode = ch, Pressed = pressed });
    }

    static void ClickAt(Vector2 p)
    {
        DevArgs.SendMouse("move", p);
        DevArgs.SendMouse("press", p);
        DevArgs.SendMouse("release", p);
    }

    async Task<bool> Until(double timeout, Func<bool> cond)
    {
        var end = Time.GetTicksMsec() + (ulong)(timeout * 1000);
        while (true)
        {
            if (cond()) return true;
            if (Time.GetTicksMsec() > end) return false;
            await Wait(0.25);
        }
    }

    static string ScreenName()
    {
        var overlay = UiNavigator.TopOverlay;
        return (UiNavigator.Current?.GetType().Name ?? "") + (overlay != null ? "+" + overlay.GetType().Name : "")
               + "|" + (((SceneTree)Engine.GetMainLoop()).CurrentScene?.Name ?? "");
    }

    static string HashLine()
    {
        var lobby = LobbyService.Instance;
        if (lobby.Adventure is { } adv)
            return $"adventure view={adv.Replica.ViewHash} day={adv.Replica.View.Day} desync={adv.Desynced}"
                   + (adv.Replica.Battle is { } b ? $" battle={b.Battle.State.ComputeHash()}" : "");
        if (lobby.Combat is { } c) return $"combat state={c.Battle.State.ComputeHash()} ended={c.Ended} desync={c.Desynced}";
        return "none";
    }

    static bool Desynced() => LobbyService.Instance.Adventure?.Desynced == true || LobbyService.Instance.Combat?.Desynced == true;

    IEnumerable<T> All<T>() where T : Node
    {
        var list = new List<T>();
        void Walk(Node n)
        {
            if (n is CanvasItem { Visible: false }) return;
            if (n is T t) list.Add(t);
            foreach (var c in n.GetChildren()) Walk(c);
        }
        Walk(GetTree().Root);
        return list;
    }

    /// <summary>Visible texts and where to click them (game pixels).</summary>
    List<(string Text, Vector2 At)> VisibleTexts()
    {
        var list = new List<(string, Vector2)>();
        foreach (var c in All<Control>())
        {
            string? text = c switch
            {
                UiEditLine e => e.Value,
                UiNode u => u.PlainText,
                BitmapText b => UiResources.StripMarkup(b.Markup),
                Label l => l.Text,
                Button b => b.Text,
                RichTextLabel r => r.GetParsedText(),
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(text)) list.Add((text.Trim(), c.GetGlobalRect().GetCenter()));
        }
        list.AddRange(Rows());
        return list;
    }

    List<(string Text, Vector2 At)> Rows()
    {
        var list = new List<(string, Vector2)>();
        foreach (var v in All<Ui.Screens.ListRowsView>())
            for (int r = 0; r < v.RowCount; r++)
                list.Add((string.Join(" | ", v.RowCells(r).Select(UiResources.StripMarkup)), v.GetGlobalTransform() * v.RowCenter(r)));
        return list;
    }

    /// <summary>Buttons a click reaches at their centre (not covered by a window).</summary>
    List<(Control Control, string Key, string Label)> Buttons()
    {
        var root = GetTree().Root;
        var view = root.GetVisibleRect();
        var list = new List<(Control, string, string)>();
        foreach (var c in All<Control>())
        {
            if (c.GetViewport() != root) continue;
            if (!(c is UiNode { IsButton: true } u && u.Window.Enabled || c is BaseButton { Disabled: false })) continue;
            var r = c.GetGlobalRect();
            if (r.Size.X < 3 || r.Size.Y < 3 || !view.HasPoint(r.GetCenter())) continue;
            string label = c switch { UiNode n => $"{n.Window.Name} {n.PlainText}", Button b => b.Text, _ => c.Name };
            list.Add((c, KeyOf(c), label));
        }
        var reachable = new List<(Control, string, string)>();
        foreach (var (c, key, label) in list)
        {
            DevArgs.SendMouse("move", c.GetGlobalRect().GetCenter(), quiet: true);
            var hit = root.GuiGetHoveredControl();
            if (hit == c || hit != null && c.IsAncestorOf(hit)) reachable.Add((c, key, label));
        }
        return reachable;
    }

    static string KeyOf(Node n)
    {
        var parts = new List<string>();
        for (var p = n; p != null && p != p.GetTree().Root; p = p.GetParent())
            parts.Add(((string)p.Name).StartsWith('@') ? $"{p.GetClass()}#{p.GetIndex()}" : p.Name);
        parts.Reverse();
        return string.Join('/', parts);
    }
}
