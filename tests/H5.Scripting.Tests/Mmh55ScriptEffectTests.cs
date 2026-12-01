using H5.Adventure.State;
using H5.Scripting.Runtime;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>
/// MMH 5.5 script effects that the map sweeps only ran (docs/mmh55/COVERAGE.md §4 / §5): each test runs MMH55's own Lua
/// on our script host and checks the effect on the game state. Absent 5.5 install: the tests return early.
/// </summary>
public class Mmh55ScriptEffectTests(Mmh55Install m) : IClassFixture<Mmh55Install>
{
    const string Map = "Maps/Multiplayer/A2M1";

    static HeroState HumanHero(Adventure.Engine.Adventure g) => g.S.Heroes.First(h => h.Alive && h.Owner >= 0 && g.Player(h.Owner) is { Human: true });

    static double Num(AdventureScripting host, string lua)
    {
        host.L.DoString("H55T_V = " + lua, "test");
        return host.L.GetGlobal("H55T_V").N;
    }

    static void Strip(AdventureScripting host, string hero) =>
        host.L.DoString($"for a = 1, 195 do if HasArtefact(\"{hero}\", a, 0) then RemoveArtefact(\"{hero}\", a); end; end;", "test");

    /// <summary>
    /// Governance weekly growth (H55_WeeklyEvents "Governance", H55-Core.lua 6411–6537): a human player's governor adds
    /// round(c·2·g) − 2·g creatures to every built dwelling of his town, c = 1 + level / 100 and g = H55_CreaturesGrowth;
    /// the town's own week growth is the engine's. Academy (g = 20, 14, 9, 5, 4, 2, 1), level 20: 8, 6, 4, 2, 2, 1, 0.
    /// </summary>
    [Fact]
    public void GovernorAddsWeeklyGrowthToHisTown()
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, noMapScriptCheck: true);
        var h = HumanHero(g);
        int player = h.Owner + 1;
        Strip(host, h.DefId);
        h.Level = 20;
        var t = g.S.Towns.First();
        var name = g.Map.Objects[t.Object].Name;
        host.L.DoString($"TransformTown(\"{name}\", TOWN_ACADEMY);", "test");
        host.Tick();
        t = g.S.Town(t.Object)!;
        t.Owner = h.Owner;
        for (int i = 1; i <= 7; i++) t.Built[$"TB_DWELLING_{i}"] = 1;
        string Count(int tier) => $"GetObjectDwellingCreatures(\"{name}\", H55_Creatures[5][{tier}][1])";
        host.L.DoString($"H55_GovernanceEnabled = 1; H55_StartGovernor(\"{h.DefId}\", \"{name}\");", "test");
        host.Tick();
        var before = Enumerable.Range(1, 7).Select(i => Num(host, Count(i))).ToArray();
        host.L.DoString($"H55_WeeklyEvents({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        var gain = Enumerable.Range(1, 7).Select(i => Num(host, Count(i)) - before[i - 1]).ToArray();
        Assert.Equal(new double[] { 8, 6, 4, 2, 2, 1, 0 }, gain);
        Assert.Equal(8, Num(host, $"H55_GovernanceTier1[\"{h.DefId}\"]"));
        // Without the appointment the same weekly pass adds nothing.
        host.L.DoString($"H55_ResetConquestHero(\"{h.DefId}\", \"{name}\");", "test");
        host.Tick();
        before = Enumerable.Range(1, 7).Select(i => Num(host, Count(i))).ToArray();
        host.L.DoString($"H55_WeeklyEvents({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(before, Enumerable.Range(1, 7).Select(i => Num(host, Count(i))).ToArray());
    }
}
