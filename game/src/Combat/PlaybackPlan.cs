using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using H5.Combat;
using H5Reborn.Arena;
using H5Reborn.Render;

namespace H5Reborn.Combat;

/// <summary>
/// An action's playback scheduled ahead, as the exe does it: the logic routines (the fight 00a65260, the move 00a6dba0,
/// the turn 00a6c010, the strike core 00a673c0, the damage flush 008d7f40, the death 00a6a420, the hero strike 008ceac0)
/// compute every step's time when the action is made, each unit keeping the time its last scheduled clip ends (its busy
/// time, vf 0x20 = unit −0x7c), and the playback's end is the largest of them over both armies' heroes and units (combat
/// vf 0xa0 = 00af25c0 → CCombatArmy vf 0x9c = 004da0a0). Times are seconds from the plan's start, in this client's clock.
/// </summary>
public sealed class PlaybackPlan
{
    /// <summary>The planned start of each event's step (index into the planned events).</summary>
    public readonly List<double> Starts = new();
    /// <summary>The playback's end: when the last scheduled step is over.</summary>
    public double End;
    /// <summary>
    /// The index of the first event whose length is not known ahead (its step is not traced, see AUDIT_COMBAT_UI
    /// "Action playback schedule"); -1 when the whole batch is scheduled. Times from that event on are not planned.
    /// </summary>
    public int OpenAt = -1;
    public string? OpenReason;
    /// <summary>The moments of each fight event, by the index of the event that opens it (00a65260's event).</summary>
    public readonly Dictionary<int, List<(CinematicCameras.Moment Id, double At)>> Fights = new();
    /// <summary>When each stack's last creature dies in the playback (the hit that leaves 0).</summary>
    public readonly Dictionary<int, double> Destroyed = new();
    public bool Closed => OpenAt < 0;
}

public partial class CombatScreen
{
    /// <summary>A unit as the plan sees it at a step: its place, angle and life.</summary>
    sealed class PlanUnit
    {
        public required UnitView View;
        public Vector3 Pos;
        public float Yaw;
        public bool Dead, Visible;
    }

    /// <summary>
    /// Schedules the given events ahead with the playback's own step rules (<see cref="Play"/>: each await there is a
    /// step here), starting from the playback's state now. The two must stay in step: `--move-frames`
    /// logs each event's planned and played start (<see cref="TracePlanStep"/>).
    /// </summary>
    PlaybackPlan PlanEvents(IReadOnlyList<BattleEvent> events)
    {
        var plan = new PlaybackPlan();
        var units = new Dictionary<int, PlanUnit>();
        PlanUnit? U(int id)
        {
            if (units.TryGetValue(id, out var pu)) return pu;
            if (View(id) is not { } v) return null;
            return units[id] = new PlanUnit { View = v, Pos = v.Position, Yaw = v.Rotation.Y, Dead = v.Dead, Visible = v.Visible };
        }
        Vector3 Global(PlanUnit u) => u.View.GetParent() is Node3D p ? p.ToGlobal(u.Pos) : u.Pos;
        float Towards(Vector3 from, Vector3 to) => Mathf.Atan2(to.X - from.X, to.Z - from.Z);
        // UnitView.TurnTo: no turn under 0.01 rad, else at least one frame's tween.
        double Turn(PlanUnit u, float yaw)
        {
            float delta = UnitView.YawDelta(u.Yaw, yaw);
            u.Yaw = yaw;
            return Math.Abs(delta) < 0.01f ? 0 : Math.Max(0.016f, u.View.TurnSeconds(delta));
        }
        double TurnHomeTime(PlanUnit u)
        {
            float yaw = ArenaGrid.FacingYaw(u.View.Side);
            return Math.Abs(UnitView.YawDelta(u.Yaw, yaw)) < 0.01f ? 0 : Turn(u, yaw);
        }

        double now = Now, t = 0;
        // The live pauses, as times from now.
        double remUntil = _attackRemainderUntil > 0 ? _attackRemainderUntil - now : 0;
        double pause = _strikePauseUntil > 0 ? _strikePauseUntil - now : 0;
        (int Target, double At)? strikeHit = _strikeHit is { } lsh ? (lsh.Target, lsh.At - now) : null;
        (int Attacker, int Target, double Landed, bool FirstBlow)? second = null;
        if (_secondShot is { } lss) { plan.OpenAt = 0; plan.OpenReason = "a second missile in flight"; return plan; }
        (double T, SpellSchedule S, PlanUnit? Caster)? spell = _spell is { } ls ? (ls.T - now, ls.S, ls.Caster is { } lc ? U(lc.UnitId) : null) : null;
        void SpellHit(int unit)
        {
            if (spell is { } c && c.T + c.S.HitFor(unit) is var at && at > t) t += Ms(at - t);
        }
        var storm = new Queue<double>(_stormTimes.Select(st => st - now));
        var fight = _fight;
        bool fightRanged = _fightRanged;
        int? fightIndex = null, lastBlow = _lastBlow?.Target;
        void Moment(CinematicCameras.Moment id, double at)
        {
            if (fightIndex is int fi && plan.Fights.TryGetValue(fi, out var list)) list.Add((id, at));
        }

        void Finish(bool retaliation)
        {
            double rem = retaliation ? 0 : remUntil - t;
            if (!retaliation) remUntil = 0;
            if (pause - t > rem) rem = pause - t;
            pause = 0;
            strikeHit = null;
            if (rem > 0) t += Ms(rem);
            if (!retaliation && spell is { } cast)
            {
                spell = null;
                if (cast.Caster is { Dead: false, Visible: true } cpu) t += Ms(TurnHomeTime(cpu));
            }
        }
        void EndFightStep()
        {
            Finish(false);
            if (second is { } ss) { second = null; t = Math.Max(t, ss.Landed); }
            if (fight is not { } f) return;
            double turns = 0;
            if (U(f.Attacker) is { Dead: false, Visible: true } a) turns = Math.Max(turns, TurnHomeTime(a));
            if (!fightRanged && U(f.Target) is { Dead: false, Visible: true } tg) turns = Math.Max(turns, TurnHomeTime(tg));
            t += Ms(turns);
        }
        void FightEnded()
        {
            Moment(CinematicCameras.Moment.EventEnd, t);
            fightIndex = null;
        }
        void BeginFight(AttackStarted a, int index)
        {
            fight = (a.Attacker, a.Target);
            fightRanged = a.Kind == AttackKind.Ranged;
            fightIndex = index;
            plan.Fights[index] = new();
        }
        void Open(int i, string why) { plan.OpenAt = i; plan.OpenReason = why; }

        for (int i = 0; i < events.Count && plan.OpenAt < 0; i++)
        {
            var e = events[i];
            // HoldForSecondShot.
            if (second is { } ss)
            {
                bool blow = e is Damaged { By: null } bd && bd.Source == ss.Attacker && bd.Target == ss.Target
                            || e is Missed bm && bm.Attacker == ss.Attacker && bm.Target == ss.Target;
                bool wait = ss.FirstBlow && (blow || e is LuckProc blp && blp.UnitId == ss.Attacker);
                if (!wait && e is not (TurnStarted or AttackStarted or Moved))
                {
                    if (blow) second = ss with { FirstBlow = true };
                }
                else { second = null; t = Math.Max(t, ss.Landed); }
            }
            if (_diveLanding != null || e is FieldChanged { Kind: "BATTLE_DIVE" or "PACK_DIVE" }) { Open(i, "a dive"); break; }
            plan.Starts.Add(t);
            switch (e)
            {
                case TurnStarted:
                    EndFightStep();
                    FightEnded();
                    fight = null;
                    break;

                case Moved m when U(m.UnitId) is { } mv:
                {
                    Finish(false);
                    AttackStarted? approach = null;
                    for (int j = i + 1; j < events.Count; j++)
                    {
                        if (events[j] is AttackStarted na) { approach = na.Attacker == m.UnitId && na.Kind == AttackKind.Melee ? na : null; break; }
                        if (events[j] is Moved or Teleported or TurnStarted or PhaseChanged or SpellCast) break;
                    }
                    if (approach != null) BeginFight(approach, i);
                    if (m.Path.Count > 0)
                    {
                        var v = mv.View;
                        var dest = Arena.Grid.StackCenter(new Vector2I(m.Path[^1].X, m.Path[^1].Y), v.Size);
                        if (v.Has("moveStart") && v.Has("moveEnd"))
                        {
                            mv.Yaw = Towards(Global(mv), v.GetParent() is Node3D p ? p.ToGlobal(dest) : dest);
                            t += Ms(Math.Max(0.2f, v.Length("moveStart"))) + Ms(Math.Max(0.2f, v.Length("moveEnd")));
                        }
                        else
                        {
                            var points = MovePoints(v, m.Path, m.Flying, mv.Pos);
                            float total = 0;
                            for (int k = 1; k < points.Count; k++) total += points[k - 1].DistanceTo(points[k]);
                            if (total > 0.01f)
                            {
                                double turn = Ms(Turn(mv, Towards(points[0], points[1]))), walk = Ms(total / v.LocomotionSpeed);
                                if (CombatLauncher.MoveFrames != null) GD.Print($"[H5] plan move {m.UnitId}: turn {turn:0.000} s, walk {walk:0.000} s ({total:0.00} / {v.LocomotionSpeed:0.00})");
                                t += turn + walk;
                                mv.Yaw = Towards(points[^2], points[^1]);
                            }
                        }
                        mv.Pos = dest;
                    }
                    if (approach == null && !mv.Dead) t += Ms(TurnHomeTime(mv));
                    break;
                }

                case Teleported tp when U(tp.UnitId) is { } tpu:
                    tpu.Pos = Arena.Grid.StackCenter(new Vector2I(tp.To.X, tp.To.Y), tpu.View.Size);
                    break;

                case AttackStarted a:
                {
                    bool retaliation = a.Kind == AttackKind.Retaliation && fight == (a.Target, a.Attacker);
                    Finish(retaliation);
                    bool strike = retaliation || a.Kind is AttackKind.Melee or AttackKind.Ranged;
                    if (a.Kind is AttackKind.Melee or AttackKind.Ranged && fight != (a.Attacker, a.Target)) BeginFight(a, i);
                    var target = U(a.Target);
                    var attacker = Actor.IsHero(a.Attacker) ? null : U(a.Attacker);
                    if (attacker != null && target != null)
                    {
                        var ap = Global(attacker);
                        float Face(PlanUnit u, Vector3 from, Vector3 to) => u.View.IsWarMachine ? ArenaGrid.FacingYaw(u.View.Side) : Towards(from, to);
                        double tt = a.Kind != AttackKind.Ranged ? Turn(target, Face(target, Global(target), ap)) : 0;
                        t += Ms(Math.Max(Turn(attacker, Face(attacker, ap, Global(target))), tt));
                    }
                    if (strike) Moment(retaliation ? CinematicCameras.Moment.RetaliateStart : CinematicCameras.Moment.AttackStart, t);
                    var hitMoment = retaliation ? CinematicCameras.Moment.RetaliateHit : CinematicCameras.Moment.AttackHit;
                    if (attacker != null)
                    {
                        var u = attacker.View;
                        string kind = a.Kind == AttackKind.Ranged ? "rangeattack" : "attack00";
                        if (!u.Has(kind)) kind = u.Has("attack00") ? "attack00" : "attack";
                        if (a.Kind is AttackKind.Melee or AttackKind.Retaliation && u.Has("attack01") && (Session.Battle.State.TurnCounter + a.Target) % 2 == 1)
                            kind = "attack01";
                        float action = u.ActionTime(kind), length = u.Length(kind);
                        string? shotXdb = a.Kind == AttackKind.Ranged && target != null ? CreatureModels.ShotFor(u.CreatureId) : null;
                        if (strike && shotXdb == null) Moment(hitMoment, t + action);
                        t += Ms(Math.Max(0.15f, action));
                        if (a.Kind is AttackKind.Melee or AttackKind.Retaliation && !u.IsWarMachine) strikeHit = (a.Target, t);
                        remUntil = t + Math.Max(0, length - action);
                        if (shotXdb != null && target != null)
                        {
                            var ap = Global(attacker);
                            var basis = (u.GetParent() as Node3D)?.GlobalBasis ?? Basis.Identity;
                            basis *= new Basis(Vector3.Up, attacker.Yaw);
                            // The hit point is taken from the target's place now (a shot's target does not move or turn).
                            var aim = target.View.HitPoint(ap) + (Global(target) - target.View.GlobalPosition);   // the view still stands where the plan began
                            float wallArc = Session.Battle.State.Unit(a.Attacker) is { } su && Session.Battle.State.Unit(a.Target) is { } tu
                                            && Session.Battle.ShotArcsOverTheWall(su, tu) ? Battle.WallShotArc : 0f;
                            double flight = Effects.ProjectilePlayer.PredictFlight(shotXdb, ap, basis, aim, wallArc) ?? 0;
                            bool twoMissiles = Session.Battle.State.Unit(a.Attacker) is { } shooter && shooter.Has(Ab.DoubleShot) && !shooter.Has(Ab.ChainShot);
                            if (twoMissiles)
                            {
                                var keys = u.ActionTimes(kind);
                                double secondLaunch = Math.Max(0, (keys.Count > 1 ? keys[1] : 0) - Math.Max(0.15f, action));
                                second = (a.Attacker, a.Target, t + Ms(Math.Min(4.0, secondLaunch + flight)), false);
                            }
                            t += Ms(Math.Min(3.0, flight));
                            if (strike) Moment(hitMoment, t);
                        }
                    }
                    else if (_siege?.ShooterFor(a.Attacker) is { } archer && target != null)
                    {
                        t += 0.5;
                        if (_siege.ShotFor(a.Attacker) is { } towerShot)
                            t += Ms(Math.Min(3.0, Effects.ProjectilePlayer.PredictFlight(towerShot, archer.GlobalPosition, archer.GlobalBasis,
                                (Global(target) + target.View.SignAnchor()) * 0.5f) ?? 0));
                    }
                    else if (Actor.IsHero(a.Attacker) && _heroes.GetValueOrDefault(Actor.HeroSide(a.Attacker)) is Character hero)
                    {
                        if (target is { Dead: false, Visible: true }) t += Ms(TurnHomeTime(target));
                        var (strikeChar, melee, shot) = HeroStrikeSetup(Actor.HeroSide(a.Attacker), hero);
                        var (_, _, clip, hit) = HeroStrikeClip(hero, strikeChar, melee);
                        t += Ms(Math.Max(0.05f, hit));
                        remUntil = t + Math.Max(0, clip - hit);
                        if (!melee && shot != null && target != null)
                            t += Ms(Math.Min(3.0, Effects.ProjectilePlayer.PredictFlight(shot, hero.GlobalPosition, hero.GlobalBasis,
                                (Global(target) + target.View.SignAnchor()) * 0.5f) ?? 0));
                    }
                    else t += 0.25;
                    break;
                }

                case Damaged d:
                    if (d.By == Ab.StormStrike && storm.TryDequeue(out var stormAt) && stormAt > t) t += Ms(stormAt - t);
                    else if (d.Kind == AttackKind.Spell) SpellHit(d.Target);
                    lastBlow = DeathHolds(d) ? d.Target : null;
                    if (U(d.Target) is { } dv)
                    {
                        if (d.CountLeft == 0) plan.Destroyed.TryAdd(d.Target, t);
                        if (d.By == Ab.StormStrike && d.CountLeft > 0)
                            pause = Math.Max(pause, t + (dv.View.Has("hit") ? dv.View.ActionTime("hit") : 0));
                        if (strikeHit is { } sh && sh.Target == d.Target && d.CountLeft > 0)
                            pause = sh.At + Math.Max(1.0, dv.View.Has("hit") ? dv.View.ActionTime("hit") : 0);
                    }
                    break;

                case UnitDied ud when U(ud.UnitId) is { } du:
                    if (lastBlow == ud.UnitId && du.View.Has("death")) pause = Math.Max(pause, t + du.View.ReactionTime("death"));
                    du.Dead = true;
                    if (!du.View.Has("death")) du.Visible = false;
                    break;

                case Healed h when U(h.Target) is { } hu:
                    SpellHit(h.Target);
                    hu.Dead = false;
                    hu.Visible = true;
                    break;

                case StackChanged sch when sch.Count == 0 && U(sch.UnitId) is { } scu:
                    scu.Visible = false;
                    break;

                case SpellCast sc:
                {
                    Finish(false);
                    Node3D? casterNode = Actor.IsHero(sc.Caster) ? _heroes.GetValueOrDefault(Actor.HeroSide(sc.Caster)) : U(sc.Caster)?.View;
                    var sp = ScheduleSpell(sc, casterNode, id => U(id) is { } pu ? Global(pu) : null);
                    var cpu = Actor.IsHero(sc.Caster) ? null : U(sc.Caster);
                    if (sp.Facing is float fy && cpu != null) cpu.Yaw = fy;
                    spell = (t, sp, cpu);
                    remUntil = Math.Max(remUntil, t + sp.End);
                    break;
                }

                case UnitSummoned us:
                    SpellHit(us.UnitId);
                    break;

                case AbilityTriggered { Ability: "CATAPULT_SHOT" }:
                    Open(i, "a catapult shot");
                    break;

                case AbilityTriggered { Ability: Ab.StormStrike } stk when View(stk.UnitId) is { } striker:
                    // 00a608d0: victim i's damage is queued at the chain's time i (the playback's PlayChain, not played here).
                    storm.Clear();
                    foreach (var dt in PlayChain("STORMSTRIKE", QueuedStormVictims(events.Skip(i + 1)), striker, null, play: false))
                        storm.Enqueue(t + dt);
                    break;

                case DuelArmyChanged:
                    // The views are replaced: what follows is planned again from the new ones.
                    Open(i + 1 < events.Count ? i + 1 : i, e.GetType().Name);
                    break;

                case BuildingDamaged:
                    Finish(false);
                    break;

                case BattleEnded:
                    Finish(false);
                    break;
            }
        }
        if (plan.OpenAt >= 0) return plan;
        // RunPlayback's tail: the open fight's end.
        EndFightStep();
        FightEnded();
        plan.End = t;
        return plan;
    }

    // ---------------------------------------------------------------- the plan in the playback

    PlaybackPlan? _plan;
    /// <summary>The playback time the plan's 0 stands for, and the index of the next event in it.</summary>
    double _planT0;
    int _planNext;
    /// <summary>The turn bar's rebuild of this batch is scheduled (or done): the strip is rebuilt then, not at a death.</summary>
    bool _barRebuildPlanned, _barCaptured;

    /// <summary>Plans the events from <paramref name="e"/> (about to play) on when the current plan does not reach it.</summary>
    void PlanFrom(BattleEvent e)
    {
        if (_plan != null && (_plan.Closed || _planNext < _plan.OpenAt) && _planNext < _plan.Starts.Count) return;
        var events = new List<BattleEvent> { e };
        events.AddRange(_queue);
        _plan = PlanEvents(events);
        _planT0 = Now;
        _planNext = 0;
        if (CinematicCameras.Trace || CombatLauncher.MoveFrames != null)
            GD.Print($"[H5] plan {events.Count} events: " + (_plan.Closed ? $"end {_plan.End:0.000} s" : $"open at {_plan.OpenAt} ({_plan.OpenReason})")
                     + (_plan.Destroyed.Count > 0 ? $", destroyed {string.Join(" ", _plan.Destroyed.Select(kv => $"{kv.Key}@{kv.Value:0.000}"))}" : ""));
        // The turn bar (exe 0055dda0, every frame from 0054ad10): once the action is made the queue's version differs from
        // the bar's, and the bar is rebuilt as soon as now > the playback's end − 1500 ms (00a2d850) — a destroyed stack
        // leaves it then, not at its death.
        if (_plan.Closed && !_barRebuildPlanned)
        {
            _barRebuildPlanned = true;
            double at = Math.Max(0, _plan.End - 1.5);
            if (CinematicCameras.Trace || CombatLauncher.MoveFrames != null) GD.Print($"[H5] plan: turn bar rebuild at {at:0.000} s");
            // The rebuild's other test, combat vf 0xb8 = 00af1b70 (either army's vf 0xbc = 004ddee0, army +0x64: set by vf 0xd4
            // 004d9520 when its tactics placement opens, cleared by vf 0xd8 004d93b0), holds the bar while a side places.
            GetTree().CreateTimer(at).Timeout += () =>
            {
                if (IsInstanceValid(this) && Session.Battle.State.Phase != BattlePhase.Tactics) Hud.RebuildAtb();
            };
            // Dev: with `--death-screenshot=N:PATH`, the first batch that destroys a stack is captured just before and
            // after the bar's rebuild (PATH with _bar0 / _bar1).
            if (CombatLauncher.DeathScreenshot is { } ds && _plan.Destroyed.Count > 0 && !_barCaptured && (_barCaptured = true))
                foreach (var (dt, tag) in new[] { (-0.1, "_bar0"), (0.15, "_bar1") })
                {
                    var file = ds.Path.Replace(".png", tag + ".png");
                    GetTree().CreateTimer(Math.Max(0.01, at + dt)).Timeout += () =>
                    {
                        GetViewport().GetTexture().GetImage().SavePng(file);
                        GD.Print($"[H5] capture {file} (turn bar rebuild {(dt < 0 ? "before" : "after")}, destroyed {string.Join(",", _plan?.Destroyed.Keys ?? Enumerable.Empty<int>())})");
                    };
                }
        }
    }

    /// <summary>
    /// Before each event: plans ahead when needed, sets the plan's clock to the event's planned start (the playback then
    /// waits for it) and logs it against the time the playback reached it (the previous step's real end).
    /// </summary>
    void TracePlanStep(BattleEvent e)
    {
        PlanFrom(e);
        if (_plan == null) { _stepClock = null; return; }
        int i = _planNext++;
        _stepClock = i < _plan.Starts.Count ? _planT0 + _plan.Starts[i] : null;
        if (i >= _plan.Starts.Count || !(CinematicCameras.Trace || CombatLauncher.MoveFrames != null)) return;
        double played = Now - _planT0, planned = _plan.Starts[i];
        if (e is not (AtbChanged or EffectAdded or EffectRemoved or ManaChanged))
            GD.Print($"[H5] plan step {i} {e.ToString()[..Math.Min(e.ToString().Length, 110)]}: planned {planned:0.000} s, reached {played:0.000} s ({(played - planned) * 1000:+0;-0} ms)");
    }

    /// <summary>The planned moments of the fight event that opens at the event being played (relative to now).</summary>
    List<(CinematicCameras.Moment Id, double In)>? PlannedFight()
    {
        if (_plan == null || !_plan.Closed || !_plan.Fights.TryGetValue(_planNext - 1, out var list)) return null;
        double played = Now - _planT0;
        return list.Select(m => (m.Id, m.At - played)).ToList();
    }
}
