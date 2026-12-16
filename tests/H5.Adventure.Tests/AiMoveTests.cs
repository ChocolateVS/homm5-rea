using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>The AI destination flood (pathfinder mode 1): guards on the way and the shipyard edge (docs/rules/AUDIT_AI.md).</summary>
[Collection("adv")]
public class AiMoveTests(Fixture f)
{
    static readonly (int dx, int dy)[] Around = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

    static AiFloodSettings Ai((int, long) guard, IReadOnlyDictionary<Tile, int>? slips = null) =>
        new(_ => guard, slips ?? new Dictionary<Tile, int>());

    [Fact]
    public void Tuples_merge_with_a_negative_state_dominating_and_order_by_state_then_value()
    {
        Assert.Equal((-1, -30L), Engine.Adventure.MergeTuple(0, -10, -1, -20));
        Assert.Equal((3, 5L), Engine.Adventure.MergeTuple(3, 10, 0, -5));
        Assert.True(Engine.Adventure.TupleBetter(0, -5, -1, 100));
        Assert.True(Engine.Adventure.TupleBetter(0, -5, 0, -6));
        Assert.False(Engine.Adventure.TupleBetter(0, -5, 0, -5));
    }

    /// <summary>A1L10: the current hero on a free shore tile beside a map shipyard's empty slipway, with a full purse.</summary>
    (Engine.Adventure G, HeroState H, MapObject Yard, Tile Slip) HeroBesideSlipway()
    {
        var g = f.NewGame("A1L10");
        var h = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == g.Current.Index) ?? g.S.Heroes.First(x => x.Alive);
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == h.Owner);
        foreach (var yard in g.Map.Objects.Where(o => o.Kind == ObjectKind.Shipyard && g.ShipyardStatus(o.Index) == "ok"))
        {
            var slip = g.SlipwayOf(yard.Index)!.Value;
            var fl = g.Map.Floor(slip.Floor)!;
            foreach (var (dx, dy) in Around)
            {
                var t = slip.Offset(dx, dy);
                if (!fl.InBounds(t.X, t.Y) || fl.IsWater(t.X, t.Y) || fl.IsBlocked(t.X, t.Y) || g.GuardingMonster(t) != null) continue;
                if (g.S.Heroes.Any(x => x.Pos == t) || g.ObjectsAtTile(t).Any()) continue;
                g.Current.Purse[Purse.Gold] = 5000;
                g.Current.Purse[Purse.Wood] = 50;
                g.S.Boats.Clear();
                h.Pos = t;
                h.InTown = -1;
                h.InBoat = false;
                h.Perks.Remove("HERO_SKILL_SNATCH");
                h.MovePoints = 2000;
                return (g, h, yard, slip);
            }
        }
        throw new InvalidOperationException("no shipyard with a free shore");
    }

    [Fact]
    public void A_slipway_is_a_build_ship_step_once_per_route()
    {
        // 00c07f80 with provider vf 0 (00bcbd80): land node with P → the slipway: w1 | 0x1000002 (not P), cost w4 (2000),
        // priority + cost + 250, w4 = sea day; the flag is inherited, so no second ship is built on the route.
        var (g, h, yard, slip) = HeroBesideSlipway();
        Assert.False(g.SpellFlood(h, 0, default, Ai((0, 0))).Nodes.ContainsKey(slip));
        var flood = g.SpellFlood(h, 0, default, Ai((0, 0), new Dictionary<Tile, int> { [slip] = yard.Index }));
        var n = flood.Nodes[slip];
        Assert.True(n.Ship && n.Boat && !n.CanStop);
        Assert.Equal(2000, n.Cost);
        Assert.Equal(2000 + Engine.Adventure.ShipyardPenalty, n.Priority);
        var beyond = flood.Nodes.Values.First(x => x.Boat && flood.Parent.TryGetValue(x.Tile, out var p) && p == slip);
        Assert.True(beyond.Ship);
        var route = flood.Route(beyond.Tile)!;
        Assert.Equal((OriginalAdventureAI.DimDoorStepKind.BuildShip, 1), OriginalAdventureAI.BoatStep(route));
    }

    [Fact]
    public void The_route_re_search_runs_from_every_third_node_reached_today_before_a_landing()
    {
        // 008675f0 0x008677e0..0x0086793f: counter from 1, j % 3 == 0 and w3 <= hero vf 0xf4; a landing ends the loop.
        FloodNode N(int x, int pri, bool landing = false) => new(new Tile(x, 0, 0), pri, pri, true, false, false, landing, 0);
        var route = Enumerable.Range(0, 10).Select(i => N(i, i * 100)).ToList();
        var asked = new List<int>();
        Assert.Equal((OriginalAdventureAI.DimDoorStepKind.Normal, 0), OriginalAdventureAI.BoatStep(route, 650, j => { asked.Add(j); return false; }));
        Assert.Equal(new[] { 3, 6 }, asked);
        Assert.Equal((OriginalAdventureAI.DimDoorStepKind.ReSearch, 6), OriginalAdventureAI.BoatStep(route, 900, j => j == 6));
        route[5] = N(5, 500, landing: true);
        asked.Clear();
        OriginalAdventureAI.BoatStep(route, 900, j => { asked.Add(j); return false; });
        Assert.Equal(new[] { 3 }, asked);
    }

    [Fact]
    public void The_danger_map_gives_a_node_its_danger_tuple_and_refuses_a_step_into_it_beyond_today()
    {
        // 00c09d90 0x00c09f3e..0x00c0a0f7: (−1, −D) at node +0x30; a node over the movement points onto D > 0 from a
        // source of danger ≤ 0 is refused.
        var g = f.NewGame("A1L10");
        var h = g.S.Heroes.First(x => x.Alive && !x.InBoat);
        var plain = g.SpellFlood(h, 0, default, Ai((0, 0)));
        var near = plain.Nodes.Values.First(n => n.Tile != h.Pos && !n.Boat && !n.Action && n.Cost <= h.MovePoints
                                                 && Math.Abs(n.Tile.X - h.Pos.X) <= 1 && Math.Abs(n.Tile.Y - h.Pos.Y) <= 1).Tile;
        var danger = new Dictionary<Tile, int> { [near] = 50 };
        var flood = g.SpellFlood(h, 0, default, new AiFloodSettings(_ => (0, 0), new Dictionary<Tile, int>(), danger));
        Assert.Equal((-1, -50L), (flood.Nodes[near].DangerState, flood.Nodes[near].DangerValue));
        int mp = h.MovePoints;
        try
        {
            h.MovePoints = 0;
            var late = g.SpellFlood(h, 0, default, new AiFloodSettings(_ => (0, 0), new Dictionary<Tile, int>(), danger));
            Assert.False(late.Nodes.ContainsKey(near));
            Assert.True(late.Nodes.Count > 1);
        }
        finally { h.MovePoints = mp; }
    }

    [Fact]
    public void Guards_on_the_way_pass_a_good_fight_merge_a_bad_one_and_stop_at_a_refused_one()
    {
        var g = f.NewGame("A1L10");
        var h = g.S.Heroes.First(x => x.Alive && !x.InBoat);
        // A neutral stack with a free land tile in its zone that the hero can walk to.
        var plain = g.SpellFlood(h, 0, default);
        Tile? zone = null;
        MapObject? mon = null;
        foreach (var (t, node) in plain.Nodes)
            if (t != h.Pos && !node.Boat && !node.Action && g.GuardingMonster(t) is { } m && m.Pos != t) { zone = t; mon = m; break; }
        Assert.NotNull(zone);
        // Plain flood (modes 2 / 4): the guarded tile ends the walk.
        Assert.DoesNotContain(plain.Nodes, kv => plain.Parent.TryGetValue(kv.Key, out var p) && p == zone);
        // Mode 1, good fight: the zone is crossed with no tuple.
        var good = g.SpellFlood(h, 0, default, Ai((0, 50)));
        Assert.Equal((0, 0L), (good.Nodes[zone!.Value].State, good.Nodes[zone.Value].Value));
        // The stack's own tile is reached through its zone only in mode 1, and it floods on (009d22f0, +0x63).
        Assert.False(plain.Nodes.ContainsKey(mon!.Pos));
        Assert.True(good.Nodes.ContainsKey(mon.Pos));
        Assert.True(good.Nodes.Count > plain.Nodes.Count);
        // Bad fight (state 0, value < 0): merged at every guarded step, the destinations behind carry it.
        var bad = g.SpellFlood(h, 0, default, Ai((0, -30)));
        Assert.Equal(0, bad.Nodes[zone.Value].State);
        Assert.True(bad.Nodes[zone.Value].Value <= -30);
        // Refused (state ≤ −1): neither the zone nor the stack is reached through it.
        var refused = g.SpellFlood(h, 0, default, Ai((-1, 0)));
        Assert.False(refused.Nodes.ContainsKey(zone.Value));
        Assert.False(refused.Nodes.ContainsKey(mon.Pos));
    }
}
