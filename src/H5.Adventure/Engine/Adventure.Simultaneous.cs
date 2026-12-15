using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

/// <summary>Two players' simultaneous-turn areas meet (CWorld slot 7, 009c2660).</summary>
public sealed record SimultaneousConflict(int AreaOwner, int Intruder, Tile At)
{
    /// <summary>The exe's debug log line (009c20a0).</summary>
    public override string ToString() =>
        $"Simultaneous Turns: area of player {AreaOwner} was intersected at {At.X} {At.Y} {At.Floor} by player {Intruder}";
}

// Simultaneous turns support (docs/rules/SIMULTANEOUS.md). The engine itself stays single-player-
// at-a-time; the network session switches CurrentPlayer between the humans of the phase.
public sealed partial class Adventure
{
    /// <summary>
    /// Optional turn order. Called with the player whose turn ends (or -1 after a new day began);
    /// returns the next player's index into <see cref="AdvState.Players"/>, or -1 to start a new day.
    /// Null keeps the map order.
    /// </summary>
    public Func<int, int>? TurnOrder { get; set; }

    /// <summary>
    /// Simultaneous turns' attack gate (00426b30, first test of the attack 00433440): returns true when an
    /// attack by <c>attacker</c> on a hero (<c>defenderHero</c>) or object/town (<c>defenderObject</c>) must not
    /// happen because the target's owner holds a combat or the target defends a running combat. A refused
    /// attack does nothing (the hero stays where its move stopped). Null: no gate.
    /// </summary>
    public Func<HeroState, int, int, bool>? AttackRefused { get; set; }

    bool Refused(HeroState attacker, int defenderHero, int defenderObject) =>
        AttackRefused?.Invoke(attacker, defenderHero, defenderObject) == true;

    /// <summary>
    /// The arrival's player test (008dce20, before the guard and the target): for a hero of a human player (player
    /// vf 0x184) the arrival does nothing when the player is not current (vf 0x44 ≠ 0), the move was ordered in another
    /// turn (the movable's +0x12c against CWorld +0x12c, vf 0xac), the world passes the turn at once (vf 0x1c8 =
    /// +0x184), or, with a turn time limit (vf 0x1bc), in the second network mode (vf 0x1dc = +0x185) or with less than
    /// 1000 ms of the player's time left (vf 0x1c4 = 0098e4e0). The engine's moves are whole commands of the current
    /// player, so only the time test can fail here; the session answers it. The steps already taken stay paid.
    /// Null: no test.
    /// </summary>
    public Func<HeroState, bool>? ArrivalRefused { get; set; }

    bool NoArrival(HeroState h) => ArrivalRefused?.Invoke(h) == true;

    /// <summary>
    /// The original's order (00998060 GiveTurnToNextPlayers): the human players that get a turn first, then the
    /// computer players, then a new day; "gets a turn" is FUN_0098e410 (<see cref="GetsTurn"/>), as in the map-order
    /// path. <paramref name="isHuman"/> tells which map players humans control.
    /// </summary>
    public int HumansFirstOrder(int endingIndex, Func<int, bool> isHuman)
    {
        var order = S.Players.Select((p, i) => (p, i)).Where(x => GetsTurn(x.p))
            .OrderBy(x => isHuman(x.p.Index) ? 0 : 1).ThenBy(x => x.i).Select(x => x.i).ToList();
        if (endingIndex < 0) return order.Count > 0 ? order[0] : -1;
        // The ending player may have just been eliminated: find its place in the full ordering.
        var full = S.Players.Select((p, i) => (p, i)).OrderBy(x => isHuman(x.p.Index) ? 0 : 1).ThenBy(x => x.i).Select(x => x.i).ToList();
        int pos = full.IndexOf(endingIndex);
        for (int k = pos + 1; k < full.Count; k++) if (GetsTurn(S.Players[full[k]])) return full[k];
        return -1;
    }

    /// <summary>The limit of a hero's area: max daily movement + the largest movement bonus (009c2660, RPGStats adventure +0x18..+0x2c).</summary>
    public int SimultaneousAreaLimit(HeroState h)
    {
        var adv = Db.Stats.Root.Element("adventure");
        int bonus = 0;
        foreach (var f in new[] { "VisitFountainOfYouthMovementBonus", "VisitRallyFlagMovementBonus", "VisitOasisMovementBonus", "VisitStablesMovementBonus", "LighthouseMaxSeaMovementBonus" })
            bonus = Math.Max(bonus, XmlHelpers.Int(adv, f, 0));
        return ComputeMaxMovePoints(h) + bonus;
    }

    /// <summary>
    /// Tiles a hero could reach with at most <paramref name="limit"/> movement points, with their cost
    /// (the pathfinder flood of FUN_00c08be0 as used by 009c20a0). Every tile that could end a move
    /// counts; the flood continues only through tiles a path may cross, and stops at guarded tiles.
    /// <paramref name="passGuards"/>: pathfinder mode 6 as 009c26ca sets it up (00c076d0 case 6: the guard ratio +0x58 on,
    /// no hero, pf +0x6c = 0): 009d19a0 notes a zone's guard (node +0x18) and walks on, so guards neither stop the flood
    /// nor are fought; 009d1700 refuses the cell of an army object (a neutral stack, a hero) for want of a hero to compare.
    /// GAP-details: the rest of mode 6's settings is this flood's (Town Portal / Vessel of Shalassa off as here); flight
    /// (pf +0x76) crosses the cells it may fly over the same way (Adventure.WaterWalk.cs); a town's garrison cell (an army object too) is not refused. Levitation (pf +0x77,
    /// Adventure.WaterWalk.cs): the flood crosses water as <see cref="FindPath"/> does; the water cells it crosses are
    /// not in the result (no move ends there).
    /// With <paramref name="attacks"/> (the AI's destination flood) a guarded tile also reaches the tile of a monster
    /// next to it, as <see cref="FindPath"/> routes an attack (a guarded step onto the target): the monster's own tile is
    /// then a destination at the cost of its cheapest guarded tile, where the move stops and the fight starts.
    /// </summary>
    public Dictionary<Tile, int> ReachableCosts(HeroState h, int limit, bool attacks = false, bool passGuards = false)
    {
        var f = Map.Floor(h.Pos.Floor);
        if (f == null) return new Dictionary<Tile, int> { [h.Pos] = 0 };
        if (!f.InBounds(h.Pos.X, h.Pos.Y)) return ReachableCostsSlow(h, limit, attacks, passGuards);
        // The same Dijkstra on pooled per-tile arrays (FloodScratch) with the tile tests memoised: the queue sees the same
        // operations in the same order, and the result lists the tiles in first-reached order as the dictionary did.
        var fs = FloodScratch.Rent(f.Width * f.Height);
        try
        {
            int w = f.Width, fl = h.Pos.Floor;
            var cost = new StepCoster(this, h);
            int start = h.Pos.Y * w + h.Pos.X;
            var order = new List<int> { start };
            bool flies = Flies(h) && !h.InBoat;
            int[]? wb = Lifted(h) ? new int[f.Width * f.Height] : null;
            bool[]? air = wb != null ? new bool[f.Width * f.Height] : null;
            int wbDay = wb != null ? LevitationDayMove(h) : 0;
            fs.Set(start, 0);
            var pq = fs.Queue;
            int seq = 0;
            pq.Enqueue(start, (0, seq++));
            while (pq.TryDequeue(out int ci, out var pri))
            {
                if (pri.Item1 > fs.Dist[ci]) continue;
                var cur = new Tile(ci % w, ci / w, fl);
                bool guarded = ci != start && !passGuards && fs.Guarded(ci, this, h, cur);
                if (ci != start && ((guarded && !attacks) || !fs.Cross(ci, this, h, cur))) continue;
                bool curWater = air != null && air[ci];
                foreach (var (dx, dy) in Dirs)
                {
                    var nx = cur.Offset(dx, dy);
                    if (!f.InBounds(nx.X, nx.Y)) continue;
                    if (guarded && MonsterAt(nx) == null && !EnemyGuardHeroAt(nx, cur, h)) continue;
                    if (passGuards && (MonsterAt(nx) != null || HeroAt(nx, h.Id) != null)) continue;
                    int ni = nx.Y * w + nx.X;
                    // Levitation: a water cell is crossed, not a move's end.
                    bool crossed = wb != null && f.IsWater(nx.X, nx.Y) && BoatAt(nx) == null && fs.Cross(ni, this, h, nx);
                    bool flown = false;
                    if (!crossed && !fs.Enter(ni, this, h, nx, nx))
                    {
                        // Flight (pf +0x76): a refused cell the flier may fly over (009d1c40).
                        if (!flies || !FlyOver(nx)) continue;
                        flown = crossed = true;
                    }
                    int gs = flown ? 0 : GarrisonStep(cur, nx, h, h.Pos);
                    if (gs < 0) continue;
                    // An attack from a guarded tile: the move ends there and the fight starts (DoMove), so the
                    // monster costs what its guarded tile costs.
                    int step = curWater && flies ? FlatStep(cur, nx) : guarded || gs > 0 ? 0 : cost.Cost(cur, nx, h.MovePoints - pri.Item1);
                    int nd = pri.Item1 + step;
                    if (nd > limit) continue;
                    int left = 0;
                    if (curWater)
                    {
                        if (wb![ci] < step || TownEntranceAt(nx) || flies && !crossed && ActiveCellAt(nx)) continue;
                        left = wb[ci] - step;
                    }
                    else if (crossed) left = wbDay - step;
                    if (fs.Has(ni)) { if (fs.Dist[ni] <= nd) continue; }
                    else order.Add(ni);
                    fs.Set(ni, nd);
                    if (wb != null) { wb[ni] = left; air![ni] = crossed; }
                    pq.Enqueue(ni, (nd, seq++));
                }
            }
            var dist = new Dictionary<Tile, int>(order.Count);
            foreach (int i in order)
                if (wb == null || i == start || !air![i] || fs.Enter(i, this, h, new Tile(i % w, i / w, fl), new Tile(i % w, i / w, fl)))
                    dist.Add(new Tile(i % w, i / w, fl), fs.Dist[i]);
            return dist;
        }
        finally { FloodScratch.Return(fs); }
    }

    /// <summary>The dictionary form of <see cref="ReachableCosts"/>, kept for a hero standing outside its floor.</summary>
    Dictionary<Tile, int> ReachableCostsSlow(HeroState h, int limit, bool attacks = false, bool passGuards = false)
    {
        var dist = new Dictionary<Tile, int> { [h.Pos] = 0 };
        var f = Map.Floor(h.Pos.Floor);
        if (f == null) return dist;
        var cost = new StepCoster(this, h);
        var pq = new PriorityQueue<Tile, (int, int)>();
        int seq = 0;
        pq.Enqueue(h.Pos, (0, seq++));
        while (pq.TryDequeue(out var cur, out var pri))
        {
            if (pri.Item1 > dist[cur]) continue;
            bool guarded = cur != h.Pos && !passGuards && GuardStops(cur, h);
            if (cur != h.Pos && ((guarded && !attacks) || !Passable(h, cur, new Tile(-1, -1, cur.Floor)))) continue;
            foreach (var (dx, dy) in Dirs)
            {
                var nx = cur.Offset(dx, dy);
                if (guarded && MonsterAt(nx) == null && !EnemyGuardHeroAt(nx, cur, h)) continue;
                if (passGuards && (MonsterAt(nx) != null || HeroAt(nx, h.Id) != null)) continue;
                if (!Passable(h, nx, nx)) continue;
                int gs = GarrisonStep(cur, nx, h, h.Pos);
                if (gs < 0) continue;
                int nd = guarded || gs > 0 ? pri.Item1 : pri.Item1 + cost.Cost(cur, nx, h.MovePoints - pri.Item1);
                if (nd > limit) continue;
                if (dist.TryGetValue(nx, out var od) && od <= nd) continue;
                dist[nx] = nd;
                pq.Enqueue(nx, (nd, seq++));
            }
        }
        return dist;
    }

    /// <summary>
    /// The conflict check (CWorld slot 7, 009c2660): marks the areas of the given human players'
    /// heroes and towns; returns the first tile marked by two different players, or an owned object
    /// standing in another player's area (009c2380). Null when the areas are disjoint.
    /// Read-only: the game state is left unchanged.
    /// </summary>
    public SimultaneousConflict? FindSimultaneousConflict(IReadOnlyCollection<int> humanPlayers)
    {
        bool Playing(int owner) => humanPlayers.Contains(owner) && S.Players.Find(p => p.Index == owner) is { Alive: true };
        var marks = new Dictionary<Tile, int>();
        SimultaneousConflict? Mark(int owner, IEnumerable<Tile> tiles)
        {
            foreach (var t in tiles)
            {
                if (marks.TryGetValue(t, out var o)) { if (o != owner) return new SimultaneousConflict(o, owner, t); }
                else marks[t] = owner;
            }
            return null;
        }

        // 1. Heroes: max daily movement plus the largest movement bonus.
        foreach (var h in S.Heroes.Where(h => h.Alive && Playing(h.Owner)))
            if (Mark(h.Owner, ReachableCosts(h, SimultaneousAreaLimit(h), passGuards: true).Keys) is { } c) return c;

        // 2. Towns: a hero hired there could move as far as the fastest hero of the pool.
        // TODO(exe): FUN_00ce78c0 reads CWorld+0x40's hero list; taken to be the hero pool.
        int savedId = S.NextHeroId;
        try
        {
            foreach (var t in S.Towns.Where(t => Playing(t.Owner)))
            {
                var entrance = EntranceOf(t);
                int limit = 0;
                HeroState? probe = null;
                foreach (var defId in S.HeroPool)
                    if (Heroes.TryGetValue(defId, out var def))
                    {
                        var hh = HeroFromDef(def, t.Owner, entrance);
                        int mp = ComputeMaxMovePoints(hh);
                        if (probe == null || mp > limit) { limit = mp; probe = hh; }
                    }
                probe ??= new HeroState { Owner = t.Owner, Pos = entrance, Town = t.Type };
                probe.Pos = entrance;
                if (Mark(t.Owner, ReachableCosts(probe, limit, passGuards: true).Keys) is { } c) return c;
            }
        }
        finally { S.NextHeroId = savedId; }

        // 3. Owned objects (towns, mines, dwellings…) standing in another player's area (009c2380).
        IEnumerable<(int Owner, MapObject O)> owned =
            S.Towns.Where(t => Playing(t.Owner)).Select(t => (t.Owner, O(t.Object)))
            .Concat(S.Objects.Values.Where(o => !o.Removed && Playing(o.Owner) && S.Town(o.Object) == null).Select(o => (o.Owner, O(o.Object))));
        foreach (var (owner, o) in owned)
            foreach (var t in o.BlockedTiles.Concat(o.ActiveTiles).Append(o.Pos))
                if (marks.TryGetValue(t, out var m) && m != owner) return new SimultaneousConflict(m, owner, t);
        return null;
    }
}
