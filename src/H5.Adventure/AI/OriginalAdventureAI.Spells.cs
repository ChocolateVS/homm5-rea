using H5.Adventure.Engine;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.AI;

// Adventure-map spells of the computer players: Instant Travel (SPELL_DIMENSION_DOOR) in the path search and in
// the step decision. Exe: settings FUN_00ceb190 (called with the spell flag 1 by 00ceb670 for the AI), flood
// FUN_00c08890 / 00c07f80 / 00c09d90 (see Adventure.SpellFlood), step decision FUN_008675f0 (from 0086b6d0).
// Town Portal: the flood's second start node (settings +0x34, 00c08be0) marks its routes with 0x20; a destination
// reached that way sets command +0x31 (00a7af80: node w1 >> 5 & 1, AI +0xa9) and 0086b6d0 casts spell 0x33 before
// the step decision. Vessel of Shalassa (+0x35): the flood's summon edge 0x2000002 (see Adventure.SpellFlood); the
// first loop of 008675f0 walks to the node before it and, when that is the hero's, sets command +0x32 (AI +0xaa) so
// 0086b6d0 casts spell 0x31.
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// Instant Travel settings of a computer hero (exe FUN_00ceb190 with flag 1): enabled when the hero knows the spell
    /// (vf 0xdc(0x32)) and can cast it (vf 0x154); movement cost vf 0xfc / 2; count (mana − 20) / cost (≥ 0);
    /// DimDoorStartCostLimit from the AI block (+0x228).
    /// GAP-details: vf 0x154 is taken as "mana ≥ cost" with the cost of 00a34740 (<see cref="Engine.Adventure.AdventureSpellCost(HeroState, string)"/>);
    /// vf 0xfc is taken as MaxMovePoints. The exe divides by the cost unguarded; a cost of 0 gives count 0 here.
    /// Town Portal (+0x34): the hero knows spell 0x33, can cast it (vf 0x154, taken as mana ≥ cost) and is not at sea
    /// (vf 0x24 of the hero's map object, taken as <c>InBoat</c>, as in the cast check 008652f0 case 0x33); land day
    /// move +0x28 = vf 0xf8(vf 0x108()) taken as MaxMovePoints. Vessel of Shalassa (+0x35): spell 0x31, the same tests.
    /// </summary>
    public static DimensionDoorSettings DimensionDoorSettingsFor(Engine.Adventure g, HeroState h, AdventureAiStats st)
    {
        int cost = g.AdventureSpellCost(h, Engine.Adventure.SpellDimensionDoor);
        bool can = h.Spells.Contains(Engine.Adventure.SpellDimensionDoor) && h.Mana >= cost;
        int count = cost > 0 ? Math.Max(0, (h.Mana - 20) / cost) : 0;
        bool tp = !h.InBoat && h.Spells.Contains(Engine.Adventure.SpellTownPortal) && h.Mana >= g.AdventureSpellCost(h, Engine.Adventure.SpellTownPortal);
        bool sb = !h.InBoat && h.Spells.Contains(Engine.Adventure.SpellSummonBoat) && h.Mana >= g.AdventureSpellCost(h, Engine.Adventure.SpellSummonBoat);
        return new DimensionDoorSettings(can, h.MaxMovePoints / 2, count, st.DimDoorStartCostLimit, tp, h.MaxMovePoints, sb);
    }

    /// <summary>Saving thresholds of 008675f0 (table 00f44124 indexed by min(count, 3)), in percent of the day's movement.</summary>
    static readonly int[] DimDoorSavingPercent = { -1, 200, 100, 50 };

    public enum DimDoorStepKind { Normal, Walk, Cast, Stop, SummonBoat, BuildShip, ReSearch }

    /// <summary>
    /// The first loop of 008675f0 over the route (from node 1): the first Instant Travel landing (0x4000000) ends it
    /// (→ <see cref="DimensionDoorStep"/>); a Vessel of Shalassa node j (0x2000000) sets the command's target to node
    /// j − 1 and, when j = 1, command +0x32: 0086b6d0 then casts spell 0x31 (the route to the target is the hero's
    /// tile alone) or walks there. A shipyard node j (0x1000000 first set there) gives <see cref="DimDoorStepKind.BuildShip"/>
    /// with j: the provider's vf 4 (00bcbd10) names the slipway's object; a town becomes command +0x34 (AI +0xac → 0086b6d0
    /// builds the ship, CBuildShipCmd 004e9460, and the hero searches again on its next pass), a map shipyard sends the
    /// hero to its visit cell (00cea4e0). Any other node j with j % 3 = 0 (the counter from 1) and w3 ≤ the hero's
    /// movement points (map object vf 0x14 → vf 0xf4, unsigned) runs the route re-search from it
    /// (<paramref name="reSearch"/>, <see cref="RouteReSearch"/> + the reach test): a found destination gives
    /// <see cref="DimDoorStepKind.ReSearch"/> with j. Returns <see cref="DimDoorStepKind.Normal"/> when none comes first.
    /// </summary>
    public static (DimDoorStepKind Kind, int Index) BoatStep(IReadOnlyList<FloodNode> route, int movePoints = -1, Func<int, bool>? reSearch = null)
    {
        for (int j = 1; j < route.Count; j++)
        {
            if (route[j].Landing) break;
            if (route[j].Summon) return j == 1 ? (DimDoorStepKind.SummonBoat, 0) : (DimDoorStepKind.Walk, j - 1);
            if (route[j].Ship && !route[j - 1].Ship) return (DimDoorStepKind.BuildShip, j);
            if (reSearch != null && (uint)route[j].Priority <= (uint)movePoints && j % 3 == 0 && reSearch(j)) return (DimDoorStepKind.ReSearch, j);
        }
        return (DimDoorStepKind.Normal, 0);
    }

    /// <summary>
    /// The Instant Travel part of the step decision (exe FUN_008675f0 from LAB_00867945) over the route to the chosen
    /// destination. Threshold T = table[min(count, 3)] · day's movement / 100 (−1 %, 200 %, 100 %, 50 %), or 200 when the
    /// command's +0x38 is &gt; 0 and count &gt; 1. From a start node s (first the hero's), every later node j that may
    /// end a move (P, not an action tile), has the start's boat state, is on its floor with dx² + dy² &lt; 65 and passes
    /// the landing check is a candidate when its saving cost(j) − spell move cost − (cost(s) + 200) exceeds T (T ≥ 1)
    /// or when the route reached a landing node (w1 0x4000000) at or before j; the last candidate wins. With a
    /// candidate, the first better saving keeps it; a later start node (the next P node of the same floor and boat
    /// state before the candidate, not a landing) is tried and, when its saving is higher, the hero walks to it first.
    /// Otherwise the spell is cast from the hero's tile to the candidate (when the node is not over the limit and the
    /// cast check 008652f0 passes; else the hero stops). With no candidate but a landing on the route, the hero walks to
    /// the last node before it; with neither, it moves normally.
    /// GAP-details: the command's +0x38 count (AI +0xb0) is not traced (callers pass 0 here; 0086e700 clears it,
    /// 0086ea10 / 00870790 copy it, no writer found in 00a7af80 / 00a78b60).
    /// </summary>
    public static (DimDoorStepKind Kind, int Index) DimensionDoorStep(IReadOnlyList<FloodNode> route, int moveCost, int count,
                                                                      int dailyMove, int command38, Func<FloodNode, bool> landingOk)
    {
        int n = route.Count;
        if (n <= 0) return (DimDoorStepKind.Normal, 0);
        int k = Math.Min(count, 3);
        int thr = DimDoorSavingPercent[Math.Max(0, k)] * dailyMove / 100;
        if (command38 > 0 && k > 1) thr = 200;
        bool boat0 = route[0].Boat;
        var startPos = route[0].Tile;
        int s = 0, best = -1, bestSave = 0;
        while (true)
        {
            int baseCost = route[s].Cost + 200, save = 0, cand = -1, lastBefore = s;
            bool seen = false;
            for (int j = s + 1; j < n; j++)
            {
                var r = route[j];
                if (!r.Landing) { if (!seen) lastBefore = j; }
                else seen = true;
                if (!r.CanStop || r.Action || r.Boat != boat0 || r.Tile.Floor != startPos.Floor) continue;
                int dx = r.Tile.X - startPos.X, dy = r.Tile.Y - startPos.Y;
                if (dx * dx + dy * dy >= 0x41 || !landingOk(r)) continue;
                save = r.Cost - moveCost - baseCost;
                bool big = thr >= 1 && save > thr;
                if (command38 < 1 || !big || j + 1 != n)
                {
                    if (!seen && !big) continue;
                }
                else seen = true;
                cand = j;
            }
            if (s == 0 && cand == -1)
                return seen ? (DimDoorStepKind.Walk, lastBefore) : (DimDoorStepKind.Normal, 0);
            if (best == -1 || bestSave < save)
            {
                if (s > 0) return (DimDoorStepKind.Walk, s);
                best = cand;
                bestSave = save;
            }
            int s2 = s + 1;
            bool found = false;
            while (s2 < best)
            {
                var r = route[s2];
                if (!r.CanStop || r.Landing) break;
                if (r.Tile.Floor == startPos.Floor && r.Boat == boat0) { found = true; break; }
                s2++;
            }
            // LAB_00867e34: no cast to a node with 0x800000 (w2 over today's movement).
            if (!found) return best < 0 || route[best].Late ? (DimDoorStepKind.Stop, 0) : (DimDoorStepKind.Cast, best);
            s = s2;
            startPos = route[s].Tile;
        }
    }

    /// <summary>Command +0x31 of 00a7af80: the destination's flood node carries the Town Portal flag 0x20.</summary>
    public static bool CastsTownPortal(SpellFloodResult? flood, Map.Tile target) =>
        flood != null && flood.Nodes.TryGetValue(target, out var n) && n.Portal;

    /// <summary>The shipyard or town whose slipway is <paramref name="t"/> (the cell's +0x20 object, provider vf 4 = 00bcbd10).</summary>
    static Map.MapObject? ShipyardOf(Engine.Adventure g, Map.Tile t) =>
        g.Map.Objects.FirstOrDefault(o => o.Kind is Map.ObjectKind.Town or Map.ObjectKind.Shipyard && g.SlipwayOf(o.Index) == t);

    /// <summary>The first route node (after the start) in a neutral stack's guard zone, or −1.</summary>
    public static int GuardIndex(Engine.Adventure g, IReadOnlyList<FloodNode> route)
    {
        for (int j = 1; j < route.Count; j++)
            if (g.GuardingMonster(route[j].Tile) != null) return j;
        return -1;
    }

    /// <summary>
    /// The route's cells up to node <paramref name="last"/> for the move command; null (the engine's own path) when the
    /// route jumps (an Instant Travel or portal node) before it.
    /// </summary>
    static List<Map.Tile>? RouteTiles(IReadOnlyList<FloodNode> route, int last)
    {
        var r = new List<Map.Tile>(last + 1);
        for (int j = 0; j <= last; j++)
        {
            if (j > 0 && (route[j].Tile.Floor != route[j - 1].Tile.Floor
                          || Math.Max(Math.Abs(route[j].Tile.X - route[j - 1].Tile.X), Math.Abs(route[j].Tile.Y - route[j - 1].Tile.Y)) != 1))
                return null;
            r.Add(route[j].Tile);
        }
        return r;
    }

    /// <summary>The first route node whose boat state differs from the hero's (boarding or landing), or −1.</summary>
    public static int ShoreIndex(IReadOnlyList<FloodNode> route)
    {
        for (int j = 1; j < route.Count; j++)
            if (route[j].Boat != route[0].Boat) return j;
        return -1;
    }

    /// <summary>The flood and settings of the last <see cref="ChooseDestination"/> call (for the step decision).</summary>
    SpellFloodResult? _spellFlood;
    DimensionDoorSettings _dd;

    /// <summary>
    /// Sends the step towards <paramref name="target"/>: the Instant Travel decision when the spell is available, else
    /// (and for <see cref="DimDoorStepKind.Normal"/>) the plain move. Returns the result and whether the destination
    /// itself was the move's goal (only then is it claimed), and the destination of a route re-search that replaced
    /// <paramref name="target"/> (0086ea10 copies it into the hero's command).
    /// </summary>
    (AdvResult? Result, bool Whole, Destination? Replaced) StepTowards(Engine.Adventure g, HeroState h, Destination target, int me,
                                                                       Dictionary<int, HeroRole> roles, AdventureDifficulty diff,
                                                                       AdventureAiStats st, HashSet<int> claimed)
    {
        // 0086b6d0: command +0x31 (AI +0xa9, the destination node's 0x20 flag from 00a7af80) → cast Town Portal
        // (spell 0x33 through 00601790) instead of moving; the walk from the town follows on the next pass.
        if (CastsTownPortal(_spellFlood, target.Tile))
            return (Send(g, new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellTownPortal) { Player = me }), false, null);
        if (_spellFlood?.Route(target.Tile) is { } route)
        {
            // The re-search's destination counts when the main pathfinder reaches its tile (00cea4e0 on param 2: its
            // node in the current generation, else the flood goes on without a limit — its queue is empty, the nodes
            // over the limit were never inserted (00c09d90), so this is the flood's own reach).
            var flood = _spellFlood;
            (Destination Dest, int State, long Value)? found = null;
            var (kind, i) = BoatStep(route, h.MovePoints, j =>
            {
                found = RouteReSearch(g, h, route[j].Tile, j, target.Critical, roles, diff, st, claimed);
                return found is { } f && flood.Nodes.ContainsKey(f.Dest.Tile);
            });
            Destination? replaced = null;
            if (kind == DimDoorStepKind.ReSearch && found is { } nf && flood.Route(nf.Dest.Tile) is { } nr)
            {
                // 0086ea10 replaces the command and 008675f0 returns: 0086b6d0 builds the route to it (00c07360 on the
                // main pathfinder) and moves; the Instant Travel part is not reached.
                replaced = target = nf.Dest;
                _lastBest[h.Id] = (nf.State, nf.Value);
                route = nr;
                kind = DimDoorStepKind.Normal;
            }
            else if (kind == DimDoorStepKind.ReSearch) kind = DimDoorStepKind.Normal;
            if (kind == DimDoorStepKind.Normal && replaced == null && _dd.Enabled)
                (kind, i) = DimensionDoorStep(route, _dd.MoveCost, _dd.Count, h.MaxMovePoints, 0,
                                              n => g.DimensionDoorLandingOk(h, n.Tile, n.Boat));
            // The move command carries the route (0086b6d0) and its walk ends at the first node of another boat state
            // (boarding / landing) or on entering a guard zone (the fight): the destination is reached only when neither
            // comes before the end, so only then is it claimed.
            if (kind == DimDoorStepKind.Normal && ShoreIndex(route) is var shore and > 0 && shore < route.Count - 1)
                (kind, i) = (DimDoorStepKind.Walk, shore);
            if (kind is DimDoorStepKind.Normal or DimDoorStepKind.Walk && GuardIndex(g, route) is var gi and > 0 &&
                gi < (kind == DimDoorStepKind.Walk ? i : route.Count - 1))
                (kind, i) = (DimDoorStepKind.Walk, gi);
            switch (kind)
            {
                case DimDoorStepKind.Stop:
                    return (null, false, replaced);
                case DimDoorStepKind.Cast:
                    return (Send(g, new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellDimensionDoor, route[i].Tile) { Player = me }), false, replaced);
                case DimDoorStepKind.SummonBoat:
                    return (Send(g, new CastAdventureSpellCmd(h.Id, Engine.Adventure.SpellSummonBoat) { Player = me }), false, replaced);
                case DimDoorStepKind.BuildShip:
                    if (ShipyardOf(g, route[i].Tile) is not { } yard) return (null, false, replaced);
                    // A town builds from afar (command +0x34, then the next pass searches again and boards the new ship);
                    // a map shipyard is walked to and its visit builds (our dialog answer accepts).
                    // 0086b6d0: a town still without TB_SHIPYARD builds it first (CUpgradeTownBuildingCmd 005e91f0).
                    if (yard.Kind == Map.ObjectKind.Town && g.S.Town(yard.Index) is { } yt && yt.Level(ShipyardBuilding) < 1)
                        Send(g, new BuildCmd(yard.Index, ShipyardBuilding) { Player = me });
                    return yard.Kind == Map.ObjectKind.Town
                        ? (Send(g, new BuildShipCmd(yard.Index, h.Id) { Player = me }), false, replaced)
                        : (Send(g, new MoveHeroCmd(h.Id, yard.FirstActiveTile) { Player = me }), false, replaced);
                case DimDoorStepKind.Walk:
                    return (Send(g, new MoveHeroCmd(h.Id, route[i].Tile) { Player = me, Route = RouteTiles(route, i) }), false, replaced);
                case DimDoorStepKind.Normal:
                    return (Send(g, new MoveHeroCmd(h.Id, target.Tile) { Player = me, Route = RouteTiles(route, route.Count - 1) }), true, replaced);
            }
        }
        return (Send(g, new MoveHeroCmd(h.Id, target.Tile) { Player = me, Route = _walkRoute }), true, null);
    }
}
