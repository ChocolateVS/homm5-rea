using System.Text.Json.Nodes;
using H5.Adventure.State;
using H5.Scripting.Runtime;

namespace H5.AdvNet;

/// <summary>
/// Network games: the map script's dialogs go to the players they are for, as H5_Game.exe's world does.
///
/// MessageBox / QuestionBox / TalkBox (natives 005db320 / 005db5f0 …) call IAdventureMap vf 0x2c / 0x30 with a player
/// filter (0 for the plain forms, the script's GetPlayerFilter(...) for the ForPlayers forms). The world (00993210 for
/// the question) builds a CScriptDialogEntry_QuestionBox (ctor 0099b450: text, yes and no callback names; entry kind
/// 0x43, the message box 0x42) and hands it to 00a7d2c0, which offers it to every player 1..8 passing 0098f440:
/// filter &gt; 0 = bit (player − 1) set, filter &lt; 0 = the player's team is −1 − filter, filter 0 = everybody.
/// 00a7d0e0 then sends it to the computer players' AI (004e6d30, which has no case for these kinds: the box is
/// dropped, no callback) and queues it in each human player's dialog log (00a7cd30), shown on that player's machine.
/// Closing the box there (0060cd10 / 0060ce60: yes or no) posts a CRunScriptCallbackCmd (ctor 0060d130, vtable
/// 0x00e0f278: +0x10 callback name; execute 0042a7a0 → vf 0x204) that runs the callback on the world, so every
/// answering player runs it once. Other players are not blocked.
///
/// Here the host keeps each routed request with the human map players that still have to answer it, sends each side
/// its open dialogs in its update ("scriptUi") and runs the callback for every answer ({"$t":"scriptui"}).
/// </summary>
public sealed class ScriptDialogRouter
{
    /// <summary>Requests that are dialog-log entries shown to players (the others stay answered on the host).</summary>
    public static bool Routed(UiRequest r) => r.Kind is "message_box" or "question_box" or "talk_box";

    readonly Dictionary<int, HashSet<int>> _waiting = new();

    /// <summary>Takes up new requests: the human recipients wait for them; one with none is dropped like the AI does.</summary>
    public bool Update(AdventureScripting s, AdvState st, Func<int, bool> isHuman)
    {
        bool changed = false;
        foreach (var req in s.World.PendingUi.Where(Routed).ToList())
        {
            if (_waiting.ContainsKey(req.Id)) continue;
            var to = st.Players.Where(p => p.Alive && isHuman(p.Index) && (req.Players.Count == 0 || req.Players.Contains(p.Index + 1)))
                .Select(p => p.Index).ToHashSet();
            changed = true;
            if (to.Count == 0) s.DropUi(req.Id);
            else _waiting[req.Id] = to;
        }
        foreach (var id in _waiting.Keys.ToList())
            if (!s.World.PendingUi.Any(r => r.Id == id)) _waiting.Remove(id);
        return changed;
    }

    /// <summary>The map players that still have to answer a request (tests / diagnostics).</summary>
    public IReadOnlyCollection<int> WaitingFor(int id) => _waiting.TryGetValue(id, out var w) ? w : Array.Empty<int>();

    /// <summary>The open dialogs of one map player, oldest first; null when none.</summary>
    public JsonArray? For(int mapPlayer, AdventureScripting s, Func<string, string?> readText)
    {
        JsonArray? list = null;
        foreach (var req in s.World.PendingUi.OrderBy(r => r.Id))
        {
            if (!_waiting.TryGetValue(req.Id, out var w) || !w.Contains(mapPlayer)) continue;
            var o = new JsonObject { ["id"] = req.Id, ["kind"] = req.Kind };
            if (req.Kind == "talk_box")
            {
                o["title"] = Text(req.Values.GetValueOrDefault("title", ""), req.Values, readText);
                o["text"] = Text(req.Values.GetValueOrDefault("text", req.Resource), req.Values, readText);
                if (req.Values.TryGetValue("icon", out var icon) && icon.Length > 0) o["icon"] = icon;
            }
            else o["text"] = req.Text.Length > 0 ? req.Text.Trim() : Text(req.Resource, req.Values, readText);
            (list ??= new JsonArray()).Add(o);
        }
        return list;
    }

    /// <summary>A map player's answer: runs the callback (yes or no) once for it; null when accepted.</summary>
    public string? Answer(int mapPlayer, int id, bool yes, AdventureScripting s)
    {
        if (!_waiting.TryGetValue(id, out var w) || !w.Remove(mapPlayer)) return "no such dialog";
        var req = s.World.PendingUi.Find(r => r.Id == id);
        if (req == null) { _waiting.Remove(id); return "no such dialog"; }
        // A message / talk box has only its OK callback.
        bool last = w.Count == 0;
        if (last) _waiting.Remove(id);
        s.AnswerUiOnce(id, yes || req.Kind != "question_box", last, mapPlayer + 1);
        return null;
    }

    static string Text(string resource, IReadOnlyDictionary<string, string> values, Func<string, string?> readText)
    {
        string text = resource;
        if (resource.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) text = readText(resource) ?? resource;
        foreach (var (k, v) in values) text = text.Replace($"<value={k}>", v);
        return text.Trim();
    }
}
