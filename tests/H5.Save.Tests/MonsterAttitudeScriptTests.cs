using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Core.Xdb;
using H5.Scripting.Runtime;
using H5.TestSupport;

namespace H5.Save.Tests;

/// <summary>
/// SetMonsterCourageAndMood (005c9240 → 005d5ec0 / 00429fb0 → monster vf 0x20 = 004eef60) writes the courage into the
/// monster's per-player array +0x5c and the mood into +0x68 at the script's player id (−1: every player); the encounter
/// reads them back for the hero's player (vf 0xc = 004ee9a0, vf 8 = 004ee970).
/// </summary>
[Collection("save")]
public class MonsterAttitudeScriptTests(Fixture f)
{
    [SkippableFact]
    public void ThePerPlayerCourageActsOnlyForThatPlayer()
    {
        var (files, map) = f.Open("A2M1");
        var g = H5.Adventure.Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 1, 3)).Game;
        var mon = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Monster && o.Courage != "MONSTER_COURAGE_ALWAYS_JOIN");
        Require.That(mon != null, "a monster on A2M1");
        if (string.IsNullOrEmpty(mon!.Name)) mon.Name = "attitude_test";
        var mine = g.S.Heroes.First(h => h.Alive);
        var other = mine.Owner == 0 ? 1 : 0;
        var host = AdventureScripting.Create(g, files, new EnumTables(f.Fs), new SharedCatalog(new XdbLoader(f.Fs)));
        host.AutoAnswerUi = true;
        host.Start(null, $"SetMonsterCourageAndMood('{mon.Name}', {mine.Owner + 1}, 0, 2)");
        Assert.Empty(host.Errors.Where(e => e.Contains("SetMonsterCourageAndMood")));
        Assert.Equal(("MONSTER_MOOD_HOSTILE", "MONSTER_COURAGE_ALWAYS_JOIN"), H5.Adventure.Engine.Adventure.MonsterAttitude(mon, mine.Owner));
        Assert.Equal(0, g.JoinOffer(mine, mon).Mode);
        Assert.Equal((mon.Mood, mon.Courage), H5.Adventure.Engine.Adventure.MonsterAttitude(mon, other));
        // −1 writes every player's entry.
        host.Start(null, $"SetMonsterCourageAndMood('{mon.Name}', -1, 1, 0)");
        Assert.Equal(1, g.JoinOffer(mine, mon).Mode);
        Assert.Equal("MONSTER_COURAGE_ALWAYS_FIGHT", H5.Adventure.Engine.Adventure.MonsterAttitude(mon, other).Courage);
    }
}
