using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using H5.Adventure.Map;
using H5.Assets.Textures;
using H5.Rmg;

namespace H5.Tool.Commands;

static class RmgShared
{
    public static RmgOptions Parse(string[] args, out string? png, out string? outDir)
    {
        png = null; outDir = null;
        var o = new RmgOptions { Template = args[0] };
        if (args.Length > 1) o.Size = SizeOf(args[1]);
        if (args.Length > 2 && int.TryParse(args[2], out var seed)) o.Seed = seed;
        for (int i = 3; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith("--players=")) o.Players = int.Parse(a[10..]);
            else if (a == "--underground") o.Underground = true;
            else if (a == "--water") o.WaterAmount = 2;
            else if (a.StartsWith("--monsters=")) o.MonsterLevel = int.Parse(a[11..]);
            else if (a.StartsWith("--png=")) png = a[6..];
            else if (!a.StartsWith("--")) outDir = a;
        }
        return o;
    }

    public static int SizeOf(string s) => s.ToLowerInvariant() switch
    {
        "t" or "tiny" => 0, "s" or "small" => 1, "m" or "n" or "normal" or "medium" => 2, "l" or "large" => 3,
        "xl" => 4, "h" or "huge" => 5, "i" or "impossible" => 6, _ => int.TryParse(s, out var n) ? n : 1,
    };

    public static Dictionary<string, int> Counts(RmgResult r) =>
        r.Objects.GroupBy(o => o.Def.Tag.Replace("Shared", "")).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>Top-down overview: terrain by zone (shaded by race colour), obstacles dark, objects as markers.</summary>
    public static void Render(RmgResult r, int floor, string path)
    {
        var g = r.Generator;
        var f = g.Floors[floor];
        int scale = Math.Max(2, 900 / g.W);
        int w = g.W * scale, h = g.H * scale;
        var px = new byte[w * h * 4];
        void Fill(int tx, int ty, (byte R, byte G, byte B) c, int inset = 0)
        {
            for (int y = ty * scale + inset; y < (ty + 1) * scale - inset; y++)
                for (int x = tx * scale + inset; x < (tx + 1) * scale - inset; x++)
                {
                    int i = (y * w + x) * 4;
                    px[i] = c.R; px[i + 1] = c.G; px[i + 2] = c.B; px[i + 3] = 255;
                }
        }
        var palette = new (byte, byte, byte)[] { (120, 150, 90), (160, 140, 90), (110, 130, 150), (150, 110, 130), (130, 160, 150), (170, 150, 120), (100, 120, 100), (150, 150, 160), (140, 120, 90), (120, 140, 170), (170, 120, 100), (110, 160, 120), (160, 160, 110), (130, 110, 160), (150, 130, 110), (100, 150, 150) };
        for (int x = 0; x < g.W; x++)
            for (int y = 0; y < g.H; y++)
            {
                int id = f.Zone[f.At(x, y)];
                var c = id < 0 ? ((byte)40, (byte)40, (byte)40) : palette[id % palette.Length];
                if (r.TileLayers[floor][y * g.W + x].Contains("Road", StringComparison.OrdinalIgnoreCase)) c = (200, 190, 150);
                Fill(x, y, c);
            }
        foreach (var o in r.Objects.Where(o => o.Floor == floor && o.Def.Tag == "AdvMapStaticShared"))
            foreach (var b in o.Def.Blocked.DefaultIfEmpty((0, 0)))
            {
                var t = Footprint.Place(new Tile(o.X, o.Y), b, o.Rot);
                if (f.In(t.X, t.Y)) Fill(t.X, t.Y, (35, 55, 30));
            }
        foreach (var o in r.Objects.Where(o => o.Floor == floor && o.Def.Tag != "AdvMapStaticShared"))
        {
            (byte, byte, byte) c = o.Def.Tag switch
            {
                "AdvMapTownShared" => (255, 255, 255), "AdvMapMonsterShared" => (230, 30, 30), "AdvMapMineShared" => (250, 200, 0),
                "AdvMapTreasureShared" => (255, 140, 0), "AdvMapArtifactShared" => (200, 0, 255), "AdvMapDwellingShared" => (0, 200, 255),
                "AdvMapShrineShared" => (0, 90, 255), _ => (0, 255, 160),
            };
            foreach (var b in o.Def.Blocked.Concat(o.Def.Active).DefaultIfEmpty((0, 0)))
            {
                var t = Footprint.Place(new Tile(o.X, o.Y), b, o.Rot);
                if (f.In(t.X, t.Y)) Fill(t.X, t.Y, c, o.Def.Tag == "AdvMapMonsterShared" ? 0 : Math.Min(1, scale / 4));
            }
        }
        File.WriteAllBytes(path, PngWriter.Encode(px, w, h));
    }
}

sealed class RmgCommand : ICommand
{
    public string Name => "rmg";
    public string Help => "rmg <template> <size t|s|m|l|xl|h|i> <seed> [--players=N] [--underground] [--monsters=0..4] [--png=out.png]  - generate a random map";

    public int Run(ToolContext ctx, string[] args)
    {
        if (args.Length < 1) { Console.WriteLine(Help); return 1; }
        var o = RmgShared.Parse(args, out var png, out _);
        var db = RmgDatabase.Load(new H5.Core.Xdb.XdbLoader(ctx.Fs));
        if (db.Find(o.Template) == null)
        {
            Console.WriteLine("templates: " + string.Join(", ", db.Templates.Values.Select(db.KeyOf)));
            return 1;
        }
        var sw = Stopwatch.StartNew();
        var gen = new RmgGenerator(db, o);
        var res = gen.Generate();
        Console.WriteLine($"generated in {sw.ElapsedMilliseconds} ms: {res.Describe()}");
        foreach (var l in gen.Log.Take(40)) Console.WriteLine("  " + l);
        Console.WriteLine("  rnd counters: " + string.Join(", ", gen.Counters.Select(c => $"{c.Stage}={c.Counter}")));
        foreach (var z in gen.Zones) Console.WriteLine($"  {z} tiles {z.Tiles.Count} town {z.TownPos}");
        foreach (var kv in RmgShared.Counts(res).OrderByDescending(k => k.Value)) Console.WriteLine($"  {kv.Key,-16} {kv.Value,6}");
        Console.WriteLine($"  passages {res.Passages.Count / 2}, unreachable objects {res.Unreachable}, warnings {res.Warnings.Count}");
        foreach (var w in res.Warnings.Take(10)) Console.WriteLine("    " + w);
        var map = res.ToAdvMap(new SharedCatalog(new H5.Core.Xdb.XdbLoader(ctx.Fs)));
        Console.WriteLine($"  AdvMap: {map.Objects.Count} objects, floors {map.Floors.Count(f => f != null)}, blocked {map.Floors[0]!.Blocked.Count(b => b)} tiles");
        if (png != null)
        {
            for (int f = 0; f < gen.Floors.Count; f++)
                RmgShared.Render(res, f, f == 0 ? png : Path.ChangeExtension(png, null) + $"_u{f}.png");
            Console.WriteLine($"  wrote {png}");
        }
        return 0;
    }

    static int RaceOf(string town) => town switch
    {
        "Heaven" => 3, "Preserve" => 4, "Academy" => 5, "Dungeon" => 6, "Necromancy" => 7, "Inferno" => 8,
        "Fortress" => 9, "Orc_Stronghold" => 10, _ => 1,
    };
}

static class RmgReach
{
    /// <summary>
    /// Surface objects (not statics, monsters or loose objects without a visit tile) whose first active tile is neither
    /// reached nor next to a reached tile, flooding 8-way over unblocked land from every town's visit tile and every
    /// monolith / subterranean gate (a teleport links its zone to the network).
    /// </summary>
    public static int Unreached(AdvMap m)
    {
        var f = m.Floor(0);
        if (f == null) return 0;
        bool Open(int x, int y) => f.InBounds(x, y) && !f.Blocked[y * f.Width + x] && !f.IsWater(x, y);
        var seen = new HashSet<(int, int)>();
        var queue = new Queue<(int X, int Y)>();
        foreach (var o in m.Objects.Where(o => o.Pos.Floor == 0 && (o.Kind == ObjectKind.Town ||
                     (o.SharedPath ?? "").Contains("Monolith", StringComparison.OrdinalIgnoreCase) || (o.SharedPath ?? "").Contains("Subterranean_Gate", StringComparison.OrdinalIgnoreCase))))
            foreach (var t in o.ActiveTiles.Take(1))
                foreach (var (dx, dy) in new[] { (0, 0), (0, -1), (1, 0), (0, 1), (-1, 0), (-1, -1), (1, -1), (1, 1), (-1, 1) })
                    if (Open(t.X + dx, t.Y + dy) && seen.Add((t.X + dx, t.Y + dy))) queue.Enqueue((t.X + dx, t.Y + dy));
        while (queue.Count > 0)
        {
            var (x, y) = queue.Dequeue();
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if ((dx != 0 || dy != 0) && Open(x + dx, y + dy) && seen.Add((x + dx, y + dy))) queue.Enqueue((x + dx, y + dy));
        }
        int n = 0;
        foreach (var o in m.Objects.Where(o => o.Pos.Floor == 0 && o.Kind is not (ObjectKind.Static or ObjectKind.Monster)))
            foreach (var t in o.ActiveTiles.Take(1))
            {
                bool hit = seen.Contains((t.X, t.Y)) || (f.InBounds(t.X, t.Y) && !f.ObjectBlocked[t.Y * f.Width + t.X] &&
                    Enumerable.Range(-1, 3).Any(dy => Enumerable.Range(-1, 3).Any(dx => (dx != 0 || dy != 0) && seen.Contains((t.X + dx, t.Y + dy)))));
                if (!hit) n++;
            }
        return n;
    }
}

sealed class RmgStatsCommand : ICommand
{
    public string Name => "rmg-stats";
    public string Help => "rmg-stats [seeds=1] [--threads=N] [--filter=substr] [--max-players]  - generate every template at every size/underground/player count the RMG screen lists it for (exe 0x0090c880), report failures";

    public int Run(ToolContext ctx, string[] args)
    {
        int seeds = args.Length > 0 && int.TryParse(args[0], out var s) ? s : 1;
        int threads = Environment.ProcessorCount / 2;
        string? filter = null;
        bool maxOnly = false;
        foreach (var a in args)
        {
            if (a.StartsWith("--threads=")) threads = int.Parse(a[10..]);
            else if (a.StartsWith("--filter=")) filter = a[9..];
            else if (a == "--max-players") maxOnly = true;
        }
        var db0 = RmgDatabase.Load(new H5.Core.Xdb.XdbLoader(ctx.Fs));
        var jobs = new List<(string T, int Size, bool Ug, int Players, int Seed)>();
        foreach (var t in db0.Templates.Values.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            if (filter != null && !t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            for (int size = 0; size <= 6; size++)
                foreach (bool ug in new[] { false, true })
                    for (int p = maxOnly ? t.MaxPlayers : t.MinPlayers; p <= t.MaxPlayers; p++)
                        if (t.ListedFor(size, ug, false, p))
                            for (int seed = 1; seed <= seeds; seed++) jobs.Add((db0.KeyOf(t), size, ug, p, seed * 7919 + size * 31 + p));
        }
        Console.WriteLine($"{db0.Templates.Count} templates, {jobs.Count} runs on {threads} threads");
        var lines = new string[jobs.Count];
        int ok = 0, fail = 0, unreachable = 0, unreachablePass = 0, unreachablePassUg = 0, next = -1;
        var sw = Stopwatch.StartNew();
        var workers = Enumerable.Range(0, Math.Max(1, threads)).Select(_ => new Thread(() =>
        {
            using var fs = H5.Core.IO.PakFileSystem.OpenInstall(ctx.Install);
            var xdb = new H5.Core.Xdb.XdbLoader(fs);
            var db = RmgDatabase.Load(xdb);
            var catalog = new SharedCatalog(xdb);
            int i;
            while ((i = Interlocked.Increment(ref next)) < jobs.Count)
            {
                var j = jobs[i];
                string head = $"{j.T,-24} size {j.Size} ug {(j.Ug ? 1 : 0)} players {j.Players} seed {j.Seed,6}";
                try
                {
                    var gen = new RmgGenerator(db, new RmgOptions { Template = j.T, Size = j.Size, Underground = j.Ug, Players = j.Players, Seed = j.Seed });
                    var r = gen.Generate();
                    var map = r.ToAdvMap(catalog);
                    var t = db.Find(j.T)!;
                    int startZones = t.Zones.Count(z => z.CanBePlayerStart);
                    int expected = Math.Min(gen.Players, startZones);
                    int towns = r.StartTowns.Count;
                    Interlocked.Add(ref unreachable, r.Unreachable);
                    int up = PassUnreachable(gen, r, map);
                    Interlocked.Add(ref unreachablePass, up);
                    if (gen.HasUnderground) Interlocked.Add(ref unreachablePassUg, up);
                    if (towns < expected) throw new Exception($"only {towns} start towns for {expected} (players {gen.Players}, start zones {startZones})");
                    if (gen.Players != j.Players) throw new Exception($"players resolved to {gen.Players}");
                    Interlocked.Increment(ref ok);
                    lines[i] = $"ok   {head}: {RmgSizes.Names[gen.SizeIndex]}{(gen.HasUnderground ? "+ug" : "")} {map.Objects.Count,5} objects, start towns {towns}, monsters {r.OfKind("AdvMapMonsterShared").Count()}, mines {r.OfKind("AdvMapMineShared").Count()}, unreachable {r.Unreachable} (passability {up}), warnings {r.Warnings.Count}";
                }
                catch (Exception e)
                {
                    Interlocked.Increment(ref fail);
                    lines[i] = $"FAIL {head}: {e.GetType().Name}: {e.Message} @ {e.StackTrace?.Split((char)10).FirstOrDefault()?.Trim()}";
                }
            }
        })).ToList();
        workers.ForEach(w => w.Start());
        workers.ForEach(w => w.Join());
        foreach (var l in lines) Console.WriteLine(l);
        Console.WriteLine($"{ok} ok, {fail} failed, {unreachable} unreachable objects total, {unreachablePass} with the adventure passability ({unreachablePassUg} in underground runs), {sw.Elapsed.TotalSeconds:0.0}s");
        return fail == 0 ? 0 : 2;
    }

    /// <summary>
    /// The generator's own reachability check (RmgGenerator.Finish: per zone, from the town visit tile, else the road
    /// network's start, else the free tile nearest the zone centre) over the adventure map's static passability instead
    /// of the object footprints: terrain kinds (exe 00990800 — chunk 15 holes, cliffs, the underground rock, texture
    /// lakes, the border) plus the blocked object tiles, sea excluded; an access tile on refused terrain counts when a
    /// neighbour is reached (the pathfinder's object map, 009d1410).
    /// </summary>
    static int PassUnreachable(RmgGenerator gen, RmgResult r, AdvMap map)
    {
        int n = 0;
        foreach (var f in gen.Floors)
        {
            var mf = map.Floor(f.Index);
            if (mf == null) continue;
            bool Open(int x, int y) => mf.InBounds(x, y) && !mf.Blocked[y * mf.Width + x] && !mf.IsWater(x, y);
            foreach (var z in f.Zones.Values)
            {
                (int X, int Y)? hub = null;
                var town = r.Objects.FirstOrDefault(o => o.Note == "town" && o.Zone == z.Id && o.Floor == f.Index);
                if (town != null && r.Access.TryGetValue(town, out var ta)) hub = ta;
                else if (z.Network.Count > 0) hub = ((int)z.Network[0].X, (int)z.Network[0].Y);
                hub ??= z.Tiles.Where(t => Open(t.X, t.Y))
                    .OrderBy(t => (t.X - z.CenterX) * (t.X - z.CenterX) + (t.Y - z.CenterY) * (t.Y - z.CenterY))
                    .Select(t => ((int, int)?)t).FirstOrDefault();
                if (hub == null) continue;
                var seen = new HashSet<(int, int)> { hub.Value };
                var queue = new Queue<(int X, int Y)>();
                queue.Enqueue(hub.Value);
                while (queue.Count > 0)
                {
                    var (x, y) = queue.Dequeue();
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if ((dx == 0 && dy == 0) || !Open(nx, ny) || f.Zone[f.At(nx, ny)] != z.Id || !seen.Add((nx, ny))) continue;
                            queue.Enqueue((nx, ny));
                        }
                }
                // An object's action tile is entered over any terrain (009d1410 → 0045d690) from a reached neighbour,
                // unless a multi-tile object blocks it (0045d670).
                bool Entered((int X, int Y) t) => seen.Contains(t) ||
                    (mf.InBounds(t.X, t.Y) && !mf.ObjectBlocked[t.Y * mf.Width + t.X] &&
                     Enumerable.Range(-1, 3).Any(dy => Enumerable.Range(-1, 3).Any(dx => (dx != 0 || dy != 0) && seen.Contains((t.X + dx, t.Y + dy)))));
                foreach (var kv in r.Access.Where(kv => kv.Key.Zone == z.Id && kv.Key.Floor == f.Index && kv.Key.Def.Tag != "AdvMapStaticShared"))
                    if (!Entered(kv.Value)) n++;
            }
        }
        return n;
    }
}

sealed class RmgRefCommand : ICommand
{
    public string Name => "rmg-ref";
    public string Help => "rmg-ref [--all] [--maps=dir] [--only=name] [--diverge] [--trace] [--near=x,y,d] [--reach] [--terrain [--window=x0,y0,x1,y1] [--roadtiles=x0,y0,x1,y1] [--hpoint=x,y] [--hdump=dir]] [--detail]  - the RMG maps in the install's Maps folder next to our generator on the same template/size/seed";

    public int Run(ToolContext ctx, string[] args)
    {
        var db = RmgDatabase.Load(new H5.Core.Xdb.XdbLoader(ctx.Fs));
        // --maps=dir: another folder of maps (the user's second install keeps maps the stock exe generated).
        var mapsDir = args.FirstOrDefault(a => a.StartsWith("--maps="))?.Substring(7) ?? Path.Combine(ctx.Install.Root, "Maps");
        var only = args.FirstOrDefault(a => a.StartsWith("--only="))?.Substring(7);
        // --all: every map of the folder whose sRMGProps still say RMGmap (maps the editor saved again do not), each seed once.
        bool all = args.Contains("--all");
        var seen = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(mapsDir, all ? "*.h5m" : "*RMG*.h5m").Order())
        {
            if (only != null && !Path.GetFileName(file).Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
            using var z = ZipFile.OpenRead(file);
            string Read(string suffix)
            {
                var e = z.Entries.FirstOrDefault(x => x.FullName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
                if (e == null) return "";
                using var s = e.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return H5.Core.Xdb.TextDecoding.Decode(ms.ToArray());
            }
            var desc = Read("mapdesc-text-0.txt");
            var xml = Read("/map.xdb");
            var saved = RmgReference.FromMapXdb(xml);
            if (all && (saved == null || !seen.Add(saved.Template + saved.Seed + saved.Size))) continue;
            var tmpl = Regex.Match(desc, @"template (\S+)").Groups[1].Value;
            var seed = Regex.Match(desc, @"seed is (\d+)").Groups[1].Value;
            var size = int.Parse(Regex.Match(xml, @"<TileX>(\d+)").Groups[1].Value);
            var refCounts = Regex.Matches(xml, @"<Item href=""#n:inline\((\w+)\)").GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.Count());
            Console.WriteLine($"{Path.GetFileName(file)}  {tmpl} {size}x{size} seed {seed}");
            int sizeIndex = Array.IndexOf(RmgSizes.Tiles, size);
            if (db.Find(tmpl) == null || sizeIndex < 0) { Console.WriteLine($"    no template {tmpl} / size {size} ({db.Templates.Count} templates: {string.Join(" ", db.Templates.Values.Take(5).Select(t => t.Name))})"); continue; }
            int players = int.Parse(Regex.Match(desc, @"for (\d+) players").Groups[1].Value);
            int monsters = desc.Contains("weak") ? 0 : desc.Contains("impossible") ? 4 : desc.Contains("very strong") ? 3 : desc.Contains("strong") ? 2 : 1;
            // Player races as on the reference (the setup screen may have fixed them; random and fixed
            // races consume the same draws, and matching races keep town footprints identical).
            var refTowns = Regex.Matches(xml, @"<AdvMapTown[^>]*>(.*?)</AdvMapTown>", RegexOptions.Singleline)
                .Where(m => Regex.IsMatch(m.Groups[1].Value, @"<PlayerID>PLAYER_\d"))
                .Select(m => (Player: int.Parse(Regex.Match(m.Groups[1].Value, @"<PlayerID>PLAYER_(\d)").Groups[1].Value),
                              Race: RaceOf(Regex.Match(m.Groups[1].Value, @"MapObjects/([^.]+)\.").Groups[1].Value),
                              X: int.Parse(Regex.Match(m.Groups[1].Value, @"<x>(\d+)</x>").Groups[1].Value),
                              Y: int.Parse(Regex.Match(m.Groups[1].Value, @"<y>(\d+)</y>").Groups[1].Value)))
                .OrderBy(t => t.Player).ToList();
            int Level(string key, string prefix) => Array.IndexOf(new[] { "MISERABLE", "LITTLE", "NORMAL", "LOTS", "MUCH" },
                Regex.Match(xml, "<" + key + ">" + prefix + "([A-Z]+)<").Groups[1].Value) is var l and >= 0 ? l : 2;
            var opts = new RmgOptions
            {
                Template = tmpl, Size = sizeIndex, Players = players, MonsterLevel = monsters, Seed = (int)uint.Parse(seed),
                ResourceLevel = Level("ResourceMultiplier", "RESOURCE_"), ExpLevel = Level("ExpMultiplier", "EXP_"),
            };
            opts.PlayerRaces.AddRange(refTowns.Select(t => t.Race));
            if (saved != null) opts = saved;
            var gen = new RmgGenerator(db, opts);
            if (args.Contains("--trace")) gen.Trace = s => Console.WriteLine("    trace " + s);
            var r = gen.Generate();
            var ours = RmgShared.Counts(r);
            foreach (var t in refTowns)
            {
                var tz = gen.Zones.FirstOrDefault(zz => zz.Player == t.Player);
                var mine = r.StartTowns.TryGetValue(t.Player - 1, out var o) ? $"({o.X},{o.Y}) q{o.Quarter} anchor {tz?.TownPos} zone {tz?.Id} c=({tz?.CenterX},{tz?.CenterY}) R={tz?.Radius}" : "-";
                Console.WriteLine($"    town P{t.Player} race {t.Race}: ref ({t.X},{t.Y})  ours {mine}");
            }
            {
                // Positions: every object of the stock map (map.xdb order is the exe's creation order) against ours, as
                // (shared, x, y, floor); "same" counts the multiset intersection, "prefix" the leading run in creation order.
                static string Norm(string sh) => sh.Split('#')[0].TrimStart('/').ToLowerInvariant();
                var refObjs = Regex.Matches(xml, @"<Item href=""#n:inline\((\w+)\)[^>]*>(.*?)(?=<Item href=""#n:inline\(|</objects>)", RegexOptions.Singleline)
                    .Select(m => (Kind: m.Groups[1].Value, Body: m.Groups[2].Value))
                    .Select(m => (Shared: Norm(Regex.Match(m.Body, @"<Shared href=""([^""]*)""").Groups[1].Value),
                                  X: int.Parse(Regex.Match(m.Body, @"<x>(-?\d+)</x>").Groups[1].Value),
                                  Y: int.Parse(Regex.Match(m.Body, @"<y>(-?\d+)</y>").Groups[1].Value),
                                  Floor: int.TryParse(Regex.Match(m.Body, @"<Floor>(\d+)</Floor>").Groups[1].Value, out var fl) ? fl : 0))
                    .ToList();
                var ourObjs = r.Objects.Select(o => (Shared: Norm(o.Shared), o.X, o.Y, o.Floor)).ToList();
                var bag = refObjs.GroupBy(o => o).ToDictionary(g => g.Key, g => g.Count());
                int same = 0;
                foreach (var o in ourObjs) if (bag.TryGetValue(o, out var c) && c > 0) { bag[o] = c - 1; same++; }
                int prefix = 0;
                while (prefix < refObjs.Count && prefix < ourObjs.Count && refObjs[prefix] == ourObjs[prefix]) prefix++;
                var refRots = Regex.Matches(xml, @"<Item href=""#n:inline\((\w+)\)[^>]*>(.*?)(?=<Item href=""#n:inline\(|</objects>)", RegexOptions.Singleline)
                    .Select(m => float.Parse(Regex.Match(m.Groups[2].Value, @"<Rot>([^<]*)</Rot>").Groups[1].Value is { Length: > 0 } rs ? rs : "0", System.Globalization.CultureInfo.InvariantCulture)).ToList();
                var turned = Enumerable.Range(0, prefix).Where(i => RmgGenerator.ExeQuarter(refRots[i]) != r.Objects[i].Quarter && r.Objects[i].Angle is float an && MathF.Abs(an - an * 0 - (float)Math.Round(an / 1.5707964f) * 1.5707964f) < 1e-3f).ToList();
                Console.WriteLine($"    positions: same {same} of ref {refObjs.Count} / ours {ourObjs.Count}; creation-order prefix {prefix}; quarter turn differs in the prefix: {turned.Count}{(turned.Count > 0 ? " (first #" + turned[0] + " " + r.Objects[turned[0]].Note + ")" : "")}");
                if (args.FirstOrDefault(a => a.StartsWith("--near=")) is string nw)
                {
                    // Objects of both maps within d of (x, y) (--near=x,y,d), ours with their stamped tiles.
                    var nv = nw.Substring(7).Split(',').Select(int.Parse).ToArray();
                    for (int i = 0; i < Math.Max(refObjs.Count, ourObjs.Count); i++)
                    {
                        if (i < refObjs.Count && Math.Abs(refObjs[i].X - nv[0]) <= nv[2] && Math.Abs(refObjs[i].Y - nv[1]) <= nv[2]) Console.WriteLine($"      ref  #{i} {refObjs[i]}");
                        if (i < ourObjs.Count && Math.Abs(ourObjs[i].X - nv[0]) <= nv[2] && Math.Abs(ourObjs[i].Y - nv[1]) <= nv[2]) Console.WriteLine($"      ours #{i} {ourObjs[i]} {r.Objects[i].Note} q{r.Objects[i].Quarter} blocked {string.Join(" ", r.Objects[i].Def.Blocked.Select(b => RmgGenerator.Rotate(b, r.Objects[i].Quarter)).Select(t => (t.X + r.Objects[i].X, t.Y + r.Objects[i].Y)))} active {string.Join(" ", r.Objects[i].Def.Active.Select(b => RmgGenerator.Rotate(b, r.Objects[i].Quarter)).Select(t => (t.X + r.Objects[i].X, t.Y + r.Objects[i].Y)))}");
                    }
                }
                if (args.Contains("--diverge") && prefix < Math.Min(refObjs.Count, ourObjs.Count))
                    for (int i = Math.Max(0, prefix - 8); i < Math.Min(prefix + 6, Math.Min(refObjs.Count, ourObjs.Count)); i++)
                        Console.WriteLine($"      #{i}: ref {refObjs[i]}  ours {ourObjs[i]} ({r.Objects[i].Note} zone {r.Objects[i].Zone} q{r.Objects[i].Quarter})");
            }
            foreach (var key in refCounts.Keys.Union(ours.Keys).Order())
                Console.WriteLine($"    {key,-16} ref {refCounts.GetValueOrDefault(key),6}   ours {ours.GetValueOrDefault(key),6}");
            if (args.Contains("--reach"))
            {
                // Surface objects whose visit tile no town reaches over the adventure passability (monoliths and gates
                // count as reached), on the stock map and on ours.
                var refMap = new MapLoader(H5.Core.Data.GameDatabase.Load(ctx.Fs), ctx.Fs).Load(MapCatalog.Find(ctx.Fs, ctx.Install, file)!);
                var ourMap = r.ToAdvMap(new SharedCatalog(new H5.Core.Xdb.XdbLoader(ctx.Fs)));
                Console.WriteLine($"    unreachable surface objects (adventure passability, from the towns): ref {RmgReach.Unreached(refMap)}, ours {RmgReach.Unreached(ourMap)}");
                {
                    // Terrain passability (009d1410 kinds) of both maps: road tiles the terrain refuses, and tiles that differ.
                    var f0 = gen.Floors[0]; var rf = refMap.Floor(0)!; var of = ourMap.Floor(0)!; int rb = 0, ob = 0, n = 0, differ = 0;
                    for (int x = 0; x < size; x++)
                        for (int y = 0; y < size; y++)
                        {
                            if (rf.TerrainBlocked(x, y) != of.TerrainBlocked(x, y)) differ++;
                            if ((f0.Flags[f0.At(x, y)] & (TileFlags.MainRoad | TileFlags.MineRoad)) == 0) continue;
                            n++;
                            if (rf.TerrainBlocked(x, y)) rb++;
                            if (of.TerrainBlocked(x, y)) ob++;
                        }
                    Console.WriteLine($"    road tiles {n}: terrain-blocked ref {rb}, ours {ob}; terrain passability differs on {differ} tiles");
                }
            }
            if (args.Contains("--terrain"))
            {
                // Texture layers of the surface (GroundTerrain.bin vs ours): order, tile priority, painted vertices,
                // full-strength vertices and the most frequent weights.
                var te = z.Entries.FirstOrDefault(x => x.FullName.EndsWith("GroundTerrain.bin", StringComparison.OrdinalIgnoreCase));
                if (te != null)
                {
                    using var s = te.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    var rt = H5.Assets.Terrain.TerrainReader.Read(ms.ToArray());
                    void Dump(string who, IEnumerable<(string Tile, byte[] W)> layers)
                    {
                        Console.WriteLine($"    terrain {who}:");
                        foreach (var (tile, w) in layers)
                        {
                            var top = w.Where(v => v != 0).GroupBy(v => v).OrderByDescending(g => g.Count()).Take(6).Select(g => $"{g.Key}x{g.Count()}");
                            Console.WriteLine($"      p{db.Tile(tile)?.Priority,4} {tile,-62} >0 {w.Count(v => v != 0),6} 255 {w.Count(v => v == 255),6}  {string.Join(" ", top)}");
                        }
                    }
                    Dump("ref", rt.Layers.Select(l => (l.TilePath, l.Weights.Data)));
                    Dump("ours", gen.Floors[0].Layers.Select(l => (l.Tile, l.Weights)));
                    // Per layer present on both: vertices painted (> 0) on one side only.
                    foreach (var rl in rt.Layers)
                    {
                        var ol = gen.Floors[0].Layers.FirstOrDefault(l => string.Equals(l.Tile, rl.TilePath, StringComparison.OrdinalIgnoreCase));
                        if (ol == null) continue;
                        int diff = 0;
                        for (int i = 0; i < Math.Min(ol.Weights.Length, rl.Weights.Data.Length); i++) if ((ol.Weights[i] != 0) != (rl.Weights.Data[i] != 0)) diff++;
                        // Per zone of the vertex's tile (min(x, W-1), min(y, H-1)), as the painters attribute it.
                        var perZone = new SortedDictionary<int, int>();
                        var fl0 = gen.Floors[0];
                        for (int i = 0; i < Math.Min(ol.Weights.Length, rl.Weights.Data.Length); i++)
                            if ((ol.Weights[i] != 0) != (rl.Weights.Data[i] != 0))
                            {
                                int vy = i / (size + 1), vx = i % (size + 1);
                                int zid = fl0.Zone[fl0.At(Math.Min(vx, size - 1), Math.Min(vy, size - 1))];
                                perZone[zid] = perZone.GetValueOrDefault(zid) + 1;
                                if (diff < 40) Console.WriteLine($"        vertex ({vx},{vy}) zone {zid}: ref {rl.Weights.Data[i]} ours {ol.Weights[i]}");
                            }
                        Console.WriteLine($"      vertices painted on one side only: {diff,6}  {rl.TilePath}  by zone {string.Join(" ", perZone.Select(kv => kv.Key + ":" + kv.Value))}");
                    }
                    if (args.FirstOrDefault(a => a.StartsWith("--window=")) is string win)
                    {
                        // ASCII view of the road layers (priority >= 240) around a window x0,y0,x1,y1: R both, r ref only, o ours only.
                        var wv = win.Substring(9).Split(',').Select(int.Parse).ToArray();
                        bool Road(string t) => (db.Tile(t)?.Priority ?? 0) >= 240;
                        var rr = rt.Layers.Where(l => Road(l.TilePath)).Select(l => l.Weights.Data).ToList();
                        var oo = gen.Floors[0].Layers.Where(l => Road(l.Tile)).Select(l => l.Weights).ToList();
                        for (int vy = wv[1]; vy <= wv[3]; vy++)
                            Console.WriteLine($"      {vy,3} " + string.Concat(Enumerable.Range(wv[0], wv[2] - wv[0] + 1).Select(vx =>
                            {
                                int i = vy * (size + 1) + vx;
                                bool a = rr.Any(w => w[i] != 0), b = oo.Any(w => w[i] != 0);
                                return a && b ? 'R' : a ? 'r' : b ? 'o' : '.';
                            })));
                    }
                    if (args.FirstOrDefault(a => a.StartsWith("--roadtiles=")) is string rtw)
                    {
                        // Main-road tiles (--roadtiles=x0,y0,x1,y1): on the stock map a tile whose four corners carry a RoadTile layer
                        // (diagonal neighbours can fake one), ours from flag 8. '#' both, 'r' stock only, 'o' ours only; else ours
                        // 'X' flag 2, '+' flag 0x20.
                        var wv = rtw.Substring(12).Split(',').Select(int.Parse).ToArray();
                        var mainTiles = gen.Zones.Select(zz => db.Race(zz.Preset).RoadTile).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        bool Road(string t) => mainTiles.Contains(t);
                        var rr = rt.Layers.Where(l => Road(l.TilePath)).Select(l => l.Weights.Data).ToList();
                        bool V(int vx, int vy) => rr.Any(w => w[vy * (size + 1) + vx] != 0);
                        var f0 = gen.Floors[0];
                        Console.WriteLine("      " + string.Concat(Enumerable.Range(wv[0], wv[2] - wv[0] + 1).Select(x => (char)('0' + x % 10))));
                        for (int ty = wv[1]; ty <= wv[3]; ty++)
                            Console.WriteLine($"  {ty,3} " + string.Concat(Enumerable.Range(wv[0], wv[2] - wv[0] + 1).Select(tx =>
                            {
                                bool a = V(tx, ty) && V(tx + 1, ty) && V(tx, ty + 1) && V(tx + 1, ty + 1);
                                int fl = f0.Flags[f0.At(tx, ty)];
                                bool b = (fl & TileFlags.MainRoad) != 0;
                                return a && b ? '#' : a ? 'r' : b ? 'o' : fl == TileFlags.Blocked ? 'X' : (fl & TileFlags.ObjectPath) != 0 ? '+' : '.';
                            })));
                    }
                    static string Hs(float[] h) => $"heights min {h.Min():0.00} max {h.Max():0.00} mean {h.Average():0.000}, distinct {h.Distinct().Count()}";
                    Console.WriteLine($"    ref  {Hs(rt.Heights!.Data)}");
                    Console.WriteLine($"    ours {Hs(gen.Floors[0].Heights)}");
                    // Vertex by vertex: heights (chunk 5), the depth grid (chunk 10) and every layer's weights (by tile).
                    static string Diff(IReadOnlyList<double> a, IReadOnlyList<double> b, string fmt)
                    {
                        if (a.Count != b.Count) return $"sizes {a.Count} / {b.Count}";
                        double mx = 0, sum = 0; int n = 0, at = -1;
                        for (int i = 0; i < a.Count; i++)
                        {
                            double d = Math.Abs(a[i] - b[i]);
                            if (d != 0) n++;
                            sum += d;
                            if (d > mx) { mx = d; at = i; }
                        }
                        return $"differ {n} / {a.Count}, max {mx.ToString(fmt)} (at {at}), mean {(sum / Math.Max(1, a.Count)).ToString(fmt)}";
                    }
                    var f0h = gen.Floors[0];
                    if (args.FirstOrDefault(a => a.StartsWith("--hdump="))?.Substring(8) is string hd)
                    {
                        // --hdump=dir: ref heights, our heights, our flags, border distances, zones (raw little-endian), our surface objects.
                        string bn = Path.Combine(hd, Path.GetFileNameWithoutExtension(file));
                        File.WriteAllBytes(bn + ".ref.f32", rt.Heights!.Data.SelectMany(BitConverter.GetBytes).ToArray());
                        File.WriteAllBytes(bn + ".our.f32", f0h.Heights.SelectMany(BitConverter.GetBytes).ToArray());
                        File.WriteAllBytes(bn + ".flags.i32", f0h.Flags.Select(v => (int)v).SelectMany(BitConverter.GetBytes).ToArray());
                        File.WriteAllBytes(bn + ".bd.i32", f0h.BorderDist.Select(v => (int)v).SelectMany(BitConverter.GetBytes).ToArray());
                        File.WriteAllBytes(bn + ".zone.i32", f0h.Zone.Select(v => (int)v).SelectMany(BitConverter.GetBytes).ToArray());
                        File.WriteAllLines(bn + ".objs.txt", r.Objects.Where(o => o.Floor == 0).Select(o =>
                            $"{o.Def.Tag}\t{o.Def.Type}\t{o.Shared}\t{o.X}\t{o.Y}\t{RmgGenerator.ExeQuarter(o.Rot)}\t" +
                            string.Join(" ", o.Def.Blocked.Select(t => RmgGenerator.Rotate(t, RmgGenerator.ExeQuarter(o.Rot))).Select(t => $"{t.X},{t.Y}")) + "\t" +
                            string.Join(" ", o.Def.Active.Select(t => RmgGenerator.Rotate(t, RmgGenerator.ExeQuarter(o.Rot))).Select(t => $"{t.X},{t.Y}"))));
                    }
                    Console.WriteLine($"    diff heights: {Diff(rt.Heights!.Data.Select(v => (double)v).ToList(), f0h.Heights.Select(v => (double)v).ToList(), "0.000000")}");
                    if (rt.HalfTileMap != null)
                        Console.WriteLine($"    diff depth:   {Diff(rt.HalfTileMap.Data.Select(v => (double)v).ToList(), f0h.Depth.Select(v => (double)v).ToList(), "0.000")}");
                    {
                        int lw = 0, ln = 0; double lmx = 0, lsum = 0;
                        foreach (var rl in rt.Layers)
                        {
                            var ol = f0h.Layers.FirstOrDefault(l => string.Equals(l.Tile, rl.TilePath, StringComparison.OrdinalIgnoreCase));
                            var ow = ol?.Weights ?? new byte[rl.Weights.Data.Length];
                            for (int i = 0; i < Math.Min(ow.Length, rl.Weights.Data.Length); i++)
                            {
                                int d = Math.Abs(ow[i] - rl.Weights.Data[i]);
                                if (d != 0) lw++;
                                ln++; lsum += d; lmx = Math.Max(lmx, d);
                            }
                        }
                        Console.WriteLine($"    diff weights: differ {lw} / {ln}, max {lmx}, mean {lsum / Math.Max(1, ln):0.0000}");
                    }
                    // Objects whose 0x00913850 points carry one height (levelled and not touched afterwards).
                    static (string, int) Levelled(IEnumerable<(SharedDef D, int X, int Y, float Rot)> objs, float[] h, int w)
                    {
                        int n = 0, k = 0;
                        var spreads = new List<float>();
                        foreach (var (d, x, y, rot) in objs)
                        {
                            if (d.Tag == "AdvMapStaticShared" || d.Blocked.Count + d.Active.Count == 0) continue;
                            if (d.Tag == "AdvMapTownShared" && d.TownType == "TOWN_ACADEMY") continue;
                            if (d.Tag == "AdvMapDwellingShared" && d.Type is "BUILDING_WORKSHOP" or "BUILDING_STONE_PARAPET" or "BUILDING_GOLEM_FORGE" or "BUILDING_ACADEMY_MILITARY_POST") continue;
                            int q = RmgGenerator.ExeQuarter(rot);
                            var pts = RmgGenerator.LevelPoints(x, y, RmgGenerator.LevelTiles(d).Select(t => RmgGenerator.Rotate(t, q)))
                                .Where(p => p.X >= 0 && p.Y >= 0 && p.X <= w && p.Y <= w).Select(p => h[p.Y * (w + 1) + p.X]).ToList();
                            n++;
                            if (pts.Distinct().Count() == 1) k++;
                            if (pts.Count > 0) spreads.Add(pts.Max() - pts.Min());
                        }
                        spreads.Sort();
                        return ($"{k} one height, spread median {spreads[spreads.Count / 2]:0.000} < 0.1: {spreads.Count(v => v < 0.1f)}", n);
                    }
                    var refMap = new MapLoader(H5.Core.Data.GameDatabase.Load(ctx.Fs), ctx.Fs).Load(MapCatalog.Find(ctx.Fs, ctx.Install, file)!);
                    var (rk, rn) = Levelled(refMap.Objects.Where(o => o.Pos.Floor == 0 && o.Shared != null).Select(o => (o.Shared!, o.Pos.X, o.Pos.Y, o.Rot)), rt.Heights!.Data, size);
                    var (ok2, on) = Levelled(r.Objects.Where(o => o.Floor == 0).Select(o => (o.Def, o.X, o.Y, o.Rot)), gen.Floors[0].Heights, size);
                    Console.WriteLine($"    levelling (heights over each object's 0x00913850 points): ref {rk} / {rn}, ours {ok2} / {on}");
                    if (args.FirstOrDefault(a => a.StartsWith("--hpoint=")) is string hp)
                    {
                        // Objects (creation order) whose 0x00913850 points include vertex x,y; ours with their index.
                        var pv = hp.Substring(9).Split(',').Select(int.Parse).ToArray();
                        int idx = 0;
                        foreach (var o in r.Objects)
                        {
                            idx++;
                            if (o.Floor != 0) continue;
                            var pts = RmgGenerator.LevelPoints(o.X, o.Y, RmgGenerator.LevelTiles(o.Def).Select(t => RmgGenerator.Rotate(t, RmgGenerator.ExeQuarter(o.Rot))));
                            if (pts.Contains((pv[0], pv[1])))
                                Console.WriteLine($"      ours #{idx} {o.Shared} ({o.X},{o.Y}) q{RmgGenerator.ExeQuarter(o.Rot)} {o.Def.Tag} {o.Def.Type}: " +
                                    string.Join(" ", pts.Where(p => p.X >= 0 && p.Y >= 0 && p.X <= size && p.Y <= size).Select(p => $"{rt.Heights!.Data[p.Y * (size + 1) + p.X]:0.0000}/{gen.Floors[0].Heights[p.Y * (size + 1) + p.X]:0.0000}")));
                        }
                    }
                }
            }
            if (args.Contains("--detail"))
            {
                // Per shared object (buildings, treasures, artifacts, shrines): Shared href of each inline object.
                var refShared = Regex.Matches(xml, @"<Item href=""#n:inline\((AdvMap(?:Building|Treasure|Artifact|Shrine|Dwelling))\)[^>]*>.*?<Shared href=""([^""#]+)", RegexOptions.Singleline)
                    .GroupBy(m => m.Groups[2].Value.TrimStart('/')).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                var ourShared = r.Objects.Where(o => o.Def.Tag is "AdvMapBuildingShared" or "AdvMapTreasureShared" or "AdvMapArtifactShared" or "AdvMapShrineShared" or "AdvMapDwellingShared")
                    .GroupBy(o => o.Shared.TrimStart('/')).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                foreach (var key in refShared.Keys.Union(ourShared.Keys, StringComparer.OrdinalIgnoreCase).Distinct(StringComparer.OrdinalIgnoreCase).Order())
                    Console.WriteLine($"      {key,-70} ref {refShared.GetValueOrDefault(key),4}   ours {ourShared.GetValueOrDefault(key),4}");
            }
        }
        return 0;
    }

    static int RaceOf(string town) => town switch
    {
        "Heaven" => 3, "Preserve" => 4, "Academy" => 5, "Dungeon" => 6, "Necromancy" => 7, "Inferno" => 8,
        "Fortress" => 9, "Orc_Stronghold" => 10, _ => 1,
    };
}
