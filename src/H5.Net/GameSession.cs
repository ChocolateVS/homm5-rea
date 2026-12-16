using System.Text.Json.Nodes;

namespace H5.Net;

/// <summary>
/// Server-side authority for one running game. Implemented per game mode (duel,
/// adventure map…) on top of the rules engines; the lobby server only routes.
/// Implementations are called under the server lock, never concurrently.
/// </summary>
public interface IGameSession
{
    /// <summary>Creates the game. Returns the GameStarted.Setup payload for each side (index = side).</summary>
    IReadOnlyList<JsonNode> Start(IReadOnlyList<RoomPlayer> playersBySide, JsonObject? roomSettings, ulong seed);

    SessionResult Apply(int side, JsonNode command);

    /// <summary>Called when a side disconnects or concedes; returns the outcome if the game ends.</summary>
    GameEnded? OnSideLeft(int side);
}

public abstract record SessionResult
{
    public sealed record Accepted(JsonNode Events, string StateHash, GameEnded? Ended = null) : SessionResult;
    public sealed record Rejected(string Reason) : SessionResult;
    /// <summary>
    /// Accepted, but each side receives its own payload and hash (hidden-information games:
    /// every player only learns what their side may see). Index = side.
    /// </summary>
    public sealed record AcceptedPerSide(IReadOnlyList<JsonNode> EventsBySide, IReadOnlyList<string> HashBySide, GameEnded? Ended = null) : SessionResult;
}

/// <summary>Optional: sessions with timers (turn time limits, real-time energy) are ticked by the server.</summary>
public interface ITickableSession
{
    /// <summary>Called about twice a second under the server lock. Returns an update to broadcast, or null.</summary>
    SessionResult? Tick(long nowMs);
}

/// <summary>
/// Optional, with <see cref="ITickableSession"/>: a session whose timer runs out at a known moment (a dynamic battle's
/// timed state). The server ticks it again as soon as that moment has passed, instead of at its next regular tick
/// (the exe runs the expiry on the first combat tick that finds the time used up, 00af4ad0).
/// </summary>
public interface IDeadlineSession
{
    /// <summary>The server clock (ms, Environment.TickCount64) at which a timer runs out; null = none pending.</summary>
    long? NextDeadlineMs { get; }
}

/// <summary>Optional: validates host-chosen room settings (map, options) when a room is created or changed.</summary>
public interface IRoomSettingsValidator
{
    string? ValidateRoomSettings(JsonObject? settings);
}

public interface IGameSessionFactory
{
    string Mode { get; }
    int MinPlayers { get; }
    int MaxPlayers { get; }
    /// <summary>Validates per-player lobby options (e.g. chosen preset). Null means valid.</summary>
    string? ValidatePlayerOptions(JsonObject? options);
    IGameSession Create();
}

/// <summary>
/// Optional: factories whose rooms keep a host-authoritative setup (player rows) in the room settings. Each call gets
/// the current settings and returns the new ones, or null when nothing changed / the room has no setup.
/// </summary>
public interface IRoomSetupHandler
{
    /// <summary>True when the room's settings carry a setup (the start then uses <see cref="CanStart"/> instead of the ready flags).</summary>
    bool HasSetup(JsonObject? settings);
    /// <summary>The room was created by <paramref name="hostId"/>; may throw InvalidOperationException to refuse it.</summary>
    JsonObject? Created(JsonObject? settings, int hostId, string hostName);
    /// <summary>A player asks to join: the new settings, or an error message that refuses the join.</summary>
    (JsonObject? Settings, ErrorMsg? Error) Joining(JsonObject? settings, int playerId, string name, IReadOnlyList<string> inRoom);
    JsonObject? Left(JsonObject? settings, int playerId);
    JsonObject? Ready(JsonObject? settings, int playerId, bool ready);
    bool IsReady(JsonObject? settings, int playerId);
    JsonObject? Request(JsonObject? settings, int playerId, int hostId, SetupRequest request);
    /// <summary>Null when the game may start, else the reason.</summary>
    string? CanStart(JsonObject? settings);
}

/// <summary>
/// Optional: factories whose games a dedicated server saves (ListSaves / GetSave / DeleteSave). Called under the
/// lobby lock; implementations keep an in-memory index so a list is cheap.
/// </summary>
public interface ISavedGames
{
    /// <summary>One JSON object per saved game, newest first; <paramref name="playerName"/> marks the player's own ("mine").</summary>
    JsonArray ListSaves(string playerName);
    /// <summary>The save file, or null when there is no such save.</summary>
    byte[]? ReadSave(string id);
    /// <summary>Deletes a save; null when done, else the reason it was refused.</summary>
    string? DeleteSave(string id, string playerName);
}

/// <summary>Optional: sessions that can write a recovery snapshot (server shutdown, see <see cref="LobbyServer.PersistSessions"/>).</summary>
public interface IPersistentSession
{
    /// <summary>Writes the running game's state if it can be resumed from here. Returns what was done (for the log) or null.</summary>
    string? Persist(string reason);
}
