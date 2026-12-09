using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// The winner of a hero-vs-hero battle took the defeated hero's artifacts and got at least one (hero vf 0x1a0 =
/// 00b4d290): RPGRoot HERO_GOT_ENEMY_ARTIFACT flies over the winner with the RPGRoot icon ICON_OFFENCE (009c9120 type 2),
/// and a computer player's hero rearranges its artifacts (player vf 0x18c → FUN_00bc4a80(world, hero, 0)).
/// </summary>
public sealed record EnemyArtifactsTaken(int HeroId, int FromHero) : AdvEvent;

// A defeated hero's artifacts go to the winner (CFinishCombat 00af64b0 case 1 → FUN_00af60c0).
public sealed partial class Adventure
{
    /// <summary>
    /// Winners that took a defeated hero's artifacts and whose player is a computer (hero vf 0x1a0 = 00b4d290: player
    /// vf 0x18c → FUN_00bc4a80(world, hero, 0)): the AI rearranges their artifacts when it next runs (the exe at once).
    /// Not saved.
    /// </summary>
    public List<int> AiArtifactRearrange { get; } = new();

    /// <summary>
    /// The map's untransferable artifacts (CArtifactsGenerator set, built by 009cf6c0, tested by slot 6 = 009cfba0):
    /// map.xdb artifactIDs[i] with isUntransferable[i] set (with an empty list, artifact number i of the table); only
    /// classes 0..2 are kept, as for the generator's lists.
    /// </summary>
    public bool IsUntransferable(string artifact)
    {
        if (_untransferable == null)
        {
            _untransferable = new HashSet<string>(StringComparer.Ordinal);
            IReadOnlyList<string> ids = Map.ArtifactIds.Count > 0 ? Map.ArtifactIds : new[] { "ARTIFACT_NONE" }.Concat(Db.ArtifactClass.Keys).ToList();
            for (int i = 0; i < ids.Count && i < Map.UntransferableFlags.Count; i++)
                if (Map.UntransferableFlags[i].Trim() is not ("" or "0" or "false")
                    && Db.ArtifactClass.TryGetValue(ids[i], out var cls) && ArtifactClassIndex(cls) >= 0)
                    _untransferable.Add(ids[i]);
        }
        return _untransferable.Contains(artifact);
    }
    HashSet<string>? _untransferable;

    /// <summary>
    /// FUN_00af60c0(world, winner, loser, world vf 0x38 = the artifact generator), from CFinishCombat 00af64b0 case 1
    /// (a win: not a flight or a surrender) when both sides have a hero, neither combat army has vf 0x20 (+0x40) set
    /// and the loser is lootable (hero vf 0xac = +0x218, SetHeroLootable). The candidates are the loser's paper doll
    /// (hero vf 0x74 = +0x18, positions 0..9), then the bag rows (vf 0x78 = +0x200, row by row, entry by entry), leaving
    /// out a grail-class artifact (def +0x24 == 3, FUN_00ca63d0) and the map's untransferable ones (generator vf 0x18).
    /// Each in that order, when the winner can take it (vf 0x80 = 00b4b5f0: a valid artifact, always here): it leaves the
    /// loser (vf 0x90) and goes to the winner (vf 0x84 = 00b4b610, <see cref="ReceiveArtifact"/>) — the artifact object
    /// itself, with its spell, charges and GiveArtefact bond — and a human winner (player vf 0x190) gets the artifact's
    /// announcement (009c8990: its name, its description as the tooltip, its icon, kind 2) through 00a7d560. Then
    /// whatever the loser still has is dropped, worn first (vf 0x98 = 00b4d230) then carried (vf 0x94 = 00b4da30), each
    /// given back to the generator (vf 0x14 = 009cf320). With one taken or more, the winner's vf 0x1a0 follows
    /// (<see cref="EnemyArtifactsTaken"/>).
    /// </summary>
    void LootDefeatedHero(HeroState winner, HeroState loser)
    {
        if (!loser.Lootable) return;
        var take = new List<(string Art, int Pos)>();
        for (int pos = 0; pos < 10; pos++)
            if (DollAt(loser, pos) is { } a && Transferable(a)) take.Add((a, pos));
        foreach (var row in loser.Bag)
            foreach (var a in row)
                if (a != null && Transferable(a)) take.Add((a, -1));
        bool human = PlayerByIndex(winner.Owner)?.Human == true;
        int taken = 0;
        foreach (var (art, pos) in take)
        {
            bool worn = pos >= 0;
            if (worn) TakeFromSlot(loser, pos);
            else if (!BagRemove(loser, art)) continue;
            var inst = TakeInstance(loser, art, worn);
            bool bound = loser.BoundArtifacts.Remove(art);
            ReceiveArtifact(winner, art, inst, loser.Id, human);
            if (bound) winner.BoundArtifacts.Add(art);
            taken++;
        }
        // vf 0x98 then vf 0x94: the rest is taken off and given back to the generator (009cf320: not the grail, 0x35).
        foreach (var a in loser.Artifacts.Concat(loser.Backpack).ToList())
            if (a != "GRAAL") ReleaseArtifact(a);
        loser.Artifacts.Clear();
        loser.RingOnSecond = null;
        loser.Bag = HeroState.NewBag();
        loser.ArtifactInstances.Clear();
        loser.BoundArtifacts.Clear();
        if (taken == 0) return;
        Emit(new EnemyArtifactsTaken(winner.Id, loser.Id));
        if (PlayerByIndex(winner.Owner) is { Human: false }) AiArtifactRearrange.Add(winner.Id);

        bool Transferable(string a) => Db.ArtifactClass.GetValueOrDefault(a) != "ARTF_CLASS_GRAIL" && !IsUntransferable(a);
    }

    /// <summary>
    /// Hero vf 0x84 (00b4b610): the hero receives an artifact object — the mission log's artifact count (world vf 0x180 →
    /// vf 0x38); worn at the first empty paper-doll position of its slot type (vf 0xa0(…, 0) = 00b4d1c0 → vf 0x8c), else
    /// carried (vf 0x88 = 00b52790: bag 00ca8360, the rumour 00b4d940); Angel Wings / Boots of Levitation end
    /// simultaneous turns (<see cref="ArtifactGained"/>). <paramref name="inst"/> is the object's own data (wand, scroll,
    /// rune), null for a plain artifact.
    /// </summary>
    void ReceiveArtifact(HeroState h, string art, ArtifactInstance? inst, int fromHero, bool announce)
    {
        LogArtifactGained(h);
        int pos = DollPositionFor(h, art, anyPosition: false);
        if (pos >= 0) PutToSlot(h, pos, art); else BagAdd(h, art);
        if (inst != null) { inst.Worn = pos >= 0; h.ArtifactInstances.Add(inst); }
        RumourArtifactGained(h, art);
        Emit(new ArtifactGained(h.Id, art) { FromHero = fromHero, Announce = announce });
    }
}
