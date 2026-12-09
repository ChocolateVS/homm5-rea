using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>Neutral join / flee / fight (exe FUN_008e1ad0, 008dc380, CMonsterFleeCmd 0042ad40).</summary>
[Collection("adv")]
public class NeutralEncounterTests(Fixture f)
{
    static (Engine.Adventure g, HeroState h, MapObject m) Setup(Fixture f, string creature, int count, string mood)
    {
        var g = f.NewGame("A2M1");
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.MovePoints = h.MaxMovePoints = 5000;
        var m = g.Map.Objects.First(x => x.Kind == ObjectKind.Monster && !g.S.Obj(x.Index).Removed);
        m.Mood = mood;
        m.Courage = "MONSTER_COURAGE_CAN_FLEE_JOIN";
        var os = g.S.Obj(m.Index);
        os.Guards = new List<Stack> { new(creature, count) };
        return (g, h, m);
    }

    static List<AdvEvent> Attack(Engine.Adventure g, HeroState h, MapObject m)
    {
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                if ((dx == 0 && dy == 0) || g.Map.Floor(m.Pos.Floor) is not { } fl || !fl.InBounds(m.Pos.X + dx, m.Pos.Y + dy) || fl.IsBlocked(m.Pos.X + dx, m.Pos.Y + dy)) continue;
                h.Pos = new Tile(m.Pos.X + dx, m.Pos.Y + dy, m.Pos.Floor);
                h.InBoat = false;
                h.MovePoints = 5000;
                var r = g.Apply(new MoveHeroCmd(h.Id, m.Pos) { Player = h.Owner });
                if (r.Ok && r.Events.Any(e => e is BattleRequested or ChoiceOffered)) return r.Events.ToList();
            }
        Assert.Fail("no tile to attack the monster from");
        return new();
    }

    [Fact]
    public void ASpecialistGetsTwentyMoreToJoinItsCreatureFamily()
    {
        // 008dc380: every stack's root creature (004baf60 ×3) is one creature of the same base (004baf90) as the hero's
        // specialisation creature (vf 0x298 = 00b4bf10, table 00f75648: HERO_SPEC_ARCHERS → CREATURE_ARCHER) → +20.
        var (g, h, _) = Setup(f, "CREATURE_MARKSMAN", 10, "MONSTER_MOOD_FRIENDLY");
        var marksmen = new List<Stack> { new("CREATURE_MARKSMAN", 10), new("CREATURE_LONGBOWMAN", 5) };
        h.Specialization = "HERO_SPEC_PEASANTS";
        int without = g.ChanceToJoin(h, marksmen, "MONSTER_MOOD_FRIENDLY", 0);
        h.Specialization = "HERO_SPEC_ARCHERS";
        Assert.Equal(without + 20, g.ChanceToJoin(h, marksmen, "MONSTER_MOOD_FRIENDLY", 0));
        // A mixed army has no single root: no bonus.
        var mixed = new List<Stack> { new("CREATURE_MARKSMAN", 10), new("CREATURE_PEASANT", 5) };
        int mixedWith = g.ChanceToJoin(h, mixed, "MONSTER_MOOD_FRIENDLY", 0);
        h.Specialization = "HERO_SPEC_PEASANTS";
        Assert.Equal(g.ChanceToJoin(h, mixed, "MONSTER_MOOD_FRIENDLY", 0), mixedWith);
        Assert.Null(Engine.Adventure.SpecialisationCreature("HERO_SPEC_HEIR_OF_UNDEAD"));
    }

    [Fact]
    public void HeirOfUndeadGetsNecropolisStacksForFreeScaledByLevel()
    {
        // 008dd0d0: spec 0x1d and only town-7 creatures → mode 0, count = ((level + 25) · count · 2 + 50) / 100.
        var (g, h, m) = Setup(f, "CREATURE_SKELETON", 40, "MONSTER_MOOD_HOSTILE");
        m.Courage = "MONSTER_COURAGE_ALWAYS_FIGHT";
        h.Specialization = "HERO_SPEC_HEIR_OF_UNDEAD";
        h.Level = 10;
        var offer = g.JoinOffer(h, m);
        Assert.Equal(0, offer.Mode);
        Assert.Equal(((10 + 25) * 40 * 2 + 50) / 100, offer.Stacks[0].Count);
        Assert.Contains(Attack(g, h, m), e => e is ChoiceOffered { Kind: "join_free" });
        Assert.Equal(28, g.S.Choice!.Creatures[0].Count);
        // A living stack among them: the map's courage decides.
        g.S.Obj(m.Index).Guards.Add(new Stack("CREATURE_PEASANT", 5));
        Assert.Equal(1, g.JoinOffer(h, m).Mode);
    }

    [Fact]
    public void HeraldOfDeathOffersTheUndeadCounterpartAndFitsCountsFreeSlots()
    {
        var (g, h, m) = Setup(f, "CREATURE_PEASANT", 10, "MONSTER_MOOD_FRIENDLY");
        Assert.Equal("CREATURE_PEASANT", g.JoinOffer(h, m).Stacks[0].Creature);
        h.Perks.Add("HERO_SKILL_HERALD_OF_DEATH");
        Assert.Equal("CREATURE_SKELETON", g.HeraldOfDeathCreature("CREATURE_PEASANT"));
        Assert.Equal("CREATURE_SKELETON", g.JoinOffer(h, m).Stacks[0].Creature);
        Assert.Equal("CREATURE_ZOMBIE", g.HeraldOfDeathCreature("CREATURE_ZOMBIE"));          // undead stays
        h.Army = Army.Empty();
        for (int i = 0; i < Army.Slots; i++) h.Army[i] = new Stack("CREATURE_ARCHER", 1);
        Assert.False(g.JoinOffer(h, m).Fits);
        h.Army[3] = new Stack("CREATURE_SKELETON", 1);
        Assert.True(g.JoinOffer(h, m).Fits);
    }

    [Fact]
    public void CrownOfLeadershipCountsOnlyWithDiplomacy()
    {
        var g = f.NewGame("A2M1");
        var h = g.S.Heroes.First(x => x.Alive);
        h.Perks.Remove("HERO_SKILL_DIPLOMACY");
        h.Artifacts.Add("ARTIFACT_CROWN_OF_LEADER");
        Assert.Equal(0, g.DiplomacyLevel(h));
        h.Perks.Add("HERO_SKILL_DIPLOMACY");
        Assert.Equal(2, g.DiplomacyLevel(h));
        h.Artifacts.Remove("ARTIFACT_CROWN_OF_LEADER");
        Assert.Equal(1, g.DiplomacyLevel(h));
    }

    [Fact]
    public void FarWeakerHeroIsAttackedWithoutAnOffer()
    {
        var (g, h, m) = Setup(f, "CREATURE_WOLF", 5000, "MONSTER_MOOD_FRIENDLY");
        h.Army = Army.Empty();
        h.Army[0] = new Stack("CREATURE_PEASANT", 1);
        var ev = Attack(g, h, m);
        Assert.Contains(ev, e => e is BattleRequested);
        Assert.Null(g.S.Choice);
    }

    [Fact]
    public void FrighteningHeroIsAskedToPursueAndLettingThemGoGivesHalfTheirExperience()
    {
        // Wild mood (chance −5): never joins; R far above T → the flee / pursue box (008e1a80).
        var (g, h, m) = Setup(f, "CREATURE_WOLF", 10, "MONSTER_MOOD_WILD");
        h.Perks.Remove("HERO_SKILL_DIPLOMACY");
        h.Army = Army.Empty();
        h.Army[0] = new Stack("CREATURE_BLACK_DRAGON", 500);
        var ev = Attack(g, h, m);
        Assert.Contains(ev, e => e is ChoiceOffered { Kind: "monster_flee" });
        var wolf = g.Core.Creatures["CREATURE_WOLF"];
        long exp = h.Experience;
        var r = g.Apply(new AnswerChoiceCmd(false) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.True(g.S.Obj(m.Index).Removed);
        Assert.Equal(exp + 10L * (wolf.Exp != 0 ? wolf.Exp : wolf.Health) / 2, h.Experience);
    }

    [Fact]
    public void HeroesExpCoefScalesTheFleeExperience()
    {
        // SetHeroesExpCoef → world +0x16c (clamped 0..1000, 0x0099e5b0); CMonsterFleeCmd passes the half through
        // world vf 0x1b4 (0x0099e500): coef · exp / 100 in integers.
        var (g, h, m) = Setup(f, "CREATURE_WOLF", 13, "MONSTER_MOOD_WILD");
        h.Perks.Remove("HERO_SKILL_DIPLOMACY");
        h.Army = Army.Empty();
        h.Army[0] = new Stack("CREATURE_BLACK_DRAGON", 500);
        g.SetHeroesExpCoef(5000);
        Assert.Equal(1000, g.S.HeroesExpCoef);
        g.SetHeroesExpCoef(-3);
        Assert.Equal(0, g.S.HeroesExpCoef);
        g.SetHeroesExpCoef(37);
        Attack(g, h, m);
        var wolf = g.Core.Creatures["CREATURE_WOLF"];
        long exp = h.Experience;
        Assert.True(g.Apply(new AnswerChoiceCmd(false) { Player = h.Owner }).Ok);
        long half = 13L * (wolf.Exp != 0 ? wolf.Exp : wolf.Health) / 2;
        Assert.Equal(exp + 37 * half / 100, h.Experience);
    }

    [Fact]
    public void PursuingFleeingMonstersStartsTheFight()
    {
        var (g, h, m) = Setup(f, "CREATURE_WOLF", 10, "MONSTER_MOOD_WILD");
        h.Army = Army.Empty();
        h.Army[0] = new Stack("CREATURE_BLACK_DRAGON", 500);
        Attack(g, h, m);
        var r = g.Apply(new AnswerChoiceCmd(true) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is BattleRequested);
    }

    [Fact]
    public void AttackingAMonsterPaysTheStepOntoIt()
    {
        // 008dffd0 / 008dbb40: the walk stops next to the monster (stop count 1) and the finish pays the step onto its
        // tile (008da460) before the arrival 008dce20 starts the fight.
        var (g, h, m) = Setup(f, "CREATURE_PEASANT", 200, "MONSTER_MOOD_HOSTILE");
        m.Courage = "MONSTER_COURAGE_ALWAYS_FIGHT";
        var ev = Attack(g, h, m);
        Assert.Contains(ev, e => e is BattleRequested);
        Assert.Equal(5000 - g.StepCost(h, h.Pos, m.Pos), h.MovePoints);
        Assert.NotEqual(m.Pos, h.Pos);
    }

    [Fact]
    public void ArrivalRefusedByThePlayerTestStillPaysTheStep()
    {
        // 008dce20: a human's arrival does nothing with under 1000 ms of the turn left; 008dbb40 has paid the step.
        var (g, h, m) = Setup(f, "CREATURE_PEASANT", 200, "MONSTER_MOOD_HOSTILE");
        m.Courage = "MONSTER_COURAGE_ALWAYS_FIGHT";
        g.ArrivalRefused = _ => true;
        var fl = g.Map.Floor(m.Pos.Floor)!;
        var from = new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) }
            .Select(o => m.Pos.Offset(o.Item1, o.Item2))
            .First(t => fl.InBounds(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !fl.IsWater(t.X, t.Y) && g.HeroAtTile(t) == null);
        h.Pos = from; h.InBoat = false; h.MovePoints = 5000;
        var r = g.Apply(new MoveHeroCmd(h.Id, m.Pos) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.DoesNotContain(r.Events, e => e is BattleRequested or ChoiceOffered);
        Assert.Equal(5000 - g.StepCost(h, from, m.Pos), h.MovePoints);
        Assert.Equal(from, h.Pos);
    }

    [Fact]
    public void CancellingTheJoinOrFleeBoxLeavesHeroAndMonster()
    {
        // Slot 2 of CFleeJoinNotify / CFleeFightNotify: CMonsterCancelInteractionCmd (00429650), nothing else.
        var (g, h, m) = Setup(f, "CREATURE_PEASANT", 5, "MONSTER_MOOD_FRIENDLY");
        m.Courage = "MONSTER_COURAGE_ALWAYS_JOIN";
        Assert.Contains(Attack(g, h, m), e => e is ChoiceOffered { Kind: "join_free" });
        var r = g.Apply(new AnswerChoiceCmd(false, -1) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Null(g.S.Choice);
        Assert.DoesNotContain(r.Events, e => e is BattleRequested or ChoiceOffered);
        Assert.False(g.S.Obj(m.Index).Removed);
        Assert.Equal(5, g.S.Obj(m.Index).Guards.Sum(s => s.Count));
    }

    [Fact]
    public void RefusingAJoinOpensThePursueOrLeaveBox()
    {
        // 005aabf0: CRefuseJoinMonsterCmd with +0x34 = 0 (no effect), then the CFleeFightNotify box over the same monster.
        var (g, h, m) = Setup(f, "CREATURE_PEASANT", 5, "MONSTER_MOOD_FRIENDLY");
        m.Courage = "MONSTER_COURAGE_ALWAYS_JOIN";
        Assert.Contains(Attack(g, h, m), e => e is ChoiceOffered { Kind: "join_free" });
        var r = g.Apply(new AnswerChoiceCmd(false) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is ChoiceOffered { Kind: "monster_flee" });
        Assert.False(g.S.Obj(m.Index).Removed);
        Assert.Equal(5, g.S.Choice!.Creatures.Sum(c => c.Count));
        // Leave them: CMonsterFleeCmd.
        r = g.Apply(new AnswerChoiceCmd(false) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.True(g.S.Obj(m.Index).Removed);
    }
}
