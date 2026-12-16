using System.Xml.Linq;
using H5.Adventure.Engine;
using H5.Adventure.Map;

namespace H5.Adventure.Tests;

/// <summary>
/// The exe's world object ids at a new game (docs/rules/WORLD_IDS.md): 1 + the registrations (00450480) before the
/// object, no reuse before the first commit 0041f58a. The replay stops at the first count that is not traced.
/// </summary>
[Collection("adv")]
public class WorldIdsTests(Fixture f, Xunit.Abstractions.ITestOutputHelper output)
{
    /// <summary>The world (id 1) and its constructor's 11 objects, 8 players x 5, then 0041ecd0's 40 before the floors.</summary>
    [Fact]
    public void TheFixedPrefixIs92Ids()
    {
        Assert.Equal(92, WorldIds.FixedPrefix.Sum(r => r.Count));
        var t = WorldIds.Compute(new AdvMap { TilesX = 72, TilesY = 72 });
        Assert.Equal(1, t.Steps[0].First);                         // the world is id 1 (00997be4)
        Assert.Equal(13, t.Steps.First(s => s.What.StartsWith("8 x", StringComparison.Ordinal)).First);
        Assert.Equal(93, t.Steps.First(s => s.What == "floor 0").First);
        Assert.Null(t.Gap);
    }

    /// <summary>A floor: 15 objects + one CRMSyncBase per 8x8 block, C division of the map size (004aff50).</summary>
    [Theory]
    [InlineData(72, 72, 15 + 81)]
    [InlineData(136, 136, 15 + 289)]
    [InlineData(100, 60, 15 + 12 * 7)]
    public void AFloorIs15PlusItsBlocks(int w, int h, int n) => Assert.Equal(n, WorldIds.FloorCount(w, h));

    static MapObject Obj(int i, ObjectKind k, string type = "", XElement? raw = null) =>
        new() { Index = i, Kind = k, Shared = new SharedDef { Type = type, Path = "s" + i, Raw = raw } };

    /// <summary>A hand-made map: the statics come first whatever their place in the list, then the rest in list order.</summary>
    [Fact]
    public void ObjectsTakeTheirIdsInPassOrder()
    {
        var m = new AdvMap { TilesX = 16, TilesY = 16, HasUnderground = true };   // floors: 2 x (15 + 4)
        m.Objects.Add(Obj(0, ObjectKind.Building, "BUILDING_WITCH_HUT"));          // L_BLD: 5
        m.Objects.Add(Obj(1, ObjectKind.Static));                                   // static: 4, pass 1/2
        m.Objects.Add(new MapObject { Index = 2, Kind = ObjectKind.Monster, Creature = "CREATURE_PEASANT", ExeAdditionalStackItems = 2, Shared = new SharedDef { Path = "m" } });
        m.Objects.Add(new MapObject { Index = 3, Kind = ObjectKind.Mine, ExeGuardCreatures = 3, Shared = new SharedDef { Path = "mine" } });
        m.Objects.Add(Obj(4, ObjectKind.Building, "BUILDING_CRYPT"));              // bank: 6
        m.Objects.Add(Obj(5, ObjectKind.Artifact, raw: new XElement("x", new XElement("Type", "ARTF_RANDOM_SPECIFIC"))));
        m.Objects.Add(new MapObject { Index = 6, Kind = ObjectKind.Static });       // no shared: none (0041a7a0)
        m.Objects.Add(Obj(7, ObjectKind.Town));                                     // GAP
        m.Objects.Add(Obj(8, ObjectKind.Building, "BUILDING_WITCH_HUT"));
        var t = WorldIds.Compute(m);
        int first = 1 + 92 + 2 * 19 + 4;                                            // after the prefix, floors and one static
        Assert.Equal(first, t.ObjectId[0]);
        Assert.Equal(first + 5, t.ObjectId[2]);                                     // monster: 5 + 3 stacks + render pair = 10
        Assert.Equal(first + 15, t.ObjectId[3]);                                    // mine: 11 + 3 creatures
        Assert.Equal(first + 29, t.ObjectId[4]);
        Assert.Equal(first + 35, t.ObjectId[5]);                                    // specific artifact: 5 + its CArtifact
        Assert.Equal(first - 4, t.ObjectId[1]);                                     // the static: pass 2 (no passableTiles)
        Assert.Equal(-1, t.ObjectId[6]);                                            // no shared: no object
        Assert.Equal(7, t.GapObject);
        Assert.NotNull(t.Gap);
        Assert.Equal(-1, t.ObjectId[8]);
        Assert.Equal(first + 41, t.Next);
    }

    [Fact]
    public void AMonsterCountsItsRawStacksUpToSeven()
    {
        var m = new MapObject { Kind = ObjectKind.Monster, Creature = "CREATURE_IMP", ExeAdditionalStackItems = 9 };
        Assert.Equal(5 + 7 + 2, WorldIds.ObjectRule(m).Count);
        var none = new MapObject { Kind = ObjectKind.Monster };
        Assert.Equal(5, WorldIds.ObjectRule(none).Count);
        var wand = new MapObject { Kind = ObjectKind.Artifact, ArtifactId = "WAND_OF_X", Shared = new SharedDef { Raw = new XElement("x", new XElement("Type", "ARTF_RANDOM_SPECIFIC")) } };
        Assert.Equal(7, WorldIds.ObjectRule(wand).Count);                           // + CArtifactCastingSource (00ca7ce0)
    }

    /// <summary>Real maps at a new game (the replay fed with the game's picks): the ids follow the rules, ascending in pass
    /// order; a map traced to the end hands them to its streams (<see cref="H5.Adventure.State.AdvState.WorldIds"/>).</summary>
    [SkippableTheory]
    [InlineData("A2M1")]
    [InlineData("A1M2")]
    [InlineData("A2M7")]
    [InlineData("A2M11")]
    public void RealMapsReplayTheirIds(string id)
    {
        Require.That(f.HasMap(id), $"map {id}");
        var g = f.NewGame(id);
        var m = g.Map;
        var t = g.WorldIdTrace!;
        int floor = WorldIds.FloorCount(m.TilesX, m.TilesY);
        var statics = m.Objects.Where(o => o.Kind == ObjectKind.Static && !ReferenceEquals(o.Shared, SharedDef.Empty)).ToList();
        int pass3 = 1 + 92 + floor * (m.HasUnderground ? 2 : 1) + 4 * statics.Count;
        // the first registration of pass 3 follows the statics
        if (t.Steps.FirstOrDefault(s => s.Object >= 0 && m.Objects[s.Object].Kind != ObjectKind.Static) is { What: not null } st) Assert.Equal(pass3, st.First);
        // pass 1: the statics with passableTiles, from the first id after the floors
        if (statics.FirstOrDefault(o => o.Shared.Passable.Count > 0) is { } p1) Assert.Equal(1 + 92 + floor * (m.HasUnderground ? 2 : 1), t.ObjectId[p1.Index]);
        var known = t.Steps.Where(s => s.Object >= 0).Select(s => t.ObjectId[s.Object]).ToList();
        Assert.Equal(known.OrderBy(x => x), known);
        Assert.Equal(known.Count, known.Distinct().Count());
        if (t.Gap == null) Assert.Equal(t.ObjectId, g.S.WorldIds);
        else Assert.Null(g.S.WorldIds);
    }

    /// <summary>A2M1 (both data sets) is traced to its last object: every map object of a new game has its id.</summary>
    [SkippableFact]
    public void A2M1IsTracedToTheEnd()
    {
        Require.That(f.HasMap("A2M1"), "map A2M1");
        var g = f.NewGame("A2M1");
        Assert.Null(g.WorldIdTrace!.Gap);
        Assert.NotNull(g.S.WorldIds);
    }

    /// <summary>
    /// Maps traced to their last object once these inits' visual starts are replayed: A1M2 (a lighthouse / den of thieves,
    /// init 00bca440 → 00451c90) and A1C1M1 (MMH 5.5 only: a seer hut quest without Timeout / Holdout / CheckDelay, which
    /// keep the record's -1 from 00a18e10).
    /// </summary>
    [SkippableTheory]
    [InlineData("A1M2")]
    [InlineData("A1C1M1")]
    public void MapIsTracedToTheEnd(string id)
    {
        Require.That(f.HasMap(id), "map " + id);
        var g = f.NewGame(id);
        Assert.Null(g.WorldIdTrace!.Gap);
        Assert.NotNull(g.S.WorldIds);
    }

    /// <summary>A seer hut with an award: 5 + 2 CCommonObjective + 8 players x (the MANUAL copy's CObjective + the quest's own),
    /// each counted part by part (00c60eb0; WORLD_IDS.md "Seer huts").</summary>
    [Fact]
    public void ASeerHutCountsItsObjectivesPerPlayer()
    {
        MapObject Hut(string kind, string award = "AWARD_RESOURCES", int comments = 0, int timeout = -1) => new()
        {
            Kind = ObjectKind.SeerHut, Shared = new SharedDef { Path = "hut" },
            Quest = new SeerQuest { AwardType = award, Objective = new MapObjective { Kind = kind, ProgressComments = comments, Timeout = timeout } },
        };
        Assert.Equal(5, WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_MANUAL", "AWARD_NONE")).Count);
        // MANUAL copy: factory, award effect, trigger, objective = 4; DEFEAT_HERO: + condition + wrapper = 6
        Assert.Equal(5 + 2 + 8 * (4 + 6), WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_DEFEAT_HERO")).Count);
        // a kind with a contribution (vf 0x18): + the composite effect
        Assert.Equal(5 + 2 + 8 * (4 + 7), WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_COLLECT_RESOURCES")).Count);
        Assert.Equal(5 + 2 + 8 * (4 + 7), WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_OBTAIN_ARTIFACT")).Count);
        // progress comments: one object in both; a timeout: one more beside the quest's own condition only
        Assert.Equal(5 + 2 + 8 * (5 + 8), WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_COLLECT_RESOURCES", comments: 1)).Count);
        Assert.Equal(5 + 2 + 8 * (4 + 7), WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_DEFEAT_HERO", timeout: 3)).Count);
        Assert.Equal(5 + 2 + 8 * (4 + 4), WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_MANUAL")).Count);
        // CAPTURE_ANY_TOWN_IN_WEEK: the CAPTURE_ANY_TOWN condition inside a 7-day time limit (00b45e22): one more than it
        Assert.Equal(WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_CAPTURE_ANY_TOWN")).Count + 8, WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_CAPTURE_ANY_TOWN_IN_WEEK")).Count);
        Assert.Equal(5 + 2 + 8 * (4 + 7), WorldIds.ObjectRule(Hut("OBJECTIVE_KIND_CAPTURE_ANY_TOWN_IN_WEEK")).Count);
    }

    /// <summary>A dwelling's init rebuilds its guard list (009a71f0 full): one stack per shared guard (the military posts).</summary>
    [Fact]
    public void AMilitaryPostCountsItsGuardStacks()
    {
        var plain = new MapObject { Kind = ObjectKind.Dwelling, Shared = new SharedDef { Path = "d" } };
        var post = new MapObject { Kind = ObjectKind.Dwelling, Shared = new SharedDef { Path = "p", DwellingGuards = { "CREATURE_ARCHER", "", "CREATURE_FOOTMAN" } } };
        Assert.Equal(WorldIds.ObjectRule(plain).Count + 2, WorldIds.ObjectRule(post).Count);
    }

    /// <summary>008b8710's length: no draw without the animation kind; 2000 ms when the model is missing (008b7cd0 fails);
    /// a real shared's idle00 has a length from its Granny animation.</summary>
    [SkippableFact]
    public void AVisualStartDrawsOnlyWithItsAnimation()
    {
        var xdb = f.Db.Catalog.Xdb;
        Assert.Equal(0, VisualStart.Length(xdb, null, null, "x"));
        const string mine = "MapObjects/Alchemist_Lab.(AdvMapMineShared).xdb";
        Require.That(f.Fs.Exists(mine), "the alchemist lab");
        var sh = f.Db.Catalog.Get(mine);
        int idle = VisualStart.Length(xdb, sh.Raw!.Element("Model"), sh.Raw.Element("AnimSet"), sh.Path);
        Assert.InRange(idle, 1, 10000);
        Assert.Equal(0, VisualStart.Length(xdb, sh.Raw.Element("Model"), sh.Raw.Element("AnimSet"), sh.Path, "no_such_kind"));
        Assert.Equal(2000, VisualStart.Length(xdb, null, sh.Raw.Element("AnimSet"), sh.Path));
    }

    /// <summary>
    /// Coverage probe (both data sets): every playable stock / user map's new game is traced through the game start —
    /// the world ids to the last map object and the tracker stream to the end of the start heroes (their map objects'
    /// visual starts included; 008da670 gates on the world's visuals-off flag, clear at the start) — and the ids after the
    /// passes through the pool fill (every hero's id).
    /// </summary>
    [SkippableFact]
    public void EveryMapIsTracedThroughTheGameStart()
    {
        var maps = MapCatalog.All(f.Fs, f.Install);
        Require.That(maps.Count > 0, "maps");
        var failed = new List<string>();
        int n = 0, ids = 0, tracker = 0, scripts = 0, heroIds = 0;
        var afterGaps = new List<string>();
        foreach (var r in maps)
        {
            var m = f.Loader.Load(r);
            if (m.Players.Count(p => p.Active) == 0) continue;
            var setup = GameSetup.AllPlayers(m, 0, 7);
            if (setup.Players.Count == 0) continue;   // refused at the set-up (MapNotPlayableException)
            var g = Engine.Adventure.NewGame(f.Db, m, setup).Game;
            n++;
            if (g.WorldIdTrace?.Gap is { } gap) failed.Add($"{r.Id}: ids: {gap}"); else ids++;
            if (g.StartTrackerGap is { } tg) failed.Add($"{r.Id}: tracker: {tg}"); else tracker++;
            if (g.S.ScriptRandom == g.S.WorldSeed) scripts++;
            // The ids after the passes through the pool fill (the heroes' ids): every map since worldid10.
            if (g.WorldIdTrace is { Gap: null, AfterGap: null }) heroIds++;
            else if (g.WorldIdTrace?.AfterGap is { } ag) { afterGaps.Add($"{r.Id}: {ag}"); failed.Add($"{r.Id}: after the passes: {ag}"); }
        }
        // Coverage per data set (run once per set): ids through the passes, the tracker through the start heroes, and the
        // scripts' own generator seeded with the world seed (00992d00).
        output.WriteLine($"{Environment.GetEnvironmentVariable("H5_GAME_DIR") ?? "default data"}: {n} maps start; ids traced {ids}, " +
            $"tracker traced {tracker}, script generator seeded {scripts}, hero ids traced through the pool fill {heroIds}");
        foreach (var ag in afterGaps) output.WriteLine("  after the passes: " + ag);
        Assert.True(n > 0);
        Assert.True(failed.Count == 0, $"{failed.Count} of {n} maps not traced:\n" + string.Join("\n", failed));
    }
}
