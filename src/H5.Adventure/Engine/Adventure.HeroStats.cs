using H5.Adventure.State;
using Towns = H5.Combat.Towns;
using H5.Core.Data;

namespace H5.Adventure.Engine;

/// <summary>
/// The hero's attribute getters as the exe's CHero interface (vtable 00e7e484) returns them. The hero screen
/// (006c3220 → 006be820 over the 00666b50 copy of the tooltip record: values +0xc8, bases +0xa8) and the adventure
/// tooltip (00b584f0 / 00b582c0) both show these against <see cref="HeroStatBases"/>.
/// Interface fields: +0x30..+0x3c base attack / defence / spell power / knowledge, +0x40 / +0x44 base luck / morale,
/// +0x48..+0x5c the worn artifacts' sums (00b53a50 adds the artifact record on put-on / take-off), +0x128 the owner
/// player (vf 0 = 00b5aca0), +0x228 the ghost-mode enchantment (NWorld::CGhostEnchanted, made by 0044f4c0 at the
/// hero set-up 00b56cd0 when its argument's vf 0xd4 holds; vf 0x38 / 0x3c / 0x40 sum its entries' vf 0x6c / 0x70 / 0x74,
/// subtracted by the getters) — ghost mode is not built, so it is absent here, +0x240 the Book of Power bonus (vf 0x31c = 00b5abf0; full +0x25c, set by 00b5a410).
/// </summary>
public sealed partial class Adventure
{
    static int WornSum(GameDatabase db, HeroState h, Func<ArtifactDef, int> f) =>
        h.Artifacts.Sum(a => db.Artifacts.TryGetValue(a, out var d) ? f(d) : 0);

    /// <summary>
    /// Player vf 0x150 (004fbf30) is true for the player's two tavern offers (+0x24); a hero with an owner that is not an
    /// offer gets the kingdom building terms (player vf 0x20 = 00500bf0, the record at player +0x198).
    /// </summary>
    static bool KingdomTerms(HeroState h) => h.Owner >= 0;

    /// <summary>Owned towns of the hero's player of <paramref name="type"/> with <paramref name="building"/> built.</summary>
    int OwnedWith(HeroState h, string type, string building) =>
        TownsOf(h.Owner).Count(t => t.Type == type && t.Level(building) > 0);

    // The record at player +0x198 (player vf 0x20 = 00500bf0) is written by the recount player vf 0x24 = 004fcc70: all of
    // it cleared, then per owned town (player vf 0xc4) +0 += town ability 0x1f (table 00f7c998: Dungeon TB_SPECIAL_6
    // level 1, the Hall of Intrigue), +4 += 0x1b, +0x10 += 0x10, +0x18 += 5, +0x24 += 0xb, +0x30 += 0x2c (Pile of
    // Skulls); a town with TB_GRAIL (vf 0x34(0xe) > 0) sets by its race (vf 0xd4, jump table 004fcee8) +8 = 1 (3 Haven),
    // +0xc = 1 (4 Sylvan), +0x14 = 1 (7 Necropolis), +0x2c = 1 (10 Stronghold) — flags, not counts. Ours derives the
    // same from the towns when read.

    /// <summary>Record flag: the hero's player owns a town of <paramref name="type"/> with the grail built (004fcc70).</summary>
    int GrailFlag(HeroState h, string type) => OwnedWith(h, type, "TB_GRAIL") > 0 ? 1 : 0;

    /// <summary>
    /// ARTIFACT_BOOK_OF_POWER (0x5e): 00b5a410 sets +0x240 on put-on to max(1, vf 0x174(3) = Learning mastery) when it
    /// is below 1, clears it on take-off; vf 0x31c returns it. Every Learning change takes the worn book off and puts it
    /// on again (00b54770 case 3 after a gain, 00b55d80 case 3 after a loss: 00ca6710(0x5e), 00b5a410(0) then (1)), and the
    /// book has one slot (SECONDARY), so the kept value always equals max(1, current Learning mastery).
    /// </summary>
    static int BookOfPower(HeroState h) =>
        h.Artifacts.Contains("ARTIFACT_BOOK_OF_POWER") ? Math.Max(1, (int)h.MasteryOf("HERO_SKILL_LEARNING")) : 0;

    /// <summary>
    /// vf 0x10 = 00b4cc50: base + worn (Edge of Balance swapped for evil races, <see cref="ArtifactDef.WornAttackDefence"/>); with an owner (not a tavern offer) and record +0x2c &gt; 0 (an owned Stronghold
    /// grail, the Tower of the Khan) + TownBuildingBonuses Stronghold_TowerOfHeroes_OffenceBonus (RPGStats +0x188) once;
    /// below 1 → 0.
    /// </summary>
    public int HeroAttack(HeroState h)
    {
        int v = h.Attack + WornSum(Core, h, a => a.WornAttackDefence(h.Town).Attack);
        v += GrailAttackTerm(h);
        v -= GhostCurse(h, 0x38);
        return v < 1 ? 0 : v;
    }

    /// <summary>vf 0x14 = 00b4ccc0: base + worn, below 1 → 0.</summary>
    public int HeroDefence(HeroState h)
    {
        int v = h.Defence + WornSum(Core, h, a => a.WornAttackDefence(h.Town).Defence) - GhostCurse(h, 0x38);
        return v < 1 ? 0 : v;
    }

    /// <summary>
    /// vf 0x18 = 00b4ccf0: base + worn + Book of Power; a Fortress hero (race vf 0x258 = 7) with two or more Dwarven
    /// pieces (vf 0x328(2)) adds max(1, ArtifactsSetsEffectsConsts Dwarven_2Dwarf_SpellpowerPercents (RPGStats +0x1170)
    /// · v / 100); below 2 → 1.
    /// </summary>
    public int HeroSpellPower(HeroState h)
    {
        int v = h.SpellPower + WornSum(Core, h, a => a.SpellPower) + BookOfPower(h);
        if (h.Town == Towns.Fortress && SetPieces(h, "ARTFSET_EFFECT_DWARVEN") > 1)
        {
            int b = (int)Core.Stats.Get("ArtifactsSetsEffectsConsts/Dwarven_2Dwarf_SpellpowerPercents", 10) * v / 100;
            v += b < 2 ? 1 : b;
        }
        v -= GhostCurse(h, 0x38);
        return v < 2 ? 1 : v;
    }

    /// <summary>
    /// vf 0x1c = 00b4cd80: base + worn + Book of Power; a Dungeon hero (race 6) with an owner (not a tavern offer) adds
    /// clamp(Dungeon_HallOfIntrigueKnowledgeBoost (RPGStats +0x14c), 0, 1000) × record +0 (the owned Halls of Intrigue,
    /// Dungeon TB_SPECIAL_6); below 2 → 1.
    /// </summary>
    public int HeroKnowledge(HeroState h)
    {
        int v = h.Knowledge + WornSum(Core, h, a => a.Knowledge) + BookOfPower(h);
        if (KingdomTerms(h) && h.Town == Towns.Dungeon)
            v += Math.Clamp((int)Core.Stats.Get("adventure/TownBuildingBonuses/Dungeon_HallOfIntrigueKnowledgeBoost", 1), 0, 1000)
                 * OwnedWith(h, Towns.Dungeon, "TB_SPECIAL_6");
        v -= GhostCurse(h, 0x38);
        return v < 2 ? 1 : v;
    }

    /// <summary>vf 0xc = 00b4cae0: base (+0x44) + worn + Leadership mastery (vf 0x174(4)) − 1 with Pariah (vf 0x174(0x53)).</summary>
    public int HeroMoraleStat(HeroState h)
    {
        int v = h.ScriptMorale + WornSum(Core, h, a => a.Morale) + Math.Max(0, (int)h.MasteryOf("HERO_SKILL_LEADERSHIP"));
        if (h.HasPerk("HERO_SKILL_PARIAH")) v -= 1;
        return v - GhostCurse(h, 0x3c);
    }

    /// <summary>
    /// vf 8 = 00b4ca10: base (+0x40) + worn + Luck mastery (vf 0x174(5)); with an owner (not a tavern offer)
    /// + clamp(Heaven_GrailLuckBoost (+0x130), 0, 5) × record +8 + clamp(Sylvian_GrailLuckBoost (+0x140), 0, 5) × record
    /// +0xc (flags: the player owns a Haven / Sylvan town with the grail, 004fcc70).
    /// </summary>
    public int HeroLuckStat(HeroState h)
    {
        int v = h.ScriptLuck + WornSum(Core, h, a => a.Luck) + Math.Max(0, (int)h.MasteryOf("HERO_SKILL_LUCK")) - GhostCurse(h, 0x40);
        return v + GrailLuckTerm(h);
    }

    /// <summary>The grail term of vf 0x10 = 00b4cc50: + Stronghold_TowerOfHeroes_OffenceBonus (RPGStats +0x188, unclamped) once
    /// when the hero has an owner and the player's record +0x2c flag is set (004fcc70).</summary>
    public int GrailAttackTerm(HeroState h) =>
        KingdomTerms(h) && GrailFlag(h, Towns.Stronghold) > 0
            ? (int)Core.Stats.Get("adventure/TownBuildingBonuses/Stronghold_TowerOfHeroes_OffenceBonus", 0) : 0;

    /// <summary>The grail terms of vf 8 = 00b4ca10: with an owner, clamp(+0x130, 0, 5) × record +8 (Haven) + clamp(+0x140, 0, 5)
    /// × record +0xc (Sylvan) — flags, so a second grail town of the same race adds nothing.</summary>
    public int GrailLuckTerm(HeroState h)
    {
        if (!KingdomTerms(h)) return 0;
        const string k = "adventure/TownBuildingBonuses/";
        return Math.Clamp((int)Core.Stats.Get(k + "Heaven_GrailLuckBoost", 0), 0, 5) * GrailFlag(h, Towns.Haven)
             + Math.Clamp((int)Core.Stats.Get(k + "Sylvian_GrailLuckBoost", 0), 0, 5) * GrailFlag(h, Towns.Sylvan);
    }

    /// <summary>vf 0x23c = 00b4c190: base attack / defence (below 0 → 0), spell power / knowledge (below 1 → 1), morale (+0x44), luck (+0x40).</summary>
    public static (int Attack, int Defence, int SpellPower, int Knowledge, int Morale, int Luck) HeroStatBases(HeroState h) =>
        (Math.Max(0, h.Attack), Math.Max(0, h.Defence), Math.Max(1, h.SpellPower), Math.Max(1, h.Knowledge), h.ScriptMorale, h.ScriptLuck);

    /// <summary>
    /// Ghost Mode curse: hero +0x228 (CGhostEnchanted, interface vtable 00e0fd94) is subtracted by every getter above —
    /// attack / defence / spell power / knowledge vf 0x38 = 0044d5e0 (Σ over the active enchanters +0x8 of ghost vf 0x6c =
    /// 00ca1580, max(1, Curse / 2)), before their clamps; morale vf 0x3c = 0044d620 (Σ 00ca15d0(m) = (Curse / 2 − m + 1) / 2)
    /// and luck vf 0x40 = 0044d670 (Σ 00ca15f0(m) = (Curse / 2 − m) / 2), m = hero vf 0x240 = 00b4c070 (<see cref="LowestPrimary"/>);
    /// C division (toward zero), so a term may be negative. The sums come from <see cref="GhostCurseHook"/> (H5.AdvNet GhostMode).
    /// </summary>
    int GhostCurse(HeroState h, int slot) => GhostCurseHook?.Invoke(h, slot, slot == 0x38 ? 0 : LowestPrimary(h)) ?? 0;

    /// <summary>(hero, vf slot 0x38 / 0x3c / 0x40, argument m) → the curse sum; null outside Ghost Mode.</summary>
    public Func<HeroState, int, int, int>? GhostCurseHook { get; set; }

    /// <summary>
    /// Ghost Mode possession of a neutral stack (map object, attacking player) → the Possess levels its creatures roll against
    /// at each activation (<see cref="H5.Combat.BattleState.GhostPossess"/>), or null; set by H5.AdvNet GhostMode.
    /// </summary>
    public Func<int, int, int[]?>? GhostPossessHook { get; set; }

    /// <summary>vf 0x240 = 00b4c070: the lowest of base + worn attack, defence (below 0 → 0), spell power, knowledge (below 1 → 1).</summary>
    public int LowestPrimary(HeroState h) => Math.Min(
        Math.Min(Math.Max(0, h.Attack + WornSum(Core, h, a => a.WornAttackDefence(h.Town).Attack)),
                 Math.Max(0, h.Defence + WornSum(Core, h, a => a.WornAttackDefence(h.Town).Defence))),
        Math.Min(Math.Max(1, h.SpellPower + WornSum(Core, h, a => a.SpellPower)), Math.Max(1, h.Knowledge + WornSum(Core, h, a => a.Knowledge))));

    int SetPieces(HeroState h, string set) => Core.ArtifactSets.GetValueOrDefault(set)?.Count(h.Artifacts.Contains) ?? 0;
}
