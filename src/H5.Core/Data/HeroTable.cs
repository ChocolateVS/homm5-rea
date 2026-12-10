namespace H5.Core.Data;

/// <summary>
/// The shared heroes of ONE game: the database's (the archives' catalogue and RPGRoot's HEROES_ANY group) plus the ones
/// only this game's map defines — campaign and map heroes whose shared file the catalogue scan does not pick up
/// (MapObjects/Stronghold/Gottai.xdb, a file inside a user map's archive) and SiegeTown's record heroes.
///
/// The exe has no process-wide hero list either: a shared hero is a resource (NDb::SAdvMapHeroShared, loaded by its
/// reference through the resource system 004a5020), and the heroes of a game are the world's heroes pool (vtable
/// 00e9659c): the pool build 00ce8220 creates a hero object (009aafa0) for every shared of the map's AvailableHeroes /
/// HEROES_ANY that the pool does not hold yet (vf 0x14 = 00ce7cc0 → vf 0x10 = 00ce8500 → the hash table 00cf0e30 keyed
/// by the shared resource's id at +0xc), and the map's own heroes join it when their objects are built (vf 0 =
/// 00ce8570, same key from hero vf 0x250). A new world starts a new pool, so what one map defined never reaches the
/// next game — which the port's former habit of adding map heroes to <see cref="GameDatabase.Heroes"/> broke: the
/// second game of a process (menu → another map; a server's next game) saw the first one's heroes.
///
/// Lookups by id answer with the map's own hero first: a campaign variant that reuses a stock InternalName
/// (RedHeaven07_Orlando is "Orlando") IS that game's hero of the name. <see cref="Values"/> lists every id once: the
/// database's heroes in the database's order (the stock definitions, as the HEROES_ANY lists the exe draws from name
/// them), then the map's heroes with ids the database does not have, in the order the map defined them.
/// GAP: the exe keys the pool by the shared resource, so the stock twin of a same-named variant is a hero of its own
/// there; here the two share the id (HeroState.DefId is the InternalName).
/// </summary>
public sealed class HeroTable
{
    static readonly Dictionary<string, HeroDef> NoHeroes = new();
    readonly GameDatabase? _db;
    readonly Dictionary<string, HeroDef> _own = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, HeroDef> _ownByPath = new(StringComparer.OrdinalIgnoreCase);
    readonly List<HeroDef> _ownList = new();

    /// <summary><paramref name="db"/> null: a game without a database (unit tests of rules that need none).</summary>
    public HeroTable(GameDatabase? db, IEnumerable<HeroDef>? own = null)
    {
        _db = db;
        if (own != null) foreach (var h in own) Add(h);
    }

    /// <summary>The heroes this game has beyond the database's, in the order they were defined.</summary>
    public IReadOnlyList<HeroDef> Own => _ownList;

    /// <summary>Defines a hero of this game only (no-op for a path already defined). The first of an id answers lookups.</summary>
    public HeroDef Add(HeroDef def)
    {
        if (_ownByPath.TryGetValue(def.SourcePath, out var known)) return known;
        _ownByPath[def.SourcePath] = def;
        _ownList.Add(def);
        _own.TryAdd(def.Id, def);
        return def;
    }

    /// <summary>The shared hero of an archive path: this game's own, else the database's.</summary>
    public HeroDef? ByPath(string sharedPath)
    {
        var path = H5.Core.IO.PakFileSystem.Normalize(sharedPath);
        return _ownByPath.TryGetValue(path, out var h) ? h : _db?.HeroByPath(path);
    }

    public bool TryGetValue(string id, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out HeroDef def) =>
        _own.TryGetValue(id, out def) || Db.TryGetValue(id, out def);

    public bool ContainsKey(string id) => _own.ContainsKey(id) || Db.ContainsKey(id);

    public HeroDef? GetValueOrDefault(string id) => TryGetValue(id, out var d) ? d : null;

    public HeroDef this[string id] => TryGetValue(id, out var d) ? d : throw new KeyNotFoundException($"hero '{id}'");

    Dictionary<string, HeroDef> Db => _db?.Heroes ?? NoHeroes;

    public int Count => Db.Count + _ownList.Count(h => !Db.ContainsKey(h.Id) && ReferenceEquals(_own[h.Id], h));

    public IEnumerable<HeroDef> Values
    {
        get
        {
            foreach (var h in Db.Values) yield return h;
            foreach (var h in _ownList)
                if (!Db.ContainsKey(h.Id) && ReferenceEquals(_own[h.Id], h)) yield return h;
        }
    }
}
