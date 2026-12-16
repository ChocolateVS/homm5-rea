using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// What pointing at a map position means for the selected hero (the action struct H5_Game.exe fills in
/// 00600e70 → 00600060 → 005ff8f0 and turns into a cursor in 0059e1f0). Values are the exe's action codes.
/// </summary>
public enum AdvAction
{
    Move = 0, Wait = 1, Default = 3, NoPath = 4,
    /// <summary>5: visit without the boat case of 6 (005ff8f0 for a script-disabled object in DISABLED_INTERACT mode); USE cursor family.</summary>
    Interact = 5,
    Use = 6, Attack = 7, NoHero = 8, Cast = 9,
    OwnBuilding = 10, OwnTown = 11, ShipMove = 12, BoardShip = 13, UnboardShip = 14, MeetHero = 15, SelfHero = 16,
}

/// <summary>Hover/click resolution: the action, the tile the hero walks to and the route there.</summary>
/// <param name="Days">Extra days the route needs (0 = today), as 00b4f930 counts them; the cursor shows Days + 1.</param>
/// <param name="Object">Map object the action is aimed at, or -1.</param>
/// <param name="Hero">Hero the action is aimed at, or -1.</param>
public readonly record struct AdvTarget(AdvAction Action, Tile Dest, List<Tile>? Path, int Days, int Object, int Hero);

public sealed partial class Adventure
{
    /// <summary>
    /// The object under a map tile when the mouse ray hits no object model (fallback of the pick 005913b0:
    /// 00cea350 — the object standing on / entered from the tile — then 00cea010 — the object whose
    /// blocked cells cover it). Static decorations are not interactive and never returned. Heroes: see <see cref="PickAtTile"/>.
    /// </summary>
    public MapObject? ObjectAtTile(Tile t)
    {
        var (o, _) = PickAtTile(t);
        return o;
    }

    /// <summary>
    /// The tile fallback of the pick 005913b0 with heroes. 00cea350 walks the floor's object list (CAdvMapFloor +0x58,
    /// vf 0x38: every object one of whose interface casts is set — 0098c390, filled by the floor's add 009990d0 in add
    /// order; heroes are in it, their IAdvMapObject vf 0x2c being the hero cast 008e4b90) and returns the first visible
    /// one that stands on the tile or has it among its active cells (00cea190); only when none does, 00cea010 gives the
    /// object whose blocked cells cover the tile. The list order between map objects and heroes is not traced: map
    /// objects (in map order) are taken before heroes.
    /// </summary>
    public (MapObject? Object, HeroState? Hero) PickAtTile(Tile t)
    {
        MapObject? blocked = null;
        foreach (var o in Map.Objects)
        {
            if (o.Kind is ObjectKind.Static or ObjectKind.Hero || o.Pos.Floor != t.Floor) continue;
            if (S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
            if (o.Pos == t || o.ActiveTiles.Contains(t)) return (o, null);
            if (blocked == null && o.BlockedTiles.Contains(t)) blocked = o;
        }
        if (S.Heroes.Find(x => x.Alive && !x.Garrisoned && x.Pos == t) is { } hero) return (null, hero);
        return (blocked, null);
    }

    /// <summary>
    /// <see cref="Target(int, HeroState?, Tile, MapObject?, HeroState?)"/> with an object pick only: no object picked
    /// means the tile fallback (<see cref="PickAtTile"/>, heroes included).
    /// </summary>
    public AdvTarget Target(int player, HeroState? hero, Tile tile, MapObject? picked)
    {
        if (picked != null) return Target(player, hero, tile, picked, null);
        var (o, h) = PickAtTile(tile);
        return Target(player, hero, tile, o, h);
    }

    /// <summary>
    /// Resolves the action for the selected hero pointing at <paramref name="tile"/> with the pick under the mouse:
    /// <paramref name="picked"/> the object or <paramref name="pickedHero"/> the hero (model pick, else
    /// <see cref="PickAtTile"/>); <paramref name="player"/> is the player looking.
    /// Objects are approached at their entrance: the active cells sorted by squared distance to the pointed
    /// tile, the first one with a route wins (00cebd50); heroes and monsters are approached on their tile.
    /// Order of 00600e70: an allied town picked gives OWN_TOWN (0xb) first — with or without a selected hero, and
    /// whoever stands in its entrance; then a picked hero: the selected one → 0x10 (finger); then 00600060 → 005ff8f0.
    /// </summary>
    public AdvTarget Target(int player, HeroState? hero, Tile tile, MapObject? picked, HeroState? pickedHero)
    {
        if (pickedHero != null && (!pickedHero.Alive || pickedHero.Garrisoned)) pickedHero = null;
        if (picked != null && S.Objects.TryGetValue(picked.Index, out var pos0) && pos0.Removed) picked = null;
        // Own (allied) town: 00600e70 casts the pick to IAdvMapTown (00420110) and tests the ally (00a85030) before
        // anything else; the action is set even when no hero is selected. (Pick byte +0x19 — the hit entry's +0x10 < −1,
        // 005913b0 — also has to be clear; what that value means is not traced, it is taken as clear.)
        var townPicked = picked?.Kind == ObjectKind.Town ? S.Towns.Find(tn => tn.Object == picked.Index) : null;
        if (townPicked != null && Allied(townPicked.Owner, hero?.Owner ?? player))
            return hero == null ? new(AdvAction.OwnTown, tile, null, 0, townPicked.Object, -1) : Approach(hero, AdvAction.OwnTown, O(townPicked.Object), tile);
        var other = pickedHero;
        if (hero != null && other != null && other.Id == hero.Id) return new(AdvAction.SelfHero, tile, null, 0, -1, hero.Id);
        if (hero == null)
        {
            if (other != null && other.Owner == player) return new(AdvAction.MeetHero, tile, null, 0, -1, other.Id);
            return new(AdvAction.NoHero, tile, null, 0, -1, -1);
        }
        if (other != null)
        {
            var act = Allied(other.Owner, hero.Owner) ? AdvAction.MeetHero : AdvAction.Attack;
            return Routed(hero, act, other.Pos, other.Pos, -1, other.Id);
        }
        if (townPicked != null)
        {
            var o = O(townPicked.Object);
            // A town that is not allied reaches 005ff8f0 (00600e70 → 00600060), whose script-disabled test comes before
            // its town branch (vf 0x3c).
            if (DisabledTarget(hero, o, tile) is { } disabledTown) return disabledTown;
            bool heroInside = S.Heroes.Any(x => x.Alive && x.InTown == townPicked.Object);
            var act = heroInside || townPicked.Garrison.StackCount() > 0 ? AdvAction.Attack : AdvAction.Use;
            return Approach(hero, act, o, tile);
        }
        if (picked != null && picked.Kind != ObjectKind.Static)
        {
            var os = S.Objects.GetValueOrDefault(picked.Index);
            if (os?.Removed == true) picked = null;
            else
            {
                // 005ff8f0 first asks the object's script state (IAdvMapObject vfunc 0x28 → 00454230): when the
                // object is disabled (enabled byte, getter 004544f0, clear) its disabled mode (getter 004545e0,
                // setter 004545b0 = SetDisabledObjectMode) decides: 1 DISABLED_ATTACK → 7, 2 DISABLED_INTERACT → 5,
                // 3 DISABLED_BLOCKED → 4 (no route); 0 DISABLED_DEFAULT falls through to the normal action.
                if (DisabledTarget(hero, picked, tile) is { } disabled) return disabled;
                AdvAction act = ObjectAction(hero, picked, os);
                if (picked.Kind == ObjectKind.Monster) return Routed(hero, act, picked.Pos, picked.Pos, picked.Index, -1);
                return Approach(hero, act, picked, tile);
            }
        }
        // Plain tile: a guard over it (00ceab70: a neutral stack or an enemy hero) turns the step into a fight.
        if (GuardAt(tile, hero) is { } guard && (guard.Hero != null || guard.Object!.Kind == ObjectKind.Monster))
            return Routed(hero, AdvAction.Attack, tile, tile, guard.Object?.Index ?? -1, guard.Hero?.Id ?? -1);
        var plain = !hero.InBoat
            ? (IsWaterTile(tile) && BoatAt(tile) is { HeroId: -1 } ? AdvAction.BoardShip : AdvAction.Move)
            : (IsWaterTile(tile) ? AdvAction.ShipMove : AdvAction.UnboardShip);
        return Routed(hero, plain, tile, tile, -1, -1);
    }

    /// <summary>The script-disabled mode's action (005ff8f0's first test), or null for an enabled object or mode 0.</summary>
    AdvTarget? DisabledTarget(HeroState hero, MapObject picked, Tile tile) => ScriptHooks?.DisabledObjectMode(picked) switch
    {
        1 => picked.Kind == ObjectKind.Monster ? Routed(hero, AdvAction.Attack, picked.Pos, picked.Pos, picked.Index, -1) : Approach(hero, AdvAction.Attack, picked, tile),
        2 => picked.Kind == ObjectKind.Monster ? Routed(hero, AdvAction.Interact, picked.Pos, picked.Pos, picked.Index, -1) : Approach(hero, AdvAction.Interact, picked, tile),
        3 => new AdvTarget(AdvAction.NoPath, tile, null, 0, picked.Index, -1),
        _ => null,
    };

    /// <summary>
    /// Object action (005ff8f0): flagged buildings that hold an army (mines, dwellings, garrisons) give the
    /// own-building cursor to their allied owner, a fight when guarded, a visit otherwise; monsters and
    /// guarded objects are fights; empty ships are boarded; everything else is a visit.
    /// </summary>
    AdvAction ObjectAction(HeroState hero, MapObject o, ObjState? os)
    {
        int owner = os?.Owner >= 0 ? os.Owner : o.Owner;
        bool guarded = os?.Guards.Count > 0;
        switch (o.Kind)
        {
            case ObjectKind.Monster:
                return AdvAction.Attack;
            case ObjectKind.Mine or ObjectKind.AbandonedMine or ObjectKind.Dwelling or ObjectKind.DwarvenWarren or ObjectKind.Garrison:
                if (Allied(owner, hero.Owner)) return AdvAction.OwnBuilding;
                return guarded || os?.Army.Live().Any() == true ? AdvAction.Attack : AdvAction.Use;
            default:
                return guarded ? AdvAction.Attack : AdvAction.Use;
        }
    }

    AdvTarget Approach(HeroState hero, AdvAction act, MapObject o, Tile pointed)
    {
        var entrances = o.ActiveTiles.ToList();
        if (entrances.Count == 0) return Routed(hero, act, pointed, pointed, o.Index, -1);
        // Stable sort by squared distance to the pointed tile (00cebd50 → 00cecb10).
        var order = entrances.Select((t, i) => (t, i))
            .OrderBy(e => (e.t.X - pointed.X) * (e.t.X - pointed.X) + (e.t.Y - pointed.Y) * (e.t.Y - pointed.Y)).ThenBy(e => e.i);
        foreach (var (t, _) in order)
        {
            if (hero.Pos == t) return new(act, t, new List<Tile> { t }, 0, o.Index, -1);
            if (FindPath(hero, t, fog: true) is { Count: > 0 } path) return new(act, t, path, DaysFor(hero, path), o.Index, -1);
        }
        return new(AdvAction.NoPath, entrances[0], null, 0, o.Index, -1);
    }

    AdvTarget Routed(HeroState hero, AdvAction act, Tile dest, Tile pointed, int obj, int heroId)
    {
        if (hero.Pos == dest) return new(act, dest, new List<Tile> { dest }, 0, obj, heroId);
        // The cursor / click searches (00600060, 006007f0 → 00ceb710 / 00cebd50) run path mode 0: the fog gate is on.
        var path = FindPath(hero, dest, fog: true);
        if (path == null || path.Count == 0) return new(AdvAction.NoPath, dest, null, 0, obj, heroId);
        return new(act, dest, path, DaysFor(hero, path), obj, heroId);
    }

    /// <summary>
    /// Days beyond today a route needs (00b4f930): walking with the current movement points, a step that
    /// costs more than what is left starts a new day with a full day's points.
    /// </summary>
    public int DaysFor(HeroState hero, IReadOnlyList<Tile> path)
    {
        int days = 0, mp = hero.MovePoints, full = Math.Max(hero.MaxMovePoints, 1);
        var from = hero.Pos;
        foreach (var t in path)
        {
            if (t == hero.Pos) continue;
            int cost = StepCost(hero, from, t, mp);
            if (cost > mp)
            {
                days++;
                mp = full;
                if (cost > full) return 0; // 00b4f930 returns −1; 0058c500 clamps to the first entry
            }
            mp -= cost;
            from = t;
        }
        return days;
    }

    /// <summary>
    /// Route marker kind per step of a plotted route (the hero's own tile left out), as the route display
    /// 005b0c10 / 005b08e0 picks them from the TownTypesInfo plotting set (offsets read by 005b0aac..005b0af7):
    /// steps from the hero's "today" index (IAdvMapMovable vfunc 0x3c, stored at display +0x18) on are Gray;
    /// before it, steps from the first route cell lying in an enemy's guard zone (00ceab70 over the route,
    /// stored at display +0x20; no such cell → today + 1) are Contested; the rest Available. The last step
    /// takes the Target variant of the same kind. Gray wins over Contested.
    /// </summary>
    /// <remarks>00ceab70 is asked with the hero and his player: neutral stacks and enemy heroes guard the cells around
    /// them (a hero in a boat only his own), an enemy garrison with creatures its own cell; towns and guarded objects
    /// guard nothing, so a route onto them stays Available.</remarks>
    public List<RouteMarker> RouteMarkers(HeroState hero, IReadOnlyList<Tile> path)
    {
        var steps = path.Where(t => t != hero.Pos).ToList();
        int today = steps.Count, guard = int.MaxValue, mp = hero.MovePoints;
        // The cost list of the plot (hero vf 0x3c = 00b4f930): each step's price is added to every entry since the last
        // cell where a move may end, and such a cell's entry is complemented (node flag 0x200; for movement types 2 / 4
        // not in a ship also 00ce9fa0). 008dab10 charges a run of non-negative entries once, at its first step, with
        // the whole run's price up to and including the next stop (or the route's end): a levitating / flying crossing
        // is shown gray from its first cell when the points do not cover all of it. A walker's route has no run.
        bool lifted = Lifted(hero);
        var cost = new int[steps.Count];
        var from = hero.Pos;
        for (int i = 0, left = mp; i < steps.Count; i++)
        {
            cost[i] = StepCost(hero, from, steps[i], left);
            left -= cost[i];
            if (guard == int.MaxValue && GuardAt(steps[i], hero) != null) guard = i;
            from = steps[i];
        }
        for (int i = 0; i < steps.Count && today == steps.Count; )
        {
            int j = i, run = cost[i];
            while (lifted && j < steps.Count - 1 && !MayEndMoveAt(steps[j])) run += cost[++j];
            if (run > mp) today = i;
            mp -= run;
            i = j + 1;
        }
        return steps.Select((_, i) => i >= today ? RouteMarker.Gray : i >= guard ? RouteMarker.Contested : RouteMarker.Available).ToList();
    }
}

/// <summary>Route marker kinds: TownTypesInfo plotting PointAvailable / PointContested / PointGray (and Target*).</summary>
public enum RouteMarker { Available, Contested, Gray }
