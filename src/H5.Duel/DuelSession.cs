using System.Text.Json;
using System.Text.Json.Nodes;
using H5.Combat;
using H5.Core.Data;
using H5.Net;

namespace H5.Duel;

// Duel mode over the network. The server owns the authoritative battle. Every
// client builds a replica from the same initial state (sent in GameStarted.Setup),
// applies each accepted command from GameUpdate, and compares the resulting
// state hash with the server's to detect desyncs. Replicas let the client UI ask
// the engine for legal actions without a round trip.
//
// GameStarted.Setup: { "side": n, "presets": [a, b], "state": <BattleState json>, "opening": [events], "turn_speed": s }
// GameCommand.Command: a BattleCommand json ("$t" tagged)
// GameUpdate.Events:  { "command": <BattleCommand json with Side>, "events": [BattleEvent json] }

/// <param name="heroes">Builds the two combat heroes from the chosen presets and the seed (the game passes
/// H5.Adventure's map-hero creation, <c>Adventure.DuelHeroes</c>); null uses the raw preset records.</param>
public sealed class DuelSessionFactory(GameDatabase db, Func<int, int, ulong, (HeroInstance A, HeroInstance B)>? heroes = null) : IGameSessionFactory
{
    public string Mode => "duel";
    public int MinPlayers => 2;
    public int MaxPlayers => 2;

    public string? ValidatePlayerOptions(JsonObject? options)
    {
        if (options?["preset"] is not JsonValue v || !v.TryGetValue<int>(out var p)) return null;
        return p >= 0 && p < db.DuelPresets.Count ? null : $"preset must be 0..{db.DuelPresets.Count - 1}";
    }

    public IGameSession Create() => new DuelSession(db, heroes);
}

/// <summary>
/// Network triple duel ("Chess 3x3" over the network: the stock Create Game dialog's triple_heroes box, its default kept in
/// duel_triple_heroes_default (0072f260 / 0072f3d0); the room then runs CMPDMWaitScreen&lt;CTripleHeroesView&gt; with
/// CDMMultiplayerHost/ClientLogic&lt;CTripleHeroesView&gt;). Each player's page state (CTripleHeroesView::SState: three
/// slots, each set / random / preset, random slots already rolled by their owner, 00748050) travels as that player's
/// options, {"triple":[{"preset":p,"random":b}×3]}, as CSetPresets&lt;SState&gt; does (serialiser 007415d0: the state and
/// an int); the start (CStartDMGame&lt;SState&gt;, serialiser 00741c80: settings, host state, client state, players' start
/// info) builds the battle of the three pairs (CDuelCombatCmd 00a77b10, <see cref="TripleDuelSetup"/>), pair i from
/// slot i of both pages, each pair's heroes as the hot seat makes them (seed + i).
/// </summary>
public sealed class TripleDuelSessionFactory(GameDatabase db, Func<int, int, ulong, (HeroInstance A, HeroInstance B)>? heroes = null) : IGameSessionFactory
{
    public string Mode => "triple";
    public int MinPlayers => 2;
    public int MaxPlayers => 2;

    public string? ValidatePlayerOptions(JsonObject? options)
    {
        if (options?["triple"] is null) return null;
        var picks = DuelSession.TripleOf(options);
        // 00748510 rejects a state without exactly three slots; a page never repeats a preset (00748050 / 00747300).
        if (picks == null || picks.Length != 3) return "a triple duel needs three heroes";
        if (picks.Any(p => p < 0 || p >= db.DuelPresets.Count)) return $"preset must be 0..{db.DuelPresets.Count - 1}";
        return picks.Distinct().Count() == 3 ? null : "the three heroes must differ";
    }

    public IGameSession Create() => new DuelSession(db, heroes, triple: true);
}

public sealed class DuelSession(GameDatabase db, Func<int, int, ulong, (HeroInstance A, HeroInstance B)>? heroes = null, bool triple = false,
    Func<long>? clock = null) : IGameSession, ITickableSession, IDeadlineSession
{
    Battle _battle = null!;
    DynamicBattleTimer? _timer;
    readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);

    public Battle Battle => _battle;
    /// <summary>The dynamic battle's clock (null when the room's combat turn speed is off).</summary>
    public DynamicBattleTimer? Timer => _timer;

    /// <summary>When the timed state's time runs out (the server ticks the session then).</summary>
    public long? NextDeadlineMs =>
        _timer is { FullMs: > 0 } t && t.Key.State != TimedState.None && _battle?.State.Phase != BattlePhase.Finished ? t.DeadlineMs : null;

    /// <summary>
    /// The room's combat turn speed (MPDMWait combatturnspeedscroll → the start's settings [5] → CCombat +0x13c; 0 off,
    /// 1 slow, 2 normal, 3 fast): {"turn_speed": n} in the room settings.
    /// </summary>
    public static int TurnSpeedOf(JsonObject? roomSettings) =>
        roomSettings?["turn_speed"] is JsonValue v && v.TryGetValue<int>(out var i) ? Math.Clamp(i, 0, 3) : 0;

    public static int PresetOf(RoomPlayer p, int fallback) =>
        p.Options?["preset"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

    /// <summary>
    /// The room's duel arena: the host's arena selector (CDMScreenView 007447f0 / 00744470, shared by the hot-seat and
    /// network duel screens) travels in the settings the start carries (CStartDMGame serialiser 00741c80), as
    /// {"arena": DuelArenasTable index, "arena_scene": its CombatScene, Random_Arena already resolved (00743f80)}; null
    /// (no or unknown scene): the engine's pick.
    /// </summary>
    public string? ArenaOf(JsonObject? roomSettings) =>
        roomSettings?["arena_scene"] is JsonValue v && v.TryGetValue<string>(out var s) && db.Arenas.ContainsKey(s) ? s : null;

    /// <summary>A player's triple-duel page (the three slots' presets), or null.</summary>
    public static int[]? TripleOf(JsonObject? options) =>
        options?["triple"] is JsonArray arr
            ? arr.Select(n => n is JsonObject o && o["preset"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : -1).ToArray()
            : null;

    public IReadOnlyList<JsonNode> Start(IReadOnlyList<RoomPlayer> playersBySide, JsonObject? roomSettings, ulong seed)
    {
        int a = PresetOf(playersBySide[0], 0), b = PresetOf(playersBySide[1], 1);
        var arena = ArenaOf(roomSettings);
        BattleState state;
        int[]? ta = null, tb = null;
        if (triple)
        {
            ta = TripleOf(playersBySide[0].Options) ?? new[] { 0, 1, 2 };
            tb = TripleOf(playersBySide[1].Options) ?? new[] { 0, 1, 2 };
            a = ta[0];
            b = tb[0];
            var ha = new List<HeroInstance>();
            var hb = new List<HeroInstance>();
            for (int i = 0; i < Math.Min(ta.Length, tb.Length); i++)
            {
                var (x, y) = heroes != null ? heroes(ta[i], tb[i], seed + (ulong)i) : (db.DuelPresets[ta[i]].Hero, db.DuelPresets[tb[i]].Hero);
                ha.Add(x);
                hb.Add(y);
            }
            state = TripleDuelSetup.Create(db, ha, hb, seed, arena);
        }
        else if (heroes == null) state = BattleSetup.CreateDuel(db, a, b, seed, arena: arena);
        else { var (ha, hb) = heroes(a, b, seed); state = BattleSetup.CreateDuel(db, ha, hb, seed, arena: arena); }
        // The initial state is captured before Begin() so replicas reproduce the opening exactly.
        var stateJson = JsonNode.Parse(state.Serialize())!;
        _battle = new Battle(db, state);
        var opening = JsonNode.Parse(MessageJson.Serialize(_battle.Begin()))!;
        int speed = TurnSpeedOf(roomSettings);
        if (speed > 0) { _timer = new DynamicBattleTimer(speed); _timer.Refresh(_battle, _clock()); }
        return playersBySide.Select((_, side) =>
        {
            var setup = new JsonObject
            {
                ["side"] = side,
                ["presets"] = new JsonArray(a, b),
                ["state"] = stateJson.DeepClone(),
                ["opening"] = opening.DeepClone(),
                ["turn_speed"] = speed,
            };
            if (ta != null && tb != null)
                setup["triple"] = new JsonArray(new JsonArray(ta.Select(x => (JsonNode)x).ToArray()), new JsonArray(tb.Select(x => (JsonNode)x).ToArray()));
            return (JsonNode)setup;
        }).ToList();
    }

    public SessionResult Apply(int side, JsonNode command)
    {
        BattleCommand cmd;
        try { cmd = MessageJson.DeserializeCommand(command.ToJsonString()); }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return new SessionResult.Rejected("malformed command"); }
        // Never trust the client's claimed side; a timeout is the host's alone (Tick).
        if (cmd is TimeoutCmd) return new SessionResult.Rejected("timeouts come from the host");
        cmd = cmd with { Side = side };
        return Run(cmd);
    }

    /// <summary>Dynamic battle: the host's clock runs the timed states and applies their expiry like a command.</summary>
    public SessionResult? Tick(long nowMs)
    {
        if (_timer == null || _battle == null || _battle.State.Phase == BattlePhase.Finished) return null;
        return _timer.Tick(_battle, nowMs) is { } t && Run(t) is SessionResult.Accepted a ? a : null;
    }

    SessionResult Run(BattleCommand cmd)
    {
        var result = _battle.Apply(cmd);
        if (!result.Ok) return new SessionResult.Rejected(result.Error ?? "rejected");
        _timer?.Refresh(_battle, _clock());

        var payload = new JsonObject
        {
            ["command"] = JsonNode.Parse(MessageJson.Serialize(cmd)),
            ["events"] = JsonNode.Parse(MessageJson.Serialize(result.Events)),
        };
        GameEnded? ended = null;
        if (_battle.State.Phase == BattlePhase.Finished)
            ended = new GameEnded(_battle.State.Winner, string.IsNullOrEmpty(_battle.State.EndReason) ? "battle over" : _battle.State.EndReason);
        return new SessionResult.Accepted(payload, _battle.State.ComputeHash(), ended);
    }

    public GameEnded? OnSideLeft(int side) =>
        _battle.State.Phase == BattlePhase.Finished ? null : new GameEnded(1 - side, "opponent left");
}

/// <summary>
/// Client-side replica of a networked duel. Feed it GameStarted and GameUpdate
/// messages; it keeps a local Battle in lockstep and reports desyncs.
/// </summary>
public sealed class DuelReplica
{
    public Battle Battle { get; }
    public int MySide { get; }
    public IReadOnlyList<int> Presets { get; }
    public IReadOnlyList<BattleEvent> OpeningEvents { get; }
    public bool Desynced { get; private set; }

    public DuelReplica(GameDatabase db, GameStarted started)
    {
        var setup = started.Setup;
        MySide = started.YourSide;
        Presets = setup["presets"]!.AsArray().Select(n => n!.GetValue<int>()).ToList();
        Battle = new Battle(db, BattleState.Deserialize(setup["state"]!.ToJsonString()));
        OpeningEvents = Battle.Begin();
        TurnSpeed = setup["turn_speed"] is JsonValue v && v.TryGetValue<int>(out var sp) ? sp : 0;
        if (TurnSpeed > 0) { Timer = new DynamicBattleTimer(TurnSpeed); Timer.Refresh(Battle, Environment.TickCount64); }
    }

    /// <summary>The room's combat turn speed (0 = untimed).</summary>
    public int TurnSpeed { get; }
    /// <summary>
    /// The timed state as this client sees it, for the display only (counted on this machine's clock from the update
    /// that started it); the host alone decides when a time runs out and sends the <see cref="TimeoutCmd"/>.
    /// </summary>
    public DynamicBattleTimer? Timer { get; }

    /// <summary>
    /// Applies an authoritative update to the replica. Returns the server's events
    /// (what the client should animate). Sets <see cref="Desynced"/> on mismatch.
    /// </summary>
    public IReadOnlyList<BattleEvent> Apply(GameUpdate update)
    {
        var cmd = MessageJson.DeserializeCommand(update.Events["command"]!.ToJsonString());
        var local = Battle.Apply(cmd);
        if (!local.Ok || Battle.State.ComputeHash() != update.StateHash) Desynced = true;
        Timer?.Refresh(Battle, Environment.TickCount64);
        return MessageJson.DeserializeEvents(update.Events["events"]!.ToJsonString());
    }

    public bool IsMyTurn => Battle.SideToAct == MySide;
}
