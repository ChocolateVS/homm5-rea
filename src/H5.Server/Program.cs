using System.Net;
using H5.Core.IO;
using H5.Net;
using H5.Net.Hosting;

namespace H5.Server;

/// <summary>
/// Dedicated headless server:
///   h5server [--port N] [--name "My server"] [--game-dir PATH] [--bind ADDR]
///            [--no-lan] [--public MASTER_URL] [--map-ports] [--password] [--save-dir PATH]
/// One port serves native clients (TCP), browsers/proxies (WebSocket on the same TCP
/// port) and NAT-traversed players (UDP). --public lists the server on a master so
/// internet players can find it and join by code.
/// Requires a local game install to verify clients run identical game data and to
/// load rules for authoritative game sessions.
/// --save-dir (or H5_SAVE_DIR) keeps the players' network saves and an autosave of every running adventure game
/// (docs/MULTIPLAYER.md "Saving network games"); on SIGTERM / Ctrl+C the running games are saved before it exits.
/// </summary>
public static class Program
{
    const string Usage = "usage: h5server [--port N] [--name NAME] [--game-dir PATH] [--bind ADDR] [--no-lan] [--public MASTER_URL] [--map-ports] [--save-dir PATH]";

    public static async Task<int> Main(string[] args)
    {
        int port = ProtocolInfo.DefaultPort;
        string name = "H5Reborn server";
        string? gameDir = null, master = Environment.GetEnvironmentVariable("H5_MASTER");
        string? saveDir = Environment.GetEnvironmentVariable("H5_SAVE_DIR") is { Length: > 0 } sd ? sd : null;
        var bind = IPAddress.Any;
        bool lan = true, mapPorts = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length: port = int.Parse(args[++i]); break;
                case "--name" when i + 1 < args.Length: name = args[++i]; break;
                case "--game-dir" when i + 1 < args.Length: gameDir = args[++i]; break;
                case "--bind" when i + 1 < args.Length: bind = IPAddress.Parse(args[++i]); break;
                case "--public" when i + 1 < args.Length: master = args[++i]; break;
                case "--no-lan": lan = false; break;
                case "--map-ports": mapPorts = true; break;
                case "--save-dir" when i + 1 < args.Length: saveDir = args[++i]; break;
                default: Console.WriteLine(Usage); return 1;
            }
        }

        var install = GameInstall.Locate(gameDir);
        var fingerprint = install.DataFingerprint();
        static void Log(string s) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}");
        Log($"game data {install.Root} fingerprint {fingerprint}");
        H5.AdvNet.NetSaveStore? saves = null;
        if (saveDir != null)
        {
            saves = new H5.AdvNet.NetSaveStore(saveDir, fingerprint, Log);
            Log($"saved games in {Path.GetFullPath(saveDir)} ({saves.Entries().Count})");
        }

        await using var host = GameHost.Start(new GameHostOptions
        {
            Name = name, Port = port, Bind = bind, Fingerprint = fingerprint, LanDiscovery = lan,
        }, SessionFactories.All(install, saves), Log);

        if (!string.IsNullOrWhiteSpace(master))
        {
            try
            {
                var online = await host.PublishOnlineAsync(H5.Net.Master.MasterClient.ParseAddress(master), "duel", 8, false, mapPorts);
                Log($"listed on {master} — join code {online.Lobby.Code}");
            }
            catch (Exception e) { Log($"could not publish on {master}: {e.Message}"); }
        }

        var quit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.TrySetResult(); };
        // docker stop / compose recreate send SIGTERM: handled here (instead of ending the process at once), so the
        // running games are saved first.
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM,
            ctx => { ctx.Cancel = true; quit.TrySetResult(); });
        AppDomain.CurrentDomain.ProcessExit += (_, _) => quit.TrySetResult();
        await quit.Task;
        Log("shutting down");
        if (saves != null) Log($"{host.Server.PersistSessions("server shutdown")} running game(s) saved");
        return 0;
    }
}

/// <summary>Game modes offered by this server.</summary>
public static class SessionFactories
{
    public static IEnumerable<IGameSessionFactory> All(GameInstall install, H5.AdvNet.NetSaveStore? saves = null)
    {
        var fs = PakFileSystem.OpenInstall(install);
        var db = H5.Core.Data.GameDatabase.Load(fs);
        var advDb = new Lazy<H5.Adventure.Data.AdventureDb>(() => H5.Adventure.Data.AdventureDb.Load(db, fs));
        yield return new H5.Duel.DuelSessionFactory(db, (a, b, seed) => H5.Adventure.Engine.Adventure.DuelHeroes(advDb.Value, a, b, seed));
        yield return new H5.Duel.TripleDuelSessionFactory(db, (a, b, seed) => H5.Adventure.Engine.Adventure.DuelHeroes(advDb.Value, a, b, seed));
        yield return new H5.AdvNet.AdventureSessionFactory(new H5.AdvNet.AdvMapSource(db, fs, install), saves);
    }
}
