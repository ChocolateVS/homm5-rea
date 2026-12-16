using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;
using H5.Core.IO;
using H5.Scripting.Runtime;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>
/// GiveHeroSkill (0x005c43a0) on a perk asks hero vf 0x18c = 00b4e510: the perk is in vf 0x188's list (00b4f150, the
/// perk entries of the hero's skill list +0x90) with mastery 0 — an open perk (00b50ff0), i.e. Adventure.OpenPerks.
/// </summary>
public class GiveHeroPerkTests
{
    [SkippableFact]
    public void OnlyAnOpenPerkCanBeGiven()
    {
        var install = GameInstall.Locate();
        var fs = PakFileSystem.OpenInstall(install);
        var core = GameDatabase.Load(fs);
        var db = AdventureDb.Load(core, fs);
        var loader = new MapLoader(core, fs);
        var files = MapCatalog.Find(fs, install, "A2C1M5")!.Open(fs);
        var map = loader.Load(files);
        var g = Adventure.Engine.Adventure.NewGame(db, map, GameSetup.SinglePlayer(map, 1, -1, 1, campaign: true)).Game;
        var host = AdventureScripting.Create(g, files, new EnumTables(fs), loader.Catalog);
        host.AutoAnswerUi = true;
        host.Start(null, null);
        var me = g.S.Heroes.First(x => x.Alive && g.Player(x.Owner) is { Human: true });

        bool Give(PerkDef p)
        {
            host.L.DoString($"given = GiveHeroSkill('{me.DefId}', {p.Index})", "test");
            return host.L.GetGlobal("given").IsTruthy;
        }
        var open = g.OpenPerks(me);
        var known = me.Skills.Where(s => s.Mastery > Mastery.None).Select(s => s.SkillId).ToHashSet();
        // A perk of a known skill that is not open (another class's class perk, or a special perk without its
        // prerequisites): the old approximation (basic skill known, prerequisites met) gave it.
        var closed = db.Perks.Values.FirstOrDefault(p => !p.IsSkill && known.Contains(p.BasicSkill) && !open.Contains(p.Id) && !me.Perks.Contains(p.Id)
            && (p.IsClassPerk && p.HeroClass != me.Class));
        Require.That(closed != null, "a closed class perk of a known skill");
        Assert.False(Give(closed!));
        Assert.DoesNotContain(closed!.Id, me.Perks);
        Require.That(open.Count > 0, "an open perk");
        var first = db.Perks[open[0]];
        Assert.True(Give(first));
    }
}
