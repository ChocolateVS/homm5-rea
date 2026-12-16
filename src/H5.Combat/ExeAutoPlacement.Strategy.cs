using H5.Combat.AI;
using H5.Core.Data;

namespace H5.Combat;

/// <summary>The autoplacement strategy flags (CCombatAI settings +0x98 defensive, +0xa6 large creatures, +0xa7 spread).</summary>
public sealed record StrategyFlags(bool Defensive, bool Large, bool Spread)
{
    public static readonly StrategyFlags None = new(false, false, false);
    public bool Any => Defensive || Large || Spread;
}

public static partial class ExeAutoPlacement
{
    /// <summary>
    /// The strategy flags of one army's autoplacement (exe 00a30730 → 00a30460 → 00a2fd40, on the settings object at placer
    /// +0x38), evaluated on the battle state as it stands (both armies' stacks on their cells). 00a30730 computes them only when
    /// the player of side 1 or side 0 is human (player vf 0x190 = 004fb8c0: player vf 0x184) — <paramref name="anyHuman"/> —
    /// otherwise all three stay 0 (FUN_00a303f0 reset).
    /// Defensive = <see cref="OriginalBattleAI.Defensive"/> on the full value (FUN_00bfc2a0).
    /// Large / spread (00a2fd40, 00a301ba..00a3029d): over the enemy's creatures (army vf 0x6c, no war machine, not hidden) in
    /// order, A += FUN_00bfa360(4, 1) (area spells, cap 4) when &gt; 0; a stack without shots left (vf 0x1a0) goes to list A and,
    /// size &gt; 1, to list B; one with shots and a ranged attack pattern (vf 0xb8(1, 0, 0) = 008aa990) adds
    /// chop(count · (min + max) · 0.5f), halved (C division) with ABILITY_RANGE_PENALTY; PACK_DIVE (0x65) or DEATH_CLOUD (0x2b)
    /// adds the same unhalved; the enemy hero adds its FUN_00bfa360(4, 1). Lists A and B also hold our units (army vf 0x64:
    /// all, war machines included, not hidden). P = enemy-half power vs our half (FUN_00bf9b80) of the value restricted to a
    /// list (FUN_00bfc3c0 → FUN_00bfbe50); large = P(A) = 0 ? 0 : P(B) / P(A) &gt; EnemyLargeCreaturesMinRelativePower;
    /// spread = A / enemy.DamageVs(our) (FUN_00bfa1b0 on the full value; /0 → ∞ or NaN) &gt; EnemyAreaAttackMinRelativePower;
    /// both thresholds clamped to [0, 1] on load (0094d120), the comparisons strict, all in single precision.
    /// Not modelled, exactly: the player's defensive-combat-AI flag (player vf 0x1ec → +0x224) is never set (its only writer,
    /// CSetPlayerDefensiveCombatAI, is never issued); 00a30730's world vf 0x138 (00c61b10 → world +0x84) is the simulation
    /// flag, whose fights are never played or placed; 008aa990's CHAMPION_CHARGE branch needs ChampionChargeMinimalDistance
    /// &lt; 0 (2 on both data sets) and its 0x9a branch the acid flag (0 here); the OurShooters* zero clamps are no-ops (0.2 / 1.3).
    /// GAP-detail: the exe evaluates on the cells of the army +0x68 records (00a2f5e0); ours on the default placement.
    /// </summary>
    public static StrategyFlags Strategy(GameDatabase db, BattleState s, int side, bool anyHuman)
    {
        if (!anyHuman) return StrategyFlags.None;
        var b = new Battle(db, s);
        var st = CombatAiStats.Load(db);
        var full = CombatValue.Of(b, side);
        bool defensive = new OriginalBattleAI().Defensive(b, side, full);

        int enemy = 1 - side;
        bool Hidden(Unit u) => u.HasEffect(Fx.Invisible);
        int area = AreaSum(db, b, side, out var listA, out var listB);
        bool Ours(Unit u) => u.Side == side && !u.IsObject && !Hidden(u);
        var our = Restricted(b, side, Ours);
        int pA = Restricted(b, enemy, listA.Contains).Power(our);
        int pB = Restricted(b, enemy, listB.Contains).Power(our);
        float large = pA == 0 ? 0f : (float)((double)pB / pA);
        return new StrategyFlags(defensive, large > Clamp01(st.EnemyLargeCreaturesMinRelativePower), SpreadOf(st, area, full));
    }

    static float Clamp01(double v) => v < 0 ? 0f : v > 1 ? 1f : (float)v;

    static bool SpreadOf(CombatAiStats st, int area, CombatValue full) =>
        (float)((double)(float)area / full.Enemy.DamageVs(full.My)) > Clamp01(st.EnemyAreaAttackMinRelativePower);

    /// <summary>
    /// The spread flag alone (settings +0xa7, read by the combat think as +0x1bb: the gating generator 008d28e0 then takes
    /// only the enemy army's units), as 00a2fd40 sets it at the top level of every think's 00a30460 — with no human-player
    /// gate (that is 00a30730's, the autoplacement's) — on the think's start value.
    /// </summary>
    public static bool Spread(Battle b, int side, CombatValue full) =>
        SpreadOf(CombatAiStats.Load(b.Db), AreaSum(b.Db, b, side, out _, out _), full);

    /// <summary>The enemy's area-attack sum A of 00a2fd40 (0x00a2ff30..0x00a301b6) and its lists A / B (see <see cref="Strategy"/>).</summary>
    static int AreaSum(GameDatabase db, Battle b, int side, out HashSet<Unit> listA, out HashSet<Unit> listB)
    {
        var s = b.State;
        int enemy = 1 - side;
        bool Hidden(Unit u) => u.HasEffect(Fx.Invisible);
        var enemies = s.Living.Where(u => u.Side == enemy && !u.IsObject && !u.IsWarMachine && !Hidden(u)).ToList();
        listA = new HashSet<Unit>(); listB = new HashSet<Unit>();
        int area = 0;
        foreach (var c in enemies)
        {
            int sp = b.AiSpellPotential(c, null, 4, areaOnly: true);
            if (sp > 0) area += sp;
            if (c.Shots <= 0)
            {
                listA.Add(c);
                if (c.Size > 1) listB.Add(c);
            }
            else if (RangedPattern(db, b, c))
            {
                int d = HalfDamage(b, c);
                if (c.Has("ABILITY_RANGE_PENALTY")) d /= 2;
                area += d;
            }
            if (c.Has("ABILITY_PACK_DIVE") || c.Has("ABILITY_DEATH_CLOUD")) area += HalfDamage(b, c);
        }
        if (s.Heroes[enemy].Present) area += b.AiSpellPotential(null, s.Heroes[enemy], 4, areaOnly: true);
        return area;
    }

    /// <summary>chop((float)count · (float)(min + max) · 0.5f) with min / max the stack's damage (vf 0x1ec / 0x1f0, floats).</summary>
    static int HalfDamage(Battle b, Unit u)
    {
        var (min, max) = b.DamageRangeOf(u);
        float sum = (float)((double)(float)min + (float)max);
        return (int)((float)u.Count * sum * 0.5f);
    }

    /// <summary>
    /// Unit vf 0xb8(1, 0, 0) = 008aa990(ranged): null for a creature that is not a shooter by its record (+0x4c) but can shoot
    /// now; else the creature's attack pattern (004bcba0 → 004bda50).
    /// </summary>
    static bool RangedPattern(GameDatabase db, Battle b, Unit u)
    {
        var def = db.Creature(u.CreatureId);
        if (def.Shots <= 0 && b.CanShoot(u)) return false;
        return def.Pattern != null;
    }

    /// <summary>
    /// One half of FUN_00bfc3c0(list, army): FUN_00bfbe50 over only the listed units (<see cref="CombatValue.Fill(Battle, int, Func{Unit, bool}?, ChanceToAct?)"/>;
    /// the contact matrix, harpy rule and shooter share still from the whole field and army). GAP-detail: the think-record
    /// table of 00a30460's value (settings +0xb0) is not built here (1.0).
    /// </summary>
    static SideValue Restricted(Battle b, int side, Func<Unit, bool> inList) => CombatValue.Fill(b, side, inList);
}
