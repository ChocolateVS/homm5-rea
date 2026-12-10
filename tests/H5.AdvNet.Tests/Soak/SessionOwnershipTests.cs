using System.Text.Json.Nodes;
using H5.AdvNet;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using H5.Net;
using Xunit;
using Stack = H5.Adventure.State.Stack;

namespace H5.AdvNet.Tests.Soak;

/// <summary>
/// A session belongs to its host: every call runs under the server lock (IGameSession), on whichever server thread
/// holds it. Nothing else may look into the live session; a watcher (the soak, a tool) reads the copies that
/// <see cref="RecordingSession"/> takes during the session's calls.
/// </summary>
public class SessionOwnershipTests
{
    /// <summary>
    /// The soak's own thread used to read AdventureNetSession.Battles while a server thread started or closed a battle:
    /// List.Remove clears the freed slot after a reader has taken the old count, so the reader's Select saw a null
    /// entry (NullReferenceException in ServerSaveResumedAfterLeaving). Here one "server" thread runs battle after
    /// battle under its lock while other threads keep reading the recorder's copy.
    /// </summary>
    [Fact]
    public void WatchersReadBattlesWhileTheServerThreadRunsThem()
    {
        long now = 0;
        var session = new AdventureNetSession(Env.Maps, Env.GhostData, () => now);
        var rec = new RecordingSession(session) { DeepCheck = false };
        var gate = new object();
        lock (gate) rec.Start(new[] { Env.Player(0, "P0"), Env.Player(1, "P1") }, Env.Settings(s => { s.SimultaneousTurns = true; s.Pest = true; }), 7);

        using var stop = new CancellationTokenSource();
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        long reads = 0;
        var watchers = Enumerable.Range(0, 3).Select(_ => new Thread(() =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    foreach (var b in rec.Battles)
                        if (b.Battle == null) throw new InvalidOperationException("a battle without its state");
                    Interlocked.Increment(ref reads);
                }
            }
            catch (Exception e) { failures.Enqueue(e); }
        }) { IsBackground = true }).ToList();
        watchers.ForEach(t => t.Start());

        // The server side: a strong hero fights one weak neutral stack after another (set up on the host, as the
        // other battle tests do); every battle is added to and removed from the session's list.
        var ai = new GreedyBattleAI { MaxCandidates = 8 };
        var seen = new HashSet<NetBattle>(ReferenceEqualityComparer.Instance);
        int fought = 0;
        try
        {
            for (; fought < Battles && failures.IsEmpty; fought++)
            {
                lock (gate)
                {
                    var (hero, monster) = ConcurrentBattleTests.NextToMonster(session, 0, Array.Empty<Tile>());
                    var guards = session.Game.S.Obj(monster.Index).Guards;
                    guards.Clear();
                    guards.Add(new Stack("CREATURE_PEASANT", 1));
                    Assert.IsNotType<SessionResult.Rejected>(rec.Apply(0, AdvNetCommands.Adv(new MoveHeroCmd(hero.Id, monster.Pos))));
                }
                // What a watcher sees is the copy taken during that call.
                var running = Assert.Single(rec.Battles);
                Assert.True(seen.Add(running));
                for (int step = 0; step < 500 && rec.Battles.Count > 0; step++)
                    lock (gate)
                    {
                        var cmd = ai.Decide(running.Battle, 0) with { Side = 0 };
                        Assert.IsNotType<SessionResult.Rejected>(rec.Apply(0, AdvNetCommands.Battle(cmd)));
                    }
                Assert.Empty(rec.Battles);
            }
        }
        finally
        {
            stop.Cancel();
            watchers.ForEach(t => t.Join());
        }
        Assert.True(failures.IsEmpty, string.Join("\n", failures));
        Assert.Equal(Battles, fought);
        Assert.True(Interlocked.Read(ref reads) > 0);
    }

    const int Battles = 40;

    /// <summary>
    /// A computer player's turn that is paused for an interactive battle waits on its own worker thread. When the
    /// game is dropped meanwhile (the last human left, the host shut down), the host disposes the session and the
    /// worker ends; it used to wait for the battle's result for good, holding the whole game.
    /// </summary>
    [Fact]
    public void DroppedGameEndsAPausedComputerTurn()
    {
        var h = new Harness(2);
        var g = h.Session.Game;
        int p0 = h.Session.MapPlayerOf(0);
        var human = g.S.Heroes.First(x => x.Owner == p0 && x.Alive && !x.Garrisoned);
        var aiPlayer = g.S.Players.First(p => !h.Clients.Any(c => c.MyPlayer == p.Index));
        var aiHero = g.S.Heroes.First(x => x.Owner == aiPlayer.Index && x.Alive);
        var floor = g.Map.Floor(human.Pos.Floor)!;
        var spot = Enumerable.Range(-1, 3).SelectMany(dx => Enumerable.Range(-1, 3).Select(dy => human.Pos.Offset(dx, dy)))
            .First(t => t != human.Pos && floor.InBounds(t.X, t.Y) && !floor.IsBlocked(t.X, t.Y) && !g.S.Heroes.Any(o => o.Alive && o.Pos == t));
        aiHero.Pos = spot;
        aiHero.InTown = -1;
        aiHero.Garrisoned = false;
        aiHero.Army = Army.Empty();
        aiHero.Army[0] = new Stack("CREATURE_ARCHANGEL", 300);
        human.Army = Army.Empty();
        human.Army[0] = new Stack("CREATURE_PEASANT", 1);

        for (int step = 0; step < 400 && h.Session.ParkedAiWorker == null; step++)
        {
            if (h.Clients.FirstOrDefault(c => c.IsMyTurn) is not { } active) { h.Tick(1000); continue; }
            Assert.True(h.Send(active.MySide, AdvNetCommands.Adv(new EndTurnCmd())), string.Join("; ", h.Rejections));
        }
        var worker = h.Session.ParkedAiWorker;
        Assert.NotNull(worker);
        Assert.True(worker!.IsAlive);

        // Both humans leave in the middle of the battle: the game is over for the host.
        Assert.Null(h.Session.OnSideLeft(1));
        Assert.NotNull(h.Session.OnSideLeft(0));
        Assert.True(worker.IsAlive);        // still parked: the session does not know what its host does with it
        h.Session.Dispose();
        Assert.False(worker.IsAlive);
        Assert.Null(h.Session.ParkedAiWorker);
        h.Session.Dispose();                // dropping twice is harmless
    }
}
