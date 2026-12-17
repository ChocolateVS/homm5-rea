namespace H5.Combat;

// Movement and geometry. The movement search follows H5_Game.exe (pathfinder FUN_00c536f0 →
// FUN_00c52cc0 setup, FUN_00b5f0d0 search, FUN_00b5ed00 path): 8-connected, integer step costs
// 2 orthogonal / 3 diagonal against a budget of 2 × speed, only the entered cell is tested (no
// corner rule), flyers search an empty board. Octile (100/141) stays as a generic distance metric.
public sealed partial class Battle
{
    public const int OrthCost = 100, DiagCost = 141;

    /// <summary>Movement step costs (FUN_00b5f0d0: step = ((dx &amp; dy) &amp; 1) + 2) and budget per speed point (FUN_00c52cc0).</summary>
    public const int MoveOrth = 2, MoveDiag = 3, MoveBudgetPerSpeed = 2;

    /// <summary>Movement cost between two cells on an empty board: 2·max(dx,dy) + min(dx,dy).</summary>
    public static int MoveDistance(Cell a, Cell b)
    {
        int dx = Math.Abs(a.X - b.X), dy = Math.Abs(a.Y - b.Y);
        return MoveOrth * Math.Max(dx, dy) + (MoveDiag - MoveOrth) * Math.Min(dx, dy);
    }

    /// <summary>Neighbour order of the exe's search (dx,dy table @00f757c8): N, S, W, E, NE, SE, NW, SW.</summary>
    public static readonly Cell[] MoveDirs =
    {
        new(0, -1), new(0, 1), new(-1, 0), new(1, 0), new(1, -1), new(1, 1), new(-1, -1), new(-1, 1),
    };

    public static int Octile(Cell a, Cell b)
    {
        int dx = Math.Abs(a.X - b.X), dy = Math.Abs(a.Y - b.Y);
        return OrthCost * Math.Max(dx, dy) + (DiagCost - OrthCost) * Math.Min(dx, dy);
    }

    /// <summary>Gap between two footprints in Chebyshev metric (0 = overlapping/adjacent-touching, 1 = adjacent).</summary>
    public static int Distance(Unit a, Cell aPos, Unit b, Cell bPos)
    {
        int dx = Gap(aPos.X, aPos.X + a.Size - 1, bPos.X, bPos.X + b.Size - 1);
        int dy = Gap(aPos.Y, aPos.Y + a.Size - 1, bPos.Y, bPos.Y + b.Size - 1);
        return Math.Max(dx, dy);
    }

    static int Gap(int a0, int a1, int b0, int b1) => b0 > a1 ? b0 - a1 : a0 > b1 ? a0 - b1 : 0;

    public static int Distance(Unit a, Unit b) => Distance(a, a.Pos, b, b.Pos);
    public static bool AreAdjacent(Unit a, Unit b) => Distance(a, b) <= 1;
    public static bool AdjacentAt(Unit a, Cell aPos, Unit b) => Distance(a, aPos, b, b.Pos) <= 1;

    /// <summary>
    /// Squared Euclidean distance between the nearest cells of two footprints (exe 00b3c690/00b3c7a0),
    /// used by the shooting range penalty and Precise Shot.
    /// </summary>
    public static int NearestCellDistanceSq(Unit a, Unit b)
    {
        int dx = Gap(a.Pos.X, a.Pos.X + a.Size - 1, b.Pos.X, b.Pos.X + b.Size - 1);
        int dy = Gap(a.Pos.Y, a.Pos.Y + a.Size - 1, b.Pos.Y, b.Pos.Y + b.Size - 1);
        return dx * dx + dy * dy;
    }

    /// <summary>Euclidean centre distance.</summary>
    public static double CenterDistance(Unit a, Unit b)
    {
        var (ax, ay) = a.Center; var (bx, by) = b.Center;
        return Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));
    }

    bool CellBlocked(Cell c, Unit mover)
    {
        if (!S.InBounds(c)) return true;
        if (S.Obstacles.Contains(c)) return true;
        if (GateBlocks(c, mover)) return true;
        foreach (var o in S.Units)
            if (o.Id != mover.Id && o.Alive && !o.OffField && !o.IsWarMachine && o.Occupies(c)) return true;
        return false;
    }

    public bool Fits(Unit u, Cell p)
    {
        foreach (var c in u.CellsAt(p)) if (CellBlocked(c, u)) return false;
        return true;
    }

    public bool CanMove(Unit u) =>
        !u.IsWarMachine && !u.IsObject && !IsEntangled(u) && !u.HasEffect("SPELL_BLIND") && !u.HasEffect(H5.Combat.Fx.Sleep)
        && !u.HasEffect(H5.Combat.Fx.MoatRoots);

    /// <summary>
    /// The unit's vf 0x274 (thunk 008ae900 → FUN_00a6df20), called when it starts a move (00a66050), dies (008a6e20 at
    /// 008a72c6) or is put elsewhere (Teleport 0097dc0f, 00a5ec60, 00985d55, …): a stack with ENTANGLING_ROOTS (0x31) lets
    /// go of every stack it holds (vf 0x268(0xac) on each, its links cleared), and a stack held by roots (effect 0xac)
    /// drops them and its links. Also after Teleport (0097dc0f) and Summon Other (00985d55); runs go through the move (00a5eba0 / 00a66050). The adjacency test of <see cref="IsEntangled"/> stands in for the callers not traced (00862f60, 009ab040).
    /// </summary>
    void ReleaseRoots(Unit u)
    {
        if (HasAbilityNow(u, Ab.EntanglingRoots))
            foreach (var v in S.Units)
                if (v.GetEffect(H5.Combat.Fx.Entangled)?.SourceUnit == u.Id) RemoveEffect(v, H5.Combat.Fx.Entangled);
        if (u.HasEffect(H5.Combat.Fx.Entangled)) RemoveEffect(u, H5.Combat.Fx.Entangled);
    }

    bool IsEntangled(Unit u) =>
        u.GetEffect(H5.Combat.Fx.Entangled) is { } e && S.Unit(e.SourceUnit) is { Alive: true } src && AreAdjacent(u, src);

    /// <summary>All top-left positions the unit can end a move on this turn, with path costs.</summary>
    public Dictionary<Cell, int> Reachable(Unit u) => ReachableWithPaths(u).ToDictionary(kv => kv.Key, kv => kv.Value.Cost);

    Dictionary<Cell, (int Cost, Cell Prev)> ReachableWithPaths(Unit u)
    {
        var result = new Dictionary<Cell, (int Cost, Cell Prev)>();
        if (!CanMove(u)) return result;
        int budget = SpeedOf(u) * MoveBudgetPerSpeed;
        if (u.Flying)
        {
            for (int x = 0; x <= S.Width - u.Size; x++)
            for (int y = 0; y <= S.Height - u.Size; y++)
            {
                var p = new Cell(x, y);
                if (p == u.Pos) continue;
                // Flyers: the same search on a board without obstacles (FUN_00b3f120 with the flyer flag), so the
                // reach is the empty-board distance; the landing footprint must be free.
                int cost = MoveDistance(u.Pos, p);
                if (cost <= budget && Fits(u, p)) result[p] = (cost, u.Pos);
            }
            return result;
        }
        var (dist, prev) = MoveSearch(u, budget);
        foreach (var (c, cost) in dist)
            if (c != u.Pos) result[c] = (cost, prev[c]);
        return result;
    }

    /// <summary>
    /// The exe's walker search (FUN_00b5f0d0) from the unit's cell: costs and parents of every cell reached within
    /// <paramref name="budget"/> (negative = unlimited, the AI's whole-path mode of FUN_00c52cc0).
    /// <paramref name="moatStop"/>: FUN_00c52cc0 sets the search mode (+0x10) to 2 for a walker (vf 0x190 false) whose
    /// owner's vf 0xac is true (the attacker) unless it is called with mode 2; in mode 2 a popped cell carrying the
    /// stop flag 0x1000000 is not expanded unless it is the start cell — it can be entered, the path ends there. The
    /// flag is the second bitmap of FUN_00b5ebd0, built by FUN_00b3cf30: FUN_0085b370 marks the cells (vf 0x14) of
    /// every field zone of kind 1 or 2 that vf 0x18(0, 0) lets through — the moat's cell list (kind 1, 00c51b10) and
    /// its mines (kind 2, one per moat cell, 00c51a10), both made by FUN_0085c7f0 — the stack's own cells (vf 0xc4)
    /// are cleared and FUN_00b3efb0 widens the rest by the stack's size.
    /// </summary>
    public (Dictionary<Cell, int> Dist, Dictionary<Cell, Cell> Prev) MoveSearch(Unit u, int budget, bool moatStop = true)
    {
        HashSet<Cell>? stop = null;
        if (moatStop && !u.Flying && u.Side == 0 && S.Siege is { Moat.Count: > 0 } sg)
        {
            stop = new HashSet<Cell>(ActiveMoatCells(sg));
            stop.ExceptWith(u.CellsAt(u.Pos));
        }
        // FUN_00b5f0d0: Dijkstra with FIFO cost buckets; neighbours in MoveDirs order; a cell takes a new parent
        // only on a strictly cheaper cost (first found wins ties); only the entered footprint is tested.
        var dist = new Dictionary<Cell, int> { [u.Pos] = 0 };
        var prev = new Dictionary<Cell, Cell>();
        var buckets = new SortedDictionary<int, Queue<Cell>> { [0] = new Queue<Cell>(new[] { u.Pos }) };
        while (buckets.Count > 0)
        {
            var first = buckets.First();
            var cur = first.Value.Dequeue();
            if (first.Value.Count == 0) buckets.Remove(first.Key);
            int cost = first.Key;
            if (cost > dist[cur]) continue;
            if (stop != null && cur != u.Pos && u.CellsAt(cur).Any(stop.Contains)) continue;
            foreach (var d in MoveDirs)
            {
                var n = cur + d;
                int nc = cost + (d.X != 0 && d.Y != 0 ? MoveDiag : MoveOrth);
                if (budget >= 0 && nc > budget) continue;
                if (dist.TryGetValue(n, out var old) && old <= nc) continue;
                if (!Fits(u, n)) continue;
                dist[n] = nc;
                prev[n] = cur;
                if (!buckets.TryGetValue(nc, out var q)) buckets[nc] = q = new Queue<Cell>();
                q.Enqueue(n);
            }
        }
        return (dist, prev);
    }

    /// <summary>The moat cells whose field is active for an attacker: all of a plain moat; a mine moat's unspent mines
    /// (00c50ef0: a spent mine is not marked by FUN_0085b370, so it neither stops nor is triggered again).</summary>
    internal IEnumerable<Cell> ActiveMoatCells(SiegeState sg) =>
        Db.Moats.TryGetValue(sg.Town, out var m) && m.Mines.Count > 0 ? sg.Moat.Where(c => !sg.SpentMines.Contains(c)) : sg.Moat;

    /// <summary>The cells a stack newly covers at each step of a path (FUN_0085bbf0: the step's cells minus the previous
    /// step's), in step order.</summary>
    internal static List<Cell> NewCellsPerStep(Unit u, List<Cell> path)
    {
        var r = new List<Cell>();
        for (int i = 1; i < path.Count; i++)
        {
            var old = u.CellsAt(path[i - 1]).ToHashSet();
            foreach (var c in u.CellsAt(path[i])) if (!old.Contains(c) && !r.Contains(c)) r.Add(c);
        }
        return r;
    }

    List<Cell> PathTo(Unit u, Cell to)
    {
        var r = ReachableWithPaths(u);
        if (!r.ContainsKey(to)) return new List<Cell>();
        if (u.Flying) return new List<Cell> { u.Pos, to };
        var path = new List<Cell> { to };
        var cur = to;
        while (cur != u.Pos) { cur = r[cur].Prev; path.Add(cur); }
        path.Reverse();
        return path;
    }

    static int Steps(List<Cell> path, bool flying) =>
        path.Count < 2 ? 0 : flying ? Math.Max(Math.Abs(path[0].X - path[^1].X), Math.Abs(path[0].Y - path[^1].Y)) : path.Count - 1;

    /// <summary>Moves a unit along a validated path, applying mines/firewalls, and records walked cells.</summary>
    List<Cell> MoveUnit(Unit u, Cell to) => MoveAlong(u, PathTo(u, to));

    /// <summary>Moves a unit along the given path (the move routine FUN_00a66050), as <see cref="MoveUnit"/>.</summary>
    List<Cell> MoveAlong(Unit u, List<Cell> path)
    {
        if (path.Count < 2) return path;
        ReleaseRoots(u);   // 00a660ac: the mover's vf 0x274 before it walks
        path = ApplySnares(u, path);
        var to = path[^1];
        if (path.Count < 2) return path;
        int steps = Steps(path, u.Flying);
        var from = u.Pos;
        u.Pos = to;
        u.CellsWalked = steps;
        if (steps > 0) u.AgilityCells = steps;   // exe FUN_00a66050: SPELL_ABILITY_AGILITY = path cells walked
        u.HasMovedFromStart = true;
        Emit(new Moved(u.Id, path, u.Flying));
        // No rage for moving: nothing in the exe reads DemonRage MoveRP (+0x48).
        var eh = Enemy(u.Side);
        // Corrupted Soil: damage each time an enemy stack moves (p.109); flyers are exempt (exe FUN_00a61a60).
        if (SoilBurnDamage(u) is > 0 and var soil)
            DealDamage(u, soil, Actor.Hero(1 - u.Side), AttackKind.Spell, "SOIL_BURN");
        // Fields entered along the way (flyers only touch the landing cells).
        var touched = u.Flying ? u.CellsAt(to).ToList() : path.Skip(1).SelectMany(p => u.CellsAt(p)).Distinct().ToList();
        EnterFields(u, touched);
        if (u.Alive) EnterMoat(u, NewCellsPerStep(u, u.Flying ? new List<Cell> { from, to } : path));
        RecomputeInvisibility(u, from);
        return path;
    }

    /// <summary>
    /// The unit's position setter FUN_00a6d610 (callers: the move / teleport / damage / heal routines): before and after
    /// it stores the new cell it lists the units next to the old and the new footprint (FUN_00b3d560(cell, 1, 0, 1) and
    /// (cell, 0, 0, 1), both sides, 00a6d64c..00a6d73e) and calls each one's recompute vf 0x218 (00a6d75f, thunk 008aecd0 →
    /// FUN_008a4b70), then its own (00a6d787). 008a4b70 removes Invisibility (vf 0x270(0x13d)) from an invisible stack
    /// (state 2) with an enemy neighbour — so a stack that did not move loses it when an enemy is put next to it. The
    /// order of the neighbour list is FUN_00b3d560's (taken: the unit list's; each removal happens once either way).
    /// </summary>
    void RecomputeInvisibility(Unit u, Cell from)
    {
        var probe = new Unit { Id = -1, Size = u.Size, Pos = from };
        foreach (var n in S.Units.Where(n => n.Id != u.Id && n.Alive && !n.OffField
                     && (AreAdjacent(n, u) || AreAdjacent(n, probe))).ToList().Append(u))
            if (n.HasEffect(H5.Combat.Fx.Invisible) && S.LivingOf(1 - n.Side).Any(e => !e.OffField && AreAdjacent(n, e)))
                RemoveEffect(n, H5.Combat.Fx.Invisible);
    }

    /// <summary>
    /// The field objects a unit touches on these cells act on it (exe FUN_00a5a480 → FUN_0085bfe0 over the combat's
    /// area objects, then the spent ones are dropped, FUN_0085c390): a hostile mine goes off, a Firewall burns.
    /// </summary>
    void EnterFields(Unit u, List<Cell> touched)
    {
        foreach (var f in S.Fields.ToList())
        {
            if (!u.Alive) break;
            if (!f.Cells.Any(touched.Contains)) continue;
            if (f.Kind == "MINE" && f.Side != u.Side)
            {
                S.Fields.Remove(f);
                Emit(new FieldChanged(f.Id, f.Kind, f.Cells, true));
                DealSpellDamage(u, Db.Spell("SPELL_LAND_MINE")!, f.Damage, f.Side, ignoreResist: false);
            }
            else if (f.Kind == "FIREWALL")
                FirewallHit(u, f);
        }
    }

    string? DoMove(MoveCmd c)
    {
        if (CheckActive(c, c.UnitId, out var u) is { } err) return err;
        if (!CanMove(u)) return "unit cannot move";
        if (!Reachable(u).ContainsKey(c.To)) return "destination not reachable";
        RideByAttack(u, MoveUnit(u, c.To));   // the move routine FUN_00a66050, not forced: ride-by victims on any move
        EndAction(u.Id, 0);
        return null;
    }

    /// <summary>Positions from which <paramref name="u"/> can melee <paramref name="t"/> this turn (including staying put).</summary>
    public List<Cell> AttackPositions(Unit u, Unit t)
    {
        var list = new List<Cell>();
        if (AdjacentAt(u, u.Pos, t)) list.Add(u.Pos);
        foreach (var p in Reachable(u).Keys)
            if (AdjacentAt(u, p, t)) list.Add(p);
        return list;
    }

    void Teleport(Unit u, Cell to)
    {
        var from = u.Pos;
        u.Pos = to;
        u.HasMovedFromStart = true;
        Emit(new Teleported(u.Id, from, to));
        RecomputeInvisibility(u, from);
    }

    /// <summary>Nearest free position for a unit footprint, searching outward from a cell.</summary>
    Cell? NearestFree(Unit u, Cell around)
    {
        Cell? best = null; int bestD = int.MaxValue;
        for (int x = 0; x <= S.Width - u.Size; x++)
        for (int y = 0; y <= S.Height - u.Size; y++)
        {
            var p = new Cell(x, y);
            if (!Fits(u, p)) continue;
            int d = Octile(p, around);
            if (d < bestD) { bestD = d; best = p; }
        }
        return best;
    }
}
