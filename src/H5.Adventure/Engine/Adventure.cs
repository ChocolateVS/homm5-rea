using H5.Adventure.Data;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

/// <summary>Per-player options when starting a game.</summary>
public sealed class PlayerSetup
{
    public int MapPlayer;
    public bool Human = true;
    /// <summary>Race override for players whose map race is random (TOWN_RANDOM_TYPE / TOWN_NO_TYPE).</summary>
    public string? Race;
    /// <summary>Custom-game starting hero (HeroDef id) for a player whose hero is created in its main town; null = random.</summary>
    public string? StartHero;
    /// <summary>Custom-game starting bonus: 0 random, 1 artifact, 2 gold, 3 resource (applied by <c>Adventure.ApplyStartBonus</c>, 004fd860); null = none.</summary>
    public int? Bonus;
}

public sealed class GameSetup
{
    public List<PlayerSetup> Players = new();
    /// <summary>0 = Easy, 1 = Normal, 2 = Hard, 3 = Heroic (DefaultStats index).</summary>
    public int Difficulty = 1;
    public bool Campaign;
    /// <summary>
    /// A network game: byte 0 of the world's game-mode record (CWorld +0x88, world vf 0x14 = 0098c470; filled by
    /// 00c9e390 and set through world vf 0x18 = 0098f740). Hot-seat (+0x89) does not set it.
    /// </summary>
    public bool Networked;
    /// <summary>The multiplayer Ghost Mode option (taken as world vf 0xd4, asked by the map loader 0041d360 for a soulstone).</summary>
    public bool GhostMode;
    public ulong Seed = 1;
    /// <summary>
    /// Campaign start info +0x18 (0045f080: the previous mission's extra heroes, HeroesPool Count beyond its entries),
    /// in the iteration order of the exe's hash map (<see cref="CampaignHeroRecord.InMapOrder"/>); placed on the map's
    /// class-NONE heroes (EntryPoint) by 0041cc60.
    /// </summary>
    public List<CampaignHeroRecord> CampaignExtras = new();

    /// <summary>
    /// The start info for Restart Mission (0059fbc0 copies the game info — the setup model with every slot's state,
    /// colour, race, hero and bonus, the difficulty and flags — and 007df530 takes a new seed).
    /// </summary>
    public GameSetup Restart(ulong seed) => new()
    {
        Difficulty = Difficulty, Campaign = Campaign, Networked = Networked, GhostMode = GhostMode, Seed = seed, CampaignExtras = CampaignExtras.ToList(),
        Players = Players.Select(p => new PlayerSetup { MapPlayer = p.MapPlayer, Human = p.Human, Race = p.Race, StartHero = p.StartHero, Bonus = p.Bonus }).ToList(),
    };

    /// <summary>Every active map player, humans for those that allow it.</summary>
    public static GameSetup AllPlayers(AdvMap map, int humans = 1, ulong seed = 1)
    {
        var s = new GameSetup { Seed = seed };
        foreach (var p in map.Players.Where(p => p.Active))
            s.Players.Add(new PlayerSetup { MapPlayer = p.Index, Human = p.CanBeHuman && humans-- > 0 });
        return s;
    }

    /// <summary>
    /// One human on <paramref name="humanMapPlayer"/> (default: the first human-capable active player, else the first
    /// active one) and every other active map player a computer: the campaign / dev start (AdventureSession.Start).
    /// A map without an active player cannot be started: the exe never offers one — its custom-game list is built from
    /// the map-tag.xdb files under Maps/Multiplayer, Maps/SingleMissions and Maps/RMG (00705de0 → 00705800 →
    /// 007c2ce0 "map-tag"), and missions are reached only through campaigns. The placeholder Maps/Scenario/A2C3M5 of
    /// both the 3.1 and the MMH55 data is such a map (no ActivePlayer, no map-tag.xdb, no campaign lists it).
    /// </summary>
    public static GameSetup SinglePlayer(AdvMap map, ulong seed, int humanMapPlayer = -1, int difficulty = 1, bool campaign = false)
    {
        var active = map.Players.Where(p => p.Active).ToList();
        if (active.Count == 0) throw new MapNotPlayableException(map.Id, "it has no active player");
        if (humanMapPlayer >= 0 && active.All(p => p.Index != humanMapPlayer))
            throw new MapNotPlayableException(map.Id, $"player {humanMapPlayer + 1} is not an active player");
        int human = humanMapPlayer >= 0 ? humanMapPlayer : (active.FirstOrDefault(p => p.CanBeHuman) ?? active[0]).Index;
        var s = new GameSetup { Seed = seed, Difficulty = difficulty, Campaign = campaign };
        foreach (var p in active) s.Players.Add(new PlayerSetup { MapPlayer = p.Index, Human = p.Index == human });
        return s;
    }
}

/// <summary>A map that cannot be started as a game (see <see cref="GameSetup.SinglePlayer"/>).</summary>
public sealed class MapNotPlayableException(string mapId, string reason)
    : InvalidOperationException($"map {mapId} cannot be played: {reason}")
{
    public string MapId { get; } = mapId;
}

/// <summary>
/// The adventure-map rules engine. Deterministic: given the same map, state and command
/// sequence it produces identical events and state hashes (for lockstep networking).
/// </summary>
public sealed partial class Adventure
{
    public AdventureDb Db { get; }
    public GameDatabase Core => Db.Core;
    public AdvMap Map { get; }
    /// <summary>The shared heroes of this game: the database's and the map's own (<see cref="AdvMap.OwnHeroes"/>), plus
    /// what the game itself defines later (SiegeTown's record heroes). Every hero lookup of the game goes through it.</summary>
    public HeroTable Heroes { get; private set; }
    public AdvState S { get; }
    List<AdvEvent> _ev = new();

    public Adventure(AdventureDb db, AdvMap map, AdvState state)
    {
        Db = db;
        Map = map;
        Heroes = new HeroTable(db?.Core, map?.OwnHeroes);
        S = state;
        // A battle against a SiegeTown record's hero that only the game that started it had defined.
        if (S.Battle?.VirtualHeroDef is { } recordHero) Heroes.Add(recordHero);
        // A save from before the objectives system: the map's objectives, as a new game has them.
        if (S.Objectives == null && S.Players.Count > 0) { InitObjectives(); ObjectivesMigrated = true; UpgradeLegacyDaysWithoutTown(); }
        KeepPlacedShareds();
        if (state.RandomObjects.Count > 0) ApplyRandomObjects();
        RestoreSpawnedMonsters();
        UpgradeLegacyTavernArmies();
        EnsureStackIds();   // a save from before Stack.Id: every army stack is numbered here
    }

    void Emit(AdvEvent e)
    {
        _ev.Add(e);
        // Every purse change emits ResourcesChanged; the exe's purse setters notify the objectives checker (see PurseChanged).
        if (e is ResourcesChanged rc && PlayerByIndex(rc.Player) is { } p) PurseChanged(p);
    }

    /// <summary>
    /// An engine over another state of the same map (the AI's simulations): no scripts, observers or hooks; the static
    /// object index of the map is shared instead of being rebuilt.
    /// </summary>
    public Adventure Simulation(AdvState state)
    {
        var a = new Adventure(Db, Map, state) { _simulation = true };
        a.Heroes = Heroes;
        a._activeIndex = _activeIndex;
        // The indexes and grids come from the map, not the state: the copy shares them (each is rebuilt on its own when
        // the scripts drop it).
        a._activeGrid = _activeGrid;
        a._actionIndex = _actionIndex;
        a._actionGrid = _actionGrid;
        a._objectNames = _objectNames;
        return a;
    }

    public PlayerState Current => S.Players[S.CurrentPlayer];

    public AdvResult Apply(AdvCommand cmd)
    {
        BeforeApply?.Invoke(cmd);
        if (S.Finished) return AdvResult.Reject("game is over");
        _ev = new List<AdvEvent>();
        // The answer to a level-up box is the hero owner's at any time: the exe opens the box on the owner's machine as
        // the level is gained, whoever is on turn (the adventure screen's update 00597d70 opens 006aa110 for each of the
        // local player's heroes with a level pending), e.g. a hero that won its defence in another player's turn.
        bool ownersLevelUp = cmd is ChooseLevelUpCmd lu && S.Hero(lu.HeroId) is { } luHero && luHero.Owner == cmd.Player;
        if (cmd.Player != Current.Index && !ownersLevelUp) return AdvResult.Reject("not your turn");
        HeroQuestEventsBegin();
        string? err;
        // The book page (CSetHeroPageCmd) is posted by the combat book during the battle and changes nothing in play.
        if (cmd is SetHeroPageCmd page) err = DoSetHeroPage(page);
        else if (S.Battle != null && cmd is not ResolveBattleCmd) err = "a battle must be resolved first";
        // A script's StartCombat (005d3b90) posts its combat command while a visit's box may still be open (A2C1M2: a
        // sanctuary's box at the arrival, then the region trigger's StartCombat 2.5 s later); the box is only a dialog
        // entry and does not hold the command, so the combat is fought first and the box answered after it.
        else if (S.Choice != null && !(ownersLevelUp && cmd.Player != Current.Index) && cmd is not AnswerChoiceCmd && !(cmd is ResolveBattleCmd && S.Battle != null)) err = "a choice must be answered first";
        else err = cmd switch
        {
            MoveHeroCmd c => DoMove(c),
            SetWalkPathCmd c => DoSetWalkPath(c),
            EndTurnCmd => DoEndTurn(),
            BuildCmd c => DoBuild(c),
            RecruitCmd c => DoRecruit(c),
            HireAllCmd c => DoHireAll(c),
            HireHeroCmd c => DoHire(c),
            ChooseLevelUpCmd c => DoChooseLevelUp(c),
            AnswerChoiceCmd c => DoAnswer(c),
            ResolveBattleCmd c => DoResolveBattle(c),
            DismissHeroCmd c => DoDismiss(c),
            BuyWarMachineCmd c => DoBuyWarMachine(c),
            TransferStackCmd c => DoTransfer(c),
            SwapStacksCmd c => DoSwap(c),
            GarrisonHeroCmd c => DoGarrison(c),
            MoveArtifactCmd c => DoMoveArtifact(c),
            SwapMoveArtifactCmd c => DoSwapMoveArtifact(c),
            SwapWarMachinesCmd c => DoSwapWarMachines(c),
            CastAdventureSpellCmd c => DoCastAdventureSpell(c),
            SummonCreaturesCmd c => DoSummonCreatures(c),
            BuildShipCmd c => DoBuildShip(c),
            ExchangeResourcesCmd c => DoExchange(c),
            SendResourcesCmd c => DoSendResources(c),
            SellArtifactCmd c => DoSellArtifact(c),
            UpgradeCreatureCmd c => DoUpgradeCreature(c),
            BuyFactoryWarMachineCmd c => DoBuyFactoryWarMachine(c),
            BuyCartographerMapCmd c => DoBuyCartographerMap(c),
            UseTreeOfKnowledgeCmd c => DoUseTreeOfKnowledge(c),
            BuyMerchantArtifactCmd c => DoBuyMerchantArtifact(c),
            TrainCreatureCmd c => DoTrainCreature(c),
            TransformCreatureCmd c => DoTransformCreature(c),
            SacrificeForExperienceCmd c => DoSacrifice(c.TownObject, c.HeroId, c.Slot, growth: false),
            SacrificeForGrowthCmd c => DoSacrifice(c.TownObject, c.HeroId, c.Slot, growth: true),
            SellCreatureCmd c => DoSellCreature(c),
            UpgradeTalismanCmd c => DoUpgradeTalisman(c),
            SetFavoriteEnemiesCmd c => DoSetFavoriteEnemies(c),
            SacrificeCreatureOnAltarCmd c => DoSacrificeCreatureOnAltar(c),
            SacrificeArtifactOnAltarCmd c => DoSacrificeArtifactOnAltar(c),
            BuySpellShopSpellCmd c => DoBuySpellShopSpell(c),
            CreateMicroArtifactCmd c => DoCreateMicroArtifact(c),
            EquipMicroArtifactCmd c => DoEquipMicroArtifact(c),
            UnequipMicroArtifactCmd c => DoUnequipMicroArtifact(c),
            MoveMicroArtifactBetweenCreaturesCmd c => DoMoveMicroArtifactBetweenCreatures(c),
            MoveMicroArtifactInBagCmd c => DoMoveMicroArtifactInBag(c),
            DismantleMicroArtifactCmd c => DoDismantleMicroArtifact(c),
            ChangeMoonWeekCmd c => DoChangeMoonWeek(c),
            HireHeroInTavernCmd c => DoHireHeroInTavern(c),
            PayThievesGuildCmd c => DoPayThievesGuild(c),
            BuyRumourCmd c => DoBuyRumour(c),
            UnlearnHeroSkillCmd c => DoUnlearnHeroSkill(c),
            UnlearnHeroSkillsCmd c => DoUnlearnHeroSkills(c),
            RelearnHeroSkillCmd c => DoRelearnHeroSkill(c),
            DigCmd c => DoDig(c),
            CompleteSeerQuestCmd c => DoCompleteSeerQuest(c),
            AcceptSeerQuestCmd c => DoAcceptSeerQuest(c),
            AnswerSphinxCmd c => DoAnswerSphinx(c),
            BuyToCaravanCmd c => DoBuyToCaravan(c),
            MoveToCaravanCmd c => DoMoveToCaravan(c),
            BuyAllToCaravanCmd c => DoBuyAllToCaravan(c),
            BuyMultipleToCaravanCmd c => DoBuyMultipleToCaravan(c),
            DismissCaravanCmd c => DoDismissCaravan(c),
            DismissCreatureCmd c => DoDismissCreature(c),
            SetHeroCreatureCmd c => DoSetHeroCreature(c),
            HireCreaturesFreeCmd c => DoHireCreaturesFree(c),
            TakeChestCmd c => DoTakeChest(c),
            GiveSkillCmd c => DoGiveSkill(c),
            SetHeroLuckMoraleCmd c => DoSetHeroLuckMorale(c),
            ClearPlayerMoneyCmd c => DoClearPlayerMoney(c),
            AddPlayerMoneyCmd c => DoAddPlayerMoney(c),
            AddHeroSpellCmd c => DoAddHeroSpell(c),
            _ => "unknown command",
        };
        if (err == null) { SyncArtifactInstances(); EnsureStackIds(); }
        HeroQuestEventsEnd();
        var result = err != null ? AdvResult.Reject(err) : new AdvResult { Ok = true, Events = _ev };
        Observer?.Invoke(cmd, result);
        return result;
    }

    /// <summary>Optional hook: called as every command arrives, before anything is checked (the replay recorder).</summary>
    public Action<AdvCommand>? BeforeApply { get; set; }

    /// <summary>Optional hook for logging/tools: called after every command with its result.</summary>
    public Action<AdvCommand, AdvResult>? Observer { get; set; }

    // ------------------------------------------------------------------ helpers

    MapObject O(int index) => index >= 0 ? Map.Objects[index] : UnplacedObject(index);

    PlayerState? PlayerByIndex(int idx)
    {
        // S.Players.Find(p => p.Index == idx) without the closure (the path floods ask it per tile and hero).
        var ps = S.Players;
        for (int i = 0; i < ps.Count; i++) if (ps[i].Index == idx) return ps[i];
        return null;
    }

    bool Allied(int a, int b) => a >= 0 && b >= 0 && PlayerByIndex(a) is { } pa && PlayerByIndex(b) is { } pb && pa.Team == pb.Team;

    void Give(PlayerState p, Resources r, int mul = 1)
    {
        p.Purse.Add(r, mul);
        var d = new Purse(r);
        if (mul != 1) for (int i = 0; i < 7; i++) d[i] *= mul;
        LogPurseChange(p, d.R);
        Emit(new ResourcesChanged(p.Index, d.R, (int[])p.Purse.R.Clone()));
    }

    void GiveOne(PlayerState p, int kind, int amount)
    {
        var d = new int[7];
        d[kind] = amount;
        p.Purse[kind] += amount;
        LogPurseChange(p, d);
        Emit(new ResourcesChanged(p.Index, d, (int[])p.Purse.R.Clone()));
    }

    static Resources Res(int kind, int amount)
    {
        var a = new int[7];
        a[kind] = amount;
        return new Resources(a[0], a[1], a[2], a[3], a[4], a[5], a[6]);
    }

    /// <summary>Nival rounding used throughout the original: ceil(x) − 1 (fan manual p.300, p.321).</summary>
    public static int NivalFloor(double x) => (int)Math.Ceiling(x) - 1;
}
