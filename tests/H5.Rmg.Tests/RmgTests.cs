using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Core.Data;
using H5.Core.IO;
using H5.Core.Xdb;
using H5.Rmg;
using System.Text.RegularExpressions;

namespace H5.Rmg.Tests;

/// <summary>
/// The RMG data, loaded once per test process and shared by every test class (an xunit collection fixture would
/// serialise the classes; they only read it, so they run in parallel).
/// </summary>
public sealed class RmgFixture
{
    sealed class Data
    {
        public readonly PakFileSystem Fs = PakFileSystem.OpenInstall(GameInstall.Locate());
        public readonly XdbLoader Xdb;
        public readonly RmgDatabase Db;
        public readonly Lazy<AdventureDb> Adv;

        public Data()
        {
            Xdb = new XdbLoader(Fs);
            Db = RmgDatabase.Load(Xdb);
            Adv = new(() => AdventureDb.Load(GameDatabase.Load(Fs), Fs));
        }
    }

    static readonly Lazy<Data> Shared = new(() => new Data());

    public PakFileSystem Fs => Shared.Value.Fs;
    public XdbLoader Xdb => Shared.Value.Xdb;
    public RmgDatabase Db => Shared.Value.Db;
    public AdventureDb Adventure => Shared.Value.Adv.Value;

    public RmgResult Generate(string template, int size, int seed, int players, params int[] races)
    {
        var o = new RmgOptions { Template = template, Size = size, Seed = seed, Players = players };
        o.PlayerRaces.AddRange(races);
        return new RmgGenerator(Db, o).Generate();
    }

    /// <summary>
    /// Runs one template's checks per item on the thread pool (generation only reads the shared data) and rethrows
    /// the first failure in item order, so a sweep reports what the sequential loop would have.
    /// </summary>
    public static void EachInParallel<T>(IEnumerable<T> items, Action<T> check)
    {
        var list = items.ToList();
        var errors = new Exception?[list.Count];
        Parallel.For(0, list.Count, i => { try { check(list[i]); } catch (Exception e) { errors[i] = e; } });
        if (errors.FirstOrDefault(e => e != null) is { } first) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
    }
}

public class RandomTests
{
    [Fact]
    public void LcgMatchesExeFormula()
    {
        // s' = s·0x343FD + 0x269EC3 (mod 2^64); Next(n) = ((s >> 16) & (2^47-1)) % n.
        var r = new RmgRandom(12345);
        ulong s = 12345;
        for (int i = 0; i < 1000; i++)
        {
            s = unchecked(s * 0x343FDUL + 0x269EC3UL);
            Assert.Equal((int)(((s >> 16) & 0x7FFF_FFFF_FFFFUL) % 97), r.Next(97));
        }
        Assert.Equal(1000, r.Counter);
    }

    [Fact]
    public void NegativeSeedsAreSignExtended()
    {
        var a = new RmgRandom(-5);
        ulong s = unchecked((ulong)-5L);
        s = unchecked(s * 0x343FDUL + 0x269EC3UL);
        Assert.Equal((int)(((s >> 16) & 0x7FFF_FFFF_FFFFUL) % 1000), a.Next(1000));
    }

    [Fact]
    public void ZeroRangeDoesNotDraw()
    {
        var r = new RmgRandom(1);
        Assert.Equal(0, r.Next(0));
        Assert.Equal(0, r.Counter);
    }

    [Fact]
    public void ShuffleIsMsvcRandomShuffle()
    {
        var a = Enumerable.Range(0, 20).ToList();
        var r1 = new RmgRandom(9);
        r1.Shuffle(a);
        var b = Enumerable.Range(0, 20).ToList();
        var r2 = new RmgRandom(9);
        for (int i = 1; i < b.Count; i++) { int j = r2.Next(i + 1); (b[i], b[j]) = (b[j], b[i]); }
        Assert.Equal(b, a);
        Assert.Equal(19, r1.Counter);
    }
}

public class HashMapTests
{
    [Fact]
    public void IteratesByBucketThenNewestFirst()
    {
        var m = new NivalHashMap<string>();     // 13 buckets
        m.Add(1, "a"); m.Add(14, "b"); m.Add(2, "c"); m.Add(-1, "d");
        // -1 → 0xFFFFFFFF % 13 = 3; bucket 1 holds 14 then 1 (head insertion).
        Assert.Equal(new[] { 14, 1, 2, -1 }, m.Items().Select(i => i.Key).ToArray());
    }

    [Fact]
    public void GrowsToNextPrimeWhenFull()
    {
        var m = new NivalHashMap<int>();
        for (int i = 0; i < 14; i++) m.Add(i, i);   // the 14th insert rehashes to 29 buckets
        Assert.Equal(Enumerable.Range(0, 14), m.Items().Select(i => i.Key));
        Assert.Equal(14, m.Count);
    }
}

public class GeneratorTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    [Fact]
    public void LoadsStockData()
    {
        Assert.True(f.Db.Templates.Count >= 20);
        Assert.Equal(12, f.Db.Races.Count);
        Assert.Equal(1000, f.Db.Params.BasicLevelGuardPower);
        Assert.Equal(7, f.Db.Race(3).Mines.Count);
        Assert.Contains(f.Db.Creatures, c => c.Id == "CREATURE_FOOTMAN" && c.Power > 0);
    }

    [StockTheory("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    // Player races of the user's RMG maps (Maps/*_RMG_Map_*.h5m): player 1 was fixed on the setup
    // screen (Dungeon/Preserve), the others were drawn by the generator. Zone creation reproduces them.
    [InlineData("S1-2P2-4Z4K1S", 1, 1736315553, 4, 6, new[] { 6, 8, 3, 10 })]   // S_S4_RMG_Map_009
    [InlineData("S1-2P2-4Z4K1S", 1, 1736402108, 4, 6, new[] { 6, 3, 5, 4 })]    // S_S4_RMG_Map_010
    [InlineData("S0-1P2Z2K3T", 0, 1658912490, 2, 4, new[] { 4, 9 })]            // T_I2_RMG_Map_002
    public void ReproducesReferenceRaces(string template, int size, int seed, int players, int firstRace, int[] expected)
    {
        var r = f.Generate(template, size, seed, players, firstRace);
        var races = Enumerable.Range(1, players).Select(p => r.Generator.Zones.First(z => z.Player == p).Race).ToArray();
        Assert.Equal(expected, races);
    }

    [StockTheory("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    // Start towns of the nine stock RMG maps (Maps/*_RMG_Map_*.h5m), position and race as saved: the zone radius
    // (0x00905070) and border distance (0x00904240) are truncated, a centre is tested against the zones placed before
    // it only; the races are passed as on the map (fixed and random races take the same draws).
    [InlineData("S3-4P2-4Z4K1M", 3, 1638846894, new[] { 3, 4, 4, 8 }, new[] { 150, 89, 60, 143, 47, 66, 91, 68 })]          // L_I4_RMG_Map_001
    [InlineData("S3-4P2-4Z4K1M", 3, 1735349587, new[] { 6, 3, 9, 4 }, new[] { 133, 154, 33, 48, 38, 132, 116, 51 })]        // L_S4_RMG_Map_006
    [InlineData("S1-2P2-4Z4K1S", 2, 1736932596, new[] { 6, 10, 6, 8 }, new[] { 14, 99, 103, 34, 47, 59, 108, 90 })]         // M_S4_RMG_Map_011
    [InlineData("S1-2P2-4Z4K1S", 2, 1735525453, new[] { 7, 8, 7, 3 }, new[] { 124, 115, 36, 99, 98, 15, 16, 43 })]          // M_VS4_RMG_Map_008
    [InlineData("S1-2P2-4Z4K1S", 1, 1736315553, new[] { 6, 8, 3, 10 }, new[] { 86, 48, 18, 56, 31, 8, 54, 70 })]            // S_S4_RMG_Map_009
    [InlineData("S1-2P2-4Z4K1S", 1, 1736402108, new[] { 6, 3, 5, 4 }, new[] { 26, 22, 72, 27, 71, 73, 12, 62 })]            // S_S4_RMG_Map_010
    [InlineData("S1-2P2-8Z8K2S", 1, 1659441912, new[] { 5, 4, 8, 6, 8, 8, 8, 8 }, new[] { 55, 52, 6, 66, 54, 89, 47, 23, 7, 9, 25, 54, 85, 61, 77, 14 })]   // S_W8_RMG_Map_003
    [InlineData("S0-1P2Z2K3T", 0, 1658912490, new[] { 4, 9 }, new[] { 16, 51, 58, 44 })]                                    // T_I2_RMG_Map_002
    [InlineData("S3-5P2-8Z8K2M", 4, 1749350260, new[] { 6, 8, 4, 5, 6 }, new[] { 182, 94, 42, 173, 44, 109, 125, 156, 124, 66 })]   // XL_S5_RMG_Map_012
    public void ReproducesReferenceTownPositions(string template, int size, int seed, int[] races, int[] expected)
    {
        var r = f.Generate(template, size, seed, races.Length, races);
        var towns = Enumerable.Range(0, races.Length).SelectMany(p => new[] { r.StartTowns[p].X, r.StartTowns[p].Y }).ToArray();
        Assert.Equal(expected, towns);
    }

    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void SameSeedSameMap()
    {
        var a = f.Generate("S1-2P2-4Z4K1S", 1, 4242, 4);
        var b = f.Generate("S1-2P2-4Z4K1S", 1, 4242, 4);
        Assert.Equal(a.Objects.Select(o => (o.Shared, o.X, o.Y, o.Quarter, o.Amount)), b.Objects.Select(o => (o.Shared, o.X, o.Y, o.Quarter, o.Amount)));
        Assert.Equal(a.Generator.Rng.Counter, b.Generator.Rng.Counter);
    }

    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void ZonesCoverTheMapAndAreSeparated()
    {
        var r = f.Generate("S1-2P2-4Z4K1S", 1, 99, 4);
        var g = r.Generator;
        var fl = g.Floors[0];
        int assigned = fl.Zone.Count(z => z != -1);
        Assert.True(assigned > g.W * g.H * 9 / 10, $"only {assigned} of {g.W * g.H} tiles in zones");
        Assert.All(g.Zones, z => Assert.InRange(z.Tiles.Count, g.W * g.H / 8, g.W * g.H / 2));
        Assert.Equal(0, r.Unreachable);
        Assert.Equal(4, r.StartTowns.Count);
    }
}

/// <summary>Split from GeneratorTests so the long generator runs execute in parallel.</summary>
public class GeneratorTemplateSweepTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    /// <summary>
    /// Every template at the smallest size the RMG screen lists it for (exe 0x0090c880), with its most players:
    /// one start town per player while start zones last (exe 0x0090bd80 hands player records to start zones only).
    /// </summary>
    [Fact]
    public void EveryTemplateGeneratesAtItsSmallestListedSize()
    {
        RmgFixture.EachInParallel(f.Db.Templates.Values.Where(t => !t.TestTemplate), t =>
        {
            var (size, ug) = Enumerable.Range(0, 7).SelectMany(s => new[] { (s, false), (s, true) })
                .First(c => t.ListedFor(c.Item1, c.Item2, false, t.MaxPlayers));
            var o = new RmgOptions { Template = t.Name, Size = size, Underground = ug, Seed = 31337, Players = t.MaxPlayers };
            var r = new RmgGenerator(f.Db, o).Generate();
            int starts = t.Zones.Count(z => z.CanBePlayerStart);
            Assert.True(r.StartTowns.Count == Math.Min(r.Generator.Players, starts), $"{t.Name}: {r.StartTowns.Count} start towns");
            // Underground treasures (0x00906380) come after the statics and test only the tile's flags (0x0091f8a0), so a
            // pocket inside an underground static mass can hold one; on the surface every object is reachable.
            var bad = r.Warnings.Where(w => w.StartsWith("unreachable") && !w.Contains("floor 1")).ToList();
            Assert.True(bad.Count == 0, $"{t.Name}: " + string.Join("; ", bad.Take(4)));
        });
    }
}

/// <summary>Split from GeneratorTests so the long generator runs execute in parallel.</summary>
public class GeneratorWaterSweepTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    /// <summary>
    /// The water option (exe 0x0090bd80 → CGameWaterBorderedZone 0x00bae920, 0x00904770 → vf 0x24 0x00bae0f0): every
    /// listed template at its smallest water size generates; each surface zone loses its tiles with border distance
    /// below the width to the sea (zone −1, depth grid written by 0x00916790) and keeps border distance ≥ 0 on its land.
    /// </summary>
    [Fact]
    public void WaterOptionBordersEverySurfaceZone()
    {
        int unreachable = 0, generated = 0;
        RmgFixture.EachInParallel(f.Db.Templates.Values.Where(t => !t.TestTemplate), t =>
        {
            int? size = Enumerable.Range(0, 7).Cast<int?>().FirstOrDefault(s => t.ListedFor(s, false, true, t.MaxPlayers));
            if (size == null) return;   // hygiene: a template listed for no size with water; the count below needs some that are
            Interlocked.Increment(ref generated);
            var o = new RmgOptions { Template = t.Name, Size = size.Value, Seed = 4711, Players = t.MaxPlayers, WaterAmount = 2 };
            var r = new RmgGenerator(f.Db, o).Generate();
            var g = r.Generator;
            Assert.True(g.HasWater);
            var fl = g.Floors[0];
            Assert.All(fl.Zones.Values, z => Assert.Equal(RmgZoneClass.WaterBordered, z.Class));
            Assert.Contains(fl.Zones.Values, z => z.WaterTiles.Count > 0);
            Assert.All(fl.Zones.Values, z => Assert.All(z.Tiles, p => Assert.True(fl.BorderDist[fl.At(p.X, p.Y)] >= 0)));
            Assert.Contains(fl.Depth, b => b == 0xff);
            int starts = t.Zones.Count(z => z.CanBePlayerStart);
            Assert.True(r.StartTowns.Count == Math.Min(g.Players, starts), $"{t.Name}: {r.StartTowns.Count} start towns");
            Interlocked.Add(ref unreachable, r.Warnings.Count(w => w.StartsWith("unreachable") && !w.Contains("floor 1")));
            Assert.Contains(r.Objects, ob => ob.Note == "water treasure");
        });
        Assert.True(generated > 0, "no template listed with water");
        Assert.Equal(0, unreachable);
    }
}

/// <summary>Split from GeneratorTests so the long generator runs execute in parallel.</summary>
public class GeneratorTerrainTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    /// <summary>
    /// Lakes (exe 0x00924940 → 0x00916f80): the depth grid is written under lake tiles and the tiles with more than
    /// two 0x80 neighbours become 0x82; mountains raise the ground (0x00915e00) before the height pass.
    /// </summary>
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void LakesWriteTheDepthGridAndBlockTheirTiles()
    {
        var r = f.Generate("S3-4P2-4Z4K1M", 4, 1638846894, 4);
        var fl = r.Generator.Floors[0];
        Assert.Contains(fl.Flags, x => x == (TileFlags.Lake | TileFlags.Blocked));
        Assert.Contains(fl.Depth, b => b > 0x8c);
    }

    /// <summary>
    /// Per-vertex terrain layers (exe 0x00913510 / 0x00c0f140 / 0x00c0f7a0, base and transitions 0x00918270): the stock
    /// map T_I2_RMG_Map_002 (S0-1P2Z2K3T, tiny, seed 1658912490, Preserve vs Fortress) carries the layers below in this
    /// order; its zone tiles and the transitive DarkGround (208 vertices: 176 at 255, 32 at 0x80) and Snow_(2) (2582)
    /// counts are reproduced exactly (the roads differ with the object positions).
    /// </summary>
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void TerrainLayersMatchTheStockMap()
    {
        var o = new RmgOptions { Template = "S0-1P2Z2K3T", Size = 0, Seed = 1658912490, Players = 2, ResourceLevel = 0, ExpLevel = 0 };
        o.PlayerRaces.AddRange(new[] { 4, 9 });
        var fl = new RmgGenerator(f.Db, o).Generate().Generator.Floors[0];
        Assert.Equal(new[] { "Haven/Dark_Grass", "Haven/Used_Grass", "Necropolis/DarkGround", "Snow/Snow_(2)", "Haven/StoneRoad", "Snow/SnowRoad" },
            fl.Layers.Select(l => l.Tile.Replace("RMG/Tiles/", "").Replace(".xdb", "")));
        var dark = fl.Layers[2].Weights;
        Assert.Equal((208, 176, 32), (dark.Count(w => w > 0), dark.Count(w => w == 255), dark.Count(w => w == 0x80)));
        Assert.Equal(2582, fl.Layers[3].Weights.Count(w => w == 255));
    }

    /// <summary>
    /// Shipyards (exe 0x00bac930): with the water option every Shipyard zone of S3-5P2-8Z8K2M (8) gets one per round
    /// (two rounds above size 100), each with a guard and a ShipTile whose tile the adventure map reads as water.
    /// </summary>
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void WaterZonesBuildShipyards()
    {
        var o = new RmgOptions { Template = "S3-5P2-8Z8K2M", Size = 4, Seed = 1, Players = 8, WaterAmount = 2 };
        var r = new RmgGenerator(f.Db, o).Generate();
        var map = r.ToAdvMap(new SharedCatalog(f.Xdb));
        var yards = map.Objects.Where(m => m.Kind == ObjectKind.Shipyard).ToList();
        Assert.Equal(16, yards.Count);
        Assert.Equal(16, r.Objects.Count(x => x.Note == "shipyard guard"));
        var fl = map.Floors[0]!;
        Assert.All(yards, y => Assert.True(fl.IsWater(y.Pos.X + y.ShipTile!.Value.X, y.Pos.Y + y.ShipTile.Value.Y)));
    }

    /// <summary>
    /// Point lights of the underground classes (exe 0x00bab980 / 0x0092a190 / 0x00927f90 for statics, 0x00babbf0 /
    /// 0x0092a400 / 0x00928220 for towns): a lit static carries one light, Pos.z in [zMin, zMax), radius in
    /// [LightRadiusMin, LightRadiusMax); an underground town four at (0, ±5) / (±5, 0), z 5..7, radius 12..21.
    /// </summary>
    [Fact]
    public void UndergroundObjectsCarryTheirPointLights()
    {
        var p = f.Db.Params;
        int lit = 0;
        foreach (var t in f.Db.Templates.Values.Where(t => !t.TestTemplate).OrderBy(t => t.Name, StringComparer.Ordinal).Take(12))
        {
            int? size = Enumerable.Range(0, 7).Cast<int?>().FirstOrDefault(s => t.ListedFor(s, true, false, t.MaxPlayers));
            if (size == null) continue;
            var r = new RmgGenerator(f.Db, new RmgOptions { Template = t.Name, Size = size.Value, Underground = true, Seed = 77, Players = t.MaxPlayers }).Generate();
            foreach (var o in r.Objects.Where(o => o.PointLights.Count > 0))
            {
                Assert.Equal(1, o.Floor);
                if (o.Def.Tag == "AdvMapTownShared")
                {
                    Assert.Equal(new[] { (0, -5), (0, 5), (-5, 0), (5, 0) }, o.PointLights.Select(l => (l.X, l.Y)));
                    Assert.All(o.PointLights, l => Assert.True(l.Z is >= 5 and < 8 && l.Radius is >= 12 and < 22));
                }
                else
                {
                    Assert.Single(o.PointLights);
                    var l = o.PointLights[0];
                    Assert.True(l.Z >= p.LightZMin && (l.Z < p.LightZMax || p.LightZMax == p.LightZMin));
                    Assert.True(l.Radius >= p.LightRadiusMin && (l.Radius < p.LightRadiusMax || p.LightRadiusMax == p.LightRadiusMin));
                    lit++;
                }
            }
            // The adventure map carries them (MapObject.PointLights), position relative to the object.
            var map = r.ToAdvMap(new SharedCatalog(f.Xdb));
            for (int i = 0; i < r.Objects.Count; i++)
                Assert.Equal(r.Objects[i].PointLights.Select(l => ((float)l.X, (float)l.Y, (float)l.Z, (float)l.Radius)),
                    map.Objects[i].PointLights.Select(l => (l.X, l.Y, l.Z, l.Radius)));
        }
        Assert.True(lit > 0);
    }

    [Fact]
    public void ScreenListsTemplatesLikeTheExe()
    {
        var t = new RmgTemplate { Name = "t", MinMapSize = 30, MaxMapSize = 35, MinPlayers = 2, MaxPlayers = 4 };
        Assert.True(t.ListedFor(3, false, false, 4));     // 31 units
        Assert.False(t.ListedFor(2, false, false, 4));    // 18
        Assert.False(t.ListedFor(2, true, false, 2));     // underground doubles: 2 x 18 = 36 > 35
        Assert.True(new RmgTemplate { MinMapSize = 30, MaxMapSize = 40 }.ListedFor(2, true, false, null));
        Assert.False(t.ListedFor(3, false, false, 5));    // players above the maximum
        Assert.True(t.ListedFor(null, null, false, null));
        Assert.True(t.ListedFor(4, false, true, 2));      // water: round(47 x 0.7) = 33
        t.TestTemplate = true;
        Assert.False(t.ListedFor(3, false, false, 4));
    }

    /// <summary>
    /// MMH55's 4P-Diamond-XL-# allows 8 players but has 4 start zones: the exe gives start zones to the first 4
    /// player records (0x0090bd80) and still writes 8 active players (0x009058e0: ActivePlayer for i &lt; Players).
    /// </summary>
    [SkippableFact]
    public void MorePlayersThanStartZonesKeepsTheExtraPlayersActive()
    {
        var t = Require.Found(f.Db.Templates.Values.FirstOrDefault(t => t.Zones.Count(z => z.CanBePlayerStart) < t.MaxPlayers),
            "an RMG template with fewer start zones than players");
        var (size, ug) = Enumerable.Range(0, 7).SelectMany(s => new[] { (s, false), (s, true) })
            .First(c => t.ListedFor(c.Item1, c.Item2, false, t.MaxPlayers));
        var r = new RmgGenerator(f.Db, new RmgOptions { Template = t.Name, Size = size, Underground = ug, Seed = 7, Players = t.MaxPlayers }).Generate();
        Assert.Equal(t.Zones.Count(z => z.CanBePlayerStart), r.StartTowns.Count);
        var map = r.ToAdvMap(new SharedCatalog(f.Xdb));
        Assert.Equal(t.MaxPlayers, map.Players.Count(p => p.Active));
    }

    /// <summary>
    /// Object rules traced in H5_Game.exe (docs/rules/AUDIT_RMG.md): guards use two-stack army templates part of the
    /// time (0x00ba7690), shrines are Shrines of Magic (0x00920000), BuffPoints place nothing (0x00918b30), loose
    /// treasures come from the 9-entry table (0x0091f8a0), each zone gets tiles/4000 + 1 Redwood Observatories.
    /// </summary>
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void ObjectRulesFollowTheExe()
    {
        var o = new RmgOptions { Template = "S1-2P2-4Z4K1S", Size = 2, Seed = 1736932596, Players = 4 };
        var g = new RmgGenerator(f.Db, o);
        var r = g.Generate();
        var guards = r.Objects.Where(x => x.Def.Tag == "AdvMapMonsterShared").ToList();
        Assert.Contains(guards, x => x.AdditionalStacks.Count > 0);
        Assert.All(guards, x => Assert.True(x.Amount >= 0));
        Assert.All(r.Objects.Where(x => x.Def.Tag == "AdvMapShrineShared"), x => Assert.Contains("Shrine_Of_Magic_", x.Shared));
        var buffs = g.Zones.Select(z => f.Db.Race(z.Race)).SelectMany(p => p.Buffs).Select(b => b.Shared).ToHashSet();
        Assert.DoesNotContain(r.Objects, x => buffs.Contains(x.Shared) && x.Note == "buff building");
        Assert.All(r.Objects.Where(x => x.Note is "treasure" or "chest"), x => Assert.Matches(@"MapObjects/(Campfire|Chest|Crystal|Gems|Gold|Mercury|Ore|Sulfur|Wood)\.", x.Shared));
        int observatories = r.Objects.Count(x => x.Note == "redwood observatory");
        Assert.Equal(g.Zones.Sum(z => z.Tiles.Count / 4000 + 1), observatories);
    }

    /// <summary>
    /// Underground zones get their loose treasures and chests too, after the statics: 0x00907150 calls 0x00905e60
    /// only for zones with floor +0xf4 == 0, and 0x00906380 ("additional objects set") calls it for the others.
    /// </summary>
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void UndergroundZonesGetTreasuresAfterTheStatics()
    {
        var o = new RmgOptions { Template = "S1-2P2-4Z4K1S", Size = 2, Underground = true, Seed = 77, Players = 2 };
        var g = new RmgGenerator(f.Db, o);
        var r = g.Generate();
        var under = g.Zones.Where(z => z.Floor == 1 && z.Def.TreasureDensity > 0).ToList();
        Assert.NotEmpty(under);
        Assert.Contains(r.Objects, x => x.Floor == 1 && x.Note == "treasure");
        // The underground treasures come after the statics in the object list.
        int lastStatic = r.Objects.FindLastIndex(x => x.Note == "static");
        Assert.All(r.Objects.Where(x => x.Floor == 1 && x.Note is "treasure" or "chest"), x => Assert.True(r.Objects.IndexOf(x) > lastStatic));
    }

    /// <summary>
    /// 0x00912940 (floor 0 flag 1, floor 1 flag 0): the surface starts at level 0x10 / height 6, the underground at
    /// 0x20 / 36 with the edge bands (32 / 26 / 21, heights 36 / 30 / 24) and 0x10 / 18 inside; the rock fill raises
    /// vertices to 0x20 / 36; the map's terrain carries the grids (chunks 5, 7, 15).
    /// </summary>
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void TerrainGridsFollowTheExe()
    {
        var g = new RmgGenerator(f.Db, new RmgOptions { Template = "S1-2P2-4Z4K1S", Size = 2, Underground = true, Seed = 77, Players = 2 });
        var r = g.Generate();
        var fresh = new RmgFloor(1, 136, 136);
        Assert.Equal(32, fresh.Level[fresh.Lv(0, 10)]);
        Assert.Equal(26, fresh.Level[fresh.Lv(1, 10)]);
        Assert.Equal(21, fresh.Level[fresh.Lv(10, 2)]);
        Assert.Equal(16, fresh.Level[fresh.Lv(10, 10)]);
        Assert.Equal(36f, fresh.Heights[fresh.Lv(0, 10)], 3);
        Assert.Equal(30f, fresh.Heights[fresh.Lv(1, 10)], 3);
        Assert.Equal(18f, fresh.Heights[fresh.Lv(10, 10)], 3);
        Assert.Equal(0x20, fresh.Level[fresh.Lv(136, 136)]);
        Assert.Equal(0x20, fresh.Level[fresh.Lv(135, 50)]);   // 135 >= 136 - 136 % 3
        var u = g.Floors[1];
        Assert.Contains(Enumerable.Range(0, u.Level.Length), i => u.Level[i] == 0x20 && Math.Abs(u.Heights[i] - 36f) < 1e-3f && i / (u.W + 1) is > 4 and < 120);
        Assert.All(g.Floors[0].Level, l => Assert.Equal(0x10, l));
        Assert.InRange(g.Floors[0].Heights.Max(), 6f, 16f);   // mountains (0x00915e00) add up to 2·3.5 per offset; the stock T_I2 002 reaches 14.19
        var map = r.ToAdvMap(new SharedCatalog(f.Xdb));
        Assert.Equal(u.Heights, map.Floors[1]!.Data!.Heights.Data);
        Assert.Equal(u.Level, map.Floors[1]!.Data!.VertexFlags!.Data);
        Assert.Contains(map.Floors[0]!.Data!.VertexMap15!.Data, b => b == 0);
    }
}

/// <summary>Split from GeneratorTests so the long generator runs execute in parallel.</summary>
public class GeneratorUndergroundTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    /// <summary>
    /// 0x0090bd80: underground zones share one class (dwarven when the builder draw is odd, else Next(2)), and vf 0x1c
    /// gives their object preset (SubInferno 0, Dwarven 2, Subterra 6); underground statics are placed; teleports carry
    /// GroupID = min zone x 100 + max zone (0x00914980), two per group; towns get a Specialization (0x00923e50).
    /// </summary>
    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void UndergroundClassesStaticsAndTeleportGroups()
    {
        RmgFixture.EachInParallel(new[] { 77, 78, 79, 80 }, seed =>
        {
            var g = new RmgGenerator(f.Db, new RmgOptions { Template = "S1-2P2-4Z4K1S", Size = 2, Underground = true, Seed = seed, Players = 2 });
            var r = g.Generate();
            var under = g.Zones.Where(z => z.Floor == 1).ToList();
            Assert.NotEmpty(under);
            Assert.Single(under.Select(z => z.Class).Distinct());
            var cls = under[0].Class;
            Assert.Equal((g.BuilderDraw & 1) != 0, cls == RmgZoneClass.Dwarven);
            Assert.All(under, z => Assert.Equal(cls switch { RmgZoneClass.SubInferno => 0, RmgZoneClass.Dwarven => 2, _ => 6 }, z.Preset));
            Assert.All(g.Zones.Where(z => z.Floor == 0), z => Assert.Equal(RmgZoneClass.Game, z.Class));
            Assert.Contains(r.Objects, o => o.Floor == 1 && o.Note == "static");
            var groups = r.Objects.Where(o => o.GroupId != null).GroupBy(o => o.GroupId).ToList();
            Assert.All(groups, gr => Assert.Equal(2, gr.Count()));
            Assert.All(r.StartTowns.Values, t => Assert.NotNull(t.Specialization));
        });
    }
}

/// <summary>Split from GeneratorTests so the long generator runs execute in parallel.</summary>
public class GeneratorRoadTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    /// <summary>
    /// Roads (0x0091aee0 via 0x0091bdb0 and 0x0091bf90): the pass-bucket search gives the same maps as the literal
    /// full-scan transcription of the exe's loop; main roads (flag 8) start at the town.
    /// </summary>
    [Fact]
    public void RoadSearchMatchesTheFullScanTranscription()
    {
        var t = f.Db.Templates.Values.First(t => !t.TestTemplate && t.ListedFor(1, false, false, t.MinPlayers));
        foreach (int seed in new[] { 3, 1234 })
        {
            var o = new RmgOptions { Template = t.Name, Size = 1, Seed = seed, Players = t.MinPlayers };
            var a = new RmgGenerator(f.Db, o);
            var ra = a.Generate();
            RmgGenerator.FullScanRoadSearch = true;
            try
            {
                var b = new RmgGenerator(f.Db, o);
                var rb = b.Generate();
                Assert.Equal(ra.Objects.Select(x => (x.Shared, x.X, x.Y)), rb.Objects.Select(x => (x.Shared, x.X, x.Y)));
                Assert.Equal(a.Floors[0].Flags, b.Floors[0].Flags);
                Assert.Equal(a.Rng.Counter, b.Rng.Counter);
            }
            finally { RmgGenerator.FullScanRoadSearch = false; }
            foreach (var z in a.Zones.Where(z => z.TownPlaced && z.Network.Count > 0))
                Assert.Equal((float)z.TownPos!.Value.X, z.Network[0].X);
            Assert.Contains(a.Floors[0].Flags, fl => (fl & TileFlags.MainRoad) != 0);
        }
    }

    /// <summary>
    /// The nine stock RMG maps (Maps/*_RMG_Map_*.h5m) object for object: shared, position and floor of every object in
    /// map.xdb order (the exe's creation order), with the template, size, seed, players, monster strength, resource and
    /// experience levels and the player races read from the map. The road builder 0x0091aee0 sums its costs under the
    /// game's x87 control word (0x009dc690: 24-bit precision, round toward zero); rounded to nearest, a few road tiles
    /// moved and the statics tested against them diverged (first difference after 45 .. 1540 objects). The surface
    /// terrain then matches bit for bit: heights (every FADD / FMUL / FDIV / FSQRT of 0x00918180 chopped to 24 bits),
    /// the depth grid and the texture layers.
    /// </summary>
    [StockTheory("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    [InlineData("L_I4_RMG_Map_001")]
    [InlineData("L_S4_RMG_Map_006")]
    [InlineData("M_S4_RMG_Map_011")]
    [InlineData("M_VS4_RMG_Map_008")]
    [InlineData("S_S4_RMG_Map_009")]
    [InlineData("S_S4_RMG_Map_010")]
    [InlineData("S_W8_RMG_Map_003")]
    [InlineData("T_I2_RMG_Map_002")]
    [InlineData("XL_S5_RMG_Map_012")]
    public void ReproducesTheStockMapsObjectForObject(string name)
    {
        var file = InstallPath.ResolveFile(GameInstall.Locate().Root, "Maps", name + ".h5m");
        Assert.True(file != null, $"{name}.h5m not in the install's Maps folder");
        ReproducesObjectForObject(name, file!);
    }

    /// <summary>
    /// The island maps (WaterAmount WATER_ISLAND_MAP) the stock exe generated from the stock template S1-2P2-8Z8K2S, kept
    /// in the user's MMH 5.5 install's Maps folder (made before MMH 5.5 replaced the templates): Largemap5playertest1..3
    /// with True Random Towns, all five with the Grail. The settings come from the map's own sRMGProps
    /// (<see cref="RmgReference.FromMapXdb"/>). They pin the zone defaults of 0x004a3c60 (no stock template writes
    /// &lt;Shipyard&gt;, so its water zones build shipyards) and the random-town return of 0x00923e50 (no over-town object,
    /// no specialization draw). Looked up in every known install's Maps folder; skipped where none holds them.
    /// </summary>
    [SkippableTheory]
    [InlineData("6playerlargetest2")]
    [InlineData("Largemap5playertest1")]
    [InlineData("Largemap5playertest2")]
    [InlineData("Largemap5playertest3")]
    [InlineData("Largemap5playertest4")]
    public void ReproducesTheIslandMapsObjectForObject(string name)
    {
        Require.That(!DataFixture.SkipStockOnly, DataFixture.StockOnlyReason("generates from a stock RMG template that the MMH 5.5 template set does not have"));
        var file = new[] { GameInstall.Locate().Root }.Concat(GameInstall.DefaultLocations())
            .Select(root => InstallPath.ResolveFile(root, "Maps", name + ".h5m")).FirstOrDefault(f => f != null);
        Require.That(file != null, $"{name}.h5m (an island map the stock exe generated) is in no known install's Maps folder");
        ReproducesObjectForObject(name, file);
    }

    void ReproducesObjectForObject(string name, string file)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(file);
        string Read(string suffix)
        {
            var e = zip.Entries.First(x => x.FullName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            using var st = e.Open();
            using var ms = new MemoryStream();
            st.CopyTo(ms);
            return TextDecoding.Decode(ms.ToArray());
        }
        string desc = Read("mapdesc-text-0.txt"), xml = Read("/map.xdb");
        static string M(string text, string pattern) => Regex.Match(text, pattern, RegexOptions.Singleline).Groups[1].Value;
        int Level(string key, string prefix) =>
            Array.IndexOf(new[] { "MISERABLE", "LITTLE", "NORMAL", "LOTS", "MUCH" }, M(xml, "<" + key + ">" + prefix + "([A-Z]+)<")) is var l and >= 0 ? l : 2;
        var items = Regex.Matches(xml, @"<Item href=""#n:inline\((\w+)\)[^>]*>(.*?)(?=<Item href=""#n:inline\(|</objects>)", RegexOptions.Singleline)
            .Select(m => m.Groups[2].Value).ToList();
        static string Norm(string sh) => sh.Split('#')[0].TrimStart('/').ToLowerInvariant();
        var stock = items.Select(b => (Norm(M(b, @"<Shared href=""([^""]*)""")), int.Parse(M(b, @"<x>(-?\d+)</x>")), int.Parse(M(b, @"<y>(-?\d+)</y>")),
            int.TryParse(M(b, @"<Floor>(\d+)</Floor>"), out var fl) ? fl : 0)).ToList();
        static int RaceOf(string town) => town switch
        {
            "Heaven" => 3, "Preserve" => 4, "Academy" => 5, "Dungeon" => 6, "Necromancy" => 7, "Inferno" => 8,
            "Fortress" => 9, "Orc_Stronghold" => 10, _ => 1,
        };
        var races = items.Where(b => Regex.IsMatch(b, @"<PlayerID>PLAYER_\d") && b.Contains("AdvMapTownShared"))
            .Select(b => (P: int.Parse(M(b, @"<PlayerID>PLAYER_(\d)")), R: RaceOf(M(b, @"MapObjects/([^.]+)\."))))
            .OrderBy(t => t.P).Select(t => t.R).ToList();
        var o = new RmgOptions
        {
            Template = M(desc, @"template (\S+)"),
            Size = Array.IndexOf(RmgSizes.Tiles, int.Parse(M(xml, @"<TileX>(\d+)"))),
            Players = int.Parse(M(desc, @"for (\d+) players")),
            MonsterLevel = desc.Contains("weak") ? 0 : desc.Contains("impossible") ? 4 : desc.Contains("very strong") ? 3 : desc.Contains("strong") ? 2 : 1,
            Seed = (int)uint.Parse(M(desc, @"seed is (\d+)")),
            ResourceLevel = Level("ResourceMultiplier", "RESOURCE_"),
            ExpLevel = Level("ExpMultiplier", "EXP_"),
        };
        o.PlayerRaces.AddRange(races);
        // The map's own sRMGProps (0x0090a980) give the same settings, and the only record of the random-town maps' races.
        if (RmgReference.FromMapXdb(xml) is { } saved)
        {
            Assert.Equal((o.Size, o.Seed, o.Players, o.MonsterLevel, o.ResourceLevel, o.ExpLevel), (saved.Size, saved.Seed, saved.Players, saved.MonsterLevel, saved.ResourceLevel, saved.ExpLevel));
            Assert.Same(f.Db.Find(o.Template), f.Db.Find(saved.Template));
            o = saved;
        }
        var gen = new RmgGenerator(f.Db, o);
        var r = gen.Generate();
        var ours = r.Objects.Select(x => (Norm(x.Shared), x.X, x.Y, x.Floor)).ToList();
        int same = 0;
        while (same < Math.Min(stock.Count, ours.Count) && stock[same] == ours[same]) same++;
        Assert.True(same == stock.Count && ours.Count == stock.Count,
            $"{name}: first difference at #{same} of {stock.Count} (ours {ours.Count}): stock {stock.ElementAtOrDefault(same)}, ours {ours.ElementAtOrDefault(same)}");
        // Every object's name (0x009145b0: "item_%d" of two generator draws), in creation order.
        Assert.Equal(Regex.Matches(xml, @"<Item href=""#n:inline\(\w+\)"" id=""item_(-?\d+)""").Select(m => int.Parse(m.Groups[1].Value)), r.Objects.Select(x => x.ItemId));

        // The surface terrain bit for bit: heights (chunk 5, 0x00918180 under the x87 control word), the depth grid
        // (chunk 10) and every texture layer's weights (0x00913510), in the saved layer order.
        var te = zip.Entries.First(x => x.FullName.EndsWith("GroundTerrain.bin", StringComparison.OrdinalIgnoreCase));
        using var ts = te.Open();
        using var tm = new MemoryStream();
        ts.CopyTo(tm);
        var rt = H5.Assets.Terrain.TerrainReader.Read(tm.ToArray());
        var fl0 = gen.Floors[0];
        int hd = Enumerable.Range(0, fl0.Heights.Length).Count(i => BitConverter.SingleToInt32Bits(rt.Heights.Data[i]) != BitConverter.SingleToInt32Bits(fl0.Heights[i]));
        Assert.True(hd == 0 && rt.Heights.Data.Length == fl0.Heights.Length, $"{name}: {hd} heights differ");
        Assert.Equal(rt.HalfTileMap!.Data, fl0.Depth);
        Assert.Equal(rt.Layers.Select(l => l.TilePath.ToLowerInvariant()), fl0.Layers.Select(l => l.Tile.ToLowerInvariant()));
        for (int i = 0; i < rt.Layers.Count; i++) Assert.Equal(rt.Layers[i].Weights.Data, fl0.Layers[i].Weights);
        // The whole file as the save writes it (TerrainWriter): byte for byte.
        var written = H5.Assets.Terrain.TerrainWriter.Write(r.ToAdvMap(new SharedCatalog(f.Xdb)).Floors[0]!.Data!);
        var exe = tm.ToArray();
        int at = 0;
        while (at < Math.Min(exe.Length, written.Length) && exe[at] == written[at]) at++;
        Assert.True(at == exe.Length && written.Length == exe.Length, $"{name}: GroundTerrain.bin differs at byte {at} of {exe.Length} (ours {written.Length})");

        // map.xdb as the save writes it (RmgMapXdb): byte for byte, with the map's own name and folder GUID.
        var save = new RmgSaveInfo(System.Net.WebUtility.HtmlDecode(M(xml, @"<MapName>([^<]*)</MapName>")), M(xml, @"<RMGguid>([^<]*)</RMGguid>"), xml.Contains("<Minimap>true<"),
            zip.Entries.Count(e => Regex.IsMatch(e.Name, @"^caption-text-\d+\.txt$")) / r.Generator.Players - 1);
        var mine = RmgMapXdb.Write(r, save);
        var exeXml = ReadBytes(zip, "/map.xdb");
        var mineBytes = System.Text.Encoding.UTF8.GetBytes(mine);
        if (!exeXml.AsSpan().SequenceEqual(mineBytes))
        {
            var a = System.Text.Encoding.UTF8.GetString(exeXml).Split("\r\n");
            var b = mine.Split("\r\n");
            int l = 0;
            while (l < Math.Min(a.Length, b.Length) && a[l] == b[l]) l++;
            Assert.Fail($"{name}: map.xdb differs at line {l + 1} of {a.Length} (ours {b.Length}): exe '{a.ElementAtOrDefault(l)}', ours '{b.ElementAtOrDefault(l)}'" +
                $" near '{string.Join(" | ", a.Skip(Math.Max(0, l - 12)).Take(12).Select(s => s.Trim()))}'");
        }
        SaveMatches(name, file, zip, r, save);
    }

    /// <summary>
    /// The whole save (RmgMapSave) against the reference .h5m: the same entries in the same order, each text entry,
    /// map-tag.xdb, minimap_floor_01.xdb and the terrain byte for byte, the minimap pixels where the map has no random
    /// towns (AUDIT_RMG "Save minimap: True Random Towns"); caption files of earlier saves (another name) are not compared.
    /// </summary>
    void SaveMatches(string name, string file, System.IO.Compression.ZipArchive zip, RmgResult r, RmgSaveInfo save)
    {
        var ours = RmgMapSave.Entries(r, save, f.Xdb);
        var prefix = zip.Entries[0].FullName[..(zip.Entries[0].FullName.LastIndexOf('/') + 1)];
        Assert.Equal(zip.Entries.Select(e => e.FullName), ours.Keys.Select(k => prefix + k));
        int players = r.Generator.Players;
        foreach (var e in zip.Entries)
        {
            var key = e.FullName[prefix.Length..];
            if (Regex.Match(key, @"^caption-text-(\d+)\.txt$") is { Success: true } cm && int.Parse(cm.Groups[1].Value) is var ci && ci >= players && ci < players * save.Saves) continue;
            if (key.EndsWith(".dds") && r.Generator.Options.RandomTowns) continue;
            var exe = ReadBytes(zip, "/" + key);
            Assert.True(exe.AsSpan().SequenceEqual(ours[key]), $"{name}: {key} differs (exe {exe.Length} bytes, ours {ours[key].Length})");
        }
        // The whole .h5m byte for byte (ZlibDeflate, the layout): each entry with the reference's time (each file's own
        // write time, RmgMapSave.EntryTime) and, where not compared above, the reference's content.
        var entries = zip.Entries.Select(e =>
        {
            var key = e.FullName[prefix.Length..];
            bool compared = !(Regex.Match(key, @"^caption-text-(\d+)\.txt$") is { Success: true } cm && int.Parse(cm.Groups[1].Value) is var ci && ci >= players && ci < players * save.Saves)
                && !(key.EndsWith(".dds") && r.Generator.Options.RandomTowns);
            return (e.FullName, compared ? ours[key] : ReadBytes(zip, "/" + key), e.LastWriteTime.DateTime);
        }).ToList();
        Assert.True(File.ReadAllBytes(file).AsSpan().SequenceEqual(RmgMapSave.Zip(entries)), $"{name}: the .h5m differs from ours");
        // Generation files (0x0090cb00) carry the generation's time, the save's files the save's (or later).
        var gen = zip.Entries.Where(e => RmgMapSave.WrittenAtGeneration(e.FullName[prefix.Length..], players)).Select(e => e.LastWriteTime).ToList();
        Assert.Single(gen.Distinct());
        Assert.All(zip.Entries, e => Assert.True(e.LastWriteTime >= gen[0], $"{name}: {e.FullName} older than the generation"));
    }

    static byte[] ReadBytes(System.IO.Compression.ZipArchive zip, string suffix)
    {
        var e = zip.Entries.First(x => x.FullName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        using var st = e.Open();
        using var ms = new MemoryStream();
        st.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Treasure blocks (0x00905d00 → 0x009198a0 → 0x00ba94c0): each block is a guard on a tile at road distance 1
    /// with its items on neighbouring tiles; items come from the block resource table 0x01040e10, the chest
    /// 0x01040f10 or the generatable artifacts, and every artifact's value band holds (Cost/5 + 500 &lt; value &lt; Cost/5 x 7
    /// is checked before Cost/5 is taken off, so the guard's power is at least 2.5 x (Cost/5 + 501)).
    /// </summary>
    [Fact]
    public void TreasureBlocksFollowTheExe()
    {
        var t = f.Db.Templates.Values.First(t => !t.TestTemplate && t.Zones.Any(z => z.TreasureBlocksTotalValue > 0) && t.ListedFor(2, false, false, t.MinPlayers));
        var r = new RmgGenerator(f.Db, new RmgOptions { Template = t.Name, Size = 2, Seed = 99, Players = t.MinPlayers }).Generate();
        var items = r.Objects.Where(x => x.Note?.StartsWith("treasure block ") == true && x.Note != "treasure block guard").ToList();
        Assert.NotEmpty(items);
        Assert.All(items.Where(x => x.Note is "treasure block pile" or "treasure block chest"),
            x => Assert.Matches(@"MapObjects/(Chest|Wood|Ore|Mercury|Crystal|Sulfur|Gems|Gold)\.", x.Shared));
        Assert.All(items.Where(x => x.Note == "treasure block chest"), x => Assert.True(x.Amount >= 1));
        foreach (var item in items)
        {
            var site = r.Access[item];
            Assert.InRange(Math.Abs(item.X - site.X), 0, 1);
            Assert.InRange(Math.Abs(item.Y - site.Y), 0, 1);
        }
    }

    /// <summary>Every object the exe creates through 0x009145b0 costs two draws (Next(0xffff) twice, its name number).</summary>
    [Fact]
    public void ObjectCreationDrawsTwice()
    {
        var a = new RmgRandom(5);
        var b = new RmgRandom(5);
        a.Next(0xffff); a.Next(0xffff);
        Assert.Equal(2, a.Counter);
        b.Advance(); b.Advance();
        Assert.Equal(a.Next(1000), b.Next(1000));
    }

    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void MineAndPrisonCountsFollowTheTemplate()
    {
        var r = f.Generate("S1-2P2-4Z4K1S", 1, 5150, 4);
        // 7 mines per zone and one prison per zone, as on the stock S_S4 maps (28 and 4).
        Assert.Equal(28, r.OfKind("AdvMapMineShared").Count());
        Assert.Equal(4, r.OfKind("AdvMapPrisonShared").Count());
        // 0x0091c4a0: each mine's guard stands on an orthogonal neighbour of its last visit tile.
        int guarded = 0;
        foreach (var mine in r.OfKind("AdvMapMineShared"))
        {
            var d = mine.Def;
            var (lx, ly) = RmgGenerator.Rotate(d.Active[^1], RmgGenerator.ExeQuarter(mine.Rot));
            int vx = mine.X + lx, vy = mine.Y + ly;
            if (r.Objects.Any(m => m.Note == "mine guard" && Math.Abs(m.X - vx) + Math.Abs(m.Y - vy) == 1)) guarded++;
        }
        Assert.True(guarded >= 26, $"{guarded} of 28 mines guarded");
    }

    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void GraalOptionBuriesATearOfAshaAndPlacesObelisks()
    {
        var o = new RmgOptions { Template = "S1-2P2-4Z4K1S", Size = 1, Seed = 5150, Players = 4, Grail = true };
        var r = new RmgGenerator(f.Db, o).Generate();
        var graal = r.Objects.Where(x => x.Shared == f.Db.Params.Grail).ToList();
        Assert.Single(graal);
        // (zone tiles · 18) / (W · H) + 2 per zone at size index 1.
        int expected = r.Generator.Zones.Sum(z => z.Tiles.Count * 18 / (r.Generator.W * r.Generator.H) + 2);
        Assert.True(r.Objects.Count(x => x.Shared == f.Db.Params.Obelisk) <= expected);
        var map = r.ToAdvMap(new SharedCatalog(f.Xdb));
        var (game, _) = Adventure.Engine.Adventure.NewGame(f.Adventure, map, GameSetup.AllPlayers(map, 0, 1));
        Assert.NotNull(game.S.Grail);
        // Without the option no Graal is generated.
        var plain = f.Generate("S1-2P2-4Z4K1S", 1, 5150, 4);
        Assert.DoesNotContain(plain.Objects, x => x.Shared == f.Db.Params.Grail);
    }

    [StockFact("generates from a stock RMG template that the MMH 5.5 template set does not have")]
    public void GeneratedMapPlaysInTheAdventureEngine()
    {
        var r = f.Generate("S0-1P2Z2K3T", 0, 2024, 2);
        var map = r.ToAdvMap(new SharedCatalog(f.Xdb));
        Assert.Equal(2, map.Players.Count(p => p.Active));
        Assert.All(map.Players.Where(p => p.Active), p => Assert.NotNull(p.MainTownUid));
        var (game, _) = Adventure.Engine.Adventure.NewGame(f.Adventure, map, GameSetup.AllPlayers(map, 0, 1));
        var bot = new SimpleAdventureBot();
        for (int i = 0; i < 6 && !game.S.Finished; i++) bot.PlayTurn(game, (ulong)i);
        Assert.True(game.S.Day >= 2);
        Assert.Equal(2, game.S.Players.Count);
    }
    /// <summary>0x00920370 writes RandomHero = true on every prison it creates.</summary>
    [Fact]
    public void PrisonsGetARandomHero()
    {
        var t = f.Db.Templates.Values.Where(t => !t.TestTemplate && t.Zones.Any(z => z.Prisons > 0)).OrderBy(t => t.Name, StringComparer.Ordinal)
            .First(t => Enumerable.Range(0, 7).Any(s => t.ListedFor(s, false, false, t.MinPlayers)));
        int size = Enumerable.Range(0, 7).First(s => t.ListedFor(s, false, false, t.MinPlayers));
        var r = new RmgGenerator(f.Db, new RmgOptions { Template = f.Db.KeyOf(t), Size = size, Seed = 77, Players = t.MinPlayers }).Generate();
        var prisons = r.ToAdvMap(new SharedCatalog(f.Xdb)).Objects.Where(o => o.Kind == H5.Adventure.Map.ObjectKind.Prison).ToList();
        Assert.NotEmpty(prisons);
        Assert.All(prisons, p => Assert.True(p.RandomHero));
    }

    /// <summary>0x0090c880 lists one entry per RMG/Templates file; the generator loads the chosen file's path.</summary>
    [Fact]
    public void TemplatesAreOneEntryPerFile()
    {
        foreach (var (path, t) in f.Db.Templates)
        {
            Assert.Equal(path, t.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Same(t, f.Db.Find(path));
            Assert.Same(t, f.Db.Find(f.Db.KeyOf(t)));
        }
    }
}

/// <summary>
/// The RMG screen's template order (0x0090c880 keeps the RMG/Templates listing order of the combiner VFS 0x00b24fe0 and
/// the data archives' VFS 0x009e02b0: string hash maps, hash 0x009eae90 over the folded bytes of 0x00dce640). Expected
/// lists from an independent model of those maps over the install's data/*.pak (scratch script, every entry inserted).
/// </summary>
public class TemplateListingTests(RmgFixture f) : IClassFixture<RmgFixture>
{
    [Fact]
    public void HashFoldsCaseAndSeparators()
    {
        Assert.Equal(872648992u, RmgTemplateListing.Hash(@"RMG\Templates\S3-4P2-4Z4K1M.xdb"));
        Assert.Equal(RmgTemplateListing.Hash("rmg/templates/s3-4p2-4z4k1m.XDB"), RmgTemplateListing.Hash(@"RMG\Templates\S3-4P2-4Z4K1M.xdb"));
    }

    [Fact]
    public void ListingGrowsAndRelinksLikeTheExeMap()
    {
        // 14 keys in one child: the combiner map grows from 13 to 29 buckets; each key's bucket is its hash mod 29.
        var keys = Enumerable.Range(0, 14).Select(i => "F/k" + i).ToList();
        var listed = RmgTemplateListing.List(new[] { (IEnumerable<string>)keys }, "F");
        Assert.Equal(keys.Order(), listed.Order());
        var buckets = listed.Select(k => RmgTemplateListing.Hash(k) % 29).ToList();
        Assert.Equal(buckets.Order(), buckets);
        Assert.DoesNotContain("G/x", RmgTemplateListing.List(new[] { (IEnumerable<string>)new[] { "G/x" } }, "F"));
    }

    [StockFact("the stock template files")]
    public void StockTemplatesInTheExeOrder()
    {
        string[] expected = { "S6-11P2-8Z8K2.4a", "S3-5P4Z12B4", "S1P2Z3K5.1", "S2-4P2Z7B2", "S0-1P2Z2K3.2T", "S1-2P2-4Z4K1S", "S6-11P2-8Z8K2XL", "S0-1P2Z2K3.1T", "S2-3P2Z7N2", "S3-5P2Z7N2.2", "S7-15P2-8Z9K2.4b", "S1-2P2-8Z8K2S", "S3-4P2-4Z4K1M", "S1P2Z2M1", "S1-3P2-4Z5V", "S1-2P2Z7V2", "S7-22P2-8Z15K2.4c", "S3-6P2-4Z9B3", "S0-1P2Z2K3T", "S4-6P2-8Z8K2L", "S1-3P2Z7V3", "S3-5P2-8Z8K2M" };
        Assert.Equal(expected, f.Db.Listing.Select(t => Path.GetFileNameWithoutExtension(t.Path)));
    }

    [SkippableFact]
    public void Mmh55TemplatesInTheExeOrder()
    {
        Require.Mmh55("the MMH 5.5 template files");
        string[] expected = { "4P-Jebus-XL", "4P-Square-H.Lu-(All)", "8P-Window-XLu-(All)", "5P-Box-H.Lu-(All)", "4P-Diamond-XL-(All#)", "5P-Collar-L-(All)", "S0-1P2Z2K3T", "S0-1P2Z2K3.1T", "8P-Collar-XL-(All)", "4P-Jebus-H", "6P-Ultima-Hu-(All)", "2P-Ladder-Mu" };
        Assert.Equal(expected, f.Db.Listing.Take(expected.Length).Select(t => Path.GetFileNameWithoutExtension(t.Path)));
    }
}
