using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

/// <summary>
/// Callbacks the map-script layer (H5.Scripting) installs on the rules engine. All optional;
/// with no hooks the engine behaves exactly as without scripts.
/// </summary>
public interface IAdventureScriptHooks
{
    /// <summary>SetRegionBlocked: the tile is closed to this player's heroes.</summary>
    bool IsTileBlocked(int player, Tile tile);
    /// <summary>
    /// A hero is about to interact with an object. Return true when scripts take over the
    /// interaction (object disabled with SetObjectEnabled / SetDisabledObjectMode), in which case
    /// the engine skips the normal effect.
    /// </summary>
    bool InterceptVisit(HeroState hero, MapObject obj);
    /// <summary>A hero stepped onto a tile; return true to stop the movement there (enter-and-stop regions).</summary>
    bool StopMovementAt(HeroState hero, Tile from, Tile to);
    /// <summary>
    /// SetDisabledObjectMode mode (0..3) of an object disabled with SetObjectEnabled, or null while it is enabled
    /// (read by the hover action 005ff8f0 through the getters 004544f0 / 004545e0).
    /// </summary>
    int? DisabledObjectMode(MapObject obj) => null;
}

public sealed partial class Adventure
{
    public IAdventureScriptHooks? ScriptHooks { get; set; }

    /// <summary>
    /// Attaches combat scripts to a battle about to be played out (null = none). The stock engine
    /// runs combat scripts only in the combat screen (FUN_0054c2f0), never in multiplayer/hotseat.
    /// </summary>
    public Func<H5.Combat.Battle, H5.Combat.IBattleScriptSession?>? BattleScripts { get; set; }

    /// <summary>
    /// Where drivers (bots, sessions) should send commands so that scripts see them; null means
    /// <see cref="Apply"/> directly. The script host sets this to its own Apply wrapper.
    /// </summary>
    public Func<AdvCommand, AdvResult>? CommandSink { get; set; }

    /// <summary>
    /// Runs a script-initiated change and returns the events it produced, without disturbing
    /// the events of a command currently being applied.
    /// </summary>
    public List<AdvEvent> RunScriptAction(Action action)
    {
        var saved = _ev;
        _ev = new List<AdvEvent>();
        // The exe's hero code calls the objectives checker as the change happens (Adventure.SeerHutEvents): the heroes
        // a script changed are checked at the end of its action, not at the next command (whose events a rejection
        // would drop).
        var before = HeroQuestEventsActive() | ObjHeroEventsActive() ? _questSigs ?? QuestSigs() : null;
        try { action(); }
        finally
        {
            if (before != null && !S.Finished)
            {
                HeroQuestEvents(before);
                _questSigs = HeroQuestEventsActive() | ObjHeroEventsActive() ? QuestSigs() : null;
            }
            // Stacks a script made (creature natives, hero and garrison set-up, campaign bonuses) are numbered here, as a
            // command's are at its end: the state never holds an unnumbered stack at a save or a hash.
            EnsureStackIds();
            var produced = _ev;
            _ev = saved;
            _scriptCaptured = produced;
        }
        return _scriptCaptured;
    }

    List<AdvEvent> _scriptCaptured = new();

    // ---- wrappers over engine internals, for script bindings (call inside RunScriptAction) ----

    public HeroState? HeroByName(string name) =>
        S.Heroes.Find(h => h.Alive && (h.DefId == name || h.Name == name));

    /// <summary>
    /// A hero by script name wherever it is: on the map, in a player's reserve, or dead — hero
    /// script functions work "regardless of where the hero is" (script reference).
    /// </summary>
    public HeroState? HeroByNameAnywhere(string name) =>
        HeroByName(name)
        ?? S.OffMapHeroes.Find(h => h.DefId == name || h.Name == name)
        ?? S.Heroes.Find(h => h.DefId == name || h.Name == name);

    /// <summary>
    /// Whether the name is a hero of the heroes pool that has not been in play: the game start (0041ecd0) registers every
    /// hero the pool build 00ce8220 returns — the map's AvailableHeroes, or HEROES_ANY when that list is empty — in the
    /// names table (world vf 0x140 → vf 0xc = 00c00080), so the hero natives' lookup (IAdventureMap vf 0x14 = 006033c0 →
    /// 00bffd40) finds them; no hero is ever taken out of that table. Ours keeps such heroes as ids only.
    /// A ScenarioHero of the list is built as well: 00ce8220 only leaves him out of the rollable list (vf 0x40).
    /// </summary>
    public bool PoolHeroExists(string name) =>
        name.Length > 0 && Heroes.TryGetValue(name, out var d) && HeroByNameAnywhere(name) == null &&
        (InPoolList(name) || (Map.AvailableHeroes.Count == 0 ? Db.InHeroesAny(d) : Map.AvailableHeroes.Contains(d.Id)));

    /// <summary>
    /// The hero object of a pool hero a script names (<see cref="PoolHeroExists"/>). The exe's pool holds one hero object
    /// per pool hero from the game start (00ce8220: 009aafa0(0, 0, shared) for every hero the pool does not hold yet, no
    /// army — a tavern slot gives one, 004fd600), and the hero natives find it through the names table (IAdventureMap
    /// vf 0x14), so GetHeroStat, GiveExp, ChangeHeroStat … work on a hero nobody has hired. Ours builds the object at the
    /// first such call: not alive, ownerless, kept in the heroes list as a prison's hero is, and
    /// <see cref="HeroFromDef"/> hands this same object over when the hero enters play.
    /// </summary>
    public HeroState ScriptPoolHero(string defId)
    {
        var h = HeroFromDef(Heroes[defId], -1, default);
        SetUpHeroBook(h);
        S.PoolAiDisabled.Remove(defId);   // HeroFromDef applied it: the flag is the object's from here on
        h.Alive = false;
        h.PoolHeld = true;
        S.Heroes.Add(h);
        return h;
    }

    /// <summary>EnableHeroAI on a pool hero (<see cref="PoolHeroExists"/>): the flag he has when he enters play.</summary>
    public void SetPoolHeroAi(string defId, bool enabled)
    {
        if (enabled) S.PoolAiDisabled.Remove(defId); else S.PoolAiDisabled.Add(defId);
    }

    public MapObject? ObjectByName(string name) =>
        string.IsNullOrEmpty(name) ? null : Map.Objects.Find(o => o.Name == name && !(S.Objects.TryGetValue(o.Index, out var os) && os.Removed));

    /// <summary>
    /// A script caravan by name: CCreateCustomCaravanCmd (00429250) puts the caravan in the world's names table
    /// (00ce5b30), so the map's name lookup (vf 0x14: IsObjectExists, GetObjectPosition, AddObjectCreatures 005ccec0 ...)
    /// finds it like any named object. The first of two same-named caravans (the name is not checked for uniqueness).
    /// </summary>
    public CaravanState? CaravanByName(string name) =>
        string.IsNullOrEmpty(name) ? null : S.Caravans.Find(c => c.Name == name);

    public IEnumerable<MapObject> ObjectsAtTile(Tile t) => ObjectsAt(t);
    public HeroState? HeroAtTile(Tile t) => HeroAt(t);
    public bool ArePlayersAllied(int a, int b) => Allied(a, b);

    /// <summary>
    /// GiveArtefact (exe CGiveArtifact cmd Execute 0x00431fe0): the artifact is worn when its slot
    /// has room (hero vf 0x80/0x84), otherwise it goes to the backpack.
    /// </summary>
    public void ScriptGiveArtifact(HeroState h, string artifact)
    {
        if (Core.Artifacts.TryGetValue(artifact, out var def) && SlotCapacity(def.Slot) is var cap && cap > 0
            && h.Artifacts.Count(a => Core.Artifacts.TryGetValue(a, out var d) && d.Slot == def.Slot) < cap)
            GiveArtifact(h, artifact, announce: true);
        else
        {
            BagAdd(h, artifact);
            Emit(new ArtifactGained(h.Id, artifact) { Announce = true });
            LogArtifactGained(h);
            RumourArtifactGained(h, artifact);
        }
    }

    /// <summary>
    /// RemoveArtefact (exe cmd Execute 0x0042b1d0, hero vf 0x7c = 0x00b4b6f0 / vf 0x90): the worn copy
    /// first, else one from the backpack. Artifact stat bonuses are not part of the base attributes
    /// (they apply in battle), so nothing is subtracted here.
    /// </summary>
    public bool ScriptRemoveArtifact(HeroState h, string artifact)
    {
        if (h.Artifacts.Remove(artifact)) TakeInstance(h, artifact, true);
        else if (BagRemove(h, artifact)) TakeInstance(h, artifact, false);
        else return false;
        Emit(new HeroStatChanged(h.Id, "artifact_removed:" + artifact, 0));
        return true;
    }

    public bool ScriptLearnSpell(HeroState h, string spell) => LearnSpell(h, spell, force: true);

    public void ScriptAddStat(HeroState h, string stat, int delta) => AddStat(h, stat, delta);

    public void ScriptGainExperience(HeroState h, long amount) => GainExperience(h, amount);

    public void ScriptRemoveObject(int index) => RemoveObject(index);

    public void ScriptCaptureObject(MapObject o, int player)
    {
        var os = S.Obj(o.Index);
        var p = PlayerByIndex(player);
        if (p != null) Capture(o, os, p);
        else
        {
            os.Owner = -1;
            Emit(new ObjectCaptured(o.Index, -1));
            ObjEventOwnerChanged();
        }
    }

    public void ScriptCaptureTown(HeroState? h, TownState t, int player)
    {
        if (h != null && h.Owner == player) { CaptureTown(h, t); return; }
        if (t.Owner != player && PlayerByIndex(player) != null) RumourCaptured(O(t.Object), player);
        LogTownOwner(t.Owner, player);
        int prev = t.Owner;
        if (prev != player) JoinTownList(t);
        t.Owner = player;
        t.OwnedSinceDay = S.Day;
        S.Obj(t.Object).Owner = player;
        Emit(new ObjectCaptured(t.Object, player));
        if (PlayerByIndex(player) is { } np) RevealCaptured(np, t.Pos);   // SetOwner 004530e0 → 00451f90
        if (prev != player) ObjEventTownCaptured(prev, player);
    }

    public void ScriptRemoveHero(HeroState h, string reason) => RemoveHero(h, reason);

    /// <summary>
    /// SiegeTown with a database reference to an AdvMapTown record instead of a map town (005d4460: the name finds no
    /// map object, 00bf6c30 → 005d4c30 casts the resource to NDb::SAdvMapTown). The native builds CAttackVirtualHeroExCmd
    /// (vtable 00e0fb90, ctor 004485a0: world, hero, record, battle parameters); its execute 00433a30 has the map-object
    /// factory 0041d360 (through 0041f6f0, the one the map load uses, then the object's init 0041aa40) build a town
    /// object from the record — owner PlayerID, buildings, armySlots, GarrisonHero — and runs the common attack 00433440
    /// against that object, as for a town of the map; the object is in no map cell. Ours: the town and its garrison hero
    /// live in the pending battle only (<see cref="PendingBattle.VirtualTown"/>); the record is the caller's parse of
    /// the AdvMapTown (MapLoader.ReadTownRecord). The object's init (0041aa40 → IInitializableObject, the town's
    /// 00cd79d0, as at a map start) hands the town to its owner (player vf 0xcc) and builds the garrison hero
    /// (009aae90): he is put in the names table (world vf 0x140 → vf 0xc) and the heroes pool (world vf 0x74 → vf 0),
    /// joins his owner (player vf 0xb8 = 004ff8b0 → 004fea50: appended to the hero list while it has room, 0098de60,
    /// and the player's script sink +0x160 vf 8 is told — PLAYER_ADD_HERO) and takes the garrison slot. Defeated, he
    /// leaves like any hero (world vf 0xf4 = 009968b0 → his owner's vf 0x148 = 004fe5b0 → 004fe000: erased from the
    /// list, sink vf 0xc — PLAYER_REMOVE_HERO — only for a hero the list held). Ours tells both to the scripts
    /// (<see cref="VirtualHeroJoined"/>, <see cref="VirtualTownCaptured.GarrisonHero"/>) and keeps him out of the
    /// state's lists. The command drops its own reference to the town when the attack returns (00433a30).
    /// The owner's town list holds a counted reference (004feea0; released only by vf 0xd0 = 004fdea0), so the town
    /// outlives the battle as an unplaced town of a player: once the battle is resolved it joins
    /// <see cref="AdvState.UnplacedTowns"/> (<see cref="KeepVirtualTown"/>) at the record's own position.
    /// </summary>
    public void ScriptSiegeVirtualTown(HeroState attacker, MapObject record, string recordPath)
    {
        var owner = PlayerByIndex(record.Owner) != null ? record.Owner : -1;
        var type = record.TownType ?? "TOWN_HEAVEN";
        if (!PlayableRaces.Contains(type))
            type = owner >= 0 ? PlayerByIndex(owner)!.Race : PlayableRaces[S.Rng.Next(PlayableRaces.Length)];
        record.Index = -1;
        var recordPos = record.Pos;
        record.Pos = attacker.Pos;
        var t = InitTown(record, type, owner, record.Specialization, record.Buildings, record.Guards);
        t.Entrance = PackedEntrance(recordPos, record);
        HeroState? gh = null;
        if (record.GarrisonHero != null && owner >= 0)
        {
            gh = HeroFromInstance(record.GarrisonHero, owner, attacker.Pos);
            gh.Garrisoned = true;
            if (VirtualHeroIsListed(owner)) Emit(new VirtualHeroJoined(gh.DefId, owner));
        }
        var army = (gh?.Army ?? t.Garrison).Live().Select(s => new Stack(s.Creature, s.Count)).ToList();
        S.Battle = new PendingBattle
        {
            AttackerHero = attacker.Id, Where = attacker.Pos, DefenderArmy = army, Siege = true,
            VirtualTown = t, VirtualHero = gh, VirtualTownRecord = recordPath, VirtualTownPos = recordPos,
            VirtualHeroDef = gh != null && Heroes.TryGetValue(gh.DefId, out var ghDef) && !(Core.Heroes.TryGetValue(gh.DefId, out var dbDef) && ReferenceEquals(dbDef, ghDef)) ? ghDef : null,
        };
        Emit(new BattleRequested(attacker.Id, -1, -1, attacker.Pos, army.Select(s => new ArmySlot(s.Creature, s.Count)).ToList()));
    }

    /// <summary>
    /// Whether a record town's garrison hero is on his owner's hero list: 004fea50 appends him only while the list is
    /// below the hero limit (0098de60). He is in no list of ours, so the owner's heroes are the same before and after the battle.
    /// </summary>
    bool VirtualHeroIsListed(int owner) => PlayerByIndex(owner) is { } p && PlayerHeroList(owner).Count < MaxHeroesFor(p);

    /// <summary>The attacker took a virtual town: the event the script host answers with the record's CaptureTrigger (its +500 is the battle experience's town bonus, exe 00af34e4).</summary>
    void CaptureVirtualTown(HeroState h, TownState t, string record, HeroState? garrisonHero)
    {
        int prev = t.Owner;
        if (prev != h.Owner) JoinTownList(t);
        t.Owner = h.Owner;
        Emit(new VirtualTownCaptured(record, prev, h.Owner, h.Id,
            garrisonHero != null && VirtualHeroIsListed(garrisonHero.Owner) ? garrisonHero.DefId : ""));
    }

    public void ScriptReveal(int player, Tile center, int radius) => Reveal(ScriptPlayer(player, create: true), center, radius);

    /// <summary>OpenRegionFog (CModifyPlayerFogCmd): explores exactly the given cells.</summary>
    public void ScriptRevealTiles(int player, IEnumerable<Tile> tiles)
    {
        var p = ScriptPlayer(player, create: true);
        if (p == null) return;
        foreach (var g in tiles.GroupBy(t => t.Floor))
        {
            var f = Map.Floor(g.Key);
            if (f == null || g.Key >= p.Explored.Count) continue;
            var ex = p.Explored[g.Key];
            int n = 0;
            foreach (var t in g)
            {
                if (!f.InBounds(t.X, t.Y)) continue;
                int i = t.Y * f.Width + t.X;
                if (!ex[i]) { ex[i] = true; n++; }
            }
            if (n > 0) Emit(new TilesRevealed(p.Index, g.Key, n));
        }
    }

    public void ScriptJoinArmy(HeroState h, List<Stack> creatures) => JoinArmy(h, creatures);

    /// <summary>Starts a battle like StartCombat/SiegeTown: the pending battle is resolved by the client or QuickCombat.</summary>
    /// <paramref name="arena"/>: StartCombat's arena; kept on the battle when it names an AdvMapTownCombat (<see cref="PendingBattle.Arena"/>).
    public void ScriptStartBattle(HeroState attacker, int defenderHero, int defenderObject, Tile where, List<Stack> army, bool siege, string? arena = null)
    {
        StartBattle(attacker, defenderHero, defenderObject, where, army, siege);
        if (!string.IsNullOrEmpty(arena) && S.Battle != null) S.Battle.Arena = Core.ArenaTownCombatKey(arena);
    }

    /// <summary>
    /// Puts a hero definition on the map for a player (DeployReserveHero, 004fedf0): the reserve's hero object — one never
    /// deployed, or one that fled or surrendered while in the reserve (<see cref="RetreatHero"/>, kept with his level,
    /// skills and army) — else a new hero from the definition.
    /// </summary>
    public HeroState ScriptDeployHero(HeroDef def, int owner, Tile pos)
    {
        var h = S.OffMapHeroes.Find(x => x.DefId == def.Id);
        var back = h == null ? S.Heroes.Find(x => !x.Alive && x.Retreat != 0 && x.DefId == def.Id) : null;
        if (h != null) { S.OffMapHeroes.Remove(h); h.Pos = pos; h.Owner = owner; h.Alive = true; }
        else if (back != null) { h = back; h.Alive = true; h.Retreat = 0; h.Owner = owner; h.Pos = pos; h.InBoat = false; h.BoatId = -1; RejoinHeroList(h); }
        else { h = HeroFromDef(def, owner, pos); SetUpHeroBook(h); }
        if (back == null) S.Heroes.Add(h);
        S.HeroPool.Remove(def.Id);
        ObjEventHeroJoined(h);   // 004fedf0 → 004fea50: checker slot 2
        RevealAround(h);
        Emit(new HeroHired(h.Id, h.DefId, -1));
        return h;
    }

    /// <summary>Moves a hero along the cheapest path as far as allowed, triggering visits like a player move.</summary>
    public string? ScriptMoveHero(HeroState h, Tile to, bool ignoreMovePoints)
    {
        // The exe settles an encounter inside the move that starts it (the flee/join dialog and the combat are modal),
        // so no other move happens while one is open. Ours stays pending until the player or the AI answers it: a scripted
        // move then is refused like a player's (Apply), or a second encounter would overwrite the open choice and leave a
        // battle and a choice pending together, which no command can clear (A1C1M2's FollowHeroRealTime walked Laszlo's
        // ally into the same neutral stack every 5 segments; the computer turn never ended).
        if (S.Battle != null) return "a battle must be resolved first";
        if (S.Choice != null) return "a choice must be answered first";
        int saved = h.MovePoints;
        if (ignoreMovePoints) h.MovePoints = int.MaxValue / 2;
        // MoveHeroRealTime (005cf310) checks the hero's owner exists, not that it is the owner's turn: A1C1M1 walks
        // the computer's Caldwell_DSU off the map on the human's day 1 (he stayed, and the script's wait never ended).
        var err = DoMove(new MoveHeroCmd(h.Id, to) { Player = h.Owner }, scripted: true);
        if (ignoreMovePoints) h.MovePoints = saved;
        return err;
    }

    /// <summary>Instantly places a hero (SetObjectPosition for heroes).</summary>
    public void ScriptTeleportHero(HeroState h, Tile to)
    {
        var from = h.Pos;
        h.Pos = to;
        HolderStep(h);
        if (h.InTown != -1 && TownAt(to)?.Object != h.InTown) h.InTown = -1;
        RevealAround(h);
        Emit(new HeroMoved(h.Id, new[] { from, to }, h.MovePoints));
    }

    /// <summary>Adds experience exactly (no Enlightenment bonus) and applies any level-ups.</summary>
    public void ScriptAddExperienceRaw(HeroState h, long amount)
    {
        if (amount <= 0) return;
        AddExperienceField(h, amount);
        Emit(new ExperienceGained(h.Id, amount, h.Experience));
        LevelUp(h);
    }

    /// <summary>LevelUpHero: grant exactly the experience missing for the next level.</summary>
    public void ScriptLevelUp(HeroState h)
    {
        long next = Core.Experience.For(h.Level + 1);
        if (next > h.Experience) ScriptAddExperienceRaw(h, next - h.Experience);
    }

    public void ScriptGive(int player, int resource, int amount)
    {
        var p = ScriptPlayer(player, create: true);
        if (p == null) return;
        p.Purse[resource] = Math.Max(0, p.Purse[resource] + amount);
        var delta = new int[7];
        delta[resource] = amount;
        LogPurseChange(p, delta);   // the script's money commands go through player vf 0xdc
        Emit(new ResourcesChanged(p.Index, delta, p.Purse.R.ToArray()));
    }

    public void ScriptEndGame(int? winnerTeam, string reason)
    {
        if (S.Finished) return;
        S.Finished = true;
        S.WinnerTeam = winnerTeam;
        Emit(new GameEnded(winnerTeam, reason));
    }

    public void ScriptEliminate(int player)
    {
        var p = PlayerByIndex(player);
        if (p != null && p.Alive) Eliminate(p);
    }

    public void ScriptCheckVictory() => CheckVictory();

    public PlayerState? Player(int index) => PlayerByIndex(index);

    /// <summary>
    /// The player object a map script acts on. The exe's game start (00c9fa80) creates every player number 1..8; one
    /// that is not in the game is a 004ffb60 player in state 4 (race RACE_NO_TYPE, team -1) and the script player natives
    /// (GetPlayerResource 005c19a0, SetPlayerResource 005c1c30, SetPlayerStartResources 005c1fb0, Has/GiveBorderguardKey
    /// 005c22a0 / 005c2540, OpenCircleFog 005da1e0, OpenRegionFog 005d9df0, IsObjectVisible 005cc2a0) refuse only a
    /// missing player or state 0, so they act on it. Our engine leaves such players out of <see cref="AdvState.Players"/>;
    /// their purse, keys and fog live in <see cref="AdvState.AbsentPlayers"/>, made on the first change.
    /// </summary>
    public PlayerState? ScriptPlayer(int index, bool create = false)
    {
        if (PlayerByIndex(index) is { } p) return p;
        if (index < 0 || index > 7) return null;
        var a = S.AbsentPlayers.Find(x => x.Index == index);
        if (a == null && create)
        {
            // 004ffb60 → 004ff2a0(race 2 = RACE_NO_TYPE, team -1, empty name); the purse starts empty (009d09c0).
            a = new PlayerState { Index = index, Team = -1 };
            foreach (var f in Map.Floors) a.Explored.Add(f == null ? Array.Empty<bool>() : new bool[f.Width * f.Height]);
            S.AbsentPlayers.Add(a);
        }
        return a;
    }

    /// <summary>
    /// Builds the next level for free, ignoring the daily limit (the free path of 00cd4a40). UpgradeTownBuilding passes
    /// <paramref name="raiseLimit"/> false: the exe leaves the map limit (+0x28) as it is.
    /// </summary>
    public void ScriptUpgradeBuilding(TownState t, string building, bool raiseLimit = true)
    {
        int next = t.Level(building) + 1;
        TownSpellsOnBuild(t, building, next - 1);   // the free path of 00cd4a40 runs the same effects
        NoteTavernChange(t, building, next);
        t.Built[building] = next;
        if (HasTradeGuild(t) && building == "TB_SPECIAL_4") RollTradeGuild(t);
        if (building.StartsWith("TB_DWELLING_") && next == 1 && int.TryParse(building[^1..], out var tier))
            t.Available[tier - 1] += WeeklyGrowth(t, tier);
        if (raiseLimit && t.MaxLevel.GetValueOrDefault(building) < next) t.MaxLevel[building] = next;
        Emit(new BuildingBuilt(t.Object, building, next));
        ObjEventBuilding(t.Owner, built: true);
        StockArtifactMerchants();   // 00cd4a40 at 00cd4db7, as in DoBuild
        BuildingEffectsOnHeroes(t, building);
    }

    public void ScriptSetBuildingLevel(TownState t, string building, int level)
    {
        int before = t.Level(building);
        NoteTavernChange(t, building, level);
        if (level <= 0) t.Built.Remove(building); else t.Built[building] = level;
        Emit(new BuildingBuilt(t.Object, building, level));
        if (level != before) ObjEventBuilding(t.Owner, built: level > before);
    }

    /// <summary>
    /// TransformTown (0x005c9ee0): the town object is removed (CRemoveObjectCmd) and a new town of the given type created
    /// in its place (CCreateTownCmd, Execute 0x0042e8a0 → CAdvMapTown ctor 0x00cd7340 → init FUN_00cd5be0) from the
    /// record the old town fills with vf 0xf4 (FUN_00cd3ce0): name, owner, capture / hero-deploy triggers, ship tile,
    /// specialization, editable name/biography, script, CanCaptureOnlyNotVisit, AllowQuickCombat and
    /// GarrisonBlockedForAI. The record's buildings, army slots and spells stay empty (FUN_004369e0), so the new town
    /// starts like a map town with no buildings list: town hall 1, every building allowed to the type's maximum,
    /// empty garrison and creature pools, newly rolled guild, runes, warcries and trade guild.
    /// </summary>
    public void ScriptTransformTown(TownState t, string type)
    {
        var o = Map.Objects[t.Object];
        var n = InitTown(o, type, t.Owner, t.Specialization, Array.Empty<TownBuildingInit>(), Array.Empty<ArmySlot>());
        n.Name = t.Name;
        n.AiGarrisonBlocked = t.AiGarrisonBlocked;
        int i = S.Towns.IndexOf(t);
        if (i >= 0) S.Towns[i] = n; else S.Towns.Add(n);
    }

    /// <summary>RazeTown: the town disappears from play (its razed static replaces it visually).</summary>
    public void ScriptRazeTown(TownState t)
    {
        S.Towns.Remove(t);
        foreach (var h in S.Heroes.Where(h => h.InTown == t.Object)) { h.InTown = -1; h.Garrisoned = false; }
        RemoveObject(t.Object);
    }

    /// <summary>
    /// ControlHeroCustomAbility (CControlHeroCustomAbilityCmd, Execute 0x0042a5b0 → hero vf 0x380 = FUN_00b56970): ability
    /// 1..4 is the book spell SPELL_ABILITY_CUSTOM1..4 (0x15c..0x15f). Mode 1 adds it to the known list and the book and
    /// takes it off the disabled list; 0 adds it the same way and puts it on the disabled list; -1 removes it from all.
    /// GAP: the hero's further int list +0x310 that the same calls fill is not identified.
    /// </summary>
    public void ScriptControlCustomAbility(HeroState h, int ability, int mode)
    {
        var spell = "SPELL_ABILITY_CUSTOM" + ability;
        if (mode == -1)
        {
            h.Spells.Remove(spell);
            h.SpellSources.Remove(spell);
            h.DisabledSpells.Remove(spell);
            return;
        }
        if (!h.Spells.Contains(spell)) h.Spells.Add(spell);
        if (mode == 0) { if (!h.DisabledSpells.Contains(spell)) h.DisabledSpells.Add(spell); }
        else h.DisabledSpells.Remove(spell);
    }

    public int ScriptHeroMorale(HeroState h) => HeroMorale(h);
    public int ScriptHeroLuck(HeroState h) => HeroLuck(h);
    public int ScriptMaxMana(HeroState h) => MaxMana(h);

    /// <summary>Applies a learned perk's immediate effects (as on level-up).</summary>
    public void ScriptLearnPerk(HeroState h, string perk)
    {
        if (h.Perks.Contains(perk)) return;
        h.Perks.Add(perk);
        ApplyPerkOnLearn(h, perk);
        Emit(new SkillLearned(h.Id, perk, Mastery.Basic));
    }

    /// <summary>GiveHeroSkill for a skill: one level through hero vf 0x1c8 (<see cref="LearnSkillLevel"/>).</summary>
    public void ScriptGiveSkill(HeroState h, string skill) => LearnSkillLevel(h, skill);

    public void ScriptSetSkill(HeroState h, string skill, Mastery m)
    {
        if (m > Mastery.None) SetSkillInPlace(h, new SkillEntry(skill, m));
        else h.Skills.RemoveAll(s => s.SkillId == skill);
        Emit(new SkillLearned(h.Id, skill, m));
    }

    // ---- dynamic objects (scripts move, remove and create map objects) ----------------------

    /// <summary>Recomputes the static blocking of the given tiles from the objects still standing on them.</summary>
    void RefreshBlocking(IEnumerable<Tile> tiles)
    {
        foreach (var t in tiles.Distinct())
        {
            var f = Map.Floor(t.Floor);
            if (f == null || !f.InBounds(t.X, t.Y)) continue;
            bool blocked = f.TerrainBlocked(t.X, t.Y), held = false;
            foreach (var o in Map.Objects)
            {
                if (S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
                if (o.Pos.Floor != t.Floor || !o.BlockedTiles.Contains(t)) continue;
                if (!o.ActiveTiles.Contains(t)) blocked = true;
                if (o.Kind != ObjectKind.Hero && o.MultiTile) held = true;
            }
            f.Blocked[t.Y * f.Width + t.X] = blocked;
            if (t.Y * f.Width + t.X < f.ObjectBlocked.Length) f.ObjectBlocked[t.Y * f.Width + t.X] = held;
        }
    }

    /// <summary>RemoveObject from a script: the object disappears and stops blocking its tiles.</summary>
    public void ScriptRemoveObjectAndUnblock(int index)
    {
        var o = Map.Objects[index];
        var tiles = o.BlockedTiles.ToList();
        RemoveObject(index);
        RefreshBlocking(tiles);
        _activeIndex = null;
        _actionIndex = null;
    }

    /// <summary>SetObjectPosition for non-hero objects: relocates footprint, blocking and entrance index.</summary>
    public void ScriptMoveObject(int index, Tile to)
    {
        var o = Map.Objects[index];
        var oldTiles = o.BlockedTiles.Concat(o.ActiveTiles).ToList();
        var from = o.Pos;
        o.Pos = to;
        RefreshBlocking(oldTiles.Concat(o.BlockedTiles));
        _activeIndex = null;
        _actionIndex = null;
        if (S.Towns.Find(t => t.Object == index) is { } town) town.Pos = to;
        Emit(new HeroMoved(-1 - index, new[] { from, to }, 0));
    }

    /// <summary>Re-applies a saved script placement to the static map (loading a save; no events).</summary>
    public void RestorePlacement(int index, Tile pos, float rot)
    {
        var o = Map.Objects[index];
        var oldTiles = o.BlockedTiles.Concat(o.ActiveTiles).ToList();
        o.Pos = pos;
        o.Rot = rot;
        RefreshBlocking(oldTiles.Concat(o.BlockedTiles));
        _activeIndex = null;
        _actionIndex = null;
    }

    /// <summary>Re-applies blocking for objects removed in the saved state (loading a save).</summary>
    public void RestoreRemovedBlocking()
    {
        var tiles = S.Objects.Where(kv => kv.Value.Removed && kv.Key < Map.Objects.Count)
            .SelectMany(kv => Map.Objects[kv.Key].BlockedTiles).ToList();
        RefreshBlocking(tiles);
        _activeIndex = null;
        _actionIndex = null;
    }

    /// <summary>The map objects were changed from outside (a network client copying the host's map): rebuild the lookups.</summary>
    public void MapObjectsChanged()
    {
        _activeIndex = null;
        _actionIndex = null;
    }

    /// <summary>SetObjectRotation: changes the footprint orientation (quarter turns).</summary>
    /// <summary>
    /// COverrideObjectTooltipNameAndDescriptionCmd execute (0042a710): the object's tooltip name / description text paths
    /// (object vf 0x138 / 0x13c = 00454700 / 00454730 copy them into +0x94 / +0xa0); an empty path restores the default.
    /// </summary>
    public void ScriptOverrideTooltip(int index, string name, string description)
    {
        var os = S.Obj(index);
        os.TooltipName = name;
        os.TooltipDesc = description;
    }

    public void ScriptRotateObject(int index, float rot)
    {
        var o = Map.Objects[index];
        var oldTiles = o.BlockedTiles.Concat(o.ActiveTiles).ToList();
        o.Rot = rot;
        RefreshBlocking(oldTiles.Concat(o.BlockedTiles));
        _activeIndex = null;
        _actionIndex = null;
    }

    /// <summary>Adds a script-created object (CreateMonster, CreateArtifact…) and rolls its state.</summary>
    public MapObject ScriptAddObject(MapObject o, bool setup = true)
    {
        RestoreSpawnedMonsters();
        o.Index = Map.Objects.Count;
        Map.Objects.Add(o);
        o.ScriptCreated = true;
        if (setup) SetupObject(o);
        RefreshBlocking(o.BlockedTiles);
        _activeIndex = null;
        _actionIndex = null;
        RestoreSpawnedMonsters();
        return o;
    }

    /// <summary>SetObjectOwner on a hero: transfers the hero to another player (-1 = neutral not allowed).</summary>
    public void ScriptSetHeroOwner(HeroState h, int player)
    {
        bool joins = h.Owner != player;
        h.Owner = player;
        if (joins) RejoinHeroList(h);
        // CSetObjectOwnerCmd execute (vtable 00e0d8bc slot 7 = 00426fe0): for a hero the new owner's player vf 0xb8
        // (004ff8b0 → 004fea50) runs whenever the new owner is a player: checker slot 2 checks its kinds 6 / 14 / 16.
        if (player >= 0) ObjEventHeroJoined(h);
        RevealAround(h);
        Emit(new HeroHired(h.Id, h.DefId, -1));
    }
}
