using System.Text.Json;
using System.Text.Json.Nodes;
using H5.Adventure.Data;
using H5.Adventure.Map;
using H5.Core.Data;
using H5.Core.IO;
using H5.Core.Xdb;
using H5.Rmg;

namespace H5.AdvNet;

// Room settings and per-player lobby options of a networked adventure game. They mirror the
// original multiplayer game-setup screen (UI/MPCreate: map, difficulty, time limit, quick combat,
// ghost mode, dynamic battles, animation speed, autosave) and the custom-game RMG panel.

/// <summary>Random map request: everyone generates the same map from the same options and seed.</summary>
public sealed class RmgSettings
{
    public string Template = "";
    /// <summary>Size index 0..6 (tiny .. impossible).</summary>
    public int Size = 1;
    public int Players = 2;
    public bool Underground;
    /// <summary>0 = none, 2 = water (original encoding).</summary>
    public int Water;
    /// <summary>0 weak .. 4 impossible.</summary>
    public int Monsters = 2;
    /// <summary>Non-zero; the host fills it when the room is created.</summary>
    public int Seed;
    /// <summary>The RMG screen's EP_GRAAL_ON_MAP check box.</summary>
    public bool Grail;
    /// <summary>Unchecked rows of the RMG screen (0x00799230): the generator draws these from the seed.</summary>
    public bool RandomSize, RandomPlayers, RandomUnderground, RandomWater, RandomMonsters;
    /// <summary>EP_RESOURCE_LEVEL / EP_EXP_LEVEL, 0..4 (2 = normal).</summary>
    public int ResourceLevel = 2, ExpLevel = 2;
    /// <summary>EP_TRUE_RANDOM_TOWNS.</summary>
    public bool RandomTowns;
    /// <summary>EP_RACE_PLAYER_1..8: PlayersInfo races (3..10, 1 = random); empty = all random.</summary>
    public List<int> PlayerRaces = new();

    public RmgOptions ToOptions() => new()
    {
        Template = Template, Size = Size, Players = Players, Underground = Underground,
        WaterAmount = Water, MonsterLevel = Monsters, Seed = Seed == 0 ? 1 : Seed, Grail = Grail,
        RandomSize = RandomSize, RandomPlayers = RandomPlayers, RandomUnderground = RandomUnderground,
        RandomWater = RandomWater, RandomMonsterLevel = RandomMonsters, ResourceLevel = ResourceLevel, ExpLevel = ExpLevel,
        RandomTowns = RandomTowns, PlayerRaces = new List<int>(PlayerRaces),
    };

    public static RmgSettings From(RmgOptions o) => new()
    {
        Template = o.Template, Size = o.Size, Players = o.Players, Underground = o.Underground, Water = o.WaterAmount,
        Monsters = o.MonsterLevel, Seed = o.Seed, Grail = o.Grail, RandomSize = o.RandomSize, RandomPlayers = o.RandomPlayers,
        RandomUnderground = o.RandomUnderground, RandomWater = o.RandomWater, RandomMonsters = o.RandomMonsterLevel,
        ResourceLevel = o.ResourceLevel, ExpLevel = o.ExpLevel, RandomTowns = o.RandomTowns, PlayerRaces = new List<int>(o.PlayerRaces),
    };
}

public sealed class AdvNetSettings
{
    /// <summary>Map catalogue id (e.g. "Maps/Multiplayer/A2M1" or "user:MyMap"); null when <see cref="Rmg"/> is set.</summary>
    public string? Map { get; set; }
    public RmgSettings? Rmg { get; set; }
    /// <summary>0 easy .. 3 heroic.</summary>
    public int Difficulty { get; set; } = 1;
    /// <summary>Turn time limit in minutes for human players (0 = no limit).</summary>
    public int TimeLimitMinutes { get; set; }
    /// <summary>"All combats will play out automatically with only the results being shown."</summary>
    public bool QuickCombat { get; set; }
    public bool GhostMode { get; set; }
    /// <summary>Lobby "Simultaneous Turns" (room key simultaneus_turns, 00712d40): humans move at once until their areas meet (docs/rules/SIMULTANEOUS.md).</summary>
    public bool SimultaneousTurns { get; set; }
    /// <summary>
    /// The host runs H5_Game_PEST.exe (stock 3.1 + the 16-byte PEST patch; the 5.5 target, <c>TargetExe.Pest</c>): simultaneous
    /// turns, once on, never switch to standard turns (docs/rules/SIMULTANEOUS.md §7). Not a lobby control.
    /// </summary>
    public bool Pest { get; set; }
    /// <summary>
    /// The host's MMH55 player options that differ from the install's scripts/H55-Settings.lua (H5Reborn options screen,
    /// MMH 5.5 target only): global name → number, appended to that file for the game's scripts. Null: the file as is.
    /// </summary>
    public Dictionary<string, string>? ScriptSettings { get; set; }
    /// <summary>
    /// Optional MMH 5.5 mode (off = the user's H5_Game_PEST.exe): the host runs the map scripts (MMH55's advmap-startup.lua)
    /// on maps without a MapScript resource too, as MMH55_Utility's 55u.dll group RemoveMapScriptCheck does (NOP of the
    /// JZ at 0x00992d2a, docs/mmh55/SCRIPTS.md §1). H5Reborn options screen, MMH 5.5 target only.
    /// </summary>
    public bool ScriptsOnEveryMap { get; set; }
    /// <summary>Dynamic battles: 0 off, 1 slow, 2 normal, 3 fast (DefaultStats DynamicBattle_SpeedCoeffs 2/1.5/1).</summary>
    public int DynamicBattles { get; set; }
    public int AnimationSpeed { get; set; } = 1;
    public bool Autosave { get; set; } = true;
    /// <summary>Test/dev only: side 1's first hero starts next to side 0's (immediate human-versus-human battle).</summary>
    public bool DevStartAdjacent { get; set; }
    /// <summary>
    /// Room made from a network save: the host's id of the save registered in <see cref="NetSaveLoads"/>; the game
    /// resumes from it instead of starting the map (CMultiplayerHostLoadLogic).
    /// </summary>
    public string? Load { get; set; }
    /// <summary>The saved human slots (map player and saved name) players choose from in the wait screen.</summary>
    public List<NetSaveSlot>? LoadSlots { get; set; }

    /// <summary>
    /// The room uses the UI/MPWait player rows (<see cref="NetGameSetup"/>): the host fills <see cref="Setup"/> when the room
    /// is created and applies the players' change requests; the start takes the rows' choices.
    /// </summary>
    public bool NetSetup { get; set; }
    /// <summary>The host's rows (one per active map player); null until the room exists.</summary>
    public List<NetSetupRow>? Setup { get; set; }

    /// <summary>
    /// A dedicated server (h5server) has only its own user maps: the room creator sends its copy of a <c>user:</c> map
    /// here (base64 .h5m) with CreateRoom / SetRoomSettings. The server keeps the bytes (<see cref="AdvMapSource.AddUpload"/>)
    /// and replaces this field with <see cref="UserMapHash"/>, so the room settings that go to every player stay small.
    /// </summary>
    public string? UserMapData { get; set; }
    /// <summary>The uploaded user map the room plays (<see cref="MapHash.Bytes"/> of it); it wins over a same-named map of the host's.</summary>
    public string? UserMapHash { get; set; }

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static AdvNetSettings From(JsonObject? o) =>
        o == null ? new AdvNetSettings() : o.Deserialize<AdvNetSettings>(Json) ?? new AdvNetSettings();

    public JsonObject ToJson() => (JsonObject)JsonSerializer.SerializeToNode(this, Json)!;

    public string? Validate()
    {
        if (Map == null && Rmg == null) return "Choose a map.";
        if (Rmg != null && string.IsNullOrWhiteSpace(Rmg.Template)) return "Choose a random map template.";
        if (Difficulty is < 0 or > 3) return "Invalid difficulty.";
        if (TimeLimitMinutes is < 0 or > 240) return "Invalid time limit.";
        if (DynamicBattles is < 0 or > 3) return "Invalid dynamic battle speed.";
        return null;
    }
}

/// <summary>Per-player lobby choices: which map player (colour/slot) to take and, for random races, the race.</summary>
public sealed class AdvPlayerOptions
{
    public int MapPlayer { get; set; } = -1;
    public string? Race { get; set; }

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public static AdvPlayerOptions From(JsonObject? o) =>
        o == null ? new AdvPlayerOptions() : o.Deserialize<AdvPlayerOptions>(Json) ?? new AdvPlayerOptions();
    public JsonObject ToJson() => (JsonObject)JsonSerializer.SerializeToNode(this, Json)!;
}

/// <summary>A loaded map plus what is needed to run it (files for map scripts; MapFiles.Generated for random maps).</summary>
public sealed record LoadedMap(AdventureDb Db, AdvMap Map, MapFiles? Files, byte[]? UserMapBytes);

/// <summary>
/// Opens maps for networked games on both host and clients. Stock maps come from the paks,
/// user .h5m maps from the install's Maps folder (or from bytes the host sends when a client
/// lacks the file), random maps are generated from the shared RMG options and seed.
/// </summary>
public sealed class AdvMapSource
{
    readonly GameDatabase _core;
    readonly PakFileSystem _fs;
    readonly GameInstall? _install;
    readonly string _tempDir;
    // One source serves a host's sessions (server threads) and, in a player's own host, the game's screens and
    // replica (main thread): each database is loaded once, whoever asks first, and the others wait for it.
    readonly Lazy<AdventureDb> _db;
    readonly Lazy<RmgDatabase> _rmg;

    public AdvMapSource(GameDatabase core, PakFileSystem fs, GameInstall? install, string? tempDir = null)
    {
        _core = core;
        _fs = fs;
        _install = install;
        _tempDir = tempDir ?? Path.Combine(Path.GetTempPath(), "H5Reborn", "netmaps");
        _db = new(() => AdventureDb.Load(_core, _fs));
        _rmg = new(() => RmgDatabase.Load(new XdbLoader(_fs)));
    }

    public AdventureDb Db => _db.Value;
    public RmgDatabase Rmg => _rmg.Value;
    public PakFileSystem Fs => _fs;
    public GameInstall? Install => _install;

    /// <summary>User maps uploaded by room creators (<see cref="AdvNetSettings.UserMapData"/>), by hash; the oldest go first.</summary>
    readonly List<(string Hash, byte[] Bytes)> _uploads = new();
    public const int MaxUploads = 32;
    public const int MaxUploadBytes = 5 * 1024 * 1024;   // base64 must fit a frame (ProtocolInfo.MaxFrameBytes)

    public string AddUpload(byte[] bytes)
    {
        var hash = MapHash.Bytes(bytes);
        lock (_uploads)
        {
            _uploads.RemoveAll(u => u.Hash == hash);
            _uploads.Add((hash, bytes));
            if (_uploads.Count > MaxUploads) _uploads.RemoveAt(0);
        }
        return hash;
    }

    public byte[]? Upload(string? hash)
    {
        if (hash == null) return null;
        lock (_uploads) return _uploads.FirstOrDefault(u => u.Hash == hash).Bytes;
    }

    public IReadOnlyList<MapCatalog.MapRef> Catalog() => MapCatalog.All(_fs, _install);

    /// <summary>Loads the map a room's settings name. <paramref name="userMapBytes"/> is the host's copy of a user map.</summary>
    public LoadedMap Load(AdvNetSettings s, byte[]? userMapBytes = null)
    {
        var db = Db;
        if (s.Rmg != null)
        {
            var res = new RmgGenerator(Rmg, s.Rmg.ToOptions()).Generate();
            // As the exe: the generated map is saved to RMGTemp/CurrentMap/ (0x0090cb00) and loaded from there, so its
            // objects are the saved items (item_N) at that path and random towns / dwellings resolve from those names.
            var (map, mapFiles) = RmgMapSave.Play(res, db.Core, _fs);
            return new LoadedMap(db, map, mapFiles, null);
        }
        // An uploaded user map (dedicated server) is played even when the host has a map of the same name.
        var uploaded = s.Map!.StartsWith("user:", StringComparison.OrdinalIgnoreCase) ? Upload(s.UserMapHash) : null;
        if (uploaded != null) userMapBytes = uploaded;
        var r = uploaded != null ? null : MapCatalog.Find(_fs, _install, s.Map!);
        if (r == null && userMapBytes != null && s.Map!.StartsWith("user:", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(_tempDir);
            var name = string.Concat(s.Map["user:".Length..].Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
            var path = Path.Combine(_tempDir, $"{name}-{MapHash.Bytes(userMapBytes)}.h5m");
            WriteOnce(path, userMapBytes);
            r = new MapCatalog.MapRef(s.Map, path, true);
        }
        if (r == null) throw new FileNotFoundException($"Map '{s.Map}' is not installed.");
        var files = r.Open(_fs);
        var loaded = new MapLoader(_core, _fs).Load(files);
        byte[]? bytes = r.IsUserMap ? File.ReadAllBytes(r.Source) : null;
        return new LoadedMap(db, loaded, files, bytes);
    }

    /// <summary>
    /// The file appears under its name complete or not at all: the folder is shared by every game and server of the
    /// machine (and by a host's server thread and its own client), and another of them may be about to read the same
    /// map (the name carries the content's hash, so whoever wrote it wrote the same bytes).
    /// </summary>
    internal static void WriteOnce(string path, byte[] bytes)
    {
        if (File.Exists(path)) return;
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(tmp, bytes);
        try { File.Move(tmp, path); }
        catch (IOException)
        {
            File.Delete(tmp);
            if (!File.Exists(path)) throw;
        }
    }
}

/// <summary>Fingerprints of maps so peers can verify they loaded/generated the same map.</summary>
public static class MapHash
{
    public static string Of(AdvMap m)
    {
        ulong h = 14695981039346656037UL;
        void Add(string s) { foreach (var c in s) { h ^= c; h *= 1099511628211UL; } h ^= 0xff; h *= 1099511628211UL; }
        void AddI(int v) { for (int i = 0; i < 4; i++) { h ^= (byte)(v >> (8 * i)); h *= 1099511628211UL; } }
        Add(m.Id); AddI(m.TilesX); AddI(m.TilesY);
        foreach (var o in m.Objects) { AddI(o.Index); AddI((int)o.Kind); AddI(o.Pos.X); AddI(o.Pos.Y); AddI(o.Pos.Floor); Add(o.PlacedSharedPath ?? o.SharedPath); }   // as placed: random objects swap theirs at game start
        foreach (var f in m.Floors)
        {
            if (f == null) { AddI(-1); continue; }
            AddI(f.Width); AddI(f.Height);
            for (int i = 0; i < f.Blocked.Length; i++) if (f.Blocked[i]) AddI(i);
        }
        foreach (var p in m.Players) { AddI(p.Index); AddI(p.Active ? 1 : 0); AddI(p.Team); Add(p.Race); }
        return h.ToString("x16");
    }

    public static string Bytes(byte[] b)
    {
        ulong h = 14695981039346656037UL;
        foreach (var x in b) { h ^= x; h *= 1099511628211UL; }
        return h.ToString("x16");
    }
}
