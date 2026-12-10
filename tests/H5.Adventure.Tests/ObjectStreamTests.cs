using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// Per-object hashed draws (H5_Game.exe 008e7860 / 008e7930 → 00b62340 adler32 seed, 008e7840 → 008e77e0): a Witch Hut,
/// Tree of Knowledge, abandoned mine and Sphinx draw from H(world seed (world vf 0x124 = +0x50), object +8 [, 0]), so the
/// result does not depend on what the game drew before.
/// </summary>
[Collection("adv")]
public class ObjectStreamTests(Fixture f)
{
    /// <summary>The world seed is the version tracker's first draw from the game seed (0050bcf0 at 00997bee): the MS LCG twice,
    /// (s2 &lt;&lt; 6) ^ (s1 &gt;&gt; 7) with an arithmetic shift.</summary>
    [Theory]
    [InlineData(0, -1981557827)]
    [InlineData(1, 150860549)]
    [InlineData(123456789, -1460364713)]   // the tracker's own default seed 0x75bcd15 (0050dfe0)
    [InlineData(-1, 181000949)]
    public void WorldSeedIsTheTrackersFirstDraw(int gameSeed, int worldSeed) => Assert.Equal(worldSeed, ExeHashRandom.WorldSeed(gameSeed));

    [Fact]
    public void ANewGameTakesItsWorldSeedFromTheGameSeed()
    {
        var g = f.NewGame("A2M1", seed: 7);
        Assert.Equal(ExeHashRandom.WorldSeed(7), g.S.WorldSeed);
    }

    [Fact]
    public void WitchHutAndTreeDrawFromTheirOwnSeed()
    {
        foreach (var id in new[] { "A2M1", "A1M2", "A1M5", "A2M11" })
        {
            if (!f.HasMap(id)) continue;
            var g = f.NewGame(id);
            var hut = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Building && o.Shared.Type == "BUILDING_WITCH_HUT");
            var tree = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Building && o.Shared.Type == "BUILDING_TREE_OF_KNOWLEDGE");
            if (hut == null && tree == null) continue;
            var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
            h.MovePoints = h.MaxMovePoints = 100000;
            for (int k = 0; k < 17; k++) g.S.Rng.Next(100);   // the game RNG's state does not matter
            if (hut != null)
            {
                h.Pos = hut.ActiveTiles.FirstOrDefault(hut.Pos);
                g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner });
                // 00b00af0: 008e7840(0, 0xb) on H(world seed, hut +8); table 00f74318.
                int r = ExeHashRandom.Range(ExeHashRandom.Hash(g.S.WorldSeed, g.WorldId(hut.Index)), 0, 0xb);
                Assert.Equal(Engine.Adventure.WitchHutSkills[r], g.WitchHutSkill(hut.Index));
            }
            if (tree != null)
            {
                h.Pos = tree.ActiveTiles.FirstOrDefault(tree.Pos);
                g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner });
                // 00b00a70: 008e7840(1, 100) on H(world seed, tree +8).
                int r = ExeHashRandom.Range(ExeHashRandom.Hash(g.S.WorldSeed, g.WorldId(tree.Index)), 1, 100);
                Assert.InRange(r, 1, 100);
                Assert.Equal(Engine.Adventure.TreeOfKnowledgeVariant(r), g.S.Obj(tree.Index).Variant);
            }
            return;
        }
        Assert.Fail("no witch hut or tree of knowledge on the test maps");
    }

    [Fact]
    public void TreasuresDrawTheirAmountFromTheirOwnSeed()
    {
        var g = f.NewGame("A2M1");
        int checkedPiles = 0;
        foreach (var o in g.Map.Objects.Where(o => o.Kind == ObjectKind.Treasure))
        {
            var os = g.S.Obj(o.Index);
            int min = o.Shared.MinResource, max = Math.Max(min, o.Shared.MaxResource);
            // 00a82720: amount = custom, else 008e77e0(&H(world seed, object +8), Min, Max); the campfire always rolls.
            int st = ExeHashRandom.Hash(g.S.WorldSeed, g.WorldId(o.Index));
            bool roll = !o.TreasureCustom || o.Shared.Type == "TREASURE_CAMPFIRE";
            int amount = roll ? ExeHashRandom.Next(ref st, min, max) : o.TreasureAmount;
            switch (o.Shared.Type)
            {
                case "TREASURE_WOOD" or "TREASURE_ORE": Assert.Equal(amount, os.Amount); checkedPiles++; break;
                case "TREASURE_GOLD": Assert.Equal(amount * 100, os.Amount); checkedPiles++; break;
                case "TREASURE_CAMPFIRE": Assert.Equal((amount % 6, amount / 6), (os.ResourceKind, os.Amount)); checkedPiles++; break;
            }
        }
        Assert.True(checkedPiles > 0);
    }

    [Fact]
    public void FortunateAdventurerDrawsFromTheTreasureStreamAfterItsAmount()
    {
        var g = f.NewGame("A2M1");
        var o = g.Map.Objects.First(x => x.Kind == ObjectKind.Treasure && x.Shared.Type is "TREASURE_WOOD" or "TREASURE_ORE"
                                         && x.ActiveTiles.Any() && g.S.Obj(x.Index).Guards.Count == 0);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.Perks.Add("HERO_SKILL_FORTUNATE_ADVENTURER");
        h.MovePoints = h.MaxMovePoints = 100000;
        var os = g.S.Obj(o.Index);
        os.Amount = 40;
        int st = ExeHashRandom.Hash(g.S.WorldSeed, g.WorldId(o.Index));
        if (!o.TreasureCustom) ExeHashRandom.Next(ref st, o.Shared.MinResource, Math.Max(o.Shared.MinResource, o.Shared.MaxResource));
        // 00b4b540: 008e7840(state, 5, 25) with the state the amount draw left (00a82a97).
        int want = 40 + Math.Max(1, ExeHashRandom.Range(st, 5, 25) * 40 / 100);
        int kind = os.ResourceKind, before = g.Current.Purse[kind];
        for (int k = 0; k < 13; k++) g.S.Rng.Next(100);   // the game RNG's state does not matter
        h.Pos = o.ActiveTiles.First();
        Assert.True(g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Ok);
        Assert.Equal(before + want, g.Current.Purse[kind]);
    }

    [Fact]
    public void SphinxAnswersAreOrderedFromTheSphinxSeed()
    {
        foreach (var id in new[] { "A2M7", "A2M1" })
        {
            if (!f.HasMap(id)) continue;
            var g = f.NewGame(id);
            var sphinx = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Sphinx);
            if (sphinx == null) continue;
            for (int k = 0; k < 7; k++) g.S.Rng.Next(100);   // the game RNG's state does not matter
            var (order, correct) = g.SphinxAnswerOrder(sphinx, 4);
            int want = ExeHashRandom.Range(ExeHashRandom.Hash(g.S.WorldSeed, g.WorldId(sphinx.Index), 1), 0, 2);
            Assert.Equal(want, correct);
            Assert.Equal(0, order[correct]);
            // The first wrong slot draws over the three wrong answers 1..3 with H(seed, id, slot + 2).
            int first = correct == 0 ? 1 : 0;
            Assert.Equal(1 + ExeHashRandom.Range(ExeHashRandom.Hash(g.S.WorldSeed, g.WorldId(sphinx.Index), first + 2), 0, 2), order[first]);
            Assert.Equal(order, g.SphinxAnswerOrder(sphinx, 4).Order);   // the same at every visit
            return;
        }
        Assert.Fail("no sphinx on the test maps");
    }
}
