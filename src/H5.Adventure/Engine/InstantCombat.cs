using H5.Adventure.AI;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;
using H5.Core.Numerics;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Engine;

/// <summary>What the instant resolution decided (sides as ours: 0 attacker, 1 defender).</summary>
public readonly record struct InstantCombatResult(long AttackerPower, long DefenderPower, int Winner, bool Draw, double Share, bool Unseen, bool LoserFlees);

/// <summary>
/// A fight nobody plays (exe FUN_00b3ab50 → FUN_00b3a4d0, called by the fight command 00432d30 right after the combat
/// is created): in a simulation (world vf 0x138) always, otherwise when no side's player is a person (FUN_00af1d50:
/// a side whose player exists and is not a computer, player vf 0x18c, keeps the combat). A human's quick combat is
/// NOT this: it plays the battle (CQuickCombat 00c1fc40, <see cref="QuickCombat"/>).
///   powers (FUN_00b3a260): the AI army sum FUN_004ea5c0 (<see cref="OriginalAdventureAI.AiArmyPower"/>) of each side's
///     adventure army with its hero — in a town fight (combat vf 0x50 = 00af7e90, town type ≠ TOWN_NO_TYPE) the
///     attacker (combat vf 0x84(1)) in mode 1 (flyers × SiegeFlyerCoef), the defender (vf 0x84(0)) in mode 2 (shooters ×
///     SiegeShootersCoef); the war machine list is empty in all three branches (hero army, town garrison, plain stacks);
///   |chop(A − D)| ≤ 1.0 (00b3a5a1..00b3a5b6) is a draw: both armies are wiped (army vf 0x124 = 004d9710) and the
///     combat finishes with no loser named — 00af6680 takes FUN_00af2380's winner: the attacker (+0x8c), or the
///     defender when only the attacker counts as defeated (004d99b0: a hero with Guardian Angel, skill 0x4e, is not);
///   else the stronger wins; its share s = FUN_00bc3f90(winner, loser), the loss quartered ("survive cheat",
///     FUN_00b397b0) when the attacker wins and no person sees the defender's place (FUN_0098dbf0);
///   the winner's stacks (FUN_00b39870, army vf 0x64 = the units alive and placement state ≠ 1) each take
///     trunc(chop(total health · chop(1 − s))) damage (unit vf 0x1dc = 008a4190, FILD · FMUL double · FISTP chopped)
///     through the raw damage handler (vf 0x1f4 = 008a6e20: count = ceil(health left / creature health));
///   the winner's hero, when his book has a spell (vf 0x248), keeps trunc(chop(mana · s)) mana (FUN_00b397f0);
///   the loser's army is wiped (vf 0x124) and CFinishCombat (0054e850 → 00af6680) names it: result 2 (flight) when it
///     has a player (004e9280) and CanRetreat(0, 0) (army vf 0xf0 = 004d9e20) allows, else result 1.
/// Everything after that (experience, kills, necromancy, loot, death or flight, captures) is the ordinary finish
/// (<see cref="Adventure"/>'s ResolveBattleCmd).
/// Not kept: the AI debug log lines ("fight win (%.2f vs %.2f), %.1f%% lost%s", "fight lose", "fight draw",
/// "attack and lose!", "receives fake combat auto damage").
/// GAP-details: combat +0x170 (FUN_00af2380's first choice of a draw's winner) is not identified and taken as unset in
/// a combat nobody played; the army's +100 flag (vf 0xbc: 004d99b0 / combat vf 0xb8, CanRetreat reason 7) likewise.
/// The loser's war machines die with the wipe and the winner's survive; the finish (004dc920) takes the dead ones from
/// the hero unless a skill keeps them (<c>ArmyOutcome.LostMachines</c>).
/// </summary>
public static class InstantCombat
{
    /// <summary>FUN_00af1d50 negated: no side of the pending battle belongs to a person.</summary>
    public static bool Applies(Adventure g) => g.S.Battle != null && !QuickCombat.HumanSides(g).Any(h => h);

    /// <summary>
    /// 00b3a5a1..00b3a6b6: a draw when |chop(A − D)| ≤ 1.0, else the larger power wins (0 attacker, 1 defender). A draw's
    /// winner is FUN_00af2380's: the attacker unless he alone counts as defeated (the defender's hero has Guardian
    /// Angel and the attacker's has not).
    /// </summary>
    public static (int Winner, bool Draw) Decide(long attacker, long defender, bool attackerAngel = false, bool defenderAngel = false)
    {
        float d = X87.Chop((double)attacker - (double)defender);
        if (Math.Abs(d) <= 1f) return (defenderAngel && !attackerAngel ? 1 : 0, true);
        return ((double)attacker > (double)defender ? 0 : 1, false);
    }

    /// <summary>The winner's loss share chop(1.0 − s) (00b3a982..00b3a988: FLD 1.0, FSUB double).</summary>
    public static double Loss(double share) => X87.Chop(1.0 - share);

    /// <summary>
    /// One winner stack after the fake damage (FUN_00b39870 + the raw damage handler 008a6e20): damage =
    /// trunc(chop(total · loss)) with total = (count − 1) · health + top health; the stack keeps
    /// ceil(health left / health) creatures, the last with the remainder.
    /// </summary>
    public static (int Count, int TopHealth) AfterDamage(int count, int health, int topHealth, double loss)
    {
        if (count <= 0) return (0, 0);
        health = Math.Max(1, health);
        int total = (count - 1) * health + topHealth;
        int left = total - (int)(long)X87.Mul(total, loss);
        if (left <= 0) return (0, 0);
        int n = (left + health - 1) / health;
        return (n, left - (n - 1) * health);
    }

    /// <summary>FUN_00b397f0: a hero whose book holds a spell keeps trunc(chop(mana · share)); another keeps his mana.</summary>
    public static int ManaLeft(int mana, double share, bool hasSpells) => hasSpells ? (int)(long)X87.Mul(mana, share) : mana;

    public static ResolveBattleCmd Resolve(Adventure game, ulong seed) => Resolve(game, seed, out _);

    /// <summary>The pending battle settled without a screen: by the formula when no side is a person, else a quick combat.</summary>
    public static ResolveBattleCmd ResolveUnattended(Adventure game, ulong seed, IBattleAI? ai = null) =>
        Applies(game) ? Resolve(game, seed) : QuickCombat.Resolve(game, seed, ai);

    /// <summary>The pending battle's result by the formula, as the command the finish applies.</summary>
    public static ResolveBattleCmd Resolve(Adventure game, ulong seed, out InstantCombatResult result)
    {
        var pb = game.S.Battle ?? throw new InvalidOperationException("no pending battle");
        var att = game.S.Hero(pb.AttackerHero)!;
        var defHero = pb.MirrorOfAttacker ? att : game.BattleDefenderHero(pb);
        var st = game.AiStats;
        var diff = st.Difficulty[Math.Clamp(game.S.Difficulty, 0, 3)];
        bool town = pb.VirtualTown != null || (pb.DefenderObject >= 0 && game.S.Town(pb.DefenderObject) != null);
        IEnumerable<Stack> defStacks = pb.MirrorOfAttacker ? att.Army.Live() : pb.DefenderArmy;
        long a = OriginalAdventureAI.AiArmyPower(game, st, diff, att.Army.Live(), att, town ? 1 : 0);
        long d = OriginalAdventureAI.AiArmyPower(game, st, diff, defStacks, defHero, town ? 2 : 0);
        const string angel = "HERO_SKILL_GUARDIAN_ANGEL";
        var (winner, draw) = Decide(a, d, att.Perks.Contains(angel), defHero != null && defHero.Perks.Contains(angel));

        // The combat exists when the exe decides (00432d30 creates it first): its stacks carry the identities the
        // finish writes back and the health the damage is taken from.
        var state = game.CreatePendingBattle(seed, simulated: true);
        _ = new Battle(game.Core, state);
        static bool Real(Unit u) => u.Kind == UnitKind.Creature && !u.Summoned && !u.IsClone;
        // The wipe (army vf 0x124 = 004d9710) kills every living unit of the army's list +0x28 — its war machines too,
        // which the finish (004dc920) then takes from the hero unless a perk keeps them.
        // The killed-creature lists (army +0x44, 004db020): both the wipe (00a61530 → the damage pipeline 00a613c0) and
        // the winner's fake damage (008a6e20) go through the creature damage routine, which adds the killed at 008a775a.
        // The units are taken in the army list's order — 004dc0d0 creates them from the last placement record to the
        // first (Battle.CtorDraws) — so a list holds its creatures from the last army slot to the first.
        var kills = state.Kills ??= new[] { new List<KillRecord>(), new List<KillRecord>() };
        void Tally(Unit u, int n)
        {
            if (n <= 0 || u.Kind != UnitKind.Creature) return;
            var list = kills[u.Side];
            int i = list.FindIndex(k => k.Creature == u.CreatureId && k.Copy == u.CopyFlag);
            if (i < 0) list.Add(new KillRecord { Creature = u.CreatureId, Count = n, Copy = u.CopyFlag });
            else list[i].Count += n;
        }
        void Wipe(int side)
        {
            foreach (var u in Enumerable.Reverse(state.Units))
                if (u.Side == side && (Real(u) || u.IsWarMachine && !u.Summoned))
                {
                    if (!u.Removed) Tally(u, u.Count);
                    u.Count = 0; u.TopHealth = 0;
                }
        }

        double share = 1.0;
        bool unseen = false, flees = false;
        int[] mana = state.Heroes.Select(h => h.Mana).ToArray();
        if (draw) { Wipe(0); Wipe(1); }
        else
        {
            int loser = 1 - winner;
            // 00b397b0: only an attacker's win is tested, at the defending army's place (army vf 0x2c → vf 0x1c → vf 0xa4).
            if (winner == 0) unseen = DefenderPlace(game, pb) is { } place && OriginalAdventureAI.UnseenByHumans(game, place);
            share = winner == 0 ? OriginalAdventureAI.Survival(a, d, unseen) : OriginalAdventureAI.Survival(d, a, false);
            double loss = Loss(share);
            foreach (var u in Enumerable.Reverse(state.Units))
            {
                if (u.Side != winner || !Real(u) || u.Count <= 0 || u.Removed) continue;
                int had = u.Count;
                (u.Count, u.TopHealth) = AfterDamage(u.Count, u.MaxHealthCache, u.TopHealth, loss);
                Tally(u, had - u.Count);
            }
            var wh = state.Heroes[winner];
            if (wh.Present) mana[winner] = ManaLeft(wh.Mana, share, wh.Spells.Count > 0 || wh.Book is { Count: > 0 });
            Wipe(loser);
            // 00b3a9be..00b3a9e0: the loser's player (army vf 4) and CanRetreat(0, 0) (004d9e20: a hero, not the army
            // defending a town, no Shackles of War on either hero, a town with a tavern).
            flees = state.Heroes[loser].Present && game.BattleSideOwner(pb, loser) >= 0 && !(town && loser == 1)
                && !state.Heroes.Any(h => h.Present && h.Artifacts.Contains("SHACKLES_OF_WAR")) && !state.NoTavernTown[loser];
        }
        result = new InstantCombatResult(a, d, winner, draw, share, unseen, flees);

        List<ArmySlot> Survivors(int side) => TacticsArrangement.Survivors(state, side).Where(s => s.Count > 0).ToList();
        return new ResolveBattleCmd(winner, Survivors(0), Survivors(1), AttackerFled: flees && winner == 1)
        {
            Player = game.Current.Index, HeroMana = mana, Kills = kills, EndReason = flees ? "fled" : "army destroyed",
            // A draw wipes both armies: the winner is defeated too (CCombat +0xf5) unless his hero has Guardian Angel (004d99b0).
            WinnerDefeated = draw && !(winner == 0 ? att.Perks.Contains(angel) : defHero != null && defHero.Perks.Contains(angel)),
            AttackerOutcome = TacticsArrangement.Outcome(state, 0), DefenderOutcome = TacticsArrangement.Outcome(state, 1),
        };
    }

    /// <summary>
    /// The map place of the defending army (army vf 0x2c = 004d8f80: its object, else its hero's): the attacked town or
    /// object, else the defending hero; null for a side on no map cell (a virtual town).
    /// </summary>
    static Tile? DefenderPlace(Adventure game, PendingBattle pb)
    {
        if (pb.VirtualTown != null) return null;
        if (pb.DefenderObject >= 0) return game.Map.Objects[pb.DefenderObject].Pos;
        if (pb.DefenderHero >= 0 && game.S.Hero(pb.DefenderHero) is { } h) return h.Pos;
        return pb.Where;
    }
}
