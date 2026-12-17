using Godot;
using H5.Adventure.State;
using H5.Core.Data;
using H5.Core.Xdb;
using H5Reborn.Ui;

namespace H5Reborn.Adventure;

/// <summary>
/// Modal boxes built from the original UI/CommonBoxes windows (UIGameRoot ids
/// N_BOX0P/N_BOX0P2/N_BOX2P_WINDOW_ID) and the level-up box (UI/LevelUPBox).
/// Each is centred over the adventure screen with an input blocker behind it.
/// </summary>
public static partial class AdvDialogs
{
    public const string Box0p = "UI/CommonBoxes/box0p_windowsimple.xdb";
    public const string Box0p2 = "UI/CommonBoxes/box0p2_windowsimple.xdb";
    public const string Box2p = "UI/CommonBoxes/Box2p_WindowSimple.xdb";
    /// <summary>N_BOX2P2_WINDOW_ID (box type 3): the two-choice box with a Cancel button.</summary>
    public const string Box2p2 = "UI/CommonBoxes/box2p2_windowsimple.xdb";
    public const string LevelUpBox = "UI/LevelUPBox/LevelUpBox.(WindowSimple).xdb";

    /// <summary>Hosts a box window: blocker + centred UiScreen. Returns the screen.</summary>
    static UiScreen Open(Control parent, string window, Action<Control> registerClose)
    {
        var blocker = new Control { Name = "Modal", AnchorRight = 1, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Stop };
        var screen = new UiScreen(window);
        var size = new Vector2(screen.Root.Rect.W, screen.Root.Rect.H);
        screen.AnchorRight = 0;
        screen.AnchorBottom = 0;
        screen.Size = size;
        blocker.AddChild(screen);
        parent.AddChild(blocker);
        void Center() => screen.Position = ((blocker.Size - size * screen.UiScale) * 0.5f).Floor(); // the box is drawn at the interface scale
        blocker.Resized += Center;
        Callable.From(Center).CallDeferred();
        registerClose(blocker);
        // MsgText (ResizeOnTextSet) is the item of the ScrollableText container: long messages scroll with its bar.
        if (screen.Find("MsgText") is { } msg && screen.Find("ScrollableText") is UiScrollableContainer area)
        {
            area.AddItem(msg);
            // 00675960 (text, case 2): after the text is set, the box shows its TextScroll slider (+0x130, vf 0x44) only
            // when the text view (+0x128) is taller than the text container (+0x12c): rect height (vf 0xd4, bottom − top)
            // of the container < that of the text view.
            area.RangeUpdated += () =>
            {
                if (area.ScrollBar is { } bar)
                    bar.Visible = bar.Window.Visible = area.Window.Rect.H < msg.Window.Rect.H;
            };
        }
        return screen;
    }

    static void SetFace(UiScreen s, string node, Texture2D? tex)
    {
        if (s.Find(node) is not { } face || tex == null) return;
        face.AddChild(new TextureRect
        {
            Texture = tex, AnchorRight = 1, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        });
    }

    /// <summary>
    /// The picture a box opened the standard way gets (00679150 → 00677d80): a question (+0x138) shows UIGameRoot
    /// ID_CONFIRM_ICO, else a warning (its fourth argument) ID_WARNING_ICO, else ID_MESSAGE_ICO. Callers that pass a picture
    /// of their own go through 00679380 / 006ad750 instead (00675cf0 with the given texture).
    /// </summary>
    public static Texture2D? DefaultIcon(bool question, bool warning = false) =>
        UiResources.Instance.Texture(UiGameRoot.Texture(question ? "ID_CONFIRM_ICO" : warning ? "ID_WARNING_ICO" : "ID_MESSAGE_ICO"));

    /// <summary>A message with an OK button; with no <paramref name="face"/> it shows the standard message (or warning) icon.</summary>
    public static void Message(Control parent, string title, string text, Texture2D? face, Action? onClose = null, bool warning = false,
        string? header = null, string? titleTooltip = null, string? faceTooltip = null)
    {
        Control? blocker = null;
        var s = Open(parent, Box0p, b => blocker = b);
        s.Find("Title")?.SetText($"<h3_header><center>{title}");
        // 00675960(1, …): the header goes to the box's header element when it has one (+0x124).
        if (header != null) s.Find("HeaderMain")?.SetText($"<center>{header}");
        s.Find("MsgText")?.SetValue("text", text);
        SetFace(s, "Face", face ?? DefaultIcon(false, warning));
        // 00675910: the title's tooltip; the picture's own tooltip (vf 0x68 on +0x11c) where the caller sets one.
        if (titleTooltip != null) s.Find("Title")?.SetTooltip(titleTooltip);
        if (faceTooltip != null) s.Find("Face")?.SetTooltip(faceTooltip);
        EnableButtons(s, "ButtonOk");
        bool closed = false;
        void Close() { if (closed) return; closed = true; blocker?.QueueFree(); onClose?.Invoke(); }
        s.Bus.On("confirm", Close);
        Bind(s, Close, Close);
    }

    /// <summary>
    /// A question box. The exe's question helpers (00677d80 / 00677e40) open N_BOX0P2 as box type 4 (00676290):
    /// the data's OK / Cancel at the foot of the 650x681 box; Yes / No (types 6 and 7) sit mid-box and are not used here.
    /// </summary>
    public static void YesNo(Control parent, string title, string text, Texture2D? face, Action<bool> answer) =>
        YesNo(parent, title, text, face, answer, null);

    /// <summary>A yes / no box whose Escape key runs <paramref name="escape"/> instead of "no" when given.</summary>
    public static void YesNo(Control parent, string title, string text, Texture2D? face, Action<bool> answer, Action? escape,
        Resources? cost = null, Purse? purse = null)
    {
        Control? blocker = null;
        var s = Open(parent, Box0p2, b => blocker = b);
        EnableButtons(s, "ButtonOk", "ButtonCancel");
        s.Find("Title")?.SetText($"<h3_header><center>{title}");
        s.Find("MsgText")?.SetValue("text", text);
        if (cost is { } c) AddMoney(s, c, purse);
        // 00677d80: a question box with no picture of its own shows ID_CONFIRM_ICO.
        SetFace(s, "Face", face ?? DefaultIcon(true));
        bool closed = false;
        void Done(bool yes) { if (closed) return; closed = true; blocker?.QueueFree(); answer(yes); }
        s.Bus.On("confirm", () => Done(true));
        s.Bus.On("cancel", () => Done(false));
        Bind(s, () => Done(true), escape == null ? () => Done(false) : () => { if (closed) return; closed = true; blocker?.QueueFree(); escape(); });
    }

    /// <summary>Pick one of two options (left/right buttons with icon and caption), then OK. Returns the box.</summary>
    public static UiScreen Choose2(Control parent, string title, string text, Texture2D? face,
        (Texture2D? Icon, string Text) left, (Texture2D? Icon, string Text) right, Action<int> picked, string? header = null,
        bool choicesEnabled = true, bool okEnabled = false, (string? Title, string? Left, string? Right) tooltips = default,
        int initial = -1, Action? escape = null, string box = Box2p, bool leftEnabled = true, Resources? cost = null, Purse? purse = null)
    {
        Control? blocker = null;
        var s = Open(parent, box, b => blocker = b);
        s.Find("Title")?.SetText($"<h3_header><center>{title}");
        if (header != null) s.Find("HeaderMain")?.SetText($"<center>{header}");
        s.Find("MsgText")?.SetValue("text", text);
        if (cost is { } c) AddMoney(s, c, purse);
        SetFace(s, "Face", face);
        var lb = s.Find("ButtonLeft");
        var rb = s.Find("ButtonRight");
        var ok = s.Find("ButtonOk");
        SetFace(s, "ButtonLeft/Icon", left.Icon);
        SetFace(s, "ButtonRight/Icon", right.Icon);
        s.Find("ButtonLeft/Text")?.SetText($"<body>{left.Text}");
        s.Find("ButtonRight/Text")?.SetText($"<body>{right.Text}");
        // Box2p (base 00676de0): both choices enabled and unpressed, OK disabled until one is picked.
        // Picking (00675f60 left / 00675eb0 right) presses that side, releases the other and enables OK;
        // picking the side already chosen confirms, as do left_force / right_force (double click, 006760c0 / 00676010).
        EnableButtons(s, "ButtonLeft", "ButtonRight");
        // Callers may disable both choices and enable OK up front (CTreeOfKnowledgeBox 006ac530 via 00675760);
        // OK then closes with no choice (-1).
        if (!choicesEnabled) { if (lb != null) lb.Enabled = false; if (rb != null) rb.Enabled = false; }
        // 00675760(0, x): the join box disables its left choice when the price cannot be paid (006ad9e0).
        if (!leftEnabled && lb != null) lb.Enabled = false;
        if (ok != null) ok.Enabled = okEnabled;
        if (tooltips.Title != null) s.Find("Title")?.SetTooltip(tooltips.Title);
        if (tooltips.Left != null) lb?.SetTooltip(tooltips.Left);
        if (tooltips.Right != null) rb?.SetTooltip(tooltips.Right);
        int choice = -1;
        bool closed = false;
        void Done() { if (closed || (choice < 0 && !okEnabled)) return; closed = true; blocker?.QueueFree(); picked(choice); }
        void Pick(int c)
        {
            if (choice == c) { Done(); return; }
            choice = c;
            lb?.SetState(c == 0 ? 1 : 0);
            rb?.SetState(c == 1 ? 1 : 0);
            if (ok != null) ok.Enabled = true;
        }
        s.Bus.On("left", () => Pick(0));
        s.Bus.On("right", () => Pick(1));
        s.Bus.On("left_force", () => { choice = 0; Done(); });
        s.Bus.On("right_force", () => { choice = 1; Done(); });
        s.Bus.On("confirm", Done);
        if (box == Box2p2)
        {
            // Type 3 also shows ButtonCancel (00675760(3, 1)): it, and Esc, close the box with no choice (-1).
            void Cancel() { if (closed) return; closed = true; blocker?.QueueFree(); picked(-1); }
            EnableButtons(s, "ButtonCancel");
            s.Bus.On("cancel", Cancel);
            Bind(s, Done, Cancel);
        }
        else Bind(s, Done, escape == null ? Done : () => { if (closed) return; closed = true; blocker?.QueueFree(); escape(); });
        // H5Reborn callers may preselect a side (the startup target prompt); the exe's boxes always start unpicked.
        if (initial is 0 or 1 && choicesEnabled) Pick(initial);
        return s;
    }

    /// <summary>
    /// A clicking tooltip creator on a box window (00675d30: the Face window's vf 0x74 ← 006b7c80 = NUI::CClickingTooltipCreator
    /// 006b7a90): the window built by <paramref name="build"/> is shown while the right button is held on <paramref name="node"/>.
    /// </summary>
    public static void HoldTooltip(Control node, Func<Control?> build)
    {
        Control? shown = null;
        node.MouseFilter = Control.MouseFilterEnum.Stop;
        void Drop() { shown?.QueueFree(); shown = null; }
        node.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right } mb) return;
            Drop();
            if (!mb.Pressed || build() is not { } c) return;
            var host = node.GetTree().Root;
            var mouse = host.GetViewport().GetMousePosition();
            // A press not from the mouse over the window (dev runs) anchors at the window's centre.
            if (!node.GetGlobalRect().HasPoint(mouse)) mouse = node.GetGlobalRect().GetCenter();
            var holder = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 100, Modulate = new Color(1, 1, 1, 0) };
            holder.AddChild(c);
            host.AddChild(holder);
            shown = holder;
            Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(c) || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return;
                var size = c is UiScreen ui ? new Vector2(ui.Root.Rect.W, ui.Root.Rect.H) * ui.UiScale
                    : c.Size.X > 0 ? c.Size : c.GetCombinedMinimumSize();
                float s = c is UiScreen cs ? cs.UiScale : node is UiNode un && un.Screen is { } ns ? ns.UiScale : 1f;
                // Placed by the manager from the window's rect (006b7630 → 00885cb0), see TooltipManager.PlaceByWindow.
                holder.Position = TooltipManager.PlaceByWindow(node, size, mouse, s);
                holder.Modulate = Colors.White;
            }).CallDeferred();
        };
        node.MouseExited += Drop;
        node.TreeExiting += Drop;
    }

    /// <summary>
    /// 006ae0d0 / 006ad9e0 end with the box's vf 0x8c (00a515b0: add a child window) over UIGameRoot <paramref name="id"/>
    /// (TUTORIAL_HINT_FLEE_UNIQUE_ID / TUTORIAL_HINT_JOIN_UNIQUE_ID): an empty, zero-sized WindowSimple that only a tutorial
    /// script's hints (NTutorialScript, ActivateTutorialHint) point at; no stock map or script refers to it, so nothing is drawn.
    /// </summary>
    public static void AddTutorialHintMarker(UiScreen box, string id) =>
        box.AddChild(new Control { Name = id, MouseFilter = Control.MouseFilterEnum.Ignore, Size = Vector2.Zero });

    /// <summary>
    /// The level-up box: the gained attribute, up to two skills and two perks to choose from. <paramref name="relearn"/>:
    /// the Memory Mentor's relearn offer (00597d70 at 005984f2 opens 006aa110 → 006a8f50 with level −1 and the hero's
    /// vf 0x348 offer; the level-up path at 00598622 passes vf 0x2f0, the new level).
    /// </summary>
    public static void LevelUp(Control parent, HeroState hero, LevelUpOffer offer, Action<int> picked, bool relearn = false)
    {
        Control? blocker = null;
        var s = Open(parent, LevelUpBox, b => blocker = b);
        var db = Game.Instance.Db;
        // The box's own related texts (FUN_00a50e00 on the window: LevelUpBox relatedTexts).
        static string? BoxText(string name) => UiGameRoot.RelatedTextAt("UI/LevelUPBox/texts.(WindowRelatedTexts).xdb", name)
            ?? UiGameRoot.RelatedText("N_LEVEL_UP_WINDOW_ID", name);
        // 006a8f50 with level −1: level_up_header takes the related text relearning_header (window vf 0xb8) and the
        // tooltip relearning_header_tooltip (vf 0x68).
        if (relearn && s.Find("level_up_header") is { } header)
        {
            if (BoxText("relearning_header") is { } ht) header.SetText(ht);
            if (BoxText("relearning_header_tooltip") is { } tt) header.SetTooltip(tt);
        }
        // 006a8f50: Who = the box's related text "levelup" ("relearning" at level −1) with name, level and profession
        // (class name); SkillBack shows the gained attribute's UI/HeroAttributes entry (DescriptionFileRef as
        // heroattribute, Texture on Face_1); at level −1 SkillBack is hidden (vf 0x44(0)).
        if (s.Find("Who") is { } who)
        {
            string key = relearn ? "relearning" : "levelup";
            who.SetText(BoxText(key) ?? UiResources.Instance.Text($"UI/LevelUPBox/{key}.txt") ?? "");
            who.SetValue("name", hero.Name);
            who.SetValue("level", relearn ? "-1" : offer.NewLevel.ToString());
            who.SetValue("profession", Hero.HeroScreen.ClassName(hero.Class));
        }
        SetFace(s, "Face", HeroFace(hero));
        if (relearn) s.Find("SkillBack")?.Hide();
        else
        {
            var (attrText, attrIcon) = HeroAttribute(offer.Attribute);
            s.Find("SkillBack/Skill")?.SetValue("heroattribute", attrText);
            SetFace(s, "SkillBack/Face_1", attrIcon);
        }
        // Options are numbered skills first, then perks, as ChooseLevelUpCmd expects.
        var options = new List<(string Name, Texture2D? Icon)>();
        foreach (var sk in offer.Skills)
            options.Add((SkillName(sk.SkillId, (int)sk.Mastery), SkillIcon(sk.SkillId, (int)sk.Mastery)));
        foreach (var p in offer.Perks)
            options.Add((SkillName(p, 1), SkillIcon(p, 1)));
        string[] slots = { "Skill1", "Skill2", "Skill3", "Skill4" };
        // Skills go in the left column, perks in the right one.
        var slotOf = new List<int>();
        for (int i = 0; i < offer.Skills.Count && i < 2; i++) slotOf.Add(i);
        for (int i = 0; i < offer.Perks.Count && i < 2; i++) slotOf.Add(2 + i);
        int choice = 0;
        for (int k = 0; k < 4; k++)
        {
            int opt = slotOf.IndexOf(k);
            var btn = s.Find(slots[k]);
            if (btn == null) continue;
            btn.Visible = opt >= 0;
            if (opt < 0) continue;
            (btn.FindChild("Choose", true, false) as UiNode)?.SetValue("heroskill", options[opt].Name);
            if (btn.FindChild("FaceSkill", true, false) is Control icon && options[opt].Icon != null)
                icon.AddChild(new TextureRect { Texture = options[opt].Icon, AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore });
            // 006a8f50: each choice gets a hero skill tooltip (SHeroSkillTooltip) shown while right-clicked.
            var tip = opt < offer.Skills.Count ? (offer.Skills[opt].SkillId, (int)offer.Skills[opt].Mastery) : (offer.Perks[opt - offer.Skills.Count], 1);
            HeroSkillTooltip.Attach(btn, () => (tip.Item1, tip.Item2, hero));
            int captured = opt;
            s.Bus.On($"skill_{k + 1}", () =>
            {
                choice = captured;
                for (int j = 0; j < 4; j++) s.Find(slots[j])?.SetState(slotOf.IndexOf(j) == captured ? 1 : 0);
            });
        }
        for (int j = 0; j < 4; j++) s.Find(slots[j])?.SetState(slotOf.IndexOf(j) == 0 ? 1 : 0);
        bool closed = false;
        void Done() { if (closed) return; closed = true; blocker?.QueueFree(); picked(options.Count == 0 ? 0 : choice); }
        s.Bus.On("MB_Button_Ok", Done);
        Bind(s, Done, Done);
    }

    /// <summary>
    /// 00675730: a window added to the box's text container (+0x12c, the ScrollableText) as the next item after the
    /// message (container vf 8(window, 0), then vf 0xc): the money strip of 007808c0 (cost against the purse), as the
    /// question box 0077f340 and the choose-upgrade box 00787490 do.
    /// </summary>
    static void AddMoney(UiScreen s, Resources cost, Purse? purse)
    {
        if (s.Find("ScrollableText") is not UiScrollableContainer area) return;
        if (MoneyStrip.Create(s, s.Root, cost, purse) is { } strip) area.AddItem(strip);
    }

    /// <summary>
    /// The CommonBoxes data ships its OK / Cancel / left / right buttons disabled (`Enabled` false, e.g.
    /// Box0p/ButtonOk); the box code enables the ones it uses (window vfunc +0x3c = 00b95010 → 00a50e90, which
    /// sets the enabled flag; the two-choice box checks it through +0x40 in 00676120 / 006760c0 / 00676010).
    /// </summary>
    static void EnableButtons(UiScreen s, params string[] names)
    {
        foreach (var n in names)
            if (s.Find(n) is { } b) b.Enabled = true;
    }

    /// <summary>Enter confirms, Escape cancels (input_a2.cfg confirm_action / close_window).</summary>
    static void Bind(UiScreen s, Action ok, Action cancel)
    {
        var keys = new KeyCatcher(ok, cancel) { Name = "Keys" };
        s.AddChild(keys);
    }

    sealed partial class KeyCatcher(Action ok, Action cancel) : Node
    {
        public override void _UnhandledInput(InputEvent e)
        {
            // The box actions guard against closing twice themselves.
            if (e is not InputEventKey { Pressed: true, Echo: false } k) return;
            if (k.Keycode is Key.Enter or Key.KpEnter) { GetViewport().SetInputAsHandled(); ok(); }
            else if (k.Keycode == Key.Escape) { GetViewport().SetInputAsHandled(); cancel(); }
        }
    }

    // ---------------------------------------------------------------- text and icons

    /// <summary>UI/HeroAttributes/HeroAttributes.(UIHeroAttributes).xdb entry of a level-up attribute: description text and icon.</summary>
    static (string Text, Texture2D? Icon) HeroAttribute(string attr)
    {
        const string table = "UI/HeroAttributes/HeroAttributes.(UIHeroAttributes).xdb";
        var key = attr switch { "Attack" => "HERO_ATTRIB_OFFENCE", "Defence" => "HERO_ATTRIB_DEFENCE", "SpellPower" => "HERO_ATTRIB_SPELLPOWER", "Knowledge" => "HERO_ATTRIB_KNOWLEDGE", _ => "" };
        var item = Game.Instance.Fs.Exists(table)
            ? Game.Instance.Xdb.Load(table).Root?.Element("attributes")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("Attribute") == key)
            : null;
        if (item == null) return ($"+1 {AttributeName(attr)}", null);
        var text = Game.Instance.Xdb.ReadText((string?)item.Element("DescriptionFileRef")?.Attribute("href"), table) ?? "";
        var tex = (string?)item.Element("Texture")?.Attribute("href");
        return (text.Trim(), string.IsNullOrEmpty(tex) ? null : Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(tex, table).Path));
    }

    public static string AttributeName(string a) => a switch
    {
        "STAT_ATTACK" or "ATTACK" => "Attack",
        "STAT_DEFENCE" or "DEFENCE" => "Defense",
        "STAT_SPELL_POWER" or "SPELL_POWER" or "SPELLPOWER" => "Spell Power",
        "STAT_KNOWLEDGE" or "KNOWLEDGE" => "Knowledge",
        _ => a.Replace("STAT_", "").Replace('_', ' ').ToLowerInvariant(),
    };

    const string SkillsTable = "GameMechanics/RefTables/Skills.xdb";

    static System.Xml.Linq.XElement? SkillItem(string id) =>
        Game.Instance.Xdb.Load(SkillsTable).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == id)?.Element("obj");

    /// <summary>Skill name at a mastery level ("Advanced Logistics"): Skills.xdb NameFileRef[level − 1].</summary>
    public static string SkillName(string id, int level)
    {
        var names = SkillItem(id)?.Element("NameFileRef")?.Elements("Item").ToList();
        if (names is { Count: > 0 })
        {
            var href = (string?)names[Math.Clamp(level - 1, 0, names.Count - 1)].Attribute("href");
            if (UiResources.Instance.Text(href) is { Length: > 0 } t) return UiResources.StripMarkup(t).Trim();
        }
        return Game.Instance.Db.Skills.TryGetValue(id, out var def) && def.Name.Length > 0 ? def.Name : id;
    }

    /// <summary>The skill's name list entry (Skills.xdb NameFileRef, record +0x30) at <paramref name="index"/>, "" outside it —
    /// the announcements' tooltip (00b5771c, 00b04f90).</summary>
    public static string SkillNameAt(string id, int index)
    {
        var names = SkillItem(id)?.Element("NameFileRef")?.Elements("Item").ToList();
        if (names == null || index < 0 || index >= names.Count) return "";
        return UiResources.Instance.Text((string?)names[index].Attribute("href")) is { Length: > 0 } t ? UiResources.StripMarkup(t).Trim() : "";
    }

    /// <summary>The spell's icon (Spell record +0x5c Texture, 00a351a0).</summary>
    public static Texture2D? SpellIcon(H5.Core.Data.SpellDef spell)
    {
        var icon = (string?)Game.Instance.Xdb.Load(spell.SourcePath).Root?.Element("Texture")?.Attribute("href");
        return string.IsNullOrEmpty(icon) ? null : Game.Instance.LoadTexture(XdbRef.Parse(icon, spell.SourcePath).Path);
    }

    public static Texture2D? HeroFace(HeroState h)
    {
        if (!Game.Instance.Heroes.TryGetValue(h.DefId, out var def) || !Game.Instance.Fs.Exists(def.SourcePath)) return null;
        var root = Game.Instance.Xdb.Load(def.SourcePath).Root!;
        var href = (string?)root.Element("FaceTexture")?.Attribute("href");
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(XdbRef.Parse(href, def.SourcePath).Path);
    }

    /// <summary>Skill/perk icon from Skills.xdb: Texture items are indexed by mastery (item 0 is empty for skills).</summary>
    public static Texture2D? SkillIcon(string id, int level)
    {
        var textures = SkillItem(id)?.Element("Texture")?.Elements("Item").ToList();
        if (textures is not { Count: > 0 }) return null;
        var href = (string?)textures[Math.Clamp(level, 0, textures.Count - 1)].Attribute("href");
        if (string.IsNullOrEmpty(href)) href = textures.Select(t => (string?)t.Attribute("href")).FirstOrDefault(h => !string.IsNullOrEmpty(h));
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(XdbRef.Parse(href, SkillsTable).Path);
    }
}
