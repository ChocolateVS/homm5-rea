using H5.Adventure.Map;
using H5.Assets.Terrain;

namespace H5.Rmg;

/// <summary>Output of a generator run plus conversion into the adventure engine's <see cref="AdvMap"/>.</summary>
public sealed class RmgResult
{
    public RmgGenerator Generator { get; }
    public List<RmgObject> Objects { get; } = new();
    /// <summary>Per floor: the AdvMapTile each tile shows (topmost layer covering half of it), row-major (y·W + x).</summary>
    public List<string[]> TileLayers { get; } = new();
    /// <summary>Connection end points: (floor, zone, other zone, x, y).</summary>
    public List<(int Floor, int Zone, int Other, int X, int Y)> Passages { get; } = new();
    public Dictionary<int, RmgObject> StartTowns { get; } = new();
    /// <summary>The visit tile (first rotated active tile) of each placed object that has one.</summary>
    public Dictionary<RmgObject, (int X, int Y)> Access { get; } = new(ReferenceEqualityComparer.Instance);
    public List<string> Warnings { get; } = new();
    /// <summary>Objects whose visit tile cannot be reached from the zone hub (should be 0).</summary>
    public int Unreachable;

    public RmgResult(RmgGenerator g) => Generator = g;

    public IEnumerable<RmgObject> OfKind(string sharedTag) => Objects.Where(o => o.Def.Tag == sharedTag);

    public string Describe()
    {
        var g = Generator;
        return $"This is a random map based on template {g.Template.Name} created with options: {RmgSizes.Names[g.SizeIndex]} size, " +
               $"{(g.HasUnderground ? "with" : "without")} underground, {(g.HasWater ? "with" : "without")} water. " +
               $"The map is for {g.Players} players, start seed is {g.Seed}";
    }

    static readonly string[] PlayerColours = { "PCOLOR_RED", "PCOLOR_BLUE", "PCOLOR_GREEN", "PCOLOR_YELLOW", "PCOLOR_ORANGE", "PCOLOR_TEAL", "PCOLOR_PURPLE", "PCOLOR_TAN" };

    /// <summary>
    /// Builds the engine's map model (objects with shared descriptors, players, floors with terrain and blocking), as the
    /// exe plays a generated map: from its saved descriptor, the objects named "item_%d" (0x009145b0) and the map at
    /// <paramref name="xdbPath"/> (default the generator's own RMGTemp/CurrentMap/map.xdb, 0x0090cb00; a saved map's
    /// Maps/RMG/&lt;GUID&gt;/map.xdb when started from the custom-game list), which the random towns' and dwellings'
    /// DBID hashes (00bf6d60) read.
    /// </summary>
    public AdvMap ToAdvMap(SharedCatalog catalog, string xdbPath = MapFiles.GeneratedMapXdb)
    {
        var g = Generator;
        var m = new AdvMap
        {
            Id = $"RMG_{g.Template.Name}_{g.Seed}",
            Source = $"rmg:{g.Template.Name}:{g.SizeIndex}:{g.Seed}",
            Name = $"{g.Template.Name} {g.Seed}",
            Description = Describe(),
            Version = 3,
            TilesX = g.W, TilesY = g.H,
            HasSurface = true, HasUnderground = g.HasUnderground,
            CustomGameMap = true,
            RandomMoons = true,
            XdbPath = xdbPath,
        };
        for (int p = 0; p < 8; p++)
        {
            var player = new MapPlayer
            {
                Index = p, Active = p < g.Players, Team = p, CanBeHuman = true, CanBeComputer = true,
                Colour = PlayerColours[p], Behaviour = "PB_RANDOM", HeroInTown = p < g.Players, DefaultBonus = "PLAYER_BONUS_RANDOM",
            };
            if (StartTowns.TryGetValue(p, out var town))
            {
                player.Race = town.Def.TownType ?? "";
                player.MainTownUid = UidOf(Objects.IndexOf(town), town);
            }
            m.Players.Add(player);
        }
        m.Objectives.Add(new MapObjective { Primary = true, Player = -1, Name = "RMG", Kind = "OBJECTIVE_KIND_DEFEAT_ALL" });

        int index = 0;
        foreach (var o in Objects)
        {
            var kind = KindOf(o.Def.Tag);
            var mo = new MapObject
            {
                Index = index, Uid = UidOf(index++, o), Kind = kind, Tag = o.Def.Tag.Replace("Shared", ""),
                Pos = new Tile(o.X, o.Y, o.Floor), RawX = o.X, RawY = o.Y, Rot = o.Rot, SharedPath = o.Shared, Shared = o.Def, Owner = o.Owner,
            };
            mo.ShipTile = o.ShipTile;
            mo.PointLights.AddRange(o.PointLights.Select(l => new MapPointLight(l.X, l.Y, l.Z, l.Radius, l.Color)));
            if (o.GroupId is int gid) mo.Props["GroupID"] = gid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            switch (kind)
            {
                case ObjectKind.Monster:
                    mo.Creature = o.Creature ?? o.Def.Creature;
                    mo.Amount = o.Amount;
                    mo.CustomAmount = true;
                    mo.AdditionalStacks.AddRange(o.AdditionalStacks.Select(a => new H5.Core.Data.ArmySlot(a.Creature, a.Count)));
                    // 0x00914cc0 (two-stack template guards) writes Mood 2 (HOSTILE), 0x00914b40 Mood 3 (WILD); neither
                    // writes Courage, so it keeps the SAdvMapMonster constructor's 2 (0x00a1b0e0: +0xd8 = 2,
                    // MONSTER_COURAGE_CAN_FLEE_JOIN in enum 0x00ad3d40), as on every stock RMG map.
                    mo.Mood = o.TwoStack ? "MONSTER_MOOD_HOSTILE" : "MONSTER_MOOD_WILD";
                    mo.Courage = "MONSTER_COURAGE_CAN_FLEE_JOIN";
                    break;
                case ObjectKind.Prison:
                    // 0x00920370 writes RandomHero = true on every prison it creates (vf 0x2c with "RandomHero", type 4, value 1 at 0x00920521).
                    mo.RandomHero = true;
                    break;
                case ObjectKind.Artifact: mo.ArtifactId = o.Def.ArtifactId; break;
                case ObjectKind.Dwelling when o.LinkToTown is { } zoneTown:
                    // 0x0091e910: with random towns, in a zone whose town is placed (zone +0xf8) every dwelling gets
                    // RndSource RND_TOWN and LinkToTown = that town (+0xfc), which a random dwelling's race follows (0041b9f0).
                    mo.RndSource = 2;
                    mo.LinkToTownUid = UidOf(Objects.IndexOf(zoneTown), zoneTown);
                    break;
                case ObjectKind.Town:
                    mo.TownType = o.Def.TownType;
                    mo.Specialization = o.Specialization;
                    mo.Guards.AddRange(o.Garrison.Select(a => new H5.Core.Data.ArmySlot(a.Creature, a.Count)));
                    break;
            }
            m.Objects.Add(mo);
        }

        for (int f = 0; f < TileLayers.Count; f++)
            m.Floors[f] = BuildFloor(f, TileLayers[f], catalog, m);
        // Static passability, as the loader computes it for authored maps (terrain kinds, then object blocking).
        MapLoader.ApplyStaticBlocking(m);
        return m;
    }

    /// <summary>The object's id in the saved map.xdb: "item_" + sprintf("%d", ItemId) (0x009145b0).</summary>
    static string UidOf(int index, RmgObject o) => "item_" + o.ItemId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    static ObjectKind KindOf(string sharedTag) => sharedTag switch
    {
        "AdvMapStaticShared" => ObjectKind.Static,
        "AdvMapTreasureShared" => ObjectKind.Treasure,
        "AdvMapMonsterShared" => ObjectKind.Monster,
        "AdvMapBuildingShared" => ObjectKind.Building,
        "AdvMapArtifactShared" => ObjectKind.Artifact,
        "AdvMapMineShared" => ObjectKind.Mine,
        "AdvMapAbanMineShared" => ObjectKind.AbandonedMine,
        "AdvMapDwellingShared" => ObjectKind.Dwelling,
        "AdvMapShrineShared" => ObjectKind.Shrine,
        "AdvMapTownShared" => ObjectKind.Town,
        "AdvMapPrisonShared" => ObjectKind.Prison,
        "AdvMapCartographerShared" => ObjectKind.Cartographer,
        "AdvMapShipyardShared" => ObjectKind.Shipyard,
        _ => ObjectKind.Unknown,
    };

    MapFloor BuildFloor(int index, string[] tiles, SharedCatalog catalog, AdvMap m)
    {
        int w = Generator.W, h = Generator.H;
        var f = new MapFloor
        {
            Index = index, Width = w, Height = h,
            Terrain = new TerrainClass[w * h], TileType = new string[w * h], Blocked = new bool[w * h],
        };
        for (int i = 0; i < w * h; i++)
        {
            f.TileType[i] = catalog.TileType(tiles[i]);
            f.Terrain[i] = SharedCatalog.Classify(f.TileType[i]);
        }
        f.Data = BuildTerrain(w, h, Generator.Floors[index]);
        f.LayerTypes = f.Data.Layers.Select(l => TerrainPassability.TypeId(catalog.TileType(l.TilePath))).ToArray();
        return f;
    }

    /// <summary>
    /// The floor's terrain as the exe saves it (0x0090a980 → 0x00a57ea0 writes the floor's terrain object): the texture
    /// layers painted by 0x00913510 in their priority order (chunk 4), heights (chunk 5), levels (chunk 7), the depth
    /// grid (chunk 10) and chunk 15 from the generator's vertex grids ([y][x], the file's row-major order).
    /// </summary>
    static TerrainData BuildTerrain(int w, int h, RmgFloor fl)
    {
        var t = new TerrainData
        {
            TilesX = w, TilesY = h,
            Heights = new Grid<float>(w + 1, h + 1, (float[])fl.Heights.Clone()),
            VertexFlags = new Grid<byte>(w + 1, h + 1, (byte[])fl.Level.Clone()),
            VertexMap15 = new Grid<byte>(w + 1, h + 1, (byte[])fl.Chunk15.Clone()),
            HalfTileMap = new Grid<byte>(2 * w + 1, 2 * h + 1, (byte[])fl.Depth.Clone()),
        };
        foreach (var l in fl.Layers)
            t.Layers.Add(new TerrainLayer { TilePath = l.Tile, Weights = new Grid<byte>(w + 1, h + 1, (byte[])l.Weights.Clone()) });
        return t;
    }
}
