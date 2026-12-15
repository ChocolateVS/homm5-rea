using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>
/// Tavern rumours: CRerollRumourCmd 004f4750 (price RPGStats +0x54 = RumorCost), the generator CRumours slot 7
/// 008e85b0 (candidates, plain weights, pick, duplicate test 008ea5d0), the last events (slots 2..6), the town's
/// weekly rumour 00cd2720 and the map start 0041ecd0 / 008e7cc0. Also the town hire status (004f4570).
/// </summary>
[Collection("adv")]
public class TavernRumourTests(Fixture f)
{
    (Engine.Adventure G, TownState T) Town(int gold)
    {
        var g = f.NewGame();
        var t = g.S.Towns.First(x => x.Owner == g.Current.Index);
        t.Built["TB_TAVERN"] = 1;
        t.Rumours.Clear();   // the map start's rumour (see EveryTownStartsWithOneRumour)
        g.Current.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, gold));
        return (g, t);
    }

    /// <summary>One player in play and no grail / map artifacts / statistics leader: only what the test adds.</summary>
    static void Isolate(Engine.Adventure g)
    {
        foreach (var p in g.S.Players.Skip(1)) p.Alive = false;
        g.S.Grail = null;
        foreach (var o in g.Map.Objects.Where(o => o.Kind == ObjectKind.Artifact || Engine.Adventure.RumourNotablePlace(o))) g.S.Obj(o.Index).Removed = true;
        g.S.Rumours = new RumoursState();
    }

    [Fact]
    public void RumourCostIsDefaultStatsRumorCost()
    {
        var (g, _) = Town(0);
        Assert.Equal(100, g.RumourCost);
        Assert.NotEmpty(f.Db.CommonRumours);
        Assert.Equal("Text/Game/Rumours/Formats/CommonRumour.txt", f.Db.RumourFormat("RUMOUR_FORMAT_PLAINTEXT").TrimStart('/'));
    }

    [Fact]
    public void MapStartFillsThePlainListWithTheCommonSetThenTheMapRumours()
    {
        var g = f.NewGame();
        Assert.Equal(f.Db.CommonRumours.Count + g.Map.Rumours.Count, g.S.Rumours.Plain.Count);
        Assert.Equal(f.Db.CommonRumours[0].Text, g.S.Rumours.Plain[0].Text);
        // Only the towns' map-start rumours (at most two tries each) have been told.
        Assert.InRange(g.S.Rumours.Plain.Sum(r => r.Told), 0, 2 * g.S.Towns.Count);
        Assert.Equal(8, g.S.Rumours.Last.Length);
    }

    [Fact]
    public void BuyingPaysAndAddsOneRumour()
    {
        var (g, t) = Town(250);
        Assert.True(g.Apply(new BuyRumourCmd(t.Object) { Player = g.Current.Index }).Ok);
        Assert.Equal(150, g.Current.Purse[Purse.Gold]);
        Assert.Single(t.Rumours);
        Assert.StartsWith("Text/Game/Rumours/Formats/", t.Rumours[0].Format.TrimStart('/'));
        Assert.True(g.Apply(new BuyRumourCmd(t.Object) { Player = g.Current.Index }).Ok);
        Assert.InRange(t.Rumours.Count, 1, 2);
    }

    [Fact]
    public void NoGoldNoRumour()
    {
        var (g, t) = Town(99);
        Assert.False(g.Apply(new BuyRumourCmd(t.Object) { Player = g.Current.Index }).Ok);
        Assert.Equal(99, g.Current.Purse[Purse.Gold]);
        Assert.Empty(t.Rumours);
    }

    [Fact]
    public void PlainRumourIsToldWithThePlainFormatAndCounted()
    {
        var (g, t) = Town(0);
        Isolate(g);
        g.S.Rumours.Plain.Add(new PlainRumour { Text = "A", Weight = 100, TownType = Engine.Adventure.RumourAnyTown });
        g.GenerateRumour(t.Rumours, t.Type);
        Assert.Equal(f.Db.RumourFormat("RUMOUR_FORMAT_PLAINTEXT"), t.Rumours.Single().Format);
        Assert.Equal("A", t.Rumours[0].Text);
        Assert.Equal(0, t.Rumours[0].Player);
        Assert.Equal(1, g.S.Rumours.Plain[0].Told);
    }

    [Fact]
    public void TheSameRumourAsTheLastIsNotRepeatedButStillCounted()
    {
        // 008ea5d0 against the last entry, two tries (the pick and the next candidate); told +1 on each try.
        var (g, t) = Town(0);
        Isolate(g);
        g.S.Rumours.Plain.Add(new PlainRumour { Text = "A", Weight = 100, TownType = Engine.Adventure.RumourAnyTown });
        g.GenerateRumour(t.Rumours, t.Type);
        g.GenerateRumour(t.Rumours, t.Type);
        Assert.Single(t.Rumours);
        Assert.Equal(3, g.S.Rumours.Plain[0].Told);
    }

    [Fact]
    public void ObjectNamesAreTheBaseGettersAndATownsOwn()
    {
        var (g, t) = Town(0);
        // Town vf 0x94 (00cd2480): its own name, else the specialization's, else "Undefined".
        t.Name = "";
        string spec = g.Db.TownSpecializationName(t.Specialization);
        Assert.Equal(spec.Length > 0 ? spec : "Undefined", g.RumourObjectName(g.Map.Objects[t.Object]));
        var keep = t.Specialization;
        t.Specialization = null;
        Assert.Equal("Undefined", g.RumourObjectName(g.Map.Objects[t.Object]));
        t.Specialization = keep;
        t.Name = "Mine";
        Assert.Equal("Mine", g.RumourObjectName(g.Map.Objects[t.Object]));
        // Any other class (00ce1730): the shared's first messagesFileRef text, else nothing — never the type's id.
        foreach (var o in g.Map.Objects.Where(o => o.Kind != ObjectKind.Town).Take(200))
        {
            var href = (string?)o.Shared.Raw?.Element("messagesFileRef")?.Elements("Item").FirstOrDefault()?.Attribute("href");
            string name = g.RumourObjectName(o);
            if (string.IsNullOrEmpty(href)) Assert.Equal("", name);
            else Assert.DoesNotContain("BUILDING_", name);
        }
    }

    [Fact]
    public void PlainWeightsAreThreeTimesWeightOverToldPlusOneScaledToThreeTimesTheOthers()
    {
        var (g, t) = Town(0);
        Isolate(g);
        g.S.Rumours.Plain.Add(new PlainRumour { Text = "A", Weight = 100, TownType = Engine.Adventure.RumourAnyTown });
        g.S.Rumours.Plain.Add(new PlainRumour { Text = "B", Weight = 100, TownType = Engine.Adventure.RumourAnyTown, Told = 2 });
        g.S.Rumours.Plain.Add(new PlainRumour { Text = "C", Weight = 100, TownType = "TOWN_INFERNO" });
        // No other candidate: f = 1 → 300, 100 (C is not told in a non-Inferno tavern).
        var c = g.RumourCandidates(H5.Combat.Towns.Haven);
        Assert.Equal(new[] { 300, 100 }, c.Select(x => x.Weight));
        // Five last events (500): f = 1500 / 400 = 3.
        var e = g.S.Rumours.Last[0];
        e.Monster = "m"; e.Artifact = "a"; e.Capture = "c"; e.Purchase = "p"; e.Build = "b";
        c = g.RumourCandidates(H5.Combat.Towns.Haven);
        Assert.Equal(new[] { 100, 100, 100, 100, 100, 900, 300 }, c.Select(x => x.Weight));
        Assert.Equal(new[] { 0x18, 0x19, 0x1a, 0x1b, 0x1c, 0, 0 }, c.Select(x => x.Kind));
        Assert.Equal(3, g.RumourCandidates("TOWN_INFERNO").Count(x => x.Kind == 0));
    }

    [Fact]
    public void LastBuildAboveLevelOneIsAnUpgrade()
    {
        var (g, _) = Town(0);
        Isolate(g);
        g.S.Rumours.Last[0].Build = "Fort";
        g.S.Rumours.Last[0].BuildLevel = 1;
        Assert.Equal(f.Db.RumourFormat("RUMOUR_FORMAT_PLAYER_LAST_BUILD"), g.RumourCandidates(Engine.Adventure.RumourAnyTown).Single().Format);
        g.S.Rumours.Last[0].BuildLevel = 2;
        Assert.Equal(f.Db.RumourFormat("RUMOUR_FORMAT_PLAYER_LAST_UPGRADE"), g.RumourCandidates(Engine.Adventure.RumourAnyTown).Single().Format);
    }

    [Fact]
    public void NotablePlacesAreTheSixTracedBuildingKinds()
    {
        // 17-entry CAdvMapInteractive interface slot 8: 00a74880 (black market, hill fort, spell shop), 00b00b60
        // (plain building types 0xb / 0x1b / 0x3a), 009cecf0 (guarded building type 0x31); 00412b40 = false elsewhere.
        static MapObject B(ObjectKind k, string type) => new() { Kind = k, Shared = new SharedDef { Type = type } };
        foreach (var t in new[] { "BUILDING_BLACK_MARKET", "BUILDING_SPELL_SHOP", "BUILDING_HILL_FORT", "BUILDING_TRADING_POST", "BUILDING_CARTOGRAPHER", "BUILDING_DRAGON_UTOPIA" })
            Assert.True(Engine.Adventure.RumourNotablePlace(B(ObjectKind.Building, t)), t);
        Assert.True(Engine.Adventure.RumourNotablePlace(B(ObjectKind.HillFort, "BUILDING_HILL_FORT")));
        foreach (var t in new[] { "BUILDING_CRYPT", "BUILDING_TAVERN", "BUILDING_WITCH_HUT", "BUILDING_OBELISK", "" })
            Assert.False(Engine.Adventure.RumourNotablePlace(B(ObjectKind.Building, t)), t);
        // CAdvMapCartographer's own slot (007a61c0) is false; so are towns, mines, dwellings, monsters, treasures.
        foreach (var k in new[] { ObjectKind.Cartographer, ObjectKind.Town, ObjectKind.Mine, ObjectKind.Dwelling, ObjectKind.Monster, ObjectKind.Treasure, ObjectKind.Static })
            Assert.False(Engine.Adventure.RumourNotablePlace(B(k, "BUILDING_CARTOGRAPHER")), k.ToString());
    }

    [Fact]
    public void NotablePlacesGiveAFloorAndAGroundCandidateEach()
    {
        // 008e85b0, second floor pass: kind 5 (weight 100, only with an underground) and kind 6 (ground format) per place.
        var g = f.NewGame();
        Isolate(g);
        var places = g.Map.Objects.Where(o => Engine.Adventure.RumourNotablePlace(o)).ToList();
        var cands = g.RumourCandidates(Engine.Adventure.RumourAnyTown);
        Assert.DoesNotContain(cands, c => c.Kind is 5 or 6);   // Isolate removed them
        foreach (var o in places) g.S.Obj(o.Index).Removed = false;
        cands = g.RumourCandidates(Engine.Adventure.RumourAnyTown);
        Assert.Equal(g.Map.Floor(1) != null ? places.Count : 0, cands.Count(c => c.Kind == 5));
        Assert.True(cands.Count(c => c.Kind == 6) <= places.Count);
        Assert.All(cands.Where(c => c.Kind is 5 or 6), c => { Assert.Equal(100, c.Weight); Assert.NotEqual("", c.Text); });
    }

    [Fact]
    public void AStatisticNeedsALeaderThatOvertookAnEarlierPlayer()
    {
        // 008e94e9: the flag is cleared only when a later player beats an earlier positive value.
        var g = f.NewGame();
        Isolate(g);
        foreach (var h in g.S.Heroes) h.Alive = false;
        foreach (var t in g.S.Towns) t.Owner = -1;
        foreach (var os in g.S.Objects.Values) os.Owner = -1;
        var (a, b) = (g.S.Players[0], g.S.Players[1]);
        b.Alive = true;
        a.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 200));
        b.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 100));
        Assert.DoesNotContain(g.RumourCandidates(Engine.Adventure.RumourAnyTown), c => c.Kind == 9);
        a.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 100));
        b.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 200));
        var gold = Assert.Single(g.RumourCandidates(Engine.Adventure.RumourAnyTown), c => c.Kind == 9);
        Assert.Equal(1, gold.Index);
        Assert.Equal(f.Db.RumourFormat("RUMOUR_FORMAT_PLAYER_MOST_GOLD"), gold.Format);
        var list = new List<RumourEntry>();
        g.GenerateRumour(list, Engine.Adventure.RumourAnyTown);
        Assert.Equal(b.Index + 1, list.Single().Player);
    }

    [Fact]
    public void TheBeatenMonsterIsNamedByItsStrongestStack()
    {
        // 004eed60: max of ftol(max(Power, 1) · 100) × count over the stacks with a count above 0; the first on a tie.
        var g = f.NewGame();
        var cs = f.Core.Creatures.Values.Where(c => c.Power > 1).OrderBy(c => c.Power).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        var (weak, strong) = (cs[0], cs[^1]);
        long V(H5.Core.Data.CreatureDef c, int n) => (long)(Math.Max((double)c.Power, 1.0) * 100.0) * n;
        Assert.True(V(strong, 1) > V(weak, 2));
        Assert.Equal(strong.Id, g.RumourMonsterStack(new[] { new Stack(weak.Id, 2), new Stack(strong.Id, 1) })!.Creature);
        int many = (int)(V(strong, 1) / V(weak, 1)) + 1;
        Assert.Equal(weak.Id, g.RumourMonsterStack(new[] { new Stack(strong.Id, 1), new Stack(weak.Id, many) })!.Creature);
        Assert.Equal(strong.Id, g.RumourMonsterStack(new[] { new Stack(weak.Id, 0), new Stack(strong.Id, 1) })!.Creature);
        var tie = new[] { new Stack(weak.Id, 3), new Stack(weak.Id, 3) };
        Assert.Same(tie[0], g.RumourMonsterStack(tie));
        Assert.Null(g.RumourMonsterStack(new[] { new Stack(weak.Id, 0) }));
    }

    /// <summary>
    /// 00b57360 (hero vf 0x8c) ends in the rumour writer 00b4d940, and CSwapMoveArtifactCmd (00431060) puts through
    /// it: moving an artifact on the hero makes it his player's last artifact again.
    /// </summary>
    [Fact]
    public void MovingAnArtifactRecordsItAsTheLastOne()
    {
        var (g, _) = Town(0);
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        h.Artifacts.Clear();
        foreach (var r in h.Bag) r.Clear();
        var named = f.Core.Artifacts.Values.Where(a => a.Name.Length > 0 && g.ArtifactSlotType(a.Id) is >= 1 and <= 5).ToList();
        var a = named[0];
        var b = named.First(x => x.Name != a.Name && g.ArtifactSlotType(x.Id) != g.ArtifactSlotType(a.Id));
        Engine.Adventure.BagAdd(h, a.Id);
        g.ScriptGiveArtifact(h, b.Id);
        Assert.Equal(b.Name, g.S.Rumours.Last[p.Index].Artifact);
        int row = h.Bag.FindIndex(r => r.Contains(a.Id));
        int col = h.Bag[row].IndexOf(a.Id);
        int doll = Array.IndexOf(Engine.Adventure.DollSlotTypes, g.ArtifactSlotType(a.Id));
        Assert.Null(g.DollAt(h, doll));
        Assert.True(g.Apply(new SwapMoveArtifactCmd(h.Id, h.Id, Engine.Adventure.BagSlot(row, col), doll, true) { Player = p.Index }).Ok);
        Assert.Equal(a.Id, g.DollAt(h, doll));
        Assert.Equal(a.Name, g.S.Rumours.Last[p.Index].Artifact);
    }

    [Fact]
    public void EventsAreRecordedByPlayer()
    {
        var (g, t) = Town(100000);
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var tier1 = g.DwellingCreature(t, 1, 0)!;
        t.Built["TB_DWELLING_1"] = 1;
        t.Available[0] = 5;
        Assert.True(g.Apply(new RecruitCmd(t.Object, 1, 1) { Player = p.Index }).Ok);
        Assert.Equal(f.Core.Creatures[tier1].Name, g.S.Rumours.Last[p.Index].Purchase);
        var art = f.Core.Artifacts.Keys.First(a => f.Core.Artifacts[a].Name.Length > 0);
        g.ScriptGiveArtifact(h, art);
        Assert.Equal(f.Core.Artifacts[art].Name, g.S.Rumours.Last[p.Index].Artifact);
    }

    [Fact]
    public void MapTavernListGrowsOnlyByBoughtRumoursWithTheNoTypeRumours()
    {
        var g = f.NewGame("A2M1");
        var p = g.Current;
        p.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 1000));
        var o = g.Map.Objects.First(x => x.Kind == ObjectKind.Building && H5.Adventure.Data.AdventureDb.BankFor(x.Shared.Type) == null);
        var old = o.Shared;
        try
        {
            o.Shared = new SharedDef { Type = Engine.Adventure.MapTavern, Messages = old.Messages, Active = old.Active, Blocked = old.Blocked, Passable = old.Passable, Path = old.Path };
            Isolate(g);
            g.S.Rumours.Plain.Add(new PlainRumour { Text = "Heaven only", Weight = 100, TownType = H5.Combat.Towns.Haven });
            g.S.Rumours.Plain.Add(new PlainRumour { Text = "Any", Weight = 100, TownType = Engine.Adventure.RumourAnyTown });
            Assert.True(g.Apply(new BuyRumourCmd(o.Index) { Player = p.Index }).Ok);
            Assert.Equal(900, p.Purse[Purse.Gold]);
            Assert.Equal("Any", g.S.Obj(o.Index).Rumours.Single().Text);
            Assert.Equal(0, g.S.Rumours.Plain[0].Told);
            Assert.Equal(g.S.Obj(o.Index).Rumours.Count, g.S.Clone().Obj(o.Index).Rumours.Count);
        }
        finally { o.Shared = old; }
    }

    [Fact]
    public void TheTownsListIsResetEachWeekWithOneRumour()
    {
        var (g, t) = Town(0);
        t.Rumours.Add(new RumourEntry { Format = "x", Text = "old" });
        t.Rumours.Add(new RumourEntry { Format = "x", Text = "older" });
        int day = g.S.Day;
        while (g.S.DayOfWeek != 1 || g.S.Day == day) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.Single(t.Rumours);
        Assert.NotEqual("old", t.Rumours[0].Text);
    }

    [Fact]
    public void EveryTownStartsWithOneRumour()
    {
        // 0041ecd0 → 0041a9e0: the map start runs town vf 0xf0 (00cd2720) on every town, as the new week does.
        var g = f.NewGame();
        Assert.All(g.S.Towns, t => Assert.Single(t.Rumours));
    }

    [Fact]
    public void TownHireStatusOrder()
    {
        var (g, t) = Town(0);
        t.Built["TB_TAVERN"] = 0;
        Assert.Equal(2, g.TownHireStatus(g.Current, t));
        t.Built["TB_TAVERN"] = 1;
        Assert.Equal(3, g.TownHireStatus(g.Current, t));
        g.Current.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 100000));
        foreach (var h in g.S.Heroes.Where(h => h.Pos == g.EntranceOf(t)).ToList()) h.Pos = new H5.Adventure.Map.Tile(0, 0, 0);
        Assert.Equal(0, g.TownHireStatus(g.Current, t));
    }
}
