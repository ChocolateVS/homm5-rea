using H5.Rmg;

namespace H5.Rmg.Tests;

/// <summary>The RMG screen's default map name (0x00799780 → 0x00797b70, 0x00798110, 0x00798420, 0x00798e40).</summary>
public class RmgMapNameTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    [SkippableFact]
    public void PatternsComeFromUIGameRoot()
    {
        var p = RmgMapName.Patterns.Load(f.Xdb);
        Require.That(p.MapName.Length > 0, "UIGameRoot MapNamePatternFileRef text");
        Assert.Equal("<value=size><value=level><value=monster><value=player> RMG Map <value=number>", p.MapName);
        Assert.Equal("rmg_map_<value=number>", p.GoodFileName);
        Assert.Equal(DataFixture.Mmh55 ? "MMH55 RMG Map <value=number>" : "Custom Template RMG Map <value=number>", p.CustomTemplate);
        Assert.Equal(" ", p.Internal("EP_NUMBER_OF_MAP_LEVELS", 0));
        Assert.Equal("L", p.Internal("EP_NUMBER_OF_MAP_LEVELS", 1));
        Assert.Equal("I", p.Internal("EP_MONSTER_LEVEL", 4));
        Assert.Equal("", p.Internal("EP_MONSTER_LEVEL", 5));
    }

    /// <summary>Names of maps the stock exe saved without a typed name (the install's Maps folder): size, levels,
    /// monsters, players item indices and the number.</summary>
    [SkippableTheory]
    [InlineData("L I4 RMG Map 001", 3, 0, 4, 2, 1)]
    [InlineData("T I2 RMG Map 002", 0, 0, 4, 0, 2)]
    [InlineData("S W8 RMG Map 003", 1, 0, 0, 6, 3)]
    [InlineData("M VS4 RMG Map 008", 2, 0, 3, 2, 8)]
    [InlineData("XL S5 RMG Map 012", 4, 0, 2, 3, 12)]
    public void NamesMatchTheExeSavedMaps(string expected, int size, int levels, int monsters, int players, int n)
    {
        var p = RmgMapName.Patterns.Load(f.Xdb);
        Require.That(p.MapName.Length > 0, "UIGameRoot MapNamePatternFileRef text");
        RmgMapName.Row R(string ep, int i) => new(true, p.Internal(ep, i));
        Assert.Equal(expected, RmgMapName.MapName(p.MapName, p.CustomTemplate, false, R("EP_MAP_SIZE", size),
            R("EP_NUMBER_OF_MAP_LEVELS", levels), R("EP_MONSTER_LEVEL", monsters), R("EP_NUMBER_OF_PLAYERS", players), n));
    }

    [Fact]
    public void UncheckedRowsAndTheCustomTemplate()
    {
        const string pattern = "<value=size><value=level><value=monster><value=player> RMG Map <value=number>";
        var off = new RmgMapName.Row(false, "XL");
        Assert.Equal("rnd rnd rnd rnd  RMG Map 007", RmgMapName.MapName(pattern, "C <value=number>", false, off, off, off, off, 7));
        Assert.Equal("Srnd rnd 2 RMG Map 010", RmgMapName.MapName(pattern, "", false, new(true, "S"), off, off, new(true, "2"), 10));
        Assert.Equal("C 1234", RmgMapName.MapName(pattern, "C <value=number>", true, off, off, off, off, 1234));
        Assert.Equal("C ", RmgMapName.MapName(pattern, "C <value=number>", true, off, off, off, off, 0));
        Assert.Equal("rmg_map_001", RmgMapName.FileName("rmg_map_<value=number>", 1));
        Assert.Equal("a1b1", RmgMapName.Substitute("a<value=x>b<value=x>", "x", "1"));
        Assert.Equal("<VALUE=x>", RmgMapName.Substitute("<VALUE=x>", "x", "1"));
    }

    [Fact]
    public void NumbersAreTheTrailingDigits()
    {
        Assert.Equal(1, RmgMapName.TrailingNumber("L I4 RMG Map 001"));
        Assert.Equal(12, RmgMapName.TrailingNumber("rmg_map_012 \t\r\n"));
        Assert.Null(RmgMapName.TrailingNumber("HARD :"));
        Assert.Null(RmgMapName.TrailingNumber(""));
        Assert.Equal(1, RmgMapName.TrailingNumber("1"));
        Assert.Equal(872, RmgMapName.TrailingNumber("B47AC068-E875-43F6-B71E-B5141D49B872"));

        var used = RmgMapName.Scan(new[]
        {
            ("L I4 RMG Map 001", "Maps/RMG/77B0B12F-CA51-4C3C-8FD9-AC5E7FAA14AA/map.xdb"),
            ("T I2 RMG Map 002", "Maps/RMG/DCB7168A-BB0D-4D57-B819-72CC9898019D/map.xdb"),
            ("2 player hard", "Maps/RMG/B47AC068-E875-43F6-B71E-B5141D49B872/map.xdb"),
            ("four", "Maps/RMG/00000000-0000-0000-0000-000000000004/map.xdb"),
        });
        Assert.Equal(new[] { 1, 2, 4, 872 }, used.Order());
        Assert.Equal(3, RmgMapName.FirstFree(used));
        RmgMapName.AddNumbers(used, "rmg_map_003", "x");
        Assert.Equal(5, RmgMapName.FirstFree(used));
        Assert.Equal(1, RmgMapName.FirstFree(new HashSet<int> { 0, -1 }));
    }
}
