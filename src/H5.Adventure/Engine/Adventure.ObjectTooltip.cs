using H5.Adventure.Map;
using H5.Adventure.State;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Engine;

/// <summary>The NWorld tooltip record an object's ITooltiped vf0 returns.</summary>
public enum ObjTooltipKind
{
    /// <summary>SObjCommonTooltip (vtable 00e1564c, built by 004b5190): name, description, a marker line.</summary>
    Common,
    /// <summary>STooltipFlaggedInfo (00e10478, ctor 004536b0): name, description, owner, a dwelling line.</summary>
    Flagged,
    /// <summary>SAdvMineTooltip (00e50e98, ctor 008b6b40): name, description, owner, army, threat level.</summary>
    Mine,
    /// <summary>SAdvMapGarrisonTooltip (00e885c0, ctor 00c06760): name, owner, army, threat level.</summary>
    Garrison,
    /// <summary>SAdvMapShrineTooltip (00e71298, ctor 00a817d0; 0x44 bytes): name, spell circle, and once the player visited the spell with its notes.</summary>
    Shrine,
}

/// <summary>
/// How the tooltip army is listed (00b496d0 mode): 0 exact counts, 1 roughAmounts words (004bc930), 2 unknown (count −1,
/// no text: UNKNOWN_CREATURES_NUMBER), 3 disguised (every stack shows the 004bbeb0 creature, counts unknown).
/// </summary>
public enum ArmyDetail { Exact = 0, Rough = 1, Unknown = 2, Disguised = 3 }

/// <summary>
/// What an adventure-map object's hover tooltip carries for a viewer: the fields the per-class producers fill into
/// the NWorld tooltip records. Texts are file refs / RPGRoot text ids for the UI to resolve.
/// </summary>
public sealed class ObjTooltip
{
    public ObjTooltipKind Kind;
    /// <summary>Name (shared vf 0x94: messagesFileRef[0]) and the skill the witch hut appends (" (" skill ")").</summary>
    public string NameRef = "";
    public string? NameSkill;
    /// <summary>Description (00ce1820: messagesFileRef[1]; none with fewer than two entries).</summary>
    public string? DescRef;
    /// <summary>A description given by an RPGRoot id (abandoned mine ADVENTURE_ABANDONED_MINE_DESC_*).</summary>
    public string? DescRpg;
    /// <summary>The artifact whose own name / description the tooltip shows (004ed5c0 → 00ca6f70).</summary>
    public string? ArtifactId;
    /// <summary>The spell of the map artifact's instance (scroll / wand, ObjState.SpellId): 00ca6f70 → 00ca6d90 fills
    /// spell_name (and a wand's charges) from the instance the map object holds.</summary>
    public string? ArtifactSpell;
    /// <summary>The marker (SObjCommonTooltip +0x24 / STooltipFlaggedInfo +0x30) as an RPGRoot text id.</summary>
    public string? Mark;
    /// <summary>The owner shown (004fdb60), -1 for none.</summary>
    public int Owner = -1;
    public List<Stack>? Army;
    public ArmyDetail Detail = ArmyDetail.Rough;
    /// <summary>Threat level for the viewer's selected hero (004ea7a0), null when not computed.</summary>
    public int? Danger;
    /// <summary>The owner's dwelling line (009a6210: +0x3c shown, +0x40 count, +0x44 max).</summary>
    public bool DwellingLine;
    public int DwellingCount, DwellingMax;
    /// <summary>The dwarven warren's resource for the description's &lt;value=resource_type&gt; (count 1), null for none.</summary>
    public int? DescResource;
    /// <summary>The seer hut's active quest (004f2760): the description is the offer objective's own text (vf 0x28 = 00c5f980), given here.</summary>
    public string? DescText;
    /// <summary>Shrine record +0x18: the spell's circle (00a34330), 0 without a spell.</summary>
    public int ShrineLevel;
    /// <summary>Shrine record +0x31: the viewing player has visited the shrine (player vf 0xfc), so the spell is shown.</summary>
    public bool ShrineVisited;
    /// <summary>Shrine record +0x24 / +0x1c: the spell whose name and icon are shown (only with <see cref="ShrineVisited"/>).</summary>
    public string? ShrineSpell;
    /// <summary>Shrine record +0x30 (the selected hero knows the spell), +0x32 (he cannot learn it), +0x40 (a barbarian who has visited).</summary>
    public bool ShrineLearnt, ShrineCantLearn, ShrineHeroVisited;
}

public sealed partial class Adventure
{
    /// <summary>
    /// The building tooltip's marker group per building type: CAdvMapBuilding primary slot 0x20 = 00b01470 switches on
    /// the type (+0xec, tables 00b01908 / 00b018e8) and asks one vfunc; "" = no marker.
    /// </summary>
    public static string BuildingMarkGroup(string type) => type switch
    {
        // Player vf 0x104 (the player's object set +0xa8): cases 8, 9, 0x14, 0x44.
        "BUILDING_WATER_WHEEL" or "BUILDING_WINDMILL" or "BUILDING_MAGIC_SPRING" or "BUILDING_MYSTICAL_GARDEN" => "player_week",
        // Player vf 0xfc (the player's visited objects +0x84): cases 0xa, 0xd, 0xe, 0x39, 0x67.
        "BUILDING_LEAN_TO" or "BUILDING_WAGON" or "BUILDING_SKELETON" or "BUILDING_OBELISK" or "BUILDING_TOMB_OF_THE_WARRIOR" => "player",
        // Hero vf 0x210 (the stables flag): case 0xf.
        "BUILDING_STABLES" => "stables",
        // Hero vf 0x1fc (the next-battle bonus keyed on the object): cases 0x10–0x13, 0x15–0x18, 0x3c, 0x3e, 0x76, 0x77.
        "BUILDING_RALLY_FLAG" or "BUILDING_OASIS" or "BUILDING_LAKE_OF_SCARLET_SWAN" or "BUILDING_FONTAIN_OF_FORTUNE"
            or "BUILDING_FONTAIN_OF_YOUTH" or "BUILDING_FAERIE_RING" or "BUILDING_IDOL_OF_FORTUNE" or "BUILDING_TEMPLE"
            or "BUILDING_BUOY" or "BUILDING_MERMAIDS" or "BUILDING_NOMADS_SHAMAN" or "BUILDING_FORTUITOUS_SANCTUARY" => "hero_battle",
        // Hero vf 0x208 (drank from a well today): case 0x1c.
        "BUILDING_MAGIC_WELL" => "well",
        // Hero vf 0x1f4 (objects the hero visited): cases 0x32–0x36, 0x3b, 0x3d, 0x45, 0x65, 0x66, 0x6a.
        "BUILDING_STAR_AXIS" or "BUILDING_GARDEN_OF_REVELATION" or "BUILDING_MARLETTO_TOWER" or "BUILDING_MERCENARY_CAMP"
            or "BUILDING_LEARNING_STONE" or "BUILDING_TREE_OF_KNOWLEDGE" or "BUILDING_SIRENS" or "BUILDING_ARENA"
            or "BUILDING_SCHOOL_OF_MAGIC" or "BUILDING_WAR_ACADEMY" or "BUILDING_LIBRARY_OF_ENLIGHTENMENT" => "hero",
        // Case 0x37.
        "BUILDING_WITCH_HUT" => "witch_hut",
        _ => "",
    };

    /// <summary>
    /// The hover tooltip of a non-monster, non-hero, non-town object for <paramref name="viewer"/> with its selected hero
    /// <paramref name="selected"/> (the producers' arguments: hero interface (vf 0x14 → hero), player). Per class (the
    /// ITooltiped vf0 of each class, found through its vtable): default 004b5190 (treasure, prison, cartographer,
    /// shipyard, teleport, sign, tavern 00873aa0, hill fort 008b4290, sanctuary 00b49d00), building 00b01390 → 00b01470,
    /// sphinx 009cb850, keymaster tent 00bc94b0, flagged 004527e0 (flagged buildings, army holders, ships), dwelling
    /// 009a6660, mine 00b091d0, abandoned mine 008b5f20, garrison 00ca4ee0, artifact 004ed5c0, seer hut 004f2760, shrine
    /// 00a80a80. Null = no tooltip. <paramref name="ghostViewer"/>: the viewing player is of kind 2 (player vf 0x44 == 2,
    /// in ghost mode) — the army producers then list a non-team army in mode 3 (disguised, 00ca4ee0: mode =
    /// team ? 0 : kind 2 ? 3 : 1) without a threat level, and an artifact has no tooltip (004ed5c0).
    /// </summary>
    public ObjTooltip? ObjectTooltip(int viewer, HeroState? selected, MapObject o, bool ghostViewer = false)
    {
        var os = S.Obj(o.Index);
        var p = PlayerByIndex(viewer);
        var sh = o.Shared;
        int owner = os.Owner >= 0 ? os.Owner : o.Owner;
        // 00ce1730 / 00ce1820: a script override (OverrideObjectTooltipNameAndDescription, +0x94 / +0xa0) wins while
        // its path is non-empty; the producers that build their own description (abandoned mine, garrison, captured
        // warren) replace it below as they replace messagesFileRef[1].
        var t = new ObjTooltip
        {
            NameRef = os.TooltipName is { Length: > 0 } on ? on : sh.Messages.Count > 0 ? sh.Messages[0] : "",
            DescRef = os.TooltipDesc is { Length: > 0 } od ? od : sh.Messages.Count >= 2 ? sh.Messages[1] : null,
        };
        bool playerVisited = p != null && (p.VisitedObjects.Contains(o.Index) || os.VisitedBy.Contains(viewer));
        bool ally = owner >= 0 && Allied(owner, viewer);
        switch (o.Kind)
        {
            case ObjectKind.Tent:
            case ObjectKind.Building when sh.Type == "BUILDING_KEYMASTER_TENT":
                // 00bc94b0: the player's keys (vf 0x124, bit mask) hold the tent's colour 1..8 → ADVENTURE_KEYOBTAINED.
                t.Mark = sh.Color is >= 1 and <= 8 && p != null && p.Keys.Contains(sh.Color) ? "ADVENTURE_KEYOBTAINED" : "ADVENTURE_KEYNOTOBTAINED";
                return t;
            case ObjectKind.Sphinx:
                // 009cb850: player vf 0xfc → TT_VISITED / TT_NOT_VISITED.
                if (p != null) t.Mark = playerVisited ? "TT_VISITED" : "TT_NOT_VISITED";
                return t;
            case ObjectKind.Building:
                // 00b01390: the first test is the object's 4th virtual base (vbtable 00e64eb4 entry 4 = +0x114 → the base
                // at +0x118, vtable 00e64c84) slot 0 = 009ce520 → 004544f0, the SetObjectEnabled byte: an enabled building
                // takes the type switch 00b01470 (vf 0x20 of the object); a script-disabled one the default record with
                // player vf 0xfc → TT_VISITED / TT_NOT_VISITED (00ce08e0 always 0).
                if (ScriptHooks?.DisabledObjectMode(o) != null)
                {
                    if (p != null) t.Mark = playerVisited ? "TT_VISITED" : "TT_NOT_VISITED";
                    return t;
                }
                BuildingMark(t, o, os, p, selected, playerVisited);
                return t;
            case ObjectKind.Dwelling:
            {
                // 009a6660: shared type 0x54 / 0x5e / 0x5f (fire lake, refugee camp, elemental conflux) → the default.
                if (sh.Type is "BUILDING_FIRE_LAKE" or "BUILDING_REFUGEE_CAMP" or "BUILDING_ELEMENTAL_CONFLUX") return t;
                t.Kind = ObjTooltipKind.Flagged;
                t.Owner = owner;
                if (owner >= 0 && owner == viewer)
                {
                    // The owner: ADVENTURE_DWELLING_TOOLTIP_CREATURES_AVAILABLE when a creature count is > 0, else
                    // _NOT_AVAILABLE; 009a6210: count = the available creatures (+0x40), max (+0x44), line shown when max > 0.
                    int count = os.Available.Sum();
                    t.Mark = count > 0 ? "ADVENTURE_DWELLING_TOOLTIP_CREATURES_AVAILABLE" : "ADVENTURE_DWELLING_TOOLTIP_CREATURES_NOT_AVAILABLE";
                    t.DwellingCount = count;
                    // Max: 009a6210 sums the eight parts of each growth record of the dwelling's vf 0x10 = 009a64c0 (no
                    // moon week: 00bce140 is not called here) — one record per entry of the dwelling's list (only the
                    // offered creatures, 009a6040), weekly = the creature's WeeklyGrowth (+0xa8), the other parts 0.
                    int max = 0;
                    for (int i = 0; i < sh.DwellingCreatures.Count; i++)
                        if (!(os.DwellingOff is { } off && i < off.Length && off[i]) && Core.Creatures.TryGetValue(sh.DwellingCreatures[i], out var cd))
                            max += cd.WeeklyGrowth;
                    t.DwellingMax = max;
                    t.DwellingLine = t.DwellingMax > 0;
                }
                return t;
            }
            case ObjectKind.Mine:
            case ObjectKind.AbandonedMine:
            {
                // 00b091d0 / 008b5f20: SAdvMineTooltip; army mode 0 for the owner's team (00a85030), else 1.
                t.Kind = ObjTooltipKind.Mine;
                t.Owner = owner;
                if (o.Kind == ObjectKind.AbandonedMine)
                {
                    // 008b5f20: no messagesFileRef[1]; the mine's resource 2..6 picks the description (wood / ore: none).
                    t.DescRef = null;
                    t.DescRpg = os.ResourceKind switch
                    {
                        Purse.Mercury => "ADVENTURE_ABANDONED_MINE_DESC_MERCURY",
                        Purse.Crystal => "ADVENTURE_ABANDONED_MINE_DESC_CRYSTAL",
                        Purse.Sulfur => "ADVENTURE_ABANDONED_MINE_DESC_SULFUR",
                        Purse.Gem => "ADVENTURE_ABANDONED_MINE_DESC_GEM",
                        Purse.Gold => "ADVENTURE_ABANDONED_MINE_DESC_GOLD",
                        _ => null,
                    };
                }
                FillArmy(t, os, owner, viewer, selected, ally, ghostViewer);
                return t;
            }
            case ObjectKind.Garrison:
                // 00ca4ee0: name only (no description), owner, army (mode 0 for the team), threat level.
                t.Kind = ObjTooltipKind.Garrison;
                t.DescRef = null;
                t.Owner = owner;
                FillArmy(t, os, owner, viewer, selected, ally, ghostViewer);
                return t;
            case ObjectKind.Artifact:
                // 004ed5c0: one artifact → its own tooltip (00ca6f70: the artifact's name and description); none → none;
                // a viewer of kind 2 → none.
                if (ghostViewer) return null;
                if ((os.ArtifactId ?? o.ArtifactId ?? sh.ArtifactId) is not { Length: > 0 } a) return null;
                t.ArtifactId = a;
                if (HasInstanceSpell(a)) t.ArtifactSpell = os.SpellId;
                return t;
            case ObjectKind.Treasure:
            case ObjectKind.Prison:
            case ObjectKind.Cartographer:
            case ObjectKind.Shipyard:
            case ObjectKind.Sign:
            case ObjectKind.HillFort:
                // The default (004b5190 through primary slot 0x1c, 004b46e0).
                return t;
            case ObjectKind.SeerHut:
            {
                // 004f2760: the default record; with a quest (hut −0x28, the offer objectives) and a viewing player the
                // offer objective's state (hut −0x38 vf 0x10): 3 / 4 (handed in / failed) → the description is
                // messagesFileRef[3] (00ce14d0(3) → 006e34b0: empty when the list is shorter); any state but 1 (not
                // taken) → the objective's own text (vf 0x28 = 00c5f980: objective +0x48, the record's third text).
                if (o.Quest == null || p == null) return t;
                if (os.QuestDoneBy.Contains(viewer) || os.QuestFailedBy.Contains(viewer))
                    t.DescRef = sh.Messages.Count > 3 ? sh.Messages[3] : null;
                else if (os.QuestTakenBy.Contains(viewer))
                {
                    t.DescRef = null;
                    t.DescText = o.Quest.Objective.Description ?? "";
                }
                return t;
            }
            case ObjectKind.Shrine:
            {
                // 00a80a80: SAdvMapShrineTooltip — name, +0x18 the spell's circle (00a34330), +0x34 the description
                // (00ce1820) only for a runic shrine (shared +0xf0 RunicMagic). With a hero and a player whose visited
                // objects hold the shrine (player vf 0xfc): +0x31, the spell's name +0x24 (00a34d00) and icon +0x1c
                // (00a351a0); then for a barbarian (hero vf 0x258 == 8) only +0x40 = the hero visited it (vf 0x1f4);
                // otherwise +0x30 = the hero knows the spell (vf 0xdc and vf 0x158), and when he does not, +0x32 = he
                // cannot learn it (vf 0xe4 false).
                t.Kind = ObjTooltipKind.Shrine;
                if (!sh.RunicMagic) t.DescRef = null;
                var spell = os.SpellId;
                t.ShrineLevel = spell != null && Core.Spell(spell) is { } sd ? sd.Level : 0;
                if (selected == null || p == null || !playerVisited) return t;
                t.ShrineVisited = true;
                t.ShrineSpell = spell;
                if (selected.Class == "HERO_CLASS_BARBARIAN")
                {
                    t.ShrineHeroVisited = selected.VisitedOnce.Contains(o.Index);
                    return t;
                }
                // vf 0x158 = 00b526f0 on a stack entry {no artifact, the spell, no sources} (00a80c7d..00a80c9d): a known
                // spell the hero could not learn (vf 0xe4) shows as not learnt — and then +0x32, cannot learn.
                t.ShrineLearnt = spell != null && KnowsSpell(selected, spell) && BookEntryFollows(selected, spell, false);
                if (!t.ShrineLearnt) t.ShrineCantLearn = spell == null || !CanLearnSpell(selected, spell);
                return t;
            }
            case ObjectKind.DwarvenWarren:
                // 00457a30: the default record (00ce3700); with an owner (flagged part vf 4) and a resource held (+0x60 ≠ 7)
                // the description is messagesFileRef[4] (DescriptionCaptured) with resource_type = the resource's name
                // (009d0920 → 00ad5aa0) and resource_count = 1 (00457b44).
                if (owner >= 0 && os.ResourceKind is >= Purse.Ore and <= Purse.Gem)
                {
                    t.DescRef = sh.Messages.Count > 4 ? sh.Messages[4] : null;
                    t.DescResource = os.ResourceKind;
                }
                return t;
            default:
                if (owner >= 0)
                {
                    // 004527e0: STooltipFlaggedInfo with the owner (flagged buildings, army holders, ships).
                    t.Kind = ObjTooltipKind.Flagged;
                    t.Owner = owner;
                }
                return t;
        }
    }

    void BuildingMark(ObjTooltip t, MapObject o, ObjState os, PlayerState? p, HeroState? hero, bool playerVisited)
    {
        // 00b01470: a hero test needs the hero argument (ESI), a player test the player (EBX); nothing without it.
        static string Pick(bool v) => v ? "TT_VISITED" : "TT_NOT_VISITED";
        bool heroVisited = hero != null && (hero.VisitedOnce.Contains(o.Index) || hero.VisitedWeek.Contains(o.Index) || hero.VisitedDay.Contains(o.Index));
        switch (BuildingMarkGroup(o.Shared.Type))
        {
            case "player_week":
                // Player vf 0x104 = 004fd200: the viewing player's own mark (set +0xa4, filled by vf 0x108 at the visit,
                // see WeekMark) — another player's visit does not show.
                if (p != null) t.Mark = Pick(os.LastVisitWeek != 0 && os.LastVisitWeek == S.Week && os.VisitedBy.Contains(p.Index));
                break;
            case "player":
                if (p != null) t.Mark = Pick(playerVisited);
                break;
            case "stables":
                if (hero != null) t.Mark = Pick(hero.StablesThisWeek);
                break;
            case "hero_battle":
                if (hero != null) t.Mark = Pick(hero.VisitedSinceBattle.Contains(o.Index));
                break;
            case "well":
                if (hero != null) t.Mark = Pick(hero.DrankFromWellToday);
                break;
            case "hero":
                if (hero != null) t.Mark = Pick(heroVisited);
                break;
            case "witch_hut":
                // 00b01787: needs both. Player vf 0xfc → the name gets " (" skill ")" and, unless the hero visited, TT_NOT_LEARNED;
                // then hero vf 0x1f4 → TT_LEARNED.
                if (p == null || hero == null) break;
                if (playerVisited)
                {
                    // 00b00af0 with the hero (a Stronghold hero sees the counterpart); 008755e0(skill, 0) names it by its
                    // NameFileRef item 0 (the Basic name), as the client's skill name is read.
                    t.NameSkill = os.SkillId == null ? null : WitchHutSkillFor(hero.Class, os.SkillId);
                    if (!heroVisited) t.Mark = "TT_NOT_LEARNED";
                }
                if (heroVisited) t.Mark = "TT_LEARNED";
                break;
        }
    }

    /// <summary>
    /// A caravan's hover tooltip, CAdvMapCaravan's ITooltiped producer 00ce5d80: an SAdvMineTooltip record (ctor 008b6b40)
    /// with the caravan shared's name (vf 0x94: messagesFileRef[0]) and description (00ce1820: [1]), the owner's name
    /// (004fdb60, for a valid viewing player) and the army (00b496d0) with exact counts when the viewer is the caravan's
    /// owner (interface vf 0x24 = the player's vf 0x2c) or the selected hero has Scouting (hero vf 0x174(0x14) &gt; 0),
    /// rough words otherwise. The producer sets no threat level.
    /// </summary>
    public ObjTooltip CaravanTooltip(int viewer, HeroState? selected, CaravanState c)
    {
        var sh = Db.Catalog.Get(CaravanShared);
        bool exact = viewer == c.Owner || selected != null && selected.HasPerk("HERO_SKILL_SCOUTING");
        return new ObjTooltip
        {
            Kind = ObjTooltipKind.Mine,
            NameRef = sh.Messages.Count > 0 ? sh.Messages[0] : "",
            DescRef = sh.Messages.Count >= 2 ? sh.Messages[1] : null,
            Owner = PlayerByIndex(viewer) != null ? c.Owner : -1,
            Army = c.Army.Where(x => x is { Count: > 0 }).Select(x => x!).ToList(),
            Detail = exact ? ArmyDetail.Exact : ArmyDetail.Rough,
        };
    }

    void FillArmy(ObjTooltip t, ObjState os, int owner, int viewer, HeroState? selected, bool ally, bool ghostViewer)
    {
        var army = (owner < 0 ? os.Guards : os.Army.Where(x => x != null).Select(x => x!)).Where(x => x is { Count: > 0 }).ToList();
        t.Army = army;
        t.Detail = ally ? ArmyDetail.Exact : ghostViewer ? ArmyDetail.Disguised : ArmyDetail.Rough;
        // The threat level (004ea7a0) only for a viewer outside the team, not of kind 2, with a selected hero (004e9280).
        if (!ally && !ghostViewer && selected != null && selected.Owner == viewer) t.Danger = MonsterDanger(selected, army);
    }
}
