using Godot;
using H5.Combat;
using H5.Save;
using H5Reborn.Save;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// Combat replays in the game (docs/REPLAYS.md "Combat replays"): every battle on the combat screen records
/// (CReplayBattleSaver, combat init 00af6fe0 → 00c585d0); the results screen's ReplaySave and the console's
/// <c>replay_save &lt;name&gt;</c> save it into the Replays folder as &lt;name&gt;.sav; the main menu's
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
        Current = new CombatReplayRecorder(session.Battle.State, session.Opening);
        _startTicks = Time.GetTicksMsec();
        // CReplayBattleSaver vf 0x0c (00c57660): the two sides' player names (+0x8c side 0, +0x80 side 1): the side's
        // player object's name (combat vf 0x84(side) → vf 4 → vf 0x38), and when that is empty 00c57060: the side's
        // vf 0x10 → vf 4 list, its first entry's definition (004bcbc0) name text (004c7430) — the side's hero's name.
        // GAP: our combat sessions carry no player objects (their names untraced), so the fallback names the sides;
        // a side without a hero stays empty and the header takes the defaults (007f88e0).
        var heroes = session.Battle.State.Heroes;
        Current.Replay.Players = new[] { HeroName(heroes[0]), HeroName(heroes[1]) };
        // The arena name (00c57660: the DuelArenasTable entry whose scene is the battle's, saver +0x74).
        var scene = session.Battle.State.Arena;
        Current.Replay.ArenaName = HotseatDuelScreen.LoadArenas().FirstOrDefault(a => a.Scene != null && string.Equals(a.Scene, scene, StringComparison.OrdinalIgnoreCase))?.Name ?? "";
        Current.Replay.ViewSide = session.ViewSide;
        Current.Replay.Presets = session.Presets.ToArray();
        Current.Replay.Seed = session.Seed;
        Current.Replay.DuelMode = session.IsDuelMode;
    }

    static ulong _startTicks;

    /// <summary>The recorder's clock: <see cref="CombatReplay.StartMark"/> + real ms since the combat screen opened.</summary>
    static uint Now() => CombatReplay.StartMark + (uint)Math.Min(uint.MaxValue - CombatReplay.StartMark, Time.GetTicksMsec() - _startTicks);

    /// <summary>The combat screen starts playing a batch of events (an action): BeginAction (00c57420) with what it shows.
    /// The session's battle is read each time, so a network copy whose battle is replaced keeps being recorded.</summary>
    public static void Shown(CombatSession session, IReadOnlyList<BattleEvent> batch)
    {
        if (HasReplay(session)) Current!.BeginAction(batch, session.Battle.State, Now());
    }

    /// <summary>The combat screen finished playing (EndAction 00c56fc0).</summary>
    public static void Idle(CombatSession session)
    {
        if (HasReplay(session)) Current!.EndAction(Now());
    }

    /// <summary>007f88e0: an empty name is <c>default_player1_name</c> / <c>default_player2_name</c> ("Player1" / "Player2").</summary>
    static string DefaultName(int slot) =>
        UiResources.StripMarkup(UiGameRoot.Text($"default_player{slot}_name")
            ?? UiResources.Instance.Text($"UI/default_player{slot}_name.txt") ?? $"Player{slot}").Trim();

    static string HeroName(H5.Combat.HeroState h) =>
        h.Present && Game.Instance.Heroes.TryGetValue(h.HeroId, out var def) ? def.Name.Trim() : "";

    /// <summary><c>replay_shortname_format</c> "&lt;player1&gt; vs &lt;player2&gt;" (007f88e0): player1 is side 1's name
    /// (battle info +0x70 = saver +0x80), player2 side 0's (+0x7c = +0x8c). The list and the info panel show it.</summary>
    public static string ShortName(CombatReplay r)
    {
        var f = UiResources.Instance.Text("UI/replay_shortname_format.txt")?.Trim() is { Length: > 0 } t ? t : "<value=player1> vs <value=player2>";
        string Of(int side, int slot) => r.Players.ElementAtOrDefault(side) is { Length: > 0 } n ? n : DefaultName(slot);
        return f.Replace("<value=player1>", Of(1, 1)).Replace("<value=player2>", Of(0, 2));
    }

    /// <summary>The info panel's arena type (007f88e0): the arena name, else <c>default_arena_name</c> "Game Arena".</summary>
    public static string ArenaName(CombatReplay r) =>
        r.ArenaName is { Length: > 0 } n ? n : UiResources.Instance.Text("UI/default_arena_name.txt")?.Trim() ?? "";

    /// <summary>The results screen shows ReplaySave when the results carry a replay (005836a0 at 0058370f).</summary>
    public static bool HasReplay(CombatSession session) => Current != null && ReferenceEquals(_session, session);

    public static List<SaveEntry> List()
    {
        var storage = Storage;
        var list = new List<SaveEntry>();
        foreach (var f in storage.List())
        {
            if (!f.EndsWith(".sav", StringComparison.OrdinalIgnoreCase)) continue;   // "*.sav" (00e45bc4, 007e5580)
            try
            {
                var r = CombatReplay.FromBytes(storage.Read(f), headerOnly: true);
                // The list item's name is the short name (007fbba0: savename = header +0x1e0); the info panel
                // (007f7540) shows the arena name, the arena size and the description.
                list.Add(new SaveEntry(f, new SaveHeader
                {
                    Name = ShortName(r), SavedUtc = DateTimeOffset.FromUnixTimeSeconds(r.Saved).UtcDateTime,
                    MapName = ArenaName(r), MapDescription = r.Description, Players = -1, Difficulty = -1,
                }));
            }
            // A file the header reader rejects is left out of the list without a message (007e65a0, 007f37f0).
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException) { GD.PushWarning($"[H5] combat replay {f}: {e.Message}"); }
        }
        // 007ea660 with 007e4b70: newest file time first.
        return list.OrderByDescending(e => e.Header.SavedUtc).ToList();
    }

    public static CombatReplay Load(string fileName) => CombatReplay.FromBytes(Storage.Read(fileName));

    /// <summary>The file a name is saved as (00822990: the Replays folder, the name cut at 60 characters, ".sav" added
    /// unless there).</summary>
    public static string FileNameOf(string name)
    {
        name = name.Trim();
        if (name.Length > 60) name = name[..60];
        return name.EndsWith(".sav", StringComparison.OrdinalIgnoreCase) ? name : name + ".sav";
    }

    /// <summary>The file of a replay already saved under <paramref name="name"/> (the Save Combat dialog asks saveload_resave), or null.</summary>
    public static string? FileOf(string name)
    {
        var file = FileNameOf(name);
        return Storage.List().FirstOrDefault(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Writes the current battle's replay (00823840 → 00825190 → 00822990) as Replays/&lt;name&gt;.sav (the name cut at
    /// 60 characters; an existing file is overwritten after the dialog's saveload_resave). Returns the file name.
    /// </summary>
    public static string Save(string name, string description, CombatReplay? replay = null)
    {
        replay ??= Current?.Snapshot(_session!.Battle.State, Now()) ?? throw new InvalidOperationException("no combat replay");
        var storage = Storage;
        name = name.Trim();
        if (name.Length == 0)
        {
            // 00822990 → 007e7790: a generated name. UNVERIFIED which format 007e7790 uses (replayformat 007f5ce0 per
            // the earlier trace); not reachable from the dialog (OK needs a name) nor the console (usage without one).
            var taken = storage.List().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var format = UiResources.Instance.Text("UI/combat_replay_saveformat.txt")?.Trim() is { Length: > 0 } t ? t : "<value=name> - <value=id>";
            for (int n = 1; n <= 100; n++)
            {
                name = format.Replace("<value=name>", ShortName(replay)).Replace("<value=id>", n.ToString());
                if (!taken.Contains(FileNameOf(name))) break;
            }
        }
        // The typed name names the file (00822990); the header keeps the short name, the arena and the description.
        var file = FileNameOf(name);
        replay.Name = Path.GetFileNameWithoutExtension(file);
        replay.Description = description;
        replay.Saved = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        storage.Write(file, replay.ToBytes());
        GD.Print($"[H5] combat replay saved: {file} ({replay.Steps.Count} steps)");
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
    /// No load_shure: it is asked only when the screen's +0x298 is 0, and every replay-list opener passes 1
    /// (00691f74, 00692004, 007f9964).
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
        CombatReplayPlayer player;
        try { replay = Load(fileName); player = new CombatReplayPlayer(Game.Instance.Db, replay); }
        // A file of another format version (1: the commands of bee62b06) or a broken one: the stock message.
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            GD.PushWarning($"[H5] combat replay {fileName}: {e.Message}");
            return SaveManager.Text("UI/Common/save_wrong.txt", "Wrong save");
        }
        var session = new ReplayCombatSession(player, fileName);
        session.Rebuild += () => { session.ClearForRebuild(); CombatScreen.Open(session); };
        CombatScreen.ReturnHandler = null;
        CombatScreen.DropParkedScene();
        GD.Print($"[H5] combat replay open: {fileName} \"{replay.Name}\" ({replay.Steps.Count} steps)");
        CombatScreen.Open(session);
        return null;
    }
}
