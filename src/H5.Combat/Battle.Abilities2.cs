using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat;

// Further creature abilities (fan manual p.171-182): reactive movement, ally follow-ups and
// smaller activated abilities.
public sealed partial class Battle
{
    /// <summary>Cowardice: a struck stack runs off instead of retaliating (exe FUN_00a629b0 @ 00a62d86, FUN_00a5d790 mode 0).</summary>
    bool ReactiveRetreat(Unit attacker, Unit t)
    {
        if (!t.Alive || !attacker.Alive || !HasAbilityNow(t, Ab.Cowardice)) return false;
        if (!CanMove(t)) return false;
        // exe FUN_00a5d790(mode 0 Cowardice) → FUN_008a0250 / FUN_0089fd90 (sweep 10, ExeFleeDestination).
        if (ExeFleeDestination(t, attacker, 0) is not { } dest) return false;
        if (!Reachable(t).ContainsKey(dest)) return false;
        Emit(new AbilityTriggered(t.Id, Ab.Cowardice, attacker.Id));
        MoveUnit(t, dest);
        // Running costs Cowardice stacks UseCowardiceRP blood rage (exe FUN_00a629b0: only when the run succeeded).
        RageEvent(t, "UseCowardiceRP", action: true);
        return true;
    }

    /// <summary>
    /// Manoeuvre (exe FUN_00a629b0 @ 00a62e1b): the struck stack runs (FUN_00a5d790 mode 1 → 008a0520), then answers
    /// when r holds: r = the run context's byte +0x68 (FUN_0089ffc0 sets 1; 008a0520 keeps it when no destination is
    /// found, else the move's result FUN_00a66050, or 1 without moving for ABILITY_HOLD_GROUND), replaced by the
    /// adjacency test FUN_00b3d3f0 when the stack cannot shoot (vf 0x1e0). The answer is the ordinary retaliation
    /// FUN_00a646b0, a shot when the stack can shoot (<see cref="Retaliate"/>); the exe has no half-damage factor for it.
    /// <paramref name="moved"/>: the stack left its cell.
    /// </summary>
    bool ManoeuvreRun(Unit attacker, Unit t, out bool moved)
    {
        moved = false;
        bool ran = true;
        if (CanMove(t) && ExeFleeDestination(t, attacker, 1) is { } dest && Reachable(t).ContainsKey(dest))
        {
            Emit(new AbilityTriggered(t.Id, Ab.Maneure, attacker.Id));
            if (!HasAbilityNow(t, Ab.HoldGround)) { MoveUnit(t, dest); moved = true; }
        }
        if (!t.Alive || !attacker.Alive) return false;
        return CanShoot(t) ? ran : AreAdjacent(attacker, t);
    }

    /// <summary>
    /// Wheeling Attack (exe FUN_00a5fa50 builds the victims, FUN_00a61c50 hits them as the rider passes): the path
    /// points from index 1 (the start cell is skipped) up to, but not including, the last
    /// RideByAttack_LastPointsToExclude points are scanned; every enemy next to one of them is a victim, attached to the
    /// point it is closest to (first such point wins ties) and hit in path order. The damage is the base roll through the
    /// attack/defence stage with a luck multiplier of exactly 1 (no luck roll), truncated, then ×RideByAttack_DamageCoef
    /// truncated — dealt directly: no retaliation and no on-hit effects. The move routine FUN_00a66050 has no target
    /// argument and collects the victims on every move that is not forced (its last argument 0, 00a661cb): the attack's
    /// approach (00a6537b), a plain move or a frenzied approach (FUN_00c52f90 with no target, 00c530cb) and the walk to a
    /// touch target (FUN_00978490, 00978522) and Strike and Return's walk back (00a6594a); Maneuver passes 1 (008a0649). Nor does
    /// FUN_00a5fa50 (00a5fb19..00a5fb6e: every unit 00b3d560 returns is kept) or FUN_00a61c50 leave anyone out, so the
    /// main target is a victim too when it stands next to a scanned point.
    /// </summary>
    void RideByAttack(Unit u, List<Cell> path)
    {
        if (!u.Alive || !HasAbilityNow(u, Ab.RideByAttack) || path.Count < 2) return;
        int exclude = (int)Stats.Get("combat/Creatures/Dungeon/RideByAttack_LastPointsToExclude", 1);
        double coef = Stats.Get("combat/Creatures/Dungeon/RideByAttack_DamageCoef", 0.25);
        var victims = new Dictionary<int, (int Index, int Dist)>();
        for (int i = 1; i < path.Count - exclude; i++)
        {
            foreach (var e in S.Living.Where(e => Controller(e) != Controller(u) && !e.IsObject))
            {
                int d = Distance(u, path[i], e, e.Pos);
                if (d > 1) continue;
                if (!victims.TryGetValue(e.Id, out var v) || d < v.Dist) victims[e.Id] = (i, d);
            }
        }
        foreach (var id in victims.OrderBy(kv => kv.Value.Index).ThenBy(kv => kv.Key).Select(kv => kv.Key).ToList())
        {
            var e = S.Unit(id);
            if (e == null || !e.Alive) continue;
            // FUN_00a5c790 is called with a fixed luck multiplier of 1.0 (no luck or favoured-enemy roll); its integer
            // result is multiplied in single precision and truncated (FISTP under OR AH,0x0C at 00a61d42).
            int full = ComputeDamage(u, e, new Hit { Kind = AttackKind.Ability, Secondary = true }, ranged: false, luckMult: 1);
            int dmg = (int)(full * (float)coef);
            Emit(new AbilityTriggered(u.Id, Ab.RideByAttack, e.Id));
            if (dmg > 0) u.Frags += DealDamage(e, dmg, u.Id, AttackKind.Ability, Ab.RideByAttack) * e.Tier;
        }
    }


    void OnHitExtras(Unit a, Unit t, bool melee, bool retaliation, int dmg)
    {
        if (!a.Alive || !t.Alive || dmg <= 0) return;
        // Mana Drain: drains mana from casters and resurrects as many Spectres (p.178).
        if (HasAbilityNow(a, Ab.ManaDrain) && t.Mana > 0)
        {
            int drained = Math.Min(a.Count, t.Mana);
            t.Mana -= drained;
            Emit(new ManaChanged(t.Id, t.Mana));
            Emit(new AbilityTriggered(a.Id, Ab.ManaDrain, t.Id));
            Heal(a, drained * a.MaxHealthCache, resurrect: true, Ab.ManaDrain);
        }
        // Deadly Strike is resolved in the strike loop (Strike → DeadlyStrikeKills, exe FUN_00a5bf60).
    }

    /// <summary>Phoenix Rebirth: once per combat a killed stack rises again with as many creatures (p.179).</summary>
    bool TryRebirth(Unit t)
    {
        // A Phantom Forces copy (SPELL_PHANTOM, 0x28) never rises again (exe FUN_00a58bb0).
        if (!t.Has(Ab.Rebirth) || t.IsClone || t.AbilityUses.ContainsKey(Ab.Rebirth)) return false;
        t.AbilityUses[Ab.Rebirth] = 1;
        Emit(new AbilityTriggered(t.Id, Ab.Rebirth));
        t.Count = 0;
        Heal(t, t.InitialCount * t.MaxHealthCache, resurrect: true, Ab.Rebirth);
        return t.Count > 0;
    }

    IEnumerable<AbilityInfo> MoreUnitAbilities(Unit u)
    {
        if (u.Has(Ab.LuckGambler) && u.AbilityUses.GetValueOrDefault(Ab.LuckGambler) < 3) yield return new(Ab.LuckGambler, AbilityTargeting.Any);
        if (u.Has(Ab.RandomCaster) && u.AbilityUses.GetValueOrDefault(Ab.RandomCaster) < 3) yield return new(Ab.RandomCaster, AbilityTargeting.Enemy);
        if (u.Has(Ab.RandomCasterBless) && u.AbilityUses.GetValueOrDefault(Ab.RandomCasterBless) < 3) yield return new(Ab.RandomCasterBless, AbilityTargeting.Any);
        if (u.Has(Ab.Incinerate)) yield return new(Ab.Incinerate, AbilityTargeting.Enemy, NeedsAdjacency: true);
        if (u.Has(Ab.AmmoSteal) && !u.AbilityUses.ContainsKey(Ab.AmmoSteal)) yield return new(Ab.AmmoSteal, AbilityTargeting.Enemy);
        if (u.Has(Ab.SyphonMana) && Enemy(Controller(u)).Mana > 0) yield return new(Ab.SyphonMana, AbilityTargeting.None);
        if (u.Has(Ab.Scavenger)) yield return new(Ab.Scavenger, AbilityTargeting.DeadFriend);
        // Goblin Thrower (exe FUN_008a4b70, 008a4d38–008a4dbc): adjacent allied stacks of the goblin FAMILY (FUN_004babf0:
        // the creature's BaseCreature when set, else its id, == 0x75 CREATURE_GOBLIN) — goblins, trappers and defilers.
        if (u.Has(Ab.GoblinThrower) && Adjacent(u).Any(o => o.Side == u.Side && IsGoblinFamily(o)))
            yield return new(Ab.GoblinThrower, AbilityTargeting.Enemy);
        foreach (var more in UnitAbilities3(u)) yield return more;
    }

    /// <summary>Handles abilities from <see cref="MoreUnitAbilities"/>; returns null if not one of them.</summary>
    string? DoMoreAbilities(Unit u, UseAbilityCmd c, Unit? t, out bool handled)
    {
        handled = true;
        switch (c.Ability)
        {
            case Ab.LuckGambler:
            {
                // Wheel of Fortune: random 1..3 Luck to a friend or from a foe; opposite effects dispel (p.182).
                u.AbilityUses[Ab.LuckGambler] = u.AbilityUses.GetValueOrDefault(Ab.LuckGambler) + 1;
                int v = S.Rng.Range(1, 3) * (Controller(t!) == Controller(u) ? 1 : -1);
                var cur = t!.GetEffect("FX_WHEEL_OF_FORTUNE");
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                // exe 00985705: Range(1, 3), negated for an enemy, always (re)applied with the new value — an opposite
                // effect is replaced, not cancelled.
                // Duration (00985778..009857bd): FUN_004e57d0(0x14c, EDX = the caster's power vf 0x244, 0, 0) — case 0x14c
                // is the power itself in turns, ticks = trunc(power · 00a2d700).
                float len = (float)SpellTurnLength();
                double turns = (float)((int)X87.Mul(CreatureCasterPower(u, u.Count), len) / len);
                if (cur != null) RemoveEffect(t, "FX_WHEEL_OF_FORTUNE");
                AddEffect(t, new Effect { Id = "FX_WHEEL_OF_FORTUNE", Value = v, Remaining = turns, Positive = v > 0, SourceSide = u.Side });
                return null;
            }
            case Ab.RandomCaster:
            case Ab.RandomCasterBless:
            {
                // Random Curse / Random Blessing: a random level 1-3 Dark curse (or Light blessing on friends), Advanced mastery,
                // three times per combat (p.180, p.306).
                bool friend = Controller(t!) == Controller(u);
                if (friend && c.Ability == Ab.RandomCaster) return "djinns can only curse enemies";
                // exe 00987cb1: the fixed list of FUN_00979410, filtered for the target by FUN_009848a0 (RandomCasterPool).
                var pool = RandomCasterPool(u, c.Ability, t!);
                if (pool.Count == 0) return "no spell available";
                u.AbilityUses[c.Ability] = u.AbilityUses.GetValueOrDefault(c.Ability) + 1;
                var spell = pool[S.Rng.Next(pool.Count)];
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                // exe FUN_0097d7b0 reads the caster's vf 0x240 / vf 0x244 (vf 0x130 is the cast animation's time): sweep 13.
                ApplyEffectSpell(u.Id, Controller(u), spell, CreatureCastMastery(u, spell), (int)CreatureCastPower(u, spell), t, u.Level, null);
                return null;
            }
            case Ab.Incinerate:
            {
                // Fly up and strike an adjacent enemy for +50% damage without retaliation (p.176).
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                Strike(u, t, new Hit { Kind = AttackKind.Melee, Special = 0x142, Multiplier = Stats.Get("combat/Creatures/Dungeon/IncinerateCoef", 1.5) }, pattern: true);
                return null;
            }
            case Ab.AmmoSteal:
            {
                // One aimed hostile target (spell Ammo_Steal.xdb IsAimed, exe 009865a0). Range (target check FUN_0097f610
                // case 0x144, 009807a0..009807d1): with AmmoSteal_CalcDistanceIgnoreObstacles (RPGStats +0x2a0, true in
                // both data sets) the target is in reach when FUN_00b3c870(caster, target) ≤ (speed vf 0x48 −
                // AmmoSteal_DistanceDecrease (+0x2a4)) · 2. The false branch (an obstacle-aware path, FUN_00c540c0) is
                // not ported — no shipped data selects it.
                const string necro = "combat/Creatures/Necropolis/";
                int reach = (SpeedOf(u) - (int)Stats.Get(necro + "AmmoSteal_DistanceDecrease", 0)) * 2;
                if (t!.MaxShots <= 0 || t.IsWarMachine || AI.OriginalBattleAI.ExeDistance(u, u.Pos, t, t.Pos) > reach) return "target out of reach";
                u.AbilityUses[Ab.AmmoSteal] = 1;
                int n = AmmoStealAmount(u, t);
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                if (n > 0) t.Shots -= n;
                return null;
            }
            case Ab.SyphonMana:
            {
                var eh = Enemy(Controller(u));
                int drained = ManaDrainAmount(u, eh.Mana, syphon: true);   // exe FUN_0097bd60 (spell 0x13f)
                eh.Mana -= drained;
                Emit(new ManaChanged(Actor.Hero(eh.Side), eh.Mana));
                Emit(new AbilityTriggered(u.Id, c.Ability));
                var casters = S.LivingOf(u.Side).Where(o => o.MaxMana > 0).ToList();
                // Even split, the remainder going to the first stacks of the list (exe: amount / n + (i < amount % n)).
                int total = drained;
                for (int i = 0; i < casters.Count && total > 0; i++)
                {
                    int share = total / casters.Count + (i < total % casters.Count ? 1 : 0);
                    if (share <= 0) continue;
                    casters[i].Mana += share;
                    Emit(new ManaChanged(casters[i].Id, casters[i].Mana));
                }
                return null;
            }
            case Ab.Scavenger:
            {
                // exe FUN_00978490: the walk to the corpse's ring first (sweep 10, ExeWalkGoal); unreachable → refused.
                if (t == null || t.Alive || ExeWalkGoal(u, t) == null) return "corpse out of reach";
                if (!ExeWalkToTarget(u, t)) return null;
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                Heal(u, ScavengerHeal(t), resurrect: true, c.Ability);
                t.Removed = true;
                return null;
            }
            case Ab.GoblinThrower:
            {
                var goblins = Adjacent(u).Where(o => o.Side == u.Side && IsGoblinFamily(o)).OrderByDescending(o => o.TopHealth).First();
                Emit(new AbilityTriggered(u.Id, c.Ability, t!.Id));
                DealDamage(goblins, goblins.TopHealth, u.Id, AttackKind.Ability, c.Ability);
                Strike(u, t!, new Hit { Kind = AttackKind.Ranged }, pattern: false, rangedRetaliation: true);
                return null;
            }
        }
        return DoAbilities3(u, c, t, out handled);
    }

    /// <summary>FUN_004babf0 == 0x75: the creature's family (BaseCreature, or its own id for a base creature) is CREATURE_GOBLIN.</summary>
    bool IsGoblinFamily(Unit o) => o.CreatureId == "CREATURE_GOBLIN"
        || Db.Creatures.TryGetValue(o.CreatureId, out var d) && d.BaseCreature == "CREATURE_GOBLIN";
}
