using H5.Core.Data;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// TEAM_COMBAT_WON / TEAM_COMBAT_LOST: CFinishCombat 00af64b0 → 00af5dd0 for both heroes when each side has one;
/// 009c97a0 posts to every other player still in the game on the hero's team (00a85030).
/// </summary>
[Collection("adv")]
public class TeamAnnouncementTests(Fixture f)
{
    [Fact]
    public void TheAlliesOfBothHeroesHearOfTheBattle()
    {
        var g = f.NewGame("A2M1");
        var att = g.S.Heroes.First(h => h.Alive && h.Owner == g.Current.Index);
        var def = g.S.Heroes.First(h => h.Alive && h.Owner != g.Current.Index && h.Owner >= 0);
        var others = g.S.Players.Where(p => p.Index != att.Owner && p.Index != def.Owner).ToList();
        Assert.NotEmpty(others);
        var ally = others[0];
        ally.Team = g.S.Players.Single(p => p.Index == att.Owner).Team;
        g.S.Players.Single(p => p.Index == def.Owner).Team = ally.Team + 100;
        g.S.Battle = new PendingBattle
        {
            AttackerHero = att.Id, DefenderHero = def.Id, DefenderObject = -1, Where = def.Pos,
            DefenderArmy = def.Army.Live().Select(s => new Stack(s.Creature, s.Count)).ToList(),
        };
        var r = g.Apply(new ResolveBattleCmd(0, att.Army.Live().Select(s => new ArmySlot(s.Creature, s.Count)).ToList(), new List<ArmySlot>())
        { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        var told = r.Events.OfType<TeamCombatResult>().ToList();
        Assert.Contains(told, e => e.Player == ally.Index && e.HeroId == att.Id && e.WithHeroId == def.Id && e.Won);
        Assert.DoesNotContain(told, e => e.Player == att.Owner || e.Player == def.Owner);
        Assert.DoesNotContain(told, e => e.HeroId == def.Id && e.Player == ally.Index);
    }
}
