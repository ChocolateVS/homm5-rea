using H5.Core.Numerics;
using H5.Adventure.Engine;
using H5.Adventure.State;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.AI;

// Hero-to-hero army exchange of the AI (exe FUN_00c5ad90 with the greedy merge FUN_00cde140 / FUN_00cdd180, the war
// machine hand-over FUN_00c5acb0 and the role update FUN_00c5ab30) and the supplier test FUN_00c5af30 built on it.
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// Transfer rule DAT_00f7a6f0[role(a) · 4 + role(b)] (roles 0 free, 1 commander, 2 collector, 3 supplier):
    /// 1 a takes; 2 b takes; 3 b takes when attr(a) &lt; attr(b), else a; 4 a takes unless attr(a) &lt; attr(b) (then
    /// nothing); 5 nothing when attr(b) &lt; attr(a), else b takes; 6 a takes only when b's partner is a; 7 b takes only
    /// when a's partner is b; 0 nothing. attr = the hero attribute value (FUN_004e9f60).
    /// </summary>
    static readonly int[] TransferRule = { 3, 5, 2, 2, 4, 0, 6, 6, 1, 7, 0, 0, 1, 7, 0, 0 };

    static int RoleNumber(HeroRole r) => r switch { HeroRole.Commander => 1, HeroRole.Collector => 2, HeroRole.Supplier => 3, _ => 0 };

    static HeroRole RoleOf(HeroState h) => h.AiRole == 0 ? HeroRole.Freelancer : (HeroRole)h.AiRole;

    /// <summary>A hero's remembered role (hero vf 0x2bc).</summary>
    public static HeroRole Role(HeroState hero) => RoleOf(hero);

    /// <summary>Sets a hero's remembered role and partner (hero vf 0x2c4), as the role phase does.</summary>
    public static void SetRole(HeroState hero, HeroRole role, int partner = -1)
    {
        hero.AiRole = (int)role;
        hero.AiPartner = partner >= 0 ? partner : -1;
    }

    /// <summary>FUN_00c5ad90: who takes from whom between two own heroes (null = no exchange).</summary>
    public (HeroState Taker, HeroState Giver)? TransferSides(Engine.Adventure g, AdventureAiStats st, HeroState a, HeroState b)
    {
        if (a.Id == b.Id) return null;
        int rule = TransferRule[RoleNumber(RoleOf(a)) * 4 + RoleNumber(RoleOf(b))];
        long A() => HeroAttributeValue(g, st, a);
        long B() => HeroAttributeValue(g, st, b);
        return rule switch
        {
            1 => (a, b),
            2 => (b, a),
            3 => A() < B() ? (b, a) : (a, b),
            4 => A() < B() ? null : (a, b),
            5 => B() < A() ? null : (b, a),
            6 => b.AiPartner == a.Id ? (a, b) : null,
            7 => a.AiPartner == b.Id ? (b, a) : null,
            _ => null,
        };
    }

    /// <summary>
    /// One side of FUN_00cde140: an army with its hero (the hero's army, vf 0x48) or a heroless army (a town garrison;
    /// the hero argument is null). The estimate of a side is the hero's (FUN_004eb050), or without a hero the army value
    /// FUN_004eaaa0 with the player (0x00cde20e..0x00cde22a).
    /// </summary>
    public readonly record struct ArmySide(HeroState? Hero, TownState? Town)
    {
        public Stack?[] Army => Hero?.Army ?? Town!.Garrison;
        public int HeroId => Hero?.Id ?? -1;
        public int TownId => Hero == null ? Town!.Object : -1;
        public static implicit operator ArmySide(HeroState h) => new(h, null);
        public static ArmySide Of(TownState t) => new(null, t);
    }

    long SideEstimate(Engine.Adventure g, AdventureAiStats st, ArmySide s) =>
        s.Hero != null ? HeroEstimate(g, st, s.Hero) : ArmyValue(g, st, s.Army, null);

    /// <summary>
    /// FUN_00cde140(world, taker army, taker hero, giver army, giver hero, summon = 0): first the offload FUN_00cdcfd0;
    /// then repeat — V0 = the taker's estimate (<see cref="SideEstimate"/>); every giver stack is tried (FUN_00cdd180,
    /// slot by FUN_00cdacd0 — see <see cref="PlanMove"/>) and undone; the stack with the largest gain V1 − V0 &gt; 0
    /// (strict, the first on ties) is moved for good; stop when none gains; last the taker's arrangement FUN_00cddfd0.
    /// <paramref name="real"/>: through commands (else directly, on a simulation). Callers: the hero meeting
    /// 00c5ad90 (hero to hero), the town stay 009c4710 (a hero takes from the garrison army; a supplier gives its army
    /// to the garrison).
    /// <paramref name="summonTown"/> ≥ 0: the summon flag (00cdf570 → 00cde140(…, 1)) with the town of the summon: the
    /// giver is that town's side, each move's count is cut to what the taker's mana pays (00cdd180, see
    /// <see cref="PlanMove(Engine.Adventure, AdventureAiStats, ArmySide, ArmySide, int, bool)"/>), a displacing move keeps
    /// the town's stack and drops the displaced one (<see cref="ApplyMove"/>), the real moves are
    /// <see cref="SummonCreaturesCmd.ByAi"/> commands (the armies are apart), and once any move was made the taker pays
    /// the summon's move cost (0x00cde459..0x00cde481, unclamped).
    /// </summary>
    void GreedyMerge(Engine.Adventure g, AdventureAiStats st, ArmySide taker, ArmySide giver, bool real, int summonTown = -1)
    {
        bool summon = summonTown >= 0;
        Offload(g, st, taker, giver, real, summonTown);
        bool moved = false;
        for (int round = 0; round < 64; round++)
        {
            double v0 = SideEstimate(g, st, taker);
            int best = -1;
            double bestD = 0.0;
            for (int i = 0; i < Army.Slots; i++)
            {
                if (PlanMove(g, st, taker, giver, i, summon) is not { } m) continue;
                var saveT = Snapshot(taker.Army);
                var saveG = Snapshot(giver.Army);
                ApplyMove(taker.Army, giver.Army, i, m, summon);
                double d = X87.AddExact(SideEstimate(g, st, taker), -v0);   // 00cde2e4: FILD qword, FSUB — chopped
                Restore(taker.Army, saveT);
                Restore(giver.Army, saveG);
                if (bestD < d) { bestD = d; best = i; }
            }
            if (best < 0 || PlanMove(g, st, taker, giver, best, summon) is not { } bm) break;
            int player = g.Current.Index;   // the acting computer player: 00c5ad90 also takes an allied visitor (004f50e0)
            moved = true;   // 0x00cde44f: after the real 00cdd180, whatever it returned
            if (!real) ApplyMove(taker.Army, giver.Army, best, bm, summon);
            else if (summon)
            {
                if (!Send(g, new SummonCreaturesCmd(taker.HeroId, summonTown, best, bm.To, bm.Count, false) { ByAi = true, Player = player }).Ok) break;
            }
            else if (!(bm.Swap
                ? Send(g, new SwapStacksCmd(giver.HeroId, giver.TownId, best, taker.HeroId, taker.TownId, bm.To) { Player = player })
                : Send(g, new TransferStackCmd(giver.HeroId, giver.TownId, best, taker.HeroId, taker.TownId, bm.To, bm.Count) { Player = player })).Ok) break;
        }
        if (summon && moved && taker.Hero is { } th)
        {
            if (!real) th.MovePoints -= g.SummonMoveCost(th);
            else Send(g, new SummonCreaturesCmd(th.Id, summonTown, -1, -1, 0, true) { ByAi = true, Player = th.Owner });
        }
        Arrange(g, taker, real);
    }

    /// <summary>A planned move of one giver stack: the taker slot, the count, and whether it displaces another creature.</summary>
    public readonly record struct MovePlan(int To, int Count, bool Swap);

    /// <summary>
    /// FUN_00cdd180 with the slot of FUN_00cdacd0 for one giver slot: the taker's slot of that creature (FUN_0045b0e0);
    /// else, while the taker has fewer than 6 stacks, its first free slot (FUN_0045a290); else FUN_00cdab70 (so the
    /// seventh slot is never filled this way). An empty or same-creature slot takes the whole stack, or all but one
    /// creature when the giver hero has at most one stack (0 → no move); a slot of another creature (FUN_00cdab70) takes
    /// the whole stack and the displaced stack goes into the giver's slot (giver army vf 0x10).
    /// </summary>
    public static MovePlan? PlanMove(Engine.Adventure g, AdventureAiStats st, HeroState taker, HeroState giver, int from) =>
        PlanMove(g, st, (ArmySide)taker, (ArmySide)giver, from);

    /// <summary><see cref="PlanMove(Engine.Adventure, AdventureAiStats, HeroState, HeroState, int)"/> for any two sides:
    /// the keep-one rule needs a giver hero (00cdd180: no hero → the whole stack).</summary>
    /// <paramref name="summon"/> (00cdd180's last argument): the count n (whole or keep-one) is lowered while n &gt; 0 and
    /// the taker hero's mana (vf 4) is below the summon's mana for n creatures (00864b30); a displacing move ignores it.
    public static MovePlan? PlanMove(Engine.Adventure g, AdventureAiStats st, ArmySide taker, ArmySide giver, int from, bool summon = false)
    {
        var ta = taker.Army;
        if (giver.Army[from] is not { Count: > 0 } s) return null;
        int to = Array.FindIndex(ta, x => x is { Count: > 0 } && x.Creature == s.Creature);
        if (to < 0 && ta.StackCount() < 6) to = Array.FindIndex(ta, x => x is not { Count: > 0 });
        if (to < 0) to = WeakestSlot(g, st, ta, taker.Hero, IsShooter(g, s));
        if (to < 0) return null;
        if (ta[to] is { Count: > 0 } t && t.Creature != s.Creature) return new MovePlan(to, s.Count, true);
        int n = giver.Hero != null && giver.Army.StackCount() <= 1 ? s.Count - 1 : s.Count;
        if (summon && taker.Hero is { } th)
            while (n > 0 && th.Mana < g.SummonManaCost(th, n)) n--;
        return n > 0 ? new MovePlan(to, n, false) : null;
    }

    /// <summary>Creature record +0x4c &gt; 0 (FUN_004bb150): a shooter.</summary>
    static bool IsShooter(Engine.Adventure g, Stack s) => g.Core.Creatures.TryGetValue(s.Creature, out var c) && c.Shots > 0;

    /// <summary>
    /// FUN_00cdab70(army, incoming is a shooter): the occupied slot with the lowest stack value FUN_004e9b90 (with the
    /// taker hero; strict &lt;, the first on ties); an incoming shooter replaces only shooters when the army has 4 or
    /// more, an incoming non-shooter only non-shooters when the army has exactly one shooter. −1 when none.
    /// </summary>
    public static int WeakestSlot(Engine.Adventure g, AdventureAiStats st, HeroState taker, bool shooter) =>
        WeakestSlot(g, st, taker.Army, taker, shooter);

    static int WeakestSlot(Engine.Adventure g, AdventureAiStats st, Stack?[] army, HeroState? hero, bool shooter)
    {
        int shooters = army.Count(x => x is { Count: > 0 } && IsShooter(g, x));
        bool onlyShooters = shooter && shooters >= 4, keepShooter = !shooter && shooters == 1;
        int best = -1;
        double bestV = 0.0;
        for (int i = 0; i < army.Length; i++)
        {
            if (army[i] is not { Count: > 0 } x) continue;
            if (onlyShooters && !IsShooter(g, x)) continue;
            if (keepShooter && IsShooter(g, x)) continue;
            double v = StackValue(g, st, x, hero);
            if (best == -1 || v < bestV) { best = i; bestV = v; }
        }
        return best;
    }

    static void ApplyMove(Stack?[] taker, Stack?[] giver, int from, MovePlan m, bool summon = false)
    {
        var s = giver[from]!;
        // 00cdd180 with the summon flag: the giver keeps its stack (one object in both armies in the exe), the displaced
        // stack is dropped.
        if (m.Swap && summon) { taker[m.To] = new Stack(s.Creature, s.Count); return; }
        if (m.Swap) { (giver[from], taker[m.To]) = (taker[m.To], s); return; }
        int n = m.Count;
        if (taker[m.To] is { Count: > 0 } t) t.Count += n;
        else if (n == s.Count) { taker[m.To] = s; giver[from] = null; return; }   // the whole stack: the same object (CTransferCreaturesCmd 0042ae70)
        else taker[m.To] = new Stack(s.Creature, n);
        s.Count -= n;
        if (s.Count <= 0) giver[from] = null;
    }

    /// <summary>
    /// FUN_00cdcfd0 (before the merge): only while the giver has fewer than 7 stacks and the taker more than one; V =
    /// the taker's estimate, once; each taker stack in slot order is taken out and the estimate recomputed (only its
    /// low 32 bits are loaded, FILD dword at 0x00cdd102): when V' − V &gt; 0 the stack goes to the giver (army add
    /// vf 0xc(stack, −1), 004ef7e4..004ef881: the giver's slot of that creature, else its first free one) and the scan
    /// goes on while the two counts still allow it (FUN_00cd9c90); else it goes back into its slot.
    /// </summary>
    void Offload(Engine.Adventure g, AdventureAiStats st, ArmySide taker, ArmySide giver, bool real, int summonTown = -1)
    {
        var ta = taker.Army;
        var ga = giver.Army;
        bool Allowed() => ga.StackCount() < 7 && ta.StackCount() > 1;
        if (!Allowed()) return;
        long v = SideEstimate(g, st, taker);
        int player = g.Current.Index;   // the acting computer player: 00c5ad90 also takes an allied visitor (004f50e0)
        for (int i = 0; i < Army.Slots; i++)
        {
            if (ta[i] is not { Count: > 0 } s) continue;
            if (!Allowed()) return;
            ta[i] = null;
            double d = (double)unchecked((int)SideEstimate(g, st, taker)) - (double)v;   // 00cdd102: chopped in the exe; only its sign is used (MATCH)
            ta[i] = s;
            if (!(d > 0.0)) continue;
            int to = Array.FindIndex(ga, x => x is { Count: > 0 } && x.Creature == s.Creature);
            if (to < 0) to = Array.FindIndex(ga, x => x is not { Count: > 0 });
            if (to < 0) return;
            if (!real)
            {
                if (ga[to] is { Count: > 0 } x) x.Count += s.Count; else ga[to] = s;
                ta[i] = null;
            }
            else if (summonTown >= 0
                ? !Send(g, new SummonCreaturesCmd(taker.HeroId, summonTown, i, to, s.Count, false) { ByAi = true, Back = true, Player = player }).Ok
                : !Send(g, new TransferStackCmd(taker.HeroId, taker.TownId, i, giver.HeroId, giver.TownId, to, s.Count) { Player = player }).Ok) return;
            if (!Allowed()) return;
        }
    }

    /// <summary>
    /// FUN_00cddfd0 (the taker's army at the end): every slot is emptied; the shooters (FUN_004bb150), in slot order,
    /// go to slots 0, 2, 4, 6, 1, 3, 5; the other stacks, in slot order, into the first free slots. Returns, per slot,
    /// the old slot index that ends there (−1 empty).
    /// </summary>
    public static int[] Arrangement(Engine.Adventure g, Stack?[] army)
    {
        var target = Enumerable.Repeat(-1, army.Length).ToArray();
        var left = new bool[army.Length];
        int k = 0;
        for (int i = 0; i < army.Length; i++)
        {
            if (army[i] is not { Count: > 0 } s) continue;
            if (!IsShooter(g, s)) { left[i] = true; continue; }
            target[k] = i;
            k += 2;
            if (k > 6) k = 1;
        }
        int j = 0;
        for (int i = 0; i < army.Length; i++)
        {
            if (!left[i]) continue;
            while (target[j] != -1) j++;
            target[j] = i;
        }
        return target;
    }

    /// <summary>Applies <see cref="Arrangement"/> by swaps inside the army (SwapStacksCmd when real).</summary>
    void Arrange(Engine.Adventure g, ArmySide side, bool real)
    {
        var army = side.Army;
        var target = Arrangement(g, army);
        var cur = Enumerable.Range(0, army.Length).ToArray();
        int player = g.Current.Index;
        for (int p = 0; p < target.Length; p++)
        {
            if (target[p] < 0) continue;
            int q = Array.IndexOf(cur, target[p]);
            if (q == p) continue;
            (cur[p], cur[q]) = (cur[q], cur[p]);
            if (!real) (army[p], army[q]) = (army[q], army[p]);
            else if (!Send(g, new SwapStacksCmd(side.HeroId, side.TownId, p, side.HeroId, side.TownId, q) { Player = player, ByAi = true }).Ok) return;
        }
    }

    // The trial's copy keeps the stack ids: the restored army must be the army before the trial (an unnumbered copy put
    // back into the live state was numbered again by the next command, so the state changed outside commands).
    static Stack?[] Snapshot(Stack?[] a) => a.Select(s => s?.Snapshot()).ToArray();

    static void Restore(Stack?[] a, Stack?[] from)
    {
        for (int i = 0; i < a.Length; i++) a[i] = from[i];
    }

    /// <summary>FUN_00c5acb0: each war machine the taker lacks and the giver has changes hands.</summary>
    static void HandOverMachines(HeroState taker, HeroState giver)
    {
        if (!taker.Ballista && giver.Ballista) { giver.Ballista = false; taker.Ballista = true; }
        if (!taker.AmmoCart && giver.AmmoCart) { giver.AmmoCart = false; taker.AmmoCart = true; }
        if (!taker.FirstAidTent && giver.FirstAidTent) { giver.FirstAidTent = false; taker.FirstAidTent = true; }
    }

    /// <summary>
    /// Supplier test FUN_00c5af30(sup, com): only a collector / supplier with a commander; on a copy, sup becomes com's
    /// supplier (vf 0x2c4(3, com)), the transfer runs (rule 6: the commander takes) and the result is com's estimate
    /// after / before &gt; 1.1 (DAT_00e72bf8, strict; NaN false).
    /// </summary>
    public bool SupplierTest(Engine.Adventure g, AdventureAiStats st, HeroState sup, HeroState com, HeroRole supRole, HeroRole comRole)
    {
        if (!sup.Alive || !com.Alive || supRole is not (HeroRole.Collector or HeroRole.Supplier) || comRole != HeroRole.Commander) return false;
        var sim = Simulation(g);
        if (sim.S.Hero(sup.Id) is not { } s || sim.S.Hero(com.Id) is not { } c) return false;
        // On the copy's heroes only (the exe's copy, 00c5af30).
        s.AiRole = (int)HeroRole.Supplier;
        c.AiRole = (int)HeroRole.Commander;
        s.AiPartner = com.Id;
        {
            double before = HeroEstimate(sim, st, c);
            if (TransferSides(sim, st, c, s) is { } ts)
            {
                GreedyMerge(sim, st, ts.Taker, ts.Giver, real: false);
                HandOverMachines(ts.Taker, ts.Giver);
                MeetingArtifacts(sim, st, ts.Taker, ts.Giver, real: false);
            }
            double after = HeroEstimate(sim, st, c);
            return X87.Div(after, before) > 1.1;   // 00c5b016..00c5b04d: FILD qword, FDIV (chopped), FCOMP double 1.1
        }
    }

    /// <summary>
    /// Two own heroes meet (AI visit of a friendly hero, 004e6d30 → FUN_00c5ad90): the transfer for real through
    /// <see cref="TransferStackCmd"/>, the war machines, then the role update FUN_00c5ab30 for both (giver, then taker).
    /// </summary>
    public void HeroesMeet(Engine.Adventure g, AdventureAiStats st, HeroState a, HeroState b)
    {
        // 0x00c5ade3..0x00c5adfb: nothing when either hero has role mode 2 (vf 0x2d4, SetHeroRoleMode).
        if (a.AiRoleMode == 2 || b.AiRoleMode == 2) return;
        if (TransferSides(g, st, a, b) is not { } ts) return;
        GreedyMerge(g, st, ts.Taker, ts.Giver, real: true);
        HandOverMachines(ts.Taker, ts.Giver);
        MeetingArtifacts(g, st, ts.Taker, ts.Giver, real: true);
        UpdateSupplierRole(g, st, ts.Giver, ts.Taker);
        UpdateSupplierRole(g, st, ts.Taker, ts.Giver);
    }

    /// <summary>
    /// FUN_00c5ad90 tail (0x00c5aed5..0x00c5aeef): FUN_00bc4a80 for (giver, taker), (taker, giver), then (giver, none).
    /// </summary>
    void MeetingArtifacts(Engine.Adventure g, AdventureAiStats st, HeroState taker, HeroState giver, bool real)
    {
        ExchangeArtifacts(g, st, giver, taker, real);
        ExchangeArtifacts(g, st, taker, giver, real);
        ExchangeArtifacts(g, st, giver, null, real);
    }

    /// <summary>
    /// FUN_00c5ab30(hero, other): a collector / supplier that met someone else than its partner becomes a supplier
    /// when the supplier test holds (collector) or a collector when it fails (supplier); one that met its partner
    /// becomes a collector again.
    /// </summary>
    void UpdateSupplierRole(Engine.Adventure g, AdventureAiStats st, HeroState h, HeroState other)
    {
        var r = RoleOf(h);
        if (r is not (HeroRole.Collector or HeroRole.Supplier) || h.AiPartner < 0) return;
        int pid = h.AiPartner;
        if (other.Id != pid)
        {
            bool test = g.S.Hero(pid) is { } p && SupplierTest(g, st, h, p, r, RoleOf(p));
            if (r == HeroRole.Collector && test) { h.AiRole = (int)HeroRole.Supplier; return; }
            if (r != HeroRole.Supplier || test) return;
        }
        h.AiRole = (int)HeroRole.Collector;
    }
}
