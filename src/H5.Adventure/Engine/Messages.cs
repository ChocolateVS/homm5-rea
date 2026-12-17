using System.Text.Json;
using System.Text.Json.Serialization;
using H5.Adventure.Map;
using H5.Core.Data;

namespace H5.Adventure.Engine;

// Commands are player intents; events describe what happened so clients can animate
// and update their views. Both use "$t" discriminators like H5.Combat and H5.Net.

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(MoveHeroCmd), "move")]
[JsonDerivedType(typeof(EndTurnCmd), "end_turn")]
[JsonDerivedType(typeof(BuildCmd), "build")]
[JsonDerivedType(typeof(RecruitCmd), "recruit")]
[JsonDerivedType(typeof(HireAllCmd), "hire_all")]
[JsonDerivedType(typeof(HireHeroCmd), "hire")]
[JsonDerivedType(typeof(ChooseLevelUpCmd), "level_up")]
[JsonDerivedType(typeof(AnswerChoiceCmd), "answer")]
[JsonDerivedType(typeof(ResolveBattleCmd), "resolve_battle")]
[JsonDerivedType(typeof(DismissHeroCmd), "dismiss")]
[JsonDerivedType(typeof(BuyWarMachineCmd), "buy_war_machine")]
[JsonDerivedType(typeof(TransferStackCmd), "transfer")]
[JsonDerivedType(typeof(SwapStacksCmd), "swap")]
[JsonDerivedType(typeof(GarrisonHeroCmd), "garrison")]
[JsonDerivedType(typeof(SurrenderCmd), "surrender")]
[JsonDerivedType(typeof(MoveArtifactCmd), "move_artifact")]
[JsonDerivedType(typeof(SwapMoveArtifactCmd), "swap_move_artifact")]
[JsonDerivedType(typeof(SwapWarMachinesCmd), "swap_war_machines")]
[JsonDerivedType(typeof(CastAdventureSpellCmd), "cast_adventure_spell")]
[JsonDerivedType(typeof(SummonCreaturesCmd), "summon_creatures")]
[JsonDerivedType(typeof(BuildShipCmd), "build_ship")]
[JsonDerivedType(typeof(ExchangeResourcesCmd), "exchange")]
[JsonDerivedType(typeof(SendResourcesCmd), "send_resources")]
[JsonDerivedType(typeof(SellArtifactCmd), "sell_artifact")]
[JsonDerivedType(typeof(UpgradeCreatureCmd), "upgrade_creature")]
[JsonDerivedType(typeof(BuyFactoryWarMachineCmd), "buy_factory_war_machine")]
[JsonDerivedType(typeof(BuyCartographerMapCmd), "buy_cartographer_map")]
[JsonDerivedType(typeof(UseTreeOfKnowledgeCmd), "use_tree_of_knowledge")]
[JsonDerivedType(typeof(BuyMerchantArtifactCmd), "buy_merchant_artifact")]
[JsonDerivedType(typeof(TrainCreatureCmd), "train_creature")]
[JsonDerivedType(typeof(SetFavoriteEnemiesCmd), "set_favorite_enemies")]
[JsonDerivedType(typeof(SacrificeCreatureOnAltarCmd), "altar_creature")]
[JsonDerivedType(typeof(SacrificeArtifactOnAltarCmd), "altar_artifact")]
[JsonDerivedType(typeof(BuySpellShopSpellCmd), "buy_spell_shop_spell")]
[JsonDerivedType(typeof(CreateMicroArtifactCmd), "create_micro_artifact")]
[JsonDerivedType(typeof(EquipMicroArtifactCmd), "equip_micro_artifact")]
[JsonDerivedType(typeof(UnequipMicroArtifactCmd), "unequip_micro_artifact")]
[JsonDerivedType(typeof(MoveMicroArtifactBetweenCreaturesCmd), "move_micro_artifact_creatures")]
[JsonDerivedType(typeof(MoveMicroArtifactInBagCmd), "move_micro_artifact_bag")]
[JsonDerivedType(typeof(DismantleMicroArtifactCmd), "dismantle_micro_artifact")]
[JsonDerivedType(typeof(ChangeMoonWeekCmd), "change_moon_week")]
[JsonDerivedType(typeof(HireHeroInTavernCmd), "hire_hero_in_tavern")]
[JsonDerivedType(typeof(PayThievesGuildCmd), "pay_thieves_guild")]
[JsonDerivedType(typeof(SetWalkPathCmd), "set_walk_path")]
[JsonDerivedType(typeof(BuyRumourCmd), "buy_rumour")]
[JsonDerivedType(typeof(UnlearnHeroSkillCmd), "unlearn_hero_skill")]
[JsonDerivedType(typeof(UnlearnHeroSkillsCmd), "unlearn_hero_skills")]
[JsonDerivedType(typeof(RelearnHeroSkillCmd), "relearn_hero_skill")]
[JsonDerivedType(typeof(TransformCreatureCmd), "transform_creature")]
[JsonDerivedType(typeof(SacrificeForExperienceCmd), "sacrifice_for_experience")]
[JsonDerivedType(typeof(SacrificeForGrowthCmd), "sacrifice_for_growth")]
[JsonDerivedType(typeof(SellCreatureCmd), "sell_creature")]
[JsonDerivedType(typeof(UpgradeTalismanCmd), "upgrade_talisman")]
[JsonDerivedType(typeof(DigCmd), "dig")]
[JsonDerivedType(typeof(CompleteSeerQuestCmd), "complete_seer_quest")]
[JsonDerivedType(typeof(AcceptSeerQuestCmd), "accept_seer_quest")]
[JsonDerivedType(typeof(AnswerSphinxCmd), "answer_sphinx")]
[JsonDerivedType(typeof(BuyToCaravanCmd), "buy_to_caravan")]
[JsonDerivedType(typeof(MoveToCaravanCmd), "move_to_caravan")]
[JsonDerivedType(typeof(BuyAllToCaravanCmd), "buy_all_to_caravan")]
[JsonDerivedType(typeof(BuyMultipleToCaravanCmd), "buy_multiple_to_caravan")]
[JsonDerivedType(typeof(DismissCaravanCmd), "dismiss_caravan")]
[JsonDerivedType(typeof(DismissCreatureCmd), "dismiss_creature")]
[JsonDerivedType(typeof(SetHeroCreatureCmd), "set_hero_creature")]
[JsonDerivedType(typeof(HireCreaturesFreeCmd), "hire_creatures_free")]
[JsonDerivedType(typeof(TakeChestCmd), "take_chest")]
[JsonDerivedType(typeof(GiveSkillCmd), "give_skill")]
[JsonDerivedType(typeof(SetHeroLuckMoraleCmd), "set_hero_luck_morale")]
[JsonDerivedType(typeof(ClearPlayerMoneyCmd), "clear_player_money")]
[JsonDerivedType(typeof(AddPlayerMoneyCmd), "add_player_money")]
[JsonDerivedType(typeof(AddHeroSpellCmd), "add_hero_spell")]
[JsonDerivedType(typeof(SetHeroPageCmd), "set_hero_page")]
public abstract record AdvCommand
{
    /// <summary>Issuing player; the session layer fills it from the connection.</summary>
    public int Player { get; init; }
}

/// <summary>Move a hero towards a tile along the cheapest path, as far as movement points allow.</summary>
public sealed record MoveHeroCmd(int HeroId, Tile To) : AdvCommand
{
    /// <summary>
    /// The route to walk (start … <see cref="To"/>, one cell per step), as the AI's move command carries its search route
    /// (0086b6d0 / 00868f70); null: the engine's own path. The walk ends where the exe's does: at a guard (the fight),
    /// at the first cell of another boat state (boarding / landing), on the target.
    /// </summary>
    public IReadOnlyList<Tile>? Route { get; init; }
}
/// <summary>
/// CSetWalkPathCmd (vtable 00e0d730, execute 004308f0, made by the adventure screen's click handlers 00600060 / 006007f0 /
/// 00600e70 and the AI 00868f70 / 0086b6d0): the route to <see cref="To"/> is searched (00ceb710; to an object's entrance
/// 00cebd50) and handed to the hero (IAdvMapMovable vf 0x18 = 008dd910), which keeps it (<see cref="State.HeroState.WalkPath"/>).
/// No route clears it.
/// </summary>
public sealed record SetWalkPathCmd(int HeroId, Tile To) : AdvCommand;
public sealed record EndTurnCmd : AdvCommand;
public sealed record BuildCmd(int TownObject, string Building) : AdvCommand;
/// <summary>
/// Recruit from a town dwelling tier (1..7); Upgraded picks the upgraded creature. <paramref name="Hero"/> ≥ 0 (the AI
/// purchase, exe 00cdd630 → 00cdd180: the stacks go to the buyer hero's army) hires into that hero, who must stand in
/// the town; −1 hires as the town screen does.
/// </summary>
public sealed record RecruitCmd(int TownObject, int Tier, int Count, int Variant = 0, int Hero = -1) : AdvCommand;
/// <summary>
/// CHireAllCreaturesCmd: hire every town dwelling's creatures (<see cref="Adventure.HireAllPlan"/>), or at a map dwelling
/// every row into the visiting hero (<see cref="Adventure.DwellingHireAllPlan"/>); Variants = the hire
/// screen's selected column per tier (index tier − 1, −1 = every variant), or null.
/// </summary>
public sealed record HireAllCmd(int TownObject, int[]? Variants = null) : AdvCommand;
public sealed record HireHeroCmd(int TownObject, int TavernSlot) : AdvCommand;
/// <summary>Pick one option of the pending level-up: index into Skills then Perks.</summary>
public sealed record ChooseLevelUpCmd(int HeroId, int Option) : AdvCommand;
public sealed record AnswerChoiceCmd(bool Accept, int Option = 0) : AdvCommand;
/// <summary>Reports the outcome of the pending battle (run by H5.Combat). Survivors are full armies after combat.</summary>
public sealed record ResolveBattleCmd(int WinnerSide, List<ArmySlot> AttackerSurvivors, List<ArmySlot> DefenderSurvivors, bool AttackerFled = false) : AdvCommand
{
    /// <summary>How the battle ended (H5.Combat EndReason: "army destroyed", "fled", "surrender"…); "" = unknown (a win).</summary>
    public string EndReason { get; init; } = "";
    /// <summary>Spell points the two heroes have left at the end of the battle (attacker, defender); null = unchanged.</summary>
    public int[]? HeroMana { get; init; }
    /// <summary>Resources the two heroes spent on runes (attacker's 7, then the defender's 7); null = none.</summary>
    public int[]? ResourcesSpent { get; init; }
    /// <summary>Charges left on the two heroes' worn wands (H5.Combat HeroState.Wands order); null = unchanged.</summary>
    public int[]?[]? WandCharges { get; init; }
    /// <summary>
    /// The two armies' placement records after the battle (<see cref="H5.Combat.TacticsArrangement.Outcome"/>): with
    /// them the army is written back stack object by stack object (tactics command 004e1880, finish 004dc920) and the
    /// owner's tactics arrangement is saved (0045be30). Null (a result given per creature only): the stacks of each
    /// creature keep the survivors in slot order.
    /// </summary>
    public ArmyOutcome? AttackerOutcome { get; init; }
    public ArmyOutcome? DefenderOutcome { get; init; }
    /// <summary>
    /// The two armies' killed-creature lists at the end of the battle (<see cref="H5.Combat.BattleState.Kills"/>, exe
    /// army vf 0x11c), which the winner's rewards read (necromancy 00af5460, Spoils of War 00af4010). Null (a result
    /// given per creature only, or a command of an older version): each creature's start count minus its survivors.
    /// </summary>
    public List<H5.Combat.KillRecord>[]? Kills { get; init; }
    /// <summary>
    /// The winning side counts as defeated too (<see cref="H5.Combat.BattleState.WinnerDefeated"/>, exe CCombat +0xf5):
    /// the finish 00af6680 then skips the winner's rewards 00af5b80 and sends the winner's hero away as fled (world vf 0xf8).
    /// </summary>
    public bool WinnerDefeated { get; init; }
}
public sealed record DismissHeroCmd(int HeroId) : AdvCommand;
/// <summary>
/// CDismissCreatureCmd (vtable 00e0e1bc, execute 00427c40): removes one whole stack from a hero's army or a town's
/// garrison — the creature info screen's CreatureDismiss button (007896a0 / 0078a6b0 case 4 / 00788960 answer 0).
/// </summary>
public sealed record DismissCreatureCmd(int Hero, int Town, int Slot) : AdvCommand;
public sealed record BuyWarMachineCmd(int TownObject, int HeroId, string Machine) : AdvCommand;
/// <summary>Move/split creatures between two armies at the same place (hero ↔ hero, hero ↔ town garrison).</summary>
public sealed record TransferStackCmd(int FromHero, int FromTown, int FromSlot, int ToHero, int ToTown, int ToSlot, int Count) : AdvCommand
{
    /// <summary>A caravan of the player as the source / target army (the caravan meet screen, 0043cdb0); -1 = none.</summary>
    public int FromCaravan { get; init; } = -1;
    public int ToCaravan { get; init; } = -1;
    /// <summary>
    /// The split window's command (CSplitStackCmd 00432160): creatures put into an empty slot are always a new stack
    /// object (004bd4d0), a whole stack included. Without it (CTransferCreaturesCmd 0042ae70) a whole stack moved into
    /// an empty slot is the same object (only a part is split off, 004bd580).
    /// </summary>
    public bool Split { get; init; }
}
/// <summary>Exchanges two whole slots (possibly empty, possibly different creatures) of armies at the same place.</summary>
public sealed record SwapStacksCmd(int FromHero, int FromTown, int FromSlot, int ToHero, int ToTown, int ToSlot) : AdvCommand
{
    /// <summary>A caravan of the player as either army (the caravan meet screen CCaravanMeet, 0043cdb0); -1 = none.</summary>
    public int FromCaravan { get; init; } = -1;
    public int ToCaravan { get; init; } = -1;
    /// <summary>The computer's army arrangement inside an allied hero it met (00c5ad90 from the town-hero command 004f50e0
    /// works on the army objects; no owner test): an allied hero's army is then a side of its own.</summary>
    public bool ByAi { get; init; }
}
/// <summary>
/// The hot-seat Esc menu's Surrender (0075b040 → 0059f810(world, player, 0, surrender 1), vtable 00e0e75c; execute
/// 0042f460): world vf 0xcc (00991020: the player's open combat, player +8, gets a CCloseCombat), then player vf 0x80
/// (004fb800: vf 0x7c(0), the elimination, and +0x248 = 1, the surrendered flag), then a CNotifyAdvMapChangedDialog.
/// </summary>
public sealed record SurrenderCmd : AdvCommand;
/// <summary>Moves a hero into a town's garrison row (Garrison = true) or out to the visiting row.</summary>
public sealed record GarrisonHeroCmd(int TownObject, int HeroId, bool Garrison) : AdvCommand;
/// <summary>
/// Moves an artifact a hero carries: between worn and backpack (ToHero = same hero) or to another hero
/// standing next to it (hero meeting). Worn artifacts must fit their slot (ring slot holds two).
/// </summary>
public sealed record MoveArtifactCmd(int HeroId, string Artifact, bool FromBackpack, int ToHero, bool ToBackpack) : AdvCommand;
/// <summary>Exchange one war machine slot between two meeting heroes (exe CSwapWarMachinesCmd).</summary>
public sealed record SwapWarMachinesCmd(int HeroId, int OtherHero, string Machine) : AdvCommand;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(TurnStarted), "turn")]
[JsonDerivedType(typeof(DayStarted), "day")]
[JsonDerivedType(typeof(WeekStarted), "week")]
[JsonDerivedType(typeof(HeroMoved), "moved")]
[JsonDerivedType(typeof(ObjectVisited), "visited")]
[JsonDerivedType(typeof(ObjectRemoved), "removed")]
[JsonDerivedType(typeof(ObjectCaptured), "captured")]
[JsonDerivedType(typeof(VirtualTownCaptured), "virtual_town_captured")]
[JsonDerivedType(typeof(VirtualHeroJoined), "virtual_hero_joined")]
[JsonDerivedType(typeof(ResourcesChanged), "resources")]
[JsonDerivedType(typeof(HeroStatChanged), "hero_stat")]
[JsonDerivedType(typeof(ArtifactGained), "artifact")]
[JsonDerivedType(typeof(TeamArtifactReceived), "team_artifact")]
[JsonDerivedType(typeof(TeamCreaturesReceived), "team_creatures")]
[JsonDerivedType(typeof(TeamCombatResult), "team_combat")]
[JsonDerivedType(typeof(TeamResourceReceived), "team_resource")]
[JsonDerivedType(typeof(EnemyArtifactsTaken), "enemy_artifacts")]
[JsonDerivedType(typeof(ArtifactSold), "artifact_sold")]
[JsonDerivedType(typeof(ArtifactSacrificed), "artifact_sacrificed")]
[JsonDerivedType(typeof(CreatureUpgraded), "creature_upgraded")]
[JsonDerivedType(typeof(SpellLearned), "spell")]
[JsonDerivedType(typeof(SpellAwarded), "spell_awarded")]
[JsonDerivedType(typeof(ExperienceGained), "experience")]
[JsonDerivedType(typeof(LevelUpOffered), "level_up")]
[JsonDerivedType(typeof(SkillLearned), "skill")]
[JsonDerivedType(typeof(BattleRequested), "battle")]
[JsonDerivedType(typeof(BattleResolved), "battle_result")]
[JsonDerivedType(typeof(ChoiceOffered), "choice")]
[JsonDerivedType(typeof(BuildingBuilt), "built")]
[JsonDerivedType(typeof(CreaturesRecruited), "recruited")]
[JsonDerivedType(typeof(HeroHired), "hired")]
[JsonDerivedType(typeof(HeroRemoved), "hero_removed")]
[JsonDerivedType(typeof(ArmyChanged), "army")]
[JsonDerivedType(typeof(TilesRevealed), "revealed")]
[JsonDerivedType(typeof(PlayerEliminated), "eliminated")]
[JsonDerivedType(typeof(GameEnded), "ended")]
[JsonDerivedType(typeof(ObjectiveChanged), "objective")]
[JsonDerivedType(typeof(Message), "message")]
[JsonDerivedType(typeof(AdventureSpellCast), "adventure_spell")]
[JsonDerivedType(typeof(SummonCreaturesScreen), "summon_creatures_screen")]
[JsonDerivedType(typeof(CustomAbilityUsed), "custom_ability")]
[JsonDerivedType(typeof(BoatCreated), "boat_created")]
[JsonDerivedType(typeof(HeroEmbarked), "embarked")]
[JsonDerivedType(typeof(HeroDisembarked), "disembarked")]
[JsonDerivedType(typeof(BoatMoved), "boat_moved")]
[JsonDerivedType(typeof(SphinxRiddlePosed), "sphinx_riddle")]
[JsonDerivedType(typeof(CaravanCreated), "caravan_created")]
[JsonDerivedType(typeof(CaravanMoved), "caravan_moved")]
[JsonDerivedType(typeof(CaravanChanged), "caravan_changed")]
[JsonDerivedType(typeof(CaravanRemoved), "caravan_removed")]
public abstract record AdvEvent;

public sealed record TurnStarted(int Player, int Day) : AdvEvent;
public sealed record DayStarted(int Day) : AdvEvent;
public sealed record WeekStarted(int Week, string MoonWeek) : AdvEvent;
public sealed record HeroMoved(int HeroId, IReadOnlyList<Tile> Path, int MovePointsLeft) : AdvEvent;
public sealed record ObjectVisited(int HeroId, int Object, string What) : AdvEvent;
public sealed record ObjectRemoved(int Object) : AdvEvent;
/// <summary>The creature-week spawn (009919a0) put these new map objects on the map.</summary>
public sealed record MonstersSpawned(IReadOnlyList<int> Objects) : AdvEvent;
public sealed record ObjectCaptured(int Object, int Player) : AdvEvent;
/// <summary>A town built from a database record for SiegeTown (PendingBattle.VirtualTown) was taken by the attacking hero.</summary>
/// <summary><paramref name="GarrisonHero"/>: the record's garrison hero his owner lost with the town ("" = none, or one the owner's hero list had no room for).</summary>
public sealed record VirtualTownCaptured(string Record, int OldOwner, int Player, int HeroId, string GarrisonHero = "") : AdvEvent;
/// <summary>The garrison hero of a SiegeTown record's town joined his owner's heroes for the battle (town init 00cd79d0 → player vf 0xb8).</summary>
public sealed record VirtualHeroJoined(string Hero, int Owner) : AdvEvent;
public sealed record ResourcesChanged(int Player, int[] Delta, int[] Total) : AdvEvent;
public sealed record HeroStatChanged(int HeroId, string Stat, int Delta) : AdvEvent;
public sealed record ArtifactGained(int HeroId, string Artifact) : AdvEvent
{
    /// <summary>Taken from this defeated hero (00af60c0), else −1.</summary>
    public int FromHero { get; init; } = -1;
    /// <summary>
    /// The owner gets the artifact's announcement (009c8990, kind 2: name, description as the tooltip, icon): with
    /// <see cref="FromHero"/> when the winner's player is human (vf 0x190, 00af60c0); else a map artifact picked up
    /// (004eca90) or a CGiveArtefactCmd (00431fe0: GiveArtefact, the Sphinx's artifact).
    /// </summary>
    public bool Announce { get; init; }
    /// <summary>The Seer Hut's artifact award (00a7e2c0 case 4, 00a7e498 → 009c9350): the announcement's text is RPGRoot
    /// TT_ARTIFACT_FOUND instead of the artifact's name (tooltip the description, the artifact's icon, kind 2).</summary>
    public bool Found { get; init; }
}
public sealed record SpellLearned(int HeroId, string Spell) : AdvEvent
{
    /// <summary>The caller reports the learn itself (<see cref="SpellAwarded"/> with its own flying text): no default sign.</summary>
    public bool Silent { get; init; }
}
/// <summary>The Seer Hut's spell award (00a7e2c0 case 5: hero vf 0xe8(spell, 0), then 00a7e536 → 009c9350 whatever the learn
/// did): the owner's announcement of kind 1 with the spell's name (record +0x44, 00a34d00), its long description (+0x50,
/// 00a34d30) as the tooltip and its icon (+0x5c, 00a351a0).
/// The same announcement follows the Arcane Library's purchase (004299b0 → 00429b7b) and a shrine's learn (00a80ed0 →
/// 00a81238), each after flying an RPGRoot text over the hero (009c9170, type 2): TT_SPELL_LEARNED, a rune's shrine
/// RUNE_OBTAINED (<see cref="Fly"/>).</summary>
public sealed record SpellAwarded(int HeroId, string Spell) : AdvEvent
{
    /// <summary>RPGRoot text flown over the hero before the announcement (009c9170), or null.</summary>
    public string? Fly { get; init; }
    /// <summary>A creature bank's spell reward (009cd9de): the box says RPGRoot TT_SPELL_LEARNED and names the spell in
    /// its tooltip.</summary>
    public bool Bank { get; init; }
}
public sealed record ExperienceGained(int HeroId, long Amount, long Total) : AdvEvent;
public sealed record LevelUpOffered(int HeroId, int Level, string Attribute, IReadOnlyList<SkillEntry> Skills, IReadOnlyList<string> Perks) : AdvEvent;
public sealed record SkillLearned(int HeroId, string Skill, Mastery Mastery) : AdvEvent
{
    /// <summary>
    /// The owner's announcement (009c8990) of RPGRoot NEW_SKILL / NEW_ABILITY, else −1: kind 3 for the level-up choice
    /// (00b575d0) and each step of the Seer Hut's skill award (00a7e2c0 case 10, 00a7e776), kind 0 for the Witch Hut
    /// (00b02740 case 0x37, 00b050c8).
    /// </summary>
    public int AnnounceKind { get; init; } = -1;
}
public sealed record BattleRequested(int AttackerHero, int DefenderHero, int DefenderObject, Tile Where, IReadOnlyList<ArmySlot> DefenderArmy) : AdvEvent;
public sealed record BattleResolved(int WinnerSide, long ExperienceAwarded) : AdvEvent
{
    /// <summary>Script combat result (COMBAT_RESULT_*): 1 win, 2 retreat, 3 surrender (exe FUN_00996d50 maps the engine code).</summary>
    public int Result { get; init; } = 1;
    /// <summary>The two armies as the exe's saved combat records them (FUN_00996ac0): [0] the winner, [1] the loser.</summary>
    public IReadOnlyList<BattleSideRecord>? Armies { get; init; }
}
/// <summary>One side of a finished battle: owner (script player id, 0 = none), hero script name ("" = none) and stacks.</summary>
public sealed record BattleSideRecord(int Player, string Hero, IReadOnlyList<BattleStackRecord> Stacks);
/// <summary>A stack that fought: creature, count at the start of the combat, and how many of them died.</summary>
public sealed record BattleStackRecord(string Creature, int Count, int Died);
public sealed record ChoiceOffered(string Kind, int HeroId, int Object, int Gold, int Experience) : AdvEvent;
public sealed record BuildingBuilt(int TownObject, string Building, int Level) : AdvEvent;
public sealed record CreaturesRecruited(int TownObject, string Creature, int Count) : AdvEvent;
public sealed record HeroHired(int HeroId, string DefId, int TownObject) : AdvEvent;
/// <summary>A hero left the game; <paramref name="KillerId"/> is the hero who beat him in battle (004fe5b0's killer), else -1.</summary>
public sealed record HeroRemoved(int HeroId, string Reason, int KillerId = -1) : AdvEvent;
public sealed record ArmyChanged(int HeroId, int TownObject) : AdvEvent;
public sealed record TilesRevealed(int Player, int Floor, int Count) : AdvEvent;
public sealed record PlayerEliminated(int Player) : AdvEvent;
public sealed record GameEnded(int? WinnerTeam, string Reason) : AdvEvent;
/// <summary>
/// A player's objective changed state (00c5fec0). <paramref name="Shown"/>: the objective is shown after the change, so
/// the exe posts its announcement (RPGRoot NEW_OBJECTIVE_* / OBJECTIVE_COMPLETED_* / OBJECTIVE_FAILED_*) and sound.
/// <paramref name="Def"/> is the Map.Objectives index (-1: a default objective).
/// </summary>
public sealed record ObjectiveChanged(int Player, string Name, int Def, int Kind, int State, bool Shown) : AdvEvent;
/// <summary>Informational message keyed by a text id (original text refs where known).</summary>
public sealed record Message(string Key, string Text) : AdvEvent;

public sealed class AdvResult
{
    public bool Ok;
    public string? Error;
    public List<AdvEvent> Events = new();
    public static AdvResult Reject(string reason) => new() { Ok = false, Error = reason };
}

public static class AdvJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        Converters = { new JsonStringEnumConverter() },
    };
    public static string Serialize(AdvCommand c) => JsonSerializer.Serialize(c, Options);
    public static AdvCommand DeserializeCommand(string json) => JsonSerializer.Deserialize<AdvCommand>(json, Options)!;
    public static string Serialize(IEnumerable<AdvEvent> e) => JsonSerializer.Serialize(e.ToList(), Options);
    public static List<AdvEvent> DeserializeEvents(string json) => JsonSerializer.Deserialize<List<AdvEvent>>(json, Options)!;
}
