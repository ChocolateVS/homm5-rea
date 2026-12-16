using System.Xml.Linq;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;
using H5.Core.Xdb;

namespace H5.Adventure.Engine;

// The render side's draws on the version tracker at a new game (docs/rules/WORLD_IDS.md "Render-side tracker draws"):
// every start of an animated visual (008b8710) draws once when its AnimSet has the animation, and the map-object
// constructors and inits start their visuals at fixed points. They are replayed here, without rendering, at the
// object's place in the passes so the gameplay draws that follow them come off the same stream as in the exe.
public sealed partial class Adventure
{
    /// <summary>008b8710: one raw tracker draw when the visual's AnimSet has the animation and its length is not 0.</summary>
    void StartVisual(XElement? model, XElement? animSet, string file, string kind = "idle00")
    {
        if (VisualStart.Length(Db.Catalog.Xdb, model, animSet, file, kind) > 0) TrackerDraw();
    }

    /// <summary>
    /// The main visual's start (004b6400, "idle00") with the shared's Model (+0x44) and AnimSet (+0x4c): the base
    /// constructor 00ce1ac0 / 00ce1e10 → 00ce1160 (the render pair; AnimSet argument 0 = the shared's) → the object's
    /// vf 0x110, which is the base's 00ce08b0 while the base constructor runs.
    /// </summary>
    void BaseVisual(SharedDef sh) => StartVisual(sh.Raw?.Element("Model"), sh.Raw?.Element("AnimSet"), sh.Path);

    /// <summary>
    /// A flagged object's vf 0x110 = 00451f30: 004b6480 "idle00" on the main visual (+0x50) and "idle01" on the second
    /// one (+0xd4), both of the shared's Model and AnimSet (00452930: the second with Effect +0x8c, the main one with
    /// EffectWhenOwned +0x94). Called by the owner set-up of the inits (00451c90: mine 00b08a60, garrison 00ca4980,
    /// warren 004578b0, abandoned mine 008b59d0 → 00b081d0; dwelling 009a7700; town 00cd79d0).
    /// </summary>
    void OwnedVisuals(SharedDef sh)
    {
        var (model, set) = (sh.Raw?.Element("Model"), sh.Raw?.Element("AnimSet"));
        StartVisual(model, set, sh.Path, "idle00");
        StartVisual(model, set, sh.Path, "idle01");
    }

    /// <summary>
    /// The flagged constructor 00452ba0 → 00452ad0 → 00452930 (only with a shared, vf 0x8c): the second visual's render
    /// pair, then 00ce1160 for the main one — whose vf 0x110 call is already the flagged 00451f30 — and vf 0x110 once more.
    /// </summary>
    void FlaggedVisuals(SharedDef sh)
    {
        if (sh.Raw == null) return;
        OwnedVisuals(sh);
        OwnedVisuals(sh);
    }

    /// <summary>A static (passes 1 and 2, 00a80000): the base start, and one more when ScalePercent (desc +0x88) is not
    /// 100 (004b6dd0 sets the scale, 004b6400 starts the visual again).</summary>
    void StaticVisuals(MapObject o)
    {
        if (ReferenceEquals(o.Shared, SharedDef.Empty)) return;
        BaseVisual(o.Shared);
        if (o.ScalePercent != 100) BaseVisual(o.Shared);
    }

    /// <summary>A monster's visual source (004ef190): the creature's MonsterShared (creature +0xd4: Model +0x44, AnimSet +0x4c).</summary>
    SharedDef? MonsterShared(string creature) =>
        Core.Creatures.TryGetValue(creature, out var c) && c.MonsterSharedPath is { } p && Db.Catalog.Get(p) is { Raw: not null } sh ? sh : null;

    /// <summary>004effd0's base part: a placed monster is built on the map's shared, a random one on the picked group
    /// entry (0041ca20 hands 004effd0 the SAdvMapMonsterShared it drew: that group's file, also for a creature that
    /// another group gives through another file).</summary>
    void MonsterBaseVisual(MapObject o, string creature, string? groupFile) =>
        BaseVisual(o.Creature != null ? o.Shared : groupFile != null ? Db.Catalog.Get(groupFile)
            : Db.MonsterGroupShared.TryGetValue(creature, out var p) ? Db.Catalog.Get(p) : SharedDef.Empty);

    /// <summary>
    /// 004ef190 (004f06c9, after the stacks): 00ce1160 → vf 0x110 (00ce08b0), then vf 0x110 again (004ef3f2), with the
    /// MonsterShared's Model (+0x44) and AnimSet (+0x4c); each one the shared leaves empty (or all of them without a
    /// MonsterShared) is taken from the creature's CreatureVisual (004bcbc0) AnimCharacter (+0x88, reader 00ad7580; an
    /// SCharacter, 004f0dc0): Model +0x44, AdvMapAnimSet +0x54 (004ef2d1..004ef331).
    /// </summary>
    void MonsterPairVisuals(string creature)
    {
        var sh = MonsterShared(creature);
        XElement? model = sh?.Raw?.Element("Model"), set = sh?.Raw?.Element("AnimSet");
        string file = sh?.Path ?? "";
        if (!HasRef(model) || !HasRef(set))
        {
            if (CreatureCharacter(creature) is var (ch, chFile))
            {
                if (!HasRef(model)) model = ch.Element("Model");
                if (!HasRef(set)) (set, file) = (ch.Element("AdvMapAnimSet"), chFile);
            }
        }
        // Only the AnimSet decides the draw (a model that does not load gives the 2000 ms default length), so the AnimSet's
        // file resolves both references.
        StartVisual(model, set, file);
        StartVisual(model, set, file);
    }

    static bool HasRef(XElement? e) => e != null && (!string.IsNullOrEmpty((string?)e.Attribute("href")) || e.HasElements);

    /// <summary>The creature's CreatureVisual AnimCharacter (an SCharacter), with the file its references resolve in.</summary>
    (XElement Character, string File)? CreatureCharacter(string creature)
    {
        var xdb = Db.Catalog.Xdb;
        if (!Core.Creatures.TryGetValue(creature, out var c) || c.VisualPath is not { } vp || !xdb.FileSystem.Exists(vp)) return null;
        var reference = xdb.Load(vp).Root?.Element("AnimCharacter");
        var href = (string?)reference?.Attribute("href");
        if (string.IsNullOrEmpty(href)) return null;
        if (href.StartsWith("#n:inline", StringComparison.Ordinal))
            return reference!.Elements().FirstOrDefault() is { } inl ? (inl, vp) : null;
        var file = XdbRef.Parse(href, vp).Path;
        return file.Length > 0 && xdb.FileSystem.Exists(file) && xdb.Load(file).Root is { } root ? (root, file) : null;
    }

    /// <summary>
    /// A town's Exterior parts (00cd5be0: one render pair per <c>upgrades</c> item — Model item +4, the Exterior's
    /// AnimSet +0x44 — each started by 004b6400), for a TownShared Type other than 0 (as the ids, WorldIds.TownRule).
    /// </summary>
    void TownExteriorVisuals(SharedDef sh)
    {
        if (sh.TownType == "TOWN_SPECIAL" || Db.Catalog.TownExterior(sh) is not var (ex, file)) return;
        var set = ex.Element("AnimSet");
        foreach (var item in ex.Element("upgrades")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            StartVisual(item.Element("Model"), set, file);
    }

    /// <summary>The shared a map town is built from: the picked TOWN_ANY shared of a random town (0041b5e0), null when
    /// no town is made.</summary>
    SharedDef? TownVisualShared(MapObject o)
    {
        var shared = o.PlacedShared ?? o.Shared;
        if (shared.TownType != "TOWN_RANDOM_TYPE") return shared;
        var picked = new WorldFacts(this).RandomTown(o);
        return picked == null || ReferenceEquals(picked, SharedDef.Empty) ? null : picked;
    }

    /// <summary>00cd6bc0: the flagged constructor, then the Exterior parts.</summary>
    void TownCtorVisuals(MapObject o)
    {
        if (TownVisualShared(o) is not { } sh) return;
        BaseVisual(sh);
        FlaggedVisuals(sh);
        TownExteriorVisuals(sh);
    }

    /// <summary>00cd79d0 → 00451c90 → the town's vf 0x110 = 00ccf320: 00451f30, then 004b6400 on every Exterior part.</summary>
    void TownInitVisuals(MapObject o)
    {
        if (TownVisualShared(o) is not { } sh) return;
        OwnedVisuals(sh);
        TownExteriorVisuals(sh);
    }

    /// <summary>
    /// A hero's map object (008e23a0 / 008e36c0 → 008e2640): the base start on its AdvMapHeroShared, then 008df730 — 00ce1160
    /// with the HeroCharacterAdventure character's model (ColourModels +0x5c by the owner's colour, else Model +0x44) and
    /// AdvMapAnimSet (+0x54), whose vf 0x110 = 008da670 starts the visual, and one more 004b6400. 008da670 starts only while
    /// the WORLD's vf 0x138 (00c61b10: world +0x84, the visuals-off flag; setter vf 0x13c = 0098c600 with the nesting count
    /// 00ffad40, set only inside save/restore brackets such as 00b0f580 / 00bc5480; 0 from the world constructor 009978d0)
    /// is clear — the object reached through interface 3 vf 8 (008e5060 → 008e44e0) is the map object's +0xac, the world
    /// 008dd550 stores, not the hero (worldid7) — and the object at −0x1c (map object +0x174, the ship the hero is aboard,
    /// set by 008e0d40 when the ship's 008def60 boards him; 0 in the constructor) is none here.
    /// </summary>
    void HeroObjectVisuals(SharedDef heroShared)
    {
        BaseVisual(heroShared);
        HeroCharacterVisual(heroShared);
        HeroCharacterVisual(heroShared);
    }

    /// <summary>One 004b6400 start of the hero's character visual (008df730 / 008da670).</summary>
    void HeroCharacterVisual(SharedDef heroShared)
    {
        var chRef = heroShared.Raw?.Element("HeroCharacterAdventure");
        var href = (string?)chRef?.Attribute("href");
        if (string.IsNullOrEmpty(href)) return;
        XElement? ch; string file;
        if (href.StartsWith("#n:inline", StringComparison.Ordinal)) (ch, file) = (chRef!.Elements().FirstOrDefault(), heroShared.Path);
        else
        {
            file = XdbRef.Parse(href, heroShared.Path).Path;
            ch = file.Length > 0 && Db.Catalog.Xdb.FileSystem.Exists(file) ? Db.Catalog.Xdb.Load(file).Root : null;
        }
        if (ch == null) return;
        StartVisual(ch.Element("Model"), ch.Element("AdvMapAnimSet"), file);
    }

    /// <summary>
    /// 008e3500: a hero on water gets a ship of his race's model (hero vf 0x254 → 0045a0e0 → 008dd470: Ship_Galley /
    /// Ship_Galeon / Ship_Junk, the AdvMapBuildingShared paths of 00dc6120..00dc6160) — the ship constructor 008e3320
    /// (the flagged 00452ba0: base start and the flagged starts), its init (IInit vf 0 = 008da1d0: the owner set-up
    /// 00451c90, then world vf 0x50), then the boarding 008def60 → hero object vf 0x28 = 008e0d40 (004b60a0: no draw;
    /// the ship goes to object +0x174). Null when no ship is made (no shared).
    /// </summary>
    SharedDef? ShipUnderHeroVisuals(string? town)
    {
        var sh = Db.Catalog.Get(BoatState.ModelShared[ShipModelFor(town)]);
        if (sh.Raw == null) return null;
        BaseVisual(sh);
        FlaggedVisuals(sh);
        OwnedVisuals(sh);
        return sh;
    }

    /// <summary>The shared hero of the CHero a map hero object makes at a new game (0041ce20): the map's for a player in
    /// the game, the campaign extra's for a filled placeholder (0041cc60), null when none is made.</summary>
    HeroDef? MapHeroDef(MapObject o) =>
        o.Kind != ObjectKind.Hero || PlayerByIndex(o.Owner) == null || o.Hero is not { Shared: { } d } hi || hi.Class == "" ? null
        : hi.Class == "HERO_CLASS_NONE" ? PlaceholderExtra(o)?.Def : d;

    /// <summary>
    /// 0041ad00 (after the regions and CTileGameInfoMap, before the reserve heroes): per map-hero object of the world's
    /// list (world vf 0x88, creation order) whose tile game info +8 is 2 (water; taken as our water tiles), 008e3500.
    /// </summary>
    void PassHeroShipVisuals()
    {
        foreach (var o in Map.Objects)
            if (MapHeroDef(o) is { } d && IsWaterTile(o.Pos))
                ShipUnderHeroVisuals(d.Town);
    }

    /// <summary>
    /// A start hero's map object (0041bf80 → 008e3900, after his generated army): 008e36c0 → 008e2640 (the hero object's
    /// starts, <see cref="HeroObjectVisuals"/>, on the hero's AdvMapHeroShared, hero vf 0x250), on water 008e3500 (the
    /// ship); back in 008e3900 vf 0x20, vf 0x9c (008da6e0: rotation, no draw) and vf 0x110 = 008da670 once more: the
    /// character's start, then with a ship aboard 004b60a0 (no draw) and the ship's vf 0x110 (00451f30).
    /// </summary>
    void StartHeroVisuals(HeroDef def, HeroState h)
    {
        var sh = Db.Catalog.Get(def.SourcePath);
        HeroObjectVisuals(sh);
        var ship = IsWaterTile(h.Pos) ? ShipUnderHeroVisuals(h.Town) : null;
        HeroCharacterVisual(sh);
        if (ship != null) OwnedVisuals(ship);
    }

    /// <summary>
    /// A stand's states (008b28d0 after the base constructor): per StandShared <c>States</c> item 008b2550 builds a render
    /// object from the item's Model (+4), Effect (+0x14) and AnimSet (+0xc) (008bb580, as 00ce1160 does), attaches it to a
    /// new visual (004b7370, 004539f0) and starts it (004b6400, "idle00"); then 008b23e0 the same with no model or AnimSet
    /// (008bb580(…, 0, 0, 0, 0, 1)): no draw.
    /// </summary>
    void StandStateVisuals(SharedDef sh)
    {
        foreach (var item in sh.Raw?.Element("States")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            StartVisual(item.Element("Model"), item.Element("AnimSet"), sh.Path);
    }

    /// <summary>An artifact's map shared (Artifacts.xdb obj ArtifactShared; the generator's 009cf8a0 for a random pick).</summary>
    SharedDef? ArtifactShared(string artifactId)
    {
        const string table = "GameMechanics/RefTables/Artifacts.xdb";
        var xdb = Db.Catalog.Xdb;
        if (!xdb.FileSystem.Exists(table)) return null;
        var item = xdb.Load(table).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => ((string?)i.Element("ID"))?.Trim() == artifactId);
        var path = XdbRef.Parse((string?)item?.Element("obj")?.Element("ArtifactShared")?.Attribute("href"), table).Path;
        return path.Length > 0 && Db.Catalog.Get(path) is { Raw: not null } sh ? sh : null;
    }

    /// <summary>
    /// Why the object's visual starts are not all replayed (null = traced): from the first such object of the passes on,
    /// the tracker stream is not the exe's, and a count that hangs on a draw (an abandoned mine's variant, a generated
    /// army) is not taken from it. Depends only on the map and the data, so it is known before the pass.
    /// </summary>
    string? VisualGap(MapObject o) => o.Kind switch
    {
        ObjectKind.Monster when o.Creature == null && !RandomMonsterVisualsTraced => "a random monster: a group without entries",
        // A placeholder no campaign extra fills makes nothing (0041cc60 returns 0 first); a filled one makes the extra's hero
        // and his map object (PassCtorVisuals, worldid10).
        ObjectKind.Hero when PlayerByIndex(o.Owner) != null && (o.Hero == null || o.Hero.Class == "") => "a map hero without a shared hero",
        _ => null,
    };

    /// <summary>Every MONSTER_* group has entries (each drawn entry brings its own file, so a creature of two group files
    /// is traced too).</summary>
    bool RandomMonsterVisualsTraced => _randomMonsterVisuals ??= Db.MonsterGroups.Count > 0 && Db.MonsterGroups.Values.All(g => g.Count > 0);
    bool? _randomMonsterVisuals;

    /// <summary>
    /// Why the new game's tracker stream is not the exe's up to the end of the start heroes (0041bf80, the last setup
    /// step before the moons, objectives and the Grail), null when every draw on the way is replayed: the passes' visual
    /// starts and gameplay draws, the map heroes' ships (0041ad00), the reserve and start heroes' armies and the start
    /// heroes' map objects. The game-start scripts' random() is not on the tracker (0098d090 → the script system's own
    /// generator, <see cref="State.AdvState.ScriptRandom"/>).
    /// </summary>
    public string? StartTrackerGap => FirstVisualGap == int.MaxValue ? null
        : $"object #{FirstVisualGap}: {VisualGap(Map.Objects.First(o => o.Index == FirstVisualGap))}";

    /// <summary>The first object (pass 3, list order) whose visual starts are not replayed; int.MaxValue when none.</summary>
    int FirstVisualGap => _firstVisualGap ??= Map.Objects.Where(o => o.Kind != ObjectKind.Static && VisualGap(o) != null).Select(o => o.Index).DefaultIfEmpty(int.MaxValue).First();
    int? _firstVisualGap;

    /// <summary>Whether the tracker stream is the exe's as far as traced when this pass-3 object is made (every object
    /// before it in the list replays its visual starts).</summary>
    bool TrackerTracedAt(MapObject o)
    {
        int gap = FirstVisualGap;
        if (gap == int.MaxValue) return true;
        foreach (var x in Map.Objects)
        {
            if (x.Index == gap) return false;
            if (ReferenceEquals(x, o)) return true;
        }
        return false;
    }

    /// <summary>The constructor's visual starts of a pass-3 object without a gameplay draw of its own inside them.</summary>
    void PassCtorVisuals(MapObject o)
    {
        switch (o.Kind)
        {
            case ObjectKind.Mine: case ObjectKind.Garrison: case ObjectKind.DwarvenWarren: case ObjectKind.AbandonedMine:
                BaseVisual(o.Shared);
                FlaggedVisuals(o.Shared);
                OwnedVisuals(o.Shared);   // the init's 00b081d0 → 00451c90, before the guards / the variant draw
                break;
            case ObjectKind.Building when o.Shared.Type == "BUILDING_SHIP_GALEON":
                if (new WorldFacts(this).OnWater(o) == false) break;   // "Remove ship on land": no object
                BaseVisual(o.Shared);
                FlaggedVisuals(o.Shared);
                // init 008da1d0 (IInit vf 0 of 008e3130): the owner set-up 00451c90 (vf 0x110 = 00451f30), then world vf 0x50
                // (00995400: the ship list, no draw).
                OwnedVisuals(o.Shared);
                break;
            case ObjectKind.Building when o.Shared.Type is "BUILDING_LIGHTHOUSE" or "BUILDING_DEN_OF_THIEVES":
                BaseVisual(o.Shared);
                FlaggedVisuals(o.Shared);
                // init 00bca440 (IInit vf 0 of 00bca960): the owner set-up 00451c90 (vf 0x110 = 00451f30), then for an owned
                // lighthouse / den the owner's counter (player vf 0x12c = 004fb720 / vf 0x134 = 004fb760, no draw).
                OwnedVisuals(o.Shared);
                break;
            case ObjectKind.Stand:
                BaseVisual(o.Shared);
                StandStateVisuals(o.Shared);
                break;
            case ObjectKind.Hero:
                if (PlayerByIndex(o.Owner) != null && o.Hero is { } hi && hi.Class is not ("" or "HERO_CLASS_NONE")) HeroObjectVisuals(o.Shared);
                // 0041cf10 at a new game: 008e2640 on hero vf 0x250 — the filled placeholder's CHero is the extra's hero.
                else if (PlayerByIndex(o.Owner) != null && o.Hero is { Class: "HERO_CLASS_NONE" } && PlaceholderExtra(o) is { } px)
                    HeroObjectVisuals(Db.Catalog.Get(px.Def.SourcePath));
                break;
            case ObjectKind.Building: case ObjectKind.Shrine: case ObjectKind.Prison: case ObjectKind.Shipyard: case ObjectKind.Tent:
            case ObjectKind.Sign: case ObjectKind.HillFort: case ObjectKind.SeerHut: case ObjectKind.Cartographer: case ObjectKind.Sphinx:
                BaseVisual(o.Shared);
                break;
        }
    }
}
