using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat.Tests;

/// <summary>combatO: the exe float range everywhere (008c04e0), the moat / mine fields (00c515c0, 00c518c0, 0085c7f0)
/// and the health history refresh (008a8260 / 008a8390).</summary>
[Collection("game")]
public class CombatOGapTests(GameDataFixture f)
{
    (Battle b, BattleState s, Unit walker) Siege(string town, string attacker = "CREATURE_FOOTMAN", int count = 30)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Army = { new ArmySlot(attacker, count) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_ARCHER", 30) } },
            3, skipTactics: true, siege: new SiegeSetup { Town = town, FortLevel = 2, TownLevel = 10, TownMaxLevel = 10 });
        var b = new Battle(f.Db, s);
        b.Begin();
        return (b, s, s.Units.First(u => u.Side == 0 && u.CreatureId == attacker));
    }

    [Fact]
    public void MineEntriesNeverRepeatOnNeighbouringTilesAndOneEntryDrawsNothing()   // 0085c7f0
    {
        var tiles = Enumerable.Range(0, 40).Select(i => new Cell(i % 7, i / 7)).ToList();
        var rng = new Rng(11);
        var e = Battle.MineEntries(tiles, tiles, 6, rng);
        Assert.All(e, k => Assert.InRange(k, 0, 5));
        for (int i = 1; i < e.Count; i++) Assert.NotEqual(e[i - 1], e[i]);
        var quiet = new Rng(5);
        var before = (quiet.S0, quiet.S1, quiet.S2, quiet.S3);
        Assert.All(Battle.MineEntries(tiles, tiles, 1, quiet), k => Assert.Equal(0, k));
        Assert.Equal(before, (quiet.S0, quiet.S1, quiet.S2, quiet.S3));
    }

    [Fact]
    public void FortressAndAcademyMoatsAreMinesThatGoOffOnceAndSumTheirDamage()   // 0085c7f0, 0085bed0 / 0085b530, 00c51120, 00c52440
    {
        foreach (var town in new[] { "TOWN_FORTRESS", "TOWN_ACADEMY" })
        {
            var (b, s, walker) = Siege(town, count: 500);
            var sg = s.Siege!;
            Assert.Equal(sg.Moat.Count, sg.MineEntries.Count);
            var cells = sg.Moat.Where(c => s.At(c) == null).Take(2).ToList();
            int hp = walker.TotalHealth;
            b.EnterMoat(walker, cells);   // two mines at one step: one hit of both damages
            var hit = b._ev.OfType<Damaged>().Last(d => d.Target == walker.Id && d.By == "MOAT");
            Assert.Equal(2 * sg.MoatDamage, hit.Damage);
            Assert.Equal(cells, sg.SpentMines);
            hp = walker.TotalHealth;
            b.EnterMoat(walker, cells);   // spent: no damage, no spell
            Assert.Equal(hp, walker.TotalHealth);
            Assert.DoesNotContain(cells[0], b.ActiveMoatCells(sg));
        }
    }

    [Fact]
    public void APlainMoatStaysAndHitsAgain()   // CArenaMoat vf 0x2c = 00aa2e60 (nothing)
    {
        // 200 footmen: the side towers (present from fort level 1, 00855080) shoot before the hero's turn.
        var (b, s, walker) = Siege("TOWN_HEAVEN", count: 200);
        var sg = s.Siege!;
        Assert.Empty(sg.MineEntries);
        var c = sg.Moat.First(x => s.At(x) == null);
        int hp = walker.TotalHealth;
        b.EnterMoat(walker, new[] { c });
        b.EnterMoat(walker, new[] { c });
        Assert.Equal(hp - 2 * sg.MoatDamage, walker.TotalHealth);
        Assert.Contains(c, b.ActiveMoatCells(sg));
    }

    [Fact]
    public void OnlyTheCellsNewlyCoveredAtAStepCount()   // 0085bbf0: new minus old
    {
        var big = new Unit { Size = 2 };
        var got = Battle.NewCellsPerStep(big, new List<Cell> { new(0, 0), new(1, 0), new(1, 1) });
        Assert.Equal(new[] { new Cell(2, 0), new Cell(2, 1), new Cell(1, 2), new Cell(2, 2) }, got);
    }

    [Fact]
    public void ResurrectionPenaltyCutsTheTopCreatureAndBearRoarKeepsTheHistory()   // 008a8390 → 008a8260, 008a0f30
    {
        var (b, s, walker) = Siege("TOWN_HEAVEN");
        int max = walker.MaxHealthCache, count = walker.Count;
        Assert.Equal(max, b.MaxHealthOf(walker));
        Assert.Equal(0.99f, Battle.ResurrectionPenaltyAfter(0.9, 0.5));
        Assert.Equal(0f, Battle.ResurrectionPenaltyAfter(0, -1));
        walker.TopHealth = max;
        b.AddEffect(walker, new Effect { Id = H5.Combat.Fx.ResurrectionPenalty, Value = 0.25, Dispellable = false });
        int cut = Math.Max(1, (int)X87.Add(X87.Mul(max, X87.Sub(1f, 0.25f)), 0.5f));
        Assert.Equal(cut, walker.MaxHealthCache);
        Assert.Equal(count, walker.Count);
        Assert.Equal(cut, walker.TopHealth);   // the full top creature is cut to the new health, the count stays
        walker.Effects.Clear();
        walker.MaxHealthCache = max; walker.TopHealth = max - 3;
        b.AddEffect(walker, new Effect { Id = H5.Combat.Fx.BearRoar });
        Assert.Equal(count, walker.Count);
        Assert.Equal(max - 3, walker.TopHealth);   // no history entry: count and top as they were
        Assert.Equal(b.MaxHealthOf(walker), walker.MaxHealthCache);
    }

    [Fact]
    public void ErraticManaTakesTheExeRangeAndAChoppedProduct()   // 00bbf71d
    {
        for (int seed = 1; seed < 50; seed++)
        {
            var a = new Rng((ulong)seed); var c = new Rng((ulong)seed);
            int cost = 17 + seed;
            float r = c.RangeX87(0.6f, 0.9f);
            int want = Math.Max(0, Math.Min(cost - 1, (int)X87.Mul(r, cost)));
            Assert.Equal(want, SkillAuditH.ErraticManaSpend(cost, true, _ => true, a));
        }
    }
}
