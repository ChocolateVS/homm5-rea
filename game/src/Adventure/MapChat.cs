using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using H5.Core.Ui;
using H5Reborn.Ui;

namespace H5Reborn.Adventure;

/// <summary>
/// The chat line of a network game (UI/MPChatInGame, the exe's in-game chat interface: vtable 00e3c7fc, set-up
/// 0074c0e0). One toggle button minimises the whole block; maximised it shows the output panel and either the
/// activator button or the input panel (0074a2b0). The keys are the adventure screen's enter_chat (Backspace,
/// Ctrl+Enter), chat_to_all / chat_to_team / chat_to_race (Ctrl+A / T / R) — observers added by 0074b2e0.
/// </summary>
public partial class MapChat : Control
{
    /// <summary>Console variables registered by 0074e200 with their built-in values (00f3d248..00f3d250).</summary>
    const float NonFadeSeconds = 300, FadeSeconds = 60, BlinkSeconds = 7;
    /// <summary>Messages kept (0074b5d0 drops the oldest past 0x30).</summary>
    const int MaxItems = 0x30;
    /// <summary>An item at or under this alpha is hidden (00e3c5bc = 10 / 255).</summary>
    const float HiddenAlpha = 10f / 255f;

    /// <summary>A destination: the command typed before the text and the text shown above the edit line.</summary>
    sealed record Channel(string Command, string Input);

    sealed class Item
    {
        public UiNode Node = null!;
        /// <summary>The line's PlayerBtn (0074bc00: made for a line with a sender), null for none.</summary>
        public UiNode? Button;
        /// <summary>The sender's destination (the kind-4 entry 0074b150 finds by the line's sender), null when there is none.</summary>
        public Channel? Sender;
        public float Age;
    }

    readonly UiScreen _ui = new("UI/MPChatInGame/Main.(WindowSimple).xdb");
    readonly Action<string> _send;
    readonly Channel _all, _team, _race;
    readonly List<Channel> _known = new();
    readonly Dictionary<string, Channel> _players = new();
    readonly List<Item> _items = new();
    readonly UiNode? _output, _activator, _toggle, _input, _plain, _prefixed, _prefixView, _blink;
    readonly UiEditLine? _edit;
    readonly (UiWindow Window, Int2 Position, Int2 Size)[] _moved;
    readonly int _prefixShift;
    Channel _channel;
    Channel? _once;
    const string OpenVar = "ui_open_chat_in_game";
    bool _maximized = Options.OptionsStore.GetBool(OpenVar, true), _active, _hasPrefix, _settingText;
    float _blinkLeft;
    int _buttons;
    int _layoutPasses;

    public bool InputActive => _active;
    /// <summary>The next received line (sender, text), or null.</summary>
    public Func<(string From, string Text)?>? Poll;

    /// <param name="send">Sends one line, command included ("/a text").</param>
    /// <param name="players">The other players' names: "/name " talks to one of them.</param>
    /// <param name="minimap">Whether the minimap is shown (picks the toggle's place).</param>
    public MapChat(Action<string> send, IEnumerable<string> players, UiMessageBus keys, bool minimap = true)
    {
        Name = "MapChat";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
        _send = send;
        AddChild(_ui);
        string T(string file) => (UiResources.Instance.Text($"UI/MPChatInGame/{file}.txt") ?? "").Trim('\r', '\n');
        // 0074a8c0 with its flag set appends the separator to a command (the texts are "/a", "/t", "/r", "/").
        _all = new Channel(T("CommandAll") + " ", "");
        _team = new Channel(T("CommandTeam") + " ", T("InputTeam"));
        _race = new Channel(T("CommandRace") + " ", T("InputRace"));
        _known.AddRange(new[] { _all, _team, _race });
        foreach (var name in players)
        {
            var c = new Channel(T("CommandPlayerPrefix") + name + " ", $"{T("InputPlayerPrefix")} {Esc(name)}{T("InputPlayerPostfix")}");
            _known.Add(c);
            _players.TryAdd(name, c);
        }
        _channel = _all;

        _output = _ui.Find("ChatOutputPanel");
        _activator = _ui.Find("ChatInputActivatorBtn");
        _toggle = _ui.Find("ChatToggleBtn");
        _input = _ui.Find("ChatInputPanel");
        _plain = _ui.Find("ChatInputNotPrefixedPanel");
        _prefixed = _ui.Find("ChatInputPrefixedPanel");
        _prefixView = _ui.Find("ChatInputPrefixedPanel/ChatInputPrefixView") ?? _ui.Find("ChatInputPrefixView");
        _blink = _ui.Find("ChatToggleBtn/Blink") ?? _ui.Find("Blink");
        foreach (var place in new[] { "ChatToggleAdventurePlace", "ChatToggleAdventureNoMinimapPlace", "ChatToggleCombatPlace", "ChatToggleCombatNoATBBarPlace" })
            if (_ui.Find(place) is { } p) p.Visible = p.Window.Visible = false;
        if (_output != null)
            foreach (var template in _output.Window.Children)
                if (_ui.NodeOf(template) is { } tn) tn.Visible = template.Visible = false;
        if (_ui.Find("ChatInputPanel/InputBox") is { } box)
        {
            // The data's window is an edit box (IEditBox); one line is all the chat uses.
            _edit = new UiEditLine(box.Window) { Screen = _ui, AnchorRight = 1, AnchorBottom = 1, MaxLength = 200 };
            box.AddChild(_edit);
            _edit.Submitted += _ => Enter();
            _edit.Changed += _ => EditChanged();
            _edit.FocusExited += Cancel;
        }
        _prefixShift = (_prefixed?.Window.Placement.Size.Value.Y ?? 0) - (_plain?.Window.Placement.Size.Value.Y ?? 0);

        // 0074ab60: the block follows the toggle's place on this screen. Every window moves down by the place's
        // distance from the toggle's own position; the output panel grows by it instead, so its top stays.
        var all = new[] { _output, _activator, _toggle, _input, _plain, _prefixed };
        _moved = all.Where(n => n != null).Select(n => (n!.Window, n.Window.Placement.Position.Value, n.Window.Placement.Size.Value)).ToArray();
        SetPlace(minimap ? "ChatToggleAdventurePlace" : "ChatToggleAdventureNoMinimapPlace");

        _ui.Bus.On("chat_input_activate", () => { _active = true; Refresh(); });
        _ui.Bus.On("chat_toggle_maximize", () => Maximize(true));
        _ui.Bus.On("chat_toggle_minimize", () => Maximize(false));
        keys.On("enter_chat", () => { if (!_active) { Maximize(true, refresh: false); _active = true; Refresh(); } });
        keys.On("chat_to_all", () => To(_all));
        keys.On("chat_to_team", () => To(_team));
        keys.On("chat_to_race", () => To(_race));
        _ui.Bus.On("chat_player_selected", (_, source) => PlayerSelected(source));
        Refresh();
    }

    /// <summary>
    /// The combat screen's chat (0054c2f0 → 0074d620, enabled with a live session, placed by vf 0x24(3) = the
    /// ChatToggleCombatPlace window): it reads its keys itself from <paramref name="section"/> (input_a2.cfg combat_screen
    /// holds the same enter_chat / chat_to_* binds as the adventure section); the combat screen's own keys skip Ctrl chords
    /// and Backspace, and the edit line holds the keyboard while it is active.
    /// </summary>
    public static MapChat ForCombat(Action<string> send, IEnumerable<string> players, string section)
    {
        var keys = new UiMessageBus(null);
        var chat = new MapChat(send, players, keys) { _keySection = section, _keys = keys, ZIndex = 50 };
        chat.SetPlace("ChatToggleCombatPlace");
        return chat;
    }

    string? _keySection;
    UiMessageBus? _keys;

    public override void _UnhandledInput(InputEvent e)
    {
        if (_keySection == null || _keys == null || e is not InputEventKey { Pressed: true, Echo: false } k || !IsVisibleInTree()) return;
        bool any = false;
        foreach (var a in Interaction.KeyBindings.Actions(_keySection, k))
            if (a.StartsWith("enter_chat") || a.StartsWith("chat_to_")) any |= _keys.Dispatch(new UiCommand("GameMessage", a), null);
        if (any) GetViewport().SetInputAsHandled();
    }

    public void SetPlace(string placeWindow)
    {
        if (_toggle == null || _ui.Find(placeWindow) is not { } place) return;
        int delta = place.Window.Placement.Position.Value.Y - _moved.First(m => m.Window == _toggle.Window).Position.Y;
        foreach (var (w, pos, size) in _moved)
        {
            bool grows = w == _output?.Window;
            w.Placement = w.Placement.MergedWith(new UiPlacement
            {
                Position = (new Int2(pos.X, pos.Y + delta), true),
                Size = (grows ? new Int2(size.X, size.Y + delta) : size, true),
            });
        }
        _layoutPasses = 2;
        _ui.QueueRelayout();
    }

    /// <summary>chat_to_all / chat_to_team / chat_to_race (0074af10 / 0074afb0 / 0074b050).</summary>
    void To(Channel channel)
    {
        _once = null;
        _channel = channel;
        Maximize(true, refresh: false);
        _active = true;
        Refresh();
    }

    /// <summary>
    /// 0074a960: the toggle state (+0x3c); maximising ends the blink. The state is also written to the console variable
    /// ui_open_chat_in_game (registered by 0074e200 with 1.0 and level 2, the level of the variables the profile's
    /// user_a2.cfg keeps — the chat durations are level 0), and the window starts from it (0074c0e0 / 0074b520).
    /// </summary>
    void Maximize(bool on, bool refresh = true)
    {
        _maximized = on;
        Options.OptionsStore.Store(OpenVar, on ? "1" : "0");
        _blinkLeft = 0;
        if (_blink != null) _blink.Visible = false;
        if (refresh) Refresh();
    }

    /// <summary>Enter in the edit line (0074ac90): the text goes to the current destination; a one-off player
    /// destination ends with it.</summary>
    void Enter()
    {
        if (!_active) return;
        _active = false;
        string text = _edit?.Value ?? "";
        SetEdit("");
        if (text.Length > 0) _send((_once ?? _channel).Command + text);
        _once = null;
        Refresh();
    }

    /// <summary>Esc or the edit line losing the focus (0074ad70 / 0074adf0).</summary>
    void Cancel()
    {
        if (!_active) return;
        _active = false;
        SetEdit("");
        _once = null;
        Refresh();
    }

    /// <summary>chat_input_edit_changed (0074a760 → 0074a580): a known command at the start of the typed text
    /// becomes the destination and is taken out of the text.</summary>
    void EditChanged()
    {
        if (_settingText || _edit == null) return;
        string text = _edit.Value;
        var hit = _known.FirstOrDefault(c => text.StartsWith(c.Command, StringComparison.OrdinalIgnoreCase));
        if (hit == null) return;
        _channel = hit;
        _once = null;
        SetEdit(text[hit.Command.Length..]);
        Refresh();
    }

    void SetEdit(string text)
    {
        if (_edit == null) return;
        _settingText = true;
        _edit.Value = text;
        _settingText = false;
    }

    // A literal '<' would start a tag in markup.
    static string Esc(string s) => s.Replace('<', '‹').Replace('>', '›');

    static void Show(UiNode? n, bool on)
    {
        if (n != null) n.Visible = n.Window.Visible = on;
    }

    /// <summary>0074a4b0 + 0074a2b0: what is shown for the toggle, input and destination states.</summary>
    void Refresh()
    {
        string prefix = (_once ?? _channel).Input;
        _hasPrefix = prefix.Length > 0;
        _prefixView?.SetText(prefix);
        Show(_plain, _maximized && _active && !_hasPrefix);
        Show(_prefixed, _maximized && _active && _hasPrefix);
        _toggle?.SetState(_maximized ? 0 : 1);
        Show(_output, _maximized);
        Show(_activator, _maximized && !_active);
        Show(_input, _maximized && _active);
        if (_active && _edit != null && !_edit.HasFocus()) _edit.GrabFocus();
        else if (!_active && _edit?.HasFocus() == true) _edit.ReleaseFocus();
        _layoutPasses = 2;
        _ui.QueueRelayout();
    }

    /// <summary>
    /// chat_player_selected (the PlayerBtn's reaction, Player.(UISRunReaction).xdb; dispatched by 0074b8f0 to 0074b540):
    /// the line whose button was clicked (matched by the button's name, PlayerBtn%d) is looked up and 0074b150 takes
    /// its sender's player destination (kind 4 with the sender's id) as the one-off destination (+0xec, as a typed
    /// "/name ") and opens the edit line (+0x3d, as chat_input_activate). A sender with no such entry (the local player)
    /// changes nothing.
    /// </summary>
    void PlayerSelected(UiNode? source)
    {
        if (source == null || _items.Find(i => i.Button == source) is not { Sender: { } to }) return;
        GD.Print($"[H5] chat player selected: {source.Name} -> {to.Command.Trim()}");
        _once = to;
        _active = true;
        Refresh();
    }

    /// <summary>A received line (0074b5d0 takes it from the session, 0074bc00 makes its item and plays the sound;
    /// minimised, the toggle blinks for chat_in_game_blink_duration).</summary>
    public void Push(string from, string text)
    {
        // (logged: dev scripts wait for a received line with `log`, the shown line fades out after a while)
        GD.Print($"[chat] {from}: {text}");
        if (_output == null || _output.Window.Find("ChatItemTemplateView") is not { } template) return;
        var node = _ui.Instantiate(template, _output.Window, Int2.Zero);
        node.SetValue("from", Esc(from));
        node.SetValue("text", Esc(text));
        var item = new Item { Node = node, Sender = _players.GetValueOrDefault(from) };
        // 0074bc00: a line with a sender gets a clone of the panel's PlayerBtn at the item's position (vf 0xc), named
        // PlayerBtn%d with the chat's line counter, shown with the line (0074a2b0: item +0x1c). Its size is the
        // template's (16 × 16): the geometry the exe gives it afterwards (vf 0xfc) is not traced.
        if (item.Sender != null && _output.Window.Find("PlayerBtn") is { } btn)
            item.Button = _ui.Instantiate(btn, _output.Window, Int2.Zero, $"PlayerBtn{++_buttons}");
        _items.Add(item);
        while (_items.Count > MaxItems) Drop(0);
        _layoutPasses = 3;
        if (!_maximized)
        {
            _blinkLeft = BlinkSeconds;
            if (_blink != null) _blink.Visible = _blink.Window.Visible = true;
        }
        Audio.AudioSystem.PlayNamed("CHAT_GET_MESSAGE_SOUND");
    }

    void Drop(int index)
    {
        if (_items[index].Button is { } b) _ui.RemoveInstance(b);
        _ui.RemoveInstance(_items[index].Node);
        _items.RemoveAt(index);
    }

    public override void _Process(double delta)
    {
        while (Poll?.Invoke() is { } line) Push(line.From, line.Text);
        if (_blinkLeft > 0 && (_blinkLeft -= (float)delta) <= 0 && _blink != null) _blink.Visible = false;
        foreach (var it in _items)
        {
            // 0074b5d0: full for the non-fade time, then down to nothing over the fade time.
            it.Age += (float)delta;
            float alpha = it.Age <= NonFadeSeconds ? 1 : Math.Clamp(1 - (it.Age - NonFadeSeconds) / FadeSeconds, 0, 1);
            it.Node.Modulate = new Color(1, 1, 1, alpha);
            it.Node.Visible = alpha > HiddenAlpha;
            if (it.Button != null) it.Button.Visible = it.Button.Window.Visible = it.Node.Visible;
        }
        if (_layoutPasses > 0 && _output != null)
        {
            _layoutPasses--;
            // 0074bc00 / 0074a050: newest at the bottom, each above the one after it; what no longer fits the
            // panel goes. With a destination shown the prefixed input panel is taller and the lines start above it.
            int y = _output.Window.Rect.H - (_active && _hasPrefix ? _prefixShift : 0);
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                var w = _items[i].Node.Window;
                y -= w.Rect.H;
                if (y < 0) { for (int k = i; k >= 0; k--) Drop(k); break; }
                w.Placement = w.Placement.MergedWith(new UiPlacement { Position = (new Int2(0, y), true) });
                if (_items[i].Button is { } b) b.Window.Placement = b.Window.Placement.MergedWith(new UiPlacement { Position = (new Int2(0, y), true) });
            }
            _ui.QueueRelayout();
        }
    }
}
