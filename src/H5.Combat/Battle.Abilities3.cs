using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat;

// Creature abilities added from the executable and the game's own ability texts:
// Treachery, Pack Hunter, Taunt, Eldritch Aura, Bond of Light, Power Feed, Set Snares,
// Defile Magic, Treant Union, Flamewave, Pack Dive, Battle Dive, Magic Magnetism.
// See docs/rules/EXE_FINDINGS.md for which parts are confirmed against H5_Game.exe.
public sealed partial class Battle
{
    const string FxDefiled = "FX_DEFILED", FxDiving = "FX_DIVING";

    IEnumerable<AbilityInfo> UnitAbilities3(Unit u)
    {
        bool Once(string id) => !u.AbilityUses.ContainsKey(id);
        var h = HeroOf(u);
        if (u.Has(Ab.PowerFeed) && PowerFeedAvailable(u, h))
            yield return new(Ab.PowerFeed, AbilityTargeting.None);
        if (u.Has(Ab.SetSnares)) yield return new(Ab.SetSnares, AbilityTargeting.Cell);
        if (u.Has(Ab.DefileMagic)) yield return new(Ab.DefileMagic, AbilityTargeting.Enemy);
        if (u.Has(Ab.TreeantUnion) && Once(Ab.TreeantUnion)) yield return new(Ab.TreeantUnion, AbilityTargeting.Friend);
        if (u.Has(Ab.PackDive) && Once(Ab.PackDive) && !u.HasEffect(H5.Combat.Fx.Entangled)) yield return new(Ab.PackDive, AbilityTargeting.Cell);
        if (u.Has(Ab.BattleDive) && !u.HasEffect(H5.Combat.Fx.Entangled)) yield return new(Ab.BattleDive, AbilityTargeting.Cell);
    }

    /// <summary>Handles abilities from <see cref="UnitAbilities3"/>; sets handled=false for anything else.</summary>
    string? DoAbilities3(Unit u, UseAbilityCmd c, Unit? t, out bool handled)
    {
        handled = true;
        switch (c.Ability)
        {
            case Ab.PowerFeed:
            {
                // Hero Spell Power + the creature's own spell power, capped by the hero's Knowledge,
                // until the end of combat or the creature's death; not cumulative.
                // exe 00985559: the value min(hero Knowledge, the stack's spell power) is computed ONCE here and stored as
                // the hero's permanent effect 0x14d linked to the stack (not recomputed when the stack shrinks).
                var h = HeroOf(u);
                h.Links[Ab.PowerFeed] = u.Id;
                h.Links[PowerFeedValue] = (int)Math.Min(CreatureSpellPower(u.Count, Math.Max(1, u.WeeklyGrowth)), h.Knowledge);
                Emit(new AbilityTriggered(u.Id, c.Ability));
                return null;
            }
            case Ab.SetSnares:
            {
                var cell = c.Cell!.Value;
                if (S.Obstacles.Contains(cell) || S.At(cell) != null) return "cell must be empty";
                // exe 0098614d: n = max(1, N / max(1, weekly growth)) (integer division).
                int ng = Math.Max(1, u.Count / Math.Max(1, u.WeeklyGrowth));
                var f = new FieldObject
                {
                    Id = S.NextFieldId++, Kind = "SNARE", Side = Controller(u), Cells = { cell },
                    Power = ng, SourceUnit = u.Id, HiddenFromEnemy = true,
                };
                S.Fields.Add(f);
                Emit(new AbilityTriggered(u.Id, c.Ability));
                Emit(new FieldChanged(f.Id, f.Kind, f.Cells, false));
                return null;
            }
            case Ab.DefileMagic:
            {
                if (!ExeCaster(t!)) return "target is not a caster";   // exe FUN_0097f610 case 0x146: HasAbility(CASTER)
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                AddEffect(t, new Effect { Id = FxDefiled, SourceUnit = u.Id, SourceSide = Controller(u), Value = u.Count, Positive = false, Dispellable = false });
                u.AbilityUses[DefileLink + t.Id] = 1;   // the defiler's 0x146 link (vf 0x298), Battle.Sweep18.cs
                return null;
            }
            case Ab.TreeantUnion:
            {
                // Dryads heal/resurrect a Treant stack, or are healed by an adjacent Treant stack.
                string baseTreant = "CREATURE_TREANT";
                bool targetIsTreant = t!.CreatureId == baseTreant || (Db.Creatures.TryGetValue(t.CreatureId, out var td) && td.BaseCreature == baseTreant);
                if (!targetIsTreant) return "target must be treants";
                u.AbilityUses[Ab.TreeantUnion] = 1;
                Emit(new AbilityTriggered(u.Id, c.Ability, t.Id));
                // exe 00986377: the treants get caster count × TreeanUnionCasterHits (+0x2cc), the dryads get
                // target count × TreeanUnionTargetHits (+0x2d0) — both counts taken before either heal.
                int toTreants = u.Count * (int)Stats.Get("combat/Creatures/Sylvan/TreeanUnionCasterHits", 4);
                int toDryads = t.Count * (int)Stats.Get("combat/Creatures/Sylvan/TreeanUnionTargetHits", 20);
                Heal(t, toTreants, resurrect: true, c.Ability);
                Heal(u, toDryads, resurrect: true, c.Ability);
                return null;
            }
            case Ab.PackDive:
            case Ab.BattleDive:
            {
                // Delayed air attack: the griffins leave the field and strike PackDive_DelayBeforAttack
                // turns later (exe spells 0x9a/0x15a, finishing strikes 0x9b ×2 / 0x15b ×PackDive_DamageMultiplier).
                var cell = c.Cell!.Value;
                if (c.Ability == Ab.PackDive) u.AbilityUses[Ab.PackDive] = 1;
                // Battle Dive (0x9a) stays up until it is removed (vf 0x260(0x9a, 0x7ffffffe, …)); the finish comes at once
                // or at the griffins' next turn start (Battle.Sweep15.cs). Pack Dive keeps PackDive_DelayBeforAttack.
                double delay = c.Ability == Ab.BattleDive ? double.PositiveInfinity
                    : Stats.Get("combat/Creatures/Haven/PackDive_DelayBeforAttack", 1);
                var f = new FieldObject
                {
                    Id = S.NextFieldId++, Kind = c.Ability == Ab.PackDive ? "PACK_DIVE" : "BATTLE_DIVE",
                    Side = Controller(u), Cells = { cell }, SourceUnit = u.Id, Remaining = delay,
                    Damage = u.Pos.X, Power = u.Pos.Y,      // origin, for the dive direction
                };
                S.Fields.Add(f);
                AddEffect(u, new Effect { Id = FxDiving, Remaining = delay + 1e-6, Positive = true, Dispellable = false });
                AddEffect(u, new Effect { Id = H5.Combat.Fx.Invisible, Remaining = delay + 1e-6, Positive = true, Dispellable = false });
                Emit(new AbilityTriggered(u.Id, c.Ability));
                Emit(new FieldChanged(f.Id, f.Kind, f.Cells, false));
                if (c.Ability == Ab.BattleDive && BattleDiveFinishesAtOnce(u, S.At(cell) is { } occ && occ.Id != u.Id ? occ : null))
                    BattleDiveFinish(u, f);
                return null;
            }
        }
        handled = false;
        return null;
    }

    // ------------------------------------------------------------------ passive hooks

    /// <summary>
    /// Treachery (exe FUN_008a0b60, vtable slot 0x68 of 00e4fe9c): once (flag +0x80), when count / reference count is
    /// below the threshold the goblins change sides. Threshold, single precision: (float)(Treachery × 0.01), minus
    /// level × GoblinKing_TreacheryBonusPerLevel when the stack carries SPELL_SPEC_GOBLIN_KING (0x13b, its +0x20 =
    /// the hero's level); the reference (+0xc) is the stack's initial count, at least 1; the ratio is compared in
    /// extended precision against the float threshold, so exactly 30 % (0.3 &lt; 0.300000012f) already defects.
    /// The traitors lose Hypnotize (0x14) and Seduce (0x148) (vf 0x270).
    /// </summary>
    void CheckTreachery(Unit t)
    {
        if (!t.Alive || !t.Has(Ab.Treachery) || t.AbilityUses.ContainsKey(Ab.Treachery)) return;
        float threshold = (float)((int)Stats.Get("combat/Creatures/Stronghold/Treachery", 30) * 0.01);
        var gk = HeroOf(t);
        if (gk.Present && gk.Specialization == "HERO_SPEC_GOBLIN_KING")
            threshold = (float)(threshold - gk.Level * (double)(float)Stats.Get("combat/HeroSpecializations/Barbarian/GoblinKing_TreacheryBonusPerLevel", 0.01));
        int reference = Math.Max(1, t.InitialCount);
        if (!((double)t.Count / reference < threshold)) return;
        t.AbilityUses[Ab.Treachery] = 1;
        t.Side = 1 - t.Side;
        if (t.HasEffect("SPELL_HYPNOTIZE")) RemoveEffect(t, "SPELL_HYPNOTIZE");
        if (t.HasEffect(H5.Combat.Fx.Seduced)) RemoveEffect(t, H5.Combat.Fx.Seduced);
        Emit(new AbilityTriggered(t.Id, Ab.Treachery));
    }

    /// <summary>
    /// Taunt (exe 00a65d50): each other enemy stack with TAUNT adjacent to the attack position may draw
    /// the melee attack to itself (trigger chance with Taunt_ProcFactor); the last success wins.
    /// </summary>
    Unit TauntRedirect(Unit attacker, Unit target, Cell from)
    {
        var result = target;
        foreach (var o in S.Living.Where(o => o.Id != target.Id && Controller(o) == Controller(target) && o.Has(Ab.Taunt)
                     && AdjacentAt(attacker, from, o)).ToList())
        {
            if (ProcRoll(o, attacker, Stats.Get("combat/Creatures/Stronghold/Taunt_ProcFactor", 1.2), soldiersLuckDoubles: true, secondRoll: false))
            {
                Emit(new AbilityTriggered(o.Id, Ab.Taunt, attacker.Id));
                result = o;
            }
        }
        return result;
    }

    /// <summary>
    /// Eldritch Aura (exe FUN_008a4b70 flag 0x1000): set on a stack when an adjacent stack of EITHER side (the enemy and
    /// the ally neighbour lists, not the stack itself) has the aura. A MAGIC_ATTACK shooter cannot shoot a flagged
    /// stack at all (FUN_00b3b330 returns 0) and its magic line skips flagged stacks (FUN_00a62030, vf 0x21c(0x1000)).
    /// </summary>
    bool EldritchFlag(Unit t) => S.Living.Any(o => o.Id != t.Id && HasAbilityNow(o, Ab.EldritchAura) && AreAdjacent(o, t));

    bool EldritchProtected(Unit attacker, Unit target, bool ranged) =>
        ranged && HasAbilityNow(attacker, Ab.MagicAttack) && EldritchFlag(target);

    /// <summary>Power Feed bonus to the hero's spell power (≤ Knowledge) while the feeding stack lives.</summary>
    double PowerFeedBonus(HeroState h)
    {
        if (!h.Links.TryGetValue(Ab.PowerFeed, out var id) || S.Unit(id) is not { Alive: true }) return 0;
        return h.Links.GetValueOrDefault(PowerFeedValue);
    }

    const string PowerFeedValue = "POWER_FEED_VALUE";

    bool _bondCopying;
    internal string? CastSpellId;   // the spell record of the cast being resolved (ResolveSpellCore)

    /// <summary>
    /// Bond of Light: a Light Magic effect spell landing on any stack is also applied to every Bond of Light
    /// creature, at Expert mastery (BondOfLight_MinDuplicatedEffectMastery), whoever cast it.
    /// </summary>
    void BondOfLightCopy(Unit original, Effect e)
    {
        // exe FUN_00983790 (00983ee3–00984058): Light school (FUN_00a34350 == 2) effect spells except Anti-Magic (0x1f) and
        // Teleport (0x20); the copy's mastery is max(BondOfLight_MinDuplicatedEffectMastery, the cast's own mastery).
        if (_bondCopying || e.School != "MAGIC_SCHOOL_LIGHT" || e.SpellLevel <= 0 || Db.Spell(e.Id) is not { } sp) return;
        if (e.Id is "SPELL_ANTI_MAGIC" or "SPELL_TELEPORT") return;
        // The cast's own record (00983ee3..00983f01): IsAimed (+0xcc, FUN_00a344a0) and not IsAreaAttack (+0xcd, FUN_00a34670)
        // — so the Mass versions (not aimed) are never copied; FUN_004e5cb0 (the damage spells) is false for every effect.
        var cast = CastSpellId != null && BaseSpell(CastSpellId) == e.Id ? Db.Spell(CastSpellId) ?? sp : sp;
        if (!cast.IsAimed || cast.IsAreaAttack) return;
        var m = (Mastery)Math.Max((int)e.Mastery, (int)Stats.Get("combat/Creatures/Sylvan/BondOfLight_MinDuplicatedEffectMastery", 3));
        _bondCopying = true;
        try
        {
            foreach (var b in S.Living.Where(b => b.Id != original.Id && b.Has(Ab.BondOfLight)).ToList())
                ApplyEffectSpell(e.SourceUnit, e.SourceSide >= 0 ? e.SourceSide : Controller(b), sp, m, e.Power, b, e.CasterLevel, null);
        }
        finally { _bondCopying = false; }
    }

    /// <summary>
    /// Defile Magic (exe FUN_00983790 → FUN_00c50a30 → FUN_0097efd0): resolve on the defiled caster's next spell. Returns the outcome:
    /// 1 fail, 2 half spell power, 3 double cost, 4 backfire (goblins' ATB reset; non-area hostile spell hits them).
    /// </summary>
    int DefileOutcome(Unit caster, H5.Core.Data.SpellDef sp)
    {
        var e = caster.GetEffect(FxDefiled);
        if (e == null) return 0;
        var defilers = DefilersOf(caster);   // exe FUN_00c50a30 → FUN_00c50920 (Battle.Sweep15.cs, Sweep18.cs)
        RemoveEffect(caster, FxDefiled);
        if (defilers.Count == 0) return 0;
        // The log's defiler with several linked: the last one to defile, else the first linked (the log is not traced).
        var goblins = S.Unit(e.SourceUnit) is { Alive: true } last && defilers.Contains(last) ? last : defilers[0];
        int outcome = DefileRoll(caster, defilers);
        if (outcome == 0) return 0;
        Emit(new AbilityTriggered(goblins.Id, Ab.DefileMagic, caster.Id));
        if (outcome == 4) foreach (var d in defilers) SetAtb(d.Id, 0);   // 0097efd0: every linked defiler (vf 0x18c(0))
        return outcome;
    }

    /// <summary>
    /// Set Snares outcome (exe FUN_009bb400 → FUN_009bb340 → FUN_00c506f0): N(t) = [record +0x100 BaseCreature ≠ 0
    /// (FUN_004babd0, NEG/SBB/NEG on that bool alone, 009bb36a)] + the creature interface's vf 0x1c (tier; 8 for a unique
    /// summon) + max(1, count / max(1, weekly growth)); N(g) = the snare's power (+0x68); table {25, 25, 25, 25}.
    /// Roll 1 → 0 stop (vf 0x48), 2 → 1 two tiles less (returns 2), 3 → 2 one tile less (returns 1), 4 → 3 misfire
    /// (setter's vf 0x18c(0): ATB 0, returns 0). The engine used the fan manual's ceil(tier + upgraded − 1 + N / growth).
    /// </summary>
    internal int SnareOutcome(Unit victim, FieldObject snare)
    {
        bool hasBase = Db.Creatures.TryGetValue(victim.CreatureId, out var d) && d.BaseCreature is { Length: > 0 } bc && bc != "CREATURE_UNKNOWN";
        int tier = victim.AbilityUses.ContainsKey(AvatarOfDeathMark) ? 8 : d?.Tier ?? victim.Tier;
        int nt = (hasBase ? 1 : 0) + tier + Math.Max(1, victim.Count / Math.Max(1, victim.WeeklyGrowth));
        return ShiftedRoll(nt, (int)snare.Power, new[] { 25, 25, 25, 25 }) - 1;
    }

    /// <summary>
    /// Snares along a walking path (flyers only trigger them on landing): the first enemy snare touched
    /// fires, is removed, and stops the walk, shortens it by 2 or 1 tiles, or misfires (setter's ATB → 0).
    /// </summary>
    List<Cell> ApplySnares(Unit u, List<Cell> path)
    {
        int first = -1;
        FieldObject? snare = null;
        for (int i = u.Flying ? path.Count - 1 : 1; i < path.Count && snare == null; i++)
        {
            var cells = u.CellsAt(path[i]).ToList();
            snare = S.Fields.Find(f => f.Kind == "SNARE" && f.Side != Controller(u) && f.Cells.Any(cells.Contains));
            if (snare != null) first = i;
        }
        if (snare == null) return path;
        S.Fields.Remove(snare);
        Emit(new FieldChanged(snare.Id, snare.Kind, snare.Cells, true));
        int outcome = SnareOutcome(u, snare);
        Emit(new AbilityTriggered(snare.SourceUnit, Ab.SetSnares, u.Id));
        int last = path.Count - 1;
        int end = outcome switch
        {
            0 => first,
            1 => Math.Max(0, last - 2),
            2 => Math.Max(0, last - 1),
            _ => last,
        };
        if (outcome == 3 && S.Unit(snare.SourceUnit) is { Alive: true } setter) SetAtb(setter.Id, 0);
        // The creature cannot end on an occupied cell; step back until it fits.
        while (end > 0 && !Fits(u, path[end])) end--;
        return path.Take(end + 1).ToList();
    }

    /// <summary>
    /// Flamewave (exe FUN_00a62030 @ 00a62367..00a62477, the strike loop's target builder): a melee strike (any strike of the
    /// loop, retaliations included) of a stack with ABILITY_FLAMEWAVE (0xa6) that is not the Flamestrike special 0x159 rolls
    /// FlameWave_ProcFactor (FUN_00a59990 flag 1, FUN_00a5a170). On a failure the list stays empty and the strike hits the
    /// main target alone (00a67581). On a success the wave cells are FUN_00a5d8d0 (<see cref="FlamewaveCells"/>), the
    /// victims the target's army on them (FUN_00b3d850, cell order, once each) and every victim's share is
    /// chop(1.0f / d) (FILD d, FDIVR 1.0), d = FUN_00b3c730 = the footprint gap between attacker and victim (1 next to
    /// it); the strike loop then multiplies each victim's truncated damage by its share (00a67bf3). Estimates (FixedRoll)
    /// do not roll.
    /// </summary>
    List<(Unit U, double F)> FlamewaveTargets(Unit a, Unit t, Hit hit)
    {
        var list = new List<(Unit U, double F)>();
        if (hit.FixedRoll == null && hit.Special != 0x159
            && ProcRoll(a, t, Stats.Get("combat/Creatures/Fortress/FlameWave_ProcFactor", 2), soldiersLuckDoubles: true, secondRoll: false))
        {
            Emit(new AbilityTriggered(a.Id, Ab.Flamewave, t.Id));
            var pa = ExePos(a);
            foreach (var c in FlamewaveCells(a, t))
                foreach (var v in S.Living)
                    if (v.Side == t.Side && !v.IsObject && !list.Any(x => x.U == v) && v.Cells().Contains(c))
                        list.Add((v, X87.Div(1.0, ExeFootprintDistance(pa, a.Size, ExePos(v), v.Size))));
        }
        if (list.Count == 0) list.Add((t, 1));
        return list;
    }

    /// <summary>
    /// The wave cells (exe FUN_00a5d8d0): the first cell of ExeRing(P, size, 1) round the attacker's exe position P that the
    /// target covers (vf 0xc0); none → no wave. d = that cell − P per axis, a negative component + size − 1 (FUN_00b3c690).
    /// Then for i = 1 .. FlameWave_WaveLength − 1 (RPGStats +0x3c8): the cell moves by d, k = its index on
    /// ring_i = ExeRing(P, size + i, i + 1) (the ring length when absent), and the 2i + 1 ring cells from index k − i on are
    /// added (index mod the ring length). The exe takes C's remainder there, which would read before the ring for k &lt; i —
    /// that never happens: the ring starts with its right column (FUN_00b3d010), from y = P.y + 1 − size − i, and a step
    /// d has x = 1 and y ≥ 0 there (a negative y gets size − 1), so a centre on that column has k ≥ i, and every other
    /// part of the ring comes after the column's size + 2i cells (an absent centre is k = the ring length).
    /// </summary>
    internal List<Cell> FlamewaveCells(Unit a, Unit t)
    {
        var cells = new List<Cell>();
        var p = ExePos(a); int s = a.Size;
        var covered = t.Cells().ToHashSet();
        var first = ExeRing(p, s, 1).FirstOrDefault(covered.Contains, new Cell(int.MinValue, int.MinValue));
        if (first.X == int.MinValue) return cells;
        cells.Add(first);
        int dx = first.X - p.X, dy = first.Y - p.Y;
        if (dx < 0) dx += s - 1;
        if (dy < 0) dy += s - 1;
        var cur = first;
        int length = (int)Stats.Get("combat/Creatures/Fortress/FlameWave_WaveLength", 5);
        for (int i = 1; i < length; i++)
        {
            var ring = ExeRing(p, s + i, i + 1);
            int n = ring.Count;
            cur = new Cell(cur.X + dx, cur.Y + dy);
            int k = ring.IndexOf(cur);
            if (k < 0) k = n;
            for (int j = 0; j < 2 * i + 1; j++) cells.Add(ring[(((k - i + j) % n) + n) % n]);
        }
        return cells;
    }

    /// <summary>Resolves an expired dive field: the griffins strike the cell's occupants (and, for Pack Dive, the line beyond).</summary>
    void ResolveDive(FieldObject f)
    {
        var u = S.Unit(f.SourceUnit);
        if (u is not { Alive: true }) return;
        RemoveEffect(u, FxDiving);
        RemoveEffect(u, H5.Combat.Fx.Invisible);
        var target = f.Cells[0];
        // Battle Dive never expires (its finish is Battle.BattleDiveFinish, Battle.Sweep15.cs); only Pack Dive gets here.
        {
            // Area of the finishing strike (exe FUN_0097a530 case 0x15a/0x15b): every cell of rows y and y+1 of the
            // target cell across the whole field width, enemy stacks only (FUN_00b3d850).
            double mult = Stats.Get("combat/Creatures/Haven/PackDive_DamageMultiplier", 0.75);
            var seen = new HashSet<int>();
            for (int x = 0; x < S.Width; x++)
                for (int y = target.Y; y < target.Y + 2; y++)
                    if (S.At(new Cell(x, y)) is { } v && v.Id != u.Id && Controller(v) != Controller(u) && !v.IsObject && seen.Add(v.Id) && u.Alive)
                        Strike(u, v, new Hit { Kind = AttackKind.Melee, Multiplier = mult, Special = 0x15b }, pattern: false);
        }
        MarkOfTheDamnedTrigger(u);   // 00984a00 case 0x15b → the cast tail 0098862c
    }

    /// <summary>
    /// Magic Magnetism (exe FUN_0085e330, run by the area and chain resolvers FUN_0085e7c0 / FUN_0085edb0 on the final
    /// per-victim amounts, any spell they resolve): every victim with the ability holds a share
    /// (count / weekly growth) * MagicMagnetism_DamageRedirectPercentPerWeeklyGrowth (integer division), T = sum of shares.
    /// Every other victim's amount D becomes max(0, trunc((float)D - (float)(D*T)*0.01f)); each magnet gets
    /// trunc((float)(share * sum D)*0.01f) on top of its own amount (sum D = the others' original amounts), times 100 / T
    /// (integer) when T &gt; 100. Nothing heals. Unresolved (NaN) entries are dealt nothing.
    /// </summary>
    List<double> MagnetismRedistribute(List<(Unit V, double D)> hits)
    {
        var dmg = hits.Select(h => double.IsNaN(h.D) ? 0 : h.D).ToList();
        int coef = (int)Stats.Get("combat/Creatures/Academy/MagicMagnetism_DamageRedirectPercentPerWeeklyGrowth", 5);
        var share = new int[hits.Count];
        int total = 0;
        for (int i = 0; i < hits.Count; i++)
            if (HasAbilityNow(hits[i].V, Ab.Magnetism) && hits[i].V.WeeklyGrowth > 0)
            {
                share[i] = hits[i].V.Count / hits[i].V.WeeklyGrowth * coef;
                total += share[i];
            }
        if (total == 0) return dmg;
        int sumOthers = 0;
        for (int i = 0; i < hits.Count; i++)
        {
            if (HasAbilityNow(hits[i].V, Ab.Magnetism)) continue;
            int d = Math.Max(0, (int)Math.Floor(dmg[i]));
            sumOthers += d;
            dmg[i] = Math.Max(0, (int)((double)(float)d - (double)(float)(d * total) * (double)0.01f));
        }
        for (int i = 0; i < hits.Count; i++)
        {
            if (!HasAbilityNow(hits[i].V, Ab.Magnetism)) continue;
            int add = (int)((double)(float)(share[i] * sumOthers) * (double)0.01f);
            if (total > 100) add = add * 100 / total;
            dmg[i] = Math.Max(0, (int)Math.Floor(dmg[i])) + add;
            if (add > 0) Emit(new AbilityTriggered(hits[i].V.Id, Ab.Magnetism));
        }
        return dmg;
    }
}
