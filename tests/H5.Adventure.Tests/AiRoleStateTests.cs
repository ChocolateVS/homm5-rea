using H5.Adventure.AI;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The computer's hero role and partner are the hero's (exe hero vf 0x2bc / 0x2c0, written by vf 0x2c4 = 00b5ada0):
/// they are part of the state — saved, copied into simulations, read by every estimate (004eb050).
/// </summary>
[Collection("adv")]
public class AiRoleStateTests(Fixture f)
{
    [Fact]
    public void RoleAndPartnerLiveInTheStateAndSurviveASaveAndACopy()
    {
        var g = f.NewGame("A2M11");
        var h = g.S.Heroes.First(x => x.Alive && x.Owner >= 0);
        Assert.Equal(HeroRole.Freelancer, OriginalAdventureAI.Role(h));
        Assert.Equal(-1, h.AiPartner);
        OriginalAdventureAI.SetRole(h, HeroRole.Commander, 77);
        var loaded = AdvState.Deserialize(g.S.Serialize()).Heroes.First(x => x.Id == h.Id);
        Assert.Equal(HeroRole.Commander, OriginalAdventureAI.Role(loaded));
        Assert.Equal(77, loaded.AiPartner);
        var copy = StateCopy.Of(g.S).Heroes.First(x => x.Id == h.Id);
        Assert.Equal(HeroRole.Commander, OriginalAdventureAI.Role(copy));
        Assert.Equal(77, copy.AiPartner);
        // A copy's role is its own (the supplier test and the simulated meeting write there).
        OriginalAdventureAI.SetRole(copy, HeroRole.Supplier);
        Assert.Equal(HeroRole.Commander, OriginalAdventureAI.Role(h));
        Assert.Equal(-1, copy.AiPartner);
    }

    [Fact]
    public void AStateWithoutTheFieldsLoadsEveryHeroAsAFreelancerWithoutPartner()
    {
        var g = f.NewGame("A2M11");
        string json = g.S.Serialize();
        Assert.Contains("\"AiRole\"", json);
        // An older save: the two members are not there.
        string old = System.Text.RegularExpressions.Regex.Replace(json, "\"Ai(Role|Partner)\":-?\\d+,?", "");
        Assert.DoesNotContain("\"AiRole\"", old);
        Assert.DoesNotContain("\"AiPartner\"", old);
        foreach (var h in AdvState.Deserialize(old).Heroes)
        {
            Assert.Equal(HeroRole.Freelancer, OriginalAdventureAI.Role(h));
            Assert.Equal(-1, h.AiPartner);
        }
    }

    [Fact]
    public void AnotherAiObjectSeesTheRolesAndTheEstimateDoublesItsFactorForACommander()
    {
        var g = f.NewGame("A2M11");
        var st = AdventureAiStats.Load(g.Core);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner >= 0);
        long free = new OriginalAdventureAI().HeroEstimate(g, st, h);
        OriginalAdventureAI.SetRole(h, HeroRole.Commander);
        long com = new OriginalAdventureAI().HeroEstimate(g, st, h);
        Assert.True(com > free);
        Assert.Equal(com, new OriginalAdventureAI().HeroEstimate(g, st, h, HeroRole.Commander));
        Assert.Equal(free, new OriginalAdventureAI().HeroEstimate(g, st, h, HeroRole.Freelancer));
    }
}
