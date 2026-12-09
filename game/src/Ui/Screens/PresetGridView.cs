using Godot;
using H5.Core.Ui;
using H5Reborn.Ui.Net;

namespace H5Reborn.Ui.Screens;

/// <summary>
/// The MPDMWait presets table: rows of 8 hero icons built from the screen's own
/// 'line_template' window (IconBack frame, 64x64 face, Selection64x64 marker),
/// scrolled by the screen's table_slider bar like the exe (00742910 / 00742230 / 00742350): SetRange(0, 100, 10),
/// special positions = rows − 1 (0 when that is not positive), SetIndex(top row), the bar enabled only when
/// rows − 1 &gt; 1; the bar's index is the top row and the lines show the presets from top × columns. Every row is a
/// line window (line_%d at line height × row, 00742910: rows = ceil(presets / columns)), and the exe's window renderer
/// does not clip children to their parent (placement 00a50560 hands the visuals only the window's own rect; the 2D quad
/// emitter 00a47260 has no clip rect; no scissor state or SetScissorRect call), so all rows are drawn, the lower ones
/// below the table when there are more than fit. The local player's pick uses the stock (additive)
/// selection frame; the opponent's pick is shown with the same frame tinted red.
/// With <see cref="RandomCell"/> (the grid's random flag +0x54, 00742910 argument 6: the screens pass presets &gt; 1) the
/// cell after the last preset (index == count, 007420f0) is the random entry: 00741fc0(0) puts the related texture
/// "random" on its icon and the related text "random_tooltip" as its tooltip (both of the hero view window,
/// UI/MPDMWait/TripleHeroesView Textures / texts); rows = ceil((presets + 1) / columns) (00742c40).
/// </summary>
public partial class PresetGridView : Control
{
    const int Columns = 8;
    readonly UiDrawable? _frame, _selection;
    readonly Vector2 _cell, _faceOffset, _faceSize;
    readonly UiScrollBar? _bar;
    int _scroll;

    public int? Mine { get; set; }
    public int? Theirs { get; set; }
    public event Action<int>? Picked;
    /// <summary>The random cell's icon (related texture "random") and tooltip (related text "random_tooltip"), or null.</summary>
    readonly string? _randomIcon, _randomTooltip;

    /// <summary>The random entry is shown (index == preset count) when set and there is more than one preset.</summary>
    public bool RandomCell => _randomIcon != null && DuelPresetList.All.Count > 1;

    /// <summary>The cell index of the random entry (== the preset count).</summary>
    public static int RandomIndex => DuelPresetList.All.Count;

    public PresetGridView(UiWindow template, float visibleHeight, UiScrollBar? bar = null, UiWindow? heroView = null)
    {
        if (heroView != null && heroView.RelatedTextures.TryGetValue("random", out var icon))
        {
            _randomIcon = icon;
            _randomTooltip = heroView.RelatedTexts.TryGetValue("random_tooltip", out var t) ? UiResources.Instance.Text(t)?.Trim() : null;
        }
        _bar = bar;
        var icon0 = template.Find("icon_0")!;
        var icon1 = template.Find("icon_1")!;
        var face = icon0.Find("hero_icon")!;
        _frame = icon0.Background;
        _selection = icon0.Find("hero_selection")?.Background;
        _cell = new Vector2(icon1.Rect.X - icon0.Rect.X, icon0.Rect.H);
        _faceOffset = new Vector2(face.Rect.X - icon0.Rect.X, face.Rect.Y - icon0.Rect.Y);
        _faceSize = new Vector2(face.Rect.W, face.Rect.H);
        Size = new Vector2(_cell.X * Columns, _cell.Y * Math.Max(1, Rows));
        MouseFilter = MouseFilterEnum.Stop;
        TextureFilter = TextureFilterEnum.Linear;
        // The selection frame texture is additive (CONVERT_TRANSPARENT_ADD).
        _selectionLayer = new AdditiveLayer { DrawCallback = DrawSelection };
        AddChild(_selectionLayer);
        if (_bar != null)
        {
            // 00742230: range 0..100 page 10, rows − 1 special positions, index = top row, enabled when rows − 1 > 1.
            int n = Math.Max(0, Rows - 1);
            _bar.SetRange(0, 100, 10);
            _bar.Model.SetSpecialPositions(n);
            _bar.Model.SetIndex(_scroll);
            _bar.SetValue(_bar.Model.Pos);
            _bar.Enabled = n > 1;
            // 00742350: the listener takes the bar's index as the top row and refills the lines.
            _bar.PositionChanged += i => { _scroll = Math.Max(0, i); QueueRedraw(); };
        }
    }

    readonly AdditiveLayer _selectionLayer;

    void DrawSelection(CanvasItem canvas)
    {
        if (UiResources.Instance.Texture(_selection?.DdsPath) is not { } sel) return;
        foreach (var (index, tint) in new[] { (Theirs, new Color(1, 0.3f, 0.25f)), (Mine, Colors.White) })
        {
            if (index is not { } i) continue;
            int row = i / Columns - _scroll, col = i % Columns;
            if (row < 0 || row >= Rows) continue;
            canvas.DrawTexture(sel, new Vector2(col * _cell.X, row * _cell.Y) + _faceOffset, tint);
        }
    }

    int Cells => DuelPresetList.All.Count + (RandomCell ? 1 : 0);
    int Rows => (Cells + Columns - 1) / Columns;

    public override void _Draw()
    {
        var res = UiResources.Instance;
        var frame = res.Texture(_frame?.DdsPath);
        var presets = DuelPresetList.All;
        for (int i = _scroll * Columns; i < presets.Count; i++)
        {
            int row = i / Columns - _scroll, col = i % Columns;
            if (row >= Rows) break;
            var origin = new Vector2(col * _cell.X, row * _cell.Y);
            if (frame != null) DrawTexture(frame, origin);
            if (res.Texture(presets[i].RoundedFace ?? presets[i].LeftFace) is { } faceTex)
                DrawTextureRect(faceTex, new Rect2(origin + _faceOffset, _faceSize), false);
        }
        if (RandomCell && RandomIndex / Columns - _scroll is var rr and >= 0 && rr < Rows)
        {
            var origin = new Vector2(RandomIndex % Columns * _cell.X, rr * _cell.Y);
            if (frame != null) DrawTexture(frame, origin);
            if (res.Texture(_randomIcon) is { } rnd) DrawTextureRect(rnd, new Rect2(origin + _faceOffset, _faceSize), false);
        }
        _selectionLayer.QueueRedraw();
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is not InputEventMouseButton { Pressed: true } mb) return;
        switch (mb.ButtonIndex)
        {
            case MouseButton.WheelDown or MouseButton.WheelUp when _bar != null:
                _bar.Wheel(UiScrollBar.WheelNotches(mb) ?? 0);
                break;
            case MouseButton.WheelDown: _scroll = Math.Min(_scroll + 1, Math.Max(0, Rows - 1)); break;
            case MouseButton.WheelUp: _scroll = Math.Max(0, _scroll - 1); break;
            case MouseButton.Left:
                int col = (int)(mb.Position.X / _cell.X), row = (int)(mb.Position.Y / _cell.Y) + _scroll;
                int index = row * Columns + col;
                if (col < Columns && index < Cells) Picked?.Invoke(index);
                break;
            default: return;
        }
        QueueRedraw();
        AcceptEvent();
    }

    public void Refresh() => QueueRedraw();

    /// <summary>Local centre of a cell (preset index, or <see cref="RandomIndex"/>) as now scrolled, or null when not shown.</summary>
    public Vector2? CellCenter(int index)
    {
        int row = index / Columns - _scroll, col = index % Columns;
        if (index < 0 || index >= Cells || row < 0 || row >= Rows) return null;
        return new Vector2((col + 0.5f) * _cell.X, (row + 0.5f) * _cell.Y);
    }

    public override string _GetTooltip(Vector2 atPosition)
    {
        int col = (int)(atPosition.X / _cell.X), row = (int)(atPosition.Y / _cell.Y) + _scroll;
        int index = row * Columns + col;
        if (col >= Columns || index >= Cells) return "";
        if (index == RandomIndex) return _randomTooltip ?? "";
        var p = DuelPresetList.All[index];
        return $"{p.Name}\n{p.HeroName}, level {p.Level}";
    }
}
