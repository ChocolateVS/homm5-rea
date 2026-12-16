using H5.Core.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// Passing through a map garrison (H5_Game.exe 009d1700 / 009d22f0 → 009d2070 → 00ca4d50 in the pathfinder, the position
/// handler 008dde10 → 00ca4870 / 00ca4910 on the walk).
/// </summary>
[Collection("adv")]
public class GarrisonPassageTests(Fixture f)
{
    static readonly (int dx, int dy)[] Ortho = { (0, -1), (0, 1), (-1, 0), (1, 0) };

    /// <summary>A garrison of A2M11 emptied and given to <paramref name="owner"/>, its cell and two opposite free neighbours.</summary>
    static (MapObject gar, Tile cell, Tile a, Tile b) Setup(Engine.Adventure g, HeroState h, int owner)
    {
        foreach (var gar in g.Map.Objects.Where(o => o.Kind == ObjectKind.Garrison && o.ActiveTiles.Any()))
        {
            var os = g.S.Obj(gar.Index);
            os.Guards.Clear();
            Array.Fill(os.Army, null);
            os.Owner = owner;
            var cell = gar.FirstActiveTile;
            var fl = g.Map.Floor(cell.Floor)!;
            foreach (var (dx, dy) in Ortho.Take(3).Where((_, i) => i != 1))
            {
                var a = cell.Offset(dx, dy);
                var b = cell.Offset(-dx, -dy);
                if (!fl.InBounds(a.X, a.Y) || !fl.InBounds(b.X, b.Y) || fl.IsBlocked(a.X, a.Y) || fl.IsBlocked(b.X, b.Y)) continue;
                if (g.ObjectsAtTile(a).Any() || g.ObjectsAtTile(b).Any()) continue;
                h.Pos = a;
                if (g.FindPath(h, b) is { Count: 3 } p && p[1] == cell) return (gar, cell, a, b);
            }
        }
        throw new Xunit.Sdk.XunitException("no garrison with two free opposite sides");
    }

    static HeroState MyHero(Engine.Adventure g)
    {
        var h = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == g.Current.Index) ?? g.S.Heroes.First(x => x.Alive);
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == h.Owner);
        h.MovePoints = h.MaxMovePoints = 2000;
        return h;
    }

    [Fact]
    public void APathCrossesAnOwnGarrisonByStraightStepsAndTheStepOffItIsFreeInTheRoute()
    {
        var g = f.NewGame("A2M11");
        var h = MyHero(g);
        var (_, cell, a, b) = Setup(g, h, h.Owner);
        // Every route through or onto the garrison's cell enters and leaves it orthogonally (009d1700 / 00cec660).
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++)
            {
                var from = cell.Offset(dx, dy);
                var fl = g.Map.Floor(cell.Floor)!;
                if (from == cell || !fl.InBounds(from.X, from.Y) || fl.IsBlocked(from.X, from.Y) || g.ObjectsAtTile(from).Any()) continue;
                h.Pos = from;
                foreach (var to in new[] { cell, a, b })
                {
                    if (to == from || g.FindPath(h, to) is not { } p) continue;
                    for (int i = 1; i < p.Count; i++)
                        if (p[i] == cell || p[i - 1] == cell)
                            Assert.False(p[i].X != p[i - 1].X && p[i].Y != p[i - 1].Y, $"diagonal step {p[i - 1]} -> {p[i]}");
                }
            }
    }

    [Fact]
    public void WalkingThroughAnEmptyGarrisonCapturesItAndStoppingOnItHoldsTheHeroUntilHeMovesOn()
    {
        var g = f.NewGame("A2M11");
        var h = MyHero(g);
        var (gar, cell, a, b) = Setup(g, h, -1);
        h.Pos = a;
        var r = g.Apply(new MoveHeroCmd(h.Id, b) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(b, h.Pos);
        Assert.Equal(h.Owner, g.S.Obj(gar.Index).Owner);     // 00ca4870 → 004522a0 on the step through
        Assert.Null(h.InGarrison);                            // 00ca4910 on the step off
        Assert.DoesNotContain(r.Events, e => e is ObjectVisited { What: "garrison" });   // no visit in passing

        // Stopping on the cell: held, and the visit opens the garrison screen.
        h.MovePoints = 2000;
        r = g.Apply(new MoveHeroCmd(h.Id, cell) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(gar.Index, h.InGarrison);
        Assert.Contains(r.Events, e => e is ObjectVisited { What: "garrison" });

        // While he is inside, another hero of his cannot pass: the cell holds a hero (009d1570 → the hero branch).
        var other = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Id != h.Id && x.Owner == h.Owner) ?? Fixture.SecondHero(g, h);
        {
            other.Pos = a;
            other.InTown = -1;
            other.Garrisoned = false;
            var p = g.FindPath(other, b);
            Assert.True(p == null || !p.Contains(cell));
        }

        h.MovePoints = 2000;
        r = g.Apply(new MoveHeroCmd(h.Id, b) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Null(h.InGarrison);
    }

    [Fact]
    public void AnEnemyGarrisonWithTroopsIsNotCrossed()
    {
        var g = f.NewGame("A2M11");
        var h = MyHero(g);
        var (gar, cell, a, b) = Setup(g, h, -1);
        g.S.Obj(gar.Index).Army[0] = new Stack(h.Army.First(s => s is { Count: > 0 })!.Creature, 5);
        h.Pos = a;
        var p = g.FindPath(h, b);
        Assert.True(p == null || !p.Contains(cell));
    }

    /// <summary>A garrison object's stacks are numbered like any army's (its constructor registers the filled slots), and a
    /// won defence writes the fight back on those objects (the generic 004e1880 / 004dc920): the stack stays, its count drops.</summary>
    [Fact]
    public void AGarrisonsStacksAreNumberedAndAWonDefenceKeepsThem()
    {
        var g = f.NewGame("A2M11");
        var h = MyHero(g);
        int enemy = g.S.Players.First(pl => pl.Index != h.Owner && !pl.Team.Equals(g.S.Players.First(x => x.Index == h.Owner).Team)).Index;
        var (gar, cell, a, b) = Setup(g, h, enemy);
        var creature = h.Army.First(s => s is { Count: > 0 })!.Creature;
        var stack = new Stack(creature, 5);
        g.S.Obj(gar.Index).Army[0] = stack;
        g.NumberNewStacks();
        int id = stack.Id;
        Assert.NotEqual(0, id);
        h.Pos = a;
        var r = g.Apply(new MoveHeroCmd(h.Id, cell) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is BattleRequested);
        r = g.Apply(new ResolveBattleCmd(1, new List<ArmySlot>(), new List<ArmySlot> { new(creature, 3) }) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        var army = g.S.Obj(gar.Index).Army;
        Assert.Same(stack, army.Live().Single());
        Assert.Equal(3, stack.Count);
        Assert.Equal(id, stack.Id);
    }
}
