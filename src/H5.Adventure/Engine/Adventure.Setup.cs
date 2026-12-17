using H5.Adventure.Data;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using HeroState = H5.Adventure.State.HeroState;
using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Adventure.Engine;

public sealed partial class Adventure
{
    static readonly string[] PlayableRaces =
        { "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_ACADEMY", "TOWN_DUNGEON", "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_FORTRESS", "TOWN_STRONGHOLD" };

    /// <summary>Creates the initial state for a map and returns the engine plus the opening events.</summary>
    public static (Adventure Game, List<AdvEvent> Opening) NewGame(AdventureDb db, AdvMap map, GameSetup setup)
    {
        // A set-up without a player (a map without an active player, GameSetup.AllPlayers of the placeholder
        // Maps/Scenario/A2C3M5) has no turn to start: refused like GameSetup.SinglePlayer does, instead of an index
        // error at the first turn (the exe never offers such a map: 00705de0 → 00705800 → 007c2ce0).
        if (setup.Players.Count == 0) throw new MapNotPlayableException(map.Id, map.Players.Any(p => p.Active) ? "the set-up has no player" : "it has no active player");
        var s = new AdvState { MapId = map.Id, Rng = new Rng(setup.Seed), Tracker = unchecked((int)setup.Seed), Difficulty = Math.Clamp(setup.Difficulty, 0, 3), Campaign = setup.Campaign, Networked = setup.Networked };
        // 00c9faff..00c9fb12, 00997be9: the version tracker is seeded with the game seed; its first draw is the world seed.
        s.WorldSeed = unchecked((int)ExeHashRandom.TrackerNext(ref s.Tracker));
        // 00992d00 (world vf 0x200 at 00ca01c8): the scripts' own generator, seeded with the world seed (+0x50).
        s.ScriptRandom = s.WorldSeed;
        var g = new Adventure(db, map, s);
        g._ev = new List<AdvEvent>();
        g.GhostMode = setup.GhostMode;
        g.SetupPlayers(setup);
        g.DrawStartTowns();
        g._campaignExtras = setup.Campaign ? setup.CampaignExtras : new();   // before the pass: placeholder heroes (0041cc60)
        g.ResolveRandomObjects();
        g.SetupObjects();
        g.SetupHeroes();
        g.SetMainTowns();
        g.ComputeWorldIds();
        g.ApplyStartBonuses(setup);
        g.SetupBoats();
        g.ComputeTownLinks();
        g.SetupHeroPool();
        g.SetupRandomPrisoners();
        g.RefillTavernsWeekly();
        g.SetupMoonCalendar();
        g.StockArtifactMerchants();
        g.StockSpellShops();
        g.ResetTrainingPoints();
        g.PlaceGrail();
        g.InitObjectives();
        g.SetupRumours();
        // The map start (0041ecd0 → 0041a9e0) calls vf 0xf0 = 00cd2720 on every town of the world's list (world vf
        // 0x80 = +0x74): each tavern opens with one fresh rumour, as after a new week.
        foreach (var t in g.S.Towns) g.TownWeeklyRumour(t);
        g.SyncArtifactInstances();
        foreach (var h in s.Heroes) g.ResetHeroDay(h, newWeek: true);
        foreach (var p in s.Players) g.RevealOwned(p);
        g.ObjCheckEverything();   // 0041ecd0 → 0041af70: objectives system vf 0x18 before the checker is handed out
        s.CurrentPlayer = 0;
        g.LogMapStarted();
        g.EmitTurnStarted();
        g.EnsureStackIds();
        return (g, g._ev);
    }

    readonly Dictionary<int, string> _startHeroes = new();

    /// <summary>
    /// The players' teams as the game-setup model builds them (H5_Game.exe 00ca0240, used by every game start through
    /// 00ca0c10 / 00ca0c70): per active player in map order the map's <c>Team</c> when the map has <c>CustomTeams</c>
    /// (+0x100), else a new team of its own; the distinct teams are then renumbered 0.. in first-seen order.
    /// Inactive players get -1.
    /// </summary>
    public static int[] SlotTeams(AdvMap map)
    {
        var result = new int[map.Players.Count];
        var seen = new List<int>();
        for (int i = 0; i < map.Players.Count; i++)
        {
            var mp = map.Players[i];
            if (!mp.Active) { result[i] = -1; continue; }
            int team = map.CustomTeams ? mp.Team : seen.Count;
            int k = seen.IndexOf(team);
            if (k < 0) { k = seen.Count; seen.Add(team); }
            result[i] = k;
        }
        return result;
    }

    void SetupPlayers(GameSetup setup)
    {
        foreach (var ps in setup.Players) if (ps.StartHero != null) _startHeroes[ps.MapPlayer] = ps.StartHero;
        var teams = SlotTeams(Map);
        foreach (var ps in setup.Players.OrderBy(p => p.MapPlayer))
        {
            var mp = Map.Players[ps.MapPlayer];
            var race = ps.Race ?? mp.Race;
            if (!PlayableRaces.Contains(race))
            {
                // 00c9e9f0 gives the slot its race list; one entry sets the race, otherwise 00c9fa80 (00c9fc00) draws
                // list[T() % n] (an unsigned DIV of the tracker's raw draw) for a slot whose race is random.
                var list = SlotRaces(mp);
                race = list.Count == 1 ? list[0] : list[(int)(TrackerDraw() % (uint)list.Count)];
            }
            var p = new PlayerState { Index = mp.Index, Team = teams[mp.Index] >= 0 ? teams[mp.Index] : mp.Team, Race = race, Colour = PlayerColour(mp), Human = ps.Human && mp.CanBeHuman };
            p.Purse = StartPurse(p.Human);
            // 00c9fa80: the map's DenyFogOfWarForAllies, each through vf 0x228(id, 0) (004fd550 adds an id once).
            foreach (var a in mp.DenyFogOfWarForAllies) DenyFogForAlly(p, a, deny: true);
            foreach (var f in Map.Floors)
                p.Explored.Add(f == null ? Array.Empty<bool>() : new bool[f.Width * f.Height]);
            S.Players.Add(p);
        }
    }

    /// <summary>One raw draw of the world's version tracker (<see cref="AdvState.Tracker"/>, 0050bcf0): the RNG behind
    /// every set-up draw on an object's +0x10 or world vf 0x94 / 0x98.</summary>
    uint TrackerDraw() => ExeHashRandom.TrackerNext(ref S.Tracker);

    /// <summary>
    /// The race list 00c9e9f0 gives a player slot (slot +0x50; races in 00f73cc4 order = <see cref="PlayableRaces"/>):
    /// the races of the player's map towns (only the MainTown when it is set; a town whose shared type (+0xfc) is
    /// TOWN_RANDOM_TYPE gives every race not in its BannedRaces (+0x168..+0x16c, std::find 004bd970), any other its own
    /// race); else the races of its map heroes (only the MainHero when set; a hero whose shared Class (+0xf8) is
    /// HERO_CLASS_NONE gives every race not in its BannedRaces (+0x164..+0x168) to a third mask instead, any other the race
    /// of its shared's town (+0x164) when playable, 00c9ec90..00c9ecf2), with the reserve heroes' races added when the
    /// first two are empty; else that third mask; else (the warning "has no heroes and no towns") every race.
    /// </summary>
    List<string> SlotRaces(MapPlayer mp)
    {
        var town = new bool[PlayableRaces.Length];
        var hero = new bool[PlayableRaces.Length];
        var anyHero = new bool[PlayableRaces.Length];
        void Mark(bool[] m, string? race) { int i = Array.IndexOf(PlayableRaces, race); if (i >= 0) m[i] = true; }
        foreach (var o in Map.Objects)
        {
            if (o.Owner != mp.Index) continue;
            if (o.Kind == ObjectKind.Hero && o.Hero?.Shared is { } hs && (mp.MainHeroUid == null || mp.MainHeroUid == o.Uid))
            {
                if (o.Hero.Class is "" or "HERO_CLASS_NONE")
                    for (int i = 0; i < PlayableRaces.Length; i++) { if (!o.BannedRaces.Contains(PlayableRaces[i])) anyHero[i] = true; }
                else Mark(hero, hs.Town);
            }
            else if (o.Kind == ObjectKind.Town && (mp.MainTownUid == null || mp.MainTownUid == o.Uid))
            {
                var type = o.PlacedTownType ?? o.TownType;
                if (type == RandomTownType)
                    for (int i = 0; i < PlayableRaces.Length; i++) { if (!o.BannedRaces.Contains(PlayableRaces[i])) town[i] = true; }
                else Mark(town, type);
            }
        }
        if (!town.Any(x => x) && !hero.Any(x => x))
            foreach (var hi in mp.ReserveHeroInstances) Mark(hero, hi.Shared?.Town);
        var pick = town.Any(x => x) ? town : hero.Any(x => x) ? hero : anyHero.Any(x => x) ? anyHero : null;
        return PlayableRaces.Where((r, i) => pick == null || pick[i]).ToList();
    }

    /// <summary>The start town 00c9f7b0 drew for a player whose map MainTown is not set (map player index → town object).</summary>
    readonly Dictionary<int, int> _drawnStartTowns = new();

    /// <summary>
    /// 00c9f7b0 (from 00c9fa80, after the races): for each map player 1..N whose player is live, answers vf 0x30
    /// (player +0x140; taken as "in the game": UNVERIFIED) and has no live MainTown (00a14bc0), the map's towns of that owner
    /// whose shared town type (+0xfc) is the player's race or TOWN_RANDOM_TYPE, in map order; with n of them one tracker
    /// draw picks list[T() % n] (unsigned DIV, 00c9f9dc) as the player's start town.
    /// </summary>
    void DrawStartTowns()
    {
        foreach (var p in S.Players.OrderBy(p => p.Index))
        {
            var mp = Map.Players[p.Index];
            if (mp.MainTownUid != null && Map.Objects.Any(o => o.Kind == ObjectKind.Town && o.Uid == mp.MainTownUid)) continue;
            var cand = Map.Objects.Where(o => o.Kind == ObjectKind.Town && o.Owner == p.Index
                && (o.PlacedTownType ?? o.TownType) is var t && (t == p.Race || t == RandomTownType)).ToList();
            if (cand.Count > 0) p.DrawnStartTown = _drawnStartTowns[p.Index] = cand[(int)(TrackerDraw() % (uint)cand.Count)].Index;
        }
    }

    /// <summary>
    /// The player's main town (CPlayer +0x1f0, read through its interface vf 4 = 00b5ace0; written only by vf 8 =
    /// 004fd770, which keeps a live main town and refuses a town of another owner; the save chunk 0x2a of 00501940):
    /// the drawn start town as the map start places it (0041d360 at 0x0041d6b3..0x0041d6db: the town record equals the
    /// player's entry of 00c9f7b0's vector → world vf 0x68(town owner vf 0xbc) → vf 8); then 00c9fa80
    /// (0x00c9ff30..0x00c9ff6c) gives every player still without one the first town of its list (vf 0xc4). The map
    /// player's own MainTown only stops the draw (00c9f7b0 skips a player with a live one). No other vf 8 caller found
    /// (CALL [reg+8] after world vf 0x68). Kept in <see cref="PlayerState.DrawnStartTown"/>; −2 = none.
    /// </summary>
    void SetMainTowns()
    {
        foreach (var p in S.Players)
            if (p.DrawnStartTown < 0 || S.Town(p.DrawnStartTown)?.Owner != p.Index)
                p.DrawnStartTown = TownsOf(p.Index).FirstOrDefault()?.Object ?? -2;
    }

    /// <summary>
    /// Starting resources (H5_Game.exe 0041ecd0 at 0x0041f2ac..0x0041f3ea, RPGStats +0xa8 StartHumanResources / +0xb4
    /// StartComputerResources, 0x20-byte items): i = the script difficulty of the engine difficulty (00a33780, our
    /// <see cref="AdvState.Difficulty"/>); a human player (vf 0x184) takes StartHumanResources[i] when i is inside that
    /// list, otherwise — a computer, or a human past the end of its list — StartComputerResources[i] when inside; past
    /// both lists the defaults 20 wood, 20 ore, 10 of each rare, 20000 gold stay; then player vf 0xe4 sets them.
    /// </summary>
    Purse StartPurse(bool human)
    {
        int i = S.Difficulty;
        var hl = Db.Stats.Node("adventure/StartHumanResources")?.Elements("Item").ToList();
        var cl = Db.Stats.Node("adventure/StartComputerResources")?.Elements("Item").ToList();
        var item = human && hl != null && i >= 0 && i < hl.Count ? hl[i] : cl != null && i >= 0 && i < cl.Count ? cl[i] : null;
        if (item != null) return new Purse(Resources.Parse(item));
        return new Purse { R = new[] { 20, 20, 10, 10, 10, 10, 20000 } };
    }

    /// <summary>Player colours by player number, PCOLOR_RED = 1 … PCOLOR_BROWN = 8 (UI/MPWait/PlayersList/Item TeamColors order).</summary>
    static readonly string[] NumberColours =
        { "PCOLOR_RED", "PCOLOR_BLUE", "PCOLOR_GREEN", "PCOLOR_YELLOW", "PCOLOR_ORANGE", "PCOLOR_TEAL", "PCOLOR_PURPLE", "PCOLOR_BROWN" };

    /// <summary>
    /// 00ca0240 (the game's player slots): a slot's colour starts as its player number and the map player's Colour
    /// (+0x84) replaces it only when it is not 0 (PCOLOR_NEUTRAL). Multiplayer and RMG maps leave every player NEUTRAL.
    /// </summary>
    public static string PlayerColour(MapPlayer mp) =>
        NumberColours.Contains(mp.Colour, StringComparer.OrdinalIgnoreCase) ? mp.Colour.ToUpperInvariant()
            : NumberColours[Math.Clamp(mp.Index, 0, NumberColours.Length - 1)];

    /// <summary>
    /// A map town at its place in the object pass (0041d360): a random one first draws its specialization (0041b5e0, a
    /// tracker draw), then the town is made and initialised (00cd6bc0 / 00cd79d0: its garrison hero's generated army, then
    /// the guild, runes and warcries, all tracker draws) before the next object.
    /// </summary>
    void SetupMapTown(MapObject o)
    {
        if (o.PlacedTownType == RandomTownType)
        {
            DrawTownSpecialization(o, TownRace(o, 0));
            o.Specialization = S.RandomTownSpecs.GetValueOrDefault(o.Index);
        }
        TownCtorVisuals(o);   // 00cd6bc0: the constructor's visual starts, before the init
        {
            var type = o.TownType ?? "TOWN_HEAVEN";
            var owner = PlayerByIndex(o.Owner) != null ? o.Owner : -1;
            // A random town owned by a player becomes that player's race.
            if (!PlayableRaces.Contains(type))
                type = owner >= 0 ? PlayerByIndex(owner)!.Race : PlayableRaces[S.Rng.Next(PlayableRaces.Length)];
            var t = InitTown(o, type, owner, o.Specialization, o.Buildings, o.Guards, mapLoad: true);
            S.Towns.Add(t);
        }
    }

    /// <summary>
    /// Town init FUN_00cd5be0 from its init record: the map load fills the record from the AdvMapTown (FUN_00cd1650),
    /// TransformTown from the old town (vf 0xf4 = FUN_00cd3ce0, no buildings, army or spells).
    /// </summary>
    TownState InitTown(MapObject o, string type, int owner, string? specialization, IEnumerable<TownBuildingInit> buildings, IEnumerable<ArmySlot> garrison, bool mapLoad = false)
    {
        var t = new TownState { Object = o.Index, Type = type, Owner = owner, Pos = o.Pos, Specialization = specialization };
        // Town init 00cd6460 over the map's buildings list (AdvMapTown +0x1a4: Type, InitialUpgrade, MaxUpgrade):
        // limit (record +0x28) = min(MaxUpgrade, data maximum) — BLD_UPG_NONE forbids the building — and the
        // start level = min(InitialUpgrade, limit); the town hall is raised to level 1 when lower (any town type).
        foreach (var b in buildings)
        {
            int limit = Math.Min(b.Max, Db.MaxLevel(type, b.Type));
            t.MaxLevel[b.Type] = limit;
            t.Built[b.Type] = Math.Min(b.Initial, limit);
        }
        if (t.Level("TB_TOWN_HALL") < 1) t.Built["TB_TOWN_HALL"] = 1;
        // 00cd6460 builds every start level through 00cd4a40 (free); in a network game that path draws and rerolls
        // (TownSpellsOnBuild). The guild, runes and warcries are rolled again below, so only the draws remain.
        // The town hall's raise to level 1 is not traced as a build. Order: the map's list (the exe walks a hash map;
        // only the number of draws survives the rolls below).
        if (S.Networked)
            foreach (var b in buildings)
                for (int lvl = 0; lvl < Math.Min(b.Initial, t.MaxLevel.GetValueOrDefault(b.Type)); lvl++)
                    TownSpellsOnBuild(t, b.Type, lvl);
        // Buildings the map doesn't mention are allowed up to the town type's maximum.
        if (Db.Buildings.TryGetValue(type, out var defs))
            foreach (var d in defs)
                if (!t.MaxLevel.ContainsKey(d.Type)) { t.MaxLevel[d.Type] = Db.MaxLevel(type, d.Type); t.Built.TryAdd(d.Type, 0); }
        foreach (var g in garrison) t.Garrison.TryAdd(g.Creature, g.Count);
        // 00cd79d0: a neutral town (owner id 0) whose garrison slots made no creature gets one stack of its type's
        // TownTypesInfo NeutralCreature (00413550 +0xa0), count 2 x its weekly growth (record +0xa8). Applied at map load
        // (0041d360 → 0041aad0); whether a script-made town takes this init is not traced.
        if (mapLoad && owner < 0 && t.Garrison.All(s => s is not { Count: > 0 }) && Db.TownNeutralCreature.TryGetValue(type, out var nc) && Core.Creatures.TryGetValue(nc, out var ncd))
            t.Garrison.TryAdd(nc, 2 * ncd.WeeklyGrowth);
        // Initial creature pools: the start levels go through the build path (00cd6460 → vf 0x6c → 00cd4a40), whose
        // new pool (FUN_00cd0710 at 00cd4e42) holds the base creature's WeeklyGrowth. No weekly update runs at map
        // start: 00993bf0 (IAdvMapWeeklyUpdate vf 4 on every object) is reached only from the new-day function
        // 009949d0 (GiveTurnToNextPlayers 00998060), so fort, horde and week bonuses come with the first new week.
        for (int tier = 1; tier <= 7; tier++)
            t.Available[tier - 1] = t.Level($"TB_DWELLING_{tier}") > 0
                && Db.Building(t.Type, $"TB_DWELLING_{tier}", 1)?.Creature is { } dc && Core.Creatures.TryGetValue(dc, out var dcd)
                ? dcd.WeeklyGrowth : 0;
        // FUN_00cd79d0: the guild, runes and warcries are rolled after the initial buildings. The map's per-town
        // spellIDs (AdvMapTown +0xf4) are copied by FUN_00cd1650 into the init record but FUN_00cd5be0 never reads them.
        // 00cd79d0: with a live owner the garrison hero is made (009aae90) and, when his army is empty, given the generated
        // army (009a96d0 → vf 0x1f0(1)) before the spells are rolled: his tracker draws come first.
        // 00cd79d0: the owner set-up 00451c90 (after 00cd6460's start levels) starts the town's visuals before the hero.
        if (mapLoad && _newGamePass) TownInitVisuals(o);
        if (mapLoad && owner >= 0 && o.GarrisonHero != null) PreRollArmy(o.GarrisonHero);
        RollTownSpells(t);
        RollTradeGuild(t);   // the start levels go through 00cd4a40 (00cd6460), which draws for ability 0x1d
        // 00cd6460 after the start levels (free builds, no reset): counter +0x178 = vf 0x80, the owner's build period.
        t.BuildCounter = TownBuildPeriod(t);
        return t;
    }

    void SetupObjects()
    {
        _newGamePass = true;
        // World ids (docs/rules/WORLD_IDS.md): when the map is traced to the end, each object takes its id before its set-up
        // (its own streams key on it) — the statics' ids from passes 1-2, then pass 3 in list order, as 0041e600.
        WorldIds.Trace? ids = null;
        int next = 0;
        if (WorldIdsTraceable())
        {
            ids = WorldIds.Compute(Map, null, staticsOnly: true);
            S.WorldIds = ids.ObjectId;
            next = ids.Next;
        }
        var facts = new WorldFacts(this);
        // Passes 1 and 2 (0041e600): the statics, those with passableTiles first; their visual starts draw on the tracker.
        foreach (bool passable in new[] { true, false })
            foreach (var o in Map.Objects)
                if (o.Kind == ObjectKind.Static && (o.Shared.Passable.Count > 0) == passable) StaticVisuals(o);
        foreach (var o in Map.Objects)
        {
            // The artifact generator's counts (+4 of its records, 009cf5f0) rise for every artifact made through it, in the
            // order 0041d360 makes the objects: a placed hero's artifacts with the hero (009aa300), before later picks.
            if (HeroMadeAtLoad(o) is { } h) foreach (var a in h.Artifacts) CountGeneratedArtifact(a);
            if (ids == null || o.Kind == ObjectKind.Static) { SetupPassObject(o); continue; }
            S.WorldIds![o.Index] = next;                     // own offset 0 (a random artifact's comes after its pick)
            SetupPassObject(o);
            var (n, own, _, gap) = WorldIds.ObjectRule(o, facts);
            if (gap != null) throw new InvalidOperationException($"world ids: {gap} at #{o.Index}");
            S.WorldIds[o.Index] = n == 0 ? -1 : next + own;
            next += n;
        }
        _newGamePass = false;
    }
    bool _newGamePass;

    /// <summary>One object of the new game's pass 3 (0041d360), with the tracker draws of its creation in the exe's order.</summary>
    void SetupPassObject(MapObject o)
    {
        if (o.Kind == ObjectKind.Town) SetupMapTown(o);
        else
        {
            // 0041cf10 → 0041c4b0 → 009aaed0: the CHero's second army pass (009aa440 with its flag set, 009aaf14) ends in
            // 009a96d0 — an empty army ("Hero … without army. Generated standard full army for this hero.") is generated
            // there, vf 0x1f0(1), on the tracker — before the hero's map object (008e23a0) and its visuals.
            if (o.Kind == ObjectKind.Hero && PlayerByIndex(o.Owner) != null && o.Hero is { Shared: not null } mh && mh.Class is not ("" or "HERO_CLASS_NONE"))
                PreRollArmy(mh);
            // 0041cc60 (a placeholder a campaign extra fills): 009aa580 → 009aa440(…, 1) gives the new CHero the placeholder
            // record's army and, when it is empty, the generated army (009a96d0 → vf 0x1f0(1), on the tracker) of the extra's
            // hero (his town and specialization), before the map object.
            if (o.Kind == ObjectKind.Hero && PlayerByIndex(o.Owner) != null && o.Hero is { Class: "HERO_CLASS_NONE" } ph
                && PlaceholderExtra(o) is { } px && !ph.Army.Any(a => a.Count > 0 && a.Creature.Length > 0))
            {
                var tmp = new HeroState { DefId = px.Def.Id, Town = px.Def.Town, Specialization = px.Def.Specialization ?? "" };
                GiveStartingArmy(tmp);
                _preRolledArmies[ph] = tmp.Army;
                _generatedCreatures[ph] = tmp.Army.Count(x => x != null);
            }
            PassCtorVisuals(o);   // the kinds whose visual starts all come before their own draws
        }
        // 00455ea0: a prison's editor hero is made in the constructor; an empty army is generated at once (0045a320 < 1 →
        // vf 0x1f0(1), its rolls on the tracker). Kept for the hero made in SetupHeroes.
        if (o.Kind == ObjectKind.Prison && !o.RandomHero && o.Hero?.Shared != null) PreRollArmy(o.Hero);
        SetupObject(o);
    }

    /// <summary>Generated armies the object pass rolled for heroes made later in <see cref="SetupHeroes"/> (by map instance).</summary>
    readonly Dictionary<HeroInstance, Stack?[]> _preRolledArmies = new(ReferenceEqualityComparer.Instance);
    /// <summary>The CCreatures of each army <see cref="PreRollArmy"/> generated (world ids).</summary>
    readonly Dictionary<HeroInstance, int> _generatedCreatures = new(ReferenceEqualityComparer.Instance);
    /// <summary>The CCreatures of each reserve hero's generated army (0041c600 → vf 0x1f0(1)), for the world ids.</summary>
    readonly Dictionary<HeroInstance, int> _reserveArmies = new(ReferenceEqualityComparer.Instance);
    /// <summary>The guard variant each abandoned mine of the pass drew (world ids).</summary>
    readonly Dictionary<int, int> _mineVariants = new();

    /// <summary>
    /// The generated army (vf 0x1f0(1) = 00b57de0) of a hero the exe builds during the object pass with an empty editor army
    /// (a map hero, a prison's hero: 009aaed0 → 009aa440(…, 1) → 009a96d0, where 0045a320 counts no filled slot; a town's
    /// garrison hero: 00cd79d0 → 009a96d0), rolled at that point of the tracker stream.
    /// </summary>
    void PreRollArmy(HeroInstance hi)
    {
        if (hi.Shared == null || hi.Army.Any(a => a.Count > 0 && a.Creature.Length > 0)) return;
        var tmp = new HeroState { DefId = hi.Shared.Id, Town = hi.Town, Specialization = hi.Shared.Specialization ?? "" };
        GiveStartingArmy(tmp);
        _preRolledArmies[hi] = tmp.Army;
        _generatedCreatures[hi] = tmp.Army.Count(s => s != null);   // 0045a290: one CCreature per stack, never merged
    }

    /// <summary>The hero 0041d360 makes with this object at a new game: a map hero of a player in the game (0041ce20),
    /// a prison's editor hero (00456134), a town's garrison hero with a live owner (00cd79d0).</summary>
    HeroInstance? HeroMadeAtLoad(MapObject o) => o.Kind switch
    {
        // A placeholder's CHero (0041cc60 → 009aafa0) gets no artifacts; one no extra fills makes none.
        ObjectKind.Hero when PlayerByIndex(o.Owner) != null && o.Hero?.Class != "HERO_CLASS_NONE" => o.Hero,
        ObjectKind.Prison when !o.RandomHero => o.Hero,
        ObjectKind.Town when PlayerByIndex(o.Owner) != null => o.GarrisonHero,
        _ => null,
    };

    /// <summary>009cf5f0: a new artifact of a type the generator lists (009cf2c0) raises its count by one.</summary>
    void CountGeneratedArtifact(string id)
    {
        if (id.Length == 0 || !ArtifactPools().Any(p => p.Contains(id))) return;
        S.ArtifactsGenerated[id] = S.ArtifactsGenerated.GetValueOrDefault(id) + 1;
    }

    /// <summary>Rolls the dynamic state of one placed object (also used for script-created objects).</summary>
    void SetupObject(MapObject o)
    {
        {
            switch (o.Kind)
            {
                case ObjectKind.Monster:
                {
                    // CAdvMapMonster ctor 004effd0: the main stack by 004ee750(shared creature, Custom, Amount, Amount2,
                    // random factor: 0 for a placed creature, 1 / 2 from the random-monster path 0041ca20), then every
                    // AdditionalStacks item (Creature, CustomAmount, Amount, Amount2) by 004ee750(..., 0).
                    var os = S.Obj(o.Index);
                    int mult = 0;
                    string? groupFile = null;
                    var creature = o.Creature ?? RandomMonster(o.MonsterRandomLevel, o.RacesRandomGroupId, out mult, out groupFile);
                    // 0041ca20 returns 0 when the races filter leaves no candidate: no monster is created.
                    if (creature == null) { os.Removed = true; break; }
                    os.Creature = creature;
                    if (_newGamePass) MonsterBaseVisual(o, creature, groupFile);   // 004effd0's base part, before the stack sizes
                    os.Guards.Add(new Stack(creature, MonsterStackCount(creature, o.CustomAmount, o.Amount, o.Amount2, mult)));
                    for (int i = 0; i < o.AdditionalStacks.Count; i++)
                    {
                        var a = o.AdditionalStacks[i];
                        var (custom, amount2) = i < o.AdditionalStackRolls.Count ? o.AdditionalStackRolls[i] : (true, 0);
                        os.Guards.Add(new Stack(a.Creature, MonsterStackCount(a.Creature, custom, a.Count, amount2, 0)));
                    }
                    if (_newGamePass) MonsterPairVisuals(creature);   // 004ef190 at 004f06c9, after the stacks
                    ApplyNeutralCountCoef(o, os);   // map load, and CreateMonster's command (0042e790 → 0041aad0) alike
                    break;
                }
                case ObjectKind.Treasure:
                    RollTreasure(o);
                    if (_newGamePass) BaseVisual(o.Shared);   // 00a83690 on the picked treasure's shared (0041b350)
                    break;
                case ObjectKind.Artifact:
                {
                    var os = S.Obj(o.Index);
                    if (o.ArtifactId != null)
                    {
                        os.ArtifactId = o.ArtifactId;
                        if (_newGamePass) CountGeneratedArtifact(o.ArtifactId);   // init 004ec660 → generator vf 0 (009cf5f0)
                    }
                    else
                    {
                        // 0041bc30: the generator (009cf1e0: Type 0..2 one class, 3 any) draws on the seed 008e7a40(world seed,
                        // the position's x, y, z truncated by FISTP); the pick is released (vf 0x14) and the object's init
                        // makes it again (009cf5f0): its count rises by one in all.
                        var (lo, hi) = o.Shared.Type switch
                        {
                            "ARTF_RANDOM_MINOR" => (0, 0), "ARTF_RANDOM_MAJOR" => (1, 1), "ARTF_RANDOM_RELIC" => (2, 2), _ => (0, 2),
                        };
                        os.ArtifactId = GenerateArtifact(lo, hi, false, null,
                            ExeHashRandom.Hash(S.WorldSeed, (int)o.RawX, (int)o.RawY, (int)o.RawZ));
                    }
                    // 004ece90 on the map's shared, a random pick on its artifact's own (0041bc30 → 009cf8a0); no pick, no object.
                    if (_newGamePass && os.ArtifactId != null) BaseVisual(o.ArtifactId != null ? o.Shared : ArtifactShared(os.ArtifactId) ?? SharedDef.Empty);
                    // 004ec660 -> 00ca8300 -> 00ca7e40: a wand / scroll keeps the map's spellID, else rolls one; a Rune of
                    // Flame always rolls (NewArtifactInstance); other artifacts carry none.
                    os.SpellId = os.ArtifactId != null && HasInstanceSpell(os.ArtifactId)
                        ? NewArtifactInstance(os.ArtifactId, worn: false, os.ArtifactId is WandArtifact or ScrollArtifact ? o.SpellId : null).Spell
                        : null;
                    foreach (var g in o.Guards) os.Guards.Add(new Stack(g.Creature, g.Count));
                    break;
                }
                case ObjectKind.Mine:
                case ObjectKind.DwarvenWarren:
                case ObjectKind.Garrison:
                {
                    // Map armySlots: guards of a neutral building, the owner's troops of a flagged one.
                    var os = S.Obj(o.Index);
                    os.Owner = PlayerByIndex(o.Owner) != null ? o.Owner : -1;
                    foreach (var g in o.Guards)
                        if (os.Owner >= 0) os.Army.TryAdd(g.Creature, g.Count);
                        else os.Guards.Add(new Stack(g.Creature, g.Count));
                    break;
                }
                case ObjectKind.AbandonedMine:
                {
                    var os = S.Obj(o.Index);
                    var v = AbandonedMineVariant(o.Shared.GuardVariants.Select(gv => gv.Chance).ToList());
                    if (_newGamePass) _mineVariants[o.Index] = v;
                    if (v >= 0) foreach (var g in o.Shared.GuardVariants[v].Guards) os.Guards.Add(new Stack(g.Creature, g.Count));
                    break;
                }
                case ObjectKind.Dwelling:
                {
                    var os = S.Obj(o.Index);
                    os.Owner = PlayerByIndex(o.Owner) != null ? o.Owner : -1;
                    var creatures = o.Shared.DwellingCreatures;
                    os.Available = new int[creatures.Count];
                    // 009a6a00 = the flagged constructor (a random dwelling without a pick makes no object, 0041b9f0).
                    bool visuals = _newGamePass && (RandomDwellingType(o) <= 0 || S.RandomObjects.ContainsKey(o.Index));
                    if (visuals) { BaseVisual(o.Shared); FlaggedVisuals(o.Shared); }
                    // 009a6950 / 009a7700: the single-creature dwellings skip 009a6040 and draw at the set-up — the init calls
                    // vf 0x110 (009a5b90 → 00ce08b0 for these types: the main visual only) before 009a71f0's draw.
                    if (IsSingleCreatureDwelling(o))
                    {
                        if (visuals) BaseVisual(o.Shared);
                        RedrawSingleCreatureDwelling(o, os, 0);
                        break;
                    }
                    var on = DwellingOffer(o);
                    if (visuals) OwnedVisuals(o.Shared);   // init 009a7700: 009a71f0 (no guards at load), then 00451c90
                    os.DwellingOff = on.Select(x => !x).ToArray();
                    for (int i = 0; i < creatures.Count; i++)
                        if (on[i])
                            os.Available[i] = Core.Creatures.TryGetValue(creatures[i], out var cd) ? cd.WeeklyGrowth : 0;
                    RebuildDwellingGuards(o, os);   // 009a7700 → 009a71f0(week, full = 1)
                    break;
                }
                case ObjectKind.Building when AdventureDb.BankFor(o.Shared.Type) is { } bankId:
                    RollBank(o, bankId);
                    break;
                case ObjectKind.Shrine:
                {
                    var os = S.Obj(o.Index);
                    os.SpellId = ShrineSpell(o);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// The creatures a map dwelling offers, H5_Game.exe 009a6040 (from the constructor's 009a6950; dwelling types 0x54,
    /// 0x5e, 0x5f take another path, <see cref="RedrawSingleCreatureDwelling"/>) over the shared's creature list: with a creature level (+0x128, the
    /// random dwelling's 4..7) the creatures of that tier (creature +0x8c); otherwise, when the instance's
    /// RandomCreatures (+0x9c) is set or its creaturesEnabled is empty, each creature with a chance that starts at 20
    /// and rises by 10 per creature (u % 100 + 1 ≤ chance, u = the dwelling's +0x10 vf 0x20 = a version tracker draw,
    /// unsigned; 009a6129), else the
    /// creaturesEnabled flags. A list left empty takes the first creature.
    /// </summary>
    bool[] DwellingOffer(MapObject o)
    {
        var creatures = o.Shared.DwellingCreatures;
        var on = new bool[creatures.Count];
        int level = o.DwellingTier >= 1 ? o.DwellingTier : 0;
        bool random = o.RandomCreatures || o.CreaturesEnabled.Length == 0;
        int chance = 10;
        for (int i = 0; i < creatures.Count; i++)
        {
            if (!Core.Creatures.TryGetValue(creatures[i], out var cd)) continue;
            if (level >= 1) on[i] = cd.Tier == level;
            else if (random) { chance += 10; on[i] = TrackerDraw() % 100 + 1 <= chance; }
            else on[i] = i < o.CreaturesEnabled.Length && o.CreaturesEnabled[i];
        }
        if (creatures.Count > 0 && !on.Any(x => x)) on[0] = true;
        return on;
    }

    void SetupHeroes()
    {
        foreach (var o in Map.OfKind(ObjectKind.Hero))
        {
            if (o.Hero == null) continue;
            var owner = PlayerByIndex(o.Owner) != null ? o.Owner : -1;
            if (owner < 0) continue;   // heroes of absent players are not placed
            // 0041ce20: a map hero whose shared hero has Class 0 (HERO_CLASS_NONE, MapObjects/Utility/EntryPoint.xdb) is
            // a placeholder for the next campaign extra hero (0041cc60); with none left it makes no hero.
            if (o.Hero.Class == "HERO_CLASS_NONE")
            {
                if (NextCampaignExtra(owner, o.Pos) is { } extra)
                {
                    // 009aa580 → 009aa440(…, 1): the placeholder record's army, or the one the pass generated (009a96d0);
                    // 009aa5a0: the war machines the placeholder record (or its shared hero) has.
                    for (int i = 0; i < extra.Army.Length; i++) extra.Army[i] = null;
                    foreach (var a in o.Hero.Army.Where(a => a.Count > 0 && a.Creature.Length > 0).Take(7)) extra.Army.TryAdd(a.Creature, a.Count);
                    if (extra.Army.StackCount() == 0 && _preRolledArmies.Remove(o.Hero, out var pre)) extra.Army = pre;
                    if (Heroes.TryGetValue(extra.DefId, out var xd))
                        (extra.Ballista, extra.FirstAidTent, extra.AmmoCart) = PlaceholderMachines(o.Hero, xd).Final;
                    if (TownAt(o.Pos) is { } et && et.Owner == owner) extra.InTown = et.Object;
                    S.Heroes.Add(extra);
                }
                continue;
            }
            var h = HeroFromInstance(o.Hero, owner, o.Pos);
            if (TownAt(o.Pos) is { } t && t.Owner == owner) h.InTown = t.Object;
            S.Heroes.Add(h);
        }
        // A prison's editor hero is a hero of the game from the start: the CAdvMapPrison constructor (00455ea0, RandomHero
        // +0x8c clear) builds him (009aaed0), adds him to the heroes pool (world vf 0x74 → vf 0), attaches him (hero vf
        // 0x2c(world, 1)), registers his name (world vf 0x140 → CObjectsNamesTable vf 0xc = 00c00080) and generates his
        // army when the editor gave none (00455ea0: 0045a320 < 1 → vf 0x1f0(1)). He has no owner and is on no player's
        // list: the hero natives find him by name (IAdventureMap vf 0x14 → names table 00bffd40), the object lookup
        // 005eaba0 does not (005eab50 wants an owner whose vf 0xbc holds the hero). Kept as a hero that is not alive.
        foreach (var o in Map.OfKind(ObjectKind.Prison))
        {
            if (o.RandomHero || o.Hero?.Shared == null) continue;
            string id = o.Hero.Shared.Id;
            if (S.Heroes.Any(x => x.DefId == id) || S.OffMapHeroes.Any(x => x.DefId == id)) continue;
            var h = HeroFromInstance(o.Hero, -1, o.Pos);
            h.Alive = false;
            S.Heroes.Add(h);
        }
        // 0041ad00 (before the reserve heroes): the map heroes on water get their ship (its visual starts draw).
        PassHeroShipVisuals();
        // Player reserves exist from the start but stay off the map until scripts deploy them. 0041c600 (game start
        // 0041ecd0): per map player 1..8 — every slot, in the game or not (a player whose vf 0x6c is 4 is set to 0 by
        // vf 0x70(0)) — each ReserveHeroes entry 00420bd0 resolves (map player +0x34, stride 8) is built through
        // 0041c4b0 — no check against a hero of the game with the same shared: 009aaed0 → 009aacb0 → 009aa5f0 always makes
        // a new CHero —, handed to the player (vf 0x16c) and given hero vfunc 0x1f0(true): a generated full army replaces
        // the editor's army. A reserve of a player not in our game, or one that is already a hero of the game (a map hero,
        // an earlier reserve), is not kept (GAP: the exe's second CHero of the same shared and the absent player's
        // reserve are not modelled), but his armies are rolled all the same: their draws are on the tracker.
        for (int pi = 0; pi < Math.Min(Map.Players.Count, 8); pi++)
        {
            var p = PlayerByIndex(pi);
            foreach (var hi in Map.Players[pi].ReserveHeroInstances)
            {
                if (hi.Shared == null) continue;
                bool keep = p != null && !S.Heroes.Any(x => x.DefId == hi.Shared.Id) && !S.OffMapHeroes.Any(x => x.DefId == hi.Shared.Id);
                var h = keep ? HeroFromInstance(hi, pi, default)
                    : new HeroState { DefId = hi.Shared.Id, Town = hi.Town, Specialization = hi.Shared.Specialization ?? "" };
                // 0041c4b0 → 009aaed0: with an empty army its second army pass (009aa440 flag 1) generates one (009a96d0 →
                // vf 0x1f0(1), its draws on the tracker) before 0041c600's own vf 0x1f0(1) replaces it.
                int chainArmy = 0;
                if (hi.ExeArmyCreatures == 0)
                {
                    GiveStartingArmy(h);
                    chainArmy = h.Army.Count(x => x != null);
                }
                GiveStartingArmy(h);
                _reserveArmies[hi] = chainArmy + h.Army.Count(x => x != null);   // world ids: one CCreature per stack (0045a290)
                if (!keep) continue;
                S.OffMapHeroes.Add(h);
                S.HeroPool.Remove(h.DefId);
            }
        }
        // Heroes the editor placed in town garrisons (AdvMapTown/GarrisonHero) belong to the town's owner.
        foreach (var o in Map.OfKind(ObjectKind.Town))
        {
            if (o.GarrisonHero == null || S.Town(o.Index) is not { } town || PlayerByIndex(town.Owner) == null) continue;
            if (S.Heroes.Any(x => x.DefId == o.GarrisonHero.Shared?.Id)) continue;
            var h = HeroFromInstance(o.GarrisonHero, town.Owner, EntranceOf(town));
            h.InTown = town.Object;
            h.Garrisoned = true;
            S.Heroes.Add(h);
            S.HeroPool.Remove(h.DefId);
        }
        // Players without a hero start with one in their main town (map "HeroInTown"), drawn from their race. 0041bf80 runs
        // two passes over the set-up's players: pass 0 the players with a chosen start hero (no draw), pass 1 the others —
        // one raw tracker draw each (world vf 0x98 at 0041c08b) seeds the pool's pick 00ce8050: 008e7840(draw, 0, n − 1) over
        // the pool's list (+0x48, in the order the pool was filled: map heroes first, then AvailableHeroes or HEROES_ANY,
        // 00ce8220) of the heroes of the race the player may get. Each start hero then gets his generated army (vf 0x1f0(1)).
        var starts = new List<(PlayerState P, TownState Town, List<HeroDef> Def)>();
        foreach (var p in S.Players)
        {
            if (S.Heroes.Any(h => h.Owner == p.Index)) continue;
            var mp = Map.Players[p.Index];
            if (!mp.HeroInTown) continue;
            var town = S.Towns.FirstOrDefault(t => Map.Objects[t.Object].Uid == mp.MainTownUid)
                ?? (_drawnStartTowns.TryGetValue(p.Index, out int dt) ? S.Town(dt) : null)
                ?? S.Towns.FirstOrDefault(t => t.Owner == p.Index);
            if (town == null) continue;
            // Candidates as the exe's hero lists (00c9f330): HEROES_ANY members of the race that are not ScenarioHero.
            var order = PoolListOrder();
            // 0041c06c..0041c093: pool vf 0x34 = 00ce7f50(draw = tracker vf 0x20(), player, race = player vf 0x34 = player
            // +0x198, the player's race — not the town's) keeps the pool heroes whose race (hero vf 0x254 = +0x84) is it.
            var def = Heroes.Values.Where(d => d.Town == p.Race && IsHireable(d, mp) && Db.InHeroesAny(d) && !Db.IsScenarioHero(d))
                .OrderBy(d => order.TryGetValue(d.Id, out int k) ? k : int.MaxValue).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
            if (def.Count == 0) continue;
            starts.Add((p, town, def));
        }
        foreach (bool chosenPass in new[] { true, false })
            foreach (var (p, town, def) in starts)
            {
                // Custom game: the starting hero chosen on UI/CustomGameWait (00c9e1e0) replaces the random pick.
                var chosen = _startHeroes.GetValueOrDefault(p.Index) is { } sh ? def.FirstOrDefault(d => d.Id == sh) : null;
                if ((chosen != null) != chosenPass) continue;
                var free = def.Where(d => !S.Heroes.Any(x => x.DefId == d.Id)).ToList();
                if (chosen == null && free.Count == 0) continue;
                var pick = chosen ?? free[ExeHashRandom.Range(unchecked((int)TrackerDraw()), 0, free.Count - 1)];
                var h = HeroFromDef(pick, p.Index, EntranceOf(town));
                SetUpHeroBook(h);
                h.InTown = town.Object;
                GiveStartingArmy(h);
                StartHeroVisuals(pick, h);   // 008e3900: the map object after the army (its visual starts draw)
                S.Heroes.Add(h);
            }
        foreach (var h in S.Heroes) h.Mana = MaxMana(h);
    }

    /// <summary>
    /// Game start (0041ecd0 → 0041ad90, after the reserve and start heroes, before the first tavern refill 00990550): for
    /// floor 0 then 1, every object of the floor whose query slot 0x5c (the +0xec table; 009cbf00 returns the IAdvMapPrison
    /// at +0xc8) answers gets that interface's vf0(world) = 004557b0: a RandomHero prison (+0xd4) without a live prisoner
    /// (+0xd0) takes a hero from the pool (vf 0x30 = 00ce77f0 → vf 0x34 = 00ce7f50 with race 2 = any: heroes passing vf 0x1c =
    /// 00ce7920 — in the pool, no player, not taken — one at FUN_008e7840(n − 1)), marks him taken (vf 0x2c = 00ce7bc0),
    /// gives him his full army (vf 0x1f0(true)) and clears the flag.
    /// UNVERIFIED: the floor's object order (taken as the map's), the pool list's order (+0x48, taken as ours) and the
    /// prison's world id +8 (taken as its map object index) in the seed H(world seed, id) (0045580d → 008e7860).
    /// </summary>
    void SetupRandomPrisoners()
    {
        foreach (int floor in new[] { 0, 1 })
            foreach (var o in Map.Objects.Where(o => o.Kind == ObjectKind.Prison && o.RandomHero && o.Pos.Floor == floor))
            {
                var os = S.Obj(o.Index);
                if (os.Removed || os.PrisonerDef != null) continue;
                var cand = S.HeroPool.Where(id => Heroes.ContainsKey(id) && !S.Players.Any(p => p.Tavern.Contains(id))).ToList();
                if (cand.Count == 0) continue;
                // 0045580d: the seed H(world seed, prison +8) (008e7860) goes to the pool's vf 0x30, whose 00ce7f50 draws
                // 008e7840(seed, 0, n − 1) over the candidates.
                var id = cand[ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, WorldId(o.Index)), 0, cand.Count - 1)];
                S.HeroPool.Remove(id);
                var d = Heroes[id];
                var tmp = new HeroState { DefId = id, Town = d.Town, Specialization = d.Specialization };
                GiveStartingArmy(tmp, full: true);
                os.PrisonerDef = id;
                os.PrisonerArmy = tmp.Army;
            }
    }

    /// <summary>
    /// The order of the heroes pool's list (+0x48) as 00ce8220 fills it (<see cref="PoolList"/>; hero id → position).
    /// UNVERIFIED: the heroes the map load put in the pool before it (map heroes, prisoners, reserves) are left out, which
    /// keeps the relative order of the others.
    /// </summary>
    Dictionary<string, int> PoolListOrder()
    {
        var res = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var d in PoolList()) res.TryAdd(d.Id, res.Count);
        return res;
    }

    /// <summary>
    /// The pool build's argument list in order: 00c9f410 copies the map's AvailableHeroes (+0x204) and, on a map under
    /// Maps/Multiplayer (00c9d9e0) with a non-empty list, appends per 00c9f330 the HEROES_ANY heroes of town type 9
    /// (Fortress) then 10 (Stronghold) for Version 1, of 10 for Version 2 — not ScenarioHero (+0x1fc), not listed yet
    /// (00ca0d30), in HEROES_ANY order; 00ce8220 takes HEROES_ANY instead when the list is empty. Unresolved entries are
    /// left out (004a6740 / the cast give null).
    /// </summary>
    internal List<HeroDef> PoolList()
    {
        var any = Db.SharedGroup("HEROES_ANY").Select(path => Core.HeroByPath(path)).OfType<HeroDef>().ToList();
        if (Map.AvailableHeroes.Count == 0) return any;
        var list = Map.AvailableHeroes.Select(id => Heroes.TryGetValue(id, out var d) ? d : null).OfType<HeroDef>().ToList();
        bool multiplayer = Map.Id.Contains("Maps/Multiplayer", StringComparison.Ordinal) || Map.Id.Contains("Maps\\Multiplayer", StringComparison.Ordinal);
        if (multiplayer)
            foreach (var town in Map.Version == 1 ? new[] { "TOWN_FORTRESS", "TOWN_STRONGHOLD" } : Map.Version == 2 ? new[] { "TOWN_STRONGHOLD" } : Array.Empty<string>())
                foreach (var d in any)
                    if (d.Town == town && !Db.IsScenarioHero(d) && !list.Any(x => ReferenceEquals(x, d))) list.Add(d);
        return list;
    }

    static bool IsHireable(HeroDef d, MapPlayer mp) =>
        !d.Id.StartsWith("TEST", StringComparison.OrdinalIgnoreCase) && d.Class.Length > 0 &&
        !mp.BannedHeroes.Contains(d.Id) && (mp.AllowedHeroes.Count == 0 || mp.AllowedHeroes.Contains(d.Id));

    void SetupHeroPool()
    {
        // The players' reserve heroes (built before the pool, 0041c600) are heroes of the game too: a map that lists a
        // reserve in AvailableHeroes (A2C3M3's Bersy, PLAYER_2's reserve deployed by the script on day 2) must not offer
        // it in a tavern.
        //
        // The pool build 00ce8220 (game start 0041ecd0, argument list from 00c9f410, extra list = map +0x2f4) takes the
        // map's AvailableHeroes (+0x204) or, when that list is empty, every hero of HEROES_ANY; a ScenarioHero (shared
        // +0x1fc) only when the map's AdditionallyRollableHeroes names it (00433fa0 on the shared InternalName +0xec) —
        // A2C2M3's RedHeavenHero04..06 (01..03 are not in HEROES_ANY). 00c9f410 appends to a non-empty AvailableHeroes
        // of a map under Maps/Multiplayer (00c9d9e0) the HEROES_ANY heroes (not ScenarioHero, not listed yet, 00c9f330)
        // of town type 9 (Fortress) and 10 (Stronghold) when its Version (+0x48) is 1, of 10 when it is 2 — maps saved
        // before those races. The pool's own order (HeroPool sorted by id here) is not traced.
        var used = new HashSet<string>(S.Heroes.Select(h => h.DefId).Concat(S.OffMapHeroes.Select(h => h.DefId)));
        foreach (var d in Heroes.Values.OrderBy(d => d.Id, StringComparer.Ordinal))
            if (!used.Contains(d.Id) && d.Class.Length > 0 && PlayableRaces.Contains(d.Town) && InPoolList(d.Id)) S.HeroPool.Add(d.Id);
    }

    /// <summary>
    /// Whether the pool build 00ce8220 puts the hero in the pool's list (+0x48, vf 0x3c = 00ce7890) — the heroes on the map
    /// included (found by vf 0x14), and never removed: <see cref="SetupHeroPool"/>'s lists and ScenarioHero rule.
    /// </summary>
    bool InPoolList(string defId)
    {
        if (!Heroes.TryGetValue(defId, out var d)) return false;
        bool scenario = Db.IsScenarioHero(d);
        if (scenario && !Map.AdditionallyRollableHeroes.Contains(d.Id)) return false;
        if (Map.AvailableHeroes.Count == 0) return Db.InHeroesAny(d);
        if (Map.AvailableHeroes.Contains(d.Id)) return true;
        bool multiplayer = Map.Id.Contains("Maps/Multiplayer", StringComparison.Ordinal) || Map.Id.Contains("Maps\\Multiplayer", StringComparison.Ordinal);
        bool appended = multiplayer && (Map.Version == 1 && d.Town == "TOWN_FORTRESS" || Map.Version is 1 or 2 && d.Town == "TOWN_STRONGHOLD");
        return appended && !scenario && Db.InHeroesAny(d);
    }

    HeroState HeroFromDef(HeroDef d, int owner, Tile pos)
    {
        // The pool's own object of this hero, built when a script named him (ScriptPoolHero): the same hero enters
        // play, with what the scripts gave him (the exe's pool hero is one object from the game start on, 00ce8220).
        if (S.Heroes.Find(x => x.PoolHeld && x.DefId == d.Id) is { } held)
        {
            S.Heroes.Remove(held);
            held.PoolHeld = false;
            held.Alive = true;
            held.Owner = owner;
            held.Pos = pos;
            return held;
        }
        var h = new HeroState
        {
            Id = S.NextHeroId++, DefId = d.Id, Name = d.Name.Length > 0 ? d.Name : d.Id, Owner = owner, Pos = pos,
            Class = d.Class, Town = d.Town, Specialization = d.Specialization, Level = 1, Experience = 0,
            Attack = d.Attack, Defence = d.Defence, SpellPower = d.SpellPower, Knowledge = d.Knowledge,
            Skills = d.Skills.ToList(), Perks = d.Perks.ToList(), Spells = d.Spells.ToList(),
            Ballista = d.Ballista, FirstAidTent = d.FirstAidTent, AmmoCart = d.AmmoCart,
            FavoriteEnemies = d.FavoriteEnemies.ToList(),
        };
        if (S.PoolAiDisabled.Contains(d.Id)) h.AiEnabled = false;
        if (d.PrimarySkill is { } ps && h.Skills.All(s => s.SkillId != ps.SkillId)) h.Skills.Insert(0, ps);
        h.Mana = MaxMana(h);
        return h;
    }

    HeroState HeroFromInstance(HeroInstance hi, int owner, Tile pos)
    {
        var h = new HeroState
        {
            Id = S.NextHeroId++, DefId = hi.Shared?.Id ?? "", Name = hi.DisplayName.Length > 0 ? hi.DisplayName : hi.Shared?.Name ?? "",
            Biography = hi.Biography,
            Owner = owner, Pos = pos, Class = hi.Class, Town = hi.Town, Specialization = hi.Shared?.Specialization ?? "",
            Level = Math.Max(1, hi.Level), Experience = hi.Experience,
            Attack = hi.Attack, Defence = hi.Defence, SpellPower = hi.SpellPower, Knowledge = hi.Knowledge,
            Skills = hi.Skills.ToList(), Perks = hi.Perks.ToList(), Spells = hi.Spells.ToList(), Artifacts = hi.Artifacts.ToList(),
            Ballista = hi.Ballista, FirstAidTent = hi.FirstAidTent, AmmoCart = hi.AmmoCart,
            FavoriteEnemies = hi.FavoriteEnemies.ToList(),
        };
        foreach (var a in hi.Army) h.Army.TryAdd(a.Creature, a.Count);
        // A map, prison or town hero got his generated army during the object pass (PreRollArmy: 009aaed0's second army
        // pass → 009a96d0, or the town's 00cd7ca1). A hero built outside the pass (a script's, a reserve hero) is filled
        // here, on the game RNG (its place in the tracker stream is not traced).
        if (h.Army.StackCount() == 0)
        {
            if (_preRolledArmies.Remove(hi, out var pre)) h.Army = pre;
            else GiveStartingArmy(h, draw: NextRand32);
        }
        // 009aacb0 after creating the hero: vf 0x304 (00b4ce30, clamped) with the combined Editable's TalismanLevel, then
        // vf 0x384 (00b56b50) grants the talisman spells.
        SetTalismanLevel(h, hi.TalismanLevel);
        GrantTalismanSpells(h);
        SetUpHeroBook(h);
        return h;
    }

    /// <summary>
    /// The hero army generator, CAdvMapHero vfunc 0x1f0 = FUN_00b57de0(full). The army is first emptied (7 empty slots).
    /// Base creature of tier 1..3: the LAST creature id 1..179 (FUN_00acb380 = 0xb4) whose CreatureTown (record +0x98)
    /// is the hero's town (vfunc 0x254 → +0x84) and whose BaseCreature (+0x100) is CREATURE_UNKNOWN; tier = +0x8c.
    /// <paramref name="full"/> false: one creature of the tier-1 base (FUN_004bd4d0; a missing creature or count &lt; 1
    /// becomes {1 = CREATURE_PEASANT, 1}). True: the specialisation creature (vfunc 0x298 = FUN_00b4bf10, see
    /// <see cref="SpecialisationCreatures"/>); none → one stack each of the tier 1, 2, 3 bases with HeroArmyGeneration
    /// Min/MaxWeekGrowthCoef_TierN (RPGStats +0xb10..+0xb24); a tier-1/2/3 specialisation creature → only
    /// NumSuchStacks_SpecTierN stacks of it with the SpecTierN coefficients (+0xb28..+0xb48); any other tier → the
    /// tier 1 and 2 bases and one forced stack of it (FUN_00b513e0(0, 0, 1, 1)). Each roll is <see cref="StartArmyCount"/>;
    /// every stack goes into the first empty slot (FUN_0045a290), never merged with another.
    /// </summary>
    public void GiveStartingArmy(HeroState h, bool full = true, Func<uint>? draw = null)
    {
        // 00b513e0 draws on [hero − 0xc] = the hero's +0x10: the version tracker (one raw draw per roll, forced or not).
        draw ??= TrackerDraw;
        for (int i = 0; i < h.Army.Length; i++) h.Army[i] = null;
        var tierBase = StartArmyBases(h.Town);
        if (!full)
        {
            PutStack(h, tierBase[1] ?? "CREATURE_PEASANT", 1);
            return;
        }
        var gen = Db.Stats.Node("HeroArmyGeneration");
        float Coef(string name) => (float)gen.Dbl(name);
        void Roll(string? creature, string tierKey, bool forced)
        {
            // GAP: the exe has no guard here (a town without that tier's base dereferences record 0); we skip it.
            if (creature == null || !Core.Creatures.TryGetValue(creature, out var cr)) return;
            int n = tierKey.Length == 0 ? StartArmyCount(cr.WeeklyGrowth, 0, 0, draw())
                : StartArmyCount(cr.WeeklyGrowth, Coef($"MinWeekGrowthCoef_{tierKey}"), Coef($"MaxWeekGrowthCoef_{tierKey}"), draw());
            if (n > 0 || forced) PutStack(h, creature, Math.Max(1, n));
        }
        var spec = SpecialisationCreatures.GetValueOrDefault(h.Specialization);
        int specTier = spec != null && Core.Creatures.TryGetValue(spec, out var sc) ? sc.Tier : 0;
        if (spec == null)
            for (int t = 1; t <= 3; t++) Roll(tierBase[t], $"Tier{t}", false);
        else if (specTier is >= 1 and <= 3)
        {
            int stacks = gen.Int($"NumSuchStacks_SpecTier{specTier}");
            for (int i = 0; i < stacks; i++) Roll(spec, $"SpecTier{specTier}", true);
        }
        else
        {
            Roll(tierBase[1], "Tier1", false);
            Roll(tierBase[2], "Tier2", false);
            Roll(spec, "", true);
        }
    }

    /// <summary>
    /// The CCreatures <see cref="GiveStartingArmy"/>(full) makes for a hero of this town and specialisation (world ids,
    /// docs/rules/WORLD_IDS.md): one per forced roll, one per unforced roll whose count is &gt; 0 — known without the draw
    /// only when the roll's low end lo = growth · min (chopped) is already ≥ 1 (the count is trunc(lo + (hi − lo)·u·2⁻³²)).
    /// Null when a count depends on the draw or a tier base is missing.
    /// </summary>
    public int? StartingArmyCreatures(string town, string specialization)
    {
        var tierBase = StartArmyBases(town);
        var gen = Db.Stats.Node("HeroArmyGeneration");
        int n = 0;
        bool known = true;
        void Roll(string? creature, string tierKey, bool forced)
        {
            if (creature == null || !Core.Creatures.TryGetValue(creature, out var cr)) { known = false; return; }
            if (forced) { n++; return; }
            float lo = X87.Chop((float)cr.WeeklyGrowth * (float)gen.Dbl($"MinWeekGrowthCoef_{tierKey}"));
            if ((int)lo >= 1) n++; else known = false;
        }
        var spec = SpecialisationCreatures.GetValueOrDefault(specialization);
        int specTier = spec != null && Core.Creatures.TryGetValue(spec, out var sc) ? sc.Tier : 0;
        if (spec == null)
            for (int t = 1; t <= 3; t++) Roll(tierBase[t], $"Tier{t}", false);
        else if (specTier is >= 1 and <= 3)
            n += gen.Int($"NumSuchStacks_SpecTier{specTier}");
        else
        {
            Roll(tierBase[1], "Tier1", false);
            Roll(tierBase[2], "Tier2", false);
            Roll(spec, "", true);
        }
        return known ? n : null;
    }

    /// <summary>FUN_00b57de0's table: [tier] = the last creature id 1..179 of the town with tier 1..3 and no BaseCreature.</summary>
    public string?[] StartArmyBases(string town)
    {
        var tierBase = new string?[4];
        foreach (var c in Core.Creatures.Values.Where(c => c.Number is > 0 and < 180).OrderBy(c => c.Number))
            if (c.Town == town && c.BaseCreature is "" or "CREATURE_UNKNOWN" && c.Tier is >= 1 and <= 3) tierBase[c.Tier] = c.Id;
        return tierBase;
    }

    /// <summary>The world's generator (world vf 0x94 → vf 0x20): one 32-bit draw.</summary>
    public uint NextRand32() => (uint)(S.Rng.NextU64() >> 32);

    void PutStack(HeroState h, string creature, int count)
    {
        int slot = Array.FindIndex(h.Army, s => s is not { Count: > 0 });
        if (slot >= 0) h.Army[slot] = new Stack(creature, count);
    }

    /// <summary>
    /// One start-army roll, FUN_00b513e0, under the game's x87 control word (_PC_24 | _RC_CHOP, see <see cref="X87"/>):
    /// hi = growth · max and lo = growth · min (FILD growth, FMUL, FSTP float); u = FILD rand32, which loads it signed,
    /// so a value ≥ 2^31 gets FADD 2^32 (00e0d2e0) and is chopped to 24 bits; then ((hi − lo) · u) · 2^-32 (00e0d2d8),
    /// + lo, every step chopped, and FISTP with the control word | 0xc00 (chop) truncates.
    /// </summary>
    public static int StartArmyCount(int weeklyGrowth, float min, float max, uint rand32)
    {
        float hi = X87.Mul(max, weeklyGrowth), lo = X87.Mul(weeklyGrowth, min);
        double u = rand32 < 0x80000000u ? rand32 : X87.Chop(rand32);
        float r = X87.Mul(X87.Mul(X87.Sub(hi, lo), u), 1.0 / 4294967296.0);
        return (int)X87.Add(lo, r);
    }

    /// <summary>
    /// FUN_00b4bf10 (hero vfunc 0x298): the specialisation (hero +0x8c) looked up in the 24 {spec, creature, …} entries
    /// at 00f75648 (HeroSpecialization / CreatureType enum values in the comments); other specialisations have none.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> SpecialisationCreatures = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["HERO_SPEC_PEASANTS"] = "CREATURE_PEASANT",            // 4 → 1
        ["HERO_SPEC_ARCHERS"] = "CREATURE_ARCHER",              // 5 → 3
        ["HERO_SPEC_FOOTMEN"] = "CREATURE_FOOTMAN",             // 6 → 5
        ["HERO_SPEC_GRIFFINS"] = "CREATURE_GRIFFIN",            // 7 → 7
        ["HERO_SPEC_HOUNDS"] = "CREATURE_HELL_HOUND",           // 18 → 19
        ["HERO_SPEC_SUCCUBUSES"] = "CREATURE_SUCCUBUS",         // 19 → 21
        ["HERO_SPEC_BLADE_MASTER"] = "CREATURE_BLADE_JUGGLER",  // 21 → 45
        ["HERO_SPEC_ELVES"] = "CREATURE_WOOD_ELF",              // 22 → 47
        ["HERO_SPEC_UNICORNS"] = "CREATURE_UNICORN",            // 23 → 51
        ["HERO_SPEC_ZOMBIES"] = "CREATURE_WALKING_DEAD",        // 30 → 31
        ["HERO_SPEC_VAMPIRES"] = "CREATURE_VAMPIRE",            // 31 → 35
        ["HERO_SPEC_GREMLINS"] = "CREATURE_GREMLIN",            // 44 → 57
        ["HERO_SPEC_GOLEMS"] = "CREATURE_IRON_GOLEM",           // 45 → 61
        ["HERO_SPEC_MAGES"] = "CREATURE_MAGI",                  // 46 → 63
        ["HERO_SPEC_SAVAGE"] = "CREATURE_SCOUT",                // 54 → 71
        ["HERO_SPEC_WITCHES"] = "CREATURE_WITCH",               // 55 → 73
        ["HERO_SPEC_MINOTAURS"] = "CREATURE_MINOTAUR",          // 56 → 75
        ["HERO_SPEC_AXE_MASTER"] = "CREATURE_AXE_FIGHTER",      // 61 → 94
        ["HERO_SPEC_BEAR_RIDERS"] = "CREATURE_BEAR_RIDER",      // 62 → 96
        ["HERO_SPEC_MAGISTER"] = "CREATURE_RUNE_MAGE",          // 63 → 100
        ["HERO_SPEC_DEFENDER"] = "CREATURE_DEFENDER",           // 67 → 92
        ["HERO_SPEC_GRIM_FIGHTER"] = "CREATURE_ORC_WARRIOR",    // 71 → 121
        ["HERO_SPEC_CENTAUR_MISTRESS"] = "CREATURE_CENTAUR",    // 73 → 119
        ["HERO_SPEC_ORC_ELDER"] = "CREATURE_ORCCHIEF_BUTCHER",  // 78 → 125
    };

    // ------------------------------------------------------------------ random content

    /// <summary>
    /// The abandoned mine's guard variant at its init (008b5840): W = Σ max(weight, 0) over the shared's variants (+0xec,
    /// 0x14 each); W ≤ 0 draws nothing and makes no guards (-1); else r = T() % W (world vf 0x98 = the version tracker,
    /// unsigned DIV, 008b5930) and the first variant with r below the running sum of max(weight, 0) (signed compare).
    /// </summary>
    int AbandonedMineVariant(IReadOnlyList<int> weights)
    {
        int w = 0;
        foreach (int x in weights) w += Math.Max(x, 0);
        if (w <= 0) return -1;
        uint r = TrackerDraw() % (uint)w;
        int sum = 0;
        for (int i = 0; i < weights.Count; i++)
        {
            sum += Math.Max(weights[i], 0);
            if ((int)r < sum) return i;
        }
        return -1;
    }

    int PickWeighted(IReadOnlyList<int> weights)
    {
        int total = weights.Sum();
        if (total <= 0) return weights.Count > 0 ? 0 : -1;
        int r = S.Rng.Next(total);
        for (int i = 0; i < weights.Count; i++) { if (r < weights[i]) return i; r -= weights[i]; }
        return weights.Count - 1;
    }

    /// <summary>
    /// Random monster (map loader 0041d360 → 0041ca20): MONSTER_RANDOM_Ln takes the RPGRoot group MONSTER_n, and when
    /// a world draw u satisfies u·2⁻³² &lt; Respawn/MonsterDowngradeProb (the float at RPGStats +0x9c) the group
    /// MONSTER_(n−1) instead, passing 2 instead of 1 as the random factor (004effd0 param 5 → 004ee750 param 5, see
    /// <see cref="MonsterStackCount"/>); L1 and MONSTER_RANDOM_ANY (group MONSTER_ANY) have no lower group. The creature
    /// is drawn as u % n among the group's creatures with SubjectOfRandomGeneration (<see cref="AdventureDb.MonsterGroups"/>).
    /// When the monster's RacesRandomGroupID (+0x104) indexes the map's RacesRandomGroups (map +0x2d0), a creature
    /// whose CreatureTown (+0x98) is among that item's BannedRaces is left out (0041cb07..0041cb24: std::find over
    /// [group +4, group +8) must return the end) — the filter comes before the draw, so it changes n; with no
    /// candidate left 0041ca20 returns 0 and no monster is made (null here).
    /// Both draws are the version tracker's (floor record [0] = world vf 0x94; 0041ca58, 0041cb63).
    /// </summary>
    string? RandomMonster(int level, int racesGroup, out int mult) => RandomMonster(level, racesGroup, out mult, out _);

    /// <param name="file">The drawn group entry's AdvMapMonsterShared file (null without group data).</param>
    string? RandomMonster(int level, int racesGroup, out int mult, out string? file)
    {
        mult = 1;
        file = null;
        string primary = level is >= 1 and <= 7 ? $"MONSTER_{level}" : "MONSTER_ANY";
        string? lower = level is >= 2 and <= 7 ? $"MONSTER_{level - 1}" : null;
        string group = primary;
        var pool = Db.MonsterGroups.GetValueOrDefault(primary);
        if (lower != null && Db.MonsterGroups.TryGetValue(lower, out var low) &&
            UnitDraw(TrackerDraw()) < (float)Db.Stats.Get("adventure/Respawn/MonsterDowngradeProb", 0.05))
        {
            pool = low;
            group = lower;
            mult = 2;
        }
        var files = pool == null ? null : Db.MonsterGroupFiles.GetValueOrDefault(group);
        if (pool != null && racesGroup >= 0 && racesGroup < Map.RacesRandomGroups.Count && Map.RacesRandomGroups[racesGroup] is { Count: > 0 } banned)
        {
            var keep = Enumerable.Range(0, pool.Count).Where(i => !banned.Contains(Core.Creatures[pool[i]].Town)).ToList();
            if (keep.Count == 0) return null;
            pool = keep.Select(i => pool[i]).ToList();
            files = files == null ? null : keep.Select(i => files[i]).ToList();
        }
        if (pool is { Count: > 0 })
        {
            int k = (int)(TrackerDraw() % (uint)pool.Count);
            file = files?[k];
            return pool[k];
        }
        // No group data: any stock creature of the tier with a map model.
        var any = Core.Creatures.Values
            .Where(c => c.Stock && c.WeeklyGrowth > 0 && c.Id != "CREATURE_UNKNOWN" && c.MonsterSharedPath != null && (level is 0 or 8 || c.Tier == level))
            .OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        mult = 1;
        return any.Count == 0 ? "CREATURE_PEASANT" : any[S.Rng.Next(any.Count)].Id;
    }

    uint NextU32() => (uint)S.Rng.NextU64();

    /// <summary>
    /// The exe's u32 → [0, 1) conversion (0041ca20, 004ee750, 009919a0): FILD of the draw as a signed int, + 2^32
    /// (double 00e0d2e0) when negative, × 2⁻³² (00e0d2d8), under the game's 24-bit chop precision (<see cref="X87"/>).
    /// </summary>
    public static float UnitDraw(uint u) => X87.Mul(DrawValue(u), 1.0 / 4294967296.0);

    /// <summary>FILD of a u32 draw read as a signed int, plus 2^32 when negative (FADD under 24-bit chop).</summary>
    static double DrawValue(uint u) => (int)u < 0 ? X87.Chop(u) : (int)u;

    /// <summary>
    /// Stack size of a map monster's stack, FUN_004ee750(creature, custom, amount, amount2, random): with Custom set, the
    /// map's Amount, or Amount + u % (Amount2 − Amount + 1) when Amount2 is larger. Otherwise, from the Respawn block
    /// (RPGStats +0x90 MonstersMin, +0x94 MonstersMax, +0x98 MonstersRandomUpgradeSub, +0xa0 MonsterDowngradeMult):
    /// t = (max − min)·u·2⁻³² + min; sub = MonstersRandomUpgradeSub when the random factor is non-zero and the creature
    /// is an upgrade (BaseCreature, creature +0x100) or of TOWN_NO_TYPE (CreatureTown +0x98 = 2), else 0;
    /// n = (int)((√CreatureTier · t − sub) · WeeklyGrowth) (creature +0x8c, +0xa8; √ by the table 0046ed30), at least 1;
    /// with random factor 2 (a downgraded random monster) n = (int)(n · MonsterDowngradeMult). A result below 1 is 1
    /// ("Zero count monster at …"). All x87 steps under the game's 24-bit chop (<see cref="X87"/>).
    /// </summary>
    int MonsterStackCount(string creature, bool custom, int amount, int amount2, int random)
    {
        var cd = Core.Creatures.GetValueOrDefault(creature);
        if (cd == null) return 1;   // 0089fbf0 finds no creature: 004ee750 returns 1
        float Stat(string k, double d) => (float)Db.Stats.Get("adventure/Respawn/" + k, d);
        uint u = custom && amount2 <= amount ? 0u : TrackerDraw();   // the monster's +0x10 = the version tracker
        return NeutralStackCount(cd, custom, amount, amount2, random, u,
            Stat("MonstersMin", 2), Stat("MonstersMax", 3), Stat("MonstersRandomUpgradeSub", 0.3), Stat("MonsterDowngradeMult", 2));
    }

    /// <summary>The arithmetic of <see cref="MonsterStackCount"/> for one draw <paramref name="u"/> (FUN_004ee750).</summary>
    public static int NeutralStackCount(CreatureDef cd, bool custom, int amount, int amount2, int random, uint u,
        float min, float max, float upgradeSub, float downgradeMult)
    {
        int n;
        if (custom)
        {
            n = amount;
            if (amount < amount2) n = amount + (int)(u % ((uint)(amount2 - amount) + 1));
        }
        else
        {
            bool upgradeOrNeutral = cd.BaseCreature is { Length: > 0 } and not "CREATURE_UNKNOWN" || cd.Town == "TOWN_NO_TYPE";
            float sub = random != 0 && upgradeOrNeutral ? upgradeSub : 0f;
            float t = X87.Add(X87.Mul(X87.Mul(X87.Sub(max, min), DrawValue(u)), 1.0 / 4294967296.0), min);
            float g = X87.Mul(X87.Sub(X87.Mul(TableSqrt(cd.Tier), t), sub), cd.WeeklyGrowth);
            n = (int)g;
            if (n <= 1) n = 1;
            if (random == 2) n = (int)X87.Mul(n, downgradeMult);
        }
        return n < 1 ? 1 : n;
    }

    /// <summary>
    /// The exe's table square root FUN_0046ed30: 0 for +0.0; otherwise the exponent ((bits + 0xc0800000) &gt;&gt; 1) +
    /// 0x3f800000 masked to 0x7f800000, the mantissa from the table 00f92810[(bits &gt;&gt; 8) &amp; 0xffff] that the static
    /// initialiser 0046ee40 fills for x = 2..4 (index 0..0x7fff) and 1..2 (0x8000..) with the mantissa of the bisection
    /// root 0046ebb0 (64 halvings of [0, x + 1], keeping the low end) stored as a float. It runs before WinMain sets the
    /// chop control word, so rounded to nearest: (float)√x of x cut to a 15-bit mantissa.
    /// </summary>
    public static float TableSqrt(float x)
    {
        uint bits = BitConverter.SingleToUInt32Bits(x);
        if (bits == 0) return 0f;
        uint idx = (bits >> 8) & 0xffff;
        float xm = BitConverter.UInt32BitsToSingle(((idx & 0x8000) != 0 ? 0x3f800000u : 0x40000000u) | ((idx & 0x7fff) << 8));
        uint mant = BitConverter.SingleToUInt32Bits((float)Math.Sqrt(xm)) & 0x7fffff;
        uint exp = (((bits + 0xc0800000u) >> 1) + 0x3f800000u) & 0x7f800000u;
        return BitConverter.UInt32BitsToSingle(exp | mant);
    }

    /// <summary>
    /// IAdvMapMonster vf0 = 004ef500, run when the monster enters the world (0041aad0 → 0041aa40 calls vf0 of the first
    /// of the object's query slots 4 / 0x20 / 0x1c that answers; the monster's 0x1c returns its +0xc8): unless the map
    /// monster has DoesNotDependOnDifficulty (+0xdd), every stack's count becomes (int)(count · CountCoef) (chop), at
    /// least 1. The coefficient (0098ded0 → 004f6850) is the difficulty's item of NeutralsInCampaign/CountCoefs
    /// (RPGStats +0xc8) in a campaign (game settings +9) or NeutralsNotInCampaign/CountCoefs (+0xf0), 1 past the list;
    /// 004f6850 maps the difficulty enum 0 → item 1, 1 → item 0, 2 → 2, 3 → 3, i.e. items easy, normal, hard, heroic
    /// as our <see cref="AdvState.Difficulty"/>. Monsters entering with the hook: the map load (0041e600 → 0041e570) and
    /// the creature-week spawn (009919a0) and the script's CreateMonster (005c8aa0 queues the command of vtable 00e0e030,
    /// whose execute vf 0x1c = 0042e790 builds the monster with 004f06f0 and adds it through 0041aad0 like the others).
    /// The vf's first part (world vf 0xd4 → 0063ee50) is not ported.
    /// </summary>
    void ApplyNeutralCountCoef(MapObject o, ObjState os)
    {
        if (o.DoesNotDependOnDifficulty) return;
        float k = NeutralCoef("CountCoefs");
        foreach (var g in os.Guards)
        {
            if (g.Count <= 0) continue;
            int n = (int)X87.Mul(g.Count, k);
            g.Count = n <= 1 ? 1 : n;
        }
    }

    /// <summary>The difficulty's item of adventure/Neutrals[Not]InCampaign/&lt;list&gt; (004f6850 / 004f67b0 / 004f68f0), 1 past the list.</summary>
    float NeutralCoef(string list)
    {
        var coefs = Db.Stats.Node((S.Campaign ? "adventure/NeutralsInCampaign/" : "adventure/NeutralsNotInCampaign/") + list)?.Elements("Item").ToList();
        return coefs != null && S.Difficulty >= 0 && S.Difficulty < coefs.Count ? (float)XmlHelpers.ParseDouble(coefs[S.Difficulty].Value, 1) : 1f;
    }

    /// <summary>A random artifact of the class (null = any) from the map's generator (<see cref="GenerateArtifact(int, int)"/>).</summary>
    string? RandomArtifact(string? cls) => GenerateArtifact(cls);

    /// <summary>
    /// Treasure contents as the exe's reward roller FUN_00a82720 reads them: the amount is the object's own
    /// (IsCustom / Amount, object +0xc8 / +0xcc) or a roll in the shared MinResource..MaxResource (+0xf0 / +0xf4);
    /// the campfire always rolls. Per type: resource piles give the amount (gold × 100); the campfire's roll r gives
    /// r / 6 of resource r % 6 and 100 gold per unit; the chest, sea chest and flotsam keep the amount
    /// (<see cref="ObjState.Variant"/> = amount − 1) and resolve it on the visit (<see cref="VisitTreasure"/>).
    /// The exe rolls on the visit from the treasure's own hashed stream (<see cref="TreasureDraw"/>), so the result is
    /// the same whenever it is drawn; the hero's Fortunate Adventurer bonus is applied there.
    /// </summary>
    void RollTreasure(MapObject o)
    {
        ResolveTreasure(o);
        var os = S.Obj(o.Index);
        int Roll() => TreasureDraw(o).Amount;
        switch (o.Shared.Type)
        {
            case "TREASURE_WOOD": os.ResourceKind = Purse.Wood; os.Amount = Roll(); break;
            case "TREASURE_ORE": os.ResourceKind = Purse.Ore; os.Amount = Roll(); break;
            case "TREASURE_MERCURY": os.ResourceKind = Purse.Mercury; os.Amount = Roll(); break;
            case "TREASURE_CRYSTAL": os.ResourceKind = Purse.Crystal; os.Amount = Roll(); break;
            case "TREASURE_SULFUR": os.ResourceKind = Purse.Sulfur; os.Amount = Roll(); break;
            case "TREASURE_GEMS": os.ResourceKind = Purse.Gem; os.Amount = Roll(); break;
            // 00a82a64: the amount (data 5..10, maps' custom amounts 1..60) is in hundreds.
            case "TREASURE_GOLD": os.ResourceKind = Purse.Gold; os.Amount = Roll() * 100; break;
            // TREASURE_RANDOM became one of the TREASURE_ANY shareds at creation (ResolveTreasure, 0041b350); one
            // still random here (no group in the data) holds nothing.
            case "TREASURE_CAMPFIRE":
            {
                // 00a82a75: r in MinResource..MaxResource (data 24..36), custom amount ignored (00a8289d);
                // resource r % 6 (wood, ore, mercury, crystal, sulfur, gems), count r / 6.
                int r = TreasureDraw(o).Amount;
                os.ResourceKind = r % 6;
                os.Amount = r / 6;
                break;
            }
            case "TREASURE_CHEST":
            {
                // 00a829bd: a minor artifact when a roll of 0..99 is below ChestMinorArtifactChance (RPGStats +0xc0,
                // 2 without stats); otherwise gold or experience by the amount (data 1..3).
                int chance = Db.Stats.Root.Element("adventure").Int("ChestMinorArtifactChance", 2);
                if (TreasureChanceRoll(o) < chance) os.ArtifactId = RandomArtifact("ARTF_CLASS_MINOR");
                os.Variant = Roll() - 1;
                break;
            }
            case "TREASURE_FLOATSAM": os.Variant = Roll() - 1; break;
            case "TREASURE_SEA_CHEST": os.Variant = Roll() - 1; break;
            case "TREASURE_SHIPWRECK": RollShipwreck(os, footman: o.Shared.MinResource == 1, TreasureChanceRoll(o)); break;
            default: os.Amount = Roll(); break;
        }
    }

    /// <summary>
    /// 00a82720: the treasure's amount and the stream state after it. The stream is H(world seed, object +8) (world vf
    /// 0x124 + 008e7860, 00a82883); the amount is the object's custom Amount (IsCustom, +0xc8 / +0xcc) — except for the
    /// campfire (type 8), which always rolls — else 008e77e0(&amp;state, MinResource, MaxResource) (00a8298e), which
    /// advances the state; the state then goes to Fortunate Adventurer (vf 0x178, 00a82a97).
    /// </summary>
    (int Amount, int State) TreasureDraw(MapObject o)
    {
        int st = ExeHashRandom.Hash(S.WorldSeed, WorldId(o.Index));
        if (o.TreasureCustom && o.Shared.Type != "TREASURE_CAMPFIRE") return (o.TreasureAmount, st);
        int min = o.Shared.MinResource, max = Math.Max(o.Shared.MinResource, o.Shared.MaxResource);
        return (ExeHashRandom.Next(ref st, min, max), st);
    }

    /// <summary>00a82720: the chest's minor-artifact roll and the shipwreck's roll, 008e7840(H(world seed, object +8, 1), 0, 99)
    /// (008e7930 at 00a82851 / 00a82a13).</summary>
    int TreasureChanceRoll(MapObject o) => ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, WorldId(o.Index), 1), 0, 99);

    void RollBank(MapObject o, string bankId)
    {
        if (!Db.Banks.TryGetValue(bankId, out var bank) || bank.Variants.Count == 0) return;
        var os = S.Obj(o.Index);
        os.Variant = PickWeighted(bank.Variants.Select(v => v.Chance).ToList());
        os.Guards.Clear();
        foreach (var g in bank.Variants[os.Variant].Guards)
        {
            bool first = S.Rng.Next(100) < g.Chance1;
            var cr = first ? g.Creature1 : g.Creature2;
            int n = first ? S.Rng.Range(g.Min1, g.Max1) : S.Rng.Range(g.Min2, g.Max2);
            if (cr.Length > 0 && cr != "CREATURE_UNKNOWN" && n > 0) os.Guards.Add(new Stack(cr, n));
        }
    }
}
