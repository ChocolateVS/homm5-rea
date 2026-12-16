using H5.Adventure.AI;

namespace H5.Adventure.Tests;

/// <summary>x87 steps of the adventure AI valuations (docs/rules/audit/x87_sweep.md, "Adventure AI valuations").</summary>
public class AiX87Tests
{
    [Fact]
    public void Old_target_value_chops_a_negative_value_to_float()
    {
        // 00a78a74: FILD qword, FSTP float (chop): −16777219 → −16777218 (round-to-nearest gave −16777220).
        Assert.Equal(-16777218 + 20, OriginalAdventureAI.OldTargetValue(-16777219, 1.0f));
    }

    [Fact]
    public void Randomized_value_chops_the_product_before_the_hundredth()
    {
        // 00a78b0a..00a78b1a: chop(chop(r · v) · 0.01f), r = 9 + 100 − 50 = 59; the double product gave 360595013.
        Assert.Equal(360594976, OriginalAdventureAI.RandomizedValue(611178003, 9, 50));
    }

    [Fact]
    public void Growth_value_chops_the_reciprocal_of_the_days_left()
    {
        // 004eb480: ftol(chop(gw · chop(1 / (15 − 2 · day)))); the double product gave 1 for gw = 13 on day 1.
        Assert.Equal(0, OriginalAdventureAI.GrowthValue(13, 1));
        Assert.Equal(1, OriginalAdventureAI.GrowthValue(14, 1));
        Assert.Equal(9, OriginalAdventureAI.GrowthValue(30, 6));   // 30 / 3 → 9 (exe), the double gave 10
    }
}
