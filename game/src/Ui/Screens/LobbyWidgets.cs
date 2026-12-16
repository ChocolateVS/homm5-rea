using Godot;
using H5.Core.Ui;

namespace H5Reborn.Ui.Screens;

/// <summary>Chat/status log drawn in an original MPCommonChatLog area, newest line at the bottom.</summary>
public partial class ChatLogView : Control
{
    readonly List<string> _lines = new();
    readonly BitmapText _text = new() { VerticalAlign = UiAlign.HighEnd, AnchorRight = 1, AnchorBottom = 1 };

    public ChatLogView()
    {
        AnchorRight = 1;
        AnchorBottom = 1;
        ClipContents = true;
        MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_text);
    }

    public void Add(string markupLine)
    {
        _lines.Add(markupLine);
        if (_lines.Count > 200) _lines.RemoveAt(0);
        _text.Markup = string.Join("<br>", _lines);
    }

    public void AddChat(string from, string text) => Add($"<body_bright>{Escape(from)}: <body>{Escape(text)}");
    public void AddSystem(string text) => Add($"<body><color=FFC8A050>{Escape(text)}");

    public static string Escape(string s) => s.Replace('<', '‹').Replace('>', '›');
}

/// <summary>
/// Rows of a WindowListCtrl drawn with the original fonts and text formats. Column
/// geometry is given in coordinates local to the host window; rows are clickable
/// (double click activates).
/// </summary>
public partial class ListRowsView : Control
{
    public readonly record struct Column(float X, float Width, string HeaderMarkup);

    readonly Column[] _columns;
    readonly float _headerY, _headerH, _rowsY, _rowH;
    List<string[]> _rows = new();
    int _selected = -1;
    // The first row shown: the rows that do not fit scroll (mouse wheel, or the window's own scroll bar when given one).
    int _top;
    UiScrollBar? _bar;

    public event Action<int>? RowSelected;
    public event Action<int>? RowActivated;
    /// <summary>A header cell clicked: its column index (the header buttons trigger on release, BCST_ON_RELEASE).</summary>
    public event Action<int>? HeaderClicked;
    int _headerPressed = -1, _headerHover = -1;
    // The header buttons' look (WindowListHeader, see SetHeaderLook): each button's rectangle (local), its MouseOver /
    // Pushed foreground (ColumnHeaderHighlight_i), and the sort icon of the sorted button (00cb9c00).
    Rect2[]? _headerButtons;
    UiDrawable?[]? _headerHighlights;
    (UiDrawable? Look, UiWindow Window)? _iconDescending, _iconAscending;
    int _sortedButton = -1;
    bool _sortedDescending;
    readonly AdditiveLayer _additive = new();
    public int Selected => _selected;
    public int RowCount => _rows.Count;
    public IReadOnlyList<string> RowCells(int row) => _rows[row];
    /// <summary>Local position of a row's first cell (where a click selects it).</summary>
    public Vector2 RowCenter(int row) => new(_columns[0].X + Math.Min(_columns[0].Width, 40) / 2, _rowsY + (row - _top) * _rowH + _rowH / 2);
    /// <summary>Rows that fit in the view.</summary>
    public int VisibleRows => Math.Max(1, (int)((Size.Y - _rowsY) / _rowH));
    int MaxTop => Math.Max(0, _rows.Count - VisibleRows);
    public bool RowShown(int row) => row >= _top && row < _top + VisibleRows;

    /// <summary>Scrolls so that <paramref name="row"/> is shown.</summary>
    public void ScrollTo(int row)
    {
        if (row < _top) SetTop(row);
        else if (row >= _top + VisibleRows) SetTop(row - VisibleRows + 1);
    }

    void SetTop(int top)
    {
        _top = Math.Clamp(top, 0, MaxTop);
        UpdateBar();
        QueueRedraw();
    }

    /// <summary>
    /// The list window's scroll bar, driven as the exe's lists drive theirs (00742230 for the presets grid: range 0..100,
    /// page 10, one special position per top row; the bar's index is the top row).
    /// </summary>
    public UiScrollBar? Bar
    {
        get => _bar;
        set
        {
            _bar = value;
            if (_bar == null) return;
            _bar.PositionChanged += i => { _top = Math.Clamp(i, 0, MaxTop); QueueRedraw(); };
            UpdateBar();
        }
    }

    void UpdateBar()
    {
        if (_bar == null) return;
        int n = MaxTop + 1;
        _bar.SetRange(0, 100, 10);
        _bar.Model.SetSpecialPositions(n);
        if (n > 1) _bar.Model.SetIndex(_top);
        _bar.SetValue(_bar.Model.Pos);
        _bar.Enabled = n > 1;
    }

    /// <summary>The first scroll bar inside a list window (its own bar, e.g. UI/MPCreate "maps").</summary>
    public static UiScrollBar? FindBar(Node? window)
    {
        if (window == null) return null;
        foreach (var c in window.GetChildren())
        {
            if (c is UiScrollBar b) return b;
            if (FindBar(c) is { } d) return d;
        }
        return null;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized) SetTop(_top);
        if (what == NotificationMouseExit && _headerHover >= 0) { _headerHover = -1; QueueRedraw(); _additive.QueueRedraw(); }
    }

    public ListRowsView(Column[] columns, float headerY, float headerH, float rowsY, float rowH)
    {
        _columns = columns;
        _headerY = headerY; _headerH = headerH; _rowsY = rowsY; _rowH = rowH;
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
        TextureFilter = TextureFilterEnum.ParentNode;
        // CONVERT_TRANSPARENT_ADD textures (the header highlights) are added to what is under them.
        _additive.DrawCallback = _ => DrawHeaderDecor(additive: true);
        AddChild(_additive);
    }

    /// <summary>
    /// The header as the data draws it (a WindowListHeader's SubHeaderSamples buttons and its SortIconDown / SortIconUp):
    /// <paramref name="buttons"/> are the ColumnHeader_i windows (their placement gives each button's x and size, the
    /// header row's y is this view's), whose MouseOver / Pushed foreground is drawn while the mouse is on / presses the
    /// button; the sort icons go on the sorted button (00cb9c00, see <see cref="SetSortMark"/>).
    /// </summary>
    public void SetHeaderLook(IReadOnlyList<UiWindow?> buttons, UiWindow? sortIconDown, UiWindow? sortIconUp)
    {
        _headerButtons = new Rect2[buttons.Count];
        _headerHighlights = new UiDrawable?[buttons.Count];
        for (int i = 0; i < buttons.Count; i++)
        {
            var b = buttons[i];
            var pos = b?.Placement.Position.Value ?? new Int2((int)_columns[i].X, 0);
            var size = b?.Placement.Size.Value ?? new Int2((int)_columns[i].Width, (int)_headerH);
            _headerButtons[i] = new Rect2(pos.X, _headerY, size.X, size.Y);
            var visual = b?.ButtonStates.FirstOrDefault()?.Visuals;
            _headerHighlights[i] = visual != null && visual.TryGetValue("MouseOver", out var mo) ? mo.Foreground : null;
        }
        _iconDescending = IconOf(sortIconDown);
        _iconAscending = IconOf(sortIconUp);
        QueueRedraw();
        _additive.QueueRedraw();
    }

    /// <summary>
    /// 006fc330: each header button's tooltip is the list control's related text "&lt;column&gt;_Tooltip" (vf 0x68). Our header
    /// is drawn, so each button gets an empty window of its rectangle that carries the tooltip for the TooltipManager
    /// (anchored to that rectangle, as the exe's button); mouse events pass on to this list.
    /// </summary>
    public void SetHeaderTooltips(IReadOnlyList<string?> tips, UiScreen? screen)
    {
        if (_headerButtons == null) return;
        for (int i = 0; i < _headerButtons.Length && i < tips.Count; i++)
        {
            if (string.IsNullOrEmpty(tips[i])) continue;
            var r = _headerButtons[i];
            var node = new UiNode(new UiWindow { Type = "WindowSimple", Name = $"HeaderTip{i}" })
            {
                Screen = screen, Position = r.Position, Size = r.Size, MouseFilter = MouseFilterEnum.Pass,
            };
            node.SetTooltip(tips[i]);
            AddChild(node);
        }
    }

    /// <summary>A sort icon window: the Normal background of the button state its instance's State field selects.</summary>
    static (UiDrawable?, UiWindow)? IconOf(UiWindow? w)
    {
        if (w == null) return null;
        int state = w.RawInstance?.Element("State") is { } se ? H5.Core.Numerics.X87.ParseInt(se.Value) : 0;
        var st = state >= 0 && state < w.ButtonStates.Count ? w.ButtonStates[state] : w.ButtonStates.FirstOrDefault();
        return (st != null && st.Visuals.TryGetValue("Normal", out var v) ? v.Background ?? v.Foreground : null, w);
    }

    /// <summary>
    /// 00cb9c00: both icons hidden, then on the sorted button (header +0x118, −1 none) the icon of its sorter's direction
    /// (vf 0x28): set (high to low) → header +0x124, clear → +0x128, attached to the button at the icon's own placement.
    /// </summary>
    public void SetSortMark(int button, bool descending)
    {
        _sortedButton = button;
        _sortedDescending = descending;
        QueueRedraw();
        _additive.QueueRedraw();
    }

    void DrawHeaderDecor(bool additive)
    {
        if (_headerButtons == null) return;
        var canvas = additive ? _additive : (CanvasItem)this;
        int lit = _headerPressed >= 0 ? _headerPressed : _headerHover;
        if (lit >= 0 && lit < _headerButtons.Length) DrawSimple(canvas, _headerHighlights![lit], _headerButtons[lit], additive);
        if (_sortedButton >= 0 && _sortedButton < _headerButtons.Length && (_sortedDescending ? _iconDescending : _iconAscending) is { } icon)
        {
            var r = _headerButtons[_sortedButton];
            var p = icon.Window.Placement;
            var tex = UiResources.Instance.Texture(icon.Look?.DdsPath);
            var size = p.Size.Value is { X: > 0 } s ? new Vector2(s.X, s.Y)
                : icon.Look is { TextureSize.X: > 0 } l ? new Vector2(l.TextureSize.X, l.TextureSize.Y) : tex?.GetSize() ?? Vector2.Zero;
            float x = p.HorAlign.Value switch { UiAlign.HighEnd => r.End.X - size.X, UiAlign.Center => r.Position.X + (r.Size.X - size.X) / 2, _ => r.Position.X }
                      + p.Position.Value.X;
            float y = p.VerAlign.Value switch { UiAlign.HighEnd => r.End.Y - size.Y, UiAlign.Center => r.Position.Y + (r.Size.Y - size.Y) / 2, _ => r.Position.Y }
                      + p.Position.Value.Y;
            DrawSimple(canvas, icon.Look, new Rect2(MathF.Floor(x), MathF.Floor(y), size), additive);
        }
    }

    /// <summary>A BackgroundSimpleTexture: unscaled, aligned in the rectangle and clipped to it (only on the canvas of its blend).</summary>
    static void DrawSimple(CanvasItem canvas, UiDrawable? d, Rect2 r, bool additive)
    {
        if (d == null || UiResources.Instance.IsAdditive(d.TexturePath) != additive) return;
        var tex = UiResources.Instance.Texture(d.DdsPath);
        if (tex == null) return;
        int tw = d.TextureSize.X > 0 ? d.TextureSize.X : tex.GetWidth(), th = d.TextureSize.Y > 0 ? d.TextureSize.Y : tex.GetHeight();
        float x = r.Position.X + d.TextureAlignX switch { UiAlign.HighEnd => r.Size.X - tw, UiAlign.Center => (r.Size.X - tw) / 2, _ => 0 };
        float y = r.Position.Y + d.TextureAlignY switch { UiAlign.HighEnd => r.Size.Y - th, UiAlign.Center => (r.Size.Y - th) / 2, _ => 0 };
        float cw = Math.Min(tw, r.End.X - x), ch = Math.Min(th, r.End.Y - y);
        if (cw > 0 && ch > 0) canvas.DrawTextureRectRegion(tex, new Rect2(x, y, cw, ch), new Rect2(0, 0, cw, ch), UiResources.ToColor(d.Color));
    }

    /// <summary>Selects a row from code (no event).</summary>
    public void Select(int row) { _selected = row; QueueRedraw(); }

    public void SetRows(List<string[]> rows)
    {
        _rows = rows;
        if (_selected >= rows.Count) _selected = -1;
        SetTop(_top);
    }

    public override void _Draw()
    {
        DrawHeaderDecor(additive: false);
        foreach (var c in _columns)
            BitmapTextLayout.Build(c.HeaderMarkup, null, new Rect2(c.X, _headerY, c.Width, _headerH), UiAlign.Center, wrap: false).Draw(this);
        for (int r = _top; r < _rows.Count; r++)
        {
            float y = _rowsY + (r - _top) * _rowH;
            if (y + _rowH > Size.Y) break;
            if (r == _selected)
                DrawRect(new Rect2(_columns[0].X, y, _columns[^1].X + _columns[^1].Width - _columns[0].X, _rowH), new Color(1, 0.85f, 0.5f, 0.18f));
            for (int c = 0; c < _columns.Length && c < _rows[r].Length; c++)
                BitmapTextLayout.Build(_rows[r][c], null, new Rect2(_columns[c].X + 4, y, _columns[c].Width - 8, _rowH), UiAlign.Center, wrap: false).Draw(this);
        }
    }

    int HeaderColumn(Vector2 p)
    {
        if (_headerButtons != null)
        {
            for (int b = 0; b < _headerButtons.Length; b++)
                if (_headerButtons[b].HasPoint(p)) return b;
            return -1;
        }
        if (p.Y < _headerY || p.Y >= _headerY + _headerH) return -1;
        for (int c = 0; c < _columns.Length; c++)
            if (p.X >= _columns[c].X && p.X < _columns[c].X + _columns[c].Width) return c;
        return -1;
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseMotion mm && HeaderClicked != null && HeaderColumn(mm.Position) is var hover && hover != _headerHover)
        {
            _headerHover = hover;
            QueueRedraw();
            _additive.QueueRedraw();
        }
        if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown or MouseButton.WheelUp } w)
        {
            // one row a notch (the bar's index is the top row; SetTop moves the bar with it)
            SetTop(_top + (w.ButtonIndex == MouseButton.WheelDown ? 1 : -1));
            AcceptEvent();
            return;
        }
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } hb && HeaderClicked != null
            && (hb.Pressed ? HeaderColumn(hb.Position) : _headerPressed) is var hc and >= 0)
        {
            // pressed on a header cell; released on the same one clicks it
            QueueRedraw();
            _additive.QueueRedraw();
            if (hb.Pressed) _headerPressed = hc;
            else
            {
                _headerPressed = -1;
                if (HeaderColumn(hb.Position) == hc) HeaderClicked(hc);
            }
            AcceptEvent();
            return;
        }
        if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mb) return;
        int r = _top + (int)((mb.Position.Y - _rowsY) / _rowH);
        if (mb.Position.Y < _rowsY || r < _top || r >= _rows.Count) return;
        _selected = r;
        QueueRedraw();
        if (mb.DoubleClick) RowActivated?.Invoke(r);
        else RowSelected?.Invoke(r);
        AcceptEvent();
    }
}
