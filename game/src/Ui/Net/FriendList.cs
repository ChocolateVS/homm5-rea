using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;
using FileAccess = Godot.FileAccess;

namespace H5Reborn.Ui.Net;

/// <summary>
/// The lobby's Friend List. The original keeps it on ubi.com (NUbi friends service: FriendsSend_AddFriend /
/// FriendsSend_DelFriend, CStateLoggedIn::ProcessAddToFriends / ProcessRemoveFromFriends); ours keeps the names per
/// profile in user data (friends.json in the profile's folder), since our servers have no accounts.
/// </summary>
public static class FriendList
{
    static string File => $"{Profiles.ProfileManager.CurrentDir}/friends.json";

    public static List<string> Load()
    {
        try
        {
            if (!FileAccess.FileExists(File)) return new();
            using var f = FileAccess.Open(File, FileAccess.ModeFlags.Read);
            return f == null ? new() : JsonSerializer.Deserialize<List<string>>(f.GetAsText()) ?? new();
        }
        catch (Exception e) { GD.Print($"[UI] friends: {e.Message}"); return new(); }
    }

    public static bool Contains(string name) => Load().Contains(name);

    /// <summary>Adds or removes a name; false when it could not be stored (the cant_add / cant_remove box, 006ffa70).</summary>
    public static bool Set(string name, bool friend)
    {
        var list = Load();
        if (friend == list.Contains(name)) return true;
        if (friend) list.Add(name); else list.Remove(name);
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(Profiles.ProfileManager.CurrentDir);
            using var f = FileAccess.Open(File, FileAccess.ModeFlags.Write);
            if (f == null) return false;
            f.StoreString(JsonSerializer.Serialize(list));
            return true;
        }
        catch (Exception e) { GD.Print($"[UI] friends: {e.Message}"); return false; }
    }
}
