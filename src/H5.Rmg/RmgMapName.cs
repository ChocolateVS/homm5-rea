using System.Globalization;
using System.Xml.Linq;
using H5.Core.Xdb;

namespace H5.Rmg;

/// <summary>
/// The default name of a generated map, as the RMG screen makes it (Create 0x00799780). When MapNameEdit is empty
/// (+0x24c empty resets the "typed" flag +0x3c4, set by the edit's map_name_changed reaction 0x00798400) the screen takes
/// n = 0x00798110(0), the first number ≥ 1 not in the set +0x22c, builds the name 0x00797b70 and puts it in the edit
/// (vf 8), and sets the file-name fallback +0x258 = GoodMapFileNamePattern with &lt;value=number&gt; = %03d of n. The set
/// holds the trailing numbers (0x00798420) of every Maps/RMG map tag's name and folder (0x00798e40, at screen build) and,
/// after each save, of the saved file name and map name (0x00798530).
/// </summary>
public static class RmgMapName
{
    /// <summary>One description-record row (0x00798c10 over +0x264 of 0x00797520): the check box and the chosen
    /// (or, unchecked, randomly drawn) item's InternalText; an unchecked row names itself "rnd ".</summary>
    public readonly record struct Row(bool Checked, string InternalText);

    /// <summary>The token FUN_00b8f110 replaces: L"&lt;value=" + the name + L"&gt;" (0x00b8ef30, strings 0x00e347f0 /
    /// 0x00e347ec), every occurrence (0x00a49350 → 0x00a49c90 splits the text at it).</summary>
    public static string Substitute(string text, string name, string value) => text.Replace("<value=" + name + ">", value, StringComparison.Ordinal);

    /// <summary>The "number" text: sprintf("%03d", n) (0x00e40f30) for n ≥ 1, else empty.</summary>
    public static string Number(int n) => n >= 1 ? n.ToString("000", CultureInfo.InvariantCulture) : "";

    /// <summary>
    /// 0x00797b70: with the custom template row checked (record +0xa0) CustomTemplateMapNamePattern (+0x3a0) with only
    /// the number, else MapNamePattern (+0x1d0) with size (record +0x14, row EP_MAP_SIZE), monster (+0x74,
    /// EP_MONSTER_LEVEL), player (+0x94, EP_NUMBER_OF_PLAYERS) and level (+0x34, EP_NUMBER_OF_MAP_LEVELS) in that order,
    /// then the number.
    /// </summary>
    public static string MapName(string pattern, string customPattern, bool custom, Row size, Row level, Row monster, Row player, int number)
    {
        string s;
        if (custom) s = customPattern;
        else
        {
            static string V(Row r) => r.Checked ? r.InternalText : "rnd ";
            s = Substitute(pattern, "size", V(size));
            s = Substitute(s, "monster", V(monster));
            s = Substitute(s, "player", V(player));
            s = Substitute(s, "level", V(level));
        }
        return Substitute(s, "number", Number(number));
    }

    /// <summary>The file-name fallback +0x258 (0x00799780): GoodMapFileNamePattern (+0x3ac) with the number.</summary>
    public static string FileName(string goodPattern, int number) => Substitute(goodPattern, "number", Number(number));

    /// <summary>
    /// 0x00798420: the text with its trailing " \t\n\r" cut (0x0074e090), then its trailing decimal digits read by
    /// _wtoi (0x00a48080); null without trailing digits. GAP: digit runs past the int range — the CRT's _wtoi overflow
    /// is not traced; ours wraps.
    /// </summary>
    public static int? TrailingNumber(string text)
    {
        int end = text.Length;
        while (end > 0 && text[end - 1] is ' ' or '\t' or '\n' or '\r') end--;
        int start = end;
        while (start > 0 && text[start - 1] is >= '0' and <= '9') start--;
        if (start == end) return null;
        int v = 0;
        unchecked { for (int i = start; i < end; i++) v = v * 10 + (text[i] - '0'); }
        return v;
    }

    /// <summary>Adds the trailing numbers of the texts to the set (0x00798420 per text).</summary>
    public static void AddNumbers(ISet<int> used, params string[] texts)
    {
        foreach (var t in texts) if (TrailingNumber(t) is { } n) used.Add(n);
    }

    /// <summary>
    /// 0x00798e40: for every map tag 0x007c2ce0 lists under "Maps/RMG" (0x007c2cc0), the trailing numbers of the tag's
    /// name text (+0x4c) and of the last folder of its AdvMapDesc path (0x009eb300 → 0x009eba50: the &lt;GUID&gt; of
    /// Maps/RMG/&lt;GUID&gt;/map.xdb).
    /// </summary>
    public static HashSet<int> Scan(IEnumerable<(string Name, string MapXdbPath)> tags)
    {
        var used = new HashSet<int>();
        foreach (var (name, path) in tags)
        {
            var dir = path[..(path.Replace('\\', '/').LastIndexOf('/') + 1)].TrimEnd('/', '\\');
            var folder = dir[(dir.Replace('\\', '/').LastIndexOf('/') + 1)..];
            AddNumbers(used, name, folder);
        }
        return used;
    }

    /// <summary>0x00798110(0): the first number ≥ 1 not in the set.</summary>
    public static int FirstFree(ISet<int> used)
    {
        int n = 1;
        while (used.Contains(n)) n++;
        return n;
    }

    /// <summary>The screen's patterns, read by 0x00799b60 from UIGameRoot InfoRMGScreen: +0x238 MapNamePatternFileRef → +0x1d0,
    /// +0x244 CustomTemplateMapNamePatternFileRef → +0x3a0, +0x250 GoodMapFileNamePattern → +0x3ac; and each
    /// InfoRMGScreen combo's item InternalTexts by EP_* name (the record texts, 0x00797f90 → 0x0079de20 = item +0xc).</summary>
    public sealed record Patterns(string MapName, string CustomTemplate, string GoodFileName, IReadOnlyDictionary<string, IReadOnlyList<string>> InternalTexts)
    {
        public const string RootPath = "UI/UIGameRoot.(UIGameRoot).xdb";

        public static Patterns Load(XdbLoader xdb)
        {
            var info = xdb.Load(RootPath).Root?.Element("InfoRMGScreen");
            string Ref(string el) => xdb.ReadText((string?)info?.Element(el)?.Attribute("href"), RootPath) ?? "";
            var items = new Dictionary<string, IReadOnlyList<string>>();
            foreach (var it in info?.Element("Controls")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            {
                var param = (string?)it.Element("Param") ?? "";
                if (param.Length == 0 || items.ContainsKey(param)) continue;
                items[param] = it.Element("Items")?.Elements("Item")
                    .Select(i => xdb.ReadText((string?)i.Element("InternalTextFileRef")?.Attribute("href"), RootPath) ?? "").ToList() ?? new List<string>();
            }
            return new Patterns(Ref("MapNamePatternFileRef"), Ref("CustomTemplateMapNamePatternFileRef"),
                (string?)info?.Element("GoodMapFileNamePattern") ?? "", items);
        }

        /// <summary>The InternalText of item <paramref name="index"/> of the EP_* row (0x0079de20: empty out of range).</summary>
        public string Internal(string param, int index) =>
            InternalTexts.TryGetValue(param, out var l) && index >= 0 && index < l.Count ? l[index] : "";
    }
}
