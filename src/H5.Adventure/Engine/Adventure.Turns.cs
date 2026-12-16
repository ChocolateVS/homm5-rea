using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Adventure.Engine;

public sealed partial class Adventure
{
    string? DoEndTurn()
    {
        if (S.Heroes.Any(h => h.Owner == Current.Index && h.Alive && h.PendingLevelUps.Count > 0))
            return "a hero has a pending level-up";
        if (TurnOrder != null)
        {
            int next = TurnOrder(S.CurrentPlayer);
            if (next < 0) { if (TurnOrder(-1) is >= 0 and var first) ReleaseTavernHolds(S.Players[first]); NewDay(); next = TurnOrder(-1); }
            if (next >= 0) S.CurrentPlayer = next;
            ReleaseTavernHolds(Current);
            CaravansTurn(Current.Index);   // 00998060 → 00995f40: the caravans of the player getting the turn
            S.TurnPasses++;                // 00998060 at 009984b8: world +0x12c
            if (!S.Finished) EmitTurnStarted();
            return null;
        }
        // Next living player; wrapping around starts a new day.
        int idx = S.CurrentPlayer;
        do
        {
            idx++;
            if (idx >= S.Players.Count)
            {
                idx = 0;
                // 00998060 clears the holds of the player getting the turn before the new day (009949d0) runs.
                if (S.Players.FirstOrDefault(GetsTurn) is { } first) ReleaseTavernHolds(first);
                NewDay();
            }
        } while (!GetsTurn(S.Players[idx]) && S.Players.Any(GetsTurn));   // exe FUN_0098e410 (Adventure.AiDirectives.cs)
        S.CurrentPlayer = idx;
        ReleaseTavernHolds(Current);
        CaravansTurn(Current.Index);       // 00998060 → 00995f40: the caravans of the player getting the turn
        S.TurnPasses++;                    // 00998060 at 009984b8: world +0x12c
        if (!S.Finished) EmitTurnStarted();
        return null;
    }

    /// <summary>
    /// GiveTurnToNextPlayers (00998060): for each player getting the turn, the heroes in his two tavern slots (player vf
    /// 0x14c(0 / 1)) lose the hold flag (vf 0x1e4 = 00b4bf80).
    /// </summary>
    void ReleaseTavernHolds(PlayerState p)
    {
        foreach (var id in p.Tavern)
            if (id != null) foreach (var x in S.Heroes.Where(x => x.DefId == id && !x.Alive)) x.TavernHold = false;
    }

    /// <summary>Hero vf 0x1e0 of a slot's hero: only a hero that retreated is an object with the flag; a pool hero's is clear.</summary>
    bool TavernSlotHeld(string? id) => id != null && S.Heroes.Any(x => x.DefId == id && !x.Alive && x.Retreat != 0 && x.TavernHold);

    /// <summary>MakeHeroReturnToTavernAfterDeath -> pool vf 0x44 = 00ce7d20(name, a, b): the return set holds the name iff a, the keep set iff a and b.</summary>
    public void ScriptTavernReturnAfterDeath(string name, bool a, bool b)
    {
        if (a) S.TavernReturnAfterDeath.Add(name); else S.TavernReturnAfterDeath.Remove(name);
        if (a && b) S.TavernKeepAfterDeath.Add(name); else S.TavernKeepAfterDeath.Remove(name);
    }

    void NewDay()
    {
        S.Day++;
        bool newWeek = S.DayOfWeek == 1;
        Emit(new DayStarted(S.Day));
        MoonNewDay(newWeek, out bool boughtMidWeek);
        // 009949d0: a week bought at a Tower of Astrologer that takes effect on days 2..7 runs the towns' weekly
        // update with full = false (00994a5c → 00993bf0(0) → IAdvMapWeeklyUpdate vf 4 = 00cd27b0): pool reduction and
        // the moon part only.
        // 00993bf0 ends with the creature-week spawn 009919a0 (both calls).
        if (boughtMidWeek) { TownWeeklyGrowth(full: false); MapDwellingWeeklyGrowth(full: false); CreatureWeekSpawns(); }
        if (newWeek)
        {
            WeeklyGrowthAll();
            CreatureWeekSpawns();
            RefillTavernsWeekly();
            if (S.WeekOfMonth == 1) { RestockArtifactMerchantsMonthly(); StockSpellShops(); }
            // 00993cd0 after the growth: IAdvMapWeeklyUpdate vf 0 = FUN_00cd2b90 per town (extras, the Trade Guild's
            // next resource, training points).
            foreach (var t in S.Towns) TownWeeklyUpdate(t);
        }
        RefillTavernsDaily();
        foreach (var t in S.Towns) { t.BuiltToday = false; TickBuildCounter(t); }
        foreach (var p in S.Players.Where(p => p.Alive)) DailyIncome(p);
        foreach (var h in S.Heroes.Where(h => h.Alive)) ResetHeroDay(h, newWeek);
        ObjEventNewDay();   // 009949d0 ends with the objectives checker's slot 0 (world +0xd8 vf 0x14 → vf 0)
    }

    /// <summary>
    /// Optional: adjusts a mine's daily yield (object index, owner, resource kind, amount) → amount.
    /// Used by multiplayer Ghost Mode (haunted mines).
    /// </summary>
    public Func<int, int, int, int, int>? MineIncomeHook { get; set; }

    /// <summary>
    /// Optional: Ghost Mode's soulstone pick-up (00a82c40 type 0xc → 00a82570: player, the visiting hero's tile) → true when
    /// a ghost was added (the stone is removed); false leaves it. Without it a soulstone kept by Ghost Mode gives nothing.
    /// </summary>
    public Func<int, Tile, bool>? SoulstoneHook { get; set; }

    /// <summary>Daily gold of a town's hall (Town Info "Income").</summary>
    public static int TownGoldIncome(TownState t) => t.Level("TB_TOWN_HALL") switch { 1 => 500, 2 => 1000, 3 => 2000, >= 4 => 4000, _ => 0 };

    /// <summary>The daily income the player can expect (Kingdom Overview): as paid, minus the Dwarven Warren's and the Horn of Plenty's random resource.</summary>
    public Purse ExpectedIncome(PlayerState p) => Income(p, display: true);

    /// <summary>The expected income per source (<see cref="IncomeSources"/>, the resource tooltip's record), built by the
    /// same pass as <see cref="ExpectedIncome"/>.</summary>
    public IncomeSources ExpectedIncomeSources(PlayerState p)
    {
        var src = new IncomeSources();
        Income(p, display: true, src);
        return src;
    }

    /// <summary>
    /// The new day's payment (world new day 009949d0): the income is rebuilt by 0098ef10 after the moon roll, then
    /// every player's purse (vf 0xd8) gains the stored income (vf 0xe8, CPlayer +0x58).
    /// </summary>
    void DailyIncome(PlayerState p)
    {
        var inc = Income(p, display: false);
        if (inc.R.Any(v => v != 0))
        {
            for (int i = 0; i < 7; i++) p.Purse[i] += inc[i];
            LogPurseChange(p, inc.R);   // 009949d0 → vf 0xdc
            Emit(new ResourcesChanged(p.Index, inc.R, (int[])p.Purse.R.Clone()));
        }
    }

    /// <summary>
    /// 0098ef10: the player's income = Σ hero income (player vf 0xc0 heroes, hero vf 0x14c = 00b4e100, not halved) +
    /// Σ flagged-object income (IAdvMapFlagged slot 0x18: town 00cd43f0, mine 00b08b20, abandoned mine 008b54a0,
    /// Dwarven Warren 00457940), each object's purse halved component-wise in WEEK_OF_FESTIVALS (00bcd9a0 → 009d0e90(2)
    /// → 009d0e00, integer division); negative parts are clamped to 0 (009d0770). The moon factors are applied
    /// per part inside each income function (<see cref="MoonFactor"/>).
    /// </summary>
    Purse Income(PlayerState p, bool display, IncomeSources? src = null)
    {
        var inc = new Purse();
        string week = S.MoonWeek ?? "";
        void AddObject(Purse part)
        {
            for (int i = 0; i < 7; i++)
            {
                int v = MoonFactor(i, part[i], week);
                if (week == "WEEK_OF_FESTIVALS") v /= 2;
                inc[i] += v;
            }
        }
        void Rec(Purse? set, Purse part) { if (set != null) for (int i = 0; i < 7; i++) set[i] += MoonFactor(i, part[i], week); }
        foreach (var t in S.Towns.Where(t => t.Owner == p.Index)) AddObject(TownIncome(t, src));
        // Read without copying (the AI values a player in its simulations, where the object states are copy-on-write);
        // the warren's draw below writes through the indexer.
        foreach (var (idx, os) in S.Objects.ReadOnly)
        {
            if (os.Owner != p.Index || os.Removed) continue;
            var o = O(idx);
            switch (o.Kind)
            {
                case ObjectKind.Mine:
                {
                    // 00b08b20: SAdvMapMineShared +0xec 1 mercury 1, 2 crystal 1, 3 gems 1, 4 gold 1000, 5 ore 2,
                    // 6 wood 2, 7 sulfur 1 (jump table 00b08d18).
                    var (kind, amount) = MineYield(o.Shared.Type);
                    if (kind >= 0 && MineIncomeHook != null && !display) amount = MineIncomeHook(idx, p.Index, kind, amount);
                    if (kind < 0) break;
                    var part = new Purse();
                    part[kind] = amount;
                    AddObject(part);
                    Rec(o.Kind == ObjectKind.Mine ? src?.Mines : src?.AbandonedMines, part);
                    break;
                }
                case ObjectKind.AbandonedMine:
                {
                    // 008b54a0: the resource at +0x50 of the flagged part: 2 mercury 1, 3 crystal 1, 4 sulfur 1, 5 gems 1,
                    // 6 gold 1000 (jump table 008b55e4); none otherwise.
                    var (kind, amount) = AbandonedMineYield(os.ResourceKind);
                    if (kind < 0) break;
                    var part = new Purse();
                    part[kind] = amount;
                    AddObject(part);
                    Rec(o.Kind == ObjectKind.Mine ? src?.Mines : src?.AbandonedMines, part);
                    break;
                }
                case ObjectKind.DwarvenWarren:
                {
                    // 00457940: one unit of the resource held at +0x60 of the flagged part (1..5: ore, mercury,
                    // crystal, sulfur, gems; 7 = none), moon factors by 00bcdaa0. 00457830 draws it 008e7840 over
                    // [1, 5] while the warren has an owner (7 otherwise).
                    if (display) break;
                    var part = new Purse();
                    // The drawn resource is kept (+0x60) for the tooltip (00457a30). 0045785f..0045788c: 008e7840(1, 5)
                    // on H(world seed, day counter (world vf 0xa8), warren +8) (008e7930; +8 = IAdvMapDailyUpdate −0x110),
                    // the warren's world id taken as its map object index.
                    var ws = S.Objects[idx];
                    ws.ResourceKind = ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, S.Day - 1, WorldId(o.Index)), 1, 5);
                    part[ws.ResourceKind] = 1;
                    AddObject(part);
                    Rec(src?.DwarvenWarrens, part);
                    break;
                }
            }
        }
        foreach (var h in S.Heroes.Where(h => h.Alive && h.Owner == p.Index))
        {
            var hi = HeroIncome(h, display, src);
            for (int i = 0; i < 7; i++) inc[i] += hi[i];
        }
        for (int i = 0; i < 7; i++) if (inc[i] < 0) inc[i] = 0;
        return inc;
    }

    /// <summary>
    /// The moon week factor of one income part: 00bcda40 gold (0x3a WEEK_OF_GOLD ×2), 00bcda60 / 00bcda80 wood / ore
    /// (0x3c WEEK_OF_HARVEST ×2), 00bcd9c0 / 00bcd9e0 crystal / gems (0x38 WEEK_OF_JEWELS ×2), 00bcda20 / 00bcda00
    /// mercury / sulfur (0x39 WEEK_OF_ALCHEMY ×2), 00bcdaa0 all of them; every one ×3 in 0x37 WEEK_OF_CONJUNCTION.
    /// </summary>
    public static int MoonFactor(int resource, int amount, string? week)
    {
        if (week == "WEEK_OF_CONJUNCTION") return amount * 3;
        string doubled = resource switch
        {
            Purse.Gold => "WEEK_OF_GOLD",
            Purse.Wood or Purse.Ore => "WEEK_OF_HARVEST",
            Purse.Crystal or Purse.Gem => "WEEK_OF_JEWELS",
            _ => "WEEK_OF_ALCHEMY",
        };
        return week == doubled ? amount * 2 : amount;
    }

    /// <summary>
    /// A hero's daily income, CHero 00b4e100 (hero vf 0x14c): HERO_SPEC_SUZERAIN (spec 1, hero +0x8c via vf 0x190)
    /// 250 gold; Estates (skill 0x1d) 250 gold, ×2 with the Crown of Leadership (vf 0x310); per worn
    /// ENDLESS_SACK_OF_GOLD (artifact 0x1c, 00ca6680) 1000 gold and per ENDLESS_BAG_OF_GOLD (0x1d) 250 gold; with
    /// ARTIFACT_HORN_OF_PLENTY (0x5c) worn, by the day counter (world vf 0xa8) % 7 (jump table 00b4e434) wood 2..4, ore
    /// 2..4, sulfur 1..2, gems 1..2, mercury 1..2, crystal 1..2 or gold 500..750: (rand[min·1000, max·1000] + 382) / 1000,
    /// gold rounded down to 25, no moon factor, drawn on the hero's stream; gold per creature with ABILITY_TAXPAYER (0x46, 00b61ba0) in the hero's
    /// army, ×2 for HERO_SPEC_PEASANTS (spec 4). Gold parts go through 00bcda40; heroes are not halved by festivals.
    /// </summary>
    /// <summary>A hero's world id (hero +8, docs/rules/WORLD_IDS.md) when the new game traced it, else our hero id.</summary>
    public int HeroWorldId(HeroState h) => S.HeroWorldIds != null && S.HeroWorldIds.TryGetValue(h.DefId, out int id) ? id : h.Id;

    public Purse HeroIncome(HeroState h, bool display = true, IncomeSources? src = null)
    {
        var inc = new Purse();
        string week = S.MoonWeek ?? "";
        int Gold(int v) => MoonFactor(Purse.Gold, v, week);
        // The record (third argument of 00b4e100): Suzerain +0x1c and Estates +0x38 (abilities), sacks / bags and the Horn
        // of Plenty +0x54 (artifacts), taxpayers +0x70 (peasants).
        void Rec(Purse? set, int res, int v) { inc[res] += v; if (set != null) set[res] += v; }
        if (h.Specialization == "HERO_SPEC_SUZERAIN") Rec(src?.Abilities, Purse.Gold, Gold(250));
        if (h.HasPerk("HERO_SKILL_ESTATES")) Rec(src?.Abilities, Purse.Gold, Gold(250) * (h.HasArtifact("ARTIFACT_CROWN_OF_LEADER") ? 2 : 1));
        Rec(src?.Artifacts, Purse.Gold, Gold(1000 * h.Artifacts.Count(a => a == "ENDLESS_SACK_OF_GOLD"))
                                      + Gold(250 * h.Artifacts.Count(a => a == "ENDLESS_BAG_OF_GOLD")));
        if (!display && h.HasArtifact("ARTIFACT_HORN_OF_PLENTY"))
        {
            var (lo, hi, res, step) = ((S.Day - 1) % 7) switch
            {
                0 => (2, 4, Purse.Wood, 1),
                1 => (2, 4, Purse.Ore, 1),
                2 => (1, 2, Purse.Sulfur, 1),
                3 => (1, 2, Purse.Gem, 1),
                4 => (1, 2, Purse.Mercury, 1),
                5 => (1, 2, Purse.Crystal, 1),
                _ => (500, 750, Purse.Gold, 25),
            };
            // 00b4e2db..00b4e332: 008e7840(H(world seed, hero +8, moon week (the income's 4th argument, also 00bcda40's),
            // day % 7 + 1) via 008e7a40, min·1000, max·1000): hero +8 is the CHero's world id (AdvState.HeroWorldIds); a
            // hero the new game's replay did not trace keys on our hero id (GAP).
            int seed = ExeHashRandom.Hash(S.WorldSeed, HeroWorldId(h), Db.MoonWeekIndex(S.MoonWeek), (S.Day - 1) % 7 + 1);
            int v = (ExeHashRandom.Range(seed, lo * 1000, hi * 1000) + 0x17e) / 1000;
            if (step > 1) v -= v % step;
            Rec(src?.Artifacts, res, v);
        }
        int tax = 0;
        foreach (var s in h.Army)
            if (s is { Count: > 0 } && Core.Creatures.TryGetValue(s.Creature, out var cd) && cd.Has("ABILITY_TAXPAYER"))
                tax += s.Count * (h.Specialization == "HERO_SPEC_PEASANTS" ? 2 : 1);
        Rec(src?.Peasants, Purse.Gold, Gold(tax));
        return inc;
    }

    /// <summary>Daily yield of a mine type (00b08b20).</summary>
    public static (int Kind, int Amount) MineYield(string type) => type switch
    {
        "BUILDING_SAWMILL" => (Purse.Wood, 2),
        "BUILDING_ORE_PIT" => (Purse.Ore, 2),
        "BUILDING_ALCHEMIST_LAB" => (Purse.Mercury, 1),
        "BUILDING_CRYSTAL_CAVERN" => (Purse.Crystal, 1),
        "BUILDING_SULFUR_DUNE" => (Purse.Sulfur, 1),
        "BUILDING_GEM_POND" => (Purse.Gem, 1),
        "BUILDING_GOLD_MINE" => (Purse.Gold, 1000),
        _ => (-1, 0),
    };

    Resources SiloIncome(string town) =>
        Db.SiloIncome.TryGetValue(town, out var r) ? r : new Resources(0, 0, 0, 0, 0, 0, 0);

    /// <summary>
    /// A map monster's weekly growth, its IAdvMapWeeklyUpdate vf0 = 004eec20 (skipped with DoesNotGrow, monster +0x70 of
    /// that interface): per stack v = (int)((remainder + 100·count) · WeeklyGrowCoef) (FILD, FMUL float, chop), the
    /// remainder (the per-slot array at +0x1c, zeroed by the ctor 004effd0) becomes v % 100 and the stack gains
    /// v / 100 − count when positive (004bace0). The coefficient is the difficulty's item of
    /// Neutrals[Not]InCampaign/WeeklyGrowCoefs (004f67b0, RPGStats +0xe0 / +0x108), 1 past the list.
    /// </summary>
    public static void NeutralWeeklyGrowth(ObjState os, float k)
    {
        if (os.GrowthRemainder.Length < os.Guards.Count) Array.Resize(ref os.GrowthRemainder, os.Guards.Count);
        for (int i = 0; i < os.Guards.Count; i++)
        {
            var g = os.Guards[i];
            if (g.Count <= 0) continue;
            int v = (int)X87.Mul(os.GrowthRemainder[i] + g.Count * 100, k);
            os.GrowthRemainder[i] = v % 100;
            int add = v / 100 - g.Count;
            if (add >= 0 && g.Count < g.Count + add) g.Count += add;
        }
    }

    void WeeklyGrowthAll()
    {
        TownWeeklyGrowth(full: true);
        MapDwellingWeeklyGrowth(full: true);
        foreach (var (idx, os) in S.Objects)
        {
            var o = O(idx);
            if (o.Kind == ObjectKind.Monster && !os.Removed && !o.DoesNotGrow) NeutralWeeklyGrowth(os, NeutralCoef("WeeklyGrowCoefs"));
        }
    }

    /// <summary>
    /// Town pools (00cd27b0, called by 00993bf0): the week's pool reduction (00bce0d0), then the growth record's total
    /// when <paramref name="full"/> (the regular new week, 00993cd0 → 00993bf0(1)), else only its moon part (record
    /// +0x1c; a bought week taking effect mid-week, 00994a5c → 00993bf0(0)); owner adjustment; positive amounts added.
    /// </summary>
    void TownWeeklyGrowth(bool full)
    {
        int week = Db.MoonWeekIndex(S.MoonWeek);
        foreach (var t in S.Towns)
            for (int tier = 1; tier <= 7; tier++)
            {
                if (t.Level($"TB_DWELLING_{tier}") <= 0) continue;
                t.Available[tier - 1] = MoonWeekPool(week, t.Available[tier - 1]);
                var g = GrowthOf(t, tier);
                int n = OwnerAdjustedGrowth(t, full ? g.Total : g.MoonWeek);
                if (n > 0) t.Available[tier - 1] += n;
            }
    }

    /// <summary>
    /// Map dwellings (CAdvMapDwelling IAdvMapWeeklyUpdate vf 4 = 009a76d0 → 009a71f0(calendar, full), called by the
    /// same 00993bf0(full) as the towns): the week's pool reduction (00bce0d0), then per creature a growth record whose
    /// only filled part is weekly = creature +0xa8 (009a64c0) plus the moon part (00bce140, <see cref="MoonWeekGrowth"/>
    /// of that weekly growth); full adds the record total, otherwise only the moon part; positive amounts are added.
    /// No owner adjustment. The single-creature dwellings (shared type 0x54 / 0x5e / 0x5f) redraw their creature instead
    /// (<see cref="RedrawSingleCreatureDwelling"/>). A full update then (009a7330..): the guard list is rebuilt
    /// (<see cref="RebuildDwellingGuards"/>) and, between the two, a dwelling without an owner (flagged vf 4 = 0) has
    /// each pool cut to that record total (009a63a0: min(pool, total)) — an unowned dwelling never holds more than
    /// one week's creatures.
    /// </summary>
    void MapDwellingWeeklyGrowth(bool full)
    {
        int week = Db.MoonWeekIndex(S.MoonWeek);
        foreach (var (idx, os) in S.Objects)
        {
            var o = O(idx);
            if (o.Kind != ObjectKind.Dwelling || os.Removed) continue;
            if (IsSingleCreatureDwelling(o)) { RedrawSingleCreatureDwelling(o, os, full ? 0 : MoonCalendar.CreatureOf(week)); continue; }
            for (int i = 0; i < os.Available.Length && i < o.Shared.DwellingCreatures.Count; i++)
            {
                var creature = o.Shared.DwellingCreatures[i];
                if (os.DwellingOff is { } off && i < off.Length && off[i]) continue;   // not in the dwelling's list (009a6040)
                if (!Core.Creatures.TryGetValue(creature, out var cd)) continue;
                os.Available[i] = MoonWeekPool(week, os.Available[i]);
                int total = MoonWeekGrowth(week, cd.WeeklyGrowth, creature);
                int n = full ? total : total - cd.WeeklyGrowth;
                if (n > 0) os.Available[i] += n;
                if (full && os.Owner < 0 && os.Available[i] > total) os.Available[i] = total;   // 009a63a0
            }
            if (full) RebuildDwellingGuards(o, os);
        }
    }

    /// <summary>
    /// The end of a full update 009a71f0 (009a733b..009a73f6), also run by the set-up 009a7700 (full = 1): the dwelling's
    /// guard list (+0x110, the guard part +0x100 of vtable 00e62e84: vf 0 = 009a5a70 "any live stack", vf 4 the list,
    /// vf 0xc = 009a69b0 empties it) is released and filled again with one stack per entry of the shared's guards
    /// (SAdvMapDwellingShared +0xf0; a null entry is skipped): 004bd4d0(creature, count = the creature's weekly growth,
    /// record +0xa8 — no moon week), which makes creature 1 × 1 of a count below 1. Owned or not: the guards a visitor
    /// who is not the owner's ally fights (009a5c30) are back every week. Stock data: the six military posts.
    /// </summary>
    void RebuildDwellingGuards(MapObject o, ObjState os)
    {
        os.Guards.Clear();
        foreach (var g in o.Shared.DwellingGuards)
        {
            if (g.Length == 0 || g is "CREATURE_UNKNOWN" || !Core.Creatures.TryGetValue(g, out var cd)) continue;
            if (cd.WeeklyGrowth >= 1) os.Guards.Add(new Stack(g, cd.WeeklyGrowth));
            else if (Db.EnumName("CreatureType", 1) is { } first) os.Guards.Add(new Stack(first, 1));
        }
    }

    /// <summary>
    /// 009a71f0's first test: SAdvMapDwellingShared +0xec (Type) 0x54 BUILDING_FIRE_LAKE, 0x5e BUILDING_REFUGEE_CAMP or
    /// 0x5f BUILDING_ELEMENTAL_CONFLUX — the dwellings that hold one creature drawn from their list.
    /// </summary>
    static bool IsSingleCreatureDwelling(MapObject o) =>
        o.Shared.Type is "BUILDING_FIRE_LAKE" or "BUILDING_REFUGEE_CAMP" or "BUILDING_ELEMENTAL_CONFLUX";

    /// <summary>
    /// The weekly update of a single-creature dwelling (009a71f0 → 009a7080), also its set-up at map start (009a7700:
    /// 009a71f0(week, full = 1)). week creature = 0 for a full update, else the moon week's creature (00bcd640);
    /// r = the dwelling's generator (+0x10 vf 0x20 = the version tracker, <see cref="AdvState.Tracker"/>), u = r as an unsigned (FILD, + 2³² when
    /// negative) × 2⁻³² stored as a float (009a7266..009a727b); with n entries in the shared's creature list (+0xfc,
    /// duplicates kept — MMH 5.5's Fire Lake lists the phoenix five times), index = FISTP under OR AH,0xc of n · u
    /// (009a711f..009a713b), clamped to 0..n−1. With a week creature of the same base creature as the draw (004baf90:
    /// both through record +0x100) nothing changes; otherwise the dwelling's list (+0x11c) becomes that one creature
    /// with its weekly growth (+0xa8) — set, not added, so last week's creatures are gone. An empty list or a null
    /// entry leaves the dwelling empty.
    /// </summary>
    void RedrawSingleCreatureDwelling(MapObject o, ObjState os, int weekCreature)
    {
        var list = o.Shared.DwellingCreatures;
        int n = list.Count;
        if (os.Available.Length != n) os.Available = new int[n];
        if (n < 1) return;
        float u = UnitDraw(TrackerDraw());
        int i = Math.Clamp((int)X87.Mul(n, u), 0, n - 1);
        var creature = list[i];
        if (weekCreature != 0 && Db.EnumName("CreatureType", weekCreature) is { } wc && SameBaseCreature(wc, creature)) return;
        Array.Clear(os.Available);
        os.DwellingOff = Enumerable.Range(0, n).Select(k => k != i).ToArray();
        if (Core.Creatures.TryGetValue(creature, out var cd)) os.Available[i] = cd.WeeklyGrowth;
    }

    AI.AdventureAiStats? _aiStats;
    internal AI.AdventureAiStats AiStats => _aiStats ??= AI.AdventureAiStats.Load(Core);

    /// <summary>
    /// Owner adjustment of a town's weekly growth (exe FUN_00cd27b0, town vtable slot 0x00e95828): for a town of a
    /// computer player (player vf 0x184 false) n = trunc(n·c + (week·c − trunc(0.01f + week·c))) with
    /// c = clamp(AI/Adventure Difficulty*/TownCreatureGrowthCoef, 0, 10) (FUN_00465610 / FUN_00465640; stock Easy
    /// 0.5, others 1) and week = day counter / 7 + 1; both conversions are FISTP under OR AH,0xc (00cd2900, 00cd2930)
    /// and every FMUL / FADD / FSUBR is chopped (x87 _PC_24 | _RC_CHOP); then a positive count of a
    /// neutral town (owner 0) is halved. GAP-detail: the exe's day counter is taken as 0-based (= S.Week here).
    /// </summary>
    public int OwnerAdjustedGrowth(TownState t, int n)
    {
        if (t.Owner >= 0 && PlayerByIndex(t.Owner) is { Human: false })
            n = ComputerTownGrowth(n, AiStats.Difficulty[Math.Clamp(S.Difficulty, 0, 3)].TownCreatureGrowthCoef, S.Week);
        if (n > 0 && t.Owner < 0) n /= 2;
        return n;
    }

    /// <summary>FUN_00cd27b0's computer-town formula (see <see cref="OwnerAdjustedGrowth"/>).</summary>
    public static int ComputerTownGrowth(int n, double coef, int week)
    {
        float c = Math.Clamp((float)coef, 0f, 10f);
        float f2 = X87.Mul(week, c);                                  // 00cd28e9
        float carry = X87.Sub(f2, (int)X87.Add(0.01f, f2));           // 00cd28fa..00cd2925
        return (int)X87.Add(X87.Mul(n, c), carry);                    // 00cd292c..00cd2941
    }

    /// <summary>Weekly growth of a town dwelling tier: the total of its growth record (<see cref="GrowthOf"/>).</summary>
    int WeeklyGrowth(TownState t, int tier) => GrowthOf(t, tier).Total;

    /// <summary>
    /// A player's turn starts. A human player (player vfunc 0x44 == 0) then gets the start-of-week notice when the
    /// day of the week equals the notice day (world +0x1dc: 1, or the day a bought week took effect) — 00994920 →
    /// 009946e0: START_OF_WEEK with weektype = the week's name, the creature icon of a creature week (00bcd640) or
    /// TEXTURE_INFO, and NEW_WEEK_NEUTRAL/GOOD/BAD_SOUND by the week's Type.
    /// </summary>
    void EmitTurnStarted()
    {
        Emit(new TurnStarted(Current.Index, S.Day));
        if (Current.Human && S.DayOfWeek == S.WeekNoticeDay) Emit(new WeekStarted(S.Week, S.MoonWeek));
    }

    void ResetHeroDay(HeroState h, bool newWeek)
    {
        // The hero's new-week handler 00b50880 clears the stables flag (+0x18c), the new-day handler 00b50470 the well's
        // (+0x174). The stables flag adds ForWeekStablesMaxLandMovementBonus (RPGStats +0x80) to the maximum land
        // movement (00b4dd40); 00b50880 sets it again when the hero's town (+0x17c) has ability 3 (the Stables).
        if (newWeek)
        {
            h.VisitedWeek.Clear();
            h.StablesThisWeek = h.InTown != -1 && S.Town(h.InTown) is { } st && HasTownStables(st);
        }
        h.VisitedDay.Clear();
        h.DrankFromWellToday = false;
        h.MaxMovePoints = ComputeMaxMovePoints(h);
        h.MovePoints = h.MaxMovePoints;
        // Mana regeneration, 00b50470 (00b504a2..00b504e0): below the maximum (vf 0x12c = +0x140, set from vf 0x130 of the
        // same knowledge) mana += knowledge (vf 0x1c = 00b4cd80, results below 2 read 1) ×2 when the hero's week (+0x1d0,
        // set by the new-week handler 00b50880) is 0x35 WEEK_OF_MEDITATION (00bcdc80), ×2 more when hero vf 0x174(0x28)
        // HERO_SKILL_MYSTICISM > 0; capped at the maximum.
        int max = MaxMana(h);
        int regen = HeroKnowledge(h) * (S.MoonWeek == "WEEK_OF_MEDITATION" ? 2 : 1);
        if (RawMastery(h, "HERO_SKILL_MYSTICISM") > Mastery.None) regen *= 2;
        // 00b50470 regenerates only below the maximum: mana above it (an Eldritch Spring's) stays.
        if (h.Mana < max) h.Mana = Math.Min(max, h.Mana + regen);
        // 00b50470: in a town (+0x17c) with a mage guild (building 6) or ability 0x27 (Stronghold TB_SPECIAL_1) the
        // mana is raised to the maximum.
        if (h.InTown != -1 && S.Town(h.InTown) is { } t
            && (t.Level("TB_MAGIC_GUILD") > 0 || (t.Type == H5.Combat.Towns.Stronghold && t.Level("TB_SPECIAL_1") > 0)))
            h.Mana = Math.Max(h.Mana, max);
    }

    // HeroKnowledge (hero vf 0x1c = 00b4cd80): Adventure.HeroStats.cs.

    /// <summary>
    /// Maximum mana (hero vf 0x12c = +0x140, kept as vf 0x130 of vf 0x1c by 00b50470 / 00b5ad10 / the constructor
    /// 00b58dc0): HeroManaPerKnowledge (clamped to [1, 1000] by 00b4c8f0) per point of the effective knowledge
    /// (<see cref="HeroKnowledge"/>, worn artifacts included), ×1.5 with Intelligence.
    /// </summary>
    public int MaxMana(HeroState h) => MaxMana(h, 0);

    /// <summary><see cref="MaxMana(HeroState)"/> with <paramref name="extraKnowledge"/> more knowledge (a battle's stat record).</summary>
    public int MaxMana(HeroState h, int extraKnowledge)
    {
        int per = Math.Clamp(Db.Stats.Root.Element("adventure").Int("HeroManaPerKnowledge", 10), 1, 1000);
        double m = (HeroKnowledge(h) + extraKnowledge) * per;
        if (h.HasPerk("HERO_SKILL_INTELLIGENCE"))
            m *= Db.Stats.Root.Element("adventure")!.Element("HeroSkills").Dbl("Intelligence_ManaPointsBonus", 1.5);
        return (int)m;
    }

    /// <summary>
    /// Maximum movement, H5_Game.exe 00b4dd40 (x87 products truncated, FISTP with the chop control word). B =
    /// BaseHeroMovement (RPGStats +0x5c); a specialization (hero vf 0x190 = 00b4b5a0, +0x8c) replaces it first:
    /// HERO_SPEC_LOGISTICS (9) and HERO_SPEC_BEATER (0xd) take p = (float)(⌈level / max(div, 1)⌉ · PerLevel + Base),
    /// clamped to 0..100 (00465610 / 00465640), and B = chop((p + 1.0001f) · B) / chop((p + 1.0f) · B) with
    /// HeroSpecializations Knight/Wanderer_* (+0x818..+0x820) / Demonlord/Beater_* (+0x838..+0x840);
    /// HERO_SPEC_RASH (0x48): B = chop((level · Barbarian/Rash_MovePointsIncreasePerPevel (+0x95c) + 1.0001f) · B).
    /// The week (00bcdc30): WEEK_OF_FLAME adds B / 2 to land and sea, WEEK_OF_WINDS only to sea. Land (+0x14c):
    /// chop((Logistics mastery (vf 0x174(1)) · 0.1f + 1.0001f) · L), then chop((worn BOOTS_OF_SPEED (artifact 0x18,
    /// 00ca6680) · 0.25f + 1.0f) · L), + ForWeekStablesMaxLandMovementBonus (+0x80) while the stables flag is set
    /// (vf 0x210). Sea (+0x150): Navigation (vf 0x174(0x15) ≠ 0) chop(S · 1.5f), chop((worn GOLDEN_SEXTANT (10) ·
    /// 0.25f + 1.0f) · S), + LighthouseMaxSeaMovementBonus (+0x84) × the player's lighthouses (player vf 0x130 =
    /// 004fb750, +0x13c; 00bca4f0 counts captures ±1). The third value (+0x154, movement types 2 and 4: 00bcdc30 with
    /// type 2, so the WEEK_OF_FLAME only; no Logistics, no boots, no stables) is the day's movement of a levitating hero
    /// and of a flying one (<see cref="Flies"/> / <see cref="WaterWalks"/>, vf 0xf8(2 / 4) = 00b4bc50).
    /// </summary>
    public int ComputeMaxMovePoints(HeroState h)
    {
        var adv = Db.Stats.Root.Element("adventure");
        int b = adv.Int("BaseHeroMovement", 2500);
        const float Eps = 1.0001f;   // 00e4f9c0
        float Spec(string path, double def) => (float)Core.Stats.Get("combat/HeroSpecializations/" + path, def);
        int SpecBase(string race, string name, float add)
        {
            int div = Math.Max((int)Spec($"{race}/{name}_LevelDivisor", 1), 1);
            int q = (h.Level + div - 1) / div;
            // 00b4ddb0..00b4ddf1 / 00b4de31..00b4de72: FILD q · PerLevel + Base, FSTP float, clamp, FADD, FIMUL B — chopped.
            float p = X87.Add(X87.Mul(q, Spec($"{race}/{name}_MPBonusPerLevel", 0)), Spec($"{race}/{name}_MPBonusBase", 0));
            p = Math.Max(0f, Math.Min(p, 100f));
            return (int)X87.Mul(X87.Add(p, add), b);
        }
        int start = h.Specialization switch
        {
            "HERO_SPEC_LOGISTICS" => SpecBase("Knight", "Wanderer", Eps),
            "HERO_SPEC_BEATER" => SpecBase("Demonlord", "Beater", 1.0f),
            "HERO_SPEC_RASH" => (int)X87.Mul(X87.Add(X87.Mul(h.Level, Spec("Barbarian/Rash_MovePointsIncreasePerPevel", 0.01)), Eps), b),   // 00b4de99..00b4dec1
            _ => b,
        };
        int Week(int mp, bool sea) => S.MoonWeek == "WEEK_OF_FLAME" || (sea && S.MoonWeek == "WEEK_OF_WINDS") ? mp + mp / 2 : mp;
        if (h.InBoat)
        {
            int sea = Week(start, true);
            if (h.HasPerk("HERO_SKILL_NAVIGATION") || EffectiveMastery(h, "HERO_SKILL_NAVIGATION") != 0) sea = (int)X87.Mul(sea, 1.5f);   // 00b4dfba
            sea = (int)X87.Mul(X87.Add(X87.Mul(h.Artifacts.Count(a => a == "GOLDEN_SEXTANT"), 0.25f), 1.0f), sea);                     // 00b4dff5
            int lighthouses = S.Objects.Count(kv => kv.Value.Owner == h.Owner && h.Owner >= 0 && !kv.Value.Removed && O(kv.Key).Shared.Type == "BUILDING_LIGHTHOUSE");
            return sea + lighthouses * adv.Int("LighthouseMaxSeaMovementBonus", 500);
        }
        int land = Week(start, false);
        if (Flies(h) || WaterWalks(h)) return land;   // 00b4e063..: +0x154
        // 00b4defb..00b4df28 / 00b4df3d..00b4df69: FILD n · k (FMUL), FADD, FIMUL L — each chopped (x87 _PC_24 | _RC_CHOP).
        land = (int)X87.Mul(X87.Add(X87.Mul((int)EffectiveMastery(h, "HERO_SKILL_LOGISTICS"), 0.1f), Eps), land);
        land = (int)X87.Mul(X87.Add(X87.Mul(h.Artifacts.Count(a => a == "BOOTS_OF_SPEED"), 0.25f), 1.0f), land);
        if (h.StablesThisWeek) land += adv.Int("ForWeekStablesMaxLandMovementBonus", 600);
        return land;
    }


    /// <summary>
    /// The weekly and initial tavern refill, FUN_00990550 (from 00993cd0 each new week and from 0041ecd0 at the game
    /// start): every playing player (vfunc 0x6c == 1, players 1..8 in order) first releases his offers (vfunc 0x154 =
    /// 004fd6b0: each slot's hero back to the pool, pool vf 0x24(hero, 0, 0), slot cleared); then, while players remain,
    /// a random one (world vfunc 0x94 → vf 0x20, % count) gets one hero (vfunc 0x158 = 004fd600 with full = true) and
    /// leaves the list when he takes none (both slots full or no hero for him). 004fd6b0 keeps a slot's hero whose hold
    /// flag (vf 0x1e0, <see cref="HeroState.TavernHold"/>: he retreated there and his player has not had a turn since) is set
    /// or whose name is in the pool's keep set (+0x60, vf 0x4c; <see cref="AdvState.TavernKeepAfterDeath"/>).
    /// </summary>
    void RefillTavernsWeekly()
    {
        var players = S.Players.Where(p => p.Alive).ToList();
        foreach (var p in players)
            for (int i = 0; i < p.Tavern.Length; i++)
                if (p.Tavern[i] is { } id && !TavernSlotHeld(id) && !S.TavernKeepAfterDeath.Contains(id)) p.Tavern[i] = null;
        while (players.Count > 0 && S.HeroPool.Count > 0)
        {
            int k = (int)(TrackerDraw() % (uint)players.Count);   // world vf 0x94 = the version tracker
            if (!FillTavernSlot(players[k], full: true)) players.RemoveAt(k);
        }
    }

    /// <summary>
    /// Every new day (009949d0) each playing player's vfunc 0x158 = 004fd600 (pool, false) runs twice: an emptied slot
    /// gets a hero with the one-creature army (hero vfunc 0x1f0(false), <see cref="GiveStartingArmy"/>). On the first
    /// day of a week the weekly refill (00990550) has already filled them.
    /// </summary>
    void RefillTavernsDaily()
    {
        foreach (var p in S.Players.Where(p => p.Alive))
        {
            FillTavernSlot(p, full: false);
            FillTavernSlot(p, full: false);
        }
    }

    /// <summary>
    /// CPlayer vfunc 0x158 = FUN_004fd600(pool, full): nothing when both slots hold a hero; otherwise FUN_004fc770 draws
    /// a hero for the first empty slot (slot 0 empty: pool vf 0x38 = 00ce8050 with the player's race (+0x198) first,
    /// then with 2 = any race; slot 1: any race), the hero gets his army at once (vfunc 0x1f0(full)) and the pool gives
    /// him to the player (vf 0x20 = 00ce7980 → hero vf 0x40(player)). Returns false when no hero was placed.
    /// </summary>
    bool FillTavernSlot(PlayerState p, bool full)
    {
        int i = Array.IndexOf(p.Tavern, null);
        if (i < 0) return false;
        var id = DrawTavernHero(p, raceFirst: i == 0);
        if (id == null) return false;
        PlaceTavernHero(p, i, id, full);
        return true;
    }

    /// <summary>
    /// The pool draw (00ce8050): among the pool's heroes the player may get (vf 0x1c = 00ce7920: the hero has no player,
    /// i.e. is in no tavern and not hired; the player's tavern filter, CHeroesFilter rule of player vf 0x224) of the asked
    /// race, one at FUN_008e7840(n − 1) (inclusive). <paramref name="raceFirst"/>: the player's race, then any race.
    /// </summary>
    string? DrawTavernHero(PlayerState p, bool raceFirst)
    {
        var mp = Map.Players[p.Index];
        List<string> Candidates(bool race) => S.HeroPool.Where(id => Heroes.TryGetValue(id, out var d) && IsHireable(d, mp) &&
            !mp.BannedHeroRaces.Contains(d.Town) && (!race || d.Town == p.Race) &&
            !S.Players.Any(o => o.Tavern.Contains(id)) && TavernAccepts(p, id)).ToList();
        var pool = raceFirst ? Candidates(true) : new List<string>();
        if (pool.Count == 0) pool = Candidates(false);
        return pool.Count == 0 ? null : pool[S.Rng.Next(pool.Count)];
    }

    /// <summary>
    /// A hero entering tavern slot <paramref name="i"/> gets his army there (004fd600: vfunc 0x1f0(full) right after the
    /// draw). A hero that fled or surrendered earlier is the same object again, so his own army is replaced.
    /// </summary>
    void PlaceTavernHero(PlayerState p, int i, string defId, bool full)
    {
        p.Tavern[i] = defId;
        var back = S.Heroes.Find(x => !x.Alive && x.Retreat != 0 && x.DefId == defId);
        var h = back ?? new HeroState { DefId = defId, Town = Heroes[defId].Town, Specialization = Heroes[defId].Specialization };
        GiveStartingArmy(h, full);
        p.TavernArmy[i] = back != null ? State.Army.Empty() : h.Army;
    }

    /// <summary>
    /// A state saved before the tavern slots kept their armies (AdvStateCompat: "TavernFullArmy", until a2208e4f) built
    /// the offered hero's army at the hire, full or one creature by the slot's flag. Give each offered new hero that
    /// army now, as a hero entering the slot gets it (<see cref="PlaceTavernHero"/>), so the hire brings the same army.
    /// </summary>
    void UpgradeLegacyTavernArmies()
    {
        foreach (var p in S.Players)
        {
            if (AdvStateCompat.TakeTavernFullArmy(p) is not { } full) continue;
            for (int i = 0; i < p.Tavern.Length && i < p.TavernArmy.Length; i++)
            {
                if (p.Tavern[i] is not { } defId || p.TavernArmy[i].Any(st => st != null) || !Heroes.ContainsKey(defId)) continue;
                if (S.Heroes.Exists(x => !x.Alive && x.Retreat != 0 && x.DefId == defId)) continue;
                var h = new HeroState { DefId = defId, Town = Heroes[defId].Town, Specialization = Heroes[defId].Specialization };
                GiveStartingArmy(h, i >= full.Length || full[i]);
                p.TavernArmy[i] = h.Army;
            }
        }
    }

    /// <summary>
    /// A state saved before the objectives system counted the days since a player lost his last town
    /// (AdvStateCompat: "DaysWithoutTown", eliminated at 7). The objectives just built for it start his
    /// CAPTURE_ANY_TOWN_IN_WEEK timer (CTimeout(7) around CAPTURE_ANY_TOWN) that many days back, so he has the days left
    /// that the save gave him.
    /// </summary>
    void UpgradeLegacyDaysWithoutTown()
    {
        foreach (var p in S.Players)
        {
            if (AdvStateCompat.TakeDaysWithoutTown(p) is not { } days) continue;
            foreach (var o in S.Objectives!)
                if (o.Player == p.Index && o.Kind == KindCaptureAnyTownInWeek) { o.InnerStart = S.Day - days; o.InnerLatch = false; }
        }
    }

    /// <summary>Re-rolls one slot (an offer the player's new tavern filter rejects).</summary>
    void RollTavernSlot(PlayerState p, int i)
    {
        p.Tavern[i] = null;
        if (DrawTavernHero(p, raceFirst: i == 0) is { } id) PlaceTavernHero(p, i, id, full: true);
    }

    /// <summary>
    /// The automatic outcome rules (a player with no town and no hero is out; the last team standing
    /// wins) belong to OBJECTIVE_KIND_DEFEAT_ALL. Maps whose primary objectives are all scripted
    /// (OBJECTIVE_KIND_MANUAL, 18 of the stock campaign maps) decide victory and defeat in Lua
    /// (Win/Loose) — their AI players often start with nothing until scripts deploy them.
    /// </summary>
    public bool DefaultVictoryRules =>
        !Map.Objectives.Any(o => o.Primary) || Map.Objectives.Any(o => o.Primary && o.Kind is "OBJECTIVE_KIND_DEFEAT_ALL" or "OBJECTIVE_KIND_STAY_UNDEFEATED");

    /// <summary>
    /// The surrender command's execute 0042f460: world vf 0xcc (00991020) closes the player's open combat (none can be open
    /// while the adventure Esc menu is up), player vf 0x80 = 004fb800 runs the elimination vf 0x7c(0) and sets the
    /// surrendered flag (+0x248, read back by vf 0x74 = 00500ca0 for the network results text); the elimination's end
    /// check follows as for any lost player.
    /// </summary>
    string? DoSurrender(SurrenderCmd c)
    {
        if (PlayerByIndex(c.Player) is not { Alive: true } p) return "invalid player";
        if (S.Finished) return "the game is over";
        p.Surrendered = true;   // set before the elimination's events play, which read it
        Eliminate(p);
        CheckTeamsAfterLoss(p);
        return null;
    }

    /// <summary>
    /// A player's elimination, player vf 0x7c = 004fef30: his towns are let go first (player vf 0xc4 list, vf 0xd0 each);
    /// then every hero of his (vf 0xc0 list) leaves through world vf 0xf4(hero, no winner) = 009968b0, the beaten-hero
    /// path: 00996820 takes the map hero off (a sailing hero's ship with him, world vf 0xf0 = 00994040) and the owner's
    /// hero death 004fe5b0 (player vf 0x148) follows — a hero of the pool's return set goes the flight path (vf 0x140 =
    /// 004fe770), else the death (Grail taken off, the one-creature army, back to the pool unless in the player's list),
    /// as a dismiss (<see cref="DismissHero"/>); then the flagged objects of both floors (world vf 0x28(0 / 1), owner vf 4
    /// = the player → vf 8(world, 0, 0)) and his caravans (world caravan list +0x174 = vf 0x90, owner vf 0x24) come off
    /// the map (world vf 0xec = 00993f90: off the list and the grid, the object-removed notice). GAP-detail: the closing
    /// world vf 0x180 → vf 0x30(player, flag) call (skipped under world vf 0x138) is not identified.
    /// </summary>
    void Eliminate(PlayerState p)
    {
        if (!p.Alive) return;
        p.Alive = false;
        foreach (var t in S.Towns.Where(t => t.Owner == p.Index)) { t.Owner = -1; t.OwnedSinceDay = S.Day; }
        ReleaseUnplacedTowns(p.Index);
        foreach (var h in S.Heroes.Where(h => h.Owner == p.Index && h.Alive).ToList())
        {
            if (S.TavernReturnAfterDeath.Contains(h.DefId)) RetreatHero(h, surrender: false, new List<ArmySlot>(), null, reason: "player eliminated");
            else HeroDeath(h, "player eliminated");
        }
        foreach (var os in S.Objects.Values.Where(o => o.Owner == p.Index)) os.Owner = -1;
        foreach (var c in S.Caravans.Where(c => c.Owner == p.Index).ToList()) RemoveCaravan(c, "player eliminated");
        // A ship's flagged owner refresh (00451c90) keeps an owner only while that player's state (vf 0x6c) is not 4.
        foreach (var b in S.Boats.Where(b => b.Owner == p.Index)) b.Owner = null;
        Emit(new PlayerEliminated(p.Index));
    }

    /// <summary>Default victory: the last team standing (OBJECTIVE_KIND_DEFEAT_ALL). Scripted objectives need the Lua layer.</summary>
    void CheckVictory()
    {
        var teams = S.Players.Where(p => p.Alive).Select(p => p.Team).Distinct().ToList();
        if (teams.Count <= 1 && !S.Finished && (DefaultVictoryRules || teams.Count == 0))
        {
            S.Finished = true;
            S.WinnerTeam = teams.Count == 1 ? teams[0] : null;
            Emit(new GameEnded(S.WinnerTeam, "all enemies defeated"));
        }
    }
}
