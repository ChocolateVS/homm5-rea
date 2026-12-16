using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>Dig for the Tear of Asha on the hero's tile. Exe: CDigCmd (vtable 0xe0dda8, execute 0x4277a0 → world slot +0x114 = 009920a0).</summary>
public sealed record DigCmd(int HeroId) : AdvCommand;

// Tear of Asha (grail), obelisks and the puzzle map.
public sealed partial class Adventure
{
    public const string GrailArtifact = "GRAAL";
    /// <summary>Pieces of every PuzzleDesc (UI/PuzzleMap/*.(PuzzleDesc).xdb; 0x24 in 00a7f8c0).</summary>
    public const int PuzzlePieces = 36;
    /// <summary>Chebyshev reach of a dig: 0, or 2 with Tear of Asha Vision (009920a0: skill 0x50 → 2).</summary>
    const int GrailVisionReach = 2;
    /// <summary>Direction hints are given within this many tiles (00a7f8f0: |dx|, |dy| ≤ 5, same floor).</summary>
    const int GrailHintRange = 5;

    /// <summary>
    /// The Tear of Asha (map init 009960e0): the map editor places Graal artifact objects; one of them, picked at
    /// random, is where it is buried, and all of them are taken off the map. A map without one has no Tear of Asha
    /// (and its obelisks uncover nothing). The pick is T() % n (world vf 0x98 = the version tracker, unsigned DIV, 00a7fc34)
    /// over the floors' objects, floor 0 first (UNVERIFIED: each floor's list taken in map order).
    /// </summary>
    void PlaceGrail()
    {
        var spots = Map.Objects.Where(o => o.Kind == ObjectKind.Artifact && o.ArtifactId == GrailArtifact).OrderBy(o => o.Pos.Floor).ToList();
        if (spots.Count == 0) return;
        S.Grail = spots[(int)(TrackerDraw() % (uint)spots.Count)].Pos;
        foreach (var o in spots) S.Obj(o.Index).Removed = true;
    }

    /// <summary>
    /// Puzzle pieces the player has uncovered (00a7f8c0): with N obelisks on the map, each obelisk visited (up to N,
    /// 00a7f880) uncovers (36 − already open) / (obelisks still unvisited), integer division — the last one opens the
    /// rest. No pieces when the map has no Tear of Asha.
    /// </summary>
    public int PuzzlePiecesOpen(PlayerState p) => PuzzlePiecesFor(PuzzleVisitCount(p), PuzzleObelisks, S.Grail != null);

    /// <summary>The puzzle's N: the map's obelisks (009960e0 counts BUILDING_OBELISK, type 0x39), clamped to 0..36 by the ctor 00a7fb20.</summary>
    public int PuzzleObelisks => Math.Clamp(ObeliskCount, 0, PuzzlePieces);

    /// <summary>The puzzle's visit count for the player (00a7f880 raises it while below N): the obelisks visited, unless a
    /// visit went uncounted (<see cref="PlayerState.PuzzleVisits"/>).</summary>
    public int PuzzleVisitCount(PlayerState p) => Math.Min(p.PuzzleVisits ?? ObelisksVisited(p), PuzzleObelisks);

    public static int PuzzlePiecesFor(int visited, int obelisks, bool hasGrail = true)
    {
        if (!hasGrail || obelisks <= 0) return 0;
        int open = 0, left = obelisks;
        for (int i = 0; i < visited; i++, left--) open += (PuzzlePieces - open) / left;
        return open;
    }

    /// <summary>
    /// Direction hint for a dig at <paramref name="at"/> towards the Tear of Asha (00a7f710, map y grows northwards):
    /// mostly vertical when |dx|·26 ≤ |dy|·10, mostly horizontal when |dy|·26 ≤ |dx|·10, else diagonal.
    /// Returns the RPGRoot text id.
    /// </summary>
    public static string GrailHint(Tile at, Tile grail)
    {
        int dx = grail.X - at.X, dy = grail.Y - at.Y, ax = Math.Abs(dx), ay = Math.Abs(dy);
        if (ax * 26 <= ay * 10) return dy >= 1 ? "GRAAL_HINT_NORTH" : "GRAAL_HINT_SOUTH";
        if (dx > 0) return ay * 26 <= ax * 10 ? "GRAAL_HINT_EAST" : dy >= 1 ? "GRAAL_HINT_NORTH_EAST" : "GRAAL_HINT_SOUTH_EAST";
        return ay * 26 <= ax * 10 ? "GRAAL_HINT_WEST" : dy >= 1 ? "GRAAL_HINT_NORTH_WEST" : "GRAAL_HINT_SOUTH_WEST";
    }

    /// <summary>
    /// Dig (009920a0 with the checks of 0098ec30): a tile already dug says GRAAL_HAS_HOLE (no cost); a tile that is
    /// not clear is refused with GRAAL_TRY_ON_CLEAR; too few movement points with GRAAL_NOT_ENOUGH_MOVEMENT.
    /// Otherwise the movement is spent, a hole is left, and the Tear of Asha is found within reach (GRAAL_NAME /
    /// GRAAL_CONGRATULATIONS) or a direction hint / GRAAL_NOTHING_HERE is given.
    /// Cost (0098ec30): hero vf 0xf8(vf 0x104) = the maximum movement of the hero's movement type (+0x130 / +0x134 /
    /// +0x138, 00b4bc50), refused when the current points (vf 0xf4 = +0x12c) are below it. Clear (00bcc310 → 00bcc2b0,
    /// then 0098eb30): passability tile kind +8 = 1 (land; not 4, an object's passable tile), +0x10 = 0 (no object
    /// footprint) and +0xc = 0 (no water layer covering the tile centre, <see cref="TerrainPassability.WaterCovered"/>),
    /// and 0098eb30: no live object of the floor's list (floor vf 0x18) whose hole tiles hold the tile — the object's
    /// list vf 0xd8 (004543f0) is its shared's holeTiles turned by its rotation (00ce1500: shared +0x60 → 00b0be60,
    /// the list its view cuts the terrain with), compared with the tile's offset from the object (0098c2d0).
    /// </summary>
    /// <summary>The clear-tile and movement parts of 0098ec30 (bytes 2 and 3 of its result) as the dig's refusal text.</summary>
    string? DigRefusal(HeroState h)
    {
        var f = Map.Floor(h.Pos.Floor);
        if (f == null || f.IsWater(h.Pos.X, h.Pos.Y) || f.IsBlocked(h.Pos.X, h.Pos.Y)
            || (f.Kind.Length == f.Width * f.Height && f.Kind[h.Pos.Y * f.Width + h.Pos.X] != TileKind.Land)
            || (f.Data != null && TerrainPassability.WaterCovered(f.Data, f.LayerTypes, h.Pos.X, h.Pos.Y))
            || ObjectsAt(h.Pos).Any(o => o.Kind != ObjectKind.Hero) || TownAt(h.Pos) != null || OnHoleTile(h.Pos))
            return "GRAAL_TRY_ON_CLEAR";
        if (h.MovePoints < h.MaxMovePoints || h.MaxMovePoints <= 0) return "GRAAL_NOT_ENOUGH_MOVEMENT";
        return null;
    }

    /// <summary>0098eb30: the tile is one of the hole tiles (shared holeTiles, turned with the object) of an object still on the map.</summary>
    bool OnHoleTile(Tile t)
    {
        foreach (var o in Map.Objects)
        {
            if (o.Shared.Hole.Count == 0 || o.Kind == ObjectKind.Hero || o.Pos.Floor != t.Floor) continue;
            if (S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
            foreach (var off in o.Shared.Hole)
                if (Footprint.Place(o.Pos, off, o.Rot) == t) return true;
        }
        return false;
    }

    /// <summary>
    /// The dig check as the adv_dig button reads it (005a4860 → world vf 0x110 = 0098ec30, result byte 0): false for a
    /// dead hero, sailing (ours; the exe's early outs — the movable's vf 0xc and vf 0 → vf 0x44 — are not decoded and
    /// DoDig refuses a sailing hero), on a dug tile (0098db40: a hole object on the tile), on a tile that is not clear, or with less than
    /// the whole day's movement. The button asks DIG_CONFIRMATION only when this holds and does nothing otherwise.
    /// </summary>
    public bool CanDig(HeroState h) =>
        h.Alive && !h.InBoat && !S.Holes.Contains(h.Pos) && DigRefusal(h) == null;

    string? DoDig(DigCmd c)
    {
        var p = Current;
        var h = S.Hero(c.HeroId);
        if (h == null || !h.Alive || h.Owner != p.Index) return "not your hero";
        if (h.InBoat) return "GRAAL_TRY_ON_CLEAR";
        if (S.Holes.Contains(h.Pos)) { Emit(new ObjectVisited(h.Id, -1, "dig:GRAAL_HAS_HOLE")); return null; }
        if (DigRefusal(h) is { } why) return why;
        h.MovePoints = 0;
        S.Holes.Add(h.Pos);
        int reach = h.Perks.Contains("HERO_SKILL_GRAIL_VISION") ? GrailVisionReach : 0;
        if (!S.GrailFound && S.Grail is { } g && g.Floor == h.Pos.Floor)
        {
            if (Math.Max(Math.Abs(g.X - h.Pos.X), Math.Abs(g.Y - h.Pos.Y)) <= reach)
            {
                S.GrailFound = true;
                GiveArtifact(h, GrailArtifact);
                Emit(new ObjectVisited(h.Id, -1, "dig:grail"));
                return null;
            }
            if (Math.Abs(g.X - h.Pos.X) <= GrailHintRange && Math.Abs(g.Y - h.Pos.Y) <= GrailHintRange)
            {
                Emit(new ObjectVisited(h.Id, -1, "dig:" + GrailHint(h.Pos, g)));
                return null;
            }
        }
        Emit(new ObjectVisited(h.Id, -1, "dig:GRAAL_NOTHING_HERE"));
        return null;
    }
}
