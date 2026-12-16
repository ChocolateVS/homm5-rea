using H5.Core.Numerics;
using H5.Core.Data;
using H5.Combat.AI;

namespace H5.Combat.Tests;

/// <summary>Combat AI rows closed against H5_Game.exe (ledger: docs/rules/AUDIT_AI.md, "Combat AI").</summary>
[Collection("game")]
public class AiCombatGapTests(GameDataFixture f)
{
    static readonly int[] Rich = { 100, 100, 100, 100, 100, 100, 100000 };

    [Fact]
    public void RunePurchaseFollowsTheExeGate()   // FUN_008d0960 (from FUN_008d30e0)
    {
        var cost = new[] { 0, 0, 0, 0, 2, 0, 0 };   // e.g. 2 sulfur
        // Every paid resource above 49 in the purse: bought whatever its value.
        Assert.True(OriginalBattleAI.BuysRune(100, 100, cost, Rich, Rich, new[] { 0, 0, 0, 0, 1e9, 0, 0.0 }, 35000));
        // Purse at 49 or less: the value test. 0.0 money values (no player / simulation default) → always under the cap.
        var poor = new[] { 100, 100, 100, 100, 49, 100, 100000 };
        Assert.True(OriginalBattleAI.BuysRune(100, 100, cost, poor, poor, null, 35000));
        // value = 2 · 1000 = 2000; r = 1 → scale 7.5 − 5.5 = 2 → 4000 < 4001 buys, < 4000 does not.
        var m = new[] { 0, 0, 0, 0, 1000.0, 0, 0 };
        Assert.True(OriginalBattleAI.BuysRune(100, 100, cost, poor, poor, m, 4001));
        Assert.False(OriginalBattleAI.BuysRune(100, 100, cost, poor, poor, m, 4000));
        // r < 0.8 → 0.5 (1000); 2 ≤ r < 4 → 6r − 4 (r = 3: 14 → 28000); r ≥ 4 → 20 (40000).
        Assert.True(OriginalBattleAI.BuysRune(70, 100, cost, poor, poor, m, 1001));
        Assert.False(OriginalBattleAI.BuysRune(70, 100, cost, poor, poor, m, 1000));
        Assert.False(OriginalBattleAI.BuysRune(300, 100, cost, poor, poor, m, 28000));
        Assert.True(OriginalBattleAI.BuysRune(300, 100, cost, poor, poor, m, 28001));
        Assert.False(OriginalBattleAI.BuysRune(500, 100, cost, poor, poor, m, 40000));
        // Wood / ore paid: at least 15 must stay in the in-combat resources, even when rich.
        var wood = new[] { 5, 0, 0, 0, 0, 0, 0 };
        Assert.False(OriginalBattleAI.BuysRune(100, 100, wood, Rich, new[] { 19, 100, 0, 0, 0, 0, 0 }, null, 35000));
        Assert.True(OriginalBattleAI.BuysRune(100, 100, wood, Rich, new[] { 20, 100, 0, 0, 0, 0, 0 }, null, 35000));
    }

    [Fact]
    public void AnAiArmyEndsItsTacticsAtOnce()   // 004d9520 → army vf 0x44 = 004d95b0 (0085a190, then vf 0xd0 = 004d9400)
    {
        // The AI never places stacks itself in the tactics phase: CCombatAI (vtable 00e91d38) has no placement method and
        // CEndTactic (0054e920) is built only by the combat screen (00541fa0). An AI-owned army is auto-placed by
        // 0085a190 when its tactics phase starts and ends it at once.
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        b.State.Phase = BattlePhase.Tactics;
        Assert.IsType<EndTacticsCmd>(new OriginalBattleAI().Decide(b, 0));
        Assert.IsType<EndTacticsCmd>(new OriginalBattleAI().Decide(b, 1));
    }
    [Fact]
    public void ManaLimitFollowsTheDamageRule()   // FUN_00a2f280 (00e22820 = 10.0, 00e0a7e4 = 1.0, x87 truncation, single precision)
    {
        Assert.Equal(0, OriginalBattleAI.ExeManaLimit(99, 100, 50));      // our damage below the enemy health: no limit
        Assert.Equal(0, OriginalBattleAI.ExeManaLimit(100, 100, 50));     // d = h: (1 − 1) · mana
        Assert.Equal(25, OriginalBattleAI.ExeManaLimit(200, 100, 50));    // keep (1 − h/d) of the mana
        Assert.Equal(44, OriginalBattleAI.ExeManaLimit(1000, 100, 50));   // d = 10h: still the formula; x87 chop: 1 − chop(0.1) → 0.89999998f, · 50 → 44.999998 → 44 (was 45 rounded to nearest)
        Assert.Equal(33, OriginalBattleAI.ExeManaLimit(300, 100, 50));    // (1 − 1/3) · 50 = 33.3 truncated
        Assert.Equal(50, OriginalBattleAI.ExeManaLimit(1001, 100, 50));   // above 10h: the whole mana
    }

    [Fact]
    public void ManaLimitExcludesSpellsThatSpendBelowIt()   // FUN_008d1cb0: spell flag +0xb4 and record +0xa8 < think +0x1b0
    {
        var st = CombatAiStats.Load(f.Db);
        var v = new CombatValue { My = new SideValue { TroopsHealth = 100, Health = 100, Damage = 10 }, Enemy = new SideValue { TroopsHealth = 100, Health = 100, Damage = 10 } };
        OriginalBattleAI.Candidate C(bool spell, int mana, int type = 0) => new() { Command = new WaitCmd(0), IsSpell = spell, ManaAfter = mana, CompareType = type, Value = v };
        Assert.True(OriginalBattleAI.Excluded(C(true, 9), v, st.CompareCoefs, CombatMode.Normal, 10));
        Assert.False(OriginalBattleAI.Excluded(C(true, 10), v, st.CompareCoefs, CombatMode.Normal, 10));
        Assert.False(OriginalBattleAI.Excluded(C(false, 0), v, st.CompareCoefs, CombatMode.Normal, 10));   // not a spell
        Assert.True(OriginalBattleAI.Excluded(C(true, 9, 1), v, st.CompareCoefs, CombatMode.Normal, 10)); // type 1 kept by the start, then the limit
    }

    [Fact]
    public void AHumanHeroInAutoCombatSpendsNoManaByDefault()   // FUN_00a30460 → FUN_00a2f280; combat_ai_use_magic_for_human = 0
    {
        (Battle, HeroState) Setup()
        {
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
                new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_IMP", 50) } },
                7, skipTactics: true, arena: "Grass_Big_01");
            var b = new Battle(f.Db, s);
            var h = s.Heroes[0];
            if (!h.Spells.Contains("SPELL_MAGIC_ARROW")) h.Spells.Add("SPELL_MAGIC_ARROW");
            h.Mana = 500;
            b.Begin();
            for (int i = 0; i < 50 && b.State.Active != Actor.Hero(0); i++)
            {
                var la = b.GetLegalActions();
                if (la == null) break;
                b.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b.SideToAct!.Value });
            }
            Assert.Equal(Actor.Hero(0), b.State.Active);
            return (b, h);
        }
        var (b1, _) = Setup();
        var human = new OriginalBattleAI { HumanSides = new[] { true, false } };
        Assert.IsNotType<CastSpellCmd>(human.Decide(b1, 0));
        Assert.Contains(human.LastCandidates, c => c.IsSpell);   // generated, then "Excluded by mana limit"
        // A computer player's hero has no limit (vf 0x18c → 0).
        var (b2, _) = Setup();
        var computer = new OriginalBattleAI { HumanSides = new[] { false, false } };
        computer.Decide(b2, 0);
        Assert.Contains(computer.LastCandidates, c => c.IsSpell && c.Value != null);
    }
    [Fact]
    public void TheContactMatrixHoldsOnlyCreatures()   // 004b2200 → FUN_00af55e0: army vf 0x6c of both sides
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var s = b.State;
        s.Units[1].Kind = UnitKind.WarMachine;   // the enemy's only unit becomes a war machine
        var m = Contact.Build(b, 0);
        Assert.Equal(1, m.Count);
        Assert.Equal(-1, m.IndexOf(s.Units[1]));
        Assert.Equal(1.0, CombatValue.ContactFactor(b, s.Units[0], m));   // fewer than two stacks in the matrix
    }
    [Fact]
    public void ContactMatrixFloodsAroundObstacles()   // FUN_004b23b0 (004b1b50 / 004b1ff0 / 004b1e20 / 004b18f0)
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var s = b.State;
        var m = Contact.Build(b, 0);
        Assert.True(m[1, 0] && m[0, 1]);   // the same open region
        Assert.Equal(1.0, CombatValue.ContactFactor(b, s.Units[0], m));
        // A wall across the whole field: no region reaches both stacks; the walker's damage counts 0 (FUN_00bfa280).
        for (int y = 0; y < s.Height; y++) s.Obstacles.Add(new Cell(5, y));
        m = Contact.Build(b, 0);
        Assert.False(m[1, 0] || m[0, 1]);
        Assert.Equal(0.0, CombatValue.ContactFactor(b, s.Units[0], m));
        Assert.Equal(0, CombatValue.Of(b, 0).My.Damage);
        // Regions join diagonally (8 directions): a one-cell gap on the diagonal is enough.
        s.Obstacles.Remove(new Cell(5, 0));
        Assert.True(Contact.Build(b, 0)[1, 0]);
        // Next to each other always counts (FUN_004b18f0), whatever the flood says.
        s.Obstacles.Add(new Cell(5, 0));
        s.Units[1].Pos = new Cell(3, 5);
        Assert.True(Contact.Build(b, 0)[1, 0]);
    }

    [Fact]
    public void AnUnreachableShooterCountsDouble()   // FUN_00bfba50 → FUN_00bfb950 (matrix [shooter][enemy] via 004b1660)
    {
        var st = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 20), new ArmySlot("CREATURE_PEASANT", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 30) } },
            1, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, st);
        var archer = st.Units.First(u => u.CreatureId == "CREATURE_ARCHER");
        var own = st.Units.First(u => u.Side == 0 && u != archer);
        var enemy = st.Units.First(u => u.Side == 1);
        archer.Pos = new Cell(1, 5); own.Pos = new Cell(4, 2); enemy.Pos = new Cell(10, 5);
        var m = Contact.Build(b, 0);
        Assert.Equal(1.0, CombatValue.ShooterThreat(b, archer, m));   // the enemy peasants can walk up to it
        int plain = CombatValue.ExpectedDamage(b, archer, m);
        // Walled in: the enemy still reaches our other stack (its damage counts) but not the archer → f = 0.
        for (int x = 0; x <= 2; x++) for (int y = 4; y <= 6; y++) if (x != 1 || y != 5) st.Obstacles.Add(new Cell(x, y));
        m = Contact.Build(b, 0);
        Assert.Equal(0.0, CombatValue.ShooterThreat(b, archer, m));
        Assert.Equal(2 * plain + CombatValue.ExpectedDamage(b, own, m), CombatValue.Of(b, 0).My.Damage);   // trunc((1 − 0 + 1) · dmg)
        // An enemy that reaches none of our stacks has no damage (FUN_00bfa280) and drops out of the share: f = 1.
        own.Pos = new Cell(0, 0);
        st.Obstacles.AddRange(new[] { new Cell(1, 0), new Cell(0, 1), new Cell(1, 1) });
        m = Contact.Build(b, 0);
        Assert.Equal(0, CombatValue.ExpectedDamage(b, enemy, m));
        Assert.Equal(1.0, CombatValue.ShooterThreat(b, archer, m));
    }

    [Fact]
    public void MeasuresTruncateUnderChop()   // FUN_00bf9cc0 / 00bfc4a0 / 00bf9b80: FISTP with RC = 11
    {
        var v = new SideValue { ShooterDamage = 10, ShooterAttack = 1, Bonus = 1.19f };
        Assert.Equal(11, v.ShooterPower(new SideValue { TroopsDefence = 1.9f }));   // factor(1, trunc(1.9) = 1) = 1 → 11.9 → 11
        var p = new SideValue { Damage = 10, Bonus = 1, AttackLevel = 1, Health = 9, Defence = 1 };
        Assert.Equal(19, p.Power(new SideValue { AttackLevel = 1.99f, TroopsDefence = 1 }));   // 10 + 9 · 1/factor(1, 1)
        // The hero share counts when THIS side out-shoots the other (CMP own, other; JLE skip).
        var me = new SideValue { Damage = 0, HeroPotential = 100, ShooterDamage = 50, ShooterAttack = 1, Bonus = 1 };
        var them = new SideValue { WalkerDamage = 30, ShooterDamage = 10, ShooterAttack = 1, Bonus = 1 };
        Assert.Equal(75, me.DamageMeasure(them));   // trunc(30 / 40 · 100)
        Assert.Equal(0, them.DamageMeasure(me));
    }

    [Fact]
    public void IncorporealHealthCountsMore()   // FUN_00bfba50 0x00bfbc07..0x00bfbc7b (ability 0x28, effect 0x100; doubles 00e87cf8 / 00e72bf8)
    {
        var b = f.Duel("CREATURE_GHOST", 10, "CREATURE_PEASANT", 30, 1, new Cell(1, 5), new Cell(10, 5));
        var ghost = b.State.Units[0];
        Assert.True(ghost.Has(Ab.Incorporeal));
        Assert.Equal((int)H5.Core.Numerics.X87.Mul((int)ghost.TotalHealth, 1.4), CombatValue.Of(b, 0).My.Health);   // FMUL double 1.4, chopped
    }
    [Fact]
    public void GuardAndBlockMovesNeedUsToOutShoot()   // FUN_008d64e0: FUN_00bf9eb0 = own FUN_00bf9d30 > the enemy's
    {
        var st = CombatAiStats.Load(f.Db);
        // MMH55 turns UseDefendShootersMoves off on every row (block moves stay on): it makes no guard moves at all.
        var row = Enum.GetValues<AiDifficulty>().OrderBy(r => st.Difficulty[(int)r].UseDefendShootersMoves ? 0 : 1)
            .First(r => st.Difficulty[(int)r].UseBlockEnemyMoves);
        bool guards = st.Difficulty[(int)row].UseDefendShootersMoves;
        Assert.Equal(!DataFixture.Mmh55, guards);
        IReadOnlyList<OriginalBattleAI.Candidate> Candidates(int ownArchers, int enemyArchers)
        {
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 10), new ArmySlot("CREATURE_ARCHER", ownArchers) } },
                new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", enemyArchers), new ArmySlot("CREATURE_PEASANT", 10) } },
                1, obstacles: Array.Empty<Cell>(), skipTactics: true);
            var b = new Battle(f.Db, s);
            var footman = s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN");
            footman.Pos = new Cell(3, 5);
            s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_ARCHER").Pos = new Cell(1, 5);
            s.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_ARCHER").Pos = new Cell(7, 5);
            s.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT").Pos = new Cell(11, 1);
            b.Begin();
            for (int i = 0; i < 50 && b.State.Active != footman.Id; i++)
            {
                var la = b.GetLegalActions();
                if (la == null) break;
                b.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b.SideToAct!.Value });
            }
            Assert.Equal(footman.Id, b.State.Active);
            var ai = new OriginalBattleAI { RowOverride = row, HumanSides = new[] { false, false } };
            ai.Decide(b, 0);
            return ai.LastCandidates;
        }
        var strong = Candidates(60, 2);
        Assert.Equal(guards, strong.Any(c => c.Label.StartsWith("guard shooter")));
        // The block pass also needs the actor's shots left (unit vf 0x1a0 = CCombatCreature +0xb8): footmen have none.
        Assert.DoesNotContain(strong, c => c.Label.StartsWith("block shooter"));
        var weak = Candidates(2, 60);
        Assert.DoesNotContain(weak, c => c.Label.StartsWith("guard shooter") || c.Label.StartsWith("block shooter"));
    }
    [Fact]
    public void ADefensiveStrategyMakesNoApproachMoves()   // FUN_00a2fd40 (settings +0x98 → think +0x1ac), FUN_008d5b90
    {
        (OriginalBattleAI Ai, bool Defensive) Run(int archers, int footmen, int enemyArchers)
        {
            var enemy = new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 30) } };
            if (enemyArchers > 0) enemy.Army.Add(new ArmySlot("CREATURE_ARCHER", enemyArchers));
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", footmen), new ArmySlot("CREATURE_ARCHER", archers) } },
                enemy,
                1, obstacles: Array.Empty<Cell>(), skipTactics: true);
            var b = new Battle(f.Db, s);
            var footman = s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN");
            footman.Pos = new Cell(1, 1);
            s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_ARCHER").Pos = new Cell(0, 5);
            s.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT").Pos = new Cell(s.Width - 1, s.Height - 1);
            if (s.Units.FirstOrDefault(u => u.Side == 1 && u.CreatureId == "CREATURE_ARCHER") is { } ea) ea.Pos = new Cell(s.Width - 1, 0);
            // Our archer walled in: no guard-shooter cell can be reached, so only the approach generator could add records.
            s.Obstacles.AddRange(new[] { new Cell(0, 4), new Cell(1, 4), new Cell(1, 5), new Cell(1, 6), new Cell(0, 6) });
            b.Begin();
            for (int i = 0; i < 50 && b.State.Active != footman.Id; i++)
            {
                var la = b.GetLegalActions();
                if (la == null) break;
                b.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b.SideToAct!.Value });
            }
            Assert.Equal(footman.Id, b.State.Active);
            var ai = new OriginalBattleAI { HumanSides = new[] { false, false } };
            ai.Decide(b, 0);
            return (ai, ai.Defensive(b, 0, CombatValue.Of(b, 0)));
        }
        // Our archers carry the damage and the enemy has no shooting: "Strategy: defensive". The attack generator still makes
        // its move records (a footman has no Strike and Return, FUN_00a2f130), so the approach generator does not run.
        var (def, isDef) = Run(60, 2, 0);
        Assert.True(isDef);
        Assert.DoesNotContain(def.LastCandidates, c => c.Label.StartsWith("approach"));
        Assert.Contains(def.LastCandidates, c => c.Turns > 0 && c.Command is MoveCmd);
        // The enemy out-shoots us: attacking strategy (and no guard / block records).
        var (att, isAtt) = Run(1, 60, 20);
        Assert.False(isAtt);
        Assert.Contains(att.LastCandidates, c => c.Label.StartsWith("attack->") && c.Turns > 0);
    }

    Battle ActiveFootman(ArmySetup mine, ArmySetup theirs, Action<BattleState> place, out Unit footman)
    {
        var s = BattleSetup.Create(f.Db, mine, theirs, 1, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, s);
        var fm = s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN");
        place(s);
        b.Begin();
        for (int i = 0; i < 50 && b.State.Active != fm.Id; i++)
        {
            var la = b.GetLegalActions();
            if (la == null) break;
            b.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b.SideToAct!.Value });
        }
        Assert.Equal(fm.Id, b.State.Active);
        footman = fm;
        return b;
    }

    [Fact]
    public void AttackRecordsReachBeyondThisTurnAndAStrikeNowWins()   // FUN_008d64e0 → FUN_008d4330(+0xcc, ·, 1) → FUN_008d3c40, FUN_00c540c0, FUN_008d0030
    {
        var mine = new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 20) } };
        var theirs = new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 20) } };
        // Far away: every ring cell of the enemy the map +0xcc reaches is a move record (Turns ≥ 1) toward a later strike, the
        // MovePrice is the map cost of the ring cell; no approach record (FUN_008d5b90 runs only when FUN_008d64e0 adds nothing).
        var b = ActiveFootman(mine, theirs, s =>
        {
            s.Units.First(u => u.Side == 0).Pos = new Cell(0, 5);
            s.Units.First(u => u.Side == 1).Pos = new Cell(s.Width - 1, 5);
        }, out var fm);
        var ai = new OriginalBattleAI { HumanSides = new[] { false, false } };
        var cmd = ai.Decide(b, 0);
        var map = b.AiPathMap(fm, true, true, false);
        var moves = ai.LastCandidates.Where(c => c.Label.StartsWith("attack->")).ToList();
        Assert.NotEmpty(moves);
        Assert.All(moves, c => { Assert.True(c.Turns >= 1); Assert.IsType<MoveCmd>(c.Command); });
        Assert.DoesNotContain(ai.LastCandidates, c => c.Label.StartsWith("approach"));
        var ring = OriginalBattleAI.Ring(b.State.Units.First(u => u.Side == 1), fm.Size).Where(map.Dist.ContainsKey).ToList();
        var costs = ring.Select(c => map.Dist[c]).OrderBy(x => x).ToList();
        if (CombatAiStats.Load(f.Db).Difficulty[(int)ai.LastRow].ConsiderOnlyShortestPathToEnemy) costs = costs.Take(1).ToList();
        Assert.Equal(costs, moves.Select(c => c.MovePrice).OrderBy(x => x));
        Assert.IsType<MoveCmd>(cmd);
        // Within reach: the strikes (Turns 0) come first in FUN_008d0030 whatever the moves' values.
        b = ActiveFootman(mine, theirs, s =>
        {
            s.Units.First(u => u.Side == 0).Pos = new Cell(4, 5);
            s.Units.First(u => u.Side == 1).Pos = new Cell(7, 5);
        }, out _);
        ai = new OriginalBattleAI { HumanSides = new[] { false, false } };
        Assert.IsType<AttackCmd>(ai.Decide(b, 0));
        Assert.Contains(ai.LastCandidates, c => c.Turns == 0 && c.Command is AttackCmd);
    }

    [Fact]
    public void TheApproachRunsWhenTheAttackMapReachesNoRingCell()   // FUN_008d68c0 (FUN_008d5b90 only when FUN_008d64e0 added nothing)
    {
        // The enemy in the corner with our own stacks on its ring cells: the attack map (+0xcc, every stack blocks) reaches no
        // ring cell, the whole-path map (+0xfc, own stacks do not block) does → approach records.
        var mine = new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 20), new ArmySlot("CREATURE_PEASANT", 1), new ArmySlot("CREATURE_PEASANT", 1), new ArmySlot("CREATURE_PEASANT", 1) } };
        var theirs = new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 20) } };
        var b = ActiveFootman(mine, theirs, s =>
        {
            int w = s.Width, h = s.Height;
            s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN").Pos = new Cell(0, 0);
            var guards = s.Units.Where(u => u.Side == 0 && u.CreatureId == "CREATURE_PEASANT").ToList();
            guards[0].Pos = new Cell(w - 2, h - 1); guards[1].Pos = new Cell(w - 2, h - 2); guards[2].Pos = new Cell(w - 1, h - 2);
            s.Units.First(u => u.Side == 1).Pos = new Cell(w - 1, h - 1);
        }, out _);
        var ai = new OriginalBattleAI { HumanSides = new[] { false, false } };
        ai.Decide(b, 0);
        Assert.DoesNotContain(ai.LastCandidates, c => c.Label.StartsWith("attack->"));
        Assert.Contains(ai.LastCandidates, c => c.Label.StartsWith("approach"));
    }

    [Fact]
    public void AGoblinUserGetsMovesNextToItsGoblins()   // FUN_008d64e0 → FUN_008d4b30 (FUN_008d03a0: family 0x75, abilities 0x72 / 0x79 / 0x7a)
    {
        var user = f.Db.Creatures.Values.First(c => !c.IsShooter && (c.Has("ABILITY_SWALLOW_GOBLIN") || c.Has("ABILITY_SACRIFICE_GOBLIN") || c.Has("ABILITY_GOBLIN_THROWER")));
        List<OriginalBattleAI.Candidate> Run(string friend)
        {
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Army = { new ArmySlot(user.Id, 5), new ArmySlot(friend, 10) } },
                new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
                1, obstacles: Array.Empty<Cell>(), skipTactics: true);
            var b = new Battle(f.Db, s);
            var u = s.Units.First(x => x.CreatureId == user.Id);
            u.Pos = new Cell(0, 2);
            s.Units.First(x => x.Side == 0 && x.Id != u.Id).Pos = new Cell(0, 6);
            s.Units.First(x => x.Side == 1).Pos = new Cell(s.Width - 1, 0);
            b.Begin();
            for (int i = 0; i < 50 && b.State.Active != u.Id; i++)
            {
                var la = b.GetLegalActions();
                if (la == null) break;
                b.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b.SideToAct!.Value });
            }
            Assert.Equal(u.Id, b.State.Active);
            var ai = new OriginalBattleAI { HumanSides = new[] { false, false } };
            ai.Decide(b, 0);
            return ai.LastCandidates.ToList();
        }
        var withGoblins = Run("CREATURE_GOBLIN").Where(c => c.Label.StartsWith("defend goblin")).ToList();
        Assert.NotEmpty(withGoblins);
        Assert.All(withGoblins, c => { Assert.Equal(1, c.Turns); Assert.IsType<MoveCmd>(c.Command); });
        Assert.DoesNotContain(Run("CREATURE_PEASANT"), c => c.Label.StartsWith("defend goblin"));
    }

    [Fact]
    public void ArmyListsSkipHiddenStacksAndTheRangedTestSkipsWarMachines()   // army vf 0x6c = 004da670 (creatures), vf 0x64 = 004da560, 00a6d490
    {
        var src = f.Db.DuelPresets[0].Hero!;
        var h = new HeroInstance { Shared = src.Shared, Level = src.Level, DisplayName = src.DisplayName, AmmoCart = true };
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = h, Army = { new ArmySlot("CREATURE_ARCHER", 10), new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        var b = new Battle(f.Db, s);
        Assert.Contains(s.Units, u => u.IsWarMachine && u.Side == 0 && !b.CanShoot(u));
        var fm = s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN");
        Assert.False(OriginalBattleAI.AllRanged(b, 0, false));
        Assert.True(CombatValue.ShooterShare(b, 0) < 1f);
        // FUN_00a6d490: a hidden (vf 0x4c = 1) stack is in neither list; FUN_00a2f710 over vf 0x6c takes creatures only, so the
        // ammo cart, which does not shoot, does not stop the archers' army from counting as ranged.
        fm.Effects.Add(new Effect { Id = Fx.Invisible, Remaining = 3, Positive = true });
        Assert.True(OriginalBattleAI.AllRanged(b, 0, false));
        Assert.Equal(1f, CombatValue.ShooterShare(b, 0));
    }

    [Fact]
    public void AFlyersWalkerMapHoldsOnlyTheObstacles()   // FUN_00c52e20: stacks (FUN_00b3cf00) only for an actor that does not fly
    {
        var b = f.Duel("CREATURE_GRIFFIN", 5, "CREATURE_PEASANT", 10, 1, new Cell(0, 5), new Cell(1, 5));
        var g = b.State.Units[0];
        Assert.True(g.Flying);
        b.State.Obstacles.Add(new Cell(0, 7));
        var e4 = b.AiPathMap(g, true, true, true);
        Assert.Contains(new Cell(1, 5), e4.Dist.Keys);           // the enemy stack does not block
        Assert.DoesNotContain(new Cell(0, 7), e4.Dist.Keys);     // the obstacle does
        Assert.Contains(new Cell(0, 7), b.AiPathMap(g, true, true, false).Dist.Keys);   // the flyer's own map: an empty board
    }

    [Fact]
    public void BonusFactorHasTheGatingForgetfulnessAndRetaliationTerms()   // FUN_00bfb4b0 00bfb539 / 00bfb6a6, 008a10e0
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_ARCHER", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var u = b.State.Units[0];
        u.Atb = 0;
        u.RetaliationsLeft = 0;
        float k0 = CombatValue.ExeBonus(b, u);
        // A stack that can still retaliate (field −0x80 > 0) and lacks ABILITY_RANGED_RETALIATE: × 1.1, last.
        u.RetaliationsLeft = 1;
        Assert.Equal(H5.Core.Numerics.X87.Mul(k0, 1.1f), CombatValue.ExeBonus(b, u));
        u.RetaliationsLeft = 0;
        // Being gated (effect 0x9f): × (1 − min(ceil((1 − ATB) · full turn) / turn length, 3) / 6).
        b.AddEffect(u, new Effect { Id = Battle.GatedEffect, Positive = true, Dispellable = false });
        double turns = Math.Min(Math.Ceiling(b.FullTurnTime(u)) / b.SpellTurnLength(), 3);
        Assert.Equal((float)((1 - turns / 6) * k0), CombatValue.ExeBonus(b, u), 5);
        u.Atb = 0.75;
        float k75 = CombatValue.ExeBonus(b, u);
        b.RemoveEffect(u, Battle.GatedEffect);
        turns = Math.Min(Math.Ceiling(0.25 * b.FullTurnTime(u)) / b.SpellTurnLength(), 3);
        Assert.Equal((float)((1 - turns / 6) * CombatValue.ExeBonus(b, u)), k75, 5);
        // Forgetfulness on a stack that can shoot: × ((1 − f) + 1) / 2; fully forgotten it also cannot retaliate.
        var a = b.State.Units.First(x => x.Side == 1 && x.CreatureId == "CREATURE_ARCHER");
        Assert.True(b.CanShoot(a));
        a.Atb = 0;
        a.RetaliationsLeft = 1;
        float s0 = CombatValue.ExeBonus(b, a);
        b.AddEffect(a, new Effect { Id = "SPELL_FORGETFULNESS", Value = 0.5 });
        Assert.Equal(s0 * 0.75f, CombatValue.ExeBonus(b, a), 5);
        a.GetEffect("SPELL_FORGETFULNESS")!.Value = 1;
        Assert.Equal(s0 * 0.5f / 1.1f, CombatValue.ExeBonus(b, a), 5);
    }

    [Fact]
    public void BonusFactorHasTheChargeAndRuneTerms()   // FUN_00bfb4b0 00bfb5f9..00bfb6a4, FUN_00bfb3d0, FUN_0041a040, FUN_0041a250
    {
        static float Term(int left, int max) => H5.Core.Numerics.X87.Add(H5.Core.Numerics.X87.Div(H5.Core.Numerics.X87.Mul(left, 0.1f), max), 1f);
        // Horned Demon: SpellPoints1 = 1 (Explosion) and SpellPoints2 = 1 (the gating charge) in both data sets.
        var b = f.Duel("CREATURE_HORNED_DEMON", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var u = b.State.Units[0];
        u.Atb = 0;
        u.RetaliationsLeft = 0;
        Assert.Equal((1, 1, 1, 1), b.AiCharges(u));
        float full = CombatValue.ExeBonus(b, u);
        u.AbilityUses[Ab.Explosion] = 1;
        float spent1 = CombatValue.ExeBonus(b, u);
        u.AbilityUses[Ab.Gating] = 1;
        float spent2 = CombatValue.ExeBonus(b, u);
        Assert.Equal((1, 0, 1, 0), b.AiCharges(u));
        Assert.Equal(H5.Core.Numerics.X87.Mul(Term(1, 1), H5.Core.Numerics.X87.Mul(Term(1, 1), spent2)), full);
        Assert.Equal(H5.Core.Numerics.X87.Mul(Term(1, 1), spent2), spent1);
        // A stack without charges in its record (peasants) has no term; war machines and heroes have no creature interface.
        Assert.Equal((0, 0, 0, 0), b.AiCharges(b.State.Units[1]));

        // Runes: a Fortress stack holds every rune of its hero's book; a usable one counts 3 of 3, × (1 + 0.1 · share).
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_DEFENDER", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_PEASANT", 10) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        foreach (var hh in s.Heroes) { hh.Specialization = ""; hh.Artifacts.Clear(); hh.Perks.Clear(); hh.Spells.Clear(); }
        var rb = new Battle(f.Db, s);
        var d = s.Units.First(x => x.Side == 0 && x.CreatureId == "CREATURE_DEFENDER");
        var h = s.Heroes[0];
        h.Resources = null;
        d.RetaliationsLeft = 0;   // the × 1.1 retaliation term comes after the rune term
        Assert.Equal(0f, rb.AiRuneShare(d));
        float none = CombatValue.ExeBonus(rb, d);
        h.Spells.Add("SPELL_RUNE_OF_CHARGE");
        Assert.Equal(1f, rb.AiRuneShare(d));
        Assert.Equal(H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Add(H5.Core.Numerics.X87.Mul(1f, 0.1f), 1f), none), CombatValue.ExeBonus(rb, d));
        // Used up (one use without Strong Rune): state 3, nothing.
        h.AbilityUses["SPELL_RUNE_OF_CHARGE:" + d.Id] = 1;
        Assert.Equal(0f, rb.AiRuneShare(d));
        // Strong Rune: a re-activation is state 1 (1 of 3); a rune already used this turn state 2 (1 of 3).
        h.Perks.Add(Sk.StrongRune);
        Assert.Equal(1, rb.AiRuneState(h, d, f.Db.Spell("SPELL_RUNE_OF_CHARGE")!));
        Assert.Equal(H5.Core.Numerics.X87.Div(1, 3), rb.AiRuneShare(d));
        // A rune the army cannot pay for: state 3.
        h.Resources = new int[7];
        Assert.Equal(3, rb.AiRuneState(h, d, f.Db.Spell("SPELL_RUNE_OF_CHARGE")!));
        // Not a Fortress stack: no runes in its list.
        Assert.Equal(0f, rb.AiRuneShare(s.Units.First(x => x.Side == 1 && x.CreatureId == "CREATURE_PEASANT")));
    }

    [Fact]
    public void ShortCombatSkipsDistantWarMachinesAndCopies()   // FUN_008d4330 (think +0x1b7, FUN_008d0440, FUN_00b3d3f0)
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_PEASANT", 10, 1, new Cell(2, 5), new Cell(9, 5));
        var u = b.State.Units[0];
        var e = b.State.Units[1];
        Assert.False(OriginalBattleAI.ShortCombatSkip(b, u, e, true, true));    // a plain creature is never skipped
        e.IsClone = e.CopyFlag = true;                                          // a Phantom copy: vf 0x58 set
        Assert.True(OriginalBattleAI.ShortCombatSkip(b, u, e, true, true));
        Assert.True(OriginalBattleAI.ShortCombatSkip(b, u, e, true, false));
        Assert.False(OriginalBattleAI.ShortCombatSkip(b, u, e, false, true));  // only while the combat is short
        e.Pos = new Cell(3, 5);                                                 // adjacent: kept
        Assert.False(OriginalBattleAI.ShortCombatSkip(b, u, e, true, true));
    }

    [Fact]
    public void AShortCombatGivesNoShotAtACopyEvenNextToIt()   // FUN_008d3950 0x008d39c7 (think +0x1b7, FUN_008d0440)
    {
        var b = f.Duel("CREATURE_ARCHER", 10, "CREATURE_PEASANT", 10, 1, new Cell(2, 5), new Cell(3, 5));
        var e = b.State.Units[1];
        Assert.False(OriginalBattleAI.ShotSkip(e, true));    // a plain creature
        e.IsClone = e.CopyFlag = true;
        Assert.True(OriginalBattleAI.ShotSkip(e, true));     // adjacent or not: no exemption in the shot loop
        Assert.False(OriginalBattleAI.ShotSkip(e, false));   // only while the combat is short
    }

    [Fact]
    public void BonusFactorFollowsTheExeTerms()   // FUN_00bfb4b0 (00e12f10 0.1, 00e12f18 0.05, 00e87cf4 1/6, 00e2f798 5, 00e87cf0 13)
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var u = b.State.Units[0];
        u.Atb = 0;
        u.RetaliationsLeft = 0;   // the retaliation term (vf 0x1e4) has its own test
        float k0 = CombatValue.ExeBonus(b, u);
        // Without luck or morale: clamp(initiative, 2, 30) · 0.1 · (1 + 0.05 · (speed − 5)) · (0.95 + 0.1 · ATB).
        // Each step chopped (x87 under _PC_24 | _RC_CHOP, 00bfb4b0).
        float expect = H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Mul(Math.Max(2f, Math.Min(H5.Core.Numerics.X87.Chop(b.InitiativeOf(u)), 30f)), 1f), 0.1f);
        expect = H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Add(H5.Core.Numerics.X87.Mul(b.SpeedOf(u) - 5, 0.05f), 1f), expect);
        expect = H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Sub(1f, 0.05f), expect);
        Assert.Equal(0, b.MoraleOf(u));
        Assert.Equal(0, b.LuckOf(u));
        Assert.Equal(expect, k0);
        u.Atb = 1;
        Assert.Equal((float)((0.1f + 1.0 - 0.05f) * (expect / (float)(1.0 - 0.05f))), CombatValue.ExeBonus(b, u), 5);
        u.Atb = 0;
        // Disabled time above 0.1 turns: × (1 − min(t, 5) / 6); 0.1 or less: unchanged.
        b.AddEffect(u, new Effect { Id = "SPELL_BLIND", Remaining = 2 });
        Assert.Equal(H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Sub(1f, H5.Core.Numerics.X87.Mul(2f, 1f / 6f)), k0), CombatValue.ExeBonus(b, u), 6);   // the exe applies it first, before the initiative term (chops differ in the last bit)
        u.GetEffect("SPELL_BLIND")!.Remaining = 9;
        Assert.Equal(H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Sub(1f, H5.Core.Numerics.X87.Mul(5f, 1f / 6f)), k0), CombatValue.ExeBonus(b, u), 6);   // the exe applies it first, before the initiative term (chops differ in the last bit)
        u.GetEffect("SPELL_BLIND")!.Remaining = 0.1;
        Assert.Equal(k0, CombatValue.ExeBonus(b, u));
    }

    [Fact]
    public void FlatExtrasAreZeroAndTheHeroPartStopsAtTurnThree()   // FUN_00bfba50 (unit vf 0x84 null), FUN_00bfbe50 00bfc00e..00bfc08b
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        Assert.Equal(0, CombatValue.Of(b, 0).My.Extra);
        // n = trunc(time + 1): above 2 (from the third turn) the hero part is not computed.
        b.State.Time = 2.0;
        Assert.Equal(0, CombatValue.Of(b, 0).My.HeroPotential);
    }

    [Fact]
    public void TheHeroPartIsTheArmysFieldDamage()   // FUN_0085b4a0: owned, active Land Mines / Fire Walls / storms
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        Assert.Equal(0, CombatValue.Of(b, 0).My.HeroPotential);
        b.State.Fields.Add(new FieldObject { Kind = "MINE", Side = 0, Damage = 50 });
        b.State.Fields.Add(new FieldObject { Kind = "FIREWALL", Side = 0, Damage = 30, Remaining = 2 });
        b.State.Fields.Add(new FieldObject { Kind = "FIREWALL", Side = 0, Damage = 99, Remaining = 0 });   // expired
        b.State.Fields.Add(new FieldObject { Kind = "STORM", Side = 1, Damage = 40 });                    // the enemy's
        b.State.Fields.Add(new FieldObject { Kind = "SNARE", Side = 0, Damage = 7 });                     // not a type 0 / 3 / 5
        Assert.Equal(80, CombatValue.FieldDamage(b, 0));
        Assert.Equal(80, CombatValue.Of(b, 0).My.HeroPotential);
        b.State.Time = 1.0;   // n = 2
        Assert.Equal(40, CombatValue.Of(b, 0).My.HeroPotential);
    }

    [Fact]
    public void ExpertCelestialShieldDoublesAndBloodRageAddsHealth()   // 00bfbc97 (00e15a94 2.0), FUN_00a5b780 at 00bfbcf3
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_ARCHER", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var u = b.State.Units[0];
        int hp = (int)u.TotalHealth;
        b.AddEffect(u, new Effect { Id = "SPELL_CELESTIAL_SHIELD", Remaining = 3, Mastery = Mastery.Expert });
        Assert.Equal((int)(hp * 2f), (int)CombatValue.Of(b, 0).My.Health);
        b.State.Units[0].Effects.Clear();
        // Blood Rage: needs the army's hero; without one, nothing.
        u.RagePoints = 100;
        Assert.Equal((0, 0f), b.AiBloodRageHealth(u));
    }

    [Fact]
    public void OnlyTheCatapultIsLeftOutOfTheCategoriesAndCopiesOutOfTroops()   // 00bfba50: vf 0x7c record +0x1c == 2; [8] vf 0x58
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var v0 = CombatValue.Of(b, 0).My;
        b.State.Units[0].IsClone = b.State.Units[0].CopyFlag = true;
        var v1 = CombatValue.Of(b, 0).My;
        Assert.Equal(0, v1.TroopsHealth);
        Assert.Equal(1, v1.Health);
        Assert.True(v0.TroopsHealth > 0);
    }

    [Fact]
    public void CelestialShieldAndDeflectArrowsRaiseHealth()   // FUN_00bfba50 00bfbc97..00bfbcef (00e239bc 1.25), 00bfbd58..00bfbdb4
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_ARCHER", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var u = b.State.Units[0];
        int hp = (int)u.TotalHealth;
        Assert.Equal(hp, (int)CombatValue.Of(b, 0).My.Health);
        b.AddEffect(u, new Effect { Id = "SPELL_CELESTIAL_SHIELD", Remaining = 3 });
        Assert.Equal((int)(hp * 1.25f), (int)CombatValue.Of(b, 0).My.Health);
        u.Effects.Clear();
        // Deflect Arrows: ((1 − s) + s / (1 − g)) · hp · hp, s = the enemy's shooter share (all archers: 1).
        b.AddEffect(u, new Effect { Id = "SPELL_DEFLECT_ARROWS", Remaining = 3, Value = 0.5 });
        Assert.Equal(1f, CombatValue.ShooterShare(b, 1));
        Assert.Equal(CombatValue.Fistp((1.0 - 1f + 1.0 / (1.0 - 0.5f) * 1f) * hp * hp), (int)CombatValue.Of(b, 0).My.Health);
    }

    [Fact]
    public void StrikeAndReturnCountsAsShooterAgainstAMeleeArmy()   // FUN_00a2f8f0 (enemy army) + FUN_00a2f130 in FUN_00bfba50
    {
        var witch = f.Db.Creatures.Values.First(c => c.Abilities.Contains(Ab.StrikeAndReturn) && c.Abilities.Contains(Ab.NoEnemyRetaliation));
        var b = f.Duel(witch.Id, 5, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        Assert.True(CombatValue.NoRangedThreat(b, 1));
        var v = CombatValue.Of(b, 0).My;
        Assert.True(v.ShooterDamage > 0);
        Assert.Equal(0, v.WalkerDamage + v.FlyerDamage);
        // Against an army that shoots, the stack is a walker / flyer again.
        var b2 = f.Duel(witch.Id, 5, "CREATURE_ARCHER", 20, 1, new Cell(2, 5), new Cell(9, 5));
        Assert.False(CombatValue.NoRangedThreat(b2, 1));
        Assert.Equal(0, CombatValue.Of(b2, 0).My.ShooterDamage);
    }

    [Fact]
    public void HeroSpellPotentialIsTheBestDamageSpell()   // FUN_00bfa360(10, 0) for the army's hero (FUN_00bfbe50 00bfc182)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Army = new() { new ArmySlot("CREATURE_IMP", 50) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        var b = new Battle(f.Db, s);
        var h = s.Heroes[0];
        h.Spells.Clear();
        h.Wands.Clear();
        h.Spells.Add("SPELL_MAGIC_ARROW");
        var sp = f.Db.Spell("SPELL_MAGIC_ARROW")!;
        int cost = b.HeroManaCost(h, sp);
        Assert.True(cost > 0);
        h.Mana = cost - 1;   // no cast (mana / cost < 1)
        Assert.Equal(0, b.AiSpellPotential(null, h));
        int dmg = (int)b.SpellBaseDamage(sp, sp, b.HeroMastery(h, sp), b.HeroSpellPower(h, sp));
        h.Mana = cost * 3;   // three casts: 3 · dmg / 10
        Assert.Equal(3 * dmg / 10, b.AiSpellPotential(null, h));
        h.Mana = cost * 40;  // capped at 10 casts
        Assert.Equal(dmg, b.AiSpellPotential(null, h));
        Assert.Equal(dmg, (int)CombatValue.Of(b, 0).My.SpellPotential);
    }

    [Fact]
    public void ACasterArmyCountsAsRanged()   // FUN_00a2f710: shoots (vf 0x1e0) or FUN_00bfa4f0 = FUN_00bfa360(10, 0) ≥ 1
    {
        var caster = f.Db.Creatures.Values.First(c => c.Shots <= 0 && !c.Abilities.Contains(Ab.StrikeAndReturn)
            && c.KnownSpells.Any(k => Battle.SpellDamageSpells.Contains(k.Spell) && k.Spell != "SPELL_ABILITY_EXPLOSION"));
        var b = f.Duel(caster.Id, 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var u = b.State.Units[0];
        Assert.True(b.AiSpellPotential(u, null) >= 1);
        Assert.True(OriginalBattleAI.AllRanged(b, 0, false));
        u.Mana = 0;   // no cast left: a plain walker
        Assert.Equal(0, b.AiSpellPotential(u, null));
        Assert.False(OriginalBattleAI.AllRanged(b, 0, false));
    }

    [Fact]
    public void ApproachPlannerCutsAtOwnStacksAndCountsTurns()   // FUN_008d0720(0xfc, 0, 1, 0), FUN_00c536f0 modes 0 / 1 / 2
    {
        // A speed 4 walker: the stock Footman; MMH55's Footman has speed 5, its Swordsman 4.
        string walker = DataFixture.Pick("CREATURE_FOOTMAN", "CREATURE_SWORDSMAN");
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot(walker, 10), new ArmySlot("CREATURE_PEASANT", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
            1, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, s);
        var u = s.Units.First(x => x.CreatureId == walker);
        var own = s.Units.First(x => x.Side == 0 && x.Id != u.Id);
        var enemy = s.Units.First(x => x.Side == 1);
        u.Pos = new Cell(0, 5); own.Pos = new Cell(3, 5); enemy.Pos = new Cell(s.Width - 1, 0);
        // The whole-path map ignores our own stacks: the straight line passes through (3, 5).
        var map = OriginalBattleAI.WholePath(b, u);
        Assert.Equal(6, map.Dist[new Cell(3, 5)]);
        Assert.Equal(20, map.Dist[new Cell(10, 5)]);
        int B = 2 * b.SpeedOf(u);
        Assert.Equal(8, B);
        // Mode 0 (this turn only) fails beyond B; mode 2 keeps the whole path (Turns (B + cost − 1) / B − 1 = 2).
        Assert.Null(OriginalBattleAI.PlanMove(b, u, new Cell(10, 5), 0, map));
        Assert.Equal(new OriginalBattleAI.MovePlan(new Cell(2, 5), 2), OriginalBattleAI.PlanMove(b, u, new Cell(10, 5), 2, map));
        // Mode 1: stop cells path[e..k] = (2,5) (3,5) (4,5) (the pieces of B from the end start at 2; k = 4 cells within B),
        // no danger there → the later of the ties (4, 5); then the cut before our own stack at (3, 5).
        Assert.Equal(new OriginalBattleAI.MovePlan(new Cell(2, 5), 2), OriginalBattleAI.PlanMove(b, u, new Cell(10, 5), 1, map));
        own.Pos = new Cell(0, 0);
        Assert.Equal(new OriginalBattleAI.MovePlan(new Cell(4, 5), 2), OriginalBattleAI.PlanMove(b, u, new Cell(10, 5), 1, map));
        // Within B: the whole path, no turns; the own cell fails.
        Assert.Equal(new OriginalBattleAI.MovePlan(new Cell(4, 5), 0), OriginalBattleAI.PlanMove(b, u, new Cell(4, 5), 0, map));
        Assert.Null(OriginalBattleAI.PlanMove(b, u, u.Pos, 1, map));
    }

    [Fact]
    public void ApproachStopsWhereTheEnemyCannotStrikeThisTurn()   // FUN_00c53640 → FUN_00c53310 (walker branch)
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_PEASANT", 10, 1, new Cell(0, 5), new Cell(0, 0));
        var u = b.State.Units[0];
        var t = b.State.Units[1];
        int sp = b.SpeedOf(t);
        t.Pos = new Cell(5 + sp, 5);   // reaches (5, 5) next to (4, 5), not (4, 5)'s left neighbour cells around (3, 5)
        var cells = new List<Cell> { new(2, 5), new(3, 5), new(4, 5) };
        var (_, max) = b.DamageRangeOf(t);
        int d = (int)((float)t.Count * (float)max);
        Assert.Equal(new[] { 0, 0, d }, OriginalBattleAI.Danger(b, u, cells));
        Assert.Equal(new Cell(3, 5), OriginalBattleAI.StopCell(b, u, cells));   // lowest score, the later one on ties
    }

    [Fact]
    public void CombatLengthDistanceMovesTheLargeStackOnlyOnTheGreaterSide()   // FUN_00b3c870 (0x00b3c8ab..0x00b3c8fb)
    {
        var b = f.Duel("CREATURE_GRIFFIN", 1, "CREATURE_PEASANT", 1, 1, new Cell(0, 0), new Cell(0, 0));
        var big = b.State.Units[0];
        var small = b.State.Units[1];
        Assert.Equal(2, big.Size);
        Assert.Equal(7, OriginalBattleAI.ExeDistance(small, new Cell(0, 0), small, new Cell(3, 1)));   // min + 2·max
        Assert.Equal(8, OriginalBattleAI.ExeDistance(big, new Cell(5, 0), small, new Cell(0, 0)));     // a right of b: a.x − 1
        Assert.Equal(10, OriginalBattleAI.ExeDistance(big, new Cell(0, 0), small, new Cell(5, 0)));    // a left of b: unchanged
        Assert.Equal(8, OriginalBattleAI.ExeDistance(small, new Cell(0, 0), big, new Cell(5, 0)));     // b right of a: b.x − 1
        Assert.Equal(10, OriginalBattleAI.ExeDistance(small, new Cell(5, 0), big, new Cell(0, 0)));
    }

    [Fact]
    public void CombatLengthFightRoundsUseIntegerShares()   // FUN_00b393a0 0x00b3961d..0x00b396fb (x87 chop)
    {
        // Round 1: 50 / 100 = 0 → the enemy keeps its 30 damage; health 100 → 50 / 70. Round 2: 50 / 50 = 1 → enemy damage 0,
        // enemy health 0: two rounds, won.
        Assert.Equal((true, 2), OriginalBattleAI.FightRounds(50, 30, 100, 100));
        Assert.Equal((false, 1), OriginalBattleAI.FightRounds(10, 200, 100, 1000));
        Assert.Equal((true, 20), OriginalBattleAI.FightRounds(1, 1, 1000, 1000));   // at most 20 rounds
        Assert.Equal((false, 0), OriginalBattleAI.FightRounds(1, 1, 0, 1000));
    }

    [Fact]
    public void AShortCombatMakesNoGuardOrBlockMoves()   // FUN_00a30460 (settings +0xa3 = length < 3) → think +0x1b7, FUN_008d64e0
    {
        // 100 peasants next to 5: no moves, the first round kills (75 damage vs 16 health) → length 1, short.
        var b = f.Duel("CREATURE_PEASANT", 100, "CREATURE_PEASANT", 5, 1, new Cell(5, 5), new Cell(6, 5));
        Assert.Equal((true, 1), OriginalBattleAI.CombatLength(b, 0, CombatValue.Of(b, 0)));
        Assert.True(OriginalBattleAI.ShortCombat(b, 0, CombatValue.Of(b, 0)));
        // 20 against 20: 16 damage (with the ×1.1 retaliation bonus term) vs 62 health a side (63 · chop(1 / factor) = 62.99…) → four rounds, not short (MMH55: 8 HP Peasants, 17 damage, 163 health — its DamageDecrease).
        var even = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(5, 5), new Cell(6, 5));
        var v = CombatValue.Of(even, 0);
        Assert.Equal((DataFixture.Pick(16, 17), DataFixture.Pick(62, 163)), (v.My.DamageMeasure(v.Enemy), OriginalBattleAI.HealthMeasure(v.My)));
        Assert.Equal((true, DataFixture.Pick(4, 10)), OriginalBattleAI.CombatLength(even, 0, v));
        var far = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(0, 0), new Cell(11, 9));
        Assert.False(OriginalBattleAI.ShortCombat(far, 0, CombatValue.Of(far, 0)));
    }

    [Fact]
    public void StormFieldDamageOfEnemyStacksIsAddedToOurDamage()   // FUN_00bfbe50 → FUN_00bfa610 / FUN_0085c2c0 (type 5 = CArenaStorm 00e91e6c)
    {
        // Type 5 among the combat objects is the storm field (vf 0 = 00c99620 → 5; the moat is type 1, 008b1e10), its vf 0x1c
        // (00c993a0 = FUN_0097d600) the storm's damage; × 2 for a shooter; the moat adds nothing.
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_FOOTMAN", 30) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 30) } },
            3, skipTactics: true, siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        var b = new Battle(f.Db, s);
        var archer = s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_ARCHER");
        var footman = s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_FOOTMAN");
        footman.Pos = s.Siege!.Moat.First(c => b.Fits(footman, c));
        Assert.Equal(0, CombatValue.Of(b, 1).My.Additive);                       // the moat is not type 5
        s.Fields.Add(new FieldObject { Id = 900, Kind = "STORM", Side = 1, Cells = footman.CellsAt(footman.Pos).ToList(), Damage = 40 });
        Assert.Equal(40, CombatValue.Of(b, 1).My.Additive);
        s.Fields.Add(new FieldObject { Id = 901, Kind = "STORM", Side = 1, Cells = archer.CellsAt(archer.Pos).ToList(), Damage = 25 });
        Assert.Equal(40 + (b.CanShoot(archer) ? 50 : 25), CombatValue.Of(b, 1).My.Additive);
        Assert.Equal(0, CombatValue.Of(b, 0).My.Additive);                       // no defender in a storm
    }

    BattleState Siege(int footmen, out Battle b)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", footmen) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
            3, skipTactics: true, siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        b = new Battle(f.Db, s);
        return s;
    }

    [Fact]
    public void TheMoatIsIgnoredOnlyByAStrongAttackerBeforeAClosedGate()   // FUN_00a30460 settings +0xb4 → think +0x1c8
    {
        var s = Siege(1, out var b);
        var sg = s.Siege!;
        var fm = s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN");
        var pz = s.Units.First(u => u.CreatureId == "CREATURE_PEASANT");
        int m = sg.MoatDamage, hp = fm.MaxHealthCache;
        Assert.True(m > 0);
        void Count(Unit u, int total) { u.Count = (total + hp - 1) / hp; u.TopHealth = total - (u.Count - 1) * hp; }
        Count(fm, 4 * m);
        Assert.True(OriginalBattleAI.IgnoresMoat(b, fm));                    // attacker, gate standing and closed, h >= 4m
        Count(fm, 4 * m - 1);
        Assert.False(OriginalBattleAI.IgnoresMoat(b, fm));                   // h < 4m
        Count(fm, 40 * m);
        sg.Gate!.Destroyed = true;
        Assert.False(OriginalBattleAI.IgnoresMoat(b, fm));                   // the gate is down: 0 unless h > 40m
        Count(fm, 40 * m + 1);
        Assert.True(OriginalBattleAI.IgnoresMoat(b, fm));
        int phc = pz.MaxHealthCache;
        pz.Count = 40 * m / phc + 1; pz.TopHealth = phc;
        Assert.True(OriginalBattleAI.IgnoresMoat(b, pz));                    // a defender too, above 40m
        pz.Count = 1;
        Assert.False(OriginalBattleAI.IgnoresMoat(b, pz));
    }

    [Fact]
    public void TheMoatStopsTheAiMapAndTheSiegeApproachStopsBeforeIt()   // FUN_00b3cf30 / FUN_0085b370 (types 1 / 2), FUN_00b5f0d0 +0x10 = 2, FUN_008d4610
    {
        var s = Siege(1, out var b);
        var sg = s.Siege!;
        sg.Gate!.Destroyed = true;
        SiegeBuilder.RebuildObstacles(s);
        var fm = s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN");
        fm.Pos = new Cell(0, 3);                                                // a row the moat crosses (rows 6 / 7 are the gate's)
        var goal = new Cell(s.Width - 2, fm.Pos.Y);
        // Moat cells flag the map; the search enters them but does not go on (map +0x10 = 2).
        var free = b.AiPathMap(fm, true, false, true);
        var stopped = b.AiPathMap(fm, true, false, true, moatStop: true);
        Assert.Contains(sg.Moat, c => b.AiMoatFlag(fm, c));
        Assert.True(stopped.Dist.Keys.Count(c => b.AiMoatFlag(fm, c)) > 0);
        Assert.True(stopped.Dist.Count < free.Dist.Count);
        Assert.All(stopped.Dist.Keys.Where(c => stopped.Prev.TryGetValue(c, out _)), c => Assert.False(b.AiMoatFlag(fm, stopped.Prev[c]) && stopped.Prev[c] != fm.Pos));
        // FUN_008d4610: the siege attacker heads for (Width − 2, y) and its record stops on the last path cell before the moat.
        Assert.True(OriginalBattleAI.SiegeAttacker(b, 0));
        Assert.False(OriginalBattleAI.SiegeAttacker(b, 1));
        var path = new List<Cell>();
        Assert.NotNull(OriginalBattleAI.PlanMove(b, fm, goal, 2, free, false, path));
        int firstMoat = path.FindIndex(c => b.AiMoatFlag(fm, c));
        var rec = OriginalBattleAI.SiegeApproach(b, fm, 0);
        if (firstMoat > 1)
        {
            Assert.NotNull(rec);
            Assert.StartsWith("Move-no-attack", rec!.Label);
            var via = rec.Label.Split(' ')[^1].Split(',');
            int idx = path.IndexOf(new Cell(int.Parse(via[0]), int.Parse(via[1])));
            Assert.InRange(idx, 1, firstMoat - 1);
            Assert.Equal(2, rec.Priority);
        }
        else Assert.Fail("the path crosses no moat");
    }

    [StockFact]   // MMH55 sets UseDefendShootersMoves false on every difficulty row
    public void AStackNextToAShooterGuardsItAndStays()
   // FUN_00a2fa20(actor, 1) → think +0x1bd; FUN_008d58c0 tail (CDefendCreatureCmd 00e17db8, Turns 1), FUN_008a16b0
    {
        var st = CombatAiStats.Load(f.Db);
        var row = Enum.GetValues<AiDifficulty>().First(r => st.Difficulty[(int)r].UseDefendShootersMoves);
        (Battle B, Unit Footman) Setup(Cell footmanAt, Cell peasantAt)
        {
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 10), new ArmySlot("CREATURE_ARCHER", 60), new ArmySlot("CREATURE_PEASANT", 5) } },
                new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 2), new ArmySlot("CREATURE_PEASANT", 10) } },
                1, obstacles: Array.Empty<Cell>(), skipTactics: true);
            var b = new Battle(f.Db, s);
            var footman = s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN");
            footman.Pos = footmanAt;
            s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_ARCHER").Pos = new Cell(0, 5);
            s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_PEASANT").Pos = peasantAt;
            s.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_ARCHER").Pos = new Cell(7, 5);
            s.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_PEASANT").Pos = new Cell(11, 1);
            return (b, footman);
        }
        // Next to the archer: guards. Next to a peasant next to the archer: guards only inside the deployment columns.
        var (b1, f1) = Setup(new Cell(1, 5), new Cell(5, 9));
        Assert.True(OriginalBattleAI.GuardsShooter(b1, f1, true));
        var (b2, f2) = Setup(new Cell(1, 7), new Cell(1, 6));
        Assert.True(OriginalBattleAI.GuardsShooter(b2, f2, true));
        Assert.False(OriginalBattleAI.GuardsShooter(b2, f2, false));
        var (b3, f3) = Setup(new Cell(2, 7), new Cell(1, 6));
        Assert.True(b3.State.DeployColumns0 <= 2);
        Assert.False(OriginalBattleAI.GuardsShooter(b3, f3, true));                // (2, 7) is outside the two deployment columns
        // The guard gets the extra "Defend shooter" record: a defend command with Turns 1.
        b1.Begin();
        for (int i = 0; i < 50 && b1.State.Active != f1.Id; i++)
        {
            var la = b1.GetLegalActions();
            if (la == null) break;
            b1.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b1.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b1.SideToAct!.Value });
        }
        Assert.Equal(f1.Id, b1.State.Active);
        var ai = new OriginalBattleAI { RowOverride = row, HumanSides = new[] { false, false } };
        ai.Decide(b1, 0);
        var stay = Assert.Single(ai.LastCandidates, c => c.Label == "defend shooter (stay)");
        Assert.IsType<DefendCmd>(stay.Command);
        Assert.Equal(1, stay.Turns);
        Assert.False(b1.AiBloodRage(f1));
    }

    [Fact]
    public void TheSiegeDefenderOutShootingFromInsideTargetsOnlyEnemiesInTheTown()   // FUN_00a2f180 → think +0x1bc, 004dade0, FUN_00b3e1c0 → FUN_00b3de90
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 60), new ArmySlot("CREATURE_FOOTMAN", 10) } },
            3, skipTactics: true, siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        var b = new Battle(f.Db, s);
        var mine = s.Units.Where(u => u.Side == 1 && !u.IsObject && !u.IsWarMachine).ToList();
        Assert.All(mine, u => Assert.True(b.InsideTown(u.Pos)));
        var start = CombatValue.Of(b, 1);
        Assert.True(SideValue.OutShoots(start.My, start.Enemy));
        Assert.True(OriginalBattleAI.InsideTownOnly(b, 1, start));
        Assert.False(OriginalBattleAI.InsideTownOnly(b, 0, CombatValue.Of(b, 0)));   // never for the attacker
        var outCell = Enumerable.Range(0, s.Height).Select(y => new Cell(0, y)).First(c => !b.InsideTown(c) && b.Fits(mine[1], c));
        mine[1].Pos = outCell;                                                     // a defender outside the walls: army vf 0x12c
        Assert.False(OriginalBattleAI.InsideTownOnly(b, 1, CombatValue.Of(b, 1)));
    }

    [Fact]
    public void HypnotizedStacksCountByTheirTiming()   // FUN_00bfbe50 00bfbf29..00bfbf70 (effect +0x1c vs vf 0x180, unsigned)
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var u = b.State.Units[0];
        u.Atb = 0;
        // Hypnotized by side 1 for longer than the stack waits for its turn: it would act hypnotized.
        b.AddEffect(u, new Effect { Id = "SPELL_HYPNOTIZE", Remaining = 100, SourceSide = 1 });
        Assert.True(CombatValue.RemainingTicks(b, u.GetEffect("SPELL_HYPNOTIZE")!) > b.TimeToNextTurn(u));
        Assert.False(CombatValue.CountsFor(b, u, 0));   // own stack: left out
        Assert.True(CombatValue.CountsFor(b, u, 1));    // the hypnotizer's half: counted through the controller (vf 0x18)
        // The spell ends before the stack's turn: it is ours again.
        u.Effects.Clear();
        b.AddEffect(u, new Effect { Id = "SPELL_HYPNOTIZE", Remaining = 0.01, SourceSide = 1 });
        Assert.True(CombatValue.RemainingTicks(b, u.GetEffect("SPELL_HYPNOTIZE")!) < b.TimeToNextTurn(u));
        Assert.True(CombatValue.CountsFor(b, u, 0));
        Assert.False(CombatValue.CountsFor(b, u, 1));
        Assert.Equal(0, CombatValue.Of(b, 1).My.Health - (int)b.State.Units[1].TotalHealth);
    }

    [Fact]
    public void BerserkersCountUnlessTheyGoForTheValuedArmy()   // FUN_00bfbe50 00bfbf72..00bfbfb9, FUN_00bbbbc0(1)
    {
        var st = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 20), new ArmySlot("CREATURE_PEASANT", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 30) } },
            1, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, st);
        var mad = st.Units.First(u => u.Side == 0);
        var friend = st.Units.First(u => u.Side == 0 && u != mad);
        var enemy = st.Units.First(u => u.Side == 1);
        mad.Pos = new Cell(1, 5); friend.Pos = new Cell(2, 5); enemy.Pos = new Cell(12, 9);
        b.AddEffect(mad, new Effect { Id = "SPELL_BERSERK", Remaining = 3, SourceSide = 1 });
        Assert.Same(friend, b.BerserkTarget(mad));
        Assert.False(CombatValue.CountsFor(b, mad, 0));   // it would hit our own stack
        Assert.False(CombatValue.CountsFor(b, mad, 1));   // not the enemy's: owner 0, controller 0
        // Next to the enemy instead: it goes for side 1, so it counts for its owner and is left out of side 1's half.
        friend.Pos = new Cell(1, 0); enemy.Pos = new Cell(2, 5);
        Assert.Same(enemy, b.BerserkTarget(mad));
        Assert.True(CombatValue.CountsFor(b, mad, 0));
        Assert.False(CombatValue.CountsFor(b, mad, 1));
    }

    [Fact]
    public void ChanceToActCutsTheDamageOfStacksAboutToBeShot()   // FUN_00a30920, FUN_00a314c0 in FUN_00bfb880
    {
        // The enemy archers (side 0) come first in the unit list, so side 1's stacks see them; side 0 sees nothing.
        var b = f.Duel("CREATURE_ARCHER", 10, "CREATURE_PEASANT", 1, 1, new Cell(1, 5), new Cell(12, 5));
        var archer = b.State.Units[0];
        var peasant = b.State.Units[1];
        int d = b.ComputeDamage(archer, peasant, new Battle.Hit { Kind = AttackKind.Ranged, FixedRoll = -1 }, ranged: true);
        int per = (int)peasant.TotalHealth;
        int n = Enumerable.Range(1, 1000).First(c => !((double)(c * per) < X87.Mul(d, 0.9f)) && (double)(c * per) < X87.Mul(d, 1.5f));
        peasant.Count = n;
        Assert.Equal(d, b.ComputeDamage(archer, peasant, new Battle.Hit { Kind = AttackKind.Ranged, FixedRoll = -1 }, ranged: true));
        var t = ChanceToAct.Build(b, 1);
        Assert.Equal(0.5f, t.Of(peasant));   // k / n = 1, halved for a stack that cannot shoot: 1 − 0.5
        Assert.Equal(1f, t.Of(archer));
        Assert.Empty(ChanceToAct.Build(b, 0).Multipliers);
        var m = Contact.Build(b, 1);
        Assert.Equal((int)X87.Mul(CombatValue.ExpectedDamage(b, peasant, m), 0.5f), CombatValue.ExpectedDamage(b, peasant, m, t));
        // Too many peasants to fall to one volley (hp ≥ 1.5·d): a record with n = 1, k = 0 → 1.0.
        peasant.Count = n * 4;
        Assert.Equal(1f, ChanceToAct.Build(b, 1).Of(peasant));
        Assert.Single(ChanceToAct.Build(b, 1).Multipliers);
    }
    // Unit vf 0x58 (CCombatCreature +0xd8): the ctor 008ab890's 7th argument — FUN_00c56750 passes 1 for Phantom, Summon
    // Elementals, Gating, Balors and the death summons, 008abad0 (Conjure Phoenix, Avatar of Death) always 1. A copy-flagged
    // stack's health stays out of the troop health [8] (00bfba50) while it still counts in [6].
    [Fact]
    public void CopyFlagFollowsTheSummonConstructors()
    {
        var b = f.Duel("CREATURE_PEASANT", 20, "CREATURE_PEASANT", 20, 1, new Cell(2, 5), new Cell(9, 5));
        var before = CombatValue.Of(b, 0).My;
        var el = BattleSetup.AddCreature(f.Db, b.State, 0, "CREATURE_FIRE_ELEMENTAL", 5, new Cell(2, 8), summoned: true);
        Assert.True(el.CopyFlag);
        Assert.False(el.IsClone);
        var after = CombatValue.Of(b, 0).My;
        Assert.Equal(before.TroopsHealth, after.TroopsHealth);
        Assert.True(after.Health > before.Health);
        el.CopyFlag = false;
        Assert.True(CombatValue.Of(b, 0).My.TroopsHealth > before.TroopsHealth);
    }
}
