using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// The player's daily income per source: the exe's player record (CPlayer +0x230, vf 0xf0 / vf 0xf4, 0x3d8 bytes, 35
/// resource sets of 0x1c bytes and two flag bytes), cleared by 005b1c30 and filled by 0098ef10 through the third
/// argument of every income function (hero vf 0x14c 00b4e100; IAdvMapFlagged slot 0x18: town 00cd43f0 / 00cd31b0,
/// mine 00b08b20, abandoned mine 008b54a0, Dwarven Warren 00457940); 004519e0 then sums the heroes' sets (+0x00),
/// the mines' (+0x8c) and the towns' (+0x18c). Every part is recorded with its moon factor and the ghost multiplier
/// (1 − n), before the festival halving (009d0e90 works on the object's purse only) and the clamp (009d0770, the
/// paid total only). Read by the resource tooltip (00671fa0).
/// </summary>
public sealed class IncomeSources
{
    /// <summary>Mines by resource (00b08b20: record +0xac … +0x154, one set per mine kind; the tooltip's "mines" line,
    /// +0x8c − abandoned − warrens).</summary>
    public readonly Purse Mines = new();
    /// <summary>Abandoned mines (008b54a0 → +0x170).</summary>
    public readonly Purse AbandonedMines = new();
    /// <summary>Dwarven Warrens (00457940 → +0x3a0).</summary>
    public readonly Purse DwarvenWarrens = new();
    /// <summary>The grail building (00cd4577: 5000 gold → +0x1a8).</summary>
    public readonly Purse Grail = new();
    /// <summary>Town hall gold (00cd4483 → +0x1c4: 500 / 1000 / 2000 / 2000 by hall level).</summary>
    public readonly Purse TownHalls = new();
    /// <summary>Town specialisation gold (00cd44db → +0x1e0: 0x19 500, 0x22 250).</summary>
    public readonly Purse TownBonuses = new();
    /// <summary>Resource silos (00cd31b0: the silo purse → +0x1fc, the extra ore / wood → +0x218).</summary>
    public readonly Purse ResourceSilos = new();
    /// <summary>The Capitol's second 2000 gold (00cd4489 → +0x234).</summary>
    public readonly Purse Capitol = new();
    /// <summary>Taxpayers: heroes' armies (00b4e100 → +0x70) and town garrisons (00cd461d → +0x250).</summary>
    public readonly Purse Peasants = new();
    /// <summary>Trade guilds (00cd455d → +0x26c).</summary>
    public readonly Purse TradeGuilds = new();
    /// <summary>Treasure caves (town ability 0x18, 00cd4648 → +0x288).</summary>
    public readonly Purse TreasureCaves = new();
    /// <summary>Artifacts (00b4e100: sacks / bags of gold, Horn of Plenty → +0x54).</summary>
    public readonly Purse Artifacts = new();
    /// <summary>Abilities (00b4e100: HERO_SPEC_SUZERAIN → +0x1c, Estates → +0x38).</summary>
    public readonly Purse Abilities = new();

    /// <summary>The tooltip's total_income (00672621..0067266c): heroes (+0x00) + towns (+0x18c) + mines (+0x8c), i.e.
    /// every recorded part (004519e0).</summary>
    public Purse Total
    {
        get
        {
            var t = new Purse();
            foreach (var s in new[] { Mines, AbandonedMines, DwarvenWarrens, Grail, TownHalls, TownBonuses, ResourceSilos, Capitol,
                                       Peasants, TradeGuilds, TreasureCaves, Artifacts, Abilities })
                for (int i = 0; i < 7; i++) t[i] += s[i];
            return t;
        }
    }
}
