using H5.Adventure.Data;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

// Experience and level-ups per H5_Game.exe: level-up driver 00b52b10, offer generator 00b52810, confirm 00b575d0,
// on-learn effects 00b54770 (undone by 00b55d80).
public sealed partial class Adventure
{
    /// <summary>
    /// A player's hero list in the exe's order (player +0x34, read by vf 0xc0 = 004fb7a0 on the interface at +0x1c): a
    /// hero who joins a player is appended (004fea50 → 00c61bc0, under the hero limit 0098de60) and a lost one is erased
    /// with the rest shifted down (004fe000 → 005854e0), so the list keeps the order of joining. Ours: the state's order,
    /// except for a hero whose join reused his old state slot (<see cref="HeroState.ListKey"/>), who goes where an
    /// appended hero would have gone. The order of the heroes the map starts with (their 004fea50 calls) is not traced:
    /// the state's order.
    /// </summary>
    public List<HeroState> PlayerHeroList(int player) =>
        S.Heroes.Where(h => h.Alive && h.Owner == player).OrderBy(HeroListKey).ToList();

    long HeroListKey(HeroState h) => h.ListKey != 0 ? h.ListKey : ((long)S.Heroes.IndexOf(h) << 10) + 1023;

    /// <summary>
    /// A hero leaving its player (004fc7f0, from the death 004fe5b0 at 0x004fe718, the flight 004fe770 at 0x004fe841 and
    /// the surrender 004fe890 at 0x004fe961, before the hero is taken off the list): the two heroes of the player's list
    /// with the highest hero value 004eae60 (a strictly higher value takes the first place and moves the first down; else
    /// a value above the second's, or no second yet, takes the second); when the leaving hero is one of them, the player
    /// has its AI information (+0x1f4) and the world is not a simulation (vf 0x138), the AI information's vf 0x80
    /// (00c288a0): the hero goes before the last listed hero whose value is below his (scanning down from the end), only
    /// at place 0 or 1, the list is cut to two and its counter +0x134 cleared.
    /// GAP-detail: the counter's tick (vf 0x84 = 00c28730, empties the list from its second tick on) has no caller found.
    /// </summary>
    void NoticeLeavingHero(HeroState h)
    {
        if (IsSimulation || PlayerByIndex(h.Owner) is not { } p) return;
        var st = AI.AdventureAiStats.For(Core);
        var list = PlayerHeroList(h.Owner);
        if (!list.Contains(h)) list.Add(h);
        HeroState? best = null, second = null;
        long bv = 0, sv = 0;
        foreach (var x in list)
        {
            long v = AI.OriginalAdventureAI.HeroValue(this, st, x);
            if (best == null || v > bv) { second = best; sv = bv; best = x; bv = v; }
            else if (second == null || sv < v) { second = x; sv = v; }
        }
        if (best != h && second != h) return;
        long hv = AI.OriginalAdventureAI.HeroValue(this, st, h);
        var notice = p.AiNoticeHeroes ??= new List<string>();
        int at = notice.Count;
        for (int i = notice.Count - 1; i >= 0; i--)
            if (S.Heroes.Find(x => x.DefId == notice[i]) is { } e && AI.OriginalAdventureAI.HeroValue(this, st, e) < hv) at = i;
        if (at >= 2) return;
        notice.Insert(at, h.DefId);
        if (notice.Count > 2) notice.RemoveRange(2, notice.Count - 2);
    }

    /// <summary>A hero who joins the player leaves its AI information's notice list (004fea50 → vf 0x8c = 00c286c0).</summary>
    void NoticeJoiningHero(HeroState h)
    {
        if (PlayerByIndex(h.Owner) is { AiNoticeHeroes: { } n } p)
        {
            n.Remove(h.DefId);
            if (n.Count == 0) p.AiNoticeHeroes = null;
        }
    }

    /// <summary>A hero re-joining a player from his old state slot: placed after every hero who joined before him.</summary>
    void RejoinHeroList(HeroState h)
    {
        NoticeJoiningHero(h);
        long b = (long)S.Heroes.Count << 10;
        h.ListKey = b + 1 + S.Heroes.Count(x => x != h && x.ListKey > b && x.ListKey < b + 1023);
    }

    public const int MaxSkills = 6;

    /// <summary>Adds experience (with Enlightenment and artifact bonuses unless already applied) and queues level-up offers.</summary>
    public void GainExperience(HeroState h, long amount, bool modifiersApplied = false)
    {
        if (amount <= 0) return;
        long gained = modifiersApplied ? amount : ExperienceModifiers(h, amount);
        AddExperienceField(h, gained);
        Emit(new ExperienceGained(h.Id, gained, h.Experience));
        LevelUp(h);
    }

    /// <summary>
    /// Hero vf 0x198 = 00b50220, the writer of the experience field (+0x60): experience = min(experience + amount,
    /// 00b4c6b0(map vf 0x170 = HeroMaxLevel)), the threshold of the map's last level — a hero at the cap gains nothing
    /// more (MMH55 C3M1's ObjectiveExp counts on it: Berein at the cap of 12 had 52658, "Experience can`t be negative").
    /// </summary>
    internal void AddExperienceField(HeroState h, long amount)
    {
        long cap = Core.Experience.For(Map.HeroMaxLevel > 0 ? Map.HeroMaxLevel : 40);
        h.Experience = Math.Min(h.Experience + amount, cap);
    }

    /// <summary>
    /// Hero vf 0x1b4 = 00b52b10: only when no level is pending (+0xd8 ≤ level +0x64) and the experience reaches the
    /// next level's threshold (00b4c6b0): pending level = level + 1, the attribute rolled (vf 0x308(0, 1), kept at
    /// +0xdc, not yet applied) and the offer built (00b52810), then the box. The choice (vf 0x1d0 = 00b575d0,
    /// <see cref="DoChooseLevelUp"/>) applies them and ends by calling vf 0x1b4 again, so each further level is rolled
    /// only after the previous choice, against the stats and skills that choice left.
    /// </summary>
    void LevelUp(HeroState h)
    {
        int maxLevel = Map.HeroMaxLevel > 0 ? Map.HeroMaxLevel : 40;
        if (h.PendingLevelUps.Count > 0 || h.Level >= maxLevel || h.Experience < Core.Experience.For(h.Level + 1)) return;
        var offer = new LevelUpOffer { NewLevel = h.Level + 1 };
        if (Core.HeroClasses.ContainsKey(h.Class)) offer.Attribute = RollLevelUpAttribute(h);
        BuildOffer(h, offer);
        h.PendingLevelUps.Add(offer);
        // Nothing to offer (every skill and perk known): the box has no option and its answer learns nothing (00b575d0
        // with an empty offer list goes straight to vf 0x1c8); answered here so the attribute and level still apply.
        if (offer.Skills.Count + offer.Perks.Count == 0) { ApplyLevelUpChoice(h, offer, -1); return; }
        Emit(new LevelUpOffered(h.Id, offer.NewLevel, offer.Attribute, offer.Skills, offer.Perks));
    }

    /// <summary>
    /// HERO_SPEC_RESEARCHER in 00b575d0 (00b578d8..00b579eb): hero vf 0x190(0x40) = FUN_00b4b5a0 (the specialization,
    /// hero +0xa8, equals 0x40); a roll of hero RNG +0x1a0 vf 8(0, 1) below RPGStats +0x930 =
    /// combat/HeroSpecializations/Runemage/Researcher_ChanceToGetExtraRune (0.25); then circles 1..4 in turn, the runes
    /// of the map pool (manager slot 0x10(circle, 5)) in order: the first one the hero does not know (vf 0xdc) is
    /// learned (vf 0xec, no source) and the search ends.
    /// </summary>
    void ResearcherRune(HeroState h)
    {
        if (h.Specialization != "HERO_SPEC_RESEARCHER") return;
        if (!(S.Rng.RangeX87(0f, 1f) < (float)Core.Stats.Get("combat/HeroSpecializations/Runemage/Researcher_ChanceToGetExtraRune", 0.25))) return;
        for (int lvl = 1; lvl < 5; lvl++)
            foreach (var sp in SpellsOf(lvl, SchoolRunic))
                if (!KnowsSpell(h, sp))
                {
                    // vf 0xec = 00b545a0 refuses it without Runelore (00b4b810); the search ends either way.
                    if (SpellFitsRage(h, sp)) LearnSpell(h, sp, force: true);
                    return;
                }
    }

    /// <summary>
    /// Hero vfunc 0x308 = 00b50a50 with (no RNG override, limit on): class AttributeProbs (Offence, Defence, Spellpower,
    /// Knowledge at class +0x20..+0x2c) drawn by 00b509b0 (r = rand[0, sum - 1], first cumulative weight above r). A
    /// Spellpower roll gives Knowledge instead unless Spellpower &gt; 2 or Knowledge + 1 &lt;= 4 * Spellpower (hero +0x3c /
    /// +0x38, read as the base Spellpower / Knowledge in HeroAttribute order). No weight at all reads Defence (switch default).
    /// </summary>
    string RollLevelUpAttribute(HeroState h)
    {
        var w = Core.HeroClasses.TryGetValue(h.Class, out var cls) ? cls.AttributeChances : new int[4];
        int pick = -1, sum = w.Sum();
        if (sum > 0)
        {
            int r = S.Rng.Next(sum), acc = 0;
            for (int i = 0; i < w.Length && pick < 0; i++) if (r < (acc += w[i])) pick = i;
        }
        return LevelUpAttribute(pick, h.SpellPower, h.Knowledge);
    }

    /// <summary>00b50a50's result for the drawn AttributeProbs index (-1: none).</summary>
    public static string LevelUpAttribute(int pick, int spellPower, int knowledge) => pick switch
    {
        0 => "Attack",
        2 => spellPower > 2 || knowledge + 1 <= spellPower * 4 ? "SpellPower" : "Knowledge",
        3 => "Knowledge",
        _ => "Defence",
    };

    /// <summary>
    /// Enlightenment (00b54770 case 3, run on learning the skill and on every level-up by 00b575d0): the hero holds
    /// level / max(2, 5 - mastery) (00b4bea0; Basic every 4 levels, Advanced 3, Expert 2) extra primary stats, each drawn
    /// as a level-up attribute (vfunc 0x308) and remembered (+0x2b0) so that 00b55d80 can take the newest back.
    /// </summary>
    void ApplyLearningBonus(HeroState h)
    {
        int target = LearningBonus(h);
        while (h.LearningStats.Count < target)
        {
            var stat = RollLevelUpAttribute(h);
            h.LearningStats.Add(stat);
            AddStat(h, stat, 1);
        }
    }

    int LearningBonus(HeroState h)
    {
        int mastery = (int)RawMastery(h, "HERO_SKILL_LEARNING");
        return mastery <= 0 ? 0 : h.Level / Math.Max(2, 5 - mastery);
    }

    /// <summary>00b55d80 case 3: drop the newest Enlightenment stats until no more than the current bonus remain.</summary>
    void RevokeLearningBonus(HeroState h)
    {
        int target = LearningBonus(h);
        while (h.LearningStats.Count > target)
        {
            var stat = h.LearningStats[^1];
            h.LearningStats.RemoveAt(h.LearningStats.Count - 1);
            AddStat(h, stat, -1);
        }
    }

    /// <summary>
    /// 00875410: the Barbarian copies of standard perks count as the original (BARBARIAN_LEARNING = LEARNING, ...) when the
    /// hero's skill list is searched (00b4d0b0) and when the on-learn effect is chosen (00b54770).
    /// </summary>
    static string CanonicalSkill(string id) => id switch
    {
        "HERO_SKILL_BARBARIAN_LEARNING" => "HERO_SKILL_LEARNING",
        "HERO_SKILL_BARBARIAN_ANCIENT_SMITHY" => "HERO_SKILL_ANCIENT_SMITHY",
        "HERO_SKILL_BARBARIAN_WEAKENING_STRIKE" => "HERO_SKILL_WEAKENING_STRIKE",
        "HERO_SKILL_BARBARIAN_SOIL_BURN" => "HERO_SKILL_SOIL_BURN",
        "HERO_SKILL_BARBARIAN_FOG_VEIL" => "HERO_SKILL_FOG_VEIL",
        "HERO_SKILL_BARBARIAN_INTELLIGENCE" => "HERO_SKILL_INTELLIGENCE",
        "HERO_SKILL_BARBARIAN_MYSTICISM" => "HERO_SKILL_MYSTICISM",
        "HERO_SKILL_BARBARIAN_ELITE_CASTERS" => "HERO_SKILL_ELITE_CASTERS",
        "HERO_SKILL_BARBARIAN_STORM_WIND" => "HERO_SKILL_STORM_WIND",
        "HERO_SKILL_BARBARIAN_FIRE_PROTECTION" => "HERO_SKILL_FIRE_PROTECTION",
        "HERO_SKILL_BARBARIAN_SUN_FIRE" => "HERO_SKILL_SUN_FIRE",
        "HERO_SKILL_BARBARIAN_DISTRACT" => "HERO_SKILL_DISTRACT",
        "HERO_SKILL_BARBARIAN_DARK_REVELATION" => "HERO_SKILL_DARK_REVELATION",
        "HERO_SKILL_BARBARIAN_MENTORING" => "HERO_SKILL_MENTORING",
        _ => id,
    };

    /// <summary>00b4d0b0: stored mastery of a skill (a perk the hero has reads 1), matching Barbarian copies.</summary>
    static Mastery RawMastery(HeroState h, string id)
    {
        foreach (var s in h.Skills)
            if (s.Mastery > Mastery.None && (s.SkillId == id || CanonicalSkill(s.SkillId) == id)) return s.Mastery;
        foreach (var p in h.Perks)
            if (p == id || CanonicalSkill(p) == id) return Mastery.Basic;
        return Mastery.None;
    }

    /// <summary>
    /// 00b52810: skill 1 is a new skill (00b50db0); without one, two upgrades (00b4f400, the second excluding the
    /// first); with one, an upgrade, or a second new skill when nothing can be upgraded. Perk 1 is a standard perk
    /// (00b4f5c0(-, 1, 0)), else any perk; perk 2 a special perk (00b4f5c0(perk 1, 0, 1)), else any perk but perk 1.
    /// </summary>
    void BuildOffer(HeroState h, LevelUpOffer offer)
    {
        var n1 = DrawNewSkill(h, null);
        if (n1 == null)
        {
            var u1 = DrawUpgrade(h, null);
            if (u1 != null) offer.Skills.Add(new SkillEntry(u1, RawMastery(h, u1) + 1));
            var u2 = DrawUpgrade(h, u1);
            if (u2 != null) offer.Skills.Add(new SkillEntry(u2, RawMastery(h, u2) + 1));
        }
        else
        {
            offer.Skills.Add(new SkillEntry(n1, Mastery.Basic));
            var u = DrawUpgrade(h, null);
            if (u != null) offer.Skills.Add(new SkillEntry(u, RawMastery(h, u) + 1));
            else if (DrawNewSkill(h, n1) is { } n2) offer.Skills.Add(new SkillEntry(n2, Mastery.Basic));
        }

        var candidates = PerkCandidates(h);
        var p1 = DrawPerk(candidates, null, standard: true, special: false) ?? DrawPerk(candidates, null, true, true);
        if (p1 != null) offer.Perks.Add(p1);
        var p2 = DrawPerk(candidates, p1, standard: false, special: true) ?? DrawPerk(candidates, p1, true, true);
        if (p2 != null) offer.Perks.Add(p2);
    }

    /// <summary>The hero's skills (hero vfunc 0x17c = 00b4f020: list entries of type skill with mastery &gt; 0).</summary>
    List<string> KnownSkills(HeroState h) =>
        h.Skills.Where(s => s.Mastery > Mastery.None && (!Db.Perks.TryGetValue(s.SkillId, out var d) || d.IsSkill)).Select(s => s.SkillId).ToList();

    /// <summary>
    /// 00b50db0: none once the hero has six skills. Candidates (00875e20) are the skills without a hero class in
    /// enum order, then the hero's racial skill (00875550); those the hero does not know and other than
    /// <paramref name="except"/>. 00b50be0 weighs them by the class SkillsProbs (0 when not listed) and draws
    /// with 00b509b0; when every weight is 0 it returns the first candidate.
    /// </summary>
    string? DrawNewSkill(HeroState h, string? except)
    {
        if (KnownSkills(h).Count > MaxSkills - 1) return null;
        var list = Db.Perks.Values.Where(d => d.IsSkill && (d.HeroClass.Length == 0 || d.HeroClass == "HERO_CLASS_NONE"))
            .OrderBy(d => d.Index).Select(d => d.Id).ToList();
        if (RacialSkills.GetValueOrDefault(h.Town) is { } racial) list.Add(racial);
        var cands = list.Where(s => RawMastery(h, s) == Mastery.None && s != except).ToList();
        if (cands.Count == 0) return null;
        var probs = Db.SkillProbs.GetValueOrDefault(h.Class) ?? new();
        var weights = cands.Select(s => probs.FirstOrDefault(p => p.Skill == s).Prob).ToList();
        return cands[PickWeighted(weights)];
    }

    /// <summary>00b4f400: a uniform pick (00b4f2f0) among the hero's skills below Expert, other than <paramref name="except"/>.</summary>
    string? DrawUpgrade(HeroState h, string? except)
    {
        var pool = KnownSkills(h).Where(s => RawMastery(h, s) < Mastery.Expert && s != except).ToList();
        return pool.Count == 0 ? null : pool[S.Rng.Next(pool.Count)];
    }

    /// <summary>
    /// 00b4f5c0: a uniform pick among the open perks other than <paramref name="except"/>; types 1 (standard) and 3
    /// (class) are allowed by <paramref name="standard"/>, types 2 (special) and 4 (ultimate) by <paramref name="special"/>.
    /// </summary>
    string? DrawPerk(List<PerkDef> candidates, string? except, bool standard, bool special)
    {
        var pool = candidates.Where(p => p.Id != except && ((p.IsStandardPerk || p.IsClassPerk) ? standard : special)).ToList();
        return pool.Count == 0 ? null : pool[S.Rng.Next(pool.Count)].Id;
    }

    /// <summary>
    /// The perks 00b50ff0 leaves open in the hero's list. Unlocked (00876160 -> 008766a0 -> 00875b30): a perk of a skill
    /// the hero knows that he does not have; standard always, class perk when its HeroClass is the hero's, special and
    /// ultimate when Skills.xdb SkillPrerequisites has an entry for the hero's class whose every dependency he knows
    /// (00875a40). Locked (00875f20): the hero has as many perks of that skill as its mastery (vfunc 0x174, the Pendant
    /// of Mastery adds 1 to the racial skill), the limit being 4 for perks with a hero class once the skill is Expert.
    /// </summary>
    public List<string> OpenPerks(HeroState h) => PerkCandidates(h).Select(p => p.Id).ToList();

    List<PerkDef> PerkCandidates(HeroState h)
    {
        var known = KnownSkills(h).Select(CanonicalSkill).ToHashSet();
        var list = new List<PerkDef>();
        foreach (var p in Db.Perks.Values.OrderBy(p => p.Index))
        {
            if (p.IsSkill || RawMastery(h, p.Id) > Mastery.None || !known.Contains(p.BasicSkill)) continue;
            bool open = p.IsStandardPerk
                || (p.IsClassPerk && p.HeroClass == h.Class)
                || ((p.IsSpecialPerk || p.IsUltimate) && p.PrereqByClass.TryGetValue(h.Class, out var deps)
                    && deps.All(d => RawMastery(h, d) > Mastery.None));
            if (!open) continue;
            int limit = EffectiveMastery(h, p.BasicSkill);
            if (limit > 2 && p.HeroClass.Length > 0 && p.HeroClass != "HERO_CLASS_NONE") limit = 4;
            int taken = h.Perks.Count(id => Db.Perks.TryGetValue(id, out var d) && d.BasicSkill == p.BasicSkill);
            if (taken >= limit) continue;
            list.Add(p);
        }
        return list;
    }

    string? DoChooseLevelUp(ChooseLevelUpCmd c)
    {
        var h = S.Hero(c.HeroId);
        if (h == null || h.Owner != c.Player) return "not your hero";
        if (h.PendingLevelUps.Count == 0) return "no pending level-up";
        var offer = h.PendingLevelUps[0];
        int n = offer.Skills.Count + offer.Perks.Count;
        if (n > 0 && (c.Option < 0 || c.Option >= n)) return "invalid option";
        ApplyLevelUpChoice(h, offer, n == 0 ? -1 : c.Option);
        return null;
    }

    /// <summary>
    /// 00b575d0: the rolled attribute is added (vf 0x1c0(attribute, 1)), the level becomes the pending one, the choice is
    /// learned with its on-learn effect (vf 0x1c8 → 00b54770), Enlightenment is topped up (00b54770 over the held
    /// HERO_SKILL_LEARNING entries), HERO_SPEC_RESEARCHER rolls its rune, and vf 0x1b4 (00b52b10) checks for the next level.
    /// </summary>
    void ApplyLevelUpChoice(HeroState h, LevelUpOffer offer, int option)
    {
        h.PendingLevelUps.Remove(offer);
        if (offer.Attribute.Length > 0) AddStat(h, offer.Attribute, 1);
        h.Level = offer.NewLevel;
        if (option >= 0 && option < offer.Skills.Count)
        {
            var s = offer.Skills[option];
            SetSkillInPlace(h, s);
            Emit(new SkillLearned(h.Id, s.SkillId, s.Mastery) { AnnounceKind = 3 });
            ApplyPerkOnLearn(h, s.SkillId);
        }
        else if (option >= offer.Skills.Count)
        {
            var perk = offer.Perks[option - offer.Skills.Count];
            h.Perks.Add(perk);
            Emit(new SkillLearned(h.Id, perk, Mastery.Basic) { AnnounceKind = 3 });
            ApplyPerkOnLearn(h, perk);
        }
        ApplyLearningBonus(h);
        ResearcherRune(h);
        h.MaxMovePoints = ComputeMaxMovePoints(h);
        LevelUp(h);
    }

    /// <summary>
    /// The hero's skills and perks are one list of {mastery, id} entries (+0x90; 00b4f020 / 00b4f0d0 walk it in order):
    /// a known skill's entry is updated where it stands and only a new one is appended, so the first entry stays the
    /// class skill (the hero screen's Racial row 006c74a0, and the Abilities rows 006c3790 start at the second).
    /// </summary>
    internal static void SetSkillInPlace(HeroState h, SkillEntry s)
    {
        int at = h.Skills.FindIndex(x => x.SkillId == s.SkillId);
        if (at < 0) h.Skills.Add(s);
        else h.Skills[at] = s;
    }

    /// <summary>
    /// Hero vf 0x1c8 = 00b57ab0 for a skill, one level: the entry keeps its place in the hero's list (+0x90; a new skill is
    /// appended at Basic, a known one goes up by one, capped at Expert), then the on-learn effects 00b54770 and the book
    /// rebuild 00b53b10 (<see cref="ApplyPerkOnLearn"/>). Used by the Witch Hut (00b02740 case 0x37), the Seer Hut's skill
    /// award (00a7e2c0 case 10, once per step) and the script GiveHeroSkill (005c43a0 → command vtable 00e0dea4, execute
    /// 00427960 → vf 0x1c8(world, skill)).
    /// </summary>
    internal Mastery LearnSkillLevel(HeroState h, string skill, int announceKind = -1)
    {
        int at = h.Skills.FindIndex(x => x.SkillId == skill);
        Mastery next;
        if (at < 0)
        {
            next = Mastery.Basic;
            h.Skills.Add(new SkillEntry(skill, next));
        }
        else
        {
            next = (Mastery)Math.Min((int)Mastery.Expert, Math.Max(0, (int)h.Skills[at].Mastery) + 1);
            h.Skills[at] = new SkillEntry(skill, next);
        }
        Emit(new SkillLearned(h.Id, skill, next) { AnnounceKind = announceKind });
        ApplyPerkOnLearn(h, skill);
        h.MaxMovePoints = ComputeMaxMovePoints(h);
        return next;
    }

    /// <summary>Primary stats a perk gives while known (00b54770 -> 00b4cbc0; undone by 00b55d80 -> vfunc 0x1bc).</summary>
    static (string Stat, int Amount)? PerkStat(string perk) => CanonicalSkill(perk) switch
    {
        "HERO_SKILL_STUDENT_AWARD" or "HERO_SKILL_SECRETS_OF_DESTRUCTION" => ("Knowledge", 2),
        "HERO_SKILL_LORD_OF_UNDEAD" => ("Knowledge", 1),
        "HERO_SKILL_CASTER_CERTIFICATE" or "HERO_SKILL_MASTER_OF_SECRETS" or "HERO_SKILL_ACADEMY_AWARD" or "HERO_SKILL_INSIGHTS" => ("SpellPower", 2),
        "HERO_SKILL_FOREST_GUARD_EMBLEM" => ("Attack", 2),
        "HERO_SKILL_SEAL_OF_PROTECTION" or "HERO_SKILL_DEFEND_US_ALL" or "HERO_SKILL_BODYBUILDING" => ("Defence", 2),
        _ => null,
    };

    /// <summary>
    /// On-learn effects (00b54770, called by vfunc 0x1c8 after the skill/perk is stored): Enlightenment's stats; the
    /// attribute perks of <see cref="PerkStat"/>; once per hero (flags never cleared): Graduate +1000 experience through
    /// the experience modifiers (+0x2a8), Academy Award +1000 gold (+0x2a9), Caster Certificate +100 mana (+0x2bc), Dark Revelation (+0x2ab) - with L the level
    /// of the current experience (00b4c840) and M the map's level cap: L + 1 &lt; M adds one level's width
    /// (T(L + 1) - T(L)), L + 1 = M sets the experience to T(M), else nothing.
    /// </summary>
    void ApplyPerkOnLearn(HeroState h, string perk)
    {
        // vf 0x1c8 = 00b57ab0: 00b54770, then the book rebuild 00b53b10 (00b57dbd).
        OnLearnEffects(h, perk);
        RebuildBook(h);
    }

    void OnLearnEffects(HeroState h, string perk)
    {
        var id = CanonicalSkill(perk);
        if (id == "HERO_SKILL_LEARNING") { ApplyLearningBonus(h); return; }
        if (PerkStat(id) is { } st) AddStat(h, st.Stat, st.Amount);
        if (id == "HERO_SKILL_DEFEND_US_ALL") DefendUsAllOnLearn(h);
        if (id == "HERO_SKILL_FOREST_GUARD_EMBLEM") ForestGuardEmblemOnLearn(h);
        if (id == "HERO_SKILL_BODYBUILDING") BodybuildingOnLearn(h);
        // 00b54770 cases 0x14 / 0x70: a hero on the map (world vf 0x100) reveals its new sight at once (0098f4e0 mode 1).
        if (id is "HERO_SKILL_SCOUTING" or "HERO_SKILL_DISGUISE_AND_RECKON" && OnMap(h)) RevealAround(h);
        PerkSpellsOnLearn(h, id);
        if (id is not ("HERO_SKILL_STUDENT_AWARD" or "HERO_SKILL_ACADEMY_AWARD" or "HERO_SKILL_DARK_REVELATION"
            or "HERO_SKILL_CASTER_CERTIFICATE")) return;
        if (!h.PerkRewardsClaimed.Add(id)) return;
        switch (id)
        {
            case "HERO_SKILL_STUDENT_AWARD":
                GainExperience(h, 1000);
                break;
            case "HERO_SKILL_CASTER_CERTIFICATE":
                // 00b54770 case 0x51: once per hero (flag +0x2bc) the current mana (+0x158) += 100, not capped
                // (Text/Game/Skills/Common/Sorcery/CasterCertificate: "+100 temporary mana as one-time bonus").
                h.Mana += 100;
                break;
            case "HERO_SKILL_ACADEMY_AWARD":
                if (PlayerByIndex(h.Owner) is { } p) GiveOne(p, Purse.Gold, 1000);
                break;
            case "HERO_SKILL_DARK_REVELATION":
            {
                int maxLevel = Map.HeroMaxLevel > 0 ? Map.HeroMaxLevel : 40;
                int l = Core.Experience.LevelFor(h.Experience);
                if (l + 1 < maxLevel) GainExperience(h, Core.Experience.For(l + 1) - Core.Experience.For(l), modifiersApplied: true);
                else if (l + 1 == maxLevel) GainExperience(h, Core.Experience.For(maxLevel) - h.Experience, modifiersApplied: true);
                break;
            }
        }
    }

    /// <summary>
    /// Defend Us All (00b54770 case 0xb5, 00b55815..00b55980), once per hero (flag +0x2ac, set even when nothing is
    /// given): n = min(120, (day counter (world vf 0xa8, 0-based) / 7 + 1) · 15) creatures of FUN_0045b8e0(army,
    /// CREATURE_GOBLIN 0x75) join the army (vf 0x378). FUN_0045b8e0: a creature without Upgrades (record +0x104) is
    /// itself; else, when the army has an empty slot, its first upgrade; else the first of the upgrades in reverse
    /// order, then the creature, that the army already holds (FUN_0045b0e0); none → nothing.
    /// </summary>
    void DefendUsAllOnLearn(HeroState h)
    {
        if (!h.PerkRewardsClaimed.Add("HERO_SKILL_DEFEND_US_ALL")) return;
        int n = Math.Min(120, ((S.Day - 1) / 7 + 1) * 15);
        if (DefendUsAllCreature(h.Army, "CREATURE_GOBLIN") is not { } c || n <= 0) return;
        bool added = h.Army.TryAdd(c, n);
        if (added)
        {
            Emit(new ArmyChanged(h.Id, -1));
            // 00b558d6..00b55928: with the hero on the map (world vf 0x100) "+n" (009c8920) flies with the creature's
            // icon (004bcca0) over him (009c9120 type 2), as for Forest Guard Emblem.
            if (!h.Garrisoned) Emit(new Message($"creatures_gained:{h.Id}:{c}:{n}", ""));
        }
        LogCreaturesGained(h.Owner, n);   // vf 0x1c after the add (00b55972), whether or not it fitted
    }

    /// <summary>
    /// Forest Guard Emblem (00b54770 case 0x73, 00b54af0..00b54c75): +2 (FUN_00b4cbc0(1, 2)) and, once per hero (flag
    /// +0x2aa, set even when nothing is given), with w = day counter (world vf 0xa8, 0-based) / 7 + 1:
    /// n = 10 (w &lt; 3), 20 (w &lt; 5), 30 (w &lt; 7), 40 (w &lt; 9), else 50 creatures of FUN_0045b8e0(army,
    /// 0x2d CREATURE_BLADE_JUGGLER) join the army (vf 0x378(stack, −1)); logger vf 0x1c (00b54c67) after the add. When
    /// the add succeeded and the hero stands on the map (world vf 0x100), 00b54bcb..00b54c1d flies the count "+n"
    /// (009c8920) with the creature's icon (004bcca0) over the hero (009c9120 type 2): the
    /// <c>creatures_gained:hero:creature:n</c> message.
    /// </summary>
    void ForestGuardEmblemOnLearn(HeroState h)
    {
        if (!h.PerkRewardsClaimed.Add("HERO_SKILL_FOREST_GUARD_EMBLEM")) return;
        int w = (S.Day - 1) / 7 + 1;
        int n = w < 3 ? 10 : w < 5 ? 20 : w < 7 ? 30 : w < 9 ? 40 : 50;
        if (DefendUsAllCreature(h.Army, "CREATURE_BLADE_JUGGLER") is not { } c) return;
        if (h.Army.TryAdd(c, n))
        {
            Emit(new ArmyChanged(h.Id, -1));
            if (!h.Garrisoned) Emit(new Message($"creatures_gained:{h.Id}:{c}:{n}", ""));
        }
        LogCreaturesGained(h.Owner, n);
    }

    string? DefendUsAllCreature(Stack?[] army, string creature)
    {
        if (!Core.Creatures.TryGetValue(creature, out var cd) || cd.Upgrades.Count == 0) return creature;
        if (army.Any(s => s is not { Count: > 0 })) return cd.Upgrades[0];
        foreach (var c in Enumerable.Reverse(cd.Upgrades).Append(creature))
            if (army.Any(s => s is { Count: > 0 } && s.Creature == c)) return c;
        return null;
    }

    /// <summary>The source key of Bodybuilding's next-battle bonus (hero vf 0x1fc / 0x200 with 0x160bd300, 0).</summary>
    internal const int BodybuildingBonusSource = 0x160bd300;

    /// <summary>
    /// Bodybuilding (00b54770 case 0xba, 00b559a7..00b55a3f): unless the hero already holds the next-battle bonus of
    /// source (0x160bd300, 0) (vf 0x1fc), vf 0x200 adds the bonus record with field [4] (+0x10, creature hit points
    /// percent, read by FUN_004bc470 through hero vf 0x330) = Bodybuilding_HPBonusPercent (RPGStats +0x718) — the
    /// list of the next-battle bonus buildings, cleared by the next battle (<see cref="ClearBattleBonuses"/>).
    /// </summary>
    void BodybuildingOnLearn(HeroState h)
    {
        if (!h.VisitedSinceBattle.Add(BodybuildingBonusSource)) return;
        h.NextBattleHitPoints += (int)Core.Stats.Get("combat/HeroSkills/Barbarian/Bodybuilding_HPBonusPercent", 10);
    }

    /// <summary>
    /// The spells 00b54770 gives, each learned with the perk as the source (vf 0xec(spell, param_3[1])), from the map's
    /// spell manager (world vf 0x34, slot 0x14 = the main list +0x24 of a circle):
    /// Insights (case 0x77): circles 1, 2, 3 in turn, the first holding spells the hero can learn (vf 0xe4) and does
    /// not know (vf 0xdc) gives one of them at random (hero RNG +0x1a0); Secrets of Destruction (case 0x92): one random
    /// unknown DESTRUCTIVE spell (FUN_00a34350 = 0) of circles 1..3 together; Absolute Wizardry (case 0x89): every spell of
    /// circles 1..5 (vf 0xec, no can-learn test), then falls through into the mass grant below (00b5527a) with its own id,
    /// which FUN_00a344c0 never matches — nothing more.
    /// The Master perks (cases 0x2e..0x33, 00b5527a..00b5533a): for each spell of the known list (+0x204, in order) whose
    /// Master perk (FUN_00a344c0: FUN_00a33cf0(spell) = the perk) is this one, its mass version (FUN_00a33eb0, when not 0)
    /// is collected, then all are learned. Empowered Spells (case 0x46): the same over FUN_00a34060.
    /// </summary>
    /// <summary>
    /// The perks of 00b54770 that put one fixed entry in the book (hero vf 0xec(entry, perk); the pushed constants of the
    /// disassembly 00b5483d..00b557fd, spell / skill enums from the exe): the combat abilities (school SPECIAL, offered
    /// by the combat book's special bookmark), Dark Ritual (cast on the map) and the combat spells Summon Elementals,
    /// Teleport, Earthquake and Celestial Shield, which the combat book then casts with mana like any entry.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> PerkBookEntry = new Dictionary<string, string>
    {
        ["HERO_SKILL_HOLY_CHARGE"] = "SPELL_HOLY_CHARGE",                    // 0x37 → 0x35
        ["HERO_SKILL_PRAYER"] = "SPELL_PRAYER",                             // 0x38 → 0x36
        ["HERO_SKILL_CONSUME_CORPSE"] = "SPELL_CONSUME_CORPSE",             // 0x3a → 0x39
        ["HERO_SKILL_DEMONIC_STRIKE"] = "SPELL_DEMONIC_STRIKE",             // 0x3c → 0x38
        ["HERO_SKILL_DEATH_SCREAM"] = "SPELL_DEATH_SCREAM",                 // 0x3f → 0x3b
        ["HERO_SKILL_MULTISHOT"] = "SPELL_MULTISHOT",                       // 0x40 → 0x3d
        ["HERO_SKILL_IMBUE_ARROW"] = "SPELL_IMBUE_ARROW",                   // 0x42 → 0x3e
        ["HERO_SKILL_MAGIC_BOND"] = "SPELL_ABILITY_MAGIC_BOND",             // 0x43 → 0x3f
        ["HERO_SKILL_MELT_ARTIFACT"] = "SPELL_ABILITY_MELT_ARTIFACT",       // 0x44 → 0x40
        ["HERO_SKILL_DARK_RITUAL"] = SpellAbilityDarkRitual,                // 0x47 → 0x43
        ["HERO_SKILL_ENCOURAGE"] = "SPELL_ENCOURAGE",                       // 0x4b → 0x34
        ["HERO_SKILL_FIRE_AFFINITY"] = "SPELL_SUMMON_ELEMENTALS",           // 0x61 → 0x2b
        ["HERO_SKILL_SPIRIT_LINK"] = "SPELL_SPIRIT_LINK",                   // 0x6c → 0x3a
        ["HERO_SKILL_COUNTERSPELL"] = "SPELL_ABILITY_COUNTERSPELL",         // 0x84 → 0x41
        ["HERO_SKILL_UNSUMMON"] = "SPELL_ABILITY_UNSUMMON",                 // 0x88 → 0x42
        ["HERO_SKILL_TELEPORT_ASSAULT"] = "SPELL_TELEPORT",                 // 0x8a → 0x20
        ["HERO_SKILL_SHAKE_GROUND"] = "SPELL_EARTHQUAKE",                   // 0x8b → 0x29
        ["HERO_SKILL_REFRESH_RUNE"] = "SPELL_ABILITY_REFRESH_RUNE",         // 0x98 → 0x103
        ["HERO_SKILL_RUNIC_ARMOR"] = "SPELL_CELESTIAL_SHIELD",              // 0xa6 → 0x22
        ["HERO_SKILL_POWERFULL_BLOW"] = "SPELL_EFFECT_POWERFULL_BLOW",      // 0xaf → 0x131
    };

    void PerkSpellsOnLearn(HeroState h, string id)
    {
        switch (id)
        {
            case "HERO_SKILL_INSIGHTS":
                for (int lvl = 1; lvl <= 3; lvl++)
                {
                    var cand = Buckets.All[lvl].Where(sp => CanLearnSpell(h, sp) && !KnowsSpell(h, sp)).ToList();
                    if (cand.Count == 0) continue;
                    LearnSpell(h, cand[S.Rng.Next(cand.Count)], force: true, source: id);
                    return;
                }
                break;
            case "HERO_SKILL_SECRETS_OF_DESTRUCTION":
            {
                var cand = new List<string>();
                for (int lvl = 1; lvl <= 3; lvl++)
                    cand.AddRange(Buckets.All[lvl].Where(sp => SchoolNo(Core.Spell(sp)!.School) == 0 && !KnowsSpell(h, sp)));
                if (cand.Count > 0) LearnSpell(h, cand[S.Rng.Next(cand.Count)], force: true, source: id);
                break;
            }
            case var single when PerkBookEntry.TryGetValue(single, out var entry):
                // 00b54770: vf 0xec(entry, the perk as its source) — one book entry per perk (disassembly 00b5483d..00b557fd).
                LearnSpell(h, entry, force: true, source: id);
                break;
            case "HERO_SKILL_POWER_OF_HASTE" or "HERO_SKILL_POWER_OF_STONE":
                // Cases 0x8f / 0x90 (00b55053 / 00b55084): vf 0xec(FUN_00a33eb0(0x18 SPELL_HASTE / 0x19 SPELL_STONESKIN)) —
                // the mass version's entry.
                if (MassVersion(id == "HERO_SKILL_POWER_OF_HASTE" ? "SPELL_HASTE" : "SPELL_STONESKIN") is { } m)
                    LearnSpell(h, m, force: true, source: id);
                break;
            case "HERO_SKILL_ABSOLUTE_WIZARDY":
                for (int lvl = 1; lvl <= 5; lvl++)
                    foreach (var sp in Buckets.All[lvl].ToList()) LearnSpell(h, sp, force: true, source: id);
                break;
            case "HERO_SKILL_MASTER_OF_CURSES" or "HERO_SKILL_MASTER_OF_MIND" or "HERO_SKILL_MASTER_OF_SICKNESS"
                or "HERO_SKILL_MASTER_OF_BLESSING" or "HERO_SKILL_MASTER_OF_ABJURATION" or "HERO_SKILL_MASTER_OF_WRATH":
                foreach (var mass in h.Spells.Where(s => KnowsSpell(h, s)).Select(MassVersion).ToList())
                    if (mass != null && MassSpellPerk[mass] == id) LearnSpell(h, mass, force: true, source: id);
                break;
            case "HERO_SKILL_EMPOWERED_SPELLS":
                foreach (var emp in h.Spells.Where(s => KnowsSpell(h, s)).Select(EmpoweredVersion).ToList())
                    if (emp != null) LearnSpell(h, emp, force: true, source: id);
                break;
        }
    }

    /// <summary>
    /// 00b55d80 (Memory Mentor, from 00b56050): takes back the stats of <see cref="ApplyPerkOnLearn"/> (vf 0x1bc with the
    /// negated amount); one-time rewards stay. The spell-giving perks (cases 0x2e..0x33, 0x37, 0x38, 0x3a, 0x3c, 0x3f,
    /// 0x40, 0x42..0x44, 0x46, 0x47, 0x4b, 0x61, 0x6c, 0x77, 0x84, 0x88..0x8b, 0x8f, 0x90, 0x92, 0x98, 0xa6, 0xaf) call
    /// 00b53fa0(perk): the perk leaves the source list (+8..+0xc) of every book entry (+0x1e0, 0x14 bytes each) that
    /// names it, and an entry left with no source and no artifact object goes unless hero vf 0xdc(spell) holds —
    /// UNVERIFIED: 0xdc taken as "the hero learned it himself", which an entry with sources never is here. Leadership
    /// (4, 0x80) and Luck (5) only refresh (00b4be60(0) / 00b51290(0)); case 0x19 recomputes hero +0x15c (00b4bc30),
    /// not modelled.
    /// </summary>
    void RevertOnUnlearn(HeroState h, string skill)
    {
        var id = CanonicalSkill(skill);
        if (id == "HERO_SKILL_LEARNING") { RevokeLearningBonus(h); return; }
        if (PerkStat(id) is { } st) AddStat(h, st.Stat, -st.Amount);
        foreach (var spell in h.SpellSources.Where(kv => kv.Value.Contains(id)).Select(kv => kv.Key).ToList())
        {
            var sources = h.SpellSources[spell];
            sources.Remove(id);
            if (sources.Count > 0) continue;
            h.SpellSources.Remove(spell);
            h.Spells.Remove(spell);
        }
    }
}
