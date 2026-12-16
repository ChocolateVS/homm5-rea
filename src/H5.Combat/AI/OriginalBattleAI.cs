using H5.Core.Numerics;

namespace H5.Combat.AI;

/// <summary>
/// Port of the original combat AI (NWorld::CCombatAI; think loop FUN_008d6a70). Per decision it
/// 1. picks the think level (FUN_008d0840) and from it the AI/Combat Difficulty* row (FUN_00a2f0d0),
/// 2. builds candidate commands for the acting unit or hero (FUN_008d6940 and the generators it calls),
/// 3. simulates each on a copy of the battle and scores the resulting position with the two-sided
///    combat value (FUN_008d5eb0 → FUN_00bfc2a0, see <see cref="CombatValue"/>),
/// 4. drops candidates whose compare type rules them out (FUN_008d1cb0 "Excluded by start value" /
///    "…by start health value" / "…by mana limit"),
/// 5. picks the best survivor with the original ordering (FUN_008d0030): fewer turns, lower priority,
///    better combat value, non-spell over spell, cheaper move; and defends when nothing survives
///    ("End of choose. Chose defend.").
/// Every generated candidate is evaluated: the exe has no candidate cap. Look-ahead search
/// (FUN_008d10e0) runs only when lookAheadTime = round(unit vf 0x174 · combat_ai_lookahead) is not 0 (think +0x20,
/// FUN_008d27a0); the console variable (DAT_00ff699c, registered at 008d761f) is 0 by default, so it is not ported. All randomness
/// comes from simulations on cloned states, so decisions are deterministic; the survivors are visited in an order
/// shuffled by a generator seeded with the combat generator's state (<see cref="ShuffledOrder"/>), which only matters for exact ties.
/// Ledger: docs/rules/AUDIT_AI.md, "Combat AI".
/// </summary>
public sealed partial class OriginalBattleAI : ISteppedBattleAI
{
    /// <summary>
    /// Game difficulty on the script scale (AdvState.Difficulty: 0 Easy, 1 Normal, 2 Hard, 3 Heroic). Not read by the
    /// exe's combat AI: FUN_008d0840 and the flee decision take the combat's own value (vf 0x38 → CCombat+0x94,
    /// <see cref="ExeCombatDifficulty"/>), which the game difficulty never reaches.
    /// </summary>
    public int GameDifficulty { get; init; } = 1;
    /// <summary>
    /// Which sides belong to a human player (the exe asks the side's player, vf 0x190). Null: a side is human unless
    /// <see cref="BattleState.AiControlled"/> marks it as a computer side.
    /// </summary>
    public bool[]? HumanSides { get; init; }
    /// <summary>Forces a Difficulty* row (tools and tests); null uses the exe's choice.</summary>
    public AiDifficulty? RowOverride { get; init; }

    CombatAiStats? _stats;

    /// <summary>
    /// Per side, the owner's money estimations (combat army vf 0x140 = FUN_004db230: 7 doubles, 0.0 each unless the
    /// side has a player and the combat is not a simulation, then the AI money values FUN_00a31e50 / FUN_00a325b0) used by
    /// the rune purchase test <see cref="BuysRune"/>. Null (or a null side): the exe's 0.0 default.
    /// </summary>
    public double[]?[]? RuneMoneyValues { get; init; }

    /// <summary>
    /// The option `combat_ai_use_magic_for_human` (stock default 0), copied into each army's auto-combat options by
    /// CSetArmyAutocombatOptions (00580600 → army vf 0x148; read back as army vf 0x144 = army +0xb0). Off: the mana limit
    /// FUN_00a2f280 keeps a human side's hero from spending mana (<see cref="ExeManaLimit"/>).
    /// </summary>
    public bool UseMagicForHuman { get; init; }

    /// <summary>A copy for one battle: game difficulty (script scale) and which sides are human.</summary>
    public OriginalBattleAI For(int gameDifficulty, bool[]? humanSides, double[]?[]? runeMoneyValues = null) =>
        new()
        {
            GameDifficulty = gameDifficulty, HumanSides = humanSides, RowOverride = RowOverride, Retreats = Retreats, _stats = _stats,
            UseMagicForHuman = UseMagicForHuman,
            RuneMoneyValues = runeMoneyValues ?? RuneMoneyValues,
        };

    public sealed class Candidate
    {
        public required BattleCommand Command;
        /// <summary>Turns before the action takes effect (record +0xc, 0 by default; approach and guard moves ≥ 1).</summary>
        public int Turns;
        /// <summary>Rank (record +0xac); lower wins. Default 2 (FUN_008d7550); generators set it with FUN_008d00d0.</summary>
        public int Priority = 2;
        public int MovePrice;
        public bool IsSpell;
        /// <summary>Record +0xb0: 1 = must not be worse than the start position, 2 = also keep own HP, 0 = always kept.</summary>
        public int CompareType;
        public CombatValue? Value;
        /// <summary>Record +0xa8: the actor's mana after the simulated command (actor vf 0x234, FUN_008d5eb0).</summary>
        public int ManaAfter;
        public string Label = "";
    }

    /// <summary>The last decision's candidates, for logging and tests.</summary>
    public IReadOnlyList<Candidate> LastCandidates { get; private set; } = Array.Empty<Candidate>();
    public CombatMode LastMode { get; private set; }
    /// <summary>The last think's chance-to-act table (FUN_00a30920).</summary>
    public ChanceToAct? LastChance { get; private set; }
    /// <summary>The think level and row used by the last decision.</summary>
    public int LastLevel { get; private set; }
    public AiDifficulty LastRow { get; private set; }

    public BattleCommand Decide(Battle b, int side) => ISteppedBattleAI.Finish(DecideSteps(b, side));

    /// <summary>
    /// <see cref="Decide"/> in steps (<see cref="ISteppedBattleAI"/>): the same work in the same order, with a pause
    /// (null) inside candidate generation (<see cref="GenerateSteps"/>), after each candidate's simulated command and
    /// after its scoring, and inside the flee decision's simulated round, so a caller without threads can spread one
    /// decision over several frames. The last element is the command.
    /// </summary>
    public IEnumerable<BattleCommand?> DecideSteps(Battle b, int side)
    {
        _stats ??= CombatAiStats.Load(b.Db);
        var s = b.State;
        // An AI army's tactics phase (004d9520 → army vf 0x44 = 004d95b0): auto placement FUN_0085a190 (the battle-start
        // placement, ExeAutoPlacement), then the phase is ended at once (army vf 0xd0); the AI places nothing itself.
        if (s.Phase == BattlePhase.Tactics) { yield return new EndTacticsCmd { Side = side }; yield break; }
        var la = b.GetLegalActions();
        if (la == null || b.SideToAct != side) { yield return new WaitCmd(Actor.Hero(side)) { Side = side }; yield break; }

        // FUN_00c97930 runs the flee decision (FUN_00c972d0) before every think; the flag becomes a retreat (0054b650).
        // A unit that plays itself (unit vf 0xd8: a war machine without its perk, a siege tower) never reaches the army's
        // CCombatAI: the combat's turn loop (00af5930 → 00af2c60) runs FUN_00bbcb40's think for it, without the flee decision,
        // whichever side owns it (Battle.PlaysItself; a human side's is played inside the battle, Battle.AutoMachineTurn).
        string? retreat = null;
        if (Retreats && !(!la.IsHero && !s.Simulated && s.Unit(la.Actor) is { } self && b.PlaysItself(self)))
            foreach (var step in RetreatDecisionSteps(b, side))
            {
                if (step.Done) { retreat = step.Reason; break; }
                yield return null;
            }
        LastRetreat = retreat;
        if (LastRetreat != null) { yield return new SurrenderCmd { Side = side, PayRansom = false }; yield break; }

        // FUN_00a30e70 → FUN_00a30920: the think's chance-to-act table (settings +0xb0 = think +0x1c4), which every position
        // value of the think takes (FUN_00bfc2a0's 4th argument); the flee decision above passes none.
        var chance = ChanceToAct.Build(b, side);
        LastChance = chance;
        // FUN_00bfc2a0's 3rd argument is the think's unit (think +0x14): its own ATB term is left out of the bonus.
        int actor = la.IsHero ? -1 : la.Actor;
        var start = CombatValue.Of(b, side, chance, actor);
        var mode = SelectMode(start);
        LastMode = mode;
        var coefs = _stats.CompareCoefs;
        bool human = HumanSides is { } hs ? hs[side] : !s.AiControlled[side];
        LastLevel = ExeThinkLevel(human, ExeCombatDifficulty);
        LastRow = RowOverride ?? ExeRow(LastLevel);
        var diff = _stats.Difficulty[(int)LastRow];

        // FUN_00a2f430 ("We are too weak to win", settings +0xa0 → think +0x1b4).
        bool tooWeak = TooWeak(start);
        var candidates = new List<Candidate>();
        foreach (var _ in GenerateSteps(b, la, side, diff, tooWeak, start, candidates)) yield return null;
        // FUN_008d6940: nothing generated with the restricting switches on → clear them and generate again.
        if (candidates.Count == 0 && tooWeak)
            foreach (var _ in GenerateSteps(b, la, side, diff, false, start, candidates)) yield return null;

        int manaLimit = ManaLimit(b, side, la, start, human);
        var cache = new Dictionary<BattleCommand, (CombatValue?, int)>();
        var survivors = new List<Candidate>();
        foreach (var c in candidates)
        {
            if (!cache.TryGetValue(c.Command, out var r))
            {
                var sim = new Battle(b.Db, s.Clone()) { InThink = true };
                bool applied = sim.Apply(c.Command).Ok;
                yield return null;
                r = applied ? (CombatValue.Of(sim, side, chance, actor), la.IsHero ? sim.State.Heroes[side].Mana : 0) : (null, 0);
                cache[c.Command] = r;
                yield return null;
            }
            if (r.Item1 == null) continue;
            (c.Value, c.ManaAfter) = r;
            if (Excluded(c, start, coefs, mode, manaLimit)) continue;
            survivors.Add(c);
        }
        LastCandidates = candidates;
        if (survivors.Count == 0) { yield return Defend(la, side); yield break; }

        var order = ShuffledOrder(survivors.Count, ShuffleSeed(s.Rng));
        var best = survivors[order[0]];
        for (int i = 1; i < order.Length; i++)
            if (CandidateBetter(best, survivors[order[i]], coefs, mode)) best = survivors[order[i]];
        yield return best.Command;
    }

    /// <summary>
    /// Seed of the survivors' shuffle (FUN_008d1cb0 0x008d22aa..0x008d22fb): a fresh generator (FUN_008c06c0) is seeded
    /// (vf 4 = FUN_008c07b0) with the combat generator's current state (combat vf 0xc = FUN_00af80f0 → CCombat +0xd4, vf 0 =
    /// FUN_00724930: the state, not advanced). The combat's own stream is not consumed. Ours: the low 32 bits of the battle
    /// generator's first state word (our battle generator is not the exe's, so the order differs from the exe's for the same position).
    /// </summary>
    public static int ShuffleSeed(Rng r) => unchecked((int)(uint)r.S0);

    /// <summary>
    /// The visiting order of the choice (FUN_008d1cb0): indices 0..n−1 shuffled by FUN_008d70f0 — for i = 1..n−1,
    /// j = rand(i + 1) and swap a[i] with a[j] — with the exe generator's draw FUN_008c0470: two LCG steps
    /// s1 = s·0x343fd + 0x269ec3, s2 = s1·0x343fd + 0x269ec3, state s2, result ((s1 &gt;&gt; 7) ^ (s2 · 0x40)) mod n (unsigned).
    /// The best candidate starts as the first index and each later one replaces it when FUN_008d0030 prefers it, so only
    /// exact ties depend on the order.
    /// </summary>
    public static int[] ShuffledOrder(int n, int seed)
    {
        var a = new int[n];
        for (int i = 0; i < n; i++) a[i] = i;
        int st = seed;
        for (int i = 1; i < n; i++)
        {
            int s1 = unchecked(st * 0x343fd + 0x269ec3);
            int s2 = unchecked(s1 * 0x343fd + 0x269ec3);
            st = s2;
            int j = (int)(unchecked((uint)((s1 >> 7) ^ (s2 * 0x40))) % (uint)(i + 1));
            (a[i], a[j]) = (a[j], a[i]);
        }
        return a;
    }

    // ---------------------------------------------------------------- think level and row

    /// <summary>
    /// CCombat+0x94 (combat vf 0x38 = 00af7e70), the "engine difficulty" FUN_008d0840 and the flee decision (004f6670) read:
    /// the constructor 00af7280 sets 4 (and +0x138 = 0, combat vf 0x110 = 00af7f30); the only other writer is the save
    /// restore 00af8640 (CCombat's operator&amp; through its +0x19c base: chunk 7 = +0x94 and chunk 0x1f = +0x138, 4 raw
    /// bytes each, saver vf 0x28), which reloads what the object held. The five callers of the factory 00af7520 (00432d30,
    /// 007a9e60, 007e1e40, 007e2ca0, 00a77b10) set the combat up through vf 4 (+0x134), vf 0x2c (+0xb4) and the objects
    /// vf 0xc (+0xd4) / vf 0x10 (+0x174) return, never +0x94 / +0x138, and no store of the exe at +0x94 / +0x138 or at
    /// those offsets from the +8 / +0x19c / +0x1ac bases reaches a CCombat. So a computer side thinks at level
    /// FUN_004f66c0(4) = 6 (the DifficultyHeroic row) and its flee test passes the difficulty gate and takes no difficulty offset off the threshold (004f6680: 0 for engine 4), on every game difficulty.
    /// </summary>
    public const int ExeCombatDifficulty = 4;

    /// <summary>Engine difficulty (0 Normal, 1 Easy, 2 Hard, 3 Heroic) from the script scale; inverse of the script map 00a33780.</summary>
    public static int EngineDifficulty(int script) => script switch { 0 => 1, 1 => 0, 2 => 2, _ => 3 };

    /// <summary>
    /// Think level (think +0x18, set to 4 by the constructor FUN_008d27a0, then FUN_008d0840): a nested look-ahead
    /// think → 2 (not ported); combat vf 0x110 (CCombat+0x138, always 0: see <see cref="ExeCombatDifficulty"/>) 1 → 3, 2 → 1; otherwise a
    /// human side → max(level, 5) = 5, a computer side → FUN_004f66c0(engine difficulty): 0, 1 → 0; 2 → 4; 3 → 5; 4 → 6.
    /// </summary>
    public static int ExeThinkLevel(bool humanSide, int engineDifficulty)
    {
        if (humanSide) return 5;
        return engineDifficulty switch { 0 or 1 => 0, 3 => 5, 4 => 6, _ => 4 };
    }

    /// <summary>
    /// Row getter FUN_00a2f0d0: level ≤ 3 → DifficultyNormal (RPGStats+0xb60); level ≥ 4 → DifficultyHeroic (+0xb78).
    /// Its middle branch (3 &lt; level &lt; 4 → DifficultyHard, +0xb6c) can never be taken and DifficultyEasy (+0xb54) is never read.
    /// </summary>
    public static AiDifficulty ExeRow(int level) => level <= 3 ? AiDifficulty.Normal : AiDifficulty.Heroic;

    // ---------------------------------------------------------------- mode, exclusion, comparator

    /// <summary>Kamikaze below min(threshold, 1000), power saving above its threshold (exe FUN_00a2f4d0).</summary>
    public CombatMode SelectMode(CombatValue start)
    {
        var st = _stats!;
        int enemy = start.EnemyPower;
        if (enemy <= 0) return CombatMode.Normal;
        double ratio = start.MyPower / (double)enemy;
        double kamikaze = Math.Max(0, Math.Min(st.KamikazeModeThreshold, 1000));
        double saving = Math.Max(0, Math.Min(st.PowerSavingThreshold, 1000));
        if (ratio < kamikaze) return CombatMode.Kamikaze;
        if (saving < ratio) return CombatMode.PowerSaving;
        return CombatMode.Normal;
    }

    /// <summary>FUN_00a2f430: our/enemy power ratio below the (clamped) KamikazeModeTreshold → "We are too weak to win".</summary>
    bool TooWeak(CombatValue start)
    {
        int enemy = start.EnemyPower;
        if (enemy <= 0) return false;
        double t = Math.Max(0, Math.Min(_stats!.KamikazeModeThreshold, 1000));
        return start.MyPower / (double)enemy < t;
    }

    /// <summary>
    /// FUN_008d1cb0 exclusions. Compare type 1: dropped when the start position is better (FUN_00bfae20(candidate, start));
    /// type 2: also dropped when own HP (value [6] of the own half, record +0x74 vs think +0x98) falls below the start's.
    /// Otherwise (also a type 1 the start does not beat) a spell (record +0xb4) is "Excluded by mana limit" when the
    /// actor's mana after it (record +0xa8) is below the think's limit (think +0x1b0 = settings +0x9c, <see cref="ExeManaLimit"/>).
    /// </summary>
    public static bool Excluded(Candidate c, CombatValue start, CombatModeCoefs coefs, CombatMode mode, int manaLimit = 0)
    {
        if (c.CompareType == 1 && CombatValue.IsBetter(start, c.Value!, coefs, mode)) return true;
        if (c.CompareType == 2 && (CombatValue.IsBetter(start, c.Value!, coefs, mode) || c.Value!.My.Health < start.My.Health)) return true;
        return c.IsSpell && c.ManaAfter < manaLimit;
    }

    /// <summary>
    /// The think's mana limit (FUN_00a30460 → FUN_00a2f280(actor), once per think). A creature has no caster (actor
    /// vf 0x74 = 0: limit 0). For a hero: a computer player (vf 0x18c) → 0; a human player (vf 0x190) whose army's
    /// auto-combat option is off (<see cref="UseMagicForHuman"/>) → the caster's mana M, so every spell that spends mana is
    /// dropped; otherwise the damage rule <see cref="ExeManaLimit"/> on the start value. GAP-detail: M is read as caster
    /// vf 0 → vf 4, not identified; the hero's current mana is used (any M ≥ it gives the same exclusions when the option is off).
    /// </summary>
    int ManaLimit(Battle b, int side, LegalActions la, CombatValue start, bool human)
    {
        if (!la.IsHero || !human) return 0;
        int m = b.State.Heroes[side].Mana;
        if (!UseMagicForHuman) return m;
        return ExeManaLimit(start.My.DamageVs(start.Enemy), (int)start.Enemy.Health, m);
    }

    /// <summary>
    /// FUN_00a2f280's damage rule: d = our damage (FUN_00bfa1b0 of our half vs the enemy's), h = the enemy health
    /// (value [6]), both FILD → FSTP float (chopped). d &lt; h → 0; d ≤ chop(h · 10) (00e22820) → FISTP (chop control word)
    /// of chop(chop(1 − chop(h / d)) · mana) (x87, 0x00a2f33f..0x00a2f398); else the whole mana.
    /// </summary>
    public static int ExeManaLimit(int ourDamage, int enemyHealth, int mana)
    {
        float d = X87.Chop(ourDamage), h = X87.Chop(enemyHealth);
        if (d < h) return 0;
        if (d <= X87.Mul(h, 10f)) return X87.Fist(X87.Mul(X87.Sub(1f, X87.Div(h, d)), mana));
        return mana;
    }

    /// <summary>True when <paramref name="cand"/> should replace <paramref name="cur"/> (exe FUN_008d0030(cur, cand)).</summary>
    public static bool CandidateBetter(Candidate cur, Candidate cand, CombatModeCoefs coefs, CombatMode mode)
    {
        if (cur.Turns >= 0 && cand.Turns >= 0 && cur.Turns != cand.Turns) return cand.Turns < cur.Turns;
        if (cur.Priority != cand.Priority) return cand.Priority < cur.Priority;
        if (CombatValue.IsBetter(cand.Value!, cur.Value!, coefs, mode)) return true;
        if (CombatValue.IsBetter(cur.Value!, cand.Value!, coefs, mode)) return false;
        if (cur.IsSpell != cand.IsSpell) return cur.IsSpell;
        return cand.MovePrice < cur.MovePrice;
    }

    /// <summary>
    /// "End of choose. Chose defend." (008d1cb0): despite the log text the record is a CWaitCreatureCmd (vtable 00e17ddc, RTTI
    /// .?AVCWaitCreatureCmd; the defend command is CDefendCreatureCmd, vtable 00e17db8), whose execute 004e0330 calls the unit's
    /// wait (vf 0x210: creature 008a1990 → base 00a6b570, ATB 0.5), with no once-per-turn test. A tower (no wait) keeps its
    /// turn end (<see cref="DefendCmd"/> → <c>DoTowerCommand</c>).
    /// </summary>
    static BattleCommand Defend(LegalActions la, int side) =>
        la.CanWait || la.IsHero ? new WaitCmd(la.Actor) { Side = side } : new DefendCmd(la.Actor) { Side = side };

    // ---------------------------------------------------------------- spell tables

    /// <summary>Exe spell name of a spell or ability id (creature abilities are SPELL_ABILITY_* spells in the exe).</summary>
    static string ExeName(string id) =>
        id.StartsWith("SPELL_") ? id : "SPELL_ABILITY_" + (id.StartsWith("ABILITY_") ? id["ABILITY_".Length..] : id);

    /// <summary>Compare type of a spell candidate (FUN_008d02b0, the same in every spell generator).</summary>
    public static int SpellCompareType(string id) => ExeName(id) switch
    {
        "SPELL_ABILITY_RESURRECT_ALLIES" or "SPELL_ABILITY_SCATTER_SHOT" or "SPELL_ABILITY_GATING" or "SPELL_ABILITY_SUMMON_BALOR"
            or "SPELL_ABILITY_EXPLOSION" or "SPELL_ABILITY_RANDOM_CAST_DARK" or "SPELL_ABILITY_RANDOM_CAST_DARK_LIGHT"
            or "SPELL_ABILITY_DASH" or "SPELL_WARCRY_WORD_OF_THE_CHIEF" or "SPELL_ABILITY_DEATH_WAIL"
            or "SPELL_ABILITY_ORDER_OF_THE_CHIEF" => 1,
        "SPELL_ABILITY_BERSERKER_RAGE" or "SPELL_ABILITY_SUMMON_OTHER" => 2,
        _ => 0,
    };

    /// <summary>
    /// Spells allowed while "too weak" (FUN_008d6670 with think +0x1b4): FUN_008d0bd0 — a damage spell (FUN_00977c80) or
    /// one of BATTLE_DIVE, SCATTER_SHOT, EXPLOSION, BERSERKER_RAGE, STORMBOLT, DEATH_WAIL, LEAP, PACK_DIVE — or INVISIBILITY.
    /// </summary>
    public static bool AllowedWhenTooWeak(Battle b, string id, HeroState? hero) => b.ExeDamageSpell(id, hero) || ExeName(id) is
        "SPELL_ABILITY_BATTLE_DIVE" or "SPELL_ABILITY_SCATTER_SHOT" or "SPELL_ABILITY_EXPLOSION" or "SPELL_ABILITY_BERSERKER_RAGE"
        or "SPELL_ABILITY_STORMBOLT" or "SPELL_ABILITY_DEATH_WAIL" or "SPELL_ABILITY_LEAP" or "SPELL_ABILITY_PACK_DIVE"
        or "SPELL_ABILITY_INVISIBILITY";

    /// <summary>Area spells that get their own centre search (FUN_008d04c0 kinds 1 and 2) and have an area in our engine.</summary>
    static bool AreaSpell(string id) => id is "SPELL_FIREBALL" or "SPELL_FROST_RING" or "SPELL_METEOR_SHOWER" or "SPELL_STONE_SPIKES";

    // ---------------------------------------------------------------- candidate generation (FUN_008d6940)

    /// <summary>
    /// Candidate generation into <paramref name="list"/> in steps (a pause after the spells and after each melee-phase
    /// record, see <see cref="DecideSteps"/>); the records and their order are those of one uninterrupted pass.
    /// </summary>
    IEnumerable<bool> GenerateSteps(Battle b, LegalActions la, int side, CombatDifficulty diff, bool tooWeak, CombatValue start, List<Candidate> list)
    {
        var s = b.State;
        var enemies = s.Living.Where(e => b.Controller(e) != side && !e.IsObject).ToList();
        var hero = la.IsHero ? s.Heroes[side] : null;

        // A war machine (FUN_008d6940: actor vf 0x7c, the war-machine interface, record +0x1c): Ballista (1) shots,
        // Catapult (2) shots at the buildings, First Aid Tent (3) its spells and abilities only; any other machine (the
        // Ammo Cart) generates nothing and defends. A siege tower (no creature interface vf 0x6c, building interface vf 0x84):
        // the shooter records of FUN_008d3950(0).
        if (!la.IsHero && s.Unit(la.Actor) is { } wm && (wm.IsWarMachine && wm.CreatureId != "WAR_MACHINE_FIRST_AID_TENT" || Battle.IsSiegeTower(wm)))
        {
            MachineRecords(b, wm, side, la, list, start);
            yield break;
        }

        // Spells and abilities (FUN_008d6670).
        foreach (var sp in la.Spells)
        {
            var def = b.Db.Spell(sp.Spell);
            if (def == null || def.Level > diff.MaxSpellLevelToCast) continue;
            if (tooWeak && !AllowedWhenTooWeak(b, sp.Spell, hero)) continue;
            bool rune = def.School == "MAGIC_SCHOOL_RUNIC" && hero != null;
            switch (sp.Targeting)
            {
                case Battle.SpellTargeting.None:
                    if (rune && !RunePurchase(b, hero!, def, null, side, start)) break;
                    list.Add(Spell(b, new CastSpellCmd(la.Actor, sp.Spell) { Side = side, Wand = sp.Wand }, sp.Spell, Array.Empty<Unit>(), sp.Spell));
                    break;
                case Battle.SpellTargeting.Unit:
                    foreach (var t in sp.Targets)
                    {
                        if (rune && !RunePurchase(b, hero!, def, t, side, start)) continue;
                        list.Add(Spell(b, new CastSpellCmd(la.Actor, sp.Spell, t) { Side = side, Wand = sp.Wand }, sp.Spell, Hit(s, t), $"{sp.Spell}->{t}"));
                    }
                    break;
                case Battle.SpellTargeting.Cell:
                    foreach (var (cell, hit) in SpellCells(b, sp.Spell, side, enemies, diff))
                        list.Add(Spell(b, new CastSpellCmd(la.Actor, sp.Spell, null, cell) { Side = side, Wand = sp.Wand }, sp.Spell, hit, $"{sp.Spell}@{cell.X},{cell.Y}"));
                    break;
            }
        }
        foreach (var ab in la.Abilities)
        {
            // 008d6670 skips the Imbue Arrow entry (0x3e): the AI never imbues.
            if (ab.Ability.StartsWith("IMBUE_ARROW:")) continue;
            if (tooWeak && !AllowedWhenTooWeak(b, ab.Ability, hero)) continue;
            switch (ab.Targeting)
            {
                case Battle.AbilityTargeting.None:
                    list.Add(Spell(b, new UseAbilityCmd(la.Actor, ab.Ability) { Side = side }, ab.Ability, Array.Empty<Unit>(), ab.Ability));
                    break;
                case Battle.AbilityTargeting.Cell when ab.Ability == Ab.Gating:
                    // FUN_008d28e0: the ring cells around the field's units (Battle.GatingAiCells).
                    foreach (var cell in b.GatingAiCells(s.Unit(la.Actor)!, Defensive(b, side, start)))
                        list.Add(Spell(b, new UseAbilityCmd(la.Actor, ab.Ability, null, cell) { Side = side }, ab.Ability, Array.Empty<Unit>(), $"{ab.Ability}@{cell.X},{cell.Y}"));
                    break;
                case Battle.AbilityTargeting.Cell:
                    foreach (var (cell, hit) in SpellCells(b, ab.Ability, side, enemies, diff))
                        list.Add(Spell(b, new UseAbilityCmd(la.Actor, ab.Ability, null, cell) { Side = side }, ab.Ability, hit, $"{ab.Ability}@{cell.X},{cell.Y}"));
                    break;
                default:
                    foreach (var t in ab.Targets)
                        list.Add(Spell(b, new UseAbilityCmd(la.Actor, ab.Ability, t) { Side = side }, ab.Ability, Hit(s, t), $"{ab.Ability}->{t}"));
                    break;
            }
        }

        yield return false;
        if (!la.IsHero && s.Unit(la.Actor) is { IsWarMachine: true }) yield break;   // the tent: FUN_008d6670 only
        if (la.IsHero)
        {
            // Hero turn (FUN_008d2e90 "Hero melee"): a strike at every valid target, priority FUN_008d00d0(target, hero, 0).
            foreach (var t in la.HeroAttack)
                list.Add(new Candidate
                {
                    Command = new HeroAttackCmd(t) { Side = side }, Label = $"hero->{t}",
                    Priority = s.Unit(t) is { } tu ? TargetPriority(b, tu, null, false, 0, 0) : 2,
                });
            yield break;
        }

        var u = s.Unit(la.Actor)!;
        // Shooters (FUN_008d6850 → FUN_008d3950 "Shoot"): spells and one shot per target, nothing else.
        bool catapultAttacking = CatapultAttacking(b, u, start);
        if (la.Shoot.Count > 0)
        {
            bool shortShots = ShortCombat(b, side, start);
            foreach (var t in la.Shoot.Where(t => s.Unit(t) is not { } tu0 || !SkipCatapult(tu0, catapultAttacking) && !ShotSkip(tu0, shortShots)))
                list.Add(new Candidate
                {
                    Command = new ShootCmd(u.Id, t) { Side = side }, Label = $"shoot->{t}",
                    Priority = s.Unit(t) is { } tu ? TargetPriority(b, tu, u, false, 0, 0) : 2,
                });
            yield break;
        }

        // Melee (FUN_008d68c0 → FUN_008d64e0; FUN_008d5b90 when that adds nothing).
        var reach = b.Reachable(u);
        int before = list.Count;
        // Guard / block moves (FUN_008d64e0 head): only when the combat is not short (think +0x1b7 = settings +0xa3, the
        // combat length evaluation FUN_00b393a0 below 3) and while WE out-shoot the enemy (FUN_00bf9eb0 on the start value:
        // our FUN_00bf9d30 above the enemy's), and for an actor whose unit vf 0x58 (008ae200, CCombatCreature +0xd8) is false:
        // the flag the creature constructor 008ab890 takes as its 7th argument (`Unit.CopyFlag`: Phantom copies and the summons
        // of FUN_00c56750 / FUN_00c56820 but Howl's; the Guardian Angel caster, which the engine does not create).
        bool shortCombat = ShortCombat(b, side, start);
        // Think +0x1bc (settings +0xa8 = FUN_00a2f180): FUN_008d4330 and the shooter block FUN_008d4500 take only enemies
        // FUN_00b3e1c0 lets through (inside the town); think +0x1bd (settings +0xa9 = FUN_00a2fa20(actor, 1)): the actor guards a shooter.
        var targets = InsideTownOnly(b, side, start) ? enemies.Where(e => b.InsideTown(Battle.ExePos(e))).ToList() : enemies;
        bool guard = GuardsShooter(b, u, true);
        IEnumerable<bool> GuardAndBlock()
        {
            if (u.CopyFlag || !SideValue.OutShoots(start.My, start.Enemy)) yield break;
            if (diff.UseDefendShootersMoves) foreach (var c in DefendShooterMoves(b, u, side, reach, guard)) { list.Add(c); yield return false; }
            // The block pass needs the actor's unit vf 0x1a0 ≠ 0: 008ae680 → 008a1010 = CCombatCreature +0xb8, the shots left
            // (set from the record's Shots +0x4c by 008aaec0, spent by 008a0ab0 unless the army has an ammo cart).
            if (diff.UseBlockEnemyMoves && u.Shots != 0) foreach (var c in BlockEnemyMoves(b, u, side, reach, targets, diff)) { list.Add(c); yield return false; }
        }
        if (!shortCombat) foreach (var step in GuardAndBlock()) yield return step;
        // FUN_008d4330 (attack and approach passes): the think +0x1b6 skip of the enemy catapult.
        var strikeTargets = targets.Where(t => !SkipCatapult(t, catapultAttacking)).ToList();
        bool defensive = Defensive(b, side, start);
        foreach (var c in Attacks(b, u, side, la, strikeTargets, diff, tooWeak, defensive, guard, shortCombat)) { list.Add(c); yield return false; }
        foreach (var c in GoblinGuardMoves(b, u, side, reach)) { list.Add(c); yield return false; }
        // FUN_008d5b90: approach records only while the strategy is not defensive (think +0x1ac).
        if (list.Count == before && la.Moves.Count > 0 && !defensive)
            foreach (var c in ApproachMoves(b, u, side, la, strikeTargets, diff, shortCombat)) { list.Add(c); yield return false; }
        // FUN_008d68c0: a short combat that added nothing after the spells clears think +0x1b7 and runs FUN_008d64e0 again.
        if (shortCombat && list.Count == before) foreach (var step in GuardAndBlock()) yield return step;
    }

    /// <summary>
    /// Think +0x1bd = settings +0xa9 = FUN_00a2fa20(actor, 1): over the units of the actor's army (actor vf 0xc → army vf 0x60,
    /// FUN_00b3e620 → FUN_00b3e5c0 with FUN_00a6d4d0: not removed vf 0x5c, not hidden vf 0x4c, vf 0x70 set) adjacent to the actor
    /// (FUN_00b3e4e0 → FUN_00b3d4e0), the actor itself left out, with a creature interface (vf 0x6c: no war machine): one that
    /// shoots (vf 0x1e0) → true; with the flag and the actor's cell inside its army's rectangle (army vf 0xb0 = 004da340: the
    /// deployment columns — attacker exe x 2 .. d + 1, defender w − d − 2 .. w − 3, rows 1 .. h − 2, d = 2 + army +0x78; ours
    /// <see cref="BattleState.DeployColumns0"/> / <see cref="BattleState.DeployColumns1"/>, every row) a neighbour for which
    /// FUN_00a2fa20(neighbour, 0) holds → true. GAP-detail: with combat vf 0x64 (00af2230: the attacker army's vf 0xc4 list is not
    /// empty) d comes from FUN_0085a2a0 (not decoded); ours keeps the deployment columns.
    /// </summary>
    internal static bool GuardsShooter(Battle b, Unit u, bool deep)
    {
        var s = b.State;
        bool inRect = deep && (u.Side == 0 ? u.Pos.X <= s.DeployColumns0 - 1 : u.Pos.X >= s.Width - s.DeployColumns1);
        foreach (var n in s.Living)
        {
            if (n.Id == u.Id || n.Side != u.Side || n.IsObject || n.IsWarMachine || n.HasEffect(Fx.Invisible) || !Battle.AreAdjacent(u, n)) continue;
            if (b.CanShoot(n)) return true;
            if (inRect && GuardsShooter(b, n, false)) return true;
        }
        return false;
    }

    /// <summary>
    /// Think +0x1bc = settings +0xa8 = FUN_00a2f180: settings +0xa5 (FUN_00a30460: combat vf 0x58 ≠ 2 and the army is not the
    /// attacker, i.e. the siege defender), FUN_00af3cc0 false (always), army vf 0x12c = 004dade0 false (every creature of the army,
    /// vf 0x6c, inside the town: FUN_00b3e1c0 = FUN_00b3de90 on its vf 0x40 cell — the footprint's maximum corner,
    /// <see cref="Battle.ExePos"/> — <see cref="Battle.InsideTown(Cell)"/>), then (0x00a2f1bd..0x00a2f20a) when our half's
    /// [0] &gt; 0 (the towers' shot damage): oS = own.FUN_00bf9d30(enemy), eS = enemy.FUN_00bf9d30(own), oT / eT the same with
    /// FUN_00bfc4a0; true when (oT − oS) · eS ≤ (eT − eS) · oS (32-bit IMUL); otherwise FUN_00bf9eb0: we out-shoot the enemy.
    /// Set, the attack / approach scan FUN_008d4330 and the shooter block FUN_008d4500 skip enemies outside the town.
    /// </summary>
    internal static bool InsideTownOnly(Battle b, int side, CombatValue start) =>
        b.State.Siege is { } sg && sg.Town != "TOWN_NO_TYPE" && side == 1
        && b.State.Living.Where(u => u.Side == side && !u.IsObject && !u.IsWarMachine && !u.HasEffect(Fx.Invisible)).All(u => b.InsideTown(Battle.ExePos(u)))
        && (TowerShareHolds(start.My, start.Enemy) || SideValue.OutShoots(start.My, start.Enemy));

    static bool TowerShareHolds(SideValue o, SideValue e)
    {
        if ((int)o.Extra <= 0) return false;
        int oS = o.ShooterPowerWithExtras(e), eS = e.ShooterPowerWithExtras(o);
        int oT = o.DamageMeasure(e), eT = e.DamageMeasure(o);
        return unchecked((eT - eS) * oS >= (oT - oS) * eS);
    }

    /// <summary>
    /// The defensive strategy flag (think +0x1ac = settings +0x98, FUN_00a30460 → FUN_00a2fd40 with the think's nested
    /// flag +0x1c, 0 at the top level; logged "Ranged advantage: %d" / "Strategy: defensive"). With E / O the enemy / own
    /// halves of the start value: part = O.FUN_00bf9d30(E) / O.FUN_00bfc4a0(E), adv = O.FUN_00bf9d30(E) / E.FUN_00bf9d30(O)
    /// (100 when the enemy's is 0); defensive = (<see cref="AllRanged"/>(own army, enemy's 00bf9d30 = 0) or (part &gt;
    /// OurShootersMinRelativePower (RPGStats +0xbfc) and adv &gt; OurShootersMinRelativeAdvantage (+0xc00))) and not
    /// AllRanged(enemy army, our 00bf9d30 = 0). GAP-details: the player's defensive-combat-AI flag (player vf 0x1ec, set
    /// by CSetPlayerDefensiveCombatAI: defensive at once; no stock source of that command was found) is not modelled.
    /// </summary>
    public bool Defensive(Battle b, int side, CombatValue start)
    {
        var st = _stats ??= CombatAiStats.Load(b.Db);
        SideValue e = start.Enemy, o = start.My;
        int oShoot = o.ShooterPowerWithExtras(e), eShoot = e.ShooterPowerWithExtras(o);
        float part = (float)((double)oShoot / o.DamageMeasure(e));
        float adv = eShoot == 0 ? 100f : (float)((double)oShoot / eShoot);
        bool ranged = AllRanged(b, side, eShoot == 0) || part > (float)st.OurShootersMinRelativePower && adv > (float)st.OurShootersMinRelativeAdvantage;
        return ranged && !AllRanged(b, 1 - side, oShoot == 0);
    }

    /// <summary>
    /// FUN_00a2f710(army, flag): every stack of the army shoots (vf 0x1e0) or has a spell potential FUN_00bfa4f0 =
    /// FUN_00bfa360(10, 0) ≥ 1 (<see cref="Battle.AiSpellPotential"/>), or — with the flag — has Strike and Return and No
    /// Enemy Retaliation; true for an army without stacks. The army list is vf 0x6c = 004da670: the creature interfaces of the
    /// army's units (no war machine or hero) that pass FUN_00a6d490 (not vf 0x5c, vf 0x4c ≠ 1: hidden — ours: Invisible — left out).
    /// </summary>
    internal static bool AllRanged(Battle b, int side, bool flag) =>
        b.State.Living.Where(u => u.Side == side && !u.IsObject && !u.IsWarMachine && !u.HasEffect(Fx.Invisible))
            .All(u => flag && u.Has(Ab.StrikeAndReturn) && u.Has(Ab.NoEnemyRetaliation) || b.CanShoot(u) || b.AiSpellPotential(u, null) >= 1);

    /// <summary>
    /// The rune purchase gate on a rune candidate (FUN_008d30e0: a rune (FUN_00a345b0) is generated only when
    /// FUN_008d0960 accepts its cost FUN_00419ad0(caster, 0), i.e. without the Fine Rune roll). The in-combat resources
    /// (army vf 0x138 = army +0x84) are the hero's <see cref="HeroState.Resources"/> (debited at each cast); the player's
    /// purse (player vf 0xd8, debited after the battle) is those plus <see cref="HeroState.ResourcesSpent"/>.
    /// A battle without modelled resources (Resources null: duels, tests) pays nothing for runes and is not gated.
    /// GAP-detail: in the exe the rune is the creature's own non-aimed spell; ours is the hero's cast on a stack.
    /// </summary>
    bool RunePurchase(Battle b, HeroState h, H5.Core.Data.SpellDef def, int? target, int side, CombatValue start)
    {
        if (h.Resources is not { Length: 7 } have) return true;
        var cost = b.RuneCost(h, def, target, fineRune: false);
        var purse = new int[7];
        for (int i = 0; i < 7; i++) purse[i] = have[i] + h.ResourcesSpent[i];
        var money = RuneMoneyValues is { } mv && side < mv.Length ? mv[side] : null;
        return BuysRune(start.MyPower, start.EnemyPower, cost, purse, have, money, _stats!.MaxRuneMoneyEstimate);
    }

    /// <summary>
    /// FUN_008d0960(cost): r = own power / enemy power (FUN_00bf9b80 both ways on the start value, float division).
    /// Refused when wood (resp. ore) is paid and the in-combat resources after paying (FUN_009d0ad0) keep fewer than 15.
    /// Bought when every paid resource is above 49 in the player's purse; otherwise when
    /// scale · Σ cost[i] · money[i] &lt; MaxRuneMoneyEstimate (RPGStats +0xb8c), scale = 0.5 below r = 0.8 (00e1857c),
    /// 7.5r − 5.5 below 2, 6r − 4 below 4, else 20 (constants 00e0ab70, 00e531c4 / 00e531c0, 00e3a3a8 / 00e11c80, 00e531bc).
    /// <paramref name="money"/> null = the 0.0 default of FUN_004db230.
    /// </summary>
    public static bool BuysRune(int ownPower, int enemyPower, int[] cost, int[] purse, int[] inCombat, double[]? money, int maxRuneMoneyEstimate)
    {
        float r = (float)ownPower / (float)enemyPower;
        if (cost[0] > 0 && inCombat[0] - cost[0] < 15) return false;
        if (cost[1] > 0 && inCombat[1] - cost[1] < 15) return false;
        double value = 0;
        bool rich = true;
        for (int i = 0; i < 7; i++)
        {
            if (cost[i] <= 0) continue;
            rich = rich && purse[i] > 49;
            value = cost[i] * (money != null && i < money.Length ? money[i] : 0.0) + value;
        }
        if (rich) return true;
        double scale = !(0.8f <= r) ? 0.5 : !(2.0f <= r) ? r * 7.5 - 5.5 : !(4.0 <= r) ? r * 6.0 - 4.0 : 20.0;
        return scale * value < maxRuneMoneyEstimate;
    }

    /// <summary>
    /// Records of a Ballista or Catapult turn (FUN_008d6940's war-machine branch). Ballista: FUN_008d3950(1), "Shoot" at
    /// every target that is neither Blind (effect 0x13) nor asleep (0x150), and when that adds nothing FUN_008d3950(0) at
    /// every target; priority FUN_008d00d0(target, actor, 0). Catapult: FUN_008d5c00, one "Catapult shot" per building of
    /// FUN_00b3b6b0 (the catapult targets) with the record defaults (priority 2), so the combat value decides and equal
    /// values fall to the shuffle. Ours: one shot command (the engine fires every shot of the action at it). A tower (no
    /// creature interface; unit vf 0x84 the building interface): FUN_008d3950(0) only, "Shoot" at every target.
    /// </summary>
    void MachineRecords(Battle b, Unit u, int side, LegalActions la, List<Candidate> list, CombatValue start)
    {
        var s = b.State;
        bool catapultAttacking = CatapultAttacking(b, u, start);
        bool tower = Battle.IsSiegeTower(u);
        if (u.CreatureId == "WAR_MACHINE_BALLISTA" || tower)
        {
            bool shortShots = ShortCombat(b, side, start);
            foreach (bool skipHelpless in tower ? new[] { false } : new[] { true, false })
            {
                foreach (var t in la.Shoot)
                {
                    if (s.Unit(t) is not { } tu || SkipCatapult(tu, catapultAttacking) || ShotSkip(tu, shortShots)
                        || skipHelpless && (tu.HasEffect("SPELL_BLIND") || tu.HasEffect(Fx.Sleep))) continue;
                    list.Add(new Candidate
                    {
                        Command = new ShootCmd(u.Id, t) { Side = side }, Label = $"shoot->{t}",
                        Priority = TargetPriority(b, tu, u, false, 0, 0),
                    });
                }
                if (list.Count > 0) break;
            }
        }
        else if (u.CreatureId == "WAR_MACHINE_CATAPULT" && s.Siege != null)
        {
            foreach (var bld in b.CatapultTargets())
                if (bld.Blocked.Count > 0)
                    list.Add(new Candidate
                    {
                        Command = new UseAbilityCmd(u.Id, "CATAPULT_SHOT", null, bld.Blocked[0]) { Side = side },
                        Label = $"catapult@{bld.Blocked[0].X},{bld.Blocked[0].Y}",
                    });
        }
    }

    /// <summary>
    /// "Catapult attacking enabled" (FUN_00a2fbe0(actor's army, actor) on the start value; settings +0xa2 → think +0x1b6).
    /// Unset, the target loops of FUN_008d3950 / FUN_008d4330 skip an enemy whose war-machine record (unit vf 0x80) has type 2:
    /// the catapult. Set only in a town siege (combat vf 0x50) whose enemy army has a catapult (FUN_00a2fb30), when the actor is
    /// a creature that is not a shooter (vf 0x1e0) and has an attack pattern (FUN_004bcba0 → FUN_004bda50), or when the actor's
    /// army holds a gate (army vf 0x7c = FUN_004d9660) still standing (vf 0x5c) and both: the catapult's health (vf 0x1d4)
    /// ≤ 2.5 (00e57d48) × the actor's expected damage to it (FUN_00a5c870, roll mode 2, ranged = vf 0x1e0) and the enemy
    /// half's shooter power FUN_00bf9d30 over its damage FUN_00bfc4a0 ≤ 0.2 (00e12ff8; x87, NaN passes).
    /// </summary>
    internal static bool CatapultAttacking(Battle b, Unit u, CombatValue start)
    {
        var s = b.State;
        if (s.Siege is not { } sg || sg.Town == "TOWN_NO_TYPE") return false;
        var cat = s.Living.FirstOrDefault(x => x.Side != u.Side && x.CreatureId == "WAR_MACHINE_CATAPULT");
        if (cat == null) return false;
        bool shoots = b.CanShoot(u);
        if (u.Kind == UnitKind.Creature && !u.IsWarMachine && !shoots && b.Db.Creature(u.CreatureId)?.Pattern != null) return true;
        if (u.Side != 1 || !sg.Buildings.Any(x => x.Type == "GATE" && !x.Destroyed)) return false;
        int d = b.ComputeDamage(u, cat, new Battle.Hit { Kind = shoots ? AttackKind.Ranged : AttackKind.Melee, FixedRoll = -1 }, ranged: shoots);
        float x = d * 2.5f;
        if (!(cat.TopHealth <= x)) return false;
        double shooter = start.Enemy.ShooterPowerWithExtras(start.My), dmg = start.Enemy.DamageMeasure(start.My);
        double r = shooter / dmg;
        return double.IsNaN(r) || r <= 0.2f;
    }

    /// <summary>The think +0x1b6 target skip: an enemy catapult while catapult attacking is not enabled.</summary>
    /// <summary>
    /// FUN_008d3950's think +0x1b7 gate (0x008d39c7): while the combat is short (<see cref="ShortCombat"/>) a target for
    /// which FUN_008d0440 holds — a war machine or a copy-flagged stack (<see cref="ShortCombatSkip"/>) — gets no shot
    /// record; unlike FUN_008d4330's skip there is no adjacency or shooter exemption.
    /// </summary>
    internal static bool ShotSkip(Unit t, bool shortCombat) => shortCombat && (t.IsWarMachine || t.CopyFlag);

    static bool SkipCatapult(Unit t, bool catapultAttacking) => !catapultAttacking && t.CreatureId == "WAR_MACHINE_CATAPULT";

    static IReadOnlyList<Unit> Hit(BattleState s, int target) => s.Unit(target) is { } t ? new[] { t } : Array.Empty<Unit>();

    // Creature abilities are spells in the exe (spell flag record +0xb4 set).
    Candidate Spell(Battle b, BattleCommand cmd, string id, IReadOnlyList<Unit> hit, string label) => new()
    {
        Command = cmd, IsSpell = true, CompareType = SpellCompareType(id), Label = label, Priority = SpellPriority(b, hit),
    };

    /// <summary>FUN_008d08f0: start at 2, take the minimum of FUN_008d00d0(target, caster, 0) over the affected stacks.</summary>
    int SpellPriority(Battle b, IReadOnlyList<Unit> hit)
    {
        int p = 2;
        foreach (var t in hit) p = Math.Min(p, TargetPriority(b, t, null, false, 0, 0));
        return p;
    }

    /// <summary>
    /// FUN_008d00d0(target, attacker, flag) with the candidate's Turns / MovePrice. War machines: flag 0 → 1; flag 1 → 2
    /// unless the machine's HP ≤ 2 × the attacker's expected damage, then Ballista 0, other machines 1 (Ammo Cart 2 when
    /// FUN_00a2f8f0 holds: not ported). A creature target: 1 when the candidate needs Turns &gt; 0 and MovePrice &gt; 0 and
    /// round(initiative·speed) of the attacker &lt; round(initiative·speed·2/3) of the target, else 0. GAP-detail: the
    /// creature vf 0x58 rule (→ 1 unless SPELL_PHANTOM) is not applied; expected damage is our mean damage × count.
    /// </summary>
    int TargetPriority(Battle b, Unit t, Unit? attacker, bool flag, int turns, int movePrice)
    {
        if (t.IsWarMachine)
        {
            if (!flag || attacker == null) return 1;
            var (min, max) = b.DamageRangeOf(attacker);
            double dmg = attacker.Count * (min + max) * 0.5;
            if (t.TotalHealth > dmg * 2) return 2;
            return t.CreatureId == "WAR_MACHINE_BALLISTA" ? 0 : 1;
        }
        if (t.IsObject) return 2;
        if (attacker != null && movePrice > 0 && turns > 0)
        {
            // 008d00d0: trunc(chop(initiative (vf 0x1bc) · speed (vf 0x48))) against trunc(chop(chop(…) · 0.6666667f (00e531a0)))
            // — plain FISTPs under the chop control word.
            int mine = (int)H5.Core.Numerics.X87.Mul((float)b.InitiativeOf(attacker), b.SpeedOf(attacker));
            int theirs = (int)H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Mul((float)b.InitiativeOf(t), b.SpeedOf(t)), 0.6666667f);
            return mine < theirs ? 1 : 0;
        }
        return 0;
    }

    /// <summary>
    /// Centres for a cell-targeted spell (FUN_008d61b0). With CenterAreaSpellsOnCreatureOnly (except Frost Ring), or a
    /// spell without a centre search, the single-target generator FUN_008d3380 is used: every enemy creature's cell.
    /// Otherwise FUN_008d12a0: every cell of the field is tried as the centre; the stacks it would hit are split into
    /// own and enemy sets, a centre hitting no enemy is dropped, and only centres not dominated by another one survive
    /// (dominated: hits a subset of its enemies and a superset of its own stacks, FUN_008d6ce0; equal sets keep the first).
    /// </summary>
    internal static List<(Cell, IReadOnlyList<Unit>)> SpellCells(Battle b, string id, int side, List<Unit> enemies, CombatDifficulty diff)
    {
        var s = b.State;
        var result = new List<(Cell, IReadOnlyList<Unit>)>();
        if (!AreaSpell(id) || diff.CenterAreaSpellsOnCreatureOnly && id != "SPELL_FROST_RING")
        {
            foreach (var e in enemies.Where(e => !e.IsWarMachine).OrderBy(e => e.Pos.Y).ThenBy(e => e.Pos.X))
                if (result.All(r => r.Item1 != e.Pos)) result.Add((e.Pos, new[] { e }));
            return result;
        }
        var best = new List<(Cell C, HashSet<int> E, HashSet<int> F, List<Unit> Hit)>();
        for (int x = 0; x < s.Width; x++)
        for (int y = 0; y < s.Height; y++)
        {
            var c = new Cell(x, y);
            var area = Battle.AreaCells(id, c);
            var hit = s.Living.Where(u => !u.IsObject && u.CellsAt(u.Pos).Any(area.Contains)).ToList();
            var en = hit.Where(u => b.Controller(u) != side).Select(u => u.Id).ToHashSet();
            var fr = hit.Where(u => b.Controller(u) == side).Select(u => u.Id).ToHashSet();
            if (en.Count == 0) continue;
            bool dominated = false;
            for (int i = 0; i < best.Count; i++)
            {
                if (en.IsSubsetOf(best[i].E) && best[i].F.IsSubsetOf(fr)) { dominated = true; break; }
                if (best[i].E.IsSubsetOf(en) && fr.IsSubsetOf(best[i].F)) best.RemoveAt(i--);
            }
            if (!dominated) best.Add((c, en, fr, hit));
        }
        foreach (var r in best) result.Add((r.C, r.Hit));
        return result;
    }

    /// <summary>
    /// Anchor cells from which a stack of size <paramref name="size"/> stands next to <paramref name="t"/>, in the order of
    /// FUN_00b3d010: right column, top row (right to left), left column, bottom row (left to right).
    /// </summary>
    public static List<Cell> Ring(Unit t, int size)
    {
        int px = t.Pos.X, py = t.Pos.Y, ts = t.Size;
        var r = new List<Cell>();
        for (int dy = 1 - size; dy <= ts - 1; dy++) r.Add(new Cell(px + ts, py + dy));
        for (int dx = ts; dx >= -size; dx--) r.Add(new Cell(px + dx, py + ts));
        for (int dy = ts - 1; dy >= 1 - size; dy--) r.Add(new Cell(px - size, py + dy));
        for (int dx = -size; dx <= ts; dx++) r.Add(new Cell(px + dx, py - size));
        return r;
    }

    const int Unreachable = 0xffffff;

    /// <summary>Ring cells sorted by path cost (FUN_008d6dd0: stable merge sort on the path map; unreachable last).</summary>
    static List<(Cell Cell, int Cost)> SortedRing(Unit t, Unit u, Func<Cell, int> cost) =>
        Ring(t, u.Size).Select(c => (c, cost(c))).OrderBy(p => p.Item2).ToList();

    /// <summary>
    /// Attack records (FUN_008d64e0 → FUN_008d4330(map think +0xcc, think +0x1bc, 1) → FUN_008d3c40 per enemy, "Attack"). The map
    /// +0xcc is FUN_008d0720(map, 1, 1, 0): every stack blocks (own and enemy), no budget (<see cref="Battle.AiPathMap"/>). Per enemy
    /// stack that FUN_00a6af50 lets through (its visibility vf 0x4c: 1 = hidden is skipped; ours: the Invisible effect), the ring
    /// cells (FUN_00b3f2f0) in map cost order (FUN_008d6dd0); per cell FUN_00c540c0 with the target plans the move twice in
    /// mode 2 (kinds 3 and 1, both must succeed), then in mode 1 (a flyer whose plan fails tries again on map think +0xe4 =
    /// FUN_008d0720(map, 1, 1, 1)). The mode-1 plan within this turn (Turns 0) is the strike from that cell; a plan with Turns ≥ 1
    /// is a move without target to the plan's stop cell (FUN_00c540c0: Turns &gt; 0 in mode 1 → command without target), so every
    /// ring cell the map reaches gives a record, and the comparator FUN_008d0030 (fewer Turns first) prefers any strike now over
    /// moving toward a later one. Record: Turns = the mode-1 count, MovePrice = the map cost of the ring cell (FUN_00b5eb90),
    /// Priority FUN_008d00d0(target, actor, 1), compare type 1 when the target's vf 0x8c ≠ 0 — 00c98940 (returns 0) on the creature
    /// (00e4fba4), hero (00e8499c) and war machine (00e70594) unit vtables, so it stays 0. Under the defensive strategy (think
    /// +0x1ac) a record with Turns &gt; 0 of a stack its owner controls (actor vf 0xc == vf 0x18) is dropped when the stack has Strike
    /// and Return and No Enemy Retaliation (FUN_00a2f130) and the record is not "Move-no-attack", or when think +0x1bd is set.
    /// With Strike and Return and not too weak (think +0x1b4) a second pass over the ring makes the "Move-no-attack" records
    /// (FUN_008d3c40 arg 4 = 1). ConsiderOnlyShortestPathToEnemy (row +0xb) or think level 2 ends a pass at its first record.
    /// Think +0x1bd (<see cref="GuardsShooter"/>) and the think +0x1bc enemy filter (<see cref="InsideTownOnly"/>, applied by the
    /// caller) are ported. GAP-details: a "Move-no-attack" record with Turns 0 (a strike without the return) has no command here and
    /// is left out (the war-machine record +0x1c == 2 skip, think +0x1b6, is applied by the caller: <see cref="CatapultAttacking"/>); the
    /// adjacency / think +0x1b7 /
    /// FUN_008d0440 skip are not applied. The moat stop (map +0x10 = 2 when think +0x1c8 is clear) and the siege attacker's second
    /// pass are ported (<see cref="IgnoresMoat"/>, <see cref="Battle.AiMoatFlag"/>).
    /// </summary>
    IEnumerable<Candidate> Attacks(Battle b, Unit u, int side, LegalActions la, List<Unit> enemies, CombatDifficulty diff, bool tooWeak, bool defensive, bool guard = false, bool shortCombat = false)
    {
        // Think +0x1c8 (IgnoresMoat): set, map +0xcc does not stop at the moat, and a walker of the siege attacker (combat
        // vf 0x50, army vf 0xac) gets a second FUN_008d4330 pass on FUN_00c52e20(0, 1, 1, 0) (every stack blocks, moat stop).
        bool ignore = IgnoresMoat(b, u);
        foreach (var c in AttackPass(b, u, side, la, enemies, diff, tooWeak, defensive, guard, b.AiPathMap(u, true, true, false, !ignore), !ignore, shortCombat))
            yield return c;
        if (ignore && !u.Flying && b.State.Siege is { } sg && sg.Town != "TOWN_NO_TYPE" && u.Side == 0)
            foreach (var c in AttackPass(b, u, side, la, enemies, diff, tooWeak, defensive, guard, b.AiPathMap(u, true, true, false, true), true, shortCombat))
                yield return c;
    }

    IEnumerable<Candidate> AttackPass(Battle b, Unit u, int side, LegalActions la, List<Unit> enemies, CombatDifficulty diff, bool tooWeak, bool defensive, bool guard,
        (Dictionary<Cell, int> Dist, Dictionary<Cell, Cell> Prev) map, bool moatStop, bool shortCombat = false)
    {
        (Dictionary<Cell, int>, Dictionary<Cell, Cell>)? mapE4 = null;
        int Cost(Cell c) => map.Dist.TryGetValue(c, out var v) ? v : Unreachable;
        bool strikeAndReturn = u.Has(Ab.StrikeAndReturn);
        bool harpy = strikeAndReturn && u.Has(Ab.NoEnemyRetaliation);       // FUN_00a2f130
        bool owned = b.Controller(u) == u.Side;
        foreach (var t in enemies)
        {
            if (t.HasEffect(Fx.Invisible)) continue;                            // FUN_00a6af50
            if (ShortCombatSkip(b, u, t, shortCombat, attackPass: true)) continue;
            for (int pass = 0; pass < (strikeAndReturn && !tooWeak ? 2 : 1); pass++)
            {
                bool moveNoAttack = pass == 1;
                foreach (var (cell, cost) in SortedRing(t, u, Cost))
                {
                    if (PlanMove(b, u, cell, 2, map, true) == null) continue;
                    var plan = PlanMove(b, u, cell, 1, map, true);
                    if (plan == null && u.Flying) plan = PlanMove(b, u, cell, 1, mapE4 ??= b.AiPathMap(u, true, true, true, moatStop), true);
                    if (plan is not { } p) continue;
                    BattleCommand cmd;
                    if (p.Turns == 0)
                    {
                        // The strike from the ring cell; our engine's legality decides (a cell it refuses gives no record).
                        if (moveNoAttack || !la.Melee.TryGetValue(t.Id, out var cells) || !cells.Contains(cell)) continue;
                        cmd = new AttackCmd(u.Id, t.Id, cell == u.Pos ? null : cell) { Side = side };
                    }
                    else
                    {
                        if (p.Stop == u.Pos) continue;
                        if (defensive && owned && (harpy && !moveNoAttack || guard)) continue;
                        cmd = new MoveCmd(u.Id, p.Stop) { Side = side };
                    }
                    yield return new Candidate
                    {
                        Command = cmd, Turns = p.Turns, MovePrice = cost, Priority = TargetPriority(b, t, u, true, p.Turns, cost),
                        Label = (moveNoAttack ? "move-no-attack->" : "attack->") + $"{t.Id} via {cell.X},{cell.Y}",
                    };
                    if (diff.ConsiderOnlyShortestPathToEnemy) break;
                }
            }
        }
    }

    /// <summary>
    /// The goblin pass at the end of FUN_008d64e0 (FUN_008d4b30, records named "Defend shooter"): for every other stack of the
    /// own army (think +8 vf 0x6c) for which FUN_008d03a0(stack, actor) holds — both have a creature interface (vf 0x6c), the
    /// stack's family FUN_004babf0 is 0x75 CREATURE_GOBLIN and the actor has ABILITY_SACRIFICE_GOBLIN (0x72),
    /// ABILITY_SWALLOW_GOBLIN (0x79) or ABILITY_GOBLIN_THROWER (0x7a) — FUN_008d4070 on map think +0xcc, the helper of the
    /// shooter guard (<see cref="DefendShooterMoves"/>): a move to each ring cell around it, Turns 1. Not gated by the shooting
    /// test or think +0x1b7. GAP-detail: FUN_008d4070 is ported as the shooter guard is (cells reachable this turn).
    /// </summary>
    IEnumerable<Candidate> GoblinGuardMoves(Battle b, Unit u, int side, Dictionary<Cell, int> reach)
    {
        if (u.IsWarMachine || !(u.Has(Ab.SacrificeGoblin) || u.Has(Ab.SwallowGoblin) || u.Has(Ab.GoblinThrower))) yield break;
        int Cost(Cell c) => reach.TryGetValue(c, out var v) ? v : Unreachable;
        foreach (var g in b.State.Living.Where(g => g.Id != u.Id && !g.IsObject && !g.IsWarMachine && g.Side == side && b.AiGoblinFamily(g)))
            foreach (var (cell, cost) in SortedRing(g, u, Cost))
            {
                if (cost == Unreachable) continue;
                yield return new Candidate
                {
                    Command = new MoveCmd(u.Id, cell) { Side = side }, Turns = 1, MovePrice = cost, Label = $"defend goblin {g.Id}",
                };
            }
    }

    /// <summary>
    /// Block enemy (FUN_008d4500): for every enemy that can shoot, FUN_008d3c40 without the attack — moves to the ring
    /// cells around it reachable this turn (Turns 0), first only with ConsiderOnlyShortestPathToEnemy.
    /// GAP-detail: the gate on the enemy side's vf 0x1a0 and the FUN_00b3e1c0 filter (settings +0xa8) are not applied.
    /// </summary>
    IEnumerable<Candidate> BlockEnemyMoves(Battle b, Unit u, int side, Dictionary<Cell, int> reach, List<Unit> enemies, CombatDifficulty diff)
    {
        int Cost(Cell c) => reach.TryGetValue(c, out var v) ? v : Unreachable;
        foreach (var e in enemies.Where(e => b.CanShoot(e)))
            foreach (var (cell, cost) in SortedRing(e, u, Cost))
            {
                if (cost == Unreachable) continue;
                yield return new Candidate
                {
                    Command = new MoveCmd(u.Id, cell) { Side = side }, MovePrice = cost,
                    Priority = TargetPriority(b, e, u, true, 0, cost), Label = $"block shooter {e.Id}",
                };
                if (diff.ConsiderOnlyShortestPathToEnemy) break;
            }
    }

    /// <summary>
    /// Defend shooter (FUN_008d58c0 → FUN_008d4070): for every other friendly stack that can shoot and lacks
    /// NO_MELEE_PENALTY, a move to each ring cell around it reachable this turn; Turns = 0 + 1, Priority 2 (default),
    /// MovePrice = path cost. With think +0x1bd and no Blood Rage (FUN_008a16b0) one more record: the actor defends (CDefendCreatureCmd), Turns 1.
    /// </summary>
    IEnumerable<Candidate> DefendShooterMoves(Battle b, Unit u, int side, Dictionary<Cell, int> reach, bool guard = false)
    {
        int Cost(Cell c) => reach.TryGetValue(c, out var v) ? v : Unreachable;
        foreach (var f in b.State.Living.Where(f => f.Id != u.Id && !f.IsObject && b.Controller(f) == side && b.CanShoot(f) && !f.Has(Ab.NoMeleePenalty)))
            foreach (var (cell, cost) in SortedRing(f, u, Cost))
            {
                if (cost == Unreachable) continue;
                yield return new Candidate
                {
                    Command = new MoveCmd(u.Id, cell) { Side = side }, Turns = 1, MovePrice = cost, Label = $"guard shooter {f.Id}",
                };
            }
        // FUN_008d58c0's tail: with think +0x1bd and no Blood Rage (FUN_008a16b0) one more "Defend shooter" record whose two
        // commands are CDefendCreatureCmd (vtable 00e17db8) for the actor, Turns 1.
        if (guard && !b.AiBloodRage(u))
            yield return new Candidate { Command = new DefendCmd(u.Id) { Side = side }, Turns = 1, Label = "defend shooter (stay)" };
    }
}
