using H5.Core.Data;
using H5.Adventure.Map;

namespace H5.Adventure.Engine;

/// <summary>
/// The exe's world object ids (object +8, the key of every per-object stream) at a new game, as far as traced
/// (docs/rules/WORLD_IDS.md). Every rollback-managed object registers with the world's CRMVersionTracker through
/// 00450480: id = the counter +0x60 (1 first) unless the free stack +0x74..+0x78 has one, and that stack stays empty
/// until the first version commit 0050c550, which is the last statement of 0041ecd0 (0041f58a) — after every map
/// object. So at a new game a map object's id is 1 + the number of registrations before it. This model replays them
/// rule by rule (each tied to its exe address) and stops at the first construction whose count is not traced; the
/// ids before that point are what the trace gives, the rest are unknown (-1).
/// Not yet used by the game: the per-object streams keep the map index until the whole prefix is traced.
/// </summary>
public static class WorldIds
{
    /// <summary>One rule application: <paramref name="Count"/> registrations starting at <paramref name="First"/>.</summary>
    public readonly record struct Step(string What, string Exe, int First, int Count, int Object = -1);

    public sealed class Trace
    {
        public readonly List<Step> Steps = new();
        /// <summary>Per map object (by <see cref="MapObject.Index"/>): its own id (object +8), -1 when unknown.</summary>
        public int[] ObjectId = Array.Empty<int>();
        /// <summary>The next id after the last traced step.</summary>
        public int Next = 1;
        /// <summary>Why the replay stopped (null = every map object traced).</summary>
        public string? Gap;
        /// <summary>The map object the replay stopped at (-1 = none, or before the objects).</summary>
        public int GapObject = -1;
        /// <summary>
        /// The CHero ids (hero +8: the first registration of the hero chain 00b595a0 → 00b58dc0) by hero id, as far as
        /// traced: the map, prison and garrison heroes of the passes, then (<see cref="AfterPasses"/>) the reserve heroes
        /// and the pool heroes. The first hero of an id keeps it.
        /// </summary>
        public readonly Dictionary<string, int> HeroIds = new(StringComparer.Ordinal);
        /// <summary>Why the replay after the passes stopped before the end of the pool fill (null = traced to its end; also
        /// null while <see cref="Gap"/> is set, which stops it first).</summary>
        public string? AfterGap;
        /// <summary>The shared heroes (paths) the heroes pool holds (vf 0 = 00ce8570, keyed by the shared resource).</summary>
        internal readonly HashSet<string> Pool = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(string what, string exe, int count, int obj = -1)
        {
            Steps.Add(new Step(what, exe, Next, count, obj));
            Next += count;
        }
    }

    /// <summary>
    /// Registrations before the first map object that are the same for every map: the world and its constructor's
    /// objects (009978d0), the 8 player slots (00c9fa80), then 0041ecd0's world calls before 0041e600.
    /// </summary>
    public static readonly (string What, string Exe, int Count)[] FixedPrefix =
    {
        ("CWorld", "00997be4", 1),
        ("CTrigger x4 (world +0xdc: 4 slots)", "00997c38 -> 00a7f360 / 00a7f34a", 4),
        ("CObjectsNamesTable", "00c00240 / 00c00367", 1),
        ("CMagicSystem", "00a360d0 -> 00a35e50 / 00a360b4", 1),
        ("CAdvMapObjectGroups", "00450dc0 -> 00450ce0 / 00450da5", 1),
        ("CRiddlesPool", "00ced860 -> 00ced6a0 / 00ced76b", 1),
        ("CRumours", "008ea540 -> 008ea420 / 008ea4eb", 1),
        ("CMultiplexingLogger", "009c9fd0 -> 009c9ea0 / 009c9fb6", 1),
        ("CWorldVariablesTable", "0099e3c0 / 0099e483", 1),
        // 8 slots, used (004ffa50) or empty (004ffb60), both CPlayer 004ff2a0: player, 2 triggers (+0x164), AI info, heroes filter.
        ("8 x (CPlayer, CTrigger x2, CPlayerAIInformation, CHeroesFilter)", "00c9fb5x loop; 004ff6dd, 004ff728, 00c28e80, 00c06d6e", 40),
        ("CTemporaryObjectsPool (world vf 0x198)", "009934c0 -> 009a8690 / 009a8752", 1),
        // vf 0x12c: goals table + objectives system, 8 objective sets, the common set, the checker, 8 x (goals, goals, group).
        ("objectives (world vf 0x12c)", "009917c0 -> 00aff640; 00c615c0; 00afc000; 00aff380; 00c220d0", 36),
        ("CArtifactsGenerator (world vf 0x3c)", "00991830 -> 009cfa30 -> 009cf920", 1),
        ("CArtifactSetManager (world vf 0x1e4)", "00991870 -> 00b0a710 -> 00b0b350", 1),
        ("CHeroesPool (world vf 0x78)", "009918c0 -> 00ce8860 -> 00ce8740", 1),
    };

    /// <summary>One floor (world vf 0x24 = 00999a60): CWorldSyncSrc 00999500, its 11 object lists, CTerrain 004afdd0,
    /// CHeroTrace 00c040d0 + CDecalTargetsOption 00c053b0, then a CRMSyncBase per 8x8 terrain block (004aff50, C division).</summary>
    public static int FloorCount(int tilesX, int tilesY) => 15 + (tilesX / 8) * (tilesY / 8);

    // Layers of the map object constructors (fork rules in WORLD_IDS.md).
    const int Base = 4;            // 00ce1ac0: the object, CRMSyncBase, CRenderObject, CAnimatedCreature
    const int Interactive = 5;     // 004b5380: base + one CTrigger (004b5230)
    const int Flagged = 11;        // 00452ba0: interactive + visual object, 2 render pairs, a second CTrigger

    static readonly HashSet<string> GuardedBanks = new(StringComparer.Ordinal)
    {
        "BUILDING_CRYPT", "BUILDING_CYCLOPS_STOCKPILE", "BUILDING_NAGA_BANK", "BUILDING_PYRAMID", "BUILDING_DRAGON_UTOPIA",
        "BUILDING_DEMOLISH", "BUILDING_UNKEMPT", "BUILDING_DWARVEN_TREASURE", "BUILDING_BLOOD_TEMPLE", "BUILDING_TREANT_THICKET",
        "BUILDING_GARGOYLE_STONEVAULT", "BUILDING_SUNKEN_TEMPLE", "BUILDING_NAGA_TEMPLE",
    };

    /// <summary>
    /// What the replay needs from the game's set-up (the random picks of 0041d360 and the players of the world). Without
    /// it (<c>null</c>) every object that depends on one is a GAP. A member returning null means "not known exactly".
    /// </summary>
    public interface IFacts
    {
        /// <summary>0041ce20: world vf 0x68(owner) is a live player whose vf 0x6c is not 4 (our 0-based map player; -1 = PLAYER_NONE,
        /// for which the world's list has no player).</summary>
        bool? PlayerInGame(int mapPlayer);
        /// <summary>A random town (0041b5e0): the shared it is created from (<see cref="SharedDef.Empty"/> = none).</summary>
        SharedDef? RandomTown(MapObject o);
        /// <summary>A random dwelling (0041b9f0): whether one is created.</summary>
        bool? RandomDwelling(MapObject o);
        /// <summary>A random monster (0041ca20): whether a creature was picked (no object otherwise).</summary>
        bool? RandomMonster(MapObject o);
        /// <summary>A random artifact (0041bc30): the generator's pick ("" = none).</summary>
        string? RandomArtifact(MapObject o);
        /// <summary>An abandoned mine with guard variants (008b5840): the variant the tracker draw picks.</summary>
        int? MineVariant(MapObject o);
        /// <summary>A town's neutral default creature (TownTypesInfo NeutralCreature), null = none.</summary>
        string? TownNeutralCreature(string? townType);
        /// <summary>The CCreatures of a generated full army (vf 0x1f0(1) = 00b57de0) for this hero, null when a count
        /// depends on its tracker draw.</summary>
        int? GeneratedArmy(HeroInstance h);
        /// <summary>Skills.xdb index of a skill / perk id (-1 unknown).</summary>
        int SkillIndex(string id);
        /// <summary>A map ship (0041d86a..0041d8c5): whether 00c0f400 finds water at its position (x, y truncated) on its
        /// floor's terrain (<see cref="Map.TerrainPassability.IsWater"/>); null when the floor has no terrain data.</summary>
        bool? OnWater(MapObject o) => null;
        /// <summary>A HERO_CLASS_NONE placeholder map hero (0041ce20 → 0041cc60): whether it is filled by a campaign extra
        /// hero (game vf 0x54 and an extra left: the campaign record count +0x28); false = no hero, no object, no id.</summary>
        bool? PlaceholderFilled(MapObject o) => null;
        /// <summary>A filled placeholder (0041cc60): its registrations before the map object — the chain 009aafa0 → 009aa5f0,
        /// the army pass 009aa580 → 009aa440(…, 1) with the generated army when it is empty, the machines 009aa5a0 adds —,
        /// null when not known.</summary>
        int? PlaceholderHero(MapObject o) => null;
        /// <summary>The shared hero of the campaign extra that fills a placeholder (the CHero's, hero vf 0x250).</summary>
        HeroDef? PlaceholderDef(MapObject o) => null;
        /// <summary>0041ad00: the map heroes on a water tile (tile game info +8 == 2) whose town's ship shared exists
        /// (008e3500 → 008e3320, 11 registrations each).</summary>
        int? HeroShips() => null;
        /// <summary>0041c600: the CCreatures of a reserve hero's generated armies — with an empty army the chain's own
        /// (009aaed0's second army pass → 009a96d0), then vf 0x1f0(1) = 00b57de0's —, null when not known.</summary>
        int? ReserveArmy(HeroInstance h) => null;
        /// <summary>The pool build's list (00c9f410 → 00ce8220): the shared heroes in order (the map's AvailableHeroes, then
        /// the appended races; HEROES_ANY when that list is empty), null when not known.</summary>
        IReadOnlyList<HeroDef>? PoolList() => null;
    }

    /// <summary>
    /// The CHero chain (009aa5f0 → 00b595a0, fork rules 3.1-3.11 in WORLD_IDS.md): CHero, CRandomGenerator, CKillsCounter,
    /// (CKillsCounter + CAvenger with HERO_SKILL_AVENGER), CArmyPlacement, the war machines (catapult always, then
    /// ballista / first aid tent / ammo cart by flag, 009a94e0), a CArtifact per artifact (generator vf 0 009cf5f0) and
    /// <paramref name="armyPasses"/> × the army's CCreatures (009aa440). Null when the hero is a HERO_CLASS_NONE
    /// placeholder (0041cc60, not traced).
    /// </summary>
    public static int? HeroChain(HeroInstance h, int armyPasses)
    {
        if (h.Shared == null || h.ExeArmyCreatures < 0) return null;
        if (h.Class is "" or "HERO_CLASS_NONE") return null;
        const string Avenger = "HERO_SKILL_AVENGER";
        bool avenger = h.Shared.PrimarySkill?.SkillId == Avenger || h.Perks.Contains(Avenger)
            || h.Skills.Any(k => k.SkillId == Avenger && k.Mastery != 0);
        int machines = 1 + (h.Ballista ? 1 : 0) + (h.FirstAidTent ? 1 : 0) + (h.AmmoCart ? 1 : 0);
        return 5 + (avenger ? 2 : 0) + machines + h.Artifacts.Count(a => a.Length > 0) + armyPasses * h.ExeArmyCreatures;
    }

    /// <summary>Hero set-up vf 0x30 = 00b56cd0: a CArtifactCastingSource per WAND_OF_X (00ca7e40 type 3) and 4 CTriggers.</summary>
    static int SetUp30(HeroInstance h) => h.Artifacts.Count(a => a == "WAND_OF_X") + 4;

    /// <summary>OBJECTIVE_KIND_* in enum order (types.xml ObjectiveKind; the argument's type, +0x30).</summary>
    static readonly string[] ObjectiveKinds =
    {
        "OBJECTIVE_KIND_SCENARIO_INFO", "OBJECTIVE_KIND_MANUAL", "OBJECTIVE_KIND_STAY_UNDEFEATED", "OBJECTIVE_KIND_DEFEAT_ALL",
        "OBJECTIVE_KIND_CAPTURE_ALL_TOWNS", "OBJECTIVE_KIND_BUILD_GRAAL", "OBJECTIVE_KIND_ASSEMBLE_ARMY", "OBJECTIVE_KIND_COLLECT_RESOURCES",
        "OBJECTIVE_KIND_HERO_MUST_SURVIVE", "OBJECTIVE_KIND_CAPTURE_ANY_TOWN_IN_WEEK", "OBJECTIVE_KIND_CAPTURE_OBJECT",
        "OBJECTIVE_KIND_DEFEAT_NEUTRALS", "OBJECTIVE_KIND_DEFEAT_HERO", "OBJECTIVE_KIND_BUILD_BUILDING_IN_TOWN",
        "OBJECTIVE_KIND_OBTAIN_ARTIFACT", "OBJECTIVE_KIND_OPEN_BORDER_GUARD", "OBJECTIVE_KIND_ADVANCE_HEROES",
        "OBJECTIVE_KIND_KILL_CREATURES", "OBJECTIVE_KIND_DEFEND_OBJECT", "OBJECTIVE_KIND_CAPTURE_ANY_TOWN",
        "OBJECTIVE_KIND_CAPTURE_9_TOWNS", "OBJECTIVE_KIND_STAY_WITH_HEROES", "OBJECTIVE_KIND_BUILD_TOWN_LEVEL",
    };

    /// <summary>
    /// The registrations of one seer-hut CObjective (00c60eb0) of the given kind, in the constructor's order: the common
    /// objective's factory vf 0 = 00afbe20 makes a conditions factory (00b45b30, dies), its condition (00b45b70: one object
    /// for kinds 2..0x16, none for 0 and 1; kind 9 CAPTURE_ANY_TOWN_IN_WEEK is two: 00b45b70(0x13 CAPTURE_ANY_TOWN) wrapped in
    /// 00b45810(condition, 7), the 7-day time limit, at 00b45e22) and the common wrapper around it (00afbba0, only
    /// with a condition); with a condition one more each for Timeout / Holdout / CheckDelay ≥ 0 (00b45810 / 00b45900 /
    /// 00b459f0); the award effect (00a7e910); with TakeContribution a composite effect (00a7ea50) when the condition has
    /// a contribution (vf 0x18: kinds 6, 7 and 0xe; the others return 0 and the award effect is kept); the comments object
    /// (00c60c00) when ProgressCommentsFileRef has items (an empty list takes the condition's own vf 0x14, no object); the
    /// CTrigger (00a7f360); the objective itself.
    /// </summary>
    static int ObjectiveParts(int kind, MapObjective q, bool takeContribution, int comments)
    {
        bool condition = kind >= 2;
        int n = 1;
        if (condition) n += 2 + (kind == 9 ? 1 : 0) + (q.Timeout >= 0 ? 1 : 0) + (q.Holdout >= 0 ? 1 : 0) + (q.CheckDelay >= 0 ? 1 : 0);
        n += 1;
        if (takeContribution && kind is 6 or 7 or 0xe) n += 1;
        return n + comments + 2;
    }

    /// <summary>
    /// One map object of the passes (0041e570 → 0041d360, then 0041aad0 → 0041aa40 init): its registrations, the
    /// offset of its own id among them, and the rule's exe address; <c>Gap</c> set when the count is not traced.
    /// </summary>
    public static (int Count, int Own, string Exe, string? Gap) ObjectRule(MapObject o, IFacts? facts = null)
    {
        switch (o.Kind)
        {
            case ObjectKind.Static:     // 00a80000 = the base; none without a shared (0041a7a0)
                return (ReferenceEquals(o.Shared, SharedDef.Empty) ? 0 : Base, 0, "00a80000", null);
            case ObjectKind.Treasure:   // 00a83690 (a TREASURE_RANDOM picks a treasure first, 0041b350: still one object)
            case ObjectKind.Shrine: case ObjectKind.HillFort: case ObjectKind.Sphinx: case ObjectKind.Cartographer:
            case ObjectKind.Shipyard: case ObjectKind.Tent: case ObjectKind.Sign:
                return (Interactive, 0, "004b5380 (00a83690 / 00a80d10 / 008b46b0 / 009cb680 / 004b9330 / 00c23af0 / 00bc98f0 / 00b4ab70)", null);
            case ObjectKind.Prison:
            {
                // 00455ea0: a hero only when RandomHero == 0 and a PrisonedHero is set (00456134): 009aaed0 (two army passes),
                // then hero set-up vf 0x2c = 00b56f40 (00456185): vf 0x30's ids + a second skill pass, where perks 0x73 / 0xb5
                // make a creature (day-dependent: GAP), then a generated army when the army is empty (tracker draws: GAP).
                if (o.RandomHero || o.Hero == null) return (Interactive, 0, "00455ea0", null);
                var h = o.Hero;
                if (HeroChain(h, 2) is not { } chain) return (0, 0, "00455ea0 / 009aaed0", "a prison's hero: a HERO_CLASS_NONE placeholder (0041cc60) or an unread army");
                if (facts == null) return (0, 0, "00b56f40", "a prison's hero set-up: perk indices need the skill table");
                int gen = 0;
                if (h.ExeArmyCreatures == 0 && facts.GeneratedArmy(h) is not { } ga)
                    return (0, 0, "00456185 / 009a96d0", "a prison's hero with an empty army: a generated stack count depends on its tracker draw");
                else if (h.ExeArmyCreatures == 0) gen = facts.GeneratedArmy(h)!.Value;
                bool perkCreature = h.Perks.Concat(h.Skills.Select(k => k.SkillId)).Any(p => facts.SkillIndex(p) is 0x73 or 0xb5);
                if (perkCreature) return (0, 0, "00b56f40", "a prison's hero with perk 0x73 / 0xb5: its set-up creature depends on the day");
                return (Interactive + chain + SetUp30(h) + gen, 0, "00455ea0 / 009aaed0 / 00b56f40 / 009a96d0", null);
            }
            case ObjectKind.Building:
                return o.Shared.Type switch
                {
                    // 0041d86a..0041d8c5: the ship is made (008e3130: Flagged) only when 00c0f400 finds water — STerrainInfo (floor
                    // vf 0x5c → vf 8, +0x14): the four vertex levels (chunk 7, +0x28) all 0, else not under a TT_BIG_WATER
                    // layer (00c0f340) and the half-tile water mask (chunk 10, +0x48) above 0x8c; else "Remove ship on land".
                    "BUILDING_SHIP_GALEON" => facts?.OnWater(o) switch
                    {
                        true => (Flagged, 0, "0041d8be / 008e3130 / 00c0f400", null),
                        false => (0, 0, "0041d8be / 00c0f400", null),
                        null => (0, 0, "0041d8be / 008e3130", "a ship: the water test 00c0f400 needs the floor's terrain"),
                    },
                    "BUILDING_LIGHTHOUSE" or "BUILDING_DEN_OF_THIEVES" => (Flagged, 0, "00bca960", null),
                    { } t when GuardedBanks.Contains(t) => (Interactive + 1, 0, "009cc7e0 (second CTrigger 009cca54)", null),
                    _ => (Interactive, 0, "00b06640 / 00a32c10 / 00b4a2a0 / 00c24f10 / 00873d40 / 00ce27b0", null),
                };
            case ObjectKind.Mine: case ObjectKind.Garrison: case ObjectKind.DwarvenWarren:
                // 00b08230 / 00ce3550 holder; init 00b08a60 / 00ca4980 / 004578b0 → 00b08450: a CCreature per filled slot.
                return (Flagged + o.ExeGuardCreatures, 0, "00b09000 / 00ca4ae0 / 00457be0; init 00b08450 (004bd4d0)", null);
            case ObjectKind.Monster:
            {
                // 004effd0: base + trigger, min(7, creature + raw AdditionalStacks) CCreatures (004f0656), then a render pair
                // (004ef190) when the first stack is a live creature. A random monster (0041ca20) without a pick makes nothing.
                bool random = o.Creature == null && o.MonsterRandomLevel != 0;
                if (random && facts?.RandomMonster(o) is not { } made) return (0, 0, "0041ca20", "a random monster: its pick is not known");
                if (random && !facts!.RandomMonster(o)!.Value) return (0, 0, "0041ca20", null);
                int m = Math.Min(7, (o.Creature != null || random ? 1 : 0) + o.ExeAdditionalStackItems);
                return (Interactive + m + (m > 0 ? 2 : 0), 0, "004effd0 (004f0103, 004f0656, 004f06c9)", null);
            }
            case ObjectKind.Artifact:
            {
                // 0041bc30: ARTF_RANDOM_SPECIFIC (Type 4) makes no pick; init 004ec660: one CArtifact (generator vf 0 009cf5f0,
                // or directly for ArtifactID 0x35), + CArtifactCastingSource for WAND_OF_X (00ca8300 → 00ca7e40 → 00ca7ce0).
                if (o.Shared.Raw?.Element("Type")?.Value.Trim() == "ARTF_RANDOM_SPECIFIC")
                    return (Interactive + 1 + (o.ArtifactId == "WAND_OF_X" ? 1 : 0), 0, "0041bc30; init 004ec660 (00ca7ce0)", null);
                // Random (Type 0..3): the generator's pick is a CArtifact of its own first (009cf5ba; released, its id dies
                // unused), then the object of the picked artifact; no candidate = no object.
                if (facts?.RandomArtifact(o) is not { } pick) return (0, 0, "0041bc30", "a random artifact: its pick is not known");
                if (pick.Length == 0) return (0, 0, "0041bc30", null);
                return (1 + Interactive + 1 + (pick == "WAND_OF_X" ? 1 : 0), 1, "0041bc30 (009cf5ba); 004ece90; init 004ec660", null);
            }
            case ObjectKind.Stand:
            {
                // 008b28d0: base, then per StandShared States entry 008b2550 (render pair + visual), then 008b23e0 (the same).
                var states = o.Shared.Raw?.Element("States");
                if (o.Shared.Raw == null || states == null) return (0, 0, "008b28d0", "a stand without a parsed StandShared");
                return (Base + 3 * (states.Elements("Item").Count() + 1), 0, "008b28d0 / 008b2550 / 008b23e0", null);
            }
            case ObjectKind.SeerHut:
            {
                // 004f2b50: without an award (argument +0xa4 = 0) only the object.
                if (o.Quest?.AwardType is null or "" or "AWARD_NONE") return (Interactive, 0, "004f2b50", null);
                // With one: 2 CCommonObjective (00afbea0) — the first on a copy of the quest with Kind 1 (MANUAL), the second
                // on the quest's own Kind with IsHidden set; both with TakeContribution (+0x52) forced to 1. Its IInit 004f22e0
                // hands both to the common set (vf 0xc = 00afba60 → 00afb270), which makes one CObjective per player object
                // (00afb530 → 00c61460 → 00c60eb0; all 8 players have a set, 00aff680).
                var q = o.Quest.Objective;
                int kind = Array.IndexOf(ObjectiveKinds, q.Kind);
                if (kind < 0) return (0, 0, "00c60eb0", $"a seer hut quest of an unknown kind ({q.Kind})");
                // A Timeout / Holdout / CheckDelay the map leaves out keeps the record's default: -1 (the SAdvMapSeerHut constructor
                // 00a19a40 → 00a18e10: record +0x50 / +0x54 / +0x58 = -1, Kind +0x40 = 1; the reader 00adae90 only writes what is there).
                int comments = q.ProgressComments > 0 ? 1 : 0;
                int manual = ObjectiveParts(1, q, true, comments), own = ObjectiveParts(kind, q, true, comments);
                return (Interactive + 2 + 8 * (manual + own), 0, "004f2b50 / 004f22e0 / 00c60eb0", null);
            }
            case ObjectKind.Dwelling:
            {
                // 009a6a00 = Flagged; init 009a7700 → 009a71f0(week, full = 1) rebuilds the guard list: one stack per entry of
                // the shared's guards (004bd4d0 → 004bd2f0 → 00450480; the military posts). A random dwelling (0041b9f0) is one
                // dwelling or none.
                bool random = Adventure.RandomDwellingType(o) > 0;
                if (random && facts?.RandomDwelling(o) is not { } made) return (0, 0, "0041b9f0", "a random dwelling: its pick is not known");
                if (random && !facts!.RandomDwelling(o)!.Value) return (0, 0, "0041b9f0", null);
                int guards = o.Shared.DwellingGuards.Count(c => c.Length > 0 && c != "CREATURE_UNKNOWN");
                return (Flagged + guards, 0, "009a6a00 / init 009a7700 / 009a71f0", null);
            }
            case ObjectKind.AbandonedMine:
            {
                // 008b5d60 = Flagged; init 008b59d0 → 008b5840: no draw when the positive weights sum to 0, else the variant
                // T() % W picks gets a CCreature per filled slot k < 7 (00b08450).
                var vs = o.Shared.GuardVariants;
                if (vs.Sum(v => Math.Max(v.Chance, 0)) <= 0) return (Flagged, 0, "008b5d60 / 008b5840", null);
                if (facts?.MineVariant(o) is not { } vi) return (0, 0, "008b5840", "an abandoned mine: its guard variant (a tracker draw) is not known exactly");
                int n = vi < 0 || vi >= vs.Count ? 0 : vs[vi].Guards.Take(7).Count(g => g.Creature is { Length: > 0 } c && c != "CREATURE_UNKNOWN" && g.Count != 0);
                return (Flagged + n, 0, "008b5d60 / 008b5840 / 00b08450", null);
            }
            case ObjectKind.Town:
                return TownRule(o, facts);
            case ObjectKind.Hero:
            {
                // 0041cf10 → 0041ce20: nothing when the owner is not in the game; 0041c4b0(0) → 009aaed0 (two army passes, no
                // set-up on this path), then the map object 008e2640 (base 4) + its render pair 008df730.
                if (facts?.PlayerInGame(o.Owner) is not { } inGame) return (0, 0, "0041ce20", "a map hero: whether its owner is in the game is not known");
                if (!inGame) return (0, 0, "0041ce20", null);
                // 0041cc60 makes nothing (no registration before its early return) unless the game has a campaign extra
                // hero left for the placeholder (vf 0x54, record count +0x28); 0041ce20 then returns 0 (worldid7).
                if (o.Hero is { } ph && ph.Shared != null && ph.Class == "HERO_CLASS_NONE" && facts.PlaceholderFilled(o) == false)
                    return (0, 0, "0041ce20 / 0041cc60", null);
                // A filled one (worldid10): the hero 0041cc60 makes, then 0041cf10's map object 008e2640 (base 4) + 008df730 (2).
                if (o.Hero is { Shared: not null, Class: "HERO_CLASS_NONE" } && facts.PlaceholderFilled(o) == true)
                    return facts.PlaceholderHero(o) is { } ph2
                        ? (ph2 + Base + 2, ph2, "0041cc60 -> 009aafa0 / 009aa580 / 009aa5a0; 008e2640 / 008df730", null)
                        : (0, 0, "0041cc60 / 009a96d0", "a placeholder filled by a campaign extra: a generated stack count depends on its tracker draw");
                if (o.Hero == null || HeroChain(o.Hero, 2) is not { } chain)
                    return (0, 0, "0041ce20 / 0041cc60", "a map hero: a HERO_CLASS_NONE placeholder (0041cc60) or an unread hero");
                // 009aaed0's second army pass (009aa440 flag 1) → 009a96d0: an empty army is generated (vf 0x1f0(1)) in the chain.
                int gen = 0;
                if (o.Hero.ExeArmyCreatures == 0)
                {
                    if (facts.GeneratedArmy(o.Hero) is not { } ga)
                        return (0, 0, "009aaf14 / 009a96d0", "a map hero with an empty army: a generated stack count depends on its tracker draw");
                    gen = ga;
                }
                return (chain + gen + Base + 2, chain + gen, "009aaed0 (009a96d0); 008e2640 / 008df730", null);
            }
            default:
                return (0, 0, "0041d360", null);   // other type ids: nothing created
        }
    }

    /// <summary>
    /// A town (00cd6bc0; random 0041b5e0 first): Flagged, then (TownShared Type != 0 with an Exterior) 3 per Exterior
    /// <c>upgrades</c> item (render pair 008bb580 + visual 00cd7f80, 00cd5be0), CArmyPlacement, CTrigger, CHeroesFilter;
    /// init 00cd79d0: with a live owner the garrison hero (009aae90: one army pass, then set-up vf 0x30), one CCreature per
    /// garrison slot with a creature and a count &gt; 0, and when none was made in a neutral town one CCreature of
    /// TownTypesInfo NeutralCreature (00413550 +0xa0).
    /// </summary>
    static (int, int, string, string?) TownRule(MapObject o, IFacts? facts)
    {
        var shared = o.PlacedShared ?? o.Shared;
        if (shared.TownType == "TOWN_RANDOM_TYPE")
        {
            if (facts?.RandomTown(o) is not { } picked) return (0, 0, "0041b5e0", "a random town: its pick is not known");
            if (ReferenceEquals(picked, SharedDef.Empty)) return (0, 0, "0041b5e0", null);
            shared = picked;
        }
        if (shared.TownExteriorUpgrades < 0 && shared.Raw?.Element("Exterior") != null)
            return (0, 0, "00cd5be0", "a town whose Exterior could not be read");
        int n = Flagged + (shared.TownType != "TOWN_SPECIAL" && shared.TownExteriorUpgrades > 0 ? 3 * shared.TownExteriorUpgrades : 0) + 3;
        if (facts == null) return (0, 0, "00cd79d0", "a town's init: its owner and default garrison need the game");
        bool ownerAlive = facts.PlayerInGame(o.Owner) == true;
        if (ownerAlive && o.GarrisonHero is { } h)
        {
            if (HeroChain(h, 1) is not { } chain) return (0, 0, "00cd79d0 / 009aae90", "a town's hero: a HERO_CLASS_NONE placeholder or an unread hero");
            n += chain + SetUp30(h);
            if (h.ExeArmyCreatures == 0)
            {
                // 00cd79d0: town +0x6c's army empty → 009a96d0 → vf 0x1f0(1), after the garrison.
                if (facts.GeneratedArmy(h) is not { } ga) return (0, 0, "00cd79d0 / 009a96d0", "a town's hero with an empty army: a generated stack count depends on its tracker draw");
                n += ga;
            }
        }
        n += o.ExeTownGarrisonCreatures;
        // owner id (vf 4) 0 = PLAYER_NONE (our Owner -1).
        if (o.ExeTownGarrisonCreatures == 0 && o.Owner < 0 && facts.TownNeutralCreature(shared.TownType) != null) n++;
        return (n, 0, "00cd6bc0 / 00cd5be0 / init 00cd79d0", null);
    }

    /// <summary>
    /// Replays a new game's registrations for <paramref name="map"/> up to the first untraced count. The statics come
    /// first: pass 1 those whose shared has passableTiles (shared +0x78, reader 009ff010), pass 2 the others; pass 3
    /// every other object in list order.
    /// </summary>
    public static Trace Compute(AdvMap map, IFacts? facts = null, bool staticsOnly = false)
    {
        // By map index (a list edited after loading may skip or exceed positions).
        var t = new Trace { ObjectId = Enumerable.Repeat(-1, map.Objects.Count == 0 ? 0 : Math.Max(map.Objects.Count, map.Objects.Max(o => o.Index) + 1)).ToArray() };
        foreach (var (what, exe, n) in FixedPrefix) t.Add(what, exe, n);
        t.Add("floor 0", "00999a60 (0041e600)", FloorCount(map.TilesX, map.TilesY));
        if (map.HasUnderground) t.Add("floor 1 (map +0x54 underground)", "00999a60 (0041e600)", FloorCount(map.TilesX, map.TilesY));
        if (map.Warnings.Any(w => w.StartsWith("object ", StringComparison.Ordinal)))
        {
            t.Gap = "an object of the map failed to load: the list order is not the map's";
            return t;
        }
        bool IsStatic(MapObject o) => o.Kind == ObjectKind.Static && !ReferenceEquals(o.Shared, SharedDef.Empty);
        var order = map.Objects.Where(o => IsStatic(o) && o.Shared.Passable.Count > 0)
            .Concat(map.Objects.Where(o => IsStatic(o) && o.Shared.Passable.Count == 0))
            .Concat(staticsOnly ? Enumerable.Empty<MapObject>() : map.Objects.Where(o => o.Kind != ObjectKind.Static));
        foreach (var o in order)
        {
            var (n, own, exe, gap) = ObjectRule(o, facts);
            if (gap != null) { t.Gap = gap; t.GapObject = o.Index; return t; }
            if (n == 0) continue;
            t.ObjectId[o.Index] = t.Next + own;
            if (facts != null) NoteHero(t, o, t.Next, n, facts);
            t.Add($"#{o.Index} {o.Kind} {o.Shared.Type}", exe, n, o.Index);
        }
        if (!staticsOnly && facts != null) AfterPasses(t, map, facts);
        return t;
    }

    /// <summary>The CHero of a pass-3 object that makes one (its rule's order): a map hero's chain comes first (0041ce20 →
    /// 0041c4b0), a prison's after the prison (00455ea0), a garrison hero's after the town's own parts (00cd79d0).</summary>
    static void NoteHero(Trace t, MapObject o, int first, int n, IFacts facts)
    {
        switch (o.Kind)
        {
            case ObjectKind.Hero when (o.Hero?.Class == "HERO_CLASS_NONE" ? facts.PlaceholderDef(o) : o.Hero?.Shared) is { } d:
                t.HeroIds.TryAdd(d.Id, first);
                t.Pool.Add(d.SourcePath);                           // 0041ce20: pool vf 0
                break;
            case ObjectKind.Prison when !o.RandomHero && n > Interactive && o.Hero?.Shared is { } d:
                t.HeroIds.TryAdd(d.Id, first + Interactive);
                t.Pool.Add(d.SourcePath);                           // 00455ea0: pool vf 0
                break;
            case ObjectKind.Town when o.GarrisonHero?.Shared is { } d && facts.PlayerInGame(o.Owner) == true:
            {
                var shared = o.PlacedShared ?? o.Shared;
                if (shared.TownType == "TOWN_RANDOM_TYPE" && facts.RandomTown(o) is { } picked) shared = picked;
                // No pool add on this path (00cd79d0 → 009aae90, then 0063ee50: a CPtr store at town +0x6c), unlike 0041ce20,
                // 00455ea0 and 0041c600: the pool fill makes a CHero of its own for his shared when its list has it.
                t.HeroIds.TryAdd(d.Id, first + TownBase(shared));
                break;
            }
        }
    }

    /// <summary>A town's registrations before its garrison hero (00cd6bc0 / 00cd5be0): flagged, 3 per exterior upgrade, 3.</summary>
    static int TownBase(SharedDef shared) =>
        Flagged + (shared.TownType != "TOWN_SPECIAL" && shared.TownExteriorUpgrades > 0 ? 3 * shared.TownExteriorUpgrades : 0) + 3;

    /// <summary>
    /// After the passes, up to the end of the pool fill (0041e600 tail, then 0041ecd0; docs/rules/WORLD_IDS.md "After the
    /// passes"): the regions (per record of map +0xb0 whose floor exists: CAdvMapRegion 009972e0 + 3 CTriggers 00a7f3a0),
    /// CTileGameInfoMap (world vf 0x148), the map heroes' ships (0041ad00), the reserve heroes (0041c600: per map player
    /// 1..8 — every slot, in the game or not —, per ReserveHeroes entry that resolves: 0041c4b0 with the new game's flag 0
    /// → 009aaed0 (two army passes), set-up vf 0x30, player vf 0x16c (CHeroArmyRestoreResurrector), vf 0x1f0(1) the
    /// generated army; pool vf 0), ghost mode 00bc8910 (none outside it), then the pool fill 00ce8220: per list entry whose
    /// shared the pool does not hold (vf 0x14, keyed by the shared), 009aafa0 → 009aa5f0 with an editable cleared by
    /// 00420600 and combined (009a9cf0, mask 0 from 00420980) with the shared's own Editable (shared +0x168): CHero,
    /// CRandomGenerator, CKillsCounter (+ CKillsCounter, CAvenger with HERO_SKILL_AVENGER), CArmyPlacement, the catapult and
    /// the shared's Ballista / FirstAidTent / AmmoCart (009a94e0 on Editable +0x50..+0x52); no artifacts (009aa300 is
    /// 009aacb0's), no army, no set-up.
    /// </summary>
    static void AfterPasses(Trace t, AdvMap map, IFacts f)
    {
        if (t.Gap != null) return;
        // 0041e903..0041e92a: world vf 0x28(record +4) = 0098d230 indexes the floor list world +0x30 (empty from the world
        // constructor 009978d0; 00999a60 appends each floor it makes, 0099d300 at 00999ac4), so a floor the map does not
        // have (floor 1 without the underground byte, or any other) is null and the region is skipped: nothing made.
        int regions = map.RegionFloors.Count(floor => floor == 0 || floor == 1 && map.HasUnderground);
        t.Add($"{regions} regions (map +0xb0)", "0041e942 -> 00999040 -> 009972e0", 4 * regions);
        t.Add("CTileGameInfoMap (world vf 0x148)", "0041e9b1", 1);
        if (f.HeroShips() is not { } ships) { t.AfterGap = "the map heroes' ships (0041ad00)"; return; }
        t.Add($"{ships} map heroes' ships", "0041ad00 -> 008e3500 -> 008e3320", 11 * ships);
        for (int p = 0; p < Math.Min(map.Players.Count, 8); p++)
        {
            var mp = map.Players[p];
            if (mp.ReserveHeroes.Count != mp.ReserveHeroInstances.Count)
            { t.AfterGap = $"player {p + 1}: a reserve entry that is not an AdvMapHero record with a shared hero (0041c600 / 00420bd0)"; return; }
            foreach (var hi in mp.ReserveHeroInstances)
            {
                if (hi.Shared is not { } d || HeroChain(hi, 2) is not { } chain)
                { t.AfterGap = $"player {p + 1}: a reserve hero without a shared hero, a placeholder or an unread army"; return; }
                if (f.ReserveArmy(hi) is not { } army)
                { t.AfterGap = $"reserve hero {d.Id}: the generated army (vf 0x1f0(1)) is not known"; return; }
                t.HeroIds.TryAdd(d.Id, t.Next);
                t.Pool.Add(d.SourcePath);
                t.Add($"reserve hero {d.Id} (player {p + 1})", "0041c6d9 -> 009aaed0; vf 0x30; player vf 0x16c; vf 0x1f0(1)",
                    chain + SetUp30(hi) + 1 + army);
            }
        }
        if (f.PoolList() is not { } list) { t.AfterGap = "the pool build's list (00c9f410)"; return; }
        foreach (var d in list)
        {
            if (t.Pool.Contains(d.SourcePath)) continue;
            t.Pool.Add(d.SourcePath);
            const string Avenger = "HERO_SKILL_AVENGER";
            bool avenger = d.PrimarySkill?.SkillId == Avenger || d.Perks.Contains(Avenger)
                || d.Skills.Any(k => k.SkillId == Avenger && k.Mastery != 0);
            int n = 5 + (avenger ? 2 : 0) + 1 + (d.Ballista ? 1 : 0) + (d.FirstAidTent ? 1 : 0) + (d.AmmoCart ? 1 : 0);
            t.HeroIds.TryAdd(d.Id, t.Next);
            t.Add($"pool hero {d.Id}", "00ce8220 -> 009aafa0 -> 009aa5f0", n);
        }
    }
}
