using H5.Assets.Terrain;
using H5.Core.IO;
using H5.Core.Ui;
using H5.Core.Xdb;

namespace H5.Scene.Tests;

/// <summary>Shared install fixture; tests no-op when the original game is not present.</summary>
public sealed class InstallFixture : IDisposable
{
    public PakFileSystem? Fs { get; }
    public XdbLoader? Xdb { get; }

    public InstallFixture()
    {
        try { Fs = PakFileSystem.OpenInstall(GameInstall.Locate()); Xdb = new XdbLoader(Fs); }
        catch (DirectoryNotFoundException) { }
    }

    public void Dispose() => Fs?.Dispose();
}

public class InstallTests(InstallFixture install) : IClassFixture<InstallFixture>
{
    [SkippableFact]
    public void MainMenuLayoutMatchesOriginal()
    {
        Require.Install(install.Xdb);
        var root = new UiLoader(install.Xdb).Load("UI/MainMenu2.(WindowScreen).xdb");
        UiLayout.Apply(root);
        var single = root.Find("SingleGameBtn")!;
        Assert.Equal(new UiRect(738, 491, 229, 34), single.Rect);
        Assert.Equal("single", single.ButtonStates[0].OnEnter.Single().Argument);
        Assert.Equal("Single Player", single.Text?.Raw);
        Assert.Equal("UI/Consts/Tags/menu.txt", single.ButtonStates[0].Visuals["Normal"].TextFormatPath);
    }

    [SkippableFact]
    public void HeroMeetingBackdropHasOneLayerPerPage()
    {
        // H5_Game.exe 006c8330 shows Back_Meet (meeting) or Back_Single and collects its Layer1..Layer5;
        // 006c2710 shows layer i for page i (Army, Inventory, Skills, Abilities, Biography).
        Require.Install(install.Xdb);
        var root = new UiLoader(install.Xdb).Load("UI/HeroScreen3.(WindowScreen).xdb");
        UiLayout.Apply(root);
        string[] pages = { "Army", "Inventory", "Skills", "Abilities", "Biography" };
        foreach (var back in new[] { "Back_Meet", "Back_Single" })
            for (int i = 0; i < pages.Length; i++)
            {
                var layer = root.Find(back)!.Find($"Layer{i + 1}")!;
                Assert.EndsWith($"/{pages[i]}.(WindowSimple).xdb", layer.SourcePath);
            }
        // The two meeting pages and the meeting bookmarks sit side by side inside the 1024-wide backdrop.
        Assert.Equal(1024, root.Find("Back_Meet")!.Rect.W);
        Assert.True(root.Find("HeroPage_Self2")!.Rect.X < root.Find("HeroPage_Meet")!.Rect.X);
        Assert.True(root.Find("HeroPage_Meet")!.Rect.X < root.Find("Bookmarks_HeroMeet")!.Rect.X);
    }

    [SkippableFact]
    public void HeroScreenBookmarksSwitchOnlyFromTheirSecondState()
    {
        // User report: only the first page of the hero screen worked. The bookmarks are AutoChangeState = false, so a
        // click runs the commands of the state the button is in; state 0 (the page shown, 006c2710 sets vf 0xc(!shown))
        // has none and state 1 sends "bookmark" with the page number. HeroScreen.BookmarkState gives 0 / 1 accordingly.
        // The hire screen's tabs follow the same rule (006dee30: vf 0xc(i != selected)).
        Require.Install(install.Xdb);
        var root = new UiLoader(install.Xdb).Load("UI/HeroScreen3.(WindowScreen).xdb");
        string[] bookmarks = { "Army", "Invertory", "Skills", "Abilities", "Biography" };
        foreach (var group in new[] { "Bookmarks_HeroSingle", "Bookmarks_HeroMeet" })
            for (int i = 0; i < bookmarks.Length; i++)
            {
                var b = root.Find(group)!.Find(bookmarks[i])!;
                Assert.False(b.AutoChangeState);
                Assert.Empty(b.ButtonStates[0].OnEnter);
                var send = Assert.Single(b.ButtonStates[1].OnEnter);
                Assert.Equal("bookmark", send.Argument);
                Assert.Equal(i + 1, send.IntParam);
            }
        var hire = new UiLoader(install.Xdb).Load("UI/HireCreatures.(WindowScreen).xdb");
        foreach (var tab in new[] { "dwellings", "creature", "hire_from_castles", "hire_from_dwellings", "caravans_info" })
        {
            var b = hire.Find("tabs")!.Find(tab)!;
            Assert.False(b.AutoChangeState);
            Assert.Empty(b.ButtonStates[0].OnEnter);
            Assert.Contains(b.ButtonStates[1].OnEnter, c => c.Argument == tab); // MMH55 also hides hire_to_caravan_window there
        }
    }

    [SkippableFact]
    public void FontsDecode()
    {
        Require.Install(install.Xdb);
        var table = UiFontTable.Load(install.Xdb);
        Assert.Equal(14, table.Fonts.Count);
        var header = table.Find("Header", 28)!; // h2 asks for 28; nearest atlas
        Assert.True(header.Glyphs.Count > 200);
        var s = header.Glyph('S')!.Value;
        Assert.True(s.Advance > 0 && s.Width >= s.B);
    }

    [SkippableFact]
    public void MarkupExpandsMacrosToFontAndColor()
    {
        Require.Install(install.Xdb);
        var runs = new UiMarkup(install.Xdb).Parse("<menu>Quit");
        var r = Assert.Single(runs);
        Assert.Equal("Header", r.Style.Face);
        Assert.Equal(28, r.Style.Size);
        Assert.Equal(0xFF294761u, r.Style.Color);
    }

    [SkippableFact]
    public void AllTerrainsDecode()
    {
        Require.Install(install.Fs);
        var files = install.Fs.Paths.Where(p => p.EndsWith("Terrain.bin", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(files.Count > 250);
        foreach (var p in files)
        {
            var t = TerrainReader.Read(install.Fs.ReadAllBytes(p));
            Assert.Equal(t.TilesX + 1, t.Heights.Width);
            Assert.All(t.Layers, l => Assert.Equal(t.TilesX + 1, l.Weights.Width));
        }
    }

    [SkippableFact]
    public void BeachArenaHasExpectedLayers()
    {
        Require.Install(install.Fs);
        var t = TerrainReader.Read(install.Fs.ReadAllBytes("Maps/CombatArenas/Beach_Grass_Small_01/GroundTerrain.bin"));
        Assert.Equal((72, 72), (t.TilesX, t.TilesY));
        Assert.Equal(5, t.Layers.Count);
        Assert.Equal("MapObjects/_(AdvMapTile)/Grass/Dark_Grass.xdb", t.Layers[0].TilePath, ignoreCase: true);
        Assert.All(t.Layers[0].Weights.Data, w => Assert.Equal(255, w));
    }
}
