namespace H5.Rmg;

/// <summary>
/// Emulates the iteration order of the Nival hash_map the generator keeps zones and
/// neighbour counts in (insert 0x009106f0, rehash 0x00b62030, bucket sizes from the prime
/// table at 0x00e0c020). Keys are hashed as unsigned ints modulo the bucket count; new
/// nodes go to the head of their bucket chain; when the element count exceeds the bucket
/// count the table grows to the next prime and every chain is re-linked head-first, which
/// reverses relative order within a bucket. Iteration walks buckets in ascending order.
/// Results that depend on "first maximum" or "first zone that fits" rely on this order.
/// </summary>
public sealed class NivalHashMap<TValue>
{
    static readonly uint[] Primes =
    {
        13, 29, 53, 97, 193, 389, 769, 1543, 3079, 6151, 12289, 24593, 49157, 98317, 196613,
        393241, 786433, 1572869, 3145739, 6291469, 12582917, 25165843, 50331653, 100663319,
        201326611, 402653189, 805306457, 1610612741, 3221225473u, 4294967291u,
    };

    internal sealed class Node(uint key, TValue value)
    {
        public uint Key = key;
        public TValue Value = value;
        public Node? Next;
    }

    Node?[] _buckets;
    readonly uint _initial;
    /// <summary>Nodes of a cleared map, for its next fill (<see cref="Clear"/>).</summary>
    Node? _free;
    public int Count { get; private set; }

    /// <summary>The original constructs these with a size hint (10 → 13 buckets in the generator).</summary>
    public NivalHashMap(int sizeHint = 10) => _buckets = new Node?[_initial = LowerBoundPrime(sizeHint)];

    /// <summary>
    /// Back to the state of a newly constructed map (same size hint, so the same bucket count and iteration order) without
    /// its allocations: a map the original builds per tile in a loop is one cleared map here.
    /// </summary>
    public void Clear()
    {
        if (Count == 0 && _buckets.Length == _initial) return;
        for (int i = 0; i < _buckets.Length; i++)
            while (_buckets[i] is { } node)
            {
                _buckets[i] = node.Next;
                node.Value = default!;
                node.Next = _free;
                _free = node;
            }
        if (_buckets.Length != _initial) _buckets = new Node?[_initial];
        Count = 0;
    }

    static uint LowerBoundPrime(int n)
    {
        foreach (var p in Primes) if (p >= (uint)n) return p;
        return Primes[^1];
    }

    public bool TryGetValue(int key, out TValue value)
    {
        for (var n = _buckets[(uint)key % (uint)_buckets.Length]; n != null; n = n.Next)
            if (n.Key == (uint)key) { value = n.Value; return true; }
        value = default!;
        return false;
    }

    public bool ContainsKey(int key) => TryGetValue(key, out _);

    /// <summary>Inserts if absent (returns false when the key already existed, leaving its value).</summary>
    public bool Add(int key, TValue value)
    {
        if (ContainsKey(key)) return false;
        Reserve(Count + 1);
        uint b = (uint)key % (uint)_buckets.Length;
        if (_free is { } node)
        {
            _free = node.Next;
            node.Key = (uint)key; node.Value = value; node.Next = _buckets[b];
        }
        else node = new Node((uint)key, value) { Next = _buckets[b] };
        _buckets[b] = node;
        Count++;
        return true;
    }

    public TValue this[int key]
    {
        get => TryGetValue(key, out var v) ? v : throw new KeyNotFoundException(key.ToString());
        set
        {
            for (var n = _buckets[(uint)key % (uint)_buckets.Length]; n != null; n = n.Next)
                if (n.Key == (uint)key) { n.Value = value; return; }
            Add(key, value);
        }
    }

    /// <summary>exe 0x00b62030: grow to the next prime ≥ n when n exceeds the bucket count.</summary>
    void Reserve(int n)
    {
        int old = _buckets.Length;
        if (n <= old) return;
        uint size = LowerBoundPrime(n);
        if (size <= (uint)old) return;
        var nb = new Node?[size];
        for (int i = 0; i < old; i++)
        {
            while (_buckets[i] is { } node)
            {
                _buckets[i] = node.Next;
                uint b = node.Key % size;
                node.Next = nb[b];
                nb[b] = node;
            }
        }
        _buckets = nb;
    }

    /// <summary>Iteration order of the original (bucket index ascending, chain order within a bucket).</summary>
    public ItemsView Items() => new(this);

    /// <summary>The items in iteration order; a foreach over it allocates nothing.</summary>
    public readonly struct ItemsView(NivalHashMap<TValue> map) : IEnumerable<(int Key, TValue Value)>
    {
        public Enumerator GetEnumerator() => new(map._buckets);
        IEnumerator<(int Key, TValue Value)> IEnumerable<(int Key, TValue Value)>.GetEnumerator() => GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// Walks the bucket array the map had when the walk began, reading each chain head when its bucket is reached and
    /// each next link when the walk moves on (what the former iterator method did).
    /// </summary>
    public struct Enumerator : IEnumerator<(int Key, TValue Value)>
    {
        readonly Node?[] _buckets;
        int _bucket;
        Node? _node;
        bool _started;

        internal Enumerator(Node?[] buckets) { _buckets = buckets; _bucket = -1; }

        public bool MoveNext()
        {
            if (_started && _node != null) _node = _node.Next;
            _started = true;
            while (_node == null)
            {
                if (++_bucket >= _buckets.Length) { _bucket = _buckets.Length; return false; }
                _node = _buckets[_bucket];
            }
            return true;
        }

        public readonly (int Key, TValue Value) Current => ((int)_node!.Key, _node.Value);
        readonly object System.Collections.IEnumerator.Current => Current;
        public void Reset() => throw new NotSupportedException();
        public readonly void Dispose() { }
    }

    public IEnumerable<TValue> Values => Items().Select(i => i.Value);
}
