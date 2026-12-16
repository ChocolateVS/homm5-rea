using H5.Core.Numerics;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.AI;

// The destination search of one hero (exe 0086c010 wave spread → 00a7af80 per destination (free scan 00a78400,
// evaluator 00a78b60 with the value pool 00bc5740 / the visit simulation 00bc5480) → 00a7b630 choice with the
// strategic propagation 00a79700 and the value 00a78940).
public sealed partial class OriginalAdventureAI
{
    /// <summary>A destination record (exe 0x48-byte element): cell, state, value, cost, critical, strategic parts.</summary>
    sealed class Candidate
    {
        public MapObject O = null!;
        public Tile Tile;
        public int Cost;
        public int State;
        public long Value;
        public bool Critical;
        public int StratState;
        public long StratValue;
        /// <summary>Threat answered by going there (FUN_00c28c30 reserves it for this hero).</summary>
        public ThreatRecord? Threat;
    }

    readonly Dictionary<int, int> _lastCost = new();
    Dictionary<int, (int State, long Value)>? _before;
    /// <summary>The (state, value) of the hero's last choice (00a7b630 output +0x44), kept with the remembered target.</summary>
    readonly Dictionary<int, (int State, long Value)> _lastBest = new();

    /// <summary>"merge" of two states (00a79700 / 00a78940): a negative one dominates, else the larger.</summary>
    public static int MergeState(int a, int b) { int m = Math.Min(a, b); return m < 0 ? m : Math.Max(a, b); }

    /// <summary>FUN_005ff750 "bad": state &lt; 0, or state 0 with a negative value.</summary>
    static bool Bad(int state, long value) => state < 0 || (state == 0 && value < 0);

    static bool Positive(int state, long value) => state > 0 || (state == 0 && value > 0);

    Destination? ChooseDestination(Engine.Adventure g, HeroState h, Dictionary<int, HeroRole> roles, AdventureDifficulty diff, AdventureAiStats st, HashSet<int> claimed)
    {
        var r = new Box<Destination?>();
        foreach (var _ in ChooseDestinationSteps(g, h, roles, diff, st, claimed, r)) { }
        return r.Value;
    }

    /// <summary>
    /// <see cref="ChooseDestination"/> in the exe's phases: the preparation is phase 10 (0086c570: the danger check,
    /// then 0086c010 with attempt −1), each search attempt one phase-11 call (0086c010: one wave spread and its choice;
    /// a found destination goes on to the step decision in the same call). The result lands in <paramref name="result"/>.
    /// </summary>
    IEnumerable<AiPhase> ChooseDestinationSteps(Engine.Adventure g, HeroState h, Dictionary<int, HeroRole> roles, AdventureDifficulty diff,
                                                AdventureAiStats st, HashSet<int> claimed, Box<Destination?> result)
    {
        var role = roles.GetValueOrDefault(h.Id, HeroRole.Freelancer);
        // 0086c570: the danger map (AI +0xc4 → pf +0xc) only with CheckHeroesDanger, and not for a PB_HUNTER player while
        // some playing player is PB_VICTIM (00866bd0; player vf 0x21c = the map player record's Behaviour +0x20).
        var danger = diff.CheckHeroesDanger && !HunterWithVictim(g, h.Owner) ? DangerMap(g, h, st, diff) : null;
        // 0086c010 with attempt −1 (+0x70 < 0): the Summon Creatures decision 00869430, then the attempts.
        SummonStep(g, st, h, role);
        double myPower = g.ArmyPower(h.Army.Live(), h);
        int? remembered = _lastTarget.ContainsKey(h.Id) && _lastCost.TryGetValue(h.Id, out int lc) ? lc : null;
        var limits = SearchLimits(role, diff, remembered, h.MovePoints, PlayerInDanger(g, h.Owner, EndangeredTowns(g, diff, h.Owner)));
        // The wave spread (exe FUN_00c08be0 from 0086c010), once per attempt with that attempt's limit (+0x74): pathfinder
        // mode 1 with the spell settings (00ceb670 → 00ceb190 flag 1), the destination evaluator on the guards on the way
        // (pf +0x94 = AI +0xc8) and the boat provider (pf +0xa4 = AI +0xd8): ships are boarded, left and built on the way
        // (see SpellFlood). The node tuples make a narrower flood differ from a cut of a wider one, so each attempt floods.
        _dd = DimensionDoorSettingsFor(g, h, st);
        var guardValues = new Dictionary<int, (int, long)>();
        var ai = new AiFloodSettings(m => GuardValue(g, h, m, diff, st, guardValues), Slipways(g, h.Owner), danger);
        var cache = new Dictionary<int, (int, long)>();
        _before = null;
        foreach (int limit in limits)
        {
            yield return AiPhase.Search;
            _spellFlood = g.SpellFlood(h, limit, _dd, ai);
            var costs = _spellFlood.Costs();
            var within = new Box<Destination?>();
            foreach (var p in ChooseWithin(g, h, role, roles, diff, st, claimed, myPower, limit, costs, cache, within)) yield return p;
            var best = within.Value;
            if (best != null && _spellFlood.Route(best.Value.Tile) != null) { result.Value = best; yield break; }
        }
    }

    /// <summary>
    /// The destination evaluator (value pool 00bc5740) on a neutral stack met on the way (pf +0x94 from 009d19a0 /
    /// 009d1700): the stack's destination value with its tile and no cost, cached per search.
    /// </summary>
    (int, long) GuardValue(Engine.Adventure g, HeroState h, MapObject m, AdventureDifficulty diff, AdventureAiStats st, Dictionary<int, (int, long)> cache)
    {
        if (cache.TryGetValue(m.Index, out var v)) return v;
        g.S.Objects.TryGetValue(m.Index, out var os);
        return cache[m.Index] = ValueOf(g, h, m, os, m.Pos, 0, diff, st);
    }

    /// <summary>
    /// Slipways where the player can have a ship built now (boat provider vf 0 = 00bcbd80 on the cell's +0x20 object):
    /// a map shipyard, or a town of the player, whose slipway is free water, and a purse that pays the cost (resources /
    /// cost ≥ 1.0, 009d0500). The cost is a ship's; a town whose TB_SHIPYARD record (town vf 0x30) is below level 1 adds
    /// the building's next level (00cd4180) and is left out while its build period runs (town vf 0x9c = 00cce4e0); the
    /// step then builds it first (0086b6d0, CUpgradeTownBuildingCmd 005e91f0).
    /// GAP-detail: the ship's price is our ship cost (town vf 0x30 / 004341f0 not decoded).
    /// </summary>
    public static Dictionary<Tile, int> Slipways(Engine.Adventure g, int me)
    {
        var r = new Dictionary<Tile, int>();
        if (g.Player(me) is not { } p) return r;
        foreach (var o in g.Map.Objects)
        {
            var need = new Purse();
            need[Purse.Gold] = Engine.Adventure.ShipCostGold;
            need[Purse.Wood] = Engine.Adventure.ShipCostWood;
            if (o.Kind == ObjectKind.Town)
            {
                if (g.S.Town(o.Index) is not { } t || t.Owner != me) continue;
                if (t.MaxLevel.ContainsKey(ShipyardBuilding) && t.Level(ShipyardBuilding) < 1)
                {
                    if (g.BuildPeriodRunning(t)) continue;
                    var c = NextLevelCost(g, t, ShipyardBuilding);
                    for (int i = 0; i < 7; i++) need[i] += c[i];
                }
            }
            else if (o.Kind != ObjectKind.Shipyard) continue;
            if (g.S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
            if (Affordable(p.Purse, need) < 1.0f) continue;
            if (g.ShipyardStatus(o.Index) == "ok" && g.SlipwayOf(o.Index) is { } s) r.TryAdd(s, o.Index);
        }
        return r;
    }

    const string ShipyardBuilding = "TB_SHIPYARD";

    /// <summary>
    /// One attempt's destinations and choice (00a7af80 per destination, 00a7b630); the result lands in
    /// <paramref name="result"/>. After every destination valued afresh (a visit simulation can take tens of
    /// milliseconds) it pauses (<see cref="AiPhase.Within"/>: the same phase call goes on in the next pump call).
    /// </summary>
    IEnumerable<AiPhase> ChooseWithin(Engine.Adventure g, HeroState h, HeroRole role, Dictionary<int, HeroRole> roles, AdventureDifficulty diff, AdventureAiStats st,
                              HashSet<int> claimed, double myPower, int maxCost, Dictionary<Tile, int> costs,
                              Dictionary<int, (int, long)> cache, Box<Destination?> result)
    {
        var rng = new Rng(Mix(g.S.Rng.S0, (ulong)g.S.Day, (ulong)h.Owner, (ulong)h.Id));
        bool hasLast = _lastTarget.TryGetValue(h.Id, out var last);
        bool targetOk = hasLast && costs.ContainsKey(last);
        var dests = new List<Candidate>();
        foreach (var o in SearchObjects(g, h))
        {
            if (o.Pos.Floor != h.Pos.Floor || o.Kind is ObjectKind.Static or ObjectKind.Stand or ObjectKind.Unknown || claimed.Contains(o.Index)) continue;
            if (g.S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
            var tile = o.Kind is ObjectKind.Monster or ObjectKind.Hero ? o.Pos : o.FirstActiveTile;
            // Move cost = the flood's path cost to the destination tile (record +0x18); unreached tiles are not found.
            if (tile == h.Pos || !costs.TryGetValue(tile, out int cost) || cost > maxCost) continue;
            if (IsTeleport(o) || !FreeScan(g, h, role, o, tile, cost, targetOk)) continue;
            if (!cache.TryGetValue(o.Index, out var sv))
            {
                cache[o.Index] = sv = ValueOf(g, h, o, os, tile, cost, diff, st);
                yield return AiPhase.Within;
            }
            var d = new Candidate { O = o, Tile = tile, Cost = cost, State = sv.Item1, Value = sv.Item2 };
            // Priority 1 only adds SearchPositiveAttractorValue (00bc5740): the script reference's "the AI will not risk
            // its heroes" has no test of its own in the exe; a refused fight keeps its negative state. Guards on the way
            // and the danger map are in the flood's node tuples (merged below as 00a78940 does).
            Protect(g, st, diff, h, roles, d, costs);
            dests.Add(d);
        }
        if (GrailDestination(h, costs) is { } gd && gd.Cost <= maxCost)
            dests.Add(new Candidate { O = GrailSpot, Tile = gd.Tile, Cost = gd.Cost, Value = gd.Value });
        StrategicPropagation(g, h, st, diff, dests);

        // The choice (FUN_00a7b630).
        int T = st.SearchAverageTerrainCost;
        Candidate? chosen = null;
        int bestState = 0;
        long bestValue = 0;
        if (targetOk && _lastBest.TryGetValue(h.Id, out var prev))
        {
            int c = costs[last];
            bestState = prev.State;
            bestValue = c > T ? (long)T * prev.Value * 3 / (2L * c) : prev.Value;
            var o = g.Map.Objects.FirstOrDefault(x => x.Kind is ObjectKind.Monster or ObjectKind.Hero ? x.Pos == last : x.FirstActiveTile == last);
            if (o != null) chosen = new Candidate { O = o, Tile = last, Cost = c, State = prev.State, Value = bestValue };
        }
        var dangerCleared = new HashSet<Tile>();
        foreach (var d in dests)
        {
            if (Positive(bestState, bestValue) && d.State == 0 && d.Value == 0) continue;   // "discarded neutral for positive previous"
            int s = MergeState(d.State, d.StratState);
            long v = d.Value + d.StratValue;
            // 00a78940: the destination node's tuples join the record: node +0x20 (the guards merged on the way), then
            // node +0x30 (the danger tuple) whose state −1 becomes 0 when the merged state is 3 or the record answers a
            // threat (+0x40); the values add.
            if (_spellFlood != null && _spellFlood.Nodes.TryGetValue(d.Tile, out var fn))
            {
                s = MergeState(s, fn.State);
                v += fn.Value;
                // The cleared state is written to the node (+0x30 = 0), so a later record on the tile sees 0 too.
                if (fn.DangerState == -1 && (s == 3 || d.Threat != null)) dangerCleared.Add(d.Tile);
                int ds = dangerCleared.Contains(d.Tile) ? 0 : fn.DangerState;
                s = MergeState(s, ds);
                v += fn.DangerValue;
            }
            v = hasLast && last == d.Tile
                ? OldTargetValue(v, (float)st.SearchOldTargetMultiplier)
                : RandomizedValue(v, rng.Range(1, Math.Max(1, st.SearchBestPositionRandomFactor)), st.SearchBestPositionRandomFactor);
            v = DiscountedValue(s, v, d.Cost, T);
            if (d.Critical || Better(s, v, bestState, bestValue))
            {
                chosen = d;
                bestState = s;
                bestValue = v;
                if (d.Critical) break;
            }
        }
        if (chosen == null || !(Positive(bestState, bestValue) || chosen.Critical)) yield break;
        _lastBest[h.Id] = (bestState, bestValue);
        if (chosen.Threat is { } tr) tr.Defender = h.Id;
        result.Value = new Destination(chosen.O.Index, chosen.Tile, bestValue, chosen.Cost, chosen.Critical);
    }

    /// <summary>
    /// The route re-search of the step decision (exe 008675f0, 0x008677e0..0x0086791e) from route node
    /// <paramref name="from"/>: 00c07920 resets the second pathfinder, 00c08be0 floods from the node (00c07110: its
    /// position only; the hero's boat state, w4 = the hero's movement points, w2 = w3 = 0 — nothing is taken off for
    /// the way to the node) with path mode 4 (00c076d0(4, hero vf 0x258): +0x43..+0x49, +0x63, +0x65 cleared, so the
    /// guards on the way are not valued and a guarded tile ends the walk, as the plain flood), no boat provider
    /// (0086ef40), no spells (settings +0x34 / +0x35 / +0x36 / +0x40 cleared after 00ceb670), no danger (pf +0xc = 0),
    /// limit CollectPathBonusesMaxCost (+0x2ec) halved for a critical command (+0x1c). Then 00a7b630(command, hero,
    /// node, world, pathfinder, 0, limit, 0, 0, rng, evaluator, +0xdc, 0, 1, 0, 1): 00a7af80 takes the nodes with
    /// w3 ≤ w2 (its param 9 = 0) holding an object, with the free scan from the node, the evaluator without threats
    /// (no protection, 00a78b60 param 12 = 0) and no strategic propagation (00a79700 / 00a79bf0 skipped); the
    /// choice in bonus mode (param 16 = 1; 0x00a7ba4d..0x00a7bb38): the best starts as the start node's tuple
    /// (00a7af80's result; the record 008675f0 passes with CollectPathBonusesClipValue is only read in the other mode
    /// and receives the best), the neutral skip and the value (00a78940: node tuple, old target or random factor,
    /// distance discount) as in the search; a candidate that is not positive is dropped, else its Chebyshev distance
    /// to the node (00a7c120, another floor 0x7fffffff) must not exceed the best's — on a tie it must be strictly
    /// better (008664f0) — while a best distance above 0 is held; a critical one would be taken and end the loop.
    /// Found when a destination is chosen and its tuple is positive (or it is critical).
    /// GAP-details: the exe's rng (AI +0xc0) is one stream; ours is seeded per search (here also by the node index);
    /// the candidates come in map-object order (the exe's in its node list order); the vf 0x1c object of 00a7af80's
    /// tail is not evaluated (as in the search).
    /// </summary>
    (Destination Dest, int State, long Value)? RouteReSearch(Engine.Adventure g, HeroState h, Tile from, int j, bool critical,
                                                            Dictionary<int, HeroRole> roles, AdventureDifficulty diff, AdventureAiStats st, HashSet<int> claimed)
    {
        int limit = st.CollectPathBonusesMaxCost / (critical ? 2 : 1);
        var flood = g.SpellFlood(h, limit, default, null, from);
        var costs = new Dictionary<Tile, int>();
        foreach (var (t, n) in flood.Nodes)
            if ((uint)n.Priority <= (uint)n.Cost) costs[t] = n.Cost;
        var role = roles.GetValueOrDefault(h.Id, HeroRole.Freelancer);
        bool hasLast = _lastTarget.TryGetValue(h.Id, out var last);
        bool targetOk = hasLast && costs.ContainsKey(last);
        var dests = new List<Candidate>();
        foreach (var o in SearchObjects(g, h))
        {
            if (o.Pos.Floor != h.Pos.Floor || o.Kind is ObjectKind.Static or ObjectKind.Stand or ObjectKind.Unknown || claimed.Contains(o.Index)) continue;
            if (g.S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
            var tile = o.Kind is ObjectKind.Monster or ObjectKind.Hero ? o.Pos : o.FirstActiveTile;
            if (tile == h.Pos || !costs.TryGetValue(tile, out int cost) || (limit > 0 && cost > limit)) continue;
            if (IsTeleport(o) || !FreeScan(g, h, role, o, tile, cost, targetOk, from)) continue;
            var (vs, vv) = ValueOf(g, h, o, os, tile, cost, diff, st);
            dests.Add(new Candidate { O = o, Tile = tile, Cost = cost, State = vs, Value = vv });
        }
        if (GrailDestination(h, costs) is { } gd && (limit <= 0 || gd.Cost <= limit))
            dests.Add(new Candidate { O = GrailSpot, Tile = gd.Tile, Cost = gd.Cost, Value = gd.Value });

        int T = st.SearchAverageTerrainCost;
        var rng = new Rng(Mix(g.S.Rng.S0, (ulong)g.S.Day, (ulong)h.Owner, (ulong)h.Id, (ulong)j));
        var startNode = flood.Nodes[from];
        int bestState = startNode.State, bestDist = 0;
        long bestValue = startNode.Value;
        Candidate? chosen = null;
        foreach (var d in dests)
        {
            if (Positive(bestState, bestValue) && d.State == 0 && d.Value == 0) continue;   // "discarded neutral for positive previous"
            int s = d.State;
            long v = d.Value;
            if (flood.Nodes.TryGetValue(d.Tile, out var fn) && (fn.State != 0 || fn.Value != 0))
            {
                s = MergeState(s, fn.State);
                v += fn.Value;
            }
            v = hasLast && last == d.Tile
                ? OldTargetValue(v, (float)st.SearchOldTargetMultiplier)
                : RandomizedValue(v, rng.Range(1, Math.Max(1, st.SearchBestPositionRandomFactor)), st.SearchBestPositionRandomFactor);
            v = DiscountedValue(s, v, d.Cost, T);
            if (!d.Critical)
            {
                if (!Positive(s, v)) continue;   // "discarded not bonus, because not positive"
                int dist = d.Tile.Floor != from.Floor ? int.MaxValue : Math.Max(Math.Abs(d.Tile.X - from.X), Math.Abs(d.Tile.Y - from.Y));
                if (bestDist > 0 && (dist > bestDist || (dist == bestDist && !Better(s, v, bestState, bestValue)))) continue;   // "discarded bonus, %d >= %d"
                bestDist = dist;
            }
            chosen = d;
            bestState = s;
            bestValue = v;
            if (d.Critical) break;
        }
        if (chosen == null || !(Positive(bestState, bestValue) || chosen.Critical)) return null;
        return (new Destination(chosen.O.Index, chosen.Tile, bestValue, chosen.Cost, chosen.Critical), bestState, bestValue);
    }

    /// <summary>
    /// The objects a search considers: the map objects, with the heroes taken from the game (a hero's map object, if any,
    /// only records its starting place): every other hero standing on the map, as a stand-in object at its tile
    /// (index −1000 − hero id).
    /// </summary>
    static IEnumerable<MapObject> SearchObjects(Engine.Adventure g, HeroState h)
    {
        foreach (var o in g.Map.Objects) if (o.Kind != ObjectKind.Hero) yield return o;
        foreach (var x in g.S.Heroes)
            if (x.Alive && x.Id != h.Id && !x.Garrisoned && !(x.InTown != -1 && x.Owner == h.Owner))
                yield return new MapObject { Index = -1000 - x.Id, Kind = ObjectKind.Hero, Pos = x.Pos, Name = x.DefId };
    }

    /// <summary>
    /// Collector / supplier free scan (exe FUN_00a78400): allied foreign towns are never targets. A commander takes
    /// anything it reaches today and, farther, heroes, towns, ownable objects, artifacts, prisons, tents, monsters and
    /// visitable objects; a collector (supplier) without a valid remembered target takes anything on its floor within
    /// Chebyshev RolesCollectorFreeScanMaxMoves (RolesSupplierFreeScanMaxMoves) tiles (strict), farther a collector only
    /// own / allied towns, dwellings and heroes, a supplier only its partner, heroes it reaches today or the partner's
    /// town; a freelancer everything.
    /// The partner's town is its link town (vf 0x2c8, <see cref="UpdateLinkTown"/>).
    /// UNVERIFIED-detail: the visitable test (vf 0x28 → vf 0x24) is taken as true.
    /// </summary>
    bool FreeScan(Engine.Adventure g, HeroState h, HeroRole role, MapObject o, Tile tile, int cost, bool targetOk, Tile? from = null)
    {
        var at = from ?? h.Pos;   // 00a78400's first argument: the search's start node (a route node in the re-search)
        if (o.Kind == ObjectKind.Town && g.S.Town(o.Index) is { } t && t.Owner != h.Owner && t.Owner >= 0 && SameTeam(g, t.Owner, h.Owner)) return false;
        bool ownable = o.Kind is ObjectKind.Mine or ObjectKind.AbandonedMine or ObjectKind.Dwelling or ObjectKind.DwarvenWarren or ObjectKind.Garrison or ObjectKind.Town;
        int OwnerOf() => o.Kind == ObjectKind.Town ? g.S.Town(o.Index)?.Owner ?? -1 : g.S.Objects.TryGetValue(o.Index, out var x) ? x.Owner : -1;
        switch (role)
        {
            case HeroRole.Commander:
                return true;   // reachable today, or one of the listed kinds — every kind we search qualifies
            case HeroRole.Collector:
            case HeroRole.Supplier:
            {
                int lim = role == HeroRole.Collector ? _stats!.RolesCollectorFreeScanMaxMoves : _stats!.RolesSupplierFreeScanMaxMoves;
                if (tile.Floor == at.Floor && !targetOk && Math.Max(Math.Abs(tile.X - at.X), Math.Abs(tile.Y - at.Y)) < lim) return true;
                if (role == HeroRole.Collector)
                {
                    if (ownable)
                    {
                        if (o.Kind is not (ObjectKind.Town or ObjectKind.Dwelling)) return false;
                        int ow = OwnerOf();
                        return ow >= 0 && SameTeam(g, ow, h.Owner);
                    }
                    if (o.Kind == ObjectKind.Hero)
                        return g.S.Heroes.FirstOrDefault(x => x.Alive && x.Pos == o.Pos) is { } oh && SameTeam(g, oh.Owner, h.Owner);
                    return false;
                }
                int partner = h.AiPartner;
                if (o.Kind == ObjectKind.Hero)
                    return g.S.Heroes.FirstOrDefault(x => x.Alive && x.Pos == o.Pos) is { } oh && (oh.Id == partner || cost <= h.MovePoints);
                if (o.Kind == ObjectKind.Town)
                    return partner >= 0 && LinkTown(partner) == o.Index;   // the partner's link town (vf 0x2c8)
                return false;
            }
            default:
                return true;
        }
    }

    /// <summary>
    /// Value of visiting an object (exe value pool 00bc5740): the object's provider gives it directly
    /// (<see cref="DirectValue"/>) or the visit is simulated (<see cref="SimulatedVisit"/>); a good result reachable
    /// today becomes state 1 for an enemy hero, or an enemy town without heroes and garrison; then the script attractors
    /// (−1 / +1 add ∓Search{Negative,Positive}AttractorValue, 2 sets state 3).
    /// </summary>
    (int State, long Value) ValueOf(Engine.Adventure g, HeroState h, MapObject o, ObjState? os, Tile tile, int cost, AdventureDifficulty diff, AdventureAiStats st)
    {
        var (s, v) = DirectValue(g, h, o, os, diff, st) ?? SimulatedVisit(g, h, o, tile, cost, diff, st);
        if (!Bad(s, v) && cost <= h.MovePoints)
        {
            if (o.Kind == ObjectKind.Hero && g.S.Heroes.FirstOrDefault(x => x.Alive && x.Pos == o.Pos) is { } oh && !SameTeam(g, oh.Owner, h.Owner)) s = 1;
            if (o.Kind == ObjectKind.Town && g.S.Town(o.Index) is { } t && !SameTeam(g, t.Owner, h.Owner) &&
                TownHeroes(g, t) is { Garrison: null, Visitor: null } && t.Garrison.StackCount() == 0) s = 1;
        }
        switch (AttractorPriority(g, h, o))
        {
            case -1: v -= st.SearchNegativeAttractorValue; break;
            case 1: v += st.SearchPositiveAttractorValue; break;
            case 2: s = 3; break;
        }
        return (s, v);
    }

    /// <summary>
    /// Providers that answer directly (provider vf 4 = 1): artifacts (FUN_004ec5d0: artifact value, a scroll by its
    /// spell), neutral monsters (004eee00, <see cref="MonsterFightValue"/>, a refused fight is state −1), shrines
    /// (00a808f0: the spell's value when the hero is no Barbarian and does not know it), mines (00b088a0 / 008b5680 /
    /// 00ce30f0: not allied — guarded → the fight, else production × IncomeMultiplier), keymaster tents (00bc93f0: a
    /// missing key → ValueOfBorderGuardKey), garrisons (00ca4710: the fight), shipyards / signs (0). Null → simulate.
    /// GAP-details: the per-kind direct values of CAdvMapBuilding (00b01af0) and CAdvMapTreasure (00a832b0) are not
    /// decoded, so those are simulated; enemy heroes keep the reconstructed value (their provider 00bc3ee0 is not
    /// decoded); fights against guards use <see cref="AttackerWins"/> for mines / garrisons.
    /// </summary>
    (int, long)? DirectValue(Engine.Adventure g, HeroState h, MapObject o, ObjState? os, AdventureDifficulty diff, AdventureAiStats st)
    {
        switch (o.Kind)
        {
            case ObjectKind.Artifact:
                if (os?.SpellId is { } scroll) return (0, SpellValue(g, st, scroll));
                var art = os?.ArtifactId ?? o.ArtifactId ?? o.RewardArtifact;
                return (0, art != null ? ArtifactItemValue(g, st, art) : 0);
            case ObjectKind.Monster:
                if (os == null) return (0, 0);
                return MonsterFightValue(g, st, diff, h, os.Guards, UnseenByHumans(g, o.Pos)) is long mv ? (0, mv) : (-1, 0);
            case ObjectKind.Shrine:
                if (os?.SpellId is not { } sp || h.Spells.Contains(sp) || h.Class == "HERO_CLASS_BARBARIAN") return (0, 0);
                return (0, SpellValue(g, st, sp));
            case ObjectKind.Mine:
            case ObjectKind.AbandonedMine:
            case ObjectKind.DwarvenWarren:
            {
                if (os != null && os.Owner >= 0 && SameTeam(g, os.Owner, h.Owner)) return (0, 0);
                var guards = os == null ? new List<Stack>() : os.Guards.Concat(os.Army.Live()).ToList();
                if (guards.Count > 0 && !AttackerWins(g, st, diff, h.Army.Live(), h, guards, null)) return (-1, 0);
                var (kind, amount) = o.Kind == ObjectKind.DwarvenWarren ? (Purse.Mercury, 1) : Engine.Adventure.MineYield(o.Shared.Type);
                var prod = new Purse();
                if (kind >= 0) prod[kind] = amount;
                return (0, ResourceValue(g, h.Owner, prod) * st.IncomeMultiplier);
            }
            case ObjectKind.Tent:
                if (o.Shared.Type != "BUILDING_KEYMASTER_TENT") return (0, 0);
                return g.Player(h.Owner) is { } p && !p.Keys.Contains(o.Shared.Color) ? (0, st.ValueOfBorderGuardKey) : (0, 0);
            case ObjectKind.Garrison:
                if (os == null || (os.Owner >= 0 && SameTeam(g, os.Owner, h.Owner)) || !os.Army.Live().Any()) return (0, 0);
                return AttackerWins(g, st, diff, h.Army.Live(), h, os.Army.Live(), null) ? (0, 0) : (-1, 0);
            case ObjectKind.Shipyard:
            case ObjectKind.Sign:
                return (0, 0);
            case ObjectKind.Hero:
                return g.S.Heroes.FirstOrDefault(x => x.Alive && x.Pos == o.Pos && x.Id != h.Id) is { } other ? HeroTargetValue(g, st, diff, h, other) : (0, 0);
            case ObjectKind.Treasure:
                return (0, TreasureValue(g, st, h, o));
            case ObjectKind.Building:
                return BuildingValue(g, st, h, o, os) is long bv ? (0, bv) : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Simulated visit (exe FUN_00bc5480): on a private copy of the game (the exe uses simulation mode and rolls the
    /// world back), with the opponent Q = the object's owner unless allied: before = <see cref="PositionValue"/>; the
    /// hero's move points become current − cost (the day's maximum when the cost is larger); the hero visits the
    /// object; after = the position value again, state at most −1 when the hero died; result = (after state,
    /// after − before).
    /// A battle the visit starts is the exe's simulation-mode battle: resolved at once by the armies' powers
    /// (<see cref="InstantCombat"/>, 00b3ab50 with the simulation flag), losses, flight and all.
    /// GAP-detail: a choice is answered as the AI's turn answers it.
    /// </summary>
    (int, long) SimulatedVisit(Engine.Adventure g, HeroState h, MapObject o, Tile tile, int cost, AdventureDifficulty diff, AdventureAiStats st)
    {
        int q = -1;
        if (o.Kind == ObjectKind.Town) q = g.S.Town(o.Index)?.Owner ?? -1;
        else if (g.S.Objects.TryGetValue(o.Index, out var os0)) q = os0.Owner;
        if (q >= 0 && SameTeam(g, q, h.Owner)) q = -1;
        // The "before" position does not depend on the object: computed once per opponent and search.
        _before ??= new();
        if (!_before.TryGetValue(q, out var before)) _before[q] = before = PositionValue(g, _stats!, diff, h.Owner, q);
        var sim = Simulation(g);
        var sh = sim.S.Hero(h.Id);
        if (sh == null) return (0, 0);
        sh.MovePoints = cost > sh.MovePoints ? sh.MaxMovePoints : sh.MovePoints - cost;
        // 00bc5480 only sets the move points (vf 0x100) before the visit (vf 0x74): the hero's town (vf 0x54 = +0x17c,
        // read by the stack value's tavern term) stays what it was; our visit needs the hero on the tile.
        sh.Pos = tile;
        sh.Garrisoned = false;
        // Visiting an allied hero is the meeting (MeetHero), not a visit of its tile.
        var friend = o.Kind == ObjectKind.Hero ? sim.S.Heroes.FirstOrDefault(x => x.Alive && x.Id != h.Id && x.Pos == o.Pos && SameTeam(sim, x.Owner, h.Owner)) : null;
        if (friend == null) sim.Apply(new MoveHeroCmd(h.Id, tile) { Player = h.Owner });
        for (int guard = 0; guard < 4 && (sim.S.Battle != null || sim.S.Choice != null); guard++)
        {
            if (sim.S.Battle != null)
            {
                // 00432d30 → 00b3ab50 with the simulation flag (world vf 0x138): the fight is never played, whoever is in it.
                if (!sim.Apply(InstantCombat.Resolve(sim, 0)).Ok) break;
            }
            else if (sim.S.Choice is { } c)
                if (!sim.Apply(new AnswerChoiceCmd(Accept: c.Kind != "join_paid" || sim.Current.Purse[Purse.Gold] >= c.Gold * 2) { Player = sim.Current.Index }).Ok) break;
        }
        // The town's provider (vf 0x6c → the sub-object at +0xac: vf 0 = 004f3680 zero, vf 4 = 00a332c0 false) sends a town
        // here; the visit (00cd1010) of an allied town queues the enter-town command (00609580, execute 0042ce30), whose
        // tail runs the AI's town stay 009c4710 for a computer owner (player vf 0x18c) — purchase included, in the
        // simulation too.
        if (o.Kind == ObjectKind.Town && sim.S.Hero(h.Id) is { Alive: true } vh && vh.InTown == o.Index && sim.S.Town(o.Index) is { } vt && sim.SameTeam(vt.Owner, h.Owner) &&
            sim.Player(h.Owner) is { Human: false } && sim.S.Battle == null && sim.S.Choice == null)
            TownStay(sim, st, diff, vh, vt);
        // A friendly hero of the same player: the AI's meeting message 004e6d30 case 0x28 runs the exchange FUN_00c5ad90
        // in the simulation too (only its log is skipped there); its role updates (FUN_00c5ab30) count for the after
        // value and are rolled back with the simulation (the roles are the copy's heroes').
        if (friend != null && friend.Owner == h.Owner && sim.S.Hero(h.Id) is { Alive: true } mh && sim.S.Hero(friend.Id) is { } mate)
            HeroesMeet(sim, st, mh, mate);
        var after = PositionValue(sim, _stats!, diff, h.Owner, q);
        int s = after.State;
        if (sim.S.Hero(h.Id) == null && s >= -1) s = -1;
        return (s, after.Value - before.Value);
    }

    /// <summary>
    /// 0x0086c5xx → FUN_00866bd0: the player's Behaviour (player vf 0x21c = 00500e50, +0x640 of its interface, set by vf
    /// 0x218 from the map player record +0x20 in 00c9fa80) is 4 (PB_HUNTER) and some player still playing (vf 0x6c = 1)
    /// has 5 (PB_VICTIM).
    /// </summary>
    public static bool HunterWithVictim(Engine.Adventure g, int me) =>
        Behaviour(g, me) == "PB_HUNTER" && g.S.Players.Any(p => p.Alive && Behaviour(g, p.Index) == "PB_VICTIM");

    /// <summary>Player vf 0x21c (00500e50): the map player record's Behaviour.</summary>
    public static string Behaviour(Engine.Adventure g, int i) => i >= 0 && i < g.Map.Players.Count ? g.Map.Players[i].Behaviour : "";

    /// <summary>Attractor priority for the hero (own entry first, then its player's; FUN_00b4d5c0 / player vf 0x1e8).</summary>
    static int AttractorPriority(Engine.Adventure g, HeroState h, MapObject o)
    {
        if (o.Name.Length == 0) return 0;
        int p = AiAttractor.Get(h.AiAttractors, o.Name);
        if (p == 0 && h.Owner >= 0 && g.Player(h.Owner) is { } pl) p = AiAttractor.Get(pl.AiAttractors, o.Name);
        return p;
    }

    /// <summary>No human player in the game has explored the tile (exe FUN_0098dbf0: player vf 0x19c(floor) fog byte).</summary>
    public static bool UnseenByHumans(Engine.Adventure g, Tile t)
    {
        var f = g.Map.Floor(t.Floor);
        if (f == null) return true;
        foreach (var p in g.S.Players)
            if (p.Alive && p.Human && t.Floor < p.Explored.Count && p.Explored[t.Floor][t.Y * f.Width + t.X]) return false;
        return true;
    }

    /// <summary>
    /// Town protection and interception in the evaluator (exe FUN_00a78b60 with the threat table):
    /// A — an own town under threat: among the threatening heroes not answered by another AI hero, that our hero would not
    /// beat in the field, that are not there first unless the town is important (<see cref="ImportantTown"/>), and —
    /// for a town that is not important — that would not win against our hero inside the town, the one with the largest
    /// total threat; then critical = important when that enemy is ≤ 1 day away, state 2 (≤ 1 day) or 0, value +=
    /// ThreatsTownProtectDistanceInDays · threat / (days² + 1).
    /// B — an enemy hero threatening towns that we would beat: its record of largest threat + town total; the
    /// destination moves to the first cell of its path we reach no later than it does (or the last), state 2, value =
    /// hero estimate + threat + value.
    /// GAP-details: the inside-town test is the field estimate with our hero's army; the guarded-path test of
    /// 00a78b60 is our reconstructed guard check.
    /// </summary>
    void Protect(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, HeroState h, Dictionary<int, HeroRole> roles, Candidate d, Dictionary<Tile, int> costs)
    {
        var table = Threats(h.Owner);
        if (d.O.Kind == ObjectKind.Town && g.S.Town(d.O.Index) is { } town && town.Owner == h.Owner && table.T.TryGetValue(town.Object, out var eT))
        {
            bool imp = ImportantTown(g, h.MovePoints, h.Owner, town, d.Cost, h.MaxMovePoints, roles);
            double best = 0, bestThr = 0;
            int bestDays = 0;
            ThreatRecord? bestR = null;
            foreach (int hid in eT.Heroes)
            {
                if (!table.H.TryGetValue(hid, out var eH) || eH.Find(town.Object) is not { } r || !eH.Hero.Alive) continue;
                if (r.Defender >= 0 && r.Defender != h.Id) continue;
                if (AttackerWins(g, st, diff, h.Army.Live(), h, eH.Hero.Army.Live(), eH.Hero)) continue;
                int eDays = DaysTo(r.Cost, eH.Hero.MovePoints, eH.Hero.MaxMovePoints);
                int ourDays = DaysTo(d.Cost, h.MovePoints, h.MaxMovePoints);
                if (eDays < ourDays && !imp) continue;
                if (!imp && AttackerWins(g, st, diff, eH.Hero.Army.Live(), eH.Hero, h.Army.Live(), h)) continue;
                if (eH.SumThreat > best) { best = eH.SumThreat; bestThr = r.Threat; bestR = r; bestDays = eDays; }
            }
            if (bestR != null)
            {
                bool crit = bestDays <= 1;
                if (crit) d.Critical = imp;
                d.State = crit ? 2 : 0;
                // 00a79308..00a7932a: FILD days · thr, FIDIV (days² + 1), + FILD qword value — chopped, ftol.
                d.Value = (long)X87.AddExact(X87.Div(X87.Mul(diff.ThreatsTownProtectDistanceInDays, bestThr), bestDays * bestDays + 1), d.Value);
                d.Threat = bestR;
            }
        }
        if (d.O.Kind != ObjectKind.Hero || g.S.Heroes.FirstOrDefault(x => x.Alive && x.Pos == d.O.Pos) is not { } eh || SameTeam(g, eh.Owner, h.Owner)) return;
        if (!table.H.TryGetValue(eh.Id, out var eHe)) return;
        double bv = 0;
        ThreatRecord? br = null;
        bool flag = false;
        foreach (var r in eHe.Records)
        {
            if (r.Defender >= 0 && r.Defender != h.Id) continue;
            if (!table.T.TryGetValue(r.Town, out var t2)) continue;
            if (!AttackerWins(g, st, diff, h.Army.Live(), h, eh.Army.Live(), eh)) continue;
            double v = X87.AddExact(r.Threat, t2.Total);   // 00a794cd: FADD, chopped
            if (v > bv && g.S.Town(r.Town) is { } tw)
            {
                bv = v; br = r;
                flag = ImportantTown(g, h.MovePoints, h.Owner, tw, d.Cost, h.MaxMovePoints, roles);
            }
        }
        if (br == null) return;
        for (int j = 0; j < br.Path.Count; j++)
        {
            var (cell, ecost) = br.Path[j];
            if (!costs.TryGetValue(cell, out int oc)) continue;
            int eDays = DaysTo(ecost, eh.MovePoints, eh.MaxMovePoints), oDays = DaysTo(oc, h.MovePoints, h.MaxMovePoints);
            if ((oDays == 0 && j == 0) || oDays < eDays || j == br.Path.Count - 1)
            {
                d.Tile = cell; d.Cost = oc; d.Critical = flag; d.State = 2;
                d.Value = (long)X87.AddExact(X87.AddExact(HeroEstimate(g, st, eh), br.Threat), d.Value);   // 00a796c0..00a796cc
                d.Threat = br;
                return;
            }
        }
    }

    /// <summary>
    /// Strategic propagation (exe FUN_00a79700): from every destination a flood up to T · SearchStrategicDistance;
    /// an ownable object not ours there gets the capture bonus value · (T · StrategicCaptureDistance / n + 1); every
    /// other destination the flood reaches inherits merge(state) and the value, damped by 3T / (3T + cost − limit)
    /// beyond the limit.
    /// The bonus (0x00a79965..0x00a79a03): a flagged object (interface COL offset 0xc8) not ours, linked to a town (vf 0x3c(world)
    /// = 00452200) at cost n = vf 0x38 (+0x2c) &gt; 0, with an income (vf 0x18) or virtual-base vf 0x40 ≠ 0; T = SearchAverageTerrainCost
    /// (+0x210). The link is the nearest town by a map-start flood (0041e600, 00c076d0 mode 7, limit 32000).
    /// The bonus is applied to every destination in the loop before its flood (also a lone one), the link and n from
    /// <see cref="Engine.Adventure.TownLink"/>. GAP-details: the flood is the engine's path cost from the destination
    /// with the searching hero's movement; beyond-limit costs do not occur with our flood (it stops at the limit); an
    /// object without income (dwelling, garrison, lighthouse, Den of Thieves, an unowned warren) needs the virtual-base
    /// vf 0x40 ≠ 0, not traced — taken as 0 (no bonus); the income test is "has a yield" (the moon factors of vf 0x18's
    /// arguments (1, 0, 0) not traced).
    /// </summary>
    /// <remarks>The damping (0x00a79a5d..0x00a79a9e), see <see cref="DampedValue"/>.</remarks>
    void StrategicPropagation(Engine.Adventure g, HeroState h, AdventureAiStats st, AdventureDifficulty diff, List<Candidate> dests)
    {
        int T = st.SearchAverageTerrainCost, maxCost = unchecked(T * st.SearchStrategicDistance);
        foreach (var d in dests)
            if (CaptureLink(g, h, d.O) is int n) d.Value = CaptureBonus(T, diff.StrategicCaptureDistance, n, d.Value);
        if (dests.Count < 2 || maxCost <= 0) return;
        var byTile = new Dictionary<Tile, List<Candidate>>();
        foreach (var d in dests) { if (!byTile.TryGetValue(d.Tile, out var l)) byTile[d.Tile] = l = new(); l.Add(d); }
        var probe = (HeroState)StateCopy.Copy(h)!;
        var snapshot = dests.Select(d => (d.State, d.Value)).ToList();
        for (int i = 0; i < dests.Count; i++)
        {
            var d = dests[i];
            probe.Pos = d.Tile;
            var (s, v) = snapshot[i];
            foreach (var (cell, c) in g.ReachableCosts(probe, maxCost))
            {
                if (!byTile.TryGetValue(cell, out var hits)) continue;
                long vv = (uint)c > (uint)maxCost ? DampedValue(T, c, maxCost, v) : v;
                foreach (var e in hits)
                {
                    if (ReferenceEquals(e, d)) continue;
                    e.StratState = MergeState(e.StratState, s);
                    e.StratValue += vv;
                }
            }
        }
    }
}

public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// 0x00a79940..0x00a799d9: the n of a destination object that takes the capture bonus — a flagged object (vf 4) not
    /// the searching player's (vf 4 → +8 vs player vf 0x2c), linked to a town (vf 0x3c(world)) at a cost n = vf 0x38 &gt; 0,
    /// with an income (vf 0x18(vector, 1, 0, 0, player vf 0xb0) = the daily yield × 1 with no statistics record, e.g.
    /// mine 00b08b20 → 009d0770 → not 009d04a0), or without one when the second virtual base (flagged interface +4 →
    /// vbtable +8) answers vf 0x40 ≠ 0: CAdvMapDwelling 009a8100 (an interface pointer, never null for a placed object);
    /// CAdvMapShip / CAdvMapArmyHolder 004584f0, CAdvMapBuildingFlagged 00bcad80 and CAdvMapGarrison 00ca58c0 all return
    /// 00c98940 = 0; else null.
    /// </summary>
    public static int? CaptureLink(Engine.Adventure g, HeroState h, MapObject o)
    {
        if (o == null || o.Index < 0 || !Engine.Adventure.IsFlagged(o)) return null;
        int owner;
        TownState? town = null;
        if (o.Kind == ObjectKind.Town)
        {
            town = g.S.Towns.Find(t => t.Object == o.Index);
            if (town == null) return null;
            owner = town.Owner;
        }
        else owner = g.S.Objects.ReadOnly.TryGetValue(o.Index, out var os0) ? os0.Owner : -1;
        if (owner == h.Owner) return null;
        if (g.TownLink(o.Index) is not { } link || link.Cost <= 0) return null;
        bool income = o.Kind switch
        {
            ObjectKind.Town => town != null && Enumerable.Range(0, 7).Any(i => g.TownIncome(town)[i] > 0),
            ObjectKind.Mine => Engine.Adventure.MineYield(o.Shared.Type).Kind >= 0,
            ObjectKind.AbandonedMine => g.S.Objects.ReadOnly.TryGetValue(o.Index, out var am) && Engine.Adventure.AbandonedMineYield(am.ResourceKind).Kind >= 0,
            ObjectKind.DwarvenWarren => g.S.Objects.ReadOnly.TryGetValue(o.Index, out var dw) && dw.ResourceKind is >= 1 and <= 5,
            ObjectKind.Dwelling => true,
            _ => false,
        };
        return income ? link.Cost : null;
    }

    /// <summary>
    /// The capture bonus (0x00a799db..0x00a79a03): ftol(chop(chop(a · b / n) + 1.0) · value), a · b an int product
    /// (IMUL), a = SearchAverageTerrainCost, b = StrategicCaptureDistance; FILD / FIDIV / FADD double / FILD qword / FMULP
    /// at 24-bit precision, every step chopped; 00d11a60 truncates to 64 bits.
    /// </summary>
    public static long CaptureBonus(int a, int b, int n, long value)
    {
        float q = X87.Div(unchecked(a * b), n);
        float q1 = X87.AddExact(q, 1.0);
        return (long)X87.Mul(q1, value);
    }

    /// <summary>
    /// The damping of <see cref="StrategicPropagation"/> beyond the limit (exe 0x00a79a5d..0x00a79a9e):
    /// ftol(chop(3.0 · T) / chop(chop(chop(3.0 · T) + u) − limit) · v), u = the cost as unsigned (FILD, + 2^32 when
    /// negative, chopped) — every step chopped.
    /// </summary>
    public static long DampedValue(int T, int cost, int limit, long v)
    {
        float t3 = X87.Mul(T, 3.0);
        double u = cost >= 0 ? cost : X87.AddExact(cost, 4294967296.0);
        return (long)X87.Mul(X87.Div(t3, X87.AddExact(X87.AddExact(t3, u), -limit)), v);
    }

    /// <summary>Test hook: the simulated visit of an object at no move cost.</summary>
    public (int State, long Value) SimulatedVisitForTest(Engine.Adventure g, HeroState h, MapObject o)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        _before = null;
        return SimulatedVisit(g, h, o, o.ActiveTiles.FirstOrDefault(o.Pos), 0, _stats.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)], _stats);
    }
}

public sealed partial class OriginalAdventureAI
{
    /// <summary>Test hook: the value pool's (state, value) of visiting an object at no move cost.</summary>
    public (int State, long Value) ValueForTest(Engine.Adventure g, HeroState h, MapObject o)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        _before = null;
        g.S.Objects.TryGetValue(o.Index, out var os);
        return ValueOf(g, h, o, os, o.ActiveTiles.FirstOrDefault(o.Pos), 0, _stats.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)], _stats);
    }
}
