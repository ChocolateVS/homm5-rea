using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5Reborn.Adventure;
using H5Reborn.Ui;

namespace H5Reborn.Town;

/// <summary>
/// The town tavern (UI/TavernScreen; town screen 006186b0 → CCreateTavernScreen 006393e0 with the tavern flag +0x24
/// set → screen 00638670 with +0x1b0 = +0x260 = 1). Bookmarks (handlers 00634220..00634260): Hero1/Hero2 (pages 0/1,
/// enabled with an offer), Rumors (page 2, enabled by the tavern flag), Thiefs (page 3, needs a thieves' level &gt; 0).
/// The generic jog dial (00783f10) carries Exit (button 0), the action button 2 (hire_hero on a hero page, pay on the
/// rumours / thieves pages) and HeroInfo (button 4). Opening shows the first hero, else the rumours (00637b50).
/// </summary>
public sealed partial class TavernScreen : TownSubScreen
{
    const string Texts = "UI/Tavern.(WindowRelatedTexts).xdb";
    const string RumourTexts = "UI/Tavern/RumorsFormats.(WindowRelatedTexts).xdb";
    static readonly string[] Tabs = { "Hero1Bookmark", "Hero2Bookmark", "RumorsBookmark", "ThiefsBookmark" };

    readonly UiScreen _jog;
    readonly ThievesInfo? _thieves;
    readonly List<UiNode> _lines = new();
    int _tab;

    public TavernScreen(TownScreen owner) : base(owner, "UI/TavernScreen.(WindowScreen).xdb")
    {
        Ui.Bus.On("click_hero1", () => SetTab(0));
        Ui.Bus.On("click_hero2", () => SetTab(1));
        Ui.Bus.On("rumors", () => SetTab(2));
        Ui.Bus.On("thiefs", () => SetTab(3));
        // input_page_up / _down (00634270 / 006342a0) step the page by −1 / +1 modulo 4.
        Ui.Bus.On("input_page_up", () => Step(-1));
        Ui.Bus.On("input_page_down", () => Step(+1));

        // 006393e0: the guild level is player vf 0x138 (ThievesLevel) at opening; 00637b50 enables Thiefs when it is > 0.
        if (owner.Session.Game.ThievesLevel(Me) is > 0 and var level) _thieves = owner.Session.Game.BuildThievesInfo(level);
        _jog = new UiScreen("UI/Common/JogDial/JogDial.xdb", Ui.Bus);
        AddChild(_jog);
        SetJogButton("button_0", "Exit", T("exit_tavern"));
        SetJogButton("button_2", "Buy", T("hire_hero"));
        SetJogButton("button_4", "HeroInfo", T("hero_info"));
        // 00783f10 → 00783a60 (jog class 00784030, vtable 00e3fd2c) is handed the town screen's interface +0x18c
        // (006186b0 → 006371b0; tavern +0x22c): button 1 EnterDwellings / ToLeft, enabled when interface vf 4(0) ≠ 0;
        // button 3 BuildPlan when vf 4(1) = 1, else BuildPlanDone / ToRight, enabled when vf 4(1) ≠ 0 (the values as
        // TownBuildScreen.UpdateJog). A click on 1 / 3 calls the interface's slot 0 (007832b0), as on the build screen.
        bool owns = owner.OwnsTown();
        int plan = owns ? 1 + (owner.Town.BuiltToday ? 1 : 0) : 0;
        SetJogButton("button_1", "EnterDwellings", TownUi.Text(JogText("ToLeft"), ""));
        SetJogButton("button_3", plan == 1 ? "EnterTownBuild" : "EnterTownBuildDone", TownUi.Text(JogText("ToRight"), ""));
        if (_jog.Find("button_1") is { } dwellings) dwellings.Enabled = owns && owner.CanEnterFort();
        if (_jog.Find("button_3") is { } buildPlan) buildPlan.Enabled = plan != 0;
        Ui.Bus.On("jd_button_1_reaction", () => { if (Owner.OwnsTown() && Owner.CanEnterFort()) Owner.OpenSub("fort"); });
        Ui.Bus.On("jd_button_3_reaction", () => { if (Owner.OwnsTown()) Owner.OpenSub("hall"); });
        Ui.Bus.On("jd_button_0_reaction", Close);
        Ui.Bus.On("jd_button_2_reaction", Action);
        Ui.Bus.On("jd_button_4_reaction", HeroInfo);
        _tab = Offers()[0] != null ? 0 : 2;
        // Dev (screenshots): `--tavern-dev-rumours=N` buys N rumours and shows the rumours page.
        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--tavern-dev-rumours=")) is { } dev && int.TryParse(dev.Split('=')[1], out var n))
        {
            for (int i = 0; i < n; i++) owner.Session.Apply(new BuyRumourCmd(owner.Town.Object) { Player = owner.Town.Owner });
            _tab = 2;
        }
        // `--tavern-dev-thieves`: opens on the thieves page.
        if (OS.GetCmdlineUserArgs().Contains("--tavern-dev-thieves")) _tab = 3;
        // `--tavern-dev-heroinfo`: presses HeroInfo (jog button 4) on the first hero page.
        if (OS.GetCmdlineUserArgs().Contains("--tavern-dev-heroinfo")) Callable.From(HeroInfo).CallDeferred();
        // `--tavern-dev-heroinfo-next`: the same, then the hero screen's next button (jog button 3).
        if (OS.GetCmdlineUserArgs().Contains("--tavern-dev-heroinfo-next"))
            Callable.From(() =>
            {
                HeroInfo();
                if (GetChildren().OfType<Hero.HeroScreen>().LastOrDefault() is { } hs)
                    Callable.From(() => hs.DevSend("jd_button_3_reaction")).CallDeferred();
            }).CallDeferred();
    }

    static string T(string key) => UiGameRoot.RelatedTextAt(Texts, key) ?? "";

    static string JogText(string name) => $"UI/Common/JogDial/TownJogDial/{name}.txt";

    void SetJogButton(string name, string preset, string tooltip)
    {
        if (_jog.Find(name) is not { } btn) return;
        var path = $"UI/Common/JogDial/Buttons/{preset}.(JogDialButton).xdb";
        if (Game.Instance.Fs.Exists(path)) UiDrawableHelper.Apply(btn, Game.Instance.Xdb.Load(path).Root!, path);
        btn.SetTooltip(tooltip);
    }

    void SetTab(int tab)
    {
        if (Ui.Find(Tabs[tab]) is { } b && !b.Enabled) return;
        _tab = tab;
        Refresh();
    }

    /// <summary>00634270 / 006342a0: (page ± 1) mod 4, skipping the rumours page when the tavern flag is off (never in a town).</summary>
    void Step(int dir)
    {
        _tab = ((_tab + dir) % 4 + 4) % 4;
        Refresh();
    }

    /// <summary>The town's offers after its hiring filter; a lone second hero moves to the first bookmark (00636a10).</summary>
    string?[] Offers()
    {
        var offers = H5.Adventure.Engine.Adventure.TownTavernOffers(Owner.Session.Game.Heroes, Me, Owner.Town);
        return new[] { offers.Length > 0 ? offers[0] : null, offers.Length > 1 ? offers[1] : null };
    }

    /// <summary>
    /// The action button (handler 00636c30 → button 2): on a hero page 006350b0 (town: status 004f4570 must be 0, then
    /// the town hire command 00639060, HIRE_HERO_SOUND); on the rumours page 00635320 (CRerollRumourCmd, BUY_RUMORS_SOUND).
    /// </summary>
    void Action()
    {
        var game = Owner.Session.Game;
        switch (_tab)
        {
            case 0 or 1:
                if (game.TownHireStatus(Me, Owner.Town) != 0 || Offers()[_tab] == null) return;
                if (Apply(new HireHeroCmd(Owner.Town.Object, _tab) { Player = Me.Index }))
                {
                    Audio.AudioSystem.PlayNamed("HIRE_HERO_SOUND");
                }
                break;
            case 2:
                if (Me.Purse[Purse.Gold] < game.RumourCost) return;
                if (Apply(new BuyRumourCmd(Owner.Town.Object) { Player = Me.Index }))
                    Audio.AudioSystem.PlayNamed("BUY_RUMORS_SOUND");
                break;
            case 3 when _thieves is { CanBuy: true }:
                // 00635440: gold − 250 ≥ 0 → the set-resource command, then one more line (vfunc 0x34).
                if (Apply(new PayThievesGuildCmd { Player = Me.Index }))
                {
                    _thieves.Buy();
                    Audio.AudioSystem.PlayNamed("BUY_THIEVES_SOUND");
                }
                break;
        }
        Refresh();
    }

    public override void Refresh()
    {
        base.Refresh();
        if (_jog == null) return;
        var game = Owner.Session.Game;
        var offers = Offers();
        // 006372f3: an empty hero page moves on (page 0 → 1 if the second offer exists, else 2; page 1 → 0, else 2).
        if (_tab == 0 && offers[0] == null) _tab = offers[1] != null ? 1 : 2;
        else if (_tab == 1 && offers[1] == null) _tab = offers[0] != null ? 0 : 2;
        // 00637b50: heroes need the tavern flag and an offer, rumours the flag, thieves a level > 0.
        SetBookmark(0, offers[0] != null, offers[0]);
        SetBookmark(1, offers[1] != null, offers[1]);
        SetBookmark(2, true, null);
        SetBookmark(3, _thieves != null, null);
        Ui.SetVisible("tavern-hire-window", _tab <= 1);
        Ui.SetVisible("tavern-rumors-window", _tab == 2);
        Ui.SetVisible("tavern-thieves-window", _tab == 3);

        string? blocked = null;
        bool can = false;
        int price = 0;
        if (_tab <= 1)
        {
            price = game.HireCost(Me, Owner.Town);
            TavernHeroView.Show(Ui, offers[_tab], offers[_tab] is { } oid ? game.TavernOfferArmy(Me, oid) : null);
            // 00636d20 (town): enabled when 004f4570 is 0; 3 → hire_result_no_money, 5 → _max_heroes, 0/4/6 → _no_place.
            int status = game.TownHireStatus(Me, Owner.Town);
            blocked = status switch { 0 => null, 3 => T("hire_result_no_money"), 5 => T("hire_result_max_heroes"), _ => T("hire_result_no_place") };
            can = offers[_tab] != null && status == 0;
        }
        else if (_tab == 2)
        {
            // 006372f3 case 2: the price, the action enabled when price ≤ gold, the list as FIRST_RUMOR + RUMORS_FORMAT.
            price = game.RumourCost;
            can = price <= Me.Purse[Purse.Gold];
            FillRumours();
        }
        else if (_tab == 3 && _thieves != null)
        {
            // 006372f3 case 3 → 00635a60 (the map den's page, MapTavernScreen.FillThieves).
            price = ThievesInfo.Cost;
            can = _thieves.CanBuy && Me.Purse[Purse.Gold] >= price;
            H5Reborn.Adventure.MapTavernScreen.FillThieves(Ui, _lines, _thieves);
        }
        foreach (var w in new[] { "tavern-hire-window", "tavern-rumors-window", "tavern-thieves-window" })
            if (Ui.Find(w) is { } win && win.FindChild("price", true, false) is UiNode pr) pr.SetValue("price", price.ToString());
        if (_jog.Find("button_2") is { } act)
        {
            act.Enabled = can;
            act.SetTooltip(blocked ?? T(_tab <= 1 ? "hire_hero" : "pay"));
        }
        // 00637b50: HeroInfo / hero_info on the hero pages.
        if (_jog.Find("button_4") is { } info) info.Enabled = _tab <= 1 && offers[_tab] != null;
    }

    /// <summary>
    /// Button 4 (00636c30 case 4): the hero screen (006c44f0) for the page's hero (+0x24 on page 0, else +0x28). The
    /// offer is built as the hire would build it, on a copy of the game (its starting army included), and shown read-only.
    /// </summary>
    void HeroInfo()
    {
        var offers = Offers();
        if (_tab > 1 || offers[_tab] is not { } id) return;
        Hero.HeroScreen.OpenPreview(Owner.Adv, BuildPreview(id), Owner, this, offers[0], offers[1], BuildPreview, id);
    }

    HeroState BuildPreview(string id)
    {
        var sim = Owner.Session.Game.Simulation(H5.Adventure.AI.StateCopy.Of(Owner.Session.S));
        return sim.TavernHeroPreview(id, Me.Index, Owner.Session.Game.EntranceOf(Owner.Town));
    }

    void SetBookmark(int i, bool enabled, string? hero)
    {
        if (Ui.Find(Tabs[i]) is not { } b) return;
        b.Enabled = enabled;
        if (i <= 1)
            TownUi.SetPicture(Ui.Find($"{Tabs[i]}/Icon"), hero != null && Combat.CombatIcons.Hero(hero, false) is { } face ? Game.Instance.LoadTexture(face) : null);
        if (b.Window.ButtonStates.Count > 1) b.SetState(i == _tab ? 1 : 0);
    }

    /// <summary>The rumours text (006372f3 case 2, <see cref="RumourText"/>) of the town's list.</summary>
    void FillRumours() => _text = RumourText.Fill(Ui, _text, Owner.Town.Rumours, Owner.Session.S);

    UiNode? _text;
}
