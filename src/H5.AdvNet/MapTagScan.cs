using System.Xml.Linq;
using H5.Core.IO;
using H5.Core.Xdb;

namespace H5.AdvNet;

/// <summary>
/// The custom-game map list as H5_Game.exe builds it (00705f30 → 00705de0 → 00705800 → 007c2ce0): the list is made
/// from map tags only, never from map.xdb. For each folder bit of the list's flags (1 "Maps/Multiplayer",
/// 2 "Maps/SingleMissions", 4 "Maps/RMG" = 007c2cc0) 007c2ce0 asks the resource database (009b1000 → IDb vf 0x24 =
/// 00c6d200) for every "map-tag" + ".xdb" file under the folder, read as <c>#xpointer(/AdvMapDescTag)</c>, and keeps the
/// tags whose Version (+0x98) is at most 3. 00705800 then drops a tag that failed to load (00692860 null) and filters by
/// the high flag bits: an FFA tag (00707300: every <c>teams</c> item ≤ 1) needs 0x20000, a team tag 0x10000; without
/// 0x40000 a tag whose team sizes add up to more than 4 is dropped. Every kept tag is a list entry with the tag's name,
/// description, size, teams, thumbnails, HasUnderground (+0x94), goal (+0x6c / +0x78) and the folder bit.
/// User maps take part through the file system: 00c8bd00 mounts <c>Maps\*.h5m</c> with the other user archives (after
/// the data paks), so an .h5m is listed exactly when it holds a map-tag.xdb under one of the three folders, and a path
/// held by several archives counts once, from the newest zip entry (ties: the archive mounted first, FUN_009def50).
/// </summary>
public static class MapTagScan
{
    /// <summary>The list flags of the callers of 007060b0: the custom game 00774f80, the hot-seat screen 0077a9c0 and the
    /// network create screen 007034b0 (0xfffa0005 when its game setting at +8 of the vf 0x60 record is 1).</summary>
    public const uint CustomGameFlags = 0xffff0007, HotseatFlags = 0xffff0005, NetworkFlags = 0xffff0005, NetworkMode1Flags = 0xfffa0005;

    /// <summary>The folders 00705de0 scans, by flag bit.</summary>
    public static readonly (int Bit, string Folder)[] Folders =
    {
        (CustomMapList.Multiplayer, "Maps/Multiplayer/"), (CustomMapList.SingleMissions, "Maps/SingleMissions/"), (CustomMapList.Generated, "Maps/RMG/"),
    };

    /// <summary>One list entry (00706880 / 007069d0 from the tag).</summary>
    public sealed record Entry(string TagPath, string MapXdbPath, string? UserMapFile, string Name, string Description, int TileX, int TileY,
        IReadOnlyList<int> TeamSizes, string GoalKey, string? CustomGoal, int Folder, bool HasUnderground);

    /// <summary>
    /// The game data merged with the user maps (<paramref name="userMaps"/> = the install's Maps\*.h5m in mount order):
    /// per path the newest zip entry, ties to the archive mounted first (the data paks, then the maps in order).
    /// </summary>
    public sealed class Layered : IDisposable
    {
        readonly PakFileSystem _game;
        readonly PakFileSystem _user = new();

        public Layered(PakFileSystem game, IEnumerable<string> userMaps)
        {
            _game = game;
            foreach (var f in userMaps)
                try { _user.Mount(f); }
                catch (Exception) { /* an unreadable archive mounts nothing */ }
        }

        /// <summary>The user map file supplying the path, or null when the game data does.</summary>
        public string? UserSourceOf(string path)
        {
            if (!_user.Exists(path)) return null;
            return !_game.Exists(path) || _user.DosTimeOf(path) > _game.DosTimeOf(path) ? _user.SourceOf(path) : null;
        }

        public bool Exists(string path) => _game.Exists(path) || _user.Exists(path);

        public bool TryRead(string path, out byte[] data) =>
            UserSourceOf(path) != null ? _user.TryReadAllBytes(path, out data) : _game.TryReadAllBytes(path, out data);

        public IEnumerable<string> Enumerate(string prefix) =>
            _game.Enumerate(prefix).Concat(_user.Enumerate(prefix)).Distinct(StringComparer.OrdinalIgnoreCase);

        public void Dispose() => _user.Dispose();
    }

    /// <summary>The install's user maps in the order 00c8bd00 mounts them (FindFirstFile over Maps\*.h5m).</summary>
    public static List<string> UserMapFiles(string? installRoot)
    {
        if (installRoot == null || InstallPath.ResolveDirectory(installRoot, "Maps") is not { } dir) return new();
        return InstallPath.EnumerateFiles(dir, "*.h5m").Where(p => p.EndsWith(".h5m", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<Entry> Scan(PakFileSystem game, IEnumerable<string> userMaps, uint flags = CustomGameFlags)
    {
        using var fs = new Layered(game, userMaps);
        return Scan(fs, flags);
    }

    public static List<Entry> Scan(Layered fs, uint flags)
    {
        var list = new List<Entry>();
        foreach (var (bit, folder) in Folders)
        {
            if ((flags & bit) == 0) continue;
            foreach (var path in fs.Enumerate(folder).Where(p => p.EndsWith("/map-tag.xdb", StringComparison.OrdinalIgnoreCase))
                         .Order(StringComparer.OrdinalIgnoreCase))
                if (Read(fs, path, bit) is { } e && Passes(e.TeamSizes, flags))
                    list.Add(e);
        }
        return list;
    }

    /// <summary>00705800's filter on the high flag bits (00707300 = FFA: every team has at most one player).</summary>
    public static bool Passes(IReadOnlyList<int> teamSizes, uint flags)
    {
        bool ffa = teamSizes.All(t => t <= 1);
        if ((flags & (ffa ? 0x20000u : 0x10000u)) == 0) return false;
        return (flags & 0x40000u) != 0 || teamSizes.Sum() <= 4;
    }

    /// <summary>One tag (007c2ce0: dropped when it does not load or its Version is above 3).</summary>
    public static Entry? Read(Layered fs, string tagPath, int folder)
    {
        XElement root;
        try
        {
            if (!fs.TryRead(tagPath, out var bytes)) return null;
            using var ms = new MemoryStream(bytes);
            root = XDocument.Load(ms).Root!;
        }
        catch (Exception) { return null; }
        if (root.Name.LocalName != "AdvMapDescTag") return null;
        if ((Int(root, "Version") ?? 0) > 3) return null;
        string? Text(string element)
        {
            var r = XdbRef.Parse((string?)root.Element(element)?.Attribute("href"), tagPath);
            return !r.IsEmpty && fs.TryRead(r.Path, out var b) ? TextDecoding.Decode(b).Trim() : null;
        }
        var teams = root.Element("teams")?.Elements("Item").Select(i => int.TryParse(i.Value.Trim(), out var n) ? n : 0).ToList() ?? new();
        var goal = Text("MapGoal");
        bool customFlag = (string?)root.Element("CustomMapGoal") == "true";
        var goalKey = CustomMapList.GoalKey(folder, goal, customFlag);
        var desc = XdbRef.Parse((string?)root.Element("AdvMapDesc")?.Attribute("href"), tagPath);
        var mapXdb = desc.IsEmpty ? tagPath[..(tagPath.LastIndexOf('/') + 1)] + "map.xdb" : desc.Path;
        return new Entry(tagPath, mapXdb, fs.UserSourceOf(tagPath), Text("NameFileRef") ?? "", Text("DescriptionFileRef") ?? "",
            Int(root, "TileX") ?? 0, Int(root, "TileY") ?? 0, teams, goalKey, goalKey == "custom" ? goal : null, folder,
            (string?)root.Element("HasUnderground") == "true");
    }

    static int? Int(XElement root, string name) =>
        int.TryParse(root.Element(name)?.Value.Trim(), out var v) ? v : null;
}
