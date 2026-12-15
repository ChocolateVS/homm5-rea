using H5.Adventure.Engine;
using H5.Adventure.AI;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>The AI's move command walks its search route (<see cref="MoveHeroCmd.Route"/>, 0086b6d0 / 00868f70).</summary>
[Collection("adv")]
public class AiRouteTests(Fixture f)
{
    [Fact]
    public void A_move_with_a_route_walks_that_route_and_a_broken_route_is_refused()
    {
        var g = f.NewGame("A2M1", 5);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index && !x.Garrisoned);
        h.MovePoints = h.MaxMovePoints = 2000;
        // An open cell where a free cell two steps away is reached directly and by a detour of two diagonal steps.
        h.InTown = -1;
        Tile p = h.Pos;
        (Tile Mid, Tile End)? pick = null;
        var fl = g.Map.Floor(h.Pos.Floor)!;
        for (int y = 3; y < fl.Height - 3 && pick == null; y += 2)
            for (int x = 3; x < fl.Width - 3 && pick == null; x += 2)
            {
                p = new Tile(x, y, h.Pos.Floor);
                if (fl.IsWater(x, y) || g.Map.Objects.Any(o => o.Pos == p) || g.S.Heroes.Any(o => o.Id != h.Id && o.Pos == p)) continue;
                h.Pos = p;
                var mid = new Tile(x + 1, y + 1, p.Floor);
                var end = new Tile(x + 2, y, p.Floor);
                if (g.FindPath(h, mid) is { Count: 2 } && g.FindPath(h, end) is { Count: 3 } direct && direct[1] != mid
                    && g.GuardingMonster(mid) == null && g.GuardingMonster(end) == null
                    && !g.S.Heroes.Any(o => o.Pos == end) && !g.Map.Objects.Any(o => o.Pos == end || o.Pos == mid))
                    pick = (mid, end);
            }
        Assert.NotNull(pick);
        var (m, e) = pick!.Value;
        var bad = g.Apply(new MoveHeroCmd(h.Id, e) { Player = h.Owner, Route = new List<Tile> { p, e } });
        Assert.False(bad.Ok);
        var r = g.Apply(new MoveHeroCmd(h.Id, e) { Player = h.Owner, Route = new List<Tile> { p, m, e } });
        Assert.True(r.Ok);
        Assert.Equal(e, h.Pos);
        var moved = r.Events.OfType<HeroMoved>().Single();
        Assert.Equal(new[] { p, m, e }, moved.Path);
    }

    [Fact]
    public void A_town_without_a_shipyard_offers_its_slipway_when_it_can_build_both_now()
    {
        // 00bcbd80: TB_SHIPYARD below level 1 → its next level's cost is added, and the town is left out while its build
        // period runs (town vf 0x9c = 00cce4e0).
        foreach (var map in new[] { "A2S1", "A1L10", "A2M1" })
        {
            var g = f.NewGame(map);
            int me = g.Current.Index;
            foreach (var o in g.Map.Objects.Where(o => o.Kind == ObjectKind.Town))
            {
                if (g.S.Town(o.Index) is not { } t || !t.MaxLevel.ContainsKey("TB_SHIPYARD") || g.SlipwayOf(o.Index) is not { } slip
                    || g.ShipyardStatus(o.Index) != "ok") continue;
                t.Owner = me;
                t.Built.Remove("TB_SHIPYARD");
                t.BuildCounter = 5;
                for (int i = 0; i < 7; i++) g.Current.Purse[i] = 100000;
                Assert.Equal(o.Index, OriginalAdventureAI.Slipways(g, me)[slip]);
                t.BuildCounter = 0;
                Assert.False(OriginalAdventureAI.Slipways(g, me).ContainsKey(slip));
                t.BuildCounter = 5;
                for (int i = 0; i < 7; i++) g.Current.Purse[i] = 0;
                g.Current.Purse[Purse.Gold] = Engine.Adventure.ShipCostGold;
                g.Current.Purse[Purse.Wood] = Engine.Adventure.ShipCostWood;
                Assert.False(OriginalAdventureAI.Slipways(g, me).ContainsKey(slip));
                return;
            }
        }
        Assert.Fail("no coastal town");
    }

    [Fact]
    public void Mode_three_routes_pass_a_weaker_neutral_guard_only()
    {
        // 00868f70 → 00cebcb0 mode 3: settings +0x58, threshold 1.0f; 009d19a0 passes a monster's zone cell when
        // 004eabb0 (hero army / guard army) ≥ 1.0, else the cell ends the walk as in mode 0 (then only the target follows).
        var g = f.NewGame("A1L10");
        var h = g.S.Heroes.First(x => x.Alive && !x.InBoat);
        h.MovePoints = h.MaxMovePoints = 3000;
        var plain = g.SpellFlood(h, 0, default);
        var mons = plain.Nodes.Keys.Select(t => g.GuardingMonster(t)).OfType<MapObject>().Distinct().ToList();
        Assert.NotEmpty(mons);
        bool Through(bool ratio) =>
            plain.Nodes.Keys.Concat(mons.SelectMany(m => Enumerable.Range(-3, 7).SelectMany(dx => Enumerable.Range(-3, 7)
                    .Select(dy => new Tile(m.Pos.X + dx, m.Pos.Y + dy, m.Pos.Floor)))))
                .Distinct().Take(400)
                .Any(t => g.FindPath(h, t, ratio) is { } p && p.Skip(1).Take(p.Count - 3).Any(x => g.GuardingMonster(x) != null));
        foreach (var m in g.Map.Objects.Where(o => o.Kind == ObjectKind.Monster)) SetGuards(g, m, 100000);
        Assert.False(Through(true));
        foreach (var m in g.Map.Objects.Where(o => o.Kind == ObjectKind.Monster)) SetGuards(g, m, 1);
        Assert.False(Through(false));
        Assert.True(Through(true));
    }

    /// <summary>A map monster's army is its Guards list; its state Army stays empty (an empty army must not pass as weak).</summary>
    static void SetGuards(Engine.Adventure g, MapObject m, int count)
    {
        var os = g.S.Obj(m.Index);
        os.Guards = new List<Stack> { new("CREATURE_PEASANT", count) };
        os.Army = new Stack?[7];
    }

    [Fact]
    public void Mode_six_areas_walk_through_guard_zones_but_not_onto_armies()
    {
        // 009c26ca: mode 6 without a hero (pf +0x6c = 0): 009d19a0 walks on through a zone, 009d1700 refuses an army's cell.
        var g = f.NewGame("A1L10");
        var h = g.S.Heroes.First(x => x.Alive && !x.InBoat);
        int limit = g.SimultaneousAreaLimit(h);
        var plain = g.ReachableCosts(h, limit);
        var area = g.ReachableCosts(h, limit, passGuards: true);
        Assert.True(area.Count > plain.Count);
        Assert.DoesNotContain(area.Keys, t => g.Map.Objects.Any(o => o.Kind == ObjectKind.Monster && o.Pos == t && !g.S.Obj(o.Index).Removed));
        Assert.Contains(area.Keys, t => g.GuardingMonster(t) != null && !plain.ContainsKey(t));
    }
}
