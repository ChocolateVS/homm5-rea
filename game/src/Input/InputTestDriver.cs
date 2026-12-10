using Godot;
using H5Reborn.Adventure;

namespace H5Reborn.Interaction;

/// <summary>
/// Dev/test: `-- --input-test=STEP;STEP;…` replays real input events on the adventure map and saves
/// screenshots, to verify interactions off-screen. Each STEP is `seconds:op[:arg]`, where op is
/// click|dbl|dbl2|rclick (arg = "x,y", "hero", "town", "herolist0", "townlist0") — dbl sends a press,
/// release, then a press flagged as double click like the OS does — key (arg such as "ctrl+1", "t",
/// "escape", "f4"), hero / mentor (hero screen, normal / unlearn mode), meet / meet-own (meeting screen; meet-own
/// first makes another hero the player's), give (arg = artifact id, to the selected hero), drag (arg = "A>B") or
/// ldown / lmove / lup (one step each) for left drags — positions also as "ui:Page/Window" (a window of the open
/// dialogs, mapped through the stretch transform), shot (arg = PNG path), expect (arg = "page=NAME": the hero screen's page, PASS / FAIL), plot (arg = "dx,dy": the selected hero's route to that tile offset). Times are seconds after the map opened.
/// </summary>
public partial class InputTestDriver : Node
{
    readonly AdventureScreen _adv;
    readonly List<(double At, string Op, string Arg)> _steps = new();
    double _t;
    int _next;

    public static void AttachIfRequested(AdventureScreen adv)
    {
        foreach (var a in OS.GetCmdlineUserArgs())
            if (a.StartsWith("--input-test="))
            {
                var d = new InputTestDriver(adv, a["--input-test=".Length..]);
                adv.GetTree().Root.CallDeferred(Node.MethodName.AddChild, d);
                return;
            }
    }

    InputTestDriver(AdventureScreen adv, string script)
    {
        _adv = adv;
        ProcessMode = ProcessModeEnum.Always;
        foreach (var step in script.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = step.Split(':', 3);
            _steps.Add((double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), p[1], p.Length > 2 ? p[2] : ""));
        }
    }

    public override void _Process(double delta)
    {
        // Times count from the map being built (AdventureScreen.IsLoaded), as the summary says: the map is built over
        // frames, and input sent while it builds is lost.
        if (!_adv.IsLoaded) return;
        _t += delta;
        while (_next < _steps.Count && _steps[_next].At <= _t)
        {
            var (_, op, arg) = _steps[_next++];
            try { Run(op, arg); }
            catch (Exception e) { GD.PushError($"[input-test] {op}:{arg} failed: {e}"); }
        }
    }

    void Run(string op, string arg)
    {
        GD.Print($"[input-test] t={_t:0.0} {op} {arg}");
        switch (op)
        {
            case "click": Mouse(Pos(arg), MouseButton.Left, dbl: false); break;
            case "dbl":
                Mouse(Pos(arg), MouseButton.Left, dbl: false);
                Mouse(Pos(arg), MouseButton.Left, dbl: true);
                break;
            case "rclick": Mouse(Pos(arg), MouseButton.Right, dbl: false); break;
            // The second click of a double click alone (after a "click" step, so frames pass in between as with a real mouse).
            case "dbl2": Mouse(Pos(arg), MouseButton.Left, dbl: true); break;
            case "move":
                var mp = Pos(arg);
                Godot.Input.ParseInputEvent(new InputEventMouseMotion { Position = mp, GlobalPosition = mp });
                GetViewport().WarpMouse(mp);
                break;
            // ldown / lmove / lup: a left drag spread over several steps (screenshots while dragging).
            case "ldown":
            case "lup":
                var lp = Pos(arg);
                Godot.Input.ParseInputEvent(new InputEventMouseButton { Position = lp, GlobalPosition = lp, ButtonIndex = MouseButton.Left, Pressed = op == "ldown", ButtonMask = op == "ldown" ? MouseButtonMask.Left : 0 });
                break;
            case "lmove":
                var lm = Pos(arg);
                Godot.Input.ParseInputEvent(new InputEventMouseMotion { Position = lm, GlobalPosition = lm, ButtonMask = MouseButtonMask.Left });
                break;
            case "rdown":
            case "rup":
                var rp = Pos(arg);
                Godot.Input.ParseInputEvent(new InputEventMouseButton { Position = rp, GlobalPosition = rp, ButtonIndex = MouseButton.Right, Pressed = op == "rdown", ButtonMask = op == "rdown" ? MouseButtonMask.Right : 0 });
                break;
            case "key": Key(arg); break;
            case "shot":
                var img = GetViewport().GetTexture().GetImage();
                img.SavePng(arg);
                GD.Print($"[input-test] screenshot {arg}");
                break;
            case "log":
                GD.Print($"[input-test] dialogs={_adv.DialogLayer.GetChildCount()} town={(Town.TownScreen.Current != null)} selected={_adv.SelectedHeroId} hero={(_adv.Session.S.Hero(_adv.SelectedHeroId) is { } lh ? $"{lh.Pos} mp={lh.MovePoints}" : "-")} day={_adv.Session.S.Day}");
                break;
            case "plot":
                var d = arg.Split(',');
                _adv.DevPlot(int.Parse(d[0]), int.Parse(d[1]));
                break;
            // The hero screen in the Memory Mentor's unlearn mode for the selected hero (as visiting the mentor does).
            case "hero": Hero.HeroScreen.Open(_adv, _adv.Session.S.Hero(_adv.SelectedHeroId) ?? _adv.MyHeroes().First()); break;
            // Artifact tests: `give:ARTIFACT_ID` gives one to the selected hero (GiveArtefact rules), `meet` opens the
            // meeting screen (AdventureScreen.MeetTest), `drag:A>B` presses at A, moves to B and releases there.
            case "give":
                var gh = _adv.Session.S.Hero(_adv.SelectedHeroId) ?? _adv.MyHeroes().First();
                _adv.Session.Game.ScriptGiveArtifact(gh, arg);
                break;
            // `perk:SKILL_ID` (tooltip screenshots): the selected hero knows that perk.
            case "perk":
                (_adv.Session.S.Hero(_adv.SelectedHeroId) ?? _adv.MyHeroes().First()).Perks.Add(arg);
                break;
            case "meet": _adv.MeetTest(); break;
            // `meet-own`: as meet, but another hero is first made the player's and moved onto the selected hero's tile.
            case "meet-own":
                var mh = _adv.Session.S.Hero(_adv.SelectedHeroId) ?? _adv.MyHeroes().First();
                var mo = _adv.MyHeroes().FirstOrDefault(x => x.Id != mh.Id)
                    ?? _adv.Session.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner >= 0 && x.Owner != mh.Owner);
                if (mo == null) { GD.Print("[input-test] meet-own: no other hero"); break; }
                (mo.Owner, mo.Pos, mo.InTown, mo.Garrisoned) = (mh.Owner, mh.Pos, -1, false);
                Hero.HeroScreen.OpenMeeting(_adv, mh, mo);
                break;
            case "drag":
                // Spread over frames (events parsed in one frame are merged): press, two moves, release.
                var ends = arg.Split('>');
                _steps.InsertRange(_next, new[] { (_t, "ldown", ends[0]), (_t + 0.15, "lmove", ends[1]), (_t + 0.3, "lmove", ends[1]), (_t + 0.45, "lup", ends[1]) });
                break;
            case "mentor": Hero.HeroScreen.OpenMentor(_adv, _adv.Session.S.Hero(_adv.SelectedHeroId) ?? _adv.MyHeroes().First()); break;
            case "quit": GetTree().Quit(); break;
            // `expect:page=NAME` (regression checks): the page the open hero screen shows (Army, Inventory, Skills, Abilities,
            // Biography), logged as PASS / FAIL — e.g. after `click:ui:Bookmarks_HeroSingle/Skills` (user report: only the first
            // page of the hero screen worked).
            case "expect":
                var kv = arg.Split('=', 2);
                if (kv[0] == "page")
                {
                    var shown = FindHeroScreen(GetTree().Root)?.CurrentPage;
                    GD.Print($"[input-test] expect page {kv[1]}: {(shown == kv[1] ? "PASS" : "FAIL")} (shown {shown ?? "no hero screen"})");
                }
                break;
        }
    }

    static Hero.HeroScreen? FindHeroScreen(Node n)
    {
        if (n is Hero.HeroScreen h && h.IsInsideTree() && !h.IsQueuedForDeletion()) return h;
        foreach (var c in n.GetChildren()) if (FindHeroScreen(c) is { } f) return f;
        return null;
    }

    Vector2 Pos(string arg)
    {
        var cam = _adv.World.Camera;
        switch (arg)
        {
            case "hero":
                var h = _adv.Session.S.Hero(_adv.SelectedHeroId) ?? _adv.MyHeroes().First();
                return cam.UnprojectPosition(_adv.World.TileCenter(h.Pos) + Vector3.Up * 0.8f);
            case "town":
                var t = _adv.MyTowns().First();
                return cam.UnprojectPosition(_adv.World.TileCenter(t.Pos) + Vector3.Up * 1.5f);
            case "monster":
                var hh = _adv.Session.S.Hero(_adv.SelectedHeroId) ?? _adv.MyHeroes().First();
                var mon = _adv.Session.Map.Objects.Where(o => o.Kind == H5.Adventure.Map.ObjectKind.Monster && o.Pos.Floor == hh.Pos.Floor
                        && !(_adv.Session.S.Objects.TryGetValue(o.Index, out var os) && os.Removed))
                    .OrderBy(o => Math.Abs(o.Pos.X - hh.Pos.X) + Math.Abs(o.Pos.Y - hh.Pos.Y)).First();
                _adv.World.Camera.CenterOn(mon.Pos);
                return cam.UnprojectPosition(_adv.World.TileCenter(mon.Pos) + Vector3.Up * 0.8f);
            case var s when s.StartsWith("herolist") || s.StartsWith("townlist"):
                int i = int.Parse(s[8..]);
                var col = _adv.Hud.Screen.Find($"TownHeroPanel/Item_{i + 1:00}");
                var btn = col?.FindChild(s.StartsWith("hero") ? "HeroBtn" : "TownBtn", true, false) as Control;
                return btn != null ? btn.GetGlobalRect().GetCenter() : Vector2.Zero;
            // `ui:Page/Window` (or `ui:Window`): the centre of that window in the open dialogs (e.g. ui:HeroPage_Self/Slot_1).
            case var u when u.StartsWith("ui:"):
                Node? cur = _adv.DialogLayer;
                foreach (var name in u[3..].Split('/')) cur = cur?.FindChild(name, true, false);
                // Screens outside the dialog layer (the town and its sub-screens): search the whole tree.
                if (cur == null) { cur = GetTree().Root; foreach (var name in u[3..].Split('/')) cur = cur?.FindChild(name, true, false); }
                if (cur is not Control uc) { GD.Print($"[input-test] {u}: not found"); return Vector2.Zero; }
                // Input events are in window pixels: map the window's canvas centre through the stretch transform.
                var at = GetViewport().GetFinalTransform() * uc.GetGlobalRect().GetCenter();
                GD.Print($"[input-test] {u} = {uc.GetPath()} {uc.GetGlobalRect()} visible={uc.IsVisibleInTree()} -> {at}");
                return at;
            default:
                var xy = arg.Split(',');
                return new Vector2(float.Parse(xy[0]), float.Parse(xy[1]));
        }
    }

    void Mouse(Vector2 pos, MouseButton button, bool dbl)
    {
        var motion = new InputEventMouseMotion { Position = pos, GlobalPosition = pos };
        Godot.Input.ParseInputEvent(motion);
        Godot.Input.ParseInputEvent(new InputEventMouseButton { Position = pos, GlobalPosition = pos, ButtonIndex = button, Pressed = true, DoubleClick = dbl, ButtonMask = button == MouseButton.Left ? MouseButtonMask.Left : MouseButtonMask.Right });
        Godot.Input.ParseInputEvent(new InputEventMouseButton { Position = pos, GlobalPosition = pos, ButtonIndex = button, Pressed = false });
    }

    void Key(string arg)
    {
        var parts = arg.ToLowerInvariant().Split('+');
        var ev = new InputEventKey { Pressed = true };
        foreach (var p in parts)
        {
            switch (p)
            {
                case "ctrl": ev.CtrlPressed = true; break;
                case "shift": ev.ShiftPressed = true; break;
                case "alt": ev.AltPressed = true; break;
                default: ev.Keycode = OS.FindKeycodeFromString(p.Length == 1 ? p.ToUpperInvariant() : char.ToUpperInvariant(p[0]) + p[1..]); break;
            }
        }
        // A lone character also types (edit lines read the event's Unicode).
        if (arg.Length == 1) ev.Unicode = arg[0];
        else if (arg == "space") ev.Unicode = ' ';
        Godot.Input.ParseInputEvent(ev);
        var up = (InputEventKey)ev.Duplicate();
        up.Pressed = false;
        Godot.Input.ParseInputEvent(up);
    }
}
