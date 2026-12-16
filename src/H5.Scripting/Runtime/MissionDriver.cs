using System.Text.RegularExpressions;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Scripting.Runtime;

/// <summary>
/// Dev / tests: drives a scripted (campaign) mission towards its end without a client, to prove it can be completed.
/// The human's heroes get an army no guard can stop and unlimited movement; each round the driver walks a hero with
/// ordinary move commands (so the engine's visits, captures, battles and the region / object / hero triggers happen as
/// in play) to the map script's trigger targets, the objects, heroes and regions the script names, the hostile towns and
/// heroes, and — when nothing moves on — the map's artifacts and the remaining named objects. Only after three days
/// without progress may it place a hero next to an unreachable target (SetObjectPosition; counted in
/// <see cref="Teleports"/>). An active BUILD_BUILDING_IN_TOWN / BUILD_TOWN_LEVEL objective gets resources and a building
/// a day. A round without progress ends the day; computer players pass their turns, their level-ups answered. Blocked
/// regions (SetRegionBlocked) are respected; objects the script disabled without a touch trigger are left alone. Map
/// scripts' UI requests are answered "yes" (AutoAnswerUi). The result says how the game ended.
/// </summary>
public sealed class MissionDriver
{
    public Adventure.Engine.Adventure G { get; }
    public AdventureScripting H { get; }
    public int Me { get; }
    public int MaxDays { get; init; } = 150;
    public int MaxActions { get; init; } = 1500;
    public readonly List<string> Log = new();
    public bool Verbose { get; init; }
    readonly string _src;
    ulong _seed = 1;
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    int _actions;

    public MissionDriver(Adventure.Engine.Adventure g, AdventureScripting h, string? scriptSource)
    {
        G = g;
        H = h;
        Me = g.S.Players.First(p => p.Human).Index;
        _src = scriptSource ?? "";
        h.AutoAnswerUi = true;
        h.HaltWhenFinished = true;
        // The battles are fought with their combat scripts, as the combat screen fights them (FUN_0054c2f0: single player,
        // a battle the human takes part in): MMH C2M2's final battle sets C2M2_VeyerDefeated, which the map waits for.
        g.BattleScripts ??= battle =>
        {
            var pb = g.S.Battle;
            if (pb == null || !CombatScripting.ScriptsAllowed(h.Multiplayer, h.Hotseat)) return null;
            bool human = g.S.Heroes.Any(x => (x.Id == pb.AttackerHero || x.Id == pb.DefenderHero) && g.Player(x.Owner) is { Human: true })
                || pb.DefenderObject >= 0 && g.S.Town(pb.DefenderObject) is { } t && g.Player(t.Owner) is { Human: true };
            if (!human) return null;
            var cs = h.CreateCombatScripts(battle);
            cs.SegmentsPerCommand = 1;
            CombatHosts.Add(cs);
            return cs;
        };
    }

    /// <summary>The combat scripts of the battles fought (their errors are the combat's).</summary>
    public readonly List<CombatScripting> CombatHosts = new();

    public enum Outcome { Won, Lost, Stuck }

    public sealed record Result(Outcome Outcome, int Day, int Actions, string Reason, List<string> OpenPrimaries);

    PlayerState MeP => G.S.Players.First(p => p.Index == Me);

    bool Over => G.S.Finished || !MeP.Alive;

    Result Finish(string reason)
    {
        var open = OpenPrimaries();
        if (G.S.Finished && G.S.WinnerTeam is { } t && t == MeP.Team && MeP.Alive) return new(Outcome.Won, G.S.Day, _actions, reason, open);
        if (Over) return new(Outcome.Lost, G.S.Day, _actions, reason, open);
        return new(Outcome.Stuck, G.S.Day, _actions, reason, open);
    }

    /// <summary>The human's primary objectives not completed (engine objectives, not ignored, named).</summary>
    public List<string> OpenPrimaries() => G.Objectives
        .Where(o => o.Player == Me && !o.Secondary && !o.Ignore && o.Name.Length > 0 && o.State != Adventure.Engine.Adventure.ObjCompleted)
        .Select(o => $"{o.Name}={o.State}").ToList();

    void Note(string s)
    {
        Log.Add($"[day {G.S.Day}] {s}");
        if (Verbose) Console.WriteLine($"    {_clock.Elapsed.TotalSeconds,6:F1}s [day {G.S.Day}] {s}");
    }

    /// <summary>Runs the scripts until nothing waits: blocked game, pending battle / choice / level-ups.</summary>
    void Settle(int segments = 25)
    {
        int blockedTicks = 0;
        // A battle opened by the last command is fought before script time goes on: the adventure scripts do not run
        // during a combat (A2C1M4's portal guards: the OBJECT_TOUCH handler sleeps, then asks whether the guard still exists).
        Resolve();
        H.Tick(segments);
        for (int round = 0; round < 400 && !Over; round++)
        {
            bool busy = Resolve();
            if (!busy && !H.World.GameBlocked) break;
            // A blocked game (BlockGame) only advances script time, like the original; the open windows are answered.
            if (H.World.GameBlocked) { if (blockedTicks > 3000) break; H.Tick(10); blockedTicks += 10; }
            else if (_levelUpAnswered) H.Tick(20);
        }
        if (H.World.GameBlocked && !_blockedNoted) { _blockedNoted = true; Note($"game stays blocked by the scripts ({H.World.GameBlocks}); heroes {string.Join(" ", G.S.Heroes.Where(x => x.Alive && x.Owner == Me).Select(x => $"{x.DefId}@{x.Pos} lvlups {x.PendingLevelUps.Count}"))}; log {string.Join(" | ", H.Log.Where(l => l.Contains("path") || l.Contains("ERROR")).TakeLast(6))}"); }
    }

    /// <summary>Answers the open battle, choice and level-ups (a human would); true when something was answered.</summary>
    bool _levelUpAnswered;

    bool Resolve()
    {
        bool busy = false;
        if (G.S.Battle != null)
        {
            int def = G.S.Battle.DefenderObject;
            string who = Verbose ? $"{G.S.Hero(G.S.Battle.AttackerHero)?.DefId} vs {G.BattleDefenderHero(G.S.Battle)?.DefId}{(G.BattleDefenderHero(G.S.Battle) is { } dh ? $"@({dh.Pos.X},{dh.Pos.Y}){(dh.InTown >= 0 ? $" in {G.Map.Objects[dh.InTown].Name}" : "")}" : "")} at ({G.S.Battle.Where.X},{G.S.Battle.Where.Y})" : "";
            if (Verbose && G.S.Choice is { } open)
                Note($"battle of {G.S.Hero(G.S.Battle.AttackerHero)?.DefId} at {G.S.Battle.Where} while the {open.Kind} choice of {G.S.Hero(open.Hero)?.DefId} is open");
            ResolveBattleCmd cmd = null!;
            H5.Combat.Battle? fought = null;
            foreach (var _ in QuickCombat.ResolveSteps(G, _seed++, null, c => cmd = c, b => fought = b)) { }
            var res = H.Apply(cmd);
            if (Verbose) Note($"battle {who} {(def >= 0 ? G.Map.Objects[def].Name : "")} {(res.Ok ? $"resolved, side {cmd.WinnerSide} won ({cmd.EndReason})" : res.Error)}" +
                (cmd.WinnerSide == 1 && fought != null ? $" phase {fought.State.Phase} turns {fought.State.TurnCounter} units {string.Join(" ", fought.State.Units.Select(u => $"{u.Side}:{u.CreatureId}x{u.Count}"))}" : ""));
            busy = res.Ok;
        }
        else if (G.S.Choice is { } c)
        {
            // A Sanctuary is not entered: inside, the hero's movement is 0 (00b49ee0) and every further walk that day ends
            // at its door with the same question (MMH55 C5M1: Heam held at (64,69) with 0 MP, answering "yes" all day).
            var res = H.Apply(new AnswerChoiceCmd(c.Kind != "sanctuary") { Player = G.Current.Index });
            if (Verbose) Note($"choice {c.Kind}: {(res.Ok ? "ok" : res.Error)}");
            busy = res.Ok;
        }
        // One level per answer, then script time goes on (Settle): each level-up box is answered on its own (00b575d0
        // rolls the next level only after the choice) and a player takes time over it, so a script polling the level
        // sees every level in turn (MMH C6M1's ZehirGettingLevel waits for GetHeroLevel == 10 exactly; answering a
        // three-level battle at once jumped from 9 to 12 and the objective never completed).
        _levelUpAnswered = false;
        foreach (var h in G.S.Heroes.Where(h => h.Alive && h.PendingLevelUps.Count > 0 && G.Player(h.Owner) != null).ToList())
            if (H.Apply(new ChooseLevelUpCmd(h.Id, 0) { Player = h.Owner }).Ok) busy = _levelUpAnswered = true;
        return busy;
    }

    /// <summary>An army no map guard stands up to: every stack × 100 (at least 300).</summary>
    void Empower()
    {
        foreach (var h in G.S.Heroes.Where(h => h.Alive && h.Owner == Me))
        {
            if (h.Army.StackCount() == 0) continue;
            foreach (var s in h.Army.Live()) if (s.Count < 3000) s.Count = Math.Min(3000, Math.Max(300, s.Count * 100));
        }
    }

    bool _blockedNoted;
    int _blockedRounds, _dayStuck;
    readonly HashSet<string> _powered = new();

    void Refresh(HeroState h)
    {
        if (h.Army.StackCount() > 0 && _powered.Add($"{h.Id}:{string.Join(",", h.Army.Live().Select(s => s.Creature))}")) Empower();
        // Losses are made good before every walk: a long row of battles (and a town's garrison the script grows) wore
        // the army down until a siege was lost (A2C3M4, Zehir at the first hostile town).
        foreach (var s in h.Army.Live()) if (s.Count < 3000) s.Count = 3000;
        h.MovePoints = Math.Max(h.MovePoints, 100000);
    }

    IEnumerable<HeroState> MyHeroes() => G.S.Heroes.Where(h => h.Alive && h.Owner == Me && h.Army.StackCount() > 0)
        .OrderByDescending(h => h.Experience).ThenBy(h => h.Id);

    /// <summary>A signature of what scripts and objectives care about; a change counts as progress.</summary>
    string Signature()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var o in G.Objectives) sb.Append(o.Name).Append(o.Player).Append(o.State).Append(o.Visible ? 1 : 0).Append(';');
        foreach (var kv in H.World.Objectives.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.Append(kv.Key).Append(kv.Value.State).Append(';');
        foreach (var k in H.World.Triggers.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.Append(k.Key).Append('=').Append(k.Value).Append(';');
        foreach (var k in H.World.BlockedRegions.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.Append(k.Key).Append(';');
        foreach (var h in G.S.Heroes.Where(h => h.Alive).OrderBy(h => h.Id)) sb.Append(h.DefId).Append(h.Owner).Append(';');
        foreach (var t in G.S.Towns.OrderBy(t => t.Object)) sb.Append(t.Owner).Append(',');
        return sb.ToString();
    }

    // ------------------------------------------------------------------ targets

    abstract record Target(string Key);
    sealed record RegionTarget(string Key, MapRegion Region) : Target(Key);
    sealed record ObjectTarget(string Key, int Object) : Target(Key);
    sealed record HeroTarget(string Key, string Hero) : Target(Key);
    sealed record CaravanTarget(string Key, int Caravan) : Target(Key);
    sealed record GrailTarget(string Key, Tile At) : Target(Key);

    List<string>? _literals;

    IEnumerable<string> Literals() => _literals ??= Regex.Matches(_src, "\"([^\"\\n]{1,80})\"|'([^'\\n]{1,80})'")
        .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct().ToList();

    Target? ByName(string name)
    {
        if (H.Data.RegionByName.TryGetValue(name, out var r)) return new RegionTarget("R:" + name, r);
        if (G.HeroByName(name) is { } h)
            return h.Owner == Me || MustSurvive(h.DefId) || Scripted(h) && _stuck < 2 && !H.World.Triggers.ContainsKey($"{TriggerTypes.HeroTouch}|{name}") ? null : new HeroTarget("H:" + name, name);
        // An object the scripts disabled (SetObjectEnabled nil) without a touch trigger is scenery for a cut-scene: leave it
        // (A2C2M3's civil-war soldiers; the scene errors when one is gone and keeps the game blocked).
        if (G.ObjectByName(name) is { } o && o.Kind != ObjectKind.Hero &&
            (G.ScriptHooks?.DisabledObjectMode(o) == null || H.World.Triggers.ContainsKey($"{TriggerTypes.ObjectTouch}|{name}")))
            return new ObjectTarget("O:" + name, o.Index);
        return null;
    }

    int _stuck;

    bool Scripted(HeroState h) => !h.AiEnabled && h.Owner >= 0 && h.Owner != Me && !G.ArePlayersAllied(h.Owner, Me);

    List<Target> Targets(int stuck)
    {
        _stuck = stuck;
        var list = new List<Target>();
        // The script's triggers (Trigger()) and the editor-set ones.
        foreach (var key in H.World.Triggers.Keys.ToList())
        {
            var parts = key.Split('|', 2);
            if (parts.Length < 2 || parts[1].Length == 0 || !int.TryParse(parts[0], out int type)) continue;
            if (type is TriggerTypes.RegionEnterAndStop or TriggerTypes.RegionEnterWithoutStop or TriggerTypes.ObjectTouch
                or TriggerTypes.ObjectCapture or TriggerTypes.HeroTouch or TriggerTypes.TownHeroDeploy)
                if (ByName(parts[1]) is { } t && !(t is RegionTarget rt && (Losing(rt.Region) || Premature(rt.Region)))) list.Add(t);
        }
        foreach (var r in H.Data.Regions.Where(r => (r.EnterAndStop.Length > 0 || r.EnterWithoutStop.Length > 0) && !Losing(r) && !Premature(r)))
            list.Add(new RegionTarget("R:" + r.Name, r));
        foreach (var o in G.Map.Objects.Where(o => o.Name.Length > 0 && H.Data.ObjectTriggers.ContainsKey(o.Uid)))
            if (ByName(o.Name) is { } t) list.Add(t);
        // Hostile towns and heroes.
        foreach (var t in G.S.Towns.Where(t => t.Owner != Me && !G.ArePlayersAllied(t.Owner, Me)))
            list.Add(new ObjectTarget("T:" + t.Object, t.Object));
        // A hostile hero the scripts took from the AI (EnableHeroAI nil) is an actor of a scene to come: fought only when
        // nothing else moves on (A1C1M5's Sarge: killed early, the scene that walks him errors and never unblocks the game).
        foreach (var h in G.S.Heroes.Where(h => h.Alive && h.Owner >= 0 && h.Owner != Me && !G.ArePlayersAllied(h.Owner, Me) && !MustSurvive(h.DefId) && !(Scripted(h) && stuck < 2)))
            list.Add(new HeroTarget("H:" + h.DefId, h.DefId));
        // Hostile caravans with an army (A1C2M3's script caravan, prim3 "intercept the caravan").
        foreach (var c in G.S.Caravans.Where(c => c.Owner != Me && (c.Owner < 0 || !G.ArePlayersAllied(c.Owner, Me)) && c.Army.Live().Any()))
            list.Add(new CaravanTarget("C:" + c.Id, c.Id));
        // The buried Grail, when the script asks about it (C1M5 prim3, C4M2, A2C3M2): the driver knows where it lies and digs.
        if (G.S.Grail is { } grail && !G.S.GrailFound && Regex.IsMatch(_src, "GRAIL|GRAAL|[Gg]rail|[Gg]raal"))
            list.Add(new GrailTarget("G:grail", grail));
        // Names in the script.
        foreach (var s in Literals()) if (ByName(s) is { } t && !(t is RegionTarget rt && (Losing(rt.Region) || Premature(rt.Region)))) list.Add(t);
        if (stuck >= 2)
        {
            foreach (var o in G.Map.Objects.Where(o => o.Kind is ObjectKind.Artifact))
                if (!(G.S.Objects.TryGetValue(o.Index, out var os) && os.Removed)) list.Add(new ObjectTarget("O#" + o.Index, o.Index));
            foreach (var o in G.Map.Objects.Where(o => o.Name.Length > 0 && o.Kind != ObjectKind.Hero && o.Kind != ObjectKind.Static))
                if (ByName(o.Name) is { } t) list.Add(t);
        }
        return list.GroupBy(t => t.Key).Select(g => g.First()).ToList();
    }

    // ------------------------------------------------------------------ moves

    bool Standable(Tile t, int heroId)
    {
        var f = G.Map.Floor(t.Floor);
        if (f == null || !f.InBounds(t.X, t.Y) || f.IsBlocked(t.X, t.Y) || f.IsWater(t.X, t.Y)) return false;
        if (H.IsTileBlocked(Me, t)) return false;
        if (G.HeroAtTile(t) is { } other && other.Id != heroId) return false;
        if (G.ObjectsAtTile(t).Any()) return false;
        return true;
    }

    /// <summary>Teleports used (a last resort when no walk reaches a target: they skip the map's own gating).</summary>
    public int Teleports { get; private set; }
    bool _teleport;
    readonly HashSet<Tile> _teleportGoals = new();

    /// <summary>
    /// Walks the hero to <paramref name="goal"/> with an ordinary move (any distance: the movement points are topped up);
    /// when no path leads there and teleports are allowed, puts it on a free cell near the goal (outside
    /// <paramref name="avoid"/> and the trigger regions) first. True when it moved.
    /// </summary>
    bool WalkTo(HeroState h, Tile goal, MapRegion? avoid)
    {
        if (!h.Alive || Over) return false;
        if (goal.Floor == h.Pos.Floor && NextStop(h, goal) != null) return Walk(h, goal);
        if (!_teleport) return false;
        // One teleport try per goal and day: every round of an idle day put the heroes next to every unreachable goal
        // again (MMH C5M1, which waits for Biara until day 39: 43 000 teleports, 72 minutes).
        if (!_teleportGoals.Add(goal)) return false;
        var starts = new List<Tile>();
        for (int radius = 1; radius <= 6 && starts.Count < 4; radius++)
            for (int dy = -radius; dy <= radius; dy++)
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius) continue;
                    var s = new Tile(goal.X + dx, goal.Y + dy, goal.Floor);
                    if (avoid != null && avoid.Contains(s)) continue;
                    if (H.Data.Regions.Any(r => r.Contains(s) && TriggerRegion(r))) continue;
                    if (!Standable(s, h.Id)) continue;
                    starts.Add(s);
                }
        foreach (var s in starts.Take(4))
        {
            if (!h.Alive || Over) return false;
            if (h.Pos != s)
            {
                H.L.DoString($"SetObjectPosition('{h.DefId}', {s.X}, {s.Y}, {s.Floor})", "driver");
                if (Verbose && G.S.Battle != null) Note($"the teleport of {h.DefId} to ({s.X},{s.Y},{s.Floor}) starts a battle");
                Teleports++;
                Settle(5);
                if (Over || !h.Alive) return true;
                if (h.Pos != s) continue;
            }
            if (NextStop(h, goal) == null) continue;
            return Walk(h, goal);
        }
        return false;
    }

    bool TriggerRegion(MapRegion r) => r.EnterAndStop.Length > 0 || r.EnterWithoutStop.Length > 0 ||
        H.World.Triggers.ContainsKey($"{TriggerTypes.RegionEnterAndStop}|{r.Name}") || H.World.Triggers.ContainsKey($"{TriggerTypes.RegionEnterWithoutStop}|{r.Name}");

    readonly Dictionary<string, bool> _losingFn = new(StringComparer.Ordinal);

    /// <summary>
    /// A region whose enter trigger runs a map-script function that calls Loose() (MMH C5M1's `pl_fail_regions`: the
    /// border regions the player must not enter, "fail"): neither a target nor a place to stop. A driver heuristic on the
    /// handler's text: Loose() called, nothing named Win… in it.
    /// </summary>
    bool Losing(MapRegion r)
    {
        foreach (int type in new[] { TriggerTypes.RegionEnterAndStop, TriggerTypes.RegionEnterWithoutStop })
        {
            string? fn = H.World.Triggers.GetValueOrDefault($"{type}|{r.Name}");
            if (type == TriggerTypes.RegionEnterAndStop && string.IsNullOrEmpty(fn)) fn = r.EnterAndStop;
            if (type == TriggerTypes.RegionEnterWithoutStop && string.IsNullOrEmpty(fn)) fn = r.EnterWithoutStop;
            if (string.IsNullOrEmpty(fn)) continue;
            if (!_losingFn.TryGetValue(fn, out bool lose))
            {
                var m = Regex.Match(_src, @"function\s+" + Regex.Escape(fn) + @"\s*\((.*?)(?=\n\s*function\s|\z)", RegexOptions.Singleline);
                // A handler that also leads to a win is the finish line, with a loss only for someone else (stock
                // A2C2M1's "finish": WinCheck loses when the rival arrives with the heads, else opens the WinMission
                // scene) — not a region to avoid.
                // Or one that removes the hero who entered (MMH A2C1M5's "Fire_hug", armed by Alarm_succubus:
                // RemoveObject(DevastatorName), the name the Alarm handler kept; the main hero's loss is Loose()).
                _losingFn[fn] = lose = m.Success && !Regex.IsMatch(m.Groups[1].Value, @"\bWin")
                    && (Regex.IsMatch(m.Groups[1].Value, @"\bLoose\s*\(") || RemovesEnteringHero(m.Groups[1].Value));
            }
            if (lose) return true;
        }
        return false;
    }

    /// <summary>
    /// A region whose enter handler takes over a reserve hero (UnreserveHero / SetObjectOwner "X") that another still armed
    /// region's handler has yet to put on the map (DeployReserveHero "X"): not a target before that one has run (MMH C6M4:
    /// "region1" → RaelagTalks before "deploy" → DeployDungeonArmy unreserved an undeployed Raelag, "Object Raelag not
    /// exists", and the later DeployReserveHero failed — the exe would break the same way; a player meets "deploy" first).
    /// A driver ordering heuristic on the handlers' text, dropped once the driver is stuck.
    /// </summary>
    bool Premature(MapRegion r)
    {
        if (_stuck >= 2 || HandlerBody(r) is not { } body) return false;
        foreach (Match m in Regex.Matches(body, @"\b(?:UnreserveHero|SetObjectOwner)\s*\(\s*[""']([^""']+)[""']"))
        {
            string x = m.Groups[1].Value;
            if (G.S.Heroes.Any(h => h.Alive && h.DefId == x)) continue;
            foreach (var o in H.Data.Regions)
                if (o != r && TriggerRegion(o) && HandlerBody(o) is { } ob && Regex.IsMatch(ob, @"\bDeployReserveHero\s*\(\s*[""']" + Regex.Escape(x) + @"[""']"))
                    return true;
        }
        return false;
    }

    /// <summary>The body of the map-script function a region's enter trigger runs (the script's Trigger() or the editor's).</summary>
    string? HandlerBody(MapRegion r)
    {
        foreach (int type in new[] { TriggerTypes.RegionEnterAndStop, TriggerTypes.RegionEnterWithoutStop })
        {
            string? fn = H.World.Triggers.TryGetValue($"{type}|{r.Name}", out var f) ? f : type == TriggerTypes.RegionEnterAndStop ? r.EnterAndStop : r.EnterWithoutStop;
            if (string.IsNullOrEmpty(fn)) continue;
            var m = Regex.Match(_src, @"function\s+" + Regex.Escape(fn) + @"\s*\((.*?)(?=\n\s*function\s|\z)", RegexOptions.Singleline);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    HashSet<string>? _mustSurvive;

    /// <summary>
    /// A hero whose death the script answers with a failed objective or Loose() (`if IsHeroAlive(X) == nil then …
    /// OBJECTIVE_FAILED / Loose …`, X a name or a constant holding one): not a target, even when hostile (stock and
    /// MMH55 A2C3M3's Hangvul, player 2's: the driver beat him on day 17 and pri3 failed).
    /// </summary>
    bool MustSurvive(string hero)
    {
        if (_mustSurvive == null)
        {
            _mustSurvive = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(_src, @"IsHeroAlive\s*\(\s*(\w+|'[^']*'|""[^""]*"")\s*\)\s*==\s*nil\s*\)?\s*then(.*?)\bend\b", RegexOptions.Singleline))
            {
                string body = m.Groups[2].Value;
                if (!Regex.IsMatch(body, @"OBJECTIVE_FAILED|\bLoose\s*\(|f_loose") || Regex.IsMatch(body, @"\bWin|OBJECTIVE_COMPLETED")) continue;
                string arg = m.Groups[1].Value;
                if (arg[0] is '\'' or '"') _mustSurvive.Add(arg[1..^1]);
                else if (Regex.Match(_src, @"(?<![\w.])" + Regex.Escape(arg) + @"\s*=\s*['""]([^'""]+)['""]") is { Success: true } c) _mustSurvive.Add(c.Groups[1].Value);
            }
        }
        return _mustSurvive.Contains(hero);
    }

    HashSet<string>? _heroVars;

    /// <summary>The handler body (from its parameter list on) calls RemoveObject of its own parameter or of a global some
    /// handler set from its parameter.</summary>
    bool RemovesEnteringHero(string body)
    {
        if (_heroVars == null)
        {
            _heroVars = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match f in Regex.Matches(_src, @"function\s+\w+\s*\(\s*(\w+)\s*\)(.*?)(?=\n\s*function\s|\z)", RegexOptions.Singleline))
                foreach (Match g in Regex.Matches(f.Groups[2].Value, @"(?<![\w.])(\w+)\s*=\s*" + Regex.Escape(f.Groups[1].Value) + @"\s*(;|\n)"))
                    if (!g.Groups[1].Value.Equals("local", StringComparison.Ordinal)) _heroVars.Add(g.Groups[1].Value);
        }
        var vars = new HashSet<string>(_heroVars, StringComparer.Ordinal);
        if (Regex.Match(body, @"^\s*(\w+)\s*\)") is { Success: true } p) vars.Add(p.Groups[1].Value);
        return vars.Count > 0 && Regex.IsMatch(body, @"\bRemoveObject\s*\(\s*(" + string.Join("|", vars.Select(Regex.Escape)) + @")\s*\)");
    }

    bool InLosingRegion(Tile t) => H.Data.Regions.Any(r => r.Contains(t) && Losing(r));

    /// <summary>Cells walked per command on the way to a goal.</summary>
    const int StepCells = 4;

    /// <summary>
    /// Where the next move command of a walk to <paramref name="goal"/> goes, or null when no way leads there. An ordinary
    /// path ends at a guarded cell, so a goal behind a neutral guard has none: then the way the guard-ratio pathfinder
    /// (mode 3, which passes a neutral stack the hero's army matches) takes is walked up to its last cell an ordinary
    /// move reaches — the guard's zone, where the battle is — as a player clicks his way through the guards, from the first
    /// day without progress on (MMH C2M2: the driver idled two days at the start fenced in by neutral stacks while Veyer
    /// walked to the crypt).
    /// </summary>
    Tile? NextStop(HeroState h, Tile goal, int stops = 0)
    {
        if (goal.Floor != h.Pos.Floor) return null;
        // A way through a losing region is no way: entering a trigger region stops the walk there (StopMovementAt).
        if (G.FindPath(h, goal) is { Count: > 1 } path)
        {
            // Nor one that walks into a hero who must survive or next to him: an enemy hero guards the eight cells around
            // him (00c27d20; in a boat or a garrison only his own) — stock A2C3M3, Wulfstan's step to (77,66) beside
            // Hangvul at (77,67) on day 34 began the battle that failed pri3.
            if (path.Skip(1).Any(t => InLosingRegion(t) || G.S.Heroes.Any(x => x.Alive && x.Owner != Me && !G.ArePlayersAllied(x.Owner, Me) && x.Pos.Floor == t.Floor
                && Math.Max(Math.Abs(x.Pos.X - t.X), Math.Abs(x.Pos.Y - t.Y)) <= (x.InBoat || x.InGarrison != null ? 0 : 1) && MustSurvive(x.DefId)))) return null;
            if (path.Count <= StepCells + 1 || stops >= 400) return goal;
            // A levitating / flying hero's move ends only where a move may end (00ce9fa0): the stop goes on past the crossing.
            int at = StepCells;
            while (at < path.Count - 1 && G.MoveType(h) is 2 or 4 && !G.MayEndMoveAt(path[at])) at++;
            return path[at];
        }
        // Not on a day that still moves on without: a neutral stack in the way may be a scene's actor (stock A2C1M5's
        // Assasin, beaten on the way on day 1 before the report scene that names him).
        if (_stuck < 1 || G.FindPath(h, goal, guardRatio: true) is not { Count: > 1 } way || way.Skip(1).Any(InLosingRegion)) return null;
        Tile? last = null;
        for (int i = 1; i < way.Count && i <= StepCells; i++)
        {
            if (G.FindPath(h, way[i]) is not { Count: > 1 }) break;
            last = way[i];
        }
        return last;
    }

    bool Walk(HeroState h, Tile goal)
    {
        bool any = false;
        // A guard, a visit or a script stops the walk; go on while a path is left. The walk goes a few cells per command
        // with script time between, as a hero walking takes time: scripts that poll the hero's distance start their scenes
        // on the way, not after he has fought what stands at the end (A2C0M1's goblins scene and its guard).
        int stops = 0;
        for (int leg = 0; leg < 4 && h.Alive && !Over && h.Pos != goal; )
        {
            Refresh(h);
            var from = h.Pos;
            if (NextStop(h, goal, stops) is not { } dest) break;
            if (dest == goal) ShapeForTouch(h, goal);
            var r = H.Apply(new MoveHeroCmd(h.Id, dest) { Player = Me });
            if (Verbose && G.S.Battle != null) Note($"the walk of {h.DefId} ({from.X},{from.Y},{from.Floor}) -> ({dest.X},{dest.Y},{dest.Floor}) towards ({goal.X},{goal.Y},{goal.Floor}) starts a battle");
            if (dest == goal) { _actions++; leg++; } else stops++;
            Settle(dest == goal ? 25 : 2);
            if (!r.Ok) break;
            any = true;
            if (!h.Alive || h.Pos == from) break;
        }
        return any;
    }

    /// <summary>
    /// A player's choice the driver makes for a touch trigger that tests the toucher's army and the player's stock (MMH
    /// A1C1M4's `garrison2`: no red Haven creatures — a `for v = 106,112` loop —, none of the unupgraded ones, at most 100
    /// Militiamen …, and 15 crystals, sulfur, 15 000 gold …): before the step onto the object, every creature the handler
    /// compares as `GetHeroCreatures(hero, X) &gt; N` is cut to N (a stack cut to 0 goes while another one stays), and every
    /// `GetPlayerResource(P, R) &lt; N` is raised to N. The army is made good again (<see cref="Refresh"/>) on the next walk.
    /// </summary>
    void ShapeForTouch(HeroState h, Tile goal)
    {
        foreach (var o in G.Map.Objects.Where(o => o.Name.Length > 0 && o.ActiveTiles.Contains(goal)))
        {
            string? fn = H.World.Triggers.GetValueOrDefault($"{TriggerTypes.ObjectTouch}|{o.Name}");
            if (string.IsNullOrEmpty(fn)) continue;
            var m = Regex.Match(_src, @"function\s+" + Regex.Escape(fn) + @"\s*\((.*?)(?=\n\s*function\s|\z)", RegexOptions.Singleline);
            if (!m.Success) continue;
            string body = m.Groups[1].Value;
            // A handler may reuse a loop variable (MMH A1C3M5: two `for i = …` loops): the first loop of a name counts.
            var loops = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            foreach (Match x in Regex.Matches(body, @"\bfor\s+(\w+)\s*=\s*(\d+)\s*,\s*(\d+)\s+do"))
                loops.TryAdd(x.Groups[1].Value, (int.Parse(x.Groups[2].Value), int.Parse(x.Groups[3].Value)));
            var caps = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Match c in Regex.Matches(body, @"GetHeroCreatures\s*\([^,()]+,\s*(\w+)\s*\)\s*>\s*(\d+)"))
            {
                int n = int.Parse(c.Groups[2].Value);
                var ids = new List<int>();
                string a = c.Groups[1].Value;
                if (int.TryParse(a, out int lit)) ids.Add(lit);
                else if (loops.TryGetValue(a, out var range)) for (int i = range.Item1; i <= range.Item2; i++) ids.Add(i);
                else if (H.L.GetGlobal(a).TryToNumber(out double d)) ids.Add((int)d);
                foreach (int id in ids)
                    if (H.Ids.Creatures.Name(id) is { } cr) caps[cr] = caps.TryGetValue(cr, out int old) ? Math.Min(old, n) : n;
            }
            foreach (var s in h.Army.Live().ToList())
                if (caps.TryGetValue(s.Creature, out int cap) && s.Count > cap)
                {
                    if (cap > 0 || h.Army.StackCount() > 1) { s.Count = cap; Note($"army for {fn}: {s.Creature} cut to {cap}"); }
                }
            foreach (Match r in Regex.Matches(body, @"GetPlayerResource\s*\(\s*(\w+)\s*,\s*(\w+)\s*\)\s*<\s*(\d+)"))
                H.L.DoString($"if GetPlayerResource({r.Groups[1].Value}, {r.Groups[2].Value}) < {r.Groups[3].Value} then SetPlayerResource({r.Groups[1].Value}, {r.Groups[2].Value}, {r.Groups[3].Value}) end", "driver");
        }
    }

    Dictionary<string, List<(string Name, string Creature)>>? _creatureVars;
    List<(string[] Vars, int Need)>? _creatureTests;

    /// <summary>
    /// Creature totals a script waits for, gathered as a player would (recruited, moved into the garrison): a variable
    /// written as a sum of `GetHeroCreatures` / `GetObjectCreatures(name, CREATURE_X)` (MMH C3M3 `BoneDragons +
    /// ShadowDragons + HorrorDragons &gt;= 20` for Berein; C5M3 `townd &gt;= 50 and townu &gt;= 30 and towndr &gt;= 10`, Siris's
    /// garrison) and compared `&gt;= N`: when the sum's first named hero or town is the player's and the variables' current
    /// values fall short, it gets the first creature of the sum up to N (AddObjectCreatures).
    /// </summary>
    void GatherForObjectives()
    {
        if (_creatureVars == null)
        {
            _creatureVars = new(StringComparer.Ordinal);
            _creatureTests = new();
            foreach (Match a in Regex.Matches(_src, @"(?<![\w.])(\w+)\s*=\s*((?:\w+\s*\+\s*)?Get(?:Hero|Object)Creatures\s*\([^\n]*)"))
            {
                var terms = Regex.Matches(a.Groups[2].Value, @"Get(?:Hero|Object)Creatures\s*\(\s*['""]([^'""]+)['""]\s*,\s*(CREATURE_\w+)\s*\)");
                if (terms.Count == 0) continue;
                if (!_creatureVars.TryGetValue(a.Groups[1].Value, out var list)) _creatureVars[a.Groups[1].Value] = list = new();
                foreach (Match t in terms) if (!list.Contains((t.Groups[1].Value, t.Groups[2].Value))) list.Add((t.Groups[1].Value, t.Groups[2].Value));
            }
            foreach (Match c in Regex.Matches(_src, @"(?<![\w.])(\w+(?:\s*\+\s*\w+)*)\s*>=\s*(\d+)"))
            {
                var vars = Regex.Split(c.Groups[1].Value, @"\s*\+\s*");
                if (vars.All(_creatureVars.ContainsKey)) _creatureTests.Add((vars, int.Parse(c.Groups[2].Value)));
            }
        }
        foreach (var (vars, need) in _creatureTests!)
        {
            var (name, creature) = _creatureVars[vars[0]][0];
            bool mine = G.HeroByName(name) is { } hero ? hero.Owner == Me && hero.Alive
                : G.Map.Objects.Find(o => o.Name == name) is { } o && G.S.Town(o.Index) is { } tw && tw.Owner == Me;
            if (!mine) continue;
            int have = vars.SelectMany(v => _creatureVars[v]).Where(x => x.Name == name).Distinct().Sum(x => Count(x.Name, x.Creature));
            if (have >= need) continue;
            int cur = Count(name, creature);
            H.L.DoString($"pcall(AddObjectCreatures, '{name}', {creature}, {need - have})", "driver");
            Settle(2);
            Note($"gather for the script: {name} {creature} {cur} -> {Count(name, creature)} (needs {need})");
        }

        int Count(string name, string creature)
        {
            H.L.DoString($"__driver_count = GetObjectCreatures('{name}', {creature})", "driver");
            return H.L.GetGlobal("__driver_count").TryToNumber(out double d) ? (int)d : 0;
        }
    }

    bool Act(Target t, HeroState h)
    {
        switch (t)
        {
            case RegionTarget rt:
            {
                if (rt.Region.Contains(h.Pos))
                {
                    // Leave and come back.
                    if (NearOutside(rt.Region) is { } outside) WalkTo(h, outside, null);
                }
                var tiles = rt.Region.Tiles().Where(x => Standable(x, h.Id)).ToList();
                if (tiles.Count == 0) return false;
                var centre = tiles.OrderBy(x => Math.Abs(x.X - (rt.Region.X1 + rt.Region.X2) / 2) + Math.Abs(x.Y - (rt.Region.Y1 + rt.Region.Y2) / 2)).First();
                return WalkTo(h, centre, rt.Region);
            }
            case ObjectTarget ot:
            {
                var o = G.Map.Objects[ot.Object];
                if (G.S.Objects.TryGetValue(o.Index, out var os) && os.Removed) return false;
                var goal = o.Kind == ObjectKind.Monster ? o.Pos : o.ActiveTiles.FirstOrDefault(o.Pos);
                if (G.S.Town(o.Index) != null) goal = o.ActiveTiles.FirstOrDefault(o.Pos);
                // A town held by a hero who must survive is no target either (A2C3M3: Hangvul in his town on day 34).
                if (G.S.Town(o.Index) is { } tw && tw.Owner != Me && G.S.Heroes.Any(x => x.Alive && x.InTown == o.Index && MustSurvive(x.DefId)))
                    return false;
                return WalkTo(h, goal, null);
            }
            case HeroTarget ht:
            {
                if (G.HeroByName(ht.Hero) is not { } other || other.Owner == Me) return false;
                if (other.InTown >= 0) return WalkTo(h, G.Map.Objects[other.InTown].ActiveTiles.FirstOrDefault(other.Pos), null);
                return WalkTo(h, other.Pos, null);
            }
            case GrailTarget gt:
            {
                if (h.Pos != gt.At) { bool w = WalkTo(h, gt.At, null); if (Verbose) Note($"to the grail at ({gt.At.X},{gt.At.Y},{gt.At.Floor}): {h.DefId} at ({h.Pos.X},{h.Pos.Y},{h.Pos.Floor}), path {G.FindPath(h, gt.At)?.Count ?? -1}"); return w; }
                if (!G.CanDig(h)) { Note($"{h.DefId} cannot dig at ({gt.At.X},{gt.At.Y},{gt.At.Floor}): mp {h.MovePoints}/{h.MaxMovePoints}, objects [{string.Join(",", G.ObjectsAtTile(gt.At).Select(o => o.Kind))}]"); return false; }
                var r = H.Apply(new DigCmd(h.Id) { Player = Me });
                Note($"dig by {h.DefId} at ({gt.At.X},{gt.At.Y}): {(r.Ok ? "ok" : r.Error)}");
                if (r.Ok) Settle(10);
                return r.Ok;
            }
            case CaravanTarget ct:
                return G.Caravan(ct.Caravan) is { } cv && cv.Army.Live().Any() && WalkTo(h, cv.Pos, null);
        }
        return false;
    }

    Tile? NearOutside(MapRegion r)
    {
        for (int d = 1; d < 6; d++)
            foreach (var t in new[] { new Tile(r.X1 - d, r.Y1, r.Floor), new Tile(r.X2 + d, r.Y2, r.Floor), new Tile(r.X1, r.Y1 - d, r.Floor), new Tile(r.X2, r.Y2 + d, r.Floor) })
                if (Standable(t, -1)) return t;
        return null;
    }

    /// <summary>
    /// An active BUILD_BUILDING_IN_TOWN / BUILD_TOWN_LEVEL objective of the human: with resources given, builds its
    /// building in its town when the human owns it, else (prerequisites, town level) the first building the town takes.
    /// </summary>
    void BuildForObjectives()
    {
        foreach (var o in G.Objectives.Where(o => o.Player == Me && o.State == Adventure.Engine.Adventure.ObjActive &&
                     o.Kind is Adventure.Engine.Adventure.KindBuildBuilding or Adventure.Engine.Adventure.KindBuildTownLevel).ToList())
        {
            string? name = o.Kind == Adventure.Engine.Adventure.KindBuildBuilding ? o.Params.ElementAtOrDefault(0) : o.Params.ElementAtOrDefault(1);
            var town = name != null && G.ObjectByName(name) is { } to ? G.S.Town(to.Index) : G.S.Towns.FirstOrDefault(t => t.Owner == Me);
            if (town == null || town.Owner != Me || town.BuiltToday) continue;
            H.Apply(new AddPlayerMoneyCmd(new[] { 500, 500, 500, 500, 500, 500, 200000 }) { Player = Me });
            if (o.Kind == Adventure.Engine.Adventure.KindBuildBuilding && int.TryParse(o.Params.ElementAtOrDefault(1), out int id) &&
                G.Db.EnumName("TownBuildingType", id) is { } b && H.Apply(new BuildCmd(town.Object, b) { Player = Me }).Ok)
            { Note($"built {b} in {name}"); continue; }
            var types = G.Db.Buildings.TryGetValue(town.Type, out var defs) ? defs.Select(d => d.Type).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList() : new();
            foreach (var t in types)
                if (H.Apply(new BuildCmd(town.Object, t) { Player = Me }).Ok) { Note($"built {t} in {name ?? "a town"}"); break; }
        }
        // A MANUAL objective the script completes on a building level (C6M2 obj2:
        // GetTownBuildingLevel("town3", TOWN_BUILDING_MAGIC_GUILD) == 5): the building is built up in that town once owned.
        foreach (Match m in Regex.Matches(_src, @"GetTownBuildingLevel\s*\(\s*[""'](\w+)[""']\s*,\s*(TOWN_BUILDING_\w+)\s*\)\s*(?:==|>=)\s*(\d+)"))
        {
            if (G.ObjectByName(m.Groups[1].Value) is not { } to || G.S.Town(to.Index) is not { } town || town.Owner != Me || town.BuiltToday) continue;
            // The script's TOWN_BUILDING_X is the town's TB_X (TownBuildingType); the raw constant name is no building
            // (the build was refused cant_build: MMH C1M5's TOWN_BUILDING_GRAIL in Dummar, C6M2's magic guild).
            string b = "TB_" + m.Groups[2].Value["TOWN_BUILDING_".Length..];
            if (town.Level(b) >= int.Parse(m.Groups[3].Value)) continue;
            H.Apply(new AddPlayerMoneyCmd(new[] { 500, 500, 500, 500, 500, 500, 200000 }) { Player = Me });
            var r = H.Apply(new BuildCmd(town.Object, b) { Player = Me });
            Note($"build {b} in {m.Groups[1].Value} for the script: {(r.Ok ? "ok" : r.Error)}");
            // The grail building needs the Tear of Asha in the town (00cd0e20: the visiting or garrisoned hero carries it):
            // the bearer is walked in, as a player would (MMH C1M5: Isabell digs the Grail, Dummar builds it).
            if (!r.Ok && b == "TB_GRAIL"
                && G.S.Heroes.FirstOrDefault(h => h.Alive && h.Owner == Me && h.InTown != town.Object
                    && (h.Artifacts.Contains(Adventure.Engine.Adventure.GrailArtifact) || h.Backpack.Contains(Adventure.Engine.Adventure.GrailArtifact))) is { } bearer)
            {
                var o = G.Map.Objects[town.Object];
                if (WalkTo(bearer, o.ActiveTiles.FirstOrDefault(o.Pos), null))
                {
                    r = H.Apply(new BuildCmd(town.Object, b) { Player = Me });
                    Note($"{bearer.Id} brought the Tear of Asha to {m.Groups[1].Value}: build {b} {(r.Ok ? "ok" : r.Error)}");
                }
            }
        }
    }

    /// <summary>
    /// The creatures a goal asks of a hero (<c>GetHeroCreatures("Hero", CREATURE_X) &gt;= N</c> in the map script; MMH
    /// A1C2M1's prim2 wants 300 Stout Defenders with Wulfstan) are hired as a player hires them: the dwelling built in an
    /// owned town (resources given, a building a day), the hero walked into the town, what the dwelling offers bought.
    /// <see cref="Refresh"/> then grows the stack as it grows every stack. True when the hero walked.
    /// </summary>
    bool HireForObjectives()
    {
        bool walked = false;
        foreach (Match m in Regex.Matches(_src, @"GetHeroCreatures\s*\(\s*[""'](\w+)[""']\s*,\s*(CREATURE_\w+)\s*\)\s*>=?\s*(\d+)"))
        {
            if (Over || H.World.GameBlocked) break;
            string creature = m.Groups[2].Value;
            int need = int.Parse(m.Groups[3].Value);
            if (G.HeroByName(m.Groups[1].Value) is not { Alive: true } h || h.Owner != Me || !G.Core.Creatures.ContainsKey(creature)) continue;
            int have = h.Army.Live().Where(s => s.Creature == creature).Sum(s => s.Count);
            if (have >= need) continue;
            foreach (var t in G.S.Towns.Where(t => t.Owner == Me).ToList())
            {
                // The dwelling tier and level whose creature it is in this town's type.
                int tier = 0, variant = 0, level = 0;
                for (int k = 1; k <= 7 && tier == 0; k++)
                    for (int lv = 1; lv <= 2 && tier == 0; lv++)
                        if (G.Db.Building(t.Type, $"TB_DWELLING_{k}", lv) is { } b)
                        {
                            if (b.Creature == creature) (tier, variant, level) = (k, lv == 1 ? 0 : 1, lv);
                            else if (lv == 2 && b.Creature2 == creature) (tier, variant, level) = (k, 2, 2);
                        }
                if (tier == 0) continue;
                if (G.DwellingCreature(t, tier, variant) != creature)
                {
                    if (t.BuiltToday) continue;
                    H.Apply(new AddPlayerMoneyCmd(new[] { 500, 500, 500, 500, 500, 500, 200000 }) { Player = Me });
                    if (H.Apply(new BuildCmd(t.Object, $"TB_DWELLING_{tier}") { Player = Me }).Ok) { Note($"built TB_DWELLING_{tier} for {creature}"); continue; }
                    var types = G.Db.Buildings.TryGetValue(t.Type, out var defs) ? defs.Select(d => d.Type).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList() : new();
                    foreach (var ty in types)
                        if (H.Apply(new BuildCmd(t.Object, ty) { Player = Me }).Ok) { Note($"built {ty} on the way to {creature}"); break; }
                    continue;
                }
                if (t.Available[tier - 1] <= 0) continue;
                if (h.InTown != t.Object)
                {
                    Refresh(h);
                    walked |= WalkTo(h, G.Map.Objects[t.Object].ActiveTiles.FirstOrDefault(G.Map.Objects[t.Object].Pos), null);
                    if (h.InTown != t.Object) continue;
                }
                H.Apply(new AddPlayerMoneyCmd(new[] { 500, 500, 500, 500, 500, 500, 200000 }) { Player = Me });
                int n = Math.Min(t.Available[tier - 1], need - have);
                var r = H.Apply(new RecruitCmd(t.Object, tier, n, variant, h.Id) { Player = Me });
                Note($"hired {n} {creature} for {h.DefId}: {(r.Ok ? "ok" : r.Error)}");
                if (r.Ok) { Refresh(h); Settle(10); break; }
            }
        }
        return walked;
    }

    void EndDay()
    {
        var start = G.S.Day;
        string? err = null;
        for (int guard = 0; guard < 20 && !Over && G.S.Day == start; guard++)
        {
            for (int g2 = 0; H.World.GameBlocked && g2 < 3000; g2++) H.Tick();
            var cur = G.Current.Index;
            Resolve();
            var r = H.Apply(new EndTurnCmd { Player = cur });
            if (!r.Ok) err = r.Error;
            Settle(10);
        }
        Note(G.S.Day != start ? "new day" : $"the day does not end: {err} (player {G.Current.Index}, battle {G.S.Battle != null}, choice {G.S.Choice?.Kind}, blocked {H.World.GameBlocked})");
        if (G.S.Day == start) _dayStuck++;
        else _teleportGoals.Clear();
    }

    public Result Run()
    {
        Empower();
        Settle(50);
        Empower();
        int stuck = 0;
        var tried = new Dictionary<string, int>();
        // Whose turn it is at each target while teleports are on. Kept apart from the tried counts, which are cleared
        // every second idle day: with those as the turn, a third hero never came up under teleports (stock A2C2M2: only
        // Kujin's arrival at the chiefs' regions counts, and Kujin was the third). While the walks are real the tried
        // count stays the turn: a rotation of its own there changed who met whom (MMH A2C1M5: Ornella met Oddrema and
        // lost on day 2).
        var turn = new Dictionary<string, int>();
        // Every state the mission has been in. Coming back to one is no progress: a hero the scripts put back every day
        // was beaten every day, each time "progress", so the round never ran dry and the targets of a stuck game (all
        // named objects, teleports) never came up (MMH A1C3M5: RedHeavenHero01 daily to the day limit while eleven of the
        // twelve siege stacks — names the script builds, 'siege' .. i — stood untouched).
        var seen = new HashSet<string>();
        while (!Over && G.S.Day <= MaxDays && _actions < MaxActions)
        {
            while (!Over && !G.Current.Human && _dayStuck < 5) { Resolve(); EndDay(); }
            if (_dayStuck >= 5) return Finish("the turn does not end");
            if (Over) break;
            if (H.World.GameBlocked)
            {
                // Nothing can be ordered: only script time passes.
                Settle(50);
                if (H.World.GameBlocked && ++_blockedRounds > 3) return Finish("the scripts keep the game blocked");
                continue;
            }
            _teleport = stuck >= 3;
            BuildForObjectives();
            HireForObjectives();
            GatherForObjectives();
            string before = Signature();
            seen.Add(before);
            bool progress = false;
            foreach (var t in Targets(stuck))
            {
                // A game the scripts still block after the last action's wait takes no orders: the round ends here (each
                // further target only waited the block out again — minutes per mission), the block is handled above.
                if (Over || _actions >= MaxActions || H.World.GameBlocked) break;
                var heroes = MyHeroes().ToList();
                if (heroes.Count == 0) break;
                int n = tried.GetValueOrDefault(t.Key);
                if (n >= heroes.Count * 2) continue;
                tried[t.Key] = n + 1;
                int who = n;
                if (_teleport) { who = turn.GetValueOrDefault(t.Key); turn[t.Key] = who + 1; }
                var h = heroes[who % heroes.Count];
                string sig = Signature();
                bool ok = Act(t, h);
                if (Over) break;
                string now = Signature();
                if (now != sig && !seen.Add(now))
                {
                    if (Verbose) Note($"{t.Key} by {h.DefId}: back to an earlier state");
                }
                else if (now != sig)
                {
                    Note($"{t.Key} by {h.DefId}: progress");
                    progress = true;
                    // Only this target is tried afresh: clearing every count let the first targets of the list eat the
                    // action budget while each brought some progress, and the last ones were never tried (A2C1M4's
                    // underground portal guards, reached only by a teleport).
                    tried.Remove(t.Key);
                    break;   // re-plan with the new state
                }
                else if (Verbose) Note($"{t.Key} by {h.DefId}@{h.Pos}{(h.InBoat ? " in a boat" : "")} mp {h.MovePoints}: {(ok ? "no change" : "not reached")}");
            }
            if (Over) break;
            if (!progress && !seen.Add(Signature()))
            {
                stuck++;
                if (stuck % 2 == 0) tried.Clear();
                EndDay();
                Settle(50);
            }
            else
            {
                if (Verbose && !progress) Note("the state changed on its own");
                stuck = 0;
            }
        }
        return Finish(Over ? "" : G.S.Day > MaxDays ? "day limit" : "action limit");
    }
}
