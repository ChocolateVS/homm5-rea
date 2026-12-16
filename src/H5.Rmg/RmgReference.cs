using System.Text.RegularExpressions;

namespace H5.Rmg;

/// <summary>
/// The generator settings a generated map records: "sRMGProps" of its map.xdb (RMGmap, RMGstartseed and the
/// InitialParams the exe saves with 0x0090a980 — template, size, players, water, monster level, underground, the
/// PlayersInfo races as resolved by 0x0090bd80, RandomTowns, the Resources / Experience levels and Grail).
/// Used to regenerate a map the original wrote (h5tool rmg-ref, the reference tests).
/// </summary>
public static class RmgReference
{
    static readonly string[] Monsters = { "MONSTER_LEVEL_WEAK", "MONSTER_LEVEL_MEDIUM", "MONSTER_LEVEL_STRONG", "MONSTER_LEVEL_VERY_STRONG", "MONSTER_LEVEL_IMPOSSIBLE" };
    static readonly string[] Levels = { "MISERABLE", "LITTLE", "NORMAL", "LOTS", "MUCH" };

    /// <summary>The options of a map.xdb whose sRMGProps say RMGmap, else null (an authored map, or one the editor saved again).</summary>
    public static RmgOptions? FromMapXdb(string xml)
    {
        var props = Regex.Match(xml, "<sRMGProps>(.*?)</sRMGProps>", RegexOptions.Singleline).Groups[1].Value;
        if (!props.Contains("<RMGmap>true<")) return null;
        string V(string key) => Regex.Match(props, "<" + key + ">([^<]*)<").Groups[1].Value;
        int tiles = H5.Core.Numerics.X87.ParseInt(Regex.Match(xml, @"<TileX>(\d+)").Groups[1].Value);
        int size = Array.IndexOf(RmgSizes.Tiles, tiles);
        if (size < 0 || !uint.TryParse(V("RMGstartseed"), out var seed)) return null;
        int Level(string key, string prefix) => Array.IndexOf(Levels, V(key).Replace(prefix, "")) is var l and >= 0 ? l : 2;
        var o = new RmgOptions
        {
            Template = Regex.Match(props, @"<Template href=""/?([^""#]*)").Groups[1].Value,
            Size = size,
            Players = int.TryParse(V("Players"), out var p) ? p : 2,
            WaterAmount = V("WaterAmount") == "WATER_ISLAND_MAP" ? 2 : 0,
            MonsterLevel = Array.IndexOf(Monsters, V("MonsterLevel")) is var m and >= 0 ? m : 2,
            Underground = V("HasUnderground") == "true",
            Seed = (int)seed,
            RandomTowns = V("RandomTowns") == "true",
            Grail = V("Grail") == "true",
            ResourceLevel = Level("ResourceMultiplier", "RESOURCE_"),
            ExpLevel = Level("ExpMultiplier", "EXP_"),
        };
        foreach (Match r in Regex.Matches(props, "<Race>(TOWN_[A-Z_]+)</Race>"))
            o.PlayerRaces.Add(r.Groups[1].Value switch
            {
                "TOWN_HEAVEN" => 3, "TOWN_PRESERVE" => 4, "TOWN_ACADEMY" => 5, "TOWN_DUNGEON" => 6, "TOWN_NECROMANCY" => 7,
                "TOWN_INFERNO" => 8, "TOWN_FORTRESS" => 9, "TOWN_STRONGHOLD" => 10, _ => 1,
            });
        return o;
    }
}
