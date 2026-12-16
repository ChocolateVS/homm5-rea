using Godot;
using H5.Core.Data;
using H5.Combat;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The combat screen's dynamic-battle displays, per frame from the session's <see cref="CombatSession.Timer"/>
/// (<see cref="DynamicBattleView"/>):
/// <list type="bullet">
/// <item>the tactics / preset fade messages (00543970, run by the screen update 0054ad10): UIGameRoot fadeParams
/// ID_TACTICS_FADEMESSAGE / ID_TACTICS_TIME_LIMIT / ID_CHOOSE_PRESET(_TIME_LIMIT) and their ID_WAIT_FOR_ENEMY_* forms
/// (0053df10), opened through the fade-message manager (007c4a50) when the screen's pair of states changes, the old one
/// closed (its vf 4; hidden at once, vf 0x44(0), when another follows); while one is open its "limit" value is the time
/// left in seconds, rounded up, when not 0;</item>
/// <item>the large ATB icon's TurnTime window (UI/CombatArena-Heavy/ATBBar/TurnTimeView, "&lt;value=time&gt;"; the bar's
/// CActionCountDown 00564830 over CCountDownValue 00562650 / 00562670): shown while the screen waits for this machine's
/// command on the current actor, the time left in whole seconds.</item>
/// </list>
/// Each message window runs on its own <see cref="FadeMessageClock"/> (00674e30, fed by 00673760 with the ms since its last
/// call; the first call gives 0): fade in, held at full alpha for the stable time, and — WaitForCommand (all eight Tactics
/// FadeParams have it) — held there until closed (vf 4, 00674e50), then faded out over FadeOutTime and removed.
/// </summary>
public sealed partial class CombatTimeViews : Control
{
    readonly CombatScreen _screen;
    readonly UiScreen _hud;
    (int Own, int Enemy) _pair;
    Fade? _open;
    readonly List<Fade> _live = new();

    sealed class Fade(UiScreen ui, FadeMessageClock clock)
    {
        public readonly UiScreen Ui = ui;
        public readonly FadeMessageClock Clock = clock;
        public ulong Last;
    }

    public CombatTimeViews(CombatScreen screen, UiScreen hud)
    {
        _screen = screen;
        _hud = hud;
        Name = "CombatTimeViews";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>Whether this machine's command is awaited now (the screen's unit / spell / ability command modes,
    /// 0x188 of its mode word: not playing back, a local human side to act, no auto-combat).</summary>
    bool Commanding()
    {
        var session = _screen.Session;
        return !_screen.IsPlaying && !session.Busy && !CombatScreen.Autoplay && session.Battle.State.Phase == BattlePhase.Combat
            && session.Battle.SideToAct is int side && session.LocalSides.Contains(side);
    }

    /// <summary>World vf 0x14 byte +1: a hot-seat game (both sides commanded here, or an adventure hot-seat battle).</summary>
    bool HotSeat() => _screen.Session.LocalSides.Count > 1 || CombatScreen.AdventureHost?.Session.IsHotSeat == true;

    public void Update(int largeActor)
    {
        var session = _screen.Session;
        var b = session.Battle;
        var timer = session.Timer;
        long now = CombatSession.NowMs;

        // 00543970: the fade message of the pair of states.
        var pair = session.Ended ? (0, 0) : DynamicBattleView.FadePair(b, timer, session.ViewSide, HotSeat());
        if (pair != _pair)
        {
            Close(replaced: pair != (0, 0));
            if (pair.Item1 != 0) Open(DynamicBattleView.FadeId(pair.Item1, enemy: false));
            else if (pair.Item2 != 0) Open(DynamicBattleView.FadeId(pair.Item2, enemy: true));
            _pair = pair;
        }
        int limit = timer == null ? 0 : DynamicBattleView.LimitSeconds(timer.LeftMs(now));
        if (_open != null && IsInstanceValid(_open.Ui) && limit != 0)
            _open.Ui.Node(_open.Ui.Root).SetValue("limit", limit.ToString());

        // 00564830: the large icon's TurnTime.
        if (_hud.Find("LargeIcon/TurnTime") is { } turnTime)
        {
            bool shown = largeActor != int.MinValue && DynamicBattleView.CountDownShown(b, timer, largeActor, Commanding());
            turnTime.Visible = shown;
            if (shown) turnTime.SetValue("time", DynamicBattleView.CountDownSeconds(timer!.LeftMs(now)).ToString());
        }
    }

    void Open(string id)
    {
        if (UiGameRoot.FadeParams(id) is not { } paramsPath || Game.Instance.Xdb.Load(paramsPath).Root is not { } f) return;
        var href = (string?)f.Element("Window")?.Attribute("href");
        if (string.IsNullOrEmpty(href)) return;
        UiScreen ui;
        try { ui = new UiScreen(H5.Core.Xdb.XdbRef.Parse(href, paramsPath).Path); }
        catch (Exception e) { GD.PushWarning($"[H5] fade message {id}: {e.Message}"); return; }
        var clock = new FadeMessageClock(f.Int("FadeInTime"), f.Int("StableTime"), f.Int("FadeOutTime"),
            (bool?)f.Element("WaitForCommand") ?? false);
        AddChild(ui);
        _open = new Fade(ui, clock) { Last = Time.GetTicksMsec() };
        _live.Add(_open);
        Step(_open, 0);
    }

    public override void _Process(double delta)
    {
        ulong now = Time.GetTicksMsec();
        for (int i = _live.Count - 1; i >= 0; i--)
        {
            var fade = _live[i];
            int dt = (int)(now - fade.Last);
            fade.Last = now;
            if (!Step(fade, dt)) _live.RemoveAt(i);
        }
    }

    /// <summary>00674e30 on one window; false once it is gone.</summary>
    bool Step(Fade fade, int dt)
    {
        if (!IsInstanceValid(fade.Ui)) return false;
        if (fade.Clock.Tick(dt) is not float alpha)
        {
            if (_open == fade) _open = null;
            fade.Ui.QueueFree();
            return false;
        }
        fade.Ui.Modulate = new Color(1, 1, 1, alpha);
        return true;
    }

    /// <summary>00543970 on a changed pair: the open message's vf 4 (00674e50), and when another follows its vf 0x44(0),
    /// hidden at once.</summary>
    void Close(bool replaced)
    {
        var open = _open;
        _open = null;
        if (open == null || !IsInstanceValid(open.Ui)) return;
        open.Clock.Close();
        if (replaced) { _live.Remove(open); open.Ui.QueueFree(); }
    }
}
