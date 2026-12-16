using H5.Adventure.Engine;
using H5.Core.Xdb;
using H5.Adventure.Map;
using H5.Scripting.Runtime;

namespace H5.Save.Tests;

/// <summary>
/// advmap random(top) (005dfc30 → IAdventureMap vf 0xc = 0098d090) draws on the script system's own CRandomGenerator
/// (+0x10, made and seeded with the world seed by 00992d00; vf 0x10 = 008c0470: two MS-LCG steps, ((s2 &lt;&lt; 6) ^ (s1 &gt;&gt; 7))
/// unsigned % top), not on the version tracker.
/// </summary>
[Collection("save")]
public class ScriptRandomTests(Fixture f)
{
    [Fact]
    public void AdvmapRandomDrawsOnTheScriptGeneratorSeededWithTheWorldSeed()
    {
        var (files, map) = f.Open("A2M1");
        var g = H5.Adventure.Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 1, 3)).Game;
        Assert.Equal(g.S.WorldSeed, g.S.ScriptRandom);
        int tracker = g.S.Tracker;
        var host = AdventureScripting.Create(g, files, new EnumTables(f.Fs), new SharedCatalog(new XdbLoader(f.Fs)));
        host.AutoAnswerUi = true;
        host.Start(null, "print('R' .. random(1000003))");
        int end = g.S.ScriptRandom!.Value;
        // Undo the last draw's second LCG step: s1 = (end - c) · a⁻¹.
        uint a = 0x343fd, inv = a;
        for (int i = 0; i < 5; i++) inv = unchecked(inv * (2 - a * inv));
        int s1 = unchecked((int)((uint)(end - 0x269ec3) * inv));
        uint expect = unchecked((uint)((end << 6) ^ (s1 >> 7))) % 1000003u;
        Assert.Contains(host.Log, l => l.Trim() == "R" + expect);
        Assert.Equal(tracker, g.S.Tracker);   // the scripts' draws leave the tracker alone
    }
}
