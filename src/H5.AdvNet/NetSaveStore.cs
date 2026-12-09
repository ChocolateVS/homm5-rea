using System.Text.Json;
using System.Text.Json.Nodes;
using H5.Save;

namespace H5.AdvNet;

/// <summary>
/// The saved network games of a dedicated server (h5server --save-dir, docs/MULTIPLAYER.md "Saving network games"):
/// the saves players order in a game (the exe's CMPSaveWorldCmd, written where the game runs) and one rolling
/// autosave per running game (written at each new day, when the game is left by everybody and when the server shuts
/// down), so a game survives a server restart. One file per save (<c>&lt;id&gt;.sav</c>, the normal
/// <see cref="SaveArchive"/> format of a network save, so a client can keep the same file in its profile).
/// A small in-memory index (headers, players) keeps listing cheap; it is rebuilt from the folder at start.
/// </summary>
public sealed class NetSaveStore
{
    /// <summary>One saved game in the index.</summary>
    public sealed record Entry(string Id, SaveHeader Header, bool Auto, string? GameId, IReadOnlyList<NetSaveSlot> Humans, string? Map);

    readonly DirectorySaveStorage _storage;
    readonly Dictionary<string, Entry> _index = new(StringComparer.Ordinal);
    readonly object _lock = new();
    readonly string _fingerprint;
    readonly Action<string> _log;

    /// <summary>Ordered saves kept (the oldest go first).</summary>
    public int MaxSaves { get; init; } = 400;
    /// <summary>Autosaves of games nobody resumed kept (the oldest go first).</summary>
    public int MaxAutosaves { get; init; } = 100;

    public string Directory => _storage.Directory;
    public string Fingerprint => _fingerprint;

    /// <param name="fingerprint">This server's data fingerprint: saves made on other data are not listed.</param>
    public NetSaveStore(string directory, string fingerprint, Action<string>? log = null)
    {
        _storage = new DirectorySaveStorage(directory);
        _fingerprint = fingerprint;
        _log = log ?? (_ => { });
        System.IO.Directory.CreateDirectory(directory);
        foreach (var file in _storage.List())
        {
            try { Index(Path.GetFileNameWithoutExtension(file), SaveArchive.FromBytes(_storage.Read(file))); }
            catch (Exception e) { _log($"save {file} skipped: {e.Message}"); }
        }
    }

    static string FileOf(string id) => id + ".sav";
    static bool ValidId(string id) => id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
    static string AutoId(string gameId) => "auto-" + gameId;

    Entry Index(string id, SaveArchive archive)
    {
        var net = JsonSerializer.Deserialize<JsonObject>(archive.GetText(NetSave.Part) ?? throw new SaveCorruptException("not a network game save"));
        var humans = net?["humans"]?.Deserialize<List<NetSaveSlot>>(NetSave.JsonOptions) ?? new List<NetSaveSlot>();
        var settings = AdvNetSettings.From(net?["settings"] as JsonObject);
        var e = new Entry(id, archive.Header, id.StartsWith("auto-", StringComparison.Ordinal), (string?)net?["gameId"], humans,
            settings.Rmg != null ? "rmg" : settings.Map);
        lock (_lock) _index[id] = e;
        return e;
    }

    /// <summary>Writes an ordered save. Returns its id.</summary>
    public string Save(SaveArchive archive)
    {
        var id = "s" + Guid.NewGuid().ToString("N")[..16];
        Write(id, archive);
        Prune(auto: false, MaxSaves);
        return id;
    }

    /// <summary>Writes (or replaces) the autosave of a running game.</summary>
    public string Autosave(string gameId, SaveArchive archive)
    {
        var id = AutoId(gameId);
        Write(id, archive);
        Prune(auto: true, MaxAutosaves);
        return id;
    }

    /// <summary>The game is over (won or lost): its autosave is no longer needed.</summary>
    public void Forget(string gameId)
    {
        var id = AutoId(gameId);
        bool had;
        lock (_lock) had = _index.Remove(id);
        if (had) try { _storage.Delete(FileOf(id)); } catch (IOException) { }
    }

    void Write(string id, SaveArchive archive)
    {
        _storage.Write(FileOf(id), archive.ToBytes());
        Index(id, archive);
    }

    void Prune(bool auto, int max)
    {
        List<string> drop;
        lock (_lock)
            drop = _index.Values.Where(e => e.Auto == auto).OrderByDescending(e => e.Header.SavedUtc).Skip(max).Select(e => e.Id).ToList();
        foreach (var id in drop)
        {
            lock (_lock) _index.Remove(id);
            try { _storage.Delete(FileOf(id)); } catch (IOException) { }
        }
    }

    public IReadOnlyList<Entry> Entries()
    {
        lock (_lock) return _index.Values.Where(e => e.Header.DataFingerprint == _fingerprint || _fingerprint.Length == 0)
            .OrderByDescending(e => e.Header.SavedUtc).ToList();
    }

    public byte[]? Read(string id)
    {
        if (!ValidId(id)) return null;
        lock (_lock) if (!_index.ContainsKey(id)) return null;
        try { return _storage.Read(FileOf(id)); }
        catch (IOException) { return null; }
    }

    /// <summary>The save as a game to resume (its state checked against the saved hash), or null when there is none.</summary>
    public NetSave? Load(string id) => Read(id) is { } bytes ? NetSave.FromArchive(SaveArchive.FromBytes(bytes)) : null;

    /// <summary>Only one of the saved players may delete a save.</summary>
    public string? Delete(string id, string playerName)
    {
        Entry? e;
        lock (_lock) _index.TryGetValue(id, out e);
        if (e == null) return "There is no such saved game on this server.";
        if (!e.Humans.Any(h => h.Name.Equals(playerName, StringComparison.OrdinalIgnoreCase)))
            return "Only a player of that game can delete its save.";
        lock (_lock) _index.Remove(id);
        try { _storage.Delete(FileOf(id)); } catch (IOException) { }
        return null;
    }

    /// <summary>The SaveList entries (docs/MULTIPLAYER.md "Saving network games").</summary>
    public JsonArray List(string playerName) => new(Entries().Select(e => (JsonNode)new JsonObject
    {
        ["id"] = e.Id,
        ["name"] = e.Header.Name,
        ["auto"] = e.Auto,
        ["map"] = e.Map,
        ["mapName"] = e.Header.MapName,
        ["mapSize"] = e.Header.MapSize,
        ["day"] = e.Header.Day,
        ["difficulty"] = e.Header.Difficulty,
        ["savedUtc"] = e.Header.SavedUtc.ToString("O"),
        ["hash"] = e.Header.StateHash,
        ["players"] = new JsonArray(e.Humans.Select(h => (JsonNode)new JsonObject { ["mapPlayer"] = h.MapPlayer, ["name"] = h.Name }).ToArray()),
        ["mine"] = e.Humans.Any(h => h.Name.Equals(playerName, StringComparison.OrdinalIgnoreCase)),
    }).ToArray());
}
