using H5.Core.Data;
using Godot;
using H5.Core.Ui;

namespace H5Reborn.Ui;

/// <summary>
/// Godot Control for one original UI window (WindowSimple, WindowMSButton,
/// WindowTextView, ...). Draws the Background/Foreground drawables with the stock
/// semantics (unscaled clipped texture, stretched region, 9-slice tiling, frame
/// sequence), its markup text with bitmap fonts, and implements WindowMSButton
/// states: Normal / MouseOver / Pushed / Disabled visuals, multi-state toggles,
/// radio groups (ButtonGroupID) and command lists dispatched through the screen's bus.
/// </summary>
public partial class UiNode : Control
{
    public UiWindow Window { get; }
    public UiScreen? Screen { get; set; }

    /// <summary>Index into <see cref="UiWindow.ButtonStates"/> (logical state).</summary>
    public int State { get; private set; }

    bool _hover, _pressed;
    string? _textOverride;
    readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    BitmapTextLayout? _textLayout;
    string? _textLayoutKey;
    double _time;

    public bool IsButton => Window.Type == "WindowMSButton";

    public UiNode(UiWindow window)
    {
        Window = window;
        Name = string.IsNullOrEmpty(window.Name) ? window.Type : window.Name;
        Visible = window.Visible;
        TextureFilter = TextureFilterEnum.ParentNode;
        MouseFilter = IsButton ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
        if (window.ButtonStates.Count > 0)
            State = Math.Clamp(window.RawInstance.Int("State", 0), 0, window.ButtonStates.Count - 1);
        if (window.TooltipPath != null && UiResources.Instance.Text(window.TooltipPath) is { Length: > 0 } tip)
        {
            TooltipText = UiResources.StripMarkup(tip);
            _tooltipMarkup = tip.Trim();
            if (MouseFilter == MouseFilterEnum.Ignore) MouseFilter = MouseFilterEnum.Pass;
        }
        SetProcess(HasFrameSequence());
        // 00a4e9d0 (the window draw): background, text, the visible children in child-vector order, then the
        // foreground — over the children. Godot draws a Control's own _Draw below its children, so the foreground
        // goes on an internal child kept behind every other child (InternalMode.Back: not in GetChildren()).
        // CONVERT_TRANSPARENT_ADD drawables need their own canvas item (the additive blend material) but keep the
        // same slot: an additive background on an internal front child, followed by the text on another front child
        // (so the text stays over it); an additive foreground on an internal back child after the plain one.
        if (UsesAdditive(foreground: false))
        {
            _additiveLayer = new AdditiveLayer { Name = "_Additive", DrawCallback = DrawAdditiveBackground };
            AddChild(_additiveLayer, false, InternalMode.Front);
            _textLayer = new AdditiveLayer { Name = "_Text", DrawCallback = c => DrawText(c, CurrentVisual()), Material = null };
            AddChild(_textLayer, false, InternalMode.Front);
        }
        if (HasForeground())
        {
            _foregroundLayer = new AdditiveLayer { Name = "_Foreground", DrawCallback = DrawForeground, Material = null };
            AddChild(_foregroundLayer, false, InternalMode.Back);
            if (UsesAdditive(foreground: true))
            {
                _additiveFgLayer = new AdditiveLayer { Name = "_AdditiveFg", DrawCallback = DrawAdditiveForeground };
                AddChild(_additiveFgLayer, false, InternalMode.Back);
            }
        }
    }

    // The layer that draws the text over an additive background (null: the text is drawn by _Draw).
    readonly Control? _textLayer;
    // The layer that draws an additive foreground over the children.
    readonly Control? _additiveFgLayer;

    // The layer that draws the (non-additive) foreground over the children.
    readonly Control? _foregroundLayer;

    bool HasForeground() =>
        Window.Foreground != null || Window.ButtonStates.Any(bs => bs.Visuals.Values.Any(v => v.Foreground != null));

    void DrawForeground(CanvasItem layer)
    {
        var d = CurrentVisual()?.Foreground ?? Window.Foreground;
        if (d != null && (_additiveFgLayer == null || !UiResources.Instance.IsAdditive(d.TexturePath)))
            DrawDrawable(layer, d, new Rect2(Vector2.Zero, Size));
    }

    bool HasFrameSequence() =>
        Window.Background?.Kind == UiDrawableKind.FrameSequence || Window.Foreground?.Kind == UiDrawableKind.FrameSequence;

    public bool Enabled
    {
        get => Window.Enabled;
        set { Window.Enabled = value; QueueRedraw(); OnEnabledChanged(); }
    }

    protected virtual void OnEnabledChanged() { }

    /// <summary>Called by the screen after this node and its children were placed (layout done).</summary>
    public virtual void OnPlaced() { }

    /// <summary>Called by the screen once this node's children are built (before it enters the tree).</summary>
    public virtual void OnBuilt() { }

    /// <summary>Replaces the window's text markup (format prefix from the visual state is still applied).</summary>
    string? _tooltipMarkup;

    /// <summary>What the tooltip shows (its markup, else the plain text): a change rebuilds a shown tooltip.</summary>
    internal string TooltipKey => (_tooltipMarkup ?? TooltipText) + (_fullTooltipMarkup is { } f ? "\u0001" + f : "");

    /// <summary>The full tooltip (a converter's level 1: NUI::CClickingTooltipCreator 006b79b0 raises its level +0x10 once
    /// ToFullTooltipDelay has passed and the window is built again by 00ac0190 with it), or null for one level only.</summary>
    string? _fullTooltipMarkup;

    internal bool HasFullTooltip => _fullTooltipMarkup != null;

    /// <summary>Tooltips use the stock TextTooltip window and delay (StockTooltip), not Godot's plain panel.</summary>
    public override GodotObject? _MakeCustomTooltip(string forText)
    {
        StockTooltip.EnsureInit();
        // Godot's own tooltip popup is not used for UI windows: TooltipManager shows the tooltip as the exe's manager does
        // (008863a0) and asks for the window through BuildTooltip. The engine's request gets an empty control whose popup
        // is hidden at once.
        var none = new Control { Visible = false };
        none.TreeEntered += () => Callable.From(() => { if (IsInstanceValid(none) && none.IsInsideTree() && none.GetWindow() is { } w && w != none.GetTree().Root) w.Hide(); }).CallDeferred();
        return none;
    }

    /// <summary>The tooltip window of this UI window: its own (<see cref="TooltipFactory"/>) or the stock text tooltip.</summary>
    public Control BuildTooltip(bool full = false)
    {
        StockTooltip.EnsureInit();
        if (TooltipFactory?.Invoke() is { } custom) return custom;
        return StockTooltip.Build(full && _fullTooltipMarkup != null ? _fullTooltipMarkup : _tooltipMarkup ?? TooltipText, Screen?.UiScale ?? 1f);
    }

    /// <summary>A tooltip window of its own (e.g. the build screen's ToBuild gathering) instead of the stock text one;
    /// TooltipText must still be non-empty for the tooltip to appear.</summary>
    public Func<Control?>? TooltipFactory;

    public void SetText(string? markup) { _textOverride = markup; InvalidateText(); if (ResizesOnText) Screen?.QueueRelayout(); }

    /// <summary>Replaces the tooltip markup (code-chosen tooltips such as the retreat button's refusal reasons).</summary>
    public void SetTooltip(string? markup) => SetTooltip(markup, null);

    /// <summary>A tooltip with a short level (<paramref name="markup"/>) and a full one shown after ToFullTooltipDelay.</summary>
    public void SetTooltip(string? markup, string? fullMarkup)
    {
        _fullTooltipMarkup = markup == null ? null : fullMarkup?.Trim();
        _tooltipMarkup = markup?.Trim();
        TooltipText = markup == null ? "" : UiResources.StripMarkup(markup);
        if (markup != null && MouseFilter == MouseFilterEnum.Ignore) MouseFilter = MouseFilterEnum.Pass;
    }

    /// <summary>Sets a &lt;value=name&gt; placeholder used by this window's text.</summary>
    public void SetValue(string name, string value) { _values[name] = value; InvalidateText(); if (ResizesOnText) Screen?.QueueRelayout(); }

    public void SetState(int state, bool fireCommands = false)
    {
        if (Window.ButtonStates.Count == 0) return;
        State = Math.Clamp(state, 0, Window.ButtonStates.Count - 1);
        InvalidateText();
        Fire(Window.ButtonStates[State].OnVisualEnter);
        if (fireCommands) Fire(Window.ButtonStates[State].OnEnter);
    }

    void InvalidateText() { _textLayout = null; QueueRedraw(); }

    string SubState =>
        !Window.Enabled ? "Disabled" : _pressed && _hover ? "Pushed" : _hover ? "MouseOver" : "Normal";

    UiVisualState? CurrentVisual()
    {
        if (Window.ButtonStates.Count == 0) return null;
        var visuals = Window.ButtonStates[Math.Min(State, Window.ButtonStates.Count - 1)].Visuals;
        visuals.TryGetValue("Normal", out var normal);
        if (!visuals.TryGetValue(SubState, out var v) && SubState == "Pushed") visuals.TryGetValue("MouseOver", out v);
        if (v == null || v == normal) return normal;
        // Sub-states leave out whatever they don't change; inherit it from the state's Normal visual.
        return new UiVisualState
        {
            Background = v.Background ?? normal?.Background,
            Foreground = v.Foreground ?? normal?.Foreground,
            TextFormatPath = v.HasTextFormat ? v.TextFormatPath : normal?.TextFormatPath,
            HasTextFormat = v.HasTextFormat || normal?.HasTextFormat == true,
            TextPlacement = v.HasTextFormat ? v.TextPlacement : normal?.TextPlacement,
        };
    }

    public override void _Process(double delta)
    {
        _time += delta;
        QueueRedraw();
    }

    public override void _Draw()
    {
        var visual = CurrentVisual();
        var rect = new Rect2(Vector2.Zero, Size);
        // 00a4e9d0: background, then the text; the foreground is drawn after the children (_foregroundLayer).
        var bg = visual?.Background ?? Window.Background;
        if (bg != null && (_additiveLayer == null || !UiResources.Instance.IsAdditive(bg.TexturePath)))
            DrawDrawable(this, bg, rect);
        if (_textLayer == null) DrawText(this, visual);
        _additiveLayer?.QueueRedraw();
        _textLayer?.QueueRedraw();
        _foregroundLayer?.QueueRedraw();
        _additiveFgLayer?.QueueRedraw();
    }

    // An additive background is drawn by an internal front child with an additive blend material.
    readonly Control? _additiveLayer;

    bool UsesAdditive(bool foreground)
    {
        var all = new List<UiDrawable?> { foreground ? Window.Foreground : Window.Background };
        foreach (var bs in Window.ButtonStates)
            foreach (var v in bs.Visuals.Values) all.Add(foreground ? v.Foreground : v.Background);
        return all.Any(d => d != null && UiResources.Instance.IsAdditive(d.TexturePath));
    }

    void DrawAdditiveBackground(CanvasItem layer)
    {
        var d = CurrentVisual()?.Background ?? Window.Background;
        if (d != null && UiResources.Instance.IsAdditive(d.TexturePath)) DrawDrawable(layer, d, new Rect2(Vector2.Zero, Size));
    }

    void DrawAdditiveForeground(CanvasItem layer)
    {
        var d = CurrentVisual()?.Foreground ?? Window.Foreground;
        if (d != null && UiResources.Instance.IsAdditive(d.TexturePath)) DrawDrawable(layer, d, new Rect2(Vector2.Zero, Size));
    }

    void DrawDrawable(CanvasItem canvas, UiDrawable? d, Rect2 r)
    {
        if (d == null) return;
        var tex = UiResources.Instance.Texture(d.DdsPath);
        if (tex == null) return;
        var color = UiResources.ToColor(d.Color);
        int tw = d.TextureSize.X > 0 ? d.TextureSize.X : tex.GetWidth();
        int th = d.TextureSize.Y > 0 ? d.TextureSize.Y : tex.GetHeight();
        switch (d.Kind)
        {
            case UiDrawableKind.SimpleTexture:
            {
                // Unscaled, aligned inside the window and clipped to it.
                float x = d.TextureAlignX switch { UiAlign.HighEnd => r.End.X - tw, UiAlign.Center => (r.Size.X - tw) / 2, _ => 0 };
                float y = d.TextureAlignY switch { UiAlign.HighEnd => r.End.Y - th, UiAlign.Center => (r.Size.Y - th) / 2, _ => 0 };
                float cw = Math.Min(tw, r.End.X - x), ch = Math.Min(th, r.End.Y - y);
                if (cw > 0 && ch > 0)
                    canvas.DrawTextureRectRegion(tex, new Rect2(x, y, cw, ch), new Rect2(0, 0, cw, ch), color);
                break;
            }
            case UiDrawableKind.ScalingTexture:
            {
                int sw = d.ScaleSourceSize.X > 0 ? d.ScaleSourceSize.X : tw, sh = d.ScaleSourceSize.Y > 0 ? d.ScaleSourceSize.Y : th;
                canvas.DrawTextureRectRegion(tex, r, new Rect2(0, 0, sw, sh), color);
                break;
            }
            case UiDrawableKind.TiledTexture:
                DrawNineSlice(canvas, tex, d, r, color);
                break;
            case UiDrawableKind.FrameSequence:
            {
                int fw = d.FrameSize.X > 0 ? d.FrameSize.X : tw, fh = d.FrameSize.Y > 0 ? d.FrameSize.Y : th;
                int count = Math.Max(1, d.FrameCount > 0 ? d.FrameCount : d.FrameCountX * Math.Max(1, d.FrameCountY));
                int frame = d.FrameTimeMs > 0 ? (int)(_time * 1000 / d.FrameTimeMs) % count : 0;
                int cols = Math.Max(1, d.FrameCountX);
                var src = new Rect2(frame % cols * fw, frame / cols * fh, fw, fh);
                canvas.DrawTextureRectRegion(tex, r.Size.X > 0 ? r : new Rect2(0, 0, fw, fh), src, color);
                break;
            }
        }
    }

    static void DrawNineSlice(CanvasItem canvas, Texture2D tex, UiDrawable d, Rect2 r, Color color)
    {
        int Wd(string k) => d.Tiles.TryGetValue(k, out var t) ? t.Size.X : 0;
        int Ht(string k) => d.Tiles.TryGetValue(k, out var t) ? t.Size.Y : 0;
        float left = Math.Max(Wd("LT"), Wd("L")), right = Math.Max(Wd("RT"), Wd("R"));
        float top = Math.Max(Ht("LT"), Ht("T")), bottom = Math.Max(Ht("LB"), Ht("B"));
        float w = r.Size.X, h = r.Size.Y;
        var cells = new (string, Rect2)[]
        {
            ("F", new(left, top, w - left - right, h - top - bottom)),
            ("T", new(left, 0, w - left - right, top)),
            ("B", new(left, h - bottom, w - left - right, bottom)),
            ("L", new(0, top, left, h - top - bottom)),
            ("R", new(w - right, top, right, h - top - bottom)),
            ("LT", new(0, 0, left, top)),
            ("RT", new(w - right, 0, right, top)),
            ("LB", new(0, h - bottom, left, bottom)),
            ("RB", new(w - right, h - bottom, right, bottom)),
        };
        foreach (var (k, cell) in cells)
        {
            if (!d.Tiles.TryGetValue(k, out var part) || cell.Size.X <= 0 || cell.Size.Y <= 0) continue;
            var s = part.Source;
            if (s.W <= 0 || s.H <= 0) continue;
            // Edges and fill repeat the source region; corners are drawn once.
            for (float y = cell.Position.Y; y < cell.End.Y; y += s.H)
            for (float x = cell.Position.X; x < cell.End.X; x += s.W)
            {
                float cw = Math.Min(s.W, cell.End.X - x), ch = Math.Min(s.H, cell.End.Y - y);
                canvas.DrawTextureRectRegion(tex, new Rect2(x, y, cw, ch), new Rect2(s.X, s.Y, cw, ch), color);
            }
        }
    }

    /// <summary>The window's own text string from its layout (before any <see cref="SetText"/>), e.g. a caption view's "&lt;h1&gt;".</summary>
    public string OwnText => Window.Text?.Raw ?? "";

    /// <summary>The caption / text without markup (dev UI scripts read the screen with it).</summary>
    public string PlainText => UiResources.StripMarkup(CurrentMarkup(null));

    string CurrentMarkup(UiVisualState? visual)
    {
        var t = Window.Text;
        if (t == null && _textOverride == null) return "";
        string body = _textOverride ?? t?.Raw ?? "";
        // 00b91fb0: a button sub-state's TextFormat format string, when not empty, replaces the text string's format.
        string? stateFormat = visual?.HasTextFormat == true ? UiResources.Instance.Text(visual.TextFormatPath) : null;
        string format = !string.IsNullOrEmpty(stateFormat) ? stateFormat : t?.Format ?? "";
        return format + body;
    }

    /// <summary>00b91fb0: with a sub-state TextFormat its placement places the caption, else the text string's.</summary>
    static UiPlacement? TextPlacementOf(UiText? t, UiVisualState? visual) =>
        visual?.HasTextFormat == true ? visual.TextPlacement : t?.Placement;

    /// <summary>WindowTextView ResizeOnTextSet: the window takes its text's height (and width if ResizeWidthOnTextSet).</summary>
    public bool ResizesOnText => (bool?)Window.RawInstance?.Element("ResizeOnTextSet") == true;
    public bool ResizesWidthOnText => (bool?)Window.RawInstance?.Element("ResizeWidthOnTextSet") == true;

    /// <summary>The text is tokenized under ml_force_split_words = 1 (see UiMarkup.Tokenize): set by the screens that set the
    /// variable around their text (save info 007f7bb0 / 007f7540).</summary>
    public bool ForceSplitWords { get; set; }

    /// <summary>Size of the laid-out text when wrapped to <paramref name="width"/> (0 = no wrapping).</summary>
    public Vector2 MeasureText(float width)
    {
        var markup = CurrentMarkup(CurrentVisual());
        if (markup.Length == 0) return Vector2.Zero;
        if (width > 0) return BitmapTextLayout.Block(markup, _values, width, scale: Screen?.UiScale, forceSplitWords: ForceSplitWords).Size;
        var line = BitmapTextLayout.Block(markup, _values, 100000, wrap: false, scale: Screen?.UiScale, forceSplitWords: ForceSplitWords);
        return new Vector2(line.MaxLineWidth, line.Size.Y);
    }

    void DrawText(CanvasItem canvas, UiVisualState? visual)
    {
        var t = Window.Text;
        string markup = CurrentMarkup(visual);
        if (markup.Length == 0) return;
        var placement = TextPlacementOf(t, visual);
        var key = markup + "|" + Size + "|" + placement + "|" + string.Join(";", _values.Select(kv => kv.Key + "=" + kv.Value));
        if (_textLayout == null || _textLayoutKey != key)
        {
            // The exe wraps the text at the full window width and places the block by the text placement's
            // set alignments only (UiLayout.PlaceText, H5_Game.exe 00a4d7b0), in window-local space.
            _textLayout = BitmapTextLayout.Block(markup, _values, Size.X, scale: Screen?.UiScale, forceSplitWords: ForceSplitWords);
            var (tx, ty) = UiLayout.PlaceText(placement, new UiRect(0, 0, (int)Size.X, (int)Size.Y),
                (int)_textLayout.Size.X, (int)_textLayout.Size.Y);
            _textLayout.At(new Vector2(tx, ty));
            _textLayoutKey = key;
        }
        _textLayout.Draw(canvas);
    }

    // ---- Button behaviour ----

    public override void _Notification(int what)
    {
        switch ((long)what)
        {
            case NotificationMouseEnter when IsButton:
                _hover = true; QueueRedraw();
                if (Window.Enabled) UiAudio.Hover?.Invoke(this);
                break;
            case NotificationMouseExit when IsButton:
                _hover = false; QueueRedraw();
                LeavePushed();
                break;
            case NotificationResized:
                InvalidateText();
                break;
        }
    }

    public override void _GuiInput(InputEvent e)
    {
        if (!IsButton || !Window.Enabled || e is not InputEventMouseButton mb) return;
        if (mb.ButtonIndex == MouseButton.Left)
        {
            bool onPush = Window.TriggerMode == "BCST_ON_PUSH";
            if (mb.DoubleClick && Window.ButtonStates.Count > 0) { Fire(Window.ButtonStates[State].OnDoubleClick); AcceptEvent(); return; }
            if (mb.Pressed)
            {
                _pressed = true; QueueRedraw();
                EnterPushed();
                if (onPush) Activate();
            }
            else if (_pressed)
            {
                _pressed = false; QueueRedraw();
                LeavePushed();
                if (!onPush && _hover) Activate();
            }
            AcceptEvent();
        }
        else if (mb.ButtonIndex == MouseButton.Right && mb.Pressed && Window.ButtonStates.Count > 0)
        {
            Fire(Window.ButtonStates[State].OnRightClick);
            AcceptEvent();
        }
    }

    // Visual sub-state commands (OnEnterSubState of "Pushed", e.g. the ATB scroll buttons' UISRunReaction):
    // entering the pushed look runs them, leaving it (release or mouse exit) runs the reversable back reactions.
    bool _inPushed;

    void EnterPushed()
    {
        if (_inPushed || State >= Window.ButtonStates.Count || !Window.ButtonStates[State].Visuals.TryGetValue("Pushed", out var v)) return;
        _inPushed = true;
        Fire(v.OnEnter);
    }

    void LeavePushed()
    {
        if (!_inPushed) return;
        _inPushed = false;
        if (State < Window.ButtonStates.Count && Window.ButtonStates[State].Visuals.TryGetValue("Pushed", out var v)) Fire(v.OnLeave);
    }

    /// <summary>
    /// A click (H5_Game.exe 00b924d0 / 00b929f0, by trigger mode): with AutoChangeState the button first advances
    /// to its next state (00b92e00: (state + 1) mod count; in a radio group a selected button (state 1) stays
    /// put and the group's previous selection is reset silently, 00b910d0); then the commands of the state the
    /// button is in run (CommandsOnEnterState). Without AutoChangeState the state is left to code.
    /// </summary>
    public void Activate()
    {
        UiAudio.Click?.Invoke(this);
        if (Window.ButtonStates.Count > 0)
        {
            if (Window.AutoChangeState && Window.ButtonStates.Count > 1)
            {
                if (Window.ButtonGroupId == 0) SetState((State + 1) % Window.ButtonStates.Count);
                else if (State != 1)
                {
                    foreach (var sib in GetParent().GetChildren().OfType<UiNode>())
                        if (sib != this && sib.Window.ButtonGroupId == Window.ButtonGroupId) sib.SetState(0);
                    SetState((State + 1) % Window.ButtonStates.Count);
                }
            }
            Fire(Window.ButtonStates[State].OnEnter);
        }
        Clicked?.Invoke(this);
    }

    /// <summary>Raised after a click was processed (for code-driven buttons without commands).</summary>
    public event Action<UiNode>? Clicked;

    void Fire(List<UiCommand> commands)
    {
        foreach (var c in commands)
            (Screen?.Bus ?? UiMessageBus.Global).Dispatch(c, this);
    }
}

/// <summary>
/// Full-rect child drawn with additive blending, for textures exported as
/// CONVERT_TRANSPARENT_ADD (alpha 0, colour added to what is behind).
/// </summary>
public partial class AdditiveLayer : Control
{
    public Action<CanvasItem>? DrawCallback;

    public AdditiveLayer()
    {
        Material = UiResources.AdditiveMaterial;
        MouseFilter = MouseFilterEnum.Ignore;
        AnchorRight = 1;
        AnchorBottom = 1;
        TextureFilter = TextureFilterEnum.ParentNode;
    }

    public override void _Draw() => DrawCallback?.Invoke(this);
}
