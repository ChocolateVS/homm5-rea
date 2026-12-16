using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The objectives system (Adventure.Objectives, NWorld::CObjectivesSystem): the map's objectives and the defaults per
/// player, each kind's condition as the exe checks it on its events, the wrappers (timeout, holdout, check delay),
/// dependencies, and the game's end by objectives (00aff1b0).
/// </summary>
[Collection("adv")]
public class ObjectivesTests(Fixture f)
{
    static void NextDay(Engine.Adventure g)
    {
        int d = g.S.Day;
        for (int guard = 0; guard < 64 && g.S.Day == d && !g.S.Finished; guard++)
        {
            foreach (var h in g.S.Heroes.Where(h => h.Owner == g.Current.Index)) h.PendingLevelUps.Clear();
            Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        }
    }

    /// <summary>A command that changes nothing: the hero events of the changes made since the last command run first.</summary>
    static void Poke(Engine.Adventure g) => g.Apply(new DigCmd(-1) { Player = g.Current.Index });

    static ObjectiveRt Custom(int player, int kind, params string[] prm) => new()
    {
        Name = "test" + kind, Player = player, Kind = kind, State = Engine.Adventure.ObjActive, Visible = true, Data = 0,
        NeedComplete = true, ShowCompleted = true, Params = prm.ToList(),
        CanUncomplete = kind is Engine.Adventure.KindStayUndefeated or Engine.Adventure.KindHeroMustSurvive or Engine.Adventure.KindDefendObject,
    };

    /// <summary>A two-player game whose objectives are only <paramref name="mine"/> for player 0 (and STAY_UNDEFEATED for both).</summary>
    (Engine.Adventure G, PlayerState Me, PlayerState Other) Bare(params ObjectiveRt[] mine) => BareOn("A2M13", mine);

    (Engine.Adventure G, PlayerState Me, PlayerState Other) BareOn(string mapId, params ObjectiveRt[] mine) => BareGame(f.NewGame(mapId), mine);

    /// <summary>A game on a private copy of the map (free to edit), set up as <see cref="Bare"/>.</summary>
    (Engine.Adventure G, PlayerState Me, PlayerState Other) BareFresh(string mapId, Action<AdvMap> edit, params ObjectiveRt[] mine)
    {
        var map = f.Loader.Load(MapCatalog.Find(f.Fs, f.Install, mapId)!);
        edit(map);
        return BareGame(Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 0, 7)).Game, mine);
    }

    static (Engine.Adventure G, PlayerState Me, PlayerState Other) BareGame(Engine.Adventure g, params ObjectiveRt[] mine)
    {
        var me = g.S.Players[0];
        var other = g.S.Players.First(p => p.Team != me.Team);
        g.S.Objectives = mine.ToList();
        // 00afe310: a player with no unfinished needed primary wins at its first objective change; the maps always give
        // one (DEFEAT_ALL by default), so keep one here that only a script decides.
        if (!mine.Any(o => o.Player == 0 && !o.Secondary && !o.Ignore && o.NeedComplete && o.Kind is not (Engine.Adventure.KindStayUndefeated or Engine.Adventure.KindHeroMustSurvive or Engine.Adventure.KindStayWithHeroes)))
        {
            var keep = Custom(0, Engine.Adventure.KindManual);
            keep.Name = "keep";
            g.S.Objectives.Add(keep);
        }
        foreach (var p in g.S.Players)
        {
            var o = Custom(p.Index, Engine.Adventure.KindStayUndefeated);
            o.Name = "";
            o.Hidden = true;
            o.Visible = false;
            g.S.Objectives.Add(o);
        }
        return (g, me, other);
    }

    static void StripPlayer(Engine.Adventure g, int player, int to = -1)
    {
        foreach (var t in g.S.Towns.Where(t => t.Owner == player).ToList()) g.ScriptCaptureTown(null, t, to);
        foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Owner == player).ToList()) g.ScriptRemoveHero(h, "test");
    }

    [Fact]
    public void EachPlayerGetsTheMapsObjectivesAndTheDefaults()
    {
        // A2M13: one common primary DEFEAT_ALL.
        var g = f.NewGame("A2M13");
        foreach (var p in g.S.Players)
        {
            var mine = g.Objectives.Where(o => o.Player == p.Index).ToList();
            Assert.Contains(mine, o => o.Def >= 0 && o.Kind == Engine.Adventure.KindDefeatAll && o.State == Engine.Adventure.ObjActive);
            // 00afebd0: a team with a primary objective of its own gets no default DEFEAT_ALL.
            Assert.DoesNotContain(mine, o => o.Def < 0 && o.Kind == Engine.Adventure.KindDefeatAll);
            Assert.Contains(mine, o => o.Def < 0 && o.Kind == Engine.Adventure.KindStayUndefeated && o.Hidden && !o.Visible);
            Assert.Contains(mine, o => o.Def < 0 && o.Kind == Engine.Adventure.KindCapture9Towns && o.Hidden && o.Instant && !o.NeedComplete);
        }
        // A1M7 sets DieInWeekWithoutTowns: the implicit objective, not needed for victory. The map start's check of
        // every objective (0041af70 → afe7f0, flags 3) completes it at once for a player who has a town — without
        // showing it (ShowCompleted 0); a player without one keeps it active and shown.
        var g7 = f.NewGame("A1M7");
        Assert.True(g7.Map.DieInWeekWithoutTowns || g7.Map.DieInWeekWithoutTownsPlayers.Any(x => x));
        foreach (var p in g7.S.Players)
        {
            var o = g7.Objectives.Single(o => o.Player == p.Index && o.Name == Engine.Adventure.CaptureTownInWeekName);
            Assert.True(o.CanUncomplete && !o.NeedComplete);
            bool town = g7.S.Towns.Any(t => t.Owner == p.Index);
            Assert.Equal(town ? Engine.Adventure.ObjCompleted : Engine.Adventure.ObjActive, o.State);
            Assert.Equal(!town, o.Visible);
        }
    }

    [Fact]
    public void ObjectsWrittenInlineInAnEarlierReferenceAreLoadedAtTheirListPosition()
    {
        // Stock Multiplayer/A2M5: each town's record sits inline in a dwelling's <LinkToTown> and the object list only
        // points at it. The towns were dropped, every player started with nothing and the game was won on day 1.
        var g = f.NewGame("A2M5");
        var towns = g.Map.Objects.Where(o => o.Kind == ObjectKind.Town).ToList();
        Assert.Equal(4, towns.Count);
        Assert.All(towns, t => Assert.StartsWith("item_", t.Uid));
        Assert.Equal(towns.Count, towns.Select(t => t.Uid).Distinct().Count());
        Assert.All(g.Map.Players.Where(p => p.Active), p => Assert.Contains(towns, t => t.Uid == p.MainTownUid));
        // The dwellings that hold the records name them (LinkToTown).
        Assert.All(towns, t => Assert.Contains(g.Map.Objects, o => o.Kind != ObjectKind.Town && o.LinkToTownUid == t.Uid));
        Assert.Equal(new[] { 0, 1, 2, 3 }, g.S.Towns.Select(t => t.Owner).OrderBy(x => x).ToArray());
        Assert.All(g.S.Players, p => Assert.True(p.Alive));
        Assert.Null(g.S.WinnerTeam);
        Assert.All(g.Objectives.Where(o => o.Kind == Engine.Adventure.KindDefeatAll), o => Assert.Equal(Engine.Adventure.ObjActive, o.State));
    }

    [Fact]
    public void DefeatAllWinsWhenEveryEnemyHasNoTownAndNoHero()
    {
        var g = f.NewGame("A2M13");
        var me = g.S.Players[0];
        foreach (var p in g.S.Players.Where(p => p.Team != me.Team).ToList()) StripPlayer(g, p.Index, me.Index);
        Assert.True(g.S.Finished);
        Assert.Equal(me.Team, g.S.WinnerTeam);
    }

    [Fact]
    public void StayUndefeatedLosesThePlayerWithoutTownAndHero()
    {
        var g = f.NewGame("A2M13");
        var loser = g.S.Players[1];
        // The hero event checks every DEFEAT_ALL first, which would win the game for the other player: make the other
        // player's goal one that only a script decides.
        foreach (var o in g.Objectives.Where(o => o.Player != loser.Index && o.Kind == Engine.Adventure.KindDefeatAll)) o.Kind = Engine.Adventure.KindManual;
        foreach (var t in g.S.Towns.Where(t => t.Owner == loser.Index).ToList()) g.ScriptCaptureTown(null, t, -1);
        Assert.True(loser.Alive);   // heroes left
        foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Owner == loser.Index).ToList()) g.ScriptRemoveHero(h, "test");
        Assert.False(loser.Alive);
        Assert.Contains(g.Objectives, o => o.Player == loser.Index && o.Kind == Engine.Adventure.KindStayUndefeated && o.State == Engine.Adventure.ObjFailed);
    }

    [Fact]
    public void CaptureAnyTownInWeekLosesSevenDaysAfterTheLastTown()
    {
        var g = f.NewGame("A1M7");
        var me = g.S.Players[0];
        NextDay(g);   // day 2: the day check completes the objective of a player who has a town
        var week = g.Objectives.First(o => o.Player == me.Index && o.Name == Engine.Adventure.CaptureTownInWeekName);
        Assert.Equal(Engine.Adventure.ObjCompleted, week.State);
        Assert.False(week.Visible);   // not ShowCompleted
        NextDay(g);
        int lost = g.S.Day;
        foreach (var t in g.S.Towns.Where(t => t.Owner == me.Index).ToList()) g.ScriptCaptureTown(null, t, -1);
        // The town event re-checks the completed, CanUncomplete objective: active again, shown, its 7 days start.
        Assert.Equal(Engine.Adventure.ObjActive, week.State);
        Assert.True(week.Visible);
        while (g.S.Day < lost + 6) { NextDay(g); Assert.True(me.Alive); }
        NextDay(g);
        Assert.Equal(lost + 7, g.S.Day);
        Assert.Equal(Engine.Adventure.ObjFailed, week.State);
        Assert.False(me.Alive);
    }

    [Fact]
    public void CaptureObjectWithHoldoutWinsAfterHoldingIt()
    {
        // A1M7 prim1: CAPTURE_OBJECT "town", holdout 7, InstantVictory.
        var g = f.NewGame("A1M7");
        var me = g.S.Players[0];
        var prim = g.Objectives.First(o => o.Player == me.Index && o.Kind == Engine.Adventure.KindCaptureObject);
        Assert.Equal(7, prim.Holdout);
        var town = g.S.Town(g.ObjectByName(prim.Params[0])!.Index)!;
        g.ScriptCaptureTown(null, town, me.Index);
        Assert.Equal(Engine.Adventure.ObjActive, prim.State);
        int start = g.S.Day;
        // CHoldout: met only once more than Holdout days have passed; the day check (kind 9 takes wrapped objectives) sees it.
        while (g.S.Day <= start + 7) { Assert.False(g.S.Finished); NextDay(g); }
        Assert.Equal(start + 8, g.S.Day);
        Assert.Equal(Engine.Adventure.ObjCompleted, prim.State);
        Assert.True(g.S.Finished);
        Assert.Equal(me.Team, g.S.WinnerTeam);
    }

    [Fact]
    public void CaptureObjectWithTimeoutFailsAndLoses()
    {
        // A1S1: CAPTURE_OBJECT "Town", timeout 14, holdout 2, InstantVictory.
        var g = f.NewGame("A1S1");
        var me = g.S.Players[0];
        var prim = g.Objectives.First(o => o.Player == me.Index && o.Kind == Engine.Adventure.KindCaptureObject && !o.Secondary);
        Assert.Equal(14, prim.Timeout);
        // The map's 7-day rule would end a player without a town first; set it aside.
        foreach (var o in g.S.Objectives!.Where(o => o.Kind == Engine.Adventure.KindCaptureAnyTownInWeek)) o.Ignore = true;
        int start = g.S.Day;
        while (g.S.Day < start + 13) { NextDay(g); Assert.True(me.Alive); }
        NextDay(g);
        Assert.Equal(Engine.Adventure.ObjFailed, prim.State);
        Assert.False(me.Alive);
    }

    [Fact]
    public void BuildGraalWinsWhenTheGrailIsBuilt()
    {
        // A1M4: common BUILD_GRAAL, InstantVictory.
        var g = f.NewGame("A1M4");
        var me = g.S.Players[0];
        var prim = g.Objectives.First(o => o.Player == me.Index && o.Kind == Engine.Adventure.KindBuildGraal);
        var town = g.S.Towns.First(t => t.Owner == me.Index);
        g.ScriptUpgradeBuilding(town, "TB_GRAIL");
        Assert.Equal(Engine.Adventure.ObjCompleted, prim.State);
        Assert.True(g.S.Finished);
        Assert.Equal(me.Team, g.S.WinnerTeam);
    }

    [Fact]
    public void ObtainArtifactInItsRegionWins()
    {
        // A2M4: player 1's OBTAIN_ARTIFACT [36, "haven"], InstantVictory.
        var g = f.NewGame("A2M4");
        var prim = g.Objectives.First(o => o.Kind == Engine.Adventure.KindObtainArtifact && o.Params.Count > 1 && o.Params[1].Length > 0);
        var me = g.S.Players.First(p => p.Index == prim.Player);
        var region = g.Map.Regions[prim.Params[1]];
        var art = f.Db.EnumName("ArtifactEffect", int.Parse(prim.Params[0]))!;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me.Index);
        // The region is the strip at the player's own town's entrance: a hero visiting the town stands on its tile there
        // (00b422c0 takes the hero's map object's position). A script's change is checked at the end of its action
        // (the artifact event: slot 7, kind 14, flags 1), before any command.
        var events = g.RunScriptAction(() =>
        {
            g.ScriptTeleportHero(h, new Tile(region.X1 + (region.X2 - region.X1) / 2, region.Y1 + (region.Y2 - region.Y1) / 2, region.Floor));
            g.ScriptGiveArtifact(h, art);
        });
        Assert.Contains(events, e => e is ObjectiveChanged { Kind: Engine.Adventure.KindObtainArtifact, State: Engine.Adventure.ObjCompleted });
        Assert.Contains(events, e => e is GameEnded);
        Assert.Equal(Engine.Adventure.ObjCompleted, prim.State);
        Assert.True(g.S.Finished);
        Assert.Equal(me.Team, g.S.WinnerTeam);
    }

    static void NextDayTurn(Engine.Adventure g)
    {
        foreach (var h in g.S.Heroes.Where(h => h.Owner == g.Current.Index)) h.PendingLevelUps.Clear();
        Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
    }

    [Fact]
    public void ObtainArtifactOutsideTheRegionIsNotMet()
    {
        var g = f.NewGame("A2M4");
        var prim = g.Objectives.First(o => o.Kind == Engine.Adventure.KindObtainArtifact && o.Params.Count > 1 && o.Params[1].Length > 0);
        var region = g.Map.Regions[prim.Params[1]];
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == prim.Player);
        while (g.Current.Index != prim.Player) NextDayTurn(g);
        Poke(g);
        if (region.Contains(h.Pos)) h.Pos = new Tile(region.X2 + 2, region.Y2 + 2, region.Floor);
        h.InTown = -1;
        g.ScriptGiveArtifact(h, f.Db.EnumName("ArtifactEffect", int.Parse(prim.Params[0]))!);
        Poke(g);
        Assert.Equal(Engine.Adventure.ObjActive, prim.State);
        Assert.False(g.S.Finished);
    }

    [Fact]
    public void HeroMustSurviveFailsWhenTheHeroIsLost()
    {
        var g0 = f.NewGame("A2M13");
        var hero = g0.S.Heroes.First(h => h.Alive && h.Owner == g0.S.Players[0].Index);
        var (g, me, _) = Bare(Custom(0, Engine.Adventure.KindHeroMustSurvive, hero.DefId));
        var h = g.S.Heroes.First(x => x.DefId == hero.DefId);
        g.ScriptRemoveHero(h, "test");
        Assert.Equal(Engine.Adventure.ObjFailed, g.S.Objectives![0].State);
        Assert.False(me.Alive);
    }

    [Fact]
    public void CollectResourcesCompletesOnTheResourcesEvent()
    {
        // COLLECT_RESOURCES [resource, amount] (00b41850), checked when the player's resources change (slot 1). A
        // secondary objective: completing it wins nothing.
        var o = Custom(0, Engine.Adventure.KindCollectResources, "6", "1000000");
        o.Secondary = true;
        var (g, me, _) = Bare(o);
        g.ScriptGive(me.Index, 6, 10);
        Assert.Equal(Engine.Adventure.ObjActive, o.State);
        g.ScriptGive(me.Index, 6, 1000000);
        Assert.Equal(Engine.Adventure.ObjCompleted, o.State);
        Assert.False(g.S.Finished);
    }

    [Fact]
    public void DefendObjectFailsWhenTheObjectIsTaken()
    {
        // A1M7's town is named "town".
        var o = Custom(0, Engine.Adventure.KindDefendObject, "town");
        o.Secondary = true;
        var (g, me, other) = BareOn("A1M7", o);
        var town = g.S.Town(g.ObjectByName("town")!.Index)!;
        // b41df0 always decides: held → completed; DEFEND_OBJECT can uncomplete (00c60eb0), so the owner-changed check
        // (flags 2) fails it once the object is lost.
        g.ScriptCaptureTown(null, town, me.Index);
        Assert.Equal(Engine.Adventure.ObjCompleted, o.State);
        g.ScriptCaptureTown(null, town, other.Index);
        Assert.Equal(Engine.Adventure.ObjFailed, o.State);
        Assert.True(me.Alive);   // a secondary objective
    }

    [Fact]
    public void DefeatHeroCompletesWhenTheHeroIsGone()
    {
        var g0 = f.NewGame("A2M13");
        var enemy = g0.S.Heroes.First(h => h.Alive && h.Owner == g0.S.Players.First(p => p.Team != g0.S.Players[0].Team).Index);
        var o = Custom(0, Engine.Adventure.KindDefeatHero, enemy.DefId);
        var (g, me, _) = Bare(o);
        // HeroByName matches a display name too: another hero may carry the enemy's script name as its name (A2M13 seed 7:
        // Isher is called "Razzak"); keep the test about the named hero.
        foreach (var other in g.S.Heroes.Where(x => x.DefId != enemy.DefId && x.Name == enemy.DefId)) other.Name = other.DefId;
        g.ScriptRemoveHero(g.S.Heroes.First(x => x.DefId == enemy.DefId), "test");
        Assert.Equal(Engine.Adventure.ObjCompleted, o.State);
        // The only needed primary is done: the player's team wins (00afe310).
        Assert.True(g.S.Finished);
        Assert.Equal(me.Team, g.S.WinnerTeam);
    }

    [Fact]
    public void CaptureAllTownsCompletesWhenTheTeamOwnsEveryTown()
    {
        var all = Custom(0, Engine.Adventure.KindCaptureAllTowns);
        all.Secondary = true;
        var (g, me, _) = Bare(all);
        foreach (var t in g.S.Towns.Where(t => t.Owner != me.Index).ToList()) g.ScriptCaptureTown(null, t, me.Index);
        Assert.Equal(Engine.Adventure.ObjCompleted, all.State);
    }

    [Fact]
    public void ACompletedMapObjectiveGivesItsAwardOnce()
    {
        // SObjective's Award (00adae90) becomes the objective's award object (+0xa8, 00a7e910 in the ctor 00c60eb0);
        // 00c5fc90 applies it (00a7e2c0) when the state reaches 3 and drops it. No shipped map objective carries one,
        // so the map's records are crafted here. A script's SetObjectiveState (00427b20 → vf 0x58 = 00c60350) passes no
        // hero: a resource award reaches the player, a hero award gives nothing. A check completes with its hero
        // (00c603f0): an OBTAIN_ARTIFACT objective completed by a hero's new artifact gives that hero the experience.
        var (g, me, _) = BareFresh("A2M13", m =>
        {
            m.Objectives.Add(new MapObjective { Name = "gold", Kind = "OBJECTIVE_KIND_MANUAL", Award = new ObjectiveAward { AwardType = "AWARD_RESOURCE", Resources = new[] { 0, 0, 0, 0, 0, 0, 777 } } });
            m.Objectives.Add(new MapObjective { Name = "xp", Kind = "OBJECTIVE_KIND_MANUAL", Award = new ObjectiveAward { AwardType = "AWARD_EXPERIENCE", Experience = 500 } });
            m.Objectives.Add(new MapObjective { Name = "art", Kind = "OBJECTIVE_KIND_OBTAIN_ARTIFACT", Award = new ObjectiveAward { AwardType = "AWARD_EXPERIENCE", Experience = 1234 } });
        });
        ObjectiveRt FromDef(string name, int kind, params string[] prm)
        {
            var o = Custom(me.Index, kind, prm);
            o.Name = name; o.Secondary = true; o.Def = g.Map.Objectives.FindIndex(d => d.Name == name);
            g.S.Objectives!.Add(o);
            return o;
        }
        var gold = FromDef("gold", Engine.Adventure.KindManual);
        var xp = FromDef("xp", Engine.Adventure.KindManual);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me.Index);
        int artId = Enumerable.Range(1, 200).First(i => f.Db.EnumName("ArtifactEffect", i) is { } a && f.Db.ArtifactClass.ContainsKey(a) && !h.HasArtifact(a));
        var art = f.Db.EnumName("ArtifactEffect", artId)!;
        var obtain = FromDef("art", Engine.Adventure.KindObtainArtifact, artId.ToString());

        int gold0 = me.Purse.R[6];
        g.ScriptSetObjectiveState("gold", me.Index, Engine.Adventure.ObjCompleted);
        Assert.Equal(gold0 + 777, me.Purse.R[6]);
        Assert.True(gold.AwardGiven);
        g.ScriptSetObjectiveState("gold", me.Index, Engine.Adventure.ObjActive);
        g.ScriptSetObjectiveState("gold", me.Index, Engine.Adventure.ObjCompleted);
        Assert.Equal(gold0 + 777, me.Purse.R[6]);   // once

        long exp0 = h.Experience;
        g.ScriptSetObjectiveState("xp", me.Index, Engine.Adventure.ObjCompleted);
        Assert.Equal(Engine.Adventure.ObjCompleted, xp.State);
        Assert.Equal(exp0, h.Experience);   // no hero from a script

        g.RunScriptAction(() => g.ScriptGiveArtifact(h, art));
        Assert.Equal(Engine.Adventure.ObjCompleted, obtain.State);
        Assert.True(h.Experience > exp0);
    }

    [Fact]
    public void ManualObjectivesDecideTheGame()
    {
        // MANUAL objectives change only by script (SetObjectiveState → 00c60350): a failed primary loses, all needed
        // primaries completed win.
        var a = Custom(0, Engine.Adventure.KindManual);
        a.Name = "prim1";
        var b = Custom(0, Engine.Adventure.KindManual);
        b.Name = "prim2";
        var (g, me, _) = Bare(a, b);
        g.ScriptSetObjectiveState("prim1", me.Index, Engine.Adventure.ObjCompleted);
        Assert.False(g.S.Finished);
        g.ScriptSetObjectiveState("prim2", me.Index, Engine.Adventure.ObjCompleted);
        Assert.True(g.S.Finished);
        Assert.Equal(me.Team, g.S.WinnerTeam);

        var c = Custom(0, Engine.Adventure.KindManual);
        c.Name = "prim1";
        var (g2, me2, _) = Bare(c);
        g2.ScriptSetObjectiveState("prim1", me2.Index, Engine.Adventure.ObjFailed);
        Assert.False(me2.Alive);
        Assert.False(g2.S.Finished);
    }

    [Fact]
    public void AnIgnoredOrSecondaryFailureDoesNotLose()
    {
        var a = Custom(0, Engine.Adventure.KindManual);
        a.Name = "side";
        a.Secondary = true;
        var b = Custom(0, Engine.Adventure.KindManual);
        b.Name = "ignored";
        b.Ignore = true;
        var m = Custom(0, Engine.Adventure.KindManual);
        m.Name = "main";
        var (g, me, _) = Bare(a, b, m);
        g.ScriptSetObjectiveState("side", me.Index, Engine.Adventure.ObjFailed);
        g.ScriptSetObjectiveState("ignored", me.Index, Engine.Adventure.ObjFailed);
        Assert.True(me.Alive);
        g.ScriptSetObjectiveState("main", me.Index, Engine.Adventure.ObjCompleted);
        Assert.True(g.S.Finished);
    }

    [Fact]
    public void DependentObjectiveActivatesWhenItsDependenciesComplete()
    {
        var a = Custom(0, Engine.Adventure.KindManual);
        a.Name = "first";
        a.Secondary = true;
        var b = Custom(0, Engine.Adventure.KindManual);
        b.Name = "second";
        b.Secondary = true;
        b.State = Engine.Adventure.ObjUnknown;
        b.Visible = false;
        b.Deps = new() { "first" };
        var (g, me, _) = Bare(a, b);
        g.ScriptSetObjectiveState("first", me.Index, Engine.Adventure.ObjCompleted);
        Assert.Equal(Engine.Adventure.ObjActive, b.State);
        Assert.True(b.Visible);
        Assert.Contains(g.Objectives, o => o == b);
    }

    [Fact]
    public void CheckDelayHoldsTheCheckBack()
    {
        // CCheckDelay: the first check fixes the start; the condition is looked at from start + delay on.
        var o = Custom(0, Engine.Adventure.KindCollectResources, "6", "1");
        o.Secondary = true;
        o.CheckDelay = 3;
        var (g, me, _) = Bare(o);
        NextDay(g);
        int start = g.S.Day;
        Assert.Equal(start, o.DelayStart);
        Assert.Equal(Engine.Adventure.ObjActive, o.State);
        NextDay(g);
        NextDay(g);
        Assert.Equal(Engine.Adventure.ObjActive, o.State);
        NextDay(g);
        Assert.Equal(Engine.Adventure.ObjCompleted, o.State);
    }

    [Fact]
    public void ObjectiveChangesAreEventsWithTheShownFlag()
    {
        var a = Custom(0, Engine.Adventure.KindManual);
        a.Name = "prim1";
        a.Secondary = true;
        var hidden = Custom(0, Engine.Adventure.KindManual);
        hidden.Name = "hidden";
        hidden.Secondary = true;
        hidden.Hidden = true;
        hidden.Visible = false;
        var (g, me, _) = Bare(a, hidden);
        var events = g.RunScriptAction(() =>
        {
            g.ScriptSetObjectiveState("prim1", me.Index, Engine.Adventure.ObjCompleted);
            g.ScriptSetObjectiveState("hidden", me.Index, Engine.Adventure.ObjCompleted);
        });
        Assert.Contains(events, e => e is ObjectiveChanged { Name: "prim1", State: 3, Shown: true });
        Assert.Contains(events, e => e is ObjectiveChanged { Name: "hidden", State: 3, Shown: false });
    }

    [Fact]
    public void SaveAndLoadKeepAHoldoutRunning()
    {
        var g = f.NewGame("A1M7");
        var me = g.S.Players[0];
        var prim = g.Objectives.First(o => o.Player == me.Index && o.Kind == Engine.Adventure.KindCaptureObject);
        g.ScriptCaptureTown(null, g.S.Town(g.ObjectByName(prim.Params[0])!.Index)!, me.Index);
        int start = g.S.Day;
        NextDay(g);
        NextDay(g);
        var json = g.S.Serialize();
        var loaded = new Engine.Adventure(f.Db, g.Map, AdvState.Deserialize(json));
        Assert.False(loaded.ObjectivesMigrated);
        var lp = loaded.Objectives.First(o => o.Player == me.Index && o.Kind == Engine.Adventure.KindCaptureObject);
        Assert.True(lp.Holding);
        Assert.Equal(start, lp.HoldStart);
        while (loaded.S.Day <= start + 7) { Assert.False(loaded.S.Finished); NextDay(loaded); }
        Assert.True(loaded.S.Finished);
        Assert.Equal(me.Team, loaded.S.WinnerTeam);
    }

    [Fact]
    public void ASaveWithoutObjectivesGetsTheMapsOnLoad()
    {
        var g = f.NewGame("A1M7");
        g.S.Objectives = null;
        var loaded = new Engine.Adventure(f.Db, g.Map, AdvState.Deserialize(g.S.Serialize()));
        Assert.True(loaded.ObjectivesMigrated);
        Assert.Contains(loaded.Objectives, o => o.Kind == Engine.Adventure.KindCaptureObject);
        Assert.Contains(loaded.Objectives, o => o.Name == Engine.Adventure.CaptureTownInWeekName);
    }
    [Fact]
    public void StayUndefeatedKeepsAPlayerWithReserveHeroes()
    {
        // b41510: the third term is the player's reserve (player vf 0x164 = +0x4c, read by DeployReserveHero).
        var (g, me, other) = BareFresh("A2M13", m => m.Players[1].ReserveHeroes.Add("Isabel"));
        var loser = g.S.Players[1];
        foreach (var t in g.S.Towns.Where(t => t.Owner == loser.Index).ToList()) g.ScriptCaptureTown(null, t, -1);
        foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Owner == loser.Index).ToList()) g.ScriptRemoveHero(h, "test");
        Assert.True(loser.Alive);
        Assert.Contains(g.Objectives, o => o.Player == loser.Index && o.Kind == Engine.Adventure.KindStayUndefeated && o.State == Engine.Adventure.ObjActive);
    }

    [Theory]
    [InlineData(1, Engine.Adventure.ObjActive)]
    [InlineData(0, Engine.Adventure.ObjFailed)]
    public void StayWithHeroesHoldsWhileATownMayHaveATavern(int tavernLimit, int expected)
    {
        // b43220: no hero left → still undecided while a town of the player has a TB_TAVERN build record whose map
        // limit (+0x28) is above 0; else failed.
        var o = Custom(0, Engine.Adventure.KindStayWithHeroes);
        var (g, me, _) = Bare(o);
        foreach (var t in g.S.Towns.Where(t => t.Owner == me.Index)) t.MaxLevel["TB_TAVERN"] = tavernLimit;
        Assert.Contains(g.S.Towns, t => t.Owner == me.Index);
        foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Owner == me.Index).ToList()) g.ScriptRemoveHero(h, "test");
        Assert.Equal(expected, o.State);
    }

    [Fact]
    public void BuildBuildingInTownCompletesWhenTheBuildingReachesTheLevel()
    {
        // b42110 (ctor b44fb0): town name, building (TownBuildingType 4 = TB_TAVERN), level; checked by the build event (slot 13).
        var o = Custom(0, Engine.Adventure.KindBuildBuilding, "objtown", "4", "2");
        TownState? town = null;
        var (g, me, _) = BareFresh("A2M13", m => { }, o);
        town = g.S.Towns.First(t => t.Owner == me.Index);
        g.Map.Objects[town.Object].Name = "objtown";
        town.Built["TB_TAVERN"] = 0;
        g.ScriptUpgradeBuilding(town, "TB_TAVERN");
        Assert.Equal(Engine.Adventure.ObjActive, o.State);
        g.ScriptUpgradeBuilding(town, "TB_TAVERN");
        Assert.Equal(Engine.Adventure.ObjCompleted, o.State);
    }

    [Fact]
    public void BuildTownLevelIsCheckedWhenItBecomesActive()
    {
        // b421a0 (ctor b45100: level, optional town): no named town → any town of the player with town vf 0x78 (the sum of
        // its building levels) ≥ the level. The build event (slot 13) does not check it; its activation does (00c60600).
        var first = Custom(0, Engine.Adventure.KindManual);
        first.Name = "first";
        first.Secondary = true;
        ObjectiveRt Dep(string level)
        {
            var d = Custom(0, Engine.Adventure.KindBuildTownLevel, level);
            d.Name = "lvl" + level;
            d.Secondary = true;
            d.State = Engine.Adventure.ObjUnknown;
            d.Deps = new() { "first" };
            return d;
        }
        var low = Dep("1");
        var high = Dep("999");
        var (g, me, _) = Bare(first, low, high);
        g.ScriptSetObjectiveState("first", me.Index, Engine.Adventure.ObjCompleted);
        Assert.Equal(Engine.Adventure.ObjCompleted, low.State);
        Assert.Equal(Engine.Adventure.ObjActive, high.State);
        var town = g.S.Towns.First(t => t.Owner == me.Index);
        g.ScriptUpgradeBuilding(town, "TB_TAVERN");
        Assert.Equal(Engine.Adventure.ObjActive, high.State);
    }

    [Fact]
    public void AHeroDyingWithTheGrailFailsBuildGraal()
    {
        // 004fe5b0: the Grail is taken off a dying hero and checker slot 18 checks BUILD_GRAAL (00b439c0: no town has it,
        // it is no longer buried and nobody carries it → failed). A1M4's BUILD_GRAAL is the primary: the player loses.
        var g = f.NewGame("A1M4");
        var me = g.S.Players[0];
        var prim = g.Objectives.First(o => o.Player == me.Index && o.Kind == Engine.Adventure.KindBuildGraal);
        var hero = g.S.Heroes.First(h => h.Alive && h.Owner == me.Index);
        g.S.GrailFound = true;
        Engine.Adventure.BagAdd(hero, Engine.Adventure.GrailArtifact);
        g.ScriptRemoveHero(hero, "defeated");
        Assert.DoesNotContain(Engine.Adventure.GrailArtifact, hero.Backpack);
        Assert.Equal(Engine.Adventure.ObjFailed, prim.State);
        Assert.False(me.Alive);
    }

    [Fact]
    public void AHeroLeavingOtherwiseKeepsTheGrailAndChecksNothing()
    {
        var g = f.NewGame("A1M4");
        var me = g.S.Players[0];
        var prim = g.Objectives.First(o => o.Player == me.Index && o.Kind == Engine.Adventure.KindBuildGraal);
        var hero = g.S.Heroes.First(h => h.Alive && h.Owner == me.Index);
        g.S.GrailFound = true;
        Engine.Adventure.BagAdd(hero, Engine.Adventure.GrailArtifact);
        g.ScriptRemoveHero(hero, "dismissed");
        Assert.Contains(Engine.Adventure.GrailArtifact, hero.Backpack);
        Assert.Equal(Engine.Adventure.ObjActive, prim.State);
    }

    /// <summary>A private A2M1 with its first monster named, hostile, never fleeing or joining (or always joining).</summary>
    (Engine.Adventure G, PlayerState Me, PlayerState Other, MapObject M, ObjectiveRt Mine, ObjectiveRt Theirs) Neutrals(bool join)
    {
        string name = "testNeutrals";
        // Secondary: a completed primary would end the game before the other player's check.
        var mine = Custom(0, Engine.Adventure.KindDefeatNeutrals, name);
        mine.Secondary = true;
        var (g, me, other) = BareFresh("A2M1", map =>
        {
            var m = map.Objects.First(x => x.Kind == ObjectKind.Monster);
            m.Name = name;
            m.Mood = join ? "MONSTER_MOOD_FRIENDLY" : "MONSTER_MOOD_HOSTILE";
            m.Courage = join ? "MONSTER_COURAGE_ALWAYS_JOIN" : "MONSTER_COURAGE_ALWAYS_FIGHT";
        }, mine);
        var theirs = Custom(other.Index, Engine.Adventure.KindDefeatNeutrals, name);
        theirs.Secondary = true;
        g.S.Objectives!.Add(theirs);
        var mo = g.Map.Objects.First(x => x.Name == name);
        g.S.Obj(mo.Index).Guards = new List<Stack> { new("CREATURE_PEASANT", join ? 5 : 1) };
        return (g, me, other, mo, mine, theirs);
    }

    static List<AdvEvent> Attack(Engine.Adventure g, HeroState h, MapObject m)
    {
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                if ((dx == 0 && dy == 0) || g.Map.Floor(m.Pos.Floor) is not { } fl || !fl.InBounds(m.Pos.X + dx, m.Pos.Y + dy) || fl.IsBlocked(m.Pos.X + dx, m.Pos.Y + dy)) continue;
                h.Pos = new Tile(m.Pos.X + dx, m.Pos.Y + dy, m.Pos.Floor);
                h.InBoat = false;
                h.MovePoints = h.MaxMovePoints = 5000;
                var r = g.Apply(new MoveHeroCmd(h.Id, m.Pos) { Player = h.Owner });
                if (r.Ok && r.Events.Any(e => e is BattleRequested or ChoiceOffered)) return r.Events.ToList();
            }
        Assert.Fail("no tile to attack the monster from");
        return new();
    }

    [Fact]
    public void BeatingANamedMonsterCompletesEveryPlayersDefeatNeutrals()
    {
        // 00af6680 (00af6bc0): the beaten monster is removed (IAdvMapGuarded vf 0xc), then checker slot 15 (afdea0) checks
        // every player's DEFEAT_NEUTRALS with flags 1 and the winner's hero.
        var (g, me, other, m, mine, theirs) = Neutrals(join: false);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me.Index);
        Assert.Contains(Attack(g, h, m), e => e is BattleRequested);
        Assert.Equal(Engine.Adventure.ObjActive, mine.State);
        var r = g.Apply(new ResolveBattleCmd(0, h.Army.ToSlots(), new List<H5.Core.Data.ArmySlot>()) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.True(g.S.Obj(m.Index).Removed);
        Assert.Equal(Engine.Adventure.ObjCompleted, mine.State);
        Assert.Equal(Engine.Adventure.ObjCompleted, theirs.State);
    }

    [Fact]
    public void AMonsterJoiningCompletesDefeatNeutrals()
    {
        // CRemoveJoinMonsterCmd 0042c0f0: after the monster goes, checker slot 15 with the joining hero.
        var (g, me, _, m, mine, theirs) = Neutrals(join: true);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me.Index);
        Assert.Contains(Attack(g, h, m), e => e is ChoiceOffered { Kind: "join_free" });
        Assert.Equal(Engine.Adventure.ObjActive, mine.State);
        var r = g.Apply(new AnswerChoiceCmd(true, 0) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.True(g.S.Obj(m.Index).Removed);
        Assert.Equal(Engine.Adventure.ObjCompleted, mine.State);
        Assert.Equal(Engine.Adventure.ObjCompleted, theirs.State);
    }

    [Fact]
    public void AHeroJoiningThePlayerChecksAdvanceHeroes()
    {
        // 004fea50 (DeployReserveHero 004fedf0 → it): checker slot 2 (afdb10) checks the player's kinds 6 / 14 / 16 with
        // the hero, flags 1 — here ADVANCE_HEROES asking for one more level-1 hero than the player has.
        var (g0, me0, _) = Bare();
        int have = g0.S.Heroes.Count(x => x.Alive && x.Owner == me0.Index);
        var adv = Custom(0, Engine.Adventure.KindAdvanceHeroes, (have + 1).ToString(), "1");
        var (g, me, _) = Bare(adv);
        Assert.Equal(Engine.Adventure.ObjActive, adv.State);
        var def = g.Core.Heroes.Values.First(d => d.Class.Length > 0 && d.Class != "HERO_CLASS_NONE" && !d.Id.StartsWith("TEST")
                                                   && g.S.Heroes.All(x => x.DefId != d.Id));
        g.ScriptDeployHero(def, me.Index, new Tile(2, 1, 0));
        Assert.Equal(Engine.Adventure.ObjCompleted, adv.State);
    }
}
