using Godot;
using H5.Adventure.Engine;
using H5Reborn.Adventure;
using H5Reborn.Town;
using H5Reborn.Ui;
using HeroState = H5.Adventure.State.HeroState;

namespace H5Reborn.Hero;

/// <summary>
/// The Inventory page's artifacts per H5_Game.exe. Windows (006bf940): the paper doll Helm, Necklace, Cirase, Cloak,
/// Boots, Weapon, Shield, Ring_1, Ring_2, Additional (positions 0..9, slot types DAT_00f755b8) and the backpack
/// Slot_1..5 (bag row 0) / Slot_6..10 (bag row 1), each row scrolled on its own five-column window (+0x34 / +0x38 of
/// the page). A window's slot code is 006be390's: the position, or (row + 1) * 1024 + scroll + column.
/// <list type="bullet">
/// <item>slot_click (006c6790) only consumes the click: nothing moves.</item>
/// <item>slot_dbl_click (006c6790): a worn artifact goes to the bag (row 0, column 0, code 0x400); a carried one to the
/// first empty paper-doll position of its type, else the first of its type (swapping, hero vf 0xa0 = 00b4d1c0). The
/// met hero of another player refuses with DENY_ROB_ALLY_HERO.</item>
/// <item>Drag and drop (drag interface 00e35830: start 006c91c0 shows the icon and empties the source window, drop
/// 006c9e50 → 006c9490): another player's met hero cannot be robbed (DENY_ROB_ALLY_HERO_TEXT / _TITLE, also when the
/// drop would take the artifact worn at his target position); a bound artifact cannot change hero
/// (DENY_ARTIFACT_EXCHANGE_TEXT / _TITLE, the drag is restored); 006be3f0 then checks the slot types silently and
/// CSwapMoveArtifactCmd is sent with its swap flag set for a paper-doll target.</item>
/// <item>inv_left_* (006c6790 / 006c1bf0) scroll both rows one column left (not below 0), inv_right_* (006c1c50)
/// one column right (not past the row's length − 5); *_self is the left page, *_meet the met hero's.</item>
/// </list>
/// </summary>
public partial class HeroScreen
{
    static readonly string[] DollWindows = { "Helm", "Necklace", "Cirase", "Cloak", "Boots", "Weapon", "Shield", "Ring_1", "Ring_2", "Additional" };
    const string ScreenTexts = "UI/HeroScreen3/HeroScreen.(WindowRelatedTexts).xdb";

    /// <summary>One artifact window: <see cref="Index"/> 0..9 paper doll, 10..19 Slot_1..Slot_10.</summary>
    sealed record ArtSlot(UiNode Node, Panel Panel, int Index);

    readonly List<ArtSlot> _artSlots = new();
    ArtSlot? _artPressed;
    Vector2 _artPressPos;
    TextureRect? _artDragIcon;

    H5.Adventure.Engine.Adventure Game0 => _adv.Session.Game;

    void SetUpArtifacts()
    {
        _ui.Bus.On("slot_dbl_click", (_, src) => { if (src != null) DoubleClickArtifact(src); });
        _ui.Bus.On("inv_left_self", (_, src) => ScrollBag(src, false, -1));
        _ui.Bus.On("inv_right_self", (_, src) => ScrollBag(src, false, +1));
        _ui.Bus.On("inv_left_meet", (_, src) => ScrollBag(src, true, -1));
        _ui.Bus.On("inv_right_meet", (_, src) => ScrollBag(src, true, +1));
        foreach (var p in _panels)
            for (int i = 0; i < 20; i++)
                if (Find(p, $"Inventory/{(i < 10 ? DollWindows[i] : $"Slot_{i - 9}")}") is { } node)
                {
                    var s = new ArtSlot(node, p, i);
                    _artSlots.Add(s);
                    node.GuiInput += e => OnArtifactInput(s, e);
                    // 006bea10: a filled window gets the clicking tooltip creator (006b7c80) over 00ca6f70's record; the set
                    // manager / tracker of its argument are filled by 006c2140 only when the window's hero (+0x1b0, else the
                    // met hero +0x1b4) belongs to the local player (+0x758).
                    ArtifactTooltip.Attach(node, () => ArtifactIn(s) is { } a ? (a, InstanceIn(s, a), SetHeroOf(s)) : (null, null, null), () => _ui.UiScale);
                }
    }

    int SlotCode(ArtSlot s)
    {
        if (s.Index < 10) return s.Index;
        int row = (s.Index - 10) / 5, col = (s.Index - 10) % 5;
        return H5.Adventure.Engine.Adventure.BagSlot(row, s.Panel.Scroll[row] + col);
    }

    HeroState? SetHeroOf(ArtSlot s) => !_preview && s.Panel.Hero.Owner == _adv.Session.Human.Index ? s.Panel.Hero : null;

    string? ArtifactIn(ArtSlot s) => Game0.ArtifactAtSlot(s.Panel.Hero, SlotCode(s));

    /// <summary>
    /// The carried instance (spell / charges) of the wand, scroll or rune in a window: the k-th worn (backpack) one of
    /// that type, k counted over the paper-doll positions (bag rows) before it (inferred order).
    /// </summary>
    H5.Adventure.State.ArtifactInstance? InstanceIn(ArtSlot s, string art)
    {
        if (!H5.Adventure.Engine.Adventure.HasInstanceSpell(art)) return null;
        var h = s.Panel.Hero;
        int k = 0;
        if (s.Index < 10)
        {
            for (int i = 0; i < s.Index; i++) if (Game0.ArtifactAtSlot(h, i) == art) k++;
            return H5.Adventure.Engine.Adventure.InstanceOf(h, art, true, k);
        }
        int row = (s.Index - 10) / 5, col = s.Panel.Scroll[row] + (s.Index - 10) % 5;
        for (int r = 0; r <= row && r < h.Bag.Count; r++)
            for (int c = 0; c < (r < row ? h.Bag[r].Count : Math.Min(col, h.Bag[r].Count)); c++)
                if (h.Bag[r][c] == art) k++;
        return H5.Adventure.Engine.Adventure.InstanceOf(h, art, false, k);
    }

    void RefreshArtifacts(Panel panel)
    {
        foreach (var s in _artSlots)
        {
            if (s.Panel != panel) continue;
            // 006c91c0: the dragged artifact's window is emptied while the icon follows the cursor.
            var art = _artDragIcon != null && s == _artPressed ? null : ArtifactIn(s);
            // 006bea10: an artifact goes on the slot's "Pic" child (vf 0xa4, shown) and the button takes state 1 (vf 0xc);
            // an empty slot hides "Pic" (vf 0x44(0)) and takes state 0, whose Normal background is the slot's own
            // picture (Helm.(BackgroundSimpleTexture) …: the doll silhouettes) — Pic's table_back_small no longer covers it.
            var pic = SlotPicture(s.Node);
            TownUi.SetPicture(pic, art != null ? ArtifactIcon(art) : null);
            if (pic != s.Node) pic.Visible = art != null;
            if (s.Node.Window.ButtonStates.Count > 1 && s.Node.State != (art != null ? 1 : 0)) s.Node.SetState(art != null ? 1 : 0);
        }
    }

    /// <summary>The page's panel for an inv_* message: the met hero's for *_meet (006c1bf0(1) / 006c1c50(1)).</summary>
    void ScrollBag(Node? src, bool meet, int delta)
    {
        var panel = _panels.Find(p => src != null && p.Page.IsAncestorOf(src)) ?? (meet ? _panels.ElementAtOrDefault(1) : _panels[0]);
        if (panel == null) return;
        var bag = panel.Hero.Bag;
        for (int r = 0; r < 2; r++)
            panel.Scroll[r] = delta < 0 ? Math.Max(0, panel.Scroll[r] - 1)
                : Math.Min(panel.Scroll[r] + 1, (r < bag.Count ? bag[r].Count : 0) - 5);
        Refresh();
    }

    /// <summary>
    /// 006c0600 / 006c0880: drags and double clicks are off in the screen's modes 3, 5 and 6 (6 = the Memory Mentor's
    /// unlearn mode); a tavern preview (mode 1) shows a hero outside the game state, so it sends nothing either.
    /// </summary>
    bool ArtifactsLocked => _preview || _mentor;

    /// <summary>006c1b90 negated: a met hero who belongs to another player (an ally).</summary>
    HeroState? AllyMetHero() =>
        _panels.Count > 1 && _panels[1].Hero.Owner != _panels[0].Hero.Owner ? _panels[1].Hero : null;

    void Deny(string text)
    {
        var title = UiGameRoot.RelatedTextAt(ScreenTexts, text.StartsWith("DENY_ROB") ? "DENY_ROB_ALLY_HERO_TITLE" : "DENY_ARTIFACT_EXCHANGE_TITLE") ?? "";
        AdvDialogs.Message(this, UiResources.StripMarkup(title), UiGameRoot.RelatedTextAt(ScreenTexts, text) ?? "", null);
    }

    void DoubleClickArtifact(Node src)
    {
        if (_artSlots.Find(s => s.Node == src) is not { } slot || ArtifactsLocked) return;
        var h = slot.Panel.Hero;
        if (AllyMetHero() == h) { Deny("DENY_ROB_ALLY_HERO_TEXT"); return; }
        int code = SlotCode(slot), target = -1;
        if (code < 10) target = H5.Adventure.Engine.Adventure.BagSlot(0, 0);
        else if (ArtifactIn(slot) is { } art)
        {
            target = Game0.DollPositionFor(h, art, false);
            if (target == -1) target = Game0.DollPositionFor(h, art, true);
        }
        if (target == -1 || !CanMove(h, code, h, target)) return;
        Apply(new SwapMoveArtifactCmd(h.Id, h.Id, code, target, target < 10));
    }

    /// <summary>006be3f0: an artifact at the source; a paper-doll target takes its slot type, and an artifact there that would go back to a paper-doll source must fit that position.</summary>
    bool CanMove(HeroState h1, int from, HeroState h2, int to)
    {
        if (Game0.ArtifactAtSlot(h1, from) is not { } art) return false;
        if (to >= 10) return true;
        if (Game0.ArtifactSlotType(art) != H5.Adventure.Engine.Adventure.DollSlotTypes[to]) return false;
        return from >= 10 || Game0.ArtifactAtSlot(h2, to) is not { } back
            || Game0.ArtifactSlotType(back) == H5.Adventure.Engine.Adventure.DollSlotTypes[from];
    }

    void OnArtifactInput(ArtSlot s, InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb)
        {
            if (mb.Pressed && !mb.DoubleClick)
            {
                _artPressed = !ArtifactsLocked && ArtifactIn(s) != null ? s : null;
                _artPressPos = mb.GlobalPosition;
            }
            else if (!mb.Pressed && _artPressed != null)
            {
                var from = _artPressed;
                bool dragging = _artDragIcon != null;
                _artPressed = null;
                _artDragIcon?.QueueFree();
                _artDragIcon = null;
                // A release without a drag is the single click: slot_click does nothing (006c6790).
                if (dragging && _artSlots.LastOrDefault(t => t.Node.IsVisibleInTree() && t.Node.GetGlobalRect().HasPoint(mb.GlobalPosition)) is { } to)
                    DropArtifact(from, to);
                Refresh();
            }
        }
        else if (e is InputEventMouseMotion mm && _artPressed != null)
        {
            if (_artDragIcon == null && (mm.GlobalPosition - _artPressPos).Length() > 6 && ArtifactIn(_artPressed) is { } art)
            {
                var size = _artPressed.Node.Size;
                _artDragIcon = new TextureRect
                {
                    Texture = ArtifactIcon(art), Size = size, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore, ZIndex = 100,
                };
                AddChild(_artDragIcon);
                Refresh();
            }
            if (_artDragIcon != null) _artDragIcon.GlobalPosition = mm.GlobalPosition - _artDragIcon.Size / 2;
        }
    }

    /// <summary>006c9490.</summary>
    void DropArtifact(ArtSlot from, ArtSlot to)
    {
        if (from.Node == to.Node) return;
        HeroState h1 = from.Panel.Hero, h2 = to.Panel.Hero;
        int s1 = SlotCode(from), s2 = SlotCode(to);
        if (AllyMetHero() is { } ally)
        {
            if (h1 == ally) { Deny("DENY_ROB_ALLY_HERO_TEXT"); return; }
            if (h2 == ally && s2 < 1024 && Game0.ArtifactAtSlot(ally, s2) != null) { Deny("DENY_ROB_ALLY_HERO_TEXT"); return; }
        }
        if (h1 != h2 && ArtifactIn(from) is { } art && h1.BoundArtifacts.Contains(art)) { Deny("DENY_ARTIFACT_EXCHANGE_TEXT"); return; }
        if (ArtifactsLocked || !CanMove(h1, s1, h2, s2)) return;
        Apply(new SwapMoveArtifactCmd(h1.Id, h2.Id, s1, s2, s2 < 10));
    }
}
