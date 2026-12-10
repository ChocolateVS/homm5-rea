using System.Text;
using System.Text.Json.Nodes;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Xdb;
using H5.Scripting.Runtime;

namespace H5.Save.Tests;

/// <summary>
/// Saves made by earlier builds keep loading (AdvStateCompat). Fixtures/OldSaves holds saves written by older builds
/// (single, hot-seat, campaign mission and network host saves on stock and MMH 5.5 data; name: build-data-mode.sav)
/// with the game's text and the script state taken out (rumours, descriptions, names with spaces; the scripts part
/// holds the game's Lua sources), so they carry only the rules state. Each must restore with every saved value, play
/// on, and save / load again in today's format. Set H5_SAVE_CORPUS to a folder of complete saves (scripts included,
/// e.g. a profile's saves folder copy) to check those too, scripts restored.
/// </summary>
[Collection("save")]
public class OldSaveCompatTests(Fixture f)
{
    static string FixtureDir => Path.Combine(AppContext.BaseDirectory, "Fixtures", "OldSaves");

    public static IEnumerable<object[]> Fixtures() =>
        Directory.GetFiles(FixtureDir, "*.sav").Select(p => new object[] { Path.GetFileName(p) }).OrderBy(x => (string)x[0]);

    [SkippableTheory]
    [MemberData(nameof(Fixtures))]
    public void OldSaveLoadsAndPlaysOn(string file)
    {
        bool mmh55 = file.Split('-')[1] == "mmh55";
        Require.That(mmh55 == f.Install.IsMmh55, $"a {(mmh55 ? "MMH 5.5" : "stock 3.1")} save: its state names that data set's records (this run: {Require.DataSet})");
        CheckSave(SaveArchive.FromBytes(File.ReadAllBytes(Path.Combine(FixtureDir, file))), scripts: false);
    }

    [SkippableFact]
    public void LocalCorpusLoads()
    {
        var dir = Require.OptIn("H5_SAVE_CORPUS", "a folder of complete saves");
        Assert.True(Directory.Exists(dir), "H5_SAVE_CORPUS: no such folder: " + dir);
        var fp = f.Install.DataFingerprint();
        var failures = new List<string>();
        int checkedCount = 0;
        foreach (var path in Directory.GetFiles(dir, "*.sav", SearchOption.AllDirectories).Order())
        {
            var save = SaveArchive.FromBytes(File.ReadAllBytes(path));
            // Network saves carry no fingerprint: take the data set from the folder name (…/stock/…, …/mmh55/…).
            bool ours = save.Header.DataFingerprint.Length > 0 ? save.Header.DataFingerprint == fp
                : path.Replace('\\', '/').Contains(f.Install.IsMmh55 ? "/mmh55/" : "/stock/");
            if (!ours) continue;
            try { CheckSave(save, scripts: true); checkedCount++; }
            catch (Exception e) { failures.Add($"{path}: {e.GetType().Name}: {e.Message}"); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.True(checkedCount > 0, "no save of this data set in " + dir);
    }

    void CheckSave(SaveArchive save, bool scripts)
    {
        var (files, map) = f.Reopen(save.Header.Map);
        Adventure.Engine.Adventure g;
        if (save.Header.Kind == SaveKind.Multiplayer && save.Parts.ContainsKey(H5.AdvNet.NetSave.Part))
        {
            var net = H5.AdvNet.NetSave.FromArchive(save);
            g = new Adventure.Engine.Adventure(f.Db, map, AdvStateCompat.Read(net.State, null));
            Assert.NotEmpty(net.Humans);
        }
        else g = AdventureSave.Restore(save, f.Db, map);
        Assert.Equal(save.Header.Day, g.S.Day);

        AdventureScripting? host = null;
        if (scripts && save.GetText(AdventureSave.ScriptsPart) is { } lua)
        {
            host = AdventureScripting.Create(g, files, new EnumTables(f.Fs), new SharedCatalog(new XdbLoader(f.Fs)));
            host.AutoAnswerUi = true;
            host.Load(lua);
        }

        // Plays on, then saves and loads in today's format exactly.
        var bot = new SimpleAdventureBot();
        for (int t = 0; t < 3 && !g.S.Finished; t++)
        {
            if (host != null) for (int guard = 0; host.World.GameBlocked && guard < 3000; guard++) host.Tick();
            bot.PlayTurn(g, 4242UL + (ulong)t);
            host?.Tick(20);
        }
        if (AdventureSave.CannotSaveReason(g) != null) return;
        var again = SaveArchive.FromBytes(AdventureSave.Capture(new AdventureSave.CaptureInput
        {
            Game = g, Map = AdventureSave.SpecFor(map), Name = "again", Scripts = host?.Save(),
        }).ToBytes());
        var (_, map2) = f.Reopen(again.Header.Map);
        Assert.Equal(g.S.ComputeHash(), AdventureSave.Restore(again, f.Db, map2).S.ComputeHash());
    }

    // ------------------------------------------------------------------ the upgrades and the checks, on today's state

    (Adventure.Engine.Adventure G, AdvMap Map) NewGame()
    {
        var (_, map) = f.Open("A2M1");
        return (Adventure.Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 1, 17)).Game, map);
    }

    static SaveHeader HeaderFor(string json) => new() { StateHash = AdvStateCompat.Hash(Encoding.UTF8.GetBytes(json)) };

    [Fact]
    public void FieldsNewerThanTheSaveKeepTheirInitialValues()
    {
        var (g, _) = NewGame();
        var root = JsonNode.Parse(g.S.Serialize())!.AsObject();
        root.Remove("SpawnedMonsters");
        root["Players"]![0]!.AsObject().Remove("VisitedObjects");
        var json = root.ToJsonString();
        var s = AdventureSave.ReadState(HeaderFor(json), json);
        Assert.Empty(s.SpawnedMonsters);
        Assert.Empty(s.Players[0].VisitedObjects);
    }

    [Fact]
    public void DataThisVersionDoesNotReadOrReadsDifferentlyIsRefused()
    {
        var (g, _) = NewGame();
        var json = g.S.Serialize();

        var unknown = JsonNode.Parse(json)!.AsObject();
        unknown["Players"]![0]!.AsObject()["FutureField"] = 5;
        var u = unknown.ToJsonString();
        var e = Assert.Throws<SaveCorruptException>(() => AdventureSave.ReadState(HeaderFor(u), u));
        Assert.Contains("$.Players[0].FutureField", e.Message);

        // A saved value the reader turns into something else (here a set written with a duplicate) is caught too.
        var changed = JsonNode.Parse(json)!.AsObject();
        var visited = changed["Players"]![0]!["VisitedObjects"]!.AsArray();
        visited.Add(7); visited.Add(7);
        var c = changed.ToJsonString();
        Assert.Throws<SaveCorruptException>(() => AdventureSave.ReadState(HeaderFor(c), c));

        // The header's hash belongs to exactly this state JSON.
        Assert.Throws<SaveCorruptException>(() => AdventureSave.ReadState(new SaveHeader { StateHash = g.S.ComputeHash() }, json + " "));
        Assert.Equal(g.S.ComputeHash(), AdventureSave.ReadState(new SaveHeader { StateHash = g.S.ComputeHash() }, json).ComputeHash());
    }

    [Fact]
    public void SeerHutQuestDoneOfOldSavesEndsTheQuestForEveryPlayer()
    {
        var (g, _) = NewGame();
        var root = JsonNode.Parse(g.S.Serialize())!.AsObject();
        var objects = root["Objects"]!.AsObject();
        var key = objects.First().Key;
        var o = objects[key]!.AsObject();
        o.Remove("QuestDoneBy");
        o["QuestDone"] = true;
        var json = root.ToJsonString();
        var s = AdventureSave.ReadState(HeaderFor(json), json);
        Assert.Equal(g.S.Players.Select(p => p.Index).Order(), s.Objects[int.Parse(key)].QuestDoneBy.Order());
    }

    [Fact]
    public void TavernFullArmyOfOldSavesGivesTheOfferedHeroesTheirArmy()
    {
        var (g, map) = NewGame();
        var p = g.S.Players.First(x => x.Tavern.All(t => t != null));
        var root = JsonNode.Parse(g.S.Serialize())!.AsObject();
        var pj = root["Players"]!.AsArray().First(x => (int)x!["Index"]! == p.Index)!.AsObject();
        pj.Remove("TavernArmy");
        pj["TavernFullArmy"] = new JsonArray(true, false);
        var json = root.ToJsonString();
        var save = new SaveArchive { Header = HeaderFor(json) };
        save.SetText(AdventureSave.AdventurePart, json);
        var g2 = AdventureSave.Restore(save, f.Db, map);
        var p2 = g2.S.Players.First(x => x.Index == p.Index);
        Assert.Contains(p2.TavernArmy[0], st => st != null);
        Assert.Equal(1, p2.TavernArmy[1].Count(st => st != null));
        Assert.Equal(1, p2.TavernArmy[1].First(st => st != null)!.Count);
        Assert.DoesNotContain("TavernFullArmy", g2.S.Serialize());
    }

    /// <summary>A save from before the stack objects had ids (Stack.Id, AdvState.NextStackId): every army stack is numbered on loading.</summary>
    [Fact]
    public void StacksOfOldSavesGetTheirIds()
    {
        var (g, map) = NewGame();
        var root = JsonNode.Parse(g.S.Serialize())!.AsObject();
        root.Remove("NextStackId");
        void Strip(JsonNode? army) { foreach (var st in army!.AsArray()) (st as JsonObject)?.Remove("Id"); }
        foreach (var h in root["Heroes"]!.AsArray()) { Strip(h!["Army"]); h.AsObject().Remove("Placements"); }
        foreach (var t in root["Towns"]!.AsArray()) { Strip(t!["Garrison"]); t.AsObject().Remove("Placements"); }
        var json = root.ToJsonString();
        var save = new SaveArchive { Header = HeaderFor(json) };
        save.SetText(AdventureSave.AdventurePart, json);
        var g2 = AdventureSave.Restore(save, f.Db, map);
        var ids = g2.S.Heroes.SelectMany(h => h.Army).Concat(g2.S.Towns.SelectMany(t => t.Garrison)).Where(st => st != null).Select(st => st!.Id).ToList();
        Assert.NotEmpty(ids);
        Assert.DoesNotContain(0, ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(ids.Max(), g2.S.NextStackId);
    }

    [Fact]
    public void DaysWithoutTownOfOldSavesStartsTheTownTimerThatManyDaysBack()
    {
        var (g, map) = NewGame();
        g.S.Day = 10;
        var root = JsonNode.Parse(g.S.Serialize())!.AsObject();
        root.Remove("Objectives");
        root["Players"]![0]!.AsObject()["DaysWithoutTown"] = 3;
        root["Players"]![1]!.AsObject()["DaysWithoutTown"] = -1;
        var json = root.ToJsonString();
        var save = new SaveArchive { Header = HeaderFor(json) };
        save.SetText(AdventureSave.AdventurePart, json);
        var g2 = AdventureSave.Restore(save, f.Db, map);
        Assert.NotNull(g2.S.Objectives);
        int p0 = g2.S.Players[0].Index;
        // CAPTURE_ANY_TOWN_IN_WEEK (kind 9): the town timer of the player who had been without a town for 3 days.
        var timers = g2.S.Objectives!.Where(o => o.Kind == 9).ToList();
        if (map.DieInWeekWithoutTowns) Assert.Contains(timers, o => o.Player == p0);
        foreach (var o in timers) Assert.Equal(o.Player == p0 ? 7 : 10, o.InnerStart);
        Assert.DoesNotContain("DaysWithoutTown", g2.S.Serialize());
    }
}
