using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

// Water walking (Boots of Levitation). H5_Game.exe:
//  - the hero's movement type, CHero vf 0x108 = 00b4bcd0: 2 with ANGEL_WINGS worn (00ca6680(0x1e) on the worn set vf
//    0x74), else 4 with BOOTS_OF_LEVITATION (0x36), else 0; vf 0x104 = 00b4bd10: 1 while in a ship (+0x178 = 1), else
//    vf 0x108. The pathfinder settings 00ceb190 take +0x56 = wings, +0x57 = boots and not wings (pf +0x76 / +0x77).
//  - the day's movement of a type, vf 0xf8 = 00b4bc50: +0x130 land, +0x134 sea (type 1), +0x138 for types 2 and 4 — the
//    third value of 00b4dd40: the base after the specialization, × 1.5 in the WEEK_OF_FLAME only (00bcdc30 type 2); no
//    Logistics, no Boots of Speed, no stables. vf 0xfc = vf 0xf8(vf 0x104) is the day's refill.
//  - the walked step, 008da460: 00ca9a70 with the mode vf 0x104, and every mode but 0 costs 100 (141 diagonal) — a
//    levitating hero pays the flat price on land too. The search 00c07f80 prices a walking node with mode 0 (the ground).
//  - the search 00c07f80 (node not in a ship, pf +0x77): a water cell (kind +8 = 2) without a ship (009d1310) is entered
//    when 009d1410 lets it; the node loses "may end a move" (0x200) and, coming from land, gets flag 0x10 and the
//    movement left w4 = the day's movement of the type (pf +0x48) − the step; a step from a node that may not end a move
//    needs w4 ≥ its cost (no new day), so a crossing fits in one full day; 009d1510 (enterable, not water) clears 0x10;
//    a town's entrance (cell +0x10 = 3) is not entered from a node that may not end a move.
//  - the route query 00ceb710 (types 2 and 4): no route to a water cell without an object, nor to a hero in a ship.
//  - the route cut 00ceb000 → 00ceadc0 (types 2 and 4; from the click 005cf310, the AI 00868f70 / 0086b6d0, 008db370,
//    008dc800): the steps are priced with the type's mode from the movement points; at the first step they do not cover
//    the route ends on the last cell where a move may end (00ce9fa0: an object's active cell +0x10 = 2, a land cell
//    kind 1 that is not an object's blocked cell, an object's passable cell kind 4); a route of one cell is dropped
//    (00ca3320).
// Flight (Angel Wings, type 2, pf +0x76), the same search 00c07f80:
//  - a cell 009d1410 refuses (blocked terrain, an object's blocked cell, the edge) — or water without a ship (kind 2,
//    009d1310) — is entered as a node with flag 8 that may not end a move when 009d1c40 lets it be flown over: not the
//    map's edge (kind 5), not an object's blocked cell (+0x10 = 1) whose object's shared record has FlyPassable (+0xcd,
//    read by 00a07e70) false. From a node without flag 8 onto a refused cell: w4 = the type's day (pf +0x48) − the step
//    (00c08522); onto water: w4 as for any step (the parent's w4 − the step, a new day when short and the parent may
//    end a move). A step from a flag-8 node is priced with mode 2 (flat 100 / 141, 00ca9a70) and needs w4 ≥ its cost.
//  - a flag-8 node stepping onto a cell 009d1510 accepts (enterable, not water) lands: flag 8 cleared; not onto a town's
//    entrance (+0x10 = 3) nor an object's active cell (+0x10 = 2) from a node that may not end a move (00c0870a).
//  GAP-details: a guarded cell (009d19a0) and an army object's cell (009d1700) also become flag-8 nodes for a flier in
//    the exe (00c0851d → 00c08522): ours keeps them as for a walker; the provider test 004e9280 on landing and the
//    secondary queue of flag 0x40 (settings +0x56) are not decoded. FindPath / ReachableCosts (no per-node day) give a
//    flight over water from land the type's full day, as for levitation.
public sealed partial class Adventure
{
    const string BootsOfLevitation = "BOOTS_OF_LEVITATION", AngelWings = "ANGEL_WINGS";

    /// <summary>Settings +0x57 (00ceb190): Boots of Levitation worn and no Angel Wings; acts on nodes that are not in a ship.</summary>
    public bool WaterWalks(HeroState h) => h.Artifacts.Contains(BootsOfLevitation) && !h.Artifacts.Contains(AngelWings);

    /// <summary>Settings +0x56 (00ceb190): Angel Wings worn (00b4bcd0: 00ca6680(0x1e)); acts on nodes that are not in a ship.</summary>
    public bool Flies(HeroState h) => h.Artifacts.Contains(AngelWings);

    /// <summary>Hero vf 0x104 (00b4bd10): 1 in a ship, 2 flying, 4 levitating, else 0.</summary>
    public int MoveType(HeroState h) => h.InBoat ? 1 : Flies(h) ? 2 : WaterWalks(h) ? 4 : 0;

    /// <summary>Movement types 2 and 4 (00ceb710, 00ceb000): a hero whose route may cross cells where no move ends.</summary>
    bool Lifted(HeroState h) => !h.InBoat && (Flies(h) || WaterWalks(h));

    Dictionary<Tile, bool>? _flyBlockers;

    /// <summary>
    /// 009d1c40: a cell a flier may cross — not the map's edge (kind 5), and not an object's blocked cell (+0x10 = 1) whose
    /// shared record's FlyPassable (+0xcd) is false.
    /// </summary>
    public bool FlyOver(Tile t)
    {
        var f = Map.Floor(t.Floor);
        if (f == null || !f.InBounds(t.X, t.Y)) return false;
        int i = t.Y * f.Width + t.X;
        if (f.Kind.Length == f.Width * f.Height && f.Kind[i] == TileKind.Edge) return false;
        if (_flyBlockers == null)
        {
            var d = new Dictionary<Tile, bool>();
            foreach (var o in Map.Objects)
            {
                var active = new HashSet<Tile>(o.ActiveTiles);
                foreach (var b in o.BlockedTiles)
                    if (!active.Contains(b)) d[b] = d.GetValueOrDefault(b) || !o.Shared.FlyPassable;
            }
            _flyBlockers = d;
        }
        return !_flyBlockers.GetValueOrDefault(t);
    }

    /// <summary>The flat price of movement types 1, 2 and 4 (00ca9a70): 100, 141 diagonally.</summary>
    static int FlatStep(Tile a, Tile b) => a.X != b.X && a.Y != b.Y ? 141 : 100;

    /// <summary>An object's active cell (+0x10 = 2): a flier does not land on one from a node that may not end a move.</summary>
    bool ActiveCellAt(Tile t)
    {
        if (ActionAt(t) is { } l)
            foreach (int o in l)
                if (!(S.Objects.TryGetValue(o, out var os) && os.Removed)) return true;
        return false;
    }

    /// <summary>
    /// 00ce9fa0: a cell where a levitating hero's move may end — an object's active cell (+0x10 = 2), a land cell (kind 1)
    /// that is not an object's blocked cell (+0x10 ≠ 1; a town's entrance, +0x10 = 3, counts by its kind), or an object's
    /// passable cell (kind 4).
    /// </summary>
    public bool MayEndMoveAt(Tile t)
    {
        var f = Map.Floor(t.Floor);
        if (f == null || !f.InBounds(t.X, t.Y)) return false;
        int i = t.Y * f.Width + t.X;
        if (ActionAt(t) is { } l)
            foreach (int o in l)
                if (!(S.Objects.TryGetValue(o, out var os) && os.Removed) && O(o).Kind != ObjectKind.Town) return true;
        if (i < f.ObjectBlocked.Length && f.ObjectBlocked[i]) return false;
        if (f.Kind.Length == f.Width * f.Height) return f.Kind[i] is TileKind.Land or TileKind.ObjectPassable;
        return !f.IsWater(t.X, t.Y) && !f.IsBlocked(t.X, t.Y);
    }

    /// <summary>
    /// 00ceadc0: the index of the last route cell a levitating hero walks to with his movement points — the whole route
    /// when they cover it, else the last cell before the unpaid step where a move may end (0: no move).
    /// </summary>
    public int LevitationRouteEnd(HeroState h, IReadOnlyList<Tile> path)
    {
        int left = h.MovePoints, last = 0;
        for (int i = 1; i < path.Count; i++)
        {
            int cost = StepCost(h, path[i - 1], path[i], left);
            if (left < cost) return last;
            if (MayEndMoveAt(path[i])) last = i;
            left -= cost;
        }
        return path.Count - 1;
    }

    /// <summary>A town's entrance (cell +0x10 = 3, 00990bc0): not entered from a node that may not end a move (00c07f80).</summary>
    bool TownEntranceAt(Tile t)
    {
        if (ActionAt(t) is { } l)
            foreach (int o in l)
                if (O(o).Kind == ObjectKind.Town) return true;
        return false;
    }

    /// <summary>The day's movement of the flying / levitating type (pf +0x48 = vf 0xf8(2 / 4)).</summary>
    int LevitationDayMove(HeroState h)
    {
        bool was = h.InBoat;
        h.InBoat = false;
        try { return ComputeMaxMovePoints(h); }
        finally { h.InBoat = was; }
    }

    /// <summary>
    /// A water cell a levitating hero's route may cross (00c07f80: kind 2, no ship 009d1310, enterable 009d1410, nothing to
    /// meet on it).
    /// </summary>
    bool LevitationCrosses(HeroState h, MapFloor f, Tile t) =>
        f.IsWater(t.X, t.Y) && BoatAt(t) == null && Passable(h, t, new Tile(-1, -1, t.Floor));
}
