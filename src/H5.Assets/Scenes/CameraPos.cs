using System.Globalization;
using System.Numerics;
using System.Xml.Linq;

namespace H5.Assets.Scenes;

/// <summary>
/// The original engine's camera placement record (Rod, Pitch, Yaw, Roll, FOV, clip
/// distances, Anchor) used by dialog-scene cameras, adventure-map dialog cameras and
/// MoveCamera. Field order and offsets come from its serializer (H5_Game.exe 009fedd0).
///
/// Orientation (exe 007cd120): angles are radians; the rotation is built from half-angle
/// quaternions about the world axes — Pitch about X, Roll about Y, Yaw about Z — so the
/// camera's forward axis is +Y and its up axis +Z before rotation:
///   forward = (−sin Yaw·cos Pitch, cos Yaw·cos Pitch, sin Pitch)
/// i.e. negative pitch looks down. Anchor is the point looked at, in world units
/// (2 per map tile); the eye sits Rod units behind it along −forward. Coordinates are
/// the original's Z-up space; the client maps them to Godot.
/// </summary>
public readonly record struct CameraPos(float Rod, float Pitch, float Yaw, float Roll, float Fov,
    float ClipMin, float ClipMax, Vector3 Anchor)
{
    public static readonly CameraPos Default = new(30, -0.7f, 0, 0, 35, 1, 500, Vector3.Zero);

    public Vector3 Forward => new(-MathF.Sin(Yaw) * MathF.Cos(Pitch), MathF.Cos(Yaw) * MathF.Cos(Pitch), MathF.Sin(Pitch));

    /// <summary>Up vector after Pitch and Roll (the exe rotates (0,0,1) by the same quaternion).</summary>
    public Vector3 Up => Vector3.Transform(Vector3.UnitZ, Rotation);

    public Quaternion Rotation =>
        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Yaw) *
        Quaternion.CreateFromAxisAngle(Vector3.UnitX, Pitch) *
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, Roll);

    public Vector3 Eye => Anchor - Forward * Rod;

    public static CameraPos Read(XElement? pos)
    {
        if (pos == null) return Default;
        static float F(XElement? e, float d) =>
            H5.Core.Data.XmlHelpers.FloatValue(e, d);
        var a = pos.Element("Anchor");
        return new CameraPos(F(pos.Element("Rod"), 30), F(pos.Element("Pitch"), 0), F(pos.Element("Yaw"), 0),
            F(pos.Element("Roll"), 0), F(pos.Element("FOV"), 35), F(pos.Element("ClipDistanceMin"), 1),
            F(pos.Element("ClipDistanceMax"), 500),
            new Vector3(F(a?.Element("x"), 0), F(a?.Element("y"), 0), F(a?.Element("z"), 0)));
    }

    /// <summary>
    /// A dialog camera set's start or finish camera (0076c6d0): d = <paramref name="correctionRot"/> − the camera's
    /// <paramref name="cameraRot"/>; the anchor's x, y are turned by d about Z and moved by <paramref name="diff"/>
    /// (z: + diff.z − <paramref name="shiftZ"/>, the scene's CameraShiftZ); yaw + d; Rod, Pitch, Roll, FOV as recorded.
    /// </summary>
    public static CameraPos DialogResolve(in CameraPos p, float cameraRot, Vector3 diff, float correctionRot, float shiftZ)
    {
        float d = correctionRot - cameraRot, c = MathF.Cos(d), s = MathF.Sin(d);
        var a = p.Anchor;
        var anchor = new Vector3(c * a.X - s * a.Y + diff.X, s * a.X + c * a.Y + diff.Y, a.Z + diff.Z - shiftZ);
        return p with { Anchor = anchor, Yaw = p.Yaw + d };
    }

    /// <summary>0076c4f0, UniformCameraMovement 0: (atan((t − 0.5)·10) / atan(5.0) + 1)·0.5 (10.0f 00e22820, 5.0 00e21c18).</summary>
    public static float DialogEase(float t) => (float)((Math.Atan((t - 0.5f) * 10f) / Math.Atan(5.0) + 1.0) * 0.5);

    /// <summary>
    /// The dialog camera between a set's start and finish (0076c8a3..0076c90d, then 0076cd40 / 0076ce00 / 0076cc80):
    /// IgnoreYawDiff keeps the start yaw; Direction 0 turns towards decreasing yaw (start + 2π when start &lt; finish,
    /// then + Circles·2π on the start), otherwise towards increasing yaw (finish + 2π when start &gt; finish, then
    /// + Circles·2π on the finish); every field then moves linearly by <paramref name="t"/>.
    /// </summary>
    public static CameraPos DialogLerp(in CameraPos a, in CameraPos b, float t, bool ignoreYawDiff, int direction, int circles)
    {
        const float Tau = 6.2831855f; // 00e155a8
        float y0 = a.Yaw, y1 = b.Yaw;
        if (ignoreYawDiff) y1 = y0;
        else if (direction == 0) { if (y0 < y1) y0 += Tau; y0 += circles * Tau; }
        else { if (y0 > y1) y1 += Tau; y1 += circles * Tau; }
        float L(float x, float y) => x + (y - x) * t;
        return new CameraPos(L(a.Rod, b.Rod), L(a.Pitch, b.Pitch), L(y0, y1), L(a.Roll, b.Roll), L(a.Fov, b.Fov),
            L(a.ClipMin, b.ClipMin), L(a.ClipMax, b.ClipMax), Vector3.Lerp(a.Anchor, b.Anchor, t));
    }
}
