using H5.Adventure.Engine;
using Xunit;

namespace H5.Adventure.Tests;

public class FlyoffClockTests
{
    /// <summary>World vf 0x168 (0098c640): start = max(now, next), next = start + reserved.</summary>
    [Fact]
    public void SignsRaisedTogetherFollowEachOther()
    {
        var clock = new FlyoffClock();
        Assert.Equal(1000, clock.Reserve(1000, FlyoffClock.SignMs));
        Assert.Equal(1500, clock.Reserve(1000, FlyoffClock.SignMs));
        Assert.Equal(2000, clock.Reserve(1010, FlyoffClock.ResourceSignMs));
        Assert.Equal(2300, clock.Reserve(1010, FlyoffClock.ResourceSignMs));
        Assert.Equal(2600, clock.Reserve(2599, FlyoffClock.SignMs));
    }

    [Fact]
    public void ASignAfterTheReservedTimeStartsAtOnce()
    {
        var clock = new FlyoffClock();
        Assert.Equal(0, clock.Reserve(0, FlyoffClock.SignMs));
        Assert.Equal(500, clock.Reserve(500, FlyoffClock.SignMs));
        Assert.Equal(5000, clock.Reserve(5000, FlyoffClock.SignMs));
    }
}
