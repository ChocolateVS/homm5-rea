using H5.Adventure.Map;

namespace H5.Adventure.Engine;

public sealed partial class Adventure
{
    /// <summary>
    /// The abandoned mine's resource (flagged part +0x50 = object +0x118, −1 from the constructors 008b5d60 / 008b6530),
    /// set by the visit 008b5a80 when a player who is neither the owner nor his ally (00a85030) comes and it is still −1:
    /// the candidates are the indices i of the instance's &lt;AvailableResources&gt; (the SAdvMapAbanMine at +0x110 through
    /// 008b62f0, list +0x84..+0x88) whose entry is not 0, each once whatever its value, mapped by 009d0960 (0..6 → itself,
    /// anything else → 0); none → gold (6); one is drawn by 008e7840(0, n − 1) on the seed H(world seed, mine +8)
    /// (world vf 0x124 = +0x50 → 008e7860; the mine's world id taken as its map object index), then the capture
    /// 004522a0 follows. A later capture keeps the resource.
    /// </summary>
    int AbandonedMineResource(MapObject o)
    {
        var cand = new List<int>();
        var w = o.AbanMineWeights ?? Array.Empty<int>();
        for (int i = 0; i < w.Length; i++)
            if (w[i] != 0) cand.Add(i is >= 0 and <= 6 ? i : 0);
        if (cand.Count == 0) cand.Add(6);
        return cand[ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, o.Index), 0, cand.Count - 1)];
    }

    /// <summary>008b54a0 (jump table 008b55e4): 2 mercury 1, 3 crystal 1, 4 sulfur 1, 5 gems 1, 6 gold 1000; else none.</summary>
    public static (int Kind, int Amount) AbandonedMineYield(int resource) => resource switch
    {
        2 or 3 or 4 or 5 => (resource, 1),
        6 => (6, 1000),
        _ => (-1, 0),
    };
}
