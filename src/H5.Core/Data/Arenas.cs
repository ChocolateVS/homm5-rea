using System.Xml.Linq;
using H5.Core.Xdb;

namespace H5.Core.Data;

/// <summary>One combat obstacle (ArenaObjects/_(ArenaObstacle)/**): model and footprint in grid tiles.</summary>
public sealed class ArenaObstacleDef
{
    /// <summary>Pak path of the ArenaObstacle xdb (identifies the obstacle for the client).</summary>
    public string Path = "";
    public string? ModelPath;
    /// <summary>Blocked tiles relative to the anchor (for fixed groups: absolute internal-grid cells).</summary>
    public List<(int X, int Y)> Tiles = new();
}

/// <summary>ArenaObstaclesGroup: candidate obstacles for random placement, or a fixed layout.</summary>
public sealed class ArenaObstacleGroupDef
{
    public string Path = "";
    public bool FixedObstacles;
    public List<ArenaObstacleDef> Obstacles = new();
}

/// <summary>A combat arena scene (an AdventureFlybyScene: Scenes/CombatArenas/*.xdb, or one the arena table names elsewhere).</summary>
public sealed class CombatArenaDef
{
    /// <summary>Arena key: the scene name for Scenes/CombatArenas ("Grass_Big_01"), else <see cref="CombatArenaTable.KeyOf"/>.</summary>
    public string Name = "";
    public string ScenePath = "";
    public ArenaObstacleGroupDef? Obstacles;
    /// <summary>The cell points of the standard 12×10 field (bordered 16×12) on this scene; null without terrain.</summary>
    public ArenaCellHeights? Heights;
}

internal static class ArenaLoader
{
    public const string ScenesDir = "Scenes/CombatArenas/";

    public static Dictionary<string, CombatArenaDef> Load(XdbLoader x)
    {
        var result = new Dictionary<string, CombatArenaDef>(StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<string, ArenaObstacleGroupDef>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in x.FileSystem.Enumerate(ScenesDir).Where(p => p.EndsWith(".xdb", StringComparison.OrdinalIgnoreCase)).Order())
        {
            var root = x.Load(path).Root;
            if (root == null || root.Name.LocalName != "AdventureFlybyScene") continue;
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            result[name] = Read(x, root, path, name, groups);
        }
        // The arena table also names scenes outside Scenes/CombatArenas (GameMechanics/CombatArenaTypes/Orkish_Medium1.xdb,
        // …) and inline scenes; those are added under their table key (see CombatArenaTable.KeyOf).
        if (x.FileSystem.Exists(CombatArenaTable.Path))
            foreach (var (key, scene, file) in CombatArenaTable.SceneEntries(x))
                if (!result.ContainsKey(key)) result[key] = Read(x, scene, file, key, groups);
        return result;
    }

    static CombatArenaDef Read(XdbLoader x, XElement root, string path, string name, Dictionary<string, ArenaObstacleGroupDef> groups)
    {
        var arena = new CombatArenaDef { Name = name, ScenePath = path };
        var groupRef = root.Element("ObstaclesGroup");
        var href = (string?)groupRef?.Attribute("href");
        if (!string.IsNullOrEmpty(href))
        {
            if (href.StartsWith("#n:inline"))
            {
                var inline = groupRef!.Elements().FirstOrDefault();
                if (inline != null) arena.Obstacles = ReadGroup(x, inline, path, name + "#inline");
            }
            else
            {
                var r = XdbRef.Parse(href, path);
                if (!groups.TryGetValue(r.Path, out var g) && x.FileSystem.Exists(r.Path))
                {
                    g = ReadGroup(x, x.Load(r.Path).Root!, r.Path, r.Path);
                    groups[r.Path] = g;
                }
                arena.Obstacles = g;
            }
        }
        arena.Heights = ArenaTerrainSampler.ForScene(x, root, path, 16, 12);
        return arena;
    }

    static ArenaObstacleGroupDef ReadGroup(XdbLoader x, XElement e, string file, string id)
    {
        var g = new ArenaObstacleGroupDef { Path = id, FixedObstacles = e.Str("FixedObstacles") == "true" };
        foreach (var item in e.Element("links")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            var obj = x.Resolve(item, file);
            if (obj == null) continue;
            var href = (string?)item.Attribute("href") ?? "";
            var objPath = href.StartsWith("#") || href.Length == 0 ? file : XdbRef.Parse(href, file).Path;
            var def = new ArenaObstacleDef { Path = objPath };
            var model = obj.Href("Model");
            if (!string.IsNullOrEmpty(model)) def.ModelPath = XdbRef.Parse(model, objPath).Path;
            foreach (var t in obj.Element("blockedTiles")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                def.Tiles.Add((t.Int("x"), t.Int("y")));
            g.Obstacles.Add(def);
        }
        return g;
    }
}

/// <summary>
/// GameMechanics/CombatArenaTypes/CombatArenaTypes.xdb — the table the original picks combat arenas
/// from (exe FUN_008547a0, NDb::SCombatArenaTypes): per terrain type (0 dirt, 1 grass, 2 sand, 3 snow,
/// 4 lava, 5 subterranean, 6 water, 7 dwarven, 8–9 orcish) small/average/large lists of new,
/// water-side and deep-water arenas. Every entry is kept under its arena key (<see cref="KeyOf"/>): the scene name for a
/// Scenes/CombatArenas scene, the pak path for a scene elsewhere (GameMechanics/CombatArenaTypes/Orkish_Medium1.xdb, …;
/// several of those share a name with a Scenes/CombatArenas scene), and "CombatArenaTypes.xdb#terrain/size/list/index"
/// for an inline scene. <see cref="GameDatabase.Arenas"/> holds all of them. Null entries are skipped (00856a80 counts
/// only the non-null ones).
/// </summary>
public sealed class CombatArenaTable
{
    public const string Path = "GameMechanics/CombatArenaTypes/CombatArenaTypes.xdb";
    public const int TerrainDirt = 0, TerrainGrass = 1, TerrainSand = 2, TerrainSnow = 3, TerrainLava = 4,
        TerrainSubterranean = 5, TerrainWater = 6;

    public enum Size { Small, Average, Large }
    public enum Kind { New, Water, DeepWater }

    readonly List<Dictionary<(Size, Kind), List<string>>> _terrains = new();

    public int TerrainCount => _terrains.Count;

    public IReadOnlyList<string> Arenas(int terrain, Size size, Kind kind = Kind.New) =>
        terrain >= 0 && terrain < _terrains.Count && _terrains[terrain].TryGetValue((size, kind), out var l) ? l : Array.Empty<string>();

    /// <summary>The size's list, falling back to "average" when a terrain defines none for that size (grass, snow, …).</summary>
    public IReadOnlyList<string> ForBattle(int terrain, Size size = Size.Average, Kind kind = Kind.New)
    {
        var l = Arenas(terrain, size, kind);
        return l.Count > 0 ? l : Arenas(terrain, Size.Average, kind);
    }

    static readonly (Size Size, string Name)[] SizeNames = { (Size.Small, "small"), (Size.Average, "average"), (Size.Large, "large") };
    static readonly (Kind Kind, string Name)[] KindNames = { (Kind.New, "newArenas"), (Kind.Water, "waterArenas"), (Kind.DeepWater, "deepWaterArenas") };

    /// <summary>
    /// The arena key of a table entry (null for a null entry or a missing file): a Scenes/CombatArenas scene by its file name
    /// as stored there, another scene file by its pak path, an inline scene by "&lt;table path&gt;#terrain/size/list/index".
    /// </summary>
    public static string? KeyOf(XdbLoader x, XElement item, int terrain, string sizeName, string kindName, int index) =>
        Locate(x, item, terrain, sizeName, kindName, index)?.Key;

    static (string Key, XElement Scene, string File)? Locate(XdbLoader x, XElement item, int terrain, string sizeName, string kindName, int index)
    {
        var href = (string?)item.Attribute("href");
        if (string.IsNullOrEmpty(href)) return null;
        if (href.StartsWith("#n:inline"))
        {
            var scene = item.Element("AdventureFlybyScene");
            return scene == null ? null : ($"{Path}#{terrain}/{sizeName}/{kindName}/{index}", scene, Path);
        }
        var r = XdbRef.Parse(href, Path);
        if (!x.FileSystem.Exists(r.Path)) return null;
        var root = x.Load(r.Path).Root;
        if (root == null || root.Name.LocalName != "AdventureFlybyScene") return null;
        var inScenes = r.Path.StartsWith(ArenaLoader.ScenesDir, StringComparison.OrdinalIgnoreCase)
            && r.Path.IndexOf('/', ArenaLoader.ScenesDir.Length) < 0;
        return (inScenes ? CanonicalSceneName(x, r.Path) : r.Path, root, r.Path);
    }

    /// <summary>The file name a Scenes/CombatArenas scene is listed under (table hrefs differ in case: Subterra_big_02).</summary>
    static string CanonicalSceneName(XdbLoader x, string path)
    {
        foreach (var p in x.FileSystem.Enumerate(ArenaLoader.ScenesDir))
            if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return System.IO.Path.GetFileNameWithoutExtension(p);
        return System.IO.Path.GetFileNameWithoutExtension(path);
    }

    static IEnumerable<(int Terrain, string Size, string Kind, int Index, XElement Item)> Items(XdbLoader x)
    {
        var root = x.Load(Path).Root!;
        int terrain = 0;
        foreach (var t in root.Element("arenas")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            foreach (var (_, sizeName) in SizeNames)
            foreach (var (_, kindName) in KindNames)
            {
                int i = 0;
                foreach (var e in t.Element(sizeName)?.Element(kindName)?.Elements("Item") ?? Enumerable.Empty<XElement>())
                    yield return (terrain, sizeName, kindName, i++, e);
            }
            terrain++;
        }
    }

    /// <summary>Every scene the table names, with its arena key, its scene element and the file its hrefs resolve against.</summary>
    internal static IEnumerable<(string Key, XElement Scene, string File)> SceneEntries(XdbLoader x)
    {
        foreach (var (terrain, size, kind, index, item) in Items(x))
            if (Locate(x, item, terrain, size, kind, index) is { } l) yield return l;
    }

    /// <summary>The inline scene element an inline arena key names (null for any other key).</summary>
    public static XElement? InlineScene(XElement tableRoot, string key)
    {
        if (!key.StartsWith(Path + "#", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = key[(Path.Length + 1)..].Split('/');
        if (parts.Length != 4 || !int.TryParse(parts[0], out var terrain) || !int.TryParse(parts[3], out var index)) return null;
        var t = tableRoot.Element("arenas")?.Elements("Item").ElementAtOrDefault(terrain);
        return t?.Element(parts[1])?.Element(parts[2])?.Elements("Item").ElementAtOrDefault(index)?.Element("AdventureFlybyScene");
    }

    internal static CombatArenaTable Load(XdbLoader x)
    {
        var t = new CombatArenaTable();
        if (!x.FileSystem.Exists(Path)) return t;
        int count = x.Load(Path).Root!.Element("arenas")?.Elements("Item").Count() ?? 0;
        for (int i = 0; i < count; i++)
        {
            var d = new Dictionary<(Size, Kind), List<string>>();
            foreach (var (size, _) in SizeNames) foreach (var (kind, _) in KindNames) d[(size, kind)] = new List<string>();
            t._terrains.Add(d);
        }
        foreach (var (terrain, sizeName, kindName, index, item) in Items(x))
        {
            if (KeyOf(x, item, terrain, sizeName, kindName, index) is not { } key) continue;
            var sz = SizeNames.First(n => n.Name == sizeName).Size;
            var k = KindNames.First(n => n.Name == kindName).Kind;
            t._terrains[terrain][(sz, k)].Add(key);
        }
        return t;
    }
}
