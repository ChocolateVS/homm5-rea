using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>
/// The duel preset price 009ab5e0 (Maps/DuelPresets/dpcoeff.xdb) and the custom-presets filter 007c56e0
/// (docs/rules/AUDIT_UI.md "Custom presets price combo"). Expected prices were worked out by hand from the paks
/// (war machine / creature / artifact / spell PresetPrice, else Power × count / 10, CostOfGold / 10, Level × 0).
/// </summary>
[Collection("adv")]
public class DuelPresetPriceTests(Fixture f)
{
    [Theory]
    [InlineData(0, 20974, 19226)]    // AdvMapHero1
    [InlineData(3, 21640, 19280)]    // InfernoPreset1
    [InlineData(13, 22401, 16921)]   // AcademyPreset2
    [InlineData(15, 23092, 19047)]   // DungeonPreset1
    [InlineData(21, 14919, 19052)]   // StrongHoldPreset1
    public void PresetPriceFollowsTheExe(int index, int stock, int mmh55)
    {
        var p = f.Core.DuelPresets.Single(d => d.Index == index);
        Assert.Equal(DataFixture.Pick(stock, mmh55), DuelPresetPrice.Cost(f.Core, p));
    }

    [Fact]
    public void FilterKeepsThePresetsInTheBand()
    {
        var db = f.Core;
        Assert.Equal(db.DuelPresets.Select(p => p.Index), DuelPresetPrice.Filter(db, 0, 0));
        var band = DuelPresetPrice.Filter(db, 15001, 22000);
        Assert.Equal(db.DuelPresets.Where(p => DuelPresetPrice.Cost(db, p) is >= 15001 and <= 22000 && DuelPresetPrice.PassesTracedChecks(p))
            .Select(p => p.Index), band);
        // MMH 5.5's presets have 22 attribute points: the preset check (sum < 20) drops every one from a custom list
        Assert.Equal(DataFixture.Pick(true, false), band.Count > 0);
        Assert.Empty(DuelPresetPrice.Filter(db, 1, 1000));
        // max < 0: no upper bound
        Assert.Equal(db.DuelPresets.Where(DuelPresetPrice.PassesTracedChecks).Select(p => p.Index), DuelPresetPrice.Filter(db, 1, -1));
    }
}
