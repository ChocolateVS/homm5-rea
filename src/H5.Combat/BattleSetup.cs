using H5.Core.Data;

namespace H5.Combat;

/// <summary>Everything needed to start a battle for one side.</summary>
public sealed class ArmySetup
{
    public HeroInstance? Hero;
    public List<ArmySlot> Army = new();
    /// <summary>
    /// The army owner's saved tactics arrangements (army owner vf 0x1c), given only when the restore may apply: the
    /// army's player is not a computer (004db990). Null = none.
    /// </summary>
    public List<ArmyPlacement>? Placements;
    /// <summary>The army has a town (army vf 0x14 ≠ 0), the third part of the arrangement key.</summary>
    public bool Town;
    public static ArmySetup FromHero(HeroInstance h) => new() { Hero = h, Army = h.Army.ToList() };
}

public static class BattleSetup
{
    /// <summary>
    /// Creates a battle between two armies. Side 0 is the attacker (left edge), side 1 the defender.
    /// Obstacles are generated from the DefaultStats obstacle rules unless provided.
    /// <paramref name="humanSides"/>: which sides belong to a human player; with any, each army's placement is redone with its
    /// autoplacement strategy flags (<see cref="ExeAutoPlacement.Strategy"/>, side 0 then side 1, each evaluated with both
    /// armies on the field as placed so far).
    /// </summary>
    public static BattleState Create(GameDatabase db, ArmySetup attacker, ArmySetup defender, ulong seed,
        IEnumerable<Cell>? obstacles = null, bool skipTactics = false, string? arena = null, SiegeSetup? siege = null,
        string? week = null, bool[]? humanSides = null, ArenaGround? ground = null)
    {
        var s = new BattleState { Rng = new Rng(seed), Week = week ?? MoonWeek.Nothing };
        var sides = new[] { attacker, defender };
        for (int side = 0; side < 2; side++)
            s.Heroes[side] = MakeHero(db, sides[side].Hero, side);

        if (obstacles != null)
        {
            s.Arena = arena;
            s.Obstacles = obstacles.ToList();
        }
        else
        {
            // An adventure battle draws from its ground type's table entry (every entry the table names is in db.Arenas, the
            // Orkish_Medium* scenes of entries 8 / 9 under GameMechanics/CombatArenaTypes included).
            s.Arena = arena ?? (ground is { } g ? TableArena(db, s.Rng, g) is { } ta && db.Arenas.ContainsKey(ta) ? ta : null : PickArena(db, s.Rng));
            var group = s.Arena != null && db.Arenas.TryGetValue(s.Arena, out var def) ? def.Obstacles : null;
            s.ObstaclePlacements = ObstacleGenerator.Generate(db, s.Rng, group, s.Width, s.Height);
            s.Obstacles = s.ObstaclePlacements.SelectMany(p => p.Cells).Distinct().ToList();
        }

        if (s.Arena != null && TerrainOfArena(db, s.Arena) is int terrain) s.Terrain = terrain;
        if (ground is { } gt) s.GroundType = gt.GroundType;
        if (siege != null) SiegeBuilder.Prepare(db, s, siege);
        s.CellHeights = CellHeightsOf(db, s);

        // Tactics: a third deployment column, cancelled if both heroes have it (exe 004d8c10).
        (s.DeployColumns0, s.DeployColumns1) = TacticsColumns(s.Heroes[0], s.Heroes[1]);

        var placedSlots = new List<ArmySlot>[2];
        var placedUnits = new List<Unit>[2];
        for (int side = 0; side < 2; side++)
        {
            var h = s.Heroes[side];
            var slots = sides[side].Army.Where(a => a.Count > 0 && db.Creatures.ContainsKey(a.Creature)).Take(7).ToList();
            placedSlots[side] = slots;
            placedUnits[side] = new List<Unit>();
            // Auto placement per the exe (FUN_0085a190, ExeAutoPlacement); a stack it removes from the arena stays in reserve.
            var placed = ExeAutoPlacement.Place(db, s, side, slots);
            for (int i = 0; i < slots.Count; i++)
            {
                var u = AddCreature(db, s, side, slots[i].Creature, slots[i].Count, placed[i] ?? new Cell(-1, -1), summoned: false,
                    micro: slots[i].MicroArtifact);
                u.ArtifactEffects = slots[i].MicroArtifact is { Effects.Count: > 0 } m ? m.Effects.Count : slots[i].ArtifactEffects;
                if (placed[i] == null) u.Reserve = true;
                u.ArmyStackId = slots[i].StackId;
                placedUnits[side].Add(u);
            }
            if (h.Present && sides[side].Hero is { } hi)
            {
                if (hi.Ballista) AddWarMachine(db, s, side, "WAR_MACHINE_BALLISTA");
                if (hi.FirstAidTent) AddWarMachine(db, s, side, "WAR_MACHINE_FIRST_AID_TENT");
                if (hi.AmmoCart) AddWarMachine(db, s, side, "WAR_MACHINE_AMMO_CART");
                // Every hero owns a Catapult; it only takes part in sieges of fortified towns (p.306).
                if (side == 0 && s.Siege != null) AddWarMachine(db, s, side, "WAR_MACHINE_CATAPULT");
            }
        }
        if (humanSides is { } hs && hs.Any(x => x))
            for (int side = 0; side < 2; side++)
            {
                var flags = ExeAutoPlacement.Strategy(db, s, side, anyHuman: true);
                if (!flags.Any) continue;
                var cells = ExeAutoPlacement.Place(db, s, side, placedSlots[side], flags: flags);
                for (int i = 0; i < cells.Count; i++)
                {
                    var u = placedUnits[side][i];
                    u.Pos = u.StartPos = cells[i] ?? new Cell(-1, -1);
                    u.Reserve = cells[i] == null;
                }
            }
        // The saved arrangement (combat loader tail 00853dd0: each army's vf 0x40 = 004db990, then vf 0x44 = 004d95b0
        // with its result): the stacks the owner's CArmyPlacement knows stand where they stood, the others are placed
        // around them (0085a040). Skipped for a simulated combat (combat vf 0x108).
        if (!skipTactics)
            for (int side = 0; side < 2; side++)
                if (sides[side].Placements is { } saved && TacticsArrangement.Restore(db, s, side, placedSlots[side], saved, sides[side].Town) is { } restored)
                {
                    var machines = s.Units.Where(u => u.Side == side && u.Alive && (u.IsWarMachine || u.IsObject)).SelectMany(u => u.Cells());
                    var flags = ExeAutoPlacement.Strategy(db, s, side, anyHuman: true);
                    var cells = ExeAutoPlacement.Place(db, s, side, placedSlots[side], machines, flags, restored);
                    for (int i = 0; i < cells.Count; i++)
                    {
                        var u = placedUnits[side][i];
                        u.Pos = u.StartPos = cells[i] ?? new Cell(-1, -1);
                        u.Reserve = cells[i] == null;
                    }
                }
        if (siege != null) SiegeBuilder.AddGuardPost(db, s, siege, (u, c) => NearestFreeCell(s, u.Size, c));
        if (skipTactics) s.TacticsDone = new[] { true, true };
        return s;
    }

    static Cell? NearestFreeCell(BattleState s, int size, Cell around)
    {
        var taken = new HashSet<Cell>(s.Obstacles);
        foreach (var u in s.Units) if (u.Alive && u.Kind == UnitKind.Creature) foreach (var c in u.Cells()) taken.Add(c);
        Cell? best = null; int bestD = int.MaxValue;
        for (int x = 0; x <= s.Width - size; x++)
        for (int y = 0; y <= s.Height - size; y++)
        {
            var p = new Cell(x, y);
            if (!Fits(s, taken, p, size)) continue;
            int d = Battle.Octile(p, around);
            if (d < bestD) { bestD = d; best = p; }
        }
        return best;
    }

    /// <summary>
    /// A duel. Duels are fought on Maps/DuelMode/PresetMap, which is all grass, so the arena is drawn
    /// from the grass entry of the original arena table (average size: Grass_Big_01, Grass_Big_02,
    /// Grass_Small_03) with the battle's RNG.
    /// </summary>
    /// <summary>
    /// Deployment columns per side (exe FUN_004d8c10): a side qualifies with Tactics unless the ENEMY hero is a
    /// Flagbearer of Darkness; only when exactly one side qualifies does it get the third column.
    /// </summary>
    internal static (int Side0, int Side1) TacticsColumns(HeroState h0, HeroState h1)
    {
        bool t0 = h0.HasPerk(Sk.Tactics) && h1.Specialization != "HERO_SPEC_FLAGBEARER_OF_DARKNESS";
        bool t1 = h1.HasPerk(Sk.Tactics) && h0.Specialization != "HERO_SPEC_FLAGBEARER_OF_DARKNESS";
        return (t0 && !t1 ? 3 : 2, t1 && !t0 ? 3 : 2);
    }

    /// <summary>
    /// A duel between the raw preset records: only the record's own spells, no artifact book entries or artifact objects.
    /// The game builds duel heroes with H5.Adventure's <c>Adventure.DuelHeroes</c> (the map-hero creation 009aacb0) and
    /// the overload taking the heroes; this one is kept for engine tests.
    /// </summary>
    /// <summary>
    /// The cell point table of the scene a battle plays on: the siege scene of the town (TownCombatDef) when the battle
    /// has fortifications, else the arena scene; null when there is none or the field is not the size the table is for.
    /// </summary>
    public static ArenaCellHeights? CellHeightsOf(GameDatabase db, BattleState s)
    {
        var t = s.Siege != null ? (db.SiegeLayout(s.Siege.Town, s.Siege.Arena) is { } town ? town.Heights : null)
            : s.Arena != null && db.Arenas.TryGetValue(s.Arena, out var arena) ? arena.Heights : null;
        return t != null && t.Width == s.Width + 4 && t.Height == s.Height + 2 ? t : null;
    }

    public static BattleState CreateDuel(GameDatabase db, int presetA, int presetB, ulong seed, bool skipTactics = false, string? arena = null) =>
        CreateDuel(db, db.DuelPresets[presetA].Hero, db.DuelPresets[presetB].Hero, seed, skipTactics, arena);

    public static BattleState CreateDuel(GameDatabase db, HeroInstance heroA, HeroInstance heroB, ulong seed, bool skipTactics = false, string? arena = null)
    {
        if (arena == null)
        {
            // Drawn from a seed-derived RNG so the battle's own RNG stream is unaffected by the choice.
            var pick = new Rng(seed ^ 0x9E3779B97F4A7C15UL);
            arena = PickArena(db, pick, CombatArenaTable.TerrainGrass);
        }
        return Create(db, ArmySetup.FromHero(heroA), ArmySetup.FromHero(heroB), seed,
            skipTactics: skipTactics, arena: arena);
    }

    /// <summary>
    /// An arena for a battle on the given terrain type (CombatArenaTable.Terrain*), from the original
    /// terrain/size table; falls back to any open arena when the table has none for that terrain.
    /// </summary>
    public static string? PickArena(GameDatabase db, Rng rng, int terrain,
        CombatArenaTable.Size size = CombatArenaTable.Size.Average, CombatArenaTable.Kind kind = CombatArenaTable.Kind.New)
    {
        var list = db.ArenaTable.ForBattle(terrain, size, kind).Where(db.Arenas.ContainsKey).ToList();
        return list.Count == 0 ? PickArena(db, rng) : list[rng.Next(list.Count)];
    }

    /// <summary>
    /// The arena pick of the battle loaders' 008547a0 when no arena is given: the battle's ground type (combat +0xb8, vf
    /// 0x60) picks the terrain entry of NDb::SCombatArenaTypes — 0..9 as they are, 0xb → 6, 0xc → 7, 0xd → 8, 0xe → 9,
    /// anything else → 1 — and the battle size (vf 0x40) its block: 1 small, 2 large, otherwise average. The adventure
    /// loaders take the size from 00854200, which gives 4 (average) whenever the console variable
    /// combat_force_average_arena is set — profiles/autoexec_a2.cfg sets it to 1 in both installs — so the average block
    /// is used. Its waterArenas (water kind 1, combat +0x130, vf 0x134) or deepWaterArenas (kind 2) list replaces
    /// newArenas when it has a non-null entry; then 00856a80 draws the battle RNG's vf 0x10(n) over the n non-null
    /// entries (only for n &gt; 1). With none, the block's OldArena (empty in the data) is taken: null here.
    /// </summary>
    public static string? TableArena(GameDatabase db, Rng rng, ArenaGround ground)
    {
        int t = ground.GroundType switch { >= 0 and <= 9 => ground.GroundType, 0xb => 6, 0xc => 7, 0xd => 8, 0xe => 9, _ => 1 };
        var kind = ground.WaterKind switch { 1 => CombatArenaTable.Kind.Water, 2 => CombatArenaTable.Kind.DeepWater, _ => CombatArenaTable.Kind.New };
        var list = db.ArenaTable.Arenas(t, CombatArenaTable.Size.Average, kind);
        if (kind != CombatArenaTable.Kind.New && list.Count == 0) list = db.ArenaTable.Arenas(t, CombatArenaTable.Size.Average);
        return list.Count == 0 ? null : list[rng.Next(list.Count)];
    }

    /// <summary>The terrain type whose arena lists contain the given arena, if any.</summary>
    public static int? TerrainOfArena(GameDatabase db, string arena)
    {
        for (int terrain = 0; terrain < db.ArenaTable.TerrainCount; terrain++)
            foreach (var size in new[] { CombatArenaTable.Size.Small, CombatArenaTable.Size.Average, CombatArenaTable.Size.Large })
            foreach (var kind in new[] { CombatArenaTable.Kind.New, CombatArenaTable.Kind.Water, CombatArenaTable.Kind.DeepWater })
                if (db.ArenaTable.Arenas(terrain, size, kind).Contains(arena)) return terrain;
        return null;
    }

    /// <summary>A random open-field arena (one whose obstacles are placed randomly), chosen with the battle's RNG.</summary>
    public static string? PickArena(GameDatabase db, Rng rng)
    {
        var open = db.Arenas.Values.Where(a => a.Obstacles is { FixedObstacles: false, Obstacles.Count: > 0 })
            .Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        return open.Count == 0 ? null : open[rng.Next(open.Count)];
    }

    internal static HeroState MakeHero(GameDatabase db, HeroInstance? hi, int side)
    {
        var h = new HeroState { Side = side };
        if (hi == null) return h;
        h.Present = true;
        h.HeroId = hi.Shared?.Id ?? "";
        h.Name = hi.Shared?.Name is { Length: > 0 } n ? n : hi.DisplayName;
        h.Class = hi.Class;
        h.Town = hi.Town;
        h.Specialization = hi.Shared?.Specialization ?? "";
        h.Level = Math.Max(1, hi.Level);
        h.Attack = hi.Attack; h.Defence = hi.Defence; h.SpellPower = hi.SpellPower; h.Knowledge = hi.Knowledge;
        h.Skills = hi.Skills.Where(sk => sk.SkillId != "HERO_SKILL_NONE").ToList();
        h.Perks = hi.Perks.ToList();
        h.Spells = hi.Spells.ToList();
        h.Wands = hi.Wands.Select(w => new SpellCharge { Spell = w.Spell, Charges = w.Charges }).ToList();
        h.Book = hi.Book?.Select(e => new BookEntry { Spell = e.Spell, Artifact = e.Artifact, Sources = e.Sources.ToList() }).ToList();
        h.Artifacts = hi.Artifacts.ToList();
        SkillAuditH.ApplyPendantOfMastery(h);
        h.FavoriteEnemies = hi.FavoriteEnemies.ToList();
        foreach (var aid in hi.Artifacts)
            if (db.Artifacts.TryGetValue(aid, out var a))
            {
                var (atk, def) = a.WornAttackDefence(hi.Town);
                h.Attack += atk; h.Defence += def; h.SpellPower += a.SpellPower; h.Knowledge += a.Knowledge;
                h.Morale += a.Morale; h.Luck += a.Luck;
            }
        // Artifact sets (DefaultStats ArtifactSets / ArtifactsSetsEffectsConsts, set descriptions).
        foreach (var (set, members) in db.ArtifactSets)
        {
            int pieces = members.Count(hi.Artifacts.Contains);
            if (pieces > 0) h.SetPieces[set] = pieces;
        }
        int all = 0;
        int dragon = Specials.Pieces(h, Specials.Dragonish);
        if (dragon >= 2) all += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Dragonish_2_AllStats", 1);
        if (dragon >= 6) all += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Dragonish_6_AllStats", 3);
        if (Specials.Pieces(h, Specials.Runic) >= 2) all += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Runic_2_AllStats", 1);
        h.Attack += all; h.Defence += all; h.SpellPower += all; h.Knowledge += all;
        if (Specials.Pieces(h, Specials.Demonic) >= 2) h.Attack += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Demonic_2_Attack", 5);
        if (hi.Shared != null) h.SpecFamily = Specials.FamilyFromDescription(db, hi.Shared.SpecializationDescription);
        // Leadership and Luck masteries (exe 00b4cae0 morale, 00b4ca10 luck).
        h.Morale += (int)h.SkillLevel(Sk.Leadership);
        h.Luck += (int)h.SkillLevel(Sk.Luck);
        if (h.HasPerk(Sk.FallenKnight)) h.Morale -= 1;
        h.Attack = Math.Max(0, h.Attack); h.Defence = Math.Max(0, h.Defence);
        h.SpellPower = Math.Max(0, h.SpellPower); h.Knowledge = Math.Max(0, h.Knowledge);
        double manaPerKnowledge = db.Stats.Get("adventure/HeroManaPerKnowledge", 10);
        double intel = h.HasPerk(Sk.Intelligence) || h.HasPerk(Sk.BarbIntelligence) ? db.Stats.Get("adventure/HeroSkills/Intelligence_ManaPointsBonus", 1.5) : 1;
        h.MaxMana = h.Mana = (int)(h.Knowledge * manaPerKnowledge * intel);
        // The hero fights with his current spell points (the exe's combat hero is the adventure CHero: the cast
        // FUN_00bbf610 subtracts from the hero's own mana field).
        if (hi.Mana >= 0) h.Mana = hi.Mana;
        h.BattleBonus = hi.BattleBonus.ToArray();
        return h;
    }

    /// <summary>
    /// A context for the exe's army stat getters outside a battle (004bc470 hit points, 004bbfb0 / 004bc020 min / max
    /// damage, 004bb170 / 004bb2a0 attack / defence, 004bc190 initiative): side 0 carries <paramref name="hero"/> (or none),
    /// as the adventure army value 004e9b90 calls them. Read a stack's values with <see cref="GetterStack"/>.
    /// </summary>
    public static BattleState GetterContext(GameDatabase db, HeroInstance? hero, string? week)
    {
        var s = new BattleState { Week = week ?? MoonWeek.Nothing };
        s.Heroes[0] = MakeHero(db, hero, 0);
        s.Heroes[1] = MakeHero(db, null, 1);
        return s;
    }

    /// <summary>One creature of <paramref name="creatureId"/> with its artifact under the context's hero: the base values
    /// <see cref="AddCreature"/> gives it (the getters' results); the context keeps no unit.</summary>
    public static Unit GetterStack(GameDatabase db, BattleState ctx, string creatureId, MicroArtifact? micro)
    {
        var u = AddCreature(db, ctx, 0, creatureId, 1, default, false, micro);
        ctx.Units.Clear();
        return u;
    }

    public static Unit AddCreature(GameDatabase db, BattleState s, int side, string creatureId, int count, Cell pos, bool summoned,
        MicroArtifact? micro = null)
    {
        var c = db.Creature(creatureId);
        var h = s.Heroes[side];
        var u = new Unit
        {
            Id = s.NextId++, Side = side, Kind = UnitKind.Creature, CreatureId = c.Id, Name = c.Name, Town = c.Town,
            Tier = c.Tier, Level = c.Level, Upgraded = c.Upgrade,
            // Week of the month on the creature record's base values (exe 004bb2a0 defence, 004bbfb0/004bc020 damage,
            // 004bc470 hit points, 004bc190 initiative), before any hero bonus.
            BaseAttack = c.Attack, BaseDefence = MoonWeek.Defence(c.Defence, c.Town, s.Week),
            BaseMinDamage = MoonWeek.MightDamage(c.MinDamage, s.Week), BaseMaxDamage = MoonWeek.MightDamage(c.MaxDamage, s.Week),
            BaseHealth = MoonWeek.Health(c.Health, s.Week), BaseSpeed = c.Speed, BaseInitiative = SkillAuditH.CreatureInitiative(db, h, c, s.Week),
            MaxShots = c.Shots, Shots = c.Shots, Flying = c.Flying, Size = c.CombatSize, Power = c.Power, WeeklyGrowth = c.WeeklyGrowth,
            Abilities = c.Abilities.OrderBy(a => a, StringComparer.Ordinal).ToList(),
            Spells = c.KnownSpells.Select(k => new KnownSpell { Spell = k.Spell, Mastery = k.Mastery }).ToList(),
            Mana = c.SpellPoints, MaxMana = c.SpellPoints, Element1 = c.Element1, Element2 = c.Element2,
            Count = count, InitialCount = count, Pos = pos, StartPos = pos, Summoned = summoned, CopyFlag = summoned,
        };
        MicroArtifacts.ApplyToBase(u, micro);
        if (h.Present)
        {
            // Vitality: +2 HP per creature when the Toughness mastery is > 0 (exe 004bc470).
            if (h.HasPerk(Sk.Toughness)) u.BaseHealth += 2;
            // Ring of Life (artifact 21): +2 HP per equipped copy (exe FUN_004bc470: 2 x CountArtifact(21),
            // FUN_00ca6680 counts the hero's equipped artifacts of that id).
            u.BaseHealth += 2 * h.Artifacts.Count(a => a == "RING_OF_LIFE");
            // Battle Frenzy: +1 min and max damage (p.107).
            if (h.HasPerk(Sk.Frenzy)) { u.BaseMinDamage += 1; u.BaseMaxDamage += 1; }
            // Werewolf Claw Necklace (artifact 17): +1 min and max damage per necklace (exe 004bbfb0 / 004bc020).
            int claws = h.Artifacts.Count(a => a == "WEREWOLF_CLAW_NECKLACE");
            u.BaseMinDamage += claws; u.BaseMaxDamage += claws;
            // Nature's Wrath: Sylvan creatures +1 max damage (p.107).
            if (h.HasPerk(Sk.NaturesWrath) && u.Town == Towns.Sylvan) u.BaseMaxDamage += 1;
            // March of the Golems: golems +2 speed (p.122); its +2 initiative is part of SkillAuditH.CreatureInitiative.
            if (h.HasPerk(Sk.MarchOfGolems) && u.Has(Ab.Mechanical)) u.BaseSpeed += 2;
            // Creature specialisations: +1 Attack/Defense per two levels, starting on first level.
            if (h.SpecFamily.Contains(u.CreatureId)) { u.BaseAttack += (h.Level + 1) / 2; u.BaseDefence += (h.Level + 1) / 2; }
            // Specialisation-granted abilities (creature HasAbility override, exe FUN_008a34c0):
            // Griffon Commander gives basic Griffins (creature 7) Battle Dive; Elven Fury gives creatures
            // 45..50 (Blade Jugglers/War Dancers, Wood/Grand Elves, Druids/Druid Elders) Enraged.
            if (h.Specialization == "HERO_SPEC_GRIFFINS" && u.CreatureId == "CREATURE_GRIFFIN") GrantAbility(u, Ab.BattleDive);
            if (h.Specialization == "HERO_SPEC_ELVEN_FURY" && u.CreatureId is "CREATURE_BLADE_JUGGLER" or "CREATURE_WAR_DANCER"
                    or "CREATURE_WOOD_ELF" or "CREATURE_GRAND_ELF" or "CREATURE_DRUID" or "CREATURE_DRUID_ELDER")
                GrantAbility(u, Ab.Enraged);
            // Unicorn Horn Bow (artifact 4): every shooter in the army has No Range Penalty (FUN_008a34c0).
            if (h.Artifacts.Contains("UNICORN_HORN_BOW") && u.MaxShots > 0) GrantAbility(u, Ab.NoRangePenalty);
            // Creature HP specialisations (exe FUN_004bc470, keyed on the base creature): Wyvern Tamer
            // +((level−1)/LevelDivisor)·PerDividedLevel + Base for Wyverns; Defender +level/5 for Defenders.
            string hpBase = c.BaseCreature is { Length: > 0 } bc && bc != "CREATURE_UNKNOWN" ? bc : c.Id;
            if (h.Specialization == "HERO_SPEC_WYVERN_TAMER" && hpBase == "CREATURE_WYVERN")
            {
                const string w = "combat/HeroSpecializations/Barbarian/WyvernTamer_HealthBonus";
                int div = Math.Max(1, (int)db.Stats.Get(w + "/LevelDivisor", 1));
                u.BaseHealth += (h.Level - 1) / div * (int)db.Stats.Get(w + "/PerDividedLevel", 2) + (int)db.Stats.Get(w + "/Base", 1);
            }
            if (h.Specialization == "HERO_SPEC_DEFENDER" && hpBase == "CREATURE_DEFENDER") u.BaseHealth += h.Level / 5;
            if (Specials.Pieces(h, Specials.Ogres) >= 2)
            {
                u.BaseAttack += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Ogres_2_Creature_Attack", 3);
                u.BaseHealth += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Ogres_2_Creature_HitPoints", 2);
            }
            if (Specials.Pieces(h, Specials.Dragonish) >= 4 && u.Tier == (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Dragonish_4_Creature_Tier", 7))
            {
                u.BaseAttack += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Dragonish_4_Creature_Attack", 5);
                u.BaseDefence += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Dragonish_4_Creature_Defence", 5);
                u.BaseHealth += (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Dragonish_4_Creature_HitPoints", 20);
            }
            if (Specials.Pieces(h, Specials.Magis) >= 2) u.Mana = u.MaxMana = u.MaxMana * (int)db.Stats.Get("ArtifactsSetsEffectsConsts/Magis_2_Casters_SpellpowerMultiplier", 2);
            // Next-battle bonuses (hero vfunc 0x330): attack +[2] (getter 004bb170), defence +[3] (004bb2a0), speed +[6]
            // (004bc0b0), each getter clamped at 0; hit points (004bc470, last step) = (clamp(100 + [4], 0, 1000) · hp + 50) / 100.
            u.BaseAttack = Math.Max(0, u.BaseAttack + h.BattleBonus[2]);
            u.BaseDefence = Math.Max(0, u.BaseDefence + h.BattleBonus[3]);
            // Speed getter 004bc0b0 (with a hero): record speed + the micro artifact's (00c0a2c0) + 2 for March of the
            // Machines (perk 0x7d) on an ABILITY_MECHANICAL (9) creature + 1 for perk 0x8d HERO_SKILL_FAST_AND_FURIOUS + the worn
            // ARTIFACT_BOOTS_OF_SWIFTNESS (0x39) − the worn ARTIFACT_WISPERING_RING (0x41), each counted by 00ca6680
            // over the hero's vf 0x74 list, + the next-battle bonus [6]; the sum clamped at 0.
            int boots = h.Artifacts.Count(a => a == "ARTIFACT_BOOTS_OF_SWIFTNESS"), ring = h.Artifacts.Count(a => a == "ARTIFACT_WISPERING_RING");
            int fast = h.HasPerk(Sk.AuraOfSwiftness) ? 1 : 0;
            u.BaseSpeed = Math.Max(0, u.BaseSpeed + fast + h.BattleBonus[6] + boots - ring);
            int hpPercent = Math.Clamp(100 + h.BattleBonus[4], 0, 1000);
            u.BaseHealth = (hpPercent * u.BaseHealth + 50) / 100;
        }
        u.MaxHealthCache = u.BaseHealth;
        u.TopHealth = u.BaseHealth;
        u.RetaliationsLeft = u.Has(Ab.UnlimitedRetaliation) ? int.MaxValue : 1;
        s.Units.Add(u);
        return u;
    }

    static void GrantAbility(Unit u, string ability)
    {
        if (u.Abilities.Contains(ability)) return;
        u.Abilities.Add(ability);
        u.Abilities.Sort(StringComparer.Ordinal);
    }

    public static Unit AddWarMachine(GameDatabase db, BattleState s, int side, string machineId)
    {
        db.WarMachines.TryGetValue(machineId, out var wm);
        var h = s.Heroes[side];
        int m = (int)h.SkillLevel(Sk.WarMachines);
        double perSkill = db.Stats.Get("adventure/HeroSkills/WarMachines_HealthBonusPerSkillTrained", 100);
        double perkMult = db.Stats.Get("adventure/HeroSkills/WarMachines_PerkSpecificHealthMultiplier", 2);
        int hp = (wm?.Health ?? 100) + (int)(perSkill * m);
        string perk = machineId switch
        {
            "WAR_MACHINE_BALLISTA" => Sk.Ballista, "WAR_MACHINE_FIRST_AID_TENT" => Sk.FirstAid, _ => Sk.Catapult,
        };
        if (h.HasPerk(perk)) hp = (int)(hp * perkMult);
        int att = wm != null && wm.Offense.Length > 0 ? wm.Offense[Math.Min(m, wm.Offense.Length - 1)] : 0;
        if (machineId == "WAR_MACHINE_BALLISTA" && h.Specialization == "HERO_SPEC_WAR_MACHINES") att += h.Level;   // +1 Attack per level
        int def = wm != null && wm.Defense.Length > 0 ? wm.Defense[Math.Min(m, wm.Defense.Length - 1)] : 0;
        // exe 004bc710 / 004bc780: the integer factor of the War Machines mastery (hero vf 0x174(2); 004bb8c0 clamps the index to
        // the list, 0 without a hero), multiplied (IMUL, 004bc768) by hero vf 0x1c + vf 0x10 (Knowledge + Attack) for the
        // Ballista (machine id 1) only; other machines keep the bare factor. (The engine multiplied every machine.)
        int mult = h.Present && machineId == "WAR_MACHINE_BALLISTA" ? h.Attack + h.Knowledge : 1;
        int minD = wm != null && wm.MinDamageFactor.Length > 0 ? (int)wm.MinDamageFactor[Math.Min(m, wm.MinDamageFactor.Length - 1)] * mult : 0;
        int maxD = wm != null && wm.MaxDamageFactor.Length > 0 ? (int)wm.MaxDamageFactor[Math.Min(m, wm.MaxDamageFactor.Length - 1)] * mult : 0;
        minD = MoonWeek.MightDamage(minD, s.Week); maxD = MoonWeek.MightDamage(maxD, s.Week);   // exe 004bc710 / 004bc780
        double init = SkillAuditH.WarMachineInitiative(db, h, wm?.Initiative ?? 10);   // exe 00a75930 → 004bae60
        int size = Math.Max(1, wm?.CombatSize ?? 1);
        var (x, y) = WarMachineCell(s, side, machineId, size);
        var u = new Unit
        {
            Id = s.NextId++, Side = side, Kind = UnitKind.WarMachine, CreatureId = machineId,
            Name = machineId.Replace("WAR_MACHINE_", "").Replace('_', ' '), Town = Towns.Neutral, Tier = 1, Level = 1,
            BaseAttack = att, BaseDefence = def, BaseMinDamage = minD, BaseMaxDamage = maxD, BaseHealth = hp,
            BaseSpeed = 0, BaseInitiative = init, MaxShots = wm?.Shots ?? 0, Shots = wm?.Shots ?? 0, Size = size, Power = 1,
            Abilities = new List<string> { Ab.Mechanical },
            Count = 1, InitialCount = 1, Pos = new Cell(x, y), StartPos = new Cell(x, y),
        };
        u.MaxHealthCache = u.TopHealth = hp;
        u.RetaliationsLeft = 0;
        s.Units.Add(u);
        return u;
    }

    /// <summary>
    /// The exe's battlefield type (combat +0xa4, combat vf 0x40 = FUN_00af7e80; vf 0x44 = FUN_00af1450 gives its bordered
    /// size): 1 → 7×7 (11×9), 2 → 12×14 (16×16), 3 → 14×14 (18×16), 4 → 12×10 (16×12). Ours by the playable size.
    /// </summary>
    public static int ExeFieldType(BattleState s) => (s.Width, s.Height) switch { (7, 7) => 1, (12, 14) => 2, (14, 14) => 3, _ => 4 };

    /// <summary>
    /// War machine rows (exe table 00e8e010, FUN_00c55190): row index = position of the field type in {1, 4, 2, 3}
    /// (00e8e060), column = position of the machine type in {1 Ballista, 2 Catapult, 3 First Aid Tent, 4 Ammo Cart}
    /// (00e8e050). Exe (bordered) row of the machine's maximum corner.
    /// </summary>
    static readonly int[,] WarMachineRows = { { 3, 4, 5, 1 }, { 6, 5, 4, 2 }, { 5, 8, 11, 2 }, { 5, 8, 11, 2 } };

    /// <summary>
    /// A war machine's cell (lowest corner) — exe FUN_00c551f0 (called for each machine of the hero by the hero setup
    /// FUN_00c56b90): with the bordered field W×H of combat vf 0x44, x = 1 for the army set up with flag 1 (FUN_00853e70:
    /// the first army, ours the attacker, side 0) else W − 2; y from <see cref="WarMachineRows"/>. A machine of size 2
    /// (the WarMachines.xdb CombatSize, record +0x8c via FUN_004baf30; the unit's size vf 0x44 = FUN_00a757f0 reads it)
    /// also covers x − 1 (flag 1) or x + 1, and y − 1. The exe cell (x, y) is ours (x − 2, y − 1) (ExeAutoPlacement).
    /// So the machines stand in the two border columns behind their army, outside the playable grid.
    /// </summary>
    public static (int X, int Y) WarMachineCell(BattleState s, int side, string machineId, int size)
    {
        int type = machineId switch
        {
            "WAR_MACHINE_BALLISTA" => 0, "WAR_MACHINE_CATAPULT" => 1, "WAR_MACHINE_FIRST_AID_TENT" => 2, _ => 3,
        };
        int row = ExeFieldType(s) switch { 1 => 0, 4 => 1, 2 => 2, _ => 3 };
        int w = s.Width + 4;
        bool first = side == 0;
        int ex = first ? 1 : w - 2, ey = WarMachineRows[row, type];
        if (size == 2)
        {
            if (first) ex -= 1;
            ey -= 1;
        }
        return (ex - 2, ey - 1);
    }

    /// <summary>
    /// The hero's stand (exe FUN_00c56b90, before the war machines): the centre of exe cells (x, H − 2) and (x − 1, H − 3)
    /// with x = 1 for the flag-1 army (ours side 0) else W − 1 (W×H = combat vf 0x44's bordered field) — i.e. the 2×2
    /// border square at the far rows (high y) behind the army: ours x −2..−1 (side 0) or Width..Width+1, y Height−2..Height−1.
    /// Both armies' heroes are set up this way (FUN_00853e70 calls it for each army that has a hero). Returns the two cells
    /// whose world positions the exe averages.
    /// </summary>
    public static (Cell A, Cell B) HeroCells(BattleState s, int side)
    {
        int w = s.Width + 4, h = s.Height + 2;
        int ex = side == 0 ? 1 : w - 1;
        return (new Cell(ex - 2, h - 2 - 1), new Cell(ex - 1 - 2, h - 3 - 1));
    }

    /// <summary>
    /// Tactics "auto place creatures" (exe autoplace_army → FUN_00578510 re-runs the start placement FUN_0085a190):
    /// cells for the side's placeable stacks in unit order (null: removed from the arena), by the same rule as the battle
    /// start (ExeAutoPlacement); the side's war machines occupy their cells.
    /// </summary>
    public static List<(int UnitId, Cell? Cell)> AutoPlacement(GameDatabase db, BattleState s, int side)
    {
        var units = s.Units.Where(u => u.Side == side && u.Count > 0 && !u.Removed && !u.IsWarMachine && !u.IsObject).ToList();
        var machines = s.Units.Where(u => u.Side == side && u.Alive && (u.IsWarMachine || u.IsObject)).SelectMany(u => u.Cells());
        // Strategy flags: 00a30730 evaluates them when a side is human (ours: not AI-controlled), with the stacks where they stand.
        var flags = ExeAutoPlacement.Strategy(db, s, side, anyHuman: !s.AiControlled[0] || !s.AiControlled[1]);
        var cells = ExeAutoPlacement.Place(db, s, side, units.Select(u => new ArmySlot(u.CreatureId, u.Count)).ToList(), machines, flags);
        return units.Select((u, i) => (u.Id, cells[i])).ToList();
    }

    static bool Fits(BattleState s, HashSet<Cell> taken, Cell p, int size)
    {
        for (int dx = 0; dx < size; dx++)
        for (int dy = 0; dy < size; dy++)
        {
            var c = new Cell(p.X + dx, p.Y + dy);
            if (!s.InBounds(c) || taken.Contains(c)) return false;
        }
        return true;
    }

    /// <summary>
    /// Random obstacles following the DefaultStats "combat/Obstacles" limits. The original game takes obstacle
    /// shapes from the arena's ObstaclesGroup; until arenas are decoded, small = 1x1 and big = 2x2 blocks
    /// placed outside the FreeLines deployment columns.
    /// </summary>
    public static List<Cell> GenerateObstacles(GameDatabase db, BattleState s)
    {
        var rng = s.Rng;
        int free = (int)db.Stats.Get("combat/Obstacles/FreeLines", 2) + 1; // keep the Tactics column clear too
        int maxArea = (int)db.Stats.Get("combat/Obstacles/ObstaclesMaxArea", 21);
        int big = rng.Range((int)db.Stats.Get("combat/Obstacles/MinBigObstacles", 1), (int)db.Stats.Get("combat/Obstacles/MaxBigObstacles", 2));
        int small = rng.Range((int)db.Stats.Get("combat/Obstacles/MinSmallObstacles", 0), (int)db.Stats.Get("combat/Obstacles/MaxSmallObstacles", 6));
        var cells = new HashSet<Cell>();
        var list = new List<Cell>();
        void Try(int size)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                int x = rng.Range(free, s.Width - free - size);
                int y = rng.Range(0, s.Height - size);
                var block = new List<Cell>();
                for (int dx = 0; dx < size; dx++) for (int dy = 0; dy < size; dy++) block.Add(new Cell(x + dx, y + dy));
                // Keep obstacles apart so they never seal off a lane.
                if (block.Any(c => Cell.Neighbours8.Any(d => cells.Contains(c + d)) || cells.Contains(c))) continue;
                if (cells.Count + block.Count > maxArea) return;
                foreach (var c in block) { cells.Add(c); list.Add(c); }
                return;
            }
        }
        for (int i = 0; i < big; i++) Try(2);
        for (int i = 0; i < small; i++) Try(1);
        return list;
    }
}

/// <summary>What the adventure hands the combat for its arena pick (00433440 → 00432d30 → combat vf 0x2c): the ground
/// type of the battle tile (passability tile +0) and the water kind of the 7×7 tiles around it (00426790).</summary>
public readonly record struct ArenaGround(int GroundType, int WaterKind);
