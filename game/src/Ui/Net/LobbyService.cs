using System.Net;
using System.Text.Json;
using Godot;
using FileAccess = Godot.FileAccess;
using H5.Net;
using H5.Net.Discovery;
using H5.Net.Hosting;
using H5.Net.Master;
using H5.Net.Transport;

namespace H5Reborn.Ui.Net;

/// <summary>
/// Client-side multiplayer session shared by the lobby screens. Owns the NetClient,
/// optionally an in-process <see cref="GameHost"/> (any player can host: LAN beacon,
/// TCP/WebSocket/UDP on one port, optional online listing with a join code), the LAN
/// browser and the online (master server) lobby list. Messages are polled on the main
/// thread every frame.
///
/// Ways to join: pick a LAN game (found automatically), type an IP[:port] or a
/// ws:// / wss:// URL, or enter an online join code (NAT hole punching, falling back
/// to the master's relay).
/// </summary>
public partial class LobbyService : Node
{
    static LobbyService? _instance;

    public static LobbyService Instance
    {
        get
        {
            if (_instance == null || !IsInstanceValid(_instance))
            {
                _instance = new LobbyService { Name = "LobbyService" };
                ((SceneTree)Engine.GetMainLoop()).Root.AddChild(_instance);
            }
            return _instance;
        }
    }

    NetClient? _client;
    GameHost? _host;
    UdpHost? _udp;
    LanBrowser? _lan;
    MasterClient? _master;
    double _onlineRefresh = 999;
    bool _onlineFetching;

    public bool Connected => _client?.Connected ?? false;
    public bool Reconnecting => _client?.Reconnecting ?? false;
    /// <summary>Dev scripts (UiScript `netdrop`): drops the connection as a network failure would (the client redials).</summary>
    internal void DevDropConnection() => _client?.DropTransportForTest();
    public bool IsHosting => _host != null;
    public int PlayerId => _client?.PlayerId ?? 0;
    public int PingMs => _client?.PingMs ?? -1;
    public string PlayerName { get; set; }
    public string? ServerAddress { get; private set; }
    public RoomList? Rooms { get; private set; }
    /// <summary>The server answers <see cref="ListPlayers"/> (its Welcome said so; older servers do not).</summary>
    public bool ServerListsPlayers { get; private set; }
    /// <summary>The last <see cref="PlayerList"/> answer (null before one, or after leaving the server).</summary>
    public PlayerList? Players { get; private set; }
    public RoomState? Room { get; private set; }
    public GameStarted? Started { get; private set; }
    /// <summary>The online join code while this client hosts a published game.</summary>
    public string? OnlineCode => _host?.Online?.Lobby.Code;

    /// <summary>Persistent network settings (user://net_settings.json).</summary>
    public NetSettings Settings { get; private set; }

    /// <summary>LAN games heard recently (empty until <see cref="StartLanBrowsing"/>).</summary>
    public IReadOnlyList<LanGameInfo> LanGames => _lan?.Games ?? Array.Empty<LanGameInfo>();
    /// <summary>Latest online lobby list from the master server (if one is configured).</summary>
    public IReadOnlyList<OnlineLobby> OnlineLobbies { get; private set; } = Array.Empty<OnlineLobby>();
    public string? OnlineError { get; private set; }

    /// <summary>The running networked combat, created as soon as GameStarted arrives so no update is missed.</summary>
    public Combat.NetCombatSession? Combat { get; private set; }

    /// <summary>The running networked adventure game (lobby mode "adventure"), created on GameStarted.</summary>
    public AdvNet.AdvNetGame? Adventure { get; private set; }

    public event Action<Message>? MessageReceived;
    public event Action<string>? StatusChanged;
    public event Action<string>? Disconnected;
    /// <summary>Errors worth a message box (version/data mismatch, lost connection, failed join).</summary>
    public event Action<string, string>? ErrorRaised;

    public LobbyService()
    {
        DevArgs.Parse();
        Settings = NetSettings.Load();
        PlayerName = Settings.PlayerName ?? (System.Environment.UserName is { Length: > 0 } u ? u : "Player");
        if (DevArgs.Master != null) Settings = Settings with { MasterUrl = DevArgs.Master };
    }

    public override void _Process(double delta)
    {
        _client?.Poll();
        _onlineRefresh += delta;
        if (_onlineRefresh > 4 && _lan != null && !_onlineFetching && !string.IsNullOrWhiteSpace(Settings.MasterUrl))
        {
            _onlineRefresh = 0;
            _ = RefreshOnline();
        }
    }

    // ---- browsing ---------------------------------------------------------------------

    /// <summary>Starts LAN discovery and periodic online lobby refresh (while a browser screen is open).</summary>
    public void StartLanBrowsing()
    {
        if (_lan != null) return;
        try
        {
            _lan = DevArgs.NetLoopback
                ? new LanBrowser(new[] { new IPEndPoint(IPAddress.Loopback, LanDiscovery.DefaultPort) }, TimeSpan.FromSeconds(1))
                : new LanBrowser();
        }
        catch (Exception e) { GD.Print($"[net] LAN discovery unavailable: {e.Message}"); }
        _onlineRefresh = 999;
    }

    public async void StopLanBrowsing()
    {
        var lan = _lan;
        _lan = null;
        if (lan != null) await lan.DisposeAsync();
    }

    async Task RefreshOnline()
    {
        _onlineFetching = true;
        try
        {
            OnlineLobbies = await Master().ListAsync(Game.Instance.Install.DataFingerprint());
            OnlineError = null;
        }
        catch (Exception e)
        {
            OnlineLobbies = Array.Empty<OnlineLobby>();
            OnlineError = $"Online lobby list unavailable ({e.Message})";
        }
        finally { _onlineFetching = false; }
    }

    MasterClient Master()
    {
        var uri = MasterClient.ParseAddress(Settings.MasterUrl!);
        if (_master == null || _master.BaseUri != uri) { _master?.Dispose(); _master = new MasterClient(uri); }
        return _master;
    }

    // ---- hosting ----------------------------------------------------------------------

    /// <summary>Hosts a game on this computer (LAN-visible) and connects to it.</summary>
    public async Task HostAsync(int port = ProtocolInfo.DefaultPort, bool publishOnline = false)
    {
        // A browser page cannot listen for connections (no TCP/UDP server sockets): host from the desktop game.
        if (OperatingSystem.IsBrowser()) throw new PlatformNotSupportedException("The browser version cannot host a game. Host it in the desktop game and join it from here (address or ws:// URL).");
        await DisconnectAsync();
        var install = Game.Instance.Install;
        _host = GameHost.Start(new GameHostOptions
        {
            Name = $"{PlayerName}'s server",
            Port = port,
            Bind = DevArgs.NetLoopback ? IPAddress.Loopback : IPAddress.Any,
            Fingerprint = install.DataFingerprint(),
            LanBind = DevArgs.NetLoopback ? new IPEndPoint(IPAddress.Loopback, LanDiscovery.DefaultPort) : null,
        }, new IGameSessionFactory[]
        {
            new H5.Duel.DuelSessionFactory(Game.Instance.Db,
                (a, b, seed) => H5.Adventure.Engine.Adventure.DuelHeroes(H5Reborn.Adventure.AdventureSession.SharedDb, a, b, seed)),
            new H5.Duel.TripleDuelSessionFactory(Game.Instance.Db,
                (a, b, seed) => H5.Adventure.Engine.Adventure.DuelHeroes(H5Reborn.Adventure.AdventureSession.SharedDb, a, b, seed)),
            new H5.AdvNet.AdventureSessionFactory(AdvNet.AdvNetGame.Maps) { SaveSink = () => AdvNet.AdvNetScreens.HostSaveSink },
        }, s => { if (!_exited) GD.Print($"[server] {s}"); });
        var hostPort = _host.Port;
        await ConnectChannelAsync($"127.0.0.1:{hostPort}",
            async ct => await TcpFrameChannel.ConnectAsync("127.0.0.1", hostPort, TimeSpan.FromSeconds(5), ct));
        if (publishOnline) await PublishOnlineAsync(false);
    }

    /// <summary>Lists the hosted game on the configured master server and returns the join code.</summary>
    public async Task<string> PublishOnlineAsync(bool hasPassword, string mode = "duel", int maxPlayers = 2)
    {
        if (_host == null) throw new InvalidOperationException("Not hosting");
        if (string.IsNullOrWhiteSpace(Settings.MasterUrl)) throw new InvalidOperationException("No online server is configured. Set one under Online server.");
        var online = await _host.PublishOnlineAsync(MasterClient.ParseAddress(Settings.MasterUrl), mode, maxPlayers, hasPassword,
            mapPorts: Settings.MapRouterPorts && !DevArgs.NetLoopback);
        StatusChanged?.Invoke($"Online game listed. Join code: {online.Lobby.Code}");
        GD.Print($"[net] online join code {online.Lobby.Code}");
        return online.Lobby.Code;
    }

    // ---- joining ----------------------------------------------------------------------

    /// <summary>
    /// Joins by address: "host", "host:port", "[ipv6]:port" (TCP, falling back to UDP),
    /// or a "ws://" / "wss://" URL (WebSocket, e.g. a server behind a TLS proxy); "http://" / "https://" URLs mean the
    /// same as "ws://" / "wss://".
    /// </summary>
    public async Task ConnectAsync(string host, int port = ProtocolInfo.DefaultPort)
    {
        await DisconnectAsync();
        host = host.Trim();
        if (host.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) host = "wss://" + host["https://".Length..];
        else if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) host = "ws://" + host["http://".Length..];
        bool url = host.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) || host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase);
        if (OperatingSystem.IsBrowser())
        {
            // A page opened over https:// may only open secure wss:// sockets (browsers block ws:// there as mixed
            // content): such a page joins a LAN host through a TLS proxy (docs/WEB_BUILD.md, Multiplayer).
            if (PageIsSecure() && !host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("This page is https: enter the host's wss:// address (a proxy)");
            // No raw TCP/UDP; every host's game port also accepts WebSocket clients (PortSharing), so a plain
            // address becomes ws://host:port/.
            if (!url) { host = $"ws://{host}:{port}/"; url = true; }
        }
        if (url)
        {
            var uri = new Uri(host);
            await ConnectChannelAsync(uri.Authority, async ct => await WebSocketFrameChannel.ConnectAsync(uri, TimeSpan.FromSeconds(8), ct));
            return;
        }
        var h = host.Trim('[', ']');
        await ConnectChannelAsync($"{host}:{port}", async ct =>
        {
            try { return await TcpFrameChannel.ConnectAsync(h, port, TimeSpan.FromSeconds(5), ct); }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // TCP blocked (e.g. only UDP forwarded): try the host's reliable-UDP listener on the same port.
                var addr = (await Dns.GetHostAddressesAsync(h, ct)).First();
                return await Udp(addr.AddressFamily).ConnectAsync(new UdpPath(new IPEndPoint(addr, port)), TimeSpan.FromSeconds(4), ct);
            }
        });
    }

    // ---- online (the hosted server) ---------------------------------------------------

    /// <summary>
    /// The desktop build's default online server: the project's own hosted server (docs/MULTIPLAYER.md, "Online (hosted
    /// server)"). The browser build always uses the origin it was loaded from.
    /// </summary>
    public const string DefaultOnlineServer = "https://h5reborn.int.rowansserver.com";

    /// <summary>
    /// Path on the online server's origin that its reverse proxy forwards to the game server (h5server) whose data matches
    /// this install: `/play/` runs the MMH 5.5 data, `/play-stock/` stock 3.1 (docs/MULTIPLAYER.md "Online (hosted server)").
    /// </summary>
    public static string OnlineGamePath => Game.Instance.Install.IsMmh55 ? "/play/" : "/play-stock/";

    /// <summary>True while the lobby screens run the Online path (MultiPlayer → Online; the exe's ubi_com, net mode 1).</summary>
    public bool OnlineMode { get; private set; }

    /// <summary>The online "channel" chosen in the Channel window: the game mode whose games the lobby lists (null = none yet).</summary>
    public string? OnlineChannel { get; private set; }

    /// <summary>Enters (true: MultiPlayer → Online) or leaves (false: Local Network) the Online path.</summary>
    public void SetOnlineMode(bool on)
    {
        OnlineMode = on;
        if (!on) OnlineChannel = null;
    }

    public void SetOnlineChannel(string? mode) => OnlineChannel = mode;

    /// <summary>
    /// The online server in use: the page's own origin in the browser build; otherwise `--online-server=URL`, then the
    /// "Online server" setting (user://net_settings.json), then <see cref="DefaultOnlineServer"/>.
    /// </summary>
    public string OnlineServer
    {
        get
        {
            if (DevArgs.OnlineServer is { Length: > 0 } dev) return dev;
            if (OperatingSystem.IsBrowser() && PageOrigin() is { Length: > 0 } origin) return origin;
            return string.IsNullOrWhiteSpace(Settings.OnlineServer) ? DefaultOnlineServer : Settings.OnlineServer!;
        }
    }

    /// <summary>
    /// The game server's WebSocket URL for an online server address: http(s) becomes ws(s); an address without a path gets
    /// <see cref="OnlineGamePath"/> (the proxy path), one with a path is used as given; a bare host name means https.
    /// </summary>
    public static Uri OnlineGameUri(string server)
    {
        server = server.Trim();
        if (!server.Contains("://")) server = "https://" + server;
        var b = new UriBuilder(server);
        b.Scheme = b.Scheme.ToLowerInvariant() switch { "https" or "wss" => "wss", _ => "ws" };
        if (b.Uri.IsDefaultPort) b.Port = -1;
        if (b.Path is "" or "/") b.Path = OnlineGamePath;
        b.UserName = ""; b.Password = "";
        return b.Uri;
    }

    /// <summary>
    /// The game server URL with the login: credentials written in the server address win, else the stored online user
    /// name / password go in the user info, which WebSocketFrameChannel sends as an `Authorization: Basic` header.
    /// </summary>
    Uri WithLogin(Uri uri, string server)
    {
        if (OperatingSystem.IsBrowser()) return uri;   // the page sends the credentials it was opened with
        if (Uri.TryCreate(server.Contains("://") ? server : "https://" + server, UriKind.Absolute, out var u) && u.UserInfo.Length > 0)
        {
            var parts = u.UserInfo.Split(':', 2);
            static string Esc(string x) => Uri.EscapeDataString(Uri.UnescapeDataString(x));
            return new UriBuilder(uri) { UserName = Esc(parts[0]), Password = parts.Length > 1 ? Esc(parts[1]) : "" }.Uri;
        }
        if (string.IsNullOrEmpty(Settings.OnlineUser)) return uri;
        return new UriBuilder(uri) { UserName = Uri.EscapeDataString(Settings.OnlineUser), Password = Uri.EscapeDataString(Settings.OnlinePassword ?? "") }.Uri;
    }

    /// <summary>
    /// Connects to the online server's game server over WebSocket (wss through the server's TLS proxy). Throws
    /// <see cref="UnauthorizedAccessException"/> when the server asks for a login (desktop, public URL behind basic auth).
    /// </summary>
    public async Task ConnectOnlineAsync()
    {
        await DisconnectAsync();
        var server = OnlineServer;
        var uri = OnlineGameUri(server);
        if (OperatingSystem.IsBrowser() && PageIsSecure() && uri.Scheme != "wss")
            throw new InvalidOperationException("This page is https: the online server must be a wss:// (https://) address");
        var withLogin = WithLogin(uri, server);
        var label = uri.Host;
        await ConnectChannelAsync(label, async ct => await WebSocketFrameChannel.ConnectAsync(withLogin, TimeSpan.FromSeconds(10), ct));
    }

    Task? _onlineConnect;

    /// <summary>
    /// <see cref="ConnectOnlineAsync"/> shared by the lobby screens: a screen rebuilt while the connection is being made
    /// (the Channel window's choice rebuilds the lobby screen) waits for the same attempt instead of starting another
    /// one, which would drop the first.
    /// </summary>
    public Task ConnectOnlineOnceAsync()
    {
        if (_onlineConnect is { IsCompleted: false } pending) return pending;
        return _onlineConnect = ConnectOnlineAsync();
    }

    /// <summary>True while <see cref="ConnectOnlineOnceAsync"/> is connecting.</summary>
    public bool OnlineConnecting => _onlineConnect is { IsCompleted: false };

    public void SetOnlineServer(string? url)
    {
        url = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        if (url == DefaultOnlineServer) url = null;
        Settings = Settings with { OnlineServer = url };
        Settings.Save();
    }

    /// <summary>Stores the online server's login (user://net_settings.json only; empty user = none).</summary>
    public void SetOnlineLogin(string? user, string? password)
    {
        Settings = Settings with { OnlineUser = string.IsNullOrWhiteSpace(user) ? null : user.Trim(), OnlinePassword = string.IsNullOrEmpty(user) ? null : password };
        Settings.Save();
    }

    /// <summary>Browser: the page's origin ("https://host[:port]"), or null.</summary>
    static string? PageOrigin()
    {
        try { return JavaScriptBridge.Eval("location.origin", false).AsString(); }
        catch (Exception) { return null; }
    }

    /// <summary>Browser: the page was opened over https:// (only wss:// sockets are allowed from it).</summary>
    static bool PageIsSecure()
    {
        try { return JavaScriptBridge.Eval("location.protocol", false).AsString() == "https:"; }
        catch (Exception) { return false; }
    }

    /// <summary>Joins an online game by its join code through the master server.</summary>
    public async Task JoinOnlineAsync(string code)
    {
        await DisconnectAsync();
        if (string.IsNullOrWhiteSpace(Settings.MasterUrl)) throw new InvalidOperationException("No online server is configured. Set one under Online server.");
        var normalized = JoinCodes.Normalize(code);
        if (OperatingSystem.IsBrowser())
        {
            // Browser: no UDP hole punching; the master's WebSocket bridge relays to the lobby's host (WebSocketBridge /ws/join).
            var m = MasterClient.ParseAddress(Settings.MasterUrl);
            var ws = new UriBuilder(m) { Scheme = m.Scheme == "https" ? "wss" : "ws", Path = "/ws/join", Query = "code=" + normalized }.Uri;
            await ConnectChannelAsync($"online game {normalized}", async ct => await WebSocketFrameChannel.ConnectAsync(ws, TimeSpan.FromSeconds(10), ct));
            StatusChanged?.Invoke("Connected through the online relay.");
            return;
        }
        var mc = Master();
        bool relayed = false;
        await ConnectChannelAsync($"online game {normalized}", async ct =>
        {
            var r = await OnlineConnector.ConnectAsync(mc, Udp(System.Net.Sockets.AddressFamily.InterNetwork), normalized, ct: ct);
            relayed = r.Relayed;
            return r.Channel;
        });
        StatusChanged?.Invoke(relayed ? "Connected through the online relay." : "Connected directly (peer to peer).");
    }

    UdpHost Udp(System.Net.Sockets.AddressFamily family) =>
        _udp ??= UdpHost.Bind(new IPEndPoint(
            DevArgs.NetLoopback ? IPAddress.Loopback
            : family == System.Net.Sockets.AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0));

    async Task ConnectChannelAsync(string label, Func<CancellationToken, Task<IFrameChannel>> connector)
    {
        if (_client != null) { await _client.DisposeAsync(); _client = null; }
        var c = new NetClient();
        c.MessageReceived += OnMessage;
        c.Disconnected += reason =>
        {
            Room = null; Rooms = null; Started = null;
            Disconnected?.Invoke(reason);
        };
        c.ConnectionLost += reason => StatusChanged?.Invoke($"Connection lost ({reason}). Reconnecting...");
        c.ConnectionRestored += () => StatusChanged?.Invoke("Reconnected.");
        StatusChanged?.Invoke($"Connecting to {label}...");
        await c.ConnectAsync(connector, PlayerName, Game.Instance.Install.DataFingerprint());
        _client = c;
        ServerAddress = label;
    }

    public async Task DisconnectAsync()
    {
        if (_client != null) { await _client.DisposeAsync(); _client = null; }
        if (_host != null) { await _host.DisposeAsync(); _host = null; }
        if (_udp != null) { await _udp.DisposeAsync(); _udp = null; }
        Room = null; Rooms = null; Players = null; ServerListsPlayers = false; Started = null; ServerAddress = null;
    }

    void OnMessage(Message m)
    {
        switch (m)
        {
            case Welcome w: ServerListsPlayers = w.PlayerList; StatusChanged?.Invoke($"Connected to {w.ServerName}"); Send(new ListRooms()); break;
            case PlayerList pl: Players = pl; break;
            case RoomList rl: Rooms = rl; break;
            case RoomState rs:
                // A state of the room this player has just left, sent before the server took the leave (the other player's
                // update in between): not a room to be in again. It put the player back into the left game's room, so the
                // lobby showed nothing of the games created since (the e2e `pvp` case: the player whose hero died left first).
                if (Room == null && rs.RoomId == _leftRoomId) break;
                // A running game this player left stays left: a late state of it (still queued when the lobby opened, or
                // answering a join from a stale row of the list) is not a room to wait in (netplay soak: the player went
                // to that game's wait screen and was stuck there after "That game no longer exists").
                if (Room == null && rs.InProgress && _leftRunningRooms.Contains(rs.RoomId)) break;
                if (HostLeft(Room, rs)) { HostCanceled(); break; }
                Room = rs;
                // (one line per room change: who is in, ready, host; test scripts and bug reports read it)
                GD.Print($"[net] room {rs.RoomId} '{rs.Name}' {rs.Mode}{(rs.InProgress ? " running" : "")}: "
                    + string.Join(", ", rs.Players.Select(p => $"{p.Name}{(p.IsHost ? " host" : "")}{(p.Ready ? " ready" : "")}")));
                break;
            case GameStarted gs:
                // After a reconnect GameStarted is resent only if the client lost its game state entirely.
                Started = gs;
                if (AdvNet.AdvNetGame.IsAdventure(gs))
                {
                    Combat = null;
                    try { Adventure = new AdvNet.AdvNetGame(gs, cmd => _client?.SendCommand(cmd) ?? 0, () => _client?.PendingCommands ?? 0); }
                    catch (Exception e) { Adventure = null; ErrorRaised?.Invoke("Cannot start the game", e.Message); }
                    break;
                }
                Adventure = null;
                Combat = new Combat.NetCombatSession(Game.Instance.Db, gs,
                    cmd => _client?.SendCommand(cmd) ?? 0, () => _client?.PendingCommands ?? 0);
                break;
            case GameEnded: Started = null; break;
            case ErrorMsg e:
                GD.Print($"[net] server error {e.Code}: {e.Text}");
                StatusChanged?.Invoke(e.Text);
                if (e.Code == "data_mismatch" && OnlineMode)
                ErrorRaised?.Invoke("Cannot join", $"The online server plays other game data than yours ({(Game.Instance.Install.IsMmh55 ? "MMH 5.5" : "stock Tribes of the East 3.1")}). "
                    + "Both data sets have their own server (/play/ for MMH 5.5, /play-stock/ for 3.1); check the Online server in Profile.\n\n" + e.Text);
            else if (e.Code is "version" or "data_mismatch") ErrorRaised?.Invoke("Cannot join", e.Text);
                if (e.Code == "not_in_save") ErrorRaised?.Invoke(LobbyText("NotInSaveHeader", "Error"), NotInSaveText(e.Text));
                break;
        }
        Combat?.OnMessage(m);
        Adventure?.OnMessage(m);
        MessageReceived?.Invoke(m);
    }

    public void Send(Message m)
    {
        if (m is JoinRoom or CreateRoom) _leftRoomId = -1;
        _client?.Send(m);
    }

    /// <summary>The room <see cref="LeaveRoom"/> left last (until the next join / create): its late states are ignored.</summary>
    int _leftRoomId = -1;
    readonly HashSet<int> _leftRunningRooms = new();

    /// <summary>
    /// A message box owed to the player once the lobby screen is up (title, text): the room's host canceled the game.
    /// </summary>
    public (string Title, string Text, bool Warning)? PendingNotice { get; set; }

    /// <summary>The room's host left before the game started (another player is the server's host now).</summary>
    bool HostLeft(RoomState? before, RoomState now)
    {
        if (before == null || before.RoomId != now.RoomId || now.InProgress || before.InProgress) return false;
        var host = before.Players.FirstOrDefault(p => p.IsHost);
        return host != null && host.PlayerId != PlayerId && now.Players.All(p => p.PlayerId != host.PlayerId);
    }

    /// <summary>
    /// In the exe the host is the game's server: when it leaves the wait screen the game is gone and the client logic's
    /// error handler (a virtual of the wait screens' client logics: 0071d690 on UI/MPWait, 0073cbf0 on UI/MPDMWait; code 0 =
    /// the game info is lost) leaves the screen (00710360(3)) and shows error_connecting_header / error_waiting_game_info
    /// ("Error while connecting" / "The host has canceled the game.", UI/Common/MULTIPLAYER_TEXTS) in the message box
    /// 00679150 — with the warning icon on UI/MPWait (00679150(0, 1)), without on UI/MPDMWait (00679150(0, 0)). A dedicated server would hand the room to the next player instead; the client
    /// leaves it too, so the flow stays the exe's.
    /// </summary>
    void HostCanceled()
    {
        GD.Print("[net] the host left the room: the game is canceled");
        bool adventure = Room?.Mode == "adventure";
        LeaveRoom();
        PendingNotice = (AdvNet.AdvWaitScreen.MpText("error_connecting_header"), AdvNet.AdvWaitScreen.MpText("error_waiting_game_info"), adventure);
        if (UiNavigator.Current is Screens.DuelWaitScreen or Screens.TripleDuelWaitScreen or AdvNet.AdvWaitScreen)
            Callable.From(() => UiNavigator.Goto("lobby")).CallDeferred();
    }

    static string LobbyText(string file, string fallback) =>
        Ui.UiResources.Instance.Text($"UI/Lobby/{file}.txt")?.Trim() is { Length: > 0 } t ? t : fallback;

    /// <summary>
    /// 006f8330: not_in_save_format with playername, players (the saved names) and players_in_game (the connected ones),
    /// each list joined by not_in_save_separator (006f7170).
    /// </summary>
    static string NotInSaveText(string json)
    {
        try
        {
            var j = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            string sep = LobbyText("NotInSaveSeparator", ",");
            string List(string key) => string.Join(sep, (j[key]?.AsArray() ?? new()).Select(x => (string?)x ?? ""));
            return LobbyText("NotInSaveFormat", "<value=playername> <value=players> <value=players_in_game>")
                .Replace("<value=playername>", (string?)j["playername"] ?? "")
                .Replace("<value=players>", List("players"))
                .Replace("<value=players_in_game>", List("players_in_game"));
        }
        catch (Exception) { return json; }
    }

    /// <summary>
    /// Leaving a running network game (the in-game menu's Main Menu, or its end): the player leaves the game's room, as
    /// the exe's client drops the session when it exits to the main menu; the server keeps the game (its autosave once
    /// everyone has left) and the player can resume it from the Load list.
    /// </summary>
    public void LeaveGame()
    {
        if (Room == null && Adventure == null && Combat == null) return;
        GD.Print("[net] left the running game");
        if (Room != null) { _leftRunningRooms.Add(Room.RoomId); LeaveRoom(); }
        Adventure = null;
        Combat = null;
    }

    public void LeaveRoom()
    {
        Send(new H5.Net.LeaveRoom());
        _leftRoomId = Room?.RoomId ?? -1;
        Room = null;
        Started = null;
        Send(new ListRooms());
    }

    /// <summary>Sets the player name; <paramref name="save"/> false (the `--name=` test switch) keeps net_settings.json as it is.</summary>
    public void SetPlayerName(string name, bool save = true)
    {
        PlayerName = string.IsNullOrWhiteSpace(name) ? "Player" : name.Trim();
        if (!save) return;
        Settings = Settings with { PlayerName = PlayerName };
        Settings.Save();
    }

    /// <summary>Remembers the Create Game dialog's triple_heroes box (0072f260 stores duel_triple_heroes_default on OK).</summary>
    public void SetTripleHeroes(bool on)
    {
        if (Settings.TripleHeroes == on) return;
        Settings = Settings with { TripleHeroes = on };
        Settings.Save();
    }

    /// <summary>Remembers the Create Game dialog's combat turn speed (0072f260 stores duel_turnspeed_default on OK).</summary>
    public void SetTurnSpeed(int speed)
    {
        if (Settings.TurnSpeed == speed) return;
        Settings = Settings with { TurnSpeed = speed };
        Settings.Save();
    }

    public void SetMasterUrl(string? url)
    {
        Settings = Settings with { MasterUrl = string.IsNullOrWhiteSpace(url) ? null : url.Trim() };
        Settings.Save();
        OnlineLobbies = Array.Empty<OnlineLobby>();
        _onlineRefresh = 999;
    }

    public override void _ExitTree()
    {
        // Close every connection, the hosted server and the LAN / UDP sockets NOW, while the engine still exists: a
        // fire-and-forget disconnect finished on thread-pool threads after the engine's teardown, and the hosted server's
        // last log lines (GD.Print from its threads) then called into a freed engine (the c0000005 at the exit of every
        // networked game). Run on the thread pool and waited for, so no continuation needs this (blocked) main thread;
        // the client raises its events only from Poll, so nothing calls back into the scene meanwhile.
        MessageReceived = null; StatusChanged = null; Disconnected = null; ErrorRaised = null;
        var lan = _lan;
        _lan = null;
        if (OperatingSystem.IsBrowser())
        {
            // One thread, nothing to block on (and the page's teardown takes the sockets with it).
            _ = DisconnectAsync();
            if (lan != null) _ = lan.DisposeAsync().AsTask();
        }
        else try
        {
            if (!System.Threading.Tasks.Task.Run(async () =>
                {
                    await DisconnectAsync();
                    if (lan != null) await lan.DisposeAsync();
                }).Wait(TimeSpan.FromSeconds(5)))
                GD.PushWarning("[net] the connections did not close within 5 s of the exit");
        }
        catch (Exception e) { GD.Print($"[net] closing at exit: {e.GetBaseException().Message}"); }
        _master?.Dispose();
        _exited = true;
    }

    /// <summary>Set once the node has left the tree at exit: the hosted server's log stops calling into the engine.</summary>
    static volatile bool _exited;
}

/// <summary>
/// Network settings saved in user://net_settings.json. MasterUrl is the online lobby
/// server ("host", "host:port" or a URL); the H5_MASTER environment variable or the
/// --master= dev switch override it. No master is configured by default: the user
/// runs their own (see docs/MULTIPLAYER.md).
/// </summary>
/// <para>TripleHeroes: the Create Game dialog's triple_heroes box (the exe's duel_triple_heroes_default, 0072f260).</para>
/// <para>TurnSpeed: the Create Game dialog's combat turn speed (the exe's duel_turnspeed_default, 0072f3d0 / 0072f260).</para>
/// <para>OnlineServer: the Online path's server (null = <see cref="LobbyService.DefaultOnlineServer"/>; the browser build uses its
/// page's origin); OnlineUser / OnlinePassword: its HTTP basic-auth login, typed by the player and kept only in this file.</para>
public sealed record NetSettings(string? PlayerName = null, string? MasterUrl = null, bool MapRouterPorts = true, bool TripleHeroes = false,
    string? OnlineServer = null, string? OnlineUser = null, string? OnlinePassword = null, int TurnSpeed = 0)
{
    const string FilePath = "user://net_settings.json";

    public static NetSettings Load()
    {
        NetSettings s = new();
        if (FileAccess.FileExists(FilePath))
        {
            using var f = FileAccess.Open(FilePath, FileAccess.ModeFlags.Read);
            try { s = JsonSerializer.Deserialize<NetSettings>(f?.GetAsText() ?? "") ?? new(); } catch (JsonException) { }
        }
        else if (FileAccess.FileExists("user://player_name.txt"))
        {
            using var f = FileAccess.Open("user://player_name.txt", FileAccess.ModeFlags.Read);
            s = s with { PlayerName = f?.GetAsText().Trim() };
        }
        var env = System.Environment.GetEnvironmentVariable("H5_MASTER");
        if (!string.IsNullOrWhiteSpace(env)) s = s with { MasterUrl = env };
        return s;
    }

    public void Save()
    {
        using var f = FileAccess.Open(FilePath, FileAccess.ModeFlags.Write);
        f?.StoreString(JsonSerializer.Serialize(this));
    }
}
