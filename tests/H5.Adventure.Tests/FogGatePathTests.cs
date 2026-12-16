using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The path flood's fog gate (H5_Game.exe 00c08890 at 00c08a32: pathfinder +0x68 = settings +0x48, set by 00c076d0 only in
/// path modes 0 / 8 / 9): the human's route searches and the caravans' do not expand cells the owner has not explored;
/// the AI's and the scripts' (modes 1 - 7) do.
/// </summary>
[Collection("adv")]
public class FogGatePathTests(Fixture f)
{
    /// <summary>A 7 × 3 open land strip on floor 0 (no objects, heroes, guards or water); returns its west end.</summary>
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

    (Engine.Adventure G, HeroState Me, Tile W, bool[] Ex, int Width) Game()
    {
        var g = f.NewGame("A2M1");
        var me = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        me.MovePoints = me.MaxMovePoints = 5000;
        me.InTown = -1; me.Garrisoned = false; me.InBoat = false;
        var w = OpenStrip(g);
        me.Pos = w;
        var ex = g.S.Players.First(p => p.Index == me.Owner).Explored[0];
        Array.Fill(ex, true);
        return (g, me, w, ex, g.Map.Floor(0)!.Width);
    }

    [Fact]
    public void TheHumansRouteGoesRoundAnUnexploredCell()
    {
        var (g, me, w, ex, width) = Game();
        var target = w.Offset(6, 0);
        var black = w.Offset(3, 0);
        Assert.Contains(black, g.FindPath(me, target, fog: true)!);   // all explored: the straight line
        ex[black.Y * width + black.X] = false;
        var gated = g.FindPath(me, target, fog: true)!;
        Assert.DoesNotContain(black, gated);
        Assert.Equal(target, gated[^1]);
        // The AI / scripts (modes 1 - 7) are not gated: still the straight line.
        Assert.Contains(black, g.FindPath(me, target)!);
        // The cursor / click target (path mode 0) and the stored path (CSetWalkPathCmd) take the gated route.
        Assert.DoesNotContain(black, g.Target(me.Owner, me, target, null).Path!);
        Assert.True(g.Apply(new SetWalkPathCmd(me.Id, target) { Player = me.Owner }).Ok);
        Assert.DoesNotContain(black, me.WalkPath!);
        // The caravans' searches (modes 8 / 9, the owner's grid) are gated too.
        Assert.DoesNotContain(black, g.CaravanRoute(me.Owner, w, target)!.Value.Path);
    }

    [Fact]
    public void AnUnexploredTargetEndsTheRoute()
    {
        var (g, me, w, ex, width) = Game();
        var target = w.Offset(6, 0);
        ex[target.Y * width + target.X] = false;
        // Its node is recorded when a neighbour expands; only its own expansion is skipped.
        var path = g.FindPath(me, target, fog: true);
        Assert.NotNull(path);
        Assert.Equal(target, path![^1]);
        Assert.Equal(7, path.Count);
    }

    [Fact]
    public void NoRouteThroughAWallOfBlackFog()
    {
        var (g, me, w, ex, width) = Game();
        var fl = g.Map.Floor(0)!;
        // Every cell of the column three east of the hero unexplored, the whole height of the map.
        for (int y = 0; y < fl.Height; y++) ex[y * width + w.X + 3] = false;
        var target = w.Offset(6, 0);
        Assert.Null(g.FindPath(me, target, fog: true));
        Assert.NotNull(g.FindPath(me, target));
        // The cells of the black column themselves are still reached (and end the route).
        Assert.NotNull(g.FindPath(me, w.Offset(3, 0), fog: true));
    }
}
