using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The AI's choice between a creature's two upgrades (exe FUN_00cdbcc0) and its regrade rule (FUN_00cdc8a0),
/// docs/rules/AUDIT_AI.md "Upgrade choice and regrades".
/// </summary>
[Collection("adv")]
public class AiUpgradeRuleTests(Fixture f)
{
    static void SetArmy(HeroState h, params (string Creature, int Count)[] stacks)
    {
        for (int i = 0; i < h.Army.Length; i++) h.Army[i] = null;
        for (int i = 0; i < stacks.Length; i++) h.Army[i] = new Stack(stacks[i].Creature, stacks[i].Count);
    }

    (Engine.Adventure G, AdventureAiStats St, HeroState H, List<HeroState> Enemies) Game()
    {
        var g = f.NewGame("A2M13", 1);
        int me = g.Current.Index;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me && !x.Garrisoned);
        var enemies = g.S.Heroes.Where(x => x.Alive && x.Owner >= 0 && x.Owner != me && !g.SameTeam(x.Owner, me)).ToList();
        return (g, AdventureAiStats.Load(f.Core), h, enemies);
    }

    [SkippableFact]
    public void The_army_counts_decide_first_and_bone_dragons_and_genies_follow_the_larger_second_upgrade()
    {
        var (g, st, h, _) = Game();
        Require.That(f.Core.Creatures["CREATURE_BONE_DRAGON"].Upgrades.Count >= 2 && f.Core.Creatures["CREATURE_PEASANT"].Upgrades.Count >= 2, "two upgrades in the data");
        string up1 = f.Core.Creatures["CREATURE_PEASANT"].Upgrades[0], up2 = f.Core.Creatures["CREATURE_PEASANT"].Upgrades[1];
        // c1 > 0, c2 ≤ c1 / 2 → 1; c2 > 0, c1 ≤ c2 / 2 → 2.
        SetArmy(h, (up1, 10), (up2, 5));
        Assert.Equal(1, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_PEASANT"));
        SetArmy(h, (up1, 5), (up2, 10));
        Assert.Equal(2, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_PEASANT"));
        // Bone Dragon (0x29): c1 < c2 → 1 before the count rule.
        var bd = f.Core.Creatures["CREATURE_BONE_DRAGON"];
        SetArmy(h, (bd.Upgrades[0], 1), (bd.Upgrades[1], 10));
        Assert.Equal(1, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_BONE_DRAGON"));
        // A collector / supplier counts its partner's army.
        var partner = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == h.Owner && x.Id != h.Id);
        if (partner == null)
        {
            // The partner need not be an own hero for the count (vf 0x2c0 valid): any other hero stands in.
            partner = g.S.Heroes.First(x => x.Alive && x.Id != h.Id);
        }
        SetArmy(h, (up1, 10));
        SetArmy(partner, (up2, 10));
        OriginalAdventureAI.SetRole(h, HeroRole.Collector, partner.Id);
        Assert.Equal(2, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_PEASANT"));
    }

    [SkippableFact]
    public void Creature_cases_read_the_army_and_the_enemy_heroes()
    {
        var (g, st, h, enemies) = Game();
        Require.That(enemies.Count > 0, "an enemy hero");
        Require.That(new[] { "CREATURE_FOOTMAN", "CREATURE_PIXIE", "CREATURE_MAGI", "CREATURE_ARCHER" }.All(c => f.Core.Creatures[c].Upgrades.Count >= 2), "two upgrades in the data");
        // Footman (5): the enemies' melee value outweighs their shooters' → 1, else 2 (00cdb570: shooters < others).
        SetArmy(h, ("CREATURE_PEASANT", 10));
        foreach (var e in enemies) SetArmy(e, ("CREATURE_FOOTMAN", 50));
        Assert.Equal(1, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_FOOTMAN"));
        foreach (var e in enemies) SetArmy(e, ("CREATURE_ARCHER", 50));
        Assert.Equal(2, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_FOOTMAN"));
        // No hero (a garrison purchase): Footman → 2, Archer → 1.
        Assert.Equal(2, OriginalAdventureAI.UpgradeChoice(g, st, null, h.Army, "CREATURE_FOOTMAN"));
        Assert.Equal(1, OriginalAdventureAI.UpgradeChoice(g, st, null, h.Army, "CREATURE_ARCHER"));
        // Archer (3): the Unicorn Horn Bow → 1 whatever the enemies.
        foreach (var e in enemies) SetArmy(e, ("CREATURE_FOOTMAN", 50));
        Assert.Equal(2, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_ARCHER"));
        h.Artifacts.Add("UNICORN_HORN_BOW");
        Assert.Equal(1, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_ARCHER"));
        // Pixie (0x2b): more than one Treant of any kind → 2.
        SetArmy(h, ("CREATURE_TREANT", 1), ("CREATURE_ANGER_TREANT", 1));
        Assert.Equal(2, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_PIXIE"));
        SetArmy(h, ("CREATURE_TREANT", 1));
        Assert.Equal(1, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_PIXIE"));
        // Mage (0x3f): past the count rule, 20 Archmages or more → 2.
        var magi = f.Core.Creatures["CREATURE_MAGI"];
        Assert.Equal("CREATURE_ARCH_MAGI", magi.Upgrades[0]);
        SetArmy(h, (magi.Upgrades[0], 20), (magi.Upgrades[1], 15));
        Assert.Equal(2, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_MAGI"));
        SetArmy(h, (magi.Upgrades[0], 19), (magi.Upgrades[1], 15));
        Assert.Equal(1, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_MAGI"));
    }

    [SkippableFact]
    public void Undecided_creatures_draw_one_of_the_two_and_the_draw_repeats_within_the_day()
    {
        var (g, st, h, _) = Game();
        Require.That(f.Core.Creatures["CREATURE_PEASANT"].Upgrades.Count >= 2, "two upgrades in the data");
        SetArmy(h, ("CREATURE_PEASANT", 10));
        int a = OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_PEASANT");
        Assert.InRange(a, 1, 2);
        Assert.Equal(a, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, "CREATURE_PEASANT"));
        // A creature with fewer than two upgrades has no choice.
        var single = f.Core.Creatures.Values.FirstOrDefault(c => !c.Upgrade && c.Upgrades.Count == 1);
        if (single != null) Assert.Equal(1, OriginalAdventureAI.UpgradeChoice(g, st, h, h.Army, single.Id));
    }

    [SkippableFact]
    public void Regrades_follow_the_stack_creatures_case_and_need_the_cost()
    {
        var (g, st, h, _) = Game();
        var pixie = f.Core.Creatures["CREATURE_PIXIE"];
        Require.That(pixie.Upgrades.Count >= 2 && pixie.Upgrades[0] == "CREATURE_SPRITE" && pixie.Upgrades[1] == "CREATURE_DRYAD", "Sprite / Dryad upgrades");
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 100000;
        // Sprite (0x2c): more than one Treant → regrade; Dryad (0x91): fewer than two → regrade.
        SetArmy(h, ("CREATURE_SPRITE", 10), ("CREATURE_TREANT", 2));
        Assert.True(OriginalAdventureAI.RegradeWanted(g, st, h, h.Army, h.Army[0]!));
        SetArmy(h, ("CREATURE_DRYAD", 10), ("CREATURE_TREANT", 2));
        Assert.False(OriginalAdventureAI.RegradeWanted(g, st, h, h.Army, h.Army[0]!));
        SetArmy(h, ("CREATURE_DRYAD", 10), ("CREATURE_TREANT", 1));
        Assert.True(OriginalAdventureAI.RegradeWanted(g, st, h, h.Army, h.Army[0]!));
        // Not payable → no regrade; a base creature or one without a case → none.
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 0;
        Assert.False(OriginalAdventureAI.RegradeWanted(g, st, h, h.Army, h.Army[0]!));
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 100000;
        Assert.False(OriginalAdventureAI.RegradeWanted(g, st, h, h.Army, new Stack("CREATURE_PIXIE", 10)));
        Assert.False(OriginalAdventureAI.RegradeWanted(g, st, h, h.Army, new Stack("CREATURE_MILITIAMAN", 10)));
        // Orc Chieftain (0xb1): the army's Chieftains without this stack number more than 60.
        if (f.Core.Creatures.TryGetValue("CREATURE_ORCCHIEF_CHIEFTAIN", out var chief) && g.IsUpgradedCreature(chief))
        {
            SetArmy(h, ("CREATURE_ORCCHIEF_CHIEFTAIN", 100), ("CREATURE_ORCCHIEF_CHIEFTAIN", 10));
            Assert.False(OriginalAdventureAI.RegradeWanted(g, st, h, h.Army, h.Army[0]!));
            Assert.True(OriginalAdventureAI.RegradeWanted(g, st, h, h.Army, h.Army[1]!));
        }
    }

    [SkippableFact]
    public void A_town_stay_regrades_a_stack_its_rule_names()
    {
        // 00cdeaf0: no variant rated 0 → 00cdc8a0 → the variant rated 1, the market trade, the regrade command.
        var g = f.NewGame("A2M13", 1);
        int me = g.Current.Index;
        var t = g.S.Towns.First(x => x.Owner == me);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me && !x.Garrisoned);
        if (h.InTown != t.Object) Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        Require.That(h.InTown == t.Object, "the hero in its town");
        (string From, string To, (string, int)[] Army)? plan = null;
        for (int tier = 1; tier <= 7 && plan == null; tier++)
        {
            t.Built[$"TB_DWELLING_{tier}"] = 2;
            if (g.DwellingCreature(t, tier, 0) is not { } b || !f.Core.Creatures.TryGetValue(b, out var bd) || bd.Upgrades.Count < 2) continue;
            if (bd.Number == 0x2b) plan = (bd.Upgrades[0], bd.Upgrades[1], new[] { (bd.Upgrades[0], 10), ("CREATURE_TREANT", 2) });
            else if (bd.Number == 0x7d) plan = (bd.Upgrades[1], bd.Upgrades[0], new[] { (bd.Upgrades[1], 10), (bd.Upgrades[1], 100) });
            else if (bd.Number == 0x3f) plan = (bd.Upgrades[0], bd.Upgrades[1], new[] { (bd.Upgrades[0], 30) });
            else if (bd.Number == 0xb) plan = (bd.Upgrades[1], bd.Upgrades[0], new[] { (bd.Upgrades[1], 3) });   // Champion: fewer than 4 Paladins, n < 5
            else if (bd.Number == 100) plan = (bd.Upgrades[1], bd.Upgrades[0], new[] { (bd.Upgrades[1], 5) });    // Flame Keeper: the enemies' melee outweighs their shooters
            else if (bd.Number == 0x1d) plan = (bd.Upgrades[0], bd.Upgrades[1], new[] { (bd.Upgrades[0], 5) });   // Skeleton Archer: the same
            else if (bd.Number == 0x39) plan = (bd.Upgrades[0], bd.Upgrades[1], new[] { (bd.Upgrades[0], 5) });  // Master Gremlin: fewer than 10 Saboteurs, n < 20
        }
        Require.That(plan != null, "a town whose creature has a hero-free regrade case");
        var (from, to, army) = plan!.Value;
        Require.That(g.TownCanUpgrade(t, from, f.Core.Creatures[f.Core.Creatures[from].BaseCreature].Upgrades.IndexOf(to) + 1), "a town that regrades it");
        SetArmy(h, army);
        foreach (var e in g.S.Heroes.Where(x => x.Alive && x.Owner >= 0 && x.Owner != me)) SetArmy(e, ("CREATURE_FOOTMAN", 50));
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 100000;
        new OriginalAdventureAI().UpgradeInTownForTest(g, h, t);
        Assert.Equal(to, h.Army[0]!.Creature);
        Assert.Equal(army[0].Item2, h.Army[0]!.Count);
        Assert.True(g.Current.Purse[Purse.Gold] < 100000);
    }

    [Fact]
    public void A_town_stay_builds_the_grail_building_with_the_tear()
    {
        // 009c3080: own town, TB_GRAIL level < 1 → the town's build (00cd4a40: the visitor or the garrison hero
        // carries the Tear and gives it up).
        var g = f.NewGame("A2M13", 1);
        int me = g.Current.Index;
        var t = g.S.Towns.First(x => x.Owner == me);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me && !x.Garrisoned);
        if (h.InTown != t.Object) Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        Require.That(h.InTown == t.Object, "the hero in its town");
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 100000;
        var ai = new OriginalAdventureAI();
        Require.That(g.BuildCheck(t, "TB_GRAIL", g.Current.Purse) == BuildDenial.Grail, "a town that only lacks the Tear");
        ai.TownStayForTest(g, h, t);
        Assert.Equal(0, t.Level("TB_GRAIL"));
        t.BuiltToday = false; t.BuildCounter = 99;   // the stay may have built a dwelling for the hero
        H5.Adventure.Engine.Adventure.BagAdd(h, H5.Adventure.Engine.Adventure.GrailArtifact);
        Require.That(g.BuildCheck(t, "TB_GRAIL", g.Current.Purse) == BuildDenial.CanBuild, "a grail building the town may build");
        ai.TownStayForTest(g, h, t);
        Assert.Equal(1, t.Level("TB_GRAIL"));
        Assert.DoesNotContain(H5.Adventure.Engine.Adventure.GrailArtifact, h.Backpack);
    }
}
