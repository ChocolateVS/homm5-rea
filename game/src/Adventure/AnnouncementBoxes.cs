using Godot;
using H5Reborn.Town;
using H5Reborn.Ui;

namespace H5Reborn.Adventure;

/// <summary>
/// The adventure screen's announcement boxes (NWorld::CAnnouncement, ctor 00c20bb0, posted by 009c8990 / 009c97a0 →
/// 00a7d560 to the recipient player; shown by the screen update 0059dc58 → 00667a50 → 00667920):
/// 006678c0 / 00667fd0 build the UIGameRoot window ID_ANNOUNCEMENT_BOX_WIDE for kind 7 (team messages), else
/// ID_ANNOUNCEMENT_BOX: "Icon" gets the announcement's texture (vf 0xa4), "Textbox" the text with its values
/// (00b29560 per value), the box the tooltip (vf 0x68); kinds other than 7 take the related texture warning_back
/// (kind 6) / info_back as background (info_back is the window's own background texture, so nothing changes for kind 5). The box is added to the screen (vf 0x8c(box, 1)) hidden; 00667ed0 keeps
/// remaining = total = ui_announcement_team_duration (6000 ms) for kind 7, else ui_announcement_duration (2000 ms)
/// (00667ce0 registers both, defaults DAT_00f38350 / DAT_00f3834c). The tick 00667680 shows it, subtracts the frame
/// time and, while the cursor is over the box (vf 0x5c), holds remaining at total − 500; 00667420 sets the alpha
/// (vf 0xfc) to min(500, total − remaining, remaining) × 0.002 (00e2cfcc); at 0 the box is hidden and removed.
/// </summary>
public sealed partial class AnnouncementBoxes : Control
{
    public const int TeamKind = 7;
    /// <summary>Kind 5: another player defeated (009954e0); 00667fd0 gives it the default info_back background.</summary>
    public const int DefeatKind = 5;
    /// <summary>
    /// An objective's state announcement: 00c5fec0 pushes 4 as 009c96b0's fifth argument (purge 0x20), which 00c20bb0
    /// stores at +0x2c, the kind announcement vf 0x1c (affeb0) returns. Not 7 or 6: the standard box, info_back, 2000 ms.
    /// </summary>
    public const int ObjectiveKind = 4;
    const int FadeMs = 500;

    sealed class Box
    {
        public required UiScreen Screen;
        public required UiNode Root;
        public float Remaining, Total;
    }

    readonly List<Box> _boxes = new();

    public AnnouncementBoxes()
    {
        Name = "Announcements";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>00667fd0 + 00667920: builds the box for <paramref name="kind"/> and starts its timer.</summary>
    public void Post(string text, string tooltip, Texture2D? icon, int kind)
    {
        string id = kind == TeamKind ? "ID_ANNOUNCEMENT_BOX_WIDE" : "ID_ANNOUNCEMENT_BOX";
        if (UiGameRoot.Window(id) is not { } path) return;
        var screen = new UiScreen(path);
        if (screen.Find("Textbox") is { } tb) tb.SetText(text);
        if (screen.Find("Icon") is { } ic) TownUi.SetPicture(ic, icon);
        var root = screen.Node(screen.Root);
        root.SetTooltip(tooltip);
        float total = kind == TeamKind ? 6000 : 2000;
        var b = new Box { Screen = screen, Root = root, Remaining = total, Total = total };
        screen.Modulate = new Color(1, 1, 1, 0);
        AddChild(screen);
        _boxes.Add(b);
    }

    public override void _Process(double delta)
    {
        for (int i = _boxes.Count - 1; i >= 0; i--)
        {
            var b = _boxes[i];
            b.Remaining -= (float)(delta * 1000.0);
            // 00667680: the cursor over the box keeps it at total − 500 (fully shown).
            if (b.Root.GetGlobalRect().HasPoint(GetGlobalMousePosition())) b.Remaining = b.Total - FadeMs;
            if (b.Remaining <= 0)
            {
                b.Screen.QueueFree();
                _boxes.RemoveAt(i);
                continue;
            }
            // 00667420: alpha = min(500, total − remaining, remaining) / 500.
            float t = FadeMs;
            if (b.Total - FadeMs < b.Remaining) t = b.Total - b.Remaining;
            if (b.Remaining < FadeMs) t = b.Remaining;
            b.Screen.Modulate = new Color(1, 1, 1, t * 0.002f);
        }
    }
}
