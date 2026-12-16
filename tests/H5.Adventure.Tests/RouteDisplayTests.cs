using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// Route markers (route display 005b0c10 / 005b08e0) and the hover action of script-disabled objects (005ff8f0).
/// </summary>
[Collection("adv")]
public class RouteDisplayTests(Fixture f)
{
    static HeroState MyHero(Engine.Adventure g)
    {
        var h = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == g.Current.Index) ?? g.S.Heroes.First(x => x.Alive);
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == h.Owner);
        h.MovePoints = h.MaxMovePoints = 100000;
        return h;
    }

    /// <summary>A neutral stack with five free cells in a row east of it, only the first next to it.</summary>
    static MapObject LoneMonster(Engine.Adventure g)
    {
        var fl = g.Map.Floor(0)!;
        foreach (var m in g.Map.Objects.Where(o => o.Kind == ObjectKind.Monster && o.Pos.Floor == 0))
        {
            bool ok = true;
            for (int d = 1; d <= 5 && ok; d++)
            {
                var t = m.Pos.Offset(d, 0);
                ok = fl.InBounds(t.X, t.Y) && (d == 1 ? g.GuardingMonster(t)?.Index == m.Index : g.GuardingMonster(t) == null);
            }
            if (ok) return m;
        }
        throw new InvalidOperationException("no lone monster on A2M1");
    }

    [Fact]
    public void GuardZoneStepsAreContestedAndLaterDaysGray()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var m = LoneMonster(g);
        h.Pos = m.Pos.Offset(5, 0);
        var path = new List<Tile> { h.Pos, m.Pos.Offset(4, 0), m.Pos.Offset(3, 0), m.Pos.Offset(2, 0), m.Pos.Offset(1, 0), m.Pos };
        // 005b0aac..: index ≥ guard (+0x20, first cell in a guard zone via 00ceab70) → Contested; the hero's tile is left out.
        Assert.Equal(new[] { RouteMarker.Available, RouteMarker.Available, RouteMarker.Available, RouteMarker.Contested, RouteMarker.Contested },
            g.RouteMarkers(h, path));
        // index ≥ today (+0x18, IAdvMapMovable vfunc 0x3c) → Gray, before the Contested test.
        h.MovePoints = g.StepCost(h, path[0], path[1]) + g.StepCost(h, path[1], path[2]);
        Assert.Equal(new[] { RouteMarker.Available, RouteMarker.Available, RouteMarker.Gray, RouteMarker.Gray, RouteMarker.Gray },
            g.RouteMarkers(h, path));
        h.MovePoints = 0;
        Assert.All(g.RouteMarkers(h, path), k => Assert.Equal(RouteMarker.Gray, k));
    }

    sealed class Hooks(int index, int? mode) : IAdventureScriptHooks
    {
        public bool IsTileBlocked(int player, Tile tile) => false;
        public bool InterceptVisit(HeroState hero, MapObject obj) => obj.Index == index && mode != null;
        public bool StopMovementAt(HeroState hero, Tile from, Tile to) => false;
        public int? DisabledObjectMode(MapObject obj) => obj.Index == index ? mode : null;
    }

    [Fact]
    public void ADisabledMonsterStillGuardsButIsOnlyTouched()
    {
        // 008dce20 meets the guard over the cell through the arrival 008e2250, which goes to the monster's script interface
        // vf 8 (004f1530 → 004b4fe0): OBJECT_TOUCH, and the fight only while the monster is enabled. 00c27d20 still gives it
        // radius 1 (vf 0x1c, the monster cast), so the hero stops in its zone.
        foreach (bool onto in new[] { false, true })
        {
            var g = f.NewGame("A2M1");
            var h = MyHero(g);
            var m = LoneMonster(g);
            h.Pos = m.Pos.Offset(5, 0);
            g.ScriptHooks = new Hooks(m.Index, 0);
            var r = g.Apply(new MoveHeroCmd(h.Id, onto ? m.Pos : m.Pos.Offset(1, 0)) { Player = h.Owner });
            Assert.True(r.Ok, r.Error);
            Assert.Equal(m.Pos.Offset(1, 0), h.Pos);
            Assert.Null(g.S.Battle);
            Assert.Null(g.S.Choice);
            Assert.Contains(r.Events, e => e is ObjectVisited { What: "script" } v && v.Object == m.Index);
            Assert.False(g.S.Obj(m.Index).Removed);
        }
    }

    [Fact]
    public void AnEnabledMonsterIsTouchedThenFoughtAndABoxOpenMeanwhileWaitsForTheBattle()
    {
        // 004b4fe0: the touch trigger before the visit (the fight) for an enabled monster too.
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var m = LoneMonster(g);
        h.Pos = m.Pos.Offset(5, 0);
        g.ScriptHooks = new Hooks(m.Index, null);
        g.S.Obj(m.Index).Guards.ForEach(x => x.Count = 1000);   // no join or flight offer
        var r = g.Apply(new MoveHeroCmd(h.Id, m.Pos) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is ObjectVisited { What: "touch" } v && v.Object == m.Index);
        Assert.NotNull(g.S.Battle);
        // A script's StartCombat may open the battle while a visit's box waits (A2C1M2): the battle is fought first.
        g.S.Choice = new PendingChoice { Kind = "sanctuary", Hero = h.Id, Object = m.Index };
        Assert.False(g.Apply(new AnswerChoiceCmd(true) { Player = h.Owner }).Ok);
        var res = g.Apply(new ResolveBattleCmd(0, h.Army.ToSlots(), new()) { Player = h.Owner });
        Assert.True(res.Ok, res.Error);
        Assert.Null(g.S.Battle);
        Assert.NotNull(g.S.Choice);
    }

    [Fact]
    public void DisabledObjectModeDecidesTheAction()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        foreach (var ex in g.S.Players.First(p => p.Index == h.Owner).Explored) Array.Fill(ex, true);   // the click route is fog-gated (path mode 0)
        var m = LoneMonster(g);
        h.Pos = m.Pos.Offset(3, 0);
        Assert.Equal(AdvAction.Attack, g.Target(h.Owner, h, m.Pos, m).Action);
        // 005ff8f0: disabled object → mode 1 → 7, 2 → 5, 3 → 4; mode 0 and enabled objects keep the normal action.
        (int? mode, AdvAction act)[] cases = { (2, AdvAction.Interact), (3, AdvAction.NoPath), (1, AdvAction.Attack), (0, AdvAction.Attack), (null, AdvAction.Attack) };
        foreach (var (mode, act) in cases)
        {
            g.ScriptHooks = new Hooks(m.Index, mode);
            Assert.Equal(act, g.Target(h.Owner, h, m.Pos, m).Action);
        }
    }

    [Fact]
    public void DisabledEnemyTownTakesItsModeButAnOwnTownStaysOwnTown()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        foreach (var ex in g.S.Players.First(p => p.Index == h.Owner).Explored) Array.Fill(ex, true);   // the click route is fog-gated (path mode 0)
        var town = g.S.Towns.First(t => t.Owner != h.Owner);
        var o = g.Map.Objects[town.Object];
        town.Owner = -1;
        g.S.Heroes.Where(x => x.InTown == town.Object).ToList().ForEach(x => x.InTown = -1);
        town.Garrison = Army.Empty();
        // Next to the entrance, where the town is reached today.
        var e = o.ActiveTiles.FirstOrDefault(o.Pos);
        h.Pos = new[] { (0, 1), (1, 1), (-1, 1), (1, 0), (-1, 0), (0, -1), (1, -1), (-1, -1) }.Select(d => e.Offset(d.Item1, d.Item2))
            .First(t => { h.Pos = t; return g.Target(h.Owner, h, o.Pos, o).Action != AdvAction.NoPath; });
        // 00600e70: an allied town gives OWN_TOWN before 00600060; any other town reaches 005ff8f0, whose disabled test
        // (mode 2 → 5) comes before its town branch.
        g.ScriptHooks = new Hooks(o.Index, 2);
        Assert.Equal(AdvAction.Interact, g.Target(h.Owner, h, o.Pos, o).Action);
        g.ScriptHooks = new Hooks(o.Index, 0);
        Assert.NotEqual(AdvAction.Interact, g.Target(h.Owner, h, o.Pos, o).Action);
        town.Owner = h.Owner;
        g.ScriptHooks = new Hooks(o.Index, 2);
        Assert.Equal(AdvAction.OwnTown, g.Target(h.Owner, h, o.Pos, o).Action);
    }
}
