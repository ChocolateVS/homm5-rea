using H5.Core.Data;
namespace H5.Combat.Tests;

/// <summary>Sweep 19 of the combat audit: rows traced against H5_Game.exe (docs/rules/audit/combat_sweep_19.md).</summary>
[Collection("game")]
public class AuditSweep19Tests(GameDataFixture f)
{
    // exe FUN_00b406e0 / FUN_005ac0b0: n = |dx| + 1, m = |dy| + 1, N = max; accumulators from 0 move an axis when they
    // reach N; the start first, the end last.
    [Fact]
    public void SummonOtherLineWalksLikeTheExe()
    {
        Assert.Equal([new Cell(0, 0), new Cell(1, 0), new Cell(2, 1), new Cell(3, 1)], Battle.ExeLine(new Cell(0, 0), new Cell(3, 1)));
        Assert.Equal([new Cell(5, 5), new Cell(4, 4), new Cell(3, 3)], Battle.ExeLine(new Cell(5, 5), new Cell(3, 3)));
        Assert.Equal([new Cell(2, 2)], Battle.ExeLine(new Cell(2, 2), new Cell(2, 2)));
    }

    // exe FUN_00b3c690 (anchors at the maximum corner): d + s2 − 1 below, d + 1 − s1 above, the larger axis.
    // FUN_00a69d80 / FUN_00af14e0: 2 world units per cell, a bigger stack averaged with anchor − (size − 1).
    [Fact]
    public void SummonOtherDistanceAndArenaPoint()
    {
        Assert.Equal(1, Battle.ExeFootprintDistance(new Cell(4, 4), 1, new Cell(5, 4), 1));
        Assert.Equal(0, Battle.ExeFootprintDistance(new Cell(4, 4), 2, new Cell(3, 4), 1));   // inside the 2×2 caster's column
        Assert.Equal(2, Battle.ExeFootprintDistance(new Cell(4, 4), 2, new Cell(6, 3), 1));
        Assert.Equal((5f, 9f, 0f), Battle.ExeArenaPoint(new Cell(4, 4), 1));
        Assert.Equal((4f, 8f, 0f), Battle.ExeArenaPoint(new Cell(4, 4), 2));
    }

    // exe FUN_0046ed30 / FUN_0046ee40: the angle's lengths come from a table square root indexed by the exponent's low bit
    // and the top 15 mantissa bits (the low 8 bits of the argument are dropped), each entry a 128-step double bisection.
    [Fact]
    public void SummonOtherAngleUsesTheTableSquareRoot()
    {
        Assert.Equal(0f, Battle.ExeTableSqrt(0f));
        Assert.Equal(2f, Battle.ExeTableSqrt(4f));
        Assert.Equal(3f, Battle.ExeTableSqrt(9f));
        Assert.Equal(0.5f, Battle.ExeTableSqrt(0.25f));
        Assert.Equal((float)Math.Sqrt(2.0), Battle.ExeTableSqrt(2f));
        // 2 + 255 ulp: the dropped low byte gives sqrt(2)'s entry, below the exact root.
        float x = BitConverter.UInt32BitsToSingle(0x400000ffu);
        Assert.Equal(Battle.ExeTableSqrt(2f), Battle.ExeTableSqrt(x));
        Assert.True(Battle.ExeTableSqrt(x) < (float)Math.Sqrt(x));
        // An argument with a clear low byte (52 = 4 Â· 13, a knight's-move vector at 2 world units per cell) gets the
        // rounded root.
        Assert.Equal((float)Math.Sqrt(52.0), Battle.ExeTableSqrt(52f));
    }

    // exe FUN_00979d50: the ring around the caster (FUN_00b3d010) walked towards the moved stack (FUN_00b5ff90); the
    // nearest by footprint gap, then the smallest angle to the moved stack. The engine took the nearest free cell.
    [Fact]
    public void SummonOtherBringsTheStackInLineNextToTheCaster()
    {
        var b = f.Duel("CREATURE_PEASANT", 10, "CREATURE_PEASANT", 10, 1, new Cell(1, 3), new Cell(8, 3));
        b.Begin();
        var u = b.State.Units[0]; var t = b.State.Units[1];
        Assert.Equal(new Cell(2, 3), b.ExeSummonOtherDestination(u, t));
        // the cell in line blocked: its walk stops one further (gap 2), so the two diagonal neighbours (gap 1, 45°) tie
        // and the battle RNG draws one of them.
        b.State.Obstacles.Add(new Cell(2, 3));
        var d = b.ExeSummonOtherDestination(u, t);
        Assert.Contains(d!.Value, new[] { new Cell(2, 2), new Cell(2, 4) });
        // already next to the caster in that line: the walk from its own cell ends on it (first cell = B → rejected), so
        // a small stack is moved to a diagonal neighbour.
        b.State.Obstacles.Clear();
        t.Pos = new Cell(2, 3);
        Assert.Contains(b.ExeSummonOtherDestination(u, t)!.Value, new[] { new Cell(2, 2), new Cell(2, 4) });
    }

    // exe FUN_00420360 / FUN_0041fa40 / FUN_0041fb80: tile = world · 0.5, lerp-form bilinear (x first) of chunk 5 plus
    // chunk 13, indices clamped but the fraction from the unclamped floor; underground minus (byte-bilinear plateau − 16)
    // × 1.125 with each byte lerp truncated; the scene's AdditionalHeight on top.
    [Fact]
    public void ArenaHeightSamplerFollowsTheExe()
    {
        // 3 × 3 vertices: rows (0, 1, 2), (4, 5, 6), (8, 10, 12)
        float[] h = [0, 1, 2, 4, 5, 6, 8, 10, 12];
        var s = new H5.Core.Data.ArenaTerrainSampler(3, h, null, null, false, 0f);
        Assert.Equal(0f, s.Height(0f, 0f));
        Assert.Equal(5f, s.Height(2f, 2f));
        Assert.Equal(2.5f, s.Height(1f, 1f));                 // tile (0.5, 0.5): r0 = 0.5, r1 = 4.5
        Assert.Equal(7.875f, s.Height(2.5f, 3f));             // tile (1.25, 1.5): r0 = 5.25, r1 = 10.5
        // beyond the last vertex: both indices clamp to it, the fraction (from the unclamped floor) no longer matters
        Assert.Equal(12f, s.Height(9f, 9f));
        Assert.Equal(0f, s.Height(-3f, -3f));
        // the second grid adds, AdditionalHeight adds
        var s2 = new H5.Core.Data.ArenaTerrainSampler(3, h, [1, 1, 1, 1, 1, 1, 1, 1, 1], null, false, 0.5f);
        Assert.Equal(4f, s2.Height(1f, 1f));
        // underground: plateau bytes 16 → no term, 32 → − 18; a lerp between 16 and 32 at fx = 0.5 is 24 → − 9
        byte[] p = [16, 32, 32, 16, 32, 32, 16, 32, 32];
        var s3 = new H5.Core.Data.ArenaTerrainSampler(3, h, null, p, true, 0f);
        Assert.Equal(0f, s3.Height(0f, 0f));
        Assert.Equal(5f - 18f, s3.Height(2f, 2f));
        Assert.Equal(2.5f - 9f, s3.Height(1f, 1f));
        // absent plateau grid underground = 0x20 everywhere; on the surface the grid is not read
        Assert.Equal(5f - 18f, new H5.Core.Data.ArenaTerrainSampler(3, h, null, null, true, 0f).Height(2f, 2f));
        Assert.Equal(5f, new H5.Core.Data.ArenaTerrainSampler(3, h, null, p, false, 0f).Height(2f, 2f));
    }

    // exe FUN_00af14e0 over the scene (FUN_0050f6c0: origin = 2 × MountPoint.Pos): every arena and siege scene of the data
    // gives its cell table; FUN_00a69d80: a 2 × 2 stack's point is the mean of its two corner cells' points, Z included.
    [Fact]
    public void BattlesCarryTheSceneCellHeights()
    {
        Assert.NotEmpty(f.Db.Arenas);
        var missing = new List<string>(); int flat = 0;
        foreach (var a in f.Db.Arenas.Values)
        {
            if (a.Heights == null) { missing.Add(a.Name); continue; }
            Assert.Equal((16, 12, 16 * 12), (a.Heights!.Width, a.Heights.Height, a.Heights.Z.Length));
            flat += a.Heights.Z.Distinct().Count() == 1 ? 1 : 0;
        }
        // Beach_Sant_Small_01 (a misnamed leftover) has no scenery map
        Assert.Subset(new HashSet<string> { "Beach_Sant_Small_01" }, missing.ToHashSet());
        Assert.InRange(flat, 1, f.Db.Arenas.Count - 10);   // many arenas are level, many are not
        foreach (var t in f.Db.TownCombat.Values.Where(t => t.Scenery != null))
        {
            Assert.True(t.Heights != null, t.Town);
            Assert.Equal((18, 16), (t.Heights!.Width, t.Heights.Height));
        }
        Assert.Null(f.Duel("CREATURE_PEASANT", 10, "CREATURE_PEASANT", 10).State.CellHeights);   // no scene: a flat field
        var st = BattleSetup.Create(f.Db, new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } }, 1, skipTactics: true, arena: "Beach_Grass_Big_01");
        var tb = st.CellHeights;
        Assert.NotNull(tb);
        Assert.Same(f.Db.Arenas["Beach_Grass_Big_01"].Heights, tb);
        Assert.True(tb!.Z.Distinct().Count() > 1);
        // derived data: not in the serialized state, found again from the state's scene
        Assert.DoesNotContain("CellHeights", st.Serialize());
        Assert.Same(tb, BattleSetup.CellHeightsOf(f.Db, BattleState.Deserialize(st.Serialize())));
        var siege = BattleSetup.Create(f.Db, new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } },
            new ArmySetup { Army = { new ArmySlot("CREATURE_PEASANT", 10) } }, 1, skipTactics: true,
            siege: new SiegeSetup { Town = f.Db.TownCombat.Values.First(t => t.Heights != null).Town, FortLevel = 3 });
        Assert.Same(f.Db.TownCombat[siege.Siege!.Town].Heights, siege.CellHeights);
        var one = Battle.ExeArenaPoint(new Cell(4, 4), 1, tb);
        Assert.Equal(tb!.Point(6, 5), one);
        Assert.Equal(tb.OriginX + 2f * (6 - 1.5f), one.X);
        Assert.Equal(tb.OriginY - 24f + 2f * (5 + 0.5f), one.Y);
        var lo = tb.Point(5, 4);
        Assert.Equal(((one.X + lo.X) * 0.5f, (lo.Y + one.Y) * 0.5f, (lo.Z + one.Z) * 0.5f), Battle.ExeArenaPoint(new Cell(4, 4), 2, tb));
    }

    // exe 00979e0e..00979fef: Z is in both lengths and the dot product. On a slope the two diagonal candidates of a
    // blocked line no longer tie: the one whose direction from the caster is nearer the moved stack's wins outright.
    [Fact]
    public void SummonOtherAngleTakesTheTerrainHeight()
    {
        var b = f.Duel("CREATURE_PEASANT", 10, "CREATURE_PEASANT", 10, 1, new Cell(1, 3), new Cell(8, 3));
        b.Begin();
        var u = b.State.Units[0]; var t = b.State.Units[1];
        // a field rising 1 per cell along +y only under row 4 and above: the caster and the moved stack at the same height
        var z = new float[16 * 12];
        for (int y = 0; y < 12; y++) for (int x = 0; x < 16; x++) z[y * 16 + x] = y >= 5 ? 3f : 0f;
        b.State.CellHeights = new H5.Core.Data.ArenaCellHeights { Width = 16, Height = 12, Z = z };
        b.State.Obstacles.Add(new Cell(2, 3));
        // (2, 2): flat, 45° from the line; (2, 4): 3 up, its direction further from the level line → (2, 2) alone
        for (int i = 0; i < 8; i++) Assert.Equal(new Cell(2, 2), b.ExeSummonOtherDestination(u, t));
        float flat = Battle.ExeSummonOtherAngle((0, 0, 0), (14, 0, 0), (2, -2, 0)), up = Battle.ExeSummonOtherAngle((0, 0, 0), (14, 0, 0), (2, 2, 3));
        Assert.True(flat < up - 0.001f);
    }
}
