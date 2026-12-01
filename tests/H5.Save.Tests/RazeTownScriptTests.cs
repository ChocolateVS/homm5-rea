using H5.Adventure.Engine;
using H5.Core.Xdb;
using H5.Adventure.Map;
using H5.Scripting.Runtime;

namespace H5.Save.Tests;

/// <summary>
/// RazeTown (005ca3f0) razes a town to its town shared's Razed static (SAdvMapTownShared +0x100); RazeBuilding (005ca830)
/// takes the object's RazedStatic (+0xd8) and, for a town without one, the same Razed. The stock town shareds leave
/// RazedStatic empty (MMH55's A1C1M2 RazeCapturedTown razes its Heaven towns this way).
/// </summary>
[Collection("save")]
public class RazeTownScriptTests(Fixture f)
{
    [Fact]
    public void TownsRazeToTheirTownSharedsRazedStatic()
    {
        var (files, map) = f.Open("A2C1M1");
        var g = H5.Adventure.Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 1, 3)).Game;
        var objs = g.S.Towns.Select(t => map.Objects[t.Object]).Where(o => !string.IsNullOrEmpty(o.Name)).Take(2).ToList();
        Assert.Equal(2, objs.Count);
        static bool Has(H5.Adventure.Map.MapObject o, string field) => !string.IsNullOrEmpty((string?)o.Shared.Raw?.Element(field)?.Attribute("href"));
        // The towns of A2C1M1 are Necromancy towns: a Razed static in MMH55's shared, none in the stock one (only Heaven and
        // Inferno have one there); RazedStatic is empty in both.
        Assert.All(objs, o => Assert.False(Has(o, "RazedStatic")));
        bool razeable = Has(objs[0], "Razed");
        Assert.Equal(razeable, Has(objs[1], "Razed"));
        int towns = g.S.Towns.Count;
        var host = AdventureScripting.Create(g, files, new EnumTables(f.Fs), new SharedCatalog(new XdbLoader(f.Fs)));
        host.AutoAnswerUi = true;
        host.Start(null, $"RazeTown('{objs[0].Name}') RazeBuilding('{objs[1].Name}')");
        if (razeable)
        {
            Assert.DoesNotContain(host.Errors, e => e.Contains("razeable"));
            Assert.Equal(towns - 2, g.S.Towns.Count);
            Assert.All(objs, o => Assert.Equal(ObjectKind.Static, g.ObjectByName(o.Name)?.Kind));   // the razed static carries the name
        }
        else
        {
            // The exe's own text; the thread stops at the first error.
            Assert.Contains(host.Errors, e => e.Contains($"Town \"{objs[0].Name}\" is not razeable"));
            Assert.Equal(towns, g.S.Towns.Count);
        }
    }
}
