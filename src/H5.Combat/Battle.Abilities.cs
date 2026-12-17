using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat;

// Hero direct attacks, hero special abilities and creature activated abilities.
public sealed partial class Battle
{
    public enum AbilityTargeting { None, Friend, Enemy, Any, Cell, DeadFriend }

    public sealed record AbilityInfo(string Id, AbilityTargeting Targeting, bool NeedsAdjacency = false);

    // ------------------------------------------------------------------ hero attack (p.302-303)

    /// <summary>
    /// Creatures killed by a hero strike: linear in hero level per tier between DefaultStats level-1 and level-31 values.
    /// Exe 00bc1a50 (00bc1b09..00bc1b54): chop(chop(chop(chop(l30 − l1) · (level − 1)) · 0.033333335f (00e84984)) + l1),
    /// every step under the game's x87 control word.
    /// </summary>
    public double HeroKills(int level, int tier)
    {
        var l1 = Stats.Array("combat/HeroSkills/Melee/HeroDamageLevel1");
        var l30 = Stats.Array("combat/HeroSkills/Melee/HeroDamageLevel30");
        int i = Math.Clamp(tier, 1, 8) - 1;
        float a = l1.Length > i ? (float)l1[i] : 1f, b = l30.Length > i ? (float)l30[i] : 1f;
        return X87.Add(X87.Mul(X87.Mul(X87.Sub(b, a), level - 1), 0.033333335f), a);
    }

    /// <summary>
    /// Hero strike base damage (exe FUN_00bc1b90): kills fraction for (level + bonus) x target health, then the
    /// Offender specialisation trunc((level x Offender_HeroAttackDamageBonusPerLevel + 1) x damage); at least 1.
    /// </summary>
    public int HeroStrikeDamage(HeroState h, Unit t, int levelBonus, bool holyCharge = false, bool plain = false)
    {
        // 00bc1b58..00bc1b64: FIMUL health, FISTP under an explicit chop control word
        int dmg = Math.Max(1, X87.Fist(X87.Mul(HeroKills(h.Level + levelBonus, t.IsObject ? 8 : t.Tier), MaxHealthOf(t))));
        if (holyCharge) dmg = HolyChargeDamage(h, dmg);   // exe 00bc1dc9..00bc1e5f: before the week and Offender
        dmg = MoonWeek.MightDamage(dmg, S.Week);   // exe 00bc1c78: Might weeks, after the base strike
        // exe 00bc1c7d..00bc1d05: Deadeye Shot (perk 0x41) on a plain strike (param 0) at a favoured enemy: max(2·dmg, the
        // target's top-creature health vf 0x1d4) — before Offender and before 008cf270's critical roll.
        if (plain && h.HasPerk(Sk.DeadeyeShot) && h.FavoriteEnemies.Count > 0 && IsFavoredEnemy(h, t))
            dmg = Math.Max(dmg * 2, t.TopHealth);
        if (h.Specialization == "HERO_SPEC_OFFENDER")
            dmg = X87.Fist(X87.Mul(X87.Add(X87.Mul(h.Level, (float)Stats.Get("combat/HeroSpecializations/Barbarian/Offender_HeroAttackDamageBonusPerLevel", 0.05)), 1f), dmg));   // 00bc1d5a..00bc1d7f
        return Math.Max(1, dmg);
    }

    string? DoHeroAttack(HeroAttackCmd c)
    {
        if (CheckHeroActive(c, out var h) is { } e) return e;
        var t = S.Unit(c.TargetId);
        if (t == null || !t.Alive || t.OffField || Controller(t) == c.Side || IsSiegeTower(t)) return "invalid target";
        if (t.HasEffect(H5.Combat.Fx.Invisible)) return "target is invisible";
        if (t.CreatureId == "BLADE_BARRIER") return "blade barrier cannot be hit by the hero";
        // exe FUN_00bc1b90: Deadeye Shot (HERO_SKILL_SNIPE_DEAD) raises the plain strike's level by 3.
        HeroStrike(h, t, levelBonus: h.HasPerk(Sk.DeadeyeShot) ? 3 : 0, friendly: false, plain: true);
        EndAction(Actor.Hero(c.Side), HeroStrikeAtb(h), false);
        return null;
    }

    /// <summary>
    /// The hero's ATB after a strike (exe FUN_008ce8e0, from 008cf270 for every strike kind but 0x35 / 0x38 / 0x131 and from
    /// Rain of Arrows 00984e60): a Ranger (class 2) with 2+ Hunters pieces (set 7) takes Hunters_2_ShootersATBLessPercents
    /// (RPGStats +0x11a8), a Barbarian (class 8) with 2+ Ogres pieces (set 8) Ogres_2Barbarian_HeroAttack_ATBLessPercents
    /// (+0x11b4); ATB = max(0, min(percent · 0.01f, 1.25)) through vf 0x18c; otherwise 0.
    /// </summary>
    internal double HeroStrikeAtb(HeroState h)
    {
        int pct;
        if (h.Class == "HERO_CLASS_RANGER" && Specials.Pieces(h, Specials.Hunters) >= 2)
            pct = (int)Stats.Get("ArtifactsSetsEffectsConsts/Hunters_2_ShootersATBLessPercents", 0);
        else if (h.Class == "HERO_CLASS_BARBARIAN" && Specials.Pieces(h, Specials.Ogres) >= 2)
            pct = (int)Stats.Get("ArtifactsSetsEffectsConsts/Ogres_2Barbarian_HeroAttack_ATBLessPercents", 0);
        else return 0;
        float v = X87.Mul(pct, 0.01f);   // FILD · DAT_00e15a80 (0x3c23d70a)
        return v == 0f ? 0 : Math.Max(0f, Math.Min(v, 1.25f));
    }

    /// <summary>Critical chance of a hero strike in percent (exe 008cf406-008cf443), capped at 100.</summary>
    internal int HeroCritChance(HeroState h, bool powerfulBlow) => Math.Min(100,
        (h.HasPerk(Sk.ExcruciatingStrike) ? (int)Stats.Get("combat/HeroSkills/DemonLord/CriticalStrike_ChanceToWork", 30) : 0)
        + (powerfulBlow ? (int)Stats.Get("combat/HeroSkills/Barbarian/PowerfullBlow_ChanceToCritical", 10) : 0));

    /// <summary>The exe's ability roll with no attacker (FUN_00a5a170(0, …)): ≥100 always, ≤0 never, else Range(0,100) &lt; chance.</summary>
    bool HeroRoll(int chance) => chance >= 100 || (chance > 0 && ObstacleGenerator.RandInclusive(S.Rng, 0, 100) < chance);

    /// <summary>
    /// A hero strike (exe FUN_008cf270). <paramref name="plain"/> = the hero's normal attack (no strike spell);
    /// <paramref name="powerfulBlow"/> = the Powerful Blow follow-up (SPELL_EFFECT_POWERFULL_BLOW).
    /// </summary>
    /// <summary>
    /// Death Scream factor (exe 00989fd0 / 00989c40 case 0x3b): f = the Dark Emissary multiplier (RPGStats +0x65c, else 1),
    /// chop(f + the integer set constant) with 2+ Necromancers pieces (FUN_004d8d60): BansheeWhail_DeMorale (+0x1188) for
    /// morale, BansheeWhail_DeLuck (+0x118c, the next field) for luck.
    /// </summary>
    internal float DeathScreamFactor(HeroState h, string setConstant)
    {
        float f = h.Specialization == "HERO_SPEC_DARK_EMISSARY" ? (float)Stats.Get("combat/HeroSkills/Necromancer/DarkEissary_DeathScreamMultiplier", 2) : 1f;
        if (Specials.Pieces(h, Specials.Necromancers) > 1) f = X87.Add((int)Stats.Get(setConstant, 1), f);
        return f;
    }

    /// <summary>Lions set (exe 008cf7ff): a Knight (class 1) with 2+ Lions pieces marks the strike's target with
    /// SPELL_ARTFSET_LIONS_DEMORALIZED (0x129) — permanent, never stacked.</summary>
    internal void LionsMark(HeroState h, Unit t)
    {
        if (h.Class == "HERO_CLASS_KNIGHT" && Specials.Pieces(h, Specials.Lions) >= 2 && !t.HasEffect(LionsDemoralized))
            AddEffect(t, new Effect { Id = LionsDemoralized, SourceSide = h.Side, Dispellable = false });
    }

    void HeroStrike(HeroState h, Unit t, int levelBonus, bool friendly, double extraMult = 1, bool plain = false, bool powerfulBlow = false, bool holyCharge = false, bool imbue = true)
    {
        int actor = Actor.Hero(h.Side);
        Emit(new AttackStarted(actor, t.Id, AttackKind.Hero));
        // exe 008cf2ef: the incorporeal test 00a5c1c0 first; a miss skips the whole strike (008cf385 → 008cfaf5: no
        // critical / favoured roll, no damage, no imbued cast, none of the strike's riders).
        if (IncorporealMiss(t)) { Emit(new Missed(actor, t.Id, "incorporeal")); return; }
        double dmg = HeroStrikeDamage(h, t, levelBonus, holyCharge, plain) * extraMult;
        if (!friendly)
        {
            // exe 008cf3f8-008cf470: one critical roll, chance = Critical Strike's CriticalStrike_ChanceToWork (if
            // known) + PowerfullBlow_ChanceToCritical (Powerful Blow strikes), capped at 100 → damage x2.
            if (HeroRoll(HeroCritChance(h, powerfulBlow)))
            { dmg *= 2; if (h.HasPerk(Sk.ExcruciatingStrike)) Emit(new AbilityTriggered(actor, Sk.ExcruciatingStrike, t.Id)); }
            if (plain && h.FavoriteEnemies.Count > 0 && IsFavoredEnemy(h, t))
            {
                // Deadeye Shot's doubling is in HeroStrikeDamage (00bc1b90); 008cf4a1 skips the favoured roll with it.
                // exe 008cf48d-008cf511: a plain strike without Deadeye Shot doubles against a favoured enemy on a
                // fixed 40% (EDX = 0x28) ability roll.
                // The flag (008cf50c) picks the favoured texts of the strike's entry: AttackFavored (00c9a590) or
                // Critical Strike's index 1 (00c9b210).
                if (!h.HasPerk(Sk.DeadeyeShot) && HeroRoll(40))
                { dmg *= 2; Emit(new AbilityTriggered(actor, "FAVOURED_ENEMY_CRITICAL", t.Id)); }
            }
        }
        // exe 008cf54c..008cf5bf / FUN_0097ea20: with Imbue Arrow the strike damage is queued and dealt by the queue flush,
        // which comes before the imbued cast for a spell without damage and after it for a damage spell (ImbueSpellFirst).
        if (!friendly && imbue && ImbueSpellFirst(h))
        {
            ImbuedCast(h, t);
            if (t.Alive) DealDamage(t, (int)dmg, actor, AttackKind.Hero, null);
        }
        else
        {
            DealDamage(t, (int)dmg, actor, AttackKind.Hero, null);
            if (!friendly && imbue) ImbuedCast(h, t);
        }
        RageEvent(t, "ReceiveHeroAttackRP");
        if (!t.Alive || friendly) return;
        // exe 008cf673..008cf8a1: Suffering Strike (HasSkill 0x5f → SPELL_WEAKNESS, 008cf692), then the Lions mark, then
        // Stunning Blow (ATB − StunningBlow_ATBDrop, 008cf875); the barbarian twin passes HasSkill(0x5f) via FUN_00875410.
        if ((h.HasPerk(Sk.SufferingStrike) || h.HasPerk(Sk.BarbSufferingStrike)) && Db.Spell("SPELL_WEAKNESS") is { } suf)
            ApplyEffectSpell(actor, h.Side, suf, HeroMastery(h, suf), HeroSpellPower(h, suf), t, h.Level, h);
        LionsMark(h, t);
        // ATB setter vf 0x18c → FUN_00a2d6a0: min(x, 1.25) (FUN_00465610), no lower bound.
        if (h.HasPerk(Sk.StunningBlow))
        {
            AddAtb(t.Id, -Stats.Get("combat/HeroSkills/Barbarian/StunningBlow_ATBDrop", 0.1), cap: 1.25);
            // 008cfaac..008cfadf: then the log entry SkillTexts HERO_SKILL_STUNNING_BLOW (0xb4), source the hero, target the stack.
            Emit(new AbilityTriggered(Actor.Hero(h.Side), Sk.StunningBlow, t.Id));
        }
    }

    /// <summary>
    /// Rain of Arrows' strikes (exe FUN_0097ec10, 0097ee39..0097ef66): per victim the damage is the hero's vf 8 = FUN_00bc1b90
    /// (spell 0x3d: level + 3) handed straight to the damage queue (CCombat vf 0x14 → vf 0, 0097ef1b) — FUN_008cf270 is never
    /// called, so no incorporeal test, critical roll or Suffering Strike / Lions / Stunning Blow rider; then FUN_0097ea20 casts
    /// the imbued spell (every victim, or only the Hypnotize pick), flushing the queue before a paid spell without damage
    /// (FUN_00976b90 = 0); the queue is flushed once more after the loop (0097efa0, vf 8).
    /// </summary>
    void RainOfArrows(HeroState h, List<Unit> victims, int pick)
    {
        int actor = Actor.Hero(h.Side);
        var queued = new List<(Unit u, int dmg)>();
        void Flush()
        {
            foreach (var (u, dmg) in queued)
                if (u.Alive) { DealDamage(u, dmg, actor, AttackKind.Hero, null); RageEvent(u, "ReceiveHeroAttackRP"); }
            queued.Clear();
        }
        for (int i = 0; i < victims.Count; i++)
        {
            var t = victims[i];
            Emit(new AttackStarted(actor, t.Id, AttackKind.Hero));
            queued.Add((t, HeroStrikeDamage(h, t, levelBonus: 3)));
            if (pick >= 0 && pick != i) continue;
            // 0097ea20: no imbued spell → nothing; a paid spell whose damage (FUN_00976b90) is 0 flushes before the cast.
            if (h.ImbuedSpell is { } id && Db.Spell(id) is { } sp && t.Alive && h.Mana >= HeroManaCost(h, sp)
                && !SpellDamageSpells.Contains(BaseSpell(id)))
                Flush();
            ImbuedCast(h, t);
        }
        Flush();
    }

    // ------------------------------------------------------------------ hero linked abilities

    /// <summary>Mark of the Damned: the marked creature is struck by the Demon Lord before attacking (p.141).</summary>
    void MarkOfTheDamnedTrigger(Unit attacker)
    {
        var e = Enemy(Controller(attacker));
        if (attacker.Alive && e.Present && e.Links.TryGetValue(Sk.MarkOfDamned, out var id) && id == attacker.Id)
        {
            Emit(new AbilityTriggered(Actor.Hero(e.Side), Sk.MarkOfDamned, attacker.Id));
            HeroStrike(e, attacker, levelBonus: 3, friendly: false);
        }
    }

    /// <summary>Retaliation Strike: the knight strikes every enemy attacking the guarded creature (p.144).</summary>
    void RetaliationStrikeTrigger(Unit attacker, Unit target)
    {
        var h = S.Heroes[target.Side];
        if (!attacker.Alive || !h.Present || !h.Links.TryGetValue(Sk.RetaliationStrike, out var id) || id != target.Id) return;
        Emit(new AbilityTriggered(Actor.Hero(h.Side), Sk.RetaliationStrike, attacker.Id));
        HeroStrike(h, attacker, levelBonus: 3, friendly: false, holyCharge: true);
    }

    /// <summary>Powerful Blow: the hero follows up the linked creature's attacks (p.139).</summary>
    void PowerfulBlowFollowUp(Unit u, Unit t, bool melee)
    {
        var h = HeroOf(u);
        if (!t.Alive || !h.Links.TryGetValue(Sk.PowerfulBlow, out var id) || id != u.Id) return;
        // exe FUN_00bc1b90: SPELL_EFFECT_POWERFULL_BLOW strikes always get +3 levels; the critical chance is
        // rolled inside HeroStrike (FUN_008cf270).
        HeroStrike(h, t, levelBonus: 3, friendly: false, powerfulBlow: true);
    }

    /// <summary>Hero special abilities available now (each id is used with UseAbilityCmd and ActorId = hero).</summary>
    public IEnumerable<AbilityInfo> HeroAbilities(HeroState h)
    {
        if (h.HasPerk(Sk.DivineGuidance)) yield return new("DIVINE_GUIDANCE", AbilityTargeting.Friend);
        if (h.HasPerk(Sk.RetaliationStrike)) yield return new("RETALIATION_STRIKE", AbilityTargeting.Friend);
        if (h.HasPerk(Sk.Benediction) && !h.AbilityUses.ContainsKey("BENEDICTION")) yield return new("BENEDICTION", AbilityTargeting.None);
        if (h.HasPerk(Sk.MarkOfDamned)) yield return new("MARK_OF_DAMNED", AbilityTargeting.Enemy);
        if (h.HasPerk(Sk.MarkOfNecromancer)) yield return new("MARK_OF_NECROMANCER", AbilityTargeting.Any);
        if (h.HasPerk(Sk.BansheeHowl) && !h.AbilityUses.ContainsKey("BANSHEE_HOWL")) yield return new("BANSHEE_HOWL", AbilityTargeting.None);
        if (h.HasPerk(Sk.RainOfArrows) && h.FavoriteEnemies.Count > 0) yield return new("RAIN_OF_ARROWS", AbilityTargeting.None);
        if (h.HasPerk(Sk.PowerfulBlow)) yield return new("POWERFUL_BLOW", AbilityTargeting.Friend);
        if (h.HasPerk(Sk.ConsumeCorpse) && S.Units.Any(u => !u.Alive && u.Kind == UnitKind.Creature && !u.Removed)) yield return new("CONSUME_CORPSE", AbilityTargeting.DeadFriend);
        foreach (var more in HeroAbilities2(h)) yield return more;
    }

    string? DoHeroAbility(UseAbilityCmd c)
    {
        if (CheckHeroActive(c, out var h) is { } e) return e;
        var info = HeroAbilities(h).FirstOrDefault(a => a.Id == c.Ability);
        if (info == null) return "ability not available";
        var t = c.TargetId is int tid ? S.Unit(tid) : null;
        if (TargetError(info, c.Side, t) is { } te) return te;
        // 00986bfe..00986c4c: the stack must be of the hero's own army and hold a rune to refresh (FUN_00419cb0).
        // exe FUN_0097f610 case 0x103 (the target test of the book entry): FUN_00419cb0 lists no refreshable rune → refused with
        // COMBAT_RUNIC_CANT_REFRESH.
        if (c.Ability == RefreshRuneAbility && t!.Side != h.Side) return "needs a friendly target";
        if (c.Ability == RefreshRuneAbility && RefreshableRunes(h, t!).Count == 0) return "COMBAT_RUNIC_CANT_REFRESH";
        int actor = Actor.Hero(c.Side);
        double reset = 0;
        Emit(new AbilityTriggered(actor, c.Ability, t?.Id));
        if (DoHeroAbility2(h, c, t, ref reset))
        {
            if (reset >= 0) EndAction(actor, reset, false);   // negative: the ability takes no turn
            return null;
        }
        switch (c.Ability)
        {
            case "DIVINE_GUIDANCE":
                AddAtb(t!.Id, Stats.Get("combat/HeroSkills/Knight/Encourage_ATBIncrease", 0.33));    // p.118
                break;
            case "RETALIATION_STRIKE": h.Links[Sk.RetaliationStrike] = t!.Id; reset = 0.5; break;
            case "MARK_OF_DAMNED": h.Links[Sk.MarkOfDamned] = t!.Id; reset = 0.5; break;
            case "MARK_OF_NECROMANCER": SpiritLinkCast(h, t!); reset = 0.5; break;
            case "POWERFUL_BLOW": h.Links[Sk.PowerfulBlow] = t!.Id; reset = 0.5; break;
            case "BENEDICTION":
                h.AbilityUses["BENEDICTION"] = 1;
                // Prayer bonus (attack/defence/morale) = the integer Prayer_DefenceBonus (RPGStats +0x59c): attack and
                // defence add it plainly (exe 00989790 / 0098a430 case 0x36); only morale scales it for a White Knight
                // caster (00989fd0 case 0x36, see MoraleOf).
                double prayer = (int)Stats.Get("combat/HeroSkills/Knight/Prayer_DefenceBonus", 1);
                foreach (var u in S.LivingOf(c.Side).Where(u => u.Kind == UnitKind.Creature && !IsUndeadLike(u) && !u.Has(Ab.Mechanical)).ToList())
                    AddEffect(u, new Effect { Id = H5.Combat.Fx.Benediction, Value = prayer, Remaining = PrayerTurns(h.Level), Positive = true, SourceSide = c.Side });
                break;
            case "BANSHEE_HOWL":
                h.AbilityUses["BANSHEE_HOWL"] = 1;
            {
                // Value / Value2: the morale / luck factors of exe 00989fd0 / 00989c40 case 0x3b (MoraleOf, LuckOf).
                float moraleF = DeathScreamFactor(h, "ArtifactsSetsEffectsConsts/Necromancers_2Necromancer_BansheeWhail_DeMorale");
                float luckF = DeathScreamFactor(h, "ArtifactsSetsEffectsConsts/Necromancers_2Necromancer_BansheeWhail_DeLuck");
                foreach (var u in S.LivingOf(1 - c.Side).Where(IsLiving).ToList())
                    AddEffect(u, new Effect { Id = H5.Combat.Fx.BansheeHowl, Value = moraleF, Value2 = luckF,
                        Remaining = 2 + Stats.Get("combat/HeroSkills/DeathScreamLevelMultiplier", 0.25) * h.Level, SourceSide = c.Side, Dispellable = false });
                if (Specials.Pieces(h, Specials.Necromancers) >= 2) reset = 0.5;
            }
                break;
            case "RAIN_OF_ARROWS":
            {
                // exe FUN_0097ec10: the strikes first (vf 0x12c, spell 0x3d), then per victim the imbued spell
                // (FUN_0097ea20) — Hypnotize only on one victim drawn with the army RNG (vf 0x10(n)) (sweep 10).
                var victims = S.LivingOf(1 - c.Side).Where(u => IsFavoredEnemy(h, u)).ToList();
                int pick = h.ImbuedSpell == "SPELL_HYPNOTIZE" && victims.Count > 0 ? S.Rng.Next(victims.Count) : -1;
                RainOfArrows(h, victims, pick);
                reset = HeroStrikeAtb(h);   // 00984e53..00984e60: FUN_008ce8e0 (hero vf 0x74 is a cast, never null)
                break;
            }
            case "CONSUME_CORPSE":
            {
                var corpse = t!;
                int hp = corpse.InitialCount * corpse.BaseHealth;
                // exe FUN_0097b690 (0097b6f0..0097b7e0): r = chop(1 / clamp(HPForOneMana, 0.1, 1000)); v = max(1, chop(HP · r));
                // the missing mana when it is <= v, else trunc(v) (FISTP under the chop control word).
                float perMana = Math.Clamp((float)Stats.Get("combat/HeroSkills/DemonLord/ConsumeCorpseHPForOneMana", 30), 0.1f, 1000f);
                float v = X87.Mul(hp, X87.Div(1.0, perMana));
                if (v <= 1f) v = 1f;
                int missing = Math.Max(0, h.MaxMana - h.Mana);
                int mana = missing <= v ? missing : (int)v;
                h.Mana = Math.Min(h.MaxMana, h.Mana + mana);
                corpse.Removed = true;
                Emit(new ManaChanged(actor, h.Mana));
                // Exploding Corpses: the consumed corpse explodes as a hero Fireball at its cell (exe FUN_0097b690 →
                // FUN_0085eaa0 / FUN_0085e7c0), power from the corpse — ExplodeCorpse (Battle.Sweep11.cs).
                if (h.HasPerk("HERO_SKILL_EXPLODING_CORPSES"))
                {
                    ExplodeCorpse(h, c.Side, corpse);
                    CheckEnd();
                }
                // 0097bbbf..0097bbf8: after the explosion (which alone needs HasSkill 0x5d), every consumption logs SkillTexts
                // HERO_SKILL_EXPLODING_CORPSES (0x5d): source the hero, target the dead stack, damage the mana.
                Emit(new AbilityTriggered(actor, "HERO_SKILL_EXPLODING_CORPSES", corpse.Id, mana));
                break;
            }
        }
        EndAction(actor, reset, false);
        return null;
    }

    string? TargetError(AbilityInfo info, int side, Unit? t)
    {
        switch (info.Targeting)
        {
            case AbilityTargeting.None: return null;
            case AbilityTargeting.Cell: return null;
            case not AbilityTargeting.DeadFriend when t is { OffField: true }: return "invalid target";
            case AbilityTargeting.DeadFriend when info.Id == Ab.ResurrectAllies:
                return t == null ? "needs a target" : null;   // living or dead friends: ResurrectAlliesRefusal (sweep 13)
            case AbilityTargeting.DeadFriend:
                return t == null || t.Alive || t.Removed || t.Kind != UnitKind.Creature ? "needs a corpse" : null;
        }
        if (t == null || !t.Alive || t.IsObject) return "needs a target";
        if (info.Targeting == AbilityTargeting.Friend && Controller(t) != side) return "needs a friendly target";
        if (info.Targeting == AbilityTargeting.Enemy && Controller(t) == side) return "needs an enemy target";
        return null;
    }

    // ------------------------------------------------------------------ creature activated abilities

    /// <summary>Activated abilities the unit can use this turn.</summary>
    public IEnumerable<AbilityInfo> UnitAbilities(Unit u)
    {
        bool Once(string id) => !u.AbilityUses.ContainsKey(id);
        var h = HeroOf(u);
        if (u.CreatureId == "WAR_MACHINE_FIRST_AID_TENT")
        {
            if (u.Shots > 0) yield return new("FIRST_AID", AbilityTargeting.Friend);
            if (u.Shots > 0 && h.HasPerk(Sk.PlagueTent)) yield return new("PLAGUE_TENT", AbilityTargeting.Enemy);   // damage = heal amount
            yield break;
        }
        if (u.CreatureId == "WAR_MACHINE_CATAPULT")
        {
            if (S.Siege != null && CatapultTargets().Count > 0) yield return new("CATAPULT_SHOT", AbilityTargeting.Cell);
            yield break;
        }
        if (u.IsWarMachine || u.IsObject) yield break;
        // No per-combat limit: the Paladin has no ability charges (SpellPoints1 = 0) and Lay Hands costs no mana,
        // unlike charge-limited abilities such as Resurrect Allies (SpellPoints1 = 1). See docs/rules/EXE_FINDINGS.md.
        if (u.Has(Ab.LayHands)) yield return new(Ab.LayHands, AbilityTargeting.Friend, NeedsAdjacency: false);
        if (u.Has("ABILITY_SEDUCE") && Once("ABILITY_SEDUCE")) yield return new("ABILITY_SEDUCE", AbilityTargeting.Enemy);
        if (u.Has(Ab.ResurrectAllies) && Once(Ab.ResurrectAllies)) yield return new(Ab.ResurrectAllies, AbilityTargeting.DeadFriend);
        // No charge: the Rakshasas have SpellPoints1 = 0 and the cast (exe 00987e8a) spends none.
        if (u.Has(Ab.Dash) && !u.HasEffect(H5.Combat.Fx.Dash)) yield return new(Ab.Dash, AbilityTargeting.None);
        // One charge (SpellPoints1 = 1), spent by the cast (exe 00987602).
        if (u.Has(Ab.Explosion) && Once(Ab.Explosion)) yield return new(Ab.Explosion, AbilityTargeting.None);
        // exe FUN_00978490: the knight walks to its target first (sweep 10), so no adjacency is required.
        if (u.Has(Ab.HarmTouch)) yield return new(Ab.HarmTouch, AbilityTargeting.Enemy);
        if (u.Has(Ab.DeathWail)) yield return new(Ab.DeathWail, AbilityTargeting.None);
        if (u.Has(Ab.CallLightning)) yield return new(Ab.CallLightning, AbilityTargeting.Enemy);
        if (u.Has(Ab.RageOfForest) && Once(Ab.RageOfForest)) yield return new(Ab.RageOfForest, AbilityTargeting.None);
        if (u.Has(Ab.BerserkerRage)) yield return new(Ab.BerserkerRage, AbilityTargeting.None);
        if (u.Has(Ab.OrderOfChief)) yield return new(Ab.OrderOfChief, AbilityTargeting.Friend);
        if (u.Has(Ab.Repair) && Once(Ab.Repair)) yield return new(Ab.Repair, AbilityTargeting.Friend);
        if (u.Has(Ab.ManaFeed) && u.Mana > 0 && h.Present) yield return new(Ab.ManaFeed, AbilityTargeting.None);
        if (u.Has(Ab.ScatterShot) && CanShoot(u)) yield return new(Ab.ScatterShot, AbilityTargeting.Cell);
        if (u.Has(Ab.Invisibility) && Once(Ab.Invisibility) && !u.HasEffect(H5.Combat.Fx.Invisible) && !NextToEnemy(u)) yield return new(Ab.Invisibility, AbilityTargeting.None);
        if (u.Has(Ab.Leap)) yield return new(Ab.Leap, AbilityTargeting.Enemy);
        if (u.Has(Ab.SummonOther)) yield return new(Ab.SummonOther, AbilityTargeting.Any);
        if (u.Has(Ab.BalorSummoning) && Once(Ab.BalorSummoning)) yield return new(Ab.BalorSummoning, AbilityTargeting.DeadFriend);
        if (u.Has(Ab.Flamestrike) && Once(Ab.Flamestrike)) yield return new(Ab.Flamestrike, AbilityTargeting.Enemy);
        if (u.Has(Ab.StormBolt) && Once(Ab.StormBolt)) yield return new(Ab.StormBolt, AbilityTargeting.Enemy);
        // One charge (Storm Lord SpellPoints1 = 1), spent by the cast (exe 00988279).
        if (u.Has(Ab.CallStorm) && Once(Ab.CallStorm)) yield return new(Ab.CallStorm, AbilityTargeting.Cell);
        if (u.Has(Ab.HarpoonStrike) && CanShoot(u)) yield return new(Ab.HarpoonStrike, AbilityTargeting.Enemy);
        if (u.Has(Ab.Sabotage)) yield return new(Ab.Sabotage, AbilityTargeting.Enemy);
        if (u.Has(Ab.SwallowGoblin)) yield return new(Ab.SwallowGoblin, AbilityTargeting.Friend, NeedsAdjacency: true);
        if (u.Has(Ab.SacrificeGoblin)) yield return new(Ab.SacrificeGoblin, AbilityTargeting.Friend, NeedsAdjacency: true);
        if (CanGate(u)) yield return new(Ab.Gating, AbilityTargeting.Cell);
        foreach (var extra in MoreUnitAbilities(u)) yield return extra;
    }

    string? DoAbility(UseAbilityCmd c)
    {
        if (Actor.IsHero(c.ActorId))
        {
            if (Actor.HeroSide(c.ActorId) != c.Side) return "not your hero";
            return DoHeroAbility(c);
        }
        if (CheckActive(c, c.ActorId, out var u) is { } err) return err;
        var info = UnitAbilities(u).FirstOrDefault(a => a.Id == c.Ability);
        if (info == null) return "ability not available";
        var t = c.TargetId is int tid ? S.Unit(tid) : null;
        if (TargetError(info, Controller(u), t) is { } te) return te;
        // The application check FUN_00982010 refuses an ability entry (FUN_00a34610) aimed at its own caster, with no
        // reason text (0098247f: caster == target → false), for every ability (Lay Hands, Wheel of Fortune, Random Blessing …).
        if (t != null && t.Id == u.Id) return "cannot target itself";
        if (info.NeedsAdjacency && t != null && !AreAdjacent(u, t)) return "target must be adjacent";
        if (info.Targeting == AbilityTargeting.Cell && (c.Cell is not Cell cc || !S.InBounds(cc))) return "needs a target cell";
        if (c.Ability == Ab.Gating && GatingCellRefusal(u, c.Cell!.Value) is { } ge) return ge;
        if (c.Ability == "CATAPULT_SHOT") return DoCatapultShot(u, c);
        double reset = 0;
        bool allowMorale = true;
        if (DoMoreAbilities(u, c, t, out bool handledExtra) is { } extraErr) return extraErr;
        if (handledExtra) { MarkOfTheDamnedTrigger(u); EndAction(u.Id, 0); return null; }   // 00984a00 tail 0098862c (below)
        switch (c.Ability)
        {
            case "ABILITY_SEDUCE":
                if (Seduce(u, t!) is { } se) return se;
                break;
            case "FIRST_AID":
                if (!IsLiving(t!)) return "target cannot be healed";
                TentHeal(u, t!);
                allowMorale = false;
                break;
            case "PLAGUE_TENT":
                // exe 0097f610 (case 0xbd / 0x160): not a war machine, Mechanical, Elemental or Undead target.
                if (!IsLiving(t!)) return "target cannot be harmed by the tent";
                u.Shots = Math.Max(0, u.Shots - 1);
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                DealDamage(t, TentHealAmount(u), u.Id, AttackKind.Ability, c.Ability);
                allowMorale = false;
                break;
            case Ab.LayHands:
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                Heal(t, t.MaxHealthCache, resurrect: true, Ab.LayHands);    // one creature fully healed (p.177)
                foreach (var id in t.Effects.Where(e => !e.Positive && e.School == "MAGIC_SCHOOL_DARK" || e.Id is H5.Combat.Fx.Poison or FxVenom or H5.Combat.Fx.Wound or H5.Combat.Fx.Sleep).Select(e => e.Id).ToList())
                    RemoveEffect(t, id);
                break;
            case Ab.ResurrectAllies:
            {
                if (ResurrectAlliesRefusal(u, t) is { } re) return re;
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                u.AbilityUses[c.Ability] = 1;
                Resurrect(t, 100 * u.Count);   // exe FUN_009789b0 case 0x9d: caster stack size (vf 0x1d8) × 100
                break;
            }
            case Ab.Dash:
                Emit(new AbilityTriggered(u.Id, c.Ability));
                AddEffect(u, new Effect { Id = H5.Combat.Fx.Dash, Actions = (int)Stats.Get("combat/Creatures/Academy/Dash_Duration", 3), Positive = true, Dispellable = false });
                allowMorale = false;
                break;
            case Ab.Explosion:
            {
                Emit(new AbilityTriggered(u.Id, c.Ability));
                u.AbilityUses[c.Ability] = 1;
                int power = CreatureSpellPower(u.Count, Math.Max(1, u.WeeklyGrowth));
                double dmg = 9 + 9 * power;                                   // p.306
                BeginMoment();
                foreach (var v in Adjacent(u).ToList())
                {
                    var spell = Db.Spell("SPELL_ABILITY_EXPLOSION") ?? Db.Spell("SPELL_FIREBALL")!;
                    DealDamage(v, (int)(dmg * SpellDamageMultiplier(v, spell, Controller(u), casterIsHero: false)), u.Id, AttackKind.Ability, c.Ability);
                }
                EndMoment();
                break;
            }
            case Ab.HarmTouch:
                // exe FUN_0097f610 case 0xaa: Crystal Scales and Mechanical targets (war machines included) are refused.
                if (t!.Has("ABILITY_CRYSTAL_SCALES") || t.Has(Ab.Mechanical) || t.IsWarMachine) return "cannot harm this target";
                if (ExeWalkGoal(u, t) == null) return "target out of reach";
                if (!ExeWalkToTarget(u, t)) break;   // exe FUN_00978490: an interrupted walk cancels the touch
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                // exe 0098747f: first every beneficial, non-permanent effect is removed (FUN_004e4120), then the target
                // takes one creature's full health (FUN_00a61530 with n = 1: vf 0x1a8 × 1), not the top creature's rest.
                foreach (var id in t.Effects.Where(HarmTouchRemoves).Select(e => e.Id).ToList()) RemoveEffect(t, id);
                DealDamage(t, t.MaxHealthCache, u.Id, AttackKind.Ability, c.Ability, RageAbsorb.SpendOnly);
                break;
            case Ab.DeathWail:
            {
                Emit(new AbilityTriggered(u.Id, c.Ability));
                // exe: area = stacks at Chebyshev gap 1..DeathWailRange from the banshees (spell 0x13c in the area
                // switch FUN_0097a530), skipping Undead (dynamic HasAbility, so Vampirism too) and Mechanical — elementals
                // are hit. Damage FUN_0085e610 (FPU in chop mode): trunc(trunc(N · (DeathWailDamageConst − morale) ·
                // DeathWailDamageCoef) / DeathWailDamageArgument^(gap − 1)). The 3.1 patch data sets Coef = 2 (3.0: 1, the
                // manual's p.173 base), so the old fixed 1 / ½ / ¼ factors halved the damage.
                int range = (int)Stats.Get("combat/Creatures/Necropolis/DeathWailRange", 3);
                float wailConst = (float)Stats.Get("combat/Creatures/Necropolis/DeathWailDamageConst", 10);
                float wailCoef = (float)Stats.Get("combat/Creatures/Necropolis/DeathWailDamageCoef", 2);
                float wailArg = (float)Stats.Get("combat/Creatures/Necropolis/DeathWailDamageArgument", 2);
                BeginMoment();   // every wail victim is hit at one time (Unit.DiedOrder)
                // Both armies: FUN_00b3d960 gathers army 1, then army 0 (FUN_00b3d850 each, walk cells x-major then y, each
                // unit once at its first walk cell), and case 0x13c of 00984a00 strikes every listed victim — allies too.
                (int, int, int) WalkKey(Unit o)
                {
                    var first = o.Cells().Where(cc => Math.Max(Gap(u.Pos.X, u.Pos.X + u.Size - 1, cc.X, cc.X), Gap(u.Pos.Y, u.Pos.Y + u.Size - 1, cc.Y, cc.Y)) is var g && g >= 1 && g <= range).OrderBy(cc => cc.X).ThenBy(cc => cc.Y).First();
                    return (-o.Side, first.X, first.Y);
                }
                foreach (var v in S.Living.Where(o => !o.IsObject && !o.IsWarMachine
                             && !IsUndeadLike(o) && !o.Has(Ab.Mechanical) && Distance(u, o) >= 1 && Distance(u, o) <= range).OrderBy(WalkKey).ToList())
                {
                    int d = Distance(u, v);
                    // 0085e610: FILD count · FILD (Const (int +0x280) − morale), · Coef (+0x278), FISTP chop; then FILD that /
                    // 00497b50(Argument (+0x27c), gap − 1), FISTP chop — each step chopped (X87).
                    int baseDamage = X87.Fist(X87.Mul(X87.Mul(u.Count, (int)wailConst - MoraleOf(v)), wailCoef));
                    DealDamage(v, X87.Fist(X87.Div(baseDamage, X87.Pow(wailArg, d - 1))), u.Id, AttackKind.Ability, c.Ability);
                }
                EndMoment();
                break;
            }
            case Ab.CallLightning:
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                // exe 00987ecb: the spell damage (FUN_00976b90) goes through the protection path FUN_0097d600 (ratio 1)
                // like any air spell, with the caster's vf 0x244 power and vf 0x240 mastery (Battle.Sweep17.cs).
                if (Db.Spell("SPELL_ABILITY_CALL_LIGHTNING") is { } cl)
                    DealSpellDamage(t, cl, CallLightningDamage(u, cl), Controller(u), ignoreResist: false);
                break;
            case Ab.RageOfForest:
            {
                Emit(new AbilityTriggered(u.Id, c.Ability));
                u.AbilityUses[c.Ability] = 1;
                double half = Math.Floor(DefenceOf(u) / 2.0);
                AddEffect(u, new Effect { Id = H5.Combat.Fx.RageOfForest, Value = half, Positive = true, Dispellable = false });
                // exe 00985a42: the treants also let go of every stack they hold in Entangling Roots (effect 0xac).
                foreach (var v in S.Units.Where(v => v.GetEffect(H5.Combat.Fx.Entangled)?.SourceUnit == u.Id).ToList())
                    RemoveEffect(v, H5.Combat.Fx.Entangled);
                break;
            }
            case Ab.BerserkerRage:
            {
                Emit(new AbilityTriggered(u.Id, c.Ability));
                // exe 00988051: the cast adds 0xf5 with count 2 (vf 0x25c) and runs FUN_00bbc1d0 — the berserk attack (or a
                // Defend) inside the casting action, then the count drops to 1 (Battle.Sweep9.cs).
                AddEffect(u, new Effect { Id = H5.Combat.Fx.BerserkerRage, Value = DefenceOf(u), Value2 = 2, Positive = true, Dispellable = false });
                BerserkerRageCast(u);
                break;
            }
            case Ab.OrderOfChief:
                if (t!.Id == u.Id) return "cannot order itself";
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                // exe 009867fb: damage trunc(N·OrderOfTheChiefDamageCoef); ATB + clamp(trunc(N·InitiativeCoef), 0,
                // InitiativeMax)·0.01, the new ATB capped at 1.25 (not 1).
                const string oc = "combat/Creatures/Stronghold/OrderOfTheChief";
                int ocDmg = (int)((float)u.Count * (float)Stats.Get(oc + "DamageCoef", 1));
                int ocAtb = Math.Max(0, Math.Min((int)((float)u.Count * (float)Stats.Get(oc + "InitiativeCoef", 1)), (int)Stats.Get(oc + "InitiativeMax", 60)));
                DealDamage(t, ocDmg, u.Id, AttackKind.Ability, c.Ability);
                if (t.Alive) AddAtb(t.Id, ocAtb * (double)0.01f, cap: 1.25);
                break;
            case Ab.Repair:
                if (!t!.Has(Ab.Mechanical) && !t.IsWarMachine) return "only mechanical units can be repaired";
                if (!RepairHasWork(t)) return "nothing to repair";   // exe FUN_0097f610 case 0xad
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                u.AbilityUses[c.Ability] = 1;
                Heal(t, (int)(Stats.Get("combat/Creatures/Academy/GremlinRepairPowerPreCreature", 5) * u.Count), resurrect: true, c.Ability);
                break;
            case Ab.ManaFeed:
            {
                var h = HeroOf(u);
                Emit(new AbilityTriggered(u.Id, c.Ability));
                // exe 00987b0e: amount = min(creature mana, hero max mana − hero mana); the rest stays with the druids.
                int fed = Math.Max(0, Math.Min(u.Mana, h.MaxMana - h.Mana));
                h.Mana += fed; u.Mana -= fed;
                Emit(new ManaChanged(Actor.Hero(u.Side), h.Mana));
                Emit(new ManaChanged(u.Id, u.Mana));
                break;
            }
            case Ab.ScatterShot:
            {
                var center = c.Cell!.Value;
                Emit(new AbilityTriggered(u.Id, c.Ability));
                if (!HasAmmoCart(u.Side)) u.Shots--;
                var victims = S.Living.Where(o => !o.IsObject && o.Cells().Any(x => x.Chebyshev(center) <= 1)).ToList();
                // One attack (exe 00987788 → FUN_00a65d50 → FUN_00a673c0): luck is rolled once for all its targets.
                double luck = victims.Count > 0 ? RollLuck(u, S.At(center) ?? victims[0]) : 1;
                BeginMoment();
                foreach (var v in victims)
                {
                    int dmg = ComputeDamage(u, v, new Hit { Kind = AttackKind.Ranged, Multiplier = 0.5, Special = 0x9e }, ranged: true, luck);
                    DealDamage(v, dmg, u.Id, AttackKind.Ranged, c.Ability);
                }
                EndMoment();
                break;
            }
            case Ab.Invisibility:
                Emit(new AbilityTriggered(u.Id, c.Ability));
                u.AbilityUses[c.Ability] = 1;
                AddEffect(u, new Effect { Id = H5.Combat.Fx.Invisible, Remaining = Stats.Get("combat/Creatures/Dungeon/Invisibility_DurationInRounds", 3), Positive = true, Dispellable = false });
                break;
            case Ab.Leap:
            {
                // exe FUN_00979930 (sweep 10, ExeLeapLanding): range and landing cell.
                if (ExeLeapLanding(u, t!) is not { } land) return "target out of leap range";
                int cells = Math.Max(Math.Abs(land.X - u.Pos.X), Math.Abs(land.Y - u.Pos.Y));
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                Teleport(u, land);
                // exe FUN_00a58de0 special 0x140: ×(1 + Base + PerPathCell·cells), the retaliation with its own pair.
                var hit = new Hit { Kind = AttackKind.Melee, Special = 0x140, Multiplier = LeapFactor(cells,
                    Stats.Get("combat/Creatures/Inferno/Leap_AttackDamageBonusPerPathCell", 0.1), Stats.Get("combat/Creatures/Inferno/Leap_AttackDamageBonusBase", 0)) };
                Strike(u, t!, hit, pattern: true);
                if (u.Alive && t!.Alive && CanRetaliate(t, u))
                {
                    if (t.RetaliationsLeft != int.MaxValue) t.RetaliationsLeft--;
                    Strike(t, u, new Hit { Kind = AttackKind.Retaliation, Special = 0x140, Multiplier = LeapFactor(cells,
                        Stats.Get("combat/Creatures/Inferno/Leap_RetaliateDamageBonusPerPathCell", 0), Stats.Get("combat/Creatures/Inferno/Leap_RetaliateDamageBonusBase", 2)) }, pattern: true);
                }
                break;
            }
            case Ab.SummonOther:
            {
                if (t!.Id == u.Id || t.HasEffect("SPELL_ANTI_MAGIC") || t.Has(Ab.HoldGround) && !t.HasMovedFromStart) return "cannot teleport this unit";
                // exe FUN_00979d50 (sweep 19): the ring around the caster walked towards the moved stack, nearest by
                // footprint gap, ties by the angle to the moved stack, drawn with the battle RNG.
                var spot = ExeSummonOtherDestination(u, t);
                if (spot == null) return "no free spot";
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                Teleport(t, spot.Value);
                ReleaseRoots(t);   // 00985d4b..00985d55: vf 0xd4 (the new cell), then the moved stack's vf 0x274
                break;
            }
            case Ab.BalorSummoning:
            {
                if (t!.Side != u.Side) return "needs a friendly corpse";
                // exe 00860660: the corpse must be Demonic (HasAbility 0xb); count FUN_0085fe10 = min(2·N, HP / Pit Lord health).
                if (!t.Has(Ab.Demonic)) return "needs a demonic corpse";
                int hp = t.InitialCount * t.BaseHealth;
                int balorHp = Db.Creatures.TryGetValue("CREATURE_BALOR", out var bd) && bd.Health > 0 ? bd.Health : 120;
                int n = Math.Min(2 * u.Count, hp / balorHp);
                if (n <= 0) return "corpse too weak";
                // exe FUN_008605a0 / FUN_00861d30: the Balors appear at the corpse (sweep 10, BalorPlacement).
                if (BalorPlacement(t) is not { } at) return "no room to summon";
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                u.AbilityUses[c.Ability] = 1;
                t.Removed = true;
                var probe = new Unit { Id = -1, Size = Db.Creature("CREATURE_BALOR").CombatSize };
                if (Fits(probe, at))
                {
                    // FUN_00c56750 builds the stack through the base ctor FUN_00a73e70 (ATB = battle RNG vf 8(0, 0.25f));
                    // 00861d30 sets no ATB afterwards (only the caster's vf 0xe8 / 0xd4). The engine gave 0.
                    ExeSummonAt(u.Side, "CREATURE_BALOR", n, c.Ability, at);
                }
                break;
            }
            case Ab.Flamestrike:
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                u.AbilityUses[c.Ability] = 1;
                // exe FUN_00a60be0: base roll → FUN_00a5c790 with luck multiplier 1.0 (no luck roll) and special 0x159 (the
                // ×Flamestrike multiplier of 00a58de0), dealt directly — no strike effects (Flamewave …), no retaliation.
                // The target's ReceiveRangedAttackRP comes before the blow lands (00a60c79..00a60c8a).
                RageEvent(t, "ReceiveRangedAttackRP");
                DealDamage(t, ComputeDamage(u, t, new Hit { Kind = AttackKind.Ability, Special = 0x159, Multiplier = Stats.Get("combat/Creatures/Fortress/Flamestrike_DamageMultipiler", 1.2) }, ranged: false, luckMult: 1),
                    u.Id, AttackKind.Ability, c.Ability);
                if (t.Alive && !MarkOfFireRefused(t)) AddEffect(t, new Effect { Id = H5.Combat.Fx.MarkOfFire, Remaining = Stats.Get("combat/Creatures/Fortress/MarkOfFire_EffectDurationInRounds", 2), SourceSide = u.Side });
                break;
            case Ab.StormBolt:
            {
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                u.AbilityUses[c.Ability] = 1;
                // exe FUN_00a60b60: one base roll, then the Storm Strike lightning (FUN_00a608d0) with luck 1.0.
                var bolt = new Hit { Kind = AttackKind.Ability };
                StormLightning(u, t, BaseDamageRoll(u, t, bolt, ranged: false), 1, AttackKind.Ability);
                break;
            }
            case Ab.CallStorm:
            {
                var center = c.Cell!.Value;
                var cells = new List<Cell>();
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) { var p = new Cell(center.X + dx, center.Y + dy); if (S.InBounds(p)) cells.Add(p); }
                Emit(new AbilityTriggered(u.Id, c.Ability));
                u.AbilityUses[c.Ability] = 1;
                var f = AddField("STORM", u.Side, cells, Stats.Get("combat/Creatures/Academy/CallStorm_DurationInRounds", 3),
                    Stats.Get("combat/Creatures/Academy/CallStorm_DamagePerCreature", 10) * u.Count, u.Id);
                // The field's shot penalty points (exe FUN_00c99420 @ 00c99585..00c995c8, field +0x70): the caster's count ×
                // trunc(chop(chop(ShootPenaltyPerCreature · 100) + 0.5)) — percent per creature, fixed at the cast.
                f.Power = u.Count * (int)X87.Add(X87.Mul((float)Stats.Get("combat/Creatures/Academy/CallStorm_ShootPenaltyPerCreature", 0.01), 100f), 0.5f);
                break;
            }
            case Ab.HarpoonStrike:
            {
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                if (!HasAmmoCart(u.Side)) u.Shots--;
                // Damage: the attack special SPELL_ABILITY_HARPOON_STRIKE scales by 1 + HarpoonStrike_DamageBonus in the
                // attacker stage (exe FUN_00a58de0, special 0x14b).
                Strike(u, t, new Hit { Kind = AttackKind.Ranged, Special = 0x14b, Multiplier = X87.Add((float)Stats.Get("combat/Creatures/Fortress/HarpoonStrike_DamageBonus", 0), 1f) },
                    pattern: false, rangedRetaliation: false);
                if (t.Alive && HarpoonPullDestination(u, t) is { } pull && pull != t.Pos) Teleport(t, pull);
                break;
            }
            case Ab.Sabotage:
                if (!SabotageTargetAllows(u, t!)) return "cannot sabotage this target";   // exe 0097f610 case 0x14a (Battle.Sweep14.cs)
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                AddEffect(t, new Effect { Id = H5.Combat.Fx.Sabotaged, Actions = 1, SourceSide = u.Side, Dispellable = false });
                break;
            case Ab.SwallowGoblin:
            case Ab.SacrificeGoblin:
            {
                if (!t!.CreatureId.StartsWith("CREATURE_GOBLIN")) return "needs an adjacent goblin stack";
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                // exe 009869e0: one goblin is removed; Sacrifice restores trunc(one goblin's full health (vf 0x1a8) ×
                // SacrificeGoblin_ManaRestorePerHP) mana (00986b2e).
                int goblinHp = t.MaxHealthCache;
                RageEvent(u, "UseGoblinRP", action: true);   // 00986a17..00986a39, before the goblin goes
                DealDamage(t, t.TopHealth, u.Id, AttackKind.Ability, c.Ability, RageAbsorb.None);   // removed, not damaged
                if (c.Ability == Ab.SwallowGoblin) Heal(u, u.MaxHealthCache, resurrect: false, c.Ability);
                else
                {
                    u.Mana += (int)((float)goblinHp * (float)Stats.Get("combat/Creatures/Stronghold/SacrificeGoblin_ManaRestorePerHP", 2));
                    var e = u.GetEffect(H5.Combat.Fx.Sacrifice);
                    AddEffect(u, new Effect { Id = H5.Combat.Fx.Sacrifice, Value = Math.Min(5, (e?.Value ?? 0) + 1), Positive = true, Dispellable = false });
                }
                break;
            }
            case Ab.Gating:
                reset = CastGating(u, c.Cell!.Value);
                break;
            default: return "ability not implemented";
        }
        // The cast switch's common tail (FUN_00984a00 @ 00988625..00988665): unless the cast was 0x38 itself, a caster
        // marked by Mark of the Damned (FUN_00a6e270(caster, 0x38)) is struck by the opposing hero (vf 0x10 → vf 0xc,
        // FUN_008cfb50(hero, caster, 0x38, …)). Every case reaches it except the failed Battle Dive / Pack Dive / 0x12d
        // landings (LAB_00988674 / LAB_00988427), which this command never takes.
        MarkOfTheDamnedTrigger(u);
        EndAction(u.Id, reset, allowMorale);
        return null;
    }

    /// <summary>
    /// Gating portion (exe FUN_0085fe60): base = PortionOfSummonedByGatingLevel[mastery−1] (0.25 unless the table has
    /// 4 entries); additive bonuses: Gating Mastery, Critical Gating (CriticalGatingPortionBonus × base, on an
    /// ability roll of trunc(100·clamp(Const + Luck·PerLuck, 0, 1))), Infernal Looms (town-side, absent in duels) and
    /// Gate Keeper (level × per-level bonus); the Demonic 2-piece set multiplies only the base (×(1 + pct·0.01));
    /// the total is clamped to [0, 1000]. Bonus fields are clamped to [−1, 1000] as the exe does.
    /// </summary>
    internal double GatingPortion(Unit u, HeroState h)
    {
        double Cl(double v) => Math.Clamp(v, -1, 1000);
        const string gp = "combat/HeroSkills/DemonLord/Gating/";
        var portions = Stats.Array(gp + "PortionOfSummonedByGatingLevel");
        int lvl = Math.Clamp((int)h.SkillLevel(Sk.Gating) - 1, 0, Math.Max(0, portions.Length - 1));
        double basePortion = portions.Length == 4 ? portions[lvl] : 0.25;
        double bonus = 0;
        if (h.HasPerk(Sk.GateMaster)) bonus = Cl(Stats.Get(gp + "GatingMasteryPortionBonus", 0.2));
        if (h.HasPerk(Sk.SwarmingGate))
        {
            double chance = Math.Clamp(Stats.Get(gp + "CriticalGatingConstantProb", 0.1), 0, 1);
            if (h.Luck > 0) chance += h.Luck * Math.Clamp(Stats.Get(gp + "CriticalGatingPerLuckPointProb", 0.05), 0, 1);
            if (RollPercent(u, (int)Math.Clamp(chance * 100, 0, 100), secondRoll: false))
                bonus += Cl(Stats.Get(gp + "CriticalGatingPortionBonus", 1)) * basePortion;
        }
        // 00860213..00860239: + clamp(InfernalLoomPortionBonus, −1, 1000) × the player record's +0x18 (the hero's player's
        // Infernal Looms; no player in duels).
        if (h.InfernalLooms > 0) bonus += h.InfernalLooms * Cl(Stats.Get(gp + "InfernalLoomPortionBonus", 0));
        if (h.Specialization == "HERO_SPEC_GATE_KEEPER") bonus += h.Level * Cl(Stats.Get(gp + "GatekeeperHeroSpecPerLevelPortionBonus", 0.01));
        if (Specials.Pieces(h, Specials.Demonic) >= 2)
            basePortion *= 1 + (int)Stats.Get("ArtifactsSetsEffectsConsts/Demonic_2DemonLord_GatingBonusPercents", 25) * 0.01;
        return Math.Clamp(basePortion + bonus, 0, 1000);
    }

    IEnumerable<Cell> AttackPositionsAnywhere(Unit u, Unit t)
    {
        for (int x = 0; x <= S.Width - u.Size; x++)
        for (int y = 0; y <= S.Height - u.Size; y++)
        {
            var p = new Cell(x, y);
            if ((p == u.Pos || Fits(u, p)) && AdjacentAt(u, p, t)) yield return p;
        }
    }

    Unit? SummonStackNear(Unit near, string creature, int count, string by, double atb)
    {
        var probe = new Unit { Size = Db.Creature(creature).CombatSize };
        var pos = NearestFree(probe, near.Pos);
        if (pos == null) return null;
        var u = BattleSetup.AddCreature(Db, S, near.Side, creature, count, pos.Value, summoned: true);
        u.Atb = atb;
        Emit(new UnitSummoned(u.Id, creature, count, near.Side, u.Pos, by));
        return u;
    }

    /// <summary>
    /// Prayer's duration (exe 004e57d0 case 0x36 SPELL_PRAYER, 004e5868..004e58a7): turns = chop(chop(level ·
    /// combat/HeroSkills/PrayerLevelMultiplier (RPGStats +0x7ac)) + 2.0f (00e15a94)); ticks = trunc(chop(turns · 00a2d700
    /// (ATBBaseTime / SpellInitiative))); returned in turns (ticks / turn length), as TableTurns. Stock 0.25, MMH 5.5 0.05.
    /// </summary>
    public double PrayerTurns(int level)
    {
        float turns = X87.Add(X87.Mul(level, (float)Stats.Get("combat/HeroSkills/PrayerLevelMultiplier", 0.25)), 2f);
        float len = (float)SpellTurnLength();
        int ticks = (int)X87.Mul(turns, len);
        return (float)(ticks / len);
    }
}
