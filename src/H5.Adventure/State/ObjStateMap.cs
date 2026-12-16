using System.Collections;

namespace H5.Adventure.State;

/// <summary>
/// The map objects' states by object index (<see cref="AdvState.Objects"/>): a dictionary (same JSON, same order as
/// <c>Dictionary&lt;int, ObjState&gt;</c>) that can be a copy-on-write copy of another one. The AI simulates visits on
/// private copies of the state (<c>StateCopy.Of</c>); a simulation reads and writes few of the hundreds of object
/// states, so a copy made by <see cref="CowCopy"/> shares the source's <see cref="ObjState"/>s and copies one the first
/// time it hands it out — any read that returns an <see cref="ObjState"/> (indexer, <see cref="TryGetValue"/>,
/// enumeration, <see cref="Values"/>) gets the copy's own instance, so no write can reach the source. Keys, counts and
/// order need no copy. The source must not change while the copy is in use (the simulations run to the end before the
/// game goes on). <c>H5_STATECOPY_DEEP=1</c> makes <see cref="CowCopy"/> copy every state at once (the old behaviour,
/// for comparing results).
/// </summary>
public sealed class ObjStateMap : IDictionary<int, ObjState>, IReadOnlyDictionary<int, ObjState>
{
    readonly Dictionary<int, ObjState> _d;
    /// <summary>Keys whose value is still the source's instance (null: none).</summary>
    HashSet<int>? _shared;

    public ObjStateMap() => _d = new();
    ObjStateMap(Dictionary<int, ObjState> d, HashSet<int>? shared) { _d = d; _shared = shared; }

    /// <summary>Deep-copies an object state (set by StateCopy: <c>StateCopy.Copy</c>).</summary>
    public static Func<ObjState, ObjState> DeepCopy = static o => throw new InvalidOperationException("ObjStateMap.DeepCopy not set");

    static readonly bool Deep = Environment.GetEnvironmentVariable("H5_STATECOPY_DEEP") == "1";

    /// <summary>A copy that shares every state with this map until it hands one out (see the class remarks).</summary>
    public ObjStateMap CowCopy()
    {
        var d = new Dictionary<int, ObjState>(_d.Count);
        if (Deep)
        {
            foreach (var (k, v) in this) d.Add(k, v == null ? v! : DeepCopy(v));
            return new ObjStateMap(d, null);
        }
        foreach (var (k, v) in _d) d.Add(k, v);
        return new ObjStateMap(d, d.Count == 0 ? null : new HashSet<int>(d.Keys));
    }

    ObjState Own(int k, ObjState v)
    {
        if (_shared != null && _shared.Remove(k) && v != null)
        {
            v = DeepCopy(v);
            _d[k] = v;
        }
        return v!;
    }

    void OwnAll()
    {
        if (_shared == null || _shared.Count == 0) return;
        foreach (var k in _shared.ToList())
            if (_d.TryGetValue(k, out var v)) Own(k, v);
        _shared = null;
    }

    public ObjState this[int key]
    {
        get => Own(key, _d[key]);
        set { _shared?.Remove(key); _d[key] = value; }
    }

    public bool TryGetValue(int key, out ObjState value)
    {
        if (!_d.TryGetValue(key, out value!)) return false;
        value = Own(key, value);
        return true;
    }

    public ObjState? GetValueOrDefault(int key) => TryGetValue(key, out var v) ? v : null;

    /// <summary>The keys whose state matches <paramref name="test"/>, read without taking a copy of a shared state (the test
    /// must only read); a caller that then writes goes through the indexer, which hands out the copy's own instance.</summary>
    public List<int> KeysWhere(Func<ObjState, bool> test)
    {
        var keys = new List<int>();
        foreach (var (k, v) in _d) if (v != null && test(v)) keys.Add(k);
        return keys;
    }

    public int Count => _d.Count;
    public bool ContainsKey(int key) => _d.ContainsKey(key);
    public Dictionary<int, ObjState>.KeyCollection Keys => _d.Keys;
    public Dictionary<int, ObjState>.ValueCollection Values { get { OwnAll(); return _d.Values; } }

    public void Add(int key, ObjState value) { _d.Add(key, value); _shared?.Remove(key); }
    public bool TryAdd(int key, ObjState value) => _d.TryAdd(key, value);
    public bool Remove(int key) { _shared?.Remove(key); return _d.Remove(key); }
    public void Clear() { _d.Clear(); _shared = null; }

    public Dictionary<int, ObjState>.Enumerator GetEnumerator() { OwnAll(); return _d.GetEnumerator(); }

    /// <summary>
    /// The entries without making the shared states the copy's own: for a loop that only reads them. A state the loop
    /// changes must be fetched through the indexer (or <see cref="TryGetValue"/>) first.
    /// </summary>
    public ReadOnlyView ReadOnly => new(_d);

    public readonly struct ReadOnlyView(Dictionary<int, ObjState> d)
    {
        public Dictionary<int, ObjState>.Enumerator GetEnumerator() => d.GetEnumerator();
        /// <summary>A state read without taking a copy (the caller must only read it).</summary>
        public bool TryGetValue(int key, out ObjState value) => d.TryGetValue(key, out value!);
    }

    ICollection<int> IDictionary<int, ObjState>.Keys => _d.Keys;
    ICollection<ObjState> IDictionary<int, ObjState>.Values => Values;
    IEnumerable<int> IReadOnlyDictionary<int, ObjState>.Keys => _d.Keys;
    IEnumerable<ObjState> IReadOnlyDictionary<int, ObjState>.Values => Values;
    bool ICollection<KeyValuePair<int, ObjState>>.IsReadOnly => false;
    void ICollection<KeyValuePair<int, ObjState>>.Add(KeyValuePair<int, ObjState> item) => Add(item.Key, item.Value);
    bool ICollection<KeyValuePair<int, ObjState>>.Contains(KeyValuePair<int, ObjState> item) =>
        TryGetValue(item.Key, out var v) && EqualityComparer<ObjState>.Default.Equals(v, item.Value);
    void ICollection<KeyValuePair<int, ObjState>>.CopyTo(KeyValuePair<int, ObjState>[] array, int index)
    {
        OwnAll();
        ((ICollection<KeyValuePair<int, ObjState>>)_d).CopyTo(array, index);
    }
    bool ICollection<KeyValuePair<int, ObjState>>.Remove(KeyValuePair<int, ObjState> item) =>
        ((ICollection<KeyValuePair<int, ObjState>>)this).Contains(item) && Remove(item.Key);
    IEnumerator<KeyValuePair<int, ObjState>> IEnumerable<KeyValuePair<int, ObjState>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
