using H5.Save;
using Xunit;

namespace H5.Save.Tests;

public class SaveStorageTests
{
    /// <summary>
    /// Several writers store a save under one name at the same moment (a host's server thread writes the network
    /// autosave while the main thread saves; two games on one profile). Each write goes through its own temporary
    /// file: nobody fails, the save is one writer's bytes from end to end, and no temporary file stays behind.
    /// </summary>
    [Fact]
    public void WritersOfOneNameDoNotShareATemporaryFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "H5Reborn-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new DirectorySaveStorage(dir);
            const int writers = 8, size = 8 << 20;
            var payloads = Enumerable.Range(0, writers).Select(i => { var b = new byte[size]; Array.Fill(b, (byte)(i + 1)); return b; }).ToArray();
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            for (int round = 0; round < 3; round++)
            {
                using var start = new Barrier(writers);
                var threads = Enumerable.Range(0, writers).Select(i => new Thread(() =>
                {
                    try { start.SignalAndWait(); storage.Write("game.sav", payloads[i]); }
                    catch (Exception e) { errors.Enqueue(e); }
                })).ToList();
                threads.ForEach(t => t.Start());
                threads.ForEach(t => t.Join());
                Assert.True(errors.IsEmpty, string.Join("\n", errors));
                var saved = storage.Read("game.sav");
                Assert.Equal(size, saved.Length);
                Assert.True(saved.AsSpan().IndexOfAnyExcept(saved[0]) < 0, "the save mixes two writers' bytes");
                Assert.InRange(saved[0], 1, writers);
                Assert.Equal(new[] { "game.sav" }, Directory.GetFiles(dir).Select(Path.GetFileName));
                Assert.Equal(new[] { "game.sav" }, storage.List());
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    /// <summary>
    /// A write that never finished (a crash, a kill) leaves its temporary file. Listing the saves removes those older
    /// than DirectorySaveStorage.StaleTemporary; a young one may belong to a write that is still going on.
    /// </summary>
    [Fact]
    public void ListingRemovesOnlyStaleTemporaryFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "H5Reborn-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new DirectorySaveStorage(dir);
            Assert.Empty(storage.List());                       // no folder yet
            storage.Write("game.sav", new byte[] { 1, 2, 3 });
            string stale = Path.Combine(dir, "game.sav.0123.tmp"), oldStyle = Path.Combine(dir, "other.sav.tmp"), young = Path.Combine(dir, "game.sav.4567.tmp");
            foreach (var f in new[] { stale, oldStyle, young }) File.WriteAllBytes(f, new byte[] { 9 });
            var old = DateTime.UtcNow - DirectorySaveStorage.StaleTemporary - TimeSpan.FromSeconds(30);
            File.SetLastWriteTimeUtc(stale, old);
            File.SetLastWriteTimeUtc(oldStyle, old);

            Assert.Equal(new[] { "game.sav" }, storage.List());
            Assert.Equal(new[] { "game.sav", "game.sav.4567.tmp" }, Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
            Assert.Equal(new byte[] { 1, 2, 3 }, storage.Read("game.sav"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
