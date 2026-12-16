using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Combat;
using H5.Net;

namespace H5.AdvNet;

/// <summary>Builders for the commands a client sends in a networked adventure game.</summary>
public static class AdvNetCommands
{
    public static JsonNode Adv(AdvCommand c) => new JsonObject { ["$t"] = "adv", ["cmd"] = JsonNode.Parse(AdvJson.Serialize(c)) };
    public static JsonNode Battle(BattleCommand c) => new JsonObject { ["$t"] = "battle", ["cmd"] = JsonNode.Parse(MessageJson.Serialize(c)) };
    /// <summary>
    /// Asks the host for the whole state again after a desync (no reconnect): the next update for this player carries
    /// the full view, the map against the map as loaded and the running battle's state, marked <c>"resync"</c>.
    /// </summary>
    public static JsonNode Resync() => new JsonObject { ["$t"] = "resync" };
    public static JsonNode Chat(string text) => new JsonObject { ["$t"] = "chat", ["text"] = text };
    /// <summary>CRunScriptCallbackCmd: this player's answer to a script message / question box (see ScriptDialogRouter).</summary>
    public static JsonNode ScriptAnswer(int id, bool yes) => new JsonObject { ["$t"] = "scriptui", ["id"] = id, ["yes"] = yes };
    /// <summary>CApproveSimultaneousConflict: the answer to a simultaneous-turns notice with <c>Approve</c> set.</summary>
    public static JsonNode SimultaneousApprove() => new JsonObject { ["$t"] = "simul", ["action"] = "approve" };
    /// <summary>CSetWalkPathCmd on a ghost: its route to a tile.</summary>
    public static JsonNode GhostPathTo(int ghost, int x, int y, int floor) =>
        new JsonObject { ["$t"] = "ghost", ["action"] = "path", ["ghost"] = ghost, ["x"] = x, ["y"] = y, ["floor"] = floor };
    /// <summary>CSetWalkPathCmd on a ghost: its route to an object or hero (touched on arrival).</summary>
    public static JsonNode GhostPath(int ghost, int target, bool hero) =>
        new JsonObject { ["$t"] = "ghost", ["action"] = "path", ["ghost"] = ghost, [hero ? "hero" : "object"] = target };
    /// <summary>CMoveCmd on a ghost: its stored route is walked.</summary>
    public static JsonNode GhostGo(int ghost) => new JsonObject { ["$t"] = "ghost", ["action"] = "go", ["ghost"] = ghost };
    public static JsonNode GhostMove(int ghost, int x, int y, int floor) =>
        new JsonObject { ["$t"] = "ghost", ["action"] = "move", ["ghost"] = ghost, ["x"] = x, ["y"] = y, ["floor"] = floor };
    public static JsonNode GhostUpgrade(int ghost, string skill) => new JsonObject { ["$t"] = "ghost", ["action"] = "upgrade", ["ghost"] = ghost, ["skill"] = skill };
    /// <summary>A touch (0044ed60): <paramref name="mode"/> "touch" (curse / haunt / possess by the target), "dispel" or "guard".</summary>
    public static JsonNode GhostTouch(int ghost, string mode, int target, bool hero) =>
        new JsonObject { ["$t"] = "ghost", ["action"] = mode, ["ghost"] = ghost, [hero ? "hero" : "object"] = target };
}

/// <summary>Client copy of a battle this player fights; kept in lockstep with the host by state hash.</summary>
public sealed class BattleReplica
{
    public Battle Battle { get; }
    public int MySide { get; }
    /// <summary>The map players owning the two sides (-1: none), when the host sent them (adventure battles).</summary>
    public int[]? Owners { get; private set; }
    public bool Desynced { get; private set; }
    public bool Ended { get; private set; }
    public int? Winner { get; private set; }
    public IReadOnlyList<BattleEvent> Opening { get; }

    public BattleReplica(H5.Core.Data.GameDatabase core, JsonObject start)
    {
        MySide = (int)start["mySide"]!;
        if (start["owners"] is JsonArray { Count: 2 } owners) Owners = new[] { (int)owners[0]!, (int)owners[1]! };
        Battle = new Battle(core, BattleState.Deserialize(start["state"]!.ToJsonString()));
        Opening = Battle.Begin();
    }

    static readonly FieldInfo[] BattleStateFields = typeof(BattleState).GetFields(BindingFlags.Public | BindingFlags.Instance);

    public bool IsMyTurn => !Ended && (Battle.State.Phase == BattlePhase.Tactics ? !Battle.State.TacticsDone[MySide] : Battle.SideToAct == MySide);

    /// <summary>Applies one authoritative battle update; returns the events to animate.</summary>
    public IReadOnlyList<BattleEvent> Apply(JsonObject update)
    {
        if (update["resync"] is JsonObject rs)
        {
            // The host's current battle state replaces this copy's in place (the screen keeps its Battle).
            var fresh = BattleState.Deserialize(rs["state"]!.ToJsonString());
            foreach (var f in BattleStateFields) f.SetValue(Battle.State, f.GetValue(fresh));
            Desynced = Battle.State.ComputeHash() != (string?)rs["hash"];
            return Array.Empty<BattleEvent>();
        }
        if (update["end"] is JsonObject end) { Ended = true; Winner = (int?)end["winner"]; return Array.Empty<BattleEvent>(); }
        var cmd = MessageJson.DeserializeCommand(update["command"]!.ToJsonString());
        var r = Battle.Apply(cmd);
        if (!r.Ok || Battle.State.ComputeHash() != (string?)update["hash"]) Desynced = true;
        return MessageJson.DeserializeEvents(update["events"]!.ToJsonString());
    }
}

public sealed record ChatLine(int FromSide, string Name, string Scope, string Text);

/// <summary>A map-script dialog waiting for this player's answer (kind message_box / question_box / talk_box).</summary>
public sealed record ScriptDialog(int Id, string Kind, string Text, string? Title, string? Icon);

/// <summary>
/// Client side of a networked adventure game. Holds this player's redacted view of the game in a
/// real <see cref="AdvState"/> wrapped in an <see cref="H5.Adventure.Engine.Adventure"/> so the
/// existing adventure screen can render it and query paths, but never simulates: commands go to
/// the host, and every update patches the view (its changed segments, verified by hash; see <see cref="ViewSegments"/>).
/// </summary>
public sealed class AdventureNetReplica
{
    public LoadedMap Map { get; }
    public H5.Adventure.Engine.Adventure Game { get; }
    public AdvState View => Game.S;
    public int MySide { get; }
    public int MyPlayer { get; }
    public AdvNetSettings Settings { get; }
    public IReadOnlyList<(int Side, int MapPlayer, string Name)> Players { get; }
    public bool Desynced { get; private set; }
    /// <summary>Hash of the replicated view (equal to the server's after every update unless <see cref="Desynced"/>).</summary>
    public string ViewHash => _view.Hash;
    /// <summary>Full resyncs received from the host (<see cref="AdvNetCommands.Resync"/>).</summary>
    public int Resyncs { get; private set; }
    /// <summary>Map deltas applied (MapSync); the UI redraws the map objects when it changes.</summary>
    public int MapEdits { get; private set; }
    public BattleReplica? Battle { get; private set; }
    public JsonObject? Ghosts { get; private set; }
    /// <summary>The local player's ghost fog layer per floor (player +0xc8), kept between the views that do not resend it.</summary>
    public List<bool[]>? GhostFog { get; private set; }
    public JsonObject? Turn { get; private set; }

    /// <summary>Events to animate, in order (adventure events and battle events interleaved by arrival).</summary>
    public readonly Queue<AdvEvent> Events = new();
    public readonly Queue<(BattleReplica Battle, IReadOnlyList<BattleEvent> Events)> BattleEvents = new();
    public readonly Queue<ChatLine> Chat = new();
    /// <summary>The script dialogs this player still has to answer, oldest first (each update carries the whole list).</summary>
    public IReadOnlyList<ScriptDialog> ScriptDialogs { get; private set; } = Array.Empty<ScriptDialog>();
    /// <summary>
    /// CEventSimultaneousConflict notices (005a5d90 case 0x21): with <c>Approve</c> the client answers
    /// <see cref="AdvNetCommands.SimultaneousApprove"/>; with <c>Message</c> it shows "Simultaneous turns finished".
    /// </summary>
    public readonly Queue<(bool Approve, bool Message)> SimultaneousNotices = new();
    /// <summary>Raised when a battle this player fights begins (the client opens the combat screen).</summary>
    public event Action<BattleReplica>? BattleStarted;
    public event Action<BattleReplica>? BattleEnded;

    readonly ViewReceiver _view = new();
    /// <summary>The map as loaded, before the game changed it (a map resync starts again from it).</summary>
    readonly MapBaseline _loadedMap;

    public AdventureNetReplica(AdvMapSource maps, GameStarted started)
    {
        var s = started.Setup.AsObject();
        MySide = started.YourSide;
        MyPlayer = (int)s["mapPlayer"]!;
        Settings = AdvNetSettings.From(s["settings"]?.AsObject());
        var mapInfo = s["map"]!.AsObject();
        byte[]? userMap = mapInfo["userMap"] is JsonValue b ? Convert.FromBase64String((string)b!) : null;
        Map = maps.Load(Settings, userMap);
        if (MapHash.Of(Map.Map) != (string?)mapInfo["hash"])
            throw new InvalidDataException("This map differs from the host's copy (different version or random map generator output).");
        _loadedMap = new MapBaseline(Map.Map);
        Players = s["players"]!.AsArray().Select(p => ((int)p!["side"]!, (int)p["mapPlayer"]!, (string)p["name"]!)).ToList();

        _view.Apply(s["view"]!.AsObject());
        if (_view.Hash != (string?)s["hash"]) Desynced = true;
        Game = new H5.Adventure.Engine.Adventure(Map.Db, Map.Map, JsonSerializer.Deserialize<AdvState>(_view.Document(), AdvState.Json)!);
        Absorb(s);
    }

    /// <summary>Flags this copy as desynced (tests and tools that corrupt it on purpose); <see cref="AdvNetCommands.Resync"/> repairs it.</summary>
    public void MarkDesynced() => Desynced = true;

    /// <summary>Applies an authoritative update from the host.</summary>
    public void Apply(GameUpdate update)
    {
        var p = update.Events.AsObject();
        // The host's answer to AdvNetCommands.Resync: the whole view, the whole map and the running battle's state follow.
        if ((bool?)p["resync"] == true) { Desynced = false; Resyncs++; }
        HashSet<string>? fields;
        try { fields = _view.Apply(p["view"]!.AsObject()); }
        catch (Exception) { Desynced = true; return; }
        if (_view.Hash != update.StateHash) Desynced = true;
        // Only the top-level fields the patch touched are deserialised again; the others are unchanged.
        if (fields == null || fields.Any(f => !StateFieldByName.ContainsKey(f)))
            CopyInto(View, JsonSerializer.Deserialize<AdvState>(_view.Document(), AdvState.Json)!, StateFields);
        else if (fields.Count > 0)
            CopyInto(View, JsonSerializer.Deserialize<AdvState>(_view.Fields(fields), AdvState.Json)!, fields.Select(f => StateFieldByName[f]));
        Absorb(p);
    }

    void Absorb(JsonObject p)
    {
        // The host's map changes (script edits, random objects, spawns): applied before the events that show them.
        if (p["mapEdits"] is JsonObject mapEdits)
        {
            try { MapSync.Apply(Game, mapEdits, _loadedMap); MapEdits++; }
            catch (Exception) { Desynced = true; }
        }
        if (p["events"] is JsonArray evs)
            foreach (var e in AdvJson.DeserializeEvents(evs.ToJsonString())) Events.Enqueue(e);
        if (p["battle"] is JsonArray bs)
            foreach (var n in bs)
            {
                var o = n!.AsObject();
                if (o["resync"] is JsonObject rs && Battle == null)
                {
                    // Resynced in a battle this copy never saw start: it begins from the host's current state.
                    Battle = new BattleReplica(Map.Db.Core, rs);
                    BattleEvents.Enqueue((Battle, Battle.Opening));
                    BattleStarted?.Invoke(Battle);
                }
                else if (o["start"] is JsonObject start)
                {
                    Battle = new BattleReplica(Map.Db.Core, start);
                    BattleEvents.Enqueue((Battle, Battle.Opening));
                    BattleStarted?.Invoke(Battle);
                }
                else if (Battle != null && DeferBattleUpdates)
                {
                    if (o.ContainsKey("resync")) _battleResyncQueued++;
                    _pendingBattle.Enqueue((Battle, o));
                }
                else if (Battle != null)
                {
                    var evts = Battle.Apply(o);
                    if (Battle.Desynced) Desynced = true;
                    BattleEvents.Enqueue((Battle, evts));
                    if (Battle.Ended) { var ended = Battle; Battle = null; BattleEnded?.Invoke(ended); }
                }
            }
        if (p["chat"] is JsonArray chat)
            foreach (var c in chat)
                Chat.Enqueue(new ChatLine((int)c!["from"]!, (string)c["name"]!, (string)c["scope"]!, (string)c["text"]!));
        if (p["ghosts"] is JsonObject g)
        {
            Ghosts = g;
            if (g["fog"] is JsonArray fog) GhostFog = fog.OfType<JsonObject>().Select(GhostMode.UnpackFog).ToList();
        }
        ScriptDialogs = p["scriptUi"] is JsonArray sd
            ? sd.OfType<JsonObject>().Select(d => new ScriptDialog((int)d["id"]!, (string?)d["kind"] ?? "", (string?)d["text"] ?? "", (string?)d["title"], (string?)d["icon"])).ToList()
            : Array.Empty<ScriptDialog>();
        if (p["simul"] is JsonArray sn)
            foreach (var x in sn) SimultaneousNotices.Enqueue(((bool?)x?["approve"] == true, (bool?)x?["message"] == true));
        if (p["turn"] is JsonObject t) Turn = t;
    }

    /// <summary>
    /// When set (the interactive client), battle updates are queued raw and applied only when
    /// the combat screen takes them with <see cref="TakeBattleUpdate"/>, so the battle state never
    /// runs ahead of what has been animated (like duel replicas). Headless users leave it off and
    /// get updates applied on arrival.
    /// </summary>
    public bool DeferBattleUpdates { get; set; }
    readonly Queue<(BattleReplica Battle, JsonObject Update)> _pendingBattle = new();
    public int PendingBattleUpdates => _pendingBattle.Count;
    int _battleResyncQueued;

    /// <summary>Applies the next queued battle update (deferred mode); returns its events to animate.</summary>
    public bool TakeBattleUpdate(out BattleReplica battle, out IReadOnlyList<BattleEvent> events)
    {
        if (_pendingBattle.Count == 0) { battle = null!; events = Array.Empty<BattleEvent>(); return false; }
        var (b, o) = _pendingBattle.Dequeue();
        battle = b;
        events = b.Apply(o);
        if (o.ContainsKey("resync")) _battleResyncQueued--;
        // Older updates still queued ahead of a resync do not count again: the resync puts the battle right.
        if (b.Desynced && _battleResyncQueued == 0) Desynced = true;
        if (b.Ended)
        {
            if (ReferenceEquals(Battle, b)) Battle = null;
            BattleEnded?.Invoke(b);
        }
        return true;
    }

    /// <summary>Simultaneous turns: this player ended its turn and waits for the other humans (T_WAIT_FOR_PLAYERS).</summary>
    public bool WaitingForPlayers => Turn?["simul"]?["waiting"] is JsonArray w && w.Any(x => (int?)x == MyPlayer);

    public bool IsMyTurn => !View.Finished && View.CurrentPlayer >= 0 && View.Players[View.CurrentPlayer].Index == MyPlayer && Battle == null && Turn?["battle"]?.GetValue<bool>() != true;

    static readonly FieldInfo[] StateFields = typeof(AdvState).GetFields(BindingFlags.Public | BindingFlags.Instance);
    static readonly Dictionary<string, FieldInfo> StateFieldByName = StateFields.ToDictionary(f => f.Name);

    /// <summary>Replaces the view in place so references held by the UI stay valid.</summary>
    static void CopyInto(AdvState target, AdvState source, IEnumerable<FieldInfo> fields)
    {
        foreach (var f in fields) f.SetValue(target, f.GetValue(source));
    }
}
