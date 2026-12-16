using H5.Core.Data;
using System.Globalization;
using System.Xml.Linq;
using Godot;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Assets.Model;
using H5.Core.Xdb;
using H5Reborn.Render;

namespace H5Reborn.Adventure;

/// <summary>
/// The 3D adventure map: both floors' terrain, every placed object with its original
/// model (statics batched per model; buildings, pickups, monsters and towns as nodes,
/// animated where their shared descriptor has an AnimSet), heroes in their player's
/// colour variant, per-floor lighting and sky dome, the fog-of-war pass and the hero
/// path markers. Only the floor being viewed is visible, like the original.
/// </summary>
public partial class AdvWorld : Node3D
{
    readonly AdventureSession _session;
    readonly Node3D[] _floors = new Node3D[2];
    readonly MeshInstance3D?[] _terrain = new MeshInstance3D?[2];
    readonly WorldEnvironment?[] _env = new WorldEnvironment?[2];
    readonly DirectionalLight3D?[] _sun = new DirectionalLight3D?[2];
    readonly Dictionary<int, Node3D> _objects = new();
    readonly Dictionary<int, Character> _heroes = new();
    readonly Dictionary<string, (ArrayMesh Mesh, ModelAsset Model, ArrayMesh? Crag, ArrayMesh? Ground)?> _meshCache = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Per floor: the terrain's world-mapped material for CragTerrain surfaces (<see cref="AdvTerrain.WorldMapped"/>).</summary>
    readonly ShaderMaterial?[] _cragMaterial = new ShaderMaterial?[2];
    readonly ModelLoader _loader = new(Game.Instance.Xdb);
    readonly AnimSetLoader _anims = new(Game.Instance.Xdb);
    Node3D _pathRoot = null!;
    Node3D? _selection;

    public AdvCamera Camera { get; private set; } = null!;
    /// <summary>Ships (see <see cref="Water.BoatLayer"/>).</summary>
    public Water.BoatLayer? Boats { get; private set; }
    public CaravanLayer? Caravans { get; private set; }
    /// <summary>Dev (`--adventure-reveal`): no fog of war.</summary>
    public static bool RevealAll;
    /// <summary>Dev (`--adventure-no-point-lights`): the map objects' point lights are not drawn.</summary>
    public static bool NoPointLights;
    /// <summary>Dev (`--adventure-shadow-splits=0|1|2|4`): the sun's shadow (0 off, 1 orthogonal, 2 / 4 PSSM splits; default 4).</summary>
    public static int? ShadowSplits;
    public int Floor { get; private set; }
    public AdvMap Map => _session.Map;

    public AdvWorld(AdventureSession session)
    {
        _session = session;
        Name = "AdvWorld";
    }

    /// <summary>Set before the world enters the tree when its owner drives <see cref="Build"/> over several frames.</summary>
    public bool Staged { get; init; }

    public override void _Ready()
    {
        if (Staged) return;
        using var steps = Build().GetEnumerator();
        while (steps.MoveNext()) { }
    }

    /// <summary>Number of steps <see cref="Build"/> yields (for a progress bar).</summary>
    public int BuildSteps => 2 * 2 + Map.OfKind(ObjectKind.Static).Select(o => (o.Shared.ModelPath, o.Pos.Floor)).Distinct().Count()
                             + Map.Objects.Count(o => o.Kind != ObjectKind.Static && o.Kind != ObjectKind.Hero) + _session.S.Heroes.Count + 2;

    /// <summary>
    /// Builds the map's nodes in order (terrain, sea and lighting per floor, scenery, objects, heroes, ships, camera),
    /// yielding after each piece so the owner can spread the work over frames (the page keeps drawing in the browser).
    /// The result is the same as building it at once.
    /// </summary>
    public IEnumerable<int> Build()
    {
        // Objects of the same model and animation set share their decoded data while the map is built.
        using var share = CharacterBuilder.ShareScope();
        H5Lighting.EnsureRegistered();
        var floorIndex = new int[2];
        for (int f = 0; f < 2; f++)
        {
            var floor = Map.Floor(f);
            _floors[f] = new Node3D { Name = $"Floor{f}", Visible = false };
            // The floors (terrain, scenery, objects, heroes) join the tree at once when they are complete: nodes added to
            // the tree piece by piece over many frames made every frame's rendering update take seconds.
            floorIndex[f] = GetChildCount() + f;
            if (floor?.Data != null)
            {
                _holeMask[f] = TerrainHoles(f);
                _terrain[f] = AdvTerrain.Build(floor.Data, f != 0, _holeMask[f]);
                _floors[f].AddChild(_terrain[f]);
                _cragMaterial[f] = AdvTerrain.WorldMapped(_terrain[f]!, floor.Data, f != 0);
                H5Reborn.Dev.LoadTrace.Mark($"terrain {f}");
            }
            yield return 1;
            if (floor?.Data != null)
            {
                if (Water.SeaSurface.Build(floor, Unit) is { } sea) { _floors[f].AddChild(sea); if (Water.SeaSurface.HasSea(floor)) _seaLevel[f] = Water.SeaSurface.StandLevel; }
                BuildLighting(f);
                H5Reborn.Dev.LoadTrace.Mark($"sea + light {f}");
            }
            yield return 1;
        }
        // Browser build: the statics' geometry and textures are fetched in the background while they are built (see the
        // object pass below).
        if (H5.Core.IO.RandomAccessSources.ReadAhead != null)
            foreach (var _ in HintReadAhead(Map.OfKind(ObjectKind.Static).Where(o => o.Pos.Floor is 0 or 1).Select(o => (o.Shared.ModelPath, (string?)null))))
                yield return 1;
        foreach (var _ in BuildStatics()) yield return 1;
        H5.Core.IO.RandomAccessSources.ReadAheadDone?.Invoke();
        H5Reborn.Dev.LoadTrace.Mark("statics");
        // Browser build: fetch the objects' decoded skeletons and clips from the browser's store first (asynchronous;
        // the page keeps drawing meanwhile). The objects built below are the same either way.
        if (CharacterBuilder.DecodedPrefetch is { } prefetch)
        {
            var fetch = prefetch(DecodedCacheKeys());
            while (!fetch.IsCompleted) yield return 1;
            H5Reborn.Dev.LoadTrace.Mark("decoded prefetch");
        }
        // Browser build: the pak entries the object pass decodes (geometry, and skeletons / clips the store above did not
        // have) are fetched in the background in build order while it runs, instead of one synchronous read at a time.
        if (H5.Core.IO.RandomAccessSources.ReadAhead != null)
        {
            foreach (var _ in HintReadAhead(ObjectVisuals())) yield return 1;
            H5Reborn.Dev.LoadTrace.Mark("read-ahead list");
        }
        foreach (var o in Map.Objects)
            if (o.Kind != ObjectKind.Static && o.Kind != ObjectKind.Hero) { SyncObject(o.Index); yield return 1; }
        H5Reborn.Dev.LoadTrace.Mark("objects");
        foreach (var h in _session.S.Heroes.ToList()) { SyncHero(h); yield return 1; }
        H5Reborn.Dev.LoadTrace.Mark("heroes");
        CharacterBuilder.DecodedRelease?.Invoke();
        H5.Core.IO.RandomAccessSources.ReadAheadDone?.Invoke();
        for (int f = 0; f < 2; f++)
        {
            AddChild(_floors[f]);
            MoveChild(_floors[f], floorIndex[f]);
        }
        H5Reborn.Dev.LoadTrace.Mark("floors in tree");
        Boats = new Water.BoatLayer(this, _session);
        AddChild(Boats);
        Boats.Sync();
        Caravans = new CaravanLayer(this, _session);
        AddChild(Caravans);
        Caravans.Sync();
        SyncHoles();
        H5Reborn.Dev.LoadTrace.Mark("boats");
        yield return 1;

        _pathRoot = new Node3D { Name = "Path" };
        AddChild(_pathRoot);

        Camera = new AdvCamera(this) { Name = "Camera" };
        AddChild(Camera);
        Camera.MakeCurrent();
        CollectPointLights();
        SetFloor(Map.InitialFloor);
        PlaceHeroesWhenPhysicsReady();
        yield return 1;
    }

    /// <summary>
    /// The shown floor's top-level pieces (terrain, sea, scenery, objects, heroes) that are visible now. The screen hides them
    /// and shows them again a few at a time while the loading picture is up, so the renderer prepares their shaders over
    /// several frames (the browser's WebGL compiled all of them in the map's first frame: about 20 s without a frame).
    /// </summary>
    public List<Node3D> WarmUpPieces() =>
        _floors[Floor].GetChildren().OfType<Node3D>().Where(n => n.Visible).ToList();

    /// <summary>Colliders only answer queries after a physics step; re-place heroes then.</summary>
    async void PlaceHeroesWhenPhysicsReady()
    {
        for (int i = 0; i < 2; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        foreach (var h in _session.S.Heroes) SyncHero(h);
        Boats?.Sync();
        Caravans?.Sync();
    }

    // ---------------------------------------------------------------- coordinates

    float _lastCamDistance = -1;

    /// <summary>
    /// Extended zoom (past the stock 70): the sun's shadow range grows with the view. At or below the
    /// stock distance the original values apply unchanged. (Distance fog is not thinned: the exe's fog
    /// is linear in view depth, FUN_009add40.)
    /// </summary>
    public void OnCameraDistance(float distance)
    {
        if (Math.Abs(distance - _lastCamDistance) < 0.5f) return;
        _lastCamDistance = distance;
        float k = Math.Max(1f, distance / AdvCamera.MaxDistance);
        for (int f = 0; f < 2; f++)
        {
            if (_sun[f] is { } sun) sun.DirectionalShadowMaxDistance = 120 * k;
        }
    }

    public float HeightAt(int floor, float mapX, float mapY) =>
        Map.Floor(floor)?.Data is { } t ? t.SampleHeight(Math.Clamp(mapX, 0, t.TilesX), Math.Clamp(mapY, 0, t.TilesY)) : 0f;

    /// <summary>World position of a tile centre on the terrain.</summary>
    /// <summary>
    /// World units per map tile. Models, the original cameras (Rod 50, siege/town models) and the exe's
    /// camera anchors all use 2 units per tile; terrain heights are already world units.
    /// </summary>
    public const float Unit = 2f;

    public Vector3 TileCenter(Tile t) => new((t.X + 0.5f) * Unit, HeightAt(t.Floor, t.X + 0.5f, t.Y + 0.5f), -(t.Y + 0.5f) * Unit);

    /// <summary>World position of a fractional map position (tile units) on the terrain.</summary>
    public Vector3 MapToWorld(float mapX, float mapY) => new(mapX * Unit, HeightAt(Floor, mapX, mapY), -mapY * Unit);

    /// <summary>Highest walkable surface above the terrain a hero stands on (town plazas and gates).</summary>
    const float MaxStepUp = 1.6f;

    /// <summary>
    /// Where a hero or path marker stands on a tile: the terrain, or the top of object
    /// geometry built over it (a town's paved base in front of its gate) when that lies
    /// within <see cref="MaxStepUp"/> above the ground — roofs and arches above are ignored.
    /// Uses the collision shapes added for towns (see <see cref="AddWalkable"/>).
    /// </summary>
    public Vector3 StandPoint(Tile t) => AboveSea(StandPointAt(TileCenter(t)), t.Floor);

    /// <summary>Sea surface height per floor (see <see cref="Water.SeaSurface.StandLevel"/>), -inf without sea.</summary>
    readonly float[] _seaLevel = { float.NegativeInfinity, float.NegativeInfinity };

    /// <summary>Heroes, ships, path markers and sea objects stay on the water surface, not the sea bed.</summary>
    public Vector3 AboveSea(Vector3 p, int floor) => floor is >= 0 and < 2 && p.Y < _seaLevel[floor] ? new Vector3(p.X, _seaLevel[floor], p.Z) : p;

    /// <summary>
    /// <see cref="StandPoint(Tile)"/> for any point on the map, used while a hero walks between tile
    /// centres so it follows the terrain and town bases continuously instead of cutting straight
    /// lines between centre heights.
    /// </summary>
    public Vector3 StandPointAt(float mapX, float mapY, int floor) =>
        AboveSea(StandPointAt(new Vector3(mapX * Unit, HeightAt(floor, mapX, mapY), -mapY * Unit)), floor);

    Vector3 StandPointAt(Vector3 p)
    {
        var space = GetWorld3D()?.DirectSpaceState;
        if (space == null) return p;
        float best = p.Y;
        var from = p + new Vector3(0, MaxStepUp, 0);
        for (int i = 0; i < 4; i++)
        {
            using var q = PhysicsRayQueryParameters3D.Create(from, p - new Vector3(0, 0.05f, 0), WalkableMask);
            q.HitBackFaces = false;
            var hit = space.IntersectRay(q);
            if (hit.Count == 0) break;
            var y = ((Vector3)hit["position"]).Y;
            if (y < MaxStepUp + p.Y - 0.01f) { best = Math.Max(best, y); break; }
            from = (Vector3)hit["position"] - new Vector3(0, 0.02f, 0);
        }
        return new Vector3(p.X, best, p.Z);
    }

    const uint WalkableMask = 1 << 9;

    /// <summary>Adds a static trimesh collider for an object's mesh so heroes can stand on it.</summary>
    static void AddWalkable(Node3D node, ArrayMesh mesh)
    {
        var body = new StaticBody3D { Name = "Walkable", CollisionLayer = WalkableMask, CollisionMask = 0 };
        body.AddChild(new CollisionShape3D { Shape = mesh.CreateTrimeshShape() });
        node.AddChild(body);
    }

    public static Vector2 WorldToMap(Vector3 w) => new(w.X / Unit, -w.Z / Unit);

    /// <summary>The tile under a ray on the current floor (heightfield ray march), or null.</summary>
    public Tile? TileAtRay(Vector3 origin, Vector3 dir)
    {
        if (Map.Floor(Floor)?.Data is not { } t) return null;
        dir = dir.Normalized();
        Vector3? prev = null;
        for (float s = 0; s < 800; s += 0.3f)
        {
            var p = origin + dir * s;
            var m = WorldToMap(p);
            float h = m.X >= 0 && m.Y >= 0 && m.X <= t.TilesX && m.Y <= t.TilesY ? t.SampleHeight(m.X, m.Y) : 0f;
            if (p.Y <= h)
            {
                // Refine between the previous sample and this one.
                var a = prev ?? p;
                for (int i = 0; i < 6; i++)
                {
                    var mid = (a + p) * 0.5f;
                    var mm = WorldToMap(mid);
                    if (mid.Y <= t.SampleHeight(Math.Clamp(mm.X, 0, t.TilesX), Math.Clamp(mm.Y, 0, t.TilesY))) p = mid; else a = mid;
                }
                var hit = WorldToMap(p);
                int x = (int)MathF.Floor(hit.X), y = (int)MathF.Floor(hit.Y);
                return x >= 0 && y >= 0 && x < t.TilesX && y < t.TilesY ? new Tile(x, y, Floor) : null;
            }
            prev = p;
        }
        return null;
    }

    readonly Dictionary<Mesh, TriangleMesh?> _pickMeshes = new();

    /// <summary>
    /// The map object or hero whose model the mouse ray hits first (the visual pick of 005913b0, which the
    /// adventure hover/click handlers prefer over the tile under the cursor; the exe's pick list holds every
    /// visual object, heroes included), or (−1, −1). Models are tested in their bind pose; static decorations
    /// (MultiMesh) are not pickable, as the exe ignores statics.
    /// </summary>
    public (int Object, int Hero) PickModel(Vector3 origin, Vector3 dir)
    {
        // The screen (cursor) and the tooltip ask with the same ray every frame: answer the second from the first.
        ulong frame = Engine.GetProcessFrames();
        if (_lastPick is { } last && last.Frame == frame && last.Origin == origin && last.Dir == dir) return last.Result;
        int best = -1, bestHero = -1;
        float bestDist = float.MaxValue;
        // Objects never move once placed: their mesh bounds in world space (taken when the list was made) rule out most of
        // them without asking the engine anything. The rest are tested nearest bounds first, and once a hit is nearer than
        // the next bounds' entry point no farther mesh can win (its triangles lie inside its bounds): same object, far
        // fewer exact ray tests (each one an engine call; the hover pick runs every frame).
        var end = origin + dir * 100000f;
        _pickCandidates.Clear();
        foreach (var (index, node) in _objects)
        {
            if (Map.Objects[index].Pos.Floor != Floor) continue;
            bool known = _pickLists.TryGetValue(node, out var list);
            float entry = float.MaxValue;
            if (known)
            {
                foreach (var e in list!)
                    if (SegmentEntry(e.World, origin, end) is { } at) entry = Math.Min(entry, at);
                if (entry == float.MaxValue) continue;
            }
            if (!node.IsInsideTree() || !node.IsVisibleInTree()) continue;
            // A list made just now: no bounds yet, so tested first (as before: exactly).
            _pickCandidates.Add((known ? entry : -1f, index, node));
        }
        _pickCandidates.Sort((a, b) => a.Entry.CompareTo(b.Entry));
        foreach (var (entry, index, node) in _pickCandidates)
        {
            if (entry > bestDist + PickSlack) break;
            foreach (var (mi, mesh, aabb, _) in PickMeshInstances(node))
            {
                if (mesh == null) continue;
                if (RayHit(mi, mesh, aabb, origin, dir) is { } d && d < bestDist) { bestDist = d; best = index; }
            }
        }
        // Heroes move, so their bounds are taken from the current transforms.
        foreach (var (heroId, node) in _heroes)
        {
            if (!node.IsInsideTree() || !node.IsVisibleInTree() || node.GetParent() != _floors[Floor]) continue;
            foreach (var (mi, mesh, aabb, _) in PickMeshInstances(node))
            {
                if (mesh == null || mi == _selection || !mi.IsVisibleInTree()) continue; // the selection symbol is not the model
                if (RayHit(mi, mesh, aabb, origin, dir) is { } d && d < bestDist) { bestDist = d; best = -1; bestHero = heroId; }
            }
        }
        var result = bestHero >= 0 ? (-1, bestHero) : (best, -1);
        _lastPick = (frame, origin, dir, result);
        return result;
    }

    /// <summary>Distance along the ray to a mesh instance's triangles, or null.</summary>
    float? RayHit(MeshInstance3D mi, Mesh mesh, Aabb aabb, Vector3 origin, Vector3 dir)
    {
        var inv = mi.GlobalTransform.AffineInverse();
        var lo = inv * origin;
        var ld = inv.Basis * dir;
        if (aabb.IntersectsSegment(lo, lo + ld * 100000f) == null) return null;
        if (!_pickMeshes.TryGetValue(mesh, out var tri)) _pickMeshes[mesh] = tri = mesh.GenerateTriangleMesh();
        if (tri == null) return null;
        var hit = tri.IntersectRay(lo, ld);
        if (hit.Count == 0 || !hit.ContainsKey("position")) return null;
        return (mi.GlobalTransform * hit["position"].AsVector3() - origin).Length();
    }

    (ulong Frame, Vector3 Origin, Vector3 Dir, (int Object, int Hero) Result)? _lastPick;
    readonly List<(float Entry, int Index, Node3D Node)> _pickCandidates = new();

    /// <summary>Distance from <paramref name="a"/> to where the segment a→b enters the box (0 inside), or null when it misses
    /// (slab test; a degenerate box axis counts as a slab of zero width).</summary>
    static float? SegmentEntry(Aabb box, Vector3 a, Vector3 b)
    {
        var d = b - a;
        float t0 = 0f, t1 = 1f;
        for (int i = 0; i < 3; i++)
        {
            float lo = box.Position[i], hi = lo + box.Size[i], o = a[i], v = d[i];
            if (MathF.Abs(v) < 1e-12f) { if (o < lo || o > hi) return null; continue; }
            float ta = (lo - o) / v, tb = (hi - o) / v;
            if (ta > tb) (ta, tb) = (tb, ta);
            t0 = MathF.Max(t0, ta); t1 = MathF.Min(t1, tb);
            if (t0 > t1) return null;
        }
        return t0 * d.Length();
    }
    /// <summary>Rounding allowance between a mesh's bounds entry point and a hit on it (world units).</summary>
    const float PickSlack = 0.01f;
    /// <summary>
    /// The mesh instances under each object node with their mesh and its bounds (searched once; any mesh instance entering
    /// or leaving the tree clears the lists; the adventure map never swaps the mesh of an existing instance).
    /// </summary>
    readonly Dictionary<Node3D, (MeshInstance3D Mi, Mesh? Mesh, Aabb Aabb, Aabb World)[]> _pickLists = new();

    (MeshInstance3D Mi, Mesh? Mesh, Aabb Aabb, Aabb World)[] PickMeshInstances(Node3D node)
    {
        if (!_pickListsHooked)
        {
            _pickListsHooked = true;
            GetTree().NodeAdded += OnTreeNodeChanged;
            GetTree().NodeRemoved += OnTreeNodeChanged;
        }
        if (!_pickLists.TryGetValue(node, out var list))
            _pickLists[node] = list = node.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>()
                .Select(mi => { var aabb = mi.Mesh?.GetAabb() ?? default; return (mi, mi.Mesh, aabb, mi.GlobalTransform * aabb); }).ToArray();
        return list;
    }

    bool _pickListsHooked;

    void OnTreeNodeChanged(Node node)
    {
        if (node is MeshInstance3D && _pickLists.Count > 0) { _pickLists.Clear(); _lastPick = null; }
    }

    public void SetFloor(int floor)
    {
        if (Map.Floor(floor) == null) floor = Map.Floor(0) != null ? 0 : 1;
        Floor = floor;
        for (int f = 0; f < 2; f++)
        {
            _floors[f].Visible = f == floor;
            if (_sun[f] != null) _sun[f]!.Visible = f == floor;
            if (_env[f] != null) _env[f]!.Environment = f == floor ? _envRes[f] : null;
        }
        ApplyLight();
        Boats?.OnFloorChanged();
        Caravans?.OnFloorChanged();
    }

    /// <summary>Original-renderer lighting and fog for the visible floor (H5Lit materials/terrain), then the fog of war.</summary>
    void ApplyLight()
    {
        Render.H5Lighting.Apply(_lightRec[Floor], _lightFile[Floor], p => _session.Files.Exists(p) ? _session.Files.LoadXml(p).Root : null, this);
        _pointLightsShown = null;   // Apply cleared them
        UpdatePointLights();
        RefreshShroud();
    }

    // ---------------------------------------------------------------- point lights

    /// <summary>
    /// The map objects' "pointLights" of each floor, in world space. From H5_Game.exe: every object's light entries become
    /// NVisit::CRenderCmdPointLight commands (FUN_008bb9c0 → FUN_008bd900) and FUN_00b19750 places each light at the
    /// object's translation (its scene node's matrix column) + the entry's Pos — not turned or scaled with the object —
    /// with Radius and Color as authored (scene vf 0x6c); the lighting itself is H5Lighting.SetPointLights'.
    /// </summary>
    List<(int Object, Render.H5Lighting.PointLight Light)>[]? _pointLights;
    int[]? _pointLightsShown;
    readonly List<(float Rank, int At)> _pointLightPick = new();
    (Transform3D, float, float) _pointLightView;
    bool _pointLightsDirty;

    void CollectPointLights()
    {
        _pointLights = new List<(int, Render.H5Lighting.PointLight)>[] { new(), new() };
        foreach (var o in Map.Objects)
        {
            if (NoPointLights || o.PointLights.Count == 0 || o.Pos.Floor is not (0 or 1)) continue;
            var origin = ObjectTransform(o).Origin;
            foreach (var l in o.PointLights)
                // No colour: only the generator's empty-Colors preset writes none (the exe divides by zero there).
                if (l.Radius > 0 && l.Color is { } c)
                    _pointLights[o.Pos.Floor].Add((o.Index, new(origin + new Vector3(l.X, l.Z, -l.Y), l.Radius, new Vector3(c.R, c.G, c.B))));
        }
    }

    /// <summary>
    /// Publishes the lights that can reach the view: the exe lights an object with every light whose sphere meets the
    /// object's box (FUN_00cfa830), the shaders loop over one list for all, so the list holds the lights whose sphere
    /// meets the view frustum, the nearest to the camera's target first when there are more than the shaders take.
    /// </summary>
    void UpdatePointLights()
    {
        if (_pointLights == null) return;
        var all = _pointLights[Floor];
        if (all.Count == 0 && _pointLightsShown is { Length: 0 }) return;
        _pointLightPick.Clear();
        if (all.Count > 0)
        {
            Camera3D? cam = Camera is { } own && own.Current ? own : GetViewport()?.GetCamera3D();
            // The pick only changes with the view or when an object goes (SyncObject).
            if (cam != null)
            {
                var view = (cam.GlobalTransform, cam.Fov, cam.Size);
                if (_pointLightsShown != null && !_pointLightsDirty && view == _pointLightView) return;
                _pointLightView = view;
            }
            _pointLightsDirty = false;
            var planes = cam?.GetFrustum();
            var target = Camera != null ? MapToWorld(Camera.Target.X, Camera.Target.Y) : Vector3.Zero;
            for (int i = 0; i < all.Count; i++)
            {
                var (obj, l) = all[i];
                if (planes != null && !InFrustum(planes, l.Position, l.Radius)) continue;
                if (Map.Objects[obj].Kind != ObjectKind.Static && _session.S.Objects.TryGetValue(obj, out var os) && os.Removed) continue;
                _pointLightPick.Add((l.Position.DistanceTo(target) - l.Radius, i));
            }
            if (_pointLightPick.Count > Render.H5Lighting.MaxPointLights)
            {
                _pointLightPick.Sort((a, b) => a.Rank.CompareTo(b.Rank));
                _pointLightPick.RemoveRange(Render.H5Lighting.MaxPointLights, _pointLightPick.Count - Render.H5Lighting.MaxPointLights);
                _pointLightPick.Sort((a, b) => a.At.CompareTo(b.At));
            }
        }
        var shown = _pointLightsShown;
        bool same = shown != null && shown.Length == _pointLightPick.Count;
        for (int i = 0; same && i < shown!.Length; i++) same = shown[i] == _pointLightPick[i].At;
        if (same) return;
        _pointLightsShown = _pointLightPick.Select(p => p.At).ToArray();
        Render.H5Lighting.SetPointLights(_pointLightsShown.Select(i => all[i].Light).ToList(), _lightRec[Floor]);
    }

    // ---------------------------------------------------------------- lighting

    readonly Godot.Environment?[] _envRes = new Godot.Environment?[2];
    readonly XElement?[] _lightRec = new XElement?[2];
    readonly string?[] _lightFile = new string?[2];

    static readonly string[] RmgGroundLights =
    {
        "Lights/_(AmbientLight)/0_Default_AmbientLight.xdb",
        "Lights/_(AmbientLight)/AdvMap/C1M1.xdb",
        "Lights/_(AmbientLight)/Day_light_AdvMap01(EugeneTest).xdb",
        "Lights/_(AmbientLight)/Arena/mausoleum/Day_light_AdvMap01(EugeneTest).xdb",
        "Lights/_(AmbientLight)/Arena/inferno/DesertArena01.xdb",
    };

    void BuildLighting(int f)
    {
        var files = _session.Files;
        XElement? light = null;
        string lightFile = files.MapXdbPath;
        if (files.Exists(files.MapXdbPath))
        {
            var mapXdb = files.LoadXml(files.MapXdbPath);
            var listName = f == 1 ? "UndergroundAmbientLights" : "GroundAmbientLights";
            var single = f == 1 ? "UndergroundAmbientLight" : "AmbientLight";
            var lightRef = mapXdb.Root?.Element(listName)?.Elements("Item").FirstOrDefault(i => !string.IsNullOrEmpty((string?)i.Attribute("href")))
                           ?? mapXdb.Root?.Element(single);
            if (lightRef != null && (string?)lightRef.Attribute("href") is { Length: > 0 } href)
            {
                lightFile = files.Resolve(href, files.MapXdbPath);
                if (files.Exists(lightFile)) light = files.LoadXml(lightFile).Root;
            }
        }
        else if (f == 0)
        {
            // Generated map (no descriptor): the stock generator gives the surface one of these lights
            // (as seen in the RMG maps it saved); chosen by the game seed so every peer agrees.
            lightFile = RmgGroundLights[(int)(_session.Seed % (ulong)RmgGroundLights.Length)];
            if (files.Exists(lightFile)) light = files.LoadXml(lightFile).Root;
        }
        Vector3 V(string n, float d)
        {
            var e = light?.Element(n);
            return e == null ? new Vector3(d, d, d) : new Vector3(F(e.Element("x"), d), F(e.Element("y"), d), F(e.Element("z"), d));
        }
        _lightRec[f] = light;
        _lightFile[f] = lightFile;
        Color C(Vector3 v, float scale = 1) => new(Math.Min(1, v.X * scale), Math.Min(1, v.Y * scale), Math.Min(1, v.Z * scale));

        // The original lights in an overbright (×2) range, like the combat arenas (ArenaScene).
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = Colors.Black,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = C(V("AmbientColor", 0.3f), 2f),
            TonemapMode = Godot.Environment.ToneMapper.Linear,
        };
        // No Godot fog: the AmbientLight FogColor/FogStartDistance/FogDistance fields (+0xc8/+0xd4/+0xd8)
        // are only touched by the serializer FUN_00c78010; the renderer's distance fog is the DistanceFog
        // record, drawn by the H5Lit shaders (H5Lighting.ReadFog, FUN_009add40).
        _envRes[f] = env;
        _env[f] = new WorldEnvironment { Name = $"Env{f}" };
        AddChild(_env[f]);

        var sun = new DirectionalLight3D
        {
            Name = $"Sun{f}",
            LightColor = C(V("LightColor", 0.5f), 2f),
            ShadowEnabled = true,
            DirectionalShadowMaxDistance = 120,
        };
        float p = Mathf.DegToRad(F(light?.Element("Pitch"), 45)), y = Mathf.DegToRad(F(light?.Element("Yaw"), 45));
        var toSunMap = new Vector3(Mathf.Cos(p) * Mathf.Cos(y), Mathf.Cos(p) * Mathf.Sin(y), Mathf.Sin(p));
        var toSun = new Vector3(toSunMap.X, toSunMap.Z, -toSunMap.Y);
        if (ShadowSplits is int splits)
        {
            sun.ShadowEnabled = splits > 0;
            sun.DirectionalShadowMode = splits switch
            {
                1 => DirectionalLight3D.ShadowMode.Orthogonal,
                2 => DirectionalLight3D.ShadowMode.Parallel2Splits,
                _ => DirectionalLight3D.ShadowMode.Parallel4Splits,
            };
        }
        AddChild(sun);
        sun.LookAtFromPosition(Vector3.Zero, -toSun, Mathf.Abs(toSun.Y) > 0.99f ? Vector3.Forward : Vector3.Up);
        _sun[f] = sun;

        var skyHref = (string?)light?.Element("SkyDome")?.Attribute("href");
        if (!string.IsNullOrEmpty(skyHref) && Mesh(XdbRef.Parse(skyHref, lightFile).Path) is { } sky)
        {
            _skyDome[f] = BuildSkyDome(sky.Mesh, sky.Model);
            _floors[f].AddChild(_skyDome[f]);
        }
    }

    readonly MeshInstance3D?[] _skyDome = new MeshInstance3D?[2];

    /// <summary>
    /// The light's SkyDome model as the exe draws it. Created by the scene light setup FUN_00b77910
    /// (CSkyDome, ctor FUN_00b24d50: identity transform, no scale). Its M_SIMPLE_SKY / M_VIRTUAL_SKY
    /// materials (FUN_00898e10 cases 7 and 9, FUN_0089ba60) have their own shaders: vs_1_1 00f4c3e8
    /// multiplies clip x and y by FloatParam (c30/c31 set by FUN_00896c00, 1.0 if FloatParam is
    /// ≤ 1.19e-7) and ps_1_1 00f61940 outputs the texture alone (no lighting, distance fog or fog of
    /// war). They are queued in their own render pass (FUN_008984d0: pass 100/3, scene models 2) with
    /// no depth write, behind the scene. Other effects (M_GENERIC in the Fortress domes) keep the
    /// regular model material.
    /// </summary>
    internal static MeshInstance3D BuildSkyDome(ArrayMesh source, ModelAsset model)
    {
        var mesh = (ArrayMesh)source.Duplicate();
        // Effect and FloatParam per material, in the model's Materials order (part.MaterialIndex).
        var fx = new List<(string? Effect, float Param)>();
        try
        {
            var xdb = Game.Instance.Xdb;
            foreach (var item in xdb.Load(model.SourcePath).Root?.Element("Materials")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            {
                var mat = xdb.Resolve(item, model.SourcePath);
                fx.Add(((string?)mat?.Element("Effect"), F(mat?.Element("FloatParam"), 0)));
            }
        }
        catch (Exception e) { GD.PushWarning($"[H5] sky dome materials {model.SourcePath}: {e.Message}"); }
        // Same part → surface order as ModelBuilder.BuildMesh (empty parts are skipped).
        var surfaceMaterial = model.Mesh.Parts.Where(p => p.Positions.Length > 0 && p.Indices.Length > 0).Select(p => p.MaterialIndex).ToList();
        for (int i = 0; i < mesh.GetSurfaceCount() && i < surfaceMaterial.Count; i++)
        {
            int mi = surfaceMaterial[i];
            if (mi < 0 || mi >= model.Materials.Count || mi >= fx.Count || fx[mi].Effect is not ("M_SIMPLE_SKY" or "M_VIRTUAL_SKY")) continue;
            var texPath = model.Materials[mi].DiffuseTexture;
            var mat = new ShaderMaterial { Shader = SkyDomeShader };
            if (texPath != null && Game.Instance.LoadTexture(texPath) is { } tex) mat.SetShaderParameter("tex", tex);
            mat.SetShaderParameter("clip_scale", fx[mi].Param > 1.1920929e-7f ? fx[mi].Param : 1f);
            mesh.SurfaceSetMaterial(i, mat);
        }
        // The clip-space scale pulls geometry from outside the frustum into view: never cull the dome.
        return new MeshInstance3D
        {
            Name = "SkyDome", Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Layers = SkyLayer, ExtraCullMargin = 16384,
        };
    }

    /// <summary>
    /// Every scene render (FUN_00b74540) calls the dome's SetPosition (vtable slot 0x1c, FUN_00b24720)
    /// with the camera eye (FUN_00b790e0: origin through the camera's inverse view matrix), which sets
    /// the translation to (eye.x, eye.y, 0): the dome stays centred on the camera over the ground plane.
    /// </summary>
    void FollowCameraWithSkyDome()
    {
        // The map's own camera when it is the current one (the common case); Viewport.GetCamera3D otherwise. Same camera
        // either way; GetCamera3D's interop call alone took ~2 ms per frame in the browser build (a CPU profile).
        Camera3D? cam = Camera is { } own && own.Current ? own : GetViewport()?.GetCamera3D();
        if (cam == null) return;
        var eye = cam.GlobalPosition;
        foreach (var dome in _skyDome)
            if (dome != null && dome.IsVisibleInTree())
                dome.GlobalPosition = new Vector3(eye.X, 0, eye.Z);
    }

    /// <summary>Per animated map object: its world bounds (objects do not move) and whether its player is held.</summary>
    sealed class AnimHold
    {
        public Vector3 Center;
        public float Radius;
        public int Floor;
        public bool Held;
        public double Owed;
        public int PlayCount;
        public AnimationMixer.AnimationCallbackModeProcess Mode;
    }

    readonly Dictionary<Character, AnimHold> _animHolds = new();
    /// <summary><c>--adventure-animate-all</c>: every object animates every frame (to compare frame rates).</summary>
    static readonly bool AnimateAll = OS.GetCmdlineUserArgs().Contains("--adventure-animate-all");

    /// <summary>
    /// Map objects off the screen (outside the camera's view with a margin, on the other floor, or the whole map hidden
    /// behind the town screen) that play a looping clip stop being animated every frame: their player switches to manual
    /// processing and the skipped time is owed; when they come back into view (or start another clip) the player first
    /// advances by everything owed in one step, so the clip is exactly where continuous playback would have put it. Purely
    /// visual: the animation of ~300 objects on A2M1 took a quarter of each frame. One-shot clips always play normally
    /// (their end is awaited by some callers); heroes are not map objects and always animate.
    /// </summary>
    void PauseOffscreenAnimations(double delta)
    {
        if (AnimateAll) return;
        bool shown = IsVisibleInTree();
        Camera3D? cam = Camera is { } own && own.Current ? own : GetViewport()?.GetCamera3D();
        var planes = shown && cam != null ? cam.GetFrustum() : null;
        List<Character>? gone = null;
        foreach (var (c, h) in _animHolds)
            if (!IsInstanceValid(c) || !c.IsInsideTree()) (gone ??= new()).Add(c);
        if (gone != null) foreach (var c in gone) _animHolds.Remove(c);
        foreach (var (index, node) in _objects)
        {
            if (node is not Character c || c.Player == null) continue;
            if (!_animHolds.TryGetValue(c, out var h))
            {
                if (!c.IsInsideTree()) continue;
                _animHolds[c] = h = MeasureAnimated(c, Map.Objects[index].Pos.Floor);
            }
            bool inView = planes != null && h.Floor == Floor && InFrustum(planes, h.Center, h.Radius);
            if (!inView && c.CurrentLoops)
            {
                if (!h.Held)
                {
                    h.Mode = c.Player.CallbackModeProcess;
                    c.Player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
                    h.Held = true;
                    h.Owed = 0;
                    h.PlayCount = c.PlayCount;
                }
                if (h.PlayCount == c.PlayCount) h.Owed += delta;
            }
            else if (h.Held)
            {
                c.Player.CallbackModeProcess = h.Mode;
                h.Held = false;
                // The owed time belongs to the clip that was held; a clip started since then begins from its start.
                if (h.Owed > 0 && h.PlayCount == c.PlayCount) c.Player.Advance(h.Owed);
                h.Owed = 0;
            }
        }
    }

    static bool InFrustum(Godot.Collections.Array<Plane> planes, Vector3 center, float radius)
    {
        foreach (var p in planes)
            if (p.DistanceTo(center) > radius) return false;
        return true;
    }

    /// <summary>World bounding sphere of an animated object's mesh, widened for poses beyond the rest pose and for the
    /// shadow it casts into the view.</summary>
    static AnimHold MeasureAnimated(Character c, int floor)
    {
        var mesh = c.Skeleton?.GetNodeOrNull<MeshInstance3D>("Mesh") ?? c.GetNodeOrNull<MeshInstance3D>("Mesh");
        var box = mesh?.Mesh is { } m ? mesh.GlobalTransform * m.GetAabb() : new Aabb(c.GlobalPosition, Vector3.Zero);
        float radius = box.Size.Length() * 0.5f;
        return new AnimHold { Center = box.GetCenter(), Radius = radius * 1.5f + 4f, Floor = floor };
    }

    static Shader? _skyDomeShader;
    static Shader SkyDomeShader => _skyDomeShader ??= new Shader
    {
        // Is2Sided is false in every stock sky material: back faces culled as for other models.
        // The exe's separate pass draws the dome behind the scene; here it sits on the far plane
        // and writes no depth, so every other surface covers it. Reverse Z everywhere, but the Compatibility
        // renderer (web build) has OpenGL's -w..w clip depth, so its far plane is -w, not 0 (0 is mid-depth there).
        Code = """
            shader_type spatial;
            render_mode unshaded, cull_back, depth_draw_never, shadows_disabled, fog_disabled;
            #include "res://src/Render/H5Lit.gdshaderinc"
            uniform sampler2D tex : source_color, filter_linear_mipmap, repeat_enable;
            uniform float clip_scale = 1.0;
            void vertex() {
                vec4 clip = PROJECTION_MATRIX * (MODELVIEW_MATRIX * vec4(VERTEX, 1.0));
                clip.xy *= clip_scale;
            #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
                clip.z = -clip.w * (1.0 - 1e-6);
            #else
                clip.z = clip.w * 1e-6;
            #endif
                POSITION = clip;
            }
            void fragment() { ALBEDO = h5_albedo(h5_gamma(texture(tex, UV).rgb)); }
            """,
    };

    static XDocument? TryLoad(string path) =>
        Game.Instance.Fs.Exists(path) ? Game.Instance.Xdb.Load(path) : null;

    static float F(XElement? e, float def) => H5.Core.Data.XmlHelpers.FloatValue(e, def);

    // ---------------------------------------------------------------- objects

    /// <summary>
    /// A model's static mesh; its CragTerrain surfaces (terrain objects' ground-hugging copy under the AM_OVERLAY +
    /// ProjectOnTerrain mesh) are moved to <c>Crag</c>, without a material: they are drawn with the floor terrain's
    /// world-mapped material (<see cref="BuildStatics"/>, <see cref="StaticNode"/>), as H5_Game.exe draws that material
    /// with the terrain (see <see cref="H5Reborn.Arena.TerrainBuilder.IsCragTerrain"/>).
    /// </summary>
    (ArrayMesh Mesh, ModelAsset Model, ArrayMesh? Crag, ArrayMesh? Ground)? Mesh(string? modelPath)
    {
        if (string.IsNullOrEmpty(modelPath)) return null;
        if (_meshCache.TryGetValue(modelPath, out var cached)) return cached;
        (ArrayMesh, ModelAsset, ArrayMesh?, ArrayMesh?)? result = null;
        try
        {
            if (Game.Instance.Fs.Exists(modelPath))
            {
                ModelAsset model;
                using (H5Reborn.Dev.LoadTrace.Time("model load")) model = _loader.Load(modelPath);
                ArrayMesh mesh;
                using (H5Reborn.Dev.LoadTrace.Time("mesh build")) mesh = ModelBuilder.BuildMesh(model, skinned: false);
                ArrayMesh? crag = null;
                for (int i = mesh.GetSurfaceCount() - 1; i >= 0; i--)
                    if (mesh.SurfaceGetMaterial(i) is { } cragPart && ModelBuilder.IsCragTerrain(cragPart))
                    {
                        crag ??= new ArrayMesh();
                        crag.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, mesh.SurfaceGetArrays(i));
                        mesh.SurfaceRemove(i);
                        // Drawn with the floor's crag material instead: the model's own goes now, on this thread, not
                        // with the .NET finalizer.
                        cragPart.Dispose();
                    }
                // The ProjectOnTerrain surfaces of such a model lie on that copy and are laid on the terrain with it.
                ArrayMesh? ground = null;
                if (crag != null)
                    for (int i = mesh.GetSurfaceCount() - 1; i >= 0; i--)
                        if (mesh.SurfaceGetMaterial(i) is ShaderMaterial sm && ModelBuilder.IsProjectOnTerrain(sm) && H5LitMaterials.IsH5Lit(sm))
                        {
                            ground ??= new ArrayMesh();
                            ground.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, mesh.SurfaceGetArrays(i));
                            ground.SurfaceSetMaterial(ground.GetSurfaceCount() - 1, sm);
                            mesh.SurfaceRemove(i);
                        }
                result = (mesh, model, crag, ground);
            }
        }
        catch (Exception e) { GD.PushWarning($"[H5] adventure model failed {modelPath}: {e.Message}"); }
        _meshCache[modelPath] = result;
        return result;
    }

    Transform3D ObjectTransform(MapObject o)
    {
        var pos = o.Shared.WaterBased ? AboveSea(TileCenter(o.Pos), o.Pos.Floor) : TileCenter(o.Pos);
        return new Transform3D(new Basis(Vector3.Up, o.Rot), pos);
    }

    /// <summary>
    /// The turn of an object's CragTerrain surfaces: the patch builder 00b6df40 gives the parts it draws with the
    /// terrain (009d8fe0 / material vf 0x54) the object's matrix with both horizontal axes snapped to a unit map axis
    /// (00b6d480, twice: the larger component becomes ±1, the other 0) and no tilt (m[2] = m[6] = m[8] = m[9] = 0,
    /// m[10] = 1) — a quarter turn, as the hole tiles the surface fills (<see cref="Footprint.Place"/>).
    /// </summary>
    static float CragYaw(float rot) => Footprint.QuarterTurns(rot) * (MathF.PI / 2);

    readonly Dictionary<(Material, int), ShaderMaterial> _onTerrain = new();
    readonly Dictionary<(ArrayMesh, int), ArrayMesh> _groundMesh = new();

    /// <summary>A ProjectOnTerrain material laid on a floor's terrain (<see cref="AdvTerrain.OnTerrain"/>), cached.</summary>
    ShaderMaterial OnTerrain(ShaderMaterial m, int floor, ShaderMaterial crag) =>
        _onTerrain.TryGetValue((m, floor), out var t) ? t : _onTerrain[(m, floor)] = AdvTerrain.OnTerrain(m, crag);

    /// <summary>A model's ProjectOnTerrain surfaces (Mesh's Ground) with their materials laid on a floor's terrain.</summary>
    ArrayMesh GroundMesh(ArrayMesh ground, int floor, ShaderMaterial crag)
    {
        if (_groundMesh.TryGetValue((ground, floor), out var g)) return g;
        g = new ArrayMesh();
        for (int i = 0; i < ground.GetSurfaceCount(); i++)
        {
            g.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, ground.SurfaceGetArrays(i));
            g.SurfaceSetMaterial(i, OnTerrain((ShaderMaterial)ground.SurfaceGetMaterial(i), floor, crag));
        }
        return _groundMesh[(ground, floor)] = g;
    }

    /// <summary>The shared of the object a dig leaves behind (see SyncHoles).</summary>
    public const string HoleShared = "MapObjects/Dirt/GroundHole/GroundHole.(AdvMapStaticShared).xdb";
    readonly Dictionary<Tile, Node3D> _holes = new();

    /// <summary>
    /// The holes heroes have dug (<see cref="H5.Adventure.State.AdvState.Holes"/>): the dig 009920a0 creates a
    /// CAdvMapStatic (0xd4 bytes, 00a80000) of the GroundHole shared (005d4c50 → 009b0f60, the resource manager's vf 0x1c)
    /// on the hero's tile and floor with a zero rotation and adds it to the world like any map static.
    /// </summary>
    public void SyncHoles()
    {
        foreach (var t in _session.S.Holes)
        {
            if (_holes.ContainsKey(t) || t.Floor is < 0 or > 1) continue;
            _terrainHolesDirty = true;
            Node3D node;
            try
            {
                var root = Game.Instance.Fs.Exists(HoleShared) ? Game.Instance.Xdb.Load(HoleShared).Root : null;
                var href = (string?)root?.Element("Model")?.Attribute("href");
                if (string.IsNullOrEmpty(href)) return;
                node = StaticNode(XdbRef.Parse(href, HoleShared).Path, t.Floor);
            }
            catch (Exception e) { GD.PushWarning($"[H5] hole model: {e.Message}"); return; }
            node.Name = $"Hole_{t.X}_{t.Y}";
            node.Position = TileCenter(t);
            _floors[t.Floor].AddChild(node);
            _holes[t] = node;
        }
    }

    // ---------------------------------------------------------------- terrain holes

    readonly bool[]?[] _holeMask = new bool[]?[2];
    bool _terrainHolesDirty;
    List<(int X, int Y)>? _dugHoleTiles;

    /// <summary>
    /// The tiles of a floor the ground is not drawn on (one flag per tile, row by row; null when there are none): the
    /// holeTiles of every object standing on it, so that the object's own geometry below the ground (a mine's pit, a
    /// lake's bed, a crater's bowl, the dug hole) shows. Original: the object keeps its shared's holeTiles (+0x60)
    /// turned by its rotation like the blocked and active tiles (00ce1500 → 00b0be60, object list vf 0xd8) and hands
    /// them to its view (00ce1160 / 004b6250 → 008bace0, view +0xa4); the view's mesh commands carry them
    /// (CRenderCmdMeshStatic +0xf0, 008bb9c0 → 008bd7c0), and the scene turns a mesh with hole tiles into a terrain
    /// mesh object (00b19300 → 009db450) that writes them, offset by its tile, into the terrain object's hole mask
    /// (00a42f60 → 00a42a20, +0x30; cleared again when the object goes, 00a42c00) and rebuilds the patches touched.
    /// A WaterBased shared's holes go to a second mask (+0x40) instead; no shared of either data set has both.
    /// </summary>
    public bool[]? TerrainHoles(int floor)
    {
        if (Map.Floor(floor) is not { } f) return null;
        bool[]? mask = null;
        void Cut(Tile t)
        {
            if (t.X < 0 || t.Y < 0 || t.X >= f.Width || t.Y >= f.Height) return;
            mask ??= new bool[f.Width * f.Height];
            mask[t.Y * f.Width + t.X] = true;
        }
        foreach (var o in Map.Objects)
        {
            if (o.Shared.Hole.Count == 0 || o.Shared.WaterBased || o.Kind == ObjectKind.Hero || o.Pos.Floor != floor || o.Shared.ModelPath == null) continue;
            if (o.Kind != ObjectKind.Static && _session.S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
            foreach (var off in o.Shared.Hole) Cut(Footprint.Place(o.Pos, off, o.Rot));
        }
        foreach (var t in _session.S.Holes)
        {
            if (t.Floor != floor) continue;
            _dugHoleTiles ??= _session.Db.Catalog.Get(HoleShared).Hole;
            foreach (var off in _dugHoleTiles) Cut(Footprint.Place(t, off, 0f));
        }
        return mask;
    }

    /// <summary>Cuts the terrain again when the set of hole tiles changed (an object with hole tiles was removed or came back, a hero dug).</summary>
    void ApplyTerrainHoles()
    {
        for (int f = 0; f < 2; f++)
        {
            if (_terrain[f] is not { } terrain || Map.Floor(f)?.Data is not { } data) continue;
            var mask = TerrainHoles(f);
            if (mask == null ? _holeMask[f] == null : _holeMask[f] != null && mask.AsSpan().SequenceEqual(_holeMask[f])) continue;
            _holeMask[f] = mask;
            AdvTerrain.SetHoles(terrain, data, f != 0, mask);
        }
    }

    /// <summary>Scenery (AdvMapStatic) batched into one MultiMesh per model and floor.</summary>
    IEnumerable<int> BuildStatics()
    {
        foreach (var group in Map.OfKind(ObjectKind.Static).GroupBy(o => (o.Shared.ModelPath, o.Pos.Floor)))
        {
            yield return 1;
            if (group.Key.Floor is < 0 or > 1 || Mesh(group.Key.ModelPath) is not { } entry) continue;
            var list = group.ToList();
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = entry.Mesh, InstanceCount = list.Count };
            for (int i = 0; i < list.Count; i++) mm.SetInstanceTransform(i, ObjectTransform(list[i]));
            _floors[group.Key.Floor].AddChild(new MultiMeshInstance3D { Name = System.IO.Path.GetFileNameWithoutExtension(group.Key.ModelPath), Multimesh = mm });
            if (entry.Crag != null && _cragMaterial[group.Key.Floor] is { } crag)
            {
                // The CragTerrain surfaces: same instances, the terrain's material, no shadow (CastShadow false in the material).
                var cm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = entry.Crag, InstanceCount = list.Count };
                var gm = entry.Ground == null ? null : new MultiMesh
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = GroundMesh(entry.Ground, group.Key.Floor, crag), InstanceCount = list.Count,
                };
                for (int i = 0; i < list.Count; i++)
                {
                    var t = new Transform3D(new Basis(Vector3.Up, CragYaw(list[i].Rot)), mm.GetInstanceTransform(i).Origin);
                    cm.SetInstanceTransform(i, t);
                    gm?.SetInstanceTransform(i, t);
                }
                if (gm != null)
                    _floors[group.Key.Floor].AddChild(new MultiMeshInstance3D
                    {
                        Name = System.IO.Path.GetFileNameWithoutExtension(group.Key.ModelPath) + "_OnTerrain", Multimesh = gm,
                    });
                _floors[group.Key.Floor].AddChild(new MultiMeshInstance3D
                {
                    Name = System.IO.Path.GetFileNameWithoutExtension(group.Key.ModelPath) + "_CragTerrain", Multimesh = cm,
                    MaterialOverride = crag, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                });
            }
        }
    }

    /// <summary>The model and animation set of every object the object pass builds, in its order (see <see cref="Build"/>).</summary>
    IEnumerable<(string? Model, string? AnimSet)> ObjectVisuals()
    {
        foreach (var o in Map.Objects)
        {
            if (o.Kind == ObjectKind.Static || o.Kind == ObjectKind.Hero || o.Pos.Floor is < 0 or > 1) continue;
            _session.S.Objects.TryGetValue(o.Index, out var os);
            if (os?.Removed == true) continue;
            (string?, string?) v;
            try { v = VisualFor(o, os); } catch (Exception) { continue; /* the object pass reports it */ }
            yield return v;
        }
    }

    /// <summary>
    /// Hands the pak entries these visuals are built from (a model alone: geometry and textures; with an animation set:
    /// also the skeleton and clips the decoded store lacks) to <see cref="H5.Core.IO.PakFileSystem.HintReadAhead"/>, in
    /// order and in parts, so the background reads start while the rest of the list is still being worked out (the list
    /// needs the visuals' xdb files, read here instead of later).
    /// </summary>
    IEnumerable<int> HintReadAhead(IEnumerable<(string? Model, string? AnimSet)> visuals)
    {
        var done = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var part = new List<string>();
        foreach (var (model, animSet) in visuals)
        {
            if (model == null || !done.Add(model + "|" + animSet)) continue;
            try { part.AddRange(animSet == null ? CharacterBuilder.ModelReadAheadPaths(model) : CharacterBuilder.ReadAheadPaths(model, animSet)); }
            catch (Exception) { /* reported when built */ }
            if (part.Count < 32) continue;
            Game.Instance.Fs.HintReadAhead(part, seen);
            part.Clear();
            yield return 1;
        }
        if (part.Count > 0) Game.Instance.Fs.HintReadAhead(part, seen);
    }

    /// <summary>Decoded-cache keys of every animated object the object pass will build (see <see cref="Build"/>).</summary>
    HashSet<string> DecodedCacheKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in Map.Objects)
        {
            if (o.Kind == ObjectKind.Static || o.Kind == ObjectKind.Hero || o.Pos.Floor is < 0 or > 1) continue;
            _session.S.Objects.TryGetValue(o.Index, out var os);
            if (os?.Removed == true) continue;
            try
            {
                var (model, animSet) = VisualFor(o, os);
                if (model != null && animSet != null) keys.UnionWith(CharacterBuilder.DecodedCacheKeys(model, animSet));
            }
            catch (Exception) { /* the object pass reports it */ }
        }
        return keys;
    }

    /// <summary>Creates, updates or removes the node of a non-static object to match the game state.</summary>
    public void SyncObject(int index)
    {
        if (index < 0) return;   // a town on no floor (AdvState.UnplacedTowns) has nothing on the map to refresh
        var o = Map.Objects[index];
        _session.S.Objects.TryGetValue(index, out var os);
        bool removed = os?.Removed == true;
        if (o.Shared.Hole.Count > 0) _terrainHolesDirty = true;
        if (o.PointLights.Count > 0) _pointLightsDirty = true;
        if (removed)
        {
            if (_objects.Remove(index, out var gone)) gone.QueueFree();
            SyncMarker(index, o, os, null);
            return;
        }
        var (model, animSet) = VisualFor(o, os);
        var key = model + "|" + animSet;
        if (_objects.TryGetValue(index, out var existing))
        {
            if ((string?)existing.GetMeta("visual", "") == key) { SyncMarker(index, o, os, existing); return; }
            existing.QueueFree();
            _objects.Remove(index);
        }
        if (model == null || o.Pos.Floor is < 0 or > 1) { SyncMarker(index, o, os, null); return; }
        Node3D node;
        if (animSet != null)
        {
            try
            {
                Character c;
                using (H5Reborn.Dev.LoadTrace.Time("character")) c = CharacterBuilder.BuildFromModel(model, animSet);
                // Buildings without idle00 (a few use idle01/page01…) loop their first clip.
                if (!c.Has("idle00") && c.Player.GetAnimationList() is { Length: > 0 } clips)
                    c.Play(clips[0].Replace(Character.Lib, ""), loop: true);
                node = c;
                // Animated models share their mesh: their CragTerrain surfaces get the terrain's material per instance.
                static bool hasCrag(Mesh? m)
                {
                    for (int i = 0; i < (m?.GetSurfaceCount() ?? 0); i++) if (ModelBuilder.IsCragTerrain(m!.SurfaceGetMaterial(i))) return true;
                    return false;
                }
                if (_cragMaterial[o.Pos.Floor] is { } crag)
                    foreach (var mi in c.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>())
                        for (int i = 0; i < (mi.Mesh?.GetSurfaceCount() ?? 0); i++)
                        {
                            var sm = mi.Mesh!.SurfaceGetMaterial(i);
                            if (ModelBuilder.IsCragTerrain(sm)) mi.SetSurfaceOverrideMaterial(i, crag);
                            else if (hasCrag(mi.Mesh) && sm is ShaderMaterial lit && ModelBuilder.IsProjectOnTerrain(lit) && H5LitMaterials.IsH5Lit(lit))
                                mi.SetSurfaceOverrideMaterial(i, OnTerrain(lit, o.Pos.Floor, crag));
                        }
            }
            catch (Exception e)
            {
                GD.PushWarning($"[H5] animated object {model}: {e.Message}");
                node = StaticNode(model, o.Pos.Floor, CragYaw(o.Rot) - o.Rot);
            }
        }
        else node = StaticNode(model, o.Pos.Floor, CragYaw(o.Rot) - o.Rot);
        node.Name = $"{o.Kind}_{index}";
        node.Transform = ObjectTransform(o);
        if (o.Kind == ObjectKind.Town && Mesh(model) is { } walk) AddWalkable(node, walk.Mesh);
        node.SetMeta("visual", key);
        node.SetMeta("object", index);
        _floors[o.Pos.Floor].AddChild(node);
        _objects[index] = node;
        SyncMarker(index, o, os, node);
    }

    // ---------------------------------------------------------------- possession markers

    readonly Dictionary<int, (string Href, Effects.EffectPlayer? Fx)> _markers = new();
    static Dictionary<string, List<string>>? _markerSchemes;

    /// <summary>
    /// The owner's marker on a flagged object (CAdvMapFlagged 00452320): the effect is the PossesionMarker of the
    /// owner's colour scheme (UI/RefTables/PlayerColourSchemes, table 01022ce8 via 00a55b10) at the owner's race
    /// (008c0910: TownType − 3 for TOWN_HEAVEN..TOWN_STRONGHOLD, else 8; no owner → item 0 of the neutral scheme,
    /// _BuildingFree_S), played at the object's position plus its shared PossessionMarkerTile (+0x84/+0x88, read by
    /// 009ff010) turned by the object's rotation (vf 0xa8), at the object's height, with the object's angle (004b6170).
    /// On a change of owner (its 4th argument) 00452320 also plays RPGRoot's FLAGGED_CHANGEOWNER effect (00bcb530:
    /// Effects/_(Effect)/Buildings/Capture/Start_dust_S, a dust burst) through the same 004b6170 with a zero offset —
    /// at the object's own position and angle.
    /// </summary>
    void SyncMarker(int index, MapObject o, ObjState? os, Node3D? node)
    {
        string? href = null;
        if (node != null && AdvHud.IsFlagged(o))
        {
            var s = _session.S;
            href = MarkerHref(s.Town(index)?.Owner ?? (os != null && os.Owner >= 0 ? os.Owner : o.Owner));
        }
        bool ownerChanged = false;
        if (_markers.TryGetValue(index, out var cur))
        {
            ownerChanged = cur.Href != null && href != null && cur.Href != href;
            if (cur.Href == href && cur.Fx != null && IsInstanceValid(cur.Fx)) return;
            if (cur.Fx != null && IsInstanceValid(cur.Fx)) cur.Fx.QueueFree();
            _markers.Remove(index);
        }
        if (href == null || node == null) return;
        var tile = o.Shared.Raw?.Element("PossessionMarkerTile");
        int mx = tile.Int("x", 0), my = tile.Int("y", 0);
        var at = H5.Adventure.Map.Footprint.Place(o.Pos, (mx, my), o.Rot);
        var origin = node.Position;
        var pos = new Vector3(origin.X + (at.X - o.Pos.X) * Unit, origin.Y, origin.Z - (at.Y - o.Pos.Y) * Unit);
        var fx = Effects.EffectPlayer.PlayAt(href, _floors[o.Pos.Floor], pos, o.Rot);
        if (fx != null) fx.AutoFree = false;
        _markers[index] = (href, fx);
        if (ownerChanged && AdvTexts.RpgEffect("FLAGGED_CHANGEOWNER") is { } dust)
            Effects.EffectPlayer.PlayAt(dust, _floors[o.Pos.Floor], origin, o.Rot);
    }

    /// <summary>The PossesionMarker effect of <paramref name="owner"/> (−1 none): its colour's scheme, item by race
    /// (TownType − 3, else 8); no owner is PCOLOR_NEUTRAL item 0.</summary>
    public string? MarkerHref(int owner)
    {
        var player = owner >= 0 ? _session.S.Players.Find(p => p.Index == owner) : null;
        int race = player == null ? 0 : TownTypeValue(player.Race) is int t and >= 3 and < 11 ? t - 3 : 8;
        if (MarkerSchemes().TryGetValue(player?.Colour is { Length: > 0 } c ? c : "PCOLOR_NEUTRAL", out var list) && race < list.Count)
            return list[race] is { Length: > 0 } m ? m : null;
        return null;
    }

    static readonly string[] TownTypes =
        { "TOWN_SPECIAL", "TOWN_RANDOM_TYPE", "TOWN_NO_TYPE", "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_ACADEMY", "TOWN_DUNGEON",
          "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_FORTRESS", "TOWN_STRONGHOLD" };

    /// <summary>types.xml TownType value of a TOWN_* id, or null.</summary>
    static int? TownTypeValue(string race)
    {
        int i = Array.IndexOf(TownTypes, race);
        return i < 0 ? null : i;
    }

    /// <summary>PlayerColourSchemes.xdb: per PCOLOR_* id the PossesionMarker effect of each race scheme, in order.</summary>
    static Dictionary<string, List<string>> MarkerSchemes()
    {
        if (_markerSchemes != null) return _markerSchemes;
        _markerSchemes = new(StringComparer.Ordinal);
        const string table = "UI/RefTables/PlayerColourSchemes.xdb";
        try
        {
            if (Game.Instance.Fs.Exists(table))
                foreach (var item in Game.Instance.Xdb.Load(table).Root?.Elements().SelectMany(e => e.Elements("Item")) ?? Enumerable.Empty<System.Xml.Linq.XElement>())
                    if ((string?)item.Element("ID") is { Length: > 0 } id)
                        _markerSchemes[id] = item.Descendants("PossesionMarker")
                            .Select(m => (string?)m.Attribute("href") is { Length: > 0 } h ? XdbRef.Parse(h, table).Path : "")
                            .ToList();
        }
        catch (Exception e) { GD.PushWarning($"[H5] PlayerColourSchemes: {e.Message}"); }
        return _markerSchemes;
    }

    /// <summary><paramref name="cragYaw"/>: the turn of the CragTerrain surfaces against the node's (<see cref="CragYaw"/> minus the object's rotation).</summary>
    Node3D StaticNode(string model, int floor, float cragYaw = 0f)
    {
        var node = new Node3D();
        if (Mesh(model) is { } entry)
        {
            node.AddChild(new MeshInstance3D { Name = "Mesh", Mesh = entry.Mesh });
            if (entry.Crag != null && _cragMaterial[floor] is { } crag)
                node.AddChild(new MeshInstance3D
                {
                    Name = "CragTerrain", Mesh = entry.Crag, MaterialOverride = crag, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    Rotation = new Vector3(0f, cragYaw, 0f),
                });
            if (entry.Crag != null && entry.Ground != null && _cragMaterial[floor] is { } c2)
                node.AddChild(new MeshInstance3D { Name = "OnTerrain", Mesh = GroundMesh(entry.Ground, floor, c2), Rotation = new Vector3(0f, cragYaw, 0f) });
            else if (entry.Ground != null)
                node.AddChild(new MeshInstance3D { Name = "OnTerrain", Mesh = entry.Ground });
        }
        return node;
    }

    /// <summary>Model and animation set for an object in its current state.</summary>
    (string? Model, string? AnimSet) VisualFor(MapObject o, ObjState? os)
    {
        string? Href(XElement? root, string name, string file)
        {
            var h = (string?)root?.Element(name)?.Attribute("href");
            return string.IsNullOrEmpty(h) ? null : XdbRef.Parse(h, file).Path;
        }
        var shared = o.Shared;
        switch (o.Kind)
        {
            case ObjectKind.Monster:
            {
                // Random monsters are rolled by the engine; show the creature actually standing there.
                var creature = os?.Guards.FirstOrDefault()?.Creature ?? os?.Creature ?? o.Creature;
                if (creature != null && MonsterShared(creature) is { } ms && TryLoad(ms)?.Root is { } msr)
                    return (Href(msr, "Model", ms), Href(msr, "AnimSet", ms));
                break;
            }
            case ObjectKind.Treasure when os is { ResourceKind: >= 0 } && shared.Type.Contains("RANDOM", StringComparison.OrdinalIgnoreCase):
            {
                // Random resource piles show the resource the engine rolled.
                string[] files = { "Wood", "Ore", "Mercury", "Crystal", "Sulfur", "Gems", "Gold" };
                var res = $"MapObjects/{files[Math.Clamp(os.ResourceKind, 0, 6)]}.(AdvMapTreasureShared).xdb";
                if (TryLoad(res)?.Root is { } rr) return (Href(rr, "Model", res), Href(rr, "AnimSet", res));
                break;
            }
            case ObjectKind.Artifact when os?.ArtifactId is { } art:
            {
                // Every artifact names its map object (Artifacts.xdb ArtifactShared).
                const string table = "GameMechanics/RefTables/Artifacts.xdb";
                var item = Game.Instance.Xdb.Load(table).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == art);
                if (Href(item?.Element("obj"), "ArtifactShared", table) is { } ash && TryLoad(ash)?.Root is { } ar)
                    return (Href(ar, "Model", ash), Href(ar, "AnimSet", ash));
                break;
            }
            case ObjectKind.Town:
            {
                // A random town (TOWN_RANDOM_TYPE) shows the faction town the engine rolled for it.
                var file = shared.Path;
                var raw = shared.Raw;
                if (_session.S.Town(o.Index) is { } rolled && rolled.Type != shared.TownType
                    && TownSharedFiles.TryGetValue(rolled.Type, out var stock) && TryLoad(stock)?.Root is { } sr)
                    (file, raw) = (stock, sr);
                // AdvMapTownExterior is inline or a separate file (Orc_Stronghold).
                var exterior = raw?.Element("Exterior") is not { } ext ? null
                    : ext.Elements().FirstOrDefault() ?? (Href(raw, "Exterior", file) is { } ef ? TryLoad(ef)?.Root : null);
                // AdvMapTownExterior upgrades: town, +fort, +citadel, then the same with a mage guild,
                // then city and capital variants (order as authored in the stock towns).
                var upgrades = exterior?.Element("upgrades")?.Elements("Item").ToList();
                if (upgrades is { Count: > 0 })
                {
                    var t = _session.S.Town(o.Index);
                    int hall = t?.Level("TB_TOWN_HALL") ?? 1, fort = Math.Min(2, t?.Level("TB_FORT") ?? 0);
                    bool guild = (t?.Level("TB_MAGIC_GUILD") ?? 0) > 0;
                    int i = hall >= 4 ? 9 : hall >= 3 ? 6 + fort : (guild ? 3 : 0) + fort;
                    var item = upgrades[Math.Clamp(i, 0, upgrades.Count - 1)];
                    var exteriorFile = exterior!.Document?.Root == raw ? file : Href(raw, "Exterior", file) ?? file;
                    return (Href(item, "Model", exteriorFile), null);
                }
                if (!ReferenceEquals(raw, shared.Raw)) return (Href(raw, "Model", file), Href(raw, "AnimSet", file));
                break;
            }
        }
        return (shared.ModelPath, Href(shared.Raw, "AnimSet", shared.Path));
    }

    /// <summary>Stock town object per faction (MapObjects/*.(AdvMapTownShared).xdb).</summary>
    static readonly Dictionary<string, string> TownSharedFiles = new()
    {
        ["TOWN_HEAVEN"] = "MapObjects/Heaven.(AdvMapTownShared).xdb",
        ["TOWN_PRESERVE"] = "MapObjects/Preserve.(AdvMapTownShared).xdb",
        ["TOWN_ACADEMY"] = "MapObjects/Academy.(AdvMapTownShared).xdb",
        ["TOWN_DUNGEON"] = "MapObjects/Dungeon.(AdvMapTownShared).xdb",
        ["TOWN_NECROMANCY"] = "MapObjects/Necromancy.(AdvMapTownShared).xdb",
        ["TOWN_INFERNO"] = "MapObjects/Inferno.(AdvMapTownShared).xdb",
        ["TOWN_FORTRESS"] = "MapObjects/Fortress.(AdvMapTownShared).xdb",
        ["TOWN_STRONGHOLD"] = "MapObjects/Orc_Stronghold.(AdvMapTownShared).xdb",
    };

    static readonly Dictionary<string, string?> _monsterShared = new(StringComparer.OrdinalIgnoreCase);

    static string? MonsterShared(string creature)
    {
        if (_monsterShared.TryGetValue(creature, out var p)) return p;
        p = null;
        if (Arena.CreatureModels.CreatureFile(creature) is { } file && TryLoad(file)?.Root is { } root)
        {
            var h = (string?)root.Element("MonsterShared")?.Attribute("href");
            if (!string.IsNullOrEmpty(h)) p = XdbRef.Parse(h, file).Path;
        }
        return _monsterShared[creature] = p;
    }

    // ---------------------------------------------------------------- heroes

    public Character? HeroNode(int heroId) => _heroes.GetValueOrDefault(heroId);

    /// <summary>Creates/moves/removes a hero's node to match the state.</summary>
    public void SyncHero(H5.Adventure.State.HeroState h)
    {
        if (!h.Alive || h.Garrisoned || h.InSanctuary != null)
        {
            if (_heroes.Remove(h.Id, out var gone)) gone.QueueFree();
            return;
        }
        if (!_heroes.TryGetValue(h.Id, out var node))
        {
            node = BuildHero(h);
            if (node == null) return;
            _heroes[h.Id] = node;
        }
        if (node.GetParent() != _floors[h.Pos.Floor])
        {
            node.GetParent()?.RemoveChild(node);
            _floors[h.Pos.Floor].AddChild(node);
        }
        node.Position = StandPoint(h.Pos);
    }

    Character? BuildHero(H5.Adventure.State.HeroState h)
    {
        if (!Game.Instance.Heroes.TryGetValue(h.DefId, out var def) || TryLoad(def.SourcePath)?.Root is not { } shared)
        {
            GD.PushWarning($"[H5] hero {h.Id} '{h.DefId}': no shared hero descriptor");
            return null;
        }
        var charHref = (string?)shared.Element("HeroCharacterAdventure")?.Attribute("href");
        if (string.IsNullOrEmpty(charHref)) { GD.PushWarning($"[H5] hero {h.DefId}: no HeroCharacterAdventure"); return null; }
        var charPath = XdbRef.Parse(charHref, def.SourcePath).Path;
        if (TryLoad(charPath)?.Root is not { } character) { GD.PushWarning($"[H5] hero {h.DefId}: missing {charPath}"); return null; }
        var (model, set) = HeroVisual(character, charPath, _session.S.Players.Find(p => p.Index == h.Owner)?.Colour ?? "");
        if (model == null) return null;
        try
        {
            var c = CharacterBuilder.BuildFromModel(model, set, $"Hero_{h.Id}");
            if (AdventureScreen.Verbose) GD.Print($"[H5] hero {h.Id} {h.DefId} at {h.Pos}: model {model}, anims {string.Join(",", c.Player.GetAnimationList())}");
            c.SetMeta("hero", h.Id);
            var mapHero = Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Hero && o.Pos == h.Pos);
            c.Rotation = new Vector3(0, mapHero?.Rot ?? 0, 0);
            _heroMoveSpeed[h.Id] = set != null ? _anims.ReadAnimSet(set).FirstOrDefault(e => e.Kind == "move")?.MovementSpeed ?? 0 : 0;
            return c;
        }
        catch (Exception e)
        {
            GD.PushWarning($"[H5] hero model {model}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// A hero's adventure visual (HeroCharacterAdventure): the Character's ColourModels item for the owner's colour when
    /// it names an existing model, else its Model; AdvMapAnimSet, else ArenaAnimSet. The hero screen's stand (006c72e0)
    /// shows the same adventure visual.
    /// </summary>
    internal static (string? Model, string? Set) HeroVisual(XElement character, string charPath, string colour)
    {
        string? Href(XElement? e)
        {
            var v = (string?)e?.Attribute("href");
            return string.IsNullOrEmpty(v) ? null : XdbRef.Parse(v, charPath).Path;
        }
        var model = Href(character.Element("Model"));
        var variants = character.Element("ColourModels")?.Elements("Item").ToList();
        int ci = AdvColors.ColourModelIndex(colour);
        if (variants is { Count: > 0 } && ci < variants.Count && Href(variants[ci]) is { } coloured && Game.Instance.Fs.Exists(coloured))
            model = coloured;
        return (model, Href(character.Element("AdvMapAnimSet")) ?? Href(character.Element("ArenaAnimSet")));
    }

    readonly Dictionary<int, float> _heroMoveSpeed = new();

    /// <summary>The move clip's authored MovementSpeed (world units per second), or a default.</summary>
    public float HeroSpeed(int heroId) => _heroMoveSpeed.TryGetValue(heroId, out var s) && s > 0.1f ? s : 3.5f;

    /// <summary>The hero selection symbol (AdvMapHeroShared Selection, projected on the terrain).</summary>
    public void ShowSelection(H5.Adventure.State.HeroState? h)
    {
        // The ring is a child of the hero node and may already be gone with it.
        if (_selection != null && IsInstanceValid(_selection)) _selection.QueueFree();
        _selection = null;
        if (h == null || !Game.Instance.Heroes.TryGetValue(h.DefId, out var def) || TryLoad(def.SourcePath)?.Root is not { } shared) return;
        var href = (string?)shared.Element("Selection")?.Attribute("href");
        if (string.IsNullOrEmpty(href) || Mesh(XdbRef.Parse(href, def.SourcePath).Path) is not { } entry) return;
        _selection = new MeshInstance3D { Name = "Selection", Mesh = SelfLitDecal((entry.Mesh, entry.Model)), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        if (HeroNode(h.Id) is { } hn) hn.AddChild(_selection);
        _selection.Position = new Vector3(0, 0.05f, 0);
    }

    // ---------------------------------------------------------------- path markers

    /// <summary>One step of a plotted path: tile and marker kind.</summary>
    public enum Marker { Available, Gray, Contested }

    readonly Dictionary<string, (ArrayMesh Mesh, ModelAsset Model)?> _plotCache = new();

    /// <summary>
    /// Shows a plotted path with the original HeroPlotitng markers for the hero's town type
    /// (TownTypesInfo plotting): Point* along the way, Target* at the end; Available (green)
    /// for steps reachable this turn, Gray for later days, Contested (red) when the target is a fight.
    /// </summary>
    /// <summary>The shown route markers with their tiles, in route order (for <see cref="PassPath"/>).</summary>
    readonly List<(Tile Tile, Node3D Node)> _pathNodes = new();

    /// <param name="ghost">A ghost's route: 00ce9a80 returns TownTypesInfo GhostPlotting (+0x68) instead of plotting when the
    /// army's vf 0x30 (its ghost) is set.</param>
    public void ShowPath(string townType, IReadOnlyList<(Tile Tile, Marker Kind)> steps, bool ghost = false)
    {
        foreach (var c in _pathRoot.GetChildren()) c.QueueFree();
        _pathNodes.Clear();
        for (int i = 0; i < steps.Count; i++)
        {
            bool last = i == steps.Count - 1;
            var (tile, kind) = steps[i];
            if (PlotMesh(townType, last, kind, ghost) is not { } entry) continue;
            var node = new MeshInstance3D { Mesh = entry.Mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            // Markers are projected on the terrain in the original; lifted a little so the
            // tile-centre height (bilinear) never puts them under the actual triangles.
            node.Position = StandPoint(tile) + new Vector3(0, 0.3f, 0);
            if (!last)
            {
                // Points are oriented along the path towards the next step.
                var next = steps[i + 1].Tile;
                node.Rotation = new Vector3(0, Mathf.Atan2(next.Y - tile.Y, next.X - tile.X), 0);
            }
            _pathRoot.AddChild(node);
            _pathNodes.Add((tile, node));
        }
    }

    public void ClearPath()
    {
        foreach (var c in _pathRoot.GetChildren()) c.QueueFree();
        _pathNodes.Clear();
    }

    /// <summary>
    /// The walk passes a route cell: its marker (the first shown one on that cell) goes. The route display 005b08e0 skips
    /// the route entries whose arrival time (IAdvMapMovable vfunc 0x14(i)) is earlier than now + 200 ms (display +0xc8).
    /// </summary>
    public void PassPath(Tile t)
    {
        int i = _pathNodes.FindIndex(e => e.Tile == t);
        if (i < 0) return;
        var n = _pathNodes[i].Node;
        _pathNodes.RemoveAt(i);
        if (IsInstanceValid(n)) n.QueueFree();
    }

    (ArrayMesh Mesh, ModelAsset Model)? PlotMesh(string townType, bool target, Marker kind, bool ghost = false)
    {
        var key = $"{townType}|{target}|{kind}|{ghost}";
        if (_plotCache.TryGetValue(key, out var cached)) return cached;
        const string table = "GameMechanics/RefTables/TownTypesInfo.xdb";
        string field = (target ? "Target" : "Point") + kind switch { Marker.Available => "Available", Marker.Contested => "Contested", _ => "Gray" };
        string? PathFor(string type)
        {
            var item = Game.Instance.Xdb.Load(table).Root!.Element("objects")!.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == type);
            var h = (string?)item?.Element("obj")?.Element(ghost ? "GhostPlotting" : "plotting")?.Element(field)?.Attribute("href");
            return string.IsNullOrEmpty(h) ? null : XdbRef.Parse(h, table).Path;
        }
        // Heroes without a town of their own (neutral races) fall back to the Haven markers.
        (ArrayMesh Mesh, ModelAsset Model)? result = null;
        if (Mesh(PathFor(townType) ?? PathFor("TOWN_HEAVEN")) is { } r) result = (SelfLitDecal((r.Mesh, r.Model)), r.Model);
        return _plotCache[key] = result;
    }

    // As the StandardMaterial3D it replaces (unshaded, additive, both sides, no depth write, no repeat), times the fog of
    // war: model surfaces are scaled by w in the exe's vertex shaders (table 00f715b0), so a route drawn through the
    // unexplored black does not glow there.
    static Shader? _selfLitDecalShader;
    static Shader SelfLitDecalShader => _selfLitDecalShader ??= new Shader
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, cull_disabled, depth_draw_never;
            #define H5_SCREEN_BLEND
            #include "res://src/Render/H5Lit.gdshaderinc"
            uniform sampler2D tex : source_color, filter_linear_mipmap, repeat_disable;
            uniform bool has_tex = false;
            varying float war;
            void vertex() { war = h5_warfog_at((MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz); }
            void fragment() {
                vec4 t = has_tex ? texture(tex, UV) : vec4(1.0);
                // Added on the target in gamma space as D3D9 does (h5_blend_add; Forward+ alone adds in linear space).
                vec3 add = h5_gamma(t.rgb) * war;
                ALBEDO = h5_blend_add(OUTPUT_IS_SRGB ? add : add * t.a, H5_SCREEN_DST);
                ALPHA = OUTPUT_IS_SRGB ? t.a : 1.0;
            }
            """,
    };

    /// <summary>
    /// Path markers and hero selection symbols are L_SELFILLUM / AM_OVERLAY decals whose DXT3
    /// textures are fully opaque bright shapes on black (alpha 255 everywhere): drawn additively,
    /// unlit, without depth writes.
    /// </summary>
    static ArrayMesh SelfLitDecal((ArrayMesh Mesh, ModelAsset Model) r)
    {
        var mesh = (ArrayMesh)r.Mesh.Duplicate();
        for (int i = 0; i < mesh.GetSurfaceCount(); i++)
        {
            var tex = r.Model.Materials.ElementAtOrDefault(i)?.DiffuseTexture is { } d ? Game.Instance.LoadTexture(d) : null;
            var mat = new ShaderMaterial { Shader = SelfLitDecalShader, RenderPriority = 10 };
            mat.SetShaderParameter("tex", tex);
            mat.SetShaderParameter("has_tex", tex != null);
            mesh.SurfaceSetMaterial(i, mat);
        }
        return mesh;
    }

    // ---------------------------------------------------------------- fog of war

    /// <summary>Render layer formerly used by the fog-of-war overlay quad (kept for camera masks).</summary>
    public const uint ShroudLayer = 1u << 1;
    /// <summary>Render layer of the sky dome (left out of the puzzle map's view from above).</summary>
    public const uint SkyLayer = 1u << 2;

    // Fog of war as H5_Game.exe draws it: no overlay or texture layer, but a per-vertex darkening of
    // every lit mesh (H5Lit.gdshaderinc h5_warfog_at). The controller FUN_005b1260 polls the human
    // player's explored array every frame; a change rebuilds the corner grid (WarFogGrid,
    // FUN_005b0f80), the previous grid becomes B, the new one A, and t runs linearly from 0 to 1 over
    // 1000 ms (elapsed * 0.001, DAT_00e155ac). Changes during a fade wait for it to end. Switching
    // floor (another explored array) snaps: A = B = new grid.
    ImageTexture? _fogA, _fogB;
    byte[]? _fogGridA, _fogGridB;
    int _fogW, _fogH, _fogFloor = -1;
    bool[]? _fogBits;
    bool _fogFading;
    ulong _fogStart;
    float _fogT;

    /// <summary>Set while a view that shows the map without fog of war is open (puzzle map).</summary>
    public bool SuppressWarFog { get; set; }

    /// <summary>
    /// The fog grid the screen reads instead of the player's explored tiles (player vf 0x19c = 004fb7d0 → 004fbf80: the ghost
    /// layer +0xc8 while the player is in ghost mode, state 2); null = the explored tiles (+0xbc).
    /// </summary>
    public Func<int, bool[]?>? FogLayer { get; set; }

    /// <summary>The fog grid the screen shows for floor <paramref name="f"/> (row-major, the map's width): the ghost layer in
    /// ghost mode (none seen yet = all unexplored), else the player's explored tiles.</summary>
    public bool[] FogBits(int f) => ExploredBits(f);

    bool[]? Layer(int f)
    {
        if (FogLayer != null) return FogLayer(f);
        var player = _session.Human;
        return f < player.Explored.Count ? player.Explored[f] : null;
    }

    ReadOnlySpan<bool> ExploredSpan(int f)
    {
        int n = Map.TilesX * Map.TilesY;
        if (Layer(f) is { } bits && bits.Length >= n) return bits.AsSpan(0, n);
        return _noBits.Length == n ? _noBits : _noBits = new bool[n];
    }

    bool[] _noBits = Array.Empty<bool>();

    bool[] ExploredBits(int f)
    {
        int n = Map.TilesX * Map.TilesY;
        if (Layer(f) is { } bits && bits.Length >= n) return bits[..n];
        return new bool[n];
    }

    void SnapWarFog()
    {
        _fogFloor = Floor;
        _fogBits = ExploredBits(Floor);
        _fogGridA = WarFogGrid.Build(_fogBits, Map.TilesX, Map.TilesY, out _fogW, out _fogH);
        _fogGridB = _fogGridA;
        using var img = Image.CreateFromData(_fogW, _fogH, false, Image.Format.R8, _fogGridA);
        if (_fogA == null || _fogA.GetWidth() != _fogW || _fogA.GetHeight() != _fogH)
        {
            _fogA?.Dispose(); _fogB?.Dispose();
            _fogA = ImageTexture.CreateFromImage(img);
            _fogB = ImageTexture.CreateFromImage(img);
        }
        else { _fogA.Update(img); _fogB!.Update(img); }
        _fogT = 0;
        _fogFading = false;
    }

    void PublishWarFog()
    {
        if (RevealAll || SuppressWarFog || _fogA == null) { Render.H5Lighting.DisableWarFog(); return; }
        Render.H5Lighting.SetWarFog(_fogA, _fogB!, _fogT, _fogW, _fogH, _fogGridA!, _fogGridB!);
    }

    /// <summary>Re-publishes the fog of war (after the light was applied, a floor switch or a closed view).</summary>
    public void RefreshShroud()
    {
        if (_fogFloor != Floor || _fogA == null) SnapWarFog();
        PublishWarFog();
    }

    public override void _Process(double delta)
    {
        if (_terrainHolesDirty) { _terrainHolesDirty = false; ApplyTerrainHoles(); }
        FollowCameraWithSkyDome();
        PauseOffscreenAnimations(delta);
        // Hidden behind the town screen: the town scene owns the shader globals.
        if (_fogA == null && IsVisibleInTree() && Render.H5Lighting.Owner == this) UpdatePointLights();
        if (_fogA == null || !IsVisibleInTree()) return;
        // An overlay with its own 3D scene (dialog scene, hero screen stand) owns the shader globals:
        // the fog-of-war grid is in map space and would darken that scene (black actors). Once it is
        // gone (or after the town / a battle), the map's light and fog of war come back.
        if (Render.H5Lighting.OwnedByOther(this)) return;
        if (Render.H5Lighting.Owner != this) { ApplyLight(); return; }
        UpdatePointLights();
        if (_fogFloor != Floor) SnapWarFog();
        ulong now = Time.GetTicksMsec();
        if (_fogFading)
        {
            ulong elapsed = now - _fogStart;
            _fogT = Math.Clamp(elapsed * 0.001f, 0f, 1f);
            if (elapsed > 1000) _fogFading = false;
        }
        else
        {
            // Compared in place: copying the explored bits every frame only made garbage.
            if (!ExploredSpan(Floor).SequenceEqual(_fogBits))
            {
                var bits = ExploredBits(Floor);
                _fogBits = bits;
                var grid = WarFogGrid.Build(bits, Map.TilesX, Map.TilesY, out _, out _);
                using (var prev = Image.CreateFromData(_fogW, _fogH, false, Image.Format.R8, _fogGridA!)) _fogB!.Update(prev);
                using (var next = Image.CreateFromData(_fogW, _fogH, false, Image.Format.R8, grid)) _fogA!.Update(next);
                _fogGridB = _fogGridA;
                _fogGridA = grid;
                _fogT = 0;
                _fogFading = true;
                _fogStart = now;
            }
        }
        PublishWarFog();
    }

    public bool IsExplored(Tile t)
    {
        if (RevealAll) return true;
        return t.Floor >= 0 && Layer(t.Floor) is { } bits && t.Y * Map.TilesX + t.X < bits.Length && bits[t.Y * Map.TilesX + t.X];
    }
}
