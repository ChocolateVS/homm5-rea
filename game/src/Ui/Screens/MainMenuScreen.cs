namespace H5Reborn.Ui.Screens;

/// <summary>
/// UI/MainMenu2: the stock main menu. Its alternative full-screen panels are all
/// present in the data and toggled by the menu's messages, as the original
/// screen code does.
/// </summary>
public partial class MainMenuScreen : UiScreen
{
    static readonly string[] Panels =
    {
        "Main", "SinglePlayer", "MultiPlayer", "SelectCampaign", "SelectMission", "HotSeatSubMenu", "LoadReplay",
    };

    public MainMenuScreen(string panel = "Main") : base("UI/MainMenu2.(WindowScreen).xdb")
    {
        ShowOnly(panel, Panels);
        // 00694860: a menu built in state 2 (back from the multiplayer screens) plays the multiplayer theme.
        if (panel == "MultiPlayer") Audio.MenuAudio.SwitchMenuMusic("MP_MAIN_MENU_MUSIC_ID");
        SetVisible("SinglePlayer/ChangeProfile", false);
        Find("Version")?.SetValue("version", "3.1");

        Bus.On("single", () => { ShowOnly("SinglePlayer", Panels); Campaign.CampaignMenu.RefreshSetup(this); });
        // 00695290: state 2 (MultiPlayer) switches the menu's music to MP_MAIN_MENU_MUSIC_ID (006938c0); state 0 (Main)
        // entered from the MultiPlayer panel restores it (00693340).
        Bus.On("multi", () => { ShowOnly("MultiPlayer", Panels); Audio.MenuAudio.SwitchMenuMusic("MP_MAIN_MENU_MUSIC_ID"); });
        Bus.On("back", () =>
        {
            bool fromMulti = Find("MultiPlayer")?.Visible == true;
            ShowOnly("Main", Panels);
            if (fromMulti) Audio.MenuAudio.SwitchMenuMusic("MAIN_MENU_MUSIC_ID");
        });
        AddOnlineButton();
        // 00699580 (lan): net mode 0, the LAN lobby. 00699350 (ubi_com): net mode 1, then the ubi.com login; here the
        // Online path goes straight to the online server's lobby (documented deviation, docs/rules/AUDIT_FRONTEND.md).
        Bus.On("lan", () => { Net.LobbyService.Instance.SetOnlineMode(false); UiNavigator.Goto("lobby"); });
        Bus.On("ubi_com", EnterOnline);
        Bus.On("options", () => UiNavigator.Goto("options"));
        // Credits roll (CCreditsScreen): its own screen with the Magic Guild backdrop; Esc returns here.
        Bus.On("credits", () => UiNavigator.Goto("credits"));
        Bus.On("main_menu_exit", () => Cinematics.AfterGameSplash.ShowAndQuit(GetTree()));
        Campaign.CampaignMenu.Attach(this); // Single Player → Campaign / mission selection
        if (panel == "SinglePlayer") Campaign.CampaignMenu.RefreshSetup(this);
        Bus.On("hot_seat", () => ShowOnly("HotSeatSubMenu", Panels));
        AttachLoadReplay();
        // Hot-seat duel: preset choice on the stock duel options window, then a local battle.
        Bus.On("duel_mode_hotseat", () =>
        {
            if (!UiNavigator.Has("hotseatduel")) UiNavigator.Register("hotseatduel", () => new Combat.HotseatDuelScreen());
            UiNavigator.Goto("hotseatduel");
        });
        // Hot-seat triple duel ("Chess 3x3", 006918d0 → 00730e50(1)): three presets per player, then a local battle.
        Bus.On("triple_duel_mode_hotseat", () =>
        {
            if (!UiNavigator.Has("hotseattriple")) UiNavigator.Register("hotseattriple", () => new Combat.TripleHotseatDuelScreen());
            UiNavigator.Goto("hotseattriple");
        });
        // Custom Game opens the stock map list (UI/CustomGameCreate) like the original; a duel
        // against the AI stays reachable through Hot-Seat → Duel Mode and `--combat-vs-ai`.
        Bus.On("custom_game", () =>
        {
            if (!UiNavigator.Has("customgame")) UiNavigator.Register("customgame", () => new Adventure.CustomGameScreen());
            UiNavigator.Goto("customgame");
        });
        Bus.On("change_profile", () => SetVisible("SinglePlayer/ChangeProfile", true));
        Bus.On("profile_select", () => SetVisible("SinglePlayer/ChangeProfile", false));
        // Profiles (ChangeProfile panel, first-run name), Load Game and Hall of Fame (game/src/Profiles).
        Profiles.ProfileMenu.Attach(this);
    }

    /// <summary>MultiPlayer → Online: the online lobby (a `--online-mode=` test switch picks its channel up front).</summary>
    public static void EnterOnline()
    {
        var lobby = Net.LobbyService.Instance;
        lobby.SetOnlineMode(true);
        if (DevArgs.OnlineMode is { } mode) lobby.SetOnlineChannel(mode);
        UiNavigator.Goto("lobby");
    }

    /// <summary>
    /// The stock MultiPlayer panel (data.pak UI/MainMenu2/MultiPlayer/MenuPanel) has Hot-Seat, Local Network, UbiComBtn
    /// (visible, its reaction sends `ubi_com`), the hidden Load Game and Back, so the data's own button leads to Online
    /// there and nothing is added (uiL: our copy was drawn over it). MMH55's panel drops UbiComBtn and leaves that row free;
    /// the exe still handles `ubi_com` (00699740 → 00699350), so there the Online button is a copy of the Local Network
    /// button (same textures and font) in the free row (y + 36, the panel's button pitch) that sends `ubi_com`; its
    /// caption and tooltip are ours.
    /// </summary>
    void AddOnlineButton()
    {
        var lan = Find("MultiPlayer/MenuPanel/LANBtn");
        var panel = Find("MultiPlayer/MenuPanel");
        if (lan == null || panel == null || Find("MultiPlayer/MenuPanel/OnlineBtn") != null || Find("MultiPlayer/MenuPanel/UbiComBtn") != null) return;
        var template = H5Reborn.Ui.UiWindowCopy.Deep(lan.Window);
        template.TooltipPath = null;
        template.ButtonStates = lan.Window.ButtonStates.Select(st => new H5.Core.Ui.UiButtonState
        {
            Name = st.Name,
            OnEnter = st.OnEnter.Select(c => c.Argument == "lan" ? c with { Argument = "ubi_com" } : c).ToList(),
            OnRightClick = st.OnRightClick, OnDoubleClick = st.OnDoubleClick, OnVisualEnter = st.OnVisualEnter, Visuals = st.Visuals,
        }).ToList();
        var pos = new H5.Core.Ui.Int2(lan.Window.Rect.X - panel.Window.Rect.X, lan.Window.Rect.Y - panel.Window.Rect.Y + 36);
        var node = Instantiate(template, panel.Window, pos, "OnlineBtn");
        node.SetText("Online");
    }

    public override void _Ready()
    {
        base._Ready();
        // Dev/test hook: `--menu-messages=single,user_campaign` sends those UI messages in order once, as the buttons'
        // reactions would (`--click=` works here too, in game pixels: DevArgs.ToWindow).
        if (Godot.OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--menu-messages=")) is { } arg && !_sentDevMessages)
        {
            _sentDevMessages = true;
            foreach (var m in arg["--menu-messages=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries)) Bus.Send(m);
        }
    }

    static bool _sentDevMessages;

    /// <summary>
    /// The LoadReplay submenu (006924b0): Back (load_replay_back → state 3, Options again), Combat Replay
    /// (replay_combat, 00692150 → the combat replay list, kind 5, mode 0), Dialog Replay (replay_dialog, 00691fa0 → the
    /// dialog scene list, kind 7, <see cref="Cinematics.DialogReplays"/>). GAP: Movie Maker (start_movie_maker, 00692200:
    /// the same list opening the replay screen in mode 1, the camera editor) is not built; its button is disabled.
    /// </summary>
    void AttachLoadReplay()
    {
        Bus.On("load_replay_back", () => UiNavigator.Goto("options"));
        Bus.On("replay_combat", () => Combat.CombatReplays.OpenList(this));
        Bus.On("replay_dialog", () => Cinematics.DialogReplays.OpenList(this));
        if (Find("MovieMakerBtn") is { } b) b.Enabled = false;
    }
}
