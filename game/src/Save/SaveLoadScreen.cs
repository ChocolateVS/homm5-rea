using Godot;
using H5.Core.Ui;
using H5.Save;
using H5Reborn.Adventure;
using H5Reborn.Options;
using H5Reborn.Ui;

namespace H5Reborn.Save;

/// <summary>
/// The stock save and load screens (UI/Save, UI/Load): the saves list on the left (rows
/// in the SavesList/Item format: save name, then time and date; Preselection on hover,
/// Selection on the chosen row), the SaveInfo panel (map name, the save's screenshot,
/// definition rows: map size, players, difficulty, game type, map or campaign
/// description), the name edit line (save screen), and Save/Load, Delete, Back.
/// Overwrite and delete ask first (UI/Common/saveload_resave, saveload_delete).
/// </summary>
public partial class SaveLoadScreen : UiScreen
{
    /// <summary>Save / Load (UI/Save, UI/Load) and LoadCampaign (UI/LoadCampaign, CLoadScreen&lt;SCampaignHeaderInfo&gt;, 007f9480 type 6).</summary>
    /// <summary>LoadCombatReplay: the combat replay list (ID_LOADCOMBATREPLAYSCREEN 007fa140, list kind 5).</summary>
    /// <summary>LoadDialogScene: the Dialog Replay list (ID_LOADDIALOGSCENESCREEN 007f9990, list kind 7, <see cref="Cinematics.DialogReplays"/>).</summary>
    public enum Mode { Save, Load, LoadCampaign, LoadCombatReplay, LoadDialogScene }

    readonly Mode _mode;
    readonly AdventureScreen? _game;
    readonly byte[]? _thumbnail;
    readonly Action _close;
    List<SaveEntry> _entries = new();
    readonly SavesListView _list;
    readonly TextureRect _shot = new() { AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
    UiNode? _definitionItem;
    UiEditLine? _edit;

    /// <summary>Which saves the list shows: network saves only on the network load list, the others elsewhere.</summary>
    readonly bool _network;
    /// <summary>
    /// The hot-seat list (CLoadScreen&lt;SHotSeatHeaderInfo&gt;): 007f9480 builds one load screen per header type — 0
    /// SHeaderInfo (single player menu 0069f110, custom game 00774a60), 2 SLanSaveHeaderInfo, 4 SHotSeatHeaderInfo (the
    /// hot-seat create screen, 0077a7c0), 5 combat replays, 6 SCampaignHeaderInfo, 7 dialog scenes — so hot-seat saves are
    /// listed only here and in hot-seat games.
    /// </summary>
    readonly bool _hotSeat;
    readonly Action<SaveEntry>? _onLoad;

    /// <summary>
    /// Saves kept elsewhere (the online server's list, <see cref="ServerLoadList"/>): the entries come from
    /// <see cref="ExternalSource"/> instead of the profile, Delete goes to <see cref="ExternalDelete"/> and is enabled only where
    /// <see cref="ExternalCanDelete"/> allows it.
    /// </summary>
    public Func<List<SaveEntry>>? ExternalSource { get; init; }
    public Action<SaveEntry>? ExternalDelete { get; init; }
    public Func<SaveEntry, bool>? ExternalCanDelete { get; init; }

    /// <summary>Lists the saves again (an external list that changed).</summary>
    public void Reload()
    {
        var keep = Current?.FileName;
        Refresh(keep);
    }

    public SaveLoadScreen(Mode mode, AdventureScreen? game, byte[]? thumbnail, Action close, bool network = false, Action<SaveEntry>? onLoad = null, bool hotSeat = false)
        : base(mode switch { Mode.Save => "UI/Save.(WindowScreen).xdb", Mode.LoadCampaign => "UI/LoadCampaign.(WindowScreen).xdb", Mode.LoadCombatReplay => "UI/LoadCombatReplay.(WindowScreen).xdb", Mode.LoadDialogScene => "UI/LoadDialogScene.(WindowScreen).xdb", _ => "UI/Load.(WindowScreen).xdb" })
    {
        _network = network || game?.Session.IsRemote == true;
        _hotSeat = hotSeat || game?.Session.IsHotSeat == true;
        _onLoad = onLoad;
        _mode = mode;
        _game = game;
        _thumbnail = thumbnail;
        _close = close;
        // 007fecd0: the saves are items of the saveslist container (cleared, one row each, scrolled by its bar);
        // our rows are drawn by code in its content with the data's Selection / PreSelection markers.
        // Campaign rows (007f6dd0): only the name text; the row's second text is hidden.
        _list = new SavesListView(Find("saveslist") as UiScrollableContainer) { NameOnly = mode is Mode.LoadCampaign or Mode.LoadDialogScene };
        if (_list.Container is { } box) box.Content.AddChild(_list); else Find("saveslist")?.AddChild(_list);
        Find("screenshoot")?.AddChild(_shot);
        _edit = Find("edit") as UiEditLine;
        if (_edit != null) { _edit.MaxLength = 64; _edit.Submitted += _ => DoSave(); }

        _list.Selected += _ => ShowInfo();
        _list.Activated += _ => { if (_mode != Mode.Save) DoLoad(); else DoSave(); };
        Bus.On("close", () => _close());
        Bus.On("save", DoSave);
        Bus.On("load", DoLoad);
        Bus.On("delete", DoDelete);
        Refresh();
    }

    /// <summary>Opens the save or load screen over the adventure map (Esc menu, F6/F7).</summary>
    public static void ShowInGame(AdventureScreen screen, Mode mode)
    {
        // The thumbnail is the map as it looks now, taken before the screen covers it.
        var thumb = mode == Mode.Save ? SaveManager.CaptureThumbnail(screen.GetViewport()) : null;
        SaveLoadScreen? s = null;
        s = new SaveLoadScreen(mode, screen, thumb, () => s!.QueueFree()) { MouseFilter = MouseFilterEnum.Stop };
        screen.DialogLayer.AddChild(s);
    }

    void Refresh(string? select = null)
    {
        if (_mode == Mode.LoadCampaign) { RefreshCampaigns(); return; }
        // The exe keeps separate save/load screens per header type (SHeaderInfo, SLanSaveHeaderInfo, …).
        _entries = ExternalSource != null ? ExternalSource() : SaveSlots.List(SaveManager.Storage).Where(e => (e.Header.Kind == SaveKind.Multiplayer) == _network &&
            (_network || (e.Header.Kind == SaveKind.HotSeat) == _hotSeat)).ToList();
        _list.SetEntries(_entries);
        int index = select != null ? _entries.FindIndex(e => e.FileName == select) : -1;
        _list.Select(index >= 0 ? index : _mode is Mode.Load or Mode.LoadCombatReplay or Mode.LoadDialogScene && _entries.Count > 0 ? 0 : -1);
        if (_mode == Mode.Save && _edit != null && _edit.Value.Length == 0 && _game != null)
            _edit.Value = _game.Session.Map.Name;
        ShowInfo();
    }

    /// <summary>
    /// The Load Campaign list (007f8f20 over 0076f550 = 0076ee60(1)): every user campaign (009d2ad0), one
    /// SCampaignHeaderInfo each (007e5130: the name, description and full name texts of the Campaign at +0x50 / +0xa4 /
    /// +0x5c, the mission count), sorted by the name (007fe6a0 → 007fd210: ordinal wcsncmp, the shorter first on a
    /// tie); the info panel follows the list selection (007fd9c0 → 007fd0b0 / 007f7bb0), the first row selected as on the
    /// other load lists.
    /// </summary>
    void RefreshCampaigns()
    {
        _campaigns = Campaign.CampaignFlow.UserCampaigns.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        _entries = _campaigns.Select(c => new SaveEntry(c.InternalName, new SaveHeader
        {
            Name = c.Name, Kind = SaveKind.Campaign, MissionsCount = c.Missions.Count, CampaignDescription = c.Description,
        })).ToList();
        _list.SetEntries(_entries);
        _list.Select(_entries.Count > 0 ? 0 : -1);
        ShowInfo();
    }

    List<H5.Assets.Scenes.CampaignDef> _campaigns = new();

    SaveEntry? Current => _list.SelectedIndex is int i && i >= 0 && i < _entries.Count ? _entries[i] : null;

    void ShowInfo()
    {
        var e = Current;
        if (e != null && _mode == Mode.Save && _edit != null) _edit.Value = e.Header.Name;
        var h = e?.Header;
        if (h == null && _mode == Mode.Save && _game != null)
        {
            // Nothing selected on the save screen: describe the game about to be saved.
            var m = _game.Session.Map;
            h = new SaveHeader
            {
                MapName = m.Name, MapDescription = m.Description, MapSize = AdventureSave.MapSizeClass(m),
                Players = _game.Session.S.Players.Count, Difficulty = _game.Session.S.Difficulty,
            };
        }
        if (_mode is Mode.LoadCampaign or Mode.LoadCombatReplay)
        {
            // 007f7bb0 → 007f6750: mapname hidden; shortname shown with nametype = UIGameRoot saveload_short_name_types
            // "campaign_name_type" (007fc350) and namevalue = the entry's name (empty without one).
            if (Find("mapname") is { } mn) mn.Visible = false;
            if (Find("shortname") is { } sn)
            {
                sn.Visible = true;
                // The replay list (007f7540 → 007f6750): nametype "combat_name_type", namevalue the short name.
                sn.SetValue("nametype", UiGameRoot.RelatedText("saveload_short_name_types", _mode == Mode.LoadCombatReplay ? "combat_name_type" : "campaign_name_type") ?? "");
                sn.SetValue("namevalue", h?.Name ?? "");
            }
        }
        else if (Find("mapname") is { } mapname) { mapname.Visible = h != null && _mode != Mode.LoadCombatReplay; mapname.SetValue("mapname", h?.MapName ?? ""); }
        _shot.Texture = null;
        if (e != null && e.Header.HasThumbnail && ExternalSource == null)
        {
            try
            {
                var save = SaveArchive.FromBytes(SaveManager.Storage.Read(e.FileName));
                if (save.Parts.TryGetValue(AdventureSave.ThumbnailPart, out var png)) _shot.Texture = Png(png);
            }
            catch (Exception ex) when (ex is SaveCorruptException or IOException) { }
        }
        else if (e == null && _thumbnail != null) _shot.Texture = Png(_thumbnail);
        // Dialog scenes: every header has the source's thumbnail, UIGameRoot ID_DIALOG_SCENE_THUMBNAIL (007e5d80 → header +0x28).
        if (e != null && _mode == Mode.LoadDialogScene) _shot.Texture = UiResources.Instance.Texture(UiGameRoot.Texture("ID_DIALOG_SCENE_THUMBNAIL"));
        ShowDefinition(h);
        // Load Campaign: Delete stays disabled (00803060 enables it only with the screen's +0x270, which 007f9480 → 007ffa10 →
        // 008061a0 → 007f9bb0 leave 0 for this screen; its tooltip TTDelete: "User campaigns can't be deleted").
        if (Find("delete") is { } del) del.Enabled = e != null && _mode != Mode.LoadCampaign && (ExternalCanDelete?.Invoke(e) ?? true);
        if (Find("load") is { } load) load.Enabled = e != null;
    }

    /// <summary>
    /// The save info definition (007fdb40 map saves / 007f7bb0 campaign saves): the definition container is cleared
    /// (slot 0x2c) and gets one UIGameRoot item (slot 8), shown only with a header. Map saves:
    /// ID_SAVELOAD_DEFINITION_ITEM — count (players, hidden when unknown), gametype (UIGameRoot game_type
    /// "game_type_%d", or "campain_game_type", 007f8200), mapsize (map_sizes "size%d", 007f6410), difficulty (hidden
    /// when unknown, 00a33740) and mapdescr. Campaign saves: ID_SAVELOAD_CAMPAIGN_DEFINITION_ITEM — count (missions)
    /// and campaigndescr.
    /// </summary>
    void ShowDefinition(SaveHeader? h)
    {
        if (Find("definition") is not UiScrollableContainer box) return;
        box.ClearItems();
        if (_definitionItem != null) { RemoveInstance(_definitionItem); _definitionItem = null; }
        if (h == null) return;
        bool campaign = h.Kind == SaveKind.Campaign && (h.MissionsCount > 0 || _mode == Mode.LoadCampaign);
        bool replay = _mode == Mode.LoadCombatReplay;
        var item = CreateRootWindow(replay ? "ID_COMBAT_DEFINITION_ITEM" : campaign ? "ID_SAVELOAD_CAMPAIGN_DEFINITION_ITEM" : "ID_SAVELOAD_DEFINITION_ITEM", box.Window);
        if (item == null) return;
        _definitionItem = item;
        UiNode? Part(string row, string child) =>
            item.Window.Children.FirstOrDefault(c => c.Name == row) is { } r
            && r.Children.FirstOrDefault(c => c.Name == child) is { } w ? NodeOf(w) : null;
        void Row(string row, string key, string value, bool shown = true)
        {
            if (item.Window.Children.FirstOrDefault(c => c.Name == row) is { } r && NodeOf(r) is { } n) n.Visible = r.Visible = shown;
            if (shown) Part(row, "value")?.SetValue(key, value);
        }
        if (replay)
        {
            // 007f7540 (ID_COMBAT_DEFINITION_ITEM): arenatype = the arena name, arenasize = arena_size_%d (007f8340, the
            // index is Start's arena-size argument; GAP: what the combat passes there is not traced: the row is hidden),
            // combatdescr = the description (ml_force_split_words).
            Row("arenatype", "arenatype", h.MapName);
            Row("arenasize", "arenasize", "", false);
            if (Part("combatdescr", "value") is { } cd) cd.ForceSplitWords = true;
            Row("combatdescr", "combatdescription", h.MapDescription);
        }
        else if (campaign)
        {
            Row("count", "missionscount", h.MissionsCount.ToString());
            // 007f7bb0 sets ml_force_split_words (and the unread ml_force_split_digits_sequence) to 1 around this text.
            if (Part("campaigndescr", "value") is { } descr) descr.ForceSplitWords = true;
            Row("campaigndescr", "campaigndescription", h.CampaignDescription ?? "");
        }
        else
        {
            Row("count", "playerscount", h.Players.ToString(), h.Players >= 0);
            Row("gametype", "gametype", (UiGameRoot.RelatedText("game_type", h.Kind == SaveKind.Campaign ? "campain_game_type" : $"game_type_{GameType(h.Kind)}") ?? "").Trim());
            Row("mapsize", "mapsize", (UiGameRoot.RelatedText("map_sizes", $"size{Math.Max(0, h.MapSize)}") ?? "").Trim());
            Row("difficulty", "difficulty", CustomGameScreen.DifficultyName(h.Difficulty), h.Difficulty >= 0);
            Row("mapdescr", "mapdescription", h.MapDescription);
        }
        box.AddItem(item);
    }

    /// <summary>game_type_%d: 0 single mission, 2 LAN, 4 hot-seat (our network games are taken as LAN: UNVERIFIED).</summary>
    static int GameType(SaveKind k) => k switch { SaveKind.Multiplayer => 2, SaveKind.HotSeat => 4, _ => 0 };

    static Texture2D? Png(byte[] png)
    {
        var img = new Image();
        return img.LoadPngFromBuffer(png) == Error.Ok ? ImageTexture.CreateFromImage(img) : null;
    }

    void DoSave()
    {
        if (_game == null) return;
        var name = _edit?.Value.Trim() ?? "";
        if (name.Length == 0) name = SaveManager.QuickName;
        if (SaveSlots.FindByName(SaveManager.Storage, name) != null)
            MessageBoxes.YesNo(this, SaveManager.Text("UI/Common/saveload_resave_header.txt", "Save"),
                SaveManager.Text("UI/Common/saveload_resave.txt", "Do you want to rewrite current save?"), yes => { if (yes) Write(name); });
        else Write(name);
    }

    void Write(string name)
    {
        if (SaveManager.Save(_game!, name, _thumbnail) is { } error)
        {
            // 007f6af0: the save error box is 00679150(0, 1) — a warning (ID_WARNING_ICO).
            MessageBoxes.Message(this, SaveManager.Text("UI/SaveLoad/SaveErrorTitle.txt", "Cannot create a save"), error, warning: true);
            return;
        }
        _close();
    }

    void DoLoad()
    {
        if (Current is not { } e) return;
        if (_mode == Mode.LoadCampaign)
        {
            // 00805c10: the type-6 screen is opened with +0x298 set (00699cc0 → 007f9480(…, 1, …)), so no load_shure box;
            // result 2 → 007f8c30: the campaign joins the progress list (0076f560) and the screen closes (00838c10).
            if (_campaigns.FirstOrDefault(c => c.InternalName == e.FileName) is { } camp)
                Campaign.CampaignFlow.TakeInUserCampaign(Campaign.CampaignProfile.Current, camp);
            _close();
            return;
        }
        if (_onLoad != null) { _close(); _onLoad(e); return; }
        // 00805c10: a save that fails its check (00805d50) gets 00679150(question 0, warning 0) — a plain message box,
        // text UIGameRoot save_wrong, caption UIGameRoot error (UI/Common/error.txt).
        if (SaveManager.Load(e.FileName) is { } error)
            MessageBoxes.Message(this, SaveManager.Text("UI/Common/error.txt", "Error"), error);
    }

    void DoDelete()
    {
        if (Current is not { } e) return;
        MessageBoxes.YesNo(this, SaveManager.Text("UI/Common/saveload_delete_caption.txt", "Delete save"),
            SaveManager.Text("UI/Common/saveload_delete.txt", "Do you want to delete current save?"), yes =>
            {
                if (!yes) return;
                if (ExternalDelete != null) { ExternalDelete(e); return; }
                SaveManager.Storage.Delete(e.FileName);
                Refresh();
            });
    }
}

/// <summary>
/// The saves list rows (UI/SaveLoad/SavesList/Item: 235x40, name over time/date) in the content of the saveslist
/// container: content size = rows × 40, scrolled by the container's bar; the selected / hovered row carries the
/// container's Selection / PreSelection marker (00888da0 → 00887850; selecting does not scroll).
/// </summary>
public partial class SavesListView : Control
{
    const float RowH = 40, RowW = 235;
    readonly string _nameFormat = UiResources.Instance.Text("UI/SaveLoad/SavesList/Item/name.txt") ?? "<body><value=savename>";
    readonly string _dateFormat = UiResources.Instance.Text("UI/SaveLoad/SavesList/Item/description.txt") ?? "<body_bright><value=thour>:<value=tminute> <value=tday>/<value=tmonth>/<value=tyear>";
    List<SaveEntry> _entries = new();
    int _hoverRow = -1;

    /// <summary>Rows with the name only (the campaign list, 007f6dd0 hides the row's second text).</summary>
    public bool NameOnly { get; init; }

    public UiScrollableContainer? Container { get; }
    public int? SelectedIndex { get; private set; }
    public event Action<int>? Selected;
    public event Action<int>? Activated;

    public SavesListView(UiScrollableContainer? container)
    {
        Container = container;
        MouseFilter = MouseFilterEnum.Pass;
        TextureFilter = TextureFilterEnum.ParentNode;
        if (container == null) { AnchorRight = 1; AnchorBottom = 1; ClipContents = true; }
    }

    public void SetEntries(List<SaveEntry> entries)
    {
        _entries = entries;
        _hoverRow = -1;
        Size = new Vector2(RowW, entries.Count * RowH);
        if (Container != null) { Container.ScrollPosition = 0; Container.SetContentSize(entries.Count * RowH); Container.Preselect(null); }
        QueueRedraw();
    }

    static Rect2 RowRect(int r) => new(0, r * RowH, RowW, RowH);

    /// <summary>The rows' save names and centres (local), for the UI-script driver (game/src/Dev/UiScript.cs).</summary>
    public IEnumerable<(string Name, Vector2 Center)> RowNames() =>
        _entries.Select((e, r) => (e.Header.Name, RowRect(r).GetCenter()));

    public void Select(int index)
    {
        SelectedIndex = index >= 0 && index < _entries.Count ? index : null;
        Container?.Select(SelectedIndex is int i ? RowRect(i) : null);
        QueueRedraw();
    }

    int RowAt(Vector2 p) => p.X < 0 || p.X > RowW || p.Y < 0 ? -1 : (int)(p.Y / RowH) is var r && r < _entries.Count ? r : -1;

    public override void _Draw()
    {
        for (int r = 0; r < _entries.Count; r++)
        {
            float y = r * RowH;
            var h = _entries[r].Header;
            var t = h.SavedUtc.ToLocalTime();
            var values = new Dictionary<string, string>
            {
                ["savename"] = Escape(h.Name),
                ["thour"] = t.Hour.ToString("00"), ["tminute"] = t.Minute.ToString("00"),
                ["tday"] = t.Day.ToString("00"), ["tmonth"] = t.Month.ToString("00"), ["tyear"] = t.Year.ToString(),
            };
            BitmapTextLayout.Build(_nameFormat, values, new Rect2(0, y, RowW, 22), UiAlign.LowEnd, wrap: false).Draw(this);
            if (!NameOnly) BitmapTextLayout.Build(_dateFormat, values, new Rect2(0, y + 20, RowW - 1, 24), UiAlign.LowEnd, wrap: false).Draw(this);
        }
    }

    static string Escape(string s) => s.Replace('<', '‹').Replace('>', '›');

    void Hover(int row)
    {
        if (row == _hoverRow) return;
        _hoverRow = row;
        Container?.Preselect(row >= 0 && row != SelectedIndex ? RowRect(row) : null);
    }

    public override void _GuiInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseMotion mm:
                Hover(RowAt(mm.Position));
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } mb:
                int hit = RowAt(mb.Position);
                if (hit < 0) break;
                Select(hit);
                Container?.Preselect(null);
                Selected?.Invoke(hit);
                if (mb.DoubleClick) Activated?.Invoke(hit);
                AcceptEvent();
                break;
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationMouseExit) Hover(-1);
    }
}

/// <summary>The hot-seat load list (CLoadScreen&lt;SHotSeatHeaderInfo&gt;, 007f9480 type 4) opened by Load on UI/HotSeat (0077a7c0).</summary>
public static class HotSeatLoadList
{
    public static Control Open()
    {
        SaveLoadScreen? s = null;
        s = new SaveLoadScreen(SaveLoadScreen.Mode.Load, null, null, () => UiNavigator.CloseOverlay(s!), hotSeat: true);
        return s;
    }
}

/// <summary>The network game load list (CLoadScreen&lt;SLanSaveHeaderInfo&gt;) opened by Load on UI/MPCreate.</summary>
public static class NetLoadList
{
    public static Control Open(Action<SaveEntry> load)
    {
        SaveLoadScreen? s = null;
        s = new SaveLoadScreen(SaveLoadScreen.Mode.Load, null, null, () => UiNavigator.CloseOverlay(s!), network: true, onLoad: load);
        return s;
    }
}
