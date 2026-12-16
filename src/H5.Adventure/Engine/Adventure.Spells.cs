using H5.Core.Numerics;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

// Adventure-map spells (GameMechanics/Spell/Adventure_Spells, MAGIC_SCHOOL_ADVENTURE). Mana costs are the
// spells' TrainedCost; the rules are the can-cast check 008652f0 and the cast 008656e0 (switch on the spell id):
//   Instant Travel (SPELL_DIMENSION_DOOR, 15 mana): case 0x32: same floor, dx² + dy² ≤ 64,
//     needs half the day's movement (vf 0xfc / 2 ≤ vf 0xf4) and takes it (clamped at 0); land to land or sea to sea
//     only (FUN_008649f0).
//   Town Portal (SPELL_TOWN_PORTAL, 20 mana): case 0x33: not in a boat (vf 0x24), to the town of 00865170 / 00ccf6e0
//     (see PortalTown); no movement test; the cast sets the movement to 0 (vf 0x100(0)).
//   Summon Creatures (SPELL_SUMMON_CREATURES): case 0xea: the movement left ≥ SummonMoveCost (00864830) and a town
//     (00ccf6e0); the creatures' mana SummonManaCost (00864b30).
//   Vessel of Shalassa (SPELL_SUMMON_BOAT, 4 mana): case 0x31 (see Adventure.Boats.cs for the exe evidence).
// A spell whose movement test fails is refused by the can-cast check, as here.

public sealed record CastAdventureSpellCmd(int HeroId, string Spell, Tile? Target = null) : AdvCommand;

public sealed record AdventureSpellCast(int HeroId, string Spell, Tile From, Tile To) : AdvEvent;

/// <summary>
/// CSummonCreaturesCmd (vtable 00e0dc88, ctor 00434f60, execute 0042afb0): one move of the Summon Creatures screen from the
/// town's army (slot <paramref name="SrcSlot"/>) to the caster's (slot <paramref name="DstSlot"/>), <paramref name="Count"/>
/// creatures; <paramref name="ChargeMove"/> is the screen's "nothing summoned yet" (screen +0x214 clear).
/// <see cref="ByAi"/>: the computer's answer to the summon dialog (004e6d30 case 0x33 → 00cdf570 → the merge 00cde140
/// with the summon flag → 00cdd180), which moves the armies directly: no mana is taken (00cdd180 only cuts the count to
/// what the mana pays, the AI's side of the move); a hero slot holding another creature receives the whole town stack
/// while the town keeps it (the exe stores the same stack object in both armies, army vf 0x10 = 00c67030 → 00c66ed0
/// only counts references; here a copy) and the displaced stack is dropped; <see cref="Back"/>: the offload 00cdcfd0
/// before the merge, hero slot <paramref name="SrcSlot"/> into the town side's slot <paramref name="DstSlot"/> (army add
/// vf 0xc); <paramref name="SrcSlot"/> −1 with <paramref name="ChargeMove"/>: the move charge at the end of 00cde140
/// (0x00cde459..0x00cde481: movement vf 0x100(vf 0xf4 − 00864830), once when any creature moved).
/// </summary>
public sealed record SummonCreaturesCmd(int HeroId, int TownObject, int SrcSlot, int DstSlot, int Count, bool ChargeMove) : AdvCommand
{
    public bool ByAi { get; init; }
    public bool Back { get; init; }
}

/// <summary>The cast of Summon Creatures posted its dialog log entry (CSummonCreaturesDialogLogEntry 00866260: caster,
/// town): the owner's interface opens the summon screen (005a5d90 case 0x31 → 00784ff0).</summary>
public sealed record SummonCreaturesScreen(int HeroId, int TownObject) : AdvEvent;

/// <summary>A hero cast the script custom ability SPELL_ABILITY_CUSTOM&lt;Ability&gt; (fires CUSTOM_ABILITY_TRIGGER).</summary>
public sealed record CustomAbilityUsed(int HeroId, int Ability) : AdvEvent;

public sealed partial class Adventure
{
    public const string SpellDimensionDoor = "SPELL_DIMENSION_DOOR";
    public const string SpellTownPortal = "SPELL_TOWN_PORTAL";
    public const string SpellSummonCreatures = "SPELL_SUMMON_CREATURES";
    public const string SpellSummonBoat = "SPELL_SUMMON_BOAT";
    public const string SpellAbilityDarkRitual = "SPELL_ABILITY_DARK_RITUAL";

    /// <summary>The spell record's mana cost (+0x90) without the hero's modifiers (see the hero overload).</summary>
    public int AdventureSpellCost(string spell) => Db.Core.Spell(spell)?.ManaCost ?? 0;

    /// <summary>
    /// The adventure cast's mana cost: can-cast 00b4c430 → 008647d0 → FUN_00a34740(spell, hero, week = hero vf 0x22c), the
    /// chain the combat cost (009781e0) starts with. 00a34740: the record is the base of a mass (00a33e20) or empowered
    /// (00a33f70) version, else the spell; cost = record +0x90, × 2 for a mass / empowered version; the week (00bcddf0:
    /// Magic / Might and Magic cost / 2, Ether × 2). Warcries (record +0x88 = 6): Voice Training (vf 0x174(0xbc) &gt; 0)
    /// chop(min((1.001f − discount) · cost, cost − 1)), War Leader (speciality 0x4b) − ((level + 1 − 1) / div · per + base),
    /// and a result ≤ 0 gives 0 (0x00a34886 SETLE). Other spells: Teleport (0x20) with HERO_SPEC_BEATER (0xd) / 2, a worn
    /// RING_OF_MAGI (0x2f) / 2, HERO_SPEC_POWER_BARGAIN (0x31) on an empowered spell trunc(chop(clamp(chop(chop(1 − reduce)
    /// − chop(level · perLevel)), 0.5, 1) · cost)) (00a3490b..00a34973: FSUB, FSTP float, FILD · FMUL, FSUBR, FIMUL),
    /// Arcane Training (vf 0x174(0x2a) ≠ 0) trunc(min(chop(cost · 0.8f), chop(cost − 1))); never below 0.
    /// Integer halvings truncate toward zero, every float conversion chops (00a34836, 00a34968, 00a349b9).
    /// GAP-details: Avatar of Death (spell 0xc8: level · RPGStats +0x888 as the base, 0x00a34785) is a combat ability and
    /// not modelled here; 008647d0's free entry (00a34470: the book entry's artifact +0x1c set, a wand → cost 0 and
    /// 00b4c430 tests its charges, 00ca62e0) is not separated from the mana entry in the adventure cast.
    /// </summary>
    public int AdventureSpellCost(HeroState h, string spell)
    {
        string baseId = BaseSpell(spell);
        var rec = Db.Core.Spell(baseId) ?? Db.Core.Spell(spell);
        if (rec == null) return 0;                                                   // 008496a0 null → 0
        int c = rec.ManaCost;
        if (baseId != spell) c += c;                                                 // 0x00a347b1
        c = H5.Combat.MoonWeek.SpellCost(c, S.MoonWeek);
        double Stat(string path, double def) => Core.Stats.Get(path, def);
        if (Db.Core.Spell(spell)?.School == "MAGIC_SCHOOL_WARCRIES")
        {
            if (h.HasPerk("HERO_SKILL_VOICE_TRAINING") || EffectiveMastery(h, "HERO_SKILL_VOICE_TRAINING") > 0)
            {
                // 00a34800..00a34841: chop(chop(1.001f − d) · cost) against chop(cost − 1), the smaller truncated.
                float d = (float)Stat("combat/HeroSkills/Barbarian/VoiceTraining_WarcryCostDiscount", 0.2);
                c = (int)Math.Min(X87.Mul(X87.Sub(1.001f, d), c), X87.Sub(c, 1f));
            }
            if (h.Specialization == "HERO_SPEC_WAR_LEADER")
            {
                const string w = "combat/HeroSpecializations/Barbarian/WarLeader_WarcryCostReducePerHeroLevel/";
                int div = (int)Stat(w + "LevelDivisor", 1);
                c -= (div == 0 ? 0 : h.Level / div) * (int)Stat(w + "PerDividedLevel", 0) + (int)Stat(w + "Base", 0);
            }
            return c < 1 ? 0 : c;
        }
        if (spell == "SPELL_TELEPORT" && h.Specialization == "HERO_SPEC_BEATER") c /= 2;
        if (h.Artifacts.Contains("RING_OF_MAGI")) c /= 2;
        if (h.Specialization == "HERO_SPEC_POWER_BARGAIN" && spell.StartsWith("SPELL_EMPOWERED_", StringComparison.Ordinal))
        {
            float r = (float)Stat("combat/HeroSpecializations/Warlock/PowerBargain_CostReduce", 0);
            float per = (float)Stat("combat/HeroSpecializations/Warlock/PowerBargain_CostReducePerLevel", 0);
            float f = X87.Sub(X87.Sub(1f, r), X87.Mul(h.Level, per));
            c = (int)X87.Mul(Math.Clamp(f, 0.5f, 1f), c);
        }
        if (h.HasPerk("HERO_SKILL_ARCANE_TRAINING") || EffectiveMastery(h, "HERO_SKILL_ARCANE_TRAINING") != 0)
            c = (int)Math.Min(X87.Mul(c, 0.8f), X87.Sub(c, 1f));   // 00a3498f..00a349c4
        return Math.Max(0, c);
    }

    /// <summary>Straight movement cost between two tiles ignoring terrain: 100 per side step, 141 per diagonal.</summary>
    public static int FlatMoveCost(Tile a, Tile b)
    {
        int dx = Math.Abs(a.X - b.X), dy = Math.Abs(a.Y - b.Y);
        int diag = Math.Min(dx, dy);
        return diag * 141 + (Math.Max(dx, dy) - diag) * 100;
    }

    /// <summary>
    /// Whether Instant Travel may land on <paramref name="t"/>: the cast check (exe 008652f0 case 0x32) wants the same
    /// floor and dx² + dy² ≤ 64 (Euclidean tiles, not movement points), then the landing check FUN_008649f0
    /// (<see cref="DimensionDoorLandingOk"/>). The movement check (vf 0xfc / 2 ≤ vf 0xf4) is in the cast.
    /// </summary>
    public bool CanDimensionDoorTo(HeroState h, Tile t) =>
        t.Floor == h.Pos.Floor && DistSq(h.Pos, t) <= DimensionDoorRadiusSq && DimensionDoorLandingOk(h, t, h.InBoat);

    /// <summary>
    /// Town Portal's town (cast 00427280 → 008656e0 case 0x33 → 00865170 → FUN_00ccf6e0): over the owner's town list
    /// (player vf 0xc4, <see cref="TownsOf"/>: map and unplaced towns, in the order they joined him), the town whose
    /// entrance (town vf 0xc4, <see cref="EntranceOf"/>) has the smallest dx² + dy² + (DepthBetweenFloors (RPGStats
    /// +0x6c) × floor difference)² to the hero (FUN_00a33600), compared with a strict &lt; (FUN_00a33560) so the earlier
    /// town wins a tie. The caster does not choose.
    /// </summary>
    public TownState? PortalTown(HeroState h)
    {
        long depth = Math.Max(0, Db.Stats.Root.Element("adventure").Int("DepthBetweenFloors", 10));
        TownState? best = null;
        long bestD = 0;
        foreach (var t in TownsOf(h.Owner))
        {
            var e = EntranceOf(t);
            long dx = e.X - h.Pos.X, dy = e.Y - h.Pos.Y, dz = depth * (e.Floor - h.Pos.Floor);
            long d = dx * dx + dy * dy + dz * dz;
            if (best == null || d < bestD) { best = t; bestD = d; }
        }
        return best;
    }

    string? DoCastAdventureSpell(CastAdventureSpellCmd c)
    {
        if (S.Hero(c.HeroId) is not { Alive: true } h || h.Owner != Current.Index) return "not your hero";
        if (h.Garrisoned) return "the hero is in a garrison";
        // The cast 008656e0 runs the check 008652f0 first, which refuses every spell while the hero has a holder (hero vf
        // 0x218 = CHero +0x1d4, set through vf 0x21c only by the holder interfaces of CAdvMapSanctuary (00b49ee0 / 00b4a070)
        // and CAdvMapGarrison (00ca4910 on leaving): a town is no holder, so its visitor casts).
        if (h.InGarrison != null || h.InSanctuary != null) return "the hero is held by a garrison or sanctuary";
        if (!BookSpells(h).Contains(c.Spell)) return "the hero does not know this spell";
        int mana = AdventureSpellCost(h, c.Spell);
        switch (c.Spell)
        {
            case "SPELL_ABILITY_CUSTOM1": case "SPELL_ABILITY_CUSTOM2": case "SPELL_ABILITY_CUSTOM3": case "SPELL_ABILITY_CUSTOM4":
            {
                // Can-cast FUN_00b4c430: a custom ability in the hero's disabled list (+0x2d8) cannot be cast; the cast check
                // 008652f0 has no further condition for 0x15c..0x15f. The cast 008656e0 takes the spell's mana (hero vf
                // 0x160) and posts the script event (world vf 0x134) with the hero and the ability 1..4 (FUN_00866130),
                // which runs the CUSTOM_ABILITY_TRIGGER handler.
                if (h.DisabledSpells.Contains(c.Spell)) return "the ability is disabled";
                if (h.Mana < mana) return "not enough mana";
                h.Mana -= mana;
                Emit(new AdventureSpellCast(h.Id, c.Spell, h.Pos, h.Pos));
                Emit(new CustomAbilityUsed(h.Id, c.Spell[^1] - '0'));
                return null;
            }
            case SpellDimensionDoor:
            {
                if (c.Target is not { } to) return "no target";
                int move = h.MaxMovePoints / 2;
                if (h.Mana < mana) return "not enough mana";
                if (h.MovePoints < move) return "not enough movement points";
                if (!CanDimensionDoorTo(h, to)) return "cannot travel there";
                var from = h.Pos;
                h.Mana -= mana;
                h.MovePoints -= move;
                h.Pos = to;
                HolderStep(h);
                SyncBoat(h);
                Emit(new AdventureSpellCast(h.Id, c.Spell, from, to));
                Emit(new HeroMoved(h.Id, new[] { from, to }, h.MovePoints));
                RevealAround(h);
                return null;
            }
            case SpellTownPortal:
            {
                if (h.Mana < mana) return "not enough mana";
                if (h.InBoat) return "cannot cast at sea";
                // The check 008652f0 case 0x33 (also run first by the cast 008656e0) needs hero vf 0x1c = 0: 008e50e0 reads the
                // field −0x40 that vf 0x20 = 008e5230 sets together with CHero +0x17c (vf 0x58 = 00b4feb0), the town the hero
                // stands in, visitor or garrison hero (the new day 00b50470 refills mana from it) — no Town Portal from a town.
                if (h.InTown != -1) return "the hero is in a town";
                var town = PortalTown(h);
                if (town == null) return "no friendly town";
                var to = EntranceOf(town);
                if (HeroAt(to, h.Id) != null) return "the town entrance is occupied";
                var from = h.Pos;
                h.Mana -= mana;
                h.MovePoints = 0;
                h.Pos = to;
                HolderStep(h);
                Emit(new AdventureSpellCast(h.Id, c.Spell, from, to));
                Emit(new HeroMoved(h.Id, new[] { from, to }, h.MovePoints));
                RevealAround(h);
                return null;
            }
            case SpellSummonCreatures:
            {
                // Can-cast 008652f0 case 0xea: the movement left at least the summon's move cost (00864830) and a town
                // (00ccf6e0, the Town Portal pick). The cast 008656e0 takes the spell's mana (hero vf 0x160) and posts
                // the dialog entry; no town → ADVENTURE_SUMMON_CREATURES_FAILED. The creatures cost nothing yet.
                if (h.Mana < mana) return "not enough mana";
                if (h.MovePoints < SummonMoveCost(h)) return "not enough movement points";
                if (PortalTown(h) is not { } town) return "no friendly town";
                h.Mana -= mana;
                Emit(new AdventureSpellCast(h.Id, c.Spell, h.Pos, h.Pos));
                Emit(new SummonCreaturesScreen(h.Id, town.Object));
                return null;
            }
            case SpellAbilityDarkRitual:
            {
                // Check 008652f0 case 0x43: mana (vf 4 = +0x13c) below the maximum (vf 0x12c) and the whole day's movement
                // left (vf 0xfc ≤ vf 0xf4). Cast 008656e0 (00865c00..00865ce6): gain = (max − mana) + 2 · level (vf 0x20 =
                // +0x64) for HERO_SPEC_DARK_ACOLYTE (vf 0x190(0x33)); mana += gain (vf 0x128), movement = 0 (vf 0x100(0)),
                // then "+gain" with ICON_MANA flies over the hero (009c9120 type 2).
                int max = MaxMana(h);
                if (h.Mana >= max) return "the mana is full";
                if (h.MovePoints < h.MaxMovePoints) return "not enough movement points";
                if (h.Mana < mana) return "not enough mana";
                h.Mana -= mana;
                int gain = max - h.Mana + (h.Specialization == "HERO_SPEC_DARK_ACOLYTE" ? 2 * h.Level : 0);
                h.Mana += gain;
                h.MovePoints = 0;
                Emit(new AdventureSpellCast(h.Id, c.Spell, h.Pos, h.Pos));
                Emit(new Message($"mana_gained:{h.Id}:{gain}", ""));
                return null;
            }
            case SpellSummonBoat:
                return CastSummonBoat(h, mana);
            default:
                return "not an adventure spell";
        }
    }
}

public sealed partial class Adventure
{
    /// <summary>
    /// The summon's move cost, 00864830: trunc(float(max movement, hero vf 0xfc) · clamp(Summon Creatures' duration[0]
    /// (record +0xa0, 00a34cd0 → 00a34c40), 0, 1)) — 0.75 in the data. The power fed to the formula is hero vf 0x18, taken
    /// as the spell power (its PerPower is 0 in both data sets).
    /// </summary>
    public int SummonMoveCost(HeroState h)
    {
        var rec = Db.Core.Spell(SpellSummonCreatures);
        float v = rec?.Duration.Length > 0 ? rec.Duration[0].EvalX87(HeroSpellPower(h)) : 0.75f;
        return (int)H5.Core.Numerics.X87.Mul(h.MaxMovePoints, Math.Clamp(v, 0f, 1f));
    }

    /// <summary>
    /// The mana for <paramref name="count"/> summoned creatures, 00864b30: x = clamp(damage[0] (record +0x94), 0, 100),
    /// c = trunc(x · count), the week's spell-cost change (00bcddf0 with world vf 0xb0), at least 1 — 1 a creature in the data.
    /// </summary>
    public int SummonManaCost(HeroState h, int count)
    {
        var rec = Db.Core.Spell(SpellSummonCreatures);
        float x = rec?.Damage.Length > 0 ? Math.Clamp(rec.Damage[0].EvalX87(HeroSpellPower(h)), 0f, 100f) : 1f;
        int c = (int)H5.Core.Numerics.X87.Mul(x, count);
        c = H5.Combat.MoonWeek.SpellCost(c, S.MoonWeek);
        return Math.Max(1, c);
    }

    /// <summary>
    /// The summon screen's town row (00785530): the town's hero slot 1 holder's army (town vf 0x18(1) → vf 0x48) when it
    /// has one, else the town's own army (vf 0x2c); slot 1 is the garrison (004f58e0: slot 0 the visitor).
    /// </summary>
    public Stack?[]? SummonSourceArmy(TownState t) =>
        S.Heroes.Find(x => x.Alive && x.Garrisoned && x.InTown == t.Object)?.Army ?? t.Garrison;

    /// <summary>
    /// 0042afb0: refused when the cost (00864b30) is above the mana; the creatures go over by CTransferCreaturesCmd (00434ed0:
    /// a whole stack as its object, a part split off as a new stack, onto an empty slot or the same creature), the mana is
    /// taken (vf 0x128), and with the move flag the move cost (vf 0x100) — when the movement is short by then the command
    /// fails after the creatures and the mana have gone (no rollback), as here.
    /// </summary>
    string? DoSummonCreatures(SummonCreaturesCmd c)
    {
        if (S.Hero(c.HeroId) is not { Alive: true } h || h.Owner != Current.Index) return "not your hero";
        if (S.Town(c.TownObject) is not { } town || town.Owner != h.Owner) return "not your town";
        var src = SummonSourceArmy(town)!;
        if (c.ByAi) return AiSummon(c, h, town, src);
        if (c.SrcSlot is < 0 or >= State.Army.Slots || c.DstSlot is < 0 or >= State.Army.Slots) return "no such slot";
        if (src[c.SrcSlot] is not { Count: > 0 } from || c.Count <= 0 || c.Count > from.Count) return "no such creatures";
        int cost = SummonManaCost(h, c.Count);
        if (cost > h.Mana) return "not enough mana";
        var to = h.Army[c.DstSlot];
        if (to != null && to.Count > 0 && to.Creature != from.Creature) return "the slot holds another creature";
        if (c.Count == from.Count)
        {
            src[c.SrcSlot] = null;
            if (to is { Count: > 0 }) to.Count += from.Count;
            else h.Army[c.DstSlot] = from;
        }
        else
        {
            from.Count -= c.Count;
            if (to is { Count: > 0 }) to.Count += c.Count;
            else h.Army[c.DstSlot] = new Stack(from.Creature, c.Count) { Artifact = null };
        }
        h.Mana -= cost;
        Emit(new ArmyChanged(h.Id, -1));
        Emit(new ArmyChanged(-1, town.Object));
        if (c.ChargeMove)
        {
            int move = SummonMoveCost(h);
            if (h.MovePoints >= move) h.MovePoints -= move;
        }
        return null;
    }

    /// <summary>The computer's summon moves (<see cref="SummonCreaturesCmd.ByAi"/>).</summary>
    string? AiSummon(SummonCreaturesCmd c, HeroState h, TownState town, Stack?[] src)
    {
        if (c.SrcSlot == -1)
        {
            if (!c.ChargeMove) return "nothing to do";
            h.MovePoints -= SummonMoveCost(h);
            return null;
        }
        if (c.SrcSlot is < 0 or >= State.Army.Slots || c.DstSlot is < 0 or >= State.Army.Slots) return "no such slot";
        var (fromArmy, toArmy) = c.Back ? (h.Army, src) : (src, h.Army);
        if (fromArmy[c.SrcSlot] is not { Count: > 0 } from || c.Count <= 0 || c.Count > from.Count) return "no such creatures";
        var to = toArmy[c.DstSlot];
        if (to is { Count: > 0 } && to.Creature != from.Creature)
        {
            if (c.Back) return "the slot holds another creature";
            toArmy[c.DstSlot] = new Stack(from.Creature, from.Count);
        }
        else if (c.Count == from.Count)
        {
            fromArmy[c.SrcSlot] = null;
            if (to is { Count: > 0 }) to.Count += from.Count;
            else toArmy[c.DstSlot] = from;
        }
        else
        {
            from.Count -= c.Count;
            if (to is { Count: > 0 }) to.Count += c.Count;
            else toArmy[c.DstSlot] = new Stack(from.Creature, c.Count) { Artifact = null };
        }
        Emit(new ArmyChanged(h.Id, -1));
        Emit(new ArmyChanged(-1, town.Object));
        return null;
    }
}
