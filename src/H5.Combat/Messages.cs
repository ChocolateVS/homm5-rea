using System.Text.Json;
using System.Text.Json.Serialization;

namespace H5.Combat;

// Commands are what a player (or the AI) asks for; events are what the authoritative
// engine reports back so clients can animate. Both serialise with a "$t" discriminator
// to match the network protocol in H5.Net.

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(DeployCmd), "deploy")]
[JsonDerivedType(typeof(EndTacticsCmd), "end_tactics")]
[JsonDerivedType(typeof(ReserveCmd), "reserve")]
[JsonDerivedType(typeof(SplitStackCmd), "split_stack")]
[JsonDerivedType(typeof(AutoplaceCmd), "autoplace")]
[JsonDerivedType(typeof(MoveCmd), "move")]
[JsonDerivedType(typeof(AttackCmd), "attack")]
[JsonDerivedType(typeof(ShootCmd), "shoot")]
[JsonDerivedType(typeof(WaitCmd), "wait")]
[JsonDerivedType(typeof(DefendCmd), "defend")]
[JsonDerivedType(typeof(CastSpellCmd), "cast")]
[JsonDerivedType(typeof(UseAbilityCmd), "ability")]
[JsonDerivedType(typeof(HeroAttackCmd), "hero_attack")]
[JsonDerivedType(typeof(SurrenderCmd), "surrender")]
[JsonDerivedType(typeof(SetDuelArmyCmd), "set_duel_army")]
[JsonDerivedType(typeof(AcceptDuelArmyCmd), "accept_duel_army")]
[JsonDerivedType(typeof(AutoCombatCmd), "auto_combat")]
[JsonDerivedType(typeof(TimeoutCmd), "timeout")]
public abstract record BattleCommand
{
    /// <summary>Side issuing the command; the session layer fills it from the connection, never trusting the client.</summary>
    public int Side { get; init; }
}

/// <summary>Tactics phase: place a unit (top-left cell for large creatures) inside the deployment zone.</summary>
public sealed record DeployCmd(int UnitId, Cell Cell) : BattleCommand;
public sealed record EndTacticsCmd : BattleCommand;
/// <summary>
/// The side's player turns auto combat on or off (exe FUN_0054b930 on the combat screen). While it is on, the side's war
/// machines and towers take their turn from the combat AI as a computer side's do (FUN_0053f400 → FUN_0056fef0(unit, 1)).
/// </summary>
public sealed record AutoCombatCmd(bool On) : BattleCommand;
/// <summary>Tactics: take a stack off the field back to the army bar (exe FUN_005779d0 drop on the bar, FUN_005784c0 double click).</summary>
public sealed record ReserveCmd(int UnitId) : BattleCommand;
/// <summary>
/// Tactics: move Count creatures from UnitId into IntoId (same creature), or into a new stack in the army bar when IntoId
/// is null (exe FUN_004dbd70). Moving a whole stack into another merges them.
/// </summary>
public sealed record SplitStackCmd(int UnitId, int Count, int? IntoId = null) : BattleCommand;
/// <summary>Tactics: auto place every stack of the side, army bar included (exe FUN_00578510).</summary>
public sealed record AutoplaceCmd : BattleCommand;
public sealed record MoveCmd(int UnitId, Cell To) : BattleCommand;
/// <summary>Melee attack; From is where the attacker stands to strike (null = attack from current position).</summary>
public sealed record AttackCmd(int UnitId, int TargetId, Cell? From = null) : BattleCommand;
public sealed record ShootCmd(int UnitId, int TargetId) : BattleCommand;
public sealed record WaitCmd(int ActorId) : BattleCommand;
public sealed record DefendCmd(int ActorId) : BattleCommand;
/// <summary>Spell cast by the active hero (ActorId = Actor.Hero(side)) or an active caster creature.</summary>
public sealed record CastSpellCmd(int ActorId, string Spell, int? TargetId = null, Cell? Cell = null) : BattleCommand
{
    /// <summary>
    /// The hero casts the spell's wand entry (the exe casts a book entry: a worn wand of a spell the hero also knows is a
    /// second entry, 00b541f0 → FUN_00ca6550, paid by a charge in vf 0x224 = FUN_00bbf610). False: the mana entry when
    /// the hero has one, else the wand's.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Wand { get; init; }
}
public sealed record UseAbilityCmd(int ActorId, string Ability, int? TargetId = null, Cell? Cell = null) : BattleCommand;
public sealed record HeroAttackCmd(int TargetId) : BattleCommand;
/// <summary>Triple duel: choose duel army <paramref name="Index"/> (exe NWorld::CSetCurDuelArmy, 00a77300).</summary>
public sealed record SetDuelArmyCmd(int Index) : BattleCommand;
/// <summary>Triple duel: accept the chosen army (exe NWorld::CAcceptCurDuelArmy, 00a774d0).</summary>
public sealed record AcceptDuelArmyCmd : BattleCommand;
/// <summary>
/// Dynamic battle: the timed state <paramref name="State"/> about <paramref name="Who"/> (turn <paramref name="Turn"/>)
/// ran out (00af4ad0's expiry; <see cref="DynamicBattle"/>). Made only by the host's <see cref="DynamicBattleTimer"/>:
/// sessions refuse it from a player. Refused when the battle is no longer in that state.
/// </summary>
public sealed record TimeoutCmd(TimedState State, int Who, int Turn) : BattleCommand
{
    /// <summary>World vf 0x14 byte +1 (hot seat): only the timed side's placement ends.</summary>
    public bool Hotseat { get; init; }
}
/// <summary>
/// Leave the battle. Without <see cref="PayRansom"/> the hero flees (army lost, EndReason "fled");
/// with it the hero surrenders, paying the ransom to keep the troops (EndReason "surrender").
/// The ransom itself is settled by the adventure host.
/// </summary>
public sealed record SurrenderCmd : BattleCommand
{
    public bool PayRansom { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(PhaseChanged), "phase")]
[JsonDerivedType(typeof(Deployed), "deployed")]
[JsonDerivedType(typeof(Reserved), "reserved")]
[JsonDerivedType(typeof(StackChanged), "stack_changed")]
[JsonDerivedType(typeof(TurnStarted), "turn")]
[JsonDerivedType(typeof(MoraleProc), "morale")]
[JsonDerivedType(typeof(GhostPossession), "ghost_possession")]
[JsonDerivedType(typeof(LuckProc), "luck")]
[JsonDerivedType(typeof(Moved), "moved")]
[JsonDerivedType(typeof(Teleported), "teleported")]
[JsonDerivedType(typeof(AttackStarted), "attack")]
[JsonDerivedType(typeof(Missed), "missed")]
[JsonDerivedType(typeof(Damaged), "damaged")]
[JsonDerivedType(typeof(Healed), "healed")]
[JsonDerivedType(typeof(UnitDied), "died")]
[JsonDerivedType(typeof(UnitSummoned), "summoned")]
[JsonDerivedType(typeof(SpellCast), "spell")]
[JsonDerivedType(typeof(SpellResisted), "resisted")]
[JsonDerivedType(typeof(EffectAdded), "effect_added")]
[JsonDerivedType(typeof(EffectRemoved), "effect_removed")]
[JsonDerivedType(typeof(AbilityTriggered), "ability")]
[JsonDerivedType(typeof(AtbChanged), "atb")]
[JsonDerivedType(typeof(ManaChanged), "mana")]
[JsonDerivedType(typeof(Waited), "waited")]
[JsonDerivedType(typeof(Defended), "defended")]
[JsonDerivedType(typeof(TurnSkipped), "skipped")]
[JsonDerivedType(typeof(FieldChanged), "field")]
[JsonDerivedType(typeof(BattleEnded), "ended")]
[JsonDerivedType(typeof(BuildingDamaged), "building_damaged")]
[JsonDerivedType(typeof(DuelArmyChanged), "duel_army")]
[JsonDerivedType(typeof(DuelArmyAccepted), "duel_army_accepted")]
public abstract record BattleEvent;

public sealed record PhaseChanged(BattlePhase Phase) : BattleEvent;
public sealed record Deployed(int UnitId, Cell Cell) : BattleEvent;
/// <summary>Tactics: the stack went back to the army bar.</summary>
public sealed record Reserved(int UnitId) : BattleEvent;
/// <summary>Tactics: a stack's size changed by a split or merge (Count 0 = merged away); new stacks start in the army bar.</summary>
public sealed record StackChanged(int UnitId, string CreatureId, int Count, bool New) : BattleEvent;
public sealed record TurnStarted(int Actor, double Time) : BattleEvent;
public sealed record MoraleProc(int UnitId, bool Good) : BattleEvent;
/// <summary>Ghost Mode possession roll logged at a stack's activation (008a19e0: CCombatLogGhostImmuneToPossess 00c9ac10 /
/// CCombatLogGhostPossessCreature 00c9acc0, not in a simulated combat).</summary>
public sealed record GhostPossession(int UnitId, bool Immune, bool Possessed) : BattleEvent;
public sealed record LuckProc(int UnitId, bool Good) : BattleEvent;
public sealed record Moved(int UnitId, IReadOnlyList<Cell> Path, bool Flying) : BattleEvent;
public sealed record Teleported(int UnitId, Cell From, Cell To) : BattleEvent;
/// <summary>An attack begins (for animation). Kind: melee, ranged, retaliation, hero...</summary>
/// <summary><paramref name="Special"/>: the exe's attack kind of the fight (00a65260's record +8; 0 = a plain attack).</summary>
public sealed record AttackStarted(int Attacker, int Target, AttackKind Kind, string? Ability = null, int Special = 0) : BattleEvent;
public sealed record Missed(int Attacker, int Target, string Reason) : BattleEvent;
public sealed record Damaged(int Target, int Damage, int Killed, int CountLeft, int TopHealth, int Source, AttackKind Kind, string? By = null) : BattleEvent;
/// <summary>Hit points restored (By: the healing source, as passed to Battle.Heal).</summary>
public sealed record Healed(int Target, int Amount, int Resurrected, int CountNow, string? By = null) : BattleEvent;
public sealed record UnitDied(int UnitId) : BattleEvent;
public sealed record UnitSummoned(int UnitId, string CreatureId, int Count, int Side, Cell Cell, string By) : BattleEvent;
public sealed record SpellCast(int Caster, string Spell, int? Target, Cell? Cell, IReadOnlyList<int> Affected) : BattleEvent;
public sealed record SpellResisted(int Target, string Spell) : BattleEvent;
public sealed record EffectAdded(int UnitId, string Effect, double Duration, double Value) : BattleEvent;
public sealed record EffectRemoved(int UnitId, string Effect) : BattleEvent;
/// <summary>A siege building (SiegeState.Buildings id) lost hit points; Destroyed once it falls.</summary>
public sealed record BuildingDamaged(int Building, int Damage, int Health, bool Destroyed, string By) : BattleEvent;
/// <summary>An ability / skill fired. <paramref name="Value"/> / <paramref name="Dead"/>: the amounts a hero skill's log entry
/// carries (CCombatLogHeroUsesSkill damage / dead fields: Tap Runes' mana, Consume Corpse's mana).</summary>
public sealed record AbilityTriggered(int UnitId, string Ability, int? Target = null, int Value = 0, int Dead = 0) : BattleEvent;
public sealed record AtbChanged(int Actor, double Atb) : BattleEvent;
public sealed record ManaChanged(int Actor, int Mana) : BattleEvent;
public sealed record Waited(int Actor) : BattleEvent;
public sealed record Defended(int Actor) : BattleEvent;
public sealed record TurnSkipped(int Actor, string Reason) : BattleEvent;
public sealed record FieldChanged(int FieldId, string Kind, IReadOnlyList<Cell> Cells, bool Removed) : BattleEvent;
public sealed record BattleEnded(int? Winner, string Reason) : BattleEvent;
/// <summary>Triple duel: <paramref name="Side"/>'s army <paramref name="Index"/> is on the field; the listed units left / joined.</summary>
public sealed record DuelArmyChanged(int Side, int Index, IReadOnlyList<int> Withdrawn, IReadOnlyList<int> Deployed, bool Pending) : BattleEvent;
public sealed record DuelArmyAccepted(int Side) : BattleEvent;

public sealed class ApplyResult
{
    public bool Ok;
    public string? Error;
    public List<BattleEvent> Events = new();
    public static ApplyResult Reject(string reason) => new() { Ok = false, Error = reason };
}

public static class MessageJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static string Serialize(BattleCommand c) => JsonSerializer.Serialize(c, Options);
    public static BattleCommand DeserializeCommand(string json) => JsonSerializer.Deserialize<BattleCommand>(json, Options)!;
    public static string Serialize(IEnumerable<BattleEvent> e) => JsonSerializer.Serialize(e.ToList(), Options);
    public static List<BattleEvent> DeserializeEvents(string json) => JsonSerializer.Deserialize<List<BattleEvent>>(json, Options)!;
}
