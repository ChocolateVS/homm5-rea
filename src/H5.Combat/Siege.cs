using H5.Core.Numerics;
using H5.Core.Data;

namespace H5.Combat;

// Town sieges. Layouts, hit points and moats come from game data (H5.Core.Data.Siege); the rules below
// follow H5_Game.exe where it was located (addresses in docs/rules/EXE_FINDINGS.md, "Sieges"):
//   * field: 14x14 when the town has a Fort (internal grid 18x16 = field + 2-col / 1-row margins);
//   * buildings by fortification: Fort = walls + gate, Citadel = + moat + central tower, Castle = + side towers;
//   * catapult accuracy and miss retargeting (00b3b7d0 / 00b3b560), tower damage (00bfdfb0),
//     wall shooting penalty (00a5c5a0 → 00b3de90 / 00b3e920), Earthquake and Tremors (0097d7b0).

/// <summary>Town information for a siege battle, supplied by the adventure layer.</summary>
public sealed class SiegeSetup
{
    /// <summary>Town type (TOWN_HEAVEN, …) selecting the fortification layout and moat.</summary>
    public string Town = Towns.Haven;
    /// <summary>0 = no fortifications (plain 12x10 field), 1 = Fort, 2 = Citadel, 3 = Castle.</summary>
    public int FortLevel;
    /// <summary>Town level (buildings built) and its maximum, scaling tower and moat damage.</summary>
    public int TownLevel = 1, TownMaxLevel = 1;
    /// <summary>Fortress Stoneworks (town ability 0x25): health / 2 + health, after the walls specialisation (exe 00bfe590).</summary>
    public bool Stoneworks;
    /// <summary>Town specialisation TOWN_BONUS_WALLS (0x23): +50 hit points per structure, before Stoneworks (exe 00bfe590).</summary>
    public bool WallsSpecialization;
    /// <summary>Town towers specialisation (SPELL_TOWN_TOWERS): tower damage ×1.25 (exe 00bfdfb0).</summary>
    public bool TowersSpecialization;
    /// <summary>Fortress Guard Post: number of Defenders added to the garrison (5 × town level × month, p.308).</summary>
    public int GuardPostDefenders;
    /// <summary>Guard Post creature (exe FUN_00cd0a30: BaseCreatureToPlace or its first upgrade offered by the town); null = BaseCreatureToPlace.</summary>
    public string? GuardPostCreature;
    /// <summary>
    /// StartCombat's AdvMapTownCombat arena (an ambush, CCreateAmbushForHeroCmd → hero +0x31c list → 00b587b0 → loader
    /// 00854e10): its file path. With one, 00854540 gives the combat the record's ArenaDesc and builds EVERY item of its
    /// walls (+0x44) through 008543c0 at level 1 — no type filter, unlike a town's 00855080 — owned by the defender's army
    /// (no town: <see cref="Town"/> TOWN_NO_TYPE, no moat damage). Null for a town's siege.
    /// </summary>
    public string? Arena;
}

/// <summary>One fortification piece on the battlefield.</summary>
public sealed class SiegeBuilding
{
    public int Id;
    /// <summary>WALL, GATE, LEFT_TOWER, BIG_TOWER, RIGHT_TOWER or MOAT.</summary>
    public string Type = "";
    /// <summary>Index into <see cref="TownCombatDef.Buildings"/> (models, effects, sounds for the client).</summary>
    public int DefIndex;
    /// <summary>Model anchor in field coordinates (internal siege grid minus the margin; may lie outside the field).</summary>
    public Cell Anchor;
    public List<Cell> Blocked = new();
    public List<Cell> BlockedDestroyed = new();
    public int Health, MaxHealth;
    public bool Destroyed;
    /// <summary>Unit acting for a tower (shoots each turn), or -1.</summary>
    public int TowerUnit = -1;

    public bool IsTower => Type is "LEFT_TOWER" or "BIG_TOWER" or "RIGHT_TOWER";
    public bool IsSideTower => Type is "LEFT_TOWER" or "RIGHT_TOWER";
    /// <summary>Solid structures that block passage and shots (the moat is neither).</summary>
    public bool IsSolid => Type is "WALL" or "GATE" or "LEFT_TOWER" or "BIG_TOWER" or "RIGHT_TOWER";
    public IEnumerable<Cell> CurrentlyBlocked => Destroyed ? BlockedDestroyed : Blocked;
    /// <summary>
    /// The cell a catapult command names for this building: its first blocked tile, or its anchor for a building without
    /// tiles (FinalCombat's MAGIC_WALL: Pos (15,8), Size 1x1, empty blockedTiles). The exe aims at the building itself.
    /// </summary>
    public Cell AimCell => Blocked.Count > 0 ? Blocked[0] : Anchor;
    public bool IsAimedBy(Cell c) => Blocked.Count > 0 ? Blocked.Contains(c) : Anchor == c;
    /// <summary>
    /// Building vf 0x10 (00bfc9d0, +0xa0 interface vtable 00e8832c), the catapult's target test in 00b3b560: GATE (2) while
    /// not open (+0x14 == 0; ours has no open state), LEFT / RIGHT_TOWER (3 / 6) only with a living shooter (+0x2c: from
    /// the Castle, <see cref="SiegeBuilder.ShootsAt"/>), MOAT (5) never, every other type — WALL, BIG_TOWER, MAGIC_WALL — always.
    /// </summary>
    public bool IsCatapultTarget(BattleState s) => Type switch
    {
        "MOAT" => false,
        "LEFT_TOWER" or "RIGHT_TOWER" => s.Unit(TowerUnit) is { Alive: true },
        _ => true,
    };
}

/// <summary>Siege-specific battle state (null for field battles).</summary>
public sealed class SiegeState
{
    public string Town = "";
    /// <summary>The AdvMapTownCombat arena of an ambush (<see cref="SiegeSetup.Arena"/>), whose layout the buildings' DefIndex names; null = the town type's.</summary>
    public string? Arena;
    public int FortLevel;
    public double TownLevelRatio = 1;
    /// <summary>Offset from the engine's internal siege grid to field cells (field = internal − offset).</summary>
    public int OffsetX = 2, OffsetY = 1;
    public string? ArenaDesc;
    public string? Scenery;
    public List<SiegeBuilding> Buildings = new();
    public List<Cell> Moat = new();
    public int MoatDamage;
    /// <summary>A mine moat (Academy, Fortress): cells whose mine has gone off (inactive: 00c50ef0 / 00c52440).</summary>
    public List<Cell> SpentMines = new();
    /// <summary>A mine moat: the TownTypesInfo MoatMines entry of each <see cref="Moat"/> cell's mine (0085c7f0); empty in
    /// a moat without mines and in older saves (entry 0).</summary>
    public List<int> MineEntries = new();
    /// <summary>
    /// Per row, the column from which a cell is inside the town (exe FUN_00b3de90): the x of the first blocked tile on that
    /// row of the first building in list order that has one, the central tower and the moat left out; int.MaxValue for a
    /// row no building reaches.
    /// </summary>
    public int[] FortLine = Array.Empty<int>();
    public int NextBuildingId;

    public SiegeBuilding? Building(int id) => Buildings.Find(b => b.Id == id);
    public SiegeBuilding? BuildingAt(Cell c) => Buildings.Find(b => b.IsSolid && b.CurrentlyBlocked.Contains(c));
    public SiegeBuilding? Gate => Buildings.Find(b => b.Type == "GATE");
}

public static class SiegeBuilder
{
    /// <summary>
    /// Turns a battle state created on a field into a siege: resizes the field, places the fortifications
    /// of the town's layout for its fortification level, adds tower units and the attacker's catapult.
    /// Must run before the armies are placed.
    /// </summary>
    /// <summary>
    /// Town vf 0x74 = 00cd21c0, the factor of the tower and moat damage: over the town's building records, built = Σ level
    /// (+0x14), max = Σ data maximum (+0x18); min(built, max) / max as an FDIV of the two integers (chopped to 24 bits
    /// under the game's control word), 0.0 (DAT_00e0be10) when max ≤ 0.
    /// </summary>
    public static float TownLevelFactor(int built, int max) => max > 0 ? X87.Div(Math.Min(built, max), max) : 0f;

    public static void Prepare(GameDatabase db, BattleState s, SiegeSetup setup)
    {
        if (setup.FortLevel <= 0 || db.SiegeLayout(setup.Town, setup.Arena) is not { } layout) return;
        bool ambush = setup.Arena != null;
        var sg = new SiegeState
        {
            Town = setup.Town,
            Arena = setup.Arena,
            FortLevel = Math.Clamp(setup.FortLevel, 1, 3),
            TownLevelRatio = TownLevelFactor(setup.TownLevel, setup.TownMaxLevel),
            ArenaDesc = layout.ArenaDesc,
            Scenery = layout.Scenery,
        };
        s.Width = 14;
        s.Height = 14;
        s.Siege = sg;
        s.Arena = null;
        s.ObstaclePlacements.Clear();
        s.Obstacles.Clear();

        Cell F((int X, int Y) t) => new(t.X - sg.OffsetX, t.Y - sg.OffsetY);
        for (int i = 0; i < layout.Buildings.Count; i++)
        {
            var def = layout.Buildings[i];
            if (!ambush && !Present(def.Type, sg.FortLevel)) continue;
            if (def.Type == "MOAT")
            {
                sg.Moat = def.BlockedTiles.Select(F).Where(s.InBounds).Distinct().ToList();
                // exe FUN_0085b6d0: 0 for TOWN_NO_TYPE (owner vf 0x58 = 2), else trunc(TownTypesInfo <Moat><MoatMaxDamage>
                // (the record's +0xcc: Moat at obj +0xc8 per the loader FUN_00413e00, MaxDamage at +4 per FUN_00413b60) ·
                // the town's vf 0x74 factor) — FILD, FMUL, a plain FISTP that truncates under the game's chop control word
                // (the earlier "half to even" reading took Ghidra's ROUND literally); vf 0x74 is the factor the
                // tower damage FUN_00bfdfb0 uses (the engine's TownLevelRatio).
                if (db.Moats.TryGetValue(setup.Town, out var moat) && setup.Town != "TOWN_NO_TYPE")
                {
                    sg.MoatDamage = (int)X87.Mul(moat.MaxDamage, (float)sg.TownLevelRatio);
                    if (moat.Mines.Count > 0) sg.MineEntries = Battle.MineEntries(def.BlockedTiles.Select(F).ToList(), sg.Moat, moat.Mines.Count, s.Rng);
                }
                continue;
            }
            int hp = db.ArenaBuildingStats.TryGetValue(def.Type, out var st) ? st.HealthAt(sg.FortLevel) : 200;
            // exe FUN_00bfe590 (siege building constructor, caller 008543c0): data health (< 1 → 200), then the town
            // specialisation 0x23 (TOWN_BONUS_WALLS) +50, then Stoneworks (town ability 0x25) health = health / 2 + health.
            if (setup.WallsSpecialization) hp += 50;
            if (setup.Stoneworks) hp = hp / 2 + hp;
            var b = new SiegeBuilding
            {
                Id = sg.NextBuildingId++, Type = def.Type, DefIndex = i,
                Anchor = new Cell(def.PosX - sg.OffsetX, def.PosY - sg.OffsetY),
                Blocked = def.BlockedTiles.Select(F).Where(s.InBounds).Distinct().ToList(),
                BlockedDestroyed = def.BlockedTilesForDestroyed.Select(F).Where(s.InBounds).Distinct().ToList(),
                Health = hp, MaxHealth = hp,
            };
            sg.Buildings.Add(b);
        }

        // "Inside the town" (exe FUN_00b3de90): over the town's buildings in list order (combat vf 0x84(0) → vf 0x74), skipping
        // types 4 BIG_TOWER and 5 MOAT (vf 0 = the def's +0x74 ArenaBuildingType), the first one whose tile list (vf 0x18 =
        // FUN_00bfe210: the def's blockedTiles, whatever the building's state) has a tile on the row decides with that tile:
        // inside when tile.x <= x. No such building → outside.
        sg.FortLine = new int[s.Height];
        for (int y = 0; y < s.Height; y++)
        {
            sg.FortLine[y] = int.MaxValue;
            foreach (var b in sg.Buildings)
            {
                if (b.Type is "BIG_TOWER" or "MOAT") continue;
                var hit = layout.Buildings[b.DefIndex].BlockedTiles.Select(F).Where(c => c.Y == y).Take(1).ToList();
                if (hit.Count > 0) { sg.FortLine[y] = hit[0].X; break; }
            }
        }

        RebuildObstacles(s);

        // Towers shoot as autonomous defender actors (Initiative 10, like war machines), placed off the field.
        // exe FUN_00bfe590 (00bfe825..00bfe83d, arg 7 = the fort level from 00855080 → 008543c0): a LEFT_TOWER / RIGHT_TOWER
        // gets its shooter (+0xd0, and with it the shooter object +0xcc and the start ATB) only at level ≥ 3, the BIG_TOWER
        // always; vf 0x1e0 (00bfca30: +0xcc set and alive) is the "is shooter" test of the kind-4 shot command (00b3b330
        // case 3), so a side tower below the Castle stands as a building that never shoots.
        foreach (var b in sg.Buildings.Where(b => ShootsAt(b.Type, sg.FortLevel)))
        {
            // 00bfdfb0: 70 BIG_TOWER, 50 LEFT / RIGHT; SPELL_TOWN_TOWERS (vf 0x28(0x94)): FILD, FMUL double 1.25, FISTP under
            // chop; then the town's vf 0x74 factor FIMUL d, FISTP (chop); then 00bcdf10 (week of might: d + d/2).
            int baseDamage = b.Type == "BIG_TOWER" ? 70 : 50;
            if (setup.TowersSpecialization) baseDamage = (int)X87.Mul(baseDamage, 1.25f);
            int damage = MoonWeek.MightDamage((int)X87.Mul((float)sg.TownLevelRatio, baseDamage), s.Week);
            var u = new Unit
            {
                Id = s.NextId++, Side = 1, Kind = UnitKind.Obstacle, CreatureId = "SIEGE_" + b.Type,
                Name = b.Type switch { "BIG_TOWER" => "Central Tower", "LEFT_TOWER" => "Left Tower", _ => "Right Tower" },
                Town = setup.Town, Tier = 1, Level = 1, BaseHealth = b.MaxHealth, BaseInitiative = 10,
                BaseMinDamage = damage, BaseMaxDamage = damage, Size = 1, Count = 1, InitialCount = 1,
                Abilities = new List<string> { Ab.Mechanical },
                Pos = new Cell(-100 - b.Id, -100), StartPos = new Cell(-100 - b.Id, -100),
            };
            u.MaxHealthCache = u.TopHealth = b.MaxHealth;
            u.RetaliationsLeft = 0;
            s.Units.Add(u);
            b.TowerUnit = u.Id;
        }
    }

    /// <summary>Which tower types shoot at a fortification level: see <see cref="Prepare"/> (exe FUN_00bfe590, 00b3b330, 00bfca30).</summary>
    public static bool ShootsAt(string type, int fortLevel) => type switch
    {
        "BIG_TOWER" => fortLevel >= 2,
        "LEFT_TOWER" or "RIGHT_TOWER" => fortLevel >= 3,
        _ => false,
    };

    /// <summary>
    /// Which building types exist at a fortification level (exe FUN_00855080 from 008556a0, level = town vf 0x34(1) TB_FORT,
    /// called only when it is ≥ 1): MOAT (type 5, 008550f7) and BIG_TOWER (type 4, 00855117) need level ≥ 2; every other
    /// building of the town's list — walls, gate, LEFT_TOWER / RIGHT_TOWER, MAGIC_WALL — is built from level 1. Side towers
    /// shoot only from level 3 (<see cref="ShootsAt"/>). (The engine followed the fan manual's p.308 table: side towers only at level 3.)
    /// </summary>
    public static bool Present(string type, int fortLevel) => type switch
    {
        "MOAT" or "BIG_TOWER" => fortLevel >= 2,
        _ => fortLevel >= 1,
    };

    /// <summary>Static obstacles = solid buildings except the gate, whose passability depends on the mover.</summary>
    internal static void RebuildObstacles(BattleState s)
    {
        if (s.Siege == null) return;
        s.Obstacles = s.Siege.Buildings
            .Where(b => b.IsSolid && (b.Type != "GATE" || b.Destroyed))
            .SelectMany(b => b.CurrentlyBlocked).Distinct().ToList();
    }

    /// <summary>Places the Fortress Guard Post garrison (DefaultStats Fortress_GuardPostStats).</summary>
    public static void AddGuardPost(GameDatabase db, BattleState s, SiegeSetup setup, Func<Unit, Cell, Cell?> nearestFree)
    {
        if (setup.GuardPostDefenders <= 0 || setup.Town != Towns.Fortress) return;
        // exe 00853f90: nothing unless BaseCreatureToPlace is set and its record has no BaseCreature (+0x100); the creature
        // and count come from FUN_00cd0a30 (the adventure side's GuardPostCreature / GuardPostCount).
        string baseCreature = db.Stats.Str("adventure/TownBuildingBonuses/Fortress_GuardPostStats/BaseCreatureToPlace", "CREATURE_DEFENDER");
        if (!db.Creatures.TryGetValue(baseCreature, out var bc) || bc.BaseCreature is { Length: > 0 } and not "CREATURE_UNKNOWN") return;   // CREATURE_UNKNOWN = 0
        string creature = setup.GuardPostCreature ?? baseCreature;
        if (!db.Creatures.ContainsKey(creature)) return;
        string node = s.Siege != null ? "CellToPlaceWithFort" : "CellToPlaceNoFort";
        int ix = (int)db.Stats.Get($"adventure/TownBuildingBonuses/Fortress_GuardPostStats/{node}/x", s.Siege != null ? 12 : 8);
        int iy = (int)db.Stats.Get($"adventure/TownBuildingBonuses/Fortress_GuardPostStats/{node}/y", s.Siege != null ? 8 : 6);
        var want = new Cell(ix - 2, iy - 1);   // internal grid → field cell (2-column / 1-row margin)
        var probe = new Unit { Size = db.Creature(creature).CombatSize };
        var at = nearestFree(probe, want);
        if (at != null) BattleSetup.AddCreature(db, s, 1, creature, setup.GuardPostDefenders, at.Value, summoned: false).GuardPost = true;
    }
}

public sealed partial class Battle
{
    public SiegeState? Siege => S.Siege;

    internal static bool IsSiegeTower(Unit u) => u.Kind == UnitKind.Obstacle && u.CreatureId.StartsWith("SIEGE_", StringComparison.Ordinal);

    /// <summary>The intact gate blocks the attackers; the defenders pass through it (it opens for them).</summary>
    bool GateBlocks(Cell c, Unit mover) =>
        S.Siege?.Gate is { Destroyed: false } g && g.Blocked.Contains(c) && mover.Side == 0;

    /// <summary>
    /// Inside the town (exe FUN_00b3de90): a siege (combat vf 0x50) of a town with a fort (town vf 0x34(1) ≥ 1 — ours: no
    /// siege without one), a row strictly inside the arena (0 &lt; y &lt; height − 1 in the exe's grid, whose cells are the
    /// layout's raw tiles: our field is that grid less <see cref="SiegeState.OffsetY"/> = 1 margin row on each side, so
    /// every field row passes), and the cell at or beyond <see cref="SiegeState.FortLine"/> on its row. Was: strictly
    /// beyond the easternmost wall, gate or side-tower tile, rows without one taking the nearest row's line.
    /// </summary>
    public bool InsideTown(Cell c) =>
        S.Siege is { } sg && c.Y >= 0 && c.Y < sg.FortLine.Length && c.X >= sg.FortLine[c.Y];

    public bool InsideTown(Unit u) => u.Cells().Any(InsideTown);

    /// <summary>What a shot across the town wall adds to its arc's top, in world units (exe 00a6b710: float 00e3a3a8).</summary>
    public const float WallShotArc = 6f;

    /// <summary>
    /// Whether a unit's missile flies the higher arc over the town wall (exe 00a6b710, called by the missile flight
    /// 00a71810 for a plain shot record): in a siege (combat vf 0x50), the shooter not a town building (kind vf 0 ≠ 4:
    /// the arrow towers) and without ability 0x33 ABILITY_MAGIC_ATTACK, when the shooter's cell (vf 0x40) and the cell
    /// of the hit point (arena vf 0x70) are on different sides of the wall (00b3de90). The arc's Height then becomes
    /// (distance × Height + <see cref="WallShotArc"/>) / distance, the distance from the shooter's position to the hit point.
    /// </summary>
    public bool ShotArcsOverTheWall(Unit shooter, Unit target) =>
        S.Siege != null && !shooter.IsObject && !HasAbilityNow(shooter, Ab.MagicAttack)
        && InsideTown(ExePos(shooter)) != InsideTown(ExePos(target));

    /// <summary>Whether a shot from <paramref name="a"/> at <paramref name="t"/> is halved by the town walls.</summary>
    public bool WallsHalveShot(Unit a, Unit t) => ShotCrossesWalls(a, t);

    /// <summary>
    /// Shooting across intact town walls halves damage (exe 00a5c5a0): the shooter is outside, the target inside,
    /// and the line between them crosses an intact fortification (00b3e920 / 00b3e720).
    /// </summary>
    bool ShotCrossesWalls(Unit a, Unit t)
    {
        if (S.Siege is not { } sg || InsideTown(a) || !InsideTown(t)) return false;
        var solid = new HashSet<Cell>(sg.Buildings.Where(b => b.IsSolid && !b.Destroyed).SelectMany(b => b.Blocked));
        if (solid.Count == 0) return false;
        var (ax, ay) = a.Center; var (tx, ty) = t.Center;
        foreach (var c in Supercover(ax, ay, tx, ty))
            if (solid.Contains(c) && !a.Occupies(c) && !t.Occupies(c)) return true;
        return false;
    }

    /// <summary>Cells touched by the segment between two cell-centre points.</summary>
    static IEnumerable<Cell> Supercover(double x0, double y0, double x1, double y1)
    {
        int steps = (int)Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) * 4) + 1;
        var seen = new HashSet<Cell>();
        for (int i = 0; i <= steps; i++)
        {
            double f = (double)i / steps;
            var c = new Cell((int)Math.Floor(x0 + (x1 - x0) * f + 0.5), (int)Math.Floor(y0 + (y1 - y0) * f + 0.5));
            if (seen.Add(c)) yield return c;
        }
    }

    // ------------------------------------------------------------------ buildings

    void DamageBuilding(SiegeBuilding b, int damage, string by)
    {
        if (b.Destroyed || damage <= 0) return;
        b.Health = Math.Max(0, b.Health - damage);
        bool destroyed = b.Health <= 0;
        if (destroyed)
        {
            b.Destroyed = true;
            SiegeBuilder.RebuildObstacles(S);
            if (S.Unit(b.TowerUnit) is { Alive: true } tower)
            {
                tower.Count = 0;
                tower.TopHealth = 0;
                Emit(new UnitDied(tower.Id));
            }
        }
        Emit(new BuildingDamaged(b.Id, damage, b.Health, destroyed, by));
    }

    /// <summary>Buildings the catapult may aim at (exe 00b3b560 with includeDestroyed = false).</summary>
    public List<SiegeBuilding> CatapultTargets() => CatapultCandidates(includeDestroyed: false, exclude: null);

    /// <summary>
    /// Catapult candidates (exe 00b3b560 over combat vf 0x84(0) → vf 0x78, the defender's buildings in list order): each
    /// building passing vf 0x10 (<see cref="SiegeBuilding.IsCatapultTarget"/>) and standing (vf 0x5c), or any with
    /// <paramref name="includeDestroyed"/>, except <paramref name="exclude"/>; the BIG_TOWER is held back and added last only
    /// when no standing LEFT / RIGHT_TOWER passed the test.
    /// </summary>
    List<SiegeBuilding> CatapultCandidates(bool includeDestroyed, SiegeBuilding? exclude)
    {
        var list = new List<SiegeBuilding>();
        if (S.Siege is not { } sg) return list;
        bool sideTowerStands = false;
        SiegeBuilding? big = null;
        foreach (var b in sg.Buildings)
        {
            if (!b.IsCatapultTarget(S) || b.Destroyed && !includeDestroyed) continue;
            if (b.Type == "BIG_TOWER") { big = b; continue; }
            if (!b.Destroyed && b.IsSideTower) sideTowerStands = true;
            if (b != exclude) list.Add(b);
        }
        if (!sideTowerStands && big != null && big != exclude) list.Add(big);
        return list;
    }

    /// <summary>Hit chance in percent (exe 00b3b7d0): 20 without hero, else (War Machines mastery + 2) × 10,
    /// plus 2 per 3 levels (rounded up) for the War Machines specialisation.</summary>
    public int CatapultHitChance(Unit catapult)
    {
        var h = HeroOf(catapult);
        if (!h.Present) return 20;
        int chance = ((int)h.SkillLevel(Sk.WarMachines) + 2) * 10;
        if (h.Specialization == "HERO_SPEC_WAR_MACHINES") chance += (h.Level + 2) / 3 * 2;
        return chance;
    }


    void CatapultShot(Unit u, SiegeBuilding aimed)
    {
        var target = aimed;
        var others = CatapultCandidates(includeDestroyed: true, exclude: aimed);
        if (others.Count > 0 && S.Rng.Range(1, 100) > CatapultHitChance(u))
            target = others[S.Rng.Range(0, others.Count - 1)];
        // Damage range by War Machines mastery (WarMachines.xdb Min/MaxDamageFactor), luck applies (vcall +0x1d0).
        var h = HeroOf(u);
        int m = (int)h.SkillLevel(Sk.WarMachines);
        Db.WarMachines.TryGetValue("WAR_MACHINE_CATAPULT", out var wm);
        int min = wm != null && wm.MinDamageFactor.Length > 0 ? (int)wm.MinDamageFactor[Math.Min(m, wm.MinDamageFactor.Length - 1)] : 150;
        int max = wm != null && wm.MaxDamageFactor.Length > 0 ? (int)wm.MaxDamageFactor[Math.Min(m, wm.MaxDamageFactor.Length - 1)] : 200;
        double luck = CatapultLuck(u);
        // exe 00b3b7d0: trunc(chop(roll · luck)) — FILD, FMUL, FISTP under an explicit chop control word.
        int damage = (int)X87.Mul(S.Rng.Range(min, Math.Max(min, max)), (float)luck);
        Emit(new AbilityTriggered(u.Id, "CATAPULT_SHOT", null));
        DamageBuilding(target, damage, "CATAPULT");
    }

    double CatapultLuck(Unit u)
    {
        int luck = Math.Clamp(LuckOf(u), -5, 5);
        if (luck > 0 && RollPercent(luck * 10)) { Emit(new LuckProc(u.Id, true)); return Stats.Get("combat/LuckAndMorale/GoodLuck_DamageMultiplier", 2); }
        if (luck < 0 && RollPercent(-luck * 10)) { Emit(new LuckProc(u.Id, false)); return Stats.Get("combat/LuckAndMorale/BadLuck_DamageMultiplier", 0.5); }
        return 1;
    }

    /// <summary>Manual catapult shot (Catapult perk): the target cell selects the building.</summary>
    string? DoCatapultShot(Unit u, UseAbilityCmd c)
    {
        if (c.Cell is not Cell cell) return "needs a target cell";
        var b = CatapultTargets().Find(t => t.IsAimedBy(cell));
        if (b == null) return "not a valid catapult target";
        // One player action fires every shot at the chosen building (exe FUN_00b3bb50).
        for (int i = 0; i < WarMachineShotsPerAction(u) && u.Alive; i++) CatapultShot(u, b);
        EndAction(u.Id, 0, allowMorale: false);
        return null;
    }

    // ------------------------------------------------------------------ towers

    /// <summary>The stacks a tower may shoot: the visible enemy creatures.</summary>
    internal List<Unit> TowerTargets(Unit tower) =>
        S.Living.Where(o => o.Side != tower.Side && o.Kind == UnitKind.Creature && !o.HasEffect(H5.Combat.Fx.Invisible)).ToList();

    /// <summary>
    /// A tower's turn needs a command when a computer side owns it: the combat screen hands a computer army's units to its
    /// combat AI (0053f400 → 0054b650), whose think gives a tower (no creature interface, unit vf 0x84 building interface)
    /// the shooter records of FUN_008d3950(0) (FUN_008d6940).
    /// </summary>
    internal bool TowerAwaitsAi(Unit tower) => IsSiegeTower(tower) && AiDrivesMachine(tower) && TowerTargets(tower).Count > 0;

    void TowerTurn(Unit tower)
    {
        // The engine's choice, reached only by a computer side's tower without targets (the human defender's towers go to
        // the think: Battle.BeginTurn → AutoMachineTurn): the most valuable visible attacking stack.
        var target = TowerTargets(tower).OrderByDescending(o => (double)o.Count * o.Power).ThenBy(o => o.Id).FirstOrDefault();
        if (target != null) TowerShot(tower, target);
        // No command (the think 00bbcb40, kind 4: 008d6a70 gave none) → the fallback 00bbcdb8 queues CDefendCreatureCmd
        // (0054e750, vtable 00e17db8, execute 004e0280): the tower's vf 0x204 (00bff480 → the unit base 00a6b420, as a war
        // machine's) and the log line (combat vf 0x164 → vf 0x44).
        else Emit(new Defended(tower.Id));
        if (S.Phase != BattlePhase.Finished) FinishTurn(tower, 0, allowMorale: false);
    }

    void TowerShot(Unit tower, Unit target)
    {
        Emit(new AttackStarted(tower.Id, target.Id, AttackKind.Ranged, "TOWER"));
        // The shot 00b3bd40 (from the shot command 00b3bfc0 for a unit of kind 4; one per turn): dmg = the building's vf 0xc
        // (00bfdfb0, flat: no attack / defence, luck, distance, wall or 00a58de0 multipliers), the incorporeal test
        // 00a5c1c0, then on a hit the stack damage pipeline 00a616e0.
        if (IncorporealMiss(target)) Emit(new Missed(tower.Id, target.Id, "incorporeal"));
        else DealDamage(target, tower.BaseMinDamage, tower.Id, AttackKind.Other, "TOWER");
        CheckEnd();
    }

    /// <summary>A tower's command (<see cref="TowerAwaitsAi"/>): a shot at one of its targets, or (null) the turn's end.</summary>
    string? DoTowerCommand(Unit tower, int? target)
    {
        if (target is int id)
        {
            var t = TowerTargets(tower).Find(o => o.Id == id);
            if (t == null) return "invalid target";
            TowerShot(tower, t);
        }
        else Emit(new Defended(tower.Id));   // CDefendCreatureCmd 004e0280: vf 0x204 (00bff480 → 00a6b420) and the log line
        EndAction(tower.Id, 0, allowMorale: false);
        return null;
    }

    // ------------------------------------------------------------------ moat

    /// <summary>
    /// Applies the moat to an attacking stack on the moat cells it newly covers at a step (FUN_0085bbf0: new minus old;
    /// the move FUN_00a66050 → 0085bfe0 → 0085bed0 / 0085b530). The touched fields' damages (vf 0x1c) are summed per
    /// field kind (vf 0x20 = 00c50e40: same vf 0 kind) into one hit by the first (vf 0x24); if the stack lives (vf 0x5c),
    /// each field casts (vf 0x28); then every touched field gets vf 0x2c. A plain moat (CArenaMoat): damage 00c50fd0,
    /// the MoatSpells 00c515c0, vf 0x2c nothing — it stays. A mine (CArenaMoatMine, 0085c7f0): damage 00c51120, then
    /// 00c518c0 — its entry's SpellToCast (spell id ≠ 0) rolled (00a5a170) and cast by 00c513e0, its SpellToCastOnFriend
    /// rolled, the candidates gathered (00c51240) and one picked by the battle RNG's vf 0x10(n) for 00c516f0; vf 0x2c =
    /// 00c52440 marks it spent (+0x38 = the time; vf 0x18 = 00c50ef0 is then false: no damage, no stop, no path block).
    /// Both clear the move's keep-moving flag in a real move (00c515c0 / 00c518c0 tails: it survives only with the
    /// estimate argument set — the one that makes 00a5a170 refuse to roll — a stack not disabled (004e4a20) and speed
    /// vf 0x48 > 0), so the walk ends there — as the path search's stop cells (MoveSearch) already make it.
    /// </summary>
    internal void EnterMoat(Unit u, IEnumerable<Cell> touched)
    {
        if (S.Siege is not { Moat.Count: > 0 } sg || u.Side != 0 || !u.Alive) return;
        var cells = touched.Where(sg.Moat.Contains).Distinct().ToList();
        if (cells.Count == 0) return;
        Db.Moats.TryGetValue(sg.Town, out var moat);

        if (moat is { Mines.Count: > 0 })
        {
            var active = cells.Where(c => !sg.SpentMines.Contains(c)).ToList();
            if (active.Count == 0) return;
            Emit(new AbilityTriggered(u.Id, "MOAT_MINE", null));
            RageEvent(u, "ReceiveMoatDamageRP");   // exe 00c51120 (00c5116b..00c5117f)
            DealDamage(u, sg.MoatDamage * active.Count, -1, AttackKind.Other, "MOAT");
            if (u.Alive)
                foreach (var c in active)
                {
                    int i = sg.Moat.IndexOf(c);
                    var entry = moat.Mines[Math.Clamp(i < sg.MineEntries.Count ? sg.MineEntries[i] : 0, 0, moat.Mines.Count - 1)];
                    MoatSpell(u, entry.SpellToCast);
                    var friend = entry.SpellToCastOnFriend;
                    if (friend.Spell is "SPELL_NONE" or "" || !RollPercent(friend.Chance)) continue;
                    var targets = MineFriendTargets(friend.Spell);
                    if (targets.Count > 0) MoatFriendSpell(targets[S.Rng.Next(targets.Count)], friend);
                }
            sg.SpentMines.AddRange(active);
            return;
        }

        Emit(new AbilityTriggered(u.Id, "MOAT", null));
        RageEvent(u, "ReceiveMoatDamageRP");   // exe FUN_00c50fd0 (00c51021)
        DealDamage(u, sg.MoatDamage, -1, AttackKind.Other, "MOAT");
        if (!u.Alive || moat == null) return;
        foreach (var sp in moat.Spells) MoatSpell(u, sp);
    }

    /// <summary>
    /// FUN_00c51240: the moat owner's stacks (owner +8, vf 0x6c) in order — for a rune (spell record +0x88 = 5, 00a345b0)
    /// those of creature town 9 (Fortress, 004ba910) that FUN_00419f00(stack, 0) accepts; a warcry (school 6, 00a345e0)
    /// ends the list; any other spell those whose resistance FUN_0097d2a0(stack, no caster, spell, no roll) is below 100.
    /// 00419f00 with flag 0 asks neither the uses nor the money: a creature (unit vf 0x78 = 0) the rune's own test accepts
    /// (<see cref="RuneAccepts"/>). 0097d2a0 without the roll returns 0097c9f0's chance: 100 for an immune stack, else
    /// the resistance sum, which a spell that is not TARGET_HOSTILE loses with no caster (0097cf3a).
    /// </summary>
    internal List<Unit> MineFriendTargets(string spell)
    {
        var sp = Db.Spell(spell);
        var own = S.LivingOf(1).Where(o => o.Kind == UnitKind.Creature).ToList();
        if (sp?.School == "MAGIC_SCHOOL_RUNIC") return own.Where(o => o.Town == Towns.Fortress && RuneAccepts(spell, o)).ToList();
        if (sp?.School == "MAGIC_SCHOOL_WARCRIES") return new List<Unit>();
        return sp == null ? own : own.Where(o => NoCasterResistance(o, sp) < 100).ToList();
    }

    /// <summary>FUN_0097d2a0(stack, 0, spell, 0, 0, 0): the chance of FUN_0097c9f0 with no caster and no roll.</summary>
    internal int NoCasterResistance(Unit t, SpellDef sp)
    {
        if (ExeSpellImmune(t, sp, BaseSpell(sp.Id), null)) return 100;
        if (sp.Target != "TARGET_HOSTILE") return 0;
        return Math.Clamp(EternalLightResistance(t, sp) + MagicResistanceChance(t), 0, 100);
    }

    /// <summary>
    /// The moat's set-up FUN_0085c7f0: with a non-empty MoatMines list (0x3c-byte entries at the town record +0x20) one
    /// CArenaMoatMine (00c51a10, vtable 00e8df24) per tile of the moat building's list, in list order, each with a copy of
    /// entry k (004169c0): k = 0 for one entry, else the battle RNG's vf 0x10 (008c0470, r % n) over n entries for the
    /// first tile and over n − 1 for the next ones, skipping the previous tile's entry (k ≥ previous → k + 1) — two tiles in
    /// a row never share an entry. Without mines the moat is one CArenaMoat over all tiles (00c51b10). Returns the entry
    /// of each moat cell (its first tile).
    /// </summary>
    internal static List<int> MineEntries(List<Cell> tiles, List<Cell> moat, int n, Rng rng)
    {
        var byCell = new Dictionary<Cell, int>();
        int prev = -1;
        foreach (var c in tiles)
        {
            int k = 0;
            if (n != 1)
            {
                k = rng.Next(prev >= 0 ? n - 1 : n);
                if (prev >= 0 && prev <= k) k++;
            }
            byCell.TryAdd(c, k);
            prev = k;
        }
        return moat.Select(c => byCell.GetValueOrDefault(c)).ToList();
    }

    internal void MoatSpell(Unit u, MoatSpellDef sp)
    {
        if (!u.Alive || sp.Spell is "SPELL_NONE" or "" || !RollPercent(sp.Chance)) return;
        switch (sp.Spell)
        {
            // The town record's MoatSpells (FUN_00c515c0 → FUN_00c513e0 → FUN_00bbe760). Both creature-ability spells are
            // MAGIC_SCHOOL_SPECIAL (FUN_00a34610), not in FUN_00a34130's list and not in FUN_004e5e60's, so 00bbe760 makes no
            // resistance / immunity test for them, and FUN_00a349f0 gives no ReceiveCurseRP in the effect add 00bbe150.
            case "SPELL_ABILITY_ENTANGLING_ROOTS":
                // Duration 004e57d0 (ECX = spell, EDX = power) case 0xac: round(turn · power) — the entry's power in turns.
                AddEffect(u, new Effect { Id = H5.Combat.Fx.MoatRoots, Remaining = Math.Max(0, sp.SpellPower), SourceSide = 1 });
                break;
            case "SPELL_ABILITY_POISONOUS_ATTACK":
                // 00c513e0: the mastery argument is AssasinPoisonCounter (RPGStats +0x320), at least 1, the duration
                // 0x7ffffffe (004e57d0 case 0xb4); 00bbe150 puts it on with vf 0x25c (FUN_00a73d40 → 00a73ab0: replaces any
                // poison, no "stronger one stays" rule — that is the creature caller's, 00a61720). Damage per tick = power.
                AddEffect(u, new Effect { Id = H5.Combat.Fx.Poison, Value = sp.SpellPower, Value2 = sp.SpellPower,
                    Actions = Math.Max(1, (int)Stats.Get("combat/Creatures/Dungeon/AssasinPoisonCounter", 3)), SourceSide = 1, Dispellable = true });
                break;
            case "SPELL_EFFECT_MASTER_OF_LIGHTNING":
                MasterOfLightningAtb(u);   // exe FUN_004e5c20
                break;
            case "SPELL_EFFECT_FROZEN":
                AddEffect(u, new Effect { Id = H5.Combat.Fx.Frozen, Remaining = Stats.Get("combat/HeroSkills/EmpoweredIceFreezeDuration", 0.3), SourceSide = 1 });
                break;
            case "SPELL_EFFECT_MARK_OF_FIRE":
                AddEffect(u, new Effect { Id = H5.Combat.Fx.MarkOfFire, Remaining = Stats.Get("combat/Creatures/Fortress/MarkOfFire_EffectDurationInRounds", 2), SourceSide = 1 });
                break;
            case "SPELL_EFFECT_FIRE_DAMAGE":
                // Effect 0xca goes through FUN_00bbe760 → FUN_004e5b70: the Master of Fire armour crush.
                ApplyArmorCrush(u, 1);
                break;
            default:
                if (Db.Spell(sp.Spell) is { } def)
                {
                    // Fortress' Slow is cast with Advanced mastery and Spellpower 3 when the data gives none (p.323).
                    var m = sp.Mastery == Mastery.None && sp.Spell == "SPELL_SLOW" ? Mastery.Advanced : sp.Mastery;
                    int power = sp.SpellPower == 0 && sp.Spell == "SPELL_SLOW" ? 3 : sp.SpellPower;
                    ApplyEffectSpell(-1, 1, def, m, power, u, 0, null);
                }
                break;
        }
    }

    void MoatFriendSpell(Unit t, MoatSpellDef sp)
    {
        if (!t.Alive || sp.Spell is "SPELL_NONE" or "") return;
        if (sp.Spell == "SPELL_ENCOURAGE") { AddAtb(t.Id, Stats.Get("combat/HeroSkills/Knight/Encourage_ATBIncrease", 0.33)); return; }
        if (!Rune(sp.Spell, t) && Db.Spell(sp.Spell) is { } def) ApplyEffectSpell(-1, 1, def, sp.Mastery, sp.SpellPower, t, 0, null);
    }

    // ------------------------------------------------------------------ Earthquake and Tremors

    /// <summary>
    /// Earthquake (exe 0097d7b0): every standing structure takes 50 × Range(min/50, max/50), where max is the
    /// spell's damage value and min its duration value for the mastery (0097d7b0 case 0x29: trunc of the chopped 00a34c40
    /// formulas, / 50, at least 0). With Tremors (HERO_SKILL_SHAKE_GROUND) every creature inside the walls also takes
    /// trunc(chop(chop(SP × ShakeGroundDamagePerPower) + ShakeGroundDamage)) (RPGStats +0x670, +0x66c; FILD, FMUL, FADD,
    /// FISTP with the control word's chop)
    /// and loses ShakeGroundATBReduce ATB.
    /// </summary>
    void SiegeEarthquake(int side, HeroState? hero, SpellDef sp, Mastery m, double power)
    {
        if (S.Siege is not { } sg) return;
        int max = Math.Max(0, (int)sp.DamageAt(m).EvalX87(power) / 50);
        int min = Math.Max(0, (int)sp.DurationAt(m).EvalX87(power) / 50);
        foreach (var b in sg.Buildings.Where(b => b.IsSolid && !b.Destroyed).ToList())
            DamageBuilding(b, 50 * S.Rng.Range(Math.Min(min, max), max), "SPELL_EARTHQUAKE");
        if (hero == null || !hero.HasPerk("HERO_SKILL_SHAKE_GROUND")) return;
        int dmg = (int)X87.Add(X87.Mul(power, (float)Stats.Get("combat/HeroSkills/Warlock/ShakeGroundDamagePerPower", 5)), (float)Stats.Get("combat/HeroSkills/Warlock/ShakeGroundDamage", 10));
        double atb = Stats.Get("combat/HeroSkills/Warlock/ShakeGroundATBReduce", 0.1);
        foreach (var u in S.Living.Where(o => o.Kind == UnitKind.Creature && InsideTown(o)).ToList())
        {
            DealDamage(u, dmg, Actor.Hero(side), AttackKind.Spell, "TREMORS");
            if (u.Alive) SetAtb(u.Id, GetAtb(u.Id) - atb);
        }
    }

    // ------------------------------------------------------------------ Consume Artifact

    /// <summary>
    /// Consume Artifact (HERO_SKILL_MELT_ARTIFACT), exe 00984a00 case 0x40 (00984ec8..009850d3). The amount is FUN_009789b0
    /// case 0x40: n = the effect count (FUN_00c0a440) of the target creature's artifact; n &gt; 0 → hero level (vf 0x23c) ·
    /// RPGStats +0x684 (MeltArtifact_HealPerArtifactEffectPerHeroLevel, an int) · (n + 1), all integer; else 0. The artifact is
    /// then cleared (FUN_00c0a870 empty set → FUN_004bcb50) and the amount heals / resurrects the stack. The hero's ATB becomes
    /// chop(ATB (vf 0x184 +0x1c) − RPGStats +0x688 MeltArtifact_ATBUsage) (vf 0x18c), not 1 − usage. combatQ: the slots
    /// on the creature (vtable 00e4fba4): vf 0x1a8 = 008a0f30 the per-creature health, vf 0x1d4 = 008a4270 the top
    /// creature's health (the last {count, top} history entry), vf 0x1f4 = 008a6e20 the take-damage routine, vf 0x1f8 =
    /// 008a7780 the heal (flag 1: resurrecting, <see cref="Heal"/>); on the hero (vtable 00e8499c) vf 0x110 = 00a6c010 and
    /// vf 0x130 = 00a713c0 turn and animate the caster, and the target's vf 0x280 / 0x104 / 0x110 (skipped under the
    /// combat's vf 0x108) are its hit animation — presentation only.
    /// </summary>
    void ConsumeArtifact(HeroState h, Unit t, ref double reset)
    {
        int n = Math.Max(0, t.ArtifactEffects);
        int heal = n > 0 ? h.Level * (int)Stats.Get("combat/HeroSkills/Wizard/MeltArtifact_HealPerArtifactEffectPerHeroLevel", 10) * (n + 1) : 0;
        // The clear (004bcb50: the stack's artifact becomes the empty set) takes every artifact effect away, the army-getter
        // part (hit points, attack, defence, speed, initiative) too: the base values are rebuilt without it. Then 00984f32..
        // 00984f9e: when the top creature's health (vf 0x1d4) exceeds the per-creature health (vf 0x1a8) the difference goes
        // through the take-damage routine (vf 0x1f4 = 008a6e20) as it is — no Arcane Armor / Blood Rage / Last Stand (those
        // are the pipeline 00a61600's): the top is cut to the new maximum, and the routine's own steps run (Blind and Sleep
        // end, Battle Rage re-applied, Spirit Link feeds the hero).
        if (t.MicroArtifact != null)
        {
            int top = t.TopHealth;
            MicroArtifacts.Reapply(Db, S, t, null);
            t.TopHealth = top;   // Reapply rebuilds the base values only; the stack's health is its own
            if (t.TopHealth > t.MaxHealthCache)
                DealDamage(t, t.TopHealth - t.MaxHealthCache, -1, AttackKind.Other, "CONSUME_ARTIFACT", RageAbsorb.None);
        }
        t.ArtifactEffects = -1;
        Emit(new AbilityTriggered(Actor.Hero(h.Side), "CONSUME_ARTIFACT", t.Id));
        if (heal > 0) Heal(t, heal, resurrect: true, "CONSUME_ARTIFACT");
        reset = Math.Max(0, X87.Sub((float)h.Atb, (float)Stats.Get("combat/HeroSkills/Wizard/MeltArtifact_ATBUsage", 0.25)));
    }
}
