using System.Collections.Concurrent;
using H5.Net.Transport;

namespace H5.Net;

/// <summary>
/// Client side of the protocol. Incoming messages are queued; the owner calls
/// <see cref="Poll"/> from its main loop (e.g. Godot's _Process) so handlers run
/// on the game thread.
///
/// The transport is supplied by a connector (TCP to an address, or a reliable UDP
/// channel that was punched/relayed via the master), so the same client works for
/// LAN, direct-IP and internet play. If the connection drops while in a game, the
/// client redials with the same connector and resumes its seat using the server's
/// ResumeToken; the server replays any updates it missed.
/// </summary>
public sealed class NetClient : IAsyncDisposable
{
    readonly ConcurrentQueue<Message> _inbox = new();
    readonly HashSet<int> _pending = new();
    Connection? _conn;
    Func<CancellationToken, Task<IFrameChannel>>? _connector;
    string _playerName = "", _fingerprint = "";
    string? _resumeToken;
    int _clientSeq, _lastSeq = -1;
    bool _inGame, _disposed;
    volatile string? _disconnectReason;
    volatile bool _reconnecting, _restored;
    volatile TaskCompletionSource<bool?>? _attempt;
    long _lastHeard;
    long _lastPingSent;
    CancellationTokenSource _cts = new();

    public int PlayerId { get; private set; }
    public bool Connected => _conn != null && PlayerId != 0 && !_reconnecting;
    public bool Reconnecting => _reconnecting;
    /// <summary>Latest measured round trip to the server in milliseconds (-1 until measured).</summary>
    public int PingMs { get; private set; } = -1;
    public string? RemoteName => _conn?.RemoteEndPoint;
    /// <summary>
    /// A connection on which nothing (not even a Pong to the pings sent every 3 s) arrives for this long is treated
    /// as dead and closed, so a server that vanished without closing the socket starts a reconnect instead of a hang.
    /// </summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>How long to keep retrying after an in-game disconnect.</summary>
    public TimeSpan ReconnectWindow { get; set; } = TimeSpan.FromSeconds(75);

    public event Action<Message>? MessageReceived;
    public event Action<string>? Disconnected;
    /// <summary>Raised (on Poll) when an in-game connection drops and the client starts redialling.</summary>
    public event Action<string>? ConnectionLost;
    /// <summary>Raised (on Poll) after a successful resume.</summary>
    public event Action? ConnectionRestored;

    /// <summary>Commands sent but not yet answered by a GameUpdate or CommandRejected.</summary>
    public int PendingCommands => _pending.Count;

    /// <summary>How long a TCP connect to host:port (<see cref="ConnectAsync(string, int, string, string, CancellationToken)"/>) may take.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>Connects over TCP to host:port (LAN / direct IP).</summary>
    public Task ConnectAsync(string host, int port, string playerName, string dataFingerprint, CancellationToken ct = default) =>
        ConnectAsync(async c => await TcpFrameChannel.ConnectAsync(host, port, ConnectTimeout, c), playerName, dataFingerprint, ct);

    /// <summary>Connects through an arbitrary transport connector (used again for reconnects).</summary>
    public async Task ConnectAsync(Func<CancellationToken, Task<IFrameChannel>> connector, string playerName, string dataFingerprint, CancellationToken ct = default)
    {
        _connector = connector;
        _playerName = playerName;
        _fingerprint = dataFingerprint;
        await OpenAsync(resume: false, ct);
    }

    async Task OpenAsync(bool resume, CancellationToken ct)
    {
        // Off the caller's synchronization context, connector included: the hello must follow the connect at once
        // (the server drops a connection that says nothing for 10 s, PortSharing.AcceptAsync), not when a busy caller
        // thread (a game frame, a test runner's worker) gets round to the continuation.
        var ch = await Task.Run(() => _connector!(ct), ct).ConfigureAwait(false);
        var conn = new Connection(ch);
        conn.Received += (c, m) =>
        {
            if (c != _conn) return;
            if (_reconnecting) OnResumeAnswer(m);
            Enqueue(m);
        };
        conn.Closed += (c, e) => { if (c == _conn) OnTransportClosed(e?.Message ?? "connection closed"); };
        _conn = conn;
        _lastHeard = Environment.TickCount64;
        conn.Start();
        conn.Send(new Hello(ProtocolInfo.Version, _playerName, _fingerprint,
            resume ? _resumeToken : null, resume ? _lastSeq : null));
    }

    void Enqueue(Message m) => _inbox.Enqueue(m);

    /// <summary>
    /// While redialling (transport thread): Resumed ends the outage; a Welcome with another player id, or an error,
    /// means the server no longer holds this seat (grace expired, game over, server restarted).
    /// </summary>
    void OnResumeAnswer(Message m)
    {
        switch (m)
        {
            case Resumed:
                _reconnecting = false;
                _restored = true;
                _attempt?.TrySetResult(true);
                break;
            case Welcome w when w.PlayerId != PlayerId:
            case ErrorMsg:
                _attempt?.TrySetResult(false);
                break;
        }
    }

    void OnTransportClosed(string reason)
    {
        if (_disposed) return;
        if (_reconnecting)
        {
            // The redialled connection died before the seat was resumed: the reconnect loop tries again.
            _attempt?.TrySetResult(null);
            return;
        }
        if (_inGame && _resumeToken != null && _connector != null)
        {
            _reconnecting = true;
            _inbox.Enqueue(new ErrorMsg("connection_lost", reason));
            _ = ReconnectLoop();
            return;
        }
        _disconnectReason = reason;
    }

    /// <summary>
    /// Test hook (dev soak runs, tools/dev/netplay.sh): closes the transport as a network failure would. A client in a
    /// game then redials and resumes its seat (ReconnectLoop), exactly as after a real drop.
    /// </summary>
    public void DropTransportForTest()
    {
        if (_conn is { } c) _ = c.DisposeAsync().AsTask();
    }

    /// <summary>How long one redial may wait for the server's answer before it is abandoned and tried again.</summary>
    public TimeSpan ResumeAnswerTimeout { get; set; } = TimeSpan.FromSeconds(10);

    async Task ReconnectLoop()
    {
        var deadline = DateTime.UtcNow + ReconnectWindow;
        var delay = 500;
        string failure = "connection lost (could not reconnect)";
        while (!_disposed && DateTime.UtcNow < deadline)
        {
            var attempt = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _attempt = attempt;
            try
            {
                await Task.Delay(delay, _cts.Token);
                await OpenAsync(resume: true, _cts.Token);
                var answered = await Task.WhenAny(attempt.Task, Task.Delay(ResumeAnswerTimeout, _cts.Token));
                bool? outcome = answered == attempt.Task ? attempt.Task.Result : null;
                if (outcome == true) return;
                if (outcome == false) { failure = "connection lost (the server no longer holds your place in the game)"; break; }
                // No answer, or the new connection dropped too: drop it and dial again.
                if (_conn is { } stale) { _conn = null; await stale.DisposeAsync(); }
                delay = Math.Min(delay * 2, 4000);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { delay = Math.Min(delay * 2, 4000); }
            finally { if (_attempt == attempt) _attempt = null; }
        }
        if (_disposed) return;
        if (_conn is { } c) { _conn = null; _ = c.DisposeAsync(); }
        _reconnecting = false;
        _disconnectReason = failure;
    }

    public void Send(Message m) => _conn?.Send(m);

    /// <summary>Sends a gameplay command; returns its sequence number for matching rejections.</summary>
    public int SendCommand(System.Text.Json.Nodes.JsonNode command)
    {
        var seq = ++_clientSeq;
        _pending.Add(seq);
        Send(new GameCommand(seq, command));
        return seq;
    }

    public void Poll()
    {
        var now = Environment.TickCount64;
        if (Connected && now - _lastPingSent > 3000)
        {
            _lastPingSent = now;
            Send(new Ping(now));
        }
        if (_conn is { } live && !_reconnecting)
        {
            long heard = Math.Max(live.LastReceivedTicks, _lastHeard);
            if (live.Dispatching) _lastHeard = now;
            else if (now - heard > IdleTimeout.TotalMilliseconds) { _lastHeard = now; _ = live.DisposeAsync(); }
        }
        while (_inbox.TryDequeue(out var m))
        {
            switch (m)
            {
                case Welcome w:
                    PlayerId = w.PlayerId;
                    _resumeToken = w.ResumeToken ?? _resumeToken;
                    break;
                case Pong pong: PingMs = (int)(Environment.TickCount64 - pong.Ticks); continue;
                case ErrorMsg { Code: "connection_lost" } lost: ConnectionLost?.Invoke(lost.Text); continue;
                case GameStarted: _pending.Clear(); _inGame = true; _lastSeq = 0; break;
                case GameUpdate u:
                    // A resume asks for updates after the last one polled, so updates that were already queued from
                    // the dropped connection come again in the replay: deliver each sequence number once.
                    if (_inGame && u.Seq <= _lastSeq) continue;
                    _lastSeq = Math.Max(_lastSeq, u.Seq);
                    if (u.ClientSeq is { } seq) _pending.Remove(seq);
                    break;
                case CommandRejected rej: _pending.Remove(rej.ClientSeq); break;
                case GameEnded: _pending.Clear(); _inGame = false; _lastSeq = -1; break;
                case Resumed:
                    // Commands lost in the outage are dropped; the player simply re-issues them.
                    _pending.Clear();
                    if (_restored) { _restored = false; ConnectionRestored?.Invoke(); }
                    break;
            }
            MessageReceived?.Invoke(m);
        }
        if (_disconnectReason is { } reason)
        {
            _disconnectReason = null;
            PlayerId = 0;
            _inGame = false;
            Disconnected?.Invoke(reason);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _cts.Cancel();
        var c = _conn;
        _conn = null;
        if (c != null) await c.DisposeAsync();
    }
}
