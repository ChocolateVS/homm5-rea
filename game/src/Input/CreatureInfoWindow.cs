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
        bool Controllable, Func<H5.Adventure.Engine.AdvCommand, bool> Apply)
    {
        /// <summary>The provider's upgrader (+0x14, IAdvMapUpgrader): a town object, or -1 for none.</summary>
        public int UpgradeTown { get; init; } = -1;
        /// <summary>The engine asked for the upgrader's checks and prices.</summary>
        public H5.Adventure.Engine.Adventure? Engine { get; init; }
        /// <summary>A hero that is not in <see cref="State"/> (the tavern offer's preview, built on a copy of the game): the
        /// stack is read from his army and its record made with him, as 006c6c70 passes the shown hero's stack in mode 1.</summary>
        public H5.Adventure.State.HeroState? Snapshot { get; init; }
    }

    /// <summary>Dev (screenshots): the last screen shown.</summary>
    public static UiScreen? Last;

    public static UiScreen? Show(Control parent, string creatureId, int count, H5.Adventure.State.HeroState? hero, ArmyContext? army = null)
    {
        if (!Game.Instance.Db.Creatures.TryGetValue(creatureId, out var def)) return null;
        var info = new UiScreen("UI/CreatureInfo.(WindowScreen).xdb") { MouseFilter = Control.MouseFilterEnum.Stop };
        info.SetVisible("upgrade_tooltip", false);
        info.SetVisible("to_left", false);
        info.SetVisible("to_right", false);
        Fill(info, "creature_info", def, count, hero, null, StackMoraleLuck(army), StackValues(army));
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
    /// Fills the CreatureInfoWindow (UI/CreatureInfo/CreatureInfoWindow) under <paramref name="root"/> for a creature:
    /// icon, name / tier / town, quantity, the parameter rows (the hero's Attack / Defence added) and the description with
    /// the abilities. Used by the info screen and by the hire screens' Creature page (UI/HireCreatures creature_info).
    /// </summary>
    /// <param name="week">
    /// The hire screens' creature page (006de3c0 → 0078e870(window, creature, …, week = +0x18c vf 0xb0) → 004bd5d0(no
    /// stack, no hero, week)): the tooltip record's values are the week-adjusted getters — attack 004bb170 (00bcdd80
    /// with flag 0: unchanged), defence 004bb2a0, damage 004bbfb0 / 004bc020 (00bcdf10), health 004bc470 (00bcdf30),
    /// initiative chop(004bc190 + 0.5f), morale 004ba9d0 (00bcdd00; Undead and Mechanical 0, Bravery at least 1), luck
    /// 004ba970 (00bcdcf0) — and 0078d1a0 colours each against the creature record's own value (the copy at +0x18..
    /// +0x40; lower red, higher green), morale (window slot 6) and luck (slot 7) included. Null: the plain record
    /// (the other openers pass their stack and hero).
    /// </param>
    /// <param name="stackMoraleLuck">
    /// The info screen of an army stack (0078a4f0 → 0078e700: the record of the stack with its hero): the record's
    /// morale (+0x70) and luck (+0x74), coloured by 0078d1a0 against the creature record's +0x3c / +0x40 like the rest.
    /// </param>
    /// <summary>The stack's morale / luck for the info screen (Adventure.StackInfoMoraleLuck), when the opener gave the army and the engine.</summary>
    static (int Morale, int Luck)? StackMoraleLuck(ArmyContext? a)
    {
        if (a?.Engine == null) return null;
        var h = a.Snapshot ?? (a.Hero >= 0 ? a.State.Hero(a.Hero) : null);
        var town = h != null || a.Hero >= 0 ? null : a.State.Town(a.Town);
        var army = h?.Army ?? town?.Garrison;
        return army == null ? null : a.Engine.StackInfoMoraleLuck(army, a.Slot, h, town);
    }

    /// <summary>The stack's getter values for the info screen (Adventure.StackInfoValues), when the opener gave the army and the engine.</summary>
    static (int Attack, int Defence, int MinDamage, int MaxDamage, int Health, int Initiative, int Speed)? StackValues(ArmyContext? a)
    {
        if (a?.Engine == null) return null;
        var h = a.Snapshot ?? (a.Hero >= 0 ? a.State.Hero(a.Hero) : null);
        var army = h?.Army ?? (a.Hero >= 0 ? null : a.State.Town(a.Town)?.Garrison);
        return army != null && a.Slot >= 0 && a.Slot < army.Length && army[a.Slot] is { } s ? a.Engine.StackInfoValues(s, h) : null;
    }

    /// <param name="stackValues">
    /// The info screen of an army stack (0078a4f0 → 0078e700 → 004bd5d0 with the stack and its hero): the record's attack,
    /// defence, damage, hit points, initiative and speed are the stat getters with the hero and the week (004bb170, 004bb2a0,
    /// 004bbfb0 / 004bc020, 004bc470, chop(004bc190 + 0.5f), 004bc0b0), coloured against the creature record's own like the rest.
    /// </param>
    public static void Fill(UiScreen info, string root, H5.Core.Data.CreatureDef def, int count, H5.Adventure.State.HeroState? hero,
        string? week = null, (int Morale, int Luck)? stackMoraleLuck = null,
        (int Attack, int Defence, int MinDamage, int MaxDamage, int Health, int Initiative, int Speed)? stackValues = null)
    {
        string creatureId = def.Id;
        if (info.Find($"{root}/icon") is { } icon && CombatIcons.Creature(creatureId, true) is { } iconPath)
            SetTex(icon, UiResources.Instance.Texture(iconPath));
        if (info.Find($"{root}/icon_definition") is { } idef)
        {
            idef.SetValue("name", CombatLogText.Escape(def.Name));
            idef.SetValue("tier", def.Tier.ToString());
            idef.SetValue("town", TownName(def.Town));
        }
        info.Find($"{root}/quantity")?.SetValue("value", count.ToString());

        int atk = def.Attack + (hero?.Attack ?? 0), dfn = def.Defence + (hero?.Defence ?? 0);
        int dmin = def.MinDamage, dmax = def.MaxDamage, hp = def.Health, ini = (int)def.Initiative;
        if (week != null)
        {
            dfn = H5.Combat.MoonWeek.Defence(def.Defence, def.Town, week);
            dmin = H5.Combat.MoonWeek.MightDamage(def.MinDamage, week);
            dmax = H5.Combat.MoonWeek.MightDamage(def.MaxDamage, week);
            hp = H5.Combat.MoonWeek.Health(def.Health, week);
            ini = (int)((float)H5.Combat.MoonWeek.Initiative(def.Initiative, def.Town, week) + 0.5f);
        }
        int spd = def.Speed;
        if (stackValues is { } sv) (atk, dfn, dmin, dmax, hp, ini, spd) = sv;
        static (string, string)[] Three(string k, int v, int b) => new[]
            { (k + "_normal", v == b ? v.ToString() : ""), (k + "_red", v < b ? v.ToString() : ""), (k + "_green", v > b ? v.ToString() : "") };
        var rows = new List<(int Slot, string Value)>
        {
            (0, Single(atk, def.Attack)),
            (1, Single(dfn, def.Defence)),
            (2, Fmt("double_value", Three("value1", dmin, def.MinDamage).Concat(Three("value2", dmax, def.MaxDamage)).ToArray())),
            (3, Single(hp, def.Health)),
            (4, Single(spd, def.Speed)),
            (5, Single(ini, (int)def.Initiative)),
        };
        if (week != null)
        {
            rows.Add((6, Single(H5.Adventure.Engine.Adventure.CreatureMorale(def, week), 0)));
            rows.Add((7, Single(H5.Adventure.Engine.Adventure.CreatureLuck(def, week), 0)));
        }
        else if (stackMoraleLuck is var (sm, sl))
        {
            rows.Add((6, Single(sm, 0)));
            rows.Add((7, Single(sl, 0)));
        }
        foreach (var (slot, value) in rows)
        {
            info.Find($"{root}/param_{slot}/name")?.SetText(UiResources.Instance.Text(InfoTexts + $"param_{slot}.txt"));
            info.Find($"{root}/param_{slot}/value")?.SetText(value);
            info.SetVisible($"{root}/param_{slot}/icon", false);
        }
        // Without a record source (a stack shown outside an army: battle results, previews) the two rows stay hidden.
        info.SetVisible($"{root}/param_6", week != null || stackMoraleLuck != null);
        info.SetVisible($"{root}/param_7", week != null || stackMoraleLuck != null);
        info.SetVisible($"{root}/param_8", def.Shots > 0);
        if (def.Shots > 0)
        {
            info.Find($"{root}/param_8/name")?.SetText(UiResources.Instance.Text(InfoTexts + "Range.txt"));
            info.Find($"{root}/param_8/value")?.SetText(Single(def.Shots, def.Shots));
            info.SetVisible($"{root}/param_8/icon", false);
        }
        if (info.Find($"{root}/description_container") is { } cont)
        {
            info.SetVisible($"{root}/description_text", false);
            var abilities = def.Abilities.Select(a => Game.Instance.Db.Abilities.GetValueOrDefault(a)?.Name).Where(x => !string.IsNullOrEmpty(x));
            var markup = (UiResources.Instance.Text("UI/CreatureInfo/CreatureInfoWindow/description_text.txt") ?? "")
                .Replace("<value=description>", CombatLogText.Escape(def.Description))
                .Replace("<value=abilities>", CombatLogText.Escape(string.Join((UiResources.Instance.Text(InfoTexts + "separator.txt") ?? ",") + " ", abilities)));
            cont.ClipContents = true;
            // A refill (the hire screen's creature page) replaces the text drawn before.
            foreach (var old in cont.GetChildren().OfType<BitmapText>()) old.QueueFree();
            cont.AddChild(new BitmapText { Markup = markup, AnchorRight = 1, AnchorBottom = 1, OffsetRight = -24 });
        }
    }

    /// <summary>
    /// The jog dial (+0x194) outside a duel (007896a0, enable states 007890e0, clicks 0078a6b0): 1 CreaturePrev /
    /// 3 CreatureNext (tooltip_creature_prev / _next), enabled while the army holds two or more stacks (provider vf
    /// 0x10 = 0078b000, 0045a320 &gt; 1); a click moves to the previous / next stack with creatures, wrapping (0078b5d0);
    /// 2 CreatureUpgrade / CreatureRegrade (<see cref="UpgradeButton"/>); 4 CreatureDismiss (tooltip_creature_dismiss), enabled when +0x1ca, the
    /// provider's vf 0x1c (0078b240 → army vf 0x18: a hero needs two stacks, a town garrison none) and not masked
    /// (+0x1a4 &amp; 4); a click asks dismiss_header / dismiss_text (00679150 type 1), Yes (answer 0 of 00788960) sends
    /// CDismissCreatureCmd (00663590) and closes the screen (00ac3590 → 00838c10); 0 exit (root 00783710
    /// ExitWithDay_n) closes it.
    /// </summary>
    static void SetUpJogDial(Control parent, UiScreen info, ArmyContext a, H5.Adventure.State.HeroState? hero)
    {
        var jog = new UiScreen("UI/Common/JogDial/JogDial.xdb", info.Bus);
        info.AddChild(jog);
        var army = a.Snapshot?.Army ?? (a.Hero >= 0 ? a.State.Hero(a.Hero)?.Army : a.State.Town(a.Town)?.Garrison);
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
        var up = UpgradeState(a);
        Set("button_2", up.Regrade ? "CreatureRegrade" : "CreatureUpgrade", null, a.Controllable && (up.CanUpgrade || up.CanRegrade));
        if (jog.Find("button_2") is { } b2) b2.TooltipFactory = () => UpgradeTooltip(up, b2.Enabled, b2.Screen?.UiScale ?? 1f);
        info.Bus.On("jd_button_2_reaction", () => UpgradeClick(parent, info, a, hero, up));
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

    /// <summary>The provider's upgrade answers for the shown stack (0078b030 / 0078b110, priced by the upgrader).</summary>
    sealed record Upgrade(bool Regrade, bool CanUpgrade, bool CanRegrade, int RegradeIndex, H5.Core.Data.Resources Cost,
        H5.Adventure.State.Purse? Purse, string Creature, int Count);

    /// <summary>
    /// 007890e0 button 2: the look is CreatureRegrade when the stack's creature is itself an upgrade (004babd0: record
    /// +0x100 BaseCreature set), else CreatureUpgrade; enabled when +0x1ca (controllable), the provider's vf 0x14 (upgrade)
    /// or vf 0x18 (regrade) answers yes, and the mask bit 8 is clear (both openers pass 1: town 00789f60, hero 006c6fcb).
    /// vf 0x14 = 0078b030: an upgrader (+0x14) and a player (+0x18), a stack whose creature has an upgrade list
    /// (004babc0 non-empty); the cost = upgrader vf 4(stack, 1, week) (the town: 004bb570 when vf 0 allows, else 0); then
    /// 00afa3d0(player, upgrader, stack, 1): the upgrader's owner is the player (its vbase vf 4 against player vf 0x2c),
    /// upgrader vf 0(stack, 1) allows it and the purse (player vf 0xd8) covers the cost (009d0500 ≥ 1). Only the first
    /// upgrade is asked. vf 0x18 = 0078b110: an upgraded creature (004babd0), ok1 / ok2 = 00afa4f0 (as above with the
    /// regrade slots vf 8 / vf 0xc) for upgrades 1 and 2; the cost of upgrade 2 − ok1 (vf 0xc); yes when either.
    /// The upgrader is the town (CAdvMapTown +0x360: <see cref="H5.Adventure.Engine.Adventure.TownCanUpgrade"/>, prices
    /// <see cref="H5.Adventure.Engine.Adventure.UpgradeQuote"/>); the player is the army's owner.
    /// </summary>
    static Upgrade UpgradeState(ArmyContext a)
    {
        var st = a.State;
        var army = a.Hero >= 0 ? st.Hero(a.Hero)?.Army : st.Town(a.Town)?.Garrison;
        var stack = army != null && a.Slot >= 0 && a.Slot < army.Length ? army[a.Slot] : null;
        var none = new H5.Core.Data.Resources(0, 0, 0, 0, 0, 0, 0);
        if (stack is not { Count: > 0 } || !Game.Instance.Db.Creatures.TryGetValue(stack.Creature, out var def))
            return new Upgrade(false, false, false, 1, none, null, "", 0);
        bool regrade = def.BaseCreature is { Length: > 0 } bc && bc != "CREATURE_UNKNOWN";   // enum 0
        int owner = a.Hero >= 0 ? st.Hero(a.Hero)?.Owner ?? -1 : st.Town(a.Town)?.Owner ?? -1;
        var player = st.Players.FirstOrDefault(p => p.Index == owner);
        var town = a.UpgradeTown != -1 ? st.Town(a.UpgradeTown) : null;
        var g = a.Engine;
        if (town == null || g == null || player == null)
            return new Upgrade(regrade, false, false, 1, none, player?.Purse, stack.Creature, stack.Count);
        bool Allowed(int i) => town.Owner == player.Index && g.TownCanUpgrade(town, stack.Creature, i);
        H5.Core.Data.Resources Price(int i) => Allowed(i) ? g.UpgradeQuote(stack.Creature, i, stack.Count, false).Cost : none;
        bool Ok(int i) => Allowed(i) && player.Purse.CanAfford(Price(i));
        if (!regrade)
        {
            if (def.Upgrades.Count == 0) return new Upgrade(false, false, false, 1, none, player.Purse, stack.Creature, stack.Count);
            return new Upgrade(false, Ok(1), false, 1, Price(1), player.Purse, stack.Creature, stack.Count);
        }
        bool ok1 = Ok(1), ok2 = Ok(2);
        int idx = ok1 ? 1 : 2;
        return new Upgrade(true, false, ok1 || ok2, idx, Price(idx), player.Purse, stack.Creature, stack.Count);
    }

    /// <summary>
    /// Button 2's tooltip, the screen's upgrade_tooltip gathering (UI/CreatureInfo/Tooltips/Upgrade, set as the button's
    /// tooltip by 007896a0 and refilled by 007890e0): labeled-money (006575b0: label = the related text upgrade_cost or
    /// regrade_cost, the money strip 007804e0 with the cost against the purse (provider vf 0x20 → player vf 0xd8); a
    /// zero cost shows "free"), the header row "regrade" or "upgrade" shown and the other hidden, and "addition" (value =
    /// the related text upgrade_disabled) shown only while the button is disabled; then the gathering's vf 0x1c.
    /// The rows' order follows the vf 0 indices (header 0, labeled-money 2; addition's index is not traced: last).
    /// </summary>
    static Control UpgradeTooltip(Upgrade u, bool enabled, float uiScale)
    {
        var screen = new UiScreen("UI/CreatureInfo/Tooltips/Upgrade.(WindowGathering).xdb")
        { AnchorRight = 0, AnchorBottom = 0, MouseFilter = Control.MouseFilterEnum.Ignore, ScaleOverride = uiScale };
        string T(string name) => UiGameRoot.RelatedTextAt(ScreenTexts, name) ?? "";
        var children = screen.Root.Children;
        var order = new List<H5.Core.Ui.UiWindow>();
        void Take(string name) { if (children.Find(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) is { } w) order.Add(w); }
        Take(u.Regrade ? "regrade" : "upgrade"); Take("labeled-money"); Take("addition");
        foreach (var c in children) if (!order.Contains(c)) order.Add(c);
        children.Clear();
        children.AddRange(order);
        void Show(string name, bool shown) { if (screen.Find(name) is { } n) n.Visible = n.Window.Visible = shown; }
        Show("regrade", u.Regrade);
        Show("upgrade", !u.Regrade);
        Show("addition", !enabled);
        screen.Find("addition")?.SetValue("value", T("upgrade_disabled"));
        if (screen.Find("labeled-money") is { } lm)
        {
            // 006575b0: vf 0 shows labeled-money (index 2) and within it label (0) and money (1).
            lm.Visible = lm.Window.Visible = true;
            foreach (var part in new[] { "label", "money" })
                if (lm.Window.Find(part) is { } pw && screen.NodeOf(pw) is { } pn) pn.Visible = pw.Visible = true;
            if (lm.Window.Find("label") is { } lw && screen.NodeOf(lw) is { } ln) ln.SetValue("label", T(u.Regrade ? "regrade_cost" : "upgrade_cost"));
            int[] cost = { u.Cost.Wood, u.Cost.Ore, u.Cost.Mercury, u.Cost.Crystal, u.Cost.Sulfur, u.Cost.Gem, u.Cost.Gold };
            string[] keys = { "wood", "ore", "mercury", "crystal", "sulfur", "gem", "gold" };
            for (int i = 0; i < keys.Length; i++)
            {
                if (lm.Window.Find(keys[i]) is not { } rw || screen.NodeOf(rw) is not { } r) continue;
                r.Visible = rw.Visible = cost[i] > 0;
                if (rw.Find("value") is { } vw && screen.NodeOf(vw) is { } v)
                {
                    bool red = u.Purse != null && u.Purse[i] < cost[i];
                    v.SetValue(red ? "valuered" : "value", cost[i].ToString());
                    v.SetValue(red ? "value" : "valuered", "");
                }
            }
            if (lm.Window.Find("Free") is { } fw && screen.NodeOf(fw) is { } free) free.Visible = fw.Visible = cost.All(c => c == 0);
        }
        screen.Size = new Vector2(1024, 768);
        screen.Relayout();
        var rect = screen.Root.Rect;
        var holder = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(rect.W, rect.H) * uiScale };
        screen.Position = new Vector2(-rect.X, -rect.Y) * uiScale;
        holder.AddChild(screen);
        return holder;
    }

    /// <summary>
    /// Button 2 click (0078a6b0 case 2 → 00788960(1)). An upgraded creature (004babd0): the question box 0077fcc0 with
    /// regrade_header / regrade_text (current_creature = the stack's creature, target_creature = upgrade 2 − ok1 of its
    /// base, 004bb6c0) and the regrade cost (provider vf 0x18) against the purse; Yes (00788960(2)) sends
    /// CRegradeCreatureCmd (00662890) with that index and plays FORTHILL_UPGRADE_CREATURES_SOUND. Otherwise 00787af0 opens
    /// the choose-upgrade box 00787490 (box type 3, N_BOX2P2): ID_CHOOSE_UPGRADE_BOX_TEXTS TITLE_TEXT / HEADER_TEXT /
    /// DESCRIPTION_TEXT, the stack's icon as the face, the price of upgrade 1 (upgrader vf 4) against the purse, the left
    /// choice = upgrade 1 and the right = upgrade 2 (004bb540(1) / (2): icon and name, 00675de0), both enabled, OK
    /// disabled until one is picked, Cancel enabled (00675760); TITLE_TOOLTIP / PICTURE_TOOLTIP. OK (007872e0): choice
    /// +0x108 = 1 (left) → CUpgradeCreatureCmd (00660680) with upgrade 1, else upgrade 2; FORTHILL_UPGRADE_CREATURES_SOUND.
    /// Both boxes add the money strip (007808c0, cost against the purse) under the text (00675730). After either command
    /// 00788960 / the box sets the screen's refresh flag (+0x24 of its updater), and the screen's step (0078a680) refills
    /// it in place from the provider (0078a4f0: the stack's new creature, 007890e0 button states); ours shows the screen
    /// again for the same slot, which gives the same content.
    /// </summary>
    static void UpgradeClick(Control parent, UiScreen info, ArmyContext a, H5.Adventure.State.HeroState? hero, Upgrade u)
    {
        if (!a.Controllable || !(u.CanUpgrade || u.CanRegrade)) return;
        string T(string name) => UiGameRoot.RelatedTextAt(ScreenTexts, name) ?? "";
        var db = Game.Instance.Db;
        string Name(string id) => db.Creatures.TryGetValue(id, out var d) ? CombatLogText.Escape(d.Name) : id;
        var def = db.Creatures[u.Creature];
        void Send(int index)
        {
            int town = a.UpgradeTown;
            var cmd = new H5.Adventure.Engine.UpgradeCreatureCmd(a.Hero, town, a.Slot, index);
            if (!a.Apply(cmd)) return;
            Audio.AudioSystem.PlayNamed("FORTHILL_UPGRADE_CREATURES_SOUND");
            var army = a.Hero >= 0 ? a.State.Hero(a.Hero)?.Army : a.State.Town(a.Town)?.Garrison;
            if (info.IsInsideTree()) info.QueueFree();
            if (army?[a.Slot] is { Count: > 0 } st) Show(parent, st.Creature, st.Count, hero, a);
        }
        if (u.Regrade)
        {
            var baseDef = db.Creatures.GetValueOrDefault(def.BaseCreature);
            string target = baseDef != null && u.RegradeIndex <= baseDef.Upgrades.Count ? baseDef.Upgrades[u.RegradeIndex - 1] : "";
            var text = T("regrade_text").Replace("<value=current_creature>", Name(u.Creature)).Replace("<value=target_creature>", Name(target));
            H5Reborn.Adventure.AdvDialogs.YesNo(info, T("regrade_header"), text, null,
                yes => { if (yes) Send(u.RegradeIndex); }, null, u.Cost, u.Purse);
            return;
        }
        const string Box = "ID_CHOOSE_UPGRADE_BOX_TEXTS";
        string B(string name) => UiGameRoot.RelatedText(Box, name) ?? "";
        (Texture2D?, string) Choice(int i) => i <= def.Upgrades.Count
            ? (CombatIcons.Creature(def.Upgrades[i - 1], true) is { } path ? UiResources.Instance.Texture(path) : null, Name(def.Upgrades[i - 1]))
            : (null, "");
        var face = CombatIcons.Creature(u.Creature, true) is { } fp ? UiResources.Instance.Texture(fp) : null;
        var box = H5Reborn.Adventure.AdvDialogs.Choose2(info, B("TITLE_TEXT"), B("DESCRIPTION_TEXT"), face,
            Choice(1), Choice(2), pick => { if (pick >= 0) Send(pick + 1); }, header: B("HEADER_TEXT"),
            tooltips: (B("TITLE_TOOLTIP"), null, null), box: H5Reborn.Adventure.AdvDialogs.Box2p2, cost: u.Cost, purse: u.Purse);
        // 00787490 (0078783a / 007878b0): each choice window's clicking tooltip (vf 0x74 ← 006b7c80) is the info record
        // 004bd5d0 of ONE creature of that upgrade (the stacks 004d89b0(upgrade, 1) the icons come from) with the
        // screen's hero (+0x14c): the CommonInfo window while the right button is held.
        for (int i = 1; i <= 2 && i <= def.Upgrades.Count; i++)
        {
            string up = def.Upgrades[i - 1];
            if (box.Find(i == 1 ? "ButtonLeft" : "ButtonRight") is not { } btn) continue;
            H5Reborn.Adventure.AdvDialogs.HoldTooltip(btn, () =>
            {
                var hero = a.Hero >= 0 ? a.State.Hero(a.Hero) : null;
                return CreatureTooltip.BuildStack(up, 1, a.Engine?.StackInfoValues(new H5.Adventure.State.Stack(up, 1), hero),
                    a.Engine != null && Game.Instance.Db.Creatures.GetValueOrDefault(up) is { } ud
                        ? H5.Adventure.Engine.Adventure.FreshStackMoraleLuck(ud, hero, a.State.MoonWeek) : null);
            });
        }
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

    static readonly Dictionary<string, string> _townNames = new();

    /// <summary>
    /// &lt;value=town&gt; of icon_definition: 0078d940 writes the text of TownTypesInfo[creature town] (00413550: record
    /// DAT_00f912a0 + 8 + town * 0x10c, its first field textType; town from 004ba910 = creature record +0x98) through
    /// 004c7430. Neutral creatures (TOWN_NO_TYPE) read no_type.txt.
    /// </summary>
    internal static string TownName(string town)
    {
        if (_townNames.TryGetValue(town, out var n)) return n;
        const string table = "GameMechanics/RefTables/TownTypesInfo.xdb";
        string name = "";
        var key = string.IsNullOrEmpty(town) ? "TOWN_NO_TYPE" : town;
        foreach (var item in Game.Instance.Xdb.Load(table).Root?.Element("objects")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
            if ((string?)item.Element("ID") == key)
                name = Game.Instance.Xdb.ReadText((string?)item.Element("obj")?.Element("textType")?.Attribute("href"), table)?.Trim() ?? "";
        return _townNames[town] = name;
    }
}
