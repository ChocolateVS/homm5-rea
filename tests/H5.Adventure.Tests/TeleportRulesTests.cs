using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>Teleports: CAdvMapTeleport visit 00c24dc0 → 00c252f0, exits FUN_00afabe0 / 00afadd0.</summary>
[Collection("adv")]
public class TeleportRulesTests(Fixture f)
{
    static (Engine.Adventure g, HeroState h, List<MapObject> os) Setup(Fixture f, params string[] types)
    {
        var g = f.NewGame("A2M1");
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.MovePoints = h.MaxMovePoints = 2000;
        // Placed buildings stand in for the teleports (one group, GroupID 77).
        var list = g.Map.Objects.Where(x => x.Kind == ObjectKind.Building && x.ActiveTiles.Any() && g.S.Obj(x.Index).Guards.Count == 0
                                            && AdventureDb.BankFor(x.Shared.Type) == null).Take(types.Length).ToList();
        for (int i = 0; i < types.Length; i++)
        {
            var o = list[i];
            var old = o.Shared;
            o.Shared = new SharedDef { Type = types[i], Messages = old.Messages, Active = old.Active, Blocked = old.Blocked, Passable = old.Passable, Path = old.Path };
            o.Props["GroupID"] = "77";
        }
        return (g, h, list);
    }

    static List<AdvEvent> Visit(Engine.Adventure g, HeroState h, MapObject o)
    {
        h.Pos = o.ActiveTiles.First();
        var r = g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        return r.Events.ToList();
    }

    [Fact]
    public void TwoWayMonolithSendsTheHeroToTheOtherOfItsGroup()
    {
        var (g, h, os) = Setup(f, "BUILDING_MONOLITH_TWO_WAY", "BUILDING_MONOLITH_TWO_WAY");
        Visit(g, h, os[0]);
        Assert.Equal(os[1].ActiveTiles.First(), h.Pos);
    }

    [Fact]
    public void MonolithWithoutExitShowsItsSecondText()
    {
        var (g, h, os) = Setup(f, "BUILDING_MONOLITH_ONE_WAY_ENTRANCE");
        Assert.Contains(Visit(g, h, os[0]), e => e is ObjectVisited { What: "msg:2" });
        Assert.Equal(os[0].ActiveTiles.First(), h.Pos);
    }

    [Fact]
    public void OwnHeroOnTheExitBlocksItWithTheBlockedExitText()
    {
        // 00ce9ed0 passes a live hero; 00c24a70 shows [3] for one of the visitor's team.
        var (g, h, os) = Setup(f, "BUILDING_MONOLITH_ONE_WAY_ENTRANCE", "BUILDING_MONOLITH_ONE_WAY_EXIT");
        var other = g.S.Heroes.First(x => x.Alive && x.Id != h.Id);
        other.Owner = h.Owner;
        other.Pos = os[1].ActiveTiles.First();
        Assert.Contains(Visit(g, h, os[0]), e => e is ObjectVisited { What: "msg:3" });
        Assert.Equal(os[0].ActiveTiles.First(), h.Pos);
        Assert.Null(g.S.Battle);
    }

    [Fact]
    public void EnemyHeroOnTheExitIsAttacked()
    {
        var (g, h, os) = Setup(f, "BUILDING_MONOLITH_ONE_WAY_ENTRANCE", "BUILDING_MONOLITH_ONE_WAY_EXIT");
        var other = g.S.Heroes.First(x => x.Alive && x.Id != h.Id);
        var me = g.S.Players.First(p => p.Index == h.Owner);
        other.Owner = g.S.Players.First(p => p.Team != me.Team).Index;
        other.Pos = os[1].ActiveTiles.First();
        Visit(g, h, os[0]);
        Assert.Equal(os[0].ActiveTiles.First(), h.Pos);
        Assert.NotNull(g.S.Battle);
    }

    [Fact]
    public void OneWayExitDoesNotTeleport()
    {
        var (g, h, os) = Setup(f, "BUILDING_MONOLITH_ONE_WAY_EXIT", "BUILDING_MONOLITH_ONE_WAY_ENTRANCE");
        Assert.Contains(Visit(g, h, os[0]), e => e is ObjectVisited { What: "msg:2" });
        Assert.Equal(os[0].ActiveTiles.First(), h.Pos);
    }
    /// <summary>A monster moved onto the exit's cell (00c24a70: the teleport is held back, the hero meets the monster).</summary>
    sealed class MovedMonster(MapObject m) : IDisposable
    {
        public readonly MapObject Monster = m;
        readonly (Tile Pos, string Mood, string Courage) _old = (m.Pos, m.Mood, m.Courage);
        public void Dispose() => (Monster.Pos, Monster.Mood, Monster.Courage) = _old;   // the fixture's map is shared
    }

    static MovedMonster MonsterOnExit(Engine.Adventure g, MapObject exit, int count)
    {
        var moved = new MovedMonster(g.Map.Objects.First(x => x.Kind == ObjectKind.Monster && !g.S.Obj(x.Index).Removed));
        var m = moved.Monster;
        m.Pos = exit.ActiveTiles.First();
        m.Mood = "MONSTER_MOOD_HOSTILE"; m.Courage = "MONSTER_COURAGE_ALWAYS_FIGHT";
        var os = g.S.Obj(m.Index);
        os.Guards = new List<Stack> { new(os.Guards[0].Creature, count) };
        // No other stack guards the exit's cell (00ceacb0 counts the zones over it).
        foreach (var x in g.Map.Objects)
            if (x.Kind == ObjectKind.Monster && x != m && x.Pos.Floor == m.Pos.Floor && Math.Max(Math.Abs(x.Pos.X - m.Pos.X), Math.Abs(x.Pos.Y - m.Pos.Y)) <= 1)
                g.S.Obj(x.Index).Removed = true;
        return moved;
    }

    [Fact]
    public void AMonsterOnTheExitIsMetFirstAndTheHeldTeleportRunsAfterTheWonBattle()
    {
        var (g, h, os) = Setup(f, "BUILDING_MONOLITH_TWO_WAY", "BUILDING_MONOLITH_TWO_WAY");
        using var moved = MonsterOnExit(g, os[1], 100000);
        var m = moved.Monster;
        Visit(g, h, os[0]);
        // 008d9da0: held on the hero, who stays at the entrance and fights (movable vf 0x74).
        Assert.Equal(os[0].ActiveTiles.First(), h.Pos);
        Assert.NotNull(h.PendingTeleport);
        Assert.NotNull(g.S.Battle);
        Assert.Equal(m.Index, g.S.Battle!.DefenderObject);
        var r = g.Apply(new ResolveBattleCmd(0, h.Army.Live().Select(st => new H5.Core.Data.ArmySlot(st.Creature, st.Count)).ToList(), new()) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        // 00af3670 → 008d9df0: the winner is placed on the exit.
        Assert.Null(h.PendingTeleport);
        Assert.Equal(os[1].ActiveTiles.First(), h.Pos);
        Assert.True(g.S.Obj(m.Index).Removed);
    }

    [Fact]
    public void TheHeldTeleportRunsWhenTheMonstersJoinAndStaysWhenTheyAreLetGo()
    {
        var (g, h, os) = Setup(f, "BUILDING_MONOLITH_TWO_WAY", "BUILDING_MONOLITH_TWO_WAY");
        using var moved = MonsterOnExit(g, os[1], 1);
        var m = moved.Monster;
        var held = new PendingTeleport { From = os[0].ActiveTiles.First(), To = os[1].ActiveTiles.First() };
        var stacks = g.S.Obj(m.Index).Guards.Select(s => new Stack(s.Creature, s.Count)).ToList();
        h.Pos = held.From;

        // Leave them (CMonsterFleeCmd 0042ad40) neither runs nor drops it.
        h.PendingTeleport = held;
        g.S.Choice = new PendingChoice { Kind = "monster_flee", Hero = h.Id, Object = m.Index, Creatures = stacks };
        Assert.True(g.Apply(new AnswerChoiceCmd(Accept: false) { Player = h.Owner }).Ok);
        Assert.Same(held, h.PendingTeleport);
        Assert.Equal(held.From, h.Pos);

        // A second teleport is not stored over a held one (008d9da0 tests the flag); the join runs the held one (0042c0f0).
        g.S.Obj(m.Index).Removed = false;
        g.S.Choice = new PendingChoice { Kind = "join_free", Hero = h.Id, Object = m.Index, Creatures = stacks };
        Assert.True(g.Apply(new AnswerChoiceCmd(Accept: true) { Player = h.Owner }).Ok);
        Assert.Null(h.PendingTeleport);
        Assert.Equal(held.To, h.Pos);
    }
    [Fact]
    public void WithTwoGuardZonesOverTheExitTheTeleportIsNotHeldBack()
    {
        var (g, h, os) = Setup(f, "BUILDING_MONOLITH_TWO_WAY", "BUILDING_MONOLITH_TWO_WAY");
        using var moved = MonsterOnExit(g, os[1], 100000);
        // 00ceacb0: an enemy hero next to the exit is a second zone over its cell.
        var enemy = g.S.Heroes.First(x => x.Alive && x.Owner >= 0 && g.S.Players.First(p => p.Index == x.Owner).Team != g.S.Players.First(p => p.Index == h.Owner).Team);
        enemy.InTown = -1; enemy.Garrisoned = false;
        var cell = os[1].ActiveTiles.First();
        var fl = g.Map.Floor(cell.Floor)!;
        enemy.Pos = new[] { (0, 1), (0, -1), (1, 0), (-1, 0), (1, 1), (-1, -1), (1, -1), (-1, 1) }.Select(d => cell.Offset(d.Item1, d.Item2))
            .First(t => fl.InBounds(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !g.ObjectsAtTile(t).Any());
        Visit(g, h, os[0]);
        Assert.Null(h.PendingTeleport);
        Assert.NotNull(g.S.Battle);
        Assert.Equal(os[0].ActiveTiles.First(), h.Pos);
    }
}
