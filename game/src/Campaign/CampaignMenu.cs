using Godot;
using H5Reborn.Ui;
using H5Reborn.Ui.Screens;

namespace H5Reborn.Campaign;

/// <summary>
/// Drives the main menu's campaign panels (UI/MainMenu2 SelectCampaign / SelectMission):
/// Single Player → Campaign shows the SelectCampaign "MenuPanel" (the standard set's six
/// campaign blocks; MenuPanelNN are the user-campaign variants), each block
/// showing the campaign name on its button and the hero (NameComment) below; locked
/// campaigns (dependencies not completed) are disabled. Choosing a campaign shows its
/// missions the same way (completed missions and the next one are enabled), and choosing
/// a mission opens the PWL screen.
/// </summary>
public static class CampaignMenu
{
    /// <summary>Set before switching to the main menu to land on the campaign list.</summary>
    public static bool OpenOnStart;

    /// <summary>With <see cref="OpenOnStart"/>: land on the user-campaign list (the finished mission was a user campaign's).</summary>
    public static bool OpenUserList;

    /// <summary>
    /// Set before switching to the main menu to land on this campaign's mission list (menu state 5, 00695290 →
    /// 0069b980 with the selected campaign): after a lost mission (00693370).
    /// </summary>
    public static string? OpenMissionsOf;

    /// <summary>The select-campaign submenu's message flag (+0x48, set by 00699b90 from the mission-won handler 00693370).</summary>
    public static bool PendingCompletionMessage;

    static readonly string[] Panels =
    {
        "Main", "SinglePlayer", "MultiPlayer", "SelectCampaign", "SelectMission", "HotSeatSubMenu", "LoadReplay",
    };

    public static void Attach(MainMenuScreen menu)
    {
        H5.Assets.Scenes.CampaignDef? current = null;
        var profile = CampaignProfile.Current;
        // Dev (screenshots): H5_CAMPAIGN_COMPLETE_MSG=1 opens the list as after winning a campaign's last mission.
        if (System.Environment.GetEnvironmentVariable("H5_CAMPAIGN_COMPLETE_MSG") == "1") OpenOnStart = PendingCompletionMessage = true;

        // The submenu's mode (+0x4c): 0 the standard set (state 4, "campaign"), 1 the user campaigns (state 0xb,
        // "user_campaign": 0069f8a9). 0069a600 takes the list 0076f380 (mode 0) / 0076f3f0 (mode 1).
        bool user = false;

        void ShowCampaigns()
        {
            menu.ShowOnly("SelectCampaign", Panels);
            IReadOnlyList<H5.Assets.Scenes.CampaignDef> list = user ? CampaignFlow.UserMenuCampaigns(profile) : CampaignFlow.Campaigns;
            var select = menu.Find("SelectCampaign")!;
            // 00699dc0 / 0069a600: the standard campaign set uses the single "MenuPanel" (6 blocks, no
            // Load Campaign); the user campaigns use MenuPanel%02d with the list's count + 1 (MenuPanel01: Back and
            // Load Campaign only, MenuPanelNN: NN − 1 blocks). 0069a290 takes the panel's CampaignBlock01.. children;
            // block i shows campaign i while i < the set's count.
            string panelName = user ? $"MenuPanel{list.Count + 1:00}" : "MenuPanel";
            foreach (var child in select.GetChildren())
                if (child is UiNode n && n.Name.ToString().StartsWith("MenuPanel")) n.Visible = n.Name == panelName;
            var panel = menu.Find($"SelectCampaign/{panelName}");
            if (panel == null) return;
            for (int i = 0; ; i++)
            {
                var block = Child(panel, $"CampaignBlock{i + 1:00}");
                if (block == null) break;
                if (i >= list.Count) { block.Visible = false; continue; }
                var c = list[i];
                block.Visible = true;
                var btn = Child(block, "SelectCampaignBtn");
                btn?.SetText(c.Name);
                btn?.SetMeta("campaign", c.InternalName);
                if (btn != null) btn.Enabled = CampaignFlow.IsUnlocked(c, profile);
                Child(block, "CampaignDescView")?.SetText("<menu_small>" + c.Comment);
            }
            UpdateSetup(menu, profile);
            // GAP (inferred, AUDIT_CAMPAIGN "MMH55 tabs at open"): no exe path that runs a visual state at creation
            // was found (CWindowMSButton constructor 00b94cf0; group lookup = CWindowScreen vf 0x68 004885f0 creates
            // the group with no selection (+0x24 = 0); member insert 00b91cc0 / 00b91450; group select 00b910d0 /
            // 00b91250 is reached only from the press path 00b92e00 and the tab control 00d0a4d0). Taken literally that
            // leaves MMH55's three Visible lists (Campaign_H5 / _H5A1 / _H5A2) drawn over each other, which the data
            // cannot intend; so each button's current state's VisualOnEnterState is applied (all lists hidden) and the
            // first tab of each radio group is selected as if clicked (its list shown).
            ApplyVisualStates(panel);
            SelectFirstTabs(panel);
            // 0069a920 (submenu shown): with the message flag set, a message box with the UIGameRoot related texts
            // SELECT_CAMPAIGN — the standard set's submenu (mode +0x4c = 0) T_NEW_CAMPAIGN_HEADER / _TEXT, the
            // user-campaign one (mode 1) T_CAMPAIGN_COMPLETE_HEADER / _TEXT — then the flag is cleared.
            // The box itself (00677a90 / 006792d0) is taken as the common message box.
            if (PendingCompletionMessage)
            {
                PendingCompletionMessage = false;
                string key = user ? "T_CAMPAIGN_COMPLETE" : "T_NEW_CAMPAIGN";
                Options.MessageBoxes.Message(menu, UiGameRoot.RelatedText("SELECT_CAMPAIGN", key + "_HEADER")?.Trim() ?? "",
                    UiGameRoot.RelatedText("SELECT_CAMPAIGN", key + "_TEXT")?.Trim() ?? "");
            }
            // Dev (screenshots): `--campaign-tab=Btn_Campaign_H5A2` clicks that tab.
            if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--campaign-tab=")) is { } tab && Child(panel, tab[15..]) is { } tabBtn)
                tabBtn.Activate();
        }

        void ShowMissions(H5.Assets.Scenes.CampaignDef c)
        {
            current = c;
            menu.ShowOnly("SelectMission", Panels);
            menu.Find("SelectMission/CampaignNameView")?.SetText("<h2><color_header><outline>" + c.FullName);
            var panel = menu.Find("SelectMission/MenuPanel");
            if (panel == null) return;
            for (int i = 0; i < 5; i++)
            {
                var block = Child(panel, $"MissionBlock{i + 1:00}");
                if (block == null) continue;
                if (i >= c.Missions.Count) { block.Visible = false; continue; }
                var m = c.Missions[i];
                block.Visible = true;
                var btn = Child(block, "SelectMissionBtn");
                btn?.SetText(m.Name);
                btn?.SetMeta("mission", i);
                if (btn != null) btn.Enabled = CampaignFlow.IsMissionAvailable(c, i, profile);
                Child(block, "MissionDescView")?.SetText("<menu_small>" + m.Description);
            }
            UpdateSetup(menu, profile);
        }

        menu.Bus.On("campaign", () => { user = false; ShowCampaigns(); });
        menu.Bus.On("user_campaign", () => { user = true; ShowCampaigns(); });
        menu.Bus.On("select_campaign_back", () => { menu.ShowOnly("SinglePlayer", Panels); UpdateSetup(menu, CampaignProfile.Current); });
        // Load Campaign (LoadCampaignBtn → select_load_user_campaign, 0069a120 → 00699cc0 → 007f9480 type 6): the
        // CLoadScreen<SCampaignHeaderInfo> list; a loaded campaign joins the menu's list, which is rebuilt (0069a020).
        menu.Bus.On("select_load_user_campaign", () =>
        {
            Save.SaveLoadScreen? s = null;
            s = new Save.SaveLoadScreen(Save.SaveLoadScreen.Mode.LoadCampaign, null, null, () =>
            {
                UiNavigator.CloseOverlay(s!);
                if (user) ShowCampaigns();
            });
            UiNavigator.ShowOverlay(s);
        });
        menu.Bus.On("select_mission_back", ShowCampaigns);
        menu.Bus.On("campaign_selected", (_, node) =>
        {
            if (node?.HasMeta("campaign") == true && CampaignFlow.Find(node.GetMeta("campaign").AsString()) is { } c) ShowMissions(c);
        });
        menu.Bus.On("mission_selected", (_, node) =>
        {
            if (current == null || node?.HasMeta("mission") != true) return;
            CampaignFlow.OpenPwl(menu, current.InternalName, node.GetMeta("mission").AsInt32());
        });

        if (OpenMissionsOf is { } missionsOf)
        {
            OpenMissionsOf = null;
            if (CampaignFlow.Find(missionsOf) is { } mc)
            {
                user = CampaignFlow.UserCampaigns.Contains(mc);
                ShowMissions(mc);
            }
        }
        else if (OpenOnStart)
        {
            OpenOnStart = false;
            user = OpenUserList;
            OpenUserList = false;
            ShowCampaigns();
        }
    }

    /// <summary>Setvar holding the campaign difficulty (H5_Game.exe 00665f80; stock default_profile value 1).</summary>
    public const string DifficultyVar = "select_campaign_mission_difficulty";

    /// <summary>Difficulty items (UIGameDifficultyInfo: easy, normal, hard, heroic; the exe's count is 4, 008478d0).</summary>
    static readonly string[] DifficultyIds = { "EASY", "NORMAL", "HARD", "HEROIC" };

    /// <summary>
    /// The campaign difficulty as the combo shows it (00698410): the var, or 0 when it is outside the items.
    /// </summary>
    public static int Difficulty
    {
        get
        {
            int v = (int)Options.OptionsStore.GetFloat(DifficultyVar, 1);
            return v >= 0 && v < DifficultyIds.Length ? v : 0;
        }
    }

    static List<string> DifficultyItems()
    {
        const string table = "GameMechanics/RefTables/UIGameDifficultyInfo.xdb";
        var xdb = Game.Instance.Xdb;
        var items = Game.Instance.Fs.Exists(table) ? xdb.Load(table).Root?.Element("objects")?.Elements("Item").ToList() : null;
        return DifficultyIds.Select(id =>
        {
            var obj = items?.FirstOrDefault(i => (string?)i.Element("ID") == "UI_GAME_DIFFICULTY_" + id)?.Element("obj");
            string? Read(string field) => xdb.ReadText((string?)obj?.Element(field)?.Attribute("href"), table)?.Trim();
            return Read("NameFileRef") ?? id;
        }).ToList();
    }

    /// <summary>
    /// The single-player submenu's SetupPanel (0069f2e0 → 00698600(SinglePlayer, 1)): filled whenever the submenu is
    /// shown, so its DifficultyCombo is not empty before a campaign screen was visited.
    /// </summary>
    public static void RefreshSetup(MainMenuScreen menu) => UpdateSetup(menu, CampaignProfile.Current);

    /// <summary>
    /// SetupPanel (00698600): profile name, ChangeProfile button, and the DifficultyCombo filled with the
    /// difficulty names; choosing one (difficulty_changed, 006984b0) stores the index in the setvar.
    /// </summary>
    static bool IsUnder(Node n, string name)
    {
        for (var p = n.GetParent(); p != null; p = p.GetParent()) if (p.Name == name) return true;
        return false;
    }

    static void UpdateSetup(MainMenuScreen menu, CampaignProfile profile)
    {
        foreach (var view in menu.FindAll("ProfileNameView")) view.SetText("<h3><color_title>" + profile.Name);
        // 00698600's third argument enables ChangeProfileBtn (button vf 0x3c = 00b95010, false → state 3): the
        // single-player menu (0069f2e0) passes 1, the campaign (00699dc0 … 0069a003) and mission (0069bbb0) submenus 0.
        foreach (var btn in menu.FindAll("ChangeProfileBtn"))
            btn.Enabled = !IsUnder(btn, "SelectCampaign") && !IsUnder(btn, "SelectMission");
        var items = DifficultyItems();
        foreach (var node in menu.FindAll("DifficultyCombo"))
        {
            if (node is not UiComboBox combo) continue;
            combo.SetItems(items, Difficulty);
            if (combo.HasMeta("h5_difficulty")) continue;
            combo.SetMeta("h5_difficulty", true);
            combo.SelectionChanged += i =>
            {
                Options.OptionsStore.Set(DifficultyVar, i.ToString());
                Options.OptionsStore.Save();
            };
        }
    }

    /// <summary>
    /// MMH55's MenuPanel groups the campaigns under tab buttons (Btn_Campaign_H5/H5A1/H5A2, one radio group) whose
    /// visual states show or hide their list (VisualOnEnterState → UI_SHOW_WINDOW). GAP (inferred): the current
    /// state's commands are applied when the panel opens (the exe's initial visual-state pass, if any, is not traced).
    /// </summary>
    static void ApplyVisualStates(Node root)
    {
        foreach (var c in root.GetChildren())
        {
            if (c is UiNode n && n.Window.ButtonStates.Count > n.State && n.Window.ButtonStates[n.State].OnVisualEnter.Count > 0) n.SetState(n.State);
            ApplyVisualStates(c);
        }
    }

    /// <summary>
    /// GAP (inferred): a radio group (ButtonGroupID != 0) of buttons with visual-state commands and no member in
    /// state 1 gets its first member (data order) put in state 1, as a click would (00b92e00 / 00b910d0), so one
    /// tab's list shows at open. Stock data has no such group.
    /// </summary>
    static void SelectFirstTabs(Node root)
    {
        var groups = new Dictionary<int, List<UiNode>>();
        // Data order (the parent's Children list): the scene keeps children back-to-front, which is not it (UiLayout).
        var order = (root as UiNode)?.Window.Children;
        foreach (var n in root.GetChildren().OfType<UiNode>().OrderBy(n => order?.IndexOf(n.Window) ?? 0))
            if (n.Window.ButtonGroupId != 0 && n.Window.ButtonStates.Count > 1 && n.Window.ButtonStates[1].OnVisualEnter.Count > 0)
                (groups.TryGetValue(n.Window.ButtonGroupId, out var l) ? l : groups[n.Window.ButtonGroupId] = new()).Add(n);
        foreach (var g in groups.Values)
            if (!g.Any(b => b.State == 1)) g[0].SetState(1);
        foreach (var c in root.GetChildren()) SelectFirstTabs(c);
    }

    static UiNode? Child(Node parent, string name)
    {
        foreach (var c in parent.GetChildren())
        {
            if (c is UiNode u && u.Name.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)) return u;
            if (Child(c, name) is { } deep) return deep;
        }
        return null;
    }
}
