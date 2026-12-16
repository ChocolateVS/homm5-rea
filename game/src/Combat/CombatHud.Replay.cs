using Godot;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The combat replay screen's HUD (UI/CombatReplay; screen 007b06b0, controls registered by 007ae030). Plain replay
/// (mode 0, 007af660): the movie maker's cameras, LoadReplay and the movie jog dial hidden; the ATB bar and the log;
/// Exit (OnJog-Flee, Combat_Retreat 007acfc0) asks T_EXIT_TO_MAIN_MENU_QUESTION; the Menu button and Esc
/// (skip_scene, 007adee0) open the system menu in mode 3 (00758cb0 relabels it).
/// </summary>
public partial class CombatHud
{
    ReplayCombatSession? ReplaySession => _screen.Session as ReplayCombatSession;
    bool IsReplay => _screen.Session is ReplayCombatSession;
    double _timeScaleBefore = 1;

    const string EscTexts = "UI/EscMenu/RelatedTexts.(WindowRelatedTexts).xdb";
    const string ReplayTexts = "UI/CombatReplayScreen/";

    void AttachReplay(UiMessageBus bus)
    {
        var hidden = new HashSet<string>
        {
            "OnJog-Camera1", "OnJog-Camera2", "OnJog-CameraLeft", "OnJog-CameraRight", "OnJog-CameraWays",
            "OnJog-LoadReplay", "MovieJogdial", "MovieATBBar", "LogWindow", "cursor_prediction", "PredictionBox",
        };
        // Both movie jog dial backgrounds are named MovieJogdial: every node of a hidden name goes.
        foreach (var n in Screen.FindChildren("*", "", true, false).OfType<UiNode>())
            if (hidden.Contains(n.Window.Name)) n.Visible = false;
        bus.On("play_pause", () =>
        {
            if (ReplaySession is not { } r || r.AtEnd) return;
            r.Paused = !r.Paused;
        });
        // One press = one step (the accumulator of 007acbf0 / 007acc20 applied by 007ad8c0, at most 3 a frame).
        bus.On("rewind_forward", () => ReplaySession?.Step(+1));
        bus.On("rewind_backward", () => ReplaySession?.Step(-1));
        bus.On("load_replay", OpenReplayList);
        bus.On("Combat_Retreat", AskExitReplay);
        bus.On("Combat_OptionsMenu", ShowOptions);
        bus.On("switch_atb_log", ToggleLog);
        _timeScaleBefore = Engine.TimeScale;
        TreeExiting += () => Engine.TimeScale = _timeScaleBefore;
    }

    /// <summary>007adab0: PlayPause and RewindForward off at the last step, RewindBackward on past the first; the
    /// PlayPause icon shows Pause (state 0) while playing and Play (state 1) while paused (007ada10).</summary>
    void UpdateReplayButtons()
    {
        if (ReplaySession is not { } r) return;
        Engine.TimeScale = r.Speed;
        SetJog("OnJog-PlayPause", null, !r.AtEnd);
        SetJog("OnJog-RewindForward", null, r.CanStepForward);
        SetJog("OnJog-RewindBackward", null, r.CanStepBack);
        if (Screen.Find("OnJog-PlayPause") is UiNode pp && pp.State != (r.Paused || r.AtEnd ? 1 : 0) && pp.Enabled)
            pp.SetState(r.Paused ? 1 : 0);
    }

    /// <summary>The replay screen's keys (profiles/default_profile/input_a2.cfg, section replay_battle_screen):
    /// Ctrl+Left / Ctrl+Right step to the start / end, Up / Down speed ×2 / ×0.5, Tab the ATB bar / log.</summary>
    internal bool ReplayKey(InputEventKey k)
    {
        if (ReplaySession is not { } r) return false;
        switch (k.Keycode)
        {
            case Key.Left when k.CtrlPressed: r.SeekTo(0); return true;
            case Key.Right when k.CtrlPressed: r.SeekTo(r.Player.Count); return true;
            case Key.Up: r.SetSpeed(2); return true;
            case Key.Down: r.SetSpeed(0.5); return true;
            case Key.Tab: ToggleLog(); return true;
            case Key.Escape: ShowOptions(); return true;
        }
        return false;
    }

    void AskExitReplay() =>
        Options.MessageBoxes.YesNo(this, UiGameRoot.RelatedTextAt(EscTexts, "T_EXIT_TO_MAIN_MENU_TITLE") ?? "",
            UiGameRoot.RelatedTextAt(EscTexts, "T_EXIT_TO_MAIN_MENU_QUESTION") ?? "",
            yes => { if (yes) { CloseOptions(); _screen.LeaveToMainMenu(); } });

    void OpenReplayList() => CombatReplays.OpenList(this);

    static string ReplayText(string name) => UiResources.Instance.Text(ReplayTexts + name + ".txt") ?? "";

    /// <summary>The system menu in mode 3 (0075a9c0(3, 0), relabelled by 00758cb0): Save Replay (007580f0 → the Save
    /// Combat dialog), Load Replay (00758360 → the replay list), Return to Replay (00759370), Main Menu (00758460) and
    /// Quit (00758280) with their usual questions. The builder 00759d90 in mode 3: Save on when the IO helper can save
    /// (007f6a80: a container of kind 0 or 2), Load on (007f6ac0: a container), Options shown but off, Restart hidden and
    /// Surrender (the same place) shown but off; the xdb places stay (no relayout).</summary>
    void ShowReplayMenu()
    {
        var menu = new UiScreen("UI/EscMenu.(WindowScreen).xdb") { MouseFilter = MouseFilterEnum.Stop };
        void Label(string button, string text, string tip)
        {
            if (menu.Find(button) is not { } b) return;
            if (UiGameRoot.RelatedTextAt(EscTexts, text) is { Length: > 0 } t) b.SetText(t);
            if (UiGameRoot.RelatedTextAt(EscTexts, tip) is { Length: > 0 } tt) b.SetTooltip(tt);
        }
        Label("SaveBtn", "T_SAVE_REPLAY", "TT_SAVE_REPLAY");
        Label("LoadBtn", "T_LOAD_REPLAY", "TT_LOAD_REPLAY");
        Label("ReturnToGameBtn", "T_RETURN_TO_REPLAY", "TT_RETURN_TO_REPLAY");
        Label("MainMenuBtn", "", "TT_FROM_REPLAY_TO_MAINMANU");
        Label("QuitToWindowsBtn", "", "TT_QUIT_FROM_REPLAY");
        menu.SetVisible("RestartMissionBtn", false);
        menu.SetVisible("Surrender", true);
        menu.SetVisible("OptionsBtn", true);
        if (menu.Find("Surrender") is { } surrender) surrender.Enabled = false;
        if (menu.Find("OptionsBtn") is { } options) options.Enabled = false;
        if (menu.Find("SaveBtn") is { } save) save.Enabled = true;
        if (menu.Find("LoadBtn") is { } load) load.Enabled = true;
        const string exitTexts = "UI/ExitGameQuestion/Texts.(WindowRelatedTexts).xdb";
        menu.Bus.On("save", () => { CloseOptions(); if (ReplaySession is { } r) SaveCombatDialog.Open(this, r.Player.Replay); });
        menu.Bus.On("load", () => { CloseOptions(); OpenReplayList(); });
        menu.Bus.On("return_to_game", CloseOptions);
        menu.Bus.On("main_menu", () =>
            Options.MessageBoxes.YesNo(menu, UiGameRoot.RelatedTextAt(EscTexts, "T_EXIT_TO_MAIN_MENU_TITLE") ?? "",
                UiGameRoot.RelatedTextAt(EscTexts, "T_EXIT_TO_MAIN_MENU_QUESTION") ?? "",
                yes => { if (yes) { CloseOptions(); _screen.LeaveToMainMenu(); } }));
        menu.Bus.On("exit_to_windows", () =>
            Options.MessageBoxes.YesNo(menu, UiGameRoot.RelatedTextAt(exitTexts, "T_HEADER") ?? "",
                UiGameRoot.RelatedTextAt(exitTexts, "T_QUESTION") ?? "",
                yes => { if (yes) Cinematics.AfterGameSplash.ShowAndQuit(GetTree()); }));
        _escMenu = menu;
        AddChild(menu);
    }
}
