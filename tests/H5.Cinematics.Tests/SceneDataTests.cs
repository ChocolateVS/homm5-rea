using System.Numerics;
using H5.Assets.Scenes;
using H5.Core.IO;
using H5.Core.Xdb;

namespace H5.Cinematics.Tests;

public sealed class GameFixture : IDisposable
{
    public PakFileSystem Fs { get; }
    public XdbLoader Xdb { get; }
    public GameInstall Install { get; }

    public GameFixture()
    {
        Install = GameInstall.Locate();
        Fs = PakFileSystem.OpenInstall(Install);
        Xdb = new XdbLoader(Fs);
    }

    public void Dispose() => Fs.Dispose();
}

public class CameraPosTests
{
    static void Near(Vector3 a, Vector3 b) => Assert.True(Vector3.Distance(a, b) < 1e-4f, $"{a} != {b}");

    [Fact]
    public void ZeroAnglesLookAlongPlusY()
    {
        var c = CameraPos.Default with { Yaw = 0, Pitch = 0, Rod = 10, Anchor = new Vector3(5, 5, 1) };
        Near(c.Forward, Vector3.UnitY);
        Near(c.Up, Vector3.UnitZ);
        Near(c.Eye, new Vector3(5, -5, 1));
    }

    [Fact]
    public void NegativePitchLooksDownAndForwardMatchesQuaternion()
    {
        var c = CameraPos.Default with { Yaw = 5.39963f, Pitch = -0.713758f, Rod = 53.4476f };
        Assert.True(c.Forward.Z < -0.6f);
        // The analytic forward equals the exe's quaternion order applied to the +Y axis.
        Near(c.Forward, Vector3.Transform(Vector3.UnitY, c.Rotation));
        Assert.True(c.Eye.Z > 30); // the adventure-dialog camera of A2C1M1 sits high above the map
    }

    [Fact]
    public void DialogCameraFollowsTheExe()
    {
        // 0076c8a3..: Direction 0 turns towards decreasing yaw, Direction 1 towards increasing, Circles adds turns.
        var a = CameraPos.Default with { Yaw = 0.1f };
        var b = CameraPos.Default with { Yaw = 6.2f };
        Near(CameraPos.DialogLerp(a, b, 1f, false, 0, 0).Yaw, 6.2f);
        Near(CameraPos.DialogLerp(a, b, 0f, false, 0, 0).Yaw, 0.1f + 6.2831855f);
        Near(CameraPos.DialogLerp(a, b, 0.5f, false, 1, 0).Yaw, 3.15f);
        Near(CameraPos.DialogLerp(a, b, 1f, false, 1, 1).Yaw, 6.2f + 6.2831855f);
        Near(CameraPos.DialogLerp(a, b, 1f, true, 0, 0).Yaw, 0.1f);
        // 0076c4f0 ease: 0 -> 0, 0.5 -> 0.5, 1 -> 1, symmetric.
        Near(CameraPos.DialogEase(0f), 0f); Near(CameraPos.DialogEase(0.5f), 0.5f); Near(CameraPos.DialogEase(1f), 1f);
        // 0076c6d0 with MMH C6/M1/D1's Zehir camera: Diff (73,73,0) is the speaker's spot, CorrectionRot cancels Rot.
        var z = CameraPos.Default with { Rod = 7.46678f, Pitch = 0.0808397f, Yaw = 1.93426f, Anchor = new Vector3(0, 0, 4.5f) };
        var r = CameraPos.DialogResolve(z, 1.5708f, new Vector3(73, 73, 0), 1.5708f, 0.1f);
        Near(r.Anchor, new Vector3(73, 73, 4.4f));
        Near(r.Yaw, 1.93426f);
        var t = CameraPos.DialogResolve(z with { Anchor = new Vector3(1, 0, 0) }, 0, Vector3.Zero, MathF.PI / 2, 0);
        Near(t.Anchor, new Vector3(0, 1, 0));
    }

    static void Near(float a, float b) => Assert.InRange(a, b - 1e-3f, b + 1e-3f);
}

public class CampaignTests(GameFixture g) : IClassFixture<GameFixture>
{
    [StockFact("asserts the stock campaign list A2C0..A2C3; MMH 5.5 lists other campaigns")]
    public void StandardSetLoadsAllStockCampaigns()
    {
        var set = CampaignLoader.LoadStandardSet(g.Xdb);
        Assert.Equal(new[] { "A2C0", "A2C1", "A2C2", "A2C3" }, set.Select(c => c.InternalName));
        foreach (var c in set)
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Name), $"{c.InternalName} has no name");
            Assert.NotEmpty(c.Missions);
            foreach (var m in c.Missions)
            {
                Assert.True(g.Fs.Exists(m.MapTag), $"{c.InternalName} mission {m.Index}: missing {m.MapTag}");
                Assert.False(string.IsNullOrWhiteSpace(m.Name), $"{c.InternalName} mission {m.Index} has no name");
                Assert.StartsWith(c.InternalName, m.MapId);
            }
        }
        // A2C1 depends on the prologue and carries Ornella to mission 2.
        var c1 = set.Single(c => c.InternalName == "A2C1");
        Assert.Contains(c1.DependentCampaigns, d => d.EndsWith("A2C0.(Campaign).xdb", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(c1.Missions[0].HeroesPool, h => h.HeroScriptName == "OrnellaNecro" && h.TargetMission == 2);
        Assert.Contains(c1.Missions[0].Bonuses, b => b.Type == "E_BONUS_CREATURE" && b.Creature == "CREATURE_VAMPIRE" && b.Count == 10);
    }

    [Fact]
    public void HeroesPoolTargetsAreZeroBasedMissions()
    {
        var set = CampaignLoader.LoadStandardSet(g.Xdb);
        var c1 = set.Single(c => c.InternalName == "A2C1");
        // A2C1M1 sends Ornella to mission index 2 (A2C1M3), A2C1M2 sends Arantir there too.
        var t = c1.CarryTarget(c1.Missions[0].HeroesPool.Single(h => h.HeroScriptName == "OrnellaNecro"), set)!.Value;
        Assert.Same(c1, t.Campaign);
        Assert.Equal("A2C1M3", t.Campaign.Missions[t.Mission].MapId);
        // A2C2M4 sends Kujin to A2C3 mission index 3 (A2C3M4, the last mission).
        var c2 = set.Single(c => c.InternalName == "A2C2");
        var k = c2.CarryTarget(c2.Missions[3].HeroesPool.Single(h => h.HeroScriptName == "Kujin"), set)!.Value;
        Assert.Equal("A2C3M4", k.Campaign.Missions[k.Mission].MapId);
        // Every stock entry names an existing mission (0045f460 drops out-of-range targets).
        foreach (var c in set)
            foreach (var m in c.Missions)
                foreach (var h in m.HeroesPool)
                    Assert.NotNull(c.CarryTarget(h, set));
        Assert.Null(c1.CarryTarget(new CarryOverHero("X", null, c1.Missions.Count), set));
    }
}

public class DialogSceneTests(GameFixture g) : IClassFixture<GameFixture>
{
    [Fact]
    public void EveryStockDialogSceneLoadsWithResolvedActors()
    {
        var all = DialogSceneLoader.ListAll(g.Fs);
        Assert.True(all.Count >= 60, $"only {all.Count} scenes");
        int sentences = 0, voiced = 0;
        foreach (var path in all)
        {
            var d = DialogSceneLoader.Load(g.Xdb, path);
            // Only the campaign and single-mission scenes are used by the shipped scripts; the
            // rest (Presentation, For_KRI, FX_Test, A2PWL stub…) point at unshipped test maps.
            bool shipped = path.StartsWith("DialogScenes/A2C", StringComparison.OrdinalIgnoreCase)
                           || path.StartsWith("DialogScenes/A2Single", StringComparison.OrdinalIgnoreCase);
            if (!shipped) continue;
            Assert.True(g.Fs.Exists(d.MapPath), $"{path}: map {d.MapPath} missing");
            Assert.NotEmpty(d.Sentences);
            foreach (var s in d.Sentences)
            {
                sentences++;
                if (s.VoiceHref != null) voiced++;
                if (s.SpeakerId.Length > 0) Assert.True(d.Actors.ContainsKey(s.SpeakerId), $"{path}: speaker {s.SpeakerId} unresolved");
                foreach (var a in s.Animations) Assert.True(d.Actors.ContainsKey(a.ActorId));
            }
            foreach (var a in d.Actors.Values) Assert.True(g.Fs.Exists(a.SharedPath), $"{path}: actor shared {a.SharedPath} missing");
        }
        Assert.True(sentences >= 560, $"sentences {sentences} voiced {voiced}");
        Assert.True(voiced > 350);
    }

    [Fact]
    public void FirstNecromancerSceneMatchesData()
    {
        var d = DialogSceneLoader.Load(g.Xdb, "/DialogScenes/A2C1/M1/S1/DialogScene.xdb#xpointer(/DialogScene)");
        Assert.EndsWith("SmallSpecialArenas/A2C1/M1/S1/map.xdb", d.MapPath);
        var first = d.Sentences[0];
        Assert.Contains("Giovanni", d.Actors[first.SpeakerId].SharedPath);
        Assert.NotNull(first.Camera);
        Assert.Equal(11f, first.Camera!.Start.Pos.Rod);
        Assert.Equal(new Vector3(55, 30, 3.5f), first.Camera.Start.Pos.Anchor);
        Assert.Equal(5f, first.Duration);
        Assert.Contains(first.Animations, a => a.AnimName == "move" && a.MovePoints.Count == 1 && a.MovePoints[0] == new Vector2(29, 13));
        Assert.Equal(2, d.PresentActors.Count);
    }
}

public class MovieListTests(GameFixture g) : IClassFixture<GameFixture>
{
    [Fact]
    public void IntroListParsesAndResolvesShippedMovies()
    {
        var xml = File.ReadAllText(Path.Combine(g.Install.Root, "video", "intro_a1.xml"));
        var list = MovieList.Parse(xml);
        Assert.Equal(new[] { "../video/logo-ubi6", "../video/logo-nival", "../video/claim" }, list.Select(m => m.FileName));
        Assert.All(list, m => Assert.True(m.CanSkipMovie && m.CanSkipSequence));
        Assert.NotNull(MovieList.Resolve(g.Install, list[0].FileName));
        Assert.NotNull(MovieList.Resolve(g.Install, list[1].FileName));
        Assert.Null(MovieList.Resolve(g.Install, list[2].FileName)); // not shipped in this build
        Assert.Empty(MovieList.Parse(File.ReadAllText(Path.Combine(g.Install.Root, "video", "outro_a1.xml"))));
    }
}

public class DialogSceneActorTests(GameFixture g) : IClassFixture<GameFixture>
{
    static bool Campaign(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(path, @"^DialogScenes/(A1C\d|A2C\d|C\d|A1Single|A2Single|Single)/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The C1–C6 / Single scenes keep their actors in files of their own (Isabell.3.xdb#xpointer(/AdvMapHero)) and bring the set's statics in objects.</summary>
    [Fact]
    public void EveryCampaignSceneResolvesItsSpeakersAndProps()
    {
        int scenes = 0, props = 0;
        foreach (var path in DialogSceneLoader.ListAll(g.Fs).Where(Campaign))
        {
            var d = DialogSceneLoader.Load(g.Xdb, path);
            scenes++;
            props += d.Props.Count;
            foreach (var s in d.Sentences)
            {
                var link = s.SpeakerId;
                if (link.Length > 0) Assert.True(d.Actors.ContainsKey(link), $"{path}: speaker {link} unresolved");
            }
            Assert.True(d.Sentences.Count(s => s.SpeakerId.Length > 0) * 2 >= d.Sentences.Count, $"{path}: most lines have no speaker");
            foreach (var a in d.Actors.Values) Assert.True(g.Fs.Exists(a.SharedPath), $"{path}: actor shared {a.SharedPath} missing");
            foreach (var p in d.Props) Assert.True(g.Fs.Exists(p.SharedPath), $"{path}: prop shared {p.SharedPath} missing");
        }
        // Stock ships the A2 (Tribes of the East) scenes only; MMH 5.5 adds the Heroes V and Hammers of Fate campaigns' scenes.
        Assert.True(scenes >= (g.Install.IsMmh55 ? 150 : 30), $"{scenes} scenes");
        Assert.True(props >= (g.Install.IsMmh55 ? 5000 : 0), $"{props} props");
    }

    [SkippableFact]
    public void MmhHeroesVSceneLinksActorsByFileAndBringsItsSet()
    {
        Require.Mmh55("the C1–C6 scenes come with the MMH55 campaign mod");
        var c1 = DialogSceneLoader.Load(g.Xdb, "/DialogScenes/C1/M1/D1/DialogScene.xdb#xpointer(/DialogScene)");
        Assert.Contains("Brem", c1.Actors[c1.Sentences[0].SpeakerId].SharedPath);
        Assert.Contains(c1.Props, p => p.Kind == "AdvMapBuilding" && p.SharedPath.Contains("Sanctuary", StringComparison.OrdinalIgnoreCase));
        Assert.True(c1.Props.Count > 500 && c1.PresentActors.Count > 10, $"{c1.Props.Count} props, {c1.PresentActors.Count} actors");
    }
}
