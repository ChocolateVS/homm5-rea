using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The sight of flagged objects (004fc9d0 at the map start, CAdvMapFlagged::SetOwner 004530e0 → 00451f90 on a capture):
/// a fixed 12 around the object, opened in the owner's fog and in every ally's he doesn't deny (0098f4e0 mode 1,
/// vf 0x22c = 004fbee0), clipped to the floor without its border (004fc170).
/// </summary>
[Collection("adv")]
public class FlaggedSightTests(Fixture f)
{
    static bool Seen(Engine.Adventure g, PlayerState p, Tile t) => p.Explored[t.Floor][t.Y * g.Map.Floor(t.Floor)!.Width + t.X];

    /// <summary>Every tile of the disc dx² + dy² ≤ r² inside the floor's border.</summary>
    static IEnumerable<Tile> Disc(Engine.Adventure g, Tile c, int r)
    {
        var fl = g.Map.Floor(c.Floor)!;
        int b = g.Map.BorderSize;
        for (int y = Math.Max(b, c.Y - r); y <= Math.Min(fl.Height - b - 1, c.Y + r); y++)
            for (int x = Math.Max(b, c.X - r); x <= Math.Min(fl.Width - b - 1, c.X + r); x++)
                if ((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y) <= r * r) yield return new Tile(x, y, c.Floor);
    }

    static void Unexplore(PlayerState p) { foreach (var a in p.Explored) Array.Fill(a, false); }

    MapObject NeutralMine(Engine.Adventure g) =>
        g.Map.Objects.First(o => o.Kind == ObjectKind.Mine && (!g.S.Objects.TryGetValue(o.Index, out var os) || os.Owner < 0));

    [Fact]
    public void A_captured_mine_opens_twelve_tiles_for_its_owner_and_his_allies_but_not_for_a_denying_owners_ally()
    {
        var g = f.NewGame("A2M1");
        Assert.True(g.S.Players.Count >= 3);
        var (p, ally, foe) = (g.S.Players[0], g.S.Players[1], g.S.Players[2]);
        ally.Team = p.Team;
        foe.Team = p.Team + 100;
        foreach (var x in g.S.Players) Unexplore(x);
        var mine = NeutralMine(g);
        g.ScriptCaptureObject(mine, p.Index);
        var disc = Disc(g, mine.Pos, Engine.Adventure.FlaggedSightRadius).ToList();
        Assert.All(disc, t => Assert.True(Seen(g, p, t)));
        Assert.All(disc, t => Assert.True(Seen(g, ally, t)));
        Assert.All(disc, t => Assert.False(Seen(g, foe, t)));
        // Just outside the radius stays closed.
        var outside = mine.Pos with { X = mine.Pos.X + 13 };
        if (outside.X < g.Map.Floor(0)!.Width - g.Map.BorderSize) Assert.False(Seen(g, p, outside));

        // AllowOpenFogOfWarForAlly(p, ally, 0): p's shared reveals skip the ally; the ally's own reveals still open p's.
        var mine2 = NeutralMine(g);
        foreach (var x in g.S.Players) Unexplore(x);
        g.ScriptAllowFogForAlly(p.Index, ally.Index, allow: false);
        Assert.Equal(new[] { ally.Index }, p.FogDeniedAllies);
        g.ScriptCaptureObject(mine2, p.Index);
        Assert.True(Seen(g, p, mine2.Pos));
        Assert.False(Seen(g, ally, mine2.Pos));
        g.ScriptAllowFogForAlly(p.Index, ally.Index, allow: true);
        Assert.Null(p.FogDeniedAllies);
    }

    [Fact]
    public void Losing_a_flagged_object_closes_nothing_and_a_capture_reveals_only_inside_the_border()
    {
        var g = f.NewGame("A2M1");
        var (p, q) = (g.S.Players[0], g.S.Players[1]);
        q.Team = p.Team + 100;
        var mine = NeutralMine(g);
        g.ScriptCaptureObject(mine, p.Index);
        var before = p.Explored.Select(a => (bool[])a.Clone()).ToList();
        g.ScriptCaptureObject(mine, q.Index);
        for (int i = 0; i < before.Count; i++) Assert.Equal(before[i], p.Explored[i]);
        // A town captured by script at the map corner: the frame (BorderSize) stays closed.
        var t = g.S.Towns.First(x => x.Owner != p.Index);
        var at = t.Pos;
        t.Pos = new Tile(g.Map.BorderSize, g.Map.BorderSize, at.Floor);
        Unexplore(p);
        g.ScriptCaptureTown(null, t, p.Index);
        Assert.True(Seen(g, p, t.Pos));
        Assert.False(Seen(g, p, new Tile(0, 0, at.Floor)));
        Assert.False(Seen(g, p, new Tile(g.Map.BorderSize - 1, g.Map.BorderSize, at.Floor)));
    }

    [Fact]
    public void Owned_flagged_objects_are_revealed_at_the_map_start()
    {
        // Every map object a player owns at the start that is flagged (towns too) has its 12 open.
        int checkedObjects = 0;
        foreach (var id in new[] { "A2M1", "A2C1M1", "A2C2M1", "A2C3M1", "A2S1", "A2S2" })
        {
            if (!f.HasMap(id)) continue;
            var g = f.NewGame(id);
            foreach (var o in g.Map.Objects.Where(Engine.Adventure.IsFlagged))
            {
                int owner = o.Kind == ObjectKind.Town ? g.S.Town(o.Index)?.Owner ?? -1
                    : g.S.Objects.TryGetValue(o.Index, out var os) ? os.Owner : -1;
                if (g.S.Players.FirstOrDefault(x => x.Index == owner) is not { } p) continue;
                if (g.Map.Floor(o.Pos.Floor) == null) continue;
                Assert.All(Disc(g, o.Pos, Engine.Adventure.FlaggedSightRadius), t => Assert.True(Seen(g, p, t), $"{id} {o.Kind} {o.Pos} {t}"));
                if (o.Kind != ObjectKind.Town) checkedObjects++;
            }
        }
        Assert.True(checkedObjects > 0);
    }

    [Fact]
    public void A_heros_reveals_open_his_allies_fog_too_and_a_scouting_learn_reveals_at_once()
    {
        var g = f.NewGame("A2M1");
        Assert.True(g.S.Players.Count >= 3);
        var (p, ally, foe) = (g.S.Players[0], g.S.Players[1], g.S.Players[2]);
        ally.Team = p.Team;
        foe.Team = p.Team + 100;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index && !x.Garrisoned);
        // Teleport (CAdvMapHero vf 0x10 = 008e2e80 → 0098f4e0 mode 1, r = hero vf 0x230).
        foreach (var x in g.S.Players) Unexplore(x);
        g.ScriptTeleportHero(h, h.Pos);
        var disc = Disc(g, h.Pos, g.LookRange(h)).ToList();
        Assert.All(disc, t => Assert.True(Seen(g, p, t)));
        Assert.All(disc, t => Assert.True(Seen(g, ally, t)));
        Assert.All(disc, t => Assert.False(Seen(g, foe, t)));
        // A denied ally is skipped.
        foreach (var x in g.S.Players) Unexplore(x);
        g.ScriptAllowFogForAlly(p.Index, ally.Index, allow: false);
        g.ScriptTeleportHero(h, h.Pos);
        Assert.True(Seen(g, p, h.Pos));
        Assert.False(Seen(g, ally, h.Pos));
        g.ScriptAllowFogForAlly(p.Index, ally.Index, allow: true);
        // Learning Scouting (00b54770 case 0x14) opens the wider circle at once, for the allies too.
        h.Perks.Remove("HERO_SKILL_SCOUTING");
        int before = g.LookRange(h);
        foreach (var x in g.S.Players) Unexplore(x);
        g.ScriptLearnPerk(h, "HERO_SKILL_SCOUTING");
        int after = g.LookRange(h);
        Assert.True(after > before);
        Assert.All(Disc(g, h.Pos, after), t => Assert.True(Seen(g, ally, t)));
    }

    [Fact]
    public void The_heros_sight_is_vf_0x230_twelve_plus_scouting_reckon_and_one_crown()
    {
        var g = f.NewGame("A2M1");
        var h = g.S.Heroes.First(x => x.Alive);
        h.Perks.Clear();
        h.Artifacts.Clear();
        Assert.Equal(12, g.LookRange(h));
        var skills = g.Db.Stats.Root.Element("adventure")?.Element("HeroSkills");
        int sc = H5.Core.Data.XmlHelpers.Int(skills, "Scouting_VisibilityIncrease", 0);
        int dr = H5.Core.Data.XmlHelpers.Int(skills, "DisguiseAndReckon_VisibilityIncrease", 0);
        h.Perks.Add("HERO_SKILL_DISGUISE_AND_RECKON");
        Assert.Equal(12 + dr, g.LookRange(h));
        h.Perks.Add("HERO_SKILL_SCOUTING");
        Assert.Equal(12 + sc + dr, g.LookRange(h));
        h.Artifacts.Add("CROWN_OF_MANY_EYES");
        h.Artifacts.Add("CROWN_OF_MANY_EYES");
        Assert.Equal(12 + sc + dr + 4, g.LookRange(h));
    }
}
