using H5.Adventure.Engine;

namespace H5.Adventure.Tests;

/// <summary>
/// Starting a map the way the game's campaign / dev path does (GameSetup.SinglePlayer, AdventureSession.Start).
/// Regressions found by <c>h5tool map-sweep</c>, on both the stock and the MMH55 data.
/// </summary>
[Collection("adv")]
public class MapStartTests(Fixture f)
{
    /// <summary>
    /// Maps/Scenario/A2C3M5 (in the 3.1 and the MMH55 data alike) is a 176x176 placeholder with one neutral town, every
    /// player ActivePlayer=false, no map-tag.xdb and no campaign listing it: the exe never offers it (custom-game list from
    /// map-tag.xdb under Maps/Multiplayer, SingleMissions, RMG: 00705de0 → 00705800 → 007c2ce0). Starting it indexed the
    /// empty active-player list (ArgumentOutOfRangeException); it is now refused as not playable.
    /// </summary>
    [Fact]
    public void MapWithoutActivePlayerIsRefusedNotCrashed()
    {
        var map = f.Map("Maps/Scenario/A2C3M5");
        Assert.DoesNotContain(map.Players, p => p.Active);
        var e = Assert.Throws<MapNotPlayableException>(() => GameSetup.SinglePlayer(map, 1, campaign: true));
        Assert.Equal(map.Id, e.MapId);
    }

    /// <summary>
    /// The exe reaches a mission only through a campaign's MissionTag (a map-tag.xdb → its AdvMapDesc). No campaign of
    /// the data set (Campaigns/CampaignsSets and UserCampaigns) lists A2C3M5 — campaign A2C3 ends at A2C3M4 — and the
    /// folder has no map-tag.xdb a MissionTag could name; MMH 5.5 only names the folder in a script table
    /// (H55-Tables.lua). So the refusal above cuts off no campaign start: every mission a campaign does list has an
    /// active player a human can take, and the campaign set-up (GameSetup.SinglePlayer) seats exactly one human on it.
    /// </summary>
    [Fact]
    public void EveryCampaignMissionHasAPlayerToStartAndNoneIsThePlaceholder()
    {
        var xdb = new H5.Core.Xdb.XdbLoader(f.Fs);
        var campaigns = H5.Assets.Scenes.CampaignLoader.LoadStandardSet(xdb).Concat(H5.Assets.Scenes.CampaignLoader.LoadUserCampaigns(xdb)).ToList();
        Assert.NotEmpty(campaigns);
        Assert.False(f.Fs.Exists("Maps/Scenario/A2C3M5/map-tag.xdb"));
        int started = 0;
        foreach (var c in campaigns)
            foreach (var m in c.Missions)
            {
                Assert.DoesNotContain("A2C3M5", m.MapTag, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("A2C3M5", m.MapPath, StringComparison.OrdinalIgnoreCase);
                if (m.MapPath.Length == 0 || !f.Fs.Exists(m.MapPath)) continue;   // a mission whose map this data set lacks
                var map = f.Loader.Load(Map.MapCatalog.Find(f.Fs, f.Install, m.MapPath)!);   // as the campaign start: the tag's AdvMapDesc
                Assert.True(map.Players.Any(p => p.Active && p.CanBeHuman), $"{c.Path} mission {m.Index} ({m.MapPath}) has no active human-capable player");
                var s = GameSetup.SinglePlayer(map, 1, campaign: true);
                Assert.Single(s.Players, p => p.Human);
                started++;
            }
        Assert.True(started > 0, "no campaign mission map was found");
    }

    /// <summary>
    /// A new game of every map of the catalog (campaign missions, single missions, multiplayer and user maps) with every
    /// active player in (the set-up of most engine tests, <see cref="GameSetup.AllPlayers"/>) starts, and its world-id
    /// replay ran; only a map without an active player is refused, with MapNotPlayableException. A2C3M5 threw an
    /// ArgumentOutOfRangeException here (no player → the first turn indexed the empty player list).
    /// </summary>
    [Fact]
    public void EveryMapStartsANewGameOrIsRefused()
    {
        var maps = H5.Adventure.Map.MapCatalog.All(f.Fs, f.Install);
        Assert.True(maps.Count >= 40, $"only {maps.Count} maps found");
        var bad = new List<string>();
        int started = 0;
        foreach (var r in maps)
        {
            var map = f.Loader.Load(r);
            bool playable = map.Players.Any(p => p.Active);
            try
            {
                var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 1, 7)).Game;
                if (!playable) bad.Add($"{r.Id}: started without an active player");
                else if (g.WorldIdTrace == null) bad.Add($"{r.Id}: no world-id replay");
                else started++;
            }
            catch (MapNotPlayableException) when (!playable) { }
            catch (Exception e) { bad.Add($"{r.Id}: {e.GetType().Name} {e.Message}"); }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
        Assert.True(started >= 40, $"only {started} maps started");
    }

    /// <summary>
    /// A2C3M3 (both data sets) gives PLAYER_2 the reserve hero Bersy, which the map script deploys on day 2, and also lists
    /// her in AvailableHeroes. The hero pool was filled after the reserves without leaving them out, so player 2 hired
    /// Bersy from its tavern on day 1 and the script's DeployReserveHero failed ("Hero \"Bersy\" is already deployed").
    /// </summary>
    [Fact]
    public void ReserveHeroesAreNotInTheHeroPool()
    {
        var map = f.Map("Maps/Scenario/A2C3M3");
        var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.SinglePlayer(map, 1, campaign: true)).Game;
        Assert.Contains(g.S.OffMapHeroes, h => h.DefId == "Bersy");
        Assert.DoesNotContain("Bersy", g.S.HeroPool);
        Assert.DoesNotContain(g.S.Players, p => p.Tavern.Contains("Bersy"));
    }

    /// <summary>
    /// The pool build 00ce8220 skips ScenarioHero heroes (shared +0x1fc) unless the map's AdditionallyRollableHeroes
    /// (+0x2f4) names them: A2C2M3 (both data sets) names the six RedHeavenHero heroes, all flagged ScenarioHero; the ones
    /// in the list the pool is built from (its AvailableHeroes, shared references; HEROES_ANY when empty) enter it.
    /// </summary>
    [Fact]
    public void AdditionallyRollableScenarioHeroesEnterThePool()
    {
        var map = f.Map("Maps/Scenario/A2C2M3");
        Assert.Contains("RedHeavenHero01", map.AdditionallyRollableHeroes);
        var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.SinglePlayer(map, 1, campaign: true)).Game;
        var used = g.S.Heroes.Select(h => h.DefId).Concat(g.S.OffMapHeroes.Select(h => h.DefId)).ToHashSet();
        bool Offered(string id) => g.S.HeroPool.Contains(id) || g.S.Players.Any(p => p.Tavern.Contains(id));
        foreach (var id in map.AdditionallyRollableHeroes.Where(id => !used.Contains(id)))
            Assert.Equal(map.AvailableHeroes.Count > 0 ? map.AvailableHeroes.Contains(id) : f.Db.InHeroesAny(g.Core.Heroes[id]), Offered(id));
        Assert.True(Offered("RedHeavenHero04"));
        Assert.DoesNotContain(g.S.HeroPool.Concat(g.S.Players.SelectMany(p => p.Tavern.OfType<string>())),
            id => !map.AdditionallyRollableHeroes.Contains(id) && f.Db.IsScenarioHero(g.Core.Heroes[id]));
    }

    /// <summary>
    /// MoveHeroRealTime (005cf310) moves a hero of any player, whoever's turn it is. A1C1M1's script walks the computer's
    /// Caldwell_DSU to (74,18) on the human's day 1 and waits for him there before removing him; ours refused the move
    /// ("not your hero"), so he stayed and the wait never ended.
    /// </summary>
    [SkippableFact]
    public void AScriptedRealTimeMoveMovesAHeroOutsideItsOwnersTurn()
    {
        Require.Found(Map.MapCatalog.Find(f.Fs, f.Install, "Maps/Scenario/A1C1M1"), "map A1C1M1 (the original campaigns ship with MMH 5.5 only)");
        var map = f.Map("Maps/Scenario/A1C1M1");
        var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.SinglePlayer(map, 1, campaign: true)).Game;
        var h = g.S.Heroes.Single(x => x.DefId == "Caldwell_DSU");
        Assert.NotEqual(g.Current.Index, h.Owner);
        var to = new Map.Tile(74, 18, 0);
        Assert.Null(g.ScriptMoveHero(h, to, ignoreMovePoints: true));
        Assert.Equal(to, h.Pos);
    }

    [Fact]
    public void SinglePlayerMakesTheFirstHumanCapablePlayerHuman()
    {
        var map = f.Map("A2C3M1");
        var s = GameSetup.SinglePlayer(map, 5, campaign: true);
        Assert.True(s.Campaign);
        Assert.Equal(map.Players.Where(p => p.Active).Select(p => p.Index), s.Players.Select(p => p.MapPlayer));
        Assert.Equal(map.Players.First(p => p.Active && p.CanBeHuman).Index, Assert.Single(s.Players, p => p.Human).MapPlayer);
        Assert.Throws<MapNotPlayableException>(() => GameSetup.SinglePlayer(map, 5, humanMapPlayer: map.Players.First(p => !p.Active).Index));
    }

    /// <summary>
    /// A2C3M1's players are 1, 2, 3 and 8 (Narxes belongs to player 8): the state's player list has four entries, so a
    /// hero owner (a map player number) is not a list position. The original AI's danger flood and strongest-enemy
    /// sum, the quick-combat human sides and the battle purses indexed the list with it (player 2's first AI turn threw
    /// ArgumentOutOfRangeException); they now look the player up by number.
    /// </summary>
    [Fact]
    public void HeroOwnersAreMapPlayerNumbersNotListPositions()
    {
        var map = f.Map("A2C3M1");
        var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.SinglePlayer(map, 2, campaign: true)).Game;
        Assert.Equal(new[] { 0, 1, 2, 7 }, g.S.Players.Select(p => p.Index));
        Assert.Contains(g.S.Heroes, h => h.Alive && h.Owner == 7);
        var st = AI.AdventureAiStats.Load(f.Core);
        var p8 = g.Player(7)!;
        // Player 8 alone is not allied with player 8; the others are its enemies (every player of this map is team 0
        // in the data, the game splits them).
        double strongest = AI.OriginalAdventureAI.StrongestEnemyArmies(g, st, st.Difficulty[1], 7);
        Assert.True(strongest >= 0);
        // A whole day: player 1 by the autoplay bot, the computers (2, 3, 8) by the original AI.
        var bot = new SimpleAdventureBot();
        var ai = new AI.OriginalAdventureAI();
        int turns = 0;
        while (g.S.Day == 1 && turns++ < 8)
        {
            if (g.Current.Human) bot.PlayTurn(g, 2000003UL + (ulong)turns);
            else ai.PlayTurn(g, 2000003UL + (ulong)turns);
        }
        Assert.Equal(2, g.S.Day);
        Assert.Same(p8, g.Player(7));
    }

    /// <summary>
    /// A computer hero given many levels at once (A2C2M4 / A2C3M4: the mission script's experience gift raises Alastor
    /// by more than 16 levels on day 1) has every level-up answered by the original AI; it kept those past a cap of 16,
    /// so its end of turn was refused ("a hero has a pending level-up") and the computer turn never ended.
    /// </summary>
    [Fact]
    public void ComputerAnswersEveryPendingLevelUpAndEndsItsTurn()
    {
        var map = f.Map("A2C2M4");
        var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.SinglePlayer(map, 2, campaign: true)).Game;
        var bot = new SimpleAdventureBot();
        for (int t = 0; t < 8 && g.Current.Human; t++) bot.PlayTurn(g, 77UL + (ulong)t);
        var cpu = g.Current;
        Assert.False(cpu.Human);
        var hero = g.S.Heroes.First(h => h.Alive && h.Owner == cpu.Index);
        int level = hero.Level;
        g.GainExperience(hero, 5_000_000);
        // One level is rolled at a time (00b52b10); each answer (00b575d0) rolls the next.
        Assert.Single(hero.PendingLevelUps);
        new AI.OriginalAdventureAI().PlayTurn(g, 99);
        Assert.Empty(hero.PendingLevelUps);
        Assert.True(hero.Level > level + 16);
        Assert.NotEqual(cpu.Index, g.Current.Index);
    }

    /// <summary>
    /// A scripted move (MoveHeroRealTime) while an encounter is open is refused like a player's: on MMH55 A1C1M2 the
    /// map's FollowHeroRealTime walked the computer ally into the same neutral stack every 5 segments while its
    /// flee/fight choice and then its battle were pending, leaving both pending at once — no command could clear that
    /// and the computer turn never ended.
    /// </summary>
    [Fact]
    public void ScriptedMoveWaitsForAnOpenEncounter()
    {
        var map = f.Map("A2C3M1");
        var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.SinglePlayer(map, 2, campaign: true)).Game;
        var hero = g.S.Heroes.First(h => h.Alive && h.Owner == g.Current.Index);
        var from = hero.Pos;
        var to = g.ReachableCosts(hero, 2000).Where(kv => kv.Key != from && kv.Value > 0).OrderBy(kv => kv.Value).First().Key;
        g.S.Choice = new State.PendingChoice { Kind = "monster_flee", Hero = hero.Id };
        Assert.Equal("a choice must be answered first", g.ScriptMoveHero(hero, to, ignoreMovePoints: true));
        g.S.Choice = null;
        g.S.Battle = new State.PendingBattle { AttackerHero = hero.Id };
        Assert.Equal("a battle must be resolved first", g.ScriptMoveHero(hero, to, ignoreMovePoints: true));
        Assert.Equal(from, hero.Pos);
        g.S.Battle = null;
        Assert.Null(g.ScriptMoveHero(hero, to, ignoreMovePoints: true));
        Assert.NotEqual(from, hero.Pos);
    }
}
