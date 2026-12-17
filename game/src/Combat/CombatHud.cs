using Godot;
using H5.Combat;
using H5.Core.Ui;
using H5.Core.Xdb;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The stock combat HUD (UI/CombatScreen-Heavy): jog dial wired by the data's
/// message names, the ATB bar with original portraits in predicted turn order,
/// the prediction line and combat log, the tactics placement bar, plus unit info,
/// spell list and results panels drawn with original fonts and textures.
/// </summary>
public partial class CombatHud : Control
{
    readonly CombatScreen _screen;
    public UiScreen Screen { get; }
    public CombatLog Log { get; }
    /// <summary>Luck roll seen just before the next damage event (for the log wording).</summary>
    public int PendingLuck;

    readonly List<AtbIcon> _icons = new();
    Label? _desync;
    Control? _spellPanel, _infoPanel, _resultsPanel;
    BattlePhase _phase = BattlePhase.Tactics;
    bool _logVisible;
    int _activeActor = int.MinValue;

    /// <summary>The strip's icon pitch (+0x38): the config variable ATBBar_Icon_Width (DAT_00f32d04, default 59,
    /// registered by 00563d20; no data cfg sets it) plus the spacing S (+0x6c, DAT_00fd6be4: 0, its setter 005627d0 has
    /// no caller). Only the combat replay screen (007afe50) changes the variable, to its own prototype's width.</summary>
    const int IconStep = 59;
    /// <summary>
    /// The visible icon count (+0x34, 0055fd40 for IconContainer / IconView / IconPrototype): IconView width / (S + pitch),
    /// plus one when the remainder (width mod pitch) exceeds prototype width − pitch + 1 — stock 592 → 10, MMH 5.5 1062 → 18.
    /// </summary>
    int IconCount = 10;

    static readonly string[] TacticsButtons = { "OnJog-StartCombat", "OnJog-NextCreature" };

    public CombatHud(CombatScreen screen)
    {
        _screen = screen;
        Name = "Hud";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;

        // The replay screen (007b06b0) is UI/CombatReplay: the combat HUD's ATB bar and log with the replay jog dial.
        Screen = new UiScreen(IsReplay ? "UI/CombatReplay.(WindowScreen).xdb" : "UI/CombatScreen-Heavy.(WindowScreen).xdb");
        AddChild(Screen);
        _timeViews = new CombatTimeViews(screen, Screen);
        AddChild(_timeViews);
        foreach (var hidden in new[] { "RunesBar", "RunesBarSnapBottomPlace", "dndicon", "cursor_prediction", "Face", "TacticPhaseMarker", "OnJog-AtbToggle", "LogWindow", "OnJog-Special" })
            Screen.SetVisible(hidden, false);

        Log = new CombatLog(Screen);
        var bus = Screen.Bus;
        if (IsReplay)
        {
            AttachReplay(bus);
            BuildAtbIcons();
            return;
        }
        bus.On("Combat_Defend", _screen.CmdDefend);
        bus.On("Combat_SpellBook", ToggleSpells);
        bus.On("Combat_Retreat", _screen.CmdSurrender);
        bus.On("Combat_AutoCombat", _screen.CmdAutoCombat);
        bus.On("Combat_OptionsMenu", ShowOptions);
        bus.On("Combat_SpecialAbility", _screen.CmdSpecial);
        bus.On("autoplace_army", _screen.CmdAutoplace);   // OnJog-StartCombat: "Auto place creatures"
        bus.On("autoplace_army_force", _screen.CmdAutoplace);
        bus.On("confirm_placement", () => _screen.CmdEndTactics());
        bus.On("switch_atb_log", ToggleLog);
        // ATB scroll buttons (ATBBar/ScrollLeft|Right → UISRunReaction atb_scroll_left|right).
        bus.On("atb_scroll_left", () => AtbScrollMessage(true, false));
        bus.On("atb_scroll_right", () => AtbScrollMessage(false, true));
        bus.On("atb_scroll_left_reverse", () => AtbScrollMessage(false, false));
        bus.On("atb_scroll_right_reverse", () => AtbScrollMessage(false, false));
        UiMessageBus.Unhandled += OnUnhandled;

        BuildAtbIcons();
    }

    public override void _ExitTree() => UiMessageBus.Unhandled -= OnUnhandled;

    int _retreatCode = -1;
    bool _retreatBusy;
    bool? _autoState;

    double _devClock;
    int _devHoldStage;

    readonly CombatTimeViews _timeViews;

    public override void _Process(double delta)
    {
        UpdateAtbScroll(delta);
        UpdateStrip(delta);
        _timeViews.Update(_largeActor);
        if (IsReplay) { UpdateReplayButtons(); return; }
        if (CombatLauncher.AtbHold is { } hold && _devHoldStage < 2)
        {
            _devClock += delta;
            if (Screen.Find(hold.Button) is { } btn)
            {
                var center = btn.GetGlobalRect().GetCenter();
                if (_devHoldStage == 0 && _devClock >= hold.Start)
                {
                    _devHoldStage = 1;
                    Input.ParseInputEvent(new InputEventMouseMotion { Position = center, GlobalPosition = center });
                    Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = center, GlobalPosition = center });
                    GD.Print($"[H5] atb-hold press {hold.Button} index={_atbScroll} max={_atbMaxScroll}");
                }
                else if (_devHoldStage == 1 && _devClock >= hold.Start + hold.Hold)
                {
                    _devHoldStage = 2;
                    Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = center, GlobalPosition = center });
                    GD.Print($"[H5] atb-hold release {hold.Button} index={_atbScroll} pos={_atbPos}");
                }
            }
        }
        // Retreat button availability and tooltip (exe FUN_00540090 on FUN_0053feb0's code).
        // 00540090 (0054014b..0054016f): enabled with code 0 and not busy (0053eaf0).
        UpdateJogButtons();
        int code = RetreatDialog.RefusalCode(_screen, _screen.IsPlaying);
        bool fleeBusy = _phase != BattlePhase.Tactics && _screen.RotatorBusy;
        if ((code != _retreatCode || fleeBusy != _retreatBusy) && Screen.Find("OnJog-Flee") is { } flee)
        {
            _retreatCode = code;
            _retreatBusy = fleeBusy;
            RetreatDialog.ApplyButton(flee, code);
            if (fleeBusy) flee.Enabled = false;
        }
        // The auto-combat jog button is a two-state toggle (Combat_AutoCombat in both states):
        // its state shows whether auto-combat is running.
        bool auto = CombatScreen.Autoplay;
        if (auto != _autoState && Screen.Find("OnJog-AutoCombat") is { } ab)
        {
            _autoState = auto;
            ab.SetState(auto ? 1 : 0);
        }
    }

    /// <summary>The spell book page of a battle's own heroes (no adventure hero behind them): bookmark and first-spell
    /// indices by "side:hero", as the exe keeps them on the combat hero's IHero for the battle (00683040 → 0067fc80).</summary>
    readonly Dictionary<string, (int Bookmark, IReadOnlyList<int> First)> _duelBookPages = new();

    void OnUnhandled(UiCommand cmd)
    {
        // OnJog-Wait sends "input_Combat_Wait0" through UISSendGameMessage.
        if (cmd.Argument.Contains("Combat_Wait", StringComparison.OrdinalIgnoreCase)) _screen.CmdWait();
    }

    // ---------------------------------------------------------------- phase / layout

    public void OnPhase(BattlePhase phase)
    {
        _phase = phase;
        Refresh();
    }

    public void Refresh()
    {
        var s = _screen.Session.Battle.State;
        _phase = s.Phase;
        bool tactics = _phase == BattlePhase.Tactics;
        // The jog in the tactics phase (005464a0's first branch, 005468e3..00546b46): Spellbook, Special, Defend and the
        // ATB toggle are hidden, Start combat / Next creature take the places of Defend / Spellbook, and Wait stays,
        // disabled (0x3c(0), no hide). Flee is always shown (00540090: vf 0x44(1), enabled by 0053feb0's code — 5 in the
        // tactics phase, tooltip CANT_RETREAT_TACTICS_MODE); nothing hides Auto combat and Menu.
        Screen.SetVisible("OnJog-Defend", !tactics);
        foreach (var b in new[] { "OnJog-Wait", "OnJog-AutoCombat", "OnJog-Flee", "OnJog-Menu" }) Screen.SetVisible(b, true);
        if (Screen.Find("OnJog-Wait") is { } waitBtn) waitBtn.Enabled = !tactics;
        foreach (var b in TacticsButtons) Screen.SetVisible(b, tactics);
        Screen.SetVisible("PlacementBar", tactics);
        // exe 00545ae0: the log flag (+0x454, toggled by switch_atb_log 0053de10) shows the LogWindow (+0x448) over the
        // icon strip and, through the bar helper 0055dc70, hides only the helper's two scroll buttons (+0x1c / +0x20,
        // 0055df40: ScrollLeft / ScrollRight); the ATBBar frame, the large icon and the PredictionBox stay.
        // The same routine gives the ATBBar (vf 0x44 at 00545e28) and the PredictionBox (vf 0x44 at 00545ff2) one value,
        // shown = the ATB-open flag && !(combat vf 0xb8, the tactics placement): both hide in the tactics phase, the log
        // line ("Combat started.") and its LogHider button with them.
        Screen.SetVisible("ATBBar", !tactics);
        Screen.SetVisible("PredictionBox", !tactics);
        Screen.SetVisible("ScrollLeft", !tactics && !_logVisible);
        Screen.SetVisible("ScrollRight", !tactics && !_logVisible);
        Screen.SetVisible("LogWindow", !tactics && _logVisible);
        // FUN_0053f730 (AbilityBook.ButtonFor) on the controlled unit (+0x2ac): heroes get the Spellbook (hero abilities
        // are book entries); a creature gets Special for a lone ability, the Spellbook for spells or several abilities,
        // neither flag for nothing usable; no controlled unit (not a local side's turn): neither flag.
        _jogButton = AbilityBook.Button.None;
        _jogSpecial = null;
        if (!tactics && _screen.Session.Battle.GetLegalActions() is { } la && _screen.Session.LocalSides.Contains(la.Side))
            (_jogButton, _jogSpecial) = AbilityBook.ButtonAndSpecial(_screen.Session.Battle, la);
        if (tactics) { Screen.SetVisible("OnJog-Special", false); Screen.SetVisible("OnJog-Spellbook", false); Screen.SetVisible("OnJog-AtbToggle", false); }
        else UpdateJogButtons();
        if (tactics) FillPlacementBar();
        UpdateAtb();
    }

    AbilityBook.Button _jogButton = AbilityBook.Button.None;

    /// <summary>
    /// The lone ability OnJog-Special stands for. 005464a0 at 00546c16: with the special flag (+0x2bf) and a creature
    /// acting, OnJog-Special gets a clicking tooltip creator (006b7c80) over 009bd550(the unit, its vf 0x248 entry) — an
    /// SSpellTooltip whose prediction (009bbba0), affections (009bda30 / 009bd190 per side) and caster rune cost
    /// (00419ad0) are not ported: the record is the no-owner one (<see cref="SpellTooltip.Record"/>).
    /// </summary>
    string? _jogSpecial;
    bool _jogSpecialTip;

    /// <summary>
    /// The jog buttons of the battle phase, set every frame by 005464a0's normal path (00546b47..00546e36). busy =
    /// 0053eaf0 (the triple-duel rotators' pending choice, <see cref="CombatScreen.RotatorBusy"/>); command = the input
    /// mode +0x2e0 &amp; 0x188 (0x80 / 0x100 / 8 of 005446c0: a unit of a side this client controls is to act and nothing
    /// plays, <see cref="CombatScreen.AwaitsCommand"/>). The controlled unit +0x2ac is cleared in the other modes, so the
    /// flags +0x2be (book) / +0x2bf (special) are then 0. Spellbook: shown with book or without special, enabled with
    /// book and not busy; Special: shown with special and not busy (its enabling untouched); Defend: shown, enabled with
    /// command and not busy; Wait: enabled with command and not busy; AtbToggle: shown while not busy. Window vf 0x44 =
    /// show (00a50040: byte +0x70), vf 0x3c = enable (00b95010 → 00a50e90: byte +200).
    /// </summary>
    void UpdateJogButtons()
    {
        if (_phase == BattlePhase.Tactics) return;
        bool busy = _screen.RotatorBusy, command = _screen.AwaitsCommand;
        var kind = command ? _jogButton : AbilityBook.Button.None;
        bool book = kind == AbilityBook.Button.Spellbook, special = kind == AbilityBook.Button.Special;
        SetJog("OnJog-Spellbook", book || !special, book && !busy);
        SetJog("OnJog-Special", special && !busy, null);
        if (!_jogSpecialTip && Screen.Find("OnJog-Special") is { } sb)
        {
            _jogSpecialTip = true;
            SpellTooltip.Set(sb, () => _jogButton == AbilityBook.Button.Special ? SpellTooltip.Record(_jogSpecial) : null);
        }
        SetJog("OnJog-Defend", true, command && !busy);
        SetJog("OnJog-Wait", null, command && !busy);
        SetJog("OnJog-AtbToggle", !busy, null);
    }

    void SetJog(string name, bool? visible, bool? enabled)
    {
        if (Screen.Find(name) is not { } b) return;
        if (visible is bool v && b.Visible != v) b.Visible = v;
        if (enabled is bool e && b.Enabled != e) b.Enabled = e;
    }

    internal void ToggleLogPublic() => ToggleLog();
    internal void ToggleSpellsPublic() => ToggleSpells();

    UiScreen? _escMenu;

    /// <summary>
    /// The stock in-game menu (UI/EscMenu, CEscMenuScreen built by 0075a9c0 in mode 1 from the combat Esc handler
    /// 005451d0; layout 00759d90): Save disabled, Restart mission hidden, Surrender (the concede-the-game button,
    /// not the combat ransom) shown but disabled, Return to game / Main menu / Quit to Windows / Options enabled.
    /// Main menu (00758460) asks T_EXIT_TO_MAIN_MENU_QUESTION / _TITLE; Yes (0075aed0) opens the main menu and drops
    /// the whole game without resolving the battle. Quit (00758280 → 00689790) goes through the ExitGameQuestion
    /// screen (UI/ExitGameQuestion T_HEADER / T_QUESTION) while a game runs.
    /// </summary>
    public void ShowOptions()
    {
        if (_escMenu != null) { CloseOptions(); return; }
        if (IsReplay) { ShowReplayMenu(); return; }
        var menu = new UiScreen("UI/EscMenu.(WindowScreen).xdb") { MouseFilter = MouseFilterEnum.Stop };
        if (menu.Find("SaveBtn") is { } save) save.Enabled = false;
        // Load keeps the rule of the adventure-map menu (layout 00759d90: LoadBtn stays enabled when the menu owner's
        // vf 0x30 and the game-wide flag 0058bb20 hold; mode 1 only turns Save off, hides Restart and shows the
        // disabled Surrender): a battle of a local adventure game can load a save, as on the map.
        if (menu.Find("LoadBtn") is { } load) load.Enabled = _screen.CanLoadGame;
        menu.Bus.On("load", () => { CloseOptions(); ShowLoadScreen(); });
        if (menu.Find("RestartMissionBtn") is { } restart) restart.Visible = false;
        if (menu.Find("Surrender") is { } surrender) { surrender.Visible = true; surrender.Enabled = false; }
        const string escTexts = "UI/EscMenu/RelatedTexts.(WindowRelatedTexts).xdb";
        const string exitTexts = "UI/ExitGameQuestion/Texts.(WindowRelatedTexts).xdb";
        menu.Bus.On("return_to_game", CloseOptions);
        menu.Bus.On("main_menu", () =>
            Options.MessageBoxes.YesNo(menu, UiGameRoot.RelatedTextAt(escTexts, "T_EXIT_TO_MAIN_MENU_TITLE") ?? "",
                UiGameRoot.RelatedTextAt(escTexts, "T_EXIT_TO_MAIN_MENU_QUESTION") ?? "",
                yes => { if (yes) { CloseOptions(); _screen.LeaveToMainMenu(); } }));
        menu.Bus.On("exit_to_windows", () =>
            Options.MessageBoxes.YesNo(menu, UiGameRoot.RelatedTextAt(exitTexts, "T_HEADER") ?? "",
                UiGameRoot.RelatedTextAt(exitTexts, "T_QUESTION") ?? "",
                yes => { if (yes) Cinematics.AfterGameSplash.ShowAndQuit(GetTree()); }));
        menu.Bus.On("options", () =>
        {
            // The stock data-driven Options screen (UI/uiconsts GameOptions), as on the adventure map.
            CloseOptions();
            Options.GameOptionsScreen? options = null;
            options = new Options.GameOptionsScreen(() => options!.QueueFree()) { MouseFilter = MouseFilterEnum.Stop };
            AddChild(options);
        });
        _escMenu = menu;
        AddChild(menu);
    }

    /// <summary>The stock Load screen over the battle (the adventure map's, <see cref="Save.SaveLoadScreen.ShowInGame"/>).</summary>
    void ShowLoadScreen()
    {
        if (!_screen.CanLoadGame) return;
        Save.SaveLoadScreen? s = null;
        s = new Save.SaveLoadScreen(Save.SaveLoadScreen.Mode.Load, null, null, () => s!.QueueFree(),
            hotSeat: CombatScreen.AdventureHost?.Session.IsHotSeat == true,
            onLoad: e =>
            {
                if (_screen.LoadGame(e.FileName) is { } error)
                    Options.MessageBoxes.Message(this, Save.SaveManager.Text("UI/SaveLoad/LoadSpecific/load.txt", "Load"), error);
            }) { MouseFilter = MouseFilterEnum.Stop };
        AddChild(s);
    }

    /// <summary>esc_menu bindsection: close_menu on ESC or E while the menu is open.</summary>
    internal bool EscMenuOpen => _escMenu != null;
    internal void CloseEscMenu() => CloseOptions();

    void CloseOptions()
    {
        _escMenu?.QueueFree();
        _escMenu = null;
    }

    void ToggleLog()
    {
        _logVisible = !_logVisible;
        Refresh();
    }

    public bool IsOverHud(Vector2 mouse)
    {
        foreach (var name in new[] { "Jogdial", "ATBBar", "PlacementBar", "PredictionBox", "LogWindow" })
            if (Screen.Find(name) is { } n && n.IsVisibleInTree() && n.GetGlobalRect().HasPoint(mouse)) return true;
        foreach (var p in new[] { _spellPanel, _infoPanel, _resultsPanel })
            if (p != null && IsInstanceValid(p) && p.IsVisibleInTree() && p.GetGlobalRect().HasPoint(mouse)) return true;
        return false;
    }

    /// <summary>
    /// Hover prediction (exe 00545ae0): the PredictionBox line in PredictionFormat
    /// (UI/CombatArena-Heavy/PredictionFormat.txt, "&lt;body_bright&gt;") — or the last log line
    /// when nothing is predicted — and the cursor_prediction label next to the cursor.
    /// </summary>
    public void SetPrediction(CombatPredictions.Prediction? p)
    {
        string format = UiResources.Instance.Text("UI/CombatArena-Heavy/PredictionFormat.txt")?.Trim() ?? "<body_bright>";
        var line = p != null ? format + p.BoxMarkup : Log.Last ?? "";
        Screen.Find("PredictionText")?.SetText(line);
        SetCursorPrediction(p?.CursorMarkup);
    }

    BitmapText? _cursorPrediction;

    /// <summary>
    /// The cursor_prediction window (UI/CombatArena-Heavy/CursorPrediction.(WindowTextView).xdb:
    /// 200 px wide, grows with its text, cursor-prediction.txt markup). It sits centred under the
    /// cursor (placement relative to the cursor inferred; the exe positions it at run time).
    /// </summary>
    void SetCursorPrediction(string? markup)
    {
        if (markup == null)
        {
            if (_cursorPrediction != null) _cursorPrediction.Visible = false;
            return;
        }
        if (_cursorPrediction == null)
        {
            _cursorPrediction = new BitmapText { Wrap = false, ZIndex = 50 };
            AddChild(_cursorPrediction);
        }
        string template = UiResources.Instance.Text("UI/CombatArena-Heavy/cursor-prediction.txt")?.Trim()
                          ?? "<center><system><font size=14><color_white><outline><value=prediction>";
        _cursorPrediction.Markup = template.Replace("<value=prediction>", markup);
        _cursorPrediction.Visible = true;
        UpdateCursorPrediction();
    }

    Vector2 _cursorPos;

    public void UpdateCursorPrediction(Vector2? mouse = null)
    {
        if (mouse is { } m) _cursorPos = m;
        if (_cursorPrediction is not { Visible: true } cp) return;
        float s = Screen.UiScale;
        cp.Scale = new Vector2(s, s);
        cp.Size = new Vector2(200, 48);
        cp.Position = _cursorPos + new Vector2(-100 * s, 32 * s);
    }

    public void SetDesync(bool desynced, string text)
    {
        if (!desynced) { if (_desync != null) _desync.Visible = false; return; }
        _desync ??= AddWarning();
        _desync.Text = text;
        _desync.Visible = true;
    }

    Label AddWarning()
    {
        var l = new Label
        {
            Position = new Vector2(16, 16), Modulate = new Color(1, 0.4f, 0.3f),
        };
        AddChild(l);
        return l;
    }

    // ---------------------------------------------------------------- ATB bar

    sealed class AtbIcon
    {
        public Control Root = null!;
        public TextureRect Background = null!, Person = null!, Selection = null!;
        /// <summary>Original "BloodRagePoints" / "BloodRageLevel" children (55 × 55 over the person, Priority 5).</summary>
        public TextureRect RagePoints = null!, RageLevel = null!;
        /// <summary>BloodRageLevel's foreground (BloodRageBlink, a BackgroundFrameSequence): BLOOD_RAGE_BLINK while the
        /// icon's Blood Rage blink (00564e80) runs, else BLOOD_RAGE_BLINK_EMPTY (transparent: hidden here).</summary>
        public TextureRect RageBlink = null!;
        /// <summary>The level of the icon's rage record (icon +0x30, 0 from the constructor 00563a20) and the blink's
        /// elapsed ms (item +0x10).</summary>
        public int RageRec;
        public double BlinkMs;
        /// <summary>Original "element" child (IconElement: 14 × 14, 3 px from the left, 3 px above the bottom, Priority 2).</summary>
        public TextureRect Element = null!;
        public BitmapText Count = null!;
        /// <summary>Original "Blind" marker window (UI/CombatArena-Heavy/ATBBar/Icon_Blind).</summary>
        public Control? Blind;
        /// <summary>The actor this slot shows now (int.MinValue: none).</summary>
        public int Actor = int.MinValue;
    }

    /// <summary>The actor under the cursor (screen hover state +0x2f4[0]) the bar was last told about (bar +0x4c).</summary>
    int _atbHovered = int.MinValue;

    /// <summary>
    /// The actor whose bar icon is under the point (H5_Game.exe bar 0055dc40 → 0055fac0): nothing while the bar is hidden
    /// (+0x24, the log shown); the large icon (+0x50) when visible and hit; else, inside the IconView (+0x2c), the first
    /// strip icon (+0x10..+0x14) hit. The screen's hover 00544230 takes that unit as the hovered object, with its own cell.
    /// </summary>
    public int? AtbActorAt(Vector2 mouse)
    {
        if (_logVisible || Screen.Find("ATBBar") is not { } bar || !bar.IsVisibleInTree()) return null;
        if (Screen.Find("LargeIcon") is { } large && large.IsVisibleInTree() && large.GetGlobalRect().HasPoint(mouse) && _largeActor != int.MinValue)
            return _largeActor;
        if (Screen.Find("IconView") is not { } view || !view.IsVisibleInTree() || !view.GetGlobalRect().HasPoint(mouse)) return null;
        foreach (var icon in _icons)
            if (icon.Root.Visible && icon.Actor != int.MinValue && icon.Root.GetGlobalRect().HasPoint(mouse)) return icon.Actor;
        return null;
    }

    /// <summary>
    /// Each frame the screen hands the bar the hovered object (0054ad10: 0055dc60(screen +0x2f4) → 0055fcc0), and every
    /// strip icon shows its "Selection" child while its unit is that object (00562b80); the large icon is not in that list.
    /// </summary>
    public void SetAtbHovered(int? actor)
    {
        int a = actor ?? int.MinValue;
        if (a == _atbHovered) return;
        _atbHovered = a;
        foreach (var icon in _icons) icon.Selection.Visible = icon.Root.Visible && icon.Actor == a && a != int.MinValue;
    }

    int _largeActor = int.MinValue;

    /// <summary>
    /// The strip icon under the point and its actor (the large icon is not a strip icon): the windows that 005631a0 gives a
    /// NUI::CClickingATBTooltipCreator (006b7cb0 at 005631c9) over their unit's tooltip record.
    /// </summary>
    public (int Actor, Control Window)? AtbStripIconAt(Vector2 mouse)
    {
        if (_logVisible || Screen.Find("ATBBar") is not { } bar || !bar.IsVisibleInTree()) return null;
        if (Screen.Find("LargeIcon") is { } large && large.IsVisibleInTree() && large.GetGlobalRect().HasPoint(mouse)) return null;
        if (Screen.Find("IconView") is not { } view || !view.IsVisibleInTree() || !view.GetGlobalRect().HasPoint(mouse)) return null;
        foreach (var icon in _icons)
            if (icon.Root.Visible && icon.Actor != int.MinValue && icon.Root.GetGlobalRect().HasPoint(mouse)) return (icon.Actor, icon.Root);
        return null;
    }

    /// <summary>Dev (`--hover-target=atb:…`): the screen centre of the nth visible strip icon whose actor passes the test.</summary>
    public Vector2? AtbIconPoint(Func<int, bool> test, int nth)
    {
        foreach (var icon in _icons)
            if (icon.Root.Visible && icon.Actor != int.MinValue && test(icon.Actor) && nth-- == 0) return icon.Root.GetGlobalRect().GetCenter();
        return null;
    }

    // ATB bar scrolling, as the exe's bar view (FUN_0055dce0 / FUN_0055f880 / FUN_0055f810):
    // atb_scroll_left/right (the scroll buttons' Pushed sub-state reaction) set a continuous scroll flag,
    // the *_reverse reaction on release clears it. The strip slides toward index × pitch at
    // ATBBar_ScrollSpeed (4.0) × 0.001 × pitch pixels per ms, i.e. 4 icons a second; whenever it reaches
    // (or is within one step of) the target while a flag is still set, the index advances again, so
    // holding a button scrolls continuously. Left is enabled from index 1, right while icons remain hidden.
    /// <summary>How many icons the ATB bar is scrolled ahead (the exe's view index, +0x48).</summary>
    int _atbScroll;
    /// <summary>Current strip offset in pixels (the exe's +0x44), sliding toward _atbScroll × IconStep.</summary>
    float _atbPos;
    bool _scrollLeft, _scrollRight;
    /// <summary>Upcoming icons available beyond the first (prediction length minus the visible ones).</summary>
    int _atbMaxScroll;
    const int MaxAtbScroll = 20;
    const float AtbScrollSpeed = 4.0f;   // exe DAT_00f32c28 "ATBBar_ScrollSpeed" default (FUN_00561f80)
    Control? _atbClip;
    Vector2 _atbIconOrigin;
    List<int> _atbUpcoming = new();

    void AtbScrollMessage(bool left, bool right) { _scrollLeft = left; _scrollRight = right; }

    void UpdateAtbScroll(double delta)
    {
        float target = _atbScroll * IconStep;
        int before = _atbScroll;
        if (_atbPos == target)
        {
            if (_scrollLeft) { if (_atbScroll > 0) _atbScroll--; }
            else if (_scrollRight && _atbScroll < _atbMaxScroll) _atbScroll++;
        }
        else
        {
            float step = (float)(delta * 1000.0) * IconStep * AtbScrollSpeed * 0.001f;
            if (Math.Abs(_atbPos - target) <= step)
            {
                if (_scrollLeft) { if (_atbScroll > 0) _atbScroll--; }
                else if (_scrollRight && _atbScroll < _atbMaxScroll) _atbScroll++;
                target = _atbScroll * IconStep;
            }
            _atbPos = _atbPos <= target ? Math.Min(target, _atbPos + step) : Math.Max(target, _atbPos - step);
        }
        if (_atbScroll != before) UpdateAtb();
        else LayoutAtbIcons();
        if (Screen.Find("ScrollLeft") is { } l) l.Enabled = _atbScroll >= 1;
        if (Screen.Find("ScrollRight") is { } r) r.Enabled = _atbScroll < _atbMaxScroll;
    }

    void BuildAtbIcons()
    {
        if (Screen.Find("IconContainer") is not { } container || Screen.Root.Find("IconPrototype") is not { } proto) return;
        var protoRect = proto.Rect;
        var containerRect = container.Window.Rect;
        var protoTex = UiResources.Instance.Texture("UI/CombatArena-Heavy/ATBBar/IconPrototype.(Texture).dds");
        var selTex = UiResources.Instance.Texture("UI/CombatArena-Heavy/ATBBar/Selection.(Texture).dds");
        container.ClipContents = false;
        // The strip (IconContainer) slides inside the IconView window, which clips it (FUN_0055df40 binds
        // "IconView"/"IconContainer"; the scroll buttons draw over its ends at Priority 2).
        var view = Screen.Find("IconView")?.Window.Rect ?? containerRect;
        int viewW = (int)view.W, protoW = (int)protoRect.W;
        IconCount = viewW / (0 + IconStep) + (viewW % IconStep > protoW - IconStep + 1 ? 1 : 0);
        _atbClip = new Control
        {
            Name = "AtbClip", ClipContents = true, MouseFilter = MouseFilterEnum.Ignore,
            Position = new Vector2(view.X - containerRect.X, view.Y - containerRect.Y), Size = new Vector2(view.W, view.H),
        };
        container.AddChild(_atbClip);
        _atbIconOrigin = new Vector2(protoRect.X - view.X, protoRect.Y - view.Y);
        // One extra icon so a partly scrolled strip has no gap at its right edge.
        AtbIcon NewIcon()
        {
            var icon = new AtbIcon();
            icon.Root = new Control
            {
                Position = _atbIconOrigin,
                Size = new Vector2(protoRect.W, protoRect.H), MouseFilter = MouseFilterEnum.Ignore,
            };
            icon.Root.AddChild(new TextureRect { Texture = protoTex, Size = icon.Root.Size, MouseFilter = MouseFilterEnum.Ignore });
            icon.Background = new TextureRect
            {
                Position = new Vector2(3, 3), Size = new Vector2(55, 55), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore,
            };
            icon.Person = new TextureRect
            {
                Position = new Vector2(3, 3), Size = new Vector2(55, 55), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore,
            };
            icon.Count = new BitmapText { Position = new Vector2(12, 40), Size = new Vector2(45, 22), Wrap = false };
            // Icon_Selection: 61 × 61 at the icon's origin, Priority 6 (over the person and count); its texture is exported
            // CONVERT_TRANSPARENT_ADD (alpha 0): the frame's colour is added to the icon.
            icon.Selection = new TextureRect { Texture = selTex, Size = icon.Root.Size, Visible = false, MouseFilter = MouseFilterEnum.Ignore, Material = UiResources.AdditiveMaterial };
            TextureRect Rage() => new()
            {
                Position = new Vector2(3, 3), Size = new Vector2(55, 55), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore, Visible = false,
            };
            icon.RagePoints = Rage();
            icon.RageLevel = Rage();
            // CONVERT_TRANSPARENT_ADD texture (BloodRageBlink.(Texture)): its colour is added, like the Selection frame.
            icon.RageBlink = new TextureRect
            {
                Size = new Vector2(55, 55), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = MouseFilterEnum.Ignore, Visible = false, Material = UiResources.AdditiveMaterial,
            };
            icon.RageLevel.AddChild(icon.RageBlink);
            icon.Element = new TextureRect
            {
                Position = new Vector2(3, icon.Root.Size.Y - 3 - 14), Size = new Vector2(14, 14), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore, Visible = false,
            };
            // Children in the data's Priority order: Background 0, Person 1, element 2, BloodRage 5, Selection 6, Blind 7, Count 10.
            icon.Root.AddChild(icon.Background);
            icon.Root.AddChild(icon.Person);
            icon.Root.AddChild(icon.Element);
            icon.Root.AddChild(icon.RagePoints);
            icon.Root.AddChild(icon.RageLevel);
            icon.Root.AddChild(icon.Selection);
            try
            {
                var blind = UiResources.Instance.LoadWindow("UI/CombatArena-Heavy/ATBBar/Icon_Blind.(WindowSimple).xdb");
                UiLayout.Apply(blind);
                icon.Blind = new UiNode(blind) { MouseFilter = MouseFilterEnum.Ignore, Position = new Vector2(blind.Rect.X, blind.Rect.Y), Size = new Vector2(blind.Rect.W, blind.Rect.H), Visible = false };
                icon.Root.AddChild(icon.Blind);
            }
            catch (Exception e) { GD.PushWarning($"[H5] ATB blind marker: {e.Message}"); }
            icon.Root.AddChild(icon.Count);
            _atbClip.AddChild(icon.Root);
            return icon;
        }
        _newAtbIcon = NewIcon;
        for (int i = 0; i < IconCount + 1; i++)
        {
            var icon = NewIcon();
            icon.Root.Position = _atbIconOrigin + new Vector2(i * IconStep, 0);
            _icons.Add(icon);
        }
    }

    const string AtbBackgrounds = "UI/CombatScreen-Heavy/ATBBar/Backgrounds.(WindowRelatedTextures).xdb";
    const string AtbBloodRage = "UI/CombatScreen-Heavy/ATBBar/BloodRage.(WindowRelatedTextures).xdb";
    const string AtbElements = "UI/CombatArena-Heavy/ATBBar/Elements.(WindowRelatedTextures).xdb";
    static Dictionary<string, string>? _atbBackgrounds, _atbBloodRage, _atbElements;

    /// <summary>
    /// The element mark of a strip icon (H5_Game.exe icon update 005631a0): the unit's tooltip record for the viewer
    /// (unit vf 0x68 = 008ac990) carries the element at +0xc4, from 004b1000(unit, viewer's hero): 0 unless the viewer's
    /// hero is a Warlock with Elemental Vision (hero vf 0x168 = 00b4b410: class 6 and skill 0x48); for a stack of the
    /// viewer's own hero also 0 unless hero vf 0x16c = 00b4c600 holds (<see cref="CombatSession.SeesOwnElements"/>);
    /// else the unit's element (vf 0x70 → vf 0x58). The mark is shown with the
    /// texture named after it (00ad02b0: ELEMENT_AIR / FIRE / WATER / EARTH) while it is not ELEMENT_NONE.
    /// </summary>
    Texture2D? ElementMark(int actor)
    {
        if (Actor.IsHero(actor)) return null;
        var s = _screen.Session.Battle.State;
        int viewer = _screen.Session.ViewSide;
        if (s.Unit(actor) is not { } u || viewer is not (0 or 1)) return null;
        var h = s.Heroes[viewer];
        if (!h.Present || h.Class != "HERO_CLASS_WARLOCK" || !h.HasPerk(H5.Combat.Sk.ElementalVision)) return null;
        if (u.Side == viewer && !_screen.Session.SeesOwnElements(viewer)) return null;
        if (u.Element1 is not { Length: > 0 } e || e == H5.Combat.Elements.None) return null;
        _atbElements ??= RelatedTextures(AtbElements);
        return _atbElements.TryGetValue(e, out var path) ? UiResources.Instance.Texture(path) : null;
    }

    /// <summary>A WindowRelatedTextures table: TextureName → texture file.</summary>
    static Dictionary<string, string> RelatedTextures(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Game.Instance.Fs.Exists(path))
            foreach (var item in Game.Instance.Xdb.Load(path).Root?.Element("textures")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
                if ((string?)item.Element("TextureName") is { Length: > 0 } name && (string?)item.Element("Texture")?.Attribute("href") is { Length: > 0 } href)
                {
                    // A href without a leading slash is relative to the table's folder.
                    string file = href.Split('#')[0];
                    file = file.StartsWith('/') ? file.TrimStart('/') : path[..(path.LastIndexOf('/') + 1)] + file;
                    map[name] = file.Replace(".(Texture).xdb", ".(Texture).dds");
                }
        return map;
    }

    /// <summary>
    /// The Blood Rage marks of an icon (H5_Game.exe icon update 00563450 → 00562f20 / 00562c00): only for a stack of the
    /// viewer (the update's argument, the screen's 00540b30(1)) that 008a16b0 accepts — a living creature of
    /// TOWN_STRONGHOLD whose base creature (its own id without one) is not CREATURE_WYVERN (0x7f), with an army hero
    /// that has HERO_SKILL_DEMONIC_RAGE. The rage interface's vf 0x88 = 008a1760 gives the level, min(the highest level
    /// whose threshold the points reach, the hero's mastery), and the fraction of the way from the threshold of
    /// next − 1 to that of next = min(raw level + 1, 3, mastery), clamped to 0..1; thresholds 008a2b20 (0 for level 0,
    /// lowered for a mastery above 3). BloodRagePoints takes BLOOD_RAGE_POINTS_n (n = 10 above 0.9 … 2 above 0.1, else 1)
    /// and BloodRageLevel BLOOD_RAGE_LEVEL_1..3 (hidden at level 0). Null = both hidden.
    /// </summary>
    (Texture2D? Points, Texture2D? Level)? RageMarks(int actor) => RageMarks(actor, out _);

    /// <summary><see cref="RageMarks(int)"/> and the record's level (00562f20: 0 when the marks are not shown).</summary>
    (Texture2D? Points, Texture2D? Level)? RageMarks(int actor, out int recLevel)
    {
        recLevel = 0;
        if (Actor.IsHero(actor)) return null;
        var s = _screen.Session.Battle.State;
        if (s.Unit(actor) is not { Alive: true } u || u.Side != _screen.Session.ViewSide) return null;
        var db = Game.Instance.Db;
        if (db.Creatures.GetValueOrDefault(u.CreatureId) is not { Town: "TOWN_STRONGHOLD" } def) return null;
        string baseId = def.BaseCreature is { Length: > 0 } bc && bc != "CREATURE_UNKNOWN" ? bc : u.CreatureId;
        if (baseId == "CREATURE_WYVERN") return null;
        var h = s.Heroes[u.Side];
        int mastery = h.Present ? (int)h.SkillLevel(H5.Combat.Sk.BloodRage) : 0;
        if (mastery <= 0) return null;
        const string k = "combat/Creatures/Stronghold/DemonRage/";
        int T(int n)
        {
            if (n <= 0) return 0;
            int thr = (int)db.Stats.Get($"{k}RPForLevel{n}", n * 300);
            if (mastery > 3) thr = (int)H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Sub(1f, (float)db.Stats.Get(k + "UltimateBloodRage_RageForLevelDecrease", 0.25)), thr);
            return thr;
        }
        int raw = T(3) <= u.RagePoints ? 3 : T(2) <= u.RagePoints ? 2 : T(1) <= u.RagePoints ? 1 : 0;
        int level = Math.Min(raw, mastery), next = Math.Min(Math.Min(raw + 1, 3), mastery);
        int prev = next > 0 ? T(next - 1) : 0;
        float frac = (float)(u.RagePoints - prev) / (T(next) - prev);
        frac = Math.Max(0f, 1f < frac ? 1f : frac);
        int n = frac > 0.9f ? 10 : frac > 0.8f ? 9 : frac > 0.7f ? 8 : frac > 0.6f ? 7 : frac > 0.5f ? 6 : frac > 0.4f ? 5 : frac > 0.3f ? 4 : frac > 0.2f ? 3 : frac > 0.1f ? 2 : 1;
        recLevel = level;
        return (RageTex("BLOOD_RAGE_POINTS_" + n), level is >= 1 and <= 3 ? RageTex("BLOOD_RAGE_LEVEL_" + level) : null);
    }

    Texture2D? RageTex(string name)
    {
        _atbBloodRage ??= RelatedTextures(AtbBloodRage);
        return _atbBloodRage.TryGetValue(name, out var path) ? UiResources.Instance.Texture(path) : null;
    }

    /// <summary>
    /// An icon's "Background" (H5_Game.exe 005638e0 → 005630e0): the related texture named after the colour of the unit's
    /// army's player (009fc5f0: PCOLOR_NEUTRAL without one, PCOLOR_RED … PCOLOR_BROWN), and for a neutral unit of the
    /// combat's army 0 (combat vf 0x84(0)) the name + "_RIGHT" — the table is the icon windows' relatedTextures,
    /// UI/CombatScreen-Heavy/ATBBar/Backgrounds. A session that does not know the players (duels) keeps red / blue.
    /// </summary>
    Texture2D? SideBackground(int side, bool large)
    {
        _atbBackgrounds ??= RelatedTextures(AtbBackgrounds);
        string colour = _screen.Session.PlayerColour(side) is { } c
            ? (string.IsNullOrEmpty(c) || c.Equals("none", StringComparison.OrdinalIgnoreCase) ? "PCOLOR_NEUTRAL"
                : c.StartsWith("PCOLOR_", StringComparison.OrdinalIgnoreCase) ? c.ToUpperInvariant() : "PCOLOR_" + c.ToUpperInvariant())
            : side == 0 ? "PCOLOR_RED" : "PCOLOR_BLUE";
        if (colour == "PCOLOR_NEUTRAL" && side == 0) colour += "_RIGHT";
        return UiResources.Instance.Texture(_atbBackgrounds.TryGetValue(colour, out var path) ? path
            : side == 0 ? "UI/CombatArena-Heavy/ATBBar/Red_128.(Texture).dds" : "UI/CombatArena-Heavy/ATBBar/Blue_128.(Texture).dds");
    }

    public void OnTurnStarted(int actor)
    {
        _activeActor = actor;
        _atbScroll = 0;
        _atbPos = 0;
        Refresh();
    }

    /// <summary>
    /// The turn bar's rebuild from the turn queue (exe 0055dda0 → 00561e10), made by the playback 1.5 s before its end
    /// (CombatScreen.PlanFrom): the order, the large icon and the counts as the queue has them after the action.
    /// </summary>
    public void RebuildAtb()
    {
        // 00560800: a rebuild while scrolled resets the index and the strip slides back before its phases run (+0x64).
        _atbScroll = 0;
        UpdateAtb();
    }

    void UpdateAtb()
    {
        var b = _screen.Session.Battle;
        var order = TurnOrder.Predict(b, IconCount + 1 + MaxAtbScroll);
        int current = b.State.Active ?? (order.Count > 0 ? order[0] : int.MinValue);
        _atbUpcoming = (order.Count > 0 && order[0] == current ? order.Skip(1) : order).ToList();
        _atbMaxScroll = Math.Max(0, _atbUpcoming.Count - IconCount);
        if (_atbScroll > _atbMaxScroll) { _atbScroll = _atbMaxScroll; _atbPos = Math.Min(_atbPos, _atbScroll * IconStep); }
        QueueStrip(current);
        LayoutAtbIcons();
    }

    /// <summary>Places the icon strip at the current scroll offset and fills each slot from the prediction.</summary>
    void LayoutAtbIcons()
    {
        if (_stripActive) { foreach (var i in _icons) i.Root.Visible = false; return; }
        int first = (int)Math.Floor(_atbPos / IconStep);
        float frac = _atbPos - first * IconStep;
        for (int i = 0; i < _icons.Count; i++)
        {
            var icon = _icons[i];
            int k = first + i;
            icon.Root.Position = _atbIconOrigin + new Vector2(i * IconStep - frac, 0);
            if (k < 0 || k >= _atbUpcoming.Count) { icon.Root.Visible = false; icon.Actor = int.MinValue; icon.Selection.Visible = false; continue; }
            icon.Root.Visible = true;
            FillIcon(icon, _atbUpcoming[k]);
        }
    }

    /// <summary>Shows <paramref name="a"/> in an icon (exe 005638e0: count, background, marks).</summary>
    void FillIcon(AtbIcon icon, int a)
    {
        var b = _screen.Session.Battle;
        {
            icon.Actor = a;
            icon.Selection.Visible = a == _atbHovered;
            icon.Background.Texture = SideBackground(SideOf(a), false);
            icon.Person.Texture = Portrait(a, large: false);
            icon.Count.Markup = Actor.IsHero(a) ? "" : $"<creatures_count>{CountOf(a)}";
            icon.Element.Texture = ElementMark(a);
            icon.Element.Visible = icon.Element.Texture != null;
            var rage = RageMarks(a);
            icon.RagePoints.Texture = rage?.Points;
            icon.RagePoints.Visible = rage?.Points != null;
            icon.RageLevel.Texture = rage?.Level;
            icon.RageLevel.Visible = rage?.Level != null;
            if (icon.Blind != null) icon.Blind.Visible = !Actor.IsHero(a) && b.State.Unit(a)?.HasEffect("SPELL_BLIND") == true;
        }
    }

    void SetLarge(int actor)
    {
        if (Screen.Find("LargeIcon") is not { } large) return;
        large.Visible = actor != int.MinValue;
        _largeActor = actor;
        if (actor == int.MinValue) return;
        SetTex(Screen.Find("LargeIcon/Background"), SideBackground(SideOf(actor), true));
        SetTex(Screen.Find("LargeIcon/Person"), Portrait(actor, large: true));
        Screen.Find("LargeIcon/Count")?.SetValue("count", Actor.IsHero(actor) ? "" : CountOf(actor).ToString());
        var rage = RageMarks(actor);
        foreach (var (name, tex) in new[] { ("LargeIcon/BloodRagePoints", rage?.Points), ("LargeIcon/BloodRageLevel", rage?.Level) })
            if (Screen.Find(name) is { } mark) { SetTex(mark, tex); mark.Visible = tex != null; }
    }

    internal static void SetTex(UiNode? node, Texture2D? tex)
    {
        if (node == null) return;
        var existing = node.GetNodeOrNull<TextureRect>("_tex");
        if (existing == null)
        {
            existing = new TextureRect
            {
                Name = "_tex", AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore,
                // Drawn behind the window so its own text (stack counts) stays on top.
                ShowBehindParent = true,
            };
            node.AddChild(existing);
            node.MoveChild(existing, 0);
        }
        existing.Texture = tex;
    }

    int SideOf(int actor) =>
        Actor.IsHero(actor) ? Actor.HeroSide(actor) : _screen.Session.Battle.State.Unit(actor)?.Side ?? 0;

    // The bar shows the battle as played back so far: a stack's count is the one its plaque shows (the state is already
    // past the events still being played).
    int CountOf(int actor) => _screen.View(actor) is { Dead: false } v ? v.Count : _screen.Session.Battle.State.Unit(actor)?.Count ?? 0;

    /// <summary>A stack's last creature died in the playback: it leaves the predicted order at once (not with the next
    /// turn's refresh, which left a 0-count icon in the strip while the casualty sign was up).</summary>
    public void OnStackGone(int actor)
    {
        if (_atbUpcoming.RemoveAll(a => a == actor) == 0) return;
        _atbMaxScroll = Math.Max(0, _atbUpcoming.Count - IconCount);
        if (_atbScroll > _atbMaxScroll) { _atbScroll = _atbMaxScroll; _atbPos = Math.Min(_atbPos, _atbScroll * IconStep); }
        QueueStrip(_largeActor);
        LayoutAtbIcons();
    }

    Texture2D? Portrait(int actor, bool large)
    {
        var s = _screen.Session.Battle.State;
        string? path = Actor.IsHero(actor)
            ? CombatIcons.Hero(s.Heroes[Actor.HeroSide(actor)].HeroId, large)
            : s.Unit(actor) is { } u ? CombatIcons.Creature(u.CreatureId, large) : null;
        return UiResources.Instance.Texture(path);
    }

    // ---------------------------------------------------------------- tactics placement bar

    /// <summary>
    /// Army bar slots 1..7 of the deploying side (exe CPlacementInfo entries: +4 bar slot, +8 count, +0x10 placed):
    /// the unit shown in each slot. Stacks keep their slot; drops on the bar swap slots (FUN_005779d0).
    /// </summary>
    internal readonly int?[] BarSlots = new int?[7];
    int _barSide = -1;
    /// <summary>Bar slot a stack created by a split goes to (the slot it was dropped on).</summary>
    internal int? PendingNewSlot;

    /// <summary>The side currently deploying (hot-seat: player 1, then player 2), else the viewer's side.</summary>
    internal int BarSide
    {
        get
        {
            var s = _screen.Session.Battle.State;
            return _screen.Session.TacticsSides.Where(sd => !s.TacticsDone[sd]).Cast<int?>().FirstOrDefault() ?? _screen.Session.ViewSide;
        }
    }

    internal void SyncBar()
    {
        int side = BarSide;
        var stacks = _screen.Session.Battle.TacticsStacks(side).Select(u => u.Id).ToList();
        if (side != _barSide) { Array.Fill(BarSlots, null); _barSide = side; }
        for (int i = 0; i < 7; i++) if (BarSlots[i] is int id && !stacks.Contains(id)) BarSlots[i] = null;
        foreach (var id in stacks)
        {
            if (BarSlots.Contains(id)) continue;
            int slot = PendingNewSlot is int p && BarSlots[p] == null ? p : Array.IndexOf(BarSlots, null);
            PendingNewSlot = null;
            if (slot >= 0) BarSlots[slot] = id;
        }
    }

    /// <summary>The army bar slot (0-based) under the mouse, if the bar is shown.</summary>
    internal int? BarSlotAt(Vector2 mouse)
    {
        if (_phase != BattlePhase.Tactics) return null;
        for (int i = 0; i < 7; i++)
            if (Screen.Find($"PlacementBar/Slot_{i + 1}") is { } n && n.IsVisibleInTree() && n.GetGlobalRect().HasPoint(mouse)) return i;
        return null;
    }

    /// <summary>
    /// exe FUN_00577420: each slot shows its stack's icon and count; a stack already on the field is drawn at 0.3 alpha,
    /// one waiting in the bar at full alpha.
    /// </summary>
    internal void FillPlacementBar()
    {
        var s = _screen.Session.Battle.State;
        SyncBar();
        for (int i = 1; i <= 7; i++)
        {
            var slot = Screen.Find($"PlacementBar/Slot_{i}");
            var pic = Screen.Find($"PlacementBar/Slot_{i}/Pic");
            if (slot == null || pic == null) continue;
            // 00577420 at 0057776d: the slot window gets a clicking tooltip creator over the stack's info record (00576550 →
            // 004bd5d0, an SCreatureInfoTooltip: the creature's CommonInfo window); an empty slot gets one with no record.
            int bi = i - 1;
            ClickingTooltip.Set(pic, () => BarSlots[bi] is int bid && _screen.Session.Battle.State.Unit(bid) is { } bu
                ? CreatureTooltip.Build(_screen.Session.Battle, bu, 0, null) : null);
            if (BarSlots[i - 1] is int id && s.Unit(id) is { } u)
            {
                SetTex(pic, UiResources.Instance.Texture(CombatIcons.Creature(u.CreatureId, false)));
                pic.SetValue("count", u.Count.ToString());
                pic.Modulate = new Color(1, 1, 1, u.Reserve ? 1f : 0.3f);
                slot.Visible = true;
            }
            else
            {
                // Empty slots keep their frame; the exe only clears the icon and count (FUN_00577420).
                SetTex(pic, null);
                pic.SetValue("count", "");
                slot.Visible = true;
            }
        }
        var h = s.Heroes[BarSide];
        if (h.Present) SetTex(Screen.Find("PlacementBar/Hero"), UiResources.Instance.Texture(CombatIcons.Hero(h.HeroId, true)));
    }

    // ---------------------------------------------------------------- spells

    void ToggleSpells()
    {
        if (_spellPanel != null && IsInstanceValid(_spellPanel)) { ((SpellBook3D)_spellPanel).Close(); return; }
        var b = _screen.Session.Battle;
        var la = _screen.MyLegalActions();
        if (la == null) return;
        // The original opens the 3D spellbook for the acting hero (all known spells; ones that
        // can't be cast now are drawn in the "can not cast" style) or for a caster creature.
        IReadOnlyCollection<string> known;
        int mana, maxMana;
        bool warcries;
        H5.Adventure.State.HeroState? advHero = null;
        string? duelKey = null;
        IReadOnlyList<string>? wands = null;
        if (la.IsHero)
        {
            var h = b.State.Heroes[Actor.HeroSide(la.Actor)];
            wands = h.Wands.Select(w => w.Spell).ToList();
            // The book state is the world hero's (00683040: ICombatHero vf 0 → IHero → the page command 0067fc80). A battle
            // without an adventure map behind it (duels, network battles) keeps it on the battle's own hero object, i.e.
            // for this battle: _duelBookPages.
            duelKey = $"{Actor.HeroSide(la.Actor)}:{h.HeroId}";
            if (CombatScreen.AdventureHost is { } host && h.HeroId is { Length: > 0 } hid)
                advHero = host.Session.S.Heroes.Find(x => x.DefId == hid && x.Alive);
            known = h.Spells;
            (mana, maxMana) = (h.Mana, h.MaxMana);
            // 00688f90: the orc book (0067b950) for a hero whose IHero vf 0x258 (00b4c0f0, hero +0xa4: the class) is 8,
            // HERO_CLASS_BARBARIAN; the standard book (00683280) otherwise.
            warcries = h.Class == "HERO_CLASS_BARBARIAN";
        }
        else if (b.State.Unit(la.Actor) is { } u)
        {
            known = u.Spells.Select(k => k.Spell).ToList();
            (mana, maxMana) = (u.Mana, u.MaxMana);
            warcries = false;
        }
        else return;
        var abilities = la.Abilities.Where(a => AbilityBook.IsBookAbility(a.Ability) && AbilityBook.EntryFor(a.Ability) != null).ToList();
        if (known.Count == 0 && abilities.Count == 0 && (wands?.Count ?? 0) == 0) { Log.AddLine("<body>No spells can be cast now."); return; }
        var book = new SpellBook3D(known, la.Spells, mana, maxMana, warcries,
            heroPage: advHero != null ? (advHero.SpellBookmark, advHero.SpellBookFirst ?? new List<int>())
                : duelKey != null ? (_duelBookPages.TryGetValue(duelKey, out var kept) ? kept : (0, (IReadOnlyList<int>)Array.Empty<int>())) : null,
            heroCaster: la.IsHero, abilities: abilities, wandSpells: wands);
        if (advHero == null && duelKey != null) book.PageSaved += (bm, first) => _duelBookPages[duelKey] = (bm, first);
        if (advHero != null && CombatScreen.AdventureHost is { } adv)
        {
            int heroId = advHero.Id;
            book.PageSaved += (bm, first) => adv.Session.Apply(new H5.Adventure.Engine.SetHeroPageCmd(heroId, bm, first));
        }
        book.Chosen += _screen.ChooseSpell;
        // Imbue Arrow: the book itself asks for the spell (SpellBook3D.ImbueChoice) and reports the chosen option.
        book.AbilityChosen += _screen.ChooseAbility;
        book.Closed += () => _spellPanel = null;
        _spellPanel = book;
        AddChild(book);
    }

    // ---------------------------------------------------------------- unit info

    const string InfoTexts = "UI/CreatureInfo/CreatureInfoWindow/Texts/";

    /// <summary>The original creature info screen (UI/CreatureInfo) filled from the unit's current state.</summary>
    public void ShowUnitInfo(Unit u)
    {
        _infoPanel?.QueueFree();
        if (u.IsWarMachine || u.IsObject) return;
        var b = _screen.Session.Battle;
        var def = Game.Instance.Db.Creatures.GetValueOrDefault(u.CreatureId);
        var info = new UiScreen("UI/CreatureInfo.(WindowScreen).xdb") { MouseFilter = MouseFilterEnum.Stop };
        info.SetVisible("upgrade_tooltip", false);
        info.SetVisible("to_left", false);
        info.SetVisible("to_right", false);
        SetTex(info.Find("creature_info/icon"), UiResources.Instance.Texture(CombatIcons.Creature(u.CreatureId, true)));
        if (info.Find("icon_definition") is { } idef)
        {
            idef.SetValue("name", CombatLogText.Escape(def?.Name is { Length: > 0 } n ? n : CombatLogText.WarMachineName(u.CreatureId) ?? u.Name));
            idef.SetValue("tier", u.Tier.ToString());
            idef.SetValue("town", Interaction.CreatureInfoWindow.TownName(u.Town));
        }
        info.Find("quantity")?.SetValue("value", u.Count.ToString());

        string Single(double v, double baseV) => Fmt("single_value", ("value_normal", Math.Abs(v - baseV) < 1e-6 ? Num(v) : ""),
            ("value_red", v < baseV - 1e-6 ? Num(v) : ""), ("value_green", v > baseV + 1e-6 ? Num(v) : ""));
        string Pair(double a, double baseA, double bb, double baseB) => Fmt("double_value",
            ("value1_normal", Math.Abs(a - baseA) < 1e-6 ? Num(a) : ""), ("value1_red", a < baseA - 1e-6 ? Num(a) : ""), ("value1_green", a > baseA + 1e-6 ? Num(a) : ""),
            ("value2_normal", Math.Abs(bb - baseB) < 1e-6 ? Num(bb) : ""), ("value2_red", bb < baseB - 1e-6 ? Num(bb) : ""), ("value2_green", bb > baseB + 1e-6 ? Num(bb) : ""));
        string Double(int a, int bb) => Pair(a, a, bb, bb);
        // Effective values (spells, hero, artifacts, auras) coloured against the creature's base
        // stats, as the stock info window does: green above base, red below.
        var (minDmg, maxDmg) = b.DamageRangeOf(u);
        var rows = new (int Slot, string Value)[]
        {
            (0, Single(b.AttackOf(u), u.BaseAttack)),
            (1, Single(b.DefenceOf(u), u.BaseDefence)),
            (2, Pair(Math.Round(minDmg, 1), u.BaseMinDamage, Math.Round(maxDmg, 1), u.BaseMaxDamage)),
            (3, Double(u.TopHealth, u.MaxHealthCache)),
            (4, Single(b.SpeedOf(u), u.BaseSpeed)),
            (5, Single(Math.Round(b.InitiativeOf(u), 1), u.BaseInitiative)),
            (6, Single(b.MoraleOf(u), 0)),
            (7, Single(b.LuckOf(u), 0)),
        };
        // Stat icons: the stock param icon window has no texture (Param/Icon/Back is empty)
        // and the manual's info screenshots show text rows only, so they stay hidden.
        foreach (var (slot, value) in rows)
        {
            info.Find($"param_{slot}/name")?.SetText(UiResources.Instance.Text(InfoTexts + $"param_{slot}.txt"));
            info.Find($"param_{slot}/value")?.SetText(value);
            info.SetVisible($"param_{slot}/icon", false);
        }
        if (u.MaxShots > 0)
        {
            info.Find("param_8/name")?.SetText(UiResources.Instance.Text(InfoTexts + "Range.txt"));
            info.Find("param_8/value")?.SetText(Double(u.Shots, u.MaxShots));
            info.SetVisible("param_8/icon", false);
        }
        else info.SetVisible("param_8", false);

        // Description and abilities go in the scrollable container (the template window is placed by code).
        if (info.Find("description_container") is { } cont)
        {
            info.SetVisible("description_text", false);
            var abilities = u.Abilities.Select(a => Game.Instance.Db.Abilities.GetValueOrDefault(a)?.Name).Where(x => !string.IsNullOrEmpty(x));
            var markup = (UiResources.Instance.Text("UI/CreatureInfo/CreatureInfoWindow/description_text.txt") ?? "")
                .Replace("<value=description>", CombatLogText.Escape(def?.Description ?? ""))
                .Replace("<value=abilities>", CombatLogText.Escape(string.Join((UiResources.Instance.Text(InfoTexts + "separator.txt") ?? ",") + " ", abilities)));
            cont.ClipContents = true;
            cont.AddChild(new BitmapText { Markup = markup, AnchorRight = 1, AnchorBottom = 1, OffsetRight = -24 });
        }
        int e = 0;
        foreach (var fx in u.Effects.Where(x => x.SpellLevel > 0 || x.Positive).Select(x => x.Id).Distinct())
        {
            if (e >= 5) break;
            if (SpellEffectIcon(fx) is { } icon) SetTex(info.Find($"effect_{e++}"), UiResources.Instance.Texture(icon));
        }
        info.GuiInput += ev => { if (ev is InputEventMouseButton { Pressed: true }) { info.QueueFree(); _infoPanel = null; } };
        _infoPanel = info;
        AddChild(info);
    }

    static string Num(double v) => Math.Abs(v - Math.Round(v)) < 1e-6 ? ((int)Math.Round(v)).ToString() : v.ToString("0.#");

    static string Fmt(string template, params (string K, string V)[] values)
    {
        var t = UiResources.Instance.Text(InfoTexts + template + ".txt") ?? "";
        foreach (var (k, v) in values) t = t.Replace($"<value={k}>", v);
        return t;
    }

    static string? SpellEffectIcon(string spellId)
    {
        var def = Game.Instance.Db.Spell(spellId);
        if (def == null || !Game.Instance.Fs.Exists(def.SourcePath)) return null;
        var h = (string?)Game.Instance.Xdb.Load(def.SourcePath).Root!.Element("EffectTexture")?.Attribute("href");
        return string.IsNullOrEmpty(h) ? null : XdbRef.Parse(h, def.SourcePath).Path;
    }

    // ---------------------------------------------------------------- results

    /// <summary>The original combat results screen (UI/CombatResults) from the viewing side's perspective.</summary>
    public void ShowResults(int? winner, string reason)
    {
        _spellPanel?.QueueFree();
        _infoPanel?.QueueFree();
        var view = new CombatResultsView();
        view.Fill(_screen.Session.Battle.State, _screen.Session.ViewSide, winner, reason, winner is int wi ? _screen.Session.WinnerExperience(wi) : -1);
        view.Screen.Bus.On("Close", _screen.ReturnToMenu);
        // 005836a0 (0058370f): ReplaySave is shown when the results carry a replay; it opens the Save Combat dialog (00581259).
        if (CombatReplays.HasReplay(_screen.Session))
        {
            view.Screen.SetVisible("ReplaySave", true);
            view.Screen.Bus.On("ReplaySave", () => SaveCombatDialog.Open(view.Screen));
        }
        _resultsPanel = view.Screen;
        AddChild(view.Screen);
        // Dev `--results-rhold=GROUP:I`: half a second later the right button goes down (and stays) on GROUP's CreatureIcon_I.
        if (CombatLauncher.ResultsRHold is { } rh && rh.Split(':') is [var group, var idx])
            GetTree().CreateTimer(0.5, ignoreTimeScale: true).Timeout += () =>
            {
                if (view.Screen.Find($"{group}/Units/CreatureIcon_{idx}") is not { } icon || !icon.IsVisibleInTree()) { GD.Print($"[H5] results-rhold: no {group}/{idx}"); return; }
                var at = icon.GetGlobalRect().GetCenter();
                GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = at, GlobalPosition = at });
                GD.Print($"[H5] results-rhold {group}/{idx} at {at}");
            };
    }

    /// <summary>A centred dialog on the original parchment dialog texture.</summary>
    Control PanelBase(Vector2 size, string titleMarkup)
    {
        var vp = GetViewportRect().Size;
        var panel = new Control { Position = ((vp - size) / 2).Round() - new Vector2(0, 60), Size = size, MouseFilter = MouseFilterEnum.Stop };
        var bg = UiResources.Instance.Texture("UI/CombatArena-Heavy/CombatLog/Background.dds");
        panel.AddChild(new TextureRect
        {
            Texture = bg, Size = size, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore,
        });
        panel.AddChild(new ReferenceRect { BorderColor = new Color(0.62f, 0.52f, 0.33f), BorderWidth = 2, EditorOnly = false, Size = size, MouseFilter = MouseFilterEnum.Ignore });
        panel.AddChild(new BitmapText { Markup = $"<center><h2>{titleMarkup}", Position = new Vector2(0, 8), Size = new Vector2(size.X, 32), Wrap = false });
        var close = new Button { Text = "×", Position = new Vector2(size.X - 30, 4), Size = new Vector2(26, 26), Flat = true, FocusMode = FocusModeEnum.None };
        close.Pressed += () => { if (panel != _resultsPanel) panel.QueueFree(); };
        if (titleMarkup != "Victory!" && titleMarkup != "Defeat") panel.AddChild(close);
        return panel;
    }
}

/// <summary>The combat log: original LogWindow text area plus the one-line PredictionBox.</summary>
public sealed class CombatLog
{
    readonly UiScreen _screen;
    readonly List<string> _lines = new();
    public string? Last => _lines.Count > 0 ? _lines[^1] : null;

    readonly UiScrollableContainer? _container;

    /// <summary>Lines the log window's text holds (0055a870: 0x28).</summary>
    const int ShownLines = 40;

    /// <summary>
    /// exe 0055a570: LogWindow's TextContainer (IScrollableContainer) is emptied (slot 0x2c) and gets the TextLog text
    /// view as its one item (slot 8), so the whole log scrolls under CombatLog/ScrollBar.
    /// </summary>
    public CombatLog(UiScreen screen)
    {
        _screen = screen;
        _container = screen.Find("TextContainer") as UiScrollableContainer;
        if (_container != null && screen.Find("TextLog") is { } text)
        {
            _container.ClearItems();
            _container.AddItem(text);
        }
    }

    /// <summary>0055a870's text: "&lt;br&gt;" before each line, the first included (the markup stream and layout, ports of
    /// CMLStream / CMLLayout, then start the text with an empty line, as the exe's).</summary>
    static string LogText(IEnumerable<string> lines) => string.Concat(lines.Select(l => "<br>" + l));

    public void AddLine(string markup)
    {
        if (string.IsNullOrWhiteSpace(markup)) return;
        _lines.Add(markup);
        GD.Print("[combat] " + UiResources.StripMarkup(markup));
        // 0055a870 (every frame, 0054ad10): the entries whose time has come move to the shown list (+0x28), the text is
        // rebuilt from that list's last 40 lines ((count - 0x28, at least 0) .. count, each after a "<br>"), the container
        // is emptied and gets the text view again (slots 0x2c, 8) and is scrolled to it (slot 0x1c = 00887ab0 →
        // 00887910: an item whose bottom is below the view is put with its bottom at the view's bottom): the newest
        // line is in view after every entry.
        if (_container != null)
        {
            _screen.Find("TextLog")?.SetText(LogText(_lines.TakeLast(ShownLines)));
            _container.RestorePosition(float.MaxValue);
        }
        else _screen.Find("TextLog")?.SetText(LogText(_lines.TakeLast(6)));
        _screen.Find("PredictionText")?.SetText(markup);
    }
}
