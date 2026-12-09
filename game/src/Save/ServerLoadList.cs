using System.Text.Json.Nodes;
using H5.Net;
using H5.Save;
using H5Reborn.Ui;
using H5Reborn.Ui.Net;

namespace H5Reborn.Save;

/// <summary>
/// Load on the Online path's network set-up screen: the network load list (CLoadScreen&lt;SLanSaveHeaderInfo&gt;, the stock
/// UI/Load window that Load opens on UI/MPCreate) filled with the online server's saves (docs/MULTIPLAYER.md "Saving network
/// games", `ListSaves` → `SaveList`: the players' ordered saves and each running game's autosave) instead of the profile's.
/// Load creates the room from the save (`CreateRoom` settings `{"load": id}`; the players re-take their saved seats by
/// name); Delete (`DeleteSave`, answered with a fresh list) is enabled only for saves the player is in (`mine`), as the
/// server allows. The rows show the save's name and time; the info panel its map, players, size and difficulty (the
/// server's list has no map description or screenshot).
/// </summary>
public static class ServerLoadList
{
    public const string Mode = "adventure";

    /// <summary>The list's entries from a SaveList (FileName = the server's save id).</summary>
    public static List<(SaveEntry Entry, JsonObject Save)> Entries(SaveList list) =>
        list.Saves.OfType<JsonObject>().Select(o =>
        {
            DateTime.TryParse((string?)o["savedUtc"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var t);
            var header = new SaveHeader
            {
                Name = (string?)o["name"] ?? "", Kind = SaveKind.Multiplayer, SavedUtc = t,
                MapName = (string?)o["mapName"] ?? (string?)o["map"] ?? "", MapSize = (int?)o["mapSize"] ?? -1,
                Players = (o["players"] as JsonArray)?.Count ?? -1, Difficulty = (int?)o["difficulty"] ?? -1,
                Day = (int?)o["day"] ?? 0, StateHash = (string?)o["hash"] ?? "",
            };
            return (new SaveEntry((string?)o["id"] ?? "", header), o);
        }).ToList();

    public static Godot.Control Open(Action<string, JsonObject> load)
    {
        var lobby = LobbyService.Instance;
        var saves = new List<(SaveEntry Entry, JsonObject Save)>();
        SaveLoadScreen? s = null;
        void OnMessage(Message m)
        {
            if (m is SaveList { Mode: Mode } l && s != null && Godot.GodotObject.IsInstanceValid(s))
            {
                saves = Entries(l);
                s.Reload();
            }
        }
        s = new SaveLoadScreen(SaveLoadScreen.Mode.Load, null, null, () => UiNavigator.CloseOverlay(s!), network: true,
            onLoad: e => { if (saves.FirstOrDefault(x => x.Entry.FileName == e.FileName).Save is { } o) load(e.FileName, o); })
        {
            ExternalSource = () => saves.Select(x => x.Entry).ToList(),
            ExternalCanDelete = e => saves.FirstOrDefault(x => x.Entry.FileName == e.FileName).Save?["mine"] is JsonValue v && v.TryGetValue<bool>(out var b) && b,
            ExternalDelete = e => lobby.Send(new DeleteSave(Mode, e.FileName)),
        };
        s.Reload();
        lobby.MessageReceived += OnMessage;
        s.TreeExiting += () => lobby.MessageReceived -= OnMessage;
        lobby.Send(new ListSaves(Mode));
        return s;
    }
}
