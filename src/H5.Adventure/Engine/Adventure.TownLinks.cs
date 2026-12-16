using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

// The flagged objects' nearest town (the AI's capture bonus, 00a79700 0x00a79965..0x00a79a03).
public sealed partial class Adventure
{
    /// <summary>The path limit of the map-start town flood (0041e600: settings +0x20 = 0x7d00).</summary>
    public const int TownLinkLimit = 32000;

    /// <summary>
    /// 0041e600 at a new game (not on a load): for every town on every floor (floor order, then the floor's flagged
    /// registry = map object order; object vf 0x3c ≠ null) a flood from the town's entrance (vf 0xc4) with path mode 7
    /// (00c076d0(7, race 0) → 00ca9c50: no hero, no Pathfinding / boots / Rash, native ground TT_NONE; settings +0x18
    /// owner 0, +0x28 / +0x30 = 0, limit +0x20 = 32000); every flagged object whose cell (+0x10 = 2 / 3) is a node
    /// takes that town and the node's +0xc when unset (n &lt; 0) or the cost ≤ n (vf 0x38 / vf 0x34 = 00451dc0 /
    /// 00451da0, +0x28 / +0x2c): the nearest town, a later town winning a tie.
    /// Mode 7's flood (00c07f80 under the mode's flags): +0x54 set → 009d19a0 notes a guard zone (node +0x18) and walks
    /// on; no boat provider and +0x56 / +0x57 clear → land only; a "left" of 0 − cost → every diagonal step costs the
    /// full chop(cost · 1.4142135f) (00ca9a70); node +0xc = Σ step costs (00c09d90, the +100 / +250 / +500 additions are
    /// on branches mode 7 refuses). Ours: <see cref="ReachableCosts"/> of a skill-less proxy hero of no player with no
    /// movement points, guard zones passed (its mode-6 form). GAP-details: an army cell (neutral stack, hero) is refused
    /// as in mode 6 (mode 7 clears +0x78, so 009d1700 goes on to 009d15e0 / vf 0x58, not traced); whether the town's own
    /// start node is in the node list (then a town links itself at cost 0) is taken as yes.
    /// </summary>
    void ComputeTownLinks()
    {
        var links = new Dictionary<int, int[]>();
        foreach (var fl in Map.Objects.Select(o => o.Pos.Floor).Distinct().OrderBy(f => f).ToList())
        {
            foreach (var to in Map.Objects)
            {
                if (to.Pos.Floor != fl || to.Kind != ObjectKind.Town) continue;
                var town = S.Towns.Find(t => t.Object == to.Index);
                if (town == null || town.Unplaced) continue;
                var probe = new HeroState { Id = -1, Owner = -1, Pos = EntranceOf(town), Alive = true, MovePoints = 0 };
                var costs = ReachableCosts(probe, TownLinkLimit, passGuards: true);
                foreach (var o in Map.Objects)
                {
                    if (o.Pos.Floor != fl || !IsFlagged(o)) continue;
                    int best = -1;
                    foreach (var t in o.ActiveTiles.DefaultIfEmpty(o.Pos))
                        if (costs.TryGetValue(t, out int c) && (best < 0 || c < best)) best = c;
                    if (best < 0) continue;
                    if (!links.TryGetValue(o.Index, out var l)) links[o.Index] = new[] { to.Index, best };
                    else if (best <= l[1]) { l[0] = to.Index; l[1] = best; }
                }
            }
        }
        S.TownLinks = links.Count > 0 ? links : null;
        // The floods built the tile lookups early; later set-up steps (and tests) may still move objects.
        MapObjectsChanged();
    }

    /// <summary>A flagged object's linked town (map object index) and its cost (n), or null when unset.</summary>
    public (int Town, int Cost)? TownLink(int objectIndex) =>
        S.TownLinks != null && S.TownLinks.TryGetValue(objectIndex, out var l) ? (l[0], l[1]) : null;
}
