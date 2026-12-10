using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>
/// A hash of everything reachable from a <see cref="GameDatabase"/> (fields, lists, dictionaries, xml): the database is
/// loaded once and shared by every battle of the process (the tests' classes in parallel, a server's rooms), so nothing
/// may change it after loading.
/// </summary>
public static class DatabaseFingerprint
{
    static readonly Dictionary<Type, FieldInfo[]> Fields = new();

    public static ulong Of(GameDatabase db)
    {
        ulong h = 14695981039346656037UL;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Walk(db, ref h, seen);
        return h;
    }

    /// <summary>Per top-level member of the database, to name what changed.</summary>
    public static Dictionary<string, ulong> Parts(GameDatabase db)
    {
        var parts = new Dictionary<string, ulong>();
        foreach (var fi in FieldsOf(typeof(GameDatabase)))
        {
            ulong h = 14695981039346656037UL;
            Walk(fi.GetValue(db), ref h, new HashSet<object>(ReferenceEqualityComparer.Instance) { db });
            parts[fi.Name] = h;
        }
        return parts;
    }

    static void Mix(ref ulong h, ulong v) { h ^= v; h *= 1099511628211UL; }
    static void Mix(ref ulong h, string s) { foreach (char c in s) Mix(ref h, c); Mix(ref h, 0xFFFFUL); }

    static FieldInfo[] FieldsOf(Type t)
    {
        lock (Fields)
        {
            if (Fields.TryGetValue(t, out var f)) return f;
            var all = new List<FieldInfo>();
            for (var c = t; c != null && c != typeof(object); c = c.BaseType)
                all.AddRange(c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
            return Fields[t] = all.OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
        }
    }

    static void Walk(object? o, ref ulong h, HashSet<object> seen)
    {
        if (o == null) { Mix(ref h, 0xA0UL); return; }
        var t = o.GetType();
        if (o is string s) { Mix(ref h, s); return; }
        if (t.IsPrimitive || t.IsEnum || o is decimal) { Mix(ref h, Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture)!); return; }
        if (o is XNode xn) { Mix(ref h, xn.ToString(SaveOptions.DisableFormatting)); return; }
        if (!t.IsValueType && !seen.Add(o)) { Mix(ref h, 0xB0UL); return; }
        if (o is IDictionary d)
        {
            // Entry order is the insertion order, which a change after loading would show too.
            Mix(ref h, (ulong)d.Count);
            foreach (DictionaryEntry e in d) { Walk(e.Key, ref h, seen); Walk(e.Value, ref h, seen); }
            return;
        }
        if (o is IEnumerable en && (t.IsArray || t.Namespace == "System.Collections.Generic" || t.Namespace == "System.Collections.Immutable"))
        {
            foreach (var x in en) Walk(x, ref h, seen);
            Mix(ref h, 0xC0UL);
            return;
        }
        // The data's own types (and tuples of them) field by field; anything else (loaders, file systems, delegates,
        // locks) is not rules data.
        bool own = t.Assembly == typeof(GameDatabase).Assembly && t.Namespace is "H5.Core.Data" or "H5.Core.Numerics" or "H5.Core";
        if (!own && !typeof(ITuple).IsAssignableFrom(t) && !(t.IsGenericType && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)) && Nullable.GetUnderlyingType(t) == null)
        {
            Mix(ref h, t.FullName ?? t.Name);
            return;
        }
        foreach (var fi in FieldsOf(t)) Walk(fi.GetValue(o), ref h, seen);
        Mix(ref h, 0xD0UL);
    }
}

/// <summary>
/// The shared database stays as loaded. Runs alone after the parallel classes (game-exclusive), so the first test also
/// catches a test class that changed the database: that is a race for every class running beside it
/// ("Collection was modified" in BattleSetup.MakeHero came from one that swapped a preset hero's artifacts).
/// </summary>
[Collection("game-exclusive")]
public class SharedDatabaseTests(GameDataFixture f)
{
    void AssertAsLoaded(string when)
    {
        if (DatabaseFingerprint.Of(f.Db) == GameDataFixture.LoadedFingerprint) return;
        var now = DatabaseFingerprint.Parts(f.Db);
        var changed = GameDataFixture.LoadedParts.Where(kv => now[kv.Key] != kv.Value).Select(kv => kv.Key);
        Assert.Fail($"the shared GameDatabase changed {when}: {string.Join(", ", changed)}");
    }

    [Fact]
    public void NoTestChangedTheSharedDatabase() => AssertAsLoaded("during the test run (a test wrote to f.Db)");

    /// <summary>
    /// Battles on many threads over one database (what a server's rooms and the parallel test classes do): set-up from the
    /// preset heroes and a whole AI battle each. Every run ends in the state the same battle reaches alone, nothing
    /// throws, and the database is as loaded.
    /// </summary>
    [Fact]
    public void ConcurrentBattlesShareTheDatabaseReadOnly()
    {
        int n = f.Db.DuelPresets.Count;
        var games = Enumerable.Range(0, 8).Select(i => (A: i * 5 % n, B: (i * 7 + 3) % n, Seed: 100 + (ulong)i)).ToArray();
        string Play((int A, int B, ulong Seed) g, bool triple)
        {
            var s = triple
                ? TripleDuelSetup.Create(f.Db, new[] { g.A, g.A + 1, g.A + 2 }.Select(i => f.Db.DuelPresets[i % n].Hero).ToList(),
                    new[] { g.B, g.B + 1, g.B + 2 }.Select(i => f.Db.DuelPresets[i % n].Hero).ToList(), g.Seed)
                : BattleSetup.CreateDuel(f.Db, g.A, g.B, g.Seed);
            var battle = new Battle(f.Db, s);
            var ai = new GreedyBattleAI();
            BattleRunner.RunToEnd(battle, ai, ai);
            return s.ComputeHash();
        }
        var alone = games.Select((g, i) => Play(g, i == 3)).ToArray();
        AssertAsLoaded("in a battle (engine code wrote to the database)");

        const int Rounds = 3;
        var got = new string[Rounds * games.Length];
        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        using var start = new ManualResetEventSlim();
        var threads = Enumerable.Range(0, got.Length).Select(k => new Thread(() =>
        {
            start.Wait();
            try { got[k] = Play(games[k % games.Length], k % games.Length == 3); }
            catch (Exception e) { errors.Enqueue(e); }
        })).ToArray();
        foreach (var t in threads) t.Start();
        start.Set();   // all at once: the set-ups (MakeHero over the same preset heroes) overlap
        foreach (var t in threads) t.Join();
        Assert.True(errors.IsEmpty, errors.FirstOrDefault()?.ToString());
        for (int k = 0; k < got.Length; k++) Assert.Equal(alone[k % games.Length], got[k]);
        AssertAsLoaded("in concurrent battles");
    }

    /// <summary>The set-up alone, many times at once on the same two preset heroes (the failing spot).</summary>
    [Fact]
    public void ConcurrentSetUpsOfOnePresetHero()
    {
        var want = BattleSetup.CreateDuel(f.Db, 0, 3, 7, skipTactics: true).ComputeHash();
        var bad = 0;
        Parallel.For(0, 2000, new ParallelOptions { MaxDegreeOfParallelism = 16 }, _ =>
        {
            if (BattleSetup.CreateDuel(f.Db, 0, 3, 7, skipTactics: true).ComputeHash() != want) Interlocked.Increment(ref bad);
        });
        Assert.Equal(0, bad);
        AssertAsLoaded("in concurrent set-ups");
    }
}
