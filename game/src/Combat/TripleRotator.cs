using Godot;
using H5.Combat;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The in-battle army switcher of a triple duel (NUI::CTripleHeroesRotator, vtable 00e206ac; created per side by the
/// combat screen 008272c0..0082738a → 0057f290 from the windows TRIPLE_ROTATOR_LEFT / _RIGHT = UI/CombatArena-Heavy/
/// TripleRotatorLeft / Right; set-up 0057e8b0: icons icon_0..icon_2, the button flee_start). Its source is the side's
/// CDuelArmyStorage (army vf 0xc4 through 008270b0).
/// <list type="bullet">
/// <item>The dial (+0x2c, −1 = the storage's current army) puts army (k + dial) % count on icon_k with the hero's portrait
/// (hero vf 0x28c; 0057eb20); icon 0 is unfaded, the others take the console value triple_heroes_fade_value (150) unless
/// enabled (IButton vf 0x40 = 0048e880, the getter beside the setter vf 0x3c), an army that is not alive triple_heroes_dead_fade_value (63) (0057f3e0, vf 0x11c with the value
/// four times: the button's backgrounds' colour = ARGB(v, v, v, v) (00b94f80 → 00b91a70 → 00a4ca60 per CBackground, +0x20); a
/// colour of 0 is redrawn with the data colour (00cb83d0 → 00cb8850), so 0 = unchanged).</item>
/// <item>Messages (0057f190), only for a side this client controls (+0x30) that may switch (storage vf 0x40) or has a
/// pending choice: triple_rotate_left (icon_2) / _right (icon_1) turn the dial by (dial + 2) % 3 / (dial + 4) % 3 and
/// choose that army (0057f110: CSetCurDuelArmy); triple_start_flee (0057ef80): with a pending choice, the first living
/// army from the dial is chosen and accepted (CSetCurDuelArmy + CAcceptCurDuelArmy, dial back to −1); without one, the
/// current army is chosen again (the dial = current), which makes the choice pending.</item>
/// <item>Icons (0057e720): icon_k is enabled (vf 0x3c) only while the side's choice is pending on its own dial (state 1:
/// 0057e6c0 ≠ 0 and the rotator's vf 0x10 = 0057e5b0, flee_start in its state 0 and enabled) and its army is alive — so
/// the dial turns only between the first press of flee_start and the accepting one, and the two side portraits are
/// dimmed outside it.</item>
/// <item>flee_start is enabled with state ≠ 0 and its tooltip (0057e6c0 / 0057ec60) is the related text
/// FLEE_START_NOT_YOUR_JOG_DIAL (0: not ours or no switch now), FLEE_START_PRESS_TO_ACCEPT_CHANGE (1: pending) or
/// FLEE_START_PRESS_TO_CHANGE (2).</item>
/// </list>
/// </summary>
public partial class TripleRotator : Control
{
    readonly CombatScreen _screen;
    readonly int _side;
    readonly UiScreen _ui;
    readonly TextureRect[] _faces = new TextureRect[3];
    int _dial = -1;

    const float FadeValue = 150f, DeadFadeValue = 63f;   // console floats registered by 0057f3e0

    public TripleRotator(CombatScreen screen, int side)
    {
        _screen = screen;
        _side = side;
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
        _ui = new UiScreen($"UI/CombatArena-Heavy/TripleRotator{(side == 0 ? "Left" : "Right")}.(WindowSimple).xdb");
        AddChild(_ui);
        for (int i = 0; i < 3; i++)
        {
            _faces[i] = new TextureRect
            {
                AnchorRight = 1, AnchorBottom = 1,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            _ui.Find($"icon_{i}")?.AddChild(_faces[i]);
        }
        _ui.Bus.On("triple_rotate_left", () => Rotate(left: true));
        _ui.Bus.On("triple_rotate_right", () => Rotate(left: false));
        _ui.Bus.On("triple_start_flee", StartFlee);
    }

    Battle B => _screen.Session.Battle;
    bool Mine => _screen.Session.LocalSides.Contains(_side) && !_screen.Session.Ended;
    int Dial => _dial < 0 ? Math.Max(0, B.CurrentDuelArmy(_side)) : _dial;

    /// <summary>0057e6c0: 0 not ours / no switch, 1 a pending choice (accept), 2 may change.</summary>
    int State => !Mine || !B.CanSwitchDuelArmy(_side) ? 0 : B.DuelArmyPending(_side) ? 1 : 2;

    /// <summary>The rotator's vf 0x10 (0057e5b0): flee_start in state 0 and enabled, which is <see cref="State"/> 1 (0057e6c0).</summary>
    public bool Pending => State == 1;

    bool Allowed => Mine && !_screen.Session.Busy && B.CanSwitchDuelArmy(_side);

    void Rotate(bool left)
    {
        // The messages come from icon_2 / icon_1, which 0057e720 enables only in state 1.
        if (!Allowed || State != 1) return;
        _dial = (Dial + (left ? 2 : 4)) % 3;
        _screen.Session.Submit(new SetDuelArmyCmd(_dial) { Side = _side });
        Refresh();
    }

    void StartFlee()
    {
        if (!Allowed) return;
        if (B.DuelArmyPending(_side))
        {
            int n = B.DuelArmyCount(_side), from = Dial, pick = -1;
            for (int k = 0; k < n && pick < 0; k++) if (B.DuelArmyAlive(_side, (from + k) % n)) pick = (from + k) % n;
            _dial = -1;
            if (pick >= 0) _screen.Session.Submit(new SetDuelArmyCmd(pick) { Side = _side });
            _screen.Session.Submit(new AcceptDuelArmyCmd { Side = _side });
        }
        else
        {
            _dial = B.CurrentDuelArmy(_side);
            _screen.Session.Submit(new SetDuelArmyCmd(_dial) { Side = _side });
        }
        Refresh();
    }

    /// <summary>0057eb20 / 0057ec60 / 0057e720: portraits, fades, the button state and its tooltip.</summary>
    public void Refresh()
    {
        int n = B.DuelArmyCount(_side);
        if (n == 0) { Visible = false; return; }
        if (!B.DuelArmyPending(_side) && !B.CanSwitchDuelArmy(_side)) _dial = -1;
        int state = State;
        for (int k = 0; k < 3; k++)
        {
            int i = (k + Dial) % n;
            var hero = B.DuelArmyHero(_side, i);
            _faces[k].Texture = hero != null && CombatIcons.Hero(hero.HeroId, large: false) is { } p ? UiResources.Instance.Texture(p) : null;
            bool alive = B.DuelArmyAlive(_side, i), on = state == 1 && alive;
            if (_ui.Find($"icon_{k}") is { } icon) icon.Enabled = on;
            float v = k == 0 || on ? 0 : FadeValue;
            if (!alive) v = DeadFadeValue;
            float m = v > 0 ? v / 255f : 1f;
            _faces[k].Modulate = new Color(m, m, m, m);
        }
        if (_ui.Find("flee_start") is { } button)
        {
            button.Enabled = state != 0;
            var key = state switch { 1 => "FLEE_START_PRESS_TO_ACCEPT_CHANGE", 2 => "FLEE_START_PRESS_TO_CHANGE", _ => "FLEE_START_NOT_YOUR_JOG_DIAL" };
            button.SetTooltip(_ui.Root.RelatedTexts.TryGetValue(key, out var t) ? UiResources.Instance.Text(t)?.Trim() : null);
        }
    }
}
