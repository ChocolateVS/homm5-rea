using Godot;
using H5.Combat;
using H5.Save;
using H5Reborn.Save;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// Combat replays in the game (docs/REPLAYS.md "Combat replays"): every battle on the combat screen records
/// (CReplayBattleSaver, combat init 00af6fe0 → 00c585d0); the results screen's ReplaySave and the console's
/// <c>replay_save &lt;name&gt;</c> save it into the Replays folder as replay_&lt;id&gt;.sav; the main menu's
/// Options → Combat Replay → LoadReplay → Combat Replay lists them and plays one on the replay screen.
/// </summary>
public static class CombatReplays
{
    /// <summary>The exe's Replays\ folder (beside the profiles); the browser keeps it in IndexedDB like the saves.</summary>
    public const string Dir = "user://Replays";

    public static ISaveStorage Storage => new GodotSaveStorage(Dir);

    /// <summary>The battle being recorded now (the combat screen's saver), or null.</summary>
    public static CombatReplayRecorder? Current { get; private set; }
    static CombatSession? _session;

    /// <summary>Combat init: a new saver for a battle on the combat screen (not for a replay being watched).</summary>
    public static void Record(CombatSession session)
    {
        if (session is ReplayCombatSession) return;
        _session = session;
        H5.Scripting.Runtime.GameConsole.CombatCommand = ConsoleCommand;
        Current = new CombatReplayRecorder(session.Battle, session.Opening);
        // CReplayBattleSaver vf 0x0c (00c57660): the two sides' player names, default_player1_name / default_player2_name.
        Current.Replay.Players = new[] { PlayerName(0), PlayerName(1) };
        Current.Replay.ViewSide = session.ViewSide;
        Current.Replay.Presets = session.Presets.ToArray();
        Current.Replay.Seed = session.Seed;
        Current.Replay.DuelMode = session.IsDuelMode;
    }

    /// <summary>GAP: the exe's player names (the player actor's name) are not ported; the defaults are used.</summary>
    static string PlayerName(int side) =>
        UiResources.StripMarkup(UiGameRoot.Text(side == 0 ? "default_player1_name" : "default_player2_name")
            ?? UiResources.Instance.Text($"UI/default_player{side + 1}_name.txt") ?? $"Player {side + 1}").Trim();

    /// <summary><c>replay_shortname_format</c>: "&lt;player1&gt; vs &lt;player2&gt;" (007f88e0).</summary>
    public static string ShortName(CombatReplay r)
    {
        var f = UiResources.Instance.Text("UI/replay_shortname_format.txt")?.Trim() is { Length: > 0 } t ? t : "<value=player1> vs <value=player2>";
        return f.Replace("<value=player1>", r.Players.ElementAtOrDefault(0) ?? "").Replace("<value=player2>", r.Players.ElementAtOrDefault(1) ?? "");
    }

    /// <summary>The results screen shows ReplaySave when the results carry a replay (005836a0 at 0058370f).</summary>
    public static bool HasReplay(CombatSession session) => Current != null && ReferenceEquals(_session, session);

    public static List<SaveEntry> List()
    {
        var storage = Storage;
        var list = new List<SaveEntry>();
        foreach (var f in storage.List())
        {
            if (CombatReplay.IdOf(f) is null) continue;
            try
            {
                var r = CombatReplay.FromBytes(storage.Read(f));
                list.Add(new SaveEntry(f, new SaveHeader { Name = r.Name, SavedUtc = DateTimeOffset.FromUnixTimeSeconds(r.Saved).UtcDateTime, MapDescription = r.Description, Players = -1, Difficulty = -1 }));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException) { GD.PushWarning($"[H5] combat replay {f}: {e.Message}"); }
        }
        // GAP: the exe list's order is the shared save-list code's (not traced); newest first as the save lists.
        return list.OrderByDescending(e => e.Header.SavedUtc).ToList();
    }

    public static CombatReplay Load(string fileName) => CombatReplay.FromBytes(Storage.Read(fileName));

    /// <summary>The file of a replay already saved under <paramref name="name"/> (the Save Combat dialog asks saveload_resave), or null.</summary>
    public static string? FileOf(string name) => List().FirstOrDefault(e => string.Equals(e.Header.Name, name, StringComparison.OrdinalIgnoreCase))?.FileName;

    /// <summary>
    /// Writes the current battle's replay (00823840 → 00825190 → 00822990): an empty name becomes
    /// <c>replayformat</c> "&lt;shortname&gt; - &lt;n&gt;" (007f5ce0), at most 60 characters; an existing name is overwritten,
    /// else the file is replay_&lt;first free id&gt;.sav (007e9370). Returns the file name.
    /// </summary>
    public static string Save(string name, string description, CombatReplay? replay = null)
    {
        replay ??= Current?.Snapshot(_session!.Battle) ?? throw new InvalidOperationException("no combat replay");
        var storage = Storage;
        var existing = storage.List().ToList();
        name = name.Trim();
        if (name.Length == 0)
        {
            var taken = List().Select(e => e.Header.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var format = UiResources.Instance.Text("UI/combat_replay_saveformat.txt")?.Trim() is { Length: > 0 } t ? t : "<value=name> - <value=id>";
            for (int n = 1; n <= 100; n++)
            {
                name = format.Replace("<value=name>", ShortName(replay)).Replace("<value=id>", n.ToString());
                if (!taken.Contains(name)) break;
            }
        }
        if (name.Length > 60) name = name[..60];
        replay.Name = name;
        replay.Description = description;
        replay.Saved = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var file = FileOf(name) ?? CombatReplay.FileName(CombatReplay.FirstFreeId(existing));
        storage.Write(file, replay.ToBytes());
        GD.Print($"[H5] combat replay saved: {file} \"{name}\" ({replay.Steps.Count} steps)");
        return file;
    }

    /// <summary>The console command <c>replay_save</c> (0053eda0): with a name it saves at once, else prints its usage.</summary>
    public static bool ConsoleCommand(string name, List<string> args)
    {
        if (name != "replay_save" || Current == null
            || (Engine.GetMainLoop() as SceneTree)?.CurrentScene is not CombatScreen { Session: var s } || !ReferenceEquals(s, _session)) return false;
        if (args.Count == 0)
        {
            H5.Scripting.Runtime.GameConsole.Print("<color=green>usage: replay_save replay_name");
            H5.Scripting.Runtime.GameConsole.Print("<color=green>save replay immediately");
            return true;
        }
        Save(string.Join(' ', args), "");
        return true;
    }

    /// <summary>
    /// The combat replay list (007f9900 / 007f9480 kind 5, UI/LoadCombatReplay): Replay (load) plays the chosen one
    /// (0080b570 → CICombatReplayLoad 007e59c0 → the replay screen), Delete asks and removes it, Back closes.
    /// GAP: the load_shure question (asked when the screen's +0x298 is 0) is not asked.
    /// </summary>
    public static void OpenList(Control parent, Action? closed = null)
    {
        SaveLoadScreen? list = null;
        list = new SaveLoadScreen(SaveLoadScreen.Mode.LoadCombatReplay, null, null, () => { list!.QueueFree(); closed?.Invoke(); },
            onLoad: e =>
            {
                if (Watch(e.FileName) is { } error)
                    Options.MessageBoxes.Message(parent, SaveManager.Text("UI/Common/error.txt", "Error"), error);
            })
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
            ExternalSource = List,
            ExternalDelete = e => { Storage.Delete(e.FileName); list!.Reload(); },
        };
        parent.AddChild(list);
        list.Reload();   // the entries come from ExternalSource, set after the constructor's first fill
    }

    /// <summary>Opens the replay screen on a saved replay (playing from the start); returns the error text when it cannot be read.</summary>
    public static string? Watch(string fileName)
    {
        CombatReplay replay;
        try { replay = Load(fileName); }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            GD.PushWarning($"[H5] combat replay {fileName}: {e.Message}");
            return SaveManager.Text("UI/Common/save_wrong.txt", "Wrong save");
        }
        var session = new ReplayCombatSession(new CombatReplayPlayer(Game.Instance.Db, replay), fileName);
        session.Rebuild += () => { session.ClearForRebuild(); CombatScreen.Open(session); };
        CombatScreen.ReturnHandler = null;
        CombatScreen.DropParkedScene();
        GD.Print($"[H5] combat replay open: {fileName} \"{replay.Name}\" ({replay.Steps.Count} steps)");
        CombatScreen.Open(session);
        return null;
    }
}
