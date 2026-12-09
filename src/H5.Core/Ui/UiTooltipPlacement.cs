namespace H5.Core.Ui;

/// <summary>
/// Where the exe's tooltip manager puts a tooltip window (H5_Game.exe 00885cb0, called by 008862f0 when the manager
/// 008863a0 shows a window's tooltip or its rect / anchor changed). All values are virtual screen pixels; the window
/// rect is integer (IWindow vf 0x4c / 0x54), float → int conversions chop.
/// The anchor is the hovered window's tooltip rect (IWindow vf 0x7c → the shower's slot 3: 00891450 for a text tooltip,
/// 006b7630 for a window tooltip): {centre x, centre y, half width, half height, extra} — the stored rect when one was
/// given with the text, else the window's own screen rect (vf 0xd4 = 00a4dff0: position, position + size) as
/// ((l + r)·0.5, (t + b)·0.5, (r − l)·0.5, (b − t)·0.5, 0) (0.5 = 00e0ab70). No anchor (centre = INT_MIN) only when the
/// shower has neither.
/// </summary>
public static class UiTooltipPlacement
{
    /// <summary>The exe's fixed limits: the first try needs bottom &lt; 768 (0x300, the virtual height), the second
    /// right &lt; 1024 (0x400, the 4:3 virtual width — also on a wider screen).</summary>
    public const int VirtualHeight = 768, VirtualWidth = 1024;

    public readonly record struct Anchor(int CenterX, int CenterY, int HalfWidth, int HalfHeight, int Extra = 0)
    {
        /// <summary>The anchor of a window rect (00891450 / 006b7630: each term × 0.5, chopped).</summary>
        public static Anchor OfRect(float left, float top, float right, float bottom) =>
            new((int)((right + left) * 0.5f), (int)((bottom + top) * 0.5f), (int)((right - left) * 0.5f), (int)((bottom - top) * 0.5f));

        /// <summary>
        /// The anchor of a 3D box's projected corners (006b9390, used by the combat screen's hover source 00546f40 for a
        /// unit: 006b9610 gives it the 8 corners of the box centred on the world point of the unit's cell — combat vf 0x6c
        /// = 00af14e0, the cell's centre on the ground — with half extents (1, 1, 1), i.e. one cell wide and tall, each
        /// projected to the virtual screen by 006b9200). Every point is first clamped to the screen (min with the size
        /// 00465610, then max with 0 00465640); with w / h the extent of the clamped points: centre = (max + min) · 0.5,
        /// half width = 0.75 · w − (w / screen width) · w, half height = 0.75 · h − (h / screen height) · h (0.75 =
        /// 00e34c5c), all chopped. No points → no anchor (centre INT_MIN in the exe).
        /// </summary>
        public static Anchor? OfProjectedPoints(IReadOnlyList<(float X, float Y)> points, float screenWidth, float screenHeight, int extra = 0)
        {
            if (points.Count == 0) return null;
            float minX = 0, maxX = 0, minY = 0, maxY = 0;
            for (int i = 0; i < points.Count; i++)
            {
                float x = MathF.Max(0, MathF.Min(points[i].X, screenWidth)), y = MathF.Max(0, MathF.Min(points[i].Y, screenHeight));
                if (i == 0 || y < minY) minY = y;
                if (i == 0 || maxY < y) maxY = y;
                if (i == 0 || x < minX) minX = x;
                if (i == 0 || maxX < x) maxX = x;
            }
            float w = maxX - minX, h = maxY - minY;
            return new Anchor((int)((maxX + minX) * 0.5f), (int)((maxY + minY) * 0.5f),
                (int)(w * 0.75f - w / screenWidth * w), (int)(0.75f * h - h / screenHeight * h), extra);
        }
    }

    /// <summary>
    /// The tooltip's top-left corner for a window of <paramref name="width"/> × <paramref name="height"/>.
    /// Without an anchor: left = the cursor's x, bottom = the cursor's y, then kept on the screen in x and y (00885bb0 /
    /// 00885c20: a negative edge moves to 0, then an edge past the screen size 00b29070 moves back by the chopped excess).
    /// With an anchor, three tries: (1) centred above it — x = cx − width / 2, y = cy − half height − height, x kept on
    /// screen; taken when its top ≥ 0, its bottom &lt; <paramref name="limitBottom"/> and the cursor is not inside it
    /// (008367a0, edges included; with an extra the tested top is bottom − extra); (2) left of it — x = cx − half width −
    /// width, y = cy − height / 2 kept on screen in y; taken when x ≥ 0, right &lt; <paramref name="limitRight"/> and the
    /// cursor is not inside (tested rect grown by extra / 2 up and down, kept on screen in y); (3) right of it — x = cx +
    /// half width, same y, kept on screen in y then x.
    /// </summary>
    public static (int X, int Y) Place(int width, int height, Anchor? anchor, float mouseX, float mouseY, float screenWidth, float screenHeight,
        int limitBottom = VirtualHeight, int limitRight = VirtualWidth)
    {
        int x1, y1, x2, y2;
        void MoveTo(int x, int y) { x1 = x; y1 = y; x2 = x + width; y2 = y + height; }
        void KeepX(ref int a, ref int b)
        {
            if (a < 0) { b -= a; a = 0; }
            if (b > screenWidth) { int d = (int)(screenWidth - b); a += d; b += d; }
        }
        void KeepY(ref int a, ref int b)
        {
            if (a < 0) { b -= a; a = 0; }
            if (b > screenHeight) { int d = (int)(screenHeight - b); a += d; b += d; }
        }
        bool CursorIn(int l, int t, int r, int b) => l <= mouseX && mouseX <= r && t <= mouseY && mouseY <= b;

        if (anchor is not { } a0)
        {
            MoveTo((int)mouseX, (int)(mouseY - height));
            KeepX(ref x1, ref x2);
            KeepY(ref y1, ref y2);
            return (x1, y1);
        }
        // (1) above the anchor.
        MoveTo(a0.CenterX - width / 2, a0.CenterY - height - a0.HalfHeight);
        KeepX(ref x1, ref x2);
        int testTop = a0.Extra != 0 ? y2 - a0.Extra : y1;
        if (testTop >= 0 && y2 < limitBottom && !CursorIn(x1, testTop, x2, y2)) return (x1, y1);
        // (2) left of it.
        MoveTo(a0.CenterX - a0.HalfWidth - width, a0.CenterY - height / 2);
        int tTop = y1 - a0.Extra / 2, tBottom = a0.Extra / 2 + y2;
        KeepY(ref y1, ref y2);
        KeepY(ref tTop, ref tBottom);
        if (x1 >= 0 && x2 < limitRight && !CursorIn(x1, tTop, x2, tBottom)) return (x1, y1);
        // (3) right of it.
        MoveTo(a0.CenterX + a0.HalfWidth, a0.CenterY - height / 2);
        KeepY(ref y1, ref y2);
        KeepX(ref x1, ref x2);
        return (x1, y1);
    }
}
