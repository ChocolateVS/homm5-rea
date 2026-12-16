using static H5.Net.LobbyGameSort;

namespace H5.Net.Tests;

public class LobbyGameSortTests
{
    static Entry E(int key, string name, int players = 0, string? map = null, int? size = null) => new(key, name, players, map, size);

    static string[] Names(IEnumerable<Entry> e) => e.Select(x => x.Name).ToArray();

    [Fact]
    public void OpensSortedByNameAscending()
    {
        // 006fc330 → vf 0x10(0, 0): button 0 (Name), direction 0.
        var s = new State(5);
        Assert.Equal(0, s.Sorted);
        Assert.False(s.SortedDirection);
        var list = new[] { E(1, "delta"), E(2, "Alpha"), E(3, "charlie"), E(4, "Bravo") };
        Assert.Equal(new[] { "Alpha", "Bravo", "charlie", "delta" }, Names(Sort(list, x => x, LobbyColumns[s.Sorted], s.SortedDirection)));
    }

    [Fact]
    public void SecondClickFlipsOtherButtonKeepsItsOwnDirection()
    {
        // 00cb9e50: the sorted button flips; another button only becomes the sorted one.
        var s = new State(5);
        s.Click(0);
        Assert.True(s.SortedDirection);
        s.Click(1);
        Assert.Equal(1, s.Sorted);
        Assert.False(s.SortedDirection);
        s.Click(1);
        Assert.True(s.SortedDirection);
        s.Click(0);
        Assert.Equal(0, s.Sorted);
        Assert.True(s.SortedDirection); // button 0 kept the direction its own sorter had
        s.Click(7); // no such button: nothing changes
        Assert.Equal(0, s.Sorted);
    }

    [Fact]
    public void NameIsCaseInsensitiveCLocaleWithShorterFirst()
    {
        Assert.Equal(0, WcsICmp("ABC", "abc"));
        Assert.True(WcsICmp("ab", "abc") < 0);
        // C locale folds A–Z to a–z first: '_' (0x5F) sorts before every letter, 'Z' as 'z' (0x7A).
        Assert.True(WcsICmp("_x", "ax") < 0);
        Assert.True(WcsICmp("Zed", "_x") > 0);
        // Non-ASCII letters are not folded.
        Assert.NotEqual(0, WcsICmp("É", "é"));
    }

    [Fact]
    public void TiesGoToTheRecordKey()
    {
        // 006fbd70: a zero column difference → *a - *b.
        var list = new[] { E(3, "same"), E(1, "SAME"), E(2, "Same") };
        Assert.Equal(new[] { 1, 2, 3 }, Sort(list, x => x, Column.Name, false).Select(x => x.Key));
        Assert.Equal(new[] { 3, 2, 1 }, Sort(list, x => x, Column.Name, true).Select(x => x.Key));
    }

    [Fact]
    public void PlayersAndMapColumns()
    {
        var list = new[] { E(1, "a", 3, "Zeta", 2), E(2, "b", 1, "alpha", 4), E(3, "c", 2, "Beta") };
        Assert.Equal(new[] { 2, 3, 1 }, Sort(list, x => x, Column.NumberOfPlayers, false).Select(x => x.Key));
        Assert.Equal(new[] { 1, 3, 2 }, Sort(list, x => x, Column.NumberOfPlayers, true).Select(x => x.Key));
        Assert.Equal(new[] { 2, 3, 1 }, Sort(list, x => x, Column.Map, false).Select(x => x.Key));
        Assert.Equal(-2, Difference(list[0], list[1], Column.MapSize));
        // A value our rows lack compares equal: the key decides (ours).
        Assert.Equal(-2, Difference(list[0], list[2], Column.MapSize));
    }

    [Fact]
    public void DescendingIsTheReverseOfAscendingForDistinctKeys()
    {
        var rnd = new Random(5);
        var list = Enumerable.Range(0, 37).Select(i => E(i, ((char)('a' + rnd.Next(5))).ToString(), rnd.Next(4))).ToList();
        foreach (var col in new[] { Column.Name, Column.NumberOfPlayers })
        {
            var up = Sort(list, x => x, col, false);
            var down = Sort(list, x => x, col, true);
            Assert.Equal(up.Select(x => x.Key).Reverse(), down.Select(x => x.Key));
            for (int i = 1; i < up.Count; i++) Assert.True(Difference(up[i - 1], up[i], col) < 0);
        }
    }

    [Fact]
    public void ScreensColumnIds()
    {
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, LobbyColumns.Select(c => (int)c));
        Assert.Equal(new[] { 0, 6, 7, 5, 4 }, DuelLobbyColumns.Select(c => (int)c));
    }
}
