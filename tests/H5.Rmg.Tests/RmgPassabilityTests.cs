using H5.Core.IO;
using H5.Core.Xdb;
using H5.Adventure.Map;

namespace H5.Rmg.Tests;

/// <summary>The adventure passability (H5_Game.exe 00990800) of a generated underground map.</summary>
public class RmgPassabilityTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void UndergroundRockChunk15AndZoneBordersAreRefused()
    {
        var g = new RmgGenerator(f.Db, new RmgOptions { Template = "S1-2P2-4Z4K1S", Size = 2, Underground = true, Seed = 77, Players = 2 });
        var r = g.Generate();
        var map = r.ToAdvMap(new SharedCatalog(f.Xdb));
        // The RMG saves BorderSize 1 (the exe's stock RMG maps carry 1): the outer ring is kind 5.
        Assert.Equal(1, map.BorderSize);
        for (int fi = 0; fi < 2; fi++)
        {
            var fl = map.Floors[fi]!;
            var d = fl.Data!;
            for (int y = 1; y < fl.Height - 1; y++)
                for (int x = 1; x < fl.Width - 1; x++)
                {
                    // 00c0e420: chunk 15 at the tile's top-left vertex 0 (cleared by 0x009198f0 on zone borders and
                    // far from roads and objects) refuses the tile; 00c0e3f0: underground levels above 0x1f (the rock,
                    // 0x00912940 / 0x009159a0) too.
                    if (d.VertexMap15![x, y] == 0) Assert.True(fl.TerrainBlocked(x, y), $"chunk 15 hole ({x},{y},{fi}) walkable");
                    if (fi == 1 && d.VertexFlags![x, y] > 0x1f) Assert.Equal(TileKind.Edge, fl.Kind[y * fl.Width + x]);
                }
            Assert.Equal(TileKind.Edge, fl.Kind[0]);
        }
        // Every start town can be entered: its visit tile is open terrain.
        foreach (var town in r.StartTowns.Values)
        {
            var (ax, ay) = r.Access[town];
            Assert.False(map.Floors[town.Floor]!.TerrainBlocked(ax, ay), $"town {town.Shared} visit tile ({ax},{ay}) refused");
        }
        Assert.Contains(map.Floors[1]!.Kind, k => k == TileKind.Land);
    }
}

/// <summary>True Random Towns maps (generator +0xa5) resolved by the adventure start (0041b450 / 0041b9f0).</summary>
public class RmgRandomTownTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void RandomDwellingsFollowTheirZoneTown()
    {
        var o = new RmgOptions { Template = "S1-2P2-4Z4K1S", Size = 2, Seed = 77, Players = 2, RandomTowns = true };
        var r = new RmgGenerator(f.Db, o).Generate();
        var map = r.ToAdvMap(new SharedCatalog(f.Xdb));
        Assert.Contains(map.Objects, x => x.Kind == ObjectKind.Town && x.TownType == "TOWN_RANDOM_TYPE");
        var (game, _) = Adventure.Engine.Adventure.NewGame(f.Adventure, map, H5.Adventure.Engine.GameSetup.AllPlayers(map, 0, 1));
        Assert.All(game.S.Towns, t => Assert.StartsWith("TOWN_", t.Type));
        Assert.DoesNotContain(game.S.Towns, t => t.Type == "TOWN_RANDOM_TYPE");
        int checkedLinks = 0;
        foreach (var d in map.Objects.Where(x => x.Kind == ObjectKind.Dwelling && x.LinkToTownUid != null && x.PlacedSharedPath != x.SharedPath))
        {
            // 0x0091e910 links a zone's dwellings to its town (RND_TOWN); 0041b9f0 takes that town's DWELLINGS group.
            var town = map.Objects.First(x => x.Uid == d.LinkToTownUid);
            var race = game.S.Towns.First(t => t.Object == town.Index).Type;
            Assert.Contains(d.SharedPath, game.Db.DwellingGroup(race), StringComparer.OrdinalIgnoreCase);
            checkedLinks++;
        }
        Assert.True(checkedLinks > 0);
    }

    /// <summary>
    /// A generated map plays as its saved .h5m (the exe saves, then loads the map): generated in memory with the saved
    /// map's path (RmgResult.ToAdvMap, objects named item_N) and loaded from the reference .h5m (MapLoader), the new game
    /// resolves every random town and random dwelling alike (00bf6d60 hashes "&lt;map path&gt;#xpointer(id(item_N)/Type)").
    /// The True Random Towns island map Largemap5playertest1, looked up in every known install's Maps folder.
    /// </summary>
    [SkippableFact]
    public void GeneratedMapStartsLikeItsSavedMap()
    {
        Require.That(!DataFixture.SkipStockOnly, DataFixture.StockOnlyReason("generates from a stock RMG template that the MMH 5.5 template set does not have"));
        var file = new[] { GameInstall.Locate().Root }.Concat(GameInstall.DefaultLocations())
            .Select(root => InstallPath.ResolveFile(root, "Maps", "Largemap5playertest1.h5m")).FirstOrDefault(p => p != null);
        Require.That(file != null, "Largemap5playertest1.h5m is in no known install's Maps folder");
        using var files = MapFiles.FromH5m(f.Fs, file!);
        var saved = new MapLoader(f.Adventure.Core, new SharedCatalog(f.Xdb)).Load(files);
        var r = new RmgGenerator(f.Db, RmgReference.FromMapXdb(ReadMapXdb(file!))!).Generate();
        var ours = RmgMapSave.Play(r, f.Adventure.Core, f.Fs, folder: saved.XdbPath[..(saved.XdbPath.LastIndexOf('/') + 1)]).Map;
        Assert.Equal(saved.XdbPath, ours.XdbPath);
        Assert.Equal(saved.Objects.Select(o => o.Uid), ours.Objects.Select(o => o.Uid));
        var (a, _) = Adventure.Engine.Adventure.NewGame(f.Adventure, saved, H5.Adventure.Engine.GameSetup.AllPlayers(saved, 0, 1));
        var (c, _) = Adventure.Engine.Adventure.NewGame(f.Adventure, ours, H5.Adventure.Engine.GameSetup.AllPlayers(ours, 0, 1));
        Assert.Equal(a.S.Towns.Select(t => (t.Object, t.Type)), c.S.Towns.Select(t => (t.Object, t.Type)));
        Assert.Equal(saved.Objects.Select(o => o.PlacedSharedPath), ours.Objects.Select(o => o.PlacedSharedPath));
    }

    /// <summary>
    /// A map the RMG screen saves (RmgMapSave.Save, into a scratch Maps folder) is listed as a custom-game map
    /// (MapTagScan over its map-tag.xdb) and loads in the map loader with the generated objects, names and terrain size.
    /// </summary>
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void SavedMapIsListedAndLoads()
    {
        var o = new RmgOptions { Template = "S1-2P2-4Z4K1S", Size = 1, Seed = 1234, Players = 2 };
        var r = new RmgGenerator(f.Db, o).Generate();
        var dir = Path.Combine(Path.GetTempPath(), "h5-rmgsave-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = RmgMapSave.Save(r, new RmgSaveInfo("Test RMG Map", "0F0E0D0C-0B0A-0908-0706-050403020100"), f.Xdb, dir)!;
            Assert.Equal("Test_RMG_Map.h5m", Path.GetFileName(path));
            Assert.Equal("Test_RMG_Map.1.h5m", Path.GetFileName(RmgMapSave.PathFor(dir, "Test RMG Map")));
            var listed = H5.AdvNet.MapTagScan.Scan(f.Fs, new[] { path }).Single(e => e.UserMapFile != null);
            Assert.Equal("Test RMG Map", listed.Name);
            Assert.Equal((r.Generator.W, r.Generator.H), (listed.TileX, listed.TileY));
            using var files = MapFiles.FromH5m(f.Fs, path);
            var map = new MapLoader(f.Adventure.Core, new SharedCatalog(f.Xdb)).Load(files);
            Assert.Equal(r.Objects.Select(x => "item_" + x.ItemId), map.Objects.Select(x => x.Uid));
            Assert.Equal(r.Generator.W, map.TilesX);
        }
        finally { Directory.Delete(dir, true); }
    }

    static string ReadMapXdb(string h5m)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(h5m);
        using var st = zip.Entries.First(e => e.FullName.EndsWith("/map.xdb", StringComparison.OrdinalIgnoreCase)).Open();
        using var ms = new MemoryStream();
        st.CopyTo(ms);
        return TextDecoding.Decode(ms.ToArray());
    }
}
