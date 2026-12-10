using Godot;
using H5.Assets.Terrain;

namespace H5Reborn.Arena;

/// <summary>
/// The combat grid laid on an arena's terrain.
///
/// Placement rule (docs/formats/arena.md): the playable 12×10 grid covers map tiles
/// x ∈ [Mount.x, Mount.x+12) and y ∈ [Mount.y−11, Mount.y−1). The long axis (12) is
/// map +X, along which the two armies face each other; cell (0, y) is the
/// attacker's (left) edge. Cell (cx, cy) is map tile (Mount.x+cx, Mount.y−11+cy).
/// One tile = one world unit. Godot space is Y-up: map (x, y, height) → (x, height, −y).
/// </summary>
public sealed class ArenaGrid
{
    /// <summary>
    /// Field size of the current battle: 12×10, or 14×14 for sieges with fortifications.
    /// Only one battle is shown at a time, so this is set by the grid being built.
    /// </summary>
    public static int Width { get; private set; } = 12;
    public static int Height { get; private set; } = 10;
    /// <summary>
    /// The engine's internal grid is 16×12: fixed obstacle data (ArenaObjects/BoatArena,
    /// AbyssArena) addresses cells x 2..13, y 1..10 symmetrically. Internal (ix, iy) = (cx+2, cy+1).
    /// </summary>
    public const int MarginX = 2, MarginY = 1;

    /// <summary>Converts the engine's internal cell coordinates (fixed obstacles) to playable cells.</summary>
    public static Vector2I FromInternal(int ix, int iy) => new(ix - MarginX, iy - MarginY);

    readonly TerrainData _terrain;
    public readonly int OriginTileX, OriginTileY;
    public readonly float AdditionalHeight;

    public ArenaGrid(ArenaDefinition def) : this(def.Terrain, def.MountX, def.MountY, def.AdditionalHeight, def.FieldWidth, def.FieldHeight) { }

    /// <summary>Cell (cx, cy) is map tile (Mount.x + cx, Mount.y − (H + 1) + cy) (12×10: Mount.y − 11).</summary>
    public ArenaGrid(TerrainData terrain, int mountX, int mountY, float additionalHeight = 0, int width = 12, int height = 10)
    {
        _terrain = terrain;
        Width = width;
        Height = height;
        OriginTileX = mountX;
        OriginTileY = mountY - (height + 1);
        AdditionalHeight = additionalHeight;
    }

    public static bool InBounds(Vector2I c) => c.X >= 0 && c.Y >= 0 && c.X < Width && c.Y < Height;

    /// <summary>Terrain height in world units at a map position (tile units).</summary>
    public float HeightAt(float mapX, float mapY) => _terrain.SampleHeight(mapX, mapY) + AdditionalHeight;

    /// <summary>
    /// World units per map tile. Nival models are authored at 2 units per tile: siege building
    /// models span exactly 2 units per footprint tile (towers 2×2 → ~4.7 units, gate 2×4 → ~8.7),
    /// and the combat camera's Rod (50) equals the camera distance fitted to the manual's combat
    /// screenshots (24.8 cells × 2). Terrain heights are already in world units.
    /// </summary>
    public const float TileSize = 2f;

    public static Vector3 MapToWorld(float mapX, float mapY, float height) => new(mapX * TileSize, height, -mapY * TileSize);
    public static Vector2 WorldToMap(Vector3 w) => new(w.X / TileSize, -w.Z / TileSize);

    /// <summary>World position of a cell's centre on the terrain.</summary>
    public Vector3 CellCenter(Vector2I cell) => CellCenter(cell.X + 0.5f, cell.Y + 0.5f);

    /// <summary>World position of fractional grid coordinates (cell units, origin at the grid corner).</summary>
    public Vector3 CellCenter(float gx, float gy)
    {
        float mx = OriginTileX + gx, my = OriginTileY + gy;
        return MapToWorld(mx, my, HeightAt(mx, my));
    }

    /// <summary>Centre of a creature occupying size×size cells with its lowest-index cell at <paramref name="cell"/>.</summary>
    public Vector3 StackCenter(Vector2I cell, int size) => CellCenter(cell.X + size * 0.5f, cell.Y + size * 0.5f);

    public Vector3 GridCenter => CellCenter(Width * 0.5f, Height * 0.5f);

    /// <summary>
    /// The cell under a world point. <paramref name="bordered"/>: anywhere on the engine's bordered field (MarginX / MarginY
    /// cells round the playable grid) — the exe's world → cell (combat vf 0x70 = FUN_00af15a0) floors the point with no
    /// bounds test, and the war machines and heroes stand on those border cells (BattleSetup.WarMachineCell).
    /// </summary>
    public Vector2I? CellAtWorld(Vector3 world, bool bordered = false)
    {
        var m = WorldToMap(world);
        var c = new Vector2I(Mathf.FloorToInt(m.X - OriginTileX), Mathf.FloorToInt(m.Y - OriginTileY));
        if (bordered) return c.X >= -MarginX && c.Y >= -MarginY && c.X < Width + MarginX && c.Y < Height + MarginY ? c : null;
        return InBounds(c) ? c : null;
    }

    /// <summary>
    /// The height of the exe's pick plane (the combat's vf 0x30 = FUN_0050ef50, read by the hover builder FUN_00544230 at
    /// 0054434c): the terrain height at the scene's mount point plus AdditionalHeight — one flat plane for the whole
    /// field, not the terrain under the cursor.
    /// </summary>
    public float PickHeight => HeightAt(OriginTileX, OriginTileY + Height + 1);

    /// <summary>
    /// The exe's ground point of a pick ray (FUN_0054dcd0, 0054dd06..0054dd8c): where the ray meets the flat plane at
    /// <see cref="PickHeight"/>; t = −(origin.z − h) / dir.z with no test of its sign.
    /// </summary>
    public Vector3? PlaneAtRay(Vector3 origin, Vector3 dir)
    {
        if (dir.Y == 0) return null;
        float h = PickHeight, t = -(origin.Y - h) / dir.Y;
        return new Vector3(origin.X + dir.X * t, h, origin.Z + dir.Z * t);
    }

    /// <summary>The cell under a world point with no bounds test (combat vf 0x70 = FUN_00af15a0).</summary>
    public Vector2I CellAtWorldUnbounded(Vector3 world)
    {
        var m = WorldToMap(world);
        return new Vector2I(Mathf.FloorToInt(m.X - OriginTileX), Mathf.FloorToInt(m.Y - OriginTileY));
    }

    /// <summary>A world point in fractional grid coordinates (cell units, origin at the grid corner).</summary>
    public Vector2 GridPointAtWorld(Vector3 world)
    {
        var m = WorldToMap(world);
        return new Vector2(m.X - OriginTileX, m.Y - OriginTileY);
    }

    /// <summary>The point of the pick plane over fractional grid coordinates (where a cursor aimed at them must be).</summary>
    public Vector3 PickPlanePoint(float gx, float gy) => MapToWorld(OriginTileX + gx, OriginTileY + gy, PickHeight);

    /// <summary>Intersects a picking ray with the terrain under the grid (march, then bisect).</summary>
    public Vector2I? CellAtRay(Vector3 origin, Vector3 dir, bool bordered = false) =>
        GroundAtRay(origin, dir) is { } w ? CellAtWorld(w, bordered) : null;

    /// <summary>The picking ray's ground point in fractional grid coordinates (cell units, origin at the grid corner).</summary>
    public Vector2? GridPointAtRay(Vector3 origin, Vector3 dir)
    {
        if (GroundAtRay(origin, dir) is not { } w) return null;
        var m = WorldToMap(w);
        return new Vector2(m.X - OriginTileX, m.Y - OriginTileY);
    }

    /// <summary>The world point where a picking ray meets the terrain (march, then bisect).</summary>
    public Vector3? GroundAtRay(Vector3 origin, Vector3 dir)
    {
        if (dir.Y >= -1e-4f) return null;
        dir = dir.Normalized();
        float step = 0.25f, t = 0, maxT = 500;
        float prevT = 0;
        while (t < maxT)
        {
            var p = origin + dir * t;
            var m = WorldToMap(p);
            if (p.Y <= HeightAt(m.X, m.Y))
            {
                float lo = prevT, hi = t;
                for (int i = 0; i < 16; i++)
                {
                    float mid = (lo + hi) * 0.5f;
                    var q = origin + dir * mid;
                    var mq = WorldToMap(q);
                    if (q.Y <= HeightAt(mq.X, mq.Y)) hi = mid; else lo = mid;
                }
                return origin + dir * hi;
            }
            prevT = t;
            t += step;
        }
        return null;
    }

    /// <summary>
    /// Godot yaw (radians about +Y) facing the enemy: attacker (side 0) faces map +X, defender −X.
    /// Original creature models face source −Y, i.e. Godot +Z; rotating +Z by +90° about Y gives +X.
    /// </summary>
    public static float FacingYaw(int side) => side == 0 ? Mathf.Pi / 2 : -Mathf.Pi / 2;
}
