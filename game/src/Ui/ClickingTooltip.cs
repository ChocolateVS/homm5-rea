using System.Runtime.CompilerServices;
using Godot;

namespace H5Reborn.Ui;

/// <summary>
/// NUI::CClickingTooltipCreator (006b7a90, factory 006b7c80(record, window, prototype), set as the window's clicking
/// tooltip through IWindow vf 0x74): the tooltip record's window is shown while the right button is held on the window
/// (the manager's forced show 008867d0) and goes when it is released or the cursor leaves the window.
/// The window is built from the record by the tooltip manager's converters (singleton 00ac0110, 0x28 bytes: pending
/// registrations in the list at +0x24, moved by 00abffd0 into the hash at +0x10 keyed by the converter's vf 0x20 = its
/// record type's class index (00c1ae40: __RTtypeid → 00c1afe0); 00ac0050 looks the record's exact RTTI type up and calls
/// the converter's vf 0x1c, no match = no window). 17 static initializers register CTooltipConvertFun&lt;T&gt; (00daae20 …
/// 00db6200) for SCreatureInfoTooltip, STowerInfoTooltip, SObjCommonTooltip (005f8a50), STooltipFlaggedInfo,
/// SAdvMapGarrisonTooltip, SAdvMapGhostTooltip, SAdvMapHeroTooltip, SAdvMineTooltip, SAdvMapMonsterTooltip,
/// SAdvMapShrineTooltip, SHeroSkillTooltip, SSpellTooltip, SAdvMapTownTooltip (NWorld) and STooltipWithMoney,
/// SResourseTooltip, SNecroEnergyTooltip, SHireCreatureGrowthTooltip (NUI). The base NWorld::STooltip (vtable 00e1562c,
/// ctor 00585cb0) has no converter: every UI site that builds a 0x48 record with 00585cb0 sets the vtable to 00e1564c
/// (SObjCommonTooltip) afterwards (or calls 00585d40, which does), so those records draw in ADV_OBJ_TOOLTIP_WND_ID
/// through 005f8a50 → 005f8b20 / 005f87c0 like a map object's (<see cref="CommonTexts"/>).
/// </summary>
public static class ClickingTooltip
{
    sealed class Entry
    {
        public System.Func<Control?>? Build;
        public System.Func<float>? Scale;
        public Control? Shown;
    }

    static readonly ConditionalWeakTable<Control, Entry> Entries = new();

    /// <summary>Gives <paramref name="node"/> a clicking tooltip whose window <paramref name="build"/> makes (null = none);
    /// calling it again replaces the builder. <paramref name="uiScale"/> null = the built window's own scale (a UiScreen's)
    /// or the owning screen's.</summary>
    public static void Set(Control node, System.Func<Control?>? build, System.Func<float>? uiScale = null)
    {
        if (!Entries.TryGetValue(node, out var e))
        {
            e = new Entry();
            Entries.Add(node, e);
            var entry = e;
            void Clear() { if (entry.Shown != null && GodotObject.IsInstanceValid(entry.Shown)) entry.Shown.QueueFree(); entry.Shown = null; }
            node.GuiInput += ev =>
            {
                if (ev is not InputEventMouseButton { ButtonIndex: MouseButton.Right } mb) return;
                node.AcceptEvent();   // the right button is the creator's: it goes no further up
                Clear();
                if (!mb.Pressed || entry.Build?.Invoke() is not { } c) return;
                // Above the screen that owns the window (dialogs live in their own canvas layer).
                Node host = node.GetCanvasLayerNode() is { } layer ? layer : node.GetTree().Root;
                // A holder that stays invisible until the window has its size (UiScreens lay out when they enter the tree).
                var holder = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 100, TopLevel = true, Modulate = new Color(1, 1, 1, 0) };
                holder.AddChild(c);
                host.AddChild(holder);
                entry.Shown = holder;
                var mouse = node.GetGlobalTransformWithCanvas() * mb.Position;
                // A press not from the mouse over the window (dev runs) anchors at the window's centre.
                if (!node.GetGlobalRect().HasPoint(mouse)) mouse = node.GetGlobalRect().GetCenter();
                Callable.From(() =>
                {
                    if (!GodotObject.IsInstanceValid(holder) || !GodotObject.IsInstanceValid(c) || !node.IsInsideTree()) return;
                    var size = c is UiScreen ui ? new Vector2(ui.Root.Rect.W, ui.Root.Rect.H) * ui.UiScale
                        : c.Size.X > 0 ? c.Size : c.GetCombinedMinimumSize();
                    float s = entry.Scale?.Invoke() ?? (c is UiScreen cs ? cs.UiScale : node is UiNode un && un.Screen is { } ns ? ns.UiScale : 1f);
                    // Placed by the manager from the window's rect (006b7630 → 00885cb0), see TooltipManager.PlaceByWindow.
                    // A UiScreen draws its root at the root's own rect position: the placed box is the root's.
                    var origin = c is UiScreen ur ? new Vector2(ur.Root.Rect.X, ur.Root.Rect.Y) * ur.UiScale : Vector2.Zero;
                    holder.Position = TooltipManager.PlaceByWindow(node, size, mouse, s) - origin;
                    holder.Modulate = Colors.White;
                }).CallDeferred();
            };
            node.MouseExited += Clear;
            node.TreeExiting += Clear;
        }
        e.Build = build;
        e.Scale = uiScale;
        if (build != null && node.MouseFilter == Control.MouseFilterEnum.Ignore) node.MouseFilter = Control.MouseFilterEnum.Pass;
    }

    /// <summary>An SObjCommonTooltip record (name, description, third text) as a clicking tooltip (see <see cref="CommonTexts"/>).</summary>
    public static void SetCommon(Control node, System.Func<(string Name, string Description, string Third)?> record, System.Func<float> uiScale) =>
        Set(node, () =>
        {
            if (record() is not { } r) return null;
            var (title, info) = CommonTexts(r.Name, r.Description, r.Third);
            return Interaction.AdvTooltip.CommonObjectWindow(title, info, uiScale());
        }, uiScale);

    /// <summary>
    /// 005f8b20 / 005f8ca0 over an SObjCommonTooltip: Name = CommonAdvObjTooltip name.txt with name, then
    /// TOOLTIP_COMMON_OBJ_INFO_TEXT with object_info = the description and, when the third text is not empty,
    /// visited_text = TOOLTIP_VISITED_TEXT with visited = it; no info block when both are empty.
    /// </summary>
    public static (string Title, string Info) CommonTexts(string name, string description, string third)
    {
        static string Fill(string template, params (string K, string V)[] values)
        {
            foreach (var (k, v) in values) template = template.Replace($"<value={k}>", v);
            return template.Trim();
        }
        const string Common = "UI/Tooltips/CommonAdvObjTooltip/";
        third = third.Trim();
        description = description.Trim();
        var title = Fill(UiResources.Instance.Text(Common + "name.txt") ?? "", ("name", name.Trim()));
        var visited = third.Length > 0 ? Fill(UiGameRoot.Text("TOOLTIP_VISITED_TEXT") ?? "", ("visited", third)) : "";
        var info = description.Length == 0 && visited.Length == 0 ? ""
            : Fill(UiGameRoot.Text("TOOLTIP_COMMON_OBJ_INFO_TEXT") ?? "", ("object_info", description), ("visited_text", visited));
        return (title, info);
    }
}
