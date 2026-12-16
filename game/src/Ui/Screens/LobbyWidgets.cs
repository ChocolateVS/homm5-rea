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
    int _headerPressed = -1;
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
    }

    public ListRowsView(Column[] columns, float headerY, float headerH, float rowsY, float rowH)
    {
        _columns = columns;
        _headerY = headerY; _headerH = headerH; _rowsY = rowsY; _rowH = rowH;
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
        TextureFilter = TextureFilterEnum.ParentNode;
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
        if (p.Y < _headerY || p.Y >= _headerY + _headerH) return -1;
        for (int c = 0; c < _columns.Length; c++)
            if (p.X >= _columns[c].X && p.X < _columns[c].X + _columns[c].Width) return c;
        return -1;
    }

    public override void _GuiInput(InputEvent e)
    {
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
