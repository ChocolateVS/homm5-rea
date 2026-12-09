namespace H5.Combat;

/// <summary>
/// The walk along a move path as the exe's animation path plays it (NVisit::CAnimationPath, vtable 00e44c20, built by
/// 008b9ab0 from the move builder's type-4 record; per-frame evaluator 00b15dc0 → 00a44870 → 00a44150; the logic's
/// "position and yaw at time T" 008b7b70 → 00a449f0 is the same curve). The distance d = time · speed is consumed
/// segment by segment by chord length L, u = rest / L, and inside a segment the point runs on a Catmull-Rom cubic:
/// m0 = (P[i+1] − P[i−1]) · 0.5 (P[i−1] = P[i] on the first segment), m1 = (P[i+2] − P[i]) · 0.5 (P[i+2] = P[i+1] on
/// the last), D = (P[i+1] − P[i]) − m0, a = (m1 − m0) − 2D, b = D − a; position = ((a·u + b)·u + m0)·u + P[i],
/// tangent = (2b + 3a·u)·u + m0 (constants 0.5 at 00e0ab70, 3.0 at 00e13280). The facing is the tangent's atan2
/// (004b45e0): no turn rate — through a corner cell the stack faces the chord from the cell before to the cell after.
/// The halved end tangents make the first segment ease in and the last ease out; every segment still takes L / speed.
/// </summary>
public static class ExePathSpline
{
    /// <summary>Cumulative chord lengths: [0] = 0, [i] = length up to point i.</summary>
    public static float[] Lengths(IReadOnlyList<(float X, float Y, float Z)> p)
    {
        var l = new float[p.Count];
        for (int i = 1; i < p.Count; i++)
        {
            float dx = p[i].X - p[i - 1].X, dy = p[i].Y - p[i - 1].Y, dz = p[i].Z - p[i - 1].Z;
            l[i] = l[i - 1] + MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        return l;
    }

    /// <summary>Position and tangent at distance <paramref name="dist"/> along the path (clamped to its ends).</summary>
    public static ((float X, float Y, float Z) Pos, (float X, float Y, float Z) Tangent) At(
        IReadOnlyList<(float X, float Y, float Z)> p, float[] lengths, float dist)
    {
        int n = p.Count;
        if (n == 1) return (p[0], default);
        int i = 0;
        while (i < n - 2 && dist > lengths[i + 1]) i++;
        float len = lengths[i + 1] - lengths[i];
        float u = len > 0 ? Math.Clamp((dist - lengths[i]) / len, 0f, 1f) : 1f;
        var p0 = p[i]; var p1 = p[i + 1];
        var pm = i > 0 ? p[i - 1] : p0;
        var pn = i + 2 < n ? p[i + 2] : p1;
        return (new(Axis(pm.X, p0.X, p1.X, pn.X, u, out float tx), Axis(pm.Y, p0.Y, p1.Y, pn.Y, u, out float ty), Axis(pm.Z, p0.Z, p1.Z, pn.Z, u, out float tz)),
            new(tx, ty, tz));
    }

    static float Axis(float pm, float p0, float p1, float pn, float u, out float tangent)
    {
        float m0 = (p1 - pm) * 0.5f, m1 = (pn - p0) * 0.5f;
        float d = (p1 - p0) - m0;
        float a = (m1 - m0) - 2f * d;
        float b = d - a;
        tangent = (2f * b + 3f * a * u) * u + m0;
        return ((a * u + b) * u + m0) * u + p0;
    }
}
