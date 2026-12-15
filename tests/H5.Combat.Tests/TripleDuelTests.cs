using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>
/// Triple duel (docs/rules/AUDIT_FRONTEND.md "Triple duel"): each side has three duel armies (exe CDuelArmyStorage), one on
/// the field; switches are chosen (CSetCurDuelArmy 00a77300) and accepted (CAcceptCurDuelArmy 00a774d0), a defeated army
/// is replaced by the next living one (00af23f0), and a side loses only when no army is left (army vf 0xe8 = 004d8b00).
/// </summary>
[Collection("game")]
public class TripleDuelTests(GameDataFixture f)
{
    BattleState NewState(ulong seed = 7)
    {
        HeroInstance H(int i) => f.Db.DuelPresets[i % f.Db.DuelPresets.Count].Hero;
        return TripleDuelSetup.Create(f.Db, new[] { H(0), H(1), H(2) }, new[] { H(3), H(4), H(5) }, seed);
    }

    /// <summary>One pass for the side to act: Wait, else Defend (a hero or war machine may refuse one).</summary>
    static void Pass(Battle b)
    {
        int side = b.SideToAct!.Value;
        var la = b.GetLegalActions()!;
        var w = b.Apply(new WaitCmd(la.Actor) { Side = side });
        if (w.Ok) return;
        var d = b.Apply(new DefendCmd(la.Actor) { Side = side });
        Assert.True(d.Ok, $"{w.Error} / {d.Error} (actor {la.Actor}, side {side}, phase {b.State.Phase})");
    }

    /// <summary>A started triple duel at the first turn of a side-0 actor (both sides placed by the engine).</summary>
    Battle StartedOnSide0Turn(ulong seed = 7)
    {
        var b = new Battle(f.Db, NewState(seed));
        b.Begin();
        b.Apply(new EndTacticsCmd { Side = 0 });
        b.Apply(new EndTacticsCmd { Side = 1 });
        for (int i = 0; i < 200 && b.SideToAct != 0; i++) Pass(b);
        Assert.Equal(0, b.SideToAct);
        return b;
    }

    [Fact]
    public void SetupKeepsArmiesOneAndTwoStoredAndUnplaced()
    {
        var s = NewState();
        Assert.NotNull(s.Triple);
        for (int side = 0; side < 2; side++)
        {
            var t = s.Triple![side];
            Assert.Equal(3, t.Armies.Count);
            Assert.Equal(0, t.Current);
            Assert.True(t.Armies[0].Placed);
            Assert.Null(t.Armies[0].Hero);
            for (int i = 1; i < 3; i++)
            {
                Assert.False(t.Armies[i].Placed);
                Assert.True(t.Armies[i].Hero!.Present);
                Assert.NotEmpty(t.Armies[i].Units);
                Assert.All(t.Armies[i].Units, u => Assert.DoesNotContain(u, s.Units));
            }
        }
        var ids = s.Units.Select(u => u.Id).Concat(s.Triple!.SelectMany(t => t.Armies.SelectMany(a => a.Units)).Select(u => u.Id)).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void ChosenSwitchWithdrawsTheArmyAndPlacesTheNewOne()
    {
        var b = StartedOnSide0Turn();
        var s = b.State;
        var oldHero = s.Heroes[0].HeroId;
        var oldUnits = s.Units.Where(u => u.Side == 0 && u.Alive && u.Kind == UnitKind.Creature).Select(u => u.Id).ToList();
        Assert.True(b.CanSwitchDuelArmy(0));
        Assert.False(b.CanSwitchDuelArmy(1));   // not side 1's turn
        Assert.False(b.Apply(new SetDuelArmyCmd(1) { Side = 1 }).Ok);

        var r = b.Apply(new SetDuelArmyCmd(1) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        var t = s.Triple![0];
        Assert.Equal(1, t.Current);
        Assert.True(t.Pending);
        Assert.True(t.Switched);
        Assert.NotEqual(oldHero, s.Heroes[0].HeroId);
        Assert.All(oldUnits, id => Assert.Null(s.Unit(id)));
        Assert.Equal(oldUnits, t.Armies[0].Units.Where(u => u.Kind == UnitKind.Creature).Select(u => u.Id).ToList());
        Assert.Equal(oldHero, t.Armies[0].Hero!.HeroId);
        // A never-placed army is placed by its side like the tactics phase (army vf 0xd4).
        Assert.Equal(BattlePhase.Tactics, s.Phase);
        Assert.False(s.TacticsDone[0]);
        Assert.True(s.TacticsDone[1]);
        Assert.Contains(r.Events, e => e is DuelArmyChanged { Side: 0, Index: 1 });
        var (min, max) = b.DeployZone(0);
        Assert.All(s.Units.Where(u => u.Side == 0 && u.Alive && !u.IsWarMachine), u => Assert.InRange(u.Pos.X, min, max));

        Assert.True(b.Apply(new AcceptDuelArmyCmd { Side = 0 }).Ok);
        Assert.False(t.Pending);
        Assert.True(t.Accepted);
        Assert.True(b.Apply(new EndTacticsCmd { Side = 0 }).Ok);
        Assert.NotEqual(BattlePhase.Tactics, s.Phase);
        Assert.False(t.Accepted);
        Assert.True(t.Armies[1].Placed);
        Assert.All(s.Units.Where(u => u.Side == 0 && u.Kind == UnitKind.Creature && u.Alive), u => Assert.InRange(u.Atb, 0, 1.0001));
    }

    /// <summary>The stored armies were built with the battle: their heroes carry the constructor's ATB roll
    /// (00bc2010 over 00a73e70: [0, 0.25) + Quickness of Mind, Offender 0.9999) until they take the field.</summary>
    [Fact]
    public void StoredHeroesCarryTheirConstructorAtb()
    {
        var b = StartedOnSide0Turn();
        var stored = b.State.Triple!.SelectMany(t => t.Armies.Skip(1)).Select(a => a.Hero!).ToList();
        Assert.Equal(4, stored.Count);
        Assert.All(stored, h => Assert.InRange(h.Atb, double.Epsilon, 1.25));
        Assert.True(stored.Select(h => h.Atb).Distinct().Count() > 1);
        var atb = b.State.Triple![0].Armies[1].Hero!.Atb;
        Assert.True(b.Apply(new SetDuelArmyCmd(1) { Side = 0 }).Ok);
        Assert.Equal(atb, b.State.Heroes[0].Atb);
    }

    /// <summary>The accept of an army that is not placing (00a774d0 → army vf 0xcc = 004da420): its units enter their
    /// cells as if from outside (FUN_00a5a480 from (−1, −1)) — a hostile mine under one goes off; no ATB is written.</summary>
    [Fact]
    public void AReturningArmyEntersItsCellsOnTheAccept()
    {
        var b = StartedOnSide0Turn();
        var s = b.State;
        var before = s.Units.Where(u => u.Side == 0 && u.Kind == UnitKind.Creature && u.Alive).ToDictionary(u => u.Id, u => (u.Pos, u.Atb));
        // Choosing the current army again takes it off the field and brings it back (CSetCurDuelArmy 00a77300).
        Assert.True(b.Apply(new SetDuelArmyCmd(0) { Side = 0 }).Ok);
        Assert.Equal(BattlePhase.Combat, s.Phase);
        Assert.True(s.Triple![0].Pending);
        var victim = s.Units.First(u => u.Side == 0 && u.Kind == UnitKind.Creature && u.Alive);
        Assert.Equal(before[victim.Id].Pos, victim.Pos);
        var mine = new FieldObject { Id = s.NextFieldId++, Kind = "MINE", Side = 1, Cells = new List<Cell> { victim.Pos }, Damage = 1 };
        s.Fields.Add(mine);
        Assert.Contains(mine, s.Fields);   // nothing happens before the accept
        var r = b.Apply(new AcceptDuelArmyCmd { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.DoesNotContain(mine, s.Fields);
        Assert.Contains(r.Events, e => e is FieldChanged { FieldId: var id, Removed: true } && id == mine.Id);
        Assert.All(s.Units.Where(u => before.ContainsKey(u.Id)), u => Assert.Equal(before[u.Id].Atb, u.Atb));
    }

    /// <summary>The capture 00863640: a copy-flagged stack (unit vf 0x58) stays on the field when its army leaves, unless
    /// it was gated in and has arrived (creature vf 0x70 = 008ae0a0, the flag the end of effect 0x9f sets in 00a72650).</summary>
    [Fact]
    public void SummonsStayOnTheFieldButArrivedGatedStacksLeaveWithTheArmy()
    {
        var b = StartedOnSide0Turn();
        var s = b.State;
        var own = s.Units.First(u => u.Side == 0 && u.Kind == UnitKind.Creature && u.Alive);
        Cell Free(int skip) => Enumerable.Range(0, s.Width * s.Height).Select(i => new Cell(i % s.Width, i / s.Width))
            .Where(c => b.Fits(new Unit { Id = -1, Size = 1 }, c)).Skip(skip).First();
        var summon = BattleSetup.AddCreature(f.Db, s, 0, own.CreatureId, 3, Free(0), summoned: true);
        summon.Size = 1;
        var gated = BattleSetup.AddCreature(f.Db, s, 0, own.CreatureId, 3, Free(1), summoned: true);
        gated.Size = 1;
        gated.AbilityUses[Ab.Gating] = 1;
        var gating = BattleSetup.AddCreature(f.Db, s, 0, own.CreatureId, 3, Free(2), summoned: true);
        gating.Size = 1;
        gating.AbilityUses[Ab.Gating] = 1;
        gating.Effects.Add(new Effect { Id = Battle.GatedEffect, Positive = true, Dispellable = false });
        Assert.True(summon.CopyFlag && gated.CopyFlag);
        Assert.False(Battle.CapturableUnit(summon));
        Assert.True(Battle.CapturableUnit(gated));
        Assert.False(Battle.CapturableUnit(gating));
        Assert.True(Battle.CapturableUnit(own));
        Assert.True(b.Apply(new SetDuelArmyCmd(1) { Side = 0 }).Ok);
        Assert.Contains(summon, s.Units);
        Assert.Contains(gating, s.Units);
        Assert.DoesNotContain(gated, s.Units);
        Assert.DoesNotContain(own, s.Units);
        Assert.Contains(gated, s.Triple![0].Armies[0].Units);
        Assert.DoesNotContain(summon, s.Triple![0].Armies[0].Units);
    }

    /// <summary>FUN_00b5f9f0: ring r holds, for k = 0..r, (x − r, y − r + k), (x − r + k, y + r), (x + r, y + r − k),
    /// (x + r − k, y − r); the off-grid ones are dropped, then the blocked ones, and one of the rest is drawn.</summary>
    [Fact]
    public void AReturningUnitTakesACellOfTheNearestRingWithAFreeCell()
    {
        var b = StartedOnSide0Turn();
        var s = b.State;
        s.Units.RemoveAll(u => u.Kind != UnitKind.Creature || u.Side == 1);
        var u = s.Units.First(x => x.Side == 0 && x.Alive);
        s.Units.RemoveAll(x => x != u);
        s.Fields.Clear();
        u.Size = 1;
        var at = new Cell(5, 5);
        u.Pos = new Cell(0, 0);
        var blocker = f.Db.Creatures.Values.First(c => c.CombatSize == 1).Id;
        void Block(Cell c) { var o = BattleSetup.AddCreature(f.Db, s, 1, blocker, 1, c, summoned: false); o.Size = 1; }
        Block(at);
        // Radius 1 is the whole ring: with seven cells taken the eighth is the answer.
        var ring1 = Cell.Neighbours8.Select(d => at + d).ToList();
        foreach (var c in ring1.Where(c => c != new Cell(6, 4))) Block(c);
        Assert.Equal(new Cell(6, 4), b.ReturnCell(u, at));
        Block(new Cell(6, 4));
        // Radius 2 holds 12 of the 16 cells: the four runs of three.
        var ring2 = new[] { (3, 3), (3, 4), (3, 5), (3, 7), (4, 7), (5, 7), (7, 7), (7, 6), (7, 5), (7, 3), (6, 3), (5, 3) }
            .Select(p => new Cell(p.Item1, p.Item2)).ToHashSet();
        var seen = new HashSet<Cell>();
        for (int i = 0; i < 400; i++) seen.Add(b.ReturnCell(u, at)!.Value);
        Assert.Subset(ring2, seen);
        Assert.Equal(ring2.Count, seen.Count);
        // The four cells the runs skip are never taken, even as the only free ones of the square ring.
        foreach (var c in ring2) Block(c);
        var r3 = b.ReturnCell(u, at)!.Value;
        Assert.Equal(3, r3.Chebyshev(at));
        // A corner: off-grid candidates are dropped first.
        s.Units.RemoveAll(x => x != u);
        Block(new Cell(0, 0));
        u.Pos = new Cell(9, 9);
        var corner = new HashSet<Cell>();
        for (int i = 0; i < 100; i++) corner.Add(b.ReturnCell(u, new Cell(0, 0))!.Value);
        Assert.Equal(new HashSet<Cell> { new(0, 1), new(1, 1), new(1, 0) }, corner);
    }

    [Fact]
    public void ASwitchByChoiceWaitsForTheOpponentsSwitch()
    {
        var b = StartedOnSide0Turn();
        Assert.True(b.Apply(new SetDuelArmyCmd(1) { Side = 0 }).Ok);
        Assert.True(b.Apply(new AcceptDuelArmyCmd { Side = 0 }).Ok);
        Assert.True(b.Apply(new EndTacticsCmd { Side = 0 }).Ok);
        for (int i = 0; i < 200 && b.SideToAct != 0; i++) Pass(b);
        Assert.Equal(0, b.SideToAct);
        Assert.False(b.CanSwitchDuelArmy(0));   // +0x1c still set
        // The opponent switches and accepts: our flag clears.
        for (int i = 0; i < 200 && b.SideToAct != 1; i++) Pass(b);
        Assert.Equal(1, b.SideToAct);
        Assert.True(b.Apply(new SetDuelArmyCmd(2) { Side = 1 }).Ok);
        Assert.True(b.Apply(new AcceptDuelArmyCmd { Side = 1 }).Ok);
        Assert.False(b.State.Triple![0].Switched);
        Assert.True(b.State.Triple![1].Switched);
    }

    [Fact]
    public void ADefeatedArmyIsReplacedAndTheSideLosesOnlyWithoutArmies()
    {
        var b = StartedOnSide0Turn();
        var s = b.State;
        s.AiControlled[1] = true;   // the replacement is accepted at once
        foreach (var u in s.Units.Where(u => u.Side == 1 && u.Kind == UnitKind.Creature)) u.Count = 0;
        Pass(b);
        Assert.NotEqual(BattlePhase.Finished, s.Phase);
        Assert.Equal(1, s.Triple![1].Current);
        Assert.False(s.Triple[1].Switched);   // a forced switch is not a switch by choice
        Assert.Equal(BattlePhase.Tactics, s.Phase);
        Assert.True(b.Apply(new EndTacticsCmd { Side = 1 }).Ok);

        // Every army of side 1 beaten: side 0 wins.
        for (int i = 0; i < 200 && b.SideToAct != 0; i++) Pass(b);
        Assert.Equal(0, b.SideToAct);
        foreach (var u in s.Units.Where(u => u.Side == 1 && u.Kind == UnitKind.Creature)) u.Count = 0;
        foreach (var a in s.Triple[1].Armies) { a.Placed = true; foreach (var u in a.Units) u.Count = 0; }
        for (int i = 0; i < 50 && s.Phase != BattlePhase.Finished && b.SideToAct != null; i++) Pass(b);
        Assert.Equal(BattlePhase.Finished, s.Phase);
        Assert.Equal(0, s.Winner);
    }

    [Fact]
    public void AiTripleDuelRunsToTheEndDeterministically()
    {
        string Run()
        {
            var b = new Battle(f.Db, NewState(11));
            b.State.AiControlled = new[] { true, true };
            BattleRunner.RunToEnd(b, new GreedyBattleAI { MaxCandidates = 4 }, new GreedyBattleAI { MaxCandidates = 4 }, maxCommands: 2000);
            Assert.Equal(BattlePhase.Finished, b.State.Phase);
            Assert.NotNull(b.State.Winner);
            int loser = 1 - b.State.Winner!.Value;
            Assert.All(Enumerable.Range(0, 3), i => Assert.False(b.DuelArmyAlive(loser, i)));
            return b.State.ComputeHash();
        }
        Assert.Equal(Run(), Run());
    }

    [Fact]
    public void TripleStateCopiesAndSerialises()
    {
        var b = StartedOnSide0Turn();
        b.Apply(new SetDuelArmyCmd(2) { Side = 0 });
        var s = b.State;
        Assert.Equal(s.Serialize(), BattleState.Deserialize(s.Serialize()).Serialize());
        var c = s.Clone();
        Assert.Equal(s.Serialize(), c.Serialize());
        Assert.NotSame(s.Triple![0].Armies[0].Units[0], c.Triple![0].Armies[0].Units[0]);
        foreach (BattleCommand cmd in new BattleCommand[] { new SetDuelArmyCmd(2) { Side = 1 }, new AcceptDuelArmyCmd { Side = 0 } })
            Assert.Equal(cmd, MessageJson.DeserializeCommand(MessageJson.Serialize(cmd)));
    }
}
