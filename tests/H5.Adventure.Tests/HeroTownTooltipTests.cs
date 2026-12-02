using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// What the hero (00b584f0) and town (00cd57f0) hover tooltips reveal to a viewing player: allies (00a85030) see the
/// hero's attributes and exact counts, others rough counts unless a Scouting hero reaches the object (004fcf90); a
/// Disguise and Reckon hero shows its strongest creature (004bbeb0) with unknown counts.
/// </summary>
[Collection("adv")]
public class HeroTownTooltipTests(Fixture f)
{
    static (Engine.Adventure g, HeroState mine, PlayerState other) Setup(Fixture f)
    {
        var g = f.NewGame("A2M1");
        var mine = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var other = g.S.Players.First(p => p.Index != g.Current.Index);
        return (g, mine, other);
    }

    static HeroState Enemy(Engine.Adventure g, HeroState near, int owner)
    {
        var e = g.S.Heroes.First(x => x.Owner != near.Owner && x.Id != near.Id);
        e.Owner = owner;
        e.Alive = true;
        e.Pos = new Tile(near.Pos.X + 60, near.Pos.Y, near.Pos.Floor);
        e.Perks.Remove("HERO_SKILL_DISGUISE_AND_RECKON");
        e.Army = Army.Empty();
        e.Army[0] = new Stack("CREATURE_PEASANT", 30);
        e.Army[1] = new Stack("CREATURE_FOOTMAN", 5);
        return e;
    }

    [Fact]
    public void OwnHeroIsAnAllyWithExactCountsAndNoThreat()
    {
        var (g, mine, _) = Setup(f);
        var (ally, detail, danger) = g.HeroTooltipFacts(mine.Owner, mine, mine);
        Assert.True(ally);
        Assert.Equal(ArmyDetail.Exact, detail);
        Assert.Null(danger);
    }

    [Fact]
    public void EnemyHeroShowsRoughCountsAndAThreatLevel()
    {
        var (g, mine, other) = Setup(f);
        var me = g.S.Players.First(p => p.Index == mine.Owner);
        other.Team = me.Team + 1;
        var e = Enemy(g, mine, other.Index);
        var (ally, detail, danger) = g.HeroTooltipFacts(mine.Owner, e, mine);
        Assert.False(ally);
        Assert.Equal(ArmyDetail.Rough, detail);
        Assert.NotNull(danger);
        // Same team → ally.
        other.Team = me.Team;
        Assert.True(g.HeroTooltipFacts(mine.Owner, e, mine).Ally);
    }

    [Fact]
    public void DisguisedHeroHidesItsArmyUnlessScouted()
    {
        var (g, mine, other) = Setup(f);
        other.Team = g.S.Players.First(p => p.Index == mine.Owner).Team + 1;
        var e = Enemy(g, mine, other.Index);
        e.Perks.Add("HERO_SKILL_DISGUISE_AND_RECKON");
        var (_, detail, danger) = g.HeroTooltipFacts(mine.Owner, e, mine);
        Assert.Equal(ArmyDetail.Disguised, detail);
        Assert.Null(danger);
        // 004bbeb0: the highest tier stack (Footman tier 1 vs Peasant tier 1 → the first; a tier 2 wins).
        Assert.Equal(g.Core.Creatures["CREATURE_PEASANT"].Tier < g.Core.Creatures["CREATURE_FOOTMAN"].Tier ? "CREATURE_FOOTMAN" : "CREATURE_PEASANT",
            g.DisguiseCreature(e.Army));
        // A Scouting hero of the viewer in reach: rough counts (not exact) for a disguised hero.
        mine.Perks.Add("HERO_SKILL_SCOUTING");
        e.Pos = new Tile(mine.Pos.X + 1, mine.Pos.Y, mine.Pos.Floor);
        Assert.Equal(ArmyDetail.Rough, g.HeroTooltipFacts(mine.Owner, e, mine).Detail);
        e.Perks.Remove("HERO_SKILL_DISGUISE_AND_RECKON");
        Assert.Equal(ArmyDetail.Exact, g.HeroTooltipFacts(mine.Owner, e, mine).Detail);
    }

    [Fact]
    public void GhostViewerSeesNonAlliesDisguisedWithoutThreat()
    {
        // 00b584f0 / 00cd57f0: a viewer of kind 2 (ghost mode, player vf 0x44 == 2) → hero army mode 3 and no threat level.
        var (g, mine, other) = Setup(f);
        other.Team = g.S.Players.First(p => p.Index == mine.Owner).Team + 1;
        var e = Enemy(g, mine, other.Index);
        var (ally, detail, danger) = g.HeroTooltipFacts(mine.Owner, e, mine, ghostViewer: true);
        Assert.False(ally);
        Assert.Equal(ArmyDetail.Disguised, detail);
        Assert.Null(danger);
        Assert.True(g.HeroTooltipFacts(mine.Owner, mine, mine, ghostViewer: true).Ally);
        var t = g.S.Towns.First();
        t.Owner = other.Index;
        var town = g.TownTooltipFacts(mine.Owner, t, mine, ghostViewer: true);
        Assert.Null(town.Danger);
        Assert.NotEqual(ArmyDetail.Disguised, town.Detail);
    }

    [Fact]
    public void DisguiseCreaturePrefersTheUpgradeOnATie()
    {
        var (g, _, _) = Setup(f);
        var army = new Stack?[] { new("CREATURE_PEASANT", 10), new("CREATURE_MILITIAMAN", 3), null };
        Assert.Equal("CREATURE_MILITIAMAN", g.DisguiseCreature(army));
        var reversed = new Stack?[] { new("CREATURE_MILITIAMAN", 3), new("CREATURE_PEASANT", 10) };
        Assert.Equal("CREATURE_MILITIAMAN", g.DisguiseCreature(reversed));
    }

    [Fact]
    public void TownLevelAndIncomeAreKnownForAlliesOnly()
    {
        var (g, mine, other) = Setup(f);
        var t = g.S.Towns.First();
        t.Owner = mine.Owner;
        var own = g.TownTooltipFacts(mine.Owner, t, mine);
        Assert.True(own.Known);
        Assert.Equal(ArmyDetail.Exact, own.Detail);
        Assert.Null(own.Danger);
        other.Team = g.S.Players.First(p => p.Index == mine.Owner).Team + 1;
        t.Owner = other.Index;
        t.Garrison = Army.Empty();
        t.Garrison[0] = new Stack("CREATURE_PEASANT", 40);
        mine.Perks.Remove("HERO_SKILL_SCOUTING");
        bool reach = g.MonsterInsight(mine.Owner, t.Pos).ExactCounts;
        var enemy = g.TownTooltipFacts(mine.Owner, t, mine);
        Assert.Equal(reach, enemy.Known);
        Assert.NotNull(enemy.Danger);
        Assert.Same(t.Garrison, enemy.Army);
    }
}
