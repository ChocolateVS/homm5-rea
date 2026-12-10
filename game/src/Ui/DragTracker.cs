using System;
using Godot;

namespace H5Reborn.Ui;

/// <summary>Hands the raw mouse events to a <see cref="DragNDrop{T}"/> while a drag is prepared or under way
/// (the exe's screen observers see them before the windows and do not consume them).</summary>
public sealed partial class DragTracker : Node
{
    public Action<InputEvent>? OnInput;
    /// <summary>The screen went away under the drag.</summary>
    public Action? Gone;
    public override void _Input(InputEvent e) => OnInput?.Invoke(e);
    public override void _ExitTree() => Gone?.Invoke();
}
