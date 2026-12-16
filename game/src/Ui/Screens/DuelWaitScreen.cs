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
/// The arena selector is the same CDMScreenView set-up as the hot-seat screen's (00744f60 → 007447f0, called by all four
/// duel screens 00730d90 / 007324e0 / 00736510 / 00737390): DuelArenasTable's arenas, arena_pic / town_pic per pick
/// (00744470), Random_Arena resolved once to an arena with a scene (00743f80). The host's pick travels in the room
/// settings ({"arena", "arena_scene"}), which the start carries to the battle (<see cref="H5.Duel.DuelSession.ArenaOf"/>);
/// the guest's selector follows the host's.
/// </summary>
public partial class DuelWaitScreen : UiScreen
{
    readonly ChatLogView _log = new();
    readonly PresetGridView? _grid;
    readonly TextureRect _hostFace = Face(), _clientFace = Face();
    readonly UiWindow? _heroView;
    readonly TextureRect _arenaPic = Combat.HotseatDuelScreen.Picture(), _townPic = Combat.HotseatDuelScreen.Picture();
    readonly List<Combat.HotseatDuelScreen.ArenaEntry> _arenas = Combat.HotseatDuelScreen.LoadArenas();
    readonly UiComboBox? _arenaCombo;
    readonly CustomPresetsPanel _custom;
    readonly CombatTurnSpeedBlock _speed;
    int _arena = -1;
    bool _autoStartPending = DevArgs.AutoStart;

    public DuelWaitScreen() : base("UI/MPDMWait.(WindowScreen).xdb")
    {
        foreach (var n in new[] { "tripleView_host", "tripleView_client", "time_pressing", "time_pressing_text", "dndicon" })
            SetVisible(n, false);
        if (Find("locked") is { } locked) locked.Enabled = false;
        // 007447f0: the combat turn speed block; the host's pick travels in the room settings ("turn_speed").
        _speed = new CombatTurnSpeedBlock(this);
        _speed.BindRoom(() => IsHost);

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
        Find("arena_pic")?.AddChild(_arenaPic);
        Find("town_pic")?.AddChild(_townPic);
        if (Find("arena_selector") is UiComboBox combo)
        {
            _arenaCombo = combo;
            combo.SetItems(_arenas.Select(a => a.Name), 0);
            combo.SelectionChanged += PickArena;
        }
        // 007447f0 → 0072e280: the custom-presets price panel (ComboBoxPanel), the host's to change (0072dc20).
        _custom = new CustomPresetsPanel(this, "ComboBoxPanel");
        _custom.Changed += PickPrice;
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

    /// <summary>The room's arena index (0 = the table's first, Random_Arena, until the host picks).</summary>
    static int ArenaIndexOf(RoomState room) =>
        room.Settings?["arena"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    /// <summary>00744470: arena_pic = the arena's Pic, town_pic = the screen's related texture of its town type.</summary>
    void ShowArena(int index)
    {
        if (index < 0 || index >= _arenas.Count || index == _arena) return;
        _arena = index;
        var a = _arenas[index];
        _arenaPic.Texture = UiResources.Instance.Texture(a.Pic);
        _townPic.Texture = Root.RelatedTextures.TryGetValue(a.TownType, out var t) ? UiResources.Instance.Texture(t) : null;
        if (_arenaCombo != null && _arenaCombo.Selected != index) _arenaCombo.Select(index, notify: false);
    }

    /// <summary>
    /// The host's pick goes to the room settings with its scene; an arena without a CombatScene (Random_Arena) is resolved
    /// once to a random arena with one (00743f80; the roll is the host's, kept while that arena stays picked).
    /// </summary>
    void PickArena(int index)
    {
        var room = LobbyService.Instance.Room;
        if (room == null || index < 0 || index >= _arenas.Count) return;
        if (!IsHost) { ShowArena(ArenaIndexOf(room)); return; }
        string? scene = _arenas[index].Scene;
        if (scene == null)
        {
            var current = room.Settings?["arena_scene"] is JsonValue cv && cv.TryGetValue<string>(out var cs) ? cs : null;
            var withScene = _arenas.Where(a => a.Scene != null).Select(a => a.Scene!).ToList();
            scene = ArenaIndexOf(room) == index && current != null ? current
                : withScene.Count > 0 ? withScene[(int)(GD.Randi() % (uint)withScene.Count)] : null;
        }
        if (ArenaIndexOf(room) == index && room.Settings?["arena_scene"]?.GetValue<string>() == scene && room.Settings?["arena"] != null) return;
        var settings = room.Settings?.DeepClone() as JsonObject ?? new JsonObject();
        settings["arena"] = index;
        settings["arena_scene"] = scene;
        LobbyService.Instance.Send(new SetRoomSettings(settings));
        ShowArena(index);
    }

    /// <summary>The host's custom-presets range (00744090: on → the selected entry, else (0, 0)) to the room settings.</summary>
    void PickPrice()
    {
        var room = LobbyService.Instance.Room;
        if (room == null) return;
        if (!IsHost) { _custom.Show(CustomPresetsPanel.RangeOf(room.Settings)); return; }
        if (CustomPresetsPanel.RangeOf(room.Settings) == _custom.Range) return;
        var settings = room.Settings?.DeepClone() as JsonObject ?? new JsonObject();
        CustomPresetsPanel.Store(settings, _custom.Range);
        LobbyService.Instance.Send(new SetRoomSettings(settings));
    }

    void UpdateRoom()
    {
        var room = LobbyService.Instance.Room;
        if (room == null) return;
        ShowArena(ArenaIndexOf(room));
        if (_arenaCombo != null) _arenaCombo.Enabled = IsHost;
        _speed.ShowRoom(room, IsHost);
        _custom.Enabled = IsHost && !room.InProgress;
        _custom.Show(CustomPresetsPanel.RangeOf(room.Settings));
        ShowPresetRange(CustomPresetsPanel.RangeOf(room.Settings));
        // The host's first arena (Random_Arena) is resolved as soon as the room is set up.
        if (IsHost && room.Settings?["arena"] == null && _arenas.Count > 0 && !room.InProgress) PickArena(0);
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

    (int Min, int Max) _shownRange;

    /// <summary>
    /// 00739170: a new (min, max) rebuilds the screen's preset list, 007447b0 → 007c56e0(custom = (min, max) ≠ (0, 0)):
    /// (0, 0) = every preset, else the presets with min ≤ price ≤ max (max &lt; 0: no upper bound) that pass the preset
    /// check (H5.Core DuelPresetPrice). 00743d60 keeps an unchanged list (same count, the same preset records in order);
    /// a changed one replaces the grid items (007445d0) and resets both hero pages (007469d0 ×2): the pick (+0xf0) and the
    /// flags +0xc / +0xd cleared, and a list of exactly one preset picks it at once (00746480(0, 0, 0): item 0). Here each
    /// player owns the page of their side, so this screen resets its own pick (options cleared, which also clears Ready).
    /// </summary>
    void ShowPresetRange((int Min, int Max) range)
    {
        if (_grid == null || range == _shownRange) return;
        _shownRange = range;
        var list = range == (0, 0) ? null : H5.Core.Data.DuelPresetPrice.Filter(Game.Instance.Db, range.Min, range.Max);
        if (_grid.Shown.SequenceEqual(list ?? Enumerable.Range(0, DuelPresetList.All.Count).ToList())) return;
        _grid.SetShown(list);
        var shown = _grid.Shown;
        if (shown.Count == 1) { if (PresetOf(Me) != shown[0] || RandomOf(Me)) Pick(shown[0]); }
        else if (Me?.Options is { Count: > 0 }) LobbyService.Instance.Send(new SetPlayerOptions(new JsonObject()));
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

    // A pick sent and not yet echoed in the room state: Ready right after it (a slow link, e.g. the browser through the
    // relay) still counts it; the server gets the pick before the ready on the same connection.
    bool _pickSent;

    void Pick(int index)
    {
        _pickSent = true;
        if (_grid is { RandomCell: true } && index == PresetGridView.RandomIndex)
        {
            // 00736320: an already random page keeps its roll; FUN_00b25910 is the shared UI generator (ours: Godot's).
            if (RandomOf(Me)) return;
            // the roll is over the screen's list (the custom-presets filter narrows it)
            var shown = _grid.Shown;
            int roll = shown[(int)(GD.Randi() % (uint)shown.Count)];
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
            if (PresetOf(Me) == null && !_pickSent) { _log.AddSystem("Choose a hero first."); return; }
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
