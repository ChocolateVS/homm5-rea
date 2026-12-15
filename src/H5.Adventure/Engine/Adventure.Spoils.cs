using H5.Adventure.State;
using H5.Combat;
using H5.Core.Numerics;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Engine;

// Spoils of War after a won battle, H5_Game.exe FUN_00af4010 — the third of the winner's rewards 00af5b80 (No Rest for
// the Wicked 00af38b0, necromancy 00af5460, this, the kill counters 00af2740; battle end 00af6680, only when the winning
// side has a hero).
public sealed partial class Adventure
{
    /// <summary>
    /// The losing army's killed-creature list for the winner's rewards (exe army vf 0x11c, <see cref="BattleState.Kills"/>):
    /// the battle's own list when the result carries it, else — a result given per creature only, the instant combat —
    /// each creature's start count minus its survivors, none flagged.
    /// </summary>
    static List<KillRecord> KillList(List<KillRecord>[]? kills, int loserSide, IEnumerable<(string Creature, int Killed)> fallback) =>
        kills != null && loserSide < kills.Length && kills[loserSide] != null ? kills[loserSide]
            : fallback.Where(k => k.Killed > 0).Select(k => new KillRecord { Creature = k.Creature, Count = k.Killed }).ToList();

    /// <summary>
    /// FUN_00af4010: a winner with HERO_SKILL_SPOILS_OF_WAR (hero vf 0x290(0x81)) or the Courtier specialisation (vf
    /// 0x294(0x3b)). Over every entry of the loser's killed list (flagged copies included — no flag test, unlike
    /// necromancy 00c26be0): total += count · the creature's gold cost (record +0xac, [6]); each of the six other
    /// resources the creature costs (> 0) joins the choice list once, in that order; an empty list becomes all six.
    /// Battle RNG (CCombat vf 0xc): money = trunc(vf 8(0.5f, 1.0f) · total · 0.02f (00e43ff0)) (FIMUL, FMUL, FISTP under
    /// OR AH,0xc); the resource = list[vf 0x10(n)]; unit = 125 for wood / ore (ids 0, 1), else 250; amount =
    /// vf 0x10(money / unit + 1); gold = money − amount · unit. The winner's player (side vf 4) gets both (vf 0xd8 →
    /// 009d0a60 → vf 0xdc) and the hero's object shows them (009c91c0). Ours draws from the adventure RNG in the
    /// same order (the battle's stream is not the exe's either). Returns the seven amounts, null when nothing is rolled.
    /// </summary>
    public int[]? SpoilsOfWar(HeroState h, List<KillRecord> killed)
    {
        if (!h.Perks.Contains("HERO_SKILL_SPOILS_OF_WAR") && h.Specialization != "HERO_SPEC_COURTIER") return null;
        int total = 0;
        var choice = new List<int>();
        foreach (var k in killed)
        {
            if (!Core.Creatures.TryGetValue(k.Creature, out var cd)) continue;
            var c = cd.Cost;
            int[] cost = { c.Wood, c.Ore, c.Mercury, c.Crystal, c.Sulfur, c.Gem };
            total = unchecked(total + k.Count * c.Gold);
            for (int r = 0; r < 6; r++)
                if (cost[r] > 0 && !choice.Contains(r)) choice.Add(r);
        }
        if (choice.Count == 0) choice.AddRange(new[] { 0, 1, 2, 3, 4, 5 });
        int money = (int)X87.Mul(X87.Mul(S.Rng.RangeX87(0.5f, 1.0f), total), 0.02f);
        int res = choice[S.Rng.Next(choice.Count)];
        int unit = res is 0 or 1 ? 125 : 250;
        int amount = S.Rng.Next(money / unit + 1);
        var gain = new int[7];
        gain[res] = amount;
        gain[Purse.Gold] = money - amount * unit;
        if (PlayerByIndex(h.Owner) is { } p)
        {
            for (int r = 0; r < 7; r++) p.Purse[r] += gain[r];
            if (gain.Any(g => g != 0)) Emit(new ResourcesChanged(p.Index, gain, p.Purse.R.ToArray()));
        }
        return gain;
    }
}
