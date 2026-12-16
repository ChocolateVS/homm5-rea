using System.Text.Json.Nodes;
using Godot;
using H5.Core.Ui;
using H5.Net;
using H5Reborn.Ui.Net;

namespace H5Reborn.Ui.Screens;

/// <summary>
/// Network triple duel set-up: CMPDMWaitScreen&lt;CTripleHeroesView&gt; (UI/MPDMWait) with CDMMultiplayerHostLogic /
/// CDMMultiplayerClientLogic&lt;CTripleHeroesView&gt;, the room mode "triple" (H5.Duel <c>TripleDuelSessionFactory</c>). The window
/// is the hot-seat one (<see cref="Combat.TripleHotseatDuelScreen"/>): the host's page is tripleView_host, the guest's
/// tripleView_client (00747cc0), host_info / client_info hidden; each player arranges only its own page with the same
/// drag and drop (00747300, 00748290..007483ed) and re-roll of the random slots (00748050), and the page goes to the
/// room as that player's options (CSetPresets&lt;CTripleHeroesView::SState&gt;, serialiser 007415d0); the other page is
/// drawn from the opponent's options. Start (host) / Ready (guest) / Cancel as on the duel screen
/// (<see cref="DuelWaitScreen"/>); the host's start is CStartDMGame&lt;SState&gt; (serialiser 00741c80).
/// UNVERIFIED: the page state's network form field by field; the ready / start rules are the duel screen's.
/// </summary>
public partial class TripleDuelWaitScreen : UiScreen
{
    struct Slot { public bool Set, Random; public int Preset; }

    readonly ChatLogView _log = new();
    readonly PresetGridView? _grid;
    readonly Slot[] _mine = new Slot[3];
    readonly TextureRect[][] _icons = { new TextureRect[3], new TextureRect[3] };
    readonly UiWindow?[] _views = new UiWindow?[2];
    readonly TextureRect _drag = new() { Size = new Vector2(64, 64), MouseFilter = MouseFilterEnum.Ignore, Visible = false, ZIndex = 100 };
    /// <summary>The dragged item: a grid cell (preset index, count = random cell) or one of my slots (−1 − slot).</summary>
    int? _dragging;
    readonly CombatTurnSpeedBlock _speed;

    public TripleDuelWaitScreen() : base("UI/MPDMWait.(WindowScreen).xdb")
    {
        foreach (var n in new[] { "host_info", "client_info", "time_pressing", "time_pressing_text", "ComboBoxPanel", "dndicon" })
            SetVisible(n, false);
        if (Find("locked") is { } locked) locked.Enabled = false;
        // 007447f0 (the triple screens' view too): the combat turn speed block, the host's to change.
        _speed = new CombatTurnSpeedBlock(this);
        _speed.BindRoom(() => IsHost);
        _views[0] = Root.Find("tripleView_host");
        _views[1] = Root.Find("tripleView_client");
        if (Find("presets_grid") is { } gridNode && Root.Find("line_template") is { } template && Root.Find("presets_table_back") is { } back)
        {
            _grid = new PresetGridView(template, back.Rect.H, Find("table_slider") as UiScrollBar, _views[0]);
            _grid.Position = new Vector2(template.Rect.X - gridNode.Window.Rect.X, template.Rect.Y - gridNode.Window.Rect.Y);
            gridNode.AddChild(_grid);
            _grid.Picked += i => { _dragging = i; ShowDrag(); };
        }
        for (int p = 0; p < 2; p++)
            for (int i = 0; i < 3; i++)
            {
                var rect = new TextureRect
                {
                    AnchorRight = 1, AnchorBottom = 1,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    MouseFilter = MouseFilterEnum.Stop,
                };
                int page = p, slot = i;
                rect.GuiInput += e =>
                {
                    if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } && page == MyPage && _mine[slot].Set)
                    { _dragging = -1 - slot; ShowDrag(); rect.AcceptEvent(); }
                };
                _icons[p][i] = rect;
                Find($"{(p == 0 ? "tripleView_host" : "tripleView_client")}/triple_hero_{i}")?.AddChild(rect);
            }
        Find("MPCommonChatLog")?.AddChild(_log);
        if (Find("chatinput") is UiEditLine chat)
            chat.Submitted += text =>
            {
                if (text.Trim().Length == 0) return;
                LobbyService.Instance.Send(new Chat(0, text));
                chat.Value = "";
            };
        AddChild(_drag);
        Bus.On("start", StartOrReady);
        Bus.On("back", Leave);
    }

    public override void _Ready()
    {
        base._Ready();
        var lobby = LobbyService.Instance;
        lobby.MessageReceived += OnMessage;
        lobby.Disconnected += OnDisconnected;
        // 007483f0 → 00748050: the page starts with three random slots.
        Reroll();
        SendMine();
        UpdateRoom();
    }

    public override void _ExitTree()
    {
        LobbyService.Instance.MessageReceived -= OnMessage;
        LobbyService.Instance.Disconnected -= OnDisconnected;
    }

    void OnDisconnected(string reason)
    {
        if (UiNavigator.Current == this) UiNavigator.Goto("lobby");
    }

    RoomPlayer? Me => LobbyService.Instance.Room?.Players.FirstOrDefault(p => p.PlayerId == LobbyService.Instance.PlayerId);
    bool IsHost => Me?.IsHost ?? false;
    /// <summary>00747cc0: page 0 (tripleView_host) is the host's, page 1 (tripleView_client) the guest's.</summary>
    int MyPage => IsHost ? 0 : 1;

    /// <summary>A player's page from its room options (each slot's preset and random flag), or null.</summary>
    static Slot[]? PageOf(RoomPlayer? p)
    {
        if (p?.Options?["triple"] is not JsonArray arr || arr.Count != 3) return null;
        return arr.Select(n => n is JsonObject o && o["preset"] is JsonValue v && v.TryGetValue<int>(out var i)
            ? new Slot { Set = true, Preset = i, Random = (bool?)o["random"] == true } : default).ToArray();
    }

    void OnMessage(Message m)
    {
        switch (m)
        {
            case RoomState: UpdateRoom(); break;
            case Chat c:
                var from = LobbyService.Instance.Room?.Players.FirstOrDefault(p => p.PlayerId == c.FromPlayerId)?.Name ?? $"#{c.FromPlayerId}";
                _log.AddChat(from, c.Text);
                H5Reborn.Audio.AudioSystem.PlayNamed("CHAT_GET_MESSAGE_SOUND");
                break;
            case ErrorMsg e: _log.AddSystem(e.Text); break;
            case GameStarted gs:
                GD.Print($"[UI] triple duel started side={gs.YourSide} pages={gs.Setup["triple"]?.ToJsonString()}");
                if (LobbyService.Instance.Combat is { } combat)
                    Callable.From(() => Combat.CombatScreen.Open(combat)).CallDeferred();
                break;
            case GameEnded ge: _log.AddSystem($"Game ended: {ge.Reason}"); break;
        }
    }

    void UpdateRoom()
    {
        var room = LobbyService.Instance.Room;
        if (room == null) return;
        Find("game_name")?.SetValue("name", ChatLogView.Escape(room.Name));
        _speed.ShowRoom(room, IsHost);
        var host = room.Players.FirstOrDefault(p => p.IsHost);
        var client = room.Players.FirstOrDefault(p => !p.IsHost);
        var pages = new[] { PageOf(host), PageOf(client) };
        pages[MyPage] = _mine;
        for (int p = 0; p < 2; p++)
            for (int i = 0; i < 3; i++) _icons[p][i].Texture = pages[p] is { } page ? SlotTexture(page[i]) : null;
        SetVisible("host_highlight", MyPage == 0);
        SetVisible("client_highlight", MyPage == 1);
        if (_grid != null)
        {
            _grid.Mine = null;
            _grid.Theirs = null;
            _grid.Refresh();
        }
        if (Find("creategamebutton") is { } btn)
            btn.SetText(IsHost ? null : Me?.Ready == true ? "Not Ready" : "Ready");
    }

    static bool Fixed(Slot s) => s.Set && !s.Random;

    /// <summary>00748050: every slot not fixed takes a random preset no fixed slot of the page holds (distinct).</summary>
    void Reroll()
    {
        var pool = Enumerable.Range(0, DuelPresetList.All.Count).Where(p => !_mine.Any(s => Fixed(s) && s.Preset == p)).ToList();
        for (int i = 0; i < 3; i++)
        {
            if (Fixed(_mine[i])) continue;
            if (pool.Count == 0) { _mine[i] = default; continue; }   // 00747660
            int k = (int)(GD.Randi() % (uint)pool.Count);
            _mine[i] = new Slot { Set = true, Random = true, Preset = pool[k] };
            pool.RemoveAt(k);
        }
    }

    /// <summary>CSetPresets&lt;SState&gt;: my page as my room options.</summary>
    void SendMine()
    {
        if (_mine.Any(s => !s.Set)) return;
        LobbyService.Instance.Send(new SetPlayerOptions(new JsonObject
        {
            ["triple"] = new JsonArray(_mine.Select(s => (JsonNode)new JsonObject { ["preset"] = s.Preset, ["random"] = s.Random }).ToArray()),
        }));
    }

    /// <summary>00747300: may the dragged item go onto one of my slots?</summary>
    bool CanDrop(int item)
    {
        if (item < 0) return _mine[-1 - item].Set;
        if (item >= DuelPresetList.All.Count) return true;   // the random cell
        return !_mine.Any(s => Fixed(s) && s.Preset == item);
    }

    /// <summary>The drop (00748290..007483ed) of <see cref="_dragging"/> on my slot <paramref name="target"/> (−1: off the slots).</summary>
    void Drop(int target)
    {
        if (_dragging is not int item) return;
        _dragging = null;
        _drag.Visible = false;
        if (target < 0)
        {
            if (item >= 0) return;
            _mine[-1 - item] = new Slot { Set = true, Random = true };
        }
        else if (!CanDrop(item)) return;
        else if (item < 0)
        {
            int from = -1 - item;
            if (from == target) return;
            (_mine[from], _mine[target]) = (_mine[target], _mine[from]);
        }
        else if (item >= DuelPresetList.All.Count) _mine[target] = new Slot { Set = true, Random = true };
        else
        {
            _mine[target] = new Slot { Set = true, Preset = item };
            var p = DuelPresetList.All[item];
            _log.AddSystem(p.Name + (p.HeroName.Length > 0 ? $" ({p.HeroName}, level {p.Level})" : ""));
        }
        Reroll();
        SendMine();
        UpdateRoom();
    }

    void ShowDrag()
    {
        if (_dragging is not int item) return;
        Texture2D? tex = item < 0 ? SlotTexture(_mine[-1 - item])
            : item >= DuelPresetList.All.Count ? Related("random") : Face(item);
        _drag.Texture = tex;
        _drag.Visible = tex != null;
        _drag.GlobalPosition = GetGlobalMousePosition() - _drag.Size / 2;
    }

    public override void _Input(InputEvent e)
    {
        if (_dragging == null) return;
        if (e is InputEventMouseMotion mm) _drag.GlobalPosition = mm.Position - _drag.Size / 2;
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } mb)
        {
            int target = -1;
            for (int i = 0; i < 3; i++)
                if (_icons[MyPage][i].GetGlobalRect().HasPoint(mb.Position)) target = i;
            Drop(target);
        }
    }

    Texture2D? Related(string name) =>
        _views[0] != null && _views[0]!.RelatedTextures.TryGetValue(name, out var t) ? UiResources.Instance.Texture(t) : null;

    static Texture2D? Face(int preset) =>
        preset >= 0 && preset < DuelPresetList.All.Count ? UiResources.Instance.Texture(DuelPresetList.All[preset].RoundedFace ?? DuelPresetList.All[preset].LeftFace) : null;

    /// <summary>A fixed slot shows its preset's face; a random one the view's related texture "random"; an empty one nothing.</summary>
    Texture2D? SlotTexture(Slot s) => !s.Set ? null : s.Random ? Related("random") : Face(s.Preset);

    void StartOrReady()
    {
        var room = LobbyService.Instance.Room;
        if (room == null) return;
        if (!IsHost)
        {
            if (PageOf(Me) == null) { _log.AddSystem("Choose your heroes first."); return; }
            LobbyService.Instance.Send(new SetReady(!(Me?.Ready ?? false)));
            return;
        }
        if (room.Players.Count < 2) { _log.AddSystem("Waiting for an opponent."); return; }
        if (room.Players.Any(p => PageOf(p) == null)) { _log.AddSystem("Every player needs three heroes."); return; }
        LobbyService.Instance.Send(new StartGame());
    }

    void Leave()
    {
        LobbyService.Instance.LeaveRoom();
        UiNavigator.Goto("lobby");
    }
}
