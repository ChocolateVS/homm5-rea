using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>
/// The cast flow of the combat screen (exe: book pick 00542f40, Special button 00544f60, hover 00548270): a spell whose
/// record is not IsAimed (+0xcc, FUN_00a344a0) is cast at once (00542420), an aimed one is armed and aimed with the cursor.
/// </summary>
[Collection("game")]
public class CastFlowTests(GameDataFixture f)
{
    [Fact]
    public void UntargetedSpellsAreExactlyTheOnesTheDataDoesNotAim()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_PEASANT", 30, posA: new Cell(1, 4), posB: new Cell(10, 4));
        var bad = new List<string>();
        foreach (var sp in f.Db.Spells.Values.OrderBy(s => s.Index))
        {
            if (sp.Index < 0 || !sp.IsCombatSchool || sp.School == "MAGIC_SCHOOL_RUNIC") continue;
            bool none = b.TargetingOf(sp) == Battle.SpellTargeting.None;
            if (none == sp.IsAimed) bad.Add($"{sp.Id}(aimed={sp.IsAimed},ours={b.TargetingOf(sp)})");
            if (sp.Id.StartsWith("SPELL_EMPOWERED_") && f.Db.Spell("SPELL_" + sp.Id["SPELL_EMPOWERED_".Length..]) is { } bs && b.TargetingOf(bs) != b.TargetingOf(sp)) bad.Add($"{sp.Id}(base={b.TargetingOf(bs)},ours={b.TargetingOf(sp)})");
        }
        Assert.True(bad.Count == 0, string.Join(" ", bad));
    }

    // The book entry of each activated ability (game AbilityBook.EntryFor: 00b54770's perk entries, the creature
    // records' spell lists): the abilities the engine uses at once are exactly the entries the data does not aim.
    [Fact]
    public void UntargetedAbilitiesAreExactlyTheEntriesTheDataDoesNotAim()
    {
        var entry = new Dictionary<string, string>
        {
            ["DIVINE_GUIDANCE"] = "SPELL_ENCOURAGE", ["RETALIATION_STRIKE"] = "SPELL_HOLY_CHARGE", ["BENEDICTION"] = "SPELL_PRAYER",
            ["MARK_OF_DAMNED"] = "SPELL_DEMONIC_STRIKE", ["CONSUME_CORPSE"] = "SPELL_CONSUME_CORPSE", ["MARK_OF_NECROMANCER"] = "SPELL_SPIRIT_LINK",
            ["BANSHEE_HOWL"] = "SPELL_DEATH_SCREAM", ["RAIN_OF_ARROWS"] = "SPELL_MULTISHOT", ["POWERFUL_BLOW"] = "SPELL_EFFECT_POWERFULL_BLOW",
            [Ab.BalorSummoning] = "SPELL_ABILITY_SUMMON_BALOR", [Ab.RandomCaster] = "SPELL_ABILITY_RANDOM_CAST_DARK",
            [Ab.RandomCasterBless] = "SPELL_ABILITY_RANDOM_CAST_DARK_LIGHT", [Ab.Gating] = "SPELL_ABILITY_GATING",
            ["FIRST_AID"] = "SPELL_EFFECT_FIRST_AID_TENT_HEAL", ["PLAGUE_TENT"] = "SPELL_EFFECT_FIRST_AID_TENT_PLAGUE",
        };
        var rows = new (string Ability, bool AtOnce)[]
        {
            ("ABILITY_SEDUCE", false), ("BANISH", true), ("BANSHEE_HOWL", true), ("BENEDICTION", true), ("CONSUME_ARTIFACT", false),
            ("CONSUME_CORPSE", false), ("DIVINE_GUIDANCE", false), ("FIRST_AID", false), ("MARK_OF_DAMNED", false), ("MARK_OF_NECROMANCER", false),
            ("MARK_OF_WIZARD", false), ("PLAGUE_TENT", false), ("POWERFUL_BLOW", false), ("RAIN_OF_ARROWS", true), ("RETALIATION_STRIKE", false),
            (Ab.AmmoSteal, false), (Ab.BalorSummoning, false), (Ab.BattleDive, false), (Ab.BerserkerRage, true), (Ab.CallLightning, false),
            (Ab.CallStorm, false), (Ab.Dash, true), (Ab.DeathWail, true), (Ab.DefileMagic, false), (Ab.Explosion, true), (Ab.Flamestrike, false),
            (Ab.Gating, false), (Ab.HarmTouch, false), (Ab.HarpoonStrike, false), (Ab.Incinerate, false), (Ab.Invisibility, true),
            (Ab.LayHands, false), (Ab.Leap, false), (Ab.LuckGambler, false), (Ab.ManaFeed, true), (Ab.OrderOfChief, false), (Ab.PackDive, false),
            (Ab.PowerFeed, true), (Ab.RageOfForest, true), (Ab.RandomCaster, false), (Ab.RandomCasterBless, false), (Ab.Repair, false),
            (Ab.ResurrectAllies, false), (Ab.Sabotage, false), (Ab.SacrificeGoblin, false), (Ab.ScatterShot, false), (Ab.Scavenger, false),
            (Ab.SetSnares, false), (Ab.StormBolt, false), (Ab.SummonOther, false), (Ab.SwallowGoblin, false), (Ab.SyphonMana, true),
            (Ab.TreeantUnion, false),
        };
        var bad = new List<string>();
        int seen = 0;
        foreach (var (a, atOnce) in rows)
        {
            string id = entry.TryGetValue(a, out var e) ? e : a.StartsWith("ABILITY_") ? "SPELL_" + a : "SPELL_ABILITY_" + a;
            if (f.Db.Spell(id) is not { } sp) continue;   // not in this data set
            seen++;
            if (atOnce == sp.IsAimed) bad.Add($"{a}(aimed={sp.IsAimed})");
        }
        Assert.True(seen > 40 && bad.Count == 0, $"{seen} " + string.Join(" ", bad));
    }

    // exe 00a44150: Catmull-Rom over the path points by chord length; the facing is the tangent.
    [Fact]
    public void WalkFollowsTheExeSplineAndFacesItsTangent()
    {
        var p = new List<(float X, float Y, float Z)> { (0, 0, 0), (2, 0, 0), (4, 0, 0), (4, 2, 0) };
        var l = ExePathSpline.Lengths(p);
        Assert.Equal([0f, 2f, 4f, 6f], l);
        // Nodes are met exactly; at the corner node the tangent is half the chord from the cell before to the cell after.
        var (pos, tan) = ExePathSpline.At(p, l, 4f);
        Assert.Equal((4f, 0f, 0f), pos);
        Assert.Equal((1f, 1f, 0f), tan);
        // First segment eases in: P0 + (m0·u + b·u² + a·u³) with m0 = 1, m1 = 2, D = 1, a = −1, b = 2 → u = 0.5: 0.875.
        Assert.Equal((0.875f, 0f, 0f), ExePathSpline.At(p, l, 1f).Pos);
        // A two-point path: P0 + Δ(0.5u + 1.5u² − u³).
        var q = new List<(float X, float Y, float Z)> { (0, 0, 0), (0, 8, 0) };
        Assert.Equal((0f, 8f * (0.125f + 0.09375f - 0.015625f), 0f), ExePathSpline.At(q, ExePathSpline.Lengths(q), 2f).Pos);
        Assert.Equal((0f, 8f, 0f), ExePathSpline.At(q, ExePathSpline.Lengths(q), 99f).Pos);
    }
}
