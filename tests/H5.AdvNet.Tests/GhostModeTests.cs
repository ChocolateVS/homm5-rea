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
            // 00ca1c90: the last class of the table the player does not own yet, at the soulstone's tile.
            var owned = mine.Take(n - 1).Select(x => x.Class).ToHashSet();
            Assert.Equal(g.G.Data.Classes.Last(c => !owned.Contains(c.Id)).Id, mine[^1].Class);
            Assert.Equal(at, mine[^1].Pos);
        }
        Assert.False(g.Engine.SoulstoneHook!(me, at));
        Assert.Equal("GHOST_CANT_TAKE_TOO_MANY", g.LastSign(me));
    }
}
