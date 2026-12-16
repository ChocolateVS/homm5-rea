using System.Globalization;
using System.Xml.Linq;
using Godot;

namespace H5Reborn.Render;

/// <summary>
/// Scene lighting parameters for the original renderer reproduction (H5Lit shaders):
/// the AmbientLight record's colours and sun direction, plus its DistanceFog/HeightFog,
/// published as global shader uniforms. Each 3D scene calls <see cref="Apply"/> when it
/// becomes active (scenes are shown one at a time).
///
/// From H5_Game.exe: per-vertex colours are Ambient + (Light − Ambient)·max(N·L,0) + (Shade − Ambient)·max(−N·L,0)
/// (Incident replaces Light inside cast shadows), clamped, and the pixel shader outputs
/// saturate(4·tex·colour·c29) with c29 = 1 for a material whose texture is loaded (<see cref="LightScale"/>).
/// Fog: FUN_009add40 / FUN_009ade70.
/// </summary>
public static class H5Lighting
{
    /// <summary>
    /// The pixel shaders' factor, the same for every light record (docs/rules/AUDIT_COMBAT_UI.md, light scale row).
    /// Chain in H5_Game.exe: FUN_00b77910 gives the scene Ambient and the differences Light − Ambient, Shade − Ambient,
    /// IncidentShadow − Ambient; the vertex colour kernel has scale 1 (FUN_00cf88f0 / 00cf92c0: byte = sat(256·colour));
    /// the vertex shader multiplies by the fog of war and c29 (FUN_00896430: the draw record's colour, which
    /// CGenericMaterial FUN_00899720 leaves at 1 unless the texture is not loaded yet — then the placeholder texture is
    /// drawn with the Texture record's AverageColor — times an optional colour node, absent on database materials, and
    /// the object's fade); both lit pixel shaders multiply by 4 (ps_1_1 mul_x4_sat, ps_2_0 c7.x = 4 from FUN_00896500;
    /// FUN_00896750 picks ps_2_0 by the device level, the factor is the same).
    /// Whitening does nothing in the game: the record's post-load virtual FUN_00c7ebd0(bool) multiplies the four colours
    /// of a non-Whitening record by 0.25 only when its argument is false, and the only database the exe creates
    /// (NDb::CEditorDatabase, FUN_00826c20 → 00c6e0f0) calls it with true (00c6c476 / 00c6dc69); the false caller
    /// (NDb::CGameDatabase, 009d3b46) is never constructed (its factory FUN_009d4500 has no reference).
    /// </summary>
    public const float LightScale = 4f;

    /// <summary>The output factor for a light record: <see cref="LightScale"/> for all of them.</summary>
    public static float ScaleFor(XElement? light) => LightScale;

    static bool _registered;

    /// <summary>
    /// Registers the global shader parameters (once). Materials built before them would be updated against missing
    /// globals (a warning per material and parameter every rendering update) until the first <see cref="Apply"/>.
    /// </summary>
    public static void EnsureRegistered() => Register();

    static void Register()
    {
        if (_registered) return;
        _registered = true;
        void Add(string name, RenderingServer.GlobalShaderParameterType type, Variant value)
        {
            // Registered once per process (GlobalShaderParameterGetList is editor-only).
            RenderingServer.GlobalShaderParameterAdd(name, type, value);
        }
        Add("h5_reflect_clip", RenderingServer.GlobalShaderParameterType.Float, -1e9f);
        Add("h5_sun_dir", RenderingServer.GlobalShaderParameterType.Vec3, new Vector3(0.5f, 0.7f, 0.5f).Normalized());
        Add("h5_light_color", RenderingServer.GlobalShaderParameterType.Vec3, new Vector3(0.35f, 0.35f, 0.35f));
        Add("h5_ambient_color", RenderingServer.GlobalShaderParameterType.Vec3, new Vector3(0.2f, 0.2f, 0.2f));
        Add("h5_shade_color", RenderingServer.GlobalShaderParameterType.Vec3, new Vector3(0.15f, 0.15f, 0.15f));
        Add("h5_incident_color", RenderingServer.GlobalShaderParameterType.Vec3, new Vector3(0.15f, 0.15f, 0.15f));
        Add("h5_light_scale", RenderingServer.GlobalShaderParameterType.Float, LightScale);
        Add("h5_fog_params", RenderingServer.GlobalShaderParameterType.Vec4, new Vector4(1000, 2000, -10000, -10001));
        Add("h5_fog_color", RenderingServer.GlobalShaderParameterType.Vec3, Vector3.Zero);
        Add("h5_fog_enabled", RenderingServer.GlobalShaderParameterType.Float, 0f);
        // Kept in statics: a global shader parameter holds no reference, and a texture only the .NET finalizer frees has
        // its RID freed off the render thread.
        using (var one = Image.CreateFromData(1, 1, false, Image.Format.R8, new byte[] { 255 })) _white = ImageTexture.CreateFromImage(one);
        Add("h5_warfog_a", RenderingServer.GlobalShaderParameterType.Sampler2D, _white);
        Add("h5_warfog_b", RenderingServer.GlobalShaderParameterType.Sampler2D, _white);
        Add("h5_warfog", RenderingServer.GlobalShaderParameterType.Vec4, Vector4.Zero);
        _pointLights = PointLightTexture(Array.Empty<PointLight>(), Vector3.One);
        Add("h5_point_lights", RenderingServer.GlobalShaderParameterType.Sampler2D, _pointLights);
        Add("h5_point_light_count", RenderingServer.GlobalShaderParameterType.Float, 0f);
    }

    /// <summary>A point light in Godot world space (2 units per map tile): position, Radius and Color as authored.</summary>
    public readonly record struct PointLight(Vector3 Position, float Radius, Vector3 Color);

    /// <summary>Most lights one frame can carry: the light texture's largest width. The original keeps the lights in
    /// growable lists and has no limit (00cfa830 walks the whole lists at state +0x68 and +0x74); this many are never
    /// in one view (the largest stock / MMH 5.5 arena map has 52, the adventure map publishes those in the view only).</summary>
    public const int MaxPointLights = 2048;

    /// <summary>
    /// The scene's static point lights (map objects' "pointLights") for the H5Lit shaders; <see cref="Apply"/> clears them,
    /// so call it after that. From H5_Game.exe: the light list of the lighting state (+0x68, 0x20 per light: position, radius,
    /// colour, filled by FUN_00cf9060) keeps (DymanicLightsModifications · Color)³ (state +0xa4); every lit vertex of an
    /// object whose box the light's sphere reaches (FUN_00cfa830) gets, per light (FUN_00cf9550 / SSE FUN_00cf96c0, then the
    /// MMX kernel FUN_00cf8c20), max(N·D, 0) · (1 − d²/R²) / (64·d²/R² + 0.25) · colour³ added up with saturation, and the
    /// finished vertex colours (lit and shadowed) become cbrt(colour³ + sum) (FUN_00cf8f30, table DAT_010c5990 built at
    /// 00c14570 as 255·(i/16384)^(1/3)). Placement: a map object's pointLights (serializer 00a082d0) become
    /// NVisit::CRenderCmdPointLight commands (FUN_008bb9c0, ctor 008bd900) and FUN_00b19750 puts the light at the object's
    /// scene node translation + Pos — not rotated or scaled by the object — with Radius and Color as written.
    /// Not ported: objects drawn skinned, or with their flag byte set, take one direction for the whole object instead
    /// (FUN_00cf9880 → kernel FUN_00cf8d80): with C, r the object's bounding sphere, t = |L−C|² + 0.25·r²,
    /// strength = max(0, R² − t)/R² / (64·t/R² + 0.25), every vertex gets max(N·normalize(L−C), 0) · strength · colour³.
    /// Ours lights every vertex by its own position.
    /// </summary>
    public static void SetPointLights(IReadOnlyList<PointLight> lights, XElement? light)
    {
        Register();
        var mod = light?.Element("DymanicLightsModifications") is { } m
            ? new Vector3(F(m.Element("x"), 1), F(m.Element("y"), 1), F(m.Element("z"), 1)) : Vector3.One;
        if (lights.Count > MaxPointLights) GD.PushWarning($"H5Lighting: {lights.Count} point lights, only the first {MaxPointLights} are drawn");
        var old = _pointLights;
        _pointLights = PointLightTexture(lights, mod);
        RenderingServer.GlobalShaderParameterSet("h5_point_lights", _pointLights);
        old?.Dispose();   // on this (main) thread, not the finalizer's
        RenderingServer.GlobalShaderParameterSet("h5_point_light_count", (float)Math.Min(lights.Count, MaxPointLights));
    }

    static ImageTexture? _white;
    static ImageTexture? _pointLights;   // kept alive: the global parameter holds no reference of its own

    /// <summary>Width × 2 float texels (width: a power of two from 64 that holds the lights): row 0 = position and
    /// radius, row 1 = (modification · colour)³.</summary>
    static ImageTexture PointLightTexture(IReadOnlyList<PointLight> lights, Vector3 mod)
    {
        int width = 64;
        while (width < Math.Min(lights.Count, MaxPointLights)) width *= 2;
        var data = new float[width * 2 * 4];
        for (int i = 0; i < Math.Min(lights.Count, MaxPointLights); i++)
        {
            var l = lights[i];
            data[i * 4] = l.Position.X; data[i * 4 + 1] = l.Position.Y; data[i * 4 + 2] = l.Position.Z; data[i * 4 + 3] = l.Radius;
            int c = (width + i) * 4;
            for (int k = 0; k < 3; k++) { float v = mod[k] * l.Color[k]; data[c + k] = v * v * v; }
        }
        var bytes = new byte[data.Length * 4];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        using var img = Image.CreateFromData(width, 2, false, Image.Format.Rgbaf, bytes);
        return ImageTexture.CreateFromImage(img);
    }

    public readonly record struct Fog(bool Enabled, Vector3 Color, float MinDist, float MaxDist, float MinZ, float MaxZ);

    /// <summary>Direction towards the sun in Godot space from the record's Pitch/Yaw (degrees, source Z-up).</summary>
    public static Vector3 SunDirection(float pitchDeg, float yawDeg)
    {
        float p = Mathf.DegToRad(pitchDeg), y = Mathf.DegToRad(yawDeg);
        var src = new Vector3(Mathf.Cos(p) * Mathf.Cos(y), Mathf.Cos(p) * Mathf.Sin(y), Mathf.Sin(p));
        return new Vector3(src.X, src.Z, -src.Y).Normalized();
    }

    static ulong _ownerId;

    /// <summary>
    /// The scene whose light the globals hold (the last <see cref="Apply"/> caller). Overlays that bring
    /// their own 3D scene (dialog scenes, the hero screen stand, the town) take the globals over while
    /// the adventure map stays in the tree underneath; the map must not publish its fog of war then.
    /// </summary>
    public static Node? Owner => _ownerId != 0 && GodotObject.InstanceFromId(_ownerId) is Node n && GodotObject.IsInstanceValid(n) ? n : null;

    /// <summary>True while another scene than <paramref name="self"/> owns the globals and is still shown.</summary>
    public static bool OwnedByOther(Node self) =>
        Owner is { } o && o != self && o.IsInsideTree() && (o is not Node3D n3 || n3.IsVisibleInTree());

    /// <summary>Publishes an AmbientLight record (and its fog) to the shaders.</summary>
    public static void Apply(XElement? light, string? lightFile, Func<string, XElement?>? resolve = null, Node? owner = null)
    {
        Register();
        _ownerId = owner?.GetInstanceId() ?? 0;
        // No record: the exe's own colours (FUN_00b77910, null record: Ambient 0.25, Light − Ambient 0.25, the other
        // differences 0), i.e. Light 0.5 and Ambient = Shade = IncidentShadow 0.25.
        Vector3 V(string n, float d)
        {
            if (light == null) d = n == "LightColor" ? 0.5f : 0.25f;
            var e = light?.Element(n);
            return e == null ? new Vector3(d, d, d) : new Vector3(F(e.Element("x"), d), F(e.Element("y"), d), F(e.Element("z"), d));
        }
        RenderingServer.GlobalShaderParameterSet("h5_light_color", V("LightColor", 0.35f));
        RenderingServer.GlobalShaderParameterSet("h5_ambient_color", V("AmbientColor", 0.2f));
        RenderingServer.GlobalShaderParameterSet("h5_shade_color", V("ShadeColor", 0.15f));
        RenderingServer.GlobalShaderParameterSet("h5_incident_color", V("IncidentShadowColor", 0.15f));
        RenderingServer.GlobalShaderParameterSet("h5_sun_dir", SunDirection(F(light?.Element("Pitch"), 45), F(light?.Element("Yaw"), 45)));
        RenderingServer.GlobalShaderParameterSet("h5_light_scale", ScaleFor(light));
        SetFog(ReadFog(light, lightFile, resolve));
        RenderingServer.GlobalShaderParameterSet("h5_point_light_count", 0f);
        // Fog of war belongs to the adventure map only; it re-enables it after applying its light.
        DisableWarFog();
    }

    /// <summary>
    /// Fog-of-war grids for the H5Lit shaders (see AdvWorld fog of war): <paramref name="a"/> the newest,
    /// <paramref name="b"/> the previous one, crossfaded by <paramref name="t"/> (A weight); sizes are
    /// nextPow2 + 1 texels per side.
    /// </summary>
    public static void SetWarFog(Texture2D a, Texture2D b, float t, int gridW, int gridH, byte[] gridA, byte[] gridB)
    {
        Register();
        _warA = gridA; _warB = gridB; _warT = t; _warW = gridW; _warH = gridH;
        RenderingServer.GlobalShaderParameterSet("h5_warfog_a", a);
        RenderingServer.GlobalShaderParameterSet("h5_warfog_b", b);
        RenderingServer.GlobalShaderParameterSet("h5_warfog", new Vector4(t, 1, gridW - 2, gridH - 2));
    }

    // The same grids on the CPU, for what the exe darkens there instead of in a vertex shader (particles).
    static byte[]? _warA, _warB;
    static float _warT;
    static int _warW, _warH;

    /// <summary>
    /// Fog-of-war brightness (0..1; 1 without fog of war) at a world position, as the shaders' h5_warfog_at: the exe's
    /// per-point query of the transparent renderer (FUN_00cf9a80, vtable slot 0087e370: value = A·t + B·(1 − t) from
    /// the sampler FUN_00cf9420; an empty answer — no fog of war — counts as 1 in the particle effect 00bf4e80).
    /// </summary>
    public static float WarFogAt(Vector3 world)
    {
        if (_warA == null || _warB == null) return 1f;
        float cx = world.X * 0.5f, cy = -world.Z * 0.5f;   // 2 world units per tile; map +y is world -Z
        return H5.Adventure.Map.WarFogGrid.Sample(_warA, _warW, _warH, cx, cy) * _warT
             + H5.Adventure.Map.WarFogGrid.Sample(_warB, _warW, _warH, cx, cy) * (1f - _warT);
    }

    public static void DisableWarFog()
    {
        Register();
        _warA = _warB = null;
        RenderingServer.GlobalShaderParameterSet("h5_warfog", Vector4.Zero);
    }

    /// <summary>Colour of the distance fog last set (black when the light has none): the exe's draw-context fog block,
    /// which the water reflection target is also cleared with (00c45680, see SeaReflection).</summary>
    public static Vector3 FogColor { get; private set; }

    public static void SetFog(Fog fog)
    {
        Register();
        FogColor = fog.Color;
        RenderingServer.GlobalShaderParameterSet("h5_fog_enabled", fog.Enabled ? 1f : 0f);
        RenderingServer.GlobalShaderParameterSet("h5_fog_color", fog.Color);
        RenderingServer.GlobalShaderParameterSet("h5_fog_params", new Vector4(fog.MinDist, fog.MaxDist, fog.MinZ, fog.MaxZ));
        Effects.ParticleGammaPass.FogEnabled = fog.Enabled;
        Effects.ParticleGammaPass.FogParams = new Vector4(fog.MinDist, fog.MaxDist, fog.MinZ, fog.MaxZ);
    }

    /// <summary>
    /// The record's DistanceFog (colour, MinDist, MaxDist, MinZDis, MaxZDis — the fog block the exe
    /// hands to FUN_009add40). Without one the fog is off. A HeightFog record supplies a pure height
    /// fog (fog below MaxHeight thickening towards MinHeight).
    /// </summary>
    public static Fog ReadFog(XElement? light, string? lightFile, Func<string, XElement?>? resolve)
    {
        resolve ??= DefaultResolve;
        XElement? Ref(string name)
        {
            var href = (string?)light?.Element(name)?.Attribute("href");
            if (string.IsNullOrEmpty(href)) return null;
            var path = H5.Core.Xdb.XdbRef.Parse(href, lightFile).Path;
            return resolve(path);
        }
        if (Ref("DistanceFog") is { } d)
        {
            var c = d.Element("Color");
            return new Fog(true, new Vector3(F(c?.Element("x"), 0), F(c?.Element("y"), 0), F(c?.Element("z"), 0)),
                F(d.Element("MinDist"), 1000), F(d.Element("MaxDist"), 2000), F(d.Element("MinZDis"), -10000), F(d.Element("MaxZDis"), -10001));
        }
        if (Ref("HeightFog") is { } h)
        {
            var c = h.Element("FogColor");
            // Fog below MaxHeight, full at MinHeight: MinZ = MaxHeight (factor 1), MaxZ = MinHeight (factor 0).
            return new Fog(true, new Vector3(F(c?.Element("x"), 0), F(c?.Element("y"), 0), F(c?.Element("z"), 0)),
                1e6f, 2e6f, F(h.Element("MaxHeight"), 0), F(h.Element("MinHeight"), -1));
        }
        return new Fog(false, Vector3.Zero, 1000, 2000, -10000, -10001);
    }

    static XElement? DefaultResolve(string path) =>
        Game.Instance.Fs.Exists(path) ? Game.Instance.Xdb.Load(path).Root : null;

    static float F(XElement? e, float def) => H5.Core.Data.XmlHelpers.FloatValue(e, def);
}
