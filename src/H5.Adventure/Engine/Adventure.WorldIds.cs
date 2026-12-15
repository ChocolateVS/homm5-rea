using H5.Adventure.Map;

namespace H5.Adventure.Engine;

// The exe's world object ids at a new game (docs/rules/WORLD_IDS.md): the replay WorldIds.Compute fed with this game's
// random picks.
public sealed partial class Adventure
{
    /// <summary>The ids of this game's map objects as far as traced (made at the new game; null for a loaded game).</summary>
    public WorldIds.Trace? WorldIdTrace { get; private set; }

    /// <summary>The key of a map object's hashed streams: its world id when the map's ids are traced
    /// (<see cref="AdvState.WorldIds"/>), else the map index.</summary>
    public int WorldId(int index) => S.WorldIds is { } w && (uint)index < (uint)w.Length && w[index] > 0 ? w[index] : index;

    /// <summary>The replay with this game's picks, after the objects are set up; it must give the ids the set-up used.</summary>
    void ComputeWorldIds()
    {
        WorldIdTrace = WorldIds.Compute(Map, new WorldFacts(this));
        if (S.WorldIds == null) return;
        if (WorldIdTrace.Gap != null || !WorldIdTrace.ObjectId.SequenceEqual(S.WorldIds))
            throw new InvalidOperationException($"world ids: the set-up's ids differ from the replay ({WorldIdTrace.Gap})");
    }

    /// <summary>
    /// Before the objects are set up: whether the map's ids can be traced to the end whatever the random picks give (a
    /// replay that takes every pick as made and no wand); then <see cref="SetupObjects"/> hands the ids out in order.
    /// </summary>
    bool WorldIdsTraceable() => WorldIds.Compute(Map, new WorldFacts(this, optimistic: true)).Gap == null;

    sealed class WorldFacts(Adventure g, bool optimistic = false) : WorldIds.IFacts
    {
        // world vf 0x68: the world's player list (+0x5c) holds the 8 slot players and no player 0 (PLAYER_NONE); an unused slot's
        // player answers vf 0x6c == 4 (taken as "not in our game": UNVERIFIED).
        public bool? PlayerInGame(int mapPlayer) => mapPlayer >= 0 && g.PlayerByIndex(mapPlayer) != null;

        // 0041b5e0: the town is created from the race's TOWN_ANY shared when a specialization was drawn; none otherwise. The
        // draw is made at the town's place in the pass, so the optimistic check before the pass takes it as made.
        public SharedDef? RandomTown(MapObject o) =>
            !optimistic && !g.S.RandomTownSpecs.ContainsKey(o.Index) ? SharedDef.Empty
            : g.Db.SharedGroup("TOWN_ANY").Select(p => g.Db.Catalog.Get(p)).FirstOrDefault(d => d.TownType == o.TownType) ?? (SharedDef?)null;

        public bool? RandomDwelling(MapObject o) => g.S.RandomObjects.ContainsKey(o.Index);
        public bool? RandomMonster(MapObject o) => optimistic || !g.S.Obj(o.Index).Removed;
        public string? RandomArtifact(MapObject o) => optimistic ? "ARTIFACT_NONE" : g.S.Obj(o.Index).ArtifactId ?? "";
        // 008b5840 draws on the tracker (T() % W). Our set-up replays the tracker's gameplay draws in the exe's order
        // (AdvState.Tracker), but the stream also carries the render side's animation start draws (008b8710, not modelled),
        // so a draw-dependent count is still not known exactly.
        public int? MineVariant(MapObject o) => null;
        public string? TownNeutralCreature(string? townType) => townType != null ? g.Db.TownNeutralCreature.GetValueOrDefault(townType) : null;
        public int? GeneratedArmy(H5.Core.Data.HeroInstance h) => h.Shared == null ? null : g.StartingArmyCreatures(h.Town, h.Shared.Specialization);
        public int SkillIndex(string id) => g.Db.Perks.TryGetValue(id, out var p) ? p.Index : -1;
        public bool? OnWater(MapObject o) => g.Map.Floor(o.Pos.Floor) is { Data: { } t } f
            ? TerrainPassability.IsWater(t, f.Index != 0, f.LayerTypes, (int)o.RawX, (int)o.RawY) : null;
    }
}
