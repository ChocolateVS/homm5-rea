using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Godot;
using H5.Core.Xdb;
using H5.Save;
using H5Reborn.Campaign;
using H5Reborn.Save;
using H5Reborn.Ui;

namespace H5Reborn.Cinematics;

/// <summary>
/// Dialog Replay (main menu → Options → Combat Replay → LoadReplay → Dialog Replay, 00691fa0 → 007f9480 list kind 7,
/// ID_LOADDIALOGSCENESCREEN / UI/LoadDialogScene): the dialog scenes of UIGameRoot AllDialogScenes the profile has
/// reached, played again on the dialog-scene screen.
/// <para>
/// The list (007e5d80): set A = the map tags of every completed mission (CCampaign vf 0x18 / vf 0x14 in 0076e7d0) of
/// the standard campaigns' progress (0076f380) and of the User Campaign menu's list (0076f3f0(9): the last nine user
/// campaigns); set B (0076f780) = the AdvMapDesc of every Hall of Fame entry whose first result carries the profile's
/// name (0068d560). Each DialogScenesList item (0x28 bytes: Name, Scene, Map +0x18, CutScene) in data order: listed
/// with flag 1 when its Map is in A, else with flag 0 when its map's AdvMapDesc (tag +0x44) is in B; items without a
/// Map are not listed. Every item of both data sets is
/// a single mission (A2S1..A2S5) or a campaign map. Our Hall of Fame keys a map's entry by its label (size short name
/// and map name, as 0068d9e0's kind / prefix / name) and keeps no map reference, so set B is matched by that label.
/// </para>
/// <para>
/// Names (007e62a0): an item's Name text when it has one, else UIGameRoot <c>dialog_scene_name_format</c>
/// "&lt;value=map_name&gt; - Dialog &lt;value=number&gt;" with the map tag's name and the item's 1-based count among the
/// listed items of the same map. Info (007fc8a0 → 007f7380, the load-game panel 007fdb40): the map tag's name and
/// description, the map size class of TileX·TileY (007c4ef0), players = the sum of the tag's teams, difficulty -1
/// (hidden); the thumbnail is ID_DIALOG_SCENE_THUMBNAIL (007e5d80 → the header +0x28). Load (00803fa0: no load_shure,
/// the opener passes +0x298 = 1; 008040e0) → 007f8c80: the list closes (00ac3590 → 00838c10) and the item's Scene opens
/// on the dialog-scene screen (007648c0(scene, 0, 1, 0)); an item without a Scene and with a CutScene opens the
/// cutscene screen (006a2140; no item of the data has one). The scene's end shows the menu again.
/// </para>
/// </summary>
public static class DialogReplays
{
    /// <summary><paramref name="Reached"/>: the item's flag (1 = its map is a completed mission, 0 = a Hall of Fame map).</summary>
    public sealed record Item(string Name, string Scene, string MapTag, bool Reached, SaveHeader Header);

    /// <summary>Set B (0076f780 → 0068d560): the single-scenario Hall of Fame entries whose first result is the profile's.</summary>
    public static HashSet<string> HallOfFameMaps(string profile) =>
        Profiles.HallOfFame.Results().Where(e => !e.Campaign).GroupBy(Profiles.HallOfFame.LabelOf)
            .Where(g => g.First().Name == profile).Select(g => g.Key).ToHashSet();

    static string Norm(string path) => path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <summary>Set A (0076e7d0 over 0076f380 and 0076f3f0(9)): the map tags of the profile's completed missions.</summary>
    public static HashSet<string> CompletedMapTags(CampaignProfile p)
    {
        var set = new HashSet<string>();
        foreach (var c in CampaignFlow.Campaigns.Concat(CampaignFlow.UserMenuCampaigns(p)))
            foreach (var m in c.Missions)
                if (p.IsCompleted(c.InternalName, m.Index) && m.MapTag.Length > 0) set.Add(Norm(m.MapTag));
        return set;
    }

    const string RootPath = "UI/UIGameRoot.(UIGameRoot).xdb";

    /// <summary>The listed items (007e5d80 + 007e62a0) for a set of reached map tags.</summary>
    public static List<Item> List(ISet<string> completedTags, ISet<string> hallOfFameMaps)
    {
        var xdb = Game.Instance.Xdb;
        var result = new List<Item>();
        var root = xdb.Load(RootPath).Root;
        var href = (string?)root?.Element("AllDialogScenes")?.Attribute("href");
        var listPath = XdbRef.Parse(href, RootPath).Path;
        if (string.IsNullOrEmpty(listPath) || !xdb.FileSystem.Exists(listPath)) return result;
        var format = UiGameRoot.Text("dialog_scene_name_format")?.Trim() is { Length: > 0 } f ? f : "<value=map_name> - Dialog <value=number>";
        var counts = new Dictionary<string, int>();
        foreach (var it in xdb.Load(listPath).Root?.Element("Items")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            var mapRef = XdbRef.Parse((string?)it.Element("Map")?.Attribute("href"), listPath).Path;
            if (string.IsNullOrEmpty(mapRef) || !xdb.FileSystem.Exists(mapRef)) continue;   // 00692860 == 0: not listed
            var tag = xdb.Load(mapRef).Root;
            string Text(string el) => (string?)tag?.Element(el)?.Attribute("href") is { Length: > 0 } h
                ? UiResources.Instance.Text(XdbRef.Parse(h, mapRef).Path)?.Trim() ?? "" : "";
            string mapName = Text("NameFileRef");
            int tx = H5.Core.Data.XmlHelpers.IntValue(tag?.Element("TileX")), ty = H5.Core.Data.XmlHelpers.IntValue(tag?.Element("TileY"));
            var hof = Profiles.HallOfFame.Data;
            int size = hof.SizeOf(tx, ty);
            bool reached = completedTags.Contains(Norm(mapRef));
            if (!reached && !hallOfFameMaps.Contains($"{hof.SizeShort(size)} - {mapName}")) continue;
            var scene = (string?)it.Element("Scene")?.Attribute("href") ?? "";
            var sceneRef = XdbRef.Parse(scene, listPath);
            int n = counts[Norm(mapRef)] = counts.GetValueOrDefault(Norm(mapRef)) + 1;
            var nameRef = (string?)it.Element("Name")?.Attribute("href");
            string name = !string.IsNullOrEmpty(nameRef) ? UiResources.Instance.Text(XdbRef.Parse(nameRef, listPath).Path)?.Trim() ?? "" : "";
            if (name.Length == 0) name = format.Replace("<value=map_name>", mapName).Replace("<value=number>", n.ToString());
            int players = tag?.Element("teams")?.Elements("Item").Sum(e => H5.Core.Data.XmlHelpers.IntValue(e)) ?? 0;
            result.Add(new Item(name, sceneRef.IsEmpty ? "" : "/" + sceneRef.Path.TrimStart('/'), mapRef, reached, new SaveHeader
            {
                Name = name, Kind = SaveKind.Scenario, MapName = mapName, MapDescription = Text("DescriptionFileRef"),
                MapSize = size, Players = players, Difficulty = -1,
            }));
        }
        return result;
    }

    /// <summary>Opens the list (00691fa0) over <paramref name="parent"/>; a pick plays the scene there.</summary>
    public static void OpenList(Control parent)
    {
        var items = List(CompletedMapTags(CampaignProfile.Current), HallOfFameMaps(Profiles.ProfileManager.CurrentName));
        GD.Print($"[H5] dialog replay list: {items.Count} item(s) for profile {Profiles.ProfileManager.CurrentName}");
        SaveLoadScreen? list = null;
        list = new SaveLoadScreen(SaveLoadScreen.Mode.LoadDialogScene, null, null, () => list!.QueueFree(),
            onLoad: e =>
            {
                if (!int.TryParse(e.FileName, out var k) || k < 0 || k >= items.Count || items[k].Scene.Length == 0) return;
                var item = items[k];
                GD.Print($"[H5] dialog replay: {item.Name} ({item.Scene})");
                DialogScenePlayer.Open(parent, item.Scene, () => GD.Print("[H5] dialog replay finished"));
            })
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
            ExternalSource = () => items.Select((i, k) => new SaveEntry(k.ToString(), i.Header)).ToList(),
            // Delete stays off (UI/SaveLoad/DialogSceneSpecific/TTDelete: "Dialogs scenes can't be deleted"; the enabling
            // rule 00803060 reads the screen's +0x270, which this opener was not traced to set).
            ExternalCanDelete = _ => false,
        };
        parent.AddChild(list);
        list.Reload();
    }
}
