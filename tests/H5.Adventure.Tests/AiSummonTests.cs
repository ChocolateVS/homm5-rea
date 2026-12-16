using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The computer's Summon Creatures (docs/rules/AUDIT_AI.md, row "Summon Creatures"): 00869430 decides at the start of
/// a search, 00cdf570 answers the summon dialog: the town side buys (00cde4c0) when that summons more, the merge
/// 00cde140 with the summon flag moves the stacks without taking mana (00cdd180 only cuts each move to what the mana
/// pays) and charges the summon's movement once.
/// </summary>
[Collection("adv")]
public class AiSummonTests(Fixture f)
{
    static (Engine.Adventure G, HeroState H, TownState T) HeroAwayFromTown(Fixture f)
    {
        var g = f.NewGame("A2M13", 1);
        int me = g.Current.Index;
        var t = g.S.Towns.First(x => x.Owner == me);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me && !x.Garrisoned);
        if (h.InTown >= 0)
        {
            var e = g.EntranceOf(t);
            var off = g.ReachableCosts(h, 400).Keys.First(x => x != e && x != h.Pos && g.TownAt(x) == null && Math.Max(Math.Abs(x.X - e.X), Math.Abs(x.Y - e.Y)) <= 2);
            Assert.True(g.Apply(new MoveHeroCmd(h.Id, off) { Player = me }).Ok);
        }
        Assert.True(h.InTown < 0);
        t.Built["TB_DWELLING_1"] = Math.Max(1, t.Level("TB_DWELLING_1"));
        t.Available[0] = 30;
        g.Current.Purse[Purse.Gold] = 50000;
        h.MovePoints = h.MaxMovePoints;
        return (g, h, t);
    }

    static int Total(Stack?[] a) => a.Live().Sum(s => s.Count);

    [Fact]
    public void The_summon_answer_buys_in_town_and_moves_the_creatures_without_mana()
    {
        var (g, h, t) = HeroAwayFromTown(f);
        h.Mana = 3;
        int heroBefore = Total(h.Army), townBefore = Total(g.SummonSourceArmy(t)!), avail = t.Available[0];
        int move = h.MovePoints, cost = g.SummonMoveCost(h);
        new OriginalAdventureAI().SummonFromTownForTest(g, h, t);
        int bought = avail - t.Available[0];
        Assert.True(bought > 0, "the purchase path wins when it summons more");
        Assert.Equal(3, h.Mana);
        Assert.True(Total(h.Army) > heroBefore);
        Assert.Equal(heroBefore + townBefore + bought, Total(h.Army) + Total(g.SummonSourceArmy(t)!));
        Assert.Equal(move - cost, h.MovePoints);
    }

    [Fact]
    public void A_blocked_town_garrison_summons_nothing()
    {
        var (g, h, t) = HeroAwayFromTown(f);
        t.AiGarrisonBlocked = true;
        string hash = g.S.ComputeHash();
        new OriginalAdventureAI().SummonFromTownForTest(g, h, t);
        Assert.Equal(hash, g.S.ComputeHash());
    }

    [Fact]
    public void A_commander_casts_summon_creatures_when_the_trial_gains()
    {
        var (g, h, t) = HeroAwayFromTown(f);
        const string spell = Engine.Adventure.SpellSummonCreatures;
        if (!h.Spells.Contains(spell)) h.Spells.Add(spell);
        Assert.Contains(spell, g.BookSpells(h));
        int cast = g.AdventureSpellCost(h, spell);
        h.Mana = cast + 10;
        int heroBefore = Total(h.Army);
        Assert.Same(t, g.PortalTown(h));
        new OriginalAdventureAI().SummonStepForTest(g, h);
        Assert.Equal(10, h.Mana);
        Assert.True(Total(h.Army) > heroBefore);
    }
}
