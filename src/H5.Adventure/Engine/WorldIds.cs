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
    /// One map object of the third pass (0041e570 → 0041d360, then 0041aad0 → 0041aa40 init): its registrations, the
    /// offset of its own id among them, and the rule's exe address; <c>Gap</c> set when the count is not traced.
    /// </summary>
    public static (int Count, int Own, string Exe, string? Gap) ObjectRule(MapObject o)
    {
        switch (o.Kind)
        {
            case ObjectKind.Treasure:   // 00a83690 (a TREASURE_RANDOM picks a treasure first, 0041b350: still one object)
            case ObjectKind.Shrine: case ObjectKind.HillFort: case ObjectKind.Sphinx: case ObjectKind.Cartographer:
            case ObjectKind.Shipyard: case ObjectKind.Tent: case ObjectKind.Sign:
                return (Interactive, 0, "004b5380 (00a83690 / 00a80d10 / 008b46b0 / 009cb680 / 004b9330 / 00c23af0 / 00bc98f0 / 00b4ab70)", null);
            case ObjectKind.Prison:     // 00455ea0: a hero only when RandomHero == 0 and a PrisonedHero is set (00456134)
                return !o.RandomHero && o.Hero != null
                    ? (0, 0, "00455ea0 / 00456134", "a prison's hero (009aaed0): wand charge objects and the generated army not traced")
                    : (Interactive, 0, "00455ea0", null);
            case ObjectKind.Building:
                return o.Shared.Type switch
                {
                    "BUILDING_SHIP_GALEON" => (0, 0, "0041d8be / 008e3130", "a ship: made only on a water tile (00c0f400), not modelled"),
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
                // (004ef190) when the first stack is a live creature.
                int m = Math.Min(7, (o.Creature != null || o.MonsterRandomLevel != 0 ? 1 : 0) + o.ExeAdditionalStackItems);
                return (Interactive + m + (m > 0 ? 2 : 0), 0, "004effd0 (004f0103, 004f0656, 004f06c9)", null);
            }
            case ObjectKind.Artifact:
            {
                // 0041bc30: ARTF_RANDOM_SPECIFIC (4) makes no pick; init 004ec660: one CArtifact, + CArtifactCastingSource for WAND_OF_X.
                if (o.Shared.Raw?.Element("Type")?.Value.Trim() != "ARTF_RANDOM_SPECIFIC")
                    return (0, 0, "0041bc30", "a random artifact: the picked artifact (a wand adds an id) depends on the draw");
                return (Interactive + 1 + (o.ArtifactId == "WAND_OF_X" ? 1 : 0), 0, "0041bc30; init 004ec660 (00ca7ce0)", null);
            }
            case ObjectKind.Stand:
            {
                // 008b28d0: base, then per StandShared States entry 008b2550 (render pair + visual), then 008b23e0 (the same).
                var states = o.Shared.Raw?.Element("States");
                if (o.Shared.Raw == null || states == null) return (0, 0, "008b28d0", "a stand without a parsed StandShared");
                return (Base + 3 * (states.Elements("Item").Count() + 1), 0, "008b28d0 / 008b2550 / 008b23e0", null);
            }
            case ObjectKind.SeerHut:
                return (0, 0, "004f2b50 / init 004f22e0", "a seer hut: its init (IInitializableObject 004f22e0) has unresolved virtual calls");
            case ObjectKind.Dwelling:
                return (0, 0, "009a6a00 / init 009a7700", "a dwelling: its guards are made when world +0x58 (the week in effect) is set at map load — not traced");
            case ObjectKind.AbandonedMine:
                return (0, 0, "008b5d60 / init 008b59d0", "an abandoned mine: its guard army is a tracker draw over the shared's list");
            case ObjectKind.Town:
                return (0, 0, "00cd6bc0 / init 00cd79d0", "a town: Exterior upgrades not parsed, the neutral default garrison not traced");
            case ObjectKind.Hero:
                return (0, 0, "0041cf10", "a map hero: wand charge objects (00ca7e40) and the generated army count not traced");
            default:
                return (0, 0, "0041d360", $"object kind {o.Kind} not modelled");
        }
    }

    /// <summary>Replays a new game's registrations for <paramref name="map"/> up to the first untraced count.</summary>
    public static Trace Compute(AdvMap map)
    {
        var t = new Trace { ObjectId = Enumerable.Repeat(-1, map.Objects.Count).ToArray() };
        foreach (var (what, exe, n) in FixedPrefix) t.Add(what, exe, n);
        t.Add("floor 0", "00999a60 (0041e600)", FloorCount(map.TilesX, map.TilesY));
        if (map.HasUnderground) t.Add("floor 1 (map +0x54 underground)", "00999a60 (0041e600)", FloorCount(map.TilesX, map.TilesY));
        if (map.Warnings.Any(w => w.StartsWith("object ", StringComparison.Ordinal)))
        {
            t.Gap = "an object of the map failed to load: the list order is not the map's";
            return t;
        }
        // Passes 1 and 2 (0041e769 / 0041e83c): the statics (00a80000 = the base). Their split by the shared's +0x78 list
        // is not identified, so their own ids are not given, only their total; a static without a shared makes none (0041a7a0).
        int statics = map.Objects.Count(o => o.Kind == ObjectKind.Static && !ReferenceEquals(o.Shared, SharedDef.Empty));
        t.Add($"{statics} statics (passes 1-2)", "0041e769 / 0041e83c -> 00a80000", statics * Base);
        // Pass 3 (0041e8bb): every other object in list order.
        foreach (var o in map.Objects)
        {
            if (o.Kind == ObjectKind.Static) continue;
            var (n, own, exe, gap) = ObjectRule(o);
            if (gap != null) { t.Gap = gap; t.GapObject = o.Index; return t; }
            t.ObjectId[o.Index] = t.Next + own;
            t.Add($"#{o.Index} {o.Kind} {o.Shared.Type}", exe, n, o.Index);
        }
        return t;
    }
}
