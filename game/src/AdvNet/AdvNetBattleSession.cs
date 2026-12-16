using System.Linq;
using Godot;
using H5.AdvNet;
using H5.Combat;
using H5Reborn.Combat;

namespace H5Reborn.AdvNet;

/// <summary>
/// A battle on a networked adventure map, fought on the stock combat screen. The host is
/// authoritative (it also plays neutral / computer / dropped sides with the battle AI); this
/// client keeps the <see cref="BattleReplica"/> in lockstep and, like duel replicas, applies each
/// host update only when the screen takes it for playback (<see cref="AdventureNetReplica.DeferBattleUpdates"/>).
/// </summary>
public sealed class AdvNetBattleSession : CombatSession
{
    readonly AdvNetGame _net;
    readonly BattleReplica _replica;

    public AdvNetBattleSession(AdvNetGame net, BattleReplica replica)
    {
        _net = net;
        _replica = replica;
        IsNetworked = true;
        // The opening is shown from the replica directly; the raw queue only holds later updates.
        Opening = replica.Opening;
        net.Rejected += OnRejected;
        // The game's dynamic battles (MPCreate combatturnspeed: the host runs them, NetBattle.TimeoutIfDue); this copy
        // only shows the time, counted on this machine's clock from the update that started the timed state.
        int speed = net.Replica.Settings.DynamicBattles;
        if (speed > 0) { _timer = new DynamicBattleTimer(speed); _timer.Refresh(replica.Battle, NowMs); }
    }

    readonly DynamicBattleTimer? _timer;
    public override DynamicBattleTimer? Timer => _timer;

    void OnRejected(string reason) => LastRejection = reason;

    public BattleReplica Replica => _replica;
    public override Battle Battle => _replica.Battle;
    public override IReadOnlyCollection<int> LocalSides => new[] { _replica.MySide };
    public override IReadOnlyList<int> Presets => Array.Empty<int>();
    public override ulong Seed => 0;
    public override bool Busy => _net.Busy || _net.Replica.PendingBattleUpdates > 0;
    public override bool Desynced => _replica.Desynced || _net.Desynced;
    public override string DesyncText => "Desync detected: this client's game differs from the host's; getting the whole state from the host again.";

    /// <summary>The surrender box's gold check (00570cf0): my player's gold in the replicated adventure state.</summary>
    /// <summary>The side's owner's colour (the battle start message's owners; PCOLOR_NEUTRAL without a player), as in a
    /// local adventure battle; without owners in the message only the own side's is known.</summary>
    public override string? PlayerColour(int side)
    {
        int owner = _replica.Owners is { } o && side is 0 or 1 ? o[side] : side == _replica.MySide ? _net.Replica.MyPlayer : -2;
        if (owner == -2) return null;
        return owner < 0 ? "PCOLOR_NEUTRAL" : _net.Replica.View.Players.FirstOrDefault(p => p.Index == owner)?.Colour;
    }
    public override bool SeesOwnElements(int side) => side == _replica.MySide
        && _net.Replica.Game.TownsOf(_net.Replica.MyPlayer).Any(t => t.Type == H5.Combat.Towns.Dungeon && t.Level("TB_SPECIAL_1") >= 1);
    public override long Gold(int side) => side == _replica.MySide
        ? _net.Replica.View.Players.FirstOrDefault(p => p.Index == _net.Replica.MyPlayer)?.Purse[H5.Adventure.State.Purse.Gold] ?? 0 : 0;

    public override void Submit(BattleCommand cmd)
    {
        if (Busy || Ended) return;
        LastRejection = null;
        _net.Send(cmd with { Side = _replica.MySide });
    }

    public override bool TryDequeue(out IReadOnlyList<BattleEvent> events)
    {
        bool took = _net.Replica.TakeBattleUpdate(out var b, out events);
        if (took) _net.RequestResyncIfNeeded();
        if (took && ReferenceEquals(b, _replica))
        {
            _timer?.Refresh(_replica.Battle, NowMs);
            if (_replica.Ended && EndResult == null)
            {
                var st = _replica.Battle.State;
                EndResult = (_replica.Winner ?? st.Winner, string.IsNullOrEmpty(st.EndReason) ? "battle over" : st.EndReason);
            }
            return true;
        }
        events = Array.Empty<BattleEvent>();
        return false;
    }

    public override void Leave() => _net.Rejected -= OnRejected;
}

/// <summary>
/// Opens the combat screen for a networked adventure battle and resumes the adventure screen
/// afterwards. The adventure screen stays alive (detached) while the combat screen owns the scene,
/// exactly like local adventure battles; the host has already applied the battle's result to the
/// view by the time the player leaves the results screen.
/// </summary>
public static class NetBattleLauncher
{
    /// <summary>Called by the adventure screen hook when <see cref="AdvNetGame.BattleStarted"/> fires.</summary>
    public static void Start(AdvNetGame net, BattleReplica replica, Action<Node>? onReturn = null)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        var adventure = tree.CurrentScene;
        var placeholder = new Node { Name = "AdventurePause" };
        tree.Root.AddChild(placeholder);
        if (adventure != null) tree.Root.RemoveChild(adventure);
        tree.CurrentScene = placeholder;
        CombatScreen.ParkedScene = adventure;

        var session = new AdvNetBattleSession(net, replica);
        CombatScreen.ReturnHandler = _ =>
        {
            CombatScreen.ParkedScene = null;
            tree.CurrentScene?.QueueFree();
            if (adventure != null)
            {
                tree.Root.AddChild(adventure);
                tree.CurrentScene = adventure;
                onReturn?.Invoke(adventure);
            }
        };
        GD.Print($"[advnet] battle started: this player is battle side {replica.MySide}");
        CombatScreen.Open(session);
        // The combat screen's chat line (0054c2f0 builds it for every battle and enables it with the network session):
        // added once the screen is built, so it lies over the HUD.
        if (tree.CurrentScene is CombatScreen screen)
        {
            var others = net.Replica.Players.Where(p => p.MapPlayer != net.Replica.MyPlayer).Select(p => p.Name);
            var chat = H5Reborn.Adventure.MapChat.ForCombat(text => net.Chat(text), others, "combat_screen");
            chat.Poll = () => net.Replica.Chat.TryDequeue(out var line) ? (line.Name, line.Text) : null;
            void Attach() { if (GodotObject.IsInstanceValid(screen) && chat.GetParent() == null) screen.AddChild(chat); }
            if (screen.IsBuilt) Attach();
            else screen.GetTree().ProcessFrame += WaitBuilt;
            void WaitBuilt()
            {
                if (GodotObject.IsInstanceValid(screen) && !screen.IsBuilt) return;
                tree.ProcessFrame -= WaitBuilt;
                Attach();
            }
        }
    }
}
