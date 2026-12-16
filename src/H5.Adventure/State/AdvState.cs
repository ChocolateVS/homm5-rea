using H5.Adventure.Engine;
using System.Text.Json;
using System.Text.Json.Serialization;
using H5.Adventure.Map;
using H5.Combat;
using H5.Core.Data;

namespace H5.Adventure.State;

// Mutable, fully serialisable adventure game state. Static map data (terrain,
// object definitions) is NOT copied here: objects are referenced by their map
// index so a state + the map file reproduce the game exactly.

/// <summary>Resource vector in the original order: Wood, Ore, Mercury, Crystal, Sulfur, Gem, Gold.</summary>
public sealed class Purse
{
    public const int Wood = 0, Ore = 1, Mercury = 2, Crystal = 3, Sulfur = 4, Gem = 5, Gold = 6;
    public static readonly string[] Names = { "Wood", "Ore", "Mercury", "Crystal", "Sulfur", "Gem", "Gold" };

    public int[] R = new int[7];

    public Purse() { }
    public Purse(Resources r) => R = new[] { r.Wood, r.Ore, r.Mercury, r.Crystal, r.Sulfur, r.Gem, r.Gold };

    public int this[int i] { get => R[i]; set => R[i] = value; }
    public bool CanAfford(Resources c) => R[0] >= c.Wood && R[1] >= c.Ore && R[2] >= c.Mercury && R[3] >= c.Crystal && R[4] >= c.Sulfur && R[5] >= c.Gem && R[6] >= c.Gold;
    public void Add(Resources c, int mul = 1)
    {
        R[0] += c.Wood * mul; R[1] += c.Ore * mul; R[2] += c.Mercury * mul; R[3] += c.Crystal * mul;
        R[4] += c.Sulfur * mul; R[5] += c.Gem * mul; R[6] += c.Gold * mul;
    }
    public static Resources Scale(Resources c, int mul) =>
        new(c.Wood * mul, c.Ore * mul, c.Mercury * mul, c.Crystal * mul, c.Sulfur * mul, c.Gem * mul, c.Gold * mul);
    public override string ToString() => string.Join(" ", R.Select((v, i) => $"{Names[i]}={v}"));
}

/// <summary>A creature stack in an army or garrison (7 slots, nulls allowed).</summary>
public sealed class Stack
{
    public string Creature = "";
    public int Count;
    /// <summary>The Academy creature artifact the stack carries (army stack +0x2c), or null.</summary>
    public MicroArtifact? Artifact;
    /// <summary>
    /// The stack object's identity: the exe's world id (stack +8, given by the world registry 00450480 from the stack
    /// constructor 004bd2f0), which the saved tactics arrangement matches (0045a650). 0 = not registered yet: the
    /// engine numbers every army stack from <see cref="AdvState.NextStackId"/> after each command. The object — and so
    /// the id — stays through a count change (004bad00 / 004ba8f0), an upgrade (004bb660 writes +0x1c), a slot exchange
    /// (00431d10) and a move into another army (army vf 0xc = 00c66f80 on an empty slot); a split-off part (004bd580),
    /// a hire and every other creation (004bd4d0) is a new object; a stack merged into another (004bcad0) is gone and
    /// the receiving one stays.
    /// </summary>
    public int Id;
    public Stack() { }
    public Stack(string creature, int count) { Creature = creature; Count = count; }
    /// <summary>The same stack object as a battle sees it: creature, count, artifact and identity.</summary>
    public Stack Snapshot() => new(Creature, Count) { Artifact = Artifact, Id = Id };
    public override string ToString() => $"{Count} {Creature}";
}

public static class Army
{
    public const int Slots = 7;
    public static Stack?[] Empty() => new Stack?[Slots];
    public static IEnumerable<Stack> Live(this Stack?[] a) => a.Where(s => s is { Count: > 0 })!;
    public static int StackCount(this Stack?[] a) => a.Count(s => s is { Count: > 0 });

    /// <summary>Adds creatures, merging into an existing stack of the same type. Returns false if no slot is free.</summary>
    public static bool TryAdd(this Stack?[] a, string creature, int count) => a.AddStack(new Stack(creature, count));

    /// <summary>
    /// The army's add (IArmy vf 0xc = 00c66f80(stack, −1)): the first slot holding the same creature (0045b170 →
    /// 0045b0e0) takes the creatures (004bcad0: the stack already there stays, the added object is dropped), else the stack object itself goes into the first empty slot
    /// (0045a290). False when there is neither.
    /// </summary>
    public static bool AddStack(this Stack?[] a, Stack s)
    {
        for (int i = 0; i < a.Length; i++)
            if (a[i] is { Count: > 0 } t && t.Creature == s.Creature)
            {
                if (ReferenceEquals(t, s)) return true;
                t.Count += s.Count;
                return true;
            }
        for (int i = 0; i < a.Length; i++)
            if (a[i] is not { Count: > 0 }) { a[i] = s; return true; }
        return false;
    }

    public static List<ArmySlot> ToSlots(this Stack?[] a) => a.Live().Select(s => new ArmySlot(s.Creature, s.Count) { MicroArtifact = s.Artifact, StackId = s.Id }).ToList();
}

public sealed class PlayerState
{
    public int Index;
    public int Team;
    public string Race = "";
    public string Colour = "";
    public bool Human;
    public bool Alive = true;
    /// <summary>The player surrendered (player +0x248, set only by vf 0x80 = 004fb800, the hot-seat Surrender; vf 0x74 = 00500ca0).</summary>
    public bool Surrendered;
    public Purse Purse = new();
    /// <summary>The player's main town set at the new game (CPlayer +0x1f0, <c>Adventure.SetMainTowns</c>): the start town
    /// 00c9f7b0 drew, else the first town of the player's list; −2 none; −1 a save from before it was kept.</summary>
    public int DrawnStartTown = -1;
    /// <summary>Explored tiles per floor (bit per tile, row-major).</summary>
    public List<bool[]> Explored = new();
    /// <summary>Hero definition ids offered in this player's taverns this week (2 slots).</summary>
    public string?[] Tavern = new string?[2];
    /// <summary>
    /// Per tavern slot: the army the offered hero got when he entered the slot (004fd600: hero vfunc 0x1f0 right after
    /// the pool draw; full from the weekly / initial refill 00990550, one tier-1 creature from the daily refill of an
    /// emptied slot 009949d0). A hired new hero brings it; a fled / surrendered hero carries his own army instead.
    /// </summary>
    public Stack?[][] TavernArmy = { Army.Empty(), Army.Empty() };
    /// <summary>
    /// Saves written before the slot armies (until a2208e4f) hold a "TavernFullArmy" flag per slot instead: loading
    /// one gives the offered heroes their army then (AdvStateCompat, Adventure.UpgradeLegacyTavernArmies). Never written.
    /// </summary>
    [JsonPropertyName("TavernFullArmy"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool[]? LegacyTavernFullArmy
    {
        get => null;
        set { if (value != null) AdvStateCompat.NoteTavernFullArmy(this, value); }
    }
    /// <summary>
    /// Saves written before the objectives system (until 6aaa5727) count the days since the player lost his last town
    /// here (-1 while he owns one): loading one starts the CAPTURE_ANY_TOWN_IN_WEEK timer that many days back
    /// (AdvStateCompat, Adventure.UpgradeLegacyDaysWithoutTown). Never written.
    /// </summary>
    [JsonPropertyName("DaysWithoutTown"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyDaysWithoutTown
    {
        get => null;
        set { if (value is >= 0) AdvStateCompat.NoteDaysWithoutTown(this, value.Value); }
    }
    /// <summary>Objects already visited by any hero of this player (e.g. Eye/Hut of Magi reveals, Keymaster tents).</summary>
    public HashSet<int> VisitedObjects = new();
    /// <summary>
    /// The puzzle's own visit count for this player (CPuzzleMap +0x28 array, raised by 00a7f880) once it differs from the
    /// obelisks visited: null while every obelisk visit was counted (the count is then derived from <see cref="VisitedObjects"/>);
    /// set when a visit is marked but not counted (no live Tear of Asha, 00b0535d), so the pieces stay frozen there.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PuzzleVisits;
    /// <summary>
    /// CPlayer +0x138: the Cartographer maps bought, bit 1 land, 2 sea, 3 underground (set by vf 0x120 = 004fbaf0, read by
    /// vf 0x11c = 004fb700); written only once set, so games without a purchase hash as before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int CartographerMaps;
    /// <summary>
    /// CPlayer +0x66c: allies (player indexes) this player's shared reveals don't open — filled from the map's
    /// DenyFogOfWarForAllies at the start (00c9fa80 → vf 0x228(id, 0)) and by AllowOpenFogOfWarForAlly (vf 0x228 =
    /// 004fd550: allow removes, deny adds once); read by vf 0x22c = 004fbee0. Written only when set, so games without
    /// one hash as before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? FogDeniedAllies;
    public HashSet<int> Keys = new();
    /// <summary>The chosen campaign bonus: CPlayer +0x694 (interface +0x678), set by vf 0x230 = 00500e70 with the 1-based
    /// position among the offered bonuses (006b29d0 → 0042bcb0), read by vf 0x234 = 00500e90
    /// (GetPlayerSelectedCampaignBonusIndex, 005d2830, returned as is); -1 at creation (004ff2a0 / 00500860).</summary>
    public int CampaignBonus = -1;

    // ---- map-script AI directives (CPlayerAIInformation; set by the AI natives, see AdvApi.Ai.cs) ----
    /// <summary>SetAIPlayerAttractor: object priorities for all this AI player's heroes (vf 0x1e4/0x1e8).</summary>
    public List<AiAttractor> AiAttractors = new();
    /// <summary>The object list of this player's CStrategicGoals at group +0x28 (world vf 0x130 → objectives interface vf 0x10 =
    /// 00affeb0 → CStrategicGoalsTable vf 8 = 00c21400 → CStrategicGoalsGroup vf 0x3c = 00ce6760; membership vf 0 = 00c21480):
    /// hero ids, filled once by the objectives system's init (00aff210 → 00afeb40) from the player's primary HERO_MUST_SURVIVE
    /// objectives (condition vf 0x1c = 00b41a90: the heroes the condition found at creation).</summary>
    public List<int> GoalHeroes = new();
    /// <summary>DenyAIHeroesFlee: enemy hero names ("" = any enemy) this player's AI heroes never flee from.</summary>
    public List<string> AiNoFleeFrom = new();
    /// <summary>EnableAIHeroHiring(…, false): towns (map object index) whose tavern the AI does not hire from.</summary>
    public List<int> AiHiringDisabledTowns = new();
    /// <summary>AllowHeroHiringByRaceForAI / AllowHiringOfHeroForAI (AI info +0x13c).</summary>
    public HeroFilter AiHireFilter = new();
    /// <summary>
    /// The AI information's list of strong heroes that left the player (CPlayerAIInformation +0x128..+0x130, at most two,
    /// hero definition ids; filled by vf 0x80 = 00c288a0 from 004fc7f0, emptied of a hero who joins by vf 0x8c from
    /// 004fea50, read by the hire score 0086aa50 through vf 0x88 = 00c28230). Null when empty, so it is written only
    /// once used.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? AiNoticeHeroes;
    /// <summary>AllowPlayerTavernRace / AllowPlayerTavernHero: heroes generated in this player's taverns (player +0x644).</summary>
    public HeroFilter TavernFilter = new();
    /// <summary>SetPlayerHeroesCountNotForHire (player +0x610): hiring allowed while heroes &lt; max − this.</summary>
    public int HeroesNotForHire;
    /// <summary>DoNotGiveTurnToPlayerAIIfNoTownsAndActiveHeroes: without towns the AI only gets a turn while one of its heroes is AI-enabled.</summary>
    public bool AiNoTurnWithoutTownsAndActiveHeroes;
    /// <summary>
    /// The AI's resource weights and average resource value (CPlayerAIInformation +0x40 / +0x4c, set at each AI day start by
    /// CSetPlayerAIDemandInfoCmd from FUN_00a325b0); null until the player's first AI turn (weights 1.0).
    /// </summary>
    public double[]? AiMoneyValues;
    public double? AiMoneyAverage;
    /// <summary>The demand and supply of the same pass (CPlayerAIInformation +0x8 / +0x24, zero until then): the market trade reads supply − demand.</summary>
    public int[]? AiDemand, AiSupply;
    /// <summary>This player's record of the mission results logger (CMissionResultsLogger, world +0x170; 0x5c bytes per player 1..8).</summary>
    public MissionRecord Mission = new();
}

/// <summary>
/// A player's record of the mission results logger (CMissionResultsLogger, ctor 00877f70): only the counters whose
/// sources are traced are kept (see AUDIT_ADVENTURE, Mission end window).
/// </summary>
public sealed class MissionRecord
{
    /// <summary>+0x1c: towns this player took (logger vf 0x34 = 00877780, from the town owner change 00cd5400).</summary>
    public int TownsOccupied;
    /// <summary>+0x20: towns taken from this player (same event, the old owner).</summary>
    public int TownsLost;
    /// <summary>+0x24 / +0x28 / +0x2c: battles fought / won / lost (logger vf 0x18 = 00877570, raised by the combat end 00af6680).</summary>
    public int BattlesFought, BattlesWon, BattlesLost;
    /// <summary>+0x34: enemy heroes this player's hero beat (logger vf 0x28 = 00877680: hero death 004fe5b0, flee 004fe770, surrender 004fe890).</summary>
    public int HeroesKilled;
    /// <summary>+0x30: this player's heroes that went to the tavern (logger vf 0x2c = 00877700 from 00b52cd0: flee / surrender).</summary>
    public int HeroesLost;
    /// <summary>+0x3c: the artifacts of the player's heroes at the map start (vf 0x8 = 00877d40 → 00877500) plus one per artifact a hero gained (vf 0x38 = 00877810, hero 00b4b610).</summary>
    public int Artifacts;
    /// <summary>+0x38: the creatures at the map start (vf 0x8 → 00877bf0) plus every count logged by vf 0x1c (00877610).</summary>
    public int Creatures;
    /// <summary>+0: the sum of every purse change made through player vf 0xdc (004fc3e0) whose delta has no negative component (logger vf 0x3c = 00877890).</summary>
    public int[] Resources = new int[7];
}

/// <summary>An AI attractor entry {object, priority -1..2} (exe list of {objId, priority}, FUN_00b4e880).</summary>
public sealed class AiAttractor
{
    /// <summary>Script name of the object (map object or hero).</summary>
    public string Object = "";
    public int Priority;

    /// <summary>FUN_00b4e880: an existing entry is overwritten (priority ≠ 0) or removed (0); a new one is appended.</summary>
    public static void Set(List<AiAttractor> list, string obj, int priority)
    {
        int i = list.FindIndex(a => a.Object == obj);
        if (i >= 0)
        {
            if (priority != 0) list[i].Priority = priority;
            else list.RemoveAt(i);
            return;
        }
        list.Add(new AiAttractor { Object = obj, Priority = priority });
    }

    /// <summary>FUN_00b4d5c0: the entry's priority, 0 when there is none.</summary>
    public static int Get(List<AiAttractor> list, string obj) => list.Find(a => a.Object == obj)?.Priority ?? 0;
}

/// <summary>
/// CHeroesFilter: hero races (TOWN_*) denied, hero script names explicitly allowed (override the race
/// rule) and explicitly denied. Check FUN_00c069d0; mutators FUN_00c06b20/c06a60 (races) and
/// FUN_00c06be0/c06b50 (names). Lists keep the exe's order and duplicates.
/// </summary>
public sealed class HeroFilter
{
    public static readonly string[] Races =
        { "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_ACADEMY", "TOWN_DUNGEON", "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_FORTRESS", "TOWN_STRONGHOLD" };

    public List<string> DeniedRaces = new();
    public List<string> AllowedHeroes = new();
    public List<string> DeniedHeroes = new();

    /// <summary>FUN_00c069d0: a denied name is rejected; a denied race is rejected unless the name is allowed.</summary>
    public bool Accepts(string hero, string race) =>
        !DeniedHeroes.Contains(hero) && (!DeniedRaces.Contains(race) || AllowedHeroes.Contains(hero));

    /// <summary>FUN_00c06b20: deny adds the race when absent, allow removes it.</summary>
    public void SetRace(string race, bool allow)
    {
        if (allow) DeniedRaces.Remove(race);
        else if (!DeniedRaces.Contains(race)) DeniedRaces.Add(race);
    }

    /// <summary>FUN_00c06a60: allow clears the race list, deny appends every race.</summary>
    public void SetAllRaces(bool allow)
    {
        if (allow) DeniedRaces.Clear();
        else DeniedRaces.AddRange(Races);
    }

    /// <summary>FUN_00c06be0: deny → into the denied list, out of the allowed one; allow → the reverse.</summary>
    public void SetHero(string hero, bool allow)
    {
        var (to, from) = allow ? (AllowedHeroes, DeniedHeroes) : (DeniedHeroes, AllowedHeroes);
        from.Remove(hero);
        if (!to.Contains(hero)) to.Add(hero);
    }

    /// <summary>FUN_00c06b50: the hero follows the race rule again.</summary>
    public void ClearHero(string hero)
    {
        DeniedHeroes.Remove(hero);
        AllowedHeroes.Remove(hero);
    }
}

public sealed class HeroState
{
    public int Id;
    public string DefId = "";
    public string Name = "";
    /// <summary>
    /// The biography text (hero +0x78, read by IHero vf 0x26c = 00b4d4d0 for the hero screen's "biography" value,
    /// 006c1890) when it is not the shared hero's: a map hero whose OverrideMask has bit 2 takes the map hero's Editable
    /// BiographyFileRef (SFLB_CombineEditablesStep 009a9c40; 009aa5f0 reads the combined Editable +0x10). Null: the shared
    /// hero's Editable BiographyFileRef.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Biography;
    public int Owner = -1;
    public Tile Pos;
    public string Class = "";
    public string Town = "";
    public string Specialization = "";
    public int Level = 1;
    public long Experience;
    public int Attack, Defence, SpellPower, Knowledge;
    /// <summary>The computer player's role of the hero (hero vf 0x2bc, +0x21c through its AI interface; set with the
    /// partner by vf 0x2c4 = 00b5ada0): 0 none yet (a freelancer), else AI.HeroRole.</summary>
    public int AiRole;
    /// <summary>The role's partner hero id (hero vf 0x2c0, +0x220), −1 none.</summary>
    public int AiPartner = -1;
    /// <summary>The script's role mode of the hero (SetHeroRoleMode 005e7260 → hero vf 0x2d0, read by vf 0x2d4): 0 free;
    /// 1 or 2 keep it out of the computer player's role spread with role 0 (00868a40); 2 also bars every army exchange
    /// with it (hero meetings 00c5ad90, the garrison hero of a town stay 009c4710).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int AiRoleMode;
    public List<SkillEntry> Skills = new();
    public List<string> Perks = new();
    public List<string> Spells = new();
    /// <summary>
    /// Spells of <see cref="Spells"/> that are only book entries with sources (hero +0x1e0 entry +0x8 list: the perk
    /// that granted them, FUN_00b545a0 with a source), not in the known list (+0x204). A plain learn drops the entry
    /// from here (its sources are then not kept).
    /// </summary>
    public Dictionary<string, List<string>> SpellSources = new();
    /// <summary>
    /// Book spells the hero may not cast (hero +0x2d8 list, checked by the can-cast test FUN_00b4c430): the script custom
    /// abilities SPELL_ABILITY_CUSTOM1..4 set to CUSTOM_ABILITY_DISABLED by ControlHeroCustomAbility (FUN_00b56970).
    /// </summary>
    public List<string> DisabledSpells = new();
    /// <summary>Talisman of Adventure level (hero +0x230; vf 0x300 / setter 0x304 = FUN_00b4ce30), Walker's Hut.</summary>
    public int TalismanLevel;
    /// <summary>The spell book's bookmark the hero keeps between openings (hero +0xbc, interface +0xa0: 0 from the
    /// constructor 00b58950, read by IHero vf 0x238 = 00b4d480, set by vf 0x120 = 00b5aa40 through CSetHeroPageCmd).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int SpellBookmark;
    /// <summary>The book's first-spell index per bookmark (hero +0xc0, interface +0xa4; empty from the constructor, set by
    /// vf 0x124 = 00b5ad40). Null: empty.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? SpellBookFirst;
    public List<string> Artifacts = new();
    /// <summary>
    /// The backpack (hero +0x200, the bag container FUN_00ca8360 / 00ca83f0 / 00ca84f0): two rows of at least
    /// <see cref="Engine.Adventure.BagRowMin"/> entries, null = an empty entry. The hero screen shows five columns of
    /// each row (Slot_1..5 = row 0, Slot_6..10 = row 1). Change it only through the Adventure bag helpers.
    /// </summary>
    public List<List<string?>> Bag = NewBag();
    public static List<List<string?>> NewBag() => new() { new() { null, null, null, null, null }, new() { null, null, null, null, null } };
    /// <summary>Carried but not worn, row 0 then row 1 (read-only view of <see cref="Bag"/>); worn ones are <see cref="Artifacts"/>.</summary>
    [JsonIgnore] public IReadOnlyList<string> Backpack => Bag.SelectMany(r => r).OfType<string>().ToList();
    /// <summary>Artifacts given with GiveArtefact(hero, id, 1): CArtifact +0x24 = 0, they cannot pass to another hero (006c9490).</summary>
    public List<string> BoundArtifacts = new();
    /// <summary>
    /// Saves written before the two-row bag (until 882d81e) hold a flat "Backpack" list: loading one puts each artifact
    /// in the bag in order the way the exe adds a carried artifact (FUN_00ca8360, <see cref="Engine.Adventure.BagAdd"/>).
    /// Never written.
    /// </summary>
    [JsonPropertyName("Backpack"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? LegacyBackpack
    {
        get => null;
        set { if (value != null) foreach (var a in value) Engine.Adventure.BagAdd(this, a); }
    }
    /// <summary>
    /// The paper doll keeps fixed positions (worn vector, 00ca7c50): when the only ring worn sits at Ring_2 (Ring_1 was
    /// emptied), this names it; ignored unless it is the one ring in <see cref="Artifacts"/>.
    /// </summary>
    public string? RingOnSecond;
    /// <summary>
    /// Per-instance data of the carried WAND_OF_X / SCROLL_OF_SPELL_X / ARTIFACT_RUNE_OF_FLAME (artifact +0x20 spell,
    /// +0x1c charge object), matched by order: the k-th worn (backpack) occurrence of a type in <see cref="Artifacts"/>
    /// (<see cref="Backpack"/>) is the k-th instance of that type with the same <see cref="ArtifactInstance.Worn"/>.
    /// </summary>
    public List<ArtifactInstance> ArtifactInstances = new();
    /// <summary>
    /// The worn artifacts whose effects are on (FUN_00b5a410): a change of <see cref="Artifacts"/> against this list is
    /// an artifact going on / off, after which the book is re-derived (FUN_00b53b10).
    /// </summary>
    public List<string>? ArtifactsOn;
    /// <summary>
    /// The creature-artifact bag (hero vf 0xb4, built by FUN_00c0b580): two rows of at least five entries; null = empty
    /// entry (the exe's entry byte 1). See Adventure.ArcaneForge.
    /// </summary>
    public List<List<MicroArtifact?>> MicroBag = NewMicroBag();
    public static List<List<MicroArtifact?>> NewMicroBag() => new() { new() { null, null, null, null, null }, new() { null, null, null, null, null } };
    public Stack?[] Army = State.Army.Empty();
    /// <summary>
    /// CHero +0x19c: the hero's saved tactics arrangements (NWorld::CArmyPlacement, army owner vf 0x1c = 004f8c10),
    /// one bucket per battlefield key; written at the end of his army's placement (0045be30), read at the next battle (0045a9d0).
    /// </summary>
    public List<ArmyPlacement> Placements = new();
    public bool Ballista, FirstAidTent, AmmoCart;
    public int Mana, MovePoints, MaxMovePoints;
    public bool InBoat;
    /// <summary>The boat (<see cref="AdvState.Boats"/>) the hero is sailing, -1 on land.</summary>
    public int BoatId = -1;
    /// <summary>
    /// The hero's stored walk path (CAdvMapMovable's path vector, IAdvMapMovable vf 0x18 = 008dd910 sets it, vf 0x1c =
    /// 008e42c0 reads it): set by <see cref="Engine.SetWalkPathCmd"/> (CSetWalkPathCmd 004308f0) when a route is plotted,
    /// walked by Space (006049d0), kept after a move that ends short, saved with the game. Hero's tile first; null: none.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<Tile>? WalkPath;
    /// <summary>
    /// The teleport held back while the hero deals with a monster on the exit (IAdvMapMovable vf 0x80 = 008d9da0 stores
    /// it, one at a time; vf 0x84 = 008d9df0 runs it): see <c>Adventure.Teleport</c>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PendingTeleport? PendingTeleport;
    /// <summary>Town the hero is currently visiting or garrisoned in (its <see cref="TownState.Object"/>: a map object index, or the key ≤ −2 of a town on no floor), -1 if none.</summary>
    public int InTown = -1;
    public bool Garrisoned;
    /// <summary>
    /// The heroes pool's own hero object, not in play yet (the pool build 00ce8220 creates one per pool hero with
    /// 009aafa0 and the game start 0041ecd0 names it): ours builds it when a script first names the hero
    /// (Adventure.ScriptPoolHero) — not alive, no owner — and the same object enters play (HeroFromDef).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PoolHeld;
    /// <summary>The Sanctuary (map object index) holding the hero (CAdvMapSanctuary +0xd8, hero vf 0x21c), null outside:
    /// placed on its spot, hidden, not to be met or attacked, released when he moves on (00b49ee0 / 00b4a070).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? InSanctuary;
    /// <summary>The map garrison (map object index) holding the hero (CAdvMapGarrison holder +0x10 at +0x118, hero vf 0x21c),
    /// null outside: entered by stepping onto its empty cell, left by stepping off (00ca4870 / 00ca4910); he stays on the
    /// map, met or attacked there, guarding only his own cell.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? InGarrison;
    /// <summary>The hero's place in his player's hero list (player +0x34, vf 0xc0) when he re-joined a player after his
    /// state slot was made (a returning hire, a script owner change or deployment): see <see cref="Engine.Adventure.PlayerHeroList"/>;
    /// 0 for a hero whose join appended him to the state's list.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long ListKey;
    /// <summary>Morale/luck bonuses that last until the next battle: the exe's next-battle bonus struct (hero vfunc 0x200
    /// adds, 0x330 reads in combat), filled by the visit dispatch 00b02740 (FUN_00af9a10) and cases 0x76 / 0x77.</summary>
    public int NextBattleMorale, NextBattleLuck;
    /// <summary>The rest of the exe's next-battle bonus struct (hero vfunc 0x200 adds, 0x330 reads in combat): creature
    /// attack, defence, hit points percent, initiative, speed (Mother Earth Shrine, Fortuitous Sanctuary, GiveHeroBattleBonus).</summary>
    public int NextBattleAttack, NextBattleDefence, NextBattleHitPoints, NextBattleInitiative, NextBattleSpeed;
    /// <summary>Permanent morale/luck changes made by map scripts (ChangeHeroStat STAT_MORALE/STAT_LUCK).</summary>
    public int ScriptMorale, ScriptLuck;
    /// <summary>Objects that may be visited once per hero (Mercenary Camp, Dolmen…).</summary>
    public HashSet<int> VisitedOnce = new();
    /// <summary>Objects visited this week / today (Stables, Eldritch Well…), cleared by the turn cycle.</summary>
    public HashSet<int> VisitedWeek = new(), VisitedDay = new();
    /// <summary>Movement bonus objects visited since the last battle (Oasis, Fountain of Youth, Tattered Flag).</summary>
    public HashSet<int> VisitedSinceBattle = new();
    /// <summary>Stables bonus active for the rest of the week.</summary>
    public bool StablesThisWeek;
    /// <summary>Drank from an Eldritch Well today (hero +0x174, any well; cleared by the new-day handler 00b50470).</summary>
    public bool DrankFromWellToday;
    /// <summary>Pending level-up choices; resolved one at a time with ChooseLevelUpCmd.</summary>
    public List<LevelUpOffer> PendingLevelUps = new();
    /// <summary>Memory Mentor: skill points forgotten and not yet relearned (hero +0x2a4) and the current relearn offer.</summary>
    public int UnlearnedPoints;
    /// <summary>Primary stats granted by Enlightenment (HERO_SKILL_LEARNING), in order (exe hero +0x2b0 list).</summary>
    public List<string> LearningStats = new();
    /// <summary>One-time perk rewards already claimed (exe flags +0x2a8..+0x2ab, +0x2bc: Graduate, Academy Award, …).</summary>
    public HashSet<string> PerkRewardsClaimed = new();
    public LevelUpOffer? RelearnOffer;
    public bool Alive = true;
    /// <summary>
    /// Left a battle alive and waits in its player's tavern (not Alive): 1 fled (or dismissed, kept for a rehire: 004fe5b0), 2 surrendered (hero +0x22e, set by
    /// vf 0x1dc 00b52e50, cleared by vf 0x1d8 on flight and vf 0x1ec on hire); 0 otherwise.
    /// </summary>
    public int Retreat;
    /// <summary>
    /// Hero +0x200 (vf 0x1e0 reads it through the interface at +0x1c, where it is +0x1e4): set by 00b52cd0, which the flee
    /// (vf 0x1d8 = 00b52e00) and surrender (vf 0x1dc = 00b52e50) handlers call; cleared by vf 0x1e4 (00b4bf80) for the heroes
    /// in the tavern slots of a player getting the turn (GiveTurnToNextPlayers 00998060) and by the ctor. While set, the
    /// weekly release (004fd6b0) keeps the hero in his slot.
    /// </summary>
    public bool TavernHold;
    /// <summary>EnableHeroAI (CHero AI settings +0): an AI player's hero the AI moves; false leaves it to scripts.</summary>
    public bool AiEnabled = true;
    /// <summary>
    /// MoveHero on an AI hero (script 005cef50 → command vtable 00e0e324, execute 0042bb10): the cell written into the
    /// hero's AI record target (vf 0x2ac copy, +4, vf 0x2b0) — the record the AI's remembered-target walk reads (0086b400 →
    /// 00868f70). Held here until the AI takes it into its remembered target at the hero's next step.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Tile? AiMoveTarget;
    /// <summary>
    /// CHero +0x2a8 (setter vf 0x364 = 0x00b4c9a0, getter vf 0x368 = 0x00b5ac50): MakeHeroNecromancer's level 0..4,
    /// used as the necromancy level when the hero has no Necromancy mastery (FUN_00c25ff0 / FUN_00c26040).
    /// </summary>
    public int ScriptNecromancyLevel;
    /// <summary>CHero +0x218 (setter vf 0xb0 = 0x00b4b740, getter vf 0xac = 0x00b5aa00): SetHeroLootable.</summary>
    public bool Lootable = true;
    /// <summary>SetAIHeroAttractor (settings +0x14): per-hero object priorities, checked before the player's.</summary>
    public List<AiAttractor> AiAttractors = new();
    /// <summary>DenyAIHeroFlee (settings +0x20): enemy hero names ("" = any enemy) this AI hero never flees from.</summary>
    public List<string> AiNoFleeFrom = new();
    /// <summary>SetAIHeroFleeControl (settings +0x2c): ignore the player's DenyAIHeroesFlee list.</summary>
    public bool AiFleeControl;
    /// <summary>
    /// Favoured enemies (IAvenger, hero vtable +0x25c → CAvenger +0xc list): base creatures; "" = an empty slot
    /// left by the list check (009a8d30 clears entries in place).
    /// </summary>
    public List<string> FavoriteEnemies = new();
    /// <summary>Creatures killed by the hero's battles (hero kill counter, hero vtable +0x60 → +0x1fc): id → count.</summary>
    public Dictionary<string, int> Kills = new();


    public Mastery MasteryOf(string skill) => Skills.FirstOrDefault(s => s.SkillId == skill)?.Mastery ?? Mastery.None;
    public bool HasPerk(string perk) => Perks.Contains(perk);
    public bool HasArtifact(string art) => Artifacts.Contains(art);
    public override string ToString() => $"{Name}#{Id} p{Owner + 1} {Pos} L{Level}";
}

/// <summary>
/// One artifact object's own data (H5_Game.exe artifact set-up FUN_00ca7e40): the spell (+0x20) of a wand, scroll or
/// Rune of Flame; a wand's charge object (+0x1c, 0x38 bytes from FUN_00ca7ce0: +0x1c max, +0x20 current).
/// </summary>
public sealed class ArtifactInstance
{
    public string Artifact = "";
    public bool Worn;
    public string? Spell;
    public int Charges, MaxCharges;
}

/// <summary>The choices offered on a level up (offer 00b52810): up to 2 skills and 2 perks.</summary>
public sealed class LevelUpOffer
{
    public int NewLevel;
    public string Attribute = "";        // the primary stat gained (applied immediately)
    public List<SkillEntry> Skills = new();
    public List<string> Perks = new();
}

public sealed class TownState
{
    /// <summary>Map object index of the town.</summary>
    public int Object;
    public string Name = "";
    public string Type = "";
    public int Owner = -1;
    /// <summary>Day the current owner took the town (exe town economy +0x24, read by FUN_00451d70); −1 = since the start.</summary>
    public int OwnedSinceDay = -1;
    /// <summary>
    /// When the town joined its owner's town list (player +0x98, vf 0xc4): the owner change 00cd5400 removes it from the
    /// old owner's list (vf 0xd0 = 004fdea0, an order-keeping erase) and appends it to the new one's (vf 0xcc = 004feea0),
    /// so a player's list is his starting towns in map order, then the others in the order they joined him. 0 = since
    /// the start; else <see cref="AdvState.TownJoins"/> at the change (absent from a save while 0).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Joined;
    public Tile Pos;
    /// <summary>Built level per building type (TB_*), 0 = not built.</summary>
    public Dictionary<string, int> Built = new();
    /// <summary>Maximum level allowed per building type by the map (BLD_UPG_n).</summary>
    public Dictionary<string, int> MaxLevel = new();
    public bool BuiltToday;
    /// <summary>
    /// Days since the last paid build, capped at the build period (exe CAdvMapTown +0x178 = CTown +0x80): set to the
    /// period at placement (00cd6460), raised by the new day (00cce2b0), cleared by a paid build (00cd4a40).
    /// </summary>
    public int BuildCounter;
    /// <summary>Recruitable creatures per dwelling tier (index 0 = tier 1). Base and upgrades share the pool.</summary>
    public int[] Available = new int[7];
    public Stack?[] Garrison = Army.Empty();
    /// <summary>The garrison as it was (slot stack id and count) when the tavern was last built or removed, and whether a
    /// tavern stood before that change; null = no change seen. The exe stores each garrison stack's morale base (+0x28)
    /// only when a slot is set / added (00cd6270 / 00cd6310 → 00cd04c0), so a tavern change is seen by the garrison's
    /// stacks only after its next slot change (<c>Adventure.GarrisonTavernMorale</c>).</summary>
    public int[]? GarrisonAtTavernChange;
    public bool TavernBeforeChange;
    /// <summary>CTown +0x180: the garrison's saved tactics arrangements (as <see cref="HeroState.Placements"/>), used when no hero leads the defence.</summary>
    public List<ArmyPlacement> Placements = new();
    /// <summary>Mage guild spells per circle (index 0 = level 1).</summary>
    public List<List<string>> MageGuild = new() { new(), new(), new(), new(), new() };
    /// <summary>One more spell per circle offered with the Academy Library (town ability 0x15; exe town +0x1f4 list, filled by FUN_00cd1b40).</summary>
    public List<string> LibrarySpells = new();
    /// <summary>The rune of each circle (Fortress Runic Shrine, abilities 0x20..0x22; town +0x2c4 list, FUN_00ccfd30).</summary>
    public List<string> RuneSpells = new();
    /// <summary>Warcries (Stronghold TB_SPECIAL_1, abilities 0x27..0x29; town +0x2d8 list, FUN_00ccfe90).</summary>
    public List<string> WarcrySpells = new();
    public string? Specialization;
    /// <summary>Haven training points left this week (exe CAdvMapTown +0x2d0, see Adventure.TownSpecials).</summary>
    public int TrainingPoints;
    /// <summary>Dungeon Ritual Pit: hit points sacrificed so far (exe transformer +0x6c).</summary>
    public int SacrificedHitPoints;
    /// <summary>Trade Guild extra resource (CTown +0x1dc, −1 = none) and amount (+0x1e0), drawn by FUN_00cce410.</summary>
    public int TradeGuildResource = -1;
    public int TradeGuildAmount;
    /// <summary>Trade Guild gold bonus (CTown +0x1d8), raised by artifacts bought here (FUN_00cd0190), paid with the income.</summary>
    public int TradeGuildGold;
    /// <summary>BlockTownGarrisonForAI: AI heroes do not exchange creatures with this garrison.</summary>
    public bool AiGarrisonBlocked;
    /// <summary>AllowHeroHiringByRaceInTown / AllowHiringOfHeroInTown (town +0x224), for every player.</summary>
    public HeroFilter HireFilter = new();
    /// <summary>
    /// The town tavern's rumour list (CAdvMapTown +0xcc, 0x1c-byte entries), oldest first: cleared and given one fresh
    /// rumour every week (00cd2720), one more per bought rumour (see Adventure.Rumours).
    /// </summary>
    public List<RumourEntry> Rumours = new();
    /// <summary>
    /// The AdvMapTown record an unplaced town was built from (SiegeTown with a database reference, CAttackVirtualHeroExCmd
    /// 00433a30); null for a town of the map. See <see cref="AdvState.UnplacedTowns"/>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Record;
    /// <summary>
    /// An unplaced town's entrance (town vf 0xc4 = 00ccf590: its position plus the first of its active tiles, vf 0xb8,
    /// added into the packed cell's 10-bit x and y fields, so a negative offset from the record's Pos wraps to 1024 − n):
    /// where a hero hired there is put on the map (008e3900). C6M5's Inferno records at 0,0 with the Inferno entrance
    /// (1, −6): (1, 1018). Null for a town of the map (its object's active tiles give it) and for one saved before.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Tile? Entrance;
    /// <summary>A town that is on no floor (<see cref="AdvState.UnplacedTowns"/>): its <see cref="Object"/> is a key below −1, not a map object index.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Unplaced => Object < -1;

    public int Level(string type) => Built.TryGetValue(type, out var l) ? l : 0;
    /// <summary>Town level = number of buildings built, counting each upgrade: town vf 0x78 = 00cd2120 (the sum of the
    /// building records' level +0x14).</summary>
    public int DevLevel => Built.Values.Sum();
}

/// <summary>Dynamic state of a visitable map object (by map index).</summary>
/// <summary>A monster of the creature-week spawn: its map object index, cell, facing and creature.</summary>
public sealed class SpawnedMonster
{
    public int Index;
    public int X, Y, Floor;
    public float Rot;
    public string Creature = "";
}

/// <summary>A hero's held-back teleport: the entrance's cell and the exit's (hero −0x74 … −0x5c of the movable part).</summary>
public sealed class PendingTeleport
{
    public Tile From, To;
}

public sealed class ObjState
{
    public int Object;
    public int Owner = -1;
    public bool Removed;
    /// <summary>A garrison whose map record has CollectableArmy false was captured by a player who is no ally of its
    /// owner: the capture 00ca4480 sets garrison +0x12c (see <c>Adventure.GarrisonArmyCollectable</c>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ArmyCollectable;
    /// <summary>Prison: its hero has been freed (CAdvMapPrison +0x30 cleared, 00455860); the prison stays.</summary>
    public bool PrisonerFreed;
    /// <summary>Sacrificial Altar: its first sacrifice has been made (building +0xe8; set by 00b00e30 / 00b01120, cleared only by the ctor 00b06640).</summary>
    public bool AltarBlessed;
    /// <summary>A RandomHero prison's prisoner (drawn at the game start, 0041ad90 → 004557b0) and the army he got (hero vf 0x1f0(true)).</summary>
    public string? PrisonerDef;
    public Stack?[]? PrisonerArmy;
    /// <summary>Remaining guards / neutral stacks (monsters, guarded mines, banks).</summary>
    public List<Stack> Guards = new();
    /// <summary>Map monster: the weekly growth remainder per stack (hundredths, the array at IAdvMapWeeklyUpdate +0x1c, 004eec20).</summary>
    public int[] GrowthRemainder = Array.Empty<int>();
    /// <summary>Troops an owner left in a flagged army-holding building (garrison, mine; exe 00b08560 / 00b086b0, slots 0..6).</summary>
    public Stack?[] Army = H5.Adventure.State.Army.Empty();
    /// <summary>Pre-rolled contents (treasure amounts, resource kind, bank variant…).</summary>
    public int Amount;
    public int ResourceKind = -1;
    public int Variant = -1;
    /// <summary>Arcane Library stock (CSpellShop +0x24: six entries, circle 4 then 5); a bought entry is null.</summary>
    public string?[]? ShopSpells;
    /// <summary>Day number when the object becomes available again (banks, weekly buildings).</summary>
    public int RechargeDay;
    public int TimesLooted;
    /// <summary>Visited-by players (for "once per player" objects) and weekly flags.</summary>
    public HashSet<int> VisitedBy = new();
    public int LastVisitWeek;
    /// <summary>Creatures available in an external dwelling.</summary>
    public int[] Available = Array.Empty<int>();
    /// <summary>
    /// External dwelling: the shared's creatures the dwelling does not offer (not chosen into its list by 009a6040);
    /// null = all offered.
    /// </summary>
    public bool[]? DwellingOff;
    public string? ArtifactId;
    public string? SpellId;
    public string? Creature;
    /// <summary>
    /// Script OverrideObjectTooltipNameAndDescription (CAdvMapObjectBase +0x94 / +0xa0, set by the command's execute
    /// 0042a710 through object vf 0x138 / 0x13c): text file paths that replace the tooltip's name (00ce1730, the shared
    /// vf 0x94) and description (00ce1820) while non-empty. Null = never overridden.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TooltipName;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TooltipDesc;
    /// <summary>
    /// Players whose Seer Hut quest is over (the hut's per-player offer objective left state 2 at the terminate 004f26b0:
    /// completed or failed); the hut shows them no box.
    /// </summary>
    public HashSet<int> QuestDoneBy = new();
    /// <summary>Players whose taken quest failed (objective state 4: banned by another player, 00afb060 / 00afb170).</summary>
    public HashSet<int> QuestFailedBy = new();
    /// <summary>
    /// Players whose hidden quest objective is completed (state 3): its condition was met at a check (00c603f0); it stays so
    /// until the hand-in unless the quest can uncomplete (00c60480).
    /// </summary>
    public HashSet<int> QuestMetBy = new();
    /// <summary>
    /// The common objective's recorded player (+0x16c, set by the state listener 00afb410 when AllowMultipleActivations is
    /// off and a player takes the quest, or AllowMultipleCompletions is off and a player completes it); every other player
    /// is banned from then on. -1: none.
    /// </summary>
    public int QuestBanPlayer = -1;
    /// <summary>Players that took the Seer Hut quest (Accept on the first visit).</summary>
    public HashSet<int> QuestTakenBy = new();
    /// <summary>
    /// KILL_CREATURES: per player, the kill count when the quest was taken (condition +0x38, set by its vf 8 = 00b427f0
    /// from FUN_00b412f0).
    /// </summary>
    public Dictionary<int, int> QuestKillBaseline = new();
    /// <summary>Sphinx answered (CAdvMapSphinx +0xd0): later visits get the refuse message.</summary>
    public bool SphinxUsed;
    /// <summary>The riddle a Sphinx posed on the current visit, waiting for the answer.</summary>
    public PendingRiddle? Riddle;
    /// <summary>Skill a Witch Hut teaches (rolled on first visit).</summary>
    public string? SkillId;
    /// <summary>A map tavern's rumour list (CAdvMapTavern +0x10, serialized; never cleared, one entry per bought rumour).</summary>
    public List<RumourEntry> Rumours = new();
}

/// <summary>
/// One told rumour (the generator's 0x1c-byte output entry, 008e85b0): the format text file (an RPGRoot
/// RUMOUR_FORMAT_* TextFileRef, narrow string +0), its &lt;value=text&gt; (wide string +0xc: an object, creature,
/// artifact or building name, or the plain rumour's text) and its &lt;value=player&gt; (+0x18: the player id, 0 = none).
/// Formatted by 008e7d90.
/// </summary>
public sealed class RumourEntry
{
    public string Format = "";
    public string Text = "";
    public int Player;

    /// <summary>Exe 008ea5d0: same format, text and player.</summary>
    public bool SameAs(RumourEntry? o) => o != null && o.Format == Format && o.Text == Text && o.Player == Player;
}

/// <summary>A plain rumour of CRumours (+0x8, 0x18-byte entries): text +0, weight +0xc, town type +0x10, times told +0x14.</summary>
public sealed class PlainRumour
{
    public string Text = "";
    public int Weight;
    public string TownType = "";
    public int Told;
}

/// <summary>A player's last events (CRumours +0x14: 0x40 bytes per player 1..8, written by IRumours slots 2..6).</summary>
public sealed class RumourEvents
{
    public string Monster = "", Artifact = "", Capture = "", Purchase = "", Build = "";
    /// <summary>+0x3c: the level of the last building (above 1 → RUMOUR_FORMAT_PLAYER_LAST_UPGRADE).</summary>
    public int BuildLevel;
}

/// <summary>The world's CRumours (CWorld +0x134, created by 008ea540; fields 2 and 3 serialized by 008eb7a0).</summary>
public sealed class RumoursState
{
    public List<PlainRumour> Plain = new();
    public RumourEvents[] Last = Enumerable.Range(0, 8).Select(_ => new RumourEvents()).ToArray();
}

/// <summary>A battle the engine is waiting for (run by H5.Combat, reported back with ResolveBattleCmd).</summary>
public sealed class PendingBattle
{
    public int AttackerHero;
    /// <summary>Defender: a hero id, a town object, or a neutral/guarded object.</summary>
    public int DefenderHero = -1;
    public int DefenderObject = -1;
    /// <summary>A caravan attacked by an enemy hero (CCombatHeroVsCaravanArenaAndOpponentsLoader, 00433440 → 00436570), else -1.</summary>
    public int DefenderCaravan = -1;
    /// <summary>The attacked caravan's owner (the caravan may be gone when the battle is read).</summary>
    public int DefenderCaravanOwner = -1;
    public Tile Where;
    public List<Stack> DefenderArmy = new();
    public bool Siege;
    /// <summary>
    /// A Sphinx's wrong answer (CCombatHeroVsSphinxArenaAndOpponentsLoader 00854aa0): the defender side is a copy of the
    /// attacking hero and his army (00c56b90 with the same adventure hero), with no player, and carries the Sphinx
    /// (<see cref="DefenderObject"/>, side +0x60 via 004db630).
    /// </summary>
    public bool MirrorOfAttacker;
    /// <summary>
    /// SiegeTown with a database AdvMapTown reference (005d4460 → CAttackVirtualHeroExCmd, execute 00433a30): the town
    /// the map-object factory 0041d360 built from the record for this one attack. It is on no map cell and in no list
    /// (<see cref="TownState.Object"/> −1); <see cref="DefenderObject"/> and <see cref="DefenderHero"/> stay −1.
    /// </summary>
    public TownState? VirtualTown;
    /// <summary>The record's own position and floor (AdvMapTown Pos / Floor), where the town stays once the battle is over
    /// (<see cref="AdvState.UnplacedTowns"/>); during the battle <see cref="TownState.Pos"/> is the attacker's cell.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Tile? VirtualTownPos;
    /// <summary>The record's GarrisonHero, built with the virtual town for its owner (not in the heroes list).</summary>
    public HeroState? VirtualHero;
    /// <summary>The AdvMapTown record's path (its CaptureTrigger is the script host's).</summary>
    public string VirtualTownRecord = "";
    /// <summary>
    /// The virtual hero's shared definition when it is not one of the database's (a record whose hero file lies outside
    /// the catalogue scan, e.g. in a user map's archive): such a hero is defined in the running game's table only, so
    /// the definition travels with the battle and a game rebuilt from this state (a load, the net session) defines it
    /// again (Adventure's constructor). Null for a database hero — the shipped records' Biara and Berein are.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeroDef? VirtualHeroDef;
    /// <summary>
    /// StartCombat's arena argument when it names an AdvMapTownCombat (the ambush's arena struct +8, 00a152c0): the ambush
    /// loader 00854e10 then builds the record's walls (00854540). Null otherwise (a flyby arena is not traced).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arena;
}

/// <summary>A choice the engine is waiting for (neutral join offer, treasure chest gold/exp…).</summary>
/// <summary>A posed Sphinx riddle: answers in display order and the position of the right one.</summary>
public sealed class PendingRiddle
{
    public int Hero;
    public string Question = "";
    public string[] Answers = Array.Empty<string>();
    public int Correct;
    public int Experience, Gold;
    public string? Artifact;
}

public sealed class PendingChoice
{
    public string Kind = "";          // "join_free", "join_paid", "chest", "witch_hut"…
    public int Hero;
    public int Object = -1;
    public int Gold, Experience;
    public List<Stack> Creatures = new();
    public string? Skill;
}

/// <summary>
/// One player's objective (CObjective, ctor 00c60eb0): the record's flags and the condition's running state. The
/// field comments give the object offsets.
/// </summary>
public sealed class ObjectiveRt
{
    /// <summary>Map.Objectives index, or -1 for a default objective (00afebd0).</summary>
    public int Def = -1;
    public string Name = "";
    public int Player;
    /// <summary>ObjectiveKind (+0x54), the types.xml order.</summary>
    public int Kind;
    /// <summary>+0x7c: 0 primary, 1 secondary.</summary>
    public bool Secondary;
    /// <summary>+0x5c: 0 scenario info, 1 unknown, 2 active, 3 completed, 4 failed.</summary>
    public int State;
    /// <summary>+0x58 shown.</summary>
    public bool Visible;
    /// <summary>+0x80: −1, 0 on activation, the progress step / the condition's count.</summary>
    public int Data = -1;
    /// <summary>+0x84 InstantVictory, +0x155 NeedComplete, +0x154 ShowCompleted, +0x78 CanUncomplete, +0x94 IsHidden, +0x95 Ignore.</summary>
    public bool Instant, NeedComplete, ShowCompleted, CanUncomplete, Hidden, Ignore;
    public int Timeout = -1, Holdout = -1, CheckDelay = -1;
    public List<string> Params = new(), Deps = new();
    /// <summary>CTimeout (b42930): +0x28 start day, +0x30 latch. Kind 9's own 7-day timeout uses InnerStart / InnerLatch.</summary>
    public int TimeoutStart, InnerStart;
    public bool TimeoutLatch, InnerLatch;
    /// <summary>CHoldout (b42a10): +0x28 holding, +0x2c start day.</summary>
    public bool Holding;
    public int HoldStart;
    /// <summary>CCheckDelay (b42b50): +0x28 start day, −1 until the first check.</summary>
    public int DelayStart = -1;
    /// <summary>KILL_CREATURES (init 00b427f0): the kill count at activation.</summary>
    public int KillBase;
    /// <summary>+0xa8 cleared: the map objective's award was given (00c5fc90, once).</summary>
    public bool AwardGiven;
}

public sealed class AdvState
{
    public string MapId = "";
    public int Day = 1;
    public int CurrentPlayer;
    /// <summary>CWorld +0x58: the week in effect (GetCurrentMoonWeek, world vfunc 0xb0).</summary>
    public string MoonWeek = "WEEK_OF_NOTHING";
    /// <summary>CWorld +0x50: the game's random seed (world vfunc 0x124), from which the moon calendar draws.</summary>
    public int WorldSeed;
    /// <summary>
    /// The RNG state of the world's CRMVersionTracker (+0x64, vf 0x20 = 0050bcf0): seeded with the game seed, its first
    /// draw is <see cref="WorldSeed"/>; every draw the exe makes on an object's +0x10 (the tracker) or on world vf 0x94 /
    /// 0x98 continues it (docs/rules/WORLD_IDS.md "Tracker draws"). 0 in states saved before it existed.
    /// </summary>
    public int Tracker;
    /// <summary>
    /// The state of the adventure scripts' generator, CWorldScriptSystem +0x10 (a CRandomGenerator, 008c06c0 → 008c05f0,
    /// not registered with the tracker): world vf 0x200 = 009941a0 → 00992d00 makes it when it loads the map scripts and
    /// seeds it (vf 4 = 008c07b0) with <see cref="WorldSeed"/> (world vf 0x124 = +0x50); advmap random(top) (005dfc30 →
    /// IAdventureMap vf 0xc = 0098d090 → its vf 0x10 = 008c0470) draws on it, never on the tracker. Null in states saved
    /// before it existed (their random() keeps drawing on <see cref="Rng"/>).
    /// </summary>
    public int? ScriptRandom;
    /// <summary>
    /// The exe's world id (object +8) of each map object, by map index, as the new game gives them (docs/rules/WORLD_IDS.md,
    /// <see cref="Engine.WorldIds"/>); the key of the per-object hashed streams. Null when the map's ids are not traced to
    /// the end (and in older saves): the streams then key on the map index.
    /// </summary>
    public int[]? WorldIds;
    /// <summary>
    /// The exe's CHero id (hero +8) by hero id, as the new game gives them (<see cref="Engine.WorldIds.Trace.HeroIds"/>:
    /// map, prison, garrison, reserve and pool heroes); the key of a hero's hashed streams (the Horn of Plenty's). Null
    /// when the map's ids are not traced (and in older saves); a hero without an entry keys on its own id.
    /// </summary>
    public Dictionary<string, int>? HeroWorldIds;
    /// <summary>
    /// The flagged objects' nearest town by the new game's mode-7 flood (0041e600; object +0x28 / +0x2c through vf 0x34 /
    /// 0x38): map object index → [the town's map object index, the flood cost n]. Set once at a new game; null when no
    /// object was reached (and in older saves: every link unset, as n &lt; 0). See <c>Adventure.ComputeTownLinks</c>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, int[]>? TownLinks;
    /// <summary>CWorld +0x100: the moon calendar (null only for states saved before it existed).</summary>
    public MoonCalendarState? Moon;
    /// <summary>CWorld +0x198: players that bought a week at a Tower of Astrologer this week.</summary>
    public List<int> AstrologerPlayers = new();
    /// <summary>CWorld +0x1a4: a week was bought; the calendar jumps to it at the next day.</summary>
    public bool AstrologerChanged;
    /// <summary>CWorld +0x1dc: the day of the week (1..7) on which the start-of-week notice shows (009946e0).</summary>
    public int WeekNoticeDay = 1;
    public int Difficulty = 1;            // 0 easy .. 3 heroic
    /// <summary>
    /// CWorld +0x16c (100 from the world ctors 0x00997600/0x009978d0): SetHeroesExpCoef's percentage, clamped to
    /// 0..1000 by world vf 0x1b0 (0x0099e5b0); applied by world vf 0x1b4 (0x0099e500).
    /// </summary>
    public int HeroesExpCoef = 100;
    /// <summary>The last <see cref="Stack.Id"/> given out (the exe numbers stacks from the world's object registry, 00450480).</summary>
    public int NextStackId;
    public bool Campaign;
    /// <summary>CWorld +0x88 byte 0: a network game (<see cref="Engine.GameSetup.Networked"/>).</summary>
    public bool Networked;
    /// <summary>CWorld +0x12c: 0 from the ctor 009978d0, +1 at the end of every GiveTurnToNextPlayers (00998060 at 009984b8).</summary>
    public int TurnPasses;
    public Rng Rng = new(1);
    public List<PlayerState> Players = new();
    /// <summary>
    /// Player numbers that are not in the game (exe state 4, see <c>Adventure.ScriptPlayer</c>) once a map script changed
    /// their purse, keys or fog; never in the turn order.
    /// </summary>
    public List<PlayerState> AbsentPlayers = new();
    public List<HeroState> Heroes = new();
    /// <summary>Heroes that exist but are not on the map: player reserves (DeployReserveHero), kept out of taverns.</summary>
    public List<HeroState> OffMapHeroes = new();
    public List<TownState> Towns = new();
    /// <summary>
    /// Towns that belong to a player but are on no floor: the town CAttackVirtualHeroExCmd (00433a30) builds from an
    /// AdvMapTown record for SiegeTown. The object's init (0041aa40 → the town's 00cd79d0) puts a counted reference in
    /// its owner's town list (player vf 0xcc = 004feea0, list +0x98 read by vf 0xc4), and a capture moves it to the new
    /// owner's (00cd5400: vf 0xd0 old, vf 0xcc new), so the town outlives the command's own reference. Unlike a map
    /// object (0041aad0) it is never added to a floor (floor vf 0xc = 009990d0), the names table (world vf 0x140) or the
    /// world's town list (world vf 0x54 = 00995420, +0x74), so nothing that walks those reaches it: no daily income
    /// (0098ef10 walks each floor's vf 0x28 list), no weekly update (00993bf0 / 00993cd0 walk the floors' vf 0x30
    /// lists), no build counter tick (009949d0 walks world +0x74). Keys: <see cref="TownState.Object"/> ≤ −2, found by
    /// <see cref="Town"/>. Null while there is none (and absent from a save).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TownState>? UnplacedTowns;
    /// <summary>The towns that have changed owner so far (<see cref="TownState.Joined"/>); absent from a save while 0.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TownJoins;
    /// <summary>The map objects' states by object index (a copy-on-write copy in the AI's simulations, <see cref="ObjStateMap"/>).</summary>
    public ObjStateMap Objects = new();
    /// <summary>
    /// Random towns and dwellings as the game start resolved them (object index → town type, or dwelling shared path
    /// "|" creature level); re-applied to the map objects whenever an engine is built over this state.
    /// </summary>
    public Dictionary<int, string> RandomObjects = new();
    /// <summary>The specialization (TownSpecialization path) drawn for each random town at the game start (0041b5e0).</summary>
    public Dictionary<int, string> RandomTownSpecs = new();
    /// <summary>Artifact merchant stock (6 slots, null = sold) by town or map object index.</summary>
    public Dictionary<int, string?[]> ArtifactMarkets = new();
    /// <summary>CArtifactsGenerator per-artifact generated count (entry +4; the first pass prefers a count of 0).</summary>
    public Dictionary<string, int> ArtifactsGenerated = new();
    /// <summary>Where the Tear of Asha is buried (null when the map places no Graal) and whether it was dug up.</summary>
    public Tile? Grail;
    public bool GrailFound;
    /// <summary>Tiles already dug (holes stay on the map; digging there again says GRAAL_HAS_HOLE).</summary>
    public HashSet<Tile> Holes = new();
    /// <summary>Hero definition ids not yet in play (tavern pool).</summary>
    public List<string> HeroPool = new();
    /// <summary>
    /// The pool's name sets set by MakeHeroReturnToTavernAfterDeath (CMakeHeroReturnToTavernAfterDeathCmd 0042a090 -> pool
    /// vf 0x44 = 00ce7d20(name, a, b)): +0x54 holds the name iff a (vf 0x48), +0x60 iff a and b (vf 0x4c).
    /// </summary>
    public HashSet<string> TavernReturnAfterDeath = new(StringComparer.Ordinal), TavernKeepAfterDeath = new(StringComparer.Ordinal);
    /// <summary>
    /// Pool heroes (never in play yet) whose AI a script switched off (EnableHeroAI, 005da500): the exe's pool heroes are
    /// hero objects from the game start (00ce8220) and carry the flag themselves; ours get it when they enter play.
    /// </summary>
    public HashSet<string> PoolAiDisabled = new(StringComparer.Ordinal);
    /// <summary>The rumours' plain list and the players' last events (CRumours, see Adventure.Rumours).</summary>
    public RumoursState Rumours = new();
    public PendingBattle? Battle;
    public PendingChoice? Choice;
    /// <summary>Random Sphinx riddles not drawn yet (indices into RandomGroup; CRiddlesPool).</summary>
    public List<int> RiddlePool = new();
    public int NextHeroId = 1;
    public bool Finished;
    public int? WinnerTeam;
    /// <summary>
    /// The objectives system's objectives (NWorld::CObjectivesSystem, see Adventure.Objectives): one per player and
    /// objective, the map's in map order and then the defaults (00afebd0). Null in saves made before it existed.
    /// </summary>
    public List<ObjectiveRt>? Objectives;
    /// <summary>Ships on the map: pre-placed by the editor, built at shipyards, or summoned.</summary>
    public List<BoatState> Boats = new();
    public int NextBoatId = 1;
    /// <summary>Caravans on the map (TotE, Adventure.Caravans.cs).</summary>
    public List<CaravanState> Caravans = new();
    public int NextCaravanId = 1;
    /// <summary>
    /// Neutral stacks the creature-week spawn (009919a0) put on the map, in creation order: the map object is rebuilt from
    /// this on load (<c>Adventure.RestoreSpawnedMonsters</c>); its stacks live in <see cref="Objects"/>.
    /// </summary>
    public List<SpawnedMonster> SpawnedMonsters = new();

    [JsonIgnore] public int DayOfWeek => (Day - 1) % 7 + 1;
    [JsonIgnore] public int Week => (Day - 1) / 7 + 1;
    [JsonIgnore] public int WeekOfMonth => (Week - 1) % 4 + 1;
    [JsonIgnore] public int Month => (Day - 1) / 28 + 1;

    public HeroState? Hero(int id) => Heroes.Find(h => h.Id == id && h.Alive);
    public TownState? Town(int obj) => obj < -1 ? UnplacedTowns?.Find(t => t.Object == obj) : Towns.Find(t => t.Object == obj);
    public ObjState Obj(int index)
    {
        if (!Objects.TryGetValue(index, out var o)) Objects[index] = o = new ObjState { Object = index };
        return o;
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Serialize() => JsonSerializer.Serialize(this, Json);
    public static AdvState Deserialize(string json) => JsonSerializer.Deserialize<AdvState>(json, Json)!;
    public AdvState Clone() => Deserialize(Serialize());

    /// <summary>
    /// The army stacks that have no id yet (hero armies, town garrisons, caravans), as "holder: creature". The engine
    /// numbers a stack where it is made (Adventure.EnsureStackIds: after a command, a script action, a script native,
    /// at the end of NewGame); one left unnumbered would be numbered only on loading, so the restored state would
    /// differ from the saved one.
    /// </summary>
    public List<string> UnnumberedStacks()
    {
        var r = new List<string>();
        foreach (var h in Heroes) foreach (var s in h.Army) if (s is { Id: 0 }) r.Add($"hero {h.DefId}: {s.Creature}");
        foreach (var t in Towns) foreach (var s in t.Garrison) if (s is { Id: 0 }) r.Add($"town {t.Object}: {s.Creature}");
        if (UnplacedTowns != null) foreach (var t in UnplacedTowns) foreach (var s in t.Garrison) if (s is { Id: 0 }) r.Add($"town {t.Object}: {s.Creature}");
        foreach (var c in Caravans) foreach (var s in c.Army) if (s is { Id: 0 }) r.Add($"caravan {c.Id}: {s.Creature}");
        return r;
    }

    /// <summary>
    /// What a debug build does when a state is hashed with an unnumbered stack (a path that skipped the numbering):
    /// by default it throws, so the tests catch the path; the game reports it instead of failing the player's session.
    /// </summary>
    public static Action<string>? OnUnnumberedStacks = m => throw new InvalidOperationException(m);

    [System.Diagnostics.Conditional("DEBUG")]
    void AssertStacksNumbered()
    {
        if (OnUnnumberedStacks == null) return;
        var u = UnnumberedStacks();
        if (u.Count > 0) OnUnnumberedStacks("army stacks without an id (made outside a command / script action / native; call Adventure.NumberNewStacks): " + string.Join(", ", u));
    }

    /// <summary>Stable FNV-1a hash of the canonical serialisation (desync detection), as BattleState does.</summary>
    public string ComputeHash()
    {
        AssertStacksNumbered();
        return AdvStateCompat.Hash(JsonSerializer.SerializeToUtf8Bytes(this, Json));
    }
}
