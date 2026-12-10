using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Tests;

/// <summary>
/// The identity of an adventure stack object (<see cref="Stack.Id"/>: the exe's world id, stack +8, registry 00450480
/// from the constructor 004bd2f0) through the army operations: which keep the object and which make a new one.
/// </summary>
[Collection("adv")]
public class StackIdentityTests(Fixture f)
{
    static (Engine.Adventure G, HeroState H, TownState T) HeroAtTown(Fixture f)
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        h.Pos = g.EntranceOf(t);
        Array.Fill(h.Army, null);
        Array.Fill(t.Garrison, null);
        return (g, h, t);
    }

    static void Ok(Engine.Adventure g, AdvCommand cmd)
    {
        var r = g.Apply(cmd with { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
    }

    /// <summary>Numbers the stacks the test put into the army, as the engine does after a command.</summary>
    static void Number(Engine.Adventure g, HeroState h)
    {
        foreach (var s in h.Army.Live()) if (s.Id == 0) s.Id = ++g.S.NextStackId;
    }

    [Fact]
    public void EveryArmyStackOfANewGameHasItsOwnId()
    {
        var g = f.NewGame();
        var ids = g.S.Heroes.SelectMany(h => h.Army.Live()).Concat(g.S.Towns.SelectMany(t => t.Garrison.Live())).Select(s => s.Id).ToList();
        Assert.NotEmpty(ids);
        Assert.DoesNotContain(0, ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(ids.Max(), g.S.NextStackId);
        // The numbering is part of the state: a copy and a save carry it.
        var again = AdvState.Deserialize(g.S.Serialize());
        Assert.Equal(ids, again.Heroes.SelectMany(h => h.Army.Live()).Concat(again.Towns.SelectMany(t => t.Garrison.Live())).Select(s => s.Id));
        Assert.Equal(g.S.NextStackId, again.NextStackId);
    }

    // CSwapCreaturesCmd 00431d10: the two slot pointers are exchanged (army vf 0x10).
    [Fact]
    public void ASlotExchangeKeepsTheStackObjects()
    {
        var (g, h, t) = HeroAtTown(f);
        h.Army[0] = new Stack("CREATURE_PEASANT", 10);
        h.Army[1] = new Stack("CREATURE_ARCHER", 4);
        t.Garrison[2] = new Stack("CREATURE_FOOTMAN", 3);
        Ok(g, new SwapStacksCmd(h.Id, -1, 0, h.Id, -1, 1));
        int peasants = h.Army[1]!.Id, archers = h.Army[0]!.Id, footmen = t.Garrison[2]!.Id;
        Assert.True(peasants != 0 && archers != 0 && footmen != 0);
        Ok(g, new SwapStacksCmd(h.Id, -1, 1, -1, t.Object, 2));     // hero ↔ garrison
        Assert.Equal(peasants, t.Garrison[2]!.Id);
        Assert.Equal(footmen, h.Army[1]!.Id);
        Ok(g, new SwapStacksCmd(h.Id, -1, 0, h.Id, -1, 4));         // into an empty slot
        Assert.Equal(archers, h.Army[4]!.Id);
    }

    // CJoinCreaturesCmd 00431e50 / CSplitStackCmd 00432160 on a taken slot: 004bcad0 / 004ba8f0 on the stack that is there.
    [Fact]
    public void AMergeKeepsTheReceivingStackAndDropsTheOther()
    {
        var (g, h, _) = HeroAtTown(f);
        h.Army[0] = new Stack("CREATURE_PEASANT", 10);
        h.Army[3] = new Stack("CREATURE_PEASANT", 5);
        h.Army[4] = new Stack("CREATURE_ARCHER", 5);
        Number(g, h);
        int a = h.Army[0]!.Id, b = h.Army[3]!.Id;
        Ok(g, new TransferStackCmd(h.Id, -1, 0, h.Id, -1, 3, 4));   // a part: both stay
        Assert.Equal((a, 6), (h.Army[0]!.Id, h.Army[0]!.Count));
        Assert.Equal((b, 9), (h.Army[3]!.Id, h.Army[3]!.Count));
        Ok(g, new TransferStackCmd(h.Id, -1, 0, h.Id, -1, 3, 6));   // the rest: the source is gone
        Assert.Null(h.Army[0]);
        Assert.Equal((b, 15), (h.Army[3]!.Id, h.Army[3]!.Count));
    }

    // CSplitStackCmd 00432160 into an empty slot: 00423ca0 → 004bd4d0, a new object, the whole stack included;
    // CTransferCreaturesCmd 0042ae70: a part is split off (004bd580), a whole stack is moved as it is.
    [Fact]
    public void CreaturesPutIntoAnEmptySlotAreANewStackUnlessAWholeStackIsTransferred()
    {
        var (g, h, t) = HeroAtTown(f);
        h.Army[0] = new Stack("CREATURE_PEASANT", 10);
        h.Army[1] = new Stack("CREATURE_ARCHER", 4);
        Number(g, h);
        int a = h.Army[0]!.Id, archers = h.Army[1]!.Id;
        Ok(g, new TransferStackCmd(h.Id, -1, 0, h.Id, -1, 2, 3) { Split = true });
        Assert.Equal(a, h.Army[0]!.Id);
        int part = h.Army[2]!.Id;
        Assert.True(part != 0 && part != a);
        Ok(g, new TransferStackCmd(h.Id, -1, 2, h.Id, -1, 3, 3) { Split = true });   // the split window moving all of it
        Assert.Null(h.Army[2]);
        Assert.True(h.Army[3]!.Id != part && h.Army[3]!.Id != 0);
        Ok(g, new TransferStackCmd(h.Id, -1, 1, -1, t.Object, 0, 4));                 // a whole stack handed over
        Assert.Equal(archers, t.Garrison[0]!.Id);
        Ok(g, new TransferStackCmd(-1, t.Object, 0, h.Id, -1, 1, 1));                 // a part of it handed back
        Assert.Equal(archers, t.Garrison[0]!.Id);
        Assert.True(h.Army[1]!.Id != archers && h.Army[1]!.Id != 0);
        var ids = h.Army.Live().Concat(t.Garrison.Live()).Select(s => s.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    // CUpgradeCreatureCmd 004f47e0 → 004bb660: the stack's creature (+0x1c) is rewritten in place.
    [Fact]
    public void AnUpgradeKeepsTheStackObject()
    {
        var g = f.NewGame();
        var p = g.Current;
        var town = g.S.Towns.First(x => x.Owner == p.Index);
        var basic = f.Db.Core.Creatures.Values.First(x => x.Town == town.Type && x.Tier == 1 && !x.Upgrade && x.Upgrades.Count > 0);
        foreach (var h in g.S.Heroes.Where(h => h.InTown == town.Object)) h.InTown = -1;
        Array.Fill(town.Garrison, null);
        town.Garrison[0] = new Stack(basic.Id, 7) { Id = ++g.S.NextStackId };
        int id = town.Garrison[0]!.Id;
        p.Purse = new Purse(new Resources(99, 99, 99, 99, 99, 99, 99999));
        town.Built["TB_DWELLING_1"] = 2;
        int up = basic.Upgrades.IndexOf(g.DwellingCreature(town, 1, 1)!) + 1;
        Ok(g, new UpgradeCreatureCmd(-1, town.Object, 0, up));
        Assert.NotEqual(basic.Id, town.Garrison[0]!.Creature);
        Assert.Equal(id, town.Garrison[0]!.Id);
    }

    // Hire (the give command 0042ed90: 004bd4d0, then the army's add 0045a520 → vf 0xc = 00c66f80): a stack of that
    // creature takes the recruits and stays; otherwise the new object takes a slot.
    [Fact]
    public void HiredCreaturesJoinTheStackOfTheirKindOrAreANewStack()
    {
        var g = f.NewGame();
        var t = g.S.Towns.First(x => x.Owner == g.Current.Index);
        foreach (var x in g.S.Heroes.Where(x => x.InTown == t.Object)) x.InTown = -1;
        g.Current.Purse = new Purse(new Resources(99, 99, 99, 99, 99, 99, 99999));
        t.Built["TB_DWELLING_1"] = 1;
        t.Available[0] = 20;
        Array.Fill(t.Garrison, null);
        Ok(g, new RecruitCmd(t.Object, 1, 3));
        var st = t.Garrison.Live().Single();
        int id = st.Id;
        Assert.NotEqual(0, id);
        Ok(g, new RecruitCmd(t.Object, 1, 2));
        Assert.Same(st, t.Garrison.Live().Single());
        Assert.Equal((id, 5), (st.Id, st.Count));
    }

    // The town hero command 004f58e0 → 004f4200 → 0045a2c0: each garrison stack is given to the hero's army (vf 0xc):
    // his stack of that creature takes it, any other garrison stack moves over as the object it is.
    [Fact]
    public void AHeroEnteringTheGarrisonTakesItsStackObjects()
    {
        var (g, h, t) = HeroAtTown(f);
        h.InTown = t.Object;
        h.Garrisoned = false;
        foreach (var o in g.S.Heroes.Where(o => o != h && o.InTown == t.Object)) o.InTown = -1;
        h.Army[0] = new Stack("CREATURE_PEASANT", 10) { Id = ++g.S.NextStackId };
        t.Garrison[1] = new Stack("CREATURE_PEASANT", 5) { Id = ++g.S.NextStackId };
        t.Garrison[4] = new Stack("CREATURE_ARCHER", 3) { Id = ++g.S.NextStackId };
        int own = h.Army[0]!.Id, archers = t.Garrison[4]!.Id;
        Ok(g, new GarrisonHeroCmd(t.Object, h.Id, true));
        Assert.Equal(0, t.Garrison.StackCount());
        Assert.Equal((own, 15), (h.Army[0]!.Id, h.Army[0]!.Count));
        Assert.Equal(archers, h.Army.Live().Single(s => s.Creature == "CREATURE_ARCHER").Id);
    }

    // CDismissCreatureCmd 00427c40: the stack leaves the army; the others are untouched.
    [Fact]
    public void ADismissedStackLeavesTheOthersAlone()
    {
        var (g, h, _) = HeroAtTown(f);
        h.Army[0] = new Stack("CREATURE_PEASANT", 10);
        h.Army[2] = new Stack("CREATURE_ARCHER", 4);
        Number(g, h);
        int archers = h.Army[2]!.Id;
        Ok(g, new DismissCreatureCmd(h.Id, -1, 0));
        Assert.Null(h.Army[0]);
        Assert.Equal(archers, h.Army[2]!.Id);
    }

    (Engine.Adventure G, HeroState Att, HeroState Def) Battle()
    {
        var g = f.NewGame();
        var att = g.S.Heroes.First(h => h.Alive && h.Owner == g.Current.Index);
        var def = g.S.Heroes.First(h => h.Alive && h.Owner != g.Current.Index && h.Owner >= 0);
        Array.Fill(att.Army, null);
        Array.Fill(def.Army, null);
        att.Army[0] = new Stack("CREATURE_PEASANT", 30) { Id = ++g.S.NextStackId };
        att.Army[2] = new Stack("CREATURE_ARCHER", 12) { Id = ++g.S.NextStackId };
        att.Army[5] = new Stack("CREATURE_PEASANT", 8) { Id = ++g.S.NextStackId };
        def.Army[1] = new Stack("CREATURE_FOOTMAN", 9) { Id = ++g.S.NextStackId };
        Pend(g, att, def);
        return (g, att, def);
    }

    static void Pend(Engine.Adventure g, HeroState att, HeroState def) => g.S.Battle = new PendingBattle
    {
        AttackerHero = att.Id, DefenderHero = def.Id, DefenderObject = -1, Where = def.Pos,
        DefenderArmy = def.Army.Live().Select(s => s.Snapshot()).ToList(),
    };

    // The finish 004dc920: a stack whose combat stack is gone leaves the army (0045a250 → army vf 0x14), the others
    // lose their casualties (004bad00); every stack keeps its slot and its object.
    [Fact]
    public void BattleLossesAreTakenFromEachStackObjectInItsSlot()
    {
        var (g, att, def) = Battle();
        int a = att.Army[0]!.Id, b = att.Army[2]!.Id, c = att.Army[5]!.Id;
        // The second stack of the creature carries a creature artifact: it stays on that stack object.
        var worn = new MicroArtifact();
        att.Army[5]!.Artifact = worn;
        var outcome = new ArmyOutcome { Stacks = { new StackOutcome(a, "CREATURE_PEASANT", 0), new StackOutcome(b, "CREATURE_ARCHER", 7), new StackOutcome(c, "CREATURE_PEASANT", 8) } };
        Ok(g, new ResolveBattleCmd(0, new() { new ArmySlot("CREATURE_ARCHER", 7), new ArmySlot("CREATURE_PEASANT", 8) }, new())
        { AttackerOutcome = outcome, DefenderOutcome = new ArmyOutcome { Stacks = { new StackOutcome(def.Army[1]!.Id, "CREATURE_FOOTMAN", 0) } } });
        Assert.Null(att.Army[0]);
        Assert.Equal((b, 7), (att.Army[2]!.Id, att.Army[2]!.Count));
        Assert.Equal((c, 8), (att.Army[5]!.Id, att.Army[5]!.Count));
        Assert.Same(worn, att.Army[5]!.Artifact);
        Assert.Equal(2, att.Army.StackCount());
    }

    // A result reported per creature only: the stacks of a creature keep the survivors in slot order, in place.
    [Fact]
    public void SurvivorsReportedPerCreatureStayInTheirStacks()
    {
        var (g, att, _) = Battle();
        int a = att.Army[0]!.Id, b = att.Army[2]!.Id;
        Ok(g, new ResolveBattleCmd(0, new() { new ArmySlot("CREATURE_PEASANT", 20), new ArmySlot("CREATURE_ARCHER", 12) }, new()));
        Assert.Equal((a, 20), (att.Army[0]!.Id, att.Army[0]!.Count));
        Assert.Equal((b, 12), (att.Army[2]!.Id, att.Army[2]!.Count));
        Assert.Null(att.Army[5]);
    }

    // The tactics command (vtable 00e18234, execute 004e1880): a stack split off in tactics (a placement record
    // without a stack, 004dbd70) becomes a new stack in the army's first empty slot; a stack merged away leaves it.
    [Fact]
    public void StacksSplitAndMergedInTacticsStaySoInTheArmy()
    {
        var (g, att, _) = Battle();
        int a = att.Army[0]!.Id, b = att.Army[2]!.Id, c = att.Army[5]!.Id;
        var state = g.CreatePendingBattle(5);
        var battle = new H5.Combat.Battle(g.Core, state);
        battle.Begin();
        var units = battle.TacticsStacks(0).ToList();
        Assert.Equal(new[] { a, b, c }, units.Select(u => u.ArmyStackId));
        Assert.True(battle.Apply(new SplitStackCmd(units[1].Id, 5) { Side = 0 }).Ok);            // 5 archers split off
        Assert.True(battle.Apply(new SplitStackCmd(units[2].Id, 8, units[0].Id) { Side = 0 }).Ok); // the 8 peasants join the 30
        var outcome = TacticsArrangement.Outcome(state, 0);
        Assert.Equal(new[] { (a, 38), (b, 7), (0, 5) }, outcome.Stacks.Select(s => (s.StackId, s.Count)));
        Ok(g, new ResolveBattleCmd(0, TacticsArrangement.Survivors(state, 0), new()) { AttackerOutcome = outcome });
        Assert.Equal((a, 38), (att.Army[0]!.Id, att.Army[0]!.Count));
        Assert.Equal((b, 7), (att.Army[2]!.Id, att.Army[2]!.Count));
        Assert.Null(att.Army[5]);
        Assert.Equal(("CREATURE_ARCHER", 5), (att.Army[1]!.Creature, att.Army[1]!.Count));        // the first empty slot
        Assert.True(att.Army[1]!.Id != 0 && att.Army[1]!.Id != b);
    }
}
