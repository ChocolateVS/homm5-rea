using H5.Adventure.Map;

namespace H5.Adventure.Engine;

public sealed partial class Adventure
{
    /// <summary>
    /// A ghost's route (Ghost Mode). The click handler 006007f0 runs the same route evaluator as for a hero (00ceb710 to a
    /// tile, 00cebd50 to an object) with path mode 0 (00c076d0 case 0: settings +0x48 = 1, the fog query on); the movable's
    /// hero is null, so its ghost (vf 0x30) fills the settings with 00ceb540 instead of 00ceb190: movement kind +0x24 = 3,
    /// movement points +0x28 / +0x2c / +0x30 = 1000, no spells (+0x34..+0x36 = 0), the step base +4 = IGhost vf 0x10
    /// (<paramref name="stepBase"/>), +0x41 = the player's vf 0x18c clear. In the flood (00c08890 → 00c07f80) kind 3 prices
    /// every step with 00ca9a20(base, diagonal, left) and skips the whole water / ship block (a ghost crosses water like
    /// land); the rest is the hero's: refused cells (009d1410), objects and heroes only as the last node, a guarded cell
    /// (009d19a0) ends the way. The fog context 009d25b0(player, state 2) is the player's ghost layer: a popped node it has
    /// not explored (<paramref name="explored"/> false) is not expanded (009d1350 at 00c08a43, gated by pathfinder +0x68 =
    /// settings +0x48). Ties as in <see cref="FindPath"/>. Not traced (GAP): an enemy hero's or garrison's guard zone for a
    /// ghost (the guard map's player is the ghost's owner; ours: neutral stacks only), a garrison crossing (ours: blocks).
    /// </summary>
    public List<Tile>? FindGhostPath(int owner, Tile from, Tile target, int stepBase, Func<Tile, bool> explored)
    {
        if (target.Floor != from.Floor || target == from) return null;
        var f = Map.Floor(target.Floor);
        if (f == null || !f.InBounds(target.X, target.Y) || !f.InBounds(from.X, from.Y)) return null;
        int w = f.Width, fl = target.Floor, n = f.Width * f.Height;
        int start = from.Y * w + from.X, goal = target.Y * w + target.X;
        var dist = new int[n];
        var prev = new int[n];
        var seen = new bool[n];
        var enter = new sbyte[n];
        bool Enter(int i, Tile t)
        {
            if (enter[i] != 0) return enter[i] > 0;
            bool r = GhostPassable(owner, f, t, target);
            enter[i] = (sbyte)(r ? 1 : -1);
            return r;
        }
        seen[start] = true;
        var pq = new PriorityQueue<int, (int, int)>();
        int seq = 0;
        pq.Enqueue(start, (0, seq++));
        while (pq.TryDequeue(out int ci, out var pri))
        {
            if (ci == goal) break;
            if (pri.Item1 > dist[ci]) continue;
            var cur = new Tile(ci % w, ci / w, fl);
            if (!explored(cur)) continue;
            if (ci != start && GuardingMonster(cur) != null) continue;
            foreach (var (dx, dy) in Dirs)
            {
                var nx = cur.Offset(dx, dy);
                if (!f.InBounds(nx.X, nx.Y)) continue;
                int ni = nx.Y * w + nx.X;
                if (!Enter(ni, nx)) continue;
                int nd = pri.Item1 + GhostStep(stepBase, dx != 0 && dy != 0, GhostDayPoints - pri.Item1);
                if (seen[ni] && dist[ni] <= nd) continue;
                seen[ni] = true;
                dist[ni] = nd;
                prev[ni] = ci;
                pq.Enqueue(ni, (nd, seq++));
            }
        }
        if (!seen[goal]) return null;
        var path = new List<Tile> { target };
        for (int k = goal; k != start;) { k = prev[k]; path.Add(new Tile(k % w, k / w, fl)); }
        path.Reverse();
        return path;
    }

    /// <summary>00ceb540: the ghost's movement points for every day (settings +0x28 / +0x2c / +0x30).</summary>
    public const int GhostDayPoints = 1000;

    /// <summary>
    /// 00ca9a20(base, diagonal, left): a straight step costs the base; a diagonal one round(base · √2) (DAT_00e557b8) unless
    /// the movement left lies in [base, round(base · √2)), where it costs the base. The flood (00ca9a70 kind 3) and the
    /// ghost's walk (00bc7e00, left = its energy) both price with it.
    /// </summary>
    public static int GhostStep(int stepBase, bool diagonal, int left)
    {
        if (!diagonal) return stepBase;
        int d = (int)Math.Round(stepBase * 1.41421354f, MidpointRounding.ToEven);
        return left < stepBase || d <= left ? d : stepBase;
    }

    bool GhostPassable(int owner, MapFloor f, Tile t, Tile target)
    {
        if (!StaticallyEnterable(f, t)) return false;
        if (ScriptHooks != null && ScriptHooks.IsTileBlocked(owner, t)) return false;
        if (t == target) return true;
        if (BoatAt(t) != null || CaravanAt(t) != null || HeroAt(t) != null) return false;
        return !AnyObjectAt(t);
    }
}
