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
/// player (vf 0 = 00b5aca0), +0x228 a modifier object (full object +0x244: the constructor 00b58dc0 and 00b58950 clear
/// it, no other writer found), +0x240 the Book of Power bonus (vf 0x31c = 00b5abf0; full +0x25c, set by 00b5a410).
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
        S.Towns.Count(t => t.Owner == h.Owner && t.Type == type && t.Level(building) > 0);

    /// <summary>
    /// ARTIFACT_BOOK_OF_POWER (0x5e): 00b5a410 sets +0x240 on put-on to max(1, vf 0x174(3) = Learning mastery) when it
    /// is below 1, clears it on take-off; vf 0x31c returns it.
    /// </summary>
    static int BookOfPower(HeroState h) =>
        h.Artifacts.Contains("ARTIFACT_BOOK_OF_POWER") ? Math.Max(1, (int)h.MasteryOf("HERO_SKILL_LEARNING")) : 0;

    /// <summary>
    /// vf 0x10 = 00b4cc50: base + worn; with an owner (not a tavern offer) and record +0x2c &gt; 0 (an owned Stronghold
    /// grail, the Tower of the Khan) + TownBuildingBonuses Stronghold_TowerOfHeroes_OffenceBonus (RPGStats +0x188) once;
    /// below 1 → 0.
    /// </summary>
    public int HeroAttack(HeroState h)
    {
        int v = h.Attack + WornSum(Core, h, a => a.Attack);
        if (KingdomTerms(h) && OwnedWith(h, Towns.Stronghold, "TB_GRAIL") > 0)
            v += (int)Core.Stats.Get("adventure/TownBuildingBonuses/Stronghold_TowerOfHeroes_OffenceBonus", 4);
        return v < 1 ? 0 : v;
    }

    /// <summary>vf 0x14 = 00b4ccc0: base + worn, below 1 → 0.</summary>
    public int HeroDefence(HeroState h)
    {
        int v = h.Defence + WornSum(Core, h, a => a.Defence);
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
        return v < 2 ? 1 : v;
    }

    /// <summary>vf 0xc = 00b4cae0: base (+0x44) + worn + Leadership mastery (vf 0x174(4)) − 1 with Pariah (vf 0x174(0x53)).</summary>
    public int HeroMoraleStat(HeroState h)
    {
        int v = h.ScriptMorale + WornSum(Core, h, a => a.Morale) + Math.Max(0, (int)h.MasteryOf("HERO_SKILL_LEADERSHIP"));
        if (h.HasPerk("HERO_SKILL_PARIAH")) v -= 1;
        return v;
    }

    /// <summary>
    /// vf 8 = 00b4ca10: base (+0x40) + worn + Luck mastery (vf 0x174(5)); with an owner (not a tavern offer)
    /// + clamp(Heaven_GrailLuckBoost (+0x130), 0, 5) × record +8 + clamp(Sylvian_GrailLuckBoost (+0x140), 0, 5) × record
    /// +0xc (the owned Haven / Sylvan grails).
    /// </summary>
    public int HeroLuckStat(HeroState h)
    {
        int v = h.ScriptLuck + WornSum(Core, h, a => a.Luck) + Math.Max(0, (int)h.MasteryOf("HERO_SKILL_LUCK"));
        if (KingdomTerms(h))
        {
            const string k = "adventure/TownBuildingBonuses/";
            v += Math.Clamp((int)Core.Stats.Get(k + "Heaven_GrailLuckBoost", 2), 0, 5) * OwnedWith(h, Towns.Haven, "TB_GRAIL");
            v += Math.Clamp((int)Core.Stats.Get(k + "Sylvian_GrailLuckBoost", 2), 0, 5) * OwnedWith(h, Towns.Sylvan, "TB_GRAIL");
        }
        return v;
    }

    /// <summary>vf 0x23c = 00b4c190: base attack / defence (below 0 → 0), spell power / knowledge (below 1 → 1), morale (+0x44), luck (+0x40).</summary>
    public static (int Attack, int Defence, int SpellPower, int Knowledge, int Morale, int Luck) HeroStatBases(HeroState h) =>
        (Math.Max(0, h.Attack), Math.Max(0, h.Defence), Math.Max(1, h.SpellPower), Math.Max(1, h.Knowledge), h.ScriptMorale, h.ScriptLuck);

    int SetPieces(HeroState h, string set) => Core.ArtifactSets.GetValueOrDefault(set)?.Count(h.Artifacts.Contains) ?? 0;
}
