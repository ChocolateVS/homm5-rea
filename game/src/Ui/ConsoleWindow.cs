using Godot;
using H5.Scripting.Runtime;

namespace H5Reborn.Ui;

/// <summary>
/// The developer console (H5_Game.exe CWindowConsole, UI/Console.(WindowConsole).xdb).
///
/// Opening: the input action show_console (registered by 0x0066e450 → handler 0x00669f50) has no key in the stock
/// input_a2.cfg — the player binds one (the editor documentation: "bind show_console '`'") — and opens the console only
/// while the console variable dev_console_password is "schwinge-des-todes" (set in autoexec_a2.cfg, or by MMH55's
/// startup consoleCmd; MMH55 sets it to "disabled" on multiplayer maps with two or more humans). The handler sends the
/// window's ShowConsole message (MakeVisible: UI_SHOW_WINDOW Console, UI_SET_FOCUS ConsoleEntry, UISMoveTo Console by
/// (0, 240) in 100 ms); pressing it again runs the same sequence backwards.
///
/// Window: background colour 0xFFC0C0C0 (Console/Console.(BackgroundSimpleTexture)), edit line ConsoleEntry 1024 × 30
/// at the top (background 0xFF808080, text 0xFF00FF00, cursor 0xFFFEF2E4, selection 0xFF6A51FF, right space 20); on
/// Return its UIConsoleCommand runs the line (<see cref="GameConsole.Run"/>). Keys (input_a2.cfg, common section):
/// console_run_cmd ENTER / NUM_ENTER, console_prev_cmd UP, console_next_cmd DOWN, console_next_string HOME,
/// console_prev_string END, console_first_string / console_last_string LCTRL + HOME / END (the output scroll).
/// The output's own window (SWindowConsoleOutput) has no data file in the paks: the buffer lines are listed under the
/// edit line in the default font, newest at the bottom (layout not traced).
/// </summary>
public partial class ConsoleWindow : CanvasLayer
{
    public const string Password = "schwinge-des-todes";
    const float Height = 240, MoveTime = 0.1f;

    Control _root = null!;
    LineEdit _edit = null!;
    RichTextLabel _output = null!;
    readonly List<string> _history = new();
    int _historyPos;
    int _scroll;   // lines scrolled up from the newest
    bool _open;
    Tween? _tween;

    public override void _Ready()
    {
        Layer = 120;
        LoadAutoexec();
        _root = new Control { Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };
        _root.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        _root.OffsetTop = -Height;
        _root.OffsetBottom = 0;
        AddChild(_root);
        var bg = new ColorRect { Color = new Color(0xC0C0C0FF), MouseFilter = Control.MouseFilterEnum.Ignore };
        bg.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(bg);
        var editBg = new ColorRect { Color = new Color(0x808080FF), Position = Vector2.Zero, Size = new Vector2(1024, 30), MouseFilter = Control.MouseFilterEnum.Ignore };
        _root.AddChild(editBg);
        _edit = new LineEdit
        {
            Position = Vector2.Zero, Size = new Vector2(1024 - 20, 30), Flat = true,
            CaretBlink = true, ContextMenuEnabled = false,
        };
        _edit.AddThemeColorOverride("font_color", new Color(0x00FF00FF));
        _edit.AddThemeColorOverride("caret_color", new Color(0xFEF2E4FF));
        _edit.AddThemeColorOverride("selection_color", new Color(0x6A51FFFF));
        _edit.TextSubmitted += Submit;
        _root.AddChild(_edit);
        _output = new RichTextLabel { Position = new Vector2(4, 32), Size = new Vector2(1016, Height - 34), BbcodeEnabled = true, ScrollActive = false, ScrollFollowing = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        _output.AddThemeColorOverride("default_color", Colors.Black);
        _root.AddChild(_output);
        GameConsole.LineAdded += _ => Callable.From(Refresh).CallDeferred();
        GameConsole.BindingCommand = Interaction.KeyBindings.ConsoleCommand;
        GameConsole.LogPath ??= System.IO.Path.Combine(ProjectSettings.GlobalizePath("user://"), "console.txt");
    }

    /// <summary>The exe runs profiles/autoexec_a2.cfg at start: its setvar lines set the console variables.</summary>
    void LoadAutoexec()
    {
        try
        {
            var path = H5.Core.IO.InstallPath.ResolveFile(Game.Instance.Install.Root, "profiles", "autoexec_a2.cfg");
            if (path == null || !System.IO.File.Exists(path)) return;
            foreach (var raw in System.IO.File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.StartsWith("setvar", StringComparison.OrdinalIgnoreCase)) BaseLibrary.ExecuteConsoleCommand(line);
            }
        }
        catch (Exception e) { GD.PushWarning($"[H5] console: autoexec_a2.cfg: {e.Message}"); }
    }

    public override void _Input(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } k) return;
        if (Interaction.KeyBindings.Actions(Interaction.KeyBindings.Global, k).Contains("show_console"))
        {
            if (_open || BaseLibrary.ConsoleVar("dev_console_password") == Password) Toggle();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (!_open) return;
        var actions = Interaction.KeyBindings.Actions(Interaction.KeyBindings.Global, k);
        bool handled = true;
        if (actions.Contains("console_prev_cmd")) Recall(-1);
        else if (actions.Contains("console_next_cmd")) Recall(+1);
        else if (actions.Contains("console_first_string")) { _scroll = int.MaxValue; Refresh(); }
        else if (actions.Contains("console_last_string")) { _scroll = 0; Refresh(); }
        else if (actions.Contains("console_next_string")) { _scroll = Math.Max(0, _scroll - 1); Refresh(); }
        else if (actions.Contains("console_prev_string")) { _scroll++; Refresh(); }
        else handled = false;
        if (handled) GetViewport().SetInputAsHandled();
    }

    /// <summary>ShowConsole forward / backward: show + focus + slide down 240 px in 100 ms, or the reverse.</summary>
    public void Toggle()
    {
        _open = !_open;
        _tween?.Kill();
        _tween = CreateTween();
        if (_open)
        {
            _root.Visible = true;
            _edit.GrabFocus();
            _tween.TweenProperty(_root, "position:y", 0f, MoveTime).From(-Height);
            Refresh();
        }
        else
        {
            _edit.ReleaseFocus();
            _tween.TweenProperty(_root, "position:y", -Height, MoveTime);
            _tween.TweenCallback(Callable.From(() => _root.Visible = _open));
        }
    }

    public bool IsOpen => _open;

    void Submit(string text)
    {
        _edit.Clear();
        if (text.Length == 0) return;
        _history.Add(text);
        _historyPos = _history.Count;
        _scroll = 0;
        GameConsole.Run(text);
    }

    void Recall(int step)
    {
        if (_history.Count == 0) return;
        _historyPos = Math.Clamp(_historyPos + step, 0, _history.Count);
        _edit.Text = _historyPos < _history.Count ? _history[_historyPos] : "";
        _edit.CaretColumn = _edit.Text.Length;
    }

    /// <summary>
    /// The buffer's colour tags as BBCode: FUN_008c9750 writes "&lt;color=NAME&gt;" (white red green blue pink grey cyan
    /// yellow brown orange) and FUN_008c9850 "&lt;green&gt;true&lt;white&gt;" / "&lt;red&gt;false&lt;white&gt;".
    /// </summary>
    static string Markup(string line)
    {
        var sb = new System.Text.StringBuilder();
        int open = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '<' && line.IndexOf('>', i) is var e and > 0)
            {
                var tag = line[(i + 1)..e];
                var name = tag.StartsWith("color=") ? tag[6..] : tag;
                if (name is "white" or "red" or "green" or "blue" or "pink" or "grey" or "cyan" or "yellow" or "brown" or "orange")
                {
                    sb.Append("[color=").Append(name == "grey" ? "gray" : name).Append(']');
                    open++;
                    i = e;
                    continue;
                }
            }
            sb.Append(line[i] == '[' ? "[lb]" : line[i].ToString());
        }
        for (; open > 0; open--) sb.Append("[/color]");
        return sb.ToString();
    }

    void Refresh()
    {
        if (!_open) return;
        int rows = Math.Max(1, (int)((Height - 34) / 16));
        string[] lines;
        lock (GameConsole.Lines) lines = GameConsole.Lines.ToArray();
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, lines.Length - rows));
        int end = lines.Length - _scroll, start = Math.Max(0, end - rows);
        _output.Text = string.Join('\n', lines[start..end].Select(Markup));
    }
}
