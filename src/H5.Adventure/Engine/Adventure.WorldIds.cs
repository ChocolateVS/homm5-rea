using H5.Core.Data;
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
        // The heroes' own ids (hero +8: the Horn of Plenty's hash, 00b4e2e5), as far as the replay traced them.
        if (WorldIdTrace.Gap == null && WorldIdTrace.HeroIds.Count > 0) S.HeroWorldIds = new(WorldIdTrace.HeroIds, StringComparer.Ordinal);
        if (WorldIdTrace.Gap != null || !WorldIdTrace.ObjectId.SequenceEqual(S.WorldIds))
            throw new InvalidOperationException($"world ids: the set-up's ids differ from the replay ({WorldIdTrace.Gap})");
    }

    /// <summary>
    /// Before the objects are set up: whether the map's ids can be traced to the end whatever the random picks give (a
    /// replay that takes every pick as made and no wand); then <see cref="SetupObjects"/> hands the ids out in order.
    /// </summary>
    bool WorldIdsTraceable() => WorldIds.Compute(Map, new WorldFacts(this, optimistic: true)).Gap == null;

    /// <summary>
    /// 0041ce20 → 0041cc60 for a HERO_CLASS_NONE map hero of a player in the game: the next campaign extra hero fills it
    /// while one is left (game vf 0x54, record count +0x28, in pass order as <see cref="NextCampaignExtra"/>) and its
    /// key resolves to a shared hero (004a6740; else the counter still advances and no hero is made); with none left
    /// 0041cc60 returns 0 before it makes anything, and 0041ce20 makes no hero and no map object. Null = not filled.
    /// </summary>
    (HeroDef Def, CampaignHeroRecord Record)? PlaceholderExtra(MapObject o)
    {
        int k = 0;
        foreach (var x in Map.Objects)
        {
            if (ReferenceEquals(x, o)) break;
            if (x.Kind == ObjectKind.Hero && x.Hero?.Class == "HERO_CLASS_NONE" && PlayerByIndex(x.Owner) != null) k++;
        }
        if (k >= _campaignExtras.Count) return null;
        var r = _campaignExtras[k];
        return Heroes.TryGetValue(r.ScriptName, out var d) ? (d, r) : null;
    }

    bool PlaceholderFilled(MapObject o) => PlaceholderExtra(o) != null;

    /// <summary>
    /// The war machines of a filled placeholder (0041cc60): the chain 009aafa0 → 009aa5f0 builds them from the extra's
    /// editable combined with its shared hero's (009a9cf0 under the record's mask 0xec, bit 0x10 clear: the shared's
    /// Ballista / FirstAidTent / AmmoCart), then 009aa5a0(hero, placeholder record) sets them again (009a94e0: vf 0x68 adds
    /// a missing one, vf 0x6c removes one) from the placeholder record's own Editable when its OverrideMask has bit 0x10,
    /// else from the record's shared hero (+0x7c → +0x168). Returns both sets (ballista, tent, cart).
    /// </summary>
    static ((bool B, bool T, bool C) Chain, (bool B, bool T, bool C) Final) PlaceholderMachines(HeroInstance place, HeroDef extra)
    {
        var chain = (extra.Ballista, extra.FirstAidTent, extra.AmmoCart);
        var final = (place.OverrideMask & 0x10) != 0
            ? (place.EditableBallista, place.EditableFirstAidTent, place.EditableAmmoCart)
            : place.Shared is { } ps ? (ps.Ballista, ps.FirstAidTent, ps.AmmoCart) : (false, false, false);
        return (chain, final);
    }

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
        // 008b5840 draws on the tracker (T() % W): the set-up's pick, as long as every object before this one replays its
        // visual starts (Adventure.VisualDraws) — else the stream at the draw is not the exe's and the count is not known.
        public int? MineVariant(MapObject o) => !g.TrackerTracedAt(o) ? null
            : optimistic ? 0 : g._mineVariants.TryGetValue(o.Index, out var v) ? v : null;
        public string? TownNeutralCreature(string? townType) => townType != null ? g.Db.TownNeutralCreature.GetValueOrDefault(townType) : null;
        // vf 0x1f0(1) at the hero's place in the pass: the rolled army's stacks while the stream is traced up to its
        // object; else only a count that does not hang on the draw.
        public int? GeneratedArmy(H5.Core.Data.HeroInstance h)
        {
            if (h.Shared == null) return null;
            var known = g.StartingArmyCreatures(h.Town, h.Shared.Specialization);
            var o = g.Map.Objects.FirstOrDefault(x => ReferenceEquals(x.Hero, h) || ReferenceEquals(x.GarrisonHero, h));
            if (o == null || !g.TrackerTracedAt(o)) return known;
            return optimistic ? known ?? 0 : g._generatedCreatures.TryGetValue(h, out var n) ? n : known;
        }
        public int SkillIndex(string id) => g.Db.Perks.TryGetValue(id, out var p) ? p.Index : -1;
        public bool? PlaceholderFilled(MapObject o) => g.PlaceholderFilled(o);
        public int? PlaceholderHero(MapObject o)
        {
            if (o.Hero is not { } place || g.PlaceholderExtra(o) is not { } x) return null;
            // 009aafa0 → 009aa5f0: CHero, CRandomGenerator, CKillsCounter (+ CKillsCounter, CAvenger with HERO_SKILL_AVENGER
            // among the combined editable's skills / perks: the record's, mask 0xec bit 0x08), CArmyPlacement, the catapult and
            // the chain's machines; no artifacts. Then 009aa580 → 009aa440(…, 1): one CCreature per stack of the placeholder
            // record's army, the generated army when it is empty (009a96d0); then 009aa5a0's added machines.
            const string Avenger = "HERO_SKILL_AVENGER";
            bool avenger = x.Def.PrimarySkill?.SkillId == Avenger || x.Record.Perks.Contains(Avenger)
                || x.Record.Skills.Any(k => k.SkillId == Avenger && k.Mastery != 0);
            var (c, fin) = PlaceholderMachines(place, x.Def);
            int machines = 1 + (c.B ? 1 : 0) + (c.T ? 1 : 0) + (c.C ? 1 : 0);
            int added = (fin.B && !c.B ? 1 : 0) + (fin.T && !c.T ? 1 : 0) + (fin.C && !c.C ? 1 : 0);
            int army = place.ExeArmyCreatures;
            if (army < 0) return null;
            if (army == 0)
            {
                if (!g.TrackerTracedAt(o)) return null;
                if (optimistic) army = 0;
                else if (g._generatedCreatures.TryGetValue(place, out var n)) army = n;
                else return null;
            }
            return 5 + (avenger ? 2 : 0) + machines + army + added;
        }
        public HeroDef? PlaceholderDef(MapObject o) => g.PlaceholderExtra(o)?.Def;
        public int? HeroShips() => g.Map.Objects.Count(o => g.MapHeroDef(o) is { } d && g.IsWaterTile(o.Pos)
            && g.Db.Catalog.Get(State.BoatState.ModelShared[ShipModelFor(d.Town)]).Raw != null);
        // vf 0x1f0(1) after the passes: the rolled army's stacks while the pass replays every draw; else only a count that
        // does not hang on the draw.
        public int? ReserveArmy(H5.Core.Data.HeroInstance h) =>
            h.Shared == null ? null
            : g.FirstVisualGap == int.MaxValue && g._reserveArmies.TryGetValue(h, out var n) ? n
            : g.StartingArmyCreatures(h.Town, h.Shared.Specialization) is { } k ? (h.ExeArmyCreatures == 0 ? 2 * k : k) : null;
        public IReadOnlyList<H5.Core.Data.HeroDef>? PoolList() => g.PoolList();
        public bool? OnWater(MapObject o) => g.Map.Floor(o.Pos.Floor) is { Data: { } t } f
            ? TerrainPassability.IsWater(t, f.Index != 0, f.LayerTypes, (int)o.RawX, (int)o.RawY) : null;
    }
}
