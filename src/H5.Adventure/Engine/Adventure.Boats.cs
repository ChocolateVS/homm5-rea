using H5.Core.Numerics;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

// Ships and sea travel. Sources:
//  * Ships are AdvMapBuilding objects of type BUILDING_SHIP_GALEON (MapObjects/Ship_Galley, Ship_Galeon,
//    Ship_Junk). H5_Game.exe picks the model by race (FUN_0045a0e0 → FUN_008dd470): Haven, Preserve,
//    Academy, Fortress → Galleon; Dungeon, Necropolis, Inferno, Stronghold → Junk; otherwise Galley.
//  * Shipyards (map AdvMapShipyard and town TB_SHIPYARD) build a ship on their slipway (<ShipTile>, an
//    offset from the object's position, not rotated: 57/64 stock slipways land on water that way).
//    Cost 1000 gold + 10 wood (Text/Interface/Shipyard/description_text). States from the stock texts:
//    deserted (the slipway is not water) and blocked (a ship or hero is on the slipway).
//  * Boarding and landing: the step is paid like any other (land cost onto the ship's tile, sea cost 100 / 141
//    onto the shore), then IAdvMapHero vf 0x28 (board, 008e0d40) / vf 0x30 (land, 008e0ed0, from the arrival
//    008dce20 → 008dbfc0 on an empty non-water cell) call hero vf 0x11c = 00b4b380, which sets the movement to 0
//    unless the hero has Snatch (0xa8). With Snatch the last step onto a ship or onto empty land is also free
//    (00b4ec00, `SnatchFreeStep`).
//  * Vessel of Shalassa / Summon Boat (exe FUN_008656e0 case 0x31, FUN_008652f0, FUN_00864f00,
//    FUN_00865230, FUN_00864920): the hero must be on land with a free water tile next to him; the
//    nearest empty ship on the same floor (squared distance, later ships win ties) is moved there.
//  * Whirlpools (exe FUN_0042e0f0 / FUN_0045abf0): lose (n+1)/2 of the lowest stack, (n+1)/4 with
//    HERO_SKILL_FORTUNATE_ADVENTURER (skill id 0x21); the lowest stack compares creature tier then
//    upgrade, the first slot wins ties; a lone stack of one creature is spared.

public sealed record BuildShipCmd(int Object, int HeroId = -1) : AdvCommand;

public sealed record BoatCreated(int BoatId, Tile Pos, int Model, int ByObject) : AdvEvent;
public sealed record HeroEmbarked(int HeroId, int BoatId, Tile From, Tile To, int MovePointsLeft) : AdvEvent;
public sealed record HeroDisembarked(int HeroId, int BoatId, Tile From, Tile To, int MovePointsLeft) : AdvEvent;
public sealed record BoatMoved(int BoatId, Tile From, Tile To) : AdvEvent;

public sealed partial class Adventure
{
    public const string ShipBuildingType = "BUILDING_SHIP_GALEON";
    public const int ShipCostGold = 1000, ShipCostWood = 10;
    const string SnatchPerk = "HERO_SKILL_SNATCH";
    const string FortunateAdventurerPerk = "HERO_SKILL_FORTUNATE_ADVENTURER";

    public BoatState? BoatAt(Tile t)
    {
        var bs = S.Boats;
        for (int i = 0; i < bs.Count; i++) if (bs[i].Pos == t) return bs[i];
        return null;
    }
    public BoatState? BoatOf(HeroState h) => h.BoatId >= 0 ? S.Boats.Find(b => b.Id == h.BoatId) : null;

    public bool IsWaterTile(Tile t) => Map.Floor(t.Floor) is { } f && f.InBounds(t.X, t.Y) && f.IsWater(t.X, t.Y);

    /// <summary>Ship model index for a race (exe FUN_0045a0e0 over the town enum).</summary>
    public static int ShipModelFor(string? town) => town switch
    {
        "TOWN_HEAVEN" or "TOWN_PRESERVE" or "TOWN_ACADEMY" or "TOWN_FORTRESS" => 1,
        "TOWN_DUNGEON" or "TOWN_NECROMANCY" or "TOWN_INFERNO" or "TOWN_STRONGHOLD" => 2,
        _ => 0,
    };

    static int ShipModelFromShared(string sharedPath)
    {
        for (int i = 0; i < BoatState.ModelShared.Length; i++)
            if (sharedPath.EndsWith(BoatState.ModelShared[i], StringComparison.OrdinalIgnoreCase)) return i;
        return 1;
    }

    // ------------------------------------------------------------------ setup

    /// <summary>
    /// Editor-placed ships become boats (and stop being visitable objects); heroes the editor put on
    /// water board the ship under them, or get one of their race's model.
    /// </summary>
    void SetupBoats()
    {
        foreach (var o in Map.Objects.Where(o => o.Shared.Type == ShipBuildingType))
        {
            S.Obj(o.Index).Removed = true;
            // 0041d86a..0041d8c5: a map ship is made only where 00c0f400 finds water ("Remove ship on land" otherwise).
            if (Map.Floor(o.Pos.Floor) is { Data: { } t } f && !TerrainPassability.IsWater(t, f.Index != 0, f.LayerTypes, (int)o.RawX, (int)o.RawY)) continue;
            if (BoatAt(o.Pos) != null) continue;
            S.Boats.Add(new BoatState { Id = S.NextBoatId++, Pos = o.Pos, Model = ShipModelFromShared(o.SharedPath), MapObject = o.Index, Rot = o.Rot });
        }
        foreach (var h in S.Heroes.Where(h => h.Alive && h.InTown == -1 && IsWaterTile(h.Pos)))
        {
            var b = BoatAt(h.Pos);
            if (b == null)
            {
                b = new BoatState { Id = S.NextBoatId++, Pos = h.Pos, Model = ShipModelFor(h.Town) };
                S.Boats.Add(b);
            }
            Board(h, b);
        }
    }

    void Board(HeroState h, BoatState b)
    {
        b.HeroId = h.Id;
        h.BoatId = b.Id;
        h.InBoat = true;
        h.MaxMovePoints = ComputeMaxMovePoints(h);
    }

    void LeaveBoat(HeroState h, BoatState b)
    {
        b.HeroId = -1;
        h.BoatId = -1;
        h.InBoat = false;
        h.MaxMovePoints = ComputeMaxMovePoints(h);
    }

    /// <summary>
    /// A sailing hero leaving the map takes his ship off it. Every removal of a hero's map object goes through world vf 0xf0
    /// = 00994040 (a battle lost, fled or surrendered: CFinishCombat 00af64b0 → world vf 0xf4 / 0xf8 / 0xfc = 009968b0 /
    /// 00996900 / 00996940 → 00996820, which removes the map hero first; a dismiss: CRemoveObjectCmd 0042d080): a hero
    /// aboard (IAdvMapHero vf 0x24 = 008e5170) gives his ship (vf 0x2c = 008e50f0, the CAdvMapShip at +0x170), lands
    /// (vf 0x30 → 008e0ed0, the ship pointer dropped) and the world takes the ship out (vf 0x118 = 00993e00: off the
    /// ship list +0x68, off the object grid (+0x80 vf 0x1c) and the object-removed notice vf 0xe4). The ship does not
    /// stay behind empty and keeps no owner. (The "sunkship" sinking, ship vf 2 = 008e0f40, belongs to IAdvMapHero vf
    /// 0x34 = 008de180, which is not on this path.)
    /// </summary>
    void RemoveHeroShip(HeroState h)
    {
        if (!h.InBoat) return;
        if (BoatOf(h) is { } b) S.Boats.Remove(b);
        h.InBoat = false;
        h.BoatId = -1;
    }

    /// <summary>Keeps a sailing hero's ship under him after any position change (moves, teleports, spells).</summary>
    void SyncBoat(HeroState h)
    {
        if (!h.InBoat || BoatOf(h) is not { } b || b.Pos == h.Pos) return;
        var from = b.Pos;
        b.Pos = h.Pos;
        b.Rot = DetMath.Atan2(h.Pos.Y - from.Y, h.Pos.X - from.X);
    }

    // ------------------------------------------------------------------ moving between land and sea

    /// <summary>
    /// Whether a hero may end a move on <paramref name="t"/> when it lies across the shore: land
    /// heroes may only step onto water to board an empty ship or to attack a sailing hero; sailing
    /// heroes may land on free land (or attack/visit what stands there).
    /// </summary>
    bool CanCrossShoreTo(HeroState h, Tile t)
    {
        if (!h.InBoat)
            return BoatAt(t) is { HeroId: -1 } || (HeroAt(t, h.Id) is { InBoat: true });
        return true;
    }

    /// <summary>Handles the final step of a move across the shore. Returns true if the step was consumed.</summary>
    bool TryShoreStep(HeroState h, Tile next, List<Tile> walked, int stepCost)
    {
        bool water = IsWaterTile(next);
        if (!h.InBoat && water && BoatAt(next) is { HeroId: -1 } boat)
        {
            var from = h.Pos;
            MoveStep(h, walked);
            // 008e0d40 → 00b4b380: the rest of the day unless Snatch (the step itself is free then, 00b4ec00).
            if (!h.HasPerk(SnatchPerk)) h.MovePoints = 0;
            h.Pos = next;
            h.InTown = -1;
            Board(h, boat);
            Emit(new HeroEmbarked(h.Id, boat.Id, from, next, h.MovePoints));
            RevealAround(h);
            return true;
        }
        if (h.InBoat && !water && HeroAt(next, h.Id) == null && MonsterAt(next) == null)
        {
            var from = h.Pos;
            var b = BoatOf(h);
            MoveStep(h, walked);
            // 008dbfc0 → 008e0ed0 → 00b4b380: the rest of the day unless Snatch; with Snatch the step onto empty
            // land was free (00b4ec00, stepCost 0 here).
            h.MovePoints = h.HasPerk(SnatchPerk) ? Math.Max(0, h.MovePoints - stepCost) : 0;
            h.Pos = next;
            if (b != null) LeaveBoat(h, b);
            Emit(new HeroDisembarked(h.Id, b?.Id ?? -1, from, next, h.MovePoints));
            RevealAround(h);
            VisitTile(h, next);
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ shipyards

    /// <summary>The slipway of a shipyard or town (object position + &lt;ShipTile&gt;), if it has one.</summary>
    public Tile? SlipwayOf(int objectIndex)
    {
        var o = O(objectIndex);
        if (o.ShipTile is not { } st) return null;
        if (o.Kind == ObjectKind.Town && st == (0, 0)) return null;
        return o.Pos.Offset(st.X, st.Y);
    }

    /// <summary>
    /// The (x1, y1, x2, y2) rows of the table at 010d9620, written at start-up by 00dde8b0 and read by 00c5a480 (rows of
    /// 16 bytes, floats rounded to int).
    /// </summary>
    static readonly (int A, int B, int C, int D)[] TownShipOffsets =
        { (0, 8, 0, 7), (1, 8, 1, 7), (2, 8, 2, 7), (3, 7, 2, 7), (3, 7, 3, 6), (4, 7, 4, 6), (5, 6, 4, 6), (5, 6, 5, 5) };

    /// <summary>
    /// The eight (ship, shore) offsets 00c5a480 derives from a row (a, b, c, d) of <see cref="TownShipOffsets"/>, in the
    /// order it tries them: (a+1, b | c+1, d), (b+1, a | d+1, c), (a+1, −b−1 | c+1, −d−1), (b+1, −a−1 | d+1, −c−1),
    /// (−a, −b−1 | −c, −d−1), (−b, −a−1 | −d, −c−1), (−a, b | −c, d), (−b, a | −d, c).
    /// </summary>
    public static IEnumerable<((int X, int Y) Ship, (int X, int Y) Shore)> TownShipPatterns()
    {
        foreach (var (a, b, c, d) in TownShipOffsets)
        {
            yield return ((a + 1, b), (c + 1, d));
            yield return ((b + 1, a), (d + 1, c));
            yield return ((a + 1, -b - 1), (c + 1, -d - 1));
            yield return ((b + 1, -a - 1), (d + 1, -c - 1));
            yield return ((-a, -b - 1), (-c, -d - 1));
            yield return ((-b, -a - 1), (-d, -c - 1));
            yield return ((-a, b), (-c, d));
            yield return ((-b, a), (-d, c));
        }
    }

    /// <summary>
    /// The shipyard build test of a town (00cd0e20 → 00c5a9d0 → 00c5a480): the town's ShipTile (CTown +0x12c) must be the
    /// ship offset of one of <see cref="TownShipPatterns"/> whose ship tile (town tile + offset) is water (00c0f720) while
    /// its shore tile is neither such water nor a cliff (00c0e440, via 00c59da0 / 00c59c00). The town tile is the object's map
    /// position (00c5a9d0: floor(vf 0xa0 position × 0.5)).
    /// </summary>
    public bool TownShipyardHasWater(int objectIndex)
    {
        var o = O(objectIndex);
        if (o.ShipTile is not { } st || Map.Floor(o.Pos.Floor) is not { } f) return false;
        bool Water(int x, int y) => f.Data is { } t
            ? TerrainPassability.IsShipWater(t, f.Index != 0, f.LayerTypes, x, y)
            : f.InBounds(x, y) && f.IsWater(x, y);
        bool Cliff(int x, int y) => f.Data is { } t && TerrainPassability.Cliff(t, f.Index != 0, x, y);
        foreach (var (ship, shore) in TownShipPatterns())
        {
            if (ship != st) continue;
            int sx = o.Pos.X + ship.X, sy = o.Pos.Y + ship.Y, lx = o.Pos.X + shore.X, ly = o.Pos.Y + shore.Y;
            if (Water(sx, sy) && !Water(lx, ly) && !Cliff(lx, ly)) return true;
        }
        return false;
    }

    /// <summary>"ok", "deserted" (no water at the slipway) or "blocked" (a ship or hero on it).</summary>
    public string ShipyardStatus(int objectIndex)
    {
        if (SlipwayOf(objectIndex) is not { } t || !IsWaterTile(t)) return "deserted";
        var f = Map.Floor(t.Floor)!;
        if (f.IsBlocked(t.X, t.Y) || BoatAt(t) != null || HeroAt(t) != null || ObjectsAt(t).Any()) return "blocked";
        return "ok";
    }

    /// <summary>
    /// A map shipyard visit opens the shipyard box whatever the slipway's state (CBuildShipDialogLogEntry →
    /// exe 006a7840, which itself picks the deserted / blocked description and the buttons).
    /// </summary>
    void VisitShipyard(HeroState h, MapObject o)
    {
        S.Choice = new PendingChoice { Kind = "shipyard", Hero = h.Id, Object = o.Index, Gold = ShipCostGold };
        Emit(new ChoiceOffered("shipyard", h.Id, o.Index, ShipCostGold, 0));
    }

    string? DoBuildShip(BuildShipCmd c)
    {
        var o = c.Object >= 0 && c.Object < Map.Objects.Count ? O(c.Object) : null;
        if (o == null) return "no such object";
        if (o.Kind == ObjectKind.Town)
        {
            var town = S.Town(o.Index);
            if (town == null || town.Owner != Current.Index) return "not your town";
            if (town.Level("TB_SHIPYARD") <= 0) return "the town has no shipyard";
        }
        else if (o.Kind == ObjectKind.Shipyard)
        {
            if (S.Obj(o.Index).Owner != Current.Index) return "not your shipyard";
        }
        else return "not a shipyard";
        return BuildShipAt(o, Current);
    }

    string? BuildShipAt(MapObject o, PlayerState p)
    {
        var status = ShipyardStatus(o.Index);
        if (status != "ok") return status == "blocked" ? "a boat is blocking the slipway" : "the shipyard is deserted";
        if (p.Purse[Purse.Gold] < ShipCostGold || p.Purse[Purse.Wood] < ShipCostWood) return "not enough resources";
        var t = SlipwayOf(o.Index)!.Value;
        var delta = new int[7];
        delta[Purse.Gold] = -ShipCostGold;
        delta[Purse.Wood] = -ShipCostWood;
        p.Purse[Purse.Gold] -= ShipCostGold;
        p.Purse[Purse.Wood] -= ShipCostWood;
        Emit(new ResourcesChanged(p.Index, delta, p.Purse.R.ToArray()));
        string? race = o.Kind == ObjectKind.Town ? S.Town(o.Index)?.Type : p.Race;
        var b = new BoatState { Id = S.NextBoatId++, Pos = t, Model = ShipModelFor(race), Rot = o.Rot };
        S.Boats.Add(b);
        Emit(new BoatCreated(b.Id, t, b.Model, o.Index));
        return null;
    }

    // ------------------------------------------------------------------ Vessel of Shalassa

    /// <summary>
    /// The water tile a summoned ship would come to: the first free water tile next to the hero
    /// (exe FUN_00864f00 walks the neighbourhood and takes the first free water tile).
    /// </summary>
    public Tile? SummonBoatTarget(HeroState h)
    {
        if (h.InBoat) return null;
        foreach (var (dx, dy) in Dirs)
        {
            var n = h.Pos.Offset(dx, dy);
            var f = Map.Floor(n.Floor);
            if (f == null || !f.InBounds(n.X, n.Y) || !f.IsWater(n.X, n.Y) || f.IsBlocked(n.X, n.Y)) continue;
            if (BoatAt(n) != null || HeroAt(n) != null || ObjectsAt(n).Any()) continue;
            return n;
        }
        return null;
    }

    /// <summary>The nearest empty ship on the hero's floor (squared distance; later ships win ties, as in the exe).</summary>
    public BoatState? NearestEmptyBoat(HeroState h)
    {
        BoatState? best = null;
        long bestD = 0xffffff;
        foreach (var b in S.Boats)
        {
            if (b.HeroId >= 0 || b.Pos.Floor != h.Pos.Floor) continue;
            long dx = b.Pos.X - h.Pos.X, dy = b.Pos.Y - h.Pos.Y, d = dx * dx + dy * dy;
            if (d <= bestD) { bestD = d; best = b; }
        }
        return best;
    }

    string? CastSummonBoat(HeroState h, int mana)
    {
        if (h.Mana < mana) return "not enough mana";
        if (h.InBoat) return "cannot cast at sea";
        if (SummonBoatTarget(h) is not { } to) return "the hero must stand on a shore";
        h.Mana -= mana;
        var b = NearestEmptyBoat(h);
        if (b == null)
        {
            Emit(new AdventureSpellCast(h.Id, SpellSummonBoat, h.Pos, h.Pos));
            Emit(new Message("ADVENTURE_SUMMON_BOAT_FAILED", "Can't summon boat"));
            return null;
        }
        var from = b.Pos;
        b.Pos = to;
        Emit(new AdventureSpellCast(h.Id, SpellSummonBoat, from, to));
        Emit(new BoatMoved(b.Id, from, to));
        return null;
    }

    // ------------------------------------------------------------------ whirlpools

    /// <summary>
    /// The stack a whirlpool drowns part of, and how many: (n+1)/2 of the lowest stack, or (n+1)/4 with
    /// Fortunate Adventurer. Lowest = smallest tier, then base before upgrade, first slot on ties.
    /// Returns null when nothing is lost (no army, or a single stack of one creature).
    /// </summary>
    public (int Slot, int Lost)? WhirlpoolLoss(HeroState h)
    {
        int slot = -1, bestTier = 0, bestUpg = 0, stacks = 0;
        for (int i = 0; i < h.Army.Length; i++)
        {
            if (h.Army[i] is not { Count: > 0 } s) continue;
            stacks++;
            int tier = Core.Creatures.TryGetValue(s.Creature, out var cd) ? cd.Tier : 0;
            int upg = cd is { Upgrade: true } ? 1 : 0;
            if (slot < 0 || tier < bestTier || (tier == bestTier && upg < bestUpg)) { slot = i; bestTier = tier; bestUpg = upg; }
        }
        if (slot < 0) return null;
        if (stacks == 1 && h.Army[slot]!.Count == 1) return null;
        int lost = (h.Army[slot]!.Count + 1) / (h.HasPerk(FortunateAdventurerPerk) ? 4 : 2);
        return lost > 0 ? (slot, lost) : null;
    }

    void ApplyWhirlpoolLoss(HeroState h)
    {
        if (WhirlpoolLoss(h) is not { } loss)
        {
            Emit(new Message("ADVENTURE_WHIRLPOOL_SAFE_TRAVEL", "The whirlpool carries your ship away without loss."));
            return;
        }
        var s = h.Army[loss.Slot]!;
        s.Count -= Math.Min(loss.Lost, s.Count);
        if (s.Count <= 0) h.Army[loss.Slot] = null;
        Emit(new ArmyChanged(h.Id, -1));
        Emit(new Message("ADVENTURE_WHIRLPOOL_UNSAFE_TRAVEL", $"The whirlpool swallows {loss.Lost} of your troops."));
    }
}

public sealed partial class Adventure
{
    /// <summary>
    /// The arena inputs of an adventure battle (00433440, the struct it hands 00432d30 and the combat's vf 0x2c), both read
    /// at the battle object's position (vf 0xa4 of the attack command's target: the defending hero, the monster or the
    /// guarded object — its anchor tile, not the tile the hero fights from — else the battle tile):
    /// <list type="bullet">
    /// <item>the ground type of that tile (passability tile +0; <see cref="H5.Combat.BattleSetup.TableArena"/> maps it to
    /// the arena table's terrain). When it is big water (0xb) and the attacking hero has a map object (world vf 0x100 =
    /// 0098dae0), the ground type of the hero's tile is taken instead;</item>
    /// <item>the water kind of 00426790, which scans the tiles within 3 of it (each bound clamped to the floor, the lower
    /// ones then at 0), rows outer: 2 at once for a tile whose byte +0x1c is set (<see cref="DeepWaterTile"/>), else 1
    /// when any tile is water-covered (+0xc) or of kind Water (+8 = 2), else 0. The map's border frame keeps the record
    /// defaults (00bcc5d0: +0xc and +0x1c 0, kind 1).</item>
    /// </list>
    /// </summary>
    H5.Combat.ArenaGround ArenaGroundOf(PendingBattle pb)
    {
        var w = pb.DefenderHero >= 0 && S.Hero(pb.DefenderHero) is { } dh ? dh.Pos
            : pb.DefenderObject >= 0 ? O(pb.DefenderObject).Pos : pb.Where;
        var f = Map.Floor(w.Floor);
        if (f == null || !f.InBounds(w.X, w.Y)) return new H5.Combat.ArenaGround(1, 0);
        int ground = GroundAndRoad(f, w.X, w.Y).Ground;
        if (ground == TerrainPassability.TypeBigWater && S.Hero(pb.AttackerHero) is { } att
            && Map.Floor(att.Pos.Floor) is { } af && af.InBounds(att.Pos.X, att.Pos.Y))
            ground = GroundAndRoad(af, att.Pos.X, att.Pos.Y).Ground;
        int x0 = Math.Max(0, Math.Min(w.X - 3, f.Width - 1)), x1 = Math.Min(w.X + 3, f.Width - 1);
        int y0 = Math.Max(0, Math.Min(w.Y - 3, f.Height - 1)), y1 = Math.Min(w.Y + 3, f.Height - 1);
        int b = CreatureWeekSpawn.Border(f, Map.BorderSize);
        int water = 0;
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            bool border = f.Data is { } t0 && (x < b || y < b || t0.TilesX - b <= x || t0.TilesY - b <= y);
            if (border) continue;
            if (DeepWaterTile(f, x, y)) return new H5.Combat.ArenaGround(ground, 2);
            bool covered = f.Data != null && TerrainPassability.WaterCovered(f.Data, f.LayerTypes, x, y);
            bool sea = f.Kind.Length == f.Width * f.Height ? f.Kind[y * f.Width + x] == TileKind.Water : f.IsWater(x, y);
            if (covered || sea) water = 1;
        }
        return new H5.Combat.ArenaGround(ground, water);
    }

    /// <summary>
    /// The passability record byte +0x1c of a tile inside the border (00990800 → 00c0ec20, fixed at world set-up): the
    /// terrain's second float grid (chunk 13) is not above 0 at vertex (x, y) and the four levels of the tile are 0
    /// (00c0e540; both with x, y clamped to the last tile).
    /// </summary>
    static bool DeepWaterTile(MapFloor f, int x, int y) =>
        f.Data is { } t && TerrainPassability.DeepWater(t, f.Index != 0, x, y);
}

public sealed partial class Adventure
{
    /// <summary>
    /// Shipwrecked Footman (data MinResource 1) / Peasant (0), rolled at map start as the exe's treasure
    /// roller does (FUN_00a82720, case TREASURE_SHIPWRECK) with r = 0..99 (world stream 1, FUN_008e7840 with min 0, max 99):
    /// Footman: r&lt;20 → 2000 gold; 20–49 minor, 50–94 major, 95–99 relic artifact.
    /// Peasant: r&lt;30 → 500 gold; 30–59 → 1000 gold; 60–94 minor, 95–99 relic artifact.
    /// </summary>
    void RollShipwreck(ObjState os, bool footman, int r)
    {
        string? cls;
        if (footman)
        {
            os.Amount = r < 20 ? 2000 : 0;
            cls = r < 20 ? null : r < 50 ? "ARTF_CLASS_MINOR" : r < 95 ? "ARTF_CLASS_MAJOR" : "ARTF_CLASS_RELIC";
        }
        else
        {
            os.Amount = r < 30 ? 500 : r < 60 ? 1000 : 0;
            cls = r < 60 ? null : r < 95 ? "ARTF_CLASS_MINOR" : "ARTF_CLASS_RELIC";
        }
        if (cls != null) os.ArtifactId = RandomArtifact(cls);
    }
}
