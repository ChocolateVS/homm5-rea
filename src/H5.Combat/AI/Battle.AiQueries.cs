using H5.Core.Data;

namespace H5.Combat;

// Engine queries the original combat AI's position value needs (src/H5.Combat/AI/CombatValue.cs); no state is changed.
public sealed partial class Battle
{
    /// <summary>
    /// FUN_00bfa360(unit, 10, 0), the caster's spell potential (value slot [2]): over the caster's spell entries
    /// (vf 0x248, 0x14 bytes, id at +4) that it may cast now (vf 0x220: hero FUN_00bc0030 = not a rune (FUN_00a345b0), known
    /// and castable (hero vf 0x158), a charged wand (FUN_00a34490 → FUN_00ca62e0) or cost FUN_009781e0(0) ≤ mana), that have a
    /// target (FUN_00982be0), are not Explosion (0xa2) or Death Wail (0x13c), not countered (FUN_009785e0: the enemy hero's armed
    /// Counterspell, effect 0x41, with mana − 2·cost ≥ 0) and deal damage (FUN_00977c80(0) = FUN_00976db0(FUN_00976b90)):
    /// casts = the wand's charges (FUN_00a34470 / FUN_00a34490), else mana / cost (100 when the cost is 0); none below 1;
    /// value = min(casts, 10) · damage / 10 (integer division), the best one kept (0 when none).
    /// GAP-details: the creature vf 0x220 (FUN_00a6bb10) is read as "mana ≥ cost"; FUN_00982be0's target test is the
    /// engine's spell immunity check on an enemy stack (<see cref="ExeSpellImmune"/>); of FUN_00976db0 only the elemental
    /// artifacts are applied; spell 0x3c (SPELL_SNIPE_DEAD, FUN_00a34260) takes the caster vf 0x78 path (not ported, 0).
    /// With <paramref name="cap"/> 4 and <paramref name="areaOnly"/> this is FUN_00bfa4e0 = FUN_00bfa360(4, 1), the autoplacement's
    /// area-attack term (FUN_00a2fd40): only entries whose spell record +0xcd (IsAreaAttack, FUN_00a34670) is set, min(casts, 4) · damage / 4.
    /// </summary>
    internal int AiSpellPotential(Unit? creature, HeroState? hero, int cap = 10, bool areaOnly = false)
    {
        int best = 0;
        int side = creature?.Side ?? hero!.Side;
        if (hero != null && !hero.Present) return 0;
        var enemyHero = S.Heroes[1 - side];
        // Every test of an entry is a pure query, so the cheap ones (the spell id, a damage spell) run first and an entry's
        // mastery, power, cost and wand are only worked out when it can count: the same result as the exe order of tests.
        if (hero != null)
        {
            // Each entry: the mana entries, then the wand entries of spells also known (DuplicateWandEntries).
            foreach (var (hid, wandEntry) in HeroSpells(hero).Select(x => (x, false)).Concat(DuplicateWandEntries(hero).Select(x => (x, true))))
            {
                var sp = Db.Spell(hid);
                if (sp == null || sp.School == "MAGIC_SCHOOL_RUNIC" || !CanCastWarcry(hero, sp) || areaOnly && !sp.IsAreaAttack) continue;
                if (!DamageEntry(sp, out var id)) continue;
                int cost = HeroManaCost(hero, sp), charges = WandFor(hero, sp.Id, wandEntry)?.Charges ?? -1;
                best = Math.Max(best, EntryPotential(sp, id, HeroMastery(hero, sp), HeroSpellPower(hero, sp), hero.Mana, cost, charges, side, hero, enemyHero, cap));
            }
        }
        else
        {
            var u = creature!;
            foreach (var k in u.Spells)
            {
                var sp = Db.Spell(k.Spell);
                if (sp == null || areaOnly && !sp.IsAreaAttack || !DamageEntry(sp, out var id)) continue;
                best = Math.Max(best, EntryPotential(sp, id, MoonWeek.SpellMastery(k.Mastery, sp.School, S.Week), CreatureCasterPower(u, u.Count),
                    u.Mana, CreatureManaCost(u, sp), -1, side, null, enemyHero, cap));
            }
        }
        return best;
    }

    /// <summary><see cref="AiSpellPotential"/>'s id tests: not Explosion / Death Wail and a damage spell (FUN_00976b90 gives 0 otherwise); <paramref name="id"/> = the base spell.</summary>
    static bool DamageEntry(SpellDef sp, out string id)
    {
        id = BaseSpell(sp.Id);
        if (sp.Id is "SPELL_ABILITY_EXPLOSION" or "SPELL_ABILITY_DEATH_WAIL") return false;
        return SpellDamageSpells.Contains(id);
    }

    /// <summary>The value of one <see cref="AiSpellPotential"/> entry that passed <see cref="DamageEntry"/>; 0 when it does not count.</summary>
    int EntryPotential(SpellDef sp, string id, Mastery m, double power, int mana, int cost, int charges, int side, HeroState? hero, HeroState enemyHero, int cap = 10)
    {
        if (charges < 0 && cost > mana) return 0;                                   // vf 0x220
        if (Counterable(sp) && enemyHero.Present && enemyHero.Links.ContainsKey(LinkCounterspell) && enemyHero.Mana - 2 * cost >= 0) return 0;
        var baseDef = Db.Spell(id) ?? sp;
        bool target = false;                                                        // FUN_00982be0
        foreach (var t in S.Units)
            if (t.Alive && !t.IsObject && Controller(t) != side && !ExeSpellImmune(t, sp, id, hero)) { target = true; break; }
        if (!target) return 0;
        int dmg = (int)ElementArtifactDamage(hero, sp.Element, SpellBaseDamage(baseDef, sp, m, power));
        if (dmg == 0) return 0;
        int casts = charges >= 0 ? charges : cost > 0 ? mana / cost : 100;
        if ((charges >= 0 || cost > 0) && casts < 1) return 0;
        return Math.Min(casts, cap) * dmg / cap;
    }

    /// <summary>
    /// The combat AI's path maps (FUN_008d0720(map, own, enemy, flyerAsWalker) → FUN_00c52e20 → FUN_00b3fac0 / FUN_00b5ebd0,
    /// then FUN_00b5f0d0 from the actor's cell): the obstacle grid without stacks (FUN_00b3fac0 with its unit flag set), plus
    /// the stacks of the actor's own army (FUN_00b3cf00(actor vf 0xc)) when <paramref name="own"/> and of the other army
    /// (vf 0x10) when <paramref name="enemy"/>, minus the actor (FUN_00b3cf30); no budget. A flyer (vf 0x190) searches an
    /// empty board (FUN_00b3fac0's flyer flag) unless <paramref name="flyerAsWalker"/>, then the obstacles only: FUN_00c52e20
    /// adds the stacks (FUN_00b3cf00, 0x00c52eae..0x00c52eeb) only for an actor that does not fly. The search is the walker search of
    /// <see cref="MoveSearch"/> (steps 2 / 3, FIFO cost buckets, MoveDirs order, strictly cheaper parents).
    /// Whole-path map think +0xfc: (own false, enemy true, flyerAsWalker false); think +0xe4: (true, true, true).
    /// With <paramref name="moatStop"/> (map +0x10 = 2: FUN_00c52e20's first flag clear, i.e. think +0x1c8 clear through
    /// FUN_008d0720) FUN_00b5f0d0 does not expand a cell other than the start whose flag bit 0x1000000 is set
    /// (<see cref="AiMoatFlag"/>): the search enters the moat but goes no farther from it.
    /// </summary>
    internal (Dictionary<Cell, int> Dist, Dictionary<Cell, Cell> Prev) AiPathMap(Unit u, bool own, bool enemy, bool flyerAsWalker, bool moatStop = false)
    {
        bool flyer = u.Flying && !flyerAsWalker;
        bool Blocked(Cell c)
        {
            if (!S.InBounds(c)) return true;
            if (flyer) return false;
            if (S.Obstacles.Contains(c) || GateBlocks(c, u)) return true;
            if (u.Flying) return false;
            foreach (var o in S.Units)
                if (o.Id != u.Id && o.Alive && !o.IsWarMachine && (o.Side == u.Side ? own : enemy) && o.Occupies(c)) return true;
            return false;
        }
        bool FitsHere(Cell p)
        {
            foreach (var c in u.CellsAt(p)) if (Blocked(c)) return false;
            return true;
        }
        var dist = new Dictionary<Cell, int> { [u.Pos] = 0 };
        var prev = new Dictionary<Cell, Cell>();
        var buckets = new SortedDictionary<int, Queue<Cell>> { [0] = new Queue<Cell>(new[] { u.Pos }) };
        while (buckets.Count > 0)
        {
            var first = buckets.First();
            var cur = first.Value.Dequeue();
            if (first.Value.Count == 0) buckets.Remove(first.Key);
            int cost = first.Key;
            if (cost > dist[cur]) continue;
            if (moatStop && cur != u.Pos && AiMoatFlag(u, cur)) continue;
            foreach (var d in MoveDirs)
            {
                var n = cur + d;
                int nc = cost + (d.X != 0 && d.Y != 0 ? MoveDiag : MoveOrth);
                if (dist.TryGetValue(n, out var old) && old <= nc) continue;
                if (!FitsHere(n)) continue;
                dist[n] = nc;
                prev[n] = cur;
                if (!buckets.TryGetValue(nc, out var q)) buckets[nc] = q = new Queue<Cell>();
                q.Enqueue(n);
            }
        }
        return (dist, prev);
    }

    /// <summary>
    /// The second grid of the AI maps (FUN_00b3cf30(combat, grid, actor) → FUN_00b5ebd0: flag +7 bit 0 = bit 0x1000000 of the
    /// cell word): the cells marked by the combat objects (combat vf 0x18 = +0x190, list +0x54, FUN_0085b370) of type 1
    /// (CArenaMoat: its 14-entry interface 00e8df90 vf 0 = 008b1e10 → 1; vf 0x14 = 00c510b0 marks every cell of its list
    /// +0xc) and type 2 (CArenaMoatMine, 00e8df24 vf 0 = 00a83aa0 → 2; vf 0x14 = 00c51c90 marks its one cell) whose vf 0x18(0, 0)
    /// holds (00c50fa0 / 00c50ef0: the owner army +8, the defender from combat vf 0x84(0), is set; a mine also needs its
    /// field −0x24 clear), minus the cells of the actor (vf 0xc4); the grid is then widened for the actor's size (FUN_00b3efb0)
    /// as the obstacle grid is. Ours: the siege moat cells (the mines lie in them) other than the actor's own, tested over the
    /// cells of a stack anchored at <paramref name="p"/>.
    /// </summary>
    internal bool AiMoatFlag(Unit u, Cell p) =>
        S.Siege is { Moat.Count: > 0 } sg && u.CellsAt(p).Any(c => sg.Moat.Contains(c) && !u.Occupies(c));

    /// <summary>
    /// FUN_00c52cc0(stack, 0, 0), the move search the danger score FUN_00c53310 runs for an enemy walker: budget 2 × speed
    /// (+0x14), map +0x10 = 2 (moat stop, <see cref="AiMoatFlag"/>) for a walker of the attacking army (army vf 0xac = 004d9380:
    /// combat vf 0x84(1) is this army) in any battle, else 1 (no stop); otherwise the engine's move search (<see cref="MoveSearch"/>).
    /// </summary>
    internal Dictionary<Cell, int> AiDangerReach(Unit t, int budget)
    {
        bool stop = !t.Flying && t.Side == 0 && S.Siege != null;
        var dist = new Dictionary<Cell, int> { [t.Pos] = 0 };
        var buckets = new SortedDictionary<int, Queue<Cell>> { [0] = new Queue<Cell>(new[] { t.Pos }) };
        while (buckets.Count > 0)
        {
            var first = buckets.First();
            var cur = first.Value.Dequeue();
            if (first.Value.Count == 0) buckets.Remove(first.Key);
            int cost = first.Key;
            if (cost > dist[cur]) continue;
            if (stop && cur != t.Pos && AiMoatFlag(t, cur)) continue;
            foreach (var d in MoveDirs)
            {
                var n = cur + d;
                int nc = cost + (d.X != 0 && d.Y != 0 ? MoveDiag : MoveOrth);
                if (budget >= 0 && nc > budget) continue;
                if (dist.TryGetValue(n, out var old) && old <= nc) continue;
                if (!Fits(t, n)) continue;
                dist[n] = nc;
                if (!buckets.TryGetValue(nc, out var q)) buckets[nc] = q = new Queue<Cell>();
                q.Enqueue(n);
            }
        }
        return dist;
    }

    /// <summary>
    /// FUN_0085c2c0(unit) as value slot [16] uses it: Σ vf 0x1c(unit, 1, 0) over the combat objects of type 5 the unit stands
    /// in (FUN_0085bbf0 on combat vf 0x18 = +0x190 from (−1, −1) to the unit's cells; an object counts when its vf 0x18 holds
    /// and its vf 0x10 takes the unit's cells). Type 5 is CArenaStorm (14-entry interface 00e91e6c vf 0 = 00c99620 → 5; the
    /// moat is type 1): vf 0x18 = 0098b2b0 (field −0x24 clear: still active), vf 0x10 = 00c99280 (a cell within 1 of the
    /// centre: the 3 × 3 field), vf 0x1c = 00c993a0 = FUN_0097d600(the storm's spell, unit) — the damage its tick deals.
    /// Ours: the engine's STORM fields (Call Storm) touching the unit, their damage (0 for an air-immune unit).
    /// GAP-detail: FUN_0097d600's own terms (resistances beyond the immunity) are the engine's stored field damage.
    /// </summary>
    internal int AiStormDamage(Unit u)
    {
        int sum = 0;
        foreach (var f in S.Fields)
            if (f.Kind == "STORM" && f.Cells.Any(u.Occupies) && !ElementImmune(u, Elements.Air)) sum += (int)f.Damage;
        return sum;
    }

    /// <summary>
    /// FUN_008a16b0(unit): Blood Rage applies — a living Stronghold creature (town 10, FUN_004ba910) other than the Wyvern family
    /// (FUN_004babf0 ≠ 0x7f) whose army's hero has HERO_SKILL_DEMONIC_RAGE (vf 0x290(0xac)); ours: ABILITY_DEMON_RAGED (the same
    /// set, AUDIT_COMBAT.md) and the side's hero with the skill.
    /// </summary>
    internal bool AiBloodRage(Unit u) =>
        u.Has(Ab.DemonRaged) && S.Heroes[u.Side] is { Present: true } h && h.SkillLevel(Sk.BloodRage) != Mastery.None;

    /// <summary>FUN_004babf0(stack) == 0x75 (CREATURE_GOBLIN family), as FUN_008d03a0 tests it.</summary>
    internal bool AiGoblinFamily(Unit o) => IsGoblinFamily(o);

    /// <summary>
    /// FUN_00a5c5a0(shooter, cell, size) as the AI's danger score uses it: 1.0 for a shooter that is not a creature (vf 0 ≠ 1,
    /// a war machine); otherwise the engine's range / wall penalty (<see cref="RangePenaltyFactor"/>) against
    /// <paramref name="target"/> standing at <paramref name="cell"/>.
    /// </summary>
    internal double AiRangeFactorAt(Unit shooter, Unit target, Cell cell)
    {
        if (shooter.IsWarMachine) return 1.0;
        var keep = target.Pos;
        target.Pos = cell;
        try { return RangePenaltyFactor(shooter, target); }
        finally { target.Pos = keep; }
    }
}
