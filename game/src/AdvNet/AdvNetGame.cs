using System.Text.Json.Nodes;
using Godot;
using H5.AdvNet;
using H5.Adventure.Engine;
using H5.Combat;
using H5.Net;
using Message = H5.Net.Message;

namespace H5Reborn.AdvNet;

/// <summary>
/// The client side of a networked adventure game inside the Godot client: owns the
/// <see cref="AdventureNetReplica"/> (this player's view), forwards host updates to it and
/// sends commands. Created by LobbyService as soon as an adventure GameStarted arrives, so
/// no update is missed while the adventure screen loads.
///
/// The adventure screen consumes it through <see cref="RemoteAdventure"/> (see that type for
/// the hook the screen needs).
/// </summary>
public sealed class AdvNetGame
{
    readonly Func<JsonNode, int> _send;
    readonly Func<int> _pending;

    public AdventureNetReplica Replica { get; }
    public string? LoadError { get; }
    public bool Desynced => Replica.Desynced;
    public event Action? Updated;
    public event Action<BattleReplica>? BattleStarted;
    public event Action<string>? Rejected;
    /// <summary>The host refused one of this client's adventure commands (the command as sent, the engine's reason).</summary>
    public event Action<AdvCommand, string>? CommandRefused;
    /// <summary>"Simultaneous turns finished" must be shown (CEventSimultaneousConflict with the message flag).</summary>
    public event Action? SimultaneousTurnsFinished;
    /// <summary>Network save notices from the host: {"ordered","by"}, {"saved"} (+ "id" on a dedicated server) or {"failed","error"}.</summary>
    public event Action<JsonObject>? SaveNotice;
    /// <summary>Set when the message arrived while nobody listened (the adventure screen shows it when it opens).</summary>
    public bool SimultaneousMessagePending { get; set; }

    static AdvMapSource? _maps;
    public static AdvMapSource Maps => _maps ??= new AdvMapSource(Game.Instance.Db, Game.Instance.Fs, Game.Instance.Install);

    public static bool IsAdventure(GameStarted gs) => (string?)gs.Setup["mode"] == "adventure";

    public AdvNetGame(GameStarted started, Func<JsonNode, int> send, Func<int> pending)
    {
        _send = send;
        _pending = pending;
        Replica = new AdventureNetReplica(Maps, started) { DeferBattleUpdates = true };
        Replica.BattleStarted += b => BattleStarted?.Invoke(b);
        GD.Print($"[advnet] game on {Replica.Map.Map.Id} as map player {Replica.MyPlayer + 1} (side {Replica.MySide})");
    }

    public void OnMessage(Message m)
    {
        switch (m)
        {
            case GameUpdate u:
            {
                if (u.ClientSeq is { } done) _sentAdv.Remove(done);
                int mapEdits = Replica.MapEdits, resyncs = Replica.Resyncs;
                Replica.Apply(u);
                // The host changed its map (script edits, spawns) or resent everything: bring every model in line
                // once the update's events have played, as after a local map script.
                if (Replica.MapEdits != mapEdits || Replica.Resyncs != resyncs) Replica.Events.Enqueue(new H5Reborn.Adventure.ScriptResync());
                if (Replica.Resyncs != resyncs) { _resyncAsked = false; GD.Print("[advnet] resynced from the host"); }
                if (u.Events is JsonObject payload && payload["save"] is JsonArray notices)
                    foreach (var n in notices.OfType<JsonObject>())
                    {
                        SaveNotice?.Invoke(n);
                        // A dedicated server's save: every player keeps a copy, as every machine writes one in the exe.
                        if (n["saved"] != null && (string?)n["id"] is { } serverSave) ServerSaveCopies.Offer(serverSave, (int?)n["auto"]);
                    }
                RequestResyncIfNeeded();
                // 005a5d90 case 0x21: approve at once when asked; show the message box when flagged.
                while (Replica.SimultaneousNotices.TryDequeue(out var n))
                {
                    if (n.Approve) _send(AdvNetCommands.SimultaneousApprove());
                    if (n.Message)
                    {
                        if (SimultaneousTurnsFinished != null) SimultaneousTurnsFinished();
                        else SimultaneousMessagePending = true;
                    }
                }
                Updated?.Invoke();
                break;
            }
            case CommandRejected rej:
                GD.Print($"[advnet] command rejected: {rej.Reason}");
                Rejected?.Invoke(rej.Reason);
                if (_sentAdv.Remove(rej.ClientSeq, out var refused)) CommandRefused?.Invoke(refused, rej.Reason);
                break;
        }
    }

    bool _resyncAsked;

    /// <summary>
    /// A desynced copy asks the host for the whole state again, without a reconnect (AdvNetCommands.Resync; the
    /// combat screen calls this too after applying a battle update). Asked once until the answer arrives.
    /// </summary>
    public void RequestResyncIfNeeded()
    {
        if (!Replica.Desynced || _resyncAsked) return;
        _resyncAsked = true;
        GD.PushWarning("[advnet] desync: this client's copy differs from the host's; asking the host for the whole state");
        _send(AdvNetCommands.Resync());
    }

    public bool Busy => _pending() > 0;
    // The adventure commands awaiting the host's answer, by client sequence number (a refusal names only the number).
    readonly Dictionary<int, AdvCommand> _sentAdv = new();

    public int Send(AdvCommand c)
    {
        int seq = _send(AdvNetCommands.Adv(c));
        _sentAdv[seq] = c;
        return seq;
    }
    public int Send(BattleCommand c) => _send(AdvNetCommands.Battle(c));
    public int Chat(string text) => _send(AdvNetCommands.Chat(text));
    /// <summary>Answers a script dialog the host routed to this player (yes / no; OK = yes).</summary>
    public int Answer(int scriptDialogId, bool yes) => _send(AdvNetCommands.ScriptAnswer(scriptDialogId, yes));
    public int Ghost(JsonNode ghostCommand) => _send(ghostCommand);
    /// <summary>Orders a save of the network game (the host writes it when the turn has passed).</summary>
    public int OrderSave(string name) => _send(new JsonObject { ["$t"] = "save", ["name"] = name });
}

/// <summary>
/// What the adventure screen needs from a remote game, mirroring AdventureSession:
/// <c>Game</c> (the view, for rendering and path previews), <c>Apply</c> (sends instead of
/// simulating; the result arrives as an update), <c>TryDequeue</c> (events to animate) and
/// <c>IsMyTurn</c>. Battles start from <see cref="AdvNetGame.BattleStarted"/>.
///
/// Hook needed in game/src/Adventure (owned by the adventure-screen workstream):
///   AdventureSession gains a remote mode, e.g. <c>public static AdventureSession FromRemote(RemoteAdventure r)</c>
///   built on <c>r.Game</c>, whose <c>Apply</c> calls <c>r.Apply</c>, whose event queue drains
///   <c>r.TryDequeue</c>, whose <c>Human</c> is <c>r.MyPlayer</c>, and which never runs
///   computer turns or local battles (the host does); and AdventureScreen opens the combat screen
///   for <c>AdvNetGame.BattleStarted</c> in a networked-battle mode that sends
///   <c>AdvNetGame.Send(BattleCommand)</c> and animates <c>Replica.BattleEvents</c>.
/// </summary>
public sealed class RemoteAdventure(AdvNetGame net)
{
    public AdvNetGame Net => net;
    public H5.Adventure.Engine.Adventure Game => net.Replica.Game;
    public int MyPlayer => net.Replica.MyPlayer;
    public bool IsMyTurn => net.Replica.IsMyTurn && !net.Busy;

    /// <summary>Sends the command; returns an accepted placeholder (the host's answer arrives as an update).</summary>
    public AdvResult Apply(AdvCommand cmd)
    {
        // A level-up box is answered whenever it is open: the host takes the hero owner's answer out of turn too.
        bool ownersLevelUp = cmd is ChooseLevelUpCmd lu && Game.S.Hero(lu.HeroId)?.Owner == MyPlayer && !net.Busy;
        if (!IsMyTurn && !ownersLevelUp) return AdvResult.Reject("not your turn");
        net.Send(cmd);
        return new AdvResult { Ok = true };
    }

    public bool TryDequeue(out AdvEvent ev)
    {
        if (net.Replica.Events.Count > 0) { ev = net.Replica.Events.Dequeue(); return true; }
        ev = null!;
        return false;
    }
}
