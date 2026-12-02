using System.Globalization;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Scripting.Runtime;

/// <summary>What the adventure screen gives the console's cheat commands (the exe's adventure controller, 006089a0).</summary>
public interface IAdventureConsole
{
    Adventure.Engine.Adventure Game { get; }
    /// <summary>World vf 0x14 bytes +0x88 (network game) or +0x89 (the second mode) set: cheats are banned.</summary>
    bool Multiplayer { get; }
    /// <summary>The controller's player (+0x3c): the local player.</summary>
    int Player { get; }
    /// <summary>The player's selected hero (00603860: selection array +0x24, entry vf 0x2c · 0x1c); -1 = none.</summary>
    int SelectedHero { get; }
    /// <summary>The engine command path (006043a0 → 00b0f550).</summary>
    AdvResult Apply(AdvCommand cmd);
}

/// <summary>
/// The adventure screen's developer / cheat commands (H5_Game.exe adventure screen constructor 0059c580: each
/// FUN_00401b20(name) + FUN_00499690(&amp;cmd, handler, screen)). They exist only while an adventure screen is up
/// (<see cref="Adventure"/> set); elsewhere their names answer "Unknown command name". Output goes to the console
/// stream 0xff540c with the colour tags of FUN_008c9750 (0 white, 1 red, 2 green, 3 blue, 4 pink, 5 grey, 6 cyan,
/// 7 yellow, 8 brown, 9 orange) and line ends 00403550 ("\n": a lone one is an empty line).
/// The game functions check the controller's cheat flag (+0x74, set by enable_cheats only, cleared by each new
/// controller 006089a0, so not saved) and, most of them, 00603360 (controller +0x44 == 0, not identified: taken as
/// true), and post engine commands (<see cref="IAdventureConsole.Apply"/>).
/// </summary>
public static partial class GameConsole
{
    /// <summary>The running adventure screen; null = none (the commands are not registered).</summary>
    public static IAdventureConsole? Adventure;
    /// <summary>Controller +0x74 (and DAT_00fd9e28): enable_cheats ran in this adventure session.</summary>
    public static bool CheatsEnabled;

    /// <summary>The commands 0059c580 registers that are ported here, in the order of the task's list.</summary>
    public static readonly string[] AdventureCommands =
    {
        "enable_cheats", "add_army", "add_money", "add_gold", "clear_money", "advance_time", "add_exp",
        "show_player_money", "add_skill", "add_all_spells", "set_hero_luck_morale", "add_energy",
    };

    static readonly string[] ColourTags = { "white", "red", "green", "blue", "pink", "grey", "cyan", "yellow", "brown", "orange" };

    /// <summary>One console line written with FUN_008c9750(colour) then the text.</summary>
    static void Out(int colour, string text) => Print($"<color={ColourTags[colour]}>{text}");

    static void Usage(string name, string args, string help)
    {
        Out(2, "usage: " + name + args);
        Out(2, help);
    }

    /// <summary>
    /// A new adventure screen (the controller 006089a0 clears +0x74); with the console variable "cheats" set
    /// (DAT_00fd719d, registered by 005a00a0) the screen start 00598f90 runs enable_cheats (0059983e → 0058ca00).
    /// </summary>
    public static void AdventureStarted(IAdventureConsole? adventure)
    {
        Adventure = adventure;
        CheatsEnabled = false;
        if (adventure != null && BaseLibrary.ConsoleVar("cheats") is { } v && v.Length > 0
            && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f != 0)
            EnableCheats();
    }

    /// <summary>The adventure commands (handler argument 3, "execute", is 1 for a typed line).</summary>
    static bool AdventureCommand(string name, List<string> args)
    {
        if (Adventure == null) return false;
        switch (name)
        {
            case "enable_cheats": EnableCheats(); return true;
            case "add_army": AddArmy(args); return true;
            case "add_money": // 0058cb20 → 00602ad0: 100 of each resource and 100000 gold (the purse is set, not added to)
                if (CheatGate()) SetMoney(new[] { 100, 100, 100, 100, 100, 100, 100000 });
                return true;
            case "add_gold": // 0058e500 → 00602b30: the purse becomes 0 … 0, gold
                if (OneArg(args)) { if (CheatGate()) SetMoney(new[] { 0, 0, 0, 0, 0, 0, ScanInt(args[0]) }); }
                else Usage(name, " <gold>", "Add <gold> to selected hero's cash.");
                return true;
            case "clear_money": // 0058cb40 → 00602b80
                if (CheatGate()) SetMoney(new int[7]);
                return true;
            case "advance_time": AdvanceTime(args); return true;
            case "add_exp": AddExp(args); return true;
            case "show_player_money": ShowPlayerMoney(args); return true;
            case "add_skill": AddSkill(args); return true;
            case "add_all_spells": AddAllSpells(args); return true;
            case "set_hero_luck_morale": SetLuckMorale(args); return true;
            case "add_energy": AddEnergy(args); return true;
        }
        return false;
    }

    /// <summary>The 0x58e500-style test: exactly one argument and it is not "help".</summary>
    static bool OneArg(List<string> args) => args.Count == 1 && args[0] != "help";

    /// <summary>+0x74 and 00603360 (controller +0x44 == 0: not identified, taken as true).</summary>
    static bool CheatGate() => CheatsEnabled;

    static AdvResult Post(AdvCommand cmd) => Adventure!.Apply(cmd);

    static HeroState? SelectedHero() =>
        Adventure!.SelectedHero >= 0 ? Adventure.Game.S.Hero(Adventure.SelectedHero) : null;

    /// <summary>0058ca00 + 00601c30.</summary>
    static void EnableCheats()
    {
        Print("");
        if (Adventure!.Multiplayer)
        {
            Out(1, "Cheating is banned in multiplayer!");
            Print("");
            return;
        }
        Out(2, "Cheats enabled.");
        Out(7, "Playing with cheats is a perfect way to skip much fun of gameplay!");
        Print("");
        // 00601c30 (again only outside multiplayer): the controller's key/value set (+0x8c, vf 8) gets "CHEATER"
        // (00601bc0) — its readers are not traced — then +0x74 = 1 and DAT_00fd9e28 = 1.
        CheatsEnabled = true;
    }

    /// <summary>006029c0: CClearPlayerMoneyCmd then CAddPlayerMoneyCmd(amounts) — the purse becomes the amounts.</summary>
    static void SetMoney(int[] amounts)
    {
        if (!CheatsEnabled) return;
        Post(new ClearPlayerMoneyCmd());
        Post(new AddPlayerMoneyCmd(amounts));
    }

    /// <summary>0058e310 → 00602060.</summary>
    static void AddArmy(List<string> args)
    {
        if (args.Count < 2)
        {
            Out(2, "usage: add_army nTownID nUpgrade [nCreatures]");
            Out(2, "Replaces current hero army by all creatures from nTownID of upgrade bUpgrade");
            Out(2, "Towns: 1 = Haven, 2 = Sylvan, 3 = Academy, 4 = Dungeon, 5 = Necropolis, 6 = Inferno, 7 = Fortress, 8 = Stronghold");
            Out(2, "nUpgrade: 0 = basic, 1 = upgraded, 2 = alternative upgrade");
            Out(2, "nCreatures: number of creatures in each stack (default = 100)");
            return;
        }
        int town = ScanInt(args[0]), upgrade = ScanInt(args[1]), count = args.Count < 3 ? 100 : ScanInt(args[2]);
        if (!CheatGate()) return;
        if (SelectedHero() is not { } h)
        {
            Out(1, "Select a hero to add the army");
            return;
        }
        for (int slot = 0; slot < Army.Slots; slot++) Post(new SetHeroCreatureCmd(h.Id, slot));
        if (count < 2) count = 1;
        foreach (var c in ArmyCreatures(Adventure!.Game, town, upgrade)) Post(new HireCreaturesFreeCmd(h.Id, c, count));
    }

    /// <summary>
    /// 00602060's list: town 1..8 → TOWN_HEAVEN (3) … TOWN_STRONGHOLD (10) (00af10f0 on town − 1; anything else →
    /// TOWN_NO_TYPE, 2); every creature id 1 .. count − 1 (00acb380) of that town (record +0x98), in id order: with no
    /// base creature (+0x100 = 0) when nUpgrade is 0, else the base's first upgrade (+0x104[0]) for 1 and its second
    /// (+0x104[1]) for 2.
    /// </summary>
    public static List<string> ArmyCreatures(Adventure.Engine.Adventure game, int town, int upgrade)
    {
        string[] towns = { "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_ACADEMY", "TOWN_DUNGEON", "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_FORTRESS", "TOWN_STRONGHOLD" };
        string type = town - 1 is >= 0 and <= 7 ? towns[town - 1] : "TOWN_NO_TYPE";
        var creatures = game.Core.Creatures;
        var res = new List<string>();
        foreach (var c in creatures.Values.Where(c => c.Number >= 1).OrderBy(c => c.Number))
        {
            if (c.Town != type) continue;
            if (!creatures.TryGetValue(c.BaseCreature, out var b) || b.Number <= 0)
            {
                if (upgrade == 0) res.Add(c.Id);
                continue;
            }
            if (b.Upgrades.Count >= 1 && b.Upgrades[0] == c.Id && upgrade == 1) res.Add(c.Id);
            if (b.Upgrades.Count >= 2 && b.Upgrades[1] == c.Id && upgrade == 2) res.Add(c.Id);
        }
        return res;
    }

    /// <summary>0058eaf0 → 00602bc0: (28·nMonth + 7·nWeek + nDay) CEndOfTurn commands for the player.</summary>
    static void AdvanceTime(List<string> args)
    {
        if (args.Count != 3)
        {
            Usage("advance_time", " nMonth, nWeek, nDay", "Advance game time by (28*nMonth+7*nWeek+nDay) game days.");
            return;
        }
        int days = (ScanInt(args[1]) + ScanInt(args[0]) * 4) * 7 + ScanInt(args[2]);
        if (!CheatGate()) return;
        // 006047a0 first drops the controller's +0x58 object (not identified). Each CEndOfTurn (00427140 → world vf
        // 0xd0 = 00998760) ends the turn only while the player's turn state is 0: after the first one the rest do
        // nothing unless the turn came back to the player at once (the engine rejects them: "not your turn").
        for (int i = 0; i < days; i++) Post(new EndTurnCmd());
    }

    /// <summary>0058e620 → 00602c90: CTakeChestCmd(hero, 0 gold, nExp).</summary>
    static void AddExp(List<string> args)
    {
        if (!OneArg(args))
        {
            Usage("add_exp", " nExp", "Add selected hero nExp experience points.");
            return;
        }
        int exp = ScanInt(args[0]);
        if (!CheatGate()) return;
        if (SelectedHero() is not { } h)
        {
            Out(1, "add_exp command was ignored. There is no selected hero.");
            return;
        }
        Post(new TakeChestCmd(h.Id, 0, exp));
    }

    /// <summary>0058ec30 → 00601870: world vf 0x68(n) → "Player money: " + 009d1020's text (blue).</summary>
    static void ShowPlayerMoney(List<string> args)
    {
        if (args.Count != 1)
        {
            Usage("show_player_money", " nPlayer", "Shows player's resources for player(1-8).");
            return;
        }
        int n = ScanInt(args[0]);
        if (!CheatGate()) return;
        if (Adventure!.Game.Player(n - 1) is not { } p)
        {
            Out(1, "Player not found in game!");
            return;
        }
        Out(3, "Player money: " + MoneyText(p.Purse.R));
    }

    /// <summary>009d1020: "N name" for each positive resource joined by ", ", or "no money".</summary>
    public static string MoneyText(int[] r)
    {
        string[] names = { "wood", "ore", "mercury", "crystals", "sulfur", "gems", "gold" };
        var parts = Enumerable.Range(0, 7).Where(i => r[i] > 0).Select(i => r[i].ToString(CultureInfo.InvariantCulture) + " " + names[i]).ToList();
        return parts.Count == 0 ? "no money" : string.Join(", ", parts);
    }

    /// <summary>0058e8e0: 0058e740 parses the skill, then 00602570 (cheat flag and a selected hero only) posts CGiveSkillCmd.</summary>
    static void AddSkill(List<string> args)
    {
        if (!OneArg(args))
        {
            Usage("add_skill", " [Skill ID or name] ", "Add skill to selected hero.");
            return;
        }
        var game = Adventure!.Game;
        string? skill;
        var a = args[0];
        if (IsNumber(a))
        {
            int id = ScanInt(a);
            if (id < 1)
            {
                Out(1, "invalid skill ID " + a);
                return;
            }
            // An id past the table is passed on by the exe; here only a Skills.xdb row is.
            skill = game.Db.Perks.Values.FirstOrDefault(p => p.Index == id)?.Id;
        }
        else
        {
            // "HERO_SKILL_" + the name upper-cased (toupper, 0058bbe0), looked up in the HERO_SKILL enum (009f5c90).
            var key = "HERO_SKILL_" + a.ToUpperInvariant();
            skill = game.Db.Perks.TryGetValue(key, out var p) && p.Index > 0 ? key : null;
            if (skill == null)
            {
                Out(1, "unknown skill " + a);
                return;
            }
        }
        if (!CheatsEnabled || SelectedHero() is not { } h || skill == null) return;
        // 00b57ab0 prints this (no colour) and learns nothing.
        if (game.PerkLacksBasicSkill(h, skill))
        {
            var basic = game.Db.Perks[skill].BasicSkill;
            Print("CHEAT:Adding perk without basic skill. Teach " + (game.Core.Skills.TryGetValue(basic, out var sd) ? sd.Name : basic) + " first");
            return;
        }
        Post(new GiveSkillCmd(h.Id, skill));
    }

    /// <summary>
    /// 0058d2f0 → 00602510: flag = no argument or _wtoi(argument) == 1; spells 1 .. 0x160 (00847890 = 0x161) that
    /// 00a349f0 allows — RUNIC or WARCRIES, else not 0x43 (Dark Ritual) and a spell not SPECIAL / NONE — each a
    /// CAddHeroSpellCmd(hero, spell, flag) (00602460).
    /// </summary>
    static void AddAllSpells(List<string> args)
    {
        bool flag = args.Count == 0 || WToI(args[0]) == 1;
        if (!CheatGate() || SelectedHero() is not { } h) return;
        foreach (var sp in AllSpells(Adventure!.Game)) Post(new AddHeroSpellCmd(h.Id, sp, flag));
    }

    /// <summary>The spells add_all_spells teaches, in id order.</summary>
    public static List<string> AllSpells(Adventure.Engine.Adventure game)
    {
        var byIndex = game.Core.Spells.Values.Where(s => s.Index > 0).GroupBy(s => s.Index).ToDictionary(g => g.Key, g => g.First());
        var res = new List<string>();
        for (int i = 1; i < 0x161; i++)
        {
            if (!byIndex.TryGetValue(i, out var s)) continue;
            bool ok = s.School is "MAGIC_SCHOOL_RUNIC" or "MAGIC_SCHOOL_WARCRIES"
                      || (i != 0x43 && s.School is not ("MAGIC_SCHOOL_SPECIAL" or "MAGIC_SCHOOL_NONE"));
            if (ok) res.Add(s.Id);
        }
        return res;
    }

    /// <summary>0058e9e0 → 00602df0: CSetHeroLuckMoraleCmd(hero, nLuck, nMorale).</summary>
    static void SetLuckMorale(List<string> args)
    {
        if (args.Count < 2)
        {
            Usage("set_hero_luck_morale", " nLuck nMorale", "Set hero bas luck & morale.");
            return;
        }
        int luck = ScanInt(args[0]), morale = ScanInt(args[1]);
        if (!CheatGate() || SelectedHero() is not { } h) return;
        Post(new SetHeroLuckMoraleCmd(h.Id, luck, morale));
    }

    /// <summary>
    /// 0058eda0 → 00601b10: CGhostAddEnergy (vtable 00e0e4f8, execute 00428260: ghost vf 0x30(n)) for the player's
    /// ghost (selection entry +8, 006038a0). Ghosts exist only in network games with ghost mode, where cheats are banned,
    /// so with cheats on there is no ghost and nothing is posted.
    /// </summary>
    static void AddEnergy(List<string> args)
    {
        if (!OneArg(args))
        {
            Usage("add_energy", " nEnergy", "Add selected ghost nEnergy energy points.");
            return;
        }
        if (ScanInt(args[0]) <= 0) Out(1, "Invalid energy value, must be positive integer");
    }

    /// <summary>FUN_00a48050: sscanf "%i" (sign, 0x hex, leading-0 octal, decimal), 0 when nothing is read.</summary>
    public static int ScanInt(string s)
    {
        int i = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        bool neg = false;
        if (i < s.Length && (s[i] == '+' || s[i] == '-')) { neg = s[i] == '-'; i++; }
        int radix = 10;
        if (i + 1 < s.Length && s[i] == '0' && (s[i + 1] == 'x' || s[i + 1] == 'X') && i + 2 < s.Length && Uri.IsHexDigit(s[i + 2])) { radix = 16; i += 2; }
        else if (i < s.Length && s[i] == '0') radix = 8;
        long v = 0;
        for (; i < s.Length; i++)
        {
            int d = s[i] is >= '0' and <= '9' ? s[i] - '0' : s[i] is >= 'a' and <= 'f' ? s[i] - 'a' + 10 : s[i] is >= 'A' and <= 'F' ? s[i] - 'A' + 10 : 99;
            if (d >= radix) break;
            v = unchecked(v * radix + d);
        }
        return unchecked((int)(neg ? -v : v));
    }

    /// <summary>FUN_00a48080: _wtoi.</summary>
    static int WToI(string s)
    {
        int i = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        bool neg = false;
        if (i < s.Length && (s[i] == '+' || s[i] == '-')) { neg = s[i] == '-'; i++; }
        long v = 0;
        for (; i < s.Length && s[i] is >= '0' and <= '9'; i++) v = unchecked(v * 10 + (s[i] - '0'));
        return unchecked((int)(neg ? -v : v));
    }

    /// <summary>FUN_00a481b0: an optional sign then digits only, no leading zero unless the number is "0".</summary>
    static bool IsNumber(string s)
    {
        if (s.Length == 0) return false;
        int sign = s[0] is '-' or '+' ? 1 : 0;
        int digits = s.Length - sign;
        if (digits == 0 || (digits > 1 && s[sign] == '0')) return false;
        for (int i = sign; i < s.Length; i++) if (s[i] is < '0' or > '9') return false;
        return true;
    }
}
