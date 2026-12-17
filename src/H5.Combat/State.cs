using System.Text.Json;
using System.Text.Json.Serialization;
using H5.Core.Data;

namespace H5.Combat;

// Battle state is plain serialisable data (public fields, no references between
// objects other than integer ids). Everything the rules need at runtime that is not
// static game data lives here, so a state can be cloned, hashed, saved and sent
// over the network. Static data (creature/spell definitions) stays in GameDatabase.

public sealed class KnownSpell
{
    public string Spell = "";
    public Mastery Mastery;
}

/// <summary>A timed or counted modifier on a unit (spell, ability effect, buff/debuff).</summary>
public sealed class Effect
{
    public string Id = "";
    /// <summary>Remaining duration in battle time units (one unit = one turn of an Initiative-10 creature). Infinity = until removed.</summary>
    public double Remaining = double.PositiveInfinity;
    /// <summary>Duration the effect was (last) applied with, for the "Turns: x/y" display (exe tooltip maxval).</summary>
    public double Duration;
    /// <summary>Remaining own actions, or -1 when not action-limited.</summary>
    public int Actions = -1;
    public double Value;
    public double Value2;
    public int SourceSide = -1;
    public int SourceUnit = -1;
    public int CasterLevel;
    public double Power;
    public Mastery Mastery;
    public bool Positive;
    public bool Dispellable = true;
    /// <summary>Magic school/level of the spell that created it (0 for non-spell effects), used by Cleansing and immunity.</summary>
    public int SpellLevel;
    public string School = "";
}

public sealed class Unit
{
    public int Id;
    public int Side;
    public UnitKind Kind;
    public string CreatureId = "";
    public string Name = "";
    public string Town = "";
    public int Tier;
    public int Level;
    public bool Upgraded;

    // Base stats (creature data + permanent hero bonuses like Vitality), before temporary effects.
    public int BaseAttack, BaseDefence, BaseMinDamage, BaseMaxDamage, BaseHealth, BaseSpeed;
    public double BaseInitiative;
    public int MaxShots;
    public int Shots;
    public bool Flying;
    public int Size = 1;
    public int Power;
    public int WeeklyGrowth;
    public List<string> Abilities = new();
    public List<KnownSpell> Spells = new();
    public int Mana, MaxMana;
    public string Element1 = Elements.None, Element2 = Elements.None;

    // Dynamic state
    public Cell Pos;
    public Cell StartPos;
    public int Count;
    public int InitialCount;
    /// <summary>
    /// When the stack last died, as an order (the battle's <see cref="BattleState.Deaths"/> then). Stands in for the exe's
    /// unit vf 0x20 (creature vtable 00e4fba4 +0x20 = 008ae170 → FUN_00a69f00, field −0x7c): the time the stack's last
    /// action ends, only ever raised (FUN_00a6a370 / FUN_00a6c010; 00988860 takes it as a cast's end time) — for a dead
    /// stack the end of its death, so the largest is the stack that died last.
    /// </summary>
    public int DiedOrder;
    /// <summary>Hit points of the top creature of the stack.</summary>
    public int TopHealth;
    public double Atb;
    public int RetaliationsLeft = 1;
    public bool Defending;
    public bool Summoned;
    public bool IsClone;
    /// <summary>
    /// The exe's creature copy flag (unit vf 0x58 = 008ae200 → CCombatCreature +0xd8): the creature ctor 008ab890's 7th
    /// argument, which FUN_00c56750 passes from its 6th stack argument — 1 for Phantom copies (008609b0), Summon Elementals
    /// (00861500), Gating (00861840), Pit Lord Balors (00861d30), Master of Elements / Soulhunter death summons (00a5a5a0 /
    /// 00a5b440 from 00a61310) and the Guardian Angel caster (00988860), 0 for Howl (00a5cbc0) and the Guard Post (00853f90);
    /// the spell-summon ctor 008abad0 (FUN_00c56820: Conjure Phoenix 00861340, Avatar of Death 00862570) sets it always.
    /// Read by the combat AI (00bfba50 [8], guard / block 008d64e0, short-combat skip 008d0440) and the triple-duel army
    /// test 00862ef0. (Not written when false, so battles without summons keep their state and hashes.)
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CopyFlag;
    /// <summary>
    /// Ghost Mode possession (CCombatCreature +0xe4, read through interface +0xa0 vf 0x18 = 008ae0c0): rolled at each of the
    /// stack's turn starts (008a6c40 → 008a19e0) and kept until the next; while set the attack (008a4800) and defence
    /// (008a22f0) are doubled after the base, hero and native-terrain terms. (Not written when false.)
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Possessed;
    public int CellsWalked;
    /// <summary>Agility (exe SPELL_ABILITY_AGILITY): -1 until the creature's first turn (worth its speed, FUN_008aaec0),
    /// then 0 at each of its turn starts (FUN_008a6c40) and the cells walked after a move (FUN_00a66050).</summary>
    public int AgilityCells = -1;
    public bool HasMovedFromStart;
    public int Frags;
    public double FrenzyMultiplier = 1;
    public int FrenzyStacks;   // Battle Frenzy (effect 0x112) stacks: the exe multiplies the boost once per stack (00a59204)
    public int RagePoints;
    public int RageLevel;
    public List<Effect> Effects = new();
    /// <summary>Crafted effects of the creature artifact the stack carries (Artificer), or -1 for none.</summary>
    public int ArtifactEffects = -1;
    /// <summary>The creature artifact the stack carries (Arcane Forge micro-artifact), or null; see <see cref="MicroArtifacts"/>.</summary>
    public MicroArtifact? MicroArtifact;
    /// <summary>Uses of limited abilities ("once per combat" etc.), keyed by ability id.</summary>
    public Dictionary<string, int> AbilityUses = new();
    public bool HasActed;
    public bool Removed;   // fled, unsummoned, or a destroyed obstacle object
    /// <summary>
    /// Tactics: the stack sits in the army bar instead of on the field (exe placement entry +0x10 = 0, FUN_00576170).
    /// It stays out of the battle (Removed at combat start) and returns with the army afterwards.
    /// </summary>
    public bool Reserve;
    /// <summary>The Fortress Guard Post's stack (exe 00853f90): created with the defender's set-up, before the attacker's
    /// hero, not with the army's placed stacks — only its place among the constructor draws depends on it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GuardPost;
    /// <summary>The adventure stack object the unit stands for (<see cref="ArmySlot.StackId"/>, placement record +0); 0 = none, or split off in tactics (004dbd70).</summary>
    public int ArmyStackId;
    /// <summary>
    /// The unit's placement record when its army's tactics ended (record +0x10 valid, +0x14 / +0x18 cell, kept as
    /// <see cref="PlacedStack"/> stores them: <see cref="TacticsArrangement.Record"/>); −1 = not on the field / no tactics.
    /// </summary>
    public int TacticsX = -1, TacticsY = -1;
    /// <summary>
    /// Off the field (exe placement state 1, unit vf 0x4c, which FUN_00a6af10 treats as not on the map): a gated stack
    /// between its gating and its arrival (FUN_00c56750 with the state argument 1 from FUN_00861840, cleared when
    /// FUN_00bbb390 places it). It keeps its cell and its turns but occupies nothing and cannot be picked.
    /// </summary>
    public bool OffField;

    [JsonIgnore] public bool Alive => Count > 0 && !Removed && !Reserve;
    [JsonIgnore] public bool IsWarMachine => Kind == UnitKind.WarMachine;
    [JsonIgnore] public bool IsObject => Kind == UnitKind.Obstacle;
    [JsonIgnore] public bool IsLarge => Size >= 2;
    [JsonIgnore] public int TotalHealth => Count <= 0 ? 0 : (Count - 1) * MaxHealthCache + TopHealth;
    /// <summary>Per-creature max HP including effect bonuses; refreshed by the engine when stats change.</summary>
    public int MaxHealthCache;

    /// <summary>
    /// Ability test with the original's dynamic rules (creature HasAbility override, exe FUN_008a34c0):
    /// Phantom images and Rune of Etherealness grant Incorporeal; Phantom images lose Flesh and Blood;
    /// Vampirism makes the target Undead; Rage of the Forest suppresses Entangling Roots; a rooted
    /// Take Roots creature holds its ground. Hero-specialisation grants are added at setup.
    /// </summary>
    public bool Has(string ability) => ability switch
    {
        "ABILITY_INCORPOREAL" => IsClone || HasEffect("FX_RUNE_ETHEREALNESS") || Abilities.Contains(ability),
        "ABILITY_FLESH_AND_BLOOD" => !IsClone && Abilities.Contains(ability),
        "ABILITY_UNDEAD" => HasEffect("SPELL_VAMPIRISM") || Abilities.Contains(ability),
        "ABILITY_ENTANGLING_ROOTS" => !HasEffect("FX_RAGE_OF_FOREST") && Abilities.Contains(ability),
        "ABILITY_HOLD_GROUND" => Abilities.Contains(ability) || Abilities.Contains("ABILITY_TAKE_ROOTS") && HasEffect("FX_TAKE_ROOTS"),
        _ => Abilities.Contains(ability),
    };
    public Effect? GetEffect(string id) => Effects.Find(e => e.Id == id);
    public bool HasEffect(string id) => Effects.Exists(e => e.Id == id);

    public IEnumerable<Cell> Cells()
    {
        for (int dx = 0; dx < Size; dx++)
        for (int dy = 0; dy < Size; dy++)
            yield return new Cell(Pos.X + dx, Pos.Y + dy);
    }

    public IEnumerable<Cell> CellsAt(Cell p)
    {
        for (int dx = 0; dx < Size; dx++)
        for (int dy = 0; dy < Size; dy++)
            yield return new Cell(p.X + dx, p.Y + dy);
    }

    public bool Occupies(Cell c) => c.X >= Pos.X && c.X < Pos.X + Size && c.Y >= Pos.Y && c.Y < Pos.Y + Size;

    /// <summary>Footprint centre, for distances and directions.</summary>
    public (double X, double Y) Center => (Pos.X + (Size - 1) / 2.0, Pos.Y + (Size - 1) / 2.0);

    public override string ToString() => $"#{Id} {Count}x{Name} s{Side}@{Pos}";
}

public sealed class HeroState
{
    public bool Present;
    public int Side;
    public string HeroId = "";
    public string Name = "";
    public string Class = "";
    public string Town = "";
    public string Specialization = "";
    public int Level = 1;
    public int Attack, Defence, SpellPower, Knowledge;
    public int Mana, MaxMana;
    /// <summary>
    /// The owner's adventure resources (Wood, Ore, Mercury, Crystal, Sulfur, Gem, Gold) when the battle comes from the
    /// adventure map — runes are paid from them (exe FUN_00419f00 / FUN_00419ad0); null = not modelled (duels, tests).
    /// </summary>
    public int[]? Resources;
    /// <summary>Resources spent in this battle (debited from the owner afterwards by the adventure bridge).</summary>
    public int[] ResourcesSpent = new int[7];
    /// <summary>Mana fraction in thousandths (exe FUN_00bbfae0, the hero's vf 0x230 mana accumulator).</summary>
    public int ManaMilli;
    public int Morale, Luck;
    public double Atb;
    public List<SkillEntry> Skills = new();
    public List<string> Perks = new();
    public List<string> Spells = new();
    /// <summary>Worn wands' book entries (spell, charges left): cast for a charge (00bc0030 / 00bbf610), not mana.</summary>
    public List<H5.Core.Data.SpellCharge> Wands = new();
    /// <summary>The adventure hero's book entries (HeroInstance.Book); null without an adventure hero.</summary>
    public List<H5.Core.Data.BookEntry>? Book;
    public List<string> Artifacts = new();
    public List<string> FavoriteEnemies = new();
    /// <summary>Equipped pieces per artifact set effect id.</summary>
    public Dictionary<string, int> SetPieces = new();
    /// <summary>Altars of Primal Elements owned (Elemental Chains, ElementalChainBonusPerAltarOfChaos per altar); set by the adventure hand-off.</summary>
    public int ElementalAltars;
    /// <summary>The hero's player's Infernal Looms (player record +0x18: towns with ability 5, Inferno TB_SPECIAL_1), read by
    /// the gating portion (0085fe60 @ 00860213..00860239); set by the adventure hand-off. Not written when 0.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int InfernalLooms;
    /// <summary>The hero's player's Avengers' Brotherhoods (player record +0x24: towns with ability 0xb, Preserve TB_SPECIAL_0
    /// level 2), read by the Avenger critical chance (00a5ae40 @ 00a5aecc..00a5aeeb); set by the hand-off. Not written when 0.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int AvengerBrotherhoods;
    /// <summary>Creatures boosted by the hero's "+1 Attack/Defense per two levels" specialisation.</summary>
    public List<string> SpecFamily = new();
    public Dictionary<string, int> AbilityUses = new();
    /// <summary>Unit targeted by Retaliation Strike / Mark of the Damned / Mark of the Necromancer etc. (per ability id).</summary>
    public Dictionary<string, int> Links = new();
    public string? ImbuedSpell;
    public bool Fled;
    /// <summary>Next-battle bonuses (exe hero vfunc 0x330, 7 ints): [0] luck, [1] morale, [2] creature attack (004bb170),
    /// [3] creature defence (004bb2a0), [4] creature hit points percent (004bc470), [5] initiative (004bc190, war
    /// machines 004bae60), [6] speed (004bc0b0).</summary>
    public int[] BattleBonus = new int[7];

    public Mastery SkillLevel(string skillId) => Skills.Find(s => s.SkillId == skillId)?.Mastery ?? Mastery.None;
    public bool HasPerk(string perkId) => Perks.Contains(perkId);
}

/// <summary>A non-unit battlefield feature: firewall, fire trap mine, thundercloud, corpse marker.</summary>
public sealed class FieldObject
{
    public int Id;
    public string Kind = "";      // FIREWALL, MINE, STORM, LIQUID_FLAME, SNARE
    public int Side;              // owner
    public List<Cell> Cells = new();
    public double Remaining = double.PositiveInfinity;
    public double Damage;
    public double Power;
    public Mastery Mastery;
    public int SourceUnit = -1;
    public bool HiddenFromEnemy;
    public bool HeroCaster;       // FIREWALL: cast by the side's hero (exe field +0x64 holds the caster for every hit)
}

public sealed class Corpse
{
    public int UnitId;
    public Cell Pos;
}

public sealed class BattleState
{
    public int Width = 12;
    public int Height = 10;
    public List<Cell> Obstacles = new();
    /// <summary>Combat arena scene name (Scenes/CombatArenas/&lt;Arena&gt;.xdb) the battle takes place on; null = none chosen.</summary>
    public string? Arena;
    /// <summary>Terrain type of the battlefield (CombatArenaTable.Terrain*: 0 dirt, 1 grass, 2 sand, 3 snow, 4 lava,
    /// 5 subterranean, 6 water, 7 dwarven, 8–9 orcish); drives terrain-dependent elementals.</summary>
    public int Terrain = 1;
    /// <summary>The adventure ground type (TT_* index, exe combat +0xb8) of an adventure battle; null = none given (duels).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? GroundType;
    /// <summary>
    /// The battlefield's cell points with the terrain height under each cell (exe CCombat vf 0x6c = FUN_00af14e0): the
    /// scene's table from the data (<see cref="BattleSetup.CellHeightsOf"/>), so every peer — the headless server
    /// included — holds the same one. Derived from <see cref="Arena"/> / <see cref="Siege"/>, hence not serialized: a
    /// loaded or copied state gets it again on first use. Null: no scene (a flat field).
    /// </summary>
    [JsonIgnore]
    public H5.Core.Data.ArenaCellHeights? CellHeights;
    /// <summary>Obstacle models and footprints produced by the original placement algorithm (for rendering).</summary>
    public List<ObstaclePlacement> ObstaclePlacements = new();
    public List<Unit> Units = new();
    /// <summary>Town fortifications, moat and towers when the battle is a siege; null for field battles.</summary>
    public SiegeState? Siege;
    /// <summary>Week of the month the battle is fought in (MoonWeeks.xdb id, battle vcall +0x3c); see MoonWeek.</summary>
    public string Week = MoonWeek.Nothing;
    public HeroState[] Heroes = { new() { Side = 0 }, new() { Side = 1 } };
    /// <summary>Triple duel: each side's duel armies (exe CDuelArmyStorage, army vf 0xc4); null in every other battle.</summary>
    /// (Not written when null / false, so other battles' state and hashes are unchanged.)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DuelArmyStorage[]? Triple;
    /// <summary>A triple-duel army that was never on the field is being placed mid-battle (its army's vf 0xd4 placement).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MidBattleTactics;
    /// <summary>
    /// Ghost Mode possession of the neutral defenders (side 1): the Possess levels of the possessing player's ghosts, in the
    /// order of the map object's active enchanters (0044db60's loop). The possessor (0044d920, CGhostEnchanted vf 0x48 with
    /// the attacker's army, combat vf 0x84(1)): among the active enchanters whose player is active (vf 0x6c == 1) and on
    /// another team than the attacker's, the player with the largest Σ Possess (the lowest index on a tie). Null: no
    /// possession (no ghost touched the stack, or Ghost Mode off). Filled by the adventure layer; rolled by
    /// <c>Battle.PossessionRoll</c> at each activation. (Not written when null: other battles' state and hashes unchanged.)
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? GhostPossess;
    /// <summary>
    /// Bonuses for all creatures of a side that do not depend on a hero being present: town buildings and
    /// town specialisations for the troops guarding (or assaulting) a town: the SPELL_TOWN_* effects of 00c54880 /
    /// 00c54a80 and the deploy-time tavern morale (004dc0d0), amounts from the getters or RPGStats TownBuildingBonuses
    /// (AUDIT_TOWN "Town siege effects"). Filled by the adventure layer (Adventure.TownBonuses); zero in duels.
    /// </summary>
    public SideBonus[] SideBonuses = { new(), new() };
    public List<FieldObject> Fields = new();
    public Rng Rng = new(1);
    public BattlePhase Phase = BattlePhase.Tactics;
    public bool[] TacticsDone = { false, false };
    /// <summary>The side's arrangement was saved when its placement ended (army vf 0xd8 = 004d93b0).</summary>
    public bool TacticsSaved0, TacticsSaved1;
    /// <summary>A combat nobody plays (the exe's simulated combat, combat vf 0x108): no tactics arrangement is saved.</summary>
    public bool Simulated;
    /// <summary>Retreat (flee and surrender) forbidden for a side in this battle (exe CCombatArmy reason 7), e.g. by a map script.</summary>
    public bool[] RetreatDenied = { false, false };
    /// <summary>
    /// The side's player owns no town with a tavern (exe CCombatArmy::CanRetreat FUN_004d9e20 reason 8: the army's
    /// player's towns, player vf 0xc4, none with town vf 0x34(4) = TB_TAVERN); set by the adventure host, false in duels.
    /// </summary>
    public bool[] NoTavernTown = { false, false };
    /// <summary>
    /// Pile of Skulls: towns with town ability 0x2c (Stronghold TB_SPECIAL_4) the side's player owns — exe player +0x1c8
    /// (recount 004fcd80, 004fce0c), read through player vf 0x20 (00500bf0, +0x198) +0x30 at the battle start 008ab4d0.
    /// 0 for neutrals and duels. Filled by the adventure layer.
    /// </summary>
    public int[] PileOfSkulls = { 0, 0 };
    public int DeployColumns0 = 2, DeployColumns1 = 2;
    public double Time;
    /// <summary>Current actor (unit id, or Actor.Hero(side)); null while no one is acting.</summary>
    public int? Active;
    /// <summary>Side of the army whose stack (or hero) was last given a turn — exe CCombat +0x170, set by the turn hand-out
    /// FUN_00af5930 from the next actor's army (vf 0x18); null before the first turn.</summary>
    public int? TurnArmy;
    public int? Winner;
    /// <summary>The winner's side counts as defeated too (a mutual destruction): exe CCombat +0xf5, written by the
    /// result record 00af19a0 from the winning side's army vf 0xe8 (004d8b00) at the finish 00af6680. Set with the end
    /// and read at once by the result command; not written while false (the state hash stays as before).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool WinnerDefeated;
    public string EndReason = "";
    public int NextId;
    public int NextFieldId;
    public int TurnCounter;
    /// <summary>Deaths so far (each stack's <see cref="Unit.DiedOrder"/>).</summary>
    public int Deaths;
    /// <summary>
    /// Each army's killed-creature list (exe army vtable 00e17bcc vf 0x11c = 00873670: the vector at army +0x44 of
    /// {creature id, count, copy flag} entries), written by army vf 0x114 = 004db020 from the creature damage routine
    /// (008a775a: the creatures killed) and the resurrecting heal (008a7abe: minus the creatures raised): the entry of
    /// (creature, flag) gets the number added, a new pair goes to the end, an entry reaching 0 is removed. Read after the
    /// battle by the winner's rewards 00af5b80 (necromancy 00af5460, Spoils of War 00af4010). Kept only for a battle
    /// whose result goes back to the adventure map (null otherwise, and then not written: other battles' state and
    /// hashes are unchanged).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public List<KillRecord>[]? Kills;
    /// <summary>The incorporeal counter (exe CCombat +0xd0, FUN_00af2900): misses in a row > 0, hits in a row &lt; 0.</summary>
    public int IncorporealStreak;
    /// <summary>Which sides are controlled by the built-in AI (server sets this for vs-AI games).</summary>
    public bool[] AiControlled = { false, false };
    /// <summary>
    /// Sides whose player has auto combat on (<see cref="AutoCombatCmd"/>; exe: the combat screen's per-player byte
    /// +0x2c8[id·3], set by FUN_0054b930 and read by FUN_0053ee80). The screen FUN_0053f400 then hands every unit of that
    /// army to the combat AI, war machines and towers included. Null until a side turns it on (other battles' state and
    /// hashes are unchanged).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool[]? AutoCombat;
    /// <summary>
    /// What the original AI's flee decision (exe FUN_00c972d0) reads from a side's adventure hero and player; set by the
    /// adventure host for hero sides, null otherwise (duels, garrisons, neutrals: no decision).
    /// </summary>
    public AiRetreatInfo?[] AiRetreat = { null, null };

    public Unit? Unit(int id) => Units.Find(u => u.Id == id);
    public IEnumerable<Unit> Living => Units.Where(u => u.Alive);
    public IEnumerable<Unit> LivingOf(int side) => Units.Where(u => u.Alive && u.Side == side);
    public Unit? At(Cell c) => Units.Find(u => u.Alive && !u.OffField && !u.IsWarMachine && u.Occupies(c))
                               ?? Units.Find(u => u.Alive && !u.OffField && u.IsWarMachine && u.Occupies(c));
    public bool InBounds(Cell c) => c.X >= 0 && c.Y >= 0 && c.X < Width && c.Y < Height;

    public static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public string Serialize() => JsonSerializer.Serialize(this, Json);
    public static BattleState Deserialize(string json) => JsonSerializer.Deserialize<BattleState>(json, Json)!;
    /// <summary>A deep copy, equal to the JSON round trip (<see cref="BattleStateCopy"/>).</summary>
    public BattleState Clone() => BattleStateCopy.Of(this);

    /// <summary>Stable 64-bit FNV-1a hash of the canonical serialisation, as hex, for desync detection.</summary>
    public string ComputeHash()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        ulong h = 14695981039346656037UL;
        foreach (var b in bytes) { h ^= b; h *= 1099511628211UL; }
        return h.ToString("x16");
    }
}

/// <summary>One entry of an army's killed-creature list (<see cref="BattleState.Kills"/>): Copy = the stack's unit vf 0x58 flag.</summary>
public sealed class KillRecord
{
    public string Creature = "";
    public int Count;
    public bool Copy;
}

/// <summary>Flat stat modifiers applied to every creature of one side (see <see cref="BattleState.SideBonuses"/>).</summary>
public sealed class SideBonus
{
    public int Attack, Defence, Morale, Luck;
    /// <summary>
    /// The Infernal Loom's luck penalty when this side assaults an Inferno town with the building (the exe puts
    /// SPELL_TOWN_INFERNAL_LOOM 0x99 on the combat hero; 00bbff00 subtracts clamp(Inferno_InfernalLoomEnemyLuckPenalty,
    /// −5, 5), RPGStats +0x134). Already part of <see cref="Luck"/>; kept apart for the stacks summoned in the battle.
    /// (Not written when 0, so other battles' state and hashes are unchanged.)
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int InfernalLoom;
    /// <summary>
    /// SPELL_TOWN_BLAZING_ANVIL (0x121) on this side's units: the side defends a Fortress town with the grail. A rune cast on
    /// such a unit costs nothing and draws no Fine Rune roll (exe 00419ad0 returns before both). Not written when false.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BlazingAnvil;
    /// <summary>
    /// The town tavern's +1 included in <see cref="Morale"/>: a deploy-time morale base term (0045b7b0 / 0045b7a0), so a
    /// stack made in the battle (base from combat hero vf 0x1b8) lacks it while it gets the siege effects. Not written when 0.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Tavern;
}

/// <summary>Adventure facts behind the combat AI's flee decision (exe FUN_00c972d0), see <see cref="BattleState.AiRetreat"/>.</summary>
public sealed class AiRetreatInfo
{
    /// <summary>
    /// FUN_00c96ea0: over the hero's artifacts (hero vf 0x74 backpack and vf 0x78 worn slots) Σ max(AI artifact value
    /// FUN_004ea2f0, gold cost FUN_00ca6410).
    /// </summary>
    public long ArtifactValue;
    /// <summary>The hero's experience (hero vf 0x1a4 = 00b5aa80, +0x60: the field vf 0x198 adds to).</summary>
    public long Experience;
    /// <summary>The player's hero hire price without a town (00b4ced0(hero, player, 0) at 0x00c9758a).</summary>
    public int HireCost;
}
