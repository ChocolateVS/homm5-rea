using System.Xml.Linq;
using H5.Core.Data;

namespace H5.Adventure.Map;

// Static, immutable description of an adventure map as authored (map.xdb + terrain).
// Dynamic game state (owners, remaining stacks, visited flags…) lives in State/.

/// <summary>Map tile coordinate on one floor (0 = surface, 1 = underground).</summary>
public readonly record struct Tile(int X, int Y, int Floor = 0)
{
    public Tile Offset(int dx, int dy) => new(X + dx, Y + dy, Floor);
    public override string ToString() => Floor == 0 ? $"({X},{Y})" : $"({X},{Y},u)";
}

public enum ObjectKind
{
    Static, Treasure, Monster, Building, Artifact, Mine, AbandonedMine, Dwelling, Shrine, Town, Hero,
    Prison, Garrison, Shipyard, Tent, Sign, HillFort, SeerHut, DwarvenWarren, Cartographer, Sphinx, Stand, Unknown,
}

/// <summary>Labels of the exe's tile ground types (<see cref="TerrainPassability.TypeNames"/>); the rules read the
/// passability tile's ground / road type and kind (<see cref="TerrainPassability"/>, Adventure.StepCost.cs).</summary>
public enum TerrainClass { Grass, Dirt, Sand, Lava, Snow, Taiga, Subterranean, DwarvenSubterranean, Water, River, Road, Unknown }

public sealed class AdvMap
{
    public string Id = "";
    /// <summary>The descriptor's resource path (e.g. "Maps/Multiplayer/A2M5/map.xdb"): the file part of the map's
    /// inline items' DBIDs (<see cref="MapObject.DbidText"/>); "" for a map made in memory.</summary>
    public string XdbPath = "";
    public string Source = "";
    public string Name = "";
    public string Description = "";
    public int Version;
    public int TilesX, TilesY;
    public bool HasSurface = true, HasUnderground;
    /// <summary>map.xdb BorderSize (exe 00a0ed80, clamped to 1..20): the impassable frame of every floor.</summary>
    public int BorderSize = 1;
    public int InitialFloor;
    public bool CustomGameMap;
    public int HeroMaxLevel;
    public bool CustomTeams;
    public bool RandomMoons;
    /// <summary>The map's moons (position, step) used when RandomMoons is false (0041bdd0).</summary>
    public List<(int Pos, int Step)> Moons = new();
    /// <summary>The map's own SMoonCalendar (game path) or null for the default calendar.</summary>
    public string? MoonCalendar;
    /// <summary>
    /// The SMoonCalendar record when <see cref="MoonCalendar"/> is a file of the map's own archive (a .h5m, which the
    /// exe mounts into its file system like every other archive) and not of the game data; null otherwise.
    /// </summary>
    public System.Xml.Linq.XElement? MoonCalendarLocal;
    /// <summary>MoonCalendarModifications/BlockMonstersWeeks: creature weeks become WEEK_OF_NOTHING.</summary>
    public bool BlockMonstersWeeks;
    /// <summary>map.xdb RacesRandomGroups (map +0x2d0, 0x10-byte items): each item's BannedRaces (TownType names).</summary>
    public List<HashSet<string>> RacesRandomGroups = new();
    /// <summary>Objectives/Primary/Common/DieInWeekWithoutTowns: losing all towns eliminates after 7 days.</summary>
    public bool DieInWeekWithoutTowns;
    /// <summary>
    /// Objectives/Primary/PlayerSpecific[i]/DieInWeekWithoutTowns: the per-player flag; with the common one it gives the
    /// player the implicit "capture a town within 7 days" objective (00afebd0).
    /// </summary>
    public List<bool> DieInWeekWithoutTownsPlayers = new();
    public List<MapPlayer> Players = new();
    public List<MapObject> Objects = new();
    /// <summary>Engine cache (Adventure.KeepPlacedShareds): the indexes of the towns, dwellings and treasures among the
    /// first <see cref="PlacedKindsScanned"/> objects (objects are only appended and keep their kind).</summary>
    internal readonly List<int> PlacedKinds = new();
    internal int PlacedKindsScanned;
    public List<MapObjective> Objectives = new();
    /// <summary>Floor index → terrain (null if the floor does not exist).</summary>
    public MapFloor?[] Floors = new MapFloor?[2];
    /// <summary>map.xdb MapRumours (AdvMapDesc +0x210, 0x18-byte items: Text resolved at load, Weight, TownType).</summary>
    public List<H5.Adventure.Data.RumourDef> Rumours = new();
    public string? ScriptPath;
    public string? ScriptSource;
    /// <summary>Spells/artifacts banned or enabled at map level (raw ids from map.xdb).</summary>
    public List<string> SpellIds = new(), ArtifactIds = new();
    /// <summary>
    /// map.xdb AvailableHeroes (AdvMapDesc +0x204), in the map's order, duplicates kept: the hero ids of its shared references
    /// (href items; a text item is taken as an id). An item that resolves to no shared hero is left out, as 004a6740 gives
    /// the pool build 00ce8220 a null shared for it.
    /// </summary>
    public List<string> AvailableHeroes = new();
    /// <summary>map.xdb AdditionallyRollableHeroes (AdvMapDesc +0x2f4): ScenarioHero heroes the hero pool still takes (00ce8220).</summary>
    public List<string> AdditionallyRollableHeroes = new();
    /// <summary>
    /// The shared heroes only this map defines (its placed, garrison, prison and reserve heroes whose shared file is not
    /// one of the database's), in the order the loader met them: the game's <see cref="H5.Core.Data.HeroTable"/> lays
    /// them over the database's heroes. They belong to the map, not to the process.
    /// </summary>
    public List<H5.Core.Data.HeroDef> OwnHeroes = new();
    /// <summary>
    /// map.xdb root isUntransferable, parallel to <see cref="ArtifactIds"/> (to the artifact table's numbers when that list
    /// is empty): CArtifactsGenerator 009cf6c0 keeps the flagged ones in a set (slot 6 = 009cfba0), which the defeated
    /// hero's artifact transfer 00af60c0 leaves out. Raw "0" / "1" items.
    /// </summary>
    public List<string> UntransferableFlags = new();
    public List<string> Warnings = new();
    /// <summary>
    /// map.xdb &lt;regions&gt; by name (the first of a name; unnamed regions are left out): what an OBJECTIVE_KIND_OBTAIN_ARTIFACT
    /// location parameter names (00b422c0: world vf 0x140 → vf 0x30 by name, then the region's vf 0xc on a position).
    /// </summary>
    public Dictionary<string, MapRect> Regions = new(StringComparer.Ordinal);
    /// <summary>
    /// The Floor of every &lt;regions&gt; item in the map's order, unnamed and same-named ones included (the raw list
    /// map +0xb0, 0x60-byte records, Floor at +4: 0041e600 makes a region (00999040) per record whose floor exists).
    /// </summary>
    public List<int> RegionFloors = new();

    public IEnumerable<MapObject> OfKind(ObjectKind k) => Objects.Where(o => o.Kind == k);
    public MapFloor? Floor(int f) => f >= 0 && f < Floors.Length ? Floors[f] : null;
}

public sealed class MapPlayer
{
    public int Index;
    public bool Active;
    public int Team;
    public bool CanBeHuman, CanBeComputer;
    public string Race = "";
    public string Colour = "";
    public string Behaviour = "";
    public string? MainTownUid;
    public string? MainHeroUid;
    public bool HeroInTown;
    public string DefaultBonus = "";
    /// <summary>Map "CanBeDisabled" / "CanChangeBonus": the custom-game setup may close the slot / change its bonus.</summary>
    public bool CanBeDisabled, CanChangeBonus;
    public List<string> ReserveHeroes = new();
    /// <summary>Editor-defined reserve heroes (DeployReserveHero puts them on the map).</summary>
    public List<HeroInstance> ReserveHeroInstances = new();
    public List<string> BannedHeroes = new(), AllowedHeroes = new(), BannedHeroRaces = new();
    /// <summary>The map's VictoryMessageRef / DefeatMessageRef texts (null when empty: the RPGRoot defaults apply).</summary>
    public string? VictoryMessage, DefeatMessage;
    /// <summary>
    /// The map's DenyFogOfWarForAllies (player record +0xc8, the last field read by 00a007f0; player indexes): 00c9fa80
    /// hands each to the new player's vf 0x228(id, 0) = 004fd550, the list of allies its reveals don't open (CPlayer +0x66c).
    /// </summary>
    public List<int> DenyFogOfWarForAllies = new();
}

public sealed class MapObjective
{
    public bool Primary;
    /// <summary>-1 for common objectives, else the player index.</summary>
    public int Player = -1;
    public string Name = "";
    public string Kind = "";
    public List<string> Parameters = new();
    /// <summary>-1 when the map leaves them out: the record's defaults (00a18e10, a seer hut's Quest; record +0x50 / +0x54 / +0x58).</summary>
    public int Timeout = -1, Holdout = -1, CheckDelay = -1;
    /// <summary>The items of ProgressCommentsFileRef (SObjective +0x34; the CObjective's comments object, 00c60c00).</summary>
    public int ProgressComments;
    public bool InstantVictory;
    public bool InitiallyActive = true, NeedComplete = true;
    /// <summary>SObjective (reader 00adae90) IsInitialyVisible, IsHidden, Ignore, ShowCompleted, CanUncomplete.</summary>
    public bool InitiallyVisible = true, Hidden, Ignore, ShowCompleted = true, CanUncomplete;
    public List<string> Dependencies = new();
    public string? Caption;
    /// <summary>DescriptionFileRef text (the objectives tab's description).</summary>
    public string? Description;
    /// <summary>ObscureCaptionFileRef text: the caption while the objective is unknown (00c5f5b0).</summary>
    public string? ObscureCaption;
    /// <summary>The Award element (null when the record has none: no award object, 00a7e910).</summary>
    public ObjectiveAward? Award;
}

/// <summary>One "pointLights" entry of a map object: Pos relative to the object, Radius, Color.</summary>
public readonly record struct MapPointLight(float X, float Y, float Z, float Radius, (float R, float G, float B)? Color);

/// <summary>One placed object. Typed fields are filled according to <see cref="Kind"/>.</summary>
public sealed class MapObject
{
    public int Index;
    /// <summary>The xdb item id ("item_GUID"), used by player MainTown/MainHero links and scripts.</summary>
    public string Uid = "";
    public ObjectKind Kind;
    public string Tag = "";
    public Tile Pos;
    /// <summary>The record's Pos x / y as stored (floats; <see cref="Pos"/> is rounded).</summary>
    public float RawX, RawY, RawZ;
    /// <summary>AdvMapStatic ScalePercent (desc +0x88; 100 when the map has none): a static with another value sets its
    /// visual's scale and starts it once more (00a80000 → 004b6dd0, 004b6400).</summary>
    public int ScalePercent = 100;
    public float Rot;
    /// <summary>Script name (the "Name" field), empty if none.</summary>
    public string Name = "";
    public string SharedPath = "";
    public SharedDef Shared = SharedDef.Empty;
    /// <summary>Owning player index, -1 for none.</summary>
    public int Owner = -1;
    public List<ArmySlot> Guards = new();
    /// <summary>The placed object's own text (AdvMapSign MessageFileRef, relative to the map).</summary>
    public string? MessageText;

    // Monster
    public string? Creature;
    public int MonsterRandomLevel;   // 0 = specific, 1..7 = random of tier, 8 = any
    /// <summary>AdvMapMonster RacesRandomGroupID (+0x104): the index of the map's <see cref="AdvMap.RacesRandomGroups"/>
    /// item a random monster's creature is filtered by (0041d360); out of range = no filter.</summary>
    public int RacesRandomGroupId;
    public int Amount, Amount2;
    public string Mood = "", Courage = "";
    /// <summary>
    /// The script's per-player attitude (SetMonsterCourageAndMood 005c9240 with a player 0..8 → command 005d5ec0, apply
    /// 00429fb0 → monster vf 0x20 = 004eef60: courage into the per-player array +0x5c, mood into +0x68, read back for the
    /// hero's player by vf 0xc = 004ee9a0 / vf 8 = 004ee970), keyed by the script's player id; −1 sets every player.
    /// </summary>
    public Dictionary<int, (string Mood, string Courage)>? Attitude;
    public bool DoesNotGrow, CustomAmount;
    /// <summary>AdvMapMonster DoesNotDependOnDifficulty (+0xdd): no CountCoefs scaling when the monster enters the world (004ef500).</summary>
    public bool DoesNotDependOnDifficulty;
    /// <summary>Added by a script (<c>ScriptAddObject</c>) rather than placed on the map.</summary>
    public bool ScriptCreated;
    public Resources? Reward;
    public string? RewardArtifact;
    public List<ArmySlot> AdditionalStacks = new();
    /// <summary>
    /// Per AdditionalStacks item (same index; the item's Amount is the slot's Count): its CustomAmount and Amount2
    /// (item reader 009fdd20). Missing entries (RMG guards) count as custom.
    /// </summary>
    public List<(bool Custom, int Amount2)> AdditionalStackRolls = new();
    /// <summary>World ids (WORLD_IDS.md): filled slots among the first 7 raw armySlots items (00b08450), and the raw
    /// AdditionalStacks item count, empty items included (004effd0 counts them).</summary>
    public int ExeGuardCreatures, ExeAdditionalStackItems, ExeTownGarrisonCreatures;

    // Artifact / shrine / scroll
    public string? ArtifactId;
    public string? SpellId;

    // Town
    public string? TownType;
    public string? Specialization;
    public List<TownBuildingInit> Buildings = new();
    public List<string> TownSpells = new();
    /// <summary>Hero placed in the town's garrison in the editor (&lt;GarrisonHero&gt;), if any.</summary>
    public HeroInstance? GarrisonHero;
    /// <summary>AdvMapTown / AdvMapHero BannedRaces (TownType names; SAdvMapTown +0x168..+0x16c, SAdvMapHero +0x164..+0x168):
    /// the races a random town / a hero of class HERO_CLASS_NONE does not give its player slot (00c9e9f0).</summary>
    public List<string> BannedRaces = new();

    // Hero
    public HeroInstance? Hero;
    /// <summary>AdvMapPrison RandomHero (reader 00a09a70, +0x8c): the prison gets a hero from the pool at the game start (no editor prisoner is built, ctor 00455ea0).</summary>
    public bool RandomHero;
    public int OverrideMask;

    // Dwelling
    public bool[] CreaturesEnabled = Array.Empty<bool>();
    public bool RandomCreatures;

    // Random towns and dwellings (AdvMapTown +0x11c / +0x120 / +0x124, AdvMapDwelling +0xac / +0xb0 / +0xb4, readers
    // 00a0a490 / 00a09de0): where the race comes from — RND_NONE 0, RND_PLAYER 1, RND_TOWN 2, RND_OWN 3 (enum 009fc040).
    public int RndSource;
    /// <summary>LinkToPlayer: player index, -1 for PLAYER_NONE.</summary>
    public int LinkToPlayer = -1;
    /// <summary>LinkToTown: the linked town's item id, or null.</summary>
    public string? LinkToTownUid;
    /// <summary>The shared the map placed (a RandomTown / RandomDwelling one) before the game resolved it.</summary>
    public string? PlacedSharedPath;
    public SharedDef? PlacedShared;
    /// <summary>The town type the map placed (TOWN_RANDOM_TYPE for a random town).</summary>
    public string? PlacedTownType;
    /// <summary>A random dwelling's creature level (009a6a00 argument 6, dwelling +0x128): 1..7, or -1.</summary>
    public int DwellingTier;

    // Treasure
    public bool TreasureCustom;
    public int TreasureAmount;

    /// <summary>
    /// Shipyards and towns: the slipway where a newly built ship appears (&lt;ShipTile&gt;),
    /// as an offset from <see cref="Pos"/>. Null when the object defines none.
    /// </summary>
    public (int X, int Y)? ShipTile;

    /// <summary>
    /// The object's "pointLights" (written by the random map generator's underground zones: one per lit static, four
    /// per town): position relative to <see cref="Pos"/>, radius and colour (null: the light's default).
    /// </summary>
    public List<MapPointLight> PointLights = new();

    /// <summary>Seer Hut quest (&lt;Quest&gt;): objective, description and award.</summary>
    public SeerQuest? Quest;

    /// <summary>Sphinx: draws from the random riddle pool (RandomRiddle), else asks <see cref="SphinxRiddle"/>.</summary>
    public bool SphinxRandomRiddle = true;
    public Data.SphinxRiddle? SphinxRiddle;

    /// <summary>Hill Fort &lt;CreaturesUpgradesFilter&gt; (null when the instance has none, i.e. nothing forbidden).</summary>
    public UpgradesFilter? HillFortFilter;
    /// <summary>Abandoned mine &lt;AvailableResources&gt;: a weight per resource index (picked at capture, 008b5840).</summary>
    public int[]? AbanMineWeights;
    /// <summary>
    /// A town's &lt;CreaturesUpgradesFilter&gt; (AdvMapTown +0x130, copied to CAdvMapTown +0x2e8 / +0x2f4 / +0x300 / +0x30c by
    /// 00cd6bc0; used by the dwelling filter 00ccf130); read by the AdvMapTown reader 00a0a490 (null = nothing forbidden).
    /// </summary>
    public UpgradesFilter? TownFilter;

    /// <summary>Scalar fields not modelled above (kept for scripts and later rules).</summary>
    public Dictionary<string, string> Props = new(StringComparer.Ordinal);

    /// <summary>Tiles blocked by this object after rotation (absolute).</summary>
    public IEnumerable<Tile> BlockedTiles => Shared.Blocked.Select(o => Footprint.Place(Pos, o, Rot));
    /// <summary>Tiles from which the object is visited (absolute).</summary>
    public IEnumerable<Tile> ActiveTiles => Shared.Active.Select(o => Footprint.Place(Pos, o, Rot));
    /// <summary><c>ActiveTiles.FirstOrDefault(Pos)</c> without the enumerator: the first active tile, else the position.</summary>
    public Tile FirstActiveTile => Shared.Active.Count > 0 ? Footprint.Place(Pos, Shared.Active[0], Rot) : Pos;
    /// <summary>
    /// The tiles the pathfinder's object map lets a hero enter whatever the terrain kind there (H5_Game.exe 0045d910,
    /// built per path search by 00ceb670 → pathfinder +4, read by 009d1410 through vf 0 = 0045d690): an object with at
    /// most one blocked and one active tile registers its position (vf 0xa4, 0045d8a0), any other its active tiles
    /// (vf 0xb8, 0045d740).
    /// </summary>
    public IEnumerable<Tile> ActionTiles =>
        Shared.Blocked.Count <= 1 && Shared.Active.Count <= 1 ? new[] { Pos } : ActiveTiles;
    /// <summary>
    /// Whether the object's blocked tiles go to the pathfinder object map's blocked set (0045d910 → 0045d6d0, map
    /// +0x38, refused by 009d1410 through vf 0xc = 0045d670 before any other test): objects with two or more blocked or
    /// active tiles.
    /// </summary>
    public bool MultiTile => Shared.Blocked.Count > 1 || Shared.Active.Count > 1;

    public override string ToString() => $"#{Index} {Kind} {Shared.Type} {Pos}";
}

public sealed record TownBuildingInit(string Type, int Initial, int Max);

/// <summary>
/// A Hill Fort's CreaturesUpgradesFilter (the CAdvMapHillFort data at +8 read by H5_Game.exe 004bb440 / 004bbb10):
/// tiers whose normal (1st) or alternative (2nd) upgrade is forbidden, creatures that may not be upgraded and
/// upgraded creatures that may not be produced.
/// </summary>
public sealed record UpgradesFilter(IReadOnlySet<int> ForbiddenBasicUpgradeTiers, IReadOnlySet<int> ForbiddenAlterUpgradeTiers,
    IReadOnlySet<string> NotUpgradeable, IReadOnlySet<string> ForbiddenUpgrades);

/// <summary>A map region: an inclusive tile rectangle on a floor.</summary>
public sealed record MapRect(int Floor, int X1, int Y1, int X2, int Y2)
{
    public bool Contains(Tile t) => t.Floor == Floor && t.X >= X1 && t.X <= X2 && t.Y >= Y1 && t.Y <= Y2;
}

/// <summary>A Seer Hut's quest: an objective (OBJECTIVE_KIND_*) with enum-index parameters and its award.</summary>
public sealed class SeerQuest : ObjectiveAward
{
    public MapObjective Objective = new();
    public string? Description;
    public bool TakeContribution;
    /// <summary>SObjective +0x101 (reader 00adae90) = objective +0x78: a completed quest objective may return to active.</summary>
    public bool CanUncomplete;
    /// <summary>
    /// SQuest +0x138 / +0x139 (reader 00adb3f0; record defaults 00892b80: false / true), copied into the common objective
    /// (00afbc20: +0x3c / +0x3d) and read by its state listener 00afb410.
    /// </summary>
    public bool AllowMultipleActivations, AllowMultipleCompletions = true;
}

/// <summary>
/// SObjective's Award (reader 00adae90; the CObjectiveAwardEffect the objective keeps at +0xa8, made by 00a7e910 in the
/// objective ctor 00c60eb0): a seer hut's quest award, or a map objective's (given once on completion, 00c5fc90).
/// </summary>
public class ObjectiveAward
{
    public string AwardType = "AWARD_NONE";
    public int Experience;
    public int[] Resources = new int[7];
    public string Attribute = "";
    public int AttributeAmount;
    public string? Artifact, Spell, Creature, Skill;
    public int CreatureCount, SpellPoints, Morale, Luck;
    public string Mastery = "MASTERY_NONE";
}

/// <summary>Converts a footprint offset into an absolute tile, honouring the object's rotation.</summary>
public static class Footprint
{
    /// <summary>
    /// Rotation is in radians and snapped to quarter turns. Offsets are rotated
    /// counter-clockwise in map (x, y) space; this convention was chosen because it
    /// keeps the active (entrance) tiles of rotated objects unobstructed across all
    /// stock maps (see AdventureMapTests.RotatedEntrancesAreReachable).
    /// </summary>
    public static Tile Place(Tile origin, (int X, int Y) off, float rot)
    {
        int q = QuarterTurns(rot);
        var (x, y) = q switch
        {
            1 => (-off.Y, off.X),
            2 => (-off.X, -off.Y),
            3 => (off.Y, -off.X),
            _ => (off.X, off.Y),
        };
        return origin.Offset(x, y);
    }

    public static int QuarterTurns(float rot)
    {
        int q = (int)MathF.Round(rot / (MathF.PI / 2));
        return ((q % 4) + 4) % 4;
    }
}

/// <summary>Per-floor terrain: tile classes, heights, and static passability.</summary>
public sealed class MapFloor
{
    public int Index;
    public int Width, Height;
    public TerrainClass[] Terrain = Array.Empty<TerrainClass>();
    /// <summary>The tile type id of each tile's dominant layer (TT_GRASS, TT_COBBLESTONE_ROAD…).</summary>
    public string[] TileType = Array.Empty<string>();
    /// <summary>Tiles blocked by objects or terrain (static: ignores heroes, monsters and pickups).</summary>
    public bool[] Blocked = Array.Empty<bool>();
    /// <summary>The exe's tile kind from the terrain (<see cref="TerrainPassability"/>; empty until built).</summary>
    public TileKind[] Kind = Array.Empty<TileKind>();
    /// <summary>The exe's ground type id of each tile (passability map tile +0; 9 = TT_NONE refuses entry).</summary>
    public byte[] Ground = Array.Empty<byte>();
    /// <summary>
    /// The exe's road type id of each tile (passability map tile +4: TT_DIRT_ROAD … TT_COBBLESTONE_ROAD, else 9 = TT_NONE;
    /// <see cref="TerrainPassability.RoadType"/>).
    /// </summary>
    public byte[] Road = Array.Empty<byte>();
    /// <summary>
    /// The blocked tiles of multi-tile objects (<see cref="MapObject.MultiTile"/>): the pathfinder's object map refuses
    /// them before its action tiles (exe 009d1410 → 0045d670).
    /// </summary>
    public bool[] ObjectBlocked = Array.Empty<bool>();
    /// <summary>The AdvMapTile type id of each terrain layer (<see cref="TerrainPassability.TypeId"/>).</summary>
    public int[] LayerTypes = Array.Empty<int>();
    public H5.Assets.Terrain.TerrainData? Data;

    /// <summary>
    /// The terrain refuses the tile (exe 009d1410: kind 3 or 5, or ground type TT_NONE), whatever stands on it.
    /// </summary>
    public bool TerrainBlocked(int x, int y)
    {
        int i = y * Width + x;
        if (i >= Kind.Length) return false;
        return Kind[i] is TileKind.Impassable or TileKind.Edge || Ground[i] == TerrainPassability.TypeNone;
    }

    public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
    public TerrainClass At(int x, int y) => Terrain[y * Width + x];
    public bool IsBlocked(int x, int y) => Blocked[y * Width + x];
    public bool IsWater(int x, int y) => Terrain[y * Width + x] == TerrainClass.Water;
}

/// <summary>A shared object descriptor (MapObjects/*.(AdvMapXxxShared).xdb).</summary>
public sealed class SharedDef
{
    public static readonly SharedDef Empty = new();

    public string Path = "";
    public string Tag = "";
    public string Type = "";
    public string? ModelPath;
    public List<(int X, int Y)> Blocked = new(), Active = new(), Passable = new(), Hole = new();
    public bool WaterBased, FlyPassable;
    public List<string> Messages = new();

    // Monster
    public string? Creature;
    // Artifact
    public string? ArtifactId;
    // Treasure
    public int MinResource, MaxResource;
    // Shrine
    public int ShrineLevel;
    public bool RunicMagic;
    public int MaxRunicMagicLevel;
    // Dwelling
    public List<string> DwellingCreatures = new();
    /// <summary>SAdvMapDwellingShared +0xf0 (guards): the creatures that guard the dwelling (the military posts).</summary>
    public List<string> DwellingGuards = new();
    public string? DwellingRandomType;
    // Town
    public string? TownType;
    public List<string> TownBuildingPaths = new();
    /// <summary>Items of the shared's Exterior <c>upgrades</c> list (-1: no exterior); world ids only (WORLD_IDS.md).</summary>
    public int TownExteriorUpgrades = -1;
    // Tent / border guard colour
    public int Color;
    // Abandoned mine guard variants (chance, stacks)
    public List<(int Chance, List<ArmySlot> Guards)> GuardVariants = new();

    public XElement? Raw;
}
