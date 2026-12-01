using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// Guard zones (H5_Game.exe 00c27d20 radius, 00c27e60 / 00c27c80 membership, 00ceab70 the guard over a cell, the
/// pathfinder's guard map 0045d910 → 00c27fc0, the move's end 008dce20): enemy heroes guard the eight cells around them
/// (only their own in a boat), allies nothing.
/// </summary>
[Collection("adv")]
public class GuardZoneTests(Fixture f)
{
    /// <summary>A 7 × 3 open land strip (no objects, heroes, guards or water) on floor 0; returns its west end.</summary>
    static Tile OpenStrip(Engine.Adventure g)
    {
        var fl = g.Map.Floor(0)!;
        bool Free(Tile t) => fl.InBounds(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !fl.IsWater(t.X, t.Y) && g.ObjectAtTile(t) == null
            && g.GuardingMonster(t) == null && g.S.Heroes.All(h => !h.Alive || h.Pos != t)
            && g.Map.Objects.All(o => o.Pos != t && !o.ActiveTiles.Contains(t) && !o.BlockedTiles.Contains(t));
        for (int y = 2; y < fl.Height - 3; y++)
            for (int x = 2; x < fl.Width - 8; x++)
            {
                bool ok = true;
                for (int dx = 0; dx < 7 && ok; dx++)
                    for (int dy = -1; dy <= 1 && ok; dy++) ok = Free(new Tile(x + dx, y + dy, 0));
                if (ok) return new Tile(x, y, 0);
            }
        throw new InvalidOperationException("no open strip");
    }

    static (HeroState Me, HeroState Enemy) TwoHeroes(Engine.Adventure g)
    {
        var me = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        int team = g.S.Players.First(p => p.Index == me.Owner).Team;
        var enemy = g.S.Heroes.First(x => x.Alive && g.S.Players.First(p => p.Index == x.Owner).Team != team);
        me.MovePoints = me.MaxMovePoints = 5000;
        enemy.InTown = -1; enemy.Garrisoned = false; enemy.InBoat = false;
        me.InTown = -1; me.Garrisoned = false;
        return (me, enemy);
    }

    [Fact]
    public void AnEnemyHeroGuardsTheEightCellsAroundHim()
    {
        var g = f.NewGame("A2M1");
        var (me, enemy) = TwoHeroes(g);
        var w = OpenStrip(g);
        me.Pos = w;
        enemy.Pos = w.Offset(4, 1);
        // 00ceab70 with the mover: the cells around the enemy (and his own) are guarded by him, others not.
        Assert.Equal(enemy.Id, g.GuardAt(w.Offset(3, 0), me)?.Hero?.Id);
        Assert.Equal(enemy.Id, g.GuardAt(w.Offset(5, 0), me)?.Hero?.Id);
        Assert.Null(g.GuardAt(w.Offset(2, 0), me));
        Assert.Null(g.GuardAt(w.Offset(6, 1), me));
        // His own player's view: no guard (vf 0x100 skips own objects; allies have radius −1).
        Assert.Null(g.GuardAt(w.Offset(3, 0), enemy));

        // The route display: Contested from the first guarded cell.
        var path = g.FindPath(me, w.Offset(3, 0))!;
        Assert.Equal(RouteMarker.Contested, g.RouteMarkers(me, path)[^1]);
        Assert.All(g.RouteMarkers(me, path).Take(path.Count - 2), k => Assert.Equal(RouteMarker.Available, k));

        // The guard map: a path may not cross his zone (it goes around through row −1).
        var around = g.FindPath(me, w.Offset(6, -1))!;
        Assert.DoesNotContain(around.Skip(1), t => Math.Max(Math.Abs(t.X - enemy.Pos.X), Math.Abs(t.Y - enemy.Pos.Y)) <= 1);

        // Stepping into the zone ends the move in a fight with him (008dce20 meets the guard first).
        var r = g.Apply(new MoveHeroCmd(me.Id, w.Offset(3, 0)) { Player = me.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(w.Offset(3, 0), me.Pos);
        Assert.NotNull(g.S.Battle);
        Assert.Equal(enemy.Id, g.S.Battle!.DefenderHero);
    }

    [Fact]
    public void AHeroInABoatGuardsOnlyHisOwnCellAndAlliesNothing()
    {
        var g = f.NewGame("A2M1");
        var (me, enemy) = TwoHeroes(g);
        var w = OpenStrip(g);
        me.Pos = w;
        enemy.Pos = w.Offset(4, 1);
        enemy.InBoat = true;   // 00c27d20: IsHeroInBoat → radius 0
        Assert.Null(g.GuardAt(w.Offset(3, 1), me));
        Assert.Equal(enemy.Id, g.GuardAt(enemy.Pos, me)?.Hero?.Id);
        enemy.InBoat = false;
        int team = g.S.Players.First(p => p.Index == me.Owner).Team;
        var ep = g.S.Players.First(p => p.Index == enemy.Owner);
        int old = ep.Team;
        ep.Team = team;   // allied: radius −1
        Assert.Null(g.GuardAt(w.Offset(3, 1), me));
        Assert.Null(g.GuardAt(enemy.Pos, me));
        ep.Team = old;
    }

    [Fact]
    public void TwoStacksOverOneCellTheEarlierOneInTheMapGuardsIt()
    {
        // 00ceab70 walks the floor's object list, which the loader fills in map order (0041aad0 → floor vf 0xc → 0099d300).
        foreach (var id in new[] { "A2M1", "A1M2", "A1M5", "A2M11" })
        {
            Engine.Adventure g;
            try { g = f.NewGame(id); } catch { continue; }
            var stacks = g.Map.Objects.Where(o => o.Kind == ObjectKind.Monster && !g.S.Obj(o.Index).Removed).ToList();
            foreach (var a in stacks)
                foreach (var b in stacks)
                {
                    if (a.Index >= b.Index || a.Pos.Floor != b.Pos.Floor) continue;
                    if (Math.Max(Math.Abs(a.Pos.X - b.Pos.X), Math.Abs(a.Pos.Y - b.Pos.Y)) != 2) continue;
                    var cell = new Tile((a.Pos.X + b.Pos.X) / 2, (a.Pos.Y + b.Pos.Y) / 2, a.Pos.Floor);
                    if (g.ObjectAtTile(cell) != null || g.GuardingMonster(cell) is not { } guard) continue;
                    Assert.Equal(a.Index, guard.Index);
                    return;
                }
        }
        Assert.Fail("no two stacks sharing a guarded cell on the test maps");
    }
}

