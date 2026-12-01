using System.Globalization;
using System.Xml.Linq;
using H5.Core.IO;
using H5.Core.Xdb;

namespace H5.Assets.Scenes;

/// <summary>A pre-mission bonus offered on the PWL screen (Campaign Missions/Item/Bonuses).</summary>
public sealed class CampaignBonus
{
    /// <summary>E_BONUS_NONE, E_BONUS_ARTIFACT, E_BONUS_CREATURE, E_BONUS_RESOURCE, E_BONUS_SPELL, E_BONUS_BUILDING, …</summary>
    public string Type = "E_BONUS_NONE";
    /// <summary>Target/Hero: pak path of the SAdvMapHeroShared receiving it (00c49d10 +4, resolved by 00c65a80);
    /// empty = the player's main hero.</summary>
    public string TargetHero = "";
    public string Creature = "CREATURE_UNKNOWN";
    public int Count;
    public string Artifact = "ARTIFACT_NONE";
    public string Spell = "SPELL_NONE";
    public string Building = "TB_TOWN_HALL";
    /// <summary>Wood, Ore, Mercury, Crystal, Sulfur, Gem, Gold.</summary>
    public int[] Resources = new int[7];

    public static readonly string[] ResourceNames = { "Wood", "Ore", "Mercury", "Crystal", "Sulfur", "Gem", "Gold" };
    public bool IsNone => Type == "E_BONUS_NONE";
}

/// <summary>
/// A hero saved at the end of a mission and carried to a later one (HeroesPool). TargetMission is a
/// 0-based mission index (C1M5 sends Godric to C2 mission 0, C2M1); an empty TargetCampaign is the
/// mission's own campaign.
/// </summary>
public sealed record CarryOverHero(string HeroScriptName, string? TargetCampaign, int TargetMission);

public sealed class CampaignMission
{
    public int Index;
    public string Name = "", Description = "";
    /// <summary>Pak path of the mission's map-tag.xdb (AdvMapDescTag).</summary>
    public string MapTag = "";
    /// <summary>The scenario map id for the adventure loader, e.g. "A2C1M1".</summary>
    public string MapId = "";
    /// <summary>
    /// Pak path of the map descriptor the tag names (AdvMapDescTag/AdvMapDesc href, as the exe reaches the map:
    /// 0068e970 / 0050fd30 cast the tag's AdvMapDesc), e.g. Maps/Scenario/C1M1/C1M1.xdb; empty when the tag is missing.
    /// </summary>
    public string MapPath = "";
    public List<CampaignBonus> Bonuses = new();
    public int HeroesPoolCount;
    public List<CarryOverHero> HeroesPool = new();
    public List<string> StartMusic = new();
}

public sealed class CampaignDef
{
    public string Path = "", InternalName = "";
    public string Name = "", FullName = "", Comment = "", Description = "";
    public List<string> DependentCampaigns = new();
    public List<CampaignMission> Missions = new();
    public string? AdventureMusic, WinMissionMusic, LoseMissionMusic, Icon;
    public bool UserCampaign;
    /// <summary>
    /// UseCustomHallOfFameResults (+0xb9) / CustomHallOfFameResults (+0xbc, items NameFileRef + PointCount; serializer
    /// 00c49eb0): when set and not empty, 0068d810 gives the campaign's Hall of Fame entry these default results instead
    /// of UIGameRoot's CampaignDefaultResults (stock A2C0; A2C3 sets the flag with an empty list).
    /// </summary>
    public bool UseCustomHallOfFameResults;
    public List<(string Name, int PointCount)> CustomHallOfFameResults = new();

    /// <summary>
    /// The campaign and 0-based mission a HeroesPool entry of this campaign carries its hero to, or
    /// null when H5_Game.exe drops it (CCampaign 0045f460: the target mission must lie in
    /// [0, missions of the target campaign), the target campaign must be known).
    /// </summary>
    public (CampaignDef Campaign, int Mission)? CarryTarget(CarryOverHero pool, IReadOnlyList<CampaignDef> all)
    {
        var target = pool.TargetCampaign is { } tc ? all.FirstOrDefault(x => x.Path.Equals(tc, StringComparison.OrdinalIgnoreCase)) : this;
        if (target == null || pool.TargetMission < 0 || pool.TargetMission >= target.Missions.Count) return null;
        return (target, pool.TargetMission);
    }
}

/// <summary>
/// Loads the stock campaigns: Campaigns/CampaignsSets/*.xdb list Campaigns/*.(Campaign).xdb
/// in order; each campaign's missions point at Maps/Scenario/&lt;id&gt;/map-tag.xdb.
/// </summary>
public static class CampaignLoader
{
    public static List<CampaignDef> LoadStandardSet(XdbLoader xdb)
    {
        var fs = xdb.FileSystem;
        var sets = fs.Enumerate("Campaigns/CampaignsSets/").Where(p => p.EndsWith(".xdb", StringComparison.OrdinalIgnoreCase))
            .Select(p => (Path: p, Root: xdb.Load(p).Root!))
            .OrderBy(s => int.TryParse((string?)s.Root.Element("Order"), out var o) ? o : 0)
            .ToList();
        var result = new List<CampaignDef>();
        foreach (var (path, root) in sets)
            foreach (var item in root.Element("Campaigns")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            {
                var href = XdbRef.Parse((string?)item.Attribute("href"), path);
                if (!href.IsEmpty && fs.Exists(href.Path) && result.All(c => !c.Path.Equals(href.Path, StringComparison.OrdinalIgnoreCase)))
                    result.Add(Load(xdb, href.Path));
            }
        return result;
    }

    /// <summary>
    /// The user campaigns (009d2ad0): every <c>#xpointer(/Campaign)</c> resource under <c>UserCampaigns</c> — the
    /// folder the mounted <c>UserCampaigns/*.h5c</c> archives fill (00c8bd00). Listed in path order (the order of the
    /// exe's resource enumeration 009b1000 is not traced).
    /// </summary>
    public static List<CampaignDef> LoadUserCampaigns(XdbLoader xdb)
    {
        var fs = xdb.FileSystem;
        var result = new List<CampaignDef>();
        foreach (var p in fs.Enumerate("UserCampaigns/").Where(p => p.EndsWith(".xdb", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (xdb.Load(p).Root is not { Name.LocalName: "Campaign" }) continue;
            result.Add(Load(xdb, p));
        }
        return result;
    }

    public static CampaignDef Load(XdbLoader xdb, string path)
    {
        path = PakFileSystem.Normalize(path);
        var r = xdb.Load(path).Root!;
        string T(XElement? e) => Text(xdb, e, path);
        var c = new CampaignDef
        {
            Path = path,
            InternalName = (string?)r.Element("InternalName") ?? "",
            Name = T(r.Element("NameFileRef")),
            FullName = T(r.Element("FullNameFileRef")),
            Comment = T(r.Element("NameCommentFileRef")),
            Description = T(r.Element("DescriptionFileRef")),
            AdventureMusic = Href(r.Element("AdventureMusic"), path),
            WinMissionMusic = Href(r.Element("WinMissionMusic"), path),
            LoseMissionMusic = Href(r.Element("LoseMissionMusic"), path),
            Icon = Href(r.Element("Icon"), path),
            UserCampaign = (string?)r.Element("UserCampaign") == "true",
            UseCustomHallOfFameResults = (string?)r.Element("UseCustomHallOfFameResults") == "true",
        };
        foreach (var it in r.Element("CustomHallOfFameResults")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            c.CustomHallOfFameResults.Add((T(it.Element("NameFileRef")), int.TryParse((string?)it.Element("PointCount"), out var pc) ? pc : 0));
        foreach (var d in r.Element("DependentCampaigns")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            if (Href(d, path) is { } dp) c.DependentCampaigns.Add(dp);
        int index = 0;
        foreach (var m in r.Element("Missions")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            var mission = new CampaignMission
            {
                Index = index++,
                Name = T(m.Element("NameFileRef")),
                Description = T(m.Element("NameCommentFileRef")),
                MapTag = Href(m.Element("MissionTag"), path) ?? "",
            };
            var parts = mission.MapTag.Split('/');
            mission.MapId = parts.Length >= 2 ? parts[^2] : "";
            if (mission.MapTag.Length > 0 && xdb.FileSystem.Exists(mission.MapTag)
                && Href(xdb.Load(mission.MapTag).Root?.Element("AdvMapDesc"), mission.MapTag) is { } desc)
                mission.MapPath = desc;
            foreach (var b in m.Element("Bonuses")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                mission.Bonuses.Add(ReadBonus(b, path));
            var pool = m.Element("HeroesPool");
            mission.HeroesPoolCount = int.TryParse((string?)pool?.Element("Count"), out var cnt) ? cnt : 0;
            foreach (var h in pool?.Element("Heroes")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                mission.HeroesPool.Add(new CarryOverHero((string?)h.Element("HeroScriptName") ?? "",
                    Href(h.Element("TargetCampaign"), path),
                    int.TryParse((string?)h.Element("TargetMission"), out var tm) ? tm : -1));
            foreach (var s in m.Element("startMusics")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                if (Href(s, path) is { } sp) mission.StartMusic.Add(sp);
            c.Missions.Add(mission);
        }
        return c;
    }

    static CampaignBonus ReadBonus(XElement b, string path)
    {
        var bonus = new CampaignBonus
        {
            Type = (string?)b.Element("Type") ?? "E_BONUS_NONE",
            TargetHero = Href(b.Element("Target")?.Element("Hero"), path) ?? "",
            Creature = (string?)b.Element("BonusArmy")?.Element("Creature") ?? "CREATURE_UNKNOWN",
            Count = int.TryParse((string?)b.Element("BonusArmy")?.Element("Count"), out var n) ? n : 0,
            Artifact = (string?)b.Element("BonusArtifactID") ?? "ARTIFACT_NONE",
            Spell = (string?)b.Element("BonusSpellID") ?? "SPELL_NONE",
            Building = (string?)b.Element("Building") ?? "TB_TOWN_HALL",
        };
        var res = b.Element("BonusResources");
        for (int i = 0; i < 7; i++)
            bonus.Resources[i] = int.TryParse((string?)res?.Element(CampaignBonus.ResourceNames[i]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        return bonus;
    }

    internal static string? Href(XElement? e, string currentFile)
    {
        var h = (string?)e?.Attribute("href");
        if (string.IsNullOrWhiteSpace(h)) return null;
        var r = XdbRef.Parse(h, currentFile);
        return r.IsEmpty ? null : r.Path;
    }

    /// <summary>
    /// Text refs in campaign files are relative to the campaign file, but the stock texts.pak
    /// stores some of them under extra "Campaigns/" levels; try the literal path first, then
    /// nested fallbacks, so every stock mission name resolves.
    /// </summary>
    internal static string Text(XdbLoader xdb, XElement? e, string currentFile)
    {
        var h = (string?)e?.Attribute("href");
        if (string.IsNullOrWhiteSpace(h)) return "";
        var direct = xdb.ReadText(h, currentFile);
        if (direct != null) return direct.Trim();
        if (h.StartsWith('/')) return "";
        var fs = xdb.FileSystem;
        for (int depth = 1; depth <= 8; depth++)
        {
            var cand = "Campaigns/" + string.Concat(Enumerable.Repeat("Campaigns/", depth)) + h;
            if (fs.TryReadAllBytes(cand, out var bytes)) return TextDecoding.Decode(bytes).Trim();
        }
        return "";
    }
}
