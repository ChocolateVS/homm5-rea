using System.Buffers.Binary;
using System.Numerics;
using H5.Core.Ui.Binary;

namespace H5.Assets.Geometry;

/// <summary>
/// A model's collision mesh (bin/AIGeometries/&lt;uid&gt;, NAI::CGeometryInfo), what the exe's pick ray is tested against.
///
/// File layout (reader FUN_00bd2d70 → FUN_00bd3720 → FUN_00bd3650): <c>[4]</c> = version, <c>[1]</c> = the object:
/// <c>[2]</c> = 0x1c raw bytes (seven floats: the bounds the map's sphere test uses), <c>[3]</c> = the parts, a hash map
/// (<c>[3]</c> count, <c>[4]</c> bucket count, one <c>[1]</c> key and one <c>[2]</c> value per part). A part:
/// <c>[2]</c> vertices (<c>[1]</c> count, <c>[2]</c> raw float3), <c>[3]</c> the topology (<c>[2]</c> edges: two u16
/// vertex ids each; <c>[3]</c> triangles: three u16 edge references each, bit 15 = the edge runs backwards;
/// <c>[4]</c> a byte), <c>[4]</c> an int, <c>[5]</c> a list of 16-byte records (not used by the ray test).
/// </summary>
public sealed class AiGeometry
{
    public sealed class Part
    {
        public int Key;
        public Vector3[] Vertices = Array.Empty<Vector3>();
        /// <summary>Two vertex ids per edge.</summary>
        public ushort[] Edges = Array.Empty<ushort>();
        /// <summary>Three edge references per triangle (bit 15: reversed).</summary>
        public ushort[] Triangles = Array.Empty<ushort>();
    }

    /// <summary>The seven floats of the header chunk.</summary>
    public float[] Bounds = Array.Empty<float>();
    public List<Part> Parts = new();

    public static AiGeometry Decode(byte[] file)
    {
        var g = new AiGeometry();
        var obj = new ChunkSpan(file).Get(1);
        if (obj.Find(2) is { } hdr)
        {
            var b = hdr.Data.Bytes;
            g.Bounds = new float[b.Length / 4];
            for (int i = 0; i < g.Bounds.Length; i++) g.Bounds[i] = BinaryPrimitives.ReadSingleLittleEndian(b.Slice(i * 4, 4));
        }
        if (obj.Find(3) is not { } map) return g;
        var keys = new List<int>();
        foreach (var c in map.Data.Children())
        {
            if (c.Id == 1) keys.Add(c.Data.AsInt32());
            if (c.Id != 2) continue;
            var part = new Part { Key = g.Parts.Count < keys.Count ? keys[g.Parts.Count] : g.Parts.Count };
            if (c.Data.Find(2)?.Data.Find(2) is { } verts)
            {
                var b = verts.Data.Bytes;
                part.Vertices = new Vector3[b.Length / 12];
                for (int i = 0; i < part.Vertices.Length; i++)
                    part.Vertices[i] = new Vector3(
                        BinaryPrimitives.ReadSingleLittleEndian(b.Slice(i * 12, 4)),
                        BinaryPrimitives.ReadSingleLittleEndian(b.Slice(i * 12 + 4, 4)),
                        BinaryPrimitives.ReadSingleLittleEndian(b.Slice(i * 12 + 8, 4)));
            }
            if (c.Data.Find(3) is { } topo)
            {
                part.Edges = Shorts(topo.Data.Find(2)?.Data.Find(2)?.Data, 2);
                part.Triangles = Shorts(topo.Data.Find(3)?.Data.Find(2)?.Data, 3);
            }
            g.Parts.Add(part);
        }
        return g;
    }

    static ushort[] Shorts(ChunkSpan? raw, int per)
    {
        if (raw is not { } r) return Array.Empty<ushort>();
        var b = r.Bytes;
        var a = new ushort[b.Length / (2 * per) * per];
        for (int i = 0; i < a.Length; i++) a[i] = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(i * 2, 2));
        return a;
    }

    /// <summary>
    /// The distance along a ray at which it enters this mesh placed at <paramref name="position"/> and turned by
    /// <paramref name="angle"/> about Z (the hull matrix of FUN_00a70650 / FUN_00cf8620, scale 1), or null when the
    /// line misses it. Narrow phase of the exe's collision map (FUN_00c85f00, FUN_00c86660, FUN_00c86340, FUN_00a3ee90):
    /// the ray is the meeting line of two planes; each vertex gets its two plane distances (u, v), each edge
    /// e = v_b·u_a − v_a·u_b, and a triangle whose three signed edge values are all negative is an entry, all positive
    /// an exit; t = ((v0 − origin)·n) / (n·dir). Entries and exits are sorted and paired in order, so a part gives a
    /// hit only when it has both, and the hit's distance is its smallest entry. The line is endless: t may be negative.
    /// The exe takes the two planes into the hull's space; here the vertices are taken into the world instead.
    /// </summary>
    public float? Enter(Vector3 origin, Vector3 dir, Vector3 position, float angle)
    {
        float ax = MathF.Abs(dir.X), ay = MathF.Abs(dir.Y), az = MathF.Abs(dir.Z);
        // FUN_00c85f00: n1 = dir × X, or dir × Y when X is the direction's largest component; n2 = dir × n1.
        var n1 = ax <= ay || ax <= az ? new Vector3(0, dir.Z, -dir.Y) : new Vector3(-dir.Z, 0, dir.X);
        n1 = Vector3.Normalize(n1);
        var n2 = Vector3.Normalize(Vector3.Cross(dir, n1));
        float d1 = -Vector3.Dot(n1, origin), d2 = -Vector3.Dot(n2, origin);
        float cos = MathF.Cos(angle), sin = MathF.Sin(angle);

        float? best = null;
        foreach (var part in Parts)
        {
            int nv = part.Vertices.Length;
            var world = new Vector3[nv];
            var u = new float[nv];
            var v = new float[nv];
            for (int i = 0; i < nv; i++)
            {
                var p = part.Vertices[i];
                var w = new Vector3(p.X * cos - p.Y * sin + position.X, p.X * sin + p.Y * cos + position.Y, p.Z + position.Z);
                world[i] = w;
                u[i] = Vector3.Dot(n1, w) + d1;
                v[i] = Vector3.Dot(n2, w) + d2;
                if (u[i] * u[i] + v[i] * v[i] < 1e-6f) u[i] = -0.001f;
            }
            int ne = part.Edges.Length / 2;
            var e = new float[ne];
            for (int i = 0; i < ne; i++)
            {
                int a = part.Edges[i * 2], b = part.Edges[i * 2 + 1];
                if (a >= nv || b >= nv) continue;
                e[i] = v[b] * u[a] - v[a] * u[b];
                if (e[i] == 0f) e[i] = 1e-6f;
            }
            float entry = float.PositiveInfinity;
            bool exits = false;
            for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
            {
                ushort r0 = part.Triangles[t], r1 = part.Triangles[t + 1], r2 = part.Triangles[t + 2];
                if ((r0 & 0x7fff) >= ne || (r1 & 0x7fff) >= ne || (r2 & 0x7fff) >= ne) continue;
                float s0 = (r0 >> 15 != 0 ? -1f : 1f) * e[r0 & 0x7fff];
                float s1 = (r1 >> 15 != 0 ? -1f : 1f) * e[r1 & 0x7fff];
                float s2 = (r2 >> 15 != 0 ? -1f : 1f) * e[r2 & 0x7fff];
                if (s0 > 0 && s1 > 0 && s2 > 0) { exits = true; continue; }
                if (!(s0 < 0 && s1 < 0 && s2 < 0)) continue;
                // FUN_00c86170: the triangle's corners from its first two edge references.
                int i0, i1, i2;
                if (r0 >> 15 != 0) { i0 = part.Edges[(r0 & 0x7fff) * 2 + 1]; i1 = part.Edges[(r0 & 0x7fff) * 2]; }
                else { i0 = part.Edges[(r0 & 0x7fff) * 2]; i1 = part.Edges[(r0 & 0x7fff) * 2 + 1]; }
                i2 = r1 >> 15 != 0 ? part.Edges[(r1 & 0x7fff) * 2] : part.Edges[(r1 & 0x7fff) * 2 + 1];
                if (i0 >= nv || i1 >= nv || i2 >= nv) continue;
                // FUN_00c86340.
                var n = Vector3.Normalize(Vector3.Cross(world[i1] - world[i0], world[i2] - world[i0]));
                float nd = Vector3.Dot(n, dir);
                // An edge-on triangle (n·dir exactly 0): the exe's edge-crossing fallback is not ported; its last resort
                // (the first corner's distance along the ray) is used.
                float dist = nd == 0f || float.IsNaN(nd)
                    ? Vector3.Dot(dir, world[i0] - origin) / dir.Length()
                    : Vector3.Dot(world[i0] - origin, n) / nd;
                if (dist < entry) entry = dist;
            }
            if (exits && entry < float.PositiveInfinity && (best is not { } b0 || entry < b0)) best = entry;
        }
        return best;
    }
}
