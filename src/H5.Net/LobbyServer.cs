using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using H5.Net.Transport;

namespace H5.Net;

/// <summary>
/// Lobby + game-routing server. Runs standalone (H5.Server) or inside a client
/// acting as host. Players arrive over any transport (TCP listener, or reliable
/// UDP channels that were direct, NAT-punched or relayed). All state is guarded by
/// a single lock: message volume in a turn-based game is tiny, and serialising
/// keeps sessions deterministic.
///
/// A player who drops out of a running game keeps their seat for
/// <see cref="ReconnectGrace"/>; reconnecting with the ResumeToken from Welcome
/// replays the missed updates (or the whole game) so their replica catches up.
/// </summary>
public sealed class LobbyServer : IAsyncDisposable
{
    sealed class Player(int id, string token)
    {
        public readonly int Id = id;
        public readonly string Token = token;
        public Connection? Conn;
        public string Name = "";
        public bool Authenticated;
        public Room? Room;
        public bool Ready;
        public JsonObject? Options;
        /// <summary>The lobby channel it last listed players for (<see cref="ListPlayers"/>).</summary>
        public string? LobbyMode;
        public DateTime? DroppedAt;
        // Idle detection (SweepLoop): the connection and receive time last seen, and silent server-available time since.
        public Connection? SeenConn;
        public long SeenReceived, IdleMs;
        public void Send(Message m) => Conn?.Send(m);
    }

    sealed class Room(int id, string name, IGameSessionFactory factory, int maxPlayers, string? password, JsonObject? settings)
    {
        public readonly int Id = id;
        public readonly string Name = name;
        public readonly IGameSessionFactory Factory = factory;
        public readonly int MaxPlayers = maxPlayers;
        public readonly string? Password = password;
        public JsonObject? Settings = settings;
        public readonly List<Player> Players = new();
        public Player? Host => Players.FirstOrDefault(p => p.DroppedAt == null) ?? Players.FirstOrDefault();
        public IGameSession? Session;
        public int Seq;
        /// <summary>Calls of the session that threw, in a row (<see cref="MaxSessionFaults"/>): its commands, its timer ticks.</summary>
        public int CommandFaults, TickFaults;
        public readonly Dictionary<int, int> SideOf = new();
        public IReadOnlyList<JsonNode>? Setups;
        /// <summary>Every update sent, with the side it was addressed to (null = everyone), for reconnect replay.</summary>
        public readonly List<(int? Side, GameUpdate Update)> Log = new();
    }

    readonly object _lock = new();
    readonly Dictionary<string, IGameSessionFactory> _factories;
    readonly Dictionary<int, Player> _players = new();
    readonly Dictionary<string, Player> _byToken = new();
    readonly Dictionary<int, Room> _rooms = new();
    readonly string _requiredFingerprint;
    readonly Action<string> _log;
    readonly CancellationTokenSource _cts = new();
    readonly List<UdpHost> _udpHosts = new();
    TcpListener? _listener;
    Task? _acceptLoop, _sweepLoop, _deadlineLoop;
    int _nextPlayerId = 1, _nextRoomId = 1;

    /// <summary>
    /// A session call that throws leaves its game where the exception found it. One failed command is refused and the
    /// game goes on (the players' copies follow the host's state, whatever it is); after this many failures in a row,
    /// of commands or of timer ticks, the game is stopped instead of failing again on every command or twice a second.
    /// </summary>
    public const int MaxSessionFaults = 3;

    sealed record Counts(int Players, int OpenRooms, int Rooms);
    /// <summary>What <see cref="Stats"/> answers: replaced under the lock whenever it may have changed, read without it.</summary>
    volatile Counts _counts = new(0, 0, 0);

    void RefreshCounts() =>
        _counts = new(_players.Values.Count(p => p.Authenticated), _rooms.Values.Count(r => r.Session == null && r.Players.Count < r.MaxPlayers), _rooms.Count);

    public int Port { get; private set; }
    public string ServerName { get; set; }
    /// <summary>How long a dropped player's seat in a running game is held.</summary>
    public TimeSpan ReconnectGrace { get; set; } = TimeSpan.FromSeconds(90);
    /// <summary>Connections silent for longer than this are dropped (clients ping every few seconds).</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public LobbyServer(IEnumerable<IGameSessionFactory> factories, string serverName = "H5Reborn",
        string? requiredFingerprint = null, Action<string>? log = null)
    {
        _factories = factories.ToDictionary(f => f.Mode, StringComparer.OrdinalIgnoreCase);
        ServerName = serverName;
        _requiredFingerprint = requiredFingerprint ?? "";
        _log = log ?? (_ => { });
    }

    /// <summary>Starts the TCP listener (direct IP / LAN play).</summary>
    public void Start(int port = ProtocolInfo.DefaultPort, IPAddress? bind = null)
    {
        _listener = new TcpListener(bind ?? IPAddress.Any, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoop(_cts.Token));
        StartSweep();
        _log($"listening on tcp {_listener.LocalEndpoint}");
    }

    /// <summary>Also accepts reliable-UDP players (direct, hole-punched or relayed) arriving on this socket.</summary>
    public void AttachUdp(UdpHost host)
    {
        lock (_lock) _udpHosts.Add(host);
        host.Accepted += ch => AttachChannel(ch);
        host.AcceptConnections = true;
        StartSweep();
        _log($"accepting udp on {host.LocalEndPoint}");
    }

    /// <summary>One sweep loop per server, whichever transports start it (and from whichever threads).</summary>
    void StartSweep()
    {
        lock (_lock)
        {
            _sweepLoop ??= Task.Run(() => SweepLoop(_cts.Token));
            _deadlineLoop ??= Task.Run(() => DeadlineLoop(_cts.Token));
        }
    }

    async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener!.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            _ = AdoptTcp(tcp, ct);
        }
    }

    /// <summary>Native framed TCP and WebSocket (HTTP upgrade) share the listening port.</summary>
    async Task AdoptTcp(TcpClient tcp, CancellationToken ct)
    {
        try { AttachChannel(await PortSharing.AcceptAsync(tcp, ct)); }
        catch (Exception) { tcp.Dispose(); }
    }

    /// <summary>Adopts an already-established frame channel as a new client connection.</summary>
    public void AttachChannel(IFrameChannel channel)
    {
        var conn = new Connection(channel);
        Player p;
        lock (_lock)
        {
            p = new Player(_nextPlayerId++, Convert.ToHexString(RandomNumberGenerator.GetBytes(16))) { Conn = conn };
            _players[p.Id] = p;
        }
        Hook(p, conn);
        conn.Start();
        _log($"connection {p.Id} from {conn.RemoteEndPoint}");
    }

    void Hook(Player p, Connection conn)
    {
        conn.Received += (c, m) => OnMessage(p, c, m);
        conn.Closed += (c, e) => OnClosed(p, c, e);
    }

    void OnMessage(Player p, Connection from, Message m)
    {
        // Pings are answered without the server lock, so a long computer turn or battle set-up on the host (which
        // holds it) never looks like a dead connection to the clients' idle check (NetClient.IdleTimeout).
        if (m is Ping ping && p.Authenticated) { from.Send(new Pong(ping.Ticks)); return; }
        lock (_lock)
        {
            if (p.Conn != from) return; // stale connection after a resume
            try { Handle(p, m); }
            catch (Exception e)
            {
                _log($"error handling {m.GetType().Name} from {p.Id}: {e}");
                p.Send(new ErrorMsg("internal", "Server error"));
            }
            RefreshCounts();
        }
    }

    void Handle(Player p, Message m)
    {
        if (!p.Authenticated)
        {
            if (m is not Hello hello) { p.Send(new ErrorMsg("handshake", "Expected hello")); return; }
            if (hello.ProtocolVersion != ProtocolInfo.Version)
            { p.Send(new ErrorMsg("version", $"This server runs H5Reborn network protocol {ProtocolInfo.Version}; you have {hello.ProtocolVersion}. Update both games to the same version.")); return; }
            if (_requiredFingerprint.Length > 0 && hello.DataFingerprint != _requiredFingerprint)
            { p.Send(new ErrorMsg("data_mismatch", "Your game data or mods differ from the host's. Both players need identical game files and mods.")); return; }

            if (hello.ResumeToken != null && _byToken.TryGetValue(hello.ResumeToken, out var seat) && seat != p)
            {
                Resume(seat, p, hello);
                return;
            }
            var name = string.IsNullOrWhiteSpace(hello.PlayerName) ? $"Player{p.Id}" : hello.PlayerName.Trim();
            p.Name = name[..Math.Min(name.Length, 32)];
            p.Authenticated = true;
            _byToken[p.Token] = p;
            p.Send(new Welcome(p.Id, ServerName, p.Token, PlayerList: true));
            return;
        }

        switch (m)
        {
            case Ping ping: p.Send(new Pong(ping.Ticks)); break;
            case Pong: break;
            case ListRooms: p.Send(BuildRoomList()); break;
            case ListPlayers lp: p.LobbyMode = lp.Mode; p.Send(BuildPlayerList(lp.Mode)); break;
            case CreateRoom cr: CreateRoomFor(p, cr); break;
            case JoinRoom jr: JoinRoomFor(p, jr); break;
            case LeaveRoom: LeaveCurrentRoom(p); break;
            case SetReady sr when p.Room is { Session: null } r:
                if (r.Factory is IRoomSetupHandler rh && rh.HasSetup(r.Settings))
                {
                    // Setup rooms: ready is the row's state (MPWait 0 / 3); the flag follows it.
                    if (rh.Ready(r.Settings, p.Id, sr.Ready) is { } rs) r.Settings = rs;
                    else break;
                }
                p.Ready = sr.Ready; BroadcastRoom(r); break;
            case SetupRequest req when p.Room is { Session: null } r && r.Factory is IRoomSetupHandler sh && sh.HasSetup(r.Settings):
                if (sh.Request(r.Settings, p.Id, r.Host!.Id, req) is { } ns)
                {
                    r.Settings = ns;
                    SyncReady(r, sh);
                    BroadcastRoom(r);
                }
                break;
            case KickPlayer kick when p.Room is { Session: null } r && r.Host == p && kick.PlayerId != p.Id:
                if (r.Players.FirstOrDefault(q => q.Id == kick.PlayerId) is { } target)
                {
                    target.Send(new ErrorMsg("kicked", target.Name));
                    LeaveCurrentRoom(target);
                }
                break;
            case SetPlayerOptions so when p.Room is { Session: null } r:
                if (r.Factory.ValidatePlayerOptions(so.Options) is { } err) { p.Send(new ErrorMsg("options", err)); break; }
                p.Options = so.Options; p.Ready = false; BroadcastRoom(r); break;
            case Chat chat when p.Room is { } r:
                var text = chat.Text.Length > 500 ? chat.Text[..500] : chat.Text;
                foreach (var q in r.Players) q.Send(new Chat(p.Id, text));
                break;
            case StartGame when p.Room is { Session: null } r && r.Host == p: StartRoomGame(r); break;
            case SetRoomSettings srs when p.Room is { Session: null } r && r.Host == p:
                if (r.Factory is IRoomSettingsValidator v && v.ValidateRoomSettings(srs.Settings) is { } serr) { p.Send(new ErrorMsg("settings", serr)); break; }
                r.Settings = srs.Settings;
                foreach (var q in r.Players) q.Ready = false;
                BroadcastRoom(r);
                break;
            case GameCommand gc when p.Room is { Session: not null } r: ApplyCommand(r, p, gc); break;
            case ListSaves ls:
                p.Send(new SaveList(ls.Mode, _factories.TryGetValue(ls.Mode, out var lf) && lf is ISavedGames lsg ? lsg.ListSaves(p.Name) : new JsonArray()));
                break;
            case GetSave gs:
            {
                var data = _factories.TryGetValue(gs.Mode, out var gf) && gf is ISavedGames gsg ? gsg.ReadSave(gs.Id) : null;
                p.Send(data != null ? new SaveData(gs.Mode, gs.Id, Convert.ToBase64String(data)) : new SaveData(gs.Mode, gs.Id, null, "There is no such saved game on this server."));
                break;
            }
            case DeleteSave ds:
            {
                if (!_factories.TryGetValue(ds.Mode, out var df) || df is not ISavedGames dsg) { p.Send(new ErrorMsg("save", "This server keeps no saved games.")); break; }
                if (dsg.DeleteSave(ds.Id, p.Name) is { } derr) { p.Send(new ErrorMsg("save", derr)); break; }
                _log($"save {ds.Id} deleted by {p.Id}");
                p.Send(new SaveList(ds.Mode, dsg.ListSaves(p.Name)));
                break;
            }
            default: p.Send(new ErrorMsg("unexpected", $"Not allowed now: {m.GetType().Name}")); break;
        }
    }

    /// <summary>Moves a reconnecting player's identity onto the new connection and replays what it missed.</summary>
    void Resume(Player seat, Player fresh, Hello hello)
    {
        var old = seat.Conn;
        seat.Conn = fresh.Conn;
        seat.DroppedAt = null;
        seat.IdleMs = 0;
        _players.Remove(fresh.Id);
        // Rewire the fresh connection's events to the resumed identity.
        var conn = fresh.Conn!;
        fresh.Conn = null;
        Hook(seat, conn);
        if (old != null && old != conn) _ = old.DisposeAsync();

        seat.Send(new Welcome(seat.Id, ServerName, seat.Token, PlayerList: true));
        _log($"player {seat.Id} ({seat.Name}) resumed from {conn.RemoteEndPoint}");
        // Always answered with Resumed (room 0 = in no room), so the client knows its seat was taken back.
        if (seat.Room is not { } room) { seat.Send(new Resumed(0, 0)); return; }
        if (room.Session != null && room.Setups != null && room.SideOf.TryGetValue(seat.Id, out var side))
        {
            int from = hello.LastSeq ?? -1;
            if (from < 0) seat.Send(new GameStarted(side, room.Setups[side]));
            foreach (var (to, u) in room.Log.Where(e => e.Update.Seq > from && (e.Side == null || e.Side == side)))
                seat.Send(u with { ClientSeq = null });
        }
        BroadcastRoom(room);
        seat.Send(new Resumed(room.Id, room.Seq));
    }

    /// <summary>
    /// The connected players of a channel: authenticated, not dropped, in a room of that mode or in the lobby on that
    /// channel (or with none given); every connected player for a null mode. By id (join order).
    /// </summary>
    PlayerList BuildPlayerList(string? mode) => new(mode, _players.Values
        .Where(q => q.Authenticated && q.DroppedAt == null && q.Conn != null)
        .Where(q => mode == null || (q.Room != null ? q.Room.Factory.Mode == mode : q.LobbyMode == null || q.LobbyMode == mode))
        .OrderBy(q => q.Id)
        .Select(q => new LobbyPlayer(q.Id, q.Name, q.Room?.Factory.Mode ?? q.LobbyMode, q.Room?.Id)).ToList());

    RoomList BuildRoomList() => new(_rooms.Values.Select(r =>
        new RoomSummary(r.Id, r.Name, r.Factory.Mode, r.Players.Count, r.MaxPlayers, r.Password != null, r.Session != null)).ToList());

    void CreateRoomFor(Player p, CreateRoom cr)
    {
        if (!_factories.TryGetValue(cr.Mode, out var factory)) { p.Send(new ErrorMsg("mode", $"Unknown mode {cr.Mode}")); return; }
        if (factory is IRoomSettingsValidator rv && rv.ValidateRoomSettings(cr.Settings) is { } serr) { p.Send(new ErrorMsg("settings", serr)); return; }
        LeaveCurrentRoom(p);
        var max = Math.Clamp(cr.MaxPlayers, factory.MinPlayers, factory.MaxPlayers);
        var name = string.IsNullOrWhiteSpace(cr.Name) ? $"{p.Name}'s game" : cr.Name.Trim();
        var settings = cr.Settings;
        if (factory is IRoomSetupHandler sh)
        {
            try { settings = sh.Created(settings, p.Id, p.Name) ?? settings; }
            catch (Exception e) when (e is InvalidOperationException or FileNotFoundException)
            { p.Send(new ErrorMsg("settings", e.Message)); return; }
        }
        var room = new Room(_nextRoomId++, name[..Math.Min(name.Length, 48)], factory, max,
            string.IsNullOrEmpty(cr.Password) ? null : cr.Password, settings);
        _rooms[room.Id] = room;
        AddToRoom(p, room);
        _log($"room {room.Id} '{room.Name}' ({factory.Mode}) created by {p.Id}");
    }

    void JoinRoomFor(Player p, JoinRoom jr)
    {
        if (!_rooms.TryGetValue(jr.RoomId, out var room)) { p.Send(new ErrorMsg("room", "That game no longer exists.")); return; }
        if (room.Session != null) { p.Send(new ErrorMsg("room", "That game has already started.")); return; }
        if (room.Players.Count >= room.MaxPlayers) { p.Send(new ErrorMsg("room", "That game is full.")); return; }
        if (room.Password != null && room.Password != jr.Password) { p.Send(new ErrorMsg("password", "Wrong password.")); return; }
        if (room.Factory is IRoomSetupHandler sh)
        {
            var (settings, error) = sh.Joining(room.Settings, p.Id, p.Name, room.Players.Select(q => q.Name).ToList());
            if (error != null) { p.Send(error); return; }
            if (settings != null) room.Settings = settings;
        }
        LeaveCurrentRoom(p);
        AddToRoom(p, room);
    }

    void AddToRoom(Player p, Room room)
    {
        room.Players.Add(p);
        p.Room = room;
        p.Ready = false;
        p.Options = null;
        BroadcastRoom(room);
    }

    void LeaveCurrentRoom(Player p)
    {
        if (p.Room is not { } room) return;
        room.Players.Remove(p);
        p.Room = null;
        if (room.Session == null && room.Factory is IRoomSetupHandler sh && sh.Left(room.Settings, p.Id) is { } left) room.Settings = left;
        if (room.Session != null && room.SideOf.TryGetValue(p.Id, out var side))
        {
            GameEnded? ended;
            try { ended = room.Session.OnSideLeft(side); }
            catch (Exception e)
            {
                // The leaver is gone either way; a session that cannot take it over cannot go on.
                _log($"room {room.Id}: side {side} leaving failed: {e}");
                foreach (var q in room.Players) q.Send(new ErrorMsg("game_error", "The game was stopped after a server error. It can be continued from its last save."));
                ended = new GameEnded(null, "server error");
            }
            if (ended != null) EndGame(room, ended);
        }
        if (room.Players.Count == 0) { _rooms.Remove(room.Id); _log($"room {room.Id} closed"); }
        else BroadcastRoom(room);
    }

    void StartRoomGame(Room room)
    {
        var host = room.Host!;
        if (room.Players.Count < room.Factory.MinPlayers) { host.Send(new ErrorMsg("start", "Not enough players.")); return; }
        if (room.Factory is IRoomSetupHandler sh && sh.HasSetup(room.Settings))
        {
            if (sh.CanStart(room.Settings) is { } why) { host.Send(new ErrorMsg("start", why)); return; }
        }
        else if (room.Players.Any(q => q != host && !q.Ready)) { host.Send(new ErrorMsg("start", "Not everyone is ready.")); return; }
        if (room.Players.Any(q => q.DroppedAt != null)) { host.Send(new ErrorMsg("start", "A player is reconnecting.")); return; }

        var seed = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
        var bySide = room.Players.Select((q, i) => new RoomPlayer(q.Id, q.Name, i, q.Ready, q == host, q.Options)).ToList();
        var session = room.Factory.Create();
        try { room.Setups = session.Start(bySide, room.Settings, seed); }
        catch (Exception e)
        {
            _log($"room {room.Id} failed to start: {e}");
            host.Send(new ErrorMsg("start", e is InvalidOperationException or FileNotFoundException ? e.Message : "The game could not be started."));
            return;
        }
        room.Session = session;
        room.Log.Clear();
        room.Seq = 0;
        room.SideOf.Clear();
        for (int i = 0; i < room.Players.Count; i++)
        {
            room.SideOf[room.Players[i].Id] = i;
            room.Players[i].Send(new GameStarted(i, room.Setups[i]));
        }
        _log($"room {room.Id} started with seed {seed}");
        BroadcastRoom(room);
    }

    void ApplyCommand(Room room, Player p, GameCommand gc)
    {
        if (!room.SideOf.TryGetValue(p.Id, out var side)) return;
        SessionResult result;
        try { result = room.Session!.Apply(side, gc.Command); }
        catch (Exception e)
        {
            // Answered as a refusal, so the client stops waiting for this command.
            _log($"room {room.Id}: command from {p.Id} failed: {e}");
            p.Send(new CommandRejected(gc.ClientSeq, "Server error"));
            if (++room.CommandFaults >= MaxSessionFaults) StopFaulted(room);
            return;
        }
        room.CommandFaults = 0;
        if (result is SessionResult.Rejected rej) { p.Send(new CommandRejected(gc.ClientSeq, rej.Reason)); return; }
        Publish(room, result, side, p, gc.ClientSeq);
    }

    /// <summary>Sends an accepted result to the room (per side when the session asks for it) and logs it for replay.</summary>
    void Publish(Room room, SessionResult result, int fromSide, Player? origin, int? clientSeq)
    {
        switch (result)
        {
            case SessionResult.Accepted acc:
            {
                var update = new GameUpdate(++room.Seq, null, fromSide, acc.Events, acc.StateHash);
                room.Log.Add((null, update));
                foreach (var q in room.Players)
                    q.Send(q == origin ? update with { ClientSeq = clientSeq } : update);
                if (acc.Ended != null) EndGame(room, acc.Ended);
                break;
            }
            case SessionResult.AcceptedPerSide per:
            {
                var seq = ++room.Seq;
                foreach (var q in room.Players)
                {
                    if (!room.SideOf.TryGetValue(q.Id, out var s) || s >= per.EventsBySide.Count) continue;
                    var update = new GameUpdate(seq, null, fromSide, per.EventsBySide[s], per.HashBySide[s]);
                    room.Log.Add((s, update));
                    q.Send(q == origin ? update with { ClientSeq = clientSeq } : update);
                }
                if (per.Ended != null) EndGame(room, per.Ended);
                break;
            }
        }
    }

    /// <summary>Advances timers of tickable sessions (turn limits, ghost energy).</summary>
    void TickSessions()
    {
        var now = Environment.TickCount64;
        foreach (var room in _rooms.Values.ToList())
            if (room.Session is ITickableSession ts) TickRoom(room, ts, now);
    }

    /// <summary>
    /// Ticks the sessions whose timer ran out (<see cref="IDeadlineSession"/>) between two regular ticks, so that a
    /// dynamic battle's expiry lands within a few tens of milliseconds of its time instead of up to half a second late.
    /// </summary>
    async Task DeadlineLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(20, ct); } catch (OperationCanceledException) { break; }
            try
            {
                lock (_lock)
                {
                    var now = Environment.TickCount64;
                    foreach (var room in _rooms.Values.ToList())
                        if (room.Session is ITickableSession ts and IDeadlineSession { NextDeadlineMs: long d } && d <= now)
                            TickRoom(room, ts, now);
                }
            }
            catch (Exception e) { try { _log($"deadline tick failed: {e}"); } catch { } }
        }
    }

    void TickRoom(Room room, ITickableSession ts, long now)
    {
        SessionResult? r;
        try { r = ts.Tick(now); }
        catch (Exception e)
        {
            _log($"room {room.Id} tick failed: {e}");
            if (++room.TickFaults >= MaxSessionFaults) StopFaulted(room);
            return;
        }
        room.TickFaults = 0;
        if (r != null && r is not SessionResult.Rejected) Publish(room, r, -1, null, null);
    }

    /// <summary>
    /// The session keeps failing: its game is stopped. The players are told and go back to the room; the session is
    /// not asked to save, because its state is where an exception left it (a server's last autosave of the game stays).
    /// </summary>
    void StopFaulted(Room room)
    {
        _log($"room {room.Id}: the game is stopped after {MaxSessionFaults} failures in a row");
        foreach (var q in room.Players) q.Send(new ErrorMsg("game_error", "The game was stopped after a server error. It can be continued from its last save."));
        EndGame(room, new GameEnded(null, "server error"));
    }

    void EndGame(Room room, GameEnded ended)
    {
        Drop(room.Session);
        foreach (var q in room.Players) { q.Send(ended); q.Ready = false; }
        room.Session = null;
        room.Setups = null;
        room.Log.Clear();
        room.SideOf.Clear();
        room.Seq = 0;
        room.CommandFaults = room.TickFaults = 0;
        _log($"room {room.Id} game ended: winner side {ended.WinnerSide?.ToString() ?? "none"} ({ended.Reason})");
        // Seats of players who never came back are released now that the game is over.
        foreach (var q in room.Players.Where(q => q.DroppedAt != null).ToList()) Forget(q);
        if (room.Players.Count > 0) BroadcastRoom(room);
        else _rooms.Remove(room.Id);
    }

    /// <summary>The server lets go of a session (under the lock): one that holds resources (a paused worker thread) frees them.</summary>
    void Drop(IGameSession? session)
    {
        if (session is not IDisposable d) return;
        try { d.Dispose(); }
        catch (Exception e) { _log($"a game could not be closed: {e.Message}"); }
    }

    /// <summary>Setup rooms: each player's ready flag mirrors its row (a request may toggle it).</summary>
    void SyncReady(Room room, IRoomSetupHandler sh)
    {
        foreach (var q in room.Players) q.Ready = sh.IsReady(room.Settings, q.Id);
    }

    void BroadcastRoom(Room room)
    {
        // A client that sees this state may ask Stats next: the counts are refreshed before it is sent, not after.
        RefreshCounts();
        var state = new RoomState(room.Id, room.Name, room.Factory.Mode, room.MaxPlayers,
            room.Players.Select((q, i) => new RoomPlayer(q.Id, q.Name, i, q.Ready, q == room.Host, q.Options, q.DroppedAt == null)).ToList(),
            room.Settings, room.Session != null);
        foreach (var q in room.Players) q.Send(state);
    }

    void OnClosed(Player p, Connection c, Exception? error)
    {
        lock (_lock)
        {
            if (p.Conn != c) return; // superseded by a resumed connection
            p.Conn = null;
            if (p.Room is { Session: not null } room && room.SideOf.ContainsKey(p.Id))
            {
                // Hold the seat so the player can reconnect into the running game.
                p.DroppedAt = DateTime.UtcNow;
                _log($"player {p.Id} dropped from running game in room {room.Id}; holding seat for {ReconnectGrace.TotalSeconds:0}s");
                BroadcastRoom(room);
            }
            else Forget(p);
            RefreshCounts();
        }
        _log($"connection {p.Id} closed{(error != null ? $": {error.Message}" : "")}");
    }

    void Forget(Player p)
    {
        // Out of the player tables first: the room broadcasts below refresh the Stats counts, which must already exclude p.
        _players.Remove(p.Id);
        _byToken.Remove(p.Token);
        LeaveCurrentRoom(p);
    }

    /// <summary>Most silent time one sweep may count, however long the server was busy (lock held, threads starved) before it.</summary>
    const long MaxSweepCreditMs = 1000;

    /// <summary>
    /// Releases expired seats, ticks sessions and drops idle connections. A connection is idle after
    /// <see cref="IdleTimeout"/> of server-available time with no frame received: a frame counts when it
    /// arrives (or is still waiting for the lock), and time the server spent busy counts at most
    /// <see cref="MaxSweepCreditMs"/> per sweep, so a live client is never dropped because the server
    /// could not read its pings (a long AI turn under the lock, a starved thread pool).
    /// </summary>
    async Task SweepLoop(CancellationToken ct)
    {
        long lastSweep = Environment.TickCount64;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(500, ct); } catch (OperationCanceledException) { break; }
            List<Connection> idle = new();
            // The loop outlives whatever one sweep runs into: without it no game is ticked and no seat released.
            try { Sweep(idle, ref lastSweep); }
            catch (Exception e) { try { _log($"sweep failed: {e}"); } catch { } }
            foreach (var c in idle) await c.DisposeAsync();
        }
    }

    void Sweep(List<Connection> idle, ref long lastSweep)
    {
        {
            lock (_lock)
            {
                long nowMs = Environment.TickCount64;
                long credit = Math.Clamp(nowMs - lastSweep, 0, MaxSweepCreditMs);
                lastSweep = nowMs;
                TickSessions();
                var now = DateTime.UtcNow;
                foreach (var p in _players.Values.ToList())
                {
                    if (p.DroppedAt is { } t && now - t > ReconnectGrace)
                    {
                        _log($"player {p.Id} did not reconnect; releasing seat");
                        p.DroppedAt = null;
                        Forget(p);
                    }
                    else if (p.Conn is { } c)
                    {
                        long rx = c.LastReceivedTicks;
                        if (c != p.SeenConn || rx != p.SeenReceived || c.Dispatching) { p.SeenConn = c; p.SeenReceived = rx; p.IdleMs = 0; }
                        else if ((p.IdleMs += credit) > IdleTimeout.TotalMilliseconds) idle.Add(c);
                    }
                }
                RefreshCounts();
            }
        }
    }

    /// <summary>
    /// Asks every running game that can (<see cref="IPersistentSession"/>) to write a recovery snapshot, e.g. before the
    /// dedicated server shuts down. Returns how many did.
    /// </summary>
    public int PersistSessions(string reason)
    {
        int n = 0;
        lock (_lock)
            foreach (var room in _rooms.Values)
            {
                if (room.Session is not IPersistentSession ps) continue;
                try
                {
                    if (ps.Persist(reason) is { } what) { n++; _log($"room {room.Id}: {what}"); }
                }
                catch (Exception e) { _log($"room {room.Id} could not be saved: {e.Message}"); }
            }
        return n;
    }

    /// <summary>Snapshot for LAN beacons and master-server heartbeats.</summary>
    public (int Players, int OpenRooms, int Rooms) Stats()
    {
        // Without the server lock: a beacon reply or a master heartbeat must not wait for a long computer turn.
        var c = _counts;
        return (c.Players, c.OpenRooms, c.Rooms);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener?.Stop();
        foreach (var t in new[] { _acceptLoop, _sweepLoop, _deadlineLoop })
            if (t != null) try { await t; } catch { }
        List<Connection> conns;
        lock (_lock) conns = _players.Values.Select(p => p.Conn).OfType<Connection>().ToList();
        foreach (var c in conns) await c.DisposeAsync();
        lock (_lock)
        {
            foreach (var h in _udpHosts) h.AcceptConnections = false;
            // Games still running end with their server (the session objects stay readable, e.g. for a test).
            foreach (var room in _rooms.Values) Drop(room.Session);
        }
    }
}
