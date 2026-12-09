using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5Reborn.Adventure;
using H5Reborn.Hero;
using H5Reborn.Ui;
using AdventureEngine = H5.Adventure.Engine.Adventure;

namespace H5Reborn.Town;

/// <summary>
/// The hero artifact pages of UI/MarketplaceAndMail (NUI::NMarketAndMail::CArtifactsSellView, vtable 00e2aa28, made by
/// 006247a0 → 00623880 / 00624490 from the screen 0062c870): sell mode at a town marketplace or a Trading Post, sacrifice
/// mode at a Sacrificial Altar (the screen's altar +0x1f0 set; 0062c870 then shows the first hero page at once and hides
/// the market and mail pages, 0062c430 / 0062c490 / 0062c530(1)).
/// <list type="bullet">
/// <item>Pages: Hero1ArtifactsWindow shows the screen's first hero, or the second when there is no first (0062c870
///   +0x1e8 / +0x1ec); Hero2ArtifactsWindow the second, only when both exist. Their bookmarks Hero1Artifacts /
///   Hero2Artifacts are shown only then (vf 0x44), tooltip TT_HERO_ARTIFACTS_SELL_BOOKMARK / _SACRIFICE_BOOKMARK with
///   hero_name; activate_hero1_artifacts / _hero2_ / activate_market (0062d320 → 0062c530 / 0062c680) switch pages, the
///   active bookmark in state 0, the others 1.</item>
/// <item>The inventory windows (006bf940, the hero screen's): slot_click (00623b60 → 00622c60 / 00622a00 / 00623750)
///   selects the artifact in the window — an empty window changes nothing; slot_dbl_click selects and presses jog-dial
///   button 2; inv_left_self / inv_right_self scroll both bag rows one column (00623a90 / 00623af0), the arrows
///   enabled while a scroll is possible (006240b0). The selection frame artifact_selection sits on the selected window
///   (00622fa0). Dragging moves artifacts on the doll / bag with CSwapMoveArtifactCmd (00623ca0 / 00623da0 → 006be3f0,
///   00624c50). On opening the first artifact found (paper doll, bag row 0, row 1: 00622340 ×3) is selected.</item>
/// <item>The jog dial: button 2 is "Buy" (sell) or "SacrificeArtifact" with TT_ARTIFACT_SELL_FORMAT (gold) /
///   TT_ARTIFACT_SACRIFICE_FORMAT (experience) while an artifact is selected, else the _SIMPLE texts; button 4 is
///   disabled with TT_MAX_UNAVAIBLE (00623160). Button 2 (00622650) asks ARTIFACT_SELL_HEADER / ARTIFACT_SELL_FORMAT
///   (gold = trunc(cost · coef)) or the sacrifice texts (experience); yes (006235e0) sends CSellArtifactInTownMarket
///   (00624d50) or CSacrificeArtifactOnAltar (00624cf0) with the slot of the selected artifact (00b4d870) and clears the
///   selection.</item>
/// <item>CreatureCountHolder (006240b0 / 00622fa0): in sell mode with a selection, the gold the sale pays
///   (floor(cost · coef + 0.5)); hidden otherwise.</item>
/// </list>
/// </summary>
public sealed class MarketArtifactsPage
{
    const string Texts = "UI/MarketplaceAndMail/Artifacts/Texts.(WindowRelatedTexts).xdb";
    static readonly string[] DollWindows = { "Helm", "Necklace", "Cirase", "Cloak", "Boots", "Weapon", "Shield", "Ring_1", "Ring_2", "Additional" };

    sealed class Page(int index, UiNode window, int heroId)
    {
        public readonly int Index = index;
        public readonly UiNode Window = window;
        public readonly int HeroId = heroId;
        public readonly int[] Scroll = new int[2];
        public int Selected = -1;                           // slot code of the selected artifact, -1 none
        public readonly List<(UiNode Node, int Window)> Slots = new();
    }

    readonly Control _host;
    readonly UiScreen _ui;
    readonly AdventureSession _session;
    readonly Func<PlayerState> _me;
    readonly int _altar;
    readonly Action _changed;
    readonly Action<bool> _showMarket;
    readonly UiScreen _jog;
    readonly List<Page> _pages = new();
    Page? _active;
    (Page Page, int Window)? _pressed;
    Vector2 _pressPos;
    TextureRect? _dragIcon;

    AdventureEngine G => _session.Game;
    bool Sacrifice => _altar >= 0;

    /// <param name="heroes">The screen's two heroes (+0x1e8, +0x1ec); either may be absent.</param>
    /// <param name="altar">The altar object (sacrifice mode), or -1 (sell mode).</param>
    /// <param name="showMarket">Shows or hides the market page and its jog dial (activate_market / a hero page).</param>
    public MarketArtifactsPage(Control host, UiScreen ui, AdventureSession session, Func<PlayerState> me, int? hero1, int? hero2,
        int altar, Action changed, Action close, Action<bool> showMarket)
    {
        _host = host;
        _ui = ui;
        _session = session;
        _me = me;
        _altar = altar;
        _changed = changed;
        _showMarket = showMarket;

        // 0062c870: Hero1 shows +0x1e8, or +0x1ec when +0x1e8 is empty; Hero2 only with both.
        var first = hero1 ?? hero2;
        var second = hero1 != null ? hero2 : null;
        if (first is { } f && ui.Find("Hero1ArtifactsWindow") is { } w1) _pages.Add(new Page(0, w1, f));
        if (second is { } s && ui.Find("Hero2ArtifactsWindow") is { } w2) _pages.Add(new Page(1, w2, s));
        ui.SetVisible("Hero1Artifacts", _pages.Count > 0);
        ui.SetVisible("Hero2Artifacts", _pages.Count > 1);

        foreach (var p in _pages)
        {
            p.Window.Visible = false;
            for (int i = 0; i < 20; i++)
            {
                if (p.Window.FindChild(i < 10 ? DollWindows[i] : $"Slot_{i - 9}", true, false) is not UiNode node) continue;
                int win = i;
                p.Slots.Add((node, win));
                node.GuiInput += e => OnSlotInput(p, win, e);
                // 00623fd0: the set manager / tracker of the page's hero (screen +0xc4, 006c0280), no owner test.
                ArtifactTooltip.Attach(node, () => ArtifactIn(p, win) is { } a ? (a, InstanceIn(p, win, a), HeroOf(p)) : (null, null, null), () => _ui.UiScale);
            }
            // The page shows the hero screen's inventory panel (Attributes) over the face block (006bf580).
            if (p.Window.FindChild("HeroInfo", true, false) is UiNode info) info.Visible = false;
            if (p.Window.FindChild("InvDragIcon", true, false) is UiNode drag) drag.Visible = false;
            // The panel's Cast button: its message is not traced on this screen (0062d320 drops it), so not shown.
            if (p.Window.FindChild("Cast", true, false) is UiNode cast) cast.Visible = false;
            if (p.Window.FindChild("artifact_selection", true, false) is UiNode sel) sel.Visible = false;
            p.Selected = FirstArtifact(p);
        }

        ui.Bus.On("activate_hero1_artifacts", () => Activate(_pages.ElementAtOrDefault(0)));
        ui.Bus.On("activate_hero2_artifacts", () => Activate(_pages.ElementAtOrDefault(1)));
        ui.Bus.On("activate_market", () => { if (!Sacrifice) Activate(null); });
        ui.Bus.On("slot_click", (_, src) => { if (Locate(src) is var (p, w)) Select(p, w); });
        ui.Bus.On("slot_dbl_click", (_, src) => { if (Locate(src) is var (p, w)) { Select(p, w); AskSell(); } });
        ui.Bus.On("inv_left_self", (_, src) => ScrollBag(PageOf(src), -1));
        ui.Bus.On("inv_right_self", (_, src) => ScrollBag(PageOf(src), +1));

        // A jog dial of the page's own (the screen's dial, reset by 00623160 for this page).
        _jog = new UiScreen("UI/Common/JogDial/JogDial.xdb");
        _jog.Visible = false;
        host.AddChild(_jog);
        SetJogButton("button_0", "Exit", "UI/Town/TTExit.txt");
        SetJogButton("button_2", Sacrifice ? "SacrificeArtifact" : "Buy", null);
        SetJogButton("button_4", "Max", null);
        foreach (var unused in new[] { "button_1", "button_3" }) _jog.SetVisible(unused, false);
        _jog.Bus.On("jd_button_0_reaction", close);
        _jog.Bus.On("jd_button_2_reaction", AskSell);

        if (Sacrifice)
        {
            // 0062c430 / 0062c490: the market and mail pages and their bookmarks are hidden.
            ui.SetVisible("MarketButton", false);
            ui.SetVisible("MailButton", false);
            ui.SetVisible("MailMainWindow", false);
            Activate(_pages.ElementAtOrDefault(0));
        }
        // 0062c870 ends with 0062c680 (no altar): the market page, its bookmark in state 0 and the hero and mail
        // bookmarks in state 1 — the state whose CommandsOnEnterState send activate_*; left in the data's state 0 a
        // hero bookmark did nothing when clicked (UI sweep).
        else Activate(null);
    }

    /// <summary>
    /// Dev (screenshot checks): H5_MARKET_ART_CLICK=give,page:0,slot:Slot_2,dbl:Helm,right,ask,sell runs in order: give =
    /// three worn and seven carried artifacts to the page heroes, page:N = the bookmark, slot:W = slot_click on window W of
    /// the shown page, right = inv_right_self, ask = jog-dial button 2 (the confirmation), sell = the confirmation's yes.
    /// </summary>
    public void DevClicks()
    {
        if (OS.GetEnvironment("H5_MARKET_ART_CLICK") is not { Length: > 0 } list) return;
        foreach (var step in list.Split(','))
        {
            var p = _active;
            if (step == "give")
                foreach (var pg in _pages)
                    if (HeroOf(pg) is { } h)
                    {
                        var arts = G.Core.Artifacts.Values.Where(a => a.CostOfGold > 0).OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
                        foreach (var a in arts.Where(a => G.ArtifactSlotType(a.Id) is 3 or 1 or 7).GroupBy(a => G.ArtifactSlotType(a.Id)).Select(gr => gr.First()))
                            if (G.DollPositionFor(h, a.Id, false) >= 0) h.Artifacts.Add(a.Id);
                        foreach (var a in arts.Skip(pg.Index * 7 + 3).Take(7)) AdventureEngine.BagAdd(h, a.Id);
                        pg.Selected = FirstArtifact(pg);
                    }
            if (step.StartsWith("page:")) Activate(_pages.ElementAtOrDefault(int.Parse(step[5..])));
            if (step.StartsWith("slot:") && p != null && p.Slots.Find(s => s.Node.Name == step[5..]) is { Node: not null } sl) Select(p, sl.Window);
            if (step == "right") ScrollBag(p, +1);
            if (step == "ask") AskSell();
            if (step == "sell" && p != null && HeroOf(p) is { } sh && p.Selected >= 0)
            {
                AdvCommand cmd = Sacrifice ? new SacrificeArtifactOnAltarCmd(sh.Id, _altar, p.Selected) : new SellArtifactCmd(sh.Id, p.Selected);
                var art = SelectedArtifact(p);
                int gold = _me().Purse[Purse.Gold], exp = (int)sh.Experience;
                var r = _session.Apply(cmd with { Player = _me().Index });
                GD.Print($"[H5] market artifact {(Sacrifice ? "sacrifice" : "sale")} {art} slot {p.Selected}: {(r.Ok ? "ok" : r.Error)}; gold {gold} → {_me().Purse[Purse.Gold]}, exp {exp} → {sh.Experience}");
                p.Selected = -1;
                _changed();
            }
            GD.Print($"[H5] market artifact dev {step}: page {_active?.Index} selected {(_active is { } a2 ? SelectedArtifact(a2) : null)}");
        }
        Refresh();
    }

    /// <summary>The hero page shown, or null for the market page.</summary>
    public bool Active => _active != null;

    /// <summary>Raised when a page of this screen is chosen (market or a hero page): the mail page hides (0062c760's peers).</summary>
    public event Action? PageActivated;

    /// <summary>The mail page was chosen (0062c760): no hero page stays visible.</summary>
    public void Leave()
    {
        _active = null;
        foreach (var p in _pages) p.Window.Visible = false;
        _jog.Visible = false;
        SetBookmark("Hero1Artifacts", false);
        SetBookmark("Hero2Artifacts", false);
    }

    HeroState? HeroOf(Page p) => _session.S.Hero(p.HeroId);

    /// <summary>0062c530 / 0062c680: one page visible, its bookmark in state 0, the others in state 1.</summary>
    void Activate(Page? page)
    {
        if (page == null && Sacrifice) return;
        PageActivated?.Invoke();
        _active = page;
        foreach (var p in _pages) p.Window.Visible = p == page;
        _jog.Visible = page != null;
        _showMarket(page == null);
        SetBookmark("MarketButton", page == null);
        SetBookmark("Hero1Artifacts", page?.Index == 0);
        SetBookmark("Hero2Artifacts", page?.Index == 1);
        SetBookmark("MailButton", false);
        Refresh();
    }

    void SetBookmark(string name, bool active)
    {
        if (_ui.Find(name) is { } b && b.Window.ButtonStates.Count > 1) b.SetState(active ? 0 : 1);
    }

    (Page, int)? Locate(Node? src)
    {
        foreach (var p in _pages)
            foreach (var (node, win) in p.Slots)
                if (node == src) return (p, win);
        return null;
    }

    Page? PageOf(Node? src) => _pages.Find(p => src != null && p.Window.IsAncestorOf(src)) ?? _active;

    int SlotCode(Page p, int win)
    {
        if (win < 10) return win;
        int row = (win - 10) / 5, col = (win - 10) % 5;
        return AdventureEngine.BagSlot(row, p.Scroll[row] + col);
    }

    string? ArtifactIn(Page p, int win) => HeroOf(p) is { } h ? G.ArtifactAtSlot(h, SlotCode(p, win)) : null;

    /// <summary>00622340 over the doll, bag row 0, bag row 1: the first artifact.</summary>
    int FirstArtifact(Page p)
    {
        if (HeroOf(p) is not { } h) return -1;
        for (int i = 0; i < 10; i++) if (G.ArtifactAtSlot(h, i) != null) return i;
        for (int r = 0; r < h.Bag.Count; r++)
            for (int c = 0; c < h.Bag[r].Count; c++)
                if (h.Bag[r][c] != null) return AdventureEngine.BagSlot(r, c);
        return -1;
    }

    ArtifactInstance? InstanceIn(Page p, int win, string art)
    {
        if (!AdventureEngine.HasInstanceSpell(art) || HeroOf(p) is not { } h) return null;
        int k = 0;
        if (win < 10)
        {
            for (int i = 0; i < win; i++) if (G.ArtifactAtSlot(h, i) == art) k++;
            return AdventureEngine.InstanceOf(h, art, true, k);
        }
        int row = (win - 10) / 5, col = p.Scroll[row] + (win - 10) % 5;
        for (int r = 0; r <= row && r < h.Bag.Count; r++)
            for (int c = 0; c < (r < row ? h.Bag[r].Count : Math.Min(col, h.Bag[r].Count)); c++)
                if (h.Bag[r][c] == art) k++;
        return AdventureEngine.InstanceOf(h, art, false, k);
    }

    void Select(Page p, int win)
    {
        if (ArtifactIn(p, win) == null) return;   // 00622c60 finds no artifact: the selection stays
        p.Selected = SlotCode(p, win);
        Refresh();
    }

    string? SelectedArtifact(Page p) => p.Selected >= 0 && HeroOf(p) is { } h ? G.ArtifactAtSlot(h, p.Selected) : null;

    /// <summary>00623a90 / 00623af0: both rows one column, kept within 0..(row length − 5).</summary>
    void ScrollBag(Page? p, int delta)
    {
        if (p == null || HeroOf(p) is not { } h) return;
        for (int r = 0; r < 2; r++)
        {
            int max = Math.Max(0, (r < h.Bag.Count ? h.Bag[r].Count : 0) - 5);
            p.Scroll[r] = Math.Clamp(p.Scroll[r] + delta, 0, max);
        }
        Refresh();
    }

    void AskSell()
    {
        if (_active is not { } p || HeroOf(p) is not { } h || SelectedArtifact(p) is not { } art) return;
        string Rel(string id) => UiGameRoot.RelatedTextAt(Texts, id) ?? "";
        string header, text;
        if (Sacrifice)
        {
            header = Rel("ARTIFACT_SACRIFICE_HEADER");
            text = Rel("ARTIFACT_SACRIFICE_FORMAT").Replace("<value=experience>", G.AltarArtifactExperience(art).ToString());
        }
        else
        {
            header = Rel("ARTIFACT_SELL_HEADER");
            text = Rel("ARTIFACT_SELL_FORMAT").Replace("<value=gold>", G.ArtifactSellPrice(art).ToString());
        }
        header = header.Replace("<value=hero_name>", h.Name);
        int slot = p.Selected, heroId = h.Id;
        AdvDialogs.YesNo(_host, UiResources.StripMarkup(header), text, null, yes =>
        {
            if (!yes) return;
            AdvCommand cmd = Sacrifice ? new SacrificeArtifactOnAltarCmd(heroId, _altar, slot) : new SellArtifactCmd(heroId, slot);
            var r = _session.Apply(cmd with { Player = _me().Index });
            if (!r.Ok) GD.PushWarning($"[H5] artifact {(Sacrifice ? "sacrifice" : "sale")} rejected: {r.Error}");
            p.Selected = -1;   // 006235e0 → 00622a00
            _changed();
            Refresh();
        });
    }

    void SetJogButton(string name, string preset, string? tooltip)
    {
        if (_jog.Find(name) is not { } btn) return;
        var path = UiGameRoot.Button(preset) ?? $"UI/Common/JogDial/Buttons/{preset}.(JogDialButton).xdb";
        if (!Game.Instance.Fs.Exists(path)) return;
        UiDrawableHelper.Apply(btn, Game.Instance.Xdb.Load(path).Root!, path);
        if (tooltip != null) btn.TooltipText = UiResources.StripMarkup(TownUi.Text(tooltip, preset));
    }

    public void Refresh()
    {
        var holder = _ui.Find("CreatureCountHolder");
        if (_active is not { } page)
        {
            if (holder != null) holder.Visible = false;
            return;
        }
        foreach (var p in _pages)
        {
            if (HeroOf(p) is not { } h) continue;
            if (p.Selected >= 0 && G.ArtifactAtSlot(h, p.Selected) == null) p.Selected = -1;
            UiNode? selected = null;
            foreach (var (node, win) in p.Slots)
            {
                var art = _dragIcon != null && _pressed is var (dp, dw) && dp == p && dw == win ? null : ArtifactIn(p, win);
                TownUi.SetPicture(node.FindChild("Pic", false, false) as Control ?? node, art != null ? HeroScreen.ArtifactIcon(art) : null);
                if (art != null && SlotCode(p, win) == p.Selected) selected = node;
            }
            // 00622fa0 places the artifact_selection frame (UI/AcademyCreatureArtifacts/Selection64x64) on the selected
            // window; drawn here as an overlay of that window (the layout would move the frame back to its own place).
            if (p.Window.FindChild("artifact_selection", true, false) is UiNode frame) frame.Visible = false;
            foreach (var (node, _) in p.Slots) SetSelectionFrame(node, node == selected && _dragIcon == null);
            // 006240b0: the arrows are enabled while a scroll is possible.
            bool left = p.Scroll[0] > 0 || p.Scroll[1] > 0;
            bool right = Enumerable.Range(0, 2).Any(r => p.Scroll[r] < Math.Max(0, (r < h.Bag.Count ? h.Bag[r].Count : 0) - 5));
            if (p.Window.FindChild("InvLeft", true, false) is UiNode l) l.Enabled = left;
            if (p.Window.FindChild("InvRight", true, false) is UiNode rr) rr.Enabled = right;
            RefreshAttributes(p, h);
            if (p.Window.FindChild("header", true, false) is UiNode head)
                head.SetText((UiGameRoot.RelatedTextAt(Texts, "HEADER_FORMAT") ?? "<value=text>")
                    .Replace("<value=text>", (UiGameRoot.RelatedTextAt(Texts, Sacrifice ? "ARTIFACT_SACRIFICE_HEADER" : "ARTIFACT_SELL_HEADER") ?? "")
                        .Replace("<value=hero_name>", h.Name)));
        }
        foreach (var (name, index) in new[] { ("Hero1Artifacts", 0), ("Hero2Artifacts", 1) })
            if (_ui.Find(name) is { } b && _pages.ElementAtOrDefault(index) is { } bp && HeroOf(bp) is { } bh)
                b.TooltipText = UiResources.StripMarkup((UiGameRoot.Text(Sacrifice ? "TT_HERO_ARTIFACTS_SACRIFICE_BOOKMARK" : "TT_HERO_ARTIFACTS_SELL_BOOKMARK") ?? "")
                    .Replace("<value=hero_name>", bh.Name));

        var chosen = SelectedArtifact(page);
        // 00623160: button 2's tooltip; button 4 (Max) disabled with TT_MAX_UNAVAIBLE.
        if (_jog.Find("button_2") is { } act)
        {
            string tip = chosen == null
                ? UiGameRoot.RelatedTextAt(Texts, Sacrifice ? "TT_ARTIFACT_SACRIFICE_SIMPLE" : "TT_ARTIFACT_SELL_SIMPLE") ?? ""
                : Sacrifice
                    ? (UiGameRoot.RelatedTextAt(Texts, "TT_ARTIFACT_SACRIFICE_FORMAT") ?? "").Replace("<value=experience>", G.AltarArtifactExperience(chosen).ToString())
                    : (UiGameRoot.RelatedTextAt(Texts, "TT_ARTIFACT_SELL_FORMAT") ?? "").Replace("<value=gold>", G.ArtifactSellPrice(chosen).ToString());
            act.TooltipText = UiResources.StripMarkup(tip);
        }
        if (_jog.Find("button_4") is { } max)
        {
            max.Enabled = false;
            max.TooltipText = UiResources.StripMarkup(UiGameRoot.RelatedTextAt(Texts, "TT_MAX_UNAVAIBLE") ?? "");
        }
        // 006240b0 / 00622fa0: the strip shows the gold of the sale, in sell mode with a selection.
        if (holder != null)
        {
            holder.Visible = !Sacrifice && chosen != null;
            var gain = new int[7];
            if (chosen != null) gain[Purse.Gold] = G.ArtifactSellGold(chosen);
            var purse = new PlayerState();
            purse.Purse[Purse.Gold] = gain[Purse.Gold] + 1;   // the strip's "available" set is the price + 1: never red
            TownUi.SetCostStrip(holder, chosen != null ? gain : null, purse);
        }
    }

    static void SetSelectionFrame(UiNode slot, bool on)
    {
        var rect = slot.GetNodeOrNull<TextureRect>("_selection");
        if (rect == null)
        {
            if (!on) return;
            rect = new TextureRect
            {
                Name = "_selection", AnchorRight = 1, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Ignore,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                Texture = Game.Instance.LoadTexture("UI/AcademyCreatureArtifacts/Selection64x64.(Texture).xdb"),
                // The frame is exported CONVERT_TRANSPARENT_ADD (alpha 0): its colour is added to what is behind.
                Material = UiResources.AdditiveMaterial,
            };
            slot.AddChild(rect);
        }
        rect.Visible = on;
    }

    void RefreshAttributes(Page p, HeroState h)
    {
        var bases = AdventureEngine.HeroStatBases(h);
        foreach (var attrs in p.Window.FindChildren("Attributes", "", true, false).OfType<UiNode>())
        {
            SetAttr(attrs, "Attack", G.HeroAttack(h), bases.Attack);
            SetAttr(attrs, "Defence", G.HeroDefence(h), bases.Defence);
            SetAttr(attrs, "SpellPower", G.HeroSpellPower(h), bases.SpellPower);
            SetAttr(attrs, "Knowledge", G.HeroKnowledge(h), bases.Knowledge);
            SetAttr(attrs, "Morale", G.HeroMoraleStat(h), bases.Morale);
            SetAttr(attrs, "Luck", G.HeroLuckStat(h), bases.Luck);
            if (attrs.FindChild("Mana", true, false) is UiNode mana)
            {
                mana.SetValue("Attribute", h.Mana.ToString());
                mana.SetValue("AttributeMax", G.MaxMana(h).ToString());
            }
        }
    }

    /// <summary>006be780: the value under Attribute, Attribute_red (below the base) or Attribute_green (above).</summary>
    static void SetAttr(UiNode attrs, string name, int value, int @base)
    {
        if (attrs.FindChild(name, true, false) is not UiNode n) return;
        string key = value < @base ? "Attribute_red" : value > @base ? "Attribute_green" : "Attribute";
        foreach (var k in new[] { "Attribute", "Attribute_red", "Attribute_green" }) n.SetValue(k, k == key ? value.ToString() : "");
    }

    // ------------------------------------------------------------------ drag and drop (00623ca0 / 00623da0)

    void OnSlotInput(Page p, int win, InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb)
        {
            if (mb.Pressed && !mb.DoubleClick)
            {
                _pressed = ArtifactIn(p, win) != null ? (p, win) : null;
                _pressPos = mb.GlobalPosition;
            }
            else if (!mb.Pressed && _pressed is var (fp, fw))
            {
                bool dragging = _dragIcon != null;
                _pressed = null;
                _dragIcon?.QueueFree();
                _dragIcon = null;
                if (dragging && fp.Slots.LastOrDefault(t => t.Node.IsVisibleInTree() && t.Node.GetGlobalRect().HasPoint(mb.GlobalPosition)) is { Node: not null } to)
                    Drop(fp, fw, to.Window);
                Refresh();
            }
        }
        else if (e is InputEventMouseMotion mm && _pressed is var (pp, pw))
        {
            if (_dragIcon == null && (mm.GlobalPosition - _pressPos).Length() > 6 && ArtifactIn(pp, pw) is { } art
                && pp.Slots.Find(s => s.Window == pw).Node is { } from)
            {
                _dragIcon = new TextureRect
                {
                    Texture = HeroScreen.ArtifactIcon(art), Size = from.Size, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 100,
                };
                _host.AddChild(_dragIcon);
                Refresh();
            }
            if (_dragIcon != null) _dragIcon.GlobalPosition = mm.GlobalPosition - _dragIcon.Size / 2;
        }
    }

    /// <summary>00623da0: the same window re-selects; else 006be3f0 decides and CSwapMoveArtifactCmd moves (swap onto the doll).</summary>
    void Drop(Page p, int fromWin, int toWin)
    {
        if (HeroOf(p) is not { } h) return;
        if (fromWin == toWin) { Select(p, fromWin); return; }
        int from = SlotCode(p, fromWin), to = SlotCode(p, toWin);
        if (!CanMove(h, from, to)) return;
        var r = _session.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, from, to, to < 10) { Player = _me().Index });
        if (!r.Ok) return;
        // 00623da0: the moved artifact is selected at its new place.
        p.Selected = G.ArtifactAtSlot(h, to) != null ? to : -1;
        _changed();
    }

    /// <summary>006be3f0 (as the hero screen): a doll target takes its slot type; the artifact sent back must fit the source.</summary>
    bool CanMove(HeroState h, int from, int to)
    {
        if (G.ArtifactAtSlot(h, from) is not { } art) return false;
        if (to >= 10) return true;
        if (G.ArtifactSlotType(art) != AdventureEngine.DollSlotTypes[to]) return false;
        return from >= 10 || G.ArtifactAtSlot(h, to) is not { } back || G.ArtifactSlotType(back) == AdventureEngine.DollSlotTypes[from];
    }
}
