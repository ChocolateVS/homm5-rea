using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// SetHeroRoleMode (hero vf 0x2d0 / 0x2d4) in the computer player's turn, docs/rules/AUDIT_AI.md "Script role mode".
/// </summary>
[Collection("adv")]
public class AiRoleModeTests(Fixture f)
{
    [Fact]
    public void Heroes_with_a_role_mode_stay_out_of_the_spread_with_role_none()
    {
        // 00868a40: vf 0x2d4 == 1 or 2 → not in the weight list; role 0.
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var st = AdventureAiStats.Load(f.Core);
        var diff = st.Difficulty[1];
        HeroState H(int id, int level, int x, int mode = 0) =>
            new() { Id = id, Owner = me, Level = level, Pos = new H5.Adventure.Map.Tile(x, 0, 0), AiRoleMode = mode };
        var heroes = new List<HeroState> { H(1, 1, 0), H(2, 9, 10, 1), H(3, 5, 20), H(4, 30, 12, 2), H(5, 2, 40) };
        var roles = new OriginalAdventureAI().AssignRoles(g, heroes, st, diff);
        Assert.False(roles.TryGetValue(2, out var r2) && r2 != HeroRole.Freelancer);
        Assert.False(roles.TryGetValue(4, out var r4) && r4 != HeroRole.Freelancer);
        Assert.Equal(0, heroes[1].AiRole);
        Assert.Equal(0, heroes[3].AiRole);
        Assert.Equal(-1, heroes[3].AiPartner);
        Assert.Equal(HeroRole.Commander, roles[3]);
        Assert.DoesNotContain(heroes, h => h.AiPartner is 2 or 4);
    }

    [Fact]
    public void Role_mode_two_bars_the_army_exchange_of_a_meeting()
    {
        // 00c5ad90 0x00c5ade3..0x00c5adfb: either hero's vf 0x2d4 == 2 → return.
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var com = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        var sup = StateCopy.Of(g.S).Heroes.First(x => x.Id == com.Id);
        sup.Id = g.S.Heroes.Max(x => x.Id) + 1;
        sup.Pos = com.Pos with { X = com.Pos.X + 1 };
        g.S.Heroes.Add(sup);
        var st = AdventureAiStats.Load(g.Core);
        OriginalAdventureAI.SetRole(com, HeroRole.Commander, sup.Id);
        OriginalAdventureAI.SetRole(sup, HeroRole.Supplier, com.Id);
        string c = com.Army.Live().First().Creature;
        for (int i = 0; i < 7; i++) sup.Army[i] = null;
        sup.Army[0] = new Stack(c, 40);
        sup.AiRoleMode = 2;
        var ai = new OriginalAdventureAI();
        ai.HeroesMeet(g, st, com, sup);
        Assert.Equal(40, sup.Army.Live().Sum(x => x.Count));
        Assert.Equal(HeroRole.Supplier, OriginalAdventureAI.Role(sup));
        sup.AiRoleMode = 1;
        ai.HeroesMeet(g, st, com, sup);
        Assert.Equal(1, sup.Army.Live().Sum(x => x.Count));
    }
}
