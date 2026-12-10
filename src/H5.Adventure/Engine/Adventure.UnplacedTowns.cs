using H5.Core.Data;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// Towns of a player that are on no floor (<see cref="AdvState.UnplacedTowns"/>): the town SiegeTown builds from an
/// AdvMapTown record (CAttackVirtualHeroExCmd 00433a30 → 0041f6f0). What the exe does with one:
/// <list type="bullet">
/// <item>Its init (0041aa40 → 00cd79d0) hands it to its owner (player vf 0xcc = 004feea0, a counted reference in the
/// list +0x98); a capture (00cd5400) takes it from the old owner (vf 0xd0 = 004fdea0) and gives it to the new one.
/// The command's own reference is dropped when the attack returns, so the town lives exactly as long as a player
/// lists it.</item>
/// <item>Everything that reads the player's town list (vf 0xc4 = 004fb7c0) sees it: the adventure interface's town
/// selection by index (006044d0, the town buttons), the player's building counters (004fcc70), the tavern test of a
/// retreat (004d9e20), the marketplace count (004fbd80), the objective tests (00b41510, 00b43220).</item>
/// <item>The map-object path 0041aad0 (floor vf 0xc = 009990d0, world vf 0x40 / vf 0x140 → vf 0x18 / vf 0x54 = 00995420)
/// is not run for it: it is in no floor's object, income (vf 0x28), daily (vf 0x2c) or weekly (vf 0x30) list, not in
/// the names table and not in the world's town list (+0x74). So it yields no income (0098ef10), gets no weekly update
/// (growth, rumour, weekly resource: 00993bf0 / 00993cd0) and its build counter is never raised again (the new day
/// 009949d0 calls vf 0x70 = 00cce2b0 on world +0x74 only): one building can be bought, with the counter the init set
/// (00cd6460), and no more after it.</item>
/// <item>Its position is the record's own (AdvMapTown Pos, floor from 0041f6f0's vf 0x28(record +0x54)); selecting it
/// centres the camera there (00595360: the object's vf 0xac floor and vf 0xa0 position, no test that it is placed).</item>
/// <item>A tavern hire there seats the hero like anywhere (004f4200); a visitor is put on the map by 008e3900 at the
/// town's entrance (<see cref="TownState.Entrance"/>, town vf 0xc4 = 00ccf590), with no test of the cell: outside the
/// map for C6M5's records.</item>
/// </list>
/// Town Portal's search walks the list too (00ccf6e0, <see cref="PortalTown"/>), to the town's entrance.
/// GAP (not traced, so not built): what the map does with a hero outside its cells, caravans to such a town, the computer player's use of it (its phases walk vf 0xc4 too).
/// </summary>
public sealed partial class Adventure
{
    readonly Dictionary<int, MapObject> _unplacedObjects = new();

    /// <summary>
    /// The player's town list (player vf 0xc4, +0x98): his starting towns in map order, then the towns that joined him
    /// (00cd5400 → vf 0xcc = 004feea0 appends) in the order they did (<see cref="TownState.Joined"/>) — map and unplaced
    /// towns alike.
    /// </summary>
    public IEnumerable<TownState> TownsOf(int player)
    {
        var mine = S.Towns.Where(t => t.Owner == player);
        if (S.UnplacedTowns != null) mine = mine.Concat(S.UnplacedTowns.Where(t => t.Owner == player));
        return S.TownJoins == 0 ? mine : mine.OrderBy(t => t.Joined);   // OrderBy is stable: map order among equals
    }

    /// <summary>The town joins a new owner's list at its end (00cd5400: vf 0xd0 on the old owner, vf 0xcc on the new).</summary>
    void JoinTownList(TownState t) => t.Joined = ++S.TownJoins;

    /// <summary>
    /// The map object of a town. An unplaced town has none on the map: it gets a stand-in built from the town itself
    /// (its position, type and owner; no cells), so code that reads a town's object has one to read.
    /// </summary>
    public MapObject TownObject(TownState t) => O(t.Object);

    MapObject UnplacedObject(int key)
    {
        var t = S.Town(key) ?? throw new KeyNotFoundException($"no unplaced town {key}");
        if (!_unplacedObjects.TryGetValue(key, out var o))
            _unplacedObjects[key] = o = new MapObject { Index = key, Kind = ObjectKind.Town };
        o.Pos = t.Pos; o.RawX = t.Pos.X; o.RawY = t.Pos.Y; o.Owner = t.Owner; o.TownType = t.Type; o.Specialization = t.Specialization;
        return o;
    }

    /// <summary>
    /// The end of a battle for a record town: it stays with the player who owns it now (00433a30 drops only the
    /// command's reference). It goes back to the record's own position; its garrison is what the battle left.
    /// </summary>
    void KeepVirtualTown(PendingBattle pb, TownState t)
    {
        if (t.Owner < 0 || PlayerByIndex(t.Owner) is not { Alive: true }) return;   // 00cd79d0: only a town with a player is listed
        var list = S.UnplacedTowns ??= new();
        t.Object = Math.Min(-1, list.Count == 0 ? -1 : list.Min(x => x.Object)) - 1;
        t.Record = pb.VirtualTownRecord;
        // The town joined its owner's list when the battle built it (00cd79d0 → vf 0xcc), unless the capture re-joined it.
        if (t.Joined == 0) JoinTownList(t);
        if (pb.VirtualTownPos is { } pos) t.Pos = pos;
        list.Add(t);
    }

    /// <summary>
    /// The garrison hero of a record town that held it after the battle: he stays in its garrison slot, a hero of the
    /// town's owner (his name, pool and list entries were made by the town's init, 0041aa40 → 009aae90). He is in no
    /// tavern pool any more, as a hero the map placed (map start).
    /// </summary>
    void KeepVirtualHero(HeroState h, TownState t)
    {
        h.InTown = t.Object;
        h.Garrisoned = true;
        h.Pos = EntranceOf(t);
        S.Heroes.Add(h);
        S.HeroPool.Remove(h.DefId);
        foreach (var other in S.Players) for (int i = 0; i < other.Tavern.Length; i++) if (other.Tavern[i] == h.DefId) other.Tavern[i] = null;
        EnsureStackIds();
    }

    /// <summary>
    /// Dev set-ups and tests: a town on no floor for <paramref name="owner"/>, built as SiegeTown's record town is (the
    /// factory's town init on a record holding these buildings) and listed as after its capture.
    /// </summary>
    public TownState DevUnplacedTown(int owner, string type, Tile pos, IEnumerable<TownBuildingInit>? buildings = null, string record = "dev")
    {
        var o = new MapObject { Index = -1, Kind = ObjectKind.Town, Pos = pos, TownType = type, Owner = owner };
        var t = InitTown(o, type, owner, null, buildings ?? Array.Empty<TownBuildingInit>(), Array.Empty<ArmySlot>());
        KeepVirtualTown(new PendingBattle { VirtualTownRecord = record, VirtualTownPos = pos }, t);
        EnsureStackIds();
        return t;
    }

    /// <summary>A player who is out releases his unplaced towns (vf 0xd0): nothing else holds them.</summary>
    void ReleaseUnplacedTowns(int player)
    {
        if (S.UnplacedTowns == null) return;
        foreach (var t in S.UnplacedTowns.Where(t => t.Owner == player)) _unplacedObjects.Remove(t.Object);
        S.UnplacedTowns.RemoveAll(t => t.Owner == player);
        if (S.UnplacedTowns.Count == 0) S.UnplacedTowns = null;
    }
}
