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

    (Engine.Adventure G, PlayerState Me, PlayerState Other) BareOn(string mapId, params ObjectiveRt[] mine)
    {
        var g = f.NewGame(mapId);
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
        // A1M7 sets DieInWeekWithoutTowns: the implicit objective, shown, not needed for victory.
        var g7 = f.NewGame("A1M7");
        Assert.True(g7.Map.DieInWeekWithoutTowns || g7.Map.DieInWeekWithoutTownsPlayers.Any(x => x));
        foreach (var p in g7.S.Players)
            Assert.Contains(g7.Objectives, o => o.Player == p.Index && o.Name == Engine.Adventure.CaptureTownInWeekName && o.Visible && o.CanUncomplete && !o.NeedComplete);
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
}
