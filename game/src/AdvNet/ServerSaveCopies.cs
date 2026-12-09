using Godot;
using H5.Net;
using H5.Save;
using H5Reborn.Ui.Net;

namespace H5Reborn.AdvNet;

/// <summary>
/// The player's own copy of a network save written by a dedicated server (docs/MULTIPLAYER.md "Saving network games").
/// In the exe the save is a world command every machine executes (CMPSaveWorldCmd, vtable 00e487a0, execute 008256a0):
/// each one writes the save into its own list, under the ordered name or, when its list already has that name, the
/// name + "_2", "_3", … (00825830 / 00825a80, format "_%d" at 00e48904). Here the server writes it and announces it
/// with its id in the "saved" notice; this fetches the same file (GetSave → SaveData) into the profile, so the
/// player can also reload it as a host of its own. A player's own host keeps writing into its own profile instead.
/// </summary>
public static class ServerSaveCopies
{
    static readonly HashSet<string> _asked = new();
    static LobbyService? _hooked;

    /// <summary>Called for a "saved" notice that carries the server's save id.</summary>
    public static void Offer(string id)
    {
        var lobby = LobbyService.Instance;
        if (lobby.IsHosting) return;   // our own host already wrote it into this profile
        if (_hooked != lobby)
        {
            lobby.MessageReceived += OnMessage;
            _hooked = lobby;
        }
        lock (_asked) if (!_asked.Add(id)) return;
        lobby.Send(new GetSave("adventure", id));
    }

    static void OnMessage(Message m)
    {
        if (m is not SaveData { Mode: "adventure" } d) return;
        lock (_asked) if (!_asked.Remove(d.Id)) return;   // asked by someone else (e.g. the Online screen)
        if (d.Data == null) { GD.PushWarning($"[advnet] server save {d.Id}: {d.Error}"); return; }
        try
        {
            var archive = SaveArchive.FromBytes(Convert.FromBase64String(d.Data));
            var storage = H5Reborn.Save.SaveManager.Storage;
            archive.Header.Name = UniqueName(storage, archive.Header.Name);
            storage.Write(SaveSlots.NextFileName(storage), archive.ToBytes());
            GD.Print($"[advnet] kept a copy of the server's save '{archive.Header.Name}'");
        }
        catch (Exception e) { GD.PushWarning($"[advnet] server save {d.Id} not kept: {e.Message}"); }
    }

    /// <summary>The name, or name_2, name_3, … when this profile already has a save of that name (00825a80).</summary>
    static string UniqueName(ISaveStorage storage, string name)
    {
        var names = SaveSlots.List(storage).Select(e => e.Header.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(name)) return name;
        for (int i = 2; ; i++)
            if (!names.Contains($"{name}_{i}")) return $"{name}_{i}";
    }
}
