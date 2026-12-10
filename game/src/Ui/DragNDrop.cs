using System;
using Godot;

namespace H5Reborn.Ui;

/// <summary>
/// The exe's generic dragger (NUI::CDragNDropHelper, vtable 00e47794, one per screen at +0x150) and its three states
/// (CDNDStateReady 00e476f4, CDNDStatePrepare 00e47728, CDNDStateDrag 00e4775c). The screen's observers hand it the
/// raw mouse messages while no child box is open (006698a0 down, 006698e0 up, 00669920 move, 00669960 double click):
/// <list type="bullet">
/// <item>Ready, button down (00813f60 → 00812a90): the slot window under the cursor, when the client accepts it
/// (IDragNDropClient vf 8), becomes the source → Prepare.</item>
/// <item>Prepare, mouse move (008139d0) — or button up (008135c0 jumps to the same slot): the drag begins at once,
/// there is no distance threshold (008128d0: client vf 0 with the drag window; the default visual hides the source's
/// picture) → Drag. A click therefore picks the item up and the next button release drops it.</item>
/// <item>Drag, mouse move (00813780): the drag window follows (008126e0: its position = the mouse point in its
/// parent, i.e. its top-left corner sits at the cursor's hot spot); button up (00813a20 → 00812980): client vf 4 with
/// the window under the cursor, and vf 0x10 (restore) when there is none or it refuses → Ready; a double click
/// (00813f90) acts on the window and drops there.</item>
/// </list>
/// Not ported: the hover callback is limited to one per 100 ms (008127f0, GetTickCount) — the common slot visual's
/// hover (vf 0x24 = 00812280) does nothing; the cursor is hidden for the drag only when the cursor manager's flag
/// 00fe6d78 is set (00836600), whose writer is not traced — ours stays visible.
/// </summary>
public sealed class DragNDrop<T> where T : class
{
    enum Phase { Ready, Prepare, Drag }

    readonly Control _host;
    readonly Func<T, bool> _accept;
    readonly Func<T, Control?> _begin;
    readonly Action<T, Vector2> _drop;
    readonly Action<T> _end;
    Phase _phase;
    DragTracker? _tracker;
    Control? _window;

    /// <summary>The slot being dragged (Prepare or Drag).</summary>
    public T? Source { get; private set; }
    /// <summary>The drag has begun: the source shows empty and the drag window follows the cursor.</summary>
    public bool Dragging => _phase == Phase.Drag;

    /// <param name="host">A node of the screen: the mouse is followed while it is in the tree.</param>
    /// <param name="accept">Client vf 8: may this slot be dragged.</param>
    /// <param name="begin">Client vf 0: fills and returns the drag window (shown and moved by the dragger).</param>
    /// <param name="drop">Client vf 4 / vf 0x10: the button went up at this point (no slot there: restore).</param>
    /// <param name="end">The drag is over (dropped or cancelled): redraw the slots.</param>
    public DragNDrop(Control host, Func<T, bool> accept, Func<T, Control?> begin, Action<T, Vector2> drop, Action<T> end)
    {
        _host = host;
        _accept = accept;
        _begin = begin;
        _drop = drop;
        _end = end;
    }

    /// <summary>The left button went down on a slot (not the second press of a double click).</summary>
    public void Press(T slot)
    {
        if (_phase != Phase.Ready || !_accept(slot)) return;
        Source = slot;
        _phase = Phase.Prepare;
        _tracker = new DragTracker { OnInput = OnInput, Gone = Cancel };
        _host.AddChild(_tracker);
    }

    /// <summary>Ends a drag without a drop (the client's restore).</summary>
    public void Cancel()
    {
        if (_phase == Phase.Ready) return;
        Finish(null);
    }

    void Begin(Vector2 at)
    {
        _phase = Phase.Drag;
        _window = _begin(Source!);
        if (_window != null)
        {
            IgnoreMouse(_window);
            _window.ZIndex = 100;
            _window.Visible = true;
            _window.GlobalPosition = at;
        }
    }

    /// <summary>The screen's drag window by name (006ca4e0: "InvDragIcon", "dndicon"): the one nearest to the slot
    /// (a screen with several pages carries one per page; the pages not shown are hidden with theirs).</summary>
    public static Control? FindWindow(Control slot, string name)
    {
        for (Node? n = slot.GetParent(); n is UiNode; n = n.GetParent())
            if (n.FindChild(name, true, false) is Control c) return c;
        return null;
    }

    static void IgnoreMouse(Control c)
    {
        c.MouseFilter = Control.MouseFilterEnum.Ignore;
        foreach (var n in c.GetChildren())
            if (n is Control cc) IgnoreMouse(cc);
    }

    void Finish(Vector2? dropAt)
    {
        var src = Source!;
        bool dragged = _phase == Phase.Drag;
        _phase = Phase.Ready;
        Source = null;
        if (_window != null && GodotObject.IsInstanceValid(_window)) _window.Visible = false;
        _window = null;
        var tracker = _tracker;
        _tracker = null;
        if (tracker != null && GodotObject.IsInstanceValid(tracker)) { tracker.OnInput = null; tracker.Gone = null; tracker.QueueFree(); }
        if (dragged && dropAt is { } p) _drop(src, p);
        _end(src);
    }

    void OnInput(InputEvent e)
    {
        if (e is InputEventMouseMotion mm)
        {
            if (_phase == Phase.Prepare) Begin(mm.GlobalPosition);
            else if (_phase == Phase.Drag && _window != null && GodotObject.IsInstanceValid(_window)) _window.GlobalPosition = mm.GlobalPosition;
        }
        else if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } mb)
        {
            if (_phase == Phase.Prepare) Begin(mb.GlobalPosition);
            else if (_phase == Phase.Drag) Finish(mb.GlobalPosition);
        }
    }
}
