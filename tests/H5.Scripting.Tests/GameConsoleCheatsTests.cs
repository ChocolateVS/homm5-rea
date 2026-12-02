using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;
using H5.Core.IO;
using H5.Scripting.Runtime;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>The data set under test (stock or MMH 5.5), loaded once.</summary>
public sealed class ConsoleGameData
{
    public readonly GameInstall Install = GameInstall.Locate();
    public readonly PakFileSystem Fs;
    public readonly AdventureDb Db;
    public readonly AdvMap Map;

    public ConsoleGameData()
    {
        Fs = PakFileSystem.OpenInstall(Install);
        var core = GameDatabase.Load(Fs);
        Db = AdventureDb.Load(core, Fs);
        Map = new MapLoader(core, Fs).Load(MapCatalog.Find(Fs, Install, "A2M1")!);
    }

    public Adventure.Engine.Adventure NewGame() => Adventure.Engine.Adventure.NewGame(Db, Map, GameSetup.AllPlayers(Map, 1, 7)).Game;
}

/// <summary>
/// The adventure screen's console commands (H5_Game.exe 0059c580; handlers 0058ca00 … 0058eda0, game functions
/// 00601870 … 00602df0 of the controller, engine commands executed by 00b0f550).
/// </summary>
[Collection("GameConsole")]
public class GameConsoleCheatsTests(ConsoleGameData d) : IClassFixture<ConsoleGameData>
{
    sealed class Hook(Adventure.Engine.Adventure game, bool multiplayer = false) : IAdventureConsole
    {
        public Adventure.Engine.Adventure Game => game;
        public bool Multiplayer => multiplayer;
        public int Player => game.Current.Index;
        public int SelectedHero { get; set; } = game.S.Heroes.FirstOrDefault(h => h.Alive && h.Owner == game.Current.Index)?.Id ?? -1;
        public AdvResult Apply(AdvCommand cmd) => game.Apply(cmd with { Player = game.Current.Index });
    }

    static List<string> Run(string line) => GameConsoleTests.Run(line);

    (Adventure.Engine.Adventure G, Hook H) Start(bool cheats = true, bool multiplayer = false)
    {
        var g = d.NewGame();
        var h = new Hook(g, multiplayer);
        GameConsole.AdventureStarted(h);
        if (cheats) Run("enable_cheats");
        return (g, h);
    }

    static void End() => GameConsole.AdventureStarted(null);

    [Fact]
    public void TheCommandsExistOnlyWithAnAdventureScreen()
    {
        End();
        Assert.Contains("Unknown command name'add_gold'", Run("add_gold 5"));
        try
        {
            Start(cheats: false);
            Assert.DoesNotContain("Unknown command name'add_gold'", Run("add_gold 5"));
            Assert.Contains("add_army", Run("help"));
        }
        finally { End(); }
    }

    [Fact]
    public void EnableCheatsPrintsTheExeLinesOrTheMultiplayerBan()
    {
        try
        {
            Start(cheats: false);
            Assert.Equal(new[] { "enable_cheats", "", "<color=green>Cheats enabled.",
                "<color=yellow>Playing with cheats is a perfect way to skip much fun of gameplay!", "" }, Run("enable_cheats"));
            Assert.True(GameConsole.CheatsEnabled);
            Start(cheats: false, multiplayer: true);
            Assert.Equal(new[] { "enable_cheats", "", "<color=red>Cheating is banned in multiplayer!", "" }, Run("enable_cheats"));
            Assert.False(GameConsole.CheatsEnabled);
        }
        finally { End(); }
    }

    [Fact]
    public void TheCheatsVariableEnablesCheatsAtTheStart()
    {
        try
        {
            Run("setvar cheats = 1");
            Start(cheats: false);
            Assert.True(GameConsole.CheatsEnabled);
        }
        finally { Run("setvar cheats = 0"); End(); }
    }

    [Fact]
    public void MoneyCommandsSetThePurseOnlyWithCheats()
    {
        try
        {
            var (g, _) = Start(cheats: false);
            var before = (int[])g.Current.Purse.R.Clone();
            Run("add_gold 500");
            Assert.Equal(before, g.Current.Purse.R);
            Run("enable_cheats");
            // 00602b30: CClearPlayerMoneyCmd then CAddPlayerMoneyCmd(0 … 0, gold) — the other resources go.
            Run("add_gold 0x1f4");
            Assert.Equal(new[] { 0, 0, 0, 0, 0, 0, 500 }, g.Current.Purse.R);
            Run("add_money");
            Assert.Equal(new[] { 100, 100, 100, 100, 100, 100, 100000 }, g.Current.Purse.R);
            Assert.Contains("<color=blue>Player money: 100 wood, 100 ore, 100 mercury, 100 crystals, 100 sulfur, 100 gems, 100000 gold",
                Run($"show_player_money {g.Current.Index + 1}"));
            Run("clear_money");
            Assert.Equal(new int[7], g.Current.Purse.R);
            Assert.Contains("<color=blue>Player money: no money", Run($"show_player_money {g.Current.Index + 1}"));
            Assert.Contains("<color=red>Player not found in game!", Run("show_player_money 9"));
            Assert.Equal(new[] { "add_gold help", "<color=green>usage: add_gold <gold>", "<color=green>Add <gold> to selected hero's cash." },
                Run("add_gold help"));
            Assert.Contains("<color=green>Shows player's resources for player(1-8).", Run("show_player_money"));
        }
        finally { End(); }
    }

    [Fact]
    public void AddArmyReplacesTheArmyByTheTownsCreatures()
    {
        try
        {
            var (g, h) = Start();
            var hero = g.S.Hero(h.SelectedHero)!;
            Assert.Equal(6, Run("add_army 1").Count);
            Run("add_army 1 0");
            var basic = GameConsole.ArmyCreatures(g, 1, 0);
            Assert.Equal(7, basic.Count);
            Assert.All(basic, c => Assert.Equal("TOWN_HEAVEN", g.Core.Creatures[c].Town));
            Assert.Equal(basic, hero.Army.Live().Select(s => s.Creature));
            Assert.All(hero.Army.Live(), s => Assert.Equal(100, s.Count));
            Run("add_army 8 2 0");
            var alt = GameConsole.ArmyCreatures(g, 8, 2);
            Assert.Equal(alt, hero.Army.Live().Select(s => s.Creature));
            Assert.All(alt, c => Assert.Equal(g.Core.Creatures[g.Core.Creatures[c].BaseCreature].Upgrades[1], c));
            Assert.All(hero.Army.Live(), s => Assert.Equal(1, s.Count));
            h.SelectedHero = -1;
            Assert.Contains("<color=red>Select a hero to add the army", Run("add_army 2 1"));
        }
        finally { End(); }
    }

    [Fact]
    public void AddExpGoesThroughTheChestCommand()
    {
        try
        {
            var (g, h) = Start();
            var hero = g.S.Hero(h.SelectedHero)!;
            long exp = hero.Experience;
            Run("add_exp 1500");
            Assert.Equal(exp + 1500, hero.Experience);
            Assert.NotEmpty(hero.PendingLevelUps);
            Assert.Equal(new[] { "add_exp", "<color=green>usage: add_exp nExp", "<color=green>Add selected hero nExp experience points." }, Run("add_exp"));
            h.SelectedHero = -1;
            Assert.Contains("<color=red>add_exp command was ignored. There is no selected hero.", Run("add_exp 10"));
        }
        finally { End(); }
    }

    [Fact]
    public void AddSkillByNameOrId()
    {
        try
        {
            var (g, h) = Start();
            var hero = g.S.Hero(h.SelectedHero)!;
            var m = hero.MasteryOf("HERO_SKILL_LOGISTICS");
            Run("add_skill logistics");
            Assert.Equal((Mastery)Math.Min(3, (int)m + 1), hero.MasteryOf("HERO_SKILL_LOGISTICS"));
            Run($"add_skill {g.Db.Perks["HERO_SKILL_LOGISTICS"].Index}");
            Assert.Equal((Mastery)Math.Min(3, (int)m + 2), hero.MasteryOf("HERO_SKILL_LOGISTICS"));
            Assert.Contains("<color=red>unknown skill no_such_skill", Run("add_skill no_such_skill"));
            Assert.Contains("<color=red>invalid skill ID -3", Run("add_skill -3"));
            // A perk whose basic skill the hero lacks: 00b57ab0's message, nothing learned.
            var perk = g.Db.Perks.Values.First(p => !p.IsSkill && p.BasicSkill.Length > 0 && hero.MasteryOf(p.BasicSkill) == Mastery.None
                                                    && g.Core.Skills.ContainsKey(p.BasicSkill));
            var o = Run("add_skill " + perk.Id["HERO_SKILL_".Length..].ToLowerInvariant());
            Assert.Contains($"CHEAT:Adding perk without basic skill. Teach {g.Core.Skills[perk.BasicSkill].Name} first", o);
            Assert.DoesNotContain(perk.Id, hero.Perks);
        }
        finally { End(); }
    }

    [Fact]
    public void LuckMoraleAndSpells()
    {
        try
        {
            var (g, h) = Start();
            var hero = g.S.Hero(h.SelectedHero)!;
            Run("set_hero_luck_morale 2 -1");
            Assert.Equal((2, -1), (hero.ScriptLuck, hero.ScriptMorale));
            Assert.Contains("<color=green>Set hero bas luck & morale.", Run("set_hero_luck_morale 1"));
            var spells = GameConsole.AllSpells(g);
            Assert.DoesNotContain(spells, s => g.Core.Spells[s].Index == 0x43);
            Run("add_all_spells");
            Assert.Contains(spells.First(s => g.Core.Spells[s].School == "MAGIC_SCHOOL_DESTRUCTIVE"), hero.Spells);
        }
        finally { End(); }
    }

    [Fact]
    public void AdvanceTimeEndsTheTurnAndEnergyChecksItsValue()
    {
        try
        {
            var (g, _) = Start();
            int player = g.Current.Index;
            Assert.Contains("<color=green>Advance game time by (28*nMonth+7*nWeek+nDay) game days.", Run("advance_time 1 2"));
            Run("advance_time 0 0 1");
            Assert.NotEqual(player, g.Current.Index);
            Assert.Contains("<color=red>Invalid energy value, must be positive integer", Run("add_energy 0"));
            Assert.Contains("<color=green>usage: add_energy nEnergy", Run("add_energy"));
        }
        finally { End(); }
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("0x10", 16)]
    [InlineData("010", 8)]
    [InlineData("-7", -7)]
    [InlineData("abc", 0)]
    [InlineData("5x", 5)]
    public void ArgumentsAreReadWithScanfI(string s, int v) => Assert.Equal(v, GameConsole.ScanInt(s));
}
