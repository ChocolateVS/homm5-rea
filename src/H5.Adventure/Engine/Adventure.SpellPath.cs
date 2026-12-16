using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>Instant Travel inputs of the pathfinder settings (exe FUN_00ceb190, settings at pathfinder +0x20).</summary>
/// <param name="Enabled">settings +0x36: the hero knows SPELL_DIMENSION_DOOR (0x32, hero vf 0xdc) and may cast it (vf 0x154).</param>
/// <param name="MoveCost">settings +0x38: hero vf 0xfc / 2 (half the day's movement).</param>
/// <param name="Count">settings +0x3c: (mana − 20) / spell cost (FUN_00a34740), at least 0.</param>
/// <param name="StartCostLimit">settings +0x68: AI/Adventure DimDoorStartCostLimit (block +0x228); ≤ 0 means no limit.</param>
/// <param name="TownPortal">settings +0x34 (pf +0x54): the hero knows SPELL_TOWN_PORTAL (0x33), may cast it and is not at sea.</param>
/// <param name="LandDayMove">settings +0x28 (pf +0x48): the day's land movement (hero vf 0xf8 of the move type), the Town Portal start's w4.</param>
/// <param name="SummonBoat">settings +0x35 (pf +0x55): the hero knows SPELL_SUMMON_BOAT (0x31), may cast it and is not at sea.</param>
public readonly record struct DimensionDoorSettings(bool Enabled, int MoveCost, int Count, int StartCostLimit,
                                                    bool TownPortal = false, int LandDayMove = 0, bool SummonBoat = false);

/// <summary>One node of a flood route (exe 0x40-byte node: w0 position, w1 flags, w2 cost, w3 priority).</summary>
/// <param name="Cost">w2: movement cost from the start; an Instant Travel landing keeps its origin's cost.</param>
/// <param name="Priority">w3: the queue key (cost plus the 500 landing penalty and the spell's movement cost).</param>
/// <param name="CanStop">w1 bit 0x200 (P).</param>
/// <param name="Action">w1 bit 0: the node's tile holds an object (FUN_00c072d0).</param>
/// <param name="Landing">w1 bit 0x4000000: reached by Instant Travel.</param>
/// <param name="Casts">w1 bits 15..22: Instant Travel starts on the way (at most 10).</param>
/// <param name="Portal">w1 bit 0x20: the route starts with Town Portal (set on the portal start node, inherited by every step from it).</param>
/// <param name="Summon">w1 bit 0x2000000: the step onto water that needs Vessel of Shalassa.</param>
/// <param name="Late">w1 bit 0x800000: w2 exceeds the hero's movement points (00c09d90: pf +0x50 &lt; w2).</param>
/// <param name="Ship">w1 bit 0x1000000: a ship is built on a slipway on the way (set on that step, inherited by every later one).</param>
/// <param name="State">The node's tuple (node +0x20) state: the guards on the way merged by 009d19a0 / 009d1700 (AI mode 1).</param>
/// <param name="Value">The node's tuple value (node +0x28).</param>
/// <param name="DangerState">The node's danger tuple (node +0x30, 00c09d90): −1 on a tile of the danger map (pf +0xc) above 0, else 0.</param>
/// <param name="DangerValue">The danger tuple's value (node +0x38): −danger there, else 0.</param>
public readonly record struct FloodNode(Tile Tile, int Cost, int Priority, bool CanStop, bool Action, bool Boat, bool Landing, int Casts,
                                        bool Portal = false, bool Summon = false, bool Late = false, bool Ship = false, int State = 0, long Value = 0,
                                        int DangerState = 0, long DangerValue = 0);

/// <summary>
/// The AI destination flood's extras (pathfinder mode 1 from 0086c010): the destination evaluator (pf +0x94 = AI +0xc8,
/// value pool 00bc5740) applied to the guards on the way, and the slipways of the boat provider (pf +0xa4 = AI +0xd8, vf 0).
/// </summary>
/// <param name="Guard">(state, value) of fighting a neutral stack, as the destination value gives it.</param>
/// <param name="Slipways">Water tiles where the player can have a ship built now, with the shipyard / town object (00bcbd80).</param>
/// <param name="Danger">The danger map (pf +0xc = AI +0xc4, 00c27740 filled by 00872620): its value per tile (vf 0), absent = 0; null = none.</param>
public sealed record AiFloodSettings(Func<MapObject, (int State, long Value)> Guard, IReadOnlyDictionary<Tile, int> Slipways,
                                     IReadOnlyDictionary<Tile, int>? Danger = null);

/// <summary>Result of <see cref="Adventure.SpellFlood"/>: the best node of every reached tile and its parent tile.</summary>
public sealed class SpellFloodResult
{
    public required Tile Start { get; init; }
    public Dictionary<Tile, FloodNode> Nodes { get; } = new();
    public Dictionary<Tile, Tile> Parent { get; } = new();

    public Dictionary<Tile, int> Costs() => Nodes.ToDictionary(kv => kv.Key, kv => kv.Value.Cost);

    /// <summary>Route from the start to <paramref name="target"/> (exe FUN_00c07360 walks the parents), or null.</summary>
    public List<FloodNode>? Route(Tile target)
    {
        if (!Nodes.ContainsKey(target)) return null;
        var r = new List<FloodNode>();
        var t = target;
        for (int guard = 0; guard <= Nodes.Count; guard++)
        {
            r.Add(Nodes[t]);
            if (t == Start) { r.Reverse(); return r; }
            if (!Parent.TryGetValue(t, out t)) return null;
        }
        return null;
    }
}

public sealed partial class Adventure
{
    /// <summary>Instant Travel radius: dx² + dy² ≤ 64 on one floor (exe 008652f0 case 0x32 "&lt; 0x41"; flood 00c09d90 "0x40 &lt;").</summary>
    public const int DimensionDoorRadiusSq = 64;

    /// <summary>Exe pathfinder neighbour order (DAT_00f757c8): N, S, W, E, NE, SE, NW, SW; index &gt; 3 is diagonal.</summary>
    static readonly (int dx, int dy)[] FloodDirs = { (0, -1), (0, 1), (-1, 0), (1, 0), (1, -1), (1, 1), (-1, -1), (-1, 1) };

    sealed class FNode
    {
        public Tile T, Origin;
        public bool Layer, CanStop, Action, Landing, Portal, Root, Boat, Summon, Ship, Air;
        public int W2, W3, W4, Casts, State, DState;
        public long Value, DValue;
        public Tile? Parent, G18;
    }

    /// <summary>
    /// The pathfinder flood with Instant Travel edges (exe FUN_00c08890 loop, expansion FUN_00c07f80, insert FUN_00c09d90),
    /// for a computer hero (00ceb670 → 00ceb190 with the spell flag 1).
    /// Walking steps add their cost to both cost (w2) and priority (w3); the queue pops the lowest priority.
    /// When a step from a node P (w1 0x200, not 4) to a neighbour is blocked and the settings allow the spell
    /// (+0x56) and the node's cost is within DimDoorStartCostLimit (+0x88, when &gt; 0), the neighbour enters the
    /// spell layer (w1 0x40, its own grid +0xb4) with priority + the spell's movement cost (+0x58) and one more cast
    /// (bits 15..22, refused past 10); the origin is the node it started from (w5). Layer nodes spread to all 8
    /// neighbours for free while dx² + dy² to the origin is ≤ 64; a layer tile already reached keeps its node when
    /// that has fewer casts or an origin at most as far. A popped layer node that is not the origin and passes the
    /// landing check (FUN_008649f0) yields a normal node: the origin's cost, its own priority + 500, flags
    /// 0x4000200 (P, landing) and the origin as parent. A main-grid tile keeps the node with the lower priority and
    /// nodes whose cost exceeds the limit are dropped (00c09d90: +0x40 &lt; cost, when &gt; 0).
    /// Town Portal (00c08be0, pf +0x54): each entry of the start list pf +0x98 (filled by 0086c010 from AI +0xcc via
    /// 00868560: the town 00865170 → 00ccf6e0 picks, i.e. <see cref="PortalTown"/>, when its hero slot is free, 008648b0)
    /// becomes a second start node: a copy of the hero's node at the town's tile with flag 0x20 (inherited by every
    /// step from it), parent the hero's tile, cost w2 = the hero's movement points (start w4), priority w3 = that +
    /// land day move (+0x48) + 200 + (entries − 1) · 500, w4 = land day move; it expands like the hero's node.
    /// Days (w4, the movement left): the start has the hero's movement points; a step costing more than w4 is
    /// taken from a node that may end a move with a fresh day's movement (land +0x48 / sea +0x4c by the node's boat
    /// state; the step's cost is not taken from it) and is dropped otherwise; else w4 - cost. w1 0x800000 marks
    /// w2 over the hero's movement points. A blocked step onto a map-edge cell (cell type 5, our <c>TileKind.Edge</c>)
    /// adds 100 to the spell-layer priority.
    /// Sea (00c07f80 / 009d22f0, boat provider 00bcc020): a land node that may end a move stepping onto free water
    /// (no object) with Vessel of Shalassa (+0x55) and a free ship on the floor (provider vf 0xc = 00864920 over
    /// the free ships of 00865230) gives a sea node 0x2000002 (not P) at priority + 500, cost w4 (or land day + w4
    /// when w4 is below the step), w4 = sea day; it floods on as a ship. A popped land node on a free ship
    /// (009d22f0: the object's vf 0x38) boards it: w2 + w4, w4 = sea day, boat state, and expands at sea (settings
    /// +0x10 skips the cost, taken as Snatch). A sea node stepping onto land that may end a move lands: cost w4
    /// (or sea day + w4), w4 = land day, land state.
    /// Levitation (pf +0x77, Adventure.WaterWalk.cs): a land-state node steps onto free water as a node that may not end
    /// a move, w4 = the land day − the step when it comes from land; a town's entrance is not entered from water.
    /// Flight (pf +0x76): free water and the refused cells a flier may fly over (009d1c40) are such nodes (flag 8; w4 =
    /// the type's day − the step onto a refused cell from land, the usual w4 onto water), stepped from at the flat price
    /// (mode 2); no landing on an object's active cell from one (Adventure.WaterWalk.cs).
    /// GAP-details: the blocked test is our <c>Passable</c> (not the exe's cell types 009d1410 / 009d1700);
    /// step costs are <see cref="StepCost"/> (00ca9a70, left = vf 0xf4 − w2; mode 2 for node flag 8 outside flight not modelled); queue ties
    /// are taken in insertion order; the town's tile (town vf 0xc4) is taken as its entrance (<see cref="EntranceOf"/>).
    /// AI mode 1 (<paramref name="ai"/> set, the destination search 0086c010): the shipyard edge (provider vf 0,
    /// 0x1000002, + 250) and the guards on the way (<see cref="GuardsOnTheWay"/>) with the node tuple (node +0x20)
    /// deciding a tile's node before the priority; without it the main-grid replacement compares w3 only.
    /// The danger map (pf +0xc, <see cref="AiFloodSettings.Danger"/>; 00c09d90 0x00c09f3e..0x00c0a0f7): a node whose cost
    /// (source w2 + step) is above the hero's movement points (pf +0x50; w1 0x800000) onto a tile of danger D &gt; 0 from
    /// a source of danger ≤ 0 is refused (settings +0x60 is clear in mode 1); else its danger tuple (node +0x30) is
    /// (−1, −D) when D &gt; 0, (0, 0) otherwise; a node over the movement from a source that is not merges the source's
    /// danger tuple into its own tuple (node +0x20, 009d1250 on the caller's tuple); the replacement compares
    /// merge(+0x20, +0x30) of both nodes.
    /// </summary>
    public SpellFloodResult SpellFlood(HeroState h, int limit, DimensionDoorSettings dd, AiFloodSettings? ai = null, Tile? from = null, bool fog = false)
    {
        // <paramref name="from"/>: the start node's tile (00c07110 takes only the position of the node it is given; the
        // boat state and w4 stay the hero's, w2 = w3 = 0), as the route re-search of 008675f0 floods from a route node.
        var at = from ?? h.Pos;
        var res = new SpellFloodResult { Start = at };
        // The main grid: the per-tile array (off-floor tiles in a dictionary) answers the lookups, the order list keeps the
        // first-reached order for the result (as the dictionary this replaced did: a later node keeps its tile's place).
        var order = new List<Tile>();
        Dictionary<Tile, FNode>? offGrid = null;
        var layer = new Dictionary<Tile, FNode>();
        var pq = new PriorityQueue<FNode, (int, int)>();
        int seq = 0;
        var start = new FNode { T = at, Origin = at, CanStop = true, Root = true, Boat = h.InBoat, W4 = h.MovePoints };
        pq.Enqueue(start, (0, seq++));
        var f = Map.Floor(at.Floor);
        FNode?[] grid = f == null ? Array.Empty<FNode?>() : new FNode?[f.Width * f.Height];
        bool OnGrid(Tile t) => f != null && t.Floor == at.Floor && f.InBounds(t.X, t.Y);
        FNode? Main(Tile t) => OnGrid(t) ? grid[t.Y * f!.Width + t.X] : offGrid?.GetValueOrDefault(t);
        void PutMain(FNode n)
        {
            var t = n.T;
            if (OnGrid(t))
            {
                ref var cell = ref grid[t.Y * f!.Width + t.X];
                if (cell == null) order.Add(t);
                cell = n;
            }
            else
            {
                offGrid ??= new();
                if (!offGrid.ContainsKey(t)) order.Add(t);
                offGrid[t] = n;
            }
        }
        PutMain(start);
        int landDay = DayMove(h, false), seaDay = DayMove(h, true);
        bool snatch = h.HasPerk(SnatchPerk);
        bool freeShip = dd.SummonBoat && NearestEmptyBoat(h) != null;
        bool levitates = WaterWalks(h), flies = Flies(h);
        if (f == null) return Collect(res, order, Main, h.MovePoints);
        var memo = new TileMemo(this, h, f);
        bool[]? gate = fog ? FogGate(h.Owner, at.Floor) : null;
        if (gate != null && gate.Length != f.Width * f.Height) gate = null;


        // Whether a node with these values would enter the main grid (checked before it is built).
        bool Accepts(Tile t, int w2, int w3, int st, long v, int ds = 0, long dv = 0)
        {
            if (limit > 0 && w2 > limit) return false;
            if (Main(t) is not { } old) return true;
            // 00c09d90 (AI mode 1): a better tuple wins whatever the priority (00c070c0 / 009d1210), an equal one needs a
            // lower priority; each side's tuple is merge(+0x20, +0x30).
            if (ai != null)
            {
                var (ns, nv) = MergeTuple(st, v, ds, dv);
                var (os, ov) = MergeTuple(old.State, old.Value, old.DState, old.DValue);
                if (TupleBetter(os, ov, ns, nv)) return false;
                return TupleBetter(ns, nv, os, ov) || old.W3 > w3;
            }
            return old.W3 > w3;
        }

        // 00c09d90's danger part (pf +0xc): false = refused; else the node's danger tuple, and its own tuple takes the
        // source's danger tuple when the node is the first over the hero's movement points.
        bool Danger(FNode src, Tile t, int w2, ref int st, ref long v, out int ds, out long dv)
        {
            ds = 0; dv = 0;
            if (ai?.Danger is not { } dm) return true;
            int d = dm.GetValueOrDefault(t);
            bool over = w2 > h.MovePoints;
            if (d > 0)
            {
                if (over && dm.GetValueOrDefault(src.T) <= 0) return false;
                ds = -1; dv = -d;
            }
            if (over && src.W2 <= h.MovePoints) (st, v) = MergeTuple(st, v, src.DState, src.DValue);
            return true;
        }

        void Relax(FNode n, FNode? src = null)
        {
            if (src != null)
            {
                if (!Danger(src, n.T, n.W2, ref n.State, ref n.Value, out n.DState, out n.DValue)) return;
            }
            if (!Accepts(n.T, n.W2, n.W3, n.State, n.Value, n.DState, n.DValue)) return;
            PutMain(n);
            pq.Enqueue(n, (n.W3, seq++));
        }

        void EnterLayer(FNode n)
        {
            if (layer.TryGetValue(n.T, out var old))
            {
                if (old.Casts < n.Casts) return;
                if (DistSq(n.T, old.Origin) <= DistSq(n.T, n.Origin)) return;
            }
            layer[n.T] = n;
            pq.Enqueue(n, (n.W3, seq++));
        }

        if (dd.TownPortal)
        {
            var portal = PortalStartTiles(h);
            foreach (var t in portal)
                Relax(new FNode { T = t, Origin = t, W2 = h.MovePoints, W3 = dd.LandDayMove + 200 + (portal.Count - 1) * 500 + h.MovePoints,
                                  W4 = dd.LandDayMove, Boat = start.Boat, CanStop = true, Portal = true, Root = true, Parent = h.Pos }, start);
        }

        while (pq.TryDequeue(out var cur, out _))
        {
            if (cur.Layer)
            {
                if (!layer.TryGetValue(cur.T, out var lc) || lc != cur) continue;
                if (cur.T != cur.Origin && DimensionDoorLandingOk(h, cur.T, cur.Boat) && Main(cur.Origin) is { } org)
                    Relax(new FNode { T = cur.T, Origin = cur.T, W2 = org.W2, W3 = cur.W3 + 500, W4 = cur.W4, Casts = cur.Casts, CanStop = true,
                                      Landing = true, Portal = org.Portal, Boat = cur.Boat, Parent = cur.Origin, Ship = cur.Ship, State = cur.State, Value = cur.Value, G18 = cur.G18 }, cur);
                foreach (var (dx, dy) in FloodDirs)
                {
                    var nx = cur.T.Offset(dx, dy);
                    if (!f.InBounds(nx.X, nx.Y) || DistSq(nx, cur.Origin) > DimensionDoorRadiusSq) continue;
                    EnterLayer(new FNode { T = nx, Origin = cur.Origin, Layer = true, W2 = cur.W2, W3 = cur.W3, W4 = cur.W4, Casts = cur.Casts,
                                           Boat = cur.Boat, Portal = cur.Portal, Ship = cur.Ship, State = cur.State, Value = cur.Value, G18 = cur.G18 });
                }
                continue;
            }
            if (Main(cur.T) != cur) continue;
            // 00c08a32 (path modes 0 / 8 / 9, <paramref name="fog"/>): a main-grid node the owner has not explored is not expanded.
            if (gate != null && OnGrid(cur.T) && !gate[cur.T.Y * f.Width + cur.T.X]) continue;
            bool wasBoat = h.InBoat;
            try { Expand(cur); }
            finally { h.InBoat = wasBoat; }
        }
        return Collect(res, order, Main, h.MovePoints);

        void Expand(FNode cur)
        {
            // Passable / StepCost read the hero's boat state: the node's (w1 bit 2) while it expands.
            h.InBoat = cur.Boat;
            int w2 = cur.W2, w4 = cur.W4;
            bool boat = cur.Boat;
            if (!cur.Root)
            {
                // Mode 1 (AI): guarded tiles do not stop the walk (009d19a0, +0x64 branch) and a neutral stack's tile
                // floods on (009d22f0 returns +0x63 = 1 for vf 0x1c).
                if (ai == null && memo.Guarded(cur.T)) return;
                // 009d22f0: a land node on a free ship boards it and floods on at sea.
                if (!boat && BoatAt(cur.T) is { HeroId: -1 })
                {
                    if (!snatch) { w2 += w4; w4 = seaDay; }
                    boat = true;
                    cur.Boat = true;   // 0059e980: the stored node gets w1 | 2 too
                    h.InBoat = true;
                }
                // As ReachableCosts: tiles a path may not cross end the walk.
                else if (!memo.Cross(cur.T, boat) && !(ai != null && OnlyMonsterAt(cur.T))) return;
            }
            bool canStart = dd.Enabled && cur.CanStop && cur.Casts < 10 && (dd.StartCostLimit <= 0 || w2 <= dd.StartCostLimit);
            foreach (var (dx, dy) in FloodDirs)
            {
                var nx = cur.T.Offset(dx, dy);
                if (!f.InBounds(nx.X, nx.Y)) continue;
                bool water = f.IsWater(nx.X, nx.Y);
                bool action = memo.Action(nx);
                // 00c07f80: Vessel of Shalassa onto free water from a land node that may end a move.
                if (!boat && water && freeShip && cur.CanStop && !action && !f.IsBlocked(nx.X, nx.Y) && !memo.Guarded(nx))
                {
                    int c = memo.Land.Cost(cur.T, nx, h.MovePoints - w2);
                    c = w4 < c ? landDay + w4 : w4;
                    Relax(new FNode { T = nx, Origin = nx, W2 = w2 + c, W3 = cur.W3 + c + 500, W4 = seaDay, Casts = cur.Casts, Portal = cur.Portal,
                                      Boat = true, Summon = true, Parent = cur.T, Ship = cur.Ship, State = cur.State, Value = cur.Value, G18 = cur.G18 }, cur);
                    continue;
                }
                // 00c07f80 shipyard edge (provider vf 0 = 00bcbd80): onto a slipway where a ship can be built now, from a
                // land node that may end a move, once per route (the parent lacks 0x1000000), when the summon edge did not
                // apply: w1 | 0x1000002 (P cleared), cost w4 (land day + w4 when short), priority + cost + 250, w4 = sea day.
                if (ai != null && !boat && water && cur.CanStop && !cur.Ship && !action && !f.IsBlocked(nx.X, nx.Y) &&
                    ai.Slipways.ContainsKey(nx) && !memo.Guarded(nx))
                {
                    int c = memo.Land.Cost(cur.T, nx, h.MovePoints - w2);
                    c = w4 < c ? landDay + w4 : w4;
                    Relax(new FNode { T = nx, Origin = nx, W2 = w2 + c, W3 = cur.W3 + c + ShipyardPenalty, W4 = seaDay, Casts = cur.Casts,
                                      Portal = cur.Portal, Boat = true, Ship = true, Parent = cur.T, State = cur.State, Value = cur.Value, G18 = cur.G18 }, cur);
                    continue;
                }
                bool crossed = (levitates || flies) && !boat && water && BoatAt(nx) == null && memo.Cross(nx, false);
                bool onWater = !boat && cur.Air;
                if (onWater && TownEntranceAt(nx)) continue;
                // Flight (pf +0x76): a refused cell the flier may fly over (009d1c40) is crossed (flag 8).
                bool flown = !crossed && flies && !boat && !memo.Enter(nx, boat) && FlyOver(nx);
                if (flown) crossed = true;
                if (onWater && flies && !crossed && ActiveCellAt(nx)) continue;
                if (!crossed && !memo.Enter(nx, boat))
                {
                    if (canStart)
                    {
                        int edge = f.Kind.Length == f.Width * f.Height && f.Kind[nx.Y * f.Width + nx.X] == TileKind.Edge ? 100 : 0;
                        EnterLayer(new FNode { T = nx, Origin = cur.T, Layer = true, W2 = w2 + dd.MoveCost, W3 = cur.W3 + edge + dd.MoveCost, W4 = w4,
                                               Casts = cur.Casts + 1, Portal = cur.Portal, Boat = boat, Ship = cur.Ship, State = cur.State, Value = cur.Value, G18 = cur.G18 });
                    }
                    continue;
                }
                // 009d1700 / 009d2070: garrison cells are entered and left by orthogonal steps, the step off one is free.
                int gs = boat || flown ? 0 : GarrisonStep(cur.T, nx, h, cur.Root ? cur.T : new Tile(-1, -1, -1));
                if (gs < 0) continue;
                // 00ca9a70 mode 2 from a flag-8 node (flat); else the ground.
                int step = onWater && flies ? FlatStep(cur.T, nx) : gs > 0 ? 0 : (boat ? memo.Sea : memo.Land).Cost(cur.T, nx, h.MovePoints - w2);
                bool canStop = !action && !crossed && (ai != null || !memo.Guarded(nx));
                int ns = cur.State;
                long nv = cur.Value;
                var g18 = cur.G18;
                if (ai != null && !GuardsOnTheWay(ai, memo, nx, ref ns, ref nv, ref g18)) continue;
                if (!(boat && !water))
                {
                    int es = ns, eds; long ev = nv, edv;
                    if (!Danger(cur, nx, w2 + step, ref es, ref ev, out eds, out edv) || !Accepts(nx, w2 + step, cur.W3 + step, es, ev, eds, edv)) continue;
                }
                // 00c07f80: from a ship only cell type 1 is a shore; another kind is blocked.
                if (boat && !water && f.Kind.Length == f.Width * f.Height && f.Kind[nx.Y * f.Width + nx.X] != TileKind.Land)
                {
                    if (canStart)
                        EnterLayer(new FNode { T = nx, Origin = cur.T, Layer = true, W2 = w2 + dd.MoveCost, W3 = cur.W3 + dd.MoveCost, W4 = w4,
                                               Casts = cur.Casts + 1, Portal = cur.Portal, Boat = boat, Ship = cur.Ship, State = cur.State, Value = cur.Value, G18 = cur.G18 });
                    continue;
                }
                int n4;
                if (w4 < step)
                {
                    if (!cur.CanStop) continue;
                    n4 = boat ? seaDay : landDay;
                }
                else n4 = w4 - step;
                // 00c07f80: flag 0x10 set (levitation onto water) or flag 8 onto a refused cell (00c08522): w4 = pf +0x48 − the step.
                if (!onWater && (flown || crossed && levitates)) n4 = landDay - step;
                bool nBoat = boat;
                // A sea node landing on a tile that may end a move: the rest of the day (or a day more).
                if (boat && !water && canStop)
                {
                    step = w4 < step ? seaDay + w4 : w4;
                    n4 = landDay;
                    nBoat = false;
                }
                Relax(new FNode { T = nx, Origin = nx, W2 = w2 + step, W3 = cur.W3 + step, W4 = n4, Casts = cur.Casts, Portal = cur.Portal,
                                  CanStop = canStop, Action = action, Boat = nBoat, Parent = cur.T, Ship = cur.Ship, State = ns, Value = nv, G18 = g18,
                                  Air = crossed && !nBoat }, cur);
            }
        }
    }

    static SpellFloodResult Collect(SpellFloodResult res, List<Tile> order, Func<Tile, FNode?> main, int movePoints)
    {
        res.Nodes.EnsureCapacity(order.Count);
        res.Parent.EnsureCapacity(order.Count);
        foreach (var t in order)
        {
            var n = main(t)!;
            res.Nodes[t] = new FloodNode(t, n.W2, n.W3, n.CanStop, n.Action, n.Boat, n.Landing, n.Casts, n.Portal, n.Summon, n.W2 > movePoints,
                                         n.Ship, n.State, n.Value, n.DState, n.DValue);
            if (n.Parent is { } p) res.Parent[t] = p;
        }
        return res;
    }

    /// <summary>
    /// The Town Portal start list (exe 00868560 into AI +0xcc, copied to pf +0x98 by 00c076c0): the portal town
    /// (00865170 → 00ccf6e0, <see cref="PortalTown"/>) when its hero slot is free (008648b0: town vf 0x18(0) = 0,
    /// taken as no other hero on its entrance, as the cast). At most one entry.
    /// </summary>
    public List<Tile> PortalStartTiles(HeroState h)
    {
        var l = new List<Tile>();
        if (PortalTown(h) is { } town && EntranceOf(town) is var t && HeroAt(t, h.Id) == null) l.Add(t);
        return l;
    }

    /// <summary>The day's movement on land or at sea (settings +0x28 / +0x2c, hero vf 0xf8 by move type).</summary>
    int DayMove(HeroState h, bool sea)
    {
        bool was = h.InBoat;
        h.InBoat = sea;
        try { return ComputeMaxMovePoints(h); }
        finally { h.InBoat = was; }
    }

    /// <summary>Priority penalty of the shipyard edge (00c07f80: w3 + 0xfa).</summary>
    public const int ShipyardPenalty = 250;

    /// <summary>Tuple order (FUN_009d1210 / 00c070c0): the higher state, then the higher value.</summary>
    public static bool TupleBetter(int s, long v, int os, long ov) => s > os || (s == os && v > ov);

    /// <summary>Tuple merge (FUN_009d1250): a negative state dominates, else the larger; the values add.</summary>
    public static (int State, long Value) MergeTuple(int s, long v, int os, long ov)
    {
        int m = Math.Min(s, os);
        return (m < 0 ? m : Math.Max(s, os), v + ov);
    }

    bool OnlyMonsterAt(Tile t)
    {
        if (HeroAt(t) != null || BoatAt(t) != null || ActiveAt(t) is not { } l) return false;
        bool any = false;
        foreach (int i in l)
        {
            if (S.Objects.TryGetValue(i, out var os) && os.Removed) continue;
            if (O(i).Kind != ObjectKind.Monster) return false;
            any = true;
        }
        return any;
    }

    /// <summary>
    /// Guards on the way in the AI's mode-1 flood (pf +0x64 set; +0x61 = settings +0x41 = !player vf 0x18c, clear for a
    /// computer player; evaluator pf +0x94 = AI +0xc8, the destination value pool 00bc5740). A neutral stack on the
    /// step's tile (009d1700, an action tile): unless the node's last guard tile (node +0x18, inherited) is that tile, a
    /// result with state ≤ −1 closes the step, a bad one (005ff750: state &lt; 0, or 0 with a negative value) is merged
    /// into the node's tuple (node +0x20, 009d1250) and the tile noted. A tile in a stack's guard zone (009d19a0, the
    /// tile's guard object): state ≤ −1 closes the step, a bad result is merged (no last-guard test there) and the
    /// stack's tile noted; a good one passes freely.
    /// GAP-details: the zone's guard is the first neutral stack around the tile (our guard-zone rule); heroes and the
    /// vf 0x50 objects on an action tile are not evaluated; player vf 0x18c (DAT_00fd5c9c or player +0x74 ≠ 0) is taken
    /// as true for the computer players.
    /// </summary>
    bool GuardsOnTheWay(AiFloodSettings ai, TileMemo memo, Tile nx, ref int state, ref long value, ref Tile? g18)
    {
        if (memo.Monster(nx) is { } mon && g18 != nx)
        {
            var (s, v) = ai.Guard(mon);
            if (s <= -1) return false;
            if (s < 0 || (s == 0 && v < 0)) { (state, value) = MergeTuple(state, value, s, v); g18 = nx; }
        }
        if (memo.Zone(nx) is { } zone)
        {
            var (s, v) = ai.Guard(zone);
            if (s <= -1) return false;
            if (s < 0 || (s == 0 && v < 0)) { (state, value) = MergeTuple(state, value, s, v); g18 = zone.Pos; }
        }
        return true;
    }

    /// <summary>
    /// Per-flood memo of the tile tests (the map does not change during a flood): <see cref="Passable"/> per boat state
    /// (as an end tile and as a tile to cross), the action test, the guard tests and the neutral stack on a tile.
    /// </summary>
    sealed class TileMemo
    {
        readonly Adventure _g;
        readonly HeroState _h;
        readonly MapFloor _f;
        readonly int _w;
        // Per tile, pairs (known, value): bits 0/1 enter on land, 2/3 enter at sea, 4/5 cross on land, 6/7 cross at sea;
        // in _b2: 0/1 action, 2/3 guarded, 4/5 neutral stack, 6/7 guard zone.
        readonly byte[] _b1, _b2;
        readonly MapObject?[] _mon, _zone;
        public readonly StepCoster Land, Sea;

        public TileMemo(Adventure g, HeroState h, MapFloor f)
        {
            _g = g; _h = h; _f = f; _w = f.Width;
            int n = f.Width * f.Height;
            _b1 = new byte[n]; _b2 = new byte[n];
            _mon = new MapObject?[n]; _zone = new MapObject?[n];
            bool was = h.InBoat;
            try { h.InBoat = false; Land = new StepCoster(g, h); h.InBoat = true; Sea = new StepCoster(g, h); }
            finally { h.InBoat = was; }
        }

        static bool Known(byte b, int pair, out bool v) { v = (b & (2 << (2 * pair))) != 0; return (b & (1 << (2 * pair))) != 0; }
        static byte Put(byte b, int pair, bool v) => (byte)(b | (1 << (2 * pair)) | (v ? 2 << (2 * pair) : 0));

        bool Pass(Tile t, Tile target, bool boat)
        {
            bool was = _h.InBoat;
            _h.InBoat = boat;
            try { return _g.Passable(_h, t, target); }
            finally { _h.InBoat = was; }
        }

        public bool Enter(Tile t, bool boat)
        {
            int i = t.Y * _w + t.X, pair = boat ? 1 : 0;
            if (Known(_b1[i], pair, out bool v)) return v;
            v = Pass(t, t, boat);
            _b1[i] = Put(_b1[i], pair, v);
            return v;
        }

        public bool Cross(Tile t, bool boat)
        {
            if (!_f.InBounds(t.X, t.Y)) return Pass(t, new Tile(-1, -1, t.Floor), boat);
            int i = t.Y * _w + t.X, pair = boat ? 3 : 2;
            if (Known(_b1[i], pair, out bool v)) return v;
            v = Pass(t, new Tile(-1, -1, t.Floor), boat);
            _b1[i] = Put(_b1[i], pair, v);
            return v;
        }

        public bool Action(Tile t)
        {
            int i = t.Y * _w + t.X;
            if (Known(_b2[i], 0, out bool v)) return v;
            v = _g.AnyObjectAt(t) || _g.HeroAt(t, _h.Id) != null || _g.BoatAt(t) != null;
            _b2[i] = Put(_b2[i], 0, v);
            return v;
        }

        public bool Guarded(Tile t)
        {
            if (!_f.InBounds(t.X, t.Y)) return _g.GuardStops(t, _h);
            int i = t.Y * _w + t.X;
            if (Known(_b2[i], 1, out bool v)) return v;
            v = _g.GuardStops(t, _h);   // the guard map (0045d910): neutral stacks and enemy heroes
            _b2[i] = Put(_b2[i], 1, v);
            return v;
        }

        public MapObject? Monster(Tile t)
        {
            int i = t.Y * _w + t.X;
            if (!Known(_b2[i], 2, out _)) { _mon[i] = _g.MonsterAt(t); _b2[i] = Put(_b2[i], 2, _mon[i] != null); }
            return _mon[i];
        }

        /// <summary>The first neutral stack around the tile (its own tile excluded), or null.</summary>
        public MapObject? Zone(Tile t)
        {
            int i = t.Y * _w + t.X;
            if (!Known(_b2[i], 3, out _))
            {
                MapObject? z = null;
                for (int dy = -1; dy <= 1 && z == null; dy++)
                    for (int dx = -1; dx <= 1 && z == null; dx++)
                        if (dx != 0 || dy != 0) z = _g.MonsterAt(t.Offset(dx, dy));
                _zone[i] = z;
                _b2[i] = Put(_b2[i], 3, z != null);
            }
            return _zone[i];
        }
    }

    static int DistSq(Tile a, Tile b) { int dx = a.X - b.X, dy = a.Y - b.Y; return dx * dx + dy * dy; }

    /// <summary>
    /// Instant Travel landing tile (exe FUN_008649f0): cell +0x10 (object kind) 0 (our not blocked), cell type 1 / 4
    /// (<c>TileKind.Land</c> / <c>ObjectPassable</c>) for a walking hero or 2 (<c>Water</c>) for a sailing one, no object,
    /// hero or ship on it. No exploration test (was: the caster's player had to have explored the tile).
    /// </summary>
    public bool DimensionDoorLandingOk(HeroState h, Tile t, bool inBoat)
    {
        var f = Map.Floor(t.Floor);
        if (f == null || !f.InBounds(t.X, t.Y) || f.IsBlocked(t.X, t.Y)) return false;
        if (f.Kind.Length == f.Width * f.Height)
        {
            var k = f.Kind[t.Y * f.Width + t.X];
            if (inBoat ? k != TileKind.Water : k is not (TileKind.Land or TileKind.ObjectPassable)) return false;
        }
        else if (f.IsWater(t.X, t.Y) != inBoat) return false;
        return HeroAt(t) == null && !AnyObjectAt(t) && BoatAt(t) == null;
    }
}
