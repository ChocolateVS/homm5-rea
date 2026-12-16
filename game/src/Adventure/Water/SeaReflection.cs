using Godot;

namespace H5Reborn.Adventure.Water;

/// <summary>
/// The water's reflection target. H5_Game.exe (frame draw 00c465c0, with gfx_water_reflection on — the default,
/// global 0x0103fe68) creates a second render target and, in 00c45680, when water draws are visible: averages the
/// height of the visible water vertices (1.5 for the sea), builds the mirror about that height (z → 2h − z), clips to
/// the water's screen region, clears the target with the distance-fog colour and draws the scene's material groups
/// into it with the mirrored view (00c44c70, every group: the sky dome too, a scene object added by its ctor
/// 00b24d50); the water's pass 0x65 then samples it at screen coordinates.
/// Here: a SubViewport on the same world with a camera mirrored about the water height. A proper (det +1) camera
/// gives the mirror image flipped left-right; the sea shader samples it with x flipped back. Geometry below the
/// water is left out of the mirrored view by <c>h5_reflect_clipped</c> (H5Lit.gdshaderinc: only a camera below the
/// water discards it, so the main view is unaffected); the sea surface itself is on <see cref="SeaSurface.SeaLayer"/>,
/// which the mirrored camera does not draw. The target follows the main viewport's size (half of it in the web
/// build, to keep the extra scene pass affordable there) and is rendered only while the sea is on screen.
/// </summary>
public partial class SeaReflection : Node3D
{
    readonly List<ShaderMaterial> _mats = new();
    readonly float _height;
    readonly Aabb _box;
    SubViewport? _vp;
    Camera3D? _cam;
    VisibleOnScreenNotifier3D? _vis;
    static int _suspended;
    /// <summary>The reflections in the tree, newest last: the newest one's clip height is the shader global (a town
    /// screen's water opened over the adventure map's sea; closing it gives the sea's back).</summary>
    static readonly List<SeaReflection> _live = new();

    /// <summary>
    /// 00c45680 clips the mirrored view with the world plane (0, 0, 1, 0.2 − h) (0x00e12ff8 = 0.2): what lies more
    /// than 0.2 below the mirror height is left out, the band just under the water is kept. The plane goes into the
    /// mirrored view's projection as an oblique clip row (plane · 1e-4, 0x00e3dee4); only when its view-space z is
    /// negative (a view looking up, which the adventure camera's pitch never gives) is (0, 0, −1, h) used instead.
    /// </summary>
    const float ClipBelow = 0.2f;

    /// <summary>
    /// The clip height is a process-wide shader global: a 3D view of another world drawn over the adventure map (the
    /// hero screen's interface map) suspends it while it is open, or its models are cut at the map's sea level.
    /// </summary>
    public static void Suspend(bool on)
    {
        _suspended += on ? 1 : -1;
        PushClip();
    }

    static void PushClip() =>
        RenderingServer.GlobalShaderParameterSet("h5_reflect_clip",
            _live.Count > 0 && _suspended == 0 ? _live[^1]._height - ClipBelow : -1e9f);

    public SeaReflection(ShaderMaterial mat, float height, Aabb box) { _mats.Add(mat); _height = height; _box = box; }
    public SeaReflection() : this(new ShaderMaterial(), 0f, default) { }

    /// <summary>Another water material drawn with this target (00c45680 makes one target for all visible water).</summary>
    public void Bind(ShaderMaterial mat)
    {
        _mats.Add(mat);
        if (_vp != null) BindTarget(mat);
    }

    void BindTarget(ShaderMaterial mat)
    {
        mat.SetShaderParameter("reflection", _vp!.GetTexture());
        mat.SetShaderParameter("has_reflection", true);
    }

    public override void _Ready()
    {
        _vp = new SubViewport
        {
            Name = "Target", RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Msaa3D = Viewport.Msaa.Disabled,
            HandleInputLocally = false, GuiDisableInput = true, AudioListenerEnable3D = false, PhysicsObjectPicking = false,
        };
        _cam = new Camera3D { Name = "Mirror", Current = true };
        _vp.AddChild(_cam);
        AddChild(_vp);
        _vis = new VisibleOnScreenNotifier3D { Name = "OnScreen", Aabb = _box };
        AddChild(_vis);
        foreach (var m in _mats) BindTarget(m);
    }

    public override void _EnterTree()
    {
        _live.Add(this);
        PushClip();
    }

    public override void _ExitTree()
    {
        _live.Remove(this);
        PushClip();
    }

    Godot.Environment? _envSrc, _env;
    Vector3 _envFog;

    /// <summary>The main view's environment with its background replaced by the fog colour: 00c45680 copies the draw
    /// context's fog block (+0x9c, 7 dwords: colour, MinDist, MaxDist, MinZ, MaxZ) into the reflection's context
    /// (009aeb10) and clears the target with that colour (00464dd0 → 009af860: Clear(target | z, colour, 1.0)).</summary>
    Godot.Environment? MirrorEnvironment(Camera3D main)
    {
        var src = main.Environment ?? GetWorld3D()?.Environment;
        if (src == null) return null;
        var fog = Render.H5Lighting.FogColor;
        if (_env == null || _envSrc != src || _envFog != fog)
        {
            _env = (Godot.Environment)src.Duplicate();
            _env.BackgroundMode = Godot.Environment.BGMode.Color;
            _env.BackgroundColor = new Color(fog.X, fog.Y, fog.Z);
            _envSrc = src; _envFog = fog;
        }
        return _env;
    }

    public override void _Process(double delta)
    {
        if (_vp == null || _cam == null) return;
        var main = GetViewport()?.GetCamera3D();
        bool on = main != null && IsVisibleInTree() && (_vis?.IsOnScreen() ?? true);
        _vp.RenderTargetUpdateMode = on ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.Disabled;
        if (!on) return;
        var size = GetViewport().GetVisibleRect().Size;
        if (OS.HasFeature("web")) size *= 0.5f;
        var isz = new Vector2I(Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y));
        if (_vp.Size != isz) _vp.Size = isz;
        // Mirror about y = h: position (x, 2h − y, z); basis (−M·right, M·up, M·back), M = diag(1, −1, 1).
        var t = main!.GlobalTransform;
        Vector3 M(Vector3 v) => new(v.X, -v.Y, v.Z);
        var b = new Basis(-M(t.Basis.X), M(t.Basis.Y), M(t.Basis.Z));
        _cam.GlobalTransform = new Transform3D(b, new Vector3(t.Origin.X, 2f * _height - t.Origin.Y, t.Origin.Z));
        _cam.Projection = main.Projection;
        _cam.KeepAspect = main.KeepAspect;
        _cam.Fov = main.Fov;
        _cam.Size = main.Size;
        _cam.Near = main.Near;
        _cam.Far = main.Far;
        _cam.HOffset = -main.HOffset;
        _cam.VOffset = main.VOffset;
        _cam.Environment = MirrorEnvironment(main);
        _cam.Attributes = main.Attributes;
        _cam.CullMask = main.CullMask & ~SeaSurface.SeaLayer;
        Effects.ParticleGammaPass.Attach(_cam);
    }
}
