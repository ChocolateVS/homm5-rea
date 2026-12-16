namespace H5.Core.Data;

// Typed views of the original game data. IDs are kept as the original string
// enum names (CREATURE_FOOTMAN, SPELL_FIREBALL, ...) so data, scripts and saves stay
// readable and map 1:1 to the original content and its Lua scripting API.

public sealed class CreatureDef
{
    /// <summary>PresetPrice (SCreature +0xcc, serializer 00ade8c0): a duel preset stack's price per creature (00b5e850); 0 = Power / ArmyCostDivider.</summary>
    public int PresetPrice;
    public string Id = "";
    /// <summary>CreatureType enum value of <see cref="Id"/> (types.xml): the exe's creature table index; -1 when missing.</summary>
    public int Number = -1;
    /// <summary>In the stock engine's fixed-size table (StockTables): only these take part in random pools.</summary>
    public bool Stock = true;
    public string SourcePath = "";
    public string Name = "";
    public string Description = "";
    public int Attack, Defence, Shots, MinDamage, MaxDamage, Speed, Initiative, Health;
    public bool Flying;
    /// <summary>Creature record +0x88 TimeToCommand (seconds; FUN_004bac50): a stack's turn time in a dynamic battle.</summary>
    public float TimeToCommand;
    public int SpellPoints;
    /// <summary>Creature record +0x78 / +0x7c (exe FUN_004bab70 / 004bab80): the per-combat ability charges the stack starts
    /// with (creature interface +0x20 / +0x24, set by 008aaec0); see docs/rules/EXE_FINDINGS.md.</summary>
    public int SpellPoints1, SpellPoints2;
    public List<(string Spell, Mastery Mastery)> KnownSpells = new();
    public int Exp, Power, Tier;
    public bool Upgrade;
    public string PairCreature = "";
    public string Town = "";
    public string Element1 = "ELEMENT_NONE", Element2 = "ELEMENT_NONE";
    public int WeeklyGrowth;
    public Resources Cost = new(0, 0, 0, 0, 0, 0, 0);
    public int CombatSize = 1;
    public int Range;
    public string BaseCreature = "";
    public List<string> Upgrades = new();
    public HashSet<string> Abilities = new();
    public string? VisualPath;
    public string? MonsterSharedPath;
    /// <summary>The creature's PatternAttack (null when the xdb has none).</summary>
    public AttackPattern? Pattern;

    public bool IsShooter => Shots > 0;
    public bool IsLarge => CombatSize >= 2;
    public bool Has(string ability) => Abilities.Contains(ability);
    /// <summary>Creature level as used by Cleansing/Warcries: tier for base, tier+1 for upgrades (fan manual p.190).</summary>
    public int Level => Tier + (Upgrade ? 1 : 0);
    public override string ToString() => $"{Id} ({Name})";
}

/// <summary>
/// A PatternAttack object (NDb::SPatternAttack): alternative cell sets ("rotations") relative to the attack anchor, each
/// with its AngleRotateTo in degrees; the DamageTo* coefficients and the DamageAll flag (also allies are hit).
/// Exe offsets: patterns vector +0x44 (stride 0x14, AngleRotateTo +0x10), RotateToMainTarget +0x50,
/// DamageToMainTargetCoefficient +0x54, DamageToOtherTargetsCoefficient +0x58, DamageAll +0x5c.
/// </summary>
public sealed class AttackPattern
{
    public List<(List<(int X, int Y)> Cells, float Angle)> Rotations = new();
    public bool RotateToMainTarget;
    public float MainCoefficient = 1, OtherCoefficient = 1;
    public bool DamageAll;
}

public sealed class CombatAbilityDef
{
    public string Id = "";
    public string Name = "";
    public string Description = "";
    public string ActivatedSpell = "SPELL_NONE";
}

public sealed class SpellDef
{
    /// <summary>PresetPrice (SSpell +0xe8, serializer 0084a870): the spell's duel preset price (009ab5e0); 0 = Level × SpellsMultiplier; negative = invalid in a preset (00b5e0d0).</summary>
    public int PresetPrice;
    public string Id = "";
    /// <summary>In the stock engine's fixed-size table (StockTables): only these take part in random pools.</summary>
    public bool Stock = true;
    /// <summary>The SpellID enum value (types.xml) = the engine's spell table slot; -1 when not in the enum.</summary>
    public int Index = -1;
    public string SourcePath = "";
    public string Name = "";
    public string Description = "";
    public int Level;
    public string School = "";
    public int RequiredHeroLevel;
    public bool IsAimed;
    public int ManaCost;
    /// <summary>Indexed by mastery 0..3 (None, Basic, Advanced, Expert).</summary>
    public PowerFormula[] Damage = Array.Empty<PowerFormula>();
    public PowerFormula[] Duration = Array.Empty<PowerFormula>();
    public bool IsAreaAttack;
    public bool CanSelectDead;
    public string Target = "";
    public string Element = "ELEMENT_NONE";
    /// <summary>The adventure resources a cast costs (sSpellCost; runes — exe FUN_00419ad0), null when the spell has none.</summary>
    public Resources? ResourceCost;

    public PowerFormula DamageAt(Mastery m) => Damage.Length == 0 ? default : Damage[Math.Clamp((int)m, 0, Damage.Length - 1)];
    public PowerFormula DurationAt(Mastery m) => Duration.Length == 0 ? default : Duration[Math.Clamp((int)m, 0, Duration.Length - 1)];
    public bool IsCombatSchool => School is "MAGIC_SCHOOL_DESTRUCTIVE" or "MAGIC_SCHOOL_DARK" or "MAGIC_SCHOOL_LIGHT"
        or "MAGIC_SCHOOL_SUMMONING" or "MAGIC_SCHOOL_RUNIC" or "MAGIC_SCHOOL_WARCRIES";
    public override string ToString() => $"{Id} ({Name})";
}

public sealed class SkillDef
{
    public string Id = "";
    public string Name = "";
    public string SkillType = "";
    public string HeroClass = "";
    public string BasicSkillId = "";
    public List<string> Prerequisites = new();
    /// <summary>SkillPrerequisites as the exe keeps them (skill record +0x60, 0x14-byte entries: +4 Class, +8 dependenciesIDs),
    /// in file order, empty items as HERO_SKILL_NONE (enum 0); read by the duel preset check 00b5e3c0.</summary>
    public List<(string Class, List<string> Deps)> PrerequisitesByClass = new();
    /// <summary>
    /// AIRacesValues (exe skill record +0x70 + 0x10·(town type − 3)): per town type TOWN_HEAVEN..TOWN_STRONGHOLD,
    /// [3·i] CommanderValue (+4), [3·i + 1] CollectorSupplierValue (+8), [3·i + 2] FreelancerValue (+0xc).
    /// </summary>
    public int[] AiRaceValues = new int[24];
    /// <summary>
    /// Every skill type but SKILLTYPE_SKILL (the exe tests the row's type against 0: 008753a0 in 00b57ab0, 00b4f020,
    /// 00a33960): standard, special, class and unique perks. The class and unique ones were missing here, so a script's
    /// GiveHeroSkill of e.g. PERK_HOLY_CHARGE went to the hero's skills and their tooltip listed "abilities".
    /// </summary>
    public bool IsPerk => SkillType.Length > 0 && SkillType != "SKILLTYPE_SKILL";
}

/// <summary>One member of an artifact set (DefaultStats ArtifactSets/Sets/Item/Artifacts).</summary>
public sealed record ArtifactSetMember(string Artifact, bool CombinesAtPuton, bool CombinesAtBackpack);

/// <summary>
/// An artifact set record (DefaultStats ArtifactSets/Sets/Item; the exe's set manager entries, 0x50 bytes: +8 members,
/// +0x14 name, +0x20 description, +0x2c combined descriptions, +0x38 hero class bonus descriptions, +0x44 icons).
/// </summary>
public sealed class ArtifactSetDef
{
    public string Effect = "";
    public List<ArtifactSetMember> Members = new();
    public string Name = "";
    public string Description = "";
    /// <summary>CombinedDescriptionsFileRefs: item k is the text for k + 1 combined pieces.</summary>
    public List<string> CombinedDescriptions = new();
    /// <summary>CombinedHeroClassBonusesDescs: item k (k + 1 pieces) is shown only to a hero of its class.</summary>
    public List<(string HeroClass, string Text)> ClassBonuses = new();
}

public sealed class ArtifactDef
{
    /// <summary>PresetPrice (artifact record +0x68, serializer 00849900): the duel preset price (00b5de00); 0 = CostOfGold / ArtifactCostDivider.</summary>
    public int PresetPrice;
    public string Id = "";
    /// <summary>In the stock engine's fixed-size table (StockTables): only these take part in random pools.</summary>
    public bool Stock = true;
    public string Name = "";
    public string Description = "";
    public string Type = "";
    public string Slot = "";
    public int CostOfGold;
    public int Attack, Defence, Knowledge, SpellPower, Morale, Luck;

    /// <summary>
    /// The attack / defence the worn artifact adds for a hero of <paramref name="heroTown"/> (H5_Game.exe 00b5a410 copies
    /// the record's HeroStatsModif and passes it to 00b53a50, which adds +4 / +8 to the worn sums +0x48 / +0x4c):
    /// ARTIFACT_EDGE_OF_BALANCE (type 0x5a) swaps the two when the hero's race (vf 0x254 = 00b4c0e0, +0x84) is in group 2
    /// of 0045a0e0 (Dungeon, Necropolis, Inferno, Stronghold): +3 / −1 becomes −1 / +3 (its description: "evil" races).
    /// </summary>
    public (int Attack, int Defence) WornAttackDefence(string heroTown) =>
        Id == "ARTIFACT_EDGE_OF_BALANCE" && heroTown is "TOWN_DUNGEON" or "TOWN_NECROMANCY" or "TOWN_INFERNO" or "TOWN_STRONGHOLD"
            ? (Defence, Attack) : (Attack, Defence);
}

public sealed class HeroClassDef
{
    public string Id = "";
    public string Name = "";
    /// <summary>Level-up probability per attribute: Attack, Defence, SpellPower, Knowledge (sums to 100).</summary>
    public int[] AttributeChances = new int[4];
    public string Town = "";
}

public sealed class WarMachineDef
{
    /// <summary>PresetPrice (SWarMachine +0xd8, serializer 00adebf5): a duel preset's price for owning the machine (00b5dd70).</summary>
    public int PresetPrice;
    public string Id = "";
    public int Shots, Initiative, Health, CombatSize;
    /// <summary>War machine record +0xa4 TimeToCommand (seconds; FUN_004baf50): the machine's turn time in a dynamic battle.</summary>
    public float TimeToCommand;
    /// <summary>Indexed by War Machines mastery 0..4.</summary>
    public int[] Offense = Array.Empty<int>(), Defense = Array.Empty<int>();
    public double[] MinDamageFactor = Array.Empty<double>(), MaxDamageFactor = Array.Empty<double>();
    public Resources Cost = new(0, 0, 0, 0, 0, 0, 0);
    /// <summary>The machine's CreatureVisual xdb (name, icons, character, shot).</summary>
    public string? VisualPath;
}

public sealed record SkillEntry(string SkillId, Mastery Mastery);
public sealed record ArmySlot(string Creature, int Count)
{
    /// <summary>Crafted effects of the creature artifact this stack carries (Artificer), or -1 for none.</summary>
    public int ArtifactEffects { get; init; } = -1;
    /// <summary>The creature artifact the stack carries (army stack +0x2c), or null.</summary>
    public MicroArtifact? MicroArtifact { get; init; }
    /// <summary>The adventure stack object this slot is (its world id, stack +8); 0 = none.</summary>
    public int StackId { get; init; }
}

/// <summary>
/// One entry of a saved tactics arrangement (NWorld::CArmyPlacement bucket entry, 16 bytes): the battlefield cell of
/// the stack's placement record (+0x14 / +0x18: the exe cell of the stack's highest corner, as the first army
/// stands — the other army's x is mirrored on saving, 0045be30), the adventure stack object's world id (stack +8) and
/// its creature at the time (stack +0x1c).
/// </summary>
public sealed class PlacedStack
{
    public int X, Y, StackId;
    public string Creature = "";
}

/// <summary>
/// A bucket of <see cref="PlacedStack"/> entries (CArmyPlacement +0x24, 0x14 bytes each; find-or-create 0045bcd0):
/// keyed by the arena dimension of combat vf 0x44, the army's third Tactics column (army vf 0xe0) and whether the
/// army has a town (army vf 0x14 ≠ 0).
/// </summary>
public sealed class ArmyPlacement
{
    public int Field;
    public bool Wide, Town;
    public List<PlacedStack> Stacks = new();
}

/// <summary>
/// What became of one placement record of an army in a battle (the 0x24-byte slot records of CCombatArmy +0x48):
/// the adventure stack it stands for (0 = a stack split off in tactics, 004dbd70), its creature, the creatures left
/// (0 = dead) and, when the army's placement was saved, the record's cell as <see cref="PlacedStack"/> keeps it
/// (−1 = the stack was not on the field).
/// </summary>
public sealed record StackOutcome(int StackId, string Creature, int Count)
{
    public int PlaceX { get; init; } = -1;
    public int PlaceY { get; init; } = -1;
}

/// <summary>An army's placement records after a battle, in record order, and the key its arrangement was saved under.</summary>
public sealed class ArmyOutcome
{
    public List<StackOutcome> Stacks { get; init; } = new();
    /// <summary>The army's placement was saved at the end of its tactics phase (army vf 0xd8 = 004d93b0).</summary>
    public bool Saved { get; init; }
    public int Field { get; init; }
    public bool Wide { get; init; }
    /// <summary>The side's war machines dead at the end (ids, WAR_MACHINE_*): the finish 004dc920 takes them from the
    /// hero unless a perk keeps them (Adventure.LoseWarMachines).</summary>
    public List<string> LostMachines { get; init; } = new();
}

/// <summary>A hero as defined by an AdvMapHeroShared descriptor (class, base stats, starting skills).</summary>
public sealed class HeroDef
{
    public string Id = "";       // InternalName
    public string SourcePath = "";
    public string Name = "";
    public string Class = "";
    public string Specialization = "";
    public string SpecializationName = "";
    public string SpecializationDescription = "";
    public string Town = "";
    public SkillEntry? PrimarySkill;
    public int Attack, Defence, SpellPower, Knowledge;
    public List<SkillEntry> Skills = new();
    public List<string> Perks = new();
    public List<string> Spells = new();
    public bool Ballista, FirstAidTent, AmmoCart;
    /// <summary>Editable FavoriteEnemies of the shared hero (e.g. Diraya: CREATURE_FAMILIAR).</summary>
    public List<string> FavoriteEnemies = new();
    /// <summary>Editable TalismanLevel (SAdvMapHeroEditable +0x60, reader 00a08b50).</summary>
    public int TalismanLevel;
}

/// <summary>A configured hero placed on a map (duel presets use these): overrides the shared hero.</summary>
public sealed class HeroInstance
{
    public string SourcePath = "";
    public string DisplayName = "";
    /// <summary>The map hero's own biography text when its OverrideMask has bit 2 (009a9c40), else null (the shared hero's).</summary>
    public string? Biography;
    public HeroDef? Shared;
    public int Experience;
    public int Level;
    public List<ArmySlot> Army = new();
    /// <summary>World ids (docs/rules/WORLD_IDS.md): the CCreatures one army pass 009aa440 makes — raw armySlots k &lt; 7 with
    /// a creature and a count &gt; 0 (-1: not read from a map).</summary>
    public int ExeArmyCreatures = -1;
    public List<string> Artifacts = new();
    public List<string> FavoriteEnemies = new();
    public int Attack, Defence, SpellPower, Knowledge;
    public List<SkillEntry> Skills = new();
    public List<string> Perks = new();
    public List<string> Spells = new();
    public bool Ballista, FirstAidTent, AmmoCart;
    /// <summary>The record's OverrideMask (AdvMapHero +0x114) and its own Editable's war machines (+0xb0 +0x50..+0x52), as
    /// read before any fallback to the shared hero (009aa5a0 picks between them and the shared's by mask bit 0x10).</summary>
    public int OverrideMask;
    public bool EditableBallista, EditableFirstAidTent, EditableAmmoCart;
    /// <summary>
    /// Editable TalismanLevel (SAdvMapHeroEditable +0x60, reader 00a08b50); on a map hero combined with the shared hero's
    /// by the map loader (009a9cf0).
    /// </summary>
    public int TalismanLevel;
    /// <summary>Current spell points the hero brings into battle; negative = full (duels, presets).</summary>
    public int Mana = -1;
    /// <summary>Next-battle bonuses (the adventure hero's struct returned by vfunc 0x330): luck, morale, attack, defence,
    /// hit points percent, initiative, speed. Morale and luck are applied by the adventure hand-off itself.</summary>
    public int[] BattleBonus = new int[7];
    /// <summary>
    /// The worn wands' book entries (artifact with a charge object, FUN_00a34490): spell and charges left, in worn order.
    /// Cast for a charge instead of mana (CCombatHero vf 0x220 / 0x224 = 00bc0030 / 00bbf610).
    /// </summary>
    public List<SpellCharge> Wands = new();
    /// <summary>
    /// The adventure hero's book (+0x1e0, read by the combat hero through vf 0x248 = FUN_00bc1fa0 → CHero vf 0xcc =
    /// FUN_00b5aa20): every entry {artifact, spell, sources} — known, perk-sourced and worn-artifact ones, wands included —
    /// as the adventure keeps it. Null when no adventure hero stands behind the instance (duels, presets): the combat
    /// then derives the mass / empowered versions itself.
    /// </summary>
    public List<BookEntry>? Book;
    public string Class => Shared?.Class ?? "";
    public string Town => Shared?.Town ?? "";
}

/// <summary>A hero book entry (+0x1e0): its spell, the worn artifact it comes from (none for a learned entry) and its sources (perks).</summary>
public sealed class BookEntry
{
    public string Spell = "";
    public string? Artifact;
    public List<string> Sources = new();
}

/// <summary>A wand book entry: its spell and the charges of its charge object (+0x20).</summary>
public sealed class SpellCharge
{
    public string Spell = "";
    public int Charges;
}

public sealed class DuelPreset
{
    public int Index;
    public string Name = "";
    public HeroInstance Hero = new();
    /// <summary>The AdvMapHero's own PresetPrice. The exe's preset price (009ab5e0) does not read it: the preset record
    /// (filled by 009ab2c0) holds no copy of it; see <see cref="DuelPresetPrice"/>.</summary>
    public int PresetPrice;
    /// <summary>The record's own Editable skills, without the class's primary skill that the hero instance adds (009ab2c0
    /// copies Editable as it is; 009ab440 counts these masteries).</summary>
    public List<SkillEntry> EditableSkills = new();
    /// <summary>The record's Editable perkIDs as they are (+0x5c), empty items as HERO_SKILL_NONE (enum 0): 00b5e3c0 walks every entry.</summary>
    public List<string> EditablePerks = new();
    /// <summary>The AdvMapHero's PrimarySkillMastery (+0x118, record +0x8c).</summary>
    public Mastery PrimarySkillMastery;
}
