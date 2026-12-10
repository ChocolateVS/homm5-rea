using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace H5.Adventure.State;

/// <summary>
/// Reading an <see cref="AdvState"/> saved by any earlier build of this port. The saved JSON is the state as that build
/// serialised it, so the restored state is checked against the JSON itself, not against a re-serialisation hash: a
/// field added since then is simply absent from the save (it keeps its initial value), while every value the save does
/// hold must come back unchanged. A field that was renamed or changed shape is upgraded here (on the JSON before it is
/// read, or by a never-written legacy property such as <see cref="HeroState.LegacyBackpack"/> plus a step in
/// <c>Adventure</c>'s constructor); a field that was dropped on purpose is listed in <see cref="Retired"/>. Anything
/// else the save holds that this build does not read (a save from a newer build) is a load failure, not silent loss.
/// Damage to the file itself is caught earlier by the save archive's SHA-256 of every part.
/// </summary>
public static class AdvStateCompat
{
    /// <summary>
    /// Property names read by never-written legacy setters (the value lives on in the new field): Heroes[].Backpack (flat
    /// list before the two-row bag, 882d81e), Players[].TavernFullArmy (bool per slot before the slot armies, a2208e4f),
    /// Players[].DaysWithoutTown (the 7-day town loss counter before the objectives system, 6aaa5727).
    /// Carried over without a legacy name: a stack saved before <see cref="Stack.Id"/> existed reads as id 0 and is
    /// numbered by <c>Adventure</c>'s constructor (EnsureStackIds, from <see cref="AdvState.NextStackId"/>).
    /// </summary>
    static readonly HashSet<string> ReadByLegacySetter = new(StringComparer.Ordinal) { "Backpack", "TavernFullArmy", "DaysWithoutTown" };

    /// <summary>
    /// Property names that no longer exist and are dropped on purpose when an old save holds them (none so far). Add a
    /// name here only when the dropped value cannot matter to the game; otherwise upgrade it in <see cref="Upgrade"/>.
    /// </summary>
    public static readonly HashSet<string> Retired = new(StringComparer.Ordinal);

    /// <summary>FNV-1a over UTF-8 bytes, the hash <see cref="AdvState.ComputeHash"/> takes of the serialisation.</summary>
    public static string Hash(ReadOnlySpan<byte> bytes)
    {
        ulong h = 14695981039346656037UL;
        foreach (var b in bytes) { h ^= b; h *= 1099511628211UL; }
        return h.ToString("x16");
    }

    /// <summary>
    /// Reads a saved state. <paramref name="stateHash"/> is the hash recorded with it (the save header's StateHash):
    /// it must be the hash of exactly this JSON (the header and the state part belong together). Throws
    /// <see cref="InvalidDataException"/> when the JSON is not that state or holds data this build cannot restore.
    /// </summary>
    public static AdvState Read(string json, string? stateHash)
    {
        if (stateHash != null && Hash(Encoding.UTF8.GetBytes(json)) != stateHash)
            throw new InvalidDataException("the saved state does not match the save's header");
        JsonObject saved;
        try { saved = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("the saved state is not an object"); }
        catch (JsonException e) { throw new InvalidDataException("the saved state is not valid JSON: " + e.Message); }
        bool changed = Upgrade(saved);
        AdvState state;
        try { state = AdvState.Deserialize(changed ? saved.ToJsonString() : json); }
        catch (JsonException e) { throw new InvalidDataException("the saved state cannot be read: " + e.Message); }
        var problems = new List<string>();
        Compare(saved, JsonNode.Parse(state.Serialize()), "$", problems);
        if (problems.Count > 0)
            throw new InvalidDataException("restored state does not match the saved state (" + string.Join("; ", problems.Take(5))
                                           + (problems.Count > 5 ? $"; {problems.Count - 5} more" : "") + ")");
        return state;
    }

    /// <summary>
    /// Upgrades the JSON of an old save in place to the current field names and shapes. Returns whether it changed.
    /// </summary>
    static bool Upgrade(JsonObject root)
    {
        bool changed = false;
        // Seer Huts (7f83565e): one QuestDone flag for every player became the per-player QuestDoneBy set. The old flag
        // ended the quest for everybody (the hut showed "done" to every visitor), so every player is done with it.
        if (root["Objects"] is JsonObject objects)
        {
            int[]? players = null;
            foreach (var (_, node) in objects)
            {
                if (node is not JsonObject o || !o.ContainsKey("QuestDone")) continue;
                bool done = o["QuestDone"]?.GetValue<bool>() == true;
                o.Remove("QuestDone");
                if (done && !o.ContainsKey("QuestDoneBy"))
                {
                    players ??= (root["Players"] as JsonArray ?? new JsonArray())
                        .Select(p => (int?)p?["Index"] ?? -1).Where(i => i >= 0).ToArray();
                    o["QuestDoneBy"] = new JsonArray(players.Select(i => (JsonNode)JsonValue.Create(i)).ToArray());
                }
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Every value of <paramref name="saved"/> must be reproduced by <paramref name="restored"/>; properties only the
    /// restored state has are fields newer than the save (left at their initial values).
    /// </summary>
    static void Compare(JsonNode? saved, JsonNode? restored, string path, List<string> problems)
    {
        if (problems.Count > 20) return;
        switch (saved)
        {
            case JsonObject so when restored is JsonObject ro:
                foreach (var (key, value) in so)
                {
                    if (ro.TryGetPropertyValue(key, out var rv)) Compare(value, rv, path + "." + key, problems);
                    else if (!ReadByLegacySetter.Contains(key) && !Retired.Contains(key))
                        problems.Add($"{path}.{key} is not read by this version");
                }
                break;
            case JsonArray sa when restored is JsonArray ra:
                if (sa.Count != ra.Count) { problems.Add($"{path} has {ra.Count} entries instead of {sa.Count}"); break; }
                for (int i = 0; i < sa.Count; i++) Compare(sa[i], ra[i], $"{path}[{i}]", problems);
                break;
            default:
                if (!JsonNode.DeepEquals(saved, restored)) problems.Add($"{path} reads back differently");
                break;
        }
    }

    // ---- Players[].TavernFullArmy (before a2208e4f) ----

    static readonly ConditionalWeakTable<PlayerState, bool[]> _tavernFullArmy = new();

    internal static void NoteTavernFullArmy(PlayerState p, bool[] full) => _tavernFullArmy.AddOrUpdate(p, full);

    /// <summary>
    /// The old per-slot "full army" flags read from a save made before the tavern slots kept their armies, once: the
    /// engine then gives the offered heroes the army they would have brought (see Adventure.UpgradeLegacyTavernArmies).
    /// </summary>
    public static bool[]? TakeTavernFullArmy(PlayerState p) =>
        _tavernFullArmy.TryGetValue(p, out var f) && _tavernFullArmy.Remove(p) ? f : null;

    // ---- Players[].DaysWithoutTown (before 6aaa5727) ----

    static readonly ConditionalWeakTable<PlayerState, object> _daysWithoutTown = new();

    internal static void NoteDaysWithoutTown(PlayerState p, int days) => _daysWithoutTown.AddOrUpdate(p, days);

    /// <summary>The old town-loss day counter (when the player had no town) read from a save, once.</summary>
    public static int? TakeDaysWithoutTown(PlayerState p) =>
        _daysWithoutTown.TryGetValue(p, out var d) && _daysWithoutTown.Remove(p) ? (int)d : null;
}
