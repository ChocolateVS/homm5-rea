using System.IO.Compression;
using H5.Core.IO;

namespace H5.AdvNet.Tests;

/// <summary>
/// The custom-game map list from map tags only (H5_Game.exe 00705de0 → 00705800 → 007c2ce0): map-tag.xdb under
/// Maps/Multiplayer, Maps/SingleMissions and Maps/RMG of the data merged with the mounted user maps (Maps\*.h5m).
/// </summary>
public class MapTagScanTests
{
    static string Tag(string name, int version = 3, string teams = "<Item>1</Item><Item>1</Item>", string goal = "", bool custom = false) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><AdvMapDescTag><AdvMapDesc href=\"map.xdb#xpointer(/AdvMapDesc)\"/>" +
        $"<NameFileRef href=\"name.txt\"/><DescriptionFileRef href=\"\"/><TileX>96</TileX><TileY>96</TileY>" +
        (goal.Length > 0 ? "<MapGoal href=\"goal.txt\"/>" : "<MapGoal/>") + $"<CustomMapGoal>{(custom ? "true" : "false")}</CustomMapGoal>" +
        $"<teams>{teams}</teams><thumbnailImages/><HasUnderground>true</HasUnderground><Version>{version}</Version></AdvMapDescTag>";

    static void Zip(string path, DateTime time, params (string Name, string Text)[] files)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in files)
        {
            var e = zip.CreateEntry(name);
            e.LastWriteTime = time;
            using var w = new StreamWriter(e.Open(), new System.Text.UTF8Encoding(false));
            w.Write(text);
        }
    }

    [Fact]
    public void OnlyTagsUnderTheThreeFoldersAreListedFromDataAndUserMaps()
    {
        var dir = Directory.CreateTempSubdirectory("maptags").FullName;
        try
        {
            var t0 = new DateTime(2006, 1, 1);
            Zip(Path.Combine(dir, "data.pak"), t0,
                ("Maps/Multiplayer/MP1/map-tag.xdb", Tag("MP1", goal: "x")), ("Maps/Multiplayer/MP1/name.txt", "Duel"),
                ("Maps/Multiplayer/MP1/goal.txt", "OBJECTIVE_KIND_DEFEAT_ALL"),
                ("Maps/Multiplayer/NEW/map-tag.xdb", Tag("NEW", version: 4)),                 // Version > 3: dropped (007c2d87)
                ("Maps/Scenario/C1M1/map-tag.xdb", Tag("C1M1")),                               // campaign folder: not scanned
                ("Maps/SingleMissions/NOTAG/map.xdb", "<AdvMapDesc/>"),                       // no tag: not listed
                ("Maps/SingleMissions/SM1/map-tag.xdb", Tag("SM1")), ("Maps/SingleMissions/SM1/name.txt", "Single"));
            var maps = Path.Combine(dir, "Maps");
            Directory.CreateDirectory(maps);
            Zip(Path.Combine(maps, "a.h5m"), t0, ("Maps/RMG/GUID/map-tag.xdb", Tag("G")), ("Maps/RMG/GUID/name.txt", "old"));
            Zip(Path.Combine(maps, "b.h5m"), t0.AddDays(1), ("Maps/RMG/GUID/map-tag.xdb", Tag("G")), ("Maps/RMG/GUID/name.txt", "new"));
            Zip(Path.Combine(maps, "c.h5m"), t0, ("Maps/SingleMissions/Cool/map.xdb", "<AdvMapDesc/>"));  // no tag inside
            using var fs = new PakFileSystem();
            fs.Mount(Path.Combine(dir, "data.pak"));
            var list = MapTagScan.Scan(fs, MapTagScan.UserMapFiles(dir));
            Assert.Equal(new[] { "Maps/Multiplayer/MP1/map-tag.xdb", "Maps/SingleMissions/SM1/map-tag.xdb", "Maps/RMG/GUID/map-tag.xdb" },
                list.Select(e => e.TagPath));
            var mp = list[0];
            Assert.Equal(("Duel", CustomMapList.Multiplayer, "goal3", 96, true, null as string),
                (mp.Name, mp.Folder, mp.GoalKey, mp.TileX, mp.HasUnderground, mp.UserMapFile));
            Assert.Equal("Maps/Multiplayer/MP1/map.xdb", mp.MapXdbPath);
            Assert.Equal(new[] { 1, 1 }, mp.TeamSizes);
            Assert.Equal("goal_scenario", list[1].GoalKey);
            // The same path in two user maps counts once, from the newer zip entry.
            var rmg = list[2];
            Assert.Equal(("new", CustomMapList.Generated), (rmg.Name, rmg.Folder));
            Assert.Equal("b.h5m", Path.GetFileName(rmg.UserMapFile));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void HighFlagBitsFilterFfaTeamAndLargeMaps()
    {
        int[] ffa4 = { 1, 1, 1, 1 }, ffa6 = { 1, 1, 1, 1, 1, 1 }, teams = { 2, 2 };
        Assert.True(MapTagScan.Passes(ffa6, MapTagScan.CustomGameFlags));
        Assert.True(MapTagScan.Passes(teams, MapTagScan.NetworkFlags));
        // 0xfffa0005: FFA only (no 0x10000), at most 4 players (no 0x40000).
        Assert.True(MapTagScan.Passes(ffa4, MapTagScan.NetworkMode1Flags));
        Assert.False(MapTagScan.Passes(ffa6, MapTagScan.NetworkMode1Flags));
        Assert.False(MapTagScan.Passes(teams, MapTagScan.NetworkMode1Flags));
    }

    [Fact]
    public void InstallListMatchesTheTagsOnDisk()
    {
        GameInstall install;
        try { install = GameInstall.Locate(); } catch (DirectoryNotFoundException) { return; }
        using var fs = PakFileSystem.OpenInstall(install);
        var users = MapTagScan.UserMapFiles(install.Root);
        var list = MapTagScan.Scan(fs, users);
        // Every stock multiplayer map and single mission has a tag; campaign maps never appear.
        Assert.Contains(list, e => e.TagPath.Equals("Maps/Multiplayer/A2M1/map-tag.xdb", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(list, e => e.TagPath.StartsWith("Maps/Scenario/", StringComparison.OrdinalIgnoreCase));
        Assert.All(list, e => Assert.NotEqual(0, e.Folder));
        // Each tag path is listed once even when several user maps carry it.
        Assert.Equal(list.Count, list.Select(e => e.TagPath.ToLowerInvariant()).Distinct().Count());
    }
}
