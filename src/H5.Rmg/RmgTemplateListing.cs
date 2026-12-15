namespace H5.Rmg;

/// <summary>
/// The order in which the exe lists the files of a resource folder, which is the order of the RMG screen's template
/// list (0x0090c880 → 0x00910b30 → 0x009b1000 → IDb vf 0x24 = 0x00c6d200, which keeps the listing order and drops
/// files that do not load). The IDb's file system (+0x70, global 0x00fd63c4) is an NVFS::CCombinerVFS (vtable
/// 0x00e90ec4); its listing vf 0x28 = 0x00b24fe0 asks its children from the last to the first and puts every
/// returned path into a fresh string hash map (0x0049a950, size hint 10), then returns that map's paths in bucket
/// order. Each child (the data folder's archives, vtable 0x00e66500, built by 0x009e0560; the user archives of
/// 0x00c8bd00 — Maps, DuelPresets, UserCampaigns, UserMODs — appended as the last child) keeps every archive entry
/// that is not a folder and not empty in one string hash map (0x009df790 → 0x009e1ac0 / 0x009e1880, size hint 10,
/// mounted in folder order; an entry already present only swaps its value, 0x009def50), and its listing vf 0x28 =
/// 0x009e02b0 returns the keys under the folder in bucket order. The hash maps: hash 0x009eae90 h = h·5 + c over the
/// bytes through the table 0x01000d48 (built at 0x00dce640: '\' → '/', A..Z → a..z, read as a signed char), bucket
/// = h mod the bucket count; a new key goes to the head of its chain; before an insert that would make the count
/// exceed the buckets, the table grows to the first prime of 0x00cef2a0 not below count + 1 and relinks every chain
/// head-first in ascending bucket order (0x009e0d60).
/// </summary>
public static class RmgTemplateListing
{
    static readonly uint[] Primes =
    {
        13, 29, 53, 97, 193, 389, 769, 1543, 3079, 6151, 12289, 24593, 49157, 98317, 196613,
        393241, 786433, 1572869, 3145739, 6291469, 12582917, 25165843, 50331653, 100663319,
        201326611, 402653189, 805306457, 1610612741, 3221225473u, 4294967291u,
    };

    static uint LowerBoundPrime(int n)
    {
        foreach (var p in Primes) if (p >= (uint)n) return p;
        return Primes[^1];
    }

    /// <summary>The table of 0x00dce640: '\' and '/' are one, ASCII letters fold to lower case, bytes ≥ 0x80 as they are.</summary>
    static byte Fold(char c)
    {
        byte b = (byte)c;
        if (b == (byte)'\\') return (byte)'/';
        return b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 0x20) : b;
    }

    /// <summary>0x009eae90: h = h·5 + (signed char)table[byte].</summary>
    public static uint Hash(string key)
    {
        uint h = 0;
        foreach (char c in key) unchecked { h = h * 5 + (uint)(sbyte)Fold(c); }
        return h;
    }

    static bool Same(string a, string b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (Fold(a[i]) != Fold(b[i])) return false;
        return true;
    }

    sealed class FoldComparer : IEqualityComparer<string>
    {
        public static readonly FoldComparer Instance = new();
        public bool Equals(string? a, string? b) => Same(a!, b!);
        public int GetHashCode(string s) => (int)Hash(s);
    }

    /// <summary>The string hash map of the exe, kept only for its iteration order.</summary>
    sealed class OrderMap
    {
        readonly List<string> _keys = new();
        readonly List<int> _next = new();
        readonly Dictionary<string, int> _index = new(FoldComparer.Instance);
        int[] _heads;

        public OrderMap(int sizeHint) => _heads = Empty((int)LowerBoundPrime(sizeHint));

        static int[] Empty(int n) { var a = new int[n]; Array.Fill(a, -1); return a; }

        public void Add(string key)
        {
            if (_index.ContainsKey(key)) return;
            int count = _keys.Count;
            if (count + 1 > _heads.Length)
            {
                int n = (int)LowerBoundPrime(count + 1);
                if (n > _heads.Length)
                {
                    var heads = Empty(n);
                    for (int b = 0; b < _heads.Length; b++)
                        while (_heads[b] >= 0)
                        {
                            int node = _heads[b];
                            _heads[b] = _next[node];
                            int nb = (int)(Hash(_keys[node]) % (uint)n);
                            _next[node] = heads[nb];
                            heads[nb] = node;
                        }
                    _heads = heads;
                }
            }
            int bucket = (int)(Hash(key) % (uint)_heads.Length);
            _keys.Add(key);
            _next.Add(_heads[bucket]);
            _heads[bucket] = count;
            _index[key] = count;
        }

        public IEnumerable<string> Keys()
        {
            foreach (int head in _heads)
                for (int node = head; node >= 0; node = _next[node])
                    yield return _keys[node];
        }
    }

    /// <summary>
    /// The paths under <paramref name="folder"/> as the combiner lists them. <paramref name="children"/>: each child file
    /// system's archive entries (non-folder, non-empty) in mount order, children in the combiner's order.
    /// </summary>
    public static List<string> List(IReadOnlyList<IEnumerable<string>> children, string folder)
    {
        // 0x009e02b0: a key longer than the folder whose first characters are the folder's (no separator test).
        var prefix = folder;
        var combined = new OrderMap(10);
        for (int c = children.Count - 1; c >= 0; c--)
        {
            var child = new OrderMap(10);
            foreach (var key in children[c]) child.Add(key);
            foreach (var key in child.Keys())
                if (key.Length > prefix.Length && Same(key[..prefix.Length], prefix)) combined.Add(key);
        }
        return combined.Keys().ToList();
    }

    /// <summary>
    /// <see cref="List"/> over a mounted file system: the .pak archives are the data folder's child, the others (user
    /// maps, campaigns, mods) the user archives' child after it. Paths come back with '/' and without a leading one.
    /// </summary>
    public static List<string> List(H5.Core.IO.PakFileSystem fs, string folder)
    {
        static IEnumerable<string> Entries(IEnumerable<H5.Core.IO.PakArchive> archives) =>
            archives.SelectMany(a => a.Entries).Where(e => !e.Name.EndsWith('/') && e.Size > 0).Select(e => H5.Core.IO.PakFileSystem.Normalize(e.Name));
        bool IsData(H5.Core.IO.PakArchive a) => a.FilePath.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
        return List(new[] { Entries(fs.Archives.Where(IsData)), Entries(fs.Archives.Where(a => !IsData(a))) }, folder);
    }
}
