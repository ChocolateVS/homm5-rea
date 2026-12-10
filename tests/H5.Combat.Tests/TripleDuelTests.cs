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
