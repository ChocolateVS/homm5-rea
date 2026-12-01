using Godot;

namespace H5Reborn.Adventure;

/// <summary>
/// `--frame-stats` on the adventure map: the frame lengths while computer turns are pumped (AdventureScreen
/// StepComputerTurns). Logs one line per batch of computer turns and a running maximum.
/// </summary>
static class AiFrameStats
{
    static bool On => H5Reborn.Combat.AiThinking.FrameStats;
    static ulong _lastUs;
    static bool _aiWork;
    static int _frames, _over40;
    static double _maxFrameMs, _maxPumpMs, _allMaxFrameMs, _allMaxPumpMs;

    /// <summary>Once per adventure frame: the time since the previous call is the previous frame's length.</summary>
    public static void Frame()
    {
        if (!On) return;
        ulong now = Time.GetTicksUsec();
        if (_lastUs != 0 && _aiWork)
        {
            double ms = (now - _lastUs) / 1000.0;
            _frames++;
            if (ms > 40) _over40++;
            _maxFrameMs = Math.Max(_maxFrameMs, ms);
        }
        _lastUs = now;
        _aiWork = false;
        if (_reportPending) Print();
    }

    static bool _reportPending;

    /// <summary>The AI worked <paramref name="ms"/> in this frame.</summary>
    public static void Pumped(double ms)
    {
        if (!On) return;
        _aiWork = true;
        _maxPumpMs = Math.Max(_maxPumpMs, ms);
    }

    /// <summary>The batch of computer turns is over: log and reset.</summary>
    public static void Report()
    {
        if (On) _reportPending = true;
    }

    static void Print()
    {
        _reportPending = false;
        _allMaxFrameMs = Math.Max(_allMaxFrameMs, _maxFrameMs);
        _allMaxPumpMs = Math.Max(_allMaxPumpMs, _maxPumpMs);
        GD.Print($"[H5] computer turns frame stats: {_frames} frames, {_over40} over 40 ms, longest frame {_maxFrameMs:F0} ms, "
            + $"longest AI slice {_maxPumpMs:F0} ms (so far: frame {_allMaxFrameMs:F0} ms, slice {_allMaxPumpMs:F0} ms)");
        _frames = _over40 = 0;
        _maxFrameMs = _maxPumpMs = 0;
    }
}
