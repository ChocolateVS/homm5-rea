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
    [Fact]
    public void WitchHutAndTreeDrawFromTheirOwnSeed()
    {
        foreach (var id in new[] { "A2M1", "A1M2", "A1M5", "A2M11" })
        {
            Engine.Adventure g;
            try { g = f.NewGame(id); } catch { continue; }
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
                int r = ExeHashRandom.Range(ExeHashRandom.Hash(g.S.WorldSeed, hut.Index), 0, 0xb);
                Assert.Equal(Engine.Adventure.WitchHutSkills[r], g.WitchHutSkill(hut.Index));
            }
            if (tree != null)
            {
                h.Pos = tree.ActiveTiles.FirstOrDefault(tree.Pos);
                g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner });
                // 00b00a70: 008e7840(1, 100) on H(world seed, tree +8).
                int r = ExeHashRandom.Range(ExeHashRandom.Hash(g.S.WorldSeed, tree.Index), 1, 100);
                Assert.InRange(r, 1, 100);
                Assert.Equal(Engine.Adventure.TreeOfKnowledgeVariant(r), g.S.Obj(tree.Index).Variant);
            }
            return;
        }
        Assert.Fail("no witch hut or tree of knowledge on the test maps");
    }
}
