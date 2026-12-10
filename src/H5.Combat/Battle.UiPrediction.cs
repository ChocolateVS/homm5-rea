using H5.Core.Data;

namespace H5.Combat;

/// <summary>
/// What the original shows when the player hovers an attack (exe 00a63020): the damage range,
/// kills range, number of strikes and whether / why the target will retaliate.
/// <see cref="RetaliateKey"/> is a CombatStrings id from RPGRoot (COMBAT_WILL_RETALIATE,
/// COMBAT_NO_SHOOTER_RETALIATE…), the text shown after the damage in the prediction box.
/// </summary>
public sealed record AttackPrediction(int MinDamage, int MaxDamage, int MinKills, int MaxKills, int Strikes,
    bool Retaliates, string RetaliateKey);

// Read-only queries for the combat screen's hover predictions. Nothing here changes the state.
public sealed partial class Battle
{
    /// <summary>
    /// Prediction for a melee attack from <paramref name="from"/> (null = current cell) or a shot.
    /// Damage per strike uses the creature's min and max roll with no luck (exe passes a 1.0 luck
    /// factor), kills per exe 00a6bd90, retaliation reasons in the order of exe 00a5fee0.
    /// </summary>
    public AttackPrediction? PredictAttack(int attackerId, int targetId, Cell? from, bool ranged)
    {
        var a = S.Unit(attackerId);
        var t = S.Unit(targetId);
        if (a == null || t == null || !a.Alive || !t.Alive) return null;

        int walked = 0;
        if (!ranged && from is { } f && f != a.Pos && PathTo(a.Id, f) is { } path) walked = path.Count;
        var (min, max) = DamageRangeOf(a);
        var kind = ranged ? AttackKind.Ranged : AttackKind.Melee;

        int strikes = ranged
            ? (a.IsWarMachine ? WarMachineShotsPerAction(a) : HasAbilityNow(a, Ab.DoubleShot) ? 2 : 1)
            : (HasAbilityNow(a, Ab.DoubleAttack) ? 2 : 1) + (a.HasEffect(H5.Combat.Fx.RuneBerserking) ? 1 : 0);   // FUN_008a0f90: Berserking +1
        // A Ballista (attacker vf 0x7c war machine, type +0x1c == 1) shows ALL its shots as one attack: 00a63020 multiplies each
        // target's min/max damage by its shots (vf 0x1c0 = FUN_00a75bf0) before the kills (00a635ba..00a635d8) and reports
        // attacks_count 1, so the plain COMBAT_PREDICTION_NORMAL_ATTACK format, never "x N" (00a637c7..00a637d3).
        bool ballista = ranged && a.IsWarMachine && a.CreatureId == "WAR_MACHINE_BALLISTA";
        int damageShots = ballista ? strikes : 1;
        if (ballista) strikes = 1;
        // The Hunters' double shot (ability 0x2c ELVES_DOUBLE_SHOT) is shown the same way: for a shot (attacker vf 0x1e0
        // and not the forced-melee argument: the byte at 00a63066 / 00a6306d) 00a6359f..00a635b8 doubles each target's min
        // and max damage after the perks and before the Ballista's shots, while the attack count (creature vf 0x1c0 =
        // 008a0f90) is 2 only for ability 8 ABILITY_DOUBLE_SHOT, which no shipped creature has — so the plain format, no "x 2".
        if (ranged && !a.IsWarMachine && strikes == 2) { damageShots = 2; strikes = 1; }

        // The exe sums the prediction over every target the attack pattern hits (00a63020 loops the target list
        // from FUN_00a62030), each with its share, the hero's per-target elemental extras (Cold Steel FUN_00a5c000,
        // Fiery Wrath FUN_00a5ed90, both called with the prediction flag) and Vorpal's +1 kill on the primary.
        int dMin = 0, dMax = 0, kMin = 0, kMax = 0, primaryKMin = 0;
        foreach (var (target, factor) in PredictionTargets(a, t, from, kind, walked, ranged))
        {
            bool primary = target.Id == t.Id;
            var hMin = new Hit { Kind = kind, CellsWalked = walked, FixedRoll = min, Secondary = !primary };
            var hMax = new Hit { Kind = kind, CellsWalked = walked, FixedRoll = max, Secondary = !primary };
            int lo = ComputeDamage(a, target, hMin, ranged), hi = ComputeDamage(a, target, hMax, ranged);
            if (hi < lo) (lo, hi) = (hi, lo);
            // ComputeDamage folds Vorpal Sword in as one extra creature's HP; the prediction shows it as +1 kill instead.
            bool vorpal = primary && !ranged && HasAbilityNow(a, Ab.Vorpal) && !target.IsWarMachine && !target.IsObject
                          && !target.Has("ABILITY_CRYSTAL_SCALES");
            // Axe of Slaughter (attacker ability 0x80): 00a63020 adds target count (vf 0x1d8) × RPGStats +0x238 per target
            // AFTER Cold Steel and Fiery Wrath, which are worked out on the blow without it (00a634fb..00a63540), and it
            // takes no part in the share. ComputeDamage has it inside its result: taken out here, added back below.
            int axe = !ranged && HasAbilityNow(a, Ab.AxeOfSlaughter) ? (int)Stats.Get("combat/Creatures/Inferno/AxeOfSlaughterDamageHits", 2) * target.Count : 0;
            lo -= axe; hi -= axe;
            if (vorpal) { lo = Math.Max(1, lo - MaxHealthOf(target)); hi = Math.Max(1, hi - MaxHealthOf(target)); }
            if (factor != 1) { lo = (int)(lo * (float)factor); hi = (int)(hi * (float)factor); }   // share truncated (exe 00a67bf3)
            // Cold Steel / Fiery Wrath, Axe of Slaughter, the Ballista's shots, then Arcane Armor and Blood Rage on the total
            // (00a634a1..00a6361a).
            lo = PredictedTargetDamage(a, target, lo, damageShots, axe); hi = PredictedTargetDamage(a, target, hi, damageShots, axe);
            int klo = KillsFor(lo, target), khi = KillsFor(hi, target);
            if (vorpal) { klo = Math.Min(target.Count, klo + 1); khi = Math.Min(target.Count, khi + 1); }
            // The Bombardier's Fireball (00a6361e..00a636a6 → 0085fc80): the damage and the kills of every stack in the
            // Fireball's area are added to this target's two damage figures and two kill counts, once (not per shot).
            if (ballista && primary)
            {
                var (splash, splashKills) = PredictedBombardierFireball(a, target);
                lo += splash; hi += splash;
                klo = Math.Min(target.Count, klo + splashKills); khi = Math.Min(target.Count, khi + splashKills);
            }
            // A phantom image (target effect 0x28 SPELL_PHANTOM) is shown as wholly killed, whatever the damage
            // (00a636ac..00a636bf: both kill counts become the stack's count, vf 0x1d8; any other target's are capped by it).
            if (target.IsClone) klo = khi = target.Count;
            dMin += lo; dMax += hi; kMin += klo; kMax += khi;
            if (primary) primaryKMin = klo;
        }

        string key;
        bool retaliates;
        // A target that dies even on the minimum roll cannot retaliate (exe 00a63020).
        if (primaryKMin * Math.Max(1, strikes) >= t.Count) { key = "COMBAT_NO_RETALIATE"; retaliates = false; }
        else (retaliates, key) = RetaliationReason(a, t, ranged);
        return new AttackPrediction(dMin, dMax, kMin, kMax, strikes, retaliates, key);
    }

    /// <summary>
    /// The Bombardier ballista's Fireball in the shot's prediction (exe 0085fc80, from 00a63020's per-target block):
    /// 0085f0f0 collects the stacks in the Fireball's area at the target with each one's spell damage (0097d600 on the
    /// base damage 00976b90 of spell 3 at the Bombardier's power, no rolls); of those that are not dead and pass
    /// 00a6af50 (on the field, seen by the shooter's side) the damage as the perk extras see a blow (00a5bbf0 with the
    /// clamp flag: Arcane Armor, Blood Rage, Last Stand, at most the stack's health) and its kills (00a6bd90) are summed —
    /// the shooter's own stacks in the area included.
    /// </summary>
    internal (int Damage, int Kills) PredictedBombardierFireball(Unit ballista, Unit target)
    {
        int l = Spec(HeroOf(ballista), "HERO_SPEC_BOMBARDIER");
        if (l < 0 || Db.Spell("SPELL_FIREBALL") is not { } fb) return (0, 0);
        var rng = S.Rng;
        ulong s0 = rng.S0, s1 = rng.S1, s2 = rng.S2, s3 = rng.S3;
        try
        {
            var cells = AreaCells("SPELL_FIREBALL", target.Pos);
            double dmg = SpellBaseDamage(fb, fb, Mastery.Expert, BombardierPower(l));
            int damage = 0, kills = 0;
            foreach (var v in S.Living.Where(u => !u.IsObject && !u.OffField && u.Cells().Any(cells.Contains)))
            {
                if (v.Side != ballista.Side && v.HasEffect(H5.Combat.Fx.Invisible)) continue;
                if (SpellDamageFinal(v, fb, dmg, ballista.Side, false, null) is not double d) continue;
                int x = PerkBasis(v, Math.Max(0, (int)Math.Floor(d)));
                damage += x;
                kills += KillsFor(x, v);
            }
            return (damage, kills);
        }
        finally { rng.S0 = s0; rng.S1 = s1; rng.S2 = s2; rng.S3 = s3; }
    }

    /// <summary>
    /// The units an attack would hit (primary first), computed without changing the battle: the attacker is
    /// placed at the strike cell only for the pattern query and the battle RNG is restored afterwards (Prismatic
    /// Breath's radius draws from it), so hovering never consumes random numbers.
    /// </summary>
    public IReadOnlyList<(Unit Unit, double Factor)> PredictionTargets(Unit a, Unit t, Cell? from, AttackKind kind, int walked, bool ranged)
    {
        var list = new List<(Unit, double)>();
        var savedPos = a.Pos;
        var rng = S.Rng;
        ulong s0 = rng.S0, s1 = rng.S1, s2 = rng.S2, s3 = rng.S3;
        try
        {
            if (!ranged && from is { } f) a.Pos = f;
            var all = StrikeTargets(a, t, new Hit { Kind = kind, CellsWalked = walked }, ranged, false);
            // Lightning Breath divides one roll among all its targets (Strike); the prediction shows each share.
            bool split = HasAbilityNow(a, Ab.LightningBreath) && kind != AttackKind.Retaliation;
            foreach (var (u, fct) in all.OrderBy(x => x.U.Id == t.Id ? 0 : 1)) list.Add((u, split ? fct / all.Count : fct));
        }
        finally
        {
            a.Pos = savedPos;
            rng.S0 = s0; rng.S1 = s1; rng.S2 = s2; rng.S3 = s3;
        }
        return list;
    }

    /// <summary>Creatures killed by <paramref name="damage"/> (exe 00a6bd90).</summary>
    public static int KillsFor(int damage, Unit t)
    {
        int hp = Math.Max(1, t.MaxHealthCache > 0 ? t.MaxHealthCache : t.BaseHealth);
        int k = damage / hp + (t.TopHealth <= damage % hp ? 1 : 0);
        return Math.Clamp(k, 0, t.Count);
    }

    /// <summary>The retaliation verdict and its CombatStrings id, in the order of exe 00a5fee0.</summary>
    (bool Will, string Key) RetaliationReason(Unit a, Unit t, bool ranged)
    {
        if (!t.Alive || t.IsWarMachine || t.IsObject) return (false, "COMBAT_NO_RETALIATE");
        if (a.HasEffect(H5.Combat.Fx.RuneBattleRage)) return (false, "COMBAT_NO_RETALIATE");
        if (HypnotizeBlocksRetaliation(t, a)) return (false, "COMBAT_NO_HYPNOTIZE_RETALIATE");
        if (t.HasEffect("SPELL_ABILITY_GATING")) return (false, "COMBAT_NO_GATING_RETALIATE");
        if (ranged && !(HasAbilityNow(t, "ABILITY_RANGED_RETALIATE") && t.MaxShots > 0))
            return (false, "COMBAT_NO_SHOOTER_RETALIATE");
        if (BerserkerRageBlocksRetaliation(a)) return (false, "COMBAT_NO_RETALIATE");   // exe 00a6005c
        if (t.GetEffect("SPELL_BLIND") is { Mastery: >= Mastery.Expert }) return (false, "COMBAT_NO_BLIND_RETALIATE");
        if (HasAbilityNow(a, Ab.NoEnemyRetaliation)) return (false, "COMBAT_NO_ENEMY_RETALIATE");
        if (a.HasEffect(H5.Combat.Fx.Invisible)) return (false, "COMBAT_NO_RETALIATE_TO_INVISIBLE");
        if (HasAbilityNow(a, Ab.FastAttack) && t.HasEffect("SPELL_SLOW")) return (false, "COMBAT_NO_RETALIATE_TO_FAST_ATTACKER");
        bool can = t.RetaliationsLeft > 0 && !t.HasEffect(H5.Combat.Fx.Sleep) && !t.HasEffect(H5.Combat.Fx.Stunned)
                   && !t.HasEffect(H5.Combat.Fx.Frozen);   // lesser Blind does not stop retaliation (only Expert, above)
        if (!can) return (false, "COMBAT_NO_RETALIATE");
        if (!ranged && t.Has("ABILITY_COWARDICE") && TotalHealthOf(a) > TotalHealthOf(t))
            return (false, "COMBAT_NO_RETALIATE_COVARDICE");
        return (true, "COMBAT_WILL_RETALIATE");
    }

    static long TotalHealthOf(Unit u) => u.TotalHealth;
}
