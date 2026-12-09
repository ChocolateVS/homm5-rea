using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using H5.Adventure.Map;
using H5.Net;

namespace H5.AdvNet.Tests;

/// <summary>
/// A dedicated server has only its own user maps: the room creator sends its copy with the room
/// (<see cref="AdvNetSettings.UserMapData"/>), the server keeps it and the room settings carry only its hash.
/// </summary>
public class UserMapUploadTests
{
    /// <summary>The test map's folder from the paks, zipped as a user map (.h5m).</summary>
    internal static byte[] H5mOfTestMap()
    {
        var r = MapCatalog.Find(Env.Maps.Fs, null, Env.TestMap)!;
        var folder = r.Source[..(r.Source.LastIndexOf('/') + 1)];
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var f in Env.Maps.Fs.Enumerate(folder))
            {
                using var s = zip.CreateEntry(f).Open();
                s.Write(Env.Maps.Fs.ReadAllBytes(f));
            }
        return ms.ToArray();
    }

    static async Task Pump(NetClient[] cs, Func<bool> until)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!until())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            foreach (var c in cs) c.Poll();
            await Task.Delay(2);
        }
    }

    [Fact]
    public async Task ACreatorsUserMapIsUploadedWithTheRoomAndPlayed()
    {
        var temp = Path.Combine(Path.GetTempPath(), "h5-upload-" + Guid.NewGuid().ToString("N"));
        var maps = new AdvMapSource(Env.Maps.Db.Core, Env.Maps.Fs, null, temp);   // a server with no user maps
        await using var server = new LobbyServer(new IGameSessionFactory[] { new AdventureSessionFactory(maps) }) { IdleTimeout = Env.NoIdleTimeout };
        server.Start(0, IPAddress.Loopback);
        var a = new NetClient { IdleTimeout = Env.NoIdleTimeout }; var b = new NetClient { IdleTimeout = Env.NoIdleTimeout };
        var inbox = new[] { new List<Message>(), new List<Message>() };
        a.MessageReceived += m => inbox[0].Add(m);
        b.MessageReceived += m => inbox[1].Add(m);
        try
        {
            await a.ConnectAsync("127.0.0.1", server.Port, "A", "");
            await b.ConnectAsync("127.0.0.1", server.Port, "B", "");
            var cs = new[] { a, b };
            await Pump(cs, () => a.Connected && b.Connected);

            // Without the map the room is refused with a message saying what to do.
            a.Send(new CreateRoom("up", "adventure", 2, null, new AdvNetSettings { Map = "user:uploaded" }.ToJson()));
            await Pump(cs, () => inbox[0].OfType<ErrorMsg>().Any());
            Assert.Contains("userMapData", inbox[0].OfType<ErrorMsg>().First().Text);

            var bytes = H5mOfTestMap();
            a.Send(new CreateRoom("up", "adventure", 2, null, new AdvNetSettings { Map = "user:uploaded", UserMapData = Convert.ToBase64String(bytes) }.ToJson()));
            await Pump(cs, () => inbox[0].OfType<RoomState>().Any());
            var state = inbox[0].OfType<RoomState>().First();
            Assert.Null(state.Settings!["userMapData"]);
            Assert.Equal(MapHash.Bytes(bytes), (string?)state.Settings["userMapHash"]);

            b.Send(new JoinRoom(state.RoomId, null));
            b.Send(new SetReady(true));
            await Pump(cs, () => inbox[0].OfType<RoomState>().Any(r => r.Players.Count == 2 && r.Players[1].Ready));
            a.Send(new StartGame());
            await Pump(cs, () => inbox.All(i => i.OfType<GameStarted>().Any()) || inbox[0].OfType<ErrorMsg>().Count() > 1);
            Assert.Equal("", string.Join("; ", inbox[0].OfType<ErrorMsg>().Skip(1).Select(e => e.Text)));
            // A player without the map builds its replica from the bytes the game start carries.
            var replica = new AdventureNetReplica(new AdvMapSource(Env.Maps.Db.Core, Env.Maps.Fs, null, temp), inbox[1].OfType<GameStarted>().First());
            Assert.False(replica.Desynced);
        }
        finally
        {
            await a.DisposeAsync(); await b.DisposeAsync();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }
}
