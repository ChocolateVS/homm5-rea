using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>War machine behaviour confirmed against H5_Game.exe (see docs/rules/AUDIT_COMBAT.md).</summary>
[Collection("game")]
public class WarMachineAuditTests(GameDataFixture f)
{
    // Preset 0 (Ving) brings a Ballista.
    (Battle b, Unit ballista, Unit target) BallistaBattle(params string[] perks)
    {
        var s = BattleSetup.CreateDuel(f.Db, 0, 3, 5, skipTactics: true, arena: "Grass_Big_01");
        var h = s.Heroes[0];
        h.Perks.RemoveAll(p => p is Sk.Ballista or Sk.TripleBallista);
        h.Artifacts.Remove("ARTIFACT_RING_OF_MACHINE_AFFINITY");
        foreach (var p in perks)
            if (p.StartsWith("ARTIFACT_")) h.Artifacts.Add(p); else h.Perks.Add(p);
        var b = new Battle(f.Db, s);
        b.Begin();
        var ballista = s.Units.Single(u => u.Side == 0 && u.CreatureId == "WAR_MACHINE_BALLISTA");
        // A huge enemy stack so no shot kills it.
        var target = BattleSetup.AddCreature(f.Db, s, 1, "CREATURE_PEASANT", 5000, new Cell(9, 5), summoned: false);
        s.Active = ballista.Id;
        return (b, ballista, target);
    }

    static int ShotsAt(IEnumerable<BattleEvent> ev, int attacker, int target) =>
        ev.OfType<AttackStarted>().Count(a => a.Attacker == attacker && a.Target == target && a.Kind == AttackKind.Ranged);

    // exe FUN_00a75bf0 (vtable slot 0x1c0) + FUN_00a65260 strike loop: one action = all shots at one target.
    [Theory]
    [InlineData(new string[0], 1)]
    [InlineData(new[] { Sk.Ballista }, 2)]
    [InlineData(new[] { Sk.Ballista, Sk.TripleBallista }, 3)]
    [InlineData(new[] { Sk.Ballista, Sk.TripleBallista, "ARTIFACT_RING_OF_MACHINE_AFFINITY" }, 4)]
    public void BallistaShotsPerAction(string[] perks, int expected)
    {
        var (b, ballista, _) = BallistaBattle(perks);
        Assert.Equal(expected, b.WarMachineShotsPerAction(ballista));
    }

    [Fact]
    public void TripleBallistaFiresThreeShotsInOneActionThenEndsItsTurn()
    {
        var (b, ballista, target) = BallistaBattle(Sk.Ballista, Sk.TripleBallista);
        var r = b.Apply(new ShootCmd(ballista.Id, target.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(3, ShotsAt(r.Events, ballista.Id, target.Id));
        // The user's report: the player must NOT get the ballista again for more shots.
        Assert.NotEqual(ballista.Id, b.State.Active);
    }

    /// <summary>
    /// The fight's strike loop (00a65260 → 00a64e90 → 00a64830) never tests the shots left, and the Ballista's own
    /// spending (vf 0x214 = 00a759b0) is −1 without a floor: on its last shot a Triple Ballista still fires all three
    /// strikes and ends at −2. Its CanShoot (vf 0x1e0 = 00a75a60: record type 1 and shots &lt; 1 → no) then refuses.
    /// Ours stopped at 0 after the first strike.
    /// </summary>
    [Fact]
    public void BallistaFiresEveryStrikeOnItsLastShotAndGoesBelowZero()
    {
        var (b, ballista, target) = BallistaBattle(Sk.Ballista, Sk.TripleBallista);
        b.State.Units.RemoveAll(u => u.CreatureId == "WAR_MACHINE_AMMO_CART");   // beside a cart nothing is spent
        b.State.Heroes[0].Artifacts.Remove(Battle.TreebornQuiver);   // nor under the Quiver
        ballista.Shots = 1;
        Assert.True(b.CanShoot(ballista));
        var r = b.Apply(new ShootCmd(ballista.Id, target.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(3, ShotsAt(r.Events, ballista.Id, target.Id));
        Assert.Equal(-2, ballista.Shots);
        Assert.False(b.CanShoot(ballista));
    }

    // exe 00a63020 (00a635ba..00a635d8, 00a637c7): a Ballista's prediction is every shot's damage summed, kills from
    // that sum, shown as one plain attack (attacks_count 1, never "x N").
    [Fact]
    public void TripleBallistaPredictionSumsAllShotsAsOneAttack()
    {
        var (one, b1, t1) = BallistaBattle();
        var (three, b3, t3) = BallistaBattle(Sk.Ballista, Sk.TripleBallista);
        var p1 = one.PredictAttack(b1.Id, t1.Id, null, ranged: true)!;
        var p3 = three.PredictAttack(b3.Id, t3.Id, null, ranged: true)!;
        Assert.Equal(1, p3.Strikes);
        Assert.Equal(3 * p1.MinDamage, p3.MinDamage);
        Assert.Equal(3 * p1.MaxDamage, p3.MaxDamage);
        Assert.Equal(Battle.KillsFor(p3.MinDamage, t3), p3.MinKills);
        Assert.Equal(Battle.KillsFor(p3.MaxDamage, t3), p3.MaxKills);
    }

    // exe 00a63020 tail (00a6361e..00a636a6) → 0085fc80 / 0085f0f0: a Bombardier's Ballista adds its Fireball to the
    // prediction — the damage and kills of every stack in the area (the target, its neighbours, the shooter's own),
    // once, to both figures; the kills stay capped by the target's count.
    [Fact]
    public void BombardierBallistaPredictionAddsTheFireballArea()
    {
        (AttackPrediction p, Battle b, Unit ballista, Unit target) Predict(bool bombardier, bool neighbours)
        {
            var (b, ballista, target) = BallistaBattle(Sk.Ballista);
            var h = b.State.Heroes[0];
            h.Specialization = bombardier ? "HERO_SPEC_BOMBARDIER" : "";
            h.Level = 30;
            if (neighbours)
            {
                BattleSetup.AddCreature(f.Db, b.State, 1, "CREATURE_FOOTMAN", 40, new Cell(9, 6), summoned: false);
                BattleSetup.AddCreature(f.Db, b.State, 0, "CREATURE_FOOTMAN", 40, new Cell(8, 5), summoned: false);
            }
            b.State.Active = ballista.Id;
            return (b.PredictAttack(ballista.Id, target.Id, null, ranged: true)!, b, ballista, target);
        }
        var plain = Predict(false, true).p;
        var (alone, ba, ballistaA, targetA) = Predict(true, false);
        var (crowd, bc, ballistaC, targetC) = Predict(true, true);
        var (onlyTarget, _) = ba.PredictedBombardierFireball(ballistaA, targetA);
        var (area, areaKills) = bc.PredictedBombardierFireball(ballistaC, targetC);
        Assert.True(onlyTarget > 0);
        Assert.True(area > onlyTarget);   // both neighbours, the shooter's own stack too
        Assert.Equal(plain.MinDamage + onlyTarget, alone.MinDamage);
        Assert.Equal(plain.MaxDamage + onlyTarget, alone.MaxDamage);
        Assert.Equal(plain.MinDamage + area, crowd.MinDamage);
        Assert.Equal(plain.MaxDamage + area, crowd.MaxDamage);
        Assert.Equal(Math.Min(targetC.Count, plain.MinKills + areaKills), crowd.MinKills);
        Assert.Equal(1, crowd.Strikes);
        var rng = bc.State.Rng;
        var before = (rng.S0, rng.S1, rng.S2, rng.S3);
        bc.PredictAttack(ballistaC.Id, targetC.Id, null, ranged: true);
        Assert.Equal(before, (rng.S0, rng.S1, rng.S2, rng.S3));
    }

    [Fact]
    public void BallistaStopsShootingWhenTheTargetDies()
    {
        var (b, ballista, _) = BallistaBattle(Sk.Ballista, Sk.TripleBallista);
        var weak = BattleSetup.AddCreature(f.Db, b.State, 1, "CREATURE_PEASANT", 1, new Cell(9, 2), summoned: false);
        b.State.Active = ballista.Id;
        var r = b.Apply(new ShootCmd(ballista.Id, weak.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(1, ShotsAt(r.Events, ballista.Id, weak.Id));   // loop breaks on a dead target, no retargeting
        Assert.Equal(0, r.Events.OfType<AttackStarted>().Count(a => a.Attacker == ballista.Id && a.Target != weak.Id));
    }

    // exe FUN_00977190: 10/20/50/100 by mastery, Empiric +5/level, ×2 with Ring of Machine Affinity.
    [Fact]
    public void RingOfMachineAffinityDoublesFirstAidAndAddsAmmoCartAttack()
    {
        var s = BattleSetup.CreateDuel(f.Db, 0, 3, 5, skipTactics: true, arena: "Grass_Big_01");
        var b = new Battle(f.Db, s);
        var h = s.Heroes[0];
        var archer = s.Units.First(u => u.Side == 0 && u.MaxShots > 0 && !u.IsWarMachine);
        BattleSetup.AddWarMachine(f.Db, s, 0, "WAR_MACHINE_AMMO_CART");
        h.Artifacts.Remove("ARTIFACT_RING_OF_MACHINE_AFFINITY");
        int plain = b.AttackOf(archer);
        h.Artifacts.Add("ARTIFACT_RING_OF_MACHINE_AFFINITY");
        Assert.Equal(plain + 4, b.AttackOf(archer));   // FUN_008a4800: +4 per cart with the ring
    }
}
