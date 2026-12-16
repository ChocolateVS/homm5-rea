using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using H5.Adventure.Engine;
using H5.Adventure.Data;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Replay;

/// <summary>
/// The whole-game replay stream (docs/REPLAYS.md). The exe restarts ..\Profiles\current.replay at every game start
/// (007e10b0: DeleteFileA, CoCreateGuid, then a writer 007e12a0 whose records 007c6500 appends): a record is a u32 length
/// and its bytes; the first record is the 16-byte GUID, the second the world snapshot (007c69c0 → 007c6790: the
/// object's type id and its serialization), the later ones command lists (007c6830: u32 count, u32 tag, the objects).
/// The framing, the GUID and the record order are the exe's; the payloads are this port's (the exe's object serializer
/// and type ids are its own): the snapshot is the saved-game state (<see cref="AdvState"/>) with the map id, a command
/// record carries one command (count 1, tag = the issuing player) in the network JSON (<see cref="AdvJson"/>) with the
/// state hash after it, which the playback compares (the exe's divergence test is not traced: GAP).
/// </summary>
public sealed class GameReplay
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>The map the game was started from (the session's map query / file id).</summary>
    public string Map { get; set; } = "";
    /// <summary>The state at the recording's start (a new game's or a loaded game's).</summary>
    public string StartState { get; init; } = "";
    public string StartHash { get; init; } = "";
    public List<Entry> Commands { get; } = new();

    /// <summary>A command (with the state hash after it), or, with <see cref="State"/>, a later snapshot: the state
    /// changed outside commands (the computer players' turn planning keeps its own fields in the state).</summary>
    public sealed record Entry(int Player, string Command, string Hash)
    {
        public Entry(int player, string command, string hash, string? state) : this(player, command, hash)
        {
            if (state != null) { Snapshot = SnapshotRecord(hash, state); SnapshotHash = hash; }
        }

        // A snapshot is kept as its file record (the gzip of its JSON), not as the state's string: a game recorded one
        // full serialized state per change outside commands (every computer player's turn), ~150 MB of managed heap a
        // game day that stayed for the whole game (and the browser's wasm heap is capped). Also written to the file as
        // is instead of compressed again at every end of turn.
        internal byte[]? Snapshot { get; init; }
        internal string? SnapshotHash { get; init; }

        /// <summary>The snapshot's serialized state (null for a command), decompressed on each read.</summary>
        public string? State => Snapshot == null ? null : ReadSnapshot(Snapshot).State;

        // By value, as before: the snapshot's state, not its compressed bytes (gzip output may differ for the same text).
        public bool Equals(Entry? other) =>
            other is not null && Player == other.Player && Command == other.Command && Hash == other.Hash
            && (Snapshot == null) == (other.Snapshot == null) && (Snapshot == null || State == other.State);

        public override int GetHashCode() => HashCode.Combine(Player, Command, Hash, Snapshot == null);
    }

    // ---------------------------------------------------------------- file

    public byte[] ToBytes()
    {
        var ms = new MemoryStream();
        WriteRecord(ms, Id.ToByteArray());
        var snap = new JsonObject { ["v"] = 1, ["map"] = Map, ["hash"] = StartHash, ["state"] = StartState };
        WriteRecord(ms, Encoding.UTF8.GetBytes(snap.ToJsonString()));
        foreach (var e in Commands)
            WriteRecord(ms, e.Snapshot == null ? CommandRecord(e) : e.SnapshotHash == e.Hash ? e.Snapshot : SnapshotRecord(e.Hash, e.State!));
        return ms.ToArray();
    }

    static byte[] CommandRecord(Entry e)
    {
        var json = Encoding.UTF8.GetBytes(new JsonObject { ["cmd"] = e.Command, ["hash"] = e.Hash }.ToJsonString());
        var b = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(b, 1);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), e.Player);
        json.CopyTo(b, 8);
        return b;
    }

    // A later snapshot: count 0, tag -1, the state compressed (gzip).
    static byte[] SnapshotRecord(string hash, string state)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[8]);
        using (var z = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            z.Write(Encoding.UTF8.GetBytes(new JsonObject { ["state"] = state, ["hash"] = hash }.ToJsonString()));
        var b = ms.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), -1);
        return b;
    }

    static (string Hash, string State) ReadSnapshot(ArraySegment<byte> rec)
    {
        using var z = new System.IO.Compression.GZipStream(new MemoryStream(rec.Array!, rec.Offset + 8, rec.Count - 8), System.IO.Compression.CompressionMode.Decompress);
        using var sr = new StreamReader(z, Encoding.UTF8);
        var so = JsonNode.Parse(sr.ReadToEnd())!.AsObject();
        return ((string?)so["hash"] ?? "", (string)so["state"]!);
    }

    static void WriteRecord(Stream s, byte[] payload)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(len, (uint)payload.Length);
        s.Write(len);
        s.Write(payload);
    }

    /// <summary>Reads a replay; a file cut short (the game stopped while writing) keeps the whole records before the cut.</summary>
    public static GameReplay FromBytes(byte[] data)
    {
        var records = new List<ArraySegment<byte>>();
        int at = 0;
        while (at + 4 <= data.Length)
        {
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
            if (len < 0 || at + 4 + len > data.Length) break;
            records.Add(new ArraySegment<byte>(data, at + 4, len));
            at += 4 + len;
        }
        if (records.Count < 2 || records[0].Count != 16) throw new InvalidDataException("not a replay file");
        var snap = JsonNode.Parse(Encoding.UTF8.GetString(records[1]))!.AsObject();
        var r = new GameReplay
        {
            Id = new Guid(records[0]),
            Map = (string?)snap["map"] ?? "",
            StartHash = (string?)snap["hash"] ?? "",
            StartState = (string?)snap["state"] ?? throw new InvalidDataException("replay without a snapshot"),
        };
        for (int i = 2; i < records.Count; i++)
        {
            var rec = records[i];
            if (rec.Count < 8) continue;
            int count = BinaryPrimitives.ReadInt32LittleEndian(rec);
            int tag = BinaryPrimitives.ReadInt32LittleEndian(rec.AsSpan(4));
            if (count == 0 && tag == -1)
            {
                var hash = ReadSnapshot(rec).Hash;
                r.Commands.Add(new GameReplay.Entry(-1, "", hash) { Snapshot = rec.ToArray(), SnapshotHash = hash });
                continue;
            }
            if (count != 1) continue;
            var o = JsonNode.Parse(Encoding.UTF8.GetString(rec.Slice(8)))!.AsObject();
            r.Commands.Add(new Entry(tag, (string)o["cmd"]!, (string?)o["hash"] ?? ""));
        }
        return r;
    }
}

/// <summary>
/// Records a game from its start: the snapshot, then every command the engine accepts (the human's, the computer
/// players', the scripts' and the battle results, as they reach <see cref="Engine.Adventure.Apply"/>).
/// </summary>
public sealed class GameReplayRecorder
{
    readonly Engine.Adventure _game;
    public GameReplay Replay { get; }

    GameReplayRecorder(Engine.Adventure game, string map)
    {
        _game = game;
        Replay = new GameReplay { Map = map, StartState = game.S.Serialize(), StartHash = game.S.ComputeHash() };
    }

    /// <summary>Starts a recording of <paramref name="game"/> (007e10b0: a new GUID and the snapshot) and chains it
    /// onto the game's command observer.</summary>
    public static GameReplayRecorder Start(Engine.Adventure game, string map)
    {
        var r = new GameReplayRecorder(game, map);
        var inner = game.Observer;
        game.Observer = (cmd, res) => { r.Record(cmd, res); inner?.Invoke(cmd, res); };
        var before = game.BeforeApply;
        game.BeforeApply = cmd => { r.CheckOutside(); before?.Invoke(cmd); };
        r._last = r.Replay.StartHash;
        return r;
    }

    /// <summary>Raised after each recorded command (the caller may write the file, e.g. at the end of a turn).</summary>
    public event Action<AdvCommand>? Recorded;

    string _last = "";

    /// <summary>The state changed since the last command (outside commands): a snapshot record keeps the change.</summary>
    void CheckOutside()
    {
        var h = _game.S.ComputeHash();
        if (h == _last) return;
        Replay.Commands.Add(new GameReplay.Entry(-1, "", h, _game.S.Serialize()));
        _last = h;
    }

    void Record(AdvCommand cmd, AdvResult res)
    {
        if (!res.Ok) return;
        _last = _game.S.ComputeHash();
        Replay.Commands.Add(new GameReplay.Entry(cmd.Player, AdvJson.Serialize(cmd), _last));
        Recorded?.Invoke(cmd);
    }
}

/// <summary>
/// Plays a replay back on a game made from its snapshot: each command is applied in turn and the state compared with
/// the recorded hash. The exe's playback messages: "game and replay are divergenting at this point" when they differ,
/// " replay is finished" at the end (strings 00e422d8 / 00e4229c).
/// </summary>
public sealed class GameReplayPlayer
{
    public const string DivergedMessage = "game and replay are divergenting at this point";
    public const string FinishedMessage = " replay is finished";

    public enum Status { Playing, Finished, Diverged }

    public GameReplay Replay { get; }
    public Engine.Adventure Game { get; private set; }
    public int Position { get; private set; }
    public Status State { get; private set; }
    /// <summary>The command at which the game left the replay (Diverged), and why.</summary>
    public string? Divergence { get; private set; }

    /// <summary>The command path (the map-script host's sink when one is attached), as the session applies commands.</summary>
    public Func<AdvCommand, AdvResult>? Apply { get; init; }

    public GameReplayPlayer(GameReplay replay, AdventureDb db, AdvMap map)
        : this(replay, new Engine.Adventure(db, map, AdvState.Deserialize(replay.StartState))) { }

    public GameReplayPlayer(GameReplay replay, Engine.Adventure game)
    {
        Replay = replay;
        Game = game;
        if (replay.StartHash.Length > 0 && game.S.ComputeHash() != replay.StartHash)
            Diverge("the snapshot does not restore the recorded state");
    }

    public bool Done => State != Status.Playing;

    /// <summary>Applies the next recorded command; false once finished or diverged.</summary>
    public bool Step()
    {
        if (State != Status.Playing) return false;
        if (Position >= Replay.Commands.Count) { State = Status.Finished; return false; }
        var e = Replay.Commands[Position];
        if (e.State is { } snapshot)
        {
            // A later snapshot: the game continues from the recorded state.
            var next = new Engine.Adventure(Game.Db, Game.Map, AdvState.Deserialize(snapshot));
            Game = next;
            Position++;
            if (Game.S.ComputeHash() != e.Hash) { Diverge($"snapshot {Position} does not restore the recorded state"); return false; }
            if (Position >= Replay.Commands.Count) State = Status.Finished;
            return State == Status.Playing;
        }
        var cmd = AdvJson.DeserializeCommand(e.Command) with { Player = e.Player };
        var r = Apply?.Invoke(cmd) ?? Game.CommandSink?.Invoke(cmd) ?? Game.Apply(cmd);
        Position++;
        if (!r.Ok) { Diverge($"command {Position} rejected: {r.Error}"); return false; }
        if (e.Hash.Length > 0 && Game.S.ComputeHash() != e.Hash) { Diverge($"state differs after command {Position}"); return false; }
        if (Position >= Replay.Commands.Count) State = Status.Finished;
        return State == Status.Playing;
    }

    /// <summary>Plays to the end (or the divergence).</summary>
    public Status Run()
    {
        while (Step()) { }
        if (State == Status.Playing) State = Status.Finished;
        return State;
    }

    void Diverge(string why) { State = Status.Diverged; Divergence = why; }

    /// <summary>The exe's message for the playback's end.</summary>
    public string? Message => State switch { Status.Diverged => DivergedMessage, Status.Finished => FinishedMessage, _ => null };
}
