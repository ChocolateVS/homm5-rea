namespace H5.Adventure.Engine;

/// <summary>
/// When the adventure map's next flyoff ("flying sign") may start. The exe keeps one clock for the whole world
/// (world vf 0x168 = 0098c640: t = max(world time vf 0x9c, world +0x128); +0x128 = t + the reserved time; returns t),
/// and every flyoff asks it for its start: 500 ms for the plain and icon signs (009c90e0 / 009c9120 / 009c9170),
/// 300 ms for each resource of a pick-up (009c91c0). Signs raised in the same moment therefore follow each other
/// instead of lying on top of each other. Times are milliseconds of the caller's clock.
/// </summary>
public sealed class FlyoffClock
{
    /// <summary>The time a plain or icon sign reserves (009c90e0 / 009c9120 / 009c9170: PUSH 0x1f4).</summary>
    public const int SignMs = 500;
    /// <summary>The time each resource sign of a pick-up reserves (009c91c0: vf 0x168(300)).</summary>
    public const int ResourceSignMs = 300;

    long _next;

    /// <summary>The start time of a sign raised at <paramref name="now"/>; the following <paramref name="reserveMs"/> are taken.</summary>
    public long Reserve(long now, int reserveMs)
    {
        long start = now < _next ? _next : now;
        _next = start + reserveMs;
        return start;
    }
}
