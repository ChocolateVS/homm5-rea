namespace H5.Combat;

public sealed partial class Battle
{
    /// <summary>
    /// Ghost Mode possession, rolled at every turn start of a creature stack (008a6c40: +0xe4 = 008a19e0()). Only a stack
    /// whose army holder is a map monster has an enchant interface (army vf 0x30 = 004d9000: holder vf 0x1c → vf 0x74), so
    /// only the neutral defenders (<see cref="BattleState.GhostPossess"/>, side 1) roll. CREATURE_GHOST (0x22, 0044d490) is
    /// immune. 0044db60 (enchant vf 0x44, the combat RNG = combat vf 0xc): for each active enchanter of the possessing
    /// player in list order, the creature rolls (1 + 2·upgraded + tier) d4 (008c0540: Σ RNG vf 0xc(1, 4)), then the ghost
    /// Possess d4; the first creature sum strictly below the ghost's possesses the stack for this activation. A stack that
    /// fails loses an earlier possession. A Ghost Mode game gives every map monster an enchant interface (004ef500:
    /// 0044f4c0 only when world vf 0xd4), so each activation of such a stack logs (unless simulated, combat vf 0x108):
    /// COMBAT_LOG_GHOST_IMMUNE_TO_POSSESS (00c9ac10, text 0) for CREATURE_GHOST, else COMBAT_LOG_GHOST_POSSESS_CREATURE
    /// (00c9acc0, text 0 possessed / 1 not, 00c9a1b0), source = the stack — also when no ghost possesses it (empty levels).
    /// </summary>
    internal void PossessionRoll(Unit u)
    {
        if (S.GhostPossess is not { } levels || u.Side != 1 || u.Kind != UnitKind.Creature || u.IsWarMachine || u.IsObject) return;
        u.Possessed = false;
        if (u.CreatureId == "CREATURE_GHOST") { if (!S.Simulated) Emit(new GhostPossession(u.Id, true, false)); return; }
        Db.Creatures.TryGetValue(u.CreatureId, out var def);
        int resistDice = def == null ? 1 : 1 + (def.Upgrade ? 2 : 0) + def.Tier;
        foreach (int level in levels)
        {
            int resist = Dice(resistDice, 4);
            int possess = Dice(level, 4);
            if (resist < possess) { u.Possessed = true; break; }
        }
        if (!S.Simulated) Emit(new GhostPossession(u.Id, false, u.Possessed));
    }

    /// <summary>008c0540: the sum of <paramref name="n"/> rolls of the combat RNG's Range(1, sides).</summary>
    int Dice(int n, int sides)
    {
        int sum = 0;
        for (int i = 0; i < n; i++) sum += S.Rng.Range(1, sides);
        return sum;
    }
}
