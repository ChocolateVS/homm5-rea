using H5.Core.Numerics;
using System.Xml.Linq;
using H5.Core.IO;
using H5.Core.Xdb;

namespace H5.Core.Data;

/// <summary>
/// All rules data needed by the game, loaded from the original archives.
/// Load once per process (it reads a few thousand xdb files) and share; it is immutable after loading.
/// </summary>
public sealed class GameDatabase
{
    public Dictionary<string, CreatureDef> Creatures { get; } = new();
    public Dictionary<string, CombatAbilityDef> Abilities { get; } = new();
    public Dictionary<string, SpellDef> Spells { get; } = new();
    public Dictionary<string, SkillDef> Skills { get; } = new();
    public Dictionary<string, ArtifactDef> Artifacts { get; } = new();
    public Dictionary<string, HeroClassDef> HeroClasses { get; } = new();
    public Dictionary<string, WarMachineDef> WarMachines { get; } = new();
    /// <summary>
    /// Heroes by InternalName. A few shared heroes reuse another's InternalName (Tan/Cyrus,
    /// Orlando Haven/Inferno); the entry whose file name matches the name wins here, and every
    /// variant stays reachable through <see cref="HeroesByPath"/> / <see cref="HeroesByName"/>.
    /// </summary>
    public Dictionary<string, HeroDef> Heroes { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Every shared hero by its (AdvMapHeroShared) xdb path.</summary>
    public Dictionary<string, HeroDef> HeroesByPath { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>InternalName → all shared heroes using it.</summary>
    public Dictionary<string, List<HeroDef>> HeroesByName { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DuelPreset> DuelPresets { get; } = new();
    /// <summary>Maps/DuelPresets/dpcoeff.xdb (SDuelPresetCoefficients); null when the file is missing.</summary>
    public DuelPresetCoefficients? DuelPresetCoefficients { get; private set; }
    /// <summary>Artifact set effect id (ARTFSET_EFFECT_*) → member artifacts (DefaultStats ArtifactSets).</summary>
    public Dictionary<string, List<string>> ArtifactSets { get; } = new();
    /// <summary>The DefaultStats ArtifactSets/Sets records in data order (the set index of the exe's set manager, 00e7aaf0).</summary>
    public List<ArtifactSetDef> ArtifactSetDefs { get; } = new();
    /// <summary>Combat arena scenes by name (Scenes/CombatArenas), with their obstacle groups.</summary>
    public Dictionary<string, CombatArenaDef> Arenas { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Terrain/size → arena lists the original picks battlefields from (CombatArenaTypes.xdb).</summary>
    public CombatArenaTable ArenaTable { get; private set; } = new();
    /// <summary>Siege layout per town type (TOWN_HEAVEN, …): walls, gate, towers, moat, siege arena.</summary>
    public Dictionary<string, TownCombatDef> TownCombat { get; private set; } = new();
    /// <summary>The AdvMapTownCombat records under Arenas/ (StartCombat's arena), by <see cref="SiegeLoader.ArenaKey"/>.</summary>
    public Dictionary<string, TownCombatDef> ArenaTownCombats { get; private set; } = new();

    /// <summary>The <see cref="ArenaTownCombats"/> key of an xdb reference (StartCombat's arena), null when it names none.</summary>
    public string? ArenaTownCombatKey(string xdbRef)
    {
        var key = SiegeLoader.ArenaKey(H5.Core.Xdb.XdbRef.Parse(xdbRef).Path);
        return ArenaTownCombats.ContainsKey(key) ? key : null;
    }

    /// <summary>A battle's fortification layout: the arena record <paramref name="arena"/> when one is named, else the town type's.</summary>
    public TownCombatDef? SiegeLayout(string town, string? arena) =>
        !string.IsNullOrEmpty(arena) ? ArenaTownCombats.GetValueOrDefault(SiegeLoader.ArenaKey(arena))
        : TownCombat.GetValueOrDefault(town);
    /// <summary>Fortification hit points by building type (WALL, GATE, BIG_TOWER, …).</summary>
    public Dictionary<string, ArenaBuildingStatsDef> ArenaBuildingStats { get; private set; } = new();
    /// <summary>Moat damage and effects per town type.</summary>
    public Dictionary<string, MoatDef> Moats { get; private set; } = new();
    public RpgStats Stats { get; private set; } = null!;
    /// <summary>DefaultStats combat/Creatures/Haven/ChampionChargePattern and combat/Creatures/Dungeon/AcidicHydraPattern.</summary>
    public AttackPattern? ChampionChargePattern { get; private set; }
    public AttackPattern? AcidicHydraPattern { get; private set; }
    /// <summary>DefaultStats combat/Creatures/ConjuredPhoenix: the RPGCombatUniqueCreatureStats record (exe RPGStats +0x530).</summary>
    public System.Xml.Linq.XElement? ConjuredPhoenix { get; private set; }
    /// <summary>DefaultStats combat/HeroSpecializations/Necromancer/AvatarOfDeath_Creature: the RPGCombatUniqueCreatureStats
    /// record of Avatar of Death (exe RPGStats +0x880, read by FUN_00862320).</summary>
    public System.Xml.Linq.XElement? AvatarOfDeath { get; private set; }
    public ExperienceTable Experience { get; } = new();
    public List<string> Warnings { get; } = new();

    const string CreatureTable = "GameMechanics/RefTables/Creatures.xdb";
    const string SpellTable = "GameMechanics/RefTables/UndividedSpells.xdb";
    const string AbilityTable = "GameMechanics/RefTables/CombatAbilities.xdb";
    const string SkillTable = "GameMechanics/RefTables/Skills.xdb";
    const string ArtifactTable = "GameMechanics/RefTables/Artifacts.xdb";
    const string HeroClassTable = "GameMechanics/RefTables/HeroClass.xdb";
    const string WarMachineTable = "GameMechanics/RefTables/WarMachines.xdb";
    const string StatsFile = "GameMechanics/RPGStats/DefaultStats.xdb";
    const string DuelPresetsFile = "UI/MPDMLobby/presets.(DuelPresets).xdb";

    XdbLoader _x = null!;

    public static GameDatabase Load(PakFileSystem fs)
    {
        var db = new GameDatabase { _x = new XdbLoader(fs) };
        db.Stats = new RpgStats(db._x.Load(StatsFile).Root!);
        db.LoadStatsPatterns();
        db.LoadAbilities();
        db.LoadCreatures();
        db.LoadSpells();
        db.LoadSkills();
        db.LoadArtifacts();
        db.LoadHeroClasses();
        db.LoadWarMachines();
        db.LoadHeroes(fs);
        db.LoadDuelPresets();
        db.DuelPresetCoefficients = DuelPresetCoefficients.Load(db._x);
        db.LoadArtifactSets();
        db.Arenas = ArenaLoader.Load(db._x);
        db.ArenaTable = CombatArenaTable.Load(db._x);
        db.TownCombat = SiegeLoader.LoadTownCombat(db._x);
        db.ArenaTownCombats = SiegeLoader.LoadArenaTownCombats(db._x);
        db.ArenaBuildingStats = SiegeLoader.LoadBuildingStats(db._x);
        db.Moats = SiegeLoader.LoadMoats(db._x);
        db._x = null!;
        return db;
    }

    public CreatureDef Creature(string id) =>
        Creatures.TryGetValue(id, out var c) ? c : throw new KeyNotFoundException($"Unknown creature {id}");

    public SpellDef? Spell(string id) => Spells.TryGetValue(id, out var s) ? s : null;

    // ---------------------------------------------------------------- tables

    IEnumerable<(string Id, XElement Obj, string File)> ReadTable(string table, string objName)
    {
        var root = _x.Load(table).Root!;
        foreach (var item in root.Element("objects")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            var id = item.Str("ID");
            var objRef = item.Element(objName);
            if (id.Length == 0 || objRef == null) continue;
            var href = (string?)objRef.Attribute("href");
            if (string.IsNullOrEmpty(href) && !objRef.HasElements) continue;
            XElement? obj; string file;
            if (string.IsNullOrEmpty(href)) { obj = objRef; file = table; }   // fields written directly under <obj>
            else if (href.StartsWith("#n:inline")) { obj = objRef.Elements().FirstOrDefault() ?? objRef; file = table; } // <Obj><Type>…</Type></Obj>
            else
            {
                var r = XdbRef.Parse(href, table);
                if (!_x.FileSystem.Exists(r.Path)) { Warnings.Add($"{table}: {id} -> missing {r.Path}"); continue; }
                obj = _x.Load(r.Path).Root; file = r.Path;
            }
            if (obj != null) yield return (id, obj, file);
        }
    }

    string Text(XElement? e, string name, string file) => _x.ReadText(e.Href(name), file)?.Trim() ?? "";

    void LoadAbilities()
    {
        foreach (var (id, o, f) in ReadTable(AbilityTable, "obj"))
            Abilities[id] = new CombatAbilityDef
            {
                Id = id,
                Name = Text(o, "NameFileRef", f),
                Description = Text(o, "DescriptionFileRef", f),
                ActivatedSpell = o.Str("ActivatedSpell", "SPELL_NONE"),
            };
    }

    void LoadCreatures()
    {
        foreach (var (id, o, f) in ReadTable(CreatureTable, "Obj"))
        {
            if (id == "CREATURE_UNKNOWN") continue;
            var c = new CreatureDef
            {
                Id = id, SourcePath = f, Stock = StockTables.Kept(_x.FileSystem, CreatureTable, id),
                Number = StockTables.EnumValue(_x.FileSystem, "CreatureType", id) ?? -1,
                Attack = o.Int("AttackSkill"), Defence = o.Int("DefenceSkill"), Shots = o.Int("Shots"),
                MinDamage = o.Int("MinDamage"), MaxDamage = o.Int("MaxDamage"), Speed = o.Int("Speed"),
                Initiative = o.Int("Initiative"), Flying = o.Bool("Flying"), Health = o.Int("Health"),
                TimeToCommand = XmlHelpers.FloatValue(o.Element("TimeToCommand")),
                SpellPoints = o.Int("SpellPoints"), SpellPoints1 = o.Int("SpellPoints1"), SpellPoints2 = o.Int("SpellPoints2"), Exp = o.Int("Exp"), Power = o.Int("Power"), PresetPrice = o.Int("PresetPrice"),
                Tier = o.Int("CreatureTier"), Upgrade = o.Bool("Upgrade"), PairCreature = o.Str("PairCreature"),
                Town = o.Str("CreatureTown"), WeeklyGrowth = o.Int("WeeklyGrowth"), Cost = Resources.Parse(o.Element("Cost")),
                CombatSize = Math.Max(1, o.Int("CombatSize", 1)), Range = o.Int("Range"), BaseCreature = o.Str("BaseCreature"),
                Upgrades = o.StrItems("Upgrades"), Abilities = o.StrItems("Abilities").ToHashSet(),
                Element1 = o.Element("MagicElement").Str("First", "ELEMENT_NONE"),
                Element2 = o.Element("MagicElement").Str("Second", "ELEMENT_NONE"),
                VisualPath = XdbRef.Parse(o.Href("Visual"), f).Path is { Length: > 0 } vp ? vp : null,
                MonsterSharedPath = XdbRef.Parse(o.Href("MonsterShared"), f).Path is { Length: > 0 } mp ? mp : null,
            };
            foreach (var ks in o.Items("KnownSpells"))
                c.KnownSpells.Add((ks.Str("Spell"), MasteryParse.Parse(ks.Str("Mastery"))));
            c.Pattern = ParsePattern(_x.Resolve(o.Element("PatternAttack"), f));
            if (c.VisualPath != null && _x.FileSystem.Exists(c.VisualPath))
            {
                var vis = _x.Load(c.VisualPath).Root;
                c.Name = Text(vis, "CreatureNameFileRef", c.VisualPath);
                c.Description = Text(vis, "DescriptionFileRef", c.VisualPath);
            }
            if (c.Name.Length == 0) c.Name = id;
            Creatures[id] = c;
        }
    }

    static AttackPattern? ParsePattern(XElement? e)
    {
        if (e == null) return null;
        var p = new AttackPattern
        {
            RotateToMainTarget = e.Bool("RotateToMainTarget"),
            MainCoefficient = (float)e.Dbl("DamageToMainTargetCoefficient", 1),
            OtherCoefficient = (float)e.Dbl("DamageToOtherTargetsCoefficient", 1),
            DamageAll = e.Bool("DamageAll"),
        };
        foreach (var r in e.Items("Patterns"))
            p.Rotations.Add((r.Items("cells").Select(c => (c.Int("x"), c.Int("y"))).ToList(), (float)r.Dbl("AngleRotateTo")));
        return p.Rotations.Count == 0 ? null : p;
    }

    void LoadStatsPatterns()
    {
        var combat = _x.Load(StatsFile).Root?.Element("combat");
        var creatures = combat?.Element("Creatures");
        ChampionChargePattern = ParsePattern(_x.Resolve(creatures?.Element("Haven")?.Element("ChampionChargePattern"), StatsFile));
        AcidicHydraPattern = ParsePattern(_x.Resolve(creatures?.Element("Dungeon")?.Element("AcidicHydraPattern"), StatsFile));
        ConjuredPhoenix = _x.Resolve(creatures?.Element("ConjuredPhoenix"), StatsFile);
        AvatarOfDeath = _x.Resolve(combat?.Element("HeroSpecializations")?.Element("Necromancer")?.Element("AvatarOfDeath_Creature"), StatsFile);
    }

    void LoadSpells()
    {
        foreach (var (id, o, f) in ReadTable(SpellTable, "Obj"))
        {
            if (o.Name.LocalName != "Spell") continue;
            Spells[id] = new SpellDef
            {
                Id = id, SourcePath = f, Stock = StockTables.Kept(_x.FileSystem, SpellTable, id),
                Index = StockTables.EnumValue(_x.FileSystem, "SpellID", id) ?? -1,
                Name = Text(o, "NameFileRef", f),
                Description = Text(o, "LongDescriptionFileRef", f),
                Level = o.Int("Level"), School = o.Str("MagicSchool"), RequiredHeroLevel = o.Int("RequiredHeroLevel"),
                IsAimed = o.Bool("IsAimed"), ManaCost = o.Int("TrainedCost"), PresetPrice = o.Int("PresetPrice"),
                Damage = o.Items("damage").Select(PowerFormula.Parse).ToArray(),
                Duration = o.Items("duration").Select(PowerFormula.Parse).ToArray(),
                IsAreaAttack = o.Bool("IsAreaAttack"), CanSelectDead = o.Bool("CanSelectDead"),
                Target = o.Str("Target"), Element = o.Str("Element", "ELEMENT_NONE"),
                ResourceCost = o.Element("sSpellCost") is { } sc && Resources.Parse(sc) is var rc && rc != new Resources(0, 0, 0, 0, 0, 0, 0) ? rc : null,
            };
        }
    }

    /// <summary>AIRacesValues children in town-type order (TOWN_HEAVEN = 3 … TOWN_STRONGHOLD = 10).</summary>
    static readonly string[] AiRaces = { "Haven", "Sylvan", "Academy", "Dungeon", "Necropolis", "Inferno", "Fortress", "Stronghold" };

    void LoadSkills()
    {
        foreach (var (id, o, f) in ReadTable(SkillTable, "obj"))
        {
            var nameRef = o.Element("NameFileRef")?.Elements("Item").FirstOrDefault(i => i.Attribute("href") != null)
                          ?? o.Element("NameFileRef");
            var s = new SkillDef
            {
                Id = id, SkillType = o.Str("SkillType"), HeroClass = o.Str("HeroClass"), BasicSkillId = o.Str("BasicSkillID"),
                Name = _x.ReadText((string?)nameRef?.Attribute("href"), f)?.Trim() ?? "",
            };
            foreach (var p in o.Items("SkillPrerequisites"))
            {
                s.Prerequisites.AddRange(p.StrItems("dependenciesIDs"));
                s.PrerequisitesByClass.Add((p.Str("Class"), p.Items("dependenciesIDs").Select(i => SkillOrNone(i.Value.Trim())).ToList()));
            }
            if (o.Element("AIRacesValues") is { } ai)
                for (int r = 0; r < AiRaces.Length; r++)
                {
                    var v = ai.Element(AiRaces[r]);
                    s.AiRaceValues[3 * r] = v.Int("CommanderValue");
                    s.AiRaceValues[3 * r + 1] = v.Int("CollectorSupplierValue");
                    s.AiRaceValues[3 * r + 2] = v.Int("FreelancerValue");
                }
            Skills[id] = s;
        }
    }

    void LoadArtifacts()
    {
        foreach (var (id, o, f) in ReadTable(ArtifactTable, "obj"))
        {
            var m = o.Element("HeroStatsModif");
            Artifacts[id] = new ArtifactDef
            {
                Id = id, Stock = StockTables.Kept(_x.FileSystem, ArtifactTable, id),
                Name = Text(o, "NameFileRef", f), Description = Text(o, "DescriptionFileRef", f),
                Type = o.Str("Type"), Slot = o.Str("Slot"), CostOfGold = o.Int("CostOfGold"), PresetPrice = o.Int("PresetPrice"),
                Attack = m.Int("Attack"), Defence = m.Int("Defence"), Knowledge = m.Int("Knowledge"),
                SpellPower = m.Int("SpellPower"), Morale = m.Int("Morale"), Luck = m.Int("Luck"),
            };
        }
    }

    void LoadHeroClasses()
    {
        foreach (var (id, o, f) in ReadTable(HeroClassTable, "obj"))
        {
            var a = o.Element("AttributeProbs");
            HeroClasses[id] = new HeroClassDef
            {
                Id = id, Name = Text(o, "NameFileRef", f),
                AttributeChances = new[] { a.Int("OffenceProb"), a.Int("DefenceProb"), a.Int("SpellpowerProb"), a.Int("KnowledgeProb") },
            };
        }
    }

    void LoadWarMachines()
    {
        foreach (var (id, o, f) in ReadTable(WarMachineTable, "Obj"))
            WarMachines[id] = new WarMachineDef
            {
                VisualPath = XdbRef.Parse(o.Href("Visual"), f).Path is { Length: > 0 } vp ? vp : null,
                Id = id, Shots = o.Int("Shots"), Initiative = o.Int("Initiative"), Health = o.Int("Health"),
                CombatSize = o.Int("CombatSize", 1), Cost = Resources.Parse(o.Element("Cost")), PresetPrice = o.Int("PresetPrice"),
                TimeToCommand = XmlHelpers.FloatValue(o.Element("TimeToCommand")),
                Offense = o.StrItems("Offense").Select(s => (int)XmlHelpers.ParseDouble(s)).ToArray(),
                Defense = o.StrItems("Defense").Select(s => (int)XmlHelpers.ParseDouble(s)).ToArray(),
                MinDamageFactor = o.StrItems("MinDamageFactor").Select(s => XmlHelpers.ParseDouble(s)).ToArray(),
                MaxDamageFactor = o.StrItems("MaxDamageFactor").Select(s => XmlHelpers.ParseDouble(s)).ToArray(),
            };
    }

    void LoadHeroes(PakFileSystem fs)
    {
        foreach (var path in fs.Enumerate("MapObjects/").Where(p => p.EndsWith(".(AdvMapHeroShared).xdb", StringComparison.OrdinalIgnoreCase)))
        {
            XElement root;
            try { root = _x.Load(path).Root!; } catch (Exception e) { Warnings.Add($"{path}: {e.Message}"); continue; }
            RegisterHero(ReadHero(root, path, _x.ReadText));
        }
        // The exe's list of all heroes is RPGRoot's HEROES_ANY group (00837590; AdventureDb.InHeroesAny): every member
        // is a hero from the start, also one whose file the name scan above misses (MMH55's OrnellaNecro, Agbeth).
        // Done here, not when the adventure rules load or a map places the hero: the database does not change after
        // Load, whatever the process loads next.
        const string rpgRoot = "GameMechanics/RPGStats/RPGRoot.xdb";
        if (!fs.Exists(rpgRoot)) return;
        foreach (var item in _x.Load(rpgRoot).Root?.Element("SharedGroups")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            if (item.Str("ID") != "HEROES_ANY") continue;
            var gp = XdbRef.Parse(item.Href("Group"), rpgRoot).Path;
            if (gp.Length == 0 || !fs.Exists(gp)) continue;
            foreach (var l in _x.Load(gp).Root?.Element("links")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                EnsureHero(XdbRef.Parse((string?)l.Attribute("href"), gp).Path, _x);
        }
    }

    /// <summary>
    /// A shared hero (AdvMapHeroShared) from its record. <paramref name="readText"/>(href, the record's path) reads a text
    /// file: the archives' for the database's heroes, the map's files for a hero only a map defines (MapLoader) — one
    /// reader, so a hero reads the same whoever defines it.
    /// </summary>
    public static HeroDef ReadHero(XElement root, string path, Func<string?, string?, string?> readText)
    {
        string Text(XElement? e, string name) => readText(e.Href(name), path)?.Trim() ?? "";
        var ed = root.Element("Editable");
        var h = new HeroDef
        {
            Id = root.Str("InternalName"), SourcePath = path, Class = root.Str("Class"),
            Specialization = root.Str("Specialization"), Town = root.Str("TownType"),
            Name = Text(ed, "NameFileRef"),
            SpecializationName = Text(root, "SpecializationNameFileRef"),
            SpecializationDescription = Text(root, "SpecializationDescFileRef"),
        };
        var ps = root.Element("PrimarySkill");
        if (ps != null && ps.Str("SkillID") is { Length: > 0 } psId && psId != "HERO_SKILL_NONE")
            h.PrimarySkill = new SkillEntry(psId, MasteryParse.Parse(ps.Str("Mastery")));
        ReadEditable(ed, out h.Attack, out h.Defence, out h.SpellPower, out h.Knowledge, h.Skills, h.Perks, h.Spells,
            out h.Ballista, out h.FirstAidTent, out h.AmmoCart);
        h.FavoriteEnemies.AddRange(ed.Items("FavoriteEnemies").Select(e => e.Value.Trim()).Where(v => v.StartsWith("CREATURE_")));
        h.TalismanLevel = ed.Int("TalismanLevel");
        if (h.Id.Length == 0) h.Id = Path.GetFileName(path).Split('.')[0];
        return h;
    }

    /// <summary>
    /// Defines the shared hero of an archive path that the *.(AdvMapHeroShared).xdb scan missed (a file named otherwise,
    /// such as MMH55's OrnellaNecro / Agbeth members of RPGRoot's HEROES_ANY group, the exe's list of all heroes):
    /// the hero exists from the start, not only once some map that places it has been loaded. Returns the hero, or null
    /// when the path is not a shared hero. Load only.
    /// </summary>
    HeroDef? EnsureHero(string sharedPath, XdbLoader x)
    {
        var path = PakFileSystem.Normalize(sharedPath);
        if (HeroByPath(path) is { } known) return known;
        if (path.Length == 0 || !x.FileSystem.Exists(path)) return null;
        XElement? root;
        try { root = x.Load(path).Root; } catch (Exception e) { Warnings.Add($"{path}: {e.Message}"); return null; }
        if (root == null || root.Name.LocalName != "AdvMapHeroShared") return null;
        var h = ReadHero(root, path, x.ReadText);
        RegisterHero(h);
        return h;
    }

    /// <summary>Adds a shared hero to the lookups — at database load only: a hero that one map defines belongs to that
    /// game's <see cref="HeroTable"/>, never here (the database is shared by every game of the process).</summary>
    public void RegisterHero(HeroDef h)
    {
        HeroesByPath[h.SourcePath] = h;
        if (!HeroesByName.TryGetValue(h.Id, out var list)) HeroesByName[h.Id] = list = new();
        list.RemoveAll(x => x.SourcePath.Equals(h.SourcePath, StringComparison.OrdinalIgnoreCase));
        list.Add(h);
        static bool NameMatches(HeroDef d) => Path.GetFileName(d.SourcePath).Split('.')[0].Equals(d.Id, StringComparison.OrdinalIgnoreCase);
        if (!Heroes.TryGetValue(h.Id, out var cur) || (!NameMatches(cur) && NameMatches(h))) Heroes[h.Id] = h;
    }

    public HeroDef? HeroByPath(string sharedPath) =>
        HeroesByPath.TryGetValue(PakFileSystem.Normalize(sharedPath), out var h) ? h : null;

    static void ReadEditable(XElement? ed, out int att, out int def, out int sp, out int kn,
        List<SkillEntry> skills, List<string> perks, List<string> spells, out bool ballista, out bool tent, out bool cart)
    {
        att = ed.Int("Offence"); def = ed.Int("Defence"); sp = ed.Int("Spellpower"); kn = ed.Int("Knowledge");
        foreach (var s in ed.Items("skills"))
            skills.Add(new SkillEntry(s.Str("SkillID"), MasteryParse.Parse(s.Str("Mastery"))));
        perks.AddRange(ed.StrItems("perkIDs"));
        spells.AddRange(ed.StrItems("spellIDs"));
        ballista = ed.Bool("Ballista"); tent = ed.Bool("FirstAidTent"); cart = ed.Bool("AmmoCart");
    }

    /// <summary><paramref name="heroes"/>: the game's hero table when the instance belongs to a map (its Shared may be a
    /// hero only that map defines); the database's own heroes otherwise (duel presets).</summary>
    public HeroInstance LoadHeroInstance(XElement root, string path, HeroTable? heroes = null)
    {
        var sharedPath = XdbRef.Parse(root.Href("Shared"), path).Path;
        var shared = heroes != null ? heroes.ByPath(sharedPath) : HeroByPath(sharedPath);
        var hi = new HeroInstance
        {
            SourcePath = path, Shared = shared, DisplayName = root.Str("Name"),
            Experience = root.Int("Experience"),
        };
        hi.Level = Experience.LevelFor(hi.Experience);
        hi.FavoriteEnemies.AddRange(root.Element("Editable").Items("FavoriteEnemies").Select(e => e.Value.Trim()).Where(v => v.StartsWith("CREATURE_")));
        foreach (var s in root.Items("armySlots"))
            if (s.Str("Creature") is { Length: > 0 } cr && cr != "CREATURE_UNKNOWN" && s.Int("Count") > 0)
                hi.Army.Add(new ArmySlot(cr, s.Int("Count")));
        hi.Artifacts.AddRange(root.StrItems("artifactIDs"));
        ReadEditable(root.Element("Editable"), out hi.Attack, out hi.Defence, out hi.SpellPower, out hi.Knowledge,
            hi.Skills, hi.Perks, hi.Spells, out hi.Ballista, out hi.FirstAidTent, out hi.AmmoCart);
        hi.TalismanLevel = root.Element("Editable").Int("TalismanLevel");
        // The class's primary skill (e.g. Training for Knights) is always known.
        if (shared?.PrimarySkill is { } primary && hi.Skills.All(s => s.SkillId != primary.SkillId))
            hi.Skills.Insert(0, primary);
        return hi;
    }

    void LoadArtifactSets()
    {
        foreach (var set in Stats.Node("ArtifactSets/Sets")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            ArtifactSets[set.Str("Effect")] = set.Items("Artifacts").Select(a => a.Str("Artifact")).Where(a => a.Length > 0).ToList();
            string Ref(string? href) => _x.ReadText(href, StatsFile)?.Trim() ?? "";
            ArtifactSetDefs.Add(new ArtifactSetDef
            {
                Effect = set.Str("Effect"),
                Members = set.Items("Artifacts").Select(a => new ArtifactSetMember(a.Str("Artifact"),
                    a.Bool("CombinesAtPuton"), a.Bool("CombinesAtBackpack"))).ToList(),
                Name = Ref(set.Href("NameFileRef")),
                Description = Ref(set.Href("DescriptionFileRef")),
                CombinedDescriptions = set.Items("CombinedDescriptionsFileRefs").Select(i => Ref((string?)i.Attribute("href"))).ToList(),
                ClassBonuses = set.Items("CombinedHeroClassBonusesDescs")
                    .Select(i => (i.Str("HeroClass"), Ref(i.Href("BonusDescFileRef")))).ToList(),
            });
        }
    }

    /// <summary>A skill enum item as the exe reads it: empty = HERO_SKILL_NONE (0).</summary>
    static string SkillOrNone(string id) => id.Length == 0 ? "HERO_SKILL_NONE" : id;

    void LoadDuelPresets()
    {
        var root = _x.Load(DuelPresetsFile).Root!;
        int index = 0;
        foreach (var item in root.Items("presets"))
        {
            var heroRef = XdbRef.Parse(item.Href("PresetHero"), DuelPresetsFile);
            if (heroRef.IsEmpty || !_x.FileSystem.Exists(heroRef.Path)) { Warnings.Add($"duel preset {index}: missing hero"); index++; continue; }
            var hi = LoadHeroInstance(_x.Load(heroRef.Path).Root!, heroRef.Path);
            var name = _x.ReadText(item.Href("PresetNameFileRef"), DuelPresetsFile)?.Trim();
            var heroRoot = _x.Load(heroRef.Path).Root;
            DuelPresets.Add(new DuelPreset
            {
                Index = index++, Hero = hi, Name = string.IsNullOrEmpty(name) ? hi.DisplayName : name,
                PresetPrice = heroRoot.Int("PresetPrice"),
                EditableSkills = heroRoot!.Element("Editable").Items("skills")
                    .Select(s => new SkillEntry(s.Str("SkillID"), MasteryParse.Parse(s.Str("Mastery")))).ToList(),
                EditablePerks = heroRoot.Element("Editable").Items("perkIDs").Select(i => SkillOrNone(i.Value.Trim())).ToList(),
                PrimarySkillMastery = MasteryParse.Parse(heroRoot.Str("PrimarySkillMastery")),
            });
        }
    }
}

/// <summary>
/// Hero experience thresholds as H5_Game.exe builds them (00b4c6b0, table at 01026d90 indexed by level): levels 1..12
/// are the constants at 00f755e0; each later step is trunc(chop(previous step × 1.2f (00e12f1c))) up to level 24, then
/// trunc(chop(chop((level − 13) × step) × 0.1f (00e12f10))) — FILD / FMUL (FIMUL), and FISTP under FNSTCW; OR AH,0xc
/// (00b4c760..00b4c77e, 00b4c7b7..00b4c7d9), i.e. truncation, not rounding — summed and clamped to [0, 2³¹−1]; level
/// 41 and above read 2³¹−1. The products are single precision (the game's control word, _PC_24; only levels 37–40
/// depend on it): level 15 at 34140 (5356.8 → 5356), 18 at 57533. Neither the earlier round-to-nearest reading nor the
/// Editor Documentation table (HOMM5_Hero_Level_and_Experience.pdf, 57539 at 18) follows the exe.
/// </summary>
public sealed class ExperienceTable
{
    static readonly long[] _levels = Build();

    static long[] Build()
    {
        int[] first = { 0, 1000, 2000, 3200, 4600, 6200, 8000, 10000, 12200, 14700, 17500, 20600 };
        var t = new long[40];
        for (int i = 0; i < first.Length; i++) t[i] = first[i];
        int step = first[^1] - first[^2], total = first[^1];
        for (int level = 13; level <= 40; level++)
        {
            step = (int)(level <= 24 ? X87.Mul(step, 1.2f) : X87.Mul(X87.Mul(level - 13, step), 0.1f));
            total = (int)Math.Clamp((long)total + step, 0, int.MaxValue);
            t[level - 1] = total;
        }
        return t;
    }

    /// <summary>Experience needed for a level (1-based).</summary>
    public long For(int level) => level > _levels.Length ? int.MaxValue : _levels[Math.Max(level, 1) - 1];

    public int LevelFor(long exp)
    {
        int lvl = 1;
        while (lvl < _levels.Length && exp >= _levels[lvl]) lvl++;
        return lvl;
    }
}

/// <summary>Path-addressable view of DefaultStats.xdb, e.g. Get("combat/Creatures/Haven/Bash_ProcFactor").</summary>
public sealed class RpgStats
{
    readonly XElement root;

    // The engines read the same paths many thousands of times per decision (each read walked the tree and parsed the
    // text), so a path's node and a read's value are kept. Any change under the root (tests set values) drops them.
    // Held outside the instance: the loaded data stays as loaded (the shared-database fingerprint walks its fields).
    sealed class Cache
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, XElement?> Nodes = new(StringComparer.Ordinal);
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(string, double), double> Values = new();
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<XElement, Cache> Caches = new();

    public RpgStats(XElement root) => this.root = root;

    Cache Cached => Caches.TryGetValue(root, out var c) ? c : Caches.GetValue(root, r =>
    {
        var n = new Cache();
        r.Changed += (_, _) => { n.Nodes.Clear(); n.Values.Clear(); };
        return n;
    });

    public XElement Root => root;

    public XElement? Node(string path) => Cached.Nodes.GetOrAdd(path, Find);

    XElement? Find(string path)
    {
        XElement? e = root;
        foreach (var part in path.Split('/'))
        {
            if (e == null) return null;
            e = e.Element(part);
        }
        return e;
    }

    public double Get(string path, double def = 0)
    {
        var values = Cached.Values;
        if (values.TryGetValue((path, def), out var v)) return v;
        v = Node(path) is { HasElements: false } n ? H5.Core.Numerics.X87.ParseFloat(n.Value) : def;
        values[(path, def)] = v;
        return v;
    }
    public string Str(string path, string def = "") => Node(path)?.Value.Trim() ?? def;
    public bool Bool(string path, bool def = false) => Node(path)?.Value.Trim() is { } s ? s == "true" : def;
    public double[] Array(string path) =>
        Node(path)?.Elements("Item").Select(i => XmlHelpers.ParseDouble(i.Value)).ToArray() ?? System.Array.Empty<double>();
}
