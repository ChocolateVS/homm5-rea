using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5Reborn.Adventure;
using H5Reborn.Ui;

namespace H5Reborn.Town;

/// <summary>
/// The Mail page of UI/MarketplaceAndMail (MailMainWindow: its own copy of UI/Marketplace2/Main plus the SendTo selector),
/// sending resources to another player. Built by the screen 0062c870 (view 00627a20 → 00627860, model 00626910,
/// controller 00628630 → 00628540) when the recipient list is not empty; otherwise the MarketButton and MailButton
/// bookmarks are hidden and disabled (vf 0x44(0), vf 0x3c(0)). Not in sacrifice mode (an altar hides market and mail).
/// <list type="bullet">
/// <item>Page switch 0062c760 (activate_mail): the current page is hidden, the mail page shown, its bookmark in state 0,
///   Market and the hero artifact bookmarks in state 1.</item>
/// <item>Model (vtable 00e2add4): the resource (+0x20, initially 6 = gold), the amount (+0x34, 0), the recipient index
///   (+0x24, 0). Recipients 00627790: every player still in the game (vf 0x6c == 1) but the page's own, in the players'
///   order; an index outside the list falls back to 0. The SendTo buttons send "prev" (SendToButtonUp) and "next"
///   (SendToButtonDown), which set the index clamped to 0 … count − 1 (006279e0), no wrap-around; both are enabled
///   while there is a recipient (00627e70). SendToText shows the recipient's 004fdb60 name, SendToIcon (00627f40 →
///   008c0980 with the player's colour, vf 0x30, and race, vf 0x34) the TownFlag of UI/RefTables/PlayerColourSchemes
///   for that colour at the race's scheme (TownType − 3 for TOWN_HEAVEN … TOWN_STRONGHOLD, else 8).</item>
/// <item>The amount is clamped to 0 … the treasury's stock of the resource (00627500); the left big icon shows what
///   remains (00627410: stock − amount), the right one the amount to send, both with the resource's icon (00627f80).</item>
/// <item>Jog dial (00628370): button 2 preset "Buy" with TTJogDialSend sends (00627690: a command with the amount on the
///   resource's slot to the recipient, then the amount reset to 0 and MAIL_SEND_SOUND); button 4 "Max" with
///   TTJogDialMaximum asks SendMaximumMessage (00627530: Amount = the stock, SendTo = the recipient's 004fdb60 name,
///   Resource) and sends the whole stock on yes.</item>
/// </list>
/// The command is <see cref="SendResourcesCmd"/> (execute 00430a40); the receiver gets TEAM_RECEIVE_RESOURCE announcements.
/// Not traced: the base controller's list /
/// scroll bar / edit wiring (taken as the market page's), whether a resource click resets the amount (it does on the
/// market page).
/// </summary>
public sealed class MailPage
{
    readonly UiScreen _ui;
    readonly UiNode? _root;
    readonly AdventureSession _session;
    readonly Func<PlayerState> _me;
    readonly Action _changed;
    readonly Control _host;
    readonly UiScreen _jog;
    readonly Action _leaveOthers;
    H5Reborn.Options.UiScrollerView? _scroll;
    int _resource = Purse.Gold, _amount, _recipient;
    bool _shown;

    /// <param name="leaveOthers">Hides the market and the hero artifact pages (the screen's current page, 0062c760).</param>
    public MailPage(Control host, UiScreen ui, AdventureSession session, Func<PlayerState> me, Action changed, Action close, Action leaveOthers, TownScreen? town = null)
    {
        _host = host;
        _ui = ui;
        _session = session;
        _me = me;
        _changed = changed;
        _leaveOthers = leaveOthers;
        _root = ui.Find("MailMainWindow");
        if (_root != null) _root.Visible = false;

        _jog = new UiScreen("UI/Common/JogDial/JogDial.xdb");
        _jog.Visible = false;
        host.AddChild(_jog);
        SetJogButton("button_0", "Exit", "UI/Town/TTExit.txt");
        SetJogButton("button_2", "Buy", "UI/MarketplaceAndMail/Mail/Texts/TTJogDialSend.txt");
        SetJogButton("button_4", "Max", "UI/MarketplaceAndMail/Mail/Texts/TTJogDialMaximum.txt");
        TownJog.SetShortcuts(_jog, _jog.Bus, town);
        _jog.Bus.On("jd_button_0_reaction", close);
        _jog.Bus.On("jd_button_2_reaction", () => Send(_amount));
        _jog.Bus.On("jd_button_4_reaction", AskMaximum);

        // 0062c870: without recipients both the MarketButton and the MailButton bookmarks are hidden and disabled.
        bool any = Recipients().Count > 0;
        foreach (var name in new[] { "MarketButton", "MailButton" })
            if (ui.Find(name) is { } bookmark)
            {
                bookmark.Visible = any;
                bookmark.Enabled = any;
            }
        if (!any || _root == null) return;

        for (int i = 0; i < 7; i++)
        {
            int k = i;
            if (F($"TreasureButton_{i}") is { } t) t.Clicked += n => { if (n.State == 0) { _resource = k; _amount = 0; } Refresh(); };
            // The right column of the page is the SendTo selector.
            if (F($"RateButton_{i}") is { } r) r.Visible = false;
        }
        if (F("YouGetEdit") is UiEditLine edit)
            edit.Changed += v => { if (int.TryParse(v, out var n)) SetAmount(n, updateEdit: false); };
        if (F("ScrollBar") is { } bar)
        {
            _scroll = new H5Reborn.Options.UiScrollerView();
            bar.AddChild(_scroll);
            _scroll.PositionChanged += p => SetAmount(p, updateEdit: true, fromScroll: true);
        }
        ui.Bus.On("next", () => { if (_shown) SetRecipient(_recipient + 1); });
        ui.Bus.On("prev", () => { if (_shown) SetRecipient(_recipient - 1); });
        ui.Bus.On("activate_mail", () => Show(true));
    }

    public bool Shown => _shown;

    UiNode? F(string name) => _root?.FindChild(name, true, false) as UiNode;

    List<int> Recipients() => _session.Game.MailRecipients(_me().Index);

    /// <summary>0062c760: shows the page (hiding the others) or hides it when another page is chosen.</summary>
    public void Show(bool on)
    {
        if (_root == null || (on && Recipients().Count == 0)) return;
        if (on) _leaveOthers();
        _shown = on;
        _root.Visible = on;
        _jog.Visible = on;
        if (_ui.Find("MailButton") is { } b && b.Window.ButtonStates.Count > 1) b.SetState(on ? 0 : 1);
        if (on)
        {
            foreach (var other in new[] { "MarketButton", "Hero1Artifacts", "Hero2Artifacts" })
                if (_ui.Find(other) is { } o && o.Window.ButtonStates.Count > 1) o.SetState(1);
            Refresh();
        }
    }

    void SetRecipient(int index)
    {
        int count = Recipients().Count;
        _recipient = Math.Clamp(index, 0, Math.Max(0, count - 1));
        Refresh();
    }

    int Stock => _me().Purse[_resource];

    void SetAmount(int n, bool updateEdit, bool fromScroll = false)
    {
        _amount = Math.Clamp(n, 0, Stock);
        Refresh(updateEdit, fromScroll);
    }

    int? Recipient()
    {
        var list = Recipients();
        if (_recipient < 0 || _recipient >= list.Count) _recipient = 0;
        return list.Count == 0 ? null : list[_recipient];
    }

    string RecipientName(int player)
    {
        var colour = _session.S.Players.Find(p => p.Index == player)?.Colour ?? "";
        var n = AdvColors.TextName(colour);
        return AdvTexts.Get($"Text/Game/Player/Colors/{n}_color.txt").Trim() + AdvTexts.Get($"Text/Game/Player/Colors/{n}.txt").Trim();
    }

    /// <summary>
    /// Dev (screenshot checks): H5_MAIL_CLICK=open,res:0,amount:5,next,prev,send,max runs in order: open = the Mail
    /// bookmark, res:N = TreasureButton_N, amount:N = the amount, next / prev = the SendTo buttons, send / max = jog
    /// buttons 2 / 4 (max asks first). Purses are printed after each step.
    /// </summary>
    public void DevClicks()
    {
        if (OS.GetEnvironment("H5_MAIL_CLICK") is not { Length: > 0 } list) return;
        foreach (var step in list.Split(','))
        {
            if (step == "open") Show(true);
            if (step.StartsWith("res:")) { _resource = int.Parse(step[4..]); _amount = 0; Refresh(); }
            if (step.StartsWith("amount:")) SetAmount(int.Parse(step[7..]), updateEdit: true);
            if (step == "next") SetRecipient(_recipient + 1);
            if (step == "prev") SetRecipient(_recipient - 1);
            if (step == "send") Send(_amount);
            if (step == "max") AskMaximum();
            GD.Print($"[H5] mail dev {step}: recipient {Recipient()} resource {_resource} amount {_amount}; purses "
                + string.Join(" / ", _session.S.Players.Select(q => $"{q.Index}:{string.Join(",", Enumerable.Range(0, 7).Select(i => q.Purse[i]))}")));
        }
    }

    static readonly string[] TownTypes =
        { "TOWN_SPECIAL", "TOWN_RANDOM_TYPE", "TOWN_NO_TYPE", "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_ACADEMY", "TOWN_DUNGEON",
          "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_FORTRESS", "TOWN_STRONGHOLD" };

    /// <summary>008c0980: PlayerColourSchemes[colour].schemes[race index].TownFlag.</summary>
    Texture2D? Flag(int player) => _session.S.Players.Find(q => q.Index == player) is { } p ? SchemeTownFlag(p, fallback: true) : null;

    /// <summary>
    /// PlayerColourSchemes[colour].schemes[race − 3].TownFlag; a race outside TOWN_HEAVEN..TOWN_STRONGHOLD takes item 8
    /// with <paramref name="fallback"/> (008c0980), else none (the kingdom overview's flags 005b47c0 test the index).
    /// </summary>
    public static Texture2D? SchemeTownFlag(H5.Adventure.State.PlayerState p, bool fallback)
    {
        int t = Array.IndexOf(TownTypes, p.Race);
        if (!fallback && t is < 3 or >= 11) return null;
        int race = t is >= 3 and < 11 ? t - 3 : 8;
        const string table = "UI/RefTables/PlayerColourSchemes.xdb";
        if (!Game.Instance.Fs.Exists(table)) return null;
        var colour = string.IsNullOrEmpty(p.Colour) ? "PCOLOR_NEUTRAL"
            : p.Colour.StartsWith("PCOLOR_", StringComparison.OrdinalIgnoreCase) ? p.Colour.ToUpperInvariant() : "PCOLOR_" + p.Colour.ToUpperInvariant();
        var item = Game.Instance.Xdb.Load(table).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == colour);
        var href = (string?)item?.Element("obj")?.Element("schemes")?.Elements("Item").ElementAtOrDefault(race)?.Element("TownFlag")?.Attribute("href");
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(H5.Core.Xdb.XdbRef.Parse(href, table).Path);
    }

    void AskMaximum()
    {
        if (!_shown || Recipient() is not { } to || Stock <= 0) return;
        int all = Stock;
        var text = TownUi.Text("UI/MarketplaceAndMail/Mail/Texts/SendMaximumMessage.txt",
                "Do you really want to send all your <value=Amount> of <value=Resource> to <value=SendTo>?")
            .Replace("<value=Amount>", all.ToString())
            .Replace("<value=SendTo>", RecipientName(to))
            .Replace("<value=Resource>", MarketController.ResName(MarketController.Ids[_resource]));
        AdvDialogs.YesNo(_host, "", text, null, yes => { if (yes) Send(all); });
    }

    void Send(int amount)
    {
        if (!_shown || Recipient() is not { } to) return;
        var amounts = new int[7];
        amounts[_resource] = amount;
        var r = _session.Apply(new SendResourcesCmd(to, amounts) { Player = _me().Index });
        if (!r.Ok) GD.PushWarning($"[H5] mail rejected: {r.Error}");
        _amount = 0;
        Audio.AudioSystem.PlayNamed("MAIL_SEND_SOUND");
        _changed();
        Refresh();
    }

    public void Refresh(bool updateEdit = true, bool fromScroll = false)
    {
        if (_root == null || !_shown) return;
        var me = _me();
        F("MainHeader")?.SetText(TownUi.Text("UI/MarketplaceAndMail/Mail/Texts/MainHeader.txt", "Mail"));
        F("LeftButtonPanelHeader")?.SetText(TownUi.Text("UI/MarketplaceAndMail/Mail/Texts/LeftButtonPanelHeader.txt", "Kingdom Treasury"));
        F("RightButtonPanelHeader")?.SetText(TownUi.Text("UI/MarketplaceAndMail/Mail/Texts/RightButtonPanelHeader.txt", "Send to"));
        F("LeftBigIconHeader")?.SetText(TownUi.Text("UI/MarketplaceAndMail/Mail/Texts/LeftBigIconHeader.txt", "Remains"));
        F("RightBigIconHeader")?.SetText(TownUi.Text("UI/MarketplaceAndMail/Mail/Texts/RightBigIconHeader.txt", "Send"));
        _amount = Math.Clamp(_amount, 0, Stock);
        for (int i = 0; i < 7; i++)
            if (F($"TreasureButton_{i}") is { } t)
            {
                TownUi.SetPicture(t.FindChild("Icon", true, false) as Control, MarketController.SmallIcon(i));
                MarketController.SetRowText(t, "", me.Purse[i].ToString(), "");
                t.SetState(i == _resource && t.Window.ButtonStates.Count > 1 ? 1 : 0);
            }
        TownUi.SetPicture(F("YouGiveIcon"), MarketController.BigIcon(_resource));
        TownUi.SetPicture(F("YouGetIcon"), MarketController.BigIcon(_resource));
        F("YouGiveText")?.SetValue("Amount", (Stock - _amount).ToString());
        if (updateEdit && F("YouGetEdit") is UiEditLine edit) edit.Value = _amount.ToString();
        if (_scroll != null)
        {
            if (!fromScroll) _scroll.Setup(Stock + 1, _amount);
            _scroll.Enabled = Stock > 0;
        }
        var to = Recipient();
        F("SendToText")?.SetText(to is { } who ? "<center>" + RecipientName(who) : "");
        TownUi.SetPicture(F("SendToIcon"), to is { } p ? Flag(p) : null);
        if (F("SendToButtonUp") is { } up) up.Enabled = to != null;
        if (F("SendToButtonDown") is { } down) down.Enabled = to != null;
        if (_jog.Find("button_2") is { } send) send.Enabled = _amount > 0;
        if (_jog.Find("button_4") is { } max) max.Enabled = Stock > 0;
    }

    void SetJogButton(string name, string preset, string tooltip)
    {
        if (_jog.Find(name) is not { } btn) return;
        var path = UiGameRoot.Button(preset) ?? $"UI/Common/JogDial/Buttons/{preset}.(JogDialButton).xdb";
        if (!Game.Instance.Fs.Exists(path)) return;
        UiDrawableHelper.Apply(btn, Game.Instance.Xdb.Load(path).Root!, path);
        btn.TooltipText = UiResources.StripMarkup(TownUi.Text(tooltip, preset));
    }
}
