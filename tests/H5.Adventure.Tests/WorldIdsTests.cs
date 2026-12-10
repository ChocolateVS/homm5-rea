using System.Xml.Linq;
using H5.Adventure.Engine;
using H5.Adventure.Map;

namespace H5.Adventure.Tests;

/// <summary>
/// The exe's world object ids at a new game (docs/rules/WORLD_IDS.md): 1 + the registrations (00450480) before the
/// object, no reuse before the first commit 0041f58a. The replay stops at the first count that is not traced.
/// </summary>
[Collection("adv")]
public class WorldIdsTests(Fixture f)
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
        Assert.Equal(-1, t.ObjectId[1]);                                            // a static's own id: pass split unknown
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

    /// <summary>Real maps: the ids up to the first untraced object follow the rules; the stop is reported.</summary>
    [SkippableTheory]
    [InlineData("A2M1")]
    [InlineData("A1M2")]
    public void RealMapsReplayUpToTheirFirstGap(string id)
    {
        Require.That(f.HasMap(id), $"map {id}");
        var m = f.Map(id);
        var t = WorldIds.Compute(m);
        int floor = WorldIds.FloorCount(m.TilesX, m.TilesY);
        int statics = m.Objects.Count(o => o.Kind == ObjectKind.Static && !ReferenceEquals(o.Shared, SharedDef.Empty));
        var firstOther = m.Objects.First(o => o.Kind != ObjectKind.Static);
        Assert.Equal(1 + 92 + floor * (m.HasUnderground ? 2 : 1) + 4 * statics, t.ObjectId[firstOther.Index]);
        Assert.True(t.GapObject > firstOther.Index);
        Assert.NotNull(t.Gap);
        // every traced id is distinct and ascending in list order
        var known = t.ObjectId.Where(x => x > 0).ToList();
        Assert.Equal(known.OrderBy(x => x), known);
        Assert.Equal(known.Count, known.Distinct().Count());
    }
}
