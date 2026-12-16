using System.Text.Json.Nodes;
using H5.AdvNet;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using H5.Net;
using H5.TestSupport;
using Message = H5.Net.Message;

namespace H5.AdvNet.Tests;

public class JsonDiffTests
{
    [Fact]
    public void PatchReproducesTargetAndHashIgnoresKeyOrder()
    {
        var rnd = new Random(3);
        JsonNode Make(int depth)
        {
            if (depth == 0 || rnd.Next(3) == 0) return rnd.Next(3) switch { 0 => JsonValue.Create(rnd.Next(100))!, 1 => JsonValue.Create("s" + rnd.Next(9))!, _ => JsonValue.Create(rnd.Next(2) == 0)! };
            if (rnd.Next(2) == 0)
            {
                var o = new JsonObject();
                for (int i = 0; i < rnd.Next(5); i++) o["k" + rnd.Next(8)] = Make(depth - 1);
                return o;
            }
            var a = new JsonArray();
            for (int i = 0; i < rnd.Next(5); i++) a.Add(Make(depth - 1));
            return a;
        }
        for (int i = 0; i < 300; i++)
        {
            var a = Make(4);
            var b = Make(4);
            var patched = JsonDiff.Apply(a.DeepClone(), JsonDiff.Diff(a, b));
            Assert.True(JsonNode.DeepEquals(patched, b), $"case {i}");
            Assert.Equal(JsonDiff.CanonicalHash(b), JsonDiff.CanonicalHash(patched));
        }
        var x = JsonNode.Parse("""{"a":1,"b":{"c":2,"d":3}}""");
        var y = JsonNode.Parse("""{"b":{"d":3,"c":2},"a":1}""");
        Assert.Equal(JsonDiff.CanonicalHash(x), JsonDiff.CanonicalHash(y));
    }
}

public class ViewFilterTests
{
    [Fact]
    public void ViewsHideOtherPlayersCaravansInTheShroud()
    {
        var h = new Harness(2);
        var full = h.Session.Game.S;
        var map = h.Session.Map;
        int p0 = h.Session.MapPlayerOf(0), p1 = h.Session.MapPlayerOf(1);
        var mine = full.Players.Find(p => p.Index == p0)!;
        var enemyHero = full.Heroes.First(x => x.Alive && x.Owner == p1);
        // One caravan of p1 where p0 has not looked, one on a tile p0 explored (its own hero's tile's neighbour).
        var hidden = new CaravanState { Id = 90, Owner = p1, Pos = enemyHero.Pos, Dest = enemyHero.Pos, Army = { [0] = new Stack("CREATURE_PEASANT", 37) } };
        var myHero = full.Heroes.First(x => x.Alive && x.Owner == p0);
        var seenTile = myHero.Pos.Offset(1, 0);
        var seen = new CaravanState { Id = 91, Owner = p1, Pos = seenTile, Dest = enemyHero.Pos, DaysLeft = 3, Army = { [0] = new Stack("CREATURE_PEASANT", 37) } };
        var own = new CaravanState { Id = 92, Owner = p0, Pos = enemyHero.Pos.Offset(0, 1), Dest = myHero.Pos, DaysLeft = 2, Army = { [0] = new Stack("CREATURE_PEASANT", 3) } };
        full.Caravans.AddRange(new[] { hidden, seen, own });
        Assert.False(ViewFilter.Sees(map, mine, hidden.Pos));
        Assert.True(ViewFilter.Sees(map, mine, seen.Pos));
        var v0 = AdvState.Deserialize(ViewFilter.ViewFor(full, map, p0).ToJsonString());
        Assert.DoesNotContain(v0.Caravans, c => c.Id == 90);
        var vs = Assert.Single(v0.Caravans, c => c.Id == 91);
        Assert.Equal(ViewFilter.Band(37), vs.Army[0]!.Count);           // banded like heroes' stacks
        Assert.True(vs.Dest.X < 0);                                    // route hidden
        Assert.Equal(-1, vs.DaysLeft);
        var vo = Assert.Single(v0.Caravans, c => c.Id == 92);           // own caravans are exact anywhere
        Assert.Equal(3, vo.Army[0]!.Count);
        Assert.Equal(2, vo.DaysLeft);
        full.Caravans.Clear();
    }

    [Fact]
    public void ViewsHideOtherPlayersSecrets()
    {
        var h = new Harness(2);
        var full = h.Session.Game.S;
        var map = h.Session.Map;
        int p0 = h.Session.MapPlayerOf(0), p1 = h.Session.MapPlayerOf(1);
        var v0 = AdvState.Deserialize(ViewFilter.ViewFor(full, map, p0).ToJsonString());

        Assert.Equal(full.Players.Find(p => p.Index == p0)!.Purse.R, v0.Players.Find(p => p.Index == p0)!.Purse.R);
        Assert.All(v0.Players.Where(p => p.Index != p0), p =>
        {
            Assert.All(p.Purse.R, r => Assert.Equal(0, r));
            Assert.All(p.Explored, e => Assert.Empty(e));
            Assert.All(p.Tavern, t => Assert.Null(t));
        });
        Assert.Empty(v0.HeroPool);
        Assert.Equal(0UL, v0.Rng.S0 | v0.Rng.S1 | v0.Rng.S2 | v0.Rng.S3);
        // Enemy heroes far away (A2M1 starts in opposite corners) are not in the view at all.
        var mine = full.Players.Find(p => p.Index == p0)!;
        foreach (var hero in full.Heroes.Where(x => x.Owner != p0 && x.Alive))
        {
            bool seen = ViewFilter.Sees(map, mine, hero.Pos);
            Assert.Equal(seen, v0.Heroes.Any(x => x.Id == hero.Id));
        }
        // Visible neutral guards are banded; hidden objects are pristine.
        foreach (var (idx, o) in v0.Objects)
        {
            var real = full.Objects[idx];
            if (!ViewFilter.Sees(map, mine, map.Objects[idx].Pos)) { Assert.Empty(o.Guards); Assert.Equal(-1, o.Owner); continue; }
            Assert.Equal(real.Guards.Select(g => ViewFilter.Band(g.Count)), o.Guards.Select(g => g.Count));
            Assert.Equal(0, o.Amount);
        }

        // Event filtering: another player's resource changes are never delivered.
        var events = new List<AdvEvent> { new ResourcesChanged(p1, new int[7], new int[7]), new ResourcesChanged(p0, new int[7], new int[7]) };
        var filtered = ViewFilter.EventsFor(events, full, map, p0, p1, new Dictionary<int, (int, Tile)>());
        Assert.Single(filtered);
        Assert.Equal(p0, ((ResourcesChanged)filtered[0]).Player);
    }

    [Fact]
    public void ArmyBandsMatchOriginalSizes()
    {
        Assert.Equal(1, ViewFilter.Band(4));
        Assert.Equal(5, ViewFilter.Band(9));
        Assert.Equal(20, ViewFilter.Band(49));
        Assert.Equal(1000, ViewFilter.Band(5000));
        Assert.Equal(0, ViewFilter.Band(0));
    }
}

public class SessionTests
{
    /// <summary>Plays until the condition holds, letting each client's bot act on its own view.</summary>
    static void Play(Harness h, Func<bool> until, int maxSteps = 4000)
    {
        var bots = h.Clients.Select((_, i) => new ClientBot(100 + i)).ToArray();
        for (int step = 0; step < maxSteps && !until(); step++)
        {
            bool acted = false;
            for (int s = 0; s < h.Clients.Length; s++)
                if (bots[s].Decide(h.Clients[s]) is { } cmd) { h.Send(s, cmd); acted = true; break; }
            if (!acted) h.Tick(1000);
            Assert.All(h.Clients, c => Assert.False(c.Desynced));
            if (h.Session.Game.S.Finished) break;
        }
    }

    [Fact]
    public void TwoHumansPlaySeveralDaysWithoutDesync()
    {
        var h = new Harness(2);
        Play(h, () => h.Session.Game.S.Day >= 4);
        Assert.True(h.Session.Game.S.Day >= 4, $"reached day {h.Session.Game.S.Day}; rejections: {string.Join("; ", h.Rejections.Take(5))}");
        foreach (var c in h.Clients)
        {
            Assert.False(c.Desynced);
            Assert.Equal(h.Session.Game.S.Day, c.View.Day);
            // Each client's view equals what the host would show that player now.
            Assert.Equal(JsonDiff.CanonicalHash(ViewFilter.ViewFor(h.Session.Game.S, h.Session.Map, c.MyPlayer)),
                JsonDiff.CanonicalHash(JsonNode.Parse(c.View.Serialize())));
        }
        // The other human's purse never reached this client.
        var p1 = h.Clients[1].MyPlayer;
        Assert.All(h.Clients[0].View.Players.Find(p => p.Index == p1)!.Purse.R, r => Assert.Equal(0, r));
        Assert.DoesNotContain(h.Received[0].SelectMany(u => u.Events["events"]!.AsArray()),
            e => (string?)e!["$t"] == "resources" && (int?)e["Player"] == p1);
    }

    [Fact]
    public void MoveWithoutMovementPointsIsRefusedToTheSenderWithTheEngineReason()
    {
        // 008dffd0 → 008db000: HERO_NO_MOVEPOINTS; the client shows it on the host's refusal (AdvNetGame.CommandRefused).
        var h = new Harness(2);
        var g = h.Session.Game;
        int p0 = h.Session.MapPlayerOf(0);
        var a = g.S.Heroes.First(x => x.Owner == p0 && x.Alive && !x.Garrisoned);
        a.MovePoints = 0;
        var floor = g.Map.Floor(a.Pos.Floor)!;
        var spot = Enumerable.Range(-1, 3).SelectMany(dx => Enumerable.Range(-1, 3).Select(dy => a.Pos.Offset(dx, dy)))
            .First(t => t != a.Pos && floor.InBounds(t.X, t.Y) && !floor.IsBlocked(t.X, t.Y));
        Assert.False(h.Send(0, AdvNetCommands.Adv(new MoveHeroCmd(a.Id, spot))));
        Assert.Equal("side 0: not enough movement points", h.Rejections.Single());
    }

    [Fact]
    public void LevelUpGainedInAnotherPlayersTurnIsAnsweredByTheOwnerClientOnItsTurn()
    {
        // The owner's client sees the owed level-up on its copy (AdventureScreen.OwedLevelUp, network too) and its
        // answer is taken on its turn; until then the host refuses the owner's end of turn.
        var h = new Harness(2);
        var g = h.Session.Game;
        int p1 = h.Session.MapPlayerOf(1);
        var hero = g.S.Heroes.First(x => x.Owner == p1 && x.Alive);
        Assert.NotEqual(p1, g.Current.Index);
        g.GainExperience(hero, g.Core.Experience.For(hero.Level + 1) - hero.Experience, modifiersApplied: true);
        Assert.Single(hero.PendingLevelUps);
        h.Tick(1000);
        Assert.True(h.Send(0, AdvNetCommands.Adv(new EndTurnCmd())), string.Join("; ", h.Rejections));
        for (int i = 0; i < 20 && !h.Clients[1].IsMyTurn; i++) h.Tick(1000);
        Assert.True(h.Clients[1].IsMyTurn);
        Assert.Single(h.Clients[1].View.Heroes.First(x => x.Id == hero.Id).PendingLevelUps);
        Assert.False(h.Send(1, AdvNetCommands.Adv(new EndTurnCmd())));
        Assert.Equal("side 1: a hero has a pending level-up", h.Rejections[^1]);
        Assert.True(h.Send(1, AdvNetCommands.Adv(new ChooseLevelUpCmd(hero.Id, 0))), string.Join("; ", h.Rejections));
        Assert.Empty(hero.PendingLevelUps);
        Assert.Empty(h.Clients[1].View.Heroes.First(x => x.Id == hero.Id).PendingLevelUps);
        Assert.False(h.Clients[1].Desynced);
    }

    [Fact]
    public void LevelUpGainedInAnotherPlayersTurnIsAnsweredAtOnce()
    {
        // The exe opens the box on the owner's machine as the level is gained, whoever is on turn (00597d70 -> 006aa110):
        // the host takes the owner's answer out of turn, and nobody else's.
        var h = new Harness(2);
        var g = h.Session.Game;
        int p1 = h.Session.MapPlayerOf(1);
        var hero = g.S.Heroes.First(x => x.Owner == p1 && x.Alive);
        Assert.NotEqual(p1, g.Current.Index);
        g.GainExperience(hero, g.Core.Experience.For(hero.Level + 1) - hero.Experience, modifiersApplied: true);
        int level = hero.PendingLevelUps.Single().NewLevel;
        h.Tick(1000);
        Assert.False(h.Clients[1].IsMyTurn);
        Assert.False(h.Send(0, AdvNetCommands.Adv(new ChooseLevelUpCmd(hero.Id, 0))));
        Assert.True(h.Send(1, AdvNetCommands.Adv(new ChooseLevelUpCmd(hero.Id, 0))), string.Join("; ", h.Rejections));
        Assert.Empty(hero.PendingLevelUps);
        Assert.Equal(level, hero.Level);
        Assert.Equal(level, h.Clients[1].View.Heroes.First(x => x.Id == hero.Id).Level);
        Assert.False(h.Clients[0].Desynced);
        Assert.False(h.Clients[1].Desynced);
        // the turn goes on as before: player 0 ends it, player 1's end of turn is taken
        Assert.True(h.Send(0, AdvNetCommands.Adv(new EndTurnCmd())), string.Join("; ", h.Rejections));
        for (int i = 0; i < 20 && !h.Clients[1].IsMyTurn; i++) h.Tick(1000);
        Assert.True(h.Send(1, AdvNetCommands.Adv(new EndTurnCmd())), string.Join("; ", h.Rejections));
    }

    [Fact]
    public void HumanVersusHumanBattleIsFoughtByBothClients()
    {
        var h = new Harness(2);
        var g = h.Session.Game;
        int p0 = h.Session.MapPlayerOf(0), p1 = h.Session.MapPlayerOf(1);
        // Put P1's hero next to P0's main hero (test setup on the host).
        var a = g.S.Heroes.First(x => x.Owner == p0 && x.Alive && !x.Garrisoned);
        var d = g.S.Heroes.First(x => x.Owner == p1 && x.Alive && !x.Garrisoned);
        var floor = g.Map.Floor(a.Pos.Floor)!;
        var spot = Enumerable.Range(-1, 3).SelectMany(dx => Enumerable.Range(-1, 3).Select(dy => a.Pos.Offset(dx, dy)))
            .First(t => t != a.Pos && floor.InBounds(t.X, t.Y) && !floor.IsBlocked(t.X, t.Y) && g.FindPath(a, t) is { Count: > 0 });
        d.Pos = spot;
        d.InTown = -1;
        h.Tick(1000); // republish views with the moved hero

        Assert.True(h.Send(0, AdvNetCommands.Adv(new MoveHeroCmd(a.Id, spot))), string.Join("; ", h.Rejections));
        Assert.NotNull(h.Session.ActiveBattle);
        Assert.NotNull(h.Clients[0].Battle);
        Assert.NotNull(h.Clients[1].Battle);
        Assert.Equal(0, h.Clients[0].Battle!.MySide);
        Assert.Equal(1, h.Clients[1].Battle!.MySide);

        var ai = new GreedyBattleAI { MaxCandidates = 8 };
        for (int step = 0; step < 3000 && h.Session.ActiveBattle != null; step++)
        {
            bool acted = false;
            for (int s = 0; s < 2; s++)
                if (h.Clients[s].Battle is { IsMyTurn: true } b)
                {
                    Assert.True(h.Send(s, AdvNetCommands.Battle(ai.Decide(b.Battle, b.MySide) with { Side = b.MySide })), string.Join("; ", h.Rejections));
                    acted = true;
                    break;
                }
            Assert.True(acted, "nobody could act in the battle");
            Assert.All(h.Clients, c => Assert.False(c.Desynced));
        }
        Assert.Null(h.Session.ActiveBattle);
        Assert.Null(g.S.Battle);
        Assert.All(h.Clients, c => Assert.Null(c.Battle));
        // One of the two heroes lost.
        Assert.True(!a.Alive || !d.Alive || g.S.Hero(a.Id) == null || g.S.Hero(d.Id) == null);
    }

    [Fact]
    public void ComputerAttackOnHumanPausesTheAiTurnForAnInteractiveBattle()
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

        // Both humans end their turns; the computer players then move and one attacks P0's hero.
        var ai = new GreedyBattleAI { MaxCandidates = 8 };
        bool fought = false;
        for (int step = 0; step < 400 && !fought; step++)
        {
            var active = h.Clients.FirstOrDefault(c => c.IsMyTurn);
            if (h.Clients[0].Battle is { } b)
            {
                fought = true;
                Assert.Equal(1, b.MySide);              // P0 defends
                Assert.NotNull(h.Session.ActiveBattle);
                while (h.Session.ActiveBattle != null)
                {
                    var rb = h.Clients[0].Battle;
                    Assert.True(rb is { IsMyTurn: true }, "defender should be the only human to act");
                    Assert.True(h.Send(0, AdvNetCommands.Battle(ai.Decide(rb!.Battle, rb.MySide) with { Side = rb.MySide })), string.Join("; ", h.Rejections));
                }
                break;
            }
            if (active == null) { h.Tick(1000); continue; }
            Assert.True(h.Send(active.MySide, AdvNetCommands.Adv(new EndTurnCmd())), string.Join("; ", h.Rejections));
        }
        Assert.True(fought, "the computer player never attacked");
        Assert.Null(g.S.Battle);
        Assert.All(h.Clients, c => Assert.False(c.Desynced));
        // The computer turns carried on afterwards: eventually a human moves again.
        for (int i = 0; i < 50 && !h.Clients.Any(c => c.IsMyTurn); i++) h.Tick(1000);
        Assert.True(h.Clients.Any(c => c.IsMyTurn) || g.S.Finished);
    }

    [Fact]
    public void TurnTimeLimitEndsTheTurn()
    {
        var h = new Harness(2, s => s.TimeLimitMinutes = 1);
        int first = h.Session.Game.S.CurrentPlayer;
        h.Tick(30_000);
        Assert.Equal(first, h.Session.Game.S.CurrentPlayer);
        h.Tick(31_000);
        Assert.NotEqual(first, h.Session.Game.S.CurrentPlayer);
        Assert.All(h.Clients, c => Assert.False(c.Desynced));
    }

    [Fact]
    public void ChatScopes()
    {
        var h = new Harness(2);
        Assert.True(h.Send(0, AdvNetCommands.Chat("/P1 secret")));
        Assert.True(h.Send(1, AdvNetCommands.Chat("hello all")));
        var c0 = h.Clients[0].Chat.ToList();
        var c1 = h.Clients[1].Chat.ToList();
        Assert.Contains(c1, l => l.Text == "secret" && l.Scope == "private");
        Assert.Contains(c0, l => l.Text == "secret");
        Assert.Contains(c0, l => l.Text == "hello all");
        Assert.False(h.Send(0, AdvNetCommands.Chat("/nobody hi")));
        // "/r " (UI/MPChatInGame/CommandRace.txt): the players of the sender's race, the sender included.
        Assert.True(h.Send(0, AdvNetCommands.Chat("/r fellows")));
        Assert.Contains(h.Clients[0].Chat, l => l.Text == "fellows" && l.Scope == "race");
    }

    [Fact]
    public void GhostsMoveSpendingEnergyDuringEnemyTurns()
    {
        var h = new Harness(2, s => s.GhostMode = true);
        var waiting = h.Clients.Single(c => !c.IsMyTurn);
        int side = waiting.MySide;
        var ghosts = waiting.Ghosts!["ghosts"]!.AsArray().Where(g => (int)g!["owner"]! == waiting.MyPlayer).ToList();
        Assert.NotEmpty(ghosts);
        var gh = ghosts[0]!;
        int energy = (int)gh["energy"]!;
        Assert.True(energy >= Env.GhostData.EnergyReviveBase);
        // A tile two or more steps away that the ghost's path search reaches over its ghost layer.
        var at = new H5.Adventure.Map.Tile((int)gh["x"]!, (int)gh["y"]!, (int)gh["floor"]!);
        var fl = h.Session.Game.Map.Floor(at.Floor)!;
        var layer = h.Session.Ghosts!.FogOf(waiting.MyPlayer, at.Floor)!;
        var to = Enumerable.Range(-3, 7).SelectMany(dy => Enumerable.Range(-3, 7).Select(dx => new H5.Adventure.Map.Tile(at.X + dx, at.Y + dy, at.Floor)))
            .First(t => fl.InBounds(t.X, t.Y) && Math.Max(Math.Abs(t.X - at.X), Math.Abs(t.Y - at.Y)) >= 2
                && h.Session.Game.FindGhostPath(waiting.MyPlayer, at, t, 100, x => layer[x.Y * fl.Width + x.X]) != null
                && !h.Session.Game.S.Heroes.Any(x => x.Alive && x.Pos == t));
        Assert.True(h.Send(side, AdvNetCommands.GhostMove((int)gh["ghost"]!, to.X, to.Y, to.Floor)), string.Join(";", h.Rejections));
        var after = waiting.Ghosts!["ghosts"]!.AsArray().First(g => (int)g!["ghost"]! == (int)gh["ghost"]!)!;
        Assert.True((int)after["energy"]! < energy);
        // The active player cannot use ghosts.
        var active = h.Clients.Single(c => c.IsMyTurn);
        Assert.False(h.Send(active.MySide, AdvNetCommands.GhostMove((int)gh["ghost"]!, 0, 0, 0)));
        // The energy is set only at the handover (00998060 → 0098d7d0), it does not grow during the turn.
        h.Tick(61_000);
        var later = waiting.Ghosts!["ghosts"]!.AsArray().First(g => (int)g!["ghost"]! == (int)gh["ghost"]!)!;
        Assert.Equal((int)after["energy"]!, (int)later["energy"]!);
    }
}

public class GhostStateTests
{
    [Fact]
    public void WaitingHumansAreGhostsOnlyWithGhostMode()
    {
        // 00998060: Ghost Mode, sequential turns, a human to move → the other alive humans have turn state 2
        // (IsPlayerInGhostMode); the player to move does not.
        var h = new Harness(2, s => s.GhostMode = true);
        var active = h.Clients.Single(c => c.IsMyTurn);
        var waiting = h.Clients.Single(c => !c.IsMyTurn);
        Assert.True(h.Session.InGhostMode(waiting.MyPlayer));
        Assert.False(h.Session.InGhostMode(active.MyPlayer));
        var off = new Harness(2);
        Assert.False(off.Session.InGhostMode(off.Clients.Single(c => !c.IsMyTurn).MyPlayer));
    }
}

public class LoopbackTests
{
    /// <summary>A wait that only fails when nothing at all happens for this long (the test is CPU-bound, not timed).</summary>
    static readonly TimeSpan Stall = TimeSpan.FromMinutes(3);
    /// <summary>Last-resort cap for a game that keeps moving but never gets anywhere.</summary>
    static readonly TimeSpan Cap = TimeSpan.FromMinutes(30);
    /// <summary>Longest stretch the bots may send nothing (computer turns and the other side's play run meanwhile).</summary>
    static readonly TimeSpan BotIdle = TimeSpan.FromMinutes(10);

    [Fact]
    public async Task NetworkedGameAndReconnectReplay()
    {
        var factory = new AdventureSessionFactory(Env.Maps);
        await using var server = new LobbyServer(new IGameSessionFactory[] { factory }) { IdleTimeout = Env.NoIdleTimeout };
        server.Start(0, System.Net.IPAddress.Loopback);

        var clients = new NetClient[2];
        var replicas = new AdventureNetReplica?[2];
        var inbox = new List<Message>[] { new(), new() };
        string? token0 = null;
        int lastSeq0 = 0, received = 0;
        for (int i = 0; i < 2; i++)
        {
            int k = i;
            clients[i] = new NetClient { IdleTimeout = Env.NoIdleTimeout, ConnectTimeout = Patience.Connect };
            clients[i].MessageReceived += m =>
            {
                switch (m)
                {
                    case Welcome w when k == 0: token0 = w.ResumeToken; break;
                    case GameStarted gs: replicas[k] = new AdventureNetReplica(Env.Maps, gs); break;
                    case GameUpdate u:
                        replicas[k]!.Apply(u);
                        if (k == 0) lastSeq0 = u.Seq;
                        break;
                }
                inbox[k].Add(m);
                received++;
            };
            await clients[i].ConnectAsync("127.0.0.1", server.Port, $"P{i}", "");
        }
        // Polls until the condition holds; fails only when no message arrives for Stall (or after Cap).
        async Task Pump(Func<bool> until, Action? step = null, Func<string>? state = null)
        {
            var start = DateTime.UtcNow;
            var lastProgress = start;
            int seen = received;
            while (!until())
            {
                foreach (var c in clients) c.Poll();
                step?.Invoke();
                if (received != seen) { seen = received; lastProgress = DateTime.UtcNow; }
                var now = DateTime.UtcNow;
                if (now - lastProgress >= Stall || now - start >= Cap)
                    Assert.Fail($"no progress (day {replicas[0]?.View.Day}): " + string.Join(",", inbox[0].TakeLast(5).Select(m => m.GetType().Name)) + state?.Invoke());
                await Task.Delay(1);
            }
        }
        await Pump(() => clients.All(c => c.Connected));
        clients[0].Send(new CreateRoom("adv", "adventure", 2, null, Env.Settings()));
        await Pump(() => inbox[0].OfType<RoomState>().Any());
        var room = inbox[0].OfType<RoomState>().First().RoomId;
        clients[1].Send(new JoinRoom(room, null));
        clients[1].Send(new SetReady(true));
        await Pump(() => inbox[0].OfType<RoomState>().Any(r => r.Players.Count == 2 && r.Players[1].Ready));
        clients[0].Send(new StartGame());
        await Pump(() => replicas.All(r => r != null));

        // The amount of play to day 3 depends on the server's random seed (a day-1 battle can take 100+ commands, each
        // costing real CPU on host and replicas), so this waits on progress, not on a wall-clock budget.
        // The bots' last commands and both replicas' state go into the failure message: an MMH55 run once hit the 30-minute
        // cap on day 1 with updates still arriving (not reproduced in 21 later runs nor in 212 seeds through the Harness).
        var bots = new[] { new ClientBot(1), new ClientBot(2) };
        var sent = new Queue<string>();
        var lastSent = DateTime.UtcNow;
        string State()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 2; i++)
            {
                var r = replicas[i]!;
                sb.Append($"\nside {i}: my turn {r.IsMyTurn}, pending {clients[i].PendingCommands}, connected {clients[i].Connected}, battle ")
                  .Append(r.Battle == null ? "none" : $"my turn {r.Battle.IsMyTurn}").Append($", choice {r.View.Choice != null}, day {r.View.Day}");
            }
            return sb.Append("\nlast commands: ").Append(string.Join(" | ", sent)).ToString();
        }
        await Pump(() => replicas[0]!.View.Day >= 3, () =>
        {
            for (int i = 0; i < 2; i++)
                if (clients[i].PendingCommands == 0 && bots[i].Decide(replicas[i]!) is { } cmd)
                {
                    clients[i].SendCommand(cmd);
                    var text = cmd.ToJsonString();
                    sent.Enqueue($"{i}: {(text.Length > 160 ? text[..160] : text)}");
                    if (sent.Count > 12) sent.Dequeue();
                    lastSent = DateTime.UtcNow;
                }
            Assert.All(replicas, r => Assert.False(r!.Desynced));
            if (DateTime.UtcNow - lastSent >= BotIdle) Assert.Fail("the bots sent nothing for " + BotIdle + State());
        }, State);

        // Reconnect as side 0 from scratch: the per-side log must rebuild an identical view. Compared at the last update
        // side 0 applied (the host may publish more, e.g. script timers, while the fresh connection is replayed).
        await Pump(() => clients[0].PendingCommands == 0 && clients[1].PendingCommands == 0);
        foreach (var c in clients) c.Poll();
        int atSeq = lastSeq0;
        var expected = JsonDiff.CanonicalHash(JsonNode.Parse(replicas[0]!.View.Serialize()));
        // Retire the old side-0 client first: left alive it would redial with the same token and take the seat back,
        // and the host's handover disposes the fresh connection with its replay still unsent.
        await clients[0].DisposeAsync();

        AdventureNetReplica? fresh = null;
        string? freshAtSeq = null;
        bool resumed = false, freshDesynced = false;
        var conn = await Connection.ConnectAsync("127.0.0.1", server.Port);
        conn.Received += (_, m) =>
        {
            lock (inbox) switch (m)
            {
                case GameStarted gs: fresh = new AdventureNetReplica(Env.Maps, gs); break;
                case GameUpdate u:
                    fresh!.Apply(u);
                    freshDesynced |= fresh.Desynced;
                    if (u.Seq == atSeq) freshAtSeq = JsonDiff.CanonicalHash(JsonNode.Parse(fresh.View.Serialize()));
                    break;
                case Resumed: resumed = true; break;
            }
        };
        conn.Start();
        conn.Send(new Hello(ProtocolInfo.Version, "P0", "", token0, -1));
        var deadline = DateTime.UtcNow + Stall;
        while (!Volatile.Read(ref resumed) && DateTime.UtcNow < deadline) await Task.Delay(10);
        lock (inbox)
        {
            Assert.True(resumed);
            Assert.False(freshDesynced);
            Assert.Equal(expected, freshAtSeq);
        }
        await conn.DisposeAsync();
        foreach (var c in clients) await c.DisposeAsync();
    }
}

/// <summary>
/// Network games host the map scripts only on maps with a MapScript resource (FUN_00992d00, 0x00992d2a); the optional
/// MMH55_Utility mode (AdvNetSettings.ScriptsOnEveryMap = 55u.dll RemoveMapScriptCheck) runs them on every map.
/// A2M1 has no map script on either data set.
/// </summary>
public class NetScriptsOnEveryMapTests
{
    [Fact]
    public void MapWithoutScriptRunsScriptsOnlyInTheUtilityMode()
    {
        Assert.Null(Env.Maps.Load(new AdvNetSettings { Map = Env.TestMap }).Map.ScriptPath);
        Assert.False(new Harness(2).Session.ScriptsRunning);
        Assert.True(new Harness(2, s => s.ScriptsOnEveryMap = true).Session.ScriptsRunning);
        Assert.True(AdvNetSettings.From(Env.Settings(s => s.ScriptsOnEveryMap = true)).ScriptsOnEveryMap);
    }
}
