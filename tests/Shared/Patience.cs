namespace H5.TestSupport;

/// <summary>
/// How long tests wait for something to happen (a connection, a message, a game start, a reconnect). These deadlines
/// are not what the tests check: a healthy run meets the condition long before, and the deadline only turns a hang
/// into a failure instead of a stuck run. They must hold on a loaded PC (several test processes and builds at once,
/// each assembly running its classes in parallel), where real work (a map load and game start, a computer turn, the
/// AI's battle moves) takes several times as long as alone and the socket reads and timers of the in-process servers
/// wait for a free thread-pool thread. Measured 2026-12-16 with 15 helpers at work: the user map game start of
/// UserMapUploadTests (~4 s run alone, ~30 s inside its whole assembly) took more than 60 s, and a callback queued to the
/// thread pool waited up to ~4 s for a thread.
/// So waits are minutes, and the long ones fail only when nothing at all happens (<see cref="Until"/>'s progress).
/// Do not use these for what a test measures (e.g. "the pong did not wait for the busy server"): wait for an event
/// that proves it instead (the server still held, the gate still closed).
/// </summary>
static class Patience
{
    /// <summary>A wait for a condition a healthy run meets within a second or so when alone (a lobby round trip, a connect).</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromMinutes(2);

    /// <summary>A stretch with no progress at all (no message arrives) after which a long wait gives up.</summary>
    public static readonly TimeSpan Stall = TimeSpan.FromMinutes(3);

    /// <summary>Timeout passed to a transport connect in a test (loopback: instant when the process gets to run).</summary>
    public static readonly TimeSpan Connect = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Idle limit (LobbyServer.IdleTimeout, NetClient.IdleTimeout) for the servers and clients of tests that are not
    /// about dead connections. A client only pings when the test polls it, and the test's poll loop shares the runner's
    /// worker threads with the other test classes: busy with them, it was not polled for longer than the idle limits
    /// (server 30 s, client 60 s), and a live connection was closed right after its Welcome (H5.Tests' duel test on a
    /// starved runner, 2026-12-16: "TimeoutException: Alice: Welcome"). Same as the AdvNet tests'
    /// <c>Env.NoIdleTimeout</c>.
    /// </summary>
    public static readonly TimeSpan NoIdleTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Polls <paramref name="until"/> (calling <paramref name="poll"/> first each round) until it holds. Fails with
    /// <see cref="TimeoutException"/> when <paramref name="progress"/> (e.g. a count of received messages) has not
    /// changed for <see cref="Stall"/>, or, without a progress measure, after <paramref name="limit"/> (default <see cref="Wait"/>).
    /// </summary>
    public static async Task Until(Func<bool> until, Action? poll = null, Func<long>? progress = null, TimeSpan? limit = null,
        Func<string>? what = null, int pollMs = 2)
    {
        var budget = limit ?? (progress != null ? Stall : Wait);
        var last = DateTime.UtcNow;
        long seen = progress?.Invoke() ?? 0;
        while (true)
        {
            poll?.Invoke();
            if (until()) return;
            if (progress != null && progress() is var p && p != seen) { seen = p; last = DateTime.UtcNow; }
            if (DateTime.UtcNow - last > budget)
                throw new TimeoutException($"{(progress != null ? "no progress" : "not reached")} in {budget.TotalSeconds:0} s{(what != null ? ": " + what() : "")}");
            await Task.Delay(pollMs);
        }
    }
}
