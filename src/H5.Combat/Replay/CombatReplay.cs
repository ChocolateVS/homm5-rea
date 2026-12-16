using System.IO.Compression;
using System.Text;
using System.Text.Json;
using H5.Core.Data;

namespace H5.Combat;

/// <summary>Watches a live battle's commands (<see cref="Battle.Recorder"/>).</summary>
public interface IBattleRecorder
{
    /// <summary>Before a command is applied (the state is the one the command meets).</summary>
    void BeforeApply(Battle battle);
    /// <summary>After a command was accepted; <paramref name="scriptCast"/>: a combat script's cast (<see cref="Battle.ApplyScriptCast"/>).</summary>
    void Applied(Battle battle, BattleCommand cmd, bool scriptCast);
}

/// <summary>
/// A combat replay (the exe's CReplayBattleSaver / CReplayBattleContainer, docs/REPLAYS.md). The exe logs what the
/// combat screen shows; this port's battle is deterministic and command-based, so a replay is the battle's state when
/// the combat screen opened, the opening events, and every accepted command in turn, each with the state hash after
/// it. A state change made outside a command (combat scripts) is kept as a whole-state step, so the playback shows the
/// same positions. Playing the commands on the combat screen reproduces the events, and so the visible battle.
/// </summary>
public sealed class CombatReplay
{
    public const int FormatVersion = 1;
    static readonly byte[] Magic = "H5CR"u8.ToArray();

    public int Version { get; set; } = FormatVersion;
    /// <summary>The list name, <c>replay_shortname_format</c> "&lt;player1&gt; vs &lt;player2&gt;".</summary>
    public string Name { get; set; } = "";
    /// <summary>The Save Combat dialog's "Combat description" (container vf 0x20, 00c59510).</summary>
    public string Description { get; set; } = "";
    public string[] Players { get; set; } = { "", "" };
    /// <summary>The side the recording player watched from.</summary>
    public int ViewSide { get; set; }
    public int[] Presets { get; set; } = { 0, 0 };
    public ulong Seed { get; set; }
    public bool DuelMode { get; set; }
    /// <summary>Unix seconds when it was saved.</summary>
    public long Saved { get; set; }
    /// <summary>BattleState JSON when the combat screen opened (after <see cref="Battle.Begin"/>).</summary>
    public string Start { get; set; } = "";
    public string StartHash { get; set; } = "";
    /// <summary>The opening events (MessageJson).</summary>
    public string Opening { get; set; } = "[]";
    public List<Step> Steps { get; set; } = new();

    public sealed class Step
    {
        /// <summary>The command (MessageJson), or null for a whole-state step.</summary>
        public string? Cmd { get; set; }
        public bool Script { get; set; }
        /// <summary>A whole-state step: the BattleState JSON.</summary>
        public string? State { get; set; }
        /// <summary>The state hash after the step.</summary>
        public string Hash { get; set; } = "";
    }

    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        ms.Write(Magic);
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            JsonSerializer.Serialize(gz, this, Json);
        return ms.ToArray();
    }

    public static CombatReplay FromBytes(byte[] data)
    {
        if (data.Length < 4 || !data.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("not a combat replay");
        using var gz = new GZipStream(new MemoryStream(data, 4, data.Length - 4), CompressionMode.Decompress);
        var r = JsonSerializer.Deserialize<CombatReplay>(gz, Json) ?? throw new InvalidDataException("empty combat replay");
        if (r.Version > FormatVersion) throw new InvalidDataException($"combat replay version {r.Version} is newer than {FormatVersion}");
        return r;
    }

    /// <summary><c>replay_filename_format</c>: replay_&lt;id&gt;.sav, the first free id (007e9370) from 1.</summary>
    public static string FileName(int id) => $"replay_{id}.sav";

    public static int? IdOf(string fileName)
    {
        var n = Path.GetFileNameWithoutExtension(fileName);
        return n.StartsWith("replay_", StringComparison.OrdinalIgnoreCase) && int.TryParse(n.AsSpan(7), out int id) ? id : null;
    }

    public static int FirstFreeId(IEnumerable<string> existing)
    {
        var used = existing.Select(IdOf).Where(i => i != null).Select(i => i!.Value).ToHashSet();
        int id = 1;
        while (used.Contains(id)) id++;
        return id;
    }
}

/// <summary>Records a live battle into a <see cref="CombatReplay"/> (set as the battle's <see cref="Battle.Recorder"/>).</summary>
public sealed class CombatReplayRecorder : IBattleRecorder
{
    public CombatReplay Replay { get; }
    string _hash;

    public CombatReplayRecorder(Battle battle, IEnumerable<BattleEvent> opening)
    {
        Replay = new CombatReplay
        {
            Start = battle.State.Serialize(),
            Opening = MessageJson.Serialize(opening),
            Presets = Array.Empty<int>(),
        };
        _hash = Replay.StartHash = battle.State.ComputeHash();
        battle.Recorder = this;
    }

    public void BeforeApply(Battle battle) => Sync(battle);

    /// <summary>Keeps a state change made since the last command (scripts) as a whole-state step.</summary>
    public void Sync(Battle battle)
    {
        var h = battle.State.ComputeHash();
        if (h == _hash) return;
        Replay.Steps.Add(new CombatReplay.Step { State = battle.State.Serialize(), Hash = h });
        _hash = h;
    }

    public void Applied(Battle battle, BattleCommand cmd, bool scriptCast)
    {
        _hash = battle.State.ComputeHash();
        Replay.Steps.Add(new CombatReplay.Step { Cmd = MessageJson.Serialize(cmd), Script = scriptCast, Hash = _hash });
    }

    /// <summary>The replay as it stands (the last state change included), for saving.</summary>
    public CombatReplay Snapshot(Battle battle)
    {
        Sync(battle);
        return Replay;
    }
}

/// <summary>
/// Plays a <see cref="CombatReplay"/>: a battle rebuilt from the recorded start that steps through the recorded
/// commands. <see cref="Seek"/> rebuilds it at any step (rewind).
/// </summary>
public sealed class CombatReplayPlayer
{
    readonly GameDatabase _db;
    public CombatReplay Replay { get; }
    public Battle Battle { get; private set; }
    /// <summary>Steps applied so far.</summary>
    public int Position { get; private set; }
    public int Count => Replay.Steps.Count;
    public bool AtEnd => Position >= Count;
    /// <summary>Set when a step's state hash differs from the recorded one (the playback stops there).</summary>
    public string? Divergence { get; private set; }

    public CombatReplayPlayer(GameDatabase db, CombatReplay replay)
    {
        _db = db;
        Replay = replay;
        Battle = Fresh();
    }

    Battle Fresh() => new(_db, BattleState.Deserialize(Replay.Start));

    public IReadOnlyList<BattleEvent> OpeningEvents() => MessageJson.DeserializeEvents(Replay.Opening);

    /// <summary>Applies the next step. <c>Replaced</c>: a whole-state step (the battle object is a new one).</summary>
    public (IReadOnlyList<BattleEvent> Events, bool Replaced)? Next()
    {
        if (AtEnd || Divergence != null) return null;
        var step = Replay.Steps[Position];
        IReadOnlyList<BattleEvent> events = Array.Empty<BattleEvent>();
        bool replaced = false;
        if (step.Cmd == null)
        {
            Battle = new Battle(_db, BattleState.Deserialize(step.State!));
            replaced = true;
        }
        else
        {
            var cmd = MessageJson.DeserializeCommand(step.Cmd);
            var r = step.Script && cmd is CastSpellCmd cast ? Battle.ApplyScriptCast(cast) : Battle.Apply(cmd);
            if (!r.Ok) { Divergence = $"step {Position}: {r.Error}"; return null; }
            events = r.Events;
        }
        Position++;
        var h = Battle.State.ComputeHash();
        if (h != step.Hash) Divergence = $"step {Position - 1}: state {h} != recorded {step.Hash}";
        return (events, replaced);
    }

    /// <summary>Rebuilds the battle after <paramref name="position"/> steps (0 = the start).</summary>
    public void Seek(int position)
    {
        position = Math.Clamp(position, 0, Count);
        // From the last whole-state step at or before the target, else from the start.
        int from = 0;
        for (int i = position - 1; i >= 0; i--)
            if (Replay.Steps[i].Cmd == null) { from = i; break; }
        Divergence = null;
        if (from > 0 || (position > 0 && Replay.Steps[0].Cmd == null))
        {
            Battle = new Battle(_db, BattleState.Deserialize(Replay.Steps[from].State!));
            Position = from + 1;
        }
        else
        {
            Battle = Fresh();
            Position = 0;
        }
        while (Position < position && Next() != null) { }
    }
}
