using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>A stack's shot against H5_Game.exe: the strike 00a673c0, Warding Arrows 00a5b000, the shot spent 008a0ab0.</summary>
[Collection("game")]
public class AuditShotTests(GameDataFixture f)
{
    Battle Shooters(string shooter, int count, int peasants, ulong seed, HeroInstance? hero = null)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = hero, Army = { new ArmySlot(shooter, count) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", peasants), new ArmySlot("CREATURE_FOOTMAN", 50) } },
            seed, obstacles: Array.Empty<Cell>(), skipTactics: true);
        var b = new Battle(f.Db, s);
        b.Begin();
        s.Active = s.Units.First(u => u.Side == 0 && u.CreatureId == shooter).Id;
        return b;
    }

    static (Unit a, Unit t) Pair(Battle b) => (b.State.Units.First(u => u.Side == 0 && u.Kind == UnitKind.Creature), b.State.Units.First(u => u.CreatureId == "CREATURE_PEASANT"));

    /// <summary>
    /// exe 00a5b000 has no test of the target's life (the strike's damage is still queued when it runs): the Warding
    /// Arrows roll is made for the arrow that kills as well.
    /// </summary>
    [Fact]
    public void WardingArrowsRollOnAShotThatKills()
    {
        string id = f.Db.Creatures.Values.First(c => c.Abilities.Contains(Ab.WardingArrows)).Id;
        int procs = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var b = Shooters(id, 60, 1, seed);
            var (a, t) = Pair(b);
            a.Abilities.Remove(Ab.DoubleShot);
            var r = b.Apply(new ShootCmd(a.Id, t.Id) { Side = 0 });
            Assert.True(r.Ok, r.Error);
            Assert.False(t.Alive);
            procs += r.Events.OfType<AbilityTriggered>().Count(e => e.Ability == Ab.WardingArrows && e.Target == t.Id);
        }
        Assert.InRange(procs, 1, 12);
    }

    /// <summary>
    /// exe 00a673c0: the damage of both arrows of a double shot is queued in the target loop and dealt afterwards (queue
    /// vf 8 = 008d7f40, which drops the second entry when the first killed), so the second arrow makes its rolls either
    /// way: the random numbers drawn are those of a double shot whose second arrow is the one that kills.
    /// </summary>
    [Fact]
    public void SecondArrowRollsWhenTheFirstKilled()
    {
        int compared = 0;
        for (ulong seed = 1; seed <= 12; seed++)
            {
                // The first arrow's damage against a stack it cannot kill gives the size it just fails to kill.
                var probe = Shooters("CREATURE_WOOD_ELF", 50, 5000, seed);
                var (pa, pt) = Pair(probe);
                int first = probe.Apply(new ShootCmd(pa.Id, pt.Id) { Side = 0 }).Events.OfType<Damaged>().First(e => e.Target == pt.Id).Damage;
                int peasants = first / pt.MaxHealthCache + 1;
                var whole = Shooters("CREATURE_WOOD_ELF", 50, peasants, seed);
                var (a, t) = Pair(whole);
                Assert.Contains(Ab.DoubleShot, a.Abilities);
                var r = whole.Apply(new ShootCmd(a.Id, t.Id) { Side = 0 });
                Assert.True(r.Ok, r.Error);
                // Both arrows landed and the second one killed.
                if (t.Alive || r.Events.OfType<Damaged>().Count(e => e.Target == t.Id && e.Source == a.Id) != 2) continue;

                var one = Shooters("CREATURE_WOOD_ELF", 50, 1, seed);
                var (a1, t1) = Pair(one);
                var r1 = one.Apply(new ShootCmd(a1.Id, t1.Id) { Side = 0 });
                Assert.True(r1.Ok, r1.Error);
                Assert.False(t1.Alive);
                Assert.Single(r1.Events.OfType<Damaged>(), e => e.Target == t1.Id && e.Source == a1.Id);   // the dropped entry deals and logs nothing
                Assert.Equal((whole.State.Rng.S0, whole.State.Rng.S1, whole.State.Rng.S2, whole.State.Rng.S3),
                    (one.State.Rng.S0, one.State.Rng.S1, one.State.Rng.S2, one.State.Rng.S3));
                compared++;
            }
        Assert.True(compared >= 3, $"only {compared} seeds had the second arrow kill");
    }

    /// <summary>
    /// exe 008a0ab0 (unit vf 0x214, once per missile): no shot is spent when the side's hero has vf 0x320 (00b5ac00,
    /// hero +0x244) above 0 — the worn count of artifact 0x5f, the Treeborn Quiver (00b5a410 case 0x5f).
    /// </summary>
    [Fact]
    public void TreebornQuiverSpendsNoShots()
    {
        if (StockTables.EnumValue(f.Fs, "ArtifactEffect", Battle.TreebornQuiver) is { } v) Assert.Equal(0x5f, v);
        var preset = f.Db.DuelPresets[0].Hero;
        foreach (bool quiver in new[] { false, true })
        {
            var hero = new HeroInstance { Shared = preset.Shared, Level = 1 };
            if (quiver) hero.Artifacts.Add(Battle.TreebornQuiver);
            var b = Shooters("CREATURE_ARCHER", 20, 500, 3, hero);
            var (a, t) = Pair(b);
            int before = a.Shots;
            Assert.True(b.Apply(new ShootCmd(a.Id, t.Id) { Side = 0 }).Ok);
            Assert.Equal(quiver ? before : before - 1, a.Shots);
        }
    }

    /// <summary>
    /// exe 00a759b0 (the war machine's vf 0x214, vtable 00e70594): the Ballista spends a shot per missile unless its side
    /// has an Ammo Cart (side vf 0xfc(4)) or its hero wears the Treeborn Quiver; the strike's event carries the attack
    /// kind (0 for a plain shot).
    /// </summary>
    [Fact]
    public void BallistaSpendsNoShotBesideAnAmmoCart()
    {
        var preset = f.Db.DuelPresets[0].Hero;
        foreach (var (cart, quiver) in new[] { (false, false), (true, false), (false, true) })
        {
            var hero = new HeroInstance { Shared = preset.Shared, Level = 1, Ballista = true, AmmoCart = cart };
            if (quiver) hero.Artifacts.Add(Battle.TreebornQuiver);
            var s = BattleSetup.Create(f.Db,
                new ArmySetup { Hero = hero, Army = { new ArmySlot("CREATURE_FOOTMAN", 20) } },
                new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 5000) } },
                3, obstacles: Array.Empty<Cell>(), skipTactics: true);
            var b = new Battle(f.Db, s);
            b.Begin();
            var ballista = s.Units.First(u => u.Side == 0 && u.CreatureId == "WAR_MACHINE_BALLISTA");
            var t = s.Units.First(u => u.CreatureId == "CREATURE_PEASANT");
            s.Active = ballista.Id;
            int before = ballista.Shots;
            var r = b.Apply(new ShootCmd(ballista.Id, t.Id) { Side = 0 });
            Assert.True(r.Ok, r.Error);
            int strikes = r.Events.OfType<AttackStarted>().Count(e => e.Attacker == ballista.Id);
            Assert.True(strikes >= 1);
            Assert.All(r.Events.OfType<AttackStarted>(), e => Assert.Equal(0, e.Special));
            Assert.Equal(cart || quiver ? before : before - strikes, ballista.Shots);
        }
    }

    /// <summary>
    /// exe 00a6b710: a missile takes the higher arc when its shooter and its target are on different sides of the town
    /// wall — not the arrow towers (kind 4), not a stack with ABILITY_MAGIC_ATTACK (0x33), never outside a siege.
    /// </summary>
    [Fact]
    public void ShotAcrossTheTownWallTakesTheHigherArc()
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_FOOTMAN", 30) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30), new ArmySlot("CREATURE_FOOTMAN", 30) } },
            3, skipTactics: true, siege: new SiegeSetup { Town = "TOWN_HEAVEN", FortLevel = 3, TownLevel = 10, TownMaxLevel = 10 });
        var b = new Battle(f.Db, s);
        var outside = s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_ARCHER");
        var outside2 = s.Units.First(u => u.Side == 0 && u.CreatureId == "CREATURE_FOOTMAN");
        var inside = s.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_ARCHER");
        var inside2 = s.Units.First(u => u.Side == 1 && u.CreatureId == "CREATURE_FOOTMAN");
        Assert.False(b.InsideTown(outside.Pos));
        Assert.True(b.InsideTown(inside.Pos));
        Assert.True(b.ShotArcsOverTheWall(outside, inside));
        Assert.True(b.ShotArcsOverTheWall(inside, outside));
        Assert.False(b.ShotArcsOverTheWall(outside, outside2));
        Assert.False(b.ShotArcsOverTheWall(inside, inside2));
        outside.Abilities.Add(Ab.MagicAttack);
        Assert.False(b.ShotArcsOverTheWall(outside, inside));
        Assert.Equal(6f, Battle.WallShotArc);

        var field = Shooters("CREATURE_ARCHER", 20, 100, 3);
        var (a, t) = Pair(field);
        Assert.False(field.ShotArcsOverTheWall(a, t));
    }
}
