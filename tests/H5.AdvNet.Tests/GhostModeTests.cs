using System.Text.Json.Nodes;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.AdvNet;

namespace H5.AdvNet.Tests;

/// <summary>Ghost Mode on the host: ghosts per player, the touch handler 0044ed60 and the per-turn processing 0044ecd0.</summary>
public class GhostModeTests
{
    sealed class Game
    {
        public readonly Harness H = new(2, s => s.GhostMode = true);
        public GhostMode G => H.Session.Ghosts!;
        public AdventureNetReplica Waiting => H.Clients.Single(c => !c.IsMyTurn);
        public AdventureNetReplica Active => H.Clients.Single(c => c.IsMyTurn);
        public H5.Adventure.Engine.Adventure Engine => H.Session.Game;

        public Ghost GhostOf(int player) => G.Ghosts.First(g => g.Owner == player);

        /// <summary>Puts the ghost next to <paramref name="t"/> and sends a touch; returns the refusal (null = accepted).</summary>
        public string? Touch(AdventureNetReplica c, Ghost gh, Tile t, string mode, int target, bool hero)
        {
            gh.Pos = new Tile(t.X > 1 ? t.X - 1 : t.X + 1, t.Y, t.Floor);
            int before = H.Rejections.Count;
            H.Send(c.MySide, AdvNetCommands.GhostTouch(gh.Id, mode, target, hero));
            return H.Rejections.Count > before ? H.Rejections[^1] : null;
        }

        /// <summary>Ends the active turn, through the 5 s Ghost Mode countdown (00998520 / 0098c510) when it runs.</summary>
        public void EndTurn()
        {
            Assert.True(H.Send(Active.MySide, AdvNetCommands.Adv(new EndTurnCmd())), string.Join("; ", H.Rejections));
            if (H.Session.GhostCountdown) H.Tick(AdventureNetSession.GhostEndMs);
        }

        public string? LastSign(int player) => G.Signs.LastOrDefault(s => s.Player == player)?.Key;
    }

    [Fact]
    public void EachHumanPlayerStartsWithOneGhostOfItsRaceNotOnePerHero() // 0041ecd0 → 00bc8910, 00ca13b0
    {
        var g = new Game();
        foreach (var c in g.H.Clients)
        {
            var mine = g.G.Ghosts.Where(x => x.Owner == c.MyPlayer).ToList();
            Assert.Single(mine);
            var p = g.Engine.S.Players.Find(x => x.Index == c.MyPlayer)!;
            Assert.Equal(g.G.Data.ClassFor(p.Race).Id, mine[0].Class);
        }
        // Only the waiting player's ghosts have energy; the active one's are idle.
        Assert.Equal(GhostRules.Revive(g.G.Data, 0), g.GhostOf(g.Waiting.MyPlayer).Available);
        Assert.Equal(0, g.GhostOf(g.Active.MyPlayer).Available);
    }

    [Fact]
    public void ACurseTakesHoldAtTheNextTurnAndADispelLiftsIt() // 0044ed60 mode 0 / 0xf2, 0044ecd0
    {
        var g = new Game();
        int enemy = g.Active.MyPlayer, me = g.Waiting.MyPlayer;
        var hero = g.Engine.S.Heroes.First(h => h.Alive && h.Owner == enemy);
        int atk = g.Engine.HeroAttack(hero), mor = g.Engine.HeroMoraleStat(hero), baseAtk = hero.Attack;
        var gh = g.GhostOf(me);
        Assert.Null(g.Touch(g.Waiting, gh, hero.Pos, "touch", hero.Id, hero: true));
        Assert.Equal("GHOST_CURSE", g.LastSign(me));
        Assert.Equal(GhostRules.Revive(g.G.Data, 0) - g.G.Data.TouchObjectCost, gh.Available);
        Assert.Equal(atk, g.Engine.HeroAttack(hero));   // pending until the next processing
        // Touching it again is refused before any energy is spent.
        Assert.Equal("side " + g.Waiting.MySide + ": GHOST_CANT_CURSE", g.Touch(g.Waiting, gh, hero.Pos, "touch", hero.Id, hero: true));
        Assert.Equal(GhostRules.Revive(g.G.Data, 0) - g.G.Data.TouchObjectCost, gh.Available);
        g.EndTurn();
        int pen = GhostRules.CursePenalty(gh.Level(GhostSkills.Curse));
        Assert.Equal(Math.Max(0, atk - pen), g.Engine.HeroAttack(hero));
        Assert.Equal(baseAtk, hero.Attack);   // read live by the getters (00b4cc50 − hero +0x228 vf 0x38), base untouched
        int low = g.Engine.LowestPrimary(hero);
        Assert.Equal(mor - GhostRules.Curse(gh.Level(GhostSkills.Curse), 0x3c, low), g.Engine.HeroMoraleStat(hero));
        // The curse stays over the turns until the hero's owner dispels it.
        g.EndTurn();
        g.EndTurn();
        Assert.Equal(Math.Max(0, atk - pen), g.Engine.HeroAttack(hero));
        // The cursing player moves: the hero's owner waits and dispels with its ghost.
        Assert.Equal(me, g.Active.MyPlayer);
        var mine = g.GhostOf(enemy);
        Assert.Null(g.Touch(g.Waiting, mine, hero.Pos, "dispel", hero.Id, hero: true));
        Assert.Equal("GHOST_DISPELED", g.LastSign(enemy));
        Assert.Equal("side " + g.Waiting.MySide + ": GHOST_CANT_DISPEL", g.Touch(g.Waiting, mine, hero.Pos, "dispel", hero.Id, hero: true));
        g.EndTurn();
        Assert.Equal(atk, g.Engine.HeroAttack(hero));
        Assert.Equal(mor, g.Engine.HeroMoraleStat(hero));
    }

    [Fact]
    public void LevelLossPrefersTheContestGroupOrTheCurseSkill() // 00ca2db0 group {Devour, Revenge, Speed}; 00ca2cc0 the type's skill
    {
        var g = new Game();
        var gh = g.GhostOf(g.Waiting.MyPlayer);
        foreach (var s in GhostSkills.All) gh.Levels[s] = 2;
        gh.Levels[GhostSkills.Haunt] = 9;
        gh.Levels[GhostSkills.Speed] = 4;
        g.G.LoseLevels(gh, 2, null);     // a Devour contest: Speed (the group's highest) before the higher Haunt
        Assert.Equal(2, gh.Level(GhostSkills.Speed));
        Assert.Equal(9, gh.Level(GhostSkills.Haunt));
        g.G.LoseLevels(gh, 1, GhostSkills.Curse);   // a dispel of a curse: the Curse skill
        Assert.Equal(1, gh.Level(GhostSkills.Curse));
        g.G.LoseLevels(gh, 1, GhostSkills.Curse);   // Curse at 1: the highest above 1
        Assert.Equal(8, gh.Level(GhostSkills.Haunt));
    }

    [Fact]
    public void EnergyIsSetAtTheHandoverFromTheTurnLengths() // 00998060 → 0098d7d0 → 00ca1890 / 00ca1790
    {
        var g = new Game();
        int a = g.Active.MyPlayer, w = g.Waiting.MyPlayer;
        var humans = new HashSet<int> { a, w };
        g.G.BeginTurn(a, humans, 100_000);
        g.G.BeginTurn(w, humans, 250_000);   // a's turn lasted 150 s
        g.G.BeginTurn(a, humans, 320_000);   // w's turn lasted 70 s
        // w just became a ghost: the turn before its own (a's, 150 s → 2 whole minutes).
        Assert.Equal(GhostRules.Revive(g.G.Data, 150_000), g.GhostOf(w).Available);
        Assert.Equal(0, g.GhostOf(a).Available);
        g.G.BeginTurn(w, humans, 330_000);   // a's turn lasted 10 s; a was active: the turn before its own, w's 70 s
        Assert.Equal(GhostRules.Revive(g.G.Data, 70_000), g.GhostOf(a).Available);
    }

    [Fact]
    public void RefusalsFollowTheHandlersOrder() // 0044ed60: own team, dispel without enemies, guard twice, energy
    {
        var g = new Game();
        int me = g.Waiting.MyPlayer;
        var gh = g.GhostOf(me);
        var own = g.Engine.S.Heroes.First(h => h.Alive && h.Owner == me);
        string side = "side " + g.Waiting.MySide + ": ";
        Assert.Equal(side + "GHOST_CANT_CURSE", g.Touch(g.Waiting, gh, own.Pos, "touch", own.Id, hero: true));
        Assert.Equal(side + "GHOST_CANT_DISPEL", g.Touch(g.Waiting, gh, own.Pos, "dispel", own.Id, hero: true));
        Assert.Null(g.Touch(g.Waiting, gh, own.Pos, "guard", own.Id, hero: true));   // a guard needs no ownership check
        Assert.Equal("GHOST_GUARDED", g.LastSign(me));
        Assert.Equal(side + "GHOST_CANT_GUARD", g.Touch(g.Waiting, gh, own.Pos, "guard", own.Id, hero: true));
        var enemy = g.Engine.S.Heroes.First(h => h.Alive && h.Owner == g.Active.MyPlayer);
        gh.Spent = gh.Revived;
        Assert.Equal(side + "GHOST_NOT_ENOUGH_ENERGY", g.Touch(g.Waiting, gh, enemy.Pos, "touch", enemy.Id, hero: true));
    }

    [Fact]
    public void UnspentEnergyGoesIntoTheDefaultSkillAtTheHandover() // 0098d680 → 00ca18c0; 00ca1790 sets the new energy
    {
        var g = new Game();
        int me = g.Waiting.MyPlayer;
        var gh = g.GhostOf(me);
        string skill = gh.DefaultUpgrade;
        int exp = gh.Experience[skill], left = gh.Available;
        Assert.True(left > 0);
        g.EndTurn();
        Assert.Equal(exp + left, gh.Experience[skill]);
        g.EndTurn();
        Assert.Equal(GhostRules.Revive(g.G.Data, 0), gh.Available);
    }

    [Fact]
    public void AnAttackingGhostCannotMove() // 00bc7f50
    {
        var g = new Game();
        var gh = g.GhostOf(g.Waiting.MyPlayer);
        gh.Attacking = true;
        Assert.False(g.H.Send(g.Waiting.MySide, AdvNetCommands.GhostMove(gh.Id, gh.Pos.X + 1, gh.Pos.Y, gh.Pos.Floor)));
        Assert.Equal("GHOST_CANNOT_MOVE_ATTACKING", g.LastSign(g.Waiting.MyPlayer));
    }

    [Fact]
    public void TheSignsReachOnlyTheGhostsOwner()
    {
        var g = new Game();
        var gh = g.GhostOf(g.Waiting.MyPlayer);
        var own = g.Engine.S.Heroes.First(h => h.Alive && h.Owner == g.Waiting.MyPlayer);
        g.Touch(g.Waiting, gh, own.Pos, "touch", own.Id, hero: true);
        g.H.Tick(100);   // a refusal's sign goes out with the next update
        Assert.Contains(g.Waiting.Ghosts!["signs"]!.AsArray(), s => (string)s!["key"]! == "GHOST_CANT_CURSE");
        Assert.DoesNotContain(g.Active.Ghosts?["signs"]?.AsArray() ?? new JsonArray(), s => (string)s!["key"]! == "GHOST_CANT_CURSE");
    }

    [Fact]
    public void ASoulstoneAddsAGhostOfAnUnownedClassUpToEight() // 00a82c40 type 0xc → 00a82570, 00ca1c90
    {
        var g = new Game();
        int me = g.Waiting.MyPlayer;
        var at = g.GhostOf(me).Pos;
        for (int n = 2; n <= GhostMode.MaxGhostsPerPlayer; n++)
        {
            Assert.True(g.Engine.SoulstoneHook!(me, at));
            Assert.Equal("GHOST_NEW_GAINED", g.LastSign(me));
            var mine = g.G.Ghosts.Where(x => x.Owner == me).ToList();
            Assert.Equal(n, mine.Count);
            if (n <= g.G.Data.Classes.Count) Assert.Equal(n, mine.Select(x => x.Class).Distinct().Count());
            // 00ca1c90: the last class of the table the player does not own yet, at the soulstone's tile.
            var owned = mine.Take(n - 1).Select(x => x.Class).ToHashSet();
            Assert.Equal(g.G.Data.Classes.Last(c => !owned.Contains(c.Id)).Id, mine[^1].Class);
            Assert.Equal(at, mine[^1].Pos);
        }
        Assert.False(g.Engine.SoulstoneHook!(me, at));
        Assert.Equal("GHOST_CANT_TAKE_TOO_MANY", g.LastSign(me));
    }

    [Fact]
    public void EndingATurnWithAGhostWaitingRunsTheFiveSecondCountdown() // 00998520 / 0098c510, vf 0x1c8 / 0x1cc, 0098e690
    {
        var g = new Game();
        var active = g.Active;
        var waiting = g.Waiting;
        Assert.Equal(1, (int)waiting.Ghosts!["phase"]!);
        Assert.Equal(1, (int)waiting.Ghosts!["phases"]!);
        Assert.Equal(0, (int)active.Ghosts!["phases"]!);
        Assert.True(g.H.Send(active.MySide, AdvNetCommands.Adv(new EndTurnCmd())));
        Assert.True(g.H.Session.GhostCountdown);
        Assert.Equal(AdventureNetSession.GhostEndMs, (int)waiting.Ghosts!["countdownMs"]!);
        // The ghosts are blocked meanwhile (00603980), and the ending player can do nothing more.
        var gh = g.GhostOf(waiting.MyPlayer);
        Assert.False(g.H.Send(waiting.MySide, AdvNetCommands.GhostMove(gh.Id, gh.Pos.X, gh.Pos.Y + 1, gh.Pos.Floor)));
        Assert.Contains("the turn is ending", g.H.Rejections[^1]);
        g.H.Tick(AdventureNetSession.GhostEndMs - 1);
        Assert.True(active.IsMyTurn);
        g.H.Tick(1);
        Assert.False(g.H.Session.GhostCountdown);
        Assert.False(active.IsMyTurn);
        Assert.True(waiting.IsMyTurn);
        Assert.Null(waiting.Ghosts!["countdownMs"]);
    }

    [Fact]
    public void AFarTouchWalksNextToTheTargetAndTouchesOnArrival() // 006007f0, 00bc7cb0 / 008dffd0 / 00bc7d20, 00bc8290
    {
        var g = new Game();
        int me = g.Waiting.MyPlayer;
        var hero = g.Engine.S.Heroes.First(h => h.Alive && h.Owner == g.Active.MyPlayer);
        var gh = g.GhostOf(me);
        g.G.Place(gh, new Tile(hero.Pos.X > 5 ? hero.Pos.X - 4 : hero.Pos.X + 4, hero.Pos.Y, hero.Pos.Floor));
        int before = gh.Available;
        Assert.True(g.H.Send(g.Waiting.MySide, AdvNetCommands.GhostTouch(gh.Id, "touch", hero.Id, hero: true)));
        Assert.Equal(1, Math.Max(Math.Abs(gh.Pos.X - hero.Pos.X), Math.Abs(gh.Pos.Y - hero.Pos.Y)));
        // At least three steps paid (the ghost's route; the last one into the hero's tile is never taken); then the touch.
        Assert.True(before - gh.Available >= 3 * GhostRules.MoveCost(g.G.Data, gh.Level(GhostSkills.Speed), false) + g.G.Data.TouchObjectCost);
        Assert.Equal("GHOST_CURSE", g.LastSign(me));
    }

    [Fact]
    public void APossessedMonsterGivesTheBattleThePossessorsLevels() // 0044d920, 0044db60, 008a19e0
    {
        var g = new Game();
        int enemy = g.Active.MyPlayer, me = g.Waiting.MyPlayer;
        var gh = g.GhostOf(me);
        var map = g.Engine.Map;
        int obj = Enumerable.Range(0, map.Objects.Count).First(i => map.Objects[i].Kind == H5.Adventure.Map.ObjectKind.Monster
            && g.Engine.S.Objects.ContainsKey(i));
        Assert.Null(g.Touch(g.Waiting, gh, map.Objects[obj].Pos, "touch", obj, hero: false));
        Assert.Equal("GHOST_POSSESS", g.LastSign(me));
        Assert.Empty(g.G.PossessLevels(obj, enemy)!);   // pending until the next processing
        g.EndTurn();
        Assert.Equal(new[] { gh.Level(GhostSkills.Possess) }, g.G.PossessLevels(obj, enemy));
        Assert.Empty(g.G.PossessLevels(obj, me)!);   // the possessor is never on the attacker's team
        Assert.Equal(new[] { gh.Level(GhostSkills.Possess) }, g.Engine.GhostPossessHook!(obj, enemy));
    }

    [Fact]
    public void TheGhostsVisionFillsItsOwnersGhostLayerOnly() // 00bc87a0 / 00bc7b50 → 0098f4e0(r, 1, layer 1, mode 0), 004fbf80
    {
        var g = new Game();
        int me = g.Waiting.MyPlayer, enemy = g.Active.MyPlayer;
        var gh = g.GhostOf(me);
        var map = g.Engine.Map;
        var f = map.Floor(gh.Pos.Floor)!;
        int r = g.G.Data.BaseVisibleRange;
        bool Seen(Tile t) => g.G.FogOf(me, t.Floor) is { } l && l[t.Y * f.Width + t.X];
        // The creation reveals the disc around the start tile.
        Assert.True(Seen(gh.Pos));
        var start = g.GhostOf(me).Pos;
        // The other player's layer holds only its own ghost's sight, and the normal explored tiles are untouched by ghosts.
        var mineNormal = g.Engine.S.Players.Find(p => p.Index == me)!.Explored[gh.Pos.Floor].ToArray();
        // A far walk reveals around every tile it crosses.
        var hero = g.Engine.S.Heroes.First(h => h.Alive && h.Owner == enemy);
        g.G.Place(gh, new Tile(hero.Pos.X > 5 ? hero.Pos.X - 4 : hero.Pos.X + 4, hero.Pos.Y, hero.Pos.Floor));
        var from = gh.Pos;
        Assert.True(g.H.Send(g.Waiting.MySide, AdvNetCommands.GhostTouch(gh.Id, "touch", hero.Id, hero: true)));
        Assert.True(Seen(gh.Pos));
        var far = new Tile(Math.Clamp(gh.Pos.X + Math.Sign(gh.Pos.X - from.X) * r, 0, f.Width - 1), gh.Pos.Y, gh.Pos.Floor);
        Assert.Equal(far.X > map.BorderSize - 1 && far.X < f.Width - map.BorderSize, Seen(far));
        Assert.Equal(mineNormal, g.Engine.S.Players.Find(p => p.Index == me)!.Explored[gh.Pos.Floor]);
        // The view carries the layer (and the state that picks it) to the owner's client.
        Assert.True((bool?)g.Waiting.Ghosts!["inGhostMode"]);
        Assert.False((bool?)g.Active.Ghosts!["inGhostMode"]);
        var layer = g.Waiting.GhostFog![gh.Pos.Floor];
        Assert.Equal(g.G.FogOf(me, gh.Pos.Floor), layer);
        Assert.True(layer[start.Y * f.Width + start.X]);
    }

    [Fact]
    public void WhatOnlyTheGhostSawIsSentWhileThePlayerIsAGhost() // 004fbf80: state 2 shows the ghost layer +0xc8
    {
        var g = new Game();
        int me = g.Waiting.MyPlayer, enemy = g.Active.MyPlayer;
        var gh = g.GhostOf(me);
        var map = g.Engine.Map;
        var hero = g.Engine.S.Heroes.First(h => h.Alive && h.Owner == enemy);
        g.G.Place(gh, new Tile(hero.Pos.X > 5 ? hero.Pos.X - 4 : hero.Pos.X + 4, hero.Pos.Y, hero.Pos.Floor));
        Assert.True(g.H.Send(g.Waiting.MySide, AdvNetCommands.GhostTouch(gh.Id, "touch", hero.Id, hero: true)));
        var mine = g.Engine.S.Players.Find(p => p.Index == me)!;
        var f = map.Floor(hero.Pos.Floor)!;
        var layer = g.G.FogOf(me, hero.Pos.Floor)!;
        var only = Enumerable.Range(0, layer.Length).Where(i => layer[i]).Select(i => new Tile(i % f.Width, i / f.Width, hero.Pos.Floor))
            .FirstOrDefault(t => !ViewFilter.Sees(map, mine, t), new Tile(-1, -1));
        Assert.True(only.X >= 0, "the ghost saw a tile its owner had not explored");
        Assert.True(ViewFilter.WithGhostLayer(me, fl => g.G.FogOf(me, fl), () => ViewFilter.Sees(map, mine, only)));
        Assert.False(ViewFilter.WithGhostLayer(me, null, () => ViewFilter.Sees(map, mine, only)));
        // The enemy hero the ghost stands by is in the waiting player's view.
        Assert.Contains(g.Waiting.View.Heroes, h => h.Id == hero.Id);
    }

    [SkippableFact]
    public void AClickKeepsARouteAndTheSecondClickOrMoveHeroWalksIt() // 006007f0: CSetWalkPathCmd, then CMoveCmd 005d51c0; 006049d0
    {
        var g = new Game();
        var gh = g.GhostOf(g.Waiting.MyPlayer);
        var f = g.Engine.Map.Floor(gh.Pos.Floor)!;
        var layer = g.G.FogOf(gh.Owner, gh.Pos.Floor)!;
        var to = Enumerable.Range(-4, 9).SelectMany(dy => Enumerable.Range(-4, 9).Select(dx => new Tile(gh.Pos.X + dx, gh.Pos.Y + dy, gh.Pos.Floor)))
            .Where(t => f.InBounds(t.X, t.Y) && Math.Max(Math.Abs(t.X - gh.Pos.X), Math.Abs(t.Y - gh.Pos.Y)) >= 3)
            .FirstOrDefault(t => g.Engine.FindGhostPath(gh.Owner, gh.Pos, t, 100, x => layer[x.Y * f.Width + x.X]) is { Count: >= 3 } p
                && !g.Engine.S.Heroes.Any(h => h.Alive && h.Pos == t), new Tile(-1, -1));
        Require.That(to.X >= 0, "no ghost route 3 tiles away on this map");
        var start = gh.Pos;
        int before = gh.Available;
        Assert.True(g.H.Send(g.Waiting.MySide, AdvNetCommands.GhostPathTo(gh.Id, to.X, to.Y, to.Floor)), string.Join(";", g.H.Rejections));
        Require.That(gh.Route != null, "no ghost route 3 tiles away on this map");
        Assert.Equal(start, gh.Pos);   // the route is only stored
        Assert.Equal(start, gh.Route![0]);
        Assert.Equal(to, gh.Route[^1]);
        Assert.Equal(before, gh.Available);
        var mine = g.Waiting.Ghosts!["ghosts"]!.AsArray().First(n => (int)n!["ghost"]! == gh.Id)!;
        Assert.Equal(gh.Route.Count - 1, mine["route"]!.AsArray().Count);
        Assert.True(g.H.Send(g.Waiting.MySide, AdvNetCommands.GhostGo(gh.Id)), string.Join(";", g.H.Rejections));
        Assert.Equal(to, gh.Pos);
        Assert.Null(gh.Route);
        Assert.True(gh.Available < before);
        Assert.False(g.H.Send(g.Waiting.MySide, AdvNetCommands.GhostGo(gh.Id)));   // no route left
    }

    [SkippableFact]
    public void TheGhostsPathGoesAroundRefusedCellsAndNotThroughItsUnexploredTiles() // 00ceb540 kind 3; 00c08890 → 009d1350
    {
        var g = new Game();
        var eng = g.Engine;
        var gh = g.GhostOf(g.Waiting.MyPlayer);
        var f = eng.Map.Floor(gh.Pos.Floor)!;
        int b = 10;
        // A cell whose straight neighbour two steps on is enterable but the one between is refused.
        Tile? from = null, to = null;
        for (int y = b; y < f.Height - b && from == null; y++)
            for (int x = b; x < f.Width - b && from == null; x++)
                if (eng.FindGhostPath(gh.Owner, new Tile(x, y, gh.Pos.Floor), new Tile(x + 2, y, gh.Pos.Floor), 100, _ => true) is { Count: 3 }
                    && eng.FindGhostPath(gh.Owner, new Tile(x, y, gh.Pos.Floor), new Tile(x + 1, y, gh.Pos.Floor), 100, _ => true) == null)
                { from = new Tile(x, y, gh.Pos.Floor); to = new Tile(x + 2, y, gh.Pos.Floor); }
        Require.That(from != null, "no refused cell between two free ones on this map");
        var path = eng.FindGhostPath(gh.Owner, from!.Value, to!.Value, 100, _ => true)!;
        Assert.DoesNotContain(new Tile(from.Value.X + 1, from.Value.Y, from.Value.Floor), path);
        // Only the start explored: a neighbour is reached, nothing beyond it.
        Assert.Null(eng.FindGhostPath(gh.Owner, from.Value, to.Value, 100, t => t == from.Value));
        // 00ca9a20: a diagonal step costs round(base·√2) unless the movement left lies in [base, round(base·√2)).
        Assert.Equal(141, H5.Adventure.Engine.Adventure.GhostStep(100, true, 1000));
        Assert.Equal(100, H5.Adventure.Engine.Adventure.GhostStep(100, true, 120));
        Assert.Equal(141, H5.Adventure.Engine.Adventure.GhostStep(100, true, 50));
        Assert.Equal(100, H5.Adventure.Engine.Adventure.GhostStep(100, false, 0));
    }

    [Fact]
    public void TheGhostLayerGoesIntoTheNetworkSave() // CPlayer serializer 00501940: grid +0xc8 at tag 0x13
    {
        var g = new Game();
        int me = g.Waiting.MyPlayer;
        var gh = g.GhostOf(me);
        var before = (bool[])g.G.FogOf(me, gh.Pos.Floor)!.Clone();
        var snap = g.G.Snapshot(0);
        g.G.Restore(snap, 0);
        Assert.Equal(before, g.G.FogOf(me, gh.Pos.Floor));
        Assert.Null(g.G.FogOf(me, gh.Pos.Floor + 7));
    }

    [Fact]
    public void GhostModeStateGoesIntoTheNetworkSave() // CGhost serializer 00ca3190; factories 00ca34d0 / 00bc9280
    {
        var g = new Game();
        var gh = g.GhostOf(g.Waiting.MyPlayer);
        gh.Levels[GhostSkills.Speed] = 3;
        gh.Attacking = true;
        var snap = g.G.Snapshot(5000);
        var text = snap.ToJsonString();
        g.G.Ghosts.Clear();
        g.G.Restore(snap, 9000);
        Assert.Equal(text, g.G.Snapshot(9000).ToJsonString());   // the turn times are kept relative to the clock
        var back = g.GhostOf(g.Waiting.MyPlayer);
        Assert.Equal(3, back.Level(GhostSkills.Speed));
        Assert.True(back.Attacking);
        Assert.Equal(gh.Pos, back.Pos);
    }
}
