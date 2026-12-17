using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

// Towns: building, recruiting, taverns, blacksmith, mage guild, armies.
public sealed partial class Adventure
{
    /// <summary>The hire price with one hero (exe 00b4ced0 is 500 × (heroes + 4), see <see cref="HireCost"/>).</summary>
    public const int HeroHireCost = 2500;
    public const int MaxHeroesPerPlayer = 8; // 0098de60: 8 (AUDIT_ADVENTURE "Hero limit")

    void VisitTown(HeroState h, TownState t)
    {
        if (t.Owner == h.Owner || Allied(t.Owner, h.Owner))
        {
            h.InTown = t.Object;
            // IAdvMapTown vf 0x14 = 00cd2680 (the hero put into the town): Stables 00cd2230, the guild 00cced80, the
            // Arcane Forge 00cd2310. No mana here: the refill is the hero's new day (00b50470, ResetHeroDay).
            TownStables(h, t);
            LearnFromGuild(h, t);
            UpgradeMicroArtifacts(h, t);
            Emit(new ObjectVisited(h.Id, t.Object, "town"));
            return;
        }
        var garrisonHero = S.Heroes.Find(x => x.Alive && x.InTown == t.Object && x.Garrisoned);
        if (Refused(h, garrisonHero?.Id ?? -1, t.Object)) return;
        var defenders = garrisonHero != null ? garrisonHero.Army.Live().ToList() : t.Garrison.Live().ToList();
        if (defenders.Count == 0 && garrisonHero == null)
        {
            CaptureTown(h, t);
            return;
        }
        StartBattle(h, garrisonHero?.Id ?? -1, t.Object, t.Pos, defenders.Select(s => s.Snapshot()).ToList(),
            siege: t.Level("TB_FORT") > 0);
    }

    void CaptureTown(HeroState h, TownState t, bool afterBattle = false)
    {
        var prev = t.Owner;
        if (prev != h.Owner) RumourCaptured(O(t.Object), h.Owner);
        LogTownOwner(prev, h.Owner);
        if (prev != h.Owner) JoinTownList(t);
        t.Owner = h.Owner;
        t.OwnedSinceDay = S.Day;
        h.InTown = t.Object;
        Emit(new ObjectCaptured(t.Object, h.Owner));
        // Conquering a town gives its 500 experience only through a battle: the battle experience's second +500 (exe
        // 00af34e4, BattleExperience). The town's hero visit 00cd1010 (flagged vtable 00e959c0 +0x3c) with no defenders
        // (the town army's vf 0xc0 false) and a visitor who is not an ally (00a85030) changes the owner at once
        // (004530e0, or the plain capture 004522a0) — no combat is made, and the experience routine 00af3430 is only
        // CCombat vf 0xf8 (its one reference is the vtable slot 00e79e34); 004530e0 / 004522a0 / 00451f90 give none.
        // CAdvMapFlagged::SetOwner (00cd1010 / 00cd5400 → 004530e0 → 00451f90): the new owner's 12 around the town.
        if (PlayerByIndex(h.Owner) is { } np) RevealCaptured(np, t.Pos);
        if (prev != h.Owner) ObjEventTownCaptured(prev, h.Owner);   // checker slot 12
    }

    /// <summary>
    /// FUN_00cced80: only with town ability 0x15 (Academy TB_SPECIAL_1, the Library), 0x20 (Fortress TB_SPECIAL_1),
    /// 0x27 (Stronghold TB_SPECIAL_1) or a mage guild (building 6) — hero vf 0xf0 = 00b4e640: circles 1..5 of the town's
    /// offer (town vf 0x24), each spell the hero can learn (vf 0xe4) is learned (vf 0xe8(spell, 0)); then hero vf 0x9c.
    /// </summary>
    void LearnFromGuild(HeroState h, TownState t)
    {
        bool special = t.Level("TB_SPECIAL_1") > 0 && t.Type is H5.Combat.Towns.Academy or H5.Combat.Towns.Fortress or H5.Combat.Towns.Stronghold;
        if (!special && t.Level("TB_MAGIC_GUILD") <= 0) return;
        // Every circle's offer (CTown vf 0x24 = FUN_00ccfab0: guild + Library, runes, warcries).
        for (int lvl = 1; lvl <= 5; lvl++)
            foreach (var sp in TownSpellsAt(t, lvl)) LearnSpell(h, sp, force: false);
        RechargeWands(h);
    }

    string? DoBuild(BuildCmd c)
    {
        var t = S.Town(c.TownObject);
        if (t == null || t.Owner != Current.Index) return "not your town";
        var p = Current;
        var why = BuildCheck(t, c.Building, p.Purse);
        if (why != BuildDenial.CanBuild) return BuildDenialText(why);
        int next = t.Level(c.Building) + 1;
        var def = Db.Building(t.Type, c.Building, next)!;
        if (c.Building == "TB_GRAIL") ConsumeTearOfAsha(t);
        Give(p, Purse.Scale(def.Cost, -1));
        int trainingBefore = TrainingPointsMax(t);
        TownSpellsOnBuild(t, c.Building, next - 1);
        NoteTavernChange(t, c.Building, next);
        t.Built[c.Building] = next;
        if (HasTradeGuild(t) && c.Building == "TB_SPECIAL_4") RollTradeGuild(t);   // 00cd4a40 at 00cd4d89: ability 0x1d
        TrainingPointsAfterBuild(t, trainingBefore);
        t.BuiltToday = true;
        t.BuildCounter = 0;   // 00cd4a40 at 00cd4e0f: a paid build (the command's arg 4 = not free, 0042fd40) clears CTown +0x80
        // A new dwelling's pool starts with its base creature's WeeklyGrowth (00cd4a40 at 00cd4e2c: when
        // FUN_00cd0710 creates the pool, creature +0xa8); no fort, horde or week bonuses.
        if (c.Building.StartsWith("TB_DWELLING_") && next == 1 && int.TryParse(c.Building[^1..], out var tier)
            && Db.Building(t.Type, c.Building, 1)?.Creature is { } dc && Core.Creatures.TryGetValue(dc, out var dcd))
            t.Available[tier - 1] += dcd.WeeklyGrowth;
        Emit(new BuildingBuilt(t.Object, c.Building, next));
        ObjEventBuilding(t.Owner, built: true);   // checker slot 13
        RumourBuilt(t, c.Building, next);
        StockArtifactMerchants();   // 00cd4a40 at 00cd4db7: a merchant town without a CBlackMarket gets one stocked
        BuildingEffectsOnHeroes(t, c.Building);
        return null;
    }

    /// <summary>
    /// FUN_00cd2390 (from 00cd4a40) for the town's heroes, by the building just built: the guild, ability 0x15 / 0x20
    /// / 0x27 (TB_SPECIAL_1 of an Academy / Fortress / Stronghold) → 00cced80 (learning); ability 3 (Haven TB_SPECIAL_4,
    /// the Stables) → 00cd2230; ability 0x16 (the Arcane Forge) → 00cd2310.
    /// </summary>
    void BuildingEffectsOnHeroes(TownState t, string building)
    {
        var heroes = S.Heroes.Where(h => h.Alive && h.InTown == t.Object).ToList();
        bool learn = building == "TB_MAGIC_GUILD"
            || (building == "TB_SPECIAL_1" && t.Type is H5.Combat.Towns.Academy or H5.Combat.Towns.Fortress or H5.Combat.Towns.Stronghold);
        foreach (var h in heroes)
        {
            if (learn) LearnFromGuild(h, t);
            if (building == StablesBuilding && t.Type == H5.Combat.Towns.Haven) TownStables(h, t);
            if (building == ArcaneForgeBuilding) UpgradeMicroArtifacts(h, t);
        }
    }

    public const string StablesBuilding = "TB_SPECIAL_4";

    /// <summary>Town ability 3 (table 00f7c998: Haven TB_SPECIAL_4, the Stables).</summary>
    public static bool HasTownStables(TownState t) => t.Type == H5.Combat.Towns.Haven && t.Level(StablesBuilding) >= 1;

    /// <summary>
    /// FUN_00cd2230: with ability 3 and the hero's stables flag (vf 0x210, +0x18c) clear: the flag is set (vf 0x214)
    /// and the movement points get VisitStablesMovementBonus (RPGStats +0x7c, vf 0x100(vf 0xf4 + bonus)), as the map's
    /// Stables (00b02740 case 0xf).
    /// </summary>
    void TownStables(HeroState h, TownState t)
    {
        if (!HasTownStables(t) || h.StablesThisWeek) return;
        h.StablesThisWeek = true;
        h.MovePoints += Db.Stats.Root.Element("adventure").Int("VisitStablesMovementBonus", 600);
    }

    /// <summary>Town state shown by the hero/town list marker (UI TownHeroPanel: BuildDone, BuildAllComplete, NothingBuild, BuildNoResources).</summary>
    public enum TownBuildState { BuiltToday, AllComplete, CanBuild, NoResources }

    /// <summary>
    /// The town's build state, town vf 0xa0 = FUN_00cd2ed0, read by the adventure HUD's town list (005ec30e: +0x4c
    /// BuildAllComplete = 2, +0x10 NothingBuild = 0, +0x14 BuildDone = 1, +0x50 BuildNoResources = 3) and the kingdom
    /// overview's town view (005b6887, same mapping). Every building's build check (vf 0xac, <see cref="BuildCheck"/>)
    /// against the owner's resources (player vf 0xd8): the first can_build (0) or build_thisturn (6) gives BuildDone
    /// when the town built today (vf 0x9c) else NothingBuild; else any no_money (5) gives BuildDone / BuildNoResources
    /// the same way; else BuildAllComplete (also when the town built today). Every other code (prereq, town points,
    /// capitol, grail, ...) counts as nothing left.
    /// </summary>
    public TownBuildState BuildState(TownState t)
    {
        var purse = PlayerByIndex(t.Owner)?.Purse;
        bool noMoney = false;
        foreach (var building in t.MaxLevel.Keys)
        {
            var why = BuildCheck(t, building, purse);
            if (why is BuildDenial.CanBuild or BuildDenial.BuiltThisTurn)
                return t.BuiltToday ? TownBuildState.BuiltToday : TownBuildState.CanBuild;
            if (why == BuildDenial.NoMoney) noMoney = true;
        }
        if (!noMoney) return TownBuildState.AllComplete;
        return t.BuiltToday ? TownBuildState.BuiltToday : TownBuildState.NoResources;
    }

    /// <summary>Creature offered by a town dwelling tier: variant 0 base, 1 upgrade, 2 alternative upgrade (TotE).</summary>
    public string? DwellingCreature(TownState t, int tier, int variant)
    {
        int lvl = t.Level($"TB_DWELLING_{tier}");
        if (lvl <= 0 || (variant > 0 && lvl < 2)) return null;
        var def = Db.Building(t.Type, $"TB_DWELLING_{tier}", variant == 0 ? 1 : 2);
        var creature = variant switch { 0 => def?.Creature, 1 => def?.Creature, 2 => def?.Creature2, _ => null };
        return creature != null && TownOffersCreature(t, creature) ? creature : null;
    }

    /// <summary>
    /// The dwelling filter FUN_00ccf130 (applied by 00cd46c0 to the +0x9c / +0xa0 creatures of every built dwelling
    /// level): a creature without a base creature (creature +0x100) is always offered; an upgrade must be in its base's
    /// Upgrades list (+0x104, position n = 1 or 2), must not be in the town's ForbiddenUpgrades (+0x30c, FUN_00cd7d40 =
    /// list contains), and its CreatureTier (+0x8c) must not be in ForbiddenBasicUpgradeTiers (+0x2e8) for n = 1 or in
    /// ForbiddenAlterUpgradeTiers (+0x2f4) for n = 2. NotUpgradeable (+0x300) is not read here.
    /// </summary>
    public bool TownOffersCreature(TownState t, string creature)
    {
        if (!Core.Creatures.TryGetValue(creature, out var cd)) return false;
        if (cd.BaseCreature.Length == 0 || cd.BaseCreature == "CREATURE_UNKNOWN") return true;
        if (!Core.Creatures.TryGetValue(cd.BaseCreature, out var baseDef)) return false;
        int n = baseDef.Upgrades.IndexOf(creature) + 1;
        if (n == 0) return false;
        if (Map.Objects.ElementAtOrDefault(t.Object)?.TownFilter is not { } f) return true;
        if (f.ForbiddenUpgrades.Contains(creature)) return false;
        if (n == 1 && f.ForbiddenBasicUpgradeTiers.Contains(cd.Tier)) return false;
        if (n == 2 && f.ForbiddenAlterUpgradeTiers.Contains(cd.Tier)) return false;
        return true;
    }

    /// <summary>The garrison hero of a town (town hero slot 1), if any.</summary>
    public HeroState? GarrisonHeroOf(TownState t) => S.Heroes.Find(h => h.Alive && h.InTown == t.Object && h.Garrisoned);

    /// <summary>
    /// The army a town's hire screen recruits into (0061af30: town hero slot 1's army when there is one, else the town
    /// army): the garrison hero's army, else the town garrison.
    /// </summary>
    public Stack?[] TownRecruitArmy(TownState t) => GarrisonHeroOf(t)?.Army ?? t.Garrison;

    /// <summary>
    /// "Hire all" (FUN_009a52a0, used by the hire screen's cost preview 006dcfe0 and by CHireAllCreaturesCmd 0042b870):
    /// dwellings from the highest tier down; per dwelling its creature variants (base, upgrade, alternative) or, when
    /// <paramref name="variants"/> gives a column (≥ 0) for the tier, only that variant; variants are tried from the last
    /// down while the dwelling's pool lasts. A creature the army does not hold yet takes one of the army's free slots
    /// (none left → skipped). With <paramref name="limitByMoney"/> each count is min(pool, floor(purse / cost)) (the
    /// exe truncates the float ratio of 009d0500) and the cost comes off a copy of the purse.
    /// </summary>
    public List<(int Tier, int Variant, string Creature, int Count)> HireAllPlan(TownState t, Purse purse, Stack?[] army, int[]? variants, bool limitByMoney = true)
    {
        var plan = new List<(int, int, string, int)>();
        var money = new Purse { R = (int[])purse.R.Clone() };
        int free = army.Count(s => s is not { Count: > 0 });
        for (int tier = 7; tier >= 1; tier--)
        {
            var cands = new List<int>();
            for (int v = 0; v < 3; v++) if (DwellingCreature(t, tier, v) != null) cands.Add(v);
            if (cands.Count == 0) continue;
            if (variants != null && variants.Length == 7 && variants[tier - 1] >= 0) cands.RemoveAll(v => v != variants[tier - 1]);
            int pool = t.Available[tier - 1];
            for (int i = cands.Count - 1; i >= 0 && pool > 0; i--)
            {
                var creature = DwellingCreature(t, tier, cands[i])!;
                if (!Core.Creatures.TryGetValue(creature, out var cd)) continue;
                bool newStack = !army.Any(s => s is { Count: > 0 } && s.Creature == creature) && !plan.Any(x => x.Item3 == creature);
                if (newStack && free <= 0) continue;
                int n = pool;
                if (limitByMoney) n = Math.Min(n, Affordable(money, cd.Cost));
                if (n <= 0) continue;
                plan.Add((tier, cands[i], creature, n));
                pool -= n;
                if (limitByMoney) money.Add(cd.Cost, -n);
                if (newStack) free--;
            }
        }
        return plan;
    }

    /// <summary>
    /// Hire all at a map dwelling: CHireAllCreaturesCmd (0042b870) over the screen's source list (source vfunc 0 — for a
    /// map dwelling its creature rows, one creature each), planned by the same FUN_009a52a0: rows from the last down, a
    /// creature the army does not hold takes a free slot (none left → skipped), count = min(pool, floor(purse / cost)),
    /// paid from a copy of the purse.
    /// </summary>
    public List<(int Row, string Creature, int Count)> DwellingHireAllPlan(int dwelling, Purse purse, Stack?[] army)
    {
        var plan = new List<(int, string, int)>();
        if (!S.Objects.TryGetValue(dwelling, out var os)) return plan;
        var list = O(dwelling).Shared.DwellingCreatures;
        var money = new Purse { R = (int[])purse.R.Clone() };
        int free = army.Count(s => s is not { Count: > 0 });
        for (int row = Math.Min(list.Count, os.Available.Length) - 1; row >= 0; row--)
        {
            var creature = list[row];
            if (os.Available[row] <= 0 || !Core.Creatures.TryGetValue(creature, out var cd)) continue;
            bool newStack = !army.Any(s => s is { Count: > 0 } && s.Creature == creature) && !plan.Any(x => x.Item2 == creature);
            if (newStack && free <= 0) continue;
            int n = Math.Min(os.Available[row], Affordable(money, cd.Cost));
            if (n <= 0) continue;
            plan.Add((row, creature, n));
            money.Add(cd.Cost, -n);
            if (newStack) free--;
        }
        return plan;
    }

    /// <summary>
    /// The hire screen rows of a map dwelling: the shared's creature slots the dwelling offers, in the shared's order.
    /// H5_Game.exe: the dwelling's list (+0x11c, filled by 009a6040 → 009a5fd0 with the offered creatures only) gives
    /// one row descriptor per entry (006df9a0 → 006de820); 006ddb60 hides every item_N and 006db6b0 shows the filled ones,
    /// so creatures left out of the list have no row.
    /// </summary>
    public List<int> DwellingRows(int dwelling)
    {
        var rows = new List<int>();
        var list = O(dwelling).Shared.DwellingCreatures;
        var off = S.Objects.TryGetValue(dwelling, out var os) ? os.DwellingOff : null;
        for (int i = 0; i < list.Count; i++)
            if (off == null || i >= off.Length || !off[i]) rows.Add(i);
        return rows;
    }

    /// <summary>The visiting hero of a map dwelling (the hire screen's recruit army), or null.</summary>
    public HeroState? DwellingVisitor(int dwelling, int player) =>
        S.Heroes.Find(h => h.Alive && h.Owner == player && O(dwelling).ActiveTiles.Contains(h.Pos));

    /// <summary>How many of a cost the purse pays for (FUN_009d0500: the smallest resource ratio, truncated).</summary>
    public static int Affordable(Purse purse, Resources cost)
    {
        int[] c = { cost.Wood, cost.Ore, cost.Mercury, cost.Crystal, cost.Sulfur, cost.Gem, cost.Gold };
        int n = int.MaxValue;
        for (int i = 0; i < 7; i++) if (c[i] != 0) n = Math.Min(n, Math.Max(0, purse[i]) / c[i]);
        return n == int.MaxValue ? int.MaxValue : n;
    }

    /// <summary>CHireAllCreaturesCmd (execute 0042b870): hires the <see cref="HireAllPlan"/> into the town's recruit army; fails when it is empty.</summary>
    string? DoHireAll(HireAllCmd c)
    {
        var p = Current;
        if (S.Town(c.TownObject) is not { } t) return HireAllAtDwelling(c);
        if (t.Owner != p.Index) return "not your town";
        var army = TownRecruitArmy(t);
        var plan = HireAllPlan(t, p.Purse, army, c.Variants);
        if (plan.Count == 0) return "nothing to hire";
        foreach (var (tier, _, creature, n) in plan)
        {
            var cost = Purse.Scale(Core.Creatures[creature].Cost, n);
            if (!p.Purse.CanAfford(cost) || t.Available[tier - 1] < n || !army.TryAdd(creature, n)) continue;
            t.Available[tier - 1] -= n;
            Give(p, Purse.Scale(cost, -1));
            Emit(new CreaturesRecruited(c.TownObject, creature, n));
            RumourCreaturesBought(p.Index, creature);
        }
        var gh = GarrisonHeroOf(t);
        Emit(new ArmyChanged(gh?.Id ?? -1, gh == null ? c.TownObject : -1));
        return null;
    }

    /// <summary>CHireAllCreaturesCmd at a map dwelling: the <see cref="DwellingHireAllPlan"/> into the visiting hero.</summary>
    string? HireAllAtDwelling(HireAllCmd c)
    {
        var p = Current;
        if (!S.Objects.TryGetValue(c.TownObject, out var os) || O(c.TownObject).Kind != ObjectKind.Dwelling) return "no such town or dwelling";
        if (os.Owner != p.Index) return "not your dwelling";
        if (DwellingVisitor(c.TownObject, p.Index) is not { } h) return "a hero must visit the dwelling";
        var plan = DwellingHireAllPlan(c.TownObject, p.Purse, h.Army);
        if (plan.Count == 0) return "nothing to hire";
        foreach (var (row, creature, n) in plan)
        {
            var cost = Purse.Scale(Core.Creatures[creature].Cost, n);
            if (!p.Purse.CanAfford(cost) || os.Available[row] < n || !h.Army.TryAdd(creature, n)) continue;
            os.Available[row] -= n;
            Give(p, Purse.Scale(cost, -1));
            Emit(new CreaturesRecruited(c.TownObject, creature, n));
            RumourCreaturesBought(p.Index, creature);
        }
        Emit(new ArmyChanged(h.Id, -1));
        return null;
    }

    string? DoRecruit(RecruitCmd c)
    {
        if (c.Count <= 0) return "invalid count";
        var p = Current;
        string? creature;
        int[] pool;
        int slot;
        Stack?[] target;
        HeroState? visitor = null;
        if (S.Town(c.TownObject) is { } t)
        {
            if (t.Owner != p.Index) return "not your town";
            creature = DwellingCreature(t, c.Tier, c.Variant);
            pool = t.Available;
            slot = c.Tier - 1;
            // The town hire screen (0061af30 → 006db170) hires into the town hero slot 1 (the garrison hero, town
            // vf 0x18(1) → hero vf 0x48) when there is one, else into the town's own army (town vf 0x2c, the garrison).
            visitor = GarrisonHeroOf(t);
            target = TownRecruitArmy(t);
            if (c.Hero >= 0)
            {
                // The AI purchase (00cde4c0 → 00cdd630 → 00cdd180): into the buyer hero's army.
                visitor = S.Hero(c.Hero);
                if (visitor is not { Alive: true } || visitor.Owner != p.Index || visitor.InTown != t.Object) return "hero not in the town";
                target = visitor.Army;
            }
        }
        else if (S.Objects.TryGetValue(c.TownObject, out var os) && O(c.TownObject).Kind == ObjectKind.Dwelling)
        {
            if (os.Owner != p.Index) return "not your dwelling";
            var list = O(c.TownObject).Shared.DwellingCreatures;
            slot = c.Tier - 1;
            if (slot < 0 || slot >= list.Count) return "invalid tier";
            creature = list[slot];
            pool = os.Available;
            visitor = S.Heroes.Find(h => h.Alive && h.Owner == p.Index && O(c.TownObject).ActiveTiles.Contains(h.Pos));
            if (visitor == null) return "a hero must visit the dwelling";
            target = visitor.Army;
        }
        else return "no such town or dwelling";

        if (creature == null || !Core.Creatures.TryGetValue(creature, out var cd)) return "creature not available";
        if (slot < 0 || slot >= pool.Length || pool[slot] < c.Count) return "not enough creatures";
        var cost = Purse.Scale(cd.Cost, c.Count);
        if (!p.Purse.CanAfford(cost)) return "not enough resources";
        var trial = target.Select(s => s == null ? null : new Stack(s.Creature, s.Count)).ToArray();
        if (!trial.TryAdd(creature, c.Count)) return "no free army slot";
        // CHireCreaturesCmd (004f4dd0): logger vf 0x1c with the count (004f4faa) before the stack is added.
        LogCreaturesGained(p.Index, c.Count);
        target.TryAdd(creature, c.Count);
        pool[slot] -= c.Count;
        Give(p, Purse.Scale(cost, -1));
        Emit(new CreaturesRecruited(c.TownObject, creature, c.Count));
        RumourCreaturesBought(p.Index, creature);
        Emit(new ArmyChanged(visitor?.Id ?? -1, visitor == null ? c.TownObject : -1));
        return null;
    }

    /// <summary>
    /// Town hiring status, exe 004f4570 (the town tavern's action button is enabled only at 0, 00636d20): 2 = no
    /// tavern (town vfunc 0x34(4) &lt; 1), 3 = gold below <see cref="HireCost"/> with the town, 4 = no free town hero
    /// slot (004f41b0, called with player vf 0x18c = a computer player: <see cref="HireTownSlot"/>), 5 = too many heroes.
    /// Status 1 (player vfunc 0x150 on the hero) is not modelled.
    /// </summary>
    public int TownHireStatus(PlayerState p, TownState t)
    {
        if (t.Level("TB_TAVERN") < 1) return 2;
        if (p.Purse[Purse.Gold] < HireCost(p, t)) return 3;
        if (HireTownSlot(p, t) < 0) return 4;
        if (S.Heroes.Count(h => h.Alive && h.Owner == p.Index) >= HiringHeroLimit(p)) return 5;
        return 0;
    }

    /// <summary>
    /// 004f41b0 (the town hero slot a hire takes): the visiting slot (town vf 0x18(0)) empty → 0; else, unless the player
    /// is a computer (player vf 0x18c) and the town is blocked for the AI (town vf 0x114, BlockTownGarrisonForAI), the
    /// garrison slot (vf 0x18(1)) empty → 1; else −1 (no free slot).
    /// </summary>
    public int HireTownSlot(PlayerState p, TownState t)
    {
        if (HeroAt(EntranceOf(t)) == null) return 0;
        if (!p.Human && t.AiGarrisonBlocked) return -1;
        return S.Heroes.Any(h => h.Alive && h.InTown == t.Object && h.Garrisoned) ? -1 : 1;
    }

    /// <summary>
    /// CHireHeroInTownCmd (ctor 00639060, vtable 00e1976c, execute 004f5310): owner check (player vf 0x2c = town
    /// vf 0xbc), the slot (<see cref="HireTownSlot"/>, the same test as 004f41b0, done first), the cost (00b4ced0,
    /// affordable 009d0500 ≥ 1), the status 004f4570 (flag 0) = 0, player vf 0x15c (pay, take the offer), then
    /// 004f4200(town, slot, force 1) puts the hero in: into the garrison slot the town's garrison army is merged into
    /// his (<see cref="MergeGarrisonForced"/>), then town vf 0x14(hero, slot, 1, …) seats him.
    /// </summary>
    string? DoHire(HireHeroCmd c)
    {
        var t = S.Town(c.TownObject);
        var p = Current;
        if (t == null || t.Owner != p.Index) return "not your town";
        if (t.Level("TB_TAVERN") <= 0) return "no tavern";
        // A town on no floor (AdvState.UnplacedTowns) hires like any: 004f4200 seats the hero (town vf 0x14 = 00cd2680:
        // the visiting slot +0x40 or the garrison slot +0x3c), and a visitor who is not on the map yet (world vf 0x100)
        // is put there by 008e3900 → 008e36c0 at the town's entrance (town vf 0xc4, EntranceOf) on that cell's floor,
        // with no test of the cell: C6M5's record towns put him at (1, 1018), outside the map (Reveal clips his sight).
        // The slot indexes the heroes this town's tavern shows (town hiring filter, exe FUN_00636a10).
        var offers = TownTavernOffers(p, t);
        if (c.TavernSlot < 0 || c.TavernSlot >= offers.Length || offers[c.TavernSlot] is not { } defId) return "no hero in that slot";
        if (S.Heroes.Count(h => h.Alive && h.Owner == p.Index) >= HiringHeroLimit(p)) return "too many heroes";
        var entrance = EntranceOf(t);
        int slot = HireTownSlot(p, t);
        if (slot < 0) return "no free town hero slot";
        int cost = HireCost(p, t);
        if (p.Purse[Purse.Gold] < cost) return "not enough gold";
        bool kept = S.Heroes.Any(x => !x.Alive && x.Retreat == 2 && x.DefId == defId);
        var h = HireHero(defId, p.Index, entrance, out bool returning);
        LogHiredArmy(h, kept);
        h.InTown = t.Object;
        if (slot == 1)
        {
            MergeGarrisonForced(h, t);
            h.Garrisoned = true;
        }
        h.MaxMovePoints = ComputeMaxMovePoints(h);
        h.MovePoints = h.MaxMovePoints;
        if (!returning) S.Heroes.Add(h);
        S.HeroPool.Remove(defId);
        ObjEventHeroJoined(h);   // 004fec50 → 004fea50: checker slot 2
        foreach (var other in S.Players) for (int i = 0; i < other.Tavern.Length; i++) if (other.Tavern[i] == defId) other.Tavern[i] = null;
        GiveOne(p, Purse.Gold, -cost);
        Emit(new HeroHired(h.Id, defId, t.Object));
        if (slot == 1) Emit(new ArmyChanged(h.Id, t.Object));
        LearnFromGuild(h, t);
        RevealAround(h);
        return null;
    }

    /// <summary>
    /// The exe's merge sort 009c8060 (pointer buffers ping-ponged through 00a3efe0, then copied back by 005051e0): for
    /// each stride w from the largest power of two below n down to 1, 00a3efe0(w, src, dst, n) first copies the last w
    /// entries when n &lt; 2w, then for every start j &lt; min(w, n − w) merges src[j], src[j+2w], … with src[j+w],
    /// src[j+3w], … into dst[j], dst[j+w], …, taking the first run's entry only when <paramref name="before"/>(first,
    /// second) holds (00a3f058: ECX = first, EDX = second) — so equal entries come second-run first.
    /// </summary>
    public static List<T> ExeMergeSort<T>(IReadOnlyList<T> items, Func<T, T, bool> before)
    {
        int n = items.Count;
        var src = items.ToArray();
        if (n <= 1) return src.ToList();
        var dst = new T[n];
        int w = 0x40000000;
        while (w >= n) w >>= 1;
        for (; w > 0; w >>= 1)
        {
            if (n < 2 * w) Array.Copy(src, n - w, dst, n - w, w);
            int runs = Math.Min(w, n - w);
            for (int j = 0; j < runs; j++)
            {
                int i1 = j, i2 = j + w, o = j;
                while (i1 < n && i2 < n)
                {
                    if (before(src[i1], src[i2])) { dst[o] = src[i1]; i1 += 2 * w; }
                    else { dst[o] = src[i2]; i2 += 2 * w; }
                    o += w;
                }
                for (; i1 < n; i1 += 2 * w, o += w) dst[o] = src[i1];
                for (; i2 < n; i2 += 2 * w, o += w) dst[o] = src[i2];
            }
            (src, dst) = (dst, src);
        }
        return src.ToList();
    }

    /// <summary>
    /// 004f4200 with the garrison slot and force set: the town's garrison (town vf 0x2c) fits the hero's army (0045add0)
    /// → moved; else his duplicate stacks are combined (0045a900) and tested again; still not → 0045af10 drops garrison
    /// stacks: their stack values (004e9b90 with the hero, hero vf 0x22c) sorted highest first (009c8060 with 0045a0c0,
    /// a &gt; b), stacks whose creature the hero has are taken off the list (they join for free), the first n of the rest
    /// are kept (n = his free slots) and the others removed from the garrison; then 0045a2c0 moves every garrison
    /// stack into him. The sort is the exe's strided merge sort (<see cref="ExeMergeSort{T}"/>), not stable.
    /// </summary>
    void MergeGarrisonForced(HeroState h, TownState t)
    {
        if (!GarrisonFits(h.Army, t.Garrison))
        {
            CombineDuplicateStacks(h);
            if (!GarrisonFits(h.Army, t.Garrison))
            {
                var has = new HashSet<string>(h.Army.Live().Select(s => s.Creature));
                int free = h.Army.Count(s => s is not { Count: > 0 });
                var order = ExeMergeSort(Enumerable.Range(0, t.Garrison.Length)
                    .Where(i => t.Garrison[i] is { Count: > 0 })
                    .Select(i => (Slot: i, Value: (double)AI.OriginalAdventureAI.StackValue(this, AiStats, t.Garrison[i]!, h)))
                    .ToList(), (a, b) => b.Value < a.Value);   // 0045a0c0
                foreach (var (slot, _) in order)
                {
                    if (has.Contains(t.Garrison[slot]!.Creature)) continue;
                    if (free > 0) { free--; continue; }
                    t.Garrison[slot] = null;
                }
            }
        }
        MoveGarrisonIntoHero(h, t.Garrison);
    }

    /// <summary>
    /// The hero a tavern offer would become when hired (as <see cref="DoHire"/> builds it, not added to the game). Uses the
    /// game's random stream for the starting army: call it on a copy of the game (the AI's hire score does). A hero that
    /// fled or surrendered is that same hero (<see cref="HireHero"/>; it is revived in the copy).
    /// </summary>
    public HeroState TavernHeroPreview(string defId, int owner, Tile pos)
    {
        var h = HireHero(defId, owner, pos, out _);
        h.MaxMovePoints = ComputeMaxMovePoints(h);
        h.MovePoints = h.MaxMovePoints;
        return h;
    }

    string? DoDismiss(DismissHeroCmd c)
    {
        var h = S.Hero(c.HeroId);
        if (h == null || h.Owner != Current.Index) return "not your hero";
        if (!CanDismiss(h)) return "the hero cannot be dismissed";
        DismissHero(h);
        return null;
    }

    /// <summary>
    /// The hero screen's dismiss (006c11a0: question box DismissHeader / DismissWarning, answer 0xb92c1301 → 006d0dea):
    /// CRemoveObjectCmd (00434bf0, execute 0042d080) for the hero's map object (world vf 0x100). Its hero branch takes
    /// him out of a town's visiting / garrison slot (town vf 0x14), then the owner's hero death 004fe5b0 (player vf
    /// 0x148(hero, no killer)) and the world's removal (vf 0xf0). 004fe5b0: a hero in the pool's return set (vf 0x48,
    /// <see cref="AdvState.TavernReturnAfterDeath"/>) goes the flight path instead (vf 0x140 = 004fe770, as
    /// <see cref="RetreatHero"/>); else the Grail he carries is taken off (vf 0x78(0x35) / vf 0x90, checker slot 18),
    /// hero vf 0x1d4 = 00b4bf50 runs his flee handler (vf 0x1d8 = 00b52e00: the one-creature army of
    /// <see cref="GiveStartingArmy"/>, the surrender flag cleared) and clears the hold flag, 004fe000 takes him off the
    /// player, and — not in the player's list — the pool takes the SAME hero object back (vf 0x24(hero, 1, 1) =
    /// 00ce7df0). So he keeps level, skills, spells and artifacts (nothing in the path takes them, the Grail aside) and
    /// a later hire brings him back with that one creature (<see cref="HireHero"/>, <see cref="PlaceTavernHero"/>).
    /// </summary>
    void DismissHero(HeroState h)
    {
        if (S.TavernReturnAfterDeath.Contains(h.DefId)) { RetreatHero(h, surrender: false, new List<ArmySlot>(), null); return; }
        HeroDeath(h, "dismissed");
    }

    /// <summary>
    /// The owner's hero death 004fe5b0 (player vf 0x148), past its return-set test: from a dismiss (no killer) and from a
    /// battle lost (CFinishCombat 00af64b0 case 1: the army emptied (vf 0x48 → 0045a590), then world vf 0xf4(hero,
    /// winner), after the loot 00af60c0 when the winner is a hero). The Grail still carried is taken off (vf 0x78(0x35) →
    /// 00ca6c40, vf 0x90; checker slot 18), hero vf 0x1d4 = 00b4bf50 runs the flee handler (vf 0x1d8 = 00b52e00: the
    /// one-creature army of <see cref="GiveStartingArmy"/>(full: false), the surrender flag cleared) and clears the hold
    /// flag, 004fe000 takes him off the player, and a hero not in the player's list (+0x30..+0x34, 004bd970) goes back
    /// to the pool as the SAME object (vf 0x24(hero, 1, 1) = 00ce7df0): level, experience, skills, spells and the
    /// artifacts left on him come back with a rehire (<see cref="HireHero"/>) or a tavern draw (<see cref="PlaceTavernHero"/>).
    /// </summary>
    void HeroDeath(HeroState h, string reason, HeroState? killer = null)
    {
        if (BagRemove(h, GrailArtifact) || h.Artifacts.Remove(GrailArtifact)) ObjEventGrailLost(h);
        NoticeLeavingHero(h);   // 0x004fe718
        GiveStartingArmy(h, full: false);
        h.TavernHold = false;
        h.InTown = -1;
        h.Garrisoned = false;
        // Retreat marks the object kept for a rehire (fled, surrendered, dismissed or dead).
        h.Retreat = 1;
        RemoveHero(h, reason, toPool: !InReserve(h), killer);
    }

    /// <summary>
    /// The dismiss rule of <see cref="DoDismiss"/>, the hero screen's (006c5380 at 006c5c80): the heroes pool (world vf
    /// 0x74) knows the hero (vf 0x3c = 00ce7890, its list +0x48: <see cref="InPoolList"/>). No last-hero or town test (was:
    /// not the owner's last hero while he had no town, an invented rule).
    /// </summary>
    public bool CanDismiss(HeroState h) => h.Alive && InPoolList(h.DefId);

    /// <summary>
    /// The army a creature info screen shows a stack of (a hero's, else a town garrison's) and whether its dismiss rule
    /// passes: army vf 0x18 — a hero (CHero's IArmy, 00b4d830) only while it holds two or more stacks with creatures
    /// (0045a320), a town garrison (CAdvMapTown, 00458480) always.
    /// </summary>
    public bool CanDismissCreature(int hero, int town, int slot) => CanDismissCreature(S, hero, town, slot);

    /// <inheritdoc cref="CanDismissCreature(int, int, int)"/>
    public static bool CanDismissCreature(AdvState s, int hero, int town, int slot)
    {
        var army = hero >= 0 ? s.Hero(hero)?.Army : town >= 0 ? s.Town(town)?.Garrison : null;
        if (army == null || slot < 0 || slot >= army.Length || army[slot] is not { Count: > 0 }) return false;
        return hero < 0 || army.StackCount() >= 2;
    }

    /// <summary>
    /// CDismissCreatureCmd 00427c40: a valid stack in a valid army; a hero's army holding fewer than two stacks
    /// (0045a320) refuses; else army vf 0x14 (hero 00b4d7f0 / town 00cd0250: the stack's index, then vf 0x10(index, 0))
    /// empties the slot. The exe command checks no owner; ours lets only the army's owner send it.
    /// </summary>
    string? DoDismissCreature(DismissCreatureCmd c)
    {
        var army = c.Hero >= 0 ? (S.Hero(c.Hero) is { Alive: true } h && h.Owner == Current.Index ? h.Army : null)
            : c.Town != -1 && S.Town(c.Town) is { } t && t.Owner == Current.Index ? t.Garrison : null;
        if (army == null) return "not your army";
        if (!CanDismissCreature(c.Hero, c.Town, c.Slot)) return "a hero cannot be left without troops";
        army[c.Slot] = null;
        Emit(new ArmyChanged(c.Hero, c.Hero >= 0 ? -1 : c.Town));
        return null;
    }

    /// <summary>
    /// A hero leaves the game (a death goes through <see cref="HeroDeath"/> first). A death (004fe5b0) returns him to the pool (pool vf 0x24(hero, 1, 1)) only when he is
    /// not in his player's reserve list (<paramref name="toPool"/>).
    /// </summary>
    void RemoveHero(HeroState h, string reason, bool toPool = true, HeroState? killer = null)
    {
        // A hero's death (004fe5b0, player vf 0x148; flight 004fe770 and surrender 004fe890 do not): a Grail still carried
        // (hero vf 0x78(0x35) → 00ca6c40) is taken off (vf 0x90) and checker slot 18 checks the player's BUILD_GRAAL with
        // the hero. A hero beaten by a hero lost it already with the loot (00af60c0), so nothing is checked then.
        if (reason is "defeated" or "army destroyed" && (BagRemove(h, GrailArtifact) || h.Artifacts.Remove(GrailArtifact)))
            ObjEventGrailLost(h);
        RemoveHeroShip(h);   // world vf 0xf0 = 00994040
        h.Alive = false;
        if (toPool && h.DefId.Length > 0 && !S.HeroPool.Contains(h.DefId)) S.HeroPool.Add(h.DefId);
        // 004fe000 tells the owner's script sink (vf 0xc, PLAYER_REMOVE_HERO) the hero and the killer.
        Emit(new HeroRemoved(h.Id, reason, killer?.Id ?? -1));
        ObjEventHeroLost(h.Owner);   // checker slot 3
    }

    /// <summary>
    /// Blacksmith price (town vfunc 0xec = FUN_00cceae0, listed by FUN_00cd3f50 for ballista, first aid tent, ammo cart
    /// in that order): the machine's gold cost when it is native to the town (FUN_00ccea20: the town specialisation
    /// TOWN_BONUS_BALLISTA / _FIRST_AID_TENT / _AMMO_CART names it, or TownTypesInfo NativeWarMachine), else ×3.
    /// Only gold is charged (CBuyWarMachineCmd carries a gold amount, execute 004f4d10).
    /// </summary>
    public int WarMachinePrice(TownState t, string machine)
    {
        int gold = Core.WarMachines.TryGetValue(machine, out var wm) ? wm.Cost.Gold : 0;
        bool native = (machine, SpecializationBonus(t)) switch
        {
            ("WAR_MACHINE_BALLISTA", "TOWN_BONUS_BALLISTA") => true,
            ("WAR_MACHINE_AMMO_CART", "TOWN_BONUS_AMMO_CART") => true,
            ("WAR_MACHINE_FIRST_AID_TENT", "TOWN_BONUS_FIRST_AID_TENT") => true,
            _ => Db.NativeWarMachine.GetValueOrDefault(t.Type) == machine,
        };
        return native ? gold : gold * 3;
    }

    /// <summary>Blacksmith: buy a war machine the hero lacks for <see cref="WarMachinePrice"/>.</summary>
    string? DoBuyWarMachine(BuyWarMachineCmd c)
    {
        var t = S.Town(c.TownObject);
        var h = S.Hero(c.HeroId);
        var p = Current;
        if (t == null || t.Owner != p.Index || h == null || h.Owner != p.Index || h.InTown != t.Object) return "hero must be in your town";
        if (t.Level("TB_BLACKSMITH") <= 0) return "no blacksmith";
        if (!Core.WarMachines.TryGetValue(c.Machine, out var wm)) return "unknown war machine";
        bool owned = c.Machine switch
        {
            "WAR_MACHINE_BALLISTA" => h.Ballista,
            "WAR_MACHINE_FIRST_AID_TENT" => h.FirstAidTent,
            "WAR_MACHINE_AMMO_CART" => h.AmmoCart,
            _ => true,
        };
        if (owned) return "already owned";
        var cost = new Resources(0, 0, 0, 0, 0, 0, WarMachinePrice(t, c.Machine));
        if (!p.Purse.CanAfford(cost)) return "not enough resources";
        Give(p, Purse.Scale(cost, -1));
        switch (c.Machine)
        {
            case "WAR_MACHINE_BALLISTA": h.Ballista = true; break;
            case "WAR_MACHINE_FIRST_AID_TENT": h.FirstAidTent = true; break;
            case "WAR_MACHINE_AMMO_CART": h.AmmoCart = true; break;
        }
        Emit(new ArmyChanged(h.Id, -1));
        return null;
    }

    /// <summary>Moves or splits creatures between two armies that are at the same place.</summary>
    string? DoTransfer(TransferStackCmd c)
    {
        Stack?[]? Army(int hero, int town, int caravan, out Tile? where)
        {
            where = null;
            if (caravan >= 0) { if (Caravan(caravan) is { } car && car.Owner == Current.Index) { where = car.Pos; return car.Army; } return null; }
            if (hero >= 0 && S.Hero(hero) is { } h && ExchangeHero(h)) { where = h.Pos; return h.Army; }
            if (town >= 0 && S.Town(town) is { } t && t.Owner == Current.Index) { where = EntranceOf(t); return t.Garrison; }
            return BuildingArmy(town, out where);
        }
        var from = Army(c.FromHero, c.FromTown, c.FromCaravan, out var wFrom);
        var to = Army(c.ToHero, c.ToTown, c.ToCaravan, out var wTo);
        if (from == null || to == null || !OwnSide(c.FromHero) && !OwnSide(c.ToHero)) return "invalid armies";
        if (wFrom is { } a && wTo is { } b && Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) > 1) return "armies are not together";
        if (c.FromSlot is < 0 or >= State.Army.Slots || c.ToSlot is < 0 or >= State.Army.Slots) return "invalid slot";
        var src = from[c.FromSlot];
        if (c.Count == 0) return null;   // CSplitStackCmd / CTransferCreaturesCmd (00432160 / 0042ae70): moving 0 succeeds, no change
        if (src is not { Count: > 0 } || c.Count < 0 || c.Count > src.Count) return "invalid count";
        var dst = to[c.ToSlot];
        if (dst is { Count: > 0 } && dst.Creature != src.Creature) return "slot holds other creatures";
        // The allied notice (00431ab0): CSplitStackCmd always, the merge (CJoinCreaturesCmd) onto a stack; not a plain
        // CTransferCreaturesCmd into an empty slot.
        bool notice = c.Split || dst is { Count: > 0 };
        string creature = src.Creature;
        // A hero must keep at least one stack.
        if (ReferenceEquals(from, to) == false && c.FromHero >= 0 && c.Count == src.Count && from.StackCount() == 1) return "a hero cannot be left without troops";
        // Stack objects (Stack.Id): a stack already in the target slot takes the creatures and stays (004bcad0 /
        // 004ba8f0); into an empty slot goes a new object (CSplitStackCmd 00432160 → 004bd4d0, a part split off by
        // CTransferCreaturesCmd 0042ae70 → 004bd580) or, for a whole stack moved by CTransferCreaturesCmd, the stack itself.
        if (dst is not { Count: > 0 } && c.Count == src.Count && !c.Split)
        {
            from[c.FromSlot] = null;
            to[c.ToSlot] = src;
        }
        else
        {
            if (dst is { Count: > 0 }) dst.Count += c.Count; else to[c.ToSlot] = new Stack(src.Creature, c.Count);
            // A whole stack takes its creature artifact along (FUN_00cdd180 / FUN_004bcad0); a split leaves it on the source.
            if (c.Count == src.Count) MergeMicroArtifact(src, to[c.ToSlot]!, S.Hero(c.FromHero), S.Hero(c.ToHero));
            src.Count -= c.Count;
            if (src.Count == 0) from[c.FromSlot] = null;
        }
        Emit(new ArmyChanged(c.FromHero, c.FromTown));
        Emit(new ArmyChanged(c.ToHero, c.ToTown));
        if (notice) TeamCreatures(c.FromHero, c.ToHero, creature, c.Count);
        // An emptied caravan stays until the caravan walker's empty test (00995f40: vf 0x2c → world vf 0xec).
        foreach (int id in new[] { c.FromCaravan, c.ToCaravan })
            if (Caravan(id) is { } car) Emit(new CaravanChanged(car.Id));
        return null;
    }
}
