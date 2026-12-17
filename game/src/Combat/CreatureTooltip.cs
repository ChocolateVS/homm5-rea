using Godot;
using H5.Combat;
using H5.Core.Ui;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The small creature tooltip shown on a right-clicked stack (exe 00575430 → 00573dd0): the
/// TOOLTIPS_HOLDER window holding the creature info gathering (UI/Tooltips/CreatureInfo/CommonInfo,
/// filled by exe 00572be0) or, on every third right-click, the active-effects gathering
/// (CreatureEffects, exe 00574790; fan manual p.304), followed by the current hover prediction.
/// Gathering windows stack their visible children top to bottom over a tiled background.
/// </summary>
public partial class CreatureTooltip : Control
{
    const string Dir = "UI/Tooltips/CreatureInfo/";
    const float Width = 250f;

    readonly UiScreen _screen;
    readonly UiWindow _root;

    CreatureTooltip(string xdb)
    {
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = 60;
        _screen = new UiScreen(xdb) { AnchorRight = 0, AnchorBottom = 0, Size = new Vector2(Width, 600) };
        _root = _screen.Root;
        AddChild(_screen);
    }

    // Related texts keep their spaces (separators are " /" and " -"); only line ends are dropped.
    static string Text(UiWindow w, string name) =>
        w.RelatedTexts.TryGetValue(name, out var p) ? (UiResources.Instance.Text(p) ?? "").TrimEnd('\r', '\n') : "";

    /// <summary>Builds the tooltip for <paramref name="variant"/> = right-click count mod 3.</summary>
    public static CreatureTooltip Build(Battle b, Unit u, int variant, string? predictionMarkup)
    {
        var t = new CreatureTooltip(Dir + (variant == 2 ? "CreatureEffects.(WindowGathering).xdb" : "CommonInfo.(WindowGathering).xdb"));
        t.Fill(b, u, variant == 2);
        t.Prediction = predictionMarkup;
        return t;
    }

    string? Prediction;

    /// <summary>The UI scale the window was laid out with (screen pixels per virtual pixel).</summary>
    public float UiScale => _screen.UiScale;

    /// <summary>
    /// The same CommonInfo window over an SCreatureInfoTooltip built outside combat (004bd5d0, converter 00575590 →
    /// 00575430): a stack of <paramref name="count"/> <paramref name="creatureId"/> with no hero — the creature's own
    /// attack, defence, damage, health (shown as health / health, +0x5c = +0x60), speed, initiative, shots and mana.
    /// </summary>
    public static CreatureTooltip? BuildStack(string creatureId, int count) => BuildStack(creatureId, count, null);

    /// <summary>
    /// The same with the record's getter values (004bd5d0 with a hero: <c>Adventure.StackInfoValues</c>) in place of the
    /// creature's own attack, defence, damage, health, initiative and speed, coloured against the creature's own.
    /// </summary>
    public static CreatureTooltip? BuildStack(string creatureId, int count,
        (int Attack, int Defence, int MinDamage, int MaxDamage, int Health, int Initiative, int Speed)? values,
        (int Morale, int Luck)? moraleLuck = null)
    {
        if (Game.Instance.Db.Creatures.GetValueOrDefault(creatureId) is not { } def) return null;
        var t = new CreatureTooltip(Dir + "CommonInfo.(WindowGathering).xdb");
        string name = CombatLogText.Escape(def.Name is { Length: > 0 } n ? n : creatureId);
        var nameTpl = (UiResources.Instance.Text(Dir + "creature_name.txt") ?? "<value=name>").Trim();
        foreach (var nv in t._screen.FindAll("NameTextView")) nv.SetText(nameTpl.Replace("<value=name>", $"{name} ({count})"));
        // The converter 00572be0 colours each value (record +0x4c..) against the record's base block (+0x18..), the
        // creature's own values (00b62230): attack, defence, damage, hit points, speed (+0x30 / +0x64) and initiative;
        // shots (+0x6c) and mana (+0x78) are shown against themselves.
        var v = values ?? (def.Attack, def.Defence, def.MinDamage, def.MaxDamage, def.Health, (int)def.Initiative, def.Speed);
        t.Row("Attack", def.Attack, v.Attack);
        t.Row("Defense", def.Defence, v.Defence);
        t.Row("Damage", def.MinDamage, v.MinDamage, "Separator2", def.MaxDamage, v.MaxDamage);
        t.Row("Hitpoints", def.Health, v.Health, "Separator1", def.Health, v.Health);
        t.Row("Speed", def.Speed, v.Speed);
        t.Row("Initiative", (int)def.Initiative, v.Initiative);
        if (def.Shots > 0) t.Row("ShootsLeft", def.Shots, def.Shots); else t.Row("ShootsLeft", -1, -1);
        if (def.SpellPoints > 0) t.Row("Mana", def.SpellPoints, def.SpellPoints, "Separator1", def.SpellPoints, def.SpellPoints); else t.Row("Mana", -1, -1);
        // +0x70 / +0x74 (004ba9d0 / 004ba970) against the record's base +0x3c / +0x40, as the info screen's slots 6 / 7.
        t.Row("Morale", 0, moraleLuck?.Morale ?? 0);
        t.Row("Luck", 0, moraleLuck?.Luck ?? 0);
        t.Hide("Range");
        t.Hide("RagePointsInfo"); t.Hide("RagePointsInfoTextView");
        t.Hide("SkillChainInfo");
        t.Hide("MiniArtifactInfo");
        t.Hide("status");
        var abilities = def.Abilities.Select(a => Game.Instance.Db.Abilities.GetValueOrDefault(a)?.Name).Where(x => !string.IsNullOrEmpty(x)).ToList();
        if (abilities.Count > 0 && t._screen.Find("Abilities") is { } ab)
        {
            string sep = Text(t._root, "Separator3") is { Length: > 0 } s3 ? s3 : ",";
            ab.SetText((UiResources.Instance.Text(Dir + "abilities.txt") ?? "<value=abilities>").Trim()
                .Replace("<value=abilities>", CombatLogText.Escape(string.Join(sep + " ", abilities))));
        }
        else t.Hide("Abilities");
        return t;
    }

    /// <summary>
    /// An army slot's clicking tooltip as the swap / transformer / altar screens give it (006b7c80 over 004bd5d0 →
    /// IWindow vf 0x74 on the slot's first window; cleared, vf 0x74(0), on an empty slot): the slot stack's
    /// SCreatureInfoTooltip with the army owner's values (<paramref name="hero"/> = the army's hero, <paramref name="town"/>
    /// = the town for a town garrison without one, both null for a map garrison or caravan).
    /// </summary>
    public static void SetArmySlot(Control node, System.Func<H5.Adventure.Engine.Adventure?> game, System.Func<H5.Adventure.State.Stack?[]?> army,
        int slot, System.Func<H5.Adventure.State.HeroState?> hero, System.Func<H5.Adventure.State.TownState?>? town = null) =>
        ClickingTooltip.Set(node, () =>
        {
            if (army() is not { } a || slot >= a.Length || a[slot] is not { Count: > 0 } st) return null;
            if (game() is not { } g) return BuildStack(st.Creature, st.Count);
            var h = hero();
            return BuildStack(st.Creature, st.Count, g.StackInfoValues(st, h), g.StackInfoMoraleLuck(a, slot, h, h == null ? town?.Invoke() : null));
        });

    /// <summary>
    /// The same CommonInfo window over a war machine's info record (004bd7b0, <c>Adventure.WarMachineInfoValues</c>):
    /// the name line is the record's name alone (+0xc, 00572be0 sets it as is — no count); each value is coloured
    /// against the base block 00b62290 gives (attack, defence and damage 0, the record's health and initiative, speed
    /// 0); shots shown when the record has any (base +0x38), mana absent (base +0x44 = 0); morale against 0, luck 0;
    /// the record has no abilities.
    /// </summary>
    public static CreatureTooltip BuildWarMachine(string machineId,
        (int Attack, int Defence, int MinDamage, int MaxDamage, int Health, int BaseHealth, int Initiative, int BaseInitiative, int Shots, int Morale) v)
    {
        var t = new CreatureTooltip(Dir + "CommonInfo.(WindowGathering).xdb");
        string name = CombatLogText.Escape(CombatLogText.WarMachineName(machineId) ?? machineId);
        var nameTpl = (UiResources.Instance.Text(Dir + "creature_name.txt") ?? "<value=name>").Trim();
        foreach (var nv in t._screen.FindAll("NameTextView")) nv.SetText(nameTpl.Replace("<value=name>", name));
        t.Row("Attack", 0, v.Attack);
        t.Row("Defense", 0, v.Defence);
        t.Row("Damage", 0, v.MinDamage, "Separator2", 0, v.MaxDamage);
        t.Row("Hitpoints", v.BaseHealth, v.Health, "Separator1", v.BaseHealth, v.Health);
        t.Row("Speed", 0, 0);
        t.Row("Initiative", v.BaseInitiative, v.Initiative);
        if (v.Shots != 0) t.Row("ShootsLeft", v.Shots, v.Shots); else t.Row("ShootsLeft", -1, -1);
        t.Row("Mana", -1, -1);
        t.Row("Morale", 0, v.Morale);
        t.Row("Luck", 0, 0);
        t.Hide("Range");
        t.Hide("RagePointsInfo"); t.Hide("RagePointsInfoTextView");
        t.Hide("SkillChainInfo");
        t.Hide("MiniArtifactInfo");
        t.Hide("status");
        t.Hide("Abilities");
        return t;
    }

    void Fill(Battle b, Unit u, bool effects)
    {
        var def = Game.Instance.Db.Creatures.GetValueOrDefault(u.CreatureId);
        string name = CombatLogText.Escape(def?.Name is { Length: > 0 } n ? n : CombatLogText.WarMachineName(u.CreatureId) ?? u.Name);
        // creature_name.txt: "<tooltip_title><center><value=name>"; the count is part of the name line.
        var nameTpl = (UiResources.Instance.Text(Dir + "creature_name.txt") ?? "<value=name>").Trim();
        foreach (var nv in _screen.FindAll("NameTextView")) nv.SetText(nameTpl.Replace("<value=name>", $"{name} ({u.Count})"));
        if (effects) { FillEffects(u); return; }

        var (minD, maxD) = b.DamageRangeOf(u);
        int mana = u.Mana, maxMana = u.MaxMana;
        // Rows in exe order: value(s) shown coloured against the base, -1 = absent ("-").
        Row("Attack", u.BaseAttack, b.AttackOf(u));
        Row("Defense", u.BaseDefence, b.DefenceOf(u));
        Row("Damage", u.BaseMinDamage, (int)Math.Round(minD), "Separator2", u.BaseMaxDamage, (int)Math.Round(maxD));
        Row("Hitpoints", u.MaxHealthCache, u.TopHealth, "Separator1", u.MaxHealthCache, u.MaxHealthCache);
        Row("Speed", u.BaseSpeed, b.SpeedOf(u));
        Row("Initiative", (int)Math.Round((double)u.BaseInitiative), (int)Math.Round(b.InitiativeOf(u)));
        if (u.MaxShots > 0) Row("ShootsLeft", u.Shots, u.Shots); else Row("ShootsLeft", -1, -1);
        if (maxMana > 0) Row("Mana", mana, mana, "Separator1", maxMana, maxMana); else Row("Mana", -1, -1);
        Row("Morale", 0, b.MoraleOf(u));
        Row("Luck", 0, b.LuckOf(u));
        Hide("Range");
        Hide("RagePointsInfo"); Hide("RagePointsInfoTextView");
        Hide("SkillChainInfo");
        Hide("MiniArtifactInfo");
        Hide("status");
        var abilities = u.Abilities.Select(a => Game.Instance.Db.Abilities.GetValueOrDefault(a)?.Name).Where(x => !string.IsNullOrEmpty(x)).ToList();
        if (abilities.Count > 0 && _screen.Find("Abilities") is { } ab)
        {
            string sep = Text(_root, "Separator3") is { Length: > 0 } s3 ? s3 : ",";
            ab.SetText((UiResources.Instance.Text(Dir + "abilities.txt") ?? "<value=abilities>").Trim()
                .Replace("<value=abilities>", CombatLogText.Escape(string.Join(sep + " ", abilities))));
        }
        else Hide("Abilities");
    }

    /// <summary>Exe 00572880: AttrName + AttrValue (current coloured against base [, separator, second value]).</summary>
    void Row(string row, int base1, int cur1, string? separator = null, int base2 = -1, int cur2 = -1)
    {
        if (_screen.Find(row) is not { } r) return;
        string nameTpl = (UiResources.Instance.Text(Dir + "attributename.txt") ?? "<value=attr_name>").Trim();
        string valueTpl = (UiResources.Instance.Text(Dir + "attributevalue.txt") ?? "").Trim();
        r.Screen?.Find($"{row}/AttrName")?.SetText(nameTpl.Replace("<value=attr_name>", Text(_root, row)));
        string Color(int b, int c) => c > b ? Text(_root, "RaisedAttributeColor") : c < b ? Text(_root, "LowedAttributeColor") : "";
        string value;
        if (base1 == -1 && cur1 == -1)
            value = valueTpl.Replace("<value=val_min_color>", "").Replace("<value=val_min>", Text(_root, "AbsentAttribute"))
                            .Replace("<value=separator>", "").Replace("<value=val_max_color>", "").Replace("<value=val_max>", "");
        else
            value = valueTpl.Replace("<value=val_min_color>", Color(base1, cur1)).Replace("<value=val_min>", cur1.ToString())
                            .Replace("<value=separator>", cur2 == -1 || separator == null ? "" : Text(_root, separator))
                            .Replace("<value=val_max_color>", cur2 == -1 ? "" : Color(base2, cur2))
                            .Replace("<value=val_max>", cur2 == -1 ? "" : cur2.ToString());
        r.Screen?.Find($"{row}/AttrValue")?.SetText(value);
    }

    void FillEffects(Unit u)
    {
        var list = u.Effects.ToList();
        if (list.Count == 0) { Hide("Effects0"); return; }
        Hide("NoActiveEffects");
        // Effect rows (EffectText with effect_text.txt): name in friendly/hostile colour and the
        // remaining duration ("Turns: x/y" in initiative-10 turns, "Permanent" otherwise).
        string tpl = (UiResources.Instance.Text(Dir + "effect_text.txt") ?? "<value=name><br><value=duration>").Trim();
        string turnsTpl = (UiResources.Instance.Text(Dir + "turns-duration.txt") ?? "Turns: <value=val>/<value=maxval>").Trim();
        string perm = (UiResources.Instance.Text(Dir + "effect_permanent_text.txt") ?? "Permanent").Trim();
        var lines = list.Select(e =>
        {
            string nm = Game.Instance.Db.Spells.GetValueOrDefault(e.Id)?.Name is { Length: > 0 } sn ? sn : e.Id;
            string dur = e.Remaining > 0 && e.Remaining < 1e6 ? turnsTpl.Replace("<value=val>", Math.Ceiling(e.Remaining).ToString()).Replace("<value=maxval>", Math.Ceiling(e.Duration > 0 && e.Duration < 1e6 ? Math.Max(e.Duration, e.Remaining) : e.Remaining).ToString()) : perm;
            string color = e.Positive ? Text(_root, "FriendlyEffectColor") : Text(_root, "NonFriendlyEffectColor");
            return tpl.Replace("<value=color>", color).Replace("<value=name>", CombatLogText.Escape(nm))
                      .Replace("<value=duration>", dur).Replace("<value=addition>", "");
        });
        if (_screen.Find("EffectText") is { } et) et.SetText(string.Join("<br>", lines));
    }

    /// <summary>Hides a window for both drawing and the gathering layout.</summary>
    void Hide(string name)
    {
        foreach (var n in _screen.FindAll(name)) { n.Visible = false; n.Window.Visible = false; }
    }

    /// <summary>Lays the gathering out (UiLayout stacks visible rows) and sizes the tooltip to it.</summary>
    public override void _Ready()
    {
        _screen.Relayout();
        float s = _screen.UiScale;
        float h = _root.Rect.H;
        _screen.Size = new Vector2(Width, h) * s;
        Size = _screen.Size;
        // The prediction goes under the creature info as a stock text tooltip (exe FUN_00573dd0 gathers the
        // "CreatureInfo" and "Prediction" windows; FUN_005751b0 builds the latter as a text tooltip).
        if (Prediction != null)
        {
            StockTooltip.EnsureInit();
            var tip = StockTooltip.Build(Prediction, s);
            tip.Position = new Vector2(0, Size.Y);
            AddChild(tip);
            Size = new Vector2(Math.Max(Size.X, tip.CustomMinimumSize.X), Size.Y + tip.CustomMinimumSize.Y);
        }
    }
}
