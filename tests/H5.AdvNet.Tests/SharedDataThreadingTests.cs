using H5.AdvNet;
using Xunit;

namespace H5.AdvNet.Tests;

/// <summary>
/// A player's own host runs its sessions on server threads next to the game's main thread, over the same map source
/// (game data, databases, the user-map folder); a dedicated server shares that folder with every other game on the machine.
/// </summary>
public class SharedDataThreadingTests
{
    static void Together(int threads, Action<int> body)
    {
        using var start = new Barrier(threads);
        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var ts = Enumerable.Range(0, threads).Select(i => new Thread(() =>
        {
            try { start.SignalAndWait(); body(i); }
            catch (Exception e) { errors.Enqueue(e); }
        })).ToList();
        ts.ForEach(t => t.Start());
        ts.ForEach(t => t.Join());
        Assert.True(errors.IsEmpty, string.Join("\n", errors));
    }

    [Fact]
    public void MapSourceLoadsItsDatabasesOnce()
    {
        // The first askers arrive together (the host's session starts while the game's own screens open): one load, one
        // database for all of them — not one each.
        var src = new AdvMapSource(Env.Maps.Db.Core, Env.Maps.Fs, Env.Maps.Install);
        var dbs = new object[4];
        var rmgs = new object[4];
        Together(4, i => { dbs[i] = src.Db; rmgs[i] = src.Rmg; });
        Assert.All(dbs, d => Assert.Same(dbs[0], d));
        Assert.All(rmgs, r => Assert.Same(rmgs[0], r));
        Assert.Same(dbs[0], src.Db);
    }

    [Fact]
    public void UserMapFileIsNeverSeenHalfWritten()
    {
        // Several games get the same uploaded map at once (same name: it carries the hash) and each reads it right away.
        var dir = Path.Combine(Path.GetTempPath(), "H5Reborn-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bytes = new byte[24 << 20];
            new Random(5).NextBytes(bytes);
            for (int round = 0; round < 3; round++)
            {
                var path = Path.Combine(dir, $"map-{round}.h5m");
                Together(8, _ =>
                {
                    AdvMapSource.WriteOnce(path, bytes);
                    Assert.Equal(bytes.Length, File.ReadAllBytes(path).Length);
                });
                Assert.True(bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
                Assert.Equal(new[] { path }, Directory.GetFiles(dir, $"map-{round}*"));
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
