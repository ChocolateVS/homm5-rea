using H5.Adventure.Engine;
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

    static (double Att, double Def, double Sp, double Kn, double Luck) Stats(AdventureScripting host, string hero) =>
        (Num(host, $"GetHeroStat(\"{hero}\", STAT_ATTACK)"), Num(host, $"GetHeroStat(\"{hero}\", STAT_DEFENCE)"),
         Num(host, $"GetHeroStat(\"{hero}\", STAT_SPELL_POWER)"), Num(host, $"GetHeroStat(\"{hero}\", STAT_KNOWLEDGE)"),
         Num(host, $"GetHeroStat(\"{hero}\", STAT_LUCK)"));

    /// <summary>
    /// Script-side artifact sets (H55_ContinuesEvent "ArtSets", H55-Core.lua 8178–8410): wearing the pieces sets the set's
    /// owner flags and changes the hero's stats once; the bonus is measured against a pass that already has the flags set
    /// (the pieces' own stats are the engine's). Necro: half (3) + full (6) Spell Power +6 each; Pirate: Attack +6 / +6;
    /// Dwarven: Defence +4 / +4; Monk: full (5) Spell Power +4, its half part only at exactly 3; Guardian: full (4) +1 to
    /// all four, its half part only at exactly 2; Lion: Attack +6; Archer: Luck +1. Taking one piece off takes the full
    /// part back.
    /// </summary>
    [Theory]
    [InlineData("Necro", "6,70,71,33,55,83", "Necro,NecroHalf", 0, 0, 12, 0, 0, 0, 0, 6, 0, 0)]
    [InlineData("Pirate", "127,128,129,130,131,132", "Pirate,PirateHalf", 12, 0, 0, 0, 0, 6, 0, 0, 0, 0)]
    [InlineData("Dwarven", "48,49,50,51", "Dwarven,DwarvenHalf", 0, 8, 0, 0, 0, 0, 4, 0, 0, 0)]
    [InlineData("Monk", "116,117,118,119,172", "Monk,MonkHalf", 0, 0, 4, 0, 0, 0, 0, 4, 0, 0)]
    [InlineData("Guardian", "13,120,121,122", "Guardian,GuardianHalf", 1, 1, 1, 1, 0, 1, 1, 1, 1, 0)]
    [InlineData("Lion", "11,16,31", "Lion", 6, 0, 0, 0, 0, 6, 0, 0, 0, 0)]
    [InlineData("Archer", "4,95", "Archer", 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)]
    public void ArtifactSetBonusIsGivenAndTakenBack(string set, string pieces, string flags,
        int a, int d, int sp, int k, int luck, int la, int ld, int lsp, int lk, int lluck)
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, noMapScriptCheck: true);
        var h = HumanHero(g);
        int player = h.Owner + 1;
        string hero = h.DefId;
        var ids = pieces.Split(',');
        Strip(host, hero);
        foreach (var id in ids) host.L.DoString($"GiveArtefact(\"{hero}\", {id});", "test");
        Assert.True(ids.Length == Num(host, $"H55_Get{set}SetCount(\"{hero}\")"), string.Join(",", h.Artifacts) + " / bag " + string.Join(",", h.Backpack));
        string SetFlags(string v) => string.Join(" ", flags.Split(',').Select(f => $"H55_{f}SetOwners[\"{hero}\"] = {v};"));
        host.L.DoString(SetFlags("1") + $" H55_ContinuesEvent({player});", "test");
        var worn = Stats(host, hero);
        host.L.DoString(SetFlags("0") + $" H55_ContinuesEvent({player});", "test");
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal((worn.Att + a, worn.Def + d, worn.Sp + sp, worn.Kn + k, worn.Luck + luck), Stats(host, hero));
        Assert.Equal(1, Num(host, $"H55_{flags.Split(',')[0]}SetOwners[\"{hero}\"]"));
        // One piece off: the full-set part goes (the measure is again against the flags' state, so the piece's own
        // stats do not count).
        host.L.DoString($"RemoveArtefact(\"{hero}\", {ids[^1]});", "test");
        var less = Stats(host, hero);
        host.L.DoString($"H55_ContinuesEvent({player});", "test");
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal((less.Att - la, less.Def - ld, less.Sp - lsp, less.Kn - lk, less.Luck - lluck), Stats(host, hero));
        Assert.Equal(0, Num(host, $"H55_{flags.Split(',')[0]}SetOwners[\"{hero}\"]"));
    }

    /// <summary>
    /// Script errors of a visit, without the one the exe raises too: a question callback that is itself a call
    /// ("H55_X('h','b')") is run as DoString("%s(%d,%d)") and its nil result called (docs/mmh55/SCRIPTS.md §2).
    /// </summary>
    static List<string> VisitErrors(AdventureScripting host) => Mmh55Install.OwnErrors(host)
        .Where(e => !(e.StartsWith("callback ") && e.Contains("')") && e.Contains("attempt to call a nil value"))).ToList();

    /// <summary>The player's walk onto the object: hero on its entrance, MoveHeroCmd to his own tile (OBJECT_TOUCH).</summary>
    static void Visit(Adventure.Engine.Adventure g, AdventureScripting host, HeroState h, string handler, string? name = null)
    {
        name ??= host.World.Triggers.First(t => t.Key.StartsWith("4|") && t.Value == handler).Key[2..];
        var obj = g.ObjectByName(name)!;
        var at = obj.ActiveTiles.FirstOrDefault(obj.Pos);
        host.L.DoString($"SetObjectPosition(\"{h.DefId}\", {at.X}, {at.Y}, {at.Floor});", "test");
        host.Tick();
        h.MovePoints = Math.Max(h.MovePoints, 1000);
        var r = host.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        host.Tick(10);
    }

    /// <summary>
    /// The set exchanges offered by visited buildings (H55-AdvMap.lua 2590–2780), answered "yes" (to both questions where
    /// there are two): Spell Shop takes the six Cornucopia pieces for artifact 183, or the four Moon Disc pieces for 163;
    /// Memory Mentor the four Tomes for 126; Astrologer the four Sar-Issus pieces for 22; Black Market the four Guardian
    /// pieces for 125.
    /// </summary>
    [Theory]
    [InlineData("Maps/Multiplayer/A2M4", "H55_SpellShopVisit", "97,98,99,100,101,102", 183)]
    [InlineData("Maps/Multiplayer/A2M4", "H55_SpellShopVisit", "159,160,161,162", 163)]
    [InlineData("Maps/Multiplayer/A2M1", "H55_MemoryMentorVisit", "76,77,78,79", 126)]
    [InlineData("Maps/Multiplayer/A2M4", "H55_AstrologerVisit", "44,45,46,47", 22)]
    [InlineData("Maps/Multiplayer/A2M4", "H55_BlackMarketVisit", "13,120,121,122", 125)]
    public void BuildingExchangesACompleteSet(string map, string handler, string pieces, int result)
    {
        if (!m.Present) return;
        var (g, host) = m.Start(map, noMapScriptCheck: true);
        host.AutoAnswerUi = true;
        var h = HumanHero(g);
        Strip(host, h.DefId);
        var ids = pieces.Split(',');
        foreach (var id in ids) host.L.DoString($"GiveArtefact(\"{h.DefId}\", {id});", "test");
        Visit(g, host, h, handler);
        var errors = VisitErrors(host);
        Assert.True(errors.Count == 0, string.Join(" | ", errors));
        foreach (var id in ids) Assert.Equal(0, Num(host, $"HasArtefact(\"{h.DefId}\", {id}, 0) and 1 or 0"));
        Assert.Equal(1, Num(host, $"HasArtefact(\"{h.DefId}\", {result}, 0) and 1 or 0"));
    }

    /// <summary>
    /// Legion artifacts (H55_WeeklyEvents "Regalia", H55-Core.lua 6046–6160): once a week a hero who is not a governor and
    /// carries Legion T1 as his highest Legion piece gets round(Knowledge + bonus) (at least 1) more creatures of the
    /// first stack of his race's tier 1 (bonus: Recruitment 5, Crown of Courage 10, Valorious Armor 5), once per week.
    /// </summary>
    [Fact]
    public void LegionAddsWeeklyRecruitsToTheHerosArmy()
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, noMapScriptCheck: true);
        var h = HumanHero(g);
        int player = h.Owner + 1;
        string hero = h.DefId;
        Strip(host, hero);
        host.L.DoString($"H55T_R = H55_GetHeroRaceNum(\"{hero}\"); AddHeroCreatures(\"{hero}\", H55_Creatures[H55T_R][1][1], 5); GiveArtefact(\"{hero}\", ARTIFACT_LEGION_T1);", "test");
        string t1 = $"GetHeroCreatures(\"{hero}\", H55_Creatures[H55T_R][1][1]) + GetHeroCreatures(\"{hero}\", H55_Creatures[H55T_R][1][2]) + GetHeroCreatures(\"{hero}\", H55_Creatures[H55T_R][1][3])";
        double kn = Num(host, $"GetHeroStat(\"{hero}\", STAT_KNOWLEDGE)");
        double bonus = Num(host, $"HasHeroSkill(\"{hero}\", PERK_RECRUITMENT) and 5 or 0");
        double before = Num(host, t1);
        host.L.DoString($"H55_WeeklyEvents({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(before + Math.Max(1, kn + bonus), Num(host, t1));
        Assert.Equal(1, Num(host, $"H55_LegionT1Received[\"{hero}\"]"));
        // The same week again: nothing more.
        host.L.DoString($"H55_WeeklyEvents({player});", "test");
        host.Tick(5);
        Assert.Equal(before + Math.Max(1, kn + bonus), Num(host, t1));
    }

    /// <summary>
    /// Level-scaled script skills (H55_ContinuesEvent "BaseSkills", H55-Core.lua 9975–10100, like Insights): while the hero
    /// has the perk the script keeps the stat raised by its power and takes it back when he loses it. Level 30: Secrets of
    /// Destruction Knowledge + floor(L / 10) = 3; Stamina (Bodybuilding) Defence + floor(L / 10) = 3, plus the "Statboost" +2 from level 10 (9469) = 5; Tribal (Caster
    /// Certificate) Spell Power + floor(L / 5) = 6.
    /// </summary>
    [Theory]
    [InlineData("WARLOCK_FEAT_SECRETS_OF_DESTRUCTION", 0, 0, 0, 3)]
    [InlineData("HERO_SKILL_BODYBUILDING", 0, 5, 0, 0)]
    [InlineData("KNIGHT_FEAT_CASTER_CERTIFICATE", 0, 0, 6, 0)]
    public void LevelScaledScriptSkillIsGivenAndTakenBack(string perk, int a, int d, int sp, int k)
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, noMapScriptCheck: true);
        var h = HumanHero(g);
        int player = h.Owner + 1;
        h.Level = 30;
        host.L.DoString($"H55_ContinuesEvent({player});", "test");
        host.Tick(5);
        var before = Stats(host, h.DefId);
        var name = m.Ids!.Skills.Name((int)host.L.GetGlobal(perk).N)!;
        Assert.DoesNotContain(name, h.Perks);
        h.Perks.Add(name);
        host.L.DoString($"H55_ContinuesEvent({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal((before.Att + a, before.Def + d, before.Sp + sp, before.Kn + k, before.Luck), Stats(host, h.DefId));
        h.Perks.Remove(name);
        host.L.DoString($"H55_ContinuesEvent({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(before, Stats(host, h.DefId));
    }

    /// <summary>
    /// Dimension Doors (H55_MagiHutVisit / H55_MagiHutAccept / H55_InterfaceNow, H55-AdvMap.lua 2123–2255): on a map whose
    /// script sets H55_DimensionDoorsOnThisMap = 1 (H55-Settings.lua 24: "copy this variable on a personal map"; no map
    /// in the install does, and the 5.5 RMG preset table never places RMGDimensionDoor) H55_ContinuesEvent gives the Huts
    /// of Magi this handler (H55-Core.lua 7573). Visiting one with no enemy hero within 8 tiles and answering "yes" refills
    /// the hero's mana and opens his own town by "interfacing" (H55_InterfacingStatus = 1, town remembered).
    /// </summary>
    [Fact]
    public void HutOfMagiDimensionDoorInterfacesWithTheOwnTown()
    {
        if (!m.Present) return;
        // The variable as a map would set it: in force before the scripts' one-time setup (H55_DelayedVariables).
        var (g, host) = m.Start("Maps/Multiplayer/A1M9", new() { ["H55_DimensionDoorsOnThisMap"] = "1" }, noMapScriptCheck: true);
        host.AutoAnswerUi = true;
        var h = HumanHero(g);
        string hero = h.DefId;
        Assert.Empty(Mmh55Install.OwnErrors(host));
        var huts = host.World.Triggers.Where(t => t.Key.StartsWith("4|") && t.Value == "H55_MagiHutVisit").Select(t => t.Key[2..]).ToList();
        Assert.Equal(g.Map.Objects.Count(o => o.Shared?.Type == "BUILDING_HUT_OF_MAGI"), huts.Count);
        host.L.DoString($"ChangeHeroStat(\"{hero}\", STAT_MANA_POINTS, -GetHeroStat(\"{hero}\", STAT_MANA_POINTS));", "test");
        // A hut with no enemy hero within 8 tiles (H55_IsEnemyNearby, else "enemy hero nearby").
        double Nearest(string n)
        {
            host.L.DoString($"H55T_M = 999; for i, e in H55_GetAllHeroes() do if GetObjectOwner(e) ~= {h.Owner + 1} and H55_GetDistance(\"{n}\", e) < H55T_M then H55T_M = H55_GetDistance(\"{n}\", e) end; end;", "test");
            return host.L.GetGlobal("H55T_M").N;
        }
        var hut = huts.OrderByDescending(Nearest).First();
        Assert.True(Nearest(hut) >= 8);
        Visit(g, host, h, "H55_MagiHutVisit", hut);
        host.Tick(20);
        var errors = VisitErrors(host);
        Assert.True(errors.Count == 0, string.Join(" | ", errors));
        Assert.Equal(1, Num(host, $"H55_InterfacingStatus[\"{hero}\"]"));
        Assert.Equal(h.Owner + 1, Num(host, $"GetObjectOwner(H55_InterfacingTown[\"{hero}\"])"));
        Assert.Equal(Num(host, $"H55_GetMaxMana(\"{hero}\")"), Num(host, $"GetHeroStat(\"{hero}\", STAT_MANA_POINTS)"));
    }

    /// <summary>
    /// RPG potions (H55_RPGPotions = 1; H55_DailyEvents "Potions", H55-Core.lua 7025–7040, and H55_ContinuesEvent
    /// "Movepotion", 8504): a worn mana potion is drunk at the day's start (mana +999, capped by ChangeHeroStat) and
    /// removed; a worn move potion is removed and marks the hero, who then gets 2800 movement (clamped at his maximum)
    /// once his movement is at most 100.
    /// </summary>
    [Fact]
    public void RpgPotionsAreDrunkAtTheDaysStart()
    {
        if (!m.Present) return;
        var (g, host) = m.Start(Map, new() { ["H55_RPGPotions"] = "1" }, noMapScriptCheck: true);
        var h = HumanHero(g);
        int player = h.Owner + 1;
        string hero = h.DefId;
        Strip(host, hero);
        // Both potions use the same slot: one at a time.
        host.L.DoString($"GiveArtefact(\"{hero}\", ARTIFACT_POTION01); ChangeHeroStat(\"{hero}\", STAT_MANA_POINTS, -GetHeroStat(\"{hero}\", STAT_MANA_POINTS));", "test");
        Assert.Equal(1, Num(host, $"HasArtefact(\"{hero}\", ARTIFACT_POTION01, 1) and 1 or 0"));
        Assert.Equal(0, h.Mana);
        host.L.DoString($"H55_DailyEvents({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(0, Num(host, $"HasArtefact(\"{hero}\", ARTIFACT_POTION01, 0) and 1 or 0"));
        Assert.Equal(Math.Min(999, g.ScriptMaxMana(h)), h.Mana);
        host.L.DoString($"GiveArtefact(\"{hero}\", ARTIFACT_POTION02);", "test");
        Assert.Equal(1, Num(host, $"HasArtefact(\"{hero}\", ARTIFACT_POTION02, 1) and 1 or 0"));
        host.L.DoString($"H55_DailyEvents({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(0, Num(host, $"HasArtefact(\"{hero}\", ARTIFACT_POTION02, 0) and 1 or 0"));
        Assert.Equal(1, Num(host, $"H55_MovePotionDrinkers[\"{hero}\"]"));
        // The same pass without the mark first: what the rest of H55_ContinuesEvent does to movement.
        host.L.DoString($"H55_MovePotionDrinkers[\"{hero}\"] = 0;", "test");
        h.MovePoints = 50;
        host.L.DoString($"H55_ContinuesEvent({player});", "test");
        host.Tick(5);
        int rest = h.MovePoints - 50;
        host.L.DoString($"H55_MovePotionDrinkers[\"{hero}\"] = 1;", "test");
        h.MovePoints = 50;
        host.L.DoString($"H55_ContinuesEvent({player});", "test");
        host.Tick(5);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        Assert.Equal(0, rest);
        // ChangeHeroStat clamps movement at the hero's maximum (0x005c3620 wrapper).
        Assert.Equal(Math.Min(h.MaxMovePoints, 50 + 2800), h.MovePoints);
        Assert.Equal(0, Num(host, $"H55_MovePotionDrinkers[\"{hero}\"]"));
    }
}
