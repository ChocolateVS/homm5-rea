using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Numerics;

namespace H5.Adventure.AI;

// The AI's favoured-enemy choice at an Avenger's Guild (exe FUN_009c3930 from 009c4710, table FUN_009c36f0).
public sealed partial class OriginalAdventureAI
{
    /// <summary>Size of the creature table (FUN_00acb380 returns 0xb4): creature numbers 1..179 take part.</summary>
    public const int AvengerTableSize = 0xb4;

    /// <summary>
    /// FUN_009c36f0: one entry per creature number 0..0xb3 (value 0.0), then for each player slot 1..8 that is playing
    /// (player vf 0x6c = 1) and is not <paramref name="me"/> — allies included — the avenger coefficient (FUN_00c02b00
    /// on the game's Difficulty row: AvengerVersusHumanCoef (+0x24) when the player is human or no human plays
    /// (FUN_0098e7e0 counts playing humans), else AvengerVersusComputerCoef (+0x28)) and, over that player's heroes in
    /// list order (vf 0xc0, garrisoned ones too) and their stacks (army vf 8), table[creature number] += stack value
    /// (FUN_004e9b90 with the hero) × coef for numbers 1..0xb3 (x87 chop at 24 bits: FILD × double, + entry, FSTP).
    /// </summary>
    public static double[] AvengerEnemyTable(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, int me)
    {
        var table = new double[AvengerTableSize];
        bool noHumans = !g.S.Players.Any(p => p.Alive && p.Human);
        foreach (var p in g.S.Players)
        {
            if (!p.Alive || p.Index == me) continue;
            double coef = (float)(p.Human || noHumans ? diff.AvengerVersusHumanCoef : diff.AvengerVersusComputerCoef);
            foreach (var h in g.S.Heroes)
            {
                if (!h.Alive || h.Owner != p.Index) continue;
                foreach (var s in h.Army)
                {
                    if (s is not { Count: > 0 } || !g.Core.Creatures.TryGetValue(s.Creature, out var cd)) continue;
                    int n = cd.Number;
                    if (n <= 0 || n >= AvengerTableSize) continue;
                    long v = StackValue(g, st, s, h);
                    table[n] = X87.AddExact(X87.Mul(v, coef), table[n]);
                }
            }
        }
        return table;
    }

    /// <summary>
    /// FUN_009c3930(town) with the hero: when the town has ability 10 or 11 (Preserve TB_SPECIAL_0, the Avenger's Guild,
    /// level 1 / 2), the hero's town type is TOWN_PRESERVE (vf 0x254 = 4) and it has favoured enemies to fill (IAvenger
    /// vf 0x25c, maximum vf 0x14 = Avenger mastery &gt; 0): the <see cref="AvengerEnemyTable"/> entries are merge-sorted
    /// (009c8060, stable) by value descending (009c2fc0: a.value &gt; b.value), then taken in that order — numbers whose
    /// creature the guild allows (IAvenger vf 0x10 = 009a8be0) — until the list holds the maximum or the table ends;
    /// entries worth 0 count too, so a short enemy list is filled with the allowed creatures in number order. The list
    /// replaces the hero's (IAvenger vf 8 = 009a8e70; ours the CSetFavoriteEnemiesCmd it executes).
    /// </summary>
    public static List<string>? AvengerChoice(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, HeroState h, TownState t)
    {
        if (t.Type != "TOWN_PRESERVE" || t.Level(Engine.Adventure.AvengersGuild) <= 0 || h.Town != "TOWN_PRESERVE") return null;
        int max = Engine.Adventure.FavoriteEnemiesMax(h);
        if (max <= 0) return null;
        var table = AvengerEnemyTable(g, st, diff, h.Owner);
        var byNumber = new Dictionary<int, string>();
        foreach (var c in g.Core.Creatures.Values)
            if (c.Number > 0 && c.Number < AvengerTableSize) byNumber.TryAdd(c.Number, c.Id);
        var order = Enumerable.Range(0, AvengerTableSize).OrderByDescending(i => table[i]).ToList();   // stable
        var list = new List<string>();
        foreach (int n in order)
        {
            if (list.Count >= max) break;
            if (n != 0 && byNumber.TryGetValue(n, out var id) && g.FavoriteEnemyAllowed(h, id)) list.Add(id);
        }
        return list;
    }

    /// <summary>009c4710's call of 009c3930: the chosen list goes through the command the guild screen sends.</summary>
    static void ChooseFavoriteEnemies(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, HeroState h, TownState t)
    {
        if (AvengerChoice(g, st, diff, h, t) is { } list)
            Send(g, new SetFavoriteEnemiesCmd(h.Id, list) { Player = h.Owner });
    }
}
