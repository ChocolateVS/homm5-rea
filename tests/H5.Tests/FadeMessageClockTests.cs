using H5.Combat;

namespace H5.Tests;

/// <summary>The fade message window's clock (00674e30 tick, 00674e50 close): <see cref="FadeMessageClock"/>.</summary>
public class FadeMessageClockTests
{
    [Fact]
    public void WithoutWaitFadesInHoldsFadesOutAndIsRemovedAfterTheTotal()
    {
        var c = new FadeMessageClock(fadeIn: 1000, stable: 3000, fadeOut: 2000, wait: false);
        Assert.Equal(0f, c.Tick(0));
        Assert.Equal(0.5f, c.Tick(500));
        Assert.Equal(1f, c.Tick(500));       // 1000: past the fade in
        Assert.Equal(1f, c.Tick(2999));      // 3999
        Assert.Equal(1f, c.Tick(1));         // 4000: (2000 - 4000 + 4000) / 2000
        Assert.Equal(0.5f, c.Tick(1000));
        Assert.Equal(0f, c.Tick(1000));      // 6000 is not past the total yet
        Assert.Null(c.Tick(1));
        Assert.True(c.Done);
        Assert.Null(c.Tick(0));
    }

    [Fact]
    public void WaitForCommandHoldsAtTheEndOfTheStableTimeUntilClosed()
    {
        var c = new FadeMessageClock(500, 0, 1000, wait: true);
        Assert.Equal(1f, c.Tick(60_000));
        Assert.Equal(500, c.Elapsed);
        c.Close();
        Assert.Equal(0.5f, c.Tick(500));
        Assert.Null(c.Tick(501));
    }

    [Fact]
    public void ClosingDuringTheFadeInJumpsToTheFadeOut()
    {
        var c = new FadeMessageClock(1000, 2000, 1000, wait: true);
        Assert.Equal(0.25f, c.Tick(250));
        c.Close();
        Assert.Equal(3000, c.Elapsed);
        Assert.Equal(1f, c.Tick(0));
        Assert.Equal(0.75f, c.Tick(250));
    }
}
