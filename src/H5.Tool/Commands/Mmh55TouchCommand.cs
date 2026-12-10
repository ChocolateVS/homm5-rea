using System.Text.Json;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Scripting.Runtime;

namespace H5.Tool.Commands;

/// <summary>
/// MMH 5.5 coverage probe (docs/mmh55/COVERAGE.md): starts a map with the scripts (single player, one human), then
/// makes the human's first hero touch every object an OBJECT_TOUCH trigger was set on (MakeHeroInteractWithObject,
/// exe 0x005d2220: a visit without moving), answering every script dialog with yes and resolving battles by quick
/// combat. Per handler it reports how many objects were touched, the script errors of ours, the dialogs opened and
/// what changed (hero fields, the player's resources, the object's owner).
/// </summary>
sealed class Mmh55TouchCommand : ICommand
{
    public string Name => "mmh55-touch";
    public string Help => "mmh55-touch <map> [seed=1] [--max=N per handler] [--h55-set=H55_Name=value] [-v]  - touch every object MMH55's scripts took over (OBJECT_TOUCH) and report errors/effects per handler";

    public int Run(ToolContext ctx, string[] args)
    {
        if (args.Length < 1) { Console.WriteLine(Help); return 1; }
        var pos = args.Where(a => !a.StartsWith('-')).ToArray();
        ulong seed = pos.Length > 1 ? ulong.Parse(pos[1]) : 1;
        int max = args.FirstOrDefault(a => a.StartsWith("--max=")) is { } m ? int.Parse(m[6..]) : 3;
        bool verbose = args.Contains("-v");
        var core = H5.Core.Data.GameDatabase.Load(ctx.Fs);
        var db = H5.Adventure.Data.AdventureDb.Load(core, ctx.Fs);
        var loader = new MapLoader(core, ctx.Fs);
        var ids = new EnumTables(ctx.Fs);
        var mref = MapCatalog.Find(ctx.Fs, ctx.Install, pos[0]) ?? throw new ArgumentException("map not found");
        using var files = mref.Open(ctx.Fs);
        var map = loader.Load(files);
        var (g, _) = H5.Adventure.Engine.Adventure.NewGame(db, map, GameSetup.AllPlayers(map, humans: 1, seed));
        var host = AdventureScripting.Create(g, files, ids, loader.Catalog);
        host.AutoAnswerUi = true;
        var sets = args.Where(x => x.StartsWith("--h55-set=")).Select(x => x["--h55-set=".Length..].Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        if (sets.Count > 0) host.SettingOverrides = sets;
        string? src = null;
        if (map.ScriptPath != null && files.TryReadAllBytes(map.ScriptPath, out var b)) src = ScriptText.FromBytes(b);
        host.Start(map.ScriptPath, src);
        host.Tick(40);
        int startErrors = host.Errors.Count;
        Console.WriteLine($"{mref.Id}: startup errors {host.Errors.Count(e => !ScriptRunCommand.IsStockError(e))} (+{host.Errors.Count(ScriptRunCommand.IsStockError)} stock)");
        foreach (var e in host.Errors.Where(e => !ScriptRunCommand.IsStockError(e)).Distinct().Take(10)) Console.WriteLine("    " + e);

        var hero = g.S.Heroes.FirstOrDefault(h => h.Alive && h.Owner >= 0 && g.Player(h.Owner) is { Human: true } && h.InTown == -1)
            ?? g.S.Heroes.FirstOrDefault(h => h.Alive && h.Owner >= 0 && g.Player(h.Owner) is { Human: true });
        if (hero == null) { Console.WriteLine("no human hero on the map"); return 1; }
        var player = g.Player(hero.Owner)!;
        // A strong army so guarded objects (banks) are won and the hero lives on to touch the next object.
        host.L.DoString($"AddHeroCreatures(\"{hero.DefId}\", CREATURE_ARCHANGEL, 300);", "mmh55-touch");
        host.Tick(2);
        Console.WriteLine($"hero {hero.DefId} of player {hero.Owner + 1}; OBJECT_TOUCH triggers {host.World.Triggers.Count(t => t.Key.StartsWith("4|"))}");

        var touches = host.World.Triggers.Where(t => t.Key.StartsWith("4|")).Select(t => (Obj: t.Key[2..], Fn: t.Value))
            .GroupBy(t => t.Fn).OrderBy(gr => gr.Key, StringComparer.Ordinal).ToList();
        var json = new JsonSerializerOptions { IncludeFields = true };
        int bad = 0;
        var only = args.FirstOrDefault(a => a.StartsWith("--only="))?[7..];
        foreach (var gr in touches)
        {
            if (only != null && gr.Key != only) continue;
            int n = 0, errs = 0, ui = 0;
            var changed = new SortedSet<string>(StringComparer.Ordinal);
            var errTexts = new List<string>();
            foreach (var (objName, _) in gr.Take(max))
            {
                var obj = g.ObjectByName(objName);
                if (obj == null || !hero.Alive) continue;
                for (int r = 0; r < 7; r++) player.Purse[r] = Math.Max(player.Purse[r], r == 6 ? 200000 : 200);
                var heroBefore = JsonSerializer.Serialize(hero, json);
                var purseBefore = (int[])player.Purse.R.Clone();
                int ownerBefore = g.S.Obj(obj.Index).Owner, eBefore = host.Errors.Count;
                int uiBefore = host.Events.Count(e => e.Kind == "ui_request");
                // The player's visit: the hero stands on the object's active tile and is ordered to its own tile
                // (MoveHeroCmd to the hero's tile visits it), so disabled objects fire OBJECT_TOUCH as on a walk.
                var at = obj.ActiveTiles.FirstOrDefault(obj.Pos);
                if (g.S.Battle == null && g.S.Choice == null && g.S.CurrentPlayer != hero.Owner)
                    for (int guard = 0; guard < 20 && g.S.CurrentPlayer != hero.Owner; guard++) host.Apply(new EndTurnCmd { Player = g.S.CurrentPlayer });
                host.L.DoString($"SetObjectPosition(\"{hero.DefId}\", {at.X}, {at.Y}, {at.Floor});", "mmh55-touch");
                hero.MovePoints = Math.Max(hero.MovePoints, 2000);
                int gevBefore = host.GameEvents.Count, logBefore = host.Log.Count;
                var visit = host.Apply(new MoveHeroCmd(hero.Id, hero.Pos) { Player = hero.Owner });
                if (!visit.Ok && verbose) Console.WriteLine($"   {objName}: visit refused: {visit.Error} (hero at {hero.Pos}, object tile {at})");
                host.Tick(20);
                for (int guard = 0; guard < 8 && (g.S.Battle != null || g.S.Choice != null); guard++)
                {
                    if (g.S.Battle != null) host.Apply(QuickCombat.Resolve(g, seed + (ulong)guard));
                    else host.Apply(new AnswerChoiceCmd(Accept: true, Option: 0) { Player = g.Current.Index });
                    host.Tick(10);
                }
                while (hero.Alive && hero.PendingLevelUps.Count > 0 && host.Apply(new ChooseLevelUpCmd(hero.Id, 0) { Player = hero.Owner }).Ok) { }
                n++;
                var own = host.Errors.Skip(eBefore).Where(e => !ScriptRunCommand.IsStockError(e)).ToList();
                errs += own.Count;
                errTexts.AddRange(own);
                ui += host.Events.Count(e => e.Kind == "ui_request") - uiBefore;
                if (hero.Alive)
                {
                    using var a = JsonDocument.Parse(heroBefore);
                    using var c = JsonDocument.Parse(JsonSerializer.Serialize(hero, json));
                    foreach (var p in c.RootElement.EnumerateObject())
                        if (!a.RootElement.TryGetProperty(p.Name, out var q) || q.GetRawText() != p.Value.GetRawText()) changed.Add(p.Name);
                }
                else changed.Add("HERO DIED");
                for (int r = 0; r < 7; r++) if (player.Purse[r] != purseBefore[r]) changed.Add(Purse.Names[r]);
                if (g.S.Obj(obj.Index).Owner != ownerBefore) changed.Add("owner");
                if (g.ObjectByName(objName) == null) changed.Add("removed");
                if (verbose) Console.WriteLine($"   {objName} kind {obj.Kind} owner {ownerBefore}->{g.S.Obj(obj.Index).Owner} disabled {host.World.DisabledObjects.ContainsKey(obj.Index)}; visit {(visit.Ok ? string.Join(",", visit.Events.Select(e => e.GetType().Name)) : visit.Error)}; script events {string.Join(",", host.GameEvents.Skip(gevBefore).Select(e => e.GetType().Name))}; log: {string.Join(" | ", host.Log.Skip(logBefore).Take(6))}");
            }
            if (errs > 0) bad++;
            changed.Remove("Pos"); changed.Remove("PathCache");
            Console.WriteLine($"{gr.Key,-32} objects {gr.Count(),3} touched {n,2} errors {errs,2} dialogs {ui,2} changed [{string.Join(",", changed)}]");
            foreach (var e in errTexts.Distinct().Take(verbose ? 10 : 2)) Console.WriteLine("      " + e);
        }
        Console.WriteLine($"handlers {touches.Count}, with errors of ours {bad}");
        return bad == 0 ? 0 : 1;
    }
}
