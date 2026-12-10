using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// Sacrificial Altar (BUILDING_SACRIFICIAL_ALTAR, building type 0x74): sacrifice creatures of the hero's army for
/// experience. Exe: CSacrificeCreatureOnAltar (vtable 0xe0edd4, built by FUN_007b7270 from the altar screen with the
/// whole stack's count, execute 00429cb0) → the building's altar interface (+0x80) slot 0 = 00b00e30.
/// </summary>
public sealed record SacrificeCreatureOnAltarCmd(int HeroId, int Object, int Slot, int Count) : AdvCommand;

/// <summary>
/// Sacrificial Altar: sacrifice the artifact at a hero's slot for experience (0..9 paper doll, (row + 1) * 1024 + column a
/// backpack entry). Exe: CSacrificeArtifactOnAltar (vtable 0xe0edf8, built by FUN_00624cf0 from the marketplace screen's
/// artifact page in sacrifice mode (006235e0) with the hero, the altar and the slot 00b4d870 gives for the selected
/// artifact; execute 00429d20) → altar slot 4 = 00b01120.
/// </summary>
public sealed record SacrificeArtifactOnAltarCmd(int HeroId, int Object, int Slot) : AdvCommand;

/// <summary>An artifact given up at the Sacrificial Altar (experience before the hero's modifiers).</summary>
public sealed record ArtifactSacrificed(int HeroId, string Artifact, int Experience) : AdvEvent;

public sealed partial class Adventure
{
    public const string SacrificialAltar = "BUILDING_SACRIFICIAL_ALTAR";

    /// <summary>
    /// 00b00e30: experience = trunc((hit points with the hero's bonuses, FUN_004bc470) × count (32-bit IMUL) ×
    /// SacrificialAltar_CreatureHitsToExpCoef (RPGStats+0x1c4, float), x87 FISTP with truncation), before the
    /// hero's experience modifiers.
    /// </summary>
    public int AltarCreatureExperience(HeroState h, string creature, int count)
    {
        float coef = (float)Core.Stats.Get("adventure/SacrificialAltar_CreatureHitsToExpCoef", 3);
        int hp = unchecked(CreatureHitPoints(h, creature) * count);
        return (int)Math.Truncate(hp * (double)coef);
    }

    /// <summary>
    /// 00b01120 (and the page's texts 00623160 / 00622650): experience = trunc(the artifact's cost FUN_00ca6410 — with the
    /// world's week (vf 0xb0), so halved in the Week of Trade, <see cref="MerchantPrice"/> — × SacrificialAltar_
    /// ArtifactCostOfGoldToExpCoef (RPGStats +0x1c0, float; stock 0.5, MMH55 0.250001)), the product chopped to a float,
    /// before the hero's experience modifiers.
    /// </summary>
    public int AltarArtifactExperience(string artifact)
    {
        if (!Core.Artifacts.ContainsKey(artifact)) return 0;
        float coef = (float)Core.Stats.Get("adventure/SacrificialAltar_ArtifactCostOfGoldToExpCoef", 0.5);
        return (int)H5.Core.Numerics.X87.Mul(MerchantPrice(artifact), coef);
    }

    /// <summary>
    /// The altar's visit (005a5d90 at 005a86c2..005a8732): hero vf 0x254 (race) in group 2 of 0045a0e0 (Dungeon,
    /// Necropolis, Inferno, Stronghold) opens the creature screen (007b7050); any other race opens the marketplace screen's
    /// artifact page in sacrifice mode (0062d770 with the altar).
    /// </summary>
    public static bool AltarTakesCreatures(HeroState h) =>
        h.Town is "TOWN_DUNGEON" or "TOWN_NECROMANCY" or "TOWN_INFERNO" or "TOWN_STRONGHOLD";

    /// <summary>
    /// The altar's first sacrifice ever (00b00ffe / 00b01333: building byte +0xe8 clear) calls the visit-effect helper
    /// 00af9a10(ECX, hero, 0, key = the building's vf 0 (00454770, no arguments), building +0xec, morale 0, luck 2) — the
    /// pushes 2 / 0 / +0xec meant for it stay on the stack across the key call — then sets +0xe8 for good. 00af9a10 adds
    /// luck +2 until the next battle with an ICON_LUCK flyoff unless the hero already holds an effect of that key (vf 0x1fc),
    /// in which case nothing is shown; the flag is set either way.
    /// </summary>
    void AltarFirstSacrifice(HeroState h, int obj)
    {
        var os = S.Obj(obj);
        if (os.AltarBlessed) return;
        os.AltarBlessed = true;
        if (!h.VisitedSinceBattle.Add(obj)) return;
        h.NextBattleLuck += 2;
        Emit(new ObjectVisited(h.Id, obj, "battlebonus:0=2"));
    }

    string? AltarHero(int heroId, int obj, out HeroState h)
    {
        h = S.Hero(heroId)!;
        if (h == null || !h.Alive || h.Owner != Current.Index) return "not your hero";
        if (obj < 0 || obj >= Map.Objects.Count || O(obj).Shared.Type != SacrificialAltar) return "not a sacrificial altar";
        return null;
    }

    string? DoSacrificeCreatureOnAltar(SacrificeCreatureOnAltarCmd c)
    {
        if (AltarHero(c.HeroId, c.Object, out var h) is { } err) return err;
        // 00b00e30: slot in the army, 0 < count ≤ the stack's count; no other condition (the last stack may go).
        if (c.Slot is < 0 or >= State.Army.Slots || h.Army[c.Slot] is not { Count: > 0 } s) return "no such stack";
        if (c.Count <= 0 || c.Count > s.Count) return "bad count";
        int exp = AltarCreatureExperience(h, s.Creature, c.Count);
        // 00b00e30: the stack loses the creatures (004bad00, the same stack object) or leaves the army (army vf 0x14).
        if (c.Count < s.Count) s.Count -= c.Count; else h.Army[c.Slot] = null;
        Emit(new ArmyChanged(h.Id, -1));
        // hero +0x19c (experience modifiers, FUN_00b4bbb0) then +0x198 (add).
        GainExperience(h, exp);
        AltarFirstSacrifice(h, c.Object);
        return null;
    }

    string? DoSacrificeArtifactOnAltar(SacrificeArtifactOnAltarCmd c)
    {
        if (AltarHero(c.HeroId, c.Object, out var h) is { } err) return err;
        // 00b01120: a paper-doll position 0..9 or a backpack entry inside its row (00433da0); the artifact there must be live
        // (006cbbf0). Hero vf 0x90 takes it, then +0x19c (modifiers) / +0x198 (add) the experience.
        if (ArtifactAtSlot(h, c.Slot) is not { } art) return "no artifact there";
        int exp = AltarArtifactExperience(art);
        TakeInstance(h, art, c.Slot is >= 0 and < 10);
        TakeFromSlot(h, c.Slot);
        Emit(new ArtifactSacrificed(h.Id, art, exp));
        GainExperience(h, exp);
        AltarFirstSacrifice(h, c.Object);
        return null;
    }
}
