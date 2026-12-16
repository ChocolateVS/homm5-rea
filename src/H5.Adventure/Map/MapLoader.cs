using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using H5.Assets.Terrain;
using H5.Core.Data;
using H5.Core.IO;
using H5.Core.Xdb;

namespace H5.Adventure.Map;

/// <summary>Reads an adventure map (map.xdb, terrain, texts, script) into an <see cref="AdvMap"/>.</summary>
public sealed class MapLoader
{
    readonly GameDatabase _db;
    readonly SharedCatalog _catalog;

    public MapLoader(GameDatabase db, PakFileSystem fs) : this(db, new SharedCatalog(new XdbLoader(fs))) { }

    public MapLoader(GameDatabase db, SharedCatalog catalog)
    {
        _db = db;
        _catalog = catalog;
    }

    public SharedCatalog Catalog => _catalog;

    public AdvMap Load(MapCatalog.MapRef map)
    {
        using var files = map.Open(_catalog.Xdb.FileSystem);
        var m = Load(files);
        m.Id = map.Id;
        return m;
    }

    public AdvMap Load(MapFiles files)
    {
        var path = files.MapXdbPath;
        var root = files.LoadXml(path).Root ?? throw new InvalidDataException($"{path}: empty");
        var heroes = new HeroTable(_db);
        var m = new AdvMap
        {
            Id = files.MapDir, XdbPath = files.MapXdbPath, Source = files.Source,
            Version = root.Int("Version"), TilesX = root.Int("TileX"), TilesY = root.Int("TileY"),
            HasSurface = root.Bool("HasSurface", true), HasUnderground = root.Bool("HasUnderground"),
            BorderSize = Math.Clamp(root.Int("BorderSize", 1), 1, 20),
            InitialFloor = root.Int("InitialFloor"), CustomGameMap = root.Bool("CustomGameMap"),
            HeroMaxLevel = root.Int("HeroMaxLevel"), CustomTeams = root.Bool("CustomTeams"),
            RandomMoons = root.Bool("RandomMoons"),
            // Map moons (State, RotationRate; read by 0041bdd0 via 00508680), MoonCalendar (+0x244) and
            // MoonCalendarModifications/BlockMonstersWeeks (+0x224, reader 00ad6160).
            Moons = root.Items("moons").Select(i => (i.Int("State"), i.Int("RotationRate"))).ToList(),
            MoonCalendar = root.Href("MoonCalendar") is { Length: > 0 } mc ? XdbRef.Parse(mc, path).Path : null,
            BlockMonstersWeeks = root.Element("MoonCalendarModifications").Bool("BlockMonstersWeeks"),
            RacesRandomGroups = root.Items("RacesRandomGroups")
                .Select(i => i.StrItems("BannedRaces").ToHashSet(StringComparer.Ordinal)).ToList(),
            MoonCalendarLocal = root.Href("MoonCalendar") is { Length: > 0 } mcl && XdbRef.Parse(mcl, path).Path is { Length: > 0 } mcp
                && !files.Game.Exists(mcp) && files.Exists(mcp) ? files.LoadXml(mcp).Root : null,
            Name = files.ReadText(root.Href("NameFileRef"))?.Trim() ?? "",
            Description = files.ReadText(root.Href("DescriptionFileRef"))?.Trim() ?? "",
            SpellIds = root.StrItems("spellIDs"), ArtifactIds = root.StrItems("artifactIDs"), UntransferableFlags = root.StrItems("isUntransferable"),
            AdditionallyRollableHeroes = root.Items("AdditionallyRollableHeroes").Select(i => i.Value.Trim()).Where(s => s.Length > 0).ToList(),
            Rumours = root.Items("MapRumours")
                .Select(i => new H5.Adventure.Data.RumourDef(files.ReadText(i.Href("Text"))?.Trim() ?? "", i.Int("Weight"), i.Str("TownType")))
                .Where(r => r.Text.Length > 0).ToList(),
        };

        ReadPlayers(root, m, files);
        foreach (var r in root.Items("regions"))
        {
            m.RegionFloors.Add(r.Int("Floor"));
            var rect = r.Element("Rect");
            int x1 = rect.Int("x1"), y1 = rect.Int("y1"), x2 = rect.Int("x2"), y2 = rect.Int("y2");
            if (r.Str("Name") is { Length: > 0 } rn)
                m.Regions.TryAdd(rn, new MapRect(r.Int("Floor"), Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2)));
        }
        ReadReserveHeroes(root, m, files, heroes);
        ReadObjectives(root, m, files);
        ReadScript(root, m, files);

        if (m.HasSurface || !m.HasUnderground)
            m.Floors[0] = ReadFloor(files, root.Href("GroundTerrainFileName"), 0, m);
        if (m.HasUnderground)
            m.Floors[1] = ReadFloor(files, root.Href("UndergroundTerrainFileName"), 1, m);

        int index = 0;
        Dictionary<string, XElement>? inlineById = null;
        foreach (var item in root.Element("objects")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            var e = item.Elements().FirstOrDefault();
            string? uid = (string?)item.Attribute("id");
            // The editor writes a record inline at its first reference in the file and a pointer everywhere after it. An
            // object another one refers to earlier in the list (stock Multiplayer/A2M5: the four towns sit inside the
            // dwellings' <LinkToTown href="#n:inline(AdvMapTown)" id=…>) is therefore only a pointer in the object list:
            // <Item href="#xpointer(id(item_…)/AdvMapTown)"/>. It is that same record, at the list position of the pointer.
            if (e == null && UidFromHref((string?)item.Attribute("href")) is { } pointed)
            {
                inlineById ??= InlineRecords(root);
                if (inlineById.TryGetValue(pointed, out var holder)) { e = holder.Elements().FirstOrDefault(); uid = pointed; }
                else m.Warnings.Add($"object reference {pointed}: no such record");
            }
            // A record in a file of its own next to the map (MMH55 C1M5: <Item href="Godric.xdb#xpointer(/AdvMapHero)"/>,
            // the player's placed Godric) is an object of the list like an inline one, as the reserve heroes' references are.
            if (e == null && (string?)item.Attribute("href") is { Length: > 0 } extHref && !extHref.StartsWith('#'))
            {
                var extPath = XdbRef.Parse(extHref, files.MapXdbPath).Path;
                if (files.Exists(extPath) && files.LoadXml(extPath).Root is { } ext) e = ext;
                else m.Warnings.Add($"object reference {extHref}: no such file");
            }
            if (e == null) continue;
            try
            {
                var o = ReadObject(e, files, heroes);
                o.Index = index++;
                o.Uid = uid ?? "";
                m.Objects.Add(o);
            }
            catch (Exception ex) { m.Warnings.Add($"object {e.Name.LocalName}: {ex.Message}"); }
        }
        ApplyStaticBlocking(m);
        // AvailableHeroes (+0x204) holds shared hero references (href items), resolved after the objects so a map's own
        // shared heroes are known; was: the items' text, empty for every map, so every map took HEROES_ANY.
        foreach (var i in root.Items("AvailableHeroes"))
        {
            string? id = (string?)i.Attribute("href") is { Length: > 0 } ah && !ah.StartsWith('#')
                ? heroes.ByPath(XdbRef.Parse(ah, files.MapXdbPath).Path)?.Id
                : i.Value.Trim() is { Length: > 0 } t ? t : null;
            if (id != null) m.AvailableHeroes.Add(id);
        }
        m.OwnHeroes.AddRange(heroes.Own);
        return m;
    }

    // ----------------------------------------------------------------- players & goals

    static readonly Regex XPointerId = new(@"id\((item_[^)]+)\)", RegexOptions.Compiled);

    static string? UidFromHref(string? href) =>
        href == null ? null : XPointerId.Match(href) is { Success: true } mt ? mt.Groups[1].Value : null;

    /// <summary>Every record written inline in the map file ("#n:inline(Type)" with an id), by its id.</summary>
    static Dictionary<string, XElement> InlineRecords(XElement root)
    {
        var d = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var x in root.DescendantsAndSelf())
            if ((string?)x.Attribute("id") is { Length: > 0 } id && ((string?)x.Attribute("href"))?.StartsWith("#n:inline(", StringComparison.Ordinal) == true)
                d.TryAdd(id, x);
        return d;
    }

    /// <summary>
    /// The id of the object a reference element names: a pointer's ("#xpointer(id(item_…)/Type)"), or the reference's
    /// own id when the record is written inline in it (see the object list).
    /// </summary>
    static string? RefUid(XElement parent, string name)
    {
        var r = parent.Element(name);
        var href = (string?)r?.Attribute("href");
        if (href == null) return null;
        return UidFromHref(href) ?? (href.StartsWith("#n:inline(", StringComparison.Ordinal) ? (string?)r!.Attribute("id") : null);
    }

    static void ReadPlayers(XElement root, AdvMap m, MapFiles files)
    {
        int i = 0;
        foreach (var p in root.Items("players"))
        {
            var tf = p.Element("TavernFilter");
            m.Players.Add(new MapPlayer
            {
                Index = i++, Active = p.Bool("ActivePlayer"), Team = p.Int("Team"),
                CanBeHuman = p.Bool("CanBeHumanPlayer"), CanBeComputer = p.Bool("CanBeComputerPlayer"),
                Race = p.Str("Race"), Colour = p.Str("Colour"), Behaviour = p.Str("Behaviour"),
                MainTownUid = RefUid(p, "MainTown"), MainHeroUid = RefUid(p, "MainHero"),
                HeroInTown = p.Bool("HeroInTown"), DefaultBonus = p.Str("DefaultBonus"),
                CanBeDisabled = p.Bool("CanBeDisabled"), CanChangeBonus = p.Bool("CanChangeBonus"),
                ReserveHeroes = p.Items("ReserveHeroes").Select(x => x.Value.Trim()).Where(s => s.Length > 0).ToList(),
                BannedHeroes = tf.StrItems("BannedHeroes"), AllowedHeroes = tf.StrItems("AllowedHeroes"),
                BannedHeroRaces = tf.StrItems("BannedHeroesRaces"),
                // Player record +0x68 / +0x74 (reader 00a007f0); 00c9fa80 hands both texts to the player (004ff2a0 →
                // player +0x170 / +0x17c), an empty one replaced by RPGRoot DEFAULT_VICTORY_MESSAGE / _DEFEAT_MESSAGE.
                VictoryMessage = EndText(files.ReadText(p.Href("VictoryMessageRef"))),
                DefeatMessage = EndText(files.ReadText(p.Href("DefeatMessageRef"))),
                DenyFogOfWarForAllies = p.StrItems("DenyFogOfWarForAllies").Select(PlayerIndex).Where(i => i >= 0).ToList(),
            });
        }
    }

    static string? EndText(string? t) => t?.Replace("\r", "").Replace("\\n", "\n").TrimEnd('\n') is { Length: > 0 } x ? x : null;

    static void ReadObjectives(XElement root, AdvMap m, MapFiles files)
    {
        var obj = root.Element("Objectives");
        if (obj == null) return;
        foreach (var (group, primary) in new[] { ("Primary", true), ("Secondary", false) })
        {
            var g = obj.Element(group);
            if (g == null) continue;
            if (primary) m.DieInWeekWithoutTowns = g.Element("Common").Bool("DieInWeekWithoutTowns");
            foreach (var o in g.Element("Common").Items("Objectives"))
                m.Objectives.Add(ReadObjective(o, primary, -1, files));
            int player = 0;
            foreach (var ps in g.Items("PlayerSpecific"))
            {
                if (primary) m.DieInWeekWithoutTownsPlayers.Add(ps.Bool("DieInWeekWithoutTowns"));
                foreach (var o in ps.Items("Objectives"))
                    m.Objectives.Add(ReadObjective(o, primary, player, files));
                player++;
            }
        }
    }

    static MapObjective ReadObjective(XElement o, bool primary, int player, MapFiles files) => new()
    {
        Primary = primary, Player = player, Name = o.Str("Name"), Kind = o.Str("Kind"),
        Parameters = o.StrItems("Parameters"), Timeout = o.Int("Timeout", -1), Holdout = o.Int("Holdout", -1),
        CheckDelay = o.Int("CheckDelay", -1),
        ProgressComments = o.Element("ProgressCommentsFileRef")?.Elements("Item").Count() ?? 0,
        InstantVictory = o.Bool("InstantVictory"), InitiallyActive = o.Bool("IsInitialyActive", true),
        NeedComplete = o.Bool("NeedComplete", true),
        InitiallyVisible = o.Bool("IsInitialyVisible", true), Hidden = o.Bool("IsHidden"), Ignore = o.Bool("Ignore"),
        ShowCompleted = o.Bool("ShowCompleted", true), CanUncomplete = o.Bool("CanUncomplete"),
        Dependencies = o.StrItems("Dependencies"),
        Caption = files.ReadText(o.Href("CaptionFileRef"))?.Trim(),
        Description = files.ReadText(o.Href("DescriptionFileRef"))?.Trim(),
        ObscureCaption = files.ReadText(o.Href("ObscureCaptionFileRef"))?.Trim(),
        Award = o.Element("Award") is { } aw ? ReadAward(aw, new ObjectiveAward()) : null,
    };

    /// <summary>SObjective's Award (00adae90 "Award"; the effect's fields, CObjectiveAwardEffect 00a7e2c0).</summary>
    static T ReadAward<T>(XElement? aw, T a) where T : ObjectiveAward
    {
        static string? Id(string? v, string none) => string.IsNullOrEmpty(v) || v == none ? null : v;
        var awardRes = aw?.Element("Resources");
        a.AwardType = aw.Str("Type") is { Length: > 0 } at ? at : "AWARD_NONE";
        a.Experience = aw.Int("Experience");
        a.Resources = new[] { "Wood", "Ore", "Mercury", "Crystal", "Sulfur", "Gem", "Gold" }.Select(r => awardRes.Int(r)).ToArray();
        a.Attribute = aw.Str("Attribute"); a.AttributeAmount = aw.Int("AttributeAmount");
        a.Artifact = Id(aw.Str("ArtifactID"), "ARTIFACT_NONE"); a.Spell = Id(aw.Str("SpellID"), "SPELL_NONE");
        a.Creature = Id(aw?.Element("ArmySlot").Str("Creature"), "CREATURE_UNKNOWN"); a.CreatureCount = aw?.Element("ArmySlot").Int("Count") ?? 0;
        a.SpellPoints = aw.Int("SpellPoints"); a.Morale = aw.Int("Morale"); a.Luck = aw.Int("Luck");
        a.Skill = Id(aw?.Element("SkillWithMastery").Str("SkillID"), "HERO_SKILL_NONE"); a.Mastery = aw?.Element("SkillWithMastery").Str("Mastery") ?? "MASTERY_NONE";
        return a;
    }

    static void ReadScript(XElement root, AdvMap m, MapFiles files)
    {
        var href = root.Href("MapScript");
        if (href == null) return;
        // The Script resource is either a file of its own or written inline in the map (C1M2, C1M4, C2M1, … of the
        // HoMM V campaigns in MMH 5.5: <MapScript href="#n:inline(Script)" id=…><Script><FileName href="MapScript.lua"/>),
        // which the reference resolver takes as the record inside map.xdb itself (00b9d3a0 on "#n:inline(Type)" →
        // 009156e0, as for the random-object records); the file name is relative to the xdb holding the record.
        XElement? s;
        string scriptXdb;
        if (href.StartsWith("#n:inline(", StringComparison.Ordinal))
        {
            s = root.Element("MapScript")?.Elements().FirstOrDefault();
            scriptXdb = files.MapXdbPath;
            if (s == null) return;
        }
        else
        {
            scriptXdb = files.Resolve(href);
            if (!files.Exists(scriptXdb)) return;
            s = files.LoadXml(scriptXdb).Root;
        }
        var file = s.Href("FileName");
        var lua = file != null ? files.Resolve(file, scriptXdb) : scriptXdb[..scriptXdb.LastIndexOf('.')] + ".lua";
        m.ScriptPath = lua;
        if (files.TryReadAllBytes(lua, out var b)) m.ScriptSource = TextDecoding.Decode(b);
    }

    // ----------------------------------------------------------------- terrain

    MapFloor? ReadFloor(MapFiles files, string? href, int floor, AdvMap m)
    {
        if (href == null) return null;
        var p = files.Resolve(href);
        if (!files.TryReadAllBytes(p, out var bytes)) { m.Warnings.Add($"floor {floor}: missing {p}"); return null; }
        var t = TerrainReader.Read(bytes);
        int w = t.TilesX, h = t.TilesY;
        var f = new MapFloor
        {
            Index = floor, Width = w, Height = h, Data = t,
            Terrain = new TerrainClass[w * h], TileType = new string[w * h], Blocked = new bool[w * h],
        };
        var layerTypes = t.Layers.Select(l => _catalog.TileType(l.TilePath)).ToArray();
        f.LayerTypes = layerTypes.Select(TerrainPassability.TypeId).ToArray();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                // The tile's type is the topmost layer that covers at least half of it
                // (average of its four corner weights); layer 0 is the base.
                int chosen = 0;
                for (int li = t.Layers.Count - 1; li > 0; li--)
                {
                    var g = t.Layers[li].Weights;
                    int sum = g[x, y] + g[x + 1, y] + g[x, y + 1] + g[x + 1, y + 1];
                    if (sum >= 4 * 128) { chosen = li; break; }
                }
                var type = layerTypes.Length > 0 ? layerTypes[chosen] : "";
                f.TileType[y * w + x] = type;
                f.Terrain[y * w + x] = SharedCatalog.Classify(type);
            }
        return f;
    }

    /// <summary>
    /// Static passability, as the exe sets up the world: the terrain kinds of every floor (<see cref="TerrainPassability"/>,
    /// 00990800, with the objects' passable tiles), sea from the terrain kind, then the objects' blocked tiles that are
    /// not entrances, and the blocked set of the pathfinder's object map (<see cref="MapFloor.ObjectBlocked"/>). The
    /// object pass 009952d0 (00991650 / 00990bc0 / 00990d40) only writes the tile's object fields (+0x10 / +0x14), never
    /// the kind; objects' action tiles stay enterable over any terrain (<see cref="MapObject.ActionTiles"/>, applied by
    /// the pathfinder, not here).
    /// </summary>
    public static void ApplyStaticBlocking(AdvMap m)
    {
        for (int fi = 0; fi < m.Floors.Length; fi++)
        {
            var f = m.Floors[fi];
            if (f?.Data == null) continue;
            var open = new HashSet<(int, int)>();
            foreach (var o in m.Objects)
                if (o.Pos.Floor == fi)
                    foreach (var p in o.Shared.Passable)
                    {
                        var t = Footprint.Place(o.Pos, p, o.Rot);
                        open.Add((t.X, t.Y));
                    }
            TerrainPassability.Build(f, m.BorderSize, f.LayerTypes, open);
            for (int i = 0; i < f.Terrain.Length && i < f.Kind.Length; i++)
            {
                if (f.Kind[i] == TileKind.Water) f.Terrain[i] = TerrainClass.Water;
                else if (f.Terrain[i] is TerrainClass.Water or TerrainClass.River)
                    f.Terrain[i] = SharedCatalog.Classify(TerrainPassability.TypeNames.ElementAtOrDefault(f.Ground[i]) ?? "");
                f.Blocked[i] = f.TerrainBlocked(i % f.Width, i / f.Width);
            }
        }
        foreach (var f in m.Floors)
            if (f != null) f.ObjectBlocked = new bool[f.Width * f.Height];
        foreach (var o in m.Objects)
        {
            var f = m.Floor(o.Pos.Floor);
            if (f == null) continue;
            var active = new HashSet<Tile>(o.ActiveTiles);
            bool multi = o.Kind != ObjectKind.Hero && o.MultiTile;
            foreach (var b in o.BlockedTiles)
            {
                if (!f.InBounds(b.X, b.Y)) continue;
                if (!active.Contains(b)) f.Blocked[b.Y * f.Width + b.X] = true;
                if (multi) f.ObjectBlocked[b.Y * f.Width + b.X] = true;
            }
        }
    }

    // ----------------------------------------------------------------- objects

    static ObjectKind KindOf(string tag) => tag switch
    {
        "AdvMapStatic" => ObjectKind.Static,
        "AdvMapTreasure" => ObjectKind.Treasure,
        "AdvMapMonster" => ObjectKind.Monster,
        "AdvMapBuilding" => ObjectKind.Building,
        "AdvMapArtifact" => ObjectKind.Artifact,
        "AdvMapMine" => ObjectKind.Mine,
        "AdvMapAbanMine" => ObjectKind.AbandonedMine,
        "AdvMapDwelling" => ObjectKind.Dwelling,
        "AdvMapShrine" => ObjectKind.Shrine,
        "AdvMapTown" => ObjectKind.Town,
        "AdvMapHero" => ObjectKind.Hero,
        "AdvMapPrison" => ObjectKind.Prison,
        "AdvMapGarrison" => ObjectKind.Garrison,
        "AdvMapShipyard" => ObjectKind.Shipyard,
        "AdvMapTent" => ObjectKind.Tent,
        "AdvMapSign" => ObjectKind.Sign,
        "AdvMapHillFort" => ObjectKind.HillFort,
        "AdvMapSeerHut" => ObjectKind.SeerHut,
        "AdvMapDwarvenWarren" => ObjectKind.DwarvenWarren,
        "AdvMapCartographer" => ObjectKind.Cartographer,
        "AdvMapSphinx" => ObjectKind.Sphinx,
        "AdvMapStand" => ObjectKind.Stand,
        _ => ObjectKind.Unknown,
    };

    public static int PlayerIndex(string id) =>
        id.StartsWith("PLAYER_", StringComparison.Ordinal) && int.TryParse(id[7..], out var n) && n >= 1 ? n - 1 : -1;

    static List<ArmySlot> Army(XElement e, string name) =>
        e.Items(name).Where(s => s.Str("Creature") is { Length: > 0 } c && c != "CREATURE_UNKNOWN" && s.Int("Count") > 0)
            .Select(s => new ArmySlot(s.Str("Creature"), s.Int("Count"))).ToList();

    /// <summary>RndSource / LinkToPlayer / LinkToTown of a town or dwelling (readers 00a0a490 / 00a09de0).</summary>
    static void ReadRandomLink(XElement e, MapObject o)
    {
        o.RndSource = e.Str("RndSource") switch { "RND_PLAYER" => 1, "RND_TOWN" => 2, "RND_OWN" => 3, _ => 0 };
        o.LinkToPlayer = PlayerIndex(e.Str("LinkToPlayer"));
        o.LinkToTownUid = RefUid(e, "LinkToTown");
        o.PlacedSharedPath = o.SharedPath;
        o.PlacedShared = o.Shared;
        o.PlacedTownType = o.TownType;
    }

    /// <summary>
    /// A Pos component as the exe turns it into a tile: the float (SAdvMapObject +0x44 / +0x48, reader 00a082d0)
    /// rounded to the nearest, ties to even (FISTP in the object set-up 0041d360 / 0041cfe0). Editor maps store
    /// many statics at fractional positions ("9.00006", "33.5"); an integer parse put them at 0.
    /// </summary>
    static int TileCoord(XElement? pos, string name) =>
        (int)MathF.Round((float)pos.Dbl(name), MidpointRounding.ToEven);

    /// <summary>
    /// An AdvMapTown record that is not in a map's object list, read as a map town: SiegeTown's database reference
    /// (exe 005d4460 → 00bf6c30 → 005d4c30, the resource cast to NDb::SAdvMapTown; C6M3 Spes.xdb, C6M5 Ur-Hekal.xdb).
    /// <paramref name="files"/> is opened on the record's own file, so its relative hrefs resolve from there.
    /// Null when the file is missing or its root is not an AdvMapTown.
    /// </summary>
    public MapObject? ReadTownRecord(MapFiles files, HeroTable heroes)
    {
        if (!files.Exists(files.MapXdbPath)) return null;
        XElement? root;
        try { root = files.LoadXml(files.MapXdbPath).Root; }
        catch (System.Xml.XmlException) { return null; }
        if (root == null || root.Name.LocalName != "AdvMapTown" || root.Href("Shared") is not { Length: > 0 }) return null;
        var o = ReadObject(root, files, heroes);
        return o.Shared == null ? null : o;
    }

    MapObject ReadObject(XElement e, MapFiles files, HeroTable heroes)
    {
        var tag = e.Name.LocalName;
        var pos = e.Element("Pos");
        var o = new MapObject
        {
            Tag = tag, Kind = KindOf(tag), Name = e.Str("Name"),
            Pos = new Tile(TileCoord(pos, "x"), TileCoord(pos, "y"), Math.Clamp(e.Int("Floor"), 0, 1)),
            RawX = (float)pos.Dbl("x"), RawY = (float)pos.Dbl("y"), RawZ = (float)pos.Dbl("z"),
            Rot = (float)e.Dbl("Rot"),
            Owner = PlayerIndex(e.Str("PlayerID")),
        };
        if (e.Element("ScalePercent") is { } scale) o.ScalePercent = XmlHelpers.IntValue(scale);
        var sharedHref = e.Href("Shared");
        if (sharedHref != null)
        {
            o.SharedPath = files.Resolve(sharedHref);
            o.Shared = _catalog.Get(o.SharedPath, p => files.Exists(p) ? files.LoadXml(p).Root : null);
        }
        foreach (var c in e.Elements())
            if (!c.HasElements && c.Attribute("href") == null && c.Value.Length > 0)
                o.Props[c.Name.LocalName] = c.Value.Trim();
        o.Guards = Army(e, "armySlots");
        // World object ids (docs/rules/WORLD_IDS.md): the exe makes one CCreature per raw slot k < min(slots, 7) with a creature
        // and a non-zero count (00b08450), and a monster's stacks from the raw AdditionalStacks list (004effd0).
        o.ExeGuardCreatures = e.Items("armySlots").Take(7).Count(s => s.Str("Creature") is { Length: > 0 } c && c != "CREATURE_UNKNOWN" && s.Int("Count") != 0);
        o.ExeAdditionalStackItems = e.Items("AdditionalStacks").Count();
        // A town's garrison (init 00cd79d0): one CCreature per instance slot with a creature and a count > 0, no cap of 7.
        o.ExeTownGarrisonCreatures = e.Items("armySlots").Count(s => s.Str("Creature") is { Length: > 0 } c && c != "CREATURE_UNKNOWN" && s.Int("Count") > 0);
        if (e.Href("MessageFileRef") is { Length: > 0 } msg) o.MessageText = files.ReadText(msg)?.Trim();
        if (e.Element("ShipTile") is { } shipTile) o.ShipTile = (shipTile.Int("x"), shipTile.Int("y"));
        // "pointLights" (serializer 00a082d0, object +0x6c): Item { Pos, Color, Radius }.
        foreach (var l in e.Element("pointLights")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            if (l.Element("Radius") != null && l.Element("Pos") is { } lp)
                o.PointLights.Add(new MapPointLight((float)lp.Dbl("x"), (float)lp.Dbl("y"), (float)lp.Dbl("z"), (float)l.Dbl("Radius"),
                    l.Element("Color") is { } lc ? ((float)lc.Dbl("x"), (float)lc.Dbl("y"), (float)lc.Dbl("z")) : null));

        switch (o.Kind)
        {
            case ObjectKind.Monster:
                o.Creature = o.Shared.Creature;
                o.MonsterRandomLevel = o.Shared.Type switch
                {
                    "MONSTER_RANDOM_ANY" => 8,
                    { } t when t.StartsWith("MONSTER_RANDOM_L") => int.Parse(t[^1..], CultureInfo.InvariantCulture),
                    _ => 0,
                };
                o.RacesRandomGroupId = e.Int("RacesRandomGroupID");
                o.CustomAmount = e.Bool("Custom");
                o.Amount = e.Int("Amount"); o.Amount2 = e.Int("Amount2");
                o.Mood = e.Str("Mood"); o.Courage = e.Str("Courage");
                o.DoesNotGrow = e.Bool("DoesNotGrow");
                o.DoesNotDependOnDifficulty = e.Bool("DoesNotDependOnDifficulty");
                var res = Resources.Parse(e.Element("Resources"));
                if (res != new Resources(0, 0, 0, 0, 0, 0, 0)) o.Reward = res;
                o.RewardArtifact = e.Str("ArtifactID") is { Length: > 0 } a && a != "ARTIFACT_NONE" ? a : null;
                foreach (var s in e.Items("AdditionalStacks"))
                {
                    var cr = s.Str("Creature");
                    if (cr.Length > 0 && cr != "CREATURE_UNKNOWN")
                    {
                        o.AdditionalStacks.Add(new ArmySlot(cr, s.Int("Amount", s.Int("Count"))));
                        o.AdditionalStackRolls.Add((s.Bool("CustomAmount"), s.Int("Amount2")));
                    }
                }
                break;
            case ObjectKind.Artifact:
                o.ArtifactId = o.Shared.ArtifactId;
                o.SpellId = e.Str("spellID") is { Length: > 0 } sp && sp != "SPELL_NONE" ? sp : null;
                break;
            case ObjectKind.Shrine:
                o.SpellId = e.Str("SpellID") is { Length: > 0 } ss && ss != "SPELL_NONE" ? ss : null;
                break;
            case ObjectKind.SeerHut when e.Element("Quest") is { } q:
            {
                o.Quest = new SeerQuest
                {
                    Objective = ReadObjective(q, false, -1, files),
                    Description = files.ReadText(q.Href("DescriptionFileRef"))?.Trim(),
                    TakeContribution = q.Bool("TakeContribution"),
                    CanUncomplete = q.Bool("CanUncomplete"),
                    AllowMultipleActivations = q.Bool("AllowMultipleActivations", false),
                    AllowMultipleCompletions = q.Bool("AllowMultipleCompletions", true),
                };
                ReadAward(q.Element("Award"), o.Quest);
                break;
            }
            case ObjectKind.AbandonedMine:
                // <AvailableResources>: one weight per resource (wood, ore, mercury, crystal, sulfur, gems, gold); stock
                // maps mostly 0 0 1 1 1 1 1 (the income table 008b54a0 covers mercury .. gold).
                o.AbanMineWeights = e.StrItems("AvailableResources").Select(v => XmlHelpers.ParseInt(v)).ToArray();
                break;
            case ObjectKind.HillFort when e.Element("CreaturesUpgradesFilter") is { } f:
                o.HillFortFilter = ReadUpgradesFilter(f);
                break;
            case ObjectKind.Sphinx:
            {
                // AdvMapSphinx reader 00a02330: Shared, Riddle (href), RandomRiddle.
                o.SphinxRandomRiddle = e.Bool("RandomRiddle");
                var rp = files.Resolve(e.Href("Riddle"));
                if (!o.SphinxRandomRiddle && rp.Length > 0 && files.Exists(rp) && files.LoadXml(rp).Root is { } rr)
                    o.SphinxRiddle = Data.SphinxRiddle.Parse(rr, (h, cur) => files.ReadText(h, cur ?? rp));
                break;
            }
            case ObjectKind.Treasure:
                o.TreasureCustom = e.Bool("IsCustom"); o.TreasureAmount = e.Int("Amount");
                break;
            case ObjectKind.Dwelling:
                o.RandomCreatures = e.Bool("RandomCreatures");
                o.CreaturesEnabled = e.Items("creaturesEnabled").Select(i => i.Value.Trim() == "1" || i.Value.Trim() == "true").ToArray();
                ReadRandomLink(e, o);
                break;
            case ObjectKind.Town:
                o.TownType = o.Shared.TownType;
                ReadRandomLink(e, o);
                o.Specialization = files.Resolve(e.Href("Specialization")) is { Length: > 0 } sp2 ? sp2 : null;
                foreach (var b in e.Items("buildings"))
                    o.Buildings.Add(new TownBuildingInit(b.Str("Type"), UpgradeLevel(b.Str("InitialUpgrade")), UpgradeLevel(b.Str("MaxUpgrade"))));
                o.TownSpells = e.StrItems("spellIDs");
                o.BannedRaces = e.StrItems("BannedRaces");
                // AdvMapTown reader 00a0a490: CreaturesUpgradesFilter at +0x130 through the same reader 00a0f620 as the Hill Fort's.
                if (e.Element("CreaturesUpgradesFilter") is { } tf) o.TownFilter = ReadUpgradesFilter(tf);
                // GarrisonHero is a pointer field: the hero inline (every map town) or an href to an AdvMapHero record
                // (the town records SiegeTown names: C6M5 Ur-Hekal.xdb → Biara.xdb, C6M3 Spes.xdb → markal.xdb).
                var gh = e.Element("GarrisonHero")?.Element("AdvMapHero");
                if (gh == null && e.Href("GarrisonHero") is { Length: > 0 } ghHref && files.Resolve(ghHref) is { Length: > 0 } ghPath
                    && files.Exists(ghPath) && files.LoadXml(ghPath).Root is { } ghRoot && ghRoot.Name.LocalName == "AdvMapHero")
                    gh = ghRoot;
                if (gh != null && gh.Element("Shared") != null)
                    o.GarrisonHero = LoadHero(gh, files, heroes);
                break;
            case ObjectKind.Hero:
            case ObjectKind.Prison:
                o.OverrideMask = e.Int("OverrideMask");
                if (o.Kind == ObjectKind.Prison) o.RandomHero = e.Bool("RandomHero");
                else o.BannedRaces = e.StrItems("BannedRaces");
                // AdvMapPrison (reader 00a09a70): the prisoner is the inline AdvMapHero under PrisonedHero (every campaign
                // prison: C6M3's Godric, A1C2M3's Ottar, A2C1M5's RedHeavenHero03); it was read only from an Editable
                // directly under the prison, which no shipped map has, so those prisons were empty.
                // PrisonedHero is a pointer field like GarrisonHero: inline, or an href to an AdvMapHero record in a file of
                // its own (MMH55 C1M5: <PrisonedHero href="Isabell.xdb#xpointer(/AdvMapHero)"/>).
                var phe = e.Element("PrisonedHero")?.Element("AdvMapHero");
                if (phe == null && o.Kind == ObjectKind.Prison && e.Href("PrisonedHero") is { Length: > 0 } phHref && !phHref.StartsWith('#')
                    && files.Resolve(phHref) is { Length: > 0 } phPath && files.Exists(phPath)
                    && files.LoadXml(phPath).Root is { Name.LocalName: "AdvMapHero" } phRoot)
                    phe = phRoot;
                if (o.Kind == ObjectKind.Prison && !o.RandomHero && phe is { } ph && ph.Element("Shared") != null)
                {
                    o.OverrideMask = ph.Int("OverrideMask");
                    o.Hero = LoadHero(ph, files, heroes);
                }
                else if (o.Kind == ObjectKind.Hero || (e.Element("Editable") != null && !o.RandomHero))
                    o.Hero = LoadHero(e, files, heroes);
                break;
        }
        return o;
    }

    /// <summary>
    /// A CreaturesUpgradesFilter (reader 00a0f620, shared by AdvMapHillFort +0x84 and AdvMapTown +0x130):
    /// ForbiddenBasicUpgradeTiers, ForbiddenAlterUpgradeTiers, NotUpgradeable, ForbiddenUpgrades.
    /// </summary>
    public static UpgradesFilter ReadUpgradesFilter(XElement f)
    {
        HashSet<int> Tiers(string n) => f.Items(n).Select(i => XmlHelpers.IntValue(i)).Where(t => t > 0).ToHashSet();
        HashSet<string> Ids(string n) => f.Items(n).Select(i => i.Value.Trim()).Where(v => v.Length > 0).ToHashSet(StringComparer.Ordinal);
        return new UpgradesFilter(Tiers("ForbiddenBasicUpgradeTiers"), Tiers("ForbiddenAlterUpgradeTiers"), Ids("NotUpgradeable"), Ids("ForbiddenUpgrades"));
    }

    /// <summary>
    /// 009aacb0 combines the shared hero's Editable (AdvMapHeroShared +0x168) with the map hero's (AdvMapHero +0xb0, reader
    /// 00a0c660) under its OverrideMask (+0x114) by 009a9cf0: TalismanLevel (+0x60) is the map hero's with mask bit 0x40
    /// set, else the larger of the two.
    /// </summary>
    public static int CombineTalismanLevel(int overrideMask, int shared, int map) =>
        (overrideMask & 0x40) != 0 ? map : Math.Max(shared, map);

    /// <summary>Reserve heroes are inline AdvMapHero objects in each player's &lt;ReserveHeroes&gt; list.</summary>
    void ReadReserveHeroes(XElement root, AdvMap m, MapFiles files, HeroTable heroes)
    {
        int i = 0;
        foreach (var p in root.Items("players"))
        {
            if (i >= m.Players.Count) break;
            var mp = m.Players[i++];
            mp.ReserveHeroes.Clear();
            foreach (var item in p.Items("ReserveHeroes"))
            {
                if (item.Element("AdvMapHero") is { } h)
                {
                    var hi = LoadHero(h, files, heroes);
                    mp.ReserveHeroInstances.Add(hi);
                    if (hi.Shared?.Id is { Length: > 0 } id) mp.ReserveHeroes.Add(id);
                }
                else if ((string?)item.Attribute("href") is { Length: > 0 } href && !href.StartsWith('#'))
                {
                    var path = XdbRef.Parse(href, files.MapXdbPath).Path;
                    // The item is an AdvMapHero reference: written inline, or (MMH55 C5M4: Jazaz, Biara) in a file of its
                    // own next to the map — the same record either way, read the same.
                    if (files.Exists(path) && files.LoadXml(path).Root is { Name.LocalName: "AdvMapHero" } ext)
                    {
                        var hi = LoadHero(ext, files, heroes);
                        mp.ReserveHeroInstances.Add(hi);
                        if (hi.Shared?.Id is { Length: > 0 } id) mp.ReserveHeroes.Add(id);
                        continue;
                    }
                    var def = heroes.ByPath(path);
                    if (def != null) mp.ReserveHeroes.Add(def.Id);
                }
            }
        }
    }

    /// <summary>
    /// Some campaign heroes use shared files not named *.(AdvMapHeroShared).xdb (e.g.
    /// MapObjects/Stronghold/Gottai.xdb), which the database's catalogue scan does not pick up, and a user map may carry
    /// a shared hero in its own archive: such a hero is defined from its file for THIS map's game only
    /// (<see cref="HeroTable"/>, <see cref="AdvMap.OwnHeroes"/>) — never in the database, which every game of the
    /// process shares. A campaign variant that reuses a stock hero's InternalName (RedHeaven07_Orlando is "Orlando")
    /// is the game's hero of that name; the stock definition stays the database's.
    /// </summary>
    static void EnsureHeroDef(XElement heroObject, MapFiles files, HeroTable heroes)
    {
        var path = XdbRef.Parse(heroObject.Href("Shared"), files.MapXdbPath).Path;
        if (path.Length == 0 || heroes.ByPath(path) != null) return;
        if (!files.Exists(path)) return;
        var root = files.LoadXml(path).Root;
        if (root == null || root.Name.LocalName != "AdvMapHeroShared") return;
        heroes.Add(GameDatabase.ReadHero(root, path, files.ReadText));
    }

    /// <summary>"BLD_UPG_NONE" → 0, "BLD_UPG_1" → 1 … "BLD_UPG_5" → 5.</summary>
    public static int UpgradeLevel(string s) =>
        s.StartsWith("BLD_UPG_", StringComparison.Ordinal) && int.TryParse(s[8..], out var n) ? n : 0;

    HeroInstance LoadHero(XElement e, MapFiles files, HeroTable heroes)
    {
        EnsureHeroDef(e, files, heroes);
        var hi = _db.LoadHeroInstance(e, files.MapXdbPath, heroes);
        hi.ExeArmyCreatures = e.Items("armySlots").Take(7).Count(s => s.Str("Creature") is { Length: > 0 } c && c != "CREATURE_UNKNOWN" && s.Int("Count") > 0);
        hi.OverrideMask = e.Int("OverrideMask");
        (hi.EditableBallista, hi.EditableFirstAidTent, hi.EditableAmmoCart) = (hi.Ballista, hi.FirstAidTent, hi.AmmoCart);
        // A placed hero only overrides the shared hero's editable data where the map
        // author changed it; empty sections fall back to the shared definition.
        // TODO(exe): confirm the exact OverrideMask bit meanings (observed: 1 = name).
        if (hi.Shared is { } sh)
        {
            if (hi.Attack == 0 && hi.Defence == 0 && hi.SpellPower == 0 && hi.Knowledge == 0)
            { hi.Attack = sh.Attack; hi.Defence = sh.Defence; hi.SpellPower = sh.SpellPower; hi.Knowledge = sh.Knowledge; }
            if (hi.Skills.All(s => s.SkillId == sh.PrimarySkill?.SkillId))
                foreach (var s in sh.Skills) if (hi.Skills.All(x => x.SkillId != s.SkillId)) hi.Skills.Add(s);
            if (hi.Perks.Count == 0) hi.Perks.AddRange(sh.Perks);
            if (hi.Spells.Count == 0) hi.Spells.AddRange(sh.Spells);
            if (hi.FavoriteEnemies.Count == 0) hi.FavoriteEnemies.AddRange(sh.FavoriteEnemies);
            if (!hi.Ballista && !hi.FirstAidTent && !hi.AmmoCart)
            { hi.Ballista = sh.Ballista; hi.FirstAidTent = sh.FirstAidTent; hi.AmmoCart = sh.AmmoCart; }
            hi.TalismanLevel = CombineTalismanLevel(e.Int("OverrideMask"), sh.TalismanLevel, hi.TalismanLevel);
        }
        var nameRef = e.Element("Editable").Href("NameFileRef");
        if ((e.Int("OverrideMask") & 1) != 0 && files.ReadText(nameRef)?.Trim() is { Length: > 0 } name)
            hi.DisplayName = name;
        else if (hi.Shared != null && string.IsNullOrEmpty(hi.DisplayName))
            hi.DisplayName = hi.Shared.Name;
        // SFLB_CombineEditablesStep (009a9c40): mask bit 2 takes the map hero's BiographyFileRef (Editable +0x10), which
        // 009aa5f0 reads into the hero (+0x78) — an empty or missing text gives an empty biography.
        if ((e.Int("OverrideMask") & 2) != 0)
            hi.Biography = files.ReadText(e.Element("Editable").Href("BiographyFileRef")) ?? "";
        return hi;
    }
}
