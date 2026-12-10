using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Tests;

/// <summary>
/// The saved tactics arrangement (NWorld::CArmyPlacement: save 0045be30 from army vf 0xd8 = 004d93b0 at the end of the
/// army's placement, restore 0045a9d0 from army vf 0x40 = 004db990 at the next battle's start, match 0045a650 on the
/// adventure stack object).
/// </summary>
[Collection("adv")]
public class TacticsArrangementTests(Fixture f)
{
    (Engine.Adventure G, HeroState Mine, HeroState Other) Setup()
    {
        var g = f.NewGame();
        var mine = g.S.Heroes.First(h => h.Alive && h.Owner == g.Current.Index);
        var other = g.S.Heroes.First(h => h.Alive && h.Owner != g.Current.Index && h.Owner >= 0);
        g.Player(mine.Owner)!.Human = true;
        g.Player(other.Owner)!.Human = false;
        foreach (var h in new[] { mine, other }) { h.Perks.Clear(); h.Skills.Clear(); Array.Fill(h.Army, null); }
        mine.Army[0] = new Stack("CREATURE_PEASANT", 30) { Id = ++g.S.NextStackId };
        mine.Army[2] = new Stack("CREATURE_ARCHER", 12) { Id = ++g.S.NextStackId };
        mine.Army[5] = new Stack("CREATURE_FOOTMAN", 8) { Id = ++g.S.NextStackId };
        other.Army[1] = new Stack("CREATURE_FOOTMAN", 9) { Id = ++g.S.NextStackId };
        return (g, mine, other);
    }

    static void Pend(Engine.Adventure g, HeroState att, HeroState def)
    {
        att.Alive = def.Alive = true;
        if (def.Army.StackCount() == 0) def.Army[1] = new Stack("CREATURE_FOOTMAN", 9) { Id = ++g.S.NextStackId };
        g.S.Battle = new PendingBattle
        {
            AttackerHero = att.Id, DefenderHero = def.Id, DefenderObject = -1, Where = def.Pos,
            DefenderArmy = def.Army.Live().Select(s => s.Snapshot()).ToList(),
        };
    }

    static Dictionary<int, Cell> Cells(BattleState s, int side) =>
        s.Units.Where(u => u.Side == side && u.ArmyStackId != 0 && !u.Reserve).ToDictionary(u => u.ArmyStackId, u => u.Pos);

    /// <summary>Fights the pending battle's tactics as side <paramref name="side"/> — the stack <paramref name="moved"/> is put on another cell — and ends the battle won by the attacker.</summary>
    static Dictionary<int, Cell> PlaceAndWin(Engine.Adventure g, ulong seed, int side, int moved)
    {
        var state = g.CreatePendingBattle(seed);
        state.AiControlled[1 - side] = true;
        var b = new H5.Combat.Battle(g.Core, state);
        b.Begin();
        var u = state.Units.First(x => x.Side == side && x.ArmyStackId == moved);
        var (minX, maxX) = b.DeployZone(side);
        var taken = state.Units.Where(x => x.Alive).SelectMany(x => x.Cells()).Concat(state.Obstacles).ToHashSet();
        Cell to = default; bool found = false;
        for (int y = state.Height - 1; y >= 0 && !found; y--)
            for (int x = minX; x <= maxX && !found; x++)
                if (!taken.Contains(new Cell(x, y))) { to = new Cell(x, y); found = true; }
        Assert.True(found);
        Assert.True(b.Apply(new DeployCmd(u.Id, to) { Side = side }).Ok);
        Assert.True(b.Apply(new EndTacticsCmd { Side = 0 }).Ok);
        Assert.True(b.Apply(new EndTacticsCmd { Side = 1 }).Ok);
        var cells = Cells(state, side);
        Assert.Equal(to, cells[moved]);
        var outcomes = new[] { TacticsArrangement.Outcome(state, 0), TacticsArrangement.Outcome(state, 1) };
        Assert.True(outcomes[side].Saved);
        // The defender's stacks all die.
        outcomes[1] = new ArmyOutcome { Stacks = outcomes[1].Stacks.Select(x => x with { Count = 0 }).ToList(), Saved = outcomes[1].Saved, Field = outcomes[1].Field, Wide = outcomes[1].Wide };
        var r = g.Apply(new ResolveBattleCmd(0, TacticsArrangement.Survivors(state, 0), new()) { Player = g.Current.Index, AttackerOutcome = outcomes[0], DefenderOutcome = outcomes[1] });
        Assert.True(r.Ok, r.Error);
        return cells;
    }

    [Fact]
    public void TheArrangementIsSavedAtTheEndOfTacticsAndComesBackInTheNextBattle()
    {
        var (g, mine, other) = Setup();
        Pend(g, mine, other);
        var auto = Cells(g.CreatePendingBattle(5), 0);
        var placed = PlaceAndWin(g, 5, 0, mine.Army[2]!.Id);
        Assert.NotEqual(auto[mine.Army[2]!.Id], placed[mine.Army[2]!.Id]);
        var bucket = Assert.Single(mine.Placements);
        Assert.False(bucket.Town);
        Assert.Equal(mine.Army.Live().Select(s => (s.Id, s.Creature)).Order(), bucket.Stacks.Select(e => (e.StackId, e.Creature)).Order());
        Assert.Empty(other.Placements);   // a computer's army: nothing kept (and its stacks are gone)

        Pend(g, mine, other);
        Assert.Equal(placed, Cells(g.CreatePendingBattle(5), 0));
        // A simulated combat (quick combat) does not look at it.
        var autoNow = Cells(g.CreatePendingBattle(5, simulated: true), 0);
        Assert.NotEqual(placed[mine.Army[2]!.Id], autoNow[mine.Army[2]!.Id]);
        // Nor does a computer's army (004db990: the army's player).
        g.Player(mine.Owner)!.Human = false;
        Assert.NotEqual(placed[mine.Army[2]!.Id], Cells(g.CreatePendingBattle(5), 0)[mine.Army[2]!.Id]);
    }

    // 0045a650: the entry of the same stack object, whose creature is the stored one or an upgrade of the stored base creature.
    [Fact]
    public void AnUpgradedStackKeepsItsPlaceAndANewStackOfTheSameCreatureDoesNot()
    {
        var (g, mine, other) = Setup();
        Pend(g, mine, other);
        int archers = mine.Army[2]!.Id;
        var placed = PlaceAndWin(g, 5, 0, archers);
        var def = f.Core.Creatures["CREATURE_ARCHER"];
        mine.Army[2]!.Creature = def.Upgrades[0];
        Pend(g, mine, other);
        Assert.Equal(placed[archers], Cells(g.CreatePendingBattle(5), 0)[archers]);
        var bucket = mine.Placements[0];
        Assert.NotNull(TacticsArrangement.Match(f.Core, bucket, archers, def.Upgrades[0]));
        Assert.Null(TacticsArrangement.Match(f.Core, bucket, archers, "CREATURE_PEASANT"));
        // The same creatures as another stack object (dismissed and hired again) are a stranger to the arrangement.
        Assert.Null(TacticsArrangement.Match(f.Core, bucket, ++g.S.NextStackId, "CREATURE_ARCHER"));
        Assert.Null(TacticsArrangement.Match(f.Core, bucket, 0, "CREATURE_ARCHER"));
    }

    // 0045be30 / 0045a9d0: the army that is not combat vf 0x84(1) is mirrored, x' = size − x − 2 + W.
    [Fact]
    public void TheArrangementIsMirroredOnTheOtherSideOfTheField()
    {
        var (g, mine, other) = Setup();
        Pend(g, mine, other);
        var placed = PlaceAndWin(g, 5, 0, mine.Army[2]!.Id);
        Pend(g, other, mine);
        var state = g.CreatePendingBattle(5);
        var cells = Cells(state, 1);
        Assert.Equal(placed.Count, cells.Count);
        foreach (var (id, at) in placed)
        {
            int size = state.Units.First(u => u.ArmyStackId == id).Size;
            Assert.Equal(new Cell(state.Width - size - at.X, at.Y), cells[id]);
        }
    }

    [Fact]
    public void TheRecordCellIsTheExeCellOfTheHighestCornerMirroredForTheSecondArmy()
    {
        var s = new BattleState();
        Assert.Equal((2, 1), TacticsArrangement.Record(s, 0, new Cell(0, 0), 1));
        Assert.Equal((3, 2), TacticsArrangement.Record(s, 0, new Cell(0, 0), 2));
        // The rightmost column of the second army is the first army's leftmost one.
        Assert.Equal((2, 1), TacticsArrangement.Record(s, 1, new Cell(s.Width - 1, 0), 1));
        Assert.Equal((3, 2), TacticsArrangement.Record(s, 1, new Cell(s.Width - 2, 0), 2));
        foreach (int side in new[] { 0, 1 })
            foreach (int size in new[] { 1, 2 })
            {
                var (x, y) = TacticsArrangement.Record(s, side, new Cell(4, 6), size);
                Assert.Equal(new Cell(4, 6), TacticsArrangement.CellOf(s, side, x, y, size));
            }
    }
}
