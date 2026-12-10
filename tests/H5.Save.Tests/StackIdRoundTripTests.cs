using H5.Adventure.Engine;
using H5.Core.Xdb;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Scripting.Runtime;
using System.Text;

namespace H5.Save.Tests;

/// <summary>
/// Stacks made outside a command (map start scripts, script natives, script timers) are numbered where the change is
/// made (Adventure.RunScriptAction), never on loading: a saved game restores to the state it was saved in.
/// </summary>
[Collection("save")]
public class StackIdRoundTripTests(Fixture f)
{
    [Fact]
    public void AMapStartedWithItsScriptsRestoresToTheSameState()
    {
        var (files, map) = f.Open("A2M1");
        var g = H5.Adventure.Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 1, 3)).Game;
        var host = AdventureScripting.Create(g, files, new EnumTables(f.Fs), new SharedCatalog(new XdbLoader(f.Fs)));
        host.AutoAnswerUi = true;
        // A script native that makes stacks, as the MMH55 start scripts do for their heroes and garrisons.
        var hero = g.S.Heroes.First(h => h.Alive && h.DefId.Length > 0 && h.Army.Any(s => s == null));
        host.Start(null, $"AddHeroCreatures('{hero.DefId}', CREATURE_PEASANT, 3) AddHeroCreatures('{hero.DefId}', CREATURE_FOOTMAN, 2)");
        for (int i = 0; i < 40; i++) host.Tick();
        AssertRoundTrip(g, map);
    }

    void AssertRoundTrip(H5.Adventure.Engine.Adventure g, H5.Adventure.Map.AdvMap map)
    {
        var unnumbered = g.S.Heroes.SelectMany(h => h.Army.Where(s => s != null && s.Id == 0).Select(s => $"{h.DefId}:{s!.Creature}"))
            .Concat(g.S.Towns.SelectMany(t => t.Garrison.Where(s => s != null && s.Id == 0).Select(s => $"town {t.Object}:{s!.Creature}")))
            .Concat(g.S.Caravans.SelectMany(c => c.Army.Where(s => s != null && s.Id == 0).Select(s => $"caravan {c.Id}:{s!.Creature}"))).ToList();
        Assert.True(!unnumbered.Any(), "stacks without an id: " + string.Join(", ", unnumbered));
        string json = g.S.Serialize(), hash = g.S.ComputeHash();
        var save = new SaveArchive { Header = new SaveHeader { StateHash = AdvStateCompat.Hash(Encoding.UTF8.GetBytes(json)) } };
        save.SetText(AdventureSave.AdventurePart, json);
        var g2 = AdventureSave.Restore(save, f.Db, map);
        Assert.Equal(g.S.NextStackId, g2.S.NextStackId);
        Assert.Equal(hash, g2.S.ComputeHash());
    }
}
