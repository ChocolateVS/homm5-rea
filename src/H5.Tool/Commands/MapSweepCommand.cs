using System.Diagnostics;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Scripting.Runtime;

namespace H5.Tool.Commands;

/// <summary>
/// Starts every map the way the game does and plays a few AI days with the map scripts running, in worker processes
/// with a per-map time limit, and reports engine exceptions, script errors and hangs. Campaign missions
/// (Maps/Scenario) start like CampaignFlow.LoadMission (one human, campaign flag), every other map like a custom game
/// (the UI/CustomGameWait setup model's default slots, CustomGameSetup). Slow: run it by hand on each data set
/// (H5_GAME_DIR), e.g. <c>h5tool map-sweep 3 --jobs=4</c>.
/// </summary>
sealed class MapSweepCommand : ICommand
{
    public string Name => "map-sweep";
    public string Help => "map-sweep [days=3] [seed=1] [--jobs=4] [--timeout=180] [--only=<substring>] [--no-user] [--mode=game|hotseat|network] [--every-map] [--rmg=N] [-v]  - start every map (--rmg=N: N generated random maps instead, spread over the listed template / size / underground / player combinations) like the game (scripts + AI days; --every-map: hot-seat / network runs host the scripts on maps without a map script, MMH55_Utility's mode) in worker processes; report exceptions, script errors, hangs";

    const string Begin = "#BEGIN ", End = "#END ";

    /// <summary>Worker: every command and its events to stderr (debugging one map: echo id | h5tool map-sweep … --worker --trace).</summary>
    static bool Trace;

    /// <summary>--every-map: MMH55_Utility's RemoveMapScriptCheck (AdventureScripting.RunWithoutMapScript) for hot-seat / network runs.</summary>
    static bool EveryMap;

    /// <summary>--stats: every slot a computer player (AI vs AI) and one line per day and player: towns, heroes, army power
    /// (heroes + town garrisons, Adventure.ArmyPower), gold. A before/after measurement of AI changes.</summary>
    static bool Stats;

    /// <summary>--profile: one line per computer turn (day, player, ms, phase calls, the slowest phases), for finding slow AI turns.</summary>
    static bool Profile;

    public int Run(ToolContext ctx, string[] args)
    {
        var pos = args.Where(a => !a.StartsWith('-')).ToArray();
        int days = pos.Length > 0 ? int.Parse(pos[0]) : 3;
        ulong seed = pos.Length > 1 ? ulong.Parse(pos[1]) : 1;
        string mode = args.FirstOrDefault(a => a.StartsWith("--mode="))?[7..] ?? "game";
        if (mode is not ("game" or "hotseat" or "network")) { Console.WriteLine(Help); return 1; }
        Trace = args.Contains("--trace");
        EveryMap = args.Contains("--every-map");
        Stats = args.Contains("--stats");
        Profile = args.Contains("--profile");
        if (args.Contains("--worker")) return WorkerMain(ctx, days, seed, mode);

        int jobs = Opt(args, "--jobs=", 4);
        int timeout = Opt(args, "--timeout=", 180);
        bool verbose = args.Contains("-v");
        string? only = args.FirstOrDefault(a => a.StartsWith("--only="))?[7..];
        var maps = MapCatalog.All(ctx.Fs, ctx.Install)
            .Where(m => !(args.Contains("--no-user") && m.IsUserMap))
            .Where(m => only == null || m.Id.Contains(only, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Id).ToList();
        if (Opt(args, "--rmg=", 0) is > 0 and var rmgCount) maps = RmgSample(ctx, rmgCount, only);
        Console.WriteLine($"map-sweep: {maps.Count} maps on {ctx.Install.Root}, {days} days, seed {seed}, mode {mode}, {jobs} workers, {timeout} s per map");

        var queue = new Queue<string>(maps);
        var results = new SortedDictionary<string, (string Status, List<string> Lines)>(StringComparer.OrdinalIgnoreCase);
        var sw = Stopwatch.StartNew();
        var threads = Enumerable.Range(0, Math.Max(1, jobs)).Select(_ => new Thread(() =>
        {
            Worker? w = null;
            while (true)
            {
                string id;
                lock (queue) { if (queue.Count == 0) break; id = queue.Dequeue(); }
                w ??= new Worker(ctx.Install.Root, days, seed, mode);
                var (status, lines) = w.RunMap(id, TimeSpan.FromSeconds(timeout));
                if (status is "HANG" or "DIED") { w.Dispose(); w = null; }
                lock (results)
                {
                    results[id] = (status, lines);
                    Console.WriteLine($"{id,-44} {status}{(lines.Count > 0 ? "  " + lines[0] : "")}");
                    foreach (var l in lines.Skip(1).Take(verbose ? 200 : 8)) Console.WriteLine("      " + l);
                }
            }
            w?.Dispose();
        })).ToList();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();

        var byStatus = results.GroupBy(r => r.Value.Status).ToDictionary(g => g.Key, g => g.Select(r => r.Key).ToList());
        Console.WriteLine();
        Console.WriteLine($"map-sweep done in {sw.Elapsed.TotalSeconds:0} s: " + string.Join(", ", byStatus.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value.Count}")));
        foreach (var bad in new[] { "CRASH", "HANG", "DIED", "STUCK", "ERRORS" })
            if (byStatus.TryGetValue(bad, out var ids)) Console.WriteLine($"  {bad}: {string.Join(", ", ids)}");
        return byStatus.Keys.Any(k => k is "CRASH" or "HANG" or "DIED" or "STUCK" or "ERRORS") ? 1 : 0;
    }

    static int Opt(string[] args, string name, int def) =>
        args.FirstOrDefault(a => a.StartsWith(name)) is { } a && int.TryParse(a[name.Length..], out var v) ? v : def;

    /// <summary>A worker process (this tool with --worker) that reads map ids from stdin.</summary>
    sealed class Worker : IDisposable
    {
        readonly Process _p;
        readonly BlockingQueueReader _out;

        public Worker(string root, int days, ulong seed, string mode)
        {
            var exe = Environment.ProcessPath!;
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(typeof(MapSweepCommand).Assembly.Location);
            foreach (var a in new[] { "map-sweep", days.ToString(), seed.ToString(), "--mode=" + mode, "--worker" }) psi.ArgumentList.Add(a);
            if (EveryMap) psi.ArgumentList.Add("--every-map");
            if (Stats) psi.ArgumentList.Add("--stats");
            if (Profile) psi.ArgumentList.Add("--profile");
            psi.Environment["H5_GAME_DIR"] = root;
            _p = Process.Start(psi)!;
            _out = new BlockingQueueReader(_p.StandardOutput);
            _p.ErrorDataReceived += (_, _) => { };
            _p.BeginErrorReadLine();
        }

        public (string Status, List<string> Lines) RunMap(string id, TimeSpan limit)
        {
            var lines = new List<string>();
            try { _p.StandardInput.WriteLine(id); _p.StandardInput.Flush(); }
            catch (IOException) { return ("DIED", new() { "worker gone before the map started" }); }
            var deadline = DateTime.UtcNow + limit;
            string? status = null;
            while (true)
            {
                var line = _out.Take(deadline - DateTime.UtcNow, out bool eof);
                if (eof) return ("DIED", lines.Prepend($"worker exited (code {(_p.HasExited ? _p.ExitCode : -1)})").ToList());
                if (line == null) return ("HANG", lines.Prepend($"no result after {limit.TotalSeconds:0} s").ToList());
                if (line.StartsWith(Begin)) continue;
                if (line.StartsWith(End)) return (status ?? "?", lines);
                if (status == null && line.StartsWith("#STATUS ")) { status = line[8..].Split(' ', 2)[0]; lines.Insert(0, line[8..].Split(' ', 2).ElementAtOrDefault(1) ?? ""); continue; }
                lines.Add(line);
            }
        }

        public void Dispose()
        {
            try { if (!_p.HasExited) { _p.StandardInput.Close(); if (!_p.WaitForExit(2000)) _p.Kill(entireProcessTree: true); } }
            catch (Exception) { try { _p.Kill(true); } catch (Exception) { } }
            _p.Dispose();
        }
    }

    /// <summary>Lines of a stream, taken with a time limit.</summary>
    sealed class BlockingQueueReader
    {
        readonly System.Collections.Concurrent.BlockingCollection<string?> _q = new();

        public BlockingQueueReader(StreamReader r) =>
            new Thread(() =>
            {
                try { for (string? l; (l = r.ReadLine()) != null;) _q.Add(l); }
                catch (Exception) { }
                _q.Add(null);
            }) { IsBackground = true }.Start();

        public string? Take(TimeSpan wait, out bool eof)
        {
            eof = false;
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            if (!_q.TryTake(out var l, wait)) return null;
            if (l == null) { eof = true; _q.Add(null); }
            return l;
        }
    }

    // ---- worker side ------------------------------------------------------------------------

    static int WorkerMain(ToolContext ctx, int days, ulong seed, string startMode)
    {
        var core = H5.Core.Data.GameDatabase.Load(ctx.Fs);
        var db = H5.Adventure.Data.AdventureDb.Load(core, ctx.Fs);
        var loader = new MapLoader(core, ctx.Fs);
        var ids = new EnumTables(ctx.Fs);
        for (string? id; (id = Console.ReadLine()) != null;)
        {
            Console.WriteLine(Begin + id);
            var (status, lines) = RunOne(ctx, db, loader, ids, id, days, seed, startMode);
            Console.WriteLine($"#STATUS {status} {lines.FirstOrDefault()}");
            foreach (var l in lines.Skip(1)) Console.WriteLine(l);
            Console.WriteLine(End + id);
        }
        return 0;
    }

    /// <summary>
    /// One map: start it like the game, run its scripts and <paramref name="days"/> AI days. <paramref name="startMode"/>:
    /// "game" = campaign missions as campaigns, other maps as a single-player custom game; "hotseat" = the hot-seat setup
    /// (CustomGameSetup.ForHotSeat, Hotseat flag); "network" = the custom-game slots with the Multiplayer flag (the
    /// world host's script rule, AdventureScripting.StartupRuns).
    /// </summary>
    const string RmgPrefix = "rmg|";

    /// <summary>
    /// <paramref name="count"/> generated maps, ids "rmg|key|size|underground|players|seed": every combination the RMG
    /// screen lists (RmgTemplate.ListedFor, as rmg-stats), taken at an even stride.
    /// </summary>
    static List<string> RmgSample(ToolContext ctx, int count, string? only)
    {
        var db = H5.Rmg.RmgDatabase.Load(new H5.Core.Xdb.XdbLoader(ctx.Fs));
        var all = new List<string>();
        foreach (var t in db.Templates.Values.Where(t => !t.TestTemplate).OrderBy(t => t.Name, StringComparer.Ordinal))
            for (int size = 0; size <= 6; size++)
                foreach (bool ug in new[] { false, true })
                    for (int p = t.MinPlayers; p <= t.MaxPlayers; p++)
                        if (t.ListedFor(size, ug, false, p))
                            all.Add($"{RmgPrefix}{db.KeyOf(t)}|{size}|{(ug ? 1 : 0)}|{p}|{4711 + all.Count}");
        if (only != null) all = all.Where(id => id.Contains(only, StringComparison.OrdinalIgnoreCase)).ToList();
        double stride = Math.Max(1.0, all.Count / (double)count);
        return Enumerable.Range(0, Math.Min(count, all.Count)).Select(i => all[(int)(i * stride)]).ToList();
    }

    static AdvMap GenerateRmg(ToolContext ctx, MapLoader loader, string id)
    {
        var f = id[RmgPrefix.Length..].Split('|');
        var o = new H5.Rmg.RmgOptions { Template = f[0], Size = int.Parse(f[1]), Underground = f[2] == "1", Players = int.Parse(f[3]), Seed = int.Parse(f[4]) };
        var db = H5.Rmg.RmgDatabase.Load(new H5.Core.Xdb.XdbLoader(ctx.Fs));
        return new H5.Rmg.RmgGenerator(db, o).Generate().ToAdvMap(loader.Catalog);
    }

    internal static (string Status, List<string> Lines) RunOne(ToolContext ctx, H5.Adventure.Data.AdventureDb db, MapLoader loader, EnumTables ids,
        string id, int days, ulong seed, string startMode = "game")
    {
        var lines = new List<string>();
        string stage = "find";
        var sw = Stopwatch.StartNew();
        try
        {
            using var files = id.StartsWith(RmgPrefix) ? MapFiles.Generated(ctx.Fs) : (MapCatalog.Find(ctx.Fs, ctx.Install, id) ?? throw new FileNotFoundException(id)).Open(ctx.Fs);
            stage = "load";
            var map = files.IsGenerated ? GenerateRmg(ctx, loader, id) : loader.Load(files);
            bool campaign = files.MapXdbPath.Replace((char)92, '/').TrimStart('/').StartsWith("Maps/Scenario/", StringComparison.OrdinalIgnoreCase);
            stage = "setup";
            GameSetup setup;
            string mode;
            try
            {
                if (campaign && startMode == "game") { setup = GameSetup.SinglePlayer(map, seed, campaign: true); mode = "campaign"; }
                else
                {
                    // The custom-game wait screen's default slots (first human-capable slot human, the rest computers),
                    // or the hot-seat screen's (the first two human-capable slots human).
                    var cg = startMode == "hotseat" ? H5.AdvNet.CustomGameSetup.ForHotSeat(map, db) : new H5.AdvNet.CustomGameSetup(map, db, "Sweep", lockOthers: false);
                    setup = cg.ToGameSetup(seed, 1);
                    mode = (startMode == "game" ? "custom" : startMode) + (cg.CanStart() ? "" : "(1 team)");
                    if (setup.Players.Count(p => p.Human) == 0) { setup = GameSetup.SinglePlayer(map, seed); mode += ",no human slot"; }
                }
            }
            catch (MapNotPlayableException e) { return ("SKIP", new() { e.Message }); }
            stage = "new game";
            if (Stats) foreach (var p in setup.Players) p.Human = false;
            var (g, _) = Adventure.Engine.Adventure.NewGame(db, map, setup);
            if (Trace) foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Owner >= 0))
                    Console.Error.WriteLine($"start hero p{h.Owner + 1} {h.DefId}: {string.Join(", ", H5.Adventure.State.Army.Live(h.Army).Select(s => $"{s.Count} {s.Creature}"))}");
            stage = "script start";
            // A generated map starts its scripts like any map, from RMGTemp/CurrentMap/map.xdb (MapFiles.Generated); it has
            // no MapScript, so network / hot-seat runs start none unless ScriptsOnEveryMap (AdventureScripting.StartupRuns).
            AdventureScripting? host = AdventureScripting.Create(g, files, ids, loader.Catalog);
            if (host != null)
            {
                host.AutoAnswerUi = true;
                host.Hotseat = startMode == "hotseat";
                host.Multiplayer = startMode == "network";
                host.RunWithoutMapScript = EveryMap;
                host.SegmentsPerCommand = 2;
            }
            var combatHosts = new List<CombatScripting>();
            g.BattleScripts = battle =>
            {
                var pb = g.S.Battle;
                if (pb == null || host == null) return null;
                bool human = g.S.Heroes.Any(h => (h.Id == pb.AttackerHero || h.Id == pb.DefenderHero) && g.Player(h.Owner) is { Human: true });
                if (!human || !CombatScripting.ScriptsAllowed(host.Multiplayer, host.Hotseat)) return null;
                var cs = host.CreateCombatScripts(battle);
                cs.SegmentsPerCommand = 1;
                combatHosts.Add(cs);
                return cs;
            };
            string? src = map.ScriptPath != null && files.TryReadAllBytes(map.ScriptPath, out var b) ? ScriptText.FromBytes(b) : null;
            host?.Start(map.ScriptPath, src);
            host?.Tick(30);
            stage = "play";
            // The last refused commands (distinct), for a turn that never ends.
            var refused = new List<string>();
            var sink = g.CommandSink ?? g.Apply;
            g.CommandSink = cmd =>
            {
                var res = sink(cmd);
                if (Trace)
                {
                    Console.Error.WriteLine($"[day {g.S.Day} p{g.Current.Index + 1}] {cmd} -> {(res.Ok ? "ok" : res.Error)}");
                    foreach (var e in res.Events) Console.Error.WriteLine("      " + e);
                    if (host != null)
                    {
                        foreach (var e in host.GameEvents) Console.Error.WriteLine("      script: " + e);
                        host.GameEvents.Clear();
                    }
                }
                if (!res.Ok)
                {
                    var text = $"{cmd.GetType().Name} (player {cmd.Player + 1}): {res.Error}";
                    refused.Remove(text);
                    refused.Add(text);
                    if (refused.Count > 4) refused.RemoveAt(0);
                }
                return res;
            };
            // Computer players: the original AI, as AdventureSession runs them; human slots: the autoplay bot
            // (AdventureScreen --adventure-autoplay).
            var bot = new SimpleAdventureBot();
            var ai = new H5.Adventure.AI.OriginalAdventureAI();
            int turns = 0, statDay = 0;
            var stats = new List<string>();
            int maxTurns = days * (g.S.Players.Count + 1) * 2;
            while (!g.S.Finished && g.S.Day <= days && turns < maxTurns)
            {
                stage = $"play day {g.S.Day} player {g.S.CurrentPlayer + 1}";
                if (Stats && g.S.Day != statDay) { statDay = g.S.Day; StatLines(g, stats); }
                for (int guard = 0; host != null && host.World.GameBlocked && guard < 3000; guard++) host.Tick();
                if (g.Current.Human) bot.PlayTurn(g, seed * 1000003UL + (ulong)turns);
                else if (!Profile) ai.PlayTurn(g, seed * 1000003UL + (ulong)turns);
                else
                {
                    var phaseMs = new Dictionary<H5.Adventure.AI.AiPhase, (double Ms, int Calls)>();
                    H5.Adventure.AI.AdventureAiTurn.PhaseTimer = (ph, ms) => { var (m, n) = phaseMs.GetValueOrDefault(ph); phaseMs[ph] = (m + ms, n + 1); };
                    int pd = g.S.Day, pp = g.S.CurrentPlayer + 1;
                    var t0 = Stopwatch.GetTimestamp();
                    ai.PlayTurn(g, seed * 1000003UL + (ulong)turns);
                    H5.Adventure.AI.AdventureAiTurn.PhaseTimer = null;
                    var line = $"prof day {pd} p{pp}: {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0} ms, {phaseMs.Values.Sum(v => v.Calls)} phase calls; " +
                               string.Join(", ", phaseMs.OrderByDescending(k => k.Value.Ms).Take(4).Select(k => $"{k.Key} {k.Value.Ms:F0} ms/{k.Value.Calls}"));
                    stats.Add(line);
                    Console.Error.WriteLine(line);
                }
                host?.Tick(20);
                turns++;
            }
            var errors = host?.Errors ?? new List<string>();
            foreach (var cs in combatHosts) errors.AddRange(cs.Errors.Select(e => "combat: " + e));
            var own = errors.Where(e => !ScriptRunCommand.IsStockError(e)).Distinct().ToList();
            int stock = errors.Count(ScriptRunCommand.IsStockError);
            // MMH55's map type (H55-Core.lua H55_GetMapType over GetMapDataPath), when its scripts ran.
            var mapType = host?.L.GetGlobal("H55_MapType") is { IsString: true } mt ? $", H55 {(mt.Str.Length > 0 ? mt.Str : "(no type)")}" : "";
            lines.Add($"{mode}, script {(src != null ? "yes" : "no")}{mapType}, day {g.S.Day}{(g.S.Finished ? " (finished)" : "")}, combats {combatHosts.Count}, " +
                      $"errors {own.Count} (+{stock} the exe raises too), {sw.ElapsedMilliseconds} ms");
            lines.AddRange(own.Select(e => "error: " + e));
            if (Stats) { StatLines(g, stats); lines.AddRange(stats); }
            // A player whose turns never end (the AI or the bot leaves it open, or a script keeps the game blocked).
            if (!g.S.Finished && g.S.Day <= days)
            {
                lines.Insert(1, $"turns stopped advancing: day {g.S.Day}, player {g.Current.Index + 1} ({(g.Current.Human ? "human" : "computer")}) after {turns} turns" +
                                (host.World.GameBlocked ? ", game blocked by a script" : "") +
                                (g.S.Battle is { } pb ? $", pending battle: hero {pb.AttackerHero} vs hero {pb.DefenderHero} / object {pb.DefenderObject} at {pb.Where}" : "") +
                                (g.S.Choice is { } pc ? $", pending choice: {pc.Kind} hero {pc.Hero} object {pc.Object}" : "") + (refused.Count > 0 ? "; last refused commands: " + string.Join(" | ", refused) : ""));
                return ("STUCK", lines);
            }
            return (own.Count > 0 ? "ERRORS" : "OK", lines);
        }
        catch (Exception e)
        {
            lines.Add($"{e.GetType().Name} at {stage}: {e.Message}");
            for (var x = e; x != null; x = x.InnerException)
            {
                if (x != e) lines.Add($"inner {x.GetType().Name}: {x.Message}");
                lines.AddRange((x.StackTrace ?? "").Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).Take(12));
            }
            return ("CRASH", lines);
        }
    }

    static void StatLines(Adventure.Engine.Adventure g, List<string> to)
    {
        foreach (var p in g.S.Players)
        {
            var heroes = g.S.Heroes.Where(h => h.Owner == p.Index && h.Alive).ToList();
            var towns = g.S.Towns.Where(t => t.Owner == p.Index).ToList();
            double army = heroes.Sum(h => g.ArmyPower(H5.Adventure.State.Army.Live(h.Army), h)) + towns.Sum(t => g.ArmyPower(H5.Adventure.State.Army.Live(t.Garrison), null));
            to.Add($"stat day {g.S.Day} p{p.Index + 1}{(p.Alive ? "" : " dead")}: towns {towns.Count} heroes {heroes.Count} army {army:F0} gold {p.Purse[H5.Adventure.State.Purse.Gold]}");
        }
    }
}
