using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

// Town/hero screen operations: swapping whole army slots, moving a hero between a town's
// visiting and garrison rows, and moving artifacts between worn slots, backpack and heroes.
public sealed partial class Adventure
{
    /// <summary>Worn-slot capacity per artifact slot type (Artifacts.xdb Slot); FINGER takes two rings.</summary>
    public static int SlotCapacity(string slot) => slot switch
    {
        "FINGER" => 2,
        "INVENTORY" or "" => 0,
        _ => 1,
    };

    /// <summary>A town dwelling tier's weekly growth (for the fort screen's plates).</summary>
    public int WeeklyGrowthOf(TownState t, int tier) => WeeklyGrowth(t, tier);

    /// <summary>
    /// A hero whose army / war machines / artifacts an exchange command may touch: the current player's, or an allied
    /// player's met hero. The exe's meeting opens for a hero of the same team (008e2a90: 00a85030 compares the players'
    /// teams; CMeetHeroCmd 004307a0 → CCreateHeroMeetScreen) and its exchange commands test no owner at all (CSwapCreaturesCmd
    /// 00431d10, CTransferCreaturesCmd 0042ae70, CSplitStackCmd 00432160, CJoinCreaturesCmd 00431e50, CSwapWarMachinesCmd
    /// 00430d10); ours still needs one of the two sides to be the commanding player's own (<see cref="OwnSide"/>).
    /// The allied player's notice is <see cref="TeamCreatures"/> (00431ab0).
    /// </summary>
    bool ExchangeHero(HeroState h) => h.Owner == Current.Index || Allied(h.Owner, Current.Index);

    /// <summary>
    /// 00431ab0 (giver hero in EAX, receiver hero in EBX, the moved stack): when both are heroes and their players (vf 0)
    /// differ, the receiver's player gets RPGRoot TEAM_RECEIVE_CREATURES (creature, amount = the stack's count (+0x20),
    /// hero = the receiver's name (vf 0x268), meet_hero = the giver's, player = the giver's player 004fdb60(…, 1)),
    /// tooltip _TT, the creature's icon (004bcca0(…, 2)), kind 7 (009c8990 → 00a7d560). Called by CSwapCreaturesCmd
    /// 00431d10 (the dragged stack, +0x20 → +0x24, after both armies pass vf 0), CJoinCreaturesCmd 00431e50 (the merged
    /// stack, its count unchanged by 004bcad0) and CSplitStackCmd 00432160 (the new stack of the moved count, either
    /// direction); not by CTransferCreaturesCmd 0042ae70.
    /// </summary>
    void TeamCreatures(int fromHero, int toHero, string creature, int count)
    {
        if (count <= 0 || S.Hero(fromHero) is not { } giver || S.Hero(toHero) is not { } receiver || giver.Owner == receiver.Owner) return;
        Emit(new TeamCreaturesReceived(receiver.Id, giver.Id, creature, count));
    }

    /// <summary>The command's army at this side is not an allied player's hero (a town, caravan or building is own-only).</summary>
    bool OwnSide(int hero) => hero < 0 || S.Hero(hero)?.Owner == Current.Index;

    /// <summary>The side is an allied player's hero (<see cref="SwapStacksCmd.ByAi"/>).</summary>
    bool AlliedSide(int hero) => hero >= 0 && S.Hero(hero) is { } h && Allied(h.Owner, Current.Index);

    Stack?[]? ArmyAt(int hero, int town, out Tile? where, int caravan = -1)
    {
        where = null;
        if (caravan >= 0) { if (Caravan(caravan) is { } car && car.Owner == Current.Index) { where = car.Pos; return car.Army; } return null; }
        if (hero >= 0 && S.Hero(hero) is { } h && ExchangeHero(h)) { where = h.Pos; return h.Army; }
        if (town != -1 && S.Town(town) is { } t && t.Owner == Current.Index) { where = EntranceOf(t); return t.Garrison; }
        return BuildingArmy(town, out where);
    }

    /// <summary>The army left in an own flagged building (garrison screen), met at the entrance the hero stands on.</summary>
    Stack?[]? BuildingArmy(int obj, out Tile? where)
    {
        where = null;
        if (obj < 0 || obj >= Map.Objects.Count || S.Town(obj) != null || !IsArmyHolder(O(obj))) return null;
        var os = S.Obj(obj);
        if (os.Owner != Current.Index) return null;
        var o = O(obj);
        var hero = S.Heroes.FirstOrDefault(h => h.Alive && h.Owner == Current.Index && o.ActiveTiles.Contains(h.Pos));
        where = hero?.Pos ?? o.ActiveTiles.FirstOrDefault(o.Pos);
        return os.Army;
    }

    string? DoSwap(SwapStacksCmd c)
    {
        var from = ArmyAt(c.FromHero, c.FromTown, out var wFrom, c.FromCaravan);
        var to = ArmyAt(c.ToHero, c.ToTown, out var wTo, c.ToCaravan);
        if (from == null || to == null || !OwnSide(c.FromHero) && !OwnSide(c.ToHero) && !(c.ByAi && AlliedSide(c.FromHero) && AlliedSide(c.ToHero))) return "invalid armies";
        if (wFrom is { } a && wTo is { } b && Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) > 1) return "armies are not together";
        if (c.FromSlot is < 0 or >= Army.Slots || c.ToSlot is < 0 or >= Army.Slots) return "invalid slot";
        if (ReferenceEquals(from, to) && c.FromSlot == c.ToSlot) return "same slot";
        var x = from[c.FromSlot];
        var y = to[c.ToSlot];
        if (x is not { Count: > 0 } && y is not { Count: > 0 }) return "both slots are empty";
        // CSwapCreaturesCmd (execute 00431d10) only exchanges the two slots, the same creature included (the screens send
        // the merge command 0061f970 for a drop on the same creature, ArmySplit.Drop); both armies' validity test (vf 0)
        // then reverts the exchange: a hero must keep at least one stack.
        if (!ReferenceEquals(from, to))
        {
            if (c.FromHero >= 0 && y is not { Count: > 0 } && from.StackCount() == 1) return "a hero cannot be left without troops";
            if (c.ToHero >= 0 && x is not { Count: > 0 } && to.StackCount() == 1) return "a hero cannot be left without troops";
        }
        from[c.FromSlot] = y is { Count: > 0 } ? y : null;
        to[c.ToSlot] = x is { Count: > 0 } ? x : null;
        Emit(new ArmyChanged(c.FromHero, c.FromTown));
        if (!ReferenceEquals(from, to)) Emit(new ArmyChanged(c.ToHero, c.ToTown));
        if (x is { Count: > 0 }) TeamCreatures(c.FromHero, c.ToHero, x.Creature, x.Count);
        foreach (int id in new[] { c.FromCaravan, c.ToCaravan })
            if (Caravan(id) is { } car) Emit(new CaravanChanged(car.Id));
        return null;
    }

    /// <summary>
    /// The town hero command (constructor 00435cc0, execute 004f58e0; the town screen's input_swap_heroes 00619790 sends
    /// it with the force flag +0x14 clear): the visiting hero (town vf 0x18(0)) goes into the garrison through 004f4200,
    /// which merges the town's garrison army (town vf 0x2c) into the hero's (hero vf 0x48): fit test 0045add0 (a stack
    /// whose creature the hero has needs nothing, any other a free slot), on failure the hero's own duplicate stacks are
    /// combined (0045a900, kept even when the second test fails) and the test repeated; still failing → refused (the
    /// screen shows T_NOT_ENOUGH_ROOM); else 0045a2c0 moves every garrison stack into the hero. A hero already holding
    /// the garrison (vf 0x18(1)) comes out as the visitor (town vf 0x14(hero, 0)). Leaving the garrison with no
    /// visiting hero is the same command with an empty visiting slot.
    /// </summary>
    string? DoGarrison(GarrisonHeroCmd c)
    {
        var t = S.Town(c.TownObject);
        var h = S.Hero(c.HeroId);
        if (t == null || t.Owner != Current.Index || h == null || h.Owner != Current.Index || h.InTown != t.Object) return "hero must be in your town";
        if (c.Garrison == h.Garrisoned) return null;
        if (c.Garrison)
        {
            var holder = S.Heroes.FirstOrDefault(x => x.Alive && x != h && x.InTown == t.Object && x.Garrisoned);
            if (!GarrisonFits(h.Army, t.Garrison))
            {
                CombineDuplicateStacks(h);
                if (!GarrisonFits(h.Army, t.Garrison)) return "not enough room";
            }
            MoveGarrisonIntoHero(h, t.Garrison);
            h.Garrisoned = true;
            if (holder != null)
            {
                holder.Garrisoned = false;
                Emit(new ArmyChanged(holder.Id, t.Object));
            }
        }
        else
        {
            if (S.Heroes.Any(x => x.Alive && x != h && x.InTown == t.Object && !x.Garrisoned)) return "a hero is already visiting";
            h.Garrisoned = false;
        }
        Emit(new ArmyChanged(h.Id, t.Object));
        return null;
    }

    /// <summary>0045add0: every stack of <paramref name="incoming"/> joins a stack of its creature or takes a free slot.</summary>
    internal static bool GarrisonFits(Stack?[] army, Stack?[] incoming)
    {
        var have = new HashSet<string>(army.Live().Select(s => s.Creature));
        int free = army.Count(s => s is not { Count: > 0 });
        foreach (var s in incoming.Live())
        {
            if (have.Contains(s.Creature)) continue;
            if (free < 1) return false;
            free--;
            have.Add(s.Creature);
        }
        return true;
    }

    /// <summary>
    /// 0045a900 (the hero in EDX): for each stack (first to last), later stacks of the same creature are merged into it,
    /// last first, through 004bcad0 with the hero — so a merged stack's creature artifact replaces the kept stack's, whose
    /// own goes to the hero's bag when he is an Academy hero (00b4eb50: hero vf 0x254 == 5) or is lost.
    /// </summary>
    internal void CombineDuplicateStacks(HeroState h)
    {
        var army = h.Army;
        for (int i = 0; i < army.Length; i++)
        {
            if (army[i] is not { Count: > 0 } a) continue;
            for (int j = army.Length - 1; j > i; j--)
                if (army[j] is { Count: > 0 } b && b.Creature == a.Creature) { a.Count += b.Count; MergeMicroArtifact(b, a, h, null); army[j] = null; }
        }
    }

    /// <summary>
    /// 0045a2c0: every garrison stack, in slot order, is given to the hero's army (its vf 0xc(stack, −1) = 00b56fc0): a
    /// stack of that creature (0045b170) takes it through 004bcad0 with the hero (counts added; the incoming creature
    /// artifact replaces the hero stack's, whose own goes to the bag of an Academy hero or is lost); otherwise the stack
    /// object itself — artifact included — takes the first free slot (0045a290 → 0063ee50); then it leaves the garrison.
    /// </summary>
    void MoveGarrisonIntoHero(HeroState h, Stack?[] garrison)
    {
        for (int i = 0; i < garrison.Length; i++)
        {
            if (garrison[i] is not { Count: > 0 } s) continue;
            var dst = h.Army.FirstOrDefault(x => x is { Count: > 0 } && x.Creature == s.Creature);
            if (dst != null) { dst.Count += s.Count; MergeMicroArtifact(s, dst, h, null); }
            else
            {
                int free = Array.FindIndex(h.Army, x => x is not { Count: > 0 });
                if (free < 0) continue;
                h.Army[free] = s;
            }
            garrison[i] = null;
        }
    }

    /// <summary>
    /// CSwapWarMachinesCmd (vtable 00e0da24, execute 00430d10): heroes +0xc / +0x10 and a war machine slot 0..3; the two
    /// heroes' entries of that slot (hero vfunc 100) are exchanged — so a machine only one of them has changes hands.
    /// The cmd's +0xc is the dragged-from hero, +0x10 the target (006c64b0 → ctor 006cc250). Then, when +0x10 had no machine
    /// there (006cbbf0 on its old entry) and +0xc had one and their players (vf 0) differ, +0x10's player gets
    /// TEAM_RECEIVE_CREATURES (_TT, kind 7, icon 004bcca0(machine, 2)) with creature = the machine's name, hero = +0x10's
    /// name, meet_hero = +0xc's, player = +0xc's player — no amount value (unlike 00431ab0).
    /// </summary>
    string? DoSwapWarMachines(SwapWarMachinesCmd c)
    {
        var a = S.Hero(c.HeroId);
        var b = S.Hero(c.OtherHero);
        if (a == null || b == null || a == b || !a.Alive || !b.Alive || !ExchangeHero(a) || !ExchangeHero(b) || !OwnSide(a.Id) && !OwnSide(b.Id)) return "not your heroes";
        if (Math.Max(Math.Abs(a.Pos.X - b.Pos.X), Math.Abs(a.Pos.Y - b.Pos.Y)) > 1) return "heroes are not together";
        bool aHad = c.Machine switch { "WAR_MACHINE_BALLISTA" => a.Ballista, "WAR_MACHINE_FIRST_AID_TENT" => a.FirstAidTent, "WAR_MACHINE_AMMO_CART" => a.AmmoCart, _ => false };
        bool bHad = c.Machine switch { "WAR_MACHINE_BALLISTA" => b.Ballista, "WAR_MACHINE_FIRST_AID_TENT" => b.FirstAidTent, "WAR_MACHINE_AMMO_CART" => b.AmmoCart, _ => false };
        switch (c.Machine)
        {
            case "WAR_MACHINE_BALLISTA": (a.Ballista, b.Ballista) = (b.Ballista, a.Ballista); break;
            case "WAR_MACHINE_FIRST_AID_TENT": (a.FirstAidTent, b.FirstAidTent) = (b.FirstAidTent, a.FirstAidTent); break;
            case "WAR_MACHINE_AMMO_CART": (a.AmmoCart, b.AmmoCart) = (b.AmmoCart, a.AmmoCart); break;
            default: return "not a war machine slot";
        }
        Emit(new ArmyChanged(a.Id, -1));
        Emit(new ArmyChanged(b.Id, -1));
        // 00430d10: the notice; Count 0 = no amount value.
        if (aHad && !bHad && a.Owner != b.Owner) Emit(new TeamCreaturesReceived(b.Id, a.Id, c.Machine, 0));
        return null;
    }

    string? DoMoveArtifact(MoveArtifactCmd c)
    {
        var h = S.Hero(c.HeroId);
        var target = S.Hero(c.ToHero);
        if (h == null || h.Owner != Current.Index || target == null || !ExchangeHero(target)) return "not your hero";
        if (h != target && Math.Max(Math.Abs(h.Pos.X - target.Pos.X), Math.Abs(h.Pos.Y - target.Pos.Y)) > 1) return "heroes are not together";
        if (!(c.FromBackpack ? h.Backpack : h.Artifacts).Contains(c.Artifact)) return "hero does not carry that artifact";
        if (!c.ToBackpack)
        {
            if (h == target && !c.FromBackpack) return "already worn";
            if (!Core.Artifacts.TryGetValue(c.Artifact, out var def)) return "unknown artifact";
            int cap = SlotCapacity(def.Slot);
            if (cap == 0) return "this artifact cannot be worn";
            int used = target.Artifacts.Count(a => Core.Artifacts.TryGetValue(a, out var d) && d.Slot == def.Slot);
            if (used >= cap) return "that slot is occupied";
        }
        else if (h == target && c.FromBackpack) return "already in the backpack";
        if (c.FromBackpack) BagRemove(h, c.Artifact); else h.Artifacts.Remove(c.Artifact);
        if (c.ToBackpack) BagAdd(target, c.Artifact); else target.Artifacts.Add(c.Artifact);
        MoveInstance(h, c.Artifact, !c.FromBackpack, target, !c.ToBackpack);
        Emit(new ArmyChanged(h.Id, -1));
        if (target != h) Emit(new ArmyChanged(target.Id, -1));
        return null;
    }
}
