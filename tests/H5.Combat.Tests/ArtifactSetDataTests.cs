using H5.Core.Data;
using H5.TestSupport;

namespace H5.Combat.Tests;

/// <summary>
/// The artifact set records the set tooltip lines read (00ca6f70 through the set manager, vtable 00e7aaf0): name,
/// description, combined descriptions per piece count, hero class bonuses, members with their combine flags.
/// </summary>
[Collection("game")]
public class ArtifactSetDataTests(GameDataFixture f)
{
    [Fact]
    public void DwarvenSetRecordCarriesItsTooltipTexts()
    {
        var set = f.Db.ArtifactSetDefs.Single(s => s.Effect == "ARTFSET_EFFECT_DWARVEN");
        Assert.Equal(f.Db.ArtifactSets.Keys.ToList(), f.Db.ArtifactSetDefs.Select(s => s.Effect).ToList());
        Assert.NotEmpty(set.Name);
        Assert.Equal("", set.Description);   // Dwarven_Desc.txt is empty in the data
        Assert.Contains(set.ClassBonuses, b => b.HeroClass == "HERO_CLASS_RUNEMAGE" && (DataFixture.Mmh55 || b.Text.Length > 0));
        Assert.True(set.CombinedDescriptions.Count >= 2);
        Assert.Equal("", set.CombinedDescriptions[0]);
        Assert.NotEmpty(set.CombinedDescriptions[1]);
        // MMH55 empties the members (its sets are scripted), so no artifact names a set there.
        Assert.Equal(DataFixture.Mmh55 ? 0 : 4, set.Members.Count);
        Assert.All(set.Members, m => Assert.True(m.CombinesAtPuton && !m.CombinesAtBackpack));
    }
}
