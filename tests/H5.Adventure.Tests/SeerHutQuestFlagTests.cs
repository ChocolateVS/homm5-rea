using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// Seer Hut AllowMultipleActivations / AllowMultipleCompletions (common objective 00afbc20 +0x3c / +0x3d, state listener
/// 00afb410, bannable condition 00afb060 / 00afb170) and the OBTAIN_ARTIFACT location (00b45210 / 00b422c0).
/// </summary>
[Collection("adv")]
public class SeerHutQuestFlagTests(Fixture f)
{
    sealed record Setup(Engine.Adventure G, Map.MapObject Hut, HeroState A, HeroState B, string Artifact);

    Setup Make()
    {
        var g = f.NewGame("A2S4");
        var hut = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.SeerHut && o.Quest?.Objective.Kind == "OBJECTIVE_KIND_OBTAIN_ARTIFACT");
        var art = g.QuestRequirement(hut.Quest!).Id!;
        var at = hut.ActiveTiles.FirstOrDefault(hut.Pos);
        var a = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var other = g.S.Players.First(x => x.Index != a.Owner);
        var def = f.Db.Core.Heroes.Values.First(d => d.Id != a.DefId && g.S.Heroes.All(x => x.DefId != d.Id));
        var b = g.ScriptDeployHero(def, other.Index, at);
        a.Pos = b.Pos = at;
        a.InTown = b.InTown = -1;
        a.Artifacts.Add(art);
        b.Artifacts.Add(art);
        return new Setup(g, hut, a, b, art);
    }

    static bool As(Engine.Adventure g, HeroState h, AdvCommand c)
    {
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == h.Owner);
        return g.Apply(c with { Player = h.Owner }).Ok;
    }

    [Fact]
    public void EveryPlayerCompletesOnceWhenMultipleCompletionsAreAllowed()
    {
        var (g, hut, a, b, _) = Make();
        var q = hut.Quest!;
        bool ama = q.AllowMultipleActivations, amc = q.AllowMultipleCompletions;
        try
        {
            q.AllowMultipleActivations = q.AllowMultipleCompletions = true;   // as every shipped Seer Hut
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            Assert.True(As(g, b, new AcceptSeerQuestCmd(b.Id, hut.Index)));
            long expA = a.Experience;
            Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            Assert.False(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            Assert.False(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            // The second player still completes his own (was: one completion per hut).
            Assert.True(g.SeerQuestMet(b, hut.Index));
            Assert.False(g.SeerQuestFailed(b.Owner, hut.Index));
            Assert.True(As(g, b, new CompleteSeerQuestCmd(b.Id, hut.Index)));
            Assert.Equal(-1, g.S.Obj(hut.Index).QuestBanPlayer);
        }
        finally { q.AllowMultipleActivations = ama; q.AllowMultipleCompletions = amc; }
    }

    [Fact]
    public void ACompletionBansTheOthersWithoutMultipleCompletions()
    {
        var (g, hut, a, b, art) = Make();
        var q = hut.Quest!;
        bool ama = q.AllowMultipleActivations, amc = q.AllowMultipleCompletions;
        try
        {
            q.AllowMultipleActivations = true;
            q.AllowMultipleCompletions = false;
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            Assert.True(As(g, b, new AcceptSeerQuestCmd(b.Id, hut.Index)));
            Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            Assert.Equal(a.Owner, g.S.Obj(hut.Index).QuestBanPlayer);
            // B's active quest is failed (state 4): the box counts it as fulfilled (004f25f0), Complete gives nothing.
            Assert.True(g.SeerQuestFailed(b.Owner, hut.Index));
            // A failed quest opens the alternate window (hut vf 0x1c = 4 → 006f0d20), a's completed one does not.
            Assert.True(g.SeerHutAlternateBox(b.Owner, hut.Index));
            Assert.False(g.SeerHutAlternateBox(a.Owner, hut.Index));
            b.Artifacts.Remove(art);
            Assert.True(g.SeerQuestMet(b, hut.Index));
            var before = (b.Experience, b.Artifacts.Count, g.S.Players.First(p => p.Index == b.Owner).Purse[Purse.Gold]);
            Assert.True(As(g, b, new CompleteSeerQuestCmd(b.Id, hut.Index)));
            Assert.Equal(before, (b.Experience, b.Artifacts.Count, g.S.Players.First(p => p.Index == b.Owner).Purse[Purse.Gold]));
            Assert.Contains(b.Owner, g.S.Obj(hut.Index).QuestDoneBy);
            Assert.False(g.SeerHutAlternateBox(b.Owner, hut.Index));   // handed in: no box at all
        }
        finally { q.AllowMultipleActivations = ama; q.AllowMultipleCompletions = amc; }
    }

    [Fact]
    public void TheLastTakerWinsWithoutMultipleActivations()
    {
        var (g, hut, a, b, art) = Make();
        var q = hut.Quest!;
        bool ama = q.AllowMultipleActivations, amc = q.AllowMultipleCompletions;
        try
        {
            q.AllowMultipleActivations = false;
            q.AllowMultipleCompletions = true;
            a.Artifacts.Remove(art);   // A's objective stays active (state 2): a met one (state 3) would be spared
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            Assert.Equal(a.Owner, g.S.Obj(hut.Index).QuestBanPlayer);
            // B's take records B (00afb410 overwrites +0x16c) and fails A's active quest.
            Assert.True(As(g, b, new AcceptSeerQuestCmd(b.Id, hut.Index)));
            Assert.Equal(b.Owner, g.S.Obj(hut.Index).QuestBanPlayer);
            Assert.True(g.SeerQuestFailed(a.Owner, hut.Index));
            Assert.False(g.SeerQuestFailed(b.Owner, hut.Index));
        }
        finally { q.AllowMultipleActivations = ama; q.AllowMultipleCompletions = amc; }
    }

    [Fact]
    public void AMetQuestIsSparedByALaterTake()
    {
        // 00afb410 re-checks only the other players still active (state 2): A, met at his take (state 3), is not failed.
        var (g, hut, a, b, _) = Make();
        var q = hut.Quest!;
        bool ama = q.AllowMultipleActivations;
        try
        {
            q.AllowMultipleActivations = false;
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            Assert.True(As(g, b, new AcceptSeerQuestCmd(b.Id, hut.Index)));
            Assert.False(g.SeerQuestFailed(a.Owner, hut.Index));
            Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
        }
        finally { q.AllowMultipleActivations = ama; }
    }

    [Fact]
    public void ArtifactLocationNamesARegion()
    {
        var (g, hut, a, _, art) = Make();
        var q = hut.Quest!;
        var saved = q.Objective.Parameters.ToList();
        try
        {
            q.Objective.Parameters = new List<string> { saved[0], "test_region" };
            var t = a.Pos;
            // A location naming no region is ignored (00b422c0: no region object → met).
            Assert.True(g.SeerQuestMet(a, hut.Index));
            g.Map.Regions["test_region"] = new Map.MapRect(t.Floor, t.X + 5, t.Y + 5, t.X + 6, t.Y + 6);
            Assert.False(g.SeerQuestMet(a, hut.Index));
            g.Map.Regions["test_region"] = new Map.MapRect(t.Floor, t.X, t.Y, t.X, t.Y);
            Assert.True(g.SeerQuestMet(a, hut.Index));
            a.Artifacts.Remove(art);
            Assert.False(g.SeerQuestMet(a, hut.Index));
        }
        finally { q.Objective.Parameters = saved; g.Map.Regions.Remove("test_region"); }
    }

    [Fact]
    public void TheHutAlwaysTakesTheContribution()
    {
        // 004f2b50 / 004f2d90: the hut's objectives are built with TakeContribution forced on, whatever the map says;
        // OBTAIN_ARTIFACT's effect 00b424b0 takes the artifact worn first (00ca6710), else from the backpack (00ca6c40).
        var (g, hut, a, _, art) = Make();
        var q = hut.Quest!;
        bool tc = q.TakeContribution;
        try
        {
            q.TakeContribution = false;
            global::H5.Adventure.Engine.Adventure.BagAdd(a, art);
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            Assert.DoesNotContain(art, a.Artifacts);
            Assert.Contains(art, a.Backpack);
        }
        finally { q.TakeContribution = tc; }
    }

    [Fact]
    public void TheAwardIsPaidOnceAtTheHandIn()
    {
        // 004f22e0 (the hut's Initialize) moves the hidden quest objective's award + contribution onto the offer objective
        // and nulls the quest's, so meeting the condition at the take (004f2560 → 00c60520 → 00c603f0 → 00c5fc90) pays
        // nothing; the hand-in (004f26b0 → 00c60350) pays it once. The hero already holds the artifact when he accepts.
        var (g, hut, a, _, art) = Make();
        var q = hut.Quest!;
        var (type, exp) = (q.AwardType, q.Experience);
        try
        {
            q.AwardType = "AWARD_EXPERIENCE";
            q.Experience = 1000;
            long e0 = a.Experience;
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            Assert.True(g.SeerQuestMet(a, hut.Index));
            Assert.Equal(e0, a.Experience);
            Assert.Contains(art, a.Artifacts);
            Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            long e1 = a.Experience;
            Assert.Equal(e1 - e0, g.ExperienceModifiers(a, 1000));
            Assert.DoesNotContain(art, a.Artifacts);
            Assert.False(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            Assert.Equal(e1, a.Experience);
        }
        finally { (q.AwardType, q.Experience) = (type, exp); }
    }

    [Fact]
    public void AQuestOnceMetStaysMetUntilTheHandIn()
    {
        // 00c60520: a completed (state 3) quest objective is re-checked only when it can uncomplete (+0x78); the box
        // (004f25f0) and the hand-in (004f26b0) read the state. Met at the take (004f2560), then the artifact is lost:
        // Complete still pays, and the contribution (00b424b0) takes nothing.
        var (g, hut, a, _, art) = Make();
        var q = hut.Quest!;
        var (type, exp, cu) = (q.AwardType, q.Experience, q.CanUncomplete);
        try
        {
            q.AwardType = "AWARD_EXPERIENCE";
            q.Experience = 1000;
            q.CanUncomplete = false;
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            Assert.Contains(a.Owner, g.S.Obj(hut.Index).QuestMetBy);
            a.Artifacts.Remove(art);
            global::H5.Adventure.Engine.Adventure.BagRemove(a, art);
            Assert.True(g.SeerQuestMet(a, hut.Index));
            long e0 = a.Experience;
            Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            Assert.Equal(e0 + g.ExperienceModifiers(a, 1000), a.Experience);
        }
        finally { (q.AwardType, q.Experience, q.CanUncomplete) = (type, exp, cu); }
    }

    [Fact]
    public void HeroEventsCompleteTheQuestBetweenVisits()
    {
        // The hero's own artifact events (00b52790 → 00b4d940 → checker slot 7, kind 14 flags 1) check the player's quest
        // with that hero; the hut's box and the hand-in read the state without a check.
        var (g, hut, a, _, art) = Make();
        a.Artifacts.Remove(art);
        Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
        Assert.DoesNotContain(a.Owner, g.S.Obj(hut.Index).QuestMetBy);
        Assert.False(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));   // not met: nothing changed
        a.Artifacts.Add(art);                                                  // e.g. a script's GiveArtifact
        Assert.DoesNotContain(a.Owner, g.S.Obj(hut.Index).QuestMetBy);
        // The next command sees the hero's change (the event) and checks with that hero; the hand-in then pays.
        Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
        Assert.Contains(a.Owner, g.S.Obj(hut.Index).QuestDoneBy);
    }

    [Fact]
    public void CanUncompleteReturnsTheQuestToActive()
    {
        // 00c60480: with +0x78 a check finding the condition no longer met returns the objective to state 2.
        var (g, hut, a, _, art) = Make();
        var q = hut.Quest!;
        bool cu = q.CanUncomplete;
        try
        {
            q.CanUncomplete = true;
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            a.Artifacts.Remove(art);
            global::H5.Adventure.Engine.Adventure.BagRemove(a, art);
            Assert.False(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            Assert.DoesNotContain(a.Owner, g.S.Obj(hut.Index).QuestMetBy);
            global::H5.Adventure.Engine.Adventure.BagAdd(a, art);
            Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
        }
        finally { q.CanUncomplete = cu; }
    }

    [Fact]
    public void RegionsAreReadFromTheMap()
    {
        var g = f.NewGame("A2M4");
        Assert.True(g.Map.Regions.ContainsKey("haven"));
        Assert.True(g.Map.Regions.ContainsKey("necro"));
    }

    [Fact]
    public void AResourceQuestIsCheckedWheneverThePurseChanges()
    {
        // Player vf 0xdc / 0xe0 / 0xe4 (004fc3e0 / 004fc530 / 004fc490) end with the IObjectivesChecker at player +0x144,
        // vf 4 = 00afdaf0 → kind 7 (COLLECT_RESOURCES), flags 3, no hero: the quest completes as soon as the purse holds the
        // amount — away from the hut — and, with CanUncomplete, returns to active when it no longer does.
        var (g, hut, a, _, _) = Make();
        var q = hut.Quest!;
        var (kind, prm, cu) = (q.Objective.Kind, q.Objective.Parameters, q.CanUncomplete);
        try
        {
            q.Objective.Kind = "OBJECTIVE_KIND_COLLECT_RESOURCES";
            q.Objective.Parameters = new List<string> { "6", "50000" };
            q.CanUncomplete = false;
            var p = g.S.Players.First(x => x.Index == a.Owner);
            g.ScriptGive(a.Owner, 6, -p.Purse[6]);
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            var os = g.S.Obj(hut.Index);
            Assert.DoesNotContain(a.Owner, os.QuestMetBy);
            g.ScriptGive(a.Owner, 6, 50000);
            Assert.Contains(a.Owner, os.QuestMetBy);
            g.ScriptGive(a.Owner, 6, -50000);
            Assert.Contains(a.Owner, os.QuestMetBy);   // state 3 is final without +0x78
            q.CanUncomplete = true;
            g.ScriptGive(a.Owner, 6, 1);
            Assert.DoesNotContain(a.Owner, os.QuestMetBy);   // 00c60480: back to active
        }
        finally { (q.Objective.Kind, q.Objective.Parameters, q.CanUncomplete) = (kind, prm, cu); }
    }

    [Fact]
    public void TheArmyContributionIsTakenFromTheLastSlotFirst()
    {
        // 00b42e40 → 0045a440(army, creature, count, −1): slots from the last to the first, a larger stack is cut down, a
        // whole stack goes only when the army allows it (vf 0x18), else it keeps one creature.
        var (g, hut, a, _, _) = Make();
        var q = hut.Quest!;
        var (kind, prm) = (q.Objective.Kind, q.Objective.Parameters);
        try
        {
            int idx = Enumerable.Range(1, 178).First(i => f.Db.EnumName("CreatureType", i) is { } n && f.Db.Core.Creatures.ContainsKey(n));
            string cr = f.Db.EnumName("CreatureType", idx)!;
            q.Objective.Kind = "OBJECTIVE_KIND_ASSEMBLE_ARMY";
            q.Objective.Parameters = new List<string> { idx.ToString(), "15" };
            for (int i = 0; i < a.Army.Length; i++) a.Army[i] = null;
            a.Army[0] = new Stack(cr, 10);
            a.Army[3] = new Stack(cr, 10);
            Assert.True(As(g, a, new AcceptSeerQuestCmd(a.Id, hut.Index)));
            Assert.True(As(g, a, new CompleteSeerQuestCmd(a.Id, hut.Index)));
            Assert.Null(a.Army[3]);
            Assert.Equal(5, a.Army[0]!.Count);

            // A quest met earlier (state 3 latched) with the hero's only stack now no larger than the requirement: the
            // stack is not removable and keeps one creature.
            q.Objective.Kind = kind;   // Make() looks the hut up by its kind
            var (g2, hut2, b, _, _) = Make();
            Assert.Same(q, hut2.Quest);   // the fixture's games share the loaded map
            q.Objective.Kind = "OBJECTIVE_KIND_ASSEMBLE_ARMY";
            for (int i = 0; i < b.Army.Length; i++) b.Army[i] = null;
            b.Army[2] = new Stack(cr, 11);
            q.Objective.Parameters = new List<string> { idx.ToString(), "10" };
            Assert.True(As(g2, b, new AcceptSeerQuestCmd(b.Id, hut2.Index)));
            Assert.Contains(b.Owner, g2.S.Obj(hut2.Index).QuestMetBy);
            b.Army[2]!.Count = 10;
            Assert.True(As(g2, b, new CompleteSeerQuestCmd(b.Id, hut2.Index)));
            Assert.Equal(1, b.Army[2]!.Count);
        }
        finally { (q.Objective.Kind, q.Objective.Parameters) = (kind, prm); }
    }
    [Fact]
    public void ArmyQuestItemShowsTheHashMapsFirstPair()
    {
        // 00b43370 → 00c44170: the first node of the SGI hash_map (13 buckets, key mod 13, new nodes at the bucket's head).
        string[] P(params int[] v) => v.Select(x => x.ToString()).ToArray();
        Assert.Equal<(int, int)?>((14, 5), Engine.Adventure.ArmyShownPair(P(27, 3, 14, 5)));          // 27 % 13 = 1 = 14 % 13: the later at the head
        Assert.Equal<(int, int)?>((13, 2), Engine.Adventure.ArmyShownPair(P(40, 1, 13, 2)));          // bucket 0 before bucket 1
        Assert.Equal<(int, int)?>((40, 9), Engine.Adventure.ArmyShownPair(P(40, 1, 40, 9, 41, 1)));   // a repeated creature replaces its count in place
        Assert.Null(Engine.Adventure.ArmyShownPair(P(180, 1, 5, -1)));                    // no valid pair
        // A 14th pair grows the map to 29 buckets (00b62030), re-bucketing by id mod 29: 29 % 29 = 0 comes first.
        Assert.Equal<(int, int)?>((29, 1), Engine.Adventure.ArmyShownPair(P(1, 1, 2, 1, 3, 1, 4, 1, 5, 1, 6, 1, 7, 1, 8, 1, 9, 1, 10, 1, 11, 1, 12, 1, 14, 1, 29, 1)));
    }
}
