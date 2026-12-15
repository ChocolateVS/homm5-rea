using Godot;
using H5.Assets.Effects;
using H5.Assets.Model;
using H5Reborn.Render;

namespace H5Reborn.Effects;

/// <summary>
/// Plays an original (Shot): a flying missile (model and/or trail effect) or a chain of
/// line-segment effects, then the strike visual, calling <c>onHit</c> at impact.
///
/// Missile flight (exe 00a71810): the trajectory 00b3f840 is 21 points (20 segments) from the muzzle to the hit
/// point, point i at s = i / 20: the straight line plus (1 − (2s − 1)²) × Height × distance of height (SShot +0x68
/// Height, +0x64 Speed in world units per millisecond); the flight lasts ROUND(length of that polyline / (Speed ×
/// animation speed)) ms (008b8a70 → 00a44140 / 00a440d0: the sum of the segments' lengths). The missile is moved
/// along the polyline at constant speed (the path animation itself, 008ad190, is not traced). A siege shot across
/// the wall takes a higher arc (00a6b710): Height becomes (d × Height + 6) / d, d = shooter position → hit point
/// (<c>wallArc</c>; the rule is <see cref="H5.Combat.Battle.ShotArcsOverTheWall"/>).
/// </summary>
public partial class ProjectilePlayer : Node3D
{
    ShotDef _shot = null!;
    Vector3 _from, _to;
    float _duration, _apex, _t, _extraHeight;
    Vector3[]? _path;
    float[]? _pathLength;
    const int PathSegments = 20;
    Action? _onHit;
    Node3D? _missile;
    EffectPlayer? _trail;
    bool _hit;

    /// <summary>
    /// Fires a shot from <paramref name="shooter"/> (its facing gives forward/right for the
    /// start offsets) towards world point <paramref name="to"/>. Returns null if the shot is unknown.
    /// </summary>
    public static ProjectilePlayer? Fire(string shotXdb, Node3D world, Node3D shooter, Vector3 to, Action? onHit = null, float wallArc = 0f)
    {
        var shot = EffectAssets.Loader.LoadShot(shotXdb);
        if (shot == null) { onHit?.Invoke(); return null; }

        var basis = shooter.GlobalBasis.Orthonormalized();
        var fwd = -basis.Z; // creature models face -Z after the Z-up → Y-up conversion and LookAt
        var right = basis.X;
        var m = shot.Missile;
        var from = shooter.GlobalPosition + fwd * m.ForwardOffset + Vector3.Up * m.StartZOffset + right * m.RightOffset;

        var p = new ProjectilePlayer { _shot = shot, _from = from, _to = to, _onHit = onHit, Name = "Shot" };
        // 00a6b710: the extra height is spread over the distance from the shooter's position (not the muzzle).
        float reach = shooter.GlobalPosition.DistanceTo(to);
        if (wallArc > 0f && reach > 1e-3f) p._extraHeight = wallArc / reach;
        world.AddChild(p);
        p.Start(world);
        return p;
    }

    /// <summary>
    /// The time <see cref="Fire(string, Node3D, Node3D, Vector3, Action?, float)"/> would take from the launch to the hit
    /// (the <see cref="FlightTime"/> of the shot it makes), for a shooter at <paramref name="shooterPos"/> facing
    /// <paramref name="basis"/>; null for an unknown shot. Used to schedule an action's playback ahead (PlaybackPlan).
    /// </summary>
    public static float? PredictFlight(string shotXdb, Vector3 shooterPos, Basis basis, Vector3 to, float wallArc = 0f)
    {
        var shot = EffectAssets.Loader.LoadShot(shotXdb);
        if (shot == null) return null;
        basis = basis.Orthonormalized();
        var m = shot.Missile;
        var from = shooterPos + -basis.Z * m.ForwardOffset + Vector3.Up * m.StartZOffset + basis.X * m.RightOffset;
        float reach = shooterPos.DistanceTo(to);
        return Duration(shot, from, to, wallArc > 0f && reach > 1e-3f ? wallArc / reach : 0f);
    }

    /// <summary>The flight (missile) or line + strike delay (line shot) time of <see cref="Start"/>, in seconds.</summary>
    static float Duration(ShotDef shot, Vector3 from, Vector3 to, float extraHeight)
    {
        float dist = from.DistanceTo(to);
        var m = shot.Missile;
        if ((m.ModelPath != null || m.EffectPath != null) && m.Speed > 0f)
        {
            float apex = (m.Height + extraHeight) * dist, length = 0f;
            var prev = from;
            for (int i = 1; i <= PathSegments; i++)
            {
                float s = i * (1f / PathSegments), k = i * 2 * (1f / PathSegments) - 1f;
                var q = from.Lerp(to, s) + Vector3.Up * ((1f - k * k) * apex);
                length += prev.DistanceTo(q);
                prev = q;
            }
            return MathF.Round(length / m.Speed, MidpointRounding.ToEven) / 1000f;
        }
        return LineDuration(shot, dist) + shot.StrikeDelayMs / 1000f;
    }

    /// <summary>Fires between two world points without a shooter node.</summary>
    public static ProjectilePlayer? Fire(string shotXdb, Node3D world, Vector3 from, Vector3 to, Action? onHit = null)
    {
        var shot = EffectAssets.Loader.LoadShot(shotXdb);
        if (shot == null) { onHit?.Invoke(); return null; }
        var p = new ProjectilePlayer { _shot = shot, _from = from, _to = to, _onHit = onHit, Name = "Shot" };
        world.AddChild(p);
        p.Start(world);
        return p;
    }

    void Start(Node3D world)
    {
        if (_shot.StartEffectPath != null)
        {
            float yaw = _shot.RotateStartEffectToTarget ? YawTowards(_from, _to) : 0f;
            EffectPlayer.PlayAt(_shot.StartEffectPath, world, _from, yaw);
        }

        float dist = _from.DistanceTo(_to);
        var m = _shot.Missile;
        bool missile = m.ModelPath != null || m.EffectPath != null;
        if (_shot.Line.Effects.Count > 0)
            PlayLine(world, dist);

        if (missile && m.Speed > 0f)
        {
            _apex = (m.Height + _extraHeight) * dist;
            _path = new Vector3[PathSegments + 1];
            _pathLength = new float[PathSegments + 1];
            for (int i = 0; i <= PathSegments; i++)
            {
                float s = i * (1f / PathSegments), k = i * 2 * (1f / PathSegments) - 1f;
                _path[i] = _from.Lerp(_to, s) + Vector3.Up * ((1f - k * k) * _apex);
                if (i > 0) _pathLength[i] = _pathLength[i - 1] + _path[i - 1].DistanceTo(_path[i]);
            }
            _duration = MathF.Round(_pathLength[PathSegments] / m.Speed, MidpointRounding.ToEven) / 1000f;
            if (m.ModelPath != null && Game.Instance.Fs.Exists(m.ModelPath))
            {
                _missile = ModelBuilder.Build(new ModelLoader(Game.Instance.Xdb).Load(m.ModelPath));
                AddChild(_missile);
            }
            if (m.EffectPath != null)
            {
                var holder = new Node3D { Name = "Trail" };
                AddChild(holder);
                _trail = EffectPlayer.Play(m.EffectPath, holder);
                if (_trail != null) _trail.AutoFree = false;
                _missile ??= holder;
            }
            UpdateFlight(0f);
        }
        else
        {
            // Instant / line shots: strike after the line has been drawn plus StrikeDelay.
            _duration = LineDuration(_shot, dist) + _shot.StrikeDelayMs / 1000f;
        }
    }

    /// <summary>The time a line shot of this length takes (00a71ad0's return minus its start), in seconds.</summary>
    public static float LineDuration(ShotDef shot, float dist)
    {
        var l = shot.Line;
        if (l.Effects.Count == 0 || l.SegmentLength <= 0f) return 0f;
        // 00a71ad0 returns the time after the last step: one StepDelay per segment drawn (SkipSegmentsNumber .. count − 1).
        return Math.Max(0, LineSegments(dist, l.SegmentLength) - Math.Max(0, l.SkipSegmentsNumber)) * l.StepDelayMs / 1000f;
    }

    /// <summary>
    /// The segment count of a line shot (exe 00a71ad0 @ 00a71be8..00a71c1a): the muzzle → hit point length (00465720)
    /// / SegmentLength + 0.75 (float 00e34c5c), truncated (the FISTP runs with the control word's rounding bits set to
    /// chop) — a last piece shorter than a quarter of a segment gets no effect, and neither does a line that short.
    /// </summary>
    static int LineSegments(float dist, float segmentLength) =>
        segmentLength > 0f ? (int)MathF.Truncate(dist / segmentLength + 0.75f) : 1;

    void PlayLine(Node3D world, float dist)
    {
        // A chain of effects placed every SegmentLength along the line, skipping the first
        // SkipSegmentsNumber segments, each started StepDelay after the previous one and
        // living EffectLifeTime.
        var l = _shot.Line;
        float seg = l.SegmentLength > 0f ? l.SegmentLength : dist;
        int count = LineSegments(dist, seg);
        // 00a71ad0: every segment's effect is placed (008b95e0) with the line's yaw (004b5d40: atan2 of the horizontal
        // difference, 0 for none) and its pitch (00a69ca0: −atan2(dz, |dxy|) of the line, the walk path's convention),
        // so the effect's forward axis follows the line in 3D, not only around the vertical.
        var d = _to - _from;
        float horiz = new Vector2(d.X, d.Z).Length();
        float yaw = horiz > 0f ? YawTowards(_from, _to) : 0f;
        var basis = new Basis(Vector3.Up, yaw) * new Basis(Vector3.Right, Mathf.Atan2(d.Y, horiz));
        var dir = dist > 0f ? d / dist : Vector3.Forward;
        for (int i = Math.Max(0, l.SkipSegmentsNumber); i < count; i++)
        {
            // 00a71ad0: segment i's effect stands at muzzle + i × SegmentLength along the line (its start, not its middle),
            // lives EffectLifeTime and starts StepDelay after the one before, both divided by the animation speed.
            var pos = _from + dir * Math.Min(dist, i * seg);
            var effect = l.Effects[i % l.Effects.Count];
            float delay = (i - Math.Max(0, l.SkipSegmentsNumber)) * l.StepDelayMs / 1000f;
            float life = l.EffectLifeTimeMs / 1000f;
            var timer = GetTree().CreateTimer(delay);
            timer.Timeout += () =>
            {
                var fx = EffectPlayer.Play(effect, world, new Transform3D(basis, pos));
                if (fx != null && life > 0f) GetTree().CreateTimer(life).Timeout += () => { if (IsInstanceValid(fx)) fx.Stop(); };
            };
        }
    }

    static float YawTowards(Vector3 from, Vector3 to)
    {
        var d = to - from;
        return Mathf.Atan2(-d.X, -d.Z);
    }

    void UpdateFlight(float t)
    {
        if (_missile == null || _duration <= 0f || _path == null || _pathLength == null) return;
        float along = Math.Clamp(t / _duration, 0f, 1f) * _pathLength[PathSegments];
        int seg = 1;
        while (seg < PathSegments && _pathLength[seg] < along) seg++;
        float span = _pathLength[seg] - _pathLength[seg - 1];
        var pos = span > 1e-6f ? _path[seg - 1].Lerp(_path[seg], (along - _pathLength[seg - 1]) / span) : _path[seg];
        // Face along the segment.
        var vel = _path[seg] - _path[seg - 1];
        _missile.GlobalPosition = pos;
        if (vel.LengthSquared() > 1e-6f)
            _missile.LookAt(pos + vel, Mathf.Abs(vel.Normalized().Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up);
    }

    /// <summary>Preview: places the shot at <paramref name="time"/> seconds of flight and holds it.</summary>
    public void HoldAt(float time)
    {
        ProcessMode = ProcessModeEnum.Disabled;
        _t = time;
        UpdateFlight(time);
        if (_trail != null && IsInstanceValid(_trail)) { _trail.TimeScale = 0f; _trail.Seek(time); }
    }

    /// <summary>Total flight time in seconds (trajectory length / speed).</summary>
    public float FlightTime => _duration;

    public override void _Process(double delta)
    {
        _t += (float)delta;
        UpdateFlight(_t);
        if (!_hit && _t >= _duration)
        {
            _hit = true;
            if (_missile != null && _missile != _trail?.GetParent()) _missile.Visible = false;
            _trail?.Stop();
            Strike();
        }
        if (_hit && (_trail == null || !IsInstanceValid(_trail) || _t > _duration + 3f))
            QueueFree();
    }

    void Strike()
    {
        _onHit?.Invoke();
        if (_shot.StrikeVisualPath != null && GetParent() is Node3D world)
            SpellVisualPlayer.Play(_shot.StrikeVisualPath, world, _to);
    }
}

/// <summary>Plays a (SpellVisual): its effect after HitDelay, its sound, and reports the hit.</summary>
public static class SpellVisualPlayer
{
    public static EffectPlayer? Play(string spellVisualXdb, Node3D world, Vector3 at, Action? onHit = null)
    {
        var sv = EffectAssets.Loader.LoadSpellVisual(spellVisualXdb);
        if (sv == null) { onHit?.Invoke(); return null; }
        if (sv.SoundPath != null) Audio.SoundLibrary.Play(sv.SoundPath, world);
        EffectPlayer? fx = sv.EffectPath != null ? EffectPlayer.PlayAt(sv.EffectPath, world, at) : null;
        if (onHit != null)
        {
            if (sv.HitDelay > 0f) world.GetTree().CreateTimer(sv.HitDelay).Timeout += onHit;
            else onHit();
        }
        return fx;
    }

    /// <summary>Plays the first visual of a spell (GameMechanics/Spell/... xdb) at a world point.</summary>
    public static EffectPlayer? PlaySpell(string spellXdb, Node3D world, Vector3 at, Action? onHit = null)
    {
        var visuals = EffectAssets.Loader.LoadSpellVisuals(spellXdb);
        if (visuals.Count == 0) { onHit?.Invoke(); return null; }
        return Play(visuals[0].Path, world, at, onHit);
    }
}
