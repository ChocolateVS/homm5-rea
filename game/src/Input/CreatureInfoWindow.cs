using Godot;
using H5Reborn.Combat;
using H5Reborn.Ui;

namespace H5Reborn.Interaction;

/// <summary>
/// The stock creature info screen (UI/CreatureInfo) for a stack outside combat: opened by
/// double-clicking a stack icon in the town screen or hero screen (manual p.10: "You can also call
/// up this screen by double-clicking on the Stack's icon in the main Town screen, Hero screen or on
/// the Initiative bar"). Filled like the combat version (game/src/Combat CombatHud.ShowUnitInfo):
/// the commanding hero's Attack/Defence are added and shown green against the creature's base.
/// </summary>
public static class CreatureInfoWindow
{
    const string InfoTexts = "UI/CreatureInfo/CreatureInfoWindow/Texts/";
    /// <summary>The screen's related texts (+0xa0 vf 0x10c): tooltips of the jog dial and the dismiss question.</summary>
    const string ScreenTexts = "UI/CreatureInfo/Texts/Texts.(WindowRelatedTexts).xdb";

    /// <summary>
    /// The army a stack is shown from (the provider 0078b340 the screen keeps at +0x1a8: stack [2], army [3]) and what
    /// the opener allows: <paramref name="DismissAllowed"/> is 00789600's second argument (mask bit 4 when clear) and
    /// +0x1ca the controllable flag (0078bd90 +0x29); the town screen passes 1 / 1 (0061720f), the hero screen
    /// "not mode 1 (a tavern offer), not a duel mode" / "the stack is in the shown hero's army, or both heroes are the
    /// same player's" (006c6c70).
    /// </summary>
    public sealed record ArmyContext(H5.Adventure.State.AdvState State, int Hero, int Town, int Slot, bool DismissAllowed,
        bool Controllable, Func<H5.Adventure.Engine.AdvCommand, bool> Apply);

    /// <summary>Dev (screenshots): the last screen shown.</summary>
    public static UiScreen? Last;

    public static UiScreen? Show(Control parent, string creatureId, int count, H5.Adventure.State.HeroState? hero, ArmyContext? army = null)
    {
        if (!Game.Instance.Db.Creatures.TryGetValue(creatureId, out var def)) return null;
        var info = new UiScreen("UI/CreatureInfo.(WindowScreen).xdb") { MouseFilter = Control.MouseFilterEnum.Stop };
        info.SetVisible("upgrade_tooltip", false);
        info.SetVisible("to_left", false);
        info.SetVisible("to_right", false);
        if (info.Find("creature_info/icon") is { } icon && CombatIcons.Creature(creatureId, true) is { } iconPath)
            SetTex(icon, UiResources.Instance.Texture(iconPath));
        if (info.Find("icon_definition") is { } idef)
        {
            idef.SetValue("name", CombatLogText.Escape(def.Name));
            idef.SetValue("tier", def.Tier.ToString());
            idef.SetValue("town", TownName(def.Town));
        }
        info.Find("quantity")?.SetValue("value", count.ToString());

        int atk = def.Attack + (hero?.Attack ?? 0), dfn = def.Defence + (hero?.Defence ?? 0);
        var rows = new (int Slot, string Value)[]
        {
            (0, Single(atk, def.Attack)),
            (1, Single(dfn, def.Defence)),
            (2, Fmt("double_value", ("value1_normal", def.MinDamage.ToString()), ("value1_red", ""), ("value1_green", ""),
                ("value2_normal", def.MaxDamage.ToString()), ("value2_red", ""), ("value2_green", ""))),
            (3, Single(def.Health, def.Health)),
            (4, Single(def.Speed, def.Speed)),
            (5, Single(def.Initiative, def.Initiative)),
        };
        foreach (var (slot, value) in rows)
        {
            info.Find($"param_{slot}/name")?.SetText(UiResources.Instance.Text(InfoTexts + $"param_{slot}.txt"));
            info.Find($"param_{slot}/value")?.SetText(value);
            info.SetVisible($"param_{slot}/icon", false);
        }
        // Morale/luck depend on the whole army and hero (adventure rules); not shown outside combat yet.
        info.SetVisible("param_6", false);
        info.SetVisible("param_7", false);
        if (def.Shots > 0)
        {
            info.Find("param_8/name")?.SetText(UiResources.Instance.Text(InfoTexts + "Range.txt"));
            info.Find("param_8/value")?.SetText(Single(def.Shots, def.Shots));
            info.SetVisible("param_8/icon", false);
        }
        else info.SetVisible("param_8", false);
        if (info.Find("description_container") is { } cont)
        {
            info.SetVisible("description_text", false);
            var abilities = def.Abilities.Select(a => Game.Instance.Db.Abilities.GetValueOrDefault(a)?.Name).Where(x => !string.IsNullOrEmpty(x));
            var markup = (UiResources.Instance.Text("UI/CreatureInfo/CreatureInfoWindow/description_text.txt") ?? "")
                .Replace("<value=description>", CombatLogText.Escape(def.Description))
                .Replace("<value=abilities>", CombatLogText.Escape(string.Join((UiResources.Instance.Text(InfoTexts + "separator.txt") ?? ",") + " ", abilities)));
            cont.ClipContents = true;
            cont.AddChild(new BitmapText { Markup = markup, AnchorRight = 1, AnchorBottom = 1, OffsetRight = -24 });
        }
        if (army != null) SetUpJogDial(parent, info, army, hero);
        // Any click or Esc closes the stock info screen.
        info.GuiInput += ev => { if (ev is InputEventMouseButton { Pressed: true }) info.QueueFree(); };
        info.TreeEntered += () => info.GrabFocus();
        info.FocusMode = Control.FocusModeEnum.All;
        info.GuiInput += ev => { if (ev is InputEventKey { Pressed: true, Keycode: Key.Escape or Key.Enter or Key.KpEnter }) { info.AcceptEvent(); info.QueueFree(); } };
        parent.AddChild(info);
        Last = info;
        return info;
    }

    /// <summary>
    /// The jog dial (+0x194) outside a duel (007896a0, enable states 007890e0, clicks 0078a6b0): 1 CreaturePrev /
    /// 3 CreatureNext (tooltip_creature_prev / _next), enabled while the army holds two or more stacks (provider vf
    /// 0x10 = 0078b000, 0045a320 &gt; 1); a click moves to the previous / next stack with creatures, wrapping (0078b5d0);
    /// 2 CreatureUpgrade (not built here: off); 4 CreatureDismiss (tooltip_creature_dismiss), enabled when +0x1ca, the
    /// provider's vf 0x1c (0078b240 → army vf 0x18: a hero needs two stacks, a town garrison none) and not masked
    /// (+0x1a4 &amp; 4); a click asks dismiss_header / dismiss_text (00679150 type 1), Yes (answer 0 of 00788960) sends
    /// CDismissCreatureCmd (00663590) and closes the screen (00ac3590 → 00838c10); 0 exit (root 00783710
    /// ExitWithDay_n) closes it.
    /// </summary>
    static void SetUpJogDial(Control parent, UiScreen info, ArmyContext a, H5.Adventure.State.HeroState? hero)
    {
        var jog = new UiScreen("UI/Common/JogDial/JogDial.xdb", info.Bus);
        info.AddChild(jog);
        var army = a.Hero >= 0 ? a.State.Hero(a.Hero)?.Army : a.State.Town(a.Town)?.Garrison;
        int stacks = army == null ? 0 : H5.Adventure.State.Army.StackCount(army);
        string T(string name) => UiGameRoot.RelatedTextAt(ScreenTexts, name) ?? "";
        void Set(string name, string rootId, string? tooltip, bool enabled)
        {
            if (jog.Find(name) is not { } btn) return;
            if (UiGameRoot.Button(rootId) is { } path && Game.Instance.Fs.Exists(path))
                H5Reborn.Town.UiDrawableHelper.Apply(btn, Game.Instance.Xdb.Load(path).Root!, path);
            if (tooltip != null) btn.SetTooltip(tooltip);
            btn.Enabled = enabled;
        }
        Set("button_0", $"ExitWithDay_{(a.State.Day - 1) % 7 + 1}", null, true);
        Set("button_1", "CreaturePrev", T("tooltip_creature_prev"), stacks > 1);
        Set("button_3", "CreatureNext", T("tooltip_creature_next"), stacks > 1);
        Set("button_2", "CreatureUpgrade", null, false);
        bool dismiss = a.Controllable && a.DismissAllowed && H5.Adventure.Engine.Adventure.CanDismissCreature(a.State, a.Hero, a.Town, a.Slot);
        Set("button_4", "CreatureDismiss", T("tooltip_creature_dismiss"), dismiss);
        info.Bus.On("jd_button_0_reaction", info.QueueFree);
        void Step(int delta)
        {
            if (army == null) return;
            int n = army.Length;
            for (int k = 1; k < n; k++)
            {
                int i = ((a.Slot + delta * k) % n + n) % n;
                if (army[i] is not { Count: > 0 } st) continue;
                info.QueueFree();
                Show(parent, st.Creature, st.Count, hero, a with { Slot = i });
                return;
            }
        }
        info.Bus.On("jd_button_1_reaction", () => Step(-1));
        info.Bus.On("jd_button_3_reaction", () => Step(+1));
        info.Bus.On("jd_button_4_reaction", () =>
        {
            if (!H5.Adventure.Engine.Adventure.CanDismissCreature(a.State, a.Hero, a.Town, a.Slot)) return;
            H5Reborn.Adventure.AdvDialogs.YesNo(info, T("dismiss_header"), T("dismiss_text"), null, yes =>
            {
                if (!yes) return;
                a.Apply(new H5.Adventure.Engine.DismissCreatureCmd(a.Hero, a.Town, a.Slot));
                info.QueueFree();
            });
        });
    }

    static string Single(int v, int baseV) => Fmt("single_value",
        ("value_normal", v == baseV ? v.ToString() : ""), ("value_red", v < baseV ? v.ToString() : ""), ("value_green", v > baseV ? v.ToString() : ""));

    static string Fmt(string template, params (string K, string V)[] values)
    {
        var t = UiResources.Instance.Text(InfoTexts + template + ".txt") ?? "";
        foreach (var (k, v) in values) t = t.Replace($"<value={k}>", v);
        return t;
    }

    static void SetTex(Control node, Texture2D? tex)
    {
        if (tex == null) return;
        foreach (var c in node.GetChildren()) if (c.Name == "_pic") c.QueueFree();
        node.AddChild(new TextureRect
        {
            Name = "_pic", Texture = tex, AnchorRight = 1, AnchorBottom = 1,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        });
    }

    static string TownName(string town) => town switch
    {
        "TOWN_HEAVEN" => "Haven", "TOWN_PRESERVE" => "Sylvan", "TOWN_ACADEMY" => "Academy", "TOWN_FORTRESS" => "Fortress",
        "TOWN_DUNGEON" => "Dungeon", "TOWN_INFERNO" => "Inferno", "TOWN_NECROMANCY" => "Necropolis", "TOWN_STRONGHOLD" => "Stronghold",
        _ => "Neutral",
    };
}
