using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>Caravans end to end (H5_Game.exe 00428f20 / 0042c630 / 0042cb30 / 004291d0 / 00ce4de0 / 00ce4d40 / 00433440).</summary>
[Collection("adv")]
public class CaravanTests(Fixture f)
{
    /// <summary>A2M1 with the current player's town and an owned map dwelling that has a caravan route to it.</summary>
    static (Engine.Adventure g, TownState town, MapObject dwelling) Setup(Fixture f)
    {
        var g = f.NewGame("A2M1");
        var town = g.S.Towns.First(t => t.Owner == g.Current.Index);
        foreach (var o in g.Map.Objects.Where(o => o.Kind == ObjectKind.Dwelling && o.ActiveTiles.Any() && o.Pos.Floor == town.Pos.Floor))
        {
            var os = g.S.Obj(o.Index);
            int owner = os.Owner;
            os.Owner = town.Owner;
            if (g.CaravanSources(town).Any(s => s.Object == o.Index) && g.CaravanStartTiles(o.Index).Count > 0)
            {
                for (int i = 0; i < os.Available.Length; i++) os.Available[i] = 10;
                g.Current.Purse = new Purse(new Resources(999, 999, 999, 999, 999, 999, 9999999));
                return (g, town, o);
            }
            os.Owner = owner;
        }
        throw new InvalidOperationException("no dwelling with a caravan route on A2M1");
    }

    static string FirstCreature(Engine.Adventure g, MapObject d) => d.Shared.DwellingCreatures[g.DwellingRows(d.Index)[0]];

    static void NextDay(Engine.Adventure g)
    {
        int day = g.S.Day;
        for (int i = 0; i < 20 && g.S.Day == day; i++)
        {
            var r = g.Apply(new EndTurnCmd { Player = g.Current.Index });
            Assert.True(r.Ok, r.Error);
        }
    }

    [Fact]
    public void PurchaseClampsToThePoolPaysAndMakesOneCaravanBesideTheSource()
    {
        var (g, town, d) = Setup(f);
        var creature = FirstCreature(g, d);
        var os = g.S.Obj(d.Index);
        int row = g.DwellingRows(d.Index)[0];
        int gold = g.Current.Purse[Purse.Gold];
        // 00428f20: the count is clamped to the pool (vf 0xc); cost × count is paid (vf 0xe0).
        var r = g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 50) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(0, os.Available[row]);
        // The payment is skipped for the first-level dwelling types (00428f20 [ESP+0x13] <- 009a5870).
        Assert.Equal(g.CaravanPurchaseFree(d.Index) ? gold : gold - 10 * g.Core.Creatures[creature].Cost.Gold, g.Current.Purse[Purse.Gold]);
        var c = Assert.Single(g.S.Caravans);
        // 00ce5f40 → 00cec660: the first free neighbour of the source's entrance tiles; destination = the town's entrance.
        Assert.Contains(d.ActiveTiles, e => Math.Max(Math.Abs(e.X - c.Pos.X), Math.Abs(e.Y - c.Pos.Y)) == 1);
        Assert.Equal(g.EntranceOf(town), c.Dest);
        Assert.Contains(c.Army, s => s is { Count: 10 } && s.Creature == creature);
        Assert.True(c.DaysLeft >= 1);                                           // 00ce4d40
        // An empty pool refuses; a second purchase from a refilled pool joins the same caravan (00ce4270 → 00ce4450).
        Assert.False(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 1) { Player = g.Current.Index }).Ok);
        os.Available[row] = 3;
        Assert.True(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 2) { Player = g.Current.Index }).Ok);
        Assert.Single(g.S.Caravans);
        Assert.Contains(c.Army, s => s is { Count: 12 } && s.Creature == creature);
    }

    [Fact]
    public void ScriptCaravansMayShareAName()
    {
        // 005e32c0 refuses only an empty name and a player outside 1..8; CCreateCustomCaravanCmd (00429250) checks the
        // player, the tile and the destination — not the name.
        var (g, town, d) = Setup(f);
        var tiles = g.CaravanStartTiles(d.Index);
        Assert.True(tiles.Count > 0);
        var a = g.CreateScriptCaravan("twin", town.Owner, tiles[0], town.Pos);
        Assert.NotNull(a);
        var free = g.Map.Objects.Where(o => o.ActiveTiles.Any()).SelectMany(o => o.ActiveTiles).First(t => t != tiles[0] && g.CaravanAt(t) == null);
        var b = g.CreateScriptCaravan("twin", town.Owner, free, town.Pos);
        Assert.NotNull(b);
        Assert.Equal(2, g.S.Caravans.Count(c => c.Name == "twin"));
    }

    [Fact]
    public void AnEliminatedPlayersCaravansLeaveTheMap()
    {
        // Player vf 0x7c = 004fef30: the world caravan list (+0x174, vf 0x90) entries whose owner (vf 0x24) is the player
        // are removed (world vf 0xec = 00993f90).
        var (g, town, d) = Setup(f);
        var tiles = g.CaravanStartTiles(d.Index);
        Assert.True(tiles.Count > 0);
        var c = g.CreateScriptCaravan("doomed", town.Owner, tiles[0], town.Pos);
        Assert.NotNull(c);
        g.ScriptEliminate(town.Owner);
        Assert.DoesNotContain(g.S.Caravans, x => x.Id == c!.Id);
    }

    [Fact]
    public void PurchaseNeedsTheSourceOwnerAndMoney()
    {
        var (g, town, d) = Setup(f);
        var creature = FirstCreature(g, d);
        g.Current.Purse = new Purse();
        Assert.Equal(g.CaravanPurchaseFree(d.Index), g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 1) { Player = g.Current.Index }).Ok);
        g.S.Caravans.Clear();
        g.Current.Purse = new Purse(new Resources(999, 999, 999, 999, 999, 999, 9999999));
        g.S.Obj(d.Index).Owner = -1;
        Assert.False(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 1) { Player = g.Current.Index }).Ok);
    }

    [Fact]
    public void CaravanWalksDailyAndDeliversIntoTheTown()
    {
        var (g, town, d) = Setup(f);
        var creature = FirstCreature(g, d);
        Assert.True(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 4) { Player = g.Current.Index }).Ok);
        var c = g.S.Caravans[0];
        foreach (var h in g.S.Heroes.Where(h => h.InTown == town.Object)) h.InTown = -1;
        for (int i = 0; i < Army.Slots; i++) town.Garrison[i] = null;
        var loaded = c.Army.Live().Single();
        Assert.NotEqual(0, loaded.Id);
        int days = c.DaysLeft;
        var start = c.Pos;
        NextDay(g);
        if (g.S.Caravans.Contains(c))
        {
            Assert.NotEqual(start, c.Pos);                                      // 00ce4de0 walked
            Assert.True(c.DaysLeft < days || c.DaysLeft == -1);
        }
        for (int i = 0; i < 40 && g.S.Caravans.Contains(c); i++) NextDay(g);
        // Arrival (00ce4de0 → 0045add0 / 0045a2c0): the army joins the town's garrison.
        Assert.DoesNotContain(c, g.S.Caravans);
        Assert.Contains(town.Garrison, s => s is { Count: 4 } && s.Creature == creature);
        Assert.Contains(town.Garrison, s => ReferenceEquals(s, loaded));        // the stack object itself (vf 0xc), its id kept
    }

    [Fact]
    public void EnemyHeroAttacksTheCaravanArmy()
    {
        var (g, town, d) = Setup(f);
        var creature = FirstCreature(g, d);
        Assert.True(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 3) { Player = g.Current.Index }).Ok);
        var c = g.S.Caravans[0];
        var enemy = g.S.Heroes.First(h => h.Alive && h.Owner != c.Owner && !g.S.Players.First(p => p.Index == h.Owner).Team.Equals(g.S.Players.First(p => p.Index == c.Owner).Team));
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == enemy.Owner);
        var nb = new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) }.Select(o => c.Pos.Offset(o.Item1, o.Item2))
            .First(t => g.Map.Floor(t.Floor) is { } fl && fl.InBounds(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !fl.IsWater(t.X, t.Y) && !g.ObjectsAtTile(t).Any() && g.HeroAtTile(t) == null);
        enemy.Pos = nb; enemy.InTown = -1; enemy.InBoat = false;
        enemy.MovePoints = enemy.MaxMovePoints = 2000;
        var r = g.Apply(new MoveHeroCmd(enemy.Id, c.Pos) { Player = enemy.Owner });
        Assert.True(r.Ok, r.Error);
        // 00433440 → CCombatHeroVsCaravanArenaAndOpponentsLoader (00436570): the caravan's army defends.
        Assert.Contains(r.Events, e => e is BattleRequested br && br.DefenderArmy.Any(s => s.Creature == creature && s.Count == 3));
        Assert.Equal(c.Id, g.S.Battle!.DefenderCaravan);
        r = g.Apply(new ResolveBattleCmd(0, enemy.Army.ToSlots(), new List<ArmySlot>()) { Player = enemy.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.DoesNotContain(c, g.S.Caravans);
    }

    [Fact]
    public void ACaravanThatWinsItsFightKeepsItsStackObjects()
    {
        var (g, town, d) = Setup(f);
        var creature = FirstCreature(g, d);
        Assert.True(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 3) { Player = g.Current.Index }).Ok);
        var c = g.S.Caravans[0];
        var stack = c.Army.Live().Single();
        int id = stack.Id;
        Assert.NotEqual(0, id);
        var enemy = g.S.Heroes.First(h => h.Alive && h.Owner != c.Owner && !g.S.Players.First(p => p.Index == h.Owner).Team.Equals(g.S.Players.First(p => p.Index == c.Owner).Team));
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == enemy.Owner);
        var nb = new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) }.Select(o => c.Pos.Offset(o.Item1, o.Item2))
            .First(t => g.Map.Floor(t.Floor) is { } fl && fl.InBounds(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !fl.IsWater(t.X, t.Y) && !g.ObjectsAtTile(t).Any() && g.HeroAtTile(t) == null);
        enemy.Pos = nb; enemy.InTown = -1; enemy.InBoat = false;
        enemy.MovePoints = enemy.MaxMovePoints = 2000;
        var r = g.Apply(new MoveHeroCmd(enemy.Id, c.Pos) { Player = enemy.Owner });
        Assert.True(r.Ok, r.Error);
        // The defending records name the caravan's stack objects (the generic fight 00433440 → 00432d30).
        Assert.Contains(r.Events, e => e is BattleRequested br && br.DefenderArmy.Any(s => s.Creature == creature && s.Count == 3));
        r = g.Apply(new ResolveBattleCmd(1, new List<ArmySlot>(), new List<ArmySlot> { new(creature, 2) }) { Player = enemy.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(c, g.S.Caravans);
        // 004dc920 lowers the stack's count (004bad00): the object and its id stay.
        Assert.Same(stack, c.Army.Live().Single());
        Assert.Equal(2, stack.Count);
        Assert.Equal(id, stack.Id);
    }

    [Fact]
    public void OwnerMeetsAndExchangesWithItsCaravanAndDismissIsTheOwners()
    {
        var (g, town, d) = Setup(f);
        var creature = FirstCreature(g, d);
        Assert.True(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 2) { Player = g.Current.Index }).Ok);
        var c = g.S.Caravans[0];
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == c.Owner);
        var nb = new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) }.Select(o => c.Pos.Offset(o.Item1, o.Item2))
            .First(t => g.Map.Floor(t.Floor) is { } fl && fl.InBounds(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !fl.IsWater(t.X, t.Y) && !g.ObjectsAtTile(t).Any() && g.HeroAtTile(t) == null);
        h.Pos = nb; h.InTown = -1; h.InBoat = false; h.MovePoints = 2000;
        int step = g.StepCost(h, nb, c.Pos);
        var r = g.Apply(new MoveHeroCmd(h.Id, c.Pos) { Player = h.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is ObjectVisited { What: var w } && w == $"caravan:{c.Id}");   // 0042f870
        // 00c27d20 → −1 for a caravan: stop count 0, the route's last node is walked (paid) before the meeting.
        Assert.Equal(c.Pos, h.Pos);
        Assert.Equal(2000 - step, h.MovePoints);
        int slot = Array.FindIndex(c.Army, s => s is { Count: > 0 });
        int free = Array.FindIndex(h.Army, s => s is not { Count: > 0 });
        Assert.True(free >= 0);
        r = g.Apply(new TransferStackCmd(-1, -1, slot, h.Id, -1, free, 1) { Player = h.Owner, FromCaravan = c.Id });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(c.Army, s => s is { Count: 1 });
        // 004291d0: dismissing removes it; another player may not.
        int other = g.S.Players.First(p => p.Index != c.Owner).Index;
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == other);
        Assert.False(g.Apply(new DismissCaravanCmd(c.Id) { Player = other }).Ok);
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == c.Owner);
        Assert.True(g.Apply(new DismissCaravanCmd(c.Id) { Player = c.Owner }).Ok);
        Assert.Empty(g.S.Caravans);
    }

    [Fact]
    public void FortOpensForACaravanHeadingToTheTown()
    {
        // 0061a390: the world's caravan list (vf 0x90) holds one of the owner's caravans whose destination is the town.
        var (g, town, d) = Setup(f);
        Assert.True(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, FirstCreature(g, d), 1) { Player = g.Current.Index }).Ok);
        for (int tier = 1; tier <= 7; tier++) town.Built[$"TB_DWELLING_{tier}"] = 0;
        foreach (var (idx, os) in g.S.Objects) Array.Fill(os.Available, 0);
        foreach (var t in g.S.Towns) Array.Fill(t.Available, 0);
        Assert.True(g.CanEnterFort(town));
        g.S.Caravans.Clear();
        // 0061a390 / 00ce43a0: an owned dwelling the caravans reach has generator entries even with an empty pool.
        Assert.True(g.CanEnterFort(town));
        g.S.Obj(d.Index).Owner = -1;
        Assert.False(g.CanEnterFort(town));
    }

    [Fact]
    public void MoveToCaravanTakesTheWholeStackIntoANewCaravanOnly()
    {
        var (g, town, d) = Setup(f);
        var other = g.S.Towns.First(t => t != town && t.Owner != town.Owner && g.CaravanStartTiles(t.Object).Count > 0);
        other.Owner = town.Owner;
        foreach (var h in g.S.Heroes.Where(h => h.InTown == other.Object)) { h.InTown = -1; h.Garrisoned = false; }
        Array.Fill(other.Garrison, null);
        other.Garrison[0] = new Stack("CREATURE_PEASANT", 5);
        other.Garrison[3] = new Stack("CREATURE_ARCHER", 2);
        // 0042c630: the whole stack goes into a new caravan (00ce64a0 = 1 → 00ce5b30).
        var r = g.Apply(new MoveToCaravanCmd(other.Object, town.Object, 0, 5) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Null(other.Garrison[0]);
        Assert.Contains(g.S.Caravans.Single().Army, s => s is { Count: 5, Creature: "CREATURE_PEASANT" });
        // A caravan from that town to that destination is already there: 00ce64a0 = 0 fails the command (0042c7b8).
        Assert.False(g.Apply(new MoveToCaravanCmd(other.Object, town.Object, 3, 2) { Player = g.Current.Index }).Ok);
        // CArmy vf 0 (00412bd0) is always true: the last stack may go too.
        g.S.Caravans.Clear();
        r = g.Apply(new MoveToCaravanCmd(other.Object, town.Object, 3, 2) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.All(other.Garrison, s => Assert.Null(s));
    }

    [Fact]
    public void FirstLevelDwellingsSellToCaravansForFree()
    {
        // 009a5870: SAdvMapDwellingShared Type 0x40 0x49 0x4c 0x53 0x55 0x58 0x6f 0x7b (enum 00ad0650).
        var g = f.NewGame("A2M1");
        foreach (var o in g.Map.Objects.Where(o => o.Kind == ObjectKind.Dwelling))
            Assert.Equal(o.Shared.Type is "BUILDING_PEASANT_HUT" or "BUILDING_IMP_CRUCIBLE" or "BUILDING_GRAVEYARD" or "BUILDING_FAIRIE_TREE"
                or "BUILDING_WORKSHOP" or "BUILDING_BATTLE_ACADEMY" or "BUILDING_FORTRESS_DEFENDERS" or "BUILDING_STRONGHOLD_GOBLINS",
                g.CaravanPurchaseFree(o.Index));
        Assert.False(g.CaravanPurchaseFree(g.S.Towns[0].Object));
    }

    [Fact]
    public void CaravansWalkWhenTheirOwnerGetsTheTurnAndEmptyOnesAreRemovedThen()
    {
        var (g, town, d) = Setup(f);
        Assert.True(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, FirstCreature(g, d), 1) { Player = g.Current.Index }).Ok);
        var c = g.S.Caravans[0];
        int owner = c.Owner;
        var start = c.Pos;
        // 00998060 → 00995f40(player): a turn handed to another player does not move this caravan.
        var r = g.Apply(new EndTurnCmd { Player = owner });
        Assert.True(r.Ok, r.Error);
        if (g.Current.Index != owner)
        {
            Assert.Equal(start, c.Pos);
            Assert.DoesNotContain(r.Events, e => e is CaravanMoved);
        }
        // An emptied caravan stays until its owner's next turn hand-over (vf 0x2c → world vf 0xec).
        Array.Fill(c.Army, null);
        Assert.Contains(c, g.S.Caravans);
        if (g.Current.Index == owner) Assert.True(g.Apply(new EndTurnCmd { Player = owner }).Ok);
        for (int i = 0; i < 40 && g.Current.Index != owner; i++)
        {
            Assert.Contains(c, g.S.Caravans);
            Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        }
        Assert.Equal(owner, g.Current.Index);
        Assert.DoesNotContain(c, g.S.Caravans);
    }

    [Fact]
    public void MeetSwapsDifferentStacksWithTheCaravan()
    {
        var (g, town, d) = Setup(f);
        var creature = FirstCreature(g, d);
        Assert.True(g.Apply(new BuyToCaravanCmd(d.Index, town.Object, creature, 2) { Player = g.Current.Index }).Ok);
        var c = g.S.Caravans[0];
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == c.Owner);
        h.Pos = c.Pos.Offset(1, 0); h.InTown = -1;
        Array.Fill(h.Army, null);
        var others = g.Core.Creatures.Keys.Where(k => k != creature && k.StartsWith("CREATURE_")).Take(2).ToArray();
        h.Army[0] = new Stack(others[0], 3);
        h.Army[1] = new Stack(others[1], 4);
        int slot = Array.FindIndex(c.Army, s => s is { Count: > 0 });
        // Different creatures exchange places (SwapStacksCmd with the caravan as one army).
        var r = g.Apply(new SwapStacksCmd(h.Id, -1, 0, -1, -1, slot) { Player = h.Owner, ToCaravan = c.Id });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(creature, h.Army[0]!.Creature);
        Assert.Equal(others[0], c.Army[slot]!.Creature);
        Assert.Contains(r.Events, e => e is CaravanChanged cc && cc.CaravanId == c.Id);
        // Into an empty caravan slot; another player's caravan is refused.
        int free = Array.FindIndex(c.Army, s => s is not { Count: > 0 });
        Assert.True(g.Apply(new SwapStacksCmd(h.Id, -1, 1, -1, -1, free) { Player = h.Owner, ToCaravan = c.Id }).Ok);
        Assert.Equal(2, c.Army.Count(s => s is { Count: > 0 }));
        c.Owner = g.S.Players.First(p => p.Index != h.Owner).Index;
        Assert.False(g.Apply(new SwapStacksCmd(h.Id, -1, 0, -1, -1, free) { Player = h.Owner, ToCaravan = c.Id }).Ok);
    }

    [Fact]
    public void RouteStepsArePricedWithTheCaravanSpeedAsTheMovementLeft()
    {
        // 00ce49b0 / 00ce6110: 00ca9c50(race 0) settings, left = 00ce38c0 speed − node cost (00c08890 → 00c07f80).
        var (g, town, d) = Setup(f);
        var r = g.CaravanRoute(town.Owner, g.EntranceOf(town), d.ActiveTiles.First());
        Assert.NotNull(r);
        var (path, cost) = r.Value;
        int speed = g.CaravanSpeed();
        var s = new MoveCostSettings(false, false, Engine.Adventure.NativeGround(""), 0);
        for (int i = 1; i < path.Count; i++)
        {
            var fl = g.Map.Floor(path[i].Floor)!;
            Assert.Equal(fl.Width * fl.Height, fl.Ground.Length);
            int k = path[i].Y * fl.Width + path[i].X;
            int step = Engine.Adventure.ExeStepCost(fl.Ground[k], fl.Road[k], path[i - 1].X != path[i].X && path[i - 1].Y != path[i].Y, speed - cost[i - 1], s, 0);
            Assert.Equal(cost[i - 1] + step, cost[i]);
        }
        // The sources' days come from the flood out of the town (00ce6110), i.e. this direction.
        var src = g.CaravanSources(town).First(x => x.Object == d.Index);
        Assert.Equal(g.CaravanDays(cost[^1]), src.Days);
    }
    [Fact]
    public void HoverTooltipShowsTheArmyExactlyToTheOwnerOrAScoutingHero()
    {
        // 00ce5d80: an SAdvMineTooltip record — the shared's name and description, the owner, the army with exact counts
        // (00b496d0 mode 0) for the caravan's owner or a selected hero with Scouting (vf 0x174(0x14)), rough otherwise.
        var (g, town, d) = Setup(f);
        string cr = FirstCreature(g, d);
        var bought = g.Apply(new BuyToCaravanCmd(d.Index, town.Object, cr, 3) { Player = g.Current.Index });
        Assert.True(bought.Ok, bought.Error);
        var c = g.S.Caravans.Single();
        var mine = g.CaravanTooltip(c.Owner, null, c);
        Assert.Equal(ObjTooltipKind.Mine, mine.Kind);
        Assert.EndsWith("Caravan_Name.txt", mine.NameRef);
        Assert.EndsWith("Caravan_Description.txt", mine.DescRef);
        Assert.Equal(c.Owner, mine.Owner);
        Assert.Equal(ArmyDetail.Exact, mine.Detail);
        Assert.Equal((cr, 3), (mine.Army!.Single().Creature, mine.Army!.Single().Count));
        Assert.Null(mine.Danger);
        var other = g.S.Players.First(p => p.Index != c.Owner);
        var scout = g.S.Heroes.First(h => h.Alive && h.Owner == other.Index);
        scout.Perks.Remove("HERO_SKILL_SCOUTING");
        Assert.Equal(ArmyDetail.Rough, g.CaravanTooltip(other.Index, scout, c).Detail);
        scout.Perks.Add("HERO_SKILL_SCOUTING");
        Assert.Equal(ArmyDetail.Exact, g.CaravanTooltip(other.Index, scout, c).Detail);
    }
}

/// <summary>Abandoned mine resource (H5_Game.exe visit 008b5a80 at the first capture; income 008b54a0).</summary>
[Collection("adv")]
public class AbandonedMineTests(Fixture f)
{
    [Fact]
    public void CaptureGarrisonsTheMineWithANewGuardVariant()
    {
        // 008b59d0 (the owner setter of vtable 00e50df4) → 008b5840: a GuardsVariants entry drawn by weight goes into the army.
        foreach (var id in new[] { "A1M2", "A1M5", "A2M11", "A1L1", "A2M1" })
        {
            if (!f.HasMap(id)) continue;
            var g = f.NewGame(id);
            var mine = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.AbandonedMine && o.ActiveTiles.Any());
            if (mine == null) continue;
            if (!mine.Shared.GuardVariants.Any(v => v.Chance > 0 && v.Guards.Count > 0))
            {
                // MMH55's abandoned mines carry no GuardsVariants: give this one a copy with two.
                var old = mine.Shared;
                mine.Shared = new SharedDef { Type = old.Type, Messages = old.Messages, Active = old.Active, Blocked = old.Blocked, Passable = old.Passable, Path = old.Path };
                mine.Shared.GuardVariants.Add((3, new List<ArmySlot> { new("CREATURE_PEASANT", 20) }));
                mine.Shared.GuardVariants.Add((1, new List<ArmySlot> { new("CREATURE_ARCHER", 10), new("CREATURE_FOOTMAN", 5) }));
            }
            var os = g.S.Obj(mine.Index);
            os.Guards.Clear();
            var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
            h.Pos = mine.ActiveTiles.First();
            Assert.True(g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Ok);
            Assert.Equal(h.Owner, os.Owner);
            var army = os.Army.Live().Select(s => (s.Creature, s.Count)).ToList();
            Assert.Contains(mine.Shared.GuardVariants, v => v.Chance > 0
                && v.Guards.Where(gd => gd.Count > 0).Select(gd => (gd.Creature, gd.Count)).SequenceEqual(army));
            return;
        }
        Assert.Fail("no abandoned mine with guard variants on the test maps");
    }

    [Fact]
    public void CaptureDrawsAResourceFromTheMapWeightsAndItPaysDaily()
    {
        Assert.Equal((2, 1), Engine.Adventure.AbandonedMineYield(2));
        Assert.Equal((6, 1000), Engine.Adventure.AbandonedMineYield(6));
        Assert.Equal((-1, 0), Engine.Adventure.AbandonedMineYield(0));
        foreach (var id in new[] { "A1M2", "A1M5", "A2M11", "A1L1" })
        {
            if (!f.HasMap(id)) continue;
            var g = f.NewGame(id);
            var mine = g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.AbandonedMine && o.AbanMineWeights is { Length: >= 7 } w && w.Take(7).Sum() > 0);
            if (mine == null) continue;
            var os = g.S.Obj(mine.Index);
            os.Guards.Clear();
            var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
            h.Pos = mine.ActiveTiles.First();
            Assert.True(g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Ok);
            Assert.Equal(h.Owner, os.Owner);
            Assert.InRange(os.ResourceKind, 0, 6);
            Assert.True(mine.AbanMineWeights![os.ResourceKind] != 0);    // only a listed resource is drawn
            // 008b5a80: no listed resource → gold; a mine that has its resource keeps it at a later capture.
            var saved = mine.AbanMineWeights;
            try
            {
                mine.AbanMineWeights = new int[7];
                os.Owner = -1; os.ResourceKind = -1;
                Assert.True(g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Ok);
                Assert.Equal(6, os.ResourceKind);
                mine.AbanMineWeights = new[] { 0, 0, 1, 0, 0, 0, 0 };
                os.Owner = -1;
                Assert.True(g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Ok);
                Assert.Equal(6, os.ResourceKind);
                // An ally's mine is left as it is (00a85030 in 008b5a80).
                var ally = g.S.Players.First(p => p.Index != h.Owner);
                ally.Team = g.S.Players.First(p => p.Index == h.Owner).Team;
                os.Owner = ally.Index;
                Assert.True(g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Ok);
                Assert.Equal(ally.Index, os.Owner);
            }
            finally { mine.AbanMineWeights = saved; }
            return;
        }
        Assert.Fail("no abandoned mine with resource weights on the test maps");
    }
}

/// <summary>The AI's caravan phase (H5_Game.exe 0086a350, phase 14 of the CPlayerAI state machine).</summary>
[Collection("adv")]
public class CaravanAiTests(Fixture f)
{
    [Fact]
    public void AiBuysTheDwellingStockByCaravanWithinTheBudgetLeftAfterTheDemand()
    {
        var g = f.NewGame("A2M1");
        var town = g.S.Towns.First(t => t.Owner == g.Current.Index);
        MapObject? d = null;
        foreach (var o in g.Map.Objects.Where(o => o.Kind == H5.Adventure.Map.ObjectKind.Dwelling && o.ActiveTiles.Any() && o.Pos.Floor == town.Pos.Floor))
        {
            var os0 = g.S.Obj(o.Index);
            int was = os0.Owner;
            os0.Owner = town.Owner;
            if (!g.CaravanPurchaseFree(o.Index) && g.CaravanSources(town).Any(s => s.Object == o.Index) && g.CaravanStartTiles(o.Index).Count > 0) { d = o; break; }
            os0.Owner = was;
        }
        Assert.NotNull(d);
        var os = g.S.Obj(d.Index);
        int row = g.DwellingRows(d.Index)[0];
        var creature = d.Shared.DwellingCreatures[row];
        var unit = g.Core.Creatures[creature].Cost;
        Array.Fill(os.Available, 0);
        os.Available[row] = 10;
        // The budget: purse − AiDemand (CPlayerAIInformation +8), clamped; it covers 3 of the 10 → floor(ratio) = 3.
        var purse = new Resources(unit.Wood * 3, unit.Ore * 3, unit.Mercury * 3, unit.Crystal * 3, unit.Sulfur * 3, unit.Gem * 3, unit.Gold * 3 + 500);
        g.Current.Purse = new Purse(purse);
        g.Current.AiDemand = new[] { 0, 0, 0, 0, 0, 0, 500 };
        new H5.Adventure.AI.OriginalAdventureAI().CaravanPurchases(g, g.Current.Index);
        var c = Assert.Single(g.S.Caravans);
        Assert.Contains(c.Army, s => s is { Count: 3 } && s.Creature == creature);
        Assert.Equal(7, os.Available[row]);
        Assert.Equal(500, g.Current.Purse[Purse.Gold]);
    }
}
