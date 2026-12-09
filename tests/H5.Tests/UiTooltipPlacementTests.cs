using H5.Core.Ui;
using Xunit;

namespace H5.Tests;

/// <summary>The tooltip manager's placement (H5_Game.exe 00885cb0).</summary>
public class UiTooltipPlacementTests
{
    static readonly UiTooltipPlacement.Anchor Button = UiTooltipPlacement.Anchor.OfRect(500, 700, 564, 764);   // a 64×64 button at the bottom

    [Fact]
    public void AnchorIsCentreAndHalfExtentsChopped()
    {
        Assert.Equal(new UiTooltipPlacement.Anchor(532, 732, 32, 32), Button);
        Assert.Equal(new UiTooltipPlacement.Anchor(10, 10, 2, 2), UiTooltipPlacement.Anchor.OfRect(8, 8, 13, 13));   // 10.5 / 2.5 chop
    }

    [Fact]
    public void FirstChoiceIsCentredAboveTheWindow()
    {
        // x = cx − w / 2, y = cy − half height − h: the tooltip's bottom on the window's top.
        Assert.Equal((432, 660), UiTooltipPlacement.Place(200, 40, Button, 530, 730, 1024, 768));
        // kept on screen in x only
        var left = UiTooltipPlacement.Anchor.OfRect(0, 700, 64, 764);
        Assert.Equal((0, 660), UiTooltipPlacement.Place(200, 40, left, 30, 730, 1024, 768));
        var right = UiTooltipPlacement.Anchor.OfRect(960, 700, 1024, 764);
        Assert.Equal((824, 660), UiTooltipPlacement.Place(200, 40, right, 990, 730, 1024, 768));
    }

    [Fact]
    public void NoRoomAboveGoesLeftThenRight()
    {
        // A window at the top: above would start at y < 0 → left of it, centred on it in y and kept on screen.
        var top = UiTooltipPlacement.Anchor.OfRect(500, 0, 564, 20);
        Assert.Equal((300, 0), UiTooltipPlacement.Place(200, 40, top, 530, 10, 1024, 768));
        // No room on the left either (x < 0) → right of it.
        var corner = UiTooltipPlacement.Anchor.OfRect(100, 0, 164, 20);
        Assert.Equal((164, 0), UiTooltipPlacement.Place(200, 40, corner, 130, 10, 1024, 768));
        // The left try is refused past x 1024 even on a wider virtual screen (0x400 in the exe).
        var wide = UiTooltipPlacement.Anchor.OfRect(1200, 0, 1264, 20);
        Assert.Equal((1264, 0), UiTooltipPlacement.Place(100, 40, wide, 1230, 10, 1365.3334f, 768));
        // … and the right try is then kept on the screen in x (chopped excess).
        var edge = UiTooltipPlacement.Anchor.OfRect(1300, 0, 1364, 20);
        Assert.Equal((1266, 0), UiTooltipPlacement.Place(100, 40, edge, 1330, 10, 1365.3334f, 768));
    }

    [Fact]
    public void CursorInsideTheTooltipRefusesATry()
    {
        // A tall window whose tooltip above it would be pushed … not possible above (the cursor is in the window, below);
        // with an extra height the tested rect reaches down from the bottom − extra: still above the window. A cursor on
        // the tooltip's bottom edge (the window's top edge) counts as inside → left.
        Assert.Equal((300, 712), UiTooltipPlacement.Place(200, 40, Button, 530, 700, 1024, 768));
    }

    [Fact]
    public void ProjectedBoxAnchorIsClampedAndShrunk()
    {
        // 006b9390: extent 100 × 60 on a 1024 × 768 screen → half width 0.75·100 − 100²/1024 = 65.2, half height
        // 0.75·60 − 60²/768 = 40.3 (chopped); centre = the middle of the clamped extent.
        var pts = new (float, float)[] { (400, 300), (500, 300), (450, 360), (420, 310) };
        Assert.Equal(new UiTooltipPlacement.Anchor(450, 330, 65, 40, 120), UiTooltipPlacement.Anchor.OfProjectedPoints(pts, 1024, 768, 120));
        // Points off the screen are moved to its edge first.
        var off = new (float, float)[] { (-50, 700), (30, 800) };
        Assert.Equal(new UiTooltipPlacement.Anchor(15, 734, 21, 44), UiTooltipPlacement.Anchor.OfProjectedPoints(off, 1024, 768));
        Assert.Null(UiTooltipPlacement.Anchor.OfProjectedPoints(System.Array.Empty<(float, float)>(), 1024, 768));
    }

    [Fact]
    public void WithoutAnAnchorTheBottomLeftCornerIsAtTheCursor()
    {
        Assert.Equal((300, 360), UiTooltipPlacement.Place(200, 40, null, 300.7f, 400.2f, 1024, 768));
        Assert.Equal((824, 0), UiTooltipPlacement.Place(200, 40, null, 1000, 10, 1024, 768));
    }
}
