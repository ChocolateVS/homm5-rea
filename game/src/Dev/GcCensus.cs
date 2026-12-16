using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;

namespace H5Reborn.Dev
{

/// <summary>
/// `--gc-census[=SECONDS]` (dev): finds Godot objects that are freed by the .NET finalizer thread instead of an explicit
/// Dispose / Free on the main thread. Every frame it scans the bindings' registry of live wrappers (GodotSharp's
/// DisposablesTracker.GodotObjectInstances, by reflection) for new RefCounted wrappers, remembering their class, resource
/// path and the screen that was open; a wrapper whose weak reference died is one the garbage collector took (its native
/// object then goes on the finalizer thread: "free_rid can only be called from the render thread" for one with a RID).
/// Prints "[H5] gc-census: …" tallies of those every SECONDS (default 10) when they changed.
/// </summary>
public partial class GcCensus : Node
{
    static double _every;
    double _wait;
    readonly Dictionary<WeakReference<GodotObject>, string> _seen = new();
    readonly Dictionary<string, int> _collected = new();
    int _printed = -1;
    IDictionary? _registry;

    public static bool HandleArg(string arg)
    {
        if (arg != "--gc-census" && !arg.StartsWith("--gc-census=")) return false;
        _every = arg.Contains('=') ? double.Parse(arg[(arg.IndexOf('=') + 1)..], System.Globalization.CultureInfo.InvariantCulture) : 10;
        Callable.From(() => ((SceneTree)Engine.GetMainLoop()).Root.AddChild(new GcCensus { Name = "GcCensus", ProcessMode = ProcessModeEnum.Always }))
            .CallDeferred();
        return true;
    }

    public override void _Ready()
    {
        var t = typeof(GodotObject).Assembly.GetType("Godot.DisposablesTracker");
        _registry = t?.GetField("<GodotObjectInstances>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as IDictionary;
        if (_registry == null)
            GD.Print("[H5] gc-census: DisposablesTracker.GodotObjectInstances not found; fields: "
                + string.Join(", ", t?.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static).Select(f => $"{f.Name}:{f.FieldType}") ?? Array.Empty<string>()));
    }

    string Where()
    {
        var root = GetTree().Root;
        for (int i = root.GetChildCount() - 1; i >= 0; i--)
            if (root.GetChild(i) is { } n && n.Name.ToString() is var name && name.EndsWith("Screen")) return name;
        return "?";
    }

    public override void _Process(double delta)
    {
        if (_registry == null) return;
        string where = Where();
        var live = new HashSet<WeakReference<GodotObject>>();
        foreach (var k in _registry.Keys.Cast<WeakReference<GodotObject>>().ToArray())
        {
            live.Add(k);
            if (_seen.ContainsKey(k)) continue;
            if (!k.TryGetTarget(out var o) || o is not RefCounted rc) { _seen[k] = ""; continue; }
            string path = rc is Resource r && r.ResourcePath is { Length: > 0 } p ? " " + p : "";
            if (rc is ShaderMaterial sm)
            {
                path += " shader " + (sm.Shader is { } sh ? (sh.ResourcePath is { Length: > 0 } sp ? sp : $"#{sh.Code.Length}") : "null");
                foreach (var param in new[] { "tex", "atlas", "albedo" })
                    if (sm.GetShaderParameter(param).Obj is Texture2D t) { path += $" {param}={Game.Instance.CachedTexturePath(t) ?? t.ResourcePath}"; break; }
            }
            else if (rc is ImageTexture it) path += $" {it.GetWidth()}x{it.GetHeight()} {it.GetFormat()}";
            else if (rc is ArrayMesh am) path += $" surf {am.GetSurfaceCount()} {am.ResourceName}";
            else if (rc is Resource rn && rn.ResourceName is { Length: > 0 } n2) path += " " + n2;
            _seen[k] = $"{rc.GetClass()}{path} @{where}";
        }
        foreach (var (k, what) in _seen.ToArray())
        {
            bool alive = k.TryGetTarget(out _);
            if (alive && live.Contains(k)) continue;
            _seen.Remove(k);
            if (!alive && what.Length > 0) _collected[what] = _collected.GetValueOrDefault(what) + 1;
        }
        if ((_wait += delta) < _every) return;
        _wait = 0;
        int total = _collected.Values.Sum();
        if (total == _printed) return;
        _printed = total;
        GD.Print($"[H5] gc-census: {total} wrappers collected by the GC: "
            + string.Join(", ", _collected.OrderByDescending(kv => kv.Value).Where(kv => !kv.Key.StartsWith("RDUniform") && !kv.Key.StartsWith("InputEvent") && !kv.Key.StartsWith("RDTextureFormat")).Take(40).Select(kv => $"{kv.Key}={kv.Value}")));
    }
}

}
