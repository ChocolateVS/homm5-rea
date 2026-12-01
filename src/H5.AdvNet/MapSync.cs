using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using H5.Adventure.Map;

namespace H5.AdvNet;

/// <summary>
/// Keeps the clients' static map (map objects and blocked tiles) identical to the host's. The host's map changes
/// after the load: the game start resolves random towns and dwellings, map scripts create, move, rotate, remove and
/// replace objects (AdventureScripting), monsters spawn. Clients only receive the view of the state, so the host
/// sends what changed on its map with each update: per object the fields that differ from what the clients have
/// (whole objects for new ones), and the tiles whose blocked flags changed. The first delta is against the map as
/// loaded, which every client loads too (checked by <see cref="MapHash"/>).
/// <para>Update payload field <c>"map"</c>: {"objects":[{"i":index,"f":{field:value…}}…], "tiles":[[floor, tile, flags]…]}
/// (flags: 1 blocked, 2 object-blocked).</para>
/// </summary>
public sealed class MapSyncSender
{
    readonly AdvMap _map;
    readonly MapBaseline _loaded;
    readonly List<string> _sent;
    /// <summary>Per object: <see cref="MapSync.QuickHash"/> when it was last sent (only objects whose hash moved are serialised again).</summary>
    readonly List<int> _quick;
    readonly bool[][] _blocked, _objectBlocked;

    /// <summary>Takes the baseline: <paramref name="map"/> as freshly loaded, before the game touches it.</summary>
    public MapSyncSender(AdvMap map)
    {
        _map = map;
        _loaded = new MapBaseline(map);
        _sent = _loaded.Objects.ToList();
        _quick = map.Objects.Select(MapSync.QuickHash).ToList();
        _blocked = _loaded.Blocked.Select(b => (bool[])b.Clone()).ToArray();
        _objectBlocked = _loaded.ObjectBlocked.Select(b => (bool[])b.Clone()).ToArray();
    }

    /// <summary>
    /// The whole map against the map as loaded, for a client that rebuilds its copy (in-place resync): <c>"reset"</c>
    /// makes the client put its map back to its own fresh load first. Call after <see cref="Delta"/>.
    /// </summary>
    public JsonObject Full()
    {
        var objects = new JsonArray();
        for (int i = 0; i < _sent.Count; i++)
            if (i >= _loaded.Objects.Count || _sent[i] != _loaded.Objects[i])
                objects.Add(new JsonObject { ["i"] = i, ["f"] = MapSync.FieldDiff(i < _loaded.Objects.Count ? _loaded.Objects[i] : MapSync.Empty, _sent[i]) });
        var tiles = new JsonArray();
        for (int fl = 0; fl < _blocked.Length && fl < _loaded.Blocked.Length; fl++)
        {
            bool[] b = _blocked[fl], ob = _objectBlocked[fl], lb = _loaded.Blocked[fl], lob = _loaded.ObjectBlocked[fl];
            for (int t = 0; t < Math.Max(b.Length, ob.Length); t++)
            {
                bool nb = t < b.Length && b[t], nob = t < ob.Length && ob[t];
                if (nb != (t < lb.Length && lb[t]) || nob != (t < lob.Length && lob[t]))
                    tiles.Add(new JsonArray(fl, t, (nb ? 1 : 0) | (nob ? 2 : 0)));
            }
        }
        return new JsonObject { ["reset"] = true, ["objects"] = objects, ["tiles"] = tiles };
    }

    /// <summary>What changed on the map since the last call (null when nothing did).</summary>
    public JsonObject? Delta()
    {
        JsonArray? objects = null, tiles = null;
        for (int i = 0; i < _map.Objects.Count; i++)
        {
            int quick = MapSync.QuickHash(_map.Objects[i]);
            if (i < _quick.Count && quick == _quick[i]) continue;
            if (i < _quick.Count) _quick[i] = quick; else _quick.Add(quick);
            var json = MapSync.Serialize(_map.Objects[i]);
            if (i < _sent.Count && json == _sent[i]) continue;
            var fields = MapSync.FieldDiff(i < _sent.Count ? _sent[i] : MapSync.Empty, json);
            if (i < _sent.Count) _sent[i] = json; else _sent.Add(json);
            (objects ??= new JsonArray()).Add(new JsonObject { ["i"] = i, ["f"] = fields });
        }
        for (int fl = 0; fl < _map.Floors.Length && fl < _blocked.Length; fl++)
        {
            if (_map.Floors[fl] is not { } f) continue;
            bool[] b = _blocked[fl], ob = _objectBlocked[fl];
            if (f.Blocked.AsSpan().SequenceEqual(b) && f.ObjectBlocked.AsSpan().SequenceEqual(ob)) continue;
            int n = Math.Max(f.Blocked.Length, f.ObjectBlocked.Length);
            if (b.Length != f.Blocked.Length) Array.Resize(ref _blocked[fl], f.Blocked.Length);
            if (ob.Length != f.ObjectBlocked.Length) Array.Resize(ref _objectBlocked[fl], f.ObjectBlocked.Length);
            b = _blocked[fl];
            ob = _objectBlocked[fl];
            for (int t = 0; t < n; t++)
            {
                bool nb = t < f.Blocked.Length && f.Blocked[t], nob = t < f.ObjectBlocked.Length && f.ObjectBlocked[t];
                bool pb = t < b.Length && b[t], pob = t < ob.Length && ob[t];
                if (nb == pb && nob == pob) continue;
                if (t < b.Length) b[t] = nb;
                if (t < ob.Length) ob[t] = nob;
                (tiles ??= new JsonArray()).Add(new JsonArray(fl, t, (nb ? 1 : 0) | (nob ? 2 : 0)));
            }
        }
        if (objects == null && tiles == null) return null;
        var d = new JsonObject();
        if (objects != null) d["objects"] = objects;
        if (tiles != null) d["tiles"] = tiles;
        return d;
    }
}

/// <summary>A map's objects (as <see cref="MapSync.Serialize"/>d) and blocked tiles at one moment.</summary>
public sealed class MapBaseline
{
    public readonly List<string> Objects;
    public readonly bool[][] Blocked, ObjectBlocked;

    public MapBaseline(AdvMap map)
    {
        Objects = map.Objects.Select(MapSync.Serialize).ToList();
        Blocked = map.Floors.Select(f => (bool[])(f?.Blocked.Clone() ?? Array.Empty<bool>())).ToArray();
        ObjectBlocked = map.Floors.Select(f => (bool[])(f?.ObjectBlocked.Clone() ?? Array.Empty<bool>())).ToArray();
    }

    /// <summary>Puts <paramref name="game"/>'s map back to this baseline (objects added since are dropped).</summary>
    public void Restore(H5.Adventure.Engine.Adventure game)
    {
        var map = game.Map;
        if (map.Objects.Count > Objects.Count) map.Objects.RemoveRange(Objects.Count, map.Objects.Count - Objects.Count);
        for (int i = 0; i < map.Objects.Count; i++)
        {
            var now = MapSync.Serialize(map.Objects[i]);
            if (now != Objects[i]) MapSync.SetFields(game, map.Objects[i], i, MapSync.FieldDiff(now, Objects[i]));
        }
        for (int fl = 0; fl < map.Floors.Length && fl < Blocked.Length; fl++)
            if (map.Floors[fl] is { } f)
            {
                Array.Copy(Blocked[fl], f.Blocked, Math.Min(Blocked[fl].Length, f.Blocked.Length));
                Array.Copy(ObjectBlocked[fl], f.ObjectBlocked, Math.Min(ObjectBlocked[fl].Length, f.ObjectBlocked.Length));
            }
        game.MapObjectsChanged();
    }
}

public static class MapSync
{
    /// <summary>A map object's fields as JSON (public fields only; the shareds are named by their paths).</summary>
    static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { FieldsOnly } },
    };

    static void FieldsOnly(JsonTypeInfo ti)
    {
        if (ti.Type != typeof(MapObject)) return;
        for (int i = ti.Properties.Count - 1; i >= 0; i--)
        {
            var p = ti.Properties[i];
            if (p.AttributeProvider is not FieldInfo || p.PropertyType == typeof(SharedDef)) ti.Properties.RemoveAt(i);
        }
    }

    static readonly Dictionary<string, FieldInfo> Fields = typeof(MapObject)
        .GetFields(BindingFlags.Public | BindingFlags.Instance)
        .Where(f => f.FieldType != typeof(SharedDef)).ToDictionary(f => f.Name);

    public static string Serialize(MapObject o) => JsonSerializer.Serialize(o, Json);

    /// <summary>
    /// A cheap hash of the fields the game changes on a placed map object (position, rotation, shareds, names, owner,
    /// monster mood / courage and stack, random resolution, dwelling creatures, guards, buildings), so an update does
    /// not serialise every object. A change elsewhere is only sent with the object's next change here; the soak
    /// compares whole objects (<see cref="Fingerprint"/>) to catch such fields.
    /// </summary>
    public static int QuickHash(MapObject o)
    {
        var h = new HashCode();
        h.Add(o.Pos); h.Add(o.RawX); h.Add(o.RawY); h.Add(o.Rot); h.Add(o.Kind); h.Add(o.Tag); h.Add(o.Name); h.Add(o.Uid);
        h.Add(o.SharedPath); h.Add(o.PlacedSharedPath); h.Add(o.PlacedTownType); h.Add(o.Owner); h.Add(o.Mood); h.Add(o.Courage);
        h.Add(o.Creature); h.Add(o.Amount); h.Add(o.Amount2); h.Add(o.CustomAmount); h.Add(o.ScriptCreated); h.Add(o.ArtifactId); h.Add(o.SpellId);
        h.Add(o.TownType); h.Add(o.Specialization); h.Add(o.DwellingTier); h.Add(o.MessageText); h.Add(o.Guards.Count);
        foreach (var g in o.Guards) { h.Add(g.Creature); h.Add(g.Count); }
        h.Add(o.Buildings.Count); h.Add(o.Props.Count); h.Add(o.TreasureAmount);
        foreach (var b in o.CreaturesEnabled) h.Add(b);
        return h.ToHashCode();
    }
    internal static readonly string Empty = Serialize(new MapObject());

    /// <summary>The top-level fields of <paramref name="to"/> that differ from <paramref name="from"/>.</summary>
    internal static JsonObject FieldDiff(string from, string to)
    {
        var a = JsonNode.Parse(from)!.AsObject();
        var b = JsonNode.Parse(to)!.AsObject();
        var d = new JsonObject();
        foreach (var (k, v) in b)
            if (!a.TryGetPropertyValue(k, out var old) || !JsonNode.DeepEquals(old, v)) d[k] = v?.DeepClone();
        return d;
    }

    /// <summary>
    /// Applies a host's map delta to a client's game (after its view of the state was updated). New objects are
    /// appended in index order; the object lookups are rebuilt.
    /// </summary>
    public static void Apply(H5.Adventure.Engine.Adventure game, JsonObject delta, MapBaseline? loaded = null)
    {
        var map = game.Map;
        if ((bool?)delta["reset"] == true)
            (loaded ?? throw new InvalidDataException("a map reset needs the map as loaded")).Restore(game);
        if (delta["objects"] is JsonArray objects)
            foreach (var n in objects)
            {
                int i = (int)n!["i"]!;
                if (i > map.Objects.Count) throw new InvalidDataException($"map object {i} arrives before {map.Objects.Count}");
                MapObject o;
                if (i == map.Objects.Count) { o = new MapObject(); map.Objects.Add(o); }
                else o = map.Objects[i];
                SetFields(game, o, i, n["f"]!.AsObject());
            }
        if (delta["tiles"] is JsonArray tiles)
            foreach (var n in tiles)
            {
                var t = n!.AsArray();
                if (map.Floor((int)t[0]!) is not { } f) continue;
                int idx = (int)t[1]!, flags = (int)t[2]!;
                if (idx < f.Blocked.Length) f.Blocked[idx] = (flags & 1) != 0;
                if (idx < f.ObjectBlocked.Length) f.ObjectBlocked[idx] = (flags & 2) != 0;
            }
        game.MapObjectsChanged();
    }

    internal static void SetFields(H5.Adventure.Engine.Adventure game, MapObject o, int index, JsonObject fields)
    {
        foreach (var (k, v) in fields)
            if (Fields.TryGetValue(k, out var f))
                f.SetValue(o, v == null ? null : JsonSerializer.Deserialize(v, f.FieldType, Json));
        o.Index = index;
        if (fields.ContainsKey(nameof(MapObject.SharedPath)))
            o.Shared = o.SharedPath.Length > 0 ? game.Db.Catalog.Get(o.SharedPath) : SharedDef.Empty;
        if (fields.ContainsKey(nameof(MapObject.PlacedSharedPath)))
            o.PlacedShared = o.PlacedSharedPath is { Length: > 0 } pp ? game.Db.Catalog.Get(pp) : null;
    }

    /// <summary>Fingerprint of a map's objects and blocked tiles (the soak compares host and clients with it).</summary>
    public static string Fingerprint(AdvMap map)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var o in map.Objects) { sha.AppendData(Encoding.UTF8.GetBytes(Serialize(o))); sha.AppendData("\n"u8); }
        foreach (var f in map.Floors)
        {
            if (f == null) { sha.AppendData("-"u8); continue; }
            sha.AppendData(f.Blocked.Select(b => b ? (byte)1 : (byte)0).ToArray());
            sha.AppendData(f.ObjectBlocked.Select(b => b ? (byte)1 : (byte)0).ToArray());
        }
        return Convert.ToHexString(sha.GetHashAndReset(), 0, 8);
    }
}
