using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat;

// Physical attacks: melee, ranged, retaliation, attack patterns and on-hit creature abilities.
public sealed partial class Battle
{
    /// <summary>Context for one damage computation.</summary>
    public sealed class Hit
    {
        public AttackKind Kind;
        public int CellsWalked;
        public double Multiplier = 1;
        public double? FixedRoll;          // deterministic roll for previews/AI (null = random)
        public bool Secondary;             // splash/secondary target of a pattern attack
        public bool IgnoreDefence;
        public double? TotalRoll;          // the stack's base roll fixed by the caller (Lightning Breath's shared roll)
        public bool NoLuck;                // strike without a luck roll (FUN_00a673c0 flag param_5: helper strikes)
        public bool WardingArrows;         // a stack's own shot: Warding Arrows may proc on the target (FUN_00a5b000)
        public bool BattleDiveFinish;      // strike special 0x9b (SPELL_ABILITY_BATTLE_DIVE_FINISH)
        /// <summary>
        /// The exe's strike special (00a58de0 arg 4) for a traced <see cref="Multiplier"/>: the factor then enters the
        /// attacker stage at the exe's position (0x142 Incinerate, 0xb5 Lizard Bite, 0x9e / 0x9b / 0x15b / 0x159,
        /// 0x140 Leap, 0x14b Harpoon Strike). 0 = an untraced multiplier, applied first.
        /// </summary>
        public int Special;
    }

    // ------------------------------------------------------------------ commands

    string? DoAttack(AttackCmd c)
    {
        if (CheckActive(c, c.UnitId, out var u) is { } err) return err;
        var t = S.Unit(c.TargetId);
        if (t == null || !t.Alive || t.OffField || t.IsObject && t.Side == u.Side || IsSiegeTower(t)) return "invalid target";
        if (t.Id == u.Id) return "cannot attack self";
        if (Controller(t) == Controller(u) && !u.HasEffect("SPELL_BERSERK")) return "cannot attack own unit";
        if (t.HasEffect(H5.Combat.Fx.Invisible) && t.Side != u.Side) return "target is invisible";
        var from = c.From ?? u.Pos;
        if (from != u.Pos)
        {
            if (!CanMove(u)) return "unit cannot move";
            if (!Reachable(u).ContainsKey(from)) return "attack position not reachable";
        }
        if (!AdjacentAt(u, from, t)) return "target not adjacent to attack position";
        t = TauntRedirect(u, t, from);
        PerformMeleeAttack(u, t, from);
        EndAction(u.Id, 0);
        return null;
    }

    string? DoShoot(ShootCmd c)
    {
        if (CheckActive(c, c.UnitId, out var u) is { } err) return err;
        if (IsSiegeTower(u)) return DoTowerCommand(u, c.TargetId);
        var t = S.Unit(c.TargetId);
        if (t == null || !t.Alive || t.OffField || Controller(t) == Controller(u) || IsSiegeTower(t)) return "invalid target";
        if (t.HasEffect(H5.Combat.Fx.Invisible)) return "target is invisible";
        if (!CanShoot(u)) return "unit cannot shoot";
        if (EldritchProtected(u, t, ranged: true)) return "target is protected by an eldritch aura";   // exe FUN_00b3b330
        PerformRangedAttack(u, t);
        // Archer's Dream set: shooters lose 30% less ATB when shooting.
        double reset = !u.IsWarMachine && Specials.Pieces(HeroOf(u), Specials.Hunters) >= 2 ? Stats.Get("ArtifactsSetsEffectsConsts/Hunters_2_ShootersATBLessPercents", 30) / 100.0 : 0;
        EndAction(u.Id, reset);
        return null;
    }

    public bool CanShoot(Unit u)
    {
        if (u.MaxShots <= 0 || u.CreatureId is "WAR_MACHINE_FIRST_AID_TENT" or "WAR_MACHINE_AMMO_CART" or "WAR_MACHINE_CATAPULT") return false;
        // A war machine (vf 0x1e0 = 00a75a60): the Ballista (record type 1) needs a shot left (shots < 1 → no), with or
        // without an Ammo Cart beside it (beside one it spends none, 00a759b0).
        if (u.IsWarMachine) return u.CreatureId != "WAR_MACHINE_BALLISTA" || u.Shots >= 1;
        if (u.Shots <= 0 && !HasAmmoCart(u.Side)) return false;
        // Shooters cannot shoot while an enemy stands next to them (p.180).
        return !S.Living.Any(o => Controller(o) != Controller(u) && !o.IsObject && !o.IsWarMachine && AreAdjacent(u, o)
                                  && !o.HasEffect(H5.Combat.Fx.Invisible));
    }

    /// <summary>
    /// Shots a war machine fires in ONE action at the chosen target (exe FUN_00a75bf0, war machine vtable
    /// slot 0x1c0, looped by the attack routine FUN_00a65260 / catapult FUN_00b3bb50): 1, Triple Ballista
    /// (Triple Catapult) makes it 2, the Ballista (Catapult) perk adds 1, Ring of Machine Affinity adds 1.
    /// The player never gets extra actions — the extra shots are consecutive strikes.
    /// </summary>
    public int WarMachineShotsPerAction(Unit u)
    {
        var h = HeroOf(u);
        if (!h.Present) return 1;
        int n = 1;
        switch (u.CreatureId)
        {
            case "WAR_MACHINE_BALLISTA":
                if (h.HasPerk(Sk.TripleBallista)) n = 2;
                if (h.HasPerk(Sk.Ballista)) n++;
                break;
            case "WAR_MACHINE_CATAPULT":
                if (h.HasPerk("HERO_SKILL_TRIPLE_CATAPULT")) n = 2;
                if (h.HasPerk(Sk.Catapult)) n++;
                break;
            default:
                return 1;
        }
        if (HasMachineAffinityRing(h)) n++;
        return n;
    }

    /// <summary>Ring of Machine Affinity (hero vcall +0x314 in FUN_00a75bf0 / FUN_00977190 / FUN_008a4800).</summary>
    /// <summary>ArtifactEffect 0x5f.</summary>
    internal const string TreebornQuiver = "ARTIFACT_TREEBORN_QUIVER";
    static bool HasMachineAffinityRing(HeroState h) => h.Present && h.Artifacts.Contains("ARTIFACT_RING_OF_MACHINE_AFFINITY");

    // ------------------------------------------------------------------ melee

    void PerformMeleeAttack(Unit u, Unit t, Cell from)
    {
        var origin = u.Pos;
        int walked = 0;
        var path = new List<Cell>();
        if (from != u.Pos)
        {
            path = MoveUnit(u, from);
            walked = u.CellsWalked;
            if (!u.Alive) return;
        }
        else u.CellsWalked = 0;
        RideByAttack(u, path);
        if (!u.Alive || !t.Alive) return;
        RemoveEffect(u, H5.Combat.Fx.Invisible);

        bool preparation = t.HasEffect(PreparationEffect) && AreAdjacent(u, t);   // exe FUN_00a64e90 (effect 0x11e)
        bool retaliated = false;
        if (preparation && CanRetaliate(t, u, ignoreNoRetaliation: true))
        {
            Retaliate(t, u);
            retaliated = true;
        }
        if (preparation) RemoveEffect(t, PreparationEffect);   // spent by the first strike it answers (exe 00a64fa0)
        if (!u.Alive) return;

        RuneOfMagicControlSteal(u, t);   // exe FUN_00a65260 @ 00a65646, before the strike loop
        HowlOnAttack(u, t);              // exe FUN_00a65260 @ 00a65653, right after it
        var hit = new Hit { Kind = AttackKind.Melee, CellsWalked = walked };
        // Strikes per action (creature vtable slot 0x1c0 = FUN_008a0f90): 1, Double Attack 2, Rune of Berserking +1.
        int strikes = 1;
        if (HasAbilityNow(u, Ab.DoubleAttack)) strikes = 2;
        if (u.HasEffect(H5.Combat.Fx.RuneBerserking)) strikes += 1;
        bool runeBattleRage = u.HasEffect(H5.Combat.Fx.RuneBattleRage);
        bool stunned = false;
        int killedTotal = 0;
        // Targets that flee from melee (Cowardice / Manoeuvre) react inside the hit that would be retaliated (exe
        // FUN_00a629b0 → FUN_00a5d790, before the retaliation and before any further strike of the attack).
        bool fleeingTarget = HasAbilityNow(t, Ab.Cowardice) || HasAbilityNow(t, Ab.Maneure);
        bool fled = false;
        // The retaliation verdict is taken before the blow (exe FUN_00a5fee0), so an Expert-blinded target stays silent
        // even though the hit removes its blindness.
        bool noRetBase = HasAbilityNow(u, Ab.NoEnemyRetaliation) || runeBattleRage
                         || t.GetEffect("SPELL_BLIND") is { Mastery: >= Mastery.Expert };
        for (int i = 0; i < strikes && u.Alive && t.Alive; i++)
        {
            var r = Strike(u, t, hit, pattern: true, extraAdjacentAll: runeBattleRage);
            stunned |= r.Stunned;
            killedTotal += r.Killed;
            if (u.Alive) StrikeHelpers(u, t, retaliation: false);   // Lizard Bite / Pack Hunter after each strike (exe FUN_00a64830)
            // Retaliation follows the strike that allows it, inside the strike loop (exe FUN_00a65260 → FUN_00a64e90 →
            // FUN_00a646b0): a double attack is answered after its first blow.
            if (u.Alive && t.Alive && !noRetBase && !r.Stunned
                && !(preparation && retaliated && !HasAbilityNow(t, Ab.UnlimitedRetaliation)) && CanRetaliate(t, u))
            {
                // A would-be retaliator with Cowardice runs instead; one that can't move retaliates normally. Manoeuvre
                // runs and then answers (exe FUN_00a629b0: a shot from the new place, or a blow while still adjacent).
                if (fleeingTarget && !HasAbilityNow(t, Ab.Cowardice))
                {
                    if (ManoeuvreRun(u, t, out fled)) { Retaliate(t, u); retaliated = true; }
                    if (fled) break;
                }
                else
                {
                    if (fleeingTarget && (fled = ReactiveRetreat(u, t)))
                        break;
                    Retaliate(t, u);
                    retaliated = true;
                }
            }
            // Assault (Brutality): after the first strike, a proc adds one more strike to the loop (FUN_00a65260).
            if (i == 0 && HasAbilityNow(u, Ab.Brutality) && t.Alive && u.Alive
                && ProcRoll(u, t, Stats.Get("combat/Creatures/Stronghold/Brutality_ProcFactor", 1), soldiersLuckDoubles: true))
            {
                Emit(new AbilityTriggered(u.Id, Ab.Brutality, t.Id));
                strikes++;
            }
            // Cleave: checked after the FIRST strike only; if it killed at least one creature the strike loop gets one
            // more full iteration (pattern attack, retaliation rules as usual) — exe FUN_00a65260 (HasAbility(0x63) at
            // 00a657e2 inside `if (strike == 0)`, loop count and last index both +1).
            if (i == 0 && r.Killed > 0 && HasAbilityNow(u, Ab.Cleave) && t.Alive && u.Alive)
            {
                Emit(new AbilityTriggered(u.Id, Ab.Cleave, t.Id));
                strikes++;
            }
        }
        // Rune of Berserking is spent by the attack unless the first blow already killed the target (p.192).
        if (u.HasEffect(H5.Combat.Fx.RuneBerserking) && t.Alive) RemoveEffect(u, H5.Combat.Fx.RuneBerserking);
        if (runeBattleRage) RemoveEffect(u, H5.Combat.Fx.RuneBattleRage);

        PowerfulBlowFollowUp(u, t, melee: true);
        if (!runeBattleRage) RetaliationStrikeTrigger(u, t);   // exe 00a655a2: not when the attacker had Rune of Battlerage

        // Strike and Return (p.181): not while held by Entangling Roots (exe FUN_00a65260 at 00a65924 checks
        // SPELL_ABILITY_ENTANGLING_ROOTS before walking back). The stack walks the approach path back (00a65934..00a6594a:
        // FUN_00a66050 with its reverse flag 1 — FUN_00a68aa0 reverses the path in place — and its forced flag 0), so the
        // move's fields, moat and Corrupted Soil act on the way back, and so does Ride-by Attack.
        if (u.Alive && HasAbilityNow(u, Ab.StrikeAndReturn) && origin != u.Pos && !IsEntangled(u) && Fits(u, origin))
        {
            Emit(new AbilityTriggered(u.Id, Ab.StrikeAndReturn));
            var back = new List<Cell>(path);
            back.Reverse();
            RideByAttack(u, MoveAlong(u, back));
        }
    }

    bool CanRetaliate(Unit t, Unit attacker, bool ignoreNoRetaliation = false, bool ranged = false)
    {
        if (!t.Alive || !attacker.Alive || t.IsWarMachine || t.IsObject) return false;
        if (t.RetaliationsLeft <= 0) return false;
        if (!ranged && !AreAdjacent(t, attacker)) return false;
        if (!ignoreNoRetaliation && HasAbilityNow(attacker, Ab.NoEnemyRetaliation)) return false;
        if (t.HasEffect(H5.Combat.Fx.Sleep) || t.HasEffect(H5.Combat.Fx.Stunned) || t.HasEffect(H5.Combat.Fx.Frozen)) return false;
        if (HypnotizeBlocksRetaliation(t, attacker)) return false;
        // Only Expert Blind stops retaliation (exe FUN_00a5fee0: blind effect level > 2; manual p.186).
        if (t.GetEffect("SPELL_BLIND") is { Mastery: >= Mastery.Expert }) return false;
        if (t.HasEffect(GatedEffect)) return false;   // exe FUN_00a5fee0: "COMBAT_NO_GATING_RETALIATE"
        if (attacker.HasEffect(H5.Combat.Fx.Invisible)) return false;
        if (BerserkerRageBlocksRetaliation(attacker)) return false;   // exe 00a5fee0 @ 00a6005c
        if (HasAbilityNow(attacker, Ab.FastAttack) && t.HasEffect("SPELL_SLOW")) return false;    // Swift Attack (p.181)
        return true;
    }

    void Retaliate(Unit t, Unit attacker)
    {
        if (t.RetaliationsLeft != int.MaxValue) t.RetaliationsLeft--;
        var hit = new Hit { Kind = AttackKind.Retaliation };   // Battle Frenzy: ComputeDamage multiplies FrenzyStacks times
        // exe FUN_00a646b0: a retaliator with ABILITY_MANEURE (0x6e) that can shoot (vf 0x1e0) answers with the ranged flag.
        bool shot = HasAbilityNow(t, Ab.Maneure) && CanShoot(t);
        if (shot) SpendShots(t);
        Strike(t, attacker, hit, pattern: true, rangedRetaliation: shot);
        if (t.Alive) StrikeHelpers(t, attacker, retaliation: true);   // Pack Hunter after a retaliation (exe FUN_00a646b0)
        if (HasAbilityNow(t, Ab.BattleFrenzy))
        {
            t.FrenzyMultiplier *= Stats.Get("combat/Creatures/Haven/BattleFrenzyBoostFactor", 1.5);   // p.172
            t.FrenzyStacks++;
        }
    }

    // ------------------------------------------------------------------ ranged

    void PerformRangedAttack(Unit u, Unit t)
    {
        RemoveEffect(u, H5.Combat.Fx.Invisible);
        RuneOfMagicControlSteal(u, t);   // exe FUN_00a65260 @ 00a65646, before the strike loop
        HowlOnAttack(u, t);              // exe FUN_00a65260 @ 00a65653, right after it
        // Strikes per action (vtable slot 0x1c0): perks/ring for the Ballista (00a75bf0); a creature's shot (008a0f90) is
        // struck twice only with ability 8 ABILITY_DOUBLE_SHOT, which no shipped creature has. The Hunters' double shot
        // (0x2c ABILITY_ELVES_DOUBLE_SHOT) is ONE strike with two missiles: see Strike.
        int shots = u.IsWarMachine ? WarMachineShotsPerAction(u) : HasAbilityNow(u, "ABILITY_DOUBLE_SHOT") ? 2 : 1;
        // Ranged Retaliation (succubi, p.179). exe FUN_00a5fee0: a shot is answered only by a creature with
        // RANGED_RETALIATE that can shoot, and then every other retaliation rule applies (Hypnotize, Gating, Expert
        // Blind, No Enemy Retaliation, invisible attacker, Swift Attack vs Slow, sleep/stun/freeze) — only the
        // adjacency test is skipped. As for melee, the verdict is taken before the blow (a shot that removes an
        // Expert Blind is still not answered).
        bool rangedRetaliation = HasAbilityNow(t, Ab.RangedRetaliate) && CanShoot(t) && !u.IsObject
                                 && CanRetaliate(t, u, ranged: true);
        // The strike loop (00a65260 → 00a64e90 → 00a64830) never tests the shots left: a Ballista down to its last shot
        // still fires every strike of the action (its count going below 0, 00a759b0); only the next action's
        // CanShoot (vf 0x1e0) refuses.
        for (int i = 0; i < shots && u.Alive && t.Alive; i++)
        {
            SpendShots(u);
            var hit = new Hit { Kind = AttackKind.Ranged, WardingArrows = true };
            var r = Strike(u, t, hit, pattern: true);
            if (u.IsWarMachine && u.Alive && t.Alive) SpecBallistaShot(u, t);
            if (u.IsWarMachine && u.Alive && t.Alive && HeroOf(u).HasPerk("HERO_SKILL_IMBUE_BALLISTA")) ImbuedCast(HeroOf(u), t);
            if (u.IsWarMachine && u.Alive)
            {
                if (HeroOf(u).HasPerk("HERO_SKILL_WILDFIRE") && t.Alive)
                    DealPerkElementalDamage(t, 50, "SPELL_FIREBALL", u.Id, "FLAMING_ARROWS");   // exe FUN_00a5ed90 (Wildfire 0x82) → 0097d740, ECX=5
            }
        }
        if (rangedRetaliation && t.Alive && u.Alive && t.RetaliationsLeft > 0 && CanShoot(t))
        {
            if (t.RetaliationsLeft != int.MaxValue) t.RetaliationsLeft--;
            SpendShots(t);
            Strike(t, u, new Hit { Kind = AttackKind.Retaliation }, pattern: true, rangedRetaliation: true);
        }
        // No Powerful Blow follow-up after a shot: the exe tests SPELL_EFFECT_POWERFULL_BLOW (0x131) only in the melee
        // attack routine FUN_00a65260 (00a65630, follow-up 00a65ad3); the ranged routine FUN_00a63020 has no such test.
    }

    /// <summary>
    /// A creature's shot spends one shot per missile (exe 00a64980: unit vf 0x214 = 008a0ab0 once per missile record,
    /// not below 0, nothing with an ammo cart) — two for the Hunters' double shot (0x2c forces two records).
    /// Nothing either while the stack's hero wears the Treeborn Quiver: 008a0ab0 skips the spending when the side's
    /// hero has vf 0x320 (00b5ac00, hero +0x244) above 0, the worn count of artifact 0x5f (00b5a410 case 0x5f).
    /// <para>A war machine has its own vf 0x214 (vtable 00e70594 → 00a759b0), called from the same place: only type 1
    /// (the Ballista, +0x1c of its record) spends, one shot per missile, under the same two conditions — no shot with
    /// an Ammo Cart on its side (side vf 0xfc(4)) or under a hero wearing the Quiver. Ours spent the Ballista's shots
    /// beside an Ammo Cart, so it ran dry once the cart was destroyed.</para>
    /// </summary>
    void SpendShots(Unit u)
    {
        if (u.IsWarMachine && u.CreatureId != "WAR_MACHINE_BALLISTA") return;
        if (HasAmmoCart(u.Side)) return;
        if (HeroOf(u) is { Present: true } h && h.Artifacts.Contains(TreebornQuiver)) return;
        if (u.IsWarMachine) { u.Shots--; return; }   // 00a759b0: −1, no floor
        u.Shots = Math.Max(0, u.Shots - (HasAbilityNow(u, Ab.DoubleShot) ? 2 : 1));
    }

    // ------------------------------------------------------------------ strike resolution

    public readonly record struct StrikeResult(int Damage, int Killed, bool Stunned);

    /// <summary>One blow (with its attack pattern) from attacker to target, including luck and on-hit effects.</summary>
    StrikeResult Strike(Unit a, Unit t, Hit hit, bool pattern, bool extraAdjacentAll = false, bool rangedRetaliation = false)
    {
        bool ranged = hit.Kind == AttackKind.Ranged || rangedRetaliation;
        Emit(new AttackStarted(a.Id, t.Id, hit.Kind, Special: hit.Special));
        int targetHpBefore = t.TotalHealth;

        // Luck: rolled once per attack before the target loop, while the damage roll is
        // repeated for every target (exe 00a673c0; the Hunters' second arrow rolls its own, see the loop).
        double luckMult = hit.NoLuck ? 1 : RollLuck(a);

        var targets = pattern ? StrikeTargets(a, t, hit, ranged, extraAdjacentAll) : new List<(Unit U, double Factor)> { (t, 1) };
        // Chain Shot (exe 00a6748a → FUN_00a64ad0): a shot's targets are the chain instead, each with its share of ONE roll.
        List<double>? chainRolls = null;
        if (ranged && HasAbilityNow(a, Ab.ChainShot))
        {
            targets = ChainShotTargets(a, t).Select(u => (u, 1.0)).ToList();
            chainRolls = ChainShotRolls(a, t, hit, targets.Select(x => x.U).ToList());
        }
        // The striker's rage (exe 00a67700..00a6773a): MeleeAtackRP / RangedAttackRP as its own action, on every strike that is
        // not a retaliation — after the Chain Shot branch (00a6748a), which returns without it.
        else if (hit.Kind != AttackKind.Retaliation) RageEvent(a, ranged ? "RangedAttackRP" : "MeleeAtackRP", action: true);
        // Lightning Breath (exe 00a67b2c–00a67ba5): outside retaliations ONE base roll is divided by the number of
        // targets (the main target included) and every target is struck with that share.
        double? sharedRoll = null;
        if (pattern && HasAbilityNow(a, Ab.LightningBreath) && hit.Kind != AttackKind.Retaliation && targets.Count > 0)
            sharedRoll = X87.Div((float)BaseDamageRoll(a, t, hit, ranged), targets.Count);   // 00a67b6c: FILD n, FDIVR roll, chopped

        // The Hunters' double shot (exe 00a673c0 @ 00a67665): a shot by a stack with ability 0x2c ELVES_DOUBLE_SHOT puts
        // its target into the strike's target list once more (00a68e50, share 1.0) — one strike, one ATTACK_START, the
        // target struck twice, each time at its own missile's arrival. Not a Chain Shot (that branch returned earlier).
        bool doubleShot = ranged && chainRolls == null && HasAbilityNow(a, Ab.DoubleShot);
        if (doubleShot) targets.Add((t, 1));

        int primaryDamage = 0, primaryKilled = 0;
        bool stunned = false;
        BeginMoment();   // the strike's targets are hit at one time (deaths share it: Unit.DiedOrder)
        try {
        for (int ti = 0; ti < targets.Count; ti++)
        {
            var (target, factor) = targets[ti];
            // Every target after the first gets a luck roll of its own when the striker has 0x2c (00a6782e..00a67870:
            // ability test only, skipped for the no-luck strike type) — before the test for a dead target, so the
            // second arrow rolls (and shows) its luck even when the first one killed.
            if (ti != 0 && !hit.NoLuck && HasAbilityNow(a, Ab.DoubleShot))
                luckMult = RollLuck(a);
            if (!target.Alive)
            {
                if (doubleShot && ti == targets.Count - 1 && target.Id == t.Id && primaryKilled > 0) SecondArrowOnTheFallen(a, target, hit, luckMult, targetHpBefore);
                continue;
            }
            bool primary = target.Id == t.Id;
            if (IncorporealMiss(a, target, ranged))
            {
                Emit(new Missed(a.Id, target.Id, "incorporeal"));
                continue;
            }
            if (EldritchProtected(a, target, ranged))
            {
                Emit(new Missed(a.Id, target.Id, "eldritch_aura"));
                continue;
            }
            var h = new Hit
            {
                Kind = hit.Kind == AttackKind.Retaliation && ranged ? AttackKind.Retaliation : hit.Kind,
                CellsWalked = hit.CellsWalked, Multiplier = hit.Multiplier, Secondary = !primary,
                FixedRoll = hit.FixedRoll, IgnoreDefence = hit.IgnoreDefence, TotalRoll = chainRolls?[ti] ?? sharedRoll ?? hit.TotalRoll,
            };
            if (h.TotalRoll == null && HasAbilityNow(a, Ab.StormStrike)) h.TotalRoll = BaseDamageRoll(a, target, h, ranged);
            stormStrikeHit = (h.TotalRoll ?? 0, luckMult, h.Kind);   // exe 00a68348: Storm Strike reuses this roll and luck
            int dmg = ComputeDamage(a, target, h, ranged, luckMult);
            int blow = dmg;   // the blow from 00a5c790, before the pattern share and Deadly Strike (Life Drain's term)
            // The pattern share is applied to the already truncated damage and truncated again (exe 00a67bf3: FILD, FMUL
            // float, FISTP under chop — the chopped product, not C#'s round-to-nearest float product).
            if (factor != 1) dmg = (int)X87.Mul(dmg, (float)factor);
            int hpBefore = target.TotalHealth;
            int killed;
            // The perk extras' basis (exe FUN_00a5bbf0 and its inline copies): the blow after the target's Arcane Armor share,
            // Blood Rage absorption, Last Stand and its health — taken before the blow lands (00a67c62 / 00a67c77).
            int basis = PerkBasis(target, dmg);
            // Deadly Strike (exe FUN_00a5bf60, from the strike loop 00a67c26): on any strike against a target without
            // Crystal Scales whose blow would kill fewer than half its creatures, a 25 % roll (attacker's second roll
            // applies) replaces the blow with exactly half the stack (pre-hit count / 2); incorporeal targets count as
            // fully killed for the check, so they're never struck down this way.
            int deadly = DeadlyStrikeKills(a, target, basis);
            // Deadly Strike drops the blow (00a67c33: the damage becomes 0, so the extras below get 0 too).
            if (deadly > 0) basis = 0;
            // The struck stack's rage (00a67e51..00a67e88): RecevieMeleeAttackRP / ReceiveRangedAttackRP, not an action.
            RageEvent(target, ranged ? "ReceiveRangedAttackRP" : "RecevieMeleeAttackRP");
            if (deadly > 0)
            {
                // The half-stack goes through the damage queue as a kill count (00a67fb0 → flush 008d7f40 → kills path
                // 00a61530): n · one creature's health, dealt whole; the shield pool and the rage are spent on it.
                Emit(new AbilityTriggered(a.Id, Ab.DeadlyStrike, target.Id));
                killed = DealDamage(target, deadly * target.MaxHealthCache, a.Id, AttackKind.Ability, Ab.DeadlyStrike, RageAbsorb.SpendOnly);
                dmg = hpBefore - target.TotalHealth;
            }
            else
                killed = DealDamage(target, dmg, a.Id, ranged ? AttackKind.Ranged : hit.Kind, null);
            a.Frags += killed * target.Tier;
            if (primary) { primaryDamage = dmg; primaryKilled = killed; }
            AfterHitOnTarget(a, target, hit, ranged, dmg, basis, killed, primary, hpBefore, targetHpBefore, ref stunned, primary ? Math.Min(blow, hpBefore) : 0);
            if (primary) OnHitExtras(a, target, !ranged, hit.Kind == AttackKind.Retaliation, dmg);
            // Warding Arrows: -0.2 ATB on shot (p.181).
            // exe FUN_00a5b000, in the target loop after the on-hit effects (00a608d0): every arrow that lands,
            // ATB = max(0, ATB − clamp(WardingArrowsATBAffect, 0, 1)). The routine has no test of the target's life
            // (the strike's damage is still in its queue there): the roll is also made for a shot that kills.
            if (hit.WardingArrows && primary) WardingArrows(a, target, targetHpBefore);
            if (!a.Alive) break;
        }
        } finally { EndMoment(); }
        if (!hit.BattleDiveFinish) MarkOfTheDamnedTrigger(a);   // exe FUN_00a673c0 (00a68686): after every strike, not 0x9b
        return new StrikeResult(primaryDamage, primaryKilled, stunned);
    }

    /// <summary>
    /// The striker's luck roll (exe unit vf 0x1d0 = FUN_008a3ef0): Nature's Luck (0x7c) of the stack's own army hero
    /// (vf 0xc → vf 0xc) and Absolute Protection (0xa7) of the ENEMY army's hero (vf 0x10 → vf 0xc) — whatever the strike
    /// hits, so one roll serves every victim of a Scatter Shot (the engine took the target's hero).
    /// </summary>
    internal double RollLuck(Unit a)
    {
        if (a.IsWarMachine) return 1;
        int luck = LuckOf(a);
        var ah = HeroOf(a); var th = Enemy(a.Side);
        bool absoluteProt = th.HasPerk(Sk.AbsoluteProtection) && !ah.HasPerk(Sk.NaturesLuck);
        bool naturesLuck = ah.HasPerk(Sk.NaturesLuck) && !th.HasPerk(Sk.AbsoluteProtection);
        double goodMult = Stats.Get("combat/LuckAndMorale/GoodLuck_DamageMultiplier", 2);
        if (ah.HasPerk(Sk.ElvenLuck)) goodMult = Stats.Get("combat/HeroSkills/Ranger/ElvenLuck_DamageMultiplier", 2.25);
        double badMult = Stats.Get("combat/LuckAndMorale/BadLuck_DamageMultiplier", 0.5);
        if (naturesLuck) { Emit(new LuckProc(a.Id, true)); return goodMult; }
        // Luck is clamped to [-5, 5]; chance = 10% per point against a 0..99 roll (exe 00a6b820, 00a5a170).
        luck = Math.Clamp(luck, -5, 5);
        double result = 1;
        if (luck > 0 && RollPercent(luck * 10)) result = goodMult;
        else if (luck < 0 && RollPercent(-luck * 10)) result = badMult;
        // Absolute Protection (exe 008a3ef0): a good roll becomes normal, anything else is bad luck.
        if (absoluteProt) result = result > 1 ? 1 : badMult;
        if (result > 1) Emit(new LuckProc(a.Id, true));
        else if (result < 1) Emit(new LuckProc(a.Id, false));
        return result;
    }

    /// <summary>The engine's generic "combat ability roll": succeeds when rand(0..99) &lt; chance (exe 00a5a170).</summary>
    bool RollPercent(int chance) => chance >= 100 || chance > 0 && S.Rng.Next(101) < chance;   // rand(0,100) is inclusive (exe 008c04c0)

    /// <summary>
    /// Warding Arrows (exe FUN_00a5b000): a shot (not strike type 0x5e) by a stack with ability 0x2d rolls
    /// WardingArrows_ProcFactor against the target and takes clamp(WardingArrowsATBAffect, 0, 1) off its ATB, not below 0.
    /// The routine does not ask whether the target lives: it runs inside the strike's target loop, where the damage is
    /// still queued, so the roll is made (and the ATB written, the ability logged) for an arrow that kills too.
    /// </summary>
    void WardingArrows(Unit a, Unit target, int targetHpBefore)
    {
        if (!HasAbilityNow(a, Ab.WardingArrows)
            || !ProcRoll(a, target, Stats.Get("combat/Creatures/Sylvan/WardingArrows_ProcFactor", 1), targetHpBefore)) return;
        Emit(new AbilityTriggered(a.Id, Ab.WardingArrows, target.Id));
        double atb = Math.Max(0, GetAtb(target.Id) - Math.Clamp(Stats.Get("combat/Creatures/Sylvan/WardingArrowsATBAffect", 0.2), 0, 1));
        if (target.Alive)
        {
            SetAtb(target.Id, atb);
            RageEvent(target, "ReceiveBashRP");   // 00a5b0d1..00a5b0e2
        }
        else target.Atb = atb;   // the fallen stack keeps the value; nothing to show
    }

    /// <summary>
    /// The second arrow of a double shot whose first arrow killed the target. The exe's strike (00a673c0) queues the
    /// damage of every target-list entry and deals it after the loop (the queue's vf 8 = 008d7f40, which drops the
    /// entries of a target that is dead by then), so the second entry still runs the loop body against the living
    /// target: the incorporeal test (00a5c1c0), the favoured-enemy roll (00a5ae40), the damage roll (00a597a0) and
    /// Warding Arrows (00a5b000). Ours deals the first arrow at once, so those rolls are made here and the entry's
    /// damage and log line are dropped as the flush drops them.
    /// The entry's other on-hit rolls (00a608d0) are not made here: the stacks with ability 0x2c have none of their own.
    /// </summary>
    void SecondArrowOnTheFallen(Unit a, Unit target, Hit hit, double luckMult, int targetHpBefore)
    {
        int events = _ev.Count;
        bool missed = IncorporealMiss(a, target, ranged: true);
        if (!missed)
            ComputeDamage(a, target, new Hit { Kind = hit.Kind, Multiplier = hit.Multiplier, FixedRoll = hit.FixedRoll, IgnoreDefence = hit.IgnoreDefence, TotalRoll = hit.TotalRoll },
                ranged: true, luckMult);
        _ev.RemoveRange(events, _ev.Count - events);   // the dropped entry's own texts
        if (!missed && hit.WardingArrows) WardingArrows(a, target, targetHpBefore);
    }

    bool IncorporealMiss(Unit a, Unit t, bool ranged) => IncorporealMiss(t);

    /// <summary>
    /// The incorporeal test FUN_00a5c1c0(source, target, estimate): never for an estimate; the target has ability 0x28
    /// (vf 0x28c — the dynamic test, Phantom copies and the Rune of Etherealness included) and CCombat vf 0x15c =
    /// FUN_00af2900 says miss. Its callers: the creature strikes (00a61c50, 00a673c0, 00a64ad0), the goblin throw
    /// (00b3bd40), the hero's strike (008cf270, before every other roll) and Fist of Wrath (0097d7b0: base spell 2, once
    /// its damage is not 0).
    /// 00af2900: CCombat +0xa8 = 1 always misses, 2 never (the ctors 00af7280 / 00afc100 write 0; no caller of its
    /// setter vf 0x154 = 00af7f10 was found, so it is 0 here). Counter +0xd0 (misses > 0, hits &lt; 0; one per battle, both
    /// sides): above 1 → a hit, counter = −1; below −1 → a miss, counter = 1; else the battle RNG's vf 0x10(100) (0..99,
    /// as a float) &lt; ChanceToMissToIncorporeal (RPGStats +0x26c) · 100.0f (00e182c0) misses, and the counter becomes
    /// (counter ≥ 1 ? counter : 0) + 1 on a miss, (counter ≤ −1 ? counter : 0) − 1 on a hit — so never three alike in a row,
    /// and the forced result starts the other run at one.
    /// </summary>
    internal bool IncorporealMiss(Unit t)
    {
        if (!t.Has(Ab.Incorporeal) && !t.HasEffect(H5.Combat.Fx.RuneEtherealness)) return false;
        int c = S.IncorporealStreak;
        if (c > 1) { S.IncorporealStreak = -1; return false; }
        if (c < -1) { S.IncorporealStreak = 1; return true; }
        float chance = X87.Mul((float)Stats.Get("combat/Creatures/Necropolis/ChanceToMissToIncorporeal", 0.5), 100f);
        bool miss = S.Rng.Next(100) < chance;
        S.IncorporealStreak = miss ? (c >= 1 ? c : 0) + 1 : (c <= -1 ? c : 0) - 1;
        return miss;
    }

    /// <summary>
    /// The stack's base damage roll (exe 00a597a0): with min == max it is Count*min; otherwise up to
    /// three creatures roll individually and larger stacks average three rolls: (r1+r2+r3)/3 * Count.
    /// Confusion (Forgetfulness) removes part of the stack from ranged attacks and retaliations.
    /// Under the game's x87 control word (<see cref="X87"/>): Forgetfulness keeps FISTP-chop((1 − v) · Count)
    /// (00a59809..00a59827), FILD Count · min (00a59888), the rolls add up chopped as floats (00a598d7 / 00a59909),
    /// and a large stack is (Count · Σ) · 0.33333334f (00a5991b / 00a59921, constant 00e19950), all chopped.
    /// </summary>
    double BaseDamageRoll(Unit a, Unit t, Hit hit, bool ranged)
    {
        var (min, max) = DamageRangeOf(a);
        int count = a.IsWarMachine ? 1 : a.Count;
        if (a.GetEffect("SPELL_FORGETFULNESS") is { } conf && (ranged || hit.Kind == AttackKind.Retaliation))
            count = (int)X87.Mul(X87.Sub(1f, (float)conf.Value), count);
        if (t.HasEffect(H5.Combat.Fx.Sleep) && VampireFamily(a)) min = max;    // Sleeping Strike (exe 00a597a0)
        if (hit.FixedRoll is double fr) return count * (fr < 0 ? (min + max) / 2 : fr);           // previews / AI
        float fmin = (float)min, fmax = (float)max;
        if (fmin == fmax) return X87.Mul(count, fmin);
        float sum = 0;
        for (int i = 0, n = Math.Min(count, 3); i < n; i++) sum = X87.Add(sum, S.Rng.RangeX87(fmin, fmax));
        return count > 3 ? X87.Mul(X87.Mul(count, sum), 0.33333334f) : sum;
    }

    /// <summary>
    /// Physical damage of attacker vs one target, ported from the executable:
    /// attacker multipliers (exe 00a58de0) × range penalty (00a5c5a0) × defender stage (00a5a900),
    /// truncated with a 1e-4 epsilon and never below 1. The attack/defence factor is uncapped
    /// (DamageIncreaseCap/DamageDecreaseCap are loaded but never read by the game).
    /// Under the game's x87 control word (_PC_24 | _RC_CHOP, <see cref="X87"/>) the damage is one float that every
    /// factor multiplies in turn, chopped each time (00a58de0 accumulates on the base roll, 00a5c848 the range
    /// penalty, 00a5a900 the attack/defence factor 00a58d30 and the defender factors), + 1e-4f (00a5ae1b) — itself chopped —
    /// and _ftol (00d11a60) truncates: the epsilon absorbs small chop errors but not those of large stacks.
    /// The 1 ± x factors are chopped FADD / FSUB of the float x.
    /// </summary>
    public int ComputeDamage(Unit a, Unit t, Hit hit, bool ranged, double luckMult = 1)
    {
        // exe 00a5c790 (00a5c79e..00a5c7ff): an attacker with ABILITY_CRUSHING_BLOW (0x7b) striking a war machine (target
        // vf 0x84 ≠ 0) skips the whole pipeline: FILD count (vf 0x1d8) · CrushigBlowCoef (RPGStats +0x508), FISTP under chop.
        if (t.IsWarMachine && HasAbilityNow(a, Ab.CrushingBlow))
            return (int)X87.Mul(a.Count, (float)Stats.Get("combat/Creatures/Stronghold/CrushigBlowCoef", 10));
        var ah = HeroOf(a); var th = HeroOf(t);
        bool melee = !ranged;
        bool isShooter = a.MaxShots > 0 && !a.IsWarMachine;
        double baseDmg = hit.TotalRoll ?? BaseDamageRoll(a, t, hit, ranged);
        float acc = (float)baseDmg;
        void M(double f) => acc = X87.Mul(acc, (float)f);

        // Avenger critical (exe 00a5ae40 / 00a673c0): replaces the luck multiplier with luck+1
        // when luck is normal or good, and with 1.0 on bad luck.
        if (!hit.Secondary && ah.FavoriteEnemies.Count > 0 && IsFavoredEnemy(ah, t) && hit.FixedRoll == null
            && HeroRoll(AvengerCritChance(ah)))   // exe FUN_00a5ae40: ability roll, no attacker
        {
            luckMult = luckMult >= 1 ? luckMult + 1 : 1;
            Emit(new AbilityTriggered(a.Id, "FAVOURED_ENEMY_CRITICAL", t.Id));   // the log's "Favored" texts (FUN_00a5ae40 result)
        }

        // ---- attacker stage (exe 00a58de0, order of 00a58e2b..00a5931c). The luck multiplier is the 4th argument of
        // 00a5a900, multiplied in after the defender factors (00a5ae15), see below.
        int sp = hit.Special;
        bool retal = hit.Kind == AttackKind.Retaliation;
        if (sp == 0) M(hit.Multiplier);   // untraced special: position not compared
        if (melee ? isShooter && !HasAbilityNow(a, Ab.NoMeleePenalty) : HasAbilityNow(a, Ab.RangePenalty)) M(0.5);
        if (sp == 0x142) M(hit.Multiplier);                                   // 00a58e45: x IncinerateCoef (+0x348)
        if (melee) M(OnePlus(Math.Clamp(OffenceBonus(ah), 0, 10)));
        else if (ah.HasPerk(Sk.Archery)) M(OnePlus(Math.Clamp(Stats.Get("combat/HeroSkills/SkillOffence/Archery_DamageBonus", 0.2), 0, 10)));
        if (retal)
        {
            if (ah.Class == "HERO_CLASS_KNIGHT" || ah.SkillLevel(Sk.Training) > 0) M(OnePlus(Math.Clamp(TrainingBonus(ah), 0, 10)));
        }
        else if (ah.HasPerk(Sk.Retribution))
        {
            // 00a58f55: FILD max(morale, 0) * per (+0x5ac), FSTP float - chopped - then min 10, max 0, FADD 1.
            int morale = MoraleOf(a);
            if (morale > 0) M(X87.Add(Math.Clamp(X87.Mul(morale, F("combat/HeroSkills/Knight/Retribution_DamageBonusPerMorale", 0.05)), 0f, 10f), 1f));
        }
        if (sp == 0xb5) acc = X87.Mul(X87.Mul((float)hit.Multiplier, acc), 0.5f);   // 00a59070: f * acc * 0.5, f = Lizard Bite's
        if (melee && HasAbilityNow(a, Ab.Jousting) && hit.Kind == AttackKind.Melee && hit.CellsWalked > 0)
        {
            // 00a590ac: per clamped to [0, 10] then [0, 100], FIMUL cells, FADD 1, FSTP float - each step chopped.
            float per = Math.Clamp(Math.Clamp(F("combat/Creatures/Haven/Jousting_DamageBonusPerPathCell", 0.05), 0f, 10f), 0f, 100f);
            float j = X87.Add(X87.Mul(per, hit.CellsWalked), 1f);
            // Cavalry Commander (00a59123): (bonus + chop(perLevel * level) + 1) * j, chopped step by step.
            if (ah.Specialization == "HERO_SPEC_JOUSTING")
            {
                float perLevel = Math.Clamp(F("combat/HeroSpecializations/Knight/CavalryCommander_JoustingBonusPerLevel", 0.01), 0f, 1000f);
                float bonus = Math.Clamp(F("combat/HeroSpecializations/Knight/CavalryCommander_JoustingBonus", 0.1), 0f, 1000f);
                j = X87.Mul(X87.Add(X87.Add(bonus, X87.Mul(perLevel, ah.Level)), 1f), j);
            }
            M(j);
        }
        if (sp is 0x9e or 0x9b or 0x15b or 0x159) M(hit.Multiplier);          // 00a5919f..00a591f3 (0x9b: FADD ST0,ST0)
        if (retal)
        {
            // Battle Frenzy (00a59204): FMUL BoostFactor (+0x210) once per stack of effect 0x112, each chopped.
            if (a.FrenzyStacks > 0)
            {
                float k = F("combat/Creatures/Haven/BattleFrenzyBoostFactor", 1.5);
                for (int i = 0; i < a.FrenzyStacks; i++) acc = X87.Mul(acc, k);
            }
            if (HasAbilityNow(a, Ab.FierceRetaliation)) M(Stats.Get("combat/Creatures/Stronghold/FierceRetaliationCoef", 1.5));
        }
        if (sp is 0x140 or 0x14b) M(hit.Multiplier);                          // 00a59297..00a592e1: Leap / Harpoon, 1 + x
        // 00a592e5..00a5931c: a ranged strike of a creature stack (attacker vf 0x70 = its creature interface) × chop(1 − chop(n · 0.01f)),
        // n = that interface's vf 0x78 (+0x54), the storm penalty points kept by 008a4b70 (StormShotPenalty).
        if (ranged && !a.IsWarMachine && !a.IsObject && StormShotPenalty(a) is var n && n != 0) M(X87.Sub(1f, X87.Mul(n, 0.01f)));

        // ---- range penalty (exe 00a5c5a0): nearest-cell squared distance > (width/2)^2
        if (ranged && !a.IsWarMachine && !HasAbilityNow(a, Ab.NoRangePenalty) && !HasAbilityNow(a, Ab.RangePenalty))
        {
            int half = S.Width / 2;
            if (NearestCellDistanceSq(a, t) > half * half) M(0.5);
        }
        // Shooting across intact town walls (same exe function; not affected by No Range Penalty).
        if (ranged && ShotCrossesWalls(a, t)) M(0.5);

        // ---- defender stage (exe 00a5a900)
        int A = AttackOf(a, t), D = DefenceOf(t, a);
        if (ranged && HasAbilityNow(a, Ab.PiercingArrow)) D = (int)(D * Stats.Get("combat/Creatures/Sylvan/PiercingArrowCoef", 0.5));
        if (!t.Has(Ab.Armored))
        {
            int range = (int)Stats.Get("combat/Creatures/Haven/PreciseShotRange", 3);
            if (ranged && HasAbilityNow(a, Ab.PreciseShot) && NearestCellDistanceSq(a, t) <= range * range) D = 0;
            if (melee && HasAbilityNow(a, Ab.RiderCharge) && hit.CellsWalked > 0)
                D = (int)(D * Math.Clamp(1 - hit.CellsWalked * Stats.Get("combat/Creatures/Dungeon/RiderCharge_DefenceReducePerPathCell", 0.2), 0, 1));
            if (a.IsWarMachine && a.CreatureId == "WAR_MACHINE_BALLISTA" && ah.HasPerk("HERO_SKILL_WILDFIRE")) D /= 2;
        }
        if (hit.IgnoreDefence) D = 0;
        M(AttackDefenceFactor(A, D, (float)Stats.Get("combat/DamageIncrease", 0.05), (float)Stats.Get("combat/DamageDecrease", 0.05)));
        if (t.GetEffect(H5.Combat.Fx.DeepFreeze) is { } df) M(Math.Max((float)df.Value, 1f));   // 00a5aaff..00a5ab49: effect 0x117
        if (ranged)
        {
            if (t.Has(Ab.LargeShield) || Adjacent(t).Any(o => o.Side == t.Side && o.Has(Ab.ShieldOther))) M(0.5);
            // 00a5ab87..00a5aba4: ABILITY_BLADE_BARRIER (0x68) × chop(1 − BladeBarrier RangedResistance (RPGStats +0xa48, the
            // field between ShieldStrength +0xa44 and MagicProof +0xa4c, which 0097b379 reads for the same ability)).
            if (t.CreatureId == "BLADE_BARRIER") M(OneMinus((float)Stats.Get("combat/Spells/BladeBarrier/RangedResistance", 0.75)));
            if (th.HasPerk(Sk.Evasion)) M(OneMinus(Math.Clamp(Stats.Get("combat/HeroSkills/SkillDefence/Evasion_DamageReduce", 0.2), 0, 1)));
            // Evasive (00a5ad38): FILD level * per (+0x914) + base (+0x910), FSTP float, min 1, max 0, FSUBR 1.
            if (th.Present && th.Specialization == "HERO_SPEC_EVASIVE")
                M(X87.Sub(1f, Math.Clamp(X87.Add(X87.Mul(th.Level, F("combat/HeroSpecializations/Warlock/Evasive_DamageReducePerLevel", 0.01)),
                                                 F("combat/HeroSpecializations/Warlock/Evasive_DamageReduceBase", 0)), 0f, 1f)));
        }
        else
        {
            if (t.Has(Ab.ShieldWall) && hit.Kind == AttackKind.Melee && hit.CellsWalked > 0)
            {
                double r = Math.Clamp(hit.CellsWalked * Stats.Get("combat/Creatures/Fortress/ShieldWall_DamageReducePerPathCell", 0.1), 0, 1);
                r = Math.Clamp(r, 0, Stats.Get("combat/Creatures/Fortress/ShieldWall_MaxDamageReduce", 0.9));
                M(OneMinus(r));
            }
            M(OneMinus(Math.Clamp(DefenceReduction(th), 0, 1)));
        }
        if (t.Summoned && ah.HasPerk(Sk.BackToTheVoid)) M(Stats.Get("combat/HeroSkills/Barbarian/DeathToNonexistent_DamageToSummonsMult", 3));
        // Deflect Arrows (effect 0x1d, 00a5ade1..00a5ae04): after Death to Nonexistent, ranged only.
        if (ranged && t.GetEffect("SPELL_DEFLECT_ARROWS") is { } da) M(OneMinus(Math.Clamp(da.Value, 0, 0.95)));

        // 00a5ae11: FLD acc, FMUL the luck multiplier (4th argument), FMULP the Forest Guardian factor.
        M(luckMult);
        // Forest Guardian (exe 00a59340, 00a59408): Sylvan creatures vs the hero's favoured enemies;
        // FILD level * per (+0x10) + base (+0xc), FSTP float, clamp [0, 10], FADD 1.
        if (ah.Present && ah.Specialization == "HERO_SPEC_FOREST_GUARDIAN" && a.Town == Towns.Sylvan && IsFavoredEnemy(ah, t))
            M(X87.Add(Math.Clamp(X87.Add(X87.Mul(ah.Level, F("combat/HeroSpecializations/Ranger/ForestGuardian_DamageBonusPerHeroLevel", 0.02)),
                                         F("combat/HeroSpecializations/Ranger/ForestGuardian_DamageBonus", 0)), 0f, 10f), 1f));

        int result = Math.Max(1, (int)X87.Add(acc, 1e-4f));   // 00a5ae1b: FADD 1e-4f (00e3dee4), _ftol (00d11a60) truncates
        // Blade of Slaughter: +2 per creature in the target stack, after multipliers (p.172).
        if (HasAbilityNow(a, Ab.AxeOfSlaughter) && melee) result += (int)Stats.Get("combat/Creatures/Inferno/AxeOfSlaughterDamageHits", 2) * t.Count;
        // Vorpal Sword: one extra creature killed (exe 00a673c0 / 00a63020: +1 kill unless the target is not a creature or
        // has CRYSTAL_SCALES).
        if (HasAbilityNow(a, Ab.Vorpal) && melee && !hit.Secondary && !t.IsWarMachine && !t.IsObject && !t.Has("ABILITY_CRYSTAL_SCALES"))
            result += MaxHealthOf(t);
        return Math.Max(baseDmg > 0 ? 1 : 0, result);
    }

    /// <summary>
    /// FUN_00a58d30(A, D) under _PC_24 | _RC_CHOP: d = A − D (FSUB, stored float); the coefficient is DamageIncrease
    /// (RPGStats +0x1d0) for d &gt; 0, else DamageDecrease (+0x1d8), raised to 0 when not positive; p = coefficient · d;
    /// d &gt; 0 → p + 1, else 1 / (1 − p), every step chopped to a float.
    /// </summary>
    public static float AttackDefenceFactor(int attack, int defence, float increase, float decrease)
    {
        float d = X87.Sub(attack, defence);
        float k = d > 0 ? increase : decrease;
        if (!(k > 0)) k = 0;
        float p = X87.Mul(k, d);
        return d > 0 ? X87.Add(p, 1f) : X87.Div(1, X87.Sub(1f, p));
    }

    /// <summary>Leap's factor (00a5929f..00a592dd): FILD cells · per + base, FADD 1, each step chopped.</summary>
    internal static float LeapFactor(int cells, double per, double @base) => X87.Add(X87.Add(X87.Mul(cells, (float)per), (float)@base), 1f);

    /// <summary>An RPGStats value as the exe holds it (a float).</summary>
    float F(string path, double def) => (float)Stats.Get(path, def);

    /// <summary>A 1 + x factor of the damage chain: FADD of the float x and 1.0, chopped.</summary>
    static float OnePlus(double x) => X87.Add(1f, (float)x);

    /// <summary>A 1 − x factor of the damage chain: FSUB of the float x from 1.0, chopped.</summary>
    static float OneMinus(double x) => X87.Sub(1f, (float)x);

    bool IsFavoredEnemy(HeroState h, Unit t)
    {
        if (!Db.Creatures.TryGetValue(t.CreatureId, out var c)) return false;
        string baseId = c.Upgrade && c.BaseCreature is { Length: > 0 } b && b != "CREATURE_UNKNOWN" ? b : c.Id;
        return h.FavoriteEnemies.Contains(c.Id) || h.FavoriteEnemies.Contains(baseId);
    }

    // exe 00a58de0 / 00a5a900: the mastery switch has cases 1..3 only — any other level gives no bonus.
    double OffenceBonus(HeroState h) => h.SkillLevel(Sk.Offence) switch
    {
        Mastery.Basic => Stats.Get("combat/HeroSkills/SkillOffence/BasicDamageBonus", 0.05),
        Mastery.Advanced => Stats.Get("combat/HeroSkills/SkillOffence/AdvancedDamageBonus", 0.1),
        Mastery.Expert => Stats.Get("combat/HeroSkills/SkillOffence/ExpertDamageBonus", 0.15),
        _ => 0,
    };

    double DefenceReduction(HeroState h) => h.SkillLevel(Sk.Defence) switch
    {
        Mastery.Basic => Stats.Get("combat/HeroSkills/SkillDefence/BasicDamageReduce", 0.1),
        Mastery.Advanced => Stats.Get("combat/HeroSkills/SkillDefence/AdvancedDamageReduce", 0.2),
        Mastery.Expert => Stats.Get("combat/HeroSkills/SkillDefence/ExpertDamageReduce", 0.3),
        _ => 0,
    };

    double TrainingBonus(HeroState h) => h.SkillLevel(Sk.Training) switch
    {
        Mastery.Basic => Stats.Get("combat/HeroSkills/Knight/Training/BasicDamageBonus", 0.05),
        Mastery.Advanced => Stats.Get("combat/HeroSkills/Knight/Training/AdvancedDamageBonus", 0.1),
        Mastery.Expert => Stats.Get("combat/HeroSkills/Knight/Training/ExpertDamageBonus", 0.2),
        Mastery.Ultimate => Stats.Get("combat/HeroSkills/Knight/Training/ExtraExpertDamageBonus", 0.25),
        _ => 0,
    };

    static (int X, int Y) Dir(Unit a, Unit t)
    {
        var (ax, ay) = a.Center; var (tx, ty) = t.Center;
        return (Math.Sign(Math.Round(tx - ax, 3)), Math.Sign(Math.Round(ty - ay, 3)));
    }

    /// <summary>Every unit a strike hits, the main target first unless the exe pattern leaves it out, with damage factors.</summary>
    List<(Unit U, double Factor)> StrikeTargets(Unit a, Unit t, Hit hit, bool ranged, bool allAdjacent)
    {
        var exe = ExePatternTargets(a, t, hit, ranged);
        var list = exe ?? new List<(Unit U, double Factor)> { (t, 1) };
        list.AddRange(PatternTargets(a, t, hit, ranged, allAdjacent, exe));
        return list;
    }

    /// <summary>Additional units hit by the engine's non-data attack rules (the data PatternAttack is ExePatternTargets).</summary>
    IEnumerable<(Unit, double)> PatternTargets(Unit a, Unit t, Hit hit, bool ranged, bool allAdjacent, List<(Unit U, double Factor)>? exe = null)
    {
        var list = new List<(Unit, double)>();
        var seen = new HashSet<int> { t.Id, a.Id };
        if (exe != null) foreach (var (u, _) in exe) seen.Add(u.Id);
        void Add(Unit? u, double f, bool enemiesOnly = true)
        {
            if (u == null || !u.Alive || u.IsObject && u.Side == a.Side || seen.Contains(u.Id)) return;
            if (enemiesOnly && Controller(u) == Controller(a)) return;
            seen.Add(u.Id);
            list.Add((u, f));
        }
        var (dx, dy) = Dir(a, t);
        if (!ranged)
        {
            // Six-Headed, War Dance, Three-Headed, Spray, Whirlwind, Fire Breath, Champion Charge and Acid Breath are the
            // creatures' PatternAttack data (ExePatternTargets, exe FUN_00a62030) — no ability test in the exe.
            if (allAdjacent)
                foreach (var o in Adjacent(a)) Add(o, 1);
            if (HasAbilityNow(a, Ab.CrushingBlow))
            {
                // 2x2 area including the target cell nearest the attacker, any side (p.173).
                var anchor = t.Cells().OrderBy(c => Octile(c, a.Pos)).First();
                for (int ox = 0; ox < 2; ox++) for (int oy = 0; oy < 2; oy++)
                    Add(S.At(new Cell(anchor.X + (dx < 0 ? -ox : ox), anchor.Y + (dy < 0 ? -oy : oy))), 1, enemiesOnly: false);
            }
            if (HasAbilityNow(a, Ab.RainbowBreath))
            {
                // Prismatic Breath: radius = clamp((luck + Range(1,10)) / 2 + 1, 1, 5) — exe FUN_00a62030; the area is the
                // random walk FUN_00b3ea30 and the victims the target's army on it (RainbowVictims, Battle.Sweep12.cs).
                int n = Math.Clamp(1 + (S.Rng.Range(1, 10) + LuckOf(a)) / 2, 1, 5);
                foreach (var u in RainbowVictims(a, t, n)) Add(u, 1, enemiesOnly: false);
            }
            if (HasAbilityNow(a, Ab.LightningBreath))
            {
                var near = S.Living.Where(o => Controller(o) != Controller(a) && o.Id != t.Id && !o.IsObject && AreAdjacent(o, t)).ToList();
                foreach (var o in near) Add(o, 1);   // the shared roll is divided in Strike (exe 00a67b2c)
            }
        }
        else
        {
            // Death Cloud (exe FUN_00a64830 special 0xa9 → FUN_00a5fde0 / 0097a530 case 0xa9): the 3x3 area around the aimed
            // cell (the target's exe cell), both sides; Undead skipped unless covering the aimed cell; every victim that
            // does not cover the aimed cell takes ×0.5 (DAT_00e0ab70, 00a5fe40–00a5fe72).
            if (HasAbilityNow(a, Ab.DeathCloud))
            {
                var aim = ExePos(t);
                bool Covers(Unit o) => o.Cells().Contains(aim);
                foreach (var o in S.Living.Where(o => o.Id != t.Id && !o.IsObject && o.Cells().Any(c => c.Chebyshev(aim) <= 1)
                                                     && (!IsUndeadLike(o) || Covers(o))))
                    Add(o, Covers(o) ? 1 : 0.5, enemiesOnly: false);
            }
            // Magic Attack: ExePatternTargets (MagicAttackTargets, Battle.AbilitiesD.cs).
            // Chain Shot is resolved in Strike (exe FUN_00a64ad0), not as a pattern.
        }
        return list;
    }

    bool CellsWithin(Unit o, Unit t, int r) => o.Cells().Any(c => t.Cells().Any(tc => tc.Chebyshev(c) <= r));

    /// <summary>The attack cell and the two cells beside it for a 1x1 attacker (Three-Headed / Spray pattern data).</summary>
    static Cell[] FanCells(Cell p, int dx, int dy) => dx != 0 && dy != 0
        ? new[] { new Cell(p.X + dx, p.Y + dy), new Cell(p.X + dx, p.Y), new Cell(p.X, p.Y + dy) }
        : new[] { new Cell(p.X + dx, p.Y + dy), new Cell(p.X + dx + (dy != 0 ? 1 : 0), p.Y + dy + (dx != 0 ? 1 : 0)),
                  new Cell(p.X + dx - (dy != 0 ? 1 : 0), p.Y + dy - (dx != 0 ? 1 : 0)) };

    /// <summary>On-hit ability effects of the attacker on a struck target, and the target's reactive abilities.</summary>
    void AfterHitOnTarget(Unit a, Unit t, Hit hit, bool ranged, int dmg, int basis, int killed, bool primary, int hpBefore, int primaryHpBefore, ref bool stunned, int drainTerm)
    {
        bool retaliation = hit.Kind == AttackKind.Retaliation;
        var ah = HeroOf(a);
        if (dmg > 0 && a.Alive)
        {
            // Extra elemental damage from hero perks.
            // Both on the absorbed blow (basis, FUN_00a5bbf0 / its copy in 00a5c000).
            if (t.Alive && !a.IsWarMachine) FieryWrathAndHellfire(a, t, ah, basis, retaliation);   // exe FUN_00a5ed90 → 0097d740, ECX=5
            if (t.Alive && ah.HasPerk(Sk.ColdSteel) && !a.IsWarMachine && basis > 0)
                DealPerkElementalDamage(t, X87.Mul(basis, 0.1f), "SPELL_ICE_BOLT", a.Id, "COLD_STEEL");   // exe FUN_00a5c000 → 0097d740, ECX=4 (00a5c088: FILD · 0.1f)
        }
        // Life Drain / Vampirism (exe FUN_00a59c60, called once after the strike loop at 00a68660): heal = trunc(frac·term
        // + 0.5), resurrecting; frac = max(0, chop(Vampirism percent · 0.01f (00a59d31) + LifeDrainIntensity (+0x270) for
        // the ability)); Undead, Mechanical and Elemental targets give nothing. Only a melee strike (00a68653: context
        // +0x14, the ranged flag, clear) that did not miss its main target (+0x3e, 00a6862d) drains, and only from the main
        // target: the term (00a67bce..00a67bef) is min(the blow from 00a5c790, its total health vf 0x1dc) — taken before
        // the pattern share (00a67bf3) and Deadly Strike's drop (00a67c26..00a67c35); 00a59c60 needs it > 0.
        if (drainTerm > 0 && !ranged && a.Alive && (HasAbilityNow(a, Ab.LifeDrain) || a.GetEffect("SPELL_VAMPIRISM") is { }))
        {
            float intensity = HasAbilityNow(a, Ab.LifeDrain) ? (float)Stats.Get("combat/Creatures/Necropolis/LifeDrainIntensity", 0.5) : 0f;
            float frac = DrainFraction(a.GetEffect("SPELL_VAMPIRISM")?.Value, intensity);
            if (CanBeDrained(t))
            {
                int heal = DrainHeal(drainTerm, frac);
                // The drained stack's rage (00a59da3..00a59dd2): LifeDrainedRP when something is drained.
                if (heal > 0) RageEvent(t, "LifeDrainedRP");
                Heal(a, heal, resurrect: true, "LIFE_DRAIN");
            }
        }
        if (dmg > 0 && a.Alive)
        {
            // Fire/Magma Shield on melee (p.174, p.177).
            if (!ranged && a.Alive)
            {
                // Fire / Magma Shield (exe 00a5bcf0 / 00a5bdd0): x = chop(clamp(multiplier, 0, 10) · the damage taken), capped
                // at the shield holder's hit points before the blow (overkill doesn't count); x ≥ 0.5 goes through the perk
                // elemental path FUN_0097d740 with the stand-in spell 0xcd SPELL_EFFECT_FIRE_SHIELD / 0xf8
                // SPELL_EFFECT_MAGMA_SHIELD (00a5bd8e..00a5bdbf, 00a5be6e..00a5be9f): resistance, protections, rounding.
                int taken = basis;   // 00a5bd35..00a5bd6a: the absorbed blow, capped at the holder's health
                if (t.Has(Ab.FireShield)) ShieldBurn(a, X87.Mul(Math.Clamp((float)Stats.Get("combat/Creatures/Abilities/FireShield_Damage_Multiplier", 0.2), 0f, 10f), taken), "SPELL_EFFECT_FIRE_SHIELD", t.Id, Ab.FireShield);
                if (t.Has(Ab.MagmaShield) && a.Alive) ShieldBurn(a, X87.Mul(Math.Clamp((float)Stats.Get("combat/Creatures/Abilities/MagmaShield_Damage_Multiplier", 0.4), 0f, 10f), taken), "SPELL_EFFECT_MAGMA_SHIELD", t.Id, Ab.MagmaShield);
                var th = HeroOf(t);
                if (th.HasPerk(Sk.ChillingBones) && IsUndeadLike(t) && a.Alive) ShieldBurn(a, X87.Mul(basis, 0.05f), "SPELL_SKILL_CHILLING_BONES", t.Id, "CHILLING_BONES");   // exe FUN_00a5bc50 → 0097d740, ECX=0xcf (00a5bca9: FILD · 0.05f, ≥ 0.5)
                if (HasAbilityNow(t, Ab.AcidBlood) && t.Alive && a.Alive) AcidBloodSplash(t, a, hit);
            }
        }
        if (!t.Alive || dmg <= 0 || !a.Alive) return;

        // Target reactions (Battle Rage, Blind and Sleeping Strike are handled for any damage in DealDamage, exe FUN_008a6e20)
        if (t.HasEffect("SPELL_HYPNOTIZE")) RemoveEffect(t, "SPELL_HYPNOTIZE");
        if (t.IsClone) { Kill(t, a.Id); return; }

        if (!primary) return;
        bool melee = !ranged;
        bool living = IsLiving(t);

        // Rune of Stunning shares Bash's single chance and immunity (exe FUN_00a59a90 / FUN_00a5d370): Bash_ProcFactor,
        // never against MECHANICAL; Bash only off retaliation and in melee, the rune on any strike.
        bool thunderclap = a.HasEffect(H5.Combat.Fx.RuneThunderclap);
        if ((thunderclap || melee && !retaliation && HasAbilityNow(a, Ab.Bash)) && !t.Has(Ab.Mechanical) && !t.IsWarMachine
            && ProcRoll(a, t, Stats.Get("combat/Creatures/Haven/Bash_ProcFactor", 1.5), primaryHpBefore, soldiersLuckDoubles: true, secondRoll: false))
        {
            Emit(new AbilityTriggered(a.Id, thunderclap ? "RUNE_THUNDERCLAP" : Ab.Bash, t.Id));
            SetAtb(t.Id, 0);
            stunned = true;
            if (thunderclap) RemoveEffect(a, H5.Combat.Fx.RuneThunderclap);
            RageEvent(t, "ReceiveBashRP");   // the stun FUN_00a59f80 (log 0x1d Bash or 0xfe the rune): both cost ReceiveBashRP
        }
        // Crushing Blow (exe FUN_00a5af70): besides its 2x2 area, a Bash-like chance (CrushingBlow_ProcFactor, never on a
        // retaliation, no Soldier's Luck second roll) to zero the target's ATB and cancel its retaliation.
        if (melee && !retaliation && HasAbilityNow(a, Ab.CrushingBlow) && !t.IsWarMachine && !t.IsObject
            && ProcRoll(a, t, Stats.Get("combat/Creatures/Stronghold/CrushingBlow_ProcFactor", 1), primaryHpBefore, soldiersLuckDoubles: true, secondRoll: false))
        {
            Emit(new AbilityTriggered(a.Id, Ab.CrushingBlow, t.Id));
            SetAtb(t.Id, 0);
            stunned = true;
        }
        // Force Arrow (ABILITY_PIERCING_ARROW, exe FUN_00a5d420): ranged chance (PiercingArrow_ProcFactor, no second roll)
        // to push a non-HOLD_GROUND creature back one tile and stun it (ATB 0). The destination is the exe's cell search
        // (FUN_00a5ceb0, ±π/3 around "away from the shooter"); with no free cell the ability doesn't trigger.
        if (ranged && !retaliation && HasAbilityNow(a, Ab.PiercingArrow) && !t.IsWarMachine && !t.IsObject && !t.Has(Ab.HoldGround)
            && ProcRoll(a, t, Stats.Get("combat/Creatures/Sylvan/PiercingArrow_ProcFactor", 1), secondRoll: false)
            && PushDestination(a, t, ForceArrowPushTolerance) is { } back)
        {
            Emit(new AbilityTriggered(a.Id, Ab.PiercingArrow, t.Id));
            SetAtb(t.Id, 0);
            RageEvent(t, "ReceiveBashRP");   // exe FUN_00a5eba0 (00a5ecc2..00a5ecd7)
            stunned = true;
            if (back != t.Pos) Teleport(t, back);
        }
        // Fear (exe FUN_00a629b0): only on the attacker's own strike (never a retaliation) and only while the target would
        // still retaliate; the target runs instead of retaliating.
        if (!retaliation && melee && HasAbilityNow(a, Ab.Fear) && !FearImmune(t) && CanRetaliate(t, a)
            && ProcRoll(a, t, Stats.Get("combat/Creatures/Inferno/Fear_ProcFactor", 0.8)))
        {
            Emit(new AbilityTriggered(a.Id, Ab.Fear, t.Id));
            SetAtb(t.Id, 0);
            Flee(t, a);
            RageEvent(t, "ReceiveFearRP");
        }
        if (!t.Alive) return;
        // Blinding Attack (exe FUN_00a629b0 → FUN_00a5e440): the proc is rolled first, on any strike; the blind then goes
        // through the spell application check (FUN_00a5ddb0 → FUN_00bbf160 → FUN_00982010), whose immunity table gives
        // SPELL_BLIND to the derived Immunity to Blind (undead / mechanical / elemental / immune to magic, HasAbilityExe).
        if (HasAbilityNow(a, Ab.BlindingAttack)
            && ProcRoll(a, t, Stats.Get("combat/Creatures/Sylvan/BlindingAttack_ProcFactor", 1))
            && !HasAbilityExe(t, Ab.ImmuneBlind))
        {
            Emit(new AbilityTriggered(a.Id, Ab.BlindingAttack, t.Id));
            ApplySpellEffectFromCreature(a, t, "SPELL_BLIND", Mastery.Basic, (int)Stats.Get("combat/Creatures/Sylvan/BlindingAttackSpellPower", 8));
        }
        if (HasAbilityNow(a, Ab.Poison) && living)
        {
            double per = a.CreatureId.Contains("MANTICORE") ? Stats.Get("combat/Creatures/Neutral/ManticorePoisonDamagePerPower", 4)
                                                            : Stats.Get("combat/Creatures/Dungeon/AssasinPoisonDamagePerPower", 1);
            ApplyDamageOverTime(a, t, H5.Combat.Fx.Poison, per, (int)Stats.Get("combat/Creatures/Dungeon/AssasinPoisonCounter", 3), dispellable: true);
        }
        if (HasAbilityNow(a, Ab.Venom) && living)
            ApplyDamageOverTime(a, t, FxVenom, Stats.Get("combat/Creatures/Stronghold/VenomDamagePerPower", 5),
                (int)Stats.Get("combat/Creatures/Stronghold/VenomDuration", 3), dispellable: false);
        if (HasAbilityNow(a, Ab.WeakeningStrike) && melee)
        {
            var e = t.GetEffect(H5.Combat.Fx.WeakeningStrike);
            double v = (e?.Value ?? 0) + Stats.Get("combat/Creatures/Necropolis/ZombieWeakeningStrike", 2);
            AddEffect(t, new Effect { Id = H5.Combat.Fx.WeakeningStrike, Value = v, SourceSide = a.Side });
            RageEvent(t, "WeakenedRP");   // exe FUN_00a5deb0 (00a5df0b..00a5df1f) once the effect is on
        }
        // Cursing Attack (exe FUN_00a5df30): SPELL_CURSE at BASIC mastery with the creature spell power.
        if (HasAbilityNow(a, Ab.CursingAttack) && !t.Has(Ab.ImmuneCurse))
            ApplySpellEffectFromCreature(a, t, "SPELL_CURSE", Mastery.Basic, CreatureSpellPower(a.Count, Math.Max(1, a.WeeklyGrowth)));
        // Hexing Attack (exe FUN_00a5e000): walks HexingAttackSpells in data order (Curse, Slow, Weakness, Disrupting Ray,
        // all Expert) and casts the first one the target doesn't already have and doesn't resist — not a random pick.
        if (HasAbilityNow(a, Ab.HexingAttack))
        {
            string[] hex = { "SPELL_CURSE", "SPELL_SLOW", "SPELL_WEAKNESS", "SPELL_DISRUPTING_RAY" };
            int power = CreatureSpellPower(a.Count, Math.Max(1, a.WeeklyGrowth));
            foreach (var id in hex)
            {
                if (t.HasEffect(id) || Db.Spell(id) is not { } sp || !t.Alive) continue;
                if (ApplyEffectSpell(a.Id, Controller(a), sp, Mastery.Expert, power, t, a.Level, null))
                {
                    Emit(new AbilityTriggered(a.Id, id, t.Id));
                    break;
                }
            }
        }
        if (melee && HasAbilityNow(a, Ab.WhipStrike) && living
            && ProcRoll(a, t, Stats.Get("combat/Creatures/Dungeon/WhipStrike_ProcFactor", 1.5)))
        {
            // exe FUN_00a5e2c0: r = Rng(100); r < 40 → Slow, r < 75 → Weakness, else Berserk.
            int r = S.Rng.Next(100);
            string whip = r < 40 ? "SPELL_SLOW" : r < 75 ? "SPELL_WEAKNESS" : "SPELL_BERSERK";
            ApplySpellEffectFromCreature(a, t, whip, Mastery.Basic, (int)Stats.Get("combat/Creatures/Dungeon/WhipStrikeSpellPower", 3));
        }
        // Wound (exe FUN_00a629b0): creature targets only, never mechanical or elemental.
        if (HasAbilityNow(a, Ab.Wound) && !t.IsWarMachine && !t.IsObject && !t.Has(Ab.Mechanical) && !t.Has(Ab.Elemental) && ProcRoll(a, t, Stats.Get("combat/Creatures/Fortress/Wound_ProcFactor", 0.7)))
        {
            Emit(new AbilityTriggered(a.Id, Ab.Wound, t.Id));
            AddEffect(t, new Effect { Id = H5.Combat.Fx.Wound, Remaining = Stats.Get("combat/Creatures/Fortress/Wound_EffectDurationInRounds", 2), SourceSide = a.Side });
        }
        // Mark of Fire (exe FUN_00a629b0): ranged strikes only.
        if (ranged && HasAbilityNow(a, Ab.MarkOfFire) && ProcRoll(a, t, Stats.Get("combat/Creatures/Fortress/MarkOfFire_ProcFactor", 1))
            && !MarkOfFireRefused(t))
        {
            Emit(new AbilityTriggered(a.Id, Ab.MarkOfFire, t.Id));
            AddEffect(t, new Effect { Id = H5.Combat.Fx.MarkOfFire, Remaining = Stats.Get("combat/Creatures/Fortress/MarkOfFire_EffectDurationInRounds", 2), SourceSide = a.Side });
        }
        // Evil Eye (exe FUN_00a5e770): melee strikes only, on every target the blow hits (permanent -3 Luck,
        // SPELL_EFFECT_UNLUCKY).
        if (!ranged && HasAbilityNow(a, Ab.EvilEye))
            AddEffect(t, new Effect { Id = H5.Combat.Fx.EvilEye, Value = (int)Stats.Get("combat/Creatures/Stronghold/EvilEye_LuckDecrease", 3), SourceSide = a.Side });   // exe 00989c40 case 0x153: RPGStats +0x524
        // Sorrow Strike (exe FUN_00a5e690): SPELL_SORROW at mastery SorrowStrike_SpellTrained (3 = Expert in data).
        // The duration is the power in turns (00a5e6f7: ROUND(00a2d700 · power)), not the spell's table.
        if (HasAbilityNow(a, Ab.SorrowStrike))
        {
            int sorrowPower = CreatureSpellPower(a.Count, Math.Max(1, a.WeeklyGrowth));
            ApplySpellEffectFromCreature(a, t, "SPELL_SORROW", (Mastery)Math.Clamp((int)Stats.Get("combat/Creatures/Necropolis/SorrowStrike_SpellTrained", 3), 0, 4),
                sorrowPower, SorrowStrikeTurns(sorrowPower));
        }
        // Sleeping Strike (exe FUN_00a629b0 → FUN_00a5e4f0): the proc is rolled first; then immune are UNDEAD (PUSH 0xa at
        // 00a5e518 — not Immunity to Blind), MECHANICAL and ELEMENTAL, and the effect goes through the spell application
        // check (FUN_00a5ddb0 → FUN_00982010: Immunity to Magic, war machines, ... — ExeSpellImmune). No melee restriction.
        if (HasAbilityNow(a, Ab.SleepingStrike)
            && ProcRoll(a, t, Stats.Get("combat/Creatures/Necropolis/SleepingStrike_ProcFactor", 3))
            && !t.Has(Ab.Undead) && !t.Has(Ab.Mechanical) && !t.Has(Ab.Elemental)
            && !(Db.Spell("SPELL_EFFECT_SLEEPING_STRIKE") is { } sleepSp
                 ? ExeSpellImmune(t, sleepSp, "SPELL_EFFECT_SLEEPING_STRIKE", null) : t.IsWarMachine || t.IsObject))
        {
            Emit(new AbilityTriggered(a.Id, Ab.SleepingStrike, t.Id));
            AddEffect(t, new Effect { Id = H5.Combat.Fx.Sleep, Remaining = Stats.Get("combat/Creatures/Necropolis/SleepingStrike_Duration", 2), SourceSide = a.Side });
        }
        // Paw Strike (exe FUN_00a5d1b0 chance, FUN_00a5d520 push): one roll per tile walked, none when standing still or
        // on HOLD_GROUND targets; the push takes the free neighbour closest to "away from the attacker" in any direction
        // (FUN_00a5ceb0 with 2π) and the ability doesn't trigger when there is none.
        if (melee && !retaliation && HasAbilityNow(a, Ab.PawStrike) && !t.Has(Ab.HoldGround)
            && RollPercent(a, PawStrikePercent(a, t, hit.CellsWalked, primaryHpBefore), secondRoll: true)
            && PushDestination(a, t, PawStrikePushTolerance) is { } push)
        {
            Emit(new AbilityTriggered(a.Id, Ab.PawStrike, t.Id));
            SetAtb(t.Id, 0);
            if (push != t.Pos) Teleport(t, push);
        }
        // exe FUN_00a618f0: any surviving creature stack, flyers too (no flying test)
        if (HasAbilityNow(a, Ab.EntanglingRoots) && melee && t.Kind == UnitKind.Creature && !a.HasEffect(H5.Combat.Fx.RageOfForest))
            AddEffect(t, new Effect { Id = H5.Combat.Fx.Entangled, SourceUnit = a.Id, SourceSide = a.Side });
        // Purger (exe FUN_00a5d690 → FUN_004e6470/FUN_004e4000): one random (RNG Next(n)) dispellable beneficial effect;
        // the hero's Prayer (SPELL_PRAYER), Death Scream and the seducer's own marker are never candidates.
        if (HasAbilityNow(a, Ab.Purger) && ProcRoll(a, t, Stats.Get("combat/Creatures/Haven/Purger_ProcFactor", 2)))
        {
            var pos = t.Effects.Where(e => e.Positive && e.Dispellable
                && e.Id is not (H5.Combat.Fx.Benediction or H5.Combat.Fx.BansheeHowl)).ToList();
            if (pos.Count > 0) { Emit(new AbilityTriggered(a.Id, Ab.Purger, t.Id)); RemoveEffect(t, pos[S.Rng.Next(pos.Count)].Id); }
        }
        // MAE_ARMOR_CRUSHING (exe 00a62cbc..00a62d08): every strike of a stack whose creature artifact has the effect puts
        // SPELL_EFFECT_ARMOR_CRUSHING on the target for the whole battle (vf 0x260, 0x7ffffffe); the exe adds the values of
        // a repeated 0xb3 (004e3990 / 004e4a80).
        if (MicroArtifacts.Bonus(a, MicroEffect.ArmorCrushing) is var crush && crush > 0)
            AddEffect(t, new Effect { Id = MicroArtifacts.ArmorCrushingEffect, Value = Fx(t, MicroArtifacts.ArmorCrushingEffect) + crush, SourceSide = a.Side, SourceUnit = a.Id });
        if (HasAbilityNow(a, Ab.StormStrike) && melee)
            StormLightning(a, t, stormStrikeHit.Roll, stormStrikeHit.Luck, stormStrikeHit.Kind);
        // Bear Roar only fires while the struck target would still retaliate (exe FUN_00a5e800 checks *param_2).
        if (HasAbilityNow(a, Ab.BearRoar) && melee && !retaliation && !stunned && CanRetaliate(t, a))
        {
            bool any = false;
            foreach (var victim in new[] { t }.Concat(Adjacent(t).Where(o => Controller(o) != Controller(a) && AreAdjacent(o, a))).Distinct().ToList())
            {
                if (BearRoarImmune(victim)) continue;
                // exe FUN_00a5e800: p = ProcPercent(BearRoar_ProcFactor, Soldier's Luck doubles); for a 1×1 victim the
                // failure is divided by BearRoar_SmallCreaturesChanceMult (p = trunc(100 − (100 − p)/mult)), then the
                // usual roll with the attacker's second roll. A frightened victim runs like Fear (FUN_0089ffc0 mode 2).
                if (RollPercent(a, BearRoarPercent(a, victim), secondRoll: true))
                {
                    any = true;
                    Emit(new AbilityTriggered(a.Id, Ab.BearRoar, victim.Id));
                    SetAtb(victim.Id, 0);
                    if (victim == t) stunned = true;   // the frightened target no longer retaliates
                    Flee(victim, a);
                }
            }
            if (any) AddEffect(a, new Effect { Id = H5.Combat.Fx.BearRoar, Remaining = Stats.Get("combat/Creatures/Fortress/BearRoar_EffectDuration", 2), Positive = true });
        }
        if (HasAbilityNow(a, Ab.LiquidFlameBreath) && melee)
        {
            var cells = t.Cells().ToList();
            AddField("LIQUID_FLAME", a.Side, cells, Stats.Get("combat/Creatures/Fortress/LiquidFlameBreath_MinDuration", 2),
                Stats.Get("combat/Creatures/Fortress/LiquidFlameBreath_DamagePerCreature", 10) * a.Count, a.Id);
        }
    }

    /// <summary>Fear: the target runs to the free cell farthest from the attacker within its speed.</summary>
    void Flee(Unit t, Unit from)
    {
        if (!CanMove(t)) return;
        var reach = Reachable(t);
        if (reach.Count == 0) return;
        var dest = reach.Keys.OrderByDescending(c => Octile(c, from.Pos)).ThenBy(c => c.X).ThenBy(c => c.Y).First();
        MoveUnit(t, dest);
        AddEffect(t, new Effect { Id = H5.Combat.Fx.Feared, Actions = 1 });
    }

    // ------------------------------------------------------------------ damage & healing

    /// <summary>
    /// Applies damage to a stack. Returns creatures killed. <paramref name="rage"/> picks the exe path: the damage pipeline
    /// FUN_00a61600 (Reduce: Arcane Armor, Blood Rage absorption and Last Stand reduce the blow), the kills path FUN_00a61530
    /// (SpendOnly: the shield pool and the rage are spent on the full amount, which is dealt whole, no Last Stand) or a
    /// plain removal (None: nothing in between).
    /// </summary>
    public int DealDamage(Unit t, int amount, int source, AttackKind kind, string? by, RageAbsorb rage = RageAbsorb.Reduce)
    {
        if (!t.Alive || amount <= 0) return 0;
        // Arcane Armor absorbs a share of damage into its HP pool (p.194; exe FUN_00a59660). The kills path calls it too but
        // deals the amount it was given (00a615ab: the result is dropped).
        if (rage != RageAbsorb.None && t.GetEffect("SPELL_CELESTIAL_SHIELD") is { } armor && armor.Value2 > 0)
        {
            int absorbed = (int)Math.Min(armor.Value2, amount * armor.Value);
            armor.Value2 -= absorbed;
            if (rage == RageAbsorb.Reduce) amount -= absorbed;
            if (armor.Value2 <= 0) RemoveEffect(t, "SPELL_CELESTIAL_SHIELD");
        }
        // Blood Rage absorption, after Arcane Armor and before Last Stand (exe 00a61600 → 00a5b9d0, prediction flag clear);
        // the kills path 00a61530 spends the rage on the full amount but deals it whole.
        if (rage != RageAbsorb.None)
        {
            int kept = BloodRageAbsorb(t, amount, rage == RageAbsorb.Reduce);
            if (rage == RageAbsorb.Reduce) amount = kept;
            if (amount <= 0) return 0;
        }
        int before = t.Count;
        int totalBefore = t.TotalHealth;
        int total = t.TotalHealth - amount;
        // Last Stand (exe FUN_00a59490, applied by the damage pipeline FUN_00a61600 → FUN_00a594f0): a stack of
        // 2+ creatures hit for at least its total HP keeps 1 HP. There is no once-per-combat flag — it triggers
        // again whenever the stack is back to 2+ creatures.
        if (rage == RageAbsorb.Reduce && total <= 0 && before >= 2 && HeroOf(t).HasPerk(Sk.LastStand) && t.Kind == UnitKind.Creature)
        {
            total = 1;
            Emit(new AbilityTriggered(t.Id, "LAST_STAND"));
        }
        SetTotalHealth(t, Math.Max(0, total));
        int killed = before - t.Count;
        Emit(new Damaged(t.Id, amount, killed, t.Count, t.TopHealth, source, kind, by));
        // The creature's take-damage handler (exe FUN_008a6e20) runs for any damage, spells included: it ends Blind
        // and Sleeping Strike, and a Battle Rager (ABILITY_BATTLE_RAGE) gets SPELL_EFFECT_BATTLE_RAGE re-applied every
        // time, which refreshes its duration (round(BattleRage_EffectDuration) turns).
        if (t.Count > 0)
        {
            if (t.HasEffect("SPELL_BLIND")) RemoveEffect(t, "SPELL_BLIND");
            if (t.HasEffect(H5.Combat.Fx.Sleep)) RemoveEffect(t, H5.Combat.Fx.Sleep);
            if (HasAbilityNow(t, Ab.BattleRage))
                AddEffect(t, new Effect { Id = H5.Combat.Fx.BattleRage, Value = Stats.Get("combat/Creatures/Fortress/BattleRage_AttackBonus", 5),
                    Remaining = Math.Round(Stats.Get("combat/Creatures/Fortress/BattleRage_EffectDuration", 2)), Positive = true, Dispellable = false });
        }
        CheckTreachery(t);
        SpiritLinkFeed(t, totalBefore - Math.Max(0, total));   // exe FUN_008a6e20 @ 008a6f61
        TallyKills(t, killed);   // exe 008a6e20 @ 008a775a, the routine's last step
        if (t.Count <= 0 && !TryRebirth(t)) OnDeath(t, source);
        return killed;
    }

    /// <summary>
    /// Army vf 0x114 = FUN_004db020(creature id, copy flag, n) on the stack's own army (unit vf 0xc), from the creature
    /// damage routine (008a775a: n = the creatures killed) and the resurrecting heal (008a7abe: n = −raised): nothing
    /// for n = 0; the entry with that creature and flag (FUN_004dd180) gets n added and is erased when it reaches 0, a
    /// pair not listed is appended. See <see cref="BattleState.Kills"/>.
    /// </summary>
    void TallyKills(Unit u, int n)
    {
        if (n == 0 || S.Kills == null || u.Kind != UnitKind.Creature || (uint)u.Side >= (uint)S.Kills.Length) return;
        var list = S.Kills[u.Side];
        int i = list.FindIndex(k => k.Creature == u.CreatureId && k.Copy == u.CopyFlag);
        if (i < 0) { list.Add(new KillRecord { Creature = u.CreatureId, Count = n, Copy = u.CopyFlag }); return; }
        if ((list[i].Count += n) == 0) list.RemoveAt(i);
    }

    /// <summary>
    /// Specialisation summons when a (non-summoned) stack dies (exe FUN_00a61310):
    /// Master of Elements (the dead stack's hero, FUN_00a5a5a0) brings terrain elementals:
    /// max(1, trunc(chop(chop(chop(count·HP) · 0.25f) / elementalHP))) + ((level−1)/div)·per + base (00a5a5a0: FILD, FMUL,
    /// FIDIV, plain FISTP under the chop control word);
    /// Soulhunter (the opposing hero, FUN_00a5b440) raises min(count, trunc(chop(chop(level·perLevel) + base))) Manes
    /// (RPGStats +0x870 float, +0x86c integer).
    /// </summary>
    void DeathSummons(Unit t)
    {
        var own = S.Heroes[t.Side];
        if (own.Present && own.Specialization == "HERO_SPEC_MASTER_OF_ELEMENTS")
        {
            string kind = TerrainElemental();
            int elemHp = Math.Max(1, Db.Creature(kind).Health);
            int n = Math.Max(1, (int)X87.Div(X87.Mul(X87.Mul(t.InitialCount, (float)t.BaseHealth), 0.25f), elemHp));
            const string k = "combat/HeroSpecializations/Wizard/MasterOfElements_NumElementals/";
            n += (own.Level - 1) / Math.Max(1, (int)Stats.Get(k + "LevelDivisor", 3)) * (int)Stats.Get(k + "PerDividedLevel", 1) + (int)Stats.Get(k + "Base", 1);
            SummonStackNear(t, kind, n, "HERO_SPEC_MASTER_OF_ELEMENTS", 0);
        }
        var enemy = S.Heroes[1 - t.Side];
        if (enemy.Present && enemy.Specialization == "HERO_SPEC_SOULHUNTER")
        {
            int n = (int)X87.Add(X87.Mul(enemy.Level, (float)Stats.Get("combat/HeroSpecializations/Necromancer/Soulhunter_ManesSummonedPerLevel", 1)),
                                 (int)Stats.Get("combat/HeroSpecializations/Necromancer/Soulhunter_ManesSummonedBase", 0));
            n = Math.Min(t.InitialCount, n);
            if (n > 0)
            {
                var probe = new Unit { Size = Db.Creature("CREATURE_MANES").CombatSize };
                if (NearestFree(probe, t.Pos) is Cell pos)
                {
                    var m = BattleSetup.AddCreature(Db, S, 1 - t.Side, "CREATURE_MANES", n, pos, summoned: true);
                    Emit(new UnitSummoned(m.Id, m.CreatureId, n, m.Side, m.Pos, "HERO_SPEC_SOULHUNTER"));
                }
            }
        }
    }

    internal void Kill(Unit t, int source) => DealDamage(t, t.TotalHealth, source, AttackKind.Other, "KILL", RageAbsorb.None);

    /// <summary>
    /// Deaths at one moment of the exe's action clock (Unit.DiedOrder stands in for unit vf 0x20 = FUN_00a69f00, object
    /// +0x38: the death routine FUN_00a6fa50 raises it only to the HIT time — 00a6fa5d..00a6fa6e; the "death" clip's length
    /// FUN_008b7f10 goes to +0x70 (00a6fbc0..00a6fbd0 / 00a6febf..00a6fecf), which vf 0x20 does not read). The stacks one
    /// blow kills therefore share the value and the pickers (00b3db60, 00988860's caller: strictly larger replaces) take
    /// the first of them in list order. A moment spans one strike's target loop (00a673c0), one spell's damage (the area
    /// resolvers FUN_0085e7c0 / FUN_0085edb0 deal every amount at the cast's time) and the area abilities.
    /// </summary>
    int _momentDepth, _momentStamp;

    internal void BeginMoment() { if (_momentDepth++ == 0) _momentStamp = 0; }
    internal void EndMoment() => _momentDepth--;

    int NextDeathStamp()
    {
        if (_momentDepth == 0) return ++S.Deaths;
        if (_momentStamp == 0) _momentStamp = ++S.Deaths;
        return _momentStamp;
    }

    void OnDeath(Unit t, int source)
    {
        t.Count = 0;
        t.TopHealth = 0;
        t.DiedOrder = NextDeathStamp();
        Emit(new UnitDied(t.Id));
        ReleaseRoots(t);        // exe 008a6e20 @ 008a72c6: vf 0x274 once the stack is dead
        AvatarOfDeathDied(t);   // exe 008a6e20 @ 008a7492 (Battle.Sweep18.cs)
        EndSeductionOf(t);
        foreach (var h in S.Heroes)
            foreach (var key in h.Links.Where(kv => kv.Value == t.Id).Select(kv => kv.Key).ToList())
                h.Links.Remove(key);
        if (t.CreatureId == "ARCANE_CRYSTAL") ArcaneCrystalExplosion(t);   // exe FUN_00a61310 → FUN_00a60e20
        if (t.Kind != UnitKind.Creature) return;
        if (!t.Summoned) DeathSummons(t);
        // Enraged: friendly Enraged stacks gain Attack (p.321).
        if (!t.Summoned)
        {
            double armyPower = S.Units.Where(u => u.Side == t.Side && u.Kind == UnitKind.Creature && !u.Summoned).Sum(u => (double)u.InitialCount * u.Power);
            double killedPower = (double)t.InitialCount * t.Power;
            foreach (var f in S.LivingOf(t.Side).Where(f => HasAbilityNow(f, Ab.Enraged)))
            {
                int bonus = Math.Max(1, (int)Math.Floor(t.BaseAttack * killedPower / Math.Max(1, armyPower)));
                var e = f.GetEffect(H5.Combat.Fx.Enraged);
                AddEffect(f, new Effect { Id = H5.Combat.Fx.Enraged, Value = (e?.Value ?? 0) + bonus, Positive = true, Dispellable = false });
                Emit(new AbilityTriggered(f.Id, Ab.Enraged));
            }
            // Enraged stacks gain FriendlyStackKilledRPEnraged instead (exe FUN_008a3b90).
            foreach (var f in S.LivingOf(t.Side)) RageEvent(f, f.HasEffect(H5.Combat.Fx.Enraged) ? "FriendlyStackKilledRPEnraged" : "FriendlyStackKilledRP");
            SpecOnEnemyStackKilled(1 - t.Side);
            foreach (var f in S.LivingOf(1 - t.Side)) RageEvent(f, "EnemyStackKilledRP");
        }
        // Guardian Angel: when all the knight's troops die, FUN_00988860's caller resurrects the accepted stack with the
        // largest vf 0x20 (first on ties) — the time its last action ended, i.e. the stack that died last (Unit.DiedOrder;
        // the engine took the strongest).
        var h2 = S.Heroes[t.Side];
        if (h2.HasPerk(Sk.GuardianAngel) && !h2.AbilityUses.ContainsKey("GUARDIAN_ANGEL") && !SideHasArmy(t.Side))
        {
            var best = S.Units.Where(u => u.Side == t.Side && u.Kind == UnitKind.Creature && !u.Summoned && !u.Has(Ab.Elemental) && !u.IsClone)
                .OrderByDescending(u => u.DiedOrder).FirstOrDefault();
            if (best != null)
            {
                h2.AbilityUses["GUARDIAN_ANGEL"] = 1;
                Emit(new AbilityTriggered(best.Id, "GUARDIAN_ANGEL"));
                Resurrect(best, GuardianAngelAmount(h2));   // exe 009789b0 case 0xf1
            }
        }
    }

    /// <summary>Heals a stack. With resurrect, dead creatures come back up to the stack's initial size.</summary>
    /// <summary>
    /// Drain heal (exe 00a59d4e..00a59d6e): FIMUL damage, FADD 0.5, FISTP in chop mode — each step chopped (x87 _PC_24 |
    /// _RC_CHOP), so the sum is rounded half up only when the product is exact.
    /// </summary>
    internal static float DrainFraction(double? vampirismPercent, float intensity)
        => Math.Max(0f, X87.Add(vampirismPercent is double v ? X87.Mul((float)v, 0.01f) : 0f, intensity));   // 00a59d26..00a59d49

    internal static int DrainHeal(int damage, double frac) => (int)X87.Add(X87.Mul((float)Math.Max(0, frac), damage), 0.5f);

    /// <summary>Exe FUN_00a59c60: no drain from Undead (0xa, dynamic — Vampirism counts), Mechanical (9) or Elemental (0xc) targets.</summary>
    internal bool CanBeDrained(Unit t) =>
        !t.Has(Ab.Elemental) && !t.Has(Ab.Mechanical) && !t.Has(Ab.Undead) && !t.IsWarMachine && !t.IsObject;

    public int Heal(Unit u, int amount, bool resurrect, string by)
    {
        if (amount <= 0 || u.Removed) return 0;
        int max = u.MaxHealthCache;
        int before = u.Count;
        if (resurrect)
        {
            int cap = u.InitialCount * max;
            int total = Math.Min(cap, u.TotalHealth + amount);
            int healed = total - u.TotalHealth;
            if (healed <= 0) return 0;
            SetTotalHealth(u, total);
            TallyKills(u, before - u.Count);   // exe 008a7780 @ 008a7abe
            Emit(new Healed(u.Id, healed, u.Count - before, u.Count, by));
            return healed;
        }
        if (u.Count <= 0) return 0;
        int h = Math.Min(amount, max - u.TopHealth);
        if (h <= 0) return 0;
        u.TopHealth += h;
        Emit(new Healed(u.Id, h, 0, u.Count, by));
        return h;
    }

    void Resurrect(Unit u, int amount)
    {
        if (u.Count <= 0)
        {
            // A dead stack needs a free spot to come back.
            if (!Fits(u, u.Pos)) { var p = NearestFree(u, u.Pos); if (p == null) return; u.Pos = p.Value; }
            u.Effects.Clear();
        }
        Heal(u, amount, resurrect: true, "RESURRECT");
    }

    /// <summary>The retaliatory burns (Fire / Magma Shield, Chilling Bones): FST x; FCOMP 0.5 — below 0.5 nothing is dealt (no resistance roll).</summary>
    void ShieldBurn(Unit t, float amount, string pseudoSpellId, int source, string by)
    {
        if (amount >= 0.5f) DealPerkElementalDamage(t, amount, pseudoSpellId, source, by);
    }

    void DealElementalDamage(Unit t, int amount, string element, int source, string by)
    {
        if (!t.Alive || amount <= 0 || ElementImmune(t, element)) return;
        if (element == Elements.Fire && t.HasEffect(H5.Combat.Fx.MarkOfFire)) amount = (int)(amount * Stats.Get("combat/Creatures/Fortress/MarkOfFire_FireDamageMultiplier", 2));
        DealDamage(t, amount, source, AttackKind.Ability, by);
    }

    // ------------------------------------------------------------------ periodic effects

    void StartOfTurnDamage(Unit u)
    {
        // Searing Aura, poison, venom, Plague and Set Afire: FUN_00bbb900 in the turn start tail (Battle.Sweep18.cs).
        if (u.Alive && HasAbilityNow(u, Ab.Regeneration))
            Heal(u, S.Rng.Range((int)Stats.Get("combat/Creatures/Dungeon/HydraRegenerationMin", 30), (int)Stats.Get("combat/Creatures/Dungeon/HydraRegenerationMax", 50)), false, Ab.Regeneration);
        if (u.Alive && u.GetEffect("SPELL_REGENERATION") is { } regen)
            Heal(u, (int)regen.Value, false, "SPELL_REGENERATION");
        foreach (var f in S.Fields.Where(f => f.Kind == "STORM" && f.Cells.Any(u.Occupies)).ToList())
            if (u.Alive) DealElementalDamage(u, (int)f.Damage, Elements.Air, f.SourceUnit, "CALL_STORM");
    }

    void EndOfTurnFieldDamage(Unit u)
    {
        if (!u.Alive) return;
        // Firewall never hits a stack standing in it (exe: its field interface vtable 00e61818 deals damage only from the
        // cast FUN_0085b790 and from movement / placement FUN_0085bfe0 / FUN_0085c0c0 → FUN_0085b530; its turn tick
        // FUN_0098a950 only counts the duration down) — see combat_sweep_8.md.
        foreach (var f in S.Fields.Where(f => f.Kind == "LIQUID_FLAME" && f.Cells.Any(u.Occupies)).ToList())
        {
            if (!u.Alive) break;
            DealElementalDamage(u, (int)f.Damage, Elements.Fire, f.SourceUnit, Ab.LiquidFlameBreath);
        }
    }

    /// <summary>
    /// The storm penalty points of a stack (exe 008a4b70 @ 008a53d1..008a5427, kept at the creature interface +0x54 and read by
    /// 00a58de0's vf 0x78): the sum of field +0x70 over the kind-5 fields (Call Storm, vtable 00e91e6c) whose 3×3 square
    /// (vf 0x10 = 00c99280: |dx| &lt; 2 and |dy| &lt; 2 round the centre) touches one of the stack's cells — either side's, vf 0x18
    /// (0098b2b0) ignores the unit — capped at trunc(chop(chop(CallStorm_MaxShootPenalty + 0.001f) · 100)), at least 0.
    /// </summary>
    internal int StormShotPenalty(Unit u)
    {
        int sum = 0;
        foreach (var f in S.Fields)
            if (f.Kind == "STORM" && f.Cells.Any(u.Occupies)) sum += (int)f.Power;
        int cap = (int)X87.Mul(X87.Add((float)Stats.Get("combat/Creatures/Academy/CallStorm_MaxShootPenalty", 0.9), 0.001f), 100f);
        return Math.Max(0, Math.Min(sum, cap));
    }

    FieldObject AddField(string kind, int side, List<Cell> cells, double duration, double damage, int source = -1)
    {
        var f = new FieldObject { Id = S.NextFieldId++, Kind = kind, Side = side, Cells = cells, Remaining = duration, Damage = damage, SourceUnit = source };
        S.Fields.Add(f);
        Emit(new FieldChanged(f.Id, kind, cells, false));
        return f;
    }

    // ------------------------------------------------------------------ automatic actors

    /// <summary>
    /// War machine turn; true when it waits for a command. The combat's turn loop (FUN_00af5930 → FUN_00af2c60) first asks
    /// the unit whether it plays itself (unit vf 0xd8; a war machine: FUN_00a75f10, <see cref="MachineIsAutomatic"/>) and
    /// then plays it inside the combat (FUN_00bbcb40: a think FUN_008d27a0(unit, 0) → FUN_008d6a70, its record executed),
    /// before the combat screen (FUN_0053f400) sees the unit. A machine that does not play itself waits for its side's
    /// owner: the player, or the side's combat AI (computer side, auto combat, a combat nobody plays).
    /// </summary>
    bool WarMachineTurn(Unit u)
    {
        if (u.CreatureId == "WAR_MACHINE_CATAPULT" && S.Siege == null) { FinishTurn(u, 0, allowMorale: false); return false; }
        if (MachineIsAutomatic(u) && !S.AiControlled[u.Side] && !S.Simulated) return AutoMachineTurn(u);
        return true;
    }

    /// <summary>
    /// The war machine's vf 0xd8 (FUN_00a75f10, via the thunk 00a76e20 in slot 0xd8 of vtable 00e70594): it plays itself
    /// unless its hero (army vf 0xc) is present and has the machine's perk (hero vf 0x290): Ballista (type 1) HERO_SKILL_BALLISTA
    /// (0x17), Catapult (2) HERO_SKILL_CATAPULT (0x18), First Aid Tent (3) HERO_SKILL_FIRST_AID (0x16) and then also at least two
    /// entries in its castable list (vf 0x248; ours: its abilities, First Aid and the Plague Tent) or a target for its first-aid
    /// entry 0xbd (FUN_00982be0); any other machine (the Ammo Cart) always plays itself.
    /// First 00a75f10 returns 0 (never automatic) when the byte at interface − 0x60 (object +0x6c of the unit base) is set; that
    /// byte is only ever cleared — by the unit base constructor 00a73e70 and the base reset 00a6e400 (unit base vf 0x1c, also
    /// called from the creature 008a6c40 and hero 00bbf400) — and 00a75f10 is its only reader through the unit interface, so it
    /// is always 0 here.
    /// </summary>
    internal bool MachineIsAutomatic(Unit u)
    {
        var h = HeroOf(u);
        if (!h.Present) return true;
        switch (u.CreatureId)
        {
            case "WAR_MACHINE_BALLISTA": return !h.HasPerk(Sk.Ballista);
            case "WAR_MACHINE_CATAPULT": return !h.HasPerk(Sk.Catapult);
            case "WAR_MACHINE_FIRST_AID_TENT":
                if (!h.HasPerk(Sk.FirstAid)) return true;
                var abilities = UnitAbilities(u).ToList();
                if (abilities.Count >= 2) return false;
                return !abilities.Any(ab => ab.Id == "FIRST_AID" && AbilityTargets(ab, Controller(u), u).Count > 0);
            default: return true;
        }
    }

    H5.Combat.AI.OriginalBattleAI? _autoThink;

    /// <summary>
    /// Whether the unit plays itself (unit vf 0xd8, asked by the combat's turn loop FUN_00af2c60 before the combat screen sees
    /// the unit): a war machine per <see cref="MachineIsAutomatic"/>, a siege tower always (kind 4). Its turn is FUN_00bbcb40's
    /// think (FUN_008d27a0(unit, 0) → FUN_008d6a70) and execute on either side, never the army's CCombatAI (no flee decision).
    /// </summary>
    internal bool PlaysItself(Unit u) => u.IsWarMachine ? MachineIsAutomatic(u) : IsSiegeTower(u);

    /// <summary>
    /// A human side's war machine that plays itself (<see cref="MachineIsAutomatic"/>): FUN_00bbcb40 runs the combat AI's
    /// think for it (FUN_008d27a0 with the flag argument 0; no flee decision, unlike the army's CCombatAI vf 0 = 00c97930) and
    /// executes the chosen record — a shot, a heal, a catapult shot, or the "Chose defend" wait (no record at all: the Ammo
    /// Cart). A human side's think level is 5 whatever the game difficulty (FUN_008d0840), so the battle needs no outside
    /// AI settings. Inside an AI's own simulation (<see cref="InThink"/>) the machine waits as a decision point instead.
    /// A computer side's machine waits for that side's AI port, which runs the same think without the flee decision
    /// (<see cref="PlaysItself"/>; the think's level is the side's: FUN_008d0840 reads the side's player).
    /// </summary>
    bool AutoMachineTurn(Unit u)
    {
        if (InThink) return true;
        _autoThink ??= new H5.Combat.AI.OriginalBattleAI { Retreats = false };
        var cmd = _autoThink.Decide(this, Controller(u));
        string? err = cmd switch
        {
            ShootCmd c => DoShoot(c),
            UseAbilityCmd c => DoAbility(c),
            WaitCmd c => DoWait(c),
            DefendCmd c => DoDefend(c),
            _ => "unexpected command",
        };
        // No command to execute (FUN_00bbcb40: a null or invalid record, FUN_006e35e0 false, → LAB_00bbcdb8): a
        // CDefendCreatureCmd (FUN_0054e750, vtable 00e17db8) for the unit is executed instead.
        if (err != null && cmd is not DefendCmd) err = DoDefend(new DefendCmd(u.Id) { Side = Controller(u) });
        if (err == null) return true;   // the command's EndAction already advanced to the next decision
        FinishTurn(u, 0, allowMorale: false);
        return false;
    }

    /// <summary>
    /// A machine or tower whose side's combat AI plays it: the combat screen (FUN_0053f400) hands every unit of a computer
    /// army to the army's NWorld::CCombatAI (FUN_0056fef0 → FUN_0054b650), whose generator FUN_008d6940 has a war-machine
    /// branch (OriginalBattleAI.MachineRecords); a side in auto combat (<see cref="AutoCombatCmd"/>: FUN_0053ee80, the screen
    /// byte set by FUN_0054b930) likewise; a combat nobody plays (quick combat) is played by the combat AI for both armies.
    /// A human army's unit outside auto combat waits for the player unless the army's vf 0x30 (FUN_004d9000) holds.
    /// </summary>
    bool AiDrivesMachine(Unit u) => S.AiControlled[u.Side] || S.Simulated || (S.AutoCombat?[u.Side] ?? false);

    /// <summary>First Aid Tent heal (exe FUN_00977190): 10/20/50/100 by War Machines mastery, +5 per level for
    /// HERO_SPEC_EMPIRIC, then doubled by Ring of Machine Affinity.</summary>
    int TentHealAmount(Unit tent)
    {
        var h = HeroOf(tent);
        int amount = h.SkillLevel(Sk.WarMachines) switch
        {
            Mastery.Basic => 20, Mastery.Advanced => 50, >= Mastery.Expert => 100, _ => 10,
        };
        if (h.Present && h.Specialization == "HERO_SPEC_EMPIRIC") amount += h.Level * 5;
        if (HasMachineAffinityRing(h)) amount *= 2;
        return amount;
    }

    void TentHeal(Unit tent, Unit target)
    {
        tent.Shots = Math.Max(0, tent.Shots - 1);
        Emit(new AbilityTriggered(tent.Id, "FIRST_AID", target.Id));
        Heal(target, TentHealAmount(tent), resurrect: HeroOf(tent).HasPerk(Sk.FirstAid), "FIRST_AID");
        var m = HeroOf(tent).SkillLevel(Sk.WarMachines);
        if (m >= Mastery.Advanced)
            foreach (var e in target.Effects.Where(e => !e.Positive && e.Dispellable && (e.SpellLevel <= (m >= Mastery.Expert ? 3 : 1))).Select(e => e.Id).ToList())
                RemoveEffect(target, e);
    }

    void ObjectTurn(Unit u)
    {
        if (IsSiegeTower(u)) { TowerTurn(u); return; }
        if (u.CreatureId == "SUMMON_HIVE")
        {
            var caster = S.Heroes[u.Side];
            var spell = Db.Spell("SPELL_WASP_SWARM");
            // The candidates (FUN_00bbc310 → FUN_00bbcec0): the opposing army's units (vf 0x10 → vf 0x64) that the cast test
            // FUN_00982010 accepts for the hive's spell — target side, off-field, war machines, invisibility (ValidateSpellTarget)
            // and protection 100 from the immunity table (FUN_0097d2a0, ExeSpellImmune). The engine took living creatures.
            var hm = spell != null ? HiveCastMastery(u, spell) : Mastery.None;
            var target = spell == null ? null : HiveTarget(u, HiveCandidates(u, spell, hm));
            if (spell != null && target != null && caster.Mana >= HeroBaseManaCost(caster, spell))   // exe FUN_008b07f0 (FUN_00a34740)
            {
                caster.Mana -= HeroBaseManaCost(caster, spell);                                         // exe FUN_008b08a0
                Emit(new ManaChanged(Actor.Hero(u.Side), caster.Mana));
                ResolveSpell(u.Id, u.Side, spell, hm, HiveCastPower(u, spell), target, target.Pos, fromHero: false);   // sweep 13
            }
        }
        FinishTurn(u, 0, allowMorale: false);
    }

    internal IEnumerable<Unit> HiveCandidates(Unit hive, SpellDef spell, Mastery m) =>
        S.LivingOf(1 - hive.Side).Where(o => o.Id != hive.Id
            && ValidateSpellTarget(hive.Id, hive.Side, spell, m, o.Id, o.Pos) == null && !ExeSpellImmune(o, spell, spell.Id, null));

    /// <summary>
    /// The stack a frenzied (SPELL_BERSERK) unit goes for, as <see cref="AutoBerserkAttack"/> with any side chooses it: the
    /// nearest stack it can attack this turn, else the nearest stack at all; null when there is none. The combat AI's
    /// value reads it (exe FUN_00bbbbc0(1): FUN_00bbd040 with the attack-path test 00bbb5d0, else with 00bbb070 = any).
    /// </summary>
    internal Unit? BerserkTarget(Unit u)
    {
        var candidates = S.Living.Where(o => o.Id != u.Id && !o.IsObject && !o.IsWarMachine).ToList();
        if (candidates.Count == 0) return null;
        var options = candidates.Select(t => (t, pos: AttackPositions(u, t))).Where(x => x.pos.Count > 0).ToList();
        if (options.Count > 0) return options.OrderBy(x => x.pos.Min(p => Octile(u.Pos, p))).ThenBy(x => x.t.Id).First().t;
        return candidates.OrderBy(t => Distance(u, t)).ThenBy(t => t.Id).First();
    }

    /// <summary>Frenzy / Berserker Rage: attack the nearest unit (any side when frenzied) without retaliation for berserker.</summary>
    bool AutoBerserkAttack(Unit u, bool anySide, bool approach = true)
    {
        var candidates = S.Living.Where(o => o.Id != u.Id && !o.IsObject && (anySide || Controller(o) != Controller(u)) && !o.IsWarMachine).ToList();
        if (candidates.Count == 0) return false;
        var options = candidates.Select(t => (t, pos: AttackPositions(u, t))).Where(x => x.pos.Count > 0).ToList();
        if (options.Count == 0 && !anySide)
            options = S.Living.Where(o => o.Id != u.Id && o.Side == u.Side && !o.IsObject && !o.IsWarMachine)
                .Select(t => (t, pos: AttackPositions(u, t))).Where(x => x.pos.Count > 0).ToList();
        if (options.Count == 0)
        {
            if (!approach) return false;
            var nearest = candidates.OrderBy(t => Distance(u, t)).ThenBy(t => t.Id).First();
            var reach = Reachable(u);
            if (reach.Count > 0) RideByAttack(u, MoveUnit(u, reach.Keys.OrderBy(c => Distance(u, c, nearest, nearest.Pos)).ThenBy(c => c.X).ThenBy(c => c.Y).First()));   // FUN_00c52f90 → 00a66050 unforced
            return false;
        }
        var (target, positions) = options.OrderBy(x => x.pos.Min(p => Octile(u.Pos, p))).ThenBy(x => x.t.Id).First();
        var from = positions.OrderBy(p => Octile(u.Pos, p)).First();
        PerformMeleeAttack(u, target, from);
        return true;
    }

    // ------------------------------------------------------------------ combat start

    void CombatStartEffects()
    {
        MarkDemonHunters();
        foreach (var u in S.Units.Where(u => u.Alive).ToList())
        {
            var mine = S.Heroes[u.Side]; var enemy = S.Heroes[1 - u.Side];
            // Mana Stealer / Mana Destroyer (p.178): ceil(N · ManaStealPerWeekPopulation / weekly growth), exe FUN_0097bd60.
            if (u.Has(Ab.ManaStealer) && enemy.Present)
            {
                int n = ManaDrainAmount(u, enemy.Mana, syphon: false);
                enemy.Mana -= n; Emit(new ManaChanged(Actor.Hero(enemy.Side), enemy.Mana));
                if (mine.Present) { mine.Mana += n; Emit(new ManaChanged(Actor.Hero(mine.Side), mine.Mana)); }
                Emit(new AbilityTriggered(u.Id, Ab.ManaStealer));
            }
            if (u.Has(Ab.ManaDestroyer) && enemy.Present)
            {
                int n = ManaDrainAmount(u, enemy.Mana, syphon: false);
                enemy.Mana -= n; Emit(new ManaChanged(Actor.Hero(enemy.Side), enemy.Mana));
                Emit(new AbilityTriggered(u.Id, Ab.ManaDestroyer));
            }
            if (u.Has(Ab.DemonRaged))
            {
                // Battle start (exe FUN_008aaec0): Absolute Rage gives AbsoluteRageRP and then Memory of our Blood does
                // nothing; otherwise Memory of our Blood gives Range(MinRP/Step, MaxRP/Step)·Step.
                if (mine.HasPerk(Sk.AbsoluteRage)) AddRage(u, (int)Stats.Get("combat/Creatures/Stronghold/DemonRage/AbsoluteRageRP", 500));
                else if (mine.HasPerk(Sk.MemoryOfBlood)) AddRage(u, MemoryOfBloodRage());
                // 008ab4a3..008ab51f (outside the hero block): the army's player (army vf 0xc → vf 4, none for neutrals)
                // with +0x1c8 > 0 gives +0x1c8 · PileOfOurFoes_StartRPBonus (RPGStats +0x4a0, DemonRage +0xa0) through
                // the same rage gain (vf 0x7c).
                int piles = S.PileOfSkulls[u.Side];
                if (piles > 0) AddRage(u, piles * (int)Stats.Get("combat/Creatures/Stronghold/DemonRage/PileOfOurFoes_StartRPBonus", 0));
            }
        }
    }

    // ------------------------------------------------------------------ Blood Rage (p.139, DefaultStats DemonRage)

    /// <summary>
    /// A rage event (DefaultStats DemonRage/<paramref name="key"/>) through the rage gain. <paramref name="action"/> is the gain's
    /// third argument: 1 for the stack's own actions (attack 00a67734, cast 00983934, defend 008a6bf0, wait 008a19a0, bad morale
    /// 004d925e, Battle Elation 008a0e00, Cowardice 00a62dc8, goblin use 00986a29), 0 for what happens to it.
    /// </summary>
    void RageEvent(Unit u, string key, bool action = false)
    {
        if (!u.Alive || !u.Has(Ab.DemonRaged)) return;
        if (key == "BattleElation") { if (HeroOf(u).HasPerk(Sk.BattleElation)) AddRage(u, (int)Stats.Get("combat/Creatures/Stronghold/DemonRage/BattleElation_RPOnGoodMorale", 50), action: true); return; }
        AddRage(u, (int)Stats.Get("combat/Creatures/Stronghold/DemonRage/" + key, 0), action);
    }

    /// <summary>
    /// The part of <paramref name="amount"/> Blood Rage absorbs (exe FUN_00a5b8b0, also used by the prediction 00a63020):
    /// none while the stack has no rage points (vf 0x2d0 ≤ 0) or no hero; else min(pct · amount / 100,
    /// health · count · RP / HealthToRageTransferCoef) in 32-bit integers, pct = DamageAbsorbtionPerHeroSkill[the hero's
    /// Demonic Rage mastery, vf 0x174(0xac)] clamped to 0..100, health = one creature's maximum (vf 0x1a8), count vf 0x1d8.
    /// </summary>
    internal int BloodRageAbsorbed(Unit t, int amount)
    {
        if (t.RagePoints <= 0 || amount <= 0) return 0;
        var h = HeroOf(t);
        if (!h.Present) return 0;
        int hc = unchecked(MaxHealthOf(t) * t.Count);
        if (hc <= 0) return 0;
        int coef = (int)Stats.Get("combat/Creatures/Stronghold/DemonRage/HealthToRageTransferCoef", 2500);
        int pct = Math.Clamp(BloodRageAbsorbPercent((int)h.SkillLevel(Sk.BloodRage)), 0, 100);
        int cap = unchecked(hc * t.RagePoints) / Math.Max(1, coef);
        return Math.Max(0, Math.Min(unchecked(pct * amount) / 100, cap));
    }

    int BloodRageAbsorbPercent(int mastery)
    {
        var list = Stats.Array("combat/Creatures/Stronghold/DemonRage/DamageAbsorbtionPerHeroSkill");
        return mastery >= 0 && mastery < list.Length ? (int)list[mastery] : 0;
    }

    /// <summary>
    /// Blood Rage taking damage (exe FUN_00a5b9d0): absorbed = the part above; when &gt; 0 the stack spends
    /// HealthToRageTransferCoef · absorbed / (health · count) rage points through the rage gain (vf 0x7c = 008a2c20, so
    /// with its multipliers) and the hero's skill entry is logged (00c9b210: skill 0xac, damage = absorbed, dead = the rage
    /// actually lost, index 0 from the damage pipeline, 1 from the kills path — Value 0 here). Returns amount − absorbed.
    /// </summary>
    int BloodRageAbsorb(Unit t, int amount, bool reduce)
    {
        int absorbed = BloodRageAbsorbed(t, amount);
        if (absorbed <= 0) return amount;
        int hc = unchecked(MaxHealthOf(t) * t.Count);
        int coef = (int)Stats.Get("combat/Creatures/Stronghold/DemonRage/HealthToRageTransferCoef", 2500);
        int lost = -AddRage(t, -(unchecked(coef * absorbed) / hc));
        Emit(new AbilityTriggered(Actor.Hero(HeroOf(t).Side), Sk.BloodRage, t.Id, reduce ? absorbed : 0, lost));
        return amount - absorbed;
    }

    /// <summary>
    /// The rage gain (exe FUN_008a2c20, rage interface vf 0x7c) — returns the points actually added. Nothing for a stack
    /// without Blood Rage (008a16b0 = <see cref="AiBloodRage"/>: also none when the army has no hero or its hero lacks
    /// HERO_SKILL_DEMONIC_RAGE, e.g. MMH 5.5 duel preset 21's Ranger Hero3C with an orc army) or for 0 points. A hypnotized or seduced stack (effects 0x14 / 0x148) gets
    /// ActionRPUnderHypnotize instead for its own actions and nothing from positive events (losses still apply); then
    /// RPCoefUnderBerserk while berserk (0x12) and RPCoefPowerOfBlood with Power of Blood (0xb8), each trunc(chop(rp · coef))
    /// (008a2d1e..008a2d9b), then + ((level − 1) / LevelDivisor) · PerDividedLevel + Base when the army hero carries the
    /// Demon Hunter mark 0xcc (008a2df9). The points are added without a floor (+0x84 may go below 0, 008a2e57).
    /// Between the hypnosis rule and the coefficients a Forgetfulness-struck stack (0x11) adds
    /// ForgetfullnessRPBonusPerTrained · effect +0x20 + ForgetfullnessRPBonusBase (008a2ce7..008a2cfa; RPGStats DemonRage
    /// +0x70 / +0x6c). +0x20 is the cast's mastery: the effect value getter FUN_004e3e40 passes it as the mastery (EDX) of
    /// FUN_00a34ca0 with the power +0x28 and the spell +0x38.
    /// </summary>
    internal int AddRage(Unit u, int rp, bool action = false)
    {
        if (!u.Alive || !AiBloodRage(u) || rp == 0) return 0;
        var h = HeroOf(u);
        const string k = "combat/Creatures/Stronghold/DemonRage/";
        if (u.HasEffect("SPELL_HYPNOTIZE") || u.HasEffect(H5.Combat.Fx.Seduced))
            rp = action ? (int)Stats.Get(k + "ActionRPUnderHypnotize", -50) : rp >= 0 ? 0 : rp;
        if (u.GetEffect("SPELL_FORGETFULNESS") is { } forgotten)
            rp += (int)Stats.Get(k + "ForgetfullnessRPBonusPerTrained", -5) * (int)forgotten.Mastery + (int)Stats.Get(k + "ForgetfullnessRPBonusBase", -5);
        if (u.HasEffect("SPELL_BERSERK")) rp = (int)X87.Mul(rp, (float)Stats.Get(k + "RPCoefUnderBerserk", 1));
        if (h.HasPerk(Sk.Bloodfire)) rp = (int)X87.Mul(rp, (float)Stats.Get(k + "RPCoefPowerOfBlood", 1.5));
        if (h.Present && h.AbilityUses.ContainsKey(DemonHunterMark))
        {
            const string d = k + "DemonHunter_RPBonusPerHeroLevel/";
            rp += (h.Level - 1) / Math.Max(1, (int)Stats.Get(d + "LevelDivisor", 1)) * (int)Stats.Get(d + "PerDividedLevel", 2) + (int)Stats.Get(d + "Base", 10);
        }
        u.RagePoints += rp;
        UpdateRageLevel(u);
        return rp;
    }

    /// <summary>
    /// The rage level (exe FUN_008a84e0 with FUN_008a1640 / FUN_008a2b20): the highest level whose threshold the points
    /// reach, capped at the hero's Blood Rage mastery (vf 0x174(0xac)); with Ultimate mastery (&gt; 3) each threshold is
    /// trunc(chop((1 − UltimateBloodRage_RageForLevelDecrease) · RPForLevel)).
    /// </summary>
    void UpdateRageLevel(Unit u)
    {
        var h = HeroOf(u);
        const string k = "combat/Creatures/Stronghold/DemonRage/";
        int mastery = (int)h.SkillLevel(Sk.BloodRage);
        int level = 0;
        for (int l = 1; l <= 3; l++)
        {
            int thr = (int)Stats.Get($"{k}RPForLevel{l}", l * 300);
            if (mastery > 3) thr = (int)X87.Mul(X87.Sub(1f, (float)Stats.Get(k + "UltimateBloodRage_RageForLevelDecrease", 0.25)), thr);
            if (thr <= u.RagePoints) level = l;
        }
        level = Math.Min(level, mastery);
        if (level != u.RageLevel)
        {
            u.RageLevel = level;
            Emit(new AbilityTriggered(u.Id, "BLOOD_RAGE_" + level));
            RageHealthRefresh(u);
        }
    }

    /// <summary>
    /// The health refresh after a rage level change (exe FUN_008a8260(old health, time) from 008a84e0, the old health
    /// vf 0x1a8 read before the level effects change): the count stays; when the creature health rose, the top creature
    /// gains the difference (record [1] − old + new), then a top above the new health is cut to it. The engine scaled the
    /// whole stack's health by new / old and recounted.
    /// </summary>
    void RageHealthRefresh(Unit u)
    {
        int oldMax = u.MaxHealthCache, newMax = MaxHealthOf(u);
        u.MaxHealthCache = newMax;
        if (u.Count <= 0) return;
        if (oldMax < newMax) u.TopHealth += newMax - oldMax;
        if (newMax < u.TopHealth) u.TopHealth = newMax;
    }

    /// <summary>Key in the hero's AbilityUses for the Demon Hunter mark (exe effect 0xcc on the combat hero).</summary>
    internal const string DemonHunterMark = "SPELL_SPEC_DEMON_HUNTER";

    /// <summary>
    /// The Demon Hunter mark (exe combat hero set-up FUN_00c55450, 00c556c9..00c55729): a hero with the specialisation
    /// (HasSpecialization 0x50) whose enemy army (vf 0x10) holds a creature of town 8 (Inferno) at the set-up gets effect
    /// 0xcc for the whole battle; the rage gain then adds its bonus.
    /// </summary>
    void MarkDemonHunters()
    {
        for (int side = 0; side < 2; side++)
        {
            var h = S.Heroes[side];
            if (h.Present && h.Specialization == "HERO_SPEC_DEMON_HUNTER"
                && S.Units.Any(d => d.Side == 1 - side && d.Alive && d.Kind == UnitKind.Creature && d.Town == Towns.Inferno))
                h.AbilityUses[DemonHunterMark] = 1;
        }
    }
}

/// <summary>How damage reaches a stack: the damage pipeline (00a61600) reduces it, the kills path (00a61530) only spends the
/// shield pool and the rage, None removes the health directly.</summary>
public enum RageAbsorb { Reduce, SpendOnly, None }
