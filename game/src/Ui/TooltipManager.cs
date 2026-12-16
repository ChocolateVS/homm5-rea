using Godot;
using H5.Core.Ui;

namespace H5Reborn.Ui;

/// <summary>
/// The exe's tooltip manager (H5_Game.exe 008863a0, state built by 00886170) for the UI windows, in place of Godot's
/// tooltip popup:
/// <list type="bullet">
/// <item>the mouse (00886750): a move longer than the context's MouseMaxOffsetToAppear (UI/Tooltips/Main: 0) zeroes the
/// appear timer and sets the "moved" flag;</item>
/// <item>nothing shown: while the cursor is on the screen the timer adds the frame time; past AppearDelay (300 ms) the
/// window under the cursor, or its nearest parent with a tooltip (008860e0), shows its tooltip and the timer restarts;</item>
/// <item>shown: no tooltip window under the cursor → hidden; another window, or the cursor outside the source, after a
/// move (the flag) → hidden (it comes back after the delay); another window's tooltip without the flag → shown at once
/// in its place; the same window → kept where it is, placed again only when its size or the anchor rect changed;</item>
/// <item>placement 008862f0 → 00885cb0 (<see cref="UiTooltipPlacement"/>): anchored to the source window's screen rect
/// (IWindow vf 0x7c → the text shower's 00891450), centred above it, else left, else right — not beside the cursor.</item>
/// </list>
/// Virtual pixels are the screen's divided by the source's UI scale; the exe's limits 768 / 1024 are the virtual height
/// and 4/3 of it. Not traced: the screen's vf 0x40 gate (taken as open), the window's vf 0x84 (taken as true), what a
/// mouse press does (ours hides the tooltip until the next move, as Godot's popup did).
/// </summary>
public partial class TooltipManager : CanvasLayer
{
    public static TooltipManager? Instance { get; private set; }

    /// <summary>STooltipContext AppearDelay (+0x58) and MouseMaxOffsetToAppear (+0x54), set by <see cref="StockTooltip.EnsureInit"/>.</summary>
    public static int AppearDelayMs = 300, MouseMaxOffsetToAppear;

    /// <summary>STooltipContext ToFullTooltipDelay (UI/Tooltips/Main: 2000), read by 006b7a90 (00b9af30 +0x5c) into the
    /// tooltip creator's +0x34: past it the creator's level becomes 1 and its window is built again (006b79b0).</summary>
    public static int ToFullDelayMs = 2000;

    Control? _tip;
    UiNode? _source;
    string _sourceKey = "";
    Vector2 _mouse = new(-1, -1);       // 00886170: (−1, −1) = no position yet
    double _timerMs, _shownMs;
    bool _shownFull;
    bool _moved, _blocked;
    Vector2I _placedSize;
    UiTooltipPlacement.Anchor _placedAnchor;

    public static void Ensure(Node anyInTree)
    {
        if (Instance != null && IsInstanceValid(Instance)) return;
        Instance = new TooltipManager { Name = "TooltipManager", Layer = 110 };
        anyInTree.GetTree().Root.CallDeferred(Node.MethodName.AddChild, Instance);
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        // 008860e0 hit-tests the window under the cursor on every pass, so a window that opens (or goes) under a still
        // cursor takes over at once. Godot's hovered control is only worked out again on a mouse event: after a UI node
        // is added or removed, the next pass asks the viewport to redo it first (the creature info screen opened from the
        // hero screen's jog dial kept the hidden dial button's tooltip).
        GetTree().NodeAdded += OnTreeChanged;
        GetTree().NodeRemoved += OnTreeChanged;
    }

    public override void _ExitTree()
    {
        GetTree().NodeAdded -= OnTreeChanged;
        GetTree().NodeRemoved -= OnTreeChanged;
    }

    bool _rehover;

    void OnTreeChanged(Node n)
    {
        if (n is Control && n != this && !IsAncestorOf(n)) _rehover = true;
    }

    public override void _Input(InputEvent ev)
    {
        switch (ev)
        {
            case InputEventMouseMotion mm:
                // 00886750
                if (_mouse.X >= 0 && (mm.Position - _mouse).Length() > MouseMaxOffsetToAppear) { _timerMs = 0; _moved = true; }
                _mouse = mm.Position;
                _blocked = false;
                break;
            case InputEventMouseButton { Pressed: true }:
                HideTip();
                _blocked = true;
                break;
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMMouseExit) { _mouse = new Vector2(-1, -1); HideTip(); }
    }

    public override void _Process(double delta)
    {
        if (_rehover && _mouse.X >= 0) { _rehover = false; GetViewport().UpdateMouseCursorState(); }
        if (_tip != null && !IsInstanceValid(_tip)) { _tip = null; _source = null; }
        if (_tip != null)
        {
            var w = FindSource();
            if (w == null) { HideTip(); _moved = false; return; }
            bool onSource = w == _source && IsInstanceValid(_source) && _source!.GetGlobalRect().HasPoint(_mouse);
            if (!onSource && _moved) { HideTip(); _moved = false; return; }
            if (w != _source || w.TooltipKey != _sourceKey) Show(w);
            else if (!_shownFull && w.HasFullTooltip && (_shownMs += delta * 1000.0) > ToFullDelayMs) Show(w, full: true);
            else if (IsInstanceValid(_tip) && (TipSize(_tip!, Scale(w)) != _placedSize || AnchorOf(w) != _placedAnchor)) Place();
        }
        else if (!_blocked && _mouse.X >= 0)
        {
            _timerMs += delta * 1000.0;
            if (_timerMs > Math.Max(AppearDelayMs, 0))
            {
                if (FindSource() is { } w) Show(w);
                _timerMs = 0;
            }
        }
        _moved = false;
    }

    /// <summary>008860e0: the window under the cursor, else its nearest parent, that has a tooltip.</summary>
    UiNode? FindSource()
    {
        if (_mouse.X < 0) return null;
        for (Node? n = GetViewport().GuiGetHoveredControl(); n != null; n = n.GetParent())
            if (n is UiNode u && u.TooltipText.Length > 0 && u.IsVisibleInTree()) return u;
        return null;
    }

    static float Scale(UiNode w) => w.Screen?.UiScale is > 0 and var s ? s : 1f;

    static Vector2I TipSize(Control tip, float s)
    {
        var px = tip.GetCombinedMinimumSize();
        return new Vector2I((int)(px.X / s), (int)(px.Y / s));
    }

    static UiTooltipPlacement.Anchor AnchorOf(UiNode w)
    {
        float s = Scale(w);
        var r = w.GetGlobalRect();
        return UiTooltipPlacement.Anchor.OfRect(r.Position.X / s, r.Position.Y / s, r.End.X / s, r.End.Y / s);
    }

    void Show(UiNode w, bool full = false)
    {
        HideTip();
        var tip = w.BuildTooltip(full);
        _shownFull = full;
        _shownMs = 0;
        _source = w;
        _sourceKey = w.TooltipKey;
        _tip = tip;
        tip.MouseFilter = Control.MouseFilterEnum.Ignore;
        tip.Modulate = new Color(1, 1, 1, 0);   // placed once its content is laid out (next idle), then shown
        AddChild(tip);
        Callable.From(() => { if (_tip == tip && IsInstanceValid(tip)) { Place(); tip.Modulate = Colors.White; } }).CallDeferred();
    }

    void Place()
    {
        if (_tip == null || _source == null || !IsInstanceValid(_source)) return;
        float s = Scale(_source);
        var screen = GetViewport().GetVisibleRect().Size / s;
        _placedSize = TipSize(_tip, s);
        _placedAnchor = AnchorOf(_source);
        var (x, y) = UiTooltipPlacement.Place(_placedSize.X, _placedSize.Y, _placedAnchor, _mouse.X / s, _mouse.Y / s, screen.X, screen.Y,
            (int)screen.Y, (int)(screen.Y * 4 / 3));
        _tip.Size = _tip.GetCombinedMinimumSize();
        _tip.Position = new Vector2((int)(x * s), (int)(y * s));
    }

    /// <summary>
    /// Where a clicking tooltip creator's window goes (NUI::CClickingTooltipCreator 006b7a90, factory 006b7c80(record,
    /// window, prototype)): the right button's forced show (008867d0) runs the same manager pass as a hover, so the window
    /// is placed by 008862f0 → 00885cb0 with the creator's anchor (vtable 00e34b30 slot 3 = 006b7630, shared with the
    /// hover window shower): once its tooltip window is built, the screen rect of the window it was attached to (+0x14,
    /// the factory's second argument: centre and half extents, extra 0) — above that window, else left of it, else
    /// right; not beside the cursor. Returns the top-left corner in screen pixels for a tooltip of
    /// <paramref name="tipSize"/> screen pixels; <paramref name="mouse"/> is the cursor in screen pixels.
    /// </summary>
    public static Vector2 PlaceByWindow(Control window, Vector2 tipSize, Vector2 mouse, float uiScale)
    {
        float s = uiScale > 0 ? uiScale : 1f;
        var screen = window.GetViewport().GetVisibleRect().Size / s;
        var r = window.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, window.Size);
        var anchor = UiTooltipPlacement.Anchor.OfRect(r.Position.X / s, r.Position.Y / s, r.End.X / s, r.End.Y / s);
        var (x, y) = UiTooltipPlacement.Place((int)(tipSize.X / s), (int)(tipSize.Y / s), anchor, mouse.X / s, mouse.Y / s, screen.X, screen.Y,
            (int)screen.Y, (int)(screen.Y * 4 / 3));
        return new Vector2((int)(x * s), (int)(y * s));
    }

    /// <summary>008861b0: the tooltip window leaves the screen, the timer restarts.</summary>
    void HideTip()
    {
        if (_tip != null && IsInstanceValid(_tip)) _tip.QueueFree();
        _tip = null;
        _source = null;
        _timerMs = 0;
    }
}
