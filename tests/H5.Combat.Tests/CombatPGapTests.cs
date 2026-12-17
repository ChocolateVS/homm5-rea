using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>combatP: the armies' killed-creature lists (army +0x44, 004db020 from 008a775a / 008a7abe).</summary>
[Collection("game")]
public class CombatPGapTests(GameDataFixture f)
{
    // exe 004db020: per (creature id, copy flag) the kills are added and the resurrected taken off; a pair that is not
    // listed goes to the end, an entry reaching 0 is erased (so a later kill of that creature is listed last).
    [Fact]
    public void KilledListAddsKillsTakesOffTheRaisedAndErasesAZeroEntry()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 30), new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 30) } }, 3, skipTactics: true);
        Assert.Null(s.Kills);   // kept only for a battle that goes back to the adventure map
        s.Kills = new[] { new List<KillRecord>(), new List<KillRecord>() };
        var b = new Battle(f.Db, s);
        b.Begin();
        var foot = s.Units.Where(u => u.Side == 0 && u.CreatureId == "CREATURE_FOOTMAN").ToList();
        var archer = s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_ARCHER");
        int hpF = foot[0].MaxHealthCache, hpA = archer.MaxHealthCache;

        b.DealDamage(foot[0], hpF * 3, -1, AttackKind.Spell, "TEST");
        b.DealDamage(archer, hpA * 2, -1, AttackKind.Spell, "TEST");
        b.DealDamage(foot[1], hpF, -1, AttackKind.Spell, "TEST");
        b.DealDamage(archer, 1, -1, AttackKind.Spell, "TEST");   // kills none: nothing is added
        Assert.Equal(new[] { ("CREATURE_FOOTMAN", 4, false), ("CREATURE_ARCHER", 2, false) }, s.Kills[0].Select(k => (k.Creature, k.Count, k.Copy)));
        Assert.Empty(s.Kills[1]);

        b.Heal(foot[0], hpF * 3, resurrect: true, "TEST");
        b.Heal(foot[1], hpF, resurrect: true, "TEST");
        Assert.Equal(new[] { ("CREATURE_ARCHER", 2, false) }, s.Kills[0].Select(k => (k.Creature, k.Count, k.Copy)));
        b.DealDamage(foot[1], hpF * 2, -1, AttackKind.Spell, "TEST");
        Assert.Equal(new[] { ("CREATURE_ARCHER", 2, false), ("CREATURE_FOOTMAN", 2, false) }, s.Kills[0].Select(k => (k.Creature, k.Count, k.Copy)));

        // The copy flag (unit vf 0x58) is part of the key.
        archer.CopyFlag = true;
        b.DealDamage(archer, hpA, -1, AttackKind.Spell, "TEST");
        Assert.Equal(("CREATURE_ARCHER", 1, true), s.Kills[0].Select(k => (k.Creature, k.Count, k.Copy)).Last());
        Assert.Equal(3, s.Kills[0].Count);

        var copy = s.Clone();
        Assert.Equal(s.ComputeHash(), copy.ComputeHash());
        Assert.NotSame(s.Kills[0][0], copy.Kills![0][0]);
    }

    (Battle b, BattleState s, Unit ghost) GhostDuel()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot("CREATURE_GHOST", 500) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        s.Units.RemoveAll(u => u.IsWarMachine);   // only the hero's own blow is looked at
        var b = new Battle(f.Db, s);
        return (b, s, s.Units.First(u => u.CreatureId == "CREATURE_GHOST"));
    }

    void ToHeroTurn(Battle b)
    {
        b.Begin();
        for (int i = 0; i < 50 && b.State.Active != Actor.Hero(0); i++)
        {
            var la = b.GetLegalActions();
            if (la == null) break;
            b.Apply(la.IsHero ? new WaitCmd(la.Actor) { Side = b.SideToAct!.Value } : new DefendCmd(la.Actor) { Side = b.SideToAct!.Value });
        }
        Assert.Equal(Actor.Hero(0), b.State.Active);
    }

    // exe FUN_00af2900 (CCombat vf 0x15c): counter +0xd0 above 1 → a hit and −1, below −1 → a miss and 1 (no draw);
    // else Random(100) < ChanceToMissToIncorporeal · 100, a miss counting up from max(counter, 0), a hit down from
    // min(counter, 0). The engine allowed three alike in a row and restarted the forced result's run at two.
    [Fact]
    public void IncorporealCounterForcesTheOtherResultAfterTwoAlike()
    {
        var (b, s, ghost) = GhostDuel();
        var rng = (s.Rng.S0, s.Rng.S1);
        s.IncorporealStreak = 2;
        Assert.False(b.IncorporealMiss(ghost));
        Assert.Equal(-1, s.IncorporealStreak);
        s.IncorporealStreak = -2;
        Assert.True(b.IncorporealMiss(ghost));
        Assert.Equal(1, s.IncorporealStreak);
        Assert.Equal(rng, (s.Rng.S0, s.Rng.S1));   // forced results draw nothing
        Assert.False(b.IncorporealMiss(s.Units.First(u => u.CreatureId == "CREATURE_FOOTMAN")));
        Assert.Equal(1, s.IncorporealStreak);

        s.IncorporealStreak = 0;
        int run = 0, misses = 0; bool? last = null;
        for (int i = 0; i < 4000; i++)
        {
            int before = s.IncorporealStreak;
            bool miss = b.IncorporealMiss(ghost);
            if (miss) misses++;
            run = miss == last ? run + 1 : 1;
            last = miss;
            Assert.InRange(run, 1, 2);
            if (Math.Abs(before) < 2)
                Assert.Equal(miss ? Math.Max(before, 0) + 1 : Math.Min(before, 0) - 1, s.IncorporealStreak);
        }
        Assert.InRange(misses, 1800, 2200);
    }

    // exe 008cf2ef: the hero's strike takes the incorporeal test first and a miss ends it; 0097df35..0097df4e: so does
    // Fist of Wrath (base spell 2) once its damage is not 0. The engine tested creature strikes only.
    [Fact]
    public void HeroStrikeAndFistOfWrathMissAnIncorporealStack()
    {
        // (Other stacks act after the hero within the same command, so the hero's own events are read.)
        static bool HeroMissed(ApplyResult r, Unit ghost) =>
            r.Events.Any(e => e is Missed { Reason: "incorporeal" } m && m.Attacker == Actor.Hero(0) && m.Target == ghost.Id);
        static bool HeroHurt(ApplyResult r, Unit ghost) =>
            r.Events.Any(e => e is Damaged d && d.Target == ghost.Id && (d.Source == Actor.Hero(0) || d.Kind == AttackKind.Spell));

        var (b, s, ghost) = GhostDuel();
        ToHeroTurn(b);
        s.IncorporealStreak = -2;   // the next test is a forced miss
        var r = b.Apply(new HeroAttackCmd(ghost.Id) { Side = 0 });
        Assert.True(r.Ok);
        Assert.True(HeroMissed(r, ghost));
        Assert.False(HeroHurt(r, ghost));

        (b, s, ghost) = GhostDuel();
        ToHeroTurn(b);
        s.IncorporealStreak = 2;   // a forced hit
        r = b.Apply(new HeroAttackCmd(ghost.Id) { Side = 0 });
        Assert.False(HeroMissed(r, ghost));
        Assert.True(HeroHurt(r, ghost));

        foreach (var (spell, misses) in new[] { ("SPELL_MAGIC_FIST", true), ("SPELL_MAGIC_ARROW", false) })
        {
            (b, s, ghost) = GhostDuel();
            var h = s.Heroes[0];
            if (!h.Spells.Contains(spell)) h.Spells.Add(spell);
            h.Mana = 500;
            ToHeroTurn(b);
            s.IncorporealStreak = -2;
            r = b.Apply(new CastSpellCmd(Actor.Hero(0), spell, ghost.Id) { Side = 0 });
            Assert.True(r.Ok);
            Assert.Equal(misses, HeroMissed(r, ghost));   // any other damage spell asks nothing
            Assert.Equal(!misses, HeroHurt(r, ghost));
        }
    }

    // exe 00c51240: a mine's SpellToCastOnFriend takes, for a rune, the owner's Fortress stacks 00419f00(stack, 0)
    // accepts — the rune's own test: Berserking 00c9d1a0 (count below the full count), Stunning 00c9d270 (not on the
    // stack yet) — and for another spell the stacks whose 0097d2a0 chance is below 100. The engine took every stack.
    [SkippableFact]
    public void MineFriendSpellsAskTheRunesOwnTestAndTheResistance()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_FOOTMAN", 30) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_DEFENDER", 30), new ArmySlot("CREATURE_AXE_FIGHTER", 30), new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_BLACK_DRAGON", 3) } },
            3, skipTactics: true, siege: new SiegeSetup { Town = "TOWN_FORTRESS", FortLevel = 2, TownLevel = 10, TownMaxLevel = 10 });
        var b = new Battle(f.Db, s);
        b.Begin();
        Unit U(string id) => s.Units.First(u => u.Side == 1 && u.CreatureId == id);
        var def = U("CREATURE_DEFENDER"); var axe = U("CREATURE_AXE_FIGHTER");
        Assert.Equal(Towns.Fortress, def.Town);

        Assert.Empty(b.MineFriendTargets("SPELL_RUNE_OF_BERSERKING"));   // nobody has lost a creature
        b.DealDamage(axe, axe.MaxHealthCache * 2, -1, AttackKind.Spell, "TEST");
        Assert.Equal(new[] { axe.Id }, b.MineFriendTargets("SPELL_RUNE_OF_BERSERKING").Select(u => u.Id));

        Assert.Equal(new[] { def.Id, axe.Id }, b.MineFriendTargets("SPELL_RUNE_OF_STUNNING").Select(u => u.Id));
        def.Effects.Add(new Effect { Id = Fx.RuneThunderclap, Actions = 1, Positive = true, Dispellable = false });
        Assert.Equal(new[] { axe.Id }, b.MineFriendTargets("SPELL_RUNE_OF_STUNNING").Select(u => u.Id));
        Assert.Equal(new[] { def.Id, axe.Id }, b.MineFriendTargets("SPELL_RUNE_OF_MAGIC_CONTROL").Select(u => u.Id));

        Require.That(f.Db.Spell("SPELL_ENCOURAGE") != null, "SPELL_ENCOURAGE");
        var friends = b.MineFriendTargets("SPELL_ENCOURAGE").Select(u => u.CreatureId).ToList();
        Assert.Contains("CREATURE_ARCHER", friends);
        Assert.Contains("CREATURE_DEFENDER", friends);
        Assert.DoesNotContain("CREATURE_BLACK_DRAGON", friends);   // immune to magic: 100
    }

    // exe 00985778..009857bd: the Wheel of Fortune effect 0x14c lasts FUN_004e57d0(0x14c, power, 0, 0) — case 0x14c is the
    // caster's power (vf 0x244) in turns, ticks = trunc(power · 00a2d700). The engine kept it to the battle's end.
    [Fact]
    public void WheelOfFortuneLastsTheCastersPowerInTurns()
    {
        var b = f.Duel("CREATURE_DJINN_VIZIER", 40, "CREATURE_PEASANT", 50, 1, new Cell(2, 5), new Cell(10, 5));
        b.Begin();
        var u = b.State.Units[0]; var t = b.State.Units[1];
        b.State.Active = u.Id;
        var r = b.Apply(new UseAbilityCmd(u.Id, Ab.LuckGambler) { Side = u.Side, TargetId = t.Id });
        Assert.True(r.Ok, r.Error);
        int power = Battle.CreatureSpellPower(40, Math.Max(1, u.WeeklyGrowth));
        Assert.True(power > 1);
        var fx = b.State.Units[1].Effects.Single(e => e.Id == "FX_WHEEL_OF_FORTUNE");
        // The time to the next unit's turn has already come off it.
        Assert.True(fx.Remaining <= power && fx.Remaining > power - 1, $"{fx.Remaining} of {power}");
    }

    // exe 0097f610 case 0x14c: the Wheel of Fortune prediction's duration = 004e57d0(0x14c, power) / 00a2d700, the turns
    // the ability gives the effect (before any time passes).
    [Fact]
    public void WheelOfFortunePredictionIsTheEffectsTurns()
    {
        var b = f.Duel("CREATURE_DJINN_VIZIER", 40, "CREATURE_PEASANT", 50, 1, new Cell(2, 5), new Cell(10, 5));
        b.Begin();
        var u = b.State.Units[0];
        var p = b.PredictLuckGambler(u.Id);
        Assert.Equal("DURATION", p?.Kind);
        int power = Battle.CreatureSpellPower(40, Math.Max(1, u.WeeklyGrowth));
        Assert.True(p!.Turns <= power && p.Turns > power - 0.01, $"{p.Turns} of {power}");
    }

    // exe FUN_00862800 (008628a4..008628d6) and the unique-summon info's byte +0x30 (health getter 004bcd60): the caster's
    // vf 0x10 → vf 0xc is the opposing hero, vf 0 → vf 0x318 = FUN_00b5abe0 its worn count of artifact 0x5d
    // (ARTIFACT_RING_OF_UNSUMMONING, put-on switch 00b5a410) — worn, the elementals' number and the phoenix's health
    // are halved (C division; the number at least 1). The engine had no such effect.
    [SkippableFact]
    public void TheOpposingRingOfUnsummoningHalvesSummons()
    {
        Battle Make()
        {
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = { new ArmySlot("CREATURE_FOOTMAN", 10) } },
                new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = { new ArmySlot("CREATURE_PEASANT", 20) } },
                7, skipTactics: true, arena: "Grass_Big_01");
            foreach (var h in s.Heroes) { h.Specialization = ""; h.Artifacts.Clear(); h.Perks.Clear(); }
            return new Battle(f.Db, s);
        }
        var el = f.Db.Spell("SPELL_SUMMON_ELEMENTALS")!;
        int n = Battle.SummonElementalsCount(el, Mastery.Basic, 13, null);   // 9 in 3.1, 16 in MMH 5.5
        Assert.True(n > 2);
        Assert.Equal(n / 2, Battle.SummonElementalsCount(el, Mastery.Basic, 13, null, halved: true));
        Assert.Equal(1, Battle.SummonElementalsCount(el, Mastery.Basic, 0, null));
        Assert.Equal(1, Battle.SummonElementalsCount(el, Mastery.Basic, 0, null, halved: true));   // 0 → 1

        var a = Make();
        Assert.False(a.SummonsHalved(0));
        a.State.Heroes[0].Artifacts.Add("ARTIFACT_RING_OF_UNSUMMONING");   // the caster's own ring does nothing
        Assert.False(a.SummonsHalved(0));
        Assert.True(a.SummonsHalved(1));

        var sp = f.Db.Spell("SPELL_CONJURE_PHOENIX");
        Require.That(sp != null && f.Db.ConjuredPhoenix != null, "no Conjure Phoenix record in this data set");
        int Phoenix(bool ring)
        {
            var b = Make();
            if (ring) b.State.Heroes[1].Artifacts.Add("ARTIFACT_RING_OF_UNSUMMONING");
            b.Begin();
            b.ResolveSpell(Actor.Hero(0), 0, sp!, Mastery.Expert, 10, null, null, fromHero: true);
            return b.State.Units.Single(u => u.Side == 0 && u.Summoned && u.Alive).MaxHealthCache;
        }
        int full = Phoenix(false);
        Assert.True(full > 1);
        Assert.Equal(full / 2, Phoenix(true));
    }
    // exe: the units' constructor draws (00a73e70) come in creation order — 00c56b90 makes a hero and then its war
    // machines by type (attacker first; in a town the buildings 008543c0, the defender and the Guard Post 00853f90
    // before the attacker), and 004dc0d0 makes the attacker's, then the defender's stacks from the last record to the first.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetUpDrawsFollowTheCreationOrder(bool siege)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = { new ArmySlot("CREATURE_FOOTMAN", 30), new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_PEASANT", 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = { new ArmySlot("CREATURE_PEASANT", 30), new ArmySlot("CREATURE_FOOTMAN", 5) } },
            5, skipTactics: true,
            siege: siege ? new SiegeSetup { Town = "TOWN_FORTRESS", FortLevel = 3, GuardPostDefenders = 25 } : null);
        foreach (var h in s.Heroes) { h.Perks.Remove("HERO_SKILL_QUICKNESS_OF_MIND"); h.Specialization = "HERO_SPEC_NONE"; }
        var rng = s.Clone().Rng;
        var b = new Battle(f.Db, s);
        b.CtorDraws();

        static int Type(Unit u) => u.CreatureId switch { "WAR_MACHINE_BALLISTA" => 1, "WAR_MACHINE_CATAPULT" => 2, "WAR_MACHINE_FIRST_AID_TENT" => 3, _ => 4 };
        var order = new List<(string What, Func<double> Atb)>();
        void Hero(int side)
        {
            if (s.Heroes[side].Present) order.Add(($"hero {side}", () => s.Heroes[side].Atb));
            foreach (var m in s.Units.Where(u => u.Side == side && u.IsWarMachine).OrderBy(Type)) order.Add((m.CreatureId, () => m.Atb));
        }
        void Stacks(int side)
        {
            foreach (var u in s.Units.Where(u => u.Side == side && u.Kind == UnitKind.Creature && !u.GuardPost && !u.Removed).Reverse())
                order.Add(($"{side} {u.CreatureId}", () => u.Atb));
        }
        if (siege)
        {
            foreach (var o in s.Units.Where(u => u.IsObject)) order.Add((o.CreatureId, () => o.Atb));
            Hero(1);
            var post = s.Units.Where(u => u.GuardPost).ToList();
            Assert.Single(post);
            order.Add(("guard post", () => post[0].Atb));
            Hero(0);
        }
        else { Hero(0); Hero(1); }
        Stacks(0);
        Stacks(1);
        Assert.Equal(s.Units.Count(u => !u.Removed) + s.Heroes.Count(h => h.Present), order.Count);
        // a tower's draw is taken, then 00bfe590 sets its ATB by type (00bfea53..00bfea88): BIG 0.99, RIGHT 0.98, LEFT 0.97
        static double? TowerAtb(string what) => what switch
        {
            "SIEGE_BIG_TOWER" => BitConverter.Int32BitsToSingle(0x3f7d70a4), "SIEGE_RIGHT_TOWER" => BitConverter.Int32BitsToSingle(0x3f7ae148),
            "SIEGE_LEFT_TOWER" => BitConverter.Int32BitsToSingle(0x3f7851ec), _ => null,
        };
        foreach (var (what, atb) in order)
        {
            double drawn = rng.RangeX87(0f, 0.25f);
            Assert.True((TowerAtb(what) ?? drawn) == atb(), what);
        }
        Assert.Equal(rng.NextU64(), s.Rng.NextU64());   // nothing else is drawn
    }

    // exe 004bc0b0: a creature's speed with its hero counts the worn Boots of Swiftness (0x39, +1 each) and
    // Whispering Rings (0x41, −1 each, 00ca6680), the sum clamped at 0.
    [Fact]
    public void BootsOfSwiftnessAndTheWhisperingRingChangeTheArmysSpeed()
    {
        int Speed(int side, params string[] worn)
        {
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
                new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } }, 3, skipTactics: true, arena: "Grass_Big_01");
            s.Heroes[0].Perks.Clear();
            s.Heroes[0].Artifacts.Clear();
            s.Heroes[0].Artifacts.AddRange(worn);
            var u = BattleSetup.AddCreature(f.Db, s, side, "CREATURE_FOOTMAN", 10, new Cell(5, 5), summoned: false);
            return new Battle(f.Db, s).SpeedOf(u);
        }
        int plain = Speed(0);
        Assert.Equal(plain, Speed(1));
        Assert.Equal(plain + 1, Speed(0, "ARTIFACT_BOOTS_OF_SWIFTNESS"));
        Assert.Equal(plain - 1, Speed(0, "ARTIFACT_WISPERING_RING"));
        Assert.Equal(plain, Speed(0, "ARTIFACT_BOOTS_OF_SWIFTNESS", "ARTIFACT_WISPERING_RING"));
        Assert.Equal(plain - 2, Speed(0, "ARTIFACT_WISPERING_RING", "ARTIFACT_WISPERING_RING"));
        Assert.Equal(plain, Speed(1, "ARTIFACT_WISPERING_RING"));   // the wearer's own army only
        Assert.Equal(0, Speed(0, Enumerable.Repeat("ARTIFACT_WISPERING_RING", plain + 3).ToArray()));
        // perk 0x8d adds its point inside the clamp: with the sum below 0 the speed stays 0
        int Fast(params string[] worn)
        {
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
                new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } }, 3, skipTactics: true, arena: "Grass_Big_01");
            s.Heroes[0].Perks.Clear();
            s.Heroes[0].Perks.Add("HERO_SKILL_FAST_AND_FURIOUS");
            s.Heroes[0].Artifacts.Clear();
            s.Heroes[0].Artifacts.AddRange(worn);
            var u = BattleSetup.AddCreature(f.Db, s, 0, "CREATURE_FOOTMAN", 10, new Cell(5, 5), summoned: false);
            return new Battle(f.Db, s).SpeedOf(u);
        }
        Assert.Equal(plain + 1, Fast());
        Assert.Equal(0, Fast(Enumerable.Repeat("ARTIFACT_WISPERING_RING", plain + 3).ToArray()));
        Assert.Equal(1, Fast(Enumerable.Repeat("ARTIFACT_WISPERING_RING", plain).ToArray()));
    }

    // exe 008547a0 / 00856a80: an adventure battle's arena comes from the average block of its ground type's
    // CombatArenaTypes entry (0xb → 6, 0xc → 7, 0xd → 8, 0xe → 9, else → 1 outside 0..9), the water list when the water
    // kind asks for it and it has entries, one battle-RNG draw over the entries (none for a single entry).
    [Fact]
    public void AdventureArenaComesFromTheGroundTypesTableEntry()
    {
        var table = f.Db.ArenaTable;
        foreach (var (ground, entry) in new[] { (0, 0), (1, 1), (2, 2), (3, 3), (4, 4), (5, 5), (9, 9), (10, 1), (0xb, 6), (0xc, 7), (0xd, 8), (0xe, 9), (0xf, 1), (-1, 1) })
        {
            if (entry >= table.TerrainCount) continue;
            foreach (int water in new[] { 0, 1, 2 })
            {
                var kind = water == 1 ? CombatArenaTable.Kind.Water : water == 2 ? CombatArenaTable.Kind.DeepWater : CombatArenaTable.Kind.New;
                var list = table.Arenas(entry, CombatArenaTable.Size.Average, kind);
                if (list.Count == 0) list = table.Arenas(entry, CombatArenaTable.Size.Average);
                var rng = new Rng(17);
                var copy = new Rng(17);
                var got = BattleSetup.TableArena(f.Db, rng, new ArenaGround(ground, water));
                if (list.Count == 0) { Assert.Null(got); continue; }
                Assert.Equal(list[copy.Next(list.Count)], got);
                Assert.Equal(copy.NextU64(), rng.NextU64());
            }
        }
        // every non-null entry of the table (96: 18 inline scenes, the rest scene files under
        // Scenes/CombatArenas and GameMechanics/CombatArenaTypes) names an arena the database holds, with its terrain heights
        int entries = 0;
        for (int t = 0; t < table.TerrainCount; t++)
        foreach (var size in new[] { CombatArenaTable.Size.Small, CombatArenaTable.Size.Average, CombatArenaTable.Size.Large })
        foreach (var k in new[] { CombatArenaTable.Kind.New, CombatArenaTable.Kind.Water, CombatArenaTable.Kind.DeepWater })
            foreach (var a in table.Arenas(t, size, k))
            {
                entries++;
                Assert.True(f.Db.Arenas.TryGetValue(a, out var def), a);
                Assert.NotNull(def!.Heights);
            }
        // (the stock 3.1 data lacks the Grass_Small_01 / _02 and RMG_Dwarf_01 / _02 scene files: 92 there)
        Assert.Equal(f.Db.Arenas.ContainsKey("RMG_Dwarf_01") ? 96 : 92, entries);
        // the orc entries draw their GameMechanics/CombatArenaTypes scenes (Lava_Big_01 there is not Scenes' Lava_Big_01)
        Assert.Equal(new[] { "Orkish_Medium1", "Orkish_Medium2", "Orkish_Medium3" }.Select(n => $"GameMechanics/CombatArenaTypes/{n}.xdb"),
            table.Arenas(8, CombatArenaTable.Size.Average));
        Assert.Contains("GameMechanics/CombatArenaTypes/Lava_Big_01.xdb", table.Arenas(4, CombatArenaTable.Size.Large));
        Assert.Contains("Lava_Big_01", table.Arenas(4, CombatArenaTable.Size.Average));
        Assert.Contains("Subterra_big_02", table.Arenas(5, CombatArenaTable.Size.Average));
        var orc = BattleSetup.Create(f.Db, new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 5) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 5) } }, 9, skipTactics: true, ground: new ArenaGround(0xd, 0));
        Assert.Contains(orc.Arena, table.Arenas(8, CombatArenaTable.Size.Average));
        Assert.Equal(8, orc.Terrain);
        var s = BattleSetup.Create(f.Db, new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 5) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 5) } }, 9, skipTactics: true, ground: new ArenaGround(4, 0));
        Assert.Contains(s.Arena, table.Arenas(4, CombatArenaTable.Size.Average));
    }
}
