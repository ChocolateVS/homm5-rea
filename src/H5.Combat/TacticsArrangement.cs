using H5.Core.Data;

namespace H5.Combat;

/// <summary>
/// The saved tactics arrangement, combat side (NWorld::CArmyPlacement, vtable 00e11a04: restore = slot 0 0045a9d0,
/// save = slot 1 0045be30). The army owner (hero +0x19c, town +0x180) keeps buckets of entries {x, y, stack world id,
/// creature} keyed by (arena dimension of combat vf 0x44, the army's third Tactics column = army vf 0xe0, army has a
/// town = army vf 0x14 ≠ 0). Cells are the placement records' (+0x14 / +0x18): the exe battlefield cell of the stack's
/// highest corner, ours + (2, 1) (ExeAutoPlacement); the army that is not combat vf 0x84(1) is mirrored on saving and
/// on restoring by x' = size − x − 2 + W (W = the bordered field width, ours Width + 4), so an arrangement made on one
/// side of the field comes back mirrored on the other. Here the unmirrored army is side 0 (which army vf 0x84(1) is
/// was not decoded; the arrangement a player sees is the same either way).
/// </summary>
public static class TacticsArrangement
{
    /// <summary>The key's arena dimension (the second value of combat vf 0x44: the bordered field's height).</summary>
    public static int Field(BattleState s) => s.Height + 2;

    public static bool Wide(BattleState s, int side) => (side == 0 ? s.DeployColumns0 : s.DeployColumns1) >= 3;

    static int Mirror(BattleState s, int side, int x, int size) => side == 0 ? x : size - x - 2 + (s.Width + 4);

    /// <summary>The record cell <see cref="PlacedStack"/> keeps for a stack of <paramref name="size"/> standing at <paramref name="pos"/>.</summary>
    public static (int X, int Y) Record(BattleState s, int side, Cell pos, int size) =>
        (Mirror(s, side, pos.X + size - 1 + 2, size), pos.Y + size - 1 + 1);

    /// <summary>Our cell (lowest corner) of a kept record cell.</summary>
    public static Cell CellOf(BattleState s, int side, int x, int y, int size) =>
        new(Mirror(s, side, x, size) - 2 - (size - 1), y - 1 - (size - 1));

    /// <summary>
    /// The end of a side's placement (army vf 0xd0 = 004d9400 → vf 0xd8 = 004d93b0 → 0045be30): every placement record
    /// that is valid (on the field) and whose creature is 1 or 2 cells wide gets its cell noted; the adventure side
    /// refills the owner's bucket from them (<see cref="Outcome"/>). Only a side played by a person is saved here: whether
    /// the exe's placing flag (army +0x64) is ever set for a computer's army was not decoded, and the restore never
    /// applies to one (004db990).
    /// </summary>
    public static void Save(BattleState s, int side)
    {
        if (s.Simulated || s.AiControlled[side]) return;
        if (side == 0) s.TacticsSaved0 = true; else s.TacticsSaved1 = true;
        foreach (var u in s.Units)
        {
            if (u.Side != side || u.Kind != UnitKind.Creature || u.Summoned || u.Removed || u.IsWarMachine) continue;
            (u.TacticsX, u.TacticsY) = u.Alive && !u.Reserve && u.Size is 1 or 2 ? Record(s, side, u.Pos, u.Size) : (-1, -1);
        }
    }

    /// <summary>
    /// 0045a650: the bucket entry of the same stack object (world id) whose creature is the stored one or, when the
    /// stored creature is a base creature (record +0x100 empty), one of its upgrades (+0x104).
    /// </summary>
    public static PlacedStack? Match(GameDatabase db, ArmyPlacement bucket, int stackId, string creature)
    {
        if (stackId == 0) return null;
        foreach (var e in bucket.Stacks)
        {
            if (e.StackId != stackId) continue;
            if (e.Creature == creature) return e;
            if (db.Creatures.TryGetValue(e.Creature, out var stored) && stored.BaseCreature is "" or "CREATURE_UNKNOWN" && stored.Upgrades.Contains(creature)) return e;
        }
        return null;
    }

    /// <summary>
    /// 0045a9d0: with a bucket for this battlefield, each army slot the bucket knows (1 or 2 cells wide) gets its stored
    /// cell, valid when the cell is free (0045c100 — its bitmap was not decoded: taken as the stack's cells inside the
    /// field and off the obstacles); the other slots are left to the placer. Null without a bucket (the restore returns 0
    /// and the army is auto-placed as usual).
    /// </summary>
    public static Cell?[]? Restore(GameDatabase db, BattleState s, int side, List<ArmySlot> slots, List<ArmyPlacement> saved, bool town)
    {
        int field = Field(s);
        bool wide = Wide(s, side);
        var bucket = saved.Find(b => b.Field == field && b.Wide == wide && b.Town == town);
        if (bucket == null) return null;
        var cells = new Cell?[slots.Count];
        var taken = new HashSet<Cell>(s.Obstacles);
        for (int i = 0; i < slots.Count; i++)
        {
            if (Match(db, bucket, slots[i].StackId, slots[i].Creature) is not { } e) continue;
            int size = Math.Max(1, db.Creature(slots[i].Creature).CombatSize);
            if (size > 2) continue;
            var at = CellOf(s, side, e.X, e.Y, size);
            bool free = true;
            for (int dx = 0; dx < size && free; dx++)
                for (int dy = 0; dy < size && free; dy++)
                {
                    var c = new Cell(at.X + dx, at.Y + dy);
                    if (!s.InBounds(c) || taken.Contains(c)) free = false;
                }
            if (!free) continue;
            cells[i] = at;
            for (int dx = 0; dx < size; dx++)
                for (int dy = 0; dy < size; dy++) taken.Add(new Cell(at.X + dx, at.Y + dy));
        }
        return cells;
    }

    /// <summary>
    /// The side's placement records after the battle, in record order: what the tactics command 004e1880 and the finish
    /// 004dc920 need to write the adventure army back stack by stack, with the saved cells. War machines, summoned
    /// stacks and stacks merged away in tactics have no record.
    /// </summary>
    public static ArmyOutcome Outcome(BattleState s, int side)
    {
        bool saved = side == 0 ? s.TacticsSaved0 : s.TacticsSaved1;
        var list = new List<StackOutcome>();
        foreach (var u in s.Units)
        {
            if (u.Side != side || u.Kind != UnitKind.Creature || u.Summoned || u.IsClone || u.IsWarMachine || u.IsObject) continue;
            bool left = u.Alive || u.Reserve;
            if (!left && u.Removed && u.InitialCount <= 0) continue;   // merged into another stack in tactics
            list.Add(new StackOutcome(u.ArmyStackId, u.CreatureId, left ? u.Count : 0) { PlaceX = saved ? u.TacticsX : -1, PlaceY = saved ? u.TacticsY : -1 });
        }
        var lost = s.Units.Where(u => u.Side == side && u.IsWarMachine && !u.Alive && !u.Summoned).Select(u => u.CreatureId).ToList();
        return new ArmyOutcome { Stacks = list, Saved = saved, Field = Field(s), Wide = Wide(s, side), LostMachines = lost };
    }

    /// <summary>The side's surviving creatures per creature type (the adventure commands' survivor lists).</summary>
    public static List<ArmySlot> Survivors(BattleState s, int side) => s.Units
        .Where(u => u.Side == side && (u.Alive || u.Reserve) && !u.Summoned && !u.IsWarMachine)
        .GroupBy(u => u.CreatureId).Select(g => new ArmySlot(g.Key, g.Sum(u => u.Count))).ToList();
}
