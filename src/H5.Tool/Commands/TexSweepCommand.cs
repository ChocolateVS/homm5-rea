using H5.Assets.Model;
using H5.Assets.Textures;
using H5.Core.Xdb;

namespace H5.Tool.Commands;

sealed class TexSweepCommand : ICommand
{
    public string Name => "tex-sweep";
    public string Help => "tex-sweep [prefix]  - every (Model) xdb: materials whose diffuse texture is missing or does not decode";

    public int Run(ToolContext ctx, string[] args)
    {
        var prefix = args.Length > 0 ? args[0] : "";
        var loader = new ModelLoader(new XdbLoader(ctx.Fs));
        int models = 0, bad = 0;
        var decoded = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        bool all = args.Contains("--all");
        if (all) prefix = args.FirstOrDefault(a => a != "--all") ?? "";
        var xdbl = new XdbLoader(ctx.Fs);
        foreach (var path in ctx.Fs.Paths.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (p.EndsWith(".(model).xdb", StringComparison.OrdinalIgnoreCase)
                     || all && p.EndsWith(".xdb", StringComparison.OrdinalIgnoreCase) && !p.Contains(").xdb", StringComparison.OrdinalIgnoreCase)
                        && !p.Contains("-geom", StringComparison.OrdinalIgnoreCase) && !p.Contains("-skel", StringComparison.OrdinalIgnoreCase))).OrderBy(p => p))
        {
            if (!path.EndsWith(".(model).xdb", StringComparison.OrdinalIgnoreCase))
            {
                try { if (xdbl.Load(path).Root?.Name.LocalName != "Model") continue; } catch { continue; }
            }
            models++;
            ModelAsset asset;
            try { asset = loader.Load(path); }
            catch (Exception e) { Console.WriteLine($"LOADFAIL {path}: {e.Message}"); bad++; continue; }
            for (int i = 0; i < asset.Materials.Count; i++)
            {
                var m = asset.Materials[i];
                string? problem = null;
                if (m.DiffuseTexture == null) problem = "no diffuse texture";
                else
                {
                    if (!decoded.TryGetValue(m.DiffuseTexture, out problem))
                    {
                        try { var b = ctx.Fs.ReadAllBytes(m.DiffuseTexture); DdsDecoder.Decode(b); problem = null; }
                        catch (Exception e) { problem = "decode: " + e.Message; }
                        decoded[m.DiffuseTexture] = problem;
                    }
                }
                if (problem != null)
                {
                    bad++;
                    Console.WriteLine($"{path} mat{i} [{m.SourcePath}] {m.AlphaMode} {m.LightingMode}: {problem}");
                }
            }
        }
        Console.WriteLine($"{models} models, {bad} problems");
        return 0;
    }
}

sealed class DdsFormatsCommand : ICommand
{
    public string Name => "dds-formats";
    public string Help => "dds-formats [prefix] [-v FORMAT] - histogram of .dds pixel formats (fourCC/bpp/masks/mips)";

    public int Run(ToolContext ctx, string[] args)
    {
        var prefix = args.Length > 0 ? args[0] : "";
        var show = args.Length > 2 && args[1] == "-v" ? args[2] : null;
        var hist = new Dictionary<string, int>();
        foreach (var p in ctx.Fs.Paths.Where(p => p.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            var d = ctx.Fs.ReadAllBytes(p);
            string key;
            if (d.Length < 128) key = "short";
            else
            {
                uint flags = BitConverter.ToUInt32(d, 80), fcc = BitConverter.ToUInt32(d, 84);
                int bpp = BitConverter.ToInt32(d, 88);
                key = (flags & 4) != 0 ? "FCC " + System.Text.Encoding.ASCII.GetString(d, 84, 4)
                    : $"flags{flags:x} bpp{bpp} r{BitConverter.ToUInt32(d, 92):x} g{BitConverter.ToUInt32(d, 96):x} b{BitConverter.ToUInt32(d, 100):x} a{BitConverter.ToUInt32(d, 104):x}";
                key += $" caps2:{BitConverter.ToUInt32(d, 112):x}";
            }
            hist[key] = hist.GetValueOrDefault(key) + 1;
            if (show != null && key.Contains(show)) Console.WriteLine($"  {p}");
        }
        foreach (var (k, n) in hist.OrderByDescending(kv => kv.Value)) Console.WriteLine($"{n,7} {k}");
        return 0;
    }
}

sealed class DdsPngCommand : ICommand
{
    public string Name => "dds-png";
    public string Help => "dds-png <dds> <out.png>  - decode a .dds to PNG";
    public int Run(ToolContext ctx, string[] args)
    {
        var img = DdsDecoder.Decode(ctx.Fs.ReadAllBytes(args[0]));
        File.WriteAllBytes(args[1], H5.Assets.Textures.PngWriter.Encode(img));
        long a = 0; for (int i = 3; i < img.Pixels.Length; i += 4) a += img.Pixels[i];
        Console.WriteLine($"{img.Width}x{img.Height} mean alpha {a / (img.Pixels.Length / 4)}");
        return 0;
    }
}

sealed class DdsAvgCommand : ICommand
{
    public string Name => "dds-avg";
    public string Help => "dds-avg <prefix>  - mean RGBA of every .dds under a prefix";
    public int Run(ToolContext ctx, string[] args)
    {
        foreach (var p in ctx.Fs.Paths.Where(p => p.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && p.StartsWith(args[0], StringComparison.OrdinalIgnoreCase)).OrderBy(p => p))
        {
            try
            {
                var img = DdsDecoder.Decode(ctx.Fs.ReadAllBytes(p));
                long r = 0, g = 0, b = 0, a = 0; int n = img.Pixels.Length / 4;
                for (int i = 0; i < img.Pixels.Length; i += 4) { r += img.Pixels[i]; g += img.Pixels[i + 1]; b += img.Pixels[i + 2]; a += img.Pixels[i + 3]; }
                Console.WriteLine($"{r / n,4} {g / n,4} {b / n,4} {a / n,4}  {img.Width}x{img.Height} {p}");
            }
            catch (Exception e) { Console.WriteLine($"FAIL {p}: {e.Message}"); }
        }
        return 0;
    }
}

sealed class CragSweepCommand : ICommand
{
    public string Name => "crag-sweep";
    public string Help => "crag-sweep [prefix]  - (Model) xdbs with CragTerrain parts: their height span and share of steep triangles";

    public int Run(ToolContext ctx, string[] args)
    {
        var prefix = args.Length > 0 ? args[0] : "";
        var loader = new ModelLoader(new XdbLoader(ctx.Fs));
        int n = 0;
        var xdbl = new XdbLoader(ctx.Fs);
        foreach (var path in ctx.Fs.Paths.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && p.EndsWith(".xdb", StringComparison.OrdinalIgnoreCase)
                     && (p.EndsWith(".(model).xdb", StringComparison.OrdinalIgnoreCase) || !p.Contains(").xdb", StringComparison.OrdinalIgnoreCase)
                        && !p.Contains("-geom", StringComparison.OrdinalIgnoreCase) && !p.Contains("-skel", StringComparison.OrdinalIgnoreCase))).OrderBy(p => p))
        {
            if (!path.EndsWith(".(model).xdb", StringComparison.OrdinalIgnoreCase))
            {
                try { if (xdbl.Load(path).Root?.Name.LocalName != "Model") continue; } catch { continue; }
            }
            ModelAsset a;
            try { a = loader.Load(path); } catch { continue; }
            foreach (var part in a.Mesh.Parts)
            {
                if (part.MaterialIndex >= a.Materials.Count) continue;
                var src = a.Materials[part.MaterialIndex].SourcePath;
                if (src == null || !src.EndsWith("/CragTerrain.(Material).xdb", StringComparison.OrdinalIgnoreCase)) continue;
                if (part.Positions.Length == 0) continue;
                float zmin = part.Positions.Min(p => p.Z), zmax = part.Positions.Max(p => p.Z);
                int steep = 0, tris = part.Indices.Length / 3;
                for (int t = 0; t < tris; t++)
                {
                    var p0 = part.Positions[part.Indices[3 * t]]; var p1 = part.Positions[part.Indices[3 * t + 1]]; var p2 = part.Positions[part.Indices[3 * t + 2]];
                    var nrm = System.Numerics.Vector3.Cross(p1 - p0, p2 - p0);
                    if (nrm.Length() > 0 && MathF.Abs(nrm.Z) / nrm.Length() < 0.5f) steep++;
                }
                n++;
                if (args.Contains("--uv"))
                {
                    // Least-squares fit uv ~ a*x + b*y + c over the part: residual tells whether the UVs are a top-down projection.
                    foreach (var k in new[] { 0, 1 })
                    {
                        double sxx = 0, sxy = 0, syy = 0, sx = 0, sy = 0, su = 0, sxu = 0, syu = 0; int m = part.Positions.Length;
                        for (int v = 0; v < m; v++)
                        {
                            double x = part.Positions[v].X, y = part.Positions[v].Y, u = k == 0 ? part.UV0[v].X : part.UV0[v].Y;
                            sxx += x * x; sxy += x * y; syy += y * y; sx += x; sy += y; su += u; sxu += x * u; syu += y * u;
                        }
                        var A = new double[3, 4] { { sxx, sxy, sx, sxu }, { sxy, syy, sy, syu }, { sx, sy, m, su } };
                        for (int c = 0; c < 3; c++) { for (int r = 0; r < 3; r++) if (r != c) { double f = A[r, c] / A[c, c]; for (int q = 0; q < 4; q++) A[r, q] -= f * A[c, q]; } }
                        double fa = A[0, 3] / A[0, 0], fb = A[1, 3] / A[1, 1], c0 = A[2, 3] / A[2, 2], err = 0;
                        for (int v = 0; v < m; v++) { double u = k == 0 ? part.UV0[v].X : part.UV0[v].Y; err = Math.Max(err, Math.Abs(fa * part.Positions[v].X + fb * part.Positions[v].Y + c0 - u)); }
                        Console.WriteLine($"   {(k == 0 ? 'u' : 'v')} = {fa:F4} x + {fb:F4} y + {c0:F3}  max residual {err:F3}");
                    }
                }
                Console.WriteLine($"{zmax - zmin,6:F2} z[{zmin:F2},{zmax:F2}] steep {steep}/{tris} {path} part '{part.Name}'");
            }
        }
        Console.WriteLine($"{n} CragTerrain parts");
        return 0;
    }
}
