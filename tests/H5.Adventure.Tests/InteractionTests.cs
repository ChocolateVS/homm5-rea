using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// Adventure-map pointing and clicking (H5_Game.exe 00600e70 / 00600060 / 005ff8f0 / 00cebd50): any cell of
/// an object aims at the object, the route ends at its entrance, the action decides the cursor.
/// </summary>
[Collection("adv")]
public class InteractionTests(Fixture f)
{
    static readonly (int dx, int dy)[] Around = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

    static HeroState MyHero(Engine.Adventure g)
    {
        var h = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == g.Current.Index) ?? g.S.Heroes.First(x => x.Alive);
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == h.Owner);
        h.MovePoints = h.MaxMovePoints = 2000;
        return h;
    }

    /// <summary>Puts the hero next to the object's first entrance and returns a body cell of the object that is not an entrance.</summary>
    static (MapObject Mine, Tile Body)? Setup(Engine.Adventure g, HeroState h, ObjectKind kind)
    {
        foreach (var o in g.Map.Objects.Where(o => o.Kind == kind && o.Pos.Floor == 0))
        {
            var active = o.ActiveTiles.ToList();
            var body = o.BlockedTiles.Where(t => !active.Contains(t) && t != o.Pos).ToList();
            if (active.Count == 0 || body.Count == 0) continue;
            var f = g.Map.Floor(0)!;
            foreach (var (dx, dy) in Around)
            {
                var n = active[0].Offset(dx, dy);
                if (!f.InBounds(n.X, n.Y) || f.IsBlocked(n.X, n.Y) || f.IsWater(n.X, n.Y) || active.Contains(n)) continue;
                if (g.S.Heroes.Any(x => x.Alive && x.Pos == n) || g.GuardingMonster(n) != null || g.GuardingMonster(active[0]) != null) continue;
                if (g.ObjectAtTile(n) != null) continue;
                h.Pos = n;
                g.S.Obj(o.Index).Guards.Clear();
                g.S.Obj(o.Index).Owner = -1;
                if (g.FindPath(h, active[0]) is { Count: > 0 }) return (o, body[0]);
            }
        }
        return null;
    }

    [Fact]
    public void PointingAtAMineBodyAimsAtItsEntrance()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var (mine, body) = Setup(g, h, ObjectKind.Mine) ?? throw new InvalidOperationException($"no reachable mine: {g.Map.Objects.Count(o => o.Kind == ObjectKind.Mine)} mines, {g.Map.Objects.Count(o => o.Kind == ObjectKind.Mine && o.ActiveTiles.Any())} with entrances, {g.Map.Objects.Count(o => o.Kind == ObjectKind.Mine && o.BlockedTiles.Any(b => !o.ActiveTiles.Contains(b) && b != o.Pos))} with body");
        Assert.Equal(mine.Index, g.ObjectAtTile(body)?.Index);
        var t = g.Target(h.Owner, h, body, g.ObjectAtTile(body));
        Assert.Equal(AdvAction.Use, t.Action);
        Assert.Contains(t.Dest, mine.ActiveTiles);
        Assert.Equal(t.Dest, t.Path![^1]);
        Assert.Equal(0, t.Days);
        Assert.Equal(mine.Index, t.Object);

        // Owned by an ally → own-building cursor; guarded → fight.
        g.S.Obj(mine.Index).Owner = h.Owner;
        Assert.Equal(AdvAction.OwnBuilding, g.Target(h.Owner, h, body, mine).Action);
        g.S.Obj(mine.Index).Owner = -1;
        g.S.Obj(mine.Index).Guards.Add(new Stack("CREATURE_PEASANT", 10));
        Assert.Equal(AdvAction.Attack, g.Target(h.Owner, h, body, mine).Action);
        g.S.Obj(mine.Index).Guards.Clear();

        // Walking there captures the mine.
        var r = g.Apply(new MoveHeroCmd(h.Id, t.Dest) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(h.Owner, g.S.Obj(mine.Index).Owner);
    }

    [Fact]
    public void EntranceNearestToThePointedCellWins()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        foreach (var o in g.Map.Objects.Where(o => o.Kind != ObjectKind.Static && o.ActiveTiles.Count() >= 2))
        {
            var active = o.ActiveTiles.ToList();
            var far = active.OrderByDescending(a => (a.X - active[0].X) * (a.X - active[0].X) + (a.Y - active[0].Y) * (a.Y - active[0].Y)).First();
            if (far == active[0]) continue;
            h.Pos = far;
            // Standing on one entrance and pointing at it: that entrance is the destination.
            var t = g.Target(h.Owner, h, far, o);
            if (t.Action == AdvAction.NoPath) continue;
            Assert.Equal(far, t.Dest);
            return;
        }
        Assert.Fail("no object with two reachable entrances on A2M1");
    }

    [Fact]
    public void HeroesAndPlainTiles()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        Assert.Equal(AdvAction.SelfHero, g.Target(h.Owner, h, h.Pos, null, h).Action); // the hero model picked
        var fl = g.Map.Floor(h.Pos.Floor)!;
        foreach (var (dx, dy) in Around)
        {
            var n = h.Pos.Offset(dx, dy);
            if (!fl.InBounds(n.X, n.Y) || fl.IsBlocked(n.X, n.Y) || fl.IsWater(n.X, n.Y) || g.ObjectAtTile(n) != null || g.GuardingMonster(n) != null) continue;
            Assert.Equal(AdvAction.NoHero, g.Target(h.Owner, null, n, null).Action);
            var t = g.Target(h.Owner, h, n, null);
            Assert.Equal(AdvAction.Move, t.Action);
            Assert.Equal(0, t.Days);
            return;
        }
        Assert.Fail("no free tile beside the hero on A2M1");
    }

    /// <summary>
    /// User report 8: over a town's entrance with a hero standing in it, 00600e70 tests the picked allied town first
    /// (OWN_TOWN, also without a selected hero); only a picked hero model gives the finger (selected) / meet.
    /// </summary>
    [Fact]
    public void OwnTownPickWinsOverTheHeroInItsEntrance()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var town = g.S.Towns.First(tn => g.Map.Objects[tn.Object].ActiveTiles.Any());
        town.Owner = h.Owner;
        var o = g.Map.Objects[town.Object];
        var gate = o.ActiveTiles.First();
        h.Pos = gate;
        Assert.Equal(o.Index, g.PickAtTile(gate).Object?.Index);
        Assert.Equal(AdvAction.OwnTown, g.Target(h.Owner, h, gate, o, null).Action);
        Assert.Equal(AdvAction.OwnTown, g.Target(h.Owner, null, gate, o, null).Action);
        Assert.Equal(AdvAction.OwnTown, g.Target(h.Owner, h, gate, null).Action); // tile fallback: the town's entrance cell
        Assert.Equal(AdvAction.SelfHero, g.Target(h.Owner, h, gate, null, h).Action);
        Assert.Equal(AdvAction.MeetHero, g.Target(h.Owner, null, gate, null, h).Action);
        // An enemy town is not tested first: the hero picked in its entrance decides.
        var mine = g.S.Players.First(p => p.Index == h.Owner);
        town.Owner = g.S.Players.First(p => p.Team != mine.Team).Index;
        Assert.Equal(AdvAction.SelfHero, g.Target(h.Owner, h, gate, null, h).Action);
    }

    [Fact]
    public void DaysCountDayRollovers()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var a = h.Pos;
        var path = new List<Tile> { a.Offset(1, 0), a.Offset(2, 0), a.Offset(3, 0) };
        h.MovePoints = 0;
        h.MaxMovePoints = 100000;
        Assert.Equal(1, g.DaysFor(h, path));
        h.MovePoints = 100000;
        Assert.Equal(0, g.DaysFor(h, path));
    }

    /// <summary>Visits one object directly from its entrance and returns the visit events.</summary>
    static List<AdvEvent> VisitFromEntrance(Engine.Adventure g, HeroState h, MapObject o)
    {
        h.Pos = o.ActiveTiles.First();
        var r = g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        return r.Events.ToList();
    }

    [Fact]
    public void BorderGuardAsksBeforeLettingThrough()
    {
        var g = f.NewGame("A2M11");
        var h = MyHero(g);
        var guard = g.Map.Objects.First(o => o.Shared.Type == "BUILDING_BORDER_GUARD" && o.ActiveTiles.Any());
        var p = g.S.Players.First(x => x.Index == h.Owner);
        p.Keys.Remove(guard.Shared.Color);
        Assert.Contains(VisitFromEntrance(g, h, guard), e => e is ObjectVisited { What: "border_guard_closed" });
        Assert.False(g.S.Obj(guard.Index).Removed);
        p.Keys.Add(guard.Shared.Color);
        VisitFromEntrance(g, h, guard);
        Assert.Equal("border_guard", g.S.Choice?.Kind);
        g.Apply(new AnswerChoiceCmd(false, 0) { Player = h.Owner });
        Assert.False(g.S.Obj(guard.Index).Removed);
        VisitFromEntrance(g, h, guard);
        g.Apply(new AnswerChoiceCmd(true, 0) { Player = h.Owner });
        Assert.True(g.S.Obj(guard.Index).Removed);
    }

    [Fact]
    public void ShrineReportsTheOutcome()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var shrine = g.Map.Objects.First(o => o.Kind == ObjectKind.Shrine && g.S.Obj(o.Index).SpellId != null && o.ActiveTiles.Any());
        var spell = g.S.Obj(shrine.Index).SpellId!;
        h.Spells.Remove(spell);
        var visit = VisitFromEntrance(g, h, shrine).ToList();
        var first = visit.OfType<ObjectVisited>().Single(e => e.Object == shrine.Index).What;
        Assert.True(first is "shrine:learned" or "shrine:cant", first);
        // 00a80ed0: a learn flies TT_SPELL_LEARNED (a rune: RUNE_OBTAINED) and posts the spell's announcement (009c9350).
        bool rune = f.Core.Spell(spell)!.School == "MAGIC_SCHOOL_RUNIC";
        Assert.Equal(first == "shrine:learned", visit.Any(e => e is SpellAwarded sa && sa.Spell == spell && sa.Fly == (rune ? "RUNE_OBTAINED" : "TT_SPELL_LEARNED")));
        Assert.DoesNotContain(visit, e => e is SpellLearned { Silent: false });
        if (!h.Spells.Contains(spell)) h.Spells.Add(spell);
        Assert.Contains(VisitFromEntrance(g, h, shrine), e => e is ObjectVisited { What: "shrine:known" });
        Assert.Contains(shrine.Index, g.S.Players.First(x => x.Index == h.Owner).VisitedObjects);   // player vf 0x100
    }

    [Fact]
    public void ABarbarianGetsExperienceFromAShrineOnce()
    {
        // 00a80ed0: class 8 → the first visit marks the hero (vf 0x1f8) and gives circle × 1000 experience (vf 0x19c →
        // 0x198), a later one only FLYOFF_ALREADY_VISITED; the spell is never learned.
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var shrine = g.Map.Objects.First(o => o.Kind == ObjectKind.Shrine && g.S.Obj(o.Index).SpellId != null && o.ActiveTiles.Any());
        var spell = g.S.Obj(shrine.Index).SpellId!;
        h.Class = "HERO_CLASS_BARBARIAN";
        h.Spells.Remove(spell);
        long before = h.Experience;
        Assert.Contains(VisitFromEntrance(g, h, shrine), e => e is ObjectVisited { What: "shrine:experience" });
        Assert.True(h.Experience >= before + g.Core.Spell(spell)!.Level * 1000L, $"{before} → {h.Experience}");
        Assert.DoesNotContain(spell, h.Spells);
        Assert.Contains(shrine.Index, h.VisitedOnce);
        while (h.PendingLevelUps.Count > 0) Assert.True(g.Apply(new ChooseLevelUpCmd(h.Id, 0) { Player = h.Owner }).Ok);
        long after = h.Experience;
        Assert.Contains(VisitFromEntrance(g, h, shrine), e => e is ObjectVisited { What: "shrine:visited" });
        Assert.Equal(after, h.Experience);
    }

    [Fact]
    public void CreatureBankAsksBeforeTheFight()
    {
        // 009ccce0: the bank record's SearchDialog (+0x20) picks the question — 1 the search prompt [2], 2 RPGRoot
        // ADVENTURE_DO_YOU_WANT_TO_FIGHT_GUARDS.
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var bank = g.Map.Objects.First(o => o.Kind == ObjectKind.Building && H5.Adventure.Data.AdventureDb.BankFor(o.Shared.Type) != null && o.ActiveTiles.Any());
        var def = g.Db.Banks[H5.Adventure.Data.AdventureDb.BankFor(bank.Shared.Type)!];
        string kind = def.SearchDialog == 1 ? "bank_search" : "fight_guards";
        VisitFromEntrance(g, h, bank);
        Assert.Equal(kind, g.S.Choice?.Kind);
        g.Apply(new AnswerChoiceCmd(false, 0) { Player = h.Owner });
        Assert.Null(g.S.Battle);
        VisitFromEntrance(g, h, bank);
        Assert.Equal(kind, g.S.Choice?.Kind);
        g.Apply(new AnswerChoiceCmd(true, 0) { Player = h.Owner });
        Assert.NotNull(g.S.Battle);
    }

    [Fact]
    public void BankSearchDialogModesFollowTheData()
    {
        var g = f.NewGame("A2M1");
        Assert.Equal(1, g.Db.Banks["BankCrypt"].SearchDialog);
        Assert.Equal(1, g.Db.Banks["BankPyramid"].SearchDialog);
        Assert.Equal(2, g.Db.Banks["BankDragonUtopia"].SearchDialog);
        Assert.Equal(2, g.Db.Banks["BankMagiVault"].SearchDialog);
    }

    [Fact]
    public void AnEmptySearchBankAsksFirstAndTheLossComesWithTheAnswer()
    {
        // SearchDialog 1 (crypt, pyramid, demolish, unkempt): 009ccce0 posts CSearchGuardedDialogLogEntry with its empty
        // flag and returns; the morale / luck loss and [3] follow the accepted search. SearchDialog 2: [3] and the loss
        // at once.
        bool Is(H5.Adventure.Engine.Adventure g, MapObject o, int mode) => o.Kind == ObjectKind.Building && o.ActiveTiles.Any()
            && H5.Adventure.Data.AdventureDb.BankFor(o.Shared.Type) is { } id && g.Db.Banks[id].SearchDialog == mode;
        int seen = 0;
        foreach (var map in new[] { "A2M1", "A1M2", "A2M5", "A2M13", "A1M3", "A1M5" })
        {
            var g = f.NewGame(map);
            var h = MyHero(g);
            foreach (int mode in new[] { 1, 2 })
            {
                if ((seen & mode) != 0 || g.Map.Objects.FirstOrDefault(o => Is(g, o, mode)) is not { } bank) continue;
                seen |= mode;
                var def = g.Db.Banks[H5.Adventure.Data.AdventureDb.BankFor(bank.Shared.Type)!];
                var os = g.S.Obj(bank.Index);
                os.Guards.Clear();
                os.TimesLooted = 1;
                os.RechargeDay = g.S.Day + 10;
                int morale = h.NextBattleMorale, luck = h.NextBattleLuck;
                VisitFromEntrance(g, h, bank);
                if (mode == 1)
                {
                    Assert.Equal("bank_search", g.S.Choice?.Kind);
                    g.Apply(new AnswerChoiceCmd(false, 0) { Player = h.Owner });
                    Assert.Equal((morale, luck), (h.NextBattleMorale, h.NextBattleLuck));
                    VisitFromEntrance(g, h, bank);
                    g.Apply(new AnswerChoiceCmd(true, 0) { Player = h.Owner });
                    Assert.Null(g.S.Battle);
                    Assert.True(def.MoraleLossOnEmpty + def.LuckLossOnEmpty > 0);
                }
                else Assert.Null(g.S.Choice);
                Assert.Equal((morale - def.MoraleLossOnEmpty, luck - def.LuckLossOnEmpty), (h.NextBattleMorale, h.NextBattleLuck));
            }
            if (seen == 3) break;
        }
        Assert.True(seen == 3, $"banks of both SearchDialog modes not found on the sampled maps ({seen})");
    }

    [Fact]
    public void PrisonFreesItsHeroOnceAndStays()
    {
        foreach (var id in PrisonMaps)
        {
            var g = f.NewGame(id);
            var prison = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Prison && o.Hero != null && o.ActiveTiles.Any());
            if (prison == null) continue;
            var h = MyHero(g);
            // The prisoner is a hero of the game from its start (00455ea0), not alive and ownerless until he is freed.
            int heroes = g.S.Heroes.Count, alive = g.S.Heroes.Count(x => x.Alive && x.Owner == h.Owner);
            // 00455860: the prisoner joins without a text and the prison stays; the next visit finds it empty ([2]).
            var ev = VisitFromEntrance(g, h, prison);
            Assert.Contains(ev, e => e is HeroHired);
            Assert.DoesNotContain(ev, e => e is ObjectVisited { What: "prison:freed" } or ObjectRemoved);
            Assert.False(g.S.Obj(prison.Index).Removed);
            Assert.Equal(heroes, g.S.Heroes.Count);
            Assert.Equal(alive + 1, g.S.Heroes.Count(x => x.Alive && x.Owner == h.Owner));
            Assert.Contains(VisitFromEntrance(g, h, prison), e => e is ObjectVisited { What: "prison:empty" });
            return;
        }
        Assert.Fail("no prison with a hero on the test maps");
    }

    [Fact]
    public void FreeingAPrisonerChecksAdvanceHeroes()
    {
        // 00455860 → player vf 0xb8 = 004ff8b0 → 004fea50: the freed hero joins the list and checker slot 2 (afdb10) checks
        // the player's kinds 6 / 14 / 16 with him — here ADVANCE_HEROES asking for one hero more than the player has.
        foreach (var id in PrisonMaps)
        {
            var g = f.NewGame(id);
            var prison = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Prison && o.Hero != null && o.ActiveTiles.Any());
            if (prison == null) continue;
            var h = MyHero(g);
            int have = g.S.Heroes.Count(x => x.Alive && x.Owner == h.Owner);
            var adv = new ObjectiveRt
            {
                Name = "testprison", Player = h.Owner, Kind = Engine.Adventure.KindAdvanceHeroes, State = Engine.Adventure.ObjActive,
                Visible = true, NeedComplete = false, Secondary = true, ShowCompleted = true, Params = { (have + 1).ToString(), "1" },
            };
            g.S.Objectives.Add(adv);
            Assert.Contains(VisitFromEntrance(g, h, prison), e => e is HeroHired);
            Assert.Equal(Engine.Adventure.ObjCompleted, adv.State);
            return;
        }
        Assert.Fail("no prison with a hero on the test maps");
    }

    /// <summary>Maps of both data sets with a prison holding a hero (the multiplayer maps have none: until 2026-12-10
    /// the two prison tests sampled four of those and passed without a check).</summary>
    static readonly string[] PrisonMaps = { "A2S2", "A2S5", "A2S1", "A2S4" };

    [Fact]
    public void PrisonExitIsTheFreeCellNearestTheVisitor()
    {
        // 00cec660 / 00cec8e0: candidates around the prison's active cells in the table order (0,−1), (1,0), (0,1), (−1,0),
        // (−1,−1), (1,−1), (1,1), (−1,1); free ones only; the nearest to the visitor (squared distance), first on a tie.
        foreach (var id in PrisonMaps)
        {
            var g = f.NewGame(id);
            var prison = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Prison && o.Hero != null && o.ActiveTiles.Any());
            if (prison == null) continue;
            var h = MyHero(g);
            var freed = g.S.Hero(VisitFromEntrance(g, h, prison).OfType<HeroHired>().Single().HeroId)!;
            int[] dx = { 0, 1, 0, -1, -1, 1, 1, -1 }, dy = { -1, 0, 1, 0, -1, -1, 1, 1 };
            int D(Tile t) => (t.X - h.Pos.X) * (t.X - h.Pos.X) + (t.Y - h.Pos.Y) * (t.Y - h.Pos.Y);
            var expected = prison.ActiveTiles.SelectMany(a => Enumerable.Range(0, 8).Select(i => a.Offset(dx[i], dy[i]))).Distinct()
                .Where(t => t == freed.Pos || (g.Map.Floor(t.Floor) is { } fl && fl.InBounds(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !fl.IsWater(t.X, t.Y) && t != h.Pos && g.ObjectAtTile(t) == null && !g.S.Heroes.Any(x => x.Alive && x != freed && x.Pos == t)))
                .ToList();
            Assert.Contains(freed.Pos, expected);
            Assert.True(expected.All(t => D(t) >= D(freed.Pos)));
            return;
        }
        Assert.Fail("no prison with a hero on the test maps");
    }

    /// <summary>
    /// A RandomHero prison (00a09a70 +0x8c) gets its prisoner at the game start (0041ecd0 → 0041ad90 → 004557b0): a pool
    /// hero no tavern offers, with his full army (vf 0x1f0(true)); freeing him brings that hero and army.
    /// </summary>
    [Fact]
    public void RandomHeroPrisonDrawsAPoolHeroAtTheStart()
    {
        var map = f.Map("A1L10");
        var prison = map.Objects.First(o => o.Kind == ObjectKind.Prison && o.ActiveTiles.Any());
        var (hero, random) = (prison.Hero, prison.RandomHero);
        try
        {
            prison.Hero = null;
            prison.RandomHero = true;
            var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 0, 7)).Game;
            var os = g.S.Obj(prison.Index);
            Assert.NotNull(os.PrisonerDef);
            var def = os.PrisonerDef!;
            Assert.DoesNotContain(def, g.S.HeroPool);
            Assert.DoesNotContain(g.S.Players, p => p.Tavern.Contains(def));
            Assert.DoesNotContain(g.S.Heroes, x => x.DefId == def);
            var army = os.PrisonerArmy!.Where(st => st != null).Select(st => (st!.Creature, st.Count)).ToList();
            Assert.NotEmpty(army);
            var h = MyHero(g);
            var ev = VisitFromEntrance(g, h, prison);
            Assert.Contains(ev, e => e is HeroHired);
            var freed = g.S.Heroes.Single(x => x.DefId == def);
            Assert.Equal(h.Owner, freed.Owner);
            Assert.Equal(army, freed.Army.Where(st => st != null).Select(st => (st!.Creature, st.Count)).ToList());
            Assert.Contains(VisitFromEntrance(g, h, prison), e => e is ObjectVisited { What: "prison:empty" });
        }
        finally { prison.Hero = hero; prison.RandomHero = random; }
    }
    [Fact]
    public void MeetingHeroesExchangeAWarMachineSlot()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var other = g.S.Heroes.First(x => x.Alive && x.Id != h.Id);
        int owner = other.Owner;
        var pos = other.Pos;
        try
        {
            other.Owner = h.Owner;
            other.Pos = h.Pos.Offset(1, 0);
            h.Ballista = true; other.Ballista = false; h.AmmoCart = true; other.AmmoCart = true;
            // 00430d10: the slot's entries are exchanged.
            Assert.True(g.Apply(new SwapWarMachinesCmd(h.Id, other.Id, "WAR_MACHINE_BALLISTA") { Player = h.Owner }).Ok);
            Assert.False(h.Ballista);
            Assert.True(other.Ballista);
            Assert.True(g.Apply(new SwapWarMachinesCmd(h.Id, other.Id, "WAR_MACHINE_AMMO_CART") { Player = h.Owner }).Ok);
            Assert.True(h.AmmoCart && other.AmmoCart);
            other.Pos = h.Pos.Offset(3, 0);
            Assert.False(g.Apply(new SwapWarMachinesCmd(h.Id, other.Id, "WAR_MACHINE_BALLISTA") { Player = h.Owner }).Ok);
        }
        finally { other.Owner = owner; other.Pos = pos; }
    }

    /// <summary>
    /// A hero meeting an allied player's hero (same team, 008e2a90 → 00a85030; CMeetHeroCmd 004307a0) gets the meeting, whose
    /// exchange commands test no owner in the exe (00431d10 / 0042ae70 / 00430d10): stacks and war machines move both
    /// ways. Ours keeps one side the commanding player's own, and another team's hero stays out of reach.
    /// </summary>
    [Fact]
    public void AnAlliedPlayersMetHeroExchangesArmyAndWarMachines()
    {
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var other = g.S.Heroes.First(x => x.Alive && x.Owner != h.Owner);
        var mine = g.S.Players.First(p => p.Index == h.Owner);
        var theirs = g.S.Players.First(p => p.Index == other.Owner);
        other.Pos = h.Pos.Offset(1, 0);
        int slot = Array.FindIndex(h.Army, s => s is { Count: > 1 });
        int free = Array.FindIndex(other.Army, s => s == null);
        Assert.True(slot >= 0 && free >= 0);
        var move = new TransferStackCmd(h.Id, -1, slot, other.Id, -1, free, 1) { Player = h.Owner };
        // other team: refused
        theirs.Team = mine.Team + 1;
        Assert.False(g.Apply(move).Ok);
        // same team: one creature to the ally and back, and a war machine slot exchanged
        theirs.Team = mine.Team;
        Assert.True(g.Apply(move).Ok);
        Assert.Equal(1, other.Army[free]!.Count);
        Assert.True(g.Apply(new TransferStackCmd(other.Id, -1, free, h.Id, -1, slot, 1) { Player = h.Owner }).Ok);
        Assert.Null(other.Army[free]);
        h.Ballista = true; other.Ballista = false;
        Assert.True(g.Apply(new SwapWarMachinesCmd(h.Id, other.Id, "WAR_MACHINE_BALLISTA") { Player = h.Owner }).Ok);
        Assert.True(other.Ballista && !h.Ballista);
    }

    [Fact]
    public void AnAlliedPlayersHeroIsToldOfTheCreaturesItReceives()
    {
        // 00431ab0 (TEAM_RECEIVE_CREATURES) from CSplitStackCmd / CSwapCreaturesCmd / CJoinCreaturesCmd: giver → receiver,
        // the moved count; not between one player's own heroes, not for a plain transfer into an empty slot.
        var g = f.NewGame("A2M1");
        var h = MyHero(g);
        var other = g.S.Heroes.First(x => x.Alive && x.Owner != h.Owner);
        g.S.Players.First(p => p.Index == other.Owner).Team = g.S.Players.First(p => p.Index == h.Owner).Team;
        other.Pos = h.Pos.Offset(1, 0);
        int slot = Array.FindIndex(h.Army, s => s is { Count: > 2 });
        int free = Array.FindIndex(other.Army, s => s == null);
        Assert.True(slot >= 0 && free >= 0);
        var creature = h.Army[slot]!.Creature;
        var r = g.Apply(new TransferStackCmd(h.Id, -1, slot, other.Id, -1, free, 2) { Player = h.Owner, Split = true });
        Assert.True(r.Ok);
        Assert.Equal(new TeamCreaturesReceived(other.Id, h.Id, creature, 2), r.Events.OfType<TeamCreaturesReceived>().Single());
        // the join: the ally's 2 back onto the stack they came from
        r = g.Apply(new TransferStackCmd(other.Id, -1, free, h.Id, -1, slot, 2) { Player = h.Owner });
        Assert.True(r.Ok);
        Assert.Equal(new TeamCreaturesReceived(h.Id, other.Id, creature, 2), r.Events.OfType<TeamCreaturesReceived>().Single());
        // a plain transfer into an empty slot (CTransferCreaturesCmd): none
        int myFree = Array.FindIndex(h.Army, s => s == null);
        int theirs = Array.FindIndex(other.Army, s => s is { Count: > 0 });
        if (myFree >= 0 && theirs >= 0 && other.Army.Count(s => s is { Count: > 0 }) > 1)
        {
            r = g.Apply(new TransferStackCmd(other.Id, -1, theirs, h.Id, -1, myFree, other.Army[theirs]!.Count) { Player = h.Owner });
            Assert.True(r.Ok);
            Assert.Empty(r.Events.OfType<TeamCreaturesReceived>());
        }
        // a swap: the dragged stack's move is told
        r = g.Apply(new SwapStacksCmd(h.Id, -1, slot, other.Id, -1, free) { Player = h.Owner });
        Assert.True(r.Ok);
        Assert.Equal(h.Id, r.Events.OfType<TeamCreaturesReceived>().Single().FromHero);
        // 00430d10: a war machine dragged to an ally who has none is told, without an amount (Count 0); not the reverse
        h.Ballista = true; other.Ballista = false;
        r = g.Apply(new SwapWarMachinesCmd(h.Id, other.Id, "WAR_MACHINE_BALLISTA") { Player = h.Owner });
        Assert.True(r.Ok);
        Assert.Equal(new TeamCreaturesReceived(other.Id, h.Id, "WAR_MACHINE_BALLISTA", 0), r.Events.OfType<TeamCreaturesReceived>().Single());
        r = g.Apply(new SwapWarMachinesCmd(h.Id, other.Id, "WAR_MACHINE_BALLISTA") { Player = h.Owner });
        Assert.True(r.Ok && other.Ballista == false && h.Ballista);
        Assert.Empty(r.Events.OfType<TeamCreaturesReceived>());
    }
}
