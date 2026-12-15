using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// 008dffd0: a move order whose first step the hero cannot pay (008dad60) does not move him; the client raises
/// HERO_NO_MOVEPOINTS (008db000) on the refusal "not enough movement points" (AdventureScreen.SendMove).
/// </summary>
[Collection("adv")]
public class NoMovePointsTests(Fixture f)
{
    [Fact]
    public void Move_without_movement_points_is_refused_with_the_no_movepoints_error()
    {
        var g = f.NewGame("A2M1");
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.MovePoints = 0;
        var start = h.Pos;
        int refused = 0;
        foreach (var (dx, dy) in new[] { (0, -1), (0, 1), (-1, 0), (1, 0), (-1, -1), (1, -1), (-1, 1), (1, 1) })
        {
            var r = g.Apply(new MoveHeroCmd(h.Id, new Tile(start.X + dx, start.Y + dy, start.Floor)) { Player = h.Owner });
            Assert.False(r.Ok);
            if (r.Error == "not enough movement points") refused++;
            Assert.Equal(start, h.Pos);
            Assert.Equal(0, h.MovePoints);
        }
        Assert.True(refused > 0);
    }
}
