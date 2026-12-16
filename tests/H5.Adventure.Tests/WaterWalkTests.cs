using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// Boots of Levitation (Adventure.WaterWalk.cs): movement type 4 of hero vf 0x108 = 00b4bcd0 — the pathfinder's water
/// crossing (00c07f80, pf +0x77), the route query's refusals (00ceb710), the route cut (00ceadc0 / 00ce9fa0), the flat
/// step price (00ca9a70 mode 4) and the type's day movement (00b4bc50 / 00b4dd40 +0x154).
/// </summary>
[Collection("adv")]
public class WaterWalkTests(Fixture f)
{
    static readonly (int dx, int dy)[] Around = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

    static AdvResult Do(Engine.Adventure g, AdvCommand c) => g.Apply(c with { Player = g.Current.Index });

    HashSet<Tile> _objects = new();

    bool FreeLand(Engine.Adventure g, MapFloor fl, Tile t) =>
        fl.InBounds(t.X, t.Y) && !fl.IsWater(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !_objects.Contains(t) &&
        g.S.Heroes.All(h => h.Pos != t) && g.GuardingMonster(t) == null;

    bool FreeWater(Engine.Adventure g, MapFloor fl, Tile t) =>
        fl.InBounds(t.X, t.Y) && fl.IsWater(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !_objects.Contains(t) &&
        g.BoatAt(t) == null && g.GuardingMonster(t) == null;

    /// <summary>
    /// A hero on a shore with a land cell across at most five water cells that he cannot walk to, or only by a long way round:
    /// (game, hero, shore, first water cell, the far land cell). The hero has no boots yet.
    /// </summary>
    (Engine.Adventure G, HeroState H, Tile Shore, Tile Water, Tile Far) Strait()
    {
        var g = f.NewGame("A1L10");
        var h = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == g.Current.Index) ?? g.S.Heroes.First(x => x.Alive);
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == h.Owner);
        h.InTown = -1;
        h.Artifacts.Remove("BOOTS_OF_LEVITATION");
        h.Artifacts.Remove("ANGEL_WINGS");
        var fl = g.Map.Floor(h.Pos.Floor)!;
        var home = h.Pos;
        int straits = 0, lands = 0;
        _objects = g.Map.Objects.SelectMany(o => o.ActiveTiles.Append(o.Pos)).ToHashSet();
        for (int y = 2; y < fl.Height - 2; y++)
            for (int x = 2; x < fl.Width - 2; x++)
            {
                var shore = new Tile(x, y, h.Pos.Floor);
                if (!FreeLand(g, fl, shore)) continue;
                foreach (var (dx, dy) in Around)
                {
                    var w1 = shore.Offset(dx, dy);
                    if (!FreeWater(g, fl, w1)) continue;
                    straits++;
                    // Breadth-first over free water, at most five cells out: the first free land cell away from the shore.
                    var depth = new Dictionary<Tile, int> { [w1] = 1 };
                    var queue = new Queue<Tile>();
                    queue.Enqueue(w1);
                    while (queue.Count > 0)
                    {
                        var w = queue.Dequeue();
                        foreach (var (ex, ey) in Around)
                        {
                            var n = w.Offset(ex, ey);
                            if (depth.ContainsKey(n)) continue;
                            if (FreeWater(g, fl, n)) { if (depth[w] < 5) { depth[n] = depth[w] + 1; queue.Enqueue(n); } continue; }
                            if (!FreeLand(g, fl, n) || Math.Max(Math.Abs(n.X - shore.X), Math.Abs(n.Y - shore.Y)) < 3) continue;
                            depth[n] = 99;
                            lands++;
                            h.Pos = shore;
                            h.MovePoints = 100000;
                            if (g.FindPath(h, n) is not { } byLand || byLand.Count > depth[w] + 8) return (g, h, shore, w1, n);
                        }
                    }
                }
            }
        h.Pos = home;
        throw new InvalidOperationException($"A1L10 has no water to cross (floor {h.Pos.Floor} {fl.Width}x{fl.Height}, shores {straits}, land beyond {lands})");
    }

    [Fact]
    public void BootsOfLevitationCrossWaterButDoNotEndOnIt()
    {
        var (g, h, shore, water, far) = Strait();
        Assert.Null(g.FindPath(h, water));
        h.Artifacts.Add("BOOTS_OF_LEVITATION");
        Assert.Equal(4, g.MoveType(h));
        // 00ceb710: a water cell without an object is no destination.
        Assert.Null(g.FindPath(h, water));
        var path = Assert.IsType<List<Tile>>(g.FindPath(h, far));
        Assert.Contains(path, t => g.IsWaterTile(t));
        Assert.True(path.Count <= 8, $"{path.Count} cells");
        h.MovePoints = 100000;
        var r = Do(g, new MoveHeroCmd(h.Id, far));
        Assert.True(r.Ok, r.Error);
        Assert.Equal(far, h.Pos);
        Assert.False(h.InBoat);
    }

    [Fact]
    public void ACrossingTheDaysPointsDoNotCoverIsNotStarted()
    {
        var (g, h, shore, water, far) = Strait();
        h.Artifacts.Add("BOOTS_OF_LEVITATION");
        // 00ceadc0: the first step onto the water is paid, the crossing is not — the route ends on the last cell where a
        // move may end, the shore.
        h.MovePoints = 150;
        var r = Do(g, new MoveHeroCmd(h.Id, far));
        Assert.False(r.Ok);
        Assert.Equal(shore, h.Pos);
        Assert.Equal(150, h.MovePoints);
        Assert.Equal(0, g.LevitationRouteEnd(h, g.FindPath(h, far)!));
        Assert.False(g.MayEndMoveAt(water));
        Assert.True(g.MayEndMoveAt(far));
    }

    [Fact]
    public void ACrossingIsShownGrayFromItsFirstWaterCellWhenThePointsDoNotCoverIt()
    {
        var (g, h, shore, water, far) = Strait();
        h.Artifacts.Add("BOOTS_OF_LEVITATION");
        var path = g.FindPath(h, far)!;
        int first = path.FindIndex(t => g.IsWaterTile(t)) - 1; // marker index (the hero's tile is left out)
        // 00b4f930 / 008dab10: the water cells (no 0x200 / 00ce9fa0) and the landing form one run, charged at its first
        // cell with the whole run's price.
        int paid = 0;
        for (int i = 1; i <= first + 1; i++) paid += g.StepCost(h, path[i - 1], path[i]);
        // The points cover the first water step (our old per-step charge showed it Available), not the whole crossing.
        h.MovePoints = paid;
        var k = g.RouteMarkers(h, path);
        Assert.All(k.Take(first), m => Assert.NotEqual(RouteMarker.Gray, m));
        Assert.All(k.Skip(first), m => Assert.Equal(RouteMarker.Gray, m));
        h.MovePoints = 100000;
        Assert.DoesNotContain(RouteMarker.Gray, g.RouteMarkers(h, path));
    }

    [Fact]
    public void ALevitatingHeroPaysTheFlatStepAndHasTheBaseDayMovement()
    {
        var (g, h, shore, water, far) = Strait();
        h.Artifacts.Remove("BOOTS_OF_SPEED");
        int plain = g.ComputeMaxMovePoints(h);
        h.Artifacts.Add("BOOTS_OF_SPEED");
        int walking = g.ComputeMaxMovePoints(h);
        h.Artifacts.Add("BOOTS_OF_LEVITATION");
        int levitating = g.ComputeMaxMovePoints(h);
        // 00b4dd40: the third value has no Logistics and no Boots of Speed term.
        Assert.True(walking > plain && levitating <= plain, $"{levitating} <= {plain} < {walking}");
        // 00ca9a70: every mode but 0 costs 100, 141 diagonally, whatever the ground and the roads.
        var fl = g.Map.Floor(shore.Floor)!;
        foreach (var (dx, dy) in Around)
        {
            var n = shore.Offset(dx, dy);
            if (!fl.InBounds(n.X, n.Y)) continue;
            Assert.Equal(dx != 0 && dy != 0 ? 141 : 100, g.StepCost(h, shore, n));
        }
        // Angel Wings take the boots' place (00b4bcd0: type 2, flight).
        h.Artifacts.Add("ANGEL_WINGS");
        Assert.False(g.WaterWalks(h));
        Assert.Equal(2, g.MoveType(h));
        Assert.Equal(levitating, g.ComputeMaxMovePoints(h));
    }

    /// <summary>Angel Wings (type 2, pf +0x76): the winged hero crosses water as the levitating one does, and ends on land.</summary>
    [Fact]
    public void AWingedHeroFliesOverWater()
    {
        var (g, h, shore, water, far) = Strait();
        h.Artifacts.Add("ANGEL_WINGS");
        Assert.Null(g.FindPath(h, water));
        var path = Assert.IsType<List<Tile>>(g.FindPath(h, far));
        Assert.Contains(path, t => g.IsWaterTile(t));
        h.MovePoints = 100000;
        var r = Do(g, new MoveHeroCmd(h.Id, far));
        Assert.True(r.Ok, r.Error);
        Assert.Equal(far, h.Pos);
    }

    /// <summary>
    /// 009d1c40 / 00c08522: a flier crosses impassable terrain (not the map's edge) as cells where no move ends; a walker
    /// cannot step there.
    /// </summary>
    [Fact]
    public void AWingedHeroFliesOverImpassableGround()
    {
        var g = f.NewGame("A1L10");
        var h = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == g.Current.Index) ?? g.S.Heroes.First(x => x.Alive);
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == h.Owner);
        h.InTown = -1;
        h.Artifacts.Remove("BOOTS_OF_LEVITATION");
        h.Artifacts.Remove("ANGEL_WINGS");
        var fl = g.Map.Floor(h.Pos.Floor)!;
        _objects = g.Map.Objects.SelectMany(o => o.ActiveTiles.Concat(o.BlockedTiles).Append(o.Pos)).ToHashSet();
        bool Rock(Tile t) => fl.InBounds(t.X, t.Y) && fl.Kind[t.Y * fl.Width + t.X] == TileKind.Impassable && !_objects.Contains(t);
        for (int y = 3; y < fl.Height - 3; y++)
            for (int x = 3; x < fl.Width - 3; x++)
            {
                var a = new Tile(x, y, h.Pos.Floor);
                if (!FreeLand(g, fl, a)) continue;
                foreach (var (dx, dy) in Around.Take(4))
                {
                    var b = a.Offset(dx, dy);
                    var c = b.Offset(dx, dy);
                    if (!Rock(b) || !FreeLand(g, fl, c)) continue;
                    h.Pos = a;
                    h.MovePoints = 100000;
                    h.Artifacts.Remove("ANGEL_WINGS");
                    if (g.FindPath(h, c) is { } walk && walk.Count <= 3) continue;
                    Assert.True(g.FlyOver(b));
                    h.Artifacts.Add("ANGEL_WINGS");
                    var path = Assert.IsType<List<Tile>>(g.FindPath(h, c));
                    Assert.Equal(new[] { a, b, c }, path);
                    Assert.False(g.MayEndMoveAt(b));
                    var r = Do(g, new MoveHeroCmd(h.Id, c));
                    Assert.True(r.Ok, r.Error);
                    Assert.Equal(c, h.Pos);
                    Assert.Equal(100000 - 200, h.MovePoints);
                    return;
                }
            }
        throw new InvalidOperationException("A1L10 has no rock to fly over");
    }
}
