using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

public sealed partial class Adventure
{
    /// <summary>
    /// The AllowQuickCombat field of a placed object (AdvMapHero +0x130, AdvMapMonster +0xdc, AdvMapTown +0x12d,
    /// AdvMapGarrison +0xa9; readers 00a0c660 / 00a0c810 / 00a0a490 / 00a09960). An object without the element counts
    /// as allowing it (the hero constructors 00b58c4b / 00b590bf start with 1).
    /// </summary>
    static bool AllowsQuickCombat(MapObject? o) =>
        o == null || !o.Props.TryGetValue("AllowQuickCombat", out var v) || !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A hero's AllowQuickCombat (hero vf 0x2e0 = 00b5ab50, hero +0x249): 1 from the constructors, the map record's
    /// value for a placed hero (the set-up 0041cdaa calls the setter vf 0x2e4 with record +0x130).
    /// </summary>
    public bool HeroAllowsQuickCombat(HeroState h) =>
        AllowsQuickCombat(Map.Objects.Find(o => o.Kind == ObjectKind.Hero && o.Hero?.Shared?.Id == h.DefId));

    bool TownAllowsQuickCombat(TownState t)
    {
        // Town vf 0x104, then its two heroes (vf 0x18(1) / vf 0x18(0)).
        if (!AllowsQuickCombat(Map.Objects.Find(o => o.Index == t.Object))) return false;
        foreach (var h in S.Heroes) if (h.Alive && h.InTown == t.Object && !HeroAllowsQuickCombat(h)) return false;
        return true;
    }

    /// <summary>
    /// 00c1ef30(hero, target, world): may the pending fight be resolved as a quick combat — asked by the fight commands
    /// 00433440 (hero against a hero, town, monster, garrison, caravan), 00432fe0 (a building's guards, no target) and
    /// 004331c0 (the Sphinx); when it fails the command clears the loader's quick flag (00854390), as the virtual town
    /// attack 00433a30 always does. <paramref name="option"/> is the game's quick combat option (world vf 0x14 → +0x1d,
    /// the local option 010d6a84 outside a network game). The attacker must allow it (hero vf 0x2e0); then the target:
    /// a hero — his flag and, inside a town (vf 0x54), the town's (vf 0x104) and its heroes'; a town — its flag and its
    /// heroes'; a monster (vf 8 → vf 0x18) or a garrison (vf 0x50 → slot 1) — its own flag. Last, exactly one of the
    /// two sides' players must be human (player vf 0x190, 004fb8c0): two humans fight it out, as do two computers.
    /// <paramref name="isHuman"/>: the session's own human test (default: the state's player flag).
    /// Not ported: the target's vf 0x74 object (the monster's +0xfc, null from its constructors; when it answers the
    /// attacker's player (vf 0x18) and its vf 0x48(player, 1) is non-zero the quick combat is refused).
    /// </summary>
    public bool QuickCombatAllowed(PendingBattle pb, bool option, Func<int, bool>? isHuman = null)
    {
        if (!option || pb.VirtualTown != null) return false;
        var att = S.Hero(pb.AttackerHero);
        if (att == null || !HeroAllowsQuickCombat(att)) return false;
        int defender = -1;
        if (pb.DefenderCaravan >= 0) defender = pb.DefenderCaravanOwner;
        else if (pb.MirrorOfAttacker) { }
        else if (pb.DefenderHero >= 0 && S.Hero(pb.DefenderHero) is { } dh)
        {
            if (!HeroAllowsQuickCombat(dh)) return false;
            if (dh.InTown != -1 && S.Town(dh.InTown) is { } ht && !TownAllowsQuickCombat(ht)) return false;
            defender = dh.Owner;
        }
        else if (pb.DefenderObject >= 0)
        {
            if (S.Town(pb.DefenderObject) is { } t)
            {
                if (!TownAllowsQuickCombat(t)) return false;
                defender = t.Owner;
            }
            else
            {
                var o = Map.Objects.Find(x => x.Index == pb.DefenderObject);
                if (o is { Kind: ObjectKind.Monster or ObjectKind.Garrison } && !AllowsQuickCombat(o)) return false;
                defender = S.Objects.TryGetValue(pb.DefenderObject, out var os) ? os.Owner : -1;
            }
        }
        isHuman ??= p => PlayerByIndex(p)?.Human == true;
        bool a = isHuman(att.Owner), d = defender >= 0 && isHuman(defender);
        return a != d;
    }

    /// <summary>AdvMapGarrison CollectableArmy (record +0xa8 → garrison +0x12c; the constructor 00ca55c0 starts with 1).</summary>
    static bool MapArmyCollectable(MapObject o) =>
        !o.Props.TryGetValue("CollectableArmy", out var v) || !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The garrison's army holder vf 0x24 (vtable 00e93064 slot 9 = 00ca45d0): may this hero take the garrison's troops —
    /// the CollectableArmy flag (the map's, or set by a capture, 00ca4480) and the hero's player is the garrison's owner.
    /// When it fails the garrison screen (NUI::CGarrison, constructor 006d38b0) lists the stacks the garrison holds as it
    /// opens (screen +0x1f0); its drag filter (the interface at screen +0x17c, vtable 00e35bd0) then refuses to pick
    /// up a listed stack (slot 2 = 006d36b0) and to drop a stack of another creature on one (slot 1 = 006d36f0; the same
    /// creature goes on to the common drop 0064b770 and merges). Only a garrison has this test.
    /// </summary>
    public bool GarrisonArmyCollectable(int obj, HeroState h)
    {
        var o = Map.Objects.Find(x => x.Index == obj);
        if (o is not { Kind: ObjectKind.Garrison }) return true;
        var os = S.Obj(obj);
        return (MapArmyCollectable(o) || os.ArmyCollectable) && h.Owner == os.Owner;
    }
}
