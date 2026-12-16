namespace H5.Net;

/// <summary>
/// The lobby games list's sort (UI/Lobby and UI/MPDMLobby "GamesView", a CWindowListCtrl with a WindowListHeader).
/// The screen builds the list with 006fc330: one sorter per header button (vtable 00e38034, +0xc = the column id,
/// +0x10 = the direction byte), added with the list's IListControl vf 0x14 (00cba540), then vf 0x10(0, 0)
/// (00cba030): column 0 with direction 0, sorted at once — so the list opens sorted by Name, ascending.
/// The column ids: UI/Lobby 0..4 (006fd940), UI/MPDMLobby 0, 6, 7, 5, 4 (0072d1d0); their names 006fb360.
/// A header click (CWindowListHeader click notify 00cb9e50): the clicked button's index; the sorted one again flips
/// its sorter's direction (vf 0x20(!vf 0x28())), another keeps that sorter's own direction; then that column is
/// sorted. Adding or updating a game (006fc6f0) re-sorts by the current column (IListControl vf 0xc = 00cba0a0).
/// The sort is a bottom-up merge (0088a620 / 00889fb0) over the sorter's predicate (vf 0x1c = 006fce10 → 006fbd70).
/// </summary>
public static class LobbyGameSort
{
    /// <summary>006fb360's column ids.</summary>
    public enum Column { Name = 0, NumberOfPlayers = 1, Map = 2, MapSize = 3, Version = 4, Mode = 5, Level = 6, Arena = 7 }

    /// <summary>UI/Lobby's header buttons → column ids (006fd940 pushes 0, 1, 2, 3, 4).</summary>
    public static readonly Column[] LobbyColumns = { Column.Name, Column.NumberOfPlayers, Column.Map, Column.MapSize, Column.Version };

    /// <summary>UI/MPDMLobby's header buttons → column ids (0072d1d0 pushes 0, 6, 7, 5, 4).</summary>
    public static readonly Column[] DuelLobbyColumns = { Column.Name, Column.Level, Column.Arena, Column.Mode, Column.Version };

    /// <summary>
    /// A game row's sort values. <see cref="Key"/> is the tie-break (the game record's first field, 006fbd70's
    /// <c>*a - *b</c>). A null value is data our rows do not have; two rows compare equal on it (ours).
    /// </summary>
    public sealed record Entry(int Key, string Name, int Players, string? Map = null, int? MapSize = null,
        int? Version = null, int? Mode = null, int? Level = null, string? Arena = null);

    /// <summary>
    /// 006fbd70: the column's difference — Name / Map / Arena by _wcsicmp; NumberOfPlayers the current players
    /// (006fc8a0), whose tie goes to a record field +0x6c (untraced, not ported); MapSize, Version, Mode an int
    /// difference; Level the rounded difference of two parsed values. 0 → the record keys' difference.
    /// </summary>
    public static int Difference(Entry a, Entry b, Column column)
    {
        int d = column switch
        {
            Column.Name => WcsICmp(a.Name, b.Name),
            Column.NumberOfPlayers => unchecked(a.Players - b.Players),
            Column.Map => WcsICmp(a.Map ?? "", b.Map ?? ""),
            Column.MapSize => IntDiff(a.MapSize, b.MapSize),
            Column.Version => IntDiff(a.Version, b.Version),
            Column.Mode => IntDiff(a.Mode, b.Mode),
            Column.Level => IntDiff(a.Level, b.Level),
            Column.Arena => WcsICmp(a.Arena ?? "", b.Arena ?? ""),
            _ => 0,
        };
        return d != 0 ? d : unchecked(a.Key - b.Key);
    }

    static int IntDiff(int? a, int? b) => a is { } x && b is { } y ? unchecked(x - y) : 0;

    /// <summary>The sorter's predicate (006fbd70's return): direction byte != (difference &lt; 0).</summary>
    public static bool Before(Entry a, Entry b, Column column, bool direction) => direction != Difference(a, b, column) < 0;

    /// <summary>
    /// _wcsicmp in the C locale: A–Z folded to a–z, then the UTF-16 units compared; a string that ends first compares
    /// its terminating 0.
    /// </summary>
    public static int WcsICmp(string a, string b)
    {
        for (int i = 0; ; i++)
        {
            int ca = i < a.Length ? Fold(a[i]) : 0, cb = i < b.Length ? Fold(b[i]) : 0;
            if (ca != cb || ca == 0) return ca - cb;
        }
        static int Fold(char c) => c is >= 'A' and <= 'Z' ? c + 32 : c;
    }

    /// <summary>
    /// Sorts <paramref name="items"/> by the bottom-up merge of 0088a620 / 00889fb0: runs of width 1, 2, 4, … merged
    /// pairwise; the left run's item goes first when the predicate (left, right) holds, else the right one's.
    /// </summary>
    public static List<T> Sort<T>(IReadOnlyList<T> items, Func<T, Entry> entry, Column column, bool direction)
    {
        var src = items.ToList();
        var keys = src.Select(entry).ToList();
        int n = src.Count;
        var order = Enumerable.Range(0, n).ToArray();
        var tmp = new int[n];
        for (int width = 1; width < n; width *= 2)
        {
            for (int lo = 0; lo < n; lo += 2 * width)
            {
                int mid = Math.Min(lo + width, n), hi = Math.Min(lo + 2 * width, n), l = lo, r = mid, o = lo;
                while (l < mid && r < hi)
                    tmp[o++] = Before(keys[order[l]], keys[order[r]], column, direction) ? order[l++] : order[r++];
                while (l < mid) tmp[o++] = order[l++];
                while (r < hi) tmp[o++] = order[r++];
            }
            (order, tmp) = (tmp, order);
        }
        return order.Select(i => src[i]).ToList();
    }

    /// <summary>
    /// The header's state: the sorted button (+0x118; 0 after 006fc330's vf 0x10(0, 0)) and each sorter's direction
    /// byte. Button 0's starts at 0 (set by vf 0x10); the others' byte is never written before their first click
    /// (the sorter is allocated by 00878fd0, which does not clear it) — ours 0 (ascending), a GAP.
    /// </summary>
    public sealed class State
    {
        readonly bool[] _direction;
        public int Sorted { get; private set; }
        public State(int buttons) { _direction = new bool[buttons]; }
        public bool Direction(int button) => _direction[button];
        public bool SortedDirection => _direction[Sorted];

        /// <summary>00cb9e50: the sorted button again flips its direction; another becomes the sorted one.</summary>
        public void Click(int button)
        {
            if (button < 0 || button >= _direction.Length) return;
            if (button == Sorted) _direction[button] = !_direction[button];
            Sorted = button;
        }
    }
}
