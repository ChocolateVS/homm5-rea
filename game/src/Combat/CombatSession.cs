using System.Text.Json.Nodes;
using Godot;
using H5.Combat;
using H5.Core.Data;
using H5.Duel;
using H5.Net;

namespace H5Reborn.Combat;

/// <summary>
/// Source of truth for a combat screen. The screen only reads <see cref="Battle"/>
/// between event batches: a batch is dequeued, its events are animated, and only
/// then is the next one taken, so the local state always matches what is on screen
/// once playback is idle.
/// </summary>
public abstract class CombatSession
{
    public abstract Battle Battle { get; }
    /// <summary>Sides this client issues commands for (human input or local autoplay).</summary>
    public abstract IReadOnlyCollection<int> LocalSides { get; }
    /// <summary>The side the camera/HUD belongs to (left-hand perspective is always side 0 in duels).</summary>
    public virtual int ViewSide => LocalSides.Count > 0 ? LocalSides.First() : 0;
    /// <summary>
    /// The local sides in the order they place their armies. With both sides on this machine (a hot-seat world) the
    /// placing side is side 1 while it places, then side 0 — 00af1290, which picks the timed tactics state and the
    /// tactics fade message (vf 0x150) of a hot-seat combat; one local side: that side.
    /// </summary>
    public IEnumerable<int> TacticsSides => LocalSides.Count > 1 ? LocalSides.OrderByDescending(x => x) : LocalSides;
    public abstract IReadOnlyList<int> Presets { get; }
    public abstract ulong Seed { get; }
    /// <summary>True while a submitted command awaits the authority's answer.</summary>
    public abstract bool Busy { get; }
    public virtual bool Desynced => false;
    /// <summary>The warning shown while <see cref="Desynced"/> (no text in the exe: its CRC check only logs "Multiplayer get out of sync", 007c9410).</summary>
    public virtual string DesyncText => "Desync detected: this client's battle state differs from the server's.";
    public bool Ended => EndResult != null;
    public (int? Winner, string Reason)? EndResult { get; protected set; }
    public string? LastRejection { get; protected set; }
    public bool IsNetworked { get; protected init; }

    /// <summary>Events produced before the first command (battle start, first turn).</summary>
    public IReadOnlyList<BattleEvent> Opening { get; protected set; } = Array.Empty<BattleEvent>();

    public abstract void Submit(BattleCommand cmd);

    /// <summary>Takes the next batch of authoritative events (applying it to the local replica if needed).</summary>
    public abstract bool TryDequeue(out IReadOnlyList<BattleEvent> events);

    /// <summary>Called by the screen when playback is idle; lets local AI sides act.</summary>
    public virtual void Tick() { }

    /// <summary>
    /// The dynamic battle's time (<see cref="DynamicBattleTimer"/>: combat record +0x184, +0x20 left / +0x24 full), read
    /// by the combat screen's time displays (vf 0x14c / 0x148); null when the battle is untimed. A network session's is
    /// the replica's display copy (refreshed with every update on this machine's clock), a hot-seat duel's the one
    /// that runs it.
    /// </summary>
    public virtual DynamicBattleTimer? Timer => null;

    /// <summary>The clock <see cref="Timer"/> counts on (milliseconds).</summary>
    public static long NowMs => System.Environment.TickCount64;

    public virtual void Leave() { }

    public bool CanAct(int side) =>
        !Busy && !Ended && LocalSides.Contains(side) && Battle.State.Phase == BattlePhase.Combat && Battle.SideToAct == side;

    /// <summary>Duel mode: the retreat button is refused with "Can't retreat. (Duel Mode)" (exe 0053feb0 code 4).</summary>
    public virtual bool IsDuelMode => false;

    /// <summary>
    /// Ransom ("safe passage") for a side's remaining troops, or null when surrender is not
    /// possible (no enemy hero to pay). The adventure host supplies it; duels have none.
    /// </summary>
    public virtual int? SurrenderCost(int side) =>
        Battle.RetreatRefusal(side, surrender: true) == 0 ? (int)Math.Min(int.MaxValue, Battle.SurrenderCost(side)) : null;

    /// <summary>The side's gold for the ransom check (box 00570cf0: the army's player's resources, gold = entry 6); 0 without a player.</summary>
    public virtual long Gold(int side) => 0;

    /// <summary>
    /// The side's player colour (PCOLOR_*), "PCOLOR_NEUTRAL" for a side without a player, for the turn bar's icon
    /// backgrounds (H5_Game.exe 005638e0: the unit's army's player, army vf 4 → vf 0x30, 0 without one); null = not known
    /// here (duels: the first side red, the second blue as before).
    /// </summary>
    public virtual string? PlayerColour(int side) => null;

    /// <summary>
    /// Hero vf 0x16c = 00b4c600 past its Elemental Vision test: the side's hero has no player, or that player's town
    /// record (+0x1c, recount 004fcc70) is at least 1 — a town with ability 0x1a / 0x1b (table 00f7c998: Dungeon,
    /// building 17 = TB_SPECIAL_1, level 1 / 2, the Altar of Elements) — so the hero sees his own stacks' elements too.
    /// A duel's players (00826e70) own no town.
    /// </summary>
    public virtual bool SeesOwnElements(int side) => false;

    /// <summary>
    /// Experience the winning hero gains, for the results screen (-1 when the winner has no hero). Default:
    /// the slain enemy creatures' Exp (fan manual p.298) plus 500 for defeating (not chasing off) the enemy
    /// hero; the adventure host overrides it with its own coefficients (neutral difficulty, moon weeks).
    /// </summary>
    public virtual long WinnerExperience(int winner) => DefaultWinnerExperience(Battle.State, winner);

    public static long DefaultWinnerExperience(BattleState s, int winner)
    {
        if (!s.Heroes[winner].Present) return -1;
        long exp = 0;
        foreach (var u in s.Units)
            if (u.Side != winner && u.Kind == UnitKind.Creature && !u.Summoned
                && Game.Instance.Db.Creatures.TryGetValue(u.CreatureId, out var cd))
                exp += (long)Math.Max(0, u.InitialCount - Math.Max(0, u.Count)) * cd.Exp;
        var loser = s.Heroes[1 - winner];
        if (loser.Present && !loser.Fled) exp += 500;
        return exp;
    }
}

/// <summary>A duel played entirely on this machine: some sides human, others the built-in AI.</summary>
public sealed class LocalCombatSession : CombatSession
{
    readonly Battle _battle;
    readonly int[] _humanSides;
    readonly HashSet<int> _aiSides;
    readonly Queue<IReadOnlyList<BattleEvent>> _pending = new();
    // A duel's computer side plays at engine difficulty 2 (CDuelCombatCmd 00a77b10 → combat vf 0x2c at 0x00a77d1a), script Hard.
    readonly IBattleAI _ai = H5.Combat.AI.BattleAiRegistry.Create("original", H5.Combat.AI.AiDifficulty.Hard);
    readonly int[] _presets;
    readonly ulong _seed;

    /// <param name="arena">The duel arena's scene name (the hot-seat arena selector), or null for the engine's pick.</param>
    public LocalCombatSession(GameDatabase db, int presetA, int presetB, ulong seed, IEnumerable<int> humanSides, string? arena = null)
        : this(db, DuelState(db, presetA, presetB, seed, arena), presetA, presetB, seed, humanSides) { }

    /// <summary>The duel heroes are made by the map-hero creation (H5_Game.exe 009aacb0, <c>Adventure.DuelHeroes</c>).</summary>
    static BattleState DuelState(GameDatabase db, int presetA, int presetB, ulong seed, string? arena)
    {
        var (a, b) = H5.Adventure.Engine.Adventure.DuelHeroes(H5Reborn.Adventure.AdventureSession.SharedDb, presetA, presetB, seed);
        return BattleSetup.CreateDuel(db, a, b, seed, arena: arena != null && db.Arenas.ContainsKey(arena) ? arena : null);
    }

    /// <summary>
    /// A hot-seat triple duel: pair i = preset a[i] against b[i] (CDuelCombatCmd 00a77b10 pairs the two hero lists in
    /// order), each pair's heroes made like the duel's (<c>Adventure.DuelHeroes</c>, seed + i: UNVERIFIED, the exe rolls the
    /// pairs' random hero set-up 00a77610 in one stream).
    /// </summary>
    public static LocalCombatSession Triple(GameDatabase db, int[] a, int[] b, ulong seed, IEnumerable<int> humanSides, string? arena = null)
    {
        var ha = new List<HeroInstance>();
        var hb = new List<HeroInstance>();
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var (x, y) = H5.Adventure.Engine.Adventure.DuelHeroes(H5Reborn.Adventure.AdventureSession.SharedDb, a[i], b[i], seed + (ulong)i);
            ha.Add(x);
            hb.Add(y);
        }
        var state = TripleDuelSetup.Create(db, ha, hb, seed, arena != null && db.Arenas.ContainsKey(arena) ? arena : null);
        return new LocalCombatSession(db, state, a[0], b[0], seed, humanSides);
    }

    /// <summary>A local battle on a prepared state (e.g. a siege built with BattleSetup.Create(..., siege:)).</summary>
    public LocalCombatSession(GameDatabase db, BattleState state, int presetA, int presetB, ulong seed, IEnumerable<int> humanSides)
    {
        _presets = new[] { presetA, presetB };
        _seed = seed;
        _battle = new Battle(db, state);
        _humanSides = humanSides.ToArray();
        _aiSides = new HashSet<int>(new[] { 0, 1 }.Except(_humanSides));
        _battle.State.AiControlled = new[] { _aiSides.Contains(0), _aiSides.Contains(1) };
        Opening = _battle.Begin();
    }

    DynamicBattleTimer? _timer;

    /// <summary>
    /// A hot-seat duel at combat turn speed <paramref name="speed"/> (the duel screens' block, settings [5]): the session
    /// runs the dynamic battle itself (00af4ad0 on the hot-seat world: <see cref="DynamicBattle.Key"/>'s hot-seat tactics
    /// state) and applies the expiry as a <see cref="TimeoutCmd"/>. 0 = untimed.
    /// </summary>
    public LocalCombatSession Timed(int speed)
    {
        _timer = speed > 0 ? new DynamicBattleTimer(speed, hotseat: true) : null;
        _timer?.Refresh(_battle, NowMs);
        return this;
    }

    public override DynamicBattleTimer? Timer => _timer;

    public override Battle Battle => _battle;
    public override IReadOnlyCollection<int> LocalSides => _humanSides;
    public override int ViewSide => _humanSides.Length > 0 ? _humanSides[0] : 0;
    public override IReadOnlyList<int> Presets => _presets;
    public override ulong Seed => _seed;
    public override bool Busy => false;
    public override bool IsDuelMode => true;

    public override void Submit(BattleCommand cmd)
    {
        var r = _battle.Apply(cmd);
        if (!r.Ok) { LastRejection = r.Error; GD.Print($"[H5] command rejected: {r.Error}"); return; }
        LastRejection = null;
        // `--combat-trace-hash`: the state hash after every command (diff two builds' logs to find a desync's first command).
        if (CombatLauncher.TraceHash) GD.Print($"[H5] combat step {++_steps} {_battle.State.ComputeHash()} {MessageJson.Serialize(cmd)}");
        _pending.Enqueue(r.Events);
        _timer?.Refresh(_battle, NowMs);
        CheckEnd();
    }

    void CheckEnd()
    {
        if (_battle.State.Phase == BattlePhase.Finished && EndResult == null)
            EndResult = (_battle.State.Winner, _battle.State.EndReason);
    }

    public override bool TryDequeue(out IReadOnlyList<BattleEvent> events)
    {
        if (_pending.Count == 0) { events = Array.Empty<BattleEvent>(); return false; }
        events = _pending.Dequeue();
        return true;
    }

    public override void Tick()
    {
        if (Ended || _pending.Count > 0) return;
        // 00af4ad0: the timed state's expiry once its time is used up (applied between playbacks, as a command would be).
        if (_timer?.Tick(_battle, NowMs) is { } timeout) { Submit(timeout); return; }
        var s = _battle.State;
        if (s.Phase == BattlePhase.Tactics)
        {
            foreach (var side in _aiSides)
                if (!s.TacticsDone[side]) Submit(new EndTacticsCmd { Side = side });
            return;
        }
        if (_battle.SideToAct is int toAct && _aiSides.Contains(toAct))
        {
            // The AI thinks on a copy off the render thread, or in steps in the browser (AiThinking); its command
            // is submitted only for the position it was decided on.
            if (AiThinking.Poll(ref _decision, _battle, toAct, _ai, "combat AI") is { } cmd) Submit(cmd);
        }
    }

    PendingDecision? _decision;
    int _steps;
}

/// <summary>
/// A networked duel: the lobby server is authoritative, this client keeps a
/// <see cref="DuelReplica"/> in lockstep. Updates are buffered as they arrive and
/// applied to the replica only when the screen takes them for playback.
/// </summary>
public sealed class NetCombatSession : CombatSession
{
    readonly DuelReplica _replica;
    readonly Queue<GameUpdate> _updates = new();
    readonly Func<JsonNode, int> _send;
    readonly Func<int> _pendingCommands;
    GameEnded? _endedMessage;

    public NetCombatSession(GameDatabase db, GameStarted started, Func<JsonNode, int> send, Func<int> pendingCommands)
    {
        _replica = new DuelReplica(db, started);
        _send = send;
        _pendingCommands = pendingCommands;
        Opening = _replica.OpeningEvents;
        IsNetworked = true;
        Seed = ulong.TryParse(started.Setup["state"]?["Rng"]?["S0"]?.ToString(), out var s0) ? s0 : 0;
    }

    public override Battle Battle => _replica.Battle;
    public override IReadOnlyCollection<int> LocalSides => new[] { _replica.MySide };
    public override IReadOnlyList<int> Presets => _replica.Presets;
    public override ulong Seed { get; }
    public override bool Busy => _pendingCommands() > 0 || _updates.Count > 0;
    public override bool Desynced => _replica.Desynced;
    public override bool IsDuelMode => true;
    public override DynamicBattleTimer? Timer => _replica.Timer;

    /// <summary>Feed every lobby message here (in arrival order).</summary>
    public void OnMessage(Message m)
    {
        switch (m)
        {
            case GameUpdate u: _updates.Enqueue(u); break;
            case CommandRejected r: LastRejection = r.Reason; GD.Print($"[H5] command rejected: {r.Reason}"); break;
            case GameEnded e: _endedMessage = e; break;
        }
    }

    public override void Submit(BattleCommand cmd)
    {
        if (Busy || Ended) return;
        LastRejection = null;
        _send(JsonNode.Parse(MessageJson.Serialize(cmd))!);
    }

    public override bool TryDequeue(out IReadOnlyList<BattleEvent> events)
    {
        if (_updates.Count == 0)
        {
            events = Array.Empty<BattleEvent>();
            // The end is reported only after every update before it has been shown.
            if (_endedMessage != null && EndResult == null) EndResult = (_endedMessage.WinnerSide, _endedMessage.Reason);
            return false;
        }
        events = _replica.Apply(_updates.Dequeue());
        return true;
    }
}
