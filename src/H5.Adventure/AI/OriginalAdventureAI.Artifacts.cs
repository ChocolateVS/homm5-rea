using H5.Core.Numerics;
using System.Reflection;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.AI;

// The AI's artifact equip / exchange (exe FUN_00bc4a80 with the trial FUN_00bc4790 and the move FUN_00bc4150), run by
// the meeting transfer FUN_00c5ad90 after the army and war machines.
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// FUN_00bc4a80(world, h, o): <paramref name="h"/> takes the artifact moves that raise its estimate (FUN_004eb050).
    /// Each move is a CSwapMoveArtifactCmd with the swap flag (00624c50: source hero, target hero h, source slot, target
    /// slot, +0x1c = 1), tried on the world's state saver (world vf 0x98: vf 0 save, vf 8 restore; the trial executes the
    /// command at once, 00b0f550) and measured as estimate(h) after − before (double; best kept on a strictly larger gain,
    /// starting at 0.0 = DAT_00e0be18); the best one of a round is then sent for real (00bc4150).
    /// Part 1, ten rounds, round d = paper-doll position d (Helm … Additional): the artifacts of h's bag rows (hero vf 0x78,
    /// row by row, entry by entry), then of o's paper doll (vf 0x74, positions 0..9) and o's bag rows, are tried at d when
    /// their slot type is d's (FUN_00ca63f0 == FUN_00b4b5d0(d)); the artifact at d goes back to the source slot.
    /// Part 2 (with o only): for every entry of h's bag rows (row by row, the row's length re-read each step) o's paper
    /// doll and bag are tried at that entry (no type test).
    /// Called for the two heroes of a meeting, then the first alone (FUN_00c5ad90 tail: (a, b), (b, a), (a, none)).
    /// <paramref name="real"/>: the chosen moves go through commands (else straight into the state: a simulation).
    /// </summary>
    /// <summary>
    /// A computer player's hero that took a defeated hero's artifacts (hero vf 0x1a0 = 00b4d290 → FUN_00bc4a80(world,
    /// hero, 0)) rearranges them. The exe does it inside the battle's finish; ours when this player's AI next runs (after
    /// its own battle's step, or at its turn start for a battle it won as the defender).
    /// </summary>
    void RearrangeLootedArtifacts(Engine.Adventure g, AdventureAiStats st, int me)
    {
        if (g.AiArtifactRearrange.Count == 0) return;
        foreach (int id in g.AiArtifactRearrange.ToList())
            if (g.S.Hero(id) is { } h && h.Owner == me)
            {
                g.AiArtifactRearrange.Remove(id);
                if (h.Alive) ExchangeArtifacts(g, st, h, null, real: true);
            }
    }

    public void ExchangeArtifacts(Engine.Adventure g, AdventureAiStats st, HeroState h, HeroState? o, bool real)
    {
        if (!h.Alive) return;
        for (int d = 0; d < 10; d++)
        {
            var best = new ArtifactTrial(h);
            for (int row = 0; row < h.Bag.Count; row++) TryArtifacts(g, st, best, h, h, row, d);
            if (o != null)
            {
                TryArtifacts(g, st, best, h, o, -1, d);
                for (int row = 0; row < o.Bag.Count; row++) TryArtifacts(g, st, best, h, o, row, d);
            }
            ApplyArtifactMove(g, best, real);
        }
        if (o == null) return;
        for (int row = 0; row < h.Bag.Count; row++)
            for (int col = 0; row < h.Bag.Count && col < h.Bag[row].Count; col++)
            {
                int dest = Engine.Adventure.BagSlot(row, col);
                var best = new ArtifactTrial(h);
                TryArtifacts(g, st, best, h, o, -1, dest);
                for (int r = 0; r < o.Bag.Count; r++) TryArtifacts(g, st, best, h, o, r, dest);
                ApplyArtifactMove(g, best, real);
            }
    }

    /// <summary>The best move of a round (the record FUN_00bc5370 fills: target, target slot, source, source slot, gain).</summary>
    sealed class ArtifactTrial(HeroState target)
    {
        public readonly HeroState Target = target;
        public double Base = double.NaN;
        public HeroState? Source;
        public int From, To;
        public double Gain;   // DAT_00e0be18 = 0.0
    }

    /// <summary>
    /// FUN_00bc4790: the artifacts of <paramref name="src"/>'s bag row <paramref name="row"/> (−1: its paper doll, hero vf
    /// 0x74 copied first) each tried at <paramref name="dest"/> of the target; empty entries are skipped; a paper-doll
    /// target (dest &lt; 1024) takes only an artifact of its slot type.
    /// </summary>
    void TryArtifacts(Engine.Adventure g, AdventureAiStats st, ArtifactTrial t, HeroState target, HeroState src, int row, int dest)
    {
        List<string?> list;
        if (row == -1) { list = new List<string?>(10); for (int i = 0; i < 10; i++) list.Add(g.DollAt(src, i)); }
        else if (row < src.Bag.Count) list = src.Bag[row].ToList();
        else return;
        if (double.IsNaN(t.Base)) t.Base = HeroEstimate(g, st, target);
        for (int j = 0; j < list.Count; j++)
        {
            if (list[j] is not { } art) continue;
            if (dest < 1024 && g.ArtifactSlotType(art) != Engine.Adventure.DollSlotTypes[dest]) continue;
            int from = (row + 1) * 1024 + j;
            var saveT = HeroSnapshot(target);
            var saveS = src == target ? null : HeroSnapshot(src);
            if (g.SwapMoveArtifactCore(src, target, from, dest, swap: true).Error == null)
            {
                g.SyncArtifactInstances(src);
                if (src != target) g.SyncArtifactInstances(target);
            }
            double gain = X87.AddExact(HeroEstimate(g, st, target), -t.Base);   // 00bc49dc: FILD qword, FSUB — chopped
            HeroRestore(target, saveT);
            if (saveS != null) HeroRestore(src, saveS);
            if (t.Gain < gain) { t.Gain = gain; t.Source = src; t.From = from; t.To = dest; }
        }
    }

    /// <summary>FUN_00bc4150: the round's best move for real (a command), or into the simulated state.</summary>
    void ApplyArtifactMove(Engine.Adventure g, ArtifactTrial t, bool real)
    {
        if (t.Source is not { Alive: true } s || !t.Target.Alive) return;
        if (real)
            Send(g, new SwapMoveArtifactCmd(s.Id, t.Target.Id, t.From, t.To, Swap: true) { Player = g.Current.Index, ByAi = true });
        else if (g.SwapMoveArtifactCore(s, t.Target, t.From, t.To, swap: true).Error == null)
        {
            g.SyncArtifactInstances(s);
            if (s != t.Target) g.SyncArtifactInstances(t.Target);
        }
    }

    static FieldInfo[]? _heroFields;

    /// <summary>The world's state saver for one trial (vf 0 / vf 8): a deep copy of the hero, put back field by field.</summary>
    static HeroState HeroSnapshot(HeroState h) => (HeroState)StateCopy.Copy(h)!;

    static void HeroRestore(HeroState live, HeroState snap)
    {
        _heroFields ??= typeof(HeroState).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        foreach (var f in _heroFields) f.SetValue(live, f.GetValue(snap));
    }
}
