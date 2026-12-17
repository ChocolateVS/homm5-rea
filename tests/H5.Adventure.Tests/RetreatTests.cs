using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Adventure.Map;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>
/// Flee / surrender on the adventure map per H5_Game.exe: CanRetreat's tavern-town rule (004d9e20 reason 8),
/// CFinishCombat 00af64b0 (ransom, army) and the loser player's 004fe770 / 004fe890 → 004fe360 (the same hero
/// object into the player's tavern), rehired by 004fec50.
/// </summary>
[Collection("adv")]
public class RetreatTests(Fixture f)
{
    /// <summary>A field battle: <c>mine</c> (current player's hero) against another player's hero.</summary>
    (Engine.Adventure G, HeroState Mine, HeroState Theirs) Setup(bool mineAttacks)
    {
        var g = f.NewGame();
        var mine = g.S.Heroes.First(h => h.Alive && h.Owner == g.Current.Index);
        var theirs = g.S.Heroes.First(h => h.Alive && h.Owner != g.Current.Index && h.Owner >= 0);
        var (att, def) = mineAttacks ? (mine, theirs) : (theirs, mine);
        g.S.Battle = new PendingBattle
        {
            AttackerHero = att.Id, DefenderHero = def.Id, DefenderObject = -1, Where = def.Pos,
            DefenderArmy = def.Army.Live().Select(s => new Stack(s.Creature, s.Count)).ToList(),
        };
        return (g, mine, theirs);
    }

    static List<ArmySlot> Slots(params (string, int)[] s) => s.Select(x => new ArmySlot(x.Item1, x.Item2)).ToList();
    static int Gold(Engine.Adventure g, int player) => g.S.Players.First(p => p.Index == player).Purse[Purse.Gold];

    // 004d9e20 reason 8: the loop over the army's player's towns (player vf 0xc4) for one with TB_TAVERN (town vf 0x34(4)).
    [Fact]
    public void RetreatNeedsATownWithATavern()
    {
        var (g, mine, theirs) = Setup(mineAttacks: true);
        foreach (var t in g.S.Towns.Where(t => t.Owner == mine.Owner)) t.Built["TB_TAVERN"] = 0;
        var t0 = g.S.Towns.First(t => t.Owner == theirs.Owner);
        t0.Built["TB_TAVERN"] = 1;
        var state = g.CreatePendingBattle(3);
        Assert.True(state.NoTavernTown[0]);
        Assert.False(state.NoTavernTown[1]);
        var b = new H5.Combat.Battle(g.Core, state);
        Assert.Equal(8, b.RetreatRefusal(0, surrender: false));
        Assert.Equal(8, b.RetreatRefusal(0, surrender: true));
        Assert.Equal(0, b.RetreatRefusal(1, surrender: false));
    }

    // 00af64b0 case 3: the ransom (half the surviving army's gold value) is paid at once, loser − cost, winner + cost;
    // the army is kept; 004fe360: the same hero object goes into the loser's own tavern; 004fec50 rehires it.
    [Fact]
    public void DefenderSurrendersPaysRansomAndWaitsInHisTavern()
    {
        var (g, mine, theirs) = Setup(mineAttacks: false);   // I defend and surrender
        mine.Level = 9; mine.Experience = 12345;
        mine.Artifacts.Add("SHACKLES_OF_WAR");
        var survivors = Slots(("CREATURE_PEASANT", 10), ("CREATURE_ARCHER", 3));
        long cost = (10L * g.Core.Creatures["CREATURE_PEASANT"].Cost.Gold + 3L * g.Core.Creatures["CREATURE_ARCHER"].Cost.Gold) / 2;
        g.Current.Purse[Purse.Gold] = 5000;
        int theirGold = Gold(g, theirs.Owner);
        Array.Fill(g.Current.Tavern, null);
        var r = g.Apply(new ResolveBattleCmd(0, theirs.Army.Live().Select(s => new ArmySlot(s.Creature, s.Count)).ToList(), survivors)
        { Player = g.Current.Index, EndReason = "surrender" });
        Assert.True(r.Ok, r.Error);
        Assert.False(mine.Alive);
        Assert.Equal(2, mine.Retreat);
        Assert.True(theirs.Alive);
        Assert.Equal(5000 - cost, g.Current.Purse[Purse.Gold]);
        Assert.Equal(theirGold + cost, Gold(g, theirs.Owner));
        Assert.Equal(mine.DefId, g.Current.Tavern[0]);
        Assert.Equal(13, mine.Army.Live().Sum(s => s.Count));

        // Hiring it back brings the same hero: level, experience, artifacts and the kept army.
        var town = g.S.Towns.First(t => t.Owner == g.Current.Index);
        town.Built["TB_TAVERN"] = 1;
        foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Pos == g.EntranceOf(town))) h.Pos = new Tile(0, 0, h.Pos.Floor);
        g.Current.Purse[Purse.Gold] = 100000;
        int heroes = g.S.Heroes.Count;
        var hire = g.Apply(new HireHeroCmd(town.Object, Array.IndexOf(g.TownTavernOffers(g.Current, town), mine.DefId)) { Player = g.Current.Index });
        Assert.True(hire.Ok, hire.Error);
        Assert.Equal(heroes, g.S.Heroes.Count);
        Assert.True(mine.Alive);
        Assert.Equal(0, mine.Retreat);
        Assert.Equal(9, mine.Level);
        Assert.Equal(12345, mine.Experience);
        Assert.Contains("SHACKLES_OF_WAR", mine.Artifacts);
        Assert.Equal(13, mine.Army.Live().Sum(s => s.Count));
    }

    // 00af64b0 case 3 with less gold than the ransom: the loser ends at 0, the winner still gets the whole cost.
    [Fact]
    public void RansomStopsTheLoserAtZeroGold()
    {
        var (g, mine, theirs) = Setup(mineAttacks: true);
        var survivors = Slots(("CREATURE_ARCHER", 20));
        long cost = 20L * g.Core.Creatures["CREATURE_ARCHER"].Cost.Gold / 2;
        g.Current.Purse[Purse.Gold] = 10;
        int theirGold = Gold(g, theirs.Owner);
        Assert.True(g.Apply(new ResolveBattleCmd(1, survivors, new()) { Player = g.Current.Index, EndReason = "surrender" }).Ok);
        Assert.Equal(0, g.Current.Purse[Purse.Gold]);
        Assert.Equal(theirGold + cost, Gold(g, theirs.Owner));
    }

    // 00af64b0 case 2: a fleeing attacker loses his army (0045a590) and pays nothing; 004fe770 -> vf 0x1d8 = 00b52e00
    // -> vf 0x1f0(false) leaves him one creature of his town's tier-1 base; 004fe360 takes the first free tavern slot,
    // a random one when both are taken.
    [Fact]
    public void AttackerFleesWithOneCreatureIntoHisTavern()
    {
        var (g, mine, theirs) = Setup(mineAttacks: true);
        int gold = g.Current.Purse[Purse.Gold];
        g.Current.Tavern[0] = "X"; g.Current.Tavern[1] = null;
        Assert.True(g.Apply(new ResolveBattleCmd(1, Slots(("CREATURE_ARCHER", 5)), new()) { Player = g.Current.Index, EndReason = "fled" }).Ok);
        Assert.False(mine.Alive);
        Assert.Equal(1, mine.Retreat);
        Assert.Equal(new[] { (g.StartArmyBases(mine.Town)[1], 1) }, mine.Army.Live().Select(s => ((string?)s.Creature, s.Count)));
        Assert.Equal(gold, g.Current.Purse[Purse.Gold]);
        Assert.Equal(mine.DefId, g.Current.Tavern[1]);
        Assert.Contains(mine.DefId, g.S.HeroPool);
    }

    // CCombat +0xf5 (00af19a0 from the winner's army vf 0xe8): a mutual destruction's winner gets no rewards 00af5b80
    // (no kill counters) and his hero leaves as fled (00af6680 → world vf 0xf8 = 00996900); the experience stays.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMutualDestructionsWinnerFleesWithoutRewards(bool winnerDefeated)
    {
        var (g, mine, theirs) = Setup(mineAttacks: true);
        Array.Fill(g.Current.Tavern, null);
        long exp = mine.Experience;
        var r = g.Apply(new ResolveBattleCmd(0, new(), new()) { Player = g.Current.Index, EndReason = "army destroyed", WinnerDefeated = winnerDefeated });
        Assert.True(r.Ok, r.Error);
        Assert.False(theirs.Alive);
        Assert.True(mine.Experience > exp);
        Assert.Equal(!winnerDefeated, mine.Alive);
        Assert.Equal(winnerDefeated, mine.Kills.Count == 0);
        if (winnerDefeated)
        {
            Assert.Equal(1, mine.Retreat);
            Assert.Contains(r.Events.OfType<HeroRemoved>(), e => e.HeroId == mine.Id && e.Reason == "fled");
        }
    }

    // The retreating side can be the defender: the attacker wins, the defender is not "defeated" (no +500, kept hero).
    [Fact]
    public void FleeingDefenderIsNotKilled()
    {
        var (g, mine, theirs) = Setup(mineAttacks: false);
        Array.Fill(g.Current.Tavern, null);
        var r = g.Apply(new ResolveBattleCmd(0, theirs.Army.Live().Select(s => new ArmySlot(s.Creature, s.Count)).ToList(), new())
        { Player = g.Current.Index, EndReason = "fled" });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(1, mine.Retreat);
        Assert.Contains(mine.DefId, g.Current.Tavern);
        Assert.Contains(r.Events.OfType<HeroRemoved>(), e => e.HeroId == mine.Id && e.Reason == "fled");
    }
    /// <summary>
    /// 00b52cd0 sets the hold flag (hero +0x200) on flight; 004fd6b0 keeps a held hero through the weekly release; the
    /// flag clears when his player gets the turn (00998060 → vf 0x1e4).
    /// </summary>
    [Fact]
    public void ARetreatedHeroIsKeptByTheWeeklyRefillUntilHisPlayersTurn()
    {
        var (g, mine, theirs) = Setup(mineAttacks: true);
        var tp = g.S.Players.First(p => p.Index == theirs.Owner);
        Array.Fill(tp.Tavern, null);
        var r = g.Apply(new ResolveBattleCmd(0, mine.Army.Live().Select(s => new ArmySlot(s.Creature, s.Count)).ToList(), new())
        { Player = g.Current.Index, EndReason = "fled" });
        Assert.True(r.Ok, r.Error);
        Assert.True(theirs.TavernHold);
        Assert.Contains(theirs.DefId, tp.Tavern);
        // The last player of the day ends his turn on day 7: the first player's holds clear, then the week's release runs.
        g.S.CurrentPlayer = g.S.Players.FindLastIndex(g.GetsTurn);
        Assert.NotEqual(tp, g.S.Players.First(g.GetsTurn));
        g.S.Day = 7;
        Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.Equal(8, g.S.Day);
        Assert.Contains(theirs.DefId, tp.Tavern);
        while (g.Current != tp) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.False(theirs.TavernHold);
    }

    /// <summary>MakeHeroReturnToTavernAfterDeath(name, 1, 1) puts the name in the pool's keep set (00ce7d20, +0x60): 004fd6b0 keeps it.</summary>
    [Fact]
    public void TheKeepSetSurvivesTheWeeklyRelease()
    {
        var g = f.NewGame();
        var p = g.S.Players.First(g.GetsTurn);
        var kept = p.Tavern[0]!;
        var other = p.Tavern[1]!;
        g.ScriptTavernReturnAfterDeath(kept, true, true);
        g.ScriptTavernReturnAfterDeath(other, true, false);
        Assert.Contains(kept, g.S.TavernKeepAfterDeath);
        Assert.DoesNotContain(other, g.S.TavernKeepAfterDeath);
        Assert.Contains(other, g.S.TavernReturnAfterDeath);
        g.S.CurrentPlayer = g.S.Players.FindLastIndex(g.GetsTurn);
        g.S.Day = 7;
        Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.Equal(kept, p.Tavern[0]);
        g.ScriptTavernReturnAfterDeath(kept, false, true);
        Assert.DoesNotContain(kept, g.S.TavernKeepAfterDeath);
        Assert.DoesNotContain(kept, g.S.TavernReturnAfterDeath);
    }

    // 004fe770 / 004fe890: a hero in his player's reserve list (player +0x4c, vf 0x168) skips 004fe360 — only 004fe000
    // runs, so he enters neither the pool nor a tavern; DeployReserveHero (004fedf0) puts the same hero back. A death
    // (004fe5b0) of a reserve hero does not return him to the pool (vf 0x24 only when not in the reserve).
    [Fact]
    public void AReserveHeroThatFleesStaysInTheReserve()
    {
        var (g, mine, theirs) = Setup(mineAttacks: true);
        var reserve = g.Map.Players[mine.Owner].ReserveHeroes;
        reserve.Add(mine.DefId);
        try
        {
            mine.Level = 7;
            g.Current.Tavern[0] = null; g.Current.Tavern[1] = null;
            g.S.HeroPool.Remove(mine.DefId);
            Assert.True(g.Apply(new ResolveBattleCmd(1, Slots(("CREATURE_ARCHER", 5)), new()) { Player = g.Current.Index, EndReason = "fled" }).Ok);
            Assert.False(mine.Alive);
            Assert.Equal(1, mine.Retreat);
            Assert.DoesNotContain(mine.DefId, g.Current.Tavern);
            Assert.DoesNotContain(mine.DefId, g.S.HeroPool);

            int heroes = g.S.Heroes.Count;
            var back = g.ScriptDeployHero(g.Core.Heroes[mine.DefId], mine.Owner, new Tile(1, 1, 0));
            Assert.Same(mine, back);
            Assert.Equal(heroes, g.S.Heroes.Count);
            Assert.True(mine.Alive);
            Assert.Equal(0, mine.Retreat);
            Assert.Equal(7, mine.Level);

            g.S.Battle = new PendingBattle
            {
                AttackerHero = mine.Id, DefenderHero = theirs.Id, DefenderObject = -1, Where = theirs.Pos,
                DefenderArmy = theirs.Army.Live().Select(s => new Stack(s.Creature, s.Count)).ToList(),
            };
            Assert.True(g.Apply(new ResolveBattleCmd(1, new(), theirs.Army.Live().Select(s => new ArmySlot(s.Creature, s.Count)).ToList()) { Player = g.Current.Index }).Ok);
            Assert.False(mine.Alive);
            Assert.DoesNotContain(mine.DefId, g.S.HeroPool);
        }
        finally { reserve.Remove(mine.DefId); }
    }

    // 004fe360 places only a hero of the pool's list +0x48 (the pool build 00ce8220: the map's AvailableHeroes, else
    // HEROES_ANY, less ScenarioHero heroes not made rollable) or of the return set; any other only leaves the player.
    [Fact]
    public void AHeroOutsideThePoolListIsNotPlacedInTheTavern()
    {
        var (g, mine, theirs) = Setup(mineAttacks: true);
        var av = g.Map.AvailableHeroes;
        var saved = av.ToList();
        av.Clear(); av.Add(theirs.DefId);
        try
        {
            g.Current.Tavern[0] = null; g.Current.Tavern[1] = null;
            Assert.True(g.Apply(new ResolveBattleCmd(1, Slots(("CREATURE_ARCHER", 5)), new()) { Player = g.Current.Index, EndReason = "fled" }).Ok);
            Assert.False(mine.Alive);
            Assert.DoesNotContain(mine.DefId, g.Current.Tavern);
        }
        finally { av.Clear(); av.AddRange(saved); }
    }
}
