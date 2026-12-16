using System.Text;
using H5.Assets.Audio;

namespace H5.Audio.Tests;

public class OggCommentsTests
{
    static byte[] Page(byte flags, uint seq, params byte[][] packets)
    {
        var lacing = new List<byte>(); var body = new List<byte>();
        foreach (var p in packets)
        {
            for (int n = p.Length; ; n -= 255) { if (n >= 255) lacing.Add(255); else { lacing.Add((byte)n); break; } }
            body.AddRange(p);
        }
        var h = new List<byte>(Encoding.ASCII.GetBytes("OggS")) { 0, flags };
        h.AddRange(new byte[8]); h.AddRange(BitConverter.GetBytes(7)); h.AddRange(BitConverter.GetBytes(seq)); h.AddRange(new byte[4]);
        h.Add((byte)lacing.Count); h.AddRange(lacing); h.AddRange(body);
        var page = h.ToArray();
        BitConverter.TryWriteBytes(page.AsSpan(22, 4), OggComments.PageCrc(page));
        return page;
    }

    static byte[] Comment(params string[] comments)
    {
        var b = new List<byte> { 3 }; b.AddRange(Encoding.ASCII.GetBytes("vorbis"));
        var vendor = Encoding.ASCII.GetBytes("Xiph.Org libVorbis I 20020717");
        b.AddRange(BitConverter.GetBytes(vendor.Length)); b.AddRange(vendor);
        b.AddRange(BitConverter.GetBytes(comments.Length));
        foreach (var c in comments) { var s = Encoding.UTF8.GetBytes(c); b.AddRange(BitConverter.GetBytes(s.Length)); b.AddRange(s); }
        b.Add(1);
        return b.ToArray();
    }

    static byte[] Bytes(int n, byte v) => Enumerable.Repeat(v, n).ToArray();

    static byte[] File(params string[] comments)
    {
        var setup = new byte[] { 5, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s' }.Concat(Bytes(600, 0x55)).ToArray();
        return Page(2, 0, new byte[] { 1, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s', 9, 9 })
            .Concat(Page(0, 1, Comment(comments), setup))
            .Concat(Page(0, 2, Bytes(300, 0x77), Bytes(20, 0x66))).ToArray();
    }

    [Fact]
    public void BareEncoderStringIsDroppedAndPagesStayValid()
    {
        var src = File("Sonic Foundry OggVorbis Beta 3", "TITLE=Theme");
        var dst = OggComments.DropInvalid(src);
        Assert.Equal(File("TITLE=Theme"), dst);
    }

    [Fact]
    public void ValidCommentsLeaveTheFileAlone()
    {
        var src = File("TITLE=Theme", "ARTIST=Paul Romero");
        Assert.Same(src, OggComments.DropInvalid(src));
    }

    [Fact]
    public void AllCommentsInvalid()
    {
        Assert.Equal(File(), OggComments.DropInvalid(File("Sony Ogg Vorbis 1.0 Final")));
    }

    [Fact]
    public void NotOggIsReturnedAsIs()
    {
        var b = Encoding.ASCII.GetBytes("RIFF....WAVEfmt ");
        Assert.Same(b, OggComments.DropInvalid(b));
    }
}
