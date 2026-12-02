using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

// The engine commands the developer console's cheats post (H5_Game.exe adventure controller 006043a0: built, then run at
// once by 00b0f550 while the player's turn state, player vf 0x44, is 0 and the game is neither a network game nor the
// second mode — world vf 0x14 bytes +0x88 / +0x89). Each one is the exe's NWorld command class named in its summary.

/// <summary>CSetHeroCreatureCmd (vtable 00e0d808, execute 00426f60): hero army slot 0..6 set to no creature (00b4c220 → army vf 0x10).</summary>
public sealed record SetHeroCreatureCmd(int HeroId, int Slot) : AdvCommand;
/// <summary>
/// CHireCreaturesCmd (vtable 00e197d8, execute 004f4dd0) as add_army builds it (00602060): no source dwelling, the free
/// flag (+0x24) set, so no cost and no stock — the count goes to the hero's army when the creature fits (0045b240: a stack
/// of it or an empty slot), after the player's creature logger (vf 0x1c).
/// </summary>
public sealed record HireCreaturesFreeCmd(int HeroId, string Creature, int Count) : AdvCommand;
/// <summary>CTakeChestCmd (vtable 00e0d994, execute 00426c60): gold to the hero's owner (vf 0xdc), then the experience through hero +0x198.</summary>
public sealed record TakeChestCmd(int HeroId, int Gold, int Experience) : AdvCommand;
/// <summary>CGiveSkillCmd (vtable 00e0dea4, execute 00427960): hero vf 0x1c8 = 00b57ab0 with the skill (HERO_SKILL_* id).</summary>
public sealed record GiveSkillCmd(int HeroId, string Skill) : AdvCommand;
/// <summary>CSetHeroLuckMoraleCmd (vtable 00e0dcf4, execute 00427700): hero vf 0x2a8 = 00b51540 sets +0x40 / +0x44.</summary>
public sealed record SetHeroLuckMoraleCmd(int HeroId, int Luck, int Morale) : AdvCommand;
/// <summary>CClearPlayerMoneyCmd (vtable 00e0db20, execute 004273b0): player vf 0xdc with the empty purse (DAT_00ffe554).</summary>
public sealed record ClearPlayerMoneyCmd : AdvCommand;
/// <summary>CAddPlayerMoneyCmd (vtable 00e0dad8, execute 00427350): purse + amounts (009d0a60), negatives to 0 (009d0770), vf 0xdc.</summary>
public sealed record AddPlayerMoneyCmd(int[] Amounts) : AdvCommand;
/// <summary>CAddHeroSpellCmd (vtable 00e0e108, execute 00427bc0): spell ≠ 0 → hero vf 0xe8 = 00b54720 → 00b545a0(spell, 0, flag).</summary>
public sealed record AddHeroSpellCmd(int HeroId, string Spell, bool Flag) : AdvCommand;

public sealed partial class Adventure
{
    /// <summary>The hero of a cheat command: exists and is not deleted (the 0x80 flag the executes test).</summary>
    HeroState? CheatHero(int id) => S.Hero(id) is { Alive: true } h ? h : null;

    string? DoSetHeroCreature(SetHeroCreatureCmd c)
    {
        if (CheatHero(c.HeroId) is not { } h || c.Slot is < 0 or >= State.Army.Slots) return "no such hero or slot";
        h.Army[c.Slot] = null;
        Emit(new ArmyChanged(h.Id, -1));
        return null;
    }

    string? DoHireCreaturesFree(HireCreaturesFreeCmd c)
    {
        if (CheatHero(c.HeroId) is not { } h) return "no such hero";
        if (c.Count <= 0 || !Core.Creatures.ContainsKey(c.Creature)) return "no creatures";
        var trial = h.Army.Select(s => s == null ? null : new Stack(s.Creature, s.Count)).ToArray();
        if (!trial.TryAdd(c.Creature, c.Count)) return "no free army slot";
        LogCreaturesGained(c.Player, c.Count);
        h.Army.TryAdd(c.Creature, c.Count);
        Emit(new ArmyChanged(h.Id, -1));
        return null;
    }

    string? DoTakeChest(TakeChestCmd c)
    {
        // 00426c60: the hero's owner (vf 0) must exist; gold > 0 → owner purse + gold (vf 0xd8 / 0xdc); exp > 0 → +0x198.
        if (CheatHero(c.HeroId) is not { } h) return "no such hero";
        if (PlayerByIndex(h.Owner) is not { } owner) return null;
        if (c.Gold > 0) SetPurseLogged(owner, owner.Purse.R.Select((v, i) => i == Purse.Gold ? v + c.Gold : v).ToArray());
        if (c.Experience > 0) GainExperience(h, c.Experience, modifiersApplied: true);
        return null;
    }

    /// <summary>
    /// 00b57ab0: a perk whose basic skill the hero lacks (vf 0x174 = 0) is refused (the exe prints "CHEAT:Adding perk
    /// without basic skill. Teach … first", <see cref="PerkLacksBasicSkill"/>); a new entry is learned at mastery 1, a
    /// known skill goes up one mastery (at most 3), a known perk stays. No skill-slot limit is checked.
    /// </summary>
    string? DoGiveSkill(GiveSkillCmd c)
    {
        if (CheatHero(c.HeroId) is not { } h) return "no such hero";
        if (!Db.Perks.TryGetValue(c.Skill, out var p)) return "unknown skill";
        if (PerkLacksBasicSkill(h, c.Skill)) return "perk without basic skill";
        if (p.IsSkill) ScriptSetSkill(h, c.Skill, (Mastery)Math.Min(3, (int)h.MasteryOf(c.Skill) + 1));
        else ScriptLearnPerk(h, c.Skill);
        return null;
    }

    /// <summary>00b57ab0's refusal: a perk (skill record +0x48) whose basic skill (+0x5c) the hero has not learned.</summary>
    public bool PerkLacksBasicSkill(HeroState h, string skill) =>
        Db.Perks.TryGetValue(skill, out var p) && !p.IsSkill && h.MasteryOf(p.BasicSkill) == Mastery.None;

    string? DoSetHeroLuckMorale(SetHeroLuckMoraleCmd c)
    {
        if (CheatHero(c.HeroId) is not { } h) return "no such hero";
        int dl = c.Luck - h.ScriptLuck, dm = c.Morale - h.ScriptMorale;
        h.ScriptLuck = c.Luck;
        h.ScriptMorale = c.Morale;
        Emit(new HeroStatChanged(h.Id, "luck", dl));
        Emit(new HeroStatChanged(h.Id, "morale", dm));
        return null;
    }

    string? DoClearPlayerMoney(ClearPlayerMoneyCmd c)
    {
        if (PlayerByIndex(c.Player) is not { } p) return "no such player";
        SetPurseLogged(p, new int[7]);
        return null;
    }

    string? DoAddPlayerMoney(AddPlayerMoneyCmd c)
    {
        if (PlayerByIndex(c.Player) is not { } p || c.Amounts is not { Length: 7 }) return "no such player";
        SetPurseLogged(p, p.Purse.R.Select((v, i) => Math.Max(0, v + c.Amounts[i])).ToArray());
        return null;
    }

    string? DoAddHeroSpell(AddHeroSpellCmd c)
    {
        // The flag (00b545a0's third argument: a second b598b0 list) is not modelled — the script TeachHeroSpell path.
        if (CheatHero(c.HeroId) is not { } h || !Core.Spells.ContainsKey(c.Spell)) return "no such hero or spell";
        ScriptLearnSpell(h, c.Spell);
        return null;
    }

    /// <summary>Player vf 0xdc = 004fc3e0: the purse set (clamped at 0), the gain logged (<see cref="LogPurseChange"/>).</summary>
    void SetPurseLogged(PlayerState p, int[] next)
    {
        var d = new int[7];
        for (int i = 0; i < 7; i++) { next[i] = Math.Max(0, next[i]); d[i] = next[i] - p.Purse[i]; p.Purse[i] = next[i]; }
        LogPurseChange(p, d);
        Emit(new ResourcesChanged(p.Index, d, (int[])p.Purse.R.Clone()));
    }
}
