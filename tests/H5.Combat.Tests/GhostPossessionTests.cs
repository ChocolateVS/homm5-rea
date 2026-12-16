using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>
/// Ghost Mode possession in combat (exe 008a6c40 → 008a19e0 → 0044db60; +0xe4 read by 008a4800 / 008a22f0).
/// </summary>
[Collection("game")]
public class GhostPossessionTests(GameDataFixture f)
{
    (BattleState s, Battle b) Setup(string neutral)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot("CREATURE_FOOTMAN", 10) } },
            new ArmySetup { Army = new() { new ArmySlot(neutral, 10) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        return (s, new Battle(f.Db, s));
    }

    static Unit Of(BattleState s, string id) => s.Units.First(u => u.CreatureId == id);

    // A possessed stack's attack and defence are doubled for that activation; the next roll may lift it.
    [Fact]
    public void APossessedStackDoublesAttackAndDefenceUntilItsNextRoll()
    {
        var (s, b) = Setup("CREATURE_IMP");
        var imp = Of(s, "CREATURE_IMP");
        int a = b.AttackOf(imp), d = b.DefenceOf(imp);
        s.GhostPossess = new[] { 30 };   // 30 d4 ≥ 30 always beats the imp's (1 + tier 1) d4 ≤ 8
        b.PossessionRoll(imp);
        Assert.True(imp.Possessed);
        Assert.Equal(2 * a, b.AttackOf(imp));
        Assert.Equal(2 * d, b.DefenceOf(imp));
        var tier7 = Setup("CREATURE_BLACK_DRAGON");
        var dragon = Of(tier7.s, "CREATURE_BLACK_DRAGON");
        tier7.s.GhostPossess = new[] { 1 };   // (1 + 2 + 7) d4 ≥ 10 never loses to 1 d4
        dragon.Possessed = true;
        tier7.b.PossessionRoll(dragon);
        Assert.False(dragon.Possessed);
    }

    // 0044db60: per ghost of the possessor, the creature's dice first, then the ghost's, on the combat RNG; the first
    // success ends the loop. CREATURE_GHOST (0044d490) and the attacker's stacks draw nothing.
    [Fact]
    public void TheRollDrawsTheCreatureDiceThenTheGhostDicePerGhost()
    {
        var (s, b) = Setup("CREATURE_BLACK_DRAGON");
        var dragon = Of(s, "CREATURE_BLACK_DRAGON");
        s.GhostPossess = new[] { 1, 2 };
        var rng = BattleStateCopy.Of(s).Rng;
        b.PossessionRoll(dragon);
        Assert.False(dragon.Possessed);
        for (int i = 0; i < 10 + 1 + 10 + 2; i++) rng.Range(1, 4);
        Assert.Equal((rng.S0, rng.S1, rng.S2, rng.S3), (s.Rng.S0, s.Rng.S1, s.Rng.S2, s.Rng.S3));

        var before = (s.Rng.S0, s.Rng.S1);
        b.PossessionRoll(Of(s, "CREATURE_FOOTMAN"));
        Assert.Equal(before, (s.Rng.S0, s.Rng.S1));

        var (gs, gb) = Setup("CREATURE_GHOST");
        gs.GhostPossess = new[] { 30 };
        var ghost = Of(gs, "CREATURE_GHOST");
        var g0 = (gs.Rng.S0, gs.Rng.S1);
        gb.PossessionRoll(ghost);
        Assert.False(ghost.Possessed);
        Assert.Equal(g0, (gs.Rng.S0, gs.Rng.S1));
    }

    // 008a19e0 logs every roll of a Ghost Mode game (not in a simulated combat): CREATURE_GHOST immune (00c9ac10), else
    // the result (00c9acc0) — also with no possessor (empty levels, the failure text).
    [Fact]
    public void EachRollIsLoggedUnlessSimulated()
    {
        var (s, b) = Setup("CREATURE_IMP");
        var imp = Of(s, "CREATURE_IMP");
        s.GhostPossess = new[] { 30 };
        b._ev.Clear();
        b.PossessionRoll(imp);
        Assert.Equal(new GhostPossession(imp.Id, false, true), Assert.Single(b._ev));
        s.GhostPossess = System.Array.Empty<int>();
        b._ev.Clear();
        b.PossessionRoll(imp);
        Assert.Equal(new GhostPossession(imp.Id, false, false), Assert.Single(b._ev));
        s.Simulated = true;
        b._ev.Clear();
        b.PossessionRoll(imp);
        Assert.Empty(b._ev);

        var (gs, gb) = Setup("CREATURE_GHOST");
        gs.GhostPossess = System.Array.Empty<int>();
        var ghost = Of(gs, "CREATURE_GHOST");
        gb._ev.Clear();
        gb.PossessionRoll(ghost);
        Assert.Equal(new GhostPossession(ghost.Id, true, false), Assert.Single(gb._ev));
    }

    // 008a6c40 rolls at every turn start of a neutral stack (Battle.BeginTurn).
    [Fact]
    public void TheNeutralStackRollsWhenItsTurnBegins()
    {
        var (s, b) = Setup("CREATURE_IMP");
        s.GhostPossess = new[] { 30 };
        var imp = Of(s, "CREATURE_IMP");
        b.Begin();
        for (int i = 0; i < 40 && !imp.Possessed && s.Active is not null; i++)
        {
            int act = s.Active!.Value;
            int side = Actor.IsHero(act) ? Actor.HeroSide(act) : s.Unit(act)!.Side;
            Assert.True(b.Apply(new DefendCmd(act) { Side = side }).Ok);
        }
        Assert.True(imp.Possessed);
    }
}
