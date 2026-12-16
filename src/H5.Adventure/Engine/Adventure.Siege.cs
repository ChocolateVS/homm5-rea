using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;

namespace H5.Adventure.Engine;

// Town assaults: the SiegeSetup handed to the combat engine and the combat bonuses that
// town buildings and town specialisations give to the troops guarding (or assaulting) a
// town. TownBonuses is NOT traced in the exe (GAP, docs/rules/AUDIT_COMBAT.md "Town combat bonuses"): its values
// are DefaultStats `adventure/TownBuildingBonuses` and the stock building / specialisation texts.
public sealed partial class Adventure
{
    /// <summary>Stat modifiers for one battle side, split by what the engine applies them to.</summary>
    public sealed class TownCombatBonus
    {
        /// <summary>Applied to every creature of the side, hero or not (BattleState.SideBonuses).</summary>
        public int Attack, Defence, Morale, Luck;
        /// <summary>Applied to the side's hero only ("defending heroes").</summary>
        public int HeroSpellPower, HeroKnowledge, HeroDefence;
        /// <summary>SPELL_TOWN_BLAZING_ANVIL on the side's units: runes cast on them are free (SideBonus.BlazingAnvil).</summary>
        public bool BlazingAnvil;
        /// <summary>The Infernal Loom penalty included in <see cref="Luck"/> (SideBonus.InfernalLoom).</summary>
        public int InfernalLoom;
        /// <summary>The tavern's +1 included in <see cref="Morale"/> (SideBonus.Tavern).</summary>
        public int Tavern;
    }

    /// <summary>
    /// "Town level" maximum: the denominator of town vf 0x74 = 00cd21c0, the sum over the town's building records of
    /// their data maximum level (+0x18; the build check's already_build limit), i.e. every level the town type defines.
    /// </summary>
    public int TownMaxLevel(string townType) =>
        Db.Buildings.TryGetValue(townType, out var list) ? list.Count : 0;

    /// <summary>Fortification layout and siege modifiers of a town under attack.</summary>
    public SiegeSetup SiegeFor(TownState t)
    {
        var spec = SpecializationBonus(t);
        return new SiegeSetup
        {
            Town = t.Type,
            FortLevel = Math.Clamp(t.Level("TB_FORT"), 0, 3),
            // 00cd21c0: (built levels, +0x14) / (max levels, +0x18) over the same records — see SiegeState.TownLevelRatio.
            TownLevel = t.DevLevel,
            TownMaxLevel = TownMaxLevel(t.Type),
            Stoneworks = t.Type == Towns.Fortress && t.Level("TB_SPECIAL_4") > 0,
            WallsSpecialization = spec == "TOWN_BONUS_WALLS",
            TowersSpecialization = spec == "TOWN_BONUS_TOWERS",
            GuardPostDefenders = GuardPostCount(t),
            GuardPostCreature = GuardPostCreature(t),
        };
    }

    /// <summary>
    /// Fortress Guard Post (town ability 0x24, TB_SPECIAL_3) defender count, exe FUN_00cd0a30 (callers: the siege
    /// placement 00853f90 and the AI estimate 00bc3af0): none without the ability, without a BaseCreatureToPlace
    /// (RPGStats +0x178) or when that creature's record has <c>Upgrade</c> set (creature +0x90); else town vf 0x78
    /// (00cd2120: the sum of every building level, <see cref="TownState.DevLevel"/>) × CreaturesPerTownLevelPerMonth
    /// (+0x17c) × (day counter (world vf 0xa8, 0-based) / 28 + 1).
    /// </summary>
    public int GuardPostCount(TownState t)
    {
        if (t.Type != Towns.Fortress || t.Level("TB_SPECIAL_3") <= 0) return 0;
        const string k = "adventure/TownBuildingBonuses/Fortress_GuardPostStats/";
        string creature = Core.Stats.Str(k + "BaseCreatureToPlace", "CREATURE_DEFENDER");
        if (string.IsNullOrEmpty(creature) || !Core.Creatures.TryGetValue(creature, out var c) || c.Upgrade) return 0;   // c.Upgrade: <Upgrade> = record +0x90 (loader 00ad90c0)
        return t.DevLevel * (int)Core.Stats.Get(k + "CreaturesPerTownLevelPerMonth", 5) * ((S.Day - 1) / 28 + 1);
    }

    /// <summary>
    /// Fortress Guard Post creature, exe FUN_00cd0a30 (its out pair is what the siege placement 00853f90 places):
    /// BaseCreatureToPlace, or that creature's first <c>Upgrades</c> entry (record +0x104) when any of the town's dwelling
    /// creature lists holds it. Those lists are the town's pool list +0x148 (town interface +0xc vf 0 = 00cd8e30, ECX − 0x20c),
    /// filled by 00cd46c0 with the +0x9c / +0xa0 creatures of every built level of the dwelling (<see cref="DwellingCreature"/>).
    /// The per-town creature bans 00ccf130 applies (town +0x30c, +0x2e8 / +0x2f4) are not modelled.
    /// </summary>
    public string GuardPostCreature(TownState t)
    {
        string creature = Core.Stats.Str("adventure/TownBuildingBonuses/Fortress_GuardPostStats/BaseCreatureToPlace", "CREATURE_DEFENDER");
        if (!Core.Creatures.TryGetValue(creature, out var c) || c.Upgrades.Count == 0) return creature;
        string up = c.Upgrades[0];
        for (int tier = 1; tier <= 7; tier++)
            for (int v = 0; v < 3; v++)
                if (DwellingCreature(t, tier, v) == up) return up;
        return creature;
    }

    /// <summary>The TOWN_BONUS_* of the town's specialisation, or null.</summary>
    public string? SpecializationBonus(TownState t) => Db.TownSpecializationBonus(t.Specialization);

    /// <summary>
    /// Bonuses for the town's defenders and for the side assaulting it. Exe: the per-unit set-up 00c561a0 hands the defending
    /// town to 00c54880 for the units of the defending army (combat vf 0x84(0)) and to 00c54a80 for the others; both put
    /// SPELL_TOWN_* effects (types.xml SpellID 0x82..0x99, 0x121) on the unit for the whole battle (vf 0x260(id, 0x7ffffffd));
    /// 00c56400 → 00c55450 puts the hero ones on each side's combat hero. The effects are read by the unit getters
    /// (attack sum 0098a430, defence 00989790, luck 00989c40, morale 00989fd0) and the combat hero's (defence vf 0x19c =
    /// 00bbfe60, luck vf 0x1b4 = 00bbff00, spell power 00bc00e0..00bc01c2).
    /// </summary>
    public (TownCombatBonus Defenders, TownCombatBonus Assailants) TownBonuses(TownState t)
    {
        var d = new TownCombatBonus();
        var a = new TownCombatBonus();
        double V(string key, double def) => Core.Stats.Get($"adventure/TownBuildingBonuses/{key}", def);
        int Clamp1000(string key, double def) => Math.Clamp((int)V(key, def), 0, 1000);

        // Tavern: the deploy step's morale base (0045b7b0: + 1 with a tavern in the hero's town; 0045b7a0 without a hero:
        // the town's tavern level), so the stacks set up at the start only (AUDIT_COMBAT "Morale base").
        if (t.Level("TB_TAVERN") > 0) { d.Morale += 1; d.Tavern += 1; }
        switch (t.Type)
        {
            // Town ability 0xd (Preserve TB_SPECIAL_2 level 2, table 00f7c998): 00c549d4 → SPELL_TOWN_SPARKLING_FOUNTAIN 0x97
            // on each defending unit; 00989c40 adds RPGStats +0x13c (Sylvian_SparklingFountainDefenderLuckBonus) unclamped.
            case Towns.Sylvan when t.Level("TB_SPECIAL_2") >= 2:
                d.Luck += (int)V("Sylvian_SparklingFountainDefenderLuckBonus", 2); break;
            // Ability 5 (Inferno TB_SPECIAL_1): 00c54bed → 0x99 on each assailing unit (00989c40: − RPGStats +0x134,
            // unclamped) and 00c55621 on the assailing hero (00bbff00: − clamp(+0x134, −5, 5), the summoned stacks' base).
            case Towns.Inferno when t.Level("TB_SPECIAL_1") > 0:
                a.InfernalLoom = (int)V("Inferno_InfernalLoomEnemyLuckPenalty", 2); a.Luck -= a.InfernalLoom; break;
            // Ability 0x12 (Necropolis TB_SPECIAL_2): 00c54bc2 → 0x95 on each assailing unit that has morale (00c54820);
            // 00989fd0 subtracts clamp(RPGStats +0x144 Necropolis_UnholyTempleEnemyMoralePenalty, 0, 5).
            case Towns.Necropolis when t.Level("TB_SPECIAL_2") > 0:
                a.Morale -= Math.Clamp((int)V("Necropolis_UnholyTempleEnemyMoralePenalty", 2), 0, 5); break;
        }
        if (t.Level("TB_GRAIL") > 0)
            switch (t.Type)
            {
                // 00c55450 on the defending hero: Inferno (8) 0x98 DIETY_OF_FIRE / Dungeon (6) 0x96 DARK_GUARDIAN; the hero's
                // spell power adds clamp(RPGStats +0x138 / +0x150, 0, 1000) (00bc0129..00bc0154, 00bc0166..00bc018b).
                case Towns.Inferno: d.HeroSpellPower += Clamp1000("Inferno_GrailDefenderSpellpowerBonus", 10); break;
                case Towns.Dungeon: d.HeroSpellPower += Clamp1000("Dungeon_GrailDefenderSpellpowerBonus", 10); break;
                // Academy (5): no effect id; 00c55547..00c55592 fills a six-int stat record with clamp(RPGStats +0x148
                // Academy_GrailDefenderKnowledgeBonus, 0, 1000) in its knowledge slot (record +0xc) and hands it to the
                // combat hero's stats object (vf 0x74 = 00bc2b20) vf 0x38(record, 0); if that raised the maximum mana
                // (vf 0x238 before / after, 00c5571c..), the current mana goes up by the difference (vf 0x22c(vf 0x234 + d)).
                case Towns.Academy: d.HeroKnowledge += Clamp1000("Academy_GrailDefenderKnowledgeBonus", 10); break;
                case Towns.Fortress:
                    // Blazing Anvil 0x121: on each defending unit (00c54a26): defence + RPGStats +0x180 unclamped (00989790)
                    // and runes cast on it are free (00419ad0); on the defending hero (00c555eb): its defence (vf 0x19c =
                    // 00bbfe60) + clamp(+0x180, 0, 1000) — which the units' defence takes again — and spell power
                    // + clamp(+0x184, 0, 1000) (00bc019d).
                    d.HeroSpellPower += Clamp1000("Fortress_BlazingAnvil_DefenderSpellPowerBonus", 6);
                    d.HeroDefence += Clamp1000("Fortress_BlazingAnvil_DefenderDefenceBonus", 6);
                    d.Defence += (int)V("Fortress_BlazingAnvil_DefenderDefenceBonus", 6);
                    d.BlazingAnvil = true;
                    break;
            }
        ApplySpecialization(SpecializationBonus(t), d, a);
        return (d, a);
    }

    /// <summary>
    /// The town specialisation (town vf 0xdc, types.xml TownBonus) as 00c54880 (defending units) and 00c54a80 (assailing
    /// units) map it to SPELL_TOWN_* effects, and the getters' fixed values: attack (0098a430) 0x82 / 0x86 +1, 0x83 / 0x87 −1,
    /// 0x88 / 0x8c +2, 0x89 / 0x8d −2; defence (00989790) 0x84 / 0x86 +1, 0x85 / 0x87 −1, 0x8a / 0x8c +2, 0x8b / 0x8d −2;
    /// luck (00989c40) 0x8e +1, 0x8f −1, 0x92 +2; morale (00989fd0) 0x90 +1, 0x91 −1, 0x92 +2 (the morale ones only on units
    /// with morale, 00c54820, which ours' morale getter leaves at 0 anyway). The effect's power argument is not read.
    /// </summary>
    public static void ApplySpecialization(string? bonus, TownCombatBonus d, TownCombatBonus a)
    {
        switch (bonus)
        {
            case "TOWN_BONUS_PLUS_OFFENCE": d.Attack += 1; break;                                   // 10 → 0x82
            case "TOWN_BONUS_PLUS_DEFENCE": d.Defence += 1; break;                                  // 12 → 0x84
            case "TOWN_BONUS_PLUS_DEFENCE_OFFENCE": d.Attack += 1; d.Defence += 1; break;           // 14 → 0x86
            case "TOWN_BONUS_PLUS_OFFENCE_2": d.Attack += 2; break;                                 // 16 → 0x88
            case "TOWN_BONUS_PLUS_DEFENCE_2": d.Defence += 2; break;                                // 18 → 0x8a
            case "TOWN_BONUS_PLUS_DEFENCE_OFFENCE_2": d.Attack += 2; d.Defence += 2; break;         // 20 → 0x8c
            case "TOWN_BONUS_PLUS_MORALE": d.Morale += 1; break;                                    // 21 → 0x90
            case "TOWN_BONUS_PLUS_LUCK": d.Luck += 1; break;                                        // 23 → 0x8e
            case "TOWN_BONUS_ELVEN_CAPITAL": d.Luck += 2; d.Morale += 2; break;                     // 25 → 0x92
            case "TOWN_BONUS_MINUS_OFFENCE": a.Attack -= 1; break;                                  // 9 → 0x83
            case "TOWN_BONUS_MINUS_DEFENCE": a.Defence -= 1; break;                                 // 11 → 0x85
            case "TOWN_BONUS_MINUS_DEFENCE_OFFENCE": a.Attack -= 1; a.Defence -= 1; break;          // 13 → 0x87
            case "TOWN_BONUS_MINUS_OFFENCE_2": a.Attack -= 2; break;                                // 15 → 0x89
            case "TOWN_BONUS_MINUS_DEFENCE_2": a.Defence -= 2; break;                               // 17 → 0x8b
            case "TOWN_BONUS_MINUS_DEFENCE_OFFENCE_2": a.Attack -= 2; a.Defence -= 2; break;        // 19 → 0x8d
            case "TOWN_BONUS_MINUS_MORALE": a.Morale -= 1; break;                                   // 22 → 0x91
            case "TOWN_BONUS_MINUS_LUCK": a.Luck -= 1; break;                                       // 24 → 0x8f
        }
    }

    /// <summary>
    /// Kingdom-wide grail effects on a player's heroes in every battle: Haven (Elrath's Sentinel)
    /// and Sylvan grails +2 Luck (DefaultStats Heaven/Sylvian_GrailLuckBoost), Stronghold Tower of
    /// Heroes +4 Attack (Stronghold_TowerOfHeroes_OffenceBonus).
    /// </summary>
    public (int Attack, int Luck) GrailHeroBonus(int player)
    {
        int attack = 0, luck = 0;
        foreach (var t in S.Towns.Where(t => t.Owner == player && t.Level("TB_GRAIL") > 0))
            switch (t.Type)
            {
                case Towns.Haven: luck += (int)Core.Stats.Get("adventure/TownBuildingBonuses/Heaven_GrailLuckBoost", 2); break;
                case Towns.Sylvan: luck += (int)Core.Stats.Get("adventure/TownBuildingBonuses/Sylvian_GrailLuckBoost", 2); break;
                case Towns.Stronghold: attack += (int)Core.Stats.Get("adventure/TownBuildingBonuses/Stronghold_TowerOfHeroes_OffenceBonus", 4); break;
            }
        return (attack, luck);
    }

    static void AddSide(SideBonus s, TownCombatBonus b)
    {
        s.Attack += b.Attack; s.Defence += b.Defence; s.Morale += b.Morale; s.Luck += b.Luck; s.InfernalLoom += b.InfernalLoom; s.Tavern += b.Tavern; s.BlazingAnvil |= b.BlazingAnvil;
    }
}
