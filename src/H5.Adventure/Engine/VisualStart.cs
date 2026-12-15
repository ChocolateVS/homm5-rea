using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using H5.Assets.Granny;
using H5.Core.Xdb;

namespace H5.Adventure.Engine;

/// <summary>
/// The start of an animated visual, H5_Game.exe 008b8710 (CAnimatedCreature; reached from the adventure objects'
/// 004b6400 "idle00" / 004b6480 → 008b96a0): when the creature's AnimSet (+0x24) has an item of that Kind whose Anim
/// is a BasicSkelAnim (00c84c10 over SAnimSet +0x44, first match by strncmp), the visual starts at a random phase
/// T() % min(L, 10000) — one raw draw of the version tracker (creature +0x10, vf 0x20) unless L is 0. L is the
/// animation length in ms (008b7f10, both marker flags 0): the Granny control's duration (vf 0x3c = 00892110 →
/// GrannyGetControlDuration = LocalDuration / Speed × LoopCount, speed = BasicSkelAnim SpeedFactor (+0x5c), one loop:
/// 008939d0 / 00892fc0) × 1000 / the name's speed factor (008b7830: 1.0 for idle00 — the creature's own +0x4c name —
/// and idle01), truncated (FISTP under RC = chop); 2000 when the model or its skeleton is missing or the animation
/// does not load (008b7cd0 returns 0). docs/rules/WORLD_IDS.md "Render-side tracker draws".
/// </summary>
public static class VisualStart
{
    static readonly ConditionalWeakTable<XdbLoader, ConcurrentDictionary<string, int>> Cache = new();

    /// <summary>
    /// The length L (ms, capped at 10000) the start draws against; 0 = no draw. <paramref name="model"/> and
    /// <paramref name="animSet"/> are the referencing elements (href, or inline) of the file <paramref name="file"/>.
    /// </summary>
    public static int Length(XdbLoader xdb, XElement? model, XElement? animSet, string file, string kind = "idle00")
    {
        if (animSet == null) return 0;
        string key = $"{file}|{(string?)model?.Attribute("href")}|{(string?)animSet.Attribute("href")}|{kind}";
        bool inline = ((string?)animSet.Attribute("href"))?.StartsWith('#') == true || ((string?)model?.Attribute("href"))?.StartsWith('#') == true;
        if (inline) return Compute(xdb, model, animSet, file, kind);
        return Cache.GetOrCreateValue(xdb).GetOrAdd(key, _ => Compute(xdb, model, animSet, file, kind));
    }

    static int Compute(XdbLoader xdb, XElement? model, XElement? animSet, string file, string kind)
    {
        var (set, setFile) = Resolve(xdb, animSet, file);
        // 00c84b60: the first item whose Kind is the name; 00c84c10: its Anim must be a BasicSkelAnim.
        var item = set?.Element("animations")?.Elements("Item").FirstOrDefault(i => ((string?)i.Element("Kind") ?? "") == kind);
        if (item == null) return 0;
        var (anim, _) = Resolve(xdb, item.Element("Anim"), setFile);
        if (anim == null || anim.Name.LocalName != "BasicSkelAnim") return 0;
        const int NotLoaded = 2000;   // 008b7f10's answer when 008b7cd0 has no animation instance
        try
        {
            var (m, mFile) = Resolve(xdb, model, file);
            var (skel, _) = Resolve(xdb, m?.Element("Skeleton"), mFile);
            var skelUid = ((string?)skel?.Element("uid"))?.Trim();
            if (string.IsNullOrEmpty(skelUid) || !xdb.FileSystem.Exists("bin/Skeletons/" + skelUid)) return NotLoaded;
            var uid = ((string?)anim.Element("uid"))?.Trim();
            if (string.IsNullOrEmpty(uid) || !xdb.FileSystem.TryReadAllBytes("bin/animations/" + uid, out var bytes)) return NotLoaded;
            if (Gr2File.Read(bytes).Root.List("Animations").OfType<GrObject>().FirstOrDefault() is not { } a) return NotLoaded;
            float duration = a.Float("Duration");
            float speed = anim.Element("SpeedFactor") is { } sf && float.TryParse(sf.Value.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 1f;
            // granny2 50016820: Speed > 0 → LocalDuration / Speed × LoopCount (1), single precision (the exe's FPU mode).
            if (!(speed > 0f)) return 10000;   // the other branches (not traced) give no small length: treated as the cap
            float seconds = duration / speed;
            float ms = (float)(seconds * 1000f);
            uint l = float.IsNaN(ms) || ms >= 2147483648f || ms <= -2147483904f ? 0x80000000u : unchecked((uint)(int)ms);
            return (int)Math.Min(l, 10000u);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or FormatException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
        {
            return NotLoaded;
        }
    }

    static (XElement? Element, string File) Resolve(XdbLoader xdb, XElement? reference, string file)
    {
        if (reference == null) return (null, file);
        var href = (string?)reference.Attribute("href");
        if (string.IsNullOrEmpty(href)) return (null, file);
        if (href.StartsWith("#n:inline", StringComparison.Ordinal)) return (reference.Elements().FirstOrDefault(), file);
        var r = XdbRef.Parse(href, file);
        if (r.IsEmpty || !xdb.FileSystem.Exists(r.Path)) return (null, file);
        return (xdb.Load(r.Path).Root, r.Path);
    }
}
