using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The turn bar's strip animation (exe 00561e10 → 00560800, played by 0055ff90): a rebuild diffs the shown order against
/// the new one and queues phases on the bar's FIFO (+0x3c) — Remove, Move, Appear, the turn advance — run one after
/// another, the actions inside a phase together, each 0.5 s / clamp(combat time factor, 1, 5), linear.
/// The exe's strip slot 0 is the acting stack (the front icon); our strip shows from slot 1, so slot j is drawn at
/// x = (j − 1) · pitch and the front icon sits left of the clip.
/// The fifth phase is the Blood Rage blink (00564e80 / 00564b10 / 00564a80, see <see cref="QueueBlinks"/>).
/// GAP: the Blind / Person pulses and the large-icon effect (00560240,
/// 00561f30); the "changed" set (00a2dba0: Remove + Appear for a stack whose ATB position was set or got an effect
/// with a factor ≠ 1) is not tracked; the old large icon's fade-out is not drawn (one LargeIcon window: the new one
/// fades in over it); the combat time factor is taken as 1 (the combat speed option is not ported); the pitch is our
/// strip's 61 px (exe: ATBBar_Icon_Width 59 + S 00fd6be4 = 0).
/// </summary>
public partial class CombatHud
{
    enum StripKind { Remove, Move, Appear, FadeOut, Blink }

    sealed class StripAct
    {
        public AtbIcon Icon = null!;
        public StripKind Kind;
        public int From, To;
        public bool Up, Dying, Done;
    }

    /// <summary>ATBBar_MaxMoveStep (DAT_00f32c2c).</summary>
    const int MaxMoveStep = 5;
    /// <summary>ATBAction_AddRemove_Time / _Move_Time / _FadeOut_Time (0.5 s) over clamp(combat time factor, 1, 5) (00564b90).</summary>
    static double StripDuration => 0.5 / Math.Clamp(1.0, 1.0, 5.0);

    Func<AtbIcon>? _newAtbIcon;
    readonly Stack<AtbIcon> _stripSpare = new();
    /// <summary>The order the strip will show once its FIFO has run: [front] + upcoming, and the icon of each.</summary>
    List<int> _shownL = new();
    /// <summary>The rage record level (icon +0x30) of each icon of <see cref="_shownL"/>: the strip's icons are rebuilt
    /// from _shownL here while the exe keeps its icon objects.</summary>
    List<int> _shownRec = new();
    List<AtbIcon?> _stripIcons = new();
    readonly Queue<(List<StripAct> Acts, int LargeTo)> _stripFifo = new();
    (List<StripAct> Acts, int LargeTo)? _stripPhase;
    double _stripT;
    bool _stripActive, _stripStarted;

    float StripX(float slot) => _atbIconOrigin.X + Mathf.Round(IconStep * slot) - IconStep - _atbPos;

    AtbIcon TakeIcon(int actor, int slot, float alpha)
    {
        var icon = _stripSpare.Count > 0 ? _stripSpare.Pop() : _newAtbIcon!();
        FillIcon(icon, actor);
        icon.Root.Position = new Vector2(StripX(slot), _atbIconOrigin.Y);
        icon.Root.Modulate = new Color(1, 1, 1, alpha);
        icon.Root.Visible = _stripActive;
        icon.RageRec = 0;
        StopBlink(icon);
        return icon;
    }

    void ReleaseIcon(AtbIcon icon)
    {
        icon.Root.Visible = false;
        icon.Root.Modulate = Colors.White;
        icon.Actor = int.MinValue;
        StopBlink(icon);
        _stripSpare.Push(icon);
    }

    /// <summary>00561e10 / 00560800: queues the phases that take the strip from what it shows to <paramref name="current"/> + _atbUpcoming.</summary>
    void QueueStrip(int current)
    {
        if (_newAtbIcon == null || current == int.MinValue) { SetLarge(current); _shownL = new(); _shownRec = new(); return; }
        int k = IconCount + 2;   // the front icon, the visible slots and the partly scrolled one
        var newL = new List<int> { current };
        newL.AddRange(_atbUpcoming.Take(k - 1));
        var oldL = _shownL;
        if (!_stripActive && _stripFifo.Count == 0 && _stripPhase == null)
        {
            foreach (var ic in _stripIcons) if (ic != null) ReleaseIcon(ic);
            _stripIcons = oldL.Select((a, i) => (AtbIcon?)TakeIcon(a, i, 1)).ToList();
            for (int i = 0; i < _stripIcons.Count && i < _shownRec.Count; i++) _stripIcons[i]!.RageRec = _shownRec[i];
        }
        if (oldL.Count == 0)
        {
            // 005604b0: an empty bar — every icon appears in one phase, the large icon fades in.
            var appear = new List<StripAct>();
            _stripIcons = newL.Select((a, j) => (AtbIcon?)TakeIcon(a, j, 0)).ToList();
            for (int j = 1; j < newL.Count; j++) appear.Add(new StripAct { Icon = _stripIcons[j]!, Kind = StripKind.Appear, From = j, To = j });
            _shownL = newL;
            _shownRec = newL.Select(_ => 0).ToList();   // 005604b0 does not update the records (00563a20 leaves 0)
            _stripFifo.Enqueue((appear, current));
            return;
        }
        bool adv = oldL[0] != newL[0];
        if (!adv && oldL.SequenceEqual(newL))
        {
            // 0055f770: the same stacks in the same order — only the Blood Rage blinks (one phase); the contents refresh.
            for (int i = 0; i < newL.Count; i++) if (_stripIcons[i] is { } ic) FillIcon(ic, newL[i]);
            if (_stripPhase == null && _stripFifo.Count == 0) SetLarge(current);
            QueueBlinks();
            return;
        }
        var target = adv ? new List<int> { oldL[0] }.Concat(newL).ToList() : newL;
        var tIcons = new AtbIcon?[target.Count];
        var used = new bool[target.Count];
        var remove = new List<StripAct>(); var move = new List<StripAct>(); var appearL = new List<StripAct>(); var advance = new List<StripAct>();
        int vis = IconCount + 1;
        if (adv) { tIcons[0] = _stripIcons[0]; used[0] = true; }
        else if (_stripIcons.Count > 0 && _stripIcons[0] is { } front0) { tIcons[0] = front0; used[0] = true; FillIcon(front0, newL[0]); }
        for (int i = 1; i < oldL.Count; i++)
        {
            var icon = _stripIcons[i];
            if (icon == null) continue;
            int m = -1;
            for (int j = 1; j < target.Count; j++) if (!used[j] && target[j] == oldL[i]) { m = j; break; }
            if (m == i) { used[m] = true; tIcons[m] = icon; FillIcon(icon, target[m]); continue; }
            if (m == -1) { remove.Add(new StripAct { Icon = icon, Kind = StripKind.Remove, From = i, Up = false, Dying = true }); continue; }
            used[m] = true;
            if (i < vis && m < vis && Math.Abs(i - m) <= MaxMoveStep)
            {
                tIcons[m] = icon;
                FillIcon(icon, target[m]);
                move.Add(new StripAct { Icon = icon, Kind = StripKind.Move, From = i, To = m });
            }
            else
            {
                remove.Add(new StripAct { Icon = icon, Kind = StripKind.Remove, From = i, Up = m < i, Dying = true });
                var fresh = TakeIcon(target[m], m, 0);
                tIcons[m] = fresh;
                appearL.Add(new StripAct { Icon = fresh, Kind = StripKind.Appear, From = m, To = m });
            }
        }
        for (int j = 1; j < target.Count; j++)
            if (tIcons[j] == null)
            {
                // 005628d0: a new icon at its slot, alpha 0, then Appear.
                var fresh = TakeIcon(target[j], j, 0);
                tIcons[j] = fresh;
                appearL.Add(new StripAct { Icon = fresh, Kind = StripKind.Appear, From = j, To = j });
            }
        if (adv)
        {
            // The turn advance: the old front icon fades out, the rest move a slot, the large icon changes (00564fd0).
            if (tIcons[0] is { } front) advance.Add(new StripAct { Icon = front, Kind = StripKind.FadeOut, From = 0, Dying = true });
            for (int j = 1; j < target.Count; j++)
                if (tIcons[j] is { } ic) advance.Add(new StripAct { Icon = ic, Kind = StripKind.Move, From = j, To = j - 1 });
            _stripIcons = tIcons.Skip(1).ToList();
        }
        else _stripIcons = tIcons.ToList();
        _shownL = newL;
        _stripFifo.Enqueue((remove, int.MinValue));
        _stripFifo.Enqueue((move, int.MinValue));
        _stripFifo.Enqueue((appearL, int.MinValue));
        _stripFifo.Enqueue((advance, adv ? current : int.MinValue));
        if (!adv && _stripPhase == null && _stripFifo.Count == 4 && !_stripActive) SetLarge(current);
        QueueBlinks();
    }

    /// <summary>
    /// 00560800's last loop: for every icon of the new strip (+0x10) whose update 00563450 returns true — 00562fd0: the
    /// level of the rage record (00562f20; 0 when the marks are not shown) differs from the icon's (+0x30, 0 from the
    /// constructor 00563a20; the initial fill 005604b0 does not update it) — an item of vtable 00e1e058, all pushed as
    /// one more phase on the FIFO (after the turn advance; the only phase when the order is unchanged). The large icon's
    /// record is updated without a blink. Ours queues the phase only when it has an item (an empty one ends at once).
    /// </summary>
    void QueueBlinks()
    {
        var blinks = new List<StripAct>();
        for (int i = 0; i < _stripIcons.Count && i < _shownL.Count; i++)
        {
            if (_stripIcons[i] is not { } ic) continue;
            RageMarks(_shownL[i], out int level);
            if (level == ic.RageRec) continue;
            ic.RageRec = level;
            blinks.Add(new StripAct { Icon = ic, Kind = StripKind.Blink, From = i, To = i });
        }
        _shownRec = _stripIcons.Select(ic => ic?.RageRec ?? 0).ToList();
        if (blinks.Count > 0) _stripFifo.Enqueue((blinks, int.MinValue));
    }

    /// <summary>ATBAction_Blood_Rage_Blink_Max / _Min / _Period (005654f0: 1.0 / 0.0 / 5.0).</summary>
    const float BlinkMax = 1.0f, BlinkMin = 0.0f, BlinkPeriod = 5.0f;
    (int Time, int FadeIn, int FadeOut)? _blinkSeq;

    /// <summary>BloodRageBlink (UI/CombatArena-Heavy/ATBBar/BloodRageBlink.(BackgroundFrameSequence), the foreground of
    /// Icon_BloodRageLevel): Time, TimeFadeIn, TimeFadeOut (200 / 50 / 150 in both data sets).</summary>
    (int Time, int FadeIn, int FadeOut) BlinkSequence()
    {
        if (_blinkSeq is { } q) return q;
        int t = 200, fi = 50, fo = 150;
        try
        {
            var w = UiResources.Instance.LoadWindow("UI/CombatArena-Heavy/ATBBar/Icon_BloodRageLevel.(WindowSimpleShared).xdb");
            if (w.Foreground is { Kind: H5.Core.Ui.UiDrawableKind.FrameSequence } f) { t = f.FrameTimeMs; fi = f.FadeInMs; fo = f.FadeOutMs; }
        }
        catch (Exception e) { GD.PushWarning($"[H5] ATB blood rage blink: {e.Message}"); }
        return (_blinkSeq = (t, fi, fo)).Value;
    }

    /// <summary>00564e80 (start): BloodRageLevel's opacity (window vf 0xfc = 00a4e510, clamped to 0..1) 0 and its
    /// foreground BLOOD_RAGE_BLINK (vf 0x110 → vf 0xa8).</summary>
    void StartBlink(AtbIcon icon)
    {
        icon.BlinkMs = 0;
        icon.RageLevel.Modulate = new Color(1, 1, 1, 0);
        icon.RageBlink.Texture = RageTex("BLOOD_RAGE_BLINK");
        icon.RageBlink.Visible = icon.RageBlink.Texture != null;
        icon.RageBlink.SetMeta("seq", 0.0);
        icon.RageBlink.Modulate = new Color(0, 0, 0, 1);
    }

    /// <summary>00564a80 (finish): opacity Max, foreground BLOOD_RAGE_BLINK_EMPTY (a transparent texture).</summary>
    void StopBlink(AtbIcon icon)
    {
        icon.BlinkMs = 0;
        icon.RageLevel.Modulate = new Color(1, 1, 1, Math.Clamp(BlinkMax, 0, 1));
        icon.RageBlink.Visible = false;
    }

    /// <summary>
    /// 00564b10 (update, every frame with the frame's ms, from the frame the phase starts): elapsed += ms, opacity
    /// v = (Max − Min) · (elapsed / Period) · 0.001 + Min; done once v &gt; 0.999 (00e1e574) — 5 s with the defaults.
    /// The foreground's own pulse is CBackgroundFrameSequence's draw 00487010: t = ms since its clock (+0x48, started at
    /// its first draw; when t ≥ Time the clock moves to now − t mod Time, this frame still using t); factor t / FadeIn
    /// while t ≤ FadeIn (1 with FadeIn 0), else 1 − (t − FadeIn) / FadeOut (0 with FadeOut 0), times the window's
    /// opacity, clamped to 0..1. Ours starts that clock with the blink.
    /// </summary>
    bool UpdateBlink(AtbIcon icon, double ms)
    {
        icon.BlinkMs += ms;
        float v = (float)((BlinkMax - BlinkMin) * (float)(icon.BlinkMs / BlinkPeriod) * 0.001f + BlinkMin);
        icon.RageLevel.Modulate = new Color(1, 1, 1, Math.Clamp(v, 0, 1));
        var (time, fadeIn, fadeOut) = BlinkSequence();
        double start = (double)icon.RageBlink.GetMeta("seq", 0.0);
        double t = icon.BlinkMs - start;
        if (time > 0 && t >= time) icon.RageBlink.SetMeta("seq", icon.BlinkMs - t % time);
        float k = fadeIn <= 0 && fadeOut <= 0 ? 1f
            : fadeIn < t ? (fadeOut < 1 ? 0f : 1f - (float)(t - fadeIn) / fadeOut)
            : fadeIn < 1 ? 1f : (float)t / fadeIn;
        // The additive material drops alpha (the ADD texture has none), so the factor scales the added colour.
        float f = Math.Clamp(Math.Clamp(v, 0, 1) * k, 0, 1);
        icon.RageBlink.Modulate = new Color(f, f, f, 1);
        if (v > 0.999f) { StopBlink(icon); return true; }
        return false;
    }

    /// <summary>0055ff90, every frame after the scroll: pops the next phase once the last one is done and the strip has
    /// slid back (+0x64), runs its actions (00564140: t = 0 on the first frame, then + dt / duration, clamped to 1).</summary>
    void UpdateStrip(double delta)
    {
        if (_stripPhase is { } bp && bp.Acts.Count > 0 && bp.Acts[0].Kind == StripKind.Blink)
        {
            // 0055ff90: the phase ends when no icon has an item left (00562f00).
            bool all = true;
            foreach (var a in bp.Acts)
            {
                if (a.Done) continue;
                if (!_stripStarted) StartBlink(a.Icon);
                a.Done = UpdateBlink(a.Icon, delta * 1000);
                all &= a.Done;
            }
            _stripStarted = true;
            if (all) _stripPhase = null;
            return;
        }
        if (_stripPhase is { } ph)
        {
            double dur = StripDuration;
            if (_stripStarted) _stripT = dur <= 0 ? 1 : Math.Min(1, _stripT + delta / dur);
            _stripStarted = true;
            ApplyStrip(ph, (float)_stripT);
            if (_stripT >= 1)
            {
                foreach (var a in ph.Acts) if (a.Dying) ReleaseIcon(a.Icon);
                _stripPhase = null;
            }
            return;
        }
        if (_stripFifo.Count > 0)
        {
            if (_atbPos != 0) return;
            if (!_stripActive)
            {
                _stripActive = true;
                foreach (var i in _icons) i.Root.Visible = false;
                foreach (var ic in _stripIcons) if (ic != null) ic.Root.Visible = true;
                foreach (var (acts, _) in _stripFifo) foreach (var a in acts) a.Icon.Root.Visible = true;
            }
            var next = _stripFifo.Dequeue();
            _stripPhase = next;
            _stripT = StripDuration <= 0 ? 1 : 0;
            _stripStarted = false;
            if (next.LargeTo != int.MinValue) SetLarge(next.LargeTo);
            UpdateStrip(delta);   // the other phases ignore their first frame's delta (t = 0); a blink takes it (005638a0)
            return;
        }
        if (_stripActive)
        {
            _stripActive = false;
            foreach (var ic in _stripIcons) if (ic != null) ReleaseIcon(ic);
            _stripIcons = new();
            if (Screen.Find("LargeIcon") is { } large) large.Modulate = Colors.White;
            LayoutAtbIcons();
        }
    }

    void ApplyStrip((List<StripAct> Acts, int LargeTo) ph, float t)
    {
        float h = _icons.Count > 0 ? _icons[0].Root.Size.Y : 61;
        float y0 = _atbIconOrigin.Y;
        foreach (var a in ph.Acts)
        {
            var r = a.Icon.Root;
            switch (a.Kind)
            {
                case StripKind.Remove:   // 00564250: alpha 1 − t, y slides by ± h·t/2 (truncated)
                    r.Modulate = new Color(1, 1, 1, 1 - t);
                    r.Position = new Vector2(StripX(a.From), (float)Math.Truncate(y0 + (a.Up ? -1 : 1) * h * t * 0.5f));
                    break;
                case StripKind.Move:     // 005643b0: x = round(S/2 + (W+S)·(from + sgn·|Δ|·t))
                    r.Position = new Vector2(_atbIconOrigin.X + Mathf.Round(IconStep * (a.From + (a.To - a.From) * t)) - IconStep - _atbPos, r.Position.Y);
                    break;
                case StripKind.Appear:   // 00564530: drops in from h/2 above, alpha t
                    r.Modulate = new Color(1, 1, 1, t);
                    r.Position = new Vector2(StripX(a.To), (float)Math.Truncate(y0 - (1 - t) * h * 0.5f));
                    break;
                case StripKind.FadeOut:  // 00564330
                    r.Modulate = new Color(1, 1, 1, 1 - t);
                    break;
            }
        }
        if (ph.LargeTo != int.MinValue && Screen.Find("LargeIcon") is { } large) large.Modulate = new Color(1, 1, 1, t);   // 00564310
    }
}
