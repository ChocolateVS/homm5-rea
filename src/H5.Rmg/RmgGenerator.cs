using H5.Core.Numerics;

namespace H5.Rmg;

/// <summary>Generation options as chosen on the original RMG screen (sRMGProps.InitialParams).</summary>
public sealed class RmgOptions
{
    public string Template = "";
    /// <summary>Size index 0..6 (tiny .. impossible); ignored when <see cref="RandomSize"/>.</summary>
    public int Size = 1;
    public bool RandomSize;
    public int Players = 2;
    public bool RandomPlayers;
    public bool Underground;
    public bool RandomUnderground;
    /// <summary>0 = none, 2 = water (the exe stores 0/2).</summary>
    public int WaterAmount;
    public bool RandomWater;
    /// <summary>0 weak, 1 medium, 2 strong, 3 very strong, 4 impossible.</summary>
    public int MonsterLevel = 2;
    public bool RandomMonsterLevel;
    /// <summary>0 = time-based seed, like the original.</summary>
    public int Seed;
    /// <summary>Races chosen per player on the setup screen (preset index, 1 = random). Missing entries are random.</summary>
    public List<int> PlayerRaces = new();
    /// <summary>
    /// The screen's EP_GRAAL_ON_MAP check box (InitialParams.Grail, generator +0xb5, saved as
    /// "sRMGProps.InitialParams.Grail"): a Tear of Asha in one random zone and "obelisks" in every zone.
    /// </summary>
    public bool Grail;
    /// <summary>The screen's Resources combo (InitialParams.ResourceMultiplier, RESOURCE_MISERABLE..MUCH = 0..4):
    /// treasure density x 0.2/0.5/1/2/4. 2 is what the screen sends for an unset combo (0x00799230).</summary>
    public int ResourceLevel = 2;
    /// <summary>The screen's Experience combo (InitialParams.ExpMultiplier, EXP_MISERABLE..MUCH = 0..4): chest and
    /// upgrade-building densities x 0.2/0.5/1/2/4.</summary>
    public int ExpLevel = 2;
    /// <summary>
    /// The screen's EP_TRUE_RANDOM_TOWNS check box (InitialParams +0x95, generator +0xa5, saved as
    /// "sRMGProps.InitialParams.RandomTowns"): towns are /MapObjects/RandomTown (0x00923e50, 0x00ff9b24) and dwellings
    /// /MapObjects/Random/RandomDwelling1..7 (0x0091e910, table 0x00ff9b48); the screen then sends no PlayersInfo.
    /// </summary>
    public bool RandomTowns;
}

/// <summary>The zone classes of 0x0090bd80 (vtables 0x00e58134, 0x00e827b4, 0x00e583cc, 0x00e58374, 0x00e8280c).</summary>
public enum RmgZoneClass { Game, SubInferno, Subterra, Dwarven, WaterBordered }

/// <summary>A zone during generation (NRMG::CGameZone; offsets are the exe's).</summary>
public sealed class RmgZone
{
    /// <summary>The class 0x0090bd80 created: surface zones CGameZone, or CGameWaterBorderedZone (0x00bae920, 0x168
    /// bytes) when the water option (generator +0xa6) is set; underground zones CGameDwarvenZone when builder +0x8c
    /// is set, else CGameSubInfernoZone (Next(2) == 0) or CGameSubterraZone.</summary>
    public RmgZoneClass Class;
    /// <summary>CGameWaterBorderedZone +0x164: the template zone's Shipyard (+0x1c), copied by 0x0090bd80 (the
    /// constructor sets 1); vf 0x2c (0x00bae0d0) places a shipyard when set.</summary>
    public bool Shipyard;
    /// <summary>CGameWaterBorderedZone +0x160: the water border width vf 0x24 (0x00bae0f0) was called with.</summary>
    public int WaterWidth;
    /// <summary>CGameWaterBorderedZone +0x148: the zone tiles vf 0x24 turned into water (border distance below 0).</summary>
    public List<(float X, float Y)> WaterTiles = new();
    /// <summary>
    /// The water list of vf 0x24 (0x00bae0f0): every tile whose border distance was below the width (zone map −1,
    /// painted and given depth by 0x00916790). Those with the new border distance 0 stay in the tile list +0xcc
    /// (0x00918bf0 then gives them zone id −2).
    /// </summary>
    public List<(int X, int Y)> Sea = new();
    /// <summary>CGameWaterBorderedZone +0x154: the water treasures 0x00bad280 placed.</summary>
    public List<(float X, float Y)> WaterObjects = new();
    /// <summary>
    /// +0x20, the race preset the zone's objects, statics and terrain come from (vf 0x1c): CGameZone 0x00918a50 the zone
    /// race (3 = Haven for a Dungeon zone on the surface), CGameSubInfernoZone 0x00baa380 preset 0, CGameDwarvenZone
    /// 0x00926d40 preset 2, CGameSubterraZone 0x00928b90 preset 6. +0x1c (the zone race's preset) gives the town.
    /// </summary>
    public int Preset;
    /// <summary>+0x148: the dwarven zone's placed statics (0x00926e80; the constructor 0x00928a30 clears it).</summary>
    public List<(float X, float Y)> DwarvenPoints = new();
    public required RmgZoneDef Def;
    public int Id => Def.Index;          // +0xec: value written into the zone map
    public int Floor;                    // +0xf4
    public int Race;                     // race preset index
    public int Player;                   // +0xf0: 0 = none, else 1-based player number
    public int ZoneSeed;                 // +0x13c: draw kept by the zone constructor
    public int Radius;                   // +0x140
    public float CenterX, CenterY;       // +0xe4, +0xe8
    public List<(int X, int Y)> Tiles = new(); // +0xcc
    public bool HasTown => Def.Town || Player != 0;
    public (int X, int Y)? TownPos;      // +0x0c/+0x10 once placed (town anchor, or tile centroid)
    public bool AnchorOnly;              // TownPos is the centroid of a zone without a town
    /// <summary>+0x0c/+0x10 as floats: each town try's anchor (kept after a failed placement), or the tile centroid (0x00919810).</summary>
    public (float X, float Y) Point;
    public bool TownPlaced;              // +0xf8: set by 0x00923e50 once the town is committed
    // Point lists of the road stages (0x0091bdb0, 0x0091bf90), positions as floats like the exe's.
    public List<(float X, float Y)> RoadNodes = new();        // +0x68: visit tiles of committed objects, connection points
    public List<(float X, float Y)> Network = new();          // +0x74: main-road tiles (flag 8)
    public List<(float X, float Y)> MineNetwork = new();      // +0x80: mine-road tiles (flag 0x10)
    public List<(float X, float Y)> ObjectPaths = new();      // +0x8c: object-path tiles (flag 0x20)
    public List<(float X, float Y)> ConnectionPoints = new(); // +0xc0
    public List<(float X, float Y)> GuardPoints = new();      // +0x98: connection guard points (0x00925a00)
    public List<(float X, float Y)> MinePoints = new();       // +0x11c: visit tiles of the zone's mines
    public List<(float X, float Y)> BlockedList = new();      // +0x5c: blocked tiles of stamped objects (0x0091a420)
    public List<(float X, float Y)> BigStaticPoints = new();  // +0xb4: lake centres and big statics (0x00924940, 0x009253b0)
    public List<int> ConnectedZones = new();                  // +0xd8: neighbours already joined (0x00925a00, 0x0091a950)
    public override string ToString() => $"zone {Id} floor {Floor} race {Race} player {Player} R={Radius} c=({CenterX},{CenterY})";
}

/// <summary>Per-floor generation grids (the 0x120-byte floor records of the map builder).</summary>
public sealed class RmgFloor
{
    public readonly int Index, W, H;
    /// <summary>+0xc4: zone id per tile, -1 = unassigned.</summary>
    public readonly int[] Zone;
    /// <summary>+0xe4: distance to the zone border (0 on border tiles, -1 outside zones).</summary>
    public readonly int[] BorderDist;
    /// <summary>+0xf4: the distance field of 0x009191a0 (last written by any zone of the floor).</summary>
    public readonly int[] Dist;
    /// <summary>+0xd4: the tile flags (<see cref="TileFlags"/>).</summary>
    public readonly int[] Flags;
    /// <summary>
    /// +0x24: the per-vertex height level grid ((W+1) x (H+1), indexed [y][x]; terrain chunk 7). 0x00912940 (from
    /// 0x00912ce0: floor 0 with flag 1, floor 1 with flag 0) fills the surface with 0x10, the underground with 0x20, then
    /// on the underground the vertices with row or column below 3 get 16 + (3 − min)·16/3 and the others below
    /// size − size % 3 (both coordinates) 0x10. The rock fill 0x009159a0 raises it to 0x20 and smooths it (0x009131d0);
    /// 0x00915d90 (level &gt; 0x10) and the dwarven statics (level != 0x10) read it.
    /// </summary>
    public readonly byte[] Level;
    /// <summary>
    /// +0x14: vertex heights, same layout (terrain chunk 5, world units). 0x00912940: surface 3·2 = 6, underground
    /// 18·2 = 36 with ((3 − min)/3 + 1)·2·9 on the edge band and 2·9 = 18 inside; the rock fill writes 36 and its
    /// smoothing moves a vertex by (new − old level) x 1.125; the surface gets 0x00918180 (<see cref="RmgGenerator"/>).
    /// </summary>
    public readonly float[] Heights;
    /// <summary>+0x68: per-vertex byte grid (terrain chunk 15), 1 from 0x00912940; 0x009198f0 clears it (0x00915d20).</summary>
    public readonly byte[] Chunk15;
    /// <summary>
    /// +0x44: the depth grid of the floor's terrain, (2W + 1) x (2H + 1) bytes, [row][column] at twice the tile
    /// resolution (terrain chunk 10); 0x00912940 clears it, the water border (0x00916790) and the lakes (0x00916f80)
    /// write it.
    /// </summary>
    public readonly byte[] Depth;
    public int Lv(int y, int x) => y * (W + 1) + x;
    /// <summary>Terrain +8: the texture layers painted by 0x00913510 (<see cref="RmgGenerator.Paint"/>), priority order.</summary>
    public readonly List<RmgTerrainLayer> Layers = new();
    public readonly NivalHashMap<RmgZone> Zones = new();

    public RmgFloor(int index, int w, int h)
    {
        Index = index; W = w; H = h;
        Zone = Enumerable.Repeat(-1, w * h).ToArray();
        BorderDist = Enumerable.Repeat(-1, w * h).ToArray();
        Flags = new int[w * h];
        Dist = Enumerable.Repeat(-1, w * h).ToArray();
        Level = new byte[(w + 1) * (h + 1)];
        Heights = new float[(w + 1) * (h + 1)];
        Chunk15 = Enumerable.Repeat((byte)1, (w + 1) * (h + 1)).ToArray();
        Depth = new byte[(2 * w + 1) * (2 * h + 1)];
        InitTerrain(index != 0);
    }

    /// <summary>exe 0x00912940 (this = floor terrain, size, size, flag): flag 1 for the surface, 0 for the underground.</summary>
    void InitTerrain(bool underground)
    {
        float fill = 2f * (underground ? 18f : 3f);                              // 0x00f46678 x (0x00e44678 | 0x00e13280)
        Array.Fill(Heights, fill);
        Array.Fill(Level, (byte)(underground ? 0x20 : 0x10));
        if (!underground) return;
        for (int r = 0; r < W; r++)          // the vertex loops stop one short of the grid (param_2 / param_3)
            for (int c = 0; c < H; c++)
            {
                if (r < 3 || c < 3)
                {
                    int m = Math.Min(r, c);
                    Level[Lv(r, c)] = (byte)((3 - m) * 0x10 / 3 + 0x10);
                    Heights[Lv(r, c)] = X87.Mul(X87.Add(X87.Mul(3 - m, 0.33333334f), 1f) * 2f, 9f);   // FILD, FMUL 0x00e19950, FADD 0x00e0a7e4, FMUL 0x00f46678, FMUL 0x00e4d7a4 (0x00912be3), chopped
                }
                else if (r < W - W % 3 && c < H - H % 3)
                {
                    Level[Lv(r, c)] = 0x10;
                    Heights[Lv(r, c)] = 2f * 9f;
                }
            }
    }

    public bool In(int x, int y) => x >= 0 && y >= 0 && x < W && y < H;
    public int At(int x, int y) => x * H + y;  // the exe stores [x][y]
}

public sealed partial class RmgGenerator
{
    readonly RmgDatabase _db;
    readonly RmgTemplate _t;
    readonly RmgOptions _o;
    public RmgRandom Rng { get; }
    public int W { get; private set; }
    public int H { get; private set; }
    public int SizeIndex { get; private set; }
    public int Players { get; private set; }
    public bool HasUnderground { get; private set; }
    public bool HasWater { get; private set; }
    public int MonsterLevel { get; private set; }
    public int Seed { get; private set; }
    /// <summary>The map builder's random angle (+0x5c, 0x00911500); FireDot statics take it (0x009140f0).</summary>
    public float BuilderAngle { get; private set; }
    public uint BuilderDraw { get; private set; }
    public List<RmgFloor> Floors { get; } = new();
    public List<RmgZone> Zones { get; } = new();
    /// <summary>Player race per player (race preset index, 1 = random until a start zone picks it).</summary>
    public List<int> PlayerRaces { get; } = new();
    public List<string> Log { get; } = new();
    /// <summary>Draw counter at the end of each stage, as the original logs it.</summary>
    public List<(string Stage, int Counter)> Counters { get; } = new();
    /// <summary>Optional trace of the draws behind each placement (h5tool rmg-ref --trace).</summary>
    public Action<string>? Trace { get; set; }

    public RmgGenerator(RmgDatabase db, RmgOptions options)
    {
        _db = db;
        _o = options;
        if (db.Find(options.Template) is not { } t)
            throw new ArgumentException($"Unknown RMG template '{options.Template}'");
        _t = t;
        Seed = options.Seed != 0 ? options.Seed : (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Rng = new RmgRandom(Seed);
    }

    public RmgTemplate Template => _t;
    public RmgOptions Options => _o;
    public RmgDatabase Database => _db;
    /// <summary>"GroundAmbientLights.[0]" of the saved map (Params GroundTerrainLights[Next(n)], 0x0090cb00).</summary>
    public string? AmbientLight { get; private set; }
    /// <summary>"UndergroundAmbientLights.[0]": 0x0090cb00 (0x0090d4e0..0x0090d68a) sets it with underground (+0x1d) to Params
    /// UndergroundTerrainLight (+0xa0, through FUN_004a6330 +0xc, the resource's path), no draw.</summary>
    public string? UndergroundAmbientLight { get; private set; }
    /// <summary>"Birds" = /MapObjects/_(AdvMapBirds)/Pigeons_Adv.xdb when the CreateMap draw Next(10) &gt; 6.</summary>
    public bool Birds { get; private set; }

    void Mark(string stage) => Counters.Add((stage, Rng.Counter));

    /// <summary>
    /// The progress callback the generator gets from its screen (0x0090c6c0: the RMG screen's +0x18c, vf 0 = 0x00797850),
    /// called with the percent the exe reports after each stage: 9 when the editor database is made (0x00904dd0), then
    /// 10 map created, 11 template loaded, 12 start points set, 40 zones filled, 51 border-distance table, 54 terrain,
    /// 55 towns, 56 distance-to-towns table, 57 connections, 70 main objects, 75 roads, 78 statics, 80 additional
    /// objects, 82 treasure blocks, 86 map finished, 93 map saved, 99 temporary database destroyed (0x0090e7e0, vf 0 of
    /// +0xcc after each "at %g ..." log line).
    /// </summary>
    public Action<int>? Progress;

    void Report(int percent) => Progress?.Invoke(percent);

    /// <summary>Runs the whole pipeline (exe 0x0090e7e0, "CreateMap") and returns the generated map.</summary>
    public RmgResult Generate()
    {
        Report(9);
        ResolveOptions();
        Mark("CreateMap");
        CreateMapDraws();
        Report(10);
        Mark("LoadTemplate");
        BuildZones();
        Report(11);
        Mark("GenerateGameZones");
        PlaceZoneCenters();
        Report(12);
        Mark("FillZones");
        FillZones();
        Report(40);
        Mark("CalcBorderTiles");
        ComputeBorderDistances();
        Report(51);
        Mark("FillTerrain");
        // 0x00915dc0 (builder +0x8c set): with an underground floor 0x009133e0 draws Next(8) for the floor's +0x78 cell grid
        // (byte 1 = 1, byte 2 = Next(8) + 8). TODO(exe): that grid is not modelled (terrain).
        if ((BuilderDraw & 1) != 0 && Floors.Count > 1) Rng.Next(8);
        var result = new RmgResult(this);
        PaintTerrain();
        Report(54);
        Mark("PlaceTowns");
        PlaceTowns(result);
        Report(55);
        // 0x0090e7e0: with the water option (+0xa6) 0x00904770 gives every surface zone its water border (vf 0x24).
        if (HasWater) WaterBorders(result);
        Mark("FillDistToTownsTable");
        FillDistToTowns();
        Report(56);
        Mark("ZoneConnections");
        CreateConnections(result);
        Report(57);
        Mark("MainObjects");
        PlaceMainObjects(result);
        Report(70);
        Mark("Roads");
        CreateRoads(result);
        Report(75);
        PlaceStatics(result);
        Report(78);
        Mark("AdditionalObjects");
        PlaceUndergroundTreasures(result);
        Report(80);
        PlaceTreasureBlocks(result);
        Report(82);
        FinishMap(result);
        result.TileLayers.AddRange(Floors.Select(TileTypes));
        Finish(result);
        Report(86);
        Mark("Finished");
        return result;
    }

    // ---- stage 1: options (exe 0x0090e7e0 prologue) -------------------------------------------

    void ResolveOptions()
    {
        bool randomUg = _o.RandomUnderground;
        bool ug = _o.Underground;
        // Exactly one draw for underground, one for size and one for players, whatever the options.
        if (_t.MaxMapSize == 1) { ug = false; randomUg = false; Rng.Advance(); }
        else if (_t.MinMapSize > RmgSizes.Units(6)) { ug = true; randomUg = false; Rng.Advance(); }
        else if (randomUg) { ug = Rng.Next(2) != 0; randomUg = false; }
        else Rng.Advance();

        int size = _o.Size;
        if (_o.RandomSize)
        {
            int units = Rng.Next(_t.MaxMapSize - _t.MinMapSize + 1) + _t.MinMapSize;
            if (!randomUg && ug) units /= 2;
            size = RmgSizes.IndexOf(units);
        }
        else Rng.Advance();

        int players = _o.Players;
        if (_o.RandomPlayers) players = Rng.Next(_t.MaxPlayers - _t.MinPlayers + 1) + _t.MinPlayers;
        else Rng.Advance();
        if (players > _t.MaxPlayers || players < _t.MinPlayers) players = _t.MinPlayers;

        // The template's minimum area wins over the chosen size (doubling with underground).
        if (RmgSizes.Units(size) * (ug ? 2 : 1) < _t.MinMapSize)
        {
            if (RmgSizes.IndexOf(_t.MinMapSize) > 5)
            {
                int half = RmgSizes.IndexOf(_t.MinMapSize / 2);
                size = half < 4 ? half : 4;
                ug = true;
            }
            else size = RmgSizes.IndexOf(_t.MinMapSize);
        }

        SizeIndex = Math.Clamp(size, 0, 6);
        W = H = RmgSizes.Tiles[SizeIndex];
        Players = players;
        HasUnderground = ug;
        for (int i = 0; i < players; i++) PlayerRaces.Add(i < _o.PlayerRaces.Count ? _o.PlayerRaces[i] : 1);
        Log.Add($"template {_t.Name}, size {RmgSizes.Names[SizeIndex]} ({W}x{H}), players {players}, underground {ug}, seed {Seed}");
    }

    // ---- stage 2: CreateMap draws (exe 0x0090cb00) ---------------------------------------------

    void CreateMapDraws()
    {
        MonsterLevel = _o.MonsterLevel;
        if (_o.RandomMonsterLevel) MonsterLevel = Rng.Next(3) + 1; else Rng.Advance();
        HasWater = _o.WaterAmount != 0;
        if (_o.RandomWater) HasWater = Rng.Next(2) != 0; else Rng.Advance();
        // Map builder construction (0x00911500): a random angle and one discarded draw.
        BuilderAngle = Rng.Float(0, 6.2831855f);   // builder +0x5c
        BuilderDraw = Rng.Advance();               // builder +0x88; +0x8c = odd (dwarven underground zones, 0x0090bd80)
        // Ambient light choice and the random-moons roll.
        // 0x0090cb00 sets "GroundAmbientLights.[0]" to the drawn entry (an empty list: one raw LCG step 0x00ba6680, then
        // Params GroundTerrainLight +0x98), with underground "UndergroundAmbientLights.[0]" to UndergroundTerrainLight
        // (+0xa0, no draw), and "Birds" to Pigeons_Adv (global 0x00ff7f94) when Next(10) > 6.
        if (_db.Params.GroundTerrainLights.Count == 0) { Rng.Advance(); AmbientLight = _db.Params.GroundTerrainLight; }
        else AmbientLight = _db.Params.GroundTerrainLights[Rng.Next(_db.Params.GroundTerrainLights.Count)];
        if (HasUnderground) UndergroundAmbientLight = _db.Params.UndergroundTerrainLight;
        Birds = Rng.Next(10) > 6;
        for (int f = 0; f < (HasUnderground ? 2 : 1); f++) Floors.Add(new RmgFloor(f, W, H));
    }

    // ---- stage 3: zones (exe 0x0090bd80, "LoadTemplate") ---------------------------------------

    static readonly int[] SurfaceRaces = { 3, 4, 5, 9, 8, 7, 10 };
    static readonly int[] UndergroundRaces = { 6, 8, 9, 7 };

    static int RaceIndexOf(string setting) => setting switch
    {
        "RACE_SPECIAL" => 0, "RACE_RANDOM_TYPE" => 1, "RACE_NO_TYPE" => 2, "RACE_HEAVEN" => 3, "RACE_PRESERVE" => 4,
        "RACE_ACADEMY" => 5, "RACE_DUNGEON" => 6, "RACE_NECROMANCY" => 7, "RACE_INFERNO" => 8, "RACE_DWARF" => 9,
        "RACE_STRONGHOLD" => 10, _ => 1,
    };

    void BuildZones()
    {
        // Records {size, floor, zone} in template order, sorted by size (merge sort with the
        // exe's tie order, 0x0090fd60), split between floors, then re-sorted by index (0x0090fe60).
        var recs = _t.Zones.Select(z => (Size: z.Size, Floor: 0, Zone: z)).ToList();
        recs = StridedMergeSort(recs, (l, r) => r.Size < l.Size);
        var surface = SurfaceRaces.ToList();
        var under = UndergroundRaces.ToList();
        if (!HasUnderground) surface.Add(6);
        if (HasUnderground)
        {
            int s0 = 0, s1 = 0;
            for (int i = 0; i < recs.Count; i++)
            {
                int floor;
                if (Math.Abs(s0 - s1) < 2) floor = Rng.Next(2);
                else { floor = s1 < s0 ? 1 : 0; Rng.Advance(); }
                if (floor == 0) s0 += recs[i].Size; else s1 += recs[i].Size;
                recs[i] = recs[i] with { Floor = floor };
            }
        }
        recs = StridedMergeSort(recs, (l, r) => l.Zone.Index < r.Zone.Index);
        // 0x0090bd80: one Next(2) chooses the class of every underground zone when builder +0x8c (the odd builder draw,
        // set in 0x0090e7e0) does not make them dwarven.
        bool subterra = Rng.Next(2) != 0;
        bool dwarven = (BuilderDraw & 1) != 0;

        int starts = 0;
        foreach (var rec in recs)
        {
            int setting = RaceIndexOf(rec.Zone.Setting);
            int race = setting;
            int player = 0;
            if (setting is 0 or 1 or 2)
            {
                var list = rec.Floor == 0 ? surface : under;
                race = list[Rng.Next(list.Count)];
                if (rec.Zone.CanBePlayerStart && starts < PlayerRaces.Count)
                {
                    Rng.Advance();
                    if (PlayerRaces[starts] == 1) PlayerRaces[starts] = race; else race = PlayerRaces[starts];
                    starts++;
                    player = starts;
                }
                else
                {
                    Rng.Advance();
                    if (rec.Zone.CanBePlayerStart && starts < Players) { player = starts + 1; starts++; }
                }
            }
            else
            {
                Rng.Advance();
                if (rec.Zone.CanBePlayerStart && starts < Players)
                {
                    if (starts < PlayerRaces.Count && PlayerRaces[starts] == 1) PlayerRaces[starts] = race;
                    player = starts + 1;
                    starts++;
                }
            }
            // Zone construction (base ctor 0x00925850) keeps one draw as the zone's own seed (+0x13c).
            int zoneSeed = (int)Rng.Advance();
            // Surface zones: CGameZone (0x00925850, 0x148 bytes), or with the water option (+0xa6, which 0x0090e7e0 also
            // copies to builder +0x8d) CGameWaterBorderedZone (0x00bae920) with +0x164 = the template zone's Shipyard.
            var cls = rec.Floor == 0 ? (HasWater ? RmgZoneClass.WaterBordered : RmgZoneClass.Game) : dwarven ? RmgZoneClass.Dwarven : subterra ? RmgZoneClass.Subterra : RmgZoneClass.SubInferno;
            int preset = cls switch
            {
                RmgZoneClass.SubInferno => 0, RmgZoneClass.Dwarven => 2, RmgZoneClass.Subterra => 6,
                _ => race == 6 && rec.Floor == 0 ? 3 : race,
            };
            var zone = new RmgZone { Def = rec.Zone, Floor = rec.Floor, Race = race, Player = player, ZoneSeed = zoneSeed, Class = cls, Preset = preset,
                Shipyard = cls == RmgZoneClass.WaterBordered && rec.Zone.Shipyard };
            Zones.Add(zone);
            Floors[rec.Floor].Zones.Add(zone.Id, zone);
        }
    }

    /// <summary>
    /// The exe's bottom-up strided merge (0x0090f6b0/0x0090f7d0) is a stable-order-breaking
    /// variant: when the comparator says "left first" it takes left, otherwise right, so equal
    /// keys come out right-first within each merge.
    /// </summary>
    static List<T> StridedMergeSort<T>(List<T> items, Func<T, T, bool> leftFirst)
    {
        int n = items.Count;
        if (n < 2) return items.ToList();
        var a = items.ToList();
        var b = new T[n];
        int width = 0x40000000;
        while (n <= width) width >>= 1;
        var src = a.ToArray();
        for (; width != 0; width >>= 1)
        {
            // Merge pass at stride `width`: element streams i, i+2w, ... merged with i+w, i+3w, ...
            var dst = new T[n];
            if (n < width * 2)
                for (int k = n - width; k < width; k++) dst[k] = src[k];
            int lanes = Math.Min(width, n - width);
            for (int lane = 0; lane < lanes; lane++)
            {
                int l = lane, r = lane + width, o = lane;
                while (true)
                {
                    if (r >= n) { while (l < n) { dst[o] = src[l]; l += width * 2; o += width; } break; }
                    if (l >= n) { while (r < n) { dst[o] = src[r]; r += width * 2; o += width; } break; }
                    if (leftFirst(src[l], src[r])) { dst[o] = src[l]; l += width * 2; o += width; }
                    else { dst[o] = src[r]; r += width * 2; o += width; }
                }
            }
            src = dst;
        }
        return src.ToList();
    }

    // ---- stage 4: zone centres (exe 0x00905070, "GenerateGameZones") ---------------------------

    void PlaceZoneCenters()
    {
        float area = (float)(W * H);
        float k = 0.9f;
        float total = 0;
        foreach (var z in _t.Zones) total += z.Size;
        var points = new List<(float X, float Y)>();
        for (int i = W * H / 100; i > 0; i--)
        {
            int ry = Rng.Next(H);
            int rx = Rng.Next(W);
            points.Add((rx, ry));
        }
        // A point is tested against the zones of the same floor that precede the zone in hash order (0x00905070's inner
        // walk stops at the zone itself), i.e. the ones placed earlier in this attempt.
        float inv = X87.Div(1f, total);                                          // FLD 1.0, FDIV total (0x00905308)
        for (int attempt = 0; attempt < 400; attempt++)
        {
            if (points.Count > 0) Rng.Shuffle(points);
            foreach (var f in Floors)
                foreach (var z in f.Zones.Values)
                {
                    // FILD size, FMUL inv, FMUL area, FMUL 0.9, FSQRT, FMUL 1/3, each chopped; FISTP with RC = chop
                    // (0x00905319..0x00905345, 0x00905378): truncated.
                    z.Radius = (int)X87.Mul(X87.Sqrt(X87.Mul(X87.Mul(X87.Mul(z.Def.Size, inv), area), k)), 0.33333334f);
                    if (HasUnderground) z.Radius = (int)X87.Mul(z.Radius, 1.4142135f);
                }
            bool ok = true;
            foreach (var f in Floors)
            {
                if (points.Count > 0) Rng.Shuffle(points);
                foreach (var z in f.Zones.Values)
                {
                    if (!ok) break;
                    bool placed = false;
                    foreach (var p in points)
                    {
                        if (p.X < z.Radius || p.X > W - z.Radius || p.Y < z.Radius || p.Y > H - z.Radius) continue;
                        bool fits = true;
                        foreach (var other in f.Zones.Values)
                        {
                            if (other == z) break;
                            float dx = other.CenterX - p.X, dy = other.CenterY - p.Y;
                            if (MathF.Sqrt(dy * dy + dx * dx) < other.Radius + z.Radius) { fits = false; break; }
                        }
                        if (!fits) continue;
                        z.CenterX = p.X; z.CenterY = p.Y;
                        Log.Add($"Zone #{z.Id}, started at {(int)p.X}:{(int)p.Y}, k == {k:0.00}, R = {z.Radius}");
                        placed = true;
                        break;
                    }
                    if (!placed) ok = false;
                }
            }
            if (ok) return;
            k *= 0.97f;
        }
        throw new InvalidOperationException("RMG: could not place zone centres");
    }

    // ---- stage 5: assign tiles to zones (exe 0x00907d90, "FillZones") --------------------------

    static readonly (int Dx, int Dy)[] Neighbours8 =
    {
        (0, -1), (1, 0), (0, 1), (-1, 0), (-1, -1), (1, -1), (1, 1), (-1, 1),
    };

    void FillZones()
    {
        foreach (var f in Floors)
        {
            // Seed: each tile goes to the first zone (hash order) whose circle contains it.
            var circles = f.Zones.Values.Select(z => (X: MathF.Round(z.CenterX), Y: MathF.Round(z.CenterY), z.Radius, z.Id)).ToArray();
            for (int x = 0; x < W; x++)
                for (int y = 0; y < H; y++)
                    foreach (var c in circles)
                    {
                        float dx = x - c.X, dy = y - c.Y;
                        if (MathF.Sqrt(dy * dy + dx * dx) < c.Radius) { f.Zone[f.At(x, y)] = c.Id; break; }
                    }
            // Zone tile lists are only rebuilt at the end of each pass (0x0091bc80), so during the
            // first pass they are empty and no tile can be stolen (the ratio test sees x/0).

            // Here the lists themselves are rebuilt once, after the last pass; in between only their lengths are read,
            // which are kept as counts: `seen` is what the pass reads (the lists as they were before the first pass, then
            // the grid's tiles per zone as of the end of the pass before), `now` follows the grid.
            var slot = new Dictionary<int, int>();
            foreach (var (key, _) in f.Zones.Items()) slot[key] = slot.Count;
            int[] seen = new int[slot.Count], now = new int[slot.Count];
            foreach (var (key, z) in f.Zones.Items()) seen[slot[key]] = z.Tiles.Count;
            foreach (int id in f.Zone)
                if (id != -1 && slot.TryGetValue(id, out int sl)) now[sl]++;
            // Tiles found to have only their own zone around them; they stay so until a tile around them changes.
            var inner = new bool[W * H];
            void Assign(int x, int y, int id)
            {
                int at = f.At(x, y), old = f.Zone[at];
                if (old == id) return;
                if (old != -1 && slot.TryGetValue(old, out int a)) now[a]--;
                if (id != -1 && slot.TryGetValue(id, out int b)) now[b]++;
                f.Zone[at] = id;
                for (int nx = x - 1; nx <= x + 1; nx++)
                    for (int ny = y - 1; ny <= y + 1; ny++)
                        if (f.In(nx, ny)) inner[f.At(nx, ny)] = false;
            }

            int passes = 0;
            float limit = W * 1.7320508f;
            while (passes < limit)
            {
                passes++;
                var pending = new NivalHashMap<List<(int X, int Y)>>();
                var stolen = new NivalHashMap<List<(int X, int Y)>>();
                bool xUp = Rng.Next(2) != 0;
                bool yUp = Rng.Next(2) != 0;
                var counts = new NivalHashMap<int>();
                for (int x = xUp ? 0 : W - 1; xUp ? x < W : x >= 0; x += xUp ? 1 : -1)
                    for (int y = yUp ? 0 : H - 1; yUp ? y < H : y >= 0; y += yUp ? 1 : -1)
                    {
                        int at = f.At(x, y);
                        if (inner[at]) continue;
                        int own = f.Zone[at];
                        // A tile whose neighbours are all its own zone's has an empty map and does nothing in either
                        // branch below; an owned tile next to a free one, or within 5 of the edge, does nothing either.
                        bool differs = false, free = false;
                        foreach (var (dx, dy) in Neighbours8)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (!f.In(nx, ny)) continue;
                            int v = f.Zone[f.At(nx, ny)];
                            if (v == own) continue;
                            differs = true;
                            if (v == -1) free = true;
                        }
                        if (!differs) inner[at] = true;
                        if (!differs || (own != -1 && (free || !(x > 5 && x <= W - 6 && y > 5 && y <= H - 6)))) continue;
                        counts.Clear();   // the exe's per-tile map
                        if (own == -1)
                        {
                            foreach (var (dx, dy) in Neighbours8)
                            {
                                int nx = x + dx, ny = y + dy;
                                if (!f.In(nx, ny)) continue;
                                int v = f.Zone[f.At(nx, ny)];
                                if (v == own) continue;
                                counts[v] = (counts.TryGetValue(v, out var c) ? c : 0) + 1;
                            }
                            int best = -1, bestCount = -1;
                            foreach (var (key, c) in counts.Items())
                                if (bestCount < c && key != -1) { bestCount = c; best = key; }
                            if (best != -1 && bestCount > 2) ListOf(pending, best).Add((x, y));
                        }
                        else if (x > 5 && x <= W - 6 && y > 5 && y <= H - 6)
                        {
                            foreach (var (dx, dy) in Neighbours8)
                            {
                                int nx = x + dx, ny = y + dy;
                                if (!f.In(nx, ny)) continue;
                                int v = f.Zone[f.At(nx, ny)];
                                if (v == own) continue;
                                counts[v] = (counts.TryGetValue(v, out var c) ? c : 0) + 1;
                            }
                            if (counts.ContainsKey(-1) || counts.Count == 0) continue;
                            int best = -1, bestCount = -1;
                            foreach (var (key, c) in counts.Items())
                                if (bestCount < c && key != -1) { best = key; bestCount = c; }
                            var mine = f.Zones[own];
                            if (best != -1 && bestCount > 2 && f.Zones.TryGetValue(best, out var other) && seen[slot[own]] > 0 &&
                                (double)seen[slot[best]] / seen[slot[own]] < (double)other.Def.Size / mine.Def.Size &&
                                Rng.Float(0, 1) > 0.4f)
                                ListOf(stolen, best).Add((x, y));
                        }
                    }
                foreach (var (id, tiles) in pending.Items())
                    foreach (var (x, y) in tiles) Assign(x, y, id);
                foreach (var (id, tiles) in stolen.Items())
                    foreach (var (x, y) in tiles) Assign(x, y, id);
                Array.Copy(now, seen, now.Length);
            }
            if (passes > 0) RecomputeZoneTiles(f);
        }
    }

    static List<(int, int)> ListOf(NivalHashMap<List<(int, int)>> map, int key)
    {
        if (!map.TryGetValue(key, out var l)) { l = new List<(int, int)>(); map.Add(key, l); }
        return l;
    }

    /// <summary>exe 0x0091bc80: rebuild each zone's tile list (x-major scan).</summary>
    static void RecomputeZoneTiles(RmgFloor f)
    {
        foreach (var z in f.Zones.Values) z.Tiles.Clear();
        for (int x = 0; x < f.W; x++)
            for (int y = 0; y < f.H; y++)
            {
                int id = f.Zone[f.At(x, y)];
                if (id != -1 && f.Zones.TryGetValue(id, out var z)) z.Tiles.Add((x, y));
            }
    }

    // ---- stage 6: distance to zone border (exe 0x00904240) -------------------------------------

    static readonly (int Dx, int Dy)[] BorderSides = { (1, 0), (0, 1), (-1, 0), (0, -1) };

    void ComputeBorderDistances()
    {
        foreach (var f in Floors)
        {
            var border = new List<(int X, int Y)>();
            for (int x = 0; x < W; x++)
                for (int y = 0; y < H; y++)
                {
                    int id = f.Zone[f.At(x, y)];
                    if (id == -1) continue;
                    bool edge = false;
                    foreach (var (dx, dy) in BorderSides)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (!f.In(nx, ny) || f.Zone[f.At(nx, ny)] != id) { edge = true; break; }
                    }
                    if (edge) { f.BorderDist[f.At(x, y)] = 0; border.Add((x, y)); }
                }
            // Distance to the nearest border tile of the same zone (bucketed by zone for speed).
            var byZone = border.GroupBy(b => f.Zone[f.At(b.X, b.Y)]).ToDictionary(g => g.Key, g => g.ToArray());
            for (int x = 0; x < W; x++)
                for (int y = 0; y < H; y++)
                {
                    int i = f.At(x, y);
                    if (f.BorderDist[i] == 0) continue;
                    if (f.Zone[i] == -1) { f.BorderDist[i] = 10000; continue; }
                    float q = float.PositiveInfinity;
                    if (byZone.TryGetValue(f.Zone[i], out var tiles))
                        foreach (var (bx, by) in tiles)
                        {
                            float dx = x - bx, dy = y - by;
                            float s = dy * dy + dx * dx;
                            if (s < q) q = s;
                        }
                    float best = MinRoot(10000f, q);
                    // FISTP under a control word with RC = chop (0x00904622 .. 0x00904638): truncated.
                    f.BorderDist[i] = (int)best;
                }
        }
    }

    // ---- stage 8: distance to towns (exe 0x00904c10, "FillDistToTownsTable") ------------------

    /// <summary>
    /// exe 0x00904c10 (after "towns placed" and the water border): per floor, per zone in the floor's zone map order,
    /// 0x00918bf0. The floor's table (+0x110: rows +0x114, size +0x118 / +0x11c) is filled with 10000 once, when its
    /// size differs from the map's; nothing else reads it. 0x00918bf0 floods it over the zone's tile list (+0xcc) from
    /// the tile equal to the chopped zone point (+0x0c / +0x10: the town's anchor, or the tile centroid of 0x00919810):
    /// pass k = 0, 1, … while k &lt; 3·W, every listed tile with value k gives its orthogonal (0x00f467d8) neighbours
    /// k + 2 and its diagonal (0x00f467f8) ones k + 3 when they lie on the map, carry the zone's id in the zone map and
    /// hold more; the passes stop once a pass sees no tile at 10000. Every listed tile still at 10000 gets zone id −2:
    /// a land piece the water border (0x00bae0f0) cut off from the zone point leaves the zone, and the footprint test
    /// (0x00919be0, zone id) keeps every later object out of it; the distance field (0x009191a0) gives it 1000. The
    /// flood reads no tile flags (an object's footprint does not stop it). The tile list itself keeps those tiles.
    /// </summary>
    void FillDistToTowns()
    {
        foreach (var f in Floors)
        {
            var table = new int[W * H];
            Array.Fill(table, 10000);
            foreach (var z in f.Zones.Values) ZoneDistToTown(f, z, table);
        }
    }

    void ZoneDistToTown(RmgFloor f, RmgZone z, int[] t)
    {
        // The passes written as a bucket queue: a tile is expanded in pass k = its final value, so the tiles left at
        // 10000 are the same (the start counts when it is a listed tile, whatever its zone id).
        int sx = (int)z.Point.X, sy = (int)z.Point.Y;   // FISTP under RC = chop
        int passes = 3 * W;
        var buckets = new List<int>[passes + 3];
        if (z.Tiles.Contains((sx, sy)))
        {
            t[f.At(sx, sy)] = 0;
            (buckets[0] = new()).Add(f.At(sx, sy));
        }
        for (int k = 0; k < passes; k++)
        {
            if (buckets[k] is not { } bucket) continue;
            foreach (int i in bucket)
            {
                if (t[i] != k) continue;
                int x = i / H, y = i % H;
                foreach (var (dx, dy) in Ortho4) Relax(x + dx, y + dy, k + 2);
                foreach (var (dx, dy) in Diag4) Relax(x + dx, y + dy, k + 3);
            }
        }
        foreach (var (x, y) in z.Tiles)
            if (t[f.At(x, y)] == 10000) f.Zone[f.At(x, y)] = -2;

        void Relax(int x, int y, int v)
        {
            if (x < 0 || x >= W || y < 0 || y >= H) return;
            int n = f.At(x, y);
            if (f.Zone[n] != z.Id || v >= t[n]) return;
            t[n] = v;
            (buckets[v] ??= new()).Add(n);
        }
    }
}
