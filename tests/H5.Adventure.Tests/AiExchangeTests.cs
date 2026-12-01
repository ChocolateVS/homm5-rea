using H5.Adventure.AI;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>Adventure AI: the artifact equip / exchange of a meeting (FUN_00bc4a80, docs/rules/AUDIT_AI.md).</summary>
[Collection("adv")]
public class AiExchangeTests(Fixture f)
{
    static (Engine.Adventure G, HeroState A, HeroState B) TwoHeroes(Fixture f)
    {
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var a = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        var b = StateCopy.Of(g.S).Heroes.First(x => x.Id == a.Id);
        b.Id = g.S.Heroes.Max(x => x.Id) + 1;
        b.Pos = a.Pos with { X = a.Pos.X + 1 };
        g.S.Heroes.Add(b);
        foreach (var h in new[] { a, b }) { h.Artifacts.Clear(); h.Bag = HeroState.NewBag(); h.ArtifactInstances.Clear(); }
        return (g, a, b);
    }

    /// <summary>A plain weapon with an attack bonus (no spells, no set).</summary>
    static string Weapon(Engine.Adventure g, int nth = 0) =>
        g.Core.Artifacts.Values.Where(d => d.Stock && d.Id.StartsWith("ARTIFACT_") && d.Slot == "PRIMARY" && d.Attack > 0 && d.Defence == 0 && d.Knowledge == 0 && d.SpellPower == 0 && d.Morale == 0 && d.Luck == 0)
            .Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).Skip(nth).First();

    [Fact]
    public void A_carried_weapon_is_worn_when_it_raises_the_estimate()
    {
        // Round d = 5 (Weapon): the bag entry is tried at the empty paper-doll position and kept (gain > 0.0).
        var (g, a, _) = TwoHeroes(f);
        string w = Weapon(g);
        Engine.Adventure.BagAdd(a, w);
        var ai = new OriginalAdventureAI();
        ai.ExchangeArtifacts(g, AdventureAiStats.Load(g.Core), a, null, real: true);
        Assert.Equal(new[] { w }, a.Artifacts);
        Assert.Empty(a.Backpack);
    }

    [Fact]
    public void Meeting_heroes_hand_the_weapon_to_the_hero_it_helps_most_and_trial_moves_leave_no_trace()
    {
        // 00c5ad90 tail: (giver, taker), (taker, giver), (giver, none). Both heroes are copies, so the weapon moves to the
        // hero whose estimate gains the most; the commander's estimate is doubled (004eb050), so it ends with the commander.
        var (g, com, sup) = TwoHeroes(f);
        var st = AdventureAiStats.Load(g.Core);
        var ai = new OriginalAdventureAI();
        ai.SetRole(com.Id, HeroRole.Commander, sup.Id);
        ai.SetRole(sup.Id, HeroRole.Supplier, com.Id);
        string w = Weapon(g);
        sup.Artifacts.Add(w);
        long supBefore = ai.HeroEstimate(g, st, sup);
        ai.ExchangeArtifacts(g, st, sup, com, real: true);   // the supplier keeps it: taking it from itself gains nothing
        Assert.Equal(new[] { w }, sup.Artifacts);
        Assert.Equal(supBefore, ai.HeroEstimate(g, st, sup));
        ai.ExchangeArtifacts(g, st, com, sup, real: true);
        Assert.Equal(new[] { w }, com.Artifacts);
        Assert.Empty(sup.Artifacts);
        Assert.Empty(sup.Backpack);
    }

    [Fact]
    public void A_better_weapon_from_the_other_hero_swaps_the_worn_one_back()
    {
        // The swap flag (+0x1c): the worn weapon at the target position goes to the source slot; part 2 then takes it into
        // a bag entry (its artifact value raises the estimate).
        var (g, a, b) = TwoHeroes(f);
        var st = AdventureAiStats.Load(g.Core);
        var ai = new OriginalAdventureAI();
        // The weapons ranked by the estimate of the hero wearing each alone.
        var ranked = g.Core.Artifacts.Values.Where(d => d.Stock && d.Id.StartsWith("ARTIFACT_") && d.Slot == "PRIMARY").Select(d => d.Id)
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(id => { a.Artifacts.Add(id); long e = ai.HeroEstimate(g, st, a); a.Artifacts.Clear(); return (id, e); })
            .OrderBy(x => x.e).ToList();
        string weak = ranked.First().id, strong = ranked.Last().id;
        Assert.True(ranked.Last().e > ranked.First().e);
        a.Artifacts.Add(weak);
        b.Artifacts.Add(strong);
        ai.ExchangeArtifacts(g, st, a, b, real: true);
        Assert.Equal(new[] { strong }, a.Artifacts);
        Assert.Equal(new[] { weak }, a.Backpack);
        Assert.Empty(b.Artifacts);
    }
}
