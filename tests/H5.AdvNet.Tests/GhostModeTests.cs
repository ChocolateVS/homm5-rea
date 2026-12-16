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

        public void EndTurn() => Assert.True(H.Send(Active.MySide, AdvNetCommands.Adv(new EndTurnCmd())), string.Join("; ", H.Rejections));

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
        int atk = hero.Attack;
        var gh = g.GhostOf(me);
        Assert.Null(g.Touch(g.Waiting, gh, hero.Pos, "touch", hero.Id, hero: true));
        Assert.Equal("GHOST_CURSE", g.LastSign(me));
        Assert.Equal(GhostRules.Revive(g.G.Data, 0) - g.G.Data.TouchObjectCost, gh.Available);
        Assert.Equal(atk, hero.Attack);   // pending until the next processing
        // Touching it again is refused before any energy is spent.
        Assert.Equal("side " + g.Waiting.MySide + ": GHOST_CANT_CURSE", g.Touch(g.Waiting, gh, hero.Pos, "touch", hero.Id, hero: true));
        Assert.Equal(GhostRules.Revive(g.G.Data, 0) - g.G.Data.TouchObjectCost, gh.Available);
        g.EndTurn();
        int pen = GhostRules.CursePenalty(gh.Level(GhostSkills.Curse));
        Assert.Equal(atk - pen, hero.Attack);
        // The curse stays over the turns until the hero's owner dispels it.
        g.EndTurn();
        g.EndTurn();
        Assert.Equal(atk - pen, hero.Attack);
        // The cursing player moves: the hero's owner waits and dispels with its ghost.
        Assert.Equal(me, g.Active.MyPlayer);
        var mine = g.GhostOf(enemy);
        Assert.Null(g.Touch(g.Waiting, mine, hero.Pos, "dispel", hero.Id, hero: true));
        Assert.Equal("GHOST_DISPELED", g.LastSign(enemy));
        Assert.Equal("side " + g.Waiting.MySide + ": GHOST_CANT_DISPEL", g.Touch(g.Waiting, mine, hero.Pos, "dispel", hero.Id, hero: true));
        g.EndTurn();
        Assert.Equal(atk, hero.Attack);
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
    public void UnspentEnergyIsLostAtTheNextTurn() // 00ca1790 sets energy and the bar maximum to the revive amount
    {
        var g = new Game();
        int me = g.Waiting.MyPlayer;
        g.EndTurn();
        g.EndTurn();
        Assert.Equal(GhostRules.Revive(g.G.Data, 0), g.GhostOf(me).Available);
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
        }
        Assert.False(g.Engine.SoulstoneHook!(me, at));
        Assert.Equal("GHOST_CANT_TAKE_TOO_MANY", g.LastSign(me));
    }
}
