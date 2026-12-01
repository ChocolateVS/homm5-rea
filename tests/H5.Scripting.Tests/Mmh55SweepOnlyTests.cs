using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Scripting.Runtime;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>
/// MMH 5.5 systems that used to be exercised by the map sweeps only (docs/mmh55/COVERAGE.md §4): Governance bonuses,
/// artifact-set bonuses, script-side skills and the scripts' tooltip overrides. Each test runs MMH55's own Lua on our
/// script host and checks the effect on the game state. Absent 5.5 install: the tests return early.
/// </summary>
public class Mmh55SweepOnlyTests(Mmh55Install m) : IClassFixture<Mmh55Install>
{
    const string Map = "Maps/Multiplayer/A2M1";

    static HeroState HumanHero(Adventure.Engine.Adventure g) => g.S.Heroes.First(h => h.Alive && h.Owner >= 0 && g.Player(h.Owner) is { Human: true });

    static (int Att, int Def, int Sp, int Kn) Stats(AdventureScripting host, HeroState h)
    {
        host.L.DoString($@"H55T_A = GetHeroStat(""{h.DefId}"", STAT_ATTACK); H55T_D = GetHeroStat(""{h.DefId}"", STAT_DEFENCE);
            H55T_S = GetHeroStat(""{h.DefId}"", STAT_SPELL_POWER); H55T_K = GetHeroStat(""{h.DefId}"", STAT_KNOWLEDGE);", "test");
        return ((int)host.L.GetGlobal("H55T_A").N, (int)host.L.GetGlobal("H55T_D").N, (int)host.L.GetGlobal("H55T_S").N, (int)host.L.GetGlobal("H55T_K").N);
    }

    /// <summary>
    /// Governance (H55_StartGovernor → H55_AdjustGovernorDefense, H55-Core.lua 5002 / 6595): an Academy governor gets
    /// +Defence = fort level, +Knowledge = 2 for the town's Special 1 (altar 1 counts 2), +Spell Power = mage-guild level;
    /// resigning (H55_ResetConquestHero) takes all of it back.
    /// </summary>
    [Fact]
    public void GovernorGetsTheTownBonusesAndLosesThemOnResigning()
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, noMapScriptCheck: true);
        var h = HumanHero(g);
        var t = g.S.Towns.First();
        var name = g.Map.Objects[t.Object].Name;
        host.L.DoString($"TransformTown(\"{name}\", TOWN_ACADEMY);", "test");
        host.Tick();
        t = g.S.Town(t.Object)!;
        t.Owner = h.Owner;
        t.Built["TB_FORT"] = 2;
        t.Built["TB_MAGIC_GUILD"] = 3;
        t.Built["TB_SPECIAL_1"] = 1;
        var before = Stats(host, h);
        host.L.DoString($@"H55_StartGovernor(""{h.DefId}"", ""{name}""); H55_AdjustGovernorDefense(""{h.DefId}"", ""{name}"");
            H55T_RACE = H55_GetTownRace(""{name}"");", "test");
        host.Tick();
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(5, host.L.GetGlobal("H55T_RACE").N);
        host.L.DoString($"H55T_GOV = H55_Governors[\"{h.DefId}\"]", "test");
        Assert.Equal(1, host.L.GetGlobal("H55T_GOV").N);
        var gov = Stats(host, h);
        Assert.Equal((before.Att, before.Def + 2, before.Sp + 3, before.Kn + 2), gov);
        // A second adjustment with nothing new built changes nothing.
        host.L.DoString($"H55_AdjustGovernorDefense(\"{h.DefId}\", \"{name}\");", "test");
        Assert.Equal(gov, Stats(host, h));
        host.L.DoString($"H55_ResetConquestHero(\"{h.DefId}\", \"{name}\");", "test");
        host.Tick();
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(before, Stats(host, h));
    }

    /// <summary>
    /// Dragonish artifact set (H55_ContinuesEvent "ArtSets", H55-Core.lua 8138–8178): four worn pieces give +2 to all four
    /// stats, all eight another +2; taking one off removes the full-set part only.
    /// </summary>
    [Fact]
    public void DragonishSetGivesHalfAndFullSetBonuses()
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, noMapScriptCheck: true);
        var h = HumanHero(g);
        int player = h.Owner + 1;
        string hero = h.DefId;
        // Start with nothing worn (the map's heroes may already wear a helmet, which would send the crown to the bag).
        host.L.DoString($"for a = 1, 195 do if HasArtefact(\"{hero}\", a, 1) then RemoveArtefact(\"{hero}\", a); end; end;", "test");
        host.L.DoString($"for a = 36, 43 do GiveArtefact(\"{hero}\", a); end; H55T_N = H55_GetDragonishSetCount(\"{hero}\");", "test");
        Assert.True(8 == host.L.GetGlobal("H55T_N").N, string.Join(",", h.Artifacts) + " / bag " + string.Join(",", h.Backpack));
        // The artifacts' own stats are the engine's; the script's set bonus is measured against the state with its flags
        // already set (nothing to add).
        host.L.DoString($"H55_DragonishSetOwners[\"{hero}\"] = 1; H55_DragonishHalfSetOwners[\"{hero}\"] = 1; H55_ContinuesEvent({player});", "test");
        var worn = Stats(host, h);
        host.L.DoString($"H55_DragonishSetOwners[\"{hero}\"] = 0; H55_DragonishHalfSetOwners[\"{hero}\"] = 0; H55_ContinuesEvent({player});", "test");
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal((worn.Att + 4, worn.Def + 4, worn.Sp + 4, worn.Kn + 4), Stats(host, h));
        host.L.DoString($"RemoveArtefact(\"{hero}\", 43); H55T_N = H55_GetDragonishSetCount(\"{hero}\");", "test");
        var seven = Stats(host, h);
        host.L.DoString($"H55_ContinuesEvent({player}); H55T_F = H55_DragonishSetOwners[\"{hero}\"]; H55T_H = H55_DragonishHalfSetOwners[\"{hero}\"];", "test");
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(7, host.L.GetGlobal("H55T_N").N);
        Assert.Equal((0.0, 1.0), (host.L.GetGlobal("H55T_F").N, host.L.GetGlobal("H55T_H").N));
        Assert.Equal((seven.Att - 2, seven.Def - 2, seven.Sp - 2, seven.Kn - 2), Stats(host, h));
    }

    /// <summary>
    /// Insights is a script-side skill in 5.5 (H55_ContinuesEvent "BaseSkills", H55-Core.lua 9929–9950): Spell Power +
    /// floor(level / 10) while the hero has RANGER_FEAT_INSIGHTS, taken back when he loses it.
    /// </summary>
    [Fact]
    public void InsightsAddsSpellPowerByLevel()
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, noMapScriptCheck: true);
        var h = HumanHero(g);
        int player = h.Owner + 1;
        h.Level = 25;
        host.L.DoString($"H55_ContinuesEvent({player});", "test");
        host.Tick(5);
        var before = Stats(host, h);
        // The perk is put on the hero directly (GiveHeroSkill would need its Avenger prerequisites).
        var insights = m.Ids!.Skills.Name((int)host.L.GetGlobal("RANGER_FEAT_INSIGHTS").N)!;
        h.Perks.Add(insights);
        host.L.DoString($"H55T_HAS = HasHeroSkill(\"{h.DefId}\", RANGER_FEAT_INSIGHTS) and 1 or 0; H55_ContinuesEvent({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(1, host.L.GetGlobal("H55T_HAS").N);
        Assert.Equal(before.Sp + 2, Stats(host, h).Sp);
        h.Perks.Remove(insights);
        host.L.DoString($"H55_ContinuesEvent({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(before.Sp, Stats(host, h).Sp);
    }

    /// <summary>
    /// OverrideObjectTooltipNameAndDescription (0x005e74e0 → command execute 0042a710): the supply network marks a garden
    /// an AI player takes (H55_MysticalGardenVisit) with the owner's name text and the garden description; the tooltip
    /// (00ce1730 / 00ce1820) shows those paths, which survive a save, and empty paths restore the object's own texts.
    /// </summary>
    [Fact]
    public void ScriptTooltipOverrideIsShownAndSaved()
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, noMapScriptCheck: true);
        var garden = g.Map.Objects.First(o => o.Shared.Type == "BUILDING_MYSTICAL_GARDEN");
        var ai = g.S.Heroes.First(h => h.Alive && h.Owner >= 0 && g.Player(h.Owner) is { Human: false });
        var own = g.ObjectTooltip(0, null, garden)!;
        host.L.DoString($"H55_MysticalGardenVisit(\"{ai.DefId}\", \"{garden.Name}\"); H55T_NAME = H55_Supply_Txt[{ai.Owner + 1}];", "test");
        host.Tick();
        Assert.Empty(Mmh55Install.OwnErrors(host));
        var t = g.ObjectTooltip(0, null, garden)!;
        Assert.Equal(host.L.GetGlobal("H55T_NAME").Str, t.NameRef);
        Assert.Equal("/Text/Game/Scripts/Supply/GardenDesc.txt", t.DescRef);
        Assert.True(m.Fs!.Exists("Text/Game/Scripts/Supply/GardenDesc.txt"));
        var copy = AdvState.Deserialize(g.S.Serialize());
        Assert.Equal(t.NameRef, copy.Obj(garden.Index).TooltipName);
        host.L.DoString($"OverrideObjectTooltipNameAndDescription(\"{garden.Name}\", \"\", \"\");", "test");
        host.Tick();
        var back = g.ObjectTooltip(0, null, garden)!;
        Assert.Equal(own.NameRef, back.NameRef);
        Assert.Equal(own.DescRef, back.DescRef);
    }
}
