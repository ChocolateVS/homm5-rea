using H5.Core.Numerics;
using H5.Core.Data;

namespace H5.Combat;

// Hero perks and specialisations: Magic Mirror (+Radiant "Spell Twister"), Counterspell, Mark of the Wizard,
// Imbue Arrow / Imbue Ballista, Elemental Vision, Empowered Spells, Banish, Remote Control, Plague Tent,
// Matron Salvo ("Coven Mistress") and Seduction. Exe evidence in docs/rules/EXE_FINDINGS.md.
public sealed partial class Battle
{
    const string LinkCounterspell = "COUNTERSPELL", LinkMarkOfWizard = Sk.MarkOfWizard, FxSeducing = "FX_SEDUCING";
    const string UnsummonAbility = "SPELL_ABILITY_UNSUMMON";
    /// <summary>Refresh Rune: book entry SPELL_ABILITY_REFRESH_RUNE (0x103), from HERO_SKILL_REFRESH_RUNE (0x98).</summary>
    internal const string RefreshRuneAbility = "REFRESH_RUNE";

    /// <summary>
    /// The runes Refresh Rune may restore on <paramref name="t"/> (exe FUN_00419cb0): the entries of the book (vf 0x248)
    /// that are runes (FUN_00a345b0: school +0x88 = 5) whose record on the stack (vf 0x2b8 → FUN_009892c0) has
    /// re-activations (+0xc) above 0 — book order. Only Fortress stacks keep records (<see cref="RuneHasRecords"/>).
    /// </summary>
    internal List<string> RefreshableRunes(HeroState h, Unit t)
    {
        var list = new List<string>();
        if (!RuneHasRecords(t.Id)) return list;
        foreach (var s in HeroSpells(h))
            if (Db.Spell(s) is { School: "MAGIC_SCHOOL_RUNIC" } sp && h.AbilityUses.GetValueOrDefault($"{sp.Id}:{t.Id}") > 0)
                list.Add(sp.Id);
        return list;
    }

    /// <summary>
    /// 00984a00 case 0x103 (00986bfe..00986d1b): on a living stack (FUN_004e9280) of the caster's own army, one rune of
    /// <see cref="RefreshableRunes"/> drawn with the battle RNG's vf 0x10(count) gets FUN_00989210(id, 1, 1) when its
    /// firsts (+8) are ≤ 0 (uses + 1, firsts + 1, re-activations − 1), then FUN_00989210(id, 1, 0) when the old uses
    /// (+4) minus the old firsts were ≤ 0 and the hero HasSkill(0x99) Strong Rune (uses + 1, re-activations − 1). With
    /// the record's counts kept as one activation count (<see cref="SpendRuneUse"/>) both steps together give the rune
    /// back whole: its count returns to 0, and its next activation costs the first-activation price again.
    /// </summary>
    void RefreshRune(HeroState h, Unit t)
    {
        var runes = RefreshableRunes(h, t);
        if (runes.Count == 0) return;
        var id = runes[S.Rng.Next(runes.Count)];
        string key = $"{id}:{t.Id}";
        // n activations: uses = (Strong Rune ? 2 : 1) − n, firsts = 0 (n ≥ 1), re-activations = n.
        int n = h.AbilityUses[key], left = n - 1;
        if (h.HasPerk(Sk.StrongRune) && 2 - n <= 0) left--;
        if (left <= 0) h.AbilityUses.Remove(key);
        else h.AbilityUses[key] = left;
    }
    /// <summary>AbilityTriggered id after a Banish resolved: Value = the summed damage, Dead = the summed dead.</summary>
    public const string BanishDone = "BANISH_DONE";
    double _spellDamageScale = 1;

    IEnumerable<AbilityInfo> HeroAbilities2(HeroState h)
    {
        if (h.HasPerk("HERO_SKILL_COUNTERSPELL") && !h.Links.ContainsKey(LinkCounterspell) && CounterspellArmable(h)) yield return new(LinkCounterspell, AbilityTargeting.None);
        if (h.HasPerk(Sk.MarkOfWizard)) yield return new("MARK_OF_WIZARD", AbilityTargeting.Enemy);
        if (h.HasPerk("HERO_SKILL_REFRESH_RUNE") || h.Spells.Contains("SPELL_ABILITY_REFRESH_RUNE"))
            yield return new(RefreshRuneAbility, AbilityTargeting.Friend);
        // Banish is book entry SPELL_ABILITY_UNSUMMON (0x42): Unsummon (00b54770 case 0x88) or a worn Ring of Unsummoning
        // (00ca7e40 case 0x5d → 00b541f0). The combat hero's list is the book (vf 0x248 = 00bc1fa0 → CHero vf 0xcc = 00b5aa20,
        // hero +0x1e0); 0097c320 case 0x42 offers it while the opposing army has a spawn or a summoned stack.
        if ((h.HasPerk(Sk.Banish) || h.Spells.Contains(UnsummonAbility)) && S.Living.Any(u => u.Summoned && u.Side != h.Side))
            yield return new("BANISH", AbilityTargeting.None);
        if (h.HasPerk("HERO_SKILL_MELT_ARTIFACT") && S.Units.Any(u => u.Side == h.Side && u.Kind == UnitKind.Creature && u.ArtifactEffects >= 0 && !u.Removed))
            yield return new("CONSUME_ARTIFACT", AbilityTargeting.Friend);
        // 0097c320 case 0x3e: Imbue Arrow is offered while an entry of the hero's list (vf 0x248) is castable now (vf 0x220
        // = 00bc0030: a charged wand or cost â‰¤ mana) and imbuable (FUN_00a34a50); the book then enables those entries
        // (0053ded0 adds FUN_00a34a50 to the usual test). No limit per turn and the imbued spell itself is not left out
        // (the engine allowed one change per hero turn and hid the current spell).
        if (h.HasPerk(Sk.ImbueArrow))
            foreach (var s in HeroSpells(h))
                if (Db.Spell(s) is { } sp && Imbuable(sp) && (WandFor(h, s) != null || HeroManaCost(h, sp) <= h.Mana))
                    yield return new("IMBUE_ARROW:" + s, AbilityTargeting.None);
    }

    /// <summary>
    /// The spells Imbue Arrow may take — FUN_00a34a50(0x3e, spell), the book listener's enable test while Imbue Arrow is
    /// pending (0053ded0): a castable spell (FUN_00a349f0: school +0x88 runic 5 / warcries 6, or not the entry 0x43 and not
    /// SPECIAL 7 / NONE 8), not Land Mine 0x26 nor 0x11a..0x11c (Arcane Crystal … Blade Barrier), aimed (+0xcc) and either
    /// an area spell (+0xcd) whose Target (+0xd0) is HOSTILE (1) or any spell whose Target is not FRIEND (0) — so every
    /// aimed hostile or neutral spell, area ones included (Fireball …). The engine allowed only single-target
    /// hostile Destructive / Dark spells. A missing MagicSchool / Target is the enum's 0 (Destructive / FRIEND).
    /// </summary>
    internal static bool Imbuable(SpellDef sp)
    {
        if (sp.Index == 0x43 || sp.School is "MAGIC_SCHOOL_SPECIAL" or "MAGIC_SCHOOL_NONE") return false;
        if (sp.Index == 0x26 || sp.Index is >= 0x11a and <= 0x11c || !sp.IsAimed) return false;
        bool hostile = sp.Target == "TARGET_HOSTILE";
        return (sp.IsAreaAttack && hostile) || sp.Target is not ("" or "TARGET_FRIEND");
    }

    /// <summary>Returns true when the hero ability was one of these; sets the ATB reset.</summary>
    bool DoHeroAbility2(HeroState h, UseAbilityCmd c, Unit? t, ref double reset)
    {
        switch (c.Ability)
        {
            case LinkCounterspell:
                h.Links[LinkCounterspell] = 1;
                return true;
            case "CONSUME_ARTIFACT":
                if (t == null || t.Side != h.Side || t.ArtifactEffects < 0) return false;
                ConsumeArtifact(h, t, ref reset);
                return true;
            case RefreshRuneAbility:
                RefreshRune(h, t!);   // ATB: the hero's ordinary end of action, as Encourage (the tail of 00984a00)
                return true;
            case "MARK_OF_WIZARD":
                h.Links[LinkMarkOfWizard] = t!.Id;
                reset = 0.5;   // exe 00984a00 case 0x3f → the link tail 009879a1..: hero vf 0x18c(0x3f000000 = 0.5f)
                return true;
            case "BANISH":
            {
                // exe 00984a00 case 0x42 (0098517c..009851a0): level (vf 0x23c) · RPGStats +0x67c + Summoning Magic level
                // (vf 0x174(0xc)) · +0x680, integer IMULs — to every enemy summoned or gated stack.
                int dmg = (int)(Stats.Get("combat/HeroSkills/Wizard/Unsummon_DamagePerHeroLevel", 10) * h.Level
                              + Stats.Get("combat/HeroSkills/Wizard/Unsummon_DamagePerSkillMastery", 10) * (int)h.SkillLevel(Sk.Summoning));
                // exe 00984a00 case 0x42: the opposing army's (vf 0x10 → vf 0x64) summoned stacks and spawns, by army not controller.
                int mark = _ev.Count;
                foreach (var u in S.Living.Where(u => u.Summoned && u.Side != h.Side).ToList())
                    DealDamage(u, dmg, Actor.Hero(h.Side), AttackKind.Ability, "BANISH");
                // The cast's single log entry (009853b0: CCombatLogSpell with the summed damage and dead): the totals
                // for the client.
                int dealt = 0, dead = 0;
                for (int i = mark; i < _ev.Count; i++)
                    if (_ev[i] is Damaged { By: "BANISH" } bd) { dealt += bd.Damage; dead += bd.Killed; }
                Emit(new AbilityTriggered(Actor.Hero(h.Side), BanishDone, null, dealt, dead));
                return true;
            }
        }
        if (c.Ability.StartsWith("IMBUE_ARROW:"))
        {
            h.ImbuedSpell = c.Ability["IMBUE_ARROW:".Length..];
            // exe 00984a00 case 0x3e (00984e72..00984ebb): the selection sets the hero's ATB to 1 − ImbueArrow_ATBDropOnCast
            // (vf 0x18c; RPGStats +0x6ac, read nowhere else in combat) — the hero acts again at once (stock drop 0).
            reset = 1 - Stats.Get("combat/HeroSkills/Ranger/ImbueArrow_ATBDropOnCast", 0);
            return true;
        }
        return false;
    }

    /// <summary>Imbue Arrow / Imbue Ballista: cast the imbued spell on the struck target, paying its mana.</summary>
    void ImbuedCast(HeroState h, Unit target)
    {
        if (h.ImbuedSpell == null || !target.Alive || Db.Spell(h.ImbuedSpell) is not { } sp) return;
        int cost = HeroManaCost(h, sp);
        // exe FUN_0097ea20 → hero vf 0x224 = FUN_00bbf610: when the hero cannot pay (vf 0x220) nothing is cast and
        // the imbued spell stays selected (hero vf 0x74 is not cleared) — the engine used to forget it (sweep 10).
        if (h.Mana < cost) return;
        h.Mana -= cost;
        Emit(new ManaChanged(Actor.Hero(h.Side), h.Mana));
        // FUN_0097ea20 aims the cast at the struck stack and its cell (target vf 0x40 → FUN_004e6570 +0x1c / +0x20), so an
        // area spell (Fireball …) is centred on it. vf 0x40 (creature vtable 00e4fba4 +0x40 = 008ae1e0 → FUN_00a6a040) is
        // the stack's stored cell, its footprint's maximum corner (ExePos = Pos + size − 1), not its Pos.
        ResolveSpell(Actor.Hero(h.Side), h.Side, sp, HeroMastery(h, sp), HeroSpellPower(h, sp), target, ExePos(target), fromHero: true);
    }

    /// <summary>
    /// Magic Mirror (exe 00983150): a hostile single-target spell on a stack whose hero has Magic Mirror is
    /// reflected with chance trunc(chop(chop(level·MagicMirrorLevelMultiplier) + 10))% (00983150: FILD, FMUL,
    /// FADD 10.0f, FISTP with the control word's chop). With Spell Twister (HERO_SPEC_RADIANT)
    /// a second roll of trunc(chop(chop(chop(level·Radiant_MirrorProbPerLevel) + Radiant_MirrorProb)·100))% sends it to one of the
    /// caster's own stacks; otherwise the new target is any random stack.
    /// </summary>
    Unit? MagicMirror(int casterSide, SpellDef sp, Unit target)
    {
        if (sp.Target != "TARGET_HOSTILE" || IsMass(sp.Id) || TargetingOf(sp) != SpellTargeting.Unit) return target;
        var h = S.Heroes[Controller(target)];
        if (!h.Present || Controller(target) == casterSide || !h.HasPerk(Sk.MagicMirror)) return target;
        int chance = (int)X87.Add(X87.Mul(h.Level, (float)Stats.Get("combat/HeroSkills/MagicMirrorLevelMultiplier", 2)), 10f);
        if (!RollPercent(chance)) return target;
        List<Unit> pool = new();
        if (h.Specialization == "HERO_SPEC_RADIANT")
        {
            int twist = (int)X87.Mul(X87.Add(X87.Mul(h.Level, (float)Stats.Get("combat/HeroSpecializations/Wizard/Radiant_MirrorProbPerLevel", 0.02)),
                                             (float)Stats.Get("combat/HeroSpecializations/Wizard/Radiant_MirrorProb", 0.4)), 100f);
            if (RollPercent(twist)) pool = S.Living.Where(u => !u.IsObject && !u.IsWarMachine && Controller(u) == casterSide).ToList();
        }
        if (pool.Count == 0) pool = S.Living.Where(u => !u.IsObject && !u.IsWarMachine && u.Id != target.Id).ToList();
        if (pool.Count == 0) return target;
        var next = pool[S.Rng.Next(pool.Count)];
        Emit(new AbilityTriggered(Actor.Hero(h.Side), Sk.MagicMirror, next.Id));
        return next;
    }

    /// <summary>Counterspell: the armed enemy hero negates the next spell by paying twice its mana cost (exe FUN_00978670:
    /// any caster, hero or creature; cost = the caster's normal cost FUN_009781e0(0); not warcries / special spells).</summary>
    internal bool Counterspelled(int casterSide, SpellDef sp, int cost)
    {
        var e = Enemy(casterSide);
        if (!Counterable(sp) || !e.Present || !e.Links.ContainsKey(LinkCounterspell) || e.Mana < 2 * cost) return false;
        e.Links.Remove(LinkCounterspell);
        e.Mana -= 2 * cost;
        Emit(new ManaChanged(Actor.Hero(e.Side), e.Mana));
        Emit(new AbilityTriggered(Actor.Hero(e.Side), LinkCounterspell));
        return true;
    }

    /// <summary>
    /// Elemental Chains on a damage spell (exe FUN_00977e60 → FUN_004b12c0 → FUN_004b0ef0): only for a Warlock
    /// (hero class 6) with Elemental Vision (skill 0x48), when the spell's element is the opposite of the target's
    /// (FUN_004b0d40: Air↔Earth, Fire↔Water). The multiplier (FUN_004b0d80, single precision) is
    /// m = 1 + x with x = Invocation·ElementalChainBonusPerInvocationTrained + altars·ElementalChainBonusPerAltarOfChaos,
    /// x doubled by Absolute Chains (0x96) and multiplied by Runic_2Warlock_ElementalVisionMultiplier (RPGStats+0x11bc)
    /// with two or more Runic set pieces (set 9). The extra damage is trunc(D·m − D) of the damage after protection
    /// (FPU chop, 00977f58); the target's element is then re-rolled (FUN_004b0e90).
    /// </summary>
    internal int ElementalChainExtra(HeroState? hero, SpellDef sp, Unit t, int damage)
    {
        if (hero == null || damage <= 0 || hero.Class != "HERO_CLASS_WARLOCK" || !hero.HasPerk(Sk.ElementalVision)) return 0;
        string opposite = sp.Element switch
        {
            Elements.Air => Elements.Earth, Elements.Earth => Elements.Air,
            Elements.Fire => Elements.Water, Elements.Water => Elements.Fire, _ => "",
        };
        if (opposite.Length == 0 || t.Element1 != opposite) return 0;
        float x = (int)hero.SkillLevel(Sk.Invocation) * (float)Stats.Get("combat/HeroSkills/Warlock/ElementalChainBonusPerInvocationTrained", 0.1)
                  + hero.ElementalAltars * (float)Stats.Get("combat/HeroSkills/Warlock/ElementalChainBonusPerAltarOfChaos", 0.1);
        if (hero.HasPerk("HERO_SKILL_ABSOLUTE_CHAINS")) x += x;
        float m = Specials.Pieces(hero, Specials.Runic) >= 2
            ? x * (float)Stats.Get("ArtifactsSetsEffectsConsts/Runic_2Warlock_ElementalVisionMultiplier", 2) + 1f
            : x + 1f;
        if (m <= 1f) return 0;
        int extra = ExeChop((double)damage * m - damage);
        var all = new[] { Elements.Air, Elements.Earth, Elements.Fire, Elements.Water };
        t.Element1 = all[S.Rng.Next(all.Length)];
        Emit(new AbilityTriggered(Actor.Hero(hero.Side), Sk.ElementalVision, t.Id));
        return Math.Max(0, extra);
    }

    /// <summary>Matron Salvo (Coven Mistress): after the hero hits with a damaging spell, each witch stack may shoot the target for free.</summary>
    void MatronSalvo(HeroState h, Unit target)
    {
        if (h.Specialization != "HERO_SPEC_MATRON_SALVO" || !target.Alive) return;
        // exe FUN_00978e10: every stack of creature 0x51 / 0x52 (Matron, Matriarch — not the Shadow Mistress) rolls the
        // ability roll (no attacker) with chance 10 + 2·level; the stacks that pass then attack the target together.
        var shooters = S.LivingOf(h.Side).Where(w => w.CreatureId is "CREATURE_MATRON" or "CREATURE_MATRIARCH").ToList()
            .Where(_ => HeroRoll(MatronSalvoChance(h))).ToList();
        foreach (var w in shooters)
        {
            if (!target.Alive) break;
            if (!w.Alive) continue;
            Emit(new AbilityTriggered(w.Id, "MATRON_SALVO", target.Id));
            Strike(w, target, new Hit { Kind = AttackKind.Ranged }, pattern: true);
        }
    }

    /// <summary>Remote Control: at combat start one random enemy war machine other than the Catapult switches sides.</summary>
    void RemoteControlAtStart()
    {
        for (int side = 0; side < 2; side++)
        {
            var h = S.Heroes[side];
            if (!h.Present || !h.HasPerk("HERO_SKILL_REMOTE_CONTROL")) continue;
            var machines = S.LivingOf(1 - side).Where(u => u.IsWarMachine && u.CreatureId != "WAR_MACHINE_CATAPULT").ToList();
            if (machines.Count == 0) continue;
            var m = machines[S.Rng.Next(machines.Count)];
            m.Side = side;
            Emit(new AbilityTriggered(Actor.Hero(side), "HERO_SKILL_REMOTE_CONTROL", m.Id));
        }
    }

    /// <summary>Seduction (exe 0097f610 case 0x148, 00985b4e): duration <see cref="SeduceDuration"/> (FUN_009774a0); nothing when 0.</summary>
    string? Seduce(Unit u, Unit t)
    {
        // exe 0097f610 case 0x148: not Immunity to Mind Control (derived flag), a creature not of the CREATURE_SUCCUBUS family
        // (FUN_004babf0 != 0x15) and not hypnotized (effect 0x14) — Immunity to Hypnotize is not tested.
        if (MindImmune(t) || t.HasEffect("SPELL_HYPNOTIZE") || t.CreatureId.Contains("SUCCUBUS")) return "target cannot be seduced";
        // exe 00985b4e: the charge is spent, then FUN_009774a0 gives the duration; nothing happens when it is 0.
        u.AbilityUses["ABILITY_SEDUCE"] = 1;
        double duration = SeduceDuration(u.Count, u.Power, t.Count, t.Power);
        if (duration <= 0) { Emit(new AbilityTriggered(u.Id, "ABILITY_SEDUCE", t.Id)); return null; }
        Emit(new AbilityTriggered(u.Id, "ABILITY_SEDUCE", t.Id));
        AddEffect(t, new Effect { Id = H5.Combat.Fx.Seduced, SourceSide = Controller(u), SourceUnit = u.Id, Remaining = duration, Positive = false, SpellLevel = 3, School = "MAGIC_SCHOOL_DARK" });
        AddEffect(u, new Effect { Id = FxSeducing, SourceUnit = t.Id, Remaining = duration, Positive = true, Dispellable = false });
        return null;
    }

    /// <summary>Seduction ends when the seducing stack dies.</summary>
    void EndSeductionOf(Unit dead)
    {
        foreach (var v in S.Units.Where(v => v.GetEffect(H5.Combat.Fx.Seduced)?.SourceUnit == dead.Id).ToList())
            RemoveEffect(v, H5.Combat.Fx.Seduced);
    }
}
