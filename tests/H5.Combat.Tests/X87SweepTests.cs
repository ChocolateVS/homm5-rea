using H5.Core.Numerics;

namespace H5.Combat.Tests;

/// <summary>
/// Rules sites converted by the x87 sweep (docs/rules/audit/x87_sweep.md): each case gives a different integer under the
/// double / round-to-nearest arithmetic the engine used before.
/// </summary>
[Collection("game")]
public class X87SweepTests(GameDataFixture f)
{
    /// <summary>
    /// 009844e0 / 00bbebd0: trunc(chop(clamp(chop(chop(level · per) + base), 0, 1) · 100)). Poisoner level 1 (0.1 + 0.02):
    /// chop(0.02f) + 0.1f = 0.11999999 → 11 (double: 12); Sacred Hammer level 1 (0.2 + 0.03) → 22 (double: 23).
    /// </summary>
    [Theory]
    [InlineData(1, 0.02, 0.1, 11)]
    [InlineData(3, 0.02, 0.1, 15)]
    [InlineData(2, 0.02, 0.1, 14)]
    [InlineData(1, 0.03, 0.2, 22)]
    [InlineData(4, 0.03, 0.2, 31)]
    [InlineData(40, 0.03, 0.2, 100)]
    public void SpecialistChanceChopsEachStep(int level, double per, double @base, int expected) =>
        Assert.Equal(expected, Battle.X87ChancePercent(level, (float)per, (float)@base));

    /// <summary>
    /// 00bc1a50: kills = chop(chop(chop(chop(l30 − l1) · (level − 1)) · 0.033333335f) + l1); a level-2 hero against a tier-1
    /// stack (2 → 12) kills 2.3333333 (chopped) → 30 HP give 69 damage (the double 2.33333… · 30 gave 70).
    /// </summary>
    [Fact]
    public void HeroStrikeKillsChopTheThirtiethStep()
    {
        var b = f.Duel("CREATURE_GOBLIN", 20, "CREATURE_IMP", 20);
        var l1 = f.Db.Stats.Array("combat/HeroSkills/Melee/HeroDamageLevel1");
        var l30 = f.Db.Stats.Array("combat/HeroSkills/Melee/HeroDamageLevel30");
        float k = X87.Add(X87.Mul(X87.Mul(X87.Sub((float)l30[0], (float)l1[0]), 1), 0.033333335f), (float)l1[0]);
        Assert.Equal(k, (float)b.HeroKills(2, 1));
        if (l1[0] == 2 && l30[0] == 12)
        {
            Assert.True(k < 7.0 / 3);
            Assert.Equal(69, X87.Fist(X87.Mul(b.HeroKills(2, 1), 30)));
        }
    }

    /// <summary>00bc1d5a..00bc1d7f / 00bc1e19..00bc1e3b: trunc(chop(chop(chop(p · level) + 1) · damage)) — 0.05f · 3 + 1 = 1.15 chopped
    /// to 1.1499999, · 20 = 22.999998 → 22 (double: 23).</summary>
    [Fact]
    public void LevelBonusFactorTruncatesTheChoppedProduct()
    {
        Assert.Equal(22, X87.Fist(X87.Mul(X87.Add(X87.Mul(3, 0.05f), 1f), 20)));
        Assert.Equal(23, (int)((3 * (double)0.05f + 1) * 20));
    }

    /// <summary>
    /// The combat AI's position value (00a58d30, 00bf9cc0, 00bf9b80, 00bfc4a0): factor(3, 1) = chop(chop(0.05f · 2) + 1) =
    /// 1.0999999 (double: 1.1), so 1000 shooter damage gives a power of 1099 (double: 1100).
    /// </summary>
    [Fact]
    public void PositionValueStepsAreChopped()
    {
        Assert.Equal(MathF.BitDecrement(1.1f), H5.Combat.AI.SideValue.Factor(3f, 1f));
        var own = new H5.Combat.AI.SideValue { ShooterAttack = 3f, ShooterDamage = 1000f, Damage = 1000, AttackLevel = 3f };
        var other = new H5.Combat.AI.SideValue { TroopsDefence = 1.5f };   // read as trunc(1.5) = 1
        Assert.Equal(1099, own.ShooterPower(other));
        Assert.Equal(1099, own.Power(other));
        Assert.Equal(1100, (int)((1 + 0.05 * 2) * 1000));
        // factor(3, 1) FIMUL 1000 FMUL bonus 1 (00bfc4a0 reads its own attack against 1.0).
        Assert.Equal(1099, own.DamageMeasure(new H5.Combat.AI.SideValue()));
    }
}
