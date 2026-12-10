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

    /// <summary>
    /// The first weapon (by id) whose wearing raises <paramref name="h"/>'s estimate over carrying it in the bag (the
    /// estimate's army part reads the worn artifacts too, so a weapon's attack alone does not decide it; the data sets differ:
    /// see <see cref="Ogre_club_lowers_the_army_part_of_the_estimate"/>).
    /// </summary>
    static string Weapon(Engine.Adventure g, HeroState h)
    {
        var ai = new OriginalAdventureAI();
        var st = AdventureAiStats.Load(g.Core);
        foreach (var id in g.Core.Artifacts.Values.Where(d => d.Stock && d.Id.StartsWith("ARTIFACT_") && d.Slot == "PRIMARY")
                     .Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal))
        {
            Engine.Adventure.BagAdd(h, id);
            long carried = ai.HeroEstimate(g, st, h);
            Engine.Adventure.BagRemove(h, id);
            h.Artifacts.Add(id);
            long worn = ai.HeroEstimate(g, st, h);
            h.Artifacts.Remove(id);
            if (worn > carried) return id;
        }
        throw new InvalidOperationException("no weapon raises the estimate");
    }

    [Fact]
    public void Ogre_club_lowers_the_army_part_of_the_estimate()
    {
        // H5_Game.exe 004e9b90 (stack value): attack and defence are read without the hero (004bb170 / 004bb2a0 called with
        // hero 0), initiative with it (004bc190: p -= 5 per worn artifact 0x4a = ARTIFACT_OGRE_CLUB, 00ca6680 at 004bc3ce),
        // so the club's attack only enters the estimate through the attribute part (004e9f60) while its initiative malus
        // lowers every stack: the AI keeps it in the bag (both data sets).
        var (g, a, _) = TwoHeroes(f);
        var st = AdventureAiStats.Load(g.Core);
        long bare = OriginalAdventureAI.ArmyValue(g, st, a.Army, a);
        a.Artifacts.Add("ARTIFACT_OGRE_CLUB");
        long worn = OriginalAdventureAI.ArmyValue(g, st, a.Army, a);
        Assert.True(worn < bare, $"army value {bare} -> {worn}");
        var ai = new OriginalAdventureAI();
        long wornEstimate = ai.HeroEstimate(g, st, a);
        a.Artifacts.Remove("ARTIFACT_OGRE_CLUB");
        Engine.Adventure.BagAdd(a, "ARTIFACT_OGRE_CLUB");
        Assert.True(wornEstimate < ai.HeroEstimate(g, st, a));
    }

    [Fact]
    public void A_carried_weapon_is_worn_when_it_raises_the_estimate()
    {
        // Round d = 5 (Weapon): the bag entry is tried at the empty paper-doll position and kept (gain > 0.0).
        var (g, a, _) = TwoHeroes(f);
        string w = Weapon(g, a);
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
        OriginalAdventureAI.SetRole(com, HeroRole.Commander, sup.Id);
        OriginalAdventureAI.SetRole(sup, HeroRole.Supplier, com.Id);
        string w = Weapon(g, com);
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
