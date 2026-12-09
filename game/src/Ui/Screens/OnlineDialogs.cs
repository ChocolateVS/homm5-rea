using Godot;
using H5.Net;
using H5Reborn.Ui.Net;

namespace H5Reborn.Ui.Screens;

/// <summary>
/// The stock ubi.com "Available Channels" window (UI/MPChangeChannel: channels table with the columns Name / Mode /
/// Players, Join / Cancel), reached from the online lobby's Channel button. The data's channel modes are Standard
/// (training.txt), Rating and Chess Mode (duel.txt); here a channel is a game mode of the online server: Standard
/// (adventure map: scenario, random map or a saved network game), Chess Mode (duel) and 3x3 Mode (triple duel, the
/// Create Game dialog's triple_heroes label). Rating (ubi.com ladder games) has no counterpart. Players counts the
/// players in the server's rooms of that mode. The window's channel-name line (typing a ubi.com channel name) is hidden.
/// </summary>
public partial class ChannelDialog : UiScreen
{
    public const string Standard = "adventure", Duel = "duel", Triple = "triple";
    static readonly string[] Modes = { Standard, Duel, Triple };

    readonly ListRowsView _table;

    static string Plain(string? markup) => System.Text.RegularExpressions.Regex.Replace(markup ?? "", "<[^>]*>", "").Trim();

    /// <summary>Display name of a room mode / channel (stock texts where the data has one).</summary>
    public static string ModeName(string? mode) => mode switch
    {
        Standard => Plain(UiResources.Instance.Text("UI/MPChangeChannel/training.txt")) is { Length: > 0 } t ? t : "Standard",
        Duel => Plain(UiResources.Instance.Text("UI/MPChangeChannel/duel.txt")) is { Length: > 0 } d ? d : "Chess Mode",
        Triple => Plain(UiResources.Instance.Text("UI/MPDMCreate/TripleHeroes.txt")) is { Length: > 0 } x ? x : "3x3 Mode",
        null => "All",
        _ => mode,
    };

    /// <summary>Rooms listed in a channel (null channel: every room).</summary>
    public static bool InChannel(string roomMode, string? channel) => channel == null || roomMode == channel;

    public ChannelDialog() : base("UI/MPChangeChannel.(WindowScreen).xdb")
    {
        MouseFilter = MouseFilterEnum.Stop;
        SetVisible("channel-name", false);
        string H(string file, string fallback) => UiResources.Instance.Text($"UI/MPChangeChannel/{file}.txt")?.Trim() is { Length: > 0 } t ? t : fallback;
        // Column cells of the stock ChannelsTable background, local to 'channels-table' (297,227).
        _table = new ListRowsView(new ListRowsView.Column[]
        {
            new(0, 190, H("channels-table-name", "<body>Name")), new(193, 100, H("channel-mode-header", "<body>Mode")),
            new(298, 84, H("nplayers", "<body>Players")),
        }, headerY: 0, headerH: 20, rowsY: 24, rowH: 22);
        Find("channels-table")?.AddChild(_table);
        _table.RowActivated += _ => Join();
        Bus.On("join", Join);
        Bus.On("cancel", () => UiNavigator.CloseOverlay(this));
        Fill();
        int current = Array.IndexOf(Modes, LobbyService.Instance.OnlineChannel);
        if (current >= 0) _table.Select(current);
        LobbyService.Instance.MessageReceived += OnMessage;
    }

    public override void _ExitTree() => LobbyService.Instance.MessageReceived -= OnMessage;

    void OnMessage(Message m) { if (m is RoomList) Fill(); }

    void Fill()
    {
        var rooms = LobbyService.Instance.Rooms?.Rooms ?? Array.Empty<RoomSummary>();
        string Cell(string s, bool center = false) => $"{(center ? "<center>" : "")}<body_bright>{ChatLogView.Escape(s)}";
        _table.SetRows(Modes.Select(m => new[]
        {
            Cell(ModeName(m)), Cell(m == Standard ? ModeName(Standard) : ModeName(Duel), true),
            Cell(rooms.Where(r => r.Mode == m).Sum(r => r.Players).ToString(), true),
        }).ToList());
    }

    void Join()
    {
        if (_table.Selected < 0) return;
        var lobby = LobbyService.Instance;
        lobby.SetOnlineChannel(Modes[_table.Selected]);
        UiNavigator.CloseOverlay(this);
        // The Standard channel lists on the standard-mode lobby, the others on the duel lobby: rebuild the screen.
        UiNavigator.Goto("lobby");
    }
}

/// <summary>Places a label above the second edit line of an <see cref="MpdmDialog"/> (as the Connect dialog's "Online server:").</summary>
static class MpdmLabels
{
    public static BitmapText Above(UiEditLine edit, string markup)
    {
        var label = new BitmapText { MouseFilter = Control.MouseFilterEnum.Ignore, Markup = markup };
        edit.GetParent()?.AddChild(label);
        void Place()
        {
            label.Position = edit.Position + new Vector2(0, -21);
            label.Size = new Vector2(edit.Size.X, 18);
        }
        edit.Resized += Place;
        Callable.From(Place).CallDeferred();
        return label;
    }
}

/// <summary>
/// The online lobby's Profile button (the ubi.com profile, UI/MPProfile, has no counterpart): the player name and, on the
/// desktop, the online server's address (user://net_settings.json; empty = the default server). The browser build always
/// uses the server it was loaded from, so the address line is hidden there.
/// </summary>
public partial class OnlineProfileDialog : MpdmDialog
{
    readonly Action _reconnect;

    public OnlineProfileDialog(Action reconnect)
    {
        _reconnect = reconnect;
        var lobby = LobbyService.Instance;
        Header?.SetText("<h3_header>Profile");
        Label?.SetText("<body_bright>Player Name");
        if (NameEdit != null) NameEdit.Value = lobby.PlayerName;
        if (Check != null) Check.Visible = false;
        if (PasswordEdit != null)
        {
            PasswordEdit.Password = false;
            PasswordEdit.Visible = !OperatingSystem.IsBrowser();
            PasswordEdit.Value = lobby.OnlineServer;
            if (PasswordEdit.Visible) MpdmLabels.Above(PasswordEdit, "<body_bright>Online server");
        }
        CreateButton?.SetText("OK");
    }

    protected override void Confirm()
    {
        var lobby = LobbyService.Instance;
        bool rename = (NameEdit?.Value ?? "") != lobby.PlayerName;
        lobby.SetPlayerName(NameEdit?.Value ?? "");
        bool moved = false;
        if (PasswordEdit is { Visible: true } && PasswordEdit.Value.Trim() != lobby.OnlineServer)
        {
            lobby.SetOnlineServer(PasswordEdit.Value);
            moved = true;
        }
        Close();
        // The server learns the name when connecting (Hello): reconnect for a new name or server.
        if ((moved || rename) && lobby.Room == null) _reconnect();
    }
}

/// <summary>
/// Login for an online server behind HTTP basic auth (desktop; the browser asks for it itself when the page loads).
/// The user name and password are typed by the player and stored only in user://net_settings.json.
/// </summary>
public partial class OnlineLoginDialog : MpdmDialog
{
    readonly Action _retry;

    public OnlineLoginDialog(Action retry)
    {
        _retry = retry;
        var lobby = LobbyService.Instance;
        Header?.SetText("<h3_header>Log in");
        Label?.SetText($"<body_bright>User name for {ChatLogView.Escape(lobby.OnlineServer)}");
        if (NameEdit != null) NameEdit.Value = lobby.Settings.OnlineUser ?? "";
        if (Check != null) Check.Visible = false;
        if (PasswordEdit != null)
        {
            PasswordEdit.Password = true;
            PasswordEdit.Visible = true;
            PasswordEdit.Value = "";
            MpdmLabels.Above(PasswordEdit, "<body_bright>Password");
        }
        CreateButton?.SetText("OK");
    }

    protected override void Confirm()
    {
        LobbyService.Instance.SetOnlineLogin(NameEdit?.Value, PasswordEdit?.Value);
        Close();
        _retry();
    }
}
