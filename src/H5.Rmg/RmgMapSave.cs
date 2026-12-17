using System.Globalization;
using System.IO.Compression;
using System.Text;
using H5.Adventure.Map;
using H5.Core.Xdb;

namespace H5.Rmg;

/// <summary>
/// The RMG screen's Save (0x00798790 → 0x00798530 → generator vf 0x10 = 0x00908da0): the text entries, map.xdb,
/// map-tag.xdb, the terrain, the minimap and the .h5m zip of them.
/// </summary>
public static class RmgMapSave
{
    /// <summary>0x00908da0 gives up below 10 MB free (the double at 0x00e46108 = 10485760, against 0x00483500).</summary>
    public const long MinFreeBytes = 10485760;

    /// <summary>A text entry as the exe writes it (0x00914480 / 0x00910350): UTF-16 LE with a BOM, no terminator.</summary>
    public static byte[] Text(string s)
    {
        var b = new byte[2 + s.Length * 2];
        b[0] = 0xff; b[1] = 0xfe;
        Encoding.Unicode.GetBytes(s, 0, s.Length, b, 2);
        return b;
    }

    /// <summary>
    /// The map description (0x00906660): Params MapDescription with &lt;value=template&gt; the template's Name,
    /// mapsize MapSizeNames[size], monsterstrenght MonsterStrenghtNames[level], underground TextWith / TextWithout
    /// (+0x1d), water TextWithWater / TextWithoutWater (+0xa6, the drawn water), playerscount and startseed as numbers.
    /// </summary>
    public static string Description(RmgGenerator g, RmgParamTexts t)
    {
        string At(List<string> l, int i) => i >= 0 && i < l.Count ? l[i] : "";
        return t.MapDescription
            .Replace("<value=template>", g.Template.Name)
            .Replace("<value=mapsize>", At(t.MapSizeNames, g.SizeIndex))
            .Replace("<value=monsterstrenght>", At(t.MonsterStrenghtNames, g.MonsterLevel))
            .Replace("<value=underground>", g.HasUnderground ? t.TextWith : t.TextWithout)
            .Replace("<value=water>", g.HasWater ? t.TextWithWater : t.TextWithoutWater)
            .Replace("<value=playerscount>", g.Players.ToString(CultureInfo.InvariantCulture))
            .Replace("<value=startseed>", g.Seed.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The minimap texture's descriptor, minimap_floor_NN.xdb.</summary>
    public static string MinimapXdb(int floor)
    {
        var w = new XdbXmlWriter();
        w.Open("Texture").Href("SrcName", "").Href("DestName", $"minimap_floor_{floor + 1:00}.dds").Leaf("Type", "REGULAR")
         .Leaf("ConversionType", "CONVERT_ORDINARY").Leaf("AddrType", "CLAMP").Leaf("Format", "TF_8888").Leaf("Width", 256).Leaf("Height", 256)
         .Leaf("MappingSize", 0).Leaf("NMips", 1).Leaf("Gain", 0).Leaf("AverageColor", 0).Leaf("InstantLoad", true).Leaf("IsDXT", false)
         .Leaf("FlipY", false).Leaf("StandardExport", true).Leaf("UseS3TC", false).Close("Texture");
        return w.ToString();
    }

    /// <summary>map-tag.xdb (the custom-game list reads it).</summary>
    public static string MapTag(RmgGenerator g, bool minimap)
    {
        var w = new XdbXmlWriter();
        w.Open("AdvMapDescTag").Href("AdvMapDesc", "map.xdb#xpointer(/AdvMapDesc)").Href("NameFileRef", "mapname-text-0.txt")
         .Href("DescriptionFileRef", "mapdesc-text-0.txt").Leaf("TileX", g.W).Leaf("TileY", g.H).Href("MapGoal", "mapobjective-text-0.txt")
         .Leaf("CustomMapGoal", true);
        w.Open("teams");
        for (int p = 0; p < g.Players; p++) w.Leaf("Item", 1);
        w.Close("teams");
        if (minimap)
        {
            w.Open("thumbnailImages");
            for (int f = 0; f < (g.HasUnderground ? 2 : 1); f++) w.Href("Item", $"minimap_floor_{f + 1:00}.xdb#xpointer(/Texture)");
            w.Close("thumbnailImages");
        }
        else w.Empty("thumbnailImages");
        w.Leaf("HasUnderground", g.HasUnderground).Leaf("RandomMap", true).Leaf("CustomGameMap", false).Leaf("Version", 1).Close("AdvMapDescTag");
        return w.ToString();
    }

    /// <summary>Every file of the map folder, by name (the zip orders them case-insensitively).</summary>
    public static SortedDictionary<string, byte[]> Entries(RmgResult r, RmgSaveInfo save, XdbLoader xdb, AdvMap? map = null)
    {
        var g = r.Generator;
        var t = g.Database.Params.Texts;
        int players = g.Players;
        string desc = Description(g, t);
        var e = new SortedDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["1.test"] = Array.Empty<byte>(),
            ["map.xdb"] = Encoding.UTF8.GetBytes(RmgMapXdb.Write(r, save)),
            ["map-tag.xdb"] = Encoding.UTF8.GetBytes(MapTag(g, save.Minimap)),
            ["mapname-text-0.txt"] = Text(save.MapName),
            ["mapdesc-text-0.txt"] = Text(desc),
            ["mapobjective-text-0.txt"] = Text(g.Options.Grail ? t.DefaultGrailObjective : t.DefaultRMGObjective),
            ["objective-caption-text-0.txt"] = Text(g.Options.Grail ? t.ObjectiveRMGCaption : t.ObjectiveCaption),
            ["objective-desc-text-0.txt"] = Text(g.Options.Grail ? t.ObjectiveRMGDescription : t.ObjectiveDescription),
        };
        // 0x0090cb00: caption-text-i (Params MapName) and desc-text-i per player; each save adds caption files with the name.
        for (int i = 0; i < players; i++)
        {
            e[$"caption-text-{i}.txt"] = Text(t.MapName);
            e[$"desc-text-{i}.txt"] = Text(desc);
            for (int s = 1; s <= save.Saves; s++)
                e[$"caption-text-{players * s + i}.txt"] = Text(save.Earlier is { } earlier && s <= earlier.Count ? earlier[s - 1].Name : save.MapName);
        }
        map ??= r.ToAdvMap(new SharedCatalog(xdb));
        e["GroundTerrain.bin"] = H5.Assets.Terrain.TerrainWriter.Write(map.Floors[0]!.Data!);
        if (g.HasUnderground && map.Floors[1]?.Data is { } ug) e["UndergroundTerrain.bin"] = H5.Assets.Terrain.TerrainWriter.Write(ug);
        if (save.Minimap)
        {
            var src = new RmgMinimap.Sources(xdb);
            for (int f = 0; f < (g.HasUnderground ? 2 : 1); f++)
            {
                e[$"minimap_floor_{f + 1:00}.dds"] = RmgMinimap.Dds(RmgMinimap.Build(map, f, src));
                e[$"minimap_floor_{f + 1:00}.xdb"] = Encoding.UTF8.GetBytes(MinimapXdb(f));
            }
        }
        return e;
    }

    /// <summary>
    /// The .h5m file name of a map name (0x00798290 → 0x00797740): 0x00797000 turns every one of
    /// <c>' ' . &lt; &gt; : " / \ | * ?</c> and ESC (the UTF-16 list at 0x00e40e7c) into '_'; the result is used when
    /// 0x004837d0 finds it a valid file name — 1..250 bytes, none below 0x21 nor one of <c>&lt; &gt; : " / \ | * ?</c>, and
    /// lower-cased (tolower) not one of the device names at 0x00f2d7d0 (con prn aux clock$ nul com1..9 lpt1..9) —
    /// else null (the screen then takes its GoodMapFileNamePattern name, +0x258). The exe converts the name to its ANSI
    /// code page first (0x00a490a0, WideCharToMultiByte with the code page at 0x01022b68); ours checks the UTF-16 text.
    /// </summary>
    public static string? FileName(string mapName)
    {
        const string replaced = " .<>:\"/\\|*?\u001b";
        var sb = new StringBuilder(mapName.Length);
        foreach (var c in mapName) sb.Append(replaced.Contains(c) ? '_' : c);
        var name = sb.ToString();
        if (name.Length == 0 || name.Length > 250) return null;
        foreach (var c in name) if (c < 0x21 || "<>:\"/\\|*?".Contains(c)) return null;
        string[] devices = { "con", "prn", "aux", "clock$", "nul", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
            "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9" };
        return devices.Contains(name.ToLowerInvariant()) ? null : name;
    }

    /// <summary>
    /// The .h5m path: <see cref="FileName"/> of the map name (or <paramref name="fallback"/>, the screen's
    /// GoodMapFileNamePattern name +0x258 that Create sets, <see cref="RmgMapName.FileName"/>, when that is invalid; with
    /// both empty the screen saves nothing, 0x00798530) in "Maps/"; while the file exists "&lt;name&gt;.%d.h5m" from 1
    /// (0x00908da0, format 0x00e55a84 ".%d", suffix global 0x00ff7ed0 ".h5m"): an existing map is never overwritten.
    /// </summary>
    public static string PathFor(string mapsDir, string mapName, string fallback = "")
    {
        string name = FileName(mapName) ?? fallback;
        string path = Path.Combine(mapsDir, name + ".h5m");
        for (int i = 1; File.Exists(path); i++) path = Path.Combine(mapsDir, name + "." + i.ToString(CultureInfo.InvariantCulture) + ".h5m");
        return path;
    }

    /// <summary>
    /// The files 0x0090cb00 writes into the map folder when the map is generated (the rest is written by each save):
    /// 1.test, caption-text-i / desc-text-i of the first <paramref name="players"/>, mapdesc-text-0 and the objective
    /// caption / description — their times in the exe's saved maps are the generation's.
    /// </summary>
    public static bool WrittenAtGeneration(string entry, int players)
    {
        if (entry is "1.test" or "mapdesc-text-0.txt" or "objective-caption-text-0.txt" or "objective-desc-text-0.txt") return true;
        var m = System.Text.RegularExpressions.Regex.Match(entry, @"^(caption|desc)-text-(\d+)\.txt$");
        return m.Success && int.Parse(m.Groups[2].ValueSpan, provider: CultureInfo.InvariantCulture) < players;
    }

    /// <summary>
    /// The time of an entry: 0x00908da0 zips the map folder's files with each file's own last-write time
    /// (GetFileAttributesExA → FileTimeToLocalFileTime → FileTimeToDosDateTime, 0x009096d4..0x00909722): the generation's
    /// for <see cref="WrittenAtGeneration"/> files, an earlier save's for that save's caption files, else this save's.
    /// </summary>
    public static DateTime EntryTime(string entry, RmgSaveInfo save, int players, DateTime now)
    {
        if (WrittenAtGeneration(entry, players)) return save.GeneratedAt ?? now;
        var m = System.Text.RegularExpressions.Regex.Match(entry, @"^caption-text-(\d+)\.txt$");
        if (m.Success && save.Earlier is { } earlier)
        {
            int s = int.Parse(m.Groups[1].ValueSpan, provider: CultureInfo.InvariantCulture) / players;
            if (s >= 1 && s <= earlier.Count) return earlier[s - 1].Time;
        }
        return now;
    }

    /// <summary>
    /// Saves the map: refuses below <see cref="MinFreeBytes"/> free, writes the .h5m with the entries under
    /// Maps/RMG/&lt;GUID&gt;/ and returns its path (null when there was no room).
    /// </summary>
    public static string? Save(RmgResult r, RmgSaveInfo save, XdbLoader xdb, string mapsDir, DateTime? time = null, string fallback = "")
    {
        Directory.CreateDirectory(mapsDir);
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(mapsDir));
            if (!string.IsNullOrEmpty(root) && new DriveInfo(root).AvailableFreeSpace < MinFreeBytes) return null;
        }
        catch (ArgumentException) { }
        catch (IOException) { }
        var path = PathFor(mapsDir, save.MapName, fallback);
        var entries = Entries(r, save, xdb);
        var now = time ?? DateTime.Now;
        int players = r.Generator.Players;
        File.WriteAllBytes(path, Zip(entries.Select(kv => ("Maps/RMG/" + save.Guid + "/" + kv.Key, kv.Value, EntryTime(kv.Key, save, players, now)))));
        return path;
    }

    /// <summary>
    /// "Generate and play" as the exe does it: 0x0090cb00 saves the map to RMGTemp/CurrentMap/ (no caller path, global
    /// 0x00ff7eb8) and the game loads it from there like any map, so the objects are the saved items (item_N) at that
    /// path, the players as saved (no MainTown, TOWN_NO_TYPE), and the random towns and dwellings resolve from those
    /// names (00bf6d60). <paramref name="folder"/> is the map's folder (a saved copy: Maps/RMG/&lt;GUID&gt;/).
    /// Minimap textures are left out (no effect on play).
    /// </summary>
    public static (AdvMap Map, MapFiles Files) Play(RmgResult r, H5.Core.Data.GameDatabase db, H5.Core.IO.PakFileSystem fs,
        string mapName = "", string folder = "RMGTemp/CurrentMap/")
    {
        var xdb = new XdbLoader(fs);
        var entries = Entries(r, new RmgSaveInfo(mapName, "", Minimap: false, Saves: 0), xdb);
        var bytes = Zip(entries.Select(kv => (folder + kv.Key, kv.Value, new DateTime(2000, 1, 1))), store: true);
        var files = MapFiles.GeneratedFrom(fs, bytes, folder + "map.xdb");
        return (new MapLoader(db, new SharedCatalog(xdb)).Load(files), files);
    }

    /// <summary>
    /// The zip as the exe's writer (0x00aaaae0 / 0x00aaaba0) lays it out: version 20, flags 2, DEFLATE by zlib 1.2.3 at
    /// level 9 (<see cref="ZlibDeflate"/>), each entry's own local time as the DOS time (seconds halved), external
    /// attributes 0x20 (the file's, FILE_ATTRIBUTE_ARCHIVE for a freshly written one), no extra fields; entries in the
    /// given order. <paramref name="store"/>: .NET's fastest DEFLATE without compression, for in-memory maps only.
    /// </summary>
    public static byte[] Zip(IEnumerable<(string Name, byte[] Data, DateTime Time)> entries, bool store = false)
    {
        using var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        var central = new List<(string Name, uint Crc, int Csize, int Size, int Offset, ushort Time, ushort Date)>();
        foreach (var (name, data, time) in entries)
        {
            ushort dosTime = (ushort)((time.Hour << 11) | (time.Minute << 5) | (time.Second / 2));
            ushort dosDate = (ushort)(((time.Year - 1980) << 9) | (time.Month << 5) | time.Day);
            byte[] packed;
            if (store)
            {
                using var cs = new MemoryStream();
                using (var d = new DeflateStream(cs, CompressionLevel.NoCompression, leaveOpen: true)) d.Write(data);
                packed = cs.ToArray();
            }
            else packed = ZlibDeflate.Compress(data);
            uint crc = Crc32(data);
            var nb = Encoding.ASCII.GetBytes(name);
            int offset = (int)ms.Position;
            bw.Write(0x04034b50u); bw.Write((ushort)20); bw.Write((ushort)2); bw.Write((ushort)8);
            bw.Write(dosTime); bw.Write(dosDate); bw.Write(crc); bw.Write(packed.Length); bw.Write(data.Length);
            bw.Write((ushort)nb.Length); bw.Write((ushort)0); bw.Write(nb); bw.Write(packed);
            central.Add((name, crc, packed.Length, data.Length, offset, dosTime, dosDate));
        }
        int cdStart = (int)ms.Position;
        foreach (var c in central)
        {
            var nb = Encoding.ASCII.GetBytes(c.Name);
            bw.Write(0x02014b50u); bw.Write((ushort)20); bw.Write((ushort)20); bw.Write((ushort)2); bw.Write((ushort)8);
            bw.Write(c.Time); bw.Write(c.Date); bw.Write(c.Crc); bw.Write(c.Csize); bw.Write(c.Size);
            bw.Write((ushort)nb.Length); bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((ushort)0);
            bw.Write(0x20u); bw.Write(c.Offset); bw.Write(nb);
        }
        int cdSize = (int)ms.Position - cdStart;
        bw.Write(0x06054b50u); bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((ushort)central.Count); bw.Write((ushort)central.Count);
        bw.Write(cdSize); bw.Write(cdStart); bw.Write((ushort)0);
        bw.Flush();
        return ms.ToArray();
    }

    static uint[]? _crcTable;
    static uint Crc32(byte[] data)
    {
        var t = _crcTable ??= Enumerable.Range(0, 256).Select(n =>
        {
            uint c = (uint)n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();
        uint crc = 0xffffffff;
        foreach (var b in data) crc = t[(crc ^ b) & 0xff] ^ (crc >> 8);
        return crc ^ 0xffffffff;
    }
}
