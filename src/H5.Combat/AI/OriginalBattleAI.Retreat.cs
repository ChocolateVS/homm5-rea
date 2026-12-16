using H5.Core.Numerics;
namespace H5.Combat.AI;

// The original AI's flee decision, H5_Game.exe FUN_00c972d0 (called by CCombatAI vf 0 = FUN_00c97930 before each think and
// by the quick-combat loop at 0x00c1ff8f). It writes only the "retreat" flag (CCombatAI +0x10, read by vf 8); the
// "surrender" flag (+0x11, vf 0xc) is cleared and never set, so the AI always retreats in mode 2 (0054b650), never pays a
// ransom. Ledger: docs/rules/AUDIT_AI.md, "AI flee / surrender decision".
public sealed partial class OriginalBattleAI
{
    /// <summary>Runs the flee decision before each think (false for the simulations of rule 2, which call the think directly).</summary>
    public bool Retreats { get; init; } = true;

    /// <summary>Why the last decision retreated ("rule 1", "rule 2" or "ratio"), null when it did not.</summary>
    public string? LastRetreat { get; private set; }

    /// <summary>
    /// FUN_00c972d0 for the side to act; null = fight on. In order:
    /// the army may retreat (CCombatArmy vf 0xf0(0, false), which also carries the DenyAIHeroFlee lists as reason 7) and has
    /// an adventure hero; a computer-owned army only on engine difficulty 2+ (army vf 0x34 = owner vf 0x190 "is human",
    /// else FUN_004f6670); rule 1 (FUN_00c97040, <see cref="CannotReachWalledDefenders"/>) → retreat;
    /// artifact value (FUN_00c96ea0) &lt; 1000 with experience &lt; 2000 → fight on; rule 2 (FUN_00c971b0) → retreat;
    /// the army may surrender (vf 0xf0(0, true)) and the player's gold covers ransom (vf 0xf4) + hire price (00b4ced0);
    /// threshold t = 0.16 / 0.2 (value &gt; 0) / 0.21 (&gt; 5000) / 0.22 (&gt; 10000) − FUN_004f6680(engine difficulty: 0, 1 → 0.45,
    /// 2 → 0.4, 3 → 0.35, else 0) + min(0.3, experience · 5e-6), − 0.06 for the attacker (combat vf 0x84(1)), at most 0.16;
    /// retreat when own power / (1.1 · enemy power + own power) &lt; t (FUN_00bf9b80 on the combat value FUN_00bfc2a0).
    /// GAP-details: FUN_00c96d40 (owner test 00c214d0) is taken as false; the week argument of the gold cost 00ca6410 is
    /// not applied.
    /// </summary>
    public string? RetreatDecision(Battle b, int side)
    {
        foreach (var step in RetreatDecisionSteps(b, side))
            if (step.Done) return step.Reason;
        return null;
    }

    /// <summary>A step of <see cref="RetreatDecisionSteps"/>: a pause (not done), or done with the reason (null = fight on).</summary>
    readonly record struct RetreatStep(bool Done, string? Reason);

    /// <summary><see cref="RetreatDecision"/> in steps (pauses inside rule 2's simulated round); the last step is done.</summary>
    IEnumerable<RetreatStep> RetreatDecisionSteps(Battle b, int side)
    {
        var s = b.State;
        if (s.Phase != BattlePhase.Combat || s.AiRetreat[side] is not { } info) { yield return new(true, null); yield break; }
        if (b.RetreatRefusal(side, false) != 0) { yield return new(true, null); yield break; }
        bool human = HumanSides is { } hs ? hs[side] : !s.AiControlled[side];
        int engine = ExeCombatDifficulty;   // combat vf 0x38 = CCombat+0x94 (004f6670): always 4, so this gate never stops it
        if (!human && engine is 0 or 1) { yield return new(true, null); yield break; }
        if (CannotReachWalledDefenders(b, side)) { yield return new(true, "rule 1"); yield break; }
        if (info.ArtifactValue < 1000 && info.Experience < 2000) { yield return new(true, null); yield break; }
        bool loses = false;
        foreach (var step in SimulatedRoundLosesSteps(b, side))
        {
            if (step is bool l) { loses = l; break; }
            yield return new(false, null);
        }
        if (loses) { yield return new(true, "rule 2"); yield break; }
        if (b.RetreatRefusal(side, true) != 0) { yield return new(true, null); yield break; }
        var h = s.Heroes[side];
        if (h.Resources is { } res)
        {
            long gold = res[6] - h.ResourcesSpent[6];
            if (gold < b.SurrenderCost(side) + info.HireCost) { yield return new(true, null); yield break; }
        }
        float t = RetreatThreshold(info.ArtifactValue, info.Experience, engine, attacker: side == 0);
        var v = CombatValue.Of(b, side);
        // 0x00c976b0..0x00c976c4: FILD own, FILD enemy · 1.1f (00e0d4b0), FIADD own, FDIVP, FCOMP t — each step chopped.
        int my = (int)v.MyPower, enemy = (int)v.EnemyPower;
        float ratio = X87.Div(my, X87.Chop((double)X87.Mul(enemy, 1.1f) + my));
        yield return new(true, ratio < t ? "ratio" : null);
    }

    /// <summary>
    /// Rule 1, FUN_00c97040 (true = retreat at once): a town siege (combat vf 0x50 = 00af7e90), the defender's gate (army vf
    /// 0x7c = 004d9660: its type-6 unit's building interface, 00bff090 → this − 0x4c) standing (its base's flag bit 0x80 clear)
    /// and closed (building vf 0x14 = 0071c640: byte +0x14, written only by vf 4 = 00bfd270 for a gate, reached from combat
    /// vf 0x68 = 00af2190: opened by 00a5a360 / closed by 00a5a3d0 inside the moves 00a65260 / 00a66050, and closed by
    /// 00a5f370 after an action (008a1410, 008a6e20) unless a unit stands on its cells, 00b3dd80), we are not the defender,
    /// none of our stacks (army vf 0x64) is the catapult (record +0x1c == 2), a flyer (vf 0x190), a shooter (vf 0x1e0) or has
    /// spell potential (00bfa4f0 = 00bfa360(10, 0)) &gt; 0, 00af3cc0 (constant false), and every defender stack inside the
    /// town (enemy army vf 0x12c = 004dade0 false, as <see cref="InsideTownOnly"/> reads it).
    /// </summary>
    internal static bool CannotReachWalledDefenders(Battle b, int side)
    {
        var s = b.State;
        if (side != 0 || s.Siege is not { } sg || sg.Town == "TOWN_NO_TYPE" || !GateStandsClosed(b)) return false;
        foreach (var u in s.Living)
        {
            if (u.Side != side || u.IsObject) continue;
            if (u.CreatureId == CombatValue.CatapultId || u.Flying || b.CanShoot(u) || b.AiSpellPotential(u, null) > 0) return false;
        }
        return s.Living.Where(u => u.Side == 1 && !u.IsObject && !u.IsWarMachine && !u.HasEffect(Fx.Invisible)).All(u => b.InsideTown(Battle.ExePos(u)));
    }

    /// <summary>
    /// The gate stands and is closed (building vf 0x14 false): our gate has no stored open state; the exe closes it after
    /// every action (00a5f370) unless a unit stands on its cells (00b3dd80, over the combat's units 00af56e0 with vf 0xc0(cell)),
    /// so at a think it is open only while some unit stands in it. GAP-detail: 00b3dd80's unit filter (vf 0x4c, vf 0x5c,
    /// 00af1ea0) is read as "a living unit on the field".
    /// </summary>
    internal static bool GateStandsClosed(Battle b) =>
        b.State.Siege?.Gate is { Destroyed: false } g
        && !g.Blocked.Any(c => b.State.Living.Any(u => !u.IsObject && !u.OffField && u.Occupies(c)));

    /// <summary>The threshold of the last test (0x00c97599..0x00c97663), float steps as the exe stores them.</summary>
    public static float RetreatThreshold(long artifactValue, long experience, int engineDifficulty, bool attacker)
    {
        int p = (int)Math.Clamp(artifactValue, int.MinValue, int.MaxValue);
        float t = p > 10000 ? 0.22f : p > 5000 ? 0.21f : p > 0 ? 0.2f : 0.16f;
        float offset = engineDifficulty switch { 0 or 1 => 0.45f, 2 => 0.4f, 3 => 0.35f, _ => 0f };
        // x87 (24-bit, chop; 0x00c975e1..0x00c97646): FSUBR t − offset, FSTP; FILD experience · 5e-6f (00e91d10), above
        // 0.3f (00e1a70c) → 0.3f; FADD t, FSTP; the attacker's FSUB 0.06f (00e91d0c), FSTP.
        t = X87.Sub(t, offset);
        float e = X87.Mul((int)Math.Clamp(experience, int.MinValue, int.MaxValue), 5e-6f);
        if (e > 0.3f) e = 0.3f;
        t = X87.Add(e, t);
        if (attacker) t = X87.Sub(t, 0.06f);
        if (t > 0.16f) t = 0.16f;
        return t;
    }

    /// <summary>
    /// Rule 2, FUN_00c971b0: when the enemy's damage would destroy our troops within two rounds (FUN_00bfa0a0(2.0) on the
    /// combat value), play the battle on a copy with the think for every unit (FUN_00b3ab70, ≤ 2000 commands) until the
    /// time passes the limit of FUN_00c96e10, and retreat when the enemy would then destroy them within one round
    /// (FUN_00bfa0a0(DAT_00f7b55c = 1.0)).
    /// </summary>
    public bool SimulatedRoundLoses(Battle b, int side)
    {
        foreach (var step in SimulatedRoundLosesSteps(b, side))
            if (step is bool loses) return loses;
        return false;
    }

    /// <summary><see cref="SimulatedRoundLoses"/> in steps: null pauses (the copy's decisions step too), then the result.</summary>
    IEnumerable<bool?> SimulatedRoundLosesSteps(Battle b, int side)
    {
        if (NextOwnTurnLimit(b, side) is not double limit) { yield return false; yield break; }
        if (!DiesWithin(CombatValue.Of(b, side), 2f)) { yield return false; yield break; }
        var sim = new Battle(b.Db, b.State.Clone()) { InThink = true };
        var ai = new OriginalBattleAI
        {
            GameDifficulty = GameDifficulty, HumanSides = HumanSides, RowOverride = RowOverride, Retreats = false, _stats = _stats,
        };
        for (int i = 0; i < 2000 && sim.State.Phase == BattlePhase.Combat && sim.State.Time <= limit; i++)
        {
            if (sim.SideToAct is not int who) break;
            BattleCommand? cmd = null;
            foreach (var step in ai.DecideSteps(sim, who))
            {
                if (step != null) { cmd = step; break; }
                yield return null;
            }
            if (!sim.Apply(cmd!).Ok) break;
        }
        yield return DiesWithin(CombatValue.Of(sim, side), 1f);
    }

    /// <summary>
    /// FUN_00bfa0a0(k): own troop hit points (FILD +0x68) &lt; (FILD enemy damage +0xc · factor(enemy attack +0x10, own defence
    /// +0x64)) · k (float argument), each product chopped.
    /// </summary>
    public static bool DiesWithin(CombatValue v, float k) =>
        v.My.TroopsHealth < X87.Mul(X87.Mul(v.Enemy.Damage, SideValue.Factor(v.Enemy.AttackLevel, v.My.Defence, v.Enemy.Increase, v.Enemy.Decrease)), k);

    /// <summary>
    /// FUN_00c96e10: walks the turn queue (combat vf 0xfc +0x20, (unit, time) pairs) from the entry after the current one;
    /// the first unit of our army (unit vf 0xc) with morale (vf 0x1b0, clamped to ±5) ≥ 0 — or the second one of ours —
    /// stops the walk; the result is the time of the last entry passed (null = 0: our next turn comes at once).
    /// GAP-detail: the queue length is ours (one turn per actor), a hero's morale is its own Morale.
    /// </summary>
    public static double? NextOwnTurnLimit(Battle b, int side)
    {
        var s = b.State;
        int actors = s.Units.Count(u => u.Alive && (!u.IsObject || u.BaseInitiative > 0)) + 2;
        var order = b.PredictTurnOrder(actors + 1);
        double? last = null;
        bool seen = false;
        for (int i = 1; i < order.Count; i++)
        {
            var (a, time) = order[i];
            int owner;
            int morale;
            if (Actor.IsHero(a)) { owner = Actor.HeroSide(a); morale = s.Heroes[owner].Morale; }
            else { var u = s.Unit(a)!; owner = u.Side; morale = b.MoraleOf(u); }
            if (owner == side)
            {
                if (Math.Clamp(morale, -5, 5) >= 0 || seen) return last;
                seen = true;
            }
            last = time;
        }
        return last;
    }
}
