using H5.Core.Numerics;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

/// <summary>
/// Upgrade a whole stack to its Upgrade-th upgrade (1 or 2, index into the base creature's upgrade list), in a
/// town with the matching upgraded dwelling (HillFort = -1) or at a Hill Fort the hero stands at. An already
/// upgraded stack is "regraded" to the other upgrade. Exe: CUpgradeCreatureCmd (vtable 0xe197fc, execute 0x4f47e0).
/// </summary>
public sealed record UpgradeCreatureCmd(int HeroId, int TownObject, int Slot, int Upgrade, int HillFort = -1) : AdvCommand;
/// <summary>Buy a war machine at a War Machine Factory the hero stands at (standard price, any machine).</summary>
public sealed record BuyFactoryWarMachineCmd(int HeroId, int Factory, string Machine) : AdvCommand;
/// <summary>Accept a Cartographer's offer (exe CAcceptCartographerCmd, execute 0x42ef10).</summary>
public sealed record BuyCartographerMapCmd(int HeroId, int Cartographer) : AdvCommand;

/// <summary>Pay a Tree of Knowledge (Sylanna's Ancients) its price for one level (exe CUseTreeOfKnowledgeCmd, execute 0x427cc0).</summary>
public sealed record UseTreeOfKnowledgeCmd(int HeroId, int Tree) : AdvCommand;

public sealed record CreatureUpgraded(int HeroId, int TownObject, int Slot, string From, string To) : AdvEvent;

// Hill Fort, War Machine Factory, Cartographer, Obelisk.
public sealed partial class Adventure
{
    /// <summary>
    /// Hill Fort price factor by creature tier 1..7 (exe table 0xe7a548, read by FUN_008b4360/008b4430;
    /// tier clamped to 1..7). Tier 1 upgrades for free.
    /// </summary>
    static readonly float[] HillFortRatio = { 0f, 0.5f, 1f, 1.25f, 1.5f, 1.75f, 2f };

    /// <summary>
    /// Gold cost a Cartographer asks when the map instance does not set one: its constructor 004b9330 copies the
    /// instance's Cost (+0x98) to the object (+0xc8, read by the visit 004b9c80 at −0x2c) with no default of its own,
    /// and types.xml gives AdvMapCartographer.Cost no DefaultValue, so a missing Cost reads 0.
    /// </summary>
    const int DefaultCartographerCost = 0;

    /// <summary>The hero visits the object as if it had stepped on it (Lua MakeHeroInteractWithObject; tests).</summary>
    public void InteractWithObject(HeroState h, int obj) => Visit(h, O(obj));

    bool HeroAt(HeroState h, MapObject o) => h.Pos == o.Pos || o.ActiveTiles.Contains(h.Pos);

    static Resources Round(Resources r, float k)
    {
        // FUN_009d0d10 (009d0d63..009d0d85): each resource FILD v, FMUL k, FISTP under OR AH,0xc — truncated.
        int R(int v) => (int)X87.Mul(v, k);
        return new(R(r.Wood), R(r.Ore), R(r.Mercury), R(r.Crystal), R(r.Sulfur), R(r.Gem), R(r.Gold));
    }

    /// <summary>009d0e00(2): every resource divided by 2 (C integer division).</summary>
    static Resources Halve(Resources r) =>
        new(r.Wood / 2, r.Ore / 2, r.Mercury / 2, r.Crystal / 2, r.Sulfur / 2, r.Gem / 2, r.Gold / 2);

    static Resources Diff(Resources a, Resources b) =>
        // FUN_009d0ad0 then FUN_009d0770 (negative components become 0).
        new(Math.Max(0, a.Wood - b.Wood), Math.Max(0, a.Ore - b.Ore), Math.Max(0, a.Mercury - b.Mercury),
            Math.Max(0, a.Crystal - b.Crystal), Math.Max(0, a.Sulfur - b.Sulfur), Math.Max(0, a.Gem - b.Gem),
            Math.Max(0, a.Gold - b.Gold));

    /// <summary>
    /// Target creature and price of upgrading <paramref name="count"/> creatures of <paramref name="creature"/>
    /// to upgrade <paramref name="upgrade"/> (1-based). Normal upgrade (FUN_004bb570): max(0, upgraded cost -
    /// base cost) × count. Regrade of an upgraded creature to its base's other upgrade (FUN_004bbce0):
    /// ROUND(target cost × UpgradesParams/RegradeCostCoef) × count. In WEEK_OF_FORGERY (MoonWeekID 0x33, the world's
    /// week, vf 0xb0, handed to both by CUpgradeCreatureCmd 004f47e0 / CRegradeCreatureCmd 004f4940 and by the town /
    /// Hill Fort providers) 00bcdf50 halves the price per resource (009d0e00: integer division): 004bb570 after the
    /// × count (004bb631), 004bbce0 before it (004bbdb0). At a Hill Fort the result is then scaled by
    /// <see cref="HillFortRatio"/> of the tier, rounded per resource (008b4360 / 008b4430).
    /// </summary>
    public (string? Target, Resources Cost) UpgradeQuote(string creature, int upgrade, int count, bool hillFort)
    {
        var none = (default(string), new Resources(0, 0, 0, 0, 0, 0, 0));
        if (!Core.Creatures.TryGetValue(creature, out var cd)) return none;
        bool regrade = IsUpgradedCreature(cd);
        var baseDef = regrade ? (Core.Creatures.GetValueOrDefault(cd.BaseCreature) ?? Core.Creatures.Values.FirstOrDefault(b => b.Upgrades.Contains(creature))) : cd;
        if (baseDef == null || upgrade < 1 || upgrade > baseDef.Upgrades.Count) return none;
        // A regrade needs at least two upgrades (FUN_004bbb10 checks the list holds more than one).
        if (regrade && baseDef.Upgrades.Count < 2) return none;
        string target = baseDef.Upgrades[upgrade - 1];
        if (target == creature || !Core.Creatures.TryGetValue(target, out var td)) return none;
        Resources cost;
        bool forgery = S.MoonWeek == "WEEK_OF_FORGERY";
        if (regrade)
        {
            float coef = (float)Core.Stats.Get("UpgradesParams/RegradeCostCoef", 0.333);
            var each = Round(td.Cost, coef);
            cost = Purse.Scale(forgery ? Halve(each) : each, count);
        }
        else
        {
            cost = Purse.Scale(Diff(td.Cost, cd.Cost), count);
            if (forgery) cost = Halve(cost);
        }
        if (hillFort) cost = Round(cost, HillFortRatio[Math.Clamp(baseDef.Tier, 1, 7) - 1]);
        return (target, cost);
    }

    /// <summary>
    /// Hill Fort "can upgrade" (vfunc 0 = 008b4320 → 004bb440): the creature has an <paramref name="upgrade"/>-th
    /// upgrade, is not NotUpgradeable, its tier is not forbidden for that upgrade (1 basic, 2 alternative) and the
    /// target is not a ForbiddenUpgrade.
    /// </summary>
    public bool HillFortCanUpgrade(MapObject fort, string creature, int upgrade) => FilterCanUpgrade(fort.HillFortFilter, creature, upgrade);

    /// <summary>
    /// A creature the regrade rules treat through its base (004bbb10 / 004bbce0 / 004babd0 read creature +0x100, the
    /// BaseCreature, and fall back to the creature itself when it is CREATURE_UNKNOWN): the Upgrade flag (+0x90), or
    /// — the alternative upgrades, whose flag the data leaves false — no upgrades of its own and a BaseCreature that
    /// lists it.
    /// </summary>
    public bool IsUpgradedCreature(H5.Core.Data.CreatureDef cd) =>
        cd.Upgrade || (cd.Upgrades.Count == 0 && cd.BaseCreature.Length > 0
                       && Core.Creatures.TryGetValue(cd.BaseCreature, out var b) && b.Upgrades.Contains(cd.Id));

    /// <summary>004bb440 over a CreaturesUpgradesFilter (the Hill Fort's, or a town's at CAdvMapTown +0x2e4).</summary>
    bool FilterCanUpgrade(UpgradesFilter? f, string creature, int upgrade)
    {
        if (!Core.Creatures.TryGetValue(creature, out var cd) || cd.Upgrades.Count == 0) return false;
        if (upgrade < 1 || upgrade > cd.Upgrades.Count) return false;
        if (f == null) return true;
        if (f.NotUpgradeable.Contains(creature)) return false;
        if (upgrade == 1 && f.ForbiddenBasicUpgradeTiers.Contains(cd.Tier)) return false;
        if (upgrade == 2 && f.ForbiddenAlterUpgradeTiers.Contains(cd.Tier)) return false;
        return !f.ForbiddenUpgrades.Contains(cd.Upgrades[upgrade - 1]);
    }

    /// <summary>
    /// Hill Fort "can regrade" (vfunc 8 = 008b43f0 → 004bbb10): the base creature has at least two upgrades, the
    /// <paramref name="upgrade"/>-th is not the creature itself, the base is not NotUpgradeable, the upgrade the
    /// creature leaves (the other index) is not forbidden for its tier, the creature is not a ForbiddenUpgrade, and the
    /// target upgrade is allowed for the tier and not a ForbiddenUpgrade.
    /// </summary>
    public bool HillFortCanRegrade(MapObject fort, string creature, int upgrade) => FilterCanRegrade(fort.HillFortFilter, creature, upgrade);

    /// <summary>004bbb10 over a CreaturesUpgradesFilter (the Hill Fort's, or a town's at CAdvMapTown +0x2e4).</summary>
    bool FilterCanRegrade(UpgradesFilter? f, string creature, int upgrade)
    {
        if (!Core.Creatures.TryGetValue(creature, out var cd)) return false;
        var baseDef = IsUpgradedCreature(cd) ? Core.Creatures.GetValueOrDefault(cd.BaseCreature) ?? Core.Creatures.Values.FirstOrDefault(b => b.Upgrades.Contains(creature)) : cd;
        if (baseDef == null || baseDef.Upgrades.Count < 2 || upgrade < 1 || upgrade > baseDef.Upgrades.Count) return false;
        if (baseDef.Upgrades[upgrade - 1] == creature) return false;
        if (f == null) return true;
        if (f.NotUpgradeable.Contains(baseDef.Id)) return false;
        if (upgrade == 1 && f.ForbiddenAlterUpgradeTiers.Contains(cd.Tier)) return false;
        if (upgrade == 2 && f.ForbiddenBasicUpgradeTiers.Contains(cd.Tier)) return false;
        if (f.ForbiddenUpgrades.Contains(creature)) return false;
        if (upgrade == 1 && f.ForbiddenBasicUpgradeTiers.Contains(cd.Tier)) return false;
        if (upgrade == 2 && f.ForbiddenAlterUpgradeTiers.Contains(cd.Tier)) return false;
        return !f.ForbiddenUpgrades.Contains(baseDef.Upgrades[upgrade - 1]);
    }

    /// <summary>
    /// One Hill Fort option's status (0045ba60, the CHillFortDialogLogEntry list): 0 upgrade affordable, 1 regrade
    /// affordable, 2 possible but not affordable (purse / cost below 1 on some resource, 009d0500), 3 impossible.
    /// The upgrade test comes first; the regrade test only when the upgrade is impossible.
    /// </summary>
    public int HillFortOptionStatus(MapObject fort, PlayerState p, Stack s, int upgrade, out Resources cost)
    {
        bool up = HillFortCanUpgrade(fort, s.Creature, upgrade);
        if (!up && !HillFortCanRegrade(fort, s.Creature, upgrade)) { cost = new Resources(0, 0, 0, 0, 0, 0, 0); return 3; }
        cost = UpgradeQuote(s.Creature, upgrade, s.Count, true).Cost;
        if (!p.Purse.CanAfford(cost)) return 2;
        return up ? 0 : 1;
    }

    /// <summary>
    /// The Hill Fort screen's state of one stack (006d4950): over the options 1..n of the creature's upgrade list (the
    /// base's list for an upgraded creature) the best-ranked status wins (0/1 rank 2, 2 rank 1, 3 rank 0; a later option
    /// replaces an equal rank); 4 when the slot is empty. Returns the status, the option and its cost.
    /// </summary>
    public (int Status, int Upgrade, Resources Cost) HillFortSlotState(MapObject fort, PlayerState p, Stack? s)
    {
        var none = new Resources(0, 0, 0, 0, 0, 0, 0);
        if (s is not { Count: > 0 } || !Core.Creatures.TryGetValue(s.Creature, out var cd)) return (4, 0, none);
        var list = cd.Upgrades.Count > 0 ? cd.Upgrades
            : (Core.Creatures.GetValueOrDefault(cd.BaseCreature) ?? Core.Creatures.Values.FirstOrDefault(b => b.Upgrades.Contains(s.Creature)))?.Upgrades ?? new List<string>();
        (int Status, int Upgrade, Resources Cost) best = (4, 0, none);
        int bestRank = 0;
        for (int i = 1; i <= list.Count; i++)
        {
            int st = HillFortOptionStatus(fort, p, s, i, out var cost);
            int rank = st is 0 or 1 ? 2 : st == 2 ? 1 : 0;
            if (bestRank <= rank) { best = (st, i, cost); bestRank = rank; }
        }
        return best;
    }

    /// <summary>
    /// The town as upgrade provider (CAdvMapTown's IAdvMapUpgrader, vtable 00e955f4 at +0x360, handed to the command
    /// by CUpgradeCreaturesScreen 00661b40 from 00649ab0): vf 0 = 00cd2df0 upgrade — 00cd0340 (the stack is in the
    /// town's army or its garrison / visiting hero's), 004bb440 with the town's CreaturesUpgradesFilter (+0x2e4), and
    /// 00cd2ce0: the target is in one of the town's dwelling records (vf 0x10 = 00cd5180, the creatures of every built
    /// dwelling level); vf 8 = 00cd2e60 regrade — the same with 004bbb10 and 004bb6c0's target. vf 4 / vf 0xc
    /// (00cd03c0 / 00cd0440) price it with 004bb570 / 004bbce0 when vf 0 / vf 8 allows it, else 0.
    /// </summary>
    public bool TownCanUpgrade(TownState t, string creature, int upgrade)
    {
        if (!Core.Creatures.TryGetValue(creature, out var cd)) return false;
        var f = Map.Objects.ElementAtOrDefault(t.Object)?.TownFilter;
        bool ok = IsUpgradedCreature(cd) ? FilterCanRegrade(f, creature, upgrade) : FilterCanUpgrade(f, creature, upgrade);
        if (!ok || UpgradeQuote(creature, upgrade, 1, false).Target is not { } target) return false;
        for (int tier = 1; tier <= 7; tier++)
            for (int v = 0; v < 3; v++)
                if (DwellingCreature(t, tier, v) == target) return true;
        return false;
    }

    string? DoUpgradeCreature(UpgradeCreatureCmd c)
    {
        var p = Current;
        Stack?[] army;
        HeroState? h = c.HeroId >= 0 ? S.Hero(c.HeroId) : null;
        TownState? t = null;
        if (c.HillFort >= 0)
        {
            var o = Map.Objects.ElementAtOrDefault(c.HillFort);
            if (o == null || o.Kind != ObjectKind.HillFort || S.Obj(c.HillFort).Removed) return "not a hill fort";
            if (h == null || !h.Alive || h.Owner != p.Index || !HeroAt(h, o)) return "hero must visit the hill fort";
            army = h.Army;
        }
        else
        {
            t = S.Town(c.TownObject);
            if (t == null || t.Owner != p.Index) return "not your town";
            if (h != null)
            {
                if (!h.Alive || h.Owner != p.Index || h.InTown != t.Object) return "hero must be in your town";
                army = h.Army;
            }
            else army = t.Garrison;
        }
        if (c.Slot is < 0 or >= State.Army.Slots || army[c.Slot] is not { Count: > 0 } s) return "empty slot";
        // Hill Fort (CUpgradeCreatureCmd execute 004f47e0 with the fort as provider): the fort's filter decides.
        if (c.HillFort >= 0)
        {
            var fort = Map.Objects[c.HillFort];
            bool upgraded = Core.Creatures.TryGetValue(s.Creature, out var scd) && IsUpgradedCreature(scd);
            if (upgraded ? !HillFortCanRegrade(fort, s.Creature, c.Upgrade) : !HillFortCanUpgrade(fort, s.Creature, c.Upgrade))
                return "upgrade forbidden here";
        }
        var (target, cost) = UpgradeQuote(s.Creature, c.Upgrade, s.Count, c.HillFort >= 0);
        if (target == null) return "cannot upgrade";
        if (t != null && !TownCanUpgrade(t, s.Creature, c.Upgrade)) return "no upgraded dwelling";
        if (!p.Purse.CanAfford(cost)) return "not enough resources";
        Give(p, Purse.Scale(cost, -1));
        string from = s.Creature;
        s.Creature = target;
        Emit(new CreatureUpgraded(h?.Id ?? -1, t?.Object ?? -1, c.Slot, from, target));
        Emit(new ArmyChanged(h?.Id ?? -1, h == null ? t?.Object ?? -1 : -1));
        return null;
    }

    /// <summary>
    /// War Machine Factory: the screen's price list 00cd3f50 (from 006ee160) with no town takes each machine's record
    /// gold (+0x88, FUN_0089fc10) — the town's ×3 rule (town vf 0xec = 00cceae0) is not asked; the screen builds
    /// CBuyWarMachineCmd (006ecdd0) with that gold, and its execute 004f4d10 refuses a machine the hero has (vf 0x70),
    /// spends a purse of that gold alone (00423c20, player vf 0xe0) and gives the machine (vf 0x68).
    /// </summary>
    string? DoBuyFactoryWarMachine(BuyFactoryWarMachineCmd c)
    {
        var p = Current;
        var h = S.Hero(c.HeroId);
        var o = Map.Objects.ElementAtOrDefault(c.Factory);
        if (o == null || o.Shared.Type != "BUILDING_WARMACHINE_FACTORY" || S.Obj(c.Factory).Removed) return "not a war machine factory";
        if (h == null || !h.Alive || h.Owner != p.Index || !HeroAt(h, o)) return "hero must visit the factory";
        if (!Core.WarMachines.TryGetValue(c.Machine, out var wm)) return "unknown war machine";
        ref bool owned = ref h.Ballista;
        switch (c.Machine)
        {
            case "WAR_MACHINE_BALLISTA": break;
            case "WAR_MACHINE_FIRST_AID_TENT": owned = ref h.FirstAidTent; break;
            case "WAR_MACHINE_AMMO_CART": owned = ref h.AmmoCart; break;
            default: return "not for sale";
        }
        if (owned) return "already owned";
        var price = new Resources(0, 0, 0, 0, 0, 0, wm.Cost.Gold);
        if (!p.Purse.CanAfford(price)) return "not enough resources";
        Give(p, Purse.Scale(price, -1));
        owned = true;
        Emit(new ArmyChanged(h.Id, -1));
        return null;
    }

    /// <summary>Gold a Cartographer asks for its map (instance &lt;Cost&gt;).</summary>
    public int CartographerCost(int cartographer)
    {
        var o = Map.Objects.ElementAtOrDefault(cartographer);
        return o != null && o.Props.TryGetValue("Cost", out var v) && int.TryParse(v, out int n) ? n : DefaultCartographerCost;
    }

    /// <summary>
    /// The Cartographer's map kind, 004b9140(player): its tile's terrain kind (+8) water (2) → 2 (sea); otherwise 3
    /// (underground) on a floor other than 0, else 1 (land).
    /// </summary>
    public int CartographerKind(MapObject o)
    {
        var f = Map.Floor(o.Pos.Floor);
        if (f != null && f.InBounds(o.Pos.X, o.Pos.Y) && f.IsWater(o.Pos.X, o.Pos.Y)) return 2;
        return o.Pos.Floor != 0 ? 3 : 1;
    }

    /// <summary>
    /// Whether the player already bought this kind of map (player vf 0x11c = 004fb700: bit kind of +0x138) — per kind, not
    /// per Cartographer: a second land Cartographer counts as bought.
    /// </summary>
    public bool CartographerBought(PlayerState p, int cartographer) =>
        Map.Objects.ElementAtOrDefault(cartographer) is { } o && (p.CartographerMaps & (1 << CartographerKind(o))) != 0;

    /// <summary>
    /// CAcceptCartographerCmd (0042ef10): not bought (vf 0x11c), the price spent (vf 0xe0, refused when short), then vf
    /// 0x120 = 004fbaf0 sets the kind's bit and reveals on the fog map of floor 1 for kind 3, else floor 0: kind 1 every tile
    /// whose terrain kind is not water, kind 2 every water tile, kind 3 every tile, over the rectangle inside the player's
    /// per-floor margin player +0xe0[floor] — filled by 004ffd30 from the floor's vf 0x68 = 00c4f070 (+0x38), the
    /// BorderSize the floor was made with (00999a60 → 00999500, clamped to 1..min(width, height)): x and y run from the
    /// border to the size minus the border, so the frame stays unrevealed.
    /// </summary>
    string? DoBuyCartographerMap(BuyCartographerMapCmd c)
    {
        var p = Current;
        var h = S.Hero(c.HeroId);
        var o = Map.Objects.ElementAtOrDefault(c.Cartographer);
        if (o == null || o.Kind != ObjectKind.Cartographer) return "not a cartographer";
        if (h == null || !h.Alive || h.Owner != p.Index || !HeroAt(h, o)) return "hero must visit the cartographer";
        if (CartographerBought(p, c.Cartographer)) return "already bought";
        int cost = CartographerCost(c.Cartographer);
        if (p.Purse[Purse.Gold] < cost) return "not enough gold";
        GiveOne(p, Purse.Gold, -cost);
        int kind = CartographerKind(o);
        p.CartographerMaps |= 1 << kind;
        p.VisitedObjects.Add(c.Cartographer);
        int floor = kind == 3 ? 1 : 0;
        var f = Map.Floor(floor);
        if (f != null && floor < p.Explored.Count)
        {
            var ex = p.Explored[floor];
            int n = 0;
            int b = Math.Clamp(Map.BorderSize, 1, Math.Min(f.Width, f.Height));
            for (int y = b; y < f.Height - b; y++)
                for (int x = b; x < f.Width - b; x++)
                {
                    int i = y * f.Width + x;
                    if (!ex[i] && (kind == 3 || f.IsWater(x, y) == (kind == 2))) { ex[i] = true; n++; }
                }
            if (n > 0) Emit(new TilesRevealed(p.Index, floor, n));
        }
        Emit(new ObjectVisited(h.Id, o.Index, "cartographer_bought"));
        return null;
    }

    /// <summary>Obelisks the player has visited (one puzzle-map piece each); the visit is recorded per player.</summary>
    public int ObelisksVisited(PlayerState p) =>
        p.VisitedObjects.Count(i => Map.Objects.ElementAtOrDefault(i)?.Shared.Type == "BUILDING_OBELISK");

    public int ObeliskCount => Map.Objects.Count(o => o.Shared.Type == "BUILDING_OBELISK");

    /// <summary>
    /// 00b02740 (obelisk case, 00b051c2): visited by the player before (player vf 0xfc) → messagesFileRef[3] flies over the
    /// hero (00ce14d0 → 009c90e0); else marked (vf 0x100), the world's puzzle (vf 0x108) counts the visit (vf 0xc =
    /// 00a7f880, returning the pieces it opened) and a CObeliskLogEntry (ctor 0043c9e0: +0x14 that count, +0x18 the hero)
    /// goes to the player's log, whose handler (005a8114) opens the puzzle map with those pieces fading
    /// ("obelisk:&lt;opened&gt;"). The visit is marked first (00b05276); then two paths fly messagesFileRef[3] instead:
    /// no puzzle (world vf 0x108 = world +0x124 null, 00b053cb) — the map init 009960e0 makes the CPuzzleMap (00a7fc50)
    /// only when the map has Graal spots — and the puzzle's Tear of Asha gone (00b0535d): puzzle vf 0x18 = 00a7f7e0 gives
    /// its own position (+8), vf 0x10 = 00a7fa50(that position, radius 0) its artifact object (+0x1c) while that is live,
    /// 004e9280 tests it — the found Tear is a live object while a hero carries it, so ours takes it as gone once it was
    /// dug up and no live hero holds a Tear of Asha (built into a town, or lost with its hero).
    /// </summary>
    void VisitObelisk(HeroState h, PlayerState p, MapObject o)
    {
        if (p.VisitedObjects.Contains(o.Index)) { Emit(new ObjectVisited(h.Id, o.Index, "fly:3")); return; }
        int before = PuzzlePiecesOpen(p), counted = PuzzleVisitCount(p);
        p.VisitedObjects.Add(o.Index);
        if (S.Grail == null || S.GrailFound && !S.Heroes.Any(x => x.Alive && x.Owner >= 0 && (x.Artifacts.Contains(GrailArtifact) || x.Backpack.Contains(GrailArtifact))))
        {
            // 00a7f880 is not reached: the puzzle's count stays where it was.
            if (S.Grail != null) p.PuzzleVisits = counted;
            Emit(new ObjectVisited(h.Id, o.Index, "fly:3"));
            return;
        }
        if (p.PuzzleVisits is { } n) p.PuzzleVisits = Math.Min(n + 1, PuzzleObelisks);
        Emit(new ObjectVisited(h.Id, o.Index, "obelisk:" + (PuzzlePiecesOpen(p) - before)));
    }

    // ------------------------------------------------------------------ Witch Hut

    /// <summary>
    /// The Witch Hut's skill, 00b00af0 (from the visit 00b02740 and the tooltip 00b017b0): r = 008e7840 over 0..11 on the
    /// hut's own stream (world vf 0x124(0xb) + 008e7860 over the object, so the same every time), skill = the table at
    /// 00f74318 = HERO_SKILL ids 1..12 (logistics … summoning magic; training is not in it); a Stronghold hero (vf 0x258
    /// = 8) gets 008754f0's counterpart: learning → barbarian learning, sorcery → voice, the four schools → their shatter
    /// skills. The hut's world id (+8) is taken as its map object index (as the trade guild's town id).
    /// </summary>
    public static readonly string[] WitchHutSkills =
    {
        "HERO_SKILL_LOGISTICS", "HERO_SKILL_WAR_MACHINES", "HERO_SKILL_LEARNING", "HERO_SKILL_LEADERSHIP", "HERO_SKILL_LUCK",
        "HERO_SKILL_OFFENCE", "HERO_SKILL_DEFENCE", "HERO_SKILL_SORCERY", "HERO_SKILL_DESTRUCTIVE_MAGIC", "HERO_SKILL_DARK_MAGIC",
        "HERO_SKILL_LIGHT_MAGIC", "HERO_SKILL_SUMMONING_MAGIC",
    };

    /// <summary>
    /// 008754f0: a Barbarian's counterpart of the hut's skill (3 → 0xb7, 8 → 0xbb, 9..12 → 0xbf / 0xc3 / 0xc7 / 0xcb). 00b00af0 asks
    /// the hero's vf 0x258 = 00b4c0f0 (IHero +0x88), the hero class — 8 = HERO_CLASS_BARBARIAN; vf 0x254 (+0x84) is the town type.
    /// </summary>
    public static string WitchHutSkillFor(string? heroClass, string skill) => heroClass != "HERO_CLASS_BARBARIAN" ? skill : skill switch
    {
        "HERO_SKILL_LEARNING" => "HERO_SKILL_BARBARIAN_LEARNING",
        "HERO_SKILL_SORCERY" => "HERO_SKILL_VOICE",
        "HERO_SKILL_DESTRUCTIVE_MAGIC" => "HERO_SKILL_SHATTER_DESTRUCTIVE_MAGIC",
        "HERO_SKILL_DARK_MAGIC" => "HERO_SKILL_SHATTER_DARK_MAGIC",
        "HERO_SKILL_LIGHT_MAGIC" => "HERO_SKILL_SHATTER_LIGHT_MAGIC",
        "HERO_SKILL_SUMMONING_MAGIC" => "HERO_SKILL_SHATTER_SUMMONING_MAGIC",
        _ => skill,
    };

    /// <summary>The skill a Witch Hut teaches, rolled once per hut on first visit.</summary>
    public string? WitchHutSkill(int hut) => S.Objects.TryGetValue(hut, out var os) ? os.SkillId : null;

    /// <summary>
    /// Witch Hut: teaches its skill, once per hero: a new skill at Basic if a skill slot is free, or one
    /// mastery level more of a known one (stock texts Text/Game/Buildings/WitchHut: Description,
    /// FirstVisit, Visited = "already known", NoLinesForSkill = no free slot). The player remembers the
    /// hut's skill after a visit that teaches it.
    /// The visit (00b02740 case 0x37, 00b04e0f..00b051bd): a hero who has been here (vf 0x1f4(hut)) gets result 3; else
    /// the refusal 00b4f760 (vf 0x1cc): 1 (a perk) ends the visit without a box, 2 (no free slot: vf 0x1b8,
    /// <see cref="FreeSkillSlots"/>) and 3 (at Expert) give
    /// results 2 / 3, 0 learns one level (vf 0x1c8, <see cref="LearnSkillLevel"/>: in place, with the on-learn effects) and marks the hero (vf 0x1f8) and the player (vf 0x100 = 004fdd50,
    /// the visited set +0xa8) — only then. Box (005a5d90 case 0x11): result 0 → messages[2] with the skill's name at the
    /// learned level (008755e0(skill, entry +0x18)), 2 → [4], 3 → [3] (their %s: the Basic name; the stock texts have none).
    /// </summary>
    void VisitWitchHut(HeroState h, PlayerState p, MapObject o, ObjState os)
    {
        if (os.SkillId == null)
        {
            os.SkillId = WitchHutSkills[ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, WorldId(o.Index)), 0, 0xb)];
        }
        string? skill = os.SkillId == null ? null : WitchHutSkillFor(h.Class, os.SkillId);
        var mastery = skill == null ? Mastery.None : h.MasteryOf(skill);
        string result;
        if (skill == null || h.VisitedOnce.Contains(o.Index) || mastery >= Mastery.Expert) result = "known";
        else if (mastery == Mastery.None && FreeSkillSlots(h) < 1) result = "full";
        else
        {
            h.VisitedOnce.Add(o.Index);
            p.VisitedObjects.Add(o.Index);
            LearnSkillLevel(h, skill, announceKind: 0);   // 00b050c8: NEW_SKILL / NEW_ABILITY, kind 0
            result = "learned";
        }
        Emit(new ObjectVisited(h.Id, o.Index, $"BUILDING_WITCH_HUT:{result}:{skill}"));
    }

    // ------------------------------------------------------------------ Tree of Knowledge

    /// <summary>
    /// A tree's price, 00b00a70 (from the visit 00b02740 at 00b054e8): r = 008e7840(1, 100) (EDX = 1 at 00b00a8b) on the
    /// tree's stream H(world seed, tree +8) (008e7860, the same every call): r ≤ 34 free (0), r &lt; 68 2000 gold (1, purse
    /// +0x18), else 10 gems (2, purse +0x14) — Text/Interface/TreeOfKnowledge desc_free / desc_gold / desc_gems. The
    /// tree's world id (+8) is taken as its map object index.
    /// </summary>
    public Resources TreeOfKnowledgePrice(int tree)
    {
        var os = S.Obj(tree);
        return os.Variant switch
        {
            1 => new Resources(0, 0, 0, 0, 0, 0, 2000),
            2 => new Resources(0, 0, 0, 0, 0, 10, 0),
            _ => new Resources(0, 0, 0, 0, 0, 0, 0),
        };
    }

    /// <summary>00b00a70's price kind for roll r (0..100): below 35 free, below 68 gold, else gems.</summary>
    public static int TreeOfKnowledgeVariant(int r) => r < 0x23 ? 0 : r < 0x44 ? 1 : 2;

    void VisitTreeOfKnowledge(HeroState h, MapObject o)
    {
        var os = S.Obj(o.Index);
        if (os.Variant < 0) os.Variant = TreeOfKnowledgeVariant(ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, WorldId(o.Index)), 1, 100));
        Emit(new ObjectVisited(h.Id, o.Index, h.VisitedOnce.Contains(o.Index) ? "BUILDING_TREE_OF_KNOWLEDGE:visited" : "BUILDING_TREE_OF_KNOWLEDGE"));
    }

    /// <summary>Pays the price and grants exactly the experience to the next level (FUN_00b4c6b0 difference), once per hero.</summary>
    string? DoUseTreeOfKnowledge(UseTreeOfKnowledgeCmd c)
    {
        var p = Current;
        var h = S.Hero(c.HeroId);
        var o = Map.Objects.ElementAtOrDefault(c.Tree);
        if (o == null || o.Shared.Type != "BUILDING_TREE_OF_KNOWLEDGE") return "not a tree of knowledge";
        if (h == null || !h.Alive || h.Owner != p.Index || !HeroAt(h, o)) return "hero must visit the tree";
        if (h.VisitedOnce.Contains(c.Tree)) return "already visited";
        int maxLevel = Map.HeroMaxLevel > 0 ? Map.HeroMaxLevel : 40;
        if (h.Level >= maxLevel) return "maximum level reached";
        if (S.Obj(c.Tree).Variant < 0) return "visit the tree first";
        var price = TreeOfKnowledgePrice(c.Tree);
        if (!p.Purse.CanAfford(price)) return "not enough resources";
        Give(p, Purse.Scale(price, -1));
        h.VisitedOnce.Add(c.Tree);
        long need = Core.Experience.For(h.Level + 1) - h.Experience;
        if (need > 0)
        {
            h.Experience += need;
            Emit(new ExperienceGained(h.Id, need, h.Experience));
        }
        LevelUp(h);
        return null;
    }
}
