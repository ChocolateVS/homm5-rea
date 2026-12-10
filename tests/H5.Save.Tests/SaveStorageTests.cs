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
}
