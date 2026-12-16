namespace H5.Combat;

/// <summary>
/// The fade message window's clock (the window 00673b30 makes from an SFadeParams resource, 00673cf0 "WindowFadedText"):
/// +0xfc WaitForCommand (params +0x50), +0x100 FadeInTime (+0x44), +0x104 FadeOutTime (+0x4c), +0x108 StableTime (+0x48),
/// +0x10c the elapsed ms, +0x114 done.
/// <list type="bullet">
/// <item><see cref="Tick"/> = 00674e30 (fed by 00673760 with the time since its last call): elapsed += dt; without
/// WaitForCommand, elapsed &gt; in + stable + out removes the window (done); elapsed &lt; in: alpha = elapsed / in;
/// elapsed &lt; in + stable: alpha 1; else with WaitForCommand elapsed is held at in + stable (alpha 1), and the alpha is
/// (out − elapsed + stable + in) / out.</item>
/// <item><see cref="Close"/> = its vf 4 (00674e50): WaitForCommand cleared, elapsed raised to in + stable when below it
/// (a message still fading in jumps to full alpha and fades out; one in its stable time skips the rest of it).</item>
/// </list>
/// The alpha is computed in floats, as the exe's (float)a / (float)b.
/// </summary>
public sealed class FadeMessageClock
{
    public int FadeIn { get; }
    public int Stable { get; }
    public int FadeOut { get; }
    public bool Wait { get; private set; }
    public int Elapsed { get; private set; }
    public bool Done { get; private set; }

    public FadeMessageClock(int fadeIn, int stable, int fadeOut, bool wait)
    {
        FadeIn = fadeIn;
        Stable = stable;
        FadeOut = fadeOut;
        Wait = wait;
    }

    /// <summary>00674e30: advances by <paramref name="dtMs"/>; returns the window's alpha, or null when it is removed
    /// (or was already).</summary>
    public float? Tick(int dtMs)
    {
        if (Done) return null;
        Elapsed += dtMs;
        if (!Wait && FadeIn + FadeOut + Stable < Elapsed) { Done = true; return null; }
        if (Elapsed < FadeIn) return (float)Elapsed / FadeIn;
        if (Elapsed < Stable + FadeIn) return 1f;
        if (Wait) Elapsed = Stable + FadeIn;
        return (float)(FadeOut - Elapsed + Stable + FadeIn) / FadeOut;
    }

    /// <summary>vf 4 (00674e50).</summary>
    public void Close()
    {
        Wait = false;
        int end = FadeIn + Stable;
        if (Elapsed < end) Elapsed = end;
    }
}
