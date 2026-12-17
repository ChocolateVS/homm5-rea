using Godot;

namespace H5Reborn.Ui;

/// <summary>Command-line switches (after `--`) that drive the front end for automated tests.</summary>
public static class DevArgs
{
    public static string? Goto, Name, Connect, CreateRoom;
    public static bool Host, JoinFirst, Ready, AutoStart;
    /// <summary>Multiplayer test switches: `--master=URL`, `--host-online`, `--join-code=CODE`,
    /// `--join-lan-first`, `--net-loopback` (bind hosts/LAN discovery to 127.0.0.1 only, so automated
    /// tests never open the machine's network ports).</summary>
    public static string? Master, JoinCode;
    /// <summary>Online path test switches: `--online-server=URL` (instead of the setting / page origin), `--online-mode=duel|triple|adventure`
    /// (the Channel window's choice, so it does not open).</summary>
    public static string? OnlineServer, OnlineMode;
    public static bool HostOnline, JoinLanFirst, NetLoopback;
    /// <summary>`--dev-start-adjacent`: an adventure room created from the network set-up screen asks for
    /// <c>AdvNetSettings.DevStartAdjacent</c> (side 1's first hero starts next to side 0's: a human-versus-human battle in
    /// one move; test only, tools/online-e2e case `pvp`).</summary>
    public static bool DevStartAdjacent;
    public static int? Preset;
    /// <summary>`--click=x,y@seconds` (repeatable): synthetic left clicks for UI tests.</summary>
    public static readonly List<(Vector2 Pos, double At)> Clicks = new();
    /// <summary>
    /// Further synthetic mouse input for UI tests (repeatable, same `@seconds` timing): `--wheel=x,y,notches`
    /// (positive = down), `--press=x,y` / `--release=x,y` (left button held between them, e.g. scroll-bar arrow or
    /// track repeat), `--dblclick=x,y` (press, release, then a press with the double-click flag as the OS reports the
    /// second click, and its release), `--rpress=x,y` (the right button pressed and held: clicking tooltips), `--move=x,y` (motion, with the left button down while pressed: lever drags), `--key=NAME@s`
    /// (a key press and release, Godot key name such as K or Escape), `--keydown=NAME@s` / `--keyup=NAME@s` (hold / let go).
    /// </summary>
    public static readonly List<(string Op, Vector2 Pos, float Arg, double At)> MouseOps = new();
    public static readonly List<(string Key, double At)> Keys = new();
    /// <summary>Device id of the synthetic mouse events (tells them apart from the OS mouse when debugging input).</summary>
    public const int DeviceId = 0x4835;

    /// <summary>
    /// Test coordinates are the game's own pixels (the screenshot's). Input events carry window pixels, and the window
    /// is not always the game's size: the front end runs at the content scale of the user's display mode (stretch mode
    /// Viewport, e.g. 1920×1080 shown in a 3440×1440 window: ×1.333 plus a 440-pixel bar), so a click given in game pixels
    /// landed elsewhere on the main menu and the duel screens. The root window's final transform maps them back.
    /// </summary>
    public static Vector2 ToWindow(Vector2 p) =>
        Engine.GetMainLoop() is SceneTree t ? t.Root.GetFinalTransform() * p : p;
    static bool _parsed;

    public static void Parse()
    {
        if (_parsed) return;
        _parsed = true;
        foreach (var a in OS.GetCmdlineUserArgs())
        {
            string V(string p) => a[p.Length..];
            if (a.StartsWith("--goto=")) Goto = V("--goto=");
            else if (a.StartsWith("--name=")) Name = V("--name=");
            else if (a.StartsWith("--connect=")) Connect = V("--connect=");
            else if (a.StartsWith("--create-room=")) CreateRoom = V("--create-room=");
            else if (a.StartsWith("--preset=") && int.TryParse(V("--preset="), out var p)) Preset = p;
            else if (a.StartsWith("--click="))
            {
                var parts = V("--click=").Split('@');
                var xy = parts[0].Split(',');
                Clicks.Add((new Vector2(float.Parse(xy[0]), float.Parse(xy[1])),
                    parts.Length > 1 ? double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1));
            }
            else if (a.StartsWith("--wheel=") || a.StartsWith("--press=") || a.StartsWith("--release=") || a.StartsWith("--move=") || a.StartsWith("--dblclick=") || a.StartsWith("--rpress="))
            {
                int eq = a.IndexOf('=');
                var parts = a[(eq + 1)..].Split('@');
                var v = parts[0].Split(',');
                MouseOps.Add((a[2..eq], new Vector2(float.Parse(v[0]), float.Parse(v[1])),
                    v.Length > 2 ? float.Parse(v[2], System.Globalization.CultureInfo.InvariantCulture) : 0,
                    parts.Length > 1 ? double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1));
            }
            else if (a.StartsWith("--key=") || a.StartsWith("--keydown=") || a.StartsWith("--keyup="))
            {
                int eq = a.IndexOf('=');
                var parts = a[(eq + 1)..].Split('@');
                // --keydown= / --keyup= hold or release a key (e.g. Shift around a drag); --key= presses and releases it.
                var prefix = a.StartsWith("--keydown=") ? "+" : a.StartsWith("--keyup=") ? "-" : "";
                Keys.Add((prefix + parts[0], parts.Length > 1 ? double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1));
            }
            else if (a.StartsWith("--master=")) Master = V("--master=");
            else if (a.StartsWith("--join-code=")) JoinCode = V("--join-code=");
            else if (a.StartsWith("--online-server=")) OnlineServer = V("--online-server=");
            else if (a.StartsWith("--online-mode=")) OnlineMode = V("--online-mode=");
            else if (a == "--host-online") { Host = true; HostOnline = true; }
            else if (a == "--join-lan-first") JoinLanFirst = true;
            else if (a == "--net-loopback") NetLoopback = true;
            else if (a == "--dev-start-adjacent") DevStartAdjacent = true;
            else if (a == "--host") Host = true;
            else if (a == "--join-first") JoinFirst = true;
            else if (a == "--ready") Ready = true;
            else if (a == "--autostart") AutoStart = true;
        }
    }

    static bool _scheduled, _held;

    /// <summary>
    /// Starts the `--click=` / `--wheel=` / `--press=` / `--release=` / `--move=` timers once, relative to now:
    /// from the main menu, or once the adventure map is up when the run starts there (`--adventure=`: ten frames after
    /// the map has loaded, so `@seconds` counts from then, not from the process start that `--screenshot-after` uses;
    /// an input timed before a screen opened by another switch, e.g. `--adventure-open=hero`, lands on the map).
    /// </summary>
    public static void ScheduleInput(SceneTree tree, bool fromMenu = false)
    {
        Parse();
        if (_scheduled || fromMenu && OS.GetCmdlineUserArgs().Any(a => a.StartsWith("--adventure="))) return;
        _scheduled = true;
        foreach (var (pos, at) in Clicks)
            tree.CreateTimer(at, processAlways: true, ignoreTimeScale: true).Timeout += () => MainMenu.Click(pos);
        foreach (var (op, pos, arg, at) in MouseOps)
            tree.CreateTimer(at, processAlways: true, ignoreTimeScale: true).Timeout += () => Mouse(op, pos, arg);
        foreach (var (key, at) in Keys)
            tree.CreateTimer(at, processAlways: true, ignoreTimeScale: true).Timeout += () =>
            {
                GD.Print($"[H5] dev input key {key}");
                var code = OS.FindKeycodeFromString(key.TrimStart('+', '-'));
                foreach (var pressed in key[0] == '+' ? new[] { true } : key[0] == '-' ? new[] { false } : new[] { true, false })
                    Input.ParseInputEvent(new InputEventKey { Keycode = code, PhysicalKeycode = code, Pressed = pressed });
            };
    }

    static void Mouse(string op, Vector2 pos, float arg) => SendMouse(op, pos, arg);

    /// <summary>One synthetic mouse operation at game pixel <paramref name="pos"/> (`move`, `press`, `release`,
    /// `dblclick`, `wheel`): the timed switches above and the UI sweep (Dev.UiSweep) use it.</summary>
    public static void SendMouse(string op, Vector2 pos, float arg = 0, bool quiet = false)
    {
        if (!quiet) GD.Print($"[H5] dev input {op} {pos} {arg}");
        pos = ToWindow(pos);
        var mask = _held ? MouseButtonMask.Left : 0;
        Input.ParseInputEvent(new InputEventMouseMotion { Device = DeviceId, Position = pos, GlobalPosition = pos, ButtonMask = mask });
        switch (op)
        {
            case "wheel":
                var button = arg < 0 ? MouseButton.WheelUp : MouseButton.WheelDown;
                for (int i = 0; i < Math.Max(1, (int)Math.Abs(arg)); i++)
                    foreach (var pressed in new[] { true, false })
                        Input.ParseInputEvent(new InputEventMouseButton { Device = DeviceId, Position = pos, GlobalPosition = pos, ButtonIndex = button, Pressed = pressed, Factor = 1 });
                break;
            case "press":
                _held = true;
                Input.ParseInputEvent(new InputEventMouseButton { Device = DeviceId, Position = pos, GlobalPosition = pos, ButtonIndex = MouseButton.Left, Pressed = true, ButtonMask = MouseButtonMask.Left });
                break;
            case "dblclick":
                foreach (var dbl in new[] { false, true })
                {
                    Input.ParseInputEvent(new InputEventMouseButton { Device = DeviceId, Position = pos, GlobalPosition = pos, ButtonIndex = MouseButton.Left, Pressed = true, DoubleClick = dbl, ButtonMask = MouseButtonMask.Left });
                    Input.ParseInputEvent(new InputEventMouseButton { Device = DeviceId, Position = pos, GlobalPosition = pos, ButtonIndex = MouseButton.Left, Pressed = false });
                }
                break;
            case "rpress":
            {
                // The right button pressed and kept down on the window at the place (clicking tooltips, shown while it is
                // held). Off-screen the hover does not last (no OS cursor there), and a window that loses the mouse drops
                // its tooltip: the press is handed to the hovered window after the cursor has left it again.
                Input.FlushBufferedEvents();
                var target = Engine.GetMainLoop() is SceneTree st ? st.Root.GuiGetHoveredControl() : null;
                var away = ToWindow(new Vector2(-10, -10));
                Input.ParseInputEvent(new InputEventMouseMotion { Device = DeviceId, Position = away, GlobalPosition = away });
                Input.FlushBufferedEvents();
                if (!quiet) GD.Print($"[H5] dev input rpress on {target?.GetPath()}");
                target?.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { Device = DeviceId, Position = pos, GlobalPosition = pos, ButtonIndex = MouseButton.Right, Pressed = true, ButtonMask = MouseButtonMask.Right });
                // `--rpress-shot=SECONDS:PATH` (repeatable): the screen SECONDS after the press (a clicking tooltip below or
                // above ToFullTooltipDelay), independent of the load time `--screenshot-after` would have to guess.
                foreach (var a in OS.GetCmdlineUserArgs().Where(a => a.StartsWith("--rpress-shot=")))
                {
                    var v = a["--rpress-shot=".Length..];
                    int c = v.IndexOf(':');
                    if (c <= 0 || !double.TryParse(v[..c], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sec)
                        || Engine.GetMainLoop() is not SceneTree tr) continue;
                    var path = v[(c + 1)..];
                    tr.CreateTimer(sec, processAlways: true, ignoreTimeScale: true).Timeout += () =>
                    {
                        if (tr.Root.GetTexture()?.GetImage() is { } img && !img.IsEmpty()) { img.SavePng(path); GD.Print($"[H5] rpress shot {path}"); }
                    };
                }
                return;
            }
            case "release":
                _held = false;
                Input.ParseInputEvent(new InputEventMouseButton { Device = DeviceId, Position = pos, GlobalPosition = pos, ButtonIndex = MouseButton.Left, Pressed = false });
                break;
        }
        // Which control the event reached (input is flushed first): tells a missed target from a handler that ignored it.
        Input.FlushBufferedEvents();
        if (!quiet && Engine.GetMainLoop() is SceneTree t && t.Root.GuiGetHoveredControl() is { } hit)
            GD.Print($"[H5] dev input {op} reached {hit.GetPath()}");
    }
}