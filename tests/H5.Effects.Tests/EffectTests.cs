using System.Numerics;
using H5.Assets.Effects;
using H5.Core.IO;
using H5.Core.Xdb;

namespace H5.Effects.Tests;

public class EffectTests
{
    static readonly Lazy<PakFileSystem> Fs = new(() => PakFileSystem.OpenInstall(GameInstall.Locate()));
    static readonly Lazy<EffectLoader> Loader = new(() => new EffectLoader(new XdbLoader(Fs.Value)));

    [Fact]
    public void EveryParticleBakeDecodes()
    {
        int n = 0, particles = 0;
        foreach (var path in Fs.Value.Enumerate("bin/effects/"))
        {
            var bake = ParticleBake.Read(Fs.Value.ReadAllBytes(path));
            foreach (var p in bake.Particles)
            {
                Assert.True(p.BirthFrame <= p.DeathFrame, $"{path}: birth after death");
                foreach (var k in p.Position) Assert.True(float.IsFinite(k.Value.X) && float.IsFinite(k.Value.Y) && float.IsFinite(k.Value.Z), path);
            }
            particles += bake.Particles.Length;
            n++;
        }
        Assert.True(n >= 1900, $"only {n} blobs");
        Assert.True(particles > 10000);
    }

    [Fact]
    public void DecodesSmallBakeExactly()
    {
        // 90-byte blob, hand-decoded against the exe fixup (0x00b67f60).
        var bake = ParticleBake.Read(Fs.Value.ReadAllBytes("bin/effects/0693F7D4-B6FB-47DB-871F-969C9EACA028"));
        Assert.Equal(30f, bake.Fps);
        Assert.Equal(3.9666667f, bake.Length, 5);
        var p = Assert.Single(bake.Particles);
        Assert.Equal(0, p.BirthFrame);
        Assert.Equal(119, p.DeathFrame);
        Assert.Single(p.Position);
        Assert.Equal(MathF.PI / 4, Assert.Single(p.Rotation).Value, 5);
        Assert.Equal(new Vector2(2, 2), Assert.Single(p.Size).Value);
        Assert.Equal(0x39ff3f00u, Assert.Single(p.Color).Argb);
        Assert.Equal(0, Assert.Single(p.Texture).Value);
    }

    [Fact]
    public void ColorBlendMatchesFixedPointPath()
    {
        // Full intensity keeps the colour (the c*257/256 expansion rounds back down).
        Assert.Equal(0xff804020u, ParticleSampler.ScaleColor(0xff804020u, 1f));
        Assert.Equal(0u, ParticleSampler.ScaleColor(0xffffffffu, 0f));
        // Halfway between black and white at full intensity.
        uint mid = ParticleSampler.BlendColor(0x00000000u, 0xffffffffu, 0.5f, 0.5f);
        Assert.InRange((int)(mid & 0xff), 126, 128);
    }

    /// <summary>
    /// Fog of war on particles (H5_Game.exe 00bf4e80): the colour, alpha included, is sampled with fog × intensity —
    /// per particle with PerParticleFog — and a quad whose colour has no bit of 0xF8F8F8F8 left is not emitted.
    /// </summary>
    [Fact]
    public void ParticlesAreScaledByTheFogOfWarAndDroppedInTheUnexplored()
    {
        static BakedParticle At(float x) => new()
        {
            BirthFrame = 0, DeathFrame = 100,
            Position = new[] { new PosKey(0, new Vector3(x, 0, 0)) },
            Rotation = new[] { new FloatKey(0, 0f) },
            Size = new[] { new Vec2Key(0, new Vector2(1, 1)) },
            Color = new[] { new ColorKey(0, 0xffc08040u) },
            Texture = new[] { new IndexKey(0, 0) },
        };
        var bake = new ParticleBake { Length = 10, Fps = 10, Particles = new[] { At(0), At(10), At(20) } };
        var inst = new ParticleInstanceDef();
        var cycles = new[] { new ParticleCycle(5f, true, 0) };
        List<ParticleQuad> Build(float intensity, Func<Vector3, float>? fogAt)
        {
            var quads = new List<ParticleQuad>();
            ParticleSystem.BuildQuads(bake, inst, cycles, Matrix4x4.CreateTranslation(100, 0, 0), Vector3.UnitX, Vector3.UnitY,
                Vector3.UnitZ, Vector3.Zero, intensity, quads, fogAt: fogAt);
            return quads;
        }

        Assert.All(Build(1f, null), q => Assert.Equal(0xffc08040u, q.Color));
        // One value for the whole instance (folded into the intensity by the caller): black drops every quad.
        Assert.Empty(Build(0f, null));
        Assert.All(Build(0.5f, null), q => Assert.Equal(ParticleSampler.ScaleColor(0xffc08040u, 0.5f), q.Color));
        // Per particle, asked at the particle's output-space position: explored at x < 105, half at 110, unexplored beyond.
        var seen = new List<float>();
        var per = Build(1f, p => { seen.Add(p.X); return p.X < 105 ? 1f : p.X < 115 ? 0.5f : 0f; });
        Assert.Equal(new[] { 100f, 110f, 120f }, seen);
        Assert.Equal(new[] { 0xffc08040u, ParticleSampler.ScaleColor(0xffc08040u, 0.5f) }, per.Select(q => q.Color));
        Assert.True((ParticleSampler.ScaleColor(0xffc08040u, 0.5f) >> 24) < 0x90);   // alpha fades with it
    }

    [Fact]
    public void SamplersInterpolateLinearlyBetweenKeys()
    {
        var p = new BakedParticle
        {
            Position = new[] { new PosKey(0, Vector3.Zero), new PosKey(10, new Vector3(10, 0, 0)), new PosKey(20, new Vector3(10, 10, 0)) },
            Texture = new[] { new IndexKey(0, 1), new IndexKey(10, 2), new IndexKey(20, 3) },
        };
        Assert.Equal(5f, ParticleSampler.Position(p, 5).X, 4);
        Assert.Equal(new Vector3(10, 5, 0), ParticleSampler.Position(p, 15));
        Assert.Equal(new Vector3(10, 10, 0), ParticleSampler.Position(p, 30)); // clamped
        Assert.Equal(1, ParticleSampler.Texture(p, 9.9f)); // stepped, no interpolation
        Assert.Equal(2, ParticleSampler.Texture(p, 11f));
        // Engine quirk kept on purpose: the search never selects the last key, so the
        // final texture index is never shown (0x00bf5f30), and with two keys only the first.
        Assert.Equal(2, ParticleSampler.Texture(p, 25f));
        var two = new BakedParticle { Texture = new[] { new IndexKey(0, 1), new IndexKey(10, 2) } };
        Assert.Equal(1, ParticleSampler.Texture(two, 15f));
    }

    [Fact]
    public void CycleSchedulingFollowsEngineRules()
    {
        var bake = new ParticleBake { Length = 2f, Fps = 30f };
        var once = new InstanceTiming { EndCycle = 0, CycleCount = 1 };
        var c = ParticleSystem.Cycles(bake, once, 1f, out bool done);
        Assert.False(done);
        Assert.Equal(30f, Assert.Single(c).Frame, 4);
        Assert.Empty(ParticleSystem.Cycles(bake, once, 2.5f, out done));
        Assert.True(done);

        // Delay: nothing before Offset, not finished.
        Assert.Empty(ParticleSystem.Cycles(bake, new InstanceTiming { Offset = 1f, CycleCount = 1 }, 0.5f, out done));
        Assert.False(done);

        // Looping every second with a 2 s bake: two overlapping cycles, newest first, never finishes.
        var loop = new InstanceTiming { EndCycle = 1f, CycleCount = 0 };
        var cycles = ParticleSystem.Cycles(bake, loop, 5.2f, out done);
        Assert.False(done);
        Assert.True(cycles.Count >= 2);
        Assert.True(cycles[0].Newest);
        Assert.True(cycles.Skip(1).All(x => !x.Newest));

        // Two cycles of a 1 s period finish after (2-1)*1 + 2 = 3 s.
        var two = new InstanceTiming { EndCycle = 1f, CycleCount = 2 };
        ParticleSystem.Cycles(bake, two, 2.9f, out done);
        Assert.False(done);
        ParticleSystem.Cycles(bake, two, 3.0f, out done);
        Assert.True(done);
    }

    [Fact]
    public void EveryAnimLightDecodes()
    {
        int n = 0;
        foreach (var path in Fs.Value.Enumerate("bin/Lights/"))
        {
            var l = EffectLoader.ReadAnimLight(Fs.Value.ReadAllBytes(path));
            Assert.True(l.Fps > 0, path);
            Assert.True(l.Color.Count > 0 || l.Range.Count > 0, path);
            n++;
        }
        Assert.True(n >= 90);
    }

    [Fact]
    public void EveryEffectXdbLoadsAndResolvesBakes()
    {
        int effects = 0, instances = 0, missingBakes = 0;
        foreach (var path in Fs.Value.Enumerate("Effects/").Where(p => p.EndsWith(".xdb", StringComparison.OrdinalIgnoreCase)))
        {
            if (Loader.Value.TryLoadRoot(path)?.Name.LocalName != "Effect") continue;
            var def = Loader.Value.LoadEffect(path)!;
            effects++;
            foreach (var pi in def.Particles)
            {
                instances++;
                if (Loader.Value.LoadBake(pi.BakeUid) == null) missingBakes++;
            }
        }
        Assert.True(effects > 1500, $"{effects} effects");
        // A handful of stock instances reference particles whose bake was never exported.
        Assert.True(missingBakes * 50 < instances, $"{missingBakes}/{instances} instances without bake");
    }

    [Fact]
    public void LoadsShotsAndSpellVisuals()
    {
        var archer = Loader.Value.LoadShot("GameMechanics/Shot/Creatures/Haven/Archer.xdb")!;
        Assert.Equal(0.03f, archer.Missile.Speed);
        Assert.Equal(0.03f, archer.Missile.Height);
        Assert.NotNull(archer.Missile.ModelPath);

        var fireball = Assert.Single(Loader.Value.LoadSpellVisuals("GameMechanics/Spell/Combat_Spells/DestructiveMagic/Fireball.xdb"));
        Assert.Equal("Effects/_(Effect)/Spells/FireBallHit.xdb", fireball.EffectPath);
        var hit = Loader.Value.LoadEffect(fireball.EffectPath!)!;
        Assert.Equal(2.5f, hit.Duration);
        Assert.NotEmpty(hit.Lights);
        Assert.NotNull(Loader.Value.LoadLight(hit.Lights[0].LightUid));
    }
}
