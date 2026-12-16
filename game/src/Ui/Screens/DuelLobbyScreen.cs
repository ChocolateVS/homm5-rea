using Godot;
using H5.Core.Ui;
using H5.Core.Xdb;
using H5.Net;
using H5.Net.Discovery;
using H5.Net.Master;
using H5Reborn.Ui.Net;

namespace H5Reborn.Ui.Screens;

/// <summary>
/// UI/MPDMLobby, "Duel Mode: Servers list" with the LAN menu (Join / Create /
/// Player Name / Standard Mode / Exit).
///
/// Not connected: the games list is a server browser — games hosted on the local
/// network (found automatically by LAN discovery) and public online games from the
/// configured master server. Join connects to the selected one; Create hosts a game
/// on this computer; the Standard Mode button (relabelled "Connect...") opens the
/// address / join-code dialog. Connected: the list shows that server's game rooms,
/// and joining or creating a room moves to the duel options screen (UI/MPDMWait).
///
/// Online (MultiPlayer → Online, the exe's ubi_com: net mode 1, 00699350): the screen connects to the online server's
/// game server and shows the data's ubi.com menu "Menu" (Join / Create / Profile / Channel / Exit) instead of "MenuLan",
/// as 006f7dc0 picks it by the net mode. The ubi.com login is skipped (documented deviation): the list shows the
/// server's game rooms of the channel picked in the stock Channel window (UI/MPChangeChannel, <see cref="ChannelDialog"/>);
/// the Standard channel uses the stock standard-mode lobby (UI/Lobby, "Standard mode: Servers list").
/// </summary>
public partial class DuelLobbyScreen : UiScreen
{
    abstract record Row;
    sealed record RoomRow(RoomSummary Room) : Row;
    sealed record LanRow(LanGameInfo Game) : Row;
    sealed record OnlineRow(OnlineLobby Lobby) : Row;

    readonly ListRowsView _games;
    readonly ChatLogView _log = new();
    readonly BitmapText _players = new();
    readonly ListRowsView _playerRows;
    List<string> _playerNames = new();
    // 006fec30 / 006fe9d0: view +0x28 — 0 = Player List (the lobby's players), 1 = Friend List.
    int _tab;
    List<Row> _shown = new();
    // The games list's header (LobbyGameSort): sorted button 0 (Name) ascending when the screen opens (006fc330).
    readonly LobbyGameSort.State _sort = new(5);
    readonly LobbyGameSort.Column[] _sortColumns;
    bool _showRunning = true, _showFull = true;
    double _refresh;
    string _lastKey = "";

    /// <summary>
    /// 006fc330: header button i is named by its sorter's column id (006fb360: Name, NumberOfPlayers, Map, MapSize,
    /// Version, Mode, Level, Arena) and gets the list control's related text of that name (UI/Lobby/Main/Games.(WindowListCtrl)
    /// → GamesView.(WindowRelatedTexts)) as its text, and "&lt;name&gt;_Tooltip" as its tooltip.
    /// </summary>
    static string H(LobbyGameSort.Column column) => UiGameRoot.RelatedTextAt(GamesTexts, column.ToString()) ?? "";
    const string GamesTexts = "UI/Lobby/Main/GamesView.(WindowRelatedTexts).xdb";
    const string GamesHeader = "UI/Lobby/Main/Games.(WindowListHeaderShared).xdb";

    readonly bool _online;
    bool _connecting;

    /// <summary>The screen of the Online path's channel: Standard (adventure) games on UI/Lobby, duels on UI/MPDMLobby.</summary>
    static string ScreenFor(bool online) =>
        online && LobbyService.Instance.OnlineChannel == ChannelDialog.Standard ? "UI/Lobby.(WindowScreen).xdb" : "UI/MPDMLobby.(WindowScreen).xdb";

    public DuelLobbyScreen() : this(LobbyService.Instance.OnlineMode) { }

    DuelLobbyScreen(bool online) : base(ScreenFor(online))
    {
        _online = online;
        // 006f7dc0: "MenuLan" in LAN mode (net mode 0), the ubi.com "Menu" otherwise.
        SetVisible("Menu", online);
        SetVisible("MenuLan", !online);

        // UI/Lobby's buttons sort by the column ids 0..4, UI/MPDMLobby's by 0, 6, 7, 5, 4 (006fd940 / 0072d1d0).
        _sortColumns = ScreenFor(online).StartsWith("UI/Lobby.") ? LobbyGameSort.LobbyColumns : LobbyGameSort.DuelLobbyColumns;
        // Column cells of the stock Games panel background (local to the 'Games' window).
        _games = new ListRowsView(new ListRowsView.Column[]
        {
            new(12, 144, H(_sortColumns[0])), new(158, 74, H(_sortColumns[1])), new(234, 186, H(_sortColumns[2])),
            new(422, 104, H(_sortColumns[3])), new(528, 76, H(_sortColumns[4])),
        }, headerY: 33, headerH: 22, rowsY: 57, rowH: 20);
        Find("Games")?.AddChild(_games);
        _games.Bar = ListRowsView.FindBar(Find("Games"));
        _games.RowActivated += _ => Join();
        _games.SetHeaderLook(HeaderWindows("SubHeaderSamples"), HeaderWindows("SortIconDown").FirstOrDefault(),
            HeaderWindows("SortIconUp").FirstOrDefault());
        _games.SetHeaderTooltips(_sortColumns.Take(5).Select(c => UiGameRoot.RelatedTextAt(GamesTexts, c + "_Tooltip")).ToArray(), this);
        _games.HeaderClicked += SortBy;
        Find("MPCommonChatLog")?.AddChild(_log);
        // The Players panel (UI/Lobby/Main/Players, NUI::NLobbyPlayers 006fec30): the PlayersList list control with the
        // columns PlayerNames (130) / PlayerRatings (48) (header at y 34, 17 high; items 21 high), Tab_0 / Tab_1 with
        // their headers PlayerListView / FriendListView.
        _playerRows = new ListRowsView(new ListRowsView.Column[]
        {
            new(0, 130, UiResources.Instance.Text("UI/Lobby/Main/Name.txt") ?? ""),
            new(130, 48, UiResources.Instance.Text("UI/Lobby/Main/PlayerRatings.txt") ?? ""),
        }, headerY: 34, headerH: 17, rowsY: 51, rowH: 21);
        _playerRows.RowActivated += ModifyFriend;
        if (Find("PlayersList") is { } pl)
        {
            pl.AddChild(_playerRows);
            _playerRows.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            pl.AddChild(_players);
            // Ours (no exe counterpart): the connection lines go where the list's items start (below the 17 px header
            // at y 34), inside the two columns (130 + 48), as a name row's text would.
            _players.Position = new Vector2(4, 51);
            _players.Size = new Vector2(130 + 48 - 8, 260);
        }
        foreach (var tab in new[] { "Tab_0", "Tab_1" })
            if (Find(tab) is { } t) t.Clicked += _ => SwitchTab();
        ShowTab();

        if (Find("EditLine") is UiEditLine chat)
            chat.Submitted += text =>
            {
                if (text.Length == 0) return;
                _log.AddSystem("Chat is available once you are in a game room.");
                chat.Value = "";
            };

        // Toggle state 0 enters "show", state 1 "hide"; start from the data's initial states.
        _showRunning = Find("ShowRunningBtn")?.State != 1;
        _showFull = Find("ShowObservableBtn")?.State != 1;

        // No "standard mode" exists here; its button opens the connect (address / join code) dialog.
        foreach (var w in Root.Descendants().Where(w => w.ButtonStates.Any(s => s.OnEnter.Any(c => c.Argument == "standardmode"))))
            Node(w)?.SetText("Connect...");

        // Dev/screenshot hook: H5_LOBBY_SORT=b,b,... clicks those header buttons once the screen is up.
        if (System.Environment.GetEnvironmentVariable("H5_LOBBY_SORT") is { Length: > 0 } clicks)
            Callable.From(() => { foreach (var b in clicks.Split(',')) if (int.TryParse(b, out var i)) SortBy(i); }).CallDeferred();
        Bus.On("join", Join);
        Bus.On("create", Create);
        Bus.On("changename", () => UiNavigator.ShowOverlay(new PlayerNameDialog()));
        Bus.On("standardmode", () => UiNavigator.ShowOverlay(new ConnectDialog()));
        Bus.On("disconnect", Exit);
        // Online menu: Profile (player name, online server and its login) and Channel (the game mode listed).
        Bus.On("profile", () => UiNavigator.ShowOverlay(new OnlineProfileDialog(ConnectOnline)));
        Bus.On("channel", () => UiNavigator.ShowOverlay(new ChannelDialog()));
        Bus.On("show_running", () => { _showRunning = true; Refresh(); });
        Bus.On("hide_running", () => { _showRunning = false; Refresh(); });
        Bus.On("show_observable", () => { _showFull = true; Refresh(); });
        Bus.On("hide_observable", () => { _showFull = false; Refresh(); });
    }

    public override void _Ready()
    {
        base._Ready();
        Audio.MenuAudio.Attach(this, "MP_MAIN_MENU_MUSIC_ID");
        var lobby = LobbyService.Instance;
        lobby.MessageReceived += OnMessage;
        lobby.StatusChanged += OnStatus;
        lobby.Disconnected += OnDisconnected;
        lobby.ErrorRaised += OnError;
        if (DevArgs.Name != null) lobby.SetPlayerName(DevArgs.Name, save: false);
        if (lobby.PendingNotice is { } notice)
        {
            lobby.PendingNotice = null;
            Callable.From(() => Options.MessageBoxes.Message(this, notice.Title, notice.Text, warning: notice.Warning)).CallDeferred();
        }
        if (_online)
        {
            SetHeader();
            if (lobby.Connected) lobby.Send(new ListRooms());
            else ConnectOnline();
            if (lobby.OnlineChannel == null) UiNavigator.ShowOverlay(new ChannelDialog());
            Refresh();
            return;
        }
        lobby.StartLanBrowsing();
        if (lobby.Connected) { lobby.Send(new ListRooms()); return; }
        if (DevArgs.Host) _ = Run(lobby.HostAsync(publishOnline: DevArgs.HostOnline));
        else if (DevArgs.JoinCode != null) _ = Run(lobby.JoinOnlineAsync(DevArgs.JoinCode));
        else if (DevArgs.Connect != null) { var (h, p) = ConnectDialog.ParseAddress(DevArgs.Connect); _ = Run(lobby.ConnectAsync(h, p)); }
        else _log.AddSystem("Games on your network appear below. Use Connect... to join by address or join code.");
        Refresh();
    }

    /// <summary>Online: the stock header of the channel's lobby; the duel lobby's names the 3x3 channel as such.</summary>
    void SetHeader()
    {
        if (LobbyService.Instance.OnlineChannel == ChannelDialog.Triple && Find("HeaderView") is { } h)
            h.SetText($"<h1> {ChannelDialog.ModeName(ChannelDialog.Triple)}: Servers List");
    }

    /// <summary>Online: connects to the online server (asking for its login when it answers 401).</summary>
    async void ConnectOnline()
    {
        var lobby = LobbyService.Instance;
        if (_connecting) return;
        _connecting = true;
        // (the screen can be rebuilt or left while connecting: nothing of it is touched after the await once it is freed)
        bool Gone() => !IsInstanceValid(this) || !IsInsideTree();
        try
        {
            if (!lobby.OnlineConnecting) _log.AddSystem($"Connecting to {lobby.OnlineServer} ...");
            await lobby.ConnectOnlineOnceAsync();
            if (Gone()) return;
            if (lobby.Connected) lobby.Send(new ListRooms());
        }
        catch (UnauthorizedAccessException)
        {
            if (Gone()) return;
            _log.AddSystem("The online server asks for a user name and password.");
            if (UiNavigator.Current == this) UiNavigator.ShowOverlay(new OnlineLoginDialog(ConnectOnline));
        }
        catch (Exception e) { if (Gone()) return; _log.AddSystem(e.Message); OnError("Network", e.Message); }
        finally { if (!Gone()) { _connecting = false; Refresh(); } }
    }

    async Task Run(Task t)
    {
        try { await t; }
        catch (Exception e) { _log.AddSystem(e.Message); OnError("Network", e.Message); }
    }

    public override void _ExitTree()
    {
        var lobby = LobbyService.Instance;
        lobby.MessageReceived -= OnMessage;
        lobby.StatusChanged -= OnStatus;
        lobby.Disconnected -= OnDisconnected;
        lobby.ErrorRaised -= OnError;
        if (!_online) lobby.StopLanBrowsing();
    }

    public override void _Process(double delta)
    {
        var lobby = LobbyService.Instance;
        _refresh += delta;
        if (_refresh > 2 && lobby.Connected && lobby.Room == null)
        {
            _refresh = 0;
            lobby.Send(new ListRooms());
            AskPlayers();
        }
        if (!lobby.Connected && !_online)
        {
            // Browser mode: refresh when the LAN/online lists change.
            var key = string.Join("|", lobby.LanGames.Select(g => g.Id + g.Players + g.OpenRooms))
                      + "#" + string.Join("|", lobby.OnlineLobbies.Select(l => l.Id + l.Players)) + lobby.OnlineError;
            if (key != _lastKey) { _lastKey = key; Refresh(); }
            if (DevArgs.JoinLanFirst && lobby.LanGames.Count > 0)
            {
                DevArgs.JoinLanFirst = false;
                var g = lobby.LanGames[0];
                _ = Run(lobby.ConnectAsync(g.Address, g.Port));
            }
        }
    }

    void OnStatus(string s) => _log.AddSystem(s);
    void OnDisconnected(string reason) { _log.AddSystem($"Disconnected: {reason}"); Refresh(); }

    void OnError(string title, string text)
    {
        if (UiNavigator.Current == this) Adventure.AdvDialogs.Message(this, title, text, null);
    }

    void OnMessage(Message m)
    {
        switch (m)
        {
            case Welcome:
                Refresh();
                AskPlayers();
                if (DevArgs.CreateRoom is { } room)
                {
                    DevArgs.CreateRoom = null;
                    var mode = _online && LobbyService.Instance.OnlineChannel == ChannelDialog.Triple ? "triple" : "duel";
                    LobbyService.Instance.Send(new CreateRoom(room, mode, 2, null, null));
                }
                break;
            case PlayerList:
                Refresh();
                break;
            case RoomList:
                Refresh();
                if (DevArgs.JoinFirst && _shown.OfType<RoomRow>().FirstOrDefault(r => !r.Room.InProgress && r.Room.Players < r.Room.MaxPlayers) is { } first)
                {
                    DevArgs.JoinFirst = false;
                    LobbyService.Instance.Send(new JoinRoom(first.Room.RoomId, null));
                }
                break;
            case RoomState rs when UiNavigator.Current == this:
                UiNavigator.Goto(rs.Mode switch { "adventure" => "advwait", "triple" => "triplewait", _ => "wait" });
                break;
        }
    }

    /// <summary>
    /// A header button (00cb9e50): flips the sorted column's direction or sorts by another; the list is re-sorted and
    /// the selected game scrolled into view (00cba030: the container's selection, vf 0x14, given to vf 0x1c).
    /// </summary>
    void SortBy(int button)
    {
        _sort.Click(button);
        Refresh();
        if (_games.Selected >= 0) _games.ScrollTo(_games.Selected);
    }

    /// <summary>The windows a field of the games list's header (WindowListHeaderShared) refers to, in order.</summary>
    static List<UiWindow?> HeaderWindows(string field)
    {
        var list = new List<UiWindow?>();
        var path = "/" + GamesHeader;
        if (!Game.Instance.Fs.Exists(path) || Game.Instance.Xdb.Load(path).Root?.Element(field) is not { } e) return list;
        foreach (var r in e.Attribute("href") != null ? new[] { e } : e.Elements("Item"))
        {
            var xref = XdbRef.Parse((string?)r.Attribute("href") ?? "", path);
            list.Add(!xref.IsEmpty && Game.Instance.Fs.Exists(xref.Path) ? UiResources.Instance.LoadWindow(xref.Path) : null);
        }
        return list;
    }

    /// <summary>A row's identity (the selection stays on it when the list is rebuilt or re-sorted).</summary>
    static string RowId(Row row) => row switch
    {
        RoomRow { Room: var r } => "room:" + r.RoomId,
        LanRow { Game: var g } => "lan:" + g.Id,
        OnlineRow { Lobby: var l } => "online:" + l.Id,
        _ => "",
    };

    /// <summary>
    /// A row's sort values. The key (006fbd70's tie-break, the game record's first field) is the room id, or the
    /// row's place as listed for LAN games and online lobbies (ours). Our rows have no map, map size, version, mode,
    /// level or arena values (the columns show other data): those columns compare equal and the key decides.
    /// </summary>
    static LobbyGameSort.Entry SortEntry(Row row, int index) => row switch
    {
        RoomRow { Room: var r } => new(r.RoomId, r.Name, r.Players),
        LanRow { Game: var g } => new(index, g.Name, g.Players),
        OnlineRow { Lobby: var l } => new(index, l.Name, l.Players),
        _ => new(index, "", 0),
    };

    void Refresh()
    {
        var lobby = LobbyService.Instance;
        string? selectedId = _games.Selected >= 0 && _games.Selected < _shown.Count ? RowId(_shown[_games.Selected]) : null;
        string Field(string s) => $"<dots><body_bright>{ChatLogView.Escape(s)}";
        string Count(int n, int max) => $"<center><body_bright>{n}<body>/<body_bright>{max}";
        if (lobby.Connected)
        {
            _shown = (lobby.Rooms?.Rooms ?? Array.Empty<RoomSummary>())
                .Where(r => !_online || ChannelDialog.InChannel(r.Mode, lobby.OnlineChannel))
                .Where(r => (_showRunning || !r.InProgress) && (_showFull || r.Players < r.MaxPlayers))
                .Select(r => (Row)new RoomRow(r)).ToList();
        }
        else
        {
            _shown = lobby.LanGames.Select(g => (Row)new LanRow(g))
                .Concat(lobby.OnlineLobbies.Where(l => _showFull || l.Players < l.MaxPlayers).Select(l => (Row)new OnlineRow(l)))
                .ToList();
            // Dev/screenshot hook: H5_LOBBY_DEMO_ROWS=1 lists a few sample games while not connected.
            if (System.Environment.GetEnvironmentVariable("H5_LOBBY_DEMO_ROWS") == "1")
                _shown.AddRange(new[]
                {
                    new RoomSummary(4, "delta duel", "duel", 1, 2, false, false), new RoomSummary(2, "Alpha", "duel", 2, 2, true, true),
                    new RoomSummary(7, "charlie's game", "duel", 1, 2, false, false), new RoomSummary(1, "Bravo", "duel", 1, 2, false, false),
                    new RoomSummary(5, "echo", "duel", 2, 2, false, true),
                }.Select(r => (Row)new RoomRow(r)));
        }
        // 006fc6f0: every game added re-sorts the list by the current column (vf 0xc = 00cba0a0).
        var indexed = _shown.Select((row, i) => (row, entry: SortEntry(row, i))).ToList();
        _shown = LobbyGameSort.Sort(indexed, x => x.entry, _sortColumns[_sort.Sorted], _sort.SortedDirection).Select(x => x.row).ToList();
        _games.SetSortMark(_sort.Sorted, _sort.SortedDirection);
        _games.Select(selectedId == null ? -1 : _shown.FindIndex(r => RowId(r) == selectedId));
        _games.SetRows(_shown.Select(row => row switch
        {
            RoomRow { Room: var r } => new[]
            {
                Field(r.Name + (r.HasPassword ? " *" : "")), Count(r.Players, r.MaxPlayers),
                $"<center>{Field(ChannelDialog.ModeName(r.Mode) + (r.InProgress ? " (running)" : ""))}", $"<center>{Field("-")}", $"<center>{Field("3.1")}",
            },
            LanRow { Game: var g } => new[]
            {
                Field(g.Name), Count(g.Players, Math.Max(g.Players, 8)),
                $"<center>{Field($"LAN ({g.OpenRooms} open)")}", $"<center>{Field(g.Address)}", $"<center>{Field("3.1")}",
            },
            OnlineRow { Lobby: var l } => new[]
            {
                Field(l.Name + (l.HasPassword ? " *" : "")), Count(l.Players, l.MaxPlayers),
                $"<center>{Field("Online duel")}", $"<center>{Field(l.Code)}", $"<center>{Field("3.1")}",
            },
            _ => Array.Empty<string>(),
        }).ToList());

        string info;
        if (lobby.Connected)
        {
            var ping = lobby.PingMs >= 0 ? $"<br><body>Ping: <body_bright>{lobby.PingMs} ms" : "";
            var code = lobby.OnlineCode is { } c ? $"<br><body>Join code: <body_bright>{c}" : "";
            var channel = _online ? $"<br><body>Channel: <body_bright>{ChatLogView.Escape(ChannelDialog.ModeName(lobby.OnlineChannel))}" : "";
            info = $"<body_bright>{ChatLogView.Escape(lobby.PlayerName)}<br><body>{ChatLogView.Escape(lobby.ServerAddress ?? "")}{(lobby.IsHosting ? " (host)" : "")}{ping}{code}{channel}";
        }
        else if (_online)
            info = $"<body_bright>{ChatLogView.Escape(lobby.PlayerName)}<br><body>Online server: {ChatLogView.Escape(lobby.OnlineServer)}"
                   + (_connecting ? "<br><body>Connecting..." : "<br><color=FFFF6040>Not connected");
        else
        {
            var server = string.IsNullOrWhiteSpace(lobby.Settings.MasterUrl) ? "none (set one in Connect...)" : lobby.Settings.MasterUrl!;
            info = $"<body_bright>{ChatLogView.Escape(lobby.PlayerName)}<br><body>Online server: {ChatLogView.Escape(server)}"
                   + (lobby.OnlineError != null ? $"<br><color=FFFF6040>{ChatLogView.Escape(lobby.OnlineError)}" : "");
        }
        _players.Markup = info;
        FillPlayers();
    }

    /// <summary>The server's players of this channel (a LAN lobby: everyone), when the server answers ListPlayers.</summary>
    void AskPlayers()
    {
        var lobby = LobbyService.Instance;
        if (lobby.Connected && lobby.ServerListsPlayers) lobby.Send(new ListPlayers(_online ? lobby.OnlineChannel : null));
    }

    /// <summary>
    /// 006fe9d0: a click on either tab button flips the shown list (+0x28 = +0x28 != 1), refills it (006ffe30) and
    /// shows only the chosen pair (006ff840: tab i's button and header text vf 0x44(i == chosen)) — Tab_0 ("Select
    /// Friend List") and the Player List header for the players, Tab_1 and the Friend List header for the friends.
    /// </summary>
    void SwitchTab()
    {
        _tab = _tab != 1 ? 1 : 0;
        ShowTab();
        FillPlayers();
    }

    void ShowTab()
    {
        SetVisible("Tab_0", _tab == 0);
        SetVisible("PlayerListView", _tab == 0);
        SetVisible("Tab_1", _tab == 1);
        SetVisible("FriendListView", _tab == 1);
    }

    /// <summary>
    /// 006ffe30: the Player List gets the lobby's players (ours: the server's PlayerList answer), the Friend List the
    /// friends (ours: <see cref="FriendList"/>). A row (006ffc40): column 0 the player's name; column 1 the rating
    /// (PlayerRatingItem `value` = the rating, getting_rating "..." while asked, no_rating "N/A") only for entries the
    /// ubi.com ladder rated — none on our servers, so it stays empty. Sorted by the name column with the name sorter's
    /// comparison (006ff950 column 0: 0047b0e0 = strncmp over the shorter length, then the shorter name first — a
    /// case-sensitive byte order, so ordinal here). The sort direction and when the original sorts at all (only after a
    /// header click or always) are GAPs (AUDIT_FRONTEND "Friend List / Player List tabs").
    /// </summary>
    void FillPlayers()
    {
        var lobby = LobbyService.Instance;
        _playerNames = _tab == 0
            ? (lobby.Connected ? lobby.Players?.Players.Select(p => p.Name).ToList() ?? new() : new())
            : FriendList.Load();
        _playerNames.Sort(StringComparer.Ordinal);
        _playerRows.SetRows(_playerNames.Select(n => new[] { "<body>" + ChatLogView.Escape(n), "" }).ToList());
        // Our connection line (name, server, ping, join code, channel) only while no list is shown.
        _players.Visible = _playerNames.Count == 0 && _tab == 0;
    }

    /// <summary>
    /// 00700110 (the list's item listener, CWindowListCtrl +0x1b4 vf 8, called by the list's IClickNotify 00cba370
    /// for a click of kind 2 — ours: a double click): on the Player List a
    /// player not yet a friend (00700310's is-friend check) gets the question add_player_to_friends_header /
    /// add_player_to_friends_text (`name`); on the Friend List remove_player_from_friends_header / _text. Yes →
    /// 00700310 adds / removes; a refused change shows cant_add_player_to_friends / cant_remove_player_from_friends
    /// (006ffa70).
    /// </summary>
    void ModifyFriend(int row)
    {
        if (row < 0 || row >= _playerNames.Count) return;
        var who = _playerNames[row];
        bool add = _tab == 0;
        if (add && FriendList.Contains(who)) return;
        string T(string id) => (UiGameRoot.Text(id) ?? "").Replace("<value=name>", ChatLogView.Escape(who));
        Options.MessageBoxes.YesNo(this, T(add ? "add_player_to_friends_header" : "remove_player_from_friends_header"),
            T(add ? "add_player_to_friends_text" : "remove_player_from_friends_text"), yes =>
            {
                if (!yes) return;
                if (!FriendList.Set(who, add))
                    Options.MessageBoxes.Message(this, "", T(add ? "cant_add_player_to_friends" : "cant_remove_player_from_friends"));
                FillPlayers();
            });
    }

    async void Join()
    {
        var lobby = LobbyService.Instance;
        if (_games.Selected < 0 || _games.Selected >= _shown.Count)
        {
            if (lobby.Connected || _online) _log.AddSystem("Select a game to join.");
            else UiNavigator.ShowOverlay(new ConnectDialog());
            return;
        }
        try
        {
            switch (_shown[_games.Selected])
            {
                case RoomRow { Room: var r }:
                    if (r.HasPassword) UiNavigator.ShowOverlay(new PasswordDialog(r.RoomId));
                    else lobby.Send(new JoinRoom(r.RoomId, null));
                    break;
                case LanRow { Game: var g }:
                    await lobby.ConnectAsync(g.Address, g.Port);
                    break;
                case OnlineRow { Lobby: var l }:
                    await lobby.JoinOnlineAsync(l.Code);
                    break;
            }
        }
        catch (Exception e) { _log.AddSystem(e.Message); OnError("Network", e.Message); }
    }

    async void Create()
    {
        var lobby = LobbyService.Instance;
        if (_online)
        {
            if (!lobby.Connected) { _log.AddSystem("Not connected to the online server."); ConnectOnline(); return; }
            // The channel decides the game type: Standard opens the adventure set-up (scenario, random map or a saved
            // network game), Chess / 3x3 the stock Create Game dialog.
            switch (lobby.OnlineChannel)
            {
                case ChannelDialog.Standard: UiNavigator.Goto("advcreate"); break;
                case ChannelDialog.Duel: UiNavigator.ShowOverlay(new CreateGameDialog(triple: false)); break;
                case ChannelDialog.Triple: UiNavigator.ShowOverlay(new CreateGameDialog(triple: true)); break;
                default: UiNavigator.ShowOverlay(new AdvNet.GameTypeDialog()); break;
            }
            return;
        }
        if (!lobby.Connected)
        {
            try { await lobby.HostAsync(); }
            catch (Exception e) { OnError("Network", e.Message); return; }
        }
        // Standard (adventure map) game or duel, like the original lobby's two game types.
        UiNavigator.ShowOverlay(new AdvNet.GameTypeDialog());
    }

    async void Exit()
    {
        await LobbyService.Instance.DisconnectAsync();
        UiNavigator.Goto("multiplayer");
    }
}
