using H5.Assets.Geometry;
using H5.Core.IO;

namespace H5.Assets.Tests;

public class LightmapTests : IClassFixture<InstallFixture>
{
    readonly PakFileSystem? _fs;

    public LightmapTests(InstallFixture f) => _fs = f.Fs;

    [SkippableTheory]
    [InlineData("CCAD2724-4280-4824-9DB6-F63E4D46F3E4", 1)]   // Haven (NewHaven)
    [InlineData("B3D9E02E-CC6F-48C1-9419-9607334545A4", 1)]   // Inferno (NewInferno)
    [InlineData("DA9F8148-ECE7-489D-8AC5-771C4C1731CD", 2)]   // Academy
    [InlineData("91C5EA08-652F-45C4-81F9-4EEBEAD45C25", 2)]   // Dungeon
    [InlineData("55B3B1FC-CD97-45A6-AB46-7EF613089F52", 2)]   // Fortress
    [InlineData("A171801B-BA62-44AC-8CE6-CDF6A3512C8E", 2)]   // Sylvan (Rampart)
    [InlineData("0453B532-78EE-43E5-B433-C5EC42EB6EA5", 2)]   // Stronghold
    [InlineData("F5E0567B-49E8-410E-A910-2A3B7DCA9B1E", 4)]   // Necropolis
    public void TownLightmapsDecode(string uid, int pages)
    {
        Require.Install(_fs);
        var f = LightmapFile.Decode(_fs.ReadAllBytes("bin/Lightmaps/" + uid));
        Assert.Equal(pages, f.Pages.Count);
        Assert.All(f.Pages, p => Assert.Equal((1024, 1024), (p.Width, p.Height)));
        var rgba = f.Rgba(0);
        var bgra = f.Bgra(0);
        Assert.Equal(bgra[2], rgba[0]);
        Assert.Equal(bgra[0], rgba[2]);
    }

    [SkippableFact]
    public void OnlyTheTownScreensHaveLightmaps()
    {
        Require.Install(_fs);
        Assert.Equal(8, _fs.Paths.Count(p => p.StartsWith("bin/lightmaps/", StringComparison.OrdinalIgnoreCase)));
    }
}
