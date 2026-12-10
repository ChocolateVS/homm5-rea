using Godot;
using H5Reborn.Adventure;
using H5Reborn.Options;

namespace H5Reborn.Save;

/// <summary>
/// Adventure-map save keys from the stock bindings (profiles\default_profile\input_a2.cfg:
/// quicksave F5, save F6, load F7, quickload F8) and the autosave: at the start of each
/// human player's turn, when the "autosave" option is on (H5_Game.exe FUN_00607d50 saves
/// "autosavename" after the AI has moved and a human player is to act). The turn a game
/// starts or is loaded on is not autosaved.
/// </summary>
public partial class SaveHotkeys : Node
{
    readonly AdventureScreen _screen;
    (int Day, int Player) _turn;

    SaveHotkeys(AdventureScreen screen)
    {
        _screen = screen;
        Name = "SaveHotkeys";
        _turn = (screen.Session.S.Day, screen.Session.S.CurrentPlayer);
    }

    public static SaveHotkeys Attach(AdventureScreen screen)
    {
        if (screen.GetNodeOrNull<SaveHotkeys>("SaveHotkeys") is { } existing) return existing;
        var keys = new SaveHotkeys(screen);
        screen.AddChild(keys);
        return keys;
    }

    bool Busy => _screen.DialogLayer.GetChildCount() > 0 || _screen.Session.PendingEvents > 0;

    // Dev/test: `--save-dev=quicksave,save|load|esc|endturn[,quickload]` acts a few seconds after the map opens.
    double _devTimer = -1;
    string[] _devSteps = Array.Empty<string>();
    static bool _devUsed;

    public override void _Ready()
    {
        if (!_devUsed && OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--save-dev=")) is { } arg)
        {
            _devUsed = true;
            _devSteps = arg["--save-dev=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries);
            _devTimer = 4;
        }
        // Dev/test: `--save-roundtrip` (see RunRoundTrip). The loaded game's screen gets its own SaveHotkeys: that
        // one finishes the check.
        if (_roundTrip is { } expected) { _roundTrip = null; FinishRoundTrip(expected); }
        else if (!_roundTripUsed && OS.GetCmdlineUserArgs().Any(a => a == "--save-roundtrip")) { _roundTripUsed = true; _roundTripTimer = 4; }
    }

    static (string Hash, string File)? _roundTrip;
    static string? _roundTripState;

    /// <summary>Where two serialized states part: a few characters around the first difference of each.</summary>
    static string FirstDifference(string a, string b)
    {
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        static string Cut(string s, int at) => s[Math.Max(0, at - 160)..Math.Min(s.Length, at + 80)];
        return $"at {i} of {a.Length}/{b.Length}: saved …{Cut(a, i)}… loaded …{Cut(b, i)}…";
    }
    static bool _roundTripUsed;
    double _roundTripTimer = -1;
    const string RoundTripName = "roundtrip check";

    static string[] SaveDirFiles()
    {
        using var d = DirAccess.Open(Profiles.ProfileManager.SavesDir(Profiles.ProfileManager.CurrentName));
        return d?.GetFiles() ?? Array.Empty<string>();
    }

    void RoundTripFailed(string why)
    {
        GD.Print($"[H5] save-roundtrip: FAILED {why}");
        if (OS.GetCmdlineUserArgs().Any(a => a == "--save-roundtrip-quit")) GetTree().Quit(1);
    }

    /// <summary>
    /// `--save-roundtrip`: the real save path end to end, on desktop and in the browser. The game is saved to a slot,
    /// saved again over the same slot and loaded back; the loaded state must hash like the saved one and the saves
    /// folder must hold the one save and no temporary file. Prints "[H5] save-roundtrip: ok …",
    /// "… FAILED …" (the save or the folder is wrong) or "… STATE-DIFFERS …" (the file is intact but the restored game is
    /// not the saved one). `--save-roundtrip-quit` ends the game with exit code 0 only for ok.
    /// </summary>
    void RunRoundTrip()
    {
        var storage = SaveManager.Storage;
        var hash = _screen.Session.Game.S.ComputeHash();
        for (int i = 1; i <= 2; i++)
        {
            if (SaveManager.Save(_screen, RoundTripName, null) is { } error) { RoundTripFailed($"save {i}: {error}"); return; }
            var slots = H5.Save.SaveSlots.List(storage).Where(e => e.Header.Name == RoundTripName).ToList();
            if (slots.Count != 1) { RoundTripFailed($"save {i}: {slots.Count} saves of the name"); return; }
            if (slots[0].Header.StateHash != hash) { RoundTripFailed($"save {i}: the save's hash {slots[0].Header.StateHash} is not the game's {hash}"); return; }
        }
        var files = SaveDirFiles();
        if (files.Where(f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } tmp) { RoundTripFailed($"temporary files left: {string.Join(", ", tmp)}"); return; }
        var file = H5.Save.SaveSlots.FindByName(storage, RoundTripName)!.FileName;
        _roundTrip = (hash, file);
        _roundTripState = _screen.Session.Game.S.Serialize();
        SaveManager.TraceLoadedHash = true;
        SaveManager.LoadedHash = null;
        if (SaveManager.Load(file) is { } loadError) { _roundTrip = null; RoundTripFailed($"load: {loadError}"); }
    }

    void FinishRoundTrip((string Hash, string File) expected)
    {
        // The game as restored from the file (SaveManager.Load) is what the save must give back. By now its screen is
        // open and its map scripts have been resumed; whether they changed the state since is reported, not judged.
        var loaded = SaveManager.LoadedHash;
        var now = _screen.Session.Game.S.ComputeHash();
        bool scripts = _screen.GetNodeOrNull<Campaign.ScriptUiBridge>("ScriptUiBridge")?.Host != null;
        var files = SaveDirFiles();
        int tmp = files.Count(f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        bool ok = loaded == expected.Hash && tmp == 0;
        // The file itself came back whole either way: the load checked its state against the header's hash, which was
        // the game's (RunRoundTrip). A restored game that hashes differently is the engine's doing, not the storage's.
        if (tmp > 0) RoundTripFailed($"{tmp} temporary files left");
        else if (loaded != expected.Hash)
            GD.Print($"[H5] save-roundtrip: STATE-DIFFERS file={expected.File} intact, tmp=0, but the restored game's hash {loaded} is not the saved one {expected.Hash}; {FirstDifference(_roundTripState ?? "", SaveManager.LoadedState ?? "")}");
        else GD.Print($"[H5] save-roundtrip: ok hash={loaded} file={expected.File} saves={files.Count(f => f.EndsWith(".sav", StringComparison.OrdinalIgnoreCase))} tmp=0 "
            + (now == loaded ? "on-screen=same" : $"on-screen={now} (changed after the load; map scripts {(scripts ? "running" : "not running")})"));
        if (OS.GetCmdlineUserArgs().Any(a => a == "--save-roundtrip-quit")) GetTree().Quit(ok ? 0 : 1);
    }

    void RunDevStep(string step)
    {
        GD.Print($"[H5] save-dev: {step}");
        switch (step)
        {
            case "quicksave": SaveManager.QuickSave(_screen); break;
            case "quickload": if (SaveManager.QuickLoad() is { } e) GD.PushWarning($"[H5] quickload: {e}"); break;
            case "save": SaveLoadScreen.ShowInGame(_screen, SaveLoadScreen.Mode.Save); break;
            case "load": SaveLoadScreen.ShowInGame(_screen, SaveLoadScreen.Mode.Load); break;
            case "esc": _screen.ShowEscMenu(); break;
            case "endturn": _screen.EndTurn(); break;
        }
    }

    public override void _Process(double delta)
    {
        if (_devTimer >= 0 && (_devTimer -= delta) < 0 && _devSteps.Length > 0)
        {
            RunDevStep(_devSteps[0]);
            _devSteps = _devSteps[1..];
            if (_devSteps.Length > 0) _devTimer = 2;
        }
        if (_roundTripTimer >= 0 && (_roundTripTimer -= delta) < 0)
        {
            // Waits for the opening boxes and events, as a player's own save does.
            if (Busy || SaveManager.CannotSave(_screen) != null) _roundTripTimer = 0.5;
            else RunRoundTrip();
        }
        var s = _screen.Session;
        var turn = (s.S.Day, s.S.CurrentPlayer);
        if (turn == _turn || !s.IsHumanTurn || s.PendingEvents > 0) return;
        _turn = turn;
        if (OptionsStore.GetBool("autosave", true)) SaveManager.AutoSave(_screen);
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } k || Busy) return;
        switch (k.Keycode)
        {
            case Key.F5:
                SaveManager.QuickSave(_screen);
                break;
            case Key.F8:
                if (SaveManager.QuickLoad() is { } error) _screen.Message(SaveManager.Text("UI/SaveLoad/LoadSpecific/load.txt", "Load"), error);
                break;
            case Key.F6:
                SaveLoadScreen.ShowInGame(_screen, SaveLoadScreen.Mode.Save);
                break;
            case Key.F7:
                SaveLoadScreen.ShowInGame(_screen, SaveLoadScreen.Mode.Load);
                break;
            default:
                return;
        }
        GetViewport().SetInputAsHandled();
    }
}
