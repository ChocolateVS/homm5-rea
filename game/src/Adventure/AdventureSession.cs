using Godot;
using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;

namespace H5Reborn.Adventure;

/// <summary>
/// A local adventure game: the rules engine (H5.Adventure) plus who controls each
/// player. Human players act through the adventure screen; computer players are
/// driven by <see cref="SimpleAdventureBot"/> (a stand-in until the original AI is
/// ported). Every event the engine emits, whoever caused it, is queued for the
/// screen to animate in order.
/// </summary>
public sealed class AdventureSession
{
    public AdventureDb Db { get; }
    public AdvMap Map { get; }
    public H5.Adventure.Engine.Adventure Game { get; }
    public AdvState S => Game.S;
    public ulong Seed { get; }

    /// <summary>
    /// The hire screen's remembered column per source and row (UI state of the adventure screen, +0x5f4 of 0058e290's
    /// object): written for every row when the screen closes (006e1f00 -> 006e1c70: key = the source object and the row's
    /// first creature, value = the row's frame column 006d9000), read when it opens (006e2ee0 -> 006e0860 -> 006df350).
    /// </summary>
    public Dictionary<(int Source, string Creature), int> HireColumns { get; } = new();

    readonly Queue<(AdvEvent Event, int Player)> _events = new();
    readonly H5.Adventure.AI.OriginalAdventureAI _bot = new();
    ulong _battleSeq;

    AdventureSession(AdventureDb db, AdvMap map, H5.Adventure.Engine.Adventure game, IEnumerable<AdvEvent> opening, ulong seed)
    {
        Db = db;
        Map = map;
        Game = game;
        Seed = seed;
        H5Reborn.Game.Instance.Heroes = game.Heroes;
        foreach (var e in opening) _events.Enqueue((e, -1));
        // Capture everything, including the bots' turns, so the map shows what happened.
        Game.Observer = (cmd, result) =>
        {
            if (TraceHash) GD.Print($"[H5] adv step {++_traceSteps} {(result.Ok ? S.ComputeHash() : "rejected")} day {S.Day} p{S.CurrentPlayer} {H5.Adventure.Engine.AdvJson.Serialize(cmd)}");
            if (!result.Ok) return;
            foreach (var e in result.Events) _events.Enqueue((e, cmd.Player));
        };
        StartRecording();
    }

    // ---------------------------------------------------------------- replay (docs/REPLAYS.md)

    /// <summary>The whole-game recording (exe 007e10b0 restarts ..\Profiles\current.replay at each game start).</summary>
    public H5.Adventure.Replay.GameReplayRecorder? Recorder { get; private set; }

    /// <summary>The exe's current.replay, in the profiles folder (..\Profiles\ from the game's bin folder).</summary>
    public const string CurrentReplayFile = "current.replay";

    void StartRecording()
    {
        Recorder = H5.Adventure.Replay.GameReplayRecorder.Start(Game, "");
        // The exe appends each record to the file as it is made (007c6500, then the stream's flush vf 8); this port
        // writes the file at each end of turn and when the replay is saved.
        Recorder.Recorded += cmd => { if (cmd is EndTurnCmd) WriteCurrentReplay(); };
    }

    /// <summary>Writes the recording to current.replay (not for a network client: the host plays its commands).</summary>
    public void WriteCurrentReplay()
    {
        if (Recorder == null || IsRemote) return;
        try { SaveReplay(new H5Reborn.Save.GodotSaveStorage(H5Reborn.Profiles.ProfileManager.Root), CurrentReplayFile); }
        catch (Exception e) { GD.PushWarning($"[H5] current.replay: {e.Message}"); }
    }

    /// <summary>Writes the recording as <paramref name="fileName"/> to <paramref name="storage"/>.</summary>
    public void SaveReplay(H5.Save.ISaveStorage storage, string fileName)
    {
        if (Recorder == null) return;
        Recorder.Replay.Map = Files?.MapXdbPath ?? "";
        storage.Write(fileName, Recorder.Replay.ToBytes());
    }

    static AdventureDb? _db;

    /// <summary>Dev (`--adventure-trace-hash`): prints the state hash after every command (diff two runs' logs).</summary>
    public static bool TraceHash;
    int _traceSteps;

    /// <summary>Adventure rules data shared by every session (loaded on first use).</summary>
    public static AdventureDb SharedDb => SharedDbFor(H5Reborn.Game.Instance.Db, H5Reborn.Game.Instance.Fs);

    static readonly object DbGate = new();

    /// <summary>
    /// Loaded once, whoever asks first: the main thread (a game starts) or a hosted server's thread (a duel's heroes,
    /// LobbyService.HostAsync), which would otherwise each load their own.
    /// </summary>
    static AdventureDb SharedDbFor(H5.Core.Data.GameDatabase core, H5.Core.IO.PakFileSystem fs)
    {
        lock (DbGate) return _db ??= AdventureDb.Load(core, fs);
    }

    /// <summary>Battle seed counter; saved with the game so seeds continue identically after loading.</summary>
    public ulong BattleSeq => _battleSeq;

    /// <summary>Rebuilds a session around a game restored from a save (game/src/Save).</summary>
    public static AdventureSession Restore(MapFiles files, H5.Adventure.Engine.Adventure game, ulong seed, ulong battleSeq, H5.AdvNet.RmgSettings? generator = null) =>
        new(SharedDb, game.Map, game, Array.Empty<AdvEvent>(), seed) { Files = files, _battleSeq = battleSeq, Generator = generator };

    /// <summary>Loads a map (catalogue id, short name or .h5m path) and starts a game with one human player.</summary>
    /// <param name="campaign">a campaign mission: 006948c0 sets the setup model's campaign flag +0x1c (vf 0x5c).</param>
    /// <param name="campaignExtras">a campaign mission's carried extra heroes (start info +0x18, 0045f080), as stored.</param>
    public static AdventureSession Start(string mapQuery, ulong seed, int humanMapPlayer = -1, int difficulty = 1, bool campaign = false,
        IReadOnlyList<CampaignHeroRecord>? campaignExtras = null)
    {
        var fs = H5Reborn.Game.Instance.Fs;
        var core = H5Reborn.Game.Instance.Db;
        H5Reborn.Dev.LoadTrace.Begin($"adventure {mapQuery}");
        var db = SharedDbFor(core, fs);
        H5Reborn.Dev.LoadTrace.Mark("adventure db");
        var mapRef = MapCatalog.Find(fs, H5Reborn.Game.Instance.Install, mapQuery)
                     ?? throw new FileNotFoundException($"No adventure map matches '{mapQuery}'");
        var files = mapRef.Open(fs);
        H5Reborn.Dev.LoadTrace.Mark("map catalog + open");
        var map = new MapLoader(core, fs).Load(files);
        H5Reborn.Dev.LoadTrace.Mark("map parse");

        // A map without an active player (the placeholder Maps/Scenario/A2C3M5) is refused here: MapNotPlayableException.
        var setup = GameSetup.SinglePlayer(map, seed, humanMapPlayer, difficulty, campaign);
        int human = setup.Players.First(p => p.Human).MapPlayer;
        if (campaignExtras != null) setup.CampaignExtras = CampaignHeroRecord.InMapOrder(campaignExtras);
        var (game, opening) = H5.Adventure.Engine.Adventure.NewGame(db, map, setup);
        H5Reborn.Dev.LoadTrace.Mark("new game");
        GD.Print($"[H5] adventure {map.Id} \"{map.Name}\" {map.TilesX}x{map.TilesY}, human player {human + 1}, seed {seed}");
        return new AdventureSession(db, map, game, opening, seed) { Files = files, StartSetup = Copy(setup, seed) };
    }

    /// <summary>The map's own files (map-relative hrefs, user .h5m contents layered over the game data).</summary>
    public MapFiles Files { get; private init; } = null!;

    /// <summary>A networked game: the host simulates; this session only shows the view and sends commands.</summary>
    public H5Reborn.AdvNet.RemoteAdventure? Remote { get; private init; }
    public bool IsRemote => Remote != null;
    /// <summary>Several humans share this machine (hot-seat): the view follows whichever human is to move.</summary>
    public bool IsHotSeat => Remote == null && S.Players.Count(p => p.Human) > 1;
    int _viewer = -1;

    /// <summary>
    /// The player whose side the screen shows: this machine's player in a network game, the human to move
    /// in hot-seat (the last one during computer turns), else the single human.
    /// </summary>
    public PlayerState Human
    {
        get
        {
            if (Remote != null) return S.Players.First(p => p.Index == Remote.MyPlayer);
            if (Game.Current.Human) _viewer = Game.Current.Index;
            return S.Players.FirstOrDefault(p => p.Index == _viewer) ?? S.Players.First(p => p.Human);
        }
    }
    public bool IsHumanTurn => Remote != null ? Remote.IsMyTurn && !S.Finished : Game.Current.Human && !S.Finished;

    /// <summary>Opens the adventure screen's session for a networked game (AdvNetScreens.OpenNetworkGame).</summary>
    public static AdventureSession FromRemote(H5Reborn.AdvNet.RemoteAdventure remote)
    {
        var lm = remote.Net.Replica.Map;
        return new AdventureSession(lm.Db, lm.Map, remote.Game, Array.Empty<AdvEvent>(), 0)
        {
            Files = lm.Files ?? MapFiles.Generated(H5Reborn.Game.Instance.Fs),
            Remote = remote,
        };
    }

    /// <summary>A local game on a loaded map (stock, user or generated) with the given map players as humans (hot-seat).</summary>
    /// <param name="players">The players chosen on UI/HotSeatWait (state, race, hero, bonus; closed slots left out); null:
    /// every active map player, the given humans, with the setup model's default bonus (00ca0240).</param>
    public static AdventureSession StartLocal(H5.AdvNet.LoadedMap lm, IEnumerable<int> humanMapPlayers, ulong seed, int difficulty, H5.AdvNet.RmgSettings? generator = null, int timeLimitMinutes = 0,
        IReadOnlyList<PlayerSetup>? players = null)
    {
        var humans = humanMapPlayers.ToHashSet();
        var setup = new GameSetup { Seed = seed, Difficulty = difficulty };
        if (players != null) setup.Players.AddRange(players);
        else
            foreach (var p in lm.Map.Players.Where(p => p.Active))
                setup.Players.Add(new PlayerSetup { MapPlayer = p.Index, Human = humans.Contains(p.Index), Bonus = H5.Adventure.Engine.Adventure.DefaultStartBonus(lm.Map, p) });
        var (game, opening) = H5.Adventure.Engine.Adventure.NewGame(lm.Db, lm.Map, setup);
        GD.Print($"[H5] adventure {lm.Map.Id} local game, humans {string.Join(",", humans.Select(h => h + 1))}, seed {seed}");
        return new AdventureSession(lm.Db, lm.Map, game, opening, seed)
        {
            Files = lm.Files ?? MapFiles.Generated(H5Reborn.Game.Instance.Fs),
            Generator = generator,
            TimeLimitMinutes = timeLimitMinutes,
            StartSetup = Copy(setup, seed),
        };
    }

    /// <summary>A local game the custom-game setup (UI/CustomGameWait) already created.</summary>
    public static AdventureSession FromNewGame(MapFiles files, H5.Adventure.Engine.Adventure game, IEnumerable<AdvEvent> opening, ulong seed, H5.AdvNet.RmgSettings? generator, int timeLimitMinutes = 0,
        GameSetup? setup = null) =>
        new(game.Db, game.Map, game, opening, seed) { Files = files, Generator = generator, TimeLimitMinutes = timeLimitMinutes, StartSetup = setup == null ? null : Copy(setup, seed) };

    /// <summary>
    /// The start info this game began from (the exe's game info, game +0x624: the setup model with every slot's state,
    /// colour, race, hero and bonus, the difficulty and flags); Restart Mission starts again from it. Null for games
    /// loaded from a save.
    /// </summary>
    public GameSetup? StartSetup { get; private init; }

    static GameSetup Copy(GameSetup s, ulong seed) => s.Restart(seed);

    /// <summary>
    /// Restart Mission for a local game (007581b0 → 0075b040 → 00759500 → 007593e0(1) → 007e09c0): the game info is
    /// copied (0059fbc0: the setup model with every slot's choices, the start info), a new seed is taken (007df530,
    /// time-based) and the game starts again (007e03c0). The map is read again (scripts change it while playing);
    /// generated maps are regenerated from their options. Null when the start info is not known (a loaded game).
    /// </summary>
    public AdventureSession? Restarted(ulong seed)
    {
        if (StartSetup is not { } start || Remote != null) return null;
        var setup = Copy(start, seed);
        MapFiles files;
        AdvMap map;
        if (Generator is { } rmg)
        {
            var lm = H5Reborn.AdvNet.AdvNetGame.Maps.Load(new H5.AdvNet.AdvNetSettings { Rmg = rmg });
            files = lm.Files ?? MapFiles.Generated(H5Reborn.Game.Instance.Fs);
            map = lm.Map;
        }
        else
        {
            files = Files;
            map = new MapLoader(H5Reborn.Game.Instance.Db, H5Reborn.Game.Instance.Fs).Load(files);
        }
        var (game, opening) = H5.Adventure.Engine.Adventure.NewGame(Db, map, setup);
        GD.Print($"[H5] restart {map.Id}: seed {seed}");
        return new AdventureSession(Db, map, game, opening, seed)
        {
            Files = files, Generator = Generator, TimeLimitMinutes = TimeLimitMinutes, StartSetup = setup,
        };
    }

    /// <summary>Turn time limit in minutes, 0 = none (CWorld +0x94; custom game wait screen +0x270, hot-seat options).</summary>
    public int TimeLimitMinutes { get; set; }

    /// <summary>The random map generator's options when the map was generated (saves regenerate it, MapSpec "rmg").</summary>
    public H5.AdvNet.RmgSettings? Generator { get; init; }

    public bool TryDequeue(out AdvEvent ev, out int player)
    {
        if (Remote != null && _events.Count == 0 && Remote.TryDequeue(out var re))
        {
            // Host events carry no cause; treat them as the current player's.
            ev = re;
            player = Game.Current.Index;
            return true;
        }
        if (_events.TryDequeue(out var e)) { ev = e.Event; player = e.Player; return true; }
        ev = null!;
        player = -1;
        return false;
    }

    public int PendingEvents => _events.Count;

    /// <summary>
    /// Queues events produced outside a player command (map scripts) so they animate like any
    /// other; a trailing <see cref="ScriptResync"/> brings the view fully in line afterwards.
    /// </summary>
    public void EnqueueScripted(IEnumerable<(AdvEvent Event, int Player)> events)
    {
        foreach (var e in events) _events.Enqueue(e);
        _events.Enqueue((new ScriptResync(), -1));
    }

    /// <summary>Applies a command for the current (human) player.</summary>
    public AdvResult Apply(AdvCommand cmd)
    {
        // Network game: the host applies it; the outcome arrives as an update.
        if (Remote != null) return Remote.Apply(cmd with { Player = Remote.MyPlayer });
        // Through the script host's sink when one is attached, so map triggers see the human's actions.
        var c = cmd with { Player = Game.Current.Index };
        var r = Game.CommandSink?.Invoke(c) ?? Game.Apply(c);
        if (!r.Ok) GD.Print($"[H5] adventure command rejected: {cmd.GetType().Name}: {r.Error}");
        else H5Reborn.Audio.AdventureEventAudio.OnHumanCommand(c);
        return r;
    }

    /// <summary>
    /// Plays every consecutive computer turn (stops when a human player is to move or
    /// the game ends). Battles between computer players, and battles a computer player
    /// starts against a human, are resolved with quick combat.
    /// </summary>
    public void RunComputerTurns(int maxTurns = 16)
    {
        StartComputerTurns(maxTurns);
        while (PumpComputerTurns(double.PositiveInfinity) && !AiWaitingBattle) { }
    }

    /// <summary>
    /// The screen settles the battles with a human side that a computer player starts (exe 00432d30: such a fight is
    /// interactive for the human, or his quick combat — 008545b0): the computer turn waits for them
    /// (<see cref="AiWaitingBattle"/>). Off (tools, a session without a screen): the computer player resolves them itself.
    /// </summary>
    public bool ScreenSettlesBattles
    {
        get => _bot.LeaveBattle != null;
        set => _bot.LeaveBattle = value ? g => H5.Adventure.Engine.QuickCombat.HumanSides(g).Any(h => h) : null;
    }

    /// <summary>The running computer turn waits for the pending battle to be settled (<see cref="ScreenSettlesBattles"/>).</summary>
    public bool AiWaitingBattle => _aiTurn is { WaitingBattle: true } && S.Battle != null;

    H5.Adventure.AI.AdventureAiTurn? _aiTurn;
    int _computerTurnsLeft;
    static readonly System.Diagnostics.Stopwatch AiClock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>True while a batch of computer turns started by <see cref="StartComputerTurns"/> is still being played.</summary>
    public bool ComputerTurnsRunning => _aiTurn != null || (_computerTurnsLeft > 0 && !S.Finished && !Game.Current.Human && Remote == null);

    /// <summary>The current computer turn's phase (null when none is running).</summary>
    public H5.Adventure.AI.AiPhase? ComputerPhase => _aiTurn?.Phase;

    /// <summary>
    /// Starts playing up to <paramref name="maxTurns"/> consecutive computer turns through <see cref="PumpComputerTurns"/>
    /// (stops earlier when a human player is to move or the game ends).
    /// </summary>
    public void StartComputerTurns(int maxTurns = 16)
    {
        if (Remote != null) return; // the host plays computer turns
        _computerTurnsLeft = maxTurns;
    }

    /// <summary>
    /// One frame's share of the computer turns (the exe's AI pump, CPlayerAI 0086dd40: the turn's phases run for about
    /// <paramref name="budgetMs"/>, then the next call resumes where this one stopped). The turns' results do not depend
    /// on the budget. The time limit is the console variable ai_time_limit on the real clock, as in the exe. Returns
    /// <see cref="ComputerTurnsRunning"/>.
    /// </summary>
    public bool PumpComputerTurns(double budgetMs, bool stopAfterTurn = false)
    {
        long until = double.IsPositiveInfinity(budgetMs) ? long.MaxValue : AiClock.ElapsedTicks + (long)(budgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
        while (true)
        {
            if (_aiTurn == null)
            {
                if (Remote != null || _computerTurnsLeft <= 0 || S.Finished || Game.Current.Human) { _computerTurnsLeft = 0; return false; }
                _computerTurnsLeft--;
                _aiTurn = _bot.BeginTurn(Game, Seed ^ (ulong)(S.Day * 977 + S.CurrentPlayer * 31) ^ ++_battleSeq,
                                         () => AiClock.ElapsedMilliseconds, AiTimeLimitMs());
            }
            double left = until == long.MaxValue ? double.PositiveInfinity : (until - AiClock.ElapsedTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (_aiTurn.Pump(Math.Max(0, left)))
            {
                if (_aiTurn.TimedOut) GD.Print($"[H5] computer turn: time limit ({AiTimeLimitMs() / 1000} seconds)");
                _aiTurn = null;
                if (stopAfterTurn) return ComputerTurnsRunning;
            }
            else if (_aiTurn.WaitingBattle) return true;
            if (AiClock.ElapsedTicks >= until) return ComputerTurnsRunning;
        }
    }

    /// <summary>ai_time_limit (DAT_00f440d0, ms; `setvar ai_time_limit` from a script or the console).</summary>
    static uint AiTimeLimitMs()
    {
        string? v;
        lock (H5.Scripting.Runtime.BaseLibrary.ConsoleVars) H5.Scripting.Runtime.BaseLibrary.ConsoleVars.TryGetValue("ai_time_limit", out v);
        return uint.TryParse(v, out uint ms) ? ms : H5.Adventure.AI.AdventureAiTurn.DefaultTimeLimitMs;
    }

    // ---------------------------------------------------------------- battles

    /// <summary>Builds the pending battle (side 0 = attacking hero) for the combat screen.</summary>
    public BattleState CreatePendingBattle(out ulong seed)
    {
        seed = Seed ^ (0x9E3779B97F4A7C15UL * ++_battleSeq);
        return Game.CreatePendingBattle(seed);
    }

    /// <summary>
    /// Feeds a finished battle back to the adventure engine with its end reason: the engine treats a "fled" /
    /// "surrender" end as the loser leaving alive, whichever side retreated (CFinishCombat 00af64b0).
    /// </summary>
    public AdvResult ResolveBattle(BattleState finished)
    {
        List<ArmySlot> Survivors(int side) => H5.Combat.TacticsArrangement.Survivors(finished, side);
        int winner = finished.Winner ?? 1;
        return Apply(new ResolveBattleCmd(winner, Survivors(0), Survivors(1), AttackerFled: winner == 1 && Retreated(finished))
        { HeroMana = finished.Heroes.Select(h => h.Mana).ToArray(), ResourcesSpent = finished.Heroes.SelectMany(h => h.ResourcesSpent).ToArray(), WandCharges = finished.Heroes.Select(h => h.Wands.Select(w => w.Charges).ToArray()).ToArray(), EndReason = finished.EndReason ?? "",
          AttackerOutcome = H5.Combat.TacticsArrangement.Outcome(finished, 0), DefenderOutcome = H5.Combat.TacticsArrangement.Outcome(finished, 1), Kills = finished.Kills, WinnerDefeated = finished.WinnerDefeated });
    }

    /// <summary>The battle ended with the loser fleeing or surrendering (engine EndReason "fled" / "surrender").</summary>
    public static bool Retreated(BattleState s) => s.EndReason is "fled" or "surrender";

    /// <summary>
    /// The pending battle as the exe's quick combat runs it (CQuickCombat 00c1fc40: the combat AI commands both sides,
    /// a number of commands per call), in steps: true after each command. The finished battle goes to
    /// <paramref name="fought"/>, then its result to <paramref name="done"/> (not applied: <see cref="ApplyBattleResult"/>).
    /// </summary>
    public IEnumerable<bool> QuickCombatSteps(Action<H5.Combat.Battle> fought, Action<ResolveBattleCmd> done) =>
        H5.Adventure.Engine.QuickCombat.ResolveSteps(Game, Seed ^ ++_battleSeq,
            new H5.Combat.AI.OriginalBattleAI { UseMagicForHuman = H5Reborn.Options.OptionsStore.GetBool("combat_ai_use_magic_for_human") }, done, fought);

    public AdvResult ApplyBattleResult(ResolveBattleCmd cmd) => Apply(cmd);

    public AdvResult QuickCombat() => Apply(H5.Adventure.Engine.QuickCombat.Resolve(Game, Seed ^ ++_battleSeq,
        new H5.Combat.AI.OriginalBattleAI { UseMagicForHuman = H5Reborn.Options.OptionsStore.GetBool("combat_ai_use_magic_for_human") }));   // options screen, as CombatScreen
}

/// <summary>Client-side marker queued after script-made events: resync every model with the state.</summary>
public sealed record ScriptResync : AdvEvent;
