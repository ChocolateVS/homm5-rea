using H5.Adventure.Map;
using H5.Assets.Scenes;
using H5.Core.Xdb;
using H5.Scripting.Runtime;

namespace H5.Tool.Commands;

sealed class CampaignInventoryCommand : ICommand
{
    public string Name => "campaign-inventory";
    public string Help => "campaign-inventory  - list every campaign mission with its map's objectives and the script's completion calls";

    public int Run(ToolContext ctx, string[] args)
    {
        var xdb = new XdbLoader(ctx.Fs);
        var core = H5.Core.Data.GameDatabase.Load(ctx.Fs);
        var loader = new MapLoader(core, ctx.Fs);
        foreach (var c in CampaignLoader.LoadStandardSet(xdb))
        {
            Console.WriteLine($"== {c.InternalName} ({c.Path}) missions {c.Missions.Count}");
            foreach (var m in c.Missions)
            {
                var mref = MapCatalog.Find(ctx.Fs, ctx.Install, m.MapPath.Length > 0 ? m.MapPath : m.MapId);
                if (mref == null) { Console.WriteLine($"  M{m.Index} {m.MapId}: MAP NOT FOUND"); continue; }
                using var files = mref.Open(ctx.Fs);
                var map = loader.Load(files);
                string? src = map.ScriptPath != null && files.TryReadAllBytes(map.ScriptPath, out var b) ? ScriptText.FromBytes(b) : null;
                int wins = src == null ? 0 : System.Text.RegularExpressions.Regex.Matches(src, @"\bWin\s*\(").Count;
                Console.WriteLine($"  M{m.Index} {m.MapId} script={(src != null)} Win()x{wins} pool {m.HeroesPoolCount}/{m.HeroesPool.Count} bonuses {m.Bonuses.Count}");
                foreach (var o in map.Objectives)
                    Console.WriteLine($"     {(o.Primary ? "P" : "s")} p{o.Player} {o.Name} {o.Kind} [{string.Join(",", o.Parameters)}] act={o.InitiallyActive} need={o.NeedComplete} inst={o.InstantVictory} ign={o.Ignore} deps=[{string.Join(",", o.Dependencies)}] to={o.Timeout}");
                foreach (var h in m.HeroesPool) Console.WriteLine($"     pool {h.HeroScriptName}");
            }
        }
        return 0;
    }
}

/// <summary>
/// `campaign-complete [CAMPAIGN|all] [FROM_MISSION] [-v] [--days=N] [--seed=N] [--actions=N]`: plays every mission of the standard
/// campaign set headless with <see cref="MissionDriver"/> and chains them as the client's CampaignFlow does — the first
/// offered bonus, the HeroesPool heroes and the extra heroes carried into the next mission (CampaignHeroRecord) — and
/// reports per mission: won / lost / stuck, the day, the primaries still open at the end, script errors, and the carried
/// heroes found in the next mission's map (level, experience).
/// </summary>
sealed class CampaignCompleteCommand : ICommand
{
    public string Name => "campaign-complete";
    public string Help => "campaign-complete [CAMPAIGN|all] [FROM_MISSION] [-v] [--days=N] [--seed=N] [--actions=N] [--no-chain] [--one] [--prints]  - drive every campaign mission to its end headless and chain the campaign (carried heroes)";

    public int Run(ToolContext ctx, string[] args)
    {
        var pos = args.Where(a => !a.StartsWith('-')).ToArray();
        string which = pos.Length > 0 ? pos[0] : "all";
        int from = pos.Length > 1 ? int.Parse(pos[1]) : 0;
        bool verbose = args.Contains("-v");
        int days = args.FirstOrDefault(a => a.StartsWith("--days=")) is { } d ? int.Parse(d[7..]) : 150;
        ulong seed = args.FirstOrDefault(a => a.StartsWith("--seed=")) is { } s ? ulong.Parse(s[7..]) : 1;
        int actions = args.FirstOrDefault(a => a.StartsWith("--actions=")) is { } an ? int.Parse(an[10..]) : 1500;
        var xdb = new XdbLoader(ctx.Fs);
        var core = H5.Core.Data.GameDatabase.Load(ctx.Fs);
        var db = H5.Adventure.Data.AdventureDb.Load(core, ctx.Fs);
        var loader = new MapLoader(core, ctx.Fs);
        var ids = new EnumTables(ctx.Fs);
        var all = CampaignLoader.LoadStandardSet(xdb);
        // The progress a profile keeps (CampaignProfile): HeroesPool records per target mission, extra heroes per next mission.
        var carried = new Dictionary<string, List<H5.Adventure.Engine.CampaignHeroRecord>>(StringComparer.OrdinalIgnoreCase);
        var extras = new Dictionary<string, List<H5.Adventure.Engine.CampaignHeroRecord>>(StringComparer.OrdinalIgnoreCase);
        static string Key(string c, int m) => $"{c}/{m}";
        int failed = 0, total = 0;
        foreach (var c in all.Where(c => which == "all" || c.InternalName.Equals(which, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var m in c.Missions.Where(m => m.Index >= from || which == "all"))
            {
                if (args.Contains("--one") && m.Index != from) continue;
                total++;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                string line = $"{c.InternalName,-5} M{m.Index + 1} {m.MapId,-8}";
                try
                {
                    var mref = MapCatalog.Find(ctx.Fs, ctx.Install, m.MapPath.Length > 0 ? m.MapPath : m.MapId) ?? throw new FileNotFoundException(m.MapId);
                    using var files = mref.Open(ctx.Fs);
                    var map = loader.Load(files);
                    var setup = H5.Adventure.Engine.GameSetup.SinglePlayer(map, seed, -1, 1, campaign: true);
                    if (extras.TryGetValue(Key(c.InternalName, m.Index), out var ex)) setup.CampaignExtras = H5.Adventure.Engine.CampaignHeroRecord.InMapOrder(ex);
                    var (g, _) = H5.Adventure.Engine.Adventure.NewGame(db, map, setup);
                    int me = g.S.Players.First(p => p.Human).Index;
                    var carriedIn = new List<string>();
                    if (carried.TryGetValue(Key(c.InternalName, m.Index), out var recs))
                        foreach (var r in recs)
                            if (g.HeroByNameAnywhere(r.ScriptName) is { } h)
                            {
                                g.ApplyCampaignRecord(h, r);
                                carriedIn.Add($"{h.DefId}(L{h.Level},{h.Experience}xp{(h.Owner == me ? "" : $",owner {h.Owner}")}{(g.S.OffMapHeroes.Contains(h) ? ",reserve" : "")})");
                            }
                            else carriedIn.Add($"{r.ScriptName}(NOT ON MAP)");
                    var offered = Enumerable.Range(0, m.Bonuses.Count).Where(i => g.CampaignBonusOffered(me, m.Bonuses[i])).ToList();
                    if (offered.Count > 0) g.ApplyCampaignBonus(me, m.Bonuses[offered[0]], 1);
                    var host = AdventureScripting.Create(g, files, ids, loader.Catalog);
                    host.AutoAnswerUi = true;
                    host.SegmentsPerCommand = 2;
                    string? src = map.ScriptPath != null && files.TryReadAllBytes(map.ScriptPath, out var b) ? ScriptText.FromBytes(b) : null;
                    host.Start(map.ScriptPath, src);
                    var drv = new MissionDriver(g, host, src) { MaxDays = days, MaxActions = actions, Verbose = verbose };
                    var res = drv.Run();
                    foreach (var cs in drv.CombatHosts) host.Errors.AddRange(cs.Errors.Select(e => "combat: " + e));
                    int errs = host.Errors.Count(e => !ScriptRunCommand.IsStockError(e));
                    line += $" {res.Outcome,-5} day {res.Day,3} actions {res.Actions,4} teleports {drv.Teleports,3} errors {errs}";
                    if (res.Reason.Length > 0) line += $" ({res.Reason})";
                    if (res.Outcome == MissionDriver.Outcome.Won && res.OpenPrimaries.Count > 0) line += $" open-primaries [{string.Join(",", res.OpenPrimaries)}]";
                    if (res.Outcome != MissionDriver.Outcome.Won) { failed++; line += $" open [{string.Join(",", res.OpenPrimaries)}]"; }
                    if (carriedIn.Count > 0) line += $" carried-in [{string.Join(" ", carriedIn)}]";
                    line += $" ({sw.ElapsedMilliseconds / 1000}s)";
                    Console.WriteLine(line);
                    foreach (var e in host.Errors.Where(e => !ScriptRunCommand.IsStockError(e)).Distinct().Take(verbose ? 30 : 4)) Console.WriteLine("    error: " + e);
                    if (verbose || res.Outcome != MissionDriver.Outcome.Won) foreach (var l in drv.Log.TakeLast(verbose ? 200 : 6)) Console.WriteLine("    " + l);
                    if (args.Contains("--prints")) foreach (var l in host.Log.TakeLast(400)) Console.WriteLine("    lua: " + l);
                    if (args.Contains("--prints")) Console.WriteLine("    objectives: " + string.Join(" ", g.Objectives.Where(o => o.Player == me).Select(o => $"{o.Name}={o.State}{(o.Secondary ? "s" : "")}")));
                    if (args.Contains("--prints")) foreach (var cs in drv.CombatHosts) foreach (var l in cs.Log.Take(40)) Console.WriteLine("    combat lua: " + l);
                    if (res.Outcome != MissionDriver.Outcome.Won || args.Contains("--no-chain")) continue;
                    // CampaignFlow.OnMissionEnded: HeroesPool heroes to their target, the extra heroes to the next mission.
                    foreach (var pool in m.HeroesPool)
                    {
                        var h = g.HeroByNameAnywhere(pool.HeroScriptName);
                        if (h == null) { Console.WriteLine($"    carry: {pool.HeroScriptName} not found at the end"); continue; }
                        if (c.CarryTarget(pool, all) is not { } target) continue;
                        var key = Key(target.Campaign.InternalName, target.Mission);
                        if (!carried.TryGetValue(key, out var list)) carried[key] = list = new();
                        list.RemoveAll(x => x.ScriptName == h.DefId);
                        list.Add(H5.Adventure.Engine.CampaignHeroRecord.From(h));
                    }
                    var mine = g.S.Heroes.Where(h => h.Alive && h.Owner == me).ToList();
                    var more = H5.Adventure.Engine.CampaignHeroRecord.ExtraHeroes(mine, m.HeroesPoolCount, m.HeroesPool.Count, m.HeroesPool.Count(e => e.HeroScriptName.Length == 0));
                    var nk = Key(c.InternalName, m.Index + 1);
                    if (more.Count > 0) extras[nk] = more.Select(H5.Adventure.Engine.CampaignHeroRecord.From).ToList(); else extras.Remove(nk);
                }
                catch (Exception e)
                {
                    failed++;
                    Console.WriteLine($"{line} EXCEPTION {e.GetType().Name}: {e.Message}");
                    // The first frames of the stack (the throw site alone named a Dictionary insert, not who called it).
                    foreach (var f in (e.StackTrace ?? "").Split('\n').Take(12)) Console.WriteLine("    " + f.Trim());
                }
            }
        }
        Console.WriteLine($"missions {total}, not won {failed}");
        return failed == 0 ? 0 : 1;
    }
}
