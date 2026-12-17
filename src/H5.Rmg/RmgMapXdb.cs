using System.Globalization;
using System.Text;

namespace H5.Rmg;

/// <summary>
/// The XML the exe's xdb serialiser writes (the save path of 0x00908da0: "AdvMapDesc", "/map.xdb"): a UTF-8 declaration,
/// tab indentation, CRLF line ends, an element without children and without text as &lt;Tag/&gt;, references as
/// href attributes, floats as printf "%g".
/// </summary>
public sealed class XdbXmlWriter
{
    readonly StringBuilder _sb = new();
    int _depth;

    public XdbXmlWriter() => _sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n");

    void Line(string s) { _sb.Append('\t', _depth).Append(s).Append("\r\n"); }
    public XdbXmlWriter Open(string tag, string? attrs = null) { Line("<" + tag + (attrs == null ? "" : " " + attrs) + ">"); _depth++; return this; }
    public XdbXmlWriter Close(string tag) { _depth--; Line("</" + tag + ">"); return this; }
    public XdbXmlWriter Empty(string tag) { Line("<" + tag + "/>"); return this; }
    public XdbXmlWriter Leaf(string tag, string? value) => string.IsNullOrEmpty(value) ? Empty(tag) : Raw("<" + tag + ">" + Escape(value) + "</" + tag + ">");
    public XdbXmlWriter Leaf(string tag, int value) => Raw("<" + tag + ">" + value.ToString(CultureInfo.InvariantCulture) + "</" + tag + ">");
    public XdbXmlWriter Leaf(string tag, bool value) => Raw("<" + tag + ">" + (value ? "true" : "false") + "</" + tag + ">");
    public XdbXmlWriter Leaf(string tag, float value) => Raw("<" + tag + ">" + G(value) + "</" + tag + ">");
    public XdbXmlWriter Href(string tag, string href) => Raw("<" + tag + " href=\"" + Escape(href) + "\"/>");
    public XdbXmlWriter Raw(string line) { Line(line); return this; }
    /// <summary>An empty list as &lt;Tag/&gt;, else the items between &lt;Tag&gt; and &lt;/Tag&gt;.</summary>
    public XdbXmlWriter List<T>(string tag, IReadOnlyCollection<T> items, Action<T> item)
    {
        if (items.Count == 0) return Empty(tag);
        Open(tag);
        foreach (var i in items) item(i);
        return Close(tag);
    }
    /// <summary>A trigger's empty action (CaptureTrigger, NewDayTrigger, ...).</summary>
    public XdbXmlWriter Trigger(string tag) => Open(tag).Open("Action").Empty("FunctionName").Close("Action").Close(tag);

    public override string ToString() => _sb.ToString();

    static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    /// <summary>printf("%g", (double)f): 6 significant digits, trailing zeros dropped, exponent form below 1e-4 and from 1e6.</summary>
    public static string G(float f) => G((double)f);
    public static string G(double v)
    {
        if (v == 0) return BitConverter.DoubleToInt64Bits(v) < 0 ? "-0" : "0";
        if (double.IsNaN(v) || double.IsInfinity(v)) return v.ToString(CultureInfo.InvariantCulture);
        string e = v.ToString("E5", CultureInfo.InvariantCulture);       // d.dddddE+xxx, correctly rounded
        int exp = int.Parse(e[(e.IndexOf('E') + 1)..], CultureInfo.InvariantCulture);
        if (exp < -4 || exp >= 6)
        {
            string mant = e[..e.IndexOf('E')];
            if (mant.Contains('.')) mant = mant.TrimEnd('0').TrimEnd('.');
            return mant + "e" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString("00", CultureInfo.InvariantCulture).PadLeft(3, '0');
        }
        string fx = v.ToString("F" + (5 - exp).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        if (fx.Contains('.')) fx = fx.TrimEnd('0').TrimEnd('.');
        return fx;
    }
}

/// <summary>
/// What the save adds to a generated map: the map name (screen MapNameEdit read back by 0x00798290; Create fills an empty edit with the MapNamePattern name, RmgMapName),
/// the folder GUID (sRMGProps.RMGguid), the EP_GENERATE_MINIMAP option, and how often the screen has saved this map
/// (each save 0x00908da0 makes `players` new caption files, numbered on from the earlier ones). <c>Earlier</c>: the name
/// and time of each earlier save of this map — their caption files stay in the map folder as written then;
/// <c>GeneratedAt</c>: when the generation wrote its files (the zip's entry times, RmgMapSave.EntryTime).
/// </summary>
public sealed record RmgSaveInfo(string MapName, string Guid, bool Minimap = true, int Saves = 1,
    IReadOnlyList<(string Name, DateTime Time)>? Earlier = null, DateTime? GeneratedAt = null);

/// <summary>
/// map.xdb of a generated map, as 0x0090cb00 builds the AdvMapDesc (its fields set by path on a default-constructed
/// document) and 0x0090a980 / 0x00908da0 complete and save it. Field order and defaults are the serialiser's, as the
/// stock reference maps show them (14 maps byte for byte, test <c>WritesTheReferenceMapXdb</c>).
/// </summary>
public static class RmgMapXdb
{
    static readonly string[] Monsters = { "MONSTER_LEVEL_WEAK", "MONSTER_LEVEL_MEDIUM", "MONSTER_LEVEL_STRONG", "MONSTER_LEVEL_VERY_STRONG", "MONSTER_LEVEL_IMPOSSIBLE" };
    static readonly string[] Levels = { "MISERABLE", "LITTLE", "NORMAL", "LOTS", "MUCH" };
    static readonly string[] Sizes = { "MAP_SIZE_TINY", "MAP_SIZE_SMALL", "MAP_SIZE_MEDIUM", "MAP_SIZE_LARGE", "MAP_SIZE_EXTRALARGE", "MAP_SIZE_HUGE", "MAP_SIZE_IMPOSSIBLE" };
    static readonly string[] Waters = { "WATER_NONE", "WATER_PRESENT", "WATER_ISLAND_MAP" };

    public static string TownName(int race) => race switch
    {
        3 => "TOWN_HEAVEN", 4 => "TOWN_PRESERVE", 5 => "TOWN_ACADEMY", 6 => "TOWN_DUNGEON", 7 => "TOWN_NECROMANCY",
        8 => "TOWN_INFERNO", 9 => "TOWN_FORTRESS", 10 => "TOWN_STRONGHOLD", 2 => "TOWN_NO_TYPE", _ => "TOWN_RANDOM",
    };

    static string Ref(string path, string root) => "/" + path.TrimStart('/') + "#xpointer(/" + root + ")";

    public static string Write(RmgResult r, RmgSaveInfo save)
    {
        var g = r.Generator;
        var o = g.Options;
        var w = new XdbXmlWriter();
        w.Open("AdvMapDesc");
        w.Leaf("CustomGameMap", true).Leaf("Version", 3).Leaf("TileX", g.W).Leaf("TileY", g.H)
         .Leaf("HasUnderground", g.HasUnderground).Leaf("HasSurface", true).Leaf("InitialFloor", 0);
        // The objects in creation order (0x009145b0 appends each to "objects").
        var names = new Dictionary<RmgObject, string>(ReferenceEqualityComparer.Instance);
        foreach (var x in r.Objects) names[x] = "item_" + x.ItemId.ToString(CultureInfo.InvariantCulture);
        if (r.Objects.Count == 0) w.Empty("objects");
        else
        {
            w.Open("objects");
            foreach (var x in r.Objects) WriteObject(w, r, x, names);
            w.Close("objects");
        }
        WriteTail(w, r, save);
        w.Close("AdvMapDesc");
        return w.ToString();
    }

    static string TypeOf(string sharedTag) => sharedTag.EndsWith("Shared", StringComparison.Ordinal) ? sharedTag[..^6] : sharedTag;

    static void WriteObject(XdbXmlWriter w, RmgResult r, RmgObject x, IReadOnlyDictionary<RmgObject, string> names)
    {
        string type = TypeOf(x.Def.Tag);
        w.Open("Item", $"href=\"#n:inline({type})\" id=\"{names[x]}\"");
        w.Open(type);
        w.Open("Pos").Leaf("x", x.X).Leaf("y", x.Y).Leaf("z", 0).Close("Pos");
        w.Leaf("Rot", x.Rot).Leaf("Floor", x.Floor).Empty("Name").Empty("CombatScript");
        w.List("pointLights", x.PointLights, l =>
        {
            w.Open("Item");
            w.Open("Pos").Leaf("x", l.X).Leaf("y", l.Y).Leaf("z", l.Z).Close("Pos");
            if (l.Color is { } c) w.Open("Color").Leaf("x", c.R).Leaf("y", c.G).Leaf("z", c.B).Close("Color");
            else w.Open("Color").Leaf("x", 0).Leaf("y", 0).Leaf("z", 0).Close("Color");
            w.Leaf("Radius", l.Radius);
            w.Close("Item");
        });
        w.Href("Shared", Ref(x.Shared, x.Def.Tag));
        string owner = x.Owner >= 0 ? "PLAYER_" + (x.Owner + 1) : "PLAYER_NONE";
        switch (type)
        {
            case "AdvMapStatic":
                w.Leaf("IsRemovable", false).Leaf("TerrainAligned", false).Leaf("ScalePercent", 100);
                break;
            case "AdvMapTreasure":
                // 0x00915010: IsCustom and Amount only with a non-zero amount.
                w.Leaf("IsCustom", x.Amount != 0).Leaf("Amount", x.Amount).Href("MessageFileRef", "");
                break;
            case "AdvMapMonster":
                w.Leaf("Custom", true).Leaf("Amount", x.Amount).Leaf("Amount2", 0)
                 .Leaf("AttackType", "ATTACK_ANY").Leaf("MoveType", "MOVE_ANY").Leaf("DoesNotGrow", false)
                 .Href("MessageFileRef", "").Empty("Script");
                Resources(w);
                w.Leaf("ArtifactID", "ARTIFACT_NONE")
                 .Leaf("Mood", x.TwoStack ? "MONSTER_MOOD_HOSTILE" : "MONSTER_MOOD_WILD")
                 .Leaf("Courage", "MONSTER_COURAGE_CAN_FLEE_JOIN").Leaf("AllowQuickCombat", true).Leaf("DoesNotDependOnDifficulty", false);
                w.List("AdditionalStacks", x.AdditionalStacks, s =>
                    w.Open("Item").Leaf("Creature", s.Creature).Leaf("CustomAmount", true).Leaf("Amount", s.Count).Leaf("Amount2", 0).Close("Item"));
                w.Href("SingleMonsterNameFileRef", "").Href("MultipleMonstersNameFileRef", "").Leaf("RacesRandomGroupID", 0).Empty("relationsOverrides");
                break;
            case "AdvMapMine":
                w.Leaf("PlayerID", owner).Trigger("CaptureTrigger").Empty("armySlots").Leaf("CreatureSwapBlockedForAI", false);
                break;
            case "AdvMapDwelling":
            {
                w.Leaf("PlayerID", owner).Trigger("CaptureTrigger").Leaf("RandomCreatures", false);
                w.List("creaturesEnabled", x.CreaturesEnabled ?? Array.Empty<int>(), v => w.Leaf("Item", v));
                var town = x.LinkToTown;
                w.Leaf("RndSource", town != null ? "RND_TOWN" : "RND_NONE").Leaf("LinkToPlayer", "PLAYER_NONE");
                if (town != null) w.Href("LinkToTown", $"#xpointer(id({names[town]})/AdvMapTown)"); else w.Empty("LinkToTown");
                break;
            }
            case "AdvMapShrine":
                w.Leaf("SpellID", "SPELL_NONE");
                break;
            case "AdvMapArtifact":
                w.Empty("armySlots").Href("MessageFileRef", "").Leaf("spellID", "SPELL_NONE")
                 .Leaf("RandomShiftRadius", x.RandomShiftRadius).Leaf("untransferable", false);
                break;
            case "AdvMapPrison":
                w.Empty("PrisonedHero").Leaf("RandomHero", true);
                break;
            case "AdvMapShipyard":
                var st = x.ShipTile ?? (0, 0);
                w.Open("ShipTile").Leaf("x", st.X).Leaf("y", st.Y).Close("ShipTile");
                break;
            case "AdvMapBuilding":
                w.Leaf("PlayerID", owner).Trigger("CaptureTrigger").Leaf("GroupID", x.GroupId ?? 0).Empty("showCameras");
                break;
            case "AdvMapTown":
                WriteTown(w, x, owner);
                break;
            case "AdvMapAbanMine":
                // The placer 0x00920630 → 0x009151c0 (after the common writer 0x009145b0) sets "AvailableResources" to 7
                // items 0, 0, 1, 1, 1, 1, 1 (no wood or ore); descriptor 0x00a01fa0; field order from the authored maps.
                w.List("AvailableResources", new[] { 0, 0, 1, 1, 1, 1, 1 }, v => w.Leaf("Item", v)).Trigger("CaptureTrigger");
                break;
            case "AdvMapCartographer":
                // Descriptor 0x00a01350 (Shared, CaptureTrigger, Cost); constructor 0x00a19450 sets Cost (+0x98) to 4000;
                // the generator sets neither (no "Cost" path outside the descriptor).
                w.Trigger("CaptureTrigger").Leaf("Cost", 4000);
                break;
            default:
                // No other type comes out of the generator (every template at its listed sizes, both data sets): the
                // common part only.
                break;
        }
        w.Close(type);
        w.Close("Item");
    }

    static void Resources(XdbXmlWriter w) =>
        w.Open("Resources").Leaf("Wood", 0).Leaf("Ore", 0).Leaf("Mercury", 0).Leaf("Crystal", 0).Leaf("Sulfur", 0).Leaf("Gem", 0).Leaf("Gold", 0).Close("Resources");

    static void WriteTown(XdbXmlWriter w, RmgObject x, string owner)
    {
        w.Leaf("PlayerID", owner).Trigger("CaptureTrigger").Trigger("HeroDeployTrigger");
        w.Open("ShipTile").Leaf("x", 0).Leaf("y", 0).Close("ShipTile");
        if (x.Specialization is { Length: > 0 } sp) w.Href("Specialization", Ref(sp, "TownSpecialization")); else w.Empty("Specialization");
        // 0x00923e50: a town hall (BLD_UPG_4) on every town, a tavern (BLD_UPG_5) on a player's.
        w.Open("buildings");
        w.Open("Item").Leaf("Type", "TB_TOWN_HALL").Leaf("InitialUpgrade", "BLD_UPG_1").Leaf("MaxUpgrade", "BLD_UPG_4").Close("Item");
        if (x.Owner >= 0) w.Open("Item").Leaf("Type", "TB_TAVERN").Leaf("InitialUpgrade", "BLD_UPG_1").Leaf("MaxUpgrade", "BLD_UPG_5").Close("Item");
        w.Close("buildings");
        w.Open("Editable").Href("NameFileRef", "").Href("BiographyFileRef", "").Close("Editable");
        w.List("armySlots", x.Garrison, s => w.Open("Item").Leaf("Creature", s.Creature).Leaf("Count", s.Count).Close("Item"));
        w.Empty("spellIDs").Href("CaptionFileRef", "").Empty("GarrisonHero").Empty("Script")
         .Leaf("RndSource", "RND_NONE").Leaf("LinkToPlayer", "PLAYER_NONE").Empty("LinkToTown")
         .Leaf("CanCaptureOnlyNotVisit", false).Leaf("AllowQuickCombat", true);
        w.Open("CreaturesUpgradesFilter").Empty("ForbiddenBasicUpgradeTiers").Empty("ForbiddenAlterUpgradeTiers")
         .Empty("NotUpgradeable").Empty("ForbiddenUpgrades").Close("CreaturesUpgradesFilter");
        w.Leaf("GarrisonBlockedForAI", false).Empty("BannedRaces");
    }

    // ------------------------------------------------------------------ the document after "objects"

    static void Objective(XdbXmlWriter w, string caption, string desc, string kind, bool scenario, bool visible = true, bool extraFlags = false)
    {
        w.Open("Item");
        w.Empty("Name").Href("CaptionFileRef", caption).Href("ObscureCaptionFileRef", "").Href("DescriptionFileRef", desc)
         .Empty("ProgressCommentsFileRef").Leaf("Kind", kind).Empty("Parameters").Leaf("Timeout", -1).Leaf("Holdout", -1)
         .Leaf("CheckDelay", scenario ? -1 : 0).Empty("Dependencies").Leaf("InstantVictory", !scenario);
        w.Open("TargetGlance").Open("Target").Leaf("Type", "ADV_TARGET_NONE").Empty("Name")
         .Open("Coords").Leaf("FloorID", 0).Open("cell").Leaf("x", 0).Leaf("y", 0).Close("cell").Close("Coords").Close("Target")
         .Leaf("Radius", scenario ? 10 : 0).Leaf("Duration", scenario ? 5000 : 0).Close("TargetGlance");
        w.Open("Award").Leaf("Type", "AWARD_NONE").Leaf("Experience", 0);
        Resources(w);
        w.Leaf("Attribute", "HERO_ATTRIB_DEFENCE").Leaf("AttributeAmount", 0).Leaf("ArtifactID", "ARTIFACT_NONE").Leaf("SpellID", "SPELL_NONE")
         .Open("ArmySlot").Leaf("Creature", "CREATURE_UNKNOWN").Leaf("Count", 0).Close("ArmySlot")
         .Leaf("SpellPoints", 0).Leaf("Morale", 0).Leaf("Luck", 0)
         .Open("SkillWithMastery").Leaf("Mastery", "MASTERY_NONE").Leaf("SkillID", "HERO_SKILL_NONE").Close("SkillWithMastery").Close("Award");
        w.Leaf("TakeContribution", false).Leaf("CanUncomplete", false).Leaf("IsInitialyActive", true).Leaf("IsInitialyVisible", visible)
         .Leaf("IsHidden", !visible).Leaf("Ignore", false).Leaf("ShowCompleted", true).Leaf("NeedComplete", true)
         .Trigger("StateChangeTrigger").Empty("SoundActivated").Empty("SoundComplete").Empty("SoundFailed");
        if (extraFlags) w.Leaf("AllowMultipleActivations", false).Leaf("AllowMultipleCompletions", false);
        w.Close("Item");
    }

    static void ObjectiveSet(XdbXmlWriter w, string tag, Action? common)
    {
        w.Open(tag);
        w.Open("Common");
        if (common == null) w.Empty("Objectives"); else { w.Open("Objectives"); common(); w.Close("Objectives"); }
        w.Leaf("DieInWeekWithoutTowns", true).Close("Common");
        w.Open("PlayerSpecific");
        for (int p = 0; p < 8; p++) w.Open("Item").Empty("Objectives").Leaf("DieInWeekWithoutTowns", true).Close("Item");
        w.Close("PlayerSpecific");
        w.Close(tag);
    }

    static void WriteTail(XdbXmlWriter w, RmgResult r, RmgSaveInfo save)
    {
        var g = r.Generator;
        var o = g.Options;
        int players = g.Players;
        w.Open("Resources").Empty("PointLights").Empty("SavesFilenames").Close("Resources");
        w.Empty("AmbientLight").Empty("UndergroundAmbientLight");
        // 0x0090cb00: "GroundAmbientLights.[0]" = Params GroundTerrainLights[Next(n)]; "UndergroundAmbientLights.[0]" only with underground.
        w.Open("GroundAmbientLights");
        if (g.AmbientLight is { Length: > 0 } al) w.Href("Item", Ref(al, "AmbientLight")); else w.Empty("Item");
        w.Close("GroundAmbientLights");
        w.Open("UndergroundAmbientLights");
        if (g.UndergroundAmbientLight is { Length: > 0 } ul) w.Href("Item", Ref(ul, "AmbientLight")); else w.Empty("Item");
        w.Close("UndergroundAmbientLights");
        w.Leaf("ReflectiveWater", false).Empty("tiles").Empty("regions");
        w.Href("GroundTerrainFileName", "GroundTerrain.bin").Href("UndergroundTerrainFileName", g.HasUnderground ? "UndergroundTerrain.bin" : "");
        w.Href("NameFileRef", "mapname-text-0.txt").Href("DescriptionFileRef", "mapdesc-text-0.txt");
        w.Open("moons");
        for (int i = 0; i < 3; i++) w.Open("Item").Leaf("State", 0).Leaf("RotationRate", 0).Close("Item");
        w.Close("moons");
        w.Leaf("RandomMoons", true).Leaf("HeroMaxLevel", 0).Leaf("CustomTeams", false);
        w.Open("players");
        for (int p = 0; p < 8; p++)
        {
            w.Open("Item").Empty("MainTown").Empty("MainHero").Leaf("ActivePlayer", p < players).Leaf("Team", 0)
             .Leaf("CanBeHumanPlayer", true).Leaf("CanBeComputerPlayer", true).Leaf("Behaviour", "PB_RANDOM").Leaf("CaptureAbility", 0)
             .Empty("StartHero").Leaf("HeroInTown", p < players).Empty("ReserveHeroes").Trigger("AddHeroTrigger").Trigger("RemoveHeroTrigger")
             .Href("VictoryMessageRef", "").Href("DefeatMessageRef", "").Leaf("Race", "TOWN_NO_TYPE").Leaf("Colour", "PCOLOR_NEUTRAL")
             .Leaf("CanBeDisabled", true).Empty("Attractors").Leaf("DefaultBonus", "PLAYER_BONUS_RANDOM").Leaf("CanChangeBonus", true)
             .Open("TavernFilter").Empty("BannedHeroesRaces").Empty("BannedHeroes").Empty("AllowedHeroes").Close("TavernFilter")
             .Empty("DenyFogOfWarForAllies").Close("Item");
        }
        w.Close("players");
        w.Leaf("CustomMapGoal", true).Href("CustomGoal", "mapobjective-text-0.txt");
        // ScenarioInformation: 0x0090cb00 gives the first `players` items caption-text-i / desc-text-i, then the save
        // (0x00908da0) new caption files caption-text-(players + i) with the map name.
        w.Open("ScenarioInformation");
        for (int i = 0; i < 8; i++)
            Objective(w, i < players ? $"caption-text-{players * save.Saves + i}.txt" : "", i < players ? $"desc-text-{i}.txt" : "", "OBJECTIVE_KIND_SCENARIO_INFO", scenario: true);
        w.Close("ScenarioInformation");
        w.Open("Objectives");
        ObjectiveSet(w, "Primary", () => Objective(w, "objective-caption-text-0.txt", "objective-desc-text-0.txt",
            o.Grail ? "OBJECTIVE_KIND_BUILD_GRAAL" : "OBJECTIVE_KIND_DEFEAT_ALL", scenario: false, extraFlags: true));
        ObjectiveSet(w, "Secondary", o.Grail ? () => Objective(w, "", "", "OBJECTIVE_KIND_DEFEAT_ALL", scenario: false, visible: false, extraFlags: true) : null);
        w.Close("Objectives");
        if (g.Birds) w.Href("Birds", "/MapObjects/_(AdvMapBirds)/Pigeons_Adv.xdb#xpointer(/AdvMapBirds)"); else w.Empty("Birds");
        w.Leaf("BirdsAmount", 10).Empty("Weather").Empty("Wind").Empty("PreLight").Empty("MapScript")
         .Trigger("NewDayTrigger").Trigger("WarFogEnterTrigger").Empty("PWLTutorialHintTrigger").Leaf("BorderSize", 1)
         .Empty("spellIDs").Empty("artifactIDs").Empty("isUntransferable").Empty("AvailableHeroes").Empty("MapRumours").Empty("Music")
         .Open("MoonCalendarModifications").Leaf("BlockMonstersWeeks", false).Close("MoonCalendarModifications");
        if (save.Minimap)
        {
            w.Open("thumbnailImages");
            for (int f = 0; f < (g.HasUnderground ? 2 : 1); f++) w.Href("Item", $"minimap_floor_{f + 1:00}.xdb#xpointer(/Texture)");
            w.Close("thumbnailImages");
        }
        else w.Empty("thumbnailImages");
        w.Empty("PWLPicture").Leaf("BanTransparency", false).Empty("MoonCalendar").Empty("StartScene");
        // sRMGProps (0x0090a980).
        w.Open("sRMGProps").Leaf("RMGmap", true).Leaf("RMGversion", 34)
         .Leaf("RMGstartseed", ((uint)g.Seed).ToString(CultureInfo.InvariantCulture)).Leaf("RMGguid", save.Guid);
        w.Open("InitialParams").Leaf("MapSize", Sizes[g.SizeIndex]).Leaf("Players", players)
         .Href("Template", Ref(g.Template.Path, "RMGTemplate"))
         .Leaf("WaterAmount", Waters[Math.Clamp(o.WaterAmount, 0, 2)]).Leaf("MonsterLevel", Monsters[Math.Clamp(g.MonsterLevel, 0, 4)])
         .Leaf("HasUnderground", g.HasUnderground);
        w.List("PlayersInfo", g.PlayerRaces, race => w.Open("Item").Leaf("Race", TownName(race)).Empty("StartHero").Close("Item"));
        w.Leaf("MapName", save.MapName).Leaf("RandomTowns", o.RandomTowns).Leaf("Minimap", save.Minimap)
         .Leaf("ResourceMultiplier", "RESOURCE_" + Levels[Math.Clamp(o.ResourceLevel, 0, 4)])
         .Leaf("ExpMultiplier", "EXP_" + Levels[Math.Clamp(o.ExpLevel, 0, 4)]).Leaf("Grail", o.Grail);
        w.Close("InitialParams").Close("sRMGProps");
        // dialogs[0] (0x0090a980): a fixed camera.
        w.Open("dialogs").Open("Item").Empty("Sentences");
        w.Open("Camera").Leaf("Rod", BitConverter.Int32BitsToSingle(0x43a7cae1)).Leaf("Pitch", BitConverter.Int32BitsToSingle(unchecked((int)0xbf0a66ba)))
         .Leaf("Yaw", BitConverter.Int32BitsToSingle(0x40bdd917)).Leaf("Roll", 0).Leaf("FOV", 35).Leaf("ClipDistanceMin", 1).Leaf("ClipDistanceMax", 500)
         .Open("Anchor").Leaf("x", BitConverter.Int32BitsToSingle(0x42bd91ec)).Leaf("y", BitConverter.Int32BitsToSingle(0x426db924)).Leaf("z", 2).Close("Anchor")
         .Close("Camera");
        w.Leaf("Floor", 0).Leaf("BackgroundMusicVolume", 100).Leaf("BackgroundGeneralSoundVolume", 100).Leaf("BackgroundAmbientVolume", 100)
         .Leaf("SpeechVolume", 100).Close("Item").Close("dialogs");
        w.Empty("disabledArtifactSets").Empty("RacesRandomGroups").Open("ImportantArtifacts").Empty("PreservingArtifacts").Close("ImportantArtifacts")
         .Empty("LoadingScreenSound").Empty("AdditionallyRollableHeroes");
    }
}
