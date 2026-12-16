namespace H5.Assets.Audio;

/// <summary>
/// Removes the Vorbis comments that are not "KEY=value" from an Ogg Vorbis file in memory. The original music files
/// carry a bare encoder string as a user comment ("Sonic Foundry OggVorbis Beta 3", "Sony Ogg Vorbis 1.0 Final"),
/// which Godot's loader reports as "Invalid comment in Ogg Vorbis file" on every load. Only the comment header packet
/// and its page (segment table, CRC) change; the audio packets are copied byte for byte.
/// </summary>
public static class OggComments
{
    static readonly uint[] Crc = BuildCrc();

    static uint[] BuildCrc()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            t[i] = r;
        }
        return t;
    }

    /// <summary>The Ogg page checksum (polynomial 0x04C11DB7, not reflected, seed 0) over the page with its CRC field zeroed.</summary>
    public static uint PageCrc(ReadOnlySpan<byte> page)
    {
        uint c = 0;
        foreach (var b in page) c = (c << 8) ^ Crc[((c >> 24) ^ b) & 0xff];
        return c;
    }

    /// <summary>The file with its comments lacking '=' removed, or <paramref name="ogg"/> itself when there is nothing to
    /// remove or the layout is not the plain one (comment packet starting and ending on one page within the first pages).</summary>
    public static byte[] DropInvalid(byte[] ogg)
    {
        int pos = 0;
        for (int pageNo = 0; pageNo < 4 && pos + 27 <= ogg.Length; pageNo++)
        {
            if (ogg[pos] != 'O' || ogg[pos + 1] != 'g' || ogg[pos + 2] != 'g' || ogg[pos + 3] != 'S') return ogg;
            int nseg = ogg[pos + 26], segTab = pos + 27, body = segTab + nseg;
            if (body > ogg.Length) return ogg;
            int bodyLen = 0;
            for (int i = 0; i < nseg; i++) bodyLen += ogg[segTab + i];
            int pageEnd = body + bodyLen;
            if (pageEnd > ogg.Length) return ogg;
            bool continued = (ogg[pos + 5] & 1) != 0;
            // Walk the packets on this page: [firstSeg, lastSeg], byte offset.
            int seg = 0, off = body;
            while (seg < nseg)
            {
                int first = seg, start = off, len = 0;
                while (seg < nseg) { int l = ogg[segTab + seg++]; len += l; if (l < 255) break; }
                bool ends = ogg[segTab + seg - 1] < 255;
                bool isStart = !(continued && first == 0);
                if (isStart && len >= 7 && ogg[start] == 3 && ogg.AsSpan(start + 1, 6).SequenceEqual("vorbis"u8))
                    return ends ? Rebuild(ogg, pos, nseg, first, seg - 1, start, len, pageEnd) : ogg;
                off += len;
            }
            pos = pageEnd;
        }
        return ogg;
    }

    static byte[] Rebuild(byte[] ogg, int page, int nseg, int firstSeg, int lastSeg, int start, int len, int pageEnd)
    {
        var p = ogg.AsSpan(start, len);
        int q = 7;
        if (q + 4 > len) return ogg;
        int vendor = BitConverter.ToInt32(ogg, start + q); q += 4;
        if (vendor < 0 || q + vendor + 4 > len) return ogg;
        q += vendor;
        int countAt = q;
        int count = BitConverter.ToInt32(ogg, start + q); q += 4;
        if (count < 0) return ogg;
        var keep = new List<(int at, int size)>();
        for (int i = 0; i < count; i++)
        {
            if (q + 4 > len) return ogg;
            int l = BitConverter.ToInt32(ogg, start + q);
            if (l < 0 || q + 4 + l > len) return ogg;
            if (p.Slice(q + 4, l).IndexOf((byte)'=') >= 0) keep.Add((q, 4 + l));
            q += 4 + l;
        }
        if (keep.Count == count) return ogg;
        // The packet: header + vendor, the new count, the kept comments, then the rest (framing bit) as it was.
        var pk = new List<byte>(len);
        pk.AddRange(p[..countAt].ToArray());
        pk.AddRange(BitConverter.GetBytes(keep.Count));
        foreach (var (at, size) in keep) pk.AddRange(p.Slice(at, size).ToArray());
        pk.AddRange(p[q..].ToArray());
        var lacing = new List<byte>();
        for (int n = pk.Count; ; n -= 255) { if (n >= 255) lacing.Add(255); else { lacing.Add((byte)n); break; } }
        int segTab = page + 27;
        var table = new List<byte>();
        table.AddRange(ogg.AsSpan(segTab, firstSeg).ToArray());
        table.AddRange(lacing);
        table.AddRange(ogg.AsSpan(segTab + lastSeg + 1, nseg - lastSeg - 1).ToArray());
        if (table.Count > 255) return ogg;
        int body = segTab + nseg;
        var pageBytes = new List<byte>();
        pageBytes.AddRange(ogg.AsSpan(page, 26).ToArray());
        pageBytes.Add((byte)table.Count);
        pageBytes.AddRange(table);
        pageBytes.AddRange(ogg.AsSpan(body, start - body).ToArray());
        pageBytes.AddRange(pk);
        pageBytes.AddRange(ogg.AsSpan(start + len, pageEnd - start - len).ToArray());
        var np = pageBytes.ToArray();
        np[22] = np[23] = np[24] = np[25] = 0;
        BitConverter.TryWriteBytes(np.AsSpan(22, 4), PageCrc(np));
        var result = new byte[page + np.Length + ogg.Length - pageEnd];
        ogg.AsSpan(0, page).CopyTo(result);
        np.CopyTo(result, page);
        ogg.AsSpan(pageEnd).CopyTo(result.AsSpan(page + np.Length));
        return result;
    }
}
