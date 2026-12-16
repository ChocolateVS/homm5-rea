using Godot;
using H5.Assets.Model;
using H5.Combat;
using H5.Core.Ui;
using H5Reborn.Arena;
using H5Reborn.Render;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// On-screen presentation of one battle unit: the animated original character plus
/// the stack-count plaque (UI/CombatArena-FPP-2/StackInfo, whose visual state shows
/// whether the stack carries positive, negative or mixed spell effects).
/// The view keeps its own "displayed" position/count so playback can lag the state.
/// </summary>
public partial class UnitView : Node3D
{
    public int UnitId { get; }
    public int Side { get; private set; }
    public int Size { get; }
    public string CreatureId { get; }
    public Node3D Model { get; private set; } = null!;
    public Character? Character => Model as Character;
    public Cell Cell { get; set; }
    public int Count { get; set; }
    public bool Dead { get; set; }
    public bool IsWarMachine { get; }
    public UiNode? Plaque { get; private set; }
    UiNode? _plaqueText;

    public UnitView(Unit u)
    {
        UnitId = u.Id;
        Side = u.Side;
        Size = u.Size;
        CreatureId = u.CreatureId;
        Cell = u.Pos;
        Count = u.Count;
        IsWarMachine = u.IsWarMachine;
        Name = $"Unit{u.Id}_{u.CreatureId}";
    }

    public void Build(ArenaScene arena, Control plaqueLayer)
    {
        Model = BuildModel(arena);
        AddChild(Model);
        Position = arena.Grid.StackCenter(new Vector2I(Cell.X, Cell.Y), Size);
        Rotation = new Vector3(0, ArenaGrid.FacingYaw(Side), 0);

        if (!IsWarMachine)
        {
            var w = UiResources.Instance.LoadWindow("UI/CombatArena-FPP-2/StackInfo.(WindowMSButton).xdb");
            UiLayout.Apply(w);
            Plaque = new UiNode(w) { MouseFilter = Control.MouseFilterEnum.Ignore, Size = new Vector2(44, 18) };
            foreach (var child in w.Children)
            {
                var n = new UiNode(child) { Size = Plaque.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
                Plaque.AddChild(n);
                _plaqueText = n;
            }
            plaqueLayer.AddChild(Plaque);
            UpdatePlaque();
        }
    }

    /// <summary>
    /// Tactics drag ghost (exe FUN_005779d0 → FUN_00577010): a second copy of the creature model, no plaque,
    /// looping its idle clip, facing the side's direction; its alpha is driven by the caller.
    /// </summary>
    public void BuildGhost(ArenaScene arena)
    {
        Model = BuildModel(arena);
        AddChild(Model);
        Name = $"Ghost{UnitId}_{CreatureId}";
        Rotation = new Vector3(0, ArenaGrid.FacingYaw(Side), 0);
        if (Character is { } c && c.Has("idle00")) c.Play("idle00", loop: true);
    }

    float _alpha = 1f;

    /// <summary>Whole-model alpha (the exe's per-object alpha controller, 0055b430): 1 opaque, 0 hidden.</summary>
    public void SetAlpha(float alpha)
    {
        if (Mathf.IsEqualApprox(alpha, _alpha)) return;
        _alpha = alpha;
        if (Model == null) return;
        Model.Visible = alpha > 0.001f;
        foreach (var mi in Model.FindChildren("*", nameof(MeshInstance3D), true, false))
            ((MeshInstance3D)mi).Transparency = 1f - alpha;
        if (Model is MeshInstance3D self) self.Transparency = 1f - alpha;
    }

    // ---- target highlight (H5_Game.exe 0055c6a0 / 008f71b0) ------------------------------------------------------

    const string HighlightShader = @"
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, shadows_disabled, CULL;
STENCIL
#define H5_SCREEN_BLEND
#include ""res://src/Render/H5Lit.gdshaderinc""
uniform vec3 color;          // gamma-space highlight colour
uniform float alpha = 1.0;
uniform float offset = 0.0;  // world units along the normal
void vertex() {
	VERTEX += normalize(NORMAL) * offset / max(length(MODEL_MATRIX[0].xyz), 1e-4);
}
void fragment() {
	// blend_add (SRCALPHA / ONE): dst + colour · alpha on the target in gamma space (h5_blend_add).
	vec3 c = clamp(color, 0.0, 1.0);
	ALBEDO = h5_blend_add(OUTPUT_IS_SRGB ? c : c * alpha, H5_SCREEN_DST);
	ALPHA = OUTPUT_IS_SRGB ? alpha : 1.0;
}
";
    static Shader? _tintShader, _shellShader, _stencilShader, _behindShader;
    static readonly Dictionary<Color, Material> HighlightMaterials = new();
    Color? _highlight;

    /// <summary>
    /// The exe's highlight of the stacks the hovered action affects (0055c6a0: each unit of the selection state's list
    /// gets scene vfunc 0x30 with CombatSelectionDesc SelectedCreature and w = 0; drawn by 008f71b0, second loop): the
    /// model's visible surface (ZFUNC EQUAL, depth mode 2) once with the colour, then — gfx_glow_selection on (default
    /// 1) — passes k = 2..9 with the colour × 0.08 (0x3da3d70a), the vertex offset k · ui_combat_hilight_radius (0.03:
    /// render params +0x30 → 008f6fc0 → 00ff7da0, vertex constant c10) and LESSEQUAL without depth writes (mode 4),
    /// stencilled off the model (009ae9f0 {9,1,−1} / {5,0,−1}). Blend state 8 (009ad560) is ONE / INVSRCALPHA with the
    /// colour premultiplied by the pass alpha and alpha = w · pass alpha = 0 (009b1210), i.e. additive. Here: an
    /// additive tint and eight back-face shells pushed out along the normals by k · 0.03 world units (the back faces
    /// stand in for the stencil). Before that the exe's first loop (008f71b0) marks the model in the stencil (colour
    /// writes off, stencil states {0,0,−1} / {9,1,−1}) and draws the glow behind occluders: passes k = 2, 4, 6, 8 with
    /// the same colour × 0.08 and offset, blend 8, depth mode 5 (ZFUNC GREATER, no writes) when render params +0x2f is
    /// clear (mode 0 otherwise), stencilled off the model ({5,0,−1}). Here: a stencil-write pass of the model (depth test
    /// off, adds nothing) and four back-face shells with the depth test inverted that skip the marked pixels. That the
    /// vertex shader offsets along the normal is inferred (the shader itself is not decoded); +0x2f's source is not traced
    /// (taken as clear).
    /// </summary>
    public void SetHighlight(Color? color)
    {
        if (_highlight == color) return;
        _highlight = color;
        if (Model == null) return;
        var mat = color is { } c ? HighlightMaterial(c) : null;
        foreach (var mi in Model.FindChildren("*", nameof(MeshInstance3D), true, false))
            ((MeshInstance3D)mi).MaterialOverlay = mat;
        if (Model is MeshInstance3D self) self.MaterialOverlay = mat;
    }

    static Material HighlightMaterial(Color c)
    {
        if (HighlightMaterials.TryGetValue(c, out var m)) return m;
        _tintShader ??= new Shader { Code = HighlightShader.Replace("CULL", "cull_back").Replace("STENCIL", "") };
        _shellShader ??= new Shader { Code = HighlightShader.Replace("CULL", "cull_front").Replace("STENCIL", "") };
        _stencilShader ??= new Shader { Code = HighlightShader.Replace("CULL", "cull_back, depth_test_disabled").Replace("STENCIL", "stencil_mode write, compare_always, 1;") };
        _behindShader ??= new Shader { Code = HighlightShader.Replace("CULL", "cull_front, depth_test_inverted").Replace("STENCIL", "stencil_mode read, compare_not_equal, 1;") };
        ShaderMaterial Pass(Shader sh, float alpha, float offset)
        {
            var p = new ShaderMaterial { Shader = sh };
            p.SetShaderParameter("color", new Vector3(c.R, c.G, c.B));
            p.SetShaderParameter("alpha", alpha);
            p.SetShaderParameter("offset", offset);
            return p;
        }
        const float Radius = 0.03f;   // ui_combat_hilight_radius default (0054ed50)
        // First loop: the stencil mark (adds black) and the glow behind occluders, k = 2, 4, 6, 8.
        var first = Pass(_stencilShader, 0f, 0f);
        var last = first;
        for (int k = 2; k < 10; k += 2)
        {
            var behind = Pass(_behindShader, 0.08f, k * Radius);
            last.NextPass = behind;
            last = behind;
        }
        // Second loop: the visible surface with the colour, then k = 2..9 in front.
        var tint = Pass(_tintShader, 1f, 0f);
        last.NextPass = tint;
        last = tint;
        for (int k = 2; k < 10; k++)
        {
            var shell = Pass(_shellShader, 0.08f, k * Radius);
            last.NextPass = shell;
            last = shell;
        }
        HighlightMaterials[c] = first;
        return first;
    }

    /// <summary>The stack's collision mesh, the pick ray's target (exe FUN_00a70650); null: none, picked by its cells only.</summary>
    public H5.Assets.Geometry.AiGeometry? Hull { get; private set; }

    Node3D BuildModel(ArenaScene arena)
    {
        string? characterPath = CharacterPathOf(CreatureId, IsWarMachine);
        if (characterPath != null && Game.Instance.Fs.Exists(characterPath))
        {
            Hull = CharacterBuilder.AiGeometryOf(characterPath);
            try { return CharacterBuilder.Build(characterPath); }
            catch (Exception e) { GD.PushWarning($"[H5] unit model {characterPath}: {e.Message}"); }
        }
        return new Node3D();
    }

    /// <summary>The Character xdb a stack of this creature is drawn with (null: none).</summary>
    public static string? CharacterPathOf(string creatureId, bool warMachine) =>
        warMachine ? WarMachineCharacter(creatureId) : CreatureModels.CharacterPathFor(creatureId);

    static string? WarMachineCharacter(string id)
    {
        if (!Game.Instance.Db.WarMachines.ContainsKey(id) || CreatureModels.VisualFor(id) is not { } visual) return null;
        var r = H5.Core.Xdb.XdbRef.Parse((string?)Game.Instance.Xdb.Load(visual).Root!.Element("AnimCharacter")?.Attribute("href"), visual);
        return r.IsEmpty ? null : r.Path;
    }

    /// <summary>0 normal, 1 negative, 2 positive, 3 mixed (matches the StackInfo button states).</summary>
    public int EffectState { get; set; }

    public void UpdatePlaque()
    {
        if (Plaque == null) return;
        Plaque.SetState(EffectState);
        var text = Count.ToString();
        _plaqueText?.SetText(text);
        Plaque.Size = new Vector2(Math.Max(28, 9 * text.Length + 14), 18);
        if (_plaqueText != null) _plaqueText.Size = Plaque.Size;
        Plaque.Visible = !Dead && Count > 0 && Visible && !Concealed;
    }

    bool _concealed;
    readonly List<Node3D> _concealedParts = new();
    /// <summary>
    /// Hidden for the length of a hero's melee strike (exe 008ce9d0: every other object of both sides that is visible at
    /// the strike's start gets vf 0xd4(start, false) and its former state back at the hero's return). Kept apart from
    /// Visible, which the battle events own.
    /// </summary>
    public bool Concealed
    {
        get => _concealed;
        set
        {
            if (_concealed == value) return;
            _concealed = value;
            if (value)
            {
                _concealedParts.Clear();
                foreach (var c in GetChildren()) if (c is Node3D { Visible: true } n) { n.Visible = false; _concealedParts.Add(n); }
            }
            else
            {
                foreach (var n in _concealedParts) if (IsInstanceValid(n)) n.Visible = true;
                _concealedParts.Clear();
            }
            UpdatePlaque();
        }
    }

    /// <summary>Keeps the plaque under the creature's feet, on the camera's side.</summary>
    public void PositionPlaque(Camera3D cam)
    {
        if (Plaque == null) return;
        if (Dead || !Visible || Concealed) { Plaque.Visible = false; return; }
        // Stock places the plaque at the stack's front-bottom corner; we use the footprint
        // corner nearest the camera, slightly above the ground.
        var basePos = GlobalPosition + new Vector3(0, 0.05f, 0) + (cam.GlobalPosition - GlobalPosition).Normalized() * (0.45f * Size * ArenaGrid.TileSize);
        if (cam.IsPositionBehind(basePos)) { Plaque.Visible = false; return; }
        var screen = cam.UnprojectPosition(basePos);
        // The plaque is a window of the UI's virtual screen like the rest of the HUD (drawn × screen / virtual,
        // 00b295d0 / 00b29360): it takes the interface scale.
        float ui = Settings.VideoSettings.UiScale;
        Plaque.Scale = new Vector2(ui, ui);
        Plaque.Position = (screen - Plaque.Size * ui / 2).Round();
        Plaque.Visible = Count > 0;
    }

    float _height = -1;

    /// <summary>
    /// Where a missile shot from <paramref name="from"/> hits this stack (exe unit vf 0xa8 = 00a6a590 → 00a6a4c0): its
    /// position plus the visual record's MountPoint, whose x axis is turned towards the given point (taken as the
    /// shooter's position; without a point the unit's facing vf 0xa4 is used) and whose z is the height. A unit
    /// without a visual record gets (0, 0, vf 0x44) there, which is not traced: the old middle of the body is kept.
    /// </summary>
    public Vector3 HitPoint(Vector3 from)
    {
        if (CreatureModels.MountPointFor(CreatureId) is not { } m) return (GlobalPosition + SignAnchor()) * 0.5f;
        // The game's (x, y, z up) is (x, z, −y) here.
        float dx = from.X - GlobalPosition.X, dy = -(from.Z - GlobalPosition.Z);
        float len = MathF.Sqrt(dx * dx + dy * dy);
        float cos = len > 1e-6f ? dx / len : 1f, sin = len > 1e-6f ? dy / len : 0f;
        float x = cos * m.X - sin * m.Y, y = cos * m.Y + sin * m.X;
        return GlobalPosition + new Vector3(x, m.Z, -y);
    }

    /// <summary>Where flying signs start: above the creature's head (bind-pose mesh top).</summary>
    public Vector3 SignAnchor()
    {
        if (_height < 0)
        {
            _height = 1.8f;
            if (Model.FindChild("Mesh", recursive: true, owned: false) is MeshInstance3D mi && mi.Mesh != null)
            {
                var aabb = mi.GetAabb();
                _height = Math.Max(0.6f, aabb.End.Y);
            }
        }
        return GlobalPosition + new Vector3(0, _height, 0);
    }

    public void Play(string kind, bool loop = false)
    {
        if (Character is { } c && c.Has(kind)) c.Play(kind, loop, BlendSeconds(c.CurrentKind, kind));
    }

    /// <summary>combat_anim_blend setvar default (exe 0054ed50: 300 ms).</summary>
    public const float AnimBlendMs = 300f;

    /// <summary>
    /// Cross-fade between two clips, exe 0054d700: the combat_anim_blend time when going from an
    /// idle (idle00/01/02) into stir00/stir01/move, or from any non-idle clip into an idle;
    /// every other change is an immediate cut (attacks, hits and deaths start at once).
    /// </summary>
    public static float BlendSeconds(string? from, string to)
    {
        static bool IsIdle(string? k) => k is "idle00" or "idle01" or "idle02";
        static bool IsStirOrMove(string k) => k is "stir00" or "stir01" or "move";
        if (from == null || from == to) return 0f;
        if (IsStirOrMove(to) && IsIdle(from)) return AnimBlendMs / 1000f;
        if (IsIdle(to) && !IsIdle(from)) return AnimBlendMs / 1000f;
        return 0f;
    }

    /// <summary>
    /// Locomotion speed in world units per second, exe 008b85e0: the move clip's (BasicSkelAnim)
    /// MovementSpeed × SpeedFactor × 0.001 units/ms, or the default 0.003 units/ms when the clip
    /// has no MovementSpeed; times combat_time_factor (1.0).
    /// </summary>
    public float LocomotionSpeed => (MoveSpeed > 0 ? MoveSpeed : 3.0f) * CombatTimeFactor;

    public const float CombatTimeFactor = 1.0f;

    /// <summary>
    /// Time to turn in place through <paramref name="angle"/> radians, exe 00a44030:
    /// (1/speed[units/ms]) × angle/π ms, or 300 ms × angle/π when the speed is unknown.
    /// </summary>
    public float TurnSeconds(float angle)
    {
        float a = Math.Abs(angle);
        float speedPerMs = LocomotionSpeed / 1000f;
        float ms = speedPerMs > 0 ? 1f / speedPerMs * a / Mathf.Pi : 300f * a / Mathf.Pi;
        return ms / 1000f;
    }

    /// <summary>Shortest signed yaw difference (radians), wrapped into ±π like the exe's fmod by 2π.</summary>
    public static float YawDelta(float from, float to) => Mathf.Wrap(to - from, -Mathf.Pi, Mathf.Pi);

    public float YawTowards(Vector3 worldTarget)
    {
        var d = worldTarget - GlobalPosition;
        return Mathf.Atan2(d.X, d.Z);
    }

    /// <summary>The length of <see cref="TurnTo"/> from the current angle: 0 under 0.01 rad, else at least one frame.</summary>
    public double TurnLength(float yaw)
    {
        float delta = YawDelta(Rotation.Y, yaw);
        return Math.Abs(delta) < 0.01f ? 0 : Math.Max(0.016f, TurnSeconds(delta));
    }

    /// <summary>
    /// Turns in place to <paramref name="yaw"/> the way the original does (exe 008b88b0): the move
    /// clip plays during the turn, which lasts <see cref="TurnSeconds"/> for the angle.
    /// </summary>
    public async Task TurnTo(float yaw, bool playMoveClip = true)
    {
        float delta = YawDelta(Rotation.Y, yaw);
        if (Math.Abs(delta) < 0.01f) { Rotation = new Vector3(0, yaw, 0); return; }
        float secs = TurnSeconds(delta);
        if (playMoveClip && Has("move")) Play("move", loop: true);
        float start = Rotation.Y;
        var tw = CreateTween();
        tw.TweenMethod(Callable.From<float>(k => Rotation = new Vector3(0, start + delta * k, 0)), 0f, 1f, Math.Max(0.016f, secs));
        await ToSignal(tw, Tween.SignalName.Finished);
    }

    Dictionary<string, AnimSetEntry>? _animEntries;

    /// <summary>The arena (AnimSet) entries of this creature, by kind (sound and effect refs).</summary>
    AnimSetEntry? Entry(string kind)
    {
        if (_animEntries == null)
        {
            _animEntries = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                var path = IsWarMachine ? null : CreatureModels.CharacterPathFor(CreatureId);
                var loader = new AnimSetLoader(Game.Instance.Xdb);
                if (path != null && loader.ReadCharacter(path).ArenaAnimSet is { } set)
                    foreach (var e in loader.ReadAnimSet(set)) _animEntries[e.Kind] = e;
            }
            catch (Exception e) { GD.PushWarning($"[H5] anim set for {CreatureId}: {e.Message}"); }
        }
        return _animEntries.GetValueOrDefault(kind);
    }

    /// <summary>
    /// Plays an animation the way the original does for one-shot actions: the clip, its
    /// (BasicSkelAnim) sound and its effect (e.g. a sword trail) attached to the character.
    /// </summary>
    public void PlayAction(string kind, bool loop = false)
    {
        Play(kind, loop);
        if (Entry(kind) is not { } e) return;
        if (e.SoundHref is { } snd) Audio.SoundLibrary.Play(snd, this);
        if (!loop && e.EffectHref is { } fx && Model is { } m) Effects.EffectPlayer.Play(fx, m);
    }

    public bool Has(string kind) => Character?.Has(kind) ?? false;

    /// <summary>Real-time length of a clip (its (BasicSkelAnim) SpeedFactor applied).</summary>
    public float Length(string kind) =>
        Character is { } c && c.Has(kind) ? (float)c.Player.GetAnimation(Render.Character.Lib + kind).Length / c.SpeedFactor(kind) : 0f;

    /// <summary>Real-time moment of the animator's "action" event (the hit), or a fraction of the clip.</summary>
    public float ActionTime(string kind)
    {
        if (Character is { } c && c.Events.TryGetValue(kind, out var evs))
            foreach (var (name, time) in evs)
                if (name.Contains("action", StringComparison.OrdinalIgnoreCase) || name.Contains("hit", StringComparison.OrdinalIgnoreCase))
                    return time / c.SpeedFactor(kind);
        return Length(kind) * 0.55f;
    }

    /// <summary>
    /// The time a clip played through exe 008b8e40 mode 2 reports back (008b8060): its first "action" key, half the
    /// clip's length (float 00e0ab70) without one, over the animation speed. The death routine (unit vf 0x13c =
    /// 008a63c0 → 00a6fa50) returns the death's start + this for the dying stack's "death" clip.
    /// </summary>
    public float ReactionTime(string kind) => ActionTimes(kind) is { Count: > 0 } keys ? keys[0] : Length(kind) * 0.5f;

    /// <summary>
    /// Real-time moments of every "action" key of a clip, in order (exe 008b8060 fills the vector the shooting routine
    /// 00a6fef0 takes its launch times from: missile i leaves at the clip's i-th key, at the clip's start without one).
    /// </summary>
    public List<float> ActionTimes(string kind)
    {
        var times = new List<float>();
        if (Character is { } c && c.Events.TryGetValue(kind, out var evs))
            foreach (var (name, time) in evs)
                if (name.Contains("action", StringComparison.OrdinalIgnoreCase) || name.Contains("hit", StringComparison.OrdinalIgnoreCase))
                    times.Add(time / c.SpeedFactor(kind));
        return times;
    }

    /// <summary>Ground speed of the move clip in world units per second (0 when unknown).</summary>
    public float MoveSpeed => Character is { } c && c.GroundSpeeds.TryGetValue("move", out var s) ? s : 0f;

    public void Idle()
    {
        if (!Dead) Play("idle00", loop: true);
    }

    public void FaceTowards(Vector3 worldTarget)
    {
        var d = worldTarget - GlobalPosition;
        d.Y = 0;
        if (d.LengthSquared() < 1e-4f) return;
        // Models face Godot +Z at yaw 0 (see ArenaGrid.FacingYaw).
        Rotation = new Vector3(0, Mathf.Atan2(d.X, d.Z), 0);
    }

    public override void _ExitTree() => Plaque?.QueueFree();
}
