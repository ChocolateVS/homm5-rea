using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// StartCombat's AdvMapTownCombat arena (the ambush: CCreateAmbushForHeroCmd → hero +0x31c → 00b587b0 → loader 00854e10 →
/// 00854540): the record's walls, every item at level 1, for a defender without a town (C6M5's FinalCombat MAGIC_WALL).
/// </summary>
[Collection("adv")]
public class AmbushArenaTests(Fixture f)
{
    const string FinalCombat = "/Arenas/CombatArena/FinalCombat/FinalCombat.(AdvMapTownCombat).xdb#xpointer(/AdvMapTownCombat)";

    [SkippableFact]
    public void A_town_combat_arena_builds_its_walls_for_the_ambush()
    {
        Require.That(f.Core.ArenaTownCombatKey(FinalCombat) != null, "the FinalCombat arena record");
        var g = f.NewGame("A2M11");
        var att = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var def = g.S.Heroes.First(x => x.Alive && x.Owner >= 0 && x.Owner != att.Owner);
        g.ScriptStartBattle(att, def.Id, -1, att.Pos, def.Army.Live().Select(s => s.Snapshot()).ToList(), false, FinalCombat);
        Assert.NotNull(g.S.Battle?.Arena);
        var state = g.CreatePendingBattle(7);
        Assert.NotNull(state.Siege);
        Assert.Equal(["MAGIC_WALL"], state.Siege!.Buildings.Select(b => b.Type));
        Assert.Contains(state.Units, u => u.Side == 0 && u.CreatureId == "WAR_MACHINE_CATAPULT");

        // Any other arena string (or none) leaves the field battle as it was.
        g.S.Battle = null;
        g.ScriptStartBattle(att, def.Id, -1, att.Pos, def.Army.Live().Select(s => s.Snapshot()).ToList(), false, "");
        Assert.Null(g.S.Battle?.Arena);
        Assert.Null(g.CreatePendingBattle(7).Siege);
    }
}
