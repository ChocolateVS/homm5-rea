using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

public sealed partial class Adventure
{
    // ------------------------------------------------------------------ occupancy

    /// <summary>Visitable objects indexed by their active (entrance) tiles; built lazily from the static map.</summary>
    Dictionary<Tile, List<int>>? _activeIndex;
    Dictionary<Tile, List<int>> ActiveIndex
    {
        get
        {
            if (_activeIndex != null) return _activeIndex;
            _activeIndex = new();
            foreach (var o in Map.Objects)
            {
                if (o.Kind == ObjectKind.Static) continue;
                foreach (var t in o.ActiveTiles)
                {
                    if (!_activeIndex.TryGetValue(t, out var l)) _activeIndex[t] = l = new List<int>();
                    l.Add(o.Index);
                }
            }
            return _activeIndex;
        }
    }

    /// <summary>
    /// A tile index as per-floor arrays holding the same lists (in-bounds tiles; others go to the dictionary), rebuilt
    /// whenever the index it was made from is replaced (the scripts drop the indexes when they add or move objects).
    /// </summary>
    sealed class TileGrid(Dictionary<Tile, List<int>> source, AdvMap map)
    {
        public readonly Dictionary<Tile, List<int>> Source = source;
        readonly List<int>?[]?[] _cells = Build(source, map);
        readonly int[] _width = map.Floors.Select(f => f?.Width ?? 0).ToArray(), _height = map.Floors.Select(f => f?.Height ?? 0).ToArray();

        static List<int>?[]?[] Build(Dictionary<Tile, List<int>> source, AdvMap map)
        {
            var cells = new List<int>?[]?[map.Floors.Length];
            for (int fl = 0; fl < cells.Length; fl++) if (map.Floors[fl] is { } f) cells[fl] = new List<int>?[f.Width * f.Height];
            foreach (var (t, l) in source)
                if (t.Floor >= 0 && t.Floor < cells.Length && map.Floors[t.Floor] is { } f && f.InBounds(t.X, t.Y)) cells[t.Floor]![t.Y * f.Width + t.X] = l;
            return cells;
        }

        public List<int>? At(Tile t)
        {
            if (t.Floor >= 0 && t.Floor < _cells.Length && _cells[t.Floor] is { } c && (uint)t.X < (uint)_width[t.Floor] && (uint)t.Y < (uint)_height[t.Floor])
                return c[t.Y * _width[t.Floor] + t.X];
            return Source.TryGetValue(t, out var l) ? l : null;
        }
    }

    TileGrid? _activeGrid, _actionGrid;

    /// <summary>The active-index list of a tile (null when none).</summary>
    List<int>? ActiveAt(Tile t)
    {
        var src = ActiveIndex;
        if (_activeGrid == null || !ReferenceEquals(_activeGrid.Source, src)) _activeGrid = new TileGrid(src, Map);
        return _activeGrid.At(t);
    }

    /// <summary>The action-index list of a tile (null when none).</summary>
    List<int>? ActionAt(Tile t)
    {
        var src = ActionIndex;
        if (_actionGrid == null || !ReferenceEquals(_actionGrid.Source, src)) _actionGrid = new TileGrid(src, Map);
        return _actionGrid.At(t);
    }

    IEnumerable<MapObject> ObjectsAt(Tile t) =>
        ActiveAt(t) is { } l ? l.Where(i => !(S.Objects.TryGetValue(i, out var os) && os.Removed)).Select(O) : Enumerable.Empty<MapObject>();

    /// <summary><c>ObjectsAt(t).Any()</c> without the enumerator.</summary>
    bool AnyObjectAt(Tile t)
    {
        if (ActiveAt(t) is not { } l) return false;
        foreach (int i in l) if (!(S.Objects.TryGetValue(i, out var os) && os.Removed)) return true;
        return false;
    }

    /// <summary>Objects indexed by the tiles the pathfinder's object map registers for them (<see cref="MapObject.ActionTiles"/>).</summary>
    Dictionary<Tile, List<int>>? _actionIndex;
    Dictionary<Tile, List<int>> ActionIndex
    {
        get
        {
            if (_actionIndex != null) return _actionIndex;
            _actionIndex = new();
            foreach (var o in Map.Objects)
            {
                // TODO(exe): which kinds the floor lists (vf 0x38) hold and what vf 0x100 / vf 0x28 exclude is not traced;
                // statics and heroes (moving, met through HeroAt) are left out.
                if (o.Kind is ObjectKind.Static or ObjectKind.Hero) continue;
                foreach (var t in o.ActionTiles)
                {
                    if (!_actionIndex.TryGetValue(t, out var l)) _actionIndex[t] = l = new List<int>();
                    l.Add(o.Index);
                }
            }
            return _actionIndex;
        }
    }

    /// <summary>
    /// H5_Game.exe 009d1410: a tile in the object map's blocked set (0045d670) is refused; else a tile holding a live
    /// object's action tile (0045d690) is enterable whatever the terrain kind or ground type; else the static rule.
    /// </summary>
    internal bool StaticallyEnterable(MapFloor f, Tile t)
    {
        int i = t.Y * f.Width + t.X;
        if (i < f.ObjectBlocked.Length && f.ObjectBlocked[i]) return false;
        if (ActionAt(t) is { } l)
            foreach (int o in l) if (!(S.Objects.TryGetValue(o, out var os) && os.Removed)) return true;
        return !f.IsBlocked(t.X, t.Y);
    }

    public TownState? TownAt(Tile t) => S.Towns.Find(tn => O(tn.Object).ActiveTiles.Contains(t) || tn.Pos == t);

    public Tile EntranceOf(TownState t) => t.Unplaced && t.Entrance is { } e ? e : O(t.Object).ActiveTiles.FirstOrDefault(t.Pos);

    /// <summary>
    /// Town vf 0xc4 (00ccf590) of a town on no floor: <paramref name="pos"/> plus the first active-tile offset (signed
    /// bytes, vf 0xb8) added into the 10-bit x and y fields of the packed cell (bits 0..9, 10..19; floor bits 20..23 kept).
    /// </summary>
    public static Tile PackedEntrance(Tile pos, MapObject o)
    {
        if (o.Shared.Active.Count == 0) return pos;
        var d = Footprint.Place(new Tile(0, 0), o.Shared.Active[0], o.Rot);
        return new Tile((pos.X + d.X) & 0x3ff, (pos.Y + d.Y) & 0x3ff, pos.Floor);
    }

    /// <summary>The hero standing on <paramref name="t"/> (not garrisoned, not held by a sanctuary: 00cea350 skips a hero
    /// whose holder answers vf 0xc false, and the cell then resolves to the sanctuary itself).</summary>
    HeroState? HeroAt(Tile t, int exceptId = -1)
    {
        var hs = S.Heroes;
        for (int i = 0; i < hs.Count; i++)
        {
            var h = hs[i];
            if (h.Alive && h.Id != exceptId && h.Pos == t && !(h.InTown != -1 && h.Garrisoned) && h.InSanctuary == null) return h;
        }
        return null;
    }

    MapObject? MonsterAt(Tile t)
    {
        if (ActiveAt(t) is not { } l) return null;
        foreach (int i in l)
        {
            if (S.Objects.TryGetValue(i, out var os) && os.Removed) continue;
            var o = O(i);
            if (o.Kind == ObjectKind.Monster) return o;
        }
        return null;
    }

    /// <summary>
    /// Neutral monsters guard the eight tiles around them: stepping next to one starts a fight (00c27d20: radius 1 for an
    /// object whose vf 0x1c is set; 00c27e60 / 00c27c80 below). When two stacks cover the tile, 00ceab70 takes the first
    /// in the floor's object list (CAdvMapFloor vf 0x38 = +0x58 +0x1c), which the floor's add (vf 0xc = 009990d0 →
    /// 0099d300) appends to and its remove (vf 0x10 = 00997160 → 0099d230) erases from in order — filled in map order by
    /// the loader (0041e570 → 0041aad0 → floor vf 0xc): the stack earliest in the map.
    /// </summary>
    public MapObject? GuardingMonster(Tile t)
    {
        MapObject? best = null;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if (MonsterAt(t.Offset(dx, dy)) is { } m && InGuardZone(m.Pos, 1, t) && (best == null || m.Index < best.Index)) best = m;
        return best;
    }

    /// <summary>A guard over a tile: a neutral stack, an enemy hero or an enemy garrison (00ceab70's answer).</summary>
    public readonly record struct Guard(MapObject? Object, HeroState? Hero)
    {
        public Tile Pos => Hero?.Pos ?? Object!.Pos;
    }

    /// <summary>
    /// H5_Game.exe 00c27e60 / 00c27c80: tile <paramref name="t"/> lies in the zone of radius <paramref name="radius"/>
    /// around <paramref name="guard"/> when both are on the map, on the same floor, at Chebyshev distance ≤ the radius,
    /// and <paramref name="t"/> is not the entrance (cell type 2) of a garrison (object vf 0x50) unless it is the guard's own
    /// tile (00423bd0 = the tiles differ).
    /// </summary>
    bool InGuardZone(Tile guard, int radius, Tile t)
    {
        if (radius < 0 || guard.Floor != t.Floor) return false;
        if (Math.Max(Math.Abs(guard.X - t.X), Math.Abs(guard.Y - t.Y)) > radius) return false;
        var f = Map.Floor(t.Floor);
        if (f == null || !f.InBounds(t.X, t.Y) || !f.InBounds(guard.X, guard.Y)) return false;
        if (t != guard && ActiveAt(t) is { } l)
            foreach (int i in l)
                if (!(S.Objects.TryGetValue(i, out var os) && os.Removed) && O(i).Kind == ObjectKind.Garrison) return false;
        return true;
    }

    /// <summary>
    /// H5_Game.exe 00c27d20 for a hero seen by player <paramref name="viewer"/> (−1: none): an ally of the viewer guards
    /// nothing (−1); a hero held by a map garrison (RPG hero vf 0x218 = +0x1d4, a CAdvMapGarrison whose holder interface
    /// vf 0xc is 00412bd0 = true) or in a boat (IAdvMapHero vf 0x24 = 008e5170: +0x174 alive, the script's IsHeroInBoat)
    /// guards only his own tile (0); any other hero the eight tiles around him (1).
    /// </summary>
    int HeroGuardRadius(HeroState g, int viewer)
    {
        if (viewer >= 0 && Allied(g.Owner, viewer)) return -1;
        if (g.InSanctuary != null) return -1; // the sanctuary's holder vf 0xc = 00412b40 (false): −1
        if (g.InGarrison != null) return 0;   // the garrison's holder vf 0xc = 00412bd0 (true): 0
        return g.InBoat ? 0 : 1;
    }

    /// <summary>The heroes standing on the map (a town's garrison hero is not met there, as in <see cref="HeroAt"/>).</summary>
    static bool OnMap(HeroState h) => h.Alive && !(h.InTown != -1 && h.Garrisoned);

    /// <summary>
    /// H5_Game.exe 00ceab70(tile, world, mover, the mover's player): the first floor object not owned by the mover's player
    /// (vf 0x100) and not the mover whose guard zone (00c27e60) holds the tile, else the tile's type-2 garrison when it
    /// guards it. Radius (00c27d20): neutral stacks 1; enemy heroes <see cref="HeroGuardRadius"/>; a garrison (vf 0x50)
    /// with creatures (0045a320 &gt; 0) not allied to the viewer (00a85030) 0; anything else none. The floor list's order
    /// between kinds is not traced: ours asks the stacks first, then the heroes, then the garrisons.
    /// </summary>
    public Guard? GuardAt(Tile t, HeroState? mover)
    {
        if (GuardingMonster(t) is { } m) return new Guard(m, null);
        int viewer = mover?.Owner ?? -1;
        foreach (var o in S.Heroes)
        {
            if (!OnMap(o) || (mover != null && o.Id == mover.Id) || (viewer >= 0 && o.Owner == viewer)) continue;
            if (InGuardZone(o.Pos, HeroGuardRadius(o, viewer), t)) return new Guard(null, o);
        }
        if (GarrisonGuard(t, viewer) is { } gar) return new Guard(gar, null);
        return null;
    }

    /// <summary>00c27d20's garrison case: an enemy garrison with creatures guards its own tile only.</summary>
    MapObject? GarrisonGuard(Tile t, int viewer)
    {
        foreach (var o in _garrisons ??= Map.Objects.Where(o => o.Kind == ObjectKind.Garrison).ToList())
        {
            if (o.Pos != t) continue;
            if (!S.Objects.TryGetValue(o.Index, out var os) || os.Removed) continue;
            int owner = os.Owner >= 0 ? os.Owner : o.Owner;
            if (viewer >= 0 && (owner == viewer || Allied(owner, viewer))) continue;
            if (os.Army.Live().Any()) return o;
        }
        return null;
    }

    List<MapObject>? _garrisons;
    Dictionary<Tile, MapObject>? _garrisonCells;

    /// <summary>The live map garrison whose active cell (00990bc0: record +0x10 = 2) is <paramref name="t"/>, or null.</summary>
    MapObject? GarrisonCellAt(Tile t) =>
        GarrisonCells().TryGetValue(t, out var g) && !(S.Objects.TryGetValue(g.Index, out var os) && os.Removed) ? g : null;

    Dictionary<Tile, MapObject> GarrisonCells()
    {
        if (_garrisonCells != null) return _garrisonCells;
        _garrisonCells = new();
        foreach (var o in _garrisons ??= Map.Objects.Where(o => o.Kind == ObjectKind.Garrison).ToList())
            foreach (var a in o.ActiveTiles) _garrisonCells.TryAdd(a, o);
        return _garrisonCells;
    }

    /// <summary>
    /// A garrison cell a path may cross (H5_Game.exe 00c08890 → 009d22f0 → object vf 0x50 → 009d2070): the node of a garrison
    /// cell is not expanded in the eight directions; the garrison interface (+0x110, vtable 00e9302c) slot 0 = 00ca4d50 lists
    /// through 00cec660(…, 4 directions) the orthogonal neighbours of its active cells that pass 00ce9ed0 (a free land cell, or
    /// one holding a hero / an enabled interactive object), and each becomes a node at the garrison node's own cost (00c09d90
    /// with step 0). Refused when the garrison is disabled (009d22f0 and 00ca4d50 both ask the interactive base, vtable
    /// 00e92e54 slot 0 = 004544f0, the SetObjectEnabled flag) or when a hero stands in it (009d1570 takes the movable on the
    /// cell first, a hero, whose branch of 009d22f0 does not expand). Ours also refuses a garrison that guards its cell against
    /// the mover (<see cref="GarrisonGuard"/>: an enemy with creatures), whose fight ends the move there — 009d2070 does not test
    /// the owner or the troops; what the walker does on such a cell in the middle of a route is not traced.
    /// </summary>
    bool CrossableGarrison(Tile t, HeroState h)
    {
        if (GarrisonCellAt(t) is not { } g) return false;
        if (ScriptHooks?.DisabledObjectMode(g) != null) return false;
        if (HeroAt(t, h.Id) != null) return false;
        return GarrisonGuard(t, h.Owner) == null;
    }

    /// <summary>
    /// The garrison rules of one flood step <paramref name="from"/> → <paramref name="to"/>: −1 refused, 0 an ordinary step,
    /// 1 the free step off a crossed garrison. 009d1700 (from 00c07f80, for every step onto a cell holding an object): onto a
    /// garrison's cell (vf 0x50) a diagonal step (|dx| = |dy| = 1 on one floor) is refused, also when it is the target; off a
    /// crossed garrison only its orthogonal neighbours are reached (00cec660 with 4 directions), at no cost in the route
    /// (the walker still pays the step, 008da460). The start node is expanded as any start (not traced for a hero standing on
    /// the garrison).
    /// </summary>
    int GarrisonStep(Tile from, Tile to, HeroState h, Tile start)
    {
        if (GarrisonCells().Count == 0) return 0;
        bool diagonal = from.X != to.X && from.Y != to.Y;
        if (diagonal && GarrisonCellAt(to) != null) return -1;
        if (from == start || GarrisonCellAt(from) == null) return 0;
        return diagonal ? -1 : 1;
    }

    /// <summary>Every live object on the tile's active list is a garrison.</summary>
    bool OnlyGarrisonAt(Tile t)
    {
        if (ActiveAt(t) is not { } l) return false;
        foreach (int i in l)
            if (!(S.Objects.TryGetValue(i, out var os) && os.Removed) && O(i).Kind != ObjectKind.Garrison) return false;
        return true;
    }

    /// <summary>The live hero a map garrison holds (CAdvMapGarrison holder +0x10 at +0x118; "null or dead" counts as empty).</summary>
    public HeroState? GarrisonHolds(int obj) => S.Heroes.Find(x => x.Alive && x.InGarrison == obj);

    /// <summary>
    /// The hero's position handler (CAdvMapHero vf 0x30 = 008dde10, from every step of the walker): a hero in a holder
    /// (vf 0x218) leaves it when he stands off its spot (holder vf 0x18 = 00ca5870: the garrison's position; vf 8 =
    /// 00ca4910 clears hero vf 0x21c and the holder) and nothing else happens on that step; a free hero on an object's
    /// type-2 / 3 cell enters that object's holder (vf 0x54): for a garrison 00ca4870 takes him only while it holds no live
    /// hero, captures the garrison for his player (004522a0 → the flagged owner setter vf 0x20) and holds him (+0x10, hero
    /// vf 0x21c(garrison)). Ours: not while the garrison guards its cell against him (the fight comes first, the visit then
    /// holds him — the exe's order of the capture against that fight is not traced), not afloat.
    /// </summary>
    void HolderStep(HeroState h)
    {
        if (h.InSanctuary != null) { LeaveSanctuaryIfMoved(h); return; }
        if (h.InGarrison is { } held)
        {
            if (O(held).FirstActiveTile == h.Pos) return;
            h.InGarrison = null;
            Emit(new ObjectVisited(h.Id, held, "garrison:leave"));
            return;
        }
        if (h.InBoat || (h.InTown != -1 && h.Garrisoned)) return;
        if (GarrisonCellAt(h.Pos) is { } g && GarrisonGuard(h.Pos, h.Owner) == null) EnterGarrison(h, g);
    }

    /// <summary>00ca4870 (garrison holder vf 4): see <see cref="HolderStep"/>.</summary>
    void EnterGarrison(HeroState h, MapObject g)
    {
        if (h.InGarrison != null || GarrisonHolds(g.Index) != null) return;
        if (PlayerByIndex(h.Owner) is { } p) Capture(g, S.Obj(g.Index), p);
        h.InGarrison = g.Index;
        Emit(new ObjectVisited(h.Id, g.Index, "garrison:enter"));
    }

    /// <summary>
    /// The pathfinder's guard map (0045d910 → 0045d8a0 / 0045d7c0 → 00c27fc0; asked by 00c09690 through the object map's
    /// vf 4 = 0045d600): the cells of every zone of radius ≥ 1 except the guard's own cell, for the mover's player (objects
    /// he owns skipped, the mover himself left out). A path stops on such a cell. Radius ≥ 1: neutral stacks and enemy
    /// heroes not in a boat.
    /// </summary>
    internal bool GuardStops(Tile t, HeroState mover)
    {
        if (GuardingMonster(t) != null) return true;
        foreach (var o in S.Heroes)
        {
            if (!OnMap(o) || o.Id == mover.Id || o.Owner == mover.Owner || o.Pos == t) continue;
            if (HeroGuardRadius(o, mover.Owner) >= 1 && InGuardZone(o.Pos, 1, t)) return true;
        }
        return false;
    }

    /// <summary>
    /// Mode 3's guard ratio (009d19a0 with settings +0x58): the cell's guard is a neutral stack (no enemy hero's zone over
    /// it) whose army the hero's matches (<see cref="ArmyPowerRatio"/> ≥ 1.0f, the threshold +0x5c).
    /// </summary>
    bool WeakGuardOnly(Tile t, HeroState mover)
    {
        foreach (var o in S.Heroes)
            if (OnMap(o) && o.Id != mover.Id && o.Owner != mover.Owner && o.Pos != t && HeroGuardRadius(o, mover.Owner) >= 1 && InGuardZone(o.Pos, 1, t))
                return false;
        return GuardingMonster(t) is { } m && S.Objects.TryGetValue(m.Index, out var ms) && ArmyPowerRatio(mover, ms.Guards.Concat(ms.Army.Live())) >= 1.0f;
    }

    /// <summary>An enemy hero of the mover's whose guard zone of radius ≥ 1 holds <paramref name="zone"/>, standing on <paramref name="t"/>.</summary>
    bool EnemyGuardHeroAt(Tile t, Tile zone, HeroState mover) =>
        HeroAt(t, mover.Id) is { } o && o.Owner != mover.Owner && HeroGuardRadius(o, mover.Owner) >= 1 && InGuardZone(o.Pos, 1, zone);

    // ------------------------------------------------------------------ movement costs (Adventure.StepCost.cs)

    bool Passable(HeroState h, Tile t, Tile target)
    {
        var f = Map.Floor(t.Floor);
        if (f == null || !f.InBounds(t.X, t.Y)) return false;
        if (!StaticallyEnterable(f, t)) return false;
        if (ScriptHooks != null && ScriptHooks.IsTileBlocked(h.Owner, t)) return false;
        bool water = f.IsWater(t.X, t.Y);
        if (water != h.InBoat)
        {
            if (water && (WaterWalks(h) || Flies(h)))
            {
                // 00ceb710 (movement types 2 and 4): no route to a hero in a ship, nor to a water cell without an object.
                if (t == target && (HeroAt(t, h.Id) is { } sailor ? sailor.InBoat : BoatAt(t) == null && CaravanAt(t) == null && !AnyObjectAt(t)))
                    return false;
            }
            else if (t != target || !CanCrossShoreTo(h, t)) return false;
        }
        if (t == target) return true;
        // Ships block the way like heroes do (boarding one is only possible as the final step).
        if (BoatAt(t) != null) return false;
        // Caravans stand on the map like heroes (CAdvMapCaravan): only the final step may meet or attack one.
        if (CaravanAt(t) != null) return false;
        // Intermediate tiles must be free of heroes, monsters and visitable objects.
        if (HeroAt(t, h.Id) != null) return false;
        if (AnyObjectAt(t)) return GarrisonCellAt(t) != null && OnlyGarrisonAt(t) && CrossableGarrison(t, h);
        return true;
    }

    static readonly (int dx, int dy)[] Dirs = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

    /// <summary>
    /// Cheapest path (Dijkstra over 8-connected tiles) from the hero to a target tile, or null. A guarded cell ends the
    /// walk (the path goes on from it only to the target). <paramref name="guardRatio"/>: pathfinder mode 3 (00c076d0
    /// case 3, settings +0x58 with the threshold +0x5c = 1.0f; the AI's walk to its remembered target 00868f70 → 00cebcb0):
    /// a cell guarded by a neutral stack only is passed when the hero's army is at least as strong (004eabb0 ≥ 1.0,
    /// 009d19a0 0x009d1adc); an enemy hero's zone (settings +0x45 = 0 in mode 3) still ends the walk.
    /// <paramref name="fog"/>: the fog gate of path modes 0 / 8 / 9 (<see cref="FogGate"/>): a popped node the owner has not
    /// explored is not expanded, so the route goes round the black fog; an unexplored target is still reached (its node
    /// is recorded when a neighbour expands) and ends the route.
    /// </summary>
    public List<Tile>? FindPath(HeroState h, Tile target, bool guardRatio = false, bool fog = false)
    {
        if (target.Floor != h.Pos.Floor) return null;
        var f = Map.Floor(target.Floor);
        if (f == null || !f.InBounds(target.X, target.Y)) return null;
        bool[]? gate = fog ? FogGate(h.Owner, target.Floor) : null;
        if (!f.InBounds(h.Pos.X, h.Pos.Y)) return FindPathSlow(h, target, guardRatio, gate);
        // The same Dijkstra on pooled per-tile arrays (FloodScratch): the queue sees the same operations in the same order,
        // so ties break as before; the tile tests are memoised (the state does not change during the search).
        var fs = FloodScratch.Rent(f.Width * f.Height);
        try
        {
            int w = f.Width, fl = target.Floor;
            var cost = new StepCoster(this, h);
            int start = h.Pos.Y * w + h.Pos.X, goal = target.Y * w + target.X;
            // Levitation / flight (00c07f80, pf +0x77 / +0x76; Adventure.WaterWalk.cs): the movement left (node w4) of
            // the nodes that may not end a move (air: on water, or flown over).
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
                if (ci == goal) break;
                if (pri.Item1 > fs.Dist[ci]) continue;
                // 00c08a32: with pathfinder +0x68 (settings +0x48) a node the fog evaluator answers 0 for is not expanded.
                if (gate != null && ci < gate.Length && !gate[ci]) continue;
                var cur = new Tile(ci % w, ci / w, fl);
                // Stepping into a guarded tile ends the move there: don't route through it
                // (except onto the target itself, e.g. the monster being attacked).
                bool guarded = ci != start && fs.Guarded(ci, this, h, cur) && !(guardRatio && WeakGuardOnly(cur, h));
                foreach (var (dx, dy) in Dirs)
                {
                    var nx = cur.Offset(dx, dy);
                    if (guarded && nx != target) continue;
                    if (!f.InBounds(nx.X, nx.Y)) continue;
                    int ni = nx.Y * w + nx.X;
                    // A flier crosses a refused cell it may fly over (009d1c40) as a node that may not end a move.
                    bool flown = false;
                    if (!fs.Enter(ni, this, h, nx, target))
                    {
                        if (!flies || nx == target || !FlyOver(nx)) continue;
                        flown = true;
                    }
                    int gs = flown ? 0 : GarrisonStep(cur, nx, h, h.Pos);
                    if (gs < 0) continue;
                    bool fromAir = air != null && air[ci];
                    int step = fromAir && flies ? FlatStep(cur, nx) : gs > 0 ? 0 : cost.Cost(cur, nx, h.MovePoints - pri.Item1);
                    int nd = pri.Item1 + step;
                    int left = 0;
                    bool toAir = flown || wb != null && f.IsWater(nx.X, nx.Y) && BoatAt(nx) == null;
                    if (wb != null)
                    {
                        if (fromAir)
                        {
                            // From a node that may not end a move: the step is paid from w4, no new day; not onto a town's
                            // entrance, and a flier lands on no object's active cell.
                            if (wb[ci] < step || TownEntranceAt(nx) || flies && !toAir && ActiveCellAt(nx)) continue;
                            left = wb[ci] - step;
                        }
                        else if (toAir) left = wbDay - step;
                    }
                    if (fs.Has(ni) && fs.Dist[ni] <= nd) continue;
                    fs.Set(ni, nd);
                    fs.Prev[ni] = ci;
                    if (wb != null) { wb[ni] = left; air![ni] = toAir; }
                    pq.Enqueue(ni, (nd, seq++));
                }
            }
            if (!fs.Has(goal)) return null;
            var path = new List<Tile> { target };
            for (int k = goal; k != start;) { k = fs.Prev[k]; path.Add(new Tile(k % w, k / w, fl)); }
            path.Reverse();
            return path;
        }
        finally { FloodScratch.Return(fs); }
    }

    /// <summary>
    /// The fog gate of the path floods (00c08890 at 00c08a32): pathfinder +0x68 is settings +0x48 (copied by 00c08be0 →
    /// 00c09c20), which 00c076d0 sets only in path modes 0 (the human's clicks and cursor: 00600060, 006007f0, 00600e70,
    /// and the kept route's refresh 008dc0c0 of a human's hero), 8 (caravan sources 00ce6110) and 9 (the caravan's walk
    /// 00ce49b0); modes 1 - 7 clear it (the AI 0086c010 / 008675f0 / 0086cd10 / 00872330 / 00a79700 / 00a79bf0 / 00868f70
    /// mode 3, the scripts' paths 005c0b00 / 005cee16 mode 3 and MoveHeroRealTime 005cf310 mode 7, GetObjectsFromPath
    /// 005d0cf0 mode 3, 0041e600 mode 7, 009c26ca mode 6). The node test 009d1350 asks the evaluator at pathfinder +0xc
    /// (00ceb710 / 00ce4960 / 00ce49b0 install 009d25b0(owner, player vf 0x44 == 2) → 009d2620; slot 0 = 009d2550): the
    /// byte at the cell of the owner's grid 004fbf80 = the explored grid +0xbc (the IPlayer at CPlayer +0x1c), with the
    /// fog flag +0x21c that the CPlayer constructor sets (004ff5cb, CPlayer +0x238) — without it the all-open +0xd4; the
    /// ghost layer +0xc8 only for a player in ghost mode, who moves no hero. No player (009d25b0 returns 0): no evaluator,
    /// every node passes (009d1350). Null = no gate.
    /// </summary>
    bool[]? FogGate(int owner, int floor)
    {
        if (PlayerByIndex(owner) is not { } p) return null;
        return floor >= 0 && floor < p.Explored.Count && p.Explored[floor].Length > 0 ? p.Explored[floor] : null;
    }

    /// <summary>The dictionary form of <see cref="FindPath"/>, kept for a hero standing outside its floor.</summary>
    List<Tile>? FindPathSlow(HeroState h, Tile target, bool guardRatio = false, bool[]? gate = null)
    {
        if (target.Floor != h.Pos.Floor) return null;
        var f = Map.Floor(target.Floor);
        if (f == null || !f.InBounds(target.X, target.Y)) return null;
        int w = f.Width;
        var dist = new Dictionary<Tile, int> { [h.Pos] = 0 };
        var cost = new StepCoster(this, h);
        var prev = new Dictionary<Tile, Tile>();
        var pq = new PriorityQueue<Tile, (int, int)>();
        int seq = 0;
        pq.Enqueue(h.Pos, (0, seq++));
        while (pq.TryDequeue(out var cur, out var pri))
        {
            if (cur == target) break;
            if (pri.Item1 > dist[cur]) continue;
            if (gate != null && f.InBounds(cur.X, cur.Y) && cur.Y * w + cur.X < gate.Length && !gate[cur.Y * w + cur.X]) continue;
            // Stepping into a guarded tile ends the move there: don't route through it
            // (except onto the target itself, e.g. the monster being attacked).
            bool guarded = cur != h.Pos && GuardStops(cur, h) && !(guardRatio && WeakGuardOnly(cur, h));
            foreach (var (dx, dy) in Dirs)
            {
                var nx = cur.Offset(dx, dy);
                if (guarded && nx != target) continue;
                if (!Passable(h, nx, target)) continue;
                int gs = GarrisonStep(cur, nx, h, h.Pos);
                if (gs < 0) continue;
                int nd = gs > 0 ? pri.Item1 : pri.Item1 + cost.Cost(cur, nx, h.MovePoints - pri.Item1);
                if (dist.TryGetValue(nx, out var od) && od <= nd) continue;
                dist[nx] = nd;
                prev[nx] = cur;
                pq.Enqueue(nx, (nd, seq++));
            }
        }
        if (!dist.ContainsKey(target)) return null;
        var path = new List<Tile> { target };
        while (path[^1] != h.Pos) path.Add(prev[path[^1]]);
        path.Reverse();
        return path;
    }

    /// <summary>
    /// <see cref="StepCost"/> with the hero's constant parts (settings 00b4ffe0, ship mode) taken once. The floods pass
    /// as the movement left the start's movement points minus the node's cost (00c08890 → 00c07f80 param 5 = pf +0x50 −
    /// node w2, pf +0x50 = settings +0x30 = hero vf 0xf4), so the diagonal rule of 00ca9a70 only acts within today.
    /// </summary>
    readonly struct StepCoster
    {
        readonly MoveCostSettings _s;
        readonly int _mode;
        readonly AdvMap _map;

        public StepCoster(Adventure g, HeroState h)
        {
            _map = g.Map;
            _s = g.MoveCostSettingsFor(h);
            _mode = h.InBoat ? 1 : 0;
        }

        public int Cost(Tile from, Tile to, int left)
        {
            var f = _map.Floor(to.Floor);
            if (f == null) return int.MaxValue;
            var (ground, road) = GroundAndRoad(f, to.X, to.Y);
            return ExeStepCost(ground, road, from.X != to.X && from.Y != to.Y, left, _s, _mode);
        }
    }

    /// <summary>
    /// Pooled per-tile arrays of one flood: distance / parent (valid while the tile's stamp is the current generation) and
    /// the memoised tile tests (<see cref="Passable"/> as an end tile, the "may cross" test, the guard test). A flood never
    /// changes the game state, so a test answers the same every time the flood asks it.
    /// </summary>
    internal sealed class FloodScratch
    {
        public int[] Dist = Array.Empty<int>(), Prev = Array.Empty<int>();
        int[] _stamp = Array.Empty<int>(), _memoStamp = Array.Empty<int>();
        // Per tile: bits 0 / 1 the end-tile test known / value, bits 2 / 3 the cross test, bits 4 / 5 the guard test.
        byte[] _memo = Array.Empty<byte>();
        int _gen;
        public readonly PriorityQueue<int, (int, int)> Queue = new();

        [ThreadStatic] static Stack<FloodScratch>? _pool;

        public static FloodScratch Rent(int n)
        {
            var pool = _pool ??= new();
            var fs = pool.Count > 0 ? pool.Pop() : new FloodScratch();
            if (fs.Dist.Length < n)
            {
                fs.Dist = new int[n]; fs.Prev = new int[n]; fs._stamp = new int[n]; fs._memoStamp = new int[n]; fs._memo = new byte[n];
                fs._gen = 0;
            }
            if (++fs._gen == int.MaxValue) { Array.Clear(fs._stamp); Array.Clear(fs._memoStamp); fs._gen = 1; }
            fs.Queue.Clear();
            return fs;
        }

        public static void Return(FloodScratch fs) => (_pool ??= new()).Push(fs);

        public bool Has(int i) => _stamp[i] == _gen;
        public void Set(int i, int d) { _stamp[i] = _gen; Dist[i] = d; }

        byte Memo(int i)
        {
            if (_memoStamp[i] != _gen) { _memoStamp[i] = _gen; _memo[i] = 0; }
            return _memo[i];
        }

        /// <summary><c>Passable(h, t, target)</c>, memoised (the target is fixed for the flood).</summary>
        public bool Enter(int i, Adventure g, HeroState h, Tile t, Tile target)
        {
            byte m = Memo(i);
            if ((m & 1) != 0) return (m & 2) != 0;
            bool r = g.Passable(h, t, target);
            _memo[i] = (byte)(m | 1 | (r ? 2 : 0));
            return r;
        }

        /// <summary><c>Passable(h, t, (−1, −1))</c> (a tile a path may cross), memoised.</summary>
        public bool Cross(int i, Adventure g, HeroState h, Tile t)
        {
            byte m = Memo(i);
            if ((m & 4) != 0) return (m & 8) != 0;
            bool r = g.Passable(h, t, new Tile(-1, -1, t.Floor));
            _memo[i] = (byte)(m | 4 | (r ? 8 : 0));
            return r;
        }

        /// <summary><c>GuardStops(t, h)</c> (the guard map), memoised.</summary>
        public bool Guarded(int i, Adventure g, HeroState h, Tile t)
        {
            byte m = Memo(i);
            if ((m & 16) != 0) return (m & 32) != 0;
            bool r = g.GuardStops(t, h);
            _memo[i] = (byte)(m | 16 | (r ? 32 : 0));
            return r;
        }
    }

    /// <summary>
    /// CSetWalkPathCmd 004308f0: the hero's stored path becomes the route to the target (none: cleared). The path is
    /// state, so it travels with the command to every peer and is saved with the game. The click handlers search it in
    /// path mode 0 (00600060 / 006007f0 / 00600e70 → 00ceb710): with the fog gate (<see cref="FogGate"/>).
    /// </summary>
    string? DoSetWalkPath(SetWalkPathCmd c)
    {
        var h = S.Hero(c.HeroId);
        if (h == null || h.Owner != Current.Index) return "not your hero";
        var path = c.To == h.Pos ? null : FindPath(h, c.To, fog: true);
        h.WalkPath = path is { Count: > 1 } ? path : null;
        return null;
    }

    /// <summary>
    /// After a move: a stored path the move followed keeps its unwalked part (from the hero's tile on), so Space walks on
    /// the next day (006049d0 reads it back, vf 0x1c); it is dropped once walked to its end or when the move went
    /// elsewhere. UNVERIFIED: the exe's walker consumes the stored path itself (indices at movable +0x28 / +0x24 of the
    /// interface, 008e4340); dropping the path on a move to another target is ours (the exe's clicks set a new path first).
    /// </summary>
    void TrimWalkPath(HeroState h, Tile to)
    {
        if (h.WalkPath is not { } wp) return;
        int at = wp[^1] == to ? wp.IndexOf(h.Pos) : -1;
        h.WalkPath = at >= 0 && at < wp.Count - 1 && h.Alive ? wp.GetRange(at, wp.Count - at) : null;
    }

    string? DoMove(MoveHeroCmd c, bool scripted = false)
    {
        var err = DoMoveSteps(c, scripted);
        if (err == null && S.Hero(c.HeroId) is { } mh) TrimWalkPath(mh, c.To);
        return err;
    }

    string? DoMoveSteps(MoveHeroCmd c, bool scripted)
    {
        var h = S.Hero(c.HeroId);
        if (h == null || (!scripted && h.Owner != Current.Index)) return "not your hero";
        if (h.PendingLevelUps.Count > 0) return "resolve the level-up first";
        if (c.To == h.Pos) return VisitTile(h, h.Pos) ? null : "nothing to do here";
        var path = c.Route is { } given ? GivenRoute(h, c.To, given) : FindPath(h, c.To);
        if (path == null) return "no path";
        // 00ceb000 → 00ceadc0 (movement type 4): the route ends where the day's points let a move end.
        int routeEnd = MoveType(h) is 2 or 4 ? LevitationRouteEnd(h, path) : path.Count - 1;

        var walked = new List<Tile> { h.Pos };
        for (int i = 1; i < path.Count; i++)
        {
            if (i > routeEnd) break;
            var next = path[i];
            bool isTarget = i == path.Count - 1;
            // 008da460: the route's last step is free (no cost, no affordability test) when 00b4ec00 says so (Snatch).
            int cost = isTarget && SnatchFreeStep(h, next) ? 0 : StepCost(h, h.Pos, next, h.MovePoints);
            if (h.MovePoints < cost) break;

            // Blocking interactions on the target tile happen without moving onto it.
            if (isTarget && (HeroAt(next, h.Id) is { } other))
            {
                if (StopsShortOf(h, other)) h.MovePoints -= cost;
                else WalkLastNode(h, next, cost, walked);
                MoveStep(h, walked);
                return NoArrival(h) ? null : MeetHero(h, other);
            }
            if (isTarget && CaravanAt(next) is { } caravan)
            {
                // A caravan: 00c27d20 answers −1 (no monster, no garrison, no hero) → stop count 0, the last node walked.
                if (!Allied(h.Owner, caravan.Owner) || caravan.Owner == h.Owner) WalkLastNode(h, next, cost, walked);
                MoveStep(h, walked);
                return NoArrival(h) ? null : MeetCaravan(h, caravan);
            }
            if (isTarget && IsWaterTile(next) != h.InBoat && TryShoreStep(h, next, walked, cost))
                return null;
            if (isTarget && MonsterAt(next) is { } mon)
            {
                MoveStep(h, walked);
                h.MovePoints -= cost; // a monster: stop count 1 (00c27d20, IAdvMapObject vf 0x1c), see StopsShortOf
                if (!NoArrival(h)) StartNeutralEncounter(h, mon);
                return null;
            }

            h.MovePoints -= cost;
            h.Pos = next;
            HolderStep(h);
            SyncBoat(h);
            walked.Add(next);
            if (h.InTown != -1 && TownAt(next)?.Object != h.InTown) h.InTown = -1;
            RevealAround(h);

            if (!isTarget && ScriptHooks != null && ScriptHooks.StopMovementAt(h, path[i - 1], next))
            {
                MoveStep(h, walked);
                return null;
            }
            // 008dce20: where the move ends, the guard over the cell (00ceab70) is met first: a neutral stack's fight, or an
            // enemy hero's (a garrison guards only its own cell, the visit below).
            if (GuardAt(next, h) is { } guard && (guard.Hero != null || guard.Object!.Kind == ObjectKind.Monster))
            {
                MoveStep(h, walked);
                if (NoArrival(h)) return null;
                if (guard.Hero is { } enemy) return MeetHero(h, enemy);
                StartNeutralEncounter(h, guard.Object!);
                return null;
            }
            if (isTarget)
            {
                MoveStep(h, walked);
                if (!NoArrival(h)) VisitTile(h, next);
                return null;
            }
        }
        if (walked.Count == 1) return "not enough movement points";
        MoveStep(h, walked);
        return null;
    }

    /// <summary>
    /// A route handed with the move (<see cref="MoveHeroCmd.Route"/>): it must start on the hero and end on the target, one
    /// cell per step on one floor, every cell but the last enterable without an object (<see cref="Passable"/> as a middle
    /// cell, the boat state aside); it is cut at its first cell of another boat state, which becomes the move's last
    /// (boarding / landing ends the move). Else null (no path).
    /// </summary>
    List<Tile>? GivenRoute(HeroState h, Tile target, IReadOnlyList<Tile> route)
    {
        if (route.Count < 2 || route[0] != h.Pos || route[^1] != target) return null;
        var path = new List<Tile> { route[0] };
        bool lifted = Lifted(h), flies = Flies(h) && !h.InBoat;
        var coster = new StepCoster(this, h);
        int left = 0;
        bool inAir = false;
        for (int i = 1; i < route.Count; i++)
        {
            var a = route[i - 1];
            var b = route[i];
            if (a.Floor != b.Floor || Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) != 1) return null;
            path.Add(b);
            // A flier's cell over a refused cell it may fly over (009d1c40), as FindPath.
            bool flown = flies && b != target && !Passable(h, b, b) && FlyOver(b);
            if (!flown && GarrisonStep(a, b, h, route[0]) < 0) return null;
            if (!flown && IsWaterTile(b) != h.InBoat && !(lifted && BoatAt(b) == null)) return Passable(h, b, b) ? path : null;
            if (!flown && i < route.Count - 1 && !Passable(h, b, target)) return null;
            if (lifted)
            {
                // 00c07f80: a crossing is paid from one full day of the type (FindPath).
                bool toAir = flown || IsWaterTile(b) && BoatAt(b) == null;
                if (inAir || toAir)
                {
                    int step = inAir && flies ? FlatStep(a, b) : coster.Cost(a, b, int.MaxValue);
                    if (inAir) { if (left < step || TownEntranceAt(b) || flies && !toAir && ActiveCellAt(b)) return null; left -= step; }
                    else left = LevitationDayMove(h) - step;
                }
                inAir = toAir;
            }
        }
        return Passable(h, target, target) ? path : null;
    }

    /// <summary>
    /// The end of a move onto a hero or a monster (H5_Game.exe 008db430 / 008dffd0 / 008dc9b0 / 008dbb40). When the
    /// route's target holds something to meet (008db430 → +0xe4), the walk is cut short by the stop count +0xe0: 1 for
    /// a hero of the same team, else 00c27d20 (≥ 0): 1 for a monster (IAdvMapObject vf 0x1c) and for a hero standing
    /// free on land (no holder — town, sanctuary — via vf 0x218, not sailing: IAdvMapHero vf 0x24), 0 otherwise. The
    /// walker stops on the node next to the target and the finish (008dbb40) then takes the step onto the target with
    /// 008da460 — the cost is paid (free by Snatch, 00b4ec00) and the move is refused when the points do not cover
    /// it — before the arrival 008dce20 meets / attacks; the hero stays where he stopped. With a stop count of 0 the
    /// route's last node is walked (<see cref="WalkLastNode"/>).
    /// </summary>
    bool StopsShortOf(HeroState h, HeroState other) =>
        Allied(h.Owner, other.Owner) || (!other.InBoat && other.InTown == -1 && other.InGarrison == null);

    /// <summary>
    /// A stop count of 0 (008dffd0 cuts the route by 1 + 0): the walker 008dc9b0 takes the route's last node like every
    /// other — paid by 008da460 (free by Snatch), the hero placed on it (vf 0x30 = 008dde10) — before the finish
    /// 008dbb40 and the arrival. A sailing target: the step is paid, the hero is kept next to it (two ships on one cell
    /// are not modelled).
    /// </summary>
    void WalkLastNode(HeroState h, Tile next, int cost, List<Tile> walked)
    {
        h.MovePoints -= cost;
        if (IsWaterTile(next) || h.InBoat) return;
        h.Pos = next;
        HolderStep(h);
        walked.Add(next);
        if (h.InTown != -1 && TownAt(next)?.Object != h.InTown) h.InTown = -1;
        RevealAround(h);
    }


    /// <summary>
    /// H5_Game.exe 00b4ec00, tested by the step 008da460 (CAdvMapHero vf 0x20) before the cost when the route has one
    /// step left: with Snatch (hero vf 0x174(0xa8) &gt; 0) the step is free when the destination holds (00cea350: a
    /// movable standing there, else the map cell's object) something that is not a garrison (vf 0x50) or a tent
    /// (vf 0x58, keymaster and border guard) and is interactive (vf 0x28: every building, treasure, artifact,
    /// monster, town…), a hero (vf 0x2c) or a ship (vf 0x38) — a caravan answers none; with nothing there, when the
    /// hero sails (IAdvMapHero vf 0x24, the ship +0x174) and the tile is land (00bcc310 +8 = 1).
    /// </summary>
    bool SnatchFreeStep(HeroState h, Tile to)
    {
        if (!h.HasPerk(SnatchPerk)) return false;
        if (HeroAt(to, h.Id) != null || BoatAt(to) != null) return true;
        if (CaravanAt(to) != null) return false;
        if (ActiveAt(to) is { } l)
            foreach (int i in l)
            {
                if (S.Objects.TryGetValue(i, out var os) && os.Removed) continue;
                var o = O(i);
                return o.Kind is not (ObjectKind.Garrison or ObjectKind.Tent or ObjectKind.Static or ObjectKind.Stand);
            }
        return h.InBoat && !IsWaterTile(to);
    }

    void MoveStep(HeroState h, List<Tile> walked)
    {
        if (walked.Count > 1) Emit(new HeroMoved(h.Id, walked.ToList(), h.MovePoints));
    }

    string? MeetHero(HeroState h, HeroState other)
    {
        if (Allied(h.Owner, other.Owner))
        {
            Emit(new ObjectVisited(h.Id, -1, $"meet:{other.Id}"));
            return null;
        }
        if (Refused(h, other.Id, -1)) return null;
        StartBattle(h, other.Id, -1, other.Pos, other.Army.Live().Select(s => s.Snapshot()).ToList(), siege: false);
        return null;
    }

    // ------------------------------------------------------------------ vision

    /// <summary>
    /// The hero's sight, CHero vf 0x230 = 00b4bfd0 (<see cref="ReckonRadius"/>): a fixed 12 (not DefaultStats
    /// BaseHeroLookRange), Scouting → 12 + Scouting_VisibilityIncrease, + DisguiseAndReckon_VisibilityIncrease, + 4 with a
    /// Crown of Many Eyes; never below 0.
    /// </summary>
    public int LookRange(HeroState h) => ReckonRadius(h);

    /// <summary>
    /// Every hero reveal goes through 0098f4e0 mode 1 (r = hero vf 0x230, immediate, main layer): the placement 008e36c0
    /// (hire, deploy, summon), the position set CAdvMapHero vf 0x10 = 008e2e80 (each step of the walker 008dc9b0, teleports,
    /// boarding), the reveal command 00427100 and the Scouting / Disguise and Reckon learn (00b54770) — so the owner's
    /// allies see it too (<see cref="RevealShared"/>). Only the map start's hero loop (004fc9d0) is own fog only.
    /// </summary>
    void RevealAround(HeroState h)
    {
        if (PlayerByIndex(h.Owner) is { } p) RevealShared(p, h.Pos, LookRange(h));
    }

    /// <summary>
    /// The IAdvMapFlagged objects (object vf 4 ≠ 0; the floor registry +0x60 that 00997160 fills with them, read by floor
    /// vf 0x28 = 0099d520): towns, mines, abandoned mines, dwarven warrens, dwellings, garrisons, and the
    /// CAdvMapBuildingFlagged buildings — the map loader 0041d360 builds those only for BUILDING_LIGHTHOUSE and
    /// BUILDING_DEN_OF_THIEVES. Ships are flagged too but have no map object here (<see cref="BoatState.Owner"/>).
    /// </summary>
    public static bool IsFlagged(MapObject o) => o.Kind is ObjectKind.Town or ObjectKind.Mine or ObjectKind.AbandonedMine
        or ObjectKind.DwarvenWarren or ObjectKind.Dwelling or ObjectKind.Garrison
        || o.Kind == ObjectKind.Building && o.Shared.Type is "BUILDING_LIGHTHOUSE" or DenOfThieves;

    /// <summary>The sight of a flagged object: a fixed 12 (an immediate in 004fc9d0 and 00451f90; no fort level, building or capital term).</summary>
    public const int FlaggedSightRadius = 12;

    /// <summary>
    /// The map start's reveal (0041ecd0 → IPlayer vf 0x198 = 004fd510: floors 0 and 1 → 004fc9d0, after the fog reset
    /// vf 0x194; not run on a load, the fog layers are saved with the player, 00501940 fields 0x12 / 0x13): loop 1, every
    /// flagged object of the floor the player owns → 0098f4e0(12, open, main layer, mode 1) = its own fog and the allies'
    /// (<see cref="RevealShared"/>); loop 2, every hero of his on the floor → his own fog only (vf 0x1b0 direct, r = hero
    /// vf 0x230 = <see cref="LookRange"/>). Loop 3 (the multiplayer ghosts, world vf 0x8c) has no counterpart here.
    /// </summary>
    void RevealOwned(PlayerState p)
    {
        foreach (var t in S.Towns.Where(t => t.Owner == p.Index)) RevealShared(p, t.Pos, FlaggedSightRadius, emit: false);
        foreach (var o in Map.Objects)
        {
            if (o.Kind == ObjectKind.Town || !IsFlagged(o)) continue;
            if (!S.Objects.TryGetValue(o.Index, out var os) || os.Removed || os.Owner != p.Index) continue;
            RevealShared(p, o.Pos, FlaggedSightRadius, emit: false);
        }
        foreach (var h in S.Heroes.Where(h => h.Alive && h.Owner == p.Index)) Reveal(p, h.Pos, LookRange(h), emit: false);
    }

    /// <summary>
    /// A flagged object's new owner (CAdvMapFlagged::SetOwner 004530e0 → 00451f90, for any new owner but none): the
    /// object's position (vf 0xa4) → 0098f4e0(12, 1, 0, mode 1). Losing an object closes nothing (00451f90 with no owner
    /// only clears +0xd0 / +0xe8).
    /// </summary>
    void RevealCaptured(PlayerState p, Tile pos) => RevealShared(p, pos, FlaggedSightRadius);

    /// <summary>
    /// 0098f4e0 mode 1: the player's own fog (vf 0x1b0), then for players 1..8 other than him that exist (vf 0x68), in
    /// id order, each in his team (00a85030: vf 0x14 equal) that he doesn't deny (vf 0x22c = 004fbee0: allied and not in
    /// +0x66c, <see cref="PlayerState.FogDeniedAllies"/>) gets the same circle opened in his fog.
    /// </summary>
    void RevealShared(PlayerState p, Tile c, int r, bool emit = true)
    {
        Reveal(p, c, r, emit);
        foreach (var a in S.Players.OrderBy(x => x.Index))
            if (a != p && SharesFogWith(p, a)) Reveal(a, c, r, emit);
    }

    /// <summary>vf 0x22c = 004fbee0: same team (00a85030) and not in the player's +0x66c list.</summary>
    bool SharesFogWith(PlayerState p, PlayerState ally) =>
        Allied(p.Index, ally.Index) && p.FogDeniedAllies?.Contains(ally.Index) != true;

    /// <summary>
    /// vf 0x228 = 004fd550 (AllowOpenFogOfWarForAlly's command 0042a0e0, and the map's DenyFogOfWarForAllies): deny adds
    /// the ally to +0x66c unless there, allow removes him.
    /// </summary>
    internal static void DenyFogForAlly(PlayerState p, int ally, bool deny)
    {
        if (deny)
        {
            p.FogDeniedAllies ??= new();
            if (!p.FogDeniedAllies.Contains(ally)) p.FogDeniedAllies.Add(ally);
        }
        else if (p.FogDeniedAllies != null)
        {
            p.FogDeniedAllies.Remove(ally);
            if (p.FogDeniedAllies.Count == 0) p.FogDeniedAllies = null;
        }
    }

    /// <summary>AllowOpenFogOfWarForAlly(player, ally, allow) (005e51f0, ids 1..8 checked by the caller): no-op for a player not in the game.</summary>
    public void ScriptAllowFogForAlly(int player, int ally, bool allow)
    {
        if (PlayerByIndex(player) is { } p) DenyFogForAlly(p, ally, !allow);
    }

    void Reveal(PlayerState? p, Tile c, int r, bool emit = true)
    {
        if (p == null) return;
        var f = Map.Floor(c.Floor);
        if (f == null || c.Floor >= p.Explored.Count) return;
        var ex = p.Explored[c.Floor];
        int n = 0;
        // 004fc170: the square clipped to the floor without its border (+0xe0 per floor = floor vf 0x68 = the map's
        // BorderSize, set by the fog reset 004ffd30): border .. size − border − 1; inside it the disc dx² + dy² ≤ r².
        int b = Map.BorderSize;
        for (int y = Math.Max(b, c.Y - r); y <= Math.Min(f.Height - b - 1, c.Y + r); y++)
            for (int x = Math.Max(b, c.X - r); x <= Math.Min(f.Width - b - 1, c.X + r); x++)
            {
                int dx = x - c.X, dy = y - c.Y;
                if (dx * dx + dy * dy > r * r) continue;
                int i = y * f.Width + x;
                if (!ex[i]) { ex[i] = true; n++; }
            }
        if (emit && n > 0) Emit(new TilesRevealed(p.Index, c.Floor, n));
    }
}
