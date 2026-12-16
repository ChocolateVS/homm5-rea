using H5.Core.IO;
using System.IO.Compression;

namespace H5.Rmg.Tests;

/// <summary>
/// ZlibDeflate (zlib 1.2.3 level 9, as 0x00aaaba0 calls it) against every entry of every map the exe's RMG screen saved
/// in a known install's Maps folder (entries under Maps/RMG/): the compressed bytes equal.
/// </summary>
public class ZlibDeflateTests
{
    [Fact]
    public void ZlibDeflateMatchesTheExeSavedMaps()
    {
        var files = new[] { GameInstall.Locate().Root }.Concat(GameInstall.DefaultLocations())
            .Select(root => InstallPath.ResolveDirectory(root, "Maps")).Where(d => d != null).Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(d => Directory.GetFiles(d!, "*.h5m").OrderBy(x => x, StringComparer.Ordinal));
        int entries = 0;
        var bad = new List<string>();
        foreach (var file in files)
        {
            var raw = File.ReadAllBytes(file);
            using var zip = new ZipArchive(new MemoryStream(raw));
            if (!zip.Entries.All(e => e.FullName.StartsWith("Maps/RMG/", StringComparison.Ordinal))) continue;
            // Local headers in order (the exe's zip has no data descriptors or extra fields).
            int at = 0;
            foreach (var e in zip.Entries)
            {
                Assert.Equal(0x04034b50, BitConverter.ToInt32(raw, at));
                int csize = BitConverter.ToInt32(raw, at + 18), n = BitConverter.ToUInt16(raw, at + 26), x = BitConverter.ToUInt16(raw, at + 28);
                var packed = raw.AsSpan(at + 30 + n + x, csize);
                at += 30 + n + x + csize;
                using var st = e.Open(); using var ms = new MemoryStream(); st.CopyTo(ms);
                entries++;
                if (!packed.SequenceEqual(ZlibDeflate.Compress(ms.ToArray()))) bad.Add($"{Path.GetFileName(file)}: {e.FullName}");
            }
        }
        Require.That(entries > 0, "no exe-saved RMG map in a known install's Maps folder");
        Assert.True(bad.Count == 0, $"{bad.Count} of {entries} entries differ:\n" + string.Join("\n", bad.Take(20)));
    }

    [Fact]
    public void FileNamesFollowTheScreen()
    {
        Assert.Equal("HARD__", RmgMapSave.FileName("HARD :"));
        Assert.Equal("VERRRRY_HARD__((", RmgMapSave.FileName("VERRRRY HARD :(("));
        Assert.Equal("a_b_c_d_e_f_g_h_i_j_k", RmgMapSave.FileName("a.b<c>d:e\"f/g\\h|i*j?k"));
        Assert.Null(RmgMapSave.FileName(""));
        Assert.Null(RmgMapSave.FileName("CON"));
        Assert.Null(RmgMapSave.FileName("a\tb"));
        Assert.Equal("com10", RmgMapSave.FileName("com10"));
        Assert.Null(RmgMapSave.FileName(new string('x', 251)));
    }
}
