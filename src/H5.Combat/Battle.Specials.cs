using System.Text.RegularExpressions;
using H5.Core.Data;

namespace H5.Combat;

// Hero specialisations and artifact set bonuses. Constants come from DefaultStats
// (combat/HeroSpecializations, ArtifactsSetsEffectsConsts); behaviour follows the in-game
// specialisation and set descriptions (Text/Game/Heroes/Specializations, RPGStats/ArtifactSets).
public static class Specials
{
    public const string Dragonish = "ARTFSET_EFFECT_DRAGONISH", Dwarven = "ARTFSET_EFFECT_DWARVEN", Lions = "ARTFSET_EFFECT_LIONS",
        Magis = "ARTFSET_EFFECT_MAGIS", Necromancers = "ARTFSET_EFFECT_NECROMANCERS", Hunters = "ARTFSET_EFFECT_HUNTERS",
        Ogres = "ARTFSET_EFFECT_OGRES", Runic = "ARTFSET_EFFECT_RUNIC", Demonic = "ARTFSET_EFFECT_DEMONIC";

    /// <summary>"Base + floor(level / LevelDivisor) * PerDividedLevel" formulas used by several DefaultStats entries.</summary>
    public static double LevelFormula(RpgStats st, string path, int level, double defBase = 0, double defDiv = 1, double defPer = 0)
    {
        // exe (e.g. Blooddrinker 00a5c300): integer ((level - 1) / LevelDivisor) * PerDividedLevel + Base.
        int b = (int)st.Get(path + "/Base", defBase), div = Math.Max(1, (int)st.Get(path + "/LevelDivisor", defDiv)), per = (int)st.Get(path + "/PerDividedLevel", defPer);
        return (level - 1) / div * per + b;
    }

    static readonly Regex FamilySpec = new(@"^All (?<names>.+?) in hero'?s army gain \+1 to their Attack and Defen[cs]e for every two levels", RegexOptions.IgnoreCase);
    static readonly Regex FamilySpecAlt = new(@"^(?<names>.+?) in hero'?s army gain \+1 to their Attack and Defen[cs]e for every two levels", RegexOptions.IgnoreCase);

    /// <summary>
    /// Creatures boosted by a "+1 Attack/Defense every two levels" specialisation, read from the specialisation text
    /// itself so that every such hero works without a hand-written table.
    /// </summary>
    public static List<string> FamilyFromDescription(GameDatabase db, string description) =>
        new(FamilyCache.GetOrCreateValue(db).GetOrAdd(description, d => FamilyFromDescriptionUncached(db, d)));

    /// <summary>The families per database and description (the regex and the creature scan ran on every hero context).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameDatabase, System.Collections.Concurrent.ConcurrentDictionary<string, List<string>>> FamilyCache = new();

    static List<string> FamilyFromDescriptionUncached(GameDatabase db, string description)
    {
        var m = FamilySpec.Match(description.Trim());
        if (!m.Success) m = FamilySpecAlt.Match(description.Trim());
        if (!m.Success) return new List<string>();
        var names = m.Groups["names"].Value.Replace(" and ", ", ").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var ids = new List<string>();
        foreach (var n in names)
            foreach (var c in db.Creatures.Values)
                if (PluralForms(c.Name).Any(p => p.Equals(n, StringComparison.OrdinalIgnoreCase)))
                    ids.Add(c.Id);
        return ids.Distinct().ToList();
    }

    static IEnumerable<string> PluralForms(string name)
    {
        yield return name;
        yield return name + "s";
        yield return name + "es";
        if (name.EndsWith("y")) yield return name[..^1] + "ies";
        if (name.EndsWith("man")) yield return name[..^3] + "men";
        if (name.EndsWith("f")) yield return name[..^1] + "ves";
        if (name.EndsWith("fe")) yield return name[..^2] + "ves";
    }

    public static int Pieces(HeroState h, string set) => h.SetPieces.GetValueOrDefault(set);
}

public sealed partial class Battle
{
    int Spec(HeroState h, string spec) => h.Present && h.Specialization == spec ? h.Level : -1;

    /// <summary>"+1 Attack/Defense for every two levels, starting on first level".</summary>
    int FamilyBonus(Unit u)
    {
        var h = HeroOf(u);
        return h.Present && h.SpecFamily.Contains(u.CreatureId) ? (h.Level + 1) / 2 : 0;
    }

    double SpecMagicResistance(Unit u)
    {
        int l = Spec(HeroOf(u), "HERO_SPEC_IMPREGNABLE");
        return l < 0 ? 0 : 0.05 + 0.01 * l;
    }

    double HeroInitiativeMultiplier(HeroState h)
    {
        int l = Spec(h, "HERO_SPEC_FEATHER_MAGE");
        // exe FUN_00bc1eb0: 1 + clamp(FeatherMage_InitiativeBonusBase + level·PerLevel, 0, 5)
        return l < 0 ? 1 : 1 + Math.Clamp(Stats.Get("combat/HeroSpecializations/Wizard/FeatherMage_InitiativeBonusBase", 0)
                                          + l * Stats.Get("combat/HeroSpecializations/Wizard/FeatherMage_InitiativeBonusPerLevel", 0.005), 0, 5);
    }

    void SpecCombatStart()
    {
        for (int side = 0; side < 2; side++)
        {
            var h = S.Heroes[side];
            if (!h.Present) continue;
            // Poisoner: enemy stacks may start the battle under Decay (DefaultStats Warlock/Poisoner_*).
            int pl = Spec(h, "HERO_SPEC_POISONER");
            if (pl >= 0 && Db.Spell("SPELL_PLAGUE") is { } plague)
            {
                // exe 009844e0: chance = trunc(100·clamp(Poisoner_PlagueProb + level·PerLevel, 0, 1)), ability roll
                // Range(0,100) < chance per enemy stack that passes the application check first (009845c3: FUN_00a6afd0,
                // then FUN_00982010 for spell 0xe — target side, war machines, invisibility, and protection 100 from
                // FUN_0097d2a0: the immunities), so immune stacks draw no roll.
                int chance = PoisonerChance(pl);
                var m = HeroMastery(h, plague);
                foreach (var u in S.LivingOf(1 - side).Where(u => u.Kind == UnitKind.Creature).ToList())
                    if (ValidateSpellTarget(Actor.Hero(side), side, plague, m, u.Id, null) == null && !ExeSpellImmune(u, plague, "SPELL_PLAGUE", h)
                        && RollPercent(u, chance, secondRoll: false))
                        ApplyEffectSpell(Actor.Hero(side), side, plague, m, HeroSpellPower(h, plague), u, h.Level, h);
            }
            // Centaur Mistress: +1% starting ATB per level for centaurs.
            int cl = Spec(h, "HERO_SPEC_CENTAUR_MISTRESS");
            if (cl >= 0)
                foreach (var u in S.LivingOf(side).Where(u => u.CreatureId.StartsWith("CREATURE_CENTAUR")))
                    u.Atb += Stats.Get("combat/HeroSpecializations/Barbarian/CentaurMistress_StartATBBonusPerHeroLevel", 0.01) * cl;
            // Dwarven set (4 pieces): expert Endurance and Deflect Missile on the whole army.
            if (Specials.Pieces(h, Specials.Dwarven) >= 4)
                foreach (var id in new[] { "SPELL_STONESKIN", "SPELL_DEFLECT_ARROWS" })
                    if (Db.Spell(id) is { } sp)
                        foreach (var u in S.LivingOf(side).Where(u => u.Kind == UnitKind.Creature).ToList())
                            ApplyEffectSpell(Actor.Hero(side), side, sp, Mastery.Expert, h.SpellPower, u, h.Level, h);
        }
    }

    /// <summary>
    /// Poisoner chance (exe 009844e0): FILD level · PerLevel (RPGStats +0x8fc) + PlagueProb (+0x8f8), FSTP float, min 1
    /// (00465610), max 0 (00465640), FMUL 100.0f (00e182c0), FISTP under chop — <see cref="X87ChancePercent"/>.
    /// </summary>
    internal int PoisonerChance(int level) =>
        X87ChancePercent(level, Stats.Get("combat/HeroSpecializations/Warlock/Poisoner_PlagueProbPerLevel", 0.02),
                         Stats.Get("combat/HeroSpecializations/Warlock/Poisoner_PlagueProb", 0.1));

    /// <summary>
    /// trunc(chop(clamp(chop(chop(level · per) + base), 0, 1) · 100.0f)): the specialist chance of 009844e0 / 00bbebd0, every
    /// step under the game's x87 control word (24-bit, chop).
    /// </summary>
    internal static int X87ChancePercent(int level, double per, double @base) =>
        H5.Core.Numerics.X87.Fist(H5.Core.Numerics.X87.Mul(
            Math.Clamp(H5.Core.Numerics.X87.Add(H5.Core.Numerics.X87.Mul(level, (float)per), (float)@base), 0f, 1f), 100f));

    /// <summary>Blooddrinker: each enemy stack killed gives the whole army Attack.</summary>
    void SpecOnEnemyStackKilled(int killerSide)
    {
        var h = S.Heroes[killerSide];
        int l = Spec(h, "HERO_SPEC_BLOODDRINKER");
        if (l < 0) return;
        double bonus = Specials.LevelFormula(Stats, "combat/HeroSpecializations/Barbarian/Blooddrinker_OffenceBonusPerStack", l, 1, 6, 1);
        foreach (var u in S.LivingOf(killerSide).Where(u => u.Kind == UnitKind.Creature).ToList())
        {
            var e = u.GetEffect("FX_BLOODDRINKER");
            AddEffect(u, new Effect { Id = "FX_BLOODDRINKER", Value = (e?.Value ?? 0) + bonus, Positive = true, Dispellable = false });
        }
    }

    /// <summary>Bombardier: ballista shots carry a Fireball.</summary>
    void SpecBallistaShot(Unit ballista, Unit target)
    {
        var h = HeroOf(ballista);
        int l = Spec(h, "HERO_SPEC_BOMBARDIER");
        if (l < 0 || Db.Spell("SPELL_FIREBALL") is not { } fb) return;
        // exe 0085f0f0: cast at a fixed mastery 3 (Expert) with BombardierPower(level).
        ResolveSpell(ballista.Id, ballista.Side, fb, Mastery.Expert, BombardierPower(l), null, target.Pos, fromHero: false);
    }

    /// <summary>Bombardier fireball power (exe 0085f0f0): integer (level − 1)·PerLevel / Divisor + Base, not clamped.</summary>
    internal int BombardierPower(int level)
    {
        int div = Math.Max(1, (int)Stats.Get("combat/HeroSpecializations/Demonlord/Bombardier_FireballSpellpowerLevelDivisor", 5));
        return (level - 1) * (int)Stats.Get("combat/HeroSpecializations/Demonlord/Bombardier_FireballSpellpowerPerLevel", 1) / div
               + (int)Stats.Get("combat/HeroSpecializations/Demonlord/Bombardier_FireballSpellpower", -1);
    }

    /// <summary>
    /// Sacred Hammer chance (exe 00bbebd0, 00bbec3b..00bbec86): FILD level · PerLevel (+0x938) + Base (+0x934), FSTP float,
    /// clamp [0, 1], FMUL 100.0f, FISTP under an explicit chop control word — <see cref="X87ChancePercent"/>.
    /// </summary>
    internal int SacredHammerChance(int level) =>
        X87ChancePercent(level, Stats.Get("combat/HeroSpecializations/Runemage/SacredHammer_ChanceToCastPerLevel", 0.03),
                         Stats.Get("combat/HeroSpecializations/Runemage/SacredHammer_ChanceToCastBase", 0.2));

    /// <summary>Sacred Hammer: light spells on friends may also cast a free Righteous Might.</summary>
    void SpecAfterFriendlyLightSpell(HeroState h, Unit target)
    {
        int l = Spec(h, "HERO_SPEC_SACRED_HAMMER");
        if (l < 0 || !target.Alive) return;
        // exe 00bbebd0: chance = trunc(100·clamp(Base + level·PerLevel, 0, 1)), ability roll Range(0,100) < chance.
        int chance = SacredHammerChance(l);
        var spellId = Stats.Str("combat/HeroSpecializations/Runemage/SacredHammer_SpellToCast", "SPELL_BLOODLUST");
        if (RollPercent(target, chance, secondRoll: false) && Db.Spell(spellId) is { } sp)
        {
            Emit(new AbilityTriggered(Actor.Hero(h.Side), "HERO_SPEC_SACRED_HAMMER", target.Id));
            ApplyEffectSpell(Actor.Hero(h.Side), h.Side, sp, HeroMastery(h, sp), HeroSpellPower(h, sp), target, h.Level, h);
        }
    }
}
