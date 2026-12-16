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
    /// <summary>Chain Lightning's links (00a5c8c0): the shot's line from one unit to the next and the strike visual at
    /// the next, from Start (the playback takes the units' hit points when it fires them).</summary>
    public readonly List<(string Shot, int From, int To, double Start)> Links = new();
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
        // The clip: "buff" when the caster has one and (the spell's Target is not TARGET_HOSTILE (00a34520) or (its school
        // is MAGIC_SCHOOL_SPECIAL (7) or it is spell 0x43) (00a34610)), else "cast". 00a7158b: when the caster's hero
        // (vf 0x74 → vf 0) is of class 4 HERO_CLASS_DEMON_LORD (vf 0x258) and is not "Kha-Beleth" (01023348), both
        // tests are required. Taken for hero casters (GAP: whether a creature's vf 0x74 gives its army's hero).
        bool notHostile = def?.Target != "TARGET_HOSTILE", special = def?.School == "MAGIC_SCHOOL_SPECIAL" || def?.Index == 0x43;
        bool demonLord = Actor.IsHero(sc.Caster) && Session.Battle.State.Heroes[Actor.HeroSide(sc.Caster)] is { } hs
            && hs.Class == "HERO_CLASS_DEMON_LORD" && hs.HeroId != "Kha-Beleth";
        bool buffy = def != null && (demonLord ? notHostile && special : notHostile || special);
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
        // Chain Lightning (0097d7b0 → 0085edb0 → 00a5c8c0): link 0 at Teff; link k at the previous link's time +
        // DelayBetweenChains (not divided by the speed), the line from unit k − 1, then the strike visual at unit k from
        // the line's end, the link's time = trunc(that + StrikeDelay); each unit's damage at its link's time.
        // GAP: Biara's UBER_CHAIN_LIGHTNING (Shot/Heroes/Biara) is not scheduled this way; the first unit's visual is
        // taken as visual[0] (0085edb0 / 00a5c8c0 play none for it); a resisted link is skipped (Affected order).
        if (sc.Spell == "SPELL_CHAIN_LIGHTNING" && NamedShot("CHAIN_LIGHTNING") is { } chainPath
            && Effects.EffectAssets.Loader.LoadShot(chainPath) is { } chainShot && sc.Affected.Count > 0)
        {
            double t = sp.Teff;
            if (visuals.Count > 0 && pos(sc.Affected[0]) is { } p0) sp.Visuals.Add((visuals[0].Path, p0, t));
            sp.Hits[sc.Affected[0]] = t;
            for (int k = 1; k < sc.Affected.Count; k++)
            {
                t += chainShot.DelayBetweenChainsMs / 1000.0;
                sp.Links.Add((chainPath, sc.Affected[k - 1], sc.Affected[k], t));
                if (pos(sc.Affected[k - 1]) is { } a && pos(sc.Affected[k]) is { } b)
                    t = SpellSchedule.TruncMs(t + Effects.ProjectilePlayer.LineDuration(chainShot, a.DistanceTo(b)));
                t = SpellSchedule.TruncMs(t + chainShot.StrikeDelayMs / 1000.0);
                sp.Hits[sc.Affected[k]] = t;
            }
            sp.Hit = sp.Teff;
            return sp;
        }
        if (at is { } p)
        {
            if (visuals.Count > 0) sp.Visuals.Add((visuals[0].Path, p, sp.Teff));
            sp.Hit = HitAfter(sp.Teff, 0);
        }
        else if (sc.Affected.Count > 0)
        {
            if (visuals.Count > 0) sp.Visuals.Add((visuals[0].Path, Arena.Grid.GridCenter, sp.Teff));
            sp.Hit = HitAfter(sp.Teff, 0);
            // 0085f330: each target's visual[1] (vf 0x27c = 00a706e0) and its damage at t_i = trunc(h + d / v), d the
            // 3D distance from the field point to the target (world units), v = clamp(BossFirewallSpeed (RPGStats +0x9d4,
            // DefaultStats Spells; the reader 0095d290) · 0.001, ·, 100) · speed per ms (0085e180; speed 1). The
            // Armageddon / Holy / Unholy Word WaveSpeed fields are never read.
            // GAP: Armageddon's second hit near the field point (0085e550: StoneRadius / StoneDelay) is not scheduled.
            double v = Math.Max(0.001, Math.Min(BossFirewallSpeed * 0.001, 100.0));
            var centre = Arena.Grid.GridCenter;
            foreach (var id in sc.Affected)
                if (pos(id) is { } tp)
                {
                    double ti = SpellSchedule.TruncMs(sp.Hit + centre.DistanceTo(tp) / v / 1000.0);
                    sp.Hits[id] = ti;
                    if (visuals.Count > 1) sp.Visuals.Add((visuals[1].Path, tp, ti));
                }
        }
        else sp.Hit = sp.Teff;
        return sp;
    }

    static double? _bossFirewallSpeed;
    /// <summary>DefaultStats Spells/BossFirewallSpeed (stock 10).</summary>
    static double BossFirewallSpeed => _bossFirewallSpeed ??= double.TryParse(
        (string?)Game.Instance.Xdb.Load("GameMechanics/RPGStats/DefaultStats.xdb").Root?.Descendants("BossFirewallSpeed").FirstOrDefault(),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 10.0;

    /// <summary>The cast being played: its start on the playback's clock and its schedule (the results wait for it).</summary>
    (double T, SpellSchedule S, UnitView? Caster)? _spell;

    /// <summary>A result of the cast being played lands at its scheduled time (the damage, a summoned stack).</summary>
    async Task AwaitSpellHit(int unit)
    {
        if (_spell is { } c && c.T + c.S.HitFor(unit) is var at && at > Clock) await Delay(at - Clock);
    }
}
