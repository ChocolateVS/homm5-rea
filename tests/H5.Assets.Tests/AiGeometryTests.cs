using System.Numerics;
using H5.Assets.Geometry;
using H5.Assets.Model;
using H5.Core.Xdb;

namespace H5.Assets.Tests;

/// <summary>The collision meshes the exe's pick ray tests (bin/AIGeometries, NAI::CGeometryInfo).</summary>
public class AiGeometryTests(InstallFixture install) : IClassFixture<InstallFixture>
{
    /// <summary>A 2×2×2 box round the origin in the file's own form: 8 vertices, 18 edges, 12 triangles.</summary>
    static AiGeometry Box()
    {
        var v = new List<Vector3>();
        for (int z = -1; z <= 1; z += 2) for (int y = -1; y <= 1; y += 2) for (int x = -1; x <= 1; x += 2) v.Add(new Vector3(x, y, z));
        // Outward faces, counter-clockwise seen from outside: the files' winding (the tests on the files below).
        int[][] faces =
        {
            new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 },
            new[] { 2, 6, 7, 3 }, new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 },
        };
        var edges = new List<ushort>();
        var tris = new List<ushort>();
        ushort Edge(int a, int b)
        {
            for (int i = 0; i < edges.Count / 2; i++)
            {
                if (edges[i * 2] == a && edges[i * 2 + 1] == b) return (ushort)i;
                if (edges[i * 2] == b && edges[i * 2 + 1] == a) return (ushort)(i | 0x8000);
            }
            edges.Add((ushort)a); edges.Add((ushort)b);
            return (ushort)(edges.Count / 2 - 1);
        }
        void Tri(int a, int b, int c) { tris.Add(Edge(a, b)); tris.Add(Edge(b, c)); tris.Add(Edge(c, a)); }
        foreach (var f in faces) { Tri(f[0], f[1], f[2]); Tri(f[0], f[2], f[3]); }
        return new AiGeometry { Parts = { new AiGeometry.Part { Vertices = v.ToArray(), Edges = edges.ToArray(), Triangles = tris.ToArray() } } };
    }

    [Fact]
    public void RayEntersABoxAtItsNearFace()
    {
        var box = Box();
        Assert.Equal(18 * 2, box.Parts[0].Edges.Length);
        var down = Vector3.Normalize(new Vector3(0.01f, 0.02f, -1f));
        float t = box.Enter(new Vector3(0.2f, -0.3f, 10f) - down * 0f, down, Vector3.Zero, 0f)!.Value;
        Assert.Equal(1f, (new Vector3(0.2f, -0.3f, 10f) + down * t).Z, 4);
        // Moved and turned by 90°: the box still covers [4, 6] × [-1, 1] in x and y.
        Assert.NotNull(box.Enter(new Vector3(5.9f, 0.9f, 10f), new Vector3(0, 0, -1), new Vector3(5, 0, 0), MathF.PI / 2));
        Assert.Null(box.Enter(new Vector3(6.1f, 0.9f, 10f), new Vector3(0, 0, -1), new Vector3(5, 0, 0), MathF.PI / 2));
        Assert.Null(box.Enter(new Vector3(3f, 0f, 10f), down, Vector3.Zero, 0f));
        // The line is endless: a box behind the origin is entered at a negative distance.
        Assert.Equal(-11f, box.Enter(new Vector3(0, 0, -10f), new Vector3(0, 0, -1), Vector3.Zero, 0f)!.Value, 4);
    }

    [SkippableFact]
    public void EveryFileDecodesAndIsEnteredFromAbove()
    {
        var fs = Require.Install(install.Fs);
        int files = 0, hit = 0, closed = 0;
        var swapped = new List<string>();
        foreach (var path in fs.Enumerate("bin/AIGeometries/"))
        {
            var g = AiGeometry.Decode(fs.ReadAllBytes(path));
            files++;
            Assert.Equal(7, g.Bounds.Length);
            if (g.Parts.Count == 0) continue;
            foreach (var p in g.Parts)
            {
                Assert.All(p.Edges, i => Assert.True(i < p.Vertices.Length));
                Assert.All(p.Triangles, r => Assert.True((r & 0x7fff) < p.Edges.Length / 2));
            }
            // A line through the mesh's middle is entered from above at or above the point it is entered at from below.
            var part = g.Parts[0];
            if (part.Triangles.Length < 3) continue;
            var c = Vector3.Zero;
            foreach (var v in part.Vertices) c += v;
            c /= part.Vertices.Length;
            closed++;
            var dir = Vector3.Normalize(new Vector3(0.05f, 0.03f, -1f));
            if (g.Enter(c - dir * 100f, dir, Vector3.Zero, 0f) is { } down && g.Enter(c + dir * 100f, -dir, Vector3.Zero, 0f) is { } up)
            {
                hit++;
                if (down + up > 200.01f) swapped.Add(path);
            }
        }
        Assert.True(files > 1000, $"{files} files");
        // Five stock meshes are inside out (the exe's "AI tracing, something went wrong" case: exit = max(entry, exit)).
        Assert.True(swapped.Count <= 8, $"{swapped.Count} swapped: {string.Join(" ", swapped.Take(9))}");
        Assert.True(hit > closed * 0.9, $"{hit} of {closed} meshes entered through their centre");
    }

    [SkippableFact]
    public void ACreatureModelNamesItsCollisionMesh()
    {
        var fs = Require.Install(install.Fs);
        var loader = new ModelLoader(new XdbLoader(fs));
        const string model = "_(Model)/Creatures/Haven/Peasant.(Model).xdb";
        Assert.Equal("bin/AIGeometries/AEC49067-9649-45F1-923F-6FFBEB0B7C0E", loader.AiGeometryBinPath(model));
        var g = loader.LoadAiGeometry(model)!;
        // Standing at the origin: a ray down the model's axis enters it between its feet and about 2 units up.
        float t = g.Enter(new Vector3(0, 0, 50f), new Vector3(0, 0, -1), Vector3.Zero, 0f)!.Value;
        Assert.InRange(50f - t, 0.5f, 2.5f);
    }
}
