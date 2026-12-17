using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;
using H5Reborn.Town;
using H5Reborn.Ui;

namespace H5Reborn.Adventure;

/// <summary>Shared plumbing of the full-screen map-building windows opened while a hero visits the object.</summary>
public abstract partial class MapBuildingScreen : Control
{
    protected readonly AdventureScreen Adv;
    protected readonly UiScreen Ui;
    protected readonly int HeroId;
    protected readonly int Object;

    protected MapBuildingScreen(AdventureScreen adv, string screenXdb, int heroId, int obj)
    {
        Adv = adv;
        HeroId = heroId;
        Object = obj;
        Name = GetType().Name;
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
        Ui = new UiScreen(screenXdb);
        AddChild(Ui);
        foreach (var msg in new[] { "close", "cancel", "close_window", "timeout_forced_close" })
            Ui.Bus.On(msg, Close);
    }

    protected HeroState Hero => Adv.Session.S.Hero(HeroId)!;
    protected PlayerState Me => Adv.Session.S.Players.First(p => p.Index == Hero.Owner);

    protected bool Apply(AdvCommand cmd)
    {
        var r = Adv.Session.Apply(cmd with { Player = Me.Index });
        if (!r.Ok) AdvDialogs.Message(this, Adv.ObjectTitle(Object), Capitalise(r.Error ?? "Not possible."), null);
        Refresh();
        Adv.Hud.Refresh();
        return r.Ok;
    }

    static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..] + ".";

    public virtual void Refresh() { if (Ui.Find("resource-bar") != null) TownUi.SetResourceBar(Ui, Me, Adv.Session.Game); }

    public override void _Ready() => Refresh();

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Keycode: Key.Escape or Key.Enter or Key.KpEnter })
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
    }

    protected void Close() => QueueFree();

    /// <summary>"1250 Gold, 2 Crystal" in resource order, or "free".</summary>
    public static string CostText(Resources c)
    {
        int[] v = { c.Wood, c.Ore, c.Mercury, c.Crystal, c.Sulfur, c.Gem, c.Gold };
        var parts = new[] { 6, 0, 1, 2, 3, 4, 5 }.Where(i => v[i] > 0).Select(i => $"{v[i]} {AdvTexts.ResourceName(i)}").ToList();
        return parts.Count == 0 ? "0" : string.Join(", ", parts);
    }
}

/// <summary>
/// Hill Fort (UI/FortHill, H5_Game.exe controller 006d4790 → screen 006d5520): the visiting hero's seven stacks. Each
/// stack's state (006d4950 over Adventure.HillFortSlotState: 0 upgrade, 1 regrade, 2 not affordable, 3 impossible,
/// 4 empty) sets its button (006d40c0): 0 → state "normal"; 1 → "regrade"; 2 → "red" ("regradered" for an upgraded
/// creature); 3 → disabled ("normal" / "regrade"); 4 → hidden. Tooltip (006d41f0): action_tooltip_&lt;button state&gt;
/// from UI/FortHill/Texts, plus no_upgrades / no_regrades when impossible, and the cost for states 0..2.
/// Click (006d65c0, by button state): normal → upgrade (006d4c10: a chooser only when both upgrades are possible and
/// affordable, else the one possible upgrade at once, no confirmation, FORTHILL_UPGRADE_CREATURES_SOUND); regrade →
/// 006d5000 (the single possible regrade at once); red / regradered → FORTHILL_NO_RESOURCES_SOUND.
/// </summary>
public sealed partial class HillFortScreen : MapBuildingScreen
{
    const string Texts = "UI/FortHill/Texts/";
    static readonly string[] ActionTexts = { "CAN_UPGRADE", "NO_RESOURCES", "ALREADY_UPGRADED", "CAN_REGRADE", "NO_RESOURCES" };
    UiScreen? _choose;
    public HillFortScreen(AdventureScreen adv, int heroId, int hillFort) : base(adv, "UI/FortHill.(WindowScreen).xdb", heroId, hillFort)
    {
        Ui.Bus.On("CloseFortHill", Close);
        Ui.SetVisible("FortHill/creaturesholder", true);
        for (int i = 0; i < H5.Adventure.State.Army.Slots; i++)
        {
            int slot = i;
            if (Ui.Find($"FortHill/creaturesholder/creature{i + 1}/button") is { } b) b.Clicked += _ => Click(slot, b.State);
        }
    }

    public override void _Ready()
    {
        base._Ready();
        // Dev: H5_HILLFORT_CHOICE=<slot> opens that stack's choose-upgrade item (screenshots).
        if (int.TryParse(System.Environment.GetEnvironmentVariable("H5_HILLFORT_CHOICE"), out int dev))
            Callable.From(() => OpenChoice(dev)).CallDeferred();
    }

    H5.Adventure.Map.MapObject Fort => Adv.Session.Map.Objects[Object];

    static bool IsUpgraded(string creature) => Game.Instance.Db.Creatures.TryGetValue(creature, out var cd) && cd.Upgrade;

    public override void Refresh()
    {
        base.Refresh();
        var h = Hero;
        Ui.Find("FortHill/HeroName")?.SetValue("heroname", h.Name);
        TownUi.SetPicture(Ui.Find("FortHill/HeroIcon"), TownUi.HeroFace(h, large: false));
        var game = Adv.Session.Game;
        for (int i = 0; i < H5.Adventure.State.Army.Slots; i++)
        {
            var s = h.Army[i];
            var icon = Ui.Find($"FortHill/creaturesholder/creature{i + 1}/icon");
            if (icon != null) icon.Visible = s is { Count: > 0 };
            TownUi.SetPicture(icon, s is { Count: > 0 } ? TownUi.CreatureIcon(s.Creature) : null);
            (icon?.FindChild("Text", false, false) as UiNode)?.SetValue("NumberOfCreatures", s?.Count.ToString() ?? "");
            // 006d41f0 (at 006d43ed): the stack's icon gets its creature record (004bd5d0) as the clicking tooltip.
            if (icon != null) H5Reborn.Combat.CreatureTooltip.SetArmySlot(icon, () => game, () => Hero.Army, i, () => Hero);
            if (Ui.Find($"FortHill/creaturesholder/creature{i + 1}/button") is not { } b) continue;
            var (status, upgrade, cost) = game.HillFortSlotState(Fort, Me, s);
            bool upgraded = s != null && IsUpgraded(s.Creature);
            b.Visible = status != 4;
            if (status == 4) continue;
            int state = status switch { 0 => 0, 1 => 3, 2 => upgraded ? 4 : 1, _ => upgraded ? 3 : 0 };
            b.Enabled = status != 3;
            b.SetState(state);
            var tip = TownUi.Text(Texts + ActionTexts[state] + ".txt", "");
            if (status == 3) tip += TownUi.Text(Texts + (upgraded ? "NO_REGRADES" : "NO_UPGRADES") + ".txt", "");
            if (status <= 2)
            {
                var (target, _) = game.UpgradeQuote(s!.Creature, upgrade, s.Count, true);
                string name = target != null && Game.Instance.Db.Creatures.TryGetValue(target, out var td) ? td.Name : "";
                tip += $"<br>{name}<br>{TownUi.Text("UI/HavenTraining/ArmyHolder/Creature/training_cost.txt", "Training cost:")} {CostText(cost)}";
            }
            b.SetTooltip(tip);
        }
    }

    void Click(int slot, int state)
    {
        var s = Hero.Army[slot];
        if (s is not { Count: > 0 }) return;
        var game = Adv.Session.Game;
        switch (state)
        {
            case 0:
            {
                // 006d4c10: 00afa3d0 (possible and affordable) for upgrades 1 and 2.
                bool u1 = game.HillFortOptionStatus(Fort, Me, s, 1, out _) == 0, u2 = game.HillFortOptionStatus(Fort, Me, s, 2, out _) == 0;
                if (u1 && u2) OpenChoice(slot);
                else if (u1 || u2) Upgrade(slot, u1 ? 1 : 2);
                break;
            }
            case 3:
            {
                // 006d5000: 00afa4f0 for regrades 1 and 2; exactly one must hold.
                bool r1 = game.HillFortOptionStatus(Fort, Me, s, 1, out _) == 1, r2 = game.HillFortOptionStatus(Fort, Me, s, 2, out _) == 1;
                if (r1 != r2) Upgrade(slot, r1 ? 1 : 2);
                break;
            }
            case 1 or 4:
                Audio.AudioSystem.PlayNamed("FORTHILL_NO_RESOURCES_SOUND");
                break;
        }
    }

    void Upgrade(int slot, int upgrade)
    {
        if (Apply(new UpgradeCreatureCmd(HeroId, -1, slot, upgrade, Object)))
            Audio.AudioSystem.PlayNamed("FORTHILL_UPGRADE_CREATURES_SOUND");
    }

    void OpenChoice(int slot)
    {
        _choose?.QueueFree();
        _choose = null;
        var s = Hero.Army[slot];
        if (s is not { Count: > 0 } || Ui.Find($"FortHill/creaturesholder/creature{slot + 1}") is not { } cell) return;
        var game = Adv.Session.Game;
        _choose = UpgradeChooser.Open(this, cell, game, Me, s.Creature, s.Count, hillFort: true,
            target => game.HillFortCanUpgrade(Fort, s.Creature, Game.Instance.Db.Creatures[s.Creature].Upgrades.IndexOf(target) + 1), upgrade =>
        {
            // The pop-up plays the upgrade sound itself (0065f7e0).
            _choose = null;
            Apply(new UpgradeCreatureCmd(HeroId, -1, slot, upgrade, Object));
        }, Ui.Find("FortHill"));
    }

    public override void _GuiInput(InputEvent e)
    {
        // A click beside the pop-up item dismisses it.
        if (_choose != null && e is InputEventMouseButton { Pressed: true }) { _choose.QueueFree(); _choose = null; }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        // The pop-up takes Esc first (its own "esc_pressed" reaction, 0065fb60).
        if (_choose != null && e is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            _choose.QueueFree();
            _choose = null;
            return;
        }
        base._UnhandledInput(e);
    }
}

/// <summary>War Machine Factory (UI/BuyWarMachine): the three machines at their standard prices.</summary>
public sealed partial class WarMachineFactoryScreen : MapBuildingScreen
{
    static readonly string[] Machines = { "WAR_MACHINE_BALLISTA", "WAR_MACHINE_FIRST_AID_TENT", "WAR_MACHINE_AMMO_CART" };
    int _choice;

    public WarMachineFactoryScreen(AdventureScreen adv, int heroId, int factory) : base(adv, "UI/BuyWarMachine.(WindowScreen).xdb", heroId, factory)
    {
        Ui.Bus.On("choice_click", (_, src) => { if (src?.Name.ToString() is { } n && n.StartsWith("Choice_")) { _choice = n[^1] - '0'; Refresh(); } });
        Ui.Bus.On("buy_war_machine", () =>
        {
            if (Apply(new BuyFactoryWarMachineCmd(HeroId, Object, Machines[_choice]))) Audio.AudioSystem.PlayNamed("BUY_WAR_MACHINE_SOUND");
        });
    }

    public override void Refresh()
    {
        base.Refresh();
        var db = Game.Instance.Db;
        Ui.Find("MainHeaderText")?.SetValue("Value", Adv.ObjectTitle(Object));
        for (int i = 0; i < Machines.Length; i++)
        {
            TownUi.SetPicture(Ui.Find($"Choice_{i}/Icon"), TownUi.CreatureIcon(Machines[i]));
            int price = db.WarMachines.TryGetValue(Machines[i], out var wm) ? wm.Cost.Gold : 0;
            Ui.Find($"Price_{i}")?.SetText($"<center><value_value>{price}");
            Ui.Find($"Choice_{i}")?.SetState(i == _choice && (Ui.Find($"Choice_{i}")?.Window.ButtonStates.Count ?? 0) > 1 ? 1 : 0);
        }
        var (name, desc) = BlacksmithScreen.MachineTexts(Machines[_choice]);
        Ui.Find("DescriptionHeader")?.SetValue("Value", name);
        Ui.Find("DescriptionText")?.SetValue("Value", UiResources.StripMarkup(desc));
    }
}

/// <summary>
/// The choose-upgrade pop-up (exe class built by 00660460 / set up by 0065fb60 from ID_CHOOSE_UPGRADE_WINDOW, shared by
/// the town's upgrade screen 00661b40 and the Hill Fort 006d4c10): the stock item
/// (UI/UpgradeCreatures/AlternativeUpgrade/ChooseUpgradeItem) over the stack with its normal and alternative upgrade.
/// A click on an upgrade's icon (0065f9b0) or its button (0065f7e0) sends the upgrade command at once — no
/// confirmation — plays FORTHILL_UPGRADE_CREATURES_SOUND and closes; a click anywhere else (0065f4d0) or Esc closes.
/// The buttons carry the related text T_UPGRADE_BUTTON, the icons the cost tooltip (the exe's Haven training tooltip
/// window with `training_cost`; ours as text). ChooseCreatureMain dims the caller's window behind the item.
/// </summary>
public static class UpgradeChooser
{
    public static UiScreen Open(Control host, Control cell, H5.Adventure.Engine.Adventure game, PlayerState me, string creature, int count,
        bool hillFort, Func<string, bool> allowed, Action<int> confirmed, Control? dimmed = null)
    {
        var choose = new UiScreen("UI/UpgradeCreatures/AlternativeUpgrade/ChooseUpgradeItem.(WindowSimple).xdb");
        if (dimmed != null && Game.Instance.LoadTexture($"UI/UpgradeCreatures/AlternativeUpgrade/{(hillFort ? "ChooseCreatureUpgrade2" : "ChooseCreatureUpgrade")}.(Texture).xdb") is { } maskTex)
        {
            // 0065fb60 (00660334..0066041c): ChooseCreatureMain takes the caller window's rect (vf 0xd0 → vf 0x58), the
            // related texture the caller names (the fort: SMALL_BACKGROUND, the town: BIG_BACKGROUND — black masks in
            // the shape of those windows) and the colour ftol(clamp(upgrade_creatures_fade_value, 0, 1) · 255) on all
            // four channels (vf 0x11c); the console value's default is 0.618 (00f37f04) → 157: the window is dimmed.
            var mask = new TextureRect
            {
                Name = "ChooseCreatureMain", Texture = maskTex, MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = true,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Keep,
                Modulate = new Color(1, 1, 1, 157 / 255f),
            };
            host.AddChild(mask);
            mask.GlobalPosition = dimmed.GlobalPosition;
            mask.Size = dimmed.Size;
            mask.Scale = dimmed.GetGlobalTransform().Scale;
            choose.TreeExiting += () => { if (GodotObject.IsInstanceValid(mask)) mask.QueueFree(); };
        }
        host.AddChild(choose);
        // The item pops up over the stack it upgrades (authored at 0,0).
        if (choose.NodeOf(choose.Root) is { } item)
            item.GlobalPosition = cell.GlobalPosition + new Vector2((cell.Size.X - item.Size.X) / 2, -item.Size.Y) * cell.GetGlobalTransform().Scale;
        string[] icons = { "norm_upg_icon", "alt_upg_icon" }, buttons = { "upg_button", "alt_upg_button" };
        string buttonTip = TownUi.Text("UI/UpgradeCreatures/AlternativeUpgrade/TCreatureUpgButton.txt", "");
        string costLabel = TownUi.Text("UI/HavenTraining/ArmyHolder/Creature/training_cost.txt", "Training cost:");
        for (int u = 1; u <= 2; u++)
        {
            var (target, cost) = game.UpgradeQuote(creature, u, count, hillFort);
            var icon = choose.Find(icons[u - 1]);
            TownUi.SetPicture(icon, target != null ? TownUi.CreatureIcon(target) : null);
            var b = choose.Find(buttons[u - 1]);
            bool can = target != null && allowed(target) && me.Purse.CanAfford(cost);
            if (b != null) { b.Enabled = can; b.SetTooltip(buttonTip); }
            if (target == null) continue;
            string name = Game.Instance.Db.Creatures.TryGetValue(target, out var td) ? td.Name : target;
            icon?.SetTooltip($"{name}<br>{costLabel} {MapBuildingScreen.CostText(cost)}");
            // 0065fb60 (at 00660291 / 006602df): each upgrade's icon (+0x108 / +0x10c) also gets the creature record of
            // the upgraded stack (004bd5d0 over the item's +0x128..+0x130) as its clicking tooltip. GAP: those three
            // record arguments (army / hero / week) are not traced — the upgraded creature's own values are shown.
            string upgraded = target;
            if (icon != null) H5Reborn.Ui.ClickingTooltip.Set(icon, () => H5Reborn.Combat.CreatureTooltip.BuildStack(upgraded, count));
            int upgrade = u;
            void Choose()
            {
                choose.QueueFree();
                confirmed(upgrade);
                Audio.AudioSystem.PlayNamed("FORTHILL_UPGRADE_CREATURES_SOUND");
            }
            if (b != null) b.Clicked += _ => Choose();
            if (icon != null && can)
            {
                icon.MouseFilter = Control.MouseFilterEnum.Stop;
                icon.GuiInput += e =>
                {
                    if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) { icon.AcceptEvent(); Choose(); }
                };
            }
        }
        return choose;
    }
}

/// <summary>The map's Artifact Merchant wagon (BUILDING_BLACK_MARKET): UI/BuyArtefact for the visiting hero.</summary>
public sealed partial class BlackMarketScreen : MapBuildingScreen
{
    readonly ArtifactMerchantController _merchant;

    public BlackMarketScreen(AdventureScreen adv, int heroId, int market) : base(adv, "UI/BuyArtefact.(WindowScreen).xdb", heroId, market)
    {
        _merchant = new ArtifactMerchantController(Ui, adv.Session, () => Me, () => Hero, market, () => adv.Hud.Refresh(),
            text => AdvDialogs.Message(this, adv.ObjectTitle(market), text, null));
    }

    public override void Refresh()
    {
        base.Refresh();
        _merchant?.Refresh();
    }
}

/// <summary>
/// The Seer Hut box (UI/SeerHut/Main, exe 006f09b0 / fill 006f0000): the quest's caption and description, the quest
/// item (006ef730) and the reward (006efb10) with the ID_SEER_HUT related *_FORMAT texts. Mode 1 (quest not taken):
/// Accept takes it. Mode 2 (taken, not fulfilled): Accept closes. Mode 3 (fulfilled): Complete Quest and Cancel
/// replace Accept (SetVisible on mode == 3).
/// </summary>
public static class SeerHutBox
{
    const string Texts = "ID_SEER_HUT";

    static string Fmt(string key, string desc, int number)
    {
        var t = UiGameRoot.RelatedText(Texts, key) ?? "";
        // 006efb10 inserts <value=number> only when it is positive.
        return t.Replace("<value=desc>", desc).Replace("<value=number>", number > 0 ? number.ToString() : "");
    }

    static readonly string[] ResourceFiles = { "Wood", "Ore", "Mercury", "Crystals", "Sulfur", "Gems", "Gold" };

    static Texture2D? ResourceIcon(int r) => Game.Instance.LoadTexture($"Textures/AdventureScreen/Resources/{ResourceFiles[Math.Clamp(r, 0, 6)]}.dds");

    static Texture2D? RootTexture(string id) => UiResources.Instance.Texture(UiGameRoot.Texture(id));

    public static void Open(AdventureScreen adv, Control layer, HeroState hero, int hut, bool offer, Action closed)
    {
        var game = adv.Session.Game;
        var o = adv.Session.Map.Objects[hut];
        var q = o.Quest!;
        int human = adv.Session.Human.Index;
        if (game.SeerHutAlternateBox(human, hut))
        {
            // A failed quest (hut vf 0x1c = 4): the alternate window 006f0d20 / 006ef3f0 — the common message box (Box0p,
            // 00676290(2)) with ID_SEER_HUT's TITLE_TEXT, the hero's picture (vf 0x294(3)), QUEST_FORMAT with the quest's
            // caption and description, OK enabled; OK (or Enter / Esc, the button's reactions) runs the box mode's
            // callback (006ef1b0): accept in mode 1, Complete in modes 2 / 3.
            string text = (UiGameRoot.RelatedText(Texts, "QUEST_FORMAT") ?? "")
                .Replace("<value=caption>", q.Objective.Caption ?? "").Replace("<value=desc>", q.Description ?? "");
            // 006ef4fb..006ef53c: the picture (+0x11c) gets the hero's name (vf 0x268) as its tooltip (vf 0x68);
            // 006ef6c5..006ef6f4: title_tooltip of the same text table as the title's tooltip (00675910).
            AdvDialogs.Message(layer, UiGameRoot.RelatedText(Texts, "TITLE_TEXT") ?? "", text, TownUi.HeroFace(hero), titleTooltip: UiGameRoot.RelatedText(Texts, "title_tooltip"),
                faceTooltip: hero.Name, onClose: () =>
            {
                var r = offer
                    ? adv.Session.Apply(new AcceptSeerQuestCmd(hero.Id, hut) { Player = human })
                    : adv.Session.Apply(new CompleteSeerQuestCmd(hero.Id, hut) { Player = human });
                if (!r.Ok) GD.PushWarning($"[H5] seer hut (failed quest): {r.Error}");
                adv.Hud.Refresh();
                closed();
            });
            return;
        }
        // Centred over a modal blocker, like the stock message boxes (AdvDialogs).
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.35f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Stop };
        var box = new UiScreen("UI/SeerHut/Main.(WindowSimple).xdb");
        var size = new Vector2(box.Root.Rect.W, box.Root.Rect.H);
        box.AnchorRight = 0;
        box.AnchorBottom = 0;
        box.Size = size;
        dim.AddChild(box);
        layer.AddChild(dim);
        void Center() => box.Position = ((dim.Size - size * box.UiScale) * 0.5f).Floor(); // the box is drawn at the interface scale
        dim.Resized += Center;
        Callable.From(Center).CallDeferred();
        box.Find("MainCaptionView")?.SetText($"<h1>{adv.ObjectTitle(hut)}");
        TownUi.SetPicture(box.Find("Hero"), TownUi.HeroFace(hero));
        // The description (QUEST_FORMAT with the quest caption and description) is the ResizeOnTextSet DescView,
        // the item of the DescContainer scrollable container: long texts scroll with its bar.
        if (box.Find("DescView") is { } desc)
        {
            desc.SetText((UiGameRoot.RelatedText(Texts, "QUEST_FORMAT") ?? "")
                .Replace("<value=caption>", q.Objective.Caption ?? "").Replace("<value=desc>", q.Description ?? ""));
            if (box.Find("DescContainer") is UiScrollableContainer area) area.AddItem(desc);
        }
        // The quest item (006ef730: a format per objective kind, else UNKNOWN_FORMAT with the riddle texture).
        var (kind, id, amount, name) = game.QuestRequirement(q);
        var db = Game.Instance.Db;
        string CreatureName(string c) => db.Creatures.TryGetValue(c, out var cd) ? cd.Name : c;
        (Texture2D? Icon, string Text) unknown = (RootTexture("ID_RIDDLE_CHOICE_TEXTURE"), Fmt("UNKNOWN_FORMAT", "", 0));
        (Texture2D? Icon, string Text) item = kind switch
        {
            "artifact" when id != null => (Hero.HeroScreen.ArtifactIcon(id), Fmt("ARTIFACT_FORMAT", Hero.HeroScreen.ArtifactName(id), 0)),
            "army" when id != null => (TownUi.CreatureIcon(id), Fmt("ASSEMBLEARMY_FORMAT", CreatureName(id), amount)),
            "resources" when int.TryParse(name, out int r) => (ResourceIcon(r), Fmt("RESOURCES_FORMAT", AdvTexts.ResourceName(r), amount)),
            // ADVANCE_HEROES (00b43700): the name is the level (+0x34) as text (00a48a50: swprintf L"%d"), the number the level.
            "level" => (Game.Instance.LoadTexture("UI/SeerHut/AdvanceHeroesIcon.(Texture).xdb"), Fmt("ADVANCEHERO_FORMAT", amount.ToString(), amount)),
            "neutrals" => (unknown.Icon, Fmt("NEUTRALS_FORMAT", name ?? "", 0)),
            // KILL_CREATURES (case 0x11): the condition's info 00b437a0 — the creature's name, the count (+0x34) and the
            // creature's icon (004bcca0); no creature (0089fbf0 finds none) → an empty text, no count, no icon.
            "kill" when id != null => (TownUi.CreatureIcon(id), Fmt("KILLARMY_FORMAT", CreatureName(id), amount)),
            "kill" => (unknown.Icon, Fmt("KILLARMY_FORMAT", "", 0)),
            _ => unknown,
        };
        TownUi.SetPicture(box.Find("QuestItemPanel/Item"), item.Icon);
        box.Find("QuestItemPanel/ItemDescView")?.SetText(item.Text);
        // The reward (006efb10: EXP / RESOURCE / ARTIFACT / CREATURE / SKILL, anything else UNKNOWN_FORMAT).
        int res = H5.Adventure.Engine.Adventure.ShownRewardResource(q.Resources);
        (Texture2D? Icon, string Text) reward = q.AwardType switch
        {
            "AWARD_EXPERIENCE" => (RootTexture("CHEST_EXP_TEXTURE"), Fmt("EXP_FORMAT", "", q.Experience)),
            "AWARD_RESOURCE" when res >= 0 => (ResourceIcon(res), Fmt("RESOURCES_FORMAT", AdvTexts.ResourceName(res), q.Resources[res])),
            "AWARD_ARTIFACT" when q.Artifact != null => (Hero.HeroScreen.ArtifactIcon(q.Artifact), Fmt("ARTIFACT_FORMAT", Hero.HeroScreen.ArtifactName(q.Artifact), 0)),
            "AWARD_CREATURE" when q.Creature != null => (TownUi.CreatureIcon(q.Creature), Fmt("ARMY_FORMAT", CreatureName(q.Creature), q.CreatureCount)),
            "AWARD_SKILL" when q.Skill != null => (AdvDialogs.SkillIcon(q.Skill, 1), Fmt("SKILL_FORMAT", AdvDialogs.SkillName(q.Skill, 1), 0)),
            _ => unknown,
        };
        TownUi.SetPicture(box.Find("RewardPanel/Item"), reward.Icon);
        box.Find("RewardPanel/ItemDescView")?.SetText(reward.Text);
        int mode = offer ? 1 : game.SeerQuestMet(hero, hut) ? 3 : 2;
        box.SetVisible("CompleteQuestBtn", mode == 3);
        box.SetVisible("CancelBtn", mode == 3);
        box.SetVisible("AcceptBtn", mode != 3);
        void Close() { dim.QueueFree(); closed(); }
        box.Bus.On("seer_hut_accept", () =>
        {
            if (mode == 1)
            {
                var r = adv.Session.Apply(new AcceptSeerQuestCmd(hero.Id, hut) { Player = adv.Session.Human.Index });
                if (!r.Ok) GD.PushWarning($"[H5] seer hut accept: {r.Error}");
            }
            Close();
        });
        box.Bus.On("seer_hut_cancel", Close);
        box.Bus.On("timeout_forced_close", Close);
        box.Bus.On("seer_hut_complete_quest", () =>
        {
            var r = adv.Session.Apply(new CompleteSeerQuestCmd(hero.Id, hut) { Player = adv.Session.Human.Index });
            Close();
            if (!r.Ok) adv.Message(adv.ObjectTitle(hut), r.Error ?? "");
            adv.Hud.Refresh();
        });
    }
}

/// <summary>
/// The Sphinx screen (UI/Sphinx, exe 006ebfd0; pages by 006eb640 / 006ebca0): 1 PoseRiddle (box2p: Accept /
/// Refuse, Ok), 2 Riddle (question and three answers, Ok or double click), 3 ChooseReward (gold / artifact /
/// experience). Refusing closes; a wrong answer ends the visit (the exe's battle is not built); the reward
/// page's choice is sent with the answer (<see cref="AnswerSphinxCmd"/>).
/// </summary>
public sealed partial class SphinxScreen : MapBuildingScreen
{
    const string Related = "UI/Sphinx/relatedTexts.(WindowRelatedTexts).xdb";
    const string PoseTexts = "UI/Sphinx/PoseRiddle.(WindowRelatedTexts).xdb";
    const string RewardTexts = "UI/Sphinx/ChooseReward.(WindowRelatedTexts).xdb";
    readonly PendingRiddle _riddle;
    int _page = 1, _accept, _answer = -1, _reward = -1;

    public SphinxScreen(AdventureScreen adv, int heroId, int sphinx, PendingRiddle riddle) : base(adv, "UI/Sphinx.(WindowScreen).xdb", heroId, sphinx)
    {
        _riddle = riddle;
        Ui.Bus.On("left", () => { _accept = 1; Refresh(); });
        Ui.Bus.On("right", () => { _accept = 2; Refresh(); });
        Ui.Bus.On("left_force", () => { _accept = 1; Confirm(); });
        Ui.Bus.On("right_force", () => { _accept = 2; Confirm(); });
        Ui.Bus.On("confirm", Confirm);
        Ui.Bus.On("choice_click", (_, src) => Choose(src, false));
        Ui.Bus.On("choice_double_click", (_, src) => Choose(src, true));
        Fill();
        // Dev (`--adventure-sphinx-page=2|3`): open on the riddle / reward page for screenshots.
        if (DevPage is 2 or 3) { _accept = 1; _page = DevPage; if (DevPage == 3) _answer = _riddle.Correct; }
    }

    public static int DevPage;

    void Choose(UiNode? src, bool confirm)
    {
        if (src?.Name.ToString() is not { } n || !n.StartsWith("Choice_")) return;
        int i = n[^1] - '0';
        if (_page == 2) _answer = i; else if (_page == 3) _reward = i; else return;
        if (confirm) Confirm(); else Refresh();
    }

    void Confirm()
    {
        // 006e95c0: Ok moves to the next page once the page has a selection; 006eb640 acts on the new page.
        if (_page == 1 && _accept == 0 || _page == 2 && _answer < 0 || _page == 3 && _reward < 0) return;
        _page++;
        if (_page == 2 && _accept == 2) { Close(); return; }
        if (_page == 3 && _answer != _riddle.Correct || _page == 4)
        {
            Apply(new AnswerSphinxCmd(HeroId, Object, _answer, Math.Max(0, _reward)));
            Close();
            return;
        }
        Refresh();
    }

    static Texture2D? RootTexture(string id) => UiResources.Instance.Texture(UiGameRoot.Texture(id));

    static void Icon(UiNode? host, Texture2D? tex) => TownUi.SetPicture(host, tex);

    void Fill()
    {
        // Pose page (006e9880): Face = ID_SPHINX_ICON_TEXTURE, Title = ID_SPHINX_HEADER_TEXT (T_HEADER_TOOLTIP),
        // the left/right choices with the accept/refuse textures and texts.
        Icon(Ui.Find("PoseRiddle/Face"), RootTexture("ID_SPHINX_ICON_TEXTURE"));
        Ui.Find("PoseRiddle/Title")?.SetText(UiGameRoot.RelatedTextAt(Related, "ID_SPHINX_HEADER_TEXT"));
        Ui.Find("PoseRiddle/Title")?.SetTooltip(UiGameRoot.RelatedTextAt(PoseTexts, "T_HEADER_TOOLTIP"));
        Icon(Ui.Find("PoseRiddle/ButtonLeft/Icon"), RootTexture("ID_POSE_RIDDLE_ACCEPT_TEXTURE"));
        Icon(Ui.Find("PoseRiddle/ButtonRight/Icon"), RootTexture("ID_POSE_RIDDLE_REFUSE_TEXTURE"));
        Ui.Find("PoseRiddle/ButtonLeft/Text")?.SetText(UiGameRoot.RelatedTextAt(Related, "ID_POSE_RIDDLE_ACCEPT_TEXT"));
        Ui.Find("PoseRiddle/ButtonRight/Text")?.SetText(UiGameRoot.RelatedTextAt(Related, "ID_POSE_RIDDLE_REFUSE_TEXT"));
        Ui.Find("PoseRiddle/ButtonLeft")?.SetTooltip(UiGameRoot.RelatedTextAt(PoseTexts, "T_ACCEPT_TOOLTIP"));
        Ui.Find("PoseRiddle/ButtonRight")?.SetTooltip(UiGameRoot.RelatedTextAt(PoseTexts, "T_REFUSE_TOOLTIP"));
        // Riddle page (006ea100): Sphinx icon, the question, the answers with the riddle-choice texture.
        Icon(Ui.Find("Riddle/Face"), RootTexture("ID_SPHINX_ICON_TEXTURE"));
        Ui.Find("Riddle/Description")?.SetText((UiGameRoot.RelatedTextAt(Related, "ID_RIDDLE_QUESTION_TEXT") ?? "").Replace("<value=Question>", _riddle.Question));
        var choiceText = UiResources.Instance.Text("UI/Sphinx/ChooseFrom3/Choice/Text.txt") ?? "<value=Text>";
        for (int i = 0; i < 3; i++)
        {
            Ui.Find($"Riddle/Choice_{i}/Text")?.SetText(choiceText.Replace("<value=Text>", _riddle.Answers[i]));
            Icon(Ui.Find($"Riddle/Choice_{i}/Icon"), RootTexture("ID_RIDDLE_CHOICE_TEXTURE"));
        }
        // Reward page (006ea940): Choice_0 gold, Choice_1 artifact, Choice_2 experience.
        Icon(Ui.Find("ChooseReward/Face"), RootTexture("ID_SPHINX_ICON_TEXTURE"));
        Ui.Find("ChooseReward/Description")?.SetText(UiGameRoot.RelatedTextAt(Related, "ID_CHOOSE_REWARD_DESCRIPTION_TEXT"));
        Ui.Find("ChooseReward/Choice_0/Text")?.SetText((UiGameRoot.RelatedTextAt(Related, "ID_CHOOSE_REWARD_GOLD_TEXT") ?? "").Replace("<value=Amount>", _riddle.Gold.ToString()));
        // 006eac6a: the gold row of the resource table (00ad5aa0(6)) + 0x10 — ResourcesInfo's Icon (MessageBox/rGold).
        Icon(Ui.Find("ChooseReward/Choice_0/Icon"), AdvTexts.ResourceInfoIcon(6));
        Ui.Find("ChooseReward/Choice_0")?.SetTooltip(UiGameRoot.RelatedTextAt(RewardTexts, "T_REWARD_TOOLTIP_GOLD"));
        if (_riddle.Artifact is { } art)
        {
            Ui.Find("ChooseReward/Choice_1/Text")?.SetText(choiceText.Replace("<value=Text>", H5Reborn.Hero.HeroScreen.ArtifactName(art)));
            Icon(Ui.Find("ChooseReward/Choice_1/Icon"), H5Reborn.Hero.HeroScreen.ArtifactIcon(art));
        }
        Ui.Find("ChooseReward/Choice_1")?.SetTooltip(UiGameRoot.RelatedTextAt(RewardTexts, "T_REWARD_TOOLTIP_ARTEFACT"));
        Ui.Find("ChooseReward/Choice_2/Text")?.SetText((UiGameRoot.RelatedTextAt(Related, "ID_CHOOSE_REWARD_EXPERIENCE_TEXT") ?? "").Replace("<value=Amount>", _riddle.Experience.ToString()));
        Icon(Ui.Find("ChooseReward/Choice_2/Icon"), RootTexture("CHEST_EXP_TEXTURE"));
        Ui.Find("ChooseReward/Choice_2")?.SetTooltip(UiGameRoot.RelatedTextAt(RewardTexts, "T_REWARD_TOOLTIP_EXP"));
    }

    public override void Refresh()
    {
        if (Ui == null) return;
        // 006ebca0: one page at a time.
        Ui.SetVisible("PoseRiddle", _page == 1);
        Ui.SetVisible("Riddle", _page == 2);
        Ui.SetVisible("ChooseReward", _page == 3);
        // 006eb6d0: the left/right buttons show the pose choice; Ok needs one.
        Ui.Find("PoseRiddle/ButtonLeft")?.SetState(_accept == 1 ? 1 : 0);
        Ui.Find("PoseRiddle/ButtonRight")?.SetState(_accept == 2 ? 1 : 0);
        if (Ui.Find("PoseRiddle/ButtonOk") is { } ok1) ok1.Enabled = _accept != 0;
        // 006eb8c0 / 006ebab0: the selected answer / reward is pressed; Ok needs a selection.
        for (int i = 0; i < 3; i++)
        {
            Ui.Find($"Riddle/Choice_{i}")?.SetState(i == _answer ? 1 : 0);
            Ui.Find($"ChooseReward/Choice_{i}")?.SetState(i == _reward ? 1 : 0);
        }
        if (Ui.Find("Riddle/ButtonOk") is { } ok2) ok2.Enabled = _answer is >= 0 and <= 2;
        if (Ui.Find("ChooseReward/ButtonOk") is { } ok3) ok3.Enabled = _reward is >= 0 and <= 2;
    }
}

/// <summary>
/// Garrison screen (UI/Garrison, CGarrisonDialogLogEntry → 005a5d90 case 0x1c → 006d3010): the visiting hero's army
/// (armyholder0) and the troops left in the own garrison / mine (armyholder1, "Here you can leave some of your creatures
/// in order to control the building"); a click on a stack and then on another slot moves, swaps or merges them, with
/// Shift held opens the split window (ArmySplit rules with the building as the second army); OK (confirm) closes.
/// </summary>
public sealed partial class GarrisonScreen : MapBuildingScreen
{
    /// <summary>A slot of the two rows, the dragger's item (the garrison screen's drag clients, 006d36b0 / 006d36f0).</summary>
    sealed record GSlot(int Row, int Slot, Control Node);
    readonly List<GSlot> _slots = new();
    /// <summary>
    /// The building's stacks the hero may not take (constructor 006d38b0: when the holder's vf 0x24 fails for the
    /// hero — a garrison whose army is not collectable — every stack it holds as the screen opens goes on the list at
    /// screen +0x1f0). A listed stack never leaves its slot, so the slots stand for the stack objects.
    /// </summary>
    readonly HashSet<int> _held = new();

    public GarrisonScreen(AdventureScreen adv, int heroId, int building) : base(adv, "UI/Garrison.(WindowScreen).xdb", heroId, building)
    {
        if (!adv.Session.Game.GarrisonArmyCollectable(building, Hero))
            for (int i = 0; i < H5.Adventure.State.Army.Slots; i++)
                if (Row(1)[i] is { Count: > 0 }) _held.Add(i);
        Ui.Bus.On("confirm", Close);
        for (int row = 0; row < 2; row++)
            for (int i = 0; i < H5.Adventure.State.Army.Slots; i++)
            {
                int r = row, slot = i;
                if (Ui.Find($"CreatureSwapMain/armyholder{row}/creature{i}") is { } b)
                {
                    var g = new GSlot(r, slot, b);
                    _slots.Add(g);
                    b.GuiInput += ev => { if (ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true, DoubleClick: false }) Dnd.Press(g); };
                }
                // 007b6380 (CCreatureSwapScreen slot): the stack's creature info as the icon's clicking tooltip.
                if (Ui.Find($"CreatureSwapMain/armyholder{row}/creature{i}/icon") is { } icon)
                    H5Reborn.Combat.CreatureTooltip.SetArmySlot(icon, () => Adv.Session.Game, () => Row(r), slot, () => r == 0 ? Hero : null);
            }
        Ui.Find("CreatureSwapMain/HeaderView")?.SetText("<h1><center>" + adv.ObjectTitle(building));
        Ui.Find("CreatureSwapMain/CreatureSwapView")?.SetValue("desc", TownUi.Text("UI/Garrison/ScreenDesc.txt"));
    }

    H5.Adventure.State.Stack?[] Row(int row) => row == 0 ? Hero.Army : Adv.Session.S.Obj(Object).Army;

    /// <summary>
    /// The screen's dragger (<see cref="DragNDrop{T}"/>, as the stock screens; was: click-click): a press on a stack
    /// picks it up unless it is on the held list (006d36b0, the drag filter's slot 2); the drag window is the screen's
    /// "dndicon" (when its template has one), the source's picture hidden meanwhile.
    /// </summary>
    DragNDrop<GSlot> Dnd => _dnd ??= new DragNDrop<GSlot>(this,
        g => Row(g.Row)[g.Slot] is { Count: > 0 } && !(g.Row == 1 && _held.Contains(g.Slot)),
        g =>
        {
            Refresh();
            var win = DragNDrop<GSlot>.FindWindow(g.Node, "dndicon");
            if (win != null && Row(g.Row)[g.Slot] is { Count: > 0 } st) TownUi.SetPicture(win.FindChild("icon", true, false) as Control, TownUi.CreatureIcon(st.Creature));
            return win;
        },
        (from, at) =>
        {
            var to = _slots.LastOrDefault(s => s.Node.IsVisibleInTree() && s.Node.GetGlobalRect().HasPoint(at));
            if (to == null || to == from) { Refresh(); return; }
            Drop(from.Row, from.Slot, to.Row, to.Slot);
        },
        _ => Refresh());
    DragNDrop<GSlot>? _dnd;

    void Drop(int fromRow, int fromSlot, int row, int slot)
    {
        // 006d36f0 (slot 1): onto a listed stack only its own creature is dropped (CCreature +0x1c of both).
        if (row == 1 && _held.Contains(slot) && Row(row)[slot] is { Count: > 0 } held && Row(fromRow)[fromSlot]?.Creature != held.Creature) { Refresh(); return; }
        // The garrison screen's drop (00652b70): Shift opens the split window (00587bd0), the same creature merges
        // (0061f970), anything else moves / exchanges (0061f8b0).
        var a = SideOf(fromRow, fromSlot);
        var b = SideOf(row, slot);
        if (ArmyMove.ShiftHeld) { ArmyMove.OpenSplit(this, a, b, Apply, Refresh); return; }
        if (ArmySplit.Drop(a, b) is { } cmd) Apply(cmd);
        else Refresh();
    }

    ArmySplit.Side SideOf(int row, int slot) => new(row == 0 ? HeroId : -1, row == 1 ? Object : -1, -1, slot, Row(row));

    public override void Refresh()
    {
        base.Refresh();
        TownUi.SetPicture(Ui.Find("CreatureSwapMain/heroicon0"), TownUi.HeroFace(Hero, large: false));
        for (int row = 0; row < 2; row++)
        {
            var army = Row(row);
            for (int i = 0; i < H5.Adventure.State.Army.Slots; i++)
            {
                var s = army[i];
                var icon = Ui.Find($"CreatureSwapMain/armyholder{row}/creature{i}/icon");
                if (icon == null) continue;
                icon.Visible = s is { Count: > 0 } && !(_dnd is { Dragging: true } && _dnd.Source is { } src && src.Row == row && src.Slot == i);
                TownUi.SetPicture(icon, s is { Count: > 0 } ? TownUi.CreatureIcon(s.Creature) : null);
                (icon.FindChild("NumberOfCreatures", false, false) as UiNode)?.SetValue("NumberOfCreatures", s?.Count.ToString() ?? "");
            }
        }
    }
}

/// <summary>
/// Arcane Library (UI/BuySpell, ID_BUY_SPELL_SCREEN, exe 007bb850): six SpellButton_%d with SpellPrice_%d
/// (ResourceIcon + ResourceText); spell_select (007ba820) chooses an entry, buy_spell (007bad30) sends
/// CBuySpellShopSpellCmd for it, clears the choice and plays BUY_SPELL_SOUND; the cost strip CreatureCountHolder
/// (006d7ec0) shows the chosen price against the purse.
/// </summary>
public sealed partial class SpellShopScreen : MapBuildingScreen
{
    static readonly string[] ResourceFiles = { "Wood", "Ore", "Mercury", "Crystals", "Sulfur", "Gems", "Gold" };
    int _choice = -1;

    public SpellShopScreen(AdventureScreen adv, int heroId, int shop) : base(adv, "UI/BuySpell.(WindowScreen).xdb", heroId, shop)
    {
        Ui.Bus.On("spell_select", (_, src) => { if (src?.Name.ToString() is { } n && n.StartsWith("SpellButton_")) { _choice = n[^1] - '0'; Refresh(); } });
        Ui.Bus.On("buy_spell", Buy);
    }

    string?[] Stock => Adv.Session.S.Obj(Object).ShopSpells ?? Array.Empty<string?>();

    void Buy()
    {
        if (_choice is < 0 or >= 6) return;
        // 004299b0 refuses silently (returns 0); the screen only resets the choice.
        var r = Adv.Session.Apply(new BuySpellShopSpellCmd(HeroId, Object, _choice) { Player = Me.Index });
        _choice = -1;
        if (r.Ok) Audio.AudioSystem.PlayNamed("BUY_SPELL_SOUND");
        Refresh();
        Adv.Hud.Refresh();
    }

    static Texture2D? SpellIcon(SpellDef spell)
    {
        var icon = (string?)Game.Instance.Xdb.Load(spell.SourcePath).Root?.Element("Texture")?.Attribute("href");
        return string.IsNullOrEmpty(icon) ? null : Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(icon, spell.SourcePath).Path);
    }

    public override void Refresh()
    {
        base.Refresh();
        var stock = Stock;
        for (int i = 0; i < 6; i++)
        {
            var spell = i < stock.Length && stock[i] is { } id ? Game.Instance.Db.Spell(id) : null;
            TownUi.SetPicture(Ui.Find($"SpellButton_{i}/Icon"), spell != null ? SpellIcon(spell) : null);
            if (Ui.Find($"SpellButton_{i}") is { } b)
            {
                b.Enabled = spell != null;
                // 007baea0: a stocked spell → the button's clicking tooltip is its SSpellTooltip (00865060 with no owner →
                // 006b7c80 → vf 0x74), no text tooltip is set; an empty entry clears vf 0x64 / vf 0x74 and disables (vf 0x3c(0)).
                var sid = spell?.Id;
                if (spell == null) { b.SetTooltip(null); ClickingTooltip.Set(b, null); }
                else SpellTooltip.Set(b, () => SpellTooltip.Record(sid));
                b.SetState(i == _choice && b.Window.ButtonStates.Count > 1 ? 1 : 0);
            }
            var cost = H5.Adventure.Engine.Adventure.SpellShopCost(spell);
            int[] v = { cost.Wood, cost.Ore, cost.Mercury, cost.Crystal, cost.Sulfur, cost.Gem, cost.Gold };
            int res = Array.FindIndex(v, x => x > 0);
            Ui.SetVisible($"SpellPrice_{i}", res >= 0);
            if (res >= 0)
            {
                TownUi.SetPicture(Ui.Find($"SpellPrice_{i}/ResourceIcon"), Game.Instance.LoadTexture($"Textures/AdventureScreen/Resources/{ResourceFiles[res]}.dds"));
                Ui.Find($"SpellPrice_{i}/ResourceText")?.SetText(v[res].ToString());
            }
        }
        var chosen = _choice >= 0 && _choice < stock.Length && stock[_choice] is { } c ? Game.Instance.Db.Spell(c) : null;
        var price = H5.Adventure.Engine.Adventure.SpellShopCost(chosen);
        int[] pv = { price.Wood, price.Ore, price.Mercury, price.Crystal, price.Sulfur, price.Gem, price.Gold };
        TownUi.SetCostStrip(Ui.Find("CreatureCountHolder"), chosen != null ? pv : null, Me);
        if (Ui.Find("BuyButton") is { } buy) buy.Enabled = chosen != null;
    }
}
