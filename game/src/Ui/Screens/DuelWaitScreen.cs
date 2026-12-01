using System.Text.Json.Nodes;
using Godot;
using H5.Net;
using H5.Core.Ui;
using H5Reborn.Ui.Net;

namespace H5Reborn.Ui.Screens;

/// <summary>
/// UI/MPDMWait, "Duel options": both players' portraits and names, the presets
/// table, room chat, and Start Game (host) / Ready (guest) / Cancel. Backed by the
/// lobby server's room state; preset picks travel as per-player options.
/// The presets grid ends with the random entry when there is more than one preset, as on the hot-seat screen
/// (<see cref="Combat.HotseatDuelScreen"/>): the network screen's own page runs the same pick (00736320, from the
/// screen's frame update 00739e00 — the copy of the hot-seat 00730ba0 on the screen's +0x184 side): a page not yet
/// random is marked random and rolls FUN_00b25910() % presets once (00746480(0, 0, 1), 007465d0); a random page keeps
/// its roll. Both players' pages are drawn by 00745ca0, which shows random_big for a random page. Ours sends the
/// rolled preset with a "random" flag in the player's options, so the peer shows random_big too and the battle uses
/// the roll. UNVERIFIED: the page state's network form (CSetPresets&lt;CHeroInfoView::SState&gt;) is not traced field by field.
/// </summary>
public partial class DuelWaitScreen : UiScreen
{
    readonly ChatLogView _log = new();
    readonly PresetGridView? _grid;
    readonly TextureRect _hostFace = Face(), _clientFace = Face();
    readonly UiWindow? _heroView;
    bool _autoStartPending = DevArgs.AutoStart;

    public DuelWaitScreen() : base("UI/MPDMWait.(WindowScreen).xdb")
    {
        foreach (var n in new[] { "tripleView_host", "tripleView_client", "time_pressing", "time_pressing_text", "ComboBoxPanel", "dndicon" })
            SetVisible(n, false);
        if (Find("combatturnspeed_text")?.GetParent() is Control speed) speed.Visible = false;
        if (Find("locked") is { } locked) locked.Enabled = false;

        if (Find("presets_grid") is { } gridNode && Root.Find("line_template") is { } template && Root.Find("presets_table_back") is { } back)
        {
            _heroView = Root.Find("tripleView_host");
            _grid = new PresetGridView(template, back.Rect.H, Find("table_slider") as UiScrollBar, _heroView);
            _grid.Position = new Vector2(template.Rect.X - gridNode.Window.Rect.X, template.Rect.Y - gridNode.Window.Rect.Y);
            gridNode.AddChild(_grid);
            _grid.Picked += Pick;
        }
        Find("host_info/icon")?.AddChild(_hostFace);
        Find("client_info/icon")?.AddChild(_clientFace);
        Find("MPCommonChatLog")?.AddChild(_log);
        if (Find("chatinput") is UiEditLine chat)
            chat.Submitted += text =>
            {
                if (text.Trim().Length == 0) return;
                LobbyService.Instance.Send(new Chat(0, text));
                chat.Value = "";
            };

        Bus.On("start", StartOrReady);
        Bus.On("back", Leave);
    }

    static TextureRect Face() => new()
    {
        AnchorRight = 1, AnchorBottom = 1,
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        MouseFilter = MouseFilterEnum.Ignore,
    };

    public override void _Ready()
    {
        base._Ready();
        var lobby = LobbyService.Instance;
        lobby.MessageReceived += OnMessage;
        lobby.Disconnected += OnDisconnected;
        if (DevArgs.Preset is { } p) { DevArgs.Preset = null; Pick(p); }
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

    static int? PresetOf(RoomPlayer? p) => p?.Options?["preset"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
    static bool RandomOf(RoomPlayer? p) => p?.Options?["random"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>The grid's cell for a player's pick: the random cell for a random page.</summary>
    static int? CellOf(RoomPlayer? p) => RandomOf(p) ? PresetGridView.RandomIndex : PresetOf(p);

    void OnMessage(Message m)
    {
        switch (m)
        {
            case RoomState: UpdateRoom(); break;
            case Chat c:
                var from = LobbyService.Instance.Room?.Players.FirstOrDefault(p => p.PlayerId == c.FromPlayerId)?.Name ?? $"#{c.FromPlayerId}";
                _log.AddChat(from, c.Text);
                H5Reborn.Audio.AudioSystem.PlayNamed("CHAT_GET_MESSAGE_SOUND"); // new chat line (00726630)
                break;
            case ErrorMsg e: _log.AddSystem(e.Text); break;
            case GameStarted gs:
                GD.Print($"[UI] GameStarted side={gs.YourSide} presets={gs.Setup["presets"]?.ToJsonString()}");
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
        var host = room.Players.FirstOrDefault(p => p.IsHost);
        var client = room.Players.FirstOrDefault(p => !p.IsHost);
        Find("host_info/info")?.SetValue("name", ChatLogView.Escape(host?.Name ?? ""));
        Find("client_info/info")?.SetValue("name", ChatLogView.Escape(client?.Name ?? UiResources.Instance.Text("UI/MPDMWait/waiting.txt") ?? ""));
        _hostFace.Texture = RandomOf(host) ? RandomBig() : PresetFace(host, left: true);
        _clientFace.Texture = RandomOf(client) ? RandomBig() : PresetFace(client, left: false);
        SetVisible("host_highlight", PresetOf(host) != null);
        SetVisible("client_highlight", client?.Ready ?? false);

        if (_grid != null)
        {
            _grid.Mine = CellOf(Me);
            _grid.Theirs = CellOf(room.Players.FirstOrDefault(p => p.PlayerId != LobbyService.Instance.PlayerId));
            _grid.Refresh();
        }
        if (Find("creategamebutton") is { } btn)
            btn.SetText(IsHost ? null : Me?.Ready == true ? "Not Ready" : "Ready");

        if (!IsHost && DevArgs.Ready && PresetOf(Me) != null && Me?.Ready == false)
        {
            DevArgs.Ready = false;
            LobbyService.Instance.Send(new SetReady(true));
        }
        if (IsHost && _autoStartPending && room.Players.Count == 2 && room.Players.All(p => p.IsHost || p.Ready) && !room.InProgress)
        {
            _autoStartPending = false;
            StartOrReady();
        }
    }

    static Texture2D? PresetFace(RoomPlayer? p, bool left)
    {
        if (PresetOf(p) is not { } i || i < 0 || i >= DuelPresetList.All.Count) return null;
        var preset = DuelPresetList.All[i];
        return UiResources.Instance.Texture(left ? preset.LeftFace : preset.RightFace);
    }

    /// <summary>00745ca0: a random page's big portrait is the hero view's related texture "random_big".</summary>
    Texture2D? RandomBig() =>
        _heroView != null && _heroView.RelatedTextures.TryGetValue("random_big", out var t) ? UiResources.Instance.Texture(t) : null;

    void Pick(int index)
    {
        if (_grid is { RandomCell: true } && index == PresetGridView.RandomIndex)
        {
            // 00736320: an already random page keeps its roll; FUN_00b25910 is the shared UI generator (ours: Godot's).
            if (RandomOf(Me)) return;
            int roll = (int)(GD.Randi() % (uint)DuelPresetList.All.Count);
            LobbyService.Instance.Send(new SetPlayerOptions(new JsonObject { ["preset"] = roll, ["random"] = true }));
            return;
        }
        LobbyService.Instance.Send(new SetPlayerOptions(new JsonObject { ["preset"] = index }));
        if (index < DuelPresetList.All.Count)
        {
            var p = DuelPresetList.All[index];
            _log.AddSystem(p.HeroName.Length > 0 ? $"{p.Name}: {p.HeroName}, level {p.Level}, {p.Stacks} stacks" : $"{p.Name}: level {p.Level}, {p.Stacks} stacks");
        }
    }

    void StartOrReady()
    {
        var room = LobbyService.Instance.Room;
        if (room == null) return;
        if (!IsHost)
        {
            if (PresetOf(Me) == null) { _log.AddSystem("Choose a hero first."); return; }
            LobbyService.Instance.Send(new SetReady(!(Me?.Ready ?? false)));
            return;
        }
        if (room.Players.Count < 2) { _log.AddSystem("Waiting for an opponent."); return; }
        if (room.Players.Any(p => PresetOf(p) == null)) { _log.AddSystem("Both players must choose a hero."); return; }
        LobbyService.Instance.Send(new StartGame());
    }

    void Leave()
    {
        LobbyService.Instance.LeaveRoom();
        UiNavigator.Goto("lobby");
    }
}
