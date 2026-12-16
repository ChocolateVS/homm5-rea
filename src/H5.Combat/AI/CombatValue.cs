using H5.Core.Numerics;

namespace H5.Combat.AI;

/// <summary>
/// One side's half of the original combat AI's position value (exe: 0x48-byte block filled by
/// FUN_00bfbe50 / per-unit FUN_00bfba50, printed by FUN_00bfa810 as
/// "Damage, AttackLevel, Bonus. TroopsHealth, TroopsDefence. Health, Defence").
/// Field comments give the dword index in that block.
/// </summary>
public sealed class SideValue
{
    /// <summary>[0] flat extras (the unit vf 0x84 object's vf 0xc: null for creatures, heroes and war machines; a siege tower's shot damage).</summary>
    public int Extra;
    /// <summary>[1] hero strike potential, split by the enemy's walker damage share in <see cref="DamageMeasure"/>.</summary>
    public int HeroPotential;
    /// <summary>[2] spell potential (FUN_00bfa360 of the walkers, flyers and the hero; an int slot).</summary>
    public int SpellPotential;
    /// <summary>[3] expected damage per round of all stacks.</summary>
    public int Damage;
    /// <summary>[4] damage-weighted mean of (Attack + 1).</summary>
    public float AttackLevel;
    /// <summary>[5] damage-weighted bonus factor FUN_00bfb4b0 (starts at 1).</summary>
    public float Bonus = 1;
    /// <summary>[6] hit points of everything on the side (creatures and war machines).</summary>
    public int Health;
    /// <summary>[7] HP-weighted mean of (Defence + 1) over <see cref="Health"/>.</summary>
    public float Defence;
    /// <summary>[8] hit points of creature stacks only.</summary>
    public int TroopsHealth;
    /// <summary>[9] HP-weighted mean of (Defence + 1) over <see cref="TroopsHealth"/>.</summary>
    public float TroopsDefence;
    /// <summary>[10]/[11] shooters' damage·bonus and their damage-weighted (Attack+1).</summary>
    public float ShooterDamage, ShooterAttack;
    /// <summary>[12]/[13] flyers' damage·bonus and attack.</summary>
    public float FlyerDamage, FlyerAttack;
    /// <summary>[14]/[15] walkers' damage·bonus and attack.</summary>
    public float WalkerDamage, WalkerAttack;
    /// <summary>[16] the other army's storm-field damage (FUN_00bfa610, <see cref="CombatValue.StormShare"/>).</summary>
    public int Additive;

    /// <summary>The damage coefficients the factor reads (RPGStats +0x1d0 DamageIncrease / +0x1d8 DamageDecrease).</summary>
    public float Increase = 0.05f, Decrease = 0.05f;

    /// <summary>
    /// The engine's attack/defence factor FUN_00a58d30(a, d) on floats under _PC_24 | _RC_CHOP: x = a − d (FSUB, stored);
    /// k = DamageIncrease for x &gt; 0, else DamageDecrease, 0 unless positive; p = k · x; x &gt; 0 → p + 1, else 1 / (1 − p),
    /// every step chopped.
    /// </summary>
    public static float Factor(float a, float d, float increase = 0.05f, float decrease = 0.05f)
    {
        float x = X87.Sub(a, d);
        float k = x > 0 ? increase : decrease;
        if (!(k > 0)) k = 0;
        float p = X87.Mul(k, x);
        return x > 0 ? X87.Add(p, 1f) : X87.Div(1, X87.Sub(1f, p));
    }

    float F(float a, float d) => Factor(a, d, Increase, Decrease);

    // The measures below are x87 code under chop (every FMUL / FADD / FDIV result chopped to 24 bits, FISTP truncating to
    // the integer indefinite outside the int range); a float slot read as an int (FLD, FISTP, FILD, FSTP float) is
    // truncated and stored back as a float. The 0.1 floors are 0.1f (00e12f10), "1.0" is 00e0a7e4.
    static int T(double v) => X87.Fist(v);
    static float AsFloatInt(float v) => (float)X87.Fist(v);

    /// <summary>max(0.1f, 1 / f) as 00bf9a50 / 00bf9b80 do it: FDIVR 1.0, FCOM 0.1f, TEST AH 5 / JP (an unordered value stays).</summary>
    static float Floor01(float f) { float k = X87.Div(1, f); return k < 0.1f ? 0.1f : k; }

    /// <summary>Shooter power vs another side (exe FUN_00bf9cc0): trunc(factor([11], float(trunc(vs [9]))) · [10] · [5]).</summary>
    public int ShooterPower(SideValue vs) => T(X87.Mul(X87.Mul(F(ShooterAttack, AsFloatInt(vs.TroopsDefence)), ShooterDamage), Bonus));

    /// <summary>The same with the flat extras (exe FUN_00bf9d30): trunc(factor · [10] · [5] FIADD ([0] + [2]) (an int sum)).</summary>
    public int ShooterPowerWithExtras(SideValue vs) =>
        T(X87.AddExact(X87.Mul(X87.Mul(F(ShooterAttack, AsFloatInt(vs.TroopsDefence)), ShooterDamage), Bonus), unchecked(Extra + SpellPotential)));

    /// <summary>FUN_00bf9eb0 on (enemy, own): true when our shooters out-shoot the enemy's (FUN_00bf9d30 both ways, own &gt; enemy).</summary>
    public static bool OutShoots(SideValue own, SideValue enemy) => own.ShooterPowerWithExtras(enemy) > enemy.ShooterPowerWithExtras(own);

    /// <summary>
    /// Damage measure vs the other side (exe FUN_00bfc4a0): dmg = trunc(factor([4], 1) FIMUL [3] FMUL [5]); when THIS side
    /// out-shoots the other (FUN_00bf9cc0 this vs other &gt; other vs this) and the other's ([12] + [14]) + [10] &gt; 0.1f,
    /// hero = trunc(other [14] / that total FIMUL [1]); sum = [0] + [2] + hero + dmg (32-bit adds); 0 when sum &lt; 0 or
    /// &gt; 0x70000000, else [16] + sum.
    /// </summary>
    public int DamageMeasure(SideValue other)
    {
        int dmg = T(X87.Mul(X87.Mul(F(AttackLevel, 1f), Damage), Bonus));
        int hero = 0;
        float total = X87.Add(X87.Add(other.FlyerDamage, other.WalkerDamage), other.ShooterDamage);
        if (ShooterPower(other) > other.ShooterPower(this) && total > 0.1f)
            hero = T(X87.Mul(X87.Div(other.WalkerDamage, total), HeroPotential));
        int sum = unchecked(Extra + SpellPotential + hero + dmg);
        if (sum < 0 || sum > 0x70000000) return 0;
        return unchecked(Additive + sum);
    }

    /// <summary>
    /// Damage vs the other side (exe FUN_00bfa1b0, the mana limit's "Our Damage"): trunc(factor([4], float(trunc(other [9])))
    /// FIMUL [3] FMUL [5]) + the hero share when we out-shoot (other [14] / (([12] + [10]) + [14]) FIMUL [1], no 0.1 floor)
    /// + [0] + [16] (32-bit adds).
    /// </summary>
    public int DamageVs(SideValue other)
    {
        int dmg = T(X87.Mul(X87.Mul(F(AttackLevel, AsFloatInt(other.TroopsDefence)), Damage), Bonus));
        int hero = 0;
        if (ShooterPower(other) > other.ShooterPower(this))
            hero = T(X87.Mul(X87.Div(other.WalkerDamage, X87.Add(X87.Add(other.FlyerDamage, other.ShooterDamage), other.WalkerDamage)), HeroPotential));
        return unchecked(Additive + Extra + hero + dmg);
    }

    /// <summary>Effective creature HP (exe FUN_00bf9a50): trunc(FILD [8] · max(0.1f, 1 / factor(1, [9]))).</summary>
    public int TroopsMeasure() => T(X87.Mul(TroopsHealth, Floor01(F(1f, TroopsDefence))));

    /// <summary>Effective war-machine HP (exe FUN_00bf9ab0): trunc(FILD ([6] − [8]) · max(0.1f, 1 / factor(1, [9]))).</summary>
    public int WarMachinesMeasure() => T(X87.Mul(unchecked(Health - TroopsHealth), Floor01(F(1f, TroopsDefence))));

    /// <summary>FUN_00bf9f80 / FUN_00bfa010: trunc(FILD [8] · max(0.1f, 1 / factor(1, float(trunc([9]))))).</summary>
    public int TroopsMeasureTruncDefence() => T(X87.Mul(TroopsHealth, Floor01(F(1f, AsFloatInt(TroopsDefence)))));

    /// <summary>
    /// Overall power vs the other side, used for the mode ratio (exe FUN_00bf9b80): k = max(0.1f, 1 / factor(float(trunc(other [4])), [7]))
    /// (stored float); g = max(1, factor([4], float(trunc(other [9]))) · [5]); trunc(((FILD [3] · g) FIADD ([0] + [2])) + FILD [6] · k).
    /// </summary>
    public int Power(SideValue other)
    {
        float k = Floor01(F(AsFloatInt(other.AttackLevel), Defence));
        float g = X87.Mul(F(AttackLevel, AsFloatInt(other.TroopsDefence)), Bonus);
        if (g < 1f) g = 1f;
        float d = X87.AddExact(X87.Mul(Damage, g), unchecked(Extra + SpellPotential));
        return T(X87.Add(d, X87.Mul(Health, k)));
    }
}

/// <summary>Both halves of a position value, from one side's point of view.</summary>
public sealed class CombatValue
{
    public required SideValue My { get; init; }
    public required SideValue Enemy { get; init; }

    public int MyPower => My.Power(Enemy);
    public int EnemyPower => Enemy.Power(My);

    /// <summary>
    /// True when <paramref name="x"/> is a better position than <paramref name="y"/>: exe FUN_00bfae20(this = y, arg = x),
    /// which answers "is the argument better" (the comparator FUN_008d0030 and the start-value exclusion call it so).
    /// The value's first half is the enemy (FUN_00bfc2a0 fills it with combat vf 0xe0(side)), the second (+0x48) our side.
    /// Outside kamikaze mode (value +0x90 → +0x18 ≠ 1) a position that has lost all OWN troops (+0x68, [8] of our half)
    /// is worse than one that has not (0x00bfaf33..0x00bfaf57). Otherwise the enemy-minus-own changes in damage, troop
    /// HP and war-machine HP are weighted and summed; x wins when that total exceeds threshold·total,
    /// threshold = clamp(CompareTreshold·0.01, 0, 1).
    /// </summary>
    public static bool IsBetter(CombatValue x, CombatValue y, CombatModeCoefs c, CombatMode mode)
    {
        if (mode != CombatMode.Kamikaze)
        {
            bool xLost = x.My.TroopsHealth == 0, yLost = y.My.TroopsHealth == 0;
            if (yLost && !xLost) return true;
            if (xLost && !yLost) return false;
        }
        // 00bfaf8e..00bfb1c6: the six differences are 32-bit subtractions; each term FILD · coefficient (float) with the
        // enemy product minus ours, the total (wm + hp) + dmg, all chopped; t = clamp(threshold · 0.01f, 0, 1) (00465610 /
        // 00465640); x wins when total > t · total.
        int enemyDmg = unchecked(y.Enemy.DamageMeasure(y.My) - x.Enemy.DamageMeasure(x.My));
        int myDmg = unchecked(y.My.DamageMeasure(y.Enemy) - x.My.DamageMeasure(x.Enemy));
        int enemyHp = unchecked(y.Enemy.TroopsMeasure() - x.Enemy.TroopsMeasure());
        int myHp = unchecked(y.My.TroopsMeasure() - x.My.TroopsMeasure());
        int enemyWm = unchecked(y.Enemy.WarMachinesMeasure() - x.Enemy.WarMachinesMeasure());
        int myWm = unchecked(y.My.WarMachinesMeasure() - x.My.WarMachinesMeasure());
        float dmgT = X87.Sub(X87.Mul(enemyDmg, (float)c.EnemyDamage), X87.Mul(myDmg, (float)c.MyDamage));
        float hpT = X87.Sub(X87.Mul(enemyHp, (float)c.EnemyTroopsHealth), X87.Mul(myHp, (float)c.MyTroopsHealth));
        float wmT = X87.Sub(X87.Mul(enemyWm, (float)c.EnemyWarMachinesHealth), X87.Mul(myWm, (float)c.MyWarMachinesHealth));
        float total = X87.Add(X87.Add(wmT, hpT), dmgT);
        float t = Math.Max(Math.Min(X87.Mul((float)c.CompareThreshold, 0.01f), 1f), 0f);
        return total > X87.Mul(t, total);
    }

    /// <summary>A scalar for logging/tie inspection: weighted own-minus-enemy measures.</summary>
    public double Score(CombatModeCoefs c) =>
        My.DamageMeasure(Enemy) * c.MyDamage - Enemy.DamageMeasure(My) * c.EnemyDamage
        + My.TroopsMeasure() * c.MyTroopsHealth - Enemy.TroopsMeasure() * c.EnemyTroopsHealth
        + My.WarMachinesMeasure() * c.MyWarMachinesHealth - Enemy.WarMachinesMeasure() * c.EnemyWarMachinesHealth;

    /// <summary>Builds the value of the battle's current position from <paramref name="side"/>'s point of view.</summary>
    /// <param name="chance">The think's "chance to action" table (value +0x90, the 4th argument of FUN_00bfc2a0): the think's
    /// own values pass it (think +0x1c4 / settings +0xb0); the flee decision (FUN_00c971b0 / FUN_00c972d0) passes none (1.0).</param>
    /// <param name="actor">FUN_00bfc2a0's 3rd argument, handed to the bonus FUN_00bfb4b0 as its 2nd: the think's unit (think
    /// +0x14, 008d5eb0 / 008d1aa0 / 00a30460), whose own ATB term is skipped (0x00bfb6e0); the flee decision passes 0.</param>
    public static CombatValue Of(Battle b, int side, ChanceToAct? chance = null, int actor = -1) =>
        new() { My = Fill(b, side, null, chance, actor), Enemy = Fill(b, 1 - side, null, chance, actor) };

    /// <summary>
    /// One side's half (exe FUN_00bfbe50): the contact matrix for the side (FUN_00bfb350 → FUN_004b23b0(army, 1)), the
    /// per-stack accumulation FUN_00bfba50 over the stacks the side controls, then the averaging pass FUN_00bf9ee0.
    /// Per stack: dmg = <see cref="ExpectedDamage"/>; a shooter's dmg = trunc((1 − f + 1) · dmg), f = <see cref="ShooterThreat"/>;
    /// [3] += dmg, a0 += (attack + 1)·dmg, a1 += dmg·bonus (float); shooters [10] += dmg·bonus, [11] += (attack + 1)·dmg,
    /// a4 += dmg; flyers (vf 0x190) [12], [13], a5; walkers [14], [15], a6; hp = the stack's health (×1.4 incorporeal,
    /// ×1.1 under Rune of Etherealness, FISTP chop; 1 for a Phantom copy), [6] += hp, a2 += (defence + 1)·hp; creatures
    /// also [8] += hp, a3 += (defence + 1)·hp. Averages: [4] = a0/[3], [5] = a1/[3], [7] = a2/[6], [9] = a3/[8],
    /// [11] /= a4, [13] /= a5, [15] /= a6.
    /// [0]: the unit vf 0x84 object (+= its vf 0xc) is null on the creature (008ae290), hero (00bc2b50) and war-machine
    /// (00a76cf0) unit interfaces (all → FUN_00c98940); a siege tower's (00bff090) adds its shot damage (00bfdfb0). The
    /// town's buildings are valued after the units (see the loop's tail).
    /// [2] += <see cref="Battle.AiSpellPotential"/> (FUN_00bfa360(10, 0)) for each walker and flyer and, in FUN_00bfbe50, for
    /// the army's hero. The bonus is <see cref="ExeBonus"/> (FUN_00bfb4b0). The harpy rule: with FUN_00a2f8f0(enemy army)
    /// (<see cref="NoRangedThreat"/>) a stack with Strike and Return + No Enemy Retaliation (FUN_00a2f130) is a shooter.
    /// Health terms (00bfbc07..00bfbe05): ×1.4 incorporeal (×1.1 under Rune of Etherealness, FISTP chop); 1 under Phantom
    /// (effect 0x28; ours: a Phantom copy); else Celestial Shield (effect 0x22) ×1.25 (FISTP chop); Deflect Arrows (effect
    /// 0x1d): trunc(((1 − s) + s / (1 − g)) · hp · hp), g = clamp(power, 0, 0.95) (FUN_00976b60), s = the enemy army's
    /// shooter share FUN_00bfa500 (<see cref="ShooterShare"/>) — the exe multiplies by hp twice; a value beyond the int
    /// range gives the FISTP integer indefinite. a2 uses the defence doubled under effect 0x13d (FISTP), a3 the plain one.
    /// The hero part [1] (00bfc00e..00bfc08b): n = trunc(elapsed combat time / ticks per turn + 1) (FUN_00af1c00 /
    /// FUN_00a2d700, FISTP chop; ours: <see cref="BattleState.Time"/>); n &gt; 2 → [1] stays 0; else [1] = X / max(1, n)
    /// (integer division).
    /// X = <see cref="FieldDamage"/> (FUN_0085b4a0: the army's own mines, fire walls and storms; was: the hero's mean strike);
    /// [16] is <see cref="StormShare"/>; after the averages (00bf9ee0) [5] × (1 + 0.05 · (spell power + knowledge)) for the
    /// army's hero (<see cref="Battle.AiHeroPowerAndKnowledge"/>) unless the opposing hero holds Counterspell (effect 0x41;
    /// was: not applied). Health: Celestial Shield ×2 when cast at Expert (effect value / 100000 &gt; 2: the cast mastery,
    /// 0097d8c7), else ×1.25; then the Blood Rage addend (<see cref="Battle.AiBloodRageHealth"/>, FUN_00a5b780; was: not
    /// applied). Categories: only the catapult (vf 0x7c record +0x1c = 2) is left out, so a First Aid Tent or Ammo Cart is
    /// a walker (was: every war machine that cannot shoot); [8] / a3 take creatures whose unit vf 0x58 (008ae200, the
    /// constructor's copy flag +0xd8, <see cref="Unit.CopyFlag"/>) is false — ours: not a war machine.
    /// Which units count (00bfbf18..00bfbfeb, <see cref="CountsFor"/>; was: the units <see cref="Battle.Controller"/> gives the
    /// side): the hypnotize timing rule (effect 0x14), the berserk target rule (effect 0x12, FUN_00bbbbc0), then owner (vf 0xc)
    /// or controller (vf 0x18) is the valued army. Expected damage carries the think's chance-to-act multiplier
    /// (<see cref="ChanceToAct"/>, FUN_00bfb880 → FUN_00a314c0; was: not applied).
    /// GAP-details (not ported): X's field damage is the stored damage
    /// (FUN_0097d600's caster bonuses 00976db0 and its resistance step are not re-applied).
    /// </summary>
    static SideValue Fill(Battle b, int side) => Fill(b, side, null, null);

    /// <summary>FUN_00bfbe50 over the units of a list (FUN_00bfc3c0(list, army), e.g. the placement's strategy flags
    /// 00a2fd40): the same half with only the listed units counted; null = every unit.</summary>
    internal static SideValue Fill(Battle b, int side, Func<Unit, bool>? inList, ChanceToAct? chance = null, int actor = -1)
    {
        var s = b.State;
        var v = new SideValue
        {
            Increase = (float)b.Db.Stats.Get("combat/DamageIncrease", 0.05),
            Decrease = (float)b.Db.Stats.Get("combat/DamageDecrease", 0.05),
        };
        var m = Contact.Build(b, side);
        int a0 = 0, a2 = 0, a3 = 0;   // the exe's int accumulators (IMUL / ADD, 32-bit)
        float a1 = 0;
        int a4 = 0, a5 = 0, a6 = 0, spell = 0;
        float shD = 0, shA = 0, flD = 0, flA = 0, waD = 0, waA = 0;
        int damage = 0, health = 0, troops = 0;
        var enemies = s.Living.Where(e => b.Controller(e) != side && !e.IsObject).ToList();
        bool harpy = NoRangedThreat(b, 1 - side);
        float share = ShooterShare(b, 1 - side);
        foreach (var u in s.Living)
        {
            if (u.IsObject || inList != null && !inList(u) || !CountsFor(b, u, side)) continue;
            int dmg = ExpectedDamage(b, u, m, chance);
            bool shooter = b.CanShoot(u);
            // 00bfba9a..00bfbaba: FSUBR 1.0, FADD 1.0, FIMUL dmg, FISTP — each step chopped.
            if (shooter) dmg = X87.Fist(X87.Mul(X87.Add(X87.Sub(1f, ShooterThreat(b, u, m, chance)), 1f), dmg));
            damage = unchecked(damage + dmg);
            int atk = b.AttackOf(u);
            int ad = unchecked((atk + 1) * dmg);
            a0 = unchecked(a0 + ad);
            float bd = X87.Mul(dmg, ExeBonus(b, u, u.Id != actor));   // FILD dmg · bonus, FSTP float
            a1 = X87.Add(bd, a1);
            if (u.CreatureId != CatapultId)   // the vf 0x7c record +0x1c == 2 skip: only the catapult (tent and ammo cart are walkers)
            {
                // FLD bd, FADD slot, FSTP; FILD (atk + 1) · dmg, FADD slot, FSTP — chopped.
                if (shooter || harpy && u.Has(Ab.StrikeAndReturn) && u.Has(Ab.NoEnemyRetaliation)) { shD = X87.Add(bd, shD); shA = X87.AddExact(ad, shA); a4 = unchecked(a4 + dmg); }
                else if (u.Flying) { flD = X87.Add(bd, flD); flA = X87.AddExact(ad, flA); a5 = unchecked(a5 + dmg); spell = unchecked(spell + b.AiSpellPotential(u, null)); }
                else { waD = X87.Add(bd, waD); waA = X87.AddExact(ad, waA); a6 = unchecked(a6 + dmg); spell = unchecked(spell + b.AiSpellPotential(u, null)); }
            }
            int hp = (int)Math.Min(int.MaxValue, u.TotalHealth);
            bool rune = u.HasEffect(H5.Combat.Fx.RuneEtherealness);
            // 00bfbc3d..00bfbc7b: FILD hp, FMUL double 1.1 / 1.4 (the product chopped to 24 bits), FISTP qword (low dword).
            if (u.Has(Ab.Incorporeal) || rune) hp = unchecked((int)Fistp64(X87.Mul(hp, rune ? 1.1 : 1.4)));
            if (u.IsClone) hp = 1;
            else if (u.GetEffect("SPELL_CELESTIAL_SHIELD") is { } cs) hp = X87.Fist(X87.Mul(hp, (int)cs.Mastery > 2 ? 2f : 1.25f));
            // 00bfbcf3..00bfbd56: FILD hp / (1.0 − ratio), FISTP; the larger of that and the addend.
            if (b.AiBloodRageHealth(u) is { Addend: > 0 } br)
                hp = unchecked(hp + (br.Ratio <= 0.99f ? Math.Max(br.Addend, X87.Fist(X87.Div(hp, X87.Sub(1f, br.Ratio)))) : br.Addend));
            // 00bfbd6a..00bfbdb2: h = (float)hp (FSTP chop); ((1 − s) + (1 / (1 − g)) · s) · h · h, FISTP — each step chopped.
            if (u.GetEffect("SPELL_DEFLECT_ARROWS") is { } da)
            {
                float g = Math.Max(0f, Math.Min((float)da.Value, 0.95f));
                float h = X87.Chop(hp);
                float f = X87.Add(X87.Mul(X87.Div(1, X87.Sub(1f, g)), share), X87.Sub(1f, share));
                hp = X87.Fist(X87.Mul(X87.Mul(f, h), h));
            }
            int def = b.DefenceOf(u);
            int def2 = u.HasEffect(H5.Combat.Fx.Invisible) ? unchecked(def + def) : def;   // FILD, FADD ST0 ST0, FISTP: exact
            health = unchecked(health + hp);
            a2 = unchecked(a2 + (def2 + 1) * hp);
            if (!u.IsWarMachine && !u.CopyFlag)   // [8]: a creature (vf 0 = 1) whose unit vf 0x58 (the copy flag +0xd8) is false
            {
                troops = unchecked(troops + hp);
                a3 = unchecked(a3 + (def + 1) * hp);
            }
        }
        int extra = 0;
        // The town's buildings (CCombatTownBuilding: 00855080 → 008543c0 → ctor 00bfe590, added to the defender's army by
        // army vf 0x4c = 004dc070, which pushes the unit into the army list +0x28 that 00af4550 / 004da5b0 hand to 00bfbe50)
        // are units of the defender's half. Their unit vtable 00e88034 gives FUN_00bfba50: [0] += the building interface's
        // (vf 0x84 = 00bff090) vf 0xc = 00bfdfb0, the shot damage of a tower (0 for a building that does not shoot, vf 0x1e0 =
        // 00bff7b0); damage 00bfb880 = 0 (count vf 0x1d8 = 1, damage vf 0x1ec / 0x1f0 = 0.0f), so every damage-weighted slot
        // gets 0; health vf 0x1dc = 00bff430 = the building's current health (ctor +0xac), no effects (vf 0x28 = 00a6d330 on
        // an empty list), defence vf 0x19c = 1, so [6] += hp and a2 += 2 · hp; kind (vf 0) 4, never [8]. Not in a unit list
        // (inList). A tower's shot part needs vf 0x1e0 = 00bff7b0 → 00bfca30: its shooter (+0xcc) set and alive (flag bit 0x80
        // clear) and the building standing (vf 0x5c = 00bff070: health +0xac ≠ 0). The moat is a CArenaMoat, not one of them (00855080: type 5 goes to vf 0x18 unless 0085c7f0 refuses it).
        if (inList == null && s.Siege is { } sg && side == 1)
            foreach (var bld in sg.Buildings)
            {
                health = unchecked(health + bld.Health);
                a2 = unchecked(a2 + 2 * bld.Health);
                if (bld.IsTower && bld.Health != 0 && s.Unit(bld.TowerUnit) is { Alive: true } tower) extra = unchecked(extra + tower.BaseMinDamage);
            }
        v.Extra = extra;
        var hero = s.Heroes[side];
        if (hero.Present) spell += b.AiSpellPotential(null, hero);
        v.SpellPotential = spell;
        v.Damage = damage; v.Health = health; v.TroopsHealth = troops;
        v.ShooterDamage = shD; v.FlyerDamage = flD; v.WalkerDamage = waD;
        // 00bf9ee0: FILD a / FIDIV n (a0, a2, a3), a1 / FILD n, slot / FILD n — each quotient chopped.
        if (damage != 0) { v.AttackLevel = X87.Div(a0, damage); v.Bonus = X87.Div(a1, damage); }
        if (health != 0) v.Defence = X87.Div(a2, health);
        if (troops != 0) v.TroopsDefence = X87.Div(a3, troops);
        v.ShooterAttack = a4 != 0 ? X87.Div(shA, a4) : shA;
        v.FlyerAttack = a5 != 0 ? X87.Div(flA, a5) : flA;
        v.WalkerAttack = a6 != 0 ? X87.Div(waA, a6) : waA;
        int n = (int)((float)s.Time + 1.0f);
        if (n <= 2) v.HeroPotential = FieldDamage(b, side) / Math.Max(1, n);
        v.Additive = StormShare(b, 1 - side);
        // 00bfc0b2..00bfc17f, after the averages (00bf9ee0): [5] × (1 + 0.05 · (spell power + knowledge)) for the army's hero
        // unless the OPPOSING hero holds Counterspell (effect 0x41).
        if (hero.Present && !(s.Heroes[1 - side] is { Present: true } oh && b.AiCounterspellArmed(oh)))
            v.Bonus = X87.Mul(X87.Add(X87.Mul(b.AiHeroPowerAndKnowledge(hero), 0.05f), 1f), v.Bonus);
        return v;
    }

    /// <summary>
    /// Value slot [16] of a half: FUN_00bfa610(combat vf 0xe0(army)) — over the OTHER army's units (army vf 0x6c = 004da670:
    /// creature interfaces passing FUN_00a6d490, so no war machine, hero or hidden stack), FUN_0085c2c0(unit) =
    /// <see cref="Battle.AiStormDamage"/>: the storm fields (combat objects of type 5 = CArenaStorm, Call Storm) the unit stands
    /// in; × 2 for a unit that shoots (vf 0x1e0). (Was: the moat damage of attackers in the moat — the moat is combat object
    /// type 1 (CArenaMoat 00e8df90 vf 0 → 1); the type-5 objects of FUN_00b3e040 are town BUILDINGS of kind 5 = MOAT
    /// (building interface 00e8832c vf 0 = 00bfd260: SArenaBuilding +0x74, names 0092f3e0), a different list.)
    /// </summary>
    internal static int StormShare(Battle b, int side)
    {
        int sum = 0;
        foreach (var u in b.State.Living)
        {
            if (u.Side != side || u.IsObject || u.IsWarMachine || u.HasEffect(Fx.Invisible)) continue;
            int d = b.AiStormDamage(u);
            sum += b.CanShoot(u) ? d * 2 : d;
        }
        return sum;
    }

    /// <summary>x87 FISTP of a double: the integer, or the integer indefinite 0x80000000 outside the int range.</summary>
    internal static int Fistp(double x) => x >= -2147483648.0 && x < 2147483648.0 ? (int)x : int.MinValue;

    /// <summary>FISTP qword (truncating): the 64-bit integer indefinite outside the long range.</summary>
    static long Fistp64(double x) => x >= -9223372036854775808.0 && x < 9223372036854775808.0 ? (long)x : long.MinValue;

    /// <summary>
    /// FUN_00a2f8f0(army), the harpy rule's test: true when the army has no hero (vf 0xc) and none of its living stacks
    /// (army vf 0x6c) shoots (vf 0x1e0), has a spell potential (FUN_00bfa4f0 &gt; 0) or has Strike and Return + No Enemy
    /// Retaliation (FUN_00a2f130). Army vf 0x6c = 004da670 → vf 0x5c = 004da600: the creature interfaces (unit vf 0x6c ≠ 0, so no
    /// war machine or hero) of the army's units (+0x28) that pass FUN_00a6d490 (not vf 0x5c, visibility vf 0x4c ≠ 1: a hidden
    /// stack — ours: the Invisible effect — is left out).
    /// </summary>
    internal static bool NoRangedThreat(Battle b, int side)
    {
        if (b.State.Heroes[side].Present) return false;
        foreach (var u in b.State.Living)
        {
            if (u.Side != side || u.IsObject || u.IsWarMachine || u.HasEffect(Fx.Invisible)) continue;
            if (b.CanShoot(u) || b.AiSpellPotential(u, null) > 0 || u.Has(Ab.StrikeAndReturn) && u.Has(Ab.NoEnemyRetaliation)) return false;
        }
        return true;
    }

    /// <summary>
    /// FUN_00bfa500(army): over the army's stacks (army vf 0x64), r = count (vf 0x1d8) · (max + min) (vf 0x1ec / 0x1f0) · 0.5
    /// in single precision; the shooters' (vf 0x1e0) sum over the total, 0 when the total is not above 0. Army vf 0x64 =
    /// 004da560 → vf 0x60 = 004da500: every unit of the army (+0x28), war machines included (no creature-interface test), that
    /// passes FUN_00a6d490 (not vf 0x5c, vf 0x4c ≠ 1: hidden stacks — ours: Invisible — left out). GAP-detail: whether the
    /// hero's unit is in that list is not traced (left out here).
    /// </summary>
    internal static float ShooterShare(Battle b, int side)
    {
        float all = 0, shoot = 0;
        foreach (var u in b.State.Living)
        {
            if (u.Side != side || u.IsObject || u.HasEffect(Fx.Invisible)) continue;
            var (min, max) = b.DamageRangeOf(u);
            // 00bfa550..00bfa5b8: FILD count · (max + min) · 0.5, FST r; all += r; shooters: shoot += r — chopped.
            float r = X87.Mul(X87.Mul(u.Count, X87.Add((float)max, (float)min)), 0.5f);
            all = X87.Add(r, all);
            if (b.CanShoot(u)) shoot = X87.Add(r, shoot);
        }
        return all > 0f ? X87.Div(shoot, all) : 0f;
    }

    /// <summary>
    /// FUN_00bfb4b0(unit, x), the stack's bonus factor (single precision, clamped to [0, 13]), as ported:
    /// (1 + 0.1·vf 0x1b0)(1 + 0.1·vf 0x1ac) (morale, luck); × (1 − min(t, 5)/6) when the disabled time t (FUN_004e4920: the
    /// remaining duration of Blind 0x13, Frozen 0xc9, Sabotage 0x14a or Sleeping Strike 0x150, else of Seduce 0x148 via
    /// FUN_004e48a0, over the ticks per turn) is above 0.1; × max(2, min(initiative, 30)) · 0.1; × (1 + 0.05·(speed − 5))
    /// without ability 1 (shooter); a shooter (ability 1) that cannot shoot (vf 0x1e0) × 0.9 with ability 2 (no melee
    /// penalty), else × 0.5; ability 4 (range penalty) and able to shoot × 0.5; × (0.95 + 0.1·clamp(ATB, 0, 1)) when the unit
    /// is not x (always in the position value: x is an army there); × (1 + 0.1·mana/max) when max mana &gt; 0.
    /// Ported (00bfb539..00bfb5be, 00bfb6a6..00bfb6dc, vf 0x1e4 = 008a10e0; were not applied): a stack still being gated
    /// (effect 0x9f) × (1 − min(ceil(max(1 − ATB, 0) · vf 0x174) / 00a2d700, 3) · 1/6) after the disabled term (vf 0x174 =
    /// one full turn, 00a2d700 = ATBBaseTime / SpellInitiative; the product goes through a double to ceil and back to a
    /// float); a stack that can shoot (vf 0x1e0) under Forgetfulness (effect 0x11) × ((1 − f) + 1) · 0.5 with f =
    /// FUN_00976b30 = clamp(the forgotten portion, 0, 1) (the same value the damage roll 00a59804 uses); last, × 1.1 when the
    /// creature can retaliate (vf 0x1e4 = 008a10e0: retaliations left, field −0x80 — decremented by 008a1120 unless ability 6
    /// Unlimited Retaliation, set to 1 by 008a1990 — above 0 and not fully forgotten, f &lt; 1) without ability 0x22
    /// (ABILITY_RANGED_RETALIATE).
    /// Ported (00bfb5f9..00bfb6a4; were not applied): for a creature (vf 0x6c interface), × (1 + 0.1·left / SpellPoints1) and
    /// × (1 + 0.1·left / SpellPoints2) when the record value (+0x78 / +0x7c, FUN_004bab70 / 004bab80) is above 0, the charges
    /// left being the interface's +0x20 / +0x24 (<see cref="Battle.AiCharges"/>); then × (1 + 0.1·the rune share FUN_00bfb3d0)
    /// (<see cref="Battle.AiRuneShare"/>: a Fortress stack's runes by their state).
    /// GAP-details: vf 0x1e4 of a war machine is another implementation (not traced; ours: no term); the shooter ability is
    /// read as having shots (war machines: no);
    /// Seduce is read on the unit itself (the exe reads it through vf 0x30).
    /// </summary>
    /// <param name="atbTerm">False for the think's own unit (FUN_00bfb4b0's 2nd argument, 0x00bfb6e0: CMP unit, arg; JZ).</param>
    internal static float ExeBonus(Battle b, Unit u, bool atbTerm = true)
    {
        // 00bfb4d2..00bfb4f6: (FILD vf 0x1b0 · 0.1f + 1) · (FILD vf 0x1ac · 0.1f + 1), each step chopped.
        float k = X87.Mul(X87.Add(X87.Mul(b.LuckOf(u), 0.1f), 1f), X87.Add(X87.Mul(b.MoraleOf(u), 0.1f), 1f));
        float t = DisabledTime(u);
        if (t > 0.1f) k = X87.Mul(X87.Sub(1f, X87.Mul(Math.Min(t, 5f), 1f / 6f)), k);
        if (u.HasEffect(Battle.GatedEffect))
        {
            float left = Math.Max(X87.Sub(1f, (float)u.Atb), 0f);
            float turn = X87.Chop(b.FullTurnTime(u));
            float ticks = (float)Math.Ceiling((double)X87.Mul(left, turn));
            float turns = X87.Div(ticks, X87.Chop(b.SpellTurnLength()));
            if (!(turns <= 3f)) turns = 3f;
            k = X87.Mul(X87.Sub(1f, X87.Mul(turns, 0.16666667f)), k);
        }
        // 00bfb5c7..00bfb5fc: clamp(vf 0x1bc, 2, 30) (00465610 / 00465640) · k · 0.1f; 00bfb618..00bfb630: speed term.
        float init = X87.Chop(b.InitiativeOf(u));
        float c = Math.Max(2f, Math.Min(init, 30f));
        k = X87.Mul(X87.Mul(c, k), 0.1f);
        bool shooterAbility = !u.IsWarMachine && u.MaxShots > 0;
        if (!shooterAbility) k = X87.Mul(X87.Add(X87.Mul(b.SpeedOf(u) - 5, 0.05f), 1f), k);
        bool shoots = b.CanShoot(u);
        if (shooterAbility && !shoots) k = X87.Mul(k, u.Has(Ab.NoMeleePenalty) ? 0.9f : 0.5f);
        if (u.Has(Ab.RangePenalty) && shoots) k = X87.Mul(k, 0.5f);
        float forgotten = u.GetEffect("SPELL_FORGETFULNESS") is { } fe ? Math.Clamp((float)fe.Value, 0f, 1f) : 0f;
        if (shoots && u.HasEffect("SPELL_FORGETFULNESS"))
            k = X87.Mul(X87.Mul(X87.Add(X87.Sub(1f, forgotten), 1f), 0.5f), k);
        // 00bfb6e6..00bfb725 (not for the think's own unit): ((clamp(atb, 0, 1) · 0.1f + 1) − 0.05f) · k; 00bfb740..00bfb763:
        // (FILD mana · 0.1f FIDIV max + 1) · k — chopped.
        if (atbTerm)
        {
            float atb = Math.Max(0f, Math.Min((float)u.Atb, 1f));
            k = X87.Mul(X87.Sub(X87.Add(X87.Mul(atb, 0.1f), 1f), 0.05f), k);
        }
        if (u.MaxMana > 0) k = X87.Mul(X87.Add(X87.Div(X87.Mul(u.Mana, 0.1f), u.MaxMana), 1f), k);
        var (max1, left1, max2, left2) = b.AiCharges(u);
        if (max1 > 0) k = X87.Mul(X87.Add(X87.Div(X87.Mul(left1, 0.1f), max1), 1f), k);
        if (max2 > 0) k = X87.Mul(X87.Add(X87.Div(X87.Mul(left2, 0.1f), max2), 1f), k);
        k = X87.Mul(X87.Add(X87.Mul(b.AiRuneShare(u), 0.1f), 1f), k);
        if (!u.IsWarMachine && u.RetaliationsLeft > 0 && forgotten < 1f && !u.Has(Ab.RangedRetaliate)) k = X87.Mul(k, 1.1f);
        return k < 0f ? 0f : k > 13f ? 13f : k;
    }

    /// <summary>FUN_004e4920: remaining turns of the first of Blind, Frozen, Sabotage, Sleeping Strike, else Seduce; 0 without.</summary>
    static readonly string[] DisablingEffects = { "SPELL_BLIND", H5.Combat.Fx.Frozen, H5.Combat.Fx.Sabotaged, H5.Combat.Fx.Sleep, H5.Combat.Fx.Seduced };

    static float DisabledTime(Unit u)
    {
        foreach (var id in DisablingEffects)
            if (u.GetEffect(id) is { } e) return (float)e.Remaining;
        return 0f;
    }

    /// <summary>
    /// FUN_00bfb880: trunc(F · trunc((max + min) · count · 0.5)), F = <see cref="ContactFactor"/> (FUN_00bfa280); with the
    /// value's chance-to-act table (value +0x90, alive) then trunc((float)dmg · multiplier) (00bfb8ff..00bfb93a, FUN_00a314c0:
    /// 1.0 for a stack without a record).
    /// </summary>
    internal static int ExpectedDamage(Battle b, Unit u, Contact m, ChanceToAct? chance = null)
    {
        var (min, max) = b.DamageRangeOf(u);
        // 00bfb880: (vf 0x1f0 + vf 0x1ec) FIMUL count, FMUL 0.5, FISTP; FUN_00bfa280 FIMUL raw, FISTP — chopped.
        int raw = X87.Fist(X87.Mul(X87.Mul(X87.Add((float)max, (float)min), u.Count), 0.5f));
        int dmg = X87.Fist(X87.Mul(ContactFactor(b, u, m), raw));
        if (chance != null) dmg = (int)X87.Mul(dmg, chance.Of(u));
        return dmg;
    }

    /// <summary>
    /// Whether <paramref name="u"/> is accumulated into the half of army <paramref name="side"/> (FUN_00bfbe50,
    /// 00bfbf18..00bfbfeb). Hypnotize (effect 0x14): rem = the effect's remaining time (+0x1c, game ticks), next = the unit's
    /// time to its next turn (vf 0x180), compared unsigned; an own stack is left out while rem &gt; next (it would act still
    /// hypnotized), an enemy stack while rem &lt; next (the spell ends before it acts). Berserk (effect 0x12): t = the berserk
    /// target (FUN_00bbbbc0(1), <see cref="Battle.BerserkTarget"/>); an own berserker is left out when t belongs to the side,
    /// an enemy one when it has no target or t belongs to the side. Then the unit counts when the side owns it (vf 0xc) or
    /// controls it (vf 0x18 = 008a08d0: the opposing army under effect 0x14 or Seduce 0x148, else the owner;
    /// <see cref="Battle.Controller"/>). Seduce has no timing rule: a seduced stack counts for both armies.
    /// Tick mapping: the engine's effect Remaining is in turns of an initiative-10 stack, so rem = floor(Remaining ·
    /// ATBBaseTime / 10) (as <see cref="Battle.TimeToNextTurn"/> scales the expiries), next = <see cref="Battle.TimeToNextTurn"/>.
    /// </summary>
    internal static bool CountsFor(Battle b, Unit u, int side)
    {
        int owner = u.Side;
        if (u.GetEffect("SPELL_HYPNOTIZE") is { } h)
        {
            uint rem = RemainingTicks(b, h), next = b.TimeToNextTurn(u);
            if (owner == side ? rem > next : rem < next) return false;
        }
        if (u.HasEffect("SPELL_BERSERK"))
        {
            var t = b.BerserkTarget(u);
            if (owner == side ? t != null && t.Side == side : t == null || t.Side == side) return false;
        }
        return owner == side || b.Controller(u) == side;
    }

    /// <summary>An effect's remaining time in exe game ticks (effect +0x1c): Remaining · ATBBaseTime / 10, chopped; unlimited → max.</summary>
    internal static uint RemainingTicks(Battle b, Effect e)
    {
        if (double.IsPositiveInfinity(e.Remaining)) return uint.MaxValue;
        double t = Math.Floor(Math.Max(0, e.Remaining) * (b.AtbBaseTime() / 10.0));
        return t >= uint.MaxValue ? uint.MaxValue : (uint)t;
    }

    /// <summary>
    /// FUN_00bfa280: 0.0 for a creature (vf 0 = 1) that neither flies (vf 0x190) nor shoots (vf 0x1e0) when the matrix has at
    /// least two stacks, some stack of another army exists (FUN_004b1810) and no stack of another army is in contact with it
    /// (FUN_004b1770: matrix [j][u] = 0 for every such j); otherwise 1.0.
    /// </summary>
    internal static float ContactFactor(Battle b, Unit u, Contact m)
    {
        if (u.Flying || b.CanShoot(u) || u.IsWarMachine || m.Count < 2) return 1f;
        int idx = m.IndexOf(u);
        if (idx < 0) return 1f;
        int others = 0, contacts = 0;
        for (int j = 0; j < m.Count; j++)
        {
            if (m.Units[j].Side == u.Side) continue;
            others++;
            if (m[j, idx]) contacts++;
        }
        return others != 0 && contacts == 0 ? 0f : 1f;
    }

    /// <summary>
    /// FUN_00bfb950, the shooter factor f of (2 − f)·damage: 1 for a war machine or with fewer than two stacks in the
    /// matrix; otherwise, over the stacks of other armies that cannot shoot, the share of their expected damage
    /// (<see cref="ExpectedDamage"/>) held by those in contact with the shooter (FUN_004b1660(e, u) = matrix [u][e]);
    /// 1 when that damage is 0.
    /// </summary>
    internal static float ShooterThreat(Battle b, Unit u, Contact m, ChanceToAct? chance = null)
    {
        if (u.IsWarMachine || m.Count < 2) return 1;
        int ui = m.IndexOf(u);
        int total = 0, threat = 0;
        for (int j = 0; j < m.Count; j++)
        {
            var e = m.Units[j];
            if (e.Side == u.Side || b.CanShoot(e)) continue;
            int w = ExpectedDamage(b, e, m, chance);   // FUN_00bfb950 calls FUN_00bfb880 with the same value
            total = unchecked(total + w);
            if (ui >= 0 && m[ui, j]) threat = unchecked(threat + w);
        }
        return total != 0 ? X87.Div(threat, total) : 1f;   // FILD threat, FIDIV total (chopped)
    }

    internal const string CatapultId = "WAR_MACHINE_CATAPULT";

    /// <summary>
    /// X of the hero part [1], FUN_0085b4a0(combat vf 0x18 = 00af8120: the arena-object manager +0x190, army): over its field
    /// objects (+0x54) of type 0 (CArenaMine, Land Mine), 3 (CArenaFirewall) and 5 (CArenaStorm) owned by the army (vf 0xc)
    /// and still active (vf 0x18(0, 0): a mine not triggered, a wall / storm not expired), the sum of vf 0x1c(0, 0, 0) =
    /// FUN_0097d600(the stored cast, no target, …): the field's spell damage — ours the field's stored damage.
    /// (Was: the hero's mean strike over the enemy stacks.)
    /// </summary>
    internal static int FieldDamage(Battle b, int side)
    {
        int sum = 0;
        foreach (var f in b.State.Fields)
            if (f.Side == side && f.Remaining > 0 && f.Kind is "MINE" or "FIREWALL" or "STORM") sum += (int)f.Damage;
        return sum;
    }
}

/// <summary>
/// The combat AI's contact matrix (exe FUN_004b23b0(army, 1), built by FUN_00bfb350 for the side being valued, kept at
/// value +0x44). Rows and columns are the stacks on the field; [v, u] = 1 when stack u can come into contact with v:
/// for each creature size s = 1, 2 (FUN_004b1b50 / FUN_004b1ff0 / FUN_004b1e20) a grid over the size-s positions
/// (indexed by the footprint's far corner, FUN_00b3f380 expands a cell c to c .. c + s − 1) is filled: obstacles and
/// non-creature objects blocked; the side's own stacks blocked and labelled over every position touching them; the
/// other stacks blocked and labelled on their cells (s = 1) or their far-corner position only (s = 2; the flag 1 of
/// FUN_004b23b0 makes them block). Free positions are flooded in 8 directions (FUN_004b1880 seeds in column order,
/// FUN_004b1c90 collects the labels bordering the region, the seed's own label excepted); in each region every stack
/// of size s gets [v, u] = 1 for every collected v. Last, two stacks next to each other get 1 (FUN_004b18f0 → FUN_00b3d3f0).
/// GAP-details: the unit vf 0xc4 cell flag (siege, army vf 0xac), the type-6 object rule of FUN_00b3d3f0 and whether
/// war machines are in the object list FUN_00af4450 (ours: they block like objects; they are not matrix stacks: the stacks are
/// FUN_00af55e0's, army vf 0x6c of both sides = creature interfaces only, traced 2026-12-17; was: war machines were stacks).
/// </summary>
public sealed class Contact
{
    public readonly List<Unit> Units;
    readonly bool[,] _m;
    Contact(List<Unit> units) { Units = units; _m = new bool[units.Count, units.Count]; }
    public int Count => Units.Count;
    public bool this[int v, int u] => _m[v, u];
    public int IndexOf(Unit u)
    {
        for (int i = 0; i < Units.Count; i++) if (Units[i].Id == u.Id) return i;
        return -1;
    }

    static readonly (int, int)[] Dirs = { (0, -1), (0, 1), (-1, 0), (1, 0), (1, -1), (1, 1), (-1, -1), (-1, 1) };

    public static Contact Build(Battle b, int side)
    {
        var s = b.State;
        // The matrix stacks are both armies' creature interfaces (004b2200 → FUN_00af55e0: army vf 0x6c of each side), so no
        // war machine, tower, hero or town building; the war machines' cells block like objects (GAP: their place in 00af4450).
        var c = new Contact(s.Living.Where(u => u.Kind == UnitKind.Creature).ToList());
        int n = c.Count, w = s.Width, h = s.Height;
        // Buffers shared by both sizes and all regions (cleared before reuse); the region is a list with membership flags.
        var idx = new short[w, h];
        var blocked = new bool[w, h];
        var visited = new bool[w, h];
        var region = new List<int>();
        var inRegion = new bool[n];
        var stack = new Stack<(int, int)>();
        for (int size = 1; size <= 2; size++)
        {
            Array.Clear(blocked);
            Array.Clear(visited);
            for (int x = 0; x < w; x++) for (int y = 0; y < h; y++) idx[x, y] = -1;
            void Mark(int cx, int cy, int label, int expand)
            {
                for (int dx = 0; dx < expand; dx++)
                for (int dy = 0; dy < expand; dy++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    blocked[x, y] = true;
                    idx[x, y] = (short)label;
                }
            }
            void MarkFootprint(Unit u, int label, int expand)
            {
                for (int dx = 0; dx < u.Size; dx++)
                for (int dy = 0; dy < u.Size; dy++) Mark(u.Pos.X + dx, u.Pos.Y + dy, label, expand);
            }
            foreach (var o in s.Obstacles) Mark(o.X, o.Y, -1, size);
            foreach (var o in s.Units) if (o.Alive && o.Kind != UnitKind.Creature) MarkFootprint(o, -1, size);
            for (int i = 0; i < n; i++)
            {
                var u = c.Units[i];
                bool own = u.Side == side;
                if (own || size < 2) MarkFootprint(u, i, own ? size : 1);
                else Mark(u.Pos.X + u.Size - 1, u.Pos.Y + u.Size - 1, i, 1);
            }
            for (int sx = 0; sx < w; sx++)
            for (int sy = 0; sy < h; sy++)
            {
                if (blocked[sx, sy] || visited[sx, sy]) continue;
                foreach (int r in region) inRegion[r] = false;
                region.Clear();
                visited[sx, sy] = true;
                stack.Push((sx, sy));
                while (stack.Count > 0)
                {
                    var (px, py) = stack.Pop();
                    foreach (var (dx, dy) in Dirs)
                    {
                        int x = px + dx, y = py + dy;
                        if (x < 0 || y < 0 || x >= w || y >= h || visited[x, y]) continue;
                        int l = idx[x, y];
                        if (l >= 0 && !inRegion[l]) { inRegion[l] = true; region.Add(l); }
                        if (!blocked[x, y]) { visited[x, y] = true; stack.Push((x, y)); }
                    }
                }
                foreach (int u in region)
                    if (c.Units[u].Size == size)
                        foreach (int v in region) c._m[v, u] = true;
            }
        }
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
            if (i != j && Battle.AreAdjacent(c.Units[i], c.Units[j])) c._m[j, i] = true;
        return c;
    }
}

/// <summary>
/// The think's "chance to action" table (exe: the object 00e6e420 that FUN_00a30920 builds at settings +0xb0 when
/// FUN_00a30e70 starts a think; the think's position values take it as value +0x90). FUN_00a30920 walks the combat unit
/// list (combat vf 0xfc → +0x20; ours: <see cref="BattleState.Units"/> order) over the living creatures (vf 0 = 1):
/// a stack of another army is appended to an entry list {stack, shoots (vf 0x1e0), its move flood unless it shoots};
/// a stack of the thinking army S is checked against the entries appended SO FAR (so only enemies earlier in the list):
/// a non-shooter E is skipped when its path cost to S's cell (FUN_00b5eb90 on the flood FUN_00b3f120 / FUN_00b5ebd0 from
/// E's cell; 0xffffff when not reached) is ≥ 2 · speed (vf 0x48; ours: <see cref="Battle.MoveSearch"/> over the stacks and
/// obstacles, a flyer the empty-board distance); else d = FUN_00a5c870(E, S, ranged = E shoots, roll mode 2 = (min + max) ·
/// count · 0.5, luck 1.0) — ours <see cref="Battle.ComputeDamage"/> with the mean roll — hp = S's health (vf 0x1dc), and
/// S's record (FUN_00a314c0) gets n += 1 and k += 1 when 0.9·d ≤ hp &lt; 1.5·d (x87, 00a30ab3..00a30ad6). Last, every record
/// with n &gt; 0: f = k / n, halved when S cannot shoot, multiplier = 1 − f. Stacks without a record keep 1.0.
/// A walker's flood never enters S's own cells (the stacks block it), so in practice only shooters and flyers count.
/// GAP-detail: whether removed (dead) stacks stay in the exe's unit list is not traced (ours: living stacks only).
/// </summary>
public sealed class ChanceToAct
{
    readonly Dictionary<int, float> _mult = new();

    /// <summary>The multiplier of a stack's expected damage (1.0 without a record).</summary>
    public float Of(Unit u) => _mult.TryGetValue(u.Id, out var m) ? m : 1f;

    /// <summary>Stacks with a record and their multipliers.</summary>
    public IReadOnlyDictionary<int, float> Multipliers => _mult;

    /// <summary>FUN_00a30920(army) for the thinking army <paramref name="side"/>.</summary>
    public static ChanceToAct Build(Battle b, int side)
    {
        var entries = new List<(Unit E, bool Shoots, Dictionary<Cell, int>? Flood)>();
        var recs = new List<(Unit S, int N, int K)>();
        foreach (var u in b.State.Units)
        {
            if (!u.Alive || u.IsObject || u.IsWarMachine) continue;
            if (u.Side != side)
            {
                if (entries.Any(x => x.E.Id == u.Id)) continue;
                bool sh = b.CanShoot(u);
                entries.Add((u, sh, sh || u.Flying ? null : b.MoveSearch(u, -1).Dist));
                continue;
            }
            foreach (var (e, shoots, flood) in entries)
            {
                if (!shoots && PathCost(b, e, flood, u.Pos) >= 2 * b.SpeedOf(e)) continue;
                int d = b.ComputeDamage(e, u, new Battle.Hit { Kind = shoots ? AttackKind.Ranged : AttackKind.Melee, FixedRoll = -1 }, ranged: shoots);
                double hp = (int)Math.Min(int.MaxValue, u.TotalHealth);
                int i = recs.FindIndex(r => r.S.Id == u.Id);
                if (i < 0) { recs.Add((u, 0, 0)); i = recs.Count - 1; }
                var r = recs[i];
                r.N++;
                if (!(hp < X87.Mul(d, 0.9f)) && hp < X87.Mul(d, 1.5f)) r.K++;
                recs[i] = r;
            }
        }
        var t = new ChanceToAct();
        foreach (var (s, n, k) in recs)
        {
            if (n <= 0) continue;
            float f = X87.Div((float)k, (float)n);
            if (!b.CanShoot(s)) f = X87.Mul(f, 0.5f);
            t._mult[s.Id] = X87.Sub(1f, f);
        }
        return t;
    }

    /// <summary>FUN_00b5eb90 on E's flood: the path cost to the anchor <paramref name="p"/>, 0xffffff when not reached.</summary>
    static int PathCost(Battle b, Unit e, Dictionary<Cell, int>? flood, Cell p)
    {
        if (flood != null) return flood.TryGetValue(p, out int c) ? c : 0xffffff;
        // A flyer's flood (FUN_00b3f120 with the flyer flag) is the empty board: every anchor of its size is reached.
        if (p.X < 0 || p.Y < 0 || p.X > b.State.Width - e.Size || p.Y > b.State.Height - e.Size) return 0xffffff;
        return Battle.MoveDistance(e.Pos, p);
    }
}
