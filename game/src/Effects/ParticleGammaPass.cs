using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace H5Reborn.Effects;

/// <summary>
/// Forward+ particle pass: draws the particle quads exactly as H5_Game.exe does — after the whole material queue
/// (EffectPlayer's draw-order note), each instance back to front, blended ONE / INVSRCALPHA in gamma space — which
/// Godot's own transparent pass cannot do in Forward+, since it blends in linear space (a particle there could only be
/// corrected against the opaque scene under it, so overlapping particles combined wrongly: dark smoke came out
/// blue-black). After Godot's transparent pass (and the MSAA resolve) this effect copies the colour buffer into an
/// 8-bit gamma-space target like the exe's (a compute pass; there every blend saturates and rounds as on D3D9's
/// X8R8G8B8 back buffer), draws the quads into it with the exe's blend, depth-tested against the scene depth, and
/// writes the pixels they changed back as linear values. The Compatibility renderer (and the web build) blends gamma
/// values itself and keeps drawing the
/// particles as meshes (EffectAssets.ParticleShader).
/// </summary>
public static class ParticleGammaPass
{
    /// <summary>True when particles go through this pass (a RenderingDevice renderer: Forward+ / Mobile).</summary>
    public static bool Active => _active ??= RenderingServer.GetRenderingDevice() != null;
    static bool? _active;

    /// <summary>One instance's quads this frame (world space, 6 vertices a quad, back to front).</summary>
    internal sealed record Batch(float[] Pos, float[] Uv, byte[] Col, int Count, Rid Atlas, Vector3 Center);

    static readonly object _lock = new();
    static readonly Dictionary<Rid, Dictionary<object, Batch>> _worlds = new();

    /// <summary>Hands the instance's quads to the pass of its world (null / empty batch removes them).</summary>
    internal static void Submit(Rid scenario, object key, Batch? batch)
    {
        lock (_lock)
        {
            if (!_worlds.TryGetValue(scenario, out var map)) _worlds[scenario] = map = new();
            if (batch == null || batch.Count == 0) map.Remove(key); else map[key] = batch;
        }
    }

    internal static Batch[] Take(Rid scenario)
    {
        lock (_lock) return _worlds.TryGetValue(scenario, out var map) ? map.Values.ToArray() : Array.Empty<Batch>();
    }

    /// <summary>Makes the camera draw its world's particles through the pass (keeps a compositor it already has). The
    /// pass's GPU resources are freed when the camera leaves the tree.</summary>
    public static void Attach(Camera3D cam)
    {
        if (!Active || cam.Compositor != null || cam.GetWorld3D() is not { } world) return;
        var effect = new ParticleGammaEffect(world.Scenario);
        cam.Compositor = new Compositor { CompositorEffects = new Godot.Collections.Array<CompositorEffect> { effect } };
        void Detach()
        {
            cam.TreeExiting -= Detach;
            if (cam.Compositor?.CompositorEffects.Contains(effect) == true) cam.Compositor = null;
            effect.FreeResources();
        }
        cam.TreeExiting += Detach;
    }

    /// <summary>Distance / height fog visibility terms (H5Lighting.SetFog), read by the pass's vertex shader.</summary>
    public static Vector4 FogParams = new(1000, 2000, -10000, -10001);
    public static bool FogEnabled;
}

internal partial class ParticleGammaEffect : CompositorEffect
{
    readonly Rid _scenario;
    RenderingDevice? _rd;
    Rid _convShader, _convPipeline, _drawShader, _sampler, _depthSampler;
    long _vertexFormat = -1;
    readonly Dictionary<long, Rid> _pipelines = new();
    Rid _target, _fb;
    Vector2I _targetSize;
    Rid _posBuf, _uvBuf, _colBuf;
    int _capacity;
    bool _failed;

    public ParticleGammaEffect() { }

    public ParticleGammaEffect(Rid scenario)
    {
        _scenario = scenario;
        EffectCallbackType = EffectCallbackTypeEnum.PostTransparent;
    }

    // Mode 1: the scene (linear, float) into the 8-bit gamma target. Mode 0: back, only where a particle changed the
    // target (the rest keeps its float value).
    const string ConvSrc = """
        #version 450
        layout(local_size_x = 8, local_size_y = 8) in;
        layout(rgba16f, set = 0, binding = 0) uniform image2D scene;
        layout(rgba8, set = 0, binding = 1) uniform image2D target;
        layout(push_constant, std430) uniform P { ivec4 rect; ivec4 mode; } p; // rect = origin, size
        vec3 to_g(vec3 l) { l = clamp(l, 0.0, 1.0); return mix(l * 12.92, 1.055 * pow(l, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), l)); }
        vec3 to_l(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c)); }
        void main() {
            if (any(greaterThanEqual(ivec2(gl_GlobalInvocationID.xy), p.rect.zw))) return;
            ivec2 xy = p.rect.xy + ivec2(gl_GlobalInvocationID.xy);
            vec4 c = imageLoad(scene, xy);
            vec3 g = to_g(c.rgb);
            if (p.mode.x != 0) { imageStore(target, xy, vec4(g, 0.0)); return; }
            vec3 t = imageLoad(target, xy).rgb;
            if (any(greaterThan(abs(t - round(g * 255.0) / 255.0), vec3(0.5 / 255.0)))) imageStore(scene, xy, vec4(to_l(t), c.a));
        }
        """;

    const string VertSrc = """
        #version 450
        layout(location = 0) in vec3 pos;
        layout(location = 1) in vec2 uv;
        layout(location = 2) in vec4 col;
        layout(push_constant, std430) uniform P { mat4 vp; vec4 view_z; vec4 fog; vec4 misc; } pc;
        layout(location = 0) out vec2 v_uv;
        layout(location = 1) out vec4 v_col;
        layout(location = 2) out float v_fog;
        void main() {
            vec4 c = pc.vp * vec4(pos, 1.0);
            // GetCamProjection is already Godot's Vulkan form (reverse depth, as the scene depth buffer); misc.y = y factor.
            gl_Position = vec4(c.x, c.y * pc.misc.y, c.z, c.w);
            v_uv = uv;
            v_col = col;
            // vs 0x29 oD1.w: the scene's distance / height fog visibility (h5_fog_factor), per vertex.
            float f = 1.0;
            if (pc.misc.x > 0.5) {
                float depth = -dot(pc.view_z, vec4(pos, 1.0));
                float dd = pc.fog.y - pc.fog.x, dz = pc.fog.w - pc.fog.z;
                float fd = abs(dd) > 1e-4 ? (pc.fog.y - depth) / dd : 1.0;
                float fz = abs(dz) > 1e-4 ? (pc.fog.w - pos.y) / dz : 1.0;
                f = clamp(min(fd, fz), 0.0, 1.0);
            }
            v_fog = f;
        }
        """;

    const string FragSrc = """
        #version 450
        layout(location = 0) in vec2 v_uv;
        layout(location = 1) in vec4 v_col;
        layout(location = 2) in float v_fog;
        layout(set = 0, binding = 0) uniform sampler2D atlas;
        layout(set = 1, binding = 0) uniform sampler2D scene_depth;
        layout(location = 0) out vec4 frag;
        void main() {
            // Depth test against the scene (reverse depth: nearer = larger), no depth write.
            if (gl_FragCoord.z < texelFetch(scene_depth, ivec2(gl_FragCoord.xy), 0).r) discard;
            // ps 0x2b: t0 · v0 · v1.a with vs 0x29 oD0 = (c.rgb · c.a, c.a); the texel is the DDS as stored.
            vec4 t = texture(atlas, v_uv);
            float k = v_col.a * v_fog;
            frag = vec4(t.rgb * v_col.rgb * k, t.a * k);
        }
        """;

    bool Init()
    {
        if (_rd != null || _failed) return !_failed;
        _rd = RenderingServer.GetRenderingDevice();
        var conv = _rd.ShaderCompileSpirVFromSource(new RDShaderSource { SourceCompute = ConvSrc, Language = RenderingDevice.ShaderLanguage.Glsl });
        var draw = _rd.ShaderCompileSpirVFromSource(new RDShaderSource { SourceVertex = VertSrc, SourceFragment = FragSrc, Language = RenderingDevice.ShaderLanguage.Glsl });
        foreach (var (s, n) in new[] { (conv, "conv"), (draw, "draw") })
            foreach (var stage in new[] { RenderingDevice.ShaderStage.Compute, RenderingDevice.ShaderStage.Vertex, RenderingDevice.ShaderStage.Fragment })
                if (s.GetStageCompileError(stage) is { Length: > 0 } err) { GD.PushError($"[H5] particle pass {n}: {err}"); _failed = true; }
        if (_failed) return false;
        _convShader = _rd.ShaderCreateFromSpirV(conv);
        _convPipeline = _rd.ComputePipelineCreate(_convShader);
        _drawShader = _rd.ShaderCreateFromSpirV(draw);
        _sampler = _rd.SamplerCreate(new RDSamplerState
        {
            MinFilter = RenderingDevice.SamplerFilter.Linear, MagFilter = RenderingDevice.SamplerFilter.Linear,
            MipFilter = RenderingDevice.SamplerFilter.Linear,
            RepeatU = RenderingDevice.SamplerRepeatMode.ClampToEdge, RepeatV = RenderingDevice.SamplerRepeatMode.ClampToEdge,
        });
        _depthSampler = _rd.SamplerCreate(new RDSamplerState());
        RDVertexAttribute Attr(uint loc, RenderingDevice.DataFormat f, uint stride) => new() { Location = loc, Binding = loc, Format = f, Stride = stride };
        _vertexFormat = _rd.VertexFormatCreate(new Godot.Collections.Array<RDVertexAttribute>
        {
            Attr(0, RenderingDevice.DataFormat.R32G32B32Sfloat, 12),
            Attr(1, RenderingDevice.DataFormat.R32G32Sfloat, 8),
            Attr(2, RenderingDevice.DataFormat.R8G8B8A8Unorm, 4),
        });
        return true;
    }

    Rid Pipeline(long fbFormat)
    {
        if (_pipelines.TryGetValue(fbFormat, out var p)) return p;
        var blend = new RDPipelineColorBlendState();
        blend.Attachments.Add(new RDPipelineColorBlendStateAttachment
        {
            EnableBlend = true,
            SrcColorBlendFactor = RenderingDevice.BlendFactor.One, DstColorBlendFactor = RenderingDevice.BlendFactor.OneMinusSrcAlpha,
            ColorBlendOp = RenderingDevice.BlendOperation.Add,
            SrcAlphaBlendFactor = RenderingDevice.BlendFactor.Zero, DstAlphaBlendFactor = RenderingDevice.BlendFactor.One,
            AlphaBlendOp = RenderingDevice.BlendOperation.Add,
        });
        p = _rd!.RenderPipelineCreate(_drawShader, fbFormat, _vertexFormat, RenderingDevice.RenderPrimitive.Triangles,
            new RDPipelineRasterizationState { CullMode = RenderingDevice.PolygonCullMode.Disabled },
            new RDPipelineMultisampleState(), new RDPipelineDepthStencilState(), blend);
        _pipelines[fbFormat] = p;
        return p;
    }

    void EnsureCapacity(int verts)
    {
        if (verts <= _capacity) return;
        foreach (var b in new[] { _posBuf, _uvBuf, _colBuf }) if (b.IsValid) _rd!.FreeRid(b);
        _capacity = Math.Max(verts, Math.Max(6 * 1024, _capacity * 2));
        _posBuf = _rd!.VertexBufferCreate((uint)(_capacity * 12));
        _uvBuf = _rd.VertexBufferCreate((uint)(_capacity * 8));
        _colBuf = _rd.VertexBufferCreate((uint)(_capacity * 4));
    }

    void Convert(Rid color, Rid target, Rect2I rect, bool toGamma)
    {
        var rd = _rd!;
        using var t = Uniform(RenderingDevice.UniformType.Image, target);
        t.Binding = 1;
        using var c = Uniform(RenderingDevice.UniformType.Image, color);
        var uniforms = new Godot.Collections.Array<RDUniform> { c, t };
        var set = UniformSetCacheRD.GetCache(_convShader, 0, uniforms);
        var push = MemoryMarshalBytes(new[] { rect.Position.X, rect.Position.Y, rect.Size.X, rect.Size.Y, toGamma ? 1 : 0, 0, 0, 0 });
        long list = rd.ComputeListBegin();
        rd.ComputeListBindComputePipeline(list, _convPipeline);
        rd.ComputeListBindUniformSet(list, set, 0);
        rd.ComputeListSetPushConstant(list, push, (uint)push.Length);
        rd.ComputeListDispatch(list, (uint)(rect.Size.X + 7) / 8, (uint)(rect.Size.Y + 7) / 8, 1);
        rd.ComputeListEnd();
    }

    static RDUniform Uniform(RenderingDevice.UniformType type, params Rid[] ids)
    {
        var u = new RDUniform { UniformType = type, Binding = 0 };
        foreach (var id in ids) u.AddId(id);
        return u;
    }

    public override void _RenderCallback(int effectCallbackType, RenderData renderData)
    {
        if (effectCallbackType != (int)EffectCallbackTypeEnum.PostTransparent) return;
        var batches = ParticleGammaPass.Take(_scenario);
        if (batches.Length == 0 || !Init()) return;
        // The viewport's scene buffers are a RefCounted: a C# wrapper left to the garbage collector kept them alive after the
        // viewport had replaced them (a resize / setting change, the main menu's buffers), and the finalizer thread then
        // freed their ~56 textures: "free_rid can only be called from the render thread" — RIDs left in the
        // RenderingDevice, and the networked games' exit crash (c0000005). Disposed here, on the render thread, at once.
        using var sceneBuffers = renderData.GetRenderSceneBuffers();
        if (sceneBuffers is not RenderSceneBuffersRD buffers || renderData.GetRenderSceneData() is not { } scene) return;
        if (buffers.GetViewCount() != 1) return;
        var rd = _rd!;
        var size = buffers.GetInternalSize();
        Rid color = buffers.GetColorLayer(0), depth = buffers.GetDepthLayer(0);
        // The RD* descriptor wrappers made here every frame are disposed at once: left to the .NET finalizer they piled up
        // by the thousand between collections.
        RenderingDevice.DataFormat colorFormat;
        using (var f = rd.TextureGetFormat(color)) colorFormat = f.Format;
        if (colorFormat != RenderingDevice.DataFormat.R16G16B16A16Sfloat)
        {
            if (!_warned) GD.PushWarning($"[H5] particle pass: colour buffer {colorFormat}, particles not drawn");
            _warned = true;
            return;
        }

        var cam = scene.GetCamTransform();
        var viewZ = cam.Basis.Z; // view space depth = −dot(row z of the view matrix, p) = dot(cam z, p − origin)
        // Far instances first (Godot's transparent order by the instance's centre).
        Array.Sort(batches, (a, b) => viewZ.Dot(a.Center - cam.Origin).CompareTo(viewZ.Dot(b.Center - cam.Origin)));
        int total = 0;
        foreach (var b in batches) total += b.Count;
        EnsureCapacity(total);
        var pos = new float[total * 3];
        var uv = new float[total * 2];
        var col = new byte[total * 4];
        int at = 0;
        foreach (var b in batches)
        {
            Array.Copy(b.Pos, 0, pos, at * 3, b.Count * 3);
            Array.Copy(b.Uv, 0, uv, at * 2, b.Count * 2);
            Array.Copy(b.Col, 0, col, at * 4, b.Count * 4);
            at += b.Count;
        }
        rd.BufferUpdate(_posBuf, 0, (uint)(total * 12), MemoryMarshalBytes(pos));
        rd.BufferUpdate(_uvBuf, 0, (uint)(total * 8), MemoryMarshalBytes(uv));
        rd.BufferUpdate(_colBuf, 0, (uint)(total * 4), col);

        // The exe's 8-bit gamma-space target (D3D9 X8R8G8B8): every blend saturates and rounds there.
        if (_targetSize != size || !_target.IsValid)
        {
            if (_target.IsValid) rd.FreeRid(_target);
            using var format = new RDTextureFormat
            {
                Format = RenderingDevice.DataFormat.R8G8B8A8Unorm, Width = (uint)size.X, Height = (uint)size.Y,
                UsageBits = RenderingDevice.TextureUsageBits.StorageBit | RenderingDevice.TextureUsageBits.ColorAttachmentBit
                    | RenderingDevice.TextureUsageBits.SamplingBit,
            };
            using var view = new RDTextureView();
            _target = rd.TextureCreate(format, view);
            _targetSize = size;
            _fb = rd.FramebufferCreate(new Godot.Collections.Array<Rid> { _target });
        }
        var fb = _fb;
        var pipeline = Pipeline(rd.FramebufferGetFormat(fb));

        var vp = scene.GetCamProjection() * new Projection(cam.AffineInverse());
        var push = new float[28];
        for (int c = 0; c < 4; c++) for (int r = 0; r < 4; r++) push[c * 4 + r] = vp[c][r];
        var ivz = -viewZ; // depth = −dot(view_z, p): view_z = (−cam z, cam z · origin)
        push[16] = ivz.X; push[17] = ivz.Y; push[18] = ivz.Z; push[19] = viewZ.Dot(cam.Origin);
        var fog = ParticleGammaPass.FogParams;
        push[20] = fog.X; push[21] = fog.Y; push[22] = fog.Z; push[23] = fog.W;
        push[24] = ParticleGammaPass.FogEnabled ? 1 : 0;
        push[25] = YScale;
        var pushBytes = MemoryMarshalBytes(push);

        using var depthUniform = Uniform(RenderingDevice.UniformType.SamplerWithTexture, _depthSampler, depth);
        var depthUniforms = new Godot.Collections.Array<RDUniform> { depthUniform };
        var depthSet = UniformSetCacheRD.GetCache(_drawShader, 1, depthUniforms);

        // Only the screen rectangle the quads cover is converted (their projected corners; the whole screen when one is
        // behind the camera).
        var rect = ScreenRect(vp, pos, total, size);
        if (rect.Size.X <= 0 || rect.Size.Y <= 0) return;
        Convert(color, _target, rect, true);
        long list = rd.DrawListBegin(fb, RenderingDevice.DrawFlags.DefaultAll);
        rd.DrawListBindRenderPipeline(list, pipeline);
        rd.DrawListBindUniformSet(list, depthSet, 1);
        rd.DrawListSetPushConstant(list, pushBytes, (uint)pushBytes.Length);
        at = 0;
        var arrays = new List<Rid>();
        foreach (var b in batches)
        {
            var tex = RenderingServer.TextureGetRdTexture(b.Atlas, false);
            if (tex.IsValid)
            {
                var buffers3 = new Godot.Collections.Array<Rid> { _posBuf, _uvBuf, _colBuf };
                var va = rd.VertexArrayCreate((uint)b.Count, _vertexFormat, buffers3, new long[] { at * 12L, at * 8L, at * 4L });
                arrays.Add(va);
                using var texUniform = Uniform(RenderingDevice.UniformType.SamplerWithTexture, _sampler, tex);
                var texUniforms = new Godot.Collections.Array<RDUniform> { texUniform };
                var set = UniformSetCacheRD.GetCache(_drawShader, 0, texUniforms);
                rd.DrawListBindUniformSet(list, set, 0);
                rd.DrawListBindVertexArray(list, va);
                rd.DrawListDraw(list, false, 1);
            }
            at += b.Count;
        }
        rd.DrawListEnd();
        Convert(color, _target, rect, false);
        foreach (var va in arrays) rd.FreeRid(va);
    }

    static Rect2I ScreenRect(Projection vp, float[] pos, int count, Vector2I size)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            var c = vp * new Vector4(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2], 1f);
            if (c.W <= 1e-5f) return new Rect2I(Vector2I.Zero, size);
            float x = c.X / c.W, y = c.Y / c.W * YScale;
            x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
        }
        int px0 = Math.Clamp((int)Math.Floor((x0 * 0.5f + 0.5f) * size.X) - 1, 0, size.X), px1 = Math.Clamp((int)Math.Ceiling((x1 * 0.5f + 0.5f) * size.X) + 1, 0, size.X);
        int py0 = Math.Clamp((int)Math.Floor((y0 * 0.5f + 0.5f) * size.Y) - 1, 0, size.Y), py1 = Math.Clamp((int)Math.Ceiling((y1 * 0.5f + 0.5f) * size.Y) + 1, 0, size.Y);
        return new Rect2I(px0, py0, px1 - px0, py1 - py0);
    }

    bool _warned;
    /// <summary>Clip-space y factor of Godot's 3D render buffers.</summary>
    internal static float YScale = 1f;

    static byte[] MemoryMarshalBytes<T>(T[] a) where T : struct => System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()).ToArray();

    internal void FreeResources()
    {
        if (_rd == null) return;
        foreach (var r in new[] { _posBuf, _uvBuf, _colBuf, _target, _convShader, _drawShader, _sampler, _depthSampler })
            if (r.IsValid) _rd.FreeRid(r);
        _rd = null;
        _failed = true; // not set up again
        _pipelines.Clear();
    }
}
