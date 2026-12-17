using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;
using H5.Core.Numerics;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Engine;

// Army power of H5_Game.exe (diplomacy, stack splitting, AI values): stack value 004e9b90, army sum 004eaaa0,
// hero / army ratio 004eabb0. Every float step is chopped to 24 bits (the game's x87 control word, X87.cs).
public sealed partial class Adventure
{
    /// <summary>
    /// Stack value (exe FUN_004e9b90; ECX = stack, EDX = hero or 0, arg = week = hero vf 0x22c). No creature record → 1
    /// (not × count). Otherwise, with ftol = truncation and every FMUL / FADD chopped:
    /// v = ftol(max(Power, 1) · 100.0);
    /// v = ftol(v + chop(hit points (004bc470, hero) − record +0x64) · CreatureOverHealthCoef (AI +0x250));
    /// v = ftol(v + chop(min + max damage (004bbfb0 / 004bc020, hero) − record +0x50 − +0x54) · CreatureOverDamageCoef (+0x254));
    /// v = ftol(v + (attack + defence (004bb170 / 004bb2a0, no hero) − record +0x44 − +0x48) · CreatureOverAttributesCoef (+0x258));
    /// v = ftol(v + artifact armor crushing · CreatureMAECoef_DefenceCrush (+0x25c)), magic protection · _SpellReduce (+0x260),
    /// speed · _Movement (+0x264) (summary bytes 8 / 9 / 0xc of 00c0a2c0, the layout of 00c0a560);
    /// v = ftol(v · (1 + luck · (luck ≥ 0 ? CreatureGoodLuckCoef +0x26c : CreatureBadLuckCoef +0x270))), luck = 004bb3c0;
    /// v = ftol(v · (1 + morale · (morale ≥ 0 ? CreatureGoodMoraleCoef +0x274 : CreatureBadMoraleCoef +0x278))), morale =
    /// 004bb3f0 − 1 when the hero's vf 0x54 object has vf 0x34(4) (TB_TAVERN) &gt; 0;
    /// v = ftol(v · (1 + (initiative (004bc190, hero) − record +0x5c) · CreatureOverInitiativeCoef (+0x268)));
    /// result = count (stack +0x20) · v (64-bit __allmul).
    /// GAP-details: the ×140 / 100 shooter step (creature +0x4c &gt; 0 and hero vf 0x324 = CHero +0x264 &gt; 0) is not
    /// applied — the only writers of +0x264 found are the constructors (00b58950 / 00b58dc0, zero); the stack's own
    /// luck base (army stack +0x24) is taken as 0; the morale base (+0x28) is <see cref="StackMoraleBase"/>;
    /// hero vf 0x54 (+0x17c) is the town the hero stands in, visitor or garrison hero (0086d750 tests both town slots
    /// against it; the new-day handler 00b50470 refills the mana when it has a mage guild).
    /// </summary>
    public long StackPower(Stack s, HeroState? hero, AI.AdventureAiStats? st = null) => StackPower(new PowerContext(this, hero, st), s);

    /// <summary>Army sum (exe FUN_004eaaa0): Σ <see cref="StackPower"/> over the live stacks (64-bit ADD / ADC).</summary>
    public long ArmyPowerSum(IEnumerable<Stack?> army, HeroState? hero, AI.AdventureAiStats? st = null)
    {
        var ctx = new PowerContext(this, hero, st);
        long sum = 0;
        foreach (var s in army) if (s is { Count: > 0 }) sum += StackPower(ctx, s);
        return sum;
    }

    /// <summary>
    /// Hero / army strength ratio (exe FUN_004eabb0, ECX = hero, EDX = the other army): FILD qword Σ(hero's army, with the
    /// hero) / FILD qword Σ(other army, no hero, the hero's week), FDIVR chopped; the caller stores it as a float.
    /// </summary>
    public float ArmyPowerRatio(HeroState hero, IEnumerable<Stack?> other)
    {
        long a = ArmyPowerSum(hero.Army.Live(), hero), b = ArmyPowerSum(other, null);
        return b == 0 ? (float)((double)a / b) : X87.Div(a, b);
    }

    /// <summary>
    /// Hero / one creature ratio (exe FUN_004eab10, ECX = hero, EDX = creature id): FILD qword Σ(hero's army, with the
    /// hero, the hero's week vf 0x22c) stored as a double; no creature record (0089fbf0) → FDIVR by FILD 1; else by
    /// ftol(max(Power (record +0x84), 1.0f) · 100.0) (00d11a60), chopped. Only use: the hero trace 008e28c0 (creature 1).
    /// </summary>
    public float ArmyPowerPerCreature(HeroState hero, string creature)
    {
        long a = ArmyPowerSum(hero.Army.Live(), hero);
        if (!Core.Creatures.TryGetValue(creature, out var c)) return X87.Div(a, 1);
        return X87.Div(a, Ftol(X87.Mul(Math.Max((double)c.Power, 1.0), 100.0)));
    }

    /// <summary>The floats 00f78f2c[0..2] of 00c030e0: 0, 1100, 1600.</summary>
    static readonly float[] HeroTraceThresholds = { 0f, 1100f, 1600f };

    /// <summary>
    /// 00c030e0: the highest i of 2, 1, 0 with 00f78f2c[i] &lt; r (float compare), none (r ≤ 0 or NaN) → −1.
    /// </summary>
    public static int HeroTraceLevel(float r)
    {
        for (int i = 2; i >= 0; i--) if (HeroTraceThresholds[i] < r) return i;
        return -1;
    }

    /// <summary>
    /// The hero's trace (path effect) level (exe FUN_008e28c0, reached through the this-adjusting thunk 008e5510; the hero
    /// is this − 0x1ac's interface +0x14 vf 0x14): nothing when this − 0x58 vf 0x104 is 2 (read as the hero's movement
    /// type, not verified) or without a trace set (the hero shared 004a6740 +0x1e0 → SAdvMapHeroTraceSet, 00a150c0) with a
    /// non-empty traces list (+0x44, 8-byte items); otherwise <see cref="HeroTraceLevel"/> of
    /// <see cref="ArmyPowerPerCreature"/>(hero, creature 1 = CREATURE_PEASANT) — the army in peasants: &gt; 1600 → 2,
    /// &gt; 1100 → 1, &gt; 0 → 0 — and the traces item min(level, count − 1) (00a16340 → SAdvMapHeroTrace) is shown.
    /// GAP: the render side (the trace's Objects effects and Decals, ObjectsDensity) is not drawn, and when the exe calls
    /// 008e28c0 is not traced. Returns the level (−1 = none) before the clamp to the list.
    /// </summary>
    public int HeroTrace(HeroState hero) => HeroTraceLevel(ArmyPowerPerCreature(hero, "CREATURE_PEASANT"));

    /// <summary>The army power of the exe (<see cref="ArmyPowerSum"/>, 004eaaa0) as a double for comparisons.</summary>
    public double ArmyPower(IEnumerable<Stack> army, HeroState? hero) => ArmyPowerSum(army, hero);

    sealed class PowerContext
    {
        public readonly Adventure G;
        public readonly HeroState? Hero;
        public readonly AI.AdventureAiStats St;
        BattleState? _with, _without;
        public PowerContext(Adventure g, HeroState? hero, AI.AdventureAiStats? st)
        {
            G = g; Hero = hero; St = st ?? g.AiStats;
        }
        BattleState WithoutCtx => _without ??= BattleSetup.GetterContext(G.Core, null, G.S.MoonWeek);
        BattleState WithCtx => _with ??= Hero == null ? WithoutCtx : BattleSetup.GetterContext(G.Core, G.ToInstance(Hero), G.S.MoonWeek);
        public Unit With(Stack s) => BattleSetup.GetterStack(G.Core, WithCtx, s.Creature, s.Artifact);
        public Unit Without(Stack s) => Hero == null ? With(s) : BattleSetup.GetterStack(G.Core, WithoutCtx, s.Creature, s.Artifact);
    }

    static long Ftol(float x) => (long)x;

    /// <summary>
    /// The parameter values of a stack's info record (004bd5d0 with the stack and its hero, as 0078e700 builds it for an
    /// army stack): the stat getters with the hero and the week — attack 004bb170, defence 004bb2a0, damage 004bbfb0 /
    /// 004bc020, hit points 004bc470, initiative chop(004bc190 + 0.5f) — read through the getter context the army value
    /// 004e9b90 uses (<see cref="BattleSetup.GetterContext"/> / <see cref="BattleSetup.GetterStack"/>: week, creature
    /// artifact, specialisation, perks, artifacts, sets, next-battle bonuses); the getters' hero attack / defence terms
    /// (hero vf 0x10 / 0x14, which the battle adds per strike) are added here. The getters clamp attack and defence at 0
    /// after every term; the context clamps before the hero's own attack / defence is added (differs only for a
    /// next-battle penalty larger than the creature's value).
    /// Speed (+0x64) = 004bc0b0(hero): the record's speed (+0x58) plus the creature artifact's byte; with a hero + 2 for
    /// March of the Machines (vf 0x174(0x7d) &gt; 0) on a mechanical creature (00b61ba0), + 1 for Fast and Furious (0x8d),
    /// + the worn Boots of Swiftness (0x39) − the worn Whispering Rings (0x41) (00ca6680 counts), + the next-battle
    /// bonus (vf 0x330 → +0x18), and only then — only with a hero — not below 0. The record's shots (+0x6c) and mana
    /// (+0x78) are the creature's own (00b62230), +0x70 / +0x74 are morale and luck (<see cref="StackInfoMoraleLuck"/>).
    /// </summary>
    public (int Attack, int Defence, int MinDamage, int MaxDamage, int Health, int Initiative, int Speed) StackInfoValues(Stack s, HeroState? hero)
    {
        var ctx = BattleSetup.GetterContext(Core, hero == null ? null : ToInstance(hero), S.MoonWeek);
        var u = BattleSetup.GetterStack(Core, ctx, s.Creature, s.Artifact);
        var h = ctx.Heroes[0];
        int speed = (Core.Creatures.TryGetValue(s.Creature, out var c) ? c.Speed : u.BaseSpeed) + (s.Artifact?.Bonus(MicroEffect.Speed) ?? 0);
        if (h.Present)
        {
            if (h.HasPerk(Sk.MarchOfGolems) && u.Has(Ab.Mechanical)) speed += 2;
            if (h.HasPerk(Sk.AuraOfSwiftness)) speed += 1;
            speed += h.BattleBonus[6] + h.Artifacts.Count(a => a == "ARTIFACT_BOOTS_OF_SWIFTNESS") - h.Artifacts.Count(a => a == "ARTIFACT_WISPERING_RING");
            if (speed < 0) speed = 0;
        }
        return (Math.Max(0, u.BaseAttack + (h.Present ? h.Attack : 0)), Math.Max(0, u.BaseDefence + (h.Present ? h.Defence : 0)),
            u.BaseMinDamage, u.BaseMaxDamage, u.BaseHealth, (int)((float)u.BaseInitiative + 0.5f), speed);
    }

    // Per-unit values without a hero and without a creature artifact depend only on the creature and the week.
    readonly Dictionary<(string, int), long> _bareStackPower = new();
    string? _bareStackPowerWeek;
    AI.AdventureAiStats? _bareStackPowerStats;

    static long StackPower(PowerContext ctx, Stack s)
    {
        var g = ctx.G;
        if (!g.Core.Creatures.TryGetValue(s.Creature, out var c)) return 1;
        int mb = g.StackMoraleBase(s, c, ctx.Hero);
        if (ctx.Hero == null && MicroArtifact.IsEmpty(s.Artifact))
        {
            if (g._bareStackPowerWeek != g.S.MoonWeek || !SameCoefs(g._bareStackPowerStats, ctx.St))
            {
                g._bareStackPower.Clear();
                g._bareStackPowerWeek = g.S.MoonWeek;
                g._bareStackPowerStats = ctx.St;
            }
            if (!g._bareStackPower.TryGetValue((s.Creature, mb), out long unit))
                g._bareStackPower[(s.Creature, mb)] = unit = UnitPower(ctx, new Stack(s.Creature, 1), c, mb);
            return (long)s.Count * unit;
        }
        if (ctx.Hero is { } h && MicroArtifact.IsEmpty(s.Artifact))
        {
            long fp = HeroFingerprint(g, h, ctx.St);
            if (!g._heroStackPower.TryGetValue((h, s.Creature, mb), out var e) || e.Fp != fp)
                g._heroStackPower[(h, s.Creature, mb)] = e = (fp, UnitPower(ctx, new Stack(s.Creature, 1), c, mb));
            return (long)s.Count * e.Unit;
        }
        return (long)s.Count * UnitPower(ctx, s, c, mb);
    }

    // Per-unit values with a hero (no creature artifact), valid while every hero input of the getters is unchanged.
    readonly Dictionary<(HeroState, string, int), (long Fp, long Unit)> _heroStackPower = new(new HeroKeyComparer());

    sealed class HeroKeyComparer : IEqualityComparer<(HeroState, string, int)>
    {
        public bool Equals((HeroState, string, int) a, (HeroState, string, int) b) => ReferenceEquals(a.Item1, b.Item1) && a.Item2 == b.Item2 && a.Item3 == b.Item3;
        public int GetHashCode((HeroState, string, int) k) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(k.Item1), k.Item2, k.Item3);
    }

    /// <summary>Everything of the hero the getter context reads (ToInstance → MakeHero → AddCreature) and the tavern test.</summary>
    static long HeroFingerprint(Adventure g, HeroState h, AI.AdventureAiStats st)
    {
        var hc = new HashCode();
        hc.Add(g.S.MoonWeek); hc.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(st));
        hc.Add(h.DefId); hc.Add(h.Level); hc.Add(h.InTown);
        hc.Add(h.InTown != -1 && g.S.Town(h.InTown) is { } t ? t.Level("TB_TAVERN") : 0);
        hc.Add(h.NextBattleAttack); hc.Add(h.NextBattleDefence); hc.Add(h.NextBattleHitPoints);
        hc.Add(h.NextBattleInitiative); hc.Add(h.NextBattleSpeed);
        hc.Add(h.Attack); hc.Add(h.Defence); hc.Add(h.SpellPower); hc.Add(h.Knowledge);
        foreach (var a in h.Artifacts) hc.Add(a);
        hc.Add(h.Artifacts.Count);
        foreach (var p in h.Perks) hc.Add(p);
        hc.Add(h.Perks.Count);
        foreach (var sk in h.Skills) { hc.Add(sk.SkillId); hc.Add(sk.Mastery); }
        return ((long)hc.ToHashCode() << 32) ^ (uint)(h.Artifacts.Count * 31 + h.Perks.Count * 7 + h.Skills.Count);
    }

    static bool SameCoefs(AI.AdventureAiStats? a, AI.AdventureAiStats b) => a != null && (ReferenceEquals(a, b) ||
        a.CreatureOverHealthCoef == b.CreatureOverHealthCoef && a.CreatureOverDamageCoef == b.CreatureOverDamageCoef
        && a.CreatureOverAttributesCoef == b.CreatureOverAttributesCoef && a.CreatureMaeDefenceCrush == b.CreatureMaeDefenceCrush
        && a.CreatureMaeSpellReduce == b.CreatureMaeSpellReduce && a.CreatureMaeMovement == b.CreatureMaeMovement
        && a.CreatureOverInitiativeCoef == b.CreatureOverInitiativeCoef && a.CreatureGoodLuckCoef == b.CreatureGoodLuckCoef
        && a.CreatureBadLuckCoef == b.CreatureBadLuckCoef && a.CreatureGoodMoraleCoef == b.CreatureGoodMoraleCoef
        && a.CreatureBadMoraleCoef == b.CreatureBadMoraleCoef);

    /// <summary>004e9b90 before the final × count.</summary>
    static long UnitPower(PowerContext ctx, Stack s, CreatureDef c, int moraleBase)
    {
        var g = ctx.G;
        var st = ctx.St;
        var hero = ctx.Hero;
        string week = g.S.MoonWeek;
        int M(MicroEffect e) => s.Artifact?.Bonus(e) ?? 0;
        var w = ctx.With(s);
        var o = ctx.Without(s);
        // 004e9bdc: FILD Power, max with 1.0f, FMUL 100.0 (00e0d608), ftol.
        long v = Ftol(X87.Mul(Math.Max((double)c.Power, 1.0), 100.0));
        // 004e9c58: hit points with the hero (FILD → FSTP float) × +0x250.
        v = Ftol(X87.AddExact(v, X87.Mul(X87.Chop(w.BaseHealth - c.Health), (float)st.CreatureOverHealthCoef)));
        // 004e9c96: min + max damage with the hero (FILD → FSTP float) × +0x254.
        v = Ftol(X87.AddExact(v, X87.Mul(X87.Chop(w.BaseMinDamage - c.MaxDamage - c.MinDamage + w.BaseMaxDamage), (float)st.CreatureOverDamageCoef)));
        // 004e9ceb: attack + defence without the hero, FILD × +0x258.
        v = Ftol(X87.AddExact(v, X87.Mul(o.BaseAttack - c.Defence - c.Attack + o.BaseDefence, (float)st.CreatureOverAttributesCoef)));
        // 004e9d32: the creature artifact's summary bytes 8, 9, 0xc.
        v = Ftol(X87.AddExact(v, X87.Mul(M(MicroEffect.ArmorCrushing), (float)st.CreatureMaeDefenceCrush)));
        v = Ftol(X87.AddExact(v, X87.Mul(M(MicroEffect.MagicProtection), (float)st.CreatureMaeSpellReduce)));
        v = Ftol(X87.AddExact(v, X87.Mul(M(MicroEffect.Speed), (float)st.CreatureMaeMovement)));
        // 004e9dcb: −1 morale when the hero's vf 0x54 object (its town) has a tavern (vf 0x34(4)); for the hero's own army
        // the stack's base morale (+0x28, set by 0045b7b0 → 0045b4d0, <see cref="StackMoraleBase"/>) holds the same +1.
        bool inTavernTown = hero != null && hero.InTown != -1 && g.S.Town(hero.InTown) is { } ht && ht.Level("TB_TAVERN") > 0;
        int tavern = inTavernTown ? -1 : 0;
        // 004e9e1d: luck 004bb3c0 × good (+0x26c) / bad (+0x270), + 1.0, × v.
        int luck = StackLuck(c, s.Artifact, week);
        float fl = X87.Add(X87.Mul(luck, (float)(luck >= 0 ? st.CreatureGoodLuckCoef : st.CreatureBadLuckCoef)), 1f);
        v = Ftol(X87.Mul(v, fl));
        // 004e9e73: morale 004bb3f0 (+ the tavern −1) × good (+0x274) / bad (+0x278).
        int morale = StackMorale(c, s.Artifact, hero, week, moraleBase) + tavern;
        float mp = X87.Mul(morale, (float)(morale >= 0 ? st.CreatureGoodMoraleCoef : st.CreatureBadMoraleCoef));
        // 004e9e98: initiative 004bc190 (hero) FISUB record +0x5c, FSTP float, × +0x268, + 1.0.
        float di = X87.Chop((double)(float)w.BaseInitiative - c.Initiative);
        float fi = X87.Add(X87.Mul(di, (float)st.CreatureOverInitiativeCoef), 1f);
        float fm = X87.Add(mp, 1f);
        v = Ftol(X87.Mul(v, fm));
        v = Ftol(X87.Mul(v, fi));
        return v;
    }

    /// <summary>004ba9d0(no hero, week) for a creature outside an army (004bd5d0 with no stack: base morale 0, no artifact).</summary>
    public static int CreatureMorale(CreatureDef c, string week) => StackMorale(c, null, null, week);

    /// <summary>
    /// The info record of one of a hero's war machines, 004bd7b0(machine, hero, week) (the kingdom overview's Machine
    /// slots, 005b8a71, shown by the clicking tooltip 006b7c80 like an army stack's): the base block (+0x18, 00b62290 on
    /// the machine's record) is 0 attack / defence / damage, the record's health, speed 0, the record's initiative and
    /// shots, mana base 0 (so "absent"); over it +0x4c attack 004bc660 (the War Machines mastery's table entry, + the
    /// hero's level for the Ballista with HERO_SPEC_WAR_MACHINES), +0x50 defence 004bb7d0(mastery), +0x54 / +0x58 damage
    /// 004bc710 / 004bc780 (mastery factor × (Attack + Knowledge) for the Ballista, then the might week), +0x5c = +0x60
    /// health 004bc7f0 (record + mastery · WarMachines_HealthBonusPerSkillTrained, × the perk multiplier with the
    /// machine's perk), +0x68 chop(004bae60 + 0.5f) (the combat getter's value without the Ring of Celerity), +0x70
    /// morale = with HERO_SKILL_ARTIFICIAL_GLORY (vf 0x174(0x80)) max(0, 00bcdd00(week) on machine +0x20, group 0 —
    /// so Hope +1, Balance 0, the group weeks nothing), else 0; luck 0. The name is the record's (+0xc, no count).
    /// The getters are the combat ones (<see cref="BattleSetup.AddWarMachine"/>, AUDIT_COMBAT HERO_SKILL_WAR_MACHINES):
    /// both read the same hero values. Machine +0x20 (the base morale, EAX of 00bcdc90; the week is the switched id) is
    /// always 0: CWarMachine (0x38 bytes, vtables 00e15af4 / 00e15ad4) gets +0x20 = 0 from both constructors — 004bd3f0
    /// (factory 004bd4a0, called only by the hero's add-machine 00b57246) and 004bdd10 (the loader's) — and otherwise
    /// only from the save chunk 3 of 00ca9060 (vtable 00e15ad4 slot 3: chunk 2 +0x1c type, 3 +0x20, 4 +0x24), which
    /// stores what the object had; no vtable slot sets it.
    /// </summary>
    public (int Attack, int Defence, int MinDamage, int MaxDamage, int Health, int BaseHealth, int Initiative, int BaseInitiative, int Shots, int Morale)
        WarMachineInfoValues(HeroState hero, string machineId)
    {
        var ctx = BattleSetup.GetterContext(Core, ToInstance(hero), S.MoonWeek);
        var u = BattleSetup.AddWarMachine(Core, ctx, 0, machineId);
        ctx.Units.Clear();
        var h = ctx.Heroes[0];
        Core.WarMachines.TryGetValue(machineId, out var wm);
        int baseInit = wm?.Initiative ?? 10;
        int init = (int)((float)SkillAuditH.WarMachineInitiative(Core, h, baseInit, ring: false) + 0.5f);
        int morale = h.Present && h.HasPerk("HERO_SKILL_ARTIFICIAL_GLORY") ? Math.Max(0, MoonWeek.MoraleLuck(0, "", S.MoonWeek)) : 0;
        return (u.BaseAttack, u.BaseDefence, u.BaseMinDamage, u.BaseMaxDamage, u.BaseHealth, wm?.Health ?? 100, init, baseInit, wm?.Shots ?? 0, morale);
    }

    /// <summary>004ba970(week) for a creature outside an army (004bd5d0 with no stack: base luck 0, no artifact).</summary>
    public static int CreatureLuck(CreatureDef c, string week) => StackLuck(c, null, week);

    /// <summary>
    /// The creature-info record's morale / luck of an army stack (004bd5d0 with the stack: +0x70 = 004ba9d0(hero, week),
    /// +0x74 = 004ba970(week), neither clamped) from the stack's bases:
    /// luck base (+0x24): the hero's luck vf 8 for every stack of a hero's army (00b51290 → 004baac0); 0 for town and map
    /// garrisons (00cd6270 / 004ef906 / 00b08725 → 0045b850(army, 0)).
    /// morale base (+0x28), 0045b7b0 → 0045b4d0(army, hero race vf 0x254, hero morale vf 0xc + 1 with a tavern in the
    /// hero's town vf 0x54); a town garrison without a hero 00cd04c0 → 0045b7a0: race 2 (TOWN_NO_TYPE), base 1 with a
    /// tavern else 0. Per stack: the creature's race equal to the hero's (not for race 2) → +1; else both in a group of
    /// 0045a0e0 and the groups differ → −2. n = distinct creature races of the army (0045b390): n = 1 and more than one
    /// occupied slot → +1; n ≥ 3 → −1. Any stack of the other group in the army (the stack's own group not 0) → −1.
    /// </summary>
    public (int Morale, int Luck) StackInfoMoraleLuck(Stack?[] army, int slot, HeroState? hero, TownState? town)
    {
        if (slot < 0 || slot >= army.Length || army[slot] is not { } s || !Core.Creatures.TryGetValue(s.Creature, out var c)) return (0, 0);
        string week = S.MoonWeek;
        int m = ArmyMoraleBase(army, c, hero, town);
        int luck = MoonWeek.MoraleLuck(hero != null ? HeroLuckStat(hero) : 0, c.Town, week) + (s.Artifact?.Bonus(MicroEffect.Luck) ?? 0);
        return (StackMoraleRaw(c, s.Artifact, hero, week, m), luck);
    }

    /// <summary>
    /// The morale base (army stack +0x28) of a stack of creature <paramref name="c"/> in <paramref name="army"/>:
    /// 0045b7b0 → 0045b4d0(army, hero race vf 0x254, hero morale vf 0xc + 1 when the hero's town vf 0x54 has a tavern
    /// vf 0x34(4)) for a hero's army; a town garrison without a hero 00cd04c0 → 0045b7a0: race 2 (TOWN_NO_TYPE), base 1
    /// with a tavern else 0. Per stack: the creature's race equal to the hero's (not for race 2) → +1; else both in a
    /// group of 0045a0e0 and the groups differ → −2. n = distinct creature races of the army (0045b390): n = 1 and more
    /// than one occupied slot → +1; n ≥ 3 → −1. Any stack of the other group in the army (the stack's own group not 0) → −1.
    /// </summary>
    int ArmyMoraleBase(Stack?[] army, CreatureDef c, HeroState? hero, TownState? town)
    {
        string heroRace = hero?.Town ?? Towns.Neutral;
        int m;
        if (hero != null)
            m = HeroMoraleStat(hero) + (hero.InTown != -1 && S.Town(hero.InTown) is { } ht && ht.Level("TB_TAVERN") > 0 ? 1 : 0);
        else m = town != null && GarrisonTavernMorale(town) ? 1 : 0;
        int g = MoonWeek.Group(c.Town), hg = MoonWeek.Group(heroRace);
        if (heroRace != Towns.Neutral && c.Town == heroRace) m += 1;
        else if (g != 0 && hg != 0 && g != hg) m -= 2;
        var races = new List<string>();
        int occupied = 0;
        bool otherGroup = false;
        foreach (var x in army)
        {
            if (x == null || !Core.Creatures.TryGetValue(x.Creature, out var xc)) continue;
            if (x.Count != 0) occupied++;
            if (!races.Contains(xc.Town)) races.Add(xc.Town);
            int xg = MoonWeek.Group(xc.Town);
            if (g != 0 && xg != 0 && xg != g) otherGroup = true;
        }
        if (races.Count == 1) { if (occupied > 1) m += 1; }
        else if (races.Count >= 3) m -= 1;
        if (otherGroup) m -= 1;
        return m;
    }

    /// <summary>
    /// The stored morale base (+0x28) of a stack the value 004e9b90 reads through 004bb3f0: the base its army set when a
    /// slot last changed — a hero's army on every slot set (00b57270 → 0045b7b0), on entering / leaving a town (00b4feb0,
    /// +0x17c) and on a morale change (00b52e90 / 00b52f60 / 00b53a50 / 00b53dd0 / 00b4be60 / 00b51540); a town garrison on
    /// its slot set / add (00cd6270 / 00cd6310 → 00cd04c0; a garrison hero's army takes his form). Taken here from the
    /// army the stack is in now (the hero's army looked up first: <paramref name="hint"/>).
    /// A map object's army (a flagged garrison / mine holder, <see cref="ObjectState.Army"/>): its slot set (vf 0x10, the
    /// 00b08560 family) calls 0045b7a0(army, 0) = 0045b4d0(army, race 2, base 0), the race-mix adjustments only. A stack
    /// in no army keeps 0 (the constructor 004bd2f0).
    /// A map monster's stacks (<see cref="ObjState.Guards"/>): CAdvMapMonster's slot set (army interface vf 0x10 =
    /// 004ef890, vtable 00e190e0; its add vf 0xc = 004ef7c0 merges into a same-creature slot or calls vf 0x10) calls
    /// 0045b7a0(army, 0) at 0x004ef8fd, as the army holders' second slot setter vf 0x10 = 00b086b0 (0x00b0871c) does —
    /// so a monster split into several stacks of one race has base +1. The guards of an army holder (mine, abandoned mine,
    /// dwarven warren, garrison) are that object's army in the exe, same rule. Other guards (creature banks) keep 0.
    /// A town tavern built after the garrison's last slot change is not seen until the next one (the exe keeps the old
    /// base until the next 00cd04c0, whose only callers are the garrison's slot set / add 00cd6270 / 00cd6310 = town army
    /// vtable slots 00e95808 / 00e95804): <see cref="GarrisonTavernMorale"/>.
    /// A slot change is taken as any change of a slot's stack id or count, except the battle write-back
    /// (<see cref="GarrisonBattleWriteBack"/>).
    /// </summary>
    /// <summary>
    /// Whether a heroless garrison's stored morale base holds the tavern's +1 (00cd04c0 → 0045b7a0(army, town vf 0x34(4)
    /// &gt; 0)): the tavern as it stood at the garrison's last slot change. The tavern's own change is noted with the
    /// garrison then (<see cref="NoteTavernChange"/>); while the garrison's slots (stack id, count) are as they were then,
    /// the stacks keep the base from before the change.
    /// </summary>
    public bool GarrisonTavernMorale(TownState t)
    {
        bool now = t.Level("TB_TAVERN") > 0;
        if (t.GarrisonAtTavernChange is not { } sig || now == t.TavernBeforeChange) return now;
        return GarrisonSignature(t).AsSpan().SequenceEqual(sig) ? t.TavernBeforeChange : now;
    }

    /// <summary>
    /// The battle's write-back to a town garrison with the stored morale base kept: the finish 004dc920 removes a dead
    /// stack through army vf 0x14 (town army vtable 00e957f8 +0x14 = 00cd0250) and takes the casualties off the stack
    /// object (004bad00), neither of which reaches 00cd04c0; only a stack the battle adds (tactics 004e1880 / the finish,
    /// army vf 0xc = 00cd6310) is a slot change. So a garrison that still held the base from before a tavern change keeps
    /// it unless a stack was added.
    /// </summary>
    public T GarrisonBattleWriteBack<T>(TownState t, Func<T> writeBack)
    {
        bool held = t.GarrisonAtTavernChange is { } sig && GarrisonSignature(t).AsSpan().SequenceEqual(sig);
        var before = new HashSet<Stack>(t.Garrison.Where(x => x != null)!, ReferenceEqualityComparer.Instance);
        var r = writeBack();
        if (held && !t.Garrison.Any(x => x != null && !before.Contains(x))) t.GarrisonAtTavernChange = GarrisonSignature(t);
        return r;
    }

    static int[] GarrisonSignature(TownState t)
    {
        var r = new int[t.Garrison.Length * 2];
        for (int i = 0; i < t.Garrison.Length; i++) { r[2 * i] = t.Garrison[i]?.Id ?? -1; r[2 * i + 1] = t.Garrison[i]?.Count ?? 0; }
        return r;
    }

    /// <summary>Called before a building level changes: a tavern built or removed leaves the garrison's stored bases as they are.</summary>
    internal void NoteTavernChange(TownState t, string building, int after)
    {
        if (building != "TB_TAVERN") return;
        bool before = t.Level("TB_TAVERN") > 0;
        if (before == (after > 0)) return;
        // a garrison already holding the other base keeps it (the stacks did not change since the earlier change)
        bool stored = GarrisonTavernMorale(t);
        t.GarrisonAtTavernChange = GarrisonSignature(t);
        t.TavernBeforeChange = stored;
    }

    static bool GuardsAreArmy(H5.Adventure.Map.MapObject o) => o.Kind == H5.Adventure.Map.ObjectKind.Monster || IsArmyHolder(o);

    int StackMoraleBase(Stack s, CreatureDef c, HeroState? hint)
    {
        if (hint != null && Array.IndexOf(hint.Army, s) >= 0) return ArmyMoraleBase(hint.Army, c, hint, null);
        foreach (var h in S.Heroes)
            if (h != hint && Array.IndexOf(h.Army, s) >= 0) return ArmyMoraleBase(h.Army, c, h, null);
        foreach (var t in S.Towns)
            if (Array.IndexOf(t.Garrison, s) >= 0)
                return GarrisonHeroOf(t) is { } gh ? ArmyMoraleBase(t.Garrison, c, gh, null) : ArmyMoraleBase(t.Garrison, c, null, t);
        if (S.UnplacedTowns != null)
            foreach (var t in S.UnplacedTowns)
                if (Array.IndexOf(t.Garrison, s) >= 0) return ArmyMoraleBase(t.Garrison, c, null, t);
        foreach (var (idx, o) in S.Objects)
        {
            if (Array.IndexOf(o.Army, s) >= 0) return ArmyMoraleBase(o.Army, c, null, null);
            if (o.Guards.Count > 0 && o.Guards.IndexOf(s) >= 0 && GuardsAreArmy(O(idx)))
                return ArmyMoraleBase(o.Guards.ToArray(), c, null, null);
        }
        return 0;
    }

    /// <summary>
    /// The record of a stack made outside any army (004bd550 / 004d89b0: the constructor 004bd2f0 zeroes the luck and
    /// morale bases +0x24 / +0x28), e.g. the upgrade choice box's one-creature stacks (00787490 → 004bd5d0(stack, box,
    /// hero, week)): +0x70 = 004ba9d0(hero, week) and +0x74 = 004ba970(week) on those zero bases, neither clamped.
    /// </summary>
    public static (int Morale, int Luck) FreshStackMoraleLuck(CreatureDef c, HeroState? hero, string week) =>
        (StackMoraleRaw(c, null, hero, week, 0), MoonWeek.MoraleLuck(0, c.Town, week));

    /// <summary>004bb3c0 → 004ba970: week (00bcdcf0) on the stack's base luck (0 here) + the artifact's luck, clamped −5..5.</summary>
    static int StackLuck(CreatureDef c, MicroArtifact? art, string week) =>
        Math.Clamp(MoonWeek.MoraleLuck(0, c.Town, week) + (art?.Bonus(MicroEffect.Luck) ?? 0), -5, 5);

    /// <summary>
    /// 004bb3f0 → 004ba9d0(hero, week): ABILITY_UNDEAD → 0; m = week (00bcdd00) on the stack's base morale (army stack
    /// +0x28) + the artifact's morale; ABILITY_MECHANICAL → max(0, m) with a hero having HERO_SKILL_ARTIFICIAL_GLORY
    /// (vf 0x174(0x80)), else 0; ABILITY_BRAVERY → at least 1; clamped −5..5.
    /// The base of a hero's army (0045b7b0 → 0045b4d0): the hero's morale (vf 0xc), + 1 when the hero's town (vf 0x54)
    /// has a tavern (vf 0x34(4) &gt; 0), then the army's mixed-race adjustments (<see cref="StackMoraleBase"/>).
    /// </summary>
    static int StackMorale(CreatureDef c, MicroArtifact? art, HeroState? hero, string week, int baseMorale = 0) =>
        Math.Clamp(StackMoraleRaw(c, art, hero, week, baseMorale), -5, 5);

    /// <summary>004ba9d0 itself (no clamp; 004bb3f0 clamps).</summary>
    static int StackMoraleRaw(CreatureDef c, MicroArtifact? art, HeroState? hero, string week, int baseMorale)
    {
        if (c.Has("ABILITY_UNDEAD")) return 0;
        int m = MoonWeek.MoraleLuck(baseMorale, c.Town, week) + (art?.Bonus(MicroEffect.Morale) ?? 0);
        if (c.Has("ABILITY_MECHANICAL"))
            m = hero != null && hero.HasPerk("HERO_SKILL_ARTIFICIAL_GLORY") ? Math.Max(0, m) : 0;
        else if (c.Has("ABILITY_BRAVERY") && m < 2) m = 1;
        return m;
    }
}
