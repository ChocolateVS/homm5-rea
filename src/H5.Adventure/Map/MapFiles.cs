using System.Xml.Linq;
using H5.Core.IO;
using H5.Core.Xdb;

namespace H5.Adventure.Map;

/// <summary>
/// File access for one adventure map. A map lives either inside the game archives
/// (e.g. "Maps/Multiplayer/A2M1/map.xdb") or in a user .h5m file (a zip whose
/// "Maps/.../map.xdb" entries are layered over the game archives). Relative hrefs
/// resolve against the map's directory; absolute ones fall through to the game data.
/// </summary>
public sealed class MapFiles : IDisposable
{
    readonly PakFileSystem _game;
    readonly PakArchive? _h5m;
    readonly Dictionary<string, PakArchive.Entry> _local = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, XDocument> _docs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pak path of the map descriptor, e.g. "Maps/Multiplayer/A2M1/map.xdb".</summary>
    public string MapXdbPath { get; }
    /// <summary>Directory of the descriptor (no trailing slash).</summary>
    public string MapDir { get; }
    /// <summary>Human-readable source: pak path or .h5m file path.</summary>
    public string Source { get; }
    public PakFileSystem Game => _game;
    /// <summary>
    /// A map made by the random map generator (<see cref="Generated"/>): it has no descriptor in the archives, the
    /// generator's map lives in memory.
    /// </summary>
    public bool IsGenerated { get; private init; }

    /// <summary>
    /// Where the exe puts a generated map: unless the caller names a path (+0x70), the generator's map writer
    /// (0x0090e7e0 → 0x0090cb00, 0x0090cf82..0x0090cf9a) names the descriptor "RMGTemp/CurrentMap/" (global 0x00ff7eb8,
    /// string 0x00e3874c, static initialiser 0x00dc6f25) + "map.xdb" #AdvMapDesc and writes the map there
    /// (data/RMGTemp/CurrentMap/ in the install), so a script's GetMapDataPath answers "/RMGTemp/CurrentMap/" and
    /// MMH55's H55_GetMapType (H55-Core.lua 532) finds "RMG" in it.
    /// </summary>
    public const string GeneratedMapXdb = "RMGTemp/CurrentMap/map.xdb";

    MapFiles(PakFileSystem game, string mapXdbPath, PakArchive? h5m, string source)
    {
        _game = game;
        _h5m = h5m;
        MapXdbPath = PakFileSystem.Normalize(mapXdbPath);
        MapDir = MapXdbPath.Contains('/') ? MapXdbPath[..MapXdbPath.LastIndexOf('/')] : "";
        Source = source;
        if (h5m != null)
            foreach (var e in h5m.Entries)
                if (!e.Name.EndsWith('/')) _local[PakFileSystem.Normalize(e.Name)] = e;
    }

    public static MapFiles FromPak(PakFileSystem game, string mapXdbPath) =>
        new(game, mapXdbPath, null, mapXdbPath);

    /// <summary>
    /// Another descriptor seen through this map's files — a database reference a script hands to the game (SiegeTown's
    /// AdvMapTown record): the exe resolves it in the one file system the map's own archive is mounted into, so a record
    /// inside a user map's .h5m is found like one in the game data. The archive stays this object's (never dispose the result).
    /// </summary>
    public MapFiles Sibling(string xdbPath) => new(_game, xdbPath, _h5m, Source) { _borrowed = true };

    bool _borrowed;

    /// <summary>
    /// The files of a generated map (<see cref="GeneratedMapXdb"/>): the descriptor is the generator's in-memory map;
    /// everything else (scripts, texts, shared objects) comes from the game data.
    /// </summary>
    public static MapFiles Generated(PakFileSystem game) =>
        new(game, GeneratedMapXdb, null, "(generated)") { IsGenerated = true };

    /// <summary>
    /// A generated map as the exe plays it: saved (an .h5m image in memory, <paramref name="h5m"/>) and loaded from
    /// <paramref name="mapXdbPath"/> (the generator's <see cref="GeneratedMapXdb"/>); scripts as <see cref="Generated"/>.
    /// </summary>
    public static MapFiles GeneratedFrom(PakFileSystem game, byte[] h5m, string mapXdbPath = GeneratedMapXdb) =>
        new(game, mapXdbPath, new PakArchive(new MemoryRandomAccessSource(h5m, "(generated)")), "(generated)") { IsGenerated = true };

    /// <summary>Opens a user map (.h5m). Its first map.xdb entry is the descriptor.</summary>
    public static MapFiles FromH5m(PakFileSystem game, string h5mPath)
    {
        var archive = new PakArchive(h5mPath);
        var desc = archive.Entries.Select(e => e.Name).FirstOrDefault(n => n.EndsWith("/map.xdb", StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidDataException($"{h5mPath}: no map.xdb inside");
        return new MapFiles(game, desc, archive, h5mPath);
    }

    public bool Exists(string path)
    {
        path = PakFileSystem.Normalize(path);
        return _local.ContainsKey(path) || _game.Exists(path);
    }

    public byte[] ReadAllBytes(string path)
    {
        path = PakFileSystem.Normalize(path);
        if (_local.TryGetValue(path, out var e)) return _h5m!.Read(e);
        return _game.ReadAllBytes(path);
    }

    public bool TryReadAllBytes(string path, out byte[] data)
    {
        if (!Exists(path)) { data = Array.Empty<byte>(); return false; }
        data = ReadAllBytes(path);
        return true;
    }

    public XDocument LoadXml(string path)
    {
        path = PakFileSystem.Normalize(path);
        if (_docs.TryGetValue(path, out var d)) return d;
        using var ms = new MemoryStream(ReadAllBytes(path));
        d = XDocument.Load(ms);
        _docs[path] = d;
        return d;
    }

    /// <summary>Resolves an href written in a map-local file to a full path.</summary>
    public string Resolve(string? href, string? currentFile = null) =>
        XdbRef.Parse(href, currentFile ?? MapXdbPath).Path;

    public string? ReadText(string? href, string? currentFile = null)
    {
        if (string.IsNullOrEmpty(href)) return null;
        var p = Resolve(href, currentFile);
        return p.Length > 0 && TryReadAllBytes(p, out var b) ? TextDecoding.Decode(b) : null;
    }

    public void Dispose() { if (!_borrowed) _h5m?.Dispose(); }
}

/// <summary>Where every playable adventure map lives.</summary>
public static class MapCatalog
{
    static readonly string[] PakFolders = { "Maps/Multiplayer/", "Maps/Scenario/", "Maps/SingleMissions/" };

    public sealed record MapRef(string Id, string Source, bool IsUserMap)
    {
        public MapFiles Open(PakFileSystem game) =>
            IsUserMap ? MapFiles.FromH5m(game, Source) : MapFiles.FromPak(game, Source);
        public override string ToString() => Id;
    }

    /// <summary>All stock maps (from the archives) and user maps (install "Maps" folder, *.h5m).</summary>
    public static List<MapRef> All(PakFileSystem game, GameInstall? install)
    {
        var list = new List<MapRef>();
        foreach (var folder in PakFolders)
            foreach (var p in game.Enumerate(folder).Where(p => p.EndsWith("/map.xdb", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
                list.Add(new MapRef(p[..^"/map.xdb".Length], p, false));
        if (install != null)
        {
            if (InstallPath.ResolveDirectory(install.Root, "Maps") is { } dir)
                foreach (var f in InstallPath.EnumerateFiles(dir, "*.h5m").Order(StringComparer.OrdinalIgnoreCase))
                    list.Add(new MapRef("user:" + Path.GetFileNameWithoutExtension(f), f, true));
        }
        return list;
    }

    /// <summary>Finds a map by id, pak path, short name (e.g. "A2M1") or .h5m path.</summary>
    public static MapRef? Find(PakFileSystem game, GameInstall? install, string query)
    {
        if (File.Exists(query) && query.EndsWith(".h5m", StringComparison.OrdinalIgnoreCase))
            return new MapRef("user:" + Path.GetFileNameWithoutExtension(query), Path.GetFullPath(query), true);
        var all = All(game, install);
        query = PakFileSystem.Normalize(query);
        // A campaign mission's descriptor named by its map tag (AdvMapDesc href), whatever its file name: the MMH55
        // C1–C6 maps are Maps/Scenario/C1M1/C1M1.xdb (no map.xdb).
        if (query.EndsWith(".xdb", StringComparison.OrdinalIgnoreCase) && game.Exists(query)
            && !all.Any(m => m.Source.Equals(query, StringComparison.OrdinalIgnoreCase)))
            return new MapRef(query.Contains('/') ? query[..query.LastIndexOf('/')] : query, query, false);
        return all.FirstOrDefault(m => m.Id.Equals(query, StringComparison.OrdinalIgnoreCase) || m.Source.Equals(query, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(m => m.Id.EndsWith("/" + query, StringComparison.OrdinalIgnoreCase) || m.Id.Equals("user:" + query, StringComparison.OrdinalIgnoreCase))
            // A map folder outside the catalogue's folders, e.g. MMH55's ARMG demo maps under Maps/RMG (listed by the
            // custom-game screen's map-tag scan, not here).
            ?? (game.Exists(query.TrimEnd('/') + "/map.xdb") ? new MapRef(query.TrimEnd('/'), query.TrimEnd('/') + "/map.xdb", false) : null);
    }
}
