using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using H5.Assets.Effects;
using H5.Combat;
using H5Reborn.Render;

namespace H5Reborn.Combat;

/// <summary>
/// A spell cast's presentation, scheduled when the cast is made (exe 00983790, the same path for hero and creature
/// casters; the effect pass 0097d7b0). Times are seconds from the cast's start T, each a whole number of ms as the exe
/// keeps them (truncated: FISTP with the control word | 0xc00). Used by the playback (AnimateSpell) and by the plan
/// (PlanEvents) alike, so both follow one timing model.
/// </summary>
public sealed class SpellSchedule
{
    /// <summary>The caster's clip ("buff" or "cast"; null: none) and the angle it is queued with (null: unchanged).</summary>
    public string? Clip;
    public float? Facing;
    /// <summary>Th: the clip's first action key (008b8060), 1000 ms without a clip.</summary>
    public double Th;
    /// <summary>The caster's busy time: the clip's end (008b7f10; 2000 ms without a clip).</summary>
    public double CasterEnd;
    /// <summary>A missile from the caster (Magic Arrow / Fireball, 009790c0): its Shot xdb, launched at Th.</summary>
    public string? Missile;
    public Vector3 MissileTo;
    /// <summary>Teff: when the effect pass starts (Th, or the missile's arrival).</summary>
    public double Teff;
    /// <summary>The spell visuals to play: xdb, world point, start.</summary>
    public readonly List<(string Visual, Vector3 At, double Start)> Visuals = new();
    /// <summary>When the spell's result lands on each target (damage, a summoned stack); <see cref="Hit"/> for the rest.</summary>
    public readonly Dictionary<int, double> Hits = new();
    public double Hit;
    public double End => Math.Max(CasterEnd, Hits.Values.DefaultIfEmpty(Hit).Max());

    public double HitFor(int unit) => Hits.TryGetValue(unit, out var h) ? h : Hit;

    /// <summary>Truncated whole ms (00a713c0 / 00a706e0: FLDCW with the rounding bits set to chop).</summary>
    public static double TruncMs(double seconds) => Math.Floor(seconds * 1000 + 1e-6) / 1000;
}

public partial class CombatScreen
{
    /// <summary>
    /// Schedules a cast (see <see cref="SpellSchedule"/>). <paramref name="pos"/> gives a unit's world position as the
    /// cast sees it (the plan passes its own). Traced: 00983790 → caster vf 0x130 = 00a713c0 (clip, angle, Th, busy),
    /// 009790c0 (missile), 0097d7b0's single-target / area / mass cases (00a706e0, 00a70d90: hit = start + HitDelay).
    /// </summary>
    SpellSchedule ScheduleSpell(SpellCast sc, Node3D? caster, Func<int, Vector3?> pos)
    {
        var sp = new SpellSchedule();
        var def = Game.Instance.Db.Spell(sc.Spell);
        Vector3? casterPos = caster == null ? null : caster is UnitView cuv && pos(cuv.UnitId) is { } cp ? cp : caster.GlobalPosition;
        Vector3? targetPos = sc.Target is int tid ? pos(tid) : null;
        Vector3? cellPos = sc.Cell is { } c ? Arena.Grid.CellCenter(new Vector2I(c.X, c.Y)) : null;
        // 00a713c0: the angle towards the target unit (vf 0xa0), else the cell's world point (combat vf 0x6c), else the
        // current facing; the clip is queued with it (008b8e40 case 3) — no turn interval.
        if (casterPos is { } from && (targetPos ?? cellPos) is { } aim && caster is UnitView)
            sp.Facing = Mathf.Atan2(aim.X - from.X, aim.Z - from.Z);
        // The clip: "buff" when the caster has one and (the spell's Target is not TARGET_HOSTILE, its school is
        // MAGIC_SCHOOL_SPECIAL (7) or it is spell 0x43), else "cast". GAP: the extra test for a caster whose vf 0x74
        // object has vf 0x258 == 4 (both conditions required) is not decoded.
        bool buffy = def != null && (def.Target != "TARGET_HOSTILE" || def.School == "MAGIC_SCHOOL_SPECIAL" || def.Index == 0x43);
        float key = -1, length = 0;
        if (caster is UnitView u)
        {
            string? kind = buffy && u.Has("buff") ? "buff" : u.Has("cast") ? "cast" : null;
            if (kind != null) { sp.Clip = kind; key = u.ReactionTime(kind); length = u.Length(kind); }
        }
        else if (caster is Character hero)
        {
            string? kind = buffy && hero.Has("buff") ? "buff" : hero.Has("cast") ? "cast" : null;
            if (kind != null)
            {
                sp.Clip = kind;
                length = (float)hero.Player.GetAnimation(Character.Lib + kind).Length / hero.SpeedFactor(kind);
                key = HeroActionTime(hero, kind, length * 0.5f);
            }
        }
        sp.Th = sp.Clip != null ? SpellSchedule.TruncMs(key) : 1.0;
        sp.CasterEnd = sp.Clip != null ? SpellSchedule.TruncMs(length) : 2.0;
        sp.Teff = sp.Th;
        // 009790c0: Magic Arrow (1) and Fireball (5) fly their named Shot from the caster; the effect starts on arrival.
        if (def?.Index is 1 or 5 && caster != null && casterPos is { } mfrom && (targetPos ?? cellPos) is { } mto
            && NamedShot(def.Index == 1 ? "MAGIC_ARROW" : "FIREBALL") is { } shotPath)
        {
            var basis = caster.GlobalBasis;
            if (sp.Facing is float fy) basis = (caster.GetParent() as Node3D)?.GlobalBasis * new Basis(Vector3.Up, fy) ?? basis;
            if (Effects.ProjectilePlayer.PredictFlight(shotPath, mfrom, basis, mto) is float flight)
            {
                sp.Missile = shotPath;
                sp.MissileTo = mto;
                sp.Teff = sp.Th + SpellSchedule.TruncMs(flight);
            }
        }
        var visuals = def != null && !string.IsNullOrEmpty(def.SourcePath) ? Effects.EffectAssets.Loader.LoadSpellVisuals(def.SourcePath) : new List<SpellVisualDef>();
        double HitAfter(double start, int i) => i < visuals.Count ? SpellSchedule.TruncMs(start + visuals[i].HitDelay) : start;
        // 0097d7b0: a unit target → its visual at the target from Teff (vf 0x280 = 00a706e0), the result at Teff + HitDelay;
        // a cell → at the cell (vf 0x288); neither → the mass case (0085f330): visual[0] at the field's centre
        // (combat vf 0x74) and visual[1] on each target.
        Vector3? at = targetPos ?? cellPos ?? (sc.Affected.Count == 1 ? pos(sc.Affected[0]) : null);
        if (at is { } p)
        {
            if (visuals.Count > 0) sp.Visuals.Add((visuals[0].Path, p, sp.Teff));
            sp.Hit = HitAfter(sp.Teff, 0);
        }
        else if (sc.Affected.Count > 0)
        {
            if (visuals.Count > 0) sp.Visuals.Add((visuals[0].Path, Arena.Grid.GridCenter, sp.Teff));
            sp.Hit = HitAfter(sp.Teff, 0);
            // GAP: each target's own time trunc(h + |centre − target| / v), v from RPGStats +0x9d4 (0085e180), is not
            // traced to a field: every target is taken at h.
            if (visuals.Count > 1)
                foreach (var id in sc.Affected)
                    if (pos(id) is { } tp) sp.Visuals.Add((visuals[1].Path, tp, sp.Hit));
        }
        else sp.Hit = sp.Teff;
        return sp;
    }

    /// <summary>The cast being played: its start on the playback's clock and its schedule (the results wait for it).</summary>
    (double T, SpellSchedule S, UnitView? Caster)? _spell;

    /// <summary>A result of the cast being played lands at its scheduled time (the damage, a summoned stack).</summary>
    async Task AwaitSpellHit(int unit)
    {
        if (_spell is { } c && c.T + c.S.HitFor(unit) is var at && at > Clock) await Delay(at - Clock);
    }
}
