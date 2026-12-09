using H5.Net;

namespace H5.AdvNet.Tests;

/// <summary>
/// A random-map room on a dedicated server: the RMG screen sends its template as RmgData.KeyOf (the template's Name, a
/// path only when two files share a name); the server's check must accept that key (it was refused as unknown).
/// </summary>
public class RmgRoomSettingsTests
{
    [Fact]
    public void TemplateKeysOfTheRmgScreenAreAccepted()
    {
        var factory = new AdventureSessionFactory(Env.Maps);
        var rmg = Env.Maps.Rmg;
        Assert.NotEmpty(rmg.Templates);
        foreach (var t in rmg.Templates.Values.Take(20))
        {
            var key = rmg.KeyOf(t);
            var s = new AdvNetSettings { Rmg = new RmgSettings { Template = key, Players = 2, Size = 0 } };
            Assert.Null(factory.ValidateRoomSettings(s.ToJson()));
        }
        var bad = new AdvNetSettings { Rmg = new RmgSettings { Template = "no such template" } };
        Assert.NotNull(factory.ValidateRoomSettings(bad.ToJson()));
    }
}
