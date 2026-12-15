using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// One artifact move in the hero screen (NWorld::CSwapMoveArtifactCmd, vtable 0xe0da00, built by FUN_00624c50, execute
/// 00431060). Slots use the screen's encoding (006be390): 0..9 = paper-doll position, (row + 1) * 1024 + column = a
/// backpack entry. <paramref name="Swap"/> (+0x1c) is set by the screen when the target is a paper-doll position
/// (006be3f0): the artifact there goes back to the source slot.
/// </summary>
public sealed record SwapMoveArtifactCmd(int FromHero, int ToHero, int FromSlot, int ToSlot, bool Swap) : AdvCommand
{
    /// <summary>
    /// Sent by the adventure AI (FUN_00bc4150, executed straight through 00b0f550 → vf 0x1c): the hero screen's checks
    /// (006c9490 / 006c6790) do not apply, only the execute's own (00431060).
    /// </summary>
    public bool ByAi { get; init; }
}

/// <summary>A hero received an artifact from an allied player's hero (TEAM_RECEIVE_ARTIFACT, 00431060).</summary>
public sealed record TeamArtifactReceived(int HeroId, int FromHero, string Artifact) : AdvEvent;

/// <summary>
/// A hero received creatures from an allied player's hero (00431ab0, TEAM_RECEIVE_CREATURES): <paramref name="Count"/> of
/// <paramref name="Creature"/> from <paramref name="FromHero"/>'s army; posted to the receiving hero's player.
/// </summary>
public sealed record TeamCreaturesReceived(int HeroId, int FromHero, string Creature, int Count) : AdvEvent;

/// <summary>
/// An allied player's hero fought another hero (TEAM_COMBAT_WON / TEAM_COMBAT_LOST, CFinishCombat 00af64b0 → 00af5dd0 →
/// 009c97a0): <paramref name="Player"/> is the recipient, an ally (00a85030) of the hero's player, still in the game
/// (player vf 0x6c == 1) and not that player.
/// </summary>
public sealed record TeamCombatResult(int Player, int HeroId, int WithHeroId, bool Won) : AdvEvent;

// The hero's paper doll and backpack as the exe lays them out, and CSwapMoveArtifactCmd.
public sealed partial class Adventure
{
    /// <summary>ArtifactSlot (types.xml): INVENTORY 0, PRIMARY 1, SECONDARY 2, HEAD 3, CHEST 4, NECK 5, FINGER 6, FEET 7, SHOULDERS 8, MISCSLOT1 9.</summary>
    public static readonly string[] ArtifactSlotNames = { "INVENTORY", "PRIMARY", "SECONDARY", "HEAD", "CHEST", "NECK", "FINGER", "FEET", "SHOULDERS", "MISCSLOT1" };

    /// <summary>
    /// The slot type of each paper-doll position (DAT_00f755b8, read by FUN_00b4b5d0): Helm, Necklace, Cirase, Cloak,
    /// Boots, Weapon, Shield, Ring_1, Ring_2, Additional (the screen's window order, 006bf940).
    /// </summary>
    public static readonly int[] DollSlotTypes = { 3, 5, 4, 8, 7, 1, 2, 6, 6, 9 };

    /// <summary>The bag rows' minimum length (+0xc): a row this short empties an entry instead of erasing it (00ca8b60).</summary>
    public const int BagRowMin = 5;

    /// <summary>Encodes a backpack entry the way the screen does (006be390).</summary>
    public static int BagSlot(int row, int col) => (row + 1) * 1024 + col;

    static (int Row, int Col) DecodeSlot(int slot) => (slot / 1024 - 1, slot % 1024);

    /// <summary>The artifact's ArtifactSlot value (FUN_00ca63f0: the artifact's shared +0x28).</summary>
    public int ArtifactSlotType(string id) =>
        Core.Artifacts.TryGetValue(id, out var d) ? Math.Max(0, Array.IndexOf(ArtifactSlotNames, d.Slot)) : 0;

    /// <summary>
    /// The artifact worn at paper-doll position <paramref name="index"/>. The worn artifacts are kept as a list
    /// (<see cref="HeroState.Artifacts"/>); a position holds the list's first artifact of its slot type, Ring_1 / Ring_2
    /// the first / second ring, except that a lone ring left at Ring_2 (<see cref="HeroState.RingOnSecond"/>) stays there.
    /// </summary>
    public string? DollAt(HeroState h, int index) => DollListIndex(h, index) is var i and >= 0 ? h.Artifacts[i] : null;

    int DollListIndex(HeroState h, int index)
    {
        if (index < 0 || index > 9) return -1;
        int type = DollSlotTypes[index], nth = index == 8 ? 1 : 0;
        if (type == 6 && LoneRingOnSecond(h) is { } lone) return index == 8 ? lone : -1;
        for (int i = 0; i < h.Artifacts.Count; i++)
            if (ArtifactSlotType(h.Artifacts[i]) == type && nth-- == 0) return i;
        return -1;
    }

    /// <summary>The list index of the only worn ring when it sits at Ring_2, else null.</summary>
    int? LoneRingOnSecond(HeroState h)
    {
        if (h.RingOnSecond == null) return null;
        int found = -1;
        for (int i = 0; i < h.Artifacts.Count; i++)
            if (ArtifactSlotType(h.Artifacts[i]) == 6) { if (found >= 0) return null; found = i; }
        return found >= 0 && h.Artifacts[found] == h.RingOnSecond ? found : null;
    }

    /// <summary>
    /// Hero vf 0xa0 (FUN_00b4d1c0): the first paper-doll position for the artifact's slot type that is empty, or with
    /// <paramref name="anyPosition"/> the first one of that type; -1 when the artifact cannot be worn (type 0).
    /// </summary>
    public int DollPositionFor(HeroState h, string artifact, bool anyPosition)
    {
        int type = ArtifactSlotType(artifact);
        if (type == 0) return -1;
        for (int i = 0; i < 10; i++)
            if (DollSlotTypes[i] == type && (anyPosition || DollAt(h, i) == null)) return i;
        return -1;
    }

    /// <summary>The artifact at an encoded slot (worn vector entry or bag entry FUN_00ca6ae0); null when empty or out of range.</summary>
    public string? ArtifactAtSlot(HeroState h, int slot)
    {
        var (row, col) = DecodeSlot(slot);
        if (row == -1) return DollAt(h, slot);
        return row >= 0 && row < h.Bag.Count && col >= 0 && col < h.Bag[row].Count ? h.Bag[row][col] : null;
    }

    // ------------------------------------------------------------------ bag container (hero +0x200)

    /// <summary>FUN_00ca8360 (hero vf 0x88 → 00b52790): into the row holding the fewest artifacts (the first of equals), then rebalance.</summary>
    public static void BagAdd(HeroState h, string artifact)
    {
        int best = -1, fewest = 0;
        for (int r = 0; r < h.Bag.Count; r++)
        {
            int n = h.Bag[r].Count(x => x != null);
            if (best == -1 || n < fewest) { best = r; fewest = n; }
        }
        if (best < 0) return;
        RowFirstEmptyOrAppend(h.Bag[best], artifact);
        BagRebalance(h);
    }

    /// <summary>FUN_00ca84f0: removes the first (row by row) entry holding the artifact, then rebalances.</summary>
    public static bool BagRemove(HeroState h, string artifact)
    {
        for (int r = 0; r < h.Bag.Count; r++)
            for (int c = 0; c < h.Bag[r].Count; c++)
                if (h.Bag[r][c] == artifact)
                {
                    RowRemoveAt(h.Bag[r], c);
                    BagRebalance(h);
                    return true;
                }
        return false;
    }

    /// <summary>Removes the entry at (row, col) the way 00ca84f0 does for the artifact found there.</summary>
    static bool BagRemoveAt(HeroState h, int row, int col)
    {
        if (row < 0 || row >= h.Bag.Count || col < 0 || col >= h.Bag[row].Count || h.Bag[row][col] == null) return false;
        RowRemoveAt(h.Bag[row], col);
        BagRebalance(h);
        return true;
    }

    /// <summary>
    /// FUN_00ca83f0 (hero vf 0x8c for a bag slot): the column is clamped to the row's length; when the row has no empty
    /// entry and another row has one, the artifact goes to that row's first empty entry (00ca9170, no rebalance);
    /// otherwise it is put at the column (00ca92b0) and the rows are rebalanced (00ca80d0).
    /// </summary>
    public static void BagPut(HeroState h, int row, int col, string artifact)
    {
        if (row < 0 || row >= h.Bag.Count) return;
        var r = h.Bag[row];
        if (col > r.Count) col = r.Count;
        if (col < 0) return;
        if (r.Count(x => x != null) >= r.Count)
            for (int o = 0; o < h.Bag.Count; o++)
                if (o != row && h.Bag[o].Count(x => x != null) < h.Bag[o].Count)
                {
                    RowFirstEmptyOrAppend(h.Bag[o], artifact);
                    return;
                }
        RowPut(r, col, artifact);
        BagRebalance(h);
    }

    /// <summary>00ca9170: the first empty entry, else appended.</summary>
    static void RowFirstEmptyOrAppend(List<string?> row, string artifact)
    {
        int i = row.IndexOf(null);
        if (i >= 0) row[i] = artifact; else row.Add(artifact);
    }

    /// <summary>
    /// 00ca92b0: at the end → appended; an empty entry → filled (00ca88c0); else the entries up to the nearest empty one
    /// on the right (00ca8950 with 1), then on the left (with 0), shift one step towards it; else inserted (00ca8d60).
    /// </summary>
    static void RowPut(List<string?> row, int col, string artifact)
    {
        if (col == row.Count) { row.Add(artifact); return; }
        if (col < 0 || col > row.Count) return;
        if (row[col] == null) { row[col] = artifact; return; }
        foreach (int step in new[] { 1, -1 })
        {
            int k = col;
            while (k >= 0 && k < row.Count && row[k] != null) k += step;
            if (k < 0 || k >= row.Count) continue;
            for (; k != col; k -= step) row[k] = row[k - step];
            row[col] = artifact;
            return;
        }
        row.Insert(col, artifact);
    }

    /// <summary>00ca8b60: a row no longer than the minimum keeps the entry empty, a longer one loses it.</summary>
    static void RowRemoveAt(List<string?> row, int col)
    {
        if (col < 0 || col >= row.Count || row[col] == null) return;
        if (row.Count <= BagRowMin) row[col] = null; else row.RemoveAt(col);
    }

    /// <summary>
    /// 00ca80d0: for row 0 then row 1, when the other row is shorter, the row's last artifact moves into the other row's
    /// last entry if that is empty, else is appended to it when the row is at least two longer.
    /// </summary>
    static void BagRebalance(HeroState h)
    {
        if (h.Bag.Count != 2) return;
        for (int r = 0; r < 2; r++)
        {
            var a = h.Bag[r];
            var b = h.Bag[1 - r];
            int la = a.Count, lb = b.Count;
            if (la <= 0 || lb >= la) continue;
            int target;
            if (lb >= 1 && b[lb - 1] == null) target = lb - 1;
            else
            {
                target = lb;
                if (la - 1 <= lb) continue;
            }
            if (a[la - 1] is not { } last) continue;
            RowRemoveAt(a, la - 1);
            RowPut(b, target, last);
        }
    }

    // ------------------------------------------------------------------ CSwapMoveArtifactCmd

    /// <summary>Hero vf 0x90 (FUN_00b543d0) for the artifact at a slot: a worn one leaves its position, a carried one the bag.</summary>
    void TakeFromSlot(HeroState h, int slot)
    {
        var (row, col) = DecodeSlot(slot);
        if (row != -1) { BagRemoveAt(h, row, col); return; }
        if (DollListIndex(h, slot) is not (var i and >= 0)) return;
        bool firstOfTwo = slot == 7 && DollAt(h, 8) != null;
        h.Artifacts.RemoveAt(i);
        // Ring_1 emptied with a ring still at Ring_2: that ring keeps its position.
        h.RingOnSecond = firstOfTwo ? h.Artifacts.First(a => ArtifactSlotType(a) == 6) : slot is 7 or 8 ? null : h.RingOnSecond;
    }

    /// <summary>
    /// Hero vf 0x8c (FUN_00b57360): a paper-doll position that is taken keeps its artifact (nothing happens), else the
    /// artifact is worn there (00ca7c50); a bag slot goes through 00ca83f0.
    /// </summary>
    void PutToSlot(HeroState h, int slot, string artifact)
    {
        var (row, col) = DecodeSlot(slot);
        if (row != -1) { BagPut(h, row, col, artifact); return; }
        if (DollAt(h, slot) != null) return;
        int ringsBefore = h.Artifacts.Count(a => ArtifactSlotType(a) == 6);
        // Ring_1 is the list's first ring: put before the ring at Ring_2; a ring put at Ring_2 alone stays there.
        if (slot == 7 && h.Artifacts.FindIndex(a => ArtifactSlotType(a) == 6) is var first and >= 0) h.Artifacts.Insert(first, artifact);
        else h.Artifacts.Add(artifact);
        if (slot is 7 or 8) h.RingOnSecond = slot == 8 && ringsBefore == 0 ? artifact : null;
    }

    static bool SlotInRange(HeroState h, int slot)
    {
        var (row, col) = DecodeSlot(slot);
        if (row == -1) return slot >= 0 && slot <= 9;
        // 00433da0: an unknown row has length 0; the column may be the row's length (the end).
        int len = row >= 0 && row < h.Bag.Count ? h.Bag[row].Count : 0;
        return col >= 0 && col <= len;
    }

    bool IsBound(HeroState h, string artifact) => h.BoundArtifacts.Contains(artifact);

    /// <summary>
    /// The execute part of CSwapMoveArtifactCmd (00431060): both slots in range, a non-swap move cannot target the paper
    /// doll, the slot types must match the paper-doll positions; the artifacts leave (hero vf 0x90) and are put (vf 0x8c)
    /// in that order, their instance data follows. No events (the AI's trial moves use it on the live heroes).
    /// </summary>
    public (string? Moved, string? Back, string? Error) SwapMoveArtifactCore(HeroState h1, HeroState h2, int fromSlot, int toSlot, bool swap)
    {
        if (!SlotInRange(h1, fromSlot) || !SlotInRange(h2, toSlot)) return (null, null, "bad slot");
        bool toDoll = toSlot is >= 0 and <= 9, fromDoll = fromSlot is >= 0 and <= 9;
        if (!swap && toDoll) return (null, null, "bad slot");
        var a1 = ArtifactAtSlot(h1, fromSlot);
        var a2 = ArtifactAtSlot(h2, toSlot);
        if (a1 == null && !(swap && a2 != null)) return (null, null, "nothing to move");
        if (a1 != null && toDoll && ArtifactSlotType(a1) != DollSlotTypes[toSlot]) return (null, null, "wrong slot");
        if (swap && a2 != null && fromDoll && ArtifactSlotType(a2) != DollSlotTypes[fromSlot]) return (null, null, "wrong slot");
        if (a1 != null) TakeFromSlot(h1, fromSlot);
        if (swap && a2 != null) TakeFromSlot(h2, toSlot);
        if (a1 != null) PutToSlot(h2, toSlot, a1);
        if (swap && a2 != null) PutToSlot(h1, fromSlot, a2);
        // Per-instance wand / scroll / rune data follows the artifact (ArtifactInstances keyed by worn / carried).
        if (a1 != null) MoveInstance(h1, a1, fromDoll, h2, toDoll);
        if (swap && a2 != null) MoveInstance(h2, a2, toDoll, h1, fromDoll);
        return (a1, swap ? a2 : null, null);
    }

    /// <summary>
    /// 00431060. The screen's checks (006c9490 / 006c6790) come first: the moving hero must be the player's; giving to
    /// an allied hero cannot take the artifact worn at the target (DENY_ROB_ALLY_HERO); a bound artifact stays with its
    /// hero (DENY_ARTIFACT_EXCHANGE). Then the execute: both slots in range, a non-swap move cannot target the paper doll,
    /// the slot types must match the paper-doll positions, the artifacts leave (vf 0x90) and are put (vf 0x8c) in that
    /// order, and an allied player's hero that receives one gets TEAM_RECEIVE_ARTIFACT.
    /// </summary>
    string? DoSwapMoveArtifact(SwapMoveArtifactCmd c)
    {
        var h1 = S.Hero(c.FromHero);
        var h2 = S.Hero(c.ToHero);
        if (h1 == null || h2 == null || !h1.Alive || !h2.Alive) return "no such hero";
        if (!c.ByAi)
        {
            if (h1.Owner != Current.Index) return "DENY_ROB_ALLY_HERO";
            if (h2.Owner != Current.Index && !Allied(h2.Owner, Current.Index)) return "not your hero";
            if (h1 != h2 && Math.Max(Math.Abs(h1.Pos.X - h2.Pos.X), Math.Abs(h1.Pos.Y - h2.Pos.Y)) > 1) return "heroes are not together";
            if (!SlotInRange(h1, c.FromSlot) || !SlotInRange(h2, c.ToSlot)) return "bad slot";
            bool toDoll = c.ToSlot is >= 0 and <= 9, fromDoll = c.FromSlot is >= 0 and <= 9;
            if (!c.Swap && toDoll) return "bad slot";
            var b1 = ArtifactAtSlot(h1, c.FromSlot);
            var b2 = ArtifactAtSlot(h2, c.ToSlot);
            if (h2.Owner != h1.Owner && toDoll && b2 != null) return "DENY_ROB_ALLY_HERO";
            if (h1 != h2 && b1 != null && IsBound(h1, b1)) return "DENY_ARTIFACT_EXCHANGE";
            if (b1 == null && !(c.Swap && b2 != null)) return "nothing to move";
            if (b1 != null && toDoll && ArtifactSlotType(b1) != DollSlotTypes[c.ToSlot]) return "wrong slot";
            if (c.Swap && b2 != null && fromDoll && ArtifactSlotType(b2) != DollSlotTypes[c.FromSlot]) return "wrong slot";
            if (h1 != h2 && c.Swap && b2 != null && IsBound(h2, b2)) return "DENY_ARTIFACT_EXCHANGE";
        }
        var (a1, a2, err) = SwapMoveArtifactCore(h1, h2, c.FromSlot, c.ToSlot, c.Swap);
        if (err != null) return err;
        // Each put (vf 0x8c = 00b57360, paper doll or bag) ends in 00b4d940: the artifact is its hero's player's last
        // one for the rumours, in the order of the puts. The AI's trial moves run under the estimate flag (world
        // vf 0x138), which 00b4d940 tests: they go through SwapMoveArtifactCore alone.
        if (a1 != null) RumourArtifactGained(h2, a1);
        if (a2 != null) RumourArtifactGained(h1, a2);
        Emit(new ArmyChanged(h1.Id, -1));
        if (h2 != h1) Emit(new ArmyChanged(h2.Id, -1));
        if (a1 != null && h1.Owner != h2.Owner) Emit(new TeamArtifactReceived(h2.Id, h1.Id, a1));
        return null;
    }
}
