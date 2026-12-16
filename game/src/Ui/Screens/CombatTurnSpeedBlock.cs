using Godot;

namespace H5Reborn.Ui.Screens;

/// <summary>
/// The combat turn speed block of the duel windows (UI/MPDMWait / UI/MPDMCreate CombatTurnSpeedBlock: the bar
/// combatturnspeedscroll and the text combatturnspeed_text, "Dynamic battles: &lt;value=speed&gt;").
/// <para>The duel view's set-up (CDMScreenView 007447f0, as the create dialog's 0072f3d0) gives the bar SetRange(0, 100, 1)
/// and the speed count as special positions (00a33800: 4 — off, slow, normal, fast), index 0 (the create dialog: the
/// duel_turnspeed_default variable). The view's text update (vf 1 = 00743dd0) writes the bar's index into the text's
/// "speed" value as RPGRoot COMBAT_TURNSPEED_NONE / _SLOW / _NORMAL / _FAST (00a33810, out of range → NONE). The view's
/// settings read (00744090) takes min(index, count − 1), not below 0, as settings [5]; its settings write (00744470)
/// sets the bar's index from [5]. The view's enabling (vf 0 = 00743c70) enables the bar with the arena selector.</para>
/// </summary>
public sealed class CombatTurnSpeedBlock
{
    /// <summary>00a33800: the number of combat turn speeds.</summary>
    public const int Count = 4;
    const float RangeHigh = 100f;

    readonly UiScrollBar? _bar;
    readonly UiNode? _text;
    bool _quiet;

    /// <summary>The bar was moved by the player (the new speed).</summary>
    public event System.Action<int>? Changed;

    public int Speed { get; private set; }

    public CombatTurnSpeedBlock(UiScreen screen, int speed = 0)
    {
        _bar = screen.Find("combatturnspeedscroll") as UiScrollBar;
        _text = screen.Find("combatturnspeed_text");
        if (_text?.GetParent() is Control block) block.Visible = true;
        _bar?.Setup(Count, Clamp(speed), RangeHigh);
        if (_bar != null)
            _bar.PositionChanged += p =>
            {
                if (_quiet) return;
                Show(p);
                Changed?.Invoke(Speed);
            };
        Show(speed);
    }

    /// <summary>The bar takes input (the host's view; the hot-seat screens).</summary>
    public bool Enabled
    {
        set { if (_bar != null) _bar.Enabled = value; }
    }

    /// <summary>00744470 (the bar's index) + 00743dd0 (the text).</summary>
    public void Show(int speed)
    {
        Speed = Clamp(speed);
        if (_bar != null && _bar.Position != Speed)
        {
            _quiet = true;
            _bar.Setup(Count, Speed, RangeHigh);
            _quiet = false;
        }
        _text?.SetValue("speed", Name(Speed));
    }

    /// <summary>
    /// A network room's block: the host's pick goes to the room settings ("turn_speed"), which the start carries to the
    /// duel (<see cref="H5.Duel.DuelSession.TurnSpeedOf"/>); a client's bar only shows the host's (00744470).
    /// </summary>
    public void BindRoom(System.Func<bool> isHost)
    {
        Changed += speed =>
        {
            var room = Net.LobbyService.Instance.Room;
            if (room == null) return;
            if (!isHost() || room.InProgress) { ShowRoom(room, isHost()); return; }
            if (H5.Duel.DuelSession.TurnSpeedOf(room.Settings) == speed && room.Settings?["turn_speed"] != null) return;
            var settings = room.Settings?.DeepClone() as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
            settings["turn_speed"] = speed;
            Net.LobbyService.Instance.Send(new H5.Net.SetRoomSettings(settings));
        };
    }

    /// <summary>The room's speed; the bar is the host's to change (00743c70: enabled with the arena selector).</summary>
    public void ShowRoom(H5.Net.RoomState room, bool isHost)
    {
        Enabled = isHost && !room.InProgress;
        Show(H5.Duel.DuelSession.TurnSpeedOf(room.Settings));
    }

    /// <summary>00744090: min(index, count − 1), not below 0.</summary>
    public static int Clamp(int speed) => System.Math.Max(0, System.Math.Min(speed, Count - 1));

    /// <summary>00a33810: the speed's RPGRoot text.</summary>
    public static string Name(int speed) => H5Reborn.Adventure.AdvTexts.Rpg(speed switch
    {
        1 => "COMBAT_TURNSPEED_SLOW",
        2 => "COMBAT_TURNSPEED_NORMAL",
        3 => "COMBAT_TURNSPEED_FAST",
        _ => "COMBAT_TURNSPEED_NONE",
    });
}
