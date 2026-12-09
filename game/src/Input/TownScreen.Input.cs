using Godot;
using H5.Adventure.Engine;
using H5Reborn.Interaction;

namespace H5Reborn.Town;

/// <summary>
/// Town screen keyboard: input_a2.cfg "town_screen" section (B hall, R fort, G mage guild,
/// T tavern, M market, Q special, X blacksmith, Y artifacts, Z shipyard, F town info,
/// Esc/Enter/E close, N/P next/previous town, U upgrade creatures, Space swap heroes,
/// A/I/S/V/H hero pages, C spellbook). Action names are the ones H5_Game.exe's town screen
/// observes (SFLB_AddObservers @0061bcf0), dispatched to the HUD bus like the stock buttons.
/// Buildings open on DOUBLE click: the exe's click_pointer handler (@00613130) does nothing and
/// dblclick_pointer (@00619a30) opens the building (also manual p.20).
/// </summary>
public partial class TownScreen
{
    public override void _EnterTree()
    {
        // After _Ready's WireHud: the exe's click_pointer handler (@00613130) does nothing; dblclick_pointer
        // (@00619a30) opens the hero screen when the pointer is on the visiting (List_0 top) or garrison
        // (List_0 bottom) hero portrait (FUN_00619320). Stack double clicks open creature info (ArmySlots).
        Callable.From(() =>
        {
            _hud.Bus.On("click_pointer", () => { });
            _hud.Bus.On("dblclick_pointer", (_, src) =>
            {
                var list0 = _hud.Find("ListBase/List_0");
                if (src == null || list0 == null || !list0.IsAncestorOf(src)) return;
                var h = src.Name == "Hero" ? VisitingHero() : src.Name == "Town" ? GarrisonHero() : null;
                if (h != null) OpenHero(h);
            });
            _vpc.GuiInput += OnBuildingTooltipInput;
        }).CallDeferred();
    }

    Control? _buildingTip;

    /// <summary>
    /// Right button held over a building shows its tooltip (UIGameRoot ID_TOWN_HALL_TOOLTIP =
    /// UI/Tooltips/TownHall/BuildingToolTip, text UI/Tooltips/TownHall/nameDesc.txt: name + description).
    /// </summary>
    void OnBuildingTooltipInput(InputEvent e)
    {
        if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right } rb) return;
        _buildingTip?.QueueFree();
        _buildingTip = null;
        if (!rb.Pressed || _hoverBuilding == null || ViewFor(_hoverBuilding) is not { } view) return;
        ShowBuildingTooltip(view, rb.GlobalPosition, _hoverBuilding);
    }

    /// <summary>
    /// The tooltip record of 0061b690 (the screen's tooltip source at +0x4cc → 0061a5d0 with a record): its anchor
    /// (+0x14..+0x24) is 006b9c10 = the points of the building's model geometry (006b9960 ← 00468900) put through the
    /// scene camera and 006b9390 (screen box of the points, clamped and shrunk as for a combat unit); the tooltip
    /// manager then places the window by 00885cb0 (above the anchor, else left, else right).
    /// </summary>
    H5.Core.Ui.UiTooltipPlacement.Anchor? BuildingAnchor(string? modObject, Vector2 view)
    {
        if (modObject == null || _scene?.Camera is not { } cam || !_scene.Buildings.TryGetValue(modObject, out var b) || b.Current == null) return null;
        var origin = _vpc.GetGlobalRect().Position;
        var pts = new List<(float X, float Y)>();
        foreach (var mi in b.Current.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (mi.Mesh == null) continue;
            var xf = mi.GlobalTransform;
            foreach (var v in mi.Mesh.GetFaces())
            {
                var w = xf * v;
                if (cam.IsPositionBehind(w)) continue;
                var p = cam.UnprojectPosition(w) + origin;
                pts.Add((p.X, p.Y));
            }
        }
        return H5.Core.Ui.UiTooltipPlacement.Anchor.OfProjectedPoints(pts, view.X, view.Y);
    }

    void ShowBuildingTooltip(BuildingView view, Vector2 at, string? modObject)
    {
        // Name and description are original markup texts: inserted as is, height measured with the stock fonts.
        if (ResourceTooltip(view) is { } res) _buildingTip = res;
        else
        {
            var markup = (Ui.UiResources.Instance.Text("UI/Tooltips/TownHall/nameDesc.txt") ?? "")
                .Replace("<value=name>", view.Name).Replace("<value=desc>", TooltipDescription(view));
            var text = Interaction.AdvTooltip.Text(markup, 200);
            _buildingTip = Interaction.AdvTooltip.Frame("UI/Tooltips/TownHall/BuildingToolTip.(WindowGathering).xdb", text);
        }
        AddChild(_buildingTip);
        var vp = GetViewportRect().Size;
        var (x, y) = H5.Core.Ui.UiTooltipPlacement.Place((int)_buildingTip.Size.X, (int)_buildingTip.Size.Y, BuildingAnchor(modObject, vp),
            at.X, at.Y, vp.X, vp.Y, (int)vp.Y, (int)(vp.Y * 4 / 3));
        _buildingTip.Position = new Vector2(x, y);
    }

    /// <summary>
    /// The description part of 0061a5d0 (tooltip, param_3 ≠ 0): the built level's description (00cd4070 = level
    /// record +0x50; the name is 00cd3fc0 = +0x44), then by the building's town ability (town vf 0x48):
    /// 0x1c (Dungeon Ritual Pit) appends ritual_pit_info_witches / _minotaurs (UI/TownScreen texts, &lt;value=val&gt;)
    /// for the town's vf 0x94 / 0x98 bonuses when non-zero; otherwise building type 5 (Blacksmith) takes 00664aa0's
    /// text: the description with &lt;value=warmachine&gt; = the name of the town type's machine (town vf 0xe8 =
    /// 00cceac0: type data +0xc4, 0 → 1; SWarMachine +0x9c visual, +0x44 name). Name, description and an empty third
    /// string go to the 0x48 tooltip object (00585d40). Abilities 0xc / 0xd (mystic pond) and 0x1d (trade guild) use
    /// the 0x74 resource tooltip instead (<see cref="ResourceTooltip"/>). The shipyard (type 3) appends
    /// shipyard_deserted (" (deserted)") to the description when the town's IAdvMapShipyard (the IAdvMapTown
    /// subobject's vbtable 00e95a54 entry +0x14 → +0x270, vtable 00e955e0) vf 0xc = 00cd8e90 says no: its vf 0 =
    /// 00cce920 is the slipway tile (the town position + the ship offset +0x128 / +0x12c), and 00991130(world, tile,
    /// 0) is true only for a water tile (terrain class 2) — our <c>ShipyardStatus</c> "deserted".
    /// </summary>
    string TooltipDescription(BuildingView view)
    {
        string desc = view.Description;
        if (view.Def.Type == H5.Adventure.Engine.Adventure.RitualPit && Town.Type == "TOWN_DUNGEON")
        {
            var (witches, minotaurs) = H5.Adventure.Engine.Adventure.RitualPitBonus(Town.SacrificedHitPoints);
            // UI/TownScreen/texts.(WindowRelatedTexts): ritual_pit_info_witches / _minotaurs.
            if (witches != 0) desc += TownUi.Text("UI/TownScreen/ritual_pit_info_witches.txt", "").Replace("<value=val>", witches.ToString());
            if (minotaurs != 0) desc += TownUi.Text("UI/TownScreen/ritual_pit_info_minotaurs.txt", "").Replace("<value=val>", minotaurs.ToString());
        }
        else if (view.Def.Type == "TB_SHIPYARD")
        {
            if (Session.Game.ShipyardStatus(Town.Object) == "deserted")
                desc += Ui.UiGameRoot.RelatedTextAt(TownScreenTexts, "shipyard_deserted") ?? "";
        }
        else if (view.Def.Type == "TB_BLACKSMITH")
        {
            var machine = Session.Db.NativeWarMachine.GetValueOrDefault(Town.Type) is { Length: > 0 } m ? m : "WAR_MACHINE_BALLISTA";
            desc = desc.Replace("<value=warmachine>", Combat.CombatLogText.WarMachineName(machine) ?? "");
        }
        return desc;
    }

    const string TownScreenTexts = "UI/TownScreen/texts.(WindowRelatedTexts).xdb";

    /// <summary>
    /// 0061a5d0 cases 0xc / 0xd (table 00f7c998: Preserve TB_SPECIAL_2 levels 1 / 2) and 0x1d (Dungeon TB_SPECIAL_4): the
    /// 0x74 tooltip object 0061f2b0 (name, description, two purses, two labels), drawn by its converter 00664510 into
    /// UI/Tooltips/TownHall/TradeGuild: Info (CommonAdvObjTooltip/Info: Name = name, ObjectInfo = object_info, HeroFace
    /// and OwnedBy hidden), then money1 / money2 (LabeledMoney: label + the FortHill money strip, 006643a0 → 007804e0),
    /// each shown only when its purse is not empty (009d04a0). Mystic pond: purse 1 = town vf 0x84 (00cce350, the pond's
    /// resource of the current week, only with ability 0xc), label mystic_pond_bonus. Trade guild: town vf 0x88
    /// (00cce3c0): purse 1 = the gold bonus (+0xe0), purse 2 = the week's resource (+0xe4 / +0xe8); labels
    /// trade_guild_income_bonus / trade_guild_this_week_bonus (UI/TownScreen texts).
    /// </summary>
    Control? ResourceTooltip(BuildingView view)
    {
        bool pond = Town.Type == H5.Combat.Towns.Sylvan && view.Def.Type == "TB_SPECIAL_2";
        bool guild = Town.Type == H5.Combat.Towns.Dungeon && view.Def.Type == "TB_SPECIAL_4";
        if (!pond && !guild) return null;
        var p1 = new H5.Adventure.State.Purse();
        var p2 = new H5.Adventure.State.Purse();
        string l1, l2 = "";
        if (pond)
        {
            Session.Game.MysticPond(Town, p1);
            l1 = Ui.UiGameRoot.RelatedTextAt(TownScreenTexts, "mystic_pond_bonus") ?? "";
        }
        else
        {
            p1[H5.Adventure.State.Purse.Gold] += Town.TradeGuildGold;
            if (Town.TradeGuildResource is >= 0 and < 7) p2[Town.TradeGuildResource] += Town.TradeGuildAmount;
            l1 = Ui.UiGameRoot.RelatedTextAt(TownScreenTexts, "trade_guild_income_bonus") ?? "";
            l2 = Ui.UiGameRoot.RelatedTextAt(TownScreenTexts, "trade_guild_this_week_bonus") ?? "";
        }
        var screen = new Ui.UiScreen("UI/Tooltips/TownHall/TradeGuild.(WindowGathering).xdb")
        { AnchorRight = 0, AnchorBottom = 0, MouseFilter = MouseFilterEnum.Ignore };
        screen.Find("Name")?.SetValue("name", view.Name);
        screen.Find("ObjectInfo")?.SetValue("object_info", TooltipDescription(view));
        // 00664510: vf 0 shows Info (hidden in the layout) and within it Name and ObjectInfo, hides HeroFace and OwnedBy.
        foreach (var (w, shown) in new[] { ("Info", true), ("Name", true), ("HeroFace", false), ("ObjectInfo", true), ("OwnedBy", false) })
            if (screen.Find(w) is { } n) n.Visible = n.Window.Visible = shown;
        void Money(string name, H5.Adventure.State.Purse purse, string label)
        {
            if (screen.Find(name) is not { } row) return;
            bool shown = purse.R.Any(v => v != 0);
            row.Visible = row.Window.Visible = shown;
            if (!shown) return;
            if (row.Window.Find("label") is { } lw && screen.NodeOf(lw) is { } ln) ln.SetValue("label", label);
            string[] keys = { "wood", "ore", "mercury", "crystal", "sulfur", "gem", "gold" };
            for (int i = 0; i < keys.Length; i++)
            {
                if (row.Window.Find(keys[i]) is not { } rw || screen.NodeOf(rw) is not { } r) continue;
                r.Visible = rw.Visible = purse[i] > 0;
                if (rw.Find("value") is { } vw && screen.NodeOf(vw) is { } v) { v.SetValue("value", purse[i].ToString()); v.SetValue("valuered", ""); }
            }
            if (row.Window.Find("Free") is { } fw && screen.NodeOf(fw) is { } free) free.Visible = fw.Visible = false;
        }
        Money("money1", p1, l1);
        Money("money2", p2, l2);
        // Lay out now (off the tree) so the holder can take the gathering's size.
        screen.Root.Placement = screen.Root.Placement.MergedWith(new H5.Core.Ui.UiPlacement { Size = (new H5.Core.Ui.Int2(200 + 26, 0), true) });
        screen.Size = new Vector2(1024, 768);
        screen.Relayout();
        var rect = screen.Root.Rect;
        var holder = new Control { MouseFilter = MouseFilterEnum.Ignore, Size = new Vector2(rect.W, rect.H), CustomMinimumSize = new Vector2(rect.W, rect.H) };
        screen.Position = new Vector2(-rect.X, -rect.Y);
        holder.AddChild(screen);
        return holder;
    }

    /// <summary>Dev (`--town-tip=TB_…`): the tooltip of that building's built level, as on a right click at the screen centre.</summary>
    public void DevBuildingTooltip(string type)
    {
        // Dev: a building the map does not allow is granted at the type's maximum level.
        if (Town.Level(type) <= 0 && Session.Db.MaxLevel(Town.Type, type) is > 0 and var max)
        {
            Town.Built[type] = max;
            Session.Game.RollTradeGuild(Town);   // as a build would (00cd4a40 draws for ability 0x1d)
        }
        var view = TownData.Defs(Session.Db, Town).Where(d => d.Type == type && Town.Level(type) >= d.Level)
            .OrderByDescending(d => d.Level).Select(TownData.View).FirstOrDefault();
        if (view == null) { GD.PushWarning($"[H5] --town-tip: {type} not built"); return; }
        ShowBuildingTooltip(view, GetViewportRect().Size / 2, view.ModObjectName);
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } k) return;
        // Sub-screens and dialogs handle their own sections.
        if (_subLayer.GetChildCount() > 0 || _dialogLayer.GetChildCount() > 0) return;
        var actions = KeyBindings.Actions("town_screen", k);
        foreach (var a in actions)
        {
            switch (a)
            {
                case "save" or "load" or "quicksave" or "quickload" or "close_flyby" or "shift":
                    continue;
                // HOME: the default camera pose (00616300 → 006153e0).
                case "set_camera_default_pos": _scene?.DefaultPos(); break;
                case "hero_attributes": OpenHeroPage("Army"); break;
                case "hero_equipment": OpenHeroPage("Inventory"); break;
                case "hero_skills": OpenHeroPage("Skills"); break;
                case "hero_abilities": OpenHeroPage("Abilities"); break;
                case "hero_biography": OpenHeroPage("Biography"); break;
                case "input_swap_heroes": SwapHeroes(); break;
                case "input_upgrade_creatures": _hud.Bus.Send("upgrade_creatures"); break;
                case "input_enter_special": _hud.Bus.Send("enter_special"); break;
                default: _hud.Bus.Send(a); break;
            }
            GetViewport().SetInputAsHandled();
        }
    }

    void OpenHeroPage(string page)
    {
        var h = VisitingHero() ?? GarrisonHero();
        if (h == null) return;
        OpenHero(h);
        if (_subLayer.GetChildCount() > 0 && _subLayer.GetChild(_subLayer.GetChildCount() - 1) is Hero.HeroScreen hs)
            Callable.From(() => hs.ShowPageByName(page)).CallDeferred();
    }

    /// <summary>
    /// Space (input_swap_heroes 00619790): one town hero command (00435cc0 / 004f58e0) — the visiting hero into the
    /// garrison, a garrison hero out as the visitor; when it fails, a message box with the town screen texts
    /// T_NOT_ENOUGH_ROOM and T_MSGBOX_TITLE.
    /// </summary>
    void SwapHeroes()
    {
        var visiting = VisitingHero();
        var garrison = GarrisonHero();
        bool ok = visiting != null ? Apply(new GarrisonHeroCmd(Town.Object, visiting.Id, true) { Player = Town.Owner })
            : garrison == null || Apply(new GarrisonHeroCmd(Town.Object, garrison.Id, false) { Player = Town.Owner });
        if (!ok)
            Notice(TownUi.Text("UI/TownScreen/townmsgboxtitle.txt", "Town"), TownUi.Text("UI/TownScreen/nonenoughroom.txt", ""));
        Refresh();
    }
}

/// <summary>
/// Town sub-screens close with their own input_a2.cfg section keys (fort_screen R/Esc,
/// mage_guild_screen G/Esc, tavern_screen Esc/T/E, market_screen M, buy_war_machine_screen
/// Esc/Enter/E, town_build, hire_screen) — never with a right click (that shows descriptions in the original).
/// </summary>
public abstract partial class TownSubScreen
{
    string Section => this switch
    {
        TownHireScreen => "hire_screen",
        MageGuildScreen => "mage_guild_screen",
        TavernScreen => "tavern_screen",
        MarketScreen => "market_screen",
        BlacksmithScreen => "buy_war_machine_screen",
        TownBuildScreen => "town_build",
        _ => "",
    };

    /// <summary>Returns true when the key closed the screen or was otherwise consumed.</summary>
    protected bool HandleSubInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } k) return false;
        var actions = KeyBindings.Actions(Section, k);
        if (actions.Count == 0) actions = KeyBindings.Actions(KeyBindings.Global, k);
        // Close actions win over jog-dial ones (Esc is bound to both jd_button_0 and close_window globally).
        if (actions.Any(a => a is "close" or "close_window" or "esc_pressed" || a.EndsWith("_close")))
        {
            Close();
            GetViewport().SetInputAsHandled();
            return true;
        }
        foreach (var a in actions)
        {
            // jd_button_N: the screen's jog-dial buttons, forwarded by name; jd_button_0 is the dial's
            // central (close/OK) button, so it closes when the screen does not handle it itself.
            if (a.StartsWith("jd_button_") || a.StartsWith("input_page_"))
            {
                bool handled = Ui.Bus.Dispatch(new H5.Core.Ui.UiCommand("Code", a), null);
                if (!handled && a == "jd_button_0") Close();
                GetViewport().SetInputAsHandled();
                return true;
            }
        }
        return false;
    }
}
