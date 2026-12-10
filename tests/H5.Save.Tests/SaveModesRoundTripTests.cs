using System.Collections;
using System.Reflection;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Xdb;
using H5.Scripting.Runtime;

namespace H5.Save.Tests;

/// <summary>
/// Save → load round trips in every kind of game this client saves (single, hot-seat, campaign mission with its map
/// scripts and a carried hero, a pending battle as "save before combat" writes it): the restored state must hash like
/// the saved one, the map the save reopens must end up equal to the played map (nothing the game changed on the map
/// lives outside the save), and both games must go on identically. The network host's save is covered by
/// H5.AdvNet.Tests NetSaveTests.
/// </summary>
[Collection("save")]
public class SaveModesRoundTripTests(Fixture f)
{
    sealed record Game(Adventure.Engine.Adventure G, AdventureScripting? Host, AdvMap Map, MapFiles Files);

    Game Start(string mode)
    {
        bool campaign = mode == "campaign";
        var (files, map) = f.Open(campaign ? "A2C1M1" : "A2M1");
        var setup = mode == "hotseat" ? GameSetup.AllPlayers(map, 2, 31) : GameSetup.AllPlayers(map, 1, 17);
        setup.Campaign = campaign;
        var g = Adventure.Engine.Adventure.NewGame(f.Db, map, setup).Game;
        AdventureScripting? host = null;
        if (campaign)
        {
            // A hero carried from an earlier mission (record with its on-learn block) and the mission's script.
            int human = g.S.Players.First(p => p.Human).Index;
            var h = g.S.Heroes.First(x => x.Alive && x.Owner == human);
            var r = CampaignHeroRecord.From(h);
            r.Experience = f.Core.Experience.For(6);
            r.PerkRewardsClaimed.Add("HERO_SKILL_STUDENT_AWARD");
            r.LearningStats.Add("Knowledge");
            g.ApplyCampaignRecord(h, r);
            host = AdventureScripting.Create(g, files, new EnumTables(f.Fs), new SharedCatalog(new XdbLoader(f.Fs)));
            host.AutoAnswerUi = true;
            host.Start(map.ScriptPath, map.ScriptSource);
        }
        return new Game(g, host, map, files);
    }

    static void Play(Game x, int turns, ulong seed)
    {
        var bot = new SimpleAdventureBot();
        for (int t = 0; t < turns && !x.G.S.Finished; t++)
        {
            if (x.Host != null) for (int guard = 0; x.Host.World.GameBlocked && guard < 3000; guard++) x.Host.Tick();
            bot.PlayTurn(x.G, seed * 1000003UL + (ulong)t);
            x.Host?.Tick(20);
        }
    }

    SaveArchive Save(Game x, string mode) => SaveArchive.FromBytes(AdventureSave.Capture(new AdventureSave.CaptureInput
    {
        Game = x.G, Map = AdventureSave.SpecFor(x.Map), Name = mode, Scripts = x.Host?.Save(),
        Kind = mode switch { "campaign" => SaveKind.Campaign, "hotseat" => SaveKind.HotSeat, _ => SaveKind.Scenario },
    }).ToBytes());

    Game Load(SaveArchive save, Game original)
    {
        var (files, map) = f.Reopen(save.Header.Map);
        var g = AdventureSave.Restore(save, f.Db, map);
        AdventureScripting? host = null;
        if (save.GetText(AdventureSave.ScriptsPart) is { } scripts)
        {
            host = AdventureScripting.Create(g, files, new EnumTables(f.Fs), new SharedCatalog(new XdbLoader(f.Fs)));
            host.AutoAnswerUi = true;
            host.Load(scripts);
            Assert.Equal(original.Host!.ComputeHash(), host.ComputeHash());
        }
        Assert.Equal(original.G.S.ComputeHash(), g.S.ComputeHash());
        AssertSameMap(original.Map, map);
        return new Game(g, host, map, files);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("hotseat")]
    [InlineData("campaign")]
    public void SaveLoadKeepsEveryFieldAndContinuesIdentically(string mode)
    {
        var a = Start(mode);
        Play(a, 6, 5);
        Assert.Null(AdventureSave.CannotSaveReason(a.G));
        var b = Load(Save(a, mode), a);
        Play(a, 8, 41);
        Play(b, 8, 41);
        Assert.Equal(a.G.S.ComputeHash(), b.G.S.ComputeHash());
        if (a.Host != null) Assert.Equal(a.Host.ComputeHash(), b.Host!.ComputeHash());
        AssertSameMap(a.Map, b.Map);
    }

    /// <summary>
    /// Save before combat (005a5d90 → CSavesCreator vf 0x1c): the save holds the pending battle, which is fought again
    /// after loading; both copies resolve it alike and go on identically.
    /// </summary>
    [Fact]
    public void SaveWithAPendingBattleResolvesItAlike()
    {
        var a = Start("single");
        Game? b = null;
        a.G.CommandSink = c =>
        {
            var r = a.G.Apply(c);
            if (b == null && a.G.S.Battle != null && a.G.S.Choice == null)
            {
                b = Load(Save(a, "battle"), a);
                Assert.NotNull(b.G.S.Battle);
                Assert.True(a.G.Apply(QuickCombat.Resolve(a.G, 777)).Ok);
                Assert.True(b.G.Apply(QuickCombat.Resolve(b.G, 777)).Ok);
                Assert.Equal(a.G.S.ComputeHash(), b.G.S.ComputeHash());
                throw new Stop();   // both go on from here alike
            }
            return r;
        };
        try { for (int t = 0; t < 30 && !a.G.S.Finished; t++) new SimpleAdventureBot().PlayTurn(a.G, 9000UL + (ulong)t); }
        catch (Stop) { }   // hygiene: the sink's own signal; "b was loaded" is asserted next
        Assert.NotNull(b);
        a.G.CommandSink = null;
        Play(a, 5, 63);
        Play(b!, 5, 63);
        Assert.Equal(a.G.S.ComputeHash(), b!.G.S.ComputeHash());
    }

    sealed class Stop : Exception { }

    // ------------------------------------------------------------------ map comparison

    /// <summary>
    /// Every field of the played map that differs from the map a save reopens (restored over it): a difference is game
    /// state kept on the map instead of in the saved state, i.e. lost by a save.
    /// </summary>
    static void AssertSameMap(AdvMap played, AdvMap reopened)
    {
        var d = MapDifferences(played, reopened);
        Assert.True(d.Count == 0, string.Join(" | ", d));
    }

    static List<string> MapDifferences(AdvMap played, AdvMap reopened)
    {
        var diffs = new List<string>();
        Compare(played, reopened, "map", diffs, new HashSet<(object, object)>(PairComparer.Instance), 0);
        return diffs.Take(20).ToList();
    }

    sealed class PairComparer : IEqualityComparer<(object, object)>
    {
        public static readonly PairComparer Instance = new();
        public bool Equals((object, object) x, (object, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);
        public int GetHashCode((object, object) p) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Item1),
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Item2));
    }

    static void Compare(object? a, object? b, string path, List<string> diffs, HashSet<(object, object)> seen, int depth)
    {
        if (diffs.Count > 40 || depth > 12) return;
        if (a == null || b == null)
        {
            if (a != null || b != null) diffs.Add($"{path}: {a ?? "null"} vs {b ?? "null"}");
            return;
        }
        var t = a.GetType();
        if (t != b.GetType()) { diffs.Add($"{path}: type {t.Name} vs {b.GetType().Name}"); return; }
        if (t.IsPrimitive || t.IsEnum || a is string or decimal or DateTime or Guid)
        {
            if (!a.Equals(b)) diffs.Add($"{path}: {a} vs {b}");
            return;
        }
        if (a is Delegate || a is Type || a is Stream || a is MemberInfo) return;
        if (!t.IsValueType && !seen.Add((a, b))) return;
        if (a is IDictionary da && b is IDictionary db)
        {
            if (da.Count != db.Count) { diffs.Add($"{path}: {da.Count} entries vs {db.Count}"); return; }
            foreach (DictionaryEntry e in da)
            {
                if (!db.Contains(e.Key)) { diffs.Add($"{path}[{e.Key}]: missing"); continue; }
                Compare(e.Value, db[e.Key], $"{path}[{e.Key}]", diffs, seen, depth + 1);
            }
            return;
        }
        if (a is IEnumerable ea && b is IEnumerable eb)
        {
            var la = ea.Cast<object?>().ToList();
            var lb = eb.Cast<object?>().ToList();
            if (la.Count != lb.Count) { diffs.Add($"{path}: {la.Count} items vs {lb.Count}"); return; }
            if (a is ISet<string> || t.Name.StartsWith("HashSet"))
            {
                var sa = la.Select(x => x?.ToString()).Order().ToList();
                var sb = lb.Select(x => x?.ToString()).Order().ToList();
                if (!sa.SequenceEqual(sb)) diffs.Add($"{path}: set differs");
                return;
            }
            for (int i = 0; i < la.Count; i++) Compare(la[i], lb[i], $"{path}[{i}]", diffs, seen, depth + 1);
            return;
        }
        if (t.Namespace?.StartsWith("H5") != true && !t.IsValueType) return;
        for (var ty = t; ty != null && ty != typeof(object); ty = ty.BaseType)
            foreach (var fi in ty.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                // Lazily built lookups (null until first asked for) are not state.
                if (fi.Name.StartsWith("_") && (fi.GetValue(a) == null || fi.GetValue(b) == null)) continue;
                if (fi.FieldType.IsPointer) continue;
                Compare(fi.GetValue(a), fi.GetValue(b), $"{path}.{fi.Name.Replace("k__BackingField", "").Trim('<', '>')}", diffs, seen, depth + 1);
            }
    }
}
