using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;

namespace H5.Adventure.Engine;

// Stack object identity (Stack.Id) and the saved tactics arrangement built on it (NWorld::CArmyPlacement).
public sealed partial class Adventure
{
    /// <summary>
    /// Every stack object of a hero's army, a town's garrison, a caravan or a map object's army (garrisons) gets its world id (the exe registers a stack
    /// in the world's object registry 00450480 from its constructor 004bd2f0; here a new object is numbered after the
    /// command, script action or script native that made it, in hero, town, caravan, map object and slot order). An id never changes and is never given twice.
    /// </summary>
    /// <summary>The numbering for script natives, which change armies outside a command (see <see cref="EnsureStackIds"/>).</summary>
    public void ScriptEnsureStackIds() => EnsureStackIds();

    /// <summary>
    /// For code that writes an army straight into the state (dev set-ups of the game, test fixtures): numbers the new
    /// stacks, as a command does at its end. AdvState.ComputeHash refuses an unnumbered stack in debug builds.
    /// </summary>
    public void NumberNewStacks() => EnsureStackIds();

    void EnsureStackIds()
    {
        void Number(Stack?[] army)
        {
            for (int i = 0; i < army.Length; i++)
                if (army[i] is { Id: 0 } s) s.Id = ++S.NextStackId;
        }
        foreach (var h in S.Heroes) Number(h.Army);
        foreach (var t in S.Towns) Number(t.Garrison);
        if (S.UnplacedTowns != null) foreach (var t in S.UnplacedTowns) Number(t.Garrison);
        foreach (var c in S.Caravans) Number(c.Army);
        // Garrison objects' armies (and any other map object's army of stack objects): the exe's garrison constructor
        // registers its filled slots' stacks at the load (AUDIT_ADVENTURE "World object id": garrisons 11 + filled slots).
        // In key order. Every script native ends here (AdvApi Reg), a million times in a long MMH 5.5 mission, and nearly
        // always nothing is unnumbered: look first without allocating, sort only the keys that need it.
        List<int>? keys = null;
        foreach (var (k, o) in S.Objects.ReadOnly)
            if (o != null && Unnumbered(o.Army)) (keys ??= new()).Add(k);
        if (keys == null) return;
        keys.Sort();
        foreach (var k in keys) Number(S.Objects[k].Army);
    }

    static bool Unnumbered(Stack?[] army)
    {
        foreach (var s in army) if (s is { Id: 0 }) return true;
        return false;
    }

    /// <summary>
    /// Writes an army back after a battle. With the army's placement records (<paramref name="outcome"/>) it is the exe's
    /// two steps on the stack objects: the tactics command (vtable 00e18234, execute 004e1880) — an army stack no record
    /// names leaves the army (merged away in tactics), a record without a stack (split off, 004dbd70) becomes a new stack
    /// in the first empty slot (004bd4d0, 0045a290, army vf 0xc), every stack takes its record's count (004ba8f0) — and
    /// the finish 004dc920 — a stack whose combat stack is gone leaves the army (0045a250 → army vf 0x14), the others
    /// lose their casualties (004bad00). Stacks keep their slots and objects; nothing is regrouped.
    /// Without records (a result reported per creature) the stacks of each creature keep the survivors in slot order, a
    /// surplus goes to the first of them, and a creature the army did not hold is added (army vf 0xc).
    /// </summary>
    static Stack?[]? SetArmy(Stack?[] army, List<ArmySlot> survivors, ArmyOutcome? outcome = null)
    {
        if (outcome == null)
        {
            var left = new Dictionary<string, int>();
            foreach (var s in survivors) if (s.Count > 0) left[s.Creature] = left.GetValueOrDefault(s.Creature) + s.Count;
            var first = new Dictionary<string, Stack>();
            for (int i = 0; i < army.Length; i++)
            {
                if (army[i] is not { Count: > 0 } st) { army[i] = null; continue; }
                int have = left.GetValueOrDefault(st.Creature);
                int keep = Math.Min(st.Count, have);
                left[st.Creature] = have - keep;
                if (keep <= 0) { army[i] = null; continue; }
                st.Count = keep;
                first.TryAdd(st.Creature, st);
            }
            foreach (var s in survivors)
            {
                if (left.GetValueOrDefault(s.Creature) is not (> 0 and var more)) continue;
                left[s.Creature] = 0;
                if (first.TryGetValue(s.Creature, out var st)) st.Count += more;
                else army.AddStack(new Stack(s.Creature, more) { Artifact = s.MicroArtifact });
            }
            return null;
        }
        var recs = outcome.Stacks;
        for (int i = 0; i < army.Length; i++)
            if (army[i] is not { Count: > 0 } st || !recs.Any(r => r.StackId != 0 && r.StackId == st.Id)) army[i] = null;
        var stackOf = new Stack?[recs.Count];
        for (int k = 0; k < recs.Count; k++)
        {
            var r = recs[k];
            if (r.StackId != 0 && Array.Find(army, s => s != null && s.Id == r.StackId) is { } own) { stackOf[k] = own; continue; }
            int free = Array.FindIndex(army, s => s == null);
            if (free < 0) continue;
            army[free] = stackOf[k] = new Stack(r.Creature, Math.Max(1, r.Count));
        }
        for (int k = 0; k < recs.Count; k++)
        {
            if (stackOf[k] is not { } st) continue;
            if (recs[k].Count > 0) st.Count = recs[k].Count;
            else army[Array.IndexOf(army, st)] = null;
        }
        return stackOf;
    }

    /// <summary>
    /// The save of an army's tactics arrangement (CArmyPlacement slot 1 = 0045be30, from army vf 0xd8 = 004d93b0 at the
    /// end of the army's placement): the bucket of the battlefield key (find-or-create 0045bcd0) is emptied and refilled
    /// with the cell, world id and creature of every stack that stood on the field. Stacks made by the tactics command
    /// (split off) are in the army by now and are numbered here (<paramref name="stackOf"/>: each record's stack object,
    /// from <see cref="SetArmy"/>). A stack that died has left the army and its entry
    /// could never match again, so it is not kept.
    /// </summary>
    void SaveArrangement(List<ArmyPlacement> placements, Stack?[]? stackOf, ArmyOutcome? outcome, bool town)
    {
        if (outcome is not { Saved: true } || stackOf == null) return;
        EnsureStackIds();
        var bucket = placements.Find(b => b.Field == outcome.Field && b.Wide == outcome.Wide && b.Town == town);
        if (bucket == null) placements.Add(bucket = new ArmyPlacement { Field = outcome.Field, Wide = outcome.Wide, Town = town });
        bucket.Stacks.Clear();
        for (int k = 0; k < stackOf.Length; k++)
        {
            var r = outcome.Stacks[k];
            if (r.Count <= 0 || r.PlaceX < 0 || stackOf[k] is not { Id: not 0 } st) continue;
            bucket.Stacks.Add(new PlacedStack { X = r.PlaceX, Y = r.PlaceY, StackId = st.Id, Creature = st.Creature });
        }
    }
}
