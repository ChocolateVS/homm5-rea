using H5.Combat.AI;
using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>
/// A computer side's war machines are played by its combat AI (FUN_0053f400 → FUN_0054b650; generator FUN_008d6940's
/// war-machine branch). Ledger: docs/rules/AUDIT_AI.md, "War machines of a computer side".
/// </summary>
[Collection("game")]
public class AiWarMachineTests(GameDataFixture f)
{
    // Preset 0 (Ving) brings a Ballista; the enemy preset 3 has its own machines.
    (Battle b, BattleState s, Unit ballista) Duel(bool computer, bool perk = false)
    {
        var s = BattleSetup.CreateDuel(f.Db, 0, 3, 5, skipTactics: true, arena: "Grass_Big_01");
        s.Heroes[0].Perks.RemoveAll(p => p is Sk.Ballista or Sk.TripleBallista);
        if (perk) s.Heroes[0].Perks.Add(Sk.Ballista);
        s.AiControlled = new[] { computer, computer };
        var b = new Battle(f.Db, s);
        b.Begin();
        return (b, s, s.Units.Single(u => u.Side == 0 && u.CreatureId == "WAR_MACHINE_BALLISTA"));
    }

    [Fact]
    public void AComputerSidesBallistaWaitsForItsAi()   // FUN_0053f400: every unit of a computer army goes to its CCombatAI
    {
        foreach (bool computer in new[] { true, false })
        {
            var (b, s, ballista) = Duel(computer);
            var ai = new OriginalBattleAI();
            bool decided = false;
            for (int i = 0; i < 60 && s.Phase != BattlePhase.Finished && !decided; i++)
            {
                var la = b.GetLegalActions();
                int side = b.SideToAct ?? 0;
                if (la != null && la.Actor == ballista.Id)
                {
                    decided = true;
                    var cmd = ai.Decide(b, side);
                    var shot = Assert.IsType<ShootCmd>(cmd);
                    Assert.Equal(1, s.Unit(shot.TargetId)!.Side);
                    Assert.Contains(ai.LastCandidates, c => c.Label.StartsWith("shoot->"));
                    Assert.All(ai.LastCandidates, c => Assert.IsType<ShootCmd>(c.Command));
                    break;
                }
                var r = b.Apply(ai.Decide(b, side));
                Assert.True(r.Ok, r.Error);
            }
            // Without the perk, a human side's Ballista plays itself inside the combat (FUN_00af2c60 → FUN_00bbcb40).
            Assert.Equal(computer, decided);
        }
    }

    [Fact]
    public void AComputerSidesAutomaticBallistaThinksWithoutTheFleeDecision()   // 00af2c60 → 00bbcb40: no CCombatAI vf 0 (00c97930)
    {
        foreach (bool perk in new[] { false, true })
        {
            var (b, s, ballista) = Duel(computer: true, perk);
            s.AiRetreat[0] = new AiRetreatInfo { ArtifactValue = 20000, Experience = 60000, HireCost = 0 };
            s.Heroes[0].Resources = null;
            var ai = new OriginalBattleAI { GameDifficulty = 3 };
            for (int i = 0; i < 60 && s.Phase == BattlePhase.Combat; i++)
            {
                var la = b.GetLegalActions();
                int side = b.SideToAct ?? 0;
                if (la != null && la.Actor == ballista.Id)
                {
                    foreach (var u in s.Living.Where(u => u.Side == 0 && !u.IsWarMachine && !u.IsObject)) u.Count = 1;   // hopeless
                    Assert.NotNull(ai.RetreatDecision(b, 0));
                    var cmd = ai.Decide(b, side);
                    // Without its perk the Ballista plays itself: the think runs without the flee decision; with the perk it
                    // is the army's CCombatAI's unit and the flee decision comes first.
                    Assert.Equal(perk, cmd is SurrenderCmd);
                    goto next;
                }
                Assert.True(b.Apply(new OriginalBattleAI { Retreats = false }.Decide(b, side)).Ok);
            }
            Assert.Fail("the Ballista never acted");
            next:;
        }
    }

    [Fact]
    public void AHumanSidesBallistaGoesToTheAiInAutoCombat()   // FUN_0053f400 with FUN_0053ee80 (screen byte set by FUN_0054b930)
    {
        foreach (bool off in new[] { false, true })
        {
            var (b, s, ballista) = Duel(computer: false, perk: true);
            Assert.True(b.Apply(new AutoCombatCmd(true) { Side = 0 }).Ok);
            var ai = new OriginalBattleAI();
            bool waited = false;
            for (int i = 0; i < 60 && s.Phase != BattlePhase.Finished; i++)
            {
                var la = b.GetLegalActions();
                int side = b.SideToAct ?? 0;
                if (la != null && la.Actor == ballista.Id)
                {
                    waited = true;
                    if (off)
                    {
                        // Auto combat off while it waits: with its perk the Ballista now waits for the player.
                        Assert.True(b.Apply(new AutoCombatCmd(false) { Side = 0 }).Ok);
                        Assert.Equal(ballista.Id, b.GetLegalActions()?.Actor);
                    }
                    else Assert.IsType<ShootCmd>(ai.Decide(b, side));
                    break;
                }
                var r = b.Apply(ai.Decide(b, side));
                Assert.True(r.Ok, r.Error);
            }
            Assert.True(waited);
        }
    }

    /// <summary>Plays the battle with the AI for every decision; returns every event and whether the unit ever waited.</summary>
    static (List<BattleEvent> Events, bool Waited) PlayOut(Battle b, BattleState s, int unitId, int steps = 80)
    {
        var ai = new OriginalBattleAI();
        var events = new List<BattleEvent>();
        bool waited = false;
        for (int i = 0; i < steps && s.Phase != BattlePhase.Finished; i++)
        {
            if (b.GetLegalActions()?.Actor == unitId) waited = true;
            var r = b.Apply(ai.Decide(b, b.SideToAct ?? 0));
            Assert.True(r.Ok, r.Error);
            events.AddRange(r.Events);
        }
        return (events, waited);
    }

    [Fact]
    public void AHumanSidesBallistaWithoutItsPerkShootsByItself()   // FUN_00a75f10 (vf 0xd8) → FUN_00af2c60 → FUN_00bbcb40
    {
        var (b, s, ballista) = Duel(computer: false);
        Assert.True(b.MachineIsAutomatic(ballista));
        var (events, waited) = PlayOut(b, s, ballista.Id);
        Assert.False(waited);
        Assert.Contains(events, e => e is AttackStarted a && a.Attacker == ballista.Id);
        var (b2, _, withPerk) = Duel(computer: false, perk: true);
        Assert.False(b2.MachineIsAutomatic(withPerk));
    }

    [Fact]
    public void AMachineWithoutAHeroAndTheAmmoCartPlayThemselves()   // FUN_00a75f10: no hero → 1; machine type 4 → 1
    {
        var (b, s, ballista) = Duel(computer: false, perk: true);
        var cart = s.Units.FirstOrDefault(u => u.Side == 0 && u.CreatureId == "WAR_MACHINE_AMMO_CART")
                   ?? BattleSetup.AddWarMachine(f.Db, s, 0, "WAR_MACHINE_AMMO_CART");   // stock preset 0 has none
        Assert.True(b.MachineIsAutomatic(cart));
        Assert.False(b.MachineIsAutomatic(ballista));
        s.Heroes[0].Present = false;
        Assert.True(b.MachineIsAutomatic(ballista));
        // The cart's think generates nothing; "Chose defend" is a wait (CWaitCreatureCmd, ATB 0.5).
        s.Heroes[0].Present = true;
        var (events, waited) = PlayOut(b, s, cart.Id);
        Assert.False(waited);
        Assert.Contains(events, e => e is Waited w && w.Actor == cart.Id);
    }

    [Fact]
    public void AWarMachineMayDefendWithoutAPosture()   // 004e0280 → unit vf 0x204 = 00a6b420 for a war machine
    {
        var (b, s, ballista) = Duel(computer: false, perk: true);
        var ai = new OriginalBattleAI();
        for (int i = 0; i < 60 && b.GetLegalActions()?.Actor != ballista.Id; i++) Assert.True(b.Apply(ai.Decide(b, b.SideToAct ?? 0)).Ok);
        var la = b.GetLegalActions()!;
        Assert.Equal(ballista.Id, la.Actor);
        Assert.True(la.CanDefend);
        var r = b.Apply(new DefendCmd(ballista.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is Defended d && d.Actor == ballista.Id);
        Assert.False(ballista.Defending);
    }

    [Fact]
    public void TheBallistaSparesBlindAndSleepingStacksWhileOthersAreLeft()   // FUN_008d3950(1), then FUN_008d3950(0)
    {
        var (b, s, ballista) = Duel(true);
        s.Active = ballista.Id;
        var enemies = s.Living.Where(u => u.Side == 1 && !u.IsObject).ToList();   // the enemy machines are targets too
        Assert.True(enemies.Count >= 2);
        var awake = enemies.Last(u => u.Kind == UnitKind.Creature);
        foreach (var e in enemies.Where(e => e != awake)) b.AddEffect(e, new Effect { Id = "SPELL_BLIND", Remaining = 5 });
        var ai = new OriginalBattleAI();
        var shot = Assert.IsType<ShootCmd>(ai.Decide(b, 0));
        Assert.Equal(awake.Id, shot.TargetId);
        Assert.DoesNotContain(ai.LastCandidates, c => c.Command is ShootCmd sc && enemies.Any(e => e != awake && e.Id == sc.TargetId));
        // Every target helpless: the second pass shoots at any of them.
        b.AddEffect(awake, new Effect { Id = Fx.Sleep, Remaining = 5 });
        Assert.IsType<ShootCmd>(ai.Decide(b, 0));
        Assert.Contains(ai.LastCandidates, c => c.Command is ShootCmd sc && sc.TargetId == awake.Id);
    }

    [SkippableFact]
    public void ATentWithOnlyUndeadToTreatEndsItsTurn()   // its records fail; with none left the think defends
    {
        var s = BattleSetup.CreateDuel(f.Db, 2, 9, 3, skipTactics: true);   // preset 9: a Necropolis army with a tent
        var tent = Require.Found(s.Units.SingleOrDefault(u => u.Side == 1 && u.CreatureId == "WAR_MACHINE_FIRST_AID_TENT"), "a tent in preset 9");
        s.AiControlled = new[] { true, true };
        var b = new Battle(f.Db, s);
        var events = new List<BattleEvent>(b.Begin());
        var ai = new OriginalBattleAI();
        for (int i = 0; i < 40 && s.Phase != BattlePhase.Finished; i++)
        {
            int side = b.SideToAct ?? 0;
            var r = b.Apply(ai.Decide(b, side));
            Assert.True(r.Ok, r.Error);
            events.AddRange(r.Events);
        }
        Assert.DoesNotContain(events, e => e is Waited w && w.Actor == tent.Id);
    }

    [Fact]
    public void AComputerSidesCatapultShootsAtABuilding()   // FUN_008d5c00: one "Catapult shot" per catapult target
    {
        var attacker = ArmySetup.FromHero(f.Db.DuelPresets[0].Hero);
        var defender = new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_FOOTMAN", 30) } };
        var s = BattleSetup.Create(f.Db, attacker, defender, 11, skipTactics: true,
            siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        s.Heroes[0].Perks.Remove(Sk.Catapult);
        s.AiControlled = new[] { true, true };
        var b = new Battle(f.Db, s);
        b.Begin();
        var catapult = s.Units.Single(u => u.CreatureId == "WAR_MACHINE_CATAPULT");
        s.Active = catapult.Id;
        var ai = new OriginalBattleAI();
        var cmd = Assert.IsType<UseAbilityCmd>(ai.Decide(b, 0));
        Assert.Equal("CATAPULT_SHOT", cmd.Ability);
        var targets = b.CatapultTargets();
        Assert.Equal(targets.Count(t => t.Blocked.Count > 0), ai.LastCandidates.Count);
        Assert.Contains(targets, t => t.Blocked.Contains(cmd.Cell!.Value));
        Assert.True(b.Apply(cmd).Ok);
    }

    [Fact]
    public void TheEnemyCatapultIsATargetOnlyWhenCatapultAttackingIsEnabled()   // FUN_00a2fbe0, think +0x1b6
    {
        var walker = f.Db.Creatures.Values.First(c => c.Pattern == null && c.Shots <= 0 && !c.Flying && c.Id.StartsWith("CREATURE_FOOTMAN"));
        var pattern = f.Db.Creatures.Values.First(c => c.Pattern != null && c.Shots <= 0);
        var attacker = ArmySetup.FromHero(f.Db.DuelPresets[0].Hero);
        var defender = new ArmySetup { Army = { new ArmySlot(walker.Id, 30), new ArmySlot(pattern.Id, 5) } };
        var s = BattleSetup.Create(f.Db, attacker, defender, 11, skipTactics: true,
            siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        s.AiControlled = new[] { true, true };
        var b = new Battle(f.Db, s);
        b.Begin();
        var catapult = s.Units.Single(u => u.CreatureId == "WAR_MACHINE_CATAPULT");
        var w = s.Units.Single(u => u.Side == 1 && u.CreatureId == walker.Id);
        var p = s.Units.Single(u => u.Side == 1 && u.CreatureId == pattern.Id);
        var start = CombatValue.Of(b, 1);
        // A non-shooter with an attack pattern always may.
        Assert.True(OriginalBattleAI.CatapultAttacking(b, p, start));
        // Without the gate the walker may not, and its records leave the catapult alone.
        foreach (var g in s.Siege!.Buildings.Where(x => x.Type == "GATE")) g.Destroyed = true;
        Assert.False(OriginalBattleAI.CatapultAttacking(b, w, start));
        s.Active = w.Id;
        var ai = new OriginalBattleAI();
        ai.Decide(b, 1);
        Assert.DoesNotContain(ai.LastCandidates, c => c.Command is AttackCmd a && a.TargetId == catapult.Id);
        // No catapult on the enemy side (a field battle): never.
        var (fb, fs, _) = Duel(true);
        var fu = fs.Living.First(u => u.Side == 1 && u.Kind == UnitKind.Creature);
        Assert.False(OriginalBattleAI.CatapultAttacking(fb, fu, CombatValue.Of(fb, 1)));
    }
    [Fact]
    public void TheTownsBuildingsAreValuedInTheDefendersHalf()   // 00bfba50 on CCombatTownBuilding units (vtable 00e88034)
    {
        var attacker = ArmySetup.FromHero(f.Db.DuelPresets[0].Hero);
        var defender = new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_FOOTMAN", 30) } };
        var s = BattleSetup.Create(f.Db, attacker, defender, 11, skipTactics: true,
            siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        s.AiControlled = new[] { true, true };
        var b = new Battle(f.Db, s);
        b.Begin();
        var towers = s.Living.Where(Battle.IsSiegeTower).ToList();
        Assert.NotEmpty(towers);
        var v = CombatValue.Of(b, 1);
        // [0] = the towers' shot damage (00bfdfb0); the attacker's half has none.
        Assert.Equal(towers.Sum(t => t.BaseMinDamage), (int)v.My.Extra);
        Assert.Equal(0, (int)v.Enemy.Extra);
        Assert.Equal(0, (int)CombatValue.Of(b, 0).My.Extra);
        // [6] += each building's current health (vf 0x1dc = 00bff430); no damage from them.
        int hp = s.Siege!.Buildings.Sum(x => x.Health);
        var bare = new Battle(f.Db, s.Clone());
        foreach (var x in bare.State.Siege!.Buildings) x.Health = 0;
        foreach (var t in bare.State.Living.Where(Battle.IsSiegeTower).ToList()) t.Count = 0;
        var w = CombatValue.Of(bare, 1);
        Assert.Equal(hp, (int)(v.My.Health - w.My.Health));
        Assert.Equal(v.My.Damage, w.My.Damage);
        Assert.Equal(0, (int)w.My.Extra);
    }

    [Fact]
    public void AComputerDefendersTowerShootsWhereItsAiChooses()   // FUN_008d6940: a tower gets FUN_008d3950(0)'s records
    {
        var attacker = ArmySetup.FromHero(f.Db.DuelPresets[0].Hero);
        var defender = new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_FOOTMAN", 30) } };
        var s = BattleSetup.Create(f.Db, attacker, defender, 11, skipTactics: true,
            siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        s.AiControlled = new[] { true, true };
        var b = new Battle(f.Db, s);
        b.Begin();
        var tower = s.Units.First(u => u.Alive && Battle.IsSiegeTower(u) && u.Side == 1 && u.BaseInitiative > 0);
        Assert.True(b.TowerAwaitsAi(tower));
        s.Active = tower.Id;
        var la = b.GetLegalActions()!;
        Assert.Equal(b.TowerTargets(tower).Select(t => t.Id).OrderBy(i => i), la.Shoot.OrderBy(i => i));
        var ai = new OriginalBattleAI();
        var cmd = Assert.IsType<ShootCmd>(ai.Decide(b, 1));
        Assert.Equal(tower.Id, cmd.UnitId);
        Assert.Equal(la.Shoot.Count(t => s.Unit(t)!.CreatureId != "WAR_MACHINE_CATAPULT"), ai.LastCandidates.Count);
        var target = s.Unit(cmd.TargetId)!;
        long before = target.TotalHealth;
        Assert.True(b.Apply(cmd).Ok);
        Assert.True(target.TotalHealth < before || !target.Alive);
        Assert.NotEqual(tower.Id, s.Active);

        // A human defender's tower does not wait: it plays itself through the same think (00af2c60 → 00bbcb40 kind 4).
        s.AiControlled = new[] { true, false };
        Assert.False(b.TowerAwaitsAi(tower));
        var strong = new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 300), new ArmySlot("CREATURE_FOOTMAN", 300) } };
        s = BattleSetup.Create(f.Db, attacker, strong, 11, skipTactics: true,
            siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        s.AiControlled = new[] { true, false };
        b = new Battle(f.Db, s);
        b.Begin();
        tower = s.Units.First(u => u.Alive && Battle.IsSiegeTower(u) && u.Side == 1 && u.BaseInitiative > 0);
        var (events, waited) = PlayOut(b, s, tower.Id, 120);
        Assert.False(waited);   // (PlayOut also fails on any tower waiting: its Decide would be asked for a non-decision)
        var towers = s.Units.Where(u => Battle.IsSiegeTower(u) && u.Side == 1).Select(u => u.Id).ToHashSet();
        Assert.True(events.Any(e => e is AttackStarted a && towers.Contains(a.Attacker)),
            $"tower turns {events.Count(e => e is TurnStarted t && towers.Contains(t.Actor))}, phase {s.Phase}");
    }
    [Fact]
    public void AComputerTowersDefendIsLogged()   // 00bbcdb8 / CDefendCreatureCmd 004e0280: tower vf 0x204 (00a6b420) + the log line
    {
        var attacker = ArmySetup.FromHero(f.Db.DuelPresets[0].Hero);
        var defender = new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30) } };
        var s = BattleSetup.Create(f.Db, attacker, defender, 11, skipTactics: true,
            siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        s.AiControlled = new[] { true, true };
        var b = new Battle(f.Db, s);
        b.Begin();
        var tower = s.Units.First(u => u.Alive && Battle.IsSiegeTower(u) && u.Side == 1 && u.BaseInitiative > 0);
        s.Active = tower.Id;
        var r = b.Apply(new DefendCmd(tower.Id) { Side = 1 });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is Defended d && d.Actor == tower.Id);
        Assert.NotEqual(tower.Id, s.Active);
    }
}
