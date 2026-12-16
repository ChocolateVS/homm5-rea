using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// The objectives system (NWorld::CObjectivesSystem, created by the world at 009917c0 into world +0xd8) as H5_Game.exe
/// runs it.
/// <list type="bullet">
/// <item>Objectives: aff210 reads the map's primary and secondary groups, common and player-specific (afe090), into
/// one objective per player (ctor 00c60eb0: kind +0x54, shown +0x58 = IsInitialyVisible, state +0x5c = 2 when
/// IsInitialyActive else 1, CanUncomplete +0x78 (forced for kinds 2, 8, 0x12), secondary +0x7c, InstantVictory +0x84,
/// IsHidden +0x94 (not shown), Ignore +0x95, ShowCompleted +0x154, NeedComplete +0x155; kind 0 is state 0 and shown).
/// The condition (factory 00b45b70) is wrapped by CTimeout (Timeout ≥ 0), CHoldout (Holdout ≥ 0) and CCheckDelay
/// (CheckDelay ≥ 0), in that order; a wrapped objective sets +0xac.</item>
/// <item>Defaults (00afebd0): a team none of whose players has a primary objective other than the survival kinds
/// (vf 0x74: 2, 8, 0x15) gets DEFEAT_ALL for each player (active, not shown); every player STAY_UNDEFEATED (active,
/// hidden); a player whose DieInWeekWithoutTowns is set (common or own) CAPTURE_ANY_TOWN_IN_WEEK named
/// OBJ_CAPTURE_ANY_TOWN_IN_WEEK_NAME (active, shown, CanUncomplete, not ShowCompleted, not NeedComplete); every player
/// CAPTURE_9_TOWNS (active, hidden, CanUncomplete, InstantVictory, not NeedComplete). All defaults are primary.</item>
/// <item>Checks (00c60520(world, player, flags, hero)): an active objective is checked when flags &amp; 3 (00c603f0: a
/// decided condition sets state 3 when met, else 4); a completed CanUncomplete one when flags &amp; 2 (00c60480: not
/// decided → 2, decided and not met → 4). The checker (vtable 00e7a474) runs them on the world's events
/// (<see cref="ObjCheck"/> callers).</item>
/// <item>State change (00c5fec0): activation runs the condition's init (vf 8) and shows a not hidden objective, data
/// = 0; completion shows it only when ShowCompleted. The listener aff2d0 decides the game on a completed or failed
/// objective (aff1b0) and activates the player's objectives whose dependencies are all completed (00c60600).</item>
/// </list>
/// </summary>
public sealed partial class Adventure
{
    public const int ObjScenarioInfo = 0, ObjUnknown = 1, ObjActive = 2, ObjCompleted = 3, ObjFailed = 4;

    /// <summary>ObjectiveKind values (types.xml order, = the factory's switch).</summary>
    public const int KindScenarioInfo = 0, KindManual = 1, KindStayUndefeated = 2, KindDefeatAll = 3, KindCaptureAllTowns = 4,
        KindBuildGraal = 5, KindAssembleArmy = 6, KindCollectResources = 7, KindHeroMustSurvive = 8, KindCaptureAnyTownInWeek = 9,
        KindCaptureObject = 10, KindDefeatNeutrals = 11, KindDefeatHero = 12, KindBuildBuilding = 13, KindObtainArtifact = 14,
        KindOpenBorderGuard = 15, KindAdvanceHeroes = 16, KindKillCreatures = 17, KindDefendObject = 18, KindCaptureAnyTown = 19,
        KindCapture9Towns = 20, KindStayWithHeroes = 21, KindBuildTownLevel = 22;

    static readonly string[] KindNames =
    {
        "SCENARIO_INFO", "MANUAL", "STAY_UNDEFEATED", "DEFEAT_ALL", "CAPTURE_ALL_TOWNS", "BUILD_GRAAL", "ASSEMBLE_ARMY",
        "COLLECT_RESOURCES", "HERO_MUST_SURVIVE", "CAPTURE_ANY_TOWN_IN_WEEK", "CAPTURE_OBJECT", "DEFEAT_NEUTRALS", "DEFEAT_HERO",
        "BUILD_BUILDING_IN_TOWN", "OBTAIN_ARTIFACT", "OPEN_BORDER_GUARD", "ADVANCE_HEROES", "KILL_CREATURES", "DEFEND_OBJECT",
        "CAPTURE_ANY_TOWN", "CAPTURE_9_TOWNS", "STAY_WITH_HEROES", "BUILD_TOWN_LEVEL",
    };

    /// <summary>OBJECTIVE_KIND_x → its value (-1 unknown).</summary>
    public static int ObjectiveKindOf(string kind) =>
        Array.IndexOf(KindNames, kind.StartsWith("OBJECTIVE_KIND_") ? kind["OBJECTIVE_KIND_".Length..] : kind);

    /// <summary>OBJECTIVE_KIND_x of a kind value.</summary>
    public static string ObjectiveKindName(int kind) => kind >= 0 && kind < KindNames.Length ? "OBJECTIVE_KIND_" + KindNames[kind] : "";

    /// <summary>The implicit 7-day objective's name (00afebd0).</summary>
    public const string CaptureTownInWeekName = "OBJ_CAPTURE_ANY_TOWN_IN_WEEK_NAME";

    /// <summary>Set when a save from before the objectives system got its objectives from the map on load.</summary>
    public bool ObjectivesMigrated { get; private set; }

    public IReadOnlyList<ObjectiveRt> Objectives => S.Objectives ?? (IReadOnlyList<ObjectiveRt>)Array.Empty<ObjectiveRt>();

    /// <summary>The player's objective of that name (IAdventureMap vf 0x18(player, name)), or null.</summary>
    public ObjectiveRt? Objective(string name, int player) =>
        S.Objectives?.Find(o => o.Player == player && o.Name == name && name.Length > 0);

    /// <summary>Objective vf 0x74 (00c61b20): the survival kinds.</summary>
    static bool Survival(ObjectiveRt o) => o.Kind is KindStayUndefeated or KindHeroMustSurvive or KindStayWithHeroes;

    /// <summary>Objective vf 0x44 (00c5f5c0): of kind k; kind 9 also takes CAPTURE_ANY_TOWN and every wrapped objective.</summary>
    static bool OfKind(ObjectiveRt o, int k) =>
        o.Kind == k || (k == KindCaptureAnyTownInWeek && (Wrapped(o) || o.Kind == KindCaptureAnyTown));

    static bool Wrapped(ObjectiveRt o) => o.Timeout >= 0 || o.Holdout >= 0 || o.CheckDelay >= 0;

    // ------------------------------------------------------------------ setup

    void InitObjectives()
    {
        var list = new List<ObjectiveRt>();
        S.Objectives = list;
        var players = S.Players.OrderBy(p => p.Index).ToList();
        // afe090 per group (primary, then secondary): the common objectives for each player, then each player's own.
        foreach (var p in players)
            for (int i = 0; i < Map.Objectives.Count; i++)
            {
                var d = Map.Objectives[i];
                if (d.Player >= 0 && d.Player != p.Index) continue;
                list.Add(FromMap(d, i, p.Index));
            }
        // 00afebd0: the defaults.
        foreach (var team in players.Select(p => p.Team).Distinct().ToList())
        {
            var members = players.Where(p => p.Team == team).ToList();
            bool has = members.Any(p => list.Any(o => o.Player == p.Index && !o.Secondary && !Survival(o)));
            if (has) continue;
            foreach (var p in members)
                list.Add(Default(p.Index, KindDefeatAll, "", visible: false, hidden: false, canUncomplete: false, instant: false, showCompleted: true, needComplete: true));
        }
        foreach (var p in players)
            list.Add(Default(p.Index, KindStayUndefeated, "", visible: false, hidden: true, canUncomplete: true, instant: false, showCompleted: true, needComplete: true));
        foreach (var p in players)
        {
            if (Map.DieInWeekWithoutTowns || Map.DieInWeekWithoutTownsPlayers.ElementAtOrDefault(p.Index))
                list.Add(Default(p.Index, KindCaptureAnyTownInWeek, CaptureTownInWeekName, visible: true, hidden: false, canUncomplete: true, instant: false, showCompleted: false, needComplete: false));
            list.Add(Default(p.Index, KindCapture9Towns, "", visible: false, hidden: true, canUncomplete: true, instant: true, showCompleted: true, needComplete: false));
        }
        // The ctor leaves an active objective's condition initialised as the setter would (state 2 → vf 8).
        foreach (var o in list) if (o.State == ObjActive) InitCondition(o);
        InitStrategicGoals(list);
    }

    /// <summary>
    /// CCreateObjectiveStrategicGoalsOperation (00afeb40, last step of the objectives init 00aff210): for each player
    /// (00afe230: vf 0x6c not 0 / 4) every objective's vf 0x94 (00c5fac0: primary only, +0x7c = secondary) hands the
    /// player's goals group to its condition's vf 0x1c. Only HERO_MUST_SURVIVE (00b41a90) adds objects (set vf 0x18) — its
    /// heroes into group +0x28 (vf 0x38); the others add tiles / flags (vf 0x1c / 0x20 / 0x24: CAPTURE_OBJECT, DEFEND_OBJECT,
    /// CAPTURE_ANY_TOWN, BUILD_GRAAL), and the cross copy 00afe570 (player i's +0x24 ∪= j's +0x28, i's +0x28 ∪= j's +0x24)
    /// brings no object into +0x28. The condition's hero list is made in its constructor (vf 8 = 004f11a0 does nothing):
    /// every listed hero found then, whatever the objective's state.
    /// </summary>
    void InitStrategicGoals(List<ObjectiveRt> list)
    {
        foreach (var p in S.Players)
        {
            p.GoalHeroes.Clear();
            foreach (var o in list)
                if (o.Player == p.Index && !o.Secondary && o.Kind == KindHeroMustSurvive)
                    foreach (var n in o.Params)
                        if (n.Length > 0 && HeroByName(n) is { } h && !p.GoalHeroes.Contains(h.Id)) p.GoalHeroes.Add(h.Id);
        }
    }

    ObjectiveRt FromMap(MapObjective d, int index, int player)
    {
        int kind = ObjectiveKindOf(d.Kind);
        var o = new ObjectiveRt
        {
            Def = index, Name = d.Name, Player = player, Kind = kind, Secondary = !d.Primary,
            Visible = d.InitiallyVisible, State = d.InitiallyActive ? ObjActive : ObjUnknown,
            Instant = d.InstantVictory, NeedComplete = d.NeedComplete, ShowCompleted = d.ShowCompleted,
            CanUncomplete = d.CanUncomplete, Hidden = d.Hidden, Ignore = d.Ignore,
            Timeout = d.Timeout, Holdout = d.Holdout, CheckDelay = d.CheckDelay,
            Params = d.Parameters.ToList(), Deps = d.Dependencies.ToList(),
        };
        if (kind == KindScenarioInfo) { o.State = ObjScenarioInfo; o.Visible = true; }
        if (kind is KindStayUndefeated or KindHeroMustSurvive or KindDefendObject) o.CanUncomplete = true;
        if (o.Hidden) o.Visible = false;
        if (o.State == ObjActive) o.Data = 0;
        return o;
    }

    static ObjectiveRt Default(int player, int kind, string name, bool visible, bool hidden, bool canUncomplete, bool instant, bool showCompleted, bool needComplete)
    {
        var o = new ObjectiveRt
        {
            Name = name, Player = player, Kind = kind, State = ObjActive, Visible = visible && !hidden, Hidden = hidden,
            CanUncomplete = canUncomplete || kind is KindStayUndefeated or KindHeroMustSurvive or KindDefendObject,
            Instant = instant, ShowCompleted = showCompleted, NeedComplete = needComplete, Data = 0,
        };
        return o;
    }

    // ------------------------------------------------------------------ checks

    /// <summary>The checker's per-player check (00afe9a0 → 00afe520): the player's objectives of kind k.</summary>
    void ObjCheck(int player, int kind, int flags, HeroState? hero = null)
    {
        if (S.Objectives == null || S.Finished) return;
        if (PlayerByIndex(player) is not { Alive: true }) return;
        foreach (var o in S.Objectives.Where(o => o.Player == player && OfKind(o, kind)).ToList())
        {
            if (S.Finished) return;
            ObjCheckOne(o, flags, hero);
        }
    }

    /// <summary>00afe8b0: every player's objectives of kind k.</summary>
    void ObjCheckAll(int kind, int flags, HeroState? hero = null)
    {
        if (S.Objectives == null) return;
        foreach (var p in S.Players.Where(p => p.Alive).OrderBy(p => p.Index).ToList()) ObjCheck(p.Index, kind, flags, hero);
    }

    /// <summary>00c60520.</summary>
    void ObjCheckOne(ObjectiveRt o, int flags, HeroState? hero)
    {
        if (o.State == ObjActive && (flags & 3) != 0)
        {
            var (decided, met) = Evaluate(o, hero);
            if (decided && o.State == ObjActive)
            {
                ObjSetState(o, met ? ObjCompleted : ObjFailed);
                if (met) ObjAward(o, hero);   // 00c603f0: met → state 3, then the award with the checked hero
            }
        }
        else if (o.State == ObjCompleted && o.CanUncomplete && (flags & 2) != 0)
        {
            var (decided, met) = Evaluate(o, hero);
            if ((!decided || !met) && o.State == ObjCompleted) ObjSetState(o, decided ? ObjFailed : ObjActive);
        }
    }

    // ------------------------------------------------------------------ checker events (vtable 00e7a474)

    /// <summary>Slot 0 (00afdad0), from the new day (009949d0's end): every player's kind 9 objectives, flags 2.</summary>
    void ObjEventNewDay() => ObjCheckAll(KindCaptureAnyTownInWeek, 2);

    /// <summary>
    /// System vf 0x18 (afe7f0, the visitor afe000 over afe4e0): every objective of every player whose state (vf 0x6c) is
    /// not 0 or 4 (afe230) is checked with flags 3 and no hero. Its one caller is the map start (0041ecd0 → 0041af70),
    /// just before the checker is handed to the players, heroes and objects.
    /// </summary>
    void ObjCheckEverything()
    {
        if (S.Objectives == null) return;
        foreach (var p in S.Players.Where(p => p.Alive).OrderBy(p => p.Index).ToList())
            foreach (var o in S.Objectives.Where(o => o.Player == p.Index).ToList())
            {
                if (S.Finished || !p.Alive) break;
                ObjCheckOne(o, 3, null);
            }
    }

    /// <summary>Slot 1: the player's resources changed (kind 7, flags 3).</summary>
    void ObjEventResources(int player) => ObjCheck(player, KindCollectResources, 3);

    /// <summary>
    /// Slot 3 (00afdb60): a hero of the player lost — every player's DEFEAT_ALL and DEFEAT_HERO (flags 1), then the
    /// player's STAY_UNDEFEATED and HERO_MUST_SURVIVE (flags 2) and ASSEMBLE_ARMY, OBTAIN_ARTIFACT, ADVANCE_HEROES and
    /// STAY_WITH_HEROES (flags 2).
    /// </summary>
    void ObjEventHeroLost(int player)
    {
        if (S.Objectives == null || S.Finished) return;
        ObjCheckAll(KindDefeatAll, 1);
        ObjCheckAll(KindDefeatHero, 1);
        if (player < 0) return;
        ObjCheck(player, KindStayUndefeated, 2);
        ObjCheck(player, KindHeroMustSurvive, 2);
        ObjCheck(player, KindAssembleArmy, 2);
        ObjCheck(player, KindObtainArtifact, 2);
        ObjCheck(player, KindAdvanceHeroes, 2);
        ObjCheck(player, KindStayWithHeroes, 2);
    }

    /// <summary>Slot 11 (00afdd50): an object changed owner — every player's CAPTURE_OBJECT (flags 3) and DEFEND_OBJECT (flags 2).</summary>
    void ObjEventOwnerChanged()
    {
        ObjCheckAll(KindCaptureObject, 3);
        ObjCheckAll(KindDefendObject, 2);
    }

    /// <summary>
    /// Slot 12 (00afdd80): a town captured — every player's CAPTURE_ALL_TOWNS, kind 9, BUILD_GRAAL and CAPTURE_9_TOWNS
    /// (flags 3) and DEFEAT_ALL (flags 1); the old owner's STAY_UNDEFEATED, BUILD_BUILDING_IN_TOWN and STAY_WITH_HEROES
    /// (flags 2); the new owner's BUILD_BUILDING_IN_TOWN (flags 1). A town is an object too (slot 11 first).
    /// </summary>
    void ObjEventTownCaptured(int oldOwner, int newOwner)
    {
        if (S.Objectives == null || S.Finished) return;
        ObjEventOwnerChanged();
        foreach (int k in new[] { KindCaptureAllTowns, KindCaptureAnyTownInWeek, KindBuildGraal, KindCapture9Towns }) ObjCheckAll(k, 3);
        ObjCheckAll(KindDefeatAll, 1);
        if (oldOwner >= 0)
            foreach (int k in new[] { KindStayUndefeated, KindBuildBuilding, KindStayWithHeroes }) ObjCheck(oldOwner, k, 2);
        if (newOwner >= 0) ObjCheck(newOwner, KindBuildBuilding, 1);
    }

    /// <summary>
    /// Slots 13 / 14 (00afde40 / 00afde70): a building built (flags 1) or lost (flags 2) — every player's BUILD_GRAAL and
    /// BUILD_BUILDING_IN_TOWN (system vf 4 (+0xc, 5 / 0xd, flags, 0), the all-players check as slot 16's; the building
    /// objective names its town, whoever owns it).
    /// </summary>
    void ObjEventBuilding(int owner, bool built)
    {
        if (owner < 0) return;
        ObjCheckAll(KindBuildGraal, built ? 1 : 2);
        ObjCheckAll(KindBuildBuilding, built ? 1 : 2);
    }

    /// <summary>Slot 18 (00afdf20), from a hero's death (004fe5b0) when the Grail is taken off him: the player's BUILD_GRAAL, flags 3, with the hero.</summary>
    void ObjEventGrailLost(HeroState h) => ObjCheck(h.Owner, KindBuildGraal, 3, h);

    /// <summary>
    /// Slot 16 (00afded0): every player's OPEN_BORDER_GUARD (system vf 4, flags 1, with the hero), then system vf 8
    /// (afeab0: every objective's condition vf 0x20 — the border guard's b431c0 drops a guard no longer on the map —
    /// which ours, finding objects by name at each check, has no state for).
    /// </summary>
    void ObjEventBorderGuard() => ObjCheckAll(KindOpenBorderGuard, 1);

    /// <summary>
    /// Slot 2 (afdb10): the player's ASSEMBLE_ARMY, OBTAIN_ARTIFACT and ADVANCE_HEROES (kinds 6 / 14 / 16, system vf 0, flags
    /// 1) with the hero — the hut quests of those kinds too, being objectives of the same system. Its one caller is the
    /// player's add-hero 004fea50 (004feb37, through the player's own checker pointer +0x160 — field 0x1e of the player
    /// serializer, 00501c65 — when it is set and alive), after the hero is appended to the list (00c61bc0, under the limit
    /// 0098de60); 004fea50's callers: the hire 004fec50 (player vf 0x15c), DeployReserveHero 004fedf0 (vf 0x174) and
    /// player vf 0xb8 = 004ff8b0.
    /// </summary>
    void ObjEventHeroJoined(HeroState h)
    {
        _questHuts ??= Map.Objects.Where(o => o.Quest != null).Select(o => o.Index).ToArray();
        foreach (var k in new[] { "army", "artifact", "level" }) HeroQuestEvent(h, k, 1);
    }

    /// <summary>
    /// Slot 15 (afdea0): every player's DEFEAT_NEUTRALS (kind 0xb, system vf 4, flags 1) with the hero — the hut quests of
    /// that kind too — then system vf 8 (each condition's vf 0x20; ours keeps no state for it). Callers: the join-monster
    /// command 0042c0f0 (after the monster is removed, with the joining hero) and the battle end 00af6680 for a map monster
    /// removed there (IAdvMapGuarded vf 0xc after the beaten side's guarded object (side vf 0x10) answered IAdvMapObject vf
    /// 0x1c = 004f1240, the cast to IAdvMapMonster, not null): with the winner's hero for a beaten monster, with none for a
    /// winning monster left with no living stack (IAdvMapGuarded vf 0 = 004eeb70 false).
    /// </summary>
    void ObjEventNeutralsDefeated(HeroState? h)
    {
        if (S.Objectives == null && !Map.Objects.Any(o => o.Quest != null)) return;
        _questHuts ??= Map.Objects.Where(o => o.Quest != null).Select(o => o.Index).ToArray();
        foreach (var p in S.Players.Where(p => p.Alive).OrderBy(p => p.Index).ToList())
        {
            if (S.Finished) return;
            foreach (int hut in _questHuts)
                if (QuestRequirement(Map.Objects[hut].Quest!).Kind == "neutrals") SeerQuestCheck(p.Index, h, hut, 1);
            ObjCheck(p.Index, KindDefeatNeutrals, 1, h);
        }
    }

    /// <summary>
    /// The hero events (see Adventure.SeerHutEvents): army slots 4 / 5 (kind 6), artifacts 7 / 8 / 9 (kind 14), level 10
    /// (kind 16), kills 17 (kind 17), each for the hero's player with the hero.
    /// </summary>
    void ObjHeroEvent(HeroState h, int kind, int flags) => ObjCheck(h.Owner, kind, flags, h);

    /// <summary>Whether any objective of the hero-event kinds is active (the hero signatures are kept only then).</summary>
    bool ObjHeroEventsActive() => S.Objectives != null && S.Objectives.Any(o =>
        o.Kind is KindAssembleArmy or KindObtainArtifact or KindAdvanceHeroes or KindKillCreatures &&
        (o.State == ObjActive || (o.State == ObjCompleted && o.CanUncomplete)));

    // ------------------------------------------------------------------ state

    /// <summary>
    /// SetObjectiveState (005d89e0 → objective vf 0x58 = 00c60350): state 2, or 3 / 4 of a MANUAL objective, through
    /// the transition table 00c5f7d0, then the setter; the caller has validated the transition.
    /// </summary>
    public void ScriptSetObjectiveState(string name, int player, int state)
    {
        if (Objective(name, player) is not { } o) return;
        ObjSetState(o, state);
        // 00c60350: after the setter, state 3 gives the award with the command's hero argument, 0 from a script (00427b20).
        if (o.State == ObjCompleted) ObjAward(o, null);
    }

    /// <summary>
    /// 00c5fc90: the objective's award object (+0xa8, made from the record's Award by 00a7e910) is applied (00a7e2c0 with
    /// world, player, hero) and dropped, so it is given once. The survival completions of vf 0x7c (00c605d0 → the bare
    /// setter 00c5fec0) give none.
    /// </summary>
    void ObjAward(ObjectiveRt o, HeroState? hero)
    {
        if (o.AwardGiven || o.Def < 0 || o.Def >= Map.Objectives.Count || Map.Objectives[o.Def].Award is not { } a) return;
        if (PlayerByIndex(o.Player) is not { } p) return;
        o.AwardGiven = true;
        GiveAward(hero, p, a);
    }

    /// <summary>SetObjectiveVisible (objective vf 0x14 = 00c5f5f0): a hidden objective keeps its flag.</summary>
    public void ScriptSetObjectiveVisible(string name, int player, bool visible)
    {
        if (Objective(name, player) is { Hidden: false } o) o.Visible = visible;
    }

    /// <summary>SetObjectiveProgress (objective vf 0x6c = 00c5f8d0): an active MANUAL objective's step, at most steps − 1.</summary>
    public void ScriptSetObjectiveProgress(string name, int player, int step, int steps)
    {
        if (Objective(name, player) is not { State: ObjActive, Kind: KindManual } o || step < 0) return;
        int v = Math.Min(step, steps - 1);
        o.Data = v < 0 ? 0 : v;
    }

    /// <summary>00c5fec0(world, player, state).</summary>
    void ObjSetState(ObjectiveRt o, int state)
    {
        if (o.State == state) return;
        o.State = state;
        if (state == ObjActive)
        {
            InitCondition(o);
            if (!o.Hidden) o.Visible = true;
            o.Data = 0;
        }
        else o.Data = -1;
        if (state == ObjCompleted) o.Visible = !o.Hidden && o.ShowCompleted;
        Emit(new ObjectiveChanged(o.Player, o.Name, o.Def, o.Kind, state, o.Visible && state is ObjActive or ObjCompleted or ObjFailed));
        // The listener aff2d0.
        if (state is ObjCompleted or ObjFailed)
        {
            DecideGame(o.Player);
            ActivateDependents(o.Player);
        }
    }

    /// <summary>00c60600 for each of the player's objectives: an unknown one whose dependencies are all completed becomes active, then is checked (flags 1).</summary>
    void ActivateDependents(int player)
    {
        if (S.Objectives == null) return;
        foreach (var o in S.Objectives.Where(o => o.Player == player && o.State == ObjUnknown && o.Deps.Count > 0).ToList())
        {
            if (S.Finished) return;
            if (!o.Deps.All(d => Objective(d, player) is { State: ObjCompleted })) continue;
            ObjSetState(o, ObjActive);
            ObjCheckOne(o, 1, null);
        }
    }

    // ------------------------------------------------------------------ game end

    /// <summary>
    /// 00aff1b0(world, player): a failed, not ignored primary objective (afe440) loses the player; otherwise when the
    /// player's team has won (aff050) all its players win. Either way the end check (world vf 0x10 = 009954e0) follows.
    /// </summary>
    void DecideGame(int player)
    {
        if (S.Finished || PlayerByIndex(player) is not { Alive: true } p) return;
        if (ObjLost(player))
        {
            Eliminate(p);
            CheckTeamsAfterLoss(p);
            return;
        }
        if (TeamWon(p.Team) && !S.Finished)
        {
            S.Finished = true;
            S.WinnerTeam = p.Team;
            Emit(new GameEnded(p.Team, "objectives"));
        }
    }

    /// <summary>
    /// The end check (009954e0) sets nobody else's status; the lost player's heroes go (each a hero-lost event, slot 3,
    /// which checks every player's DEFEAT_ALL).
    /// </summary>
    void CheckTeamsAfterLoss(PlayerState loser) => ObjEventHeroLost(-1);

    /// <summary>00afe440: an objective of the player that is primary, not ignored and failed.</summary>
    bool ObjLost(int player) => S.Objectives != null &&
        S.Objectives.Any(o => o.Player == player && !o.Secondary && !o.Ignore && o.State == ObjFailed);

    /// <summary>
    /// 00aff050(world, team): over the team's players (00a85100) — one that has won (afe310) makes the team win, one that
    /// lost is skipped, any other means no.
    /// </summary>
    bool TeamWon(int team)
    {
        bool won = false;
        foreach (var p in S.Players.Where(p => p.Team == team && p.Alive).OrderBy(p => p.Index).ToList())
        {
            if (ObjWon(p.Index)) won = true;
            else if (ObjLost(p.Index)) continue;
            else return false;
        }
        return won;
    }

    /// <summary>
    /// 00afe310(world, player): over the player's objectives not ignored, needed (NeedComplete) and not an active
    /// survival one — a completed InstantVictory one wins at once; a primary one not completed means not yet. With
    /// none of those, the player's active survival objectives are completed (vf 0x7c) and the player has won.
    /// </summary>
    bool ObjWon(int player)
    {
        if (S.Objectives == null) return false;
        var mine = S.Objectives.Where(o => o.Player == player).ToList();
        bool unfinished = false;
        foreach (var o in mine)
        {
            if (o.Ignore || (Survival(o) && o.State == ObjActive) || !o.NeedComplete) continue;
            if (o.State == ObjCompleted) { if (o.Instant) return true; }
            else if (!o.Secondary) unfinished = true;
        }
        if (unfinished) return false;
        foreach (var o in mine)
            if (Survival(o) && o.State == ObjActive) ObjSetState(o, ObjCompleted);
        return true;
    }

    // ------------------------------------------------------------------ conditions

    int Today => S.Day;

    /// <summary>Condition vf 8: the wrappers' and the condition's init on activation.</summary>
    void InitCondition(ObjectiveRt o)
    {
        o.TimeoutStart = Today; o.TimeoutLatch = false;     // CTimeout init 00b428c0
        o.Holding = false; o.HoldStart = 0;
        o.DelayStart = -1;
        if (o.Kind == KindCaptureAnyTownInWeek) { o.InnerStart = Today; o.InnerLatch = false; }
        if (o.Kind == KindKillCreatures)    // 00b427f0: the creature's kill count now
            o.KillBase = KillCreature(o) is { } c ? KilledCount(o.Player, c) : 0;
    }

    /// <summary>The outermost condition: CCheckDelay(CHoldout(CTimeout(condition))), each present when its value is ≥ 0.</summary>
    (bool Decided, bool Met) Evaluate(ObjectiveRt o, HeroState? hero)
    {
        if (o.CheckDelay >= 0)
        {
            // CCheckDelay (b42b50): the start is the first check's day; the inner check runs from start + delay on.
            if (o.DelayStart < 0) o.DelayStart = Today;
            if (Today - o.DelayStart < o.CheckDelay) return (false, false);
        }
        return EvalHoldout(o, hero);
    }

    (bool, bool) EvalHoldout(ObjectiveRt o, HeroState? hero)
    {
        var r = EvalTimeout(o, hero);
        if (o.Holdout < 0) return r;
        // CHoldout (b42a10): a met inner condition starts the hold (once); it counts only after more than Holdout days.
        if (r is (true, true))
        {
            if (!o.Holding) { o.Holding = true; o.HoldStart = Today; }
            return Today - o.HoldStart > o.Holdout ? (true, true) : (false, false);
        }
        o.Holding = false;
        return r;
    }

    (bool, bool) EvalTimeout(ObjectiveRt o, HeroState? hero)
    {
        var r = ObjCondition(o, hero);
        if (o.Timeout < 0) return r;
        return Timeout(r, o.Timeout, ref o.TimeoutStart, ref o.TimeoutLatch);
    }

    /// <summary>
    /// CTimeout (b42930): an undecided inner condition fails once Timeout days have passed since the start, unless it was
    /// met before (latch), when the timer restarts; a met one latches.
    /// </summary>
    (bool, bool) Timeout((bool Decided, bool Met) inner, int days, ref int start, ref bool latch)
    {
        if (!inner.Decided)
        {
            if (latch) { start = Today; latch = false; return (false, false); }
            return Today - start >= days ? (true, false) : (false, false);
        }
        if (inner.Met && !latch) latch = true;
        return inner;
    }

    (bool Decided, bool Met) ObjCondition(ObjectiveRt o, HeroState? hero)
    {
        int pl = o.Player;
        var prm = o.Params;
        switch (o.Kind)
        {
            case KindStayUndefeated:
                // b41510: no town (player vf 0xc4), no hero (vf 0xc0) and an empty reserve (vf 0x164 = player +0x4c, the
                // list DeployReserveHero / UnreserveHero read) → failed.
                return HasTown(pl) || HasHero(pl) || HasReserve(pl) ? (false, false) : (true, false);
            case KindDefeatAll:
                // b415a0: every player not allied has no town and no hero.
                return S.Players.Where(p => p.Alive && !Allied(p.Index, pl)).All(p => !HasTown(p.Index) && !HasHero(p.Index)) ? (true, true) : (false, false);
            case KindCaptureAllTowns:
                // b416a0: every town owned by an ally.
                return S.Towns.All(t => Allied(t.Owner, pl)) ? (true, true) : (false, false);
            case KindBuildGraal:
                return BuildGraal(pl);
            case KindHeroMustSurvive:
                // b41980: a listed hero gone or not among its owner's heroes → failed.
                return prm.Where(n => n.Length > 0).Any(n => HeroByName(n) is not { Owner: >= 0 }) ? (true, false) : (false, false);
            case KindCaptureAnyTownInWeek:
                // Factory case 9: CTimeout(7) around CAPTURE_ANY_TOWN.
                return Timeout(HasTown(pl) ? (true, true) : (false, false), 7, ref o.InnerStart, ref o.InnerLatch);
            case KindCaptureAnyTown:
                return HasTown(pl) ? (true, true) : (false, false);
            case KindCaptureObject:
            {
                // b41c30: the listed objects owned by the player or an ally; else the count is the progress.
                var names = prm.Where(n => n.Length > 0).ToList();
                int n = names.Count(x => ObjectOwner(x) is var w && w >= 0 && Allied(w, pl));
                if (n >= names.Count) return (true, true);
                o.Data = n;
                return (false, false);
            }
            case KindDefendObject:
                // b41df0: decided; met while every listed object is still the player's.
                return (true, prm.Where(n => n.Length > 0).All(x => ObjectOwner(x) == pl));
            case KindDefeatHero:
                // b42050: the hero is no longer among its owner's heroes.
                return prm.Count > 0 && HeroByName(prm[0]) is not { Owner: >= 0 } ? (true, true) : (false, false);
            case KindOpenBorderGuard:
                // b42550: met unless the guard (parameter 0, ctor b45350; +0x3c) is still on the map (b41360: in its
                // floor's object list); a name that finds nothing is met too.
                return ObjectByName(prm.Count > 0 ? prm[0] : "") == null ? (true, true) : (false, false);
            case KindStayWithHeroes:
                // b43220: a hero left → undecided; else a town of the player whose TB_TAVERN build record (town vf 0x30 =
                // +0x68, key 4) has a map limit (+0x28) above 0 → undecided; else failed.
                return HasHero(pl) || TownsOf(pl).Any(t => t.MaxLevel.GetValueOrDefault("TB_TAVERN") > 0)
                    ? (false, false) : (true, false);
            case KindBuildBuilding:
            {
                // b42110 (ctor b44fb0: parameter 0 the town's name, 1 the building (TownBuildingType, default 0), 2 the
                // level (default 1)): the town's level of the building (vf 0x34) ≥ the level → met; else, or with no
                // such town, undecided. The town's owner is not looked at.
                var t = prm.Count > 0 && ObjectByName(prm[0]) is { } mo ? S.Town(mo.Index) : null;
                var b = Db.EnumName("TownBuildingType", ObjInt(prm, 1, 0));
                return t != null && b != null && ObjInt(prm, 2, 1) <= t.Level(b) ? (true, true) : (false, false);
            }
            case KindBuildTownLevel:
            {
                // b421a0 (ctor b45100: parameter 0 the level, default 1; 1 the town's name, optional): the named town's
                // level (vf 0x78 = 00cd2120, the sum of its building levels) ≥ the level, or with no named town any town
                // of the player's → met; else undecided. A named town's owner is not looked at.
                int need = ObjInt(prm, 0, 1);
                var t = prm.Count > 1 && ObjectByName(prm[1]) is { } mo ? S.Town(mo.Index) : null;
                return t != null ? (t.DevLevel >= need ? (true, true) : (false, false))
                    : S.Towns.Any(x => x.Owner == pl && x.DevLevel >= need) ? (true, true) : (false, false);
            }
            case KindCapture9Towns:
                // b417a0: more than 8 towns.
                return S.Towns.Count(t => t.Owner == pl) > 8 ? (true, true) : (false, false);
            case KindAssembleArmy:
            case KindObtainArtifact:
            case KindCollectResources:
            case KindAdvanceHeroes:
            case KindDefeatNeutrals:
                return SeerConditionMet(pl, hero, -1, AsQuest(o)) ? (true, true) : (false, false);
            case KindKillCreatures:
            {
                // b42840: creature set and kills − the count at activation ≥ the amount.
                var c = KillCreature(o);
                int need = prm.Count > 1 && int.TryParse(prm[1], out int v) ? v : 0;
                return c != null && KilledCount(pl, c) - o.KillBase >= need ? (true, true) : (false, false);
            }
            default:
                // MANUAL (no condition), SCENARIO_INFO.
                return (false, false);
        }
    }

    /// <summary>
    /// b439c0: a town of the team with the Grail building → met; else while the Grail is still buried, or some player's
    /// hero carries it, undecided; else failed.
    /// </summary>
    (bool, bool) BuildGraal(int player)
    {
        if (S.Towns.Any(t => t.Owner >= 0 && Allied(t.Owner, player) && t.Level("TB_GRAIL") > 0)) return (true, true);
        if (S.Grail != null && !S.GrailFound) return (false, false);
        if (S.Heroes.Any(h => h.Alive && h.Owner >= 0 && (h.Artifacts.Contains(GrailArtifact) || h.Backpack.Contains(GrailArtifact)))) return (false, false);
        return (true, false);
    }

    bool HasTown(int player) => TownsOf(player).Any();
    bool HasHero(int player) => S.Heroes.Any(h => h.Alive && h.Owner == player);

    /// <summary>Player vf 0x164: the player's reserve heroes (as the reserve script functions read it).</summary>
    bool HasReserve(int player) => player >= 0 && player < Map.Players.Count && Map.Players[player].ReserveHeroes.Count > 0;

    /// <summary>A condition's integer parameter as its ctor reads it (sscanf "%i"), else the default.</summary>
    static int ObjInt(List<string> prm, int i, int dflt) => i < prm.Count && int.TryParse(prm[i], out int v) ? v : dflt;

    /// <summary>The owner of a named object (a town's own owner), -1 when it has none or is gone.</summary>
    int ObjectOwner(string name)
    {
        if (ObjectByName(name) is not { } mo) return -1;
        if (S.Town(mo.Index) is { } t) return t.Owner;
        return S.Objects.TryGetValue(mo.Index, out var os) ? os.Owner : -1;
    }

    string? KillCreature(ObjectiveRt o) =>
        o.Params.Count > 0 && int.TryParse(o.Params[0], out int c) && c != 0 ? Db.EnumName("CreatureType", c) : null;

    readonly Dictionary<ObjectiveRt, SeerQuest> _objQuests = new(ReferenceEqualityComparer.Instance);

    /// <summary>The seer-quest form of the shared conditions (Adventure.SeerHut: the same factory classes).</summary>
    SeerQuest AsQuest(ObjectiveRt o)
    {
        if (_objQuests.TryGetValue(o, out var q)) return q;
        return _objQuests[o] = new SeerQuest { Objective = new MapObjective { Kind = "OBJECTIVE_KIND_" + KindNames[o.Kind], Parameters = o.Params } };
    }
}
