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
/// <item>`combatend [T]`: the battle on the combat screen is over.</item>
/// <item>`console LINE`: runs LINE as typed into the console (e.g. `replay_save name`).</item>
/// <item>`chase [T]`: adventure: each of my turns walks my hero at the nearest enemy hero and ends the turn, until a battle opens.</item>
/// <item>`passdays DAY [T]`: adventure: ends each of my turns until the day is DAY.</item>
/// <item>`clickin ROWTEXT||KEYREGEX [T]`: the button matching KEYREGEX in the row showing ROWTEXT.</item>
/// <item>`ended [T]`: until the network game (battle or adventure map) has ended.</item>
/// <item>`row REGEX [T]` / `dblrow REGEX [T]`: clicks / double-clicks the first list row whose cells match.</item>
/// <item>`cell N|random`: clicks a cell of the duel presets grid.</item>
/// <item>`clicktext REGEX [T]`: clicks a visible text that matches; `at X,Y`: clicks game pixel X,Y; `drag X1,Y1 X2,Y2` /
/// `shiftdrag X1,Y1 X2,Y2`: presses at the first point, moves to the second and releases there (with Shift held).</item>
/// <item>`edit REGEX TEXT`: clicks the edit line whose node path matches, clears it and types TEXT; `key NAME` presses a key.</item>
/// <item>`log REGEX [T]`: until a printed log line (since the script started) matches.</item>
/// <item>`lognew REGEX [T]`: the same for lines printed after this step starts.</item>
/// <item>Network adventure games: `myturn [T]` (until it is this player's turn), `day N [T]` (until day N), `mapclick
/// hero:mine|hero:enemy|monster:nearest|tile:X,Y|rel:DX,DY` (rel = from my hero; also in a single player game; centres the camera on the place and clicks it on the map; twice plots and goes).</item>
/// <item>`sleep S`, `shot PATH`, `say TEXT`, `hash` (prints the running network game's state hash and desync flag),
/// `nodesync` (fails if the network game desynced), `dismiss T` (OK on every message box for T seconds), `quit`;
/// `dump` (the screen's class, visible texts and buttons), `stats` (memory / node counters), `gc` (a full collection).</item>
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
            catch (Exception e) { ok = $"error {e.Message}"; GD.Print(e.ToString()); }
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
            case "console": H5.Scripting.Runtime.GameConsole.Run(rest); return "";
            case "dump":
                Say($"screen: {ScreenName()}");
                Say($"visible: {string.Join(" | ", VisibleTexts().Select(t => t.Text).Where(t => t.Length > 0).Distinct().Take(80))}");
                Say($"buttons: {string.Join(" | ", Buttons().Select(b => b.Key + "=" + b.Label.Trim()).Take(80))}");
                return "";
            case "stats": AutoplayWatch.PrintStats(GetTree()); return "";
            case "gc":
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                await Wait(0.5);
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
            case "drag":
            case "shiftdrag":
            {
                // drag X1,Y1 X2,Y2: press at the first point, move there in steps, release at the second (shiftdrag:
                // with Shift held, as for splitting a stack)
                var pts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(',')).Select(a => new Vector2(float.Parse(a[0]), float.Parse(a[1]))).ToArray();
                if (cmd == "shiftdrag") Input.ParseInputEvent(new InputEventKey { Keycode = Key.Shift, PhysicalKeycode = Key.Shift, Pressed = true });
                DevArgs.SendMouse("move", pts[0]);
                DevArgs.SendMouse("press", pts[0]);
                await Wait(0.2);
                for (int i = 1; i <= 8; i++) { DevArgs.SendMouse("move", pts[0].Lerp(pts[1], i / 8f), quiet: true); await Wait(0.05); }
                DevArgs.SendMouse("release", pts[1]);
                if (cmd == "shiftdrag") Input.ParseInputEvent(new InputEventKey { Keycode = Key.Shift, PhysicalKeycode = Key.Shift, Pressed = false });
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
                if (All<Adventure.AdventureScreen>().FirstOrDefault() is not { } screen) return "no adventure map";
                // A network game's replica, else the single player session.
                var game = LobbyService.Instance.Adventure;
                var v = game?.Replica.View ?? screen.Session.S;
                var me = game?.Replica.MyPlayer ?? screen.Session.Human.Index;
                var mine = v.Heroes.FirstOrDefault(h => h.Alive && h.Owner == me && !h.Garrisoned);
                H5.Adventure.Map.Tile? tile = rest switch
                {
                    "hero:mine" => mine?.Pos,
                    "monster:nearest" => screen.Session.Map.Objects
                        .Where(o => o.Kind == H5.Adventure.Map.ObjectKind.Monster && !(v.Objects.TryGetValue(o.Index, out var os) && os.Removed) && (mine == null || o.Pos.Floor == mine.Pos.Floor))
                        .OrderBy(o => mine == null ? 0 : Math.Abs(o.Pos.X - mine.Pos.X) + Math.Abs(o.Pos.Y - mine.Pos.Y)).Select(o => (H5.Adventure.Map.Tile?)o.Pos).FirstOrDefault(),
                    "hero:enemy" => v.Heroes.Where(h => h.Alive && h.Owner != me && h.Owner >= 0 && !h.Garrisoned && (mine == null || h.Pos.Floor == mine.Pos.Floor))
                        .OrderBy(h => mine == null ? 0 : Math.Abs(h.Pos.X - mine.Pos.X) + Math.Abs(h.Pos.Y - mine.Pos.Y)).FirstOrDefault()?.Pos,
                    _ when rest.StartsWith("rel:") && mine != null && rest[4..].Split(',') is var dxy => new H5.Adventure.Map.Tile(mine.Pos.X + int.Parse(dxy[0]), mine.Pos.Y + int.Parse(dxy[1]), mine.Pos.Floor),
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
                if (!await Until(t, () => ActiveCombat() != null)) return "no battle";
                var c = ActiveCombat()!;
                if (c.Battle.State.Phase == H5.Combat.BattlePhase.Tactics)
                {
                    // Enter, again every 20 s while this side's tactics are not done (a press lost on a slow page, e.g.
                    // the browser)
                    var until = Time.GetTicksMsec() + (ulong)(t * 1000);
                    while (!c.Ended && c.Battle.State.Phase == H5.Combat.BattlePhase.Tactics && Time.GetTicksMsec() < until)
                    {
                        if (!c.Battle.State.TacticsDone[c.ViewSide]) { Say("end tactics (Enter)"); PressKey(Key.Enter); }
                        await Until(20, () => c.Ended || c.Battle.State.Phase != H5.Combat.BattlePhase.Tactics);
                    }
                    if (!c.Ended && c.Battle.State.Phase == H5.Combat.BattlePhase.Tactics) return "the tactics phase did not end";
                    await Wait(1);
                }
                // A (the toggle stays on from an earlier battle: then nothing), then the jog dial's button while auto combat
                // is still off (a key lost on a slow page, e.g. the browser)
                if (!Combat.CombatScreen.Autoplay) PressKey(Key.A);
                for (int i = 0; i < 10 && !Combat.CombatScreen.Autoplay && !c.Ended; i++)
                {
                    await Wait(3);
                    if (Combat.CombatScreen.Autoplay || c.Ended) break;
                    if (Buttons().FirstOrDefault(b => b.Key.EndsWith("OnJog-AutoCombat")).Control is { } auto)
                    { Say("click auto combat"); ClickAt(auto.GetGlobalRect().GetCenter()); }
                    else PressKey(Key.A);
                }
                return Combat.CombatScreen.Autoplay || c.Ended ? "" : "auto combat did not turn on";
            }
            case "combatend":
            {
                // the battle on the combat screen (a duel or a battle on the adventure map) is over
                var (_, t) = Arg0();
                return await Until(t, () => ActiveCombat()?.Ended == true) ? "" : $"timeout ({t}s), {HashLine()}";
            }
            case "chase":
            {
                // Adventure: on each of my turns walks my hero at the nearest enemy hero (click to set the route, click again
                // to go), ends the turn (E) once the hero stops, until a battle opens (a CombatScreen) or T runs out.
                var (_, t) = Arg0();
                var until = Time.GetTicksMsec() + (ulong)(t * 1000);
                while (Time.GetTicksMsec() < until)
                {
                    if (CombatScreenUp())
                    {
                        if (await NeutralBattle() is { } nb) { if (nb.Length > 0) return nb; continue; }
                        return "";
                    }
                    if (LobbyService.Instance.Adventure is not { } g) return "no network adventure game";
                    if (!(g.Replica.IsMyTurn && !g.Busy) || All<Adventure.AdventureScreen>().FirstOrDefault() is null) { await Wait(0.5); continue; }
                    if (await DismissNotice()) continue;
                    var me = g.Replica.MyPlayer;
                    H5.Adventure.Map.Tile? Pos() => g.Replica.View.Heroes.FirstOrDefault(h => h.Alive && h.Owner == me && !h.Garrisoned)?.Pos;
                    var start = Pos();
                    // the enemy hero when it is seen; else the reachable explored tile nearest the mirror of my hero's tile
                    // (where the opponent starts on a symmetric map): the walk reveals the way
                    var target = ChaseTarget(g);
                    {
                        var hero = g.Replica.View.Heroes.FirstOrDefault(h => h.Alive && h.Owner == me && !h.Garrisoned);
                        Say($"chase: day {g.Replica.View.Day}, hero at {start} move {hero?.MovePoints}/{hero?.MaxMovePoints}, target {target ?? "none"}");
                        if (_failShot != null && g.Replica.View.Day <= 12)
                            GetViewport().GetTexture()?.GetImage()?.SavePng(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_failShot))!,
                                $"{Path.GetFileNameWithoutExtension(_failShot)}-chase-d{g.Replica.View.Day}.png"));
                    }
                    // (a click can land on a passing notice, e.g. "Save completed": tried again a few times before the turn ends)
                    for (int click = 0; click < 6 && Pos() == start && !CombatScreenUp() && target != null; click++)
                    {
                        if (click == 2 || click == 4) { await DismissNotice(); await Wait(1.5); }
                        if (await Step(target) is { Length: > 0 } err) { Say($"chase: {err}"); break; }
                        await Wait(1.5);
                    }
                    if (Pos() == start) _chaseGoal = null;   // it did not get going: another goal next time
                    // let the walk finish: the position stops changing and nothing is pending
                    var last = Pos(); var still = 0;
                    while (still < 6 && !CombatScreenUp() && Time.GetTicksMsec() < until)
                    {
                        await Wait(0.5);
                        var now = Pos();
                        still = now == last && !g.Busy ? still + 1 : 0;
                        last = now;
                    }
                    if (CombatScreenUp()) continue;   // the loop's top tells a neutral battle from the other player's
                    if (await DismissNotice()) continue;
                    Say($"chase: day {g.Replica.View.Day}, hero {start} -> {Pos()}, end turn");
                    PressKey(Key.E);
                    await Until(30, () => !g.Replica.IsMyTurn || CombatScreenUp());
                }
                return $"no battle ({HashLine()})";
            }
            case "soak":
                return await Soak(rest);
            case "netdrop":
            {
                // drops this client's connection as a network failure would; the client must redial and resume its seat
                var (_, t) = Arg0();
                if (t == 60) t = 120;
                var lobby = LobbyService.Instance;
                Say($"netdrop: dropping the connection ({HashLine()})");
                lobby.DevDropConnection();
                if (!await Until(15, () => lobby.Reconnecting || !lobby.Connected)) return "the drop was not noticed";
                Say("netdrop: reconnecting");
                return await Until(t, () => lobby.Connected && !lobby.Reconnecting) ? "" : $"no reconnect within {t}s";
            }
            case "chat":
            {
                // a chat line as a player types it: enter_chat (Backspace), the text, Enter
                if (All<Adventure.AdventureScreen>().FirstOrDefault() is not { } scr || scr.Chat is not { } chat) return "no map chat";
                PressKey(Key.Backspace);
                if (!await Until(5, () => chat.InputActive)) return "the chat input did not open";
                await Wait(0.3);
                foreach (var ch in rest) Type(Key.None, ch);
                await Wait(0.3);
                PressKey(Key.Enter);
                return await Until(5, () => !chat.InputActive) ? "" : "the chat input stayed open";
            }
            case "trade":
            {
                // allied heroes side by side (after their meeting): one creature of my hero's largest stack goes to the
                // ally's hero, as a split dragged on the meeting screen, through the screen's session; the host's update
                // must show it on my copy
                var (_, t) = Arg0();
                if (LobbyService.Instance.Adventure is not { } g || All<Adventure.AdventureScreen>().FirstOrDefault() is not { } scr) return "no network adventure game";
                var v = g.Replica.View; int me = g.Replica.MyPlayer;
                var pair = v.Heroes.Where(h => h.Alive && h.Owner == me && !h.Garrisoned)
                    .SelectMany(h => v.Heroes.Where(o => o.Alive && o.Owner >= 0 && o.Owner != me && !o.Garrisoned && o.Pos.Floor == h.Pos.Floor
                        && Math.Max(Math.Abs(o.Pos.X - h.Pos.X), Math.Abs(o.Pos.Y - h.Pos.Y)) <= 1).Select(o => (Mine: h, Ally: o)))
                    .FirstOrDefault();
                if (pair.Mine == null) return "no allied hero next to mine";
                int from = Enumerable.Range(0, pair.Mine.Army.Length).Where(i => pair.Mine.Army[i] is { Count: > 1 }).OrderByDescending(i => pair.Mine.Army[i]!.Count).DefaultIfEmpty(-1).First();
                if (from < 0) return "no stack to split";
                var creature = pair.Mine.Army[from]!.Creature;
                int to = Array.FindIndex(pair.Ally.Army, a => a is { Count: > 0 } && a.Creature == creature);
                if (to < 0) to = Array.FindIndex(pair.Ally.Army, a => a is not { Count: > 0 });
                if (to < 0) return "the ally's army is full";
                int before = pair.Ally.Army.Where(a => a?.Creature == creature).Sum(a => a!.Count);
                Say($"trade: 1 {creature} from hero {pair.Mine.Id} slot {from} to the ally's hero {pair.Ally.Id} slot {to}");
                if (!scr.Session.Apply(new H5.Adventure.Engine.TransferStackCmd(pair.Mine.Id, -1, from, pair.Ally.Id, -1, to, 1) { Split = true }).Ok) return "the trade was refused here";
                return await Until(t, () => LobbyService.Instance.Adventure?.Replica.View.Hero(pair.Ally.Id)?.Army.Where(a => a?.Creature == creature).Sum(a => a!.Count) == before + 1)
                    ? "" : "the ally's hero did not get the creature";
            }
            case "passdays":
            {
                // Adventure: ends each of my turns (E) until the day is DAY.
                var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int day = int.Parse(parts[0]);
                double t = parts.Length > 1 ? double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 600;
                var until = Time.GetTicksMsec() + (ulong)(t * 1000);
                while (Time.GetTicksMsec() < until)
                {
                    if (LobbyService.Instance.Adventure is not { } g) return "no network adventure game";
                    if (g.Replica.View.Day >= day) return "";
                    if (g.Replica.IsMyTurn && !g.Busy && !CombatScreenUp() && All<Adventure.AdventureScreen>().Any())
                    {
                        await Wait(1);
                        if (await DismissNotice()) continue;
                        Say($"passdays: day {g.Replica.View.Day}, end turn");
                        PressKey(Key.E);
                        await Until(30, () => !g.Replica.IsMyTurn);
                    }
                    await Wait(0.5);
                }
                return $"timeout ({t}s), {HashLine()}";
            }
            case "hash":
                // the shared state (equal on every player's side); an adventure view is per player (fog) and goes apart,
                // checked against the server's own hash of it on every update (desync=)
                if (LobbyService.Instance.Adventure is { } av) Say($"view {av.Replica.ViewHash} (this player's)");
                if (ActiveCombat() is { } ac && LobbyService.Instance.Adventure != null) Say($"hash battle state={ac.Battle.State.ComputeHash()} ended={ac.Ended}");
                else Say($"hash {HashLine()}");
                return "";
            case "nodesync": return Desynced() ? $"desynced ({HashLine()})" : "";
            case "dismiss":
            {
                // for T seconds: OK on every message box over the map (a scenario's opening texts)
                var (_, t) = Arg0();
                var until = Time.GetTicksMsec() + (ulong)(t * 1000);
                while (Time.GetTicksMsec() < until) { if (!await DismissNotice()) await Wait(0.5); }
                return "";
            }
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
                // (a hero screen over the adventure map is no navigator screen: its name is added)
                string Name() => ScreenName() + (All<Hero.HeroScreen>().Any() ? "+HeroScreen" : "");
                return await Until(t, () => re.IsMatch(Name())) ? "" : $"timeout ({t}s), screen {Name()}";
            }
            case "lognew":
            {
                // lognew REGEX [T]: like log, but only lines logged after this step starts (a second game in one run)
                var (re, t) = Arg();
                int from;
                lock (LogLines) from = LogLines.Count;
                return await Until(t, () => { lock (LogLines) return LogLines.Skip(from).Any(l => !l.StartsWith("[UISCRIPT]") && re.IsMatch(l)); }) ? "" : $"timeout ({t}s)";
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
            case "combo":
            {
                // combo ROWTEXT||ITEMREGEX [T]: the drop-down list in the row showing ROWTEXT: a click opens it, a click
                // on the item matching ITEMREGEX picks it (UiComboBox's list: 3 px border, 24 px rows under the box)
                var (re, t) = Arg();
                var parts = re.ToString().Split("||", 2);
                if (parts.Length < 2) return "usage: combo ROWTEXT||ITEMREGEX [T]";
                var rowRe = new Regex(parts[0], RegexOptions.IgnoreCase);
                var itemRe = new Regex(parts[1], RegexOptions.IgnoreCase);
                UiComboBox? box = null;
                bool InRow(Node c)
                {
                    Node? a = c.GetParent();
                    for (int up = 0; up < 3 && a != null; up++, a = a.GetParent())
                        if (Texts(a)) return true;
                    return false;
                    bool Texts(Node n) => n.GetChildren().Any(ch => ch is UiNode u && u.IsVisibleInTree() && u is not UiComboBox && rowRe.IsMatch(u.PlainText) || Texts(ch));
                }
                IEnumerable<UiComboBox> Boxes(Node n) => n.GetChildren().SelectMany(ch => ch is UiComboBox cb ? new[] { cb }.Concat(Boxes(ch)) : Boxes(ch));
                if (!await Until(t, () => (box = Boxes(GetTree().Root).FirstOrDefault(cb => cb.IsVisibleInTree() && cb.Enabled && InRow(cb))) != null))
                    return $"no such drop-down list ({t}s)";
                int item = box!.Items.FindIndex(itemRe.IsMatch);
                if (item < 0) return $"no item {parts[1]} in [{string.Join(", ", box.Items)}]";
                var r = box.GetGlobalRect();
                float scale = box.GetGlobalTransform().Scale.Y;
                Say($"combo {KeyOf(box)}: {box.Items[item]}");
                ClickAt(r.GetCenter());
                await Wait(2);
                ClickAt(new Vector2(r.GetCenter().X, r.End.Y + (3 + (item + 0.5f) * 24) * scale));
                await Wait(2);
                return box.Selected == item ? "" : $"the list shows {(box.Selected >= 0 ? box.Items[box.Selected] : "nothing")}";
            }
            case "clickin":
            {
                // clickin ROWTEXT|KEYREGEX [T]: the button matching KEYREGEX inside the row (a nearby ancestor) that shows
                // a text matching ROWTEXT, e.g. a list row's check box next to its name
                var (re, t) = Arg();
                var parts = re.ToString().Split("||", 2);
                if (parts.Length < 2) return "usage: clickin ROWTEXT||KEYREGEX [T]";
                var rowRe = new Regex(parts[0], RegexOptions.IgnoreCase);
                var keyRe = new Regex(parts[1], RegexOptions.IgnoreCase);
                Control? target = null;
                bool InRow(Control c)
                {
                    Node? a = c.GetParent();
                    for (int up = 0; up < 3 && a != null; up++, a = a.GetParent())
                        if (FindText(a)) return true;
                    return false;
                    bool FindText(Node n)
                    {
                        foreach (var ch in n.GetChildren())
                        {
                            if (ch is UiNode u && u.IsVisibleInTree() && rowRe.IsMatch(u.PlainText)) return true;
                            if (FindText(ch)) return true;
                        }
                        return false;
                    }
                }
                if (!await Until(t, () => (target = Buttons().FirstOrDefault(b => keyRe.IsMatch(b.Key) && InRow(b.Control)).Control) != null))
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
                (Ui.Screens.ListRowsView View, int Row)? hit = null;
                if (!await Until(t, () => (hit = RowHits().FirstOrDefault(x => re.IsMatch(x.Text)) is { View: not null } h ? (h.View, h.Row) : null) != null))
                    return $"no such row ({t}s)";
                // a row below the shown ones: scroll it into view first (the wheel over the list, as a player would)
                var (view, row) = hit!.Value;
                for (int k = 0; k < 400 && !view.RowShown(row); k++)
                {
                    bool down = RowBelow(view, row);
                    DevArgs.SendMouse("wheel", view.GetGlobalRect().GetCenter(), down ? 1 : -1, quiet: true);
                    await Wait(0.05);
                }
                if (!view.RowShown(row))
                    return $"the row cannot be scrolled into view (row {row}, under the mouse: {(GetViewport().GuiGetHoveredControl() is { } hc ? KeyOf(hc) : "nothing")}, bar {(view.Bar is { } vb ? $"enabled={vb.Enabled}" : "none")})";
                at = view.GetGlobalTransform() * view.RowCenter(row);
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

    /// <summary>
    /// `soak DAY [T] [STALL]`: a network adventure game played by a bot on this client until the day is DAY (or the game
    /// ends), every action through the client's own paths: the bot's moves, builds, hires and garrison pick-ups go
    /// through the screen's session (one command per host round trip, SimpleAdventureBot.PlayNetworkTurnSteps); boxes
    /// (level-ups, questions, notices) are answered with their OK / Yes button; End Turn is the E key; every battle the
    /// player is in (neutrals, the other players, defending in their turn) is fought on auto combat. Fails on a desync,
    /// on a day that lasts longer than STALL seconds (default 600) and on a turn of mine that does not end.
    /// Prints `hash adventure day=D desync=False` once per day (equal on every client) and this player's view hash.
    /// </summary>
    async Task<string> Soak(string rest)
    {
        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int day = int.Parse(parts[0]);
        double t = parts.Length > 1 ? double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 3600;
        double stall = parts.Length > 2 ? double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 600;
        var until = Time.GetTicksMsec() + (ulong)(t * 1000);
        var bot = new H5.Adventure.Engine.SimpleAdventureBot();
        IEnumerator<bool>? turn = null;
        int lastDay = -1, turnDay = -1, ends = 0, battles = 0, commands = 0;
        ulong dayStart = Time.GetTicksMsec(), turnStart = 0, lastNote = Time.GetTicksMsec(), windowSince = 0;
        string? refused = null;
        Action<string> onRejected = r => refused = r;
        AdvNet.AdvNetGame? hooked = null;
        try
        {
            while (Time.GetTicksMsec() < until)
            {
                if (LobbyService.Instance.Adventure is not { } g) return "no network adventure game";
                if (hooked != g) { if (hooked != null) hooked.Rejected -= onRejected; g.Rejected += onRejected; hooked = g; }
                if (g.Desynced) return $"desync ({HashLine()})";
                var v = g.Replica.View;
                if (v.Finished) { Say($"soak: the game ended on day {v.Day}"); return ""; }
                var now = Time.GetTicksMsec();
                if (v.Day != lastDay)
                {
                    lastDay = v.Day; dayStart = now;
                    Say($"hash adventure day={v.Day} desync={g.Desynced}");
                    Say($"view day={v.Day} {g.Replica.ViewHash}");
                }
                if (v.Day >= day)
                {
                    Say($"soak: day {v.Day} reached ({commands} commands, {battles} battles)");
                    // leave the map as a player finds it: boxes answered, a visit's window closed
                    for (int i = 0; i < 40 && All<Adventure.AdventureScreen>().FirstOrDefault() is { } open && !CombatScreenUp() && !open.DevIdle; i++)
                    {
                        if (open.DevModal) { if (await DismissNotice()) continue; }
                        else if (open.DevWindowOpen) { Say("soak: closing a window (Escape)"); PressKey(Key.Escape); }
                        await Wait(1.5);
                    }
                    return "";
                }
                if (now - dayStart > stall * 1000)
                    return $"stall: day {v.Day} has lasted {stall}s (my turn {g.Replica.IsMyTurn}, busy {g.Busy}, choice {v.Choice?.Kind ?? "none"} hero {v.Choice?.Hero}, last refusal '{refused}', {HashLine()})";
                if (CombatScreenUp())
                {
                    battles++;
                    Say($"soak: battle {battles} on day {v.Day}");
                    foreach (var step in new[] { "autocombat 900", "combatend 2400", "click =\\s*OK$ 120", "screen AdventureScreen|Adventure 180" })
                        if (await Step(step) is { Length: > 0 } err) return $"battle on day {v.Day}: {step}: {err}";
                    await Wait(1);
                    continue;
                }
                if (All<Adventure.AdventureScreen>().FirstOrDefault() is not { } screen || !screen.IsLoaded) { await Wait(0.5); continue; }
                if (screen.DevModal)
                {
                    // a box over the map: a level-up (also one gained in another player's turn), a question, a notice
                    await Wait(0.5);
                    if (!screen.DevModal) continue;
                    var yes = Buttons().Where(b => !b.Key.Contains("EscMenu")).FirstOrDefault(b => Regex.IsMatch(b.Key, @"/(ButtonOk|ButtonYes|OkButton|YesButton)$", RegexOptions.IgnoreCase)
                                                            || Regex.IsMatch(b.Label, @"(^|\s)(OK|Yes|Accept)\s*$", RegexOptions.IgnoreCase));
                    // else a box of choices (a chest's gold or experience, join or flee): its first choice
                    if (yes.Control == null)
                        yes = Buttons().Where(b => b.Key.Contains("/Dialogs/") && !b.Key.Contains("EscMenu") && !Regex.IsMatch(b.Key + " " + b.Label, @"cancel|close|\bno\b|tooltip|help", RegexOptions.IgnoreCase)).FirstOrDefault();
                    if (yes.Control != null) { Say($"soak: box answered ({yes.Key}={yes.Label.Trim()})"); ClickAt(yes.Control.GetGlobalRect().GetCenter()); }
                    else { Say($"soak: box without a button found, Enter ({screen.DevState})"); PressKey(Key.Enter); }
                    await Wait(0.8);
                    continue;
                }
                if (!(g.Replica.IsMyTurn && !g.Busy && screen.DevIdle))
                {
                    if (now - lastNote > 60000) { lastNote = now; Say($"soak: waiting on day {v.Day} (my turn {g.Replica.IsMyTurn}, busy {g.Busy}, {screen.DevState})"); }
                    // a visit's own window (a dwelling's Hire Creatures, a market, ...) stays until the player closes it: Escape
                    if (screen.DevWindowOpen && !g.Busy) { if (windowSince == 0) windowSince = now; else if (now - windowSince > 15000) { Say($"soak: closing a window (Escape) on day {v.Day}"); PressKey(Key.Escape); windowSince = 0; await Wait(1); } }
                    else windowSince = 0;
                    await Wait(0.25);
                    continue;
                }
                lastNote = now;
                if (turnDay != v.Day)
                {
                    turnDay = v.Day; ends = 0; turnStart = now; refused = null;
                    turn = bot.PlayNetworkTurnSteps(() => g.Replica.Game, g.Replica.MyPlayer).GetEnumerator();
                    var mine = v.Heroes.Where(h => h.Alive && h.Owner == g.Replica.MyPlayer).ToList();
                    Say($"soak: day {v.Day}, my turn: {mine.Count} heroes (levels {string.Join(",", mine.Select(h => h.Level))}), gold {v.Players.FirstOrDefault(p => p.Index == g.Replica.MyPlayer)?.Purse[H5.Adventure.State.Purse.Gold]}");
                }
                if (now - turnStart > stall * 1000) return $"my turn on day {v.Day} did not end in {stall}s (last refusal '{refused}')";
                if (turn != null)
                {
                    var game = g.Replica.Game;
                    var sink = game.CommandSink;
                    int before = commands;
                    game.CommandSink = c => { commands++; Say($"soak: send {c}"); return screen.Session.Apply(c); };
                    bool more;
                    try { more = turn.MoveNext(); }
                    finally { game.CommandSink = sink; }
                    if (!more) turn = null;
                    await Wait(commands > before ? 0.3 : 0.05);
                    continue;
                }
                // End Turn as a player: E; the turn must pass (a refusal, e.g. an unanswered level-up, would hold it for good)
                ends++;
                if (ends > 6) return $"End Turn refused on day {v.Day}: '{refused}' ({HashLine()})";
                Say($"soak: day {v.Day}, end turn" + (ends > 1 ? $" (again: {ends}, last refusal '{refused}')" : ""));
                PressKey(Key.E);
                await Until(20, () => !g.Replica.IsMyTurn || All<Adventure.AdventureScreen>().FirstOrDefault()?.DevModal == true || CombatScreenUp());
            }
            return $"timeout ({t}s), {HashLine()}";
        }
        finally { if (hooked != null) hooked.Rejected -= onRejected; }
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
            return $"adventure day={adv.Replica.View.Day} desync={adv.Desynced}"
                   + (lobby.Started?.Setup is System.Text.Json.Nodes.JsonObject su && su["loaded"]?["hash"] is { } lh ? $" loaded={lh}" : "")
                   + (adv.Replica.Battle is { } b ? $" battle={b.Battle.State.ComputeHash()}" : "");
        if (lobby.Combat is { } c) return $"combat state={c.Battle.State.ComputeHash()} ended={c.Ended} desync={c.Desynced}";
        return "none";
    }

    /// <summary>
    /// `chase` on a battle: null when it is the battle against the other player (a hero on both sides; the script goes on
    /// with it), else a neutral stack on the way fought to the end on auto combat and closed with OK ("" when back on
    /// the map, or the failure).
    /// </summary>
    async Task<string?> NeutralBattle()
    {
        await Wait(1);
        if (ActiveCombat() is not { } c) return null;
        var heroes = c.Battle.State.Heroes;
        // the battle against the other player: one of its heroes (by definition id) is in it
        var others = LobbyService.Instance.Adventure is { } g
            ? g.Replica.View.Heroes.Where(h => h.Owner >= 0 && h.Owner != g.Replica.MyPlayer).Select(h => h.DefId).ToHashSet()
            : new HashSet<string>();
        Say($"chase: battle heroes [{string.Join(", ", heroes.Select(h => h.HeroId))}], the other player's [{string.Join(", ", others)}]");
        // (or two heroes: the other side's may not be in my view yet; neutral stacks have none)
        if (heroes.Any(h => h.HeroId.Length > 0 && others.Contains(h.HeroId)) || heroes.Count(h => h.HeroId.Length > 0) >= 2) return null;
        Say("chase: a neutral stack on the way: auto combat");
        foreach (var step in new[] { "autocombat 600", "combatend 1800", "click =\\s*OK$ 60", "screen AdventureScreen|Adventure 120" })
            if (await Step(step) is { Length: > 0 } err) return $"neutral battle: {step}: {err}";
        await Wait(2);
        return "";
    }

    /// <summary>A message box over the map (a start-of-week notice, an event's text): its OK, as a player clicks it.</summary>
    async Task<bool> DismissNotice()
    {
        var ok = Buttons().FirstOrDefault(b => Regex.IsMatch(b.Key, @"/ButtonOk$", RegexOptions.IgnoreCase)
                                                 || Regex.IsMatch(b.Label, @"(^|\s)OK\s*$", RegexOptions.IgnoreCase));
        if (ok.Control == null) return false;
        Say($"notice: OK ({ok.Key})");
        ClickAt(ok.Control.GetGlobalRect().GetCenter());
        await Wait(1);
        return true;
    }

    readonly HashSet<H5.Adventure.Map.Tile> _chaseTried = new();
    H5.Adventure.Map.Tile? _chaseGoal;

    /// <summary>
    /// Where `chase` walks: the enemy hero once its tile is explored (the click attacks it); else an explored, reachable tile
    /// on the edge of the unexplored, nearest the enemy hero's last known tile (or the mirror of mine: the opponent's start
    /// on a symmetric map), not one tried before (a dead end is left for the next edge).
    /// </summary>
    string? ChaseTarget(AdvNet.AdvNetGame g)
    {
        var v = g.Replica.View;
        var me = g.Replica.MyPlayer;
        var mine = v.Heroes.FirstOrDefault(h => h.Alive && h.Owner == me && !h.Garrisoned);
        if (mine == null || All<Adventure.AdventureScreen>().FirstOrDefault() is not { } screen || g.Replica.Map.Map.Floor(mine.Pos.Floor) is not { } f) return null;
        var world = screen.World;
        var enemy = v.Heroes.FirstOrDefault(h => h.Alive && h.Owner != me && h.Owner >= 0 && !h.Garrisoned && h.Pos.Floor == mine.Pos.Floor);
        if (enemy != null && world.IsExplored(enemy.Pos))
        {
            var route = screen.Session.Game.FindPath(mine, enemy.Pos);
            Say($"chase: enemy hero at {enemy.Pos}, route {(route == null ? "none" : route.Count.ToString())}");
            if (route != null) return "mapclick hero:enemy";
        }
        // the way to a free tile next to the enemy hero (the map is known; only its display is fogged): walk to the
        // furthest explored tile along it, as a player heading there clicks
        if (enemy != null)
        {
            List<H5.Adventure.Map.Tile>? best = null;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = enemy.Pos.X + dx, ny = enemy.Pos.Y + dy;
                    if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= f.Width || ny >= f.Height || f.Blocked[ny * f.Width + nx]) continue;
                    var n = new H5.Adventure.Map.Tile(nx, ny, enemy.Pos.Floor);
                    if (n == mine.Pos) continue;
                    if (screen.Session.Game.FindPath(mine, n, guardRatio: true) is { Count: > 0 } r && (best == null || r.Count < best.Count)) best = r;
                }
            if (best != null)
            {
                // a neutral stack guarding the way: attack it (the walk stops at its zone anyway)
                foreach (var t in best)
                {
                    if (!world.IsExplored(t)) break;
                    if (screen.Session.Game.GuardingMonster(t) is { } guard && world.IsExplored(guard.Pos))
                    {
                        Say($"chase: a guard at {guard.Pos} on the way");
                        return $"mapclick tile:{guard.Pos.X},{guard.Pos.Y},{guard.Pos.Floor}";
                    }
                }
                var step = best.LastOrDefault(world.IsExplored);
                Say($"chase: way to the enemy hero {best.Count} tiles, explored up to {step}");
                if (step != default && step != mine.Pos) return $"mapclick tile:{step.X},{step.Y},{step.Floor}";
            }
            else Say("chase: no way to the enemy hero");
        }
        // the edge tile picked before, until the hero is there (a walk can take days)
        if (_chaseGoal is { } goal && goal != mine.Pos && screen.Session.Game.FindPath(mine, goal, guardRatio: true) is { Count: > 0 })
            return $"mapclick tile:{goal.X},{goal.Y},{goal.Floor}";
        _chaseGoal = null;
        int tx = enemy?.Pos.X ?? f.Width - 1 - mine.Pos.X, ty = enemy?.Pos.Y ?? f.Height - 1 - mine.Pos.Y;
        bool Explored(int x, int y) => x < 0 || y < 0 || x >= f.Width || y >= f.Height || world.IsExplored(new H5.Adventure.Map.Tile(x, y, mine.Pos.Floor));
        var candidates = new List<(int D, bool Edge, H5.Adventure.Map.Tile T)>();
        for (int y = 0; y < f.Height; y++)
            for (int x = 0; x < f.Width; x++)
            {
                var t = new H5.Adventure.Map.Tile(x, y, mine.Pos.Floor);
                if (t == mine.Pos || f.Blocked[y * f.Width + x] || !world.IsExplored(t) || _chaseTried.Contains(t)) continue;
                bool edge = false;
                for (int dy = -1; dy <= 1 && !edge; dy++)
                    for (int dx = -1; dx <= 1 && !edge; dx++)
                        if (!Explored(x + dx, y + dy)) edge = true;
                candidates.Add(((x - tx) * (x - tx) + (y - ty) * (y - ty), edge, t));
            }
        foreach (var (_, _, t) in candidates.OrderBy(c => c.Edge ? 0 : 1).ThenBy(c => c.D).Take(120))
            if (screen.Session.Game.FindPath(mine, t, guardRatio: true) is { Count: > 0 })
            {
                _chaseTried.Add(t);
                _chaseGoal = t;
                return $"mapclick tile:{t.X},{t.Y},{t.Floor}";
            }
        return null;
    }

    static Combat.CombatSession? ActiveCombat() =>
        (((SceneTree)Engine.GetMainLoop()).CurrentScene as Combat.CombatScreen)?.Session ?? LobbyService.Instance.Combat;

    static bool CombatScreenUp() => ((SceneTree)Engine.GetMainLoop()).CurrentScene is Combat.CombatScreen;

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

    static bool RowBelow(Ui.Screens.ListRowsView v, int row)
    {
        for (int r = 0; r < row; r++) if (v.RowShown(r)) return true;
        return false;
    }

    List<(string Text, Ui.Screens.ListRowsView View, int Row)> RowHits()
    {
        var list = new List<(string, Ui.Screens.ListRowsView, int)>();
        foreach (var v in All<Ui.Screens.ListRowsView>())
            for (int r = 0; r < v.RowCount; r++)
                list.Add((string.Join(" | ", v.RowCells(r).Select(UiResources.StripMarkup)), v, r));
        return list;
    }

    List<(string Text, Vector2 At)> Rows()
    {
        var list = new List<(string, Vector2)>();
        foreach (var v in All<Ui.Screens.ListRowsView>())
            for (int r = 0; r < v.RowCount; r++)
                list.Add((string.Join(" | ", v.RowCells(r).Select(UiResources.StripMarkup)), v.GetGlobalTransform() * v.RowCenter(r)));
        // the save lists (drawn rows): the rows shown in their scroll window
        foreach (var v in All<H5Reborn.Save.SavesListView>())
        {
            if (!v.IsVisibleInTree()) continue;
            var clip = v.Container is { } c ? c.GetGlobalRect() : v.GetGlobalRect();
            foreach (var (name, at) in v.RowNames())
                if (v.GetGlobalTransform() * at is var g && clip.HasPoint(g)) list.Add((name, g));
        }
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
