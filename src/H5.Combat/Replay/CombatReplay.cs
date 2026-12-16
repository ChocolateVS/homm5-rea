using System.IO.Compression;
using System.Text.Json;
using H5.Core.Data;

namespace H5.Combat;

/// <summary>
/// A combat replay (the exe's CReplayBattleSaver / CReplayBattleContainer, docs/REPLAYS.md). The exe logs what the
/// combat screen shows on a millisecond clock and plays the log back without the combat rules, so a replay never
/// depends on the build that plays it. Here likewise: the battle's state when the combat screen opened, the opening
/// events, then one step per batch of events the screen played (an action), each with the events, the state the screen
/// showed with them, and the action's times on the replay clock (BeginAction 00c57420 / EndAction 00c56fc0). The
/// playback shows the recorded events and states; no command is applied.
/// </summary>
public sealed class CombatReplay
{
    /// <summary>2: the event stream (this format). 1 (bee62b06, commands re-run on the rules) is not played: the list
    /// still shows such files, opening one gives the stock unreadable-save message.</summary>
    public const int FormatVersion = 2;
    static readonly byte[] Magic = "H5CR"u8.ToArray();
    /// <summary>The first mark (Start 00c575d0 pushes 10000; the saver's clock fields +0xd4 / +0xd8 start at 10000, 00c59390).</summary>
    public const uint StartMark = 10000;

    public int Version { get; set; } = FormatVersion;
    /// <summary>The name it was saved under (the file's name, 00822990).</summary>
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
    /// <summary>The arena scene (BattleState.Arena).</summary>
    public string Arena { get; set; } = "";
    /// <summary>The arena's name (saver +0x74: the DuelArenasTable entry of the scene; empty for others), the info panel's arena type.</summary>
    public string ArenaName { get; set; } = "";
    /// <summary>Steps (actions) in the file, kept in the header for the list.</summary>
    public int StepCount { get; set; }

    // ---- body (not read by the list)
    /// <summary>BattleState JSON when the combat screen opened.</summary>
    public string Start { get; set; } = "";
    /// <summary>The opening events (MessageJson).</summary>
    public string Opening { get; set; } = "[]";
    public List<Step> Steps { get; set; } = new();

    /// <summary>One action: what the screen showed, and when on the replay clock.</summary>
    public sealed class Step
    {
        /// <summary>The events the screen played (MessageJson).</summary>
        public string Events { get; set; } = "[]";
        /// <summary>The BattleState JSON the screen showed with them, or null when it is the previous step's.</summary>
        public string? State { get; set; }
        /// <summary>The state hash (of <see cref="State"/> or the previous one).</summary>
        public string Hash { get; set; } = "";
        /// <summary>The action mark (replay ms, BeginAction 00c57420): where the step starts and where a step press goes.</summary>
        public uint Mark { get; set; }
        /// <summary>The action's end (replay ms, EndAction 00c56fc0 → +0xe4).</summary>
        public uint End { get; set; }
    }

    sealed class Body
    {
        public string Start { get; set; } = "";
        public string Opening { get; set; } = "[]";
        public List<Step> Steps { get; set; } = new();
    }

    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    static readonly string[] BodyFields = { nameof(Start), nameof(Opening), nameof(Steps) };
    static readonly JsonSerializerOptions HeaderJson = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                ti =>
                {
                    if (ti.Type != typeof(CombatReplay)) return;
                    foreach (var p in ti.Properties.Where(p => BodyFields.Contains(p.Name)).ToList()) ti.Properties.Remove(p);
                },
            },
        },
    };

    /// <summary>File: "H5CR", i32 version, i32 header length, the header (gzip JSON: names, description, arena, ...),
    /// then the body (gzip JSON: start state, opening, steps). The list reads only the header.</summary>
    public byte[] ToBytes()
    {
        StepCount = Steps.Count;
        Version = FormatVersion;
        var header = Gzip(JsonSerializer.SerializeToUtf8Bytes(this, HeaderJson));
        var body = Gzip(JsonSerializer.SerializeToUtf8Bytes(new Body { Start = Start, Opening = Opening, Steps = Steps }, Json));
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(FormatVersion);
            w.Write(header.Length);
            w.Write(header);
            w.Write(body);
        }
        return ms.ToArray();
    }

    static byte[] Gzip(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(data);
        return ms.ToArray();
    }

    static T Gunzip<T>(byte[] data, int offset, int count, JsonSerializerOptions o)
    {
        using var gz = new GZipStream(new MemoryStream(data, offset, count), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(gz, o) ?? throw new InvalidDataException("empty combat replay");
    }

    /// <summary>Reads a replay; <paramref name="headerOnly"/> stops after the header (the list). A version-1 file reads
    /// as its header with <see cref="Version"/> 1 (<see cref="Playable"/> false); a newer or foreign file throws.</summary>
    public static CombatReplay FromBytes(byte[] data, bool headerOnly = false)
    {
        if (data.Length < 6 || !data.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("not a combat replay");
        if (data[4] == 0x1f && data[5] == 0x8b)
        {
            // Version 1: the magic and one gzip JSON of the whole replay (header fields and the commands).
            var v1 = Gunzip<CombatReplay>(data, 4, data.Length - 4, HeaderJson);
            v1.Version = 1;
            return v1;
        }
        if (data.Length < 12) throw new InvalidDataException("combat replay cut short");
        int version = BitConverter.ToInt32(data, 4), hlen = BitConverter.ToInt32(data, 8);
        if (version > FormatVersion) throw new InvalidDataException($"combat replay version {version} is newer than {FormatVersion}");
        if (hlen < 0 || 12 + hlen > data.Length) throw new InvalidDataException("combat replay cut short");
        var r = Gunzip<CombatReplay>(data, 12, hlen, HeaderJson);
        r.Version = version;
        if (headerOnly) return r;
        var body = Gunzip<Body>(data, 12 + hlen, data.Length - 12 - hlen, Json);
        r.Start = body.Start;
        r.Opening = body.Opening;
        r.Steps = body.Steps;
        if (r.Start.Length == 0) throw new InvalidDataException("combat replay without a start");
        return r;
    }

    /// <summary>This build plays it (the event stream, <see cref="FormatVersion"/> 2).</summary>
    public bool Playable => Version == FormatVersion;
}

/// <summary>
/// Records what a combat screen shows into a <see cref="CombatReplay"/> (CReplayBattleSaver, 00c585d0 / 00c59390).
/// The screen reports each batch of events it starts playing (<see cref="BeginAction"/>) with the state it shows, and
/// when the batch's playback is over (<see cref="EndAction"/>), on its own clock in ms that starts at
/// <see cref="CombatReplay.StartMark"/>. Times map to the replay clock as 00c56eb0 does: mark + (t - begin) × factor.
/// </summary>
public sealed class CombatReplayRecorder
{
    public CombatReplay Replay { get; }
    string _hash;
    // The saver's clock (00c59390): +0xd4 the current mark, +0xd8 the game time at BeginAction, +0xdc the factor
    // (SetMoveSpeed, slot 0x60; who sets it is not traced: 1), +0xe0 the nesting, +0xe4 the last action's end.
    uint _mark = CombatReplay.StartMark, _begin = CombatReplay.StartMark, _lastEnd = CombatReplay.StartMark;
    uint _lastMark = CombatReplay.StartMark;
    const float Factor = 1f;
    int _depth;

    public CombatReplayRecorder(BattleState start, IEnumerable<BattleEvent> opening)
    {
        Replay = new CombatReplay
        {
            Start = start.Serialize(),
            Opening = MessageJson.Serialize(opening),
            Presets = Array.Empty<int>(),
            Arena = start.Arena ?? "",
        };
        _hash = start.ComputeHash();
    }

    /// <summary>00c56eb0: 0 stays 0, up to 10000 is 10000, else mark + (t - begin) × factor (rounded).</summary>
    uint ReplayTime(uint gameMs) =>
        gameMs == 0 ? 0 : gameMs <= CombatReplay.StartMark ? CombatReplay.StartMark
            : (uint)Math.Max(0, MathF.Round(_mark + (int)(gameMs - _begin) * Factor));

    /// <summary>
    /// BeginAction (00c57420): the mark is the last action's end, 800 ms later when that is within 300 ms of the last
    /// mark. The step keeps the events and the state the screen shows with them. GAP: the exe ctor leaves +0xe4 at 0
    /// and what ends an action before the first one is not traced; the last end starts at the Start mark here.
    /// </summary>
    public void BeginAction(IReadOnlyList<BattleEvent> events, BattleState shown, uint gameMs)
    {
        if (_depth > 0) EndAction(gameMs);
        _depth = 1;
        _mark = _lastEnd;
        _begin = gameMs;
        if (_mark <= _lastMark + 300) _mark += 800;
        _lastMark = _mark;
        var h = shown.ComputeHash();
        Replay.Steps.Add(new CombatReplay.Step
        {
            Events = MessageJson.Serialize(events),
            State = h == _hash ? null : shown.Serialize(),
            Hash = h,
            Mark = _mark,
            End = _mark,
        });
        _hash = h;
    }

    /// <summary>EndAction (00c56fc0): the action's end time (+0xe4), the next mark's base.</summary>
    public void EndAction(uint gameMs)
    {
        if (_depth <= 0) return;
        _depth = 0;
        _lastEnd = Math.Max(ReplayTime(gameMs), _mark);
        Replay.Steps[^1].End = _lastEnd;
    }

    /// <summary>The replay as it stands, for saving: a state change shown since the last step (a script's, the end)
    /// becomes a step without events.</summary>
    public CombatReplay Snapshot(BattleState now, uint gameMs)
    {
        EndAction(gameMs);
        if (now.ComputeHash() != _hash)
        {
            BeginAction(Array.Empty<BattleEvent>(), now, gameMs);
            EndAction(gameMs);
        }
        Replay.StepCount = Replay.Steps.Count;
        return Replay;
    }
}

/// <summary>
/// Plays a <see cref="CombatReplay"/> on the replay clock (CReplayBattlePlayer, 007a9e60): <see cref="Advance"/> moves
/// the clock (007ab040: unless paused, a frame's time at most 150 ms, times the speed); a step is due when the clock
/// reaches its mark; <see cref="Next"/> shows its state and gives its events. No rules run, so any build plays any
/// version-2 replay to its end. <see cref="Seek"/> goes to a step (GoTo 007a8650), the clock to its mark.
/// </summary>
public sealed class CombatReplayPlayer
{
    readonly GameDatabase _db;
    public CombatReplay Replay { get; }
    /// <summary>The state the screen shows (a battle object only for its readers; no command is applied to it).</summary>
    public Battle Battle { get; private set; }
    /// <summary>Steps shown so far.</summary>
    public int Position { get; private set; }
    public int Count => Replay.Steps.Count;
    /// <summary>The replay clock (ms).</summary>
    public uint Clock { get; private set; } = CombatReplay.StartMark;
    /// <summary>+0x80: the player is made paused (007a9e60); the replay screen starts it at once (007b06b0).</summary>
    public bool Paused { get; set; } = true;
    /// <summary>+0x84: SetSpeed (007a82a0) clamps to [0.125, 8].</summary>
    public float Speed { get; private set; } = 1f;

    public CombatReplayPlayer(GameDatabase db, CombatReplay replay)
    {
        if (!replay.Playable) throw new InvalidDataException($"combat replay version {replay.Version} is not played by this build");
        _db = db;
        Replay = replay;
        Battle = new Battle(_db, BattleState.Deserialize(Replay.Start));
    }

    public IReadOnlyList<BattleEvent> OpeningEvents() => MessageJson.DeserializeEvents(Replay.Opening);

    public void SetSpeed(float speed) => Speed = Math.Clamp(speed, 0.125f, 8f);

    /// <summary>The last mark (the end of the player's mark list, 007a85d0).</summary>
    public uint LastMark => Count > 0 ? Replay.Steps[^1].Mark : CombatReplay.StartMark;
    /// <summary>IsFinished (007a85d0): the clock past the last mark, every step shown.</summary>
    public bool AtEnd => Position >= Count && Clock > LastMark;
    /// <summary>The next step's mark is reached.</summary>
    public bool Due => Position < Count && Clock >= Replay.Steps[Position].Mark;

    /// <summary>007ab040: a frame of <paramref name="frameMs"/> real ms moves the clock by at most 150 ms × speed.</summary>
    public void Advance(double frameMs)
    {
        if (Paused || frameMs <= 0) return;
        int dt = (int)Math.Min(frameMs, 150);
        Clock = (uint)MathF.Round(Clock + dt * Speed);
    }

    /// <summary>Shows the next step: its state, and its events for the screen.</summary>
    public IReadOnlyList<BattleEvent>? Next()
    {
        if (Position >= Count) return null;
        var step = Replay.Steps[Position++];
        if (step.State != null) Battle = new Battle(_db, BattleState.Deserialize(step.State));
        if (Clock < step.Mark) Clock = step.Mark;
        return MessageJson.DeserializeEvents(step.Events);
    }

    /// <summary>Shows the state after <paramref name="position"/> steps (0 = the start) without their events; the
    /// clock goes to the next step's mark, or past the last mark at the end.</summary>
    public void Seek(int position)
    {
        Position = Math.Clamp(position, 0, Count);
        string? json = null;
        for (int i = Position - 1; i >= 0 && json == null; i--) json = Replay.Steps[i].State;
        Battle = new Battle(_db, BattleState.Deserialize(json ?? Replay.Start));
        Clock = Position < Count ? Replay.Steps[Position].Mark : LastMark + 1;
    }
}
